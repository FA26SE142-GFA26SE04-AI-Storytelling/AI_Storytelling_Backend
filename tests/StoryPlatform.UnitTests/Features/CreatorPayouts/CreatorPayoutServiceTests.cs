using System.Text.Json;
using Moq;
using StoryPlatform.Application.Abstractions.Communication;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.Notifications.DTOs;
using StoryPlatform.Application.Common.Time;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.CreatorPayouts.DTOs;
using StoryPlatform.Application.Features.CreatorPayouts.Services;
using StoryPlatform.Application.Features.CreatorStatistics.DTOs;
using StoryPlatform.Application.Features.CreatorStatistics.Interfaces;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.CreatorPayouts;

/// <summary>Chi trả cho Creator (Luồng 5, 5h).</summary>
public sealed class CreatorPayoutServiceTests
{
    private const int AdminId = 1;
    private const int CreatorA = 2;
    private const int CreatorB = 3;
    private const int CreatorC = 4;

    private readonly InMemoryUnitOfWork _store = new();
    private readonly Mock<IAuditLogWriter> _audit = new();
    private readonly Mock<INotificationService> _notifications = new();
    private readonly Mock<ICreatorStatisticsService> _statistics = new();
    private readonly CreatorPayoutService _sut;

    public CreatorPayoutServiceTests()
    {
        _store.Seed(new UserAccount { Id = AdminId, Role = UserRole.Administrator, Status = AccountStatus.Active });
        _sut = new CreatorPayoutService(_store, _statistics.Object, _audit.Object, _notifications.Object);
    }

    private static DateTime Today => VietnamTime.LocalDate(DateTime.UtcNow);

    private void SeedCreator(int id, long balance, bool withAccount = true, AccountStatus status = AccountStatus.Active)
    {
        _store.Seed(new UserAccount
        {
            Id = id, Username = $"creator_{id}", FullName = $"Creator {id}", Role = UserRole.ContentCreator, Status = status
        });
        if (withAccount)
        {
            _store.Seed(new CreatorPayoutAccount
            {
                Id = id, CreatorUserId = id, BankName = "Vietcombank", AccountNumber = $"00110000{id:D4}",
                AccountHolderName = $"CREATOR {id}"
            });
        }

        if (balance != 0)
        {
            _store.Seed(new CreatorBalanceEntry
            {
                Id = 100 + id, CreatorUserId = id, Type = CreatorBalanceEntryType.PeriodEarning, AmountVnd = balance,
                ValidReads = 10
            });
        }
    }

    private static MarkCreatorPayoutPaidRequestDto Paid(long amount, string code = "FT26321123456", int creatorId = CreatorA) =>
        new()
        {
            AmountVnd = amount, BankTransactionCode = code, TransferredOn = Today,
            ExpectedBankName = "Vietcombank", ExpectedAccountNumber = $"00110000{creatorId:D4}",
            ExpectedAccountHolderName = $"CREATOR {creatorId}"
        };

    private long BalanceOf(int creatorId) =>
        _store.Items<CreatorBalanceEntry>().Where(entry => entry.CreatorUserId == creatorId).Sum(entry => entry.AmountVnd);

    private static UpdateCreatorPayoutAccountRequestDto AccountUpdate(string number = "123456789") => new()
    {
        BankName = " Vietcombank ", AccountNumber = number, AccountHolderName = " CREATOR 2 "
    };

