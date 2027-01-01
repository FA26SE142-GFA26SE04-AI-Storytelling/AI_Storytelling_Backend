using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Contracts.AI.Responses;

namespace StoryPlatform.Application.Abstractions.AI;

public interface IAIStoryGenerationClient
{
    Task<RewriteFragmentResponse> RewriteFragmentAsync(RewriteFragmentRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    Task<StoryPlatform.Contracts.AI.Models.ListeningPromptSnapshotDto> GetListeningPromptSnapshotAsync(
        string interactionType, string ageBand, string language, CancellationToken cancellationToken = default) =>
        throw new AIServiceRequestException(501, "LISTENING_PROVIDER_UNSUPPORTED", "Listening snapshots are not supported by this client.");
    Task<GenerateOutlineResponse> GenerateOutlineAsync(GenerateOutlineRequest request, CancellationToken cancellationToken = default);
    Task<EditOutlineSectionResponse> EditOutlineSectionAsync(EditOutlineSectionRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    Task<GenerateStoryResponse> GenerateStoryAsync(GenerateStoryRequest request, CancellationToken cancellationToken = default);
    Task<RefineStoryResponse> RefineStoryAsync(RefineStoryRequest request, CancellationToken cancellationToken = default);
    Task<EvaluateStoryResponse> EvaluateStoryAsync(EvaluateStoryRequest request, CancellationToken cancellationToken = default);
    Task<GenerateStoryContentResponse> GenerateStoryContentAsync(GenerateStoryContentRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    Task<RefineStoryContentResponse> RefineStoryContentAsync(RefineStoryContentRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    Task<GenerateVocabularyResponse> GenerateVocabularyAsync(GenerateVocabularyRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    Task<GenerateQuizResponse> GenerateQuizAsync(GenerateQuizRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    Task<GenerateListeningInteractionResponse> GenerateListeningInteractionAsync(GenerateListeningInteractionRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    Task<EvaluateContentSafetyResponse> EvaluateContentSafetyAsync(EvaluateContentSafetyRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    Task<SuggestStoryElementsResponse> SuggestStoryElementsAsync(SuggestStoryElementsRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

public sealed class AIServiceRequestException : Exception
{
    public AIServiceRequestException(int statusCode, string errorCode, string message, TimeSpan? retryAfter = null, string? validationCode = null)
        : base(message)
    {
        StatusCode = statusCode;
        ErrorCode = errorCode;
        RetryAfter = retryAfter;
        ValidationCode = StoryPlatform.Contracts.AI.Models.LearningValidationFeedback.Normalize(validationCode);
    }

    public int StatusCode { get; }
    public string ErrorCode { get; }
    public TimeSpan? RetryAfter { get; }
    public string? ValidationCode { get; }
}
