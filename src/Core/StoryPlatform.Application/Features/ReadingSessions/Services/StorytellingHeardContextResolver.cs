using System.Text.Json;
using System.Text.RegularExpressions;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

/// <summary>
/// Xác định phần truyện mà trẻ thực sự đã mở/nghe từ telemetry trên máy chủ,
/// không suy đoán toàn bộ các cảnh trước đó đều đã nghe chỉ dựa vào vị trí client gửi lên.
/// </summary>
public sealed class StorytellingHeardContext
{
    private readonly HashSet<int> _visitedSceneIndexes;
    private readonly HashSet<(int SceneIndex, int SegmentOrder)> _heardSegmentKeys;

    public StorytellingHeardContext(
        HashSet<int> visitedSceneIndexes,
        HashSet<(int SceneIndex, int SegmentOrder)> heardSegmentKeys)
    {
        _visitedSceneIndexes = visitedSceneIndexes;
        _heardSegmentKeys = heardSegmentKeys;
    }

    /// <summary>Truyện đã đọc xong: không còn phần nào phải giữ kín.</summary>
    public static StorytellingHeardContext WholeStory(IReadOnlyList<StoryScene> scenes, IReadOnlyList<StorySegment> segments)
    {
        var indexById = scenes.ToDictionary(scene => scene.Id, scene => scene.SceneIndex);
        return new StorytellingHeardContext([.. indexById.Values],
            [.. segments.Where(segment => indexById.ContainsKey(segment.StorySceneId))
                .Select(segment => (indexById[segment.StorySceneId], segment.SegmentOrder))]);
    }

    /// <summary>Đã mở mọi cảnh và nghe trọn cảnh cuối: truyện đã nghe hết dù bé chưa bấm "Bé đã đọc xong".</summary>
    public bool HasReachedTheEnd(IReadOnlyList<StoryScene> scenes, IReadOnlyList<StorySegment> segments)
    {
        if (scenes.MaxBy(scene => scene.SceneIndex) is not { } last || !scenes.All(scene => IsSceneAccessible(scene.SceneIndex))) return false;
        var ending = segments.Where(segment => segment.StorySceneId == last.Id).ToList();
        return ending.Count > 0 && ending.All(segment => _heardSegmentKeys.Contains((last.SceneIndex, segment.SegmentOrder)));
    }

    public bool IsSceneAccessible(int sceneIndex) =>
        sceneIndex == 0
        || _visitedSceneIndexes.Contains(sceneIndex)
        || _heardSegmentKeys.Any(key => key.SceneIndex == sceneIndex);

    /// <summary>Cảnh bé đã mở và đã lật sang cảnh sau: hỏi lại cảnh này không còn là hỏi trước phần chưa tới.</summary>
    public bool HasMovedPast(int sceneIndex) =>
        IsSceneAccessible(sceneIndex) && _visitedSceneIndexes.Any(visited => visited > sceneIndex);

    /// <summary>
    /// Phần truyện được dùng để trả lời: đoạn đã nghe hết và đoạn đã mở rồi lật sang đoạn sau. Lật qua thì truyện đã đi quá chỗ đó, không
    /// còn gì phải giữ kín; đoạn nhảy cóc chưa từng mở thì vẫn chưa kể.
    /// </summary>
    public IReadOnlyList<StorySegment> KnownSegments(
        IReadOnlyList<StoryScene> scenes, IReadOnlyList<StorySegment> segments, StoryScene requestedScene)
    {
        if (!IsSceneAccessible(requestedScene.SceneIndex)) return [];
        var sceneIndexById = scenes.ToDictionary(scene => scene.Id, scene => scene.SceneIndex);
        return segments.Where(segment => sceneIndexById.TryGetValue(segment.StorySceneId, out var index)
                && (_heardSegmentKeys.Contains((index, segment.SegmentOrder)) || HasMovedPast(index)))
            .OrderBy(segment => sceneIndexById[segment.StorySceneId]).ThenBy(segment => segment.SegmentOrder).ToList();
    }