    [Fact]
    public async Task UpdatePayoutAccount_FirstEntry_DoesNotHoldOrNotify()
    {
        SeedCreator(CreatorA, 0, withAccount: false);
        var email = new Mock<IEmailSender>();
        var service = new CreatorPayoutService(_store, _statistics.Object, _audit.Object, _notifications.Object,
            emailSender: email.Object);

        var result = await service.UpdatePayoutAccountAsync(CreatorA, AccountUpdate());

        Assert.Null(Assert.Single(_store.Items<CreatorPayoutAccount>()).LastChangedAt);
        Assert.Null(result.HoldUntil);
        _notifications.VerifyNoOtherCalls();
        email.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UpdatePayoutAccount_ChangedNumber_SetsLastChangedAt_NotifiesAndEmails()
    {
        SeedCreator(CreatorA, 0);
        var creator = _store.Items<UserAccount>().Single(user => user.Id == CreatorA);
        creator.Email = "creator@example.test";
        var email = new Mock<IEmailSender>();
        var service = new CreatorPayoutService(_store, _statistics.Object, _audit.Object, _notifications.Object,
            emailSender: email.Object);
        var before = DateTime.UtcNow;

        var result = await service.UpdatePayoutAccountAsync(CreatorA, AccountUpdate());

        var changedAt = Assert.Single(_store.Items<CreatorPayoutAccount>()).LastChangedAt;
        Assert.NotNull(changedAt);
        Assert.InRange(changedAt.Value, before, DateTime.UtcNow);
        Assert.Equal(DateTimeKind.Utc, changedAt.Value.Kind);
        Assert.Equal(changedAt.Value.AddDays(3), result.HoldUntil);
        var call = Assert.Single(_notifications.Invocations);
        Assert.Equal(CreatorA, call.Arguments[0]);
        Assert.Equal(NotificationType.AccountSecurityChanged, call.Arguments[1]);
        using var payload = JsonDocument.Parse(Assert.IsType<string>(call.Arguments[2]));
        Assert.Equal("PayoutAccountChanged", payload.RootElement.GetProperty("change").GetString());
        Assert.Equal("Vietcombank", payload.RootElement.GetProperty("bankName").GetString());
        Assert.Equal("*****6789", payload.RootElement.GetProperty("accountNumber").GetString());
        Assert.Equal(result.HoldUntil, payload.RootElement.GetProperty("holdUntil").GetDateTime());
        email.Verify(sender => sender.SendAccountSecurityChangedEmailAsync(
            creator.Email, creator.FullName, AccountSecurityChange.PayoutAccountChanged, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UpdatePayoutAccount_SameValuesWithSpaces_IsNotAChange()
    {
        SeedCreator(CreatorA, 0);
        var account = Assert.Single(_store.Items<CreatorPayoutAccount>());
        var previouslyChanged = DateTime.UtcNow.AddDays(-1);
        account.LastChangedAt = previouslyChanged;
        var email = new Mock<IEmailSender>();
        var service = new CreatorPayoutService(_store, _statistics.Object, _audit.Object, _notifications.Object,
            emailSender: email.Object);

        var result = await service.UpdatePayoutAccountAsync(CreatorA, AccountUpdate("0011 0000\t0002"));

        Assert.Equal(previouslyChanged, account.LastChangedAt);
        Assert.Equal(previouslyChanged.AddDays(3), result.HoldUntil);
        Assert.True(account.UpdatedAt > previouslyChanged);
        Assert.Single(_audit.Invocations);
        _notifications.VerifyNoOtherCalls();
        email.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdatePayoutAccount_EmailFails_StillSaves(bool networkFailure)
    {
        SeedCreator(CreatorA, 0);
        var email = new Mock<IEmailSender>();
        Exception failure = networkFailure
            ? new HttpRequestException("Test email network failure")
            : new InvalidOperationException("Test email failure");
        email.Setup(sender => sender.SendAccountSecurityChangedEmailAsync(It.IsAny<string>(), It.IsAny<string>(),
            AccountSecurityChange.PayoutAccountChanged, It.IsAny<CancellationToken>()))
            .ThrowsAsync(failure);
        var service = new CreatorPayoutService(_store, _statistics.Object, _audit.Object, _notifications.Object,
            emailSender: email.Object);

        await service.UpdatePayoutAccountAsync(CreatorA, AccountUpdate());

        Assert.Equal("123456789", Assert.Single(_store.Items<CreatorPayoutAccount>()).AccountNumber);
        _notifications.Verify(n => n.CreateAsync(CreatorA, NotificationType.AccountSecurityChanged,
            It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        email.Verify(sender => sender.SendAccountSecurityChangedEmailAsync(It.IsAny<string>(), It.IsAny<string>(),
            AccountSecurityChange.PayoutAccountChanged, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetDue_AccountOnHold_ListedWithHoldUntil()
    {
        SeedCreator(CreatorA, 300_000);
        SeedCreator(CreatorB, 250_000);
        var now = DateTime.UtcNow;
        _store.Items<CreatorPayoutAccount>().Single(a => a.CreatorUserId == CreatorA).LastChangedAt = now.AddDays(-1);
        _store.Items<CreatorPayoutAccount>().Single(a => a.CreatorUserId == CreatorB).LastChangedAt = now.AddDays(-4);

        var due = await _sut.GetDueAsync();

        Assert.Equal([CreatorA, CreatorB], due.Select(row => row.CreatorUserId));
        Assert.Equal(now.AddDays(2), due[0].HoldUntil);
        Assert.Null(due[1].HoldUntil);
    }

    [Fact]
    public async Task MarkPaid_DuringHold_IsConflict_AndRecordsNothing()
    {
        SeedCreator(CreatorA, 300_000);
        var changedAt = DateTime.UtcNow.AddDays(-1);
        Assert.Single(_store.Items<CreatorPayoutAccount>()).LastChangedAt = changedAt;

        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.MarkPaidAsync(AdminId, CreatorA, Paid(300_000)));

        Assert.Equal($"Thông tin nhận tiền vừa được đổi; tạm giữ chi trả đến {changedAt.AddDays(3).AddHours(7):HH:mm dd/MM/yyyy}.",
            error.Message);
        Assert.Equal(CreatorBalanceEntryType.PeriodEarning, Assert.Single(_store.Items<CreatorBalanceEntry>()).Type);
        _audit.VerifyNoOtherCalls();
        _notifications.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task MarkPaid_AfterHoldEnds_Records()
    {
        SeedCreator(CreatorA, 300_000);
        Assert.Single(_store.Items<CreatorPayoutAccount>()).LastChangedAt = DateTime.UtcNow.AddDays(-4);

        Assert.Equal("Paid", (await _sut.MarkPaidAsync(AdminId, CreatorA, Paid(300_000))).Status);
        Assert.Equal(0, BalanceOf(CreatorA));
    }

    [Fact]
    public async Task MarkPaid_HoldDaysZero_Records()
    {
        SeedCreator(CreatorA, 300_000);
        Assert.Single(_store.Items<CreatorPayoutAccount>()).LastChangedAt = DateTime.UtcNow.AddMinutes(-1);
        _store.Seed(new PlanSettings { Id = PlanSettings.SingletonId, PayoutAccountChangeHoldDays = 0 });

        Assert.Equal("Paid", (await _sut.MarkPaidAsync(AdminId, CreatorA, Paid(300_000))).Status);
        Assert.Equal(0, BalanceOf(CreatorA));
    }

    [Fact]
    public async Task GetOverview_ReturnsHoldUntilAndHoldDays()
    {
        SeedCreator(CreatorA, 100_000);
        var changedAt = DateTime.UtcNow.AddDays(-1);
        Assert.Single(_store.Items<CreatorPayoutAccount>()).LastChangedAt = changedAt;
        var settings = new PlanSettings { Id = PlanSettings.SingletonId, PayoutAccountChangeHoldDays = 7 };
        _store.Seed(settings);

        var overview = await _sut.GetOverviewAsync(CreatorA);
        Assert.Equal(7, overview.AccountChangeHoldDays);
        Assert.Equal(changedAt.AddDays(7), overview.PayoutAccount!.HoldUntil);
        Assert.Empty(await _sut.GetDueAsync());

        settings.PayoutAccountChangeHoldDays = 0;
        overview = await _sut.GetOverviewAsync(CreatorA);
        Assert.Equal(0, overview.AccountChangeHoldDays);
        Assert.Null(overview.PayoutAccount!.HoldUntil);
    }

    // ---------- Danh sách chi ----------

    private void SetMinimumPayout(long minimum) =>
        _store.Seed(new PlanSettings { Id = PlanSettings.SingletonId, MinimumPayoutVnd = minimum });

    [Fact]
    public async Task GetDue_DefaultMinimum_ListsActiveCreatorsFrom200k_FlagsMissingAccount()
    {
        SeedCreator(CreatorA, 655_000);                                       // AC1
        SeedCreator(CreatorB, 300_000, withAccount: false);                   // AC4: chưa nhập thông tin, vẫn liệt kê
        SeedCreator(CreatorC, 78_600);                                        // AC2: dưới mức chi mặc định
        SeedCreator(5, 500_000, status: AccountStatus.Suspended);             // bị vô hiệu hoá
        SeedCreator(6, 200_000);                                              // đúng mức tối thiểu

        var due = await _sut.GetDueAsync();

        // Dòng có tài khoản trước (số dư giảm dần), dòng thiếu tài khoản sau.
        Assert.Equal([CreatorA, 6, CreatorB], due.Select(row => row.CreatorUserId));
        var a = due[0];
        Assert.True(a.HasPayoutAccount);
        Assert.Equal(655_000, a.BalanceVnd);
        Assert.Equal("Vietcombank", a.BankName);
        Assert.Equal("001100000002", a.AccountNumber);
        Assert.Equal("CREATOR 2", a.AccountHolderName);
        var b = due[2];
        Assert.False(b.HasPayoutAccount);
        Assert.Equal(300_000, b.BalanceVnd);
        Assert.Null(b.BankName);
        Assert.Null(b.AccountNumber);
        Assert.Null(b.AccountHolderName);
        Assert.Null(b.HoldUntil);
    }

    [Fact]
    public async Task GetOverview_WithoutPayoutAccount_ShowsReminderAndKeepsBalance()
    {
        SeedCreator(CreatorB, 300_000, withAccount: false);

        var overview = await _sut.GetOverviewAsync(CreatorB);

        Assert.Equal(300_000, overview.BalanceVnd);
        Assert.False(overview.HasPayoutAccount);
        Assert.NotNull(overview.Reminder);
        Assert.Null(overview.PayoutAccount);
        Assert.Equal(200_000, overview.MinimumPayoutVnd);
    }

    [Theory]
    [InlineData(0L, new[] { CreatorA, CreatorC })]          // 0 = không có mức tối thiểu, số dư 0 vẫn không được chi
    [InlineData(50_000L, new[] { CreatorA, CreatorC })]
    [InlineData(700_000L, new int[0])]
    public async Task GetDue_UsesTheMinimumAdminSet(long minimum, int[] expected)
    {
        SetMinimumPayout(minimum);
        SeedCreator(CreatorA, 655_000);
        SeedCreator(CreatorC, 78_600);
        SeedCreator(6, 0);

        var due = await _sut.GetDueAsync();

        Assert.Equal(expected, due.Select(row => row.CreatorUserId));
        Assert.Equal(minimum, (await _sut.GetOverviewAsync(CreatorA)).MinimumPayoutVnd);
    }

    [Fact]
    public async Task GetOverview_NonCreator_IsNotFound()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetOverviewAsync(AdminId));
    }

    // ---------- Thông tin nhận tiền ----------

    [Fact]
    public async Task UpdatePayoutAccount_CreatesThenUpdates_AndAuditsMaskedNumber()
    {
        SeedCreator(CreatorB, 0, withAccount: false);

        await _sut.UpdatePayoutAccountAsync(CreatorB, new UpdateCreatorPayoutAccountRequestDto
        {
            BankName = " Techcombank ", AccountNumber = "1903 6612 3456 78", AccountHolderName = " NGUYEN VAN B "
        });
        var updated = await _sut.UpdatePayoutAccountAsync(CreatorB, new UpdateCreatorPayoutAccountRequestDto
        {
            BankName = "ACB", AccountNumber = "987654321", AccountHolderName = "NGUYEN VAN B"
        });

        var account = Assert.Single(_store.Items<CreatorPayoutAccount>());
        Assert.Equal("ACB", account.BankName);
        Assert.Equal("987654321", account.AccountNumber);
        Assert.Equal("987654321", updated.AccountNumber);
        _audit.Verify(a => a.LogAsync(CreatorB, "CreatorPayoutAccountUpdated", nameof(CreatorPayoutAccount), account.Id,
            null, It.Is<object>(state => state.ToString()!.Contains("**********5678")), It.IsAny<CancellationToken>()), Times.Once);
        _audit.Verify(a => a.LogAsync(CreatorB, "CreatorPayoutAccountUpdated", nameof(CreatorPayoutAccount), account.Id,
            It.Is<object>(state => state != null && state.ToString()!.Contains("Techcombank")),
            It.Is<object>(state => state.ToString()!.Contains("*****4321")), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("V", "123456789", "NGUYEN VAN B")]
    [InlineData("Vietcombank", "12345", "NGUYEN VAN B")]
    [InlineData("Vietcombank", "12345abc90", "NGUYEN VAN B")]
    [InlineData("Vietcombank", "123456789", " ")]
    public async Task UpdatePayoutAccount_InvalidInput_IsBadRequest(string bank, string number, string holder)
    {
        SeedCreator(CreatorB, 0, withAccount: false);

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdatePayoutAccountAsync(CreatorB,
            new UpdateCreatorPayoutAccountRequestDto { BankName = bank, AccountNumber = number, AccountHolderName = holder }));
        Assert.Empty(_store.Items<CreatorPayoutAccount>());
    }

    // ---------- Đánh dấu Đã chi ----------

    [Fact]
    public async Task MarkPaid_RecordsPayoutZeroesBalanceNotifiesAndAudits()
    {
        SeedCreator(CreatorA, 655_000);

        var payout = await _sut.MarkPaidAsync(AdminId, CreatorA, Paid(655_000));

        Assert.Equal(0, BalanceOf(CreatorA));                                 // AC3
        Assert.Equal(655_000, payout.AmountVnd);
        Assert.Equal("Paid", payout.Status);
        Assert.Equal("FT26321123456", payout.BankTransactionCode);
        Assert.Equal("001100000002", payout.AccountNumber);
        Assert.Contains($"lock:{CreatorA}", _store.Calls);
        _notifications.Verify(n => n.CreateStoredAsync(CreatorA, NotificationType.CreatorPayoutPaid,
            It.Is<string>(json => json.Contains("655000")), It.IsAny<CancellationToken>()), Times.Once);
        _audit.Verify(a => a.LogAsync(AdminId, "CreatorPayoutMarkedPaid", nameof(CreatorBalanceEntry), payout.PayoutId,
            It.IsAny<object>(), It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);

        var overview = await _sut.GetOverviewAsync(CreatorA);
        var history = Assert.Single(overview.Payouts);
        Assert.Equal(655_000, history.AmountVnd);
        Assert.Equal(0, overview.BalanceVnd);
        Assert.Empty(await _sut.GetDueAsync());
    }

    [Fact]
    public async Task MarkPaid_SecondTimeForSameBalance_IsRejectedWithoutNewPayout()
    {
        SeedCreator(CreatorA, 655_000);
        await _sut.MarkPaidAsync(AdminId, CreatorA, Paid(655_000));

        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.MarkPaidAsync(AdminId, CreatorA, Paid(655_000)));

        Assert.Contains("về 0", error.Message);
        Assert.Single(_store.Items<CreatorBalanceEntry>(), entry => entry.Type == CreatorBalanceEntryType.Payout);
    }

    [Theory]
    [InlineData("FT26321123456")]
    [InlineData("  ft26321123456 ")]
    public async Task MarkPaid_TransactionCodeOfAnotherPayout_IsConflict_AndRecordsNothing(string code)
    {
        SeedCreator(CreatorA, 655_000);
        SeedCreator(CreatorB, 300_000);
        await _sut.MarkPaidAsync(AdminId, CreatorA, Paid(655_000));

        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            _sut.MarkPaidAsync(AdminId, CreatorB, Paid(300_000, code, CreatorB)));

        Assert.Contains("đã được dùng cho một lần chi khác", error.Message);
        Assert.Equal(300_000, BalanceOf(CreatorB));
        Assert.Single(_store.Items<CreatorBalanceEntry>(), entry => entry.Type == CreatorBalanceEntryType.Payout);
        Assert.Contains($"lock:{int.MinValue + 1}", _store.Calls);
    }

    [Fact]
    public async Task MarkPaid_TransactionCodeOfCancelledPayout_CanBeUsedAgain()
    {
        SeedCreator(CreatorA, 655_000);
        SeedCreator(CreatorB, 300_000);
        var wrong = await _sut.MarkPaidAsync(AdminId, CreatorA, Paid(655_000));
        await _sut.CancelPayoutAsync(AdminId, wrong.PayoutId, new CancelCreatorPayoutRequestDto { Reason = "Ghi nhầm tác giả" });

        await _sut.MarkPaidAsync(AdminId, CreatorB, Paid(300_000, creatorId: CreatorB));

        Assert.Equal(655_000, BalanceOf(CreatorA));
        Assert.Equal(0, BalanceOf(CreatorB));
    }

    [Theory]
    [InlineData("Vietcombank", "001100009999", "CREATOR 2")]
    [InlineData("Techcombank", "001100000002", "CREATOR 2")]
    [InlineData("Vietcombank", "001100000002", "Creator 2")]
    public async Task MarkPaid_AccountChangedAfterAdminSawIt_IsConflict_AndRecordsNothing(
        string bank, string number, string holder)
    {
        SeedCreator(CreatorA, 655_000);
        var request = Paid(655_000);
        request.ExpectedBankName = bank;
        request.ExpectedAccountNumber = number;
        request.ExpectedAccountHolderName = holder;

        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.MarkPaidAsync(AdminId, CreatorA, request));

        Assert.Equal("Thông tin nhận tiền của nhà sáng tạo vừa thay đổi. Tải lại danh sách chi và kiểm tra tài khoản trước khi ghi nhận.", error.Message);
        Assert.Equal(655_000, BalanceOf(CreatorA));
        Assert.DoesNotContain(_store.Items<CreatorBalanceEntry>(), entry => entry.Type == CreatorBalanceEntryType.Payout);
        Assert.Contains("rollback", _store.Calls);
        _audit.VerifyNoOtherCalls();
        _notifications.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task MarkPaid_ExpectedAccountNumberWithSpaces_MatchesAndRecords()
    {
        SeedCreator(CreatorA, 655_000);
        var request = Paid(655_000);
        request.ExpectedBankName = " Vietcombank ";
        request.ExpectedAccountNumber = "0011\t0000 0002";
        request.ExpectedAccountHolderName = " CREATOR 2 ";

        await _sut.MarkPaidAsync(AdminId, CreatorA, request);

        var payout = Assert.Single(_store.Items<CreatorBalanceEntry>(), entry => entry.Type == CreatorBalanceEntryType.Payout);
        Assert.Equal("001100000002", payout.AccountNumber);
    }

    [Theory]
    [InlineData(null, "001100000002", "CREATOR 2")]
    [InlineData(" ", "001100000002", "CREATOR 2")]
    [InlineData("Vietcombank", null, "CREATOR 2")]
    [InlineData("Vietcombank", " \t", "CREATOR 2")]
    [InlineData("Vietcombank", "001100000002", null)]
    [InlineData("Vietcombank", "001100000002", "")]
    public async Task MarkPaid_WithoutExpectedAccount_IsBadRequest(string? bank, string? number, string? holder)
    {
        SeedCreator(CreatorA, 655_000);
        var request = Paid(655_000);
        request.ExpectedBankName = bank!;
        request.ExpectedAccountNumber = number!;
        request.ExpectedAccountHolderName = holder!;

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.MarkPaidAsync(AdminId, CreatorA, request));

        Assert.Equal("Cần gửi thông tin nhận tiền đã dùng để chuyển khoản.", error.Message);
        Assert.DoesNotContain("begin", _store.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task MarkPaid_WithoutTransactionCode_IsBadRequest(string code)
    {
        SeedCreator(CreatorA, 655_000);

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.MarkPaidAsync(AdminId, CreatorA, Paid(655_000, code)));
        Assert.Equal(655_000, BalanceOf(CreatorA));
    }

    [Fact]
    public async Task MarkPaid_WithoutOrFutureTransferDate_IsBadRequest()
    {
        SeedCreator(CreatorA, 655_000);

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.MarkPaidAsync(AdminId, CreatorA,
            new MarkCreatorPayoutPaidRequestDto
            {
                AmountVnd = 655_000, BankTransactionCode = "FT1",
                ExpectedBankName = "Vietcombank", ExpectedAccountNumber = "001100000002",
                ExpectedAccountHolderName = "CREATOR 2"
            }));
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.MarkPaidAsync(AdminId, CreatorA,
            new MarkCreatorPayoutPaidRequestDto
            {
                AmountVnd = 655_000, BankTransactionCode = "FT1", TransferredOn = Today.AddDays(1),
                ExpectedBankName = "Vietcombank", ExpectedAccountNumber = "001100000002",
                ExpectedAccountHolderName = "CREATOR 2"
            }));
    }

    [Fact]
    public async Task MarkPaid_AmountDifferentFromBalance_IsConflict()
    {
        SeedCreator(CreatorA, 655_000);

        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.MarkPaidAsync(AdminId, CreatorA, Paid(600_000)));

        Assert.Contains("655,000", error.Message.Replace('.', ','));
        Assert.Equal(655_000, BalanceOf(CreatorA));
    }

    [Fact]
    public async Task MarkPaid_BelowTheMinimumAdminSet_IsConflict_ThenPaidOnceTheMinimumIsLowered()
    {
        SeedCreator(CreatorC, 78_600);

        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.MarkPaidAsync(AdminId, CreatorC, Paid(78_600, creatorId: CreatorC)));
        Assert.Contains("200", error.Message);
        Assert.Equal(78_600, BalanceOf(CreatorC));

        SetMinimumPayout(0);
        await _sut.MarkPaidAsync(AdminId, CreatorC, Paid(78_600, creatorId: CreatorC));

        Assert.Equal(0, BalanceOf(CreatorC));
    }

    [Fact]
    public async Task MarkPaid_ZeroBalanceWithoutAccountOrSuspended_IsConflict()
    {
        SetMinimumPayout(0);
        SeedCreator(6, 0);
        SeedCreator(CreatorB, 300_000, withAccount: false);
        SeedCreator(5, 500_000, status: AccountStatus.Suspended);

        await Assert.ThrowsAsync<ConflictException>(() => _sut.MarkPaidAsync(AdminId, 6, Paid(0, creatorId: 6)));
        await Assert.ThrowsAsync<ConflictException>(() => _sut.MarkPaidAsync(AdminId, CreatorB, Paid(300_000, creatorId: CreatorB)));
        await Assert.ThrowsAsync<ConflictException>(() => _sut.MarkPaidAsync(AdminId, 5, Paid(500_000, creatorId: 5)));
        Assert.DoesNotContain(_store.Items<CreatorBalanceEntry>(), entry => entry.Type == CreatorBalanceEntryType.Payout);
    }

    [Fact]
    public async Task MarkPaid_ByNonAdmin_IsForbidden()
    {
        SeedCreator(CreatorA, 655_000);

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.MarkPaidAsync(CreatorA, CreatorA, Paid(655_000)));
    }

    // ---------- Huỷ lần chi ----------

    [Fact]
    public async Task CancelPayout_RestoresBalanceOnce_AndShowsCancelledInHistory()
    {
        SeedCreator(CreatorA, 655_000);
        var payout = await _sut.MarkPaidAsync(AdminId, CreatorA, Paid(655_000));

        var cancelled = await _sut.CancelPayoutAsync(AdminId, payout.PayoutId,
            new CancelCreatorPayoutRequestDto { Reason = "Ngân hàng trả lại tiền do sai tên chủ tài khoản" });

        Assert.Equal("Cancelled", cancelled.Status);
        Assert.Equal(655_000, BalanceOf(CreatorA));
        await Assert.ThrowsAsync<ConflictException>(() => _sut.CancelPayoutAsync(AdminId, payout.PayoutId,
            new CancelCreatorPayoutRequestDto { Reason = "lần nữa" }));
        Assert.Equal(655_000, BalanceOf(CreatorA));

        var history = Assert.Single((await _sut.GetOverviewAsync(CreatorA)).Payouts);
        Assert.Equal("Cancelled", history.Status);
        Assert.Equal("Ngân hàng trả lại tiền do sai tên chủ tài khoản", history.CancelReason);
        _audit.Verify(a => a.LogAsync(AdminId, "CreatorPayoutCancelled", nameof(CreatorBalanceEntry), payout.PayoutId,
            It.IsAny<object>(), It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
        _notifications.Verify(n => n.CreateStoredAsync(CreatorA, NotificationType.CreatorPayoutCancelled,
            It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);

        // Số dư được cộng lại nên Admin chi lại được.
        Assert.Single(await _sut.GetDueAsync());
    }

    [Fact]
    public async Task CancelPayout_WithoutReasonOrUnknownPayout_IsRejected()
    {
        SeedCreator(CreatorA, 655_000);
        var payout = await _sut.MarkPaidAsync(AdminId, CreatorA, Paid(655_000));

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.CancelPayoutAsync(AdminId, payout.PayoutId,
            new CancelCreatorPayoutRequestDto { Reason = " " }));
        // Bút toán thu nhập không phải lần chi.
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.CancelPayoutAsync(AdminId, 100 + CreatorA,
            new CancelCreatorPayoutRequestDto { Reason = "Sai" }));
        Assert.Equal(0, BalanceOf(CreatorA));
    }

    // ---------- Chốt kỳ ----------

    private void SetupEarnings(params (int Creator, int Reads, long Earnings)[] rows) =>
        _statistics.Setup(s => s.GetPeriodEarningsAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CreatorPeriodEarningsDto
            {
                CreatorFundVnd = 1_000_000,
                TotalValidReads = rows.Sum(row => row.Reads),
                Creators = rows.Select(row => new CreatorPeriodEarningDto
                {
                    CreatorUserId = row.Creator, ValidReads = row.Reads, EarningsVnd = row.Earnings
                }).ToList()
            });

    [Fact]
    public async Task CloseDuePeriod_BeforeDay8_DoesNothing()
    {
        // 23:00 UTC ngày 6/12 = 06:00 ngày 7/12 giờ Việt Nam.
        var closed = await _sut.CloseDuePeriodAsync(new DateTime(2026, 12, 6, 23, 0, 0, DateTimeKind.Utc));

        Assert.False(closed);
        Assert.Empty(_store.Items<CreatorEarningPeriod>());
        _statistics.Verify(s => s.GetPeriodEarningsAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task CloseDuePeriod_FromDay8_CreditsPreviousMonthOnce_AndAccumulatesWithOldBalance()
    {
        SeedCreator(CreatorA, 0);
        SeedCreator(CreatorC, 78_600);                                        // số dư cũ dưới mức chi
        SeedCreator(5, 0, status: AccountStatus.Suspended);
        SetupEarnings((CreatorA, 60, 655_000), (CreatorC, 20, 150_000), (5, 5, 40_000), (6, 1, 0));
        // 17:00 UTC ngày 7/12 = 00:00 ngày 8/12 giờ Việt Nam.
        var now = new DateTime(2026, 12, 7, 17, 0, 0, DateTimeKind.Utc);

        Assert.True(await _sut.CloseDuePeriodAsync(now));
        Assert.False(await _sut.CloseDuePeriodAsync(now.AddHours(1)));

        _statistics.Verify(s => s.GetPeriodEarningsAsync(
            new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc),
            It.IsAny<CancellationToken>()), Times.Once);
        var period = Assert.Single(_store.Items<CreatorEarningPeriod>());
        Assert.Equal(new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), period.PeriodMonth);
        Assert.Equal(new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), period.PeriodStart);
        Assert.Equal(new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc), period.PeriodEnd);
        Assert.Equal(845_000, period.DistributedVnd);
        Assert.Equal(655_000, BalanceOf(CreatorA));
        Assert.Equal(228_600, BalanceOf(CreatorC));                           // cộng dồn sang kỳ sau
        Assert.Equal(40_000, BalanceOf(5));                                   // bị vô hiệu hoá vẫn giữ số dư
        Assert.DoesNotContain(_store.Items<CreatorBalanceEntry>(), entry => entry.CreatorUserId == 6);
        Assert.Contains($"lock:{int.MinValue}", _store.Calls);

        var earnings = (await _sut.GetOverviewAsync(CreatorA)).Earnings;
        var earning = Assert.Single(earnings);
        Assert.Equal(period.PeriodMonth, earning.PeriodMonth);
        Assert.Equal(60, earning.ValidReads);
        Assert.Equal([CreatorA, CreatorC], (await _sut.GetDueAsync()).Select(row => row.CreatorUserId));
    }

    [Fact]
    public async Task CloseDuePeriod_SkipsDeletedAccounts()
    {
        SeedCreator(CreatorA, 0);
        _store.Seed(new UserAccount { Id = 9, Role = UserRole.User, Status = AccountStatus.Active, IsDeleted = true });
        SetupEarnings((CreatorA, 60, 655_000), (9, 20, 150_000));

        Assert.True(await _sut.CloseDuePeriodAsync(new DateTime(2026, 12, 7, 17, 0, 0, DateTimeKind.Utc)));

        Assert.Equal(655_000, Assert.Single(_store.Items<CreatorEarningPeriod>()).DistributedVnd);
        Assert.Equal((655_000L, 0L), (BalanceOf(CreatorA), BalanceOf(9)));
    }

    [Theory]
    [InlineData(1, 1, true)]     // ngày chốt 1: chốt tháng 11 ngay ngày 1/12
    [InlineData(15, 14, false)]  // ngày chốt 15: ngày 14/12 chưa chốt
    [InlineData(15, 15, true)]
    public async Task CloseDuePeriod_UsesTheCloseDayAdminSet(int closeDay, int vietnamDay, bool expected)
    {
        _store.Seed(new PlanSettings { Id = PlanSettings.SingletonId, CreatorPeriodCloseDay = closeDay });
        SeedCreator(CreatorA, 0);
        SetupEarnings((CreatorA, 10, 69_000));
        // 03:00 UTC = 10:00 giờ Việt Nam cùng ngày.
        var now = new DateTime(2026, 12, vietnamDay, 3, 0, 0, DateTimeKind.Utc);

        Assert.Equal(expected, await _sut.CloseDuePeriodAsync(now));

        Assert.Equal(expected ? 69_000 : 0, BalanceOf(CreatorA));
        Assert.Equal(closeDay, (await _sut.GetOverviewAsync(CreatorA)).PeriodCloseDay);
    }

    [Fact]
    public async Task CloseDuePeriod_January_ClosesDecemberOfPreviousYear()
    {
        SetupEarnings();

        Assert.True(await _sut.CloseDuePeriodAsync(new DateTime(2027, 1, 10, 3, 0, 0, DateTimeKind.Utc)));

        Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), Assert.Single(_store.Items<CreatorEarningPeriod>()).PeriodMonth);
    }

