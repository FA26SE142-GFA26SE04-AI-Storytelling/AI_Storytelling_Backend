using StoryPlatform.Application.Common.Models;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ParentIncome;

/// <summary>Admin duyệt đơn nhận thu nhập của phụ huynh, tạm dừng hoặc mở lại việc tính tiền.</summary>
public interface IParentIncomeAdminService
{
    Task<PagedResult<AdminParentIncomeApplicationDto>> ListAsync(
        ParentIncomeApplicationStatus? status, int pageIndex, int pageSize, CancellationToken cancellationToken = default);

    Task<AdminParentIncomeApplicationDto> GetAsync(int id, CancellationToken cancellationToken = default);

    Task<AdminParentIncomeApplicationDto> ApproveAsync(int adminId, int id, CancellationToken cancellationToken = default);

    Task<AdminParentIncomeApplicationDto> RejectAsync(int adminId, int id, string? reason, CancellationToken cancellationToken = default);

    /// <summary>Ngừng tính tiền từ bây giờ; truyện, bút danh và số dư giữ nguyên.</summary>
    Task<AdminParentIncomeApplicationDto> SuspendAsync(
        int adminId, int userId, string? reason, CancellationToken cancellationToken = default);

    /// <summary>Tính tiền lại từ bây giờ, không trả bù thời gian tạm dừng.</summary>
    Task<AdminParentIncomeApplicationDto> ResumeAsync(int adminId, int userId, CancellationToken cancellationToken = default);
}
