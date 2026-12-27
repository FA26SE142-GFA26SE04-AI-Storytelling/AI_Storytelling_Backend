using StoryPlatform.Application.Features.PlanBenefits.DTOs;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using System.Text.Json;
using StoryPlatform.Application.Features.CreatorTiers.Interfaces;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.TokenQuota.DTOs;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AccessControl.Services;

namespace StoryPlatform.Application.Features.TokenQuota.Services;

/// <summary>
/// Sổ lượt AI (Luồng 2, 2d): mỗi lần cấp lượt là một lô trong credit_lots, lượt tính theo tài khoản phụ huynh.
/// Lô còn hạn = Remaining > 0 và (ExpiresAt null hoặc ExpiresAt > now); lô sắp hết hạn được dùng trước.
/// </summary>
public partial class TokenQuotaService : ITokenQuotaService
{
    private const string OutOfCreditsMessage =
        "Bạn đã hết lượt tạo truyện AI. Hãy mua thêm lượt hoặc chọn gói có truyện AI.";

    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditLogWriter? _auditLogWriter;
    private readonly IPlanSettingsProvider? _planSettings;
    private readonly IPlanBenefitService? _planBenefits;
    private readonly IPlanUsageService? _planUsage;
    private readonly ICreatorTierService? _creatorTiers;
    private readonly INotificationService? _notifications;

    /// <param name="auditLogWriter">Chỉ cần cho thao tác của Admin (<see cref="AdjustAsync"/>).</param>
    /// <param name="planSettings">Lượt dùng thử và hạn mức tháng Creator do Admin cấu hình; null thì dùng mặc định.</param>
    /// <param name="planBenefits">Quyền lợi hiển thị kèm lượt; null thì không trả quyền lợi.</param>
    /// <param name="creatorTiers">Xét cấp đối tác trước khi cấp hạn mức tháng; null thì dùng cấp đang lưu.</param>
    private readonly IAccessPolicy _accessPolicy;

    public TokenQuotaService(
        IUnitOfWork unitOfWork, IAuditLogWriter? auditLogWriter = null, IPlanSettingsProvider? planSettings = null,
        IPlanBenefitService? planBenefits = null, IPlanUsageService? planUsage = null,
        ICreatorTierService? creatorTiers = null, INotificationService? notifications = null,
        IAccessPolicy? accessPolicy = null)
    {
        _accessPolicy = accessPolicy ?? AccessPolicy.Default(unitOfWork);
        _notifications = notifications;
        _creatorTiers = creatorTiers;
        _planBenefits = planBenefits;
        _planUsage = planUsage;
        _unitOfWork = unitOfWork;
        _auditLogWriter = auditLogWriter;
        _planSettings = planSettings;
    }

    private async Task<PlanSettings> SettingsAsync(CancellationToken cancellationToken) =>
        _planSettings == null ? new PlanSettings() : await _planSettings.GetAsync(cancellationToken);

    public async Task EnsureWithinQuotaAsync(int childProfileId, CancellationToken cancellationToken = default)
    {
        // Ngoài lô dùng thử (cấp một lần), phương thức này không ghi gì: việc trừ lượt chỉ diễn ra ở
        // IncrementUsageAsync, trong transaction của nơi gọi.
        var child = await GetChildAsync(childProfileId, cancellationToken);
        await EnsureTrialGrantedAsync(child.OwnerUserId, cancellationToken);

        var lots = await GetUsableLotsAsync(child.OwnerUserId, DateTime.UtcNow, cancellationToken);
        if (lots.Sum(lot => lot.Remaining) <= 0)
        {
            throw new ConflictException(OutOfCreditsMessage);
        }
    }

    public async Task IncrementUsageAsync(int childProfileId, Story? story, CancellationToken cancellationToken = default)
    {
        var child = await GetChildAsync(childProfileId, cancellationToken);

        // Khoá theo tài khoản trước khi đọc lô để hai yêu cầu đồng thời không cùng tiêu một lượt.
        // Dùng chung không gian khoá với khoá truyện; trùng số chỉ gây chờ thừa.
        await _unitOfWork.AcquireTransactionLockAsync(child.OwnerUserId, cancellationToken);
        await HoldOneCreditAsync(child.OwnerUserId, story, OutOfCreditsMessage, cancellationToken);
    }

