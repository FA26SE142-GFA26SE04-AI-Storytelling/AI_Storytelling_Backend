using LibraryRule = StoryPlatform.Domain.Enums.LibraryLimitRule;

namespace StoryPlatform.Application.Features.PlanBenefits.DTOs;

/// <summary>Quyền lợi đang áp dụng cho một tài khoản (gói chu kỳ đang hiệu lực, mức Miễn phí hoặc Creator).</summary>
public class PlanBenefitsDto
{
    public const string WeekPeriod = "Week";
    public const string CyclePeriod = "Cycle";
    public const string NewStoriesRule = "NewStories";
    public const string ReadsRule = "Reads";
    public const string OpensRule = "Opens";
    public const string FreeTier = "Free";
    public const string CreatorTier = "Creator";
    /// <summary>Creator đối tác (Luồng 5, 5g).</summary>
    public const string PartnerCreatorTier = "PartnerCreator";

    internal static string GetLibraryLimitRuleName(LibraryRule? rule) => rule switch
    {
        LibraryRule.Opens => OpensRule,
        LibraryRule.Reads => ReadsRule,
        _ => NewStoriesRule
    };

    /// <summary>"Free", "Creator", "PartnerCreator" hoặc tên gói đang dùng.</summary>
    public string Tier { get; set; } = FreeTier;
    public int? PlanId { get; set; }
    public int MaxChildProfiles { get; set; }
    /// <summary>Hạn mức truyện thư viện mới của kỳ hiện tại (tuần với Miễn phí/Creator, chu kỳ với gói trả phí); null là không giới hạn.</summary>
    public int? WeeklyNewLibraryStories { get; set; }
    public string LibraryLimitRule { get; set; } = NewStoriesRule;
    public string NewLibraryStoriesPeriod { get; set; } = WeekPeriod;
    /// <summary>Thời điểm bắt đầu kỳ theo UTC.</summary>
    public DateTime NewLibraryStoriesPeriodStart { get; set; }
    /// <summary>Mốc kết thúc không bao gồm trong kỳ, theo UTC.</summary>
    public DateTime NewLibraryStoriesResetsAt { get; set; }
    public bool CanCopyRoadmapTemplates { get; set; }
    /// <summary>Chỉ hiển thị, chưa chặn.</summary>
    public int? ReadAloudPerMonth { get; set; }
    public int WritingAssistPerDay { get; set; }

    // Phần Gói bổ sung còn hiệu lực đã cộng vào các hạn mức trên (để hiển thị "4 + 1 hồ sơ").
    /// <summary>Số hồ sơ trẻ cộng thêm đã nằm trong MaxChildProfiles.</summary>
    public int AddOnChildProfiles { get; set; }
    /// <summary>Số lượt đọc thư viện cộng thêm đã nằm trong WeeklyNewLibraryStories (0 khi hạn mức là không giới hạn).</summary>
    public int AddOnLibraryStories { get; set; }
    /// <summary>Số lượt trợ lý viết cộng thêm mỗi ngày đã nằm trong WritingAssistPerDay.</summary>
    public int AddOnWritingAssistPerDay { get; set; }
}
