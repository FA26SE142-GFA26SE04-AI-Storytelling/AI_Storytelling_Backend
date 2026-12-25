using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;

namespace StoryPlatform.UnitTests.Features.SystemSettings;

/// <summary>Cấu hình giả: trả giá trị được đặt, khóa khác trả mặc định của danh mục.</summary>
public sealed class StubSystemSettings(params (string Key, int Value)[] values) : ISystemSettingsProvider
{
    public Task<int> GetIntAsync(string key, CancellationToken cancellationToken = default)
    {
        foreach (var (candidate, value) in values)
            if (candidate == key) return Task.FromResult(value);
        return Task.FromResult(SystemSettingCatalog.Get(key).Default);
    }
}
