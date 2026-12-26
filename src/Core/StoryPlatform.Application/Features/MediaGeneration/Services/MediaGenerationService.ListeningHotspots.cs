using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

public sealed partial class MediaGenerationService
{
    // Nhà cung cấp lỗi hoặc không thấy đồ vật: thử lại sau một khoảng, không gọi dồn mỗi vòng rảnh của worker.
    private static readonly TimeSpan HotspotRetryAfter = TimeSpan.FromMinutes(15);
    private static readonly ConcurrentDictionary<string, DateTime> HotspotAttempts = new();
    // Google đã trả lời bấy nhiêu lần mà không có khung dùng được trên cùng một tranh thì thôi hỏi.
    private const int HotspotMaxMisses = 3;
    // Riêng Tìm trong tranh: thiếu khung thì gói media chưa đủ và truyện không đi tiếp được, nên vẫn thử lại thưa.
    private static readonly TimeSpan ExhaustedSearchRetryAfter = TimeSpan.FromHours(24);
    // Tranh vẽ xong còn chờ định vị rồi mới báo hoàn tất, nên phải xong trước khi hết hạn giữ việc (dư ít nhất 180 giây).
    private static readonly TimeSpan HotspotBudget = TimeSpan.FromSeconds(120);

    private async Task InvalidateListeningHotspotsAsync(int versionId, int retiredAssetId, CancellationToken ct)
    {
        var interactions = await _unitOfWork.Repository<ListeningInteraction>().FindAsync(x =>
            x.StoryVersionId == versionId && (x.Type == ListeningInteractionType.PictureSearch ||
                x.Type == ListeningInteractionType.TrueFalse) && !x.IsDeleted, cancellationToken: ct);
        foreach (var interaction in interactions)
        {
            var boxRetired = HotspotBox.TryParse(interaction.HotspotJson)?.AssetId == retiredAssetId;
            if (!boxRetired && interaction.HotspotMissAssetId != retiredAssetId) continue;
            if (boxRetired) interaction.HotspotJson = null;
            interaction.ResetHotspotMisses();
            _unitOfWork.Repository<ListeningInteraction>().Update(interaction);
        }
        var ids = interactions.Select(x => x.Id).ToList();
        var options = await _unitOfWork.Repository<ListeningInteractionOption>().FindAsync(x =>
            ids.Contains(x.ListeningInteractionId) && (x.HotspotJson != null || x.HotspotMissAssetId == retiredAssetId) &&
            !x.IsDeleted, cancellationToken: ct);
        foreach (var option in options)
        {
            var boxRetired = HotspotBox.TryParse(option.HotspotJson)?.AssetId == retiredAssetId;
            if (!boxRetired && option.HotspotMissAssetId != retiredAssetId) continue;
            if (boxRetired) option.HotspotJson = null;
            option.ResetHotspotMisses();
            _unitOfWork.Repository<ListeningInteractionOption>().Update(option);
        }
    }

