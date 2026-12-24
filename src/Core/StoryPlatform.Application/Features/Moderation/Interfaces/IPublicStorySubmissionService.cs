using StoryPlatform.Application.Features.Moderation.DTOs;

namespace StoryPlatform.Application.Features.Moderation.Interfaces;

/// <param name="ConsentToPublish">Phụ huynh đồng ý đưa truyện ra thư viện chung.</param>
/// <param name="AcknowledgePersonalInfo">Phụ huynh đã xem các chỗ có tên người nhà.</param>
public sealed record ParentPublishConsent(bool ConsentToPublish, bool AcknowledgePersonalInfo);

public interface IPublicStorySubmissionService
{
    Task<PublicStorySubmissionResultDto> SubmitAsync(
        int actorUserId,
        SubmitPublicStoryRequestDto request,
        CancellationToken cancellationToken = default);

    Task<PublicStorySubmissionResultDto> SubmitForEventAsync(
        int actorUserId,
        SubmitPublicStoryRequestDto request,
        bool waiveSubmitQuota,
        int eventId,
        CancellationToken cancellationToken = default);

    /// <summary>Phụ huynh gửi bản chia sẻ của mình; cần đồng ý công khai và đã xử lý thông tin riêng.</summary>
    Task<PublicStorySubmissionResultDto> SubmitForParentAsync(
        int parentUserId,
        SubmitPublicStoryRequestDto request,
        ParentPublishConsent consent,
        CancellationToken cancellationToken = default);

    Task<PublicStorySubmissionResultDto> WithdrawAsync(
        int actorUserId,
        int itemId,
        CancellationToken cancellationToken = default);
}
