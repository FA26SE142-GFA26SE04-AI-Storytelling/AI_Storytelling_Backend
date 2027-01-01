using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using StoryPlatform.AI.Application.Common;
using StoryPlatform.AI.Application.CreatorAssistance;
using StoryPlatform.AI.Domain.Generation;

namespace StoryPlatform.AI.Application.ContentGeneration;

/// <summary>Ngôn ngữ của phần AI viết, và chữ người dùng đã nhập (được dùng lại dù lạ, ví dụ tên nhân vật).</summary>
internal readonly record struct WritingLanguage(string? Language, string Source);

/// <summary>
/// Chặn chữ tiếng Việt AI viết hỏng ("yáu", "búñt", "Dướì"): từ có dấu mà không ghép được thành âm tiết tiếng Việt.
/// Không phát hiện được từ đúng cấu tạo nhưng dùng sai nghĩa.
/// </summary>
public static partial class VietnameseTextCheck
{
    public const string ErrorCode = "AI_OUTPUT_BROKEN_VIETNAMESE";

    private const string Vowels = "aăâeêioôơuưy";

    private static readonly HashSet<string> Rimes = Words("""
        a ac ach ai am an ang anh ao ap at au ay ăc ăm ăn ăng ăp ăt âc âm ân âng âp ât âu ây e ec em en eng eo ep et
        ê êch êm ên êng ênh êp êt êu i ia ich iêc iêm iên iêng iêp iêt iêu im in inh ip it iu
        o oa oac oach oai oam oan oang oanh oao oap oat oay oăc oăm oăn oăng oăt oc oe oem oen oeo oet oi om on ong ooc oong op ot
        ô ôc ôi ôm ôn ông ôông ôp ôt ơ ơi ơm ơn ơng ơp ơt
        u ua uâc uân uâng uât uây uc uê uêch uên uênh uêu ui um un ung uơ uôc uôi uôm uôn uông uôt up ut uy uya uych uyên uyêt
        uyn uynh uyp uyt uyu ư ưa ưc ưi ưm ưn ưng ươc ươi ươm ươn ương ươp ươt ươu ưt ưu
        y ych yêm yên yêng yêt yêu ym ynh yt
        """);

    /// <summary>Vần đứng sau "qu".</summary>
    private static readonly HashSet<string> RimesAfterQu = Words("""
        a ac ach ai am an ang anh ao ap at au ay ăc ăm ăn ăng ăp ăt âc âm ân âng ât âu ây e en eo et
        ê êch ên ênh êt êu i it o oc ôc ôi ông ơ ơi ơn ơt ươ ưng y ych yên yêt ynh yt yu
        """);

    /// <summary>Ném <see cref="JsonException"/> để bộ chạy gọi lại AI; không kèm nội dung truyện.</summary>
    public static void Ensure(string? language, string source, string json)
    {
        if (!IsVietnamese(language)) return;
        using var document = JsonDocument.Parse(json);
        HashSet<string>? typed = null;
        foreach (var text in Texts(document.RootElement))
            foreach (var word in BrokenWords(text))
                if (!(typed ??= WordPattern().Matches(source.Normalize(NormalizationForm.FormC))
                        .Select(match => match.Value.ToLowerInvariant()).ToHashSet()).Contains(word.ToLowerInvariant()))
                    throw new JsonException(ErrorCode);
    }

    /// <summary>Cho các bước không có bộ chạy riêng: chữ hỏng thì gọi AI thêm đúng một lần, vẫn hỏng thì báo lỗi để không lưu.</summary>
    public static async Task<LlmGenerationResult> RetryOnceAsync(string? language, string source, Func<Task<LlmGenerationResult>> generate)
    {
        for (var attempt = 1; ; attempt++)
        {
            var result = await generate();
            try
            {
                Ensure(language, source, result.Content);
                return result;
            }
            catch (JsonException error)
            {
                // JSON hỏng vì lý do khác: để nơi gọi tự kiểm tra như trước.
                if (error.Message != ErrorCode) return result;
                if (attempt == 2) throw new AssistanceOutputException("AI_OUTPUT_INVALID");
            }
        }
    }

    /// <summary>Câu dặn thêm vào lời nhắc của các bước viết tiếng Việt.</summary>
    public static string PromptRule(string? language) => !IsVietnamese(language) ? string.Empty :
        "\nVietnamese spelling: write every accented letter directly as one character (ê, ơ, ữ, ậ). Never write character codes or separate combining marks. " +
        "Every word must be a correctly spelled Vietnamese word with exactly the right diacritics.";

    /// <summary>Gom mọi chữ trong dữ liệu người dùng gửi lên.</summary>
    public static string SourceOf<T>(T input) => string.Join('\n', Texts(JsonSerializer.SerializeToElement(input, JsonDefaults.Options)));

    public static string? FirstBrokenWord(string text) => BrokenWords(text).FirstOrDefault();

