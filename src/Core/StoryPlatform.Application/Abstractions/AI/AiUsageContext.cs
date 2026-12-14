namespace StoryPlatform.Application.Abstractions.AI;

/// <summary>
/// Truyện và job đang gọi AI API trong luồng hiện tại. Worker Luồng 2 mở ngữ cảnh này để token của mọi lần gọi AI API
/// (kể cả lần lỗi) được ghi vào đúng truyện và trừ vào ngân sách token của lượt đang giữ.
/// </summary>
public static class AiUsageContext
{
    private static readonly AsyncLocal<(int StoryId, int? GenerationJobId)?> CurrentValue = new();

    public static (int StoryId, int? GenerationJobId)? Current => CurrentValue.Value;

    /// <summary>Mở ngữ cảnh. Dispose khôi phục ngữ cảnh trước đó, nên gọi lồng nhau vẫn đúng.</summary>
    public static IDisposable Begin(int storyId, int? generationJobId)
    {
        var previous = CurrentValue.Value;
        CurrentValue.Value = (storyId, generationJobId);
        return new Scope(previous);
    }

    private sealed class Scope((int StoryId, int? GenerationJobId)? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CurrentValue.Value = previous;
        }
    }
}
