using System.Text.Json;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Domain.Entities;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

public sealed class StorytellingIntentCandidatesTests
{
    [Fact]
    public void Build_IncludesOnlyHeardAndAudibleCandidates()
    {
        var candidates = StorytellingIntentCandidates.Build([
            Item(3, 1, StorytellingAudioCatalog.Recap),
            Item(3, 2, "st:qa1", "Cáo đi đâu?"),
            Item(2, 3, "st:qa1", "Cảnh bỏ qua"),
            Item(4, 4, "st:qa1", "Cảnh sắp tới"),
            Item(3, 5, "st:char1", "Pin Vuông", "Pin"),
            Item(3, 6, "st:qa2", "Thiếu audio") with { AudioStoragePath = null }
        ], new BankContext(3, new HashSet<int> { 1, 3 }, "cáo đi vào rừng gặp pin"),
            [new StoryVocabulary { Term = "đèn tín hiệu", Definition = "Approved vocabulary definition" }], 103);

        Assert.Equal(new[] { "recap", "qa", "vocab" }, candidates.Select(x => x.Wire.Kind));
        Assert.Equal(new[] { "c1", "c2", "c3" }, candidates.Select(x => x.Wire.Id));
        var wire = JsonSerializer.Serialize(candidates.Select(x => x.Wire), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.DoesNotContain("Approved", wire);
        Assert.DoesNotContain("bank.wav", wire);
        using var json = JsonDocument.Parse(wire);
        Assert.All(json.RootElement.EnumerateArray(), x => Assert.Equal(3, x.EnumerateObject().Count()));
    }

    [Fact]
    public void Build_CapsAtFortyAndPrioritizesRecentScenes()
    {
        var items = Enumerable.Range(0, 60).Select(i => Item(i / 10, i, "st:qa1", $"Nhãn {i}")).ToArray();
        var candidates = StorytellingIntentCandidates.Build(items,
            new BankContext(5, Enumerable.Range(0, 6).ToHashSet(), ""), [], null);
        Assert.Equal(40, candidates.Count);
        Assert.Equal("c40", candidates[^1].Wire.Id);
        Assert.All(candidates, x => Assert.InRange(x.Item!.SceneIndex, 2, 5));
    }

    [Theory]
    [InlineData("WORD_MEANING", "vocab", "c1", true)]
    [InlineData("EXPLAIN", "qa", "c1", true)]
    [InlineData("EXPLAIN", "explain", "c1", true)]
    [InlineData("RECAP", "recap", "c1", true)]
    [InlineData("CHARACTER_INFO", "character", "c1", true)]
    [InlineData("WORD_MEANING", "qa", "c1", false)]
    [InlineData("EXPLAIN", "qa", "c99", false)]
    [InlineData("EXPLAIN", "qa", "C1", false)]
    [InlineData("NONE", "qa", null, false)]
    public void Resolve_RequiresOrdinalIdAndMatchingKind(string intent, string kind, string? id, bool valid)
    {
        var candidate = new StorytellingIntentCandidate(new IntentCandidate("c1", kind, ["Nhãn"]));
        Assert.Equal(valid ? candidate : null, StorytellingIntentCandidates.Resolve(new(intent, id), [candidate]));
    }

    private static StorytellingPackageItemState Item(int scene, int item, string part, params string[] labels) =>
        new($"item-{item}", scene + 100, scene, null, part, "Response", StorytellingIntents.Explain, null, "Approved response",
            null, null, "hash", "Ready", "bank.wav", "audio/wav", null, labels, "test");
}
