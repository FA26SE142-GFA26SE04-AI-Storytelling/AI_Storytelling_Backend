using System.Text.Json;
using StoryPlatform.Application.Abstractions.Payments;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.Payments.DTOs;
using StoryPlatform.Application.Features.Payments.Interfaces;
using StoryPlatform.Application.Features.PlanBenefits.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AccessControl.Services;

namespace StoryPlatform.Application.Features.Payments.Services;

public class PaymentService : IPaymentService
{
    private static readonly TimeSpan TransactionTtl = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan LateTransferLookback = TimeSpan.FromDays(7);

    private const string AddOnLockedReason = "Hãy đăng ký Gói Đọc hoặc Gói Sáng tạo trước khi mua Gói bổ sung.";
    private const string CreatorAddOnLockedReason = "Hãy đăng ký Gói Creator hoặc Gói Gửi duyệt trước khi mua thêm lượt.";
    private const string CreatorPackRetiredMessage = "Gói nhà sáng tạo mua một lần đã ngừng bán.";
    private const string ParentSubmitRetiredMessage = "Gói bổ sung của phụ huynh không còn bán lượt gửi duyệt.";
    private const string AddOnCycleEndingReason = "Chu kỳ hiện tại sắp kết thúc. Hãy gia hạn gói trước khi mua Gói bổ sung.";

    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditLogWriter _auditLogWriter;
    private readonly INotificationService _notificationService;
    private readonly ISePayQrUrlBuilder _qrUrlBuilder;
    private readonly ISePayWebhookAuthenticator _webhookAuthenticator;
    private readonly ISubscriptionService _subscriptionService;

    private readonly IAccessPolicy _accessPolicy;

    public PaymentService(
        IUnitOfWork unitOfWork,
        IAuditLogWriter auditLogWriter,
        INotificationService notificationService,
        ISePayQrUrlBuilder qrUrlBuilder,
        ISePayWebhookAuthenticator webhookAuthenticator,
        ISubscriptionService subscriptionService,
        IAccessPolicy? accessPolicy = null)
    {
        _accessPolicy = accessPolicy ?? AccessPolicy.Default(unitOfWork);
        _unitOfWork = unitOfWork;
        _auditLogWriter = auditLogWriter;
        _notificationService = notificationService;
        _qrUrlBuilder = qrUrlBuilder;
        _webhookAuthenticator = webhookAuthenticator;
        _subscriptionService = subscriptionService;
    }

    public async Task<List<SubscriptionPlanDto>> ListActivePlansAsync(
        int userId, CancellationToken cancellationToken = default)
    {
        // Mỗi vai trò chỉ thấy gói đang bán của đối tượng mình; vai trò vận hành không mua gói.
        var user = await _unitOfWork.Repository<UserAccount>().GetByIdAsync(userId, cancellationToken);
        var audience = AudienceOf(user);
        if (audience == null)
        {
            return [];
        }

        var plans = await _unitOfWork.Repository<SubscriptionPlan>().FindAsync(
            item => item.IsActive && item.PlanType != PlanType.Legacy && item.PlanType != PlanType.CreatorPack
                    && item.Audience == audience,
            cancellationToken: cancellationToken);
        var now = DateTime.UtcNow;
        var active = await _subscriptionService.GetActiveAsync(userId, now, cancellationToken);
        // Gói đang dùng có thể đã ngừng bán nên không tìm trong danh sách trên.
        var currentPlan = active == null
            ? null
            : await _unitOfWork.Repository<SubscriptionPlan>().GetByIdAsync(active.PlanId, cancellationToken);
        var addOnLockedReason = AddOnLockReason(audience.Value, active, now);

        return plans
            .OrderBy(plan => PlanRules.IsMonthly(plan.PlanType) ? 0 : 1)
            .ThenBy(plan => plan.PriceVnd)
            .ThenBy(plan => plan.Id)
            .Select(plan =>
            {
                // Add-on chỉ mua được khi đang có gói tháng còn hiệu lực và chưa sắp hết.
                var isAddOn = plan.PlanType == PlanType.AddOn;
                var lockedReason = isAddOn ? addOnLockedReason : null;
                return new SubscriptionPlanDto
                {
                    Id = plan.Id,
                    Name = plan.Name,
                    PlanType = plan.PlanType.ToString(),
                    Audience = plan.Audience.ToString(),
                    PriceVnd = plan.PriceVnd,
                    AiCredits = plan.AiCredits,
                    SubmitCredits = plan.SubmitCredits,
                    // Đang có chu kỳ nhưng không đọc được gói (đã xóa): gói mua thêm vẫn nối sau, không phải đăng ký mới.
                    ChangeType = active != null && currentPlan == null && PlanRules.IsMonthly(plan.PlanType)
                        ? "Switch"
                        : PlanRules.ChangeType(currentPlan, plan),
                    IsPurchasable = lockedReason == null,
                    LockedReason = lockedReason,
                    Benefits = BenefitsOf(plan),
                    AddOnBenefits = AddOnBenefitsOf(plan),
                    AddOnExpiresAt = isAddOn && lockedReason == null ? active?.EndAt : null,
                    AiCreditsValidDays = PlanRules.AiCreditsValidDays(plan, plan.AiCredits),
                    SubmitCreditsValidDays = PlanRules.SubmitCreditsValidDays(plan, plan.SubmitCredits),
                    MaxQuantity = plan.MaxQuantity,
                    QuantityDiscounts = QuantityDiscountsOf(plan)
                };
            })
            .ToList();
    }

    /// <summary>
    /// Lý do khóa mua Add-on; null khi mua được. Chu kỳ còn ≤ thời hạn giao dịch thì khóa để tiền không về sau khi chu kỳ đã hết.
    /// </summary>
    private static string? AddOnLockReason(PlanAudience audience, UserSubscription? active, DateTime now) =>
        active == null ? audience == PlanAudience.Creator ? CreatorAddOnLockedReason : AddOnLockedReason
        : active.EndAt <= now.Add(TransactionTtl) ? AddOnCycleEndingReason
        : null;

