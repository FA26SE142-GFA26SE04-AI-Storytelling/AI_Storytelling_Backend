using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Notifications.DTOs;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.TokenQuota.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.Persistence;
using StoryPlatform.Infrastructure.Persistence.Repositories;
using Xunit;

namespace StoryPlatform.IntegrationTests.Postgres;

// Opt-in only (STORYPLATFORM_TEST_PG). Repository thật đọc AsNoTracking: worker phải chốt đúng các lượt nó đã đọc,
// nếu không nhật ký và thông báo không thấy lượt đã được trả hay bị trừ.
public sealed class StaleCreditHoldPostgresTests(AuthoringGuidePostgresFixture fixture) : IClassFixture<AuthoringGuidePostgresFixture>
{
    private static readonly TimeSpan MaxHoldAge = TimeSpan.FromDays(7);

    [PostgresFact]
    public async Task ReleaseStaleHolds_SystemFailure_LogsReleasedAndNotifies()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        var (storyId, lotId, usageId) = await SeedAbandonedHoldAsync(database, GenerationJobStatus.Failed, GenerationFailureSource.System);
        var (audit, notifications) = (new RecordingAudit(), new RecordingNotifications());

        await using (var context = new ApplicationDbContext(database.Options))
        await using (var uow = new UnitOfWork(context))
        {
            var sut = new TokenQuotaService(uow, audit, notifications: notifications);
            Assert.Equal(1, await sut.ReleaseStaleHoldsAsync(DateTime.UtcNow, MaxHoldAge));
        }

        await using var db = new ApplicationDbContext(database.Options);
        var usage = await db.Set<CreditUsage>().SingleAsync(item => item.Id == usageId);
        Assert.NotNull(usage.RefundedAt);
        Assert.Equal(CreditSettlement.Refunded, usage.Settlement);
        Assert.Equal(3, (await db.Set<CreditLot>().SingleAsync(lot => lot.Id == lotId)).Remaining);

