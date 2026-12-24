using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StoryPlatform.Application.Abstractions.Security;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

/// <summary>Dữ liệu và lệnh gọi dùng chung cho các test phụ huynh chia sẻ truyện.</summary>
internal static class ParentCommunitySeed
{
    public const string Url = "/api/v1/parent/community-stories";
    public const string Content = "Ếch con ngồi bên hồ. Ếch con ngắm trăng tròn.";

    /// <summary>Truyện phụ huynh tự viết, không gắn bé, vẫn ở Draft.</summary>
    public static Task<Story> EditorStoryAsync(ApiFactory factory, int parentId, Action<Story>? edit = null,
        string content = Content, string title = "Chú ếch ngắm trăng") => factory.WithDbAsync(async db =>
    {
        var story = new Story
        {
            AuthorUserId = parentId, Scope = StoryScope.Parent, Source = StorySource.Manual, Status = StoryStatus.Draft,
            CreateOperationId = Guid.NewGuid().ToString("N"), Title = title, Description = "Mô tả riêng của nhà mình",
            Language = "vi", AgeBand = "6-8", TargetAge = 7, ReadingLevel = 2, Genre = "Đồng thoại",
            MoralLesson = "Kiên nhẫn", WritingPurpose = "bedtime", CoverImageUrl = "https://example.test/cover.png",
            OutputMode = StoryOutputMode.Learning, ExperienceMode = "combined", AuthoringLastVersionNo = 1
        };
        edit?.Invoke(story);
        db.Stories.Add(story);
        await db.SaveChangesAsync();
        var version = new StoryVersion { StoryId = story.Id, VersionNo = 1, IsCurrent = true, Title = title, Content = content, Lesson = "Riêng" };
        version.AuthoringMetadata.StoryId = story.Id;
        db.StoryVersions.Add(version);
        await db.SaveChangesAsync();
        return story;
    });

    public static object Body(int sourceId, string? operationId = null, string description = "Truyện về chú ếch") => new
    {
        sourceStoryId = sourceId, operationId = operationId ?? Guid.NewGuid().ToString("N"), description,
        sourceDeclaration = "Tôi tự viết", rightsDeclaration = "Tôi giữ bản quyền"
    };

    public static async Task<int> ShareAsync(HttpClient client, int sourceId)
    {
        using var response = await client.PostAsJsonAsync(Url, Body(sourceId));
        return (await DataAsync(response, HttpStatusCode.Created)).GetProperty("storyId").GetInt32();
    }

