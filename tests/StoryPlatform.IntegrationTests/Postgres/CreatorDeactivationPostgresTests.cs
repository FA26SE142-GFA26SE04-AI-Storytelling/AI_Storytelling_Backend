using Microsoft.EntityFrameworkCore;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.Administration.DTOs;
using StoryPlatform.Application.Features.Administration.Services;
using StoryPlatform.Application.Features.AuditLogs.Services;
using StoryPlatform.Application.Features.Notifications.DTOs;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.Notifications.Services;
using StoryPlatform.Application.Features.TokenQuota.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.Persistence;
using StoryPlatform.Infrastructure.Persistence.Repositories;
using Xunit;

namespace StoryPlatform.IntegrationTests.Postgres;

// Opt-in only (STORYPLATFORM_TEST_PG). RowVersion là token đồng thời và FindAsync đọc AsNoTracking: chỉ EF thật mới lộ lỗi
// so nhầm RowVersion đã tăng, khiến Admin không vô hiệu hoá được Creator còn bài chờ duyệt.
public sealed class CreatorDeactivationPostgresTests(AuthoringGuidePostgresFixture fixture) : IClassFixture<AuthoringGuidePostgresFixture>
{
    [PostgresFact]
    public async Task Deactivate_WithOpenSubmissions_ClosesThemAndRefundsOnlyPending()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        var seeded = await SeedAsync(database);

        await using (var context = new ApplicationDbContext(database.Options))
        await using (var uow = new UnitOfWork(context))
        {
            var result = await CreateSut(uow).DeactivateAsync(database.AdministratorId, seeded.CreatorId, Reason());
            Assert.Equal((1, 1), (result.WithdrawnSubmissions, result.ClosedSubmissions));
        }

        await using var db = new ApplicationDbContext(database.Options);
        Assert.Equal(AccountStatus.Suspended, (await db.Set<UserAccount>().SingleAsync(user => user.Id == seeded.CreatorId)).Status);
        var pending = await db.Set<ModerationItem>().SingleAsync(item => item.Id == seeded.PendingItemId);
        Assert.Equal((ModerationItemStatus.Withdrawn, 1), (pending.Status, pending.RowVersion));
        Assert.NotNull(pending.WithdrawnAt);
        var claimed = await db.Set<ModerationItem>().SingleAsync(item => item.Id == seeded.ClaimedItemId);
        Assert.Equal((ModerationItemStatus.Closed, 1, CreatorAccountService.ClosedReason),
            (claimed.Status, claimed.RowVersion, claimed.ClosedReason));

        // Bài đang chờ được trả lượt gửi duyệt; bài đã có Moderator nhận thì không.
        Assert.NotNull((await db.Set<CreditUsage>().SingleAsync(usage => usage.ModerationItemId == seeded.PendingItemId)).RefundedAt);
        Assert.Null((await db.Set<CreditUsage>().SingleAsync(usage => usage.ModerationItemId == seeded.ClaimedItemId)).RefundedAt);
        Assert.Equal(4, (await db.Set<CreditLot>().SingleAsync(lot => lot.Id == seeded.LotId)).Remaining);
    }

    [PostgresFact]
    public async Task Deactivate_WhenSubmissionChangesConcurrently_Is409AndRollsBack()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        var seeded = await SeedAsync(database);

        await using (var context = new ApplicationDbContext(database.Options))
        await using (var uow = new UnitOfWork(context))
        {
            // Bản đã đọc trước khi người khác đổi mục: RowVersion gốc không còn khớp DB.
            await uow.Repository<ModerationItem>().GetByIdAsync(seeded.PendingItemId);
            await using (var other = new ApplicationDbContext(database.Options))
            {
                await other.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE moderation_items SET \"RowVersion\" = \"RowVersion\" + 1 WHERE \"Id\" = {seeded.PendingItemId}");
            }

            await Assert.ThrowsAsync<ConflictException>(
                () => CreateSut(uow).DeactivateAsync(database.AdministratorId, seeded.CreatorId, Reason()));
        }

        await using var db = new ApplicationDbContext(database.Options);
        Assert.Equal(AccountStatus.Active, (await db.Set<UserAccount>().SingleAsync(user => user.Id == seeded.CreatorId)).Status);
        Assert.Equal(ModerationItemStatus.Pending,
            (await db.Set<ModerationItem>().SingleAsync(item => item.Id == seeded.PendingItemId)).Status);
        Assert.Equal(3, (await db.Set<CreditLot>().SingleAsync(lot => lot.Id == seeded.LotId)).Remaining);
    }

    private sealed class NoRealtime : INotificationRealtimePublisher
    {
        public Task PublishAsync(int recipientUserId, NotificationDto notification, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed record Seeded(int CreatorId, int PendingItemId, int ClaimedItemId, int LotId);

    private static DeactivateCreatorRequestDto Reason() => new() { Reason = "Vi phạm quy định nội dung" };

    private static CreatorAccountService CreateSut(UnitOfWork uow) =>
        new(uow, new AuditLogWriter(uow), new NotificationService(uow, new NoRealtime()), new TokenQuotaService(uow));

    /// <summary>Creator có một bài đang chờ và một bài Moderator đã nhận, mỗi bài đã trừ 1 lượt gửi duyệt (lô 5, còn 3).</summary>
    private static async Task<Seeded> SeedAsync(TestDatabase database)
    {
        await using var seed = new ApplicationDbContext(database.Options);
        var creator = new UserAccount
        {
            Username = "deactivate_creator", Email = "deactivate_creator@example.test", FullName = "Lê Thị Mai", PasswordHash = "x",
            Role = UserRole.ContentCreator, Status = AccountStatus.Active
        };
        seed.Add(creator);
        await seed.SaveChangesAsync();

        var stories = new[] { CreatorStory(creator.Id, "Bài đang chờ"), CreatorStory(creator.Id, "Bài đã nhận") };
        var lot = new CreditLot
        {
            UserId = creator.Id, CreditType = CreditType.Submit, Source = CreditSource.CreatorMonthly, Total = 5, Remaining = 3,
            ExpiresAt = DateTime.UtcNow.AddDays(30)
        };
        seed.AddRange(stories);
        seed.Add(lot);
        await seed.SaveChangesAsync();

        var pending = Submission(creator.Id, stories[0].Id, ModerationItemStatus.Pending);
        var claimed = Submission(creator.Id, stories[1].Id, ModerationItemStatus.Claimed);
        claimed.ClaimedByUserId = database.ModeratorId;
        claimed.ClaimedAt = DateTime.UtcNow;
        seed.AddRange(pending, claimed);
        await seed.SaveChangesAsync();

        seed.AddRange(new[] { pending, claimed }.Select(item => new CreditUsage
        {
            UserId = creator.Id, LotId = lot.Id, Amount = 1, Reason = CreditUsageReason.PublicSubmission, ModerationItemId = item.Id
        }));
        await seed.SaveChangesAsync();
        return new Seeded(creator.Id, pending.Id, claimed.Id, lot.Id);
    }

    private static Story CreatorStory(int authorId, string title) => new()
    {
        Title = title, AuthorUserId = authorId, Scope = StoryScope.Creator, Source = StorySource.Manual, Language = "vi"
    };

    private static ModerationItem Submission(int creatorId, int storyId, ModerationItemStatus status) => new()
    {
        ItemType = ModerationItemType.PublicStoryReview, CreatedByUserId = creatorId, StoryId = storyId, Status = status
    };
}
