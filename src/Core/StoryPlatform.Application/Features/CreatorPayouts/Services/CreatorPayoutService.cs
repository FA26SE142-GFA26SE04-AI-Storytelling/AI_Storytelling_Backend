using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.Communication;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Features.Notifications.DTOs;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Time;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.CreatorPayouts.DTOs;
using StoryPlatform.Application.Features.CreatorPayouts.Interfaces;
using StoryPlatform.Application.Features.CreatorStatistics.DTOs;
using StoryPlatform.Application.Features.CreatorStatistics.Interfaces;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.PlanBenefits.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AccessControl.Services;

namespace StoryPlatform.Application.Features.CreatorPayouts.Services;

/// <summary>
/// Chi trả cho Creator (Luồng 5, 5h). Số dư không lưu thành cột mà là tổng các bút toán trong creator_balance_entries,
/// nên mọi thay đổi số dư đều truy được về kỳ đã chốt hoặc lần chi. Ghi lần chi và huỷ lần chi giữ khoá theo Creator để
/// hai lần bấm Đã chi cùng lúc không chi trùng.
/// </summary>
public class CreatorPayoutService : ICreatorPayoutService
{
    /// <summary>Khoá chốt kỳ: số âm nhỏ nhất, không trùng khoá theo tài khoản (dương) hay theo hồ sơ trẻ (âm, gần 0).</summary>
    internal const int PeriodCloseLockId = int.MinValue;

    /// <summary>Khoá kiểm tra mã giao dịch: hai lần chi cho hai tác giả cùng lúc không dùng chung một mã.</summary>
    internal const int TransactionCodeLockId = int.MinValue + 1;

    private const string MissingAccountReminder =
        "Bạn chưa nhập thông tin nhận tiền. Hãy nhập ngân hàng, số tài khoản và tên chủ tài khoản để được chi trả.";

    private readonly IUnitOfWork _unitOfWork;
    private readonly ICreatorStatisticsService _statistics;
    private readonly IAuditLogWriter _auditLogWriter;
    private readonly INotificationService _notificationService;

    private readonly IAccessPolicy _accessPolicy;
    private readonly ILogger<CreatorPayoutService>? _logger;
    private readonly IEmailSender? _emailSender;
    private readonly INotificationRealtimePublisher? _notificationPublisher;
    private readonly IRealtimeActivityPublisher? _activityPublisher;

    public CreatorPayoutService(
        IUnitOfWork unitOfWork, ICreatorStatisticsService statistics, IAuditLogWriter auditLogWriter,
        INotificationService notificationService,
        IAccessPolicy? accessPolicy = null,
        ILogger<CreatorPayoutService>? logger = null,
        IEmailSender? emailSender = null,
        INotificationRealtimePublisher? notificationPublisher = null,
        IRealtimeActivityPublisher? activityPublisher = null)
    {
        _accessPolicy = accessPolicy ?? AccessPolicy.Default(unitOfWork);
        _unitOfWork = unitOfWork;
        _statistics = statistics;
        _auditLogWriter = auditLogWriter;
        _notificationService = notificationService;
        _logger = logger;
        _emailSender = emailSender;
        _notificationPublisher = notificationPublisher;
        _activityPublisher = activityPublisher;
    }

    private Task<PlanSettings> GetSettingsAsync(CancellationToken cancellationToken) =>
        new PlanSettingsProvider(_unitOfWork).GetAsync(cancellationToken);

    public async Task<CreatorPayoutOverviewDto> GetOverviewAsync(int creatorUserId, CancellationToken cancellationToken = default)
    {
        var creator = await RequireCreatorAsync(creatorUserId, cancellationToken);
        var account = await FindAccountAsync(creator.Id, cancellationToken);
        var settings = await GetSettingsAsync(cancellationToken);
        var entries = await _unitOfWork.Repository<CreatorBalanceEntry>().FindAsync(
            entry => entry.CreatorUserId == creator.Id, cancellationToken: cancellationToken);
        var periodIds = entries.Where(entry => entry.EarningPeriodId != null)
            .Select(entry => entry.EarningPeriodId!.Value)
            .Distinct()
            .ToList();
        var periods = (await _unitOfWork.Repository<CreatorEarningPeriod>().FindAsync(
                period => periodIds.Contains(period.Id), cancellationToken: cancellationToken))
            .ToDictionary(period => period.Id);
        var reversals = entries
            .Where(entry => entry.Type == CreatorBalanceEntryType.PayoutReversal && entry.ReversedEntryId != null)
            .ToDictionary(entry => entry.ReversedEntryId!.Value);

        return new CreatorPayoutOverviewDto
        {
            CreatorUserId = creator.Id,
            Username = creator.Username,
            FullName = creator.FullName,
            BalanceVnd = entries.Sum(entry => entry.AmountVnd),
            MinimumPayoutVnd = MinimumFor(creator.Role, settings),
            PeriodCloseDay = settings.CreatorPeriodCloseDay,
            AccountChangeHoldDays = settings.PayoutAccountChangeHoldDays,
            HasPayoutAccount = account != null,
            Reminder = account == null ? MissingAccountReminder : null,
            PayoutAccount = account == null ? null : ToDto(account, GetHoldUntil(account, settings, DateTime.UtcNow)),
            Payouts = entries
                .Where(entry => entry.Type == CreatorBalanceEntryType.Payout)
                .OrderByDescending(entry => entry.CreatedAt).ThenByDescending(entry => entry.Id)
                .Select(entry => ToDto(entry, reversals.GetValueOrDefault(entry.Id)))
                .ToList(),
            Earnings = entries
                .Where(entry => entry.Type == CreatorBalanceEntryType.PeriodEarning && entry.EarningPeriodId != null)
                .Select(entry =>
                {
                    var period = periods.GetValueOrDefault(entry.EarningPeriodId!.Value);
                    return new CreatorPeriodEarningEntryDto
                    {
                        PeriodMonth = period?.PeriodMonth ?? default,
                        PeriodStart = period?.PeriodStart ?? default,
                        PeriodEnd = period?.PeriodEnd ?? default,
                        ValidReads = entry.ValidReads ?? 0,
                        AmountVnd = entry.AmountVnd,
                        CreditedAt = entry.CreatedAt
                    };
                })
                .OrderByDescending(entry => entry.PeriodStart).ThenByDescending(entry => entry.CreditedAt)
                .ToList()
        };
    }

