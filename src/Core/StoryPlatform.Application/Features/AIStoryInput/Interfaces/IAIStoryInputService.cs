using StoryPlatform.Application.Features.AIStoryInput.DTOs;
using StoryPlatform.Application.Features.AIStoryInput.Models;

namespace StoryPlatform.Application.Features.AIStoryInput.Interfaces;

public interface IAIStoryInputService
{
    Task<AIStoryInputContextSnapshot> ResolveCreatorSnapshotAsync(int userId, string ageBand, int readingLevel,
        string? language, CancellationToken cancellationToken = default);
    Task<CreatorAIStoryInputContextDto> GetCreatorContextAsync(int userId, string ageBand, int readingLevel = 2, string language = "vi", CancellationToken cancellationToken = default);
    Task<AIStoryInputProgressDto> SubmitCreatorAsync(int userId, SubmitCreatorAIStoryInputRequestDto request, CancellationToken cancellationToken = default);
    Task<AIStoryInputContextDto> GetContextAsync(int userId, int childProfileId, CancellationToken cancellationToken = default);
    Task<AIStoryInputContextDto> GetFamilyContextAsync(int userId, IReadOnlyList<int> childProfileIds, CancellationToken cancellationToken = default);

    /// <summary>Cảnh báo ý tưởng dễ làm truyện thiếu tương tác; chỉ đọc, không chặn việc tạo truyện.</summary>
    IReadOnlyList<AIStoryInputWarningDto> GetInputWarnings(AIStoryInputWarningsRequestDto request);

    /// <summary>Gợi ý nhân vật/bối cảnh cho ô còn trống; người dùng xem và sửa trước khi gửi.</summary>
    Task<StoryElementSuggestionDto> SuggestElementsAsync(int userId, SuggestStoryElementsRequestDto request, bool creator,
        CancellationToken cancellationToken = default);

    Task<AIStoryInputProgressDto> SubmitAsync(int userId, SubmitAIStoryInputRequestDto request, CancellationToken cancellationToken = default);

    Task<CreatorSavedStoryInputDto?> GetCreatorSavedInputAsync(int userId, int storyId, CancellationToken cancellationToken = default);
    Task<AIStoryInputProgressDto> GetProgressAsync(int userId, int storyId, int requestId, CancellationToken cancellationToken = default);

    Task<AIStoryInputProgressDto> RetryAsync(int userId, int storyId, int requestId, RetryAIStoryInputRequestDto request, CancellationToken cancellationToken = default);
}
