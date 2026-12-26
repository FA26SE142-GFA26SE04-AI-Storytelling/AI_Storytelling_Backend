using System.Text;
using Moq;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ParentIncome;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ParentIncome;

/// <summary>Phụ huynh nộp đơn nhận thu nhập và xem trạng thái của mình.</summary>
public class ParentIncomeServiceTests
{
    private const int ParentId = 10;
    private const string Introduction = "Mình viết truyện ngắn cho con mỗi tối trước khi ngủ.";
    private static readonly DateTime Now = new(2026, 12, 28, 3, 0, 0, DateTimeKind.Utc);

    private readonly InMemoryUnitOfWork _store = new();
    private readonly Mock<IRealtimeActivityPublisher> _activity = new();
    private readonly ParentIncomeService _sut;
    private readonly Story _share;

    public ParentIncomeServiceTests()
    {
        _store.Seed(new UserAccount { Id = ParentId, Username = "me_soc", FullName = "Trần Thu Hà", Role = UserRole.User, Status = AccountStatus.Active });
        _store.Seed(new ChildProfile { OwnerUserId = ParentId, Nickname = "Khoai" });
        _share = _store.Seed(new Story
        {
            AuthorUserId = ParentId, Scope = StoryScope.Creator, Status = StoryStatus.Ready, IsPublished = true, PublishedAt = Now.AddDays(-5)
        });
        _sut = new ParentIncomeService(_store, activityPublisher: _activity.Object, clock: new FixedClock(Now));
    }

    private static SubmitParentIncomeRequest Request(string penName = "Mẹ Sóc", string? introduction = Introduction,
        bool rights = true, bool terms = true, string? version = ParentIncomeService.CurrentTermsVersion) =>
        new(penName, introduction, rights, version, terms);

    private ParentIncomeApplication Application(ParentIncomeApplicationStatus status, string? reason = null) =>
        _store.Seed(new ParentIncomeApplication
        {
            ApplicantUserId = ParentId, PenName = "Tên cũ", Introduction = Introduction, Status = status,
            CreatedAt = Now.AddDays(-2), RejectionReason = reason
        });

    private void Window(ParentIncomeWindowKind kind, DateTime startsAt, DateTime? endsAt = null, string? reason = null) =>
        _store.Seed(new ParentIncomeWindow { UserId = ParentId, Kind = kind, StartsAt = startsAt, EndsAt = endsAt, EndReason = reason });

