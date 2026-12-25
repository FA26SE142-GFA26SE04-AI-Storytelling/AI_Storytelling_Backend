namespace StoryPlatform.Application.Features.SystemSettings.DTOs;

public sealed class SystemSettingDto
{
    public string Key { get; set; } = string.Empty;
    public string Group { get; set; } = string.Empty;
    public string GroupLabel { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    /// <summary>Giải thích kèm ví dụ theo giá trị đang áp dụng.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Công việc dùng cấu hình này.</summary>
    public string UsedFor { get; set; } = string.Empty;

    /// <summary>Role chịu ảnh hưởng khi đổi; người sửa luôn là Administrator.</summary>
    public IReadOnlyList<AffectedRole> AffectedRoles { get; set; } = [];
    public string DataType { get; set; } = "Integer";
    public string Unit { get; set; } = string.Empty;
    public int Value { get; set; }
    public int DefaultValue { get; set; }

    /// <summary>Khoảng được nhập lúc này; hai khóa hạn sửa và nhắc trước hạn giới hạn lẫn nhau.</summary>
    public int Min { get; set; }
    public int Max { get; set; }
    public int Version { get; set; }
    public int HistoryCount { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>Null khi giá trị do hệ thống tạo.</summary>
    public string? UpdatedByName { get; set; }
}

public sealed class UpdateSystemSettingRequestDto
{
    public int? Value { get; set; }

    /// <summary>Phiên bản client đang xem; khác phiên bản trong DB thì trả 409.</summary>
    public int? Version { get; set; }
    public string? Reason { get; set; }
}

public sealed class SystemSettingHistoryDto
{
    public int Version { get; set; }
    public int? OldValue { get; set; }
    public int NewValue { get; set; }
    public string? Reason { get; set; }
    public string? ChangedByName { get; set; }
    public DateTime ChangedAt { get; set; }
}