    public async Task<CreatorPayoutAccountDto> UpdatePayoutAccountAsync(
        int creatorUserId, UpdateCreatorPayoutAccountRequestDto request, CancellationToken cancellationToken = default)
    {
        var bankName = request.BankName?.Trim() ?? string.Empty;
        var accountNumber = new string((request.AccountNumber ?? string.Empty).Where(c => !char.IsWhiteSpace(c)).ToArray());
        var holder = request.AccountHolderName?.Trim() ?? string.Empty;
        if (bankName.Length is < 2 or > 100)
        {
            throw new BadRequestException("Tên ngân hàng từ 2 đến 100 ký tự.");
        }

        if (accountNumber.Length is < 6 or > 20 || !accountNumber.All(char.IsAsciiDigit))
        {
            throw new BadRequestException("Số tài khoản chỉ gồm chữ số (6 đến 20 số).");
        }

        if (holder.Length is < 2 or > 100)
        {
            throw new BadRequestException("Tên chủ tài khoản từ 2 đến 100 ký tự.");
        }

        await RequireCreatorAsync(creatorUserId, cancellationToken);
        UserAccount creator;
        CreatorPayoutAccount? account;
        object? before;
        bool changed;
        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync(creatorUserId, cancellationToken);
            // Đọc lại sau khi có khoá: tài khoản có thể vừa bị xoá cùng thông tin ngân hàng.
            _unitOfWork.DiscardTrackedChanges();
            creator = await RequireCreatorAsync(creatorUserId, cancellationToken);
            var accounts = _unitOfWork.Repository<CreatorPayoutAccount>();
            account = await FindAccountAsync(creator.Id, cancellationToken);
            before = account == null ? null : AuditState(account);
            var now = DateTime.UtcNow;
            changed = account != null
                && (!string.Equals(account.BankName, bankName, StringComparison.Ordinal)
                    || !string.Equals(account.AccountNumber, accountNumber, StringComparison.Ordinal)
                    || !string.Equals(account.AccountHolderName, holder, StringComparison.Ordinal));
            if (account == null)
            {
                account = new CreatorPayoutAccount { CreatorUserId = creator.Id, CreatedAt = now };
                await accounts.AddAsync(account, cancellationToken);
            }
            else
            {
                accounts.Update(account);
            }

            account.BankName = bankName;
            account.AccountNumber = accountNumber;
            account.AccountHolderName = holder;
            account.UpdatedAt = now;
            if (changed)
            {
                account.LastChangedAt = now;
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }

        // Audit log ghi số tài khoản đã che, không ghi đủ số.
        await _auditLogWriter.LogAsync(
            creator.Id, "CreatorPayoutAccountUpdated", nameof(CreatorPayoutAccount), account.Id,
            before, AuditState(account), cancellationToken);

        var holdUntil = account.LastChangedAt == null
            ? null
            : GetHoldUntil(account, await GetSettingsAsync(cancellationToken), DateTime.UtcNow);
        if (changed)
        {
            const AccountSecurityChange change = AccountSecurityChange.PayoutAccountChanged;
            await _notificationService.CreateAsync(creator.Id, NotificationType.AccountSecurityChanged,
                JsonSerializer.Serialize(new { change = change.ToString(), bankName, accountNumber = Mask(accountNumber), holdUntil }),
                cancellationToken);

            if (_emailSender != null)
            {
                try
                {
                    await _emailSender.SendAccountSecurityChangedEmailAsync(creator.Email, creator.FullName, change, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    _logger?.LogWarning(ex, "Could not send payout account change email for creator {CreatorId}.", creator.Id);
                }
            }
        }

        await PublishPayoutAccountUpdatedAsync(creator.Id, cancellationToken);
        return ToDto(account, holdUntil);
    }

    /// <summary>Creator vừa lưu thông tin nhận tiền: báo vai trò Administrator tải lại Danh sách chi và số đếm "chờ chi".</summary>
    private async Task PublishPayoutAccountUpdatedAsync(int creatorUserId, CancellationToken cancellationToken)
    {
        if (_activityPublisher == null)
        {
            return;
        }

        string[] adminRoles = [RoleCodes.Administrator];
        await TryPublishAsync(() => _activityPublisher.PublishToRolesAsync(adminRoles,
            new RealtimeActivityEvent(RealtimeTopics.CreatorPayouts, "payout_account_updated", creatorUserId, null, null, creatorUserId),
            cancellationToken), "creator_payouts");
        await TryPublishAsync(() => _activityPublisher.PublishToRolesAsync(adminRoles,
            new RealtimeActivityEvent(RealtimeTopics.AdminTodo, "creator_payout_account_updated", creatorUserId, null, null, creatorUserId),
            cancellationToken), "admin_todo");
    }

    public Task<IReadOnlyList<CreatorPayoutDueDto>> GetDueAsync(CancellationToken cancellationToken = default) =>
        ListDueAsync(cancellationToken);

    /// <summary>
    /// Quy tắc "chờ chi" dùng chung cho Danh sách chi và thông báo chốt kỳ, để hai con số luôn khớp. Creator chưa nhập
    /// thông tin nhận tiền vẫn được liệt kê (HasPayoutAccount = false, xếp sau) để Admin theo dõi; chỉ dòng có tài khoản chi được.
    /// </summary>
    private async Task<IReadOnlyList<CreatorPayoutDueDto>> ListDueAsync(CancellationToken cancellationToken)
    {
        var balances = (await _unitOfWork.Repository<CreatorBalanceEntry>().GetAllAsync(cancellationToken))
            .GroupBy(entry => entry.CreatorUserId)
            .ToDictionary(group => group.Key, group => group.Sum(entry => entry.AmountVnd));
        var settings = await GetSettingsAsync(cancellationToken);
        var now = DateTime.UtcNow;
        var dueIds = balances.Where(pair => pair.Value > 0)
            .Select(pair => pair.Key)
            .ToList();
        if (dueIds.Count == 0)
        {
            return [];
        }

        var creators = (await _unitOfWork.Repository<UserAccount>().FindAsync(
                user => dueIds.Contains(user.Id) && (user.Role == UserRole.ContentCreator || user.Role == UserRole.User)
                        && user.Status == AccountStatus.Active && !user.IsDeleted,
                cancellationToken: cancellationToken))
            .ToDictionary(user => user.Id);
        var accounts = (await _unitOfWork.Repository<CreatorPayoutAccount>().FindAsync(
                account => dueIds.Contains(account.CreatorUserId), cancellationToken: cancellationToken))
            .ToDictionary(account => account.CreatorUserId);

        return creators.Values
            .Where(creator => balances[creator.Id] >= MinimumFor(creator.Role, settings))
            .Select(creator =>
            {
                var account = accounts.GetValueOrDefault(creator.Id);
                return new CreatorPayoutDueDto
                {
                    CreatorUserId = creator.Id,
                    Username = creator.Username,
                    FullName = creator.FullName,
                    AccountRole = creator.Role.ToString(),
                    BalanceVnd = balances[creator.Id],
                    HasPayoutAccount = account != null,
                    BankName = account?.BankName,
                    AccountNumber = account?.AccountNumber,
                    AccountHolderName = account?.AccountHolderName,
                    HoldUntil = account == null ? null : GetHoldUntil(account, settings, now)
                };
            })
            .OrderByDescending(row => row.HasPayoutAccount)
            .ThenByDescending(row => row.BalanceVnd)
            .ThenBy(row => row.CreatorUserId)
            .ToList();
    }

    public async Task<CreatorPayoutDto> MarkPaidAsync(
        int adminUserId, int creatorUserId, MarkCreatorPayoutPaidRequestDto request, CancellationToken cancellationToken = default)
    {
        var code = request.BankTransactionCode?.Trim() ?? string.Empty;
        if (code.Length == 0)
        {
            throw new BadRequestException("Cần nhập mã giao dịch ngân hàng.");
        }

        if (code.Length > 100)
        {
            throw new BadRequestException("Mã giao dịch tối đa 100 ký tự.");
        }

        if (request.TransferredOn is not { } transferredOn)
        {
            throw new BadRequestException("Cần nhập ngày chuyển khoản.");
        }

        var transferDate = DateTime.SpecifyKind(transferredOn.Date, DateTimeKind.Utc);
        if (transferDate > VietnamTime.LocalDate(DateTime.UtcNow))
        {
            throw new BadRequestException("Ngày chuyển khoản không được sau hôm nay.");
        }

        var expectedBankName = request.ExpectedBankName?.Trim() ?? string.Empty;
        var expectedAccountNumber = new string((request.ExpectedAccountNumber ?? string.Empty)
            .Where(c => !char.IsWhiteSpace(c)).ToArray());
        var expectedAccountHolderName = request.ExpectedAccountHolderName?.Trim() ?? string.Empty;
        if (expectedBankName.Length == 0 || expectedAccountNumber.Length == 0 || expectedAccountHolderName.Length == 0)
        {
            throw new BadRequestException("Cần gửi thông tin nhận tiền đã dùng để chuyển khoản.");
        }

        await RequireActiveAdminAsync(adminUserId, cancellationToken);
        await RequireCreatorAsync(creatorUserId, cancellationToken);

        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync(creatorUserId, cancellationToken);
            // Đọc lại sau khi có khoá: lần bấm trước có thể vừa ghi lần chi.
            _unitOfWork.DiscardTrackedChanges();
            var creator = await RequireCreatorAsync(creatorUserId, cancellationToken);
            if (creator.Status != AccountStatus.Active)
            {
                throw new ConflictException($"{AuthorLabel(creator)} đang bị vô hiệu hoá; số dư được giữ đến khi tài khoản được kích hoạt lại.");
            }

            var account = await FindAccountAsync(creator.Id, cancellationToken)
                          ?? throw new ConflictException($"{AuthorLabel(creator)} chưa nhập thông tin nhận tiền.");
            if (!string.Equals(account.BankName, expectedBankName, StringComparison.Ordinal)
                || !string.Equals(account.AccountNumber, expectedAccountNumber, StringComparison.Ordinal)
                || !string.Equals(account.AccountHolderName, expectedAccountHolderName, StringComparison.Ordinal))
            {
                throw new ConflictException($"Thông tin nhận tiền của {AuthorLabel(creator).ToLowerInvariant()} vừa thay đổi. Tải lại danh sách chi và kiểm tra tài khoản trước khi ghi nhận.");
            }

            var settings = await GetSettingsAsync(cancellationToken);
            if (GetHoldUntil(account, settings, DateTime.UtcNow) is { } holdUntil)
            {
                throw new ConflictException($"Thông tin nhận tiền vừa được đổi; tạm giữ chi trả đến {holdUntil + VietnamTime.Offset:HH:mm dd/MM/yyyy}.");
            }

            var balance = await GetBalanceAsync(creator.Id, cancellationToken);
            if (balance <= 0)
            {
                throw new ConflictException("Số dư đã về 0; không ghi thêm lần chi.");
            }

            var minimum = MinimumFor(creator.Role, settings);
            if (balance < minimum)
            {
                throw new ConflictException($"Số dư {balance:N0} đ chưa đạt mức chi tối thiểu {minimum:N0} đ.");
            }

            if (request.AmountVnd != balance)
            {
                throw new ConflictException($"Số tiền chi phải bằng đúng số dư hiện tại ({balance:N0} đ).");
            }

            await EnsureTransactionCodeUnusedAsync(code, cancellationToken);

            var payout = new CreatorBalanceEntry
            {
                CreatorUserId = creator.Id,
                Type = CreatorBalanceEntryType.Payout,
                AmountVnd = -balance,
                BankTransactionCode = code,
                TransferredOn = transferDate,
                BankName = account.BankName,
                AccountNumber = account.AccountNumber,
                AccountHolderName = account.AccountHolderName,
                RecordedByUserId = adminUserId
            };
            await _unitOfWork.Repository<CreatorBalanceEntry>().AddAsync(payout, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            await _auditLogWriter.LogAsync(
                adminUserId, "CreatorPayoutMarkedPaid", nameof(CreatorBalanceEntry), payout.Id,
                new { creatorUserId = creator.Id, balanceVnd = balance },
                new
                {
                    creatorUserId = creator.Id, balanceVnd = 0L, amountVnd = balance, bankTransactionCode = code,
                    transferredOn = transferDate, bankName = account.BankName,
                    accountNumber = Mask(account.AccountNumber)
                },
                cancellationToken);
            var notice = await _notificationService.CreateStoredAsync(
                creator.Id, NotificationType.CreatorPayoutPaid,
                JsonSerializer.Serialize(new
                {
                    payoutId = payout.Id, amountVnd = balance, bankTransactionCode = code, transferredOn = transferDate
                }),
                cancellationToken);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
            await PublishPayoutsChangedAsync(
                [(creator.Id, notice)], [creator.Id], "payout_paid", "payout_paid", payout.Id, adminUserId, cancellationToken);
            return ToDto(payout, null);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            _unitOfWork.DiscardTrackedChanges();
            throw;
        }
    }

    public async Task<CreatorPayoutDto> CancelPayoutAsync(
        int adminUserId, int payoutId, CancelCreatorPayoutRequestDto request, CancellationToken cancellationToken = default)
    {
        var reason = request.Reason?.Trim() ?? string.Empty;
        if (reason.Length == 0)
        {
            throw new BadRequestException("Cần ghi lý do huỷ lần chi.");
        }

        if (reason.Length > 500)
        {
            throw new BadRequestException("Lý do huỷ tối đa 500 ký tự.");
        }

        await RequireActiveAdminAsync(adminUserId, cancellationToken);
        var creatorUserId = (await FindPayoutAsync(payoutId, cancellationToken)).CreatorUserId;
        var entries = _unitOfWork.Repository<CreatorBalanceEntry>();

        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync(creatorUserId, cancellationToken);
            _unitOfWork.DiscardTrackedChanges();
            var payout = await FindPayoutAsync(payoutId, cancellationToken);
            if (payout.CancelledAt != null)
            {
                throw new ConflictException("Lần chi này đã được huỷ.");
            }

            var now = DateTime.UtcNow;
            var balanceBefore = await GetBalanceAsync(payout.CreatorUserId, cancellationToken);
            var reversal = new CreatorBalanceEntry
            {
                CreatorUserId = payout.CreatorUserId,
                Type = CreatorBalanceEntryType.PayoutReversal,
                AmountVnd = -payout.AmountVnd,
                ReversedEntryId = payout.Id,
                RecordedByUserId = adminUserId,
                Reason = reason,
                CreatedAt = now
            };
            payout.CancelledAt = now;
            payout.UpdatedAt = now;
            entries.Update(payout);
            await entries.AddAsync(reversal, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            await _auditLogWriter.LogAsync(
                adminUserId, "CreatorPayoutCancelled", nameof(CreatorBalanceEntry), payout.Id,
                new { creatorUserId = payout.CreatorUserId, status = "Paid", balanceVnd = balanceBefore },
                new
                {
                    creatorUserId = payout.CreatorUserId, status = "Cancelled", reason,
                    balanceVnd = balanceBefore + reversal.AmountVnd, reversalEntryId = reversal.Id
                },
                cancellationToken);
            var notice = await _notificationService.CreateStoredAsync(
                payout.CreatorUserId, NotificationType.CreatorPayoutCancelled,
                JsonSerializer.Serialize(new { payoutId = payout.Id, amountVnd = reversal.AmountVnd, reason }),
                cancellationToken);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
            await PublishPayoutsChangedAsync(
                [(payout.CreatorUserId, notice)], [payout.CreatorUserId], "payout_cancelled", "payout_cancelled", payout.Id,
                adminUserId, cancellationToken);
            return ToDto(payout, reversal);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            _unitOfWork.DiscardTrackedChanges();
            throw;
        }
    }

    public async Task<bool> CloseDuePeriodAsync(DateTime now, CancellationToken cancellationToken = default)
    {
        var today = VietnamTime.LocalDate(now);
        var closeDay = (await new PlanSettingsProvider(_unitOfWork).GetAsync(cancellationToken)).CreatorPeriodCloseDay;
        if (today.Day < closeDay)
        {
            return false;
        }

        // Kỳ là tháng dương lịch trước đó, cùng cách tính kỳ (theo ngày) của thống kê thu nhập dự kiến (5f).
        var monthStart = DateTime.SpecifyKind(new DateTime(today.Year, today.Month, 1).AddMonths(-1), DateTimeKind.Utc);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);
        return await ClosePeriodAsync(monthStart, monthEnd, now, null, cancellationToken) != null;
    }

