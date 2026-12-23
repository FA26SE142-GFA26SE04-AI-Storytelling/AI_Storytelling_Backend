using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

public sealed partial class MediaGenerationService
{
    /// <summary>Nhà cung cấp quá tải suốt thời gian chờ tối đa: dừng tự thử lại, người dùng bấm Thử lại khi muốn.</summary>
    internal const string ProviderWaitExceeded = "MEDIA_PROVIDER_WAIT_EXCEEDED";

    private static bool IsDeferralCode(string? code) =>
        code is "MEDIA_CIRCUIT_OPEN" or "MEDIA_PROVIDER_COOLDOWN" or "GEMINI_IMAGE_HTTP_429";

    private TimeSpan MaxProviderWait => TimeSpan.FromMinutes(Math.Clamp(_options.Images.MaxProviderWaitMinutes, 5, 1440));

    /// <summary>
    /// Lượt bị quá tải không tốn số lần vẽ nên phải có giới hạn riêng theo thời gian. QueuedAt giữ lúc bắt đầu chuỗi quá tải liên tiếp;
    /// gọi trước khi ghi ErrorCode mới, vì mã của lượt trước cho biết chuỗi đã bắt đầu chưa.
    /// </summary>
    private bool WaitedTooLong(MediaAssetGenerationTask task)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        if (!IsDeferralCode(task.ErrorCode)) task.QueuedAt = now;
        return now - task.QueuedAt >= MaxProviderWait;
    }

    private MediaBranchProgress WithProviderWait(MediaBranchProgress progress, IEnumerable<MediaAssetGenerationTask> tasks)
    {
        var waiting = tasks.Where(x => x.Status is GenerationJobStatus.Pending or GenerationJobStatus.Processing && IsDeferralCode(x.ErrorCode)).ToArray();
        if (waiting.Length == 0) return progress;
        var since = waiting.Min(x => x.QueuedAt);
        return progress with { WaitingCount = waiting.Length, WaitingSince = since, StopsWaitingAt = since + MaxProviderWait };
    }
}
