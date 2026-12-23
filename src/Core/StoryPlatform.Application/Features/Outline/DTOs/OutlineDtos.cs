using System.ComponentModel.DataAnnotations;

namespace StoryPlatform.Application.Features.Outline.DTOs;

public sealed class OutlineProgressDto
{
    public int StoryId { get; init; }
    /// <summary>Bé của truyện (chỉ trả cho người có quyền xem truyện); null với truyện của Creator.</summary>
    public int? ChildProfileId { get; init; }
    public string StoryStatus { get; init; } = string.Empty;
    public OutlineVersionDto? CurrentVersion { get; init; }
    public string? ActiveOperation { get; init; }
    public string? ActiveJobStatus { get; init; }
    public string? LastErrorCode { get; init; }
    /// <summary>Lỗi do ai: <c>system</c>, <c>user</c> hoặc <c>unknown</c>; null khi không có lỗi.</summary>
    public string? LastErrorSource { get; init; }
    /// <summary>Số lần sinh lại dàn ý đã dùng / giới hạn của truyện; frontend khoá nút khi Remaining = 0.</summary>
    public StoryPlatform.Application.Features.PlanBenefits.DTOs.RegenerationCounterDto? Regeneration { get; init; }
    /// <summary>Nhân vật/bối cảnh đang dùng để viết truyện; sửa được ở bước dàn ý.</summary>
    public StoryElementsDto? StoryElements { get; init; }
}

public sealed class StoryElementsDto
{
    public IReadOnlyList<string> Characters { get; init; } = [];
    public string? Setting { get; init; }
    /// <summary>Đã sửa ở bước dàn ý (bản gốc vẫn lưu trong lịch sử sửa).</summary>
    public bool Edited { get; init; }
    /// <summary>Dàn ý hiện tại được viết trước lần sửa gần nhất: phải viết lại hoặc sửa dàn ý trước khi duyệt.</summary>
    public bool NeedsOutlineRefresh { get; init; }
    /// <summary>Số nhân vật tối thiểu khi đã nhập: 2 với truyện học tập (cần lời thoại), 0 với truyện chỉ đọc/nghe.</summary>
    public int MinimumCharacters { get; init; }
}

/// <summary>Sửa ô Nhân vật/Bối cảnh ở bước dàn ý; mỗi ô vẫn chỉ một vai trò như lúc gửi ý tưởng.</summary>
public sealed class UpdateStoryElementsRequestDto
{
    /// <summary>Phiên bản dàn ý đang xem (phải là bản hiện tại).</summary>
    [Range(1, int.MaxValue)]
    public int VersionNo { get; init; }

    [MaxLength(10, ErrorMessage = "Tối đa 10 nhân vật.")]
    public IReadOnlyList<string> Characters { get; init; } = [];

    [StringLength(300, ErrorMessage = "Bối cảnh tối đa 300 ký tự.")]
    public string? Setting { get; init; }
}

public sealed class OutlineVersionDto
{
    public int Id { get; init; }
    public int VersionNo { get; init; }
    public string EditType { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Opening { get; init; } = string.Empty;
    public string Development { get; init; } = string.Empty;
    public string Ending { get; init; } = string.Empty;
    /// <summary>Bài học định hướng, được duyệt cùng dàn ý; null với dàn ý tạo trước khi có phần này.</summary>
    public string? Lesson { get; init; }
    public bool IsCurrent { get; init; }
    public int? EditorUserId { get; init; }
    public int? OutlineApprovedByUserId { get; init; }
    public DateTime? OutlineApprovedAt { get; init; }
    public DateTime CreatedAt { get; init; }
}

public sealed class EditOutlineRequestDto
{
    [Required, StringLength(200, MinimumLength = 1)]
    public string Title { get; init; } = string.Empty;

    [Required, StringLength(4_000, MinimumLength = 1)]
    public string Opening { get; init; } = string.Empty;

    [Required, StringLength(4_000, MinimumLength = 1)]
    public string Development { get; init; } = string.Empty;

    [Required, StringLength(4_000, MinimumLength = 1)]
    public string Ending { get; init; } = string.Empty;

    /// <summary>Bài học định hướng; bỏ trống trường (null) thì giữ bài học đang có.</summary>
    [StringLength(500, ErrorMessage = "Bài học tối đa 500 ký tự.")]
    public string? Lesson { get; init; }
}

public sealed class RegenerateOutlineRequestDto
{
    [Required, StringLength(100, MinimumLength = 8)]
    public string OperationKey { get; init; } = string.Empty;
}

public sealed class RetryOutlineRequestDto
{
    [Required, StringLength(100, MinimumLength = 8)]
    public string OperationKey { get; init; } = string.Empty;
}

public sealed class ApproveOutlineRequestDto
{
    [Required, StringLength(100, MinimumLength = 8)]
    public string ApprovalKey { get; init; } = string.Empty;
}

public sealed class RejectOutlineRequestDto
{
    [Required, StringLength(500, MinimumLength = 2)]
    public string Reason { get; init; } = string.Empty;
}
