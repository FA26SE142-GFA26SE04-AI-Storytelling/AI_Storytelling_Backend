using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.RoadmapTemplates.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.RoadmapTemplates;

public static class RoadmapTemplatePolicy
{
    public const int MaxNameLength = 200;
    public const int MaxDescriptionLength = 2000;
    public const int MaxOutcomeGoalLength = 500;
    /// <summary>Dưới số truyện này mỗi kỹ năng chỉ cảnh báo "Dữ liệu đánh giá ít" (tối thiểu 5 lượt).</summary>
    public const int MinStoriesPerSkillForEvidence = 5;
    public const int MinReadingLevel = 1;
    public const int MaxReadingLevel = 5;
    public const int MinDays = 1;
    public const int MaxDays = 30;
}

public static class RoadmapAge
{
    public static string ToText(AgeBand ageBand) => ageBand == AgeBand.Age_6_8 ? "6-8" : "9-10";

    /// <summary>
    /// Truyện hợp độ tuổi của bé: cả hai có tuổi cụ thể thì phải bằng nhau; thiếu một bên (dữ liệu cũ) thì so theo nhóm tuổi.
    /// Truyện riêng của chính bé (Parent, ChildProfileId khớp) không bị lọc tuổi, kể cả khi bé đã lên tuổi mới.
    /// </summary>
    public static bool Matches(Story story, ChildProfile child) =>
        (story.Scope == StoryScope.Parent && story.ChildProfileId == child.Id)
        || (story.TargetAge.HasValue && child.Age.HasValue
            ? story.TargetAge == child.Age
            : story.AgeBand == ToText(child.AgeBand));

    public static AgeBand? Parse(string? ageBand)
    {
        var trimmed = ageBand?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed switch
        {
            "6-8" => AgeBand.Age_6_8,
            "9-10" => AgeBand.Age_9_10,
            _ => throw new BadRequestException("Độ tuổi phải là 6-8 hoặc 9-10.")
        };
    }
}

/// <summary>Chủ đề của bộ truyện mẫu (bảng nối reading_roadmap_categories).</summary>
public static class RoadmapCategories
{
    public const int MaxPerRoadmap = 5;

    public static RoadmapCategoryDto ToDto(ContentCategory category) => new()
    {
        Id = category.Id,
        Code = category.Code,
        DisplayName = category.DisplayName,
        Group = category.Group.ToString()
    };

    /// <summary>Chủ đề của từng bộ, theo thứ tự đã chọn; bỏ qua chủ đề không còn tồn tại.</summary>
    public static async Task<Dictionary<int, List<RoadmapCategoryDto>>> LoadAsync(
        IUnitOfWork unitOfWork, IReadOnlyCollection<int> roadmapIds, CancellationToken cancellationToken)
    {
        var links = await unitOfWork.Repository<ReadingRoadmapCategory>().FindAsync(
            link => roadmapIds.Contains(link.ReadingRoadmapId) && !link.IsDeleted,
            cancellationToken: cancellationToken);
        var categoryIds = links.Select(link => link.ContentCategoryId).Distinct().ToList();
        var categories = (await unitOfWork.Repository<ContentCategory>().FindAsync(
                category => categoryIds.Contains(category.Id), cancellationToken: cancellationToken))
            .ToDictionary(category => category.Id);
        return links.GroupBy(link => link.ReadingRoadmapId).ToDictionary(
            group => group.Key,
            group => group.OrderBy(link => link.Id)
                .Where(link => categories.ContainsKey(link.ContentCategoryId))
                .Select(link => ToDto(categories[link.ContentCategoryId])).ToList());
    }
}

public static class RoadmapEligibility
{
    public static bool IsEligible(Story? story) =>
        story != null
        && !story.IsDeleted
        && story.Scope == StoryScope.Creator
        && story.IsPublished
        && story.Status == StoryStatus.Ready
        && story.ArchivedAt == null;
}
