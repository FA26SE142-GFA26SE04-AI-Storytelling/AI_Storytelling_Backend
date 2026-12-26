using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

/// <summary>
/// Admin chỉ thu hẹp được: deploy tắt thì luôn tắt, dù công tắc Admin đang bật. Không đọc được công tắc thì coi như tắt,
/// để Tale không chạy khi Admin có thể đã dừng; truyện vẫn mở bình thường.
/// </summary>
public sealed class TaleAvailability(
    StorytellingConversationOptions options, ISystemSettingsProvider settings, ILogger<TaleAvailability>? logger = null) : ITaleAvailability
{
    public async Task<bool> IsOpenAsync(CancellationToken cancellationToken = default)
    {
        if (!options.Enabled) return false;
        try
        {
            return await settings.GetIntAsync(SystemSettingKeys.TaleEnabled, cancellationToken) != 0;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger?.LogWarning(exception, "Không đọc được công tắc trợ lý kể chuyện, tạm coi như đang tắt.");
            return false;
        }
    }
}
