namespace StoryPlatform.Contracts.AI.Models;

public sealed record StoryParametersDto
{
    public string? Genre { get; init; }
    public string CharacterMode { get; init; } = "ai_suggested";
    public IReadOnlyList<string> Characters { get; init; } = [];
    /// <summary>Tên nhân vật người dùng đã bỏ khỏi ô Nhân vật; AI không được đưa trở lại vào dàn ý hay nội dung.</summary>
    public IReadOnlyList<string> ExcludedCharacters { get; init; } = [];
    public string SettingMode { get; init; } = "ai_suggested";
    public string Setting { get; init; } = string.Empty;
    public string Topic { get; init; } = string.Empty;
    public string Lesson { get; init; } = string.Empty;
    public int RequestedLength { get; init; } = 500;
}
