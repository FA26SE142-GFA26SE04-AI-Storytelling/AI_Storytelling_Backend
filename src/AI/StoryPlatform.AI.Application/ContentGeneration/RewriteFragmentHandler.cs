using System.Text;
using System.Text.Json;
using StoryPlatform.AI.Application.Common;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Contracts.AI.Responses;

namespace StoryPlatform.AI.Application.ContentGeneration;

/// <summary>
/// Viết lại đúng một phần truyện bị Moderator đánh dấu. Chỉ trả đề xuất; Core kiểm tra an toàn và chỉ ghi khi Creator bấm Áp dụng.
/// </summary>
public sealed class RewriteFragmentHandler
{
    internal const string PromptVersion = "fragment-rewrite-v1";
    internal const int MaxExplanationLength = 500;
    private const int MaxInstructionLength = 2000;
    private static readonly HashSet<string> PartTypes = ["scene_text", "vocabulary", "quiz", "listening", "metadata"];

    private readonly StoryContentGenerationExecutor _executor;

    public RewriteFragmentHandler(StoryContentGenerationExecutor executor) => _executor = executor;

    public async Task<RewriteFragmentResponse> HandleAsync(RewriteFragmentRequest request, CancellationToken cancellationToken = default)
    {
        Validate(request);
        var generated = await _executor.ExecuteAsync(
            RewriteFragmentPrompt.Build(request), "fragment_rewrite_" + request.PartType, GenerationSchemas.FragmentRewrite(request.PartType),
            json => Deserialize(json, request.Original), cancellationToken, executionBudgetSeconds: request.ExecutionBudgetSeconds);
        return new RewriteFragmentResponse
        {
            RequestId = request.RequestId,
            Replacement = generated.Value.Replacement,
            Explanation = generated.Value.Explanation,
            Metadata = generated.Generation.ToMetadata(PromptVersion) with { AttemptCount = generated.AttemptCount }
        };
    }

    internal static void Validate(RewriteFragmentRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.RequestId)) throw new ArgumentException("requestId is required.", nameof(request));
        if (!PartTypes.Contains(request.PartType)) throw new ArgumentException("Unsupported part type.", nameof(request));
        if (request.Original.ValueKind != JsonValueKind.Object) throw new ArgumentException("original must be a JSON object.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.Instruction) || request.Instruction.Length > MaxInstructionLength)
            throw new ArgumentException("instruction is required (max 2000 characters).", nameof(request));
    }

    private sealed record Payload(JsonElement Replacement, string Explanation);

    /// <summary>replacement phải là object có đúng các trường của original (không thêm trường lạ); sai thì ném JsonException để executor thử lại.</summary>
    private static Payload Deserialize(string json, JsonElement original)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("replacement", out var replacement) || replacement.ValueKind != JsonValueKind.Object)
            throw new JsonException("The LLM returned no replacement object.");
        var known = original.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (replacement.EnumerateObject().Any(p => !known.Remove(p.Name)) || known.Count != 0)
            throw new JsonException("The replacement fields must match the original.");
        var explanation = document.RootElement.TryGetProperty("explanation", out var text) && text.ValueKind == JsonValueKind.String
            ? text.GetString()!.Trim() : string.Empty;
        if (explanation.Length > MaxExplanationLength) explanation = explanation[..MaxExplanationLength];
        return new Payload(replacement.Clone(), explanation);
    }
}

internal static class RewriteFragmentPrompt
{
    public static string Build(RewriteFragmentRequest request)
    {
        var prompt = new StringBuilder();
        prompt.AppendLine("You are an editor of children's stories (readers aged 6-12). A content moderator flagged ONE part of a story.");
        prompt.AppendLine("Rewrite ONLY that part so the moderator's concern is fixed. Do not rewrite anything else.");
        prompt.AppendLine("Rules:");
        prompt.AppendLine($"- Write in language \"{request.Language}\" for age band \"{request.AgeBand}\", reading level \"{request.ReadingLevel}\", vocabulary level \"{request.VocabularyLevel}\".");
        prompt.AppendLine("- Keep character names, plot facts and the meaning of the story unless the moderator's note requires changing them.");
        prompt.AppendLine("- Change as little as possible and keep the length close to the original.");
        prompt.AppendLine("- Never add violence, frightening or adult themes, links, phone numbers, email addresses or real personal information.");
        prompt.AppendLine("- Return the same JSON fields as the original part. Do not add fields. Keep identifiers and structure unchanged.");
        prompt.AppendLine("- Leave a field empty (\"\") when it is empty in the original.");
        prompt.AppendLine("- explanation: one or two short sentences in Vietnamese telling the creator what you changed and why (at most 500 characters).");
        prompt.AppendLine();
        prompt.AppendLine($"Severity: {request.Severity}.");
        if (string.Equals(request.Severity, "Safety", StringComparison.OrdinalIgnoreCase) && request.SafetyReasons.Count > 0)
            prompt.AppendLine($"Safety reasons: {string.Join(", ", request.SafetyReasons)}. Remove the unsafe element completely.");
        prompt.AppendLine($"Moderator's note: {request.Instruction.Trim()}");
        if (!string.IsNullOrWhiteSpace(request.Quote)) prompt.AppendLine($"The moderator highlighted this passage: \"{request.Quote.Trim()}\"");
        prompt.AppendLine($"Part type: {request.PartType}");
        prompt.AppendLine(PartRules(request.PartType));
        if (request.KeepTerms.Count > 0)
            prompt.AppendLine($"Vocabulary words to keep (use each one, spelled exactly, even when simplifying the text): {string.Join(", ", request.KeepTerms.Select(term => $"\"{term}\""))}.");
        prompt.AppendLine();
        if (!string.IsNullOrWhiteSpace(request.Context.Title)) prompt.AppendLine($"Story title: {request.Context.Title}");
        if (!string.IsNullOrWhiteSpace(request.Context.Outline)) prompt.AppendLine($"Story outline: {request.Context.Outline}");
        if (!string.IsNullOrWhiteSpace(request.Context.Before)) prompt.AppendLine($"Text right before the part: {request.Context.Before}");
        if (!string.IsNullOrWhiteSpace(request.Context.After)) prompt.AppendLine($"Text right after the part: {request.Context.After}");
        prompt.AppendLine();
        prompt.AppendLine("Original part (JSON):");
        prompt.AppendLine(request.Original.GetRawText());
        return prompt.ToString();
    }

    private static string PartRules(string partType) => partType switch
    {
        "scene_text" => "Rules for this part: return {\"text\": ...} with only the rewritten passage (it replaces the original text exactly where it stands). Keep line breaks. Keep every vocabulary word that appears in the original.",
        "metadata" => "Rules for this part: return {\"title\", \"lesson\"}. Keep the title short (at most 200 characters). If the lesson is empty in the original leave it empty.",
        "vocabulary" => "Rules for this part: keep \"term\" exactly as is. Rewrite \"definition\" (and \"example\" when the original has one) in simple words for the age band.",
        "quiz" => "Rules for this part: keep \"type\" and the number of choices. For MultipleChoice \"correctAnswer\" must equal one of \"choices\"; for TrueFalse it must be true or false and \"choices\" stays empty; for ShortAnswer \"choices\" stays empty.",
        "listening" => "Rules for this part: only rewrite the wording of prompt, hint, explanation, targetLabel, the three feedback fields and each option's text/feedback/counterpoint. Keep the number of options and every sortOrder.",
        _ => string.Empty
    };
}
