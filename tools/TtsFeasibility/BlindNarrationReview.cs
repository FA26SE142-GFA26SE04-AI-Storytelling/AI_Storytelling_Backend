using System.Net;
using System.Text.Json.Serialization;

internal static class BlindNarrationReview
{
    public static string Build(string canonicalText, IEnumerable<string> clipIds, string runId)
    {
        var sections = string.Join(Environment.NewLine, clipIds.Select(BuildClip));
        return $$"""
            <!doctype html>
            <html lang="vi">
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Đánh giá giọng kể A/B/C</title>
            <style>
              body { max-width: 49rem; margin: 2rem auto; padding: 0 1rem; font: 1rem/1.55 system-ui; color-scheme: light dark; }
              article, fieldset { padding: 1rem; margin-bottom: 1rem; border: 1px solid GrayText; border-radius: .6rem; }
              article p { white-space: pre-wrap; }
              label, audio { display: block; margin: .5rem 0; }
              input { width: 5ch; margin-left: .35rem; }
              button { padding: .5rem .8rem; font: inherit; }
            </style>
            <h1>Đánh giá giọng kể A/B/C</h1>
            <p>Đối chiếu mỗi bản với cùng văn bản. Chấm từ 1 đến 5, với 5 là tốt nhất. Ghi số từ nghe thấy bị sai và tải phiếu trước khi mở khóa A/B/C.</p>
            <article>
              <h2>Văn bản gốc</h2>
              <p>{{WebUtility.HtmlEncode(canonicalText)}}</p>
            </article>
            <form id="review" data-run="{{WebUtility.HtmlEncode(runId)}}">
              {{sections}}
              <button type="submit">Tải phiếu đánh giá</button>
            </form>
            <script>
              document.getElementById('review').addEventListener('submit', event => {
                event.preventDefault();
                const scores = Array.from(event.currentTarget.querySelectorAll('fieldset'), clip => ({
                  clip: clip.dataset.clip,
                  ...Object.fromEntries(Array.from(clip.querySelectorAll('input'), input => [input.name, input.valueAsNumber]))
                }));
                const file = new Blob([JSON.stringify({ runId: event.currentTarget.dataset.run, scores }, null, 2)], { type: 'application/json' });
                const url = URL.createObjectURL(file);
                const link = document.createElement('a');
                link.href = url;
                link.download = 'blind-scores.json';
                link.click();
                setTimeout(() => URL.revokeObjectURL(url), 1000);
              });
            </script>
            </html>
            """;
    }

    private static string BuildClip(string clipId)
    {
        var id = WebUtility.HtmlEncode(clipId);
        return $"""
            <fieldset data-clip="{id}">
              <legend>{id}</legend>
              <audio controls preload="metadata" src="{id}.wav"></audio>
              <label>Giọng kể tự nhiên <input name="naturalness" type="number" min="1" max="5" required></label>
              <label>Nhịp kể phù hợp tình tiết <input name="pacing" type="number" min="1" max="5" required></label>
              <label>Giọng nhân vật dễ phân biệt và nhất quán <input name="characterConsistency" type="number" min="1" max="5" required></label>
              <label>Từ bị thêm <input name="insertedWords" type="number" min="0" required></label>
              <label>Từ bị mất <input name="omittedWords" type="number" min="0" required></label>
              <label>Từ bị thay <input name="changedWords" type="number" min="0" required></label>
            </fieldset>
            """;
    }

    internal static void SelfTest()
    {
        var html = Build("Nội dung <script> & chữ.", ["clip-1", "clip-2", "clip-3"], "test-run");
        if (!html.Contains("&lt;script&gt; &amp;", StringComparison.Ordinal) ||
            !html.Contains("src=\"clip-2.wav\"", StringComparison.Ordinal) ||
            !html.Contains("data-run=\"test-run\"", StringComparison.Ordinal) ||
            html.Contains("blind-key.json", StringComparison.Ordinal))
            throw new InvalidOperationException("BLIND_NARRATION_REVIEW_FAILED");
    }

    public static object Join(PrototypeReport generation, Dictionary<string, string>? order, BlindNarrationScores report)
    {
        string[] clips = ["clip-1", "clip-2", "clip-3"];
        if (order is not { Count: 3 } || !order.Keys.ToHashSet().SetEquals(clips) ||
            !order.Values.ToHashSet().SetEquals(["A", "B", "C"]) ||
            !generation.Rows.Select(row => row.Id).ToHashSet().SetEquals(clips) ||
            report.Scores is not { Length: 3 } || !report.Scores.Select(score => score.Clip).ToHashSet().SetEquals(clips) ||
            report.Scores.Any(score => !score.IsValid))
            throw new ArgumentException("The generation report, mapping and scores must contain exactly one valid score for each of the three clips.");

        var metrics = generation.Rows.Select(row =>
        {
            var score = report.Scores.Single(s => s.Clip == row.Id);
            return new
            {
                Variant = order[row.Id],
                Score = score,
                MeetsRubric = score.MeetsRubric,
                row.ProviderModel,
                row.TtsLatencyMs,
                row.AudioDurationMs,
                row.PromptTokens,
                row.OutputTokens,
                row.TotalTokens
            };
        }).OrderBy(row => row.Variant).ToArray();

        var identicalNonZeroErrors = report.Scores
            .Select(s => (s.InsertedWords, s.OmittedWords, s.ChangedWords))
            .Distinct()
            .Count() == 1 && report.Scores[0].InsertedWords > 0;
        var passingVariant = metrics.FirstOrDefault(m => m.MeetsRubric)?.Variant;
        var recommendation = identicalNonZeroErrors || passingVariant is null
            ? "NO_GO_HUMAN_REVIEW_REQUIRED"
            : passingVariant switch
            {
                "A" => "GO_A_RAW_TTS",
                "B" => "GO_B_DIRECT_STYLE",
                "C" => "GO_C_STRUCTURED_PLAN",
                _ => "NO_GO_HUMAN_REVIEW_REQUIRED"
            };

        return new
        {
            report.RunId,
            generation.CanonicalTextFingerprint,
            IdenticalPlaceholderWarning = identicalNonZeroErrors,
            Recommendation = recommendation,
            Metrics = metrics
        };
    }
}

internal sealed record BlindNarrationScores(string RunId, BlindNarrationScore[] Scores);

internal sealed record BlindNarrationScore(
    string Clip, int? Naturalness, int? Pacing, int? CharacterConsistency,
    int? InsertedWords, int? OmittedWords, int? ChangedWords)
{
    [JsonIgnore]
    public bool IsValid => Naturalness is >= 1 and <= 5 && Pacing is >= 1 and <= 5 && CharacterConsistency is >= 1 and <= 5 &&
        InsertedWords is >= 0 && OmittedWords is >= 0 && ChangedWords is >= 0;

    [JsonIgnore]
    public bool MeetsRubric => Naturalness >= 4 && Pacing >= 4 && CharacterConsistency >= 4 &&
        InsertedWords == 0 && OmittedWords == 0 && ChangedWords == 0;
}
