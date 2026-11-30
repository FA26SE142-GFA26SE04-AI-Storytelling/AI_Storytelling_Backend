using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Features.AIStoryInput.Models;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Outline.DTOs;
using StoryPlatform.Application.Features.Outline.Interfaces;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Contracts.AI.Responses;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;
using static StoryPlatform.IntegrationTests.Api.AuthApiTests;

namespace StoryPlatform.IntegrationTests.Api;

public sealed class OutlineRegenerationApiTests : IDisposable
{
    private readonly OutlineRegenerationFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Regenerate_outline_persists_new_current_version_over_real_ef_unit_of_work()
    {
        var parent = await _factory.AddUserAsync(UserRole.User);
        var child = await ApiSeed.ChildAsync(_factory, parent.Id);
        var storyId = await SeedPendingInitialOutlineAsync(parent.Id, child.Id);

        using (var scope1 = _factory.Services.CreateScope())
        {
            var processor = scope1.ServiceProvider.GetRequiredService<IOutlineJobProcessor>();
            Assert.True(await processor.ProcessNextAsync());
        }

        var client = _factory.ClientFor(parent);
        var regenResponse = await client.PostAsJsonAsync(
            $"/api/v1/stories/{storyId}/outline/versions/1/regenerate",
            new { operationKey = "regen-api-key-001" });

        Assert.Equal(HttpStatusCode.Accepted, regenResponse.StatusCode);
        var queuedData = (await ReadJsonAsync(regenResponse)).GetProperty("data");
        Assert.Equal("regenerate_outline", queuedData.GetProperty("activeOperation").GetString());
        Assert.Equal("pending", queuedData.GetProperty("activeJobStatus").GetString());
        Assert.Equal(2, queuedData.GetProperty("regeneration").GetProperty("remaining").GetInt32());

        using (var scope2 = _factory.Services.CreateScope())
        {
            var processor = scope2.ServiceProvider.GetRequiredService<IOutlineJobProcessor>();
            Assert.True(await processor.ProcessNextAsync());
        }

        var outlineResponse = await client.GetAsync($"/api/v1/stories/{storyId}/outline");
        Assert.Equal(HttpStatusCode.OK, outlineResponse.StatusCode);
        var outlineData = (await ReadJsonAsync(outlineResponse)).GetProperty("data");
        Assert.True(outlineData.GetProperty("activeOperation").ValueKind == JsonValueKind.Null);
        Assert.True(outlineData.GetProperty("lastErrorCode").ValueKind == JsonValueKind.Null);
        Assert.Equal(2, outlineData.GetProperty("currentVersion").GetProperty("versionNo").GetInt32());
        Assert.Equal("Thỏ trắng dũng cảm", outlineData.GetProperty("currentVersion").GetProperty("title").GetString());
        Assert.Equal(1, outlineData.GetProperty("regeneration").GetProperty("used").GetInt32());
        Assert.Equal(3, outlineData.GetProperty("regeneration").GetProperty("limit").GetInt32());
        Assert.Equal(2, outlineData.GetProperty("regeneration").GetProperty("remaining").GetInt32());

        var (versions, jobs) = await _factory.WithDbAsync(async db => (
            await db.StoryVersions.Where(v => v.StoryId == storyId).OrderBy(v => v.VersionNo).ToListAsync(),
            await db.StoryGenerationJobs.Where(j => j.StoryId == storyId).OrderBy(j => j.Id).ToListAsync()
        ));

        Assert.Equal(2, versions.Count);
        Assert.False(versions[0].IsCurrent);
        Assert.True(versions[1].IsCurrent);
        Assert.Equal(VersionEditType.AiRegenerated, versions[1].EditType);
        var regenJob = Assert.Single(jobs, j => j.Operation == GenerationJobOperation.RegenerateOutline);
        Assert.Equal(GenerationJobStatus.Completed, regenJob.Status);
        Assert.Equal(versions[1].Id, regenJob.StoryVersionId);
    }

