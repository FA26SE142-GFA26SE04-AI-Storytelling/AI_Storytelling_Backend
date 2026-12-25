namespace StoryPlatform.Application.Features.Moderation;

/// <summary>
/// Cấu hình hạn sửa khi báo cáo nội dung chỉ có lỗi Nhẹ và truyện vẫn công khai.
/// Giá trị ngoài khoảng được kẹp về khoảng hợp lệ (cùng cách ModerationSweepWorker kẹp IntervalMinutes).
/// Chỉ dùng làm giá trị ban đầu khi SystemSettingSeeder tạo cấu hình trong DB; sau đó Admin sửa trên trang cấu hình hệ thống.
/// </summary>
public sealed class MinorRevisionOptions
{
    public const string SectionName = "Moderation:MinorRevision";

    /// <summary>Số ngày Creator có để sửa và gửi lại (1..90).</summary>
    public int DeadlineDays { get; set; } = 14;

    /// <summary>Nhắc trước hạn bao nhiêu ngày (0 = không nhắc; tối đa DeadlineDays - 1).</summary>
    public int ReminderDaysBefore { get; set; } = 3;

    public int EffectiveDeadlineDays => Math.Clamp(DeadlineDays, 1, 90);

    public int EffectiveReminderDaysBefore => Math.Clamp(ReminderDaysBefore, 0, EffectiveDeadlineDays - 1);
}
