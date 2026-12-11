using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;

namespace StoryPlatform.Application.Features.ReadingSessions;

public sealed record StorytellingWakeMatch(bool Addressed, bool HasQuestion);

/// <summary>
/// Nhận ra bé gọi "Tale ơi" hoặc "Kể chuyện ơi" (chế độ rảnh tay). So đúng tên: "Tèo ơi", "Lê ơi" không được làm
/// dừng truyện, trừ khi phần sau rõ ràng là yêu cầu cho người kể. Việc nghe đúng tên dựa vào gợi ý từ gửi kèm cho bộ nhận dạng (<see cref="PhraseHints"/>).
/// </summary>
public static class StorytellingWakeWord
{
    /// <summary>Gọi bằng tên. Chỉ bộ nghe nhận gợi ý từ (chirp) mới nghe đúng chữ "Tale".</summary>
    public const string NamePhrase = "Tale ơi";
    /// <summary>Gọi bằng chữ Việt thường gặp: bộ nhận giọng không tạo sinh vẫn nghe đúng.</summary>
    public const string PlainPhrase = "Kể chuyện ơi";

    public static readonly IReadOnlyList<string> PhraseHints = [NamePhrase, "Tale"];

    /// <summary>
    /// Chỉ nói "Tale" mà không có "ơi" thì phải ở đầu câu, sau tối đa bấy nhiêu chữ đệm. Có "ơi" thì ở đâu cũng nhận, vì
    /// micro có thể lẫn tiếng kể vọng lại phía trước.
    /// </summary>
    private const int MaxLeadWords = 2;
    /// <summary>Tiếng gọi bị nghe sai dài nhất trong lượt hỏi: "Hà Lê ơi", "Thầy Hồ ơi".</summary>
    private const int MaxMisheardNameWords = 3;

    private static readonly HashSet<string> Particles = ["ơi", "ôi", "oi", "à", "ạ", "này", "nè", "ê"];
    private static readonly HashSet<string> Calls = ["ơi", "ôi", "oi"];

    public static StorytellingWakeMatch Match(string? transcript)
    {
        var words = StorytellingIntentResolver.NormalizeText(transcript)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var start = 0; start < words.Length; start++)
        {
            var nameLength = NameLengthAt(words, start);
            if (nameLength == 0) continue;
            var called = start + nameLength < words.Length && Calls.Contains(words[start + nameLength]);
            if (!called && start > MaxLeadWords) continue;
            return new StorytellingWakeMatch(true, words.Skip(start + nameLength).Any(word => !Particles.Contains(word)));
        }

        if (IsMisheardNameOnly(words)) return new StorytellingWakeMatch(true, false);
        return IsMisheardCallWithRequest(words) ? new StorytellingWakeMatch(true, true) : new StorytellingWakeMatch(false, false);
    }

    /// <summary>
    /// Cả câu chỉ là tiếng gọi, tên bị ghi thành "Tăng Lê ơi" hoặc "Tài ơi" (đo thật khi gọi "Tale ơi"). Có thêm chữ khác thì không
    /// tính: có thể đang gọi người khác trong phòng.
    /// </summary>
    private static bool IsMisheardNameOnly(string[] words)
    {
        var start = 0;
        while (start < words.Length)
        {
            var nameLength = words[start] == "tài" ? 1
                : words[start].StartsWith('t') && start + 1 < words.Length && words[start + 1] is "le" or "lê" ? 2 : 0;
            if (nameLength == 0 || start + nameLength >= words.Length || !Calls.Contains(words[start + nameLength])) return false;
            start += nameLength + 1;
        }
        return words.Length > 0;
    }

    /// <summary>
    /// "Trai ơi, nội dung đoạn một là gì": tên bị nghe thành một, hai tiếng bắt đầu bằng "t". Chỉ nhận khi ở ngay đầu câu và phần
    /// sau là yêu cầu cho người kể; nhu cầu hay cảm xúc của bé có thể đang nói với người khác trong phòng nên không tính.
    /// </summary>
    private static bool IsMisheardCallWithRequest(string[] words)
    {
        var call = Array.FindIndex(words, Calls.Contains);
        return call is 1 or 2 && words[0].StartsWith('t')
               && StorytellingIntentResolver.IsStorytellerRequest(string.Join(' ', words.Skip(call + 1)));
    }

    /// <summary>
    /// Lượt hỏi đã được xác nhận là gọi Tale: bỏ phần gọi tên ở đầu (kể cả khi bị nghe sai) để chỉ còn câu hỏi.
    /// </summary>
    public static IReadOnlyList<RecognizedWord> StripCall(IReadOnlyList<RecognizedWord> words)
    {
        for (var index = 1; index < words.Count && index <= MaxMisheardNameWords; index++)
            if (Calls.Contains(StorytellingIntentResolver.NormalizeText(words[index].Text)))
                return words.Skip(index + 1).ToArray();
        return words;
    }

    /// <summary>Bỏ phần gọi tên (và mọi tiếng lẫn phía trước) khỏi chữ của bộ nghe tên gọi, chỉ để lại câu bé nói.</summary>
    public static string StripCall(string? transcript)
    {
        var words = StorytellingIntentResolver.NormalizeText(transcript).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var start = 0; start < words.Length; start++)
            if (NameLengthAt(words, start) is > 0 and var length)
                return string.Join(' ', words.Skip(start + length).SkipWhile(Particles.Contains));
        return string.Join(' ', words);
    }

    private static int NameLengthAt(string[] words, int start)
    {
        if (words[start] == "tale") return 1;
        // "Kể chuyện ơi": ai kể chuyện cho bé nghe cũng nói hai chữ này nên phải có tiếng gọi theo sau.
        if (words[start] == "kể" && start + 2 < words.Length && words[start + 1] is "chuyện" or "truyện"
            && Calls.Contains(words[start + 2])) return 2;
        // "Ta lê" là hai chữ thường gặp nên chỉ nhận khi có tiếng gọi theo sau.
        return words[start] == "ta" && start + 2 < words.Length && words[start + 1] is "le" or "lê"
               && Calls.Contains(words[start + 2]) ? 2 : 0;
    }
}
