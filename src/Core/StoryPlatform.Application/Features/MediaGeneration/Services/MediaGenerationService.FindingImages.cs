using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

public sealed partial class MediaGenerationService
{
    private Task<int> CountFindingRegenerationsAsync(int findingId, CancellationToken ct) =>
        _unitOfWork.Repository<MediaAsset>().CountAsync(x => x.ModerationFindingId == findingId && x.Status != MediaStatus.Failed && !x.IsDeleted, ct);

    public async Task<FindingImageOptionsDto> GetFindingImageOptionsAsync(int userId, int storyId, int findingId, CancellationToken ct = default)
    {
        var story = await LoadAuthorizedStoryAsync(userId, storyId, ct);
        EnsureFindingAuthor(story);
        var finding = await LoadImageFindingAsync(storyId, findingId, ct);
        var used = await CountFindingRegenerationsAsync(finding.Id, ct);
        var max = _aiFix.EffectiveMaxImageRegenerationsPerFinding;
        var draft = await _unitOfWork.Repository<StoryVersion>().FirstOrDefaultAsync(
            x => x.StoryId == storyId && x.IsCurrent && !x.IsDeleted, cancellationToken: ct);

        FindingImageOptionsDto Blocked(string code) =>
            new(false, code, used, max, draft?.Id, draft?.MediaState.MediaPackageRevision,
                draft is null ? null : MediaPackageConfirmation.IsConfirmed(draft), []);

        if (story.IsPublished || draft is null || !IsOpenDraft(draft, finding)) return Blocked(AiFixErrors.RevisionRequired);
        if (story.Status is not (StoryStatus.MediaReview or StoryStatus.Ready)) return Blocked(AiFixErrors.MediaNotReady);
        var scene = await MapDraftSceneAsync(finding, draft, ct);
        if (scene is null) return Blocked(AiFixErrors.TargetChanged);
        if (used >= max) return Blocked(AiFixErrors.AttemptsExhausted);

        var beats = (await _unitOfWork.Repository<IllustrationBeat>().FindAsync(
            x => x.StorySceneId == scene.Id && !x.IsDeleted, cancellationToken: ct)).OrderBy(x => x.BeatOrder).ToList();
        var assets = await _unitOfWork.Repository<MediaAsset>().FindAsync(
            x => x.StoryVersionId == draft.Id && !x.IsDeleted && x.IsCurrent && x.Type == MediaType.Illustration && x.ParentStoryPackageId == null
                 && x.IllustrationBeatId != null, cancellationToken: ct);
        var items = beats
            .Select(b => (Beat: b, Asset: assets.FirstOrDefault(a => a.IllustrationBeatId == b.Id)))
            .Where(x => x.Asset is not null && x.Asset.Status == MediaStatus.Ready)
            .Select(x => new FindingImageOptionItem(x.Beat.Id, x.Beat.BeatOrder, x.Beat.VisualFocus, x.Asset!.Id))
            .ToList();
        if (items.Count == 0) return Blocked(AiFixErrors.MediaNotReady);
        return new(true, null, used, max, draft.Id, draft.MediaState.MediaPackageRevision, MediaPackageConfirmation.IsConfirmed(draft), items);
    }

    public Task RegenerateIllustrationForFindingAsync(int userId, int storyId, int findingId,
        FindingImageRegenerationRequest input, CancellationToken ct = default) =>
        RegenerateAsync(userId, storyId, input.BeatId, MediaType.Illustration,
            new RegenerateMediaRequest(input.StoryVersionId, input.PackageRevision, input.ExpectedConfirmed, input.OperationId),
            ct, findingId);

    // LoadAuthorizedStoryAsync đã kiểm tra tài khoản và chủ truyện. Quyền media dùng chung còn có phụ huynh.
    private static void EnsureFindingAuthor(Story story)
    {
        if (story.Scope != StoryScope.Creator) throw new ForbiddenException();
        CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
    }

    // Chạy sau khi lấy khóa truyện, cùng giao dịch với việc ghi ảnh ứng viên.
    private async Task<ModerationReviewFinding> ValidateImageFindingAsync(Story story, StoryVersion draft,
        int findingId, int beatId, CancellationToken ct)
    {
        var finding = await LoadImageFindingAsync(story.Id, findingId, ct);
        if (story.IsPublished || !IsOpenDraft(draft, finding)) throw AiFixErrors.Conflict(AiFixErrors.RevisionRequired);
        if (story.Status is not (StoryStatus.MediaReview or StoryStatus.Ready)) throw AiFixErrors.Conflict(AiFixErrors.MediaNotReady);
        var scene = await MapDraftSceneAsync(finding, draft, ct) ?? throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
        if (!await _unitOfWork.Repository<IllustrationBeat>().ExistsAsync(
                x => x.Id == beatId && x.StorySceneId == scene.Id && !x.IsDeleted, ct))
            throw new NotFoundException("Illustration beat", beatId);
        if (await CountFindingRegenerationsAsync(findingId, ct) >= _aiFix.EffectiveMaxImageRegenerationsPerFinding)
            throw AiFixErrors.Conflict(AiFixErrors.AttemptsExhausted);
        return finding;
    }

    /// <summary>Mục lỗi ảnh còn hiệu lực: thuộc truyện, đúng loại, và nằm trong vòng yêu cầu sửa mới nhất.</summary>
    private async Task<ModerationReviewFinding> LoadImageFindingAsync(int storyId, int findingId, CancellationToken ct)
    {
        var finding = await _unitOfWork.Repository<ModerationReviewFinding>().FirstOrDefaultAsync(
            x => x.Id == findingId && x.StoryId == storyId && !x.IsDeleted, cancellationToken: ct)
            ?? throw new NotFoundException("Finding", findingId);
        if (finding.PartType != PublicReviewRequirements.SceneImagePart)
            throw new BadRequestException(AiFixErrors.PartNotSupported, AiFixErrors.PartNotSupported);
        var latest = await new ModerationFindingService(_unitOfWork).ListLatestRoundAsync(storyId, ct);
        if (latest.All(x => x.Id != finding.Id))
            throw new ConflictException(ModerationFindingService.NotEditable, ModerationFindingService.NotEditable);
        return finding;
    }

    private static bool IsOpenDraft(StoryVersion draft, ModerationReviewFinding finding) =>
        draft.Id != finding.StoryVersionId && draft.Moderation.ReviewStatus == VersionReviewStatus.None
        && draft.Moderation.ReviewSubmittedAt == null;

    /// <summary>Cảnh của bản nháp cùng SceneIndex với cảnh bị đánh dấu, chỉ khi hai bản có cùng số cảnh.</summary>
    private async Task<StoryScene?> MapDraftSceneAsync(ModerationReviewFinding finding, StoryVersion draft, CancellationToken ct)
    {
        var reviewedScenes = await _unitOfWork.Repository<StoryScene>().FindAsync(
            x => x.StoryVersionId == finding.StoryVersionId && !x.IsDeleted, cancellationToken: ct);
        var draftScenes = await _unitOfWork.Repository<StoryScene>().FindAsync(
            x => x.StoryVersionId == draft.Id && !x.IsDeleted, cancellationToken: ct);
        var flagged = reviewedScenes.FirstOrDefault(x => x.Id == finding.PartId);
        if (flagged is null || draftScenes.Count == 0 || reviewedScenes.Count != draftScenes.Count) return null;
        return draftScenes.FirstOrDefault(x => x.SceneIndex == flagged.SceneIndex);
    }
}