    public async Task<CreatorEarningPeriodDto> CloseNowAsync(
        int adminUserId, DateTime now, CancellationToken cancellationToken = default)
    {
        var today = DateTime.SpecifyKind(VietnamTime.LocalDate(now), DateTimeKind.Utc);
        var previousMonthStart = DateTime.SpecifyKind(new DateTime(today.Year, today.Month, 1).AddMonths(-1), DateTimeKind.Utc);
        // Hôm nay chưa kết thúc nên để sang kỳ sau; chốt cả hôm nay thì lượt đọc sau lúc bấm sẽ không vào kỳ nào.
        var closed = await ClosePeriodAsync(previousMonthStart, today.AddDays(-1), now, adminUserId, cancellationToken)
            ?? throw new ConflictException("Thu nhập đã được chốt đến hết hôm qua. Lượt đọc của hôm nay chốt được từ ngày mai.");
        var (period, creditedCreators) = closed;
        return new CreatorEarningPeriodDto
        {
            Id = period.Id,
            PeriodStart = period.PeriodStart,
            PeriodEnd = period.PeriodEnd,
            CreatorFundVnd = period.CreatorFundVnd,
            TotalValidReads = period.TotalValidReads,
            DistributedVnd = period.DistributedVnd,
            CreditedCreators = creditedCreators,
            ClosedAt = period.ClosedAt
        };
    }

