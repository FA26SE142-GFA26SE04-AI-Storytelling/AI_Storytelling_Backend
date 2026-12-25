using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Payments.DTOs;
using StoryPlatform.Application.Features.Payments.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AccessControl.Services;

namespace StoryPlatform.Application.Features.Payments.Services;

public class PaymentReconciliationService : IPaymentReconciliationService
{
    // Giao dịch vừa Paid có thể đang được áp gói; chờ qua khoảng này mới coi là ngoại lệ.
    private static readonly TimeSpan DetectionGrace = TimeSpan.FromMinutes(5);
    private const int ReasonMaxLength = 500;
    private const string NotAppliedReason = "NotApplied";

    private readonly IUnitOfWork _unitOfWork;
    private readonly ISubscriptionService _subscriptionService;
    private readonly IAuditLogWriter _auditLogWriter;

    private readonly IAccessPolicy _accessPolicy;

    public PaymentReconciliationService(
        IUnitOfWork unitOfWork, ISubscriptionService subscriptionService, IAuditLogWriter auditLogWriter,
        IAccessPolicy? accessPolicy = null)
    {
        _accessPolicy = accessPolicy ?? AccessPolicy.Default(unitOfWork);
        _unitOfWork = unitOfWork;
        _subscriptionService = subscriptionService;
        _auditLogWriter = auditLogWriter;
    }

    public async Task<int> DetectAsync(DateTime now, CancellationToken cancellationToken = default)
    {
        var cutoff = now - DetectionGrace;
        var paid = await _unitOfWork.Repository<PaymentTransaction>().FindAsync(
            item => item.Status == PaymentStatus.Paid && item.PaidAt != null && item.PaidAt <= cutoff,
            cancellationToken: cancellationToken);
        if (paid.Count == 0)
        {
            return 0;
        }

        var exceptionRepo = _unitOfWork.Repository<PaymentReconciliationException>();
        var known = (await exceptionRepo.GetAllAsync(cancellationToken)).Select(item => item.PaymentId).ToHashSet();
        var withSubscription = (await _unitOfWork.Repository<UserSubscription>().GetAllAsync(cancellationToken))
            .Select(item => item.PaymentId).ToHashSet();
        var withLot = (await _unitOfWork.Repository<CreditLot>().FindAsync(
                lot => lot.PaymentId != null, cancellationToken: cancellationToken))
            .Select(lot => lot.PaymentId!.Value).ToHashSet();
        var withAddOn = (await _unitOfWork.Repository<UserAddOn>().GetAllAsync(cancellationToken))
            .Select(item => item.PaymentId).ToHashSet();
        var plans = (await _unitOfWork.Repository<SubscriptionPlan>().GetAllAsync(cancellationToken))
            .ToDictionary(plan => plan.Id);
        var users = _unitOfWork.Repository<UserAccount>();

        var created = 0;
        foreach (var transaction in paid)
        {
            if (known.Contains(transaction.Id) || IsApplied(transaction, plans, withSubscription, withLot, withAddOn))
            {
                continue;
            }

            // Tài khoản đã xoá thì chu kỳ và lô lượt bị huỷ có chủ đích, không phải lỗi áp gói.
            var payer = await users.GetByIdAsync(transaction.PayerUserId, cancellationToken);
            if (payer == null || payer.IsDeleted)
            {
                continue;
            }

            await exceptionRepo.AddAsync(
                new PaymentReconciliationException
                {
                    PaymentId = transaction.Id,
                    Status = ReconciliationStatus.Open,
                    Reason = await FindFailureReasonAsync(transaction.Id, cancellationToken)
                },
                cancellationToken);
            created++;
        }

        if (created > 0)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return created;
    }

    public async Task<PagedResult<ReconciliationExceptionDto>> ListAsync(
        string? status, int pageIndex, int pageSize, CancellationToken cancellationToken = default)
    {
        var wanted = ReconciliationStatus.Open;
        if (!string.IsNullOrWhiteSpace(status)
            && (!Enum.TryParse(status.Trim(), ignoreCase: true, out wanted) || !Enum.IsDefined(wanted)))
        {
            throw new BadRequestException("Trạng thái ngoại lệ phải là 'Open' hoặc 'Resolved'.");
        }

        pageIndex = Math.Max(pageIndex, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var (items, totalCount) = await _unitOfWork.Repository<PaymentReconciliationException>().GetPagedAsync(
            pageIndex, pageSize,
            filter: item => item.Status == wanted,
            orderBy: source => source.OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Id),
            cancellationToken: cancellationToken);

        var result = new List<ReconciliationExceptionDto>(items.Count);
        foreach (var item in items)
        {
            result.Add(await MapToDtoAsync(item, cancellationToken));
        }

        return new PagedResult<ReconciliationExceptionDto>(result, totalCount, pageIndex, pageSize);
    }

