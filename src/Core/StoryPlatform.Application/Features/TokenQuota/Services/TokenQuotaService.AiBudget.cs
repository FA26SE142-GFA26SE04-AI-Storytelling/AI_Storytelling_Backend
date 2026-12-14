using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Application.Features.TokenQuota.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.TokenQuota.Services;

/// <summary>
/// Ngân sách token mỗi lượt tạo truyện AI: mọi lần gọi LLM của truyện (kể cả lần lỗi) trừ vào ngân sách của lượt đang giữ.
/// Hết ngân sách thì chặn thử lại miễn phí; bỏ truyện chỉ được trả lượt khi đã dùng ít token.
/// Lượt có <see cref="CreditUsage.TokenBudget"/> = null (giữ trước khi có ngân sách) giữ đúng hành vi cũ.
/// </summary>
public partial class TokenQuotaService
{
    public const string TokenBudgetExhaustedCode = "AI_TOKEN_BUDGET_EXHAUSTED";
    public const string TokenBudgetNotApplicableCode = "AI_TOKEN_BUDGET_NOT_APPLICABLE";
    public const string GenerationInProgressCode = "AI_GENERATION_IN_PROGRESS";

    private const string TokenBudgetExhaustedMessage =
        "Truyện này đã dùng hết lượt AI cho lần tạo này. Hãy dùng thêm 1 lượt để tiếp tục thử lại.";
    private const string TokenBudgetNotApplicableMessage =
        "Truyện này không có lượt tạo truyện AI đang dùng nên không cần dùng thêm lượt.";
    private const string GenerationInProgressMessage =
        "AI đang tạo truyện này. Hãy chờ lần tạo hiện tại xong rồi thử lại.";

    /// <summary>Tổng token (input + output) đã ghi cho lượt <paramref name="creditUsageId"/>.</summary>
    public static async Task<long> GetUsedTokensAsync(IUnitOfWork unitOfWork, int creditUsageId, CancellationToken ct) =>
        (await unitOfWork.Repository<StoryAiTokenUsage>().FindAsync(
            row => row.CreditUsageId == creditUsageId, cancellationToken: ct))
        .Sum(row => (long)row.InputTokens + row.OutputTokens);

    /// <summary>Tỷ lệ token tối đa (%) để được trả lượt, cho các nơi chỉ có scope DI (finalizer). Không có cấu hình thì dùng mặc định.</summary>
    public static async Task<int> RefundMaxUsedPercentAsync(IServiceProvider? services, CancellationToken ct)
    {
        var provider = services?.GetService(typeof(IPlanSettingsProvider)) as IPlanSettingsProvider;
        return (provider is null ? new PlanSettings() : await provider.GetAsync(ct)).AiCreditRefundMaxUsedPercent;
    }

    /// <summary>
    /// Chốt các lượt đang giữ của truyện bị bỏ (từ chối dàn ý, bỏ dở, xoá nháp): lượt cũ hoặc đã dùng dưới
    /// <paramref name="refundMaxUsedPercent"/>% ngân sách thì trả về lô, còn lại thì trừ. Nơi gọi phải đang mở transaction,
    /// như <see cref="ReleaseStoryCreditAsync(IUnitOfWork, int, CancellationToken)"/>.
    /// </summary>
    public static async Task<StoryCreditSettlement> SettleStoryCreditAsync(
        IUnitOfWork unitOfWork, int storyId, int refundMaxUsedPercent, CancellationToken ct)
    {
        var held = await FindHeldStoryUsagesAsync(unitOfWork, storyId, ct);
        if (held.Count == 0) return new StoryCreditSettlement(0, 0);

        var refund = new List<CreditUsage>();
        var consume = new List<CreditUsage>();
        foreach (var usage in held)
        {
            if (usage.TokenBudget is not int budget ||
                IsRefundable(await GetUsedTokensAsync(unitOfWork, usage.Id, ct), budget, refundMaxUsedPercent))
                refund.Add(usage);
            else
                consume.Add(usage);
        }

        var now = DateTime.UtcNow;
        foreach (var usage in consume)
        {
            usage.ConsumedAt = now;
            usage.Settlement = CreditSettlement.AbandonedCharged;
            usage.UpdatedAt = now;
            unitOfWork.Repository<CreditUsage>().Update(usage);
        }

        if (refund.Count > 0) await RefundUsagesAsync(unitOfWork, refund, ct);
        else await unitOfWork.SaveChangesAsync(ct);
        return new StoryCreditSettlement(refund.Count, consume.Count);
    }

