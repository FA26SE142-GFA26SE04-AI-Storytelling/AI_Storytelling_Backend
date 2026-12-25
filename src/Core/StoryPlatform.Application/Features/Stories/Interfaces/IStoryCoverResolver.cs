namespace StoryPlatform.Application.Features.Stories.Interfaces;

/// <summary>Đổi các tham chiếu ảnh bìa (scene:...) trong một loạt truyện thành link ảnh đã ký (tham chiếu hỏng → null).</summary>
public interface IStoryCoverResolver
{
    /// <summary>Ảnh bìa để hiển thị: dùng bản WebP nhẹ khi đã có, link giữ nguyên trong mỗi khung 2 giờ để trình duyệt dùng lại ảnh.</summary>
    Task<Func<string?, string?>> ResolveAsync(IEnumerable<string?> covers, CancellationToken cancellationToken = default);

    /// <summary>Ảnh bìa gốc cho màn duyệt: người kiểm duyệt phải xem đúng ảnh thật, không xem bản nén.</summary>
    Task<Func<string?, string?>> ResolveOriginalAsync(IEnumerable<string?> covers, CancellationToken cancellationToken = default);
}
