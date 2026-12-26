using System.Text.Json;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.Payments.Interfaces;
using StoryPlatform.Application.Features.PlanBenefits.DTOs;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Application.Features.PlanBenefits.Services;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;
using StoryPlatform.Application.Features.SystemSettings.Services;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Payments.Services;

public class SubscriptionService : ISubscriptionService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITokenQuotaService _tokenQuotaService;
    private readonly INotificationService _notificationService;
    private readonly ILogger<SubscriptionService> _logger;
    private readonly IPlanBenefitService _planBenefits;
    private readonly IPlanUsageService _planUsage;
    private readonly ISystemSettingsProvider _settings;

    public SubscriptionService(
        IUnitOfWork unitOfWork,
        ITokenQuotaService tokenQuotaService,
        INotificationService notificationService,
        ILogger<SubscriptionService> logger,
        IPlanBenefitService? planBenefits = null,
        IPlanUsageService? planUsage = null,
        ISystemSettingsProvider? settings = null)
    {
        _unitOfWork = unitOfWork;
        _tokenQuotaService = tokenQuotaService;
        _notificationService = notificationService;
        _logger = logger;
        _planBenefits = planBenefits ?? new PlanBenefitService(unitOfWork, new PlanSettingsProvider(unitOfWork));
        _planUsage = planUsage ?? new PlanUsageService(unitOfWork);
        _settings = settings ?? new SystemSettingsProvider(unitOfWork);
    }

    internal static int AccountLockKey(int userId) => -(1_000_000_000 + userId);

    public async Task<UserSubscription?> GetActiveAsync(
        int userId, DateTime now, CancellationToken cancellationToken = default) =>
        await _unitOfWork.Repository<UserSubscription>().FirstOrDefaultAsync(
            item => item.UserId == userId && item.Status == SubscriptionStatus.Active && item.EndAt > now,
            cancellationToken: cancellationToken);

    public async Task ApplyPaidTransactionAsync(
        PaymentTransaction transaction, SubscriptionPlan plan, DateTime now, CancellationToken cancellationToken = default)
    {
        var userId = transaction.PayerUserId;

        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            // Lấy khóa tài khoản trước để dùng chung thứ tự khóa với luồng mở truyện.
            await _unitOfWork.AcquireTransactionLockAsync(AccountLockKey(userId), cancellationToken);
            // Khoá userId: webhook và mark-paid cùng đến cho một giao dịch chỉ áp gói một lần.
            await _unitOfWork.AcquireTransactionLockAsync(userId, cancellationToken);

            if (!await IsAlreadyAppliedAsync(transaction.Id, cancellationToken))
            {
                await AdvanceCyclesAsync(userId, now, cancellationToken);

                var paidAt = transaction.PaidAt ?? now;
                switch (plan.PlanType)
                {
                    case PlanType.Reading:
                    case PlanType.Creative:
                    case PlanType.CreatorMonthly:
                        await ApplyMonthlyPlanAsync(transaction, plan, paidAt, now, cancellationToken);
                        break;
                    case PlanType.AddOn:
                        // Add-on hết hạn cùng chu kỳ hiện tại; gói đã hết lúc tiền về thì dùng được 1 tháng từ lúc trả.
                        // Riêng lượt AI và lượt gửi duyệt của phụ huynh có hạn riêng tính từ lúc trả, không phụ thuộc chu kỳ.
                        var active = await GetActiveAsync(userId, now, cancellationToken);
                        var addOnExpiresAt = active?.EndAt ?? paidAt.AddMonths(1);
                        var addOnAiCredits = CreditsFor(transaction, plan);
                        var aiExpiresAt = PlanRules.AiCreditsValidDays(plan, addOnAiCredits) is { } validDays
                            ? paidAt.AddDays(validDays)
                            : addOnExpiresAt;
                        var addOnSubmitCredits = SubmitCreditsFor(transaction, plan);
                        var submitExpiresAt = PlanRules.SubmitCreditsValidDays(plan, addOnSubmitCredits) is { } submitValidDays
                            ? paidAt.AddDays(submitValidDays)
                            : addOnExpiresAt;
                        await _tokenQuotaService.GrantAsync(
                            userId, CreditSource.AddOn, addOnAiCredits, aiExpiresAt,
                            transaction.Id, cancellationToken: cancellationToken);
                        await _tokenQuotaService.GrantAsync(
                            userId, CreditSource.AddOn, addOnSubmitCredits, submitExpiresAt,
                            transaction.Id, CreditType.Submit, cancellationToken);
                        await AddUserAddOnAsync(transaction, active, now, addOnExpiresAt, cancellationToken);
                        break;
                    case PlanType.CreatorPack:
                        // Gói Creator mua một lần đã ngừng bán; giao dịch tạo trước đó vẫn nhận lượt không hết hạn.
                        await _tokenQuotaService.GrantAsync(
                            userId, CreditSource.CreatorPack, CreditsFor(transaction, plan), expiresAt: null, transaction.Id,
                            CreditType.AI, cancellationToken);
                        await _tokenQuotaService.GrantAsync(
                            userId, CreditSource.CreatorPack, SubmitCreditsFor(transaction, plan), expiresAt: null,
                            transaction.Id, CreditType.Submit, cancellationToken);
                        break;
                    case PlanType.Legacy:
                        await _tokenQuotaService.GrantAsync(
                            userId, CreditSource.Legacy, CreditsFor(transaction, plan), expiresAt: null, transaction.Id,
                            cancellationToken: cancellationToken);
                        break;
                    default:
                        // Để lỗi nổi lên và vào hàng đợi đối soát, không âm thầm cấp sai loại lượt.
                        throw new InvalidOperationException($"Không biết cách áp loại gói {plan.PlanType}.");
                }

                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }

            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(cancellationToken);
            _unitOfWork.DiscardTrackedChanges();
            throw;
        }
    }

    public async Task AdvanceCyclesAsync(int userId, DateTime now, CancellationToken cancellationToken = default)
    {
        var repo = _unitOfWork.Repository<UserSubscription>();
        var open = (await repo.FindAsync(
                item => item.UserId == userId
                        && (item.Status == SubscriptionStatus.Active || item.Status == SubscriptionStatus.Scheduled),
                cancellationToken: cancellationToken))
            .OrderBy(item => item.StartAt)
            .ToList();

        var changed = false;
        while (true)
        {
            var active = open.FirstOrDefault(item => item.Status == SubscriptionStatus.Active);
            if (active != null)
            {
                if (active.EndAt > now)
                {
                    break;
                }

                active.Status = SubscriptionStatus.Expired;
                active.UpdatedAt = now;
                repo.Update(active);
                changed = true;
                continue;
            }

            var next = open.FirstOrDefault(item => item.Status == SubscriptionStatus.Scheduled && item.StartAt <= now);
            if (next == null)
            {
                break;
            }

            next.Status = SubscriptionStatus.Active;
            next.UpdatedAt = now;
            repo.Update(next);
            changed = true;

            // Chu kỳ đã trôi qua hết (worker ngừng lâu) thì không cấp lượt: vòng lặp kế tiếp sẽ cho nó hết hạn.
            if (next.EndAt > now)
            {
                // Số lượt đã chốt trên giao dịch của chu kỳ này; giao dịch cũ chưa chốt thì theo gói.
                var payment = await _unitOfWork.Repository<PaymentTransaction>().GetByIdAsync(next.PaymentId, cancellationToken);
                var plan = await _unitOfWork.Repository<SubscriptionPlan>().GetByIdAsync(next.PlanId, cancellationToken);
                await GrantCycleCreditsAsync(userId, payment, plan, next.PaymentId, next.EndAt, cancellationToken);
            }
        }

        if (changed)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<bool> ActivateNextCycleIfLibraryExhaustedAsync(
        int userId, DateTime now, CancellationToken cancellationToken = default)
    {
        await _unitOfWork.AcquireTransactionLockAsync(AccountLockKey(userId), cancellationToken);

        var repo = _unitOfWork.Repository<UserSubscription>();
        var current = await repo.FirstOrDefaultAsync(
            item => item.UserId == userId && item.Status == SubscriptionStatus.Active
                    && item.StartAt <= now && item.EndAt > now,
            cancellationToken: cancellationToken);
        if (current == null)
        {
            return false;
        }

        var benefits = await _planBenefits.GetForUserAsync(userId, cancellationToken);
        if (benefits.NewLibraryStoriesPeriod != PlanBenefitsDto.CyclePeriod
            || benefits.WeeklyNewLibraryStories is not int limit
            || benefits.PlanId != current.PlanId
            || benefits.NewLibraryStoriesPeriodStart != current.StartAt
            || benefits.NewLibraryStoriesResetsAt != current.EndAt
            || await _planUsage.CountLibraryUsageAsync(userId, benefits, cancellationToken) < limit)
        {
            return false;
        }

        var scheduled = (await repo.FindAsync(
                item => item.UserId == userId && item.Status == SubscriptionStatus.Scheduled,
                cancellationToken: cancellationToken))
            .OrderBy(item => item.StartAt)
            .ToList();
        if (scheduled.Count == 0)
        {
            return false;
        }

        var next = scheduled[0];
        current.Status = SubscriptionStatus.Superseded;
        current.UpdatedAt = now;
        repo.Update(current);

        next.Status = SubscriptionStatus.Active;
        next.StartAt = now;
        next.EndAt = now.AddMonths(1);
        next.UpdatedAt = now;
        repo.Update(next);
        ShiftScheduledCycles(repo, scheduled.Skip(1), next.EndAt, now);

        var payment = await _unitOfWork.Repository<PaymentTransaction>().GetByIdAsync(next.PaymentId, cancellationToken);
        var plan = await _unitOfWork.Repository<SubscriptionPlan>().GetByIdAsync(next.PlanId, cancellationToken);
        await GrantCycleCreditsAsync(userId, payment, plan, next.PaymentId, next.EndAt, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Activated next subscription cycle for user {UserId}, replacing {OldCycleId} with {NewCycleId} at {ActivatedAt}.",
            userId, current.Id, next.Id, now);
        return true;
    }

    public async Task<int> SweepAsync(DateTime now, CancellationToken cancellationToken = default)
    {
        var due = await _unitOfWork.Repository<UserSubscription>().FindAsync(
            item => (item.Status == SubscriptionStatus.Active && item.EndAt <= now)
                    || (item.Status == SubscriptionStatus.Scheduled && item.StartAt <= now),
            cancellationToken: cancellationToken);

        var processed = 0;
        foreach (var userId in due.Select(item => item.UserId).Distinct())
        {
            await _unitOfWork.BeginTransactionAsync(cancellationToken);
            try
            {
                await _unitOfWork.AcquireTransactionLockAsync(userId, cancellationToken);
                await AdvanceCyclesAsync(userId, now, cancellationToken);
                await _unitOfWork.CommitTransactionAsync(cancellationToken);
                processed++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Lỗi ở một tài khoản không chặn các tài khoản khác; lần quét sau sẽ thử lại.
                await _unitOfWork.RollbackTransactionAsync(cancellationToken);
                _unitOfWork.DiscardTrackedChanges();
                _logger.LogError(exception, "Subscription cycle advance failed for user {UserId}.", userId);
            }
        }

        await SendRenewalRemindersAsync(now, cancellationToken);
        return processed;
    }

    // Add-on không có lượt AI thì không có CreditLot, nên phải kiểm thêm UserAddOn để không áp hai lần.
    private async Task<bool> IsAlreadyAppliedAsync(int paymentId, CancellationToken cancellationToken) =>
        await _unitOfWork.Repository<UserSubscription>().ExistsAsync(item => item.PaymentId == paymentId, cancellationToken)
        || await _unitOfWork.Repository<CreditLot>().ExistsAsync(lot => lot.PaymentId == paymentId, cancellationToken)
        || await _unitOfWork.Repository<UserAddOn>().ExistsAsync(item => item.PaymentId == paymentId, cancellationToken);

    /// <summary>
    /// Ghi phần cộng thêm (hồ sơ trẻ, lượt đọc, trợ lý viết) của Add-on, lấy số đã chốt trên giao dịch.
    /// Add-on chỉ có lượt AI thì không tạo dòng nào.
    /// </summary>
    private async Task AddUserAddOnAsync(
        PaymentTransaction transaction, UserSubscription? active, DateTime now, DateTime expiresAt,
        CancellationToken cancellationToken)
    {
        var childProfiles = transaction.AddOnChildProfiles ?? 0;
        var libraryStories = transaction.AddOnLibraryStories ?? 0;
        var writingAssist = transaction.AddOnWritingAssistPerDay ?? 0;
        if (childProfiles + libraryStories + writingAssist <= 0)
        {
            return;
        }

        await _unitOfWork.Repository<UserAddOn>().AddAsync(new UserAddOn
        {
            UserId = transaction.PayerUserId,
            PaymentId = transaction.Id,
            SubscriptionId = active?.Id,
            ChildProfiles = childProfiles,
            LibraryStories = libraryStories,
            WritingAssistPerDay = writingAssist,
            StartAt = now,
            ExpiresAt = expiresAt
        }, cancellationToken);
    }

    private async Task ApplyMonthlyPlanAsync(
        PaymentTransaction transaction, SubscriptionPlan plan, DateTime paidAt, DateTime now,
        CancellationToken cancellationToken)
    {
        var userId = transaction.PayerUserId;
        var repo = _unitOfWork.Repository<UserSubscription>();
        var current = await GetActiveAsync(userId, now, cancellationToken);
        var scheduled = (await repo.FindAsync(
                item => item.UserId == userId && item.Status == SubscriptionStatus.Scheduled,
                cancellationToken: cancellationToken))
            .OrderBy(item => item.StartAt)
            .ToList();

        var currentPlan = current == null
            ? null
            : await _unitOfWork.Repository<SubscriptionPlan>().GetByIdAsync(current.PlanId, cancellationToken);
        var isUpgrade = currentPlan != null && PlanRules.IsUpgrade(currentPlan, plan);

        if (current != null && !isUpgrade)
        {
            // Gia hạn sớm hoặc hạ gói: nối ngay sau dòng cuối chuỗi, lượt cấp khi chu kỳ đó bắt đầu.
            var chainEnd = scheduled.Select(item => item.EndAt).Append(current.EndAt).Max();
            await repo.AddAsync(NewSubscription(transaction, plan, SubscriptionStatus.Scheduled, chainEnd), cancellationToken);
            if (plan.PlanType == PlanType.Reading)
            {
                // Flush the new row within this transaction so activation can query the full schedule.
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                await ActivateNextCycleIfLibraryExhaustedAsync(userId, now, cancellationToken);
            }
            return;
        }

        if (current != null)
        {
            // Nâng cấp: hiệu lực ngay, ngày còn lại của gói cũ không quy đổi.
            current.Status = SubscriptionStatus.Superseded;
            current.UpdatedAt = now;
            repo.Update(current);
        }

        var started = NewSubscription(transaction, plan, SubscriptionStatus.Active, paidAt);
        await repo.AddAsync(started, cancellationToken);
        await GrantCycleCreditsAsync(userId, transaction, plan, transaction.Id, started.EndAt, cancellationToken);

        if (!isUpgrade)
        {
            return;
        }

        // Lượt Add-on còn dư chuyển sang chu kỳ mới; lô có hạn dài hơn chu kỳ mới thì giữ nguyên, không rút ngắn.
        var lotRepo = _unitOfWork.Repository<CreditLot>();
        var addOnLots = await lotRepo.FindAsync(
            lot => lot.UserId == userId
                   && lot.Source == CreditSource.AddOn
                   && lot.Remaining > 0
                   && lot.ExpiresAt != null && lot.ExpiresAt > now && lot.ExpiresAt < started.EndAt,
            cancellationToken: cancellationToken);
        foreach (var lot in addOnLots)
        {
            lot.ExpiresAt = started.EndAt;
            lot.UpdatedAt = now;
            lotRepo.Update(lot);
        }

        // Phần cộng thêm của Add-on còn hiệu lực cũng chuyển sang chu kỳ mới (giống lượt AI).
        var addOnRepo = _unitOfWork.Repository<UserAddOn>();
        var liveAddOns = await addOnRepo.FindAsync(
            item => item.UserId == userId && item.StartAt <= now && item.ExpiresAt > now,
            cancellationToken: cancellationToken);
        if (liveAddOns.Count > 0)
        {
            // Lưu trong transaction hiện tại để chu kỳ mới có Id thật trước khi gắn khóa ngoại.
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        foreach (var addOn in liveAddOns)
        {
            addOn.SubscriptionId = started.Id;
            addOn.ExpiresAt = started.EndAt;
            addOn.UpdatedAt = now;
            addOnRepo.Update(addOn);
        }

        // Các chu kỳ đã gia hạn sớm không bị mất: dời nối tiếp sau chu kỳ mới.
        ShiftScheduledCycles(repo, scheduled, started.EndAt, now);
    }

    private static void ShiftScheduledCycles(
        IGenericRepository<UserSubscription> repo, IEnumerable<UserSubscription> scheduled, DateTime cursor, DateTime now)
    {
        foreach (var item in scheduled)
        {
            item.StartAt = cursor;
            item.EndAt = cursor.AddMonths(1);
            item.UpdatedAt = now;
            repo.Update(item);
            cursor = item.EndAt;
        }
    }

    /// <summary>Sửa gói chỉ áp dụng cho giao dịch tạo sau đó: ưu tiên số lượt đã chốt trên giao dịch.</summary>
    private static int CreditsFor(PaymentTransaction transaction, SubscriptionPlan plan) =>
        transaction.AiCredits ?? plan.AiCredits;

    /// <summary>Theo số chốt trên giao dịch; giao dịch cũ chưa chốt thì chỉ gói của Creator tính theo gói.</summary>
    private static int SubmitCreditsFor(PaymentTransaction? transaction, SubscriptionPlan? plan) =>
        transaction?.SubmitCredits ?? (plan?.Audience == PlanAudience.Creator ? plan.SubmitCredits : 0);

    /// <summary>Cấp lượt AI và lượt gửi duyệt của một chu kỳ vừa bắt đầu; hết hạn cùng chu kỳ.</summary>
    private async Task GrantCycleCreditsAsync(
        int userId, PaymentTransaction? payment, SubscriptionPlan? plan, int paymentId, DateTime expiresAt,
        CancellationToken cancellationToken)
    {
        await _tokenQuotaService.GrantAsync(
            userId, CreditSource.Cycle, payment?.AiCredits ?? plan?.AiCredits ?? 0, expiresAt, paymentId,
            CreditType.AI, cancellationToken);
        await _tokenQuotaService.GrantAsync(
            userId, CreditSource.Cycle, SubmitCreditsFor(payment, plan), expiresAt, paymentId,
            CreditType.Submit, cancellationToken);
    }

    private static UserSubscription NewSubscription(
        PaymentTransaction transaction, SubscriptionPlan plan, SubscriptionStatus status, DateTime startAt) => new()
    {
        UserId = transaction.PayerUserId,
        PlanId = plan.Id,
        Status = status,
        StartAt = startAt,
        EndAt = startAt.AddMonths(1),
        PaymentId = transaction.Id
    };

    private async Task SendRenewalRemindersAsync(DateTime now, CancellationToken cancellationToken)
    {
        var daysBefore = await _settings.GetIntAsync(SystemSettingKeys.SubscriptionRenewalReminderDaysBefore, cancellationToken);
        if (daysBefore == 0) return; // 0 = tắt nhắc

        var repo = _unitOfWork.Repository<UserSubscription>();
        var remindBefore = now.AddDays(daysBefore);
        var ending = await repo.FindAsync(
            item => item.Status == SubscriptionStatus.Active
                    && item.EndAt > now && item.EndAt <= remindBefore
                    && item.RenewalReminderSentAt == null,
            cancellationToken: cancellationToken);

        foreach (var subscription in ending)
        {
            var alreadyRenewed = await repo.ExistsAsync(
                item => item.UserId == subscription.UserId && item.Status == SubscriptionStatus.Scheduled,
                cancellationToken);
            if (alreadyRenewed)
            {
                continue;
            }

            var plan = await _unitOfWork.Repository<SubscriptionPlan>().GetByIdAsync(subscription.PlanId, cancellationToken);
            await _notificationService.CreateAsync(
                subscription.UserId, NotificationType.SubscriptionExpiring,
                JsonSerializer.Serialize(new
                {
                    subscriptionId = subscription.Id,
                    planName = plan?.Name ?? string.Empty,
                    endAt = subscription.EndAt
                }),
                cancellationToken);

            subscription.RenewalReminderSentAt = now;
            subscription.UpdatedAt = now;
            repo.Update(subscription);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
    }
}
