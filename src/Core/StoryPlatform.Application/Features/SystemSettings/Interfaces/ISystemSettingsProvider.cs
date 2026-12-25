namespace StoryPlatform.Application.Features.SystemSettings.Interfaces;

public interface ISystemSettingsProvider
{
    /// <summary>Giá trị đang áp dụng của khóa trong SystemSettingKeys; chưa có trong DB thì trả mặc định.</summary>
    Task<int> GetIntAsync(string key, CancellationToken cancellationToken = default);
}