    public async Task<PaymentTransactionDto> CreateTransactionAsync(
        int payerUserId, CreatePaymentTransactionRequestDto request, CancellationToken cancellationToken = default)
    {
        var plan = await _unitOfWork.Repository<SubscriptionPlan>().GetByIdAsync(request.PlanId, cancellationToken)
                   ?? throw new NotFoundException("Gói Subscription", request.PlanId);
        if (!plan.IsActive || plan.PlanType is PlanType.Legacy or PlanType.CreatorPack)
        {
            throw new BadRequestException("Gói này hiện không còn hoạt động.");
        }

        var payer = await _unitOfWork.Repository<UserAccount>().GetByIdAsync(payerUserId, cancellationToken)
                    ?? throw new ForbiddenException();
        var audience = AudienceOf(payer);
        if (audience == null)
        {
            throw new ForbiddenException("Chỉ tài khoản phụ huynh hoặc nhà sáng tạo nội dung mới được mua gói.");
        }

        if (plan.Audience != audience)
        {
            throw new ForbiddenException(audience == PlanAudience.Creator
                ? "Nhà sáng tạo nội dung chỉ mua được Gói nhà sáng tạo."
                : "Gói này chỉ dành cho nhà sáng tạo nội dung.");
        }

        // Phụ huynh phải đã xác thực email (tài khoản Active); Creator phải đã được Admin duyệt (Active).
        if (payer.Status != AccountStatus.Active)
        {
            throw new ForbiddenException(audience == PlanAudience.Creator
                ? "Chỉ nhà sáng tạo nội dung đã được duyệt mới mua được Gói nhà sáng tạo."
                : "Hãy xác thực email để kích hoạt tài khoản trước khi mua gói.");
        }

        var quantity = request.Quantity ?? 1;
        if (quantity < 1 || quantity > plan.MaxQuantity)
        {
            throw new BadRequestException($"Số lượng phải từ 1 đến {plan.MaxQuantity}.");
        }

        var now = DateTime.UtcNow;
        var isAddOn = plan.PlanType == PlanType.AddOn;
        if (isAddOn && AddOnLockReason(audience.Value, await _subscriptionService.GetActiveAsync(payerUserId, now, cancellationToken), now) is { } lockReason)
        {
            throw new ConflictException(lockReason);
        }

        // Mỗi tài khoản chỉ có 1 giao dịch chờ thanh toán cho mỗi nhóm: gói tháng và Gói bổ sung.
        // Giao dịch Pending đã quá hạn mà worker chưa quét không được chặn giao dịch mới.
        var planTypes = await GetPlanTypesAsync(cancellationToken);
        var livePending = await _unitOfWork.Repository<PaymentTransaction>().FindAsync(
            item => item.PayerUserId == payerUserId
                    && item.Status == PaymentStatus.Pending
                    && item.ExpiresAt > now,
            cancellationToken: cancellationToken);
        var group = PendingGroupOf(plan.PlanType);
        var duplicatePending = livePending.Any(item =>
            planTypes.TryGetValue(item.PlanId, out var pendingType) && PendingGroupOf(pendingType) == group);
        if (duplicatePending)
        {
            throw new ConflictException(plan.PlanType switch
            {
                PlanType.AddOn => "Bạn đang có một giao dịch Gói bổ sung chờ thanh toán. Hãy hoàn tất hoặc chờ giao dịch đó hết hạn.",
                _ => "Bạn đang có một giao dịch gói chờ thanh toán. Hãy hoàn tất hoặc chờ giao dịch đó hết hạn."
            });
        }

        var transactionCode = GenerateTransactionCode();
        // Chốt tổng tiền và số lượt đã nhân số lượng; bước áp gói chỉ đọc các số này.
        var discountPercent = PlanRules.DiscountPercentFor(PlanRules.ReadDiscounts(plan.QuantityDiscounts), quantity);
        var amount = checked((int)PlanRules.TotalPrice(plan.PriceVnd, quantity, discountPercent));
        var qrCodeUrl = _qrUrlBuilder.BuildQrCodeUrl(amount, transactionCode);
        var transaction = new PaymentTransaction
        {
            PlanId = plan.Id,
            PayerUserId = payerUserId,
            TransactionCode = transactionCode,
            Amount = amount,
            Quantity = quantity,
            DiscountPercent = discountPercent,
            AiCredits = plan.AiCredits * quantity,
            SubmitCredits = SellsSubmitCredits(plan.PlanType) ? plan.SubmitCredits * quantity : null,
            NewLibraryStoriesLimit = plan.PlanType is PlanType.Reading or PlanType.Creative
                ? plan.WeeklyNewLibraryStories
                : null,
            LibraryLimitRule = plan.PlanType is PlanType.Reading or PlanType.Creative
                ? LibraryLimitRule.Opens
                : LibraryLimitRule.NewStories,
            Status = PaymentStatus.Pending,
            QrCodeUrl = qrCodeUrl,
            ExpiresAt = now.Add(TransactionTtl)
        };
        SnapshotBenefits(transaction, plan, quantity);
        var isParentMonthly = plan.PlanType is PlanType.Reading or PlanType.Creative;
        if (isParentMonthly || (isAddOn && plan.AddOnLibraryStories > 0))
        {
            // Chỉ gói tháng của phụ huynh và gói mua thêm có lượt đọc góp quỹ Creator; chốt tỷ lệ để đổi cấu hình sau này
            // không đổi khoản đã thu.
            var settings = await new PlanSettingsProvider(_unitOfWork).GetAsync(cancellationToken);
            if (isParentMonthly)
                transaction.CycleFundPercent = plan.PlanType == PlanType.Reading ? settings.ReadingFundPercent : settings.CreativeFundPercent;
            else
                transaction.AddOnFundPercent = settings.AddOnFundPercent;
        }

        await _unitOfWork.Repository<PaymentTransaction>().AddAsync(transaction, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToDto(transaction, plan, now);
    }

    public async Task HandleWebhookAsync(
        string? authorizationHeaderValue, SePayWebhookPayloadDto payload, CancellationToken cancellationToken = default)
    {
        if (!_webhookAuthenticator.IsValid(authorizationHeaderValue))
        {
            throw new UnauthorizedException("Webhook không hợp lệ.");
        }

        var now = DateTime.UtcNow;
        var candidates = await _unitOfWork.Repository<PaymentTransaction>().FindAsync(
            item => item.Status == PaymentStatus.Pending ||
                    (item.Status == PaymentStatus.Expired && item.ExpiresAt >= now - LateTransferLookback),
            cancellationToken: cancellationToken);
        var content = payload.Content ?? string.Empty;
        var transaction = candidates.FirstOrDefault(item => item.Status == PaymentStatus.Pending &&
            content.Contains(item.TransactionCode, StringComparison.OrdinalIgnoreCase));
        transaction ??= candidates.FirstOrDefault(item => item.Status == PaymentStatus.Expired &&
            content.Contains(item.TransactionCode, StringComparison.OrdinalIgnoreCase));
        if (transaction is null)
        {
            await LogExtraTransferAsync(payload, content, now, cancellationToken);
            return;
        }

        var beforeState = new { status = transaction.Status.ToString() };
        if (transaction.Status == PaymentStatus.Expired || transaction.ExpiresAt <= now)
        {
            if (transaction.Status == PaymentStatus.Pending)
            {
                transaction.Status = PaymentStatus.Expired;
                _unitOfWork.Repository<PaymentTransaction>().Update(transaction);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }

            await _auditLogWriter.LogAsync(
                null, "PaymentLateTransfer", nameof(PaymentTransaction), transaction.Id,
                beforeState,
                new
                {
                    status = PaymentStatus.Expired.ToString(),
                    receivedAmount = payload.TransferAmount,
                    expectedAmount = transaction.Amount,
                    referenceCode = payload.ReferenceCode,
                    expiresAt = transaction.ExpiresAt
                },
                cancellationToken);
            return;
        }

        if (transaction.Amount == payload.TransferAmount)
        {
            transaction.Status = PaymentStatus.Paid;
            transaction.PaidAt = now;
            transaction.SepayTransactionId = payload.ReferenceCode;
            _unitOfWork.Repository<PaymentTransaction>().Update(transaction);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            await _auditLogWriter.LogAsync(
                null, "PaymentPaidViaWebhook", nameof(PaymentTransaction), transaction.Id,
                beforeState, new { status = transaction.Status.ToString() }, cancellationToken);

            // Áp gói trước khi báo: trang của người mua tải lại lượt ngay khi nhận thông báo.
            await ApplyPlanSafelyAsync(transaction, actorUserId: null, cancellationToken);
            await _notificationService.CreateAsync(
                transaction.PayerUserId, NotificationType.PaymentConfirmed,
                JsonSerializer.Serialize(new { transactionId = transaction.Id }), cancellationToken);
        }
        else
        {
            transaction.Status = PaymentStatus.MismatchAmount;
            // Giữ mã tham chiếu để phân biệt SePay gửi lại webhook này với một khoản chuyển mới.
            transaction.SepayTransactionId = payload.ReferenceCode;
            _unitOfWork.Repository<PaymentTransaction>().Update(transaction);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            await _auditLogWriter.LogAsync(
                null, "PaymentMismatchAmount", nameof(PaymentTransaction), transaction.Id,
                beforeState, new { status = transaction.Status.ToString(), receivedAmount = payload.TransferAmount },
                cancellationToken);
        }
    }

    /// <summary>
    /// Khách chuyển thêm tiền cho giao dịch đã Paid hoặc MismatchAmount: không đổi trạng thái, không áp gói, chỉ ghi
    /// audit để admin đối chiếu sao kê. Cùng mã tham chiếu với khoản đã ghi nhận là SePay gửi lại webhook nên bỏ qua.
    /// </summary>
    private async Task LogExtraTransferAsync(
        SePayWebhookPayloadDto payload, string content, DateTime now, CancellationToken cancellationToken)
    {
        var settled = await _unitOfWork.Repository<PaymentTransaction>().FindAsync(
            item => (item.Status == PaymentStatus.Paid || item.Status == PaymentStatus.MismatchAmount)
                    && item.ExpiresAt >= now - LateTransferLookback,
            cancellationToken: cancellationToken);
        var transaction = settled.FirstOrDefault(item =>
            content.Contains(item.TransactionCode, StringComparison.OrdinalIgnoreCase));
        if (transaction is null || transaction.SepayTransactionId == payload.ReferenceCode)
        {
            return;
        }

        var status = transaction.Status.ToString();
        await _auditLogWriter.LogAsync(
            null, "PaymentExtraTransfer", nameof(PaymentTransaction), transaction.Id,
            new { status },
            new
            {
                status,
                receivedAmount = payload.TransferAmount,
                expectedAmount = transaction.Amount,
                referenceCode = payload.ReferenceCode,
                firstReferenceCode = transaction.SepayTransactionId
            },
            cancellationToken);
    }

    public async Task<List<PaymentTransactionDto>> ListMismatchedAsync(CancellationToken cancellationToken = default)
    {
        var mismatched = await _unitOfWork.Repository<PaymentTransaction>().FindAsync(
            item => item.Status == PaymentStatus.MismatchAmount, cancellationToken: cancellationToken);
        var plans = await GetPlansAsync(cancellationToken);
        var now = DateTime.UtcNow;
        return mismatched.Select(item => MapToDto(item, plans.GetValueOrDefault(item.PlanId), now)).ToList();
    }

    public async Task<PagedResult<PaymentTransactionDto>> ListMyTransactionsAsync(
        int userId, int pageIndex, int pageSize, CancellationToken cancellationToken = default)
    {
        var (items, totalCount) = await _unitOfWork.Repository<PaymentTransaction>().GetPagedAsync(
            pageIndex, pageSize,
            filter: item => item.PayerUserId == userId,
            orderBy: query => query.OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Id),
            cancellationToken: cancellationToken);
        var plans = await GetPlansAsync(cancellationToken);
        var now = DateTime.UtcNow;

        return new PagedResult<PaymentTransactionDto>(
            items.Select(item => MapToDto(item, plans.GetValueOrDefault(item.PlanId), now)).ToList(),
            totalCount, pageIndex, pageSize);
    }

