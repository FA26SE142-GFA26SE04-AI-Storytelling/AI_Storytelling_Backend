using System.Text;
using System.Text.RegularExpressions;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

/// <summary>
/// Dựng hướng dẫn cách kể cho TTS theo từng đoạn (phương án B của Gate 0: TTS kèm ngữ cảnh), bằng luật tất định,
/// không gọi LLM. Chỉ mô tả giọng điệu; không chứa nội dung truyện hay dữ liệu của trẻ, không đổi văn bản gốc.
/// </summary>
public static partial class NarrationDirection
{
    public const int MaxLength = 400;

    /// <summary>Cách kể chung, không theo cảm xúc của đoạn. Bài học và câu đố dùng riêng câu này để các đáp án đều được đọc như nhau.</summary>
    public const string Base =
        "Kể tự nhiên, ấm áp cho trẻ 6 đến 10 tuổi, ngắt ở dấu câu. Giữ một giọng kể nhất quán; không kịch tính quá mức.";
    private const string Opening = "Đây là phần mở đầu: giới thiệu chậm rãi, gợi tò mò.";
    private const string Ending = "Đây là phần kết: chậm dần, êm và trọn vẹn.";
    private const string Dialogue = "Có lời thoại: đổi sắc giọng nhẹ cho nhân vật nhưng vẫn là cùng người kể, không đọc dấu câu thành lời.";

    private static readonly (string Direction, string[] Words)[] Moods =
    [
        ("Đoạn này hồi hộp: hạ giọng, chậm lại, ngừng nhẹ trước chi tiết quan trọng.",
            ["sợ", "sợ hãi", "run", "run run", "hồi hộp", "lo lắng", "lo sợ", "giật mình", "rùng mình", "tối om", "run rẩy"]),
        ("Đoạn này buồn: giọng nhẹ, chậm, dịu dàng.",
            ["buồn", "khóc", "nước mắt", "thất vọng", "cô đơn", "nhớ mẹ", "tủi thân", "rơm rớm"]),
        ("Đoạn này bất ngờ: nhấn nhẹ vào chi tiết bất ngờ rồi ngừng một chút.",
            ["bất ngờ", "ngạc nhiên", "bỗng", "bỗng nhiên", "đột nhiên", "sững sờ"]),
        ("Đoạn này vui: giọng tươi sáng, nhịp hơi nhanh.",
            ["vui", "vui vẻ", "cười", "reo", "reo hò", "hớn hở", "hạnh phúc", "thích thú", "nhảy cẫng"]),
    ];

    [GeneratedRegex(@"[“”""]|(^|\n)\s*[-–—]\s*\S", RegexOptions.CultureInvariant)]
    private static partial Regex DialogueRegex();

    public static string ForScene(string segmentText, string sceneText, bool isFirstScene, bool isLastScene)
    {
        var builder = new StringBuilder(Base);
        if (isFirstScene) builder.Append(' ').Append(Opening);
        else if (isLastScene) builder.Append(' ').Append(Ending);

        // Ưu tiên cảm xúc của chính đoạn; đoạn trung tính thì giữ giọng thường thay vì mượn cảm xúc của cả cảnh.
        var mood = MoodOf(segmentText);
        if (mood is not null) builder.Append(' ').Append(mood);
        if (DialogueRegex().IsMatch(segmentText ?? string.Empty)) builder.Append(' ').Append(Dialogue);

        var direction = builder.ToString();
        return direction.Length <= MaxLength ? direction : direction[..MaxLength];
    }

    public const int MaxPlanFieldLength = 80;
    public const int MaxEmphasis = 3;

    /// <summary>
    /// Kiểm tra bản chỉ đạo của đạo diễn AI rồi ghép thành hướng dẫn cho TTS: bỏ ký tự có thể thành lệnh/nhãn, giới hạn độ dài,
    /// chỉ giữ từ nhấn có nguyên văn trong đoạn. Không còn gì dùng được thì trả null để dùng luật <see cref="ForScene"/>.
    /// </summary>
    public static string? FromPlan(NarrationPlan plan, string segmentText, bool isFirstScene, bool isLastScene)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var normalizedSegment = (segmentText ?? string.Empty).Normalize(NormalizationForm.FormC).ToLowerInvariant();
        var emphasis = (plan.Emphasis ?? [])
            .Select(Sanitize)
            .Where(word => word.Length > 0 && ContainsWord(normalizedSegment, word.ToLowerInvariant()))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxEmphasis)
            .ToList();

        var parts = new List<string>();
        AddPart(parts, "Cảm xúc", plan.Emotion);
        AddPart(parts, "Nhịp", plan.Pace);
        AddPart(parts, "Ngừng", plan.Pauses);
        if (emphasis.Count > 0) parts.Add($"Nhấn nhẹ: {string.Join(", ", emphasis.Select(word => $"“{word}”"))}.");
        AddPart(parts, "Lời thoại", plan.DialogueTone);
        if (parts.Count == 0) return null;

        var builder = new StringBuilder(Base);
        if (isFirstScene) builder.Append(' ').Append(Opening);
        else if (isLastScene) builder.Append(' ').Append(Ending);
        foreach (var part in parts) builder.Append(' ').Append(part);

        var direction = builder.ToString();
        return direction.Length <= MaxLength ? direction : direction[..MaxLength];
    }

    private static void AddPart(List<string> parts, string label, string? value)
    {
        var clean = Sanitize(value).TrimEnd('.', ' ');
        if (clean.Length > 0) parts.Add($"{label}: {clean}.");
    }

    private static string Sanitize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value.Normalize(NormalizationForm.FormC))
        {
            if (char.IsControl(ch)) builder.Append(' ');
            else if ("[]{}<>\"“”*#`".IndexOf(ch) < 0) builder.Append(ch);
        }

        var collapsed = MultiSpaceRegex().Replace(builder.ToString(), " ").Trim();
        return collapsed.Length <= MaxPlanFieldLength ? collapsed : collapsed[..MaxPlanFieldLength].TrimEnd();
    }

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex MultiSpaceRegex();

    private static string? MoodOf(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var normalized = text.Normalize(NormalizationForm.FormC).ToLowerInvariant();
        foreach (var (direction, words) in Moods)
        {
            if (words.Any(word => ContainsWord(normalized, word))) return direction;
        }

        return null;
    }

    // So khớp nguyên từ theo chữ cái Unicode để "run" không khớp trong "rung".
    private static bool ContainsWord(string text, string word)
    {
        var start = 0;
        while ((start = text.IndexOf(word, start, StringComparison.Ordinal)) >= 0)
        {
            var end = start + word.Length;
            var leftOk = start == 0 || !char.IsLetter(text[start - 1]);
            var rightOk = end == text.Length || !char.IsLetter(text[end]);
            if (leftOk && rightOk) return true;
            start = end;
        }

        return false;
    }
}