    private static bool IsVietnamese(string? language) => language?.StartsWith("vi", StringComparison.OrdinalIgnoreCase) == true;

    private static IEnumerable<string> BrokenWords(string text) =>
        WordPattern().Matches(text.Normalize(NormalizationForm.FormC)).Select(match => match.Value).Where(IsBroken);

    private static IEnumerable<string> Texts(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => [element.GetString()!],
        JsonValueKind.Array => element.EnumerateArray().SelectMany(Texts),
        JsonValueKind.Object => element.EnumerateObject().SelectMany(property => Texts(property.Value)),
        _ => []
    };

    /// <summary>Tiếng kêu kéo dài bằng một chữ cuối viết thêm ("Áa", "Mèoo", "Hừmm") thì xét từ khi bỏ chữ đó.</summary>
    private static bool IsBroken(string word) => IsBrokenAsWritten(word) && !(EndsStretched(word) && !IsBrokenAsWritten(word[..^1]));

    private static bool EndsStretched(string word)
    {
        if (word.Length < 2) return false;
        var pair = word[^2..].ToLowerInvariant();
        return pair[1] == pair[0] || pair[1..] == string.Concat(pair[..1].Normalize(NormalizationForm.FormD).Where(c => !IsTone(c))).Normalize(NormalizationForm.FormC);
    }

    private static bool IsBrokenAsWritten(string original)
    {
        // Chữ i không chấm không có trong tiếng Việt và mắt thường khó nhận ra.
        if (original.Contains('ı')) return true;
        // Từ chỉ có chữ không dấu có thể là tên riêng hoặc tiếng nước ngoài.
        if (original.All(char.IsAscii)) return false;

        // "Ồồồ", "Vùuuu": tiếng kêu kéo dài được tính như một chữ.
        var word = original.ToLowerInvariant();
        var tones = StretchedLetter().Replace(word, "$1").Normalize(NormalizationForm.FormD).Where(IsTone).ToArray();
        if (tones.Length > 1) return true;
        var letters = StretchedLetter().Replace(string.Concat(word.Normalize(NormalizationForm.FormD).Where(c => !IsTone(c))).Normalize(NormalizationForm.FormC), "$1");
        if (letters.Any(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark)) return true;
        // Chữ Latin nước ngoài (Zoë) thì bỏ qua, trừ khi lại mang dấu thanh tiếng Việt.
        if (letters.Any(c => !char.IsAsciiLetter(c) && c != 'đ' && !Vowels.Contains(c))) return tones.Length > 0;

        // Chữ cái đứng riêng (ă, â) trong bài học chữ.
        if (letters.Length == 1) return false;

        var start = letters.IndexOfAny(Vowels.ToCharArray());
        if (start < 0) return tones.Length > 0;
        // Nhiều âm tiết viết liền (café, Đắklắk) không phải từ thuần Việt.
        if (SeveralSyllables().IsMatch(letters)) return false;

        var onset = letters[..start];
        var rime = letters[start..];
        // Tên địa danh Tây Nguyên: Đắk, Lắk.
        if (rime.EndsWith('k')) rime = rime[..^1] + "c";
        var valid = onset switch
        {
            "q" => rime[0] == 'u' && RimesAfterQu.Contains(rime[1..]),
            "g" when rime[0] == 'i' => Rimes.Contains(rime) || Rimes.Contains(rime[1..]),
            _ => Rimes.Contains(rime)
        };
        // Âm tiết đóng bằng p, t, c, ch chỉ mang dấu sắc hoặc nặng.
        return !valid || (tones.Length == 1 && tones[0] is not ('\u0301' or '\u0323') && ClosedSyllable().IsMatch(rime));
    }

    /// <summary>Huyền, sắc, ngã, hỏi, nặng.</summary>
    private static bool IsTone(char c) => c is '\u0300' or '\u0301' or '\u0303' or '\u0309' or '\u0323';

    private static HashSet<string> Words(string list) =>
        list.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    // Chỉ chữ Latin: chữ Trung, Nga… dính liền đã có ForeignScriptCheck lo.
    [GeneratedRegex(@"[A-Za-z\u00C0-\u00D6\u00D8-\u00F6\u00F8-\u024F\u1E00-\u1EFF][A-Za-z\u00C0-\u00D6\u00D8-\u00F6\u00F8-\u024F\u1E00-\u1EFF\p{M}]*")]
    private static partial Regex WordPattern();

    [GeneratedRegex(@"(.)\1{2,}")]
    private static partial Regex StretchedLetter();

    [GeneratedRegex("[aăâeêioôơuưy][^aăâeêioôơuưy]+[aăâeêioôơuưy]")]
    private static partial Regex SeveralSyllables();

    [GeneratedRegex("(p|t|c|ch)$")]
    private static partial Regex ClosedSyllable();
}
