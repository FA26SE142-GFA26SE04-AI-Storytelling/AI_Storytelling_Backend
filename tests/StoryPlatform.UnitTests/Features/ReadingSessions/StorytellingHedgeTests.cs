using StoryPlatform.Application.Features.ReadingSessions;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

/// <summary>AI trả lời chậm bất thường: gọi thêm đúng một lần, lấy kết quả về trước.</summary>
public sealed class StorytellingHedgeTests
{
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(20);

    [Fact]
    public async Task AQuickAnswer_IsAskedForOnlyOnce()
    {
        var calls = 0;
        Assert.Equal("a", await StorytellingHedge.RunAsync<string>(_ => { calls++; return Task.FromResult<string?>("a"); }, Long, default));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ASlowAnswer_IsOvertakenByTheSecondCall_AndCancelled()
    {
        var tokens = new List<CancellationToken>();
        var answer = await StorytellingHedge.RunAsync<string>(token =>
        {
            tokens.Add(token);
            return tokens.Count == 1 ? new TaskCompletionSource<string?>().Task : Task.FromResult<string?>("b");
        }, Short, default);

        Assert.Equal("b", answer);
        Assert.Equal(2, tokens.Count);
        Assert.All(tokens, token => Assert.True(token.IsCancellationRequested));
    }

    [Fact]
    public async Task AnAnswerThatArrivesWhileTheSecondCallStarts_IsKept()
    {
        var first = new TaskCompletionSource<string?>();
        var calls = 0;
        var answer = await StorytellingHedge.RunAsync<string>(_ =>
        {
            if (++calls == 1) return first.Task;
            first.SetResult("a");
            return new TaskCompletionSource<string?>().Task;
        }, Short, default).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("a", answer);
    }

    [Fact]
    public async Task AFailedCall_IsTriedOnceMore_NeverForever()
    {
        var calls = 0;
        Assert.Equal("b", await StorytellingHedge.RunAsync<string>(_ => ++calls == 1
            ? Task.FromException<string?>(new HttpRequestException("down")) : Task.FromResult<string?>("b"), Long, default));

        calls = 0;
        Assert.Null(await StorytellingHedge.RunAsync<string>(_ => { calls++; return Task.FromResult<string?>(null); }, Long, default));
        Assert.Equal(2, calls);

        await Assert.ThrowsAsync<HttpRequestException>(() => StorytellingHedge.RunAsync<string>(
            _ => Task.FromException<string?>(new HttpRequestException("down")), Long, default));
    }

    [Fact]
    public async Task TheDeadlineStillHolds()
    {
        using var deadline = new CancellationTokenSource(60);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StorytellingHedge.RunAsync<string>(
            token => Task.Delay(Timeout.Infinite, token).ContinueWith(_ => (string?)null), Short, deadline.Token));
    }
}
