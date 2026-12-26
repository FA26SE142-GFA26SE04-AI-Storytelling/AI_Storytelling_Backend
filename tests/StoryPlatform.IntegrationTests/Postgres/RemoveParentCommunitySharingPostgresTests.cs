using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.Migrations;
using StoryPlatform.Infrastructure.Persistence;
using Xunit;

namespace StoryPlatform.IntegrationTests.Postgres;

/// <summary>Migration RemoveParentCommunitySharing gỡ truyện phụ huynh chia sẻ, đóng yêu cầu và ngừng bán gói lượt gửi duyệt.</summary>
public sealed class RemoveParentCommunitySharingPostgresTests(AuthoringGuidePostgresFixture fixture) : IClassFixture<AuthoringGuidePostgresFixture>
{
    private const string Previous = "AddParentIncomeEnrollment";
    private const string Target = "RemoveParentCommunitySharing";
    private static readonly DateTime Earlier = new(2026, 12, 25, 0, 0, 0, DateTimeKind.Utc);

    private static async Task<ApplicationDbContext> BeforeAsync(DbContextOptions<ApplicationDbContext> options)
    {
        var db = new ApplicationDbContext(options);
        await db.GetService<IMigrator>().MigrateAsync(Previous);
        return db;
    }

    private static async Task ApplyAsync(ApplicationDbContext db)
    {
        await db.GetService<IMigrator>().MigrateAsync(Target);
        db.ChangeTracker.Clear();
    }

    private static async Task<int> CreatorAsync(ApplicationDbContext db)
    {
        var creator = new UserAccount
        {
            Username = "it_creator", Email = "it_creator@example.test", PasswordHash = "x", FullName = "Creator",
            Role = UserRole.ContentCreator,
            Status = AccountStatus.Active
        };
        db.Users.Add(creator);
        await db.SaveChangesAsync();
        return creator.Id;
    }

    private static async Task<Story> StoryAsync(ApplicationDbContext db, int authorId, bool published = true,
        StoryScope scope = StoryScope.Creator, DateTime? unpublishedAt = null)
    {
        var story = new Story
        {
            AuthorUserId = authorId, Scope = scope, Source = StorySource.Manual, Title = "Chú ếch", Language = "vi",
            CreateOperationId = Guid.NewGuid().ToString("N"), Status = StoryStatus.Ready, IsPublished = published,
            PublishedAt = Earlier, UnpublishedAt = unpublishedAt, ChildVisibleAt = published ? Earlier : null
        };
        db.Stories.Add(story);
        await db.SaveChangesAsync();
        return story;
    }

    private static async Task<ModerationItem> ItemAsync(ApplicationDbContext db, Story story, ModerationItemStatus status,
        ModerationItemType type = ModerationItemType.PublicStoryReview, bool pendingVersion = true)
    {
        var version = new StoryVersion { StoryId = story.Id, VersionNo = 1, IsCurrent = true, Title = story.Title!, Content = "Ếch con." };
        version.AuthoringMetadata.StoryId = story.Id;
        version.Moderation.ReviewStatus = pendingVersion ? VersionReviewStatus.Pending : VersionReviewStatus.None;
        version.Moderation.ReviewSubmittedAt = pendingVersion ? Earlier : null;
        db.StoryVersions.Add(version);
        await db.SaveChangesAsync();
        var item = new ModerationItem { StoryId = story.Id, StoryVersionId = version.Id, ItemType = type, Status = status, RowVersion = 4 };
        db.ModerationItems.Add(item);
        await db.SaveChangesAsync();
        return item;
    }

    [PostgresFact]
    public async Task Takes_down_published_shares_only()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = await BeforeAsync(database.Options);
        var creatorId = await CreatorAsync(db);
        var share = await StoryAsync(db, database.ParentUserId);
        var left = await StoryAsync(db, database.ParentUserId, published: false, unpublishedAt: Earlier);
        var creatorStory = await StoryAsync(db, creatorId);
        var family = await StoryAsync(db, database.ParentUserId, scope: StoryScope.Parent);

