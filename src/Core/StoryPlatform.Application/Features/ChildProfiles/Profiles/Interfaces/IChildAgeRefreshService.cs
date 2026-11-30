namespace StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;

/// <param name="AgedUp">Số hồ sơ vừa được tăng tuổi (và báo phụ huynh).</param>
/// <param name="Outgrown">Số hồ sơ vừa được báo là đã quá 10 tuổi.</param>
public sealed record ChildAgeRefreshResult(int AgedUp, int Outgrown);

/// <summary>Tính lại tuổi của bé từ tháng/năm sinh; chạy hằng ngày bởi ChildAgeRefreshWorker.</summary>
public interface IChildAgeRefreshService
{
    Task<ChildAgeRefreshResult> RefreshAsync(CancellationToken ct = default);
}
