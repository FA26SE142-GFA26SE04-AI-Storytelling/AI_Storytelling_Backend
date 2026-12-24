using System.Net;
using System.Text.Json;
using StoryPlatform.Application.Common.Time;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

/// <summary>
/// F-20, F-21 qua HTTP thật: Creator xem lượt đọc và thu nhập dự kiến của truyện mình; không xem được của người khác.
/// </summary>
public sealed class CreatorStatisticsApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Creator_SeesOwnReadingAndEstimatedEarnings_ButNotAnotherCreators()
    {
        var creator = await factory.AddUserAsync(UserRole.ContentCreator);
        var otherCreator = await factory.AddUserAsync(UserRole.ContentCreator);
        var parent = await factory.AddUserAsync(UserRole.User);
        var now = DateTime.UtcNow;
        // Kỳ báo cáo tính theo ngày Việt Nam như service, nếu không test sai từ 17:00 đến 24:00 UTC.
        var today = VietnamTime.LocalDate(now);
        var (storyId, otherStoryId) = await factory.WithDbAsync(async db =>
        {
            Story Published(UserAccount author, string title) => new()
            {
                AuthorUserId = author.Id, Title = title, Scope = StoryScope.Creator, Source = StorySource.Manual,
                Status = StoryStatus.Ready, IsPublished = true, PublishedAt = now.AddDays(-30), Language = "vi", AgeBand = "6-8"
            };
            var mine = Published(creator, "Chú ếch nhỏ");
            var theirs = Published(otherCreator, "Truyện của người khác");
            var child = new ChildProfile { OwnerUserId = parent.Id, Nickname = "Mây", AgeBand = AgeBand.Age_6_8, Language = "vi", Status = ChildProfileStatus.Active };
            var secondChild = new ChildProfile { OwnerUserId = parent.Id, Nickname = "Gió", AgeBand = AgeBand.Age_6_8, Language = "vi", Status = ChildProfileStatus.Active };
            db.AddRange(mine, theirs, child, secondChild);
            // Doanh thu Gói Sáng tạo 100.000 đ trong kỳ → quỹ Creator 10.000 đ; cũng là gói trả phí của phụ huynh.
            var payment = new PaymentTransaction
            {
                PlanId = 3, PayerUserId = parent.Id, TransactionCode = "SEPAYCRSTATHTTP", Amount = 100000, AiCredits = 4,
                Status = PaymentStatus.Paid, PaidAt = now.AddMinutes(-30), ExpiresAt = now
            };
            db.Add(payment);
            // Mỗi phiên đọc phải có đúng một nguồn vào; ở đây là phụ huynh bàn giao thiết bị.
            var handover = new RefreshToken
            {
                UserAccountId = parent.Id, TokenHash = "creator-stats-handover", SessionScope = SessionScope.Supervisor,
                IssuedAt = now.AddHours(-1), ExpiresAt = now.AddDays(7)
            };
            db.Add(handover);
            await db.SaveChangesAsync();

            StoryVersion AddVersion(Story story)
            {
                const string firstScene = "Cảnh một.";
                const string secondScene = "Cảnh hai.";
                var version = new StoryVersion
                {
                    StoryId = story.Id, VersionNo = 1, IsCurrent = true,
                    Title = story.Title!, Content = firstScene + secondScene
                };
                db.StoryVersions.Add(version);
                db.StoryScenes.AddRange(
                    new StoryScene
                    {
                        StoryVersion = version, SceneIndex = 0, SceneText = firstScene,
                        TextRangeStart = 0, TextRangeEnd = firstScene.Length
                    },
                    new StoryScene
                    {
                        StoryVersion = version, SceneIndex = 1, SceneText = secondScene,
                        TextRangeStart = firstScene.Length, TextRangeEnd = firstScene.Length + secondScene.Length
                    });
                return version;
            }

            var myVersion = AddVersion(mine);
            var theirVersion = AddVersion(theirs);
            await db.SaveChangesAsync();

            db.Add(new UserSubscription
            {
                UserId = parent.Id, PlanId = 3, Status = SubscriptionStatus.Active,
                StartAt = today.AddDays(-1), EndAt = today.AddDays(1), PaymentId = payment.Id
            });
            void AddCompleted(StoryVersion version, ChildProfile reader)
            {
                var session = new ReadingSession
                {
                    StoryId = version.StoryId, StoryVersionId = version.Id, ChildProfileId = reader.Id,
                    Status = SessionStatus.Completed, StartedAt = now.AddMinutes(-20),
                    CompletedAt = now.AddMinutes(-10), TimeSpentSeconds = 600, SupervisorSessionId = handover.Id
                };
                db.Add(session);
                db.TelemetryLogs.Add(new TelemetryLog
                {
                    ReadingSession = session, EventType = TelemetryEventType.PageViewed,
                    EventPayload = """{"page":2}""", OccurredAt = now.AddMinutes(-15)
                });
            }

            AddCompleted(myVersion, child);
            AddCompleted(theirVersion, child);
            AddCompleted(theirVersion, secondChild);
            // Cả hai phiên của cùng trẻ, truyện và ngày đều được tính (tối đa 3 lượt).
            AddCompleted(theirVersion, child);
            db.AddRange(
                new ReadingSession { StoryId = mine.Id, ChildProfileId = secondChild.Id, Status = SessionStatus.Abandoned, StartedAt = now.AddMinutes(-5), SupervisorSessionId = handover.Id },
                new ReadingProgress { StoryId = mine.Id, ChildProfileId = child.Id, IsFavorited = true });
            await db.SaveChangesAsync();
            return (mine.Id, theirs.Id);
        });
        var client = factory.ClientFor(creator);
        var day = now.AddMinutes(-10).ToString("yyyy-MM-dd");
        var period = $"periodStart={today.AddDays(-1):yyyy-MM-dd}&periodEnd={today:yyyy-MM-dd}";

        var reading = await AdminApi.GetDataAsync(client, $"/api/v1/CreatorStatistics/reading?{period}");
        var row = Assert.Single(reading.GetProperty("stories").EnumerateArray());
        Assert.Equal("6-8", row.GetProperty("ageBand").GetString());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("genre").ValueKind);
        Assert.True(row.GetProperty("isPublished").GetBoolean());
        Assert.Equal(
            (storyId, 2, 1, 1, 1, 0.5m),
            (row.GetProperty("storyId").GetInt32(), row.GetProperty("views").GetInt32(), row.GetProperty("favorites").GetInt32(),
                row.GetProperty("completedReadings").GetInt32(), row.GetProperty("validReads").GetInt32(),
                row.GetProperty("completionRate").GetDecimal()));
        // Chỉ có số tổng hợp: không lộ mã hay tên hồ sơ trẻ.
        Assert.DoesNotContain("childProfile", reading.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Gió", reading.GetRawText());
        foreach (var nickname in new[] { "Mây", "Gió" })
        {
            Assert.DoesNotContain(JsonEncodedText.Encode(nickname).ToString(), reading.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }
        Assert.DoesNotContain("Mây", reading.GetRawText());

        var revenue = await AdminApi.GetDataAsync(client, $"/api/v1/CreatorStatistics/revenue?{period}");
        // Quỹ 10.000 đ, 4 lượt → thu nhập của mình 2.500 đ.
        Assert.Equal(
            (1, 2500L),
            (revenue.GetProperty("myValidReads").GetInt32(), revenue.GetProperty("estimatedEarningsVnd").GetInt64()));
        Assert.True(revenue.TryGetProperty("closedEarningsVnd", out _));
        Assert.True(revenue.TryGetProperty("unclosedEstimatedEarningsVnd", out _));
        Assert.True(revenue.TryGetProperty("closedThrough", out _));
        Assert.True(revenue.TryGetProperty("forfeitedValidReads", out _));
        Assert.True(revenue.TryGetProperty("forfeitedEarningsVnd", out _));
        Assert.False(revenue.TryGetProperty("creatorFundVnd", out _));
        Assert.False(revenue.TryGetProperty("totalValidReadsAllCreators", out _));
        Assert.Equal([storyId], revenue.GetProperty("stories").EnumerateArray().Select(item => item.GetProperty("storyId").GetInt32()));
        var revenueStory = Assert.Single(revenue.GetProperty("stories").EnumerateArray());
        Assert.True(revenueStory.TryGetProperty("forfeitedValidReads", out _));
        Assert.True(revenueStory.TryGetProperty("removedForViolationAt", out _));
        Assert.True(revenueStory.TryGetProperty("archivedReason", out _));

        // Truyện của Creator khác → 403 ở cả hai endpoint.
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/CreatorStatistics/reading?{period}&storyId={otherStoryId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/CreatorStatistics/revenue?{period}&storyId={otherStoryId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/CreatorStatistics/reading?{period}&storyId=987654")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/v1/CreatorStatistics/reading?periodStart={day}&periodEnd={now.AddDays(-9):yyyy-MM-dd}")).StatusCode);

        // Creator kia thấy phần của mình: 3 lượt trên tổng 4 lượt → 7.500 đ.
        var theirs = await AdminApi.GetDataAsync(factory.ClientFor(otherCreator), $"/api/v1/CreatorStatistics/revenue?{period}");
        Assert.Equal((3, 7500L), (theirs.GetProperty("myValidReads").GetInt32(), theirs.GetProperty("estimatedEarningsVnd").GetInt64()));
    }

    [Theory]
    [InlineData("/api/v1/CreatorStatistics/reading?periodStart=2026-11-01&periodEnd=2026-11-30")]
    [InlineData("/api/v1/CreatorStatistics/revenue?periodStart=2026-11-01&periodEnd=2026-11-30")]
    [InlineData("/api/v1/CreatorStatistics/content?periodStart=2026-11-01&periodEnd=2026-11-30")]
    public async Task CreatorStatistics_AreContentCreatorOnly(string url)
    {
        foreach (var role in new[] { UserRole.User, UserRole.Moderator, UserRole.Administrator })
        {
            var client = await factory.ClientForNewUserAsync(role);
            // Phụ huynh có truyện chia sẻ xem được lượt đọc và thu nhập của mình, không xem được tab nội dung của Creator.
            var expected = role == UserRole.User && !url.Contains("/content?") ? HttpStatusCode.OK : HttpStatusCode.Forbidden;
            Assert.Equal(expected, (await client.GetAsync(url)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Creator_SeesOwnContentStatistics_AndQueryParametersCannotReachAnotherCreator()
    {
        var creator = await factory.AddUserAsync(UserRole.ContentCreator);
        var otherCreator = await factory.AddUserAsync(UserRole.ContentCreator);
        var now = DateTime.UtcNow;
        var otherStoryId = await factory.WithDbAsync(async db =>
        {
            Story New(UserAccount author, StoryStatus status, bool published) => new()
            {
                AuthorUserId = author.Id, Title = "Truyện", Scope = StoryScope.Creator, Source = StorySource.Manual,
                Status = status, IsPublished = published, PublishedAt = published ? now.AddDays(-30) : null,
                Language = "vi", AgeBand = "6-8"
            };
            var published = New(creator, StoryStatus.Ready, true);
            var draft = New(creator, StoryStatus.Draft, false);
            var theirs = New(otherCreator, StoryStatus.Ready, true);
            db.AddRange(published, draft, theirs);
            await db.SaveChangesAsync();
            db.Add(new ModerationItem
            {
                ItemType = ModerationItemType.PublicStoryReview, StoryId = published.Id, CreatedByUserId = creator.Id,
                Status = ModerationItemStatus.Approved, DecidedAt = now.AddHours(-1)
            });
            await db.SaveChangesAsync();
            return theirs.Id;
        });
        var client = factory.ClientFor(creator);
        // Kỳ báo cáo tính theo ngày Việt Nam như service, nếu không test sai từ 17:00 đến 24:00 UTC.
        var today = VietnamTime.LocalDate(now);
        var period = $"periodStart={today.AddDays(-1):yyyy-MM-dd}&periodEnd={today:yyyy-MM-dd}";

        // creatorId / storyId trong query không có tác dụng: kết quả vẫn là của người đăng nhập.
        var content = await AdminApi.GetDataAsync(
            client, $"/api/v1/CreatorStatistics/content?{period}&creatorId={otherCreator.Id}&storyId={otherStoryId}");

        Assert.Equal(
            (1, 1, 0, 0, 1),
            (content.GetProperty("published").GetInt32(), content.GetProperty("draft").GetInt32(),
                content.GetProperty("pendingReview").GetInt32(), content.GetProperty("ready").GetInt32(),
                content.GetProperty("submissionsApproved").GetInt32()));
        Assert.Equal("Creator", content.GetProperty("tier").GetString());
        Assert.True(content.GetProperty("remainingAiCredits").GetInt32() >= 0);
        Assert.Equal(4, content.GetProperty("partnerProgress").GetProperty("criteria").GetArrayLength());
        Assert.False(content.GetProperty("partnerProgress").GetProperty("isEligible").GetBoolean());
        // Chỉ có số tổng hợp: không lộ nội dung truyện, feedback hay dữ liệu của trẻ.
        var raw = content.GetRawText();
        foreach (var forbidden in new[] { "childProfile", "feedback", "title" })
        {
            Assert.DoesNotContain(forbidden, raw, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(
            $"/api/v1/CreatorStatistics/content?periodStart={now:yyyy-MM-dd}&periodEnd={now.AddDays(-5):yyyy-MM-dd}")).StatusCode);
    }

    [Theory]
    [InlineData("/api/v1/BusinessReport/admin/revenue?periodStart=2026-11-01&periodEnd=2026-11-30")]
    [InlineData("/api/v1/Payment/admin/transactions")]
    [InlineData("/api/v1/BusinessReport/admin/creators?periodStart=2026-11-01&periodEnd=2026-11-30")]
    public async Task Creator_CannotCallAdminStatistics(string url)
    {
        var client = await factory.ClientForNewUserAsync(UserRole.ContentCreator);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Admin_SeesCreatorStatisticsOfThePeriod_IncludingEveryCreator()
    {
        var creator = await factory.AddUserAsync(UserRole.ContentCreator);
        var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);

        var result = await AdminApi.GetDataAsync(admin,
            "/api/v1/BusinessReport/admin/creators?periodStart=2026-11-01&periodEnd=2026-11-30");

        Assert.Equal("2026-11-30", result.GetProperty("periodEnd").GetDateTime().ToString("yyyy-MM-dd"));
        var row = result.GetProperty("creators").EnumerateArray()
            .Single(item => item.GetProperty("creatorUserId").GetInt32() == creator.Id);
        Assert.Equal(("Active", "Standard"), (row.GetProperty("status").GetString(), row.GetProperty("tier").GetString()));
        Assert.True(result.GetProperty("totalCreators").GetInt32() >= 1);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync(
            "/api/v1/BusinessReport/admin/creators?periodStart=2026-11-30&periodEnd=2026-11-01")).StatusCode);
    }
}
