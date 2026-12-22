using System.Net;
using System.Text.Json;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

public sealed class ListPagingApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task NotificationsPaged_ReturnsOwnPage_AndLegacyListStaysAnArray()
    {
        var user = await factory.AddUserAsync(UserRole.User);
        var other = await factory.AddUserAsync(UserRole.User);
        await factory.WithDbAsync(async db =>
        {
            for (var i = 0; i < 3; i++)
                db.Notifications.Add(new Notification { RecipientUserId = user.Id, Type = NotificationType.SupervisionInvite,
                    Status = i == 0 ? NotificationReadStatus.Read : NotificationReadStatus.Unread });
            db.Notifications.Add(new Notification { RecipientUserId = other.Id, Type = NotificationType.SupervisionInvite });
            return await db.SaveChangesAsync();
        });
        using var client = factory.ClientFor(user);

        var page = await AdminApi.GetDataAsync(client, "/api/v1/Notification/paged?pageIndex=2&pageSize=2");
        Assert.Equal(3, page.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, page.GetProperty("items").GetArrayLength());
        Assert.False(page.GetProperty("hasNextPage").GetBoolean());

        var unread = await AdminApi.GetDataAsync(client, "/api/v1/Notification/paged?group=supervisors&unreadOnly=true");
        Assert.Equal(2, unread.GetProperty("totalCount").GetInt32());
        Assert.Equal(20, unread.GetProperty("pageSize").GetInt32());

        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/Notification/paged?group=nonsense")).StatusCode);
        Assert.Equal(3, (await AdminApi.GetDataAsync(client, "/api/v1/Notification")).GetArrayLength());
    }

    [Fact]
    public async Task EventListsPaged_ReturnPages_AndKeepAccessRules()
    {
        var lead = await factory.AddUserAsync(UserRole.Moderator);
        var stranger = await factory.AddUserAsync(UserRole.Moderator);
        var parent = await factory.AddUserAsync(UserRole.User);
        var eventId = await SeedEventAsync(lead.Id, parent.Id);
        using var leadClient = factory.ClientFor(lead);
        using var strangerClient = factory.ClientFor(stranger);
        using var parentClient = factory.ClientFor(parent);

        foreach (var list in new[] { "submissions", "votes", "appeals" })
        {
            var url = $"/api/v1/events/{eventId}/{list}";
            var page = await AdminApi.GetDataAsync(leadClient, url + "/paged");
            Assert.Equal(1, page.GetProperty("totalCount").GetInt32());
            Assert.Single(page.GetProperty("items").EnumerateArray());
            Assert.Equal(JsonValueKind.Array, (await AdminApi.GetDataAsync(leadClient, url)).ValueKind);
            Assert.Equal(HttpStatusCode.Forbidden, (await parentClient.GetAsync(url + "/paged")).StatusCode);
            var denied = await strangerClient.GetAsync(url + "/paged");
            Assert.False(denied.IsSuccessStatusCode);
            Assert.Equal((await strangerClient.GetAsync(url)).StatusCode, denied.StatusCode);
        }

        var pending = await AdminApi.GetDataAsync(leadClient, $"/api/v1/events/{eventId}/submissions/paged?pendingParentReview=true");
        Assert.Equal("Nội dung", Assert.Single(pending.GetProperty("items").EnumerateArray()).GetProperty("submittedText").GetString());
        var open = await AdminApi.GetDataAsync(leadClient, $"/api/v1/events/{eventId}/appeals/paged?openOnly=true");
        Assert.Equal(1, open.GetProperty("totalCount").GetInt32());
    }

    private Task<int> SeedEventAsync(int moderatorId, int parentId) => factory.WithDbAsync(async db =>
    {
        var category = new ContentCategory { Code = $"PG-{Guid.NewGuid():N}"[..18], DisplayName = "Phân trang", IsActive = true };
        var story = new Story { AuthorUserId = parentId, Scope = StoryScope.Creator, Source = StorySource.Manual, Title = "Truyện dự thi", Status = StoryStatus.Ready, AgeBand = "6-8", Language = "vi" };
        db.AddRange(category, story);
        await db.SaveChangesAsync();
        var version = new StoryVersion { StoryId = story.Id, VersionNo = 1, IsCurrent = true, Title = "Truyện dự thi", Content = "Nội dung" };
        version.AuthoringMetadata.StoryId = story.Id;
        var campaign = new Event { Title = "Sự kiện", Slug = $"paging-{Guid.NewGuid():N}", MainCategoryId = category.Id,
            CreatedByUserId = moderatorId, AssignedModeratorId = moderatorId, Status = EventStatus.Published };
        db.AddRange(version, campaign);
        await db.SaveChangesAsync();
        var rule = new EventRuleVersion { EventId = campaign.Id, VersionNo = 1 };
        db.Add(rule);
        await db.SaveChangesAsync();
        var participation = new EventParticipation { EventId = campaign.Id, UserId = parentId, AcceptedRuleVersionId = rule.Id };
        db.Add(participation);
        await db.SaveChangesAsync();
        var submission = new EventSubmission { EventId = campaign.Id, ParticipationId = participation.Id, CreatorUserId = parentId,
            StoryId = story.Id, CurrentStoryVersionId = version.Id, LockedStoryVersionId = version.Id,
            Status = EventSubmissionStatus.PendingReview, ParentSubmissionTitle = "Bài", ParentSubmissionText = "Nội dung" };
        db.Add(submission);
        await db.SaveChangesAsync();
        db.AddRange(
            new EventEvaluation { EventSubmissionId = submission.Id, EvaluatorUserId = moderatorId, TotalWeightedScore = 80 },
            new EventVote { EventId = campaign.Id, EventSubmissionId = submission.Id, StoryId = story.Id, StoryVersionId = version.Id,
                ParticipationId = participation.Id, ParentUserId = parentId, Stars = 5 },
            new EventAppeal { EventId = campaign.Id, ParticipationId = participation.Id, AppellantUserId = parentId, ReasonText = "Xem lại" });
        await db.SaveChangesAsync();
        return campaign.Id;
    });
}