    public async Task<PagedResult<AdminPaymentTransactionDto>> ListAllTransactionsAsync(
        AdminTransactionQueryDto query, CancellationToken cancellationToken = default)
    {
        PaymentStatus? status = null;
        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            if (!Enum.TryParse<PaymentStatus>(query.Status.Trim(), ignoreCase: true, out var parsed)
                || !Enum.IsDefined(parsed))
            {
                throw new BadRequestException("Trạng thái giao dịch không hợp lệ.");
            }

            status = parsed;
        }

        // Khớp một phần, không phân biệt hoa thường, theo nghĩa đen (Contains không coi % và _ là ký tự đại diện).
        var term = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim().ToLower();
        var pageIndex = Math.Max(query.PageIndex, 1);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        var (items, totalCount) = await _unitOfWork.Repository<PaymentTransaction>().GetPagedAsync(
            pageIndex, pageSize,
            filter: item =>
                (status == null || item.Status == status)
                && (term == null
                    || item.TransactionCode.ToLower().Contains(term)
                    || item.PayerUser!.Email.ToLower().Contains(term)
                    || item.PayerUser!.Username.ToLower().Contains(term)),
            orderBy: source => source.OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Id),
            includeProperties: "PayerUser",
            cancellationToken: cancellationToken);
        var plans = await GetPlansAsync(cancellationToken);

        return new PagedResult<AdminPaymentTransactionDto>(
            items.Select(item => MapToAdminDto(item, plans.GetValueOrDefault(item.PlanId), item.PayerUser)).ToList(),
            totalCount, pageIndex, pageSize);
    }

    public async Task<List<AdminSubscriptionPlanDto>> ListAllPlansAsync(CancellationToken cancellationToken = default) =>
        (await _unitOfWork.Repository<SubscriptionPlan>().GetAllAsync(cancellationToken))
        .OrderBy(plan => plan.Id)
        .Select(MapToAdminDto)
        .ToList();

    public async Task<AdminSubscriptionPlanDto> CreatePlanAsync(
        int adminUserId, CreateSubscriptionPlanRequestDto request, CancellationToken cancellationToken = default)
    {
        await _accessPolicy.EnsureAsync(adminUserId, Permissions.Admin.PaymentManage, deniedMessage: "Chỉ quản trị viên đang hoạt động mới thực hiện được thao tác này.", cancellationToken: cancellationToken);
        var name = ValidatePlanName(request.Name);
        if (!Enum.TryParse<PlanAudience>(request.Audience?.Trim(), ignoreCase: true, out var audience) || !Enum.IsDefined(audience)
            || !Enum.TryParse<PlanType>(request.PlanType?.Trim(), ignoreCase: true, out var planType) || !Enum.IsDefined(planType))
        {
            throw new BadRequestException("Đối tượng hoặc loại gói không hợp lệ.");
        }

        // Phụ huynh: Gói Đọc, Gói Sáng tạo, Add-on; Creator: gói tháng, Add-on. Gói Personal cũ và gói Creator mua một
        // lần không tạo mới.
        if (audience == PlanAudience.Creator && planType == PlanType.CreatorPack)
        {
            throw new BadRequestException(CreatorPackRetiredMessage);
        }

        var allowed = audience == PlanAudience.User
            ? planType is PlanType.Reading or PlanType.Creative or PlanType.AddOn
            : planType is PlanType.CreatorMonthly or PlanType.AddOn;
        if (!allowed)
        {
            throw new BadRequestException("Loại gói không phù hợp với đối tượng của gói.");
        }

        ValidatePriceAndCredits(request.PriceVnd, request.AiCredits, request.SubmitCredits);
        EnsureFieldsBelongToType(planType, audience, request.AddOnBenefits, request.SubmitCredits);
        var isCyclePlan = IsCyclePlan(planType);
        if (isCyclePlan && request.Benefits == null)
        {
            throw new BadRequestException("Gói Đọc và Gói Sáng tạo phải có quyền lợi.");
        }

        var submitCredits = SellsSubmitCredits(planType) ? request.SubmitCredits : 0;
        var addOn = planType == PlanType.AddOn ? request.AddOnBenefits ?? new AddOnBenefitsDto() : null;
        EnsureSellsSomething(planType, request.AiCredits, submitCredits, addOn);
        EnsureParentAddOnHasNoSubmitCredits(planType, audience, submitCredits);

        var plan = new SubscriptionPlan
        {
            Name = name,
            Audience = audience,
            PlanType = planType,
            PriceVnd = request.PriceVnd,
            AiCredits = request.AiCredits,
            SubmitCredits = submitCredits,
            IsActive = request.IsActive
        };
        if (isCyclePlan)
        {
            ApplyBenefits(plan, request.Benefits!);
        }

        if (addOn != null)
        {
            ApplyAddOnBenefits(plan, addOn);
        }

        plan.MaxQuantity = request.MaxQuantity ?? 1;
        plan.QuantityDiscounts = PlanRules.WriteDiscounts(ToTiers(request.QuantityDiscounts) ?? []);
        EnsureQuantityRules(plan);

        await EnsureUniqueNameAsync(name, exceptPlanId: null, cancellationToken);
        await _unitOfWork.Repository<SubscriptionPlan>().AddAsync(plan, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        await _auditLogWriter.LogAsync(
            adminUserId, "SubscriptionPlanCreated", nameof(SubscriptionPlan), plan.Id, null, AuditState(plan), cancellationToken);

        return MapToAdminDto(plan);
    }

    /// <summary>Gói tháng của phụ huynh: loại duy nhất có quyền lợi (Benefits).</summary>
    private static bool IsCyclePlan(PlanType planType) => planType is PlanType.Reading or PlanType.Creative;

    /// <summary>Loại gói có bán lượt gửi duyệt: các gói của Creator. Gói bổ sung cũ của phụ huynh vẫn giữ số lượt để đọc giao dịch cũ.</summary>
    private static bool SellsSubmitCredits(PlanType planType) =>
        planType is PlanType.CreatorMonthly or PlanType.CreatorPack or PlanType.AddOn;

    /// <summary>Chốt quyền lợi lúc tạo giao dịch để sửa gói sau đó không ảnh hưởng người đã mua.</summary>
    private static void SnapshotBenefits(PaymentTransaction transaction, SubscriptionPlan plan, int quantity)
    {
        if (IsCyclePlan(plan.PlanType))
        {
            transaction.BenefitsSnapshotted = true;
            transaction.MaxChildProfiles = plan.MaxChildProfiles;
            transaction.CanCopyRoadmapTemplates = plan.CanCopyRoadmapTemplates;
            transaction.ReadAloudPerMonth = plan.ReadAloudPerMonth;
            transaction.WritingAssistPerDay = plan.WritingAssistPerDay;
        }
        else if (plan.PlanType == PlanType.AddOn)
        {
            transaction.AddOnChildProfiles = plan.AddOnChildProfiles * quantity;
            transaction.AddOnLibraryStories = plan.AddOnLibraryStories * quantity;
            transaction.AddOnWritingAssistPerDay = plan.AddOnWritingAssistPerDay * quantity;
        }
    }

    private static string ValidatePlanName(string? value)
    {
        var name = value?.Trim() ?? string.Empty;
        if (name.Length == 0 || name.Length > 150)
        {
            throw new BadRequestException("Tên gói phải có từ 1 đến 150 ký tự.");
        }

        return name;
    }

    private static void ValidatePriceAndCredits(int priceVnd, int aiCredits, int? submitCredits)
    {
        if (priceVnd <= 0)
        {
            throw new BadRequestException("Giá gói phải lớn hơn 0.");
        }

        if (priceVnd > MaxPriceVnd)
        {
            throw new BadRequestException("Giá gói không được vượt quá 100.000.000đ.");
        }

        if (aiCredits < 0 || submitCredits < 0)
        {
            throw new BadRequestException("Số lượt không được âm.");
        }

        if (aiCredits > MaxCredits || submitCredits > MaxCredits)
        {
            throw new BadRequestException("Số lượt không được vượt quá 100.000.");
        }
    }

    // Mức trần chặn lỗi gõ nhầm (spec R2–R5).
    private const int MaxPriceVnd = 100_000_000;
    private const int MaxCredits = 100_000;
    private const int MaxChildProfilesCap = 20;
    private const int MaxMonthlyCountCap = 10_000;
    private const int MaxWritingAssistPerDayCap = 1_000;
    private const int MaxAddOnChildProfiles = 10;
    private const int MaxQuantityCap = 100;
    private const int MaxDiscountTiers = 5;
    private const int MaxDiscountPercent = 50;

    private static string PlanTypeLabel(PlanType planType) => planType switch
    {
        PlanType.Reading => "Gói Đọc",
        PlanType.Creative => "Gói Sáng tạo",
        PlanType.AddOn => "Gói bổ sung",
        PlanType.CreatorPack => "Gói nhà sáng tạo",
        PlanType.CreatorMonthly => "Gói tháng nhà sáng tạo",
        _ => "Gói cũ"
    };

    /// <summary>R8: trường mới không thuộc loại gói thì từ chối. Benefits gửi kèm Add-on/Creator vẫn bị bỏ qua như cũ.</summary>
    private static void EnsureFieldsBelongToType(
        PlanType planType, PlanAudience audience, AddOnBenefitsDto? addOn, int? submitCredits)
    {
        if (addOn != null && planType != PlanType.AddOn)
        {
            throw new BadRequestException($"{PlanTypeLabel(planType)} không có trường AddOnBenefits.");
        }

        if (audience == PlanAudience.Creator && addOn != null
            && (addOn.ChildProfiles != 0 || addOn.LibraryStories != 0 || addOn.WritingAssistPerDay != 0))
        {
            throw new BadRequestException("Gói bổ sung của nhà sáng tạo chỉ có lượt AI và lượt gửi duyệt.");
        }

        if (submitCredits > 0 && !SellsSubmitCredits(planType))
        {
            throw new BadRequestException($"{PlanTypeLabel(planType)} không có trường SubmitCredits.");
        }
    }

    /// <summary>Phụ huynh không còn gửi truyện lên thư viện nên lượt gửi duyệt bán cho họ là vô dụng; kiểm trên giá trị cuối của gói.</summary>
    private static void EnsureParentAddOnHasNoSubmitCredits(PlanType planType, PlanAudience audience, int submitCredits)
    {
        if (planType == PlanType.AddOn && audience == PlanAudience.User && submitCredits > 0)
        {
            throw new BadRequestException(ParentSubmitRetiredMessage);
        }
    }

    /// <summary>R5–R7 trên giá trị cuối cùng của gói.</summary>
    private static void EnsureSellsSomething(PlanType planType, int aiCredits, int submitCredits, AddOnBenefitsDto? addOn)
    {
        if (planType == PlanType.AddOn && addOn != null)
        {
            if (addOn.ChildProfiles < 0 || addOn.LibraryStories < 0 || addOn.WritingAssistPerDay < 0)
            {
                throw new BadRequestException("Số lần trong quyền lợi không được âm.");
            }

            if (addOn.ChildProfiles > MaxAddOnChildProfiles || addOn.LibraryStories > MaxMonthlyCountCap
                || addOn.WritingAssistPerDay > MaxWritingAssistPerDayCap)
            {
                throw new BadRequestException("Quyền lợi cộng thêm vượt giới hạn cho phép.");
            }

            if (aiCredits + submitCredits + addOn.ChildProfiles + addOn.LibraryStories + addOn.WritingAssistPerDay <= 0)
            {
                throw new BadRequestException("Gói bổ sung phải cộng thêm ít nhất một quyền lợi.");
            }
        }

        if (planType is PlanType.CreatorPack or PlanType.CreatorMonthly && aiCredits + submitCredits <= 0)
        {
            throw new BadRequestException("Gói nhà sáng tạo phải có lượt AI hoặc lượt gửi duyệt.");
        }
    }

    private static List<PlanRules.QuantityDiscount>? ToTiers(List<QuantityDiscountDto>? tiers) =>
        tiers?.Select(tier => new PlanRules.QuantityDiscount(tier?.MinQuantity ?? 0, tier?.DiscountPercent ?? 0)).ToList();

    private static List<QuantityDiscountDto> QuantityDiscountsOf(SubscriptionPlan plan) =>
        PlanRules.ReadDiscounts(plan.QuantityDiscounts)
            .Select(tier => new QuantityDiscountDto { MinQuantity = tier.MinQuantity, DiscountPercent = tier.DiscountPercent })
            .ToList();

    /// <summary>
    /// Quy tắc mua nhiều, kiểm trên giá trị cuối cùng của gói (spec 2026-12-25-addon-quantity-discount, mục 5.3;
    /// lượt gửi duyệt: spec 2026-12-26-parent-submit-addon, mục 4.5).
    /// </summary>
    private static void EnsureQuantityRules(SubscriptionPlan plan)
    {
        var tiers = PlanRules.ReadDiscounts(plan.QuantityDiscounts);
        if (plan.MaxQuantity is < 1 or > MaxQuantityCap)
        {
            throw new BadRequestException($"Số lượng tối đa phải từ 1 đến {MaxQuantityCap}.");
        }

        var sellsOneKind = plan.PlanType == PlanType.AddOn && plan.Audience == PlanAudience.User
            && plan.AddOnChildProfiles == 0 && plan.AddOnWritingAssistPerDay == 0
            && new[] { plan.AiCredits, plan.AddOnLibraryStories, plan.SubmitCredits }.Count(credits => credits > 0) == 1;
        if (!sellsOneKind && (plan.MaxQuantity > 1 || tiers.Count > 0))
        {
            throw new BadRequestException(
                "Chỉ Gói bổ sung của phụ huynh bán một loại lượt (truyện AI, lượt đọc hoặc lượt gửi duyệt) mới cho mua nhiều.");
        }

        if (tiers.Count > MaxDiscountTiers)
        {
            throw new BadRequestException($"Gói chỉ có tối đa {MaxDiscountTiers} bậc giảm giá.");
        }

        if (tiers.Any(tier => tier.MinQuantity < 2 || tier.MinQuantity > plan.MaxQuantity))
        {
            throw new BadRequestException("Số lượng của bậc giảm phải từ 2 đến số lượng tối đa.");
        }

        if (tiers.Any(tier => tier.DiscountPercent is < 1 or > MaxDiscountPercent))
        {
            throw new BadRequestException($"Mức giảm phải từ 1% đến {MaxDiscountPercent}%.");
        }

        if (tiers.Zip(tiers.Skip(1)).Any(pair =>
                pair.Second.MinQuantity <= pair.First.MinQuantity || pair.Second.DiscountPercent <= pair.First.DiscountPercent))
        {
            throw new BadRequestException("Bậc sau phải có số lượng và mức giảm lớn hơn bậc trước.");
        }

        long previous = 0;
        for (var quantity = 1; quantity <= plan.MaxQuantity; quantity++)
        {
            var total = PlanRules.TotalPrice(plan.PriceVnd, quantity, PlanRules.DiscountPercentFor(tiers, quantity));
            if (total < previous)
            {
                throw new BadRequestException($"Mức giảm này làm mua {quantity} rẻ hơn mua {quantity - 1}.");
            }

            previous = total;
        }

        if (previous > MaxPriceVnd)
        {
            throw new BadRequestException("Tổng tiền một lần mua không được vượt quá 100.000.000đ.");
        }

        if ((long)plan.AiCredits * plan.MaxQuantity > MaxCredits
            || (long)plan.SubmitCredits * plan.MaxQuantity > MaxCredits
            || (long)plan.AddOnLibraryStories * plan.MaxQuantity > MaxMonthlyCountCap)
        {
            throw new BadRequestException("Tổng số lượt một lần mua vượt giới hạn cho phép.");
        }
    }

    private async Task EnsureUniqueNameAsync(string name, int? exceptPlanId, CancellationToken cancellationToken)
    {
        var lowered = name.ToLower();
        if (await _unitOfWork.Repository<SubscriptionPlan>().ExistsAsync(
                item => item.Name.ToLower() == lowered && (exceptPlanId == null || item.Id != exceptPlanId),
                cancellationToken))
        {
            throw new ConflictException("Tên gói đã tồn tại.");
        }
    }

    private static void ApplyAddOnBenefits(SubscriptionPlan plan, AddOnBenefitsDto addOn)
    {
        plan.AddOnChildProfiles = addOn.ChildProfiles;
        plan.AddOnLibraryStories = addOn.LibraryStories;
        plan.AddOnWritingAssistPerDay = addOn.WritingAssistPerDay;
    }

    private static AddOnBenefitsDto? AddOnBenefitsOf(SubscriptionPlan plan) => plan.PlanType == PlanType.AddOn
        ? new AddOnBenefitsDto
        {
            ChildProfiles = plan.AddOnChildProfiles,
            LibraryStories = plan.AddOnLibraryStories,
            WritingAssistPerDay = plan.AddOnWritingAssistPerDay
        }
        : null;

    private static void ApplyBenefits(SubscriptionPlan plan, PlanBenefitsInputDto benefits)
    {
        if (benefits.MaxChildProfiles < 1)
        {
            throw new BadRequestException("Gói phải cho phép ít nhất 1 hồ sơ trẻ.");
        }

        if (benefits.WeeklyNewLibraryStories < 0 || benefits.ReadAloudPerMonth < 0 || benefits.WritingAssistPerDay < 0)
        {
            throw new BadRequestException("Số lần trong quyền lợi không được âm.");
        }

        if (benefits.MaxChildProfiles > MaxChildProfilesCap || benefits.WeeklyNewLibraryStories > MaxMonthlyCountCap
            || benefits.ReadAloudPerMonth > MaxMonthlyCountCap || benefits.WritingAssistPerDay > MaxWritingAssistPerDayCap)
        {
            throw new BadRequestException("Quyền lợi vượt giới hạn cho phép.");
        }

        plan.MaxChildProfiles = benefits.MaxChildProfiles;
        plan.WeeklyNewLibraryStories = benefits.WeeklyNewLibraryStories;
        plan.CanCopyRoadmapTemplates = benefits.CanCopyRoadmapTemplates;
        plan.ReadAloudPerMonth = benefits.ReadAloudPerMonth;
        plan.WritingAssistPerDay = benefits.WritingAssistPerDay;
    }

    private static PlanBenefitsInputDto? BenefitsOf(SubscriptionPlan plan) => IsCyclePlan(plan.PlanType)
        ? new PlanBenefitsInputDto
        {
            MaxChildProfiles = plan.MaxChildProfiles,
            WeeklyNewLibraryStories = plan.WeeklyNewLibraryStories,
            CanCopyRoadmapTemplates = plan.CanCopyRoadmapTemplates,
            ReadAloudPerMonth = plan.ReadAloudPerMonth,
            WritingAssistPerDay = plan.WritingAssistPerDay
        }
        : null;

    private static object AuditState(SubscriptionPlan plan) => new
    {
        plan.Name, Audience = plan.Audience.ToString(), PlanType = plan.PlanType.ToString(), plan.PriceVnd, plan.AiCredits,
        plan.SubmitCredits, plan.IsActive, plan.MaxChildProfiles, plan.WeeklyNewLibraryStories,
        plan.CanCopyRoadmapTemplates, plan.ReadAloudPerMonth, plan.WritingAssistPerDay,
        plan.AddOnChildProfiles, plan.AddOnLibraryStories, plan.AddOnWritingAssistPerDay,
        plan.MaxQuantity, QuantityDiscounts = PlanRules.ReadDiscounts(plan.QuantityDiscounts)
    };

    public async Task<AdminSubscriptionPlanDto> UpdatePlanAsync(
        int adminUserId, int planId, UpdateSubscriptionPlanRequestDto request, CancellationToken cancellationToken = default)
    {
        await _accessPolicy.EnsureAsync(adminUserId, Permissions.Admin.PaymentManage, deniedMessage: "Chỉ quản trị viên đang hoạt động mới thực hiện được thao tác này.", cancellationToken: cancellationToken);
        var repo = _unitOfWork.Repository<SubscriptionPlan>();
        var plan = await repo.FirstOrDefaultAsync(item => item.Id == planId, cancellationToken: cancellationToken)
                   ?? throw new NotFoundException("Gói Subscription", planId);

        var name = ValidatePlanName(request.Name);
        ValidatePriceAndCredits(request.PriceVnd, request.AiCredits, request.SubmitCredits);

        if (plan.PlanType == PlanType.Legacy && request.IsActive)
        {
            throw new BadRequestException("Gói Personal cũ đã ngừng bán và không thể mở bán lại.");
        }

        if (plan.PlanType == PlanType.CreatorPack && request.IsActive)
        {
            throw new BadRequestException(CreatorPackRetiredMessage);
        }

        EnsureFieldsBelongToType(plan.PlanType, plan.Audience, request.AddOnBenefits, request.SubmitCredits);
        var submitCredits = SellsSubmitCredits(plan.PlanType)
            ? request.SubmitCredits ?? plan.SubmitCredits
            : plan.SubmitCredits;
        var addOn = plan.PlanType == PlanType.AddOn ? request.AddOnBenefits ?? AddOnBenefitsOf(plan) : null;
        // Kiểm tra trên giá trị cuối (sau khi trộn với giá trị đang có) trước khi ghi gì vào gói.
        EnsureSellsSomething(plan.PlanType, request.AiCredits, submitCredits, addOn);
        EnsureParentAddOnHasNoSubmitCredits(plan.PlanType, plan.Audience, submitCredits);
        if (request.Benefits != null && IsCyclePlan(plan.PlanType))
        {
            ApplyBenefits(new SubscriptionPlan(), request.Benefits);
        }

        var maxQuantity = request.MaxQuantity ?? plan.MaxQuantity;
        var quantityDiscounts = request.QuantityDiscounts == null
            ? plan.QuantityDiscounts
            : PlanRules.WriteDiscounts(ToTiers(request.QuantityDiscounts)!);
        EnsureQuantityRules(new SubscriptionPlan
        {
            PlanType = plan.PlanType, Audience = plan.Audience, PriceVnd = request.PriceVnd, AiCredits = request.AiCredits,
            SubmitCredits = submitCredits, AddOnChildProfiles = addOn?.ChildProfiles ?? 0, AddOnLibraryStories = addOn?.LibraryStories ?? 0,
            AddOnWritingAssistPerDay = addOn?.WritingAssistPerDay ?? 0,
            MaxQuantity = maxQuantity, QuantityDiscounts = quantityDiscounts
        });

        await EnsureUniqueNameAsync(name, plan.Id, cancellationToken);

        // Giao dịch đã tạo giữ Amount và quyền lợi chốt lúc tạo, nên thay đổi chỉ áp dụng cho giao dịch tạo sau đó.
        var beforeState = AuditState(plan);
        if (request.Benefits != null && IsCyclePlan(plan.PlanType))
        {
            ApplyBenefits(plan, request.Benefits);
        }

        if (addOn != null)
        {
            ApplyAddOnBenefits(plan, addOn);
        }

        plan.Name = name;
        plan.PriceVnd = request.PriceVnd;
        plan.AiCredits = request.AiCredits;
        plan.SubmitCredits = submitCredits;
        plan.MaxQuantity = maxQuantity;
        plan.QuantityDiscounts = quantityDiscounts;
        plan.IsActive = request.IsActive;
        plan.UpdatedAt = DateTime.UtcNow;
        repo.Update(plan);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        await _auditLogWriter.LogAsync(
            adminUserId, "SubscriptionPlanUpdated", nameof(SubscriptionPlan), plan.Id,
            beforeState, AuditState(plan), cancellationToken);

        return MapToAdminDto(plan);
    }

    public async Task<PaymentTransactionDto> MarkPaidManuallyAsync(
        int adminUserId, int transactionId, CancellationToken cancellationToken = default)
    {
        await _accessPolicy.EnsureAsync(adminUserId, Permissions.Admin.PaymentManage, deniedMessage: "Chỉ quản trị viên đang hoạt động mới thực hiện được thao tác này.", cancellationToken: cancellationToken);
        var transaction = await _unitOfWork.Repository<PaymentTransaction>().GetByIdAsync(transactionId, cancellationToken)
                           ?? throw new NotFoundException("Giao dịch thanh toán", transactionId);
        if (transaction.Status == PaymentStatus.Paid)
        {
            throw new ConflictException("Giao dịch đã ở trạng thái Paid.");
        }

        var beforeState = new { status = transaction.Status.ToString() };
        transaction.Status = PaymentStatus.Paid;
        transaction.PaidAt = DateTime.UtcNow;
        _unitOfWork.Repository<PaymentTransaction>().Update(transaction);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        await _auditLogWriter.LogAsync(
            adminUserId, "PaymentMarkedPaidManually", nameof(PaymentTransaction), transaction.Id,
            beforeState, new { status = transaction.Status.ToString() }, cancellationToken);

        // Áp gói trước khi báo: trang của người mua tải lại lượt ngay khi nhận thông báo.
        var plan = await ApplyPlanSafelyAsync(transaction, actorUserId: adminUserId, cancellationToken);
        await _notificationService.CreateAsync(
            transaction.PayerUserId, NotificationType.PaymentConfirmed,
            JsonSerializer.Serialize(new { transactionId = transaction.Id }), cancellationToken);

        return MapToDto(transaction, plan, DateTime.UtcNow);
    }

    /// <summary>
    /// Fetches the transaction's plan and applies it (subscription cycle and/or AI credits, by plan type),
    /// with the transaction already committed as Paid. A missing plan or a failure from
    /// <see cref="ISubscriptionService.ApplyPaidTransactionAsync"/> (e.g. transient error) is recorded as an
    /// audit log entry for an operator to act on rather than propagated — SePay will not retry a transaction
    /// it already saw succeed, and a manual mark-paid refuses an already-Paid transaction, so failing this
    /// step must never roll back or fail the surrounding payment-confirmation flow.
    /// </summary>
    private async Task<SubscriptionPlan?> ApplyPlanSafelyAsync(
        PaymentTransaction transaction, int? actorUserId, CancellationToken cancellationToken)
    {
        var plan = await _unitOfWork.Repository<SubscriptionPlan>().FirstOrDefaultAsync(
            item => item.Id == transaction.PlanId, cancellationToken: cancellationToken);
        if (plan == null)
        {
            await _auditLogWriter.LogAsync(
                actorUserId, "PaymentCreditFailed", nameof(PaymentTransaction), transaction.Id,
                null, new { reason = "SubscriptionPlanNotFound", planId = transaction.PlanId }, cancellationToken);
            return null;
        }

        try
        {
            await _subscriptionService.ApplyPaidTransactionAsync(transaction, plan, DateTime.UtcNow, cancellationToken);
        }
        catch (Exception ex)
        {
            await _auditLogWriter.LogAsync(
                actorUserId, "PaymentCreditFailed", nameof(PaymentTransaction), transaction.Id,
                null,
                new
                {
                    reason = "ApplyPlanThrew",
                    planId = plan.Id,
                    planType = plan.PlanType.ToString(),
                    aiCredits = plan.AiCredits,
                    error = ex.Message
                },
                cancellationToken);
        }

        return plan;
    }

    private async Task<Dictionary<int, SubscriptionPlan>> GetPlansAsync(CancellationToken cancellationToken) =>
        (await _unitOfWork.Repository<SubscriptionPlan>().GetAllAsync(cancellationToken))
        .ToDictionary(plan => plan.Id);

    private async Task<Dictionary<int, PlanType>> GetPlanTypesAsync(CancellationToken cancellationToken) =>
        (await GetPlansAsync(cancellationToken)).ToDictionary(pair => pair.Key, pair => pair.Value.PlanType);

    private static AdminSubscriptionPlanDto MapToAdminDto(SubscriptionPlan plan) => new()
    {
        Id = plan.Id,
        Name = plan.Name,
        PlanType = plan.PlanType.ToString(),
        Audience = plan.Audience.ToString(),
        PriceVnd = plan.PriceVnd,
        AiCredits = plan.AiCredits,
        SubmitCredits = plan.SubmitCredits,
        IsActive = plan.IsActive,
        Benefits = BenefitsOf(plan),
        AddOnBenefits = AddOnBenefitsOf(plan),
        MaxQuantity = plan.MaxQuantity,
        QuantityDiscounts = QuantityDiscountsOf(plan)
    };

    /// <summary>Phụ huynh mua gói phụ huynh, Content Creator mua gói của Creator; vai trò khác không mua gói.</summary>
    private static PlanAudience? AudienceOf(UserAccount? user) => user?.Role switch
    {
        UserRole.User => PlanAudience.User,
        UserRole.ContentCreator => PlanAudience.Creator,
        _ => null
    };

    /// <summary>Nhóm giao dịch chờ: mỗi nhóm chỉ có một giao dịch Pending còn hạn cho mỗi tài khoản.</summary>
    private static PlanType PendingGroupOf(PlanType planType) =>
        PlanRules.IsMonthly(planType) ? PlanType.Reading : planType;

    /// <summary>
    /// Dạng Admin của một giao dịch: giữ đúng trạng thái và QR đang lưu (không tự đổi Pending quá hạn thành
    /// Expired) để Admin thấy trạng thái thật trước khi xác nhận tay, kèm thông tin người mua.
    /// </summary>
    internal static AdminPaymentTransactionDto MapToAdminDto(
        PaymentTransaction transaction, SubscriptionPlan? plan, UserAccount? payer) => new()
    {
        Id = transaction.Id,
        PlanId = transaction.PlanId,
        PlanName = plan?.Name ?? string.Empty,
        PlanType = plan?.PlanType.ToString() ?? string.Empty,
        Amount = transaction.Amount,
        Quantity = transaction.Quantity,
        DiscountPercent = transaction.DiscountPercent,
        TransactionCode = transaction.TransactionCode,
        QrCodeUrl = transaction.QrCodeUrl,
        Status = transaction.Status.ToString(),
        CreatedAt = transaction.CreatedAt,
        ExpiresAt = transaction.ExpiresAt,
        PaidAt = transaction.PaidAt,
        SepayTransactionId = transaction.SepayTransactionId,
        PayerUserId = transaction.PayerUserId,
        PayerEmail = payer?.Email ?? string.Empty,
        PayerName = string.IsNullOrWhiteSpace(payer?.FullName) ? payer?.Username ?? string.Empty : payer.FullName
    };

    private static string GenerateTransactionCode() =>
        "SEPAY" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();

    private static PaymentTransactionDto MapToDto(PaymentTransaction transaction, SubscriptionPlan? plan, DateTime now)
    {
        // Pending đã quá hạn mà worker chưa quét được hiển thị là Expired; QR chỉ còn ý nghĩa khi Pending còn hạn.
        var isPending = transaction.Status == PaymentStatus.Pending;
        var isLive = isPending && transaction.ExpiresAt > now;
        var status = isPending && !isLive ? PaymentStatus.Expired : transaction.Status;

        return new PaymentTransactionDto
        {
            Id = transaction.Id,
            PlanId = transaction.PlanId,
            PlanName = plan?.Name ?? string.Empty,
            PlanType = plan?.PlanType.ToString() ?? string.Empty,
            Amount = transaction.Amount,
            Quantity = transaction.Quantity,
            DiscountPercent = transaction.DiscountPercent,
            TransactionCode = transaction.TransactionCode,
            QrCodeUrl = isLive ? transaction.QrCodeUrl : null,
            Status = status.ToString(),
            CreatedAt = transaction.CreatedAt,
            ExpiresAt = transaction.ExpiresAt,
            PaidAt = transaction.PaidAt,
            SepayTransactionId = transaction.SepayTransactionId
        };
    }
}
