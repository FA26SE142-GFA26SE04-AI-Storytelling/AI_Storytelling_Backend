using StoryPlatform.Domain.Enums;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Application.Features.CreatorAuthoring.Services;
using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.ListeningInteractions.Services;

/// <summary>Independent interaction sets, served only to children of the exact target age.</summary>
public static class ListeningAgeSets
{
    public static IReadOnlyList<int> Built => ListeningAgeCatalog.BuiltAges;

    public static bool HasOwnSet(int? age) => age is int value && Built.Contains(value);

    public static IReadOnlyList<int> TargetAgesFor(AgeBand band) =>
        AgesIn(band).Where(Built.Contains).ToArray();

    public static IReadOnlyList<int> RequiredAgesFor(AgeBand band, int? listeningTargetAge) =>
        listeningTargetAge is int age && TargetAgesFor(band).Contains(age)
            ? [age] : TargetAgesFor(band);

    /// <summary>Hồ sơ chưa có tuổi cụ thể: không khớp tuổi đích nào nên bé chưa nhận tương tác.</summary>
    public const int NoAge = 0;

    /// <summary>Chỉ dùng tuổi thật trong hồ sơ của bé; không đoán từ nhóm tuổi.</summary>
    public static int AgeFor(int? childAge) => childAge ?? NoAge;

    internal static IEnumerable<ListeningInteractionPlan> RequiredPlans(Story story, string? content)
    {
        var eligible = CreatorManualListeningService.UsesLegacyListening(story)
            || story.OutputMode == StoryOutputMode.Learning &&
                (story.Source == StorySource.Ai || story is { Scope: StoryScope.Creator, ListeningTargetAge: not null });
        if (!eligible || string.IsNullOrWhiteSpace(content))
            yield break;

        var blocks = new StoryBlockParser().Parse(content);
        var band = ListeningInteractionGenerator.ToAgeBand(story.AgeBand);
        foreach (var age in RequiredAgesFor(band, story.ListeningTargetAge))
        {
            var plan = ListeningInteractionPlanner.Create(age, blocks);
            if (plan.Items.Count > 0) yield return plan;
        }
    }

    internal static IReadOnlyList<int> MissingAges(Story story, string? content,
        IReadOnlyList<ListeningInteraction> interactions, IReadOnlySet<(int Age, ListeningInteractionType Type)> skipped) =>
        RequiredPlans(story, content)
            .Where(plan => story.Source == StorySource.Ai
                ? plan.Items.Any(item => !HasType(interactions, plan.TargetAge, item.Type) && !skipped.Contains((plan.TargetAge, item.Type)))
                : !interactions.Any(item => item.TargetAge == plan.TargetAge))
            .Select(plan => plan.TargetAge).ToArray();

    internal static bool HasType(IReadOnlyList<ListeningInteraction> interactions, int age, ListeningInteractionType type) =>
        interactions.Any(item => item.TargetAge == age && item.Type == type);

    private static int[] AgesIn(AgeBand band) => band == AgeBand.Age_6_8 ? [6, 7, 8] : [9, 10];
}
