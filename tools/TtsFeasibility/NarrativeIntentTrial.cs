using System.Text;
using System.Text.RegularExpressions;

internal static class NarrativeIntentTrial
{
    private const double MinConfidence = 0.68;

    private static readonly IReadOnlyDictionary<string, string> Phrases = new Dictionary<string, string>
    {
        ["đọc lại đoạn vừa rồi"] = "Replay",
        ["cho con nghe lại đoạn vừa rồi"] = "Replay",
        ["kể lại đoạn đó đi"] = "Replay",
        ["vì sao đom đóm không phát sáng"] = "ExplainFireflies",
        ["tại sao đom đóm không sáng nữa"] = "ExplainFireflies",
        ["sao đom đóm lại tắt đèn"] = "ExplainFireflies"
    };

    public static (string Intent, string Response) Resolve(string transcript, double? confidence, bool hasHeardExplanation)
    {
        if (confidence is not (>= MinConfidence and <= 1))
            return ("Unknown", "Fallback");

        var phrase = Regex.Replace(transcript.Normalize(NormalizationForm.FormC).ToLowerInvariant(), @"[^\p{L}\p{M}]+", " ").Trim();
        return Phrases.GetValueOrDefault(phrase) switch
        {
            "Replay" => ("Replay", "ReplayPrevious"),
            "ExplainFireflies" when hasHeardExplanation => ("ExplainFireflies", "FirefliesExplanation"),
            "ExplainFireflies" => ("ExplainFireflies", "Fallback"),
            _ => ("Unknown", "Fallback")
        };
    }

    public static void SelfTest()
    {
        if (Resolve("Cho con nghe lại đoạn vừa rồi!", 0.91, false) != ("Replay", "ReplayPrevious") ||
            Resolve("Tại sao đom đóm không sáng nữa?", 0.85, true) != ("ExplainFireflies", "FirefliesExplanation") ||
            Resolve("Sao đom đóm lại tắt đèn?", 0.85, false) != ("ExplainFireflies", "Fallback") ||
            Resolve("Sao đom đóm lại tắt đèn?", 0.42, true) != ("Unknown", "Fallback") ||
            Resolve("Kể lại đoạn đó đi.", null, true) != ("Unknown", "Fallback") ||
            Resolve("Sao con cú có cánh?", 0.96, true) != ("Unknown", "Fallback"))
            throw new InvalidOperationException("NARRATIVE_INTENT_TRIAL_FAILED");
    }
}
