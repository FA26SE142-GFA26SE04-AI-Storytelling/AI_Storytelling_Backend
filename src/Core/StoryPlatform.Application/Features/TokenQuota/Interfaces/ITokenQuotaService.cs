using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.TokenQuota.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.TokenQuota.Interfaces;

public interface ITokenQuotaService
{
    Task<TokenQuotaStatusDto> GetStatusForChildAsync(
        int requestingUserId, int childProfileId, CancellationToken cancellationToken = default);

    Task<MyQuotaDto> GetMyQuotaAsync(int userId, CancellationToken cancellationToken = default);

    /// <summary>Gói và lượt của một tài khoản, cho Admin xem; không cấp lượt dùng thử.</summary>
    Task<MyQuotaDto> GetQuotaForUserAsync(int userId, CancellationToken cancellationToken = default);

    /// <summary>Admin cấp hoặc trừ lượt cho một tài khoản phụ huynh, có lý do (UC-L2-08).</summary>
    Task<CreditAdjustmentDto> AdjustAsync(
        int adminUserId, AdjustCreditsRequestDto request, CancellationToken cancellationToken = default);

    Task<PagedResult<CreditAdjustmentDto>> ListAdjustmentsAsync(
        int? userId, int pageIndex, int pageSize, CancellationToken cancellationToken = default);

