using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StoryPlatform.Application.Features.ContentGeneration.Interfaces;
using StoryPlatform.Application.Features.Outline.Interfaces;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

public sealed class ParentFamilyAiStoryApiTests(ParentPackagesApiFactory factory, Xunit.Abstractions.ITestOutputHelper output) : IClassFixture<ParentPackagesApiFactory>
{
    [Fact]
    public async Task Family_ai_content_precedes_learning_gives_each_child_a_package_and_revokes_one_grant()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var admin = await factory.AddUserAsync(UserRole.Administrator);
        var ids = await SeedAudienceAsync(factory, parent.Id, admin.Id);
        using var client = factory.ClientFor(parent);
        using var stranger = await factory.ClientForNewUserAsync(UserRole.User);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.PostAsJsonAsync("/api/v1/ai-story-input/family/context", new { childProfileIds = ids })).StatusCode);
        await ExerciseFamilyAsync(factory, client, parent.Id, ids, output.WriteLine);
    }

    [Fact]
    public async Task Single_child_ai_still_reaches_content_review_without_family_context()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var admin = await factory.AddUserAsync(UserRole.Administrator);
        var ids = await SeedAudienceAsync(factory, parent.Id, admin.Id);
        using var client = factory.ClientFor(parent);
        var submitted = await client.PostAsJsonAsync("/api/v1/ai-story-input/requests", new
        {
            childProfileId = ids[0], topic = "Tom helps a dog", genre = "Adventure", lesson = "Share what you have",
            vocabularyLevel = "level_1", language = "en", targetLength = 155, outputMode = "reading_media_only",
            idempotencyKey = "single-child-family-baseline"
        });
        Assert.Equal(HttpStatusCode.Accepted, submitted.StatusCode);
        var storyId = (await submitted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("storyId").GetInt32();
        using (var scope = factory.Services.CreateScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<IOutlineJobProcessor>().ProcessNextAsync());
        var storyPath = $"/api/v1/stories/{storyId}";
        var outline = await client.GetFromJsonAsync<JsonElement>(storyPath + "/outline");
        var current = outline.GetProperty("data").GetProperty("currentVersion").GetProperty("versionNo").GetInt32();
        var timer = Stopwatch.StartNew();
        var approval = await client.PostAsJsonAsync(storyPath + $"/outline/versions/{current}/approve", new { approvalKey = "single-baseline-approve" });
        Assert.Equal(HttpStatusCode.Accepted, approval.StatusCode);
        using (var scope = factory.Services.CreateScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<IContentGenerationJobProcessor>().ProcessNextAsync());
        var progress = await client.GetFromJsonAsync<JsonElement>(storyPath + "/generation/progress");
        Assert.True(progress.GetProperty("data").GetProperty("isComplete").GetBoolean());
        output.WriteLine($"Single child: approval to stable status {timer.ElapsedMilliseconds} ms.");
        var story = await factory.WithDbAsync(db => db.Stories.SingleAsync(x => x.Id == storyId));
        Assert.Equal(ids[0], story.ChildProfileId);
        Assert.Null(story.FamilyAudienceChildIdsJson);
    }

    internal static async Task<int> ExerciseFamilyAsync(ParentPackagesApiFactory factory, HttpClient client,
        int parentId, int[] ids, Action<string>? report = null, bool stopBeforeDelivery = false)
    {

        var context = await Post("/api/v1/ai-story-input/family/context", new { childProfileIds = ids.Reverse().ToArray() }, HttpStatusCode.OK);
        Assert.Equal(ids, context.GetProperty("childProfileIds").EnumerateArray().Select(value => value.GetInt32()));
        Assert.Equal(1, context.GetProperty("readingLevel").GetInt32());
        Assert.Equal(320, context.GetProperty("maximumLength").GetInt32());

        var input = new { childProfileIds = ids, topic = "Tom helps a dog", genre = "Adventure", lesson = "Share what you have",
            vocabularyLevel = "level_1", language = "en", targetLength = 155, outputMode = "reading_media_only", idempotencyKey = "family-ai-integration-test" };
        var submitted = await Post("/api/v1/ai-story-input/requests", input, HttpStatusCode.Accepted);
        var storyId = submitted.GetProperty("storyId").GetInt32();
        string storyPath = $"/api/v1/stories/{storyId}", familyPath = $"/api/v1/parent/stories/{storyId}";
        Assert.Equal(storyId, (await Post("/api/v1/ai-story-input/requests", input, HttpStatusCode.Accepted)).GetProperty("storyId").GetInt32());
        var persisted = await factory.WithDbAsync(db => db.Stories.SingleAsync(story => story.Id == storyId));
        Assert.Null(persisted.ChildProfileId);
        Assert.Equal(StorySource.Ai, persisted.Source);
        Assert.Equal(ids, JsonSerializer.Deserialize<int[]>(persisted.FamilyAudienceChildIdsJson!));

        using (var scope = factory.Services.CreateScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<IOutlineJobProcessor>().ProcessNextAsync());
        var outline = await Get(storyPath + "/outline");
        var versionNo = outline.GetProperty("currentVersion").GetProperty("versionNo").GetInt32();
        var timer = Stopwatch.StartNew();
        await Post(storyPath + $"/outline/versions/{versionNo}/approve", new { approvalKey = "family-approve-outline" }, HttpStatusCode.Accepted);
        using (var scope = factory.Services.CreateScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<IContentGenerationJobProcessor>().ProcessNextAsync());

        var progress = await Get(storyPath + "/generation/progress");
        Assert.True(progress.GetProperty("isComplete").GetBoolean(), progress.GetRawText());
        var contentDuration = timer.ElapsedMilliseconds;
        var workspace = await Get(familyPath + "/family-ai");
        report?.Invoke($"Family: approval to stable status {contentDuration} ms; workspace with group suitability {timer.ElapsedMilliseconds - contentDuration} ms.");
        Assert.Contains("Tom", workspace.GetProperty("content").GetString());
        Assert.All(workspace.GetProperty("suitability").EnumerateArray(), item => Assert.Empty(item.GetProperty("issues").EnumerateArray()));
        Assert.Equal(0, await factory.WithDbAsync(db => db.StoryGenerationJobs.CountAsync(job => job.StoryId == storyId && job.Operation == GenerationJobOperation.GenerateVocabulary)));
        var baseVersionId = workspace.GetProperty("storyVersionId").GetInt32();
        var revisionToken = workspace.GetProperty("revisionToken").GetString();
        timer.Restart();
        await Post(familyPath + "/content/finalize", new { operationId = "family-finalize", revisionToken, baseVersionId }, HttpStatusCode.OK);
        var packages = await Post(familyPath + "/packages", new { operationId = "family-packages", revisionToken, baseVersionId,
            recipients = ids.Select(childProfileId => new { childProfileId, components = new { vocabulary = true } }) }, HttpStatusCode.Accepted);
        var targets = new List<object>();
        foreach (var pkg in packages.EnumerateArray())
        {
            await ProcessPackageAsync();
            var packageId = pkg.GetProperty("packageId").GetInt32();
            var path = familyPath + $"/packages/{packageId}";
            var draft = await Get(path);
            await Post(path + "/generate", new { operationId = $"family-generate-{packageId}", packageToken = draft.GetProperty("packageToken").GetString() }, HttpStatusCode.Accepted);
        }
        foreach (var pkg in packages.EnumerateArray())
        {
            await ProcessPackageAsync();
            var packageId = pkg.GetProperty("packageId").GetInt32();
            var path = familyPath + $"/packages/{packageId}";
            var generated = await Get(path);
            Assert.Equal("Review", generated.GetProperty("status").GetString());
            report?.Invoke($"Family: finalize to package for child {pkg.GetProperty("childProfileId").GetInt32()} ready to review {timer.ElapsedMilliseconds} ms.");
            var confirmed = await Post(path + "/confirm", new { operationId = $"family-confirm-{packageId}", packageToken = generated.GetProperty("packageToken").GetString() }, HttpStatusCode.OK);
            targets.Add(new { packageId, packageToken = confirmed.GetProperty("packageToken").GetString() });
        }

        var words = await factory.WithDbAsync(db => db.StoryVocabularies.Where(word => word.StoryVersionId == baseVersionId).OrderBy(word => word.ParentStoryPackageId).ToListAsync());
        Assert.Equal(2, words.Count);
        Assert.All(words, word => Assert.NotNull(word.ParentStoryPackageId));
        Assert.NotEqual(words[0].Definition, words[1].Definition);
        if (stopBeforeDelivery) return storyId;
        var grants = await Post(familyPath + "/family-confirmations/batch", new { operationId = "family-deliver", packages = targets }, HttpStatusCode.Created);
        Assert.All(grants.EnumerateArray(), grant => Assert.Equal(baseVersionId, grant.GetProperty("storyVersionId").GetInt32()));

        for (var i = 0; i < ids.Length; i++)
        {
            if (i == 1)
            {
                using var slot = await client.PutAsJsonAsync("/api/v1/ChildProfile/reading-slots", new { childProfileIds = new[] { ids[i] } });
                Assert.Equal(HttpStatusCode.OK, slot.StatusCode);
            }
            using var child = await ParentCommunitySeed.ChildClientAsync(factory, ids[i], parentId);
            var grantId = grants[i].GetProperty("confirmationId").GetInt32();
            var otherGrant = grants[1 - i].GetProperty("confirmationId").GetInt32();
            using var wrongChild = await child.GetAsync($"/api/v1/child/manual-stories/{otherGrant}/package");
            Assert.Equal(HttpStatusCode.NotFound, wrongChild.StatusCode);
            using var open = await child.PostAsJsonAsync("/api/v1/child/reading/sessions", new { familyConfirmationId = grantId });
            Assert.Equal(HttpStatusCode.OK, open.StatusCode);
            var sessionId = (await open.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("sessionId").GetInt32();
            using var read = await child.GetAsync($"/api/v1/child/reading/sessions/{sessionId}/content");
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            var page = (await read.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
            var vocabulary = Assert.Single(page.GetProperty("vocabulary").EnumerateArray());
            Assert.Equal(words[i].Id, vocabulary.GetProperty("id").GetInt32());
            var word = await child.GetFromJsonAsync<JsonElement>($"/api/v1/child/reading/sessions/{sessionId}/vocabulary/{words[i].Id}");
            Assert.Equal(words[i].Definition, word.GetProperty("data").GetProperty("definition").GetString());
            using var otherWord = await child.GetAsync($"/api/v1/child/reading/sessions/{sessionId}/vocabulary/{words[1 - i].Id}");
            Assert.False(otherWord.IsSuccessStatusCode);
        }

        await Post(familyPath + "/package-grants/revoke", new { operationId = "family-revoke-one", revisionToken, baseVersionId,
            confirmationId = grants[0].GetProperty("confirmationId").GetInt32() }, HttpStatusCode.OK);
        Assert.Single((await Get(familyPath + "/family-ai")).GetProperty("grants").EnumerateArray());
        return storyId;

        async Task<JsonElement> Get(string path)
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        }
        async Task<JsonElement> Post(string path, object body, HttpStatusCode expected)
        {
            using var response = await client.PostAsJsonAsync(path, body);
            var evidence = await response.Content.ReadAsStringAsync();
            Assert.True(expected == response.StatusCode, $"{path}: expected {expected}, received {response.StatusCode}. {evidence}\n{string.Join('\n', factory.Errors)}");
            return JsonDocument.Parse(evidence).RootElement.GetProperty("data").Clone();
        }
        async Task ProcessPackageAsync()
        {
            using var scope = factory.Services.CreateScope();
            Assert.True(await scope.ServiceProvider.GetRequiredService<ParentStoryPackageProcessor>().ProcessNextAsync(default));
        }
    }

    internal static Task<int[]> SeedAudienceAsync(ParentPackagesApiFactory factory, int parent, int admin) => factory.WithDbAsync(async db =>
    {
        var children = new[]
        {
            new ChildProfile { OwnerUserId = parent, Nickname = "Bé An", Age = 6, AgeBand = AgeBand.Age_6_8, Status = ChildProfileStatus.Active, Language = "en" },
            new ChildProfile { OwnerUserId = parent, Nickname = "Bé Bình", Age = 9, AgeBand = AgeBand.Age_9_10, Status = ChildProfileStatus.Active, Language = "en" }
        };
        db.ChildProfiles.AddRange(children);
        await db.SaveChangesAsync();
        for (var i = 0; i < children.Length; i++)
        {
            var child = children[i];
            db.SafetyPolicies.Add(new() { ChildProfileId = child.Id, MaxStoryLength = i == 0 ? 320 : 600, ReadabilityScoreThreshold = 0,
                SafetyScoreThreshold = 75, ConsentRecorded = true, ConsentRecordedAt = DateTime.UtcNow, ConsentPolicyVersion = 1, ConsentedByUserId = parent,
                AllowInteractiveStories = true, ParentalGateEnabled = true });
            db.LearningProfiles.Add(new() { ChildProfileId = child.Id, ReadingLevel = i == 0 ? 1 : 3 });
            db.PromptCatalogVersions.Add(new() { GradeBand = i == 0 ? "6-8" : "9-10", VersionNo = $"family-test-{parent}-{i}",
                Status = CatalogStatus.Published, CreatedByAdminId = admin, EffectiveDate = DateTime.UtcNow });
        }
        return children.Select(child => child.Id).ToArray();
    });
}