    /// <summary>
    /// Lúc rảnh: định vị bù khung đồ vật cho truyện đã có tranh nhưng chưa có khung (người duyệt vừa sửa tên đồ vật hoặc
    /// mô tả, lần định vị trước bị lỗi, hoặc truyện có từ trước khi có tính năng). Bỏ qua gói phụ huynh vì manifest đã
    /// chốt danh sách media. Mỗi mục chỉ thử lại sau <see cref="HotspotRetryAfter"/>. Trượt đủ <see cref="HotspotMaxMisses"/>
    /// lần thì câu Đúng/Sai dừng hẳn, còn Tìm trong tranh của phiên bản hiện tại thử lại mỗi
    /// <see cref="ExhaustedSearchRetryAfter"/>. Bỏ qua truyện trong thùng rác. True nếu đã làm một truyện.
    /// </summary>
    public async Task<bool> BackfillListeningHotspotsAsync(CancellationToken ct = default)
    {
        if (_pictureObjectLocator is null) return false;
        var now = _clock.GetUtcNow().UtcDateTime;
        var interactions = _unitOfWork.Repository<ListeningInteraction>().Query();
        var versions = _unitOfWork.Repository<StoryVersion>().Query();
        var stories = _unitOfWork.Repository<Story>().Query();
        var searches = SearchHotspotCandidates(interactions, versions, stories).Take(50)
            .Select(x => new { x.Id, x.TargetLabel, x.SourceStart, x.StoryVersionId, x.HotspotMisses }).ToList()
            // Khóa gồm tên đồ vật và vị trí câu trích: người duyệt sửa thì được định vị ngay, không phải chờ hết thời gian chờ.
            .Select(x => (Key: $"i{x.Id}:{x.TargetLabel}:{x.SourceStart}", x.StoryVersionId, SearchId: x.Id,
                RetryAfter: x.HotspotMisses < HotspotMaxMisses ? HotspotRetryAfter : ExhaustedSearchRetryAfter)).ToList();
        var evidence = EvidenceHotspotCandidates(_unitOfWork.Repository<ListeningInteractionOption>().Query(), interactions, versions, stories)
            .Take(50)
            .Select(x => new { x.Id, x.ImageDescription, StoryVersionId = interactions
                .Where(i => i.Id == x.ListeningInteractionId).Select(i => i.StoryVersionId).First() }).ToList()
            .Select(x => (Key: $"o{x.Id}:{x.ImageDescription}", x.StoryVersionId, SearchId: 0,
                RetryAfter: HotspotRetryAfter)).ToList();
        var due = searches.Concat(evidence)
            .Where(x => !HotspotAttempts.TryGetValue(x.Key, out var last) || now - last >= x.RetryAfter).ToList();
        if (due.Count == 0) return false;
        var versionId = due[0].StoryVersionId;
        var dueNow = due.Where(x => x.StoryVersionId == versionId).ToList();
        foreach (var item in dueNow) HotspotAttempts[item.Key] = now;
        using var usage = BeginMediaUsageForVersion(versionId);
        await LocateListeningHotspotsAsync(versionId, null, ct, dueNow.Select(x => x.SearchId).ToHashSet());
        return true;
    }

    // Hai truy vấn dưới: mục ít lần trượt đi trước để mục hỏng lâu ngày không chiếm chỗ của mục mới.
    public static IQueryable<ListeningInteraction> SearchHotspotCandidates(IQueryable<ListeningInteraction> interactions,
        IQueryable<StoryVersion> versions, IQueryable<Story> stories) =>
        interactions.Where(x => !x.IsDeleted && x.ParentStoryPackageId == null && x.StorySceneId != null &&
                x.Type == ListeningInteractionType.PictureSearch && x.TargetLabel != null && x.HotspotJson == null &&
                versions.Any(v => v.Id == x.StoryVersionId && (x.HotspotMisses < HotspotMaxMisses || v.IsCurrent) &&
                    stories.Any(s => s.Id == v.StoryId && !s.IsDeleted)))
            .OrderBy(x => x.HotspotMisses).ThenBy(x => x.Id);

    public static IQueryable<ListeningInteractionOption> EvidenceHotspotCandidates(IQueryable<ListeningInteractionOption> options,
        IQueryable<ListeningInteraction> interactions, IQueryable<StoryVersion> versions, IQueryable<Story> stories) =>
        options.Where(x => !x.IsDeleted && x.HotspotJson == null && x.ImageDescription != null && x.HotspotMisses < HotspotMaxMisses &&
                interactions.Any(i => i.Id == x.ListeningInteractionId && !i.IsDeleted && i.ParentStoryPackageId == null &&
                    i.StorySceneId != null && i.Type == ListeningInteractionType.TrueFalse &&
                    versions.Any(v => v.Id == i.StoryVersionId && stories.Any(s => s.Id == v.StoryId && !s.IsDeleted))))
            .OrderBy(x => x.HotspotMisses).ThenBy(x => x.Id);

