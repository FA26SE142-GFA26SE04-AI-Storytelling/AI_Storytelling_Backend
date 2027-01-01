using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.AIStoryInput.Models;
using StoryPlatform.Application.Features.ContentGeneration.Interfaces;
using StoryPlatform.Application.Features.ContentGeneration;
using StoryPlatform.Application.Features.ContentGeneration.DTOs;
using StoryPlatform.Application.Features.ContentGeneration.Quality;
using StoryPlatform.Application.Features.ContentGeneration.Services;
using StoryPlatform.Application.Features.ExistingStories.Interfaces;
using StoryPlatform.Application.Features.GenerationFailures;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Contracts.AI.Responses;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.ListeningInteractions;
using Xunit;
using StoryPlatform.Application.Common.Exceptions;

namespace StoryPlatform.UnitTests;

public sealed class ContentGenerationServiceTests
{
    [Theory]
    [InlineData(StoryOutputMode.Learning, 4, 4, 6)]
    [InlineData(StoryOutputMode.ReadingMediaOnly, 4, 4, 4)]
    [InlineData(StoryOutputMode.Learning, 3, 1, 3)]
    public async Task ParagraphSplittingAppliesOnlyToLearningWithoutAnotherAiCall(
        StoryOutputMode mode, int paragraphs, int sentences, int expected)
    {
        var store = Seed();
        store.Items<Story>().Single().OutputMode = mode;
        var text = string.Join("\n\n", Enumerable.Repeat(
            string.Join(' ', Enumerable.Repeat("Lan chia sẻ sách.", sentences)), paragraphs));
        var ai = new FakeAIClient(storyText: text);
        await Service(store, ai).ProcessNextAsync();
        var saved = store.Items<StoryVersion>().Single(x => x.Id != 1).Content!;
        Assert.Equal(expected, new StoryPlatform.Application.Features.MediaGeneration.Services.StoryBlockParser().Parse(saved).Count);
        Assert.Equal(string.Concat(text.Where(c => !char.IsWhiteSpace(c))), string.Concat(saved.Where(c => !char.IsWhiteSpace(c))));
        Assert.Single(ai.Calls, x => x == "content");
        Assert.DoesNotContain("refine", ai.Calls);
        Assert.Equal(mode == StoryOutputMode.Learning ? 6 : 0, ai.LastContentRequest!.Constraints.MinimumParagraphs);
        Assert.Equal(mode == StoryOutputMode.Learning ? 8 : 0, ai.LastContentRequest.Constraints.MaximumParagraphs);
        // Chỉ truyện học tập mới bắt buộc lời thoại (tương tác lúc nghe cần câu nói của nhân vật).
        Assert.Equal(mode == StoryOutputMode.Learning, ai.LastContentRequest.Constraints.RequiresDialogue);
    }

    [Fact]
    public async Task RefinementAlsoSplitsBeforeQualityEvaluationAndSaving()
    {
        var store = Seed();
        var ai = new ParagraphRefinementAI();
        var quality = new FailOnceQualityEvaluator();
        var service = new ContentGenerationService(store, ai, quality, new FakeFailureFinalizer(store),
            new RecordingHandoffService(store), new ContentGenerationOptions { MaxContentRefinementAttempts = 1 });
        await service.ProcessNextAsync();
        Assert.Equal(new[] { 6, 6 }, quality.ParagraphCounts);
        Assert.Equal(6, ai.LastRefinement!.Constraints.MinimumParagraphs);
        Assert.True(ai.LastRefinement.Constraints.RequiresDialogue);
        // Sửa lại vẫn mang theo các ô đã duyệt để giữ đúng nhân vật/bối cảnh.
        Assert.NotNull(ai.LastRefinement.StoryParameters);
        Assert.False(string.IsNullOrWhiteSpace(ai.LastRefinement.StoryParameters!.Topic));
        Assert.Single(ai.Calls, x => x == "refine");
        Assert.Equal(6, new StoryPlatform.Application.Features.MediaGeneration.Services.StoryBlockParser()
            .Parse(store.Items<StoryVersion>().Single(x => x.IsCurrent).Content!).Count);
    }

    private sealed class ParagraphRefinementAI() : FakeAIClient(storyText: Text)
    {
        private static readonly string Text = string.Join("\n\n", Enumerable.Repeat(
            "Lan đi chơi. Minh đi cùng. Hai bạn thấy hoa. Họ cùng tưới cây.", 4));

        public override async Task<RefineStoryContentResponse> RefineStoryContentAsync(
            RefineStoryContentRequest request, CancellationToken cancellationToken = default)
        {
            var response = await base.RefineStoryContentAsync(request, cancellationToken);
            return response with { Story = request.Story with { StorySections = [new(1, "", Text)] } };
        }
    }

    private static FakeUnitOfWork RepairSource()
    {
        var store = Seed();
        var story = store.Items<Story>().Single();
        story.Status = StoryStatus.ContentReview; story.ReadingLevel = 3; story.Language = "vi";
        var version = store.Items<StoryVersion>().Single();
        version.Content = string.Join(' ', Enumerable.Repeat("Lan và Minh cùng chia sẻ sách rồi đi chơi ở sân.", 12));
        var job = store.Items<StoryGenerationJob>().Single();
        job.Status = GenerationJobStatus.Completed; job.Stage = JobStage.ContentStable; job.StoryVersionId = version.Id;
        var request = store.Items<StoryGenerationRequest>().Single();
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var context = JsonSerializer.Deserialize<AIStoryInputContextSnapshot>(request.ContextSnapshotJson, json)!;
        request.ContextSnapshotJson = JsonSerializer.Serialize(context with { ReadingLevel = 3, ReadabilityScoreThreshold = 70m }, json);
        var input = JsonSerializer.Deserialize<AcceptedAIStoryInputSnapshot>(request.AcceptedInputJson!, json)!;
        request.AcceptedInputJson = JsonSerializer.Serialize(input with { TargetLength = 100 }, json);
        store.Seed(new SafetyPolicy { Id = 1, ChildProfileId = 1, ConsentRecorded = true, ConsentRecordedAt = DateTime.UtcNow,
            ConsentPolicyVersion = 1, ReadabilityScoreThreshold = 70m });
        return store;
    }

    [Fact]
    public async Task Retry_repairs_legacy_content_without_overwriting_source_or_copying_artifacts()
    {
        var store = RepairSource(); var ai = new RepairAI();
        var source = store.Items<StoryVersion>().Single(); var original = source.Content;
        store.Seed(new StoryVocabulary { Id = 1, StoryVersionId = source.Id, Term = "sách", Definition = "Đồ để đọc" });
        var service = new ContentGenerationService(store, ai, new RuleBasedContentQualityEvaluator(), new FakeFailureFinalizer(store),
            new RecordingHandoffService(store), new ContentGenerationOptions());
        var input = new RetryContentGenerationRequestDto { RetryKey = new string('r', 100) };
        await service.RetryAsync(1, 1, input);
        await service.RetryAsync(1, 1, input);
        Assert.Equal(2, store.Items<StoryGenerationJob>().Count);
        Assert.True(source.IsCurrent); Assert.Equal(original, source.Content);
        Assert.True(await service.ProcessNextAsync());
        var current = store.Items<StoryVersion>().Single(x => x.IsCurrent);
        Assert.NotEqual(source.Id, current.Id); Assert.Equal(source.Id, current.BaseVersionId);
        Assert.Equal(original, source.Content); Assert.False(source.IsCurrent);
        Assert.DoesNotContain(store.Items<StoryVocabulary>(), x => x.StoryVersionId == current.Id);
        Assert.Equal(new[] { "refine", "safety" }, ai.Calls);
        Assert.Equal(70m, ai.LastRepair!.Constraints.Readability!.MinimumEaseScore);
        var repaired = store.Items<StoryGenerationJob>().Single(x => x.OperationKey!.StartsWith("repair:"));
        Assert.Equal(GenerationJobStatus.Completed, repaired.Status);
        Assert.Contains(ReadabilityEvaluationEvidence.Hash(current.Content!), repaired.GenerationMetadataJson);
    }

    [Fact]
    public async Task Repair_rejects_changed_policy_and_active_jobs()
    {
        var store = RepairSource(); var service = Service(store, new FakeAIClient());
        store.Items<SafetyPolicy>().Single().ReadabilityScoreThreshold = 80m;
        var error = await Assert.ThrowsAsync<ConflictException>(() => service.RetryAsync(1, 1, new() { RetryKey = "repair-policy-01" }));
        Assert.Equal("READABILITY_POLICY_CHANGED", error.Message);
        store.Items<SafetyPolicy>().Single().ReadabilityScoreThreshold = 70m;
        store.Items<StoryGenerationJob>().Single().Status = GenerationJobStatus.Processing;
        await Assert.ThrowsAsync<ConflictException>(() => service.RetryAsync(1, 1, new() { RetryKey = "repair-active-01" }));
        Assert.Single(store.Items<StoryVersion>());
    }

    [Fact]
    public async Task Repair_timeout_preserves_source_and_exposes_retryable_failure()
    {
        var store = RepairSource(); var source = store.Items<StoryVersion>().Single();
        var service = Service(store, new RepairAI(fail: true));
        await service.RetryAsync(1, 1, new() { RetryKey = "repair-timeout-01" });
        await ProcessUntilTimeoutExhaustedAsync(store, service);
        var progress = await service.GetProgressAsync(1, 1);
        Assert.Equal("CONTENT_GENERATION_TIMEOUT", progress.LastErrorCode);
        Assert.Equal("failed_content", progress.CurrentStep);
        Assert.True(source.IsCurrent); Assert.Single(store.Items<StoryVersion>());
        await service.RetryAsync(1, 1, new() { RetryKey = "repair-timeout-02" });
        Assert.Equal(3, store.Items<StoryGenerationJob>().Count);
    }

    private sealed class RepairAI(bool fail = false) : FakeAIClient
    {
        public override Task<RefineStoryContentResponse> RefineStoryContentAsync(RefineStoryContentRequest request, CancellationToken ct = default)
        {
            LastRepair = request; Calls.Add("refine");
            if (fail) throw new TimeoutException();
            return Task.FromResult(new RefineStoryContentResponse { RequestId = request.RequestId,
                Story = request.Story with { StorySections = [new StorySectionDto(1, "", string.Join(' ', Enumerable.Repeat("Lan và Minh cùng chia sẻ sách.", 15)))] } });
        }
        public RefineStoryContentRequest? LastRepair { get; private set; }
    }

