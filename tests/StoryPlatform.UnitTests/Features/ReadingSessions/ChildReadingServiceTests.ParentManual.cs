using System.Text.Json;
using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Services;
using StoryPlatform.Application.Features.ChildRoadmaps;
using StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Application.Features.PlanBenefits.DTOs;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

public sealed class ChildReadingParentManualTests
{
    private const string SessionKey = "child-manual-session";

    private sealed class Fixture
    {
        public ParentAuthoringTestStore Store { get; } = new();
        public Mock<IChildRoadmapEligibility> Eligibility { get; } = new();
        public Mock<IChildRoadmapProgressRecorder> Recorder { get; } = new();
        public Mock<IChildRewardService> Rewards { get; } = new();
        public Mock<IPlanBenefitService> PlanBenefits { get; } = new();
        public Mock<IPlanUsageService> PlanUsage { get; } = new();
        public Mock<IStorytellingPackageService> StorytellingPackages { get; } = new();
        public Mock<IParentManualReadingAuthority> ManualReading { get; } = new();
        public Story Story { get; private set; } = null!;
        public StoryVersion Version1 { get; private set; } = null!;
        public StoryScene Scene1 { get; private set; } = null!;
        public StorySegment Segment1 { get; private set; } = null!;
        public ParentStoryOperation Grant { get; private set; } = null!;