    // ---------- Phụ huynh chia sẻ truyện ----------

    private const int ParentId = 9;

    private UserAccount SeedParent(long balance, bool withAccount = true, AccountStatus status = AccountStatus.Active)
    {
        SeedCreator(ParentId, balance, withAccount, status);
        var parent = _store.Items<UserAccount>().Single(user => user.Id == ParentId);
        parent.Role = UserRole.User;
        return parent;
    }

    [Fact]
    public async Task ClosedPeriod_CreditsParent_AndListsThemAsDueWithTheirRole()
    {
        SeedCreator(CreatorA, 0);
        SeedParent(0);
        SetupEarnings((CreatorA, 60, 655_000), (ParentId, 30, 300_000));

        Assert.True(await _sut.CloseDuePeriodAsync(new DateTime(2026, 12, 7, 17, 0, 0, DateTimeKind.Utc)));

        Assert.Equal(300_000, BalanceOf(ParentId));
        Assert.Equal([(CreatorA, "ContentCreator"), (ParentId, "User")],
            (await _sut.GetDueAsync()).Select(row => (row.CreatorUserId, row.AccountRole)));
    }

    [Fact]
    public async Task ParentWithoutBankAccount_IsRemindedWhenThePeriodCloses()
    {
        SeedParent(0, withAccount: false);
        SetupEarnings((ParentId, 30, 300_000));

        await _sut.CloseDuePeriodAsync(new DateTime(2026, 12, 7, 17, 0, 0, DateTimeKind.Utc));

        _notifications.Verify(n => n.CreateStoredAsync(ParentId, NotificationType.CreatorPayoutAccountRequired,
            It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Admin_CanPayAndCancelParentPayout()
    {
        SeedParent(300_000);

        var payout = await _sut.MarkPaidAsync(AdminId, ParentId, Paid(300_000, creatorId: ParentId));
        Assert.Equal(0, BalanceOf(ParentId));

        await _sut.CancelPayoutAsync(AdminId, payout.PayoutId, new CancelCreatorPayoutRequestDto { Reason = "Ngân hàng trả lại" });
        Assert.Equal(300_000, BalanceOf(ParentId));
    }

    [Fact]
    public async Task SuspendedParent_IsNotDue_AndCannotBePaid()
    {
        SeedParent(300_000, status: AccountStatus.Suspended);

        Assert.Empty(await _sut.GetDueAsync());
        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.MarkPaidAsync(AdminId, ParentId, Paid(300_000, creatorId: ParentId)));
        Assert.StartsWith("Tác giả đang bị vô hiệu hoá", error.Message);
    }

    // ---------- Chốt kỳ ngay ----------

    private static DateTime Day(int month, int day, int year = 2026) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private void SeedPeriod(int id, DateTime start, DateTime end) =>
        _store.Seed(new CreatorEarningPeriod
        {
            Id = id, PeriodMonth = new DateTime(start.Year, start.Month, 1, 0, 0, 0, DateTimeKind.Utc),
            PeriodStart = start, PeriodEnd = end
        });

    private void VerifyEarningsFor(DateTime start, DateTime end) =>
        _statistics.Verify(s => s.GetPeriodEarningsAsync(start, end, It.IsAny<CancellationToken>()), Times.Once);

    [Fact]
    public async Task CloseNow_AfterPreviousMonthClosed_ClosesFromDay1ToYesterday_CreditsAtOnce_AndLogsAudit()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SetMinimumPayout(0);
        SeedCreator(CreatorA, 0);
        SetupEarnings((CreatorA, 28, 69_000), (6, 1, 0));
        // 16:00 UTC ngày 26/11 = 23:00 ngày 26/11 giờ Việt Nam.
        var now = new DateTime(2026, 11, 26, 16, 0, 0, DateTimeKind.Utc);

        var closed = await _sut.CloseNowAsync(AdminId, now);

        VerifyEarningsFor(Day(11, 1), Day(11, 25));
        Assert.Equal(Day(11, 1), closed.PeriodStart);
        Assert.Equal(Day(11, 25), closed.PeriodEnd);
        // 00:00 ngày 26/11 giờ Việt Nam.
        Assert.Equal(new DateTime(2026, 11, 25, 17, 0, 0, DateTimeKind.Utc),
            _store.Items<CreatorEarningPeriod>().Single(period => period.Id == closed.Id).ReadsCountedUntil);
        Assert.Equal(69_000, closed.DistributedVnd);
        Assert.Equal(1, closed.CreditedCreators);
        Assert.Equal(69_000, BalanceOf(CreatorA));
        Assert.Equal([CreatorA], (await _sut.GetDueAsync()).Select(row => row.CreatorUserId));   // mức chi tối thiểu 0
        Assert.Contains($"lock:{int.MinValue}", _store.Calls);
        _audit.Verify(a => a.LogAsync(AdminId, "CreatorEarningPeriodClosedNow", nameof(CreatorEarningPeriod), closed.Id,
            null, It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);

        var earning = Assert.Single((await _sut.GetOverviewAsync(CreatorA)).Earnings);
        Assert.Equal(Day(11, 1), earning.PeriodStart);
        Assert.Equal(Day(11, 25), earning.PeriodEnd);
    }

    [Fact]
    public async Task CloseNow_TwiceTheSameDay_IsConflict_AndDoesNotCreditTwice()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SeedCreator(CreatorA, 0);
        SetupEarnings((CreatorA, 10, 50_000));
        var now = new DateTime(2026, 11, 26, 3, 0, 0, DateTimeKind.Utc);
        await _sut.CloseNowAsync(AdminId, now);

        await Assert.ThrowsAsync<ConflictException>(() => _sut.CloseNowAsync(AdminId, now.AddHours(5)));

        Assert.Equal(50_000, BalanceOf(CreatorA));
        Assert.Equal(2, _store.Items<CreatorEarningPeriod>().Count());
    }

    [Theory]
    [InlineData(20)]
    [InlineData(3)]   // 03:00 giờ Việt Nam vẫn là ngày hôm trước theo UTC
    public async Task CloseNow_EndsYesterday_AndTheNextDayStartsFromToday(int vietnamHour)
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SetupEarnings();
        var now = Day(11, 23).AddHours(vietnamHour - 7);

        Assert.Equal(Day(11, 22), (await _sut.CloseNowAsync(AdminId, now)).PeriodEnd);
        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.CloseNowAsync(AdminId, now.AddHours(1)));
        Assert.Contains("đến hết hôm qua", error.Message);
        await _sut.CloseNowAsync(AdminId, now.AddDays(1));

