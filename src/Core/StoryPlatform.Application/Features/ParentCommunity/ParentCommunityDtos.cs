using StoryPlatform.Application.Common;

namespace StoryPlatform.Application.Features.ParentCommunity;

public sealed record CreateCommunityShareRequest(
    int SourceStoryId,
    string OperationId, string Description, string SourceDeclaration, string RightsDeclaration);

public sealed record UpdateCommunityShareDescriptionRequest(string Description);

/// <param name="ReviewStatus">Trạng thái duyệt của phiên bản hiện hành.</param>
/// <param name="LastDecisionReason">Lý do của lần trả về, từ chối hoặc gỡ gần nhất.</param>
/// <param name="RemovalPending">Phụ huynh đã xin gỡ và kiểm duyệt viên chưa xử lý; truyện vẫn đang công khai.</param>
public sealed record CommunityShareDto(
    int StoryId, int? SourceStoryId, string Title, string? CoverImageUrl, string Status, string ReviewStatus,
    bool IsPublished, bool IsLocked, bool IsTrashed, int? OpenReviewItemId, string? LastDecisionReason, DateTime CreatedAt,
    bool RemovalPending);

public sealed record SubmitCommunityShareRequest(
    int StoryVersionId, List<int> ContentCategoryIds, bool ConsentToPublish, bool AcknowledgePersonalInfo);

public sealed record PersonalInfoReportDto(int StoryVersionId, bool HasContactInfo, IReadOnlyList<PersonalInfoMatch> Warnings);