    public async Task<bool> HoldStoryCreditOnceAsync(int storyId, CancellationToken cancellationToken = default)
    {
        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(storyId, cancellationToken)
                    ?? throw new NotFoundException("Truyện", storyId);
        var userId = await PayerOfAsync(story, cancellationToken);

        await _unitOfWork.AcquireTransactionLockAsync(userId, cancellationToken);
        // Mỗi truyện chỉ tính 1 lượt: đang giữ (thao tác trước chưa xong) hoặc đã trừ thì thao tác này không tốn thêm.
        if (await _unitOfWork.Repository<CreditUsage>().ExistsAsync(
                usage => usage.StoryId == storyId && usage.Reason == CreditUsageReason.StoryRequest
                         && usage.RefundedAt == null,
                cancellationToken))
        {
            return false;
        }

        var paidByCreator = story.Scope == StoryScope.Creator;
        if (paidByCreator)
        {
            await EnsureCreatorMonthlyGrantedAsync(userId, DateTime.UtcNow, cancellationToken);
        }
        else
        {
            await EnsureTrialGrantedAsync(userId, cancellationToken);
        }

        await HoldOneCreditAsync(
            userId, story, paidByCreator ? CreatorOutOfAiCreditsMessage : OutOfCreditsMessage, cancellationToken);
        return true;
    }

    /// <summary>Tài khoản trả lượt cho truyện: phụ huynh sở hữu hồ sơ trẻ của truyện, còn lại là tác giả.</summary>
    private async Task<int> PayerOfAsync(Story story, CancellationToken cancellationToken) =>
        story.Scope == StoryScope.Parent && story.ChildProfileId.HasValue
            ? (await GetChildAsync(story.ChildProfileId.Value, cancellationToken)).OwnerUserId
            : story.AuthorUserId;

    public async Task<bool> HoldStoryCreditForRetryAsync(int storyId, CancellationToken cancellationToken = default, int? requestId = null)
    {
        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(storyId, cancellationToken)
                    ?? throw new NotFoundException("Truyện", storyId);
        var userId = await PayerOfAsync(story, cancellationToken);

        await _unitOfWork.AcquireTransactionLockAsync(userId, cancellationToken);
        // Truyện đang giữ lượt (lỗi chưa trả) hoặc đã được tính lượt: thử lại không tốn thêm.
        var alreadyCharged = await _unitOfWork.Repository<CreditUsage>().ExistsAsync(
            usage => usage.StoryId == storyId && usage.Reason == CreditUsageReason.StoryRequest
                     && usage.RefundedAt == null,
            cancellationToken);
        if (alreadyCharged)
        {
            // Lượt có ngân sách token: hệ thống lỗi liên tiếp hoặc hết ngân sách thì không thử lại miễn phí; lượt đã trừ vì bỏ dở
            // được đưa về đang giữ.
            await EnsureRetryAllowedAsync(storyId, cancellationToken);
            return false;
        }

        // Truyện chưa từng giữ lượt (tạo trước khi có giữ – trừ – trả): giữ nguyên hành vi cũ, không trừ.
        var everCharged = await _unitOfWork.Repository<CreditUsage>().ExistsAsync(
            usage => usage.StoryId == storyId && usage.Reason == CreditUsageReason.StoryRequest, cancellationToken);
        if (!everCharged)
        {
            return false;
        }

        var paidByCreator = story.Scope == StoryScope.Creator;
        if (paidByCreator)
        {
            await EnsureCreatorMonthlyGrantedAsync(userId, DateTime.UtcNow, cancellationToken);
        }

        var parentEventId = story.Scope == StoryScope.Parent
            ? await StoryGenerationEventAsync(storyId, cancellationToken, requestId)
            : null;
        await HoldOneCreditAsync(
            userId, story, paidByCreator ? CreatorOutOfAiCreditsMessage : OutOfCreditsMessage,
            cancellationToken, parentEventId, fallbackWhenEventClosed: true);
        return true;
    }

    public Task ReleaseStoryCreditAsync(int storyId, CancellationToken cancellationToken = default) =>
        ReleaseStoryCreditAsync(_unitOfWork, storyId, cancellationToken);

    /// <summary>
    /// AI sinh xong nội dung (truyện vào ContentReview): lượt đang giữ của truyện thành lượt đã trừ. Gọi lại không đổi gì;
    /// sinh lại trong cùng truyện không trừ thêm. Lưu cùng SaveChanges của nơi gọi.
    /// </summary>
    public static async Task ConsumeStoryCreditAsync(IUnitOfWork unitOfWork, int storyId, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        foreach (var usage in await FindHeldStoryUsagesAsync(unitOfWork, storyId, cancellationToken))
        {
            usage.ConsumedAt = now;
            usage.Settlement = CreditSettlement.Completed;
            usage.UpdatedAt = now;
            unitOfWork.Repository<CreditUsage>().Update(usage);
        }
    }

