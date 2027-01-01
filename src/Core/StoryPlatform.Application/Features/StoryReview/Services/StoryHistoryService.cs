using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.StoryReview.Services;

public sealed record SavedStoryVersion(int Id, int VersionNo, string Title, string EditType,
    DateTime CreatedAt, bool IsCurrent, string? Content, string? Lesson, bool ShowInList = true, string? LessonMessage = null);

public sealed class StoryHistoryService(IUnitOfWork db)
{
    private async Task CheckAsync(int actor, int storyId, StoryScope scope, CancellationToken ct)
    {
        var story = await db.Repository<Story>().GetByIdAsync(storyId, ct);
        if (story == null || story.IsDeleted || story.TrashedAt != null || story.WorkspaceRemovedAt != null ||
            story.Scope != scope || story.AuthorUserId != actor)
            throw new NotFoundException("Story", storyId);
        if (scope == StoryScope.Creator && story.Source == StorySource.Ai)
            await GenerationStoryAccess.AuthorizeCreatorAsync(db, story, actor, ct);
        if (scope == StoryScope.Parent && !ParentStoryContext.UsesFamilyPackages(story) &&
            !await ChildOwnership.IsOwnerAsync(db, story.ChildProfileId, actor, ct))
            throw new NotFoundException("Story", storyId);
    }

    /// <summary>
    /// Bản AI viết được lưu trước khi kiểm tra xong. Bản trượt an toàn, trượt chất lượng hoặc còn chờ kiểm duyệt viên chưa từng là bản
    /// của truyện nên không được cho xem. Bản đã dùng luôn có job học liệu hoặc tranh, giọng đọc đi sau, hoặc job viết đã qua bước chốt nội dung.
    /// </summary>
    private async Task<HashSet<int>> UnusedAiDraftIdsAsync(IReadOnlyCollection<StoryVersion> versions, CancellationToken ct)
    {
        var drafts = versions.Where(v => !v.IsCurrent && v.EditorUserId == null && v.BaseVersionId != null &&
                v.EditType is (VersionEditType.Initial or VersionEditType.AiRefined))
            .Select(v => v.Id).ToHashSet();
        if (drafts.Count == 0) return drafts;
        var ids = drafts.ToList();
        var jobs = await db.Repository<StoryGenerationJob>().FindAsync(
            j => j.StoryVersionId != null && ids.Contains(j.StoryVersionId.Value), cancellationToken: ct);
        drafts.ExceptWith(jobs.Where(WasUsed).Select(j => j.StoryVersionId!.Value));
        return drafts;
    }

    private static bool WasUsed(StoryGenerationJob job) => job.Operation switch
    {
        GenerationJobOperation.GenerateContent => job.Status == GenerationJobStatus.Completed || job.Stage == JobStage.ContentStable,
        GenerationJobOperation.GrayZoneCheck => false,
        _ => true
    };

    public async Task<List<SavedStoryVersion>> ListAsync(int actor, int storyId, StoryScope scope, CancellationToken ct)
    {
        await CheckAsync(actor, storyId, scope, ct);
        var versions = await db.Repository<StoryVersion>().FindAsync(
            v => v.StoryId == storyId && !v.IsDeleted && v.Content != null && v.Content != "", cancellationToken: ct);
        var hidden = await UnusedAiDraftIdsAsync(versions, ct);
        var visible = versions.Where(v => !hidden.Contains(v.Id)).OrderByDescending(v => v.VersionNo).ToList();
        // Truyện riêng của phụ huynh không công khai nên vẫn đánh số theo từng lần lưu.
        var numbers = scope == StoryScope.Creator
            ? await PublicVersionNumbers.LoadAsync(db, [storyId], ct)
            : visible.ToDictionary(v => v.Id, v => v.VersionNo);
        // Vẫn trả đủ các bản để so sánh với bản bị yêu cầu sửa; danh sách chọn chỉ hiện một bản cho mỗi số.
        var listed = PublicVersionNumbers.OnePerNumber(visible, numbers).Select(v => v.Id).ToHashSet();
        return visible.Select(v => new SavedStoryVersion(v.Id, numbers.GetValueOrDefault(v.Id, v.VersionNo), v.Title,
            v.EditType.ToString(), v.CreatedAt, v.IsCurrent, v.Content, v.Lesson, listed.Contains(v.Id), v.LessonMessage)).ToList();
    }

    public async Task<PublicVersionComparisonDto> CompareAsync(int actor, int storyId, StoryScope scope,
        int from, int to, CancellationToken ct)
    {
        await CheckAsync(actor, storyId, scope, ct);
        var pair = await db.Repository<StoryVersion>().FindAsync(
            v => v.StoryId == storyId && !v.IsDeleted && (v.Id == from || v.Id == to), cancellationToken: ct);
        if (pair.Count != 2 || pair.Any(v => string.IsNullOrWhiteSpace(v.Content)) ||
            (await UnusedAiDraftIdsAsync(pair, ct)).Count > 0)
            throw new NotFoundException("StoryVersion");
        var older = pair.Single(v => v.Id == from);
        var newer = pair.Single(v => v.Id == to);
        if (older.VersionNo >= newer.VersionNo) throw new BadRequestException("Hãy chọn bản cũ trước bản mới.");

        async Task<PublicVersionSnapshot> Read(StoryVersion version)
        {
            var snapshot = await PublicVersionSnapshot.LoadAsync(db, version, ct);
            // Recipient-specific packages do not belong to the author's base story.
            return snapshot with
            {
                Quizzes = snapshot.Quizzes.Where(q => !q.IsDeleted && q.ParentStoryPackageId == null).ToList(),
                Vocabulary = snapshot.Vocabulary.Where(w => !w.IsDeleted && w.ParentStoryPackageId == null).ToList(),
                Listening = snapshot.Listening.Where(i => i.ParentStoryPackageId == null).ToList(),
                Assets = snapshot.Assets.Where(a => !a.IsDeleted && a.ParentStoryPackageId == null).ToList()
            };
        }
        var olderSnapshot = await Read(older);
        var newerSnapshot = await Read(newer);
        var result = PublicVersionComparer.Compare(olderSnapshot, newerSnapshot);
        result.Against = "saved";
        if (scope == StoryScope.Creator)
        {
            var numbers = await PublicVersionNumbers.LoadAsync(db, [storyId], ct);
            result.BaseVersionNo = numbers.GetValueOrDefault(older.Id, older.VersionNo);
            result.CurrentVersionNo = numbers.GetValueOrDefault(newer.Id, newer.VersionNo);
            var latestRound = await new ModerationFindingService(db).ListLatestRoundAsync(storyId, ct);
            FindingChangeMarker.AddDescriptionChange(result, latestRound, newerSnapshot);
            result.FindingMarks = FindingChangeMarker.Build(latestRound, olderSnapshot, newerSnapshot, result);
        }
        return result;
    }
}
