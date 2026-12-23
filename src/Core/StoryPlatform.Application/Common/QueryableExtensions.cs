namespace StoryPlatform.Application.Common;

public static class QueryableExtensions
{
    /// <summary>
    /// Chạy truy vấn bất đồng bộ mà tầng Application không cần tham chiếu EF Core: truy vấn của EF cài
    /// <see cref="IAsyncEnumerable{T}"/>; dữ liệu trong bộ nhớ (unit test) thì đọc thẳng.
    /// </summary>
    public static async Task<List<T>> ReadListAsync<T>(this IQueryable<T> query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (query is not IAsyncEnumerable<T> source) return query.ToList();

        var rows = new List<T>();
        await foreach (var row in source.WithCancellation(cancellationToken)) rows.Add(row);
        return rows;
    }
}
