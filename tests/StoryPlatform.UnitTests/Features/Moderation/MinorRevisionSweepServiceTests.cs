using StoryPlatform.UnitTests.Features.ContentReports;
using StoryPlatform.Application.Features.Notifications.DTOs;
using System.Text.Json;
using Moq;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.SystemSettings;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Moderation;

public sealed class MinorRevisionSweepServiceTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc);
    private const int StoryId = ContentReportHarness.PublicStoryId;

    private readonly ContentReportHarness _h = new();
    private readonly List<(int Recipient, NotificationType Type, string? Payload)> _sent = new();
    private readonly List<string> _events = new();
    private readonly Mock<INotificationRealtimePublisher> _publisher = new();

    public MinorRevisionSweepServiceTests()
    {
        // Thông báo chỉ được lưu trong transaction; đẩy realtime phải sau commit.
        _h.Notifications
            .Setup(n => n.CreateStoredAsync(It.IsAny<int>(), It.IsAny<NotificationType>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<int, NotificationType, string?, CancellationToken>((r, t, p, _) => _sent.Add((r, t, p)))
            .ReturnsAsync(() => new NotificationDto { Id = _sent.Count });
        _h.UnitOfWork.Setup(x => x.CommitTransactionAsync(It.IsAny<CancellationToken>()))
            .Callback(() => _events.Add("commit")).Returns(Task.CompletedTask);
        _publisher.Setup(p => p.PublishAsync(It.IsAny<int>(), It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()))
            .Callback(() => _events.Add("publish")).Returns(Task.CompletedTask);
    }

    private MinorRevisionSweepService Sut(params (string Key, int Value)[] settings) =>
        new(_h.UnitOfWork.Object, _h.Notifications.Object, _h.Audit.Object,
            notificationPublisher: _publisher.Object, settings: new StubSystemSettings(settings));

    /// <summary>Báo cáo ChangesRequested kiểu "giữ công khai": hạn = decided + 14 ngày.</summary>
    private ModerationItem KeptPublicItem(DateTime dueAt, bool published = true)
    {
        var item = _h.AddReportItem();
        item.Status = ModerationItemStatus.ChangesRequested;
        item.DecidedAt = dueAt.AddDays(-14);
        item.RevisionDueAt = dueAt;
        item.Story = _h.Stories.Single(s => s.Id == StoryId);
        item.Story.IsPublished = published;
        return item;
    }

    private ModerationItem Resubmission(ModerationItem previous, ModerationItemStatus status, DateTime? decidedAt = null)
    {
        var item = new ModerationItem
        {
            Id = _h.Items.Max(x => x.Id) + 1, ItemType = ModerationItemType.PublicStoryReview, Status = status,
            StoryId = StoryId, StoryVersionId = 51, PreviousItemId = previous.Id, DecidedAt = decidedAt
        };
        _h.Items.Add(item);
        return item;
    }

    // ---- Nhắc hạn ----
    [Fact]
    public async Task SendReminders_InsideWindow_SendsOnceAndMarksSent()
    {
        var item = KeptPublicItem(Now.AddDays(2));
        var sut = Sut();

        Assert.Equal(1, await sut.SendRemindersAsync(Now));
        Assert.Equal(0, await sut.SendRemindersAsync(Now.AddMinutes(5)));

        var notice = Assert.Single(_sent);
        Assert.Equal((ContentReportHarness.CreatorId, NotificationType.ContentRevisionDueSoon), (notice.Recipient, notice.Type));
        using var payload = JsonDocument.Parse(notice.Payload!);
        Assert.Equal(item.Id, payload.RootElement.GetProperty("moderationItemId").GetInt32());
        Assert.Equal(StoryId, payload.RootElement.GetProperty("storyId").GetInt32());
        Assert.Equal(Now, item.RevisionReminderSentAt);
    }

    [Fact]
    public async Task SendReminders_BeforeWindow_DoesNothing()
    {
        KeptPublicItem(Now.AddDays(5));
        Assert.Equal(0, await Sut().SendRemindersAsync(Now));
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task SendReminders_ReminderDaysZero_NeverSends()
    {
        KeptPublicItem(Now.AddHours(1));
        Assert.Equal(0, await Sut((SystemSettingKeys.MinorRevisionReminderDaysBefore, 0)).SendRemindersAsync(Now));
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task SendReminders_UsesConfiguredDays()
    {
        KeptPublicItem(Now.AddDays(5));
        Assert.Equal(1, await Sut((SystemSettingKeys.MinorRevisionReminderDaysBefore, 6)).SendRemindersAsync(Now));
    }

    [Fact]
    public async Task SendReminders_ReminderNotBelowDeadline_IsClamped()
    {
        // Hai Admin sửa hai khóa cùng lúc có thể để lại cặp sai: hạn 3, nhắc trước 10 thì chỉ nhắc khi còn 2 ngày.
        KeptPublicItem(Now.AddDays(5));
        Assert.Equal(0, await Sut((SystemSettingKeys.MinorRevisionDeadlineDays, 3), (SystemSettingKeys.MinorRevisionReminderDaysBefore, 10))
            .SendRemindersAsync(Now));
    }

    [Fact]
    public async Task SendReminders_AlreadyOverdue_DoesNotRemind()
    {
        KeptPublicItem(Now.AddMinutes(-1));
        Assert.Equal(0, await Sut().SendRemindersAsync(Now));
    }

    [Fact]
    public async Task SendReminders_PendingResubmission_Skips()
    {
        var item = KeptPublicItem(Now.AddDays(2));
        Resubmission(item, ModerationItemStatus.Pending);
        Assert.Equal(0, await Sut().SendRemindersAsync(Now));
    }

    [Fact]
    public async Task SendReminders_StoryNoLongerPublic_Skips()
    {
        KeptPublicItem(Now.AddDays(2), published: false);
        Assert.Equal(0, await Sut().SendRemindersAsync(Now));
    }

    // ---- Gỡ khi quá hạn ----
    [Fact]
    public async Task UnpublishExpired_Overdue_UnpublishesNotifiesAndAudits()
    {
        var item = KeptPublicItem(Now.AddMinutes(-1));
        var story = _h.Stories.Single(s => s.Id == StoryId);
        story.ChildVisibleAt = Now.AddDays(-30);
        var tokenBefore = story.AuthoringRevisionToken;

        Assert.Equal(1, await Sut().UnpublishExpiredAsync(Now));

        Assert.False(story.IsPublished);
        Assert.Equal(Now, story.UnpublishedAt);
        Assert.Null(story.ChildVisibleAt);
        Assert.NotEqual(tokenBefore, story.AuthoringRevisionToken);
        Assert.NotNull(item.RevisionDueAt); // RevisionDueAt được giữ nguyên để Creator biết lý do
        var notice = Assert.Single(_sent);
        Assert.Equal(NotificationType.ContentRevisionExpiredUnpublished, notice.Type);
        _h.Audit.Verify(a => a.LogAsync(null, "ContentRevisionExpiredUnpublished", nameof(Story), StoryId,
            It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UnpublishExpired_NotYetDue_DoesNothing()
    {
        KeptPublicItem(Now.AddMinutes(1));
        Assert.Equal(0, await Sut().UnpublishExpiredAsync(Now));
        Assert.True(_h.Stories.Single(s => s.Id == StoryId).IsPublished);
    }

    [Fact]
    public async Task UnpublishExpired_PendingResubmission_DoesNotUnpublish()
    {
        var item = KeptPublicItem(Now.AddDays(-1));
        Resubmission(item, ModerationItemStatus.Pending);
        Assert.Equal(0, await Sut().UnpublishExpiredAsync(Now));
        Assert.True(_h.Stories.Single(s => s.Id == StoryId).IsPublished);
    }

    [Fact]
    public async Task UnpublishExpired_ClaimedResubmission_DoesNotUnpublish()
    {
        var item = KeptPublicItem(Now.AddDays(-1));
        Resubmission(item, ModerationItemStatus.Claimed);
        Assert.Equal(0, await Sut().UnpublishExpiredAsync(Now));
    }

    [Fact]
    public async Task UnpublishExpired_ResubmissionApprovedAfterDecision_DoesNotUnpublish()
    {
        var item = KeptPublicItem(Now.AddDays(-1));
        Resubmission(item, ModerationItemStatus.Approved, decidedAt: item.DecidedAt!.Value.AddDays(3));
        Assert.Equal(0, await Sut().UnpublishExpiredAsync(Now));
        Assert.True(_h.Stories.Single(s => s.Id == StoryId).IsPublished);
    }

    [Fact]
    public async Task UnpublishExpired_ApprovalFoundThroughResubmissionChain_DoesNotUnpublish()
    {
        var item = KeptPublicItem(Now.AddDays(-1));
        var first = Resubmission(item, ModerationItemStatus.ChangesRequested, decidedAt: item.DecidedAt!.Value.AddDays(2));
        Resubmission(first, ModerationItemStatus.Approved, decidedAt: item.DecidedAt!.Value.AddDays(5));
        Assert.Equal(0, await Sut().UnpublishExpiredAsync(Now));
    }

    [Fact]
    public async Task UnpublishExpired_ResubmissionWithdrawnAfterDue_UnpublishesNextRun()
    {
        var item = KeptPublicItem(Now.AddDays(-1));
        Resubmission(item, ModerationItemStatus.Withdrawn);
        Assert.Equal(1, await Sut().UnpublishExpiredAsync(Now));
        Assert.False(_h.Stories.Single(s => s.Id == StoryId).IsPublished);
    }

    [Fact]
    public async Task UnpublishExpired_ResubmissionChangesRequestedAgain_Unpublishes()
    {
        var item = KeptPublicItem(Now.AddDays(-1));
        Resubmission(item, ModerationItemStatus.ChangesRequested, decidedAt: Now.AddHours(-1));
        Assert.Equal(1, await Sut().UnpublishExpiredAsync(Now));
    }

    [Fact]
    public async Task UnpublishExpired_StoryAlreadyUnpublished_Skips()
    {
        KeptPublicItem(Now.AddDays(-1), published: false);
        Assert.Equal(0, await Sut().UnpublishExpiredAsync(Now));
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task UnpublishExpired_SupersededByNewerChangesRequestedReport_Skips()
    {
        var old = KeptPublicItem(Now.AddDays(-1));
        var newer = _h.AddReportItem();
        newer.Status = ModerationItemStatus.ChangesRequested;
        newer.DecidedAt = Now.AddDays(-2);
        newer.RevisionDueAt = Now.AddDays(10);
        Assert.Equal(0, await Sut().UnpublishExpiredAsync(Now));
        Assert.True(_h.Stories.Single(s => s.Id == StoryId).IsPublished);
        Assert.NotNull(old.RevisionDueAt);
    }

    [Fact]
    public async Task UnpublishExpired_OneItemFailing_DoesNotBlockOthers()
    {
        KeptPublicItem(Now.AddDays(-1));
        var otherStory = _h.AddPublicStory(77, "6-8", Now.AddDays(-40));
        otherStory.IsPublished = true;
        var other = _h.AddReportItem(storyId: 77);
        other.Story = otherStory;
        other.Status = ModerationItemStatus.ChangesRequested;
        other.DecidedAt = Now.AddDays(-15);
        other.RevisionDueAt = Now.AddDays(-1);
        var first = true;
        _h.Notifications
            .Setup(n => n.CreateStoredAsync(It.IsAny<int>(), NotificationType.ContentRevisionExpiredUnpublished,
                It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                if (!first) return Task.FromResult(new NotificationDto());
                first = false;
                throw new InvalidOperationException("boom");
            });

        var processed = await Sut().UnpublishExpiredAsync(Now);

        Assert.Equal(1, processed);
        Assert.False(otherStory.IsPublished);
        _h.UnitOfWork.Verify(x => x.RollbackTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SendReminders_ApprovedRevision_DoesNotSend()
    {
        var item = KeptPublicItem(Now.AddDays(1));
        Resubmission(item, ModerationItemStatus.Approved, Now.AddDays(-1));
        Assert.Equal(0, await Sut().SendRemindersAsync(Now));
        Assert.Empty(_sent);
    }

    // ---- Thông báo chỉ đẩy realtime sau commit ----
    [Fact]
    public async Task SendReminders_PublishesRealtimeOnlyAfterCommit()
    {
        KeptPublicItem(Now.AddDays(2));
        Assert.Equal(1, await Sut().SendRemindersAsync(Now));
        Assert.Equal(["commit", "publish"], _events);
        _h.Notifications.Verify(n => n.CreateAsync(It.IsAny<int>(), It.IsAny<NotificationType>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        _publisher.Verify(p => p.PublishAsync(ContentReportHarness.CreatorId, It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SendReminders_WhenSaveThrows_DoesNotPushRealtime()
    {
        KeptPublicItem(Now.AddDays(2));
        _h.UnitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("conflict"));

        Assert.Equal(0, await Sut().SendRemindersAsync(Now));

        _publisher.Verify(p => p.PublishAsync(It.IsAny<int>(), It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()), Times.Never);
        _h.UnitOfWork.Verify(x => x.RollbackTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UnpublishExpired_PublishesNotificationOnlyAfterCommit()
    {
        KeptPublicItem(Now.AddDays(-1));
        Assert.Equal(1, await Sut().UnpublishExpiredAsync(Now));
        Assert.Equal("commit", _events[0]);
        Assert.Contains("publish", _events);
        _publisher.Verify(p => p.PublishAsync(ContentReportHarness.CreatorId, It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UnpublishExpired_WhenSaveThrows_DoesNotPushRealtime()
    {
        KeptPublicItem(Now.AddDays(-1));
        _h.UnitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("conflict"));

        Assert.Equal(0, await Sut().UnpublishExpiredAsync(Now));

        _publisher.Verify(p => p.PublishAsync(It.IsAny<int>(), It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---- Mục đã được duyệt gửi lại thì rời tập ứng viên ----
    [Fact]
    public async Task UnpublishExpired_ApprovedResubmission_ClearsDueDateAndSecondRunSelectsNothing()
    {
        var item = KeptPublicItem(Now.AddDays(-1));
        Resubmission(item, ModerationItemStatus.Approved, decidedAt: item.DecidedAt!.Value.AddDays(3));
        var versionBefore = item.RowVersion;

        Assert.Equal(0, await Sut().UnpublishExpiredAsync(Now)); // không tính là đã xử lý

        Assert.Null(item.RevisionDueAt);
        Assert.Equal(versionBefore + 1, item.RowVersion);
        Assert.True(_h.Stories.Single(s => s.Id == StoryId).IsPublished);
        _h.UnitOfWork.Verify(x => x.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
        _h.UnitOfWork.Invocations.Clear();
        Assert.Equal(0, await Sut().UnpublishExpiredAsync(Now.AddMinutes(5)));
        _h.UnitOfWork.Verify(x => x.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task SendReminders_ApprovedResubmission_ClearsDueDateAndSecondRunSelectsNothing()
    {
        var item = KeptPublicItem(Now.AddDays(1));
        Resubmission(item, ModerationItemStatus.Approved, Now.AddDays(-1));

        Assert.Equal(0, await Sut().SendRemindersAsync(Now));

        Assert.Null(item.RevisionDueAt);
        Assert.Empty(_sent);
        _h.UnitOfWork.Invocations.Clear();
        Assert.Equal(0, await Sut().SendRemindersAsync(Now.AddMinutes(5)));
        _h.UnitOfWork.Verify(x => x.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}
