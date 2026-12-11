using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

/// <summary>Đánh giá truyện Creator qua HTTP thật: phụ huynh đăng ngay → Moderator xem và xóa → thư viện.</summary>
public sealed class StoryRatingApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task ParentRatesPublishedAtOnce_ModeratorRemoves_LibraryCountsRemaining()
    {
        var creator = await factory.AddUserAsync(UserRole.ContentCreator);
        var parent = await factory.AddUserAsync(UserRole.User);
        var otherParent = await factory.AddUserAsync(UserRole.User);
        var moderator = await factory.AddUserAsync(UserRole.Moderator);
        var storyId = await SeedReadStoryAsync(creator, parent, otherParent);
        var parentClient = factory.ClientFor(parent);
        var otherClient = factory.ClientFor(otherParent);
        var url = $"/api/v1/StoryRating/story/{storyId}";

        // 5 sao, nhận xét sạch: hiện ngay, số điện thoại bị che.
        var mine = await PutDataAsync(parentClient, $"{url}/me", new { rating = 5, comment = "Bé rất thích, gọi 0912345678 nhé" });
        Assert.Equal("Published", mine.GetProperty("status").GetString());
        Assert.DoesNotContain("0912345678", mine.GetProperty("comment").GetString());

        // 1 sao kèm chữ: cũng hiện ngay, được tính điểm.
        var other = await PutDataAsync(otherClient, $"{url}/me", new { rating = 1, comment = "Kết truyện hơi vội" });
        Assert.Equal("Published", other.GetProperty("status").GetString());

        // Nhận xét có link: bị từ chối, không lưu.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await otherClient.PutAsJsonAsync($"{url}/me", new { rating = 3, comment = "Xem www.abc.vn" })).StatusCode);

        var list = await AdminApi.GetDataAsync(parentClient, url);
        Assert.Equal(2, list.GetProperty("summary").GetProperty("ratingCount").GetInt32());
        Assert.Equal(3.0, list.GetProperty("summary").GetProperty("averageRating").GetDouble());
        var raw = list.GetRawText();
        Assert.DoesNotContain(parent.Email, raw);
        Assert.DoesNotContain(parent.Username, raw);

        // API báo cáo đã bỏ.
        var otherRatingId = other.GetProperty("ratingId").GetInt32();
        Assert.Equal(HttpStatusCode.NotFound,
            (await parentClient.PostAsJsonAsync($"/api/v1/StoryRating/{otherRatingId}/reports", new { reason = "Spam" })).StatusCode);

        // Moderator xem đánh giá đang hiện của truyện rồi xóa đánh giá 1 sao.
        var moderatorClient = factory.ClientFor(moderator);
        var page = await AdminApi.GetDataAsync(moderatorClient, $"/api/v1/moderation/story-ratings?storyId={storyId}");
        Assert.Equal(2, page.GetProperty("totalCount").GetInt32());
        Assert.DoesNotContain(otherParent.Username, page.GetRawText());

        var remove = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/moderation/story-ratings/{otherRatingId}")
        {
            Content = JsonContent.Create(new { reason = "Nhận xét không phù hợp" })
        };
        Assert.Equal(HttpStatusCode.OK, (await moderatorClient.SendAsync(remove)).StatusCode);

        // Kết quả: chỉ còn đánh giá 5 sao; người bị xóa có thể viết đánh giá mới.
        var after = await AdminApi.GetDataAsync(otherClient, url);
        Assert.Equal(1, after.GetProperty("summary").GetProperty("ratingCount").GetInt32());
        Assert.Equal(5.0, after.GetProperty("summary").GetProperty("averageRating").GetDouble());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("myRating").ValueKind);

        var library = await AdminApi.GetDataAsync(parentClient, $"/api/v1/Story/community?authorUserId={creator.Id}");
        var row = Assert.Single(library.GetProperty("items").EnumerateArray().ToArray());
        Assert.Equal((5.0, 1), (row.GetProperty("averageRating").GetDouble(), row.GetProperty("ratingCount").GetInt32()));

        var creatorView = await AdminApi.GetDataAsync(factory.ClientFor(creator), $"/api/v1/creator/stories/{storyId}/ratings");
        Assert.Equal(1, creatorView.GetProperty("ratings").GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task OnlyParentsWhoseChildReadTheStory_CanRate()
    {
        var creator = await factory.AddUserAsync(UserRole.ContentCreator);
        var reader = await factory.AddUserAsync(UserRole.User);
        var stranger = await factory.AddUserAsync(UserRole.User);
        var storyId = await SeedReadStoryAsync(creator, reader);
        var url = $"/api/v1/StoryRating/story/{storyId}";
        var body = new { rating = 4 };

        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientFor(stranger).PutAsJsonAsync($"{url}/me", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientFor(creator).PutAsJsonAsync($"{url}/me", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync(url)).StatusCode);
        Assert.False((await AdminApi.GetDataAsync(factory.ClientFor(stranger), url)).GetProperty("canRate").GetBoolean());
        Assert.Equal("Published", (await PutDataAsync(factory.ClientFor(reader), $"{url}/me", body)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task RatingModeration_IsModeratorOnly()
    {
        foreach (var role in new[] { UserRole.User, UserRole.ContentCreator, UserRole.Administrator })
        {
            var client = await factory.ClientForNewUserAsync(role);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/StoryRatingModeration/1")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/moderation/story-ratings")).StatusCode);
            var remove = new HttpRequestMessage(HttpMethod.Delete, "/api/v1/moderation/story-ratings/1")
            {
                Content = JsonContent.Create(new { reason = "x" })
            };
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(remove)).StatusCode);
        }
    }

    private static async Task<JsonElement> PutDataAsync(HttpClient client, string url, object body)
    {
        var response = await client.PutAsJsonAsync(url, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
    }

    /// <summary>Một truyện Creator công khai; mỗi <paramref name="readers"/> có một bé đã đọc truyện.</summary>
    private Task<int> SeedReadStoryAsync(UserAccount author, params UserAccount[] readers) =>
        factory.WithDbAsync(async db =>
        {
            var now = DateTime.UtcNow;
            var story = new Story
            {
                AuthorUserId = author.Id, Title = "Cá heo tốt bụng", Scope = StoryScope.Creator, Source = StorySource.Manual,
                Status = StoryStatus.Ready, IsPublished = true, PublishedAt = now.AddDays(-3), Language = "vi", AgeBand = "6-8"
            };
            db.Add(story);
            await db.SaveChangesAsync();

            foreach (var reader in readers)
            {
                var child = new ChildProfile
                {
                    OwnerUserId = reader.Id, Nickname = "Mây", AgeBand = AgeBand.Age_6_8, Language = "vi",
                    Status = ChildProfileStatus.Active
                };
                // Mỗi phiên đọc phải có đúng một nguồn vào; ở đây là phụ huynh bàn giao thiết bị.
                var handover = new RefreshToken
                {
                    UserAccountId = reader.Id, TokenHash = $"rating-handover-{Guid.NewGuid():N}",
                    SessionScope = SessionScope.Supervisor, IssuedAt = now.AddHours(-1), ExpiresAt = now.AddDays(7)
                };
                db.AddRange(child, handover);
                await db.SaveChangesAsync();
                db.Add(new ReadingSession
                {
                    StoryId = story.Id, ChildProfileId = child.Id, Status = SessionStatus.Completed,
                    StartedAt = now.AddMinutes(-30), SupervisorSessionId = handover.Id
                });
                await db.SaveChangesAsync();
            }

            return story.Id;
        });
}