    private Task<int> SeedPendingInitialOutlineAsync(int userId, int childId) =>
        _factory.WithDbAsync(async db =>
        {
            var story = new Story
            {
                AuthorUserId = userId,
                ChildProfileId = childId,
                Scope = StoryScope.Parent,
                Source = StorySource.Ai,
                Status = StoryStatus.Draft,
                OutputMode = StoryOutputMode.ReadingMediaOnly,
                Language = "vi",
                ReadingLevel = 2,
                AiActivityMode = AiActivityMode.FullCreation,
                AiActivityStartedAt = DateTime.UtcNow
            };
            db.Stories.Add(story);
            await db.SaveChangesAsync();

            var input = new AcceptedAIStoryInputSnapshot(
                "Tình bạn", null, "ai_suggested", [], "ai_suggested", null,
                "Biết chia sẻ", "level_2", "vi", 500);
            var context = new AIStoryInputContextSnapshot(
                childId, "6-8", 2, "level_2", "vi", 700, "always_manual", [], [], [], [],
                ConsentRecordedAt: DateTime.UtcNow);
            var jsonOpts = new JsonSerializerOptions(JsonSerializerDefaults.Web);

            var req = new StoryGenerationRequest
            {
                StoryId = story.Id,
                SubmittedByUserId = userId,
                IdempotencyKey = $"input-{story.Id}",
                InputFingerprint = new string('a', 64),
                ContextFingerprint = new string('b', 64),
                ContextSnapshotJson = JsonSerializer.Serialize(context, jsonOpts),
                AcceptedInputJson = JsonSerializer.Serialize(input, jsonOpts),
                Status = GenerationInputStatus.InputAccepted
            };
            db.StoryGenerationRequests.Add(req);
            await db.SaveChangesAsync();

            db.StoryGenerationJobs.Add(new StoryGenerationJob
            {
                StoryId = story.Id,
                GenerationRequestId = req.Id,
                RequestedByUserId = userId,
                Operation = GenerationJobOperation.GenerateOutline,
                Stage = JobStage.OutlinePending,
                Status = GenerationJobStatus.Pending,
                MaxAttempts = 3,
                StartedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
            return story.Id;
        });

    private sealed class OutlineRegenerationFactory : ApiFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll(d => d.ServiceType == typeof(IAIStoryGenerationClient));
                services.AddSingleton<IAIStoryGenerationClient, FakeOutlineAiClient>();
                services.RemoveAll(d => d.ServiceType == typeof(IGrayZoneEvaluator));
                services.AddSingleton<IGrayZoneEvaluator, UnconfiguredGrayZoneEvaluator>();
            });
        }
    }

    private sealed class UnconfiguredGrayZoneEvaluator : IGrayZoneEvaluator
    {
        public bool IsConfigured => false;
        public Task<GrayZoneAssessment> EvaluateAsync(GrayZoneScan scan, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class FakeOutlineAiClient : IAIStoryGenerationClient
    {
        public Task<GenerateOutlineResponse> GenerateOutlineAsync(GenerateOutlineRequest request, CancellationToken cancellationToken = default)
        {
            var isRegen = request.PreviousOutline is not null;
            return Task.FromResult(new GenerateOutlineResponse
            {
                RequestId = request.RequestId,
                GenerationId = isRegen ? "gen-2" : "gen-1",
                Title = isRegen ? "Thỏ trắng dũng cảm" : "Cáo nhỏ tốt bụng",
                Outline = isRegen
                    ? new StoryOutlineDto("Mở đầu mới", "Diễn biến mới", "Kết thúc mới")
                    : new StoryOutlineDto("Mở đầu cũ", "Diễn biến cũ", "Kết thúc cũ"),
                Metadata = new GenerationMetadataDto { ModelProvider = "test", Model = "test", AttemptCount = 1 }
            });
        }

        public Task<GenerateStoryResponse> GenerateStoryAsync(GenerateStoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<RefineStoryResponse> RefineStoryAsync(RefineStoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<EvaluateStoryResponse> EvaluateStoryAsync(EvaluateStoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