    /// <summary>Ngày đầu của kỳ kế tiếp: ngày sau kỳ đã chốt gần nhất, nhưng không trước <paramref name="earliestStart"/>.</summary>
    private async Task<DateTime> NextPeriodStartAsync(DateTime earliestStart, CancellationToken cancellationToken)
    {
        var closed = await _unitOfWork.Repository<CreatorEarningPeriod>().FindAsync(
            period => period.PeriodEnd >= earliestStart, cancellationToken: cancellationToken);
        return closed.Count == 0 ? earliestStart : closed.Max(period => period.PeriodEnd).AddDays(1);
    }

    /// <summary>
    /// Chốt các ngày chưa chốt trong [earliestStart, periodEnd] thành một kỳ và cộng thu nhập vào số dư từng Creator.
    /// Trả null khi các ngày này đã chốt hết. Giữ khoá chốt kỳ nên worker và Admin bấm cùng lúc không cộng trùng.
    /// </summary>
    private async Task<(CreatorEarningPeriod Period, int CreditedCreators)?> ClosePeriodAsync(
        DateTime earliestStart, DateTime periodEnd, DateTime now, int? adminUserId, CancellationToken cancellationToken)
    {
        if (await NextPeriodStartAsync(earliestStart, cancellationToken) > periodEnd)
        {
            return null;
        }

        var periods = _unitOfWork.Repository<CreatorEarningPeriod>();
        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync(PeriodCloseLockId, cancellationToken);
            var periodStart = await NextPeriodStartAsync(earliestStart, cancellationToken);
            if (periodStart > periodEnd)
            {
                await _unitOfWork.RollbackTransactionAsync(cancellationToken);
                return null;
            }

            var earnings = await _statistics.GetPeriodEarningsAsync(periodStart, periodEnd, cancellationToken);
            var credited = earnings.Creators.Where(row => row.EarningsVnd > 0).ToList();
            // Tài khoản đã xoá không còn ai nhận: phần này ở lại quỹ, không chia lại cho người khác.
            var creditedIds = credited.Select(row => row.CreatorUserId).ToList();
            var existingIds = (await _unitOfWork.Repository<UserAccount>().FindAsync(
                    user => creditedIds.Contains(user.Id) && !user.IsDeleted, cancellationToken: cancellationToken))
                .Select(user => user.Id).ToHashSet();
            credited.RemoveAll(row => !existingIds.Contains(row.CreatorUserId));
            var period = new CreatorEarningPeriod
            {
                PeriodMonth = new DateTime(periodStart.Year, periodStart.Month, 1, 0, 0, 0, DateTimeKind.Utc),
                PeriodStart = periodStart,
                PeriodEnd = periodEnd,
                FundBasis = CreatorFundBasis.CycleDays,
                CreatorFundVnd = earnings.CreatorFundVnd,
                TotalValidReads = earnings.TotalValidReads,
                DistributedVnd = credited.Sum(row => row.EarningsVnd),
                ClosedAt = now,
                ReadsCountedUntil = VietnamTime.DayStartUtc(periodEnd.AddDays(1)),
                CreatedAt = now
            };
            await periods.AddAsync(period, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            var entries = _unitOfWork.Repository<CreatorBalanceEntry>();
            foreach (var row in credited)
            {
                // Creator bị vô hiệu hoá vẫn được cộng: số dư giữ đến khi tài khoản được kích hoạt lại.
                await entries.AddAsync(new CreatorBalanceEntry
                {
                    CreatorUserId = row.CreatorUserId,
                    Type = CreatorBalanceEntryType.PeriodEarning,
                    AmountVnd = row.EarningsVnd,
                    EarningPeriodId = period.Id,
                    ValidReads = row.ValidReads,
                    CreatedAt = now
                }, cancellationToken);
            }

            // Lưu thông báo trong cùng transaction; chỉ đẩy real-time sau khi commit để không báo cho lần chốt bị rollback.
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            var (notices, remindedCreatorIds) =
                await StorePeriodClosedNoticesAsync(period, credited, adminUserId, now, cancellationToken);

            if (adminUserId != null)
            {
                await _auditLogWriter.LogAsync(
                    adminUserId, "CreatorEarningPeriodClosedNow", nameof(CreatorEarningPeriod), period.Id, null,
                    new
                    {
                        periodStart, periodEnd, creatorFundVnd = period.CreatorFundVnd,
                        totalValidReads = period.TotalValidReads, distributedVnd = period.DistributedVnd,
                        creditedCreators = credited.Count
                    },
                    cancellationToken);
            }

            await _unitOfWork.CommitTransactionAsync(cancellationToken);
            await PublishPayoutsChangedAsync(
                notices, credited.Select(row => row.CreatorUserId).Union(remindedCreatorIds).ToList(), "period_closed",
                "creator_period_closed", period.Id, adminUserId, cancellationToken);
            return (period, credited.Count);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            _unitOfWork.DiscardTrackedChanges();
            throw;
        }
    }