        VerifyEarningsFor(Day(11, 23), Day(11, 23));
    }

    [Fact]
    public async Task CloseNow_OnDay1_ClosesThroughTheEndOfLastMonth()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SetupEarnings();

        await _sut.CloseNowAsync(AdminId, new DateTime(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc));

        VerifyEarningsFor(Day(11, 1), Day(11, 30));
    }

    [Fact]
    public async Task CloseNow_NothingClosedYet_StartsFromDay1OfPreviousMonth()
    {
        SetupEarnings();

        await _sut.CloseNowAsync(AdminId, new DateTime(2026, 11, 26, 3, 0, 0, DateTimeKind.Utc));

        VerifyEarningsFor(Day(10, 1), Day(11, 25));
    }

    [Fact]
    public async Task CloseNow_RecordsCycleDaysFundBasis()
    {
        SetupEarnings();

        await _sut.CloseNowAsync(AdminId, new DateTime(2026, 11, 26, 3, 0, 0, DateTimeKind.Utc));

        var period = _store.Items<CreatorEarningPeriod>().Single();
        Assert.Equal(CreatorFundBasis.CycleDays, period.FundBasis);
    }

    [Fact]
    public async Task CloseDue_AfterCloseNow_ClosesOnlyTheRestOfTheMonth()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SeedPeriod(2, Day(11, 1), Day(11, 26));
        _store.Seed(new PlanSettings { Id = PlanSettings.SingletonId, CreatorPeriodCloseDay = 1 });
        SetupEarnings();
        var now = new DateTime(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc);

        Assert.True(await _sut.CloseDuePeriodAsync(now));
        Assert.False(await _sut.CloseDuePeriodAsync(now.AddHours(1)));

        VerifyEarningsFor(Day(11, 27), Day(11, 30));
        Assert.Equal(Day(11, 1), _store.Items<CreatorEarningPeriod>().Single(period => period.PeriodStart == Day(11, 27)).PeriodMonth);
    }

    [Fact]
    public async Task CloseNow_BeforeTheMonthlyClose_CoversTheRestOfLastMonth_SoTheWorkerSkipsIt()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SeedPeriod(2, Day(11, 1), Day(11, 26));
        SetupEarnings();

        // Ngày chốt mặc định là 8: ngày 3/12 worker chưa chốt tháng 11, Admin bấm Chốt kỳ ngay.
        await _sut.CloseNowAsync(AdminId, new DateTime(2026, 12, 3, 3, 0, 0, DateTimeKind.Utc));
        Assert.False(await _sut.CloseDuePeriodAsync(new DateTime(2026, 12, 8, 3, 0, 0, DateTimeKind.Utc)));

        VerifyEarningsFor(Day(11, 27), Day(12, 2));
        _statistics.Verify(s => s.GetPeriodEarningsAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // ---- Thông báo khi chốt kỳ (spec 2026-12-11-creator-period-close-notification-design.md) ----

    private readonly Mock<INotificationRealtimePublisher> _realtime = new();
    private readonly Mock<IRealtimeActivityPublisher> _activity = new();
    private readonly List<(int Recipient, NotificationType Type, JsonElement Payload)> _stored = [];

    /// <summary>26/11/2026 23:00 giờ Việt Nam; tháng 10 đã chốt nên kỳ là 01/11–25/11.</summary>
    private static readonly DateTime CloseAt = new(2026, 11, 26, 16, 0, 0, DateTimeKind.Utc);

    private CreatorPayoutService WithPublishers(IAccessPolicy? accessPolicy = null)
    {
        var nextId = 0;
        _notifications.Setup(n => n.CreateStoredAsync(
                It.IsAny<int>(), It.IsAny<NotificationType>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback((int recipient, NotificationType type, string? payload, CancellationToken _) =>
                _stored.Add((recipient, type, JsonDocument.Parse(payload ?? "{}").RootElement.Clone())))
            .ReturnsAsync(() => new NotificationDto { Id = ++nextId });
        return new CreatorPayoutService(_store, _statistics.Object, _audit.Object, _notifications.Object,
            accessPolicy: accessPolicy, notificationPublisher: _realtime.Object, activityPublisher: _activity.Object);
    }

    private JsonElement StoredFor(int recipient, NotificationType type) =>
        Assert.Single(_stored, n => n.Recipient == recipient && n.Type == type).Payload;

    private void SeedAdmin(int id, string? fullName = null, AccountStatus status = AccountStatus.Active, DateTime? lockedUntil = null) =>
        _store.Seed(new UserAccount
        {
            Id = id, Username = $"admin_{id}", FullName = fullName ?? string.Empty, Role = UserRole.Administrator,
            Status = status, LockedUntil = lockedUntil
        });

    [Fact]
    public async Task CloseNow_NotifiesOnlyCreditedCreators_WithAmountAndBalance()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SetMinimumPayout(0);
        SeedCreator(CreatorA, 0);
        SeedCreator(CreatorB, 0);
        SetupEarnings((CreatorA, 28, 69_000), (CreatorB, 1, 0));

        await WithPublishers().CloseNowAsync(AdminId, CloseAt);

        var payload = StoredFor(CreatorA, NotificationType.CreatorPeriodEarningCredited);
        Assert.DoesNotContain(_stored, n => n.Recipient == CreatorB);
        Assert.Equal(69_000, payload.GetProperty("amountVnd").GetInt64());
        Assert.Equal(69_000, payload.GetProperty("balanceVnd").GetInt64());
        Assert.Equal("2026-11-01", payload.GetProperty("periodStart").GetString());
        Assert.Equal("2026-11-25", payload.GetProperty("periodEnd").GetString());
        Assert.True(payload.GetProperty("periodId").GetInt32() > 0);
    }

    [Fact]
    public async Task CloseNow_CreatorPayload_BalanceIncludesCarryOver()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SetMinimumPayout(0);
        SeedCreator(CreatorA, 5_000);
        SetupEarnings((CreatorA, 3, 10_000));

        await WithPublishers().CloseNowAsync(AdminId, CloseAt);

        var payload = StoredFor(CreatorA, NotificationType.CreatorPeriodEarningCredited);
        Assert.Equal(10_000, payload.GetProperty("amountVnd").GetInt64());
        Assert.Equal(15_000, payload.GetProperty("balanceVnd").GetInt64());
    }

    [Theory]
    [InlineData(false, 0, "MissingPayoutAccount")]
    [InlineData(true, 100_000, "BelowMinimum")]
    [InlineData(true, 0, "Due")]
    public async Task CloseNow_CreatorPayoutStatus(bool withAccount, long minimum, string expected)
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SetMinimumPayout(minimum);
        SeedCreator(CreatorA, 0, withAccount);
        SetupEarnings((CreatorA, 28, 69_000));

        await WithPublishers().CloseNowAsync(AdminId, CloseAt);

        var payload = StoredFor(CreatorA, NotificationType.CreatorPeriodEarningCredited);
        Assert.Equal(expected, payload.GetProperty("payoutStatus").GetString());
        Assert.Equal(minimum, payload.GetProperty("minimumPayoutVnd").GetInt64());
    }

    [Fact]
    public async Task CloseNow_NotifiesOtherActiveAdmins_NotTheActor()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SetMinimumPayout(0);
        SeedCreator(CreatorA, 0);
        SetupEarnings((CreatorA, 28, 69_000));
        SeedAdmin(6, "Admin Six");
        SeedAdmin(8, lockedUntil: DateTime.UtcNow.AddDays(1));
        SeedAdmin(9, status: AccountStatus.Suspended);

        await WithPublishers().CloseNowAsync(6, CloseAt);

        var payload = StoredFor(AdminId, NotificationType.CreatorEarningPeriodClosed);
        Assert.DoesNotContain(_stored, n => n.Type == NotificationType.CreatorEarningPeriodClosed && n.Recipient is 6 or 8 or 9);
        Assert.Equal("Admin", payload.GetProperty("closedBy").GetString());
        Assert.Equal(6, payload.GetProperty("closedByUserId").GetInt32());
        Assert.Equal("Admin Six", payload.GetProperty("closedByName").GetString());
        Assert.Equal(1, payload.GetProperty("creditedCreators").GetInt32());
        Assert.Equal(69_000, payload.GetProperty("distributedVnd").GetInt64());
        Assert.Equal("2026-11-01", payload.GetProperty("periodStart").GetString());
        Assert.Equal("2026-11-25", payload.GetProperty("periodEnd").GetString());
    }

    [Fact]
    public async Task CloseNow_ActorWithoutFullName_UsesUsername()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SetupEarnings();
        SeedAdmin(6);

        await WithPublishers().CloseNowAsync(6, CloseAt);

        Assert.Equal("admin_6", StoredFor(AdminId, NotificationType.CreatorEarningPeriodClosed)
            .GetProperty("closedByName").GetString());
    }

    [Fact]
    public async Task CloseDue_Worker_NotifiesAllActiveAdmins_ClosedByAuto()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        _store.Seed(new PlanSettings { Id = PlanSettings.SingletonId, CreatorPeriodCloseDay = 1, MinimumPayoutVnd = 0 });
        SeedCreator(CreatorA, 0);
        SetupEarnings((CreatorA, 28, 69_000));

        Assert.True(await WithPublishers().CloseDuePeriodAsync(new DateTime(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc)));

        var payload = StoredFor(AdminId, NotificationType.CreatorEarningPeriodClosed);
        Assert.Equal("Auto", payload.GetProperty("closedBy").GetString());
        Assert.Equal(JsonValueKind.Null, payload.GetProperty("closedByUserId").ValueKind);
        Assert.Equal(JsonValueKind.Null, payload.GetProperty("closedByName").ValueKind);
        StoredFor(CreatorA, NotificationType.CreatorPeriodEarningCredited);
    }

    [Fact]
    public async Task CloseNow_NoCreditedCreators_StillNotifiesAdmins()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SetupEarnings();
        SeedAdmin(7);

        await WithPublishers().CloseNowAsync(AdminId, CloseAt);

        var payload = StoredFor(7, NotificationType.CreatorEarningPeriodClosed);
        Assert.Equal(0, payload.GetProperty("creditedCreators").GetInt32());
        Assert.DoesNotContain(_stored, n => n.Type == NotificationType.CreatorPeriodEarningCredited);
    }

    [Fact]
    public async Task CloseNow_AdminDueCounts_MatchGetDue()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SetMinimumPayout(0);
        SeedCreator(CreatorA, 0);
        SeedCreator(CreatorC, 20_000, withAccount: false);
        SetupEarnings((CreatorA, 28, 69_000));
        SeedAdmin(7);
        var service = WithPublishers();

        await service.CloseNowAsync(AdminId, CloseAt);

        var payload = StoredFor(7, NotificationType.CreatorEarningPeriodClosed);
        var due = await service.GetDueAsync();
        Assert.Equal(due.Count(row => row.HasPayoutAccount), payload.GetProperty("dueCreators").GetInt32());
        Assert.Equal(1, payload.GetProperty("dueCreators").GetInt32());
        Assert.Equal(69_000, payload.GetProperty("dueTotalVnd").GetInt64());
        Assert.Equal(due.Count(row => !row.HasPayoutAccount), payload.GetProperty("missingAccountCreators").GetInt32());
        Assert.Equal(1, payload.GetProperty("missingAccountCreators").GetInt32());
        Assert.Equal(20_000, payload.GetProperty("missingAccountTotalVnd").GetInt64());
    }

    // ---- Nhắc bổ sung thông tin nhận tiền (spec 2026-12-17-creator-payout-missing-account-design.md) ----

    [Fact]
    public async Task CloseNow_CreatorWithoutAccount_GetsAccountRequiredNotice()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SetMinimumPayout(0);
        SeedCreator(CreatorA, 0, withAccount: false);
        SetupEarnings((CreatorA, 28, 69_000));

        await WithPublishers().CloseNowAsync(AdminId, CloseAt);

        var payload = StoredFor(CreatorA, NotificationType.CreatorPayoutAccountRequired);
        Assert.True(payload.GetProperty("periodId").GetInt32() > 0);
        Assert.Equal("2026-11-01", payload.GetProperty("periodStart").GetString());
        Assert.Equal("2026-11-25", payload.GetProperty("periodEnd").GetString());
        Assert.Equal(69_000, payload.GetProperty("balanceVnd").GetInt64());
        Assert.Equal(0, payload.GetProperty("minimumPayoutVnd").GetInt64());
        Assert.Equal("MissingPayoutAccount",
            StoredFor(CreatorA, NotificationType.CreatorPeriodEarningCredited).GetProperty("payoutStatus").GetString());
        _realtime.Verify(r => r.PublishAsync(CreatorA, It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task CloseNow_CarryOverBalanceWithoutAccount_GetsReminder_NotCredited()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SetMinimumPayout(0);
        SeedCreator(CreatorA, 0);
        SeedCreator(CreatorB, 7_169, withAccount: false);
        SetupEarnings((CreatorA, 28, 69_000), (CreatorB, 0, 0));

        await WithPublishers().CloseNowAsync(AdminId, CloseAt);

        Assert.Equal(7_169, StoredFor(CreatorB, NotificationType.CreatorPayoutAccountRequired).GetProperty("balanceVnd").GetInt64());
        Assert.DoesNotContain(_stored, n => n.Recipient == CreatorB && n.Type == NotificationType.CreatorPeriodEarningCredited);
        _activity.Verify(a => a.PublishToUserAsync(CreatorB,
            It.Is<RealtimeActivityEvent>(e => e.Topic == "creator_payouts" && e.Action == "period_closed"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CloseNow_BelowMinimumWithoutAccount_StillReminded()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SetMinimumPayout(200_000);
        SeedCreator(CreatorA, 0, withAccount: false);
        SetupEarnings((CreatorA, 3, 5_000));

        await WithPublishers().CloseNowAsync(AdminId, CloseAt);

        var payload = StoredFor(CreatorA, NotificationType.CreatorPayoutAccountRequired);
        Assert.Equal(5_000, payload.GetProperty("balanceVnd").GetInt64());
        Assert.Equal(200_000, payload.GetProperty("minimumPayoutVnd").GetInt64());
    }

    [Fact]
    public async Task CloseNow_NoReminder_ForCreatorWithAccount_ZeroBalance_Suspended_Deleted()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SetMinimumPayout(0);
        SeedCreator(CreatorA, 10_000);                                        // đã có tài khoản
        SeedCreator(CreatorB, 0, withAccount: false);                         // số dư 0
        SeedCreator(CreatorC, 10_000, withAccount: false, status: AccountStatus.Suspended);
        SeedCreator(5, 10_000, withAccount: false);
        _store.Items<UserAccount>().Single(user => user.Id == 5).IsDeleted = true;
        SetupEarnings();

        await WithPublishers().CloseNowAsync(AdminId, CloseAt);

        Assert.DoesNotContain(_stored, n => n.Type == NotificationType.CreatorPayoutAccountRequired);
    }

    [Fact]
    public async Task UpdatePayoutAccount_PublishesCreatorPayoutsAndAdminTodoToAdmins()
    {
        SeedCreator(CreatorA, 7_169, withAccount: false);
        var service = WithPublishers();

        await service.UpdatePayoutAccountAsync(CreatorA, AccountUpdate());

        _activity.Verify(a => a.PublishToRolesAsync(It.Is<IEnumerable<string>>(roles => roles.Contains("Administrator")),
            It.Is<RealtimeActivityEvent>(e => e.Topic == "creator_payouts" && e.Action == "payout_account_updated" && e.EntityId == CreatorA),
            It.IsAny<CancellationToken>()), Times.Once);
        _activity.Verify(a => a.PublishToRolesAsync(It.Is<IEnumerable<string>>(roles => roles.Contains("Administrator")),
            It.Is<RealtimeActivityEvent>(e => e.Topic == "admin_todo" && e.Action == "creator_payout_account_updated"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UpdatePayoutAccount_PublisherThrows_AccountStillSaved()
    {
        SeedCreator(CreatorA, 7_169, withAccount: false);
        _activity.Setup(a => a.PublishToRolesAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<RealtimeActivityEvent>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("hub down"));

        var result = await WithPublishers().UpdatePayoutAccountAsync(CreatorA, AccountUpdate());

        Assert.Equal("Vietcombank", result.BankName);
        Assert.Single(_store.Items<CreatorPayoutAccount>());
    }

    [Fact]
    public async Task CloseNow_PublishesOnlyAfterCommit()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SetMinimumPayout(0);
        SeedCreator(CreatorA, 0);
        SetupEarnings((CreatorA, 28, 69_000));
        var committedAtPublish = new List<bool>();
        _realtime.Setup(r => r.PublishAsync(It.IsAny<int>(), It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()))
            .Callback(() => committedAtPublish.Add(_store.Calls.Contains("commit")))
            .Returns(Task.CompletedTask);
        _activity.Setup(a => a.PublishToUserAsync(It.IsAny<int>(), It.IsAny<RealtimeActivityEvent>(), It.IsAny<CancellationToken>()))
            .Callback(() => committedAtPublish.Add(_store.Calls.Contains("commit")))
            .Returns(Task.CompletedTask);

        await WithPublishers().CloseNowAsync(AdminId, CloseAt);

        Assert.NotEmpty(committedAtPublish);
        Assert.All(committedAtPublish, Assert.True);
        _realtime.Verify(r => r.PublishAsync(CreatorA, It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()), Times.Once);
        _activity.Verify(a => a.PublishToUserAsync(CreatorA,
            It.Is<RealtimeActivityEvent>(e => e.Topic == "creator_payouts" && e.Action == "period_closed"),
            It.IsAny<CancellationToken>()), Times.Once);
        _activity.Verify(a => a.PublishToRolesAsync(It.Is<IEnumerable<string>>(roles => roles.Contains("Administrator")),
            It.Is<RealtimeActivityEvent>(e => e.Topic == "creator_payouts" && e.Action == "period_closed"),
            It.IsAny<CancellationToken>()), Times.Once);
        _activity.Verify(a => a.PublishToRolesAsync(It.Is<IEnumerable<string>>(roles => roles.Contains("Administrator")),
            It.Is<RealtimeActivityEvent>(e => e.Topic == "admin_todo" && e.Action == "creator_period_closed"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CloseNow_PublisherThrows_CloseStillSucceeds()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SetMinimumPayout(0);
        SeedCreator(CreatorA, 0);
        SeedAdmin(7);
        SetupEarnings((CreatorA, 28, 69_000));
        _realtime.Setup(r => r.PublishAsync(It.IsAny<int>(), It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("hub down"));
        _activity.Setup(a => a.PublishToUserAsync(It.IsAny<int>(), It.IsAny<RealtimeActivityEvent>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("hub down"));
        _activity.Setup(a => a.PublishToRolesAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<RealtimeActivityEvent>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("hub down"));

        var closed = await WithPublishers().CloseNowAsync(AdminId, CloseAt);

        Assert.Equal(1, closed.CreditedCreators);
        Assert.Equal(69_000, BalanceOf(CreatorA));
        Assert.Contains("commit", _store.Calls);
        Assert.DoesNotContain("rollback", _store.Calls);
        // Cả hai thông báo (Creator + Admin 7) đều được thử đẩy dù lần đầu lỗi.
        _realtime.Verify(r => r.PublishAsync(It.IsAny<int>(), It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task CloseNow_Conflict_SendsNothing()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SeedCreator(CreatorA, 0);
        SetupEarnings((CreatorA, 10, 50_000));
        var service = WithPublishers();
        await service.CloseNowAsync(AdminId, CloseAt);
        _stored.Clear();
        _realtime.Invocations.Clear();
        _activity.Invocations.Clear();

        SeedCreator(CreatorB, 7_169, withAccount: false);                     // có số dư, thiếu tài khoản: vẫn không được nhắc

        await Assert.ThrowsAsync<ConflictException>(() => service.CloseNowAsync(AdminId, CloseAt.AddMinutes(30)));

        Assert.Empty(_stored);
        _realtime.Verify(r => r.PublishAsync(It.IsAny<int>(), It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Empty(_activity.Invocations);
    }

    [Fact]
    public async Task CloseNow_AdminRoleLacksPayoutPermission_NoAdminNotice()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SeedCreator(CreatorA, 0);
        SeedAdmin(7);
        SetupEarnings((CreatorA, 28, 69_000));
        var policy = new Mock<IAccessPolicy>();
        policy.Setup(p => p.RoleHoldsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        policy.Setup(p => p.RoleHoldsAsync(RoleCodes.Administrator, Permissions.Admin.CreatorPayoutManage, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        await WithPublishers(policy.Object).CloseNowAsync(AdminId, CloseAt);

        Assert.DoesNotContain(_stored, n => n.Type == NotificationType.CreatorEarningPeriodClosed);
        StoredFor(CreatorA, NotificationType.CreatorPeriodEarningCredited);
    }

    [Fact]
    public async Task CloseNow_WithoutPublishers_StillStoresNotices()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SeedCreator(CreatorA, 0);
        SetupEarnings((CreatorA, 28, 69_000));

        await _sut.CloseNowAsync(AdminId, CloseAt);

        _notifications.Verify(n => n.CreateStoredAsync(CreatorA, NotificationType.CreatorPeriodEarningCredited,
            It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---- Đã chi / Huỷ chi: lưu trong transaction, đẩy sau commit (spec mục 9) ----

    private void TrackPublishOrder(List<bool> committedAtPublish)
    {
        _realtime.Setup(r => r.PublishAsync(It.IsAny<int>(), It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()))
            .Callback(() => committedAtPublish.Add(_store.Calls.Contains("commit")))
            .Returns(Task.CompletedTask);
        _activity.Setup(a => a.PublishToUserAsync(It.IsAny<int>(), It.IsAny<RealtimeActivityEvent>(), It.IsAny<CancellationToken>()))
            .Callback(() => committedAtPublish.Add(_store.Calls.Contains("commit")))
            .Returns(Task.CompletedTask);
    }

    private void VerifyPayoutSignals(string action, int payoutId)
    {
        _activity.Verify(a => a.PublishToUserAsync(CreatorA,
            It.Is<RealtimeActivityEvent>(e => e.Topic == "creator_payouts" && e.Action == action && e.EntityId == payoutId),
            It.IsAny<CancellationToken>()), Times.Once);
        _activity.Verify(a => a.PublishToRolesAsync(It.Is<IEnumerable<string>>(roles => roles.Contains("Administrator")),
            It.Is<RealtimeActivityEvent>(e => e.Topic == "creator_payouts" && e.Action == action),
            It.IsAny<CancellationToken>()), Times.Once);
        _activity.Verify(a => a.PublishToRolesAsync(It.Is<IEnumerable<string>>(roles => roles.Contains("Administrator")),
            It.Is<RealtimeActivityEvent>(e => e.Topic == "admin_todo" && e.Action == action),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task MarkPaid_PublishesNoticeAndSignalsOnlyAfterCommit()
    {
        SeedCreator(CreatorA, 655_000);
        var committedAtPublish = new List<bool>();
        TrackPublishOrder(committedAtPublish);

        var payout = await WithPublishers().MarkPaidAsync(AdminId, CreatorA, Paid(655_000));

        Assert.NotEmpty(committedAtPublish);
        Assert.All(committedAtPublish, Assert.True);
        Assert.Equal(655_000, StoredFor(CreatorA, NotificationType.CreatorPayoutPaid).GetProperty("amountVnd").GetInt64());
        _realtime.Verify(r => r.PublishAsync(CreatorA, It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()), Times.Once);
        VerifyPayoutSignals("payout_paid", payout.PayoutId);
    }

    [Fact]
    public async Task CancelPayout_PublishesNoticeAndSignalsOnlyAfterCommit()
    {
        SeedCreator(CreatorA, 655_000);
        var service = WithPublishers();
        var payout = await service.MarkPaidAsync(AdminId, CreatorA, Paid(655_000));
        _store.Calls.Clear();
        _realtime.Invocations.Clear();
        _activity.Invocations.Clear();
        var committedAtPublish = new List<bool>();
        TrackPublishOrder(committedAtPublish);

        await service.CancelPayoutAsync(AdminId, payout.PayoutId, new CancelCreatorPayoutRequestDto { Reason = "Sai tên" });

        Assert.NotEmpty(committedAtPublish);
        Assert.All(committedAtPublish, Assert.True);
        StoredFor(CreatorA, NotificationType.CreatorPayoutCancelled);
        _realtime.Verify(r => r.PublishAsync(CreatorA, It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()), Times.Once);
        VerifyPayoutSignals("payout_cancelled", payout.PayoutId);
    }

    [Fact]
    public async Task MarkPaid_PublisherThrows_PayoutStillRecorded()
    {
        SeedCreator(CreatorA, 655_000);
        _realtime.Setup(r => r.PublishAsync(It.IsAny<int>(), It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("hub down"));
        _activity.Setup(a => a.PublishToRolesAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<RealtimeActivityEvent>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("hub down"));

        var payout = await WithPublishers().MarkPaidAsync(AdminId, CreatorA, Paid(655_000));

        Assert.Equal("Paid", payout.Status);
        Assert.Equal(0, BalanceOf(CreatorA));
        Assert.DoesNotContain("rollback", _store.Calls);
    }

    [Fact]
    public async Task MarkPaid_WrongAmount_StoresAndPublishesNothing()
    {
        SeedCreator(CreatorA, 655_000);

        await Assert.ThrowsAsync<ConflictException>(() => WithPublishers().MarkPaidAsync(AdminId, CreatorA, Paid(600_000)));

        Assert.Empty(_stored);
        _realtime.Verify(r => r.PublishAsync(It.IsAny<int>(), It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Empty(_activity.Invocations);
    }

    // ---------- Nhánh biên / lỗi ----------

    [Fact]
    public async Task MarkPaid_TransactionCodeLongerThan100_IsBadRequest()
    {
        SeedCreator(CreatorA, 655_000);

        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.MarkPaidAsync(AdminId, CreatorA, Paid(655_000, new string('F', 101))));

        Assert.Equal("Mã giao dịch tối đa 100 ký tự.", error.Message);
        Assert.Equal(655_000, BalanceOf(CreatorA));
    }

    [Fact]
    public async Task MarkPaid_TransactionCodeOfExactly100_Records()
    {
        SeedCreator(CreatorA, 655_000);

        await _sut.MarkPaidAsync(AdminId, CreatorA, Paid(655_000, new string('F', 100)));

        Assert.Equal(0, BalanceOf(CreatorA));
    }

    [Fact]
    public async Task CancelPayout_ReasonLongerThan500_IsBadRequest()
    {
        SeedCreator(CreatorA, 655_000);
        var payout = await _sut.MarkPaidAsync(AdminId, CreatorA, Paid(655_000));

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.CancelPayoutAsync(AdminId, payout.PayoutId,
            new CancelCreatorPayoutRequestDto { Reason = new string('x', 501) }));

        Assert.Equal("Lý do huỷ tối đa 500 ký tự.", error.Message);
        Assert.Equal(0, BalanceOf(CreatorA));
    }

    [Fact]
    public async Task CloseNow_EarningsCalculationFails_RollsBackAndCreditsNothing()
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SeedCreator(CreatorA, 0);
        _statistics.Setup(s => s.GetPeriodEarningsAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("statistics down"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _sut.CloseNowAsync(AdminId, new DateTime(2026, 11, 26, 3, 0, 0, DateTimeKind.Utc)));

        Assert.Equal("rollback", _store.Calls[^1]);
        Assert.DoesNotContain("commit", _store.Calls);
        Assert.Single(_store.Items<CreatorEarningPeriod>());
        Assert.Equal(0, BalanceOf(CreatorA));
        _notifications.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetOverview_SeveralClosedPeriods_ListsEarningsNewestPeriodFirst()
    {
        SeedCreator(CreatorA, 0);
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SeedPeriod(2, Day(11, 1), Day(11, 26));
        _store.Seed(new CreatorBalanceEntry
        {
            Id = 501, CreatorUserId = CreatorA, Type = CreatorBalanceEntryType.PeriodEarning, AmountVnd = 40_000,
            ValidReads = 8, EarningPeriodId = 1
        });
        _store.Seed(new CreatorBalanceEntry
        {
            Id = 502, CreatorUserId = CreatorA, Type = CreatorBalanceEntryType.PeriodEarning, AmountVnd = 70_000,
            ValidReads = 14, EarningPeriodId = 2
        });

        var overview = await _sut.GetOverviewAsync(CreatorA);

        Assert.Equal(110_000, overview.BalanceVnd);
        Assert.Equal([Day(11, 1), Day(10, 1)], overview.Earnings.Select(entry => entry.PeriodStart));
        Assert.Equal([70_000L, 40_000L], overview.Earnings.Select(entry => entry.AmountVnd));
    }

    [Fact]
    public void Mask_KeepsLastFourDigits()
    {
        Assert.Equal("*****4321", CreatorPayoutService.Mask("987654321"));
        Assert.Equal("1234", CreatorPayoutService.Mask("1234"));
    }

    // ---- Số dư còn lại của phụ huynh sau khi bỏ chia sẻ truyện (spec 2026-12-26-remove-parent-community-sharing) ----

    private void SeedParent(int id, long balance, bool withAccount = true)
    {
        SeedCreator(id, balance, withAccount);
        _store.Items<UserAccount>().Single(user => user.Id == id).Role = UserRole.User;
    }

    [Fact]
    public async Task Parent_below_minimum_is_due_and_can_be_paid()
    {
        SetMinimumPayout(200_000);
        SeedParent(CreatorA, 35_000);

        Assert.Equal("User", Assert.Single(await _sut.GetDueAsync()).AccountRole);
        await _sut.MarkPaidAsync(AdminId, CreatorA, Paid(35_000));

        Assert.Equal(0, BalanceOf(CreatorA));
    }

    [Fact]
    public async Task Creator_below_minimum_is_not_due_and_cannot_be_paid()
    {
        SetMinimumPayout(200_000);
        SeedCreator(CreatorA, 35_000);

        Assert.Empty(await _sut.GetDueAsync());
        await Assert.ThrowsAsync<ConflictException>(() => _sut.MarkPaidAsync(AdminId, CreatorA, Paid(35_000)));
        Assert.Equal(35_000, BalanceOf(CreatorA));
    }

    [Fact]
    public async Task Parent_with_zero_balance_is_not_due()
    {
        SetMinimumPayout(0);
        SeedParent(CreatorA, 0);

        Assert.Empty(await _sut.GetDueAsync());
    }

    [Fact]
    public async Task Parent_overview_has_no_minimum()
    {
        SetMinimumPayout(200_000);
        SeedParent(CreatorA, 35_000);
        SeedCreator(CreatorB, 35_000);

        Assert.Equal(0, (await _sut.GetOverviewAsync(CreatorA)).MinimumPayoutVnd);
        Assert.Equal(200_000, (await _sut.GetOverviewAsync(CreatorB)).MinimumPayoutVnd);
    }

    [Theory]
    [InlineData(true, "Due")]
    [InlineData(false, "MissingPayoutAccount")]
    public async Task Period_close_has_no_minimum_for_parents(bool withAccount, string expected)
    {
        SeedPeriod(1, Day(10, 1), Day(10, 31));
        SetMinimumPayout(200_000);
        SeedParent(CreatorA, 0, withAccount);
        SetupEarnings((CreatorA, 28, 35_000));

        await WithPublishers().CloseNowAsync(AdminId, CloseAt);

        var credited = StoredFor(CreatorA, NotificationType.CreatorPeriodEarningCredited);
        Assert.Equal(expected, credited.GetProperty("payoutStatus").GetString());
        Assert.Equal(0, credited.GetProperty("minimumPayoutVnd").GetInt64());
        if (!withAccount)
            Assert.Equal(0, StoredFor(CreatorA, NotificationType.CreatorPayoutAccountRequired).GetProperty("minimumPayoutVnd").GetInt64());
    }
}
