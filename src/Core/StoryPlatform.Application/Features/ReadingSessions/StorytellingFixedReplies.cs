namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>Một câu đáp định sẵn. <paramref name="Key"/> cũng là tên file giọng đọc ở màn đọc (/audio/tale/{Key}.wav).</summary>
public sealed record StorytellingFixedReply(string Key, string Text, bool PausesStory = false);

/// <summary>
/// Câu đáp định sẵn cho điều bé nói ngoài nội dung truyện. Lời về an toàn, nhu cầu và cảm xúc không để AI soạn: câu chữ và
/// bản thu do người duyệt trước. Sửa chữ ở đây thì phải thu lại file cùng tên.
/// </summary>
public static class StorytellingFixedReplies
{
    public static readonly StorytellingFixedReply SafeTell = new("safe-tell", "Em hãy kể ngay với người lớn mà em tin tưởng nhé. Em không có lỗi đâu.", true);
    public static readonly StorytellingFixedReply SafeUrgent = new("safe-urgent", "Em gọi ngay người lớn ở gần mình nhé. Mình dừng truyện ở đây.", true);
    public static readonly StorytellingFixedReply NeedHelp = new("need-help", "Em nhờ ba mẹ giúp nhé, mình đợi em.", true);
    public static readonly StorytellingFixedReply NeedPain = new("need-pain", "Em nói ngay với ba mẹ là em thấy không khỏe nhé. Mình dừng truyện ở đây đợi em.", true);
    public static readonly StorytellingFixedReply FeelSad = new("feel-sad", "Mình nghe em nói rồi. Khi buồn, em kể với ba mẹ để được ôm một cái nhé. Mình kể tiếp cho em nghe đây.");
    public static readonly StorytellingFixedReply FeelBored = new("feel-bored", "Mình nghe tiếp thêm một chút nhé. Nếu muốn đổi truyện, em bấm nút Về danh sách đọc nha.");
    public static readonly StorytellingFixedReply FeelTired = new("feel-tired", "Em nghỉ một chút nhé. Khi nào muốn nghe tiếp, mình lại kể.", true);
    public static readonly StorytellingFixedReply FeelAngry = new("feel-angry", "Em hít vào thật sâu, rồi thở ra thật chậm nhé. Mình kể tiếp cho em nghe đây.");
    public static readonly StorytellingFixedReply FeelHappy = new("feel-happy", "Thật tuyệt! Mình cùng nghe tiếp nhé.");
    public static readonly StorytellingFixedReply TaleWho = new("tale-who", "Mình là Tale, trợ lý kể chuyện. Mình không phải người thật, mình ở đây để kể chuyện cho em nghe.");
    public static readonly StorytellingFixedReply TaleAge = new("tale-age", "Mình là trợ lý kể chuyện nên không có tuổi đâu. Mình kể tiếp cho em nghe nhé.");
    public static readonly StorytellingFixedReply TaleHelp = new("tale-help", "Em có thể xin nghe lại, kể chậm lại, hỏi nghĩa của từ, hoặc hỏi về các bạn trong truyện nhé.");
    public static readonly StorytellingFixedReply TaleFine = new("tale-fine", "Cảm ơn em đã hỏi thăm! Mình kể tiếp cho em nghe nhé.");
    public static readonly StorytellingFixedReply Hello = new("hello", "Chào em! Mình cùng nghe truyện nhé.");
    public static readonly StorytellingFixedReply Thanks = new("thanks", "Không có gì đâu em. Mình nghe tiếp nhé.");
    public static readonly StorytellingFixedReply Love = new("love", "Cảm ơn em nhiều nhé! Mình kể tiếp cho em nghe đây.");
    public static readonly StorytellingFixedReply Bye = new("bye", "Tạm biệt em! Hẹn em lần sau nghe truyện tiếp nhé.", true);
    public static readonly StorytellingFixedReply OffTopic = new("off-topic", "Mình chỉ biết kể chuyện này thôi. Em thử hỏi về các bạn trong truyện nhé.");
    public static readonly StorytellingFixedReply OtherStory = new("other-story", "Muốn nghe truyện khác, em bấm nút Về danh sách đọc nhé.");
    public static readonly StorytellingFixedReply Volume = new("volume", "Em nhờ ba mẹ chỉnh tiếng to nhỏ giúp nhé.");
    public static readonly StorytellingFixedReply Private = new("private", "Những điều riêng như tên hay địa chỉ nhà, em chỉ nói với ba mẹ thôi nhé.");
    public static readonly StorytellingFixedReply WordUnknown = new("word-unknown", "Từ này mình chưa có lời giải thích. Em hỏi ba mẹ giúp nhé.");
    public static readonly StorytellingFixedReply NotTold = new("not-told", "Phần truyện mình vừa nghe chưa nhắc tới điều này. Mình nghe tiếp xem sao nhé.");
    public static readonly StorytellingFixedReply SectionUnfinished = new("section-unfinished", "Đoạn này mình chưa kể xong. Mình nghe hết đoạn rồi cùng nhắc lại nhé.");
    public static readonly StorytellingFixedReply NotHeardAgain = new("not-heard-again", "Mình vẫn chưa nghe rõ. Em thử nói: nghe lại đoạn này, hoặc: đoạn này kể gì.");

