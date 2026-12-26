using System.Text.Json;
using Moq;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.ParentIncome;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ParentIncome;

/// <summary>Admin duyệt, từ chối, tạm dừng và mở lại việc nhận thu nhập của phụ huynh.</summary>
public class ParentIncomeAdminServiceTests
{
    private const int AdminId = 1;
    private const int ParentId = 10;
    private const string Introduction = "Mình viết truyện ngắn cho con mỗi tối trước khi ngủ.";
    private static readonly DateTime Now = new(2026, 12, 28, 3, 0, 0, DateTimeKind.Utc);

    private readonly InMemoryUnitOfWork _store = new();
    private readonly Mock<IAuditLogWriter> _audit = new();
    private readonly Mock<INotificationService> _notifications = new();
    private readonly Mock<IRealtimeActivityPublisher> _activity = new();
    private readonly ParentIncomeAdminService _sut;
    private readonly UserAccount _parent;
    private readonly ParentIncomeApplication _application;

    public ParentIncomeAdminServiceTests()
    {
        _store.Seed(new UserAccount { Id = AdminId, Username = "admin", FullName = "Quản trị", Role = UserRole.Administrator, Status = AccountStatus.Active });
        _parent = _store.Seed(new UserAccount
        {
            Id = ParentId, Username = "me_soc", FullName = "Trần Thu Hà", Role = UserRole.User, Status = AccountStatus.Active
        });
        _application = _store.Seed(new ParentIncomeApplication
        {
            ApplicantUserId = ParentId, Applicant = _parent, PenName = "Mẹ Sóc", Introduction = Introduction,
            TermsVersion = "2026-12", TermsAcceptedAt = Now.AddDays(-1), CreatedAt = Now.AddDays(-1)
        });
        _sut = new ParentIncomeAdminService(_store, _audit.Object, _notifications.Object, activityPublisher: _activity.Object,
            clock: new ParentIncomeServiceTests.FixedClock(Now));
    }

    private ParentIncomeWindow Window(ParentIncomeWindowKind kind, DateTime startsAt, DateTime? endsAt = null, string? reason = null) =>
        _store.Seed(new ParentIncomeWindow { UserId = ParentId, Kind = kind, StartsAt = startsAt, EndsAt = endsAt, EndReason = reason });

    private void SeedApproved()
    {
        _application.Status = ParentIncomeApplicationStatus.Approved;
        _parent.CommunityPenName = "Mẹ Sóc";
    }

    private void VerifyNotified(NotificationType type, string? reason) => _notifications.Verify(x => x.CreateAsync(ParentId, type,
        It.Is<string>(payload => JsonDocument.Parse(payload, default).RootElement.GetProperty("reason").GetString() == reason),
        It.IsAny<CancellationToken>()), Times.Once);

    private void VerifyAudited(string action) => _audit.Verify(x => x.LogAsync(AdminId, action, It.IsAny<string>(), It.IsAny<int>(),
        It.IsAny<object?>(), It.Is<object?>(state => !JsonSerializer.Serialize(state, default(JsonSerializerOptions)).Contains("ngủ")
            && !JsonSerializer.Serialize(state, default(JsonSerializerOptions)).ToLower().Contains("introduction")),
        It.IsAny<CancellationToken>()), Times.Once);

