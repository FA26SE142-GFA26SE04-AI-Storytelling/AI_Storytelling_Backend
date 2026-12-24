using System.Diagnostics;
using System.Text.Json;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

public sealed partial class ChildStorytellingService
{
    private static readonly StorytellingWakeCheckDto NotAddressed = new(false, false, null, null);

    /// <summary>
    /// Rảnh tay: cho biết đoạn vừa nghe có gọi "Tale ơi" không, truyện vẫn kể trong lúc chờ. Đoạn nói có thể là của người
    /// khác trong phòng nên không trả chữ nghe được về trình duyệt và không lưu chữ nào: nhật ký chỉ có kết quả nghe tên.
    /// Riêng câu gọi Tale kèm câu hỏi thì chữ ở lại bộ nhớ vài giây cho lượt hỏi ngay sau đó (<see cref="StorytellingSessionMemory.RememberHearing"/>).
    /// </summary>
    public async Task<StorytellingWakeCheckDto> CheckWakeWordAsync(
        int childProfileId, int sessionId, byte[] audio, bool afterReplay = false, CancellationToken ct = default)
    {
        EnsureEnabled();
        if (audio.Length > ReadAloudPolicy.MaxAudioBytes)
            throw new BadRequestException(ReadAloudPolicy.AudioTooLargeMessage);

        var session = await RequireActiveSessionAsync(childProfileId, sessionId, ct);
        await RequireHandsFreeAsync(childProfileId, session, ct);
        var versionId = session.StoryVersionId ?? throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);
        var package = await LoadConversationPackageAsync(session, versionId, ct)
                      ?? throw new ForbiddenException(StorytellingConversationOptions.DisabledMessage);
        if (audio.Length == 0 || _wakePhraseRecognizer is null) return NotAddressed;

        IReadOnlyList<string> heard;
        var startedAt = Stopwatch.GetTimestamp();
        try
        {
            heard = await _wakePhraseRecognizer.TranscribeAsync(audio, StorytellingWakeWord.PhraseHints, ct);
        }
        catch (SpeechRecognitionUnavailableException)
        {
            await TraceWakeCheckAsync(sessionId, "unavailable", audio.Length, startedAt, ct);
            return NotAddressed;
        }

        // Phụ huynh có thể vừa tắt giọng nói hoặc phiên vừa bị dừng trong lúc chờ nhận dạng.
        session = await RequireActiveSessionAsync(childProfileId, sessionId, ct);
        await RequireHandsFreeAsync(childProfileId, session, ct);

        var match = StorytellingWakeWord.Match(heard);
        var unnamedRequest = afterReplay && !match.Addressed && StorytellingWakeWord.IsRequestAfterReplay(heard);
        if (unnamedRequest) match = new StorytellingWakeMatch(true, true);
        var outcome = match switch
        {
            _ when unnamedRequest => "request",
            { Addressed: true, HasQuestion: true } => "question",
            { Addressed: true } => "name",
            { Unsure: true } => "unsure",
            _ => heard.Count == 0 ? "silent" : "none"
        };
        await TraceWakeCheckAsync(sessionId, outcome, audio.Length, startedAt, ct);
        if (!match.Addressed) return NotAddressed with { Unsure = match.Unsure };
        if (match.HasQuestion)
        {
            // Màn đọc gửi lại đúng đoạn ghi này thành lượt hỏi: không nghe lại lần nữa để bé đỡ phải chờ.
            if (_conversationOptions.AiFirst) _sessionMemory.RememberHearing(session.Id, audio, heard);
            return new StorytellingWakeCheckDto(true, true, null, null);
        }

        // Gói duyệt trước khi có tính năng này thì chưa có câu "Tale nghe đây": màn đọc dùng tiếng báo.
        var prompt = package.Items.FirstOrDefault(item => item.PartKey == StorytellingAudioCatalog.Wake
                                                          && !string.IsNullOrWhiteSpace(item.AudioStoragePath));
        if (prompt is null) return new StorytellingWakeCheckDto(true, false, null, null);
        var signed = await SignItemAsync(prompt, ct);
        return new StorytellingWakeCheckDto(true, false, signed.Text, signed.AudioUrl);
    }

    /// <summary>Đo được bao nhiêu lần bé gọi mà Tale không nhận ra. Không ghi chữ nào nghe được. Ghi không được thì bỏ qua:
    /// nhật ký không được làm hỏng lượt bé gọi Tale.</summary>
    private async Task TraceWakeCheckAsync(int sessionId, string outcome, int audioBytes, long startedAt, CancellationToken ct)
    {
        try
        {
            await _unitOfWork.Repository<TelemetryLog>().AddAsync(new TelemetryLog
            {
                ReadingSessionId = sessionId,
                EventType = TelemetryEventType.StorytellingWakeCheck,
                EventPayload = JsonSerializer.Serialize(new
                {
                    outcome,
                    audioBytes,
                    latencyMs = (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds
                }),
                OccurredAt = DateTime.UtcNow
            }, ct);
            await _unitOfWork.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _unitOfWork.DiscardTrackedChanges();
        }
    }

    private async Task RequireHandsFreeAsync(int childProfileId, ReadingSession session, CancellationToken ct)
    {
        await RequireVoicePermissionAsync(childProfileId, StorytellingInitiators.Child, ct);
        var settings = await LoadStorytellingSettingsAsync(childProfileId, ct);
        if (!settings.ConversationEnabled) throw new ForbiddenException(StorytellingConversationOptions.DisabledMessage);
        if (settings.VoiceInputMode != StorytellingVoiceInputMode.HandsFree || settings.BedtimeMode
            || await IsListenOnlyAsync(session, ct))
            throw new ForbiddenException(ReadAloudPolicy.VoiceOffMessage);
    }
}
