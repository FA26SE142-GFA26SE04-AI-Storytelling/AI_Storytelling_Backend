using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.Moderation.Services;

/// <summary>Mã lỗi của AI gợi ý sửa mục lỗi; đồng thời là khóa trong <c>UserFacingMessages</c>.</summary>
public static class AiFixErrors
{
    public const string PartNotSupported = "AI_FIX_PART_NOT_SUPPORTED";
    public const string AttemptsExhausted = "AI_FIX_ATTEMPTS_EXHAUSTED";
    public const string QuoteNotFound = "AI_FIX_QUOTE_NOT_FOUND";
    public const string Unavailable = "AI_FIX_UNAVAILABLE";
    public const string MediaNotReady = "AI_FIX_MEDIA_NOT_READY";
    public const string RevisionRequired = "AI_FIX_REVISION_REQUIRED";
    public const string TargetChanged = "AI_FIX_TARGET_CHANGED";
    public const string SafetyRejected = "AI_FIX_SAFETY_REJECTED";

    public static ConflictException Conflict(string code) => new(code, code);
}

/// <summary>Một đoạn chữ của cảnh (hoặc cả cảnh khi Moderator không chọn câu trích).</summary>
public sealed record SceneTextFragment(string Text);
/// <param name="Description">Mô tả ở thư viện, lưu ở truyện. Null: truyện chưa có, hoặc gợi ý tạo trước khi có trường này.</param>
/// <param name="LessonMessage">Bài học bé nghe sau khi đọc xong. Null như trên.</param>
/// <param name="Lesson">Câu bài học ngắn; chỉ dùng khi truyện không có <paramref name="LessonMessage"/>.</param>
public sealed record MetadataFragment(string Title, string? Description = null, string? LessonMessage = null, string? Lesson = null);
/// <summary>Từ (<c>Term</c>) luôn giữ nguyên; chỉ giải nghĩa và ví dụ được viết lại.</summary>
public sealed record VocabularyFragment(string Term, string Definition, string? Example);
public sealed record QuizFragment(string Type, string Question, List<string>? Choices, string CorrectAnswer, string? Hint, string? Explanation);
/// <param name="EvidenceLabel">Chỉ câu đúng/sai: chi tiết trong tranh được chỉ vào khi nói đáp án; phải khớp câu nhận định.</param>
public sealed record ListeningOptionFragment(int SortOrder, string Text, string? Feedback, string? Counterpoint, string? EvidenceLabel = null);
/// <summary>Chỉ phần chữ của tương tác nghe; loại, neo, đáp án đúng/sai và cấu trúc giữ nguyên.</summary>
public sealed record ListeningFragment(string? Prompt, string? Hint, string? Explanation, string? TargetLabel,
    string? MatchFeedback, string? NoMatchFeedback, string? WaitFeedback, List<ListeningOptionFragment> Options);

/// <summary>Từ vựng của bản nháp: scene_text mới không được làm mất chúng.</summary>
public sealed record FragmentRules(IReadOnlyCollection<string> ProtectedTerms);

/// <summary>Phần AI trả (hoặc Creator sửa) không đúng khuôn của phần gốc. Thông điệp là tiếng Việt, hiển thị được cho Creator.</summary>
public sealed class FragmentInvalidException(string message) : Exception(message);

