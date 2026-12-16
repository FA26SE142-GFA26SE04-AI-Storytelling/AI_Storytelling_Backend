using StoryPlatform.Application.Features.GenerationFailures;
using StoryPlatform.Application.Features.ContentGeneration.DTOs;

namespace StoryPlatform.Application.Features.ContentGeneration.Interfaces;

public interface IContentGenerationService
{
    Task<ContentGenerationProgressDto> GetProgressAsync(int userId, int storyId, CancellationToken cancellationToken = default);
    Task<ContentGenerationProgressDto> RetryAsync(
        int userId,
        int storyId,
        RetryContentGenerationRequestDto input,
        CancellationToken cancellationToken = default);
}

public interface IContentGenerationJobProcessor
{
    Task<bool> ProcessNextAsync(CancellationToken cancellationToken = default);
}

public interface IContentGenerationJobFailureFinalizer
{
    Task MarkFailedAsync(int jobId, string expectedConcurrencyToken, string errorCode, CancellationToken cancellationToken = default);

    /// <summary>Đánh dấu thất bại kèm nguồn lỗi đã xác định (xem <see cref="IBlockedContentAttributor"/>).</summary>
    Task MarkFailedAsync(
        int jobId, string expectedConcurrencyToken, GenerationFailure failure, CancellationToken cancellationToken = default) =>
        MarkFailedAsync(jobId, expectedConcurrencyToken, failure.ErrorCode, cancellationToken);
}

public interface IContentGenerationJobLease
{
    Task<bool> RenewAsync(int jobId, string expectedToken, TimeSpan lease, CancellationToken ct);
}
