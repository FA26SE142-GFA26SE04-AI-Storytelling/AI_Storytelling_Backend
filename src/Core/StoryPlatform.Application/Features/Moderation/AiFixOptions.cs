namespace StoryPlatform.Application.Features.Moderation;

/// <summary>
/// Cấu hình AI gợi ý sửa mục lỗi. Giá trị ngoài khoảng được kẹp về khoảng hợp lệ (cùng cách MinorRevisionOptions).
/// </summary>
public sealed class AiFixOptions
{
    public const string SectionName = "Moderation:AiFix";

    /// <summary>Số lượt gợi ý tối đa cho mỗi mục lỗi (1..10).</summary>
    public int MaxAttemptsPerFinding { get; set; } = 3;

    /// <summary>Thời gian tối đa chờ AI cho một lượt, tính bằng giây (10..180).</summary>
    public int ExecutionBudgetSeconds { get; set; } = 60;

    public int EffectiveMaxAttemptsPerFinding => Math.Clamp(MaxAttemptsPerFinding, 1, 10);

    public int EffectiveExecutionBudgetSeconds => Math.Clamp(ExecutionBudgetSeconds, 10, 180);
}