/// <summary>Hình dạng JSON của năm loại phần được AI gợi ý sửa, cùng các kiểm tra thuần (không DB, dễ test).</summary>
public static class FindingFragments
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        // Giữ nguyên tiếng Việt có dấu trong JSON lưu DB (không escape \uXXXX).
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static readonly IReadOnlyList<string> SupportedParts =
    [
        PublicReviewRequirements.SceneTextPart, PublicReviewRequirements.VocabularyPart, PublicReviewRequirements.QuizPart,
        PublicReviewRequirements.ListeningPart, PublicReviewRequirements.MetadataPart
    ];

    private const string NoChange = "AI chưa thay đổi nội dung nào.";

    public static bool IsSupported(string partType) => SupportedParts.Contains(partType);

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);

    public static T Read<T>(string json) where T : class =>
        JsonSerializer.Deserialize<T>(json, Json) ?? throw new JsonException("Empty fragment.");

    public static string Clean(string? value) => (value ?? string.Empty).Trim();

    public static string? Opt(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static FragmentInvalidException Invalid(string message) => new(message);

    /// <summary>
    /// Đưa JSON đã đọc từ jsonb (Postgres có thể đổi thứ tự khóa / khoảng trắng) về dạng chuẩn để so sánh bằng chuỗi.
    /// </summary>
    public static string Canonical(string partType, string json)
    {
        try
        {
            return partType switch
            {
                PublicReviewRequirements.SceneTextPart => Serialize(Read<SceneTextFragment>(json)),
                PublicReviewRequirements.MetadataPart => Serialize(CanonMetadata(Read<MetadataFragment>(json))),
                PublicReviewRequirements.VocabularyPart => Serialize(Read<VocabularyFragment>(json)),
                PublicReviewRequirements.QuizPart => Serialize(Read<QuizFragment>(json)),
                PublicReviewRequirements.ListeningPart => Serialize(Read<ListeningFragment>(json)),
                _ => throw Invalid("Loại phần này chưa được hỗ trợ.")
            };
        }
        catch (JsonException) { throw Invalid("Dữ liệu không đúng định dạng của phần này."); }
    }

    /// <summary>
    /// Kiểm <paramref name="candidateJson"/> theo khuôn của <paramref name="originalJson"/> và trả JSON chuẩn hóa để lưu.
    /// Ném <see cref="FragmentInvalidException"/> khi sai khuôn hoặc không đổi gì.
    /// </summary>
    public static string Normalize(string partType, string originalJson, string candidateJson, FragmentRules rules)
    {
        try
        {
            return partType switch
            {
                PublicReviewRequirements.SceneTextPart => Serialize(Scene(Read<SceneTextFragment>(originalJson), Read<SceneTextFragment>(candidateJson), rules)),
                PublicReviewRequirements.MetadataPart => Serialize(Metadata(Read<MetadataFragment>(originalJson), Read<MetadataFragment>(candidateJson))),
                PublicReviewRequirements.VocabularyPart => Serialize(Vocabulary(Read<VocabularyFragment>(originalJson), Read<VocabularyFragment>(candidateJson))),
                PublicReviewRequirements.QuizPart => Serialize(Quiz(Read<QuizFragment>(originalJson), Read<QuizFragment>(candidateJson))),
                PublicReviewRequirements.ListeningPart => Serialize(Listening(Read<ListeningFragment>(originalJson), Read<ListeningFragment>(candidateJson))),
                _ => throw Invalid("Loại phần này chưa được hỗ trợ.")
            };
        }
        catch (JsonException) { throw Invalid("Dữ liệu không đúng định dạng của phần này."); }
    }

    private static SceneTextFragment Scene(SceneTextFragment original, SceneTextFragment candidate, FragmentRules rules)
    {
        var before = Clean(original.Text);
        var text = Clean(candidate.Text);
        if (text.Length == 0) throw Invalid("Đoạn văn mới không được để trống.");
        if (text.Length > Math.Max(2000, before.Length * 3)) throw Invalid("Đoạn văn mới quá dài so với đoạn gốc.");
        if (text == before) throw Invalid(NoChange);
        foreach (var term in rules.ProtectedTerms)
            if (before.Contains(term, StringComparison.OrdinalIgnoreCase) && !text.Contains(term, StringComparison.OrdinalIgnoreCase))
                throw Invalid($"Đoạn văn mới phải giữ từ vựng \"{term}\".");
        return new(text);
    }

    private static MetadataFragment Metadata(MetadataFragment original, MetadataFragment candidate)
    {
        // Gốc chưa có phần nào thì không thêm phần đó; AI để trống thì giữ chữ gốc.
        static string? Field(string? was, string? now) => Opt(was) is null ? null : Opt(now) ?? Opt(was);
        var result = new MetadataFragment(Clean(candidate.Title), OneLine(Field(original.Description, candidate.Description)),
            Field(original.LessonMessage, candidate.LessonMessage), Field(original.Lesson, candidate.Lesson));
        if (result.Title.Length is 0 or > StoryVersion.TitleMaxLength) throw Invalid($"Tiêu đề cần có nội dung và tối đa {StoryVersion.TitleMaxLength} ký tự.");
        if (result.Description?.Length > Story.DescriptionMaxLength) throw Invalid($"Mô tả truyện tối đa {Story.DescriptionMaxLength} ký tự.");
        if (result.LessonMessage?.Length > StoryVersion.LessonMessageMaxLength) throw Invalid($"Bài học cho bé tối đa {StoryVersion.LessonMessageMaxLength} ký tự.");
        if (result.Lesson?.Length > 1000) throw Invalid("Bài học tối đa 1000 ký tự.");
        if (result == new MetadataFragment(Clean(original.Title), OneLine(Opt(original.Description)), Opt(original.LessonMessage), Opt(original.Lesson)))
            throw Invalid(NoChange);
        return result;
    }

    private static string? OneLine(string? text) =>
        text is null ? null : string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Phần để trống luôn là null, để gợi ý lưu dạng cũ ("lesson": "") so sánh được với dạng mới.</summary>
    private static MetadataFragment CanonMetadata(MetadataFragment x) =>
        new(x.Title ?? string.Empty, Opt(x.Description), Opt(x.LessonMessage), Opt(x.Lesson));

    /// <summary>Thông tin chung của một phiên bản. Có "Bài học cho bé" thì không kèm câu bài học ngắn.</summary>
    public static MetadataFragment MetadataOf(StoryVersion version, Story story) => CanonMetadata(new(version.Title, story.Description,
        version.LessonMessage, version.LessonMessage is null ? version.Lesson : null));

    private static VocabularyFragment Vocabulary(VocabularyFragment original, VocabularyFragment candidate)
    {
        if (!string.Equals(Clean(candidate.Term), Clean(original.Term), StringComparison.OrdinalIgnoreCase))
            throw Invalid("Không được đổi từ cần giải nghĩa.");
        var definition = Clean(candidate.Definition);
        if (definition.Length == 0 || definition.Length > 500) throw Invalid("Giải nghĩa cần có nội dung và tối đa 500 ký tự.");
        var example = Opt(original.Example) is null ? null : Opt(candidate.Example);
        if (example is { Length: > 500 }) throw Invalid("Ví dụ tối đa 500 ký tự.");
        if (definition == Clean(original.Definition) && example == Opt(original.Example)) throw Invalid(NoChange);
        return new(original.Term, definition, example);
    }

    private static QuizFragment Quiz(QuizFragment original, QuizFragment candidate)
    {
        var type = Clean(original.Type);
        if (!string.Equals(Clean(candidate.Type), type, StringComparison.OrdinalIgnoreCase)) throw Invalid("Không được đổi loại câu hỏi.");
        var question = Clean(candidate.Question);
        if (question.Length == 0 || question.Length > 500) throw Invalid("Câu hỏi cần có nội dung và tối đa 500 ký tự.");
        var answer = Clean(candidate.CorrectAnswer);
        List<string>? choices;
        switch (type.ToLowerInvariant())
        {
            case "multiplechoice":
                choices = (candidate.Choices ?? []).Select(Clean).ToList();
                if (choices.Count != (original.Choices?.Count ?? 0) || choices.Count < 2)
                    throw Invalid("Số lựa chọn phải giữ nguyên.");
                if (choices.Any(x => x.Length == 0 || x.Length > 200) || choices.Select(x => x.ToLowerInvariant()).Distinct().Count() != choices.Count)
                    throw Invalid("Các lựa chọn phải khác nhau, mỗi lựa chọn có nội dung (tối đa 200 ký tự).");
                answer = choices.FirstOrDefault(x => string.Equals(x, answer, StringComparison.OrdinalIgnoreCase))
                    ?? throw Invalid("Đáp án đúng phải là một trong các lựa chọn.");
                break;
            case "truefalse":
                choices = null;
                if (!bool.TryParse(answer, out var truth)) throw Invalid("Đáp án câu đúng/sai phải là true hoặc false.");
                answer = truth ? "true" : "false";
                break;
            case "shortanswer":
                choices = null;
                if (answer.Length == 0 || answer.Length > 200) throw Invalid("Đáp án cần có nội dung và tối đa 200 ký tự.");
                break;
            default:
                throw Invalid("Loại câu hỏi này chưa được hỗ trợ.");
        }
        // Gốc chưa có gợi ý / giải thích thì không thêm mới.
        var hint = Opt(original.Hint) is null ? null : Opt(candidate.Hint);
        var explanation = Opt(original.Explanation) is null ? null : Opt(candidate.Explanation);
        if (hint is { Length: > 500 } || explanation is { Length: > 500 }) throw Invalid("Gợi ý và giải thích tối đa 500 ký tự.");
        var result = new QuizFragment(original.Type, question, choices, answer, hint, explanation);
        var baseline = new QuizFragment(original.Type, Clean(original.Question), original.Choices, Clean(original.CorrectAnswer), Opt(original.Hint), Opt(original.Explanation));
        if (Serialize(result) == Serialize(baseline)) throw Invalid(NoChange);
        return result;
    }

    private static ListeningFragment Listening(ListeningFragment original, ListeningFragment candidate)
    {
        string? Field(string? was, string? now, string label)
        {
            if (Opt(was) is null) return null; // gốc để trống thì giữ trống
            var value = Opt(now) ?? throw Invalid($"Thiếu nội dung cho {label}.");
            if (value.Length > 500) throw Invalid($"{label} tối đa 500 ký tự.");
            return value;
        }

        var wasOptions = (original.Options ?? []).OrderBy(x => x.SortOrder).ToList();
        if (candidate.Options?.Any(x => x is null) == true) throw Invalid("Lựa chọn không hợp lệ.");
        var nowOptions = (candidate.Options ?? []).OrderBy(x => x.SortOrder).ToList();
        if (nowOptions.Count != wasOptions.Count || !nowOptions.Select(x => x.SortOrder).SequenceEqual(wasOptions.Select(x => x.SortOrder)))
            throw Invalid("Số lượng và thứ tự các lựa chọn phải giữ nguyên.");
        var options = wasOptions.Zip(nowOptions, (was, now) =>
        {
            var text = Clean(now.Text);
            if (text.Length == 0 || text.Length > 300) throw Invalid("Mỗi lựa chọn cần có nội dung (tối đa 300 ký tự).");
            var evidence = Field(was.EvidenceLabel, now.EvidenceLabel, "chi tiết trong tranh");
            if (evidence is not null && ListeningInteractionRules.CountWords(evidence) > ListeningInteractionRules.TargetLabelMaxWords)
                throw Invalid($"Chi tiết trong tranh tối đa {ListeningInteractionRules.TargetLabelMaxWords} từ.");
            return new ListeningOptionFragment(was.SortOrder, text, Field(was.Feedback, now.Feedback, "phản hồi của lựa chọn"),
                Field(was.Counterpoint, now.Counterpoint, "ý ngược lại của lựa chọn"), evidence);
        }).ToList();

        var result = new ListeningFragment(
            Field(original.Prompt, candidate.Prompt, "câu dẫn"), Field(original.Hint, candidate.Hint, "gợi ý"),
            Field(original.Explanation, candidate.Explanation, "lời giải thích"), Field(original.TargetLabel, candidate.TargetLabel, "nhãn"),
            Field(original.MatchFeedback, candidate.MatchFeedback, "phản hồi khi đúng"), Field(original.NoMatchFeedback, candidate.NoMatchFeedback, "phản hồi khi chưa đúng"),
            Field(original.WaitFeedback, candidate.WaitFeedback, "phản hồi khi chờ"), options);
        var baseline = new ListeningFragment(Opt(original.Prompt), Opt(original.Hint), Opt(original.Explanation), Opt(original.TargetLabel),
            Opt(original.MatchFeedback), Opt(original.NoMatchFeedback), Opt(original.WaitFeedback),
            wasOptions.Select(x => new ListeningOptionFragment(x.SortOrder, Clean(x.Text), Opt(x.Feedback), Opt(x.Counterpoint), Opt(x.EvidenceLabel))).ToList());
        if (Serialize(result) == Serialize(baseline)) throw Invalid(NoChange);
        return result;
    }

    /// <summary>Mọi chuỗi trong JSON, mỗi chuỗi một dòng; dùng cho kiểm tra từ bị chặn và gửi kiểm tra an toàn.</summary>
    public static string TextOf(string json)
    {
        using var document = JsonDocument.Parse(json);
        var text = new StringBuilder();
        Walk(document.RootElement, text);
        return text.ToString();
    }

    private static void Walk(JsonElement element, StringBuilder text)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String: text.Append(element.GetString()).Append('\n'); break;
            case JsonValueKind.Object: foreach (var property in element.EnumerateObject()) Walk(property.Value, text); break;
            case JsonValueKind.Array: foreach (var item in element.EnumerateArray()) Walk(item, text); break;
        }
    }

    /// <summary>Số lần <paramref name="fragment"/> xuất hiện nguyên văn (so sánh Ordinal, tính cả chồng lấn) trong <paramref name="content"/>.</summary>
    public static int CountExact(string content, string fragment, out int firstIndex)
    {
        firstIndex = -1;
        if (string.IsNullOrEmpty(fragment)) return 0;
        var count = 0;
        var from = 0;
        while (from <= content.Length - fragment.Length)
        {
            var index = content.IndexOf(fragment, from, StringComparison.Ordinal);
            if (index < 0) break;
            if (count == 0) firstIndex = index;
            count++;
            from = index + 1;
        }
        return count;
    }

    /// <summary>
    /// Câu trích của mục lỗi đã được gộp khoảng trắng khi lưu; tìm lại đoạn nguyên văn trong cảnh (khoảng trắng bất kỳ giữa các từ).
    /// </summary>
    public static string? SpanForQuote(string sceneText, string quote)
    {
        var words = quote.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return null;
        var match = Regex.Match(sceneText, string.Join(@"\s+", words.Select(Regex.Escape)), RegexOptions.CultureInvariant);
        return match.Success ? match.Value : null;
    }

    /// <summary>Chữ ngay trước và sau đoạn (tối đa <paramref name="window"/> ký tự mỗi bên) để AI hiểu ngữ cảnh.</summary>
    public static (string Before, string After) Surround(string content, int start, int length, int window = 300)
    {
        var from = Math.Max(0, start - window);
        var to = Math.Min(content.Length, start + length + window);
        return (content[from..start], content[(start + length)..to]);
    }

    /// <summary>Thay đoạn [start, start+length) bằng <paramref name="replacement"/>, giữ khoảng trắng đầu/cuối của đoạn gốc.</summary>
    public static string Splice(string content, int start, int length, string original, string replacement)
    {
        var lead = original[..(original.Length - original.TrimStart().Length)];
        var trail = original[original.TrimEnd().Length..];
        return content[..start] + lead + replacement + trail + content[(start + length)..];
    }
}
