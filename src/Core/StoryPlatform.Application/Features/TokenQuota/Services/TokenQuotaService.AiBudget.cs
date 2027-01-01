using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Application.Features.TokenQuota.DTOs;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.TokenQuota.Services;

/// <summary>
/// Ngân sách token mỗi lượt tạo truyện AI: mọi lần gọi LLM của truyện (kể cả lần lỗi) trừ vào ngân sách của lượt đang giữ.
/// Hết ngân sách thì chặn thử lại miễn phí. Bỏ truyện được trả lượt khi AI chưa tạo gì hoặc bước AI gần nhất lỗi không do
/// người dùng; còn lại thì trừ. Truyện tự viết của nhà sáng tạo không có bước dàn ý và nội dung nên bị trừ khi AI đã tạo học liệu
/// bằng chính lượt đang giữ.
/// Lượt có <see cref="CreditUsage.TokenBudget"/> = null (giữ trước khi có ngân sách, hoặc truyện viết tay) giữ đúng hành vi cũ, trừ
/// lượt của truyện tự viết nói trên.
/// </summary>
public partial class TokenQuotaService
{
    public const string TokenBudgetExhaustedCode = "AI_TOKEN_BUDGET_EXHAUSTED";
    public const string TokenBudgetNotApplicableCode = "AI_TOKEN_BUDGET_NOT_APPLICABLE";
    public const string GenerationInProgressCode = "AI_GENERATION_IN_PROGRESS";
    public const string RetryCooldownCode = "AI_RETRY_COOLDOWN";

    /// <summary>Giới hạn thử lại và thời gian gia hạn lượt do Admin cấu hình.</summary>
    private static Task<int> SettingAsync(IUnitOfWork unitOfWork, string key, CancellationToken ct) =>
        new SystemSettingsProvider(unitOfWork).GetIntAsync(key, ct);

    private const string ArtifactRetryCooldownMessage =
        "Bạn đã thử lại phần này nhiều lần. Truyện vẫn được giữ, hãy thử lại sau ít phút.";

    private const string RetryCooldownMessage =
        "Hệ thống AI đang gặp sự cố. Lượt của bạn vẫn được giữ, hãy thử lại sau ít phút.";

    private const string TokenBudgetExhaustedMessage =
        "Truyện này đã dùng hết lượt AI cho lần tạo này. Hãy dùng thêm 1 lượt để tiếp tục thử lại.";
    private const string TokenBudgetExhaustedOutOfCreditsMessage =
        "Truyện này đã dùng hết lượt AI và tài khoản của bạn cũng đã hết lượt. Hãy mua thêm lượt để tiếp tục.";
    private const string TokenBudgetNotApplicableMessage =
        "Truyện này không có lượt tạo truyện AI đang dùng nên không cần dùng thêm lượt.";
    private const string GenerationInProgressMessage =
        "AI đang tạo truyện này. Hãy chờ lần tạo hiện tại xong rồi thử lại.";

    /// <summary>
    /// Tổng token (input + output) tính vào ngân sách của lượt <paramref name="creditUsageId"/>; bỏ qua token của job lỗi
    /// không do người dùng.
    /// </summary>
    public static async Task<long> GetUsedTokensAsync(IUnitOfWork unitOfWork, int creditUsageId, CancellationToken ct) =>
        (await unitOfWork.Repository<StoryAiTokenUsage>().FindAsync(
            row => row.CreditUsageId == creditUsageId && !row.ExcludedFromBudget, cancellationToken: ct))
        .Sum(row => (long)row.InputTokens + row.OutputTokens);

