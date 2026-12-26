using System.Linq.Expressions;
using System.Reflection;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Api.Controllers;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.BusinessReports.Interfaces;
using StoryPlatform.Application.Features.CreatorAuthoring;
using StoryPlatform.Application.Features.CreatorAuthoring.DTOs;
using StoryPlatform.Application.Features.CreatorAuthoring.Interfaces;
using StoryPlatform.Application.Features.CreatorAuthoring.Services;
using StoryPlatform.Application.Features.CreatorStatistics.Services;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.Moderation.Interfaces;
using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.TokenQuota.DTOs;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.BackgroundServices;
using StoryPlatform.Infrastructure.Security;
using StoryPlatform.UnitTests.Features.SystemSettings;
using Xunit;

namespace StoryPlatform.UnitTests.Features.CreatorAuthoring;

public sealed class Wave3StoryTrashTests
{
    private const int CreatorId = 20;
    private const int OtherCreatorId = 21;

    private sealed class MutableClock(DateTime initialUtc) : TimeProvider
    {
        public DateTime UtcNowValue { get; set; } = DateTime.SpecifyKind(initialUtc, DateTimeKind.Utc);
        public override DateTimeOffset GetUtcNow() => new(UtcNowValue, TimeSpan.Zero);
    }

    private sealed class TrashTestHarness
    {
        public InMemoryUow Uow { get; } = new();
        public Mock<IAuditLogWriter> Audit { get; } = new();
        public Mock<IMediaStorage> MediaStorage { get; } = new();
        public Mock<IModerationQueueService> Queue { get; } = new();
        public MutableClock Clock { get; } = new(new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc));
        public CreatorStoryTrashService TrashService { get; }
        public StoryTrashExpirationService ExpirationService { get; }
        public CreatorPublicationService PublicationService { get; }
        public CreatorAuthoringService AuthoringService { get; }

        public TrashTestHarness()
        {
            Uow.Add(new UserAccount { Id = CreatorId, Username = "creator1", FullName = "Creator 1", Role = UserRole.ContentCreator, Status = AccountStatus.Active });
            Uow.Add(new UserAccount { Id = OtherCreatorId, Username = "creator2", FullName = "Creator 2", Role = UserRole.ContentCreator, Status = AccountStatus.Active });
            TrashService = new CreatorStoryTrashService(Uow, Audit.Object, clock: Clock);
            ExpirationService = new StoryTrashExpirationService(Uow, MediaStorage.Object, Audit.Object, NullLogger<StoryTrashExpirationService>.Instance);
            PublicationService = new CreatorPublicationService(Uow, Queue.Object, Audit.Object, clock: Clock);
            AuthoringService = new CreatorAuthoringService(
                Uow,
                new CreatorAuthoringOptions(),
                new ImportPreviewProtector(new EphemeralDataProtectionProvider()));
        }

