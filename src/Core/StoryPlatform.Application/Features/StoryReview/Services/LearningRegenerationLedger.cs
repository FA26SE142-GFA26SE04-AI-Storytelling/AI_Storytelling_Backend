using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Application.Features.StoryReview.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.StoryReview.Services;

/// <summary>
/// Sổ đếm sinh lại học liệu. Ghi trong scope riêng để không dính transaction hay thực thể đang theo dõi của nơi gọi;
/// đọc bằng unit of work của nơi gọi vì có lúc nơi gọi đang mở transaction.
/// </summary>
public sealed class LearningRegenerationLedger(
    IUnitOfWork unitOfWork, IPlanSettingsProvider planSettings, IServiceScopeFactory scopes, ILogger<LearningRegenerationLedger> logger)
    : ILearningRegenerationLedger
{
    /// <summary>Máy chủ tắt giữa chừng thì lần đang chạy hết hiệu lực sau khoảng này. Dài hơn hạn chờ 85 giây của một lần tạo học liệu.</summary>
    public static readonly TimeSpan RunningLifetime = TimeSpan.FromMinutes(5);

    public Task<LearningRegenerationUsage> GetUsageAsync(int storyId, CancellationToken cancellationToken = default) =>
        ReadUsageAsync(unitOfWork, planSettings, storyId, cancellationToken);

    public async Task<IReadOnlyDictionary<LearningPart, int>> ReserveAsync(
        int storyId, int userId, IReadOnlyCollection<LearningPart> parts, CancellationToken cancellationToken = default)
    {
        if (parts.Count == 0) return new Dictionary<LearningPart, int>();
        await using var scope = scopes.CreateAsyncScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var settings = scope.ServiceProvider.GetRequiredService<IPlanSettingsProvider>();
        await uow.BeginTransactionAsync(cancellationToken);
        try
        {
            await uow.AcquireTransactionLockAsync(storyId, cancellationToken);
            var usage = await ReadUsageAsync(uow, settings, storyId, cancellationToken);
            foreach (var part in parts) StoryRegenerationLimits.EnsureAvailable(usage.For(part), Describe(part));

            var rows = new Dictionary<LearningPart, StoryLearningRegeneration>();
            foreach (var part in parts)
            {
                rows[part] = await uow.Repository<StoryLearningRegeneration>().AddAsync(new StoryLearningRegeneration
                {
                    StoryId = storyId, UserId = userId, Part = part.Key, TargetAge = part.TargetAge, Status = LearningRegenerationStatus.Running
                }, cancellationToken);
            }
            await uow.SaveChangesAsync(cancellationToken);
            await uow.CommitTransactionAsync(cancellationToken);
            return rows.ToDictionary(x => x.Key, x => x.Value.Id);
        }
        catch
        {
            await uow.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task CompleteAsync(IReadOnlyCollection<int> reservationIds, bool succeeded)
    {
        if (reservationIds.Count == 0) return;
        try
        {
            // Không dùng token của request: người dùng đóng trang thì vẫn phải chốt.
            await using var scope = scopes.CreateAsyncScope();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var repository = uow.Repository<StoryLearningRegeneration>();
            foreach (var row in await repository.FindAsync(x => reservationIds.Contains(x.Id), cancellationToken: CancellationToken.None))
            {
                row.Status = succeeded ? LearningRegenerationStatus.Succeeded : LearningRegenerationStatus.Failed;
                row.UpdatedAt = DateTime.UtcNow;
                repository.Update(row);
            }
            await uow.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning("LEARNING_REGENERATION_COMPLETE_FAILED Ids={Ids} Succeeded={Succeeded} ExceptionType={ExceptionType}",
                string.Join(",", reservationIds), succeeded, exception.GetType().Name);
        }
    }

    private static async Task<LearningRegenerationUsage> ReadUsageAsync(
        IUnitOfWork uow, IPlanSettingsProvider settings, int storyId, CancellationToken cancellationToken)
    {
        var limit = (await settings.GetAsync(cancellationToken)).LearningRegenerationLimit;
        var runningSince = DateTime.UtcNow - RunningLifetime;
        var rows = await uow.Repository<StoryLearningRegeneration>().FindAsync(
            x => x.StoryId == storyId && (x.Status == LearningRegenerationStatus.Succeeded ||
                                          x.Status == LearningRegenerationStatus.Running && x.CreatedAt > runningSince),
            cancellationToken: cancellationToken);
        return new(rows.GroupBy(x => new LearningPart(x.Part, x.TargetAge)).ToDictionary(x => x.Key, x => x.Count()), limit);
    }

    private static string Describe(LearningPart part) =>
        part == LearningPart.Vocabulary ? "từ vựng"
        : part == LearningPart.Quiz ? "câu hỏi đọc hiểu"
        : $"tương tác “{UserFacingMessages.ListeningTypeName(part.Key[(part.Key.IndexOf(':') + 1)..])}”";
}
