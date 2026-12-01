using StoryPlatform.Application.Common.Exceptions;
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
    public const int MaxReadingLevel = 10;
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
