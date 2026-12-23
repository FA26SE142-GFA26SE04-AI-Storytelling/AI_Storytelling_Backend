using System.Collections;
using System.Linq.Expressions;
using StoryPlatform.Application.Common;
using Xunit;

namespace StoryPlatform.UnitTests;

/// <summary>Spec: docs/superpowers/specs/2026-12-23-community-library-query-design.md (mục B1).</summary>
public sealed class QueryableExtensionsTests
{
    [Fact]
    public async Task In_memory_query_keeps_rows_and_order() =>
        Assert.Equal([3, 1, 2], await new[] { 3, 1, 2 }.AsQueryable().ReadListAsync(default));

    [Fact]
    public async Task Async_source_is_read_without_the_sync_enumerator() =>
        Assert.Equal([1, 2], await new AsyncOnlyQuery<int>([1, 2]).ReadListAsync(default));

    [Fact]
    public async Task Cancelled_token_stops_before_reading()
    {
        var token = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new[] { 1 }.AsQueryable().ReadListAsync(token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new AsyncOnlyQuery<int>([1]).ReadListAsync(token));
    }

    [Fact]
    public async Task Cancelling_midway_stops_at_the_next_row()
    {
        using var source = new CancellationTokenSource();
        var read = 0;
        var query = new AsyncOnlyQuery<int>([1, 2, 3], _ => { read++; source.Cancel(); });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => query.ReadListAsync(source.Token));

        Assert.Equal(1, read);
    }

    /// <summary>Giống truy vấn EF: đọc bất đồng bộ được; đọc đồng bộ thì ném lỗi để lộ ra ngay.</summary>
    private sealed class AsyncOnlyQuery<T>(T[] rows, Action<T>? onRead = null) : IQueryable<T>, IAsyncEnumerable<T>
    {
        private readonly IQueryable<T> _inner = rows.AsQueryable();

        public Type ElementType => _inner.ElementType;
        public Expression Expression => _inner.Expression;
        public IQueryProvider Provider => _inner.Provider;

        public IEnumerator<T> GetEnumerator() => throw new InvalidOperationException("Không được đọc đồng bộ.");
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public async IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        {
            foreach (var row in rows)
            {
                await Task.Yield();
                cancellationToken.ThrowIfCancellationRequested();
                onRead?.Invoke(row);
                yield return row;
            }
        }
    }
}
