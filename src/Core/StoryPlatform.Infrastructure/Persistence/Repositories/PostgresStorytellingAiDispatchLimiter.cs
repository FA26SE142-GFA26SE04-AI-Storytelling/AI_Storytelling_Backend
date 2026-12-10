using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Infrastructure.Persistence.Repositories;

public sealed class PostgresStorytellingAiDispatchLimiter(IServiceScopeFactory scopes, TimeProvider clock)
    : IStorytellingAiDispatchLimiter
{
    private const int MaxRequestsPerSession = 20;
    private const long LockNamespace = 0x5354414900000000L;

    public async Task ReleaseAsync(int readingSessionId, string normalizedTurnId, CancellationToken ct)
    {
        var turnHash = HashTurn(normalizedTurnId);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        if (!db.Database.IsNpgsql()) return;

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock({LockNamespace | (uint)readingSessionId})", ct);
        var rows = await db.TelemetryLogs.IgnoreQueryFilters()
            .Where(row => row.ReadingSessionId == readingSessionId
                          && row.EventType == TelemetryEventType.StorytellingAiDispatchReserved
                          && row.EventPayload == turnHash)
            .ToListAsync(ct);
        db.TelemetryLogs.RemoveRange(rows);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private static string HashTurn(string normalizedTurnId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedTurnId)));

    public async Task<StorytellingAiReservation> TryReserveAsync(int readingSessionId, string normalizedTurnId, CancellationToken ct)
    {
        var turnHash = HashTurn(normalizedTurnId);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        if (!db.Database.IsNpgsql()) return StorytellingAiReservation.Unavailable;

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock({LockNamespace | (uint)readingSessionId})", ct);
            var reservations = await db.TelemetryLogs.IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.ReadingSessionId == readingSessionId
                              && row.EventType == TelemetryEventType.StorytellingAiDispatchReserved)
                .Select(row => row.EventPayload).Take(MaxRequestsPerSession).ToListAsync(ct);

            if (reservations.Contains(turnHash, StringComparer.Ordinal)) return StorytellingAiReservation.Duplicate;
            if (reservations.Count >= MaxRequestsPerSession) return StorytellingAiReservation.Capped;

            db.TelemetryLogs.Add(new TelemetryLog
            {
                ReadingSessionId = readingSessionId,
                EventType = TelemetryEventType.StorytellingAiDispatchReserved,
                EventPayload = turnHash,
                OccurredAt = clock.GetUtcNow().UtcDateTime
            });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return StorytellingAiReservation.Reserved;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested
                                    && ex is DbException or DbUpdateException or TimeoutException)
        {
            return StorytellingAiReservation.Unavailable;
        }
    }
}