    public static async Task<JsonElement> DataAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("data").Clone();
    }

    public static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string? code = null)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {text}");
        if (code is not null) Assert.Contains(code, text);
    }

    public static Task<int> CategoryAsync(ApiFactory factory) => factory.WithDbAsync(async db =>
    {
        var code = "cat-" + Guid.NewGuid().ToString("N")[..10];
        var category = new ContentCategory { Code = code, DisplayName = code, IsActive = true };
        db.Add(category);
        await db.SaveChangesAsync();
        return category.Id;
    });

    /// <summary>Đặt phiên bản hiện hành vào trạng thái đã xong tranh và giọng, có bìa.</summary>
    public static Task<int> MakeReadyAsync(ApiFactory factory, int storyId) => factory.WithDbAsync(async db =>
    {
        var story = await db.Stories.SingleAsync(x => x.Id == storyId);
        story.Status = StoryStatus.Ready;
        story.CoverImageUrl = "https://cdn.example.test/cover.png";
        var version = await db.StoryVersions.SingleAsync(x => x.StoryId == storyId && x.IsCurrent);
        var scene = new StoryScene { StoryVersionId = version.Id, SceneIndex = 1, TextRangeEnd = 10, SceneText = "Cảnh một" };
        db.Add(scene);
        await db.SaveChangesAsync();
        var beat = new IllustrationBeat { StorySceneId = scene.Id, BeatOrder = 1, EndOffset = 8, VisualFocus = "Hồ sen" };
        var segment = new StorySegment { StorySceneId = scene.Id, SegmentOrder = 1, EndOffset = 8, TextContent = "Cảnh một" };
        db.AddRange(beat, segment);
        await db.SaveChangesAsync();
        db.AddRange(
            new MediaAsset
            {
                StoryVersionId = version.Id, StorySceneId = scene.Id, IllustrationBeatId = beat.Id, Type = MediaType.Illustration,
                Status = MediaStatus.Ready, ValidationStatus = ValidationStatus.Passed, IsCurrent = true, Url = $"https://cdn.example.test/{version.Id}.png"
            },
            new MediaAsset
            {
                StoryVersionId = version.Id, StorySceneId = scene.Id, StorySegmentId = segment.Id, Type = MediaType.TtsAudio,
                Status = MediaStatus.Ready, IsCurrent = true, Url = $"https://cdn.example.test/{version.Id}.mp3"
            });
        return version.Id;
    });

    public static Task<HttpResponseMessage> SubmitAsync(HttpClient client, int storyId, int versionId, int categoryId,
        bool consent = true, bool acknowledge = false) =>
        client.PostAsJsonAsync($"{Url}/{storyId}/submit", new
        {
            storyVersionId = versionId, contentCategoryIds = new[] { categoryId }, consentToPublish = consent, acknowledgePersonalInfo = acknowledge
        });

    public static async Task<int> SubmitOkAsync(HttpClient client, int storyId, int versionId, int categoryId)
    {
        using var response = await SubmitAsync(client, storyId, versionId, categoryId);
        return (await DataAsync(response)).GetProperty("itemId").GetInt32();
    }

    /// <summary>Moderator nhận mục và xem đủ phần bắt buộc qua API thật.</summary>
    public static async Task ClaimAndViewAsync(ApiFactory factory, HttpClient moderator, int itemId)
    {
        await DataAsync(await moderator.PostAsync($"/api/v1/ModerationQueue/{itemId}/claim", null));
        var (sceneId, segmentId) = await factory.WithDbAsync(async db =>
        {
            var versionId = (await db.ModerationItems.AsNoTracking().SingleAsync(x => x.Id == itemId)).StoryVersionId;
            var scene = await db.StoryScenes.AsNoTracking().SingleAsync(x => x.StoryVersionId == versionId);
            return (scene.Id, (await db.StorySegments.AsNoTracking().SingleAsync(x => x.StorySceneId == scene.Id)).Id);
        });
        foreach (var (type, id) in new[] { ("scene", sceneId), ("audio", segmentId) })
            await DataAsync(await moderator.PostAsJsonAsync($"/api/v1/PublicStoryReview/{itemId}/views", new { partType = type, partId = id }));
    }

    public static async Task ApproveAsync(ApiFactory factory, HttpClient moderator, int itemId)
    {
        await ClaimAndViewAsync(factory, moderator, itemId);
        await DataAsync(await moderator.PutAsJsonAsync($"/api/v1/PublicStoryReview/{itemId}/checklist",
            new { safety = true, ageFit = true, education = true, language = true, copyright = true, image = true, audio = true, interaction = true }));
        await DataAsync(await moderator.PostAsJsonAsync($"/api/v1/PublicStoryReview/{itemId}/approve", new { }));
    }

    public static async Task<HttpClient> ChildClientAsync(ApiFactory factory, int childProfileId, int ownerUserId)
    {
        var key = Guid.NewGuid().ToString("N");
        await factory.WithDbAsync(async db =>
        {
            var credential = new ChildAccessCredential { ChildProfileId = childProfileId, AvatarId = "avatar-default", CreatedByUserId = ownerUserId };
            db.ChildAccessCredentials.Add(credential);
            await db.SaveChangesAsync();
            db.ChildSessions.Add(new ChildSession
            {
                ChildProfileId = childProfileId, SessionKey = key, LastActivityAt = DateTime.UtcNow,
                EntryMethod = ChildEntryMethod.EasyLogin, ChildAccessCredentialId = credential.Id
            });
        });
        using var scope = factory.Services.CreateScope();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            scope.ServiceProvider.GetRequiredService<IJwtTokenGenerator>().GenerateChildAccessToken(childProfileId, key));
        return client;
    }
}
