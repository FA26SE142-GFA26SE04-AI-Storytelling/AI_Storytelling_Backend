namespace StoryPlatform.Domain.Enums;

/// <summary>Lỗi của một job sinh dàn ý/nội dung do ai. Chưa rõ (hoặc job cũ chưa có giá trị) thì xử lý như lỗi hệ thống.</summary>
public enum GenerationFailureSource
{
    System,
    User,
    Unknown
}
