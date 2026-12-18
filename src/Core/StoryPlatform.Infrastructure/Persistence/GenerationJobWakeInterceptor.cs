using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Infrastructure.BackgroundServices;

namespace StoryPlatform.Infrastructure.Persistence;

/// <summary>
/// After a successful save that added or changed a <see cref="StoryGenerationJob"/>, wakes the generation workers.
/// The check runs before saving (entries are Unchanged afterwards) and the signal fires only once the save succeeded.
/// </summary>
public sealed class GenerationJobWakeInterceptor(GenerationJobWakeSignal signal) : SaveChangesInterceptor
{
    private sealed class Pending;

    private static readonly Pending Marker = new();
    private readonly ConditionalWeakTable<DbContext, Pending> _pending = new();

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Remember(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Remember(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        Fire(eventData.Context);
        return base.SavedChanges(eventData, result);
    }

    public override ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Fire(eventData.Context);
        return base.SavedChangesAsync(eventData, result, cancellationToken);
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData)
    {
        Forget(eventData.Context);
        base.SaveChangesFailed(eventData);
    }

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Forget(eventData.Context);
        return base.SaveChangesFailedAsync(eventData, cancellationToken);
    }

    public override void SaveChangesCanceled(DbContextEventData eventData)
    {
        Forget(eventData.Context);
        base.SaveChangesCanceled(eventData);
    }

    public override Task SaveChangesCanceledAsync(DbContextEventData eventData, CancellationToken cancellationToken = default)
    {
        Forget(eventData.Context);
        return base.SaveChangesCanceledAsync(eventData, cancellationToken);
    }

    private void Remember(DbContext? context)
    {
        if (context is null) return;
        var hasJob = context.ChangeTracker.Entries<StoryGenerationJob>()
            .Any(entry => entry.State is EntityState.Added or EntityState.Modified);
        if (hasJob) _pending.AddOrUpdate(context, Marker);
        else _pending.Remove(context);
    }

    private void Fire(DbContext? context)
    {
        if (context is not null && _pending.Remove(context)) signal.Notify();
    }

    private void Forget(DbContext? context)
    {
        if (context is not null) _pending.Remove(context);
    }
}