    // Tranh đã vẽ và lưu xong: lỗi khi định vị không được biến nó thành tranh hỏng.
    private async Task LocateHotspotsBeforeFinishAsync(MediaAssetGenerationTask task, CancellationToken ct)
    {
        try { await LocateListeningHotspotsAsync(task.StoryVersionId, null, ct, budget: HotspotBudget); }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Picture hotspot localization failed Task={TaskId} Version={VersionId}", task.Id, task.StoryVersionId);
            _unitOfWork.DiscardTrackedChanges();
        }
    }

    /// <param name="retryExhausted">Id các mục Tìm trong tranh đã hết lượt nhưng đến hạn thử lại.</param>
    /// <param name="budget">Tổng thời gian hỏi nhà cung cấp; hết giờ thì các mục còn lại coi như chưa có câu trả lời.</param>
    private async Task LocateListeningHotspotsAsync(int versionId, int? parentPackageId, CancellationToken ct,
        IReadOnlySet<int>? retryExhausted = null, TimeSpan? budget = null)
    {
        if (_pictureObjectLocator is null) return;
        using var providerLimit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (budget is { } limit) providerLimit.CancelAfter(limit);
        var interactions = await _unitOfWork.Repository<ListeningInteraction>().FindAsync(x =>
            x.StoryVersionId == versionId && x.ParentStoryPackageId == parentPackageId &&
            (x.Type == ListeningInteractionType.PictureSearch || x.Type == ListeningInteractionType.TrueFalse) &&
            !x.IsDeleted, cancellationToken: ct);
        if (interactions.Count == 0) return;
        var scenes = await _unitOfWork.Repository<StoryScene>().FindAsync(x =>
            x.StoryVersionId == versionId && !x.IsDeleted, cancellationToken: ct);
        var sceneIds = scenes.Select(x => x.Id).ToList();
        var beats = await _unitOfWork.Repository<IllustrationBeat>().FindAsync(x =>
            sceneIds.Contains(x.StorySceneId) && !x.IsDeleted, cancellationToken: ct);
        var assets = await _unitOfWork.Repository<MediaAsset>().FindAsync(x =>
            x.StoryVersionId == versionId && (x.ParentStoryPackageId == parentPackageId ||
                parentPackageId != null && x.ParentStoryPackageId == null) &&
            x.Type == MediaType.Illustration && x.IsCurrent && !x.IsDeleted &&
            x.Status == MediaStatus.Ready && x.ValidationStatus == ValidationStatus.Passed,
            cancellationToken: ct);
        assets = assets.OrderByDescending(x => x.ParentStoryPackageId == parentPackageId).ToArray();

        foreach (var interaction in interactions.Where(x => x.Type == ListeningInteractionType.PictureSearch))
        {
            var picture = ChildListeningContent.StoryPicture(interaction.SourceStart, scenes, beats, assets, true);
            var old = HotspotBox.TryParse(interaction.HotspotJson);
            if (picture is null || string.IsNullOrWhiteSpace(picture.Url))
            {
                if (interaction.HotspotJson is not null)
                {
                    interaction.HotspotJson = null;
                    _unitOfWork.Repository<ListeningInteraction>().Update(interaction);
                }
                continue;
            }
            if (old?.AssetId == picture.Id) continue;
            interaction.HotspotJson = null;
            var misses = interaction.HotspotMissAssetId == picture.Id ? interaction.HotspotMisses : 0;
            if (!string.IsNullOrWhiteSpace(interaction.TargetLabel) &&
                (misses < HotspotMaxMisses || retryExhausted?.Contains(interaction.Id) == true))
            {
                var (answered, box) = await TryLocateAsync(picture, interaction.TargetLabel, interaction.Id, providerLimit.Token, ct);
                if (answered && PictureSearchUnchanged(interaction))
                {
                    interaction.HotspotJson = box?.ToJson();
                    if (box is not null) interaction.ResetHotspotMisses();
                    else (interaction.HotspotMisses, interaction.HotspotMissAssetId) = (misses + 1, picture.Id);
                }
            }
            _unitOfWork.Repository<ListeningInteraction>().Update(interaction);
        }

        // Đúng/sai: tên chi tiết bằng chứng nằm ở ImageDescription của câu; định vị trên tranh của đoạn neo.
        // Không tìm thấy thì chỉ mất phần chỉ vào tranh, không chặn tương tác.
        var trueFalse = interactions.Where(x => x.Type == ListeningInteractionType.TrueFalse).ToList();
        if (trueFalse.Count > 0)
        {
            var ids = trueFalse.Select(x => x.Id).ToList();
            var options = await _unitOfWork.Repository<ListeningInteractionOption>().FindAsync(x =>
                ids.Contains(x.ListeningInteractionId) && !x.IsDeleted, cancellationToken: ct);
            foreach (var option in options)
            {
                var owner = trueFalse.First(x => x.Id == option.ListeningInteractionId);
                var picture = ChildListeningContent.StoryPicture(owner.AnchorOffset - 1, scenes, beats, assets, true);
                var old = HotspotBox.TryParse(option.HotspotJson);
                if (string.IsNullOrWhiteSpace(option.ImageDescription) || picture is null || string.IsNullOrWhiteSpace(picture.Url))
                {
                    if (option.HotspotJson is not null)
                    {
                        option.HotspotJson = null;
                        _unitOfWork.Repository<ListeningInteractionOption>().Update(option);
                    }
                    continue;
                }
                if (old?.AssetId == picture.Id) continue;
                option.HotspotJson = null;
                var misses = option.HotspotMissAssetId == picture.Id ? option.HotspotMisses : 0;
                if (misses < HotspotMaxMisses)
                {
                    var (answered, box) = await TryLocateAsync(picture, option.ImageDescription, owner.Id, providerLimit.Token, ct);
                    if (answered && EvidenceUnchanged(option))
                    {
                        option.HotspotJson = box?.ToJson();
                        if (box is not null) option.ResetHotspotMisses();
                        else (option.HotspotMisses, option.HotspotMissAssetId) = (misses + 1, picture.Id);
                    }
                }
                _unitOfWork.Repository<ListeningInteractionOption>().Update(option);
            }
        }
        await _unitOfWork.SaveChangesAsync(ct);
    }

    /// <summary>Answered = false khi chưa có câu trả lời (lỗi kho, mạng, nhà cung cấp): không tính là một lần trượt.</summary>
    private async Task<(bool Answered, HotspotBox? Box)> TryLocateAsync(MediaAsset picture, string label, int interactionId,
        CancellationToken providerCt, CancellationToken ct)
    {
        try
        {
            var image = await _mediaStorage.ReadAsync(picture.Url!, providerCt);
            var located = await _pictureObjectLocator!.LocateAsync(image, label, providerCt);
            if (located is null) return (true, null);
            var hotspot = new HotspotBox(picture.Id, located.X, located.Y, located.W, located.H);
            return (true, HotspotBox.IsValid(hotspot) ? hotspot : null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            _logger.LogWarning("Picture hotspot localization failed for interaction {InteractionId} Error={Error}", interactionId,
                error is PictureLocatorUnavailableException ? error.Message : error.GetType().Name);
            return (false, null);
        }
    }

    // Người duyệt có thể sửa trong lúc chờ nhà cung cấp trả lời: so lại với DB trước khi ghi khung.
    private bool PictureSearchUnchanged(ListeningInteraction interaction)
    {
        var now = _unitOfWork.Repository<ListeningInteraction>().Query().Where(x => x.Id == interaction.Id && !x.IsDeleted)
            .Select(x => new { x.TargetLabel, x.SourceStart }).FirstOrDefault();
        return now is not null && now.TargetLabel == interaction.TargetLabel && now.SourceStart == interaction.SourceStart;
    }

    private bool EvidenceUnchanged(ListeningInteractionOption option)
    {
        var now = _unitOfWork.Repository<ListeningInteractionOption>().Query().Where(x => x.Id == option.Id && !x.IsDeleted)
            .Select(x => x.ImageDescription).FirstOrDefault();
        return now == option.ImageDescription;
    }
}