    [Fact]
    public async Task Submit_CreatesOnePendingApplication_AndTellsAdmins()
    {
        var result = await _sut.SubmitAsync(ParentId, Request("  Mẹ   Sóc "));

        var application = Assert.Single(_store.Items<ParentIncomeApplication>());
        Assert.Equal((ParentId, "Mẹ Sóc", "2026-12", Now, ParentIncomeApplicationStatus.Pending),
            (application.ApplicantUserId, application.PenName, application.TermsVersion, application.TermsAcceptedAt, application.Status));
        Assert.Equal(("Pending", false, (string?)null), (result.Status, result.CanApply, result.PenName));
        Assert.Equal("Mẹ Sóc", result.LatestApplication!.PenName);
        Assert.Contains($"lock:{ParentId}", _store.Calls);
        // Chưa được duyệt thì chưa có gì hiện công khai và chưa được tính tiền.
        Assert.Null(_store.Items<UserAccount>().Single().CommunityPenName);
        Assert.Empty(_store.Items<ParentIncomeWindow>());
        _activity.Verify(x => x.PublishToRolesAsync(It.Is<IEnumerable<string>>(roles => roles.Single() == "Administrator"),
            It.Is<RealtimeActivityEvent>(e => e.Topic == RealtimeTopics.AdminTodo && e.Action == "parent_income_application_submitted"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("draft")]
    [InlineData("removed")]
    [InlineData("rejected")]
    [InlineData("family")]
    public async Task Submit_NeedsAPublishedShare(string state)
    {
        if (state == "draft") _share.IsPublished = false;
        if (state == "removed") _share.ArchivedAt = Now.AddDays(-1);
        if (state == "rejected") _share.Status = StoryStatus.Rejected;
        if (state == "family") _share.Scope = StoryScope.Parent;

        var mine = await _sut.GetMineAsync(ParentId);
        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.SubmitAsync(ParentId, Request()));

        Assert.Equal((false, "published_story_required"), (mine.CanApply, mine.BlockedReason));
        Assert.Equal(("INCOME_PUBLISHED_STORY_REQUIRED", "Bạn cần có ít nhất 1 truyện đang ở thư viện cộng đồng."),
            (error.ErrorCode, error.Message));
    }

    [Theory]
    [InlineData(ParentIncomeApplicationStatus.Pending, false, "Pending")]
    [InlineData(ParentIncomeApplicationStatus.Approved, false, "Approved")]
    [InlineData(ParentIncomeApplicationStatus.Approved, true, "Suspended")]
    public async Task Submit_IsBlocked_WhenAlreadyHandled(ParentIncomeApplicationStatus status, bool suspended, string expected)
    {
        Application(status);
        if (status == ParentIncomeApplicationStatus.Approved)
            Window(ParentIncomeWindowKind.Approved, Now.AddDays(-1), suspended ? Now.AddHours(-1) : null, suspended ? "Lượt đọc bất thường" : null);

        var mine = await _sut.GetMineAsync(ParentId);
        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.SubmitAsync(ParentId, Request()));

        Assert.Equal((expected, false), (mine.Status, mine.CanApply));
        Assert.Equal(suspended ? "Lượt đọc bất thường" : null, mine.SuspendedReason);
        Assert.Equal(expected == "Approved" ? Now.AddDays(-1) : null, mine.EarningSince);
        Assert.Equal(("INCOME_APPLICATION_NOT_ALLOWED", "Bạn chưa thể nộp đơn lúc này."), (error.ErrorCode, error.Message));
        Assert.Single(_store.Items<ParentIncomeApplication>());
    }

    [Fact]
    public async Task Submit_AfterRejection_KeepsTheOldApplication()
    {
        Application(ParentIncomeApplicationStatus.Rejected, "Bút danh chưa rõ");
        var before = await _sut.GetMineAsync(ParentId);

        var after = await _sut.SubmitAsync(ParentId, Request());

        Assert.Equal(("Rejected", true, "Bút danh chưa rõ"), (before.Status, before.CanApply, before.LatestApplication!.RejectionReason));
        Assert.Equal("Pending", after.Status);
        Assert.Equal(2, _store.Items<ParentIncomeApplication>().Count);
    }

    public static TheoryData<SubmitParentIncomeRequest, string> InvalidRequests => new()
    {
        { Request(rights: false), "Bạn cần xác nhận có quyền chia sẻ truyện, tranh và giọng đọc." },
        { Request(terms: false), "Bạn cần đồng ý điều khoản nhận thu nhập." },
        { Request(version: "2025-01"), "Điều khoản vừa thay đổi. Hãy tải lại trang và đọc bản mới." },
        { Request(introduction: "Ngắn quá"), "Giới thiệu bản thân từ 20 đến 1000 ký tự." },
        { Request(introduction: null), "Giới thiệu bản thân từ 20 đến 1000 ký tự." },
        { Request(introduction: new string('a', 1001)), "Giới thiệu bản thân từ 20 đến 1000 ký tự." }
    };

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task Submit_RejectsIncompleteForm(SubmitParentIncomeRequest request, string message)
    {
        Assert.Equal(message, (await Assert.ThrowsAsync<BadRequestException>(() => _sut.SubmitAsync(ParentId, request))).Message);
        Assert.Empty(_store.Items<ParentIncomeApplication>());
    }

    [Fact]
    public async Task Submit_BlocksChildNicknameInPenName() =>
        Assert.Equal(PenNameRules.NotAllowedCode, (await Assert.ThrowsAsync<BadRequestException>(
            () => _sut.SubmitAsync(ParentId, Request("Mẹ Khoai")))).ErrorCode);

    [Theory]
    [InlineData("MẸ SÓC", NormalizationForm.FormC)]
    [InlineData("mẹ sóc", NormalizationForm.FormD)]
    public async Task Submit_BlocksPenNameOfAnotherParent(string penName, NormalizationForm form)
    {
        _store.Seed(new UserAccount { Id = 11, Role = UserRole.User, Status = AccountStatus.Active, CommunityPenName = "Mẹ Sóc" });

        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.SubmitAsync(ParentId, Request(penName.Normalize(form))));

        Assert.Equal((PenNameRules.TakenCode, "Bút danh này đã có người dùng."), (error.ErrorCode, error.Message));
    }

    [Theory]
    [InlineData("none", false)]
    [InlineData("window", true)]
    [InlineData("balance", true)]
    [InlineData("zero", false)]
    [InlineData("bank", true)]
    public async Task ShowPayouts_OnlyWhenThereIsSomethingToSee(string state, bool expected)
    {
        if (state == "window") Window(ParentIncomeWindowKind.Transition, Now.AddDays(-9), Now.AddDays(-1));
        if (state is "balance" or "zero")
            _store.Seed(new CreatorBalanceEntry { CreatorUserId = ParentId, Type = CreatorBalanceEntryType.PeriodEarning, AmountVnd = 5_000 });
        if (state == "zero")
            _store.Seed(new CreatorBalanceEntry { CreatorUserId = ParentId, Type = CreatorBalanceEntryType.Payout, AmountVnd = -5_000 });
        if (state == "bank") _store.Seed(new CreatorPayoutAccount { CreatorUserId = ParentId });

        Assert.Equal(expected, (await _sut.GetMineAsync(ParentId)).ShowPayouts);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public async Task TransitionEndsAt_OnlyWhileItLasts(int daysLeft, bool shown)
    {
        var end = Now.AddDays(daysLeft);
        Window(ParentIncomeWindowKind.Transition, Now.AddDays(-9), end);

        var mine = await _sut.GetMineAsync(ParentId);

        Assert.Equal(("None", true, shown ? end : (DateTime?)null), (mine.Status, mine.CanApply, mine.TransitionEndsAt));
    }

    [Theory]
    [InlineData(UserRole.ContentCreator)]
    [InlineData(UserRole.Moderator)]
    public async Task OtherRoles_AreForbidden(UserRole role)
    {
        _store.Items<UserAccount>().Single().Role = role;

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.GetMineAsync(ParentId));
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.SubmitAsync(ParentId, Request()));
    }

    internal sealed class FixedClock(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utcNow, TimeSpan.Zero);
    }
}
