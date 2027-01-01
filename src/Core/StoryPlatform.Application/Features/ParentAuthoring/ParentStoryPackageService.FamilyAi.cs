using System.Text.Json;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ContentGeneration.Quality;
using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ParentAuthoring;

public sealed record FamilyStorySuitability(int ChildProfileId, int? Age, int? ReadingLevel, string[] Issues,
    string[] ListeningTypes, string? ListeningNote);

public sealed record FamilyAiStoryWorkspace(int StoryId, int? StoryVersionId, string RevisionToken, string Title, string? Content,
    bool IsFinalized, bool ListeningRequired, int[] ChildProfileIds, FamilyStorySuitability[] Suitability,
    ParentFamilyConfirmationDto[] Grants);

public sealed partial class ParentStoryPackageService
{
    private const string ChildNotActive = "CHILD_NOT_ACTIVE";

    public async Task<FamilyAiStoryWorkspace> GetFamilyAiWorkspaceAsync(int actor, int storyId, CancellationToken ct)
    {
        var story = await Owner(actor, storyId, ct);
        if (!ParentStoryContext.IsFamilyAiStory(story)) throw new NotFoundException("Story", storyId);
        var version = await uow.Repository<StoryVersion>().FirstOrDefaultAsync(x => x.StoryId == storyId && x.IsCurrent && !x.IsDeleted, cancellationToken: ct);
        var ready = story.Status == StoryStatus.ContentReview && !string.IsNullOrWhiteSpace(version?.Content);
        var grants = await uow.Repository<ParentStoryOperation>().FindAsync(x => x.StoryId == storyId &&
            x.Kind == "FamilyConfirmation" && x.ParentStoryPackageId != null && x.RevokedAt == null && !x.IsDeleted, cancellationToken: ct);
        return new(story.Id, version?.Id, story.AuthoringRevisionToken, version?.Title ?? story.Title ?? "Truyện chưa đặt tên",
            ready ? version!.Content : null, await IsContentFinalizedAsync(uow, storyId, ct),
            story.OutputMode == StoryOutputMode.Learning, ParentStoryContext.FamilyAudienceChildIds(story),
            ready ? await AssessFamilyAiStoryAsync(actor, story, version!, ct) : [],
            grants.Select(grant => JsonSerializer.Deserialize<ParentFamilyConfirmationDto>(grant.ResultJson, Json)!).ToArray());
    }

    public Task<bool> RevokePackageGrantAsync(int actor, int storyId, ParentFamilyRevokeRequest request, CancellationToken ct) =>
        Command(actor, storyId, "parent-package-revoke", request, async story =>
        {
            await Source(story, request, ct);
            var grant = await uow.Repository<ParentStoryOperation>().GetByIdAsync(request.ConfirmationId, ct);
            if (grant is not { Kind: "FamilyConfirmation", IsDeleted: false, ParentStoryPackageId: not null, ChildProfileId: int childId } || grant.StoryId != storyId)
                throw new NotFoundException("Family confirmation", request.ConfirmationId);
            // Cho phép chủ sở hữu thu hồi quyền đọc kể cả khi hồ sơ bé đã tạm dừng, lưu trữ hoặc đã xoá,
            // tránh khoá vĩnh viễn thao tác mở lại hoặc huỷ truyện chung.
            var child = await uow.Repository<ChildProfile>().GetByIdAsync(childId, ct);
            if (child is null || child.OwnerUserId != actor)
                throw new ForbiddenException("Bạn không có quyền với hồ sơ trẻ này.");
            grant.RevokedAt ??= DateTime.UtcNow;
            uow.Repository<ParentStoryOperation>().Update(grant);
            return true;
        }, ct);

    private async Task<FamilyStorySuitability[]> AssessFamilyAiStoryAsync(int actor, Story story, StoryVersion version, CancellationToken ct)
    {
        var content = version.Content!;
        var source = string.Join('\n', version.Title, content, version.Lesson, version.LessonMessage);
        var words = StoryWordCounter.Count(content);
        var blocks = new StoryBlockParser().Parse(content);
        var plans = new Dictionary<int, ListeningInteractionPlan>();
        var results = new List<FamilyStorySuitability>();
        foreach (var id in ParentStoryContext.FamilyAudienceChildIds(story))
        {
            // Hồ sơ đã xoá bị guard báo là không có quyền, nên xét trạng thái trước để cùng một mã với tạm dừng và lưu trữ.
            var child = await uow.Repository<ChildProfile>().GetByIdAsync(id, ct);
            if (child is null or { IsDeleted: true } or { Status: not ChildProfileStatus.Active })
            {
                results.Add(new(id, null, null, [ChildNotActive], [], null));
                continue;
            }

            ParentPackageAudience audience;
            try
            {
                audience = await ParentPackageContext.CaptureAsync(uow, guard, actor, id, ct, learningOptions: learningOptions);
            }
            catch (AppException error)
            {
                results.Add(new(id, null, null, [error.ErrorCode ?? error.Message], [], null));
                continue;
            }

            var profile = audience.Profile;
            var issues = new List<string>();
            if (!audience.ConsentValid) issues.Add("CONSENT_REQUIRED");
            if (story.Language != profile.Language) issues.Add("LANGUAGE_CONTEXT_MISMATCH");
            if (words > profile.MaximumLength) issues.Add("STORY_TOO_LONG");
            if (!ReadabilityCalculator.EvaluateForProfile(content, profile.Language, profile.ReadingLevel, profile.ReadabilityScoreThreshold).Passed)
                issues.Add("READABILITY_POLICY_NOT_MET");
            if ((profile.BlockedCategoryTerms ?? []).Any(term => LearningArtifactGrounding.ContainsTerm(source, term)))
                issues.Add("BLOCKED_CATEGORY");
            if (profile.SafetyScoreThreshold is decimal minimum && (version.SafetyScore is null || version.SafetyScore < minimum))
                issues.Add("CONTENT_SAFETY_NOT_PASSED");

            ListeningInteractionPlan? plan = null;
            if (audience.AllowInteractiveStories && ListeningAgeSets.HasOwnSet(audience.ChildAge) && audience.ChildAge is int age)
            {
                if (!plans.TryGetValue(age, out plan)) plans[age] = plan = ListeningInteractionPlanner.Create(age, blocks);
            }
            if (story.OutputMode == StoryOutputMode.Learning && (plan is null || plan.Items.Count == 0))
                issues.Add("LISTENING_PLAN_INFEASIBLE");

            results.Add(new(id, audience.ChildAge, profile.ReadingLevel, issues.ToArray(),
                plan?.Items.Select(item => item.Type.ToString()).ToArray() ?? [], plan?.ShortfallReason));
        }
        return results.ToArray();
    }

    private static void EnsureFamilyAiPackageSelection(Story story, int childId, ParentPackageComponents components)
    {
        if (!ParentStoryContext.IsFamilyAiStory(story)) return;
        if (story.Status != StoryStatus.ContentReview) throw new ConflictException("FAMILY_AI_CONTENT_NOT_READY");
        if (!ParentStoryContext.FamilyAudienceChildIds(story).Contains(childId))
            throw new BadRequestException("FAMILY_PACKAGE_RECIPIENT_NOT_SELECTED");
        if (story.OutputMode == StoryOutputMode.Learning && !components.Listening)
            throw new BadRequestException("FAMILY_PACKAGE_LISTENING_REQUIRED");
    }
}
