namespace StoryPlatform.AI.Application.Abstractions.LLM;

/// <summary>
/// Token đã tiêu cho một HTTP request tới AI API, cộng dồn qua mọi lần gọi mô hình (kể cả lần thử bị loại).
/// Core đọc tổng này qua header để trừ vào ngân sách token của truyện.
/// </summary>
public sealed class LlmTokenUsageCounter
{
    private int _inputTokens;
    private int _outputTokens;

    public int InputTokens => Volatile.Read(ref _inputTokens);
    public int OutputTokens => Volatile.Read(ref _outputTokens);

    public void Add(int inputTokens, int outputTokens)
    {
        if (inputTokens > 0) Interlocked.Add(ref _inputTokens, inputTokens);
        if (outputTokens > 0) Interlocked.Add(ref _outputTokens, outputTokens);
    }
}

/// <summary>
/// Bộ đếm token theo request. Dùng ngữ cảnh bất đồng bộ thay cho DI scoped vì các LLM client là singleton.
/// Middleware gọi <see cref="BeginRequest"/>; client gọi <see cref="Add"/> ngay khi có usage của nhà cung cấp.
/// </summary>
public static class LlmTokenUsage
{
    private static readonly AsyncLocal<LlmTokenUsageCounter?> CurrentCounter = new();

    public static LlmTokenUsageCounter? Current => CurrentCounter.Value;

    public static LlmTokenUsageCounter BeginRequest()
    {
        var counter = new LlmTokenUsageCounter();
        CurrentCounter.Value = counter;
        return counter;
    }

    /// <summary>Không có request đang đếm (ví dụ tác vụ nền) thì bỏ qua.</summary>
    public static void Add(int inputTokens, int outputTokens) => CurrentCounter.Value?.Add(inputTokens, outputTokens);
}
