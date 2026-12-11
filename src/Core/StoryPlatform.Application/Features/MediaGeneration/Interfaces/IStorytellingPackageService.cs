using StoryPlatform.Application.Features.MediaGeneration.Models;

namespace StoryPlatform.Application.Features.MediaGeneration.Interfaces;

public interface IStorytellingPackageService
{
    Task<StorytellingPackageDto> GetAsync(int userId, int storyId, CancellationToken ct = default);
    Task<StorytellingPackageDto> GenerateAsync(int userId, int storyId, CancellationToken ct = default);
    Task<StorytellingPackageDto> UpdateItemAsync(int userId, int storyId, string itemId, UpdateStorytellingItemRequest request, CancellationToken ct = default);
    Task<StorytellingPackageDto> DeleteItemAsync(int userId, int storyId, string itemId, CancellationToken ct = default);
    Task<StorytellingPackageDto> RegenerateItemAsync(int userId, int storyId, string itemId, CancellationToken ct = default);
    Task<StorytellingPackageDto> ConfirmAsync(int userId, int storyId, ConfirmStorytellingPackageRequest request, CancellationToken ct = default);
    /// <summary>Mở lại gói đã xác nhận để bổ sung; bé vẫn dùng bản cũ tới khi người tạo xác nhận bản mới.</summary>
    Task<StorytellingPackageDto> ReopenAsync(int userId, int storyId, CancellationToken ct = default);
    Task<StorytellingPackageDto> AddQuestionAsync(int userId, int storyId, AddStorytellingQuestionRequest request, CancellationToken ct = default);
    /// <summary>AI soạn thêm câu hỏi–đáp mới, giữ nguyên mọi câu đang có.</summary>
    Task<StorytellingPackageDto> SuggestQuestionsAsync(int userId, int storyId, CancellationToken ct = default);
    Task<IReadOnlyList<StorytellingUnansweredDto>> GetUnansweredAsync(int userId, int storyId, CancellationToken ct = default);
    Task<StorytellingPackageDto> SuggestFactsAsync(int userId, int storyId, CancellationToken ct = default);
    Task<StorytellingPackageDto> AddFactAsync(int userId, int storyId, UpsertStorytellingFactRequest request, CancellationToken ct = default);
    Task<StorytellingPackageDto> UpdateFactAsync(int userId, int storyId, string factId, UpsertStorytellingFactRequest request, CancellationToken ct = default);
    Task<StorytellingPackageDto> SetFactApprovalAsync(int userId, int storyId, string factId, ApproveStorytellingFactRequest request, CancellationToken ct = default);
    Task<StorytellingPackageDto> DeleteFactAsync(int userId, int storyId, string factId, CancellationToken ct = default);
    Task<StorytellingPackageState?> LoadApprovedForVersionAsync(int storyId, int storyVersionId, CancellationToken ct = default);
}
