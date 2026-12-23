using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.ChildProfiles.Safety;
using StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;
using StoryPlatform.Application.Features.RoadmapTemplates;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Contracts.AI.Models;

namespace StoryPlatform.Application.Features.ChildRoadmaps.Services;

public class ChildRoadmapEligibility : IChildRoadmapEligibility
{
    private readonly IUnitOfWork _unitOfWork;

    public ChildRoadmapEligibility(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public Task<ChildRoadmapSkipReason?> EvaluateAsync(
        ChildProfile child, Story? story, CancellationToken cancellationToken = default) =>
        EvaluateCoreAsync(child, story, false, cancellationToken);

    public Task<ChildRoadmapSkipReason?> EvaluateForParentSelectionAsync(
        ChildProfile child, Story? story, CancellationToken cancellationToken = default) =>
        EvaluateCoreAsync(child, story, true, cancellationToken);

    public async Task<string?> DescribeBlockedTopicAsync(
        ChildProfile child, Story story, CancellationToken cancellationToken = default)
    {
        var childId = child.Id;
        var policy = await _unitOfWork.Repository<SafetyPolicy>().FirstOrDefaultAsync(
            existing => existing.ChildProfileId == childId && !existing.IsDeleted, cancellationToken: cancellationToken);
        if (policy == null) return null;
        var policyId = policy.Id;
        var rules = await _unitOfWork.Repository<SafetyPolicyCategory>().FindAsync(
            rule => rule.SafetyPolicyId == policyId, cancellationToken: cancellationToken);
        var storyId = story.Id;
        var topicIds = (await _unitOfWork.Repository<StoryCategory>().FindAsync(
                link => link.StoryId == storyId, cancellationToken: cancellationToken))
            .Select(link => link.ContentCategoryId).Distinct().ToList();
        var stopped = topicIds.Where(id => !SafetyPolicyEvaluator.IsCategoryPermitted(id, rules)).ToList();
        if (stopped.Count == 0) return null;

        var names = (await _unitOfWork.Repository<ContentCategory>().FindAsync(
                category => stopped.Contains(category.Id), cancellationToken: cancellationToken))
            .ToDictionary(category => category.Id, category => category.DisplayName);
        string Names(IEnumerable<int> ids) => string.Join(", ", ids.Select(id => names.GetValueOrDefault(id) ?? $"#{id}").Order());
        var blocked = stopped.Where(id => rules.Any(rule => rule.ContentCategoryId == id && rule.Rule == PolicyRule.Blocked)).ToList();
        if (blocked.Count > 0) return $"Truyện có chủ đề {Names(blocked)} mà bạn đã chặn với bé này.";
        return stopped.Count == 1
            ? $"Chủ đề {Names(stopped)} chưa được cho phép với bé này. Bật “Cho phép” cho chủ đề này ở tab An toàn để bé đọc được."
            : $"Các chủ đề {Names(stopped)} chưa được cho phép với bé này. Bật “Cho phép” cho các chủ đề này ở tab An toàn để bé đọc được.";
    }

    public async Task<IReadOnlySet<int>> FindEligibleIdsAsync(
        ChildProfile child, IReadOnlyCollection<Story> stories, CancellationToken cancellationToken = default)
    {
        var candidates = stories.Where(story => AvailabilityProblem(story, false) == null).ToList();
        var otherAgeIds = candidates.Where(story => !RoadmapAge.Matches(story, child)).Select(story => story.Id).ToList();
        if (otherAgeIds.Count > 0)
        {
            var selected = await ParentStorySelection.FindStoryIdsAsync(_unitOfWork, child.Id, otherAgeIds, cancellationToken);
            var wrongAge = otherAgeIds.Where(id => !selected.Contains(id)).ToHashSet();
            candidates.RemoveAll(story => wrongAge.Contains(story.Id));
        }

        if (candidates.Count == 0)
        {
            return new HashSet<int>();
        }

        var childId = child.Id;
        var policy = await _unitOfWork.Repository<SafetyPolicy>().FirstOrDefaultAsync(
            existing => existing.ChildProfileId == childId && !existing.IsDeleted,
            cancellationToken: cancellationToken);
        if (policy == null)
        {
            return candidates.Select(story => story.Id).ToHashSet();
        }

        var policyId = policy.Id;
        var rules = await _unitOfWork.Repository<SafetyPolicyCategory>().FindAsync(
            rule => rule.SafetyPolicyId == policyId, cancellationToken: cancellationToken);
        // List, không phải mảng: EF Core trên .NET 10 không dịch được int[].Contains.
        var storyIds = candidates.Select(story => story.Id).ToList();
        var topics = (await _unitOfWork.Repository<StoryCategory>().FindAsync(
                link => storyIds.Contains(link.StoryId), cancellationToken: cancellationToken))
            .ToLookup(link => link.StoryId, link => link.ContentCategoryId);
        return candidates.Where(story => PolicyProblem(policy, rules, topics[story.Id], story) == null)
            .Select(story => story.Id).ToHashSet();
    }

    /// <summary>Phần quy tắc chỉ cần chính truyện đó, chưa xét tuổi và chính sách an toàn.</summary>
    private static ChildRoadmapSkipReason? AvailabilityProblem(Story? story, bool parentSelected)
    {
        if (story == null || story.IsDeleted)
        {
            return ChildRoadmapSkipReason.SourceDeleted;
        }

        // Family editor packages are delivered only through pinned family confirmations.
        // Ready media must not open the legacy roadmap reader for this separate workflow.
        // Phụ huynh chọn tay vào lộ trình thì ChildRoadmapService kiểm riêng gói đã xác nhận; mọi đường khác vẫn chặn.
        if (!parentSelected && StoryPlatform.Application.Common.ParentStoryContext.IsEditorStory(story))
            return ChildRoadmapSkipReason.StoryUnavailable;

        return RoadmapNeedsUpdate.IsReadableNow(story) ? null : ChildRoadmapSkipReason.StoryUnavailable;
    }

    /// <summary>Phần quy tắc theo chính sách an toàn của bé: chủ đề trước, độ dài sau.</summary>
    private static ChildRoadmapSkipReason? PolicyProblem(
        SafetyPolicy policy, IReadOnlyList<SafetyPolicyCategory> rules, IEnumerable<int> categoryIds, Story story)
    {
        if (categoryIds.Any(id => !SafetyPolicyEvaluator.IsCategoryPermitted(id, rules)))
        {
            return ChildRoadmapSkipReason.BlockedTopic;
        }

        return policy.MaxStoryLength > 0 && StoryWordCounter.Count(story.Content ?? string.Empty) > policy.MaxStoryLength
            ? ChildRoadmapSkipReason.TooLong
            : null;
    }

    private async Task<ChildRoadmapSkipReason?> EvaluateCoreAsync(
        ChildProfile child, Story? story, bool parentSelected, CancellationToken cancellationToken)
    {
        if (AvailabilityProblem(story, parentSelected) is { } unavailable)
        {
            return unavailable;
        }

        if (!RoadmapAge.Matches(story!, child) && !parentSelected
            && !await ParentStorySelection.ExistsAsync(_unitOfWork, child.Id, story!.Id, cancellationToken))
        {
            return ChildRoadmapSkipReason.WrongAge;
        }

        var childId = child.Id;
        var policy = await _unitOfWork.Repository<SafetyPolicy>().FirstOrDefaultAsync(
            existing => existing.ChildProfileId == childId && !existing.IsDeleted,
            cancellationToken: cancellationToken);
        if (policy == null)
        {
            return null;
        }

        var policyId = policy.Id;
        var rules = await _unitOfWork.Repository<SafetyPolicyCategory>().FindAsync(
            rule => rule.SafetyPolicyId == policyId, cancellationToken: cancellationToken);
        var storyId = story!.Id;
        var links = await _unitOfWork.Repository<StoryCategory>().FindAsync(
            link => link.StoryId == storyId, cancellationToken: cancellationToken);
        return PolicyProblem(policy, rules, links.Select(link => link.ContentCategoryId), story);
    }
}