    [Fact]
    public async Task Repair_rejects_source_changes_while_job_is_waiting()
    {
        var store = RepairSource(); var ai = new RepairAI(); var service = Service(store, ai);
        await service.RetryAsync(1, 1, new() { RetryKey = "repair-stale-source-01" });
        store.Items<StoryVersion>().Single().Content += " Một chi tiết khác.";
        Assert.True(await service.ProcessNextAsync());
        Assert.Empty(ai.Calls);
        Assert.Equal("STALE_REPAIR_SOURCE", (await service.GetProgressAsync(1, 1)).LastErrorCode);
        Assert.Single(store.Items<StoryVersion>());
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Expired_last_listening_claim_is_recovered_or_closed_instead_of_stuck_processing(bool providerBudgetSpent)
    {
        var store = SeedListening();
        using var stop = new CancellationTokenSource();
        var interrupted = new FakeAIClient { Listening = _ => { stop.Cancel(); throw new OperationCanceledException(stop.Token); } };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(store, interrupted).ProcessNextAsync(stop.Token));
        var job = store.Items<StoryGenerationJob>().Single();
        job.AttemptNo = job.MaxAttempts;
        job.LeaseExpiresAt = DateTime.UtcNow.AddSeconds(-1);
        if (providerBudgetSpent)
        {
            var receipt = JsonSerializer.Deserialize<StoryPlatform.Application.Features.ListeningInteractions.Models.ListeningJobState>(
                job.GenerationMetadataJson!, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            receipt.ProviderCalls = 3;
            job.GenerationMetadataJson = JsonSerializer.Serialize(receipt, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
        var resumed = new FakeAIClient();
        Assert.True(await Service(store, resumed).ProcessNextAsync());
        Assert.Equal(providerBudgetSpent ? GenerationJobStatus.Failed : GenerationJobStatus.Completed, job.Status);
        if (providerBudgetSpent)
        {
            Assert.Empty(resumed.ListeningRequests);
            Assert.Equal("LISTENING_RETRY_EXHAUSTED", job.ErrorCode);
        }
        else Assert.Single(resumed.ListeningRequests);
    }

    [Fact]
    public async Task Listening_rejects_changed_content_even_when_version_id_is_unchanged()
    {
        var store = SeedListening();
        var ai = new FakeAIClient { Listening = _ =>
        {
            store.Items<StoryVersion>().Single().Content += "\n\nMột đoạn mới được thêm vào.";
            return ListeningTestStory.Age6AiResponse(ListeningInteractionType.Checkpoint);
        } };
        Assert.True(await Service(store, ai).ProcessNextAsync());
        Assert.Empty(store.Items<ListeningInteraction>());
        Assert.Equal("LISTENING_SOURCE_STALE", store.Items<StoryGenerationJob>().Single().ErrorCode);
    }

    [Fact]
    public async Task Listening_rate_limit_defers_job_and_restart_reuses_pinned_request()
    {
        var store = SeedListening();
        var calls = 0;
        var ai = new FakeAIClient { Listening = _ => ++calls == 1
            ? throw new AIServiceRequestException(429, "AI_PROVIDER_429", "fixture", TimeSpan.FromSeconds(7))
            : ListeningTestStory.Age6AiResponse(ListeningInteractionType.Checkpoint) };
        Assert.True(await Service(store, ai).ProcessNextAsync());
        var job = store.Items<StoryGenerationJob>().Single();
        Assert.Equal(GenerationJobStatus.Pending, job.Status);
        Assert.True(job.NextAttemptAt > DateTime.UtcNow);
        Assert.False(await Service(store, ai).ProcessNextAsync());
        Assert.Single(ai.ListeningRequests);
        job.NextAttemptAt = DateTime.UtcNow.AddSeconds(-1);
        ai.SnapshotVersion = "changed-after-restart";

        Assert.True(await Service(store, ai).ProcessNextAsync());

        Assert.Equal(GenerationJobStatus.Completed, job.Status);
        Assert.Equal(1, ai.SnapshotCalls);
        Assert.Null(job.ErrorCode);
        Assert.Null(job.NextAttemptAt);
        Assert.All(ai.ListeningRequests, x => Assert.Equal("fixture-listening-v1", x.Snapshot!.PromptVersionNo));
        var receipt = JsonSerializer.Deserialize<StoryPlatform.Application.Features.ListeningInteractions.Models.ListeningJobState>(
            job.GenerationMetadataJson!, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(2, receipt.ProviderCalls);
        Assert.NotNull(receipt.PinnedRequest);
        Assert.Single(store.Items<ListeningInteraction>());
    }

    [Fact]
    public async Task Listening_host_cancellation_keeps_snapshot_and_reclaim_does_not_refetch_it()
    {
        var store = SeedListening();
        using var stopping = new CancellationTokenSource();
        var ai = new FakeAIClient { Listening = _ => { stopping.Cancel(); throw new OperationCanceledException(stopping.Token); } };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(store, ai).ProcessNextAsync(stopping.Token));
        var job = store.Items<StoryGenerationJob>().Single();
        Assert.Equal(GenerationJobStatus.Processing, job.Status);
        Assert.Null(job.ErrorCode);
        job.LeaseExpiresAt = DateTime.UtcNow.AddSeconds(-1);
        var resumed = new FakeAIClient();

        Assert.True(await Service(store, resumed).ProcessNextAsync());

        Assert.Equal(0, resumed.SnapshotCalls);
        Assert.EndsWith("attempt-2", Assert.Single(resumed.ListeningRequests).RequestId);
        Assert.Equal(GenerationJobStatus.Completed, job.Status);
    }

    [Fact]
    public async Task Listening_schema_error_uses_validation_budget_and_feedback()
    {
        var store = SeedListening();
        var ai = new FakeAIClient { Listening = _ => throw new AIServiceRequestException(502, "AI_OUTPUT_INVALID", "fixture") };
        Assert.True(await Service(store, ai).ProcessNextAsync());
        Assert.Equal(2, ai.ListeningRequests.Count);
        Assert.Equal("SCHEMA_INVALID", Assert.Single(ai.ListeningRequests[1].PreviousErrors).Code);
        Assert.Empty(store.Items<ListeningInteraction>());
        await AssertLeftOutAsync(store, ListeningInteractionType.Checkpoint);
    }

    /// <summary>Loại AI viết không đạt: job vẫn xong, loại được ghi là hệ thống bỏ.</summary>
    private static async Task AssertLeftOutAsync(FakeUnitOfWork store, ListeningInteractionType type)
    {
        var job = store.Items<StoryGenerationJob>().Single(x => x.ListeningInteractionType == type);
        Assert.Equal(GenerationJobStatus.Completed, job.Status);
        Assert.Null(job.ErrorCode);
        var skip = Assert.Single(await StoryPlatform.Application.Features.ListeningInteractions.Services.ListeningSkips.LoadReviewAsync(store, 1, default));
        Assert.Equal(type, skip.Type);
        Assert.True(skip.BySystem);
    }

    [Fact]
    public async Task Listening_technical_retries_never_exceed_three_provider_calls()
    {
        var store = SeedListening();
        var ai = new FakeAIClient { Listening = _ => throw new AIServiceRequestException(503, "AI_PROVIDER_ERROR", "fixture") };
        for (var i = 0; i < 3; i++)
        {
            store.Items<StoryGenerationJob>().Single().NextAttemptAt = null;
            Assert.True(await Service(store, ai).ProcessNextAsync());
        }
        Assert.Equal(3, ai.ListeningRequests.Count);
        Assert.Equal(GenerationJobStatus.Failed, store.Items<StoryGenerationJob>().Single().Status);
        Assert.False(await Service(store, ai).ProcessNextAsync());
    }

    [Fact]
    public async Task ProcessNext_OpensAiUsageContextForJob()
    {
        var store = Seed();
        var job = store.Items<StoryGenerationJob>().Single();
        var ai = new ContextCapturingAIClient();

        Assert.True(await Service(store, ai).ProcessNextAsync());

        Assert.Equal((job.StoryId, (int?)job.Id), ai.Captured);
        Assert.Null(AiUsageContext.Current);
    }

    [Fact]
    public async Task Age6LastType_HandsOffToAge7Set()
    {
        var store = SeedListening(ListeningInteractionType.WhoSaidIt);
        Assert.True(await Service(store, new FakeAIClient()).ProcessNextAsync());
        Assert.Contains(ListeningInteractionType.PictureSearch, PendingListening(store));
        Assert.NotEqual(StoryStatus.ContentReview, store.Items<Story>().Single().Status);
    }

    [Fact]
    public async Task Listening_and_existing_learning_work_share_admission_slots()
    {
        var store = SeedListening();
        var version = store.Items<StoryVersion>().Single();
        var context = JsonSerializer.Deserialize<AIStoryInputContextSnapshot>(store.Items<StoryGenerationRequest>().Single().ContextSnapshotJson,
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        using var gate = new StoryPlatform.Infrastructure.AI.LearningRequestGate(new() { MaxConcurrentRequests = 1 });
        var vocabularyPermit = await gate.EnterAsync(default);
        var ai = new FakeAIClient();
        var generator = new StoryPlatform.Application.Features.ListeningInteractions.Services.ListeningInteractionGenerator(store, ai, gate: gate);
        var generation = generator.GenerateAsync(
            StoryPlatform.Application.Features.ListeningInteractions.Services.ListeningInteractionGenerator.CreateScope(version, context, 6),
            ListeningInteractionType.Checkpoint, "shared-gate", default);
        Assert.False(generation.IsCompleted);
        Assert.Empty(ai.ListeningRequests);
        vocabularyPermit.Dispose();
        Assert.Single((await generation).Drafts);
        Assert.Single(ai.ListeningRequests);
    }

    [Fact]
    public async Task Legacy_discussion_job_is_not_executed_or_used_to_advance_the_story()
    {
        var store = Seed();
        var version = store.Items<StoryVersion>().Single();
        version.Content = "Lan và Minh cùng chia sẻ một quyển sách.";
        var job = store.Items<StoryGenerationJob>().Single();
        job.Operation = GenerationJobOperation.GenerateDiscussion;
        job.Stage = JobStage.ContentArtifactPending;
        job.StoryVersionId = version.Id;
        job.BaseStoryVersionId = version.Id;
        var ai = new FakeAIClient();

        Assert.False(await Service(store, ai).ProcessNextAsync());

        Assert.Equal(GenerationJobStatus.Pending, job.Status);
        Assert.Equal(StoryStatus.OutlineReview, store.Items<Story>().Single().Status);
        Assert.Empty(ai.Calls);
        Assert.False(await Service(store, ai).ProcessNextAsync());
    }

    [Theory]
    [InlineData(GenerationJobStatus.Pending)]
    [InlineData(GenerationJobStatus.Processing)]
    [InlineData(GenerationJobStatus.Failed)]
    [InlineData(GenerationJobStatus.WaitingForModeration)]
    public async Task Legacy_discussion_does_not_affect_current_generation_progress(GenerationJobStatus status)
    {
        var store = Seed();
        store.Seed(new StoryGenerationJob
        {
            Id = 99, StoryId = 1, Operation = GenerationJobOperation.GenerateDiscussion,
            Status = status, ErrorCode = "DISCUSSION_GENERATION_FAILED"
        });

        var progress = await Service(store, new FakeAIClient()).GetProgressAsync(1, 1);

        Assert.Equal("pending_content", progress.CurrentStep);
        Assert.False(progress.WaitingForModeration);
        Assert.Null(progress.LastErrorCode);
    }

    [Theory]
    [InlineData(GenerationJobStatus.Pending)]
    [InlineData(GenerationJobStatus.Processing)]
    [InlineData(GenerationJobStatus.Failed)]
    public async Task Legacy_discussion_does_not_block_or_replace_content_retry(GenerationJobStatus status)
    {
        var store = Seed();
        var content = store.Items<StoryGenerationJob>().Single();
        content.Status = GenerationJobStatus.Failed;
        content.ErrorCode = "CONTENT_TECHNICAL_GENERATION_FAILED";
        var legacy = new StoryGenerationJob
        {
            Id = 99, StoryId = 1, Operation = GenerationJobOperation.GenerateDiscussion,
            Status = status, ErrorCode = "DISCUSSION_GENERATION_FAILED"
        };
        store.Seed(legacy);

        await Service(store, new FakeAIClient()).RetryAsync(1, 1, new() { RetryKey = "content-retry-with-legacy-discussion" });

        Assert.Single(store.Items<StoryGenerationJob>(), x =>
            x.Operation == GenerationJobOperation.GenerateContent && x.Status == GenerationJobStatus.Pending);
        Assert.Equal(status, legacy.Status);
    }

    [Fact]
    public async Task Content_deadline_does_not_cancel_the_post_promotion_handoff()
    {
        var store = Seed(); var ai = new FakeAIClient(); var queued = new RecordingHandoffService(store);
        var handoff = new ScriptedHandoff(async (call, ct) =>
        {
            // Chờ đúng lúc hạn nội dung hết thay vì chờ cố định; ct còn 5 giây nên không hết trước.
            var contentDeadline = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = ai.ContentToken.Register(() => contentDeadline.SetResult());
            await contentDeadline.Task.WaitAsync(ct);
            Assert.False(ct.IsCancellationRequested);
            return await queued.QueueArtifactsAsync(1, store.Items<StoryVersion>().Single(x => x.IsCurrent).Id, 1, 1, ct);
        });
        var service = new ContentGenerationService(store, ai, new PassingQualityEvaluator(), new FakeFailureFinalizer(store),
            // Trừ 5 giây dự phòng còn 3 giây cho phần nội dung: 1 giây không đủ khi máy CI chậm.
            handoff, new() { ContentExecutionBudgetSeconds = 8 });
        Assert.True(await service.ProcessNextAsync());
        Assert.Equal(GenerationJobStatus.Completed, store.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateContent).Status);
        Assert.Single(store.Items<StoryGenerationJob>(), x => x.Operation == GenerationJobOperation.GenerateVocabulary);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_handoff_retry_preserves_content_and_does_not_duplicate_artifacts(bool queuedBeforeFailure)
    {
        var store = Seed(); var ai = new FakeAIClient(); var queued = new RecordingHandoffService(store);
        var handoff = new ScriptedHandoff(async (call, ct) =>
        {
            var version = store.Items<StoryVersion>().Single(x => x.IsCurrent);
            if (call == 1)
            {
                if (queuedBeforeFailure) await queued.QueueArtifactsAsync(1, version.Id, 1, 1, ct);
                throw new OperationCanceledException();
            }
            return await queued.QueueArtifactsAsync(1, version.Id, 1, 1, ct);
        });
        var service = new ContentGenerationService(store, ai, new PassingQualityEvaluator(), new FakeFailureFinalizer(store), handoff, new());
        await service.ProcessNextAsync();
        var progress = await service.GetProgressAsync(1, 1);
        var contentJob = store.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateContent);
        Assert.Equal("CONTENT_ARTIFACT_HANDOFF_FAILED", contentJob.ErrorCode);
        var stableId = store.Items<StoryVersion>().Single(x => x.IsCurrent).Id;
        var versions = store.Items<StoryVersion>().Count;
        await service.RetryAsync(1, 1, new() { RetryKey = "handoff-recovery-01" });
        await service.RetryAsync(1, 1, new() { RetryKey = "handoff-recovery-01" });
        await service.ProcessNextAsync();
        Assert.Equal(GenerationJobStatus.Completed, contentJob.Status);
        Assert.Equal(stableId, store.Items<StoryVersion>().Single(x => x.IsCurrent).Id);
        Assert.Equal(versions, store.Items<StoryVersion>().Count);
        Assert.Single(ai.Calls, x => x == "content");
        Assert.Single(store.Items<StoryGenerationJob>(), x => x.Operation == GenerationJobOperation.GenerateVocabulary);
    }

    [Fact]
    public async Task Worker_reclaims_promoted_content_after_shutdown_without_regenerating()
    {
        var store = Seed(); var ai = new FakeAIClient(); using var stopping = new CancellationTokenSource();
        var queued = new RecordingHandoffService(store);
        var handoff = new ScriptedHandoff(async (call, ct) =>
        {
            if (call == 1) { stopping.Cancel(); ct.ThrowIfCancellationRequested(); }
            return await queued.QueueArtifactsAsync(1, store.Items<StoryVersion>().Single(x => x.IsCurrent).Id, 1, 1, ct);
        });
        var service = new ContentGenerationService(store, ai, new PassingQualityEvaluator(), new FakeFailureFinalizer(store), handoff, new());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ProcessNextAsync(stopping.Token));
        var job = store.Items<StoryGenerationJob>().Single();
        Assert.Equal(GenerationJobStatus.Processing, job.Status);
        job.AttemptNo = job.MaxAttempts; // Finishing a durable handoff must not need another AI attempt.
        job.LeaseExpiresAt = DateTime.UtcNow.AddSeconds(-1);
        await service.ProcessNextAsync();
        Assert.Equal(GenerationJobStatus.Completed, job.Status);
        Assert.Single(ai.Calls, x => x == "content");
    }

    private sealed class ScriptedHandoff(Func<int, CancellationToken, Task<StableVersionHandoffResult>> run) : IStableVersionArtifactHandoffService
    {
        private int _calls;
        public Task<StableVersionHandoffResult> QueueArtifactsAsync(int storyId, int storyVersionId, int requestedByUserId,
            int? generationRequestId, CancellationToken cancellationToken = default) => run(++_calls, cancellationToken);
    }

    [Fact]
    public async Task Retry_recovers_a_legacy_completed_content_job_with_no_artifact_root()
    {
        var store = Seed(); var ai = new FakeAIClient(); var queued = new RecordingHandoffService(store);
        var handoff = new ScriptedHandoff(async (call, ct) =>
        {
            if (call == 1) throw new OperationCanceledException();
            return await queued.QueueArtifactsAsync(1, store.Items<StoryVersion>().Single(x => x.IsCurrent).Id, 1, 1, ct);
        });
        var service = new ContentGenerationService(store, ai, new PassingQualityEvaluator(), new FakeFailureFinalizer(store), handoff, new());
        await service.ProcessNextAsync();
        var job = store.Items<StoryGenerationJob>().Single();
        // State left by the old implementation: promotion committed before the handoff was cancelled.
        job.Status = GenerationJobStatus.Completed;
        job.Stage = JobStage.ContentStable;
        job.ErrorCode = null;
        await service.RetryAsync(1, 1, new() { RetryKey = "legacy-handoff-recovery" });
        await service.ProcessNextAsync();
        Assert.Single(ai.Calls, x => x == "content");
        Assert.Single(store.Items<StoryGenerationJob>(), x => x.Operation == GenerationJobOperation.GenerateVocabulary);
        Assert.Equal(GenerationJobStatus.Completed, job.Status);
    }
    [Fact]
    public async Task Worker_budget_timeout_is_explicit_and_does_not_promote_content()
    {
        var store = Seed();
        var service = new ContentGenerationService(store, new WaitingContentClient(), new PassingQualityEvaluator(),
            new FakeFailureFinalizer(store), new RecordingHandoffService(store),
            new ContentGenerationOptions { ContentExecutionBudgetSeconds = 6 });
        Assert.True(await service.ProcessNextAsync());
        // Hết giờ lần đầu: job tự xếp lại, người dùng không thấy lỗi.
        var job = store.Items<StoryGenerationJob>().Single();
        Assert.Equal(GenerationJobStatus.Pending, job.Status);
        Assert.Null(job.ErrorCode);
        Assert.Null((await service.GetProgressAsync(1, 1)).LastErrorCode);
        await ProcessUntilTimeoutExhaustedAsync(store, service);
        var progress = await service.GetProgressAsync(1, 1);
        Assert.Equal("CONTENT_GENERATION_TIMEOUT", progress.LastErrorCode);
        Assert.Equal(job.MaxAttempts, job.AttemptNo);
        Assert.Null(progress.StableStoryVersionId);
        Assert.Single(store.Items<StoryVersion>());
    }

    private static async Task ProcessUntilTimeoutExhaustedAsync(FakeUnitOfWork store, ContentGenerationService service)
    {
        for (var guard = 0; guard < 10; guard++)
        {
            var pending = store.Items<StoryGenerationJob>().Where(x => x.Operation == GenerationJobOperation.GenerateContent &&
                x.Status == GenerationJobStatus.Pending).ToArray();
            if (pending.Length == 0) return;
            foreach (var item in pending) item.NextAttemptAt = null;
            Assert.True(await service.ProcessNextAsync());
        }
    }

    [Fact]
    public async Task Worker_shutdown_propagates_instead_of_recording_a_content_timeout()
    {
        var store = Seed();
        var service = Service(store, new WaitingContentClient());
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ProcessNextAsync(stop.Token));
        Assert.NotEqual("CONTENT_GENERATION_TIMEOUT", store.Items<StoryGenerationJob>().Single().ErrorCode);
    }

    private sealed class WaitingContentClient : FakeAIClient
    {
        public override async Task<GenerateStoryContentResponse> GenerateStoryContentAsync(GenerateStoryContentRequest request,
            CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }
    }

    [Fact]
    public async Task Quiz_hands_off_to_every_listening_type_and_story_waits_for_review_after_the_last()
    {
        var store = Seed();
        // Start at quiz handoff with an existing stable version; saved stories are not re-split.
        var version = store.Items<StoryVersion>().Single();
        version.Content = "Lan và Minh cùng chia sẻ một quyển sách. Hai bạn rất vui.\n\nHai bạn đọc sách dưới gốc cây.";
        version.Lesson = "Biết chia sẻ";
        store.Seed(new StoryVocabulary { Id = 1, StoryVersionId = version.Id, Term = "chia sẻ", Definition = "Cùng dùng với người khác" });
        var quizJob = store.Items<StoryGenerationJob>().Single();
        quizJob.Operation = GenerationJobOperation.GenerateQuiz;
        quizJob.Stage = JobStage.ContentArtifactPending;
        quizJob.StoryVersionId = version.Id;
        var ai = new FakeAIClient()
        {
            Listening = request => request.TargetAge == 8 ? new GenerateListeningInteractionResponse
            {
                InferenceQuestions = [new InferenceQuestionItemDto
                { AfterBlockId = "P1", Question = "Vì sao Lan và Minh chia sẻ sách?",
                    Passage = "Lan và Minh cùng chia sẻ một quyển sách. Hai bạn rất vui.",
                    Clues = ["Lan và Minh", "chia sẻ một quyển sách", "Hai bạn rất vui"], Explanation = "Hai bạn chia sẻ sách nên rất vui.",
                    MatchFeedback = "Con suy luận giỏi quá!",
                    Answers = [new("Vì hai bạn yêu quý nhau", true), new("Vì hai bạn muốn đi ngủ", false), new("Vì hai bạn đang đói", false)] }]
            } : request.TargetAge == 7 ? new GenerateListeningInteractionResponse
            {
                PictureSearches = [new PictureSearchItemDto
                { AfterBlockId = "P1", SourceQuote = "Lan và Minh cùng chia sẻ một quyển sách.", TargetLabel = "quyển sách",
                    Question = "Tìm quyển sách trong tranh", MatchFeedback = "Con tìm giỏi quá!", RetryFeedback = "Nhìn kỹ lại nhé." }]
            } : new GenerateListeningInteractionResponse
            {
                Checkpoints =
                [
                    new CheckpointItemDto
                    {
                        Kind = "Literal", AfterBlockId = "P1", Question = "Khi chia sẻ sách, Lan thấy thế nào?",
                        SourceQuote = "Lan và Minh cùng chia sẻ một quyển sách.", OtherFeedback = "Con nghĩ hay quá! Cùng nghe tiếp nhé.",
                        Options =
                        [
                            new ListeningChoiceDto { Text = "Lan thấy vui", Feedback = "Ừ, chia sẻ làm Lan vui.", IsMatch = true, ImageDescription = "Lan cười khi chia sẻ sách" },
                            new ListeningChoiceDto { Text = "Lan thấy buồn", Feedback = "Cũng có thể lắm!", ImageDescription = "Lan ngồi buồn bên quyển sách" },
                        ]
                    }
                ]
            }
        };
        var service = Service(store, ai);
        var story = store.Items<Story>().Single();

        Assert.True(await service.ProcessNextAsync()); // quiz
        Assert.Equal([ListeningInteractionType.Checkpoint, ListeningInteractionType.PictureSearch, ListeningInteractionType.InferenceQuestion],
            PendingListening(store));
        Assert.NotEqual(StoryStatus.ContentReview, story.Status);

        Assert.True(await service.ProcessNextAsync());
        Assert.True(await service.ProcessNextAsync());
        Assert.True(await service.ProcessNextAsync());
        Assert.False(await service.ProcessNextAsync());
        Assert.All(store.Items<StoryGenerationJob>(), job => Assert.True(job.Status != GenerationJobStatus.Failed,
            $"{job.Operation}/{job.ListeningInteractionType}: {job.ErrorCode}"));
        Assert.Equal(StoryStatus.ContentReview, story.Status);
        Assert.Equal(new[] { "quiz", "listening:Checkpoint", "listening:PictureSearch", "listening:InferenceQuestion" }, ai.Calls);
        Assert.Equal(3, store.Items<ListeningInteraction>().Count);
        Assert.Equal(8, store.Items<ListeningInteractionOption>().Count);   // 2 thẻ điểm dừng + 3 đáp án + 3 manh mối
    }

    [Fact]
    public async Task Listening_jobs_run_in_plan_order_and_send_occupied_blocks()
    {
        var store = SeedListening();
        var ai = new FakeAIClient();
        var service = Service(store, ai);

        for (var i = 0; i < 15; i++) Assert.True(await service.ProcessNextAsync());
        Assert.False(await service.ProcessNextAsync());

        Assert.Equal(new[] { "listening:Checkpoint", "listening:RolePlay", "listening:CharacterLetter", "listening:PicturePrediction", "listening:WhoSaidIt",
            "listening:PictureSearch", "listening:TrueFalse", "listening:SentenceBuilder", "listening:FollowAction", "listening:EventOrdering",
            "listening:AlternateReading", "listening:InferenceQuestion", "listening:SceneTitle", "listening:ThoughtBubble", "listening:CauseEffect" }, ai.Calls);
        Assert.Equal(new[] { "", "P1", "P1,P2", "P1,P2,P4", "P1,P2,P4,P5" },
            ai.ListeningRequests.Take(5).Select(r => string.Join(",", r.OccupiedBlockIds)));
        Assert.Equal(["P2"], ai.ListeningRequests[1].DialogueBlockIds);
        Assert.Empty(ai.ListeningRequests[0].DialogueBlockIds);
        // Vùng theo spec mục 4.1 cho truyện 6 đoạn: P1 | P2 | P3 | P4-P5; RolePlay lấy vùng có thoại (P2).
        Assert.Equal(new[] { "P1", "P2", "P4", "P5", "P3" },
            ai.ListeningRequests.Take(5).Select(r => string.Join("|", r.AllowedBlockIds.Select(z => string.Join(",", z)))));
        Assert.All(ai.ListeningRequests, r => Assert.Equal(1, r.Count));
        Assert.All(ai.ListeningRequests.Skip(5).Take(5), r => Assert.Equal(7, r.TargetAge));
        Assert.All(ai.ListeningRequests.Skip(10), r => Assert.Equal(8, r.TargetAge));
        Assert.Equal(["P2"], ai.ListeningRequests[10].DialogueBlockIds);
        Assert.All(ai.ListeningRequests, r => Assert.EndsWith("-attempt-1", r.RequestId));

        var saved = store.Items<ListeningInteraction>();
        Assert.Equal(15, saved.Count);
        Assert.Equal(5, saved.Count(x => x.TargetAge == 6));
        Assert.Equal(5, saved.Count(x => x.TargetAge == 7));
        Assert.Equal(5, saved.Count(x => x.TargetAge == 8));
        Assert.DoesNotContain(saved.Where(x => x.TargetAge == 6), x => x.Type is ListeningInteractionType.ReadAloud or ListeningInteractionType.EventOrdering);

        var jobs = store.Items<StoryGenerationJob>().Where(x => x.Operation == GenerationJobOperation.GenerateListeningInteraction).ToArray();
        Assert.Equal(15, jobs.Length);
        Assert.All(jobs, x => Assert.Equal(GenerationJobStatus.Completed, x.Status));
        Assert.Equal(15, jobs.Select(x => x.OperationKey).Distinct().Count());
        Assert.Equal(StoryStatus.ContentReview, store.Items<Story>().Single().Status);
    }

    [Fact]
    public async Task Listening_uses_configured_grading_words()
    {
        var store = SeedListening();
        var service = new ContentGenerationService(store, new FakeAIClient(), new PassingQualityEvaluator(), new FakeFailureFinalizer(store),
            new RecordingHandoffService(store), new ContentGenerationOptions { ListeningGradingWords = ["nghe tiếp"] });

        Assert.True(await service.ProcessNextAsync());

        Assert.Empty(store.Items<ListeningInteraction>()); // "Cùng nghe tiếp nhé" bị chặn
        await AssertLeftOutAsync(store, ListeningInteractionType.Checkpoint);
    }

    private static GenerateListeningInteractionResponse CheckpointOnLastBlock()
    {
        var response = ListeningTestStory.Age6AiResponse(ListeningInteractionType.Checkpoint);
        return response with { Checkpoints = [response.Checkpoints[0] with { AfterBlockId = "P6" }] };
    }

    [Fact]
    public async Task Listening_retry_sends_previous_error_codes_only()
    {
        var store = SeedListening();
        var calls = 0;
        var ai = new FakeAIClient
        {
            Listening = _ => ++calls == 1 ? CheckpointOnLastBlock() : ListeningTestStory.Age6AiResponse(ListeningInteractionType.Checkpoint)
        };

        Assert.True(await Service(store, ai).ProcessNextAsync());

        Assert.Equal(2, ai.ListeningRequests.Count);
        Assert.Empty(ai.ListeningRequests[0].PreviousErrors);
        Assert.Equal([new ListeningPreviousErrorDto("ANCHOR_INVALID", 0, "afterBlockId")], ai.ListeningRequests[1].PreviousErrors);
        Assert.EndsWith("-Checkpoint-attempt-1", ai.ListeningRequests[0].RequestId);
        Assert.EndsWith("-Checkpoint-attempt-2", ai.ListeningRequests[1].RequestId);
        Assert.Single(store.Items<ListeningInteraction>());
        Assert.Equal(AllListeningTypes.Skip(1), PendingListening(store));
    }

    [Fact]
    public async Task Listening_rejects_anchor_outside_its_zone_and_retries_with_code()
    {
        var store = SeedListening();
        var valid = ListeningTestStory.Age6AiResponse(ListeningInteractionType.Checkpoint);
        // P2 hợp lệ theo luật chung nhưng điểm dừng đầu tiên chỉ được neo trong vùng P1.
        var outside = valid with
        {
            Checkpoints = [valid.Checkpoints[0] with { AfterBlockId = "P2", SourceQuote = "Thỏ nghe tiếng sột soạt sau bụi cây." }]
        };
        var calls = 0;
        var ai = new FakeAIClient { Listening = _ => ++calls == 1 ? outside : valid };

        Assert.True(await Service(store, ai).ProcessNextAsync());

        Assert.Equal([new ListeningPreviousErrorDto("ANCHOR_OUT_OF_ZONE", 0, "afterBlockId")], ai.ListeningRequests[1].PreviousErrors);
        Assert.Single(store.Items<ListeningInteraction>());
        Assert.Equal(AllListeningTypes.Skip(1), PendingListening(store));
    }

    [Fact]
    public async Task Listening_type_is_left_out_only_after_the_last_attempt()
    {
        var store = SeedListening();
        var ai = new FakeAIClient { Listening = _ => CheckpointOnLastBlock() };

        Assert.True(await Service(store, ai).ProcessNextAsync());

        Assert.Equal(new ContentGenerationOptions().ArtifactMaxAttempts, ai.ListeningRequests.Count);
        Assert.Empty(store.Items<ListeningInteraction>());
        await AssertLeftOutAsync(store, ListeningInteractionType.Checkpoint);
    }

    [Fact]
    public async Task Unsupported_legacy_type_cannot_run_in_age6_plan()
    {
        var store = SeedListening(ListeningInteractionType.EventOrdering);
        Assert.True(await Service(store, new FakeAIClient()).ProcessNextAsync());
        Assert.Equal("INVALID_PHASE3_HANDOFF", store.Items<StoryGenerationJob>().Single().ErrorCode);
    }

    [Fact]
    public async Task Listening_job_for_a_type_the_story_has_too_few_characters_for_completes_without_ai()
    {
        // Job đã tạo từ trước; truyện chỉ có một nhân vật nên không thể hỏi "Ai đã nói câu này".
        var store = SeedListening(ListeningInteractionType.WhoSaidIt);
        store.Items<StoryVersion>().Single().Content = string.Join("\n\n", Enumerable.Range(1, 6)
            .Select(i => $"Hôm ấy bé Mai đi chơi ở đoạn {i}. Rồi Mai nói: “Vui quá.”"));
        var ai = new FakeAIClient();

        Assert.True(await Service(store, ai).ProcessNextAsync());

        var job = store.Items<StoryGenerationJob>().Single(x => x.ListeningInteractionType == ListeningInteractionType.WhoSaidIt);
        Assert.Equal(GenerationJobStatus.Completed, job.Status);
        Assert.Null(job.ErrorCode);
        Assert.Empty(ai.ListeningRequests);
        Assert.Empty(store.Items<ListeningInteraction>());
        Assert.DoesNotContain(ListeningInteractionType.WhoSaidIt, PendingListening(store));
        Assert.Contains(ListeningInteractionType.Checkpoint, PendingListening(store));
    }

    [Fact]
    public async Task Retried_reading_along_without_enough_lines_completes_without_ai_and_story_reaches_review()
    {
        // Đoạn 2 chỉ còn một câu thoại; mẹ Thỏ nói ở đoạn 5 nên truyện vẫn có hai người nói.
        var store = SeedListening(ListeningInteractionType.AlternateReading);
        store.Items<Story>().Single().ListeningTargetAge = 8;
        store.Items<StoryVersion>().Single().Content = ListeningTestStory.Content
            .Replace("Bác Gấu đáp: \"Bác đây, đừng sợ nhé!\"", "Bác Gấu bước ra vẫy tay.")
            .Replace("Mẹ Thỏ ôm Thỏ vào lòng.", "Mẹ Thỏ ôm Thỏ vào lòng. Mẹ Thỏ nói: \"Con về rồi!\"");
        var job = store.Items<StoryGenerationJob>().Single();
        job.OperationKey = $"p3:1:{job.StoryVersionId}:listening:a8:AlternateReading";
        job.GenerationMetadataJson = JsonSerializer.Serialize(new StoryPlatform.Application.Features.ListeningInteractions.Models.ListeningJobState { TargetAge = 8 }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var ai = new FakeAIClient { Listening = request => ListeningTestStory.Age8AiResponse(Enum.Parse<ListeningInteractionType>(request.InteractionType)) };
        var service = Service(store, ai);

        Assert.True(await service.ProcessNextAsync());
        Assert.Empty(ai.ListeningRequests);
        Assert.Equal(GenerationJobStatus.Completed, store.Items<StoryGenerationJob>().Single(x => x.Id == job.Id).Status);

        while (await service.ProcessNextAsync()) { }
        Assert.DoesNotContain(store.Items<StoryGenerationJob>(), x => x.Status == GenerationJobStatus.Failed);
        Assert.Equal(4, store.Items<ListeningInteraction>().Count);
        Assert.DoesNotContain(ai.ListeningRequests, x => x.InteractionType == nameof(ListeningInteractionType.AlternateReading));
        Assert.Equal(StoryStatus.ContentReview, store.Items<Story>().Single().Status);
    }

    [Fact]
    public async Task Listening_rerun_after_save_skips_ai_and_queues_missing_types()
    {
        var store = SeedListening();
        store.Seed(new ListeningInteraction
        {
            Id = 1, StoryVersionId = 1, Type = ListeningInteractionType.Checkpoint, TargetAge = 6, AnchorOffset = ListeningTestStory.Block("P1").EndOffset
        });
        var ai = new FakeAIClient();

        Assert.True(await Service(store, ai).ProcessNextAsync());

        Assert.Empty(ai.ListeningRequests);
        Assert.Single(store.Items<ListeningInteraction>());
        Assert.Equal(AllListeningTypes.Skip(1), PendingListening(store));
    }

    [Fact]
    public async Task Progress_completes_only_after_every_listening_type_is_saved()
    {
        var store = SeedListening();
        var service = Service(store, new FakeAIClient());

        Assert.True(await service.ProcessNextAsync());
        var midway = await service.GetProgressAsync(1, 1);
        Assert.False(midway.IsComplete);
        Assert.Equal("pending_listening", midway.CurrentStep);
        Assert.Equal("pending", midway.Listening);

        for (var i = 0; i < 14; i++) Assert.True(await service.ProcessNextAsync());
        var done = await service.GetProgressAsync(1, 1);
        Assert.True(done.IsComplete);
        Assert.Equal("complete", done.CurrentStep);
        Assert.Equal("completed", done.Listening);
    }

    [Fact]
    public async Task MediaRetryRepairsMissingAgeSetsInPlaceAndRequeuesMedia()
    {
        var store = MediaGenerationServiceTests.Seed();
        var story = store.Items<Story>().Single();
        story.Scope = StoryScope.Creator;
        story.Source = StorySource.Ai;
        story.ChildProfileId = null;
        story.AgeBand = "6-8";
        story.OutputMode = StoryOutputMode.Learning;
        story.Status = StoryStatus.MediaProcessing;
        store.Items<UserAccount>().Single().Role = UserRole.ContentCreator;
        var version = store.Items<StoryVersion>().Single();
        version.Content = ListeningTestStory.Content;
        var media = store.Items<StoryGenerationJob>().Single();
        media.Status = GenerationJobStatus.Failed;
        media.ErrorCode = "MEDIA_PACKAGE_INCOMPLETE";
        var origin = SeedListening();
        var accepted = origin.Items<StoryGenerationRequest>().Single();
        var context = JsonSerializer.Deserialize<AIStoryInputContextSnapshot>(accepted.ContextSnapshotJson,
            JsonSerializerOptions.Web)! with { AudienceScope = "Creator", CreatorUserId = 1, ChildProfileId = null };
        accepted.ContextSnapshotJson = JsonSerializer.Serialize(context, JsonSerializerOptions.Web);
        store.Seed(accepted);
        media.GenerationRequestId = accepted.Id;
        var vocabulary = origin.Items<StoryVocabulary>().Single();
        vocabulary.StoryVersionId = version.Id;
        store.Seed(vocabulary);
        var quiz = origin.Items<QuizItem>().Single();
        quiz.StoryVersionId = version.Id;
        store.Seed(quiz);
        store.Seed(new StoryGenerationJob { Id = 21, StoryId = 1, StoryVersionId = version.Id,
            Operation = GenerationJobOperation.GenerateListeningInteraction, Status = GenerationJobStatus.Completed });
        store.Seed(new MediaAsset { Id = 50, StoryVersionId = version.Id,
            Type = MediaType.Illustration, Status = MediaStatus.Ready, IsCurrent = true });
        var ai = new FakeAIClient();
        var contentService = new ContentGenerationService(store, ai, new PassingQualityEvaluator(),
            Moq.Mock.Of<IContentGenerationJobFailureFinalizer>(), Moq.Mock.Of<IStableVersionArtifactHandoffService>(), new());
        var mediaService = MediaGenerationServiceTests.Create(store);

        var content = await contentService.GetProgressAsync(1, 1);
        Assert.Equal("failed", content.Listening);
        Assert.Equal([6, 7, 8], content.MissingListeningAges);
        Assert.Equal((await mediaService.GetProgressAsync(1, 1)).MissingListeningAges, content.MissingListeningAges);

        Assert.Equal("Pending", (await mediaService.RetryAsync(1, 1)).JobStatus);
        await mediaService.RetryAsync(1, 1);
        Assert.Single(store.Items<StoryGenerationJob>(), x => x.Status == GenerationJobStatus.Pending);
        for (var index = 0; index < 15; index++)
            Assert.True(await contentService.ProcessNextAsync());

        Assert.Equal(StoryStatus.MediaProcessing, story.Status);
        Assert.Equal(GenerationJobStatus.Pending, media.Status);
        Assert.Null(media.ErrorCode);
        Assert.Equal(MediaStatus.Ready, store.Items<MediaAsset>().Single().Status);
        Assert.Empty((await mediaService.GetProgressAsync(1, 1)).MissingListeningAges);
        Assert.True((await contentService.GetProgressAsync(1, 1)).IsComplete);
    }

    [Fact]
    public async Task Progress_reports_failed_listening_type()
    {
        var store = SeedListening();
        var service = Service(store, new FakeAIClient { Listening = _ => throw new AIServiceRequestException(403, "AI_PROVIDER_ACCESS_DENIED", "fixture") });

        Assert.True(await service.ProcessNextAsync());
        var progress = await service.GetProgressAsync(1, 1);

        Assert.False(progress.IsComplete);
        Assert.Equal("failed_listening", progress.CurrentStep);
        Assert.Equal("AI_PROVIDER_ACCESS_DENIED", progress.LastErrorCode);
        Assert.Equal("failed", progress.Listening);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Worker_logs_handled_quiz_failure_without_story_or_provider_payload(bool providerFailure)
    {
        var store=Seed();var logger=new JobLogger();var client=new InvalidQuizAIClient(providerFailure);
        var service=new ContentGenerationService(store,client,new PassingQualityEvaluator(),new FakeFailureFinalizer(store),
            new RecordingHandoffService(store),new ContentGenerationOptions(),logger:logger);
        for(var i=0;i<3;i++)Assert.True(await service.ProcessNextAsync());
        var quiz=store.Items<StoryGenerationJob>().Single(x=>x.Operation==GenerationJobOperation.GenerateQuiz);
        Assert.Equal(GenerationJobStatus.Failed,quiz.Status);
        Assert.Equal(providerFailure?"QUIZ_GENERATION_FAILED":"QUIZ_VALIDATION_FAILED",quiz.ErrorCode);
        var entry=Assert.Single(logger.Errors);
        Assert.Contains($"JobId={quiz.Id}",entry);Assert.Contains("Operation=GenerateQuiz",entry);
        if(!providerFailure){Assert.Contains("ValidationCode=QUIZ_OPTIONS_INVALID",entry);Assert.Contains("ItemIndex=0",entry);}
        Assert.DoesNotContain("private-story-payload",entry);
        Assert.DoesNotContain("Lan và Minh",entry);
    }

    private sealed class JobLogger:ILogger<ContentGenerationService>
    {
        public List<string> Errors {get;}=[];
        public IDisposable? BeginScope<TState>(TState state) where TState:notnull=>null;
        public bool IsEnabled(LogLevel level)=>true;
        public void Log<TState>(LogLevel level,EventId id,TState state,Exception? exception,Func<TState,Exception?,string> format)
        {if(level==LogLevel.Error)Errors.Add(format(state,exception));}
    }

    private sealed class InvalidQuizAIClient(bool providerFailure):FakeAIClient
    {
        public override async Task<GenerateQuizResponse> GenerateQuizAsync(GenerateQuizRequest request,CancellationToken cancellationToken=default)
        {
            if(providerFailure)throw new InvalidOperationException("private-story-payload");
            var response=await base.GenerateQuizAsync(request,cancellationToken);
            return response with {Items=response.Items.Select((item,i)=>i==0?item with {CorrectOptionIndex=99}:item).ToArray()};
        }
    }
    [Fact]
    public async Task Progress_only_uses_failed_artifacts_of_the_current_stable_version()
    {
        var store=Seed();var version=store.Items<StoryVersion>().Single();version.Content="Nội dung ổn định";
        store.Items<StoryGenerationJob>().Single().Status=GenerationJobStatus.Completed;
        store.Seed(new StoryGenerationJob {Id=90,StoryId=1,StoryVersionId=version.Id,Operation=GenerationJobOperation.GenerateVocabulary,Status=GenerationJobStatus.Failed,ErrorCode="CURRENT_FAILURE"});
        store.Seed(new StoryGenerationJob {Id=100,StoryId=1,StoryVersionId=999,Operation=GenerationJobOperation.GenerateVocabulary,Status=GenerationJobStatus.Failed,ErrorCode="OLD_VERSION_FAILURE"});
        var progress=await Service(store,new FakeAIClient()).GetProgressAsync(1,1);
        Assert.Equal("failed_vocabulary",progress.CurrentStep);Assert.Equal("CURRENT_FAILURE",progress.LastErrorCode);
    }
    [Fact]
    public async Task Progress_clears_historical_failure_after_successful_retry()
    {
        var store=Seed();var service=Service(store,new FakeAIClient());
        store.Seed(new StoryGenerationJob {Id=0,StoryId=1,Operation=GenerationJobOperation.GenerateContent,Status=GenerationJobStatus.Failed,ErrorCode="OLD_FAILURE"});
        for(var i=0;i<4;i++)await service.ProcessNextAsync();
        var progress=await service.GetProgressAsync(1,1);
        Assert.True(progress.IsComplete);Assert.Equal("complete",progress.CurrentStep);Assert.Null(progress.LastErrorCode);Assert.Null(progress.QualityFailure);
    }

    [Theory]
    [InlineData(GenerationJobStatus.Pending)]
    [InlineData(GenerationJobStatus.Processing)]
    public async Task Progress_does_not_fail_while_retry_is_active(GenerationJobStatus status)
    {
        var store=Seed();var first=store.Items<StoryGenerationJob>().Single();first.Status=GenerationJobStatus.Failed;first.ErrorCode="OLD_FAILURE";
        store.Seed(new StoryGenerationJob {Id=first.Id+1,StoryId=1,Operation=GenerationJobOperation.GenerateContent,Status=status});
        var progress=await Service(store,new FakeAIClient()).GetProgressAsync(1,1);
        Assert.StartsWith(status==GenerationJobStatus.Pending?"pending_":"generating_",progress.CurrentStep);
        Assert.Null(progress.LastErrorCode);Assert.Null(progress.QualityFailure);Assert.False(progress.IsComplete);
    }
    [Theory]
    [InlineData(StoryOutputMode.ReadingMediaOnly, 1)]
    [InlineData(StoryOutputMode.Learning, 3)]
    public async Task Creator_GenerationReachesContentReviewForBothOutputModes(StoryOutputMode mode, int jobs)
    {
        var store = Seed();
        store.Seed(new UserAccount { Id = 1, Role = UserRole.ContentCreator, Status = AccountStatus.Active });
        var story = store.Items<Story>().Single();
        story.OutputMode = mode;
        CreatorGenerationTestContext.Configure(story, store.Items<StoryGenerationRequest>().Single());
        var handoff = new StoryPlatform.Application.Features.ExistingStories.Services.StableVersionArtifactHandoffService(store,
            new Moq.Mock<StoryPlatform.Application.Features.ChildProfiles.Learning.Interfaces.ILearningProfileService>(Moq.MockBehavior.Strict).Object,
            new Moq.Mock<StoryPlatform.Application.Features.ChildProfiles.Safety.Interfaces.ISafetyPolicyService>(Moq.MockBehavior.Strict).Object);
        var service = new ContentGenerationService(store, new FakeAIClient(), new PassingQualityEvaluator(),
            new FakeFailureFinalizer(store), handoff, new ContentGenerationOptions());
        for (var i = 0; i < jobs; i++) Assert.True(await service.ProcessNextAsync());
        Assert.Equal(StoryStatus.ContentReview, story.Status);
        Assert.False(story.IsPublished);
        Assert.Null(story.ChildProfileId);
        await service.GetProgressAsync(1, 1);
        await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.NotFoundException>(() => service.GetProgressAsync(99, 1));
    }

    [Fact]
    public async Task ReadingMediaOnly_ProgressMarksLearningArtifactsSkippedAfterStableContent()
    {
        var store = Seed();
        var story = store.Items<Story>().Single();
        story.OutputMode = StoryOutputMode.ReadingMediaOnly;
        story.Status = StoryStatus.ContentReview;
        store.Items<StoryVersion>().Single().Content = "Lan và Minh cùng chia sẻ một quyển sách.";
        store.Items<StoryGenerationJob>().Single().Status = GenerationJobStatus.Completed;

        var progress = await Service(store, new FakeAIClient()).GetProgressAsync(1, story.Id);

        Assert.Equal("reading_media_only", progress.OutputMode);
        Assert.True(progress.IsComplete);
        Assert.Equal("skipped", progress.Vocabulary);
        Assert.Equal("skipped", progress.Quiz);
        Assert.Equal("skipped", progress.Listening);
    }

    [Fact]
    public async Task Stable_content_does_not_finish_progress_while_generation_is_still_processing()
    {
        var store=Seed();var story=store.Items<Story>().Single();story.OutputMode=StoryOutputMode.ReadingMediaOnly;
        story.Status=StoryStatus.ContentReview;store.Items<StoryVersion>().Single().Content="Nội dung bản trước";
        store.Items<StoryGenerationJob>().Single().Status=GenerationJobStatus.Processing;
        var progress=await Service(store,new FakeAIClient()).GetProgressAsync(1,1);
        Assert.False(progress.IsComplete);Assert.Equal("generating_content",progress.CurrentStep);Assert.Null(progress.LastErrorCode);
    }

    [Fact]
    public async Task Happy_path_runs_story_then_vocabulary_quiz_and_stops_when_listening_plan_is_empty()
    {
        var store = Seed();
        var ai = new FakeAIClient();
        var service = Service(store, ai);

        Assert.True(await service.ProcessNextAsync());
        Assert.Equal(GenerationJobOperation.GenerateVocabulary, PendingJob(store).Operation);
        Assert.True(await service.ProcessNextAsync());
        Assert.Equal(GenerationJobOperation.GenerateQuiz, PendingJob(store).Operation);
        Assert.True(await service.ProcessNextAsync());
        Assert.False(await service.ProcessNextAsync()); // truyện 1 đoạn: kế hoạch rỗng

        var story = store.Items<Story>().Single();
        var stable = store.Items<StoryVersion>().Single(item => item.Content is not null);
        Assert.Equal(StoryStatus.ContentReview, story.Status);
        Assert.Equal("Một câu chuyện về tình bạn và sự sẻ chia.", story.Description);
        Assert.True(stable.IsCurrent);
        Assert.NotNull(stable.ReadabilityFkgl);
        Assert.NotNull(stable.ReadabilityFre);
        Assert.False(store.Items<StoryVersion>().Single(item => item.Content is null).IsCurrent);
        Assert.Single(store.Items<StoryVocabulary>());
        Assert.Equal(3, store.Items<QuizItem>().Count);
        Assert.Empty(store.Items<ListeningInteraction>());
        Assert.Equal(new[] { "content", "safety", "vocabulary", "quiz" }, ai.Calls);

        var progress = await service.GetProgressAsync(1, story.Id);
        Assert.True(progress.IsComplete);
        Assert.Equal("complete", progress.CurrentStep);
        Assert.Equal(stable.Id, progress.StableStoryVersionId);
    }
    [Fact]
    public async Task Existing_story_reaches_content_review_after_artifact_chain_completes()
    {
        var store = Seed();
        var story = store.Items<Story>().Single();
        story.Source = StorySource.Manual;
        story.Status = StoryStatus.Draft;
        var version = store.Items<StoryVersion>().Single();
        version.Content = "Lan và Minh cùng chia sẻ một quyển sách.";
        version.Lesson = "Biết chia sẻ";
        var job = store.Items<StoryGenerationJob>().Single();
        job.Operation = GenerationJobOperation.GenerateVocabulary;
        job.Stage = JobStage.ContentArtifactPending;
        job.StoryVersionId = version.Id;
        job.BaseStoryVersionId = version.Id;
        var service = Service(store, new FakeAIClient());

        Assert.True(await service.ProcessNextAsync());
        Assert.True(await service.ProcessNextAsync());

        Assert.Equal(StoryStatus.ContentReview, story.Status);
        Assert.DoesNotContain(store.Items<StoryGenerationJob>(), item =>
            item.Status is GenerationJobStatus.Pending or GenerationJobStatus.Processing);
    }

    [Fact]
    public async Task Invalid_vocabulary_retries_only_vocabulary()
    {
        var store = Seed();
        var ai = new FakeAIClient(invalidFirstVocabulary: true);
        var service = Service(store, ai);
        await service.ProcessNextAsync();
        await service.ProcessNextAsync();

        Assert.Equal(2, ai.Calls.Count(item => item == "vocabulary"));
        Assert.Equal(1, ai.Calls.Count(item => item == "content"));
        Assert.Single(store.Items<StoryVocabulary>());
        Assert.Equal(GenerationJobOperation.GenerateQuiz, PendingJob(store).Operation);
    }

    [Theory]
    [InlineData("  Cáo nhỏ đã chia bánh. ", "Cáo nhỏ đã chia bánh.")]
    [InlineData(null, "")] // AI không viết: lưu trống để bước duyệt chặn lại, không lẫn với truyện cũ (null)
    public async Task Generated_story_saves_the_lesson_message(string? fromAi, string expected)
    {
        var store = Seed();
        var ai = new FakeAIClient { LessonMessage = fromAi };
        var service = new ContentGenerationService(store, ai, new PassingQualityEvaluator(), new FakeFailureFinalizer(store), new RecordingHandoffService(store), new ContentGenerationOptions());

        Assert.True(await service.ProcessNextAsync());

        Assert.Equal(expected, store.Items<StoryVersion>().Single(v => v.IsCurrent).LessonMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lesson_approved_with_the_outline_is_sent_to_ai_and_never_replaced(bool refined)
    {
        const string approved = "Chia sẻ với bạn làm cả hai cùng vui.";
        var store = Seed();
        store.Items<StoryVersion>().Single().Lesson = approved;
        var ai = new FakeAIClient(); // AI trả bài học khác: "Biết chia sẻ"
        IContentQualityEvaluator quality = refined ? new FailOnceQualityEvaluator() : new PassingQualityEvaluator();
        var service = new ContentGenerationService(store, ai, quality, new FakeFailureFinalizer(store), new RecordingHandoffService(store), new ContentGenerationOptions());

        Assert.True(await service.ProcessNextAsync());

        Assert.Equal(approved, ai.LastContentRequest!.StoryParameters.Lesson);
        if (refined) Assert.Equal(approved, ai.LastRefinement!.Story.Lesson);
        Assert.All(store.Items<StoryVersion>(), version => Assert.Equal(approved, version.Lesson));
        Assert.Equal(approved, store.Items<Story>().Single().MoralLesson);
    }

    [Theory]
    [InlineData(false, " Chiếc còi gỗ trong vườn ", "Chiếc còi gỗ trong vườn")]
    [InlineData(true, "Chiếc còi gỗ trong vườn", "Chiếc còi gỗ trong vườn")]
    [InlineData(false, " ", "Tình bạn")] // Dàn ý cũ chưa có tên: dùng tên AI đặt, không lưu truyện không tên
    public async Task Title_approved_with_the_outline_is_never_replaced(bool refined, string approved, string expected)
    {
        var store = Seed();
        var outline = store.Items<StoryVersion>().Single();
        outline.Title = approved;
        var ai = new FakeAIClient(); // AI trả tên khác: "Tình bạn"
        IContentQualityEvaluator quality = refined ? new FailOnceQualityEvaluator() : new PassingQualityEvaluator();
        var service = new ContentGenerationService(store, ai, quality, new FakeFailureFinalizer(store), new RecordingHandoffService(store), new ContentGenerationOptions());

        Assert.True(await service.ProcessNextAsync());

        if (refined) Assert.Equal(expected, ai.LastRefinement!.Story.Title);
        Assert.All(store.Items<StoryVersion>().Where(v => v.Id != outline.Id), version => Assert.Equal(expected, version.Title));
        Assert.NotSame(outline, store.Items<StoryVersion>().Single(v => v.IsCurrent));
        Assert.Equal(expected, store.Items<Story>().Single().Title);
    }

    [Fact]
    public async Task Refinable_content_creates_new_immutable_version_before_stable_promotion()
    {
        var store = Seed();
        var ai = new FakeAIClient();
        var service = new ContentGenerationService(store, ai, new FailOnceQualityEvaluator(), new FakeFailureFinalizer(store), new RecordingHandoffService(store), new ContentGenerationOptions());

        Assert.True(await service.ProcessNextAsync());

        var versions = store.Items<StoryVersion>().OrderBy(item => item.VersionNo).ToArray();
        Assert.Equal(3, versions.Length);
        Assert.Null(versions[0].Content);
        Assert.False(versions[1].IsCurrent);
        Assert.Equal(VersionEditType.Initial, versions[1].EditType);
        Assert.True(versions[2].IsCurrent);
        Assert.Equal(VersionEditType.AiRefined, versions[2].EditType);
        // Bản đầu trượt cổng độ dễ đọc nên chắc chắn phải viết lại: không gọi AI chấm an toàn cho bản đó.
        Assert.Equal(new[] { "content", "refine", "safety" }, ai.Calls);
    }

    [Fact]
    public async Task Last_draft_is_still_safety_checked_when_quality_never_passes()
    {
        var store = Seed();
        var ai = new FakeAIClient();
        var service = new ContentGenerationService(store, ai, new AlwaysFailReadabilityQualityEvaluator(),
            new FakeFailureFinalizer(store), new RecordingHandoffService(store),
            new ContentGenerationOptions { MaxContentRefinementAttempts = 2 });

        Assert.True(await service.ProcessNextAsync());

        // Hai bản đầu chắc chắn bị viết lại nên bỏ qua chấm an toàn; bản cuối (hết lượt viết lại) vẫn được chấm.
        Assert.Equal(new[] { "content", "refine", "refine", "safety" }, ai.Calls);
        Assert.Equal("CONTENT_QUALITY_NOT_MET", (await service.GetProgressAsync(1, 1)).LastErrorCode);
    }

    [Fact]
    public async Task Reclaimed_job_resumes_persisted_candidate_without_generating_duplicate()
    {
        var store = Seed();
        var job = store.Items<StoryGenerationJob>().Single();
        job.Status = GenerationJobStatus.Processing;
        job.Stage = JobStage.ContentGenerating;
        job.LeaseExpiresAt = DateTime.UtcNow.AddMinutes(-1);
        job.AttemptNo = 1;
        job.StoryVersionId = 2;
        store.Seed(new StoryVersion
        {
            Id = 2,
            StoryId = 1,
            VersionNo = 2,
            EditType = VersionEditType.Initial,
            Title = "Tình bạn",
            OutlineOpening = "Lan gặp Minh",
            OutlineDevelopment = "Hai bạn giúp nhau",
            OutlineEnding = "Hai bạn biết chia sẻ",
            Content = "Lan và Minh cùng chia sẻ một quyển sách.",
            Lesson = "Biết chia sẻ",
            IsCurrent = false
        });
        var ai = new FakeAIClient();

        Assert.True(await Service(store, ai).ProcessNextAsync());

        Assert.Equal(["safety"], ai.Calls);
        Assert.Equal(2, store.Items<StoryVersion>().Count);
        Assert.True(store.Items<StoryVersion>().Single(item => item.Id == 2).IsCurrent);
        Assert.Equal(GenerationJobOperation.GenerateVocabulary, PendingJob(store).Operation);
    }

    [Theory]
    [InlineData(GenerationFailureSource.System, "system")]
    [InlineData(GenerationFailureSource.User, "user")]
    public async Task Blocked_content_records_attributed_source_and_never_becomes_current(GenerationFailureSource source, string expected)
    {
        var store = Seed();
        var attributor = new Moq.Mock<IBlockedContentAttributor>();
        attributor.Setup(x => x.AttributeAsync(Moq.It.IsAny<StoryGenerationJob>(), "CONTENT_SAFETY_BLOCKED",
                Moq.It.IsAny<IReadOnlyList<string>>(), Moq.It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult(new GenerationFailure("CONTENT_SAFETY_BLOCKED", source, [])));
        var service = new ContentGenerationService(store, new FakeAIClient(blockSafety: true), new PassingQualityEvaluator(),
            new FakeFailureFinalizer(store), new RecordingHandoffService(store), new ContentGenerationOptions(), attributor: attributor.Object);

        Assert.True(await service.ProcessNextAsync());

        Assert.Equal(source, store.Items<StoryGenerationJob>().Single().FailureSource);
        var progress = await service.GetProgressAsync(1, 1);
        Assert.Equal(("CONTENT_SAFETY_BLOCKED", expected), (progress.LastErrorCode, progress.LastErrorSource));
        Assert.DoesNotContain(store.Items<StoryVersion>(), version => version.IsCurrent && version.Content != null);
        // Job cũ chưa có nguồn lỗi.
        store.Items<StoryGenerationJob>().Single().FailureSource = null;
        Assert.Equal("unknown", (await service.GetProgressAsync(1, 1)).LastErrorSource);
    }

    [Fact]
    public async Task Semantic_hard_safety_rejection_stops_before_vocabulary()
    {
        var store = Seed();
        var ai = new FakeAIClient(blockSafety: true);

        Assert.True(await Service(store, ai).ProcessNextAsync());

        var job = store.Items<StoryGenerationJob>().Single();
        Assert.Equal(GenerationJobStatus.Failed, job.Status);
        Assert.Equal("CONTENT_SAFETY_BLOCKED", job.ErrorCode);
        Assert.DoesNotContain(store.Items<StoryGenerationJob>(), item => item.Operation == GenerationJobOperation.GenerateVocabulary);
        Assert.False(store.Items<StoryVersion>().Single(item => item.Content is not null).IsCurrent);
    }

    [Fact]
    public async Task Safety_score_below_profile_threshold_stops_before_vocabulary()
    {
        var store = Seed(safetyScoreThreshold: 90m);
        var ai = new FakeAIClient(safetyScore: 75d);

        Assert.True(await Service(store, ai).ProcessNextAsync());

        var job = store.Items<StoryGenerationJob>().Single();
        Assert.Equal(GenerationJobStatus.Failed, job.Status);
        Assert.Equal("CONTENT_SAFETY_SCORE_NOT_MET", job.ErrorCode);
        Assert.DoesNotContain(store.Items<StoryGenerationJob>(), item => item.Operation == GenerationJobOperation.GenerateVocabulary);
    }

    [Fact]
    public async Task Failed_content_progress_returns_specific_quality_gate_details()
    {
        var store = Seed();
        var client = new FakeAIClient();
        var service = new ContentGenerationService(
            store,
            client,
            new AlwaysFailReadabilityQualityEvaluator(),
            new FakeFailureFinalizer(store),
            new RecordingHandoffService(store),
            new ContentGenerationOptions { MaxContentRefinementAttempts = 2 });

        Assert.True(await service.ProcessNextAsync());

        var progress = await service.GetProgressAsync(1, 1);
        Assert.Equal("failed_content", progress.CurrentStep);
        Assert.Equal("failed", progress.Content);
        Assert.Equal("CONTENT_QUALITY_NOT_MET", progress.LastErrorCode);
        Assert.NotNull(progress.QualityFailure);
        Assert.Equal(2, progress.QualityFailure.RefinementAttempts);
        Assert.Equal(2, progress.RefinementAttempts);
        Assert.NotNull(progress.LastMeasuredWordCount);
        Assert.NotNull(client.LastRefinement?.Feedback);
        Assert.Contains("CONTENT_READABILITY_NOT_MET", client.LastRefinement.Feedback.FailedGateCodes);
        Assert.Equal(65.11m, client.LastRefinement.Feedback.Readability!.Ease);
        Assert.Equal(70m, progress.QualityFailure.Readability!.Limits.MinimumEaseScore);
        Assert.Equal(8, progress.QualityFailure.Readability.SentenceTarget);
        Assert.Equal(new[] { "ease" }, progress.QualityFailure.Readability.FailedMetrics);
        Assert.Equal(14m, client.LastRefinement.Constraints.Readability!.MaximumAverageWordsPerSentence);
        var gate = Assert.Single(progress.QualityFailure.FailedGates);
        Assert.Equal("readability", gate.Gate);
        Assert.Equal("CONTENT_READABILITY_NOT_MET", gate.ReasonCode);
        Assert.Equal("Câu quá dài.", Assert.Single(gate.Violations));
    }

    [Fact]
    public async Task Retry_failed_content_generation_queues_new_job_and_preserves_failure_history()
    {
        var store = Seed();
        var failed = store.Items<StoryGenerationJob>().Single();
        failed.Status = GenerationJobStatus.Failed;
        failed.Stage = JobStage.ContentFailed;
        failed.ErrorCode = "GEMINI_API_ERROR";
        failed.CompletedAt = DateTime.UtcNow;
        var service = Service(store, new FakeAIClient());

        var progress = await service.RetryAsync(1, 1, new RetryContentGenerationRequestDto
        {
            RetryKey = "retry-content-0001"
        });

        var jobs = store.Items<StoryGenerationJob>().OrderBy(item => item.Id).ToArray();
        Assert.Equal(2, jobs.Length);
        Assert.Equal(GenerationJobStatus.Failed, jobs[0].Status);
        Assert.Equal("GEMINI_API_ERROR", jobs[0].ErrorCode);
        Assert.Equal(GenerationJobStatus.Pending, jobs[1].Status);
        Assert.Equal(JobStage.ContentPending, jobs[1].Stage);
        Assert.Equal(1, jobs[1].GenerationRequestId);
        Assert.Equal(1, jobs[1].BaseStoryVersionId);
        Assert.Equal("retry-content-0001", jobs[1].OperationKey);
        Assert.Equal("pending_content", progress.CurrentStep);
        Assert.Equal("pending", progress.Content);
        Assert.Null(progress.LastErrorCode);
    }

    [Fact]
    public async Task Retry_content_generation_is_idempotent_for_same_retry_key()
    {
        var store = Seed();
        var failed = store.Items<StoryGenerationJob>().Single();
        failed.Status = GenerationJobStatus.Failed;
        failed.ErrorCode = "GEMINI_API_ERROR";
        var service = Service(store, new FakeAIClient());
        var request = new RetryContentGenerationRequestDto { RetryKey = "retry-content-0001" };

        await service.RetryAsync(1, 1, request);
        await service.RetryAsync(1, 1, request);

        Assert.Equal(2, store.Items<StoryGenerationJob>().Count);
        Assert.Single(store.Items<StoryGenerationJob>(), item =>
            item.Status == GenerationJobStatus.Pending && item.OperationKey == request.RetryKey);
    }

    [Fact]
    public async Task Retry_quality_failed_content_creates_new_candidate_without_reusing_failed_version()
    {
        var store = Seed();
        var failingService = new ContentGenerationService(
            store, new FakeAIClient(), new AlwaysFailReadabilityQualityEvaluator(),
            new FakeFailureFinalizer(store), new RecordingHandoffService(store),
            new ContentGenerationOptions { MaxContentRefinementAttempts = 2 });
        Assert.True(await failingService.ProcessNextAsync());
        var failed = store.Items<StoryGenerationJob>().Single();
        Assert.Equal(GenerationJobStatus.Failed, failed.Status);
        var failedVersionId = failed.StoryVersionId;
        Assert.NotNull(failedVersionId);

        var service = Service(store, new FakeAIClient());
        var request = new RetryContentGenerationRequestDto { RetryKey = "retry-quality-0001" };
        await service.RetryAsync(1, 1, request);
        await service.RetryAsync(1, 1, request);
        var retry = Assert.Single(store.Items<StoryGenerationJob>(), item => item.OperationKey == request.RetryKey);
        Assert.Null(retry.StoryVersionId);
        Assert.Equal(1, retry.BaseStoryVersionId);
        Assert.Equal(failedVersionId, failed.StoryVersionId);

        Assert.True(await service.ProcessNextAsync());
        Assert.Equal(GenerationJobStatus.Completed, retry.Status);
        Assert.NotNull(retry.StoryVersionId);
        Assert.NotEqual(failedVersionId, retry.StoryVersionId);
        Assert.Equal(GenerationJobStatus.Failed, failed.Status);
        Assert.Equal(GenerationJobOperation.GenerateVocabulary, PendingJob(store).Operation);
    }

    [Fact]
    public async Task Quiz_true_false_vietnamese_answers_are_normalized_to_boolean_strings()
    {
        var store = Seed();
        var ai = new VietnameseTrueFalseAIClient();
        var service = Service(store, ai);

        Assert.True(await service.ProcessNextAsync()); // Content
        Assert.True(await service.ProcessNextAsync()); // Vocabulary
        Assert.True(await service.ProcessNextAsync()); // Quiz

        var quizzes = store.Items<QuizItem>().Where(q => q.Type == QuizType.TrueFalse).ToList();
        Assert.Single(quizzes);
        Assert.Equal("true", quizzes[0].CorrectAnswer);
    }

    private static readonly ListeningInteractionType[] AllListeningTypes =
    [
        ListeningInteractionType.Checkpoint, ListeningInteractionType.RolePlay, ListeningInteractionType.CharacterLetter,
        ListeningInteractionType.PicturePrediction, ListeningInteractionType.WhoSaidIt,
        ListeningInteractionType.PictureSearch, ListeningInteractionType.TrueFalse, ListeningInteractionType.SentenceBuilder,
        ListeningInteractionType.FollowAction, ListeningInteractionType.EventOrdering,
        ListeningInteractionType.AlternateReading, ListeningInteractionType.InferenceQuestion, ListeningInteractionType.SceneTitle,
        ListeningInteractionType.ThoughtBubble, ListeningInteractionType.CauseEffect
    ];

    private static IEnumerable<ListeningInteractionType> PendingListening(FakeUnitOfWork store) =>
        store.Items<StoryGenerationJob>().Where(x => x.Status == GenerationJobStatus.Pending).Select(x => x.ListeningInteractionType!.Value);

    /// <summary>Giữ mọi lượt sinh tương tác cho tới khi test thả, để nhiều job thật sự chạy chồng nhau.</summary>
    private sealed class HeldListeningAIClient : FakeAIClient
    {
        private readonly Dictionary<string, TaskCompletionSource> _held = [];
        public IReadOnlyCollection<string> Running => _held.Keys;
        public void Release(ListeningInteractionType type) { Assert.True(_held.Remove(type.ToString(), out var gate)); gate.SetResult(); }
        public override async Task<GenerateListeningInteractionResponse> GenerateListeningInteractionAsync(
            GenerateListeningInteractionRequest request, CancellationToken cancellationToken = default)
        {
            var gate = _held[request.InteractionType] = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await gate.Task;
            return await base.GenerateListeningInteractionAsync(request, cancellationToken);
        }
    }

    private static FakeUnitOfWork SeedAge6Listening(bool holdsSlot = false)
    {
        var store = SeedListening();
        var story = store.Items<Story>().Single();
        story.ListeningTargetAge = 6;
        if (holdsSlot) story.AiActivityMode = AiActivityMode.FullCreation;
        var first = store.Items<StoryGenerationJob>().Single();
        string Key(ListeningInteractionType type) => $"p3:1:{first.StoryVersionId}:listening:a6:{type}";
        first.OperationKey = Key(ListeningInteractionType.Checkpoint);
        foreach (var type in AllListeningTypes.Skip(1).Take(4))
            store.Seed(new StoryGenerationJob
            {
                Id = 100 + (int)type, StoryId = first.StoryId, StoryVersionId = first.StoryVersionId, BaseStoryVersionId = first.StoryVersionId,
                GenerationRequestId = first.GenerationRequestId, RequestedByUserId = first.RequestedByUserId,
                Operation = GenerationJobOperation.GenerateListeningInteraction, ListeningInteractionType = type, OperationKey = Key(type),
                Stage = JobStage.ContentArtifactPending, Status = GenerationJobStatus.Pending, MaxAttempts = 3
            });
        return store;
    }

    private static ContentGenerationService ParallelService(FakeUnitOfWork store, IAIStoryGenerationClient ai, int perStory) =>
        new(store, ai, new PassingQualityEvaluator(), new FakeFailureFinalizer(store), new RecordingHandoffService(store),
            new ContentGenerationOptions { ListeningConcurrencyPerStory = perStory });

    [Fact]
    public async Task Listening_types_overlap_up_to_the_story_limit_and_whichever_ends_last_opens_review()
    {
        var store = SeedAge6Listening();
        var ai = new HeldListeningAIClient();
        Task<bool> Start() => ParallelService(store, ai, perStory: 4).ProcessNextAsync();

        Task<bool>[] running = [Start(), Start(), Start(), Start()];
        Assert.Equal(AllListeningTypes.Take(4).Select(x => x.ToString()), ai.Running);
        Assert.False(await Start()); // hết chỗ của truyện này
        Assert.Single(PendingListening(store));
        Assert.Equal("generating_listening", (await ParallelService(store, ai, 4).GetProgressAsync(1, 1)).CurrentStep);
        Assert.Equal("processing", (await ParallelService(store, ai, 4).GetProgressAsync(1, 1)).Listening);

        // Xong ngược thứ tự kế hoạch.
        ai.Release(ListeningInteractionType.PicturePrediction);
        Assert.True(await running[3]);
        var last = Start();
        ai.Release(ListeningInteractionType.WhoSaidIt);
        Assert.True(await last);
        ai.Release(ListeningInteractionType.CharacterLetter);
        Assert.True(await running[2]);
        ai.Release(ListeningInteractionType.RolePlay);
        Assert.True(await running[1]);
        Assert.Equal(StoryStatus.OutlineReview, store.Items<Story>().Single().Status);

        ai.Release(ListeningInteractionType.Checkpoint);
        Assert.True(await running[0]);

        Assert.Equal(StoryStatus.ContentReview, store.Items<Story>().Single().Status);
        Assert.All(store.Items<StoryGenerationJob>(), x => Assert.Equal(GenerationJobStatus.Completed, x.Status));
        Assert.Equal(5, store.Items<ListeningInteraction>().Count);
        Assert.Equal(5, store.Items<ListeningInteraction>().Select(x => x.AnchorOffset).Distinct().Count());
        Assert.True((await ParallelService(store, ai, 4).GetProgressAsync(1, 1)).IsComplete);
    }

    [Fact]
    public async Task Full_listening_limit_of_one_story_does_not_block_another_story()
    {
        var store = SeedAge6Listening();
        var ai = new HeldListeningAIClient();
        var running = ParallelService(store, ai, perStory: 1).ProcessNextAsync();
        store.Seed(new StoryGenerationJob { Id = 900, StoryId = 2, Operation = GenerationJobOperation.GenerateListeningInteraction,
            ListeningInteractionType = ListeningInteractionType.Checkpoint, Status = GenerationJobStatus.Pending, MaxAttempts = 3 });

        Assert.True(await ParallelService(store, ai, perStory: 1).ProcessNextAsync());

        Assert.Equal(1, store.Items<StoryGenerationJob>().Single(x => x.Id == 900).AttemptNo);
        Assert.Equal(4, PendingListening(store).Count());
        ai.Release(ListeningInteractionType.Checkpoint);
        Assert.True(await running);
    }

    [Fact]
    public async Task Listening_type_the_ai_cannot_write_is_left_out_and_the_story_still_reaches_review()
    {
        var store = SeedAge6Listening();
        var ai = new FakeAIClient
        {
            Listening = request => request.InteractionType == nameof(ListeningInteractionType.Checkpoint)
                ? CheckpointOnLastBlock() : ListeningTestStory.Age6AiResponse(Enum.Parse<ListeningInteractionType>(request.InteractionType))
        };
        var service = ParallelService(store, ai, perStory: 4);

        while (await service.ProcessNextAsync()) { }

        Assert.All(store.Items<StoryGenerationJob>(), x => Assert.Equal(GenerationJobStatus.Completed, x.Status));
        Assert.Equal(StoryStatus.ContentReview, store.Items<Story>().Single().Status);
        Assert.Equal(4, store.Items<ListeningInteraction>().Count);
        // Vẫn thử đủ số lần trước khi bỏ, và người duyệt thấy loại đã bỏ để khôi phục nếu muốn.
        Assert.Equal(new ContentGenerationOptions().ArtifactMaxAttempts,
            ai.ListeningRequests.Count(x => x.InteractionType == nameof(ListeningInteractionType.Checkpoint)));
        var skip = Assert.Single(await StoryPlatform.Application.Features.ListeningInteractions.Services.ListeningSkips.LoadReviewAsync(store, 1, default));
        Assert.Equal((6, ListeningInteractionType.Checkpoint), (skip.Age, skip.Type));
        Assert.Empty(skip.InteractionIds);
        Assert.True(skip.BySystem);
        var progress = await service.GetProgressAsync(1, 1);
        Assert.True(progress.IsComplete);
        Assert.Null(progress.LastErrorCode);
    }

    [Fact]
    public async Task Listening_never_leaves_out_the_last_type_of_an_age()
    {
        var store = SeedAge6Listening();
        var service = ParallelService(store, new FakeAIClient { Listening = _ => CheckpointOnLastBlock() }, perStory: 4);

        while (await service.ProcessNextAsync()) { }

        Assert.Single(store.Items<StoryGenerationJob>(), x => x.Status == GenerationJobStatus.Failed);
        Assert.NotEqual(StoryStatus.ContentReview, store.Items<Story>().Single().Status);
        Assert.EndsWith("_VALIDATION_FAILED", (await service.GetProgressAsync(1, 1)).LastErrorCode);
    }

    [Fact]
    public async Task One_listening_type_stopped_by_the_provider_lets_the_others_finish_but_never_opens_review_and_frees_the_account_slot()
    {
        var store = SeedAge6Listening(holdsSlot: true);
        var ai = new FakeAIClient
        {
            Listening = request => request.InteractionType == nameof(ListeningInteractionType.Checkpoint)
                ? throw new AIServiceRequestException(403, "AI_PROVIDER_ACCESS_DENIED", "fixture")
                : ListeningTestStory.Age6AiResponse(Enum.Parse<ListeningInteractionType>(request.InteractionType))
        };
        var service = ParallelService(store, ai, perStory: 4);

        for (var i = 0; i < 4; i++) Assert.True(await service.ProcessNextAsync());
        Assert.Equal(AiActivityMode.FullCreation, store.Items<Story>().Single().AiActivityMode);
        Assert.True(await service.ProcessNextAsync());
        Assert.False(await service.ProcessNextAsync());

        var story = store.Items<Story>().Single();
        Assert.Equal(StoryStatus.OutlineReview, story.Status);
        Assert.Equal(AiActivityMode.None, story.AiActivityMode);
        Assert.Equal(4, store.Items<ListeningInteraction>().Count);
        var progress = await service.GetProgressAsync(1, 1);
        Assert.Equal("failed_listening", progress.CurrentStep);
        Assert.Equal("failed", progress.Listening);
        Assert.Equal("AI_PROVIDER_ACCESS_DENIED", progress.LastErrorCode);
        Assert.Empty(await StoryPlatform.Application.Features.ListeningInteractions.Services.ListeningSkips.LoadReviewAsync(store, 1, default));
    }

    [Fact]
    public async Task Losing_a_claim_to_another_worker_moves_on_to_the_next_job()
    {
        var store = SeedAge6Listening();
        var first = store.Items<StoryGenerationJob>().First();
        store.OnLocked = () =>
        {
            store.OnLocked = null;
            store.ReplaceJob(first.Id, job => { job.Status = GenerationJobStatus.Processing; job.ConcurrencyToken = "other-worker"; job.LeaseExpiresAt = DateTime.UtcNow.AddMinutes(4); });
        };
        var ai = new FakeAIClient();

        Assert.True(await ParallelService(store, ai, perStory: 4).ProcessNextAsync());

        Assert.Equal(["listening:RolePlay"], ai.Calls);
        Assert.Equal("other-worker", store.Items<StoryGenerationJob>().Single(x => x.Id == first.Id).ConcurrencyToken);
    }

    private sealed class HeldModerationProvider(decimal risk = 0, Exception? error = null) : StoryPlatform.Application.Features.Moderation.IModelModerationProvider
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SafetyStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool WaitForCancellation { get; init; }
        public bool Cancelled { get; private set; }
        public string Name => "test-only";
        public async Task<StoryPlatform.Application.Features.Moderation.ModelModerationResult> EvaluateAsync(
            StoryPlatform.Application.Features.Moderation.GrayZoneScan scan, CancellationToken ct)
        {
            Started.TrySetResult();
            if (WaitForCancellation)
                try { await Task.Delay(TimeSpan.FromSeconds(10), ct); }
                catch (OperationCanceledException) { Cancelled = true; throw; }
            await SafetyStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            if (error is not null) throw error;
            var target = scan.Parts.First(x => x.Kind == "paragraph");
            return new(risk, "test-model", [new(target.Kind, target.Name, "violence", "fixture")]) { RubricVersion = scan.RubricVersion };
        }
    }

    private sealed class OverlappingSafetyAIClient(HeldModerationProvider provider, bool unsafeDraft = false, bool fails = false)
        : FakeAIClient(blockSafety: unsafeDraft)
    {
        public override async Task<EvaluateContentSafetyResponse> EvaluateContentSafetyAsync(
            EvaluateContentSafetyRequest request, CancellationToken cancellationToken = default)
        {
            provider.SafetyStarted.TrySetResult();
            await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken); // chạy lần lượt thì hết giờ ở đây
            if (fails) throw new AIServiceRequestException(503, "AI_PROVIDER_ERROR", "fixture");
            return await base.EvaluateContentSafetyAsync(request, cancellationToken);
        }
    }

    private static ContentGenerationService ModeratedService(FakeUnitOfWork store, FakeAIClient ai, HeldModerationProvider provider) =>
        new(store, ai, new PassingQualityEvaluator(), new FakeFailureFinalizer(store), new RecordingHandoffService(store),
            new ContentGenerationOptions { MaxContentRefinementAttempts = 0 },
            moderation: new StoryPlatform.Application.Features.Moderation.GrayZoneEvaluator(new()
            { Provider = "test-only", WarningThreshold = 30, BlockThreshold = 70, MaximumRiskScore = 100 }, [provider], Features.Moderation.RubricTestData.Source()),
            grayZone: new StoryPlatform.Application.Features.Moderation.Services.GrayZoneWorkflowService(store,
                new Moq.Mock<StoryPlatform.Application.Features.AuditLogs.Interfaces.IAuditLogWriter>().Object));

    [Theory]
    [InlineData(0, true)]
    [InlineData(90, false)]
    public async Task Safety_and_gray_zone_checks_overlap_and_both_must_pass(int risk, bool promoted)
    {
        var store = Seed();
        var provider = new HeldModerationProvider(risk);

        Assert.True(await ModeratedService(store, new OverlappingSafetyAIClient(provider), provider).ProcessNextAsync());

        var job = store.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateContent);
        Assert.Equal(promoted ? null : "MODERATION_HARD_BLOCK", job.ErrorCode);
        Assert.Equal(promoted, store.Items<StoryVersion>().Any(x => x.IsCurrent && x.Content != null));
    }

    [Theory]
    [InlineData(true, false, "CONTENT_SAFETY_BLOCKED")]
    [InlineData(false, true, null)]
    public async Task Failed_safety_check_cancels_gray_zone_and_decides_the_error(bool unsafeDraft, bool safetyFails, string? expected)
    {
        var store = Seed();
        var provider = new HeldModerationProvider { WaitForCancellation = true };

        Assert.True(await ModeratedService(store, new OverlappingSafetyAIClient(provider, unsafeDraft, safetyFails), provider).ProcessNextAsync());

        Assert.True(provider.Cancelled);
        var job = store.Items<StoryGenerationJob>().Single();
        Assert.Equal(GenerationJobStatus.Failed, job.Status);
        if (expected is not null) Assert.Equal(expected, job.ErrorCode);
        Assert.DoesNotContain(store.Items<StoryVersion>(), x => x.IsCurrent && x.Content != null);
        Assert.False(store.Items<Story>().Single().EverGrayZone);
    }

    [Fact]
    public async Task Gray_zone_error_still_stops_a_draft_that_passed_safety()
    {
        var store = Seed();
        var provider = new HeldModerationProvider(error: new InvalidOperationException("MODERATION_RESPONSE_INVALID"));

        Assert.True(await ModeratedService(store, new OverlappingSafetyAIClient(provider), provider).ProcessNextAsync());

        Assert.Equal(GenerationJobStatus.Failed, store.Items<StoryGenerationJob>().Single().Status);
        Assert.DoesNotContain(store.Items<StoryVersion>(), x => x.IsCurrent && x.Content != null);
    }

    private static StoryGenerationJob PendingJob(FakeUnitOfWork store) =>
        store.Items<StoryGenerationJob>().Single(item => item.Status == GenerationJobStatus.Pending);

    private sealed class GrayTestProvider : StoryPlatform.Application.Features.Moderation.IModelModerationProvider
    {
        public string Name => "test-only";
        public Task<StoryPlatform.Application.Features.Moderation.ModelModerationResult> EvaluateAsync(
            StoryPlatform.Application.Features.Moderation.GrayZoneScan scan, CancellationToken ct)
        {
            var target = scan.Parts.First(x => x.Kind == "paragraph");
            return Task.FromResult(new StoryPlatform.Application.Features.Moderation.ModelModerationResult(50, "test-model",
                [new(target.Kind, target.Name, "context", "Needs context review")])
            { RubricVersion = scan.RubricVersion });
        }
    }

    [Fact]
    public async Task GrayZone_ParentContinuesWithoutModerationQueueAndSavesFindings()
    {
        var store = Seed(); var ai = new FakeAIClient(); var handoff = new RecordingHandoffService(store);
        var evaluator = new StoryPlatform.Application.Features.Moderation.GrayZoneEvaluator(new()
        { Provider = "test-only", WarningThreshold = 30, BlockThreshold = 70, MaximumRiskScore = 100 }, [new GrayTestProvider()], Features.Moderation.RubricTestData.Source());
        var workflow = new StoryPlatform.Application.Features.Moderation.Services.GrayZoneWorkflowService(store,
            new Moq.Mock<StoryPlatform.Application.Features.AuditLogs.Interfaces.IAuditLogWriter>().Object);
        var service = new ContentGenerationService(store, ai, new PassingQualityEvaluator(), new FakeFailureFinalizer(store),
            handoff, new(), moderation: evaluator, grayZone: workflow);
        Assert.True(await service.ProcessNextAsync());
        Assert.Empty(store.Items<ModerationItem>());
        var contentJob = store.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateContent);
        Assert.Equal(GenerationJobStatus.Completed, contentJob.Status);
        Assert.Single(ai.Calls, x => x == "content");
        Assert.Single(handoff.Calls);
        var story = store.Items<Story>().Single();
        Assert.True(story.EverGrayZone);
        var current = store.Items<StoryVersion>().Single(x => x.IsCurrent);
        Assert.Equal(ModerationZone.GrayZone, current.Moderation.ModerationZone);
        var assessment = StoryPlatform.Application.Features.Moderation.Services.GrayZoneWorkflowService.ReadAssessment(current);
        Assert.NotNull(assessment);
        Assert.Single(assessment!.Findings);
        Assert.False(await StoryPlatform.Application.Features.Moderation.GrayZoneGate.IsBlockedAsync(store, story, current, default));
        var progress = await service.GetProgressAsync(1, 1);
        Assert.False(progress.WaitingForModeration);
    }

    [Fact]
    public async Task GrayZone_RefinesQualityAndCompletesFinalCandidateWithoutModerationItem()
    {
        var store = Seed(); var ai = new FakeAIClient();
        var evaluator = new StoryPlatform.Application.Features.Moderation.GrayZoneEvaluator(new()
        { Provider = "test-only", WarningThreshold = 30, BlockThreshold = 70, MaximumRiskScore = 100 }, [new GrayTestProvider()], Features.Moderation.RubricTestData.Source());
        var workflow = new StoryPlatform.Application.Features.Moderation.Services.GrayZoneWorkflowService(store,
            new Moq.Mock<StoryPlatform.Application.Features.AuditLogs.Interfaces.IAuditLogWriter>().Object);
        var service = new ContentGenerationService(store, ai, new FailOnceQualityEvaluator(), new FakeFailureFinalizer(store),
            new RecordingHandoffService(store), new(), moderation: evaluator, grayZone: workflow);
        await service.ProcessNextAsync();
        Assert.Contains("refine", ai.Calls);
        Assert.Empty(store.Items<ModerationItem>());
        var contentJob = store.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateContent);
        Assert.Equal(GenerationJobStatus.Completed, contentJob.Status);
        var current = store.Items<StoryVersion>().Single(x => x.IsCurrent);
        Assert.Equal(ModerationZone.GrayZone, current.Moderation.ModerationZone);
        Assert.True(store.Items<Story>().Single().EverGrayZone);
    }

    private sealed class HardBlockTestProvider : StoryPlatform.Application.Features.Moderation.IModelModerationProvider
    {
        public string Name => "test-only";
        public Task<StoryPlatform.Application.Features.Moderation.ModelModerationResult> EvaluateAsync(
            StoryPlatform.Application.Features.Moderation.GrayZoneScan scan, CancellationToken ct)
        {
            var target = scan.Parts.First(x => x.Kind == "paragraph");
            return Task.FromResult(new StoryPlatform.Application.Features.Moderation.ModelModerationResult(90, "test-model",
                [new(target.Kind, target.Name, "violence", "Unsafe content")])
            { RubricVersion = scan.RubricVersion });
        }
    }

    [Fact]
    public async Task HardBlock_ParentStillBlocksAndDoesNotPromote()
    {
        var store = Seed(); var ai = new FakeAIClient(); var handoff = new RecordingHandoffService(store);
        var evaluator = new StoryPlatform.Application.Features.Moderation.GrayZoneEvaluator(new()
        { Provider = "test-only", WarningThreshold = 30, BlockThreshold = 70, MaximumRiskScore = 100 }, [new HardBlockTestProvider()], Features.Moderation.RubricTestData.Source());
        var workflow = new StoryPlatform.Application.Features.Moderation.Services.GrayZoneWorkflowService(store,
            new Moq.Mock<StoryPlatform.Application.Features.AuditLogs.Interfaces.IAuditLogWriter>().Object);
        var finalizer = new FakeFailureFinalizer(store);
        var service = new ContentGenerationService(store, ai, new PassingQualityEvaluator(), finalizer,
            handoff, new ContentGenerationOptions { MaxContentRefinementAttempts = 0 }, moderation: evaluator, grayZone: workflow);
        Assert.True(await service.ProcessNextAsync());
        Assert.Empty(handoff.Calls);
        Assert.Equal(GenerationJobStatus.Failed, store.Items<StoryGenerationJob>().Single().Status);
        Assert.Equal("MODERATION_HARD_BLOCK", store.Items<StoryGenerationJob>().Single().ErrorCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Exhausted_refinement_with_gray_zone_block_attributes_the_violation(bool alsoFailsReadability)
    {
        var store = Seed();
        var attributor = new RecordingAttributor();
        var evaluator = new StoryPlatform.Application.Features.Moderation.GrayZoneEvaluator(new()
        { Provider = "test-only", WarningThreshold = 30, BlockThreshold = 70, MaximumRiskScore = 100 }, [new HardBlockTestProvider()], Features.Moderation.RubricTestData.Source());
        var workflow = new StoryPlatform.Application.Features.Moderation.Services.GrayZoneWorkflowService(store,
            new Moq.Mock<StoryPlatform.Application.Features.AuditLogs.Interfaces.IAuditLogWriter>().Object);
        IContentQualityEvaluator quality = alsoFailsReadability ? new AlwaysFailReadabilityQualityEvaluator() : new PassingQualityEvaluator();
        var ai = new FakeAIClient();
        var service = new ContentGenerationService(store, ai, quality, new FakeFailureFinalizer(store), new RecordingHandoffService(store),
            new ContentGenerationOptions { MaxContentRefinementAttempts = 1 }, moderation: evaluator, grayZone: workflow, attributor: attributor);

        Assert.True(await service.ProcessNextAsync());

        Assert.Contains("refine", ai.Calls);
        var call = Assert.Single(attributor.Calls);
        Assert.Equal("MODERATION_HARD_BLOCK", call.ErrorCode);
        Assert.Equal(["violence"], call.Categories);
        AssertBlockedByUser(store, "MODERATION_HARD_BLOCK");
    }

    [Theory]
    [InlineData(true, true, 75d, "CONTENT_SAFETY_ALLOWED", "CONTENT_SAFETY_SCORE_NOT_MET")]
    [InlineData(false, true, 95d, "CONTENT_SAFETY_BLOCKED", "CONTENT_SAFETY_BLOCKED")]
    [InlineData(false, true, 95d, "VIOLENT_SCENE", "CONTENT_SAFETY_BLOCKED")]
    [InlineData(false, false, 95d, "VIOLENT_SCENE", "CONTENT_SAFETY_BLOCKED")]
    [InlineData(false, true, 95d, "Có cảnh bạo lực", "CONTENT_SAFETY_BLOCKED")]
    public async Task Unsafe_final_draft_fails_with_attributable_safety_code(
        bool allowed, bool canRefine, double score, string aiReason, string expected)
    {
        var store = Seed(safetyScoreThreshold: 90m);
        var attributor = new RecordingAttributor();
        var ai = new FakeAIClient
        {
            Safety = _ => new EvaluateContentSafetyResponse
            {
                IsAllowed = allowed, CanRefine = canRefine, SafetyScore = score, ReasonCode = aiReason, Violations = ["Chưa an toàn."]
            }
        };

        Assert.True(await AttributedService(store, ai, new PassingQualityEvaluator(), attributor).ProcessNextAsync());

        Assert.Equal(canRefine, ai.Calls.Contains("refine"));
        var call = Assert.Single(attributor.Calls);
        Assert.Equal(expected, call.ErrorCode);
        Assert.Empty(call.Categories);
        AssertBlockedByUser(store, expected);
    }

    [Fact]
    public async Task Exhausted_refinement_of_safe_draft_stays_a_system_quality_failure()
    {
        var store = Seed();
        var attributor = new RecordingAttributor();

        Assert.True(await AttributedService(store, new FakeAIClient(), new AlwaysFailReadabilityQualityEvaluator(), attributor).ProcessNextAsync());

        Assert.Empty(attributor.Calls);
        Assert.Equal("CONTENT_QUALITY_NOT_MET", store.Items<StoryGenerationJob>().Single().ErrorCode);
    }

    [Fact]
    public async Task Unsafe_first_draft_repaired_by_ai_continues_without_attribution()
    {
        var store = Seed();
        var attributor = new RecordingAttributor();
        var ai = new FakeAIClient
        {
            Safety = call => new EvaluateContentSafetyResponse
            {
                IsAllowed = call > 1, CanRefine = true, SafetyScore = 95, Violations = call > 1 ? [] : ["Chưa an toàn."],
                ReasonCode = call > 1 ? "CONTENT_SAFETY_ALLOWED" : "CONTENT_SAFETY_BLOCKED"
            }
        };

        Assert.True(await AttributedService(store, ai, new PassingQualityEvaluator(), attributor).ProcessNextAsync());

        Assert.Empty(attributor.Calls);
        Assert.Contains(store.Items<StoryVersion>(), version => version.IsCurrent && version.Content != null);
    }

    private static ContentGenerationService AttributedService(
        FakeUnitOfWork store, IAIStoryGenerationClient ai, IContentQualityEvaluator quality, IBlockedContentAttributor attributor) =>
        new(store, ai, quality, new FakeFailureFinalizer(store), new RecordingHandoffService(store),
            new ContentGenerationOptions { MaxContentRefinementAttempts = 1 }, attributor: attributor);

    private static void AssertBlockedByUser(FakeUnitOfWork store, string errorCode)
    {
        var job = store.Items<StoryGenerationJob>().Single();
        Assert.Equal((GenerationJobStatus.Failed, errorCode, (GenerationFailureSource?)GenerationFailureSource.User),
            (job.Status, job.ErrorCode, job.FailureSource));
        Assert.DoesNotContain(store.Items<StoryVersion>(), version => version.IsCurrent && version.Content != null);
    }

    private sealed class RecordingAttributor : IBlockedContentAttributor
    {
        public List<(string ErrorCode, IReadOnlyList<string> Categories)> Calls { get; } = [];
        public Task<GenerationFailure> AttributeAsync(
            StoryGenerationJob job, string errorCode, IReadOnlyList<string> blockedCategories, CancellationToken cancellationToken)
        {
            Calls.Add((errorCode, blockedCategories));
            return Task.FromResult(new GenerationFailure(errorCode, GenerationFailureSource.User, blockedCategories));
        }
    }

    private static ContentGenerationService Service(FakeUnitOfWork store, IAIStoryGenerationClient ai) =>
        new(store, ai, new PassingQualityEvaluator(), new FakeFailureFinalizer(store), new RecordingHandoffService(store), new ContentGenerationOptions());

    private static FakeUnitOfWork Seed(decimal? safetyScoreThreshold = null)
    {
        var store = new FakeUnitOfWork();
        store.Seed(new Story { Id = 1, AuthorUserId = 1, ChildProfileId = 1, Source = StorySource.Ai, Status = StoryStatus.OutlineReview });
        store.Seed(new ChildProfile { Id = 1, OwnerUserId = 1, Status = ChildProfileStatus.Active });
        var outline = new StoryVersion
        {
            Id = 1,
            StoryId = 1,
            VersionNo = 1,
            EditType = VersionEditType.Initial,
            Title = "Tình bạn",
            OutlineOpening = "Lan gặp Minh",
            OutlineDevelopment = "Hai bạn giúp nhau",
            OutlineEnding = "Hai bạn biết chia sẻ",
            IsCurrent = true,
            OutlineApprovedByUserId = 1,
            OutlineApprovedAt = DateTime.UtcNow
        };
        store.Seed(outline);
        var input = new AcceptedAIStoryInputSnapshot("Tình bạn", null, "ai_suggested", [], "ai_suggested", null,
            "Biết chia sẻ", "level_2", "vi", 500);
        var context = new AIStoryInputContextSnapshot(1, "6-8", 2, "level_2", "vi", 700, "always_manual", [], [], [], [])
        {
            SafetyScoreThreshold = safetyScoreThreshold,
            ConsentRecordedAt = DateTime.UtcNow,
            ConsentPolicyVersion = 1
        };
        store.Seed(new StoryGenerationRequest
        {
            Id = 1,
            StoryId = 1,
            SubmittedByUserId = 1,
            IdempotencyKey = "input-key",
            Status = GenerationInputStatus.InputAccepted,
            AcceptedInputJson = JsonSerializer.Serialize(input, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            ContextSnapshotJson = JsonSerializer.Serialize(context, new JsonSerializerOptions(JsonSerializerDefaults.Web))
        });
        store.Seed(new StoryGenerationJob
        {
            Id = 1,
            StoryId = 1,
            GenerationRequestId = 1,
            BaseStoryVersionId = 1,
            RequestedByUserId = 1,
            OperationKey = "approval-key",
            Operation = GenerationJobOperation.GenerateContent,
            Stage = JobStage.ContentPending,
            Status = GenerationJobStatus.Pending,
            MaxAttempts = 3
        });
        return store;
    }

    // Version đã chốt là truyện 6 đoạn P1..P6 (6-8 tuổi, P2 có thoại), đã có vocabulary và quiz, đang chờ job listening đầu tiên.
    private static FakeUnitOfWork SeedListening(ListeningInteractionType firstType = ListeningInteractionType.Checkpoint)
    {
        var store = Seed();
        var version = store.Items<StoryVersion>().Single();
        version.Content = ListeningTestStory.Content;
        version.Lesson = "Biết nhờ người lớn giúp đỡ";
        var job = store.Items<StoryGenerationJob>().Single();
        job.Operation = GenerationJobOperation.GenerateListeningInteraction;
        job.ListeningInteractionType = firstType;
        job.Stage = JobStage.ContentArtifactPending;
        job.StoryVersionId = version.Id;
        job.BaseStoryVersionId = version.Id;
        store.Seed(new StoryVocabulary { Id = 1, StoryVersionId = version.Id, Term = "Thỏ", Definition = "Con vật nhỏ tai dài" });
        store.Seed(new QuizItem { Id = 1, StoryVersionId = version.Id, Type = QuizType.ShortAnswer, Question = "Ai giúp Thỏ?", CorrectAnswer = "Bác Gấu" });
        return store;
    }

    private sealed class PassingQualityEvaluator : IContentQualityEvaluator
    {
        public ContentQualityResult Evaluate(StoryContentDto story, StoryOutlineDto approvedOutline,
            AcceptedAIStoryInputSnapshot input, AIStoryInputContextSnapshot context)
        {
            var pass = new ContentQualityGate(true, false, null, []);
            return new ContentQualityResult(true, pass, pass, pass, pass, pass);
        }
    }

    private sealed class FailOnceQualityEvaluator : IContentQualityEvaluator
    {
        private int _calls;
        public List<int> ParagraphCounts { get; } = [];
        public ContentQualityResult Evaluate(StoryContentDto story, StoryOutlineDto approvedOutline,
            AcceptedAIStoryInputSnapshot input, AIStoryInputContextSnapshot context)
        {
            _calls++;
            ParagraphCounts.Add(new StoryPlatform.Application.Features.MediaGeneration.Services.StoryBlockParser()
                .Parse(CanonicalStoryContent.Render(story)).Count);
            var pass = new ContentQualityGate(true, false, null, []);
            if (_calls > 1) return new ContentQualityResult(true, pass, pass, pass, pass, pass);
            var fail = new ContentQualityGate(false, true, "CONTENT_READABILITY_NOT_MET", ["Câu quá dài."]);
            return new ContentQualityResult(false, pass, pass, pass, fail, pass);
        }
    }

    private sealed class AlwaysFailReadabilityQualityEvaluator : IContentQualityEvaluator
    {
        public ContentQualityResult Evaluate(
            StoryContentDto story,
            StoryOutlineDto approvedOutline,
            AcceptedAIStoryInputSnapshot input,
            AIStoryInputContextSnapshot context)
        {
            var pass = new ContentQualityGate(true, false, null, []);
            var fail = new ContentQualityGate(
                false,
                true,
                "CONTENT_READABILITY_NOT_MET",
                ["Câu quá dài."]);
            return new ContentQualityResult(false, pass, pass, pass, fail, pass, 98m)
            {
                ReadabilityDetails = new("VI_READABILITY_V1", 2.43m, 65.11m, 11.51m,
                    ContentReadabilityLimits.ForLevel(3, 70m), 8, ["ease"])
            };
        }
    }

    private sealed class ContextCapturingAIClient : FakeAIClient
    {
        public (int StoryId, int? GenerationJobId)? Captured { get; private set; }

        public override Task<GenerateStoryContentResponse> GenerateStoryContentAsync(GenerateStoryContentRequest request, CancellationToken cancellationToken = default)
        {
            Captured = AiUsageContext.Current;
            return base.GenerateStoryContentAsync(request, cancellationToken);
        }
    }

    private class FakeAIClient(
        bool invalidFirstVocabulary = false,
        bool blockSafety = false,
        double? safetyScore = 100,
        string? storyText = null) : IAIStoryGenerationClient
    {
        private int _vocabularyCalls;
        public List<string> Calls { get; } = [];
        public string? LessonMessage { get; init; }
        public RefineStoryContentRequest? LastRefinement { get; private set; }
        public GenerateStoryContentRequest? LastContentRequest { get; private set; }
        public CancellationToken ContentToken { get; private set; }
        public virtual Task<GenerateStoryContentResponse> GenerateStoryContentAsync(GenerateStoryContentRequest request, CancellationToken cancellationToken = default)
        {
            ContentToken = cancellationToken;
            LastContentRequest = request;
            Calls.Add("content");
            return Task.FromResult(new GenerateStoryContentResponse
            {
                RequestId = request.RequestId,
                Story = new StoryContentDto
                {
                    Title = "Tình bạn",
                    Description = "Một câu chuyện về tình bạn và sự sẻ chia.",
                    Lesson = "Biết chia sẻ",
                    LessonMessage = LessonMessage,
                    StorySections = [storyText is null
                        ? new StorySectionDto(1, "Câu chuyện", "Lan và Minh cùng chia sẻ một quyển sách.")
                        : new StorySectionDto(1, string.Empty, storyText)]
                }
            });
        }
        public Task<GenerateVocabularyResponse> GenerateVocabularyAsync(GenerateVocabularyRequest request, CancellationToken cancellationToken = default)
        {
            Calls.Add("vocabulary");
            _vocabularyCalls++;
            return Task.FromResult(new GenerateVocabularyResponse
            {
                RequestId = request.RequestId,
                Items = invalidFirstVocabulary && _vocabularyCalls == 1
                    ? [new GeneratedVocabularyItemDto("không-có-trong-truyện", "Sai")]
                    : [new GeneratedVocabularyItemDto("chia sẻ", "Cùng dùng với người khác")]
            });
        }
        public virtual Task<GenerateQuizResponse> GenerateQuizAsync(GenerateQuizRequest request, CancellationToken cancellationToken = default)
        {
            Calls.Add("quiz");
            return Task.FromResult(new GenerateQuizResponse
            {
                RequestId = request.RequestId,
                Items =
                [
                    new QuizItemDto { Type = "multiple_choice", Question = "Ai chia sẻ sách?", Options = ["Lan", "Nam"], CorrectOptionIndex = 0, CorrectAnswer = "Lan" },
                    new QuizItemDto { Type = "true_false", Question = "Hai bạn cùng đọc sách?", CorrectAnswer = "true", CorrectOptionIndex = -1 },
                    new QuizItemDto { Type = "short_answer", Question = "Bài học là gì?", CorrectAnswer = "Biết chia sẻ", CorrectOptionIndex = -1 }
                ]
            });
        }
        public Func<GenerateListeningInteractionRequest, GenerateListeningInteractionResponse>? Listening { get; init; }
        public List<GenerateListeningInteractionRequest> ListeningRequests { get; } = [];
        public int SnapshotCalls { get; private set; }
        public string SnapshotVersion { get; set; } = "fixture-listening-v1";
        public Task<ListeningPromptSnapshotDto> GetListeningPromptSnapshotAsync(string interactionType, string ageBand, string language,
            CancellationToken cancellationToken = default)
        {
            SnapshotCalls++;
            return Task.FromResult(new ListeningPromptSnapshotDto("Listening" + interactionType, SnapshotVersion, "Generate {{context}}"));
        }

        public virtual Task<GenerateListeningInteractionResponse> GenerateListeningInteractionAsync(GenerateListeningInteractionRequest request, CancellationToken cancellationToken = default)
        {
            Calls.Add($"listening:{request.InteractionType}");
            ListeningRequests.Add(request);
            return Task.FromResult(Listening?.Invoke(request) ??
                (request.TargetAge == 8
                    ? ListeningTestStory.Age8AiResponse(Enum.Parse<ListeningInteractionType>(request.InteractionType))
                    : request.TargetAge == 7
                    ? ListeningTestStory.Age7AiResponse(Enum.Parse<ListeningInteractionType>(request.InteractionType))
                    : ListeningTestStory.Age6AiResponse(Enum.Parse<ListeningInteractionType>(request.InteractionType))));
        }
        /// <summary>Kết quả chấm an toàn theo lần gọi (từ 1); null thì dùng tham số của constructor.</summary>
        public Func<int, EvaluateContentSafetyResponse>? Safety { get; init; }
        public virtual Task<EvaluateContentSafetyResponse> EvaluateContentSafetyAsync(EvaluateContentSafetyRequest request, CancellationToken cancellationToken = default)
        {
            Calls.Add("safety");
            if (Safety is not null)
                return Task.FromResult(Safety(Calls.Count(call => call == "safety")) with { RequestId = request.RequestId });
            return Task.FromResult(new EvaluateContentSafetyResponse
            {
                RequestId = request.RequestId,
                IsAllowed = !blockSafety,
                SafetyScore = safetyScore,
                CanRefine = false,
                ReasonCode = blockSafety ? "CONTENT_SAFETY_BLOCKED" : "CONTENT_SAFETY_ALLOWED"
            });
        }
        public virtual Task<RefineStoryContentResponse> RefineStoryContentAsync(RefineStoryContentRequest request, CancellationToken cancellationToken = default)
        {
            LastRefinement = request;
            Calls.Add("refine");
            return Task.FromResult(new RefineStoryContentResponse
            {
                RequestId = request.RequestId,
                Story = request.Story with
                {
                    StorySections = [new StorySectionDto(1, "Câu chuyện", "Lan và Minh cùng chia sẻ sách.")]
                }
            });
        }
        public Task<GenerateOutlineResponse> GenerateOutlineAsync(GenerateOutlineRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<GenerateStoryResponse> GenerateStoryAsync(GenerateStoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<RefineStoryResponse> RefineStoryAsync(RefineStoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<EvaluateStoryResponse> EvaluateStoryAsync(EvaluateStoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class VietnameseTrueFalseAIClient : FakeAIClient
    {
        public override Task<GenerateQuizResponse> GenerateQuizAsync(GenerateQuizRequest request, CancellationToken cancellationToken = default)
        {
            Calls.Add("quiz");
            return Task.FromResult(new GenerateQuizResponse
            {
                RequestId = request.RequestId,
                Items =
                [
                    new QuizItemDto { Type = "multiple_choice", Question = "Ai chia sẻ sách?", Options = ["Lan", "Nam"], CorrectOptionIndex = 0, CorrectAnswer = "Lan" },
                    new QuizItemDto { Type = "true_false", Question = "Hai bạn cùng đọc sách?", CorrectAnswer = "Đúng", CorrectOptionIndex = 0 },
                    new QuizItemDto { Type = "short_answer", Question = "Bài học là gì?", CorrectAnswer = "Biết chia sẻ", CorrectOptionIndex = -1 }
                ]
            });
        }
    }

    private sealed class FakeFailureFinalizer(FakeUnitOfWork store) : IContentGenerationJobFailureFinalizer
    {
        public Task MarkFailedAsync(int jobId, string expectedConcurrencyToken, GenerationFailure failure, CancellationToken cancellationToken = default)
        {
            store.Items<StoryGenerationJob>().Single(item => item.Id == jobId).FailureSource = failure.Source;
            return MarkFailedAsync(jobId, expectedConcurrencyToken, failure.ErrorCode, cancellationToken);
        }

        public Task MarkFailedAsync(int jobId, string expectedConcurrencyToken, string errorCode, CancellationToken cancellationToken = default)
        {
            var job = store.Items<StoryGenerationJob>().Single(item => item.Id == jobId);
            if (job.Status == GenerationJobStatus.Processing && job.ConcurrencyToken == expectedConcurrencyToken)
            {
                job.Status = GenerationJobStatus.Failed;
                job.ErrorCode = errorCode;
                job.LeaseExpiresAt = null;
            }
            return Task.CompletedTask;
        }
    }

    private sealed class FakeUnitOfWork : IUnitOfWork
    {
        private readonly Dictionary<Type, object> _repositories = [];
        public IGenericRepository<T> Repository<T>() where T : class =>
            (IGenericRepository<T>)(_repositories.TryGetValue(typeof(T), out var value) ? value : _repositories[typeof(T)] = new FakeRepository<T>());
        public void Seed<T>(T item) where T : class => ((FakeRepository<T>)Repository<T>()).Items.Add(item);
        public IReadOnlyList<T> Items<T>() where T : class => ((FakeRepository<T>)Repository<T>()).Items;
        /// <summary>Thay cả dòng bằng bản sao đã đổi, như khi DbContext khác vừa ghi (bản đang cầm không đổi theo).</summary>
        public void ReplaceJob(int id, Action<StoryGenerationJob> change)
        {
            var items = ((FakeRepository<StoryGenerationJob>)Repository<StoryGenerationJob>()).Items;
            var index = items.FindIndex(x => x.Id == id);
            var copy = JsonSerializer.Deserialize<StoryGenerationJob>(JsonSerializer.Serialize(items[index]))!;
            change(copy);
            items[index] = copy;
        }
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
        public Task BeginTransactionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        /// <summary>Chạy khi một service vừa có khóa truyện: mô phỏng worker khác giữ job trước đó một nhịp.</summary>
        public Action? OnLocked { get; set; }
        public Task AcquireTransactionLockAsync(int resourceId, CancellationToken cancellationToken = default) { OnLocked?.Invoke(); return Task.CompletedTask; }
        public Task CommitTransactionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RollbackTransactionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeRepository<T> : IGenericRepository<T> where T : class
    {
        public List<T> Items { get; } = [];
        public Task<T?> GetByIdAsync(object id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Items.FirstOrDefault(item => item is BaseEntity entity && entity.Id == Convert.ToInt32(id)));
        public Task<IReadOnlyList<T>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<T>>(Items);
        public Task<IReadOnlyList<T>> FindAsync(Expression<Func<T, bool>> predicate, string? includeProperties = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<T>>(Items.Where(predicate.Compile()).ToArray());
        public Task<T?> FirstOrDefaultAsync(Expression<Func<T, bool>> predicate, string? includeProperties = null, CancellationToken cancellationToken = default) => Task.FromResult(Items.FirstOrDefault(predicate.Compile()));
        public Task<(IReadOnlyList<T> Items, int TotalCount)> GetPagedAsync(int pageIndex, int pageSize, Expression<Func<T, bool>>? filter = null, Func<IQueryable<T>, IOrderedQueryable<T>>? orderBy = null, string? includeProperties = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<T> AddAsync(T entity, CancellationToken cancellationToken = default)
        {
            if (entity is BaseEntity item && item.Id == 0) item.Id = Items.OfType<BaseEntity>().Select(value => value.Id).DefaultIfEmpty().Max() + 1;
            Items.Add(entity);
            return Task.FromResult(entity);
        }
        public async Task AddRangeAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default) { foreach (var item in entities) await AddAsync(item, cancellationToken); }
        public void Update(T entity) { }
        public void Delete(T entity) => Items.Remove(entity);
        public void DeleteRange(IEnumerable<T> entities) { foreach (var item in entities.ToArray()) Items.Remove(item); }
        public Task<int> CountAsync(Expression<Func<T, bool>>? predicate = null, CancellationToken cancellationToken = default) => Task.FromResult(predicate is null ? Items.Count : Items.Count(predicate.Compile()));
        public Task<bool> ExistsAsync(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) => Task.FromResult(Items.Any(predicate.Compile()));
        public IQueryable<T> Query() => Items.AsQueryable();
    }

    /// <summary>
    /// Stub cho IStableVersionArtifactHandoffService - giả lập việc tạo job Vocabulary.
    /// Đảm bảo idempotency và khớp với behavior thật của handoff service.
    /// </summary>
    private sealed class RecordingHandoffService(FakeUnitOfWork store) : IStableVersionArtifactHandoffService
    {
        public List<(int StoryId, int VersionId, int? GenerationRequestId)> Calls { get; } = [];

        public async Task<StableVersionHandoffResult> QueueArtifactsAsync(
            int storyId, int storyVersionId, int requestedByUserId,
            int? generationRequestId, CancellationToken cancellationToken = default)
        {
            Calls.Add((storyId, storyVersionId, generationRequestId));

            // Idempotent: nếu đã có job cho (story, version, GenerateVocabulary), trả về job đó.
            var existing = store.Items<StoryGenerationJob>().FirstOrDefault(job =>
                job.StoryId == storyId
                && job.Operation == GenerationJobOperation.GenerateVocabulary
                && job.StoryVersionId == storyVersionId);
            if (existing is not null) return new StableVersionHandoffResult(true, existing.Id);

            // Tạo job mới tương tự StableVersionArtifactHandoffService.
            var jobEntity = new StoryGenerationJob
            {
                StoryId = storyId,
                GenerationRequestId = generationRequestId,
                StoryVersionId = storyVersionId,
                BaseStoryVersionId = storyVersionId,
                RequestedByUserId = requestedByUserId,
                OperationKey = $"existing:p3:{storyId}:v{storyVersionId}:op4",
                Operation = GenerationJobOperation.GenerateVocabulary,
                Stage = JobStage.ContentArtifactPending,
                Status = GenerationJobStatus.Pending,
                AttemptNo = 0,
                MaxAttempts = 3,
                StartedAt = DateTime.UtcNow
            };
            await store.Repository<StoryGenerationJob>().AddAsync(jobEntity, cancellationToken);
            return new StableVersionHandoffResult(true, jobEntity.Id);
        }
    }
}
