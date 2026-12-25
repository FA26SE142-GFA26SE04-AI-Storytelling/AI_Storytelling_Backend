using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.SystemSettings.DTOs;

namespace StoryPlatform.Application.Features.SystemSettings.Interfaces;

public interface ISystemSettingAdminService
{
    /// <param name="role">Mã role chịu ảnh hưởng.</param>
    /// <param name="search">Tìm trong khóa, tên hiển thị và công việc; không phân biệt hoa thường.</param>
    Task<IReadOnlyList<SystemSettingDto>> ListAsync(
        string? group, string? role, string? search, CancellationToken cancellationToken = default);

    Task<SystemSettingDto> UpdateAsync(
        int adminUserId, string key, UpdateSystemSettingRequestDto request, CancellationToken cancellationToken = default);

    Task<PagedResult<SystemSettingHistoryDto>> GetHistoryAsync(
        string key, int pageIndex, int pageSize, CancellationToken cancellationToken = default);
}
