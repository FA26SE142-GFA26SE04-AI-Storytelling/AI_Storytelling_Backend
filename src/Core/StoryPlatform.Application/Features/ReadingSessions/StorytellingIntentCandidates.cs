using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.ReadingSessions;

public sealed record StorytellingIntentCandidate(
    IntentCandidate Wire, StorytellingPackageItemState? Item = null, StoryVocabulary? Vocabulary = null);

public static class StorytellingIntentCandidates
{
    public const int MaxCandidates = 40;

    public static IReadOnlyList<StorytellingIntentCandidate> Build(
        IReadOnlyList<StorytellingPackageItemState> items, BankContext context,
        IReadOnlyList<StoryVocabulary> audibleHeardVocabulary, int? summarySceneId,
        Func<string, string?>? sanitizeLabel = null)
    {
        var candidates = new List<StorytellingIntentCandidate>();
        void Add(string kind, IReadOnlyList<string> labels, StorytellingPackageItemState? item = null, StoryVocabulary? word = null)
        {
            if (candidates.Count >= MaxCandidates) return;
            var safeLabels = sanitizeLabel is null ? labels : labels.Select(sanitizeLabel).OfType<string>().ToArray();
            if (safeLabels.Count > 0)
                candidates.Add(new(new($"c{candidates.Count + 1}", kind, safeLabels), item, word));
        }

        foreach (var item in items.Where(item => item.SceneId == summarySceneId
                     && context.HeardSceneIndexes.Contains(item.SceneIndex)
                     && !string.IsNullOrWhiteSpace(item.AudioStoragePath)))
        {
            if (item.PartKey == StorytellingAudioCatalog.Recap) Add("recap", ["tóm tắt đoạn vừa nghe"], item);
            if (item.PartKey == StorytellingAudioCatalog.Explain) Add("explain", ["giải thích đoạn vừa nghe"], item);
        }

        foreach (var item in StorytellingResponseBankMatcher.EligibleItems(items, context)
                     .OrderByDescending(item => item.SceneIndex))
        {
            var labels = item.MatchPhrases!.Where(label => !string.IsNullOrWhiteSpace(label) && label.Length <= 120)
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToArray();
            if (labels.Length > 0)
                Add(StorytellingAudioCatalog.IsQuestionPart(item.PartKey) ? "qa" : "character", labels, item);
        }

        foreach (var word in audibleHeardVocabulary.Where(word => !string.IsNullOrWhiteSpace(word.Term) && word.Term.Length <= 120))
            Add("vocab", [word.Term], word: word);
        return candidates;
    }

    public static StorytellingIntentCandidate? Resolve(
        IntentClassification result, IReadOnlyList<StorytellingIntentCandidate> candidates)
    {
        var candidate = candidates.FirstOrDefault(item => item.Wire.Id == result.CandidateId);
        return (result.Intent, candidate?.Wire.Kind) switch
        {
            (StorytellingIntents.WordMeaning, "vocab") or
            (StorytellingIntents.CharacterInfo, "character") or
            (StorytellingIntents.Recap, "recap") or
            (StorytellingIntents.Explain, "qa" or "explain") => candidate,
            _ => null
        };
    }
}