    /// <summary>
    /// Lưu (chưa đẩy) thông báo chốt kỳ: một cho mỗi Creator được cộng tiền, một lời nhắc cho mỗi Creator có số dư mà chưa
    /// nhập thông tin nhận tiền, một cho mỗi Admin đang hoạt động (trừ người vừa bấm). Gọi trong transaction chốt kỳ, sau
    /// khi các dòng PeriodEarning đã được lưu. Trả kèm id các Creator được nhắc để báo họ tải lại.
    /// </summary>
    private async Task<(List<(int RecipientId, NotificationDto Notice)> Notices, List<int> RemindedCreatorIds)>
        StorePeriodClosedNoticesAsync(
            CreatorEarningPeriod period, IReadOnlyList<CreatorPeriodEarningDto> credited, int? adminUserId, DateTime now,
            CancellationToken cancellationToken)
    {
        var notices = new List<(int RecipientId, NotificationDto Notice)>();
        var periodStart = period.PeriodStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var periodEnd = period.PeriodEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var settings = await GetSettingsAsync(cancellationToken);

        if (credited.Count > 0)
        {
            var creatorIds = credited.Select(row => row.CreatorUserId).ToList();
            var balances = (await _unitOfWork.Repository<CreatorBalanceEntry>().FindAsync(
                    entry => creatorIds.Contains(entry.CreatorUserId), cancellationToken: cancellationToken))
                .GroupBy(entry => entry.CreatorUserId)
                .ToDictionary(group => group.Key, group => group.Sum(entry => entry.AmountVnd));
            var withAccount = (await _unitOfWork.Repository<CreatorPayoutAccount>().FindAsync(
                    account => creatorIds.Contains(account.CreatorUserId), cancellationToken: cancellationToken))
                .Select(account => account.CreatorUserId)
                .ToHashSet();
            var roles = (await _unitOfWork.Repository<UserAccount>().FindAsync(
                    user => creatorIds.Contains(user.Id), cancellationToken: cancellationToken))
                .ToDictionary(user => user.Id, user => user.Role);

            foreach (var row in credited)
            {
                var minimum = MinimumFor(roles.GetValueOrDefault(row.CreatorUserId, UserRole.ContentCreator), settings);
                var balance = balances.GetValueOrDefault(row.CreatorUserId);
                var payoutStatus = !withAccount.Contains(row.CreatorUserId) ? "MissingPayoutAccount"
                    : balance < minimum ? "BelowMinimum"
                    : "Due";
                var payload = JsonSerializer.Serialize(new
                {
                    periodId = period.Id, periodStart, periodEnd, amountVnd = row.EarningsVnd, balanceVnd = balance,
                    minimumPayoutVnd = minimum, payoutStatus
                });
                notices.Add((row.CreatorUserId, await _notificationService.CreateStoredAsync(
                    row.CreatorUserId, NotificationType.CreatorPeriodEarningCredited, payload, cancellationToken)));
            }
        }

        var reminded = await StoreAccountRequiredNoticesAsync(period.Id, periodStart, periodEnd, settings, notices, cancellationToken);

        if (!await _accessPolicy.RoleHoldsAsync(RoleCodes.Administrator, Permissions.Admin.CreatorPayoutManage, cancellationToken))
        {
            return (notices, reminded);
        }

        var admins = await _unitOfWork.Repository<UserAccount>().FindAsync(
            user => user.Role == UserRole.Administrator && user.Status == AccountStatus.Active && !user.IsDeleted
                    && (user.LockedUntil == null || user.LockedUntil <= now) && user.Id != adminUserId,
            cancellationToken: cancellationToken);
        if (admins.Count == 0)
        {
            return (notices, reminded);
        }

        var due = await ListDueAsync(cancellationToken);
        var payable = due.Where(row => row.HasPayoutAccount).ToList();
        var missingAccount = due.Where(row => !row.HasPayoutAccount).ToList();
        string? closedByName = null;
        if (adminUserId != null)
        {
            var actor = await _unitOfWork.Repository<UserAccount>().GetByIdAsync(adminUserId.Value, cancellationToken);
            closedByName = string.IsNullOrWhiteSpace(actor?.FullName) ? actor?.Username : actor.FullName;
        }

        var adminPayload = JsonSerializer.Serialize(new
        {
            periodId = period.Id, periodStart, periodEnd, distributedVnd = period.DistributedVnd,
            creditedCreators = credited.Count, dueCreators = payable.Count, dueTotalVnd = payable.Sum(row => row.BalanceVnd),
            missingAccountCreators = missingAccount.Count, missingAccountTotalVnd = missingAccount.Sum(row => row.BalanceVnd),
            closedBy = adminUserId == null ? "Auto" : "Admin", closedByUserId = adminUserId, closedByName
        });
        foreach (var admin in admins)
        {
            notices.Add((admin.Id, await _notificationService.CreateStoredAsync(
                admin.Id, NotificationType.CreatorEarningPeriodClosed, adminPayload, cancellationToken)));
        }

        return (notices, reminded);
    }

