namespace StoryPlatform.Application.Features.ReadingSessions.Interfaces;

public sealed record IntentCandidate(string Id, string Kind, IReadOnlyList<string> Labels);
public sealed record IntentClassificationRequest(string Utterance, IReadOnlyList<IntentCandidate> Candidates);
public sealed record IntentClassification(string Intent, string? CandidateId);

public interface IStorytellingIntentClassifier
{
    bool CanDispatch(IntentClassificationRequest request);
    Task<IntentClassification?> ClassifyAsync(IntentClassificationRequest request, CancellationToken ct = default);
}
