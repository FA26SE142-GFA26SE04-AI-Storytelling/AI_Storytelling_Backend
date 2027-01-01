using Moq;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ContentGeneration.Services;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Application.Features.StoryReview.DTOs;
using StoryPlatform.Application.Features.StoryReview.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Application.Features.Notifications.DTOs;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using System.Text.Json;
using Xunit;
namespace StoryPlatform.UnitTests.Features.Moderation;

public sealed class CreatorPublicationServiceTests
{
    private readonly PublicStoryReviewHarness h = new();
    private readonly CreatorPublicationService service;
    private readonly ModerationQueueService queue;
    private const int Creator = PublicStoryReviewHarness.CreatorId, Moderator = PublicStoryReviewHarness.ModeratorId;
    private const int StoryId = PublicStoryReviewHarness.StoryId, VersionId = PublicStoryReviewHarness.VersionId;
    public CreatorPublicationServiceTests()
    {
        h.Items.Clear(); h.Stories[0].IsPublished = true; h.Versions[0].Moderation.ReviewStatus = VersionReviewStatus.Approved;
        h.Versions[0].Moderation.ReviewSubmittedAt = DateTime.UtcNow.AddDays(-1);
        queue = new(h.UnitOfWork.Object, h.Audit.Object);
        service = new(h.UnitOfWork.Object, queue, h.Audit.Object);
    }
    private Task<CreatorPublicationResult> Request() => service.RequestRemovalAsync(Creator, StoryId, new() { Reason = "Chá»‰nh sá»­a ná»™i dung" });

    [Fact]
    public async Task PublicationStatus_ShowsApprovedAndLastProposedLabels()
    {
        h.StoryCategories.Add(new StoryCategory { StoryId = StoryId, ContentCategoryId = 5, Source = TagSource.Creator });
        h.Items.Add(new ModerationItem { Id = 110, StoryId = StoryId, StoryVersionId = VersionId,
            ItemType = ModerationItemType.PublicStoryReview, ProposedContentCategoryIds = "[5]" });

        var status = await service.GetStatusAsync(Creator, StoryId);

        Assert.Equal(5, Assert.Single(status.Labels).ContentCategoryId);
        Assert.Equal(5, Assert.Single(status.LastProposedLabels).ContentCategoryId);
    }

    /// <summary>Quyền gửi duyệt phải khớp với API nhận yêu cầu: bản đã có yêu cầu bị đóng thì chỉ còn cách tạo bản chỉnh sửa.</summary>
    [Theory]
    [InlineData(new ModerationItemStatus[0], true)]
    [InlineData(new[] { ModerationItemStatus.Withdrawn }, true)]
    [InlineData(new[] { ModerationItemStatus.Closed }, false)]
    [InlineData(new[] { ModerationItemStatus.Withdrawn, ModerationItemStatus.Closed }, false)]
    public async Task PublicationStatus_CanSubmitReview_FollowsEarlierSubmissionsOfTheVersion(ModerationItemStatus[] earlier, bool expected)
    {
        h.Stories[0].IsPublished = false;
        h.Stories[0].Status = StoryStatus.Ready;
        h.Stories[0].CoverImageUrl = "https://cdn/cover.png";
        h.Versions[0].Moderation.ReviewStatus = VersionReviewStatus.None;
        h.Versions[0].Moderation.ReviewSubmittedAt = null;
        for (var i = 0; i < earlier.Length; i++)
            h.Items.Add(new ModerationItem { Id = 120 + i, StoryId = StoryId, StoryVersionId = VersionId, CreatedByUserId = Creator,
                ItemType = ModerationItemType.PublicStoryReview, Status = earlier[i],
                WithdrawnAt = earlier[i] == ModerationItemStatus.Withdrawn ? DateTime.UtcNow : null,
                DecidedAt = earlier[i] == ModerationItemStatus.Closed ? DateTime.UtcNow : null });

        var status = await service.GetStatusAsync(Creator, StoryId);

        Assert.Equal(expected, status.AllowedActions.CanSubmitReview);
        Assert.Equal(expected && earlier.Length > 0, status.CanResubmitWithdrawn);
        Assert.True(status.AllowedActions.CanCreateRevision);
    }

    [Fact]
    public async Task PublicationStatus_CanSubmitReview_StaysAllowedWhenReturnedForLabelsOnly()
    {
        h.Stories[0].IsPublished = false;
        h.Stories[0].Status = StoryStatus.Ready;
        h.Stories[0].CoverImageUrl = "https://cdn/cover.png";
        h.Versions[0].Moderation.ReviewStatus = VersionReviewStatus.ChangesRequested;
        h.Items.Add(new ModerationItem { Id = 110, StoryId = StoryId, StoryVersionId = VersionId,
            ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.ChangesRequested,
            DecidedAt = DateTime.UtcNow, Feedback = "{\"parts\":[{\"partType\":\"metadata\"}]}" });

        Assert.True((await service.GetStatusAsync(Creator, StoryId)).AllowedActions.CanSubmitReview);
    }

