using System;

namespace StoryPlatform.Domain.Entities;

/// <summary>
/// Giá trị đang áp dụng của một cấu hình vận hành. Tên, mô tả, mặc định và khoảng cho phép nằm trong SystemSettingCatalog.
/// </summary>
public class SystemSetting : BaseEntity
{
    public string Key { get; set; } = string.Empty;
    public int Value { get; set; }

    /// <summary>Tăng 1 mỗi lần sửa; là concurrency token.</summary>
    public int Version { get; set; } = 1;

    /// <summary>Null khi do hệ thống tạo lúc khởi động.</summary>
    public int? UpdatedByUserId { get; set; }
}

/// <summary>Một lần đổi giá trị của <see cref="SystemSetting"/>. Chỉ thêm, không sửa, không xóa.</summary>
public class SystemSettingHistory : BaseEntity
{
    public int SystemSettingId { get; set; }
    public int Version { get; set; }
    public int? OldValue { get; set; }
    public int NewValue { get; set; }
    public string? Reason { get; set; }
    public int? ChangedByUserId { get; set; }
    public DateTime ChangedAt { get; set; } = DateTime.UtcNow;
}
