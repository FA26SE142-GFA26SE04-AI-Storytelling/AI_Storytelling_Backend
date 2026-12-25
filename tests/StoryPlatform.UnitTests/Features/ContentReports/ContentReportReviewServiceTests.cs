using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Moq;
using StoryPlatform.Api.Controllers;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ContentReports.DTOs;
using StoryPlatform.Application.Features.ContentReports.Interfaces;
using StoryPlatform.Application.Features.ContentReports.Services;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.SystemSettings;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ContentReports;

public class ContentReportReviewServiceTests
{
    private readonly ContentReportHarness _h = new();
    private readonly Mock<IStoryArchiveConsequences> _consequences = new();
    private readonly ContentReportReviewService _sut;

    private const int Moderator = ContentReportHarness.ModeratorId;
    private const int PublicStory = ContentReportHarness.PublicStoryId;

    public ContentReportReviewServiceTests()
    {
        _sut = new ContentReportReviewService(
            _h.UnitOfWork.Object, _h.Audit.Object, _h.Notifications.Object, _consequences.Object);
    }

    private void AddScene(int sceneId, int versionId = 50, string text = "Gọi 0912345678 ngay")
    {
        _h.Scenes.Add(new StoryScene
        {
            Id = sceneId,
            StoryVersionId = versionId,
            SceneIndex = sceneId,
            TextRangeStart = 0,
            TextRangeEnd = 1,
            SceneText = text
        });
        _h.Beats.Add(new IllustrationBeat
        {
            Id = sceneId * 10,
            StorySceneId = sceneId,
            BeatOrder = 1,
            StartOffset = 0,
            EndOffset = 1,
            VisualFocus = "x"
        });
        _h.Assets.Add(new MediaAsset
        {
            Id = sceneId * 100,
            StoryVersionId = versionId,
            StorySceneId = sceneId,
            IllustrationBeatId = sceneId * 10,
            Type = MediaType.Illustration,
            Status = MediaStatus.Ready,
            Url = $"https://cdn.test/img{sceneId}.png"
        });
        _h.Segments.Add(new StorySegment
        {
            Id = sceneId * 1000,
            StorySceneId = sceneId,
            SegmentOrder = 1,
            StartOffset = 0,
            EndOffset = 1,
            TextContent = "x"
        });
        _h.Assets.Add(new MediaAsset
        {
            Id = sceneId * 100 + 1,
            StoryVersionId = versionId,
            StorySceneId = sceneId,
            StorySegmentId = sceneId * 1000,
            Type = MediaType.TtsAudio,
            Status = MediaStatus.Ready,
            Url = $"https://cdn.test/audio{sceneId}.mp3"
        });
    }

    private Task<ContentReportDetailDto> GetDetailAsync(int itemId, int actorId = Moderator) =>
        _sut.GetDetailAsync(actorId, itemId);

    private Task<ContentReportDecisionResultDto> DismissAsync(
        int itemId, string reason = "Không vi phạm", int actorId = Moderator) =>
        _sut.DismissAsync(actorId, itemId, new DismissReportRequestDto { Reason = reason });

    private Task<ContentReportDecisionResultDto> ArchiveAsync(
        int itemId,
        ArchivedReason archiveReason = ArchivedReason.SafetyConcern,
        string reason = "Có cảnh bạo lực",
        int actorId = Moderator) =>
        _sut.ArchiveAsync(actorId, itemId, new ArchiveReportRequestDto
        {
            ArchiveReason = archiveReason,
            Reason = reason
        });