    /// <summary>
    /// Lưu một lời nhắc CreatorPayoutAccountRequired cho mỗi Creator đang hoạt động có số dư &gt; 0 mà chưa nhập thông tin
    /// nhận tiền, không phụ thuộc mức chi tối thiểu hay việc kỳ này có được cộng tiền. Trả id các Creator được nhắc.
    /// </summary>
    private async Task<List<int>> StoreAccountRequiredNoticesAsync(
        int periodId, string periodStart, string periodEnd, PlanSettings settings,
        List<(int RecipientId, NotificationDto Notice)> notices, CancellationToken cancellationToken)
    {
        var positive = (await _unitOfWork.Repository<CreatorBalanceEntry>().GetAllAsync(cancellationToken))
            .GroupBy(entry => entry.CreatorUserId)
            .Select(group => (CreatorUserId: group.Key, Balance: group.Sum(entry => entry.AmountVnd)))
            .Where(pair => pair.Balance > 0)
            .ToDictionary(pair => pair.CreatorUserId, pair => pair.Balance);
        if (positive.Count == 0)
        {
            return [];
        }

        var ids = positive.Keys.ToList();
        var withAccount = (await _unitOfWork.Repository<CreatorPayoutAccount>().FindAsync(
                account => ids.Contains(account.CreatorUserId), cancellationToken: cancellationToken))
            .Select(account => account.CreatorUserId)
            .ToHashSet();
        var missingIds = ids.Where(id => !withAccount.Contains(id)).ToList();
        if (missingIds.Count == 0)
        {
            return [];
        }

        var creators = (await _unitOfWork.Repository<UserAccount>().FindAsync(
                user => missingIds.Contains(user.Id) && (user.Role == UserRole.ContentCreator || user.Role == UserRole.User)
                        && user.Status == AccountStatus.Active && !user.IsDeleted,
                cancellationToken: cancellationToken))
            .OrderBy(user => user.Id)
            .ToList();
        foreach (var creator in creators)
        {
            var payload = JsonSerializer.Serialize(new
            {
                periodId, periodStart, periodEnd, balanceVnd = positive[creator.Id], minimumPayoutVnd = MinimumFor(creator.Role, settings)
            });
            notices.Add((creator.Id, await _notificationService.CreateStoredAsync(
                creator.Id, NotificationType.CreatorPayoutAccountRequired, payload, cancellationToken)));
        }

        return creators.Select(creator => creator.Id).ToList();
    }

