using StoryPlatform.Application.Features.ReadingSessions.DTOs;

namespace StoryPlatform.Application.Features.ReadingSessions.Interfaces;

/// <summary>Admin xem hoạt động của trợ lý kể chuyện; chỉ trả số đếm, không trả lời của bé hay câu truyện.</summary>
public interface ITaleOperationsService
{
    /// <param name="period">24h, 7d hoặc 30d.</param>
    Task<TaleOperationsDto> GetAsync(string? period, CancellationToken cancellationToken = default);
}
