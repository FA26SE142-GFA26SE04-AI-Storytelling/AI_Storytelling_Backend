namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>
/// Nhà cung cấp AI thỉnh thoảng trả lời chậm bất thường cho một câu ngắn. Chờ quá một khoảng (hoặc lần đầu hỏng) thì gọi thêm
/// đúng một lần và lấy kết quả về trước; lần còn lại bị huỷ.
/// </summary>
public static class StorytellingHedge
{
    private static readonly TimeSpan FailurePause = TimeSpan.FromMilliseconds(300);

    public static async Task<T?> RunAsync<T>(Func<CancellationToken, Task<T?>> call, TimeSpan patience, CancellationToken ct) where T : class
    {
        using var rest = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            var first = call(rest.Token);
            await Task.WhenAny(first, Task.Delay(patience, rest.Token));
            ct.ThrowIfCancellationRequested();
            // Chốt một lần: lần đầu có thể xong bất cứ lúc nào, xong sau điểm này thì vẫn được chờ lấy kết quả bên dưới.
            var firstIsOver = first.IsCompleted;
            if (firstIsOver && first.IsCompletedSuccessfully && first.Result is { } ready) return ready;

            // Hỏng ngay (thường là nhà cung cấp báo quá tải) thì nghỉ một nhịp rồi mới gọi lại.
            if (firstIsOver) await Task.Delay(FailurePause, ct);
            var pending = new List<Task<T?>> { call(rest.Token) };
            if (!firstIsOver) pending.Add(first);
            Exception? failure = firstIsOver ? first.Exception?.InnerException : null;
            while (pending.Count > 0)
            {
                var done = await Task.WhenAny(pending).WaitAsync(ct);
                pending.Remove(done);
                if (done.IsCompletedSuccessfully)
                {
                    if (done.Result is not { } answer) continue;
                    pending.ForEach(Forget);
                    return answer;
                }

                failure ??= done.Exception?.InnerException;
            }

            ct.ThrowIfCancellationRequested();
            return failure is null ? null : throw failure;
        }
        finally
        {
            await rest.CancelAsync();
        }
    }

    private static void Forget(Task task) => _ = task.ContinueWith(
        done => _ = done.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
}