    /// <summary>
    /// Truyện có lượt đang giữ có ngân sách token: job AI lỗi thì giữ lượt cho các lần thử lại (cùng ngân sách)
    /// thay vì trả lượt ngay.
    /// </summary>
    public static async Task<bool> HasBudgetedHoldAsync(IUnitOfWork unitOfWork, int storyId, CancellationToken ct) =>
        await FindBudgetedHoldAsync(unitOfWork, storyId, ct) is not null;

    public async Task<StoryCreditSettlement> SettleStoryCreditAsync(int storyId, CancellationToken ct = default) =>
        await SettleStoryCreditAsync(_unitOfWork, storyId, (await SettingsAsync(ct)).AiCreditRefundMaxUsedPercent, ct);

    public async Task<StoryAiBudgetDto> GetStoryAiBudgetAsync(int storyId, CancellationToken ct = default)
    {
        var held = await FindBudgetedHoldAsync(_unitOfWork, storyId, ct);
        return held is null
            ? new StoryAiBudgetDto()
            : BudgetOf(held, await GetUsedTokensAsync(_unitOfWork, held.Id, ct), (await SettingsAsync(ct)).AiCreditRefundMaxUsedPercent);
    }

    public async Task<StoryAiBudgetDto> TopUpStoryAiBudgetAsync(int storyId, CancellationToken ct = default)
    {
        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(storyId, ct)
                    ?? throw new NotFoundException("Truyện", storyId);
        var userId = await PayerOfAsync(story, ct);
        var settings = await SettingsAsync(ct);

        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            // Cùng khoá với giữ lượt khi thử lại: hai lần bấm cùng lúc chỉ dùng thêm 1 lượt.
            await _unitOfWork.AcquireTransactionLockAsync(userId, ct);
            await _unitOfWork.AcquireTransactionLockAsync(storyId, ct);
            var old = await FindBudgetedHoldAsync(_unitOfWork, storyId, ct)
                      ?? throw new ConflictException(TokenBudgetNotApplicableMessage, TokenBudgetNotApplicableCode);
            var used = await GetUsedTokensAsync(_unitOfWork, old.Id, ct);
            if (used < old.TokenBudget!.Value)
            {
                // Chưa hết ngân sách (hoặc lần bấm trước vừa dùng thêm lượt): không làm gì.
                await _unitOfWork.RollbackTransactionAsync(ct);
                return BudgetOf(old, used, settings.AiCreditRefundMaxUsedPercent);
            }

            // Token của job đang chạy sẽ rơi sang lượt mới nếu dùng thêm lượt lúc này.
            if (await _unitOfWork.Repository<StoryGenerationJob>().ExistsAsync(
                    // Các job có token tính vào ngân sách của lượt (luồng dàn ý và nội dung). Viết từng điều kiện để
                    // EF dịch được với enum lưu dạng chuỗi.
                    job => job.StoryId == storyId &&
                           (job.Operation == GenerationJobOperation.GenerateOutline ||
                            job.Operation == GenerationJobOperation.RegenerateOutline ||
                            job.Operation == GenerationJobOperation.GenerateContent ||
                            job.Operation == GenerationJobOperation.GenerateVocabulary ||
                            job.Operation == GenerationJobOperation.GenerateQuiz ||
                            job.Operation == GenerationJobOperation.GenerateListeningInteraction) &&
                           (job.Status == GenerationJobStatus.Pending || job.Status == GenerationJobStatus.Processing), ct))
                throw new ConflictException(GenerationInProgressMessage, GenerationInProgressCode);

            // Giữ lượt mới trước (409 nếu hết lượt, chưa đổi gì), rồi mới trừ hẳn lượt cũ.
            if (story.Scope == StoryScope.Creator)
                await EnsureCreatorMonthlyGrantedAsync(userId, DateTime.UtcNow, ct);
            var parentEventId = story.Scope == StoryScope.Parent ? await StoryGenerationEventAsync(storyId, ct) : null;
            await HoldOneCreditAsync(
                userId, story, story.Scope == StoryScope.Creator ? CreatorOutOfAiCreditsMessage : OutOfCreditsMessage,
                ct, parentEventId, fallbackWhenEventClosed: true);

            var now = DateTime.UtcNow;
            old.ConsumedAt = now;
            old.Settlement = CreditSettlement.ToppedUp;
            old.UpdatedAt = now;
            _unitOfWork.Repository<CreditUsage>().Update(old);
            await _unitOfWork.SaveChangesAsync(ct);

            var fresh = await FindBudgetedHoldAsync(_unitOfWork, storyId, ct)
                        ?? throw new InvalidOperationException("AI_TOKEN_BUDGET_TOPUP_LOST");
            if (_auditLogWriter != null)
            {
                await _auditLogWriter.LogAsync(
                    userId, "StoryAiBudgetToppedUp", nameof(CreditUsage), fresh.Id,
                    new { storyId, oldCreditUsageId = old.Id, usedTokens = used, budgetTokens = old.TokenBudget },
                    new { newCreditUsageId = fresh.Id, lotId = fresh.LotId, budgetTokens = fresh.TokenBudget },
                    ct);
            }

            await _unitOfWork.CommitTransactionAsync(ct);
            return BudgetOf(fresh, 0, settings.AiCreditRefundMaxUsedPercent);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            _unitOfWork.DiscardTrackedChanges();
            throw;
        }
    }

    public async Task<StoryAiBudgetDto> GetStoryAiBudgetForUserAsync(int userId, int storyId, CancellationToken ct = default)
    {
        await LoadBudgetStoryAsync(userId, storyId, ct);
        return await GetStoryAiBudgetAsync(storyId, ct);
    }

    public async Task<StoryAiBudgetDto> TopUpStoryAiBudgetForUserAsync(int userId, int storyId, CancellationToken ct = default)
    {
        var story = await LoadBudgetStoryAsync(userId, storyId, ct);
        CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
        return await TopUpStoryAiBudgetAsync(storyId, ct);
    }

    /// <summary>
    /// Cùng quyền với luồng dàn ý: Creator tác giả (truyện Creator), hoặc phụ huynh đang hoạt động sở hữu hồ sơ trẻ của truyện.
    /// Truyện người khác của Creator trả 404, của phụ huynh khác trả 403.
    /// </summary>
    private async Task<Story> LoadBudgetStoryAsync(int userId, int storyId, CancellationToken ct)
    {
        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(storyId, ct)
                    ?? throw new NotFoundException("Story", storyId);
        GenerationStoryAccess.EnsureSupported(story);
        if (await GenerationStoryAccess.AuthorizeCreatorAsync(_unitOfWork, story, userId, ct)) return story;
        var user = await _unitOfWork.Repository<UserAccount>().GetByIdAsync(userId, ct) ?? throw new ForbiddenException();
        if (user.Status == AccountStatus.Suspended || user.Role != UserRole.User ||
            !await ChildOwnership.IsOwnerAsync(_unitOfWork, story.ChildProfileId, userId, ct))
            throw new ForbiddenException();
        return story;
    }

    /// <summary>
    /// Thử lại khi truyện đang giữ lượt có ngân sách: 409 nếu đã dùng hết ngân sách. Lượt cũ (không ngân sách) không bị chặn.
    /// </summary>
    private async Task EnsureTokenBudgetLeftAsync(int storyId, CancellationToken ct)
    {
        var held = await FindBudgetedHoldAsync(_unitOfWork, storyId, ct);
        if (held is not null && await GetUsedTokensAsync(_unitOfWork, held.Id, ct) >= held.TokenBudget!.Value)
            throw new ConflictException(TokenBudgetExhaustedMessage, TokenBudgetExhaustedCode);
    }

    /// <summary>Lượt đang giữ mới nhất của truyện có ngân sách token; null nếu không có.</summary>
    private static async Task<CreditUsage?> FindBudgetedHoldAsync(IUnitOfWork unitOfWork, int storyId, CancellationToken ct) =>
        (await FindHeldStoryUsagesAsync(unitOfWork, storyId, ct))
        .Where(usage => usage.TokenBudget != null)
        .OrderByDescending(usage => usage.Id)
        .FirstOrDefault();

    /// <summary>Trả lượt khi <c>used * 100 &lt; budget * percent</c>, so sánh bằng long để không lệch do làm tròn.</summary>
    private static bool IsRefundable(long used, int budget, int refundMaxUsedPercent) =>
        used * 100 < (long)budget * refundMaxUsedPercent;

    private static StoryAiBudgetDto BudgetOf(CreditUsage held, long used, int refundMaxUsedPercent)
    {
        var budget = held.TokenBudget!.Value;
        return new StoryAiBudgetDto
        {
            HasBudget = true,
            BudgetTokens = budget,
            UsedTokens = used,
            UsedPercent = budget <= 0 ? 100 : (int)Math.Min(100, used * 100 / budget),
            Exhausted = used >= budget,
            RefundOnAbandon = IsRefundable(used, budget, refundMaxUsedPercent)
        };
    }
}