    /// <summary>
    /// Sau khi chốt kỳ / Đã chi / Huỷ chi đã commit: đẩy thông báo đã lưu, báo Creator liên quan và vai trò Administrator
    /// tải lại (chủ đề creator_payouts) và cập nhật số đếm việc cần làm (admin_todo). Lỗi chỉ ghi log, không làm hỏng thao tác.
    /// </summary>
    private async Task PublishPayoutsChangedAsync(
        IReadOnlyList<(int RecipientId, NotificationDto Notice)> notices, IReadOnlyList<int> creatorIds,
        string action, string adminTodoAction, int entityId, int? adminUserId, CancellationToken cancellationToken)
    {
        if (_notificationPublisher != null)
        {
            foreach (var (recipientId, notice) in notices)
            {
                await TryPublishAsync(() => _notificationPublisher.PublishAsync(recipientId, notice, cancellationToken), "notification");
            }
        }

        if (_activityPublisher == null)
        {
            return;
        }

        string[] adminRoles = [RoleCodes.Administrator];
        var payoutsChanged = new RealtimeActivityEvent(RealtimeTopics.CreatorPayouts, action, entityId, null, null, adminUserId);
        foreach (var creatorId in creatorIds)
        {
            await TryPublishAsync(() => _activityPublisher.PublishToUserAsync(creatorId, payoutsChanged, cancellationToken), "creator_payouts");
        }

        await TryPublishAsync(() => _activityPublisher.PublishToRolesAsync(adminRoles, payoutsChanged, cancellationToken), "creator_payouts");
        await TryPublishAsync(() => _activityPublisher.PublishToRolesAsync(adminRoles,
            new RealtimeActivityEvent(RealtimeTopics.AdminTodo, adminTodoAction, entityId, null, null, adminUserId),
            cancellationToken), "admin_todo");
    }

    private async Task TryPublishAsync(Func<Task> publish, string channel)
    {
        try
        {
            await publish();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Không đẩy được {Channel} real-time sau khi thay đổi số dư Creator.", channel);
        }
    }

    private async Task<long> GetBalanceAsync(int creatorUserId, CancellationToken cancellationToken) =>
        (await _unitOfWork.Repository<CreatorBalanceEntry>().FindAsync(
            entry => entry.CreatorUserId == creatorUserId, cancellationToken: cancellationToken))
        .Sum(entry => entry.AmountVnd);

