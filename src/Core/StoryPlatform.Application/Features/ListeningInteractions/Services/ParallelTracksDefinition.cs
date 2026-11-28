using System.Text.Json;

namespace StoryPlatform.Application.Features.ListeningInteractions.Services;

public sealed record TrackEvent(int Position, string? SourceQuote, int? CardIndex);
public sealed record ParallelTrack(int NodeIndex, IReadOnlyList<TrackEvent> Events);
public sealed record TrackSlot(int Row, int Position, int CardIndex);
public sealed record TrackCrossLink(int FromRow, int ToRow);

/// <summary>All node/card/row references are one-based; fixed events carry quotes, blank events carry card references.</summary>
public sealed record ParallelTracksDefinition(IReadOnlyList<ParallelTrack> Tracks, int MeetingCardIndex,
    string CrossExplanation, IReadOnlyList<TrackCrossLink> CrossLinks)
{
    public IReadOnlyList<TrackSlot> Slots => Tracks is null ? [] : Tracks.SelectMany((track, row) =>
        (track.Events ?? []).Where(e => e.CardIndex.HasValue).Select(e => new TrackSlot(row + 1, e.Position, e.CardIndex!.Value))).ToArray();

    public IReadOnlyDictionary<string, int> CorrectCards => Slots.ToDictionary(x => $"track:{x.Row}:{x.Position}", x => x.CardIndex)
        .Append(new KeyValuePair<string, int>("meet", MeetingCardIndex)).ToDictionary(x => x.Key, x => x.Value);

    public bool IsValid(int nodeCount, int cardCount)
    {
        if (nodeCount != 2 || cardCount is < 6 or > 7 || Tracks is not { Count: 2 } ||
            Tracks.Any(t => t is null || t.Events is null) || !Tracks.Select(t => t.NodeIndex).Order().SequenceEqual(new[] { 1, 2 }) ||
            string.IsNullOrWhiteSpace(CrossExplanation) || CrossLinks is not { Count: > 0 } ||
            CrossLinks.Count > 2 || CrossLinks.Distinct().Count() != CrossLinks.Count ||
            CrossLinks.Any(link => link is null || link.FromRow is < 1 or > 2 || link.ToRow is < 1 or > 2 || link.FromRow == link.ToRow)) return false;
        foreach (var track in Tracks)
        {
            if (track.Events.Count is < 5 or > 6 || track.Events.Any(e => e is null) ||
                !track.Events.Select(e => e.Position).Order().SequenceEqual(Enumerable.Range(1, track.Events.Count)) ||
                track.Events.Count(e => e.CardIndex.HasValue) != 2 ||
                track.Events.Any(e => e.CardIndex.HasValue ? !string.IsNullOrWhiteSpace(e.SourceQuote) : string.IsNullOrWhiteSpace(e.SourceQuote))) return false;
        }
        var references = Slots.Select(x => x.CardIndex).Append(MeetingCardIndex).ToArray();
        return references.Length == 5 && references.Distinct().Count() == 5 && references.All(x => x >= 1 && x <= cardCount);
    }

    public IReadOnlyDictionary<string, bool> Grade(IReadOnlyDictionary<string, int> placements) =>
        CorrectCards.ToDictionary(x => x.Key, x => placements.TryGetValue(x.Key, out var card) && card == x.Value);

    public static ParallelTracksDefinition? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<ParallelTracksDefinition>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web)); }
        catch (JsonException) { return null; }
    }
}