    /// <summary>
    /// Mọi đoạn bé đã nghe hết trong phiên. Không cắt theo trang đang mở: bé lật về trang trước vẫn nhớ phần đã nghe.
    /// </summary>
    public IReadOnlyList<StorySegment> FilterHeardSegments(
        IReadOnlyList<StoryScene> scenes,
        IReadOnlyList<StorySegment> segments,
        StoryScene requestedScene)
    {
        if (!IsSceneAccessible(requestedScene.SceneIndex))
            return [];

        var sceneIndexById = scenes.ToDictionary(s => s.Id, s => s.SceneIndex);
        return segments
            .Where(seg => sceneIndexById.TryGetValue(seg.StorySceneId, out var sceneIndex)
                          && _heardSegmentKeys.Contains((sceneIndex, seg.SegmentOrder)))
            .OrderBy(seg => sceneIndexById[seg.StorySceneId])
            .ThenBy(seg => seg.SegmentOrder)
            .ToList();
    }
}

/// <summary>
/// Cảnh đang nghe dở: chữ đã nghe và chữ chưa nghe của cảnh (đã chuẩn hoá), để mở từng câu đáp/dữ kiện
/// mà phần đã nghe đủ làm căn cứ, trước khi bé nghe hết cảnh.
/// </summary>
public sealed partial class StorytellingPartialScene
{
    private const double MinHeardCoverage = 0.6;
    /// <summary>Từ quen từ cảnh trước nhưng cảnh này mới nhắc ở phần chưa kể: quá tỉ lệ này thì sự việc chưa xảy ra.</summary>
    private const double MaxPendingInScene = 0.15;
    private readonly HashSet<string> _heardTokens;
    private readonly HashSet<string> _unheardOnlyTokens;
    private readonly HashSet<string> _pendingSceneTokens;

    public StorytellingPartialScene(
        int sceneIndex, int segmentId, string normalizedHeard, string normalizedSceneHeard, string normalizedSceneUnheard)
    {
        SceneIndex = sceneIndex;
        SegmentId = segmentId;
        _heardTokens = StorytellingGroundedAnswerVerifier.SubstantiveTokens(normalizedHeard);
        _unheardOnlyTokens = StorytellingGroundedAnswerVerifier.SubstantiveTokens(normalizedSceneUnheard);
        _pendingSceneTokens = [.. _unheardOnlyTokens];
        _pendingSceneTokens.ExceptWith(StorytellingGroundedAnswerVerifier.SubstantiveTokens(normalizedSceneHeard));
        _unheardOnlyTokens.ExceptWith(_heardTokens);
    }

    public int SceneIndex { get; }
    public int SegmentId { get; }

    /// <summary>Nội dung chủ yếu nằm trong phần đã nghe và không có từ nào chỉ xuất hiện ở phần cảnh chưa kể.</summary>
    public bool Covers(string text)
    {
        var tokens = StorytellingGroundedAnswerVerifier.SubstantiveTokens(
            SmallPersonRegex().Replace(StorytellingIntentResolver.NormalizeText(text), "$1"));
        return tokens.Count > 0
               && !tokens.Overlaps(_unheardOnlyTokens)
               && tokens.Count(_pendingSceneTokens.Contains) <= tokens.Count * MaxPendingInScene
               && tokens.Count(_heardTokens.Contains) >= tokens.Count * MinHeardCoverage;
    }

    /// <summary>"Bạn nhỏ", "cô bé nhỏ" chỉ là cách gọi một em bé: chữ "nhỏ" đó không tiết lộ "chim nhỏ" ở phần chưa kể.</summary>
    [GeneratedRegex(@"\b(bạn|bé|em|cậu) nhỏ\b", RegexOptions.CultureInvariant)]
    private static partial Regex SmallPersonRegex();

    /// <summary>Tách đoạn thành các câu đã nghe trọn vẹn và phần còn lại, theo tỉ lệ chữ bé đã nghe liền mạch.</summary>
    public static (string Heard, string Unheard) Split(string segmentText, double? heardTextRatio)
    {
        if (heardTextRatio is not { } ratio || !double.IsFinite(ratio) || ratio <= 0) return (string.Empty, segmentText);

        var limit = segmentText.Length * Math.Min(ratio, 1);
        var cut = 0;
        for (var i = 0; i < segmentText.Length && i < limit; i++)
        {
            var endsSentence = segmentText[i] is '.' or '!' or '?' or '…'
                               && (i + 1 == segmentText.Length || char.IsWhiteSpace(segmentText[i + 1]));
            if (endsSentence || segmentText[i] == '\n') cut = i + 1;
        }
        if (ratio >= 1) cut = segmentText.Length;
        return (segmentText[..cut], segmentText[cut..]);
    }
}