    [Theory]
    [InlineData("{\"parts\":[{\"partType\":\"metadata\"}]}", true)]
    [InlineData("{\"parts\":[{\"partType\":\"metadata\"},{\"partType\":\"scene_text\"}]}", false)]
    [InlineData("{\"parts\":[]}", false)]
    [InlineData("invalid", false)]
    [InlineData("[]", false)]
    [InlineData("null", false)]
    public async Task PublicationStatus_OnlyMetadataReturnAllowsSameVersionLabelResubmission(string feedback, bool expected)
    {
        h.Stories[0].IsPublished = false;
        h.Stories[0].Status = StoryStatus.Ready;
        h.Versions[0].Moderation.ReviewStatus = VersionReviewStatus.ChangesRequested;
        h.Items.Add(new ModerationItem { Id = 110, StoryId = StoryId, StoryVersionId = VersionId,
            ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.ChangesRequested,
            DecidedAt = DateTime.UtcNow, Feedback = feedback });

        Assert.Equal(expected, (await service.GetStatusAsync(Creator, StoryId)).CanResubmitLabels);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task PublicationStatus_DoesNotAllowLabelResubmissionWhenPublishedPendingOrWrongVersion(bool published, bool pending, bool wrongVersion)
    {
        h.Stories[0].IsPublished = published;
        h.Stories[0].Status = StoryStatus.Ready;
        h.Versions[0].Moderation.ReviewStatus = VersionReviewStatus.ChangesRequested;
        h.Items.Add(new ModerationItem { Id = 110, StoryId = StoryId, StoryVersionId = wrongVersion ? VersionId + 1 : VersionId,
            ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.ChangesRequested,
            DecidedAt = DateTime.UtcNow, Feedback = "{\"parts\":[{\"partType\":\"metadata\"}]}" });
        if (pending) h.Items.Add(new ModerationItem { Id = 111, StoryId = StoryId, StoryVersionId = VersionId,
            ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.Pending });

        Assert.False((await service.GetStatusAsync(Creator, StoryId)).CanResubmitLabels);
    }

    [Fact]
    public async Task RemovalRequest_DoesNotUnlockUntilClaimedModeratorApproves_ThenClonesVersion()
    {
        var old = h.Versions[0];
        old.LessonMessage = "Message";
        h.Stories[0].UnpublishedAt = DateTime.UtcNow.AddDays(-2);
        h.Vocabulary.Add(new() { Id = 1, StoryVersionId = old.Id, Term = "rÃ¹a", Definition = "con váº­t" });
        var result = await Request();
        Assert.True(h.Stories[0].IsPublished);
        var pending = await service.GetStatusAsync(Creator, StoryId);
        Assert.Equal("PublicStoryRemoval", pending.OpenItemType);
        await Assert.ThrowsAsync<ConflictException>(() => service.CreateRevisionAsync(Creator, StoryId, new() { SourceVersionId = VersionId }));
        await Assert.ThrowsAsync<ConflictException>(() => CreatorPublicationGuard.EnsureWritableAsync(h.UnitOfWork.Object, StoryId, VersionId, default));
        await Assert.ThrowsAsync<ForbiddenException>(() => service.DecideRemovalAsync(Creator, result.ItemId!.Value, new() { Approve = true, Reason = "Tá»± gá»¡" }));
        var claim = await queue.ClaimAsync(Moderator, result.ItemId!.Value);
        await service.DecideRemovalAsync(Moderator, result.ItemId.Value, new() { Approve = true, Reason = "Cho phÃ©p gá»¡ Ä‘á»ƒ chá»‰nh sá»­a", RowVersion = claim.RowVersion });
        Assert.False(h.Stories[0].IsPublished);
        Assert.Equal(h.Items.Single(item => item.Id == result.ItemId).RemovedAt, h.Stories[0].UnpublishedAt);
        // Approval removes the public story, but never unlocks the historical version itself.
        await Assert.ThrowsAsync<ConflictException>(() => CreatorPublicationGuard.EnsureWritableAsync(h.UnitOfWork.Object, StoryId, VersionId, default));
        var revision = await service.CreateRevisionAsync(Creator, StoryId, new() { SourceVersionId = VersionId });
        Assert.NotEqual(old.Id, revision.VersionId);
        Assert.Equal("ContentReview", revision.Status);
        Assert.False(old.IsCurrent);
        Assert.Equal(VersionReviewStatus.Approved, old.Moderation.ReviewStatus);
        var current = h.Versions.Single(x => x.IsCurrent);
        Assert.Equal(VersionReviewStatus.None, current.Moderation.ReviewStatus);
        Assert.Null(current.Moderation.ReviewSubmittedAt);
        Assert.Equal(old.Id, current.BaseVersionId);
        Assert.Equal(old.Content, current.Content);
        Assert.Equal("Message", current.LessonMessage);
        Assert.Equal(2, h.Vocabulary.Count);
        Assert.DoesNotContain(h.Assets, x => x.StoryVersionId == current.Id);
        await CreatorPublicationGuard.EnsureWritableAsync(h.UnitOfWork.Object, StoryId, current.Id, default);
        await Assert.ThrowsAsync<ConflictException>(() => service.CreateRevisionAsync(Creator, StoryId, new() { SourceVersionId = old.Id }));
    }

    [Fact]
    public async Task RejectedRemoval_KeepsPublishedAndLocked()
    {
        var result = await Request();
        var claim = await queue.ClaimAsync(Moderator, result.ItemId!.Value);
        await service.DecideRemovalAsync(Moderator, result.ItemId.Value, new() { Approve = false, Reason = "ChÆ°a cháº¥p thuáº­n", RowVersion = claim.RowVersion });
        Assert.True(h.Stories[0].IsPublished);
        Assert.Null(h.Items[0].RemovedAt);
        await Assert.ThrowsAsync<ConflictException>(() => service.CreateRevisionAsync(Creator, StoryId, new() { SourceVersionId = VersionId }));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task RemovalDecision_StoresNotificationBeforeCommit_AndPushesOnlyAfterCommit(bool approve, bool failRealtime)
    {
        var result = await Request();
        var claim = await queue.ClaimAsync(Moderator, result.ItemId!.Value);
        var committed = false;
        h.UnitOfWork.Setup(x => x.CommitTransactionAsync(It.IsAny<CancellationToken>()))
            .Callback(() => committed = true).Returns(Task.CompletedTask);
        string? payload = null;
        h.Notifications.Setup(x => x.CreateStoredAsync(Creator, NotificationType.ContentModerationResult,
            It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<int, NotificationType, string?, CancellationToken>((_, _, p, _) => { Assert.False(committed); payload = p; })
            .ReturnsAsync(new NotificationDto { Id = 77 });
        var publisher = new Mock<INotificationRealtimePublisher>();
        publisher.Setup(x => x.PublishAsync(Creator, It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()))
            .Returns(() => { Assert.True(committed); return failRealtime ? Task.FromException(new Exception("offline")) : Task.CompletedTask; });
        var sut = new CreatorPublicationService(h.UnitOfWork.Object, queue, h.Audit.Object,
            notifications: h.Notifications.Object, publisher: publisher.Object);
        await sut.DecideRemovalAsync(Moderator, result.ItemId.Value, new() { Approve = approve, Reason = "decision", RowVersion = claim.RowVersion });
        using var json = JsonDocument.Parse(payload!);
        Assert.Equal("PublicStoryRemoval", json.RootElement.GetProperty("itemType").GetString());
        Assert.Equal(StoryId, json.RootElement.GetProperty("storyId").GetInt32());
        Assert.Equal(approve ? "approved" : "rejected", json.RootElement.GetProperty("decision").GetString());
        publisher.Verify(x => x.PublishAsync(Creator, It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RemovalNotificationStorageFailureRollsBack_AndDoesNotPushRealtime()
    {
        var result = await Request();
        var claim = await queue.ClaimAsync(Moderator, result.ItemId!.Value);
        h.UnitOfWork.Invocations.Clear();
        h.Notifications.Setup(x => x.CreateStoredAsync(Creator, NotificationType.ContentModerationResult,
            It.IsAny<string?>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("store unavailable"));
        var publisher = new Mock<INotificationRealtimePublisher>();
        var sut = new CreatorPublicationService(h.UnitOfWork.Object, queue, h.Audit.Object,
            notifications: h.Notifications.Object, publisher: publisher.Object);
        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.DecideRemovalAsync(Moderator, result.ItemId.Value,
            new() { Approve = true, Reason = "decision", RowVersion = claim.RowVersion }));
        h.UnitOfWork.Verify(x => x.RollbackTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
        h.UnitOfWork.Verify(x => x.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
        publisher.Verify(x => x.PublishAsync(It.IsAny<int>(), It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(ModerationItemStatus.Withdrawn, VersionReviewStatus.None)]
    [InlineData(ModerationItemStatus.ChangesRequested, VersionReviewStatus.ChangesRequested)]
    [InlineData(ModerationItemStatus.Rejected, VersionReviewStatus.Rejected)]
    public async Task ReturnedOrWithdrawnVersion_StaysImmutable_RevisionIsEditable(ModerationItemStatus status, VersionReviewStatus review)
    {
        h.Stories[0].IsPublished = false; h.Versions[0].Moderation.ReviewStatus = review;
        h.Items.Add(new()
        {
            Id = 1,
            ItemType = ModerationItemType.PublicStoryReview,
            StoryId = StoryId,
            StoryVersionId = VersionId,
            Status = status,
            CreatedByUserId = Creator
        });
        await Assert.ThrowsAsync<ConflictException>(() => CreatorPublicationGuard.EnsureWritableAsync(h.UnitOfWork.Object, StoryId, VersionId, default));
        var revision = await service.CreateRevisionAsync(Creator, StoryId, new() { SourceVersionId = VersionId });
        await CreatorPublicationGuard.EnsureWritableAsync(h.UnitOfWork.Object, StoryId, revision.VersionId, default);
        Assert.Equal(review, h.Versions.Single(x => x.Id == VersionId).Moderation.ReviewStatus);
    }

    [Theory]
    [InlineData(ModerationItemStatus.Pending)]
    [InlineData(ModerationItemStatus.Claimed)]
    public async Task OpenSubmission_BlocksRevisionAndAllArtifactUpdates(ModerationItemStatus status)
    {
        h.Stories[0].IsPublished = false; h.Versions[0].Moderation.ReviewStatus = VersionReviewStatus.Pending;
        h.Items.Add(new() { Id = 1, ItemType = ModerationItemType.PublicStoryReview, StoryId = StoryId, StoryVersionId = VersionId, Status = status });
        var review = new StoryReviewService(h.UnitOfWork.Object, new Mock<IAIStoryGenerationClient>(MockBehavior.Strict).Object, new InMemoryProposalCache());
        await Assert.ThrowsAsync<ConflictException>(() => review.UpdateVocabularyAsync(Creator, StoryId, new() { VersionId = VersionId }));
        await Assert.ThrowsAsync<ConflictException>(() => review.UpdateQuizAsync(Creator, StoryId, new() { VersionId = VersionId }));
        await Assert.ThrowsAsync<ConflictException>(() => service.CreateRevisionAsync(Creator, StoryId, new() { SourceVersionId = VersionId }));
        Assert.Single(h.Versions);
    }

    [Fact]
    public async Task RemovalDecision_RequiresCurrentClaimRevisionAndOwnership()
    {
        var result = await Request();
        var claim = await queue.ClaimAsync(Moderator, result.ItemId!.Value);
        await Assert.ThrowsAsync<ConflictException>(() => service.DecideRemovalAsync(Moderator, result.ItemId.Value,
            new() { Approve = true, Reason = "Gá»¡", RowVersion = claim.RowVersion - 1 }));
        await Assert.ThrowsAsync<ForbiddenException>(() => service.CreateRevisionAsync(PublicStoryReviewHarness.OtherModeratorId, StoryId,
            new() { SourceVersionId = VersionId }));
    }

    [Fact]
    public async Task Revision_copies_listening_interactions_in_order_without_scene_binding()
    {
        h.Stories[0].IsPublished = false; h.Versions[0].Moderation.ReviewStatus = VersionReviewStatus.ChangesRequested;
        h.Items.Add(new()
        {
            Id = 1, ItemType = ModerationItemType.PublicStoryReview, StoryId = StoryId, StoryVersionId = VersionId,
            Status = ModerationItemStatus.ChangesRequested, CreatedByUserId = Creator
        });
        h.ListeningInteractions.Add(new() { Id = 7, StoryVersionId = VersionId, Type = ListeningInteractionType.Checkpoint, AnchorOffset = 9,
            TargetAge = 6, StorySceneId = 3, HotspotJson = """{"assetId":3}""", Kind = CheckpointKind.Emotion, Prompt = "first",
            SourceQuote = "q", SourceStart = 0, SourceEnd = 1, MatchFeedback = "ok" });
        h.ListeningInteractions.Add(new() { Id = 5, StoryVersionId = VersionId, Type = ListeningInteractionType.Checkpoint, AnchorOffset = 20, Prompt = "deleted", IsDeleted = true });
        h.ListeningInteractions.Add(new() { Id = 8, StoryVersionId = VersionId, Type = ListeningInteractionType.ProblemPlan,
            TargetAge = 10, AnchorOffset = 30, Prompt = "second", AcceptedOrdersJson = "[[1,2,3]]" });
        h.ListeningInteractions.Add(new() { Id = 9, StoryVersionId = VersionId, ParentStoryPackageId = 1, Prompt = "other package" });
        h.ListeningOptions.Add(new() { Id = 1, ListeningInteractionId = 7, SortOrder = 1, Text = "a", Feedback = "fa", IsMatch = true });
        h.ListeningOptions.Add(new() { Id = 2, ListeningInteractionId = 7, SortOrder = 2, Text = "old", IsDeleted = true });
        h.ListeningOptions.Add(new() { Id = 3, ListeningInteractionId = 8, SortOrder = 1, Text = "e1", CorrectOrder = 2, SourceQuote = "x",
            SourceStart = 3, SourceEnd = 4, ImageDescription = "img", Role = ListeningOptionRole.Card, HotspotJson = """{"assetId":4}""" });

        var revision = await service.CreateRevisionAsync(Creator, StoryId, new() { SourceVersionId = VersionId });

        var copied = h.ListeningInteractions.Where(x => x.StoryVersionId == revision.VersionId).OrderBy(x => x.Id).ToArray();
        Assert.Equal(["first", "second"], copied.Select(x => x.Prompt!).ToArray());
        Assert.Equal(new int?[] { 6, 10 }, copied.Select(x => x.TargetAge));
        Assert.Equal("[[1,2,3]]", copied[1].AcceptedOrdersJson);
        Assert.All(copied, x => Assert.Null(x.StorySceneId)); // scene thuộc version cũ; Phase 5 gắn lại
        Assert.All(copied, x => Assert.Null(x.HotspotJson));
        Assert.Equal((9, CheckpointKind.Emotion, "q", 0, 1, "ok"),
            (copied[0].AnchorOffset, copied[0].Kind!.Value, copied[0].SourceQuote, copied[0].SourceStart!.Value, copied[0].SourceEnd!.Value, copied[0].MatchFeedback));
        Assert.Equal(["a"], h.ListeningOptions.Where(x => x.ListeningInteractionId == copied[0].Id).Select(x => x.Text).ToArray());
        var eventOption = Assert.Single(h.ListeningOptions, x => x.ListeningInteractionId == copied[1].Id);
        Assert.Equal((2, "x", 3, 4, "img"), (eventOption.CorrectOrder!.Value, eventOption.SourceQuote, eventOption.SourceStart!.Value, eventOption.SourceEnd!.Value, eventOption.ImageDescription));
        Assert.Equal(ListeningOptionRole.Card, eventOption.Role);
        Assert.Null(eventOption.HotspotJson);
        Assert.Equal(4, h.ListeningInteractions.Count(x => x.StoryVersionId == VersionId)); // bản cũ giữ nguyên
    }

    [Fact]
    public async Task Revision_keeps_a_skipped_activity_skipped_and_restorable()
    {
        h.Stories[0].IsPublished = false; h.Versions[0].Moderation.ReviewStatus = VersionReviewStatus.ChangesRequested;
        h.Items.Add(new()
        {
            Id = 1, ItemType = ModerationItemType.PublicStoryReview, StoryId = StoryId, StoryVersionId = VersionId,
            Status = ModerationItemStatus.ChangesRequested, CreatedByUserId = Creator
        });
        h.ListeningInteractions.Add(new() { Id = 7, StoryVersionId = VersionId, Type = ListeningInteractionType.Checkpoint, TargetAge = 6, Prompt = "kept" });
        h.ListeningInteractions.Add(new() { Id = 8, StoryVersionId = VersionId, Type = ListeningInteractionType.RolePlay, TargetAge = 6, Prompt = "skipped" });
        h.ListeningOptions.Add(new() { Id = 1, ListeningInteractionId = 8, SortOrder = 1, Text = "a" });
        await ListeningSkips.SkipAsync(h.UnitOfWork.Object, new ListeningInteractionGenerator(h.UnitOfWork.Object, null!),
            StoryId, VersionId, Creator, 6, ListeningInteractionType.RolePlay, default);

        var revision = await service.CreateRevisionAsync(Creator, StoryId, new() { SourceVersionId = VersionId });

        var copied = h.ListeningInteractions.Where(x => x.StoryVersionId == revision.VersionId).ToArray();
        Assert.Equal("kept", Assert.Single(copied, x => !x.IsDeleted).Prompt);
        Assert.Contains((6, ListeningInteractionType.RolePlay), await ListeningSkips.LoadAsync(h.UnitOfWork.Object, revision.VersionId, default));
        await ListeningSkips.RestoreAsync(h.UnitOfWork.Object, StoryId, revision.VersionId, Creator, 6, ListeningInteractionType.RolePlay, default);
        var restored = Assert.Single(copied, x => x.Prompt == "skipped");
        Assert.False(restored.IsDeleted);
        Assert.Equal("a", Assert.Single(h.ListeningOptions, x => x.ListeningInteractionId == restored.Id && !x.IsDeleted).Text);
    }

    [Theory]
    [InlineData(6, "6-8")]
    [InlineData(9, "9-10")]
    public async Task ReturnedAiRevisionKeepsCompletedLearningByTargetAge(int age, string ageBand)
    {
        var story = h.Stories.Single();
        var source = h.Versions.Single();
        story.IsPublished = false;
        story.Source = StorySource.Ai;
        story.OutputMode = StoryOutputMode.Learning;
        story.AgeBand = ageBand;
        story.ListeningTargetAge = age;
        story.ModerationOutcome = StoryModerationOutcome.RequestEditAndResubmit;
        story.ModerationTargetVersionId = source.Id;
        source.Moderation.ReviewStatus = VersionReviewStatus.ChangesRequested;
        source.Content = string.Join("\n\n", Enumerable.Range(1, 8).Select(i => $"Lan kể cho Minh nghe câu chuyện số {i}."));
        h.Vocabulary.Add(new() { Id = 1, StoryVersionId = source.Id, Term = "truyện", Definition = "Câu chuyện" });
        h.Quizzes.Add(new() { Id = 1, StoryVersionId = source.Id, Question = "Ai kể chuyện?", CorrectAnswer = "Lan" });
        var plan = ListeningInteractionPlanner.Create(age, new StoryBlockParser().Parse(source.Content));
        Assert.NotEmpty(plan.Items);
        h.ListeningInteractions.AddRange(plan.Items.Select((item, index) => new ListeningInteraction
        {
            Id = index + 1, StoryVersionId = source.Id, Type = item.Type, TargetAge = age
        }));

        var revision = await service.CreateRevisionAsync(Creator, StoryId, new() { SourceVersionId = source.Id });
        var generation = new ContentGenerationService(h.UnitOfWork.Object, null!, null!, null!, null!, new());
        var progress = await generation.GetProgressAsync(Creator, StoryId);

        Assert.Equal(revision.VersionId, progress.StableStoryVersionId);
        Assert.Equal("content_review", progress.StoryStatus);
        Assert.True(progress.IsComplete);
        Assert.Empty(progress.MissingListeningAges);
    }

    [Fact]
    public async Task PublicationStatus_ExposesArchiveReasonAndContentReportDecision()
    {
        var now = DateTime.UtcNow;
        h.Stories[0].IsPublished = false;
        h.Stories[0].Status = StoryStatus.Rejected;
        h.Stories[0].ArchivedAt = now;
        h.Stories[0].ArchivedReason = ArchivedReason.Inappropriate;
        h.Items.Add(new ModerationItem
        {
            Id = 200,
            StoryId = StoryId,
            ItemType = ModerationItemType.ContentReport,
            Status = ModerationItemStatus.Archived,
            DecidedAt = now,
            DecisionReason = "Nội dung chưa phù hợp với trẻ nhỏ"
        });

        var status = await service.GetStatusAsync(Creator, StoryId);

        Assert.True(status.IsArchived);
        Assert.Equal(now, status.ArchivedAt);
        Assert.Equal("Inappropriate", status.ArchivedReason);
        Assert.Equal("ContentReport", status.LatestDecisionType);
        Assert.Equal("Archived", status.LatestDecisionStatus);
        Assert.Equal("Nội dung chưa phù hợp với trẻ nhỏ", status.LatestDecisionReason);
        Assert.Equal(now, status.LatestDecidedAt);
    }

    [Fact]
    public async Task PublicationStatus_ExposesPublicReviewApprovalAndChangesRequestedFeedback()
    {
        var approvedAt = DateTime.UtcNow.AddDays(-2);
        var rejectedAt = DateTime.UtcNow.AddHours(-1);
        h.Stories[0].IsPublished = false;
        h.Stories[0].Status = StoryStatus.Ready;
        h.Versions[0].Moderation.ReviewStatus = VersionReviewStatus.ChangesRequested;
        h.Items.Add(new ModerationItem
        {
            Id = 101,
            StoryId = StoryId,
            StoryVersionId = VersionId,
            ItemType = ModerationItemType.PublicStoryReview,
            Status = ModerationItemStatus.Approved,
            DecidedAt = approvedAt,
            DecisionReason = "Đạt chuẩn"
        });
        h.Items.Add(new ModerationItem
        {
            Id = 102,
            StoryId = StoryId,
            StoryVersionId = VersionId,
            ItemType = ModerationItemType.PublicStoryReview,
            Status = ModerationItemStatus.ChangesRequested,
            DecidedAt = rejectedAt,
            Feedback = "{\"generalNote\":\"Cần sửa lời thoại cảnh 2\",\"parts\":[{\"partType\":\"scene_text\",\"note\":\"Giảm độ dài câu\"}]}"
        });

        var status = await service.GetStatusAsync(Creator, StoryId);

        Assert.False(status.IsArchived);
        Assert.Equal("PublicStoryReview", status.LatestDecisionType);
        Assert.Equal("ChangesRequested", status.LatestDecisionStatus);
        Assert.Equal("Cần sửa lời thoại cảnh 2", status.LatestDecisionReason);
        Assert.Equal(rejectedAt, status.LatestDecidedAt);
        Assert.Contains("Giảm độ dài câu", status.ReviewFeedback);
    }

    [Fact]
    public async Task PublicationStatus_ExposesLatestRemovalDecisionReason()
    {
        var decidedAt = DateTime.UtcNow;
        h.Stories[0].IsPublished = false;
        h.Items.Add(new ModerationItem
        {
            Id = 150,
            StoryId = StoryId,
            StoryVersionId = VersionId,
            ItemType = ModerationItemType.PublicStoryRemoval,
            Status = ModerationItemStatus.Approved,
            DecidedAt = decidedAt,
            RemovedAt = decidedAt,
            DecisionReason = "Chấp thuận theo đề nghị tác giả"
        });

        var status = await service.GetStatusAsync(Creator, StoryId);

        Assert.Equal("PublicStoryRemoval", status.LatestDecisionType);
        Assert.Equal("Approved", status.LatestDecisionStatus);
        Assert.Equal("Chấp thuận theo đề nghị tác giả", status.LatestDecisionReason);
        Assert.Equal(decidedAt, status.LatestDecidedAt);
    }

    [Fact]
    public async Task PublicationStatus_ExposesPriorApprovalsRemovalHistoryAndAllowedActions_WhenRemovedAndLocked()
    {
        var approvedAt = DateTime.UtcNow.AddDays(-5);
        var removedAt = DateTime.UtcNow.AddHours(-2);
        h.Stories[0].IsPublished = false;
        h.Stories[0].Status = StoryStatus.Rejected;
        h.Stories[0].ArchivedAt = removedAt;
        h.Stories[0].ArchivedReason = ArchivedReason.Copyright;
        h.Stories[0].ModerationOutcome = StoryModerationOutcome.RemoveAndLock;
        h.Stories[0].ViolatedPartsJson = "[\"content\",\"cover\"]";
        h.Stories[0].ModerationTargetVersionId = VersionId;
        h.Items.Add(new ModerationItem
        {
            Id = 201,
            StoryId = StoryId,
            StoryVersionId = VersionId,
            ItemType = ModerationItemType.PublicStoryReview,
            Status = ModerationItemStatus.Approved,
            DecidedByUserId = Moderator,
            DecidedAt = approvedAt,
            DecisionOutcome = "Approved"
        });
        h.Items.Add(new ModerationItem
        {
            Id = 202,
            StoryId = StoryId,
            StoryVersionId = VersionId,
            TargetVersionId = VersionId,
            ItemType = ModerationItemType.ContentReport,
            Status = ModerationItemStatus.Archived,
            DecidedByUserId = Moderator,
            DecidedAt = removedAt,
            DecisionOutcome = "RemoveAndLock",
            ViolatedPartsJson = "[\"content\",\"cover\"]",
            DecisionReason = "Sao chép từ sách thiếu nhi."
        });

        var status = await service.GetStatusAsync(Creator, StoryId);

        Assert.True(status.IsLocked);
        Assert.Equal("RemoveAndLock", status.ModerationOutcome);
        Assert.Equal(["content", "cover"], status.ViolatedParts);
        Assert.Equal(VersionId, status.TargetVersionId);
        Assert.Equal(1, status.TargetVersionNo);
        Assert.False(status.AllowedActions.CanCreateRevision);
        Assert.True(status.AllowedActions.CanViewRemovalReason);
        Assert.False(status.AllowedActions.CanEditContent);
        Assert.False(status.AllowedActions.CanEditMedia);
        Assert.False(status.AllowedActions.CanEditCover);
        Assert.False(status.AllowedActions.CanSubmitReview);
        Assert.False(status.AllowedActions.CanResumeAi);
        Assert.False(status.AllowedActions.CanReuseIdea);
        Assert.True(status.AllowedActions.CanMoveToTrash);

        var prior = Assert.Single(status.PriorApprovals);
        Assert.Equal(201, prior.ItemId);
        Assert.Equal(VersionId, prior.VersionId);
        Assert.Equal(1, prior.VersionNo);
        Assert.Equal(approvedAt, prior.ApprovedAt);
        Assert.Equal("Nguyen Thi Lan", prior.DecidedByName);

        var removal = Assert.Single(status.RemovalHistory);
        Assert.Equal(202, removal.ItemId);
        Assert.Equal("ContentReport", removal.DecisionType);
        Assert.Equal("RemoveAndLock", removal.Outcome);
        Assert.Equal("Copyright", removal.ArchivedReason);
        Assert.Equal(["content", "cover"], removal.ViolatedParts);
        Assert.Equal(1, removal.TargetVersionNo);
        Assert.Equal("Sao chép từ sách thiếu nhi.", removal.Reason);
    }

    [Fact]
    public async Task PublicationStatus_LegacyArchivedStory_OverridesStalePublishedFlag()
    {
        h.Stories[0].IsPublished = true;
        h.Stories[0].Status = StoryStatus.Rejected;
        h.Stories[0].ArchivedAt = DateTime.UtcNow.AddDays(-10);
        h.Stories[0].ArchivedReason = ArchivedReason.SafetyConcern;
        h.Stories[0].ModerationOutcome = StoryModerationOutcome.None;

        var status = await service.GetStatusAsync(Creator, StoryId);

        Assert.True(status.IsLocked);
        Assert.False(status.IsPublished);
        Assert.Equal("RemoveAndLock", status.ModerationOutcome);
        Assert.False(status.AllowedActions.CanCreateRevision);
        Assert.True(status.AllowedActions.CanViewRemovalReason);
    }

    [Fact]
    public async Task CreateRevision_FromOlderVersion_CopiesItsContentAndLearning()
    {
        // Trạng thái: V1 (50) cũ, V2 (51) là bản hiện tại bị yêu cầu sửa.
        var v2 = h.CloneVersion(VersionId, 51);
        v2.Content = "Nội dung V2 bị báo cáo.";
        h.Versions.Single(v => v.Id == VersionId).Content = "Nội dung V1.";
        h.Quizzes.Add(new QuizItem { Id = 41, StoryVersionId = VersionId, Question = "Câu hỏi V1", CorrectAnswer = "A", Choices = "[\"A\",\"B\"]" });
        h.Stories[0].IsPublished = false;
        h.Stories[0].ModerationOutcome = StoryModerationOutcome.RequestEditAndResubmit;
        h.Stories[0].ModerationTargetVersionId = 51;
        v2.Moderation.ReviewStatus = VersionReviewStatus.ChangesRequested;

        await service.CreateRevisionAsync(Creator, StoryId, new CreatorRevisionRequest { SourceVersionId = VersionId });

        var revision = h.Versions.Single(v => v.IsCurrent);
        Assert.Equal("Nội dung V1.", revision.Content);
        Assert.Equal(VersionId, revision.BaseVersionId);
        Assert.Contains(h.Quizzes, q => q.StoryVersionId == revision.Id && q.Question == "Câu hỏi V1");
        Assert.False(v2.IsCurrent);
    }

    [Fact]
    public async Task CreateRevision_VersionOfAnotherStory_IsNotFound()
    {
        h.Stories[0].IsPublished = false;
        h.Stories[0].ModerationOutcome = StoryModerationOutcome.RequestEditAndResubmit;
        h.Stories[0].ModerationTargetVersionId = VersionId;
        h.Versions.Add(new StoryVersion { Id = 777, StoryId = 999, VersionNo = 1, Title = "x" });
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.CreateRevisionAsync(Creator, StoryId, new CreatorRevisionRequest { SourceVersionId = 777 }));
    }

    [Fact]
    public async Task CreateRevisionAsync_WhenModerationTargetIsStale_PreservesCurrentEdits()
    {
        h.Stories[0].IsPublished = false;
        h.Stories[0].Status = StoryStatus.Ready;
        h.Stories[0].ModerationOutcome = StoryModerationOutcome.RequestEditAndResubmit;
        h.Stories[0].ModerationTargetVersionId = VersionId;
        h.Stories[0].ViolatedPartsJson = "[\"content\"]";
        var v1 = h.Versions[0];
        v1.Content = "Nội dung V1 cần sửa.";
        v1.IsCurrent = false;
        var v2 = h.CloneVersion(VersionId, 51);
        v2.VersionNo = 2;
        v2.Content = "Bản nháp V2 khác.";
        v2.IsCurrent = true;

        var result = await service.CreateRevisionAsync(Creator, StoryId, new() { SourceVersionId = v2.Id });

        Assert.NotEqual(VersionId, result.VersionId);
        Assert.NotEqual(v2.Id, result.VersionId);
        Assert.False(v2.IsCurrent);
        var v3 = h.Versions.Single(v => v.Id == result.VersionId);
        Assert.True(v3.IsCurrent);
        Assert.Equal(3, v3.VersionNo);
        Assert.Equal(v2.Id, v3.BaseVersionId);
        Assert.Equal(v2.Content, v3.Content);
    }

    [Fact]
    public async Task LockedStory_BlocksCreateRevisionAndRequestRemoval_With409StoryRemovedAndLocked()
    {
        h.Stories[0].IsPublished = false;
        h.Stories[0].Status = StoryStatus.Rejected;
        h.Stories[0].ArchivedAt = DateTime.UtcNow.AddDays(-1);
        h.Stories[0].ModerationOutcome = StoryModerationOutcome.RemoveAndLock;

        var ex1 = await Assert.ThrowsAsync<ConflictException>(() =>
            service.CreateRevisionAsync(Creator, StoryId, new() { SourceVersionId = VersionId }));
        var ex2 = await Assert.ThrowsAsync<ConflictException>(() =>
            service.RequestRemovalAsync(Creator, StoryId, new() { Reason = "Gỡ" }));

        Assert.Equal("STORY_REMOVED_AND_LOCKED", ex1.ErrorCode);
        Assert.Equal("STORY_REMOVED_AND_LOCKED", ex2.ErrorCode);
    }

    [Fact]
    public async Task RequestEditAndResubmit_AfterCreatingRevision_SetsCanCreateRevisionFalseAndAllowsEditing()
    {
        h.Stories[0].IsPublished = false;
        h.Stories[0].Status = StoryStatus.Ready;
        h.Stories[0].ModerationOutcome = StoryModerationOutcome.RequestEditAndResubmit;
        h.Stories[0].ModerationTargetVersionId = VersionId;
        h.Stories[0].ViolatedPartsJson = "[\"content\"]";
        h.Versions[0].Moderation.ReviewStatus = VersionReviewStatus.ChangesRequested;

        var beforeRevision = await service.GetStatusAsync(Creator, StoryId);
        Assert.True(beforeRevision.AllowedActions.CanCreateRevision);
        Assert.False(beforeRevision.AllowedActions.CanEditContent);

        var revision = await service.CreateRevisionAsync(Creator, StoryId, new() { SourceVersionId = VersionId });

        var afterRevision = await service.GetStatusAsync(Creator, StoryId);
        Assert.Equal(revision.VersionId, afterRevision.VersionId);
        Assert.Equal("None", afterRevision.ReviewStatus);
        Assert.Equal("RequestEditAndResubmit", afterRevision.ModerationOutcome);
        Assert.False(afterRevision.AllowedActions.CanCreateRevision);
        Assert.True(afterRevision.AllowedActions.CanEditContent);
        Assert.True(afterRevision.AllowedActions.CanEditMedia);
        Assert.True(afterRevision.AllowedActions.CanResumeAi);
    }

    private void AddContentReport(int reportId, int itemId, ModerationItemStatus status, string? decisionReason = null)
    {
        h.Reports.Add(new ContentReport { Id = reportId, StoryId = StoryId, StoryVersionId = VersionId, ReporterUserId = 9001,
            Reason = ContentReportReason.SafetyConcern, Description = "mô tả riêng của phụ huynh", AttachmentUrl = "https://example.test/a",
            CreatedAt = DateTime.UtcNow.AddMinutes(-reportId) });
        h.Items.Add(new ModerationItem { Id = itemId, StoryId = StoryId, StoryVersionId = VersionId, ContentReportId = reportId,
            ItemType = ModerationItemType.ContentReport, Status = status, DecisionReason = decisionReason,
            DecidedAt = status is ModerationItemStatus.Pending or ModerationItemStatus.Claimed ? null : DateTime.UtcNow,
            ViolatedPartsJson = status == ModerationItemStatus.ChangesRequested ? "[\"content\"]" : null });
    }

    [Fact]
    public async Task OpenContentReport_BlocksRemovalRequestAndRevision_AndShowsInStatus()
    {
        AddContentReport(1, 201, ModerationItemStatus.Claimed);

        var removal = await Assert.ThrowsAsync<ConflictException>(Request);
        Assert.Equal("CONTENT_REPORT_UNDER_REVIEW", removal.Message);
        var status = await service.GetStatusAsync(Creator, StoryId);
        Assert.True(status.HasOpenContentReport);
        Assert.False(status.AllowedActions.CanCreateRevision);
    }

    [Fact]
    public async Task DecidedContentReport_DoesNotBlockRemovalRequest()
    {
        AddContentReport(1, 201, ModerationItemStatus.Dismissed, "Không vi phạm");

        await Request();

        Assert.False((await service.GetStatusAsync(Creator, StoryId)).HasOpenContentReport);
    }

    [Fact]
    public async Task ListContentReports_MapsStatesAndHidesDecisionWhileUnderReview()
    {
        AddContentReport(1, 201, ModerationItemStatus.Pending);
        AddContentReport(2, 202, ModerationItemStatus.ChangesRequested, "Sửa cảnh 2");
        AddContentReport(3, 203, ModerationItemStatus.Dismissed, "Không vi phạm");

        var list = await service.ListContentReportsAsync(Creator);

        Assert.Equal(new[] { 1, 2, 3 }, list.Select(x => x.ReportId));
        Assert.Equal(new[] { "UnderReview", "ChangesRequested", "Dismissed" }, list.Select(x => x.State));
        Assert.Null(list[0].DecisionReason);
        Assert.Null(list[0].DecidedAt);
        Assert.Equal("Sửa cảnh 2", list[1].DecisionReason);
        Assert.Equal(new[] { "content" }, list[1].ViolatedParts);
        Assert.Equal("SafetyConcern", list[2].Reason);
        Assert.Equal(h.Versions[0].VersionNo, list[2].VersionNo);
        var json = JsonSerializer.Serialize(list);
        Assert.DoesNotContain("mô tả riêng", json);
        Assert.DoesNotContain("example.test", json);
        // Id người báo cáo không được lộ; không so chuỗi con thô vì mốc thời gian (7 chữ số thập phân) thỉnh thoảng chứa "9001".
        Assert.DoesNotMatch(@"(?<![\d.])9001(?!\d)", json);
    }

    [Fact]
    public async Task ListContentReports_OnlyReturnsOwnStories_AndRejectsNonCreator()
    {
        AddContentReport(1, 201, ModerationItemStatus.Pending);
        h.Stories[0].AuthorUserId = Creator + 999;

        Assert.Empty(await service.ListContentReportsAsync(Creator));
        await Assert.ThrowsAsync<ForbiddenException>(() => service.ListContentReportsAsync(Moderator));
    }

    private ModerationReviewFinding GivenChangesRequestedWithFinding()
    {
        h.Stories[0].IsPublished = false;
        h.Items.Add(new ModerationItem
        {
            Id = 120, ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.ChangesRequested,
            StoryId = StoryId, StoryVersionId = VersionId, DecidedAt = DateTime.UtcNow
        });
        var finding = new ModerationReviewFinding
        {
            Id = 1, ModerationItemId = 120, StoryId = StoryId, StoryVersionId = VersionId, PartType = "metadata",
            Note = "Đổi tiêu đề", TargetSnapshotJson = "{\"title\":\"Cũ\"}", CreatedByUserId = Moderator
        };
        h.Findings.Add(finding);
        return finding;
    }

    [Fact]
    public async Task ListFindings_ReturnsLatestRoundWithoutModeratorId()
    {
        GivenChangesRequestedWithFinding().VerdictByUserId = Moderator;
        var list = await service.ListFindingsAsync(Creator, StoryId);
        var dto = Assert.Single(list);
        Assert.Equal("Cũ", dto.Snapshot.GetProperty("title").GetString());
        var json = JsonSerializer.Serialize(dto);
        Assert.DoesNotContain("CreatedByUserId", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("VerdictByUserId", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ListFindings_SignsSceneMediaUrls_ForTheCreator()
    {
        var finding = GivenChangesRequestedWithFinding();
        finding.PartType = "scene_image";
        finding.TargetSnapshotJson = "{\"sceneIndex\":1,\"mediaAssetId\":7,\"url\":\"stories/10/scene-1.png\"}";
        var storage = new Mock<StoryPlatform.Application.Features.MediaStorage.Interfaces.IMediaStorage>();
        storage.Setup(x => x.GetSignedUrlAsync("stories/10/scene-1.png", It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("https://signed.example/scene-1.png?sig=1");
        var sut = new CreatorPublicationService(h.UnitOfWork.Object, queue, h.Audit.Object, mediaStorage: storage.Object);

        var dto = Assert.Single(await sut.ListFindingsAsync(Creator, StoryId));

        Assert.Equal("https://signed.example/scene-1.png?sig=1", dto.Snapshot.GetProperty("url").GetString());
        Assert.Equal(7, dto.Snapshot.GetProperty("mediaAssetId").GetInt32());
        Assert.Contains("stories/10/scene-1.png", finding.TargetSnapshotJson); // bản lưu trong DB giữ nguyên đường dẫn gốc
    }

    [Fact]
    public async Task ListFindings_ResolvesCoverReference_ForTheCreator()
    {
        var finding = GivenChangesRequestedWithFinding();
        finding.PartType = "cover";
        finding.TargetSnapshotJson = "{\"coverImageUrl\":\"scene:7#crop=1\"}";
        var covers = new Mock<StoryPlatform.Application.Features.Stories.Interfaces.IStoryCoverResolver>();
        covers.Setup(x => x.ResolveOriginalAsync(It.IsAny<IEnumerable<string?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Func<string?, string?>)(value => value == "scene:7#crop=1" ? "https://cover.test/7?crop=1" : value));
        var sut = new CreatorPublicationService(h.UnitOfWork.Object, queue, h.Audit.Object, covers: covers.Object);

        var dto = Assert.Single(await sut.ListFindingsAsync(Creator, StoryId));

        Assert.Equal("https://cover.test/7?crop=1", dto.Snapshot.GetProperty("coverImageUrl").GetString());
        Assert.Contains("scene:7#crop=1", finding.TargetSnapshotJson); // bản lưu trong DB giữ nguyên
    }

    [Fact]
    public async Task ListFindings_OtherCreator_IsNotFound()
    {
        GivenChangesRequestedWithFinding();
        h.Users.Add(new UserAccount { Id = 21, Username = "other", Email = "o@example.com", Role = UserRole.ContentCreator, Status = AccountStatus.Active });
        await Assert.ThrowsAsync<NotFoundException>(() => service.ListFindingsAsync(21, StoryId));
    }

    [Fact]
    public async Task RespondToFinding_ExplainedWithoutText_IsBadRequest()
    {
        GivenChangesRequestedWithFinding();
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => service.RespondToFindingAsync(Creator, StoryId, 1,
            new FindingResponseRequest { Response = FindingCreatorResponse.Explained }));
        Assert.Equal("FINDING_RESPONSE_TEXT_REQUIRED", ex.Message);
    }

    [Fact]
    public async Task RespondToFinding_Fixed_SavesAndCanBeChanged()
    {
        GivenChangesRequestedWithFinding();
        await service.RespondToFindingAsync(Creator, StoryId, 1, new FindingResponseRequest { Response = FindingCreatorResponse.Fixed, Text = "Đã đổi" });
        var dto = await service.RespondToFindingAsync(Creator, StoryId, 1, new FindingResponseRequest { Response = FindingCreatorResponse.Explained, Text = "Giữ vì ..." });
        Assert.Equal(FindingCreatorResponse.Explained, h.Findings[0].CreatorResponse);
        Assert.Equal("Giữ vì ...", h.Findings[0].CreatorResponseText);
        Assert.NotNull(h.Findings[0].RespondedAt);
        Assert.Equal(FindingCreatorResponse.Explained, dto.CreatorResponse);
    }

    [Theory]
    [InlineData("scene_image", StoryStatus.ContentReview, true)]
    [InlineData("scene_audio", StoryStatus.ContentReview, true)]
    [InlineData("scene_image", StoryStatus.Ready, false)] // vẫn là bản bị yêu cầu sửa
    public async Task RespondToFinding_FixedMediaBeforeRevisionReachesMedia_IsBadRequest(string partType, StoryStatus status, bool hasRevision)
    {
        GivenMediaFinding(partType, status, hasRevision);
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => service.RespondToFindingAsync(Creator, StoryId, 1,
            new FindingResponseRequest { Response = FindingCreatorResponse.Fixed }));
        Assert.Equal("FINDING_MEDIA_NOT_READY", ex.Message);
        Assert.Null(h.Findings[0].CreatorResponse);
    }

    [Theory]
    [InlineData(StoryStatus.MediaReview, FindingCreatorResponse.Fixed, true)]
    [InlineData(StoryStatus.Ready, FindingCreatorResponse.Fixed, true)]
    [InlineData(StoryStatus.ContentReview, FindingCreatorResponse.Explained, false)]
    public async Task RespondToFinding_MediaFinding_AllowsFixedAtMediaStepAndExplainedAnyTime(StoryStatus status, FindingCreatorResponse response, bool hasRevision)
    {
        GivenMediaFinding("scene_image", status, hasRevision);
        await service.RespondToFindingAsync(Creator, StoryId, 1, new FindingResponseRequest { Response = response, Text = "Ghi chú" });
        Assert.Equal(response, h.Findings[0].CreatorResponse);
    }

    private void GivenMediaFinding(string partType, StoryStatus status, bool hasRevision)
    {
        var finding = GivenChangesRequestedWithFinding();
        finding.PartType = partType;
        h.Stories[0].Status = status;
        // Có bản sửa mới: mục lỗi thuộc về phiên bản cũ, không còn là phiên bản hiện tại.
        if (hasRevision) finding.StoryVersionId = h.Versions[0].Id + 1000;
    }

    [Fact]
    public async Task RespondToFinding_AfterResubmission_IsConflict()
    {
        GivenChangesRequestedWithFinding();
        h.Items.Add(new ModerationItem { Id = 121, ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.Pending,
            StoryId = StoryId, StoryVersionId = VersionId, PreviousItemId = 120, IsResubmission = true });
        var ex = await Assert.ThrowsAsync<ConflictException>(() => service.RespondToFindingAsync(Creator, StoryId, 1,
            new FindingResponseRequest { Response = FindingCreatorResponse.Fixed }));
        Assert.Equal("FINDING_NOT_EDITABLE", ex.Message);
    }

    [Fact]
    public async Task RespondToFinding_AfterResubmissionWasWithdrawn_IsEditableAgain()
    {
        GivenChangesRequestedWithFinding();
        h.Items.Add(new ModerationItem { Id = 121, ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.Withdrawn,
            StoryId = StoryId, StoryVersionId = VersionId, PreviousItemId = 120, IsResubmission = true, DecidedAt = DateTime.UtcNow });

        var dto = await service.RespondToFindingAsync(Creator, StoryId, 1,
            new FindingResponseRequest { Response = FindingCreatorResponse.Fixed, Text = "Đã đổi" });

        Assert.Equal(FindingCreatorResponse.Fixed, dto.CreatorResponse);
        Assert.Equal(FindingCreatorResponse.Fixed, h.Findings[0].CreatorResponse);
    }

    [Fact]
    public async Task RespondToFinding_OtherCreator_IsForbiddenOrNotFound()
    {
        GivenChangesRequestedWithFinding();
        h.Users.Add(new UserAccount { Id = 21, Username = "other", Email = "o@example.com", Role = UserRole.ContentCreator, Status = AccountStatus.Active });
        await Assert.ThrowsAnyAsync<AppException>(() => service.RespondToFindingAsync(21, StoryId, 1,
            new FindingResponseRequest { Response = FindingCreatorResponse.Fixed }));
        Assert.Null(h.Findings[0].CreatorResponse);
    }

    [Fact]
    public async Task PublicationStatus_CountsFindings()
    {
        GivenChangesRequestedWithFinding().CreatorResponse = FindingCreatorResponse.Fixed;
        var status = await service.GetStatusAsync(Creator, StoryId);
        Assert.Equal(1, status.FindingCount);
        Assert.Equal(1, status.AnsweredFindingCount);
    }

    [Fact]
    public async Task ListContentReports_CountsFindingsOfDecidedItem()
    {
        AddContentReport(1, 201, ModerationItemStatus.ChangesRequested, "Sửa");
        AddContentReport(2, 202, ModerationItemStatus.Pending);
        h.Findings.Add(new ModerationReviewFinding { Id = 1, ModerationItemId = 201, StoryId = StoryId, StoryVersionId = VersionId,
            PartType = "metadata", Note = "a", TargetSnapshotJson = "{}", CreatorResponse = FindingCreatorResponse.Fixed });
        h.Findings.Add(new ModerationReviewFinding { Id = 2, ModerationItemId = 201, StoryId = StoryId, StoryVersionId = VersionId,
            PartType = "cover", Note = "b", TargetSnapshotJson = "{}" });

        var list = await service.ListContentReportsAsync(Creator);

        var decided = list.Single(x => x.ReportId == 1);
        Assert.Equal(2, decided.FindingCount);
        Assert.Equal(1, decided.AnsweredFindingCount);
        var open = list.Single(x => x.ReportId == 2);
        Assert.Equal(0, open.FindingCount);
        Assert.Equal(0, open.AnsweredFindingCount);
    }

    private ModerationItem GivenKeptPublicReport(bool withDue = true)
    {
        var story = h.Stories[0];
        story.IsPublished = true;
        story.ModerationOutcome = StoryModerationOutcome.RequestEditAndResubmit;
        story.ModerationTargetVersionId = VersionId;
        h.Versions[0].Moderation.ReviewStatus = VersionReviewStatus.ChangesRequested;
        var item = new ModerationItem
        {
            Id = 210, StoryId = StoryId, StoryVersionId = VersionId, ItemType = ModerationItemType.ContentReport,
            Status = ModerationItemStatus.ChangesRequested, DecidedAt = DateTime.UtcNow.AddDays(-1),
            RevisionDueAt = withDue ? DateTime.UtcNow.AddDays(13) : null
        };
        h.Items.Add(item);
        return item;
    }

    [Fact]
    public async Task CreateRevision_KeptPublicForMinorRevision_AllowsAndUnpublishesAtStart()
    {
        GivenKeptPublicReport();

        var status = await service.GetStatusAsync(Creator, StoryId);
        Assert.True(status.AllowedActions.CanCreateRevision);

        var result = await service.CreateRevisionAsync(Creator, StoryId, new() { SourceVersionId = VersionId });

        var story = h.Stories[0];
        Assert.False(story.IsPublished);
        Assert.NotNull(story.UnpublishedAt);
        Assert.Null(story.ChildVisibleAt);
        Assert.Equal(2, h.Versions.Count(v => v.StoryId == StoryId));
        h.Audit.Verify(a => a.LogAsync(Creator, "CreatorRevisionStartedWhilePublic", It.IsAny<string>(), It.IsAny<int>(),
            It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
        h.UnitOfWork.Verify(x => x.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
        Assert.NotNull(result);
    }

    [Fact]
    public async Task CreateRevision_PublishedWithoutMinorRevisionDue_StillRequiresModeratorRemoval()
    {
        GivenKeptPublicReport(withDue: false);
        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            service.CreateRevisionAsync(Creator, StoryId, new() { SourceVersionId = VersionId }));
        Assert.Equal("MODERATOR_REMOVAL_REQUIRED", ex.Message);
        Assert.True(h.Stories[0].IsPublished);
    }

    [Fact]
    public async Task CreateRevision_PublishedAfterSafetyOrOtherOutcome_StillBlocked()
    {
        h.Stories[0].IsPublished = true; // truyện công khai bình thường, không có yêu cầu sửa nào
        await Assert.ThrowsAsync<ConflictException>(() =>
            service.CreateRevisionAsync(Creator, StoryId, new() { SourceVersionId = VersionId }));
        Assert.False((await service.GetStatusAsync(Creator, StoryId)).AllowedActions.CanCreateRevision);
    }

    [Fact]
    public async Task PublicationStatus_KeptPublicReport_ExposesRevisionDueAt()
    {
        var item = GivenKeptPublicReport();
        var status = await service.GetStatusAsync(Creator, StoryId);
        Assert.Equal(item.RevisionDueAt, status.RevisionDueAt);
    }

    [Fact]
    public async Task PublicationStatus_NoMinorRevisionRequest_RevisionDueAtIsNull()
    {
        Assert.Null((await service.GetStatusAsync(Creator, StoryId)).RevisionDueAt);
    }

    [Fact]
    public async Task PublicationStatus_AfterLaterApproval_RevisionDueAtIsNull()
    {
        var item = GivenKeptPublicReport();
        h.Items.Add(new ModerationItem { Id = 211, StoryId = StoryId, StoryVersionId = VersionId,
            ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.Approved,
            DecidedAt = item.DecidedAt!.Value.AddHours(1), PreviousItemId = item.Id });
        Assert.Null((await service.GetStatusAsync(Creator, StoryId)).RevisionDueAt);
    }

    [Fact]
    public async Task ListContentReports_ExposesOnlyLatestDeadline()
    {
        AddContentReport(1, 201, ModerationItemStatus.ChangesRequested, "Sửa");
        var item = h.Items.Single();
        item.RevisionDueAt = DateTime.UtcNow.AddDays(10);
        Assert.Equal(item.RevisionDueAt, Assert.Single(await service.ListContentReportsAsync(Creator)).RevisionDueAt);
    }

    [Fact]
    public async Task PublicationStatus_EarlyRemovalDoesNotBecomeExpiryAfterDeadline()
    {
        var item = GivenKeptPublicReport();
        item.RevisionDueAt = DateTime.UtcNow.AddHours(-1);
        h.Stories[0].IsPublished = false;
        h.Stories[0].UnpublishedAt = item.RevisionDueAt.Value.AddHours(-1);
        Assert.False((await service.GetStatusAsync(Creator, StoryId)).RevisionExpiredUnpublished);
        h.Stories[0].UnpublishedAt = item.RevisionDueAt.Value.AddMinutes(1);
        Assert.True((await service.GetStatusAsync(Creator, StoryId)).RevisionExpiredUnpublished);
    }

    /// <summary>Trạng thái "bị gỡ vì quá hạn" thật: yêu cầu sửa Nhẹ, truyện bị gỡ sau hạn, bản bị yêu cầu sửa vẫn là bản hiện tại.</summary>
    private ModerationItem GivenExpiredUnpublished()
    {
        var item = GivenKeptPublicReport();
        item.RevisionDueAt = DateTime.UtcNow.AddHours(-1);
        h.Stories[0].IsPublished = false;
        h.Stories[0].UnpublishedAt = item.RevisionDueAt.Value.AddMinutes(1);
        return item;
    }

    [Fact]
    public async Task PublicationStatus_GenuineExpiry_IsFlagged()
    {
        GivenExpiredUnpublished();
        Assert.True((await service.GetStatusAsync(Creator, StoryId)).RevisionExpiredUnpublished);
    }

    [Fact]
    public async Task PublicationStatus_RevisionStartedAfterDeadline_IsNotFlaggedAsExpiry()
    {
        GivenExpiredUnpublished();
        h.Versions[0].IsCurrent = false;
        h.Versions.Add(new StoryVersion { Id = VersionId + 100, StoryId = StoryId, VersionNo = 2, IsCurrent = true });
        Assert.False((await service.GetStatusAsync(Creator, StoryId)).RevisionExpiredUnpublished);
    }

    [Fact]
    public async Task PublicationStatus_RemovedAndLockedAfterDeadline_IsNotFlaggedAsExpiry()
    {
        GivenExpiredUnpublished();
        h.Stories[0].ModerationOutcome = StoryModerationOutcome.RemoveAndLock;
        Assert.False((await service.GetStatusAsync(Creator, StoryId)).RevisionExpiredUnpublished);
    }

    [Fact]
    public async Task PublicationStatus_ApprovedRemovalAfterDeadline_IsNotFlaggedAsExpiry()
    {
        var item = GivenExpiredUnpublished();
        h.Items.Add(new ModerationItem { Id = 212, StoryId = StoryId, StoryVersionId = VersionId,
            ItemType = ModerationItemType.PublicStoryRemoval, Status = ModerationItemStatus.Approved,
            DecidedAt = item.RevisionDueAt!.Value.AddMinutes(1), RemovedAt = item.RevisionDueAt.Value.AddMinutes(1) });
        Assert.False((await service.GetStatusAsync(Creator, StoryId)).RevisionExpiredUnpublished);
    }

    [Fact]
    public async Task PublicationStatus_ApprovedRemovalBeforeDeadline_DoesNotHideExpiry()
    {
        var item = GivenExpiredUnpublished();
        h.Items.Add(new ModerationItem { Id = 212, StoryId = StoryId, StoryVersionId = VersionId,
            ItemType = ModerationItemType.PublicStoryRemoval, Status = ModerationItemStatus.Approved,
            DecidedAt = item.RevisionDueAt!.Value.AddDays(-3), RemovedAt = item.RevisionDueAt.Value.AddDays(-3) });
        Assert.True((await service.GetStatusAsync(Creator, StoryId)).RevisionExpiredUnpublished);
    }

    private void GivenExpiredUnpublishedReportInList()
    {
        AddContentReport(1, 201, ModerationItemStatus.ChangesRequested, "Sửa");
        var item = h.Items.Single(x => x.Id == 201);
        item.RevisionDueAt = DateTime.UtcNow.AddHours(-1);
        var story = h.Stories[0];
        story.IsPublished = false;
        story.UnpublishedAt = item.RevisionDueAt.Value.AddMinutes(1);
        story.ModerationTargetVersionId = VersionId;
    }

    [Fact]
    public async Task ListContentReports_GenuineExpiry_IsFlagged()
    {
        GivenExpiredUnpublishedReportInList();
        Assert.True(Assert.Single(await service.ListContentReportsAsync(Creator)).RevisionExpiredUnpublished);
    }

    [Fact]
    public async Task ListContentReports_RevisionStartedAfterDeadline_IsNotFlaggedAsExpiry()
    {
        GivenExpiredUnpublishedReportInList();
        h.Versions[0].IsCurrent = false;
        h.Versions.Add(new StoryVersion { Id = VersionId + 100, StoryId = StoryId, VersionNo = 2, IsCurrent = true });
        Assert.False(Assert.Single(await service.ListContentReportsAsync(Creator)).RevisionExpiredUnpublished);
    }

    [Fact]
    public async Task ListContentReports_RemovedAndLockedOrApprovedRemovalAfterDeadline_IsNotFlaggedAsExpiry()
    {
        GivenExpiredUnpublishedReportInList();
        var due = h.Items.Single(x => x.Id == 201).RevisionDueAt!.Value;
        h.Items.Add(new ModerationItem { Id = 212, StoryId = StoryId, StoryVersionId = VersionId,
            ItemType = ModerationItemType.PublicStoryRemoval, Status = ModerationItemStatus.Approved,
            DecidedAt = due.AddMinutes(1), RemovedAt = due.AddMinutes(1) });
        Assert.False(Assert.Single(await service.ListContentReportsAsync(Creator)).RevisionExpiredUnpublished);

        h.Items.RemoveAll(x => x.Id == 212);
        h.Stories[0].ModerationOutcome = StoryModerationOutcome.RemoveAndLock;
        Assert.False(Assert.Single(await service.ListContentReportsAsync(Creator)).RevisionExpiredUnpublished);
    }
}