    private Task<CreatorPayoutAccount?> FindAccountAsync(int creatorUserId, CancellationToken cancellationToken) =>
        _unitOfWork.Repository<CreatorPayoutAccount>().FirstOrDefaultAsync(
            account => account.CreatorUserId == creatorUserId, cancellationToken: cancellationToken);

    /// <summary>
    /// Một mã giao dịch chỉ dùng cho một lần chi, không phân biệt hoa thường. Lần chi đã huỷ không tính, để ghi lại được
    /// đúng giao dịch từng ghi nhầm. Gọi trong transaction, sau khi đã giữ khoá theo Creator.
    /// </summary>
    private async Task EnsureTransactionCodeUnusedAsync(string code, CancellationToken cancellationToken)
    {
        await _unitOfWork.AcquireTransactionLockAsync(TransactionCodeLockId, cancellationToken);
        var normalized = code.ToUpperInvariant();
        var used = await _unitOfWork.Repository<CreatorBalanceEntry>().FirstOrDefaultAsync(
            entry => entry.Type == CreatorBalanceEntryType.Payout && entry.CancelledAt == null
                     && entry.BankTransactionCode != null && entry.BankTransactionCode.ToUpper() == normalized,
            cancellationToken: cancellationToken);
        if (used != null)
        {
            throw new ConflictException($"Mã giao dịch {code} đã được dùng cho một lần chi khác. Kiểm tra lại mã trên biên lai chuyển khoản.");
        }
    }

    private async Task<CreatorBalanceEntry> FindPayoutAsync(int payoutId, CancellationToken cancellationToken)
    {
        var payout = await _unitOfWork.Repository<CreatorBalanceEntry>().GetByIdAsync(payoutId, cancellationToken);
        if (payout == null || payout.IsDeleted || payout.Type != CreatorBalanceEntryType.Payout)
        {
            throw new NotFoundException("Lần chi", payoutId);
        }

        return payout;
    }

    private Task RequireActiveAdminAsync(int adminUserId, CancellationToken cancellationToken) =>
        _accessPolicy.EnsureAsync(
            adminUserId, Permissions.Admin.CreatorPayoutManage,
            deniedMessage: "Chỉ quản trị viên đang hoạt động mới ghi nhận được chi trả cho nhà sáng tạo.",
            cancellationToken: cancellationToken);

    private static string AuthorLabel(UserAccount author) => author.Role == UserRole.User ? "Tác giả" : "Nhà sáng tạo";

    /// <summary>Người nhận tiền: nhà sáng tạo, hoặc phụ huynh có truyện chia sẻ được duyệt.</summary>
    /// <summary>
    /// Phụ huynh không còn chia sẻ truyện nên số dư không tăng thêm: chi mọi số dư lớn hơn 0 để tiền không bị kẹt.
    /// </summary>
    private static long MinimumFor(UserRole role, PlanSettings settings) =>
        role == UserRole.User ? 0 : settings.MinimumPayoutVnd;

    private async Task<UserAccount> RequireCreatorAsync(int creatorUserId, CancellationToken cancellationToken)
    {
        var creator = await _unitOfWork.Repository<UserAccount>().GetByIdAsync(creatorUserId, cancellationToken);
        if (creator == null || creator.IsDeleted || creator.Role is not (UserRole.ContentCreator or UserRole.User))
        {
            throw new NotFoundException("Tài khoản nhà sáng tạo nội dung", creatorUserId);
        }

        return creator;
    }

    /// <summary>Chỉ để 4 số cuối, dùng cho audit log.</summary>
    public static string Mask(string accountNumber) =>
        accountNumber.Length <= 4 ? accountNumber : new string('*', accountNumber.Length - 4) + accountNumber[^4..];

    private static object AuditState(CreatorPayoutAccount account) => new
    {
        bankName = account.BankName,
        accountNumber = Mask(account.AccountNumber),
        accountHolderName = account.AccountHolderName
    };

    private static DateTime? GetHoldUntil(CreatorPayoutAccount account, PlanSettings settings, DateTime now)
    {
        if (account.LastChangedAt is not { } changedAt || settings.PayoutAccountChangeHoldDays <= 0)
        {
            return null;
        }

        var holdUntil = changedAt.AddDays(settings.PayoutAccountChangeHoldDays);
        return now < holdUntil ? holdUntil : null;
    }

    private static CreatorPayoutAccountDto ToDto(CreatorPayoutAccount account, DateTime? holdUntil) => new()
    {
        BankName = account.BankName,
        AccountNumber = account.AccountNumber,
        AccountHolderName = account.AccountHolderName,
        UpdatedAt = account.UpdatedAt ?? account.CreatedAt,
        HoldUntil = holdUntil
    };

    private static CreatorPayoutDto ToDto(CreatorBalanceEntry payout, CreatorBalanceEntry? reversal) => new()
    {
        PayoutId = payout.Id,
        CreatorUserId = payout.CreatorUserId,
        AmountVnd = -payout.AmountVnd,
        BankTransactionCode = payout.BankTransactionCode ?? string.Empty,
        TransferredOn = payout.TransferredOn ?? payout.CreatedAt.Date,
        BankName = payout.BankName ?? string.Empty,
        AccountNumber = payout.AccountNumber ?? string.Empty,
        AccountHolderName = payout.AccountHolderName ?? string.Empty,
        RecordedAt = payout.CreatedAt,
        Status = payout.CancelledAt == null ? "Paid" : "Cancelled",
        CancelledAt = payout.CancelledAt,
        CancelReason = reversal?.Reason
    };
}
