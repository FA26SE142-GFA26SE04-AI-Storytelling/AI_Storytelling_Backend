using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.Administration.DTOs;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Administration.Interfaces;

public interface IParentAccountService
{
    Task<PagedResult<ParentAccountDto>> ListAsync(
        int adminUserId, AccountStatus? status, string? plan, string? search,
        int pageIndex, int pageSize, bool? hasChildren = null, CancellationToken cancellationToken = default);

    Task<ParentAccountDetailDto> GetAsync(int adminUserId, int parentUserId, CancellationToken cancellationToken = default);

    Task<ParentAccountDto> LockAsync(
        int adminUserId, int parentUserId, LockParentAccountRequestDto request, CancellationToken cancellationToken = default);

    Task<ParentAccountDto> UnlockAsync(int adminUserId, int parentUserId, CancellationToken cancellationToken = default);
}
