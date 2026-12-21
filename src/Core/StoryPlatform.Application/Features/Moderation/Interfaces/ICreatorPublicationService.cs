using StoryPlatform.Application.Features.Moderation.DTOs;
namespace StoryPlatform.Application.Features.Moderation.Interfaces;
public interface ICreatorPublicationService
{
    Task<CreatorPublicationStatus> GetStatusAsync(int userId, int storyId, CancellationToken ct = default);
    Task<CreatorPublicationResult> RequestRemovalAsync(int userId, int storyId, CreatorRemovalRequest input, CancellationToken ct = default);
    Task<CreatorPublicationResult> DecideRemovalAsync(int userId, int itemId, RemovalDecisionRequest input, CancellationToken ct = default);
    /// <summary>Báo cáo nội dung về các truyện của Creator đang gọi, mới nhất trước.</summary>
    Task<List<CreatorContentReportDto>> ListContentReportsAsync(int userId, CancellationToken ct = default);
    Task<CreatorPublicationResult> CreateRevisionAsync(int userId, int storyId, CreatorRevisionRequest input, CancellationToken ct = default);
    /// <summary>Mục lỗi của lần yêu cầu sửa mới nhất của truyện (không có thông tin moderator).</summary>
    Task<List<ModerationFindingDto>> ListFindingsAsync(int userId, int storyId, CancellationToken ct = default);
    /// <summary>Phản hồi một mục lỗi (Fixed hoặc Explained); sửa lại được tới khi gửi duyệt lại.</summary>
    Task<ModerationFindingDto> RespondToFindingAsync(int userId, int storyId, int findingId, FindingResponseRequest input, CancellationToken ct = default);
}