        public Story SeedStory(
            int storyId,
            int authorUserId = CreatorId,
            StorySource source = StorySource.Manual,
            StoryStatus status = StoryStatus.Draft,
            bool isPublished = false,
            StoryModerationOutcome outcome = StoryModerationOutcome.None,
            DateTime? archivedAt = null,
            ArchivedReason? archivedReason = null,
            AiActivityMode aiMode = AiActivityMode.None)
        {
            var story = new Story
            {
                Id = storyId,
                Title = $"Truyện #{storyId}",
                Scope = StoryScope.Creator,
                Source = source,
                AuthorUserId = authorUserId,
                Status = status,
                IsPublished = isPublished,
                ModerationOutcome = outcome,
                ArchivedAt = archivedAt,
                ArchivedReason = archivedReason,
                AiActivityMode = aiMode,
                AiActivityStartedAt = aiMode != AiActivityMode.None ? Clock.UtcNowValue : null,
                AuthoringLastVersionNo = 1
            };
            Uow.Add(story);
            Uow.Add(new StoryVersion
            {
                Id = storyId * 10,
                StoryId = storyId,
                VersionNo = 1,
                IsCurrent = true,
                Title = story.Title,
                Content = "Nội dung câu chuyện mẫu",
                Moderation = new StoryVersionModerationState { ReviewStatus = VersionReviewStatus.None }
            });
            return story;
        }
    }

    [Fact]
    public void CreatorStoryTrashController_RequiresCreatorStudioOrParentPublishPermission()
    {
        var controllerType = typeof(CreatorStoryTrashController);
        var attr = controllerType.GetCustomAttribute<HasAnyPermissionAttribute>();
        Assert.NotNull(attr);
        Assert.Equal([Permissions.Creator.Studio, Permissions.Parent.CommunityPublish], attr!.Permissions);
    }

    [Fact]
    public async Task MoveToTrash_UsesTheConfiguredDays_AndLaterChangesKeepTheOldDeadline()
    {
        var h = new TrashTestHarness();
        h.SeedStory(160);
        h.SeedStory(161);
        var thirty = new CreatorStoryTrashService(h.Uow, h.Audit.Object, clock: h.Clock,
            settings: new StubSystemSettings((SystemSettingKeys.StoryTrashRetentionDays, 30)));
        var seven = new CreatorStoryTrashService(h.Uow, h.Audit.Object, clock: h.Clock,
            settings: new StubSystemSettings((SystemSettingKeys.StoryTrashRetentionDays, 7)));

        Assert.Equal(h.Clock.UtcNowValue.AddDays(30), (await thirty.MoveToTrashAsync(CreatorId, 160)).RestoreDeadlineAt);
        Assert.Equal(h.Clock.UtcNowValue.AddDays(7), (await seven.MoveToTrashAsync(CreatorId, 161)).RestoreDeadlineAt);

        var items = (await seven.ListTrashAsync(CreatorId)).Items;
        Assert.Equal(h.Clock.UtcNowValue.AddDays(30), items.Single(x => x.StoryId == 160).RestoreDeadlineAt);
    }

    [Fact]
    public async Task ListTrash_LegacyRowWithoutDeadline_ShowsTheDefault_NotTheSetting()
    {
        var h = new TrashTestHarness();
        h.SeedStory(162).TrashedAt = h.Clock.UtcNowValue;
        var service = new CreatorStoryTrashService(h.Uow, h.Audit.Object, clock: h.Clock,
            settings: new StubSystemSettings((SystemSettingKeys.StoryTrashRetentionDays, 30)));

        var item = Assert.Single((await service.ListTrashAsync(CreatorId)).Items);
        Assert.Equal(h.Clock.UtcNowValue.AddDays(15), item.RestoreDeadlineAt);
    }

    [Fact]
    public async Task UnsentDraft_MoveToTrash_ReleasesHeldCredit_ClearsAiActivity_HidesFromWorkspace_And_RestoresBefore15DaysUtc()
    {
        var h = new TrashTestHarness();
        var story = h.SeedStory(100, source: StorySource.Ai, status: StoryStatus.Draft, aiMode: AiActivityMode.FullCreation);
        h.Uow.Add(new StoryGenerationRequest
        {
            Id = 500,
            StoryId = 100,
            SubmittedByUserId = CreatorId,
            Status = GenerationInputStatus.InputAccepted,
            AcceptedInputJson = "{\"topic\":\"Chú mèo\"}"
        });
        var lot = new CreditLot { Id = 1, UserId = CreatorId, Total = 5, Remaining = 2, Source = CreditSource.CreatorPack };
        var usage = new CreditUsage { Id = 1, UserId = CreatorId, LotId = 1, Amount = 1, StoryId = 100, Reason = CreditUsageReason.StoryRequest };
        h.Uow.Add(lot);
        h.Uow.Add(usage);

        var moved = await h.TrashService.MoveToTrashAsync(CreatorId, 100);
        Assert.Equal(StoryTrashKind.UnsentDraft.ToString(), moved.TrashKind);
        Assert.Equal(h.Clock.UtcNowValue, moved.TrashedAt);
        Assert.Equal(h.Clock.UtcNowValue.AddDays(15), moved.RestoreDeadlineAt);

        // Held credit released, AI activity cleared
        Assert.Equal(3, lot.Remaining);
        Assert.NotNull(usage.RefundedAt);
        Assert.Equal(AiActivityMode.None, story.AiActivityMode);

        // Hidden from active Creator workspace & write endpoints blocked with STORY_IN_TRASH
        var mine = await h.AuthoringService.GetMineAsync(CreatorId, 1, 20);
        Assert.Empty(mine.Items);
        await Assert.ThrowsAsync<NotFoundException>(() => h.AuthoringService.GetDraftAsync(CreatorId, 100));
        await Assert.ThrowsAsync<ConflictException>(() => h.PublicationService.CreateRevisionAsync(CreatorId, 100, new() { SourceVersionId = 1000 }));
        var guardEx = await Assert.ThrowsAsync<ConflictException>(() =>
            CreatorPublicationGuard.EnsureWritableAsync(h.Uow, 100, null, CancellationToken.None));
        Assert.Equal("STORY_IN_TRASH", guardEx.Message);

        // Publication status shows trashed state and restore permission
        var pub = await h.PublicationService.GetStatusAsync(CreatorId, 100);
        Assert.True(pub.IsTrashed);
        Assert.True(pub.AllowedActions.CanRestoreFromTrash);
        Assert.False(pub.AllowedActions.CanMoveToTrash);
        Assert.False(pub.AllowedActions.CanEditContent);

        // Listed in trash
        var trashList = await h.TrashService.ListTrashAsync(CreatorId);
        var trashItem = Assert.Single(trashList.Items);
        Assert.Equal(100, trashItem.StoryId);
        Assert.True(trashItem.CanRestore);

        // 1 second before 15-day UTC boundary: restore succeeds and preserves editable state
        h.Clock.UtcNowValue = moved.RestoreDeadlineAt.AddSeconds(-1);
        var restored = await h.TrashService.RestoreFromTrashAsync(CreatorId, 100);
        Assert.Equal(100, restored.StoryId);
        Assert.Null(restored.TrashedAt);
        Assert.Null(restored.RestoreDeadlineAt);
        Assert.True(restored.CanMoveToTrash);
        Assert.Equal("Draft", restored.Status);

        var mineAfterRestore = await h.AuthoringService.GetMineAsync(CreatorId, 1, 20);
        Assert.Single(mineAfterRestore.Items);
    }

    [Fact]
    public async Task MoveToTrash_ClearsTaskOnlyActivityWithoutReloadingUnsavedStory()
    {
        var h = new TrashTestHarness();
        var story = h.SeedStory(105, source: StorySource.Ai, aiMode: AiActivityMode.TaskOnly);
        var committed = new Story { Id = story.Id, AuthorUserId = CreatorId, AiActivityMode = AiActivityMode.TaskOnly };
        var stories = (MemRepo<Story>)h.Uow.Repository<Story>();
        stories.ReadSnapshot = [committed];

        var moved = await h.TrashService.MoveToTrashAsync(CreatorId, story.Id);

        Assert.Equal(moved.TrashedAt, story.TrashedAt);
        Assert.Equal(moved.RestoreDeadlineAt, story.RestoreDeadlineAt);
        Assert.Equal(AiActivityMode.None, story.AiActivityMode);
        Assert.Null(story.AiActivityStartedAt);
        Assert.Equal(AiActivityMode.TaskOnly, committed.AiActivityMode);
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(GenerationJobStatus.Failed, GenerationFailureSource.System, true)]
    [InlineData(GenerationJobStatus.Failed, GenerationFailureSource.User, false)]
    [InlineData(GenerationJobStatus.Completed, null, false)]
    public async Task TrashUnsentDraft_SettlesBudgetedCreditByLatestAiStep(GenerationJobStatus? status, GenerationFailureSource? source, bool refunded)
    {
        // Bỏ nháp chưa gửi chỉ được trả lượt khi AI chưa tạo gì hoặc bước AI gần nhất lỗi không do người dùng.
        var h = new TrashTestHarness();
        h.SeedStory(100, source: StorySource.Ai, status: StoryStatus.Draft, aiMode: AiActivityMode.FullCreation);
        var lot = new CreditLot { Id = 1, UserId = CreatorId, Total = 5, Remaining = 2, Source = CreditSource.CreatorPack };
        var usage = new CreditUsage { Id = 1, UserId = CreatorId, LotId = 1, Amount = 1, StoryId = 100,
            Reason = CreditUsageReason.StoryRequest, TokenBudget = 100000 };
        h.Uow.Add(lot);
        h.Uow.Add(usage);
        h.Uow.Add(new StoryAiTokenUsage { Id = 1, StoryId = 100, CreditUsageId = 1, Endpoint = "api/ai/outline",
            HttpStatus = 200, InputTokens = 5000 });
        if (status is { } jobStatus)
            h.Uow.Add(new StoryGenerationJob { Id = 1, StoryId = 100, Operation = GenerationJobOperation.GenerateOutline,
                Status = jobStatus, FailureSource = source });

        await h.TrashService.MoveToTrashAsync(CreatorId, 100);

        Assert.Equal(refunded ? 3 : 2, lot.Remaining);
        Assert.Equal(refunded, usage.RefundedAt != null);
        Assert.Equal(!refunded, usage.ConsumedAt != null);
    }

    [Fact]
    public async Task WithdrawnOrSubmittedStory_IsNotUnsentDraft_And_RejectedWithTrashNotEligible()
    {
        var h = new TrashTestHarness();

        // Withdrawn review request was never reviewed -> still counts as an unsent draft and can be trashed
        h.SeedStory(101, status: StoryStatus.Ready);
        h.Uow.Add(new ModerationItem
        {
            Id = 901,
            StoryId = 101,
            StoryVersionId = 1010,
            ItemType = ModerationItemType.PublicStoryReview,
            Status = ModerationItemStatus.Withdrawn,
            CreatedByUserId = CreatorId,
            WithdrawnAt = h.Clock.UtcNowValue.AddHours(-2)
        });

        var pub1 = await h.PublicationService.GetStatusAsync(CreatorId, 101);
        Assert.True(pub1.AllowedActions.CanMoveToTrash);
        var moved = await h.TrashService.MoveToTrashAsync(CreatorId, 101);
        Assert.Equal(101, moved.StoryId);

        // StoryVersion with ReviewSubmittedAt != null (even without ModerationItem) -> NOT an unsent draft
        h.SeedStory(102, status: StoryStatus.Ready);
        h.Uow.Set<StoryVersion>().Single(v => v.StoryId == 102).Moderation.ReviewSubmittedAt = h.Clock.UtcNowValue.AddHours(-1);

        var ex2 = await Assert.ThrowsAsync<ConflictException>(() => h.TrashService.MoveToTrashAsync(CreatorId, 102));
        Assert.Equal("TRASH_NOT_ELIGIBLE", ex2.Message);

        // Story with RequestEditAndResubmit outcome (not RemoveAndLock) -> NOT eligible
        h.SeedStory(103, status: StoryStatus.Ready, outcome: StoryModerationOutcome.RequestEditAndResubmit);
        var ex3 = await Assert.ThrowsAsync<ConflictException>(() => h.TrashService.MoveToTrashAsync(CreatorId, 103));
        Assert.Equal("TRASH_NOT_ELIGIBLE", ex3.Message);

        // Active AI generation job -> NOT eligible
        h.SeedStory(104, source: StorySource.Ai, status: StoryStatus.Draft);
        h.Uow.Add(new StoryGenerationJob { Id = 801, StoryId = 104, Status = GenerationJobStatus.Processing });
        var ex4 = await Assert.ThrowsAsync<ConflictException>(() => h.TrashService.MoveToTrashAsync(CreatorId, 104));
        Assert.Equal("TRASH_NOT_ELIGIBLE", ex4.Message);
    }

    [Theory]
    [InlineData("moderation")]
    [InlineData("report")]
    [InlineData("event_submission")]
    [InlineData("event_story")]
    [InlineData("event_appeal")]
    [InlineData("rating_report")]
    public async Task RemovedAndLocked_WithOpenRecords_RejectsMoveToTrash_WithTrashOpenRecords(string openKind)
    {
        var h = new TrashTestHarness();
        h.SeedStory(110, status: StoryStatus.Rejected, outcome: StoryModerationOutcome.RemoveAndLock,
            archivedAt: h.Clock.UtcNowValue.AddDays(-2), archivedReason: ArchivedReason.Inappropriate);

        switch (openKind)
        {
            case "moderation":
                h.Uow.Add(new ModerationItem { Id = 1, StoryId = 110, ItemType = ModerationItemType.ContentReport, Status = ModerationItemStatus.Pending });
                break;
            case "report":
                h.Uow.Add(new ContentReport { Id = 1, StoryId = 110, Status = ContentReportStatus.Pending });
                break;
            case "event_submission":
                h.Uow.Add(new EventSubmission { Id = 1, StoryId = 110, ParticipationId = 70, Status = EventSubmissionStatus.PendingReview });
                break;
            case "event_story":
                h.Uow.Add(new Event { Id = 55, Status = EventStatus.Published, ResultsFinalizedAt = null });
                h.Uow.Add(new EventStory { Id = 1, EventId = 55, StoryId = 110, StoryVersionId = 1100, IsActive = true });
                break;
            case "event_appeal":
                h.Uow.Add(new EventSubmission { Id = 1, StoryId = 110, ParticipationId = 70, Status = EventSubmissionStatus.Approved });
                h.Uow.Add(new EventAppeal { Id = 1, EventId = 55, ParticipationId = 70, Status = EventAppealStatus.Open });
                break;
            case "rating_report":
                h.Uow.Add(new StoryRating { Id = 88, StoryId = 110, Rating = 1 });
                h.Uow.Add(new StoryRatingReport { Id = 1, StoryRatingId = 88, Status = StoryRatingReportStatus.Open });
                break;
        }

        var ex = await Assert.ThrowsAsync<ConflictException>(() => h.TrashService.MoveToTrashAsync(CreatorId, 110));
        Assert.Equal("TRASH_OPEN_RECORDS", ex.Message);
        var pub = await h.PublicationService.GetStatusAsync(CreatorId, 110);
        Assert.False(pub.AllowedActions.CanMoveToTrash);
    }

    [Fact]
    public async Task RemovedAndLocked_Restore_KeepsLockIntact_And_UtcBoundaryOrPurgeLock_BlocksRestore()
    {
        var h = new TrashTestHarness();
        var story = h.SeedStory(120, status: StoryStatus.Rejected, outcome: StoryModerationOutcome.RemoveAndLock,
            archivedAt: h.Clock.UtcNowValue.AddDays(-3), archivedReason: ArchivedReason.Copyright);
        story.ViolatedPartsJson = "[\"cover\"]";

        var moved = await h.TrashService.MoveToTrashAsync(CreatorId, 120);
        Assert.Equal(StoryTrashKind.RemovedAndLocked.ToString(), moved.TrashKind);

        var restored = await h.TrashService.RestoreFromTrashAsync(CreatorId, 120);
        Assert.True(restored.IsLocked);
        Assert.Equal("RemoveAndLock", restored.ModerationOutcome);
        Assert.Equal("Rejected", restored.Status);
        Assert.False(story.IsPublished);

        // Move back to trash and test exact 15-day UTC boundary (>= deadline -> expired)
        var movedAgain = await h.TrashService.MoveToTrashAsync(CreatorId, 120);
        h.Clock.UtcNowValue = movedAgain.RestoreDeadlineAt; // exact UTC boundary
        var expiredEx = await Assert.ThrowsAsync<ConflictException>(() => h.TrashService.RestoreFromTrashAsync(CreatorId, 120));
        Assert.Equal("TRASH_RESTORE_EXPIRED", expiredEx.Message);

        // Even before deadline, if TrashPurgeStartedAt is set concurrently, restore is blocked
        h.Clock.UtcNowValue = movedAgain.RestoreDeadlineAt.AddHours(-1);
        story.TrashPurgeStartedAt = h.Clock.UtcNowValue;
        var purgeLockEx = await Assert.ThrowsAsync<ConflictException>(() => h.TrashService.RestoreFromTrashAsync(CreatorId, 120));
        Assert.Equal("TRASH_RESTORE_EXPIRED", purgeLockEx.Message);
    }

    [Fact]
    public async Task ExpirationService_HidesDraftReferencedByEventWithoutDeletingMedia()
    {
        var h = new TrashTestHarness();
        var story = h.SeedStory(129);
        story.CoverImageUrl = "creator/covers/retained.png";
        h.Uow.Add(new EventSubmission { Id = 1, StoryId = story.Id, Status = EventSubmissionStatus.Draft });

        var moved = await h.TrashService.MoveToTrashAsync(CreatorId, story.Id);
        Assert.Equal(1, await h.ExpirationService.PurgeExpiredAsync(moved.RestoreDeadlineAt));
        Assert.Equal(moved.RestoreDeadlineAt, story.WorkspaceRemovedAt);
        Assert.Equal(0, await h.ExpirationService.PurgeExpiredAsync(moved.RestoreDeadlineAt));
        h.MediaStorage.Verify(s => s.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DeleteFromTrash_PurgesBeforeDeadline_RejectsActiveStory_And_RejectsOtherCreator()
    {
        var h = new TrashTestHarness();
        var service = new CreatorStoryTrashService(h.Uow, h.Audit.Object, clock: h.Clock, expiration: h.ExpirationService);
        var story = h.SeedStory(140);
        h.SeedStory(141);

        var notTrashed = await Assert.ThrowsAsync<ConflictException>(() => service.DeleteFromTrashAsync(CreatorId, 140));
        Assert.Equal("STORY_NOT_IN_TRASH", notTrashed.ErrorCode);

        await service.MoveToTrashAsync(CreatorId, 140);
        await Assert.ThrowsAsync<NotFoundException>(() => service.DeleteFromTrashAsync(OtherCreatorId, 140));

        await service.DeleteFromTrashAsync(CreatorId, 140);
        Assert.Null(await h.Uow.Repository<Story>().GetByIdAsync(140));
        await Assert.ThrowsAsync<NotFoundException>(() => service.DeleteFromTrashAsync(CreatorId, 140));
    }

    [Fact]
    public async Task DeleteFromTrash_WithRetainedReferences_HidesWorkspaceInsteadOfDeleting()
    {
        var h = new TrashTestHarness();
        var service = new CreatorStoryTrashService(h.Uow, h.Audit.Object, clock: h.Clock, expiration: h.ExpirationService);
        var story = h.SeedStory(142);
        h.Uow.Add(new EventSubmission { Id = 2, StoryId = story.Id, Status = EventSubmissionStatus.Draft });

        await service.MoveToTrashAsync(CreatorId, 142);
        await service.DeleteFromTrashAsync(CreatorId, 142);

        Assert.Equal(h.Clock.UtcNowValue, story.WorkspaceRemovedAt);
        await Assert.ThrowsAsync<NotFoundException>(() => service.DeleteFromTrashAsync(CreatorId, 142));
    }

    [Fact]
    public async Task ExpirationService_HidesExpiredParentTrash_AndLeavesUnexpiredParentTrash()
    {
        var h = new TrashTestHarness();
        var expiredAt = h.Clock.UtcNowValue;
        h.Uow.Add(new Story { Id = 150, Scope = StoryScope.Parent, AuthorUserId = CreatorId, IsDeleted = true, TrashedAt = expiredAt.AddDays(-15), RestoreDeadlineAt = expiredAt });
        h.Uow.Add(new Story { Id = 151, Scope = StoryScope.Parent, AuthorUserId = CreatorId, IsDeleted = true, TrashedAt = expiredAt, RestoreDeadlineAt = expiredAt.AddDays(15) });

        Assert.Equal(1, await h.ExpirationService.PurgeExpiredAsync(expiredAt));
        Assert.Equal(expiredAt, (await h.Uow.Repository<Story>().GetPagedIncludingDeletedAsync(1, 1, s => s.Id == 150, q => q.OrderBy(s => s.Id))).Items.Single().WorkspaceRemovedAt);
        Assert.Null((await h.Uow.Repository<Story>().GetPagedIncludingDeletedAsync(1, 1, s => s.Id == 151, q => q.OrderBy(s => s.Id))).Items.Single().WorkspaceRemovedAt);
    }

    [Fact]
    public async Task ExpirationService_DeletesAudioPreviewsTogetherWithTheirOriginals()
    {
        var h = new TrashTestHarness();
        h.SeedStory(140, source: StorySource.Ai, status: StoryStatus.Draft);
        h.Uow.Add(new MediaAsset { Id = 1, StoryVersionId = 1400, Type = MediaType.TtsAudio, Url = "s/voice.wav", PreviewUrl = "s/voice.wav.preview.mp3" });
        var expiredNow = (await h.TrashService.MoveToTrashAsync(CreatorId, 140)).RestoreDeadlineAt;
        var deleted = new List<string>();
        h.MediaStorage.Setup(s => s.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string path, CancellationToken _) => { deleted.Add(path); return Task.CompletedTask; });

        Assert.Equal(1, await h.ExpirationService.PurgeExpiredAsync(expiredNow, 50));

        Assert.Equal(["s/voice.wav", "s/voice.wav.preview.mp3"], deleted.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ExpirationService_DeletesPreviewsTogetherWithTheirOriginals()
    {
        var h = new TrashTestHarness();
        h.SeedStory(140, source: StorySource.Ai, status: StoryStatus.Draft);
        h.Uow.Add(new MediaAsset { Id = 1, StoryVersionId = 1400, Type = MediaType.Illustration, Url = "s/own.png", PreviewUrl = "s/own.png.preview.webp" });
        h.Uow.Add(new MediaAsset { Id = 2, StoryVersionId = 1400, Type = MediaType.Illustration, Url = "s/plain.png" });
        h.Uow.Add(new MediaAsset { Id = 3, StoryVersionId = 1400, Type = MediaType.Illustration, Url = "s/shared.png", PreviewUrl = "s/shared.png.preview.webp" });
        h.SeedStory(141, source: StorySource.Ai, status: StoryStatus.Ready);
        h.Uow.Add(new MediaAsset { Id = 4, StoryVersionId = 1410, Type = MediaType.Illustration, Url = "s/shared.png", PreviewUrl = "s/shared.png.preview.webp" });
        var expiredNow = (await h.TrashService.MoveToTrashAsync(CreatorId, 140)).RestoreDeadlineAt;
        var deleted = new List<string>();
        var previewFails = true;
        h.MediaStorage.Setup(s => s.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string path, CancellationToken _) =>
            {
                if (previewFails && path.EndsWith(".preview.webp")) throw new IOException("Transient S3 outage");
                deleted.Add(path);
                return Task.CompletedTask;
            });

        // Xóa bản nhẹ lỗi thì truyện còn nguyên để lượt sau thử lại.
        Assert.Equal(0, await h.ExpirationService.PurgeExpiredAsync(expiredNow, 50));
        Assert.Contains(h.Uow.Set<Story>(), s => s.Id == 140);

        previewFails = false;
        deleted.Clear();
        Assert.Equal(1, await h.ExpirationService.PurgeExpiredAsync(expiredNow.AddMinutes(5), 50));

        Assert.Equal(["s/own.png", "s/own.png.preview.webp", "s/plain.png"], deleted.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ExpirationService_HardDeletesUnsentDraft_RetriesOnStorageFailure_And_PreservesSharedMediaAndCreditLedger()
    {
        var h = new TrashTestHarness();
        var draft = h.SeedStory(130, source: StorySource.Ai, status: StoryStatus.Draft);
        draft.CoverImageUrl = "creator/covers/exclusive-cover.png";
        h.Uow.Add(new MediaAsset { Id = 1, StoryVersionId = 1300, Type = MediaType.Illustration, Url = "creator/scenes/exclusive-1.png" });
        h.Uow.Add(new MediaAsset { Id = 2, StoryVersionId = 1300, Type = MediaType.Illustration, Url = "creator/scenes/shared-scene.png" });
        h.Uow.Add(new StoryGenerationRequest { Id = 301, StoryId = 130, SubmittedByUserId = CreatorId, Status = GenerationInputStatus.InputAccepted, HandoffJobId = 401 });
        h.Uow.Add(new StoryGenerationJob { Id = 401, StoryId = 130, GenerationRequestId = 301, Status = GenerationJobStatus.Completed });

        // Another story shares shared-scene.png
        h.SeedStory(131, source: StorySource.Ai, status: StoryStatus.Ready);
        h.Uow.Add(new MediaAsset { Id = 3, StoryVersionId = 1310, Type = MediaType.Illustration, Url = "creator/scenes/shared-scene.png" });
        var childDerived = h.SeedStory(132, source: StorySource.Ai, status: StoryStatus.Draft);
        childDerived.SourceStoryId = 130;

        var ledger = new CreditUsage { Id = 99, UserId = CreatorId, LotId = 1, Amount = 1, StoryId = 130, ConsumedAt = h.Clock.UtcNowValue };
        h.Uow.Add(ledger);

        var moved = await h.TrashService.MoveToTrashAsync(CreatorId, 130);
        var expiredNow = moved.RestoreDeadlineAt;

        // Simulate storage error on first run
        h.MediaStorage.Setup(s => s.DeleteAsync("creator/scenes/exclusive-1.png", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Transient S3 outage"));
        h.MediaStorage.Setup(s => s.DeleteAsync("creator/covers/exclusive-cover.png", It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var firstRun = await h.ExpirationService.PurgeExpiredAsync(expiredNow, 50);
        Assert.Equal(0, firstRun);
        Assert.NotNull(draft.TrashPurgeStartedAt);
        Assert.Contains(h.Uow.Set<Story>(), s => s.Id == 130);
        Assert.Contains(h.Uow.Set<StoryVersion>(), v => v.Id == 1300);

        // Storage recovers -> next run hard-deletes DB rows & exclusive files, preserves shared media & ledger
        h.MediaStorage.Setup(s => s.DeleteAsync("creator/scenes/exclusive-1.png", It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var secondRun = await h.ExpirationService.PurgeExpiredAsync(expiredNow.AddMinutes(5), 50);
        Assert.Equal(1, secondRun);

        h.MediaStorage.Verify(s => s.DeleteAsync("creator/covers/exclusive-cover.png", It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        h.MediaStorage.Verify(s => s.DeleteAsync("creator/scenes/exclusive-1.png", It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        h.MediaStorage.Verify(s => s.DeleteAsync("creator/scenes/shared-scene.png", It.IsAny<CancellationToken>()), Times.Never);

        Assert.DoesNotContain(h.Uow.Set<Story>(), s => s.Id == 130);
        Assert.DoesNotContain(h.Uow.Set<StoryVersion>(), v => v.StoryId == 130);
        Assert.DoesNotContain(h.Uow.Set<StoryGenerationJob>(), j => j.StoryId == 130);
        Assert.DoesNotContain(h.Uow.Set<StoryGenerationRequest>(), r => r.StoryId == 130);
        Assert.Null(ledger.StoryId);
        Assert.Null(childDerived.SourceStoryId);
        h.Audit.Verify(a => a.LogAsync(null, "CreatorTrashDraftHardDeleted", nameof(Story), 130, null, It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExpirationService_RemovedAndLocked_HidesFromWorkspace_RetainsRecordsAndMedia_And_KeepsPartnerStats()
    {
        var h = new TrashTestHarness();
        var removed = h.SeedStory(140, source: StorySource.Ai, status: StoryStatus.Rejected, outcome: StoryModerationOutcome.RemoveAndLock,
            archivedAt: h.Clock.UtcNowValue.AddDays(-5), archivedReason: ArchivedReason.Inappropriate);
        removed.CoverImageUrl = "creator/covers/locked.png";
        h.Uow.Add(new MediaAsset { Id = 10, StoryVersionId = 1400, Type = MediaType.Illustration, Url = "creator/scenes/locked-1.png" });
        h.Uow.Add(new ModerationItem
        {
            Id = 500,
            StoryId = 140,
            StoryVersionId = 1400,
            ItemType = ModerationItemType.ContentReport,
            Status = ModerationItemStatus.Archived,
            DecidedAt = h.Clock.UtcNowValue.AddDays(-5)
        });
        h.Uow.Add(new ContentReport { Id = 600, StoryId = 140, Status = ContentReportStatus.ReviewedArchived });
        h.Uow.Add(new StoryIdeaReuseReview
        {
            Id = 700,
            StoryId = 140,
            StoryGenerationRequestId = 701,
            ReviewedInputSnapshotJson = "{}",
            Reason = "Checked",
            ReviewerUserId = 1,
            ReviewedAt = h.Clock.UtcNowValue.AddDays(-4)
        });
        h.Uow.Add(new StoryGenerationRequest
        {
            Id = 701,
            StoryId = 140,
            SubmittedByUserId = CreatorId,
            Status = GenerationInputStatus.InputAccepted,
            AcceptedInputJson = "{\"topic\":\"Locked idea\"}"
        });

        var moved = await h.TrashService.MoveToTrashAsync(CreatorId, 140);
        var processed = await h.ExpirationService.PurgeExpiredAsync(moved.RestoreDeadlineAt, 50);
        Assert.Equal(1, processed);

        // WorkspaceRemovedAt set, IsDeleted stays false, all records and media preserved
        Assert.NotNull(removed.WorkspaceRemovedAt);
        Assert.False(removed.IsDeleted);
        h.MediaStorage.Verify(s => s.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Single(h.Uow.Set<Story>(), s => s.Id == 140);
        Assert.Single(h.Uow.Set<StoryVersion>(), v => v.StoryId == 140);
        Assert.Single(h.Uow.Set<ModerationItem>(), m => m.Id == 500);
        Assert.Single(h.Uow.Set<ContentReport>(), r => r.Id == 600);
        Assert.Single(h.Uow.Set<StoryIdeaReuseReview>(), r => r.Id == 700);

        // Hidden from Creator active list, trash list, and publication endpoint
        Assert.Empty((await h.AuthoringService.GetMineAsync(CreatorId, 1, 20)).Items);
        Assert.Empty((await h.TrashService.ListTrashAsync(CreatorId)).Items);
        await Assert.ThrowsAsync<NotFoundException>(() => h.PublicationService.GetStatusAsync(CreatorId, 140));
        await Assert.ThrowsAsync<NotFoundException>(() => h.TrashService.MoveToTrashAsync(CreatorId, 140));

        // CreatorStatisticsService: excluded from GetContentAsync active counts, retained in GetPartnerProgressAsync
        var quotaMock = new Mock<ITokenQuotaService>();
        quotaMock.Setup(q => q.GetCreatorQuotaAsync(CreatorId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CreatorQuotaDto());
        var revMock = new Mock<IRevenueStatisticsService>();
        var stats = new CreatorStatisticsService(h.Uow, revMock.Object, null, quotaMock.Object, h.Clock);
        var contentStats = await stats.GetContentAsync(CreatorId, h.Clock.UtcNowValue.AddDays(-30), h.Clock.UtcNowValue);
        Assert.Equal(0, contentStats.Draft);
        Assert.Equal(0, contentStats.Published);
        var violationCriterion = Assert.Single(contentStats.PartnerProgress.Criteria, c => c.Key == "no_violation_removals");
        Assert.False(violationCriterion.Met);
        Assert.Equal(1m, violationCriterion.Current);
    }

    [Fact]
    public async Task StoryTrashExpirationWorker_DisabledByDefault_ExitsWithoutRunning()
    {
        var scopeFactory = new Mock<IServiceScopeFactory>(MockBehavior.Strict);
        var options = Options.Create(new StoryTrashExpirationWorkerOptions());
        Assert.False(options.Value.Enabled);

        using var worker = new StoryTrashExpirationWorker(
            scopeFactory.Object,
            NullLogger<StoryTrashExpirationWorker>.Instance,
            options);

        await worker.StartAsync(CancellationToken.None);
        await worker.StopAsync(CancellationToken.None);

        scopeFactory.Verify(x => x.CreateScope(), Times.Never);
    }

    private sealed class InMemoryUow : IUnitOfWork
    {
        private readonly Dictionary<Type, object> _repos = new();
        public IGenericRepository<T> Repository<T>() where T : class
        {
            if (!_repos.TryGetValue(typeof(T), out var repo))
            {
                repo = new MemRepo<T>();
                _repos[typeof(T)] = repo;
            }
            return (IGenericRepository<T>)repo;
        }
        public List<T> Set<T>() where T : class => ((MemRepo<T>)Repository<T>()).Items;
        public void Add<T>(T item) where T : class => Set<T>().Add(item);
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
        public Task BeginTransactionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AcquireTransactionLockAsync(int resourceId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CommitTransactionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RollbackTransactionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class MemRepo<T> : IGenericRepository<T> where T : class
    {
        public List<T> Items { get; } = [];
        public IReadOnlyList<T>? ReadSnapshot { get; set; }
        public Task<T?> GetByIdAsync(object id, CancellationToken ct = default) =>
            Task.FromResult(Items.FirstOrDefault(x => x is BaseEntity b && b.Id == Convert.ToInt32(id)));
        public Task<IReadOnlyList<T>> GetAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<T>>(Items);
        public Task<IReadOnlyList<T>> FindAsync(Expression<Func<T, bool>> predicate, string? includeProperties = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<T>>(Items.Where(predicate.Compile()).ToArray());
        public Task<T?> FirstOrDefaultAsync(Expression<Func<T, bool>> predicate, string? includeProperties = null, CancellationToken ct = default) =>
            Task.FromResult((ReadSnapshot ?? Items).FirstOrDefault(predicate.Compile()));
        public Task<(IReadOnlyList<T> Items, int TotalCount)> GetPagedAsync(int pageIndex, int pageSize, Expression<Func<T, bool>>? filter = null, Func<IQueryable<T>, IOrderedQueryable<T>>? orderBy = null, string? includeProperties = null, CancellationToken ct = default)
        {
            var q = Items.AsQueryable();
            if (filter != null) q = q.Where(filter);
            if (orderBy != null) q = orderBy(q);
            var arr = q.ToArray();
            return Task.FromResult(((IReadOnlyList<T>)arr.Skip((pageIndex - 1) * pageSize).Take(pageSize).ToArray(), arr.Length));
        }
        public Task<T> AddAsync(T entity, CancellationToken ct = default)
        {
            if (entity is BaseEntity b && b.Id == 0) b.Id = Items.OfType<BaseEntity>().Select(x => x.Id).DefaultIfEmpty().Max() + 1;
            Items.Add(entity);
            return Task.FromResult(entity);
        }
        public Task AddRangeAsync(IEnumerable<T> entities, CancellationToken ct = default) { foreach (var e in entities) Items.Add(e); return Task.CompletedTask; }
        public void Update(T entity) { }
        public void Delete(T entity) => Items.Remove(entity);
        public void DeleteRange(IEnumerable<T> entities) { foreach (var e in entities.ToArray()) Items.Remove(e); }
        public Task<int> CountAsync(Expression<Func<T, bool>>? predicate = null, CancellationToken ct = default) =>
            Task.FromResult(predicate == null ? Items.Count : Items.Count(predicate.Compile()));
        public Task<bool> ExistsAsync(Expression<Func<T, bool>> predicate, CancellationToken ct = default) =>
            Task.FromResult(Items.Any(predicate.Compile()));
        public IQueryable<T> Query() => Items.AsQueryable();
    }
}
