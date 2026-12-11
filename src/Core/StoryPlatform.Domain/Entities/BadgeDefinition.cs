using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Domain.Entities;

/// <summary>Danh mục huy hiệu. Bé nhận huy hiệu được ghi ở bảng badges, nối qua Badge.BadgeCode = Code.</summary>
public class BadgeDefinition : BaseEntity
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string HowToEarn { get; set; } = string.Empty;
    public string? IconUrl { get; set; }
    public BadgeCriteriaType CriteriaType { get; set; }
    public int Threshold { get; set; }
    public int DisplayOrder { get; set; }
    public BadgeDefinitionStatus Status { get; set; } = BadgeDefinitionStatus.Draft;

    /// <summary>Null với 7 huy hiệu seed sẵn.</summary>
    public int? CreatedByUserId { get; set; }
    public int? UpdatedByUserId { get; set; }
    public int? SubmittedByUserId { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public int? ReviewedByUserId { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public string? RejectionReason { get; set; }
    public DateTime? RetiredAt { get; set; }
}
