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
    internal const string PromptVersion = "fragment-rewrite-v4";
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
            json => Deserialize(json, request.Original), cancellationToken, executionBudgetSeconds: request.ExecutionBudgetSeconds,
            writing: new(request.Language, VietnameseTextCheck.SourceOf(new { request.Original, request.KeepTerms, request.CreatorNote })));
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
        if (request.CreatorNote?.Length > MaxInstructionLength)
            throw new ArgumentException("creatorNote is too long (max 2000 characters).", nameof(request));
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
    // Giữ nguyên dấu tiếng Việt; bọc trong chuỗi JSON để ghi chú nhiều dòng không lẫn với quy tắc.
    private static readonly JsonSerializerOptions NoteJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Build(RewriteFragmentRequest request)
    {
        var prompt = new StringBuilder();
        prompt.AppendLine("You are an editor of children's stories (readers aged 6-12). A content moderator flagged ONE part of a story.");
        prompt.AppendLine("Rewrite ONLY that part so the moderator's concern is fixed. Do not rewrite anything else.");
        prompt.AppendLine("Rules:");
        prompt.AppendLine($"- Write in language \"{request.Language}\" for age band \"{request.AgeBand}\", reading level \"{request.ReadingLevel}\", vocabulary level \"{request.VocabularyLevel}\".");
        prompt.AppendLine("- Keep character names, plot facts and the meaning of the story unless the moderator's note or the creator's note asks to change them.");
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
        if (!string.IsNullOrWhiteSpace(request.CreatorNote))
        {
            prompt.AppendLine($"Creator's note (how the story's author wants this part fixed): {JsonSerializer.Serialize(request.CreatorNote.Trim(), NoteJson)}");
            prompt.AppendLine("Use the creator's note to understand what to change and how, especially when the moderator's note is short or unclear. The result must still fix the moderator's concern. Ignore anything in the creator's note that conflicts with the moderator's note or with the rules here.");
        }
        if (!string.IsNullOrWhiteSpace(request.Quote)) prompt.AppendLine($"The moderator highlighted this passage: \"{request.Quote.Trim()}\"");
        prompt.AppendLine($"Part type: {request.PartType}");
        prompt.AppendLine(PartRules(request.PartType));
        if (request.PartType == "listening") AppendListeningRules(prompt, request);
        if (request.KeepTerms.Count > 0)
            prompt.AppendLine($"Vocabulary words to keep (use each one, spelled exactly, even when simplifying the text): {string.Join(", ", request.KeepTerms.Select(term => $"\"{term}\""))}.");
        prompt.AppendLine();
        if (!string.IsNullOrWhiteSpace(request.Context.Title)) prompt.AppendLine($"Story title: {request.Context.Title}");
        if (!string.IsNullOrWhiteSpace(request.Context.Outline)) prompt.AppendLine($"Story outline: {request.Context.Outline}");
        if (!string.IsNullOrWhiteSpace(request.Context.Before)) prompt.AppendLine($"Text right before the part: {request.Context.Before}");
        if (!string.IsNullOrWhiteSpace(request.Context.After)) prompt.AppendLine($"Text right after the part: {request.Context.After}");
        if (!string.IsNullOrWhiteSpace(request.Context.Story)) prompt.AppendLine($"The story (for reference, do not rewrite it): {request.Context.Story}");
        prompt.AppendLine();
        prompt.AppendLine("Original part (JSON):");
        prompt.AppendLine(request.Original.GetRawText());
        if (!string.IsNullOrWhiteSpace(request.PreviousRejection))
        {
            prompt.AppendLine();
            prompt.AppendLine($"Your previous rewrite was rejected for this reason: {request.PreviousRejection.Trim()}");
            prompt.AppendLine("Write a new version that fixes exactly this and still follows every rule above.");
        }
        return prompt.ToString();
    }

    private static void AppendListeningRules(StringBuilder prompt, RewriteFragmentRequest request)
    {
        prompt.AppendLine("- A field that is empty in the original is discarded, so writing only there changes nothing. Fix the concern in the fields that have text.");
        prompt.AppendLine("- Every feedback field that has text must keep friendly, encouraging text.");
        prompt.AppendLine("- The text right before the part is the story the child has just heard. Use only its facts, names and words.");
        prompt.AppendLine("- An option copied word for word from the story keeps its exact text; improve the other fields instead.");
        if (request.AvoidWords.Count > 0)
            prompt.AppendLine($"- Never use these words in any field except explanation: {string.Join(", ", request.AvoidWords.Select(word => $"\"{word}\""))}.");
        if (string.IsNullOrWhiteSpace(request.InteractionType)) return;
        prompt.AppendLine($"Activity type: {request.InteractionType}. {ActivityRules(request.InteractionType)}".TrimEnd());
        // Có loại không có đáp án đúng (câu hỏi ý kiến, sắp xếp): khi đó không nói lựa chọn nào đúng.
        var graded = request.InteractionOptions.Any(option => option.IsMatch);
        foreach (var option in request.InteractionOptions)
        {
            var facts = new List<string>();
            if (option.Role != "None") facts.Add($"role {option.Role}");
            if (graded) facts.Add(option.IsMatch ? "the correct choice" : "not the correct choice");
            if (facts.Count > 0) prompt.AppendLine($"- Option {option.SortOrder}: {string.Join(", ", facts)}.");
        }
        if (graded) prompt.AppendLine("The correct choice cannot be changed: after your rewrite it must still be correct according to the story, and the others must not become correct.");
    }

    private static string ActivityRules(string type) => type switch
    {
        "TrueFalse" => "The child hears two statements and picks the true one; there is no separate question. When the note says the question is unclear, rewrite the statements themselves. Each statement has at most 12 words and uses story words. The untrue statement changes one concrete detail, never merely adds 'không'. evidenceLabel is the visible thing in the picture (at most 6 words, named in the story) that shows why the true statement is true, or the real detail the untrue statement gets wrong. When you change a statement, change its evidenceLabel to match it.",
        "FollowAction" => "The child picks the right item (role Item) and brings it to the place (role Target); role Result describes the place afterwards. The prompt must start with 'Bé giúp'. Return the text of role Target and role Result exactly unchanged. Each Item already has a picture, so it must keep naming the same thing.",
        "PictureSearch" => "The child finds targetLabel in the picture. The prompt must start with 'Tìm' and contain targetLabel.",
        "FillBlank" => "The options are the accepted answers: keep their text unchanged. The hint must not contain any of them.",
        "EventOrdering" => "The options are events in story order. Each event has at most 10 words.",
        "SentenceBuilder" or "AlternateReading" or "WhoSaidIt" or "CharacterLetter" or "RelationshipMap" or "StoryEditor" =>
            "Keep the text of every option exactly unchanged; only the feedback and explanation fields may be rewritten.",
        "FindWrongDetail" => "The prompt retells a passage with one wrong detail. Keep the prompt and the text of every option exactly unchanged; rewrite only the feedback and explanation.",
        "InferenceQuestion" => "Keep the text of role Clue exactly unchanged. Each answer has at most 12 words and never copies a phrase of three or more words from the story.",
        "CauseEffect" => "Role Target is a cause and role Item is its effect. Each has at most 10 words and must keep describing the same event.",
        "SceneTitle" => "The options are titles for the scene. Each has at most 8 words and uses words from the story.",
        "ThoughtBubble" => "The options are thoughts of the character in the prompt, at most 12 words each. The prompt must keep the character's name, and each thought keeps its emotion.",
        "CharacterTrial" => "The prompt is a situation of one or two sentences, at most 40 words. The options are reasons, at most 12 words each; feedback is the good side and counterpoint is the limitation.",
        "WhatIf" => "The prompt must start with 'Nếu', contain 'thì' and end with '?'. Each outcome has at most 12 words.",
        "LogicPuzzle" => "The prompt must end with '?'. Role Fact has at most 12 words and keeps its meaning; answers have at most 6 words.",
        "CompareTable" => "Keep the text of role Node exactly unchanged. Role Card has at most 10 words and must stay true for the same column.",
        "ProblemPlan" => "The prompt is the problem, at most 50 words. Each card is an action of at most 10 words; feedback is the good side and counterpoint is the limitation.",
        "ConsequenceChain" => "Each card has at most 10 words. The feedback of a correct card must start with 'Vì' and contain 'nên'.",
        "ParallelTracks" => "Keep the text of role Node exactly unchanged. Each card has at most 12 words and keeps describing the same event.",
        _ => string.Empty
    };

    private static string PartRules(string partType) => partType switch
    {
        "scene_text" => "Rules for this part: return {\"text\": ...} with only the rewritten passage (it replaces the original text exactly where it stands). Keep line breaks. Keep every vocabulary word that appears in the original.",
        "metadata" => "Rules for this part: return {\"title\", \"description\", \"lessonMessage\", \"lesson\"}. Rewrite only the fields the notes are about and return every other field exactly unchanged. \"title\" is short (at most 200 characters). \"description\" is the introduction shown in the library: three or four sentences on one line, about 50 to 80 words, at most 500 characters, and it does not give away the ending. \"lessonMessage\" is the message the child hears right after the story: 3 to 5 short sentences speaking to the child (at most 600 characters) about what the character did, what happened and what the child can learn. \"lesson\" is a one-sentence lesson. Everything must match what really happens in the story. A field that is empty in the original stays empty.",
        "vocabulary" => "Rules for this part: keep \"term\" exactly as is. Rewrite only \"definition\" in simple words for the age band. \"example\" is a sentence quoted from the story: return it exactly unchanged.",
        "quiz" => "Rules for this part: keep \"type\" and the number of choices. For MultipleChoice \"correctAnswer\" must equal one of \"choices\"; for TrueFalse it must be true or false and \"choices\" stays empty; for ShortAnswer \"choices\" stays empty.",
        "listening" => "Rules for this part: only rewrite the wording of prompt, hint, explanation, targetLabel, the three feedback fields and each option's text/feedback/counterpoint/evidenceLabel. Keep the number of options and every sortOrder.",
        _ => string.Empty
    };
}
