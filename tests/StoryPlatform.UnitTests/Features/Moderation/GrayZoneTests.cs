using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Application.Features.Notifications.DTOs;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Moderation;

public sealed class GrayZoneTests
{
    private static readonly GrayZoneScan Scan = new("phase3", "6-8", "vi", [new("section", "content", "Na giúp bạn sửa đồ chơi.")], []);
    private static GrayZoneOptions Options() => new() { Provider = "test-only", MaximumRiskScore = 100, WarningThreshold = 30, BlockThreshold = 70 };
    private sealed class Provider(decimal risk) : IModelModerationProvider
    {
        public string Name => "test-only";
        public int Calls { get; private set; }
        public Task<ModelModerationResult> EvaluateAsync(GrayZoneScan scan, CancellationToken ct)
        { Calls++; return Task.FromResult(new ModelModerationResult(risk, "test-model", [new("section", "content", "context", "Cần đối chiếu ngữ cảnh")]) { RubricVersion = scan.RubricVersion }); }
    }

    [Theory]
    [InlineData(0, ModerationZone.Safe)]
    [InlineData(29.99, ModerationZone.Safe)]
    [InlineData(30, ModerationZone.GrayZone)]
    [InlineData(69.99, ModerationZone.GrayZone)]
    [InlineData(70, ModerationZone.HardBlock)]
    [InlineData(100, ModerationZone.HardBlock)]
    public async Task ClassifiesExactThresholds(double risk, ModerationZone expected)
    {
        var provider = new Provider((decimal)risk);
        Assert.Equal(expected, (await new GrayZoneEvaluator(Options(), [provider], RubricTestData.Source()).EvaluateAsync(Scan, default)).Zone);
        Assert.Equal(1, provider.Calls);
    }

