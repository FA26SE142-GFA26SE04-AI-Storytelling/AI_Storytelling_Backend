using System;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ChildProfiles.Profiles.DTOs;

public class ChildProfileDto
{
    public int Id { get; set; }
    public int OwnerUserId { get; set; }
    public string Nickname { get; set; } = string.Empty;
    public string AvatarId { get; set; } = string.Empty;
    public string AgeBand { get; set; } = string.Empty;
    /// <summary>Tuổi cụ thể 6–10; null nếu phụ huynh chưa chọn.</summary>
    public int? Age { get; set; }
    public int? BirthMonth { get; set; }
    public int? BirthYear { get; set; }
    public string Language { get; set; } = "vi";
    public string Status { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public bool ShouldReapplyBlockedPreset { get; set; }
    public string? SuggestedReadingMode { get; set; }
}

public class CreateChildProfileRequestDto
{
    [Required(ErrorMessage = "Biệt danh của trẻ không được để trống.")]
    [StringLength(150, MinimumLength = 1, ErrorMessage = "Biệt danh từ 1 đến 150 ký tự.")]
    public string Nickname { get; set; } = string.Empty;

    [Required(ErrorMessage = "Nhóm tuổi nhận thức không được để trống.")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AgeBand AgeBand { get; set; }

    [StringLength(10, ErrorMessage = "Mã ngôn ngữ tối đa 10 ký tự.")]
    public string Language { get; set; } = "vi";

    /// <summary>Tuổi cụ thể 6–10, phải khớp nhóm tuổi; null = không chọn.</summary>
    public int? Age { get; set; }

    /// <summary>Tháng sinh 1–12, không bắt buộc; chỉ hợp lệ khi có năm sinh.</summary>
    public int? BirthMonth { get; set; }

    /// <summary>Năm sinh, không bắt buộc; phải hợp lý với tuổi 6–10.</summary>
    public int? BirthYear { get; set; }

    /// <summary>Ảnh đại diện; trống = ảnh mặc định.</summary>
    [StringLength(100, ErrorMessage = "Mã ảnh đại diện tối đa 100 ký tự.")]
    public string? AvatarId { get; set; }
}

public class UpdateChildProfileRequestDto
{
    [Required(ErrorMessage = "Biệt danh của trẻ không được để trống.")]
    [StringLength(150, MinimumLength = 1, ErrorMessage = "Biệt danh từ 1 đến 150 ký tự.")]
    public string Nickname { get; set; } = string.Empty;

    [Required(ErrorMessage = "Nhóm tuổi nhận thức không được để trống.")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AgeBand AgeBand { get; set; }

    [StringLength(10, ErrorMessage = "Mã ngôn ngữ tối đa 10 ký tự.")]
    public string Language { get; set; } = "vi";

    [StringLength(100, ErrorMessage = "Mã ảnh đại diện tối đa 100 ký tự.")]
    public string? AvatarId { get; set; }

    /// <summary>Tuổi cụ thể 6–10, phải khớp nhóm tuổi. null = giữ tuổi đang lưu nếu còn khớp nhóm tuổi mới, không thì xoá.</summary>
    public int? Age { get; set; }

    /// <summary>Tháng sinh 1–12. Thay thế giá trị đang lưu: null = xoá.</summary>
    public int? BirthMonth { get; set; }

    /// <summary>Năm sinh. Thay thế giá trị đang lưu: null = xoá (kèm tháng sinh).</summary>
    public int? BirthYear { get; set; }
}

public class ResumeChildProfileRequestDto
{
    /// <summary>
    /// Owner đồng ý bản consent hiện hành khi consent_policy_version đã đổi (Bước 1.8b).
    /// </summary>
    public bool AcceptCurrentConsent { get; set; }
}