    /// <summary>Job lỗi không do người dùng: token của job không tính vào ngân sách của lượt. Lưu cùng transaction của nơi gọi.</summary>
    public static async Task ExcludeJobTokensFromBudgetAsync(IUnitOfWork unitOfWork, int jobId, CancellationToken ct)
    {
        var rows = unitOfWork.Repository<StoryAiTokenUsage>();
        var spent = await rows.FindAsync(row => row.GenerationJobId == jobId && !row.ExcludedFromBudget, cancellationToken: ct);
        if (spent.Count == 0) return;
        foreach (var row in spent)
        {
            row.ExcludedFromBudget = true;
            rows.Update(row);
        }

        await unitOfWork.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Trừ ngay các lượt đang giữ có ngân sách của truyện (yêu cầu của người dùng không phù hợp với trẻ). Lượt cũ không ngân sách
    /// vẫn được trả như trước. Nơi gọi phải đang mở transaction.
    /// </summary>
    public static async Task<StoryCreditSettlement> ChargeStoryCreditAsync(IUnitOfWork unitOfWork, int storyId, CancellationToken ct) =>
        await SettleHeldAsync(unitOfWork, await FindHeldStoryUsagesAsync(unitOfWork, storyId, ct),
            _ => Task.FromResult(AbandonOutcome.Charge), ct);

    /// <summary>
    /// Chốt các lượt đang giữ của truyện bị bỏ (từ chối dàn ý, bỏ dở, đưa vào thùng rác): lượt cũ, hoặc truyện được trả theo
    /// <see cref="AbandonOutcomeAsync"/>, thì trả về lô; còn lại thì trừ. Nơi gọi phải đang mở transaction, như <see cref="ReleaseStoryCreditAsync(IUnitOfWork, int, CancellationToken)"/>.
    /// </summary>
    public static async Task<StoryCreditSettlement> SettleStoryCreditAsync(
        IUnitOfWork unitOfWork, int storyId, CancellationToken ct) =>
        await SettleStoryCreditAsync(unitOfWork, storyId, await FindHeldStoryUsagesAsync(unitOfWork, storyId, ct), ct);

    /// <summary>
    /// Như trên nhưng chốt đúng các lượt <paramref name="held"/> nơi gọi đã đọc: repository đọc không theo dõi, nên đọc lại sẽ
    /// ra đối tượng khác và nơi gọi không thấy <see cref="CreditUsage.RefundedAt"/> / <see cref="CreditUsage.ConsumedAt"/>.
    /// </summary>
    public static async Task<StoryCreditSettlement> SettleStoryCreditAsync(
        IUnitOfWork unitOfWork, int storyId, IReadOnlyList<CreditUsage> held, CancellationToken ct) =>
        await SettleHeldAsync(unitOfWork, held, usages => AbandonOutcomeAsync(unitOfWork, storyId, usages, ct), ct);

    /// <summary>
    /// Cách chốt lượt khi bỏ truyện: trừ lượt có ngân sách, trừ cả lượt không ngân sách (truyện tự viết không bao giờ có ngân sách),
    /// trả về lô gốc, hoặc trả và gia hạn nếu lô gốc đã hết hạn.
    /// </summary>
    private enum AbandonOutcome { Charge, ChargeUnbudgeted, Refund, RefundExtendExpired }

    /// <summary>
    /// Bỏ truyện lúc này thì lượt được chốt thế nào: trả khi AI chưa chạy lần nào, hoặc job dàn ý/nội dung gần nhất lỗi không do
    /// người dùng (job cũ chưa có nguồn lỗi cũng được trả); chỉ trường hợp lỗi mới được gia hạn. Truyện tự viết không có job này:
    /// trừ khi AI đã tạo học liệu bằng một trong các lượt <paramref name="held"/>.
    /// </summary>
    private static async Task<AbandonOutcome> AbandonOutcomeAsync(
        IUnitOfWork unitOfWork, int storyId, IReadOnlyCollection<CreditUsage> held, CancellationToken ct)
    {
        if ((await FindStoryWritingJobsAsync(unitOfWork, storyId, ct)).FirstOrDefault() is { } latest)
            return IsSystemFailure(latest) ? AbandonOutcome.RefundExtendExpired : AbandonOutcome.Charge;
        return await HasManualLearningFromAiAsync(unitOfWork, storyId, held, ct) ? AbandonOutcome.ChargeUnbudgeted : AbandonOutcome.Refund;
    }

    /// <summary>Đường dẫn AI API tạo học liệu; gọi thành công nghĩa là lượt của truyện tự viết đã được dùng.</summary>
    private static readonly List<string> LearningEndpoints =
        ["api/ai/story-content/vocabulary", "api/ai/story-content/quiz", "api/ai/story-content/listening"];

    private static async Task<bool> HasManualLearningFromAiAsync(
        IUnitOfWork unitOfWork, int storyId, IReadOnlyCollection<CreditUsage> held, CancellationToken ct)
    {
        if (await unitOfWork.Repository<Story>().GetByIdAsync(storyId, ct) is not { Scope: StoryScope.Creator, Source: StorySource.Manual })
            return false;
        var heldIds = held.Select(usage => usage.Id).ToList();
        return await unitOfWork.Repository<StoryAiTokenUsage>().ExistsAsync(
            row => row.CreditUsageId != null && heldIds.Contains(row.CreditUsageId.Value) &&
                   row.HttpStatus >= 200 && row.HttpStatus < 300 && LearningEndpoints.Contains(row.Endpoint), ct);
    }

    /// <summary>Lượt trả lại có còn dùng được không và đến khi nào (null: không hết hạn).</summary>
    private async Task<(bool Usable, DateTime? Until)> RefundPreviewAsync(CreditUsage held, DateTime now, CancellationToken ct)
    {
        if (held.ConsumedAt is not null) return (false, null);
        var outcome = await AbandonOutcomeAsync(_unitOfWork, held.StoryId!.Value, [held], ct);
        if (outcome is AbandonOutcome.Charge or AbandonOutcome.ChargeUnbudgeted) return (false, null);
        var lot = await _unitOfWork.Repository<CreditLot>().GetByIdAsync(held.LotId, ct);
        if (lot is null || !IsExpired(lot, now))
            return (true, lot?.ExpiresAt is { } expiresAt ? DateTime.SpecifyKind(expiresAt, DateTimeKind.Utc) : null);
        return outcome == AbandonOutcome.RefundExtendExpired && CanExtend(lot)
            ? (true, now.AddDays(await SettingAsync(_unitOfWork, SystemSettingKeys.AiRetryRefundGraceDays, ct)))
            : (false, null);
    }

    /// <summary>
    /// Thời điểm được thử lại khi đủ số job gần nhất (AiRetry_MaxConsecutiveSystemFailures) đều lỗi không do người dùng, để
    /// tránh tốn tiền AI khi hệ thống đang hỏng; null khi không bị khoá.
    /// </summary>
    public static async Task<DateTime?> RetryAvailableAtAsync(IUnitOfWork unitOfWork, int storyId, DateTime now, CancellationToken ct)
    {
        var jobs = await FindStoryWritingJobsAsync(unitOfWork, storyId, ct);
        var maxFailures = await SettingAsync(unitOfWork, SystemSettingKeys.AiRetryMaxConsecutiveSystemFailures, ct);
        if (jobs.TakeWhile(IsSystemFailure).Count() < maxFailures || jobs[0].CompletedAt is not { } failedAt)
            return null;
        // Ghi rõ UTC để client không hiểu nhầm thành giờ địa phương.
        var availableAt = DateTime.SpecifyKind(failedAt, DateTimeKind.Utc)
            .AddMinutes(await SettingAsync(unitOfWork, SystemSettingKeys.AiRetryCooldownMinutes, ct));
        return now < availableAt ? availableAt : null;
    }

    /// <summary>
    /// Thời điểm được thử lại học liệu khi truyện đã thử lại bằng tay đủ AiRetry_MaxArtifactRetries lần trong
    /// AiRetry_CooldownMinutes phút; null khi không bị khoá. Bước này không trừ lượt nên phải có giới hạn riêng.
    /// </summary>
    private static async Task<DateTime?> ArtifactRetryAvailableAtAsync(IUnitOfWork unitOfWork, int storyId, DateTime now, CancellationToken ct)
    {
        var cooldownMinutes = await SettingAsync(unitOfWork, SystemSettingKeys.AiRetryCooldownMinutes, ct);
        var maxRetries = await SettingAsync(unitOfWork, SystemSettingKeys.AiRetryMaxArtifactRetries, ct);
        var since = now.AddMinutes(-cooldownMinutes);
        var recent = (await unitOfWork.Repository<StoryAuthoringOperation>().FindAsync(
                item => item.StoryId == storyId && item.CreatedAt > since &&
                        (item.Kind == "learning-retry" || item.Kind == "content-repair"), cancellationToken: ct))
            .OrderByDescending(item => item.CreatedAt).ToArray();
        return recent.Length < maxRetries
            ? null
            : DateTime.SpecifyKind(recent[maxRetries - 1].CreatedAt, DateTimeKind.Utc).AddMinutes(cooldownMinutes);
    }

    /// <summary>409 khi truyện đã thử lại học liệu quá số lần cho phép. Nơi gọi đã khoá truyện và đã loại yêu cầu trùng khoá.</summary>
    public static async Task EnsureArtifactRetryAllowedAsync(IUnitOfWork unitOfWork, int storyId, DateTime now, CancellationToken ct)
    {
        if (await ArtifactRetryAvailableAtAsync(unitOfWork, storyId, now, ct) is not null)
            throw new ConflictException(ArtifactRetryCooldownMessage, RetryCooldownCode);
    }

    private static bool IsSystemFailure(StoryGenerationJob job) =>
        job.Status == GenerationJobStatus.Failed && job.FailureSource != GenerationFailureSource.User;

    /// <summary>Các job dàn ý và nội dung của truyện, mới nhất trước, bỏ job đã huỷ.</summary>
    private static async Task<IReadOnlyList<StoryGenerationJob>> FindStoryWritingJobsAsync(
        IUnitOfWork unitOfWork, int storyId, CancellationToken ct) =>
        (await unitOfWork.Repository<StoryGenerationJob>().FindAsync(
            job => job.StoryId == storyId && job.Status != GenerationJobStatus.Cancelled &&
                   (job.Operation == GenerationJobOperation.GenerateOutline ||
                    job.Operation == GenerationJobOperation.RegenerateOutline ||
                    job.Operation == GenerationJobOperation.GenerateContent),
            cancellationToken: ct))
        .OrderByDescending(job => job.Id).ToArray();

    /// <summary>
    /// Chốt theo <paramref name="outcomeOf"/>; lượt không ngân sách vẫn được trả, trừ khi là <see cref="AbandonOutcome.ChargeUnbudgeted"/>.
    /// </summary>
    private static async Task<StoryCreditSettlement> SettleHeldAsync(
        IUnitOfWork unitOfWork, IReadOnlyList<CreditUsage> held, Func<IReadOnlyList<CreditUsage>, Task<AbandonOutcome>> outcomeOf, CancellationToken ct)
    {
        if (held.Count == 0) return new StoryCreditSettlement(0, 0);

        var outcome = await outcomeOf(held);
        var refund = held.Where(usage => outcome switch
        {
            AbandonOutcome.Charge => usage.TokenBudget is null,
            AbandonOutcome.ChargeUnbudgeted => false,
            _ => true
        }).ToList();
        var consume = held.Except(refund).ToList();

        var now = DateTime.UtcNow;
        foreach (var usage in consume)
        {
            usage.ConsumedAt = now;
            usage.Settlement = CreditSettlement.AbandonedCharged;
            usage.UpdatedAt = now;
            unitOfWork.Repository<CreditUsage>().Update(usage);
        }

        if (refund.Count > 0) await RefundUsagesAsync(unitOfWork, refund, ct, outcome == AbandonOutcome.RefundExtendExpired);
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
        await SettleStoryCreditAsync(_unitOfWork, storyId, ct);

    public async Task<StoryAiBudgetDto> GetStoryAiBudgetAsync(int storyId, CancellationToken ct = default)
    {
        var current = await FindCurrentBudgetedAsync(storyId, ct);
        return current is null
            ? new StoryAiBudgetDto { RetryAvailableAt = await ArtifactRetryAvailableAtAsync(_unitOfWork, storyId, DateTime.UtcNow, ct) }
            : await BudgetOfAsync(current, await GetUsedTokensAsync(_unitOfWork, current.Id, ct), ct);
    }

    public async Task<StoryAiBudgetDto> TopUpStoryAiBudgetAsync(int storyId, CancellationToken ct = default)
    {
        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(storyId, ct)
                    ?? throw new NotFoundException("Truyện", storyId);
        var userId = await PayerOfAsync(story, ct);

        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            // Cùng khoá và cùng thứ tự (truyện rồi tài khoản trả lượt) với giữ lượt khi thử lại: hai lần bấm cùng lúc chỉ dùng
            // thêm 1 lượt, và không chờ lẫn nhau với thử lại hay bỏ truyện.
            await _unitOfWork.AcquireTransactionLockAsync(storyId, ct);
            await _unitOfWork.AcquireTransactionLockAsync(userId, ct);
            var old = await FindCurrentBudgetedAsync(storyId, ct)
                      ?? throw new ConflictException(TokenBudgetNotApplicableMessage, TokenBudgetNotApplicableCode);
            var used = await GetUsedTokensAsync(_unitOfWork, old.Id, ct);
            if (used < old.TokenBudget!.Value)
            {
                // Chưa hết ngân sách (hoặc lần bấm trước vừa dùng thêm lượt): không làm gì.
                await _unitOfWork.RollbackTransactionAsync(ct);
                return await BudgetOfAsync(old, used, ct);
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

            // Lượt cũ đã bị trừ vì bỏ dở thì giữ nguyên cách chốt, chỉ giữ thêm lượt mới.
            if (old.ConsumedAt is null)
            {
                var now = DateTime.UtcNow;
                old.ConsumedAt = now;
                old.Settlement = CreditSettlement.ToppedUp;
                old.UpdatedAt = now;
                _unitOfWork.Repository<CreditUsage>().Update(old);
                await _unitOfWork.SaveChangesAsync(ct);
            }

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

            var topped = await BudgetOfAsync(fresh, 0, ct);
            await _unitOfWork.CommitTransactionAsync(ct);
            return topped;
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
        // Truyện tự viết chỉ được xem (để báo trước khi bỏ truyện), không dùng thêm lượt vì không có ngân sách nào bị hết.
        if (await _unitOfWork.Repository<Story>().GetByIdAsync(storyId, ct) is { Scope: StoryScope.Creator, Source: StorySource.Manual } manual)
        {
            await MediaStoryAccess.AuthorizeCreatorAsync(_unitOfWork, manual, userId, ct);
            var held = (await FindHeldStoryUsagesAsync(_unitOfWork, storyId, ct)).OrderByDescending(usage => usage.Id).FirstOrDefault();
            if (held is null) return new StoryAiBudgetDto();
            var (refundable, usableUntil) = await RefundPreviewAsync(held, DateTime.UtcNow, ct);
            return new StoryAiBudgetDto { HasBudget = true, RefundOnAbandon = refundable, RefundUsableUntil = usableUntil };
        }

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
        if (ParentStoryContext.IsFamilyAiStory(story))
        {
            await GenerationStoryAccess.AuthorizeFamilyAsync(_unitOfWork, story, userId, ct);
            return story;
        }
        var user = await _unitOfWork.Repository<UserAccount>().GetByIdAsync(userId, ct) ?? throw new ForbiddenException();
        if (user.Status == AccountStatus.Suspended || user.Role != UserRole.User ||
            !await ChildOwnership.IsOwnerAsync(_unitOfWork, story.ChildProfileId, userId, ct))
            throw new ForbiddenException();
        return story;
    }

    /// <summary>
    /// Thử lại khi truyện có lượt có ngân sách: 409 nếu hệ thống đang lỗi liên tiếp hoặc đã dùng hết ngân sách. Lượt đã bị trừ vì
    /// bỏ dở được đưa về đang giữ để làm tiếp, không trừ thêm. Lượt cũ (không ngân sách) không bị chặn.
    /// </summary>
    private async Task EnsureRetryAllowedAsync(int storyId, CancellationToken ct)
    {
        var current = await FindCurrentBudgetedAsync(storyId, ct);
        if (current is null) return;
        if (await RetryAvailableAtAsync(_unitOfWork, storyId, DateTime.UtcNow, ct) is not null)
            throw new ConflictException(RetryCooldownMessage, RetryCooldownCode);
        if (await GetUsedTokensAsync(_unitOfWork, current.Id, ct) >= current.TokenBudget!.Value)
            throw new ConflictException(
                await HasCreditForTopUpAsync(storyId, ct) ? TokenBudgetExhaustedMessage : TokenBudgetExhaustedOutOfCreditsMessage,
                TokenBudgetExhaustedCode);
        if (current.ConsumedAt is not { } chargedAt) return;

        current.ConsumedAt = null;
        current.Settlement = null;
        current.UpdatedAt = DateTime.UtcNow;
        _unitOfWork.Repository<CreditUsage>().Update(current);
        await _unitOfWork.SaveChangesAsync(ct);
        if (_auditLogWriter != null)
            await _auditLogWriter.LogAsync(
                current.UserId, "StoryCreditHoldReopened", nameof(CreditUsage), current.Id,
                new { storyId, consumedAt = chargedAt, settlement = nameof(CreditSettlement.AbandonedCharged) },
                new { storyId, reopenedAt = current.UpdatedAt }, ct);
    }

    /// <summary>Tài khoản trả lượt còn lượt để dùng thêm cho truyện không; xét đúng các lô mà dùng thêm lượt sẽ lấy.</summary>
    private async Task<bool> HasCreditForTopUpAsync(int storyId, CancellationToken ct)
    {
        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(storyId, ct)
                    ?? throw new NotFoundException("Truyện", storyId);
        var userId = await PayerOfAsync(story, ct);
        if (story.Scope == StoryScope.Creator)
            await EnsureCreatorMonthlyGrantedAsync(userId, DateTime.UtcNow, ct);
        var parentEventId = story.Scope == StoryScope.Parent ? await StoryGenerationEventAsync(storyId, ct) : null;
        var lots = await GetStoryLotsAsync(userId, story, CreditType.AI, parentEventId, ct, fallbackWhenEventClosed: true);
        return lots.Any(lot => lot.Remaining > 0);
    }

    /// <summary>
    /// Lượt có ngân sách mà truyện đang dùng: lượt đang giữ, hoặc lượt gần nhất đã bị trừ vì bỏ dở nếu truyện còn làm tiếp được.
    /// Truyện đã có nội dung, đã bị từ chối hoặc bị chặn vì yêu cầu của người dùng thì không có.
    /// </summary>
    private async Task<CreditUsage?> FindCurrentBudgetedAsync(int storyId, CancellationToken ct)
    {
        if (await FindBudgetedHoldAsync(_unitOfWork, storyId, ct) is { } held) return held;
        var latest = (await _unitOfWork.Repository<CreditUsage>().FindAsync(
                usage => usage.StoryId == storyId && usage.Reason == CreditUsageReason.StoryRequest && usage.RefundedAt == null,
                cancellationToken: ct))
            .OrderByDescending(usage => usage.Id).FirstOrDefault();
        if (latest is not { Settlement: CreditSettlement.AbandonedCharged, TokenBudget: not null }) return null;
        if (await _unitOfWork.Repository<Story>().GetByIdAsync(storyId, ct) is not
            { Status: StoryStatus.Draft or StoryStatus.OutlineReview }) return null;
        return (await FindStoryWritingJobsAsync(_unitOfWork, storyId, ct)).FirstOrDefault() is
            { Operation: GenerationJobOperation.GenerateOutline, Status: GenerationJobStatus.Failed, FailureSource: GenerationFailureSource.User }
            ? null : latest;
    }

    /// <summary>Lượt đang giữ mới nhất của truyện có ngân sách token; null nếu không có.</summary>
    private static async Task<CreditUsage?> FindBudgetedHoldAsync(IUnitOfWork unitOfWork, int storyId, CancellationToken ct) =>
        (await FindHeldStoryUsagesAsync(unitOfWork, storyId, ct))
        .Where(usage => usage.TokenBudget != null)
        .OrderByDescending(usage => usage.Id)
        .FirstOrDefault();

    private async Task<StoryAiBudgetDto> BudgetOfAsync(CreditUsage held, long used, CancellationToken ct)
    {
        var budget = held.TokenBudget!.Value;
        var now = DateTime.UtcNow;
        var (refundable, usableUntil) = await RefundPreviewAsync(held, now, ct);
        return new StoryAiBudgetDto
        {
            HasBudget = true,
            BudgetTokens = budget,
            UsedTokens = used,
            UsedPercent = budget <= 0 ? 100 : (int)Math.Min(100, used * 100 / budget),
            Exhausted = used >= budget,
            OutOfCredits = used >= budget && !await HasCreditForTopUpAsync(held.StoryId!.Value, ct),
            RefundOnAbandon = refundable,
            RefundUsableUntil = usableUntil,
            RetryAvailableAt = await RetryAvailableAtAsync(_unitOfWork, held.StoryId!.Value, now, ct)
        };
    }
}
