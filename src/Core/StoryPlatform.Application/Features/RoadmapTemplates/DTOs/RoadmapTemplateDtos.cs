using System.Text.Json.Serialization;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.RoadmapTemplates.DTOs;

public class SaveRoadmapRequestDto
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    /// <summary>Tùy chọn; nếu gửi phải khớp nhóm tuổi của TargetAge.</summary>
    public string? AgeBand { get; set; }
    /// <summary>Danh sách chủ đề của bộ: từ 1 đến số tối đa Admin cấu hình (Roadmap_MaxCategories), đều đang hoạt động.</summary>
    public List<int> CategoryIds { get; set; } = new();
    public int ReadingLevelMin { get; set; }
    public int ReadingLevelMax { get; set; }
    public int DefaultDaysPerStory { get; set; } = 1;
    public int? TargetAge { get; set; }
    public string? Domain { get; set; }
    public List<string> SkillCodes { get; set; } = new();
    public string? OutcomeGoal { get; set; }
}

public class RoadmapSkillDto
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ScoringMode { get; set; } = string.Empty;
    public List<string> InteractionTypes { get; set; } = new();
}

public class RoadmapDomainDto
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public List<RoadmapSkillDto> Skills { get; set; } = new();
}

public class RoadmapSkillCatalogDto
{
    public int Age { get; set; }
    public List<RoadmapDomainDto> Domains { get; set; } = new();
}

public static class RoadmapSkillDtos
{
    public static RoadmapSkillDto From(RoadmapSkill skill) => new()
    {
        Code = skill.Code,
        Name = skill.Name,
        ScoringMode = skill.Mode.ToString(),
        InteractionTypes = skill.InteractionTypes.Select(type => type.ToString()).ToList()
    };

    public static RoadmapDomainDto Domain(SkillDomain domain) =>
        new() { Code = domain.ToString(), Name = RoadmapSkillCatalog.DomainName(domain) };

    public static RoadmapDomainDto? DomainOrNull(SkillDomain? domain) => domain is { } value ? Domain(value) : null;

    /// <summary>Danh mục kỹ năng của một tuổi (6–10), gom theo lĩnh vực.</summary>
    public static RoadmapSkillCatalogDto Catalog(int age)
    {
        var skills = RoadmapSkillCatalog.ForAge(age);
        return new RoadmapSkillCatalogDto
        {
            Age = age,
            Domains = RoadmapSkillCatalog.DomainsForAge(age).Select(domain =>
            {
                var dto = Domain(domain);
                dto.Skills = skills.Where(skill => skill.Domain == domain).Select(From).ToList();
                return dto;
            }).ToList()
        };
    }

    /// <summary>Kỹ năng theo thứ tự danh mục; mã không còn trong danh mục bị bỏ.</summary>
    public static List<RoadmapSkillDto> ForCodes(IEnumerable<string> codes)
    {
        var set = codes.ToHashSet();
        return RoadmapSkillCatalog.All.Where(skill => set.Contains(skill.Code)).Select(From).ToList();
    }
}

public class RoadmapCategoryDto
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    /// <summary>Nhóm nhãn: Genre, LifeValue, Learning hoặc SafetyWarning.</summary>
    public string Group { get; set; } = string.Empty;
}

public class RoadmapStoryDto
{
    public int StoryId { get; set; }
    public int Position { get; set; }
    public int? Days { get; set; }
    public string? Title { get; set; }
    public string AgeBand { get; set; } = string.Empty;
    public int? ReadingLevel { get; set; }
    public bool IsEligible { get; set; }
    /// <summary>Link ảnh bìa đã ký (tham chiếu hỏng hoặc chưa có bìa → null).</summary>
    public string? CoverImageUrl { get; set; }
    public string? Phase { get; set; }
    public string? FocusInteractionType { get; set; }
    /// <summary>Truyện có tương tác trọng tâm dùng được cho tuổi đích của bộ.</summary>
    public bool FocusReady { get; set; }
}

public class RoadmapCheckDto
{
    public string Code { get; set; } = string.Empty;
    public bool Passed { get; set; }
    public string Message { get; set; } = string.Empty;
    public int? RelatedRoadmapId { get; set; }
    /// <summary>Chỉ cảnh báo: không chặn gửi duyệt.</summary>
    public bool IsWarning { get; set; }
}

