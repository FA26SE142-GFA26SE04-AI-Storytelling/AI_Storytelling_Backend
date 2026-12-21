using StoryPlatform.Application.Common;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.StoryReview.Interfaces;

/// <summary>Một phần học liệu có bộ đếm sinh lại riêng trong truyện.</summary>
public sealed record LearningPart(string Key, int? TargetAge = null)
{
    private const string ListeningPrefix = "listening:";

    public static readonly LearningPart Vocabulary = new("vocabulary");
    public static readonly LearningPart Quiz = new("quiz");

    public static LearningPart Listening(ListeningInteractionType type, int targetAge) => new(ListeningPrefix + type, targetAge);
}

/// <summary>Số lần đã sinh lại của từng phần học liệu trong một truyện và mức tối đa.</summary>
public sealed class LearningRegenerationUsage(IReadOnlyDictionary<LearningPart, int> used, int limit)
{
    public RegenerationCounter For(LearningPart part) => new(used.GetValueOrDefault(part), limit);
}

/// <summary>
/// Đếm số lần AI sinh lại học liệu của mỗi truyện. Lần lỗi không tính; lần đang chạy có tính để hai yêu cầu cùng lúc không vượt giới hạn.
/// </summary>
public interface ILearningRegenerationLedger
{
    Task<LearningRegenerationUsage> GetUsageAsync(int storyId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Giữ một lần cho mỗi phần, tất cả hoặc không phần nào. Hết lần thì ném 409 REGENERATION_LIMIT_REACHED. Trả mã dòng theo từng phần.
    /// </summary>
    Task<IReadOnlyDictionary<LearningPart, int>> ReserveAsync(
        int storyId, int userId, IReadOnlyCollection<LearningPart> parts, CancellationToken cancellationToken = default);

    /// <summary>Chốt các lần đã giữ. Không bao giờ ném lỗi: bộ đếm hỏng không được làm mất kết quả AI.</summary>
    Task CompleteAsync(IReadOnlyCollection<int> reservationIds, bool succeeded);
}

public static class LearningRegenerationLedgerExtensions
{
    /// <summary>Giữ một lần cho <paramref name="part"/>, chạy <paramref name="work"/>, rồi tính hoặc trả lại lần đó. Không có sổ đếm thì chạy thẳng.</summary>
    public static async Task<T> CountAsync<T>(this ILearningRegenerationLedger? ledger, int storyId, int userId, LearningPart part,
        Func<Task<T>> work, CancellationToken cancellationToken)
    {
        if (ledger is null) return await work();
        var ids = (await ledger.ReserveAsync(storyId, userId, [part], cancellationToken)).Values.ToArray();
        var succeeded = false;
        try
        {
            var result = await work();
            succeeded = true;
            return result;
        }
        finally
        {
            await ledger.CompleteAsync(ids, succeeded);
        }
    }
}
