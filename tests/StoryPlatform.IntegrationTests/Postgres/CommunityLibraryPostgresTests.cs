using StoryPlatform.Application.Features.Stories.DTOs;
using StoryPlatform.Application.Features.Stories.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.Persistence;
using StoryPlatform.Infrastructure.Persistence.Repositories;
using Xunit;

namespace StoryPlatform.IntegrationTests.Postgres;

// Opt-in only (STORYPLATFORM_TEST_PG): các truy vấn gộp của thư viện cộng đồng và GET /Story/summary trên PostgreSQL thật.
// Spec: docs/superpowers/specs/2026-12-23-community-library-query-design.md
public sealed class CommunityLibraryPostgresTests(AuthoringGuidePostgresFixture fixture) : IClassFixture<AuthoringGuidePostgresFixture>
{
    [PostgresFact]
    public async Task Community_list_counts_match_the_database()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        var now = DateTime.UtcNow;
        var busy = CreatorStory(database.ParentUserId);
        var quiet = CreatorStory(database.ParentUserId);
        await using (var db = new ApplicationDbContext(database.Options))
        {
            // Lưu truyện trước: phiên bản chép StoryId vào bảng metadata ngay khi lưu.
            db.AddRange(busy, quiet);
            await db.SaveChangesAsync();
            var version = new StoryVersion { StoryId = busy.Id, VersionNo = 1, IsCurrent = true, Title = "Thỏ", Content = "Chú thỏ." };
            var segment = new StorySegment
            {
                SegmentOrder = 1, StartOffset = 0, EndOffset = 8, TextContent = "Chú thỏ.",
                StoryScene = new StoryScene { StoryVersion = version, SceneIndex = 0, TextRangeStart = 0, TextRangeEnd = 8, SceneText = "Chú thỏ." }
            };
            var child = new ChildProfile { OwnerUserId = database.ParentUserId, Nickname = "Bé", AgeBand = AgeBand.Age_6_8 };
            var supervisor = new RefreshToken
            {
                UserAccountId = database.ParentUserId, TokenHash = new string('a', 64),
                SessionScope = SessionScope.Supervisor, IssuedAt = now, ExpiresAt = now.AddHours(1)
            };
            db.Add(new StoryVersion { StoryId = quiet.Id, VersionNo = 1, IsCurrent = true, Title = "Rùa", Content = "Chú rùa." });
            db.AddRange(Enumerable.Range(0, 3).Select(_ =>
                new ReadingSession { ChildProfile = child, Story = busy, SupervisorSession = supervisor, StartedAt = now }));
            db.Add(new ReadingProgress { ChildProfile = child, Story = busy, IsFavorited = true });
            db.AddRange(
                new StoryRating { Story = busy, ReviewerUserId = database.ParentUserId, Rating = 4 },
                new StoryRating { Story = busy, ReviewerUserId = database.ModeratorId, Rating = 4 },
                new StoryRating { Story = busy, ReviewerUserId = database.SecondModeratorId, Rating = 5 },
                new StoryRating { Story = busy, ReviewerUserId = database.AdministratorId, Rating = 1, Status = StoryRatingStatus.Hidden });
            db.Add(new QuizItem { StoryVersion = version, Question = "Ai là nhân vật chính?" });
            db.Add(new MediaAsset
            {
                StoryVersion = version, StorySegment = segment, Type = MediaType.TtsAudio, Status = MediaStatus.Ready,
                WordTimings = "[{\"start\":0,\"end\":3,\"time\":0}]"
            });
            await db.SaveChangesAsync();
        }

        await using var context = new ApplicationDbContext(database.Options);
        await using var uow = new UnitOfWork(context);
        var items = (await new StoryService(uow).GetPublishedCreatorStoriesAsync(
            new StoryFilterRequestDto { AuthorUserId = database.ParentUserId, OrderBy = StoryService.OrderByViews, IsDescending = true })).Items;

        Assert.Equal(
            [(busy.Id, 3, 1, (double?)4.3, 3, true, true), (quiet.Id, 0, 0, null, 0, false, false)],
            items.Select(x => (x.Id, x.ViewCount, x.FavoriteCount, x.AverageRating, x.RatingCount, x.HasQuiz, x.HasWordHighlight)));
    }

    [PostgresFact]
    public async Task Story_summary_counts_by_group()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using (var db = new ApplicationDbContext(database.Options))
        {
            var child = new ChildProfile { OwnerUserId = database.ParentUserId, Nickname = "Bé", AgeBand = AgeBand.Age_6_8 };
            db.AddRange(new[] { StoryStatus.Ready, StoryStatus.Ready, StoryStatus.Draft }.Select(status => new Story
            {
                Title = "Thỏ", AuthorUserId = database.ParentUserId, ChildProfile = child, Scope = StoryScope.Parent,
                Source = StorySource.Ai, Status = status, AgeBand = "6-8"
            }));
            await db.SaveChangesAsync();
        }

        await using var context = new ApplicationDbContext(database.Options);
        await using var uow = new UnitOfWork(context);
        var summary = await new StoryService(uow).GetStorySummaryAsync(database.ParentUserId);

        Assert.Equal([("Draft", 1), ("Ready", 2)], summary.Groups.Select(x => (x.Status, x.Count)).Order());
    }

    private static Story CreatorStory(int authorUserId) => new()
    {
        Title = "Truyện", AuthorUserId = authorUserId, Scope = StoryScope.Creator, Source = StorySource.Ai,
        Status = StoryStatus.Ready, IsPublished = true, AgeBand = "6-8"
    };
}