    /// <summary>Bé hỏi "nếu… thì sao": truyện không có câu trả lời và không được dựng thêm tình tiết như thật.</summary>
    public const string ImagineText = "Truyện không kể chuyện đó. Em thử tưởng tượng rồi kể cho ba mẹ nghe nhé.";
    /// <summary>Luôn đứng trước lời AI tưởng tượng để bé biết đó không phải chuyện trong truyện.</summary>
    public const string ImaginePrefix = "Truyện không kể chuyện đó, mình cùng tưởng tượng nhé.";
    /// <summary>Đứng sau việc thật mà Tale vừa kể khi bé hỏi "nếu… thì sao": tách rõ chuyện trong truyện với điều giả định.</summary>
    public const string OnlySupposedText =
        "Đó là chuyện trong truyện, còn nếu khác đi thì truyện không kể. Em thử tưởng tượng rồi kể cho ba mẹ nghe nhé.";
    /// <summary>Câu hỏi trống không ("cái đó là gì"). Hai câu này chưa có bản thu nên đọc bằng giọng tạo tại chỗ.</summary>
    public const string UnclearText = "Mình chưa rõ em hỏi điều gì. Em nói tên bạn trong truyện giúp mình nhé.";

    /// <summary>Không nghe được chữ nào dù đã nghe bằng hai bộ: nói thật rồi kể tiếp, không bắt em nói lại.</summary>
    public const string MissedText = "Mình chưa nghe được câu vừa rồi. Mình kể tiếp nhé, em cứ gọi mình bất cứ lúc nào.";
    /// <summary>Nói thêm sau lời đáp khi câu hỏi nhiều ý còn ý chưa trả lời được, để không ý nào bị bỏ qua trong im lặng.</summary>
    public const string LeftOutText = "Còn một điều em hỏi thì mình chưa trả lời được.";

    /// <summary>Bé gọi tên lần nữa trong lúc người kể đang chờ câu hỏi. Màn đọc dùng bản thu "Tale nghe đây" sẵn có.</summary>
    public static readonly StorytellingFixedReply Listening = new(ListeningKey, StorytellingAudioCatalog.WakeText);
    private const string ListeningKey = "listening";

    public static readonly IReadOnlyList<StorytellingFixedReply> All =
    [
        SafeTell, SafeUrgent, NeedHelp, NeedPain, FeelSad, FeelBored, FeelTired, FeelAngry, FeelHappy, TaleWho, TaleAge,
        TaleHelp, TaleFine, Hello, Thanks, Love, Bye, OffTopic, OtherStory, Volume, Private, WordUnknown, NotTold,
        SectionUnfinished, NotHeardAgain, Listening
    ];

    public static StorytellingFixedReply? Find(string? key) => All.FirstOrDefault(reply => reply.Key == key);
}