public static class StorytellingHeardContextResolver
{
    public static StorytellingHeardContext Build(IReadOnlyList<TelemetryLog> telemetryLogs)
    {
        var visitedScenes = new HashSet<int> { 0 };
        var heardSegments = new HashSet<(int SceneIndex, int SegmentOrder)>();

        foreach (var entry in telemetryLogs)
        {
            if (entry.EventType is not (TelemetryEventType.PageViewed or TelemetryEventType.PageCompleted
                or TelemetryEventType.TtsStarted or TelemetryEventType.TtsCompleted))
                continue;

            if (string.IsNullOrWhiteSpace(entry.EventPayload))
                continue;

            try
            {
                using var doc = JsonDocument.Parse(entry.EventPayload);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;

                int? sceneIndex = null;
                if (TryGetInt(root, "sceneIndex", out var explicitSceneIdx) && explicitSceneIdx >= 0)
                {
                    sceneIndex = explicitSceneIdx;
                }
                else if (TryGetInt(root, "page", out var page) && page >= 1)
                {
                    sceneIndex = page - 1;
                }

                if (sceneIndex is not int idx) continue;

                visitedScenes.Add(idx);

                if (entry.EventType == TelemetryEventType.TtsCompleted
                    && root.TryGetProperty("playedFullSegment", out var playedFullSegment)
                    && playedFullSegment.ValueKind == JsonValueKind.True
                    && TryGetInt(root, "segmentOrder", out var segOrder) && segOrder >= 0)
                {
                    heardSegments.Add((idx, segOrder));
                }
            }
            catch (JsonException)
            {
                // Bỏ qua payload telemetry không hợp lệ.
            }
        }

        return new StorytellingHeardContext(visitedScenes, heardSegments);
    }

    private static bool TryGetInt(JsonElement root, string propertyName, out int value)
    {
        value = 0;
        if (!root.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.Number)
            return false;
        return prop.TryGetInt32(out value);
    }

    public static IReadOnlyList<StoryPlatform.Application.Features.ReadingSessions.Interfaces.GroundedSentenceInput> ExtractHeardSentences(
        IReadOnlyList<StoryScene> scenes,
        IReadOnlyList<StorySegment> heardSegments,
        int? partialSceneId = null,
        string? partialHeardText = null)
    {
        var sceneIndexById = scenes.ToDictionary(s => s.Id, s => s.SceneIndex);
        var result = new List<StoryPlatform.Application.Features.ReadingSessions.Interfaces.GroundedSentenceInput>();
        var nextId = 1;

        void AppendText(int sceneIndex, string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            foreach (var sentence in SplitSentences(text))
            {
                result.Add(new StoryPlatform.Application.Features.ReadingSessions.Interfaces.GroundedSentenceInput(
                    $"s{nextId++}", sceneIndex, sentence));
            }
        }

        foreach (var seg in heardSegments.OrderBy(s => sceneIndexById.GetValueOrDefault(s.StorySceneId, int.MaxValue))
                     .ThenBy(s => s.SegmentOrder).ThenBy(s => s.Id))
        {
            AppendText(sceneIndexById.GetValueOrDefault(seg.StorySceneId), seg.TextContent);
        }

        if (partialSceneId.HasValue && !string.IsNullOrWhiteSpace(partialHeardText))
        {
            AppendText(sceneIndexById.GetValueOrDefault(partialSceneId.Value), partialHeardText);
        }

        return result;
    }

    private static IEnumerable<string> SplitSentences(string text)
    {
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch is '.' or '!' or '?' or '…' or '\n')
            {
                var part = text[start..(i + 1)].Trim();
                if (part.Length >= 3 && part.Any(char.IsLetterOrDigit)) yield return part;
                start = i + 1;
            }
        }

        if (start < text.Length)
        {
            var tail = text[start..].Trim();
            if (tail.Length >= 3 && tail.Any(char.IsLetterOrDigit)) yield return tail;
        }
    }
}