        var log = Assert.Single(audit.Entries);
        Assert.Equal("StoryCreditHoldReleased", log.Action);
        Assert.Equal(usageId, log.EntityId);
        Assert.DoesNotContain("\"refundedAt\":null", log.After);
        var sent = Assert.Single(notifications.Sent);
        Assert.Equal((database.ParentUserId, NotificationType.StoryCreditReleased), (sent.UserId, sent.Type));
        Assert.Contains($"\"storyId\":{storyId}", sent.Payload);
        Assert.Contains("\"credits\":1", sent.Payload);
    }

    [PostgresFact]
    public async Task ReleaseStaleHolds_AiProducedContent_LogsSettledWithConsumedAt()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        var (_, lotId, usageId) = await SeedAbandonedHoldAsync(database, GenerationJobStatus.Completed, null);
        var (audit, notifications) = (new RecordingAudit(), new RecordingNotifications());

        await using (var context = new ApplicationDbContext(database.Options))
        await using (var uow = new UnitOfWork(context))
        {
            var sut = new TokenQuotaService(uow, audit, notifications: notifications);
            Assert.Equal(1, await sut.ReleaseStaleHoldsAsync(DateTime.UtcNow, MaxHoldAge));
        }

        await using var db = new ApplicationDbContext(database.Options);
        var usage = await db.Set<CreditUsage>().SingleAsync(item => item.Id == usageId);
        Assert.NotNull(usage.ConsumedAt);
        Assert.Equal(CreditSettlement.AbandonedCharged, usage.Settlement);
        Assert.Equal(2, (await db.Set<CreditLot>().SingleAsync(lot => lot.Id == lotId)).Remaining);

        var log = Assert.Single(audit.Entries);
        Assert.Equal("StoryCreditHoldSettled", log.Action);
        Assert.DoesNotContain("\"consumedAt\":null", log.After);
        Assert.Contains("\"refunded\":false", log.After);
        Assert.Empty(notifications.Sent);
    }

    private sealed record LoggedEntry(string Action, int EntityId, string After);

    private sealed class RecordingAudit : IAuditLogWriter
    {
        public List<LoggedEntry> Entries { get; } = [];

        public Task LogAsync(int? actorUserId, string action, string entityType, int entityId, object? beforeState, object? afterState,
            CancellationToken cancellationToken = default)
        {
            Entries.Add(new LoggedEntry(action, entityId, JsonSerializer.Serialize(afterState)));
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingNotifications : INotificationService
    {
        public List<(int UserId, NotificationType Type, string Payload)> Sent { get; } = [];

        public Task<NotificationDto> CreateAsync(int recipientUserId, NotificationType type, string? payload, CancellationToken cancellationToken = default)
        {
            Sent.Add((recipientUserId, type, payload ?? ""));
            return Task.FromResult(new NotificationDto());
        }
        public Task<NotificationDto> CreateStoredAsync(int recipientUserId, NotificationType type, string? payload, CancellationToken cancellationToken = default) =>
            CreateAsync(recipientUserId, type, payload, cancellationToken);
        public Task<List<NotificationDto>> ListAsync(int currentUserId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new List<NotificationDto>());
        public Task<List<NotificationDto>> ListAsync(int currentUserId, string? group, CancellationToken cancellationToken) =>
            Task.FromResult(new List<NotificationDto>());
        public Task<StoryPlatform.Application.Common.Models.PagedResult<NotificationDto>> ListPagedAsync(
            int currentUserId, string? group, bool unreadOnly, int pageIndex, int pageSize, CancellationToken cancellationToken = default) =>
            Task.FromResult(new StoryPlatform.Application.Common.Models.PagedResult<NotificationDto>([], 0, pageIndex, pageSize));
        public Task<int> GetUnreadCountAsync(int currentUserId, CancellationToken cancellationToken = default) => Task.FromResult(0);
        public Task MarkAsReadAsync(int notificationId, int currentUserId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task MarkAllAsReadAsync(int currentUserId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(int notificationId, int currentUserId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    /// <summary>Truyện Parent bỏ dở 8 ngày, giữ 1 lượt có ngân sách token, job dàn ý gần nhất ở trạng thái cho trước.</summary>
    private static async Task<(int StoryId, int LotId, int UsageId)> SeedAbandonedHoldAsync(
        TestDatabase database, GenerationJobStatus jobStatus, GenerationFailureSource? failureSource)
    {
        await using var seed = new ApplicationDbContext(database.Options);
        var child = new ChildProfile
        {
            OwnerUserId = database.ParentUserId, Nickname = "Mây", AgeBand = AgeBand.Age_6_8, Language = "vi",
            Status = ChildProfileStatus.Active
        };
        seed.ChildProfiles.Add(child);
        await seed.SaveChangesAsync();
        var story = new Story
        {
            Title = "Chú mèo lạc", AuthorUserId = database.ParentUserId, ChildProfileId = child.Id,
            Scope = StoryScope.Parent, Source = StorySource.Ai, Language = "vi"
        };
        var lot = new CreditLot
        {
            UserId = database.ParentUserId, CreditType = CreditType.AI, Source = CreditSource.Cycle, Total = 3, Remaining = 2,
            ExpiresAt = DateTime.UtcNow.AddDays(30)
        };
        seed.Add(story);
        seed.Add(lot);
        await seed.SaveChangesAsync();
        var usage = new CreditUsage
        {
            UserId = database.ParentUserId, LotId = lot.Id, Amount = 1, Reason = CreditUsageReason.StoryRequest,
            StoryId = story.Id, TokenBudget = 20000
        };
        seed.Add(usage);
        seed.Add(new StoryGenerationJob
        {
            StoryId = story.Id, Operation = GenerationJobOperation.GenerateOutline, Status = jobStatus,
            FailureSource = failureSource, StartedAt = DateTime.UtcNow.AddDays(-8), CompletedAt = DateTime.UtcNow.AddDays(-8)
        });
        await seed.SaveChangesAsync();

        var old = DateTime.UtcNow.AddDays(-8);
        await seed.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE credit_usages SET \"CreatedAt\" = {old}, \"UpdatedAt\" = {old} WHERE \"Id\" = {usage.Id}");
        await seed.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE stories SET \"CreatedAt\" = {old}, \"UpdatedAt\" = {old} WHERE \"Id\" = {story.Id}");
        return (story.Id, lot.Id, usage.Id);
    }
}
