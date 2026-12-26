using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.CreatorAuthoring.DTOs;

namespace StoryPlatform.Application.Features.CreatorAuthoring.Interfaces;

public interface ICreatorStoryTrashService
{
    Task<PagedResult<CreatorTrashedStoryDto>> ListTrashAsync(
        int userId, int pageIndex = 1, int pageSize = 20, CancellationToken ct = default);

    Task<CreatorTrashActionResultDto> MoveToTrashAsync(
        int userId, int storyId, CancellationToken ct = default);

    Task<CreatorDraftDto> RestoreFromTrashAsync(
        int userId, int storyId, CancellationToken ct = default);

    /// <summary>Xóa ngay truyện đang trong thùng rác, không đợi hết thời hạn lưu.</summary>
    Task DeleteFromTrashAsync(int userId, int storyId, CancellationToken ct = default);
}
