namespace StoryPlatform.Domain.Enums;

public enum LibraryLimitRule
{
    NewStories = 0,
    Reads = 1,

    /// <summary>Mỗi phiên đọc thư viện mới tính một lượt.</summary>
    Opens = 2
}