public class RoadmapDetailDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string AgeBand { get; set; } = string.Empty;
    public List<RoadmapCategoryDto> Categories { get; set; } = new();
    public int ReadingLevelMin { get; set; }
    public int ReadingLevelMax { get; set; }
    public int DefaultDaysPerStory { get; set; }
    public int? TargetAge { get; set; }
    public RoadmapDomainDto? Domain { get; set; }
    public string? OutcomeGoal { get; set; }
    public List<RoadmapSkillDto> Skills { get; set; } = new();
    public string Status { get; set; } = string.Empty;
    public int CreatedByUserId { get; set; }
    public string? CreatedByName { get; set; }
    public bool IsMine { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public DateTime? PublishedAt { get; set; }
    public int? ClonedFromId { get; set; }
    public List<RoadmapStoryDto> Stories { get; set; } = new();
    public List<RoadmapCheckDto> Checks { get; set; } = new();
    public bool CanSubmit { get; set; }
    public RoadmapLastReviewDto? LastReview { get; set; }
    public bool NeedsUpdate { get; set; }
    public List<int> RetiredStoryIds { get; set; } = new();
}

public class CandidateQueryDto
{
    public string? AgeBand { get; set; }
    /// <summary>Có thì lọc theo nhóm tuổi của tuổi này và trả ReadyInteractionTypes.</summary>
    public int? TargetAge { get; set; }
    /// <summary>Cần TargetAge: chỉ trả truyện có loại tương tác này dùng được.</summary>
    public string? InteractionType { get; set; }
    public int? ReadingLevelMin { get; set; }
    public int? ReadingLevelMax { get; set; }
    public int? ContentCategoryId { get; set; }
    public int PageIndex { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

public class CandidateStoryDto
{
    public int StoryId { get; set; }
    public string? Title { get; set; }
    public string AgeBand { get; set; } = string.Empty;
    public int? ReadingLevel { get; set; }
    public List<RoadmapCategoryDto> Labels { get; set; } = new();
    public DateTime? PublishedAt { get; set; }
    public List<string> ReadyInteractionTypes { get; set; } = new();
    /// <summary>Link ảnh bìa đã ký (tham chiếu hỏng hoặc chưa có bìa → null).</summary>
    public string? CoverImageUrl { get; set; }
}

public class RoadmapItemInputDto
{
    public int StoryId { get; set; }
    public int? Days { get; set; }
    /// <summary>Familiarize, Practice hoặc Apply.</summary>
    public string? Phase { get; set; }
    public string? FocusInteractionType { get; set; }
}

public class SetRoadmapItemsRequestDto
{
    public List<RoadmapItemInputDto> Items { get; set; } = new();
}

public class RoadmapSubmitResultDto
{
    public int RoadmapId { get; set; }
    public string Status { get; set; } = string.Empty;
    public int? ItemId { get; set; }
}

public enum RoadmapListGroup
{
    Drafts = 1,
    Pending = 2,
    Published = 3,
    Archived = 4,

    /// <summary>Bộ Nháp của Moderator đã bị vô hiệu hóa để Moderator khác tiếp quản bằng cách nhân bản.</summary>
    Orphaned = 5
}

public class RoadmapListQueryDto
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public RoadmapListGroup Group { get; set; }
    public int PageIndex { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

public class RoadmapListItemDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string AgeBand { get; set; } = string.Empty;
    public List<RoadmapCategoryDto> Categories { get; set; } = new();
    public int? TargetAge { get; set; }
    public RoadmapDomainDto? Domain { get; set; }
    public List<RoadmapSkillDto> Skills { get; set; } = new();
    public int StoryCount { get; set; }
    public string Status { get; set; } = string.Empty;
    public int CreatedByUserId { get; set; }
    public string? CreatedByName { get; set; }
    public bool IsMine { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public DateTime? PublishedAt { get; set; }

    /// <summary>Bản nhân bản đang mở của bộ này, nếu có.</summary>
    public int? OpenCloneId { get; set; }
    public bool NeedsUpdate { get; set; }
    public int RetiredStoryCount { get; set; }
}

public class RoadmapLastReviewDto
{
    public string Decision { get; set; } = string.Empty;
    public string? ReviewerName { get; set; }
    public string? GeneralNote { get; set; }
    public string? Reason { get; set; }
    public List<RoadmapChangePartDto> Parts { get; set; } = new();
    public DateTime? DecidedAt { get; set; }
}

public class RoadmapCloneResultDto
{
    public int RoadmapId { get; set; }
    public int SourceRoadmapId { get; set; }
    public bool AlreadyExisted { get; set; }
}

public class ArchiveRoadmapRequestDto
{
    /// <summary>Lý do Archive, bắt buộc từ 3 đến 500 ký tự.</summary>
    public string Reason { get; set; } = string.Empty;
}
