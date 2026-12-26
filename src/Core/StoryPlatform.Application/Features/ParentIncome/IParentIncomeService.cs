namespace StoryPlatform.Application.Features.ParentIncome;

/// <summary>Phụ huynh đăng ký để được chia tiền từ quỹ tác giả. Không liên quan tới việc duyệt nội dung truyện.</summary>
public interface IParentIncomeService
{
    Task<ParentIncomeEnrollmentDto> GetMineAsync(int userId, CancellationToken cancellationToken = default);

    Task<ParentIncomeEnrollmentDto> SubmitAsync(
        int userId, SubmitParentIncomeRequest request, CancellationToken cancellationToken = default);
}