    /// <summary>
    /// Trả lượt đang giữ của truyện về đúng lô đã trừ (lỗi kỹ thuật, bị guardrail chặn, từ chối dàn ý). Lượt đã trừ chính
    /// thức không bị trả. Nơi gọi phải đang mở transaction: hàm khoá theo tài khoản như lúc giữ lượt rồi lưu.
    /// </summary>
    /// <param name="extendExpired">Lỗi không do người dùng: lô gốc đã hết hạn thì lượt trả lại dùng được thêm số ngày Admin cấu hình (AiRetry_RefundGraceDays).</param>
    public static async Task ReleaseStoryCreditAsync(
        IUnitOfWork unitOfWork, int storyId, CancellationToken cancellationToken, bool extendExpired = false) =>
        await RefundUsagesAsync(
            unitOfWork, await FindHeldStoryUsagesAsync(unitOfWork, storyId, cancellationToken), cancellationToken, extendExpired);

    private static bool IsExpired(CreditLot lot, DateTime now) => lot.ExpiresAt <= now;

    /// <summary>Chỉ gia hạn một lần; lượt của sự kiện chỉ dùng trong sự kiện nên không gia hạn.</summary>
    private static bool CanExtend(CreditLot lot) => lot.Source is not (CreditSource.RefundGrace or CreditSource.EventGrant);