        public Fixture(bool withScenes = true, bool singleChild = true)
        {
            Eligibility.Setup(x => x.EvaluateAsync(It.IsAny<ChildProfile>(), It.IsAny<Story?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(ChildRoadmapSkipReason.StoryUnavailable);
            Rewards.Setup(x => x.OnStoryCompletedAsync(It.IsAny<ReadingSession>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(RewardOutcome.None);
            Rewards.Setup(x => x.OnRoadmapFinishedAsync(It.IsAny<ReadingSession>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(RewardOutcome.None);
            PlanBenefits.Setup(x => x.GetForUserAsync(1, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new PlanBenefitsDto
                {
                    Tier = PlanBenefitsDto.FreeTier,
                    MaxChildProfiles = 1,
                    WeeklyNewLibraryStories = 0,
                    NewLibraryStoriesPeriodStart = DateTime.UtcNow.AddDays(-1),
                    NewLibraryStoriesResetsAt = DateTime.UtcNow.AddDays(6)
                });
            PlanUsage.Setup(x => x.CountNewLibraryStoriesInPeriodAsync(1, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(0);

            Store.Items<ChildSession>().Add(new ChildSession
            {
                Id = 1,
                ChildProfileId = 3,
                SessionKey = SessionKey,
                LastActivityAt = DateTime.UtcNow,
                EntryMethod = ChildEntryMethod.EasyLogin,
                ChildAccessCredentialId = 900
            });

            Story = new Story
            {
                Id = 50,
                AuthorUserId = 1,
                ChildProfileId = singleChild ? 3 : null,
                Scope = StoryScope.Parent,
                Source = StorySource.Manual,
                CreateOperationId = "op-manual-50",
                Status = StoryStatus.Ready,
                Title = "Truyện mẹ viết",
                Language = "vi",
                AgeBand = "6-8"
            };
            Version1 = new StoryVersion
            {
                Id = 500,
                StoryId = 50,
                VersionNo = 1,
                IsCurrent = true,
                Title = "Truyện mẹ viết",
                Content = "Ngày xưa có bạn gấu nhỏ."
            };
            if (withScenes)
            {
                Version1.MediaState.MediaPackageRevision = 1;
                Version1.MediaState.ConfirmedMediaPackageRevision = 1;
                Version1.MediaState.MediaConfirmedByUserId = 1;
                Version1.MediaState.MediaConfirmedAt = DateTime.UtcNow;
            }
            Store.Items<Story>().Add(Story);
            Store.Items<StoryVersion>().Add(Version1);

            if (withScenes)
            {
                Scene1 = new StoryScene
                {
                    Id = 5000,
                    StoryVersionId = Version1.Id,
                    SceneIndex = 0,
                    SceneText = "Ngày xưa có bạn gấu nhỏ.",
                    TextRangeStart = 0,
                    TextRangeEnd = 24
                };
                Segment1 = new StorySegment
                {
                    Id = 50000,
                    StorySceneId = Scene1.Id,
                    SegmentOrder = 1,
                    TextContent = "Ngày xưa có bạn gấu nhỏ.",
                    StartOffset = 0,
                    EndOffset = 24
                };
                Store.Items<StoryScene>().Add(Scene1);
                Store.Items<StorySegment>().Add(Segment1);
            }

            if (singleChild)
            {
                Grant = new ParentStoryOperation
                {
                    Id = 700,
                    StoryId = Story.Id,
                    StoryVersionId = Version1.Id,
                    ChildProfileId = 3,
                    ActorUserId = 1,
                    Kind = "FamilyConfirmation",
                    OperationId = "grant-50",
                    RequestHash = "hash",
                    ResultJson = JsonSerializer.Serialize(
                        new ParentFamilyConfirmationDto(700, Story.Id, Version1.Id, 3, 600, DateTime.UtcNow),
                        ParentPackageContext.Json)
                };
                Store.Items<ParentStoryOperation>().Add(Grant);
            }
            else
            {
                var pkg = new ParentStoryPackage
                {
                    Id = 600,
                    CreatedByUserId = 1,
                    StoryId = Story.Id,
                    StoryVersionId = Version1.Id,
                    ChildProfileId = 3,
                    Status = "Confirmed",
                    ConfirmedAt = DateTime.UtcNow,
                    ConfirmedByUserId = 1,
                    ComponentsJson = JsonSerializer.Serialize(new ParentPackageComponents(Narration: true, Conversation: true), ParentPackageContext.Json),
                    ManifestJson = JsonSerializer.Serialize(
                        new ParentPackageManifest(
                            [], [], [],
                            withScenes ? [5000] : [],
                            withScenes ? [50000] : [],
                            []),
                        ParentPackageContext.Json)
                };
                Store.Items<ParentStoryPackage>().Add(pkg);
                Grant = new ParentStoryOperation
                {
                    Id = 701,
                    StoryId = Story.Id,
                    StoryVersionId = Version1.Id,
                    ChildProfileId = 3,
                    ParentStoryPackageId = pkg.Id,
                    ActorUserId = 1,
                    Kind = "FamilyConfirmation",
                    OperationId = "grant-pkg-50",
                    RequestHash = "hash",
                    ResultJson = JsonSerializer.Serialize(
                        new ParentFamilyConfirmationDto(701, Story.Id, Version1.Id, 3, 600, DateTime.UtcNow) { ParentStoryPackageId = pkg.Id },
                        ParentPackageContext.Json)
                };
                Store.Items<ParentStoryOperation>().Add(Grant);
            }
        }

        public async Task<Fixture> InitFamilyPackageContextAsync()
        {
            var pkg = Store.Items<ParentStoryPackage>().Single();
            var audience = await ParentPackageContext.CaptureAsync(Store.Uow.Object, new ChildProfileAccessGuard(Store.Uow.Object), 1, 3, default);
            pkg.SourceFingerprint = ParentPackageContext.Source(Story, Version1);
            pkg.ContextFingerprint = audience.Fingerprint;
            pkg.ContextSnapshotJson = JsonSerializer.Serialize(audience, ParentPackageContext.Json);
            Grant.ContextFingerprint = audience.Fingerprint;
            return this;
        }

        /// <summary>MediaContext như bước tạo media lưu lại: consent/context của bé tại lúc phụ huynh tạo media.</summary>
        public async Task<Fixture> WithMediaContextAsync()
        {
            var policy = Store.Items<SafetyPolicy>().Single(x => x.ChildProfileId == 3);
            policy.ConsentRecorded = true;
            policy.ConsentRecordedAt = DateTime.UtcNow;
            policy.ConsentPolicyVersion = StoryPlatform.Application.Features.ChildProfiles.Safety.ConsentPolicy.CurrentVersion;
            policy.ConsentedByUserId = 1;
            var accepted = await new ParentAssistanceAccessPolicy(Store.Uow.Object, new ChildProfileAccessGuard(Store.Uow.Object))
                .CaptureContextAsync(Story, default);
            Store.Items<MediaContext>().Add(new MediaContext
            {
                Id = 80, StoryVersionId = Version1.Id, Revision = 1,
                ContextJson = "{\"storyFacts\":{\"acceptedContext\":" + accepted + "}}"
            });
            return this;
        }

        public ChildReadingService ReadingService(bool storytellingEnabled = true, bool aiFirst = false) =>
            new(
                Store.Uow.Object,
                Eligibility.Object,
                Recorder.Object,
                Rewards.Object,
                planBenefits: PlanBenefits.Object,
                planUsage: PlanUsage.Object,
                storytellingConversation: new StorytellingConversationOptions { Enabled = storytellingEnabled, AiFirst = aiFirst },
                storytellingPackages: StorytellingPackages.Object,
                manualReading: ManualReading.Object);

        public ChildStorytellingService StorytellingService(bool aiFirst = false) =>
            new(
                Store.Uow.Object,
                Mock.Of<ISpeechRecognizer>(),
                new StorytellingTurnGuard(),
                options: new StorytellingConversationOptions { Enabled = true, AiFirst = aiFirst },
                storytellingPackages: StorytellingPackages.Object);
    }

    [Fact]
    public async Task Start_SingleChildManualStory_WithGrant_OpensSession()
    {
        var f = new Fixture();
        var sut = f.ReadingService();

        var started = await sut.StartAsync(3, SessionKey, new StartReadingRequestDto { StoryId = f.Story.Id });

        var session = Assert.Single(f.Store.Items<ReadingSession>());
        Assert.Equal(started.SessionId, session.Id);
        Assert.Null(session.FamilyConfirmationId);
        Assert.Null(session.ParentStoryPackageId);
        Assert.Equal(f.Version1.Id, session.StoryVersionId);
        f.Eligibility.Verify(x => x.EvaluateAsync(It.IsAny<ChildProfile>(), It.IsAny<Story?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Start_SingleChildManualStory_MultiVersion_OpensGrantedVersionNotUnconfirmedDraft()
    {
        var f = new Fixture();
        f.Version1.IsCurrent = false;
        var version2 = new StoryVersion
        {
            Id = 501,
            StoryId = f.Story.Id,
            VersionNo = 2,
            IsCurrent = true,
            Title = "Bản nháp v2 chưa xác nhận",
            Content = "Nội dung v2 chưa xác nhận."
        };
        f.Store.Items<StoryVersion>().Add(version2);

        var started = await f.ReadingService().StartAsync(3, SessionKey, new StartReadingRequestDto { StoryId = f.Story.Id });

        var session = f.Store.Items<ReadingSession>().Single(x => x.Id == started.SessionId);
        Assert.Equal(f.Version1.Id, session.StoryVersionId);
    }

    [Fact]
    public async Task Start_SingleChildManualStory_WithoutGrant_IsUnavailable()
    {
        var f = new Fixture();
        f.Store.Items<ParentStoryOperation>().Clear();

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            f.ReadingService().StartAsync(3, SessionKey, new StartReadingRequestDto { StoryId = f.Story.Id }));
    }

    [Fact]
    public async Task Start_SingleChildManualStory_RevokedGrant_IsUnavailable()
    {
        var f = new Fixture();
        f.Grant.RevokedAt = DateTime.UtcNow;

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            f.ReadingService().StartAsync(3, SessionKey, new StartReadingRequestDto { StoryId = f.Story.Id }));
    }

    [Fact]
    public async Task Start_SingleChildManualStory_OtherChild_IsUnavailable()
    {
        var f = new Fixture();
        f.Store.Items<ChildProfile>().Add(new ChildProfile
        {
            Id = 4, OwnerUserId = 1, Nickname = "Bé 2", AgeBand = AgeBand.Age_6_8, Age = 7, Status = ChildProfileStatus.Active
        });
        f.Store.Items<ChildSession>().Add(new ChildSession
        {
            Id = 2, ChildProfileId = 4, SessionKey = "other-child-sess", LastActivityAt = DateTime.UtcNow,
            EntryMethod = ChildEntryMethod.EasyLogin, ChildAccessCredentialId = 901
        });

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            f.ReadingService().StartAsync(4, "other-child-sess", new StartReadingRequestDto { StoryId = f.Story.Id }));
    }

    [Fact]
    public async Task Start_SingleChildManualStory_ArchivedStory_IsUnavailable()
    {
        var f = new Fixture();
        f.Story.ArchivedAt = DateTime.UtcNow;

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            f.ReadingService().StartAsync(3, SessionKey, new StartReadingRequestDto { StoryId = f.Story.Id }));
    }

    [Fact]
    public async Task Start_SingleChildManualStory_TextOnly_ReturnsConflictWithErrorCode()
    {
        var f = new Fixture(withScenes: false, singleChild: true);

        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            f.ReadingService().StartAsync(3, SessionKey, new StartReadingRequestDto { StoryId = f.Story.Id }));

        Assert.Equal("FAMILY_STORY_TEXT_ONLY", ex.ErrorCode);
    }

    [Fact]
    public async Task Start_FamilyPackage_TextOnly_ReturnsConflictWithErrorCode()
    {
        var f = await new Fixture(withScenes: false, singleChild: false).InitFamilyPackageContextAsync();

        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            f.ReadingService().StartAsync(3, SessionKey, new StartReadingRequestDto { FamilyConfirmationId = f.Grant.Id }));

        Assert.Equal("FAMILY_STORY_TEXT_ONLY", ex.ErrorCode);
    }

    [Fact]
    public async Task Start_SingleChildManualStory_DoesNotUseWeeklyLibraryAllowance()
    {
        var f = new Fixture();

        var started = await f.ReadingService().StartAsync(3, SessionKey, new StartReadingRequestDto { StoryId = f.Story.Id });

        Assert.True(started.SessionId > 0);
        f.PlanUsage.Verify(x => x.CountNewLibraryStoriesInPeriodAsync(It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetContent_SingleChildManualStory_ReturnsStorytellingCueAndRespectsEp07()
    {
        var f = await new Fixture().WithMediaContextAsync();
        f.StorytellingPackages.Setup(x => x.LoadApprovedForVersionAsync(f.Story.Id, f.Version1.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorytellingPackageState(
                1, f.Story.Id, f.Version1.Id, 2, true, 1, DateTime.UtcNow,
                [new StorytellingPackageItemState(
                    "item-1", f.Scene1.Id, 0, f.Segment1.Id, StorytellingAudioCatalog.Invite,
                    StorytellingAudioCatalog.KindInvitation, StorytellingIntents.Agree, "cue-s0",
                    "Con muốn hỏi gì?", 0.55, 7000, "hash", "Ready", "https://cdn.test/cue.mp3", "audio/mpeg", null)]));

        var sut = f.ReadingService(storytellingEnabled: true);
        var started = await sut.StartAsync(3, SessionKey, new StartReadingRequestDto { StoryId = f.Story.Id });

        var content = await sut.GetContentAsync(3, started.SessionId);
        Assert.True(content.StorytellingConversationEnabled);
        Assert.Equal(2, content.StorytellingPackageRevision);
        Assert.Contains(content.Scenes, s => s.StorytellingCue?.CueId == "cue-s0");

        f.Store.Items<SafetyPolicy>().Single(x => x.ChildProfileId == 3).StorytellingSettings =
            new StorytellingSettings(ConversationEnabled: false).ToJson();
        var disabledContent = await sut.GetContentAsync(3, started.SessionId);
        Assert.False(disabledContent.StorytellingConversationEnabled);
        Assert.All(disabledContent.Scenes, s => Assert.Null(s.StorytellingCue));
    }

    [Theory]
    [InlineData(false, false, true, null, null)]
    [InlineData(false, true, true, null, null)]
    [InlineData(true, false, true, 2, null)]
    [InlineData(false, true, true, 2, null)]
    [InlineData(true, true, true, null, 0)]
    [InlineData(true, true, false, null, null)]
    [InlineData(true, true, false, 2, 2)]
    [InlineData(true, true, true, 1, 0)]
    public async Task FamilyPackage_TaleAvailabilityMatchesReadingContentAndWakeCheck(
        bool narration, bool conversation, bool aiFirst, int? pinnedRevision, int? expectedRevision)
    {
        var f = new Fixture(singleChild: false);
        var policy = f.Store.Items<SafetyPolicy>().Single(x => x.ChildProfileId == 3);
        policy.VoiceAnswersEnabled = true;
        policy.VoiceConsentAt = DateTime.UtcNow;
        policy.StorytellingSettings = new StorytellingSettings(VoiceInputMode: StorytellingVoiceInputMode.HandsFree).ToJson();
        var familyPackage = f.Store.Items<ParentStoryPackage>().Single();
        familyPackage.ComponentsJson = JsonSerializer.Serialize(
            new ParentPackageComponents(Narration: narration, Conversation: conversation), ParentPackageContext.Json);
        familyPackage.ManifestJson = JsonSerializer.Serialize(
            ChildListeningCatalog.ManifestOf(familyPackage)! with { StorytellingRevision = pinnedRevision }, ParentPackageContext.Json);
        await f.InitFamilyPackageContextAsync();
        if (pinnedRevision.HasValue)
            f.StorytellingPackages.Setup(x => x.LoadApprovedForVersionAsync(f.Story.Id, f.Version1.Id, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new StorytellingPackageState(1, f.Story.Id, f.Version1.Id, 2, true, 1, DateTime.UtcNow, []));

        var reading = f.ReadingService(aiFirst: aiFirst);
        var started = await reading.StartAsync(3, SessionKey, new StartReadingRequestDto { FamilyConfirmationId = f.Grant.Id });
        var content = await reading.GetContentAsync(3, started.SessionId);

        Assert.Equal(expectedRevision.HasValue, content.StorytellingConversationEnabled);
        Assert.Equal(expectedRevision, content.StorytellingPackageRevision);
        var storytelling = f.StorytellingService(aiFirst);
        if (expectedRevision.HasValue)
            Assert.False((await storytelling.CheckWakeWordAsync(3, started.SessionId, [])).Addressed);
        else
        {
            var error = await Assert.ThrowsAsync<ForbiddenException>(() => storytelling.CheckWakeWordAsync(3, started.SessionId, []));
            Assert.Equal(StorytellingConversationOptions.DisabledMessage, error.Message);
        }
    }

    [Fact]
    public async Task RevokedSingleChildGrant_BlocksActiveSessionAcrossReadingAndStorytelling()
    {
        var f = new Fixture();
        f.StorytellingPackages.Setup(x => x.LoadApprovedForVersionAsync(f.Story.Id, f.Version1.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StorytellingPackageState(1, f.Story.Id, f.Version1.Id, 2, true, 1, DateTime.UtcNow, []));

        var sut = f.ReadingService();
        var started = await sut.StartAsync(3, SessionKey, new StartReadingRequestDto { StoryId = f.Story.Id });

        f.Grant.RevokedAt = DateTime.UtcNow;

        await Assert.ThrowsAsync<ForbiddenException>(() => sut.GetContentAsync(3, started.SessionId));
        await Assert.ThrowsAsync<ForbiddenException>(() => sut.GetSignalAsync(3, started.SessionId));
        await Assert.ThrowsAsync<ForbiddenException>(() => sut.SaveProgressAsync(3, started.SessionId, new SaveProgressRequestDto { Page = 1, AddedSeconds = 5 }));
        await Assert.ThrowsAsync<ForbiddenException>(() => sut.CompleteAsync(3, started.SessionId));
        await Assert.ThrowsAsync<ForbiddenException>(() => f.StorytellingService().InteractAsync(3, started.SessionId, new StorytellingInteractRequestDto
        {
            ClientEventId = "evt-1",
            TurnId = "turn-1",
            Initiator = StorytellingInitiators.Child,
            Intent = StorytellingIntents.Repeat,
            SceneId = f.Scene1.Id,
            SegmentId = f.Segment1.Id,
            PackageRevision = 2
        }));
    }

    [Fact]
    public async Task Start_SingleChildManualStory_UsesStaticReadAuthorityForGrant()
    {
        var f = new Fixture();

        await f.ReadingService().StartAsync(3, SessionKey, new StartReadingRequestDto { StoryId = f.Story.Id });

        f.ManualReading.Verify(x => x.AuthorizeAsync(3, f.Grant.Id, It.IsAny<CancellationToken>()), Times.AtLeastOnce);
    }

    [Fact]
    public async Task Start_SingleChildManualStory_StaticReadAuthorityRejects_IsUnavailable()
    {
        var f = new Fixture();
        f.ManualReading.Setup(x => x.AuthorizeAsync(3, f.Grant.Id, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ConflictException("MEDIA_PACKAGE_CONFIRMATION_REQUIRED"));

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            f.ReadingService().StartAsync(3, SessionKey, new StartReadingRequestDto { StoryId = f.Story.Id }));
        Assert.Empty(f.Store.Items<ReadingSession>());
    }

    [Fact]
    public async Task Start_SingleChildManualStory_WithoutStaticReadAuthority_IsUnavailable()
    {
        var f = new Fixture();
        var sut = new ChildReadingService(f.Store.Uow.Object, f.Eligibility.Object, f.Recorder.Object, f.Rewards.Object,
            planBenefits: f.PlanBenefits.Object, planUsage: f.PlanUsage.Object);

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            sut.StartAsync(3, SessionKey, new StartReadingRequestDto { StoryId = f.Story.Id }));
    }

    [Fact]
    public async Task GetContent_SingleChildManualStory_ChildContextChanged_IsUnavailable()
    {
        var f = await new Fixture().WithMediaContextAsync();
        var sut = f.ReadingService();
        var started = await sut.StartAsync(3, SessionKey, new StartReadingRequestDto { StoryId = f.Story.Id });
        await sut.GetContentAsync(3, started.SessionId);

        f.Story.AudienceRevision++;

        await Assert.ThrowsAsync<ForbiddenException>(() => sut.GetContentAsync(3, started.SessionId));
        await Assert.ThrowsAsync<ForbiddenException>(() => f.StorytellingService().InteractAsync(3, started.SessionId, new StorytellingInteractRequestDto
        {
            ClientEventId = "evt-ctx", TurnId = "turn-ctx", Initiator = StorytellingInitiators.Child,
            Intent = StorytellingIntents.Repeat, SceneId = f.Scene1.Id, SegmentId = f.Segment1.Id, PackageRevision = 2
        }));
    }

    [Fact]
    public async Task GetContent_SingleChildManualStory_WithoutMediaContext_IsUnavailable()
    {
        var f = new Fixture();
        var sut = f.ReadingService();
        var started = await sut.StartAsync(3, SessionKey, new StartReadingRequestDto { StoryId = f.Story.Id });

        await Assert.ThrowsAsync<ForbiddenException>(() => sut.GetContentAsync(3, started.SessionId));
    }
}