    [Fact]
    public async Task Approve_StartsEarningExactlyWhenTransitionStops()
    {
        var transition = Window(ParentIncomeWindowKind.Transition, Now.AddDays(-20), Now.AddDays(10));

        var result = await _sut.ApproveAsync(AdminId, _application.Id);

        var opened = _store.Items<ParentIncomeWindow>().Single(x => x.Kind == ParentIncomeWindowKind.Approved);
        Assert.Equal((Now, Now, (DateTime?)null, AdminId), (transition.EndsAt!.Value, opened.StartsAt, opened.EndsAt, opened.OpenedByUserId!.Value));
        Assert.Null(transition.EndReason);
        Assert.Equal(("Mẹ Sóc", ParentIncomeApplicationStatus.Approved, Now, AdminId),
            (_parent.CommunityPenName, _application.Status, _application.ReviewedAt!.Value, _application.ReviewedByUserId!.Value));
        Assert.Equal(("Approved", "Active", Now), (result.Status, result.IncomeStatus, result.IncomeSince!.Value));
        VerifyNotified(NotificationType.ParentIncomeApproved, null);
        VerifyAudited("ParentIncomeApproved");
        _activity.Verify(x => x.PublishToRolesAsync(It.IsAny<IEnumerable<string>>(),
            It.Is<RealtimeActivityEvent>(e => e.Topic == RealtimeTopics.AdminTodo && e.Action == "parent_income_application_approved"),
            It.IsAny<CancellationToken>()), Times.Once);
        // Khóa chốt kỳ trước, tài khoản sau: cùng thứ tự với xóa tài khoản.
        Assert.Equal(["begin", $"lock:{int.MinValue}", $"lock:{ParentId}", "commit"], _store.Calls);
    }

    [Fact]
    public async Task Approve_DoesNotPublishAnything()
    {
        var draft = _store.Seed(new Story { AuthorUserId = ParentId, Scope = StoryScope.Creator, Status = StoryStatus.Draft });
        var waiting = _store.Seed(new Story { AuthorUserId = ParentId, Scope = StoryScope.Creator, Status = StoryStatus.Ready });
        var item = _store.Seed(new ModerationItem { StoryId = waiting.Id, ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.Pending });

        await _sut.ApproveAsync(AdminId, _application.Id);

        Assert.Equal((false, StoryStatus.Draft, false, StoryStatus.Ready, ModerationItemStatus.Pending),
            (draft.IsPublished, draft.Status, waiting.IsPublished, waiting.Status, item.Status));
        Assert.Null(waiting.PublishedAt);
    }

    [Fact]
    public async Task Approve_ChecksPenNameAgain_ForAnotherParent()
    {
        _store.Seed(new UserAccount { Id = 11, Role = UserRole.User, Status = AccountStatus.Active, CommunityPenName = "MẸ SÓC" });

        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.ApproveAsync(AdminId, _application.Id));