    /// <summary>Trả các lượt đang giữ về đúng lô đã trừ rồi lưu; khoá theo tài khoản như lúc giữ lượt.</summary>
    private static async Task RefundUsagesAsync(
        IUnitOfWork unitOfWork, IReadOnlyList<CreditUsage> held, CancellationToken cancellationToken, bool extendExpired = false)
    {
        if (held.Count == 0)
        {
            return;
        }

        var now = DateTime.UtcNow;
        var lots = unitOfWork.Repository<CreditLot>();
        foreach (var userId in held.Select(usage => usage.UserId).Distinct())
        {
            await unitOfWork.AcquireTransactionLockAsync(userId, cancellationToken);
        }

        // Đọc lô sau khi có khoá và đọc thẳng CSDL: GetByIdAsync có thể trả bản cũ đang theo dõi, làm mất thay đổi của yêu cầu khác.
        // Mỗi lô chỉ đọc một lần vì các phép cộng tới cuối vòng lặp mới lưu.
        var lotsById = new Dictionary<int, CreditLot?>();
        foreach (var usage in held)
        {
            if (!lotsById.TryGetValue(usage.LotId, out var lot))
            {
                lot = await lots.FirstOrDefaultAsync(item => item.Id == usage.LotId, cancellationToken: cancellationToken);
                lotsById[usage.LotId] = lot;
            }

            if (lot != null && extendExpired && IsExpired(lot, now) && CanExtend(lot))
            {
                // Lô riêng thay vì gia hạn lô gốc: các lượt thừa đã hết hạn của lô gốc không được sống lại.
                var graceDays = await SettingAsync(unitOfWork, SystemSettingKeys.AiRetryRefundGraceDays, cancellationToken);
                await lots.AddAsync(new CreditLot
                {
                    UserId = lot.UserId, CreditType = lot.CreditType, Source = CreditSource.RefundGrace,
                    Total = usage.Amount, Remaining = usage.Amount, ExpiresAt = now.AddDays(graceDays)
                }, cancellationToken);
            }
            else if (lot != null)
            {
                // Lô đã hết hạn thì lượt trả về cũng hết hạn theo, như hoàn lượt gửi duyệt.
                lot.Remaining += usage.Amount;
                lot.UpdatedAt = now;
                lots.Update(lot);
            }

            usage.RefundedAt = now;
            usage.Settlement = CreditSettlement.Refunded;
            usage.UpdatedAt = now;
            unitOfWork.Repository<CreditUsage>().Update(usage);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> ReleaseStaleHoldsAsync(DateTime now, TimeSpan maxHoldAge, CancellationToken cancellationToken = default)
    {
        var cutoff = now - maxHoldAge;
        var storyIds = (await _unitOfWork.Repository<CreditUsage>().FindAsync(
                usage => usage.Reason == CreditUsageReason.StoryRequest && usage.StoryId != null
                         && usage.ConsumedAt == null && usage.RefundedAt == null && (usage.UpdatedAt ?? usage.CreatedAt) <= cutoff,
                cancellationToken: cancellationToken))
            .Select(usage => usage.StoryId!.Value)
            .Distinct()
            .OrderBy(id => id)
            .ToList();

        var released = 0;
        foreach (var storyId in storyIds)
        {
            await _unitOfWork.BeginTransactionAsync(cancellationToken);
            try
            {
                // Cùng khoá truyện với các luồng sinh truyện: không trả lượt khi một thao tác vừa bắt đầu.
                await _unitOfWork.AcquireTransactionLockAsync(storyId, cancellationToken);
                var held = await FindHeldStoryUsagesAsync(_unitOfWork, storyId, cancellationToken);
                var story = await _unitOfWork.Repository<Story>().GetByIdAsync(storyId, cancellationToken);
                if (held.Count == 0 || held.Any(usage => (usage.UpdatedAt ?? usage.CreatedAt) > cutoff)
                    || story is not null && (story.UpdatedAt ?? story.CreatedAt) > cutoff
                    || await IsStoryBusyAsync(storyId, cancellationToken))
                {
                    await _unitOfWork.RollbackTransactionAsync(cancellationToken);
                    continue;
                }

                // Lượt có ngân sách token: AI đã tạo được gì đó thì bị trừ hẳn thay vì trả (lượt cũ vẫn được trả như trước).
                await SettleStoryCreditAsync(_unitOfWork, storyId, held, cancellationToken);
                var refunded = held.Where(usage => usage.RefundedAt != null).ToList();
                foreach (var usage in held)
                {
                    if (_auditLogWriter != null)
                    {
                        if (usage.RefundedAt != null)
                        {
                            await _auditLogWriter.LogAsync(
                                null, "StoryCreditHoldReleased", nameof(CreditUsage), usage.Id,
                                new { storyId, userId = usage.UserId, lotId = usage.LotId, heldSince = usage.CreatedAt },
                                new { refundedAt = usage.RefundedAt, reason = "abandoned", maxHoldDays = maxHoldAge.TotalDays },
                                cancellationToken);
                        }
                        else
                        {
                            await _auditLogWriter.LogAsync(
                                null, "StoryCreditHoldSettled", nameof(CreditUsage), usage.Id,
                                new { storyId, userId = usage.UserId, lotId = usage.LotId, heldSince = usage.CreatedAt, tokenBudget = usage.TokenBudget },
                                new { consumedAt = usage.ConsumedAt, refunded = false, reason = "abandoned", maxHoldDays = maxHoldAge.TotalDays },
                                cancellationToken);
                        }
                    }
                }

                if (_notifications != null)
                {
                    foreach (var userId in refunded.Select(usage => usage.UserId).Distinct())
                    {
                        await _notifications.CreateAsync(
                            userId, NotificationType.StoryCreditReleased,
                            JsonSerializer.Serialize(new
                            {
                                storyId, title = story?.Title, credits = refunded.Where(usage => usage.UserId == userId).Sum(usage => usage.Amount),
                                reason = "abandoned"
                            }),
                            cancellationToken);
                    }
                }

                await _unitOfWork.CommitTransactionAsync(cancellationToken);
                released++;
            }
            catch
            {
                await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
                _unitOfWork.DiscardTrackedChanges();
                throw;
            }
        }

        return released;
    }

    /// <summary>Truyện còn việc đang chạy hoặc chờ người khác (kiểm duyệt, kiểm tra đầu vào): chưa phải bỏ dở.</summary>
    private async Task<bool> IsStoryBusyAsync(int storyId, CancellationToken cancellationToken) =>
        await _unitOfWork.Repository<StoryGenerationJob>().ExistsAsync(
            job => job.StoryId == storyId
                   && (job.Status == GenerationJobStatus.Pending || job.Status == GenerationJobStatus.Processing
                       || job.Status == GenerationJobStatus.WaitingForModeration),
            cancellationToken)
        || await _unitOfWork.Repository<StoryGenerationRequest>().ExistsAsync(
            request => request.StoryId == storyId
                       && (request.Status == GenerationInputStatus.PendingInput
                           || request.Status == GenerationInputStatus.CheckingInput),
            cancellationToken);

    /// <summary>
    /// Media của truyện viết tay lỗi hẳn: trả lượt đang giữ, trừ khi truyện còn job media hoặc gói khác đang chạy (một lượt
    /// cho cả truyện nên job còn lại vẫn dùng lượt đó). Nơi gọi phải đang mở transaction.
    /// </summary>
    public static async Task ReleaseStoryCreditIfIdleAsync(IUnitOfWork unitOfWork, int storyId, CancellationToken cancellationToken)
    {
        var busy = await unitOfWork.Repository<StoryGenerationJob>().ExistsAsync(
            job => job.StoryId == storyId
                   && (job.Operation == GenerationJobOperation.GenerateMediaPackage
                       || job.Operation == GenerationJobOperation.BuildParentPackage
                       || job.Operation == GenerationJobOperation.CheckParentPackage)
                   && (job.Status == GenerationJobStatus.Pending || job.Status == GenerationJobStatus.Processing),
            cancellationToken);
        if (!busy)
        {
            await ReleaseStoryCreditAsync(unitOfWork, storyId, cancellationToken);
        }
    }

    private static async Task<IReadOnlyList<CreditUsage>> FindHeldStoryUsagesAsync(
        IUnitOfWork unitOfWork, int storyId, CancellationToken cancellationToken) =>
        await unitOfWork.Repository<CreditUsage>().FindAsync(
            usage => usage.StoryId == storyId && usage.Reason == CreditUsageReason.StoryRequest
                     && usage.ConsumedAt == null && usage.RefundedAt == null,
            cancellationToken: cancellationToken);

    /// <summary>Giữ 1 lượt: trừ khỏi lô sắp hết hạn nhất và ghi dòng lịch sử gắn với truyện. Nơi gọi đã khoá tài khoản.</summary>
    private async Task HoldOneCreditAsync(
        int userId, Story? story, string outOfCreditsMessage, CancellationToken cancellationToken,
        int? eventId = null, bool fallbackWhenEventClosed = false)
    {
        var now = DateTime.UtcNow;
        var lots = await GetStoryLotsAsync(userId, story, CreditType.AI, eventId, cancellationToken,
            fallbackWhenEventClosed: fallbackWhenEventClosed);
        var lot = OrderForUse(lots, preferEventGrants: eventId.HasValue).FirstOrDefault()
                  ?? throw new ConflictException(outOfCreditsMessage);

        lot.Remaining -= 1;
        lot.UpdatedAt = now;
        _unitOfWork.Repository<CreditLot>().Update(lot);
        // Ngân sách token chụp lúc giữ lượt: Admin đổi cấu hình sau đó không ảnh hưởng lượt này.
        // Truyện viết tay / có sẵn không gọi LLM theo luồng tạo truyện AI nên không có ngân sách.
        int? tokenBudget = story is { Source: StorySource.Manual }
            ? null
            : (await SettingsAsync(cancellationToken)).AiTokenBudgetPerCredit;
        await _unitOfWork.Repository<CreditUsage>().AddAsync(
            new CreditUsage
            {
                UserId = lot.UserId,
                LotId = lot.Id,
                Amount = 1,
                Reason = CreditUsageReason.StoryRequest,
                StoryId = story is { Id: > 0 } ? story.Id : null,
                Story = story,
                TokenBudget = tokenBudget
            },
            cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    public async Task<TokenQuotaStatusDto> GetStatusForChildAsync(
        int requestingUserId, int childProfileId, CancellationToken cancellationToken = default)
    {
        var child = await GetChildAsync(childProfileId, cancellationToken);

        var requester = await _unitOfWork.Repository<UserAccount>().GetByIdAsync(requestingUserId, cancellationToken);
        var isAdministrator = requester?.Role == UserRole.Administrator
                              && await CanManageQuotaAsync(requestingUserId, cancellationToken);
        if (!isAdministrator && (child.IsDeleted || child.Status == ChildProfileStatus.Deleted || child.OwnerUserId != requestingUserId))
        {
            throw new ForbiddenException("Bạn không có quyền xem quota của hồ sơ trẻ này.");
        }

        // Lượt tính theo tài khoản chủ hồ sơ; giữ dạng DTO cũ cho màn Trang chủ và Studio.
        var quota = await GetMyQuotaAsync(child.OwnerUserId, cancellationToken);
        return new TokenQuotaStatusDto
        {
            IsUnlimited = false,
            Scope = "Personal",
            QuotaLimit = quota.TotalRemaining,
            QuotaUsed = 0,
            Remaining = quota.TotalRemaining,
            PeriodStart = quota.Plan == null ? null : DateOnly.FromDateTime(quota.Plan.StartAt),
            PeriodEnd = quota.Plan == null ? null : DateOnly.FromDateTime(quota.Plan.EndAt)
        };
    }

    public async Task<MyQuotaDto> GetMyQuotaAsync(int userId, CancellationToken cancellationToken = default)
    {
        await EnsureTrialGrantedAsync(userId, cancellationToken);
        return await BuildQuotaAsync(userId, cancellationToken);
    }

    public async Task<MyQuotaDto> GetQuotaForUserAsync(int userId, CancellationToken cancellationToken = default)
    {
        // Admin chỉ xem: không cấp lượt dùng thử thay cho phụ huynh.
        _ = await _unitOfWork.Repository<UserAccount>().GetByIdAsync(userId, cancellationToken)
            ?? throw new NotFoundException("Tài khoản", userId);
        return await BuildQuotaAsync(userId, cancellationToken);
    }

    /// <summary>Admin xem lượt của hồ sơ bất kỳ khi còn hoạt động và giữ quyền quota.manage.</summary>
    private async Task<bool> CanManageQuotaAsync(int userId, CancellationToken cancellationToken)
    {
        try
        {
            await _accessPolicy.EnsureAsync(userId, Permissions.Admin.QuotaManage, mode: AccessMode.Read,
                cancellationToken: cancellationToken);
            return true;
        }
        catch (ForbiddenException)
        {
            return false;
        }
    }

    public async Task<CreditAdjustmentDto> AdjustAsync(
        int adminUserId, AdjustCreditsRequestDto request, CancellationToken cancellationToken = default)
    {
        await _accessPolicy.EnsureAsync(adminUserId, Permissions.Admin.QuotaManage, deniedMessage: "Chỉ quản trị viên đang hoạt động mới thực hiện được thao tác này.", cancellationToken: cancellationToken);
        var reason = request.Reason?.Trim() ?? string.Empty;
        if (reason.Length == 0)
        {
            throw new BadRequestException("Cần ghi lý do điều chỉnh lượt.");
        }

        if (reason.Length > 500)
        {
            throw new BadRequestException("Lý do điều chỉnh không được quá 500 ký tự.");
        }

        if (request.Amount == 0)
        {
            throw new BadRequestException("Số lượt điều chỉnh phải khác 0.");
        }

        var users = _unitOfWork.Repository<UserAccount>();
        var user = await users.GetByIdAsync(request.UserId, cancellationToken)
                   ?? throw new NotFoundException("Tài khoản", request.UserId);
        if (user.Role != UserRole.User)
        {
            throw new BadRequestException("Chỉ điều chỉnh được lượt của tài khoản phụ huynh.");
        }

        var now = DateTime.UtcNow;
        var lotRepo = _unitOfWork.Repository<CreditLot>();
        CreditAdjustment adjustment;
        int before, after;

        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            // Cùng khoá với IncrementUsageAsync: trừ lượt và yêu cầu tạo truyện không cùng tiêu một lượt.
            await _unitOfWork.AcquireTransactionLockAsync(user.Id, cancellationToken);

            var lots = await GetUsableLotsAsync(user.Id, now, cancellationToken);
            before = lots.Sum(lot => lot.Remaining);

            if (request.Amount > 0)
            {
                await lotRepo.AddAsync(
                    new CreditLot
                    {
                        UserId = user.Id,
                        CreditType = CreditType.AI,
                        Source = CreditSource.AdminAdjust,
                        Total = request.Amount,
                        Remaining = request.Amount
                    },
                    cancellationToken);
            }
            else
            {
                var toDeduct = -request.Amount;
                if (toDeduct > before)
                {
                    throw new BadRequestException(
                        $"Không thể trừ {toDeduct} lượt: tài khoản chỉ còn {before} lượt.");
                }

                foreach (var lot in OrderForUse(lots))
                {
                    if (toDeduct == 0)
                    {
                        break;
                    }

                    var taken = Math.Min(lot.Remaining, toDeduct);
                    lot.Remaining -= taken;
                    lot.UpdatedAt = now;
                    lotRepo.Update(lot);
                    await RecordUsageAsync(lot, taken, CreditUsageReason.AdminDeduction, cancellationToken);
                    toDeduct -= taken;
                }
            }

            after = before + request.Amount;
            adjustment = new CreditAdjustment
            {
                UserId = user.Id,
                Amount = request.Amount,
                Reason = reason,
                AdminId = adminUserId
            };
            await _unitOfWork.Repository<CreditAdjustment>().AddAsync(adjustment, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(cancellationToken);
            _unitOfWork.DiscardTrackedChanges();
            throw;
        }

        if (_auditLogWriter != null)
        {
            await _auditLogWriter.LogAsync(
                adminUserId, "CreditAdjusted", nameof(CreditAdjustment), adjustment.Id,
                new { totalRemaining = before },
                new { totalRemaining = after, amount = request.Amount, reason, userId = user.Id },
                cancellationToken);
        }

        // Báo sau khi commit: máy phụ huynh tải lại ngay khi nhận tin nên phải thấy số lượt mới.
        if (_notifications != null)
        {
            await _notifications.CreateAsync(
                user.Id, NotificationType.CreditAdjusted,
                JsonSerializer.Serialize(new { amount = request.Amount, totalRemaining = after, reason }),
                cancellationToken);
        }

        var admin = await users.GetByIdAsync(adminUserId, cancellationToken);
        var dto = MapToDto(adjustment, admin);
        dto.TotalRemainingAfter = after;
        return dto;
    }

    public async Task<PagedResult<CreditAdjustmentDto>> ListAdjustmentsAsync(
        int? userId, int pageIndex, int pageSize, CancellationToken cancellationToken = default)
    {
        pageIndex = Math.Max(pageIndex, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var (items, totalCount) = await _unitOfWork.Repository<CreditAdjustment>().GetPagedAsync(
            pageIndex, pageSize,
            filter: item => userId == null || item.UserId == userId,
            orderBy: source => source.OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Id),
            includeProperties: "Admin",
            cancellationToken: cancellationToken);

        var users = _unitOfWork.Repository<UserAccount>();
        var result = new List<CreditAdjustmentDto>(items.Count);
        foreach (var item in items)
        {
            result.Add(MapToDto(item, item.Admin ?? await users.GetByIdAsync(item.AdminId, cancellationToken)));
        }

        return new PagedResult<CreditAdjustmentDto>(result, totalCount, pageIndex, pageSize);
    }

    private async Task<MyQuotaDto> BuildQuotaAsync(int userId, CancellationToken cancellationToken)
    {
        var quota = await BuildCreditsAsync(userId, cancellationToken);
        if (_planBenefits != null)
        {
            quota.Benefits = await _planBenefits.GetForUserAsync(userId, cancellationToken);
        }

        if (_planUsage != null)
        {
            var now = DateTime.UtcNow;
            quota.NewLibraryStoriesThisWeek = await _planUsage.CountNewLibraryStoriesThisWeekAsync(userId, now, cancellationToken);
            quota.WritingAssistsToday = await _planUsage.CountWritingAssistsTodayAsync(userId, now, cancellationToken);
            if (quota.Benefits is { } benefits)
            {
                quota.NewLibraryStoriesUsed = benefits.LibraryLimitRule switch
                {
                    PlanBenefitsDto.OpensRule => await _planUsage.CountLibraryOpensInPeriodAsync(
                        userId, benefits.NewLibraryStoriesPeriodStart, benefits.NewLibraryStoriesResetsAt, cancellationToken),
                    PlanBenefitsDto.ReadsRule => await _planUsage.CountLibraryReadsInPeriodAsync(
                        userId, benefits.NewLibraryStoriesPeriodStart, benefits.NewLibraryStoriesResetsAt, cancellationToken),
                    _ => await _planUsage.CountNewLibraryStoriesInPeriodAsync(
                        userId, benefits.NewLibraryStoriesPeriodStart, benefits.NewLibraryStoriesResetsAt, cancellationToken)
                };
            }
        }

        return quota;
    }

    private async Task<MyQuotaDto> BuildCreditsAsync(int userId, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var lots = await GetUsableLotsAsync(userId, now, cancellationToken);
        int Remaining(CreditSource source) => lots.Where(lot => lot.Source == source).Sum(lot => lot.Remaining);

        var addOnExpiresAt = lots.Where(lot => lot.Source == CreditSource.AddOn).Min(lot => lot.ExpiresAt);

        var (plan, nextPlan) = await GetCurrentAndNextPlanAsync(userId, now, cancellationToken);

        return new MyQuotaDto
        {
            Plan = plan,
            NextPlan = nextPlan,
            TrialCredits = Remaining(CreditSource.Trial),
            CycleCredits = Remaining(CreditSource.Cycle),
            AddOnCredits = Remaining(CreditSource.AddOn),
            AddOnCreditsExpiresAt = addOnExpiresAt is { } expiresAt ? DateTime.SpecifyKind(expiresAt, DateTimeKind.Utc) : null,
            OtherCredits = Remaining(CreditSource.Legacy) + Remaining(CreditSource.AdminAdjust) + Remaining(CreditSource.RefundGrace),
            TotalRemaining = lots.Sum(lot => lot.Remaining)
        };
    }

    /// <summary>Gói tháng đang dùng và gói đã trả tiền bắt đầu kế tiếp, dùng chung cho phụ huynh và Creator.</summary>
    private async Task<(QuotaPlanDto? Plan, QuotaPlanDto? NextPlan)> GetCurrentAndNextPlanAsync(
        int userId, DateTime now, CancellationToken cancellationToken)
    {
        var subscriptions = await _unitOfWork.Repository<UserSubscription>().FindAsync(
            item => item.UserId == userId
                    && (item.Status == SubscriptionStatus.Active || item.Status == SubscriptionStatus.Scheduled),
            includeProperties: "Plan", cancellationToken: cancellationToken);
        var current = subscriptions.FirstOrDefault(
            item => item.Status == SubscriptionStatus.Active && item.EndAt > now);
        var next = subscriptions
            .Where(item => item.Status == SubscriptionStatus.Scheduled && item.EndAt > now)
            .OrderBy(item => item.StartAt)
            .FirstOrDefault();
        return (MapPlan(current), MapPlan(next));
    }

    public async Task<bool> GrantAsync(
        int userId, CreditSource source, int amount, DateTime? expiresAt, int? paymentId,
        CreditType creditType = CreditType.AI, CancellationToken cancellationToken = default)
    {
        if (amount <= 0)
        {
            return false;
        }

        // Một giao dịch cấp tối đa một lô cho mỗi loại lượt (gói của Creator cấp cả lượt AI lẫn lượt gửi duyệt).
        var repo = _unitOfWork.Repository<CreditLot>();
        if (paymentId.HasValue
            && await repo.ExistsAsync(lot => lot.PaymentId == paymentId && lot.CreditType == creditType, cancellationToken))
        {
            return false;
        }

        await repo.AddAsync(
            new CreditLot
            {
                UserId = userId,
                CreditType = creditType,
                Source = source,
                Total = amount,
                Remaining = amount,
                ExpiresAt = expiresAt,
                PaymentId = paymentId
            },
            cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task<ChildProfile> GetChildAsync(int childProfileId, CancellationToken cancellationToken) =>
        await _unitOfWork.Repository<ChildProfile>().GetByIdAsync(childProfileId, cancellationToken)
        ?? throw new NotFoundException("Hồ sơ trẻ", childProfileId);

    private async Task<IReadOnlyList<CreditLot>> GetUsableLotsAsync(
        int userId, DateTime now, CancellationToken cancellationToken, CreditType creditType = CreditType.AI,
        bool includeEventGrants = false) =>
        await _unitOfWork.Repository<CreditLot>().FindAsync(
            lot => lot.UserId == userId
                   && lot.CreditType == creditType
                   && (includeEventGrants || lot.Source != CreditSource.EventGrant)
                   && lot.Remaining > 0
                   && (lot.ExpiresAt == null || lot.ExpiresAt > now),
            cancellationToken: cancellationToken);

    /// <summary>
    /// Lượt dùng thử (2h): cấp 1 lượt, một lần duy nhất, không hết hạn, khi tài khoản phụ huynh có hồ sơ trẻ
    /// Active đầu tiên. Cấp kiểu lười ở lần đầu hệ thống tính lượt cho tài khoản.
    /// </summary>
    private async Task EnsureTrialGrantedAsync(int userId, CancellationToken cancellationToken)
    {
        var user = await _unitOfWork.Repository<UserAccount>().GetByIdAsync(userId, cancellationToken);
        if (user?.Role != UserRole.User)
        {
            return;
        }

        var alreadyGranted = await _unitOfWork.Repository<CreditLot>().ExistsAsync(
            lot => lot.UserId == userId && lot.Source == CreditSource.Trial, cancellationToken);
        if (alreadyGranted)
        {
            return;
        }

        var hasActiveChild = await _unitOfWork.Repository<ChildProfile>().ExistsAsync(
            child => child.OwnerUserId == userId && child.Status == ChildProfileStatus.Active && !child.IsDeleted,
            cancellationToken);
        if (!hasActiveChild)
        {
            return;
        }

        await GrantAsync(userId, CreditSource.Trial, (await SettingsAsync(cancellationToken)).TrialAiCredits, expiresAt: null, paymentId: null, cancellationToken: cancellationToken);
    }

    /// <summary>Ghi một dòng lịch sử trừ lượt; nơi gọi lưu cùng lúc với thay đổi của lô.</summary>
    private async Task RecordUsageAsync(
        CreditLot lot, int amount, CreditUsageReason reason, CancellationToken cancellationToken) =>
        await _unitOfWork.Repository<CreditUsage>().AddAsync(
            new CreditUsage { UserId = lot.UserId, LotId = lot.Id, Amount = amount, Reason = reason },
            cancellationToken);

    /// <summary>Lô sắp hết hạn dùng trước; lô không hết hạn xếp cuối.</summary>
    private static IEnumerable<CreditLot> OrderForUse(IEnumerable<CreditLot> lots, bool preferEventGrants = false) =>
        lots.OrderBy(item => preferEventGrants && item.Source == CreditSource.EventGrant ? 0 : 1)
            .ThenBy(item => item.ExpiresAt ?? DateTime.MaxValue)
            .ThenBy(item => item.Id);

    private static CreditAdjustmentDto MapToDto(CreditAdjustment adjustment, UserAccount? admin) => new()
    {
        Id = adjustment.Id,
        UserId = adjustment.UserId,
        Amount = adjustment.Amount,
        Reason = adjustment.Reason,
        AdminId = adjustment.AdminId,
        AdminName = string.IsNullOrWhiteSpace(admin?.FullName) ? admin?.Username ?? string.Empty : admin.FullName,
        CreatedAt = adjustment.CreatedAt
    };

    private static QuotaPlanDto? MapPlan(UserSubscription? subscription) =>
        subscription == null
            ? null
            : new QuotaPlanDto
            {
                PlanType = subscription.Plan?.PlanType.ToString() ?? string.Empty,
                PlanName = subscription.Plan?.Name ?? string.Empty,
                StartAt = subscription.StartAt,
                EndAt = subscription.EndAt
            };
}