    public async Task<ReconciliationExceptionDto> ResolveAsync(
        int adminUserId, int exceptionId, CancellationToken cancellationToken = default)
    {
        await _accessPolicy.EnsureAsync(adminUserId, Permissions.Admin.PaymentManage, deniedMessage: "Chỉ quản trị viên đang hoạt động mới thực hiện được thao tác này.", cancellationToken: cancellationToken);
        var repo = _unitOfWork.Repository<PaymentReconciliationException>();
        var exception = await repo.GetByIdAsync(exceptionId, cancellationToken)
                        ?? throw new NotFoundException("Ngoại lệ đối soát", exceptionId);
        if (exception.Status == ReconciliationStatus.Resolved)
        {
            throw new ConflictException("Ngoại lệ này đã được xử lý.");
        }

        var transaction = await _unitOfWork.Repository<PaymentTransaction>().GetByIdAsync(exception.PaymentId, cancellationToken)
                          ?? throw new NotFoundException("Giao dịch thanh toán", exception.PaymentId);
        var plan = await _unitOfWork.Repository<SubscriptionPlan>().GetByIdAsync(transaction.PlanId, cancellationToken);
        var now = DateTime.UtcNow;

        try
        {
            if (plan == null)
            {
                throw new InvalidOperationException("SubscriptionPlanNotFound");
            }

            // Cùng bước áp gói với webhook và mark-paid; idempotent theo Id giao dịch nên gói đã được áp
            // từ trước (ví dụ webhook gửi lại thành công) thì không cộng thêm.
            await _subscriptionService.ApplyPaidTransactionAsync(transaction, plan, now, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            exception.Reason = Truncate($"ApplyPlanThrew: {ex.Message}");
            exception.UpdatedAt = now;
            repo.Update(exception);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            throw new ConflictException($"Áp lại gói chưa thành công: {ex.Message}");
        }

        var beforeState = new { status = exception.Status.ToString(), exception.Reason };
        exception.Status = ReconciliationStatus.Resolved;
        exception.ResolvedBy = adminUserId;
        exception.ResolvedAt = now;
        exception.UpdatedAt = now;
        repo.Update(exception);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        await _auditLogWriter.LogAsync(
            adminUserId, "PaymentReconciliationResolved", nameof(PaymentReconciliationException), exception.Id,
            beforeState, new { status = exception.Status.ToString(), paymentId = exception.PaymentId }, cancellationToken);

        return await MapToDtoAsync(exception, cancellationToken);
    }

    /// <summary>
    /// Gói tháng: phải có chu kỳ gắn giao dịch (Gói Đọc có 0 lượt nên không kiểm theo lượt).
    /// Add-on, Gói Creator mua một lần, gói cũ: phải có lô lượt hoặc phần cộng thêm gắn giao dịch, trừ khi giao dịch không bán gì
    /// (không lượt AI, không lượt gửi duyệt, không phần cộng thêm).
    /// </summary>
    private static bool IsApplied(
        PaymentTransaction transaction, Dictionary<int, SubscriptionPlan> plans,
        HashSet<int> withSubscription, HashSet<int> withLot, HashSet<int> withAddOn)
    {
        if (!plans.TryGetValue(transaction.PlanId, out var plan))
        {
            return false;
        }

        if (PlanRules.IsMonthly(plan.PlanType))
        {
            return withSubscription.Contains(transaction.Id);
        }

        // Cùng nguồn số liệu với bước áp gói: số đã chốt trên giao dịch, thiếu thì theo gói; phần cộng thêm thiếu coi như 0.
        var sold = transaction.AiCredits ?? plan.AiCredits;
        if (plan.PlanType == PlanType.CreatorPack)
        {
            sold += transaction.SubmitCredits ?? plan.SubmitCredits;
        }
        else if (plan.PlanType == PlanType.AddOn)
        {
            sold += (transaction.AddOnChildProfiles ?? 0) + (transaction.AddOnLibraryStories ?? 0)
                    + (transaction.AddOnWritingAssistPerDay ?? 0) + (transaction.SubmitCredits ?? 0);
        }

        return sold <= 0 || withLot.Contains(transaction.Id) || withAddOn.Contains(transaction.Id);
    }

    private async Task<string> FindFailureReasonAsync(int paymentId, CancellationToken cancellationToken)
    {
        var failures = await _unitOfWork.Repository<AuditLog>().FindAsync(
            log => log.Action == "PaymentCreditFailed"
                   && log.EntityType == nameof(PaymentTransaction)
                   && log.EntityId == paymentId,
            cancellationToken: cancellationToken);
        var latest = failures.OrderByDescending(log => log.OccurredAt).ThenByDescending(log => log.Id).FirstOrDefault();
        return string.IsNullOrWhiteSpace(latest?.AfterState) ? NotAppliedReason : Truncate(latest.AfterState);
    }

    private async Task<ReconciliationExceptionDto> MapToDtoAsync(
        PaymentReconciliationException exception, CancellationToken cancellationToken)
    {
        var users = _unitOfWork.Repository<UserAccount>();
        var transaction = await _unitOfWork.Repository<PaymentTransaction>().GetByIdAsync(exception.PaymentId, cancellationToken);
        var plan = transaction == null
            ? null
            : await _unitOfWork.Repository<SubscriptionPlan>().GetByIdAsync(transaction.PlanId, cancellationToken);
        var payer = transaction == null ? null : await users.GetByIdAsync(transaction.PayerUserId, cancellationToken);
        var resolver = exception.ResolvedBy.HasValue
            ? await users.GetByIdAsync(exception.ResolvedBy.Value, cancellationToken)
            : null;

        return new ReconciliationExceptionDto
        {
            Id = exception.Id,
            Status = exception.Status.ToString(),
            Reason = exception.Reason,
            CreatedAt = exception.CreatedAt,
            ResolvedAt = exception.ResolvedAt,
            ResolvedByName = resolver == null
                ? null
                : string.IsNullOrWhiteSpace(resolver.FullName) ? resolver.Username : resolver.FullName,
            Transaction = transaction == null
                ? new AdminPaymentTransactionDto { Id = exception.PaymentId }
                : PaymentService.MapToAdminDto(transaction, plan, payer)
        };
    }

    private static string Truncate(string value) =>
        value.Length <= ReasonMaxLength ? value : value[..ReasonMaxLength];
}