    Task EnsureWithinQuotaAsync(int childProfileId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Giữ 1 lượt AI của phụ huynh cho <paramref name="story"/> (409 nếu hết): lượt rời lô ngay, được trừ chính thức
    /// khi AI sinh xong nội dung và được trả khi lỗi, bị chặn hoặc từ chối dàn ý. Chạy trong transaction của nơi gọi.
    /// </summary>
    Task IncrementUsageAsync(int childProfileId, Story? story, CancellationToken cancellationToken = default);

    /// <summary>
    /// Thử lại sau khi job AI lỗi đã trả lượt: giữ lại 1 lượt cho truyện (409 nếu hết). Không làm gì và trả false
    /// nếu truyện đang giữ lượt hoặc đã được trừ lượt. Lượt đang giữ đã dùng hết ngân sách token thì 409
    /// <c>AI_TOKEN_BUDGET_EXHAUSTED</c>.
    /// </summary>
    Task<bool> HoldStoryCreditForRetryAsync(int storyId, CancellationToken cancellationToken = default, int? requestId = null);

    /// <summary>
    /// Worker: trả lượt đang giữ của truyện bỏ dở — lượt giữ và truyện đều không đổi từ <paramref name="maxHoldAge"/> trở lên,
    /// truyện không còn job đang chạy / chờ kiểm duyệt và không có yêu cầu đang kiểm tra đầu vào. Báo cho người trả lượt và
    /// ghi audit log. Quay lại làm tiếp (duyệt / sinh lại dàn ý, thử lại) sẽ giữ lại lượt. Lượt có ngân sách token đã dùng
    /// từ ngưỡng Admin cấu hình trở lên thì bị trừ hẳn, không báo trả lượt. Trả số truyện đã chốt lượt.
    /// </summary>
    Task<int> ReleaseStaleHoldsAsync(DateTime now, TimeSpan maxHoldAge, CancellationToken cancellationToken = default);

    /// <summary>
    /// Chốt lượt đang giữ của truyện bị bỏ (xoá nháp chưa gửi): lượt cũ hoặc đã dùng dưới ngưỡng token thì trả, còn lại thì trừ.
    /// Gọi trong transaction của nơi gọi.
    /// </summary>
    Task<StoryCreditSettlement> SettleStoryCreditAsync(int storyId, CancellationToken cancellationToken = default);

    /// <summary>Ngân sách token của lượt đang giữ của truyện. Không kiểm quyền: nơi gọi kiểm.</summary>
    Task<StoryAiBudgetDto> GetStoryAiBudgetAsync(int storyId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Dùng thêm 1 lượt khi lượt đang giữ đã hết ngân sách token: trừ hẳn lượt cũ, giữ lượt mới với ngân sách mới.
    /// Chưa hết ngân sách thì không làm gì. 409 <c>AI_TOKEN_BUDGET_NOT_APPLICABLE</c> nếu không giữ lượt có ngân sách,
    /// <c>AI_GENERATION_IN_PROGRESS</c> nếu còn job dàn ý / nội dung đang chạy, hoặc hết lượt. Không kiểm quyền: nơi gọi kiểm.
    /// </summary>
    Task<StoryAiBudgetDto> TopUpStoryAiBudgetAsync(int storyId, CancellationToken cancellationToken = default);

    /// <summary>
    /// <see cref="GetStoryAiBudgetAsync"/> có kiểm quyền như luồng dàn ý: Creator tác giả hoặc phụ huynh sở hữu hồ sơ trẻ.
    /// </summary>
    Task<StoryAiBudgetDto> GetStoryAiBudgetForUserAsync(int userId, int storyId, CancellationToken cancellationToken = default);

    /// <summary>
    /// <see cref="TopUpStoryAiBudgetAsync"/> có kiểm quyền như luồng dàn ý; truyện của Creator phải chưa bị khoá hay vào thùng rác.
    /// </summary>
    Task<StoryAiBudgetDto> TopUpStoryAiBudgetForUserAsync(int userId, int storyId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Truyện viết tay hoặc truyện có sẵn (Source = Manual) tốn 1 lượt cho cả truyện: chuyển thể và sinh media lần đầu
    /// giữ 1 lượt (409 nếu hết); truyện đang giữ hoặc đã trừ lượt thì không giữ thêm và trả false. Gọi trong transaction
    /// của nơi gọi (hàm khoá theo tài khoản trả lượt rồi lưu).
    /// </summary>
    Task<bool> HoldStoryCreditOnceAsync(int storyId, CancellationToken cancellationToken = default);

    /// <summary>Trả lượt đang giữ của truyện; lượt đã trừ chính thức không bị trả. Gọi lại không trả hai lần.</summary>
    Task ReleaseStoryCreditAsync(int storyId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cấp một lô lượt AI. Trả false và không làm gì nếu amount không dương hoặc đã có lô gắn paymentId này.
    /// </summary>
    Task<bool> GrantAsync(
        int userId, CreditSource source, int amount, DateTime? expiresAt, int? paymentId,
        CreditType creditType = CreditType.AI, CancellationToken cancellationToken = default);

    /// <summary>Creator gửi yêu cầu tạo truyện AI: 409 nếu hết lượt (hạn mức tháng và lượt Gói Creator).</summary>
    Task EnsureCreatorWithinQuotaAsync(int creatorUserId, CancellationToken cancellationToken = default);

    Task EnsureCreatorEventWithinQuotaAsync(int creatorUserId, int eventId, CancellationToken cancellationToken = default);
    Task IncrementCreatorEventUsageAsync(int creatorUserId, Story story, int eventId, CancellationToken cancellationToken = default);
    Task EnsureParentEventWithinQuotaAsync(int userId, int childProfileId, int eventId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    Task IncrementParentEventUsageAsync(int userId, int childProfileId, Story story, int eventId, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>Giữ 1 lượt AI của Creator cho <paramref name="story"/>, hạn mức tháng trước; như <see cref="IncrementUsageAsync"/>.</summary>
    Task IncrementCreatorUsageAsync(int creatorUserId, Story? story, CancellationToken cancellationToken = default);

    /// <summary>
    /// Trừ 1 lượt gửi duyệt cho mục kiểm duyệt vừa tạo (409 nếu hết). Gửi lại sau khi bị yêu cầu sửa
    /// (<paramref name="changesRequestedItemId"/>) thì không trừ thêm. Chạy trong transaction của nơi gọi.
    /// </summary>
    Task ChargeSubmissionAsync(
        int creatorUserId, int moderationItemId, int? changesRequestedItemId,
        CancellationToken cancellationToken = default, int? eventId = null);

    /// <summary>Hoàn lượt gửi duyệt của mục bị từ chối hoặc rút khi còn chờ; gọi lại không hoàn hai lần.</summary>
    Task RefundSubmissionAsync(int moderationItemId, CancellationToken cancellationToken = default);

    Task<CreatorQuotaDto> GetCreatorQuotaAsync(int creatorUserId, CancellationToken cancellationToken = default);

    /// <summary>Lượt gửi duyệt truyện chia sẻ của phụ huynh trong tháng này (giờ Việt Nam).</summary>
    Task<ParentSubmitQuotaDto> GetParentSubmitQuotaAsync(int parentUserId, CancellationToken cancellationToken = default);
}
