using Moq;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

public class StorytellingSessionMemoryTests
{
    private sealed class MutableTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        public DateTimeOffset Current { get; private set; } = startUtc;
        public override DateTimeOffset GetUtcNow() => Current;
        private Action? _tick;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _tick = () => callback(state);
            return Mock.Of<ITimer>();
        }

        public void Advance(TimeSpan delta)
        {
            Current = Current.Add(delta);
            if (delta > TimeSpan.Zero) _tick?.Invoke();
        }
    }

    [Fact]
    public void RecordTurn_KeepsOnlyTheSixMostRecentTurns_InChronologicalOrder()
    {
        var memory = new StorytellingSessionMemory();

        for (var turn = 1; turn <= 5; turn++) memory.RecordTurn(10, 1, 100, 3, $"Câu {turn}", $"Đáp {turn}");
        memory.RecordTurn(10, 1, 100, 3, "Tẩy Trắng làm gì?", "Tẩy Trắng giúp xóa vết lem.");
        memory.RecordTurn(10, 1, 100, 3, "Thước Kẻ Vàng khuyên gì?", "Thước Kẻ Vàng khuyên mọi người đoàn kết.");

        var turns = memory.GetRecentTurns(10, 1, 100, 3);

        Assert.Equal(6, turns.Count);
        Assert.Equal("Câu 2", turns[0].ChildUtterance);
        Assert.Equal("Tẩy Trắng giúp xóa vết lem.", turns[4].NarratorReply);
        Assert.Equal("Thước Kẻ Vàng khuyên gì?", turns[5].ChildUtterance);
        Assert.Equal("Thước Kẻ Vàng khuyên mọi người đoàn kết.", turns[5].NarratorReply);
    }

    [Fact]
    public void GetRecentTurns_ExpiresAfterTtl_AndClearsStaleVersionOrRevision()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 10, 6, 0, 0, TimeSpan.Zero));
        var memory = new StorytellingSessionMemory(clock);

        memory.RecordTurn(20, 2, 100, 3, "Câu hỏi 1", "Đáp án 1");
        Assert.Single(memory.GetRecentTurns(20, 2, 100, 3));

        // Đổi version -> xóa ngữ cảnh cũ
        Assert.Empty(memory.GetRecentTurns(20, 2, 101, 3));
        Assert.Empty(memory.GetRecentTurns(20, 2, 100, 3));

        memory.RecordTurn(20, 2, 100, 3, "Câu hỏi 2", "Đáp án 2");
        // Đổi packageRevision -> xóa ngữ cảnh cũ
        Assert.Empty(memory.GetRecentTurns(20, 2, 100, 4));
        Assert.Empty(memory.GetRecentTurns(20, 2, 100, 3));

        memory.RecordTurn(20, 2, 100, 3, "Câu hỏi 3", "Đáp án 3");
        clock.Advance(TimeSpan.FromMinutes(31));
        Assert.Empty(memory.GetRecentTurns(20, 2, 100, 3));
    }

    [Fact]
    public void ExpiryTimerRemovesIdleEntryWithoutReadingIt()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.UnixEpoch);
        using var memory = new StorytellingSessionMemory(clock);
        memory.RecordTurn(10, 1, 100, 3, "Question", "Reply");

        clock.Advance(TimeSpan.FromMinutes(30));
        clock.Advance(TimeSpan.FromMinutes(-1));

        Assert.Empty(memory.GetRecentTurns(10, 1, 100, 3));
    }

    [Fact]
    public void ClearSession_And_ClearChild_RemoveMatchingEntriesOnly()
    {
        var memory = new StorytellingSessionMemory();
        memory.RecordTurn(1, 10, 100, 1, "Q1", "A1");
        memory.RecordTurn(2, 10, 100, 1, "Q2", "A2");
        memory.RecordTurn(3, 20, 100, 1, "Q3", "A3");

        memory.ClearSession(1);
        Assert.Empty(memory.GetRecentTurns(1, 10, 100, 1));
        Assert.Single(memory.GetRecentTurns(2, 10, 100, 1));
        Assert.Single(memory.GetRecentTurns(3, 20, 100, 1));

        memory.ClearChild(10);
        Assert.Empty(memory.GetRecentTurns(2, 10, 100, 1));
        Assert.Single(memory.GetRecentTurns(3, 20, 100, 1));
    }
}
