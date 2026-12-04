using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

public sealed class StoryPackageConfirmationApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Path = "/api/v1/stories/42/review/confirm-package";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Anonymous_cannot_confirm_package()
    {
        var response = await factory.CreateClient().PostAsJsonAsync(Path, new { versionId = 82, operationId = "confirm-package-01" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Moderator_cannot_confirm_as_the_author()
    {
        var user = await factory.AddUserAsync(UserRole.Moderator);
        var response = await factory.ClientFor(user).PostAsJsonAsync(Path, new { versionId = 82, operationId = "confirm-package-01" });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData(0, "confirm-package-01")]
    [InlineData(82, "")]
    public async Task Version_and_operation_id_are_required(int version, string operation)
    {
        var user = await factory.AddUserAsync(UserRole.User);
        var response = await factory.ClientFor(user).PostAsJsonAsync(Path, new { versionId = version, operationId = operation });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Review_story_returns_redacted_safety_warnings_for_parent_gray_zone_and_empty_for_safe_or_creator()
    {
        var parent = await factory.AddUserAsync(UserRole.User, "parent_gz_review");
        var child = await ApiSeed.ChildAsync(factory, parent.Id);
        var parentGrayStory = await ApiSeed.ParentStoryAsync(factory, parent.Id, child.Id, StoryStatus.ContentReview);
        var parentSafeStory = await ApiSeed.ParentStoryAsync(factory, parent.Id, child.Id, StoryStatus.ContentReview);
        var creator = await factory.AddUserAsync(UserRole.ContentCreator, "creator_gz_review");

        var creatorStoryId = await factory.WithDbAsync(async db =>
        {
            var grayVersion = await db.StoryVersions.SingleAsync(v => v.StoryId == parentGrayStory.Id && v.IsCurrent);
            grayVersion.Moderation.ModerationZone = ModerationZone.GrayZone;
            grayVersion.Moderation.GrayZoneFlags = JsonSerializer.Serialize(new
            {
                assessment = new GrayZoneAssessment(
                    ModerationZone.GrayZone,
                    "0123456789abcdef0123456789abcdef",
                    "phase3",
                    "policy-1",
                    "Vertex",
                    "gemini-internal-secret",
                    61m,
                    [
                        new ModerationFinding("paragraph", "paragraph:0", "GZ03", "Chi tiết nhạy cảm, liên hệ 0912345678 ngay.", 0, 27),
                        new ModerationFinding("section", "title", "GZ04", "Tiêu đề cần xem lại.", null, null)
                    ])
            }, WebJson);

            var safeVersion = await db.StoryVersions.SingleAsync(v => v.StoryId == parentSafeStory.Id && v.IsCurrent);
            safeVersion.Moderation.ModerationZone = ModerationZone.Safe;
            safeVersion.Moderation.GrayZoneFlags = JsonSerializer.Serialize(new
            {
                assessment = new GrayZoneAssessment(
                    ModerationZone.Safe,
                    "0123456789abcdef0123456789abcdef",
                    "phase3",
                    "policy-1",
                    "Vertex",
                    "gemini-internal-secret",
                    10m,
                    [new ModerationFinding("paragraph", "paragraph:0", "GZ03", "Ignored", 0, 5)])
            }, WebJson);

            var creatorStory = new Story
            {
                AuthorUserId = creator.Id,
                Scope = StoryScope.Creator,
                Source = StorySource.Ai,
                Status = StoryStatus.ContentReview,
                OutputMode = StoryOutputMode.ReadingMediaOnly,
                Title = "Truyện Creator",
                Language = "vi",
                ReadingLevel = 2
            };
            db.Stories.Add(creatorStory);
            await db.SaveChangesAsync();
            var creatorVersion = new StoryVersion
            {
                StoryId = creatorStory.Id,
                VersionNo = 1,
                IsCurrent = true,
                Title = "Truyện Creator",
                Content = "Nội dung Creator.",
                Lesson = "Bài học",
                SafetyScore = 95m
            };
            creatorVersion.AuthoringMetadata.StoryId = creatorStory.Id;
            creatorVersion.Moderation.ModerationZone = ModerationZone.GrayZone;
            creatorVersion.Moderation.GrayZoneFlags = grayVersion.Moderation.GrayZoneFlags;
            db.StoryVersions.Add(creatorVersion);
            return creatorStory.Id;
        });

        var parentClient = factory.ClientFor(parent);
        var grayResponse = await parentClient.GetAsync($"/api/v1/stories/{parentGrayStory.Id}/review/story");
        Assert.Equal(HttpStatusCode.OK, grayResponse.StatusCode);
        var rawGrayJson = await grayResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("gemini-internal-secret", rawGrayJson);
        Assert.DoesNotContain("\"provider\"", rawGrayJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"model\"", rawGrayJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"riskScore\"", rawGrayJson, StringComparison.OrdinalIgnoreCase);

        using var grayDoc = JsonDocument.Parse(rawGrayJson);
        var warnings = grayDoc.RootElement.GetProperty("data").GetProperty("safetyWarnings");
        Assert.Equal(2, warnings.GetArrayLength());
        Assert.Equal("GZ03", warnings[0].GetProperty("category").GetString());
        var actualReason = warnings[0].GetProperty("reason").GetString();
        Assert.NotNull(actualReason);
        Assert.DoesNotContain("0912345678", actualReason);
        Assert.Contains("[số điện thoại]", actualReason);
        Assert.StartsWith("Chi tiết nhạy cảm, liên hệ [số điện thoại]", actualReason);
        Assert.Equal("paragraph", warnings[0].GetProperty("kind").GetString());
        Assert.Equal("paragraph:0", warnings[0].GetProperty("name").GetString());
        Assert.Equal(0, warnings[0].GetProperty("startOffset").GetInt32());
        Assert.Equal(27, warnings[0].GetProperty("endOffset").GetInt32());
        Assert.Equal(JsonValueKind.Null, warnings[1].GetProperty("startOffset").ValueKind);
        Assert.Equal(JsonValueKind.Null, warnings[1].GetProperty("endOffset").ValueKind);

        var safeJson = await parentClient.GetFromJsonAsync<JsonElement>($"/api/v1/stories/{parentSafeStory.Id}/review/story");
        Assert.Equal(0, safeJson.GetProperty("data").GetProperty("safetyWarnings").GetArrayLength());

        var creatorJson = await factory.ClientFor(creator).GetFromJsonAsync<JsonElement>($"/api/v1/stories/{creatorStoryId}/review/story");
        Assert.Equal(0, creatorJson.GetProperty("data").GetProperty("safetyWarnings").GetArrayLength());
    }
}