        await ApplyAsync(db);

        var stories = await db.Stories.AsNoTracking().ToDictionaryAsync(x => x.Id);
        Assert.False(stories[share.Id].IsPublished);
        Assert.NotNull(stories[share.Id].UnpublishedAt);
        Assert.Null(stories[share.Id].ChildVisibleAt);
        Assert.Equal((StoryScope.Creator, database.ParentUserId, (DateTime?)Earlier, (DateTime?)null),
            (stories[share.Id].Scope, stories[share.Id].AuthorUserId, stories[share.Id].PublishedAt, stories[share.Id].ArchivedAt));
        Assert.Equal((DateTime?)Earlier, stories[left.Id].UnpublishedAt);
        foreach (var id in new[] { creatorStory.Id, family.Id })
            Assert.Equal((true, (DateTime?)null, (DateTime?)Earlier), (stories[id].IsPublished, stories[id].UnpublishedAt, stories[id].ChildVisibleAt));
    }

    [PostgresFact]
    public async Task Closes_open_items_of_shares()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = await BeforeAsync(database.Options);
        var creatorId = await CreatorAsync(db);
        async Task<ModerationItem> OfParentAsync(ModerationItemStatus status, ModerationItemType type = ModerationItemType.PublicStoryReview) =>
            await ItemAsync(db, await StoryAsync(db, database.ParentUserId, published: false), status, type);
        var pending = await OfParentAsync(ModerationItemStatus.Pending);
        var claimed = await OfParentAsync(ModerationItemStatus.Claimed);
        var removal = await OfParentAsync(ModerationItemStatus.Pending, ModerationItemType.PublicStoryRemoval);
        var approved = await OfParentAsync(ModerationItemStatus.Approved);
        var report = await OfParentAsync(ModerationItemStatus.Pending, ModerationItemType.ContentReport);
        var ofCreator = await ItemAsync(db, await StoryAsync(db, creatorId, published: false), ModerationItemStatus.Pending);

        await ApplyAsync(db);

        var items = await db.ModerationItems.AsNoTracking().ToDictionaryAsync(x => x.Id);
        foreach (var id in new[] { pending.Id, removal.Id })
        {
            Assert.Equal((ModerationItemStatus.Withdrawn, "parent_community_removed", 5), (items[id].Status, items[id].ClosedReason, items[id].RowVersion));
            Assert.NotNull(items[id].WithdrawnAt);
        }
        Assert.Equal((ModerationItemStatus.Closed, "parent_community_removed", 5),
            (items[claimed.Id].Status, items[claimed.Id].ClosedReason, items[claimed.Id].RowVersion));
        Assert.NotNull(items[claimed.Id].DecidedAt);
        foreach (var kept in new[] { approved, report, ofCreator })
            Assert.Equal((kept.Status, (string?)null, 4), (items[kept.Id].Status, items[kept.Id].ClosedReason, items[kept.Id].RowVersion));

        var versions = await db.StoryVersions.AsNoTracking().ToDictionaryAsync(x => x.Id);
        foreach (var item in new[] { pending, claimed })
            Assert.Equal((VersionReviewStatus.None, (DateTime?)null),
                (versions[item.StoryVersionId!.Value].Moderation.ReviewStatus, versions[item.StoryVersionId!.Value].Moderation.ReviewSubmittedAt));
        Assert.Equal(VersionReviewStatus.Pending, versions[ofCreator.StoryVersionId!.Value].Moderation.ReviewStatus);
    }

    [PostgresFact]
    public async Task Stops_selling_every_parent_submit_add_on()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = await BeforeAsync(database.Options);
        await db.SubscriptionPlans.Where(x => x.PlanType == PlanType.AddOn).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, true));
        db.SubscriptionPlans.Add(new SubscriptionPlan
        {
            Name = "Gói admin đổi tên", Audience = PlanAudience.User, PlanType = PlanType.AddOn, PriceVnd = 9000, AiCredits = 1, SubmitCredits = 2
        });
        await db.SaveChangesAsync();
        var sellingBefore = await SellingAsync();

        await ApplyAsync(db);

        var stopped = sellingBefore.Except(await SellingAsync()).ToList();
        Assert.Equal(2, stopped.Count);
        Assert.All(stopped, x => Assert.Equal((PlanAudience.User, true), (x.Audience, x.Submit)));

        async Task<List<(int Id, PlanAudience Audience, bool Submit)>> SellingAsync() =>
            (await db.SubscriptionPlans.AsNoTracking().Where(x => x.IsActive).ToListAsync()).Select(x => (x.Id, x.Audience, x.SubmitCredits > 0)).ToList();
    }

    [PostgresFact]
    public async Task Closes_income_enrollment_but_keeps_past_windows()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = await BeforeAsync(database.Options);
        var past = new ParentIncomeWindow { UserId = database.ParentUserId, Kind = ParentIncomeWindowKind.Transition, StartsAt = Earlier.AddDays(-9), EndsAt = Earlier };
        var open = new ParentIncomeWindow { UserId = database.ParentUserId, StartsAt = Earlier };
        var application = new ParentIncomeApplication
        {
            ApplicantUserId = database.ParentUserId, PenName = "Mẹ Sóc", Introduction = "Giới thiệu", TermsVersion = "2026-12", TermsAcceptedAt = Earlier
        };
        db.AddRange(past, open, application);
        await db.SaveChangesAsync();

        await ApplyAsync(db);

        var windows = await db.ParentIncomeWindows.AsNoTracking().ToDictionaryAsync(x => x.Id);
        Assert.Equal((DateTime?)Earlier, windows[past.Id].EndsAt);
        Assert.Equal(Earlier, windows[open.Id].StartsAt);
        Assert.NotNull(windows[open.Id].EndsAt);
        Assert.True((await db.ParentIncomeApplications.IgnoreQueryFilters().AsNoTracking().SingleAsync()).IsDeleted);
    }

    // Giờ của API có thể nhanh hơn giờ của database; ràng buộc EndsAt >= StartsAt không được làm hỏng lần triển khai.
    [PostgresFact]
    public async Task Closes_a_window_that_starts_after_the_database_clock()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = await BeforeAsync(database.Options);
        db.Add(new ParentIncomeWindow { UserId = database.ParentUserId, StartsAt = DateTime.UtcNow.AddHours(1) });
        await db.SaveChangesAsync();

        await ApplyAsync(db);

        var window = await db.ParentIncomeWindows.AsNoTracking().SingleAsync();
        Assert.Equal((DateTime?)window.StartsAt, window.EndsAt);

        await db.Database.ExecuteSqlRawAsync(RemoveParentCommunitySharing.TakeDownSql);
        Assert.Equal(window.UpdatedAt, (await db.ParentIncomeWindows.AsNoTracking().SingleAsync()).UpdatedAt);
    }

    [PostgresFact]
    public async Task Running_twice_changes_nothing_more()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = await BeforeAsync(database.Options);
        await ItemAsync(db, await StoryAsync(db, database.ParentUserId), ModerationItemStatus.Claimed);
        db.Add(new ParentIncomeWindow { UserId = database.ParentUserId, StartsAt = Earlier });
        await db.SaveChangesAsync();
        await ApplyAsync(db);
        var first = await StateAsync();

        await db.Database.ExecuteSqlRawAsync(RemoveParentCommunitySharing.TakeDownSql);

        Assert.Equal(first, await StateAsync());

        async Task<string> StateAsync()
        {
            db.ChangeTracker.Clear();
            var story = await db.Stories.AsNoTracking().SingleAsync();
            var item = await db.ModerationItems.AsNoTracking().SingleAsync();
            var window = await db.ParentIncomeWindows.AsNoTracking().SingleAsync();
            return $"{story.UnpublishedAt:O}|{story.UpdatedAt:O}|{item.Status}|{item.RowVersion}|{item.DecidedAt:O}|{item.UpdatedAt:O}|{window.EndsAt:O}|{window.UpdatedAt:O}";
        }
    }
}
