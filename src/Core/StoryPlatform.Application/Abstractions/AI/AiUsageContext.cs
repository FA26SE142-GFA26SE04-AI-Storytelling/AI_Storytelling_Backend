namespace StoryPlatform.Application.Abstractions.AI;

/// <summary>
/// Truyện và job đang gọi AI API trong luồng hiện tại. Worker Luồng 2 mở ngữ cảnh này để token của mọi lần gọi AI API
/// (kể cả lần lỗi) được ghi vào đúng truyện và trừ vào ngân sách token của lượt đang giữ. Các API bước duyệt truyện cũng mở
/// ngữ cảnh này nhưng không trừ ngân sách.
/// </summary>
public static class AiUsageContext
{
    private static readonly AsyncLocal<(int StoryId, int? GenerationJobId)?> CurrentValue = new();
    private static readonly AsyncLocal<bool> ExcludedValue = new();

    public static (int StoryId, int? GenerationJobId)? Current => CurrentValue.Value;

    /// <summary>Token trong ngữ cảnh này vẫn được ghi chi phí nhưng không trừ vào ngân sách của người dùng.</summary>
    public static bool ExcludedFromBudget => ExcludedValue.Value;

    /// <summary>Mở ngữ cảnh. Dispose khôi phục ngữ cảnh trước đó, nên gọi lồng nhau vẫn đúng.</summary>
    public static IDisposable Begin(int storyId, int? generationJobId, bool excludedFromBudget = false)
    {
        var scope = new Scope(CurrentValue.Value, ExcludedValue.Value);
        CurrentValue.Value = (storyId, generationJobId);
        ExcludedValue.Value = excludedFromBudget;
        return scope;
    }

    private sealed class Scope((int StoryId, int? GenerationJobId)? previous, bool previousExcluded) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CurrentValue.Value = previous;
            ExcludedValue.Value = previousExcluded;
        }
    }
}
