using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

public sealed partial class MediaGenerationService
{
    // Audio Gemini đã tạo trước khi có tính năng căn mốc: nghe lại bằng STT rồi bù mốc, không tạo lại audio.
    private const string GeminiTtsProviderName = "GeminiTTS";
    private const double WordTimingBackfillMinCoverage = 0.8;
    // STT đồng bộ nhận tối đa ~1 phút; WAV 24 kHz 16-bit mono ≈ 58 giây.
    private const int WordTimingBackfillMaxBytes = 2_800_000;
    private static readonly TimeSpan WordTimingRetryAfter = TimeSpan.FromHours(1);
    private static readonly ConcurrentDictionary<string, DateTime> WordTimingAttempts = new();

    /// <summary>
    /// Lúc rảnh: bù mốc từng chữ cho audio Gemini đã tạo (lời kể và các câu bé nhìn chữ theo giọng đọc) còn thiếu mốc.
    /// Chỉ chạy khi đã cấu hình căn mốc bằng STT. Bỏ qua gói phụ huynh vì manifest đã chốt media. Mỗi audio chỉ thử lại
    /// sau <see cref="WordTimingRetryAfter"/> khi lỗi tạm thời; audio đã nghe được mà không căn nổi thì đánh dấu và không nghe lại nữa
    /// (audio tạo mới được tính lại từ đầu). Mỗi vòng một audio; True nếu đã xử lý một audio.
    /// </summary>
    public async Task<bool> BackfillWordTimingsAsync(CancellationToken ct = default)
    {
        if (_audioWordAligner is null) return false;
        var now = _clock.GetUtcNow().UtcDateTime;
        var candidates = WordTimingCandidates(_unitOfWork.Repository<MediaAsset>().Query(),
            _unitOfWork.Repository<ListeningInteraction>().Query()).Take(100).ToList();
        var asset = candidates.FirstOrDefault(a =>
            !WordTimingAttempts.TryGetValue($"w{a.Id}:{a.Url}", out var last) || now - last >= WordTimingRetryAfter);
        if (asset is null) return false;
        var url = asset.Url!;
        WordTimingAttempts[$"w{asset.Id}:{url}"] = now;
        using var usage = BeginMediaUsageForVersion(asset.StoryVersionId);

        try
        {
            var text = ExactTextOfAudio(asset);
            if (string.IsNullOrWhiteSpace(text)) return await SaveWordTimingResultAsync(asset, url, null, ct);
            var tokens = SsmlTokenizer.Tokenize(text);
            var audio = await _mediaStorage.ReadAsync(url, ct);
            if (audio.Content.Length == 0 || audio.Content.Length > WordTimingBackfillMaxBytes)
                return await SaveWordTimingResultAsync(asset, url, null, ct);

            var heard = await _audioWordAligner.RecognizeWordsAsync(audio.Content, ct);
            return await SaveWordTimingResultAsync(asset, url,
                WordTimingAligner.BuildWordTimingsJson(tokens, heard, WordTimingBackfillMinCoverage), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            _logger.LogWarning("Word timing backfill failed Asset={AssetId} Error={Error}", asset.Id, exception.GetType().Name);
        }
        return true;
    }

    public static IQueryable<MediaAsset> WordTimingCandidates(IQueryable<MediaAsset> assets, IQueryable<ListeningInteraction> interactions)
    {
        // List thay vì mảng: trên .NET 10 mảng.Contains trong truy vấn bị hiểu là phiên bản ReadOnlySpan mà EF Core không dịch được.
        var optionTextTypes = ListeningAudioParts.OptionTextHighlightTypes.ToList();
        return assets
            .Where(a => !a.IsDeleted && a.IsCurrent && !a.WordTimingUnavailable && a.ParentStoryPackageId == null && a.Status == MediaStatus.Ready &&
                a.Url != null && (a.WordTimings == null || a.WordTimings == "") && a.Provider == GeminiTtsProviderName &&
                ((a.Type == MediaType.TtsAudio && a.StorySegmentId != null) ||
                 (a.Type == MediaType.ListeningAudio && a.ListeningInteractionId != null && a.ListeningInteractionOptionId == null &&
                  (a.AudioPartKey == ListeningAudioParts.Text || a.AudioPartKey == ListeningAudioParts.Name ||
                   a.AudioPartKey == ListeningAudioParts.Prompt || a.AudioPartKey == ListeningAudioParts.Sentence ||
                   (a.AudioPartKey != null && a.AudioPartKey.StartsWith("sentence:")))) ||
                 // Đáp án/thẻ chữ của các tương tác bé nhìn chữ theo giọng đọc (audio mức option): Text, và Feedback của Chuỗi hậu quả.
                 (a.Type == MediaType.ListeningAudio && a.ListeningInteractionOptionId != null &&
                  (a.AudioPartKey == ListeningAudioParts.Text || a.AudioPartKey == ListeningAudioParts.Feedback) &&
                  interactions.Any(i => i.Id == a.ListeningInteractionId && optionTextTypes.Contains(i.Type) &&
                      (a.AudioPartKey == ListeningAudioParts.Text || i.Type == ListeningInteractionType.ConsequenceChain)))))
            .OrderBy(a => a.Id);
    }

    /// <summary>Ghi mốc chữ; json null nghĩa là audio này không căn được nên thôi hẳn. Luôn trả true (đã xử lý một audio).</summary>
    private async Task<bool> SaveWordTimingResultAsync(MediaAsset asset, string heardUrl, string? json, CancellationToken ct)
    {
        // Audio có thể vừa được tạo lại trong lúc chờ STT: chỉ ghi khi vẫn là đúng audio đã nghe.
        var current = _unitOfWork.Repository<MediaAsset>().Query()
            .Where(a => a.Id == asset.Id && !a.IsDeleted).Select(a => new { a.Url, a.WordTimings }).FirstOrDefault();
        if (current is null || current.Url != heardUrl || !string.IsNullOrEmpty(current.WordTimings)) return true;
        if (json is null) asset.WordTimingUnavailable = true;
        else asset.WordTimings = json;
        _unitOfWork.Repository<MediaAsset>().Update(asset);
        await _unitOfWork.SaveChangesAsync(ct);
        _logger.LogInformation("Word timing backfill Asset={AssetId} Type={Type} Part={Part} Aligned={Aligned}",
            asset.Id, asset.Type, asset.AudioPartKey, json is not null);
        return true;
    }

    /// <summary>Đúng văn bản đã dùng để tạo audio này; null nếu không xác định được (nguồn đã đổi hoặc bị xóa).</summary>
    private string? ExactTextOfAudio(MediaAsset asset)
    {
        if (asset.Type == MediaType.TtsAudio)
            return _unitOfWork.Repository<StorySegment>().Query()
                .Where(x => x.Id == asset.StorySegmentId && !x.IsDeleted).Select(x => x.TextContent).FirstOrDefault();

        var interaction = _unitOfWork.Repository<ListeningInteraction>().Query()
            .FirstOrDefault(x => x.Id == asset.ListeningInteractionId && !x.IsDeleted);
        if (interaction is null) return null;
        var options = _unitOfWork.Repository<ListeningInteractionOption>().Query()
            .Where(x => x.ListeningInteractionId == interaction.Id && !x.IsDeleted).ToList();
        return ListeningAudioParts.For(interaction, options)
            .FirstOrDefault(p => p.OptionId == asset.ListeningInteractionOptionId && p.PartKey == asset.AudioPartKey)?.Text;
    }
}