        Assert.Equal(PenNameRules.TakenCode, error.ErrorCode);
        AssertNothingChanged();
    }

    [Fact]
    public async Task Approve_ChecksPenNameAgain_ForANewChild()
    {
        _store.Seed(new ChildProfile { OwnerUserId = ParentId, Nickname = "Sóc" });

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.ApproveAsync(AdminId, _application.Id));

        Assert.Equal(PenNameRules.NotAllowedCode, error.ErrorCode);
        AssertNothingChanged();
    }

    [Theory]
    [InlineData("suspended")]
    [InlineData("locked")]
    [InlineData("deleted")]
    public async Task Approve_NeedsAnActiveAccount(string state)
    {
        if (state == "suspended") _parent.Status = AccountStatus.Suspended;
        if (state == "locked") _parent.LockedUntil = Now.AddHours(1);
        if (state == "deleted") _parent.IsDeleted = true;

        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.ApproveAsync(AdminId, _application.Id));

        Assert.Equal("Tài khoản phụ huynh không còn hoạt động.", error.Message);
        AssertNothingChanged();
    }

    private void AssertNothingChanged()
    {
        Assert.Equal(ParentIncomeApplicationStatus.Pending, _application.Status);
        Assert.Null(_parent.CommunityPenName);
        Assert.Empty(_store.Items<ParentIncomeWindow>());
        _notifications.VerifyNoOtherCalls();
        _audit.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Reject_KeepsTransitionAndTellsTheReason()
    {
        var transition = Window(ParentIncomeWindowKind.Transition, Now.AddDays(-20), Now.AddDays(10));

        var result = await _sut.RejectAsync(AdminId, _application.Id, "  Giới thiệu chưa rõ  ");

        Assert.Equal(("Rejected", "Giới thiệu chưa rõ", "Transition"), (result.Status, result.RejectionReason, result.IncomeStatus));
        Assert.Equal(Now.AddDays(10), transition.EndsAt);
        Assert.Null(_parent.CommunityPenName);
        VerifyNotified(NotificationType.ParentIncomeRejected, "Giới thiệu chưa rõ");
        VerifyAudited("ParentIncomeRejected");
    }

    [Fact]
    public async Task ReasonsAreRequired_AndLimited()
    {
        var tooLong = new string('a', 501);
        Assert.Equal("Cần ghi lý do từ chối.", (await Assert.ThrowsAsync<BadRequestException>(() => _sut.RejectAsync(AdminId, _application.Id, " "))).Message);
        Assert.Equal("Lý do từ chối tối đa 500 ký tự.", (await Assert.ThrowsAsync<BadRequestException>(() => _sut.RejectAsync(AdminId, _application.Id, tooLong))).Message);
        Assert.Equal("Cần ghi lý do tạm dừng.", (await Assert.ThrowsAsync<BadRequestException>(() => _sut.SuspendAsync(AdminId, ParentId, null))).Message);
        Assert.Equal("Lý do tạm dừng tối đa 500 ký tự.", (await Assert.ThrowsAsync<BadRequestException>(() => _sut.SuspendAsync(AdminId, ParentId, tooLong))).Message);
    }

    [Fact]
    public async Task HandledApplication_CannotBeHandledAgain()
    {
        _application.Status = ParentIncomeApplicationStatus.Rejected;

        Assert.Equal("Đơn này đã được xử lý.", (await Assert.ThrowsAsync<ConflictException>(() => _sut.ApproveAsync(AdminId, _application.Id))).Message);
        Assert.Equal("Đơn này đã được xử lý.", (await Assert.ThrowsAsync<ConflictException>(() => _sut.RejectAsync(AdminId, _application.Id, "Lý do"))).Message);
    }

    [Fact]
    public async Task Suspend_StopsEarningButKeepsStoriesPenNameAndBalance()
    {
        SeedApproved();
        var open = Window(ParentIncomeWindowKind.Approved, Now.AddDays(-5));
        var story = _store.Seed(new Story { AuthorUserId = ParentId, Scope = StoryScope.Creator, Status = StoryStatus.Ready, IsPublished = true });
        _store.Seed(new CreatorBalanceEntry { CreatorUserId = ParentId, Type = CreatorBalanceEntryType.PeriodEarning, AmountVnd = 9_000 });

        var result = await _sut.SuspendAsync(AdminId, ParentId, "Lượt đọc bất thường");

        Assert.Equal((Now, "Lượt đọc bất thường", AdminId), (open.EndsAt!.Value, open.EndReason, open.ClosedByUserId!.Value));
        Assert.Equal((true, "Mẹ Sóc"), (story.IsPublished, _parent.CommunityPenName));
        Assert.Equal(9_000, Assert.Single(_store.Items<CreatorBalanceEntry>()).AmountVnd);
        Assert.Equal(("Suspended", "Lượt đọc bất thường"), (result.IncomeStatus, result.SuspendedReason));
        VerifyNotified(NotificationType.ParentIncomeSuspended, "Lượt đọc bất thường");
        VerifyAudited("ParentIncomeSuspended");
        await Assert.ThrowsAsync<ConflictException>(() => _sut.SuspendAsync(AdminId, ParentId, "Lần nữa"));
    }

    [Fact]
    public async Task Suspend_NeedsAnEarningAccount() =>
        Assert.Equal("Tài khoản này hiện không nhận thu nhập.",
            (await Assert.ThrowsAsync<ConflictException>(() => _sut.SuspendAsync(AdminId, ParentId, "Lý do"))).Message);

    [Fact]
    public async Task Resume_OpensANewWindow_WithoutFillingTheGap()
    {
        SeedApproved();
        var old = Window(ParentIncomeWindowKind.Approved, Now.AddDays(-9), Now.AddDays(-3), "Đang kiểm tra");

        var result = await _sut.ResumeAsync(AdminId, ParentId);

        Assert.Equal((Now.AddDays(-3), "Đang kiểm tra"), (old.EndsAt!.Value, old.EndReason));
        Assert.Equal((Now, (DateTime?)null), _store.Items<ParentIncomeWindow>().Where(x => x != old).Select(x => (x.StartsAt, x.EndsAt)).Single());
        Assert.Equal(("Active", (string?)null), (result.IncomeStatus, result.SuspendedReason));
        VerifyNotified(NotificationType.ParentIncomeResumed, null);
        VerifyAudited("ParentIncomeResumed");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Resume_OnlyForSuspendedAccounts_NotAWayAroundApproval(bool earning)
    {
        // earning = false: bị dừng khi còn chuyển tiếp, chưa từng được duyệt nên phải qua đơn.
        if (earning) Window(ParentIncomeWindowKind.Approved, Now.AddDays(-1));
        else Window(ParentIncomeWindowKind.Transition, Now.AddDays(-9), Now.AddDays(-1), "Đã dừng");

        Assert.Equal("Tài khoản này không bị tạm dừng nhận thu nhập.",
            (await Assert.ThrowsAsync<ConflictException>(() => _sut.ResumeAsync(AdminId, ParentId))).Message);
        Assert.Single(_store.Items<ParentIncomeWindow>());
    }

    [Fact]
    public async Task List_PutsOldestPendingFirst_AndGetAddsStories()
    {
        _store.Seed(new ParentIncomeApplication { ApplicantUserId = 11, PenName = "Ba Khoai", CreatedAt = Now.AddDays(-3) });
        _store.Seed(new ParentIncomeApplication { ApplicantUserId = 12, PenName = "Cũ", CreatedAt = Now.AddDays(-9), Status = ParentIncomeApplicationStatus.Rejected });
        _store.Seed(new Story { Id = 70, Title = "Đang đăng", AuthorUserId = ParentId, Scope = StoryScope.Creator, Status = StoryStatus.Ready, IsPublished = true });
        _store.Seed(new Story { Id = 71, Title = "Truyện nhà", AuthorUserId = ParentId, Scope = StoryScope.Parent, Status = StoryStatus.Ready, IsPublished = true });
        _store.Seed(new Story
        {
            Id = 72, AuthorUserId = ParentId, Scope = StoryScope.Creator, ArchivedAt = Now, ArchivedReason = ArchivedReason.Copyright
        });
        _store.Seed(new Story
        {
            Id = 73, AuthorUserId = ParentId, Scope = StoryScope.Creator, ArchivedAt = Now, ArchivedReason = ArchivedReason.SupervisorPreference
        });

        var list = await _sut.ListAsync(ParentIncomeApplicationStatus.Pending, 1, 20);
        var detail = await _sut.GetAsync(_application.Id);

        Assert.Equal(["Ba Khoai", "Mẹ Sóc"], list.Items.Select(x => x.PenName));
        Assert.All(list.Items, x => Assert.Null(x.PublishedStories));
        Assert.Equal([new ParentIncomeStoryDto(70, "Đang đăng")], detail.PublishedStories!);
        Assert.Equal(1, detail.RemovedForViolationCount);
    }

    [Theory]
    [InlineData(UserRole.User)]
    [InlineData(UserRole.Moderator)]
    public async Task WithoutPermission_NothingWorks(UserRole role)
    {
        _store.Seed(new UserAccount { Id = 5, Role = role, Status = AccountStatus.Active });

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.ApproveAsync(5, _application.Id));
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.RejectAsync(5, _application.Id, "Lý do"));
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.SuspendAsync(5, ParentId, "Lý do"));
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.ResumeAsync(5, ParentId));
        AssertNothingChanged();
    }
}
