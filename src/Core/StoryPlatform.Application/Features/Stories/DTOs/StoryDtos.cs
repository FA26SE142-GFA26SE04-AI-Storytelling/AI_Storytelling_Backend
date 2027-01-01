using System;
using System.ComponentModel.DataAnnotations;
using StoryPlatform.Application.Common.Models;

namespace StoryPlatform.Application.Features.Stories.DTOs;

public class StoryDto
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? Content { get; set; }
    public string? CoverImageUrl { get; set; }
    public string? Genre { get; set; }
    /// <summary>Tên các chủ đề đang bật đã gắn cho truyện (StoryCategory), xếp theo tên; rỗng khi chưa gắn.</summary>
    public List<string> Categories { get; set; } = new();
    public string? MoralLesson { get; set; }
    /// <summary>"Bài học cho bé" của bản hiện hành (đoạn bé nghe sau khi đọc xong); null khi truyện không có phần này.</summary>
    public string? LessonMessage { get; set; }
    public string AgeBand { get; set; } = string.Empty;
    /// <summary>Tuổi cụ thể (6–10) truyện được viết cho; null với truyện chưa có tuổi cụ thể (chỉ có nhóm tuổi).</summary>
    public int? TargetAge { get; set; }
    public string Language { get; set; } = "vi";
    public string Source { get; set; } = string.Empty;
    public string OutputMode { get; set; } = "learning";
    public string Status { get; set; } = string.Empty;
    public bool IsPublished { get; set; }
    public DateTime? PublishedAt { get; set; }
    public int AuthorUserId { get; set; }
    public string? AuthorName { get; set; }
    /// <summary>Tác giả hiện là nhà sáng tạo đối tác (theo cấp hiện tại, không lưu theo truyện).</summary>
    public bool AuthorIsPartner { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    /// <summary>Các bé của truyện AI viết chung cho nhóm. Chỉ có trong danh sách truyện của phụ huynh; truyện khác (kể cả thư viện cộng đồng) không trả trường này.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int[]? FamilyChildProfileIds { get; set; }
    /// <summary>Số bé đang có quyền đọc truyện AI viết chung (đã giao và chưa thu hồi); trả cùng lúc với <see cref="FamilyChildProfileIds"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? DeliveredChildCount { get; set; }
}

/// <summary>Một truyện trong thư viện cộng đồng, kèm số tổng hợp.</summary>
public class CommunityStoryDto : StoryDto
{
    public int ViewCount { get; set; }
    public int FavoriteCount { get; set; }

    /// <summary>Trung bình sao của các đánh giá đang hiện, làm tròn 1 chữ số; null khi chưa có.</summary>
    public double? AverageRating { get; set; }

    /// <summary>Số đánh giá đang hiện.</summary>
    public int RatingCount { get; set; }

    /// <summary>Bản hiện hành (bản bé đọc) có câu hỏi quiz chung; không xét cài đặt quiz của từng bé.</summary>
    public bool HasQuiz { get; set; }

    /// <summary>Bản hiện hành có audio đọc kèm mốc thời gian từng chữ, nên bé được tô sáng chữ khi nghe.</summary>
    public bool HasWordHighlight { get; set; }
}

/// <summary>Truyện cộng đồng cho trang giới thiệu (khách chưa đăng nhập): chỉ tên, bìa và tuổi, không có nội dung truyện.</summary>
public sealed record CommunityShowcaseStoryDto(int Id, string Title, string? CoverImageUrl, string AgeBand, int? TargetAge);

/// <summary>Truyện công khai gợi ý cho một bé theo mục "Bé thích đọc về" trong hồ sơ học tập.</summary>
public class ChildRecommendedStoriesDto
{
    public int ChildProfileId { get; set; }

    /// <summary>Các chủ đề yêu thích đã lưu của bé; rỗng nghĩa là bé chưa chọn chủ đề nào nên không có gợi ý.</summary>
    public List<string> Interests { get; set; } = new();

    public bool HasInterests { get; set; }

    public PagedResult<CommunityStoryDto> Stories { get; set; } = new(new List<CommunityStoryDto>(), 0, 1, 10);
}

public class CreateStoryRequestDto
{
    [Required(ErrorMessage = "Tiêu đề truyện không được để trống.")]
    [StringLength(200, MinimumLength = 3, ErrorMessage = "Tiêu đề truyện từ 3 đến 200 ký tự.")]
    public string Title { get; set; } = string.Empty;

    public string? Description { get; set; }
    public string? Content { get; set; }
    public string? CoverImageUrl { get; set; }
    public string? Genre { get; set; }
    public string? MoralLesson { get; set; }
    public string AgeBand { get; set; } = "6-8";
    public string Language { get; set; } = "vi";
    public bool IsAiGenerated { get; set; } = true;
}

public class UpdateStoryRequestDto
{
    [Required(ErrorMessage = "Tiêu đề truyện không được để trống.")]
    [StringLength(200, MinimumLength = 3, ErrorMessage = "Tiêu đề truyện từ 3 đến 200 ký tự.")]
    public string Title { get; set; } = string.Empty;

    public string? Description { get; set; }
    public string? Content { get; set; }
    public string? CoverImageUrl { get; set; }
    public string? Genre { get; set; }
    public string? MoralLesson { get; set; }
    public string AgeBand { get; set; } = "6-8";
    public string Language { get; set; } = "vi";
}

/// <summary>Số truyện của phụ huynh cùng trạng thái, cùng việc đã công khai hay chưa và cùng nguồn; chuỗi giống <see cref="StoryDto"/>.</summary>
/// <remarks><c>Delivered</c>: truyện AI viết chung đã giao cho ít nhất một bé; trạng thái vẫn là chờ duyệt nhưng phụ huynh đã làm xong.</remarks>
public sealed record StoryStatusGroupDto(string Status, bool IsPublished, string Source, int Count, bool Delivered = false);

/// <summary>Số truyện của phụ huynh theo nhóm; không có truyện thì rỗng.</summary>
public sealed record StorySummaryDto(IReadOnlyList<StoryStatusGroupDto> Groups);

public class StoryFilterRequestDto : PageRequest
{
    public string? Genre { get; set; }
    public string? AgeBand { get; set; }
    /// <summary>Lọc theo tuổi cụ thể 6–10: truyện đúng tuổi đó, cộng truyện chưa có tuổi cụ thể nhưng cùng nhóm tuổi.</summary>
    public int? TargetAge { get; set; }
    public string? Status { get; set; }
    public bool? IsPublished { get; set; }
    public int? AuthorUserId { get; set; }
}

/// <summary>
/// Chọn một ảnh minh họa của chính truyện làm ảnh bìa. <c>MediaAssetId = null</c> là gỡ ảnh bìa.
/// X, Y, W, H là vùng hiển thị (0–1, tỉ lệ so với cả tấm ảnh); bỏ trống cả bốn thì hiển thị mặc định.
/// </summary>
public sealed record SetStoryCoverRequestDto(
    int? MediaAssetId,
    double? X = null,
    double? Y = null,
    double? W = null,
    double? H = null);
