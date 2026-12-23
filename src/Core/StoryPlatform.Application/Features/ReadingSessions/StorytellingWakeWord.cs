using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;

namespace StoryPlatform.Application.Features.ReadingSessions;

public sealed record StorytellingWakeMatch(bool Addressed, bool HasQuestion, bool Unsure = false);

/// <summary>
/// Nhận ra bé gọi "Tale ơi" hoặc "Kể chuyện ơi" (chế độ rảnh tay). So đúng tên: "Mẹ ơi", "Lê ơi" không được làm
/// dừng truyện. Tên bị nghe sai chỉ nhận khi cả câu là tiếng gọi, hoặc phần sau rõ ràng là yêu cầu cho người kể. Việc nghe đúng tên dựa vào gợi ý từ gửi kèm cho bộ nhận dạng (<see cref="PhraseHints"/>).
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

    /// <summary>"Kể chuyện ơi" hay bị ghi thành "kể chuyện đời". Đi với các chữ sau thì là lời thật: "kể chuyện đời xưa", "kể chuyện trời mưa".</summary>
    private static readonly HashSet<string> MisheardCalls = ["đời", "trời", "ời", "ới", "hỡi"];
    private static readonly HashSet<string> NotAfterACall = ["xưa", "thường", "sống", "mưa", "nắng", "tối", "sáng", "đất", "bão", "của"];

    /// <summary>
    /// Một chữ hay được ghi thay cho "Tale". "Tèo", "Tài" cũng là tên người: gọi trống "Tèo ơi" thì Tale đáp nhầm một lần rồi
    /// kể tiếp, đổi lại bé gọi Tale mới có lời đáp.
    /// </summary>
    private static readonly HashSet<string> MisheardNames =
        ["tài", "teo", "tèo", "tẹo", "theo", "thêu", "tiêu", "tiểu", "tali", "taly", "tele", "charlie", "chali", "sali"];

    /// <summary>
    /// Chữ đôi khi được ghi thay cho "Tale" nhưng chưa đủ chắc để đáp: Tale hỏi lại bé. Không có tên người hay tiếng xưng hô
    /// trong nhà, để lời gọi nhau thường ngày không làm Tale chen vào.
    /// </summary>
    private static readonly HashSet<string> NamesToAskBack =
        ["trai", "tin", "tây", "tell", "ta", "tai", "tiu", "heo", "hello", "cali", "kali", "chào", "sala", "trailer"];

    public static StorytellingWakeMatch Match(string? transcript)
    {
        var words = Words(transcript);
        for (var start = 0; start < words.Length; start++)
        {
            var nameLength = NameLengthAt(words, start);
            if (nameLength == 0) continue;
            var called = start + nameLength < words.Length && IsCallAt(words, start + nameLength);
            if (!called && start > MaxLeadWords) continue;
            return new StorytellingWakeMatch(true, words.Skip(start + nameLength).Any(word => !Particles.Contains(word)));
        }

        if (IsMisheardNameOnly(words)) return new StorytellingWakeMatch(true, false);
        if (MisheardPlainCallEnd(words) is > 0 and var said
            && StorytellingIntentResolver.IsStorytellerRequest(string.Join(' ', words.Skip(said)))) return new StorytellingWakeMatch(true, true);
        return IsMisheardCallWithRequest(words) ? new StorytellingWakeMatch(true, true) : new StorytellingWakeMatch(false, false);
    }

    /// <summary>
    /// Nhiều cách nghe của cùng một đoạn, cách chắc nhất đứng đầu. Các cách sau chỉ dùng khi cả câu là tiếng gọi tên: gọi trống
    /// hay bị nghe nhầm nhất ("Trời ơi" đứng trên "Tài ơi"). Câu có nội dung thì tin cách chắc nhất, trừ khi cách đó làm rơi
    /// mất tiếng gọi ("kể lại đoạn 1" đứng trên "Trời ơi kể lại đoạn 1").
    /// </summary>
    public static StorytellingWakeMatch Match(IReadOnlyList<string> hearings)
    {
        var best = Match(hearings.FirstOrDefault());
        if (best.Addressed) return best;
        if (hearings.Skip(1).Any(hearing => IsMisheardNameOnly(Words(hearing)))) return new StorytellingWakeMatch(true, false);
        if (!Words(hearings.FirstOrDefault()).Any(Calls.Contains)
            && hearings.Skip(1).Any(hearing => IsMisheardCallWithRequest(Words(hearing)))) return new StorytellingWakeMatch(true, true);
        return new StorytellingWakeMatch(false, false, hearings.Any(SoundsLikeTheName));
    }

    /// <summary>Tiếng xưng hô trong nhà, ở lớp: "mẹ ơi", "các bạn ơi" là gọi người khác. "Cháu ơi" thì hay là "Tale ơi" nghe nhầm.</summary>
    private static readonly HashSet<string> OtherPeople =
        ["mẹ", "má", "ba", "bố", "cha", "ông", "bà", "anh", "chị", "em", "cô", "chú", "bác", "dì", "cậu", "thầy", "bạn", "con"];

    /// <summary>
    /// Ngay sau khi Tale kể lại một đoạn theo lời bé: bé hỏi tiếp thì không cần nghe ra tên, miễn là câu chỉ có nghĩa với người
    /// kể ("nội dung đoạn 1 là gì") và không gọi người khác.
    /// </summary>
    public static bool IsRequestAfterReplay(IReadOnlyList<string> hearings)
    {
        var words = Words(hearings.FirstOrDefault());
        var call = Array.FindIndex(words, Calls.Contains);
        if (call > 0 && OtherPeople.Contains(words[call - 1])) return false;
        return StorytellingIntentResolver.IsStorytellerRequest(string.Join(' ', words.Skip(call + 1)));
    }

    /// <summary>Cả câu chỉ là một tiếng gọi và chữ đứng trước "ơi" nghe gần giống "Tale". Có thêm lời khác thì không phải gọi Tale.</summary>
    private static bool SoundsLikeTheName(string hearing) =>
        Words(hearing) is [var name, var call] && Calls.Contains(call) && NamesToAskBack.Contains(name);

    private static readonly HashSet<string> YesWords = ["dạ", "vâng", "ừ", "ừm", "phải", "đúng", "rồi", "ạ"];

    /// <summary>Tale vừa hỏi "Em gọi Tale phải không?" và cả câu bé đáp chỉ là "dạ", "đúng rồi", hoặc gọi lại gần giống tên.</summary>
    public static bool ConfirmsCall(string? transcript) =>
        Words(transcript) is { Length: > 0 } words && words.All(YesWords.Contains) && words[0] is not ("rồi" or "ạ")
        || SoundsLikeTheName(transcript ?? string.Empty);

    private static string[] Words(string? transcript) => StorytellingIntentResolver.NormalizeText(transcript)
        .Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Cả câu chỉ là tiếng gọi, tên bị ghi thành "Tăng Lê ơi", "theo ơi", "tiêu ơi"… (đo thật khi gọi "Tale ơi" bằng 12 giọng). Có
    /// thêm chữ khác thì không tính: có thể đang gọi người khác trong phòng.
    /// </summary>
    private static bool IsMisheardNameOnly(string[] words)
    {
        var start = 0;
        while (start < words.Length)
        {
            var nameLength = MisheardNames.Contains(words[start]) ? 1
                : start + 1 < words.Length && IsMisheardPair(words[start], words[start + 1]) ? 2 : 0;
            if (nameLength == 0 || start + nameLength >= words.Length || !Calls.Contains(words[start + nameLength])) return false;
            start += nameLength + 1;
        }
        return words.Length > 0;
    }

    /// <summary>Hai chữ hay được ghi thay cho "Tale": "thái lê", "ta là", "tha lời", "ta ly", "tây hồ".</summary>
    private static bool IsMisheardPair(string first, string second) =>
        first.StartsWith('t') && second is "le" or "lê" or "lệ" or "là" or "lời"
        || first == "ta" && second is "ly" or "lười"
        || first == "tây" && second is "hồ" or "hậu";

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
        return words.Skip(MisheardPlainCallEnd(words.Select(word => StorytellingIntentResolver.NormalizeText(word.Text)).ToArray())).ToArray();
    }

    /// <summary>Lượt đã xác nhận là gọi Tale mà cả câu chỉ có tiếng gọi, kể cả khi tên bị nghe sai ("trời ơi"). "Mẹ ơi" là gọi người khác.</summary>
    public static bool IsOnlyACall(IReadOnlyList<RecognizedWord> words) =>
        words.Count > 1 && StripCall(words).Count == 0
        && !OtherPeople.Contains(StorytellingIntentResolver.NormalizeText(words[^2].Text));

    /// <summary>Có gọi tên và phần còn lại quá ngắn để là một yêu cầu ("Tale ơi bé").</summary>
    public static bool IsCallWithoutRequest(IReadOnlyList<string> hearings) =>
        Match(hearings).Addressed && Words(StripCall(hearings.FirstOrDefault())).Length <= 2;

    /// <summary>Bỏ phần gọi tên (và mọi tiếng lẫn phía trước) khỏi chữ của bộ nghe tên gọi, chỉ để lại câu bé nói.</summary>
    public static string StripCall(string? transcript)
    {
        var words = Words(transcript);
        for (var start = 0; start < words.Length; start++)
            if (NameLengthAt(words, start) is > 0 and var length)
                return string.Join(' ', words.Skip(start + length).SkipWhile(Particles.Contains));
        return string.Join(' ', words.Skip(MisheardPlainCallEnd(words)));
    }

    /// <summary>Số chữ của tiếng gọi "Kể chuyện ơi" bị ghi sai ở đầu câu; 0 khi không phải.</summary>
    private static int MisheardPlainCallEnd(string[] words)
    {
        for (var start = 0; start <= MaxLeadWords && start + 2 < words.Length; start++)
            if (words[start] == "kể" && words[start + 1] is "chuyện" or "truyện")
                return MisheardCalls.Contains(words[start + 2])
                       && !(start + 3 < words.Length && NotAfterACall.Contains(words[start + 3])) ? start + 3 : 0;
        return 0;
    }

    /// <summary>Tiếng gọi "ơi". "Kể chuyện ơi, con…" hay bị ghi thành "kể chuyện ngôi con…" nên cũng nhận đúng cụm đó.</summary>
    private static bool IsCallAt(string[] words, int index) =>
        Calls.Contains(words[index])
        || words[index] == "ngôi" && index + 1 < words.Length && words[index + 1] is ("con" or "em");

    private static int NameLengthAt(string[] words, int start)
    {
        if (words[start] == "tale") return 1;
        // "Kể chuyện ơi": ai kể chuyện cho bé nghe cũng nói hai chữ này nên phải có tiếng gọi theo sau.
        if (words[start] == "kể" && start + 2 < words.Length && words[start + 1] is "chuyện" or "truyện"
            && IsCallAt(words, start + 2)) return 2;
        // "Ta lê" là hai chữ thường gặp nên chỉ nhận khi có tiếng gọi theo sau.
        return words[start] == "ta" && start + 2 < words.Length && words[start + 1] is "le" or "lê"
               && Calls.Contains(words[start + 2]) ? 2 : 0;
    }
}
