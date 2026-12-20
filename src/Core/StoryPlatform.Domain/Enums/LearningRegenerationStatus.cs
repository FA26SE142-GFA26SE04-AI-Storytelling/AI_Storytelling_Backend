namespace StoryPlatform.Domain.Enums;

/// <summary>Trạng thái một lần sinh lại học liệu; chỉ <see cref="Succeeded"/> và <see cref="Running"/> còn mới được tính vào giới hạn.</summary>
public enum LearningRegenerationStatus
{
    Running,
    Succeeded,
    Failed
}
