namespace StoryPlatform.Domain.Enums;

public enum ListeningOptionRole
{
    None = 0,
    Item = 1,
    Target = 2,
    Clue = 3,
    Node = 4,
    Card = 5,
    Fact = 6,
    /// <summary>Làm theo lời: ảnh kết quả (đích đã có đúng vật) hiện thay ảnh đích khi bé thả đúng; không phải đáp án.</summary>
    Result = 7
}