    private void CaptureNotifications(
        List<(int Recipient, NotificationType Type, string? Payload)> sent) =>
        _h.Notifications
            .Setup(notification => notification.CreateAsync(
                It.IsAny<int>(),
                It.IsAny<NotificationType>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .Callback((int recipient, NotificationType type, string? payload, CancellationToken _) =>
                sent.Add((recipient, type, payload)));

    [Fact]
    public async Task GetDetailAsync_ReturnsReportStoryVersionAndMedia()
    {
        var item = _h.AddReportItem(ContentReportReason.Copyright);
        var report = _h.Reports.Single();
        report.AttachmentUrl = "https://example.com/nguon";
        AddScene(1);
        var version = _h.Versions.Single(existing => existing.Id == 50);
        version.Content = "Mở đầu. Kết thúc.";
        version.Lesson = "Biết chia sẻ";
        _h.ContentCategories.Add(new ContentCategory
        {
            Id = 5, Code = "friendship", DisplayName = "Tình bạn", Group = ContentCategoryGroup.LifeValue
        });
        _h.StoryCategories.Add(new StoryCategory
        {
            Id = 1, StoryId = PublicStory, ContentCategoryId = 5
        });
        _h.Quizzes.Add(new QuizItem
        {
            Id = 1,
            StoryVersionId = 50,
            Type = QuizType.TrueFalse,
            Question = "Đúng?",
            CorrectAnswer = "Đúng"
        });
        _h.Vocabulary.Add(new StoryVocabulary
        {
            Id = 1, StoryVersionId = 50, Term = "chia sẻ", Definition = "cùng dùng"
        });

        var detail = await GetDetailAsync(item.Id);

        Assert.Equal(item.Id, detail.ItemId);
        Assert.Equal(report.Id, detail.ReportId);
        Assert.Equal("Copyright", detail.Reason);
        Assert.Equal("https://example.com/nguon", detail.AttachmentUrl);
        Assert.Equal(PublicStory, detail.Story.StoryId);
        Assert.Equal("friendship", detail.Story.Labels.Single().Code);
        Assert.Equal("LifeValue", detail.Story.Labels.Single().Group);
        Assert.Equal(50, detail.Version!.VersionId);
        Assert.Equal("Mở đầu. Kết thúc.", detail.Version.Content);
        var scene = Assert.Single(detail.Scenes);
        Assert.Equal(["https://cdn.test/img1.png"], scene.ImageUrls);
        Assert.Equal(["https://cdn.test/audio1.mp3"], scene.AudioUrls);
        Assert.Equal("chia sẻ", detail.Vocabulary.Single().Term);
        Assert.Equal("Đúng", detail.Quizzes.Single().CorrectAnswer);
    }

    [Fact]
    public async Task GetDetailAsync_MasksSensitiveTextWithoutMaskingUrls()
    {
        var item = _h.AddReportItem(
            storyId: ContentReportHarness.PrivateStoryId, versionId: 60);
        _h.Children.Single().Nickname = "Bé Na";
        _h.Reports.Single().Description = "Bé Na gọi 0912345678";
        _h.Reports.Single().AttachmentUrl = "https://example.com/0912345678";
        var story = _h.Stories.Single(existing => existing.Id == ContentReportHarness.PrivateStoryId);
        story.Title = "Chuyến đi của Bé Na";
        var version = _h.Versions.Single(existing => existing.Id == 60);
        version.Content = "Bé Na gọi 0987654321 hoặc mail na@example.com";
        AddScene(1, 60, "Bé Na nói số 0912345678");
        _h.Quizzes.Add(new QuizItem
        {
            Id = 1,
            StoryVersionId = 60,
            Type = QuizType.ShortAnswer,
            Question = "Bé Na tên gì?",
            CorrectAnswer = "Bé Na"
        });

        var detail = await GetDetailAsync(item.Id);

        Assert.Equal("[tên bé] gọi [số điện thoại]", detail.Description);
        Assert.Equal("https://example.com/0912345678", detail.AttachmentUrl);
        Assert.Equal("Chuyến đi của [tên bé]", detail.Story.Title);
        Assert.Equal("[tên bé] gọi [số điện thoại] hoặc mail [email]", detail.Version!.Content);
        Assert.Equal("[tên bé] nói số [số điện thoại]", detail.Scenes.Single().Text);
        Assert.Equal("[tên bé] tên gì?", detail.Quizzes.Single().Question);
    }

    [Fact]
    public async Task GetDetailAsync_ShowsListeningMaskedAndWithoutDeletedRows()
    {
        var item = _h.AddReportItem(storyId: ContentReportHarness.PrivateStoryId, versionId: 60);
        _h.Children.Single().Nickname = "Bé Na";
        _h.ListeningInteractions.Add(new ListeningInteraction
        {
            Id = 1, StoryVersionId = 60, Type = ListeningInteractionType.Checkpoint, AnchorOffset = 10,
            Kind = CheckpointKind.Emotion, Prompt = "Bé Na thấy gì?", MatchFeedback = "Gọi 0912345678 nhé"
        });
        _h.ListeningInteractions.Add(new ListeningInteraction
        {
            Id = 2, StoryVersionId = 60, Type = ListeningInteractionType.RolePlay, AnchorOffset = 20, IsDeleted = true
        });
        _h.ListeningOptions.Add(new ListeningInteractionOption
        { Id = 11, ListeningInteractionId = 1, SortOrder = 2, Text = "Vui", Feedback = "Ý hay" });
        _h.ListeningOptions.Add(new ListeningInteractionOption
        { Id = 10, ListeningInteractionId = 1, SortOrder = 1, Text = "Bé Na sợ", Feedback = "Đúng rồi", IsMatch = true });

        var detail = await GetDetailAsync(item.Id);
        var listening = Assert.Single(detail.Listening);
        Assert.Equal("Checkpoint", listening.Type);
        Assert.Equal("Emotion", listening.Kind);
        Assert.Equal("[tên bé] thấy gì?", listening.Prompt);
        Assert.Equal("Gọi [số điện thoại] nhé", listening.MatchFeedback);
        Assert.Equal(new[] { "[tên bé] sợ", "Vui" }, listening.Options.Select(x => x.Text));
        Assert.True(listening.Options[0].IsMatch);
    }

    [Fact]
    public async Task GetDetailAsync_DoesNotExposeReporterOrChildProfile()
    {
        var item = _h.AddReportItem(
            storyId: ContentReportHarness.PrivateStoryId, versionId: 60);

        var json = JsonSerializer.Serialize(await GetDetailAsync(item.Id));

        Assert.DoesNotContain("parent_demo1", json);
        Assert.DoesNotContain("reporter", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ChildProfile", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(typeof(ContentReportDetailDto).GetProperties(),
            property => property.Name.Contains("Reporter", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetDetailAsync_MissingOrForeignVersion_ReturnsStoryWithoutVersionContent()
    {
        var withoutVersion = _h.AddReportItem(versionId: null);
        var first = await GetDetailAsync(withoutVersion.Id);
        Assert.Null(first.Version);
        Assert.Empty(first.Scenes);

        _h.Items.Clear();
        _h.Reports.Clear();
        var foreignVersion = _h.AddReportItem(versionId: 60);
        var second = await GetDetailAsync(foreignVersion.Id);
        Assert.Null(second.Version);
    }

    [Fact]
    public async Task GetDetailAsync_DeletedVersion_IsNotReturned()
    {
        var item = _h.AddReportItem();
        _h.Versions.Single(version => version.Id == 50).IsDeleted = true;

        var detail = await GetDetailAsync(item.Id);

        Assert.Null(detail.Version);
        Assert.Empty(detail.Scenes);
    }

    [Fact]
    public async Task GetDetailAsync_WritesAuditEveryTime()
    {
        var item = _h.AddReportItem();

        await GetDetailAsync(item.Id);
        await GetDetailAsync(item.Id);

        _h.Audit.Verify(audit => audit.LogAsync(
            Moderator,
            "ContentReportOpened",
            nameof(ModerationItem),
            item.Id,
            null,
            It.IsAny<object?>(),
            It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task GetDetailAsync_ReviewItemIsMarked()
    {
        var item = _h.AddReportItem();
        _h.Reports.Single().IsReviewItem = true;

        var detail = await GetDetailAsync(item.Id);

        Assert.True(detail.IsReviewItem);
    }

    [Fact]
    public async Task GetDetailAsync_ReviewItem_ShowsRequestingModerator()
    {
        var item = _h.AddReportItem(reporterId: ContentReportHarness.OtherModeratorId);
        _h.Reports.Single().IsReviewItem = true;

        var detail = await GetDetailAsync(item.Id);

        Assert.Equal(ContentReportHarness.OtherModeratorId, detail.RequestedByUserId);
        Assert.Equal("moderator_demo2", detail.RequestedByName);
    }

    [Fact]
    public async Task GetDetailAsync_ParentReport_DoesNotShowRequester()
    {
        var item = _h.AddReportItem();

        var detail = await GetDetailAsync(item.Id);

        Assert.Null(detail.RequestedByUserId);
        Assert.Null(detail.RequestedByName);
    }

    [Fact]
    public async Task GetDetailAsync_CreatorStory_ShowsStoryAuthor()
    {
        var item = _h.AddReportItem();

        var detail = await GetDetailAsync(item.Id);

        Assert.Equal(ContentReportHarness.CreatorId, detail.Story.AuthorUserId);
        Assert.Equal("creator_demo", detail.Story.AuthorName);
    }

    [Fact]
    public async Task GetDetailAsync_FamilyStory_DoesNotShowParentAuthor()
    {
        var item = _h.AddReportItem(storyId: ContentReportHarness.PrivateStoryId, versionId: 60);

        var detail = await GetDetailAsync(item.Id);

        Assert.Null(detail.Story.AuthorUserId);
        Assert.Null(detail.Story.AuthorName);
    }

    [Fact]
    public async Task GetDetailAsync_ClaimedBySomeoneElse_IsForbidden()
    {
        var item = _h.AddReportItem();

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            GetDetailAsync(item.Id, ContentReportHarness.OtherModeratorId));
    }

    [Fact]
    public async Task GetDetailAsync_ExpiredClaim_IsConflict()
    {
        var item = _h.AddReportItem();
        item.ClaimedAt = DateTime.UtcNow.AddHours(-2).AddMinutes(-1);

        await Assert.ThrowsAsync<ConflictException>(() => GetDetailAsync(item.Id));
    }

    [Fact]
    public async Task GetDetailAsync_UnclaimedItem_IsForbidden()
    {
        var item = _h.AddReportItem();
        item.Status = ModerationItemStatus.Pending;
        item.ClaimedByUserId = null;

        await Assert.ThrowsAsync<ForbiddenException>(() => GetDetailAsync(item.Id));
    }

    [Fact]
    public async Task GetDetailAsync_SuspendedModerator_IsForbidden()
    {
        var item = _h.AddReportItem();
        _h.Users.Single(user => user.Id == Moderator).Status = AccountStatus.Suspended;

        await Assert.ThrowsAsync<ForbiddenException>(() => GetDetailAsync(item.Id));
    }

    [Fact]
    public async Task GetDetailAsync_InvalidActorItemAndReportStates_AreRejected()
    {
        var item = _h.AddReportItem();
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            GetDetailAsync(item.Id, ContentReportHarness.ReporterId));

        item.ItemType = ModerationItemType.PublicStoryReview;
        await Assert.ThrowsAsync<BadRequestException>(() => GetDetailAsync(item.Id));

        item.ItemType = ModerationItemType.ContentReport;
        item.ContentReportId = null;
        await Assert.ThrowsAsync<BadRequestException>(() => GetDetailAsync(item.Id));

        item.ContentReportId = _h.Reports.Single().Id;
        _h.Reports.Single().Status = ContentReportStatus.ReviewedDismissed;
        await Assert.ThrowsAsync<ConflictException>(() => GetDetailAsync(item.Id));
    }

    [Fact]
    public async Task GetDetailAsync_UnknownOrDeletedItem_IsNotFound()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => GetDetailAsync(9999));

        var item = _h.AddReportItem();
        item.IsDeleted = true;
        await Assert.ThrowsAsync<NotFoundException>(() => GetDetailAsync(item.Id));
    }

    [Fact]
    public async Task GetDetailAsync_DeletedReport_IsNotFound()
    {
        var item = _h.AddReportItem();
        _h.Reports.Single().IsDeleted = true;

        await Assert.ThrowsAsync<NotFoundException>(() => GetDetailAsync(item.Id));
    }

    [Fact]
    public async Task DismissAsync_RecordsDecisionWithoutChangingStory()
    {
        var item = _h.AddReportItem(ContentReportReason.SafetyConcern);
        var result = await DismissAsync(item.Id, "  Không vi phạm  ");

        Assert.Equal("Dismissed", result.Decision);
        Assert.False(result.StoryArchived);
        Assert.Equal(ModerationItemStatus.Dismissed, item.Status);
        Assert.Equal(Moderator, item.DecidedByUserId);
        Assert.Equal("Không vi phạm", item.DecisionReason);
        Assert.Equal(1, item.RowVersion);
        var report = _h.Reports.Single();
        Assert.Equal(ContentReportStatus.ReviewedDismissed, report.Status);
        Assert.Equal(Moderator, report.ReviewedByUserId);
        Assert.NotNull(report.ResolvedAt);
        var story = _h.Stories.Single(existing => existing.Id == PublicStory);
        Assert.Equal(StoryStatus.Ready, story.Status);
        Assert.True(story.IsPublished);
    }

    [Fact]
    public async Task DismissAsync_NotifiesReporterAndCreatorWithoutPrivateDecisionData()
    {
        var item = _h.AddReportItem();
        var sent = new List<(int Recipient, NotificationType Type, string? Payload)>();
        CaptureNotifications(sent);

        await DismissAsync(item.Id, "Lý do riêng tư của kiểm duyệt viên");

        Assert.Equal(2, sent.Count);
        var creator = Assert.Single(sent, n => n.Recipient == ContentReportHarness.CreatorId);
        Assert.Equal(NotificationType.ContentModerationResult, creator.Type);
        using (var creatorJson = JsonDocument.Parse(creator.Payload!))
        {
            Assert.Equal("dismissed", creatorJson.RootElement.GetProperty("decision").GetString());
            Assert.Equal("ContentReport", creatorJson.RootElement.GetProperty("itemType").GetString());
        }
        Assert.DoesNotContain("Lý do riêng tư", creator.Payload);
        var notification = Assert.Single(sent, n => n.Recipient == ContentReportHarness.ReporterId);
        Assert.Equal(ContentReportHarness.ReporterId, notification.Recipient);
        Assert.Equal(NotificationType.ContentReportResolved, notification.Type);
        using var json = JsonDocument.Parse(notification.Payload!);
        Assert.Equal("ReviewedDismissed", json.RootElement.GetProperty("resolution").GetString());
        Assert.False(json.RootElement.TryGetProperty("moderatorId", out _));
        Assert.DoesNotContain("Lý do riêng tư", notification.Payload);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task DismissAsync_BlankReason_IsBadRequest(string? reason)
    {
        var item = _h.AddReportItem();

        await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.DismissAsync(Moderator, item.Id, new DismissReportRequestDto { Reason = reason! }));

        Assert.Equal(ModerationItemStatus.Claimed, item.Status);
        _h.UnitOfWork.Verify(unit =>
            unit.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DismissAsync_ReasonLengthIsValidated()
    {
        var item = _h.AddReportItem();
        await Assert.ThrowsAsync<BadRequestException>(() =>
            DismissAsync(item.Id, new string('a', 1001)));

        await DismissAsync(item.Id, new string('a', 1000));
        Assert.Equal(ModerationItemStatus.Dismissed, item.Status);
    }

    [Fact]
    public async Task DismissAsync_AuditsAndCommitsTransaction()
    {
        var item = _h.AddReportItem();

        await DismissAsync(item.Id);

        _h.Audit.Verify(audit => audit.LogAsync(
            Moderator,
            "ContentReportDismissed",
            nameof(ModerationItem),
            item.Id,
            It.IsAny<object?>(),
            It.IsAny<object?>(),
            It.IsAny<CancellationToken>()), Times.Once);
        _h.UnitOfWork.Verify(unit =>
            unit.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DismissAsync_NotificationFailure_RollsBack()
    {
        var item = _h.AddReportItem();
        _h.Notifications.Setup(notification => notification.CreateAsync(
                It.IsAny<int>(),
                It.IsAny<NotificationType>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => DismissAsync(item.Id));

        _h.UnitOfWork.Verify(unit =>
            unit.RollbackTransactionAsync(CancellationToken.None), Times.Once);
        _h.UnitOfWork.Verify(unit =>
            unit.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DismissAsync_InactiveReporter_IsStillCompletedWithoutNotification()
    {
        var item = _h.AddReportItem();
        _h.Users.Single(user => user.Id == ContentReportHarness.ReporterId).Status = AccountStatus.Suspended;

        await DismissAsync(item.Id);

        Assert.Equal(ModerationItemStatus.Dismissed, item.Status);
        _h.Notifications.Verify(notification => notification.CreateAsync(
            ContentReportHarness.ReporterId,
            It.IsAny<NotificationType>(),
            It.IsAny<string?>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Administrator_HoldingItem_CannotReadOrDecideReport()
    {
        var item = _h.AddReportItem();
        item.ClaimedByUserId = ContentReportHarness.AdminId;

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            GetDetailAsync(item.Id, ContentReportHarness.AdminId));
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            DismissAsync(item.Id, actorId: ContentReportHarness.AdminId));
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            ArchiveAsync(item.Id, actorId: ContentReportHarness.AdminId));

        Assert.Equal(ModerationItemStatus.Claimed, item.Status);
        Assert.Null(item.DecidedByUserId);
        Assert.Equal(ContentReportStatus.Pending, _h.Reports.Single().Status);
    }

    [Fact]
    public async Task DismissAsync_CalledTwice_SecondCallIsForbidden()
    {
        var item = _h.AddReportItem();
        await DismissAsync(item.Id);

        await Assert.ThrowsAsync<ForbiddenException>(() => DismissAsync(item.Id));
    }

    [Fact]
    public async Task DismissAsync_ClaimedBySomeoneElse_IsForbidden()
    {
        var item = _h.AddReportItem();

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            DismissAsync(item.Id, actorId: ContentReportHarness.OtherModeratorId));
    }

    [Fact]
    public async Task DismissAsync_ReviewItem_NotifiesItsModeratorReporter()
    {
        var item = _h.AddReportItem(reporterId: ContentReportHarness.OtherModeratorId);
        _h.Reports.Single().IsReviewItem = true;
        var sent = new List<(int Recipient, NotificationType Type, string? Payload)>();
        CaptureNotifications(sent);

        await DismissAsync(item.Id);

        Assert.Equal(ContentReportHarness.OtherModeratorId,
            Assert.Single(sent, n => n.Type == NotificationType.ContentReportResolved).Recipient);
    }

    [Fact]
    public async Task ArchiveAsync_AppliesTheArchiveConsequencesOnceWithTheDecisionData()
    {
        var item = _h.AddReportItem(ContentReportReason.SafetyConcern);
        var before = DateTime.UtcNow;

        await ArchiveAsync(item.Id, ArchivedReason.SafetyConcern);

        _consequences.Verify(c => c.ApplyAsync(
            It.Is<StoryArchiveContext>(context =>
                context.Story.Id == PublicStory
                && context.Reason == ArchivedReason.SafetyConcern
                && context.ActorUserId == Moderator
                && context.ReporterUserId == ContentReportHarness.ReporterId
                && context.Now >= before),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ArchiveAsync_AppliesConsequencesInsideTheTransactionAfterTheStoryIsArchived()
    {
        var item = _h.AddReportItem(ContentReportReason.Copyright);
        StoryStatus? storyStatusSeen = null;
        var inTransaction = false;
        _h.UnitOfWork.Setup(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()))
            .Callback(() => inTransaction = true).Returns(Task.CompletedTask);
        _consequences.Setup(c => c.ApplyAsync(It.IsAny<StoryArchiveContext>(), It.IsAny<CancellationToken>()))
            .Callback<StoryArchiveContext, CancellationToken>((context, _) =>
            {
                storyStatusSeen = context.Story.Status;
                Assert.True(inTransaction);
            })
            .Returns(Task.CompletedTask);

        await ArchiveAsync(item.Id, ArchivedReason.Copyright);

        Assert.Equal(StoryStatus.Rejected, storyStatusSeen);
    }

    [Fact]
    public async Task ArchiveAsync_StoryAlreadyArchived_DoesNotApplyTheConsequencesAgain()
    {
        var item = _h.AddReportItem(ContentReportReason.SafetyConcern);
        var story = _h.Stories.Single(existing => existing.Id == PublicStory);
        story.Status = StoryStatus.Rejected;
        story.ArchivedAt = DateTime.UtcNow.AddDays(-1);

        await ArchiveAsync(item.Id, ArchivedReason.SafetyConcern);

        _consequences.Verify(c => c.ApplyAsync(
            It.IsAny<StoryArchiveContext>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ArchiveAsync_RejectedWithoutRemovalMetadata_StillAppliesConsequences()
    {
        var item = _h.AddReportItem(ContentReportReason.SafetyConcern);
        var story = _h.Stories.Single(existing => existing.Id == PublicStory);
        story.Status = StoryStatus.Rejected;

        await ArchiveAsync(item.Id, ArchivedReason.SafetyConcern);

        Assert.NotNull(story.ArchivedAt);
        _consequences.Verify(c => c.ApplyAsync(
            It.IsAny<StoryArchiveContext>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DismissAsync_DoesNotApplyTheArchiveConsequences()
    {
        var item = _h.AddReportItem(ContentReportReason.Cultural);

        await DismissAsync(item.Id);

        _consequences.Verify(c => c.ApplyAsync(
            It.IsAny<StoryArchiveContext>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ArchiveAsync_ConsequencesFail_RollsTheWholeDecisionBack()
    {
        var item = _h.AddReportItem(ContentReportReason.SafetyConcern);
        _consequences.Setup(c => c.ApplyAsync(It.IsAny<StoryArchiveContext>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => ArchiveAsync(item.Id, ArchivedReason.SafetyConcern));

        _h.UnitOfWork.Verify(u => u.RollbackTransactionAsync(CancellationToken.None), Times.Once);
        _h.UnitOfWork.Verify(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
        _h.Notifications.Verify(n => n.CreateAsync(
            It.IsAny<int>(), It.IsAny<NotificationType>(), It.IsAny<string?>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ArchiveAsync_ArchivesStoryAndRecordsDecision()
    {
        var item = _h.AddReportItem(ContentReportReason.SafetyConcern);

        var result = await ArchiveAsync(item.Id, ArchivedReason.SafetyConcern);

        Assert.Equal("Archived", result.Decision);
        Assert.True(result.StoryArchived);
        Assert.Equal(ModerationItemStatus.Archived, item.Status);
        Assert.Equal(1, item.RowVersion);
        Assert.Equal(ContentReportStatus.ReviewedArchived, _h.Reports.Single().Status);
        var story = _h.Stories.Single(existing => existing.Id == PublicStory);
        Assert.Equal(StoryStatus.Rejected, story.Status);
        Assert.Equal(ArchivedReason.SafetyConcern, story.ArchivedReason);
        Assert.NotNull(story.ArchivedAt);
        Assert.False(story.IsDeleted);
        Assert.False(story.IsPublished);
        Assert.Null(story.ChildVisibleAt);
        Assert.Equal(StoryModerationOutcome.RemoveAndLock, story.ModerationOutcome);
    }

    [Fact]
    public async Task DecideStoryAsync_RequestEditAndResubmit_AlreadyUnpublishedStoryKeepsPreviousTimestamp()
    {
        var item = _h.AddReportItem(ContentReportReason.SafetyConcern);
        var story = _h.Stories.Single(x => x.Id == PublicStory);
        story.IsPublished = false;
        story.UnpublishedAt = new DateTime(2026, 11, 10, 2, 0, 0, DateTimeKind.Utc);

        await _sut.DecideStoryAsync(Moderator, item.Id, new ContentReportStoryDecisionDto
        {
            Outcome = StoryModerationOutcome.RequestEditAndResubmit,
            Parts = [new ChangeRequestPartDto { PartType = "metadata", Note = "Sửa" }],
            TargetVersionId = 50,
            Reason = "Cần chỉnh sửa nội dung."
        });

        Assert.Equal(new DateTime(2026, 11, 10, 2, 0, 0, DateTimeKind.Utc), story.UnpublishedAt);
    }

    [Theory]
    [InlineData(ArchivedReason.SafetyConcern)]
    [InlineData(ArchivedReason.Copyright)]
    [InlineData(ArchivedReason.Inappropriate)]
    public async Task ArchiveAsync_AcceptsModeratorArchiveReasons(ArchivedReason archiveReason)
    {
        var item = _h.AddReportItem();

        await ArchiveAsync(item.Id, archiveReason);

        Assert.Equal(archiveReason, _h.Stories.Single(existing => existing.Id == PublicStory).ArchivedReason);
    }

    [Theory]
    [InlineData(ArchivedReason.SupervisorPreference)]
    [InlineData((ArchivedReason)99)]
    public async Task ArchiveAsync_RejectsUnsupportedArchiveReason(ArchivedReason archiveReason)
    {
        var item = _h.AddReportItem();

        await Assert.ThrowsAsync<BadRequestException>(() => ArchiveAsync(item.Id, archiveReason));

        Assert.Equal(StoryStatus.Ready, _h.Stories.Single(existing => existing.Id == PublicStory).Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ArchiveAsync_BlankDecisionReason_IsBadRequest(string reason)
    {
        var item = _h.AddReportItem();

        await Assert.ThrowsAsync<BadRequestException>(() => ArchiveAsync(item.Id, reason: reason));

        Assert.Equal(ModerationItemStatus.Claimed, item.Status);
        Assert.Equal(StoryStatus.Ready, _h.Stories.Single(existing => existing.Id == PublicStory).Status);
        _h.UnitOfWork.Verify(unit =>
            unit.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ArchiveAsync_NotifiesReporterAndPublicStoryCreator()
    {
        var item = _h.AddReportItem();
        var sent = new List<(int Recipient, NotificationType Type, string? Payload)>();
        CaptureNotifications(sent);

        await ArchiveAsync(item.Id, ArchivedReason.Copyright, "Chi tiết nội bộ");

        Assert.Equal(2, sent.Count);
        Assert.Contains(sent, notification =>
            notification.Recipient == ContentReportHarness.ReporterId
            && notification.Type == NotificationType.ContentReportResolved);
        var creator = Assert.Single(sent,
            notification => notification.Recipient == ContentReportHarness.CreatorId);
        Assert.Equal(NotificationType.CreatorContentFlagged, creator.Type);
        using var json = JsonDocument.Parse(creator.Payload!);
        Assert.Equal("Copyright", json.RootElement.GetProperty("reason").GetString());
        Assert.DoesNotContain("Chi tiết nội bộ", creator.Payload);
    }

    [Fact]
    public async Task ArchiveAsync_PrivateStory_NotifiesAuthorWithArchivedByModeration()
    {
        var item = _h.AddReportItem(
            storyId: ContentReportHarness.PrivateStoryId,
            versionId: 60,
            reporterId: ContentReportHarness.OtherParentId);
        var sent = new List<(int Recipient, NotificationType Type, string? Payload)>();
        CaptureNotifications(sent);

        await ArchiveAsync(item.Id, ArchivedReason.Inappropriate);

        Assert.Contains(sent, notification =>
            notification.Recipient == ContentReportHarness.ReporterId
            && notification.Type == NotificationType.StoryArchivedByModeration);
        Assert.Contains(sent, notification =>
            notification.Recipient == ContentReportHarness.OtherParentId
            && notification.Type == NotificationType.ContentReportResolved);
    }

    [Fact]
    public async Task ArchiveAsync_WhenReporterIsAlsoAuthor_SendsOneResolutionNotification()
    {
        var item = _h.AddReportItem(
            storyId: ContentReportHarness.PrivateStoryId,
            versionId: 60,
            reporterId: ContentReportHarness.ReporterId);
        var sent = new List<(int Recipient, NotificationType Type, string? Payload)>();
        CaptureNotifications(sent);

        await ArchiveAsync(item.Id, ArchivedReason.Inappropriate);

        var notification = Assert.Single(sent);
        Assert.Equal(ContentReportHarness.ReporterId, notification.Recipient);
        Assert.Equal(NotificationType.ContentReportResolved, notification.Type);
    }

    [Fact]
    public async Task ArchiveAsync_AlreadyArchivedStory_OnlyClosesReportAndNotifiesReporter()
    {
        var item = _h.AddReportItem();
        var story = _h.Stories.Single(existing => existing.Id == PublicStory);
        var archivedAt = DateTime.UtcNow.AddDays(-2);
        story.Status = StoryStatus.Rejected;
        story.ArchivedReason = ArchivedReason.SupervisorPreference;
        story.ArchivedAt = archivedAt;
        var sent = new List<(int Recipient, NotificationType Type, string? Payload)>();
        CaptureNotifications(sent);

        await ArchiveAsync(item.Id);

        Assert.Equal(ArchivedReason.SupervisorPreference, story.ArchivedReason);
        Assert.Equal(archivedAt, story.ArchivedAt);
        Assert.Equal(ContentReportHarness.ReporterId, Assert.Single(sent).Recipient);
        Assert.Equal(ContentReportStatus.ReviewedArchived, _h.Reports.Single().Status);
    }

    [Fact]
    public async Task ArchiveAsync_InactiveCreator_StillArchivesAndNotifiesReporter()
    {
        var item = _h.AddReportItem();
        _h.Users.Single(user => user.Id == ContentReportHarness.CreatorId).Status = AccountStatus.Suspended;
        var sent = new List<(int Recipient, NotificationType Type, string? Payload)>();
        CaptureNotifications(sent);

        await ArchiveAsync(item.Id);

        Assert.Equal(StoryStatus.Rejected, _h.Stories.Single(existing => existing.Id == PublicStory).Status);
        Assert.Equal(ContentReportHarness.ReporterId, Assert.Single(sent).Recipient);
    }

    [Fact]
    public async Task ArchiveAsync_AuditsAndCommitsTransaction()
    {
        var item = _h.AddReportItem();

        await ArchiveAsync(item.Id);

        _h.Audit.Verify(audit => audit.LogAsync(
            Moderator,
            "ContentReportArchived",
            nameof(ModerationItem),
            item.Id,
            It.IsAny<object?>(),
            It.IsAny<object?>(),
            It.IsAny<CancellationToken>()), Times.Once);
        _h.UnitOfWork.Verify(unit =>
            unit.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ArchiveAsync_ClaimedBySomeoneElse_IsForbiddenAndStoryIsUntouched()
    {
        var item = _h.AddReportItem();

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            ArchiveAsync(item.Id, actorId: ContentReportHarness.OtherModeratorId));

        Assert.Equal(StoryStatus.Ready, _h.Stories.Single(existing => existing.Id == PublicStory).Status);
    }

    [Fact]
    public async Task ArchiveAsync_CalledTwice_SecondCallIsForbidden()
    {
        var item = _h.AddReportItem();
        await ArchiveAsync(item.Id);

        await Assert.ThrowsAsync<ForbiddenException>(() => ArchiveAsync(item.Id));
    }

    [Fact]
    public async Task ArchiveAsync_NotificationFailure_RollsBack()
    {
        var item = _h.AddReportItem();
        _h.Notifications.Setup(notification => notification.CreateAsync(
                It.IsAny<int>(),
                It.IsAny<NotificationType>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => ArchiveAsync(item.Id));

        _h.UnitOfWork.Verify(unit =>
            unit.RollbackTransactionAsync(CancellationToken.None), Times.Once);
        _h.UnitOfWork.Verify(unit =>
            unit.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Administrator_CannotReadOrdinaryModeratorClaim()
    {
        var item = _h.AddReportItem();
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            GetDetailAsync(item.Id, ContentReportHarness.AdminId));
    }

    [Fact]
    public void Controller_IsModeratorOnlyAndExposesThreeEndpoints()
    {
        var authorize = typeof(ContentReportReviewController).GetCustomAttribute<AuthorizeAttribute>();
        var methods = typeof(ContentReportReviewController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(method => method.Name)
            .OrderBy(name => name)
            .ToArray();

        Assert.NotNull(authorize);
        Assert.Equal("Moderator", authorize!.GrantedRoles());
        Assert.Equal(["Archive", "Decision", "Dismiss", "GetDetail"], methods);
    }

    [Fact]
    public async Task DecideStoryAsync_RequestEditAndResubmit_UnpublishesAndTracksViolatedPartsAndTargetVersion()
    {
        var item = _h.AddReportItem(ContentReportReason.SafetyConcern);
        var story = _h.Stories.Single(x => x.Id == PublicStory);
        story.IsPublished = true;
        story.ChildVisibleAt = DateTime.UtcNow.AddDays(-1);
        var sent = new List<(int Recipient, NotificationType Type, string? Payload)>();
        CaptureNotifications(sent);

        var roadmapHandler = new Mock<IStoryArchiveHandler>();
        var sut = new ContentReportReviewService(
            _h.UnitOfWork.Object, _h.Audit.Object, _h.Notifications.Object, _consequences.Object,
            archiveHandlers: [roadmapHandler.Object]);

        var result = await sut.DecideStoryAsync(Moderator, item.Id, new ContentReportStoryDecisionDto
        {
            Outcome = StoryModerationOutcome.RequestEditAndResubmit,
            Parts = [new ChangeRequestPartDto { PartType = "cover", Note = "Bìa cần chỉnh", Severity = "Safety", SafetyReasons = ["dangerous_behavior"] }],
            TargetVersionId = 50,
            Reason = "Minh họa và audio cần chỉnh lại."
        });

        Assert.Equal("ChangesRequested", result.Decision);
        Assert.Equal("RequestEditAndResubmit", result.ModerationOutcome);
        Assert.False(result.StoryArchived);
        Assert.False(result.StoryPublished);
        Assert.False(story.IsPublished);
        Assert.Equal(item.DecidedAt, story.UnpublishedAt);
        Assert.Null(story.ChildVisibleAt);
        Assert.Null(story.ArchivedAt);
        Assert.Equal(StoryStatus.Ready, story.Status);
        Assert.Equal(StoryModerationOutcome.RequestEditAndResubmit, story.ModerationOutcome);
        Assert.Equal(["cover"], result.ViolatedParts);
        Assert.Equal(50, story.ModerationTargetVersionId);
        Assert.Equal(ModerationItemStatus.ChangesRequested, item.Status);
        Assert.Equal("RequestEditAndResubmit", item.DecisionOutcome);
        Assert.Equal(ContentReportStatus.ReviewedChangesRequested, _h.Reports.Single().Status);
        Assert.Equal(VersionReviewStatus.ChangesRequested, _h.Versions.Single(v => v.Id == 50).Moderation.ReviewStatus);
        _consequences.Verify(c => c.ApplyAsync(It.IsAny<StoryArchiveContext>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Contains(sent, n => n.Recipient == ContentReportHarness.CreatorId && n.Type == NotificationType.ContentModerationResult);
    }

    [Fact]
    public async Task DecideStoryAsync_RequestEdit_WithoutParts_IsFindingsRequired()
    {
        var item = _h.AddReportItem(ContentReportReason.SafetyConcern);
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _sut.DecideStoryAsync(Moderator, item.Id,
            new ContentReportStoryDecisionDto { Outcome = StoryModerationOutcome.RequestEditAndResubmit, ViolatedParts = ["content"], TargetVersionId = 50, Reason = "Sửa" }));
        Assert.Equal("FINDINGS_REQUIRED", ex.Message);
    }

    [Fact]
    public async Task DecideStoryAsync_RequestEdit_WithParts_SavesFindingsAgainstReportedVersion()
    {
        var item = _h.AddReportItem(ContentReportReason.SafetyConcern);
        var sent = new List<(int Recipient, NotificationType Type, string? Payload)>();
        CaptureNotifications(sent);

        await _sut.DecideStoryAsync(Moderator, item.Id,
            new ContentReportStoryDecisionDto
            {
                Outcome = StoryModerationOutcome.RequestEditAndResubmit, Reason = "Sửa", TargetVersionId = 50,
                Parts = [new ChangeRequestPartDto { PartType = "cover", Note = "Bìa tối" }]
            });

        var finding = Assert.Single(_h.Findings);
        Assert.Equal(item.Id, finding.ModerationItemId);
        Assert.Equal(item.TargetVersionId, finding.StoryVersionId);
        Assert.Equal(50, finding.StoryVersionId);
        Assert.Equal("[\"cover\"]", item.ViolatedPartsJson);
        var version = _h.Versions.Single(v => v.Id == 50);
        using var feedback = JsonDocument.Parse(version.Moderation.ReviewFeedback!);
        var feedbackPart = Assert.Single(feedback.RootElement.GetProperty("parts").EnumerateArray());
        Assert.Equal("cover", feedbackPart.GetProperty("partType").GetString());
        var notification = Assert.Single(sent, n => n.Type == NotificationType.ContentModerationResult);
        using var payload = JsonDocument.Parse(notification.Payload!);
        Assert.Equal(1, payload.RootElement.GetProperty("findingCount").GetInt32());
    }

    [Fact]
    public async Task GetDetailAsync_ReturnsFindingsRecordedForTheItem()
    {
        var item = _h.AddReportItem(ContentReportReason.SafetyConcern);
        AddScene(1);
        _h.Findings.Add(new ModerationReviewFinding
        {
            Id = 1, ModerationItemId = item.Id, StoryId = ContentReportHarness.PublicStoryId, StoryVersionId = 50,
            PartType = "cover", Note = "Bìa tối", TargetSnapshotJson = "{}", CreatedByUserId = ContentReportHarness.ModeratorId
        });
        _h.Findings.Add(new ModerationReviewFinding
        {
            Id = 2, ModerationItemId = item.Id + 100, StoryId = ContentReportHarness.PublicStoryId, StoryVersionId = 50,
            PartType = "metadata", Note = "Mục khác", TargetSnapshotJson = "{}", CreatedByUserId = ContentReportHarness.ModeratorId
        });

        var detail = await GetDetailAsync(item.Id);

        var finding = Assert.Single(detail.Findings);
        Assert.Equal("cover", finding.PartType);
        Assert.Equal("Bìa tối", finding.Note);
    }

    [Fact]
    public async Task GetDetailAsync_WithoutDecision_HasNoFindings()
    {
        var item = _h.AddReportItem();
        AddScene(1);
        Assert.Empty((await GetDetailAsync(item.Id)).Findings);
    }

    [Fact]
    public async Task DecideStoryAsync_RemoveAndLock_WithoutParts_StillAllowed()
    {
        var item = _h.AddReportItem(ContentReportReason.Copyright);
        await _sut.DecideStoryAsync(Moderator, item.Id,
            new ContentReportStoryDecisionDto
            {
                Outcome = StoryModerationOutcome.RemoveAndLock, Reason = "Gỡ", ViolatedParts = ["content"],
                TargetVersionId = 50, ArchiveReason = ArchivedReason.Inappropriate
            });
        Assert.Empty(_h.Findings);
    }

    [Fact]
    public async Task DecideStoryAsync_RemoveAndLock_WithParts_SavesFindings()
    {
        var item = _h.AddReportItem(ContentReportReason.Copyright);
        await _sut.DecideStoryAsync(Moderator, item.Id,
            new ContentReportStoryDecisionDto
            {
                Outcome = StoryModerationOutcome.RemoveAndLock, Reason = "Gỡ", ViolatedParts = ["content"],
                TargetVersionId = 50, ArchiveReason = ArchivedReason.Inappropriate,
                Parts = [new ChangeRequestPartDto { PartType = "metadata", Note = "Tiêu đề vi phạm" }]
            });
        var finding = Assert.Single(_h.Findings);
        Assert.Equal(item.Id, finding.ModerationItemId);
        Assert.Equal(50, finding.StoryVersionId);
    }

    [Fact]
    public async Task DecideStoryAsync_RequestEditAndResubmit_OnLockedStory_Throws409()
    {
        var item = _h.AddReportItem(ContentReportReason.Copyright);
        var story = _h.Stories.Single(x => x.Id == PublicStory);
        story.ModerationOutcome = StoryModerationOutcome.RemoveAndLock;
        story.ArchivedAt = DateTime.UtcNow.AddDays(-1);
        story.Status = StoryStatus.Rejected;

        var ex = await Assert.ThrowsAsync<ConflictException>(() => _sut.DecideStoryAsync(Moderator, item.Id, new ContentReportStoryDecisionDto
        {
            Outcome = StoryModerationOutcome.RequestEditAndResubmit,
            Parts = [new ChangeRequestPartDto { PartType = "metadata", Note = "Sửa" }],
            Reason = "Thử hạ mức"
        }));

        Assert.Equal("STORY_REMOVED_AND_LOCKED", ex.ErrorCode);
    }

    [Fact]
    public async Task DecideStoryAsync_RequestEditAndResubmit_OnLockedStoryWithoutParts_Throws409NotFindingsRequired()
    {
        var item = _h.AddReportItem(ContentReportReason.Copyright);
        var story = _h.Stories.Single(x => x.Id == PublicStory);
        story.ModerationOutcome = StoryModerationOutcome.RemoveAndLock;
        story.ArchivedAt = DateTime.UtcNow.AddDays(-1);
        story.Status = StoryStatus.Rejected;

        var ex = await Assert.ThrowsAsync<ConflictException>(() => _sut.DecideStoryAsync(Moderator, item.Id, new ContentReportStoryDecisionDto
        {
            Outcome = StoryModerationOutcome.RequestEditAndResubmit,
            Reason = "Thử hạ mức"
        }));

        Assert.Equal("STORY_REMOVED_AND_LOCKED", ex.ErrorCode);
        Assert.Empty(_h.Findings);
    }

    [Fact]
    public async Task DecideStoryAsync_RemoveAndLock_UnpublishesAndLocksStory()
    {
        var item = _h.AddReportItem(ContentReportReason.Copyright);
        var story = _h.Stories.Single(x => x.Id == PublicStory);
        var unpublishedAt = DateTime.UtcNow.AddDays(-10);
        story.UnpublishedAt = unpublishedAt;
        story.IsPublished = true;
        story.ChildVisibleAt = DateTime.UtcNow.AddDays(-2);

        var result = await _sut.DecideStoryAsync(Moderator, item.Id, new ContentReportStoryDecisionDto
        {
            Outcome = StoryModerationOutcome.RemoveAndLock,
            ViolatedParts = ["input", "content"],
            TargetVersionId = 50,
            ArchiveReason = ArchivedReason.Copyright,
            Reason = "Vi phạm bản quyền nghiêm trọng"
        });

        Assert.Equal("Archived", result.Decision);
        Assert.Equal("RemoveAndLock", result.ModerationOutcome);
        Assert.True(result.StoryArchived);
        Assert.False(result.StoryPublished);
        Assert.False(story.IsPublished);
        Assert.Equal(unpublishedAt, story.UnpublishedAt);
        Assert.Null(story.ChildVisibleAt);
        Assert.Equal(StoryStatus.Rejected, story.Status);
        Assert.Equal(StoryModerationOutcome.RemoveAndLock, story.ModerationOutcome);
        Assert.Equal(["input", "content"], StoryModerationParts.Parse(story.ViolatedPartsJson));
        Assert.Equal(50, story.ModerationTargetVersionId);
        Assert.Equal(ContentReportStatus.ReviewedArchived, _h.Reports.Single().Status);
        _consequences.Verify(c => c.ApplyAsync(It.IsAny<StoryArchiveContext>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("severe_violence", ArchivedReason.SafetyConcern)]
    [InlineData("misinformation", ArchivedReason.Inappropriate)]
    public async Task DecideStoryAsync_RemoveAndLock_WithRejectionReasons_DerivesArchiveReasonWithoutParts(
        string code, ArchivedReason expected)
    {
        var item = _h.AddReportItem(ContentReportReason.Other);
        var story = _h.Stories.Single(x => x.Id == PublicStory);
        story.IsPublished = true;

        await _sut.DecideStoryAsync(Moderator, item.Id, new ContentReportStoryDecisionDto
        {
            Outcome = StoryModerationOutcome.RemoveAndLock,
            RejectionReasons = [code, "education_message"],
            Reason = "Gỡ theo danh sách lý do"
        });

        Assert.Equal(expected, story.ArchivedReason);
        Assert.Equal(StoryModerationOutcome.RemoveAndLock, story.ModerationOutcome);
        using var feedback = JsonDocument.Parse(item.Feedback!);
        Assert.Equal(new[] { code, "education_message" },
            feedback.RootElement.GetProperty("rejectionReasons").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public async Task DecideStoryAsync_RemoveAndLock_UnknownRejectionReason_IsBadRequest()
    {
        var item = _h.AddReportItem();

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.DecideStoryAsync(Moderator, item.Id, new ContentReportStoryDecisionDto
        {
            Outcome = StoryModerationOutcome.RemoveAndLock,
            RejectionReasons = ["not_a_reason"],
            Reason = "x"
        }));
    }

    [Fact]
    public async Task DecideStoryAsync_ReadingMediaOnly_RequiresVerificationBeforeRemoval()
    {
        var item = _h.AddReportItem(ContentReportReason.Copyright);
        var story = _h.Stories.Single(x => x.Id == PublicStory);
        story.Scope = StoryScope.Creator;
        story.Source = StorySource.Ai;
        story.OutputMode = StoryOutputMode.ReadingMediaOnly;
        story.IsPublished = true;
        ContentReportStoryDecisionDto Request(bool verified) => new()
        {
            Outcome = StoryModerationOutcome.RemoveAndLock,
            ViolatedParts = ["cover"],
            TargetVersionId = 50,
            ArchiveReason = ArchivedReason.Copyright,
            ReadingMediaOnlyVerified = verified,
            Reason = "Cover violates copyright"
        };

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.DecideStoryAsync(Moderator, item.Id, Request(false)));
        Assert.Equal("READING_MEDIA_ONLY_DECISION_VERIFICATION_REQUIRED", error.Message);
        Assert.True(story.IsPublished);

        var result = await _sut.DecideStoryAsync(Moderator, item.Id, Request(true));
        Assert.Equal("RemoveAndLock", result.ModerationOutcome);
        Assert.False(story.IsPublished);
    }

    [Fact]
    public async Task DecideStoryAsync_InvalidInput_ThrowsBadRequest()
    {
        var item = _h.AddReportItem();
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.DecideStoryAsync(Moderator, item.Id, new ContentReportStoryDecisionDto
        {
            Outcome = StoryModerationOutcome.Approved,
            ViolatedParts = ["content"],
            Reason = "Không hợp lệ"
        }));
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.DecideStoryAsync(Moderator, item.Id, new ContentReportStoryDecisionDto
        {
            Outcome = StoryModerationOutcome.RequestEditAndResubmit,
            Parts = [],
            Reason = "Thiếu phần vi phạm"
        }));
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.DecideStoryAsync(Moderator, item.Id, new ContentReportStoryDecisionDto
        {
            Outcome = StoryModerationOutcome.RequestEditAndResubmit,
            Parts = [new ChangeRequestPartDto { PartType = "metadata", Note = "Sửa" }],
            TargetVersionId = 9999,
            Reason = "Sai version"
        }));
    }

    [Fact]
    public async Task GetDetailAsync_SignsSceneIllustrationsAudioAndListeningOptionImages()
    {
        var item = _h.AddReportItem();
        AddScene(1);
        AddScene(2);
        _h.Assets.Single(a => a.Id == 100).Url = "44/versions/101/scene-1.png";
        _h.Assets.Single(a => a.Id == 101).Url = "44/versions/101/audio-1.mp3";
        _h.Assets.Single(a => a.Id == 200).Url = "https://cdn.test/existing-2.png";
        _h.ListeningInteractions.Add(new ListeningInteraction
        {
            Id = 500,
            StoryVersionId = 50,
            Type = ListeningInteractionType.PicturePrediction,
            Prompt = "Chọn ảnh"
        });
        _h.ListeningOptions.Add(new ListeningInteractionOption
        {
            Id = 600,
            ListeningInteractionId = 500,
            Text = "Đáp án 1"
        });
        _h.Assets.Add(new MediaAsset
        {
            Id = 700,
            StoryVersionId = 50,
            ListeningInteractionId = 500,
            ListeningInteractionOptionId = 600,
            Type = MediaType.ListeningImage,
            Status = MediaStatus.Ready,
            Url = "44/versions/101/opt-600.png"
        });

        var storage = new Mock<IMediaStorage>();
        storage.Setup(x => x.GetSignedUrlAsync(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string p, TimeSpan _, CancellationToken _) => $"https://signed.test/{p}");
        var sut = new ContentReportReviewService(
            _h.UnitOfWork.Object, _h.Audit.Object, _h.Notifications.Object, _consequences.Object,
            mediaStorage: storage.Object);

        var detail = await sut.GetDetailAsync(Moderator, item.Id);

        Assert.Equal(["https://signed.test/44/versions/101/scene-1.png"], detail.Scenes[0].ImageUrls);
        Assert.Equal(["https://signed.test/44/versions/101/audio-1.mp3"], detail.Scenes[0].AudioUrls);
        Assert.Equal(["https://cdn.test/existing-2.png"], detail.Scenes[1].ImageUrls);
        Assert.Equal("https://signed.test/44/versions/101/opt-600.png", detail.Listening[0].Options[0].ImageUrl);
    }

    [Fact]
    public async Task GetDetailAsync_OmitsUnsignableSceneMediaWithoutFailing()
    {
        var item = _h.AddReportItem();
        AddScene(1);
        AddScene(2);
        _h.Assets.Single(a => a.Id == 100).Url = "44/missing/scene-1.png";
        _h.Assets.Single(a => a.Id == 101).Url = "44/ok/audio-1.mp3";
        _h.Assets.Single(a => a.Id == 200).Url = "44/ok/scene-2.png";

        var storage = new Mock<IMediaStorage>();
        storage.Setup(x => x.GetSignedUrlAsync(It.Is<string>(p => p.Contains("missing")), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Object not found"));
        storage.Setup(x => x.GetSignedUrlAsync(It.Is<string>(p => p.Contains("ok/")), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string p, TimeSpan _, CancellationToken _) => $"https://signed.test/{p}");
        var sut = new ContentReportReviewService(
            _h.UnitOfWork.Object, _h.Audit.Object, _h.Notifications.Object, _consequences.Object,
            mediaStorage: storage.Object);

        var detail = await sut.GetDetailAsync(Moderator, item.Id);

        Assert.Empty(detail.Scenes[0].ImageUrls);
        Assert.Equal(["https://signed.test/44/ok/audio-1.mp3"], detail.Scenes[0].AudioUrls);
        Assert.Equal(["https://signed.test/44/ok/scene-2.png"], detail.Scenes[1].ImageUrls);
    }

    [Fact]
    public async Task ArchiveAsync_ReadingMediaOnlyVerifiedWithoutViolatedParts_DefaultsToContentAndSucceeds()
    {
        var item = _h.AddReportItem(ContentReportReason.Copyright);
        var story = _h.Stories.Single(x => x.Id == PublicStory);
        story.Scope = StoryScope.Creator;
        story.Source = StorySource.Ai;
        story.OutputMode = StoryOutputMode.ReadingMediaOnly;
        story.IsPublished = true;

        var result = await _sut.ArchiveAsync(Moderator, item.Id, new ArchiveReportRequestDto
        {
            ArchiveReason = ArchivedReason.Copyright,
            ReadingMediaOnlyVerified = true,
            Reason = "Vi phạm bản quyền"
        });

        Assert.Equal("RemoveAndLock", result.ModerationOutcome);
        Assert.Equal([StoryModerationParts.Content], result.ViolatedParts);
        Assert.False(story.IsPublished);
        Assert.Equal(StoryModerationOutcome.RemoveAndLock, story.ModerationOutcome);
    }

    [Fact]
    public async Task LegacyManualListening_GetDetailAndDecisions_DoNotTreatStoryAsReadingMediaOnly()
    {
        var item = _h.AddReportItem(ContentReportReason.Inappropriate);
        var story = _h.Stories.Single(x => x.Id == PublicStory);
        story.Scope = StoryScope.Creator;
        story.Source = StorySource.Manual;
        story.OutputMode = StoryOutputMode.ReadingMediaOnly;
        story.ReadingLevel = null;
        story.ListeningTargetAge = 6;
        story.ExperienceMode = "listening";
        story.IsPublished = true;

        _h.ListeningInteractions.AddRange([
            new ListeningInteraction
            {
                Id = 801,
                StoryVersionId = 50,
                TargetAge = 6,
                Type = ListeningInteractionType.Checkpoint,
                AnchorOffset = 10,
                Prompt = "Tương tác tuổi 6"
            },
            new ListeningInteraction
            {
                Id = 802,
                StoryVersionId = 50,
                TargetAge = 7,
                Type = ListeningInteractionType.Checkpoint,
                AnchorOffset = 20,
                Prompt = "Tương tác tuổi 7"
            }
        ]);

        var detail = await _sut.GetDetailAsync(Moderator, item.Id);
        Assert.False(detail.ReadingMediaOnly);
        var interaction = Assert.Single(detail.Listening);
        Assert.Equal("Tương tác tuổi 6", interaction.Prompt);

        var editResult = await _sut.DecideStoryAsync(Moderator, item.Id, new ContentReportStoryDecisionDto
        {
            Outcome = StoryModerationOutcome.RequestEditAndResubmit,
            Parts = [new ChangeRequestPartDto { PartType = "metadata", Note = "Sửa" }],
            TargetVersionId = 50,
            ReadingMediaOnlyVerified = false,
            Reason = "Cần sửa nội dung tương tác nghe."
        });

        Assert.Equal("ChangesRequested", editResult.Decision);
        Assert.True(editResult.KeptPublic);
        Assert.True(story.IsPublished);
    }

    [Fact]
    public async Task LegacyManualListening_ArchiveWithoutReadingMediaOnlyVerification_Succeeds()
    {
        var item = _h.AddReportItem(ContentReportReason.Inappropriate);
        var story = _h.Stories.Single(x => x.Id == PublicStory);
        story.Scope = StoryScope.Creator;
        story.Source = StorySource.Manual;
        story.OutputMode = StoryOutputMode.ReadingMediaOnly;
        story.ReadingLevel = null;
        story.ListeningTargetAge = 6;
        story.ExperienceMode = "combined";
        story.IsPublished = true;

        var result = await _sut.ArchiveAsync(Moderator, item.Id, new ArchiveReportRequestDto
        {
            ArchiveReason = ArchivedReason.Inappropriate,
            ReadingMediaOnlyVerified = false,
            Reason = "Nội dung tương tác không phù hợp"
        });

        Assert.Equal("RemoveAndLock", result.ModerationOutcome);
        Assert.False(story.IsPublished);
        Assert.Equal(StoryModerationOutcome.RemoveAndLock, story.ModerationOutcome);
    }

    [Fact]
    public async Task ManualReadingMediaOnlyWithReadingLevel_RequiresVerificationInContentReportReview()
    {
        var item = _h.AddReportItem(ContentReportReason.Copyright);
        var story = _h.Stories.Single(x => x.Id == PublicStory);
        story.Scope = StoryScope.Creator;
        story.Source = StorySource.Manual;
        story.OutputMode = StoryOutputMode.ReadingMediaOnly;
        story.ReadingLevel = 2;
        story.ListeningTargetAge = 6;
        story.ExperienceMode = "listening";
        story.IsPublished = true;

        var detail = await _sut.GetDetailAsync(Moderator, item.Id);
        Assert.True(detail.ReadingMediaOnly);

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.ArchiveAsync(Moderator, item.Id, new ArchiveReportRequestDto
        {
            ArchiveReason = ArchivedReason.Copyright,
            ReadingMediaOnlyVerified = false,
            Reason = "Vi phạm bản quyền"
        }));

        Assert.Equal("READING_MEDIA_ONLY_DECISION_VERIFICATION_REQUIRED", error.Message);
    }

    private static ContentReportStoryDecisionDto RequestEdit(params ChangeRequestPartDto[] parts) => new()
    {
        Outcome = StoryModerationOutcome.RequestEditAndResubmit, Parts = parts.ToList(), TargetVersionId = 50, Reason = "Cần sửa"
    };

    private static ChangeRequestPartDto Minor(string type = "cover") => new() { PartType = type, Note = "Chỉnh lại" };
    private static ChangeRequestPartDto Safety(string type = "metadata") =>
        new() { PartType = type, Note = "Nội dung nguy hiểm", Severity = "Safety", SafetyReasons = ["self_harm"] };

    [Fact]
    public async Task DecideStoryAsync_RequestEdit_AllMinorOnPublishedStory_KeepsPublicWithDueDate()
    {
        var item = _h.AddReportItem(ContentReportReason.Inappropriate);
        var story = _h.Stories.Single(x => x.Id == PublicStory);
        story.IsPublished = true;
        story.ChildVisibleAt = DateTime.UtcNow.AddDays(-1);
        var handler = new Mock<IStoryArchiveHandler>();
        var sent = new List<(int Recipient, NotificationType Type, string? Payload)>();
        CaptureNotifications(sent);
        var sut = new ContentReportReviewService(_h.UnitOfWork.Object, _h.Audit.Object, _h.Notifications.Object,
            _consequences.Object, archiveHandlers: [handler.Object]);

        var result = await sut.DecideStoryAsync(Moderator, item.Id, RequestEdit(Minor()));

        Assert.True(result.KeptPublic);
        Assert.True(result.StoryPublished);
        Assert.True(story.IsPublished);
        Assert.NotNull(story.ChildVisibleAt);
        Assert.Null(story.UnpublishedAt);
        Assert.Equal(item.DecidedAt!.Value.AddDays(14), item.RevisionDueAt);
        Assert.Equal(item.RevisionDueAt, result.RevisionDueAt);
        Assert.Null(item.RevisionReminderSentAt);
        Assert.Equal(StoryModerationOutcome.RequestEditAndResubmit, story.ModerationOutcome);
        Assert.Equal(50, story.ModerationTargetVersionId);
        Assert.Equal(["cover"], result.ViolatedParts);
        handler.Verify(x => x.HandleAsync(It.IsAny<StoryArchiveContext>(), It.IsAny<CancellationToken>()), Times.Never);
        var notice = sent.Single(n => n.Recipient == ContentReportHarness.CreatorId && n.Type == NotificationType.ContentModerationResult);
        using var payload = JsonDocument.Parse(notice.Payload!);
        Assert.True(payload.RootElement.GetProperty("keptPublic").GetBoolean());
        Assert.True(payload.RootElement.TryGetProperty("revisionDueAt", out _));
        _h.Audit.Verify(a => a.LogAsync(It.IsAny<int?>(), "ContentReportChangesRequested", It.IsAny<string>(), item.Id,
            It.IsAny<object?>(), It.Is<object?>(o => o!.ToString()!.Contains("keptPublic")), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DecideStoryAsync_RequestEdit_AnySafety_UnpublishesAndHasNoDueDate()
    {
        var item = _h.AddReportItem(ContentReportReason.Inappropriate);
        var story = _h.Stories.Single(x => x.Id == PublicStory);
        story.IsPublished = true;

        var result = await _sut.DecideStoryAsync(Moderator, item.Id, RequestEdit(Minor(), Safety()));

        Assert.False(result.KeptPublic);
        Assert.False(story.IsPublished);
        Assert.Null(item.RevisionDueAt);
        Assert.Null(result.RevisionDueAt);
        Assert.Equal(item.DecidedAt, story.UnpublishedAt);
    }

    [Fact]
    public async Task DecideStoryAsync_RequestEdit_AllMinorOnUnpublishedStory_NoDueDateAndNotKept()
    {
        var item = _h.AddReportItem(ContentReportReason.Inappropriate);
        var story = _h.Stories.Single(x => x.Id == PublicStory);
        story.IsPublished = false;

        var result = await _sut.DecideStoryAsync(Moderator, item.Id, RequestEdit(Minor()));

        Assert.False(result.KeptPublic);
        Assert.Null(item.RevisionDueAt);
        Assert.False(story.IsPublished);
    }

    [Fact]
    public async Task DecideStoryAsync_RequestEdit_MinorOnNonCurrentTargetVersion_UnpublishesAsBefore()
    {
        var item = _h.AddReportItem(ContentReportReason.Inappropriate);
        var story = _h.Stories.Single(x => x.Id == PublicStory);
        story.IsPublished = true;
        _h.Versions.Single(v => v.Id == 50).IsCurrent = false;
        _h.Versions.Single(v => v.Id == 51).IsCurrent = true;

        var result = await _sut.DecideStoryAsync(Moderator, item.Id, RequestEdit(Minor()));

        Assert.False(result.KeptPublic);
        Assert.False(story.IsPublished);
        Assert.Equal(item.DecidedAt, story.UnpublishedAt);
        Assert.Null(item.RevisionDueAt);
        Assert.Null(result.RevisionDueAt);
    }

    [Theory]
    [InlineData(ModerationItemType.ContentReport, ModerationItemStatus.Pending)]
    [InlineData(ModerationItemType.ContentReport, ModerationItemStatus.Claimed)]
    [InlineData(ModerationItemType.PublicStoryReview, ModerationItemStatus.Pending)]
    [InlineData(ModerationItemType.PublicStoryReview, ModerationItemStatus.Claimed)]
    public async Task DecideStoryAsync_RequestEdit_MinorWithAnotherOpenItem_UnpublishesAsBefore(
        ModerationItemType otherType, ModerationItemStatus otherStatus)
    {
        var item = _h.AddReportItem(ContentReportReason.Inappropriate);
        var story = _h.Stories.Single(x => x.Id == PublicStory);
        story.IsPublished = true;
        _h.Items.Add(new ModerationItem
        {
            Id = _h.Items.Max(x => x.Id) + 1, ItemType = otherType, Status = otherStatus, StoryId = PublicStory, StoryVersionId = 50
        });

        var result = await _sut.DecideStoryAsync(Moderator, item.Id, RequestEdit(Minor()));

        Assert.False(result.KeptPublic);
        Assert.False(story.IsPublished);
        Assert.Null(item.RevisionDueAt);
    }

    [Fact]
    public async Task DecideStoryAsync_RequestEdit_MinorWithOnlyClosedOtherItems_StillKeepsPublic()
    {
        var item = _h.AddReportItem(ContentReportReason.Inappropriate);
        var story = _h.Stories.Single(x => x.Id == PublicStory);
        story.IsPublished = true;
        _h.Items.Add(new ModerationItem
        {
            Id = _h.Items.Max(x => x.Id) + 1, ItemType = ModerationItemType.PublicStoryReview,
            Status = ModerationItemStatus.Approved, StoryId = PublicStory, StoryVersionId = 50
        });

        var result = await _sut.DecideStoryAsync(Moderator, item.Id, RequestEdit(Minor()));

        Assert.True(result.KeptPublic);
        Assert.True(story.IsPublished);
    }

    [Fact]
    public async Task DecideStoryAsync_RequestEdit_UsesConfiguredDeadlineDays()
    {
        var item = _h.AddReportItem(ContentReportReason.Inappropriate);
        _h.Stories.Single(x => x.Id == PublicStory).IsPublished = true;
        var sut = new ContentReportReviewService(_h.UnitOfWork.Object, _h.Audit.Object, _h.Notifications.Object,
            _consequences.Object, settings: new StubSystemSettings((SystemSettingKeys.MinorRevisionDeadlineDays, 7)));

        await sut.DecideStoryAsync(Moderator, item.Id, RequestEdit(Minor()));

        Assert.Equal(item.DecidedAt!.Value.AddDays(7), item.RevisionDueAt);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(500, 90)]
    [InlineData(14, 14)]
    public void MinorRevisionOptions_ClampsDeadlineDays(int configured, int expected) =>
        Assert.Equal(expected, new MinorRevisionOptions { DeadlineDays = configured }.EffectiveDeadlineDays);

    [Theory]
    [InlineData(14, -3, 0)]
    [InlineData(14, 3, 3)]
    [InlineData(14, 99, 13)]
    [InlineData(1, 3, 0)]
    public void MinorRevisionOptions_ClampsReminderBelowDeadline(int deadline, int reminder, int expected) =>
        Assert.Equal(expected, new MinorRevisionOptions { DeadlineDays = deadline, ReminderDaysBefore = reminder }.EffectiveReminderDaysBefore);

    [Fact]
    public async Task GetDetailAsync_ExposesStoryPublishedFlagAndDeadlineDays()
    {
        var item = _h.AddReportItem();
        _h.Stories.Single(x => x.Id == PublicStory).IsPublished = true;
        var detail = await _sut.GetDetailAsync(Moderator, item.Id);
        Assert.True(detail.Story!.IsPublished);
        Assert.Equal(14, detail.MinorRevisionDeadlineDays);
    }
}