    [Theory]
    [InlineData("mail test@example.com", "unused")]
    [InlineData("Gọi 0912345678", "unused")]
    [InlineData("Nội dung chứa forbidden", "forbidden")]
    public async Task HardRulesDoNotCallModel(string content, string blocked)
    {
        var provider = new Provider(0);
        var result = await new GrayZoneEvaluator(new(), [provider], RubricTestData.Source()).EvaluateAsync(
            Scan with { Parts = [new("section", "content", content)], BlockedTerms = [blocked] }, default);
        Assert.Equal(ModerationZone.HardBlock, result.Zone);
        Assert.Equal(0, provider.Calls);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public async Task InvalidScoreNeverBecomesSafe(int risk) => await Assert.ThrowsAsync<InvalidOperationException>(() =>
        new GrayZoneEvaluator(Options(), [new Provider(risk)], RubricTestData.Source()).EvaluateAsync(Scan, default));

    [Fact]
    public async Task MissingProviderOrThresholdFailsExplicitly()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => new GrayZoneEvaluator(Options(), [], RubricTestData.Source()).EvaluateAsync(Scan, default));
        var options = Options(); options.WarningThreshold = null;
        await Assert.ThrowsAsync<InvalidOperationException>(() => new GrayZoneEvaluator(options, [new Provider(0)], RubricTestData.Source()).EvaluateAsync(Scan, default));
    }

    [Fact]
    public async Task ProviderFailureIsNotAClassification()
    {
        var provider = new Mock<IModelModerationProvider>(); provider.SetupGet(x => x.Name).Returns("test-only");
        provider.Setup(x => x.EvaluateAsync(It.IsAny<GrayZoneScan>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());
        await Assert.ThrowsAsync<TimeoutException>(() => new GrayZoneEvaluator(Options(), [provider.Object], RubricTestData.Source()).EvaluateAsync(Scan, default));
    }

    [Fact]
    public async Task FindingsMustReferenceSubmittedPart()
    {
        var provider = new Mock<IModelModerationProvider>(); provider.SetupGet(x => x.Name).Returns("test-only");
        provider.Setup(x => x.EvaluateAsync(It.IsAny<GrayZoneScan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ModelModerationResult(50, "test", [new("artifact", "other-version", "context", "reason")]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new GrayZoneEvaluator(Options(), [provider.Object], RubricTestData.Source()).EvaluateAsync(Scan, default));
    }

    [Fact]
    public async Task ChangingPolicyInvalidatesCachedAssessment()
    {
        var options = Options(); var evaluator = new GrayZoneEvaluator(options, [new Provider(50)], RubricTestData.Source());
        var result = await evaluator.EvaluateAsync(Scan, default);
        Assert.True(await evaluator.CanReuseAsync(result, default)); options.BlockThreshold = 80;
        Assert.False(await evaluator.CanReuseAsync(result, default));
    }

    [Fact]
    public async Task HardRuleResultCanBeReusedOnlyWhileItsPolicyIsUnchanged()
    {
        var options = Options();
        var provider = new Provider(0);
        var evaluator = new GrayZoneEvaluator(options, [provider], RubricTestData.Source());
        var scan = Scan with { Parts = [new ModerationText("section", "content", "Gọi 0912345678")] };
        var result = await evaluator.EvaluateAsync(scan, default);
        Assert.Equal("rule-based", result.Provider);
        Assert.True(await evaluator.CanReuseAsync(result, default));
        options.PolicyVersion = "next";
        Assert.False(await evaluator.CanReuseAsync(result, default));
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public void StructuredAndLegacyFlagsBothRemainReadable()
    {
        Assert.Single(PublicReviewState.ParseVersionFlags("{\"sections\":[\"ending\"],\"reason\":\"r\"}"));
        var flag = Assert.Single(PublicReviewState.ParseVersionFlags("{\"flags\":[{\"id\":\"a\",\"kind\":\"section\",\"name\":\"content\",\"reason\":\"r\"}]}"));
        Assert.Equal("a", flag.Id);
    }

    [Fact]
    public void ParagraphOffsetsReferToExactSavedText()
    {
        const string body = "Na sửa xe.\r\n\r\nNam giúp bạn.";
        var parts = GrayZoneEvaluator.TextParts("Hai người bạn", body);
        Assert.Equal(3, parts.Count);
        foreach (var part in parts.Where(x => x.Kind == "paragraph"))
            Assert.Equal(part.Text, body[part.StartOffset!.Value..part.EndOffset!.Value]);
    }

    [Fact]
    public async Task ChangedAudienceCannotPersistOldAssessment()
    {
        var (h, service) = Seed(false);
        await Assert.ThrowsAsync<ConflictException>(() => service.RecordAsync(h.Stories[0].Id, h.Versions[0].Id,
            null, Assessment() with { AgeBand = "9-10" }, true, default));
        Assert.Empty(h.Items);
        Assert.Null(h.Versions[0].Moderation.ModerationZone);
    }

    private static void SeedLegacyGrayZoneItem(PublicStoryReviewHarness h, Story story, StoryVersion version, int? jobId = null)
    {
        h.Items.Add(new ModerationItem
        {
            Id = h.Items.Select(x => x.Id).DefaultIfEmpty(0).Max() + 1,
            ItemType = ModerationItemType.GrayZoneStory,
            Status = ModerationItemStatus.Pending,
            Priority = ModerationPriority.High,
            StoryId = story.Id,
            StoryVersionId = version.Id,
            CreatedByUserId = story.AuthorUserId,
            SlaDueAt = DateTime.UtcNow.AddHours(24),
            Flags = System.Text.Json.JsonSerializer.Serialize(
                new GrayZoneCheckpoint(jobId, Assessment().Fingerprint, true),
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))
        });
    }

    [Fact]
    public async Task BlockKeepsManualVersionUnavailableAndStickyHistory()
    {
        var (h, service) = Seed(true);
        await service.RecordAsync(h.Stories[0].Id, h.Versions[0].Id, null, Assessment(), true, default);
        SeedLegacyGrayZoneItem(h, h.Stories[0], h.Versions[0]);
        var item = h.Items.Single(); item.Status = ModerationItemStatus.Claimed;
        item.ClaimedByUserId = PublicStoryReviewHarness.ModeratorId; item.ClaimedAt = DateTime.UtcNow;
        await service.DecideAsync(PublicStoryReviewHarness.ModeratorId, item.Id, new("Block", "Unsafe context", item.RowVersion), default);
        Assert.Equal(ModerationItemStatus.Blocked, item.Status);
        Assert.False(h.Versions[0].Moderation.GrayZoneCleared);
        Assert.Equal(ModerationZone.HardBlock, h.Versions[0].Moderation.ModerationZone);
        await Assert.ThrowsAsync<ConflictException>(() => GrayZoneGate.EnsureCanContinueAsync(h.UnitOfWork.Object, h.Stories[0], h.Versions[0], default));
        Assert.True(h.Stories[0].EverGrayZone);

        var error = await Assert.ThrowsAsync<ConflictException>(() => service.RecordAsync(
            h.Stories[0].Id, h.Versions[0].Id, null, Assessment() with { Zone = ModerationZone.Safe }, true, default));
        Assert.Equal("SAFETY_MODERATION_REQUIRED", error.Message);
        Assert.True(await GrayZoneGate.IsBlockedAsync(h.UnitOfWork.Object, h.Stories[0], h.Versions[0], default));
    }

    private static (PublicStoryReviewHarness H, GrayZoneWorkflowService Service) Seed(bool parent)
    {
        var h = new PublicStoryReviewHarness(); h.Items.Clear();
        h.Stories[0].Scope = parent ? StoryScope.Parent : StoryScope.Creator;
        h.Stories[0].Status = StoryStatus.Draft;
        h.Versions[0].Moderation.ReviewStatus = VersionReviewStatus.None;
        return (h, new(h.UnitOfWork.Object, h.Audit.Object));
    }

    private static GrayZoneAssessment Assessment() => new(ModerationZone.GrayZone, "0123456789abcdef0123456789abcdef", "phase3", "test-policy",
        "test-only", "model", 50, [new("section", "content", "context", "reason")]);

    [Theory]
    [InlineData(ModerationZone.GrayZone)]
    [InlineData(ModerationZone.Safe)]
    public async Task HistoricalModeratorBlockStillEnforcesTheVersionGate(ModerationZone storedZone)
    {
        var (h, service) = Seed(true);
        var story = h.Stories[0];
        var version = h.Versions[0];
        version.Moderation.ModerationZone = storedZone;
        SeedLegacyGrayZoneItem(h, story, version);
        var item = Assert.Single(h.Items);
        item.Status = ModerationItemStatus.Blocked;

        Assert.True(await GrayZoneGate.IsBlockedAsync(h.UnitOfWork.Object, story, version, default));
        await Assert.ThrowsAsync<ConflictException>(() =>
            service.RecordAsync(story.Id, version.Id, null, Assessment(), true, default));

        item.ParentStoryPackageId = 42;
        Assert.False(await GrayZoneGate.IsBlockedAsync(h.UnitOfWork.Object, story, version, default));
    }

    [Fact]
    public async Task ParentGrayZoneRecordsFlagsWithoutQueueOrBlocking()
    {
        var (h, service) = Seed(true); var story = h.Stories[0]; var v = h.Versions[0];
        Assert.False(await service.RecordAsync(story.Id, v.Id, null, Assessment(), false, default));
        Assert.False(await service.RecordAsync(story.Id, v.Id, null, Assessment(), false, default));
        Assert.Empty(h.Items);
        Assert.True(story.EverGrayZone);
        Assert.Equal(ModerationZone.GrayZone, v.Moderation.ModerationZone);
        Assert.Single(PublicReviewState.ParseVersionFlags(v.Moderation.GrayZoneFlags));
        Assert.NotNull(GrayZoneWorkflowService.ReadAssessment(v));
        Assert.False(await GrayZoneGate.IsBlockedAsync(h.UnitOfWork.Object, story, v, default));
        await GrayZoneGate.EnsureCanContinueAsync(h.UnitOfWork.Object, story, v, default);
    }

    [Theory]
    [InlineData(ModerationItemStatus.Pending)]
    [InlineData(ModerationItemStatus.Claimed)]
    public async Task ParentRescanWithOpenLegacyItemRecordsNewAssessmentWithoutBlocking(ModerationItemStatus status)
    {
        var (h, service) = Seed(true); var story = h.Stories[0]; var v = h.Versions[0];
        Assert.False(await service.RecordAsync(story.Id, v.Id, null, Assessment(), false, default));
        SeedLegacyGrayZoneItem(h, story, v);
        h.Items.Single().Status = status;

        var rescanned = Assessment() with { RiskScore = 60 };
        Assert.False(await service.RecordAsync(story.Id, v.Id, null, rescanned, false, default));

        Assert.Equal(60, GrayZoneWorkflowService.ReadAssessment(v)!.RiskScore);
        Assert.Equal(status, h.Items.Single().Status);
        Assert.False(await GrayZoneGate.IsBlockedAsync(h.UnitOfWork.Object, story, v, default));
    }

    [Theory]
    [InlineData(ModerationItemStatus.Pending)]
    [InlineData(ModerationItemStatus.Claimed)]
    public async Task ParentRescanClosesLegacyReviewWithoutCheckpoint(ModerationItemStatus status)
    {
        var (h, service) = Seed(true);
        var story = h.Stories[0];
        var version = h.Versions[0];
        version.Moderation.ModerationZone = ModerationZone.GrayZone;
        version.Moderation.GrayZoneFlags = "{\"sections\":[\"development\"]}";
        SeedLegacyGrayZoneItem(h, story, version);
        var item = Assert.Single(h.Items);
        item.Status = status;
        item.Flags = "{}";
        item.RowVersion = 5;
        var job = AddWaitingContentJob(h, version.Id);

        Assert.False(await service.RecordAsync(story.Id, version.Id, null, Assessment(), true, default));

        Assert.Equal(ModerationItemStatus.Closed, item.Status);
        Assert.Equal("SOURCE_CANCELLED_OR_REPLACED", item.ClosedReason);
        Assert.Equal(6, item.RowVersion);
        Assert.Equal(GenerationJobStatus.Cancelled, job.Status);
        Assert.False(await GrayZoneGate.IsBlockedAsync(h.UnitOfWork.Object, story, version, default));
    }

    [Theory]
    [InlineData(ModerationItemStatus.Pending, false, GenerationJobStatus.Cancelled)]
    [InlineData(ModerationItemStatus.Closed, false, GenerationJobStatus.Cancelled)]
    [InlineData(ModerationItemStatus.Pending, true, GenerationJobStatus.WaitingForModeration)]
    public async Task SweepReleasesOnlyVersionJobsWithoutAnOpenReview(
        ModerationItemStatus status, bool hasOtherReview, GenerationJobStatus expected)
    {
        var (h, service) = Seed(true);
        var story = h.Stories[0];
        var version = h.Versions[0];
        await service.RecordAsync(story.Id, version.Id, null, Assessment(), true, default);
        SeedLegacyGrayZoneItem(h, story, version);
        var legacy = Assert.Single(h.Items);
        legacy.Status = status;
        legacy.Flags = "{}";
        if (status == ModerationItemStatus.Closed)
            legacy.ClosedReason = "SOURCE_CANCELLED_OR_REPLACED";
        var matching = AddWaitingContentJob(h, version.Id);
        var otherVersion = AddWaitingContentJob(h, version.Id + 1);
        var unbound = AddWaitingContentJob(h, null);
        if (hasOtherReview)
            SeedLegacyGrayZoneItem(h, story, version, matching.Id);

        await service.CloseObsoleteAsync(default);

        Assert.Equal(ModerationItemStatus.Closed, legacy.Status);
        Assert.Equal(expected, matching.Status);
        Assert.Equal(GenerationJobStatus.WaitingForModeration, otherVersion.Status);
        Assert.Equal(GenerationJobStatus.WaitingForModeration, unbound.Status);
    }

    private static StoryGenerationJob AddWaitingContentJob(PublicStoryReviewHarness h, int? versionId)
    {
        var job = new StoryGenerationJob
        {
            Id = h.Jobs.Count + 1,
            StoryId = h.Stories[0].Id,
            StoryVersionId = versionId,
            BaseStoryVersionId = h.Versions[0].Id,
            Operation = GenerationJobOperation.GenerateContent,
            Status = GenerationJobStatus.WaitingForModeration
        };
        h.Jobs.Add(job);
        return job;
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task HardBlockStillBlocksParentAndCreator(bool parent, bool grayZoneCleared)
    {
        var (h, _) = Seed(parent);
        var story = h.Stories[0];
        var v = h.Versions[0];
        v.Moderation.ModerationZone = ModerationZone.HardBlock;
        v.Moderation.GrayZoneCleared = grayZoneCleared;
        Assert.True(await GrayZoneGate.IsBlockedAsync(h.UnitOfWork.Object, story, v, default));
        var ex = await Assert.ThrowsAsync<ConflictException>(() => GrayZoneGate.EnsureCanContinueAsync(h.UnitOfWork.Object, story, v, default));
        Assert.Equal("SAFETY_MODERATION_REQUIRED", ex.Message);
    }

    [Fact]
    public async Task CreatorFlagsWithoutQueueOrStoryTransition()
    {
        var (h, service) = Seed(false);
        Assert.False(await service.RecordAsync(h.Stories[0].Id, h.Versions[0].Id, null, Assessment(), true, default));
        Assert.Empty(h.Items); Assert.Equal(StoryStatus.Draft, h.Stories[0].Status);
        Assert.True(h.Stories[0].EverGrayZone); Assert.Single(PublicReviewState.ParseVersionFlags(h.Versions[0].Moderation.GrayZoneFlags));
        Assert.False(await GrayZoneGate.IsBlockedAsync(h.UnitOfWork.Object, h.Stories[0], h.Versions[0], default));
    }

    [Fact]
    public async Task ConfirmationCheckReusesPhaseThreeAssessmentInsteadOfCreatingSecondReview()
    {
        var (h, workflow) = Seed(false); var story = h.Stories[0]; var version = h.Versions[0];
        h.ContentCategories.Clear();
        var provider = new Mock<IModelModerationProvider>(); provider.SetupGet(x => x.Name).Returns("test-only");
        provider.Setup(x => x.EvaluateAsync(It.IsAny<GrayZoneScan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((GrayZoneScan scan, CancellationToken _) =>
            {
                var part = scan.Parts.First(x => x.Kind == "paragraph");
                return new ModelModerationResult(50, "test-model", [new(part.Kind, part.Name, "context", "Review context")]) { RubricVersion = scan.RubricVersion };
            });
        var evaluator = new GrayZoneEvaluator(Options(), [provider.Object], RubricTestData.Source());
        var scan = new GrayZoneScan("phase3", story.AgeBand, story.Language,
            GrayZoneEvaluator.TextParts(version.Title, version.Content!).Concat([new ModerationText("section", "lesson", version.Lesson!)]).ToArray(), [])
        { ReadingLevel = story.ReadingLevel };
        var assessment = await evaluator.EvaluateAsync(scan, default);
        await workflow.RecordAsync(story.Id, version.Id, null, assessment, true, default);
        var checks = new GrayZoneContentCheckService(h.UnitOfWork.Object, evaluator, workflow,
            new Mock<StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces.IChildProfileAccessGuard>().Object);
        var result = await checks.CheckAsync(PublicStoryReviewHarness.CreatorId, story.Id, version.Id, default);
        Assert.Equal("GrayZone", result.Status);
        provider.Verify(x => x.EvaluateAsync(It.IsAny<GrayZoneScan>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PublicReviewCannotApproveUntilStructuredFlagsAreResolved()
    {
        var (h, service) = Seed(false);
        await service.RecordAsync(h.Stories[0].Id, h.Versions[0].Id, null, Assessment(), true, default);
        h.Stories[0].Status = StoryStatus.Ready;
        h.Items.Add(new ModerationItem
        {
            Id = 100,
            ItemType = ModerationItemType.PublicStoryReview,
            StoryId = h.Stories[0].Id,
            StoryVersionId = h.Versions[0].Id,
            Status = ModerationItemStatus.Claimed,
            ClaimedByUserId = PublicStoryReviewHarness.ModeratorId,
            ClaimedAt = DateTime.UtcNow,
            CreatedByUserId = PublicStoryReviewHarness.CreatorId
        });
        var package = await h.Sut.GetPackageAsync(PublicStoryReviewHarness.ModeratorId, 100);
        Assert.False(package.CanApprove); Assert.Contains(package.ApproveBlockers, x => x.Code == "flags_unresolved");
        await h.Sut.ResolveFlagAsync(PublicStoryReviewHarness.ModeratorId, 100, new() { FlagId = package.Flags[0].FlagId, Reason = "Đã xem" });
        Assert.True(h.Versions[0].Moderation.GrayZoneCleared);
    }

    [Fact]
    public async Task StaleDecisionAndExpiredClaimCannotClear()
    {
        var (h, service) = Seed(true);
        await service.RecordAsync(h.Stories[0].Id, h.Versions[0].Id, null, Assessment(), true, default);
        SeedLegacyGrayZoneItem(h, h.Stories[0], h.Versions[0]);
        var item = h.Items[0]; item.Status = ModerationItemStatus.Claimed;
        item.ClaimedByUserId = PublicStoryReviewHarness.ModeratorId; item.ClaimedAt = DateTime.UtcNow;
        await Assert.ThrowsAsync<ConflictException>(() => service.DecideAsync(PublicStoryReviewHarness.ModeratorId, item.Id, new("Clear", "reason", 99), default));
        item.ClaimedAt = DateTime.UtcNow.AddHours(-3);
        await Assert.ThrowsAsync<ForbiddenException>(() => service.GetAsync(PublicStoryReviewHarness.ModeratorId, item.Id, default));
        Assert.False(h.Versions[0].Moderation.GrayZoneCleared);
    }

    [Fact]
    public async Task ReplacedManualVersionClosesPendingItem()
    {
        var (h, service) = Seed(true);
        await service.RecordAsync(h.Stories[0].Id, h.Versions[0].Id, null, Assessment(), true, default);
        SeedLegacyGrayZoneItem(h, h.Stories[0], h.Versions[0]);
        h.Versions[0].IsCurrent = false;
        await service.CloseObsoleteAsync(default);
        Assert.Equal(ModerationItemStatus.Closed, h.Items[0].Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("not-json")]
    [InlineData("null")]
    public async Task SweepClosesObsoleteReviewsWithOrWithoutCheckpoint(string? flags)
    {
        var (h, service) = Seed(true);
        await service.RecordAsync(h.Stories[0].Id, h.Versions[0].Id, null, Assessment(), true, default);
        SeedLegacyGrayZoneItem(h, h.Stories[0], h.Versions[0]);
        var valid = h.Items[0];
        h.Items.Insert(0, new ModerationItem
        {
            Id = 99,
            ItemType = ModerationItemType.GrayZoneStory,
            StoryId = h.Stories[0].Id,
            StoryVersionId = h.Versions[0].Id,
            Status = ModerationItemStatus.Pending,
            Flags = flags
        });
        await service.CloseObsoleteAsync(default);
        Assert.Equal(ModerationItemStatus.Pending, valid.Status);
        Assert.Equal(ModerationItemStatus.Closed, h.Items[0].Status);
    }

    [Fact]
    public async Task SweepPreservesCurrentLegacyReviewBeforeItIsRescanned()
    {
        var (h, service) = Seed(true);
        var version = h.Versions[0];
        version.Moderation.ModerationZone = ModerationZone.GrayZone;
        version.Moderation.GrayZoneFlags = "{\"sections\":[\"development\"]}";
        SeedLegacyGrayZoneItem(h, h.Stories[0], version);
        var item = Assert.Single(h.Items);
        item.Flags = "{}";

        await service.CloseObsoleteAsync(default);

        Assert.Equal(ModerationItemStatus.Pending, item.Status);
    }

    [Fact]
    public async Task FinalizedParentCannotPersistNewAssessment()
    {
        var (h, service) = Seed(true);
        h.ParentOperations.Add(new ParentStoryOperation { StoryId = h.Stories[0].Id, Kind = "FamilyConfirmation" });
        var error = await Assert.ThrowsAsync<ConflictException>(() => service.RecordAsync(h.Stories[0].Id, h.Versions[0].Id,
            null, Assessment(), true, default));
        Assert.Equal("PARENT_STORY_FINALIZED", error.Message);
        Assert.Empty(h.Items); Assert.Null(h.Versions[0].Moderation.GrayZoneFlags);
    }

    [Fact]
    public async Task LegacyGrayZoneItemWithoutCheckpoint_CanBeClearedByModerator()
    {
        var (h, service) = Seed(true);
        var story = h.Stories[0];
        var version = h.Versions[0];
        version.IsCurrent = true;
        version.Moderation.ModerationZone = ModerationZone.GrayZone;
        version.Moderation.GrayZoneFlags = "{\"sections\":[\"development\"],\"reason\":\"age_band_review\"}";
        var item = new ModerationItem
        {
            Id = 1,
            ItemType = ModerationItemType.GrayZoneStory,
            StoryId = story.Id,
            StoryVersionId = version.Id,
            Status = ModerationItemStatus.Claimed,
            ClaimedByUserId = PublicStoryReviewHarness.ModeratorId,
            ClaimedAt = DateTime.UtcNow,
            CreatedByUserId = PublicStoryReviewHarness.CreatorId,
            Flags = "{\"sections\":[\"development\"]}",
            RowVersion = 12
        };
        h.Items.Add(item);

        await service.DecideAsync(PublicStoryReviewHarness.ModeratorId, item.Id, new("Clear", "Nội dung phù hợp", 12), default);

        Assert.Equal(ModerationItemStatus.Cleared, item.Status);
        Assert.True(version.Moderation.GrayZoneCleared);
        Assert.False(await GrayZoneGate.IsBlockedAsync(h.UnitOfWork.Object, story, version, default));
    }

    [Fact]
    public async Task LegacyGrayZoneItemWithoutCheckpoint_CanBeBlockedWithoutNullReference()
    {
        var h = new PublicStoryReviewHarness();
        h.Items.Clear();
        var notifications = new Mock<INotificationService>();
        notifications.Setup(x => x.CreateAsync(It.IsAny<int>(), It.IsAny<NotificationType>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NotificationDto());
        var service = new GrayZoneWorkflowService(h.UnitOfWork.Object, h.Audit.Object, notifications.Object);
        var story = h.Stories[0];
        story.Scope = StoryScope.Parent;
        story.Status = StoryStatus.ContentReview;
        var version = h.Versions[0];
        version.IsCurrent = true;
        version.Moderation.ModerationZone = ModerationZone.GrayZone;
        version.Moderation.GrayZoneFlags = "{\"sections\":[\"development\"],\"reason\":\"age_band_review\"}";
        var item = new ModerationItem
        {
            Id = 1,
            ItemType = ModerationItemType.GrayZoneStory,
            StoryId = story.Id,
            StoryVersionId = version.Id,
            Status = ModerationItemStatus.Claimed,
            ClaimedByUserId = PublicStoryReviewHarness.ModeratorId,
            ClaimedAt = DateTime.UtcNow,
            CreatedByUserId = PublicStoryReviewHarness.CreatorId,
            Flags = "{\"sections\":[\"development\"]}",
            RowVersion = 12
        };
        h.Items.Add(item);

        await service.DecideAsync(PublicStoryReviewHarness.ModeratorId, item.Id, new("Block", "Chưa phù hợp", 12), default);

        Assert.Equal(ModerationItemStatus.Blocked, item.Status);
        Assert.False(version.Moderation.GrayZoneCleared);
        Assert.True(await GrayZoneGate.IsBlockedAsync(h.UnitOfWork.Object, story, version, default));
        notifications.Verify(x => x.CreateAsync(
            story.AuthorUserId, NotificationType.ContentModerationResult, It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ModernGrayZoneItemMissingCheckpoint_StillThrowsCheckpointMissing()
    {
        var (h, service) = Seed(true);
        await service.RecordAsync(h.Stories[0].Id, h.Versions[0].Id, null, Assessment(), true, default);
        SeedLegacyGrayZoneItem(h, h.Stories[0], h.Versions[0]);
        var item = h.Items[0];
        item.Status = ModerationItemStatus.Claimed;
        item.ClaimedByUserId = PublicStoryReviewHarness.ModeratorId;
        item.ClaimedAt = DateTime.UtcNow;
        item.Flags = "{}";

        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            service.DecideAsync(PublicStoryReviewHarness.ModeratorId, item.Id, new("Clear", "ok", item.RowVersion), default));
        Assert.Equal("MODERATION_CHECKPOINT_MISSING", error.Message);
    }

    [Theory]
    [InlineData("{corrupt-json")]
    [InlineData("{\"assessment\":\"invalid-object\"}")]
    public async Task DecideAsync_MissingCheckpointWithCorruptedGrayZoneFlags_ThrowsCheckpointMissing(string corruptFlags)
    {
        var (h, service) = Seed(true);
        var story = h.Stories[0];
        var version = h.Versions[0];
        version.IsCurrent = true;
        version.Moderation.ModerationZone = ModerationZone.GrayZone;
        version.Moderation.GrayZoneFlags = corruptFlags;
        var item = new ModerationItem
        {
            Id = 1,
            ItemType = ModerationItemType.GrayZoneStory,
            StoryId = story.Id,
            StoryVersionId = version.Id,
            Status = ModerationItemStatus.Claimed,
            ClaimedByUserId = PublicStoryReviewHarness.ModeratorId,
            ClaimedAt = DateTime.UtcNow,
            CreatedByUserId = PublicStoryReviewHarness.CreatorId,
            Flags = "{}",
            RowVersion = 4
        };
        h.Items.Add(item);

        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            service.DecideAsync(PublicStoryReviewHarness.ModeratorId, item.Id, new("Clear", "ok", 4), default));
        Assert.Equal("MODERATION_CHECKPOINT_MISSING", error.Message);
    }

    [Theory]
    [InlineData("Clear", GenerationJobStatus.Pending, null)]
    [InlineData("Block", GenerationJobStatus.Failed, "GRAY_ZONE_BLOCKED")]
    public async Task LegacyGrayZoneItemWithoutCheckpoint_UpdatesWaitingGenerationJob(
        string decision, GenerationJobStatus expectedStatus, string? expectedErrorCode)
    {
        var (h, service) = Seed(true);
        var story = h.Stories[0];
        var version = h.Versions[0];
        version.IsCurrent = true;
        version.Moderation.ModerationZone = ModerationZone.GrayZone;
        version.Moderation.GrayZoneFlags = "{\"sections\":[\"development\"],\"reason\":\"age_band_review\"}";
        var job = new StoryGenerationJob
        {
            Id = 77,
            StoryId = story.Id,
            StoryVersionId = version.Id,
            BaseStoryVersionId = version.Id,
            Status = GenerationJobStatus.WaitingForModeration,
            AttemptNo = 2,
            ErrorCode = "TEMP"
        };
        h.Jobs.Add(job);
        var item = new ModerationItem
        {
            Id = 1,
            ItemType = ModerationItemType.GrayZoneStory,
            StoryId = story.Id,
            StoryVersionId = version.Id,
            Status = ModerationItemStatus.Claimed,
            ClaimedByUserId = PublicStoryReviewHarness.ModeratorId,
            ClaimedAt = DateTime.UtcNow,
            CreatedByUserId = PublicStoryReviewHarness.CreatorId,
            Flags = "{}",
            RowVersion = 12
        };
        h.Items.Add(item);
        var lot = new CreditLot { Id = 5, UserId = story.AuthorUserId, Source = CreditSource.CreatorMonthly, Total = 1, ExpiresAt = DateTime.UtcNow.AddDays(-1) };
        h.CreditLots.Add(lot);
        h.CreditUsages.Add(new CreditUsage
        {
            Id = 6, UserId = story.AuthorUserId, LotId = 5, StoryId = story.Id, Amount = 1, Reason = CreditUsageReason.StoryRequest, TokenBudget = 250000
        });
        story.Source = StorySource.Ai;

        await service.DecideAsync(PublicStoryReviewHarness.ModeratorId, item.Id, new(decision, "Đã kiểm tra", 12), default);

        // Moderator chặn khi gói đã hết hạn: lượt trả lại dùng được thêm 7 ngày.
        Assert.Equal(decision == "Block", h.CreditLots.Any(x => x.Source == CreditSource.RefundGrace && x.Remaining == 1));
        Assert.Equal(0, lot.Remaining);
        Assert.Equal(expectedStatus, job.Status);
        Assert.Equal(expectedErrorCode, job.ErrorCode);
        if (decision == "Clear") Assert.Equal(0, job.AttemptNo);
    }

    [Fact]
    public async Task LegacyGrayZoneItemWithoutCheckpoint_BlockPopulatesNotificationCategoriesFromLegacyFlags()
    {
        var h = new PublicStoryReviewHarness();
        h.Items.Clear();
        string? capturedPayload = null;
        var notifications = new Mock<INotificationService>();
        notifications.Setup(x => x.CreateAsync(It.IsAny<int>(), It.IsAny<NotificationType>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<int, NotificationType, string?, CancellationToken>((_, _, payload, _) => capturedPayload = payload)
            .ReturnsAsync(new NotificationDto());
        var service = new GrayZoneWorkflowService(h.UnitOfWork.Object, h.Audit.Object, notifications.Object);
        var story = h.Stories[0];
        story.Scope = StoryScope.Parent;
        story.Status = StoryStatus.ContentReview;
        var version = h.Versions[0];
        version.IsCurrent = true;
        version.Moderation.ModerationZone = ModerationZone.GrayZone;
        version.Moderation.GrayZoneFlags = "{\"sections\":[\"development\"],\"reason\":\"age_band_review\"}";
        var item = new ModerationItem
        {
            Id = 1,
            ItemType = ModerationItemType.GrayZoneStory,
            StoryId = story.Id,
            StoryVersionId = version.Id,
            Status = ModerationItemStatus.Claimed,
            ClaimedByUserId = PublicStoryReviewHarness.ModeratorId,
            ClaimedAt = DateTime.UtcNow,
            CreatedByUserId = PublicStoryReviewHarness.CreatorId,
            Flags = "{}",
            RowVersion = 12
        };
        h.Items.Add(item);

        await service.DecideAsync(PublicStoryReviewHarness.ModeratorId, item.Id, new("Block", "Chưa phù hợp", 12), default);

        Assert.NotNull(capturedPayload);
        using var doc = System.Text.Json.JsonDocument.Parse(capturedPayload!);
        var categories = doc.RootElement.GetProperty("categories").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Equal(new string?[] { "age_band_review" }, categories);
    }

    [Fact]
    public async Task DecideAsync_BlockWithAssessmentMissingFindings_DoesNotThrowNullReference()
    {
        var h = new PublicStoryReviewHarness();
        h.Items.Clear();
        string? capturedPayload = null;
        var notifications = new Mock<INotificationService>();
        notifications.Setup(x => x.CreateAsync(It.IsAny<int>(), It.IsAny<NotificationType>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<int, NotificationType, string?, CancellationToken>((_, _, payload, _) => capturedPayload = payload)
            .ReturnsAsync(new NotificationDto());
        var service = new GrayZoneWorkflowService(h.UnitOfWork.Object, h.Audit.Object, notifications.Object);
        var story = h.Stories[0];
        story.Scope = StoryScope.Parent;
        story.Status = StoryStatus.Draft;
        var version = h.Versions[0];
        version.IsCurrent = true;
        version.Moderation.ModerationZone = ModerationZone.GrayZone;
        version.Moderation.GrayZoneFlags =
            "{\"assessment\":{\"zone\":1,\"fingerprint\":\"fp-null-findings\",\"rubricVersion\":\"phase3\",\"policyVersion\":\"test\",\"provider\":\"test\",\"model\":\"m\",\"riskScore\":50},\"reason\":\"legacy_fallback\"}";
        var item = new ModerationItem
        {
            Id = 1,
            ItemType = ModerationItemType.GrayZoneStory,
            StoryId = story.Id,
            StoryVersionId = version.Id,
            Status = ModerationItemStatus.Claimed,
            ClaimedByUserId = PublicStoryReviewHarness.ModeratorId,
            ClaimedAt = DateTime.UtcNow,
            CreatedByUserId = PublicStoryReviewHarness.CreatorId,
            Flags = "{\"fingerprint\":\"fp-null-findings\",\"qualityPassed\":true}",
            RowVersion = 3
        };
        h.Items.Add(item);

        await service.DecideAsync(PublicStoryReviewHarness.ModeratorId, item.Id, new("Block", "Không đạt", 3), default);

        Assert.Equal(ModerationItemStatus.Blocked, item.Status);
        using var doc = System.Text.Json.JsonDocument.Parse(capturedPayload!);
        var categories = doc.RootElement.GetProperty("categories").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Equal(new string?[] { "legacy_fallback" }, categories);
    }
}
