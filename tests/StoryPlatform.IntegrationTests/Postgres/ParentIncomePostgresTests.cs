using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.Persistence;
using Xunit;

namespace StoryPlatform.IntegrationTests.Postgres;

/// <summary>Migration và unique index của bảng nhận thu nhập; bảng được giữ để tính lại kỳ cũ dù tính năng đã gỡ.</summary>
public sealed class ParentIncomePostgresTests(AuthoringGuidePostgresFixture fixture) : IClassFixture<AuthoringGuidePostgresFixture>
{
    private const string PreviousMigration = "SellParentSubmitCreditsSingly";
    private const string Migration = "AddParentIncomeEnrollment";
    private static readonly DateTime FirstPublished = new(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc);

    [PostgresFact]
    public async Task Migration_GivesPublishedParentsThirtyFullDays()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(PreviousMigration);
        // Dùng lại bốn tài khoản của fixture: phụ huynh có truyện đăng, phụ huynh chỉ có nháp, Creator, phụ huynh đã xóa.
        await SetRoleAsync(db, database.SecondModeratorId, "User");
        await SetRoleAsync(db, database.ModeratorId, "ContentCreator");
        await SetRoleAsync(db, database.AdministratorId, "User", deleted: true);
        db.AddRange(
            Share(database.ParentUserId, FirstPublished.AddDays(2)), Share(database.ParentUserId, FirstPublished),
            Share(database.SecondModeratorId, null), Share(database.ModeratorId, FirstPublished),
            Share(database.AdministratorId, FirstPublished));
        await db.SaveChangesAsync();

        var before = DateTime.UtcNow;
        await migrator.MigrateAsync(Migration);

        await AssertTransitionAsync(db, database.ParentUserId, before);
    }

    [PostgresFact]
    public async Task Migration_DownThenUp_DoesNotDuplicate()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        var migrator = db.GetService<IMigrator>();
        db.Add(Share(database.ParentUserId, FirstPublished));
        await db.SaveChangesAsync();

        for (var round = 0; round < 2; round++)
        {
            await migrator.MigrateAsync(PreviousMigration);
            Assert.False(await db.Notifications.AnyAsync());
            var before = DateTime.UtcNow;
            await migrator.MigrateAsync(Migration);
            await AssertTransitionAsync(db, database.ParentUserId, before);
        }
    }

    [PostgresFact]
    public async Task Index_AllowsOnlyOnePendingApplicationAndOneOpenWindowPerParent()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await AddAsync(database, Application(database.ParentUserId), Window(database.ParentUserId, null),
            Window(database.ParentUserId, FirstPublished.AddDays(1)));

        await Assert.ThrowsAsync<DbUpdateException>(() => AddAsync(database, Application(database.ParentUserId)));
        await Assert.ThrowsAsync<DbUpdateException>(() => AddAsync(database, Window(database.ParentUserId, null)));
        await Assert.ThrowsAsync<DbUpdateException>(() => AddAsync(database, Window(database.ParentUserId, FirstPublished.AddDays(-1))));
    }

    [PostgresFact]
    public async Task Index_RejectsPenNameDifferingOnlyByCase()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        (await db.Users.SingleAsync(x => x.Id == database.ParentUserId)).CommunityPenName = "Mẹ Sóc";
        await db.SaveChangesAsync();
        (await db.Users.SingleAsync(x => x.Id == database.ModeratorId)).CommunityPenName = "mẹ sóc";

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    private static async Task AssertTransitionAsync(ApplicationDbContext db, int parentId, DateTime migratedAt)
    {
        var window = Assert.Single(await db.ParentIncomeWindows.AsNoTracking().ToListAsync());
        Assert.Equal((parentId, ParentIncomeWindowKind.Transition, FirstPublished), (window.UserId, window.Kind, window.StartsAt));
        // Đủ 30 ngày: hết lúc 00:00 giờ Việt Nam của ngày chạy + 31.
        var localDay = migratedAt.AddHours(7).Date;
        Assert.Equal(DateTime.SpecifyKind(localDay.AddDays(31).AddHours(-7), DateTimeKind.Utc), window.EndsAt);
        var notice = Assert.Single(await db.Notifications.AsNoTracking().ToListAsync());
        Assert.Equal((parentId, NotificationType.ParentIncomeEnrollmentRequired), (notice.RecipientUserId, notice.Type));
        Assert.Contains("transitionEndsAt", notice.Payload);
    }

    private static Task SetRoleAsync(ApplicationDbContext db, int userId, string role, bool deleted = false) =>
        db.Database.ExecuteSqlAsync($"""UPDATE user_accounts SET "Role" = {role}, "IsDeleted" = {deleted} WHERE "Id" = {userId}""");

    private static async Task AddAsync(TestDatabase database, params object[] rows)
    {
        await using var db = new ApplicationDbContext(database.Options);
        db.AddRange(rows);
        await db.SaveChangesAsync();
    }

    private static Story Share(int authorId, DateTime? publishedAt) => new()
    {
        AuthorUserId = authorId, Scope = StoryScope.Creator, Source = StorySource.Manual, Title = "Bản chia sẻ", Language = "vi",
        Status = StoryStatus.Ready, IsPublished = publishedAt != null, PublishedAt = publishedAt
    };

    private static ParentIncomeApplication Application(int userId, string penName = "Mẹ Sóc") => new()
    {
        ApplicantUserId = userId, PenName = penName, Introduction = "Mình viết truyện ngắn cho con mỗi tối.",
        TermsVersion = "2026-12", TermsAcceptedAt = FirstPublished
    };

    private static ParentIncomeWindow Window(int userId, DateTime? endsAt) => new()
    {
        UserId = userId, StartsAt = FirstPublished, EndsAt = endsAt
    };
}
