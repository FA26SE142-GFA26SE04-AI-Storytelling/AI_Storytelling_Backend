using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Safety;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Services;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.UnitTests.Features.Moderation;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed class ParentManualMediaTests
{
    private static (ParentAuthoringTestStore Store, ParentAuthoringService Parent, MediaGenerationService Media,
        Mock<IModelModerationProvider> Provider) Setup(bool consent = true)
    {
        var store = new ParentAuthoringTestStore();
        store.Items<UserAccount>().Single(x => x.Id == 1).Role = UserRole.User;
        var policy = store.Items<SafetyPolicy>().Single();
        policy.ConsentRecorded = consent;
        policy.ConsentRecordedAt = consent ? DateTime.UtcNow : null;
        policy.ConsentPolicyVersion = ConsentPolicy.CurrentVersion;
        policy.ConsentedByUserId = 1;
        var provider = new Mock<IModelModerationProvider>();
        provider.SetupGet(x => x.Name).Returns("test-only");
        provider.Setup(x => x.EvaluateAsync(It.IsAny<GrayZoneScan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((GrayZoneScan scan, CancellationToken _) => new ModelModerationResult(0, "test", []) { RubricVersion = scan.RubricVersion });
        var evaluator = new GrayZoneEvaluator(new() { Provider = "test-only", WarningThreshold = 50, BlockThreshold = 100, MaximumRiskScore = 100 },
            [provider.Object], RubricTestData.Source());
        var guard = new ChildProfileAccessGuard(store.Uow.Object);
        var checks = new GrayZoneContentCheckService(store.Uow.Object, evaluator,
            new GrayZoneWorkflowService(store.Uow.Object, new Mock<IAuditLogWriter>().Object), guard);
        var media = MediaGenerationServiceTests.Create(store.Uow.Object, supervision: guard);
        var parent = new ParentAuthoringService(store.Uow.Object, new(), store.Protector, guard, new StorySegmentService(),
            checks, new MediaContextBuilder(), media, evaluator);
        return (store, parent, media, provider);
    }

    private static async Task<(int StoryId, int VersionId, string Revision, int ConfirmationId)> Content(ParentAuthoringService parent)
    {
        var draft = await parent.CreateParentDraftAsync(1, new() { OperationId = "draft", ChildProfileId = 3, ExperienceMode = "combined" }, default);
        var saved = await parent.SaveContentAsync(1, draft.Story.StoryId, new()
        {
            OperationId = "save",
            RevisionToken = draft.Story.RevisionToken,
            Title = "Buổi chiều",
            Content = "Mẹ cùng con tưới cây. Hai mẹ con vui vẻ ngắm chiếc lá mới."
        }, default);
        var check = await parent.CheckAsync(1, saved.Story.StoryId, new()
        {
            OperationId = "check",
            BaseVersionId = saved.Version.VersionId,
            RevisionToken = saved.Story.RevisionToken
        }, default);
        var confirmed = await parent.ConfirmContentAsync(1, saved.Story.StoryId, new()
        {
            OperationId = "content-confirm",
            BaseVersionId = saved.Version.VersionId,
            RevisionToken = saved.Story.RevisionToken,
            CheckId = check.CheckId,
            Checklist = new(true, true, true, true),
            AcknowledgeAssessmentWarnings = check.RequiresParentAcknowledgement
        }, default);
        return (saved.Story.StoryId, saved.Version.VersionId, saved.Story.RevisionToken, confirmed.ConfirmationId);
    }

    [Fact]
    public async Task MediaContextKeepsOutlineFromAncestorVersionWhenLaterSaveHasNoReferences()
    {
        var (store, parent, _, _) = Setup();
        var content = await Content(parent);
        var current = store.Items<StoryVersion>().Single(x => x.Id == content.VersionId);
        var ancestor = new StoryVersion { Id = 9001, StoryId = current.StoryId, VersionNo = 0, Title = "Cũ", Content = "Cũ" };
        ancestor.AuthoringMetadata.AssistanceProvenanceJson = System.Text.Json.JsonSerializer.Serialize(
            new StoryPlatform.Application.Features.CreatorAssistance.DTOs.AssistanceProvenance(1,
                [new(77, 0, "SectionDraftUsed", "h", null, "p", "m", "outline-expansion-v1", "OutlineExpansion")], null, null),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        store.Items<StoryVersion>().Add(ancestor);
        current.BaseVersionId = ancestor.Id;
        store.Items<ParentOutlineExpansion>().Add(new ParentOutlineExpansion
        {
            Id = 77, StoryId = current.StoryId, OwnerUserId = 1, Status = "Ready", ResultJson = "{}",
            OutlineJson = """{"sections":[{"supportGroup":"starting_point","title":"A","lines":[{"key":"person","label":"Nhân vật","value":"Tho Bong"}]},{"supportGroup":"ending","title":"B","lines":[{"key":"end","label":"Kết","value":"Tim duoc bong"}]}]}"""
        });
        await parent.GenerateMediaAsync(1, content.StoryId, new ParentMediaGenerateRequest
        {
            OperationId = "generate-outline", RevisionToken = content.Revision,
            BaseVersionId = content.VersionId, ContentConfirmationId = content.ConfirmationId
        }, default);
        var context = store.Items<MediaContext>().Single().ContextJson;
        Assert.Contains("Tho Bong", context);
        Assert.Contains("Tim duoc bong", context);
    }

    [Fact]
    public async Task ParentManualOptInUsesSharedWorkerAndChildOnlyReadsConfirmedGrantedPackage()
    {
        var (store, parent, media, _) = Setup();
        var content = await Content(parent);
        Assert.DoesNotContain(store.Items<StoryGenerationJob>(), x => x.Operation != GenerationJobOperation.GrayZoneCheck);
        var checkJob = Assert.Single(store.Items<StoryGenerationJob>(), x => x.Operation == GenerationJobOperation.GrayZoneCheck);
        Assert.Equal(GenerationJobStatus.Completed, checkJob.Status);
        var request = new ParentMediaGenerateRequest
        {
            OperationId = "generate",
            RevisionToken = content.Revision,
            BaseVersionId = content.VersionId,
            ContentConfirmationId = content.ConfirmationId
        };
        var job = await parent.GenerateMediaAsync(1, content.StoryId, request, default);
        Assert.Equal(job, await parent.GenerateMediaAsync(1, content.StoryId, request, default));
        Assert.Single(store.Items<StoryGenerationJob>(), x => x.Operation == GenerationJobOperation.GenerateMediaPackage);
        Assert.Empty(store.Items<StoryGenerationRequest>());
        Assert.Null(store.Items<StoryVersion>().Single().OutlineOpening);
        await Assert.ThrowsAsync<ConflictException>(() => parent.SetupAsync(1, content.StoryId,
            new() { OperationId = "setup-active", RevisionToken = content.Revision, BaseVersionId = content.VersionId }, default));
        var processed = await media.RunPackageAsync();
        Assert.True(processed.Success, processed.ErrorCode);
        Assert.Equal(StoryStatus.MediaReview, store.Items<Story>().Single().Status);
        var unconfirmed = await parent.PrepareAsync(1, content.StoryId, new()
        {
            OperationId = "prepare-unconfirmed",
            RevisionToken = content.Revision,
            BaseVersionId = content.VersionId,
            ContentConfirmationId = content.ConfirmationId
        }, default);
        Assert.False(unconfirmed.IsReady);
        await Assert.ThrowsAsync<ConflictException>(() => parent.ConfirmFamilyAsync(1, content.StoryId,
            new()
            {
                OperationId = "grant-denied",
                RevisionToken = content.Revision,
                BaseVersionId = content.VersionId,
                PreparationId = unconfirmed.PreparationId
            }, default));
        Assert.True((await media.ConfirmAsync(1, content.StoryId, new(content.VersionId, 1))).IsReady);
        var eligibility = new StoryPlatform.Application.Features.ChildRoadmaps.Services.ChildRoadmapEligibility(store.Uow.Object);
        Assert.Equal(StoryPlatform.Domain.Enums.ChildRoadmapSkipReason.StoryUnavailable,
            await eligibility.EvaluateAsync(store.Items<ChildProfile>().Single(), store.Items<Story>().Single()));
        var preparation = await parent.PrepareAsync(1, content.StoryId, new()
        {
            OperationId = "prepare",
            RevisionToken = content.Revision,
            BaseVersionId = content.VersionId,
            ContentConfirmationId = content.ConfirmationId
        }, default);
        Assert.True(preparation.IsReady);
        Assert.Equal(1, preparation.MediaPackageRevision);
        var preview = await parent.PreviewAsync(1, content.StoryId, preparation.PreparationId, default);
        Assert.NotNull(preview.Media);
        Assert.All(preview.Media.Scenes.SelectMany(x => x.Audio), x => Assert.StartsWith("https://media.test/", x.Url));
        var grant = await parent.ConfirmFamilyAsync(1, content.StoryId, new()
        {
            OperationId = "grant",
            RevisionToken = content.Revision,
            BaseVersionId = content.VersionId,
            PreparationId = preparation.PreparationId
        }, default);
        Assert.NotNull((await parent.ReadChildPackageAsync(3, grant.ConfirmationId, default)).Media);
        await Assert.ThrowsAsync<NotFoundException>(() => parent.ReadChildPackageAsync(99, grant.ConfirmationId, default));
        Assert.True((await media.ConfirmAsync(1, content.StoryId, new(content.VersionId, 1))).IsReady);
        await Assert.ThrowsAsync<ConflictException>(() => media.RegenerateSegmentAudioAsync(1, content.StoryId,
            store.Items<StorySegment>().First().Id, new(content.VersionId, 1, true)));
        Assert.False(store.Items<Story>().Single().IsPublished);
    }

    [Fact]
    public async Task MissingConsentBlocksOptInBeforeProviderAndPolicyChangesInvalidateMediaConfirmation()
    {
        var (store, parent, media, provider) = Setup();
        var content = await Content(parent);
        var request = new ParentMediaGenerateRequest
        {
            OperationId = "generate",
            RevisionToken = content.Revision,
            BaseVersionId = content.VersionId,
            ContentConfirmationId = content.ConfirmationId
        };
        store.Items<SafetyPolicy>().Single().ConsentRecorded = false;
        var calls = provider.Invocations.Count;
        await Assert.ThrowsAnyAsync<Exception>(() => parent.GenerateMediaAsync(1, content.StoryId, request, default));
        Assert.Equal(calls, provider.Invocations.Count);
        Assert.DoesNotContain(store.Items<StoryGenerationJob>(), x => x.Operation != GenerationJobOperation.GrayZoneCheck);
        store.Items<SafetyPolicy>().Single().ConsentRecorded = true;
        await parent.GenerateMediaAsync(1, content.StoryId, request, default);
        var processed = await media.RunPackageAsync();
        Assert.True(processed.Success, processed.ErrorCode);
        store.Items<SafetyPolicy>().Single().MaxStoryLength = 4000;
        await Assert.ThrowsAnyAsync<Exception>(() => media.ConfirmAsync(1, content.StoryId, new(content.VersionId, 1)));
        Assert.Null(store.Items<StoryVersion>().Single().MediaState.MediaConfirmedAt);
    }

    [Fact]
    public async Task RetryAfterChildSettingsChangeNeedsContentReconfirmationThenRefreshesMediaContext()
    {
        var (store, parent, media, _) = Setup();
        var content = await Content(parent);
        await parent.GenerateMediaAsync(1, content.StoryId, new ParentMediaGenerateRequest
        {
            OperationId = "generate", RevisionToken = content.Revision,
            BaseVersionId = content.VersionId, ContentConfirmationId = content.ConfirmationId
        }, default);
        var job = store.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateMediaPackage);
        job.Status = GenerationJobStatus.Failed;
        job.ErrorCode = "MEDIA_GENERATION_FAILED";
        var oldContext = store.Items<MediaContext>().Single().ContextJson;
        // Thiết lập của bé đổi thật sau khi bắt đầu tạo media.
        store.Items<SafetyPolicy>().Single().MaxStoryLength++;
        // Chưa xác nhận lại nội dung theo thiết lập mới: vẫn bị chặn, bối cảnh media giữ nguyên.
        var blocked = await Assert.ThrowsAsync<StoryPlatform.Application.Features.CreatorAssistance.AssistanceException>(() => media.RetryAsync(1, content.StoryId));
        Assert.Equal("AUDIENCE_CONTEXT_STALE", blocked.Code);
        Assert.Equal(oldContext, store.Items<MediaContext>().Single().ContextJson);
        Assert.Equal(GenerationJobStatus.Failed, job.Status);
        // Phụ huynh kiểm tra và xác nhận lại theo thiết lập mới.
        var check = await parent.CheckAsync(1, content.StoryId, new() { OperationId = "check-2", BaseVersionId = content.VersionId, RevisionToken = content.Revision }, default);
        await parent.ConfirmContentAsync(1, content.StoryId, new()
        {
            OperationId = "content-confirm-2", BaseVersionId = content.VersionId, RevisionToken = content.Revision,
            CheckId = check.CheckId, Checklist = new(true, true, true, true)
        }, default);
        await media.RetryAsync(1, content.StoryId);
        Assert.NotEqual(oldContext, store.Items<MediaContext>().Single().ContextJson);
        Assert.Equal(GenerationJobStatus.Pending, store.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateMediaPackage).Status);
    }

    [Fact]
    public async Task ParentManualGrayZoneAllowsCheckAndMediaWhileHardBlockStillBlocks()
    {
        var (store, parent, _, provider) = Setup();
        provider.Setup(x => x.EvaluateAsync(It.IsAny<GrayZoneScan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((GrayZoneScan scan, CancellationToken _) =>
            {
                var p = scan.Parts.First(x => x.Kind == "paragraph");
                return new ModelModerationResult(60, "test", [new(p.Kind, p.Name, "GZ03", "Cần lưu ý ngữ cảnh")]) { RubricVersion = scan.RubricVersion };
            });

        var content = await Content(parent);
        Assert.Empty(store.Items<ModerationItem>());
        var version = store.Items<StoryVersion>().Single();
        Assert.Equal(ModerationZone.GrayZone, version.Moderation.ModerationZone);
        Assert.False(await GrayZoneGate.IsBlockedAsync(store.Uow.Object, store.Items<Story>().Single(), version, default));

        var mediaJob = await parent.GenerateMediaAsync(1, content.StoryId, new()
        {
            OperationId = "generate-gray",
            RevisionToken = content.Revision,
            BaseVersionId = content.VersionId,
            ContentConfirmationId = content.ConfirmationId
        }, default);
        Assert.True(mediaJob.JobId > 0);
        Assert.Empty(store.Items<ModerationItem>());

        // HardBlock must still block media generation
        var (storeHard, parentHard, _, providerHard) = Setup();
        providerHard.Setup(x => x.EvaluateAsync(It.IsAny<GrayZoneScan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((GrayZoneScan scan, CancellationToken _) =>
            {
                var p = scan.Parts.First(x => x.Kind == "paragraph");
                return new ModelModerationResult(100, "test", [new(p.Kind, p.Name, "violence", "Hard block")]) { RubricVersion = scan.RubricVersion };
            });
        var draftHard = await parentHard.CreateParentDraftAsync(1, new() { OperationId = "draft-hard", ChildProfileId = 3, ExperienceMode = "combined" }, default);
        var savedHard = await parentHard.SaveContentAsync(1, draftHard.Story.StoryId, new()
        {
            OperationId = "save-hard",
            RevisionToken = draftHard.Story.RevisionToken,
            Title = "Buổi chiều",
            Content = "Mẹ cùng con tưới cây. Hai mẹ con vui vẻ ngắm chiếc lá mới."
        }, default);
        var checkHard = await parentHard.CheckAsync(1, savedHard.Story.StoryId, new()
        {
            OperationId = "check-hard",
            BaseVersionId = savedHard.Version.VersionId,
            RevisionToken = savedHard.Story.RevisionToken
        }, default);
        Assert.False(checkHard.CanPrepare);
        Assert.Contains("SAFETY_MODERATION_REQUIRED", checkHard.Errors);
        Assert.True(await GrayZoneGate.IsBlockedAsync(storeHard.Uow.Object, storeHard.Items<Story>().Single(), storeHard.Items<StoryVersion>().Single(), default));
    }

    [Fact]
    public async Task GenerateMedia_DirectedNarrationMode_PersistsMetadataAndRejectsInvalidMode()
    {
        var (store, parent, _, _) = Setup();
        var content = await Content(parent);

        await Assert.ThrowsAsync<BadRequestException>(() => parent.GenerateMediaAsync(1, content.StoryId, new()
        {
            OperationId = "generate-bad-mode",
            RevisionToken = content.Revision,
            BaseVersionId = content.VersionId,
            ContentConfirmationId = content.ConfirmationId,
            NarrationMode = "invalid"
        }, default));

        await parent.GenerateMediaAsync(1, content.StoryId, new()
        {
            OperationId = "generate-directed",
            RevisionToken = content.Revision,
            BaseVersionId = content.VersionId,
            ContentConfirmationId = content.ConfirmationId,
            NarrationMode = "directed"
        }, default);

        var job = Assert.Single(store.Items<StoryGenerationJob>(), x => x.Operation == GenerationJobOperation.GenerateMediaPackage);
        Assert.Equal(
            StoryPlatform.Application.Features.MediaGeneration.Services.NarrationModeSelection.Directed,
            StoryPlatform.Application.Features.MediaGeneration.Services.NarrationModeSelection.Read(job));
    }
}
