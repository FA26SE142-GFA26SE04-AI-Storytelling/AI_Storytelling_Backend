using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.Badges.DTOs;

namespace StoryPlatform.Application.Features.Badges.Interfaces;

public interface IBadgeDefinitionService
{
    IReadOnlyList<BadgeCriteriaTypeDto> CriteriaTypes();
    Task<PagedResult<BadgeDefinitionDto>> ListAsync(string? status, string? criteriaType, int pageIndex, int pageSize, CancellationToken ct = default);
    Task<BadgeDefinitionDto> GetAsync(int id, CancellationToken ct = default);
    Task<BadgeDefinitionDto> CreateAsync(int moderatorId, BadgeDefinitionWriteRequest request, CancellationToken ct = default);
    Task<BadgeDefinitionDto> UpdateAsync(int moderatorId, int id, BadgeDefinitionWriteRequest request, CancellationToken ct = default);
    Task DeleteAsync(int moderatorId, int id, CancellationToken ct = default);
    Task<BadgeDefinitionDto> SubmitAsync(int moderatorId, int id, CancellationToken ct = default);
    /// <summary>Đổi ảnh huy hiệu nháp bằng file JPG, PNG hoặc WebP (tối đa 10 MB) tải vào kho media.</summary>
    Task<BadgeDefinitionDto> UploadIconAsync(int moderatorId, int id, byte[] content, CancellationToken ct = default);
    Task<BadgeDefinitionDto> DecideAsync(int adminId, int id, BadgeDecisionRequest request, CancellationToken ct = default);
    Task<BadgeDefinitionDto> RetireAsync(int adminId, int id, BadgeRetireRequest request, CancellationToken ct = default);
}
