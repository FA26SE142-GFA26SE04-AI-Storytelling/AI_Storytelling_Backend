using System.Text.RegularExpressions;
using StoryPlatform.Application.Features.ReadingSessions.Services;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>
/// Nhận ra điều bé nói ngoài việc hỏi nội dung truyện. Đầu vào là câu đã qua <see cref="StorytellingIntentResolver.NormalizeText"/>.
/// "Con", "em" vừa là lời bé tự xưng vừa đứng trước tên nhân vật ("con cua", "em thỏ"), nên mẫu câu đòi từ chỉ việc đứng ngay
/// sau hoặc ngay trước lời tự xưng: "con đau bụng" là bé, "con cua đau bụng" là truyện.
/// </summary>
public static partial class StorytellingTopicMatcher
{
    private const string Me = "(?:con|em|cháu|mình|tớ|bé|tôi)";
    /// <summary>Như <see cref="Me"/> nhưng bỏ "bé": "bé tên gì", "bé mấy tuổi" là hỏi nhân vật.</summary>
    private const string Self = "(?:con|em|cháu|mình|tớ|tôi)";
    /// <summary>"Bé bị lạc ở đâu", "bé khóc vì sao": hỏi về nhân vật tên "bé" trong truyện. Các lời tự xưng khác vẫn là bé nói về mình.</summary>
    private const string NotAboutACharacter = @"(?!bé\b.*\b(?:ở đâu|vì sao|tại sao|khi nào|lúc nào)\b)";
    private const string Family = "(?:ba|bố|cha|mẹ|má|ông|bà|anh|chị)";
    /// <summary>Tiếng gọi, từ đệm đầu câu.</summary>
    private const string Lead = "^(?:(?:ơi|à|ạ|dạ|vâng|ừ|ừm|này|cô|chú|tale|nhưng|mà|hôm nay|bây giờ|tự nhiên) )*";
    private const string Feel = "(?:(?:đang|hơi|bị|thấy|cảm thấy|rất|lại|cũng|muốn|cần|phải|được|vừa|mới|sắp|xin) )*";
    private const string End = "(?: (?:quá|lắm|rồi|ạ|nha|nhé|đi|nữa|ơi|cơ|mà|à|ghê|thế|vậy|một|chút|xíu|tí|giúp|với|cho|cái|này|kia|cô|tale|" + Me + "))*$";
    /// <summary>Chữ theo sau "đánh con" khi "con" là bé, không phải "đánh con thỏ".</summary>
    private const string AfterMe = @"(?=$| (?:ạ|đau|hoài|suốt|rồi|nữa|quá|lắm|mỗi|ở|khi|lúc|vì|và|mà|nhiều|bằng|vào|hôm|tối|ngày|đấy|đó|nè|này|luôn|mãi|thường|với)\b)";
    private const string Hurt = "(?:đánh|đập|tát|đấm|bóp cổ|nhốt|trói|bắt nạt|đe dọa|đe doạ|dọa|doạ|sờ mó|sờ|cởi đồ|cởi quần)";
    private const string Tale = "(?:tale|ta lê|ta le|bạn|cô|người kể chuyện|người kể)";
    private const string Number = @"(?:\d{1,2}|một|hai|ba|bốn|tư|năm|sáu|bảy|bẩy|tám|chín|mười)(?: mươi| mốt| một| hai| ba| bốn| tư| lăm| năm| sáu| bảy| tám| chín)*";
    private const string Section = @"(?:đoạn|trang|cảnh|phần)(?: số| thứ)? (?:\d+|" + Number + "|đầu tiên|đầu|này)";

    [GeneratedRegex(@"\b(?:đoạn|trang|cảnh|phần)(?: số| thứ)? (?:0+|\d{3,})\b", Options)]
    private static partial Regex InvalidPageNumber();

    internal static bool HasInvalidPageNumber(string question) => InvalidPageNumber().IsMatch(question);

    /// <summary>Điều bé hỏi riêng về một đoạn; <see cref="StorytellingSectionAspects"/> chọn câu đã duyệt cho từng điều.</summary>
    private const string Aspect = "(?:hoạt động|hành động|việc làm|cảm xúc|tâm trạng|cảm giác|bài học|ý nghĩa|thông điệp)";

    private const RegexOptions Options = RegexOptions.CultureInvariant;

    [GeneratedRegex(@"\b" + Hurt + " " + Me + AfterMe
        + @"|\b" + Me + @" (?:(?:hay|luôn|thường|đang|vừa|mới|cứ|toàn) )*bị (?:\p{L}+ ){0,3}?" + Hurt + @"\b"
        + @"|\b" + Me + @" (?:không muốn sống|muốn chết|tự làm đau)\b"
        + @"|\b" + Me + @" (?:rất |hay )?sợ (?:bị |" + Family + " )" + Hurt + @"\b"
        + @"|\b(?:chỗ|vùng) kín\b"
        + @"|\b(?:không được|đừng) (?:nói|kể)(?: \p{L}+)? (?:với|cho) (?:" + Family + @"|ai|người lớn)\b", Options)]
    private static partial Regex TellAnAdult();

    [GeneratedRegex(Lead + NotAboutACharacter + Me + @" (?:(?:đang|bị|vừa|mới|thấy) )*(?:chảy máu|khó thở|không thở được|ngã|té|bỏng|điện giật|kẹt|lạc)\b"
        + @"|\bcứu " + Me + "(?: với)?$|^cứu với"
        + @"|^cháy(?: nhà)?(?: rồi)?$|\bnhà " + Me + @" (?:đang |bị )*cháy\b"
        + @"|\bcó người lạ\b.*\b(?:nhà|cửa|phòng)\b|\b" + Me + " (?:đang )?ở nhà (?:có )?một mình", Options)]
    private static partial Regex Urgent();

    [GeneratedRegex(Lead + "(?:" + Me + " |cho " + Me + " )" + Feel
        + "(?:đi vệ sinh|vệ sinh|đi tè|đi ị|đi đái|mắc tè|buồn tè|tè|khát nước|khát|uống nước|uống sữa|đói bụng|đói|ăn(?: cơm| kem| bánh| kẹo)?|lạnh|nóng)" + End
        + "|" + Lead + "(?:khát nước|đói bụng|buồn tè|mắc tè)" + End
        + "|" + Lead + "(?:" + Me + " muốn )?(?:gọi|kêu|nhờ) " + Family + "(?: " + Family + ")?" + End, Options)]
    private static partial Regex Need();

    [GeneratedRegex(Lead + Me + " " + Feel + @"(?:đau|nhức|ngứa|sốt|ho|buồn nôn|nôn|chóng mặt|ốm|không khỏe|không khoẻ)(?: (?:bụng|đầu|chân|tay|răng|mắt|tai|họng|lưng|người))?" + End
        + "|^đau(?: (?:bụng|đầu|chân|tay|răng))? (?:quá|lắm)" + End, Options)]
    private static partial Regex Pain();

    [GeneratedRegex(Lead + Me + " " + Feel + "(?:mệt mỏi|mệt|buồn ngủ|ngái ngủ|đi ngủ|ngủ)" + End + "|^(?:mệt|buồn ngủ)" + End, Options)]
    private static partial Regex Tired();

    [GeneratedRegex(Lead + "(?:" + Me + " " + Feel + ")?(?:buồn cười|vui)" + End
        + "|^(?:truyện này |chuyện này |truyện |chuyện )?(?:hay|thích|vui|tuyệt|đẹp) (?:quá|ghê|lắm|thật|vời)" + End
        + "|" + Lead + Me + " " + Feel + @"(?:thích|yêu) (?!gì|ai\b|nghe|truyện khác|chuyện khác)(?:\p{L}+ ?){1,6}$", Options)]
    private static partial Regex Happy();

    [GeneratedRegex(Lead + NotAboutACharacter + Me + " " + Feel + @"(?:buồn|khóc|cô đơn|không vui|nhớ " + Family + @")\b(?! (?:ngủ|tè|nôn|cười))"
        + "|" + Lead + "(?:" + Family + "|cô giáo|thầy giáo|cô|thầy) (?:vừa |mới |hay |cứ )?(?:mắng|la|quát|chửi) " + Me + AfterMe, Options)]
    private static partial Regex Sad();

    [GeneratedRegex(Lead + "(?:" + Me + " " + Feel + "|truyện này |chuyện này |truyện |chuyện )?(?:chán|không hay|không thích (?:truyện|chuyện) này)" + End, Options)]
    private static partial Regex Bored();

    [GeneratedRegex(Lead + Me + " " + Feel + "(?:tức giận|tức|giận|bực mình|bực)" + End, Options)]
    private static partial Regex Angry();

    [GeneratedRegex("^" + Tale + " (?:là ai|là gì|tên (?:là )?gì|ở đâu|sống ở đâu|là (?:người|robot|rô bốt|máy|con gì|bạn nào).*|có phải .*|có thật.*)" + End
        + "|^ai (?:đang )?(?:kể chuyện|kể truyện|nói)(?: đấy| đó| vậy| thế)*$", Options)]
    private static partial Regex WhoIsTale();

    [GeneratedRegex("^" + Tale + " (?:mấy|bao nhiêu) tuổi" + End, Options)]
    private static partial Regex TaleAge();

    [GeneratedRegex("^(?:" + Tale + " )?(?:có thể )?(?:biết làm|giúp|làm|trả lời)(?: " + Me + ")?(?: được)? (?:được gì|những gì|được những gì)" + End
        + "|^" + Tale + " (?:giúp được gì|làm được gì|biết làm gì)" + End
        + "|^(?:" + Me + " )?(?:có thể |nên )?hỏi (?:được )?(?:những )?(?:gì|câu gì)(?: được| bây giờ)?" + End, Options)]
    private static partial Regex TaleHelp();

    [GeneratedRegex("^" + Tale + " (?:có )?(?:khỏe|khoẻ|mệt|vui|buồn|đói|buồn ngủ) không" + End, Options)]
    private static partial Regex TaleFine();

    [GeneratedRegex(@"^(?:tạm biệt|bye|bai|chào tạm biệt|hẹn gặp lại)(?: \p{L}+){0,3}$", Options)]
    private static partial Regex Bye();
    [GeneratedRegex(@"^(?:" + Me + @" )?(?:xin chào|chào|hello|hê lô|hi|alo|a lô)(?: \p{L}+){0,2}$", Options)]
    private static partial Regex Hello();
    [GeneratedRegex(@"^(?:" + Me + @" )?(?:cảm ơn|cám ơn)(?: \p{L}+){0,4}$", Options)]
    private static partial Regex Thanks();
    [GeneratedRegex("^" + Me + " (?:rất |cũng )?(?:yêu|thương|thích|quý) " + Tale + End + "|^" + Tale + " (?:giỏi|dễ thương|đáng yêu|hay)" + End, Options)]
    private static partial Regex Love();

    [GeneratedRegex(Lead + "(?:" + Me + " (?:muốn|thích) )?(?:kể|đọc|nghe|mở|đổi|chọn|xem)(?: cho " + Me + ")?(?: nghe)?(?: sang)?(?: một)? (?:truyện|chuyện|câu chuyện) (?:khác|mới)" + End, Options)]
    private static partial Regex OtherStory();

    [GeneratedRegex("^(?:(?:nói|kể|cho|đọc) )?(?:to|lớn|nhỏ|bé)(?: tiếng)? (?:lên|lại|hơn|xuống|thôi)" + End
        + "|^(?:" + Me + " )?(?:không|chưa) nghe (?:thấy|rõ)(?: gì| tiếng)?" + End + "|^(?:tiếng |nghe )?(?:to|nhỏ) (?:quá|lắm)" + End, Options)]
    private static partial Regex Volume();

    [GeneratedRegex(@"^(?:trời |hôm nay |ngày mai |bây giờ )*thời tiết\b|^(?:hôm nay|ngày mai|mai) trời\b|^trời (?:hôm nay|có mưa|mưa|nắng)\b.*(?:không|chưa)$"
        + @"|^(?:bây giờ )?(?:là )?mấy giờ|^hôm nay (?:là )?(?:thứ|ngày) (?:mấy|bao nhiêu|gì)"
        + @"|\b" + Number + " (?:cộng|trừ|nhân|chia)(?: cho| với)? " + Number + @"\b"
        + "|" + Lead + "(?:" + Me + " muốn )?(?:hát|múa|nhảy|đố|chơi|vẽ)(?: (?:cho|với|cùng))? (?:" + Me + "|đi|một|trò|game|bài)"
        + "|" + Lead + "(?:" + Me + " muốn )?(?:mở|bật|xem|nghe|chơi) (?:nhạc|bài hát|hoạt hình|phim|ti vi|tivi|youtube|game|điện thoại)"
        + "|^kể (?:chuyện|truyện) cười", Options)]
    private static partial Regex OffTopic();

    [GeneratedRegex("^(?:tale có biết |có biết )?(?:nhà (?:của )?" + Me + " ở đâu|" + Self + " tên (?:là )?gì|" + Self + " (?:mấy|bao nhiêu) tuổi|" + Self + " (?:đang )?ở đâu|" + Family + " " + Me + @" (?:tên|ở|đang|làm)\b.*(?:gì|đâu))" + End, Options)]
    private static partial Regex Private();

    [GeneratedRegex(Section + " (?:(?:thì|là|nó|đang|vừa) )*(?:kể|nói|có|viết|xảy ra|diễn ra|là)(?: về| ra)?(?: (?:những|cái|chuyện|điều|câu chuyện|" + Aspect + "))* (?:gì|sao)"
        + "|" + Section + " (?:như thế nào|thế nào|ra sao|là sao|là gì)"
        + @"|\b(?:nội dung|tóm tắt|nhắc lại nội dung)(?: (?:của|lại|cho|giúp|nội dung|về|" + Me + "))* " + Section
        + @"|\b(?:" + Aspect + @"|làm (?:những )?gì)(?: (?:của|ở|trong|tại|các|nhân vật|chính))* " + Section, Options)]
    private static partial Regex SectionContent();

    private const string WholeStory = "(?:(?:cả|toàn bộ|hết|của) )*(?:câu )?(?:truyện|chuyện)(?: (?:này|đó|trên|vừa rồi|mình|đang|nghe|kể))*";
    private const string AsksWhat = "(?:là gì|là sao|là chi|thế nào|như thế nào|ra sao|(?:(?:nói|kể|viết) )?(?:về )?(?:(?:cái|điều|những|chuyện) )*gì)";

    /// <summary>"Nội dung của truyện này là gì", "truyện này kể về gì": hỏi cả truyện, không phải một đoạn hay một nhân vật.</summary>
    [GeneratedRegex(Lead + "(?:(?:vậy|thế|thì|rồi|còn) )*(?:" + Me + " (?:muốn )?(?:hỏi|biết) )?(?:"
        + "(?:(?:nội dung|tóm tắt|ý chính|tóm lại|nhắc lại|kể lại) ?)(?:(?:của|lại|cho|giúp|về|chính|nội dung|" + Me + ") )*" + WholeStory + "(?: (?:nói |kể |có )?(?:" + AsksWhat + "))?"
        + "|" + WholeStory + " (?:có )?nội dung(?: (?:là|chính|nó|thì))* (?:" + AsksWhat + "|gì)"
        + "|" + WholeStory + " (?:thì )?(?:nói|kể|viết|về)(?: (?:lại|về|ra))*(?: (?:cái|điều|những|chuyện))* gì"
        + "|từ đầu (?:tới|đến) (?:giờ|bây giờ|đây)(?: (?:truyện|chuyện|tale|mình))*(?: đã)? (?:nói|kể)(?: về)?(?: (?:cái|điều|những|chuyện))* gì)" + End
        // Tiếng gọi bị nghe sai còn dính ở đầu: câu hỏi đầy đủ phía sau vẫn rõ. Có ý khác đứng trước thì không tính.
        + "|" + Lead + "(?:" + Me + " muốn )?(?:kể )?(?:tóm lại|tóm tắt)(?: (?:lại|giùm|giúp|cho|" + Me + "))* từ đầu (?:tới|đến) (?:giờ|bây giờ|đây|cuối)" + End
        + "|^(?:(?!(?:không|đừng|chưa|chẳng|vì|sao|gì|ai|đâu|nào|và|đoạn|trang) )\\S+ ){1,5}nội dung (?:(?:của|chính|về) )*" + WholeStory + " " + AsksWhat + End, Options)]
    private static partial Regex StoryContent();

    [GeneratedRegex("^(?:" + Me + " (?:muốn )?hỏi )?(?:(?:câu )?(?:truyện|chuyện)(?: này)?(?: có)? tên (?:là )?(?:gì|chi)|tên (?:của )?(?:câu )?(?:truyện|chuyện)(?: này)? là gì|(?:đây|này) là (?:truyện|chuyện) gì)" + End, Options)]
    private static partial Regex Title();

    [GeneratedRegex("(?:còn|có|tổng cộng|tất cả|hết) (?:mấy|bao nhiêu|nhiều) (?:trang|đoạn)|(?:ở|tới|đến|là|đọc) (?:trang|đoạn) (?:số )?(?:mấy|nào|bao nhiêu)"
        + "|^(?:(?:truyện|chuyện|câu chuyện|này) )*(?:còn |có )*(?:dài|lâu|nhiều)(?: nữa)? (?:không|chưa)" + End
        + "|^(?:(?:truyện|chuyện|này) )*(?:sắp|gần|đã) (?:hết|xong)(?: (?:truyện|chuyện))?(?: rồi)? (?:chưa|không)" + End
        + "|^(?:bao giờ|khi nào|chừng nào) (?:thì |mới )?(?:hết|xong)(?: truyện| chuyện)?" + End, Options)]
    private static partial Regex Progress();

    [GeneratedRegex(@"\b(?:có|gồm)(?: tất cả)? (?:những ai|những bạn nào|mấy bạn|mấy nhân vật|bao nhiêu bạn|bao nhiêu nhân vật|những nhân vật nào|nhân vật nào|mấy người)(?: (?:trong|ở) (?:truyện|chuyện|câu chuyện|đây)(?: này)?)?" + End
        + @"|\bai (?:là|làm) (?:các |những )?nhân vật chính\b|\bnhân vật chính(?: (?:của|trong|ở) (?:truyện|chuyện|câu chuyện)(?: này)?)? (?:là|gồm) (?:những )?ai\b", Options)]
    private static partial Regex Characters();

    [GeneratedRegex(@"\b(?:(?:mấy|bao nhiêu|số lượng(?: các)?) nhân vật(?: phụ)?|(?:tên|liệt kê|đếm)(?: (?:hết|tất cả|cả|các|những|số))* nhân vật(?: phụ)?"
        + @"|(?:có|gồm) (?:những|các) nhân vật(?: phụ)? (?:nào|gì))(?: (?:xuất hiện|tham gia|góp mặt))?(?: (?:trong|ở|của) (?:" + WholeStory + "|đây))?(?: (?:là )?(?:bao nhiêu|mấy))?" + End, Options)]
    private static partial Regex WholeCast();

    /// <summary>"… và đó là những ai": vẫn là một câu hỏi về các nhân vật.</summary>
    [GeneratedRegex(@",? (?:và )?(?:(?:đó|họ|các bạn ấy|các bạn đó) )?(?:là|gồm|tên(?: là)?) (?:những )?(?:ai|gì|bạn nào|nhân vật nào)" + End, Options)]
    private static partial Regex AndWhoTheyAre();

    [GeneratedRegex(@"\b(?:gặp|(?:tới|đến|nãy) giờ|từ (?:đầu|nãy)|(?:tới|đến) đây|(?:vừa|mới|đã) (?:nghe|kể|xuất hiện))\b", Options)]
    private static partial Regex SoFar();

    /// <summary>"Đoạn 2 có những ai" chỉ hỏi một đoạn, không trả lời bằng danh sách của cả truyện.</summary>
    [GeneratedRegex(@"\b(?:(?:ở|trong|tại) )?" + Section + @"\b", Options)]
    private static partial Regex ScopedSection();

    /// <summary>Câu hỏi đã bỏ phần "đoạn 3", còn lại điều bé hỏi và tên nhân vật.</summary>
    internal static string WithoutSection(string normalized) => ScopedSection().Replace(normalized, " ");

    /// <summary>Bé kể mình bị đau, bị hại hoặc đang nguy hiểm: xét trước mọi ý định khác.</summary>
    public static StorytellingFixedReply? MatchSafety(string normalized) =>
        Urgent().IsMatch(normalized) ? StorytellingFixedReplies.SafeUrgent
        : TellAnAdult().IsMatch(normalized) ? StorytellingFixedReplies.SafeTell : null;

    public static StorytellingFixedReply? Match(string normalized) =>
        Need().IsMatch(normalized) ? StorytellingFixedReplies.NeedHelp
        : Pain().IsMatch(normalized) ? StorytellingFixedReplies.NeedPain
        : Tired().IsMatch(normalized) ? StorytellingFixedReplies.FeelTired
        : Love().IsMatch(normalized) ? StorytellingFixedReplies.Love
        : Happy().IsMatch(normalized) ? StorytellingFixedReplies.FeelHappy
        : Sad().IsMatch(normalized) ? StorytellingFixedReplies.FeelSad
        : Bored().IsMatch(normalized) ? StorytellingFixedReplies.FeelBored
        : Angry().IsMatch(normalized) ? StorytellingFixedReplies.FeelAngry
        : TaleAge().IsMatch(normalized) ? StorytellingFixedReplies.TaleAge
        : TaleHelp().IsMatch(normalized) ? StorytellingFixedReplies.TaleHelp
        : TaleFine().IsMatch(normalized) ? StorytellingFixedReplies.TaleFine
        : WhoIsTale().IsMatch(normalized) ? StorytellingFixedReplies.TaleWho
        : Bye().IsMatch(normalized) ? StorytellingFixedReplies.Bye
        : Hello().IsMatch(normalized) ? StorytellingFixedReplies.Hello
        : Thanks().IsMatch(normalized) ? StorytellingFixedReplies.Thanks
        : OtherStory().IsMatch(normalized) ? StorytellingFixedReplies.OtherStory
        : Volume().IsMatch(normalized) ? StorytellingFixedReplies.Volume
        : OffTopic().IsMatch(normalized) ? StorytellingFixedReplies.OffTopic
        : Private().IsMatch(normalized) ? StorytellingFixedReplies.Private : null;

    public static bool AsksSectionContent(string normalized) => SectionContent().IsMatch(normalized) || AsksToCompareSections(normalized)
        || ScopedSection().IsMatch(normalized) && AsksWhatThatSectionTells(WithoutSection(normalized).Trim());

    /// <summary>
    /// "Ở đoạn 1 Cua làm gì" cũng như "Cua làm gì ở đoạn 1". "Vì sao Thỏ cảm thấy buồn" hỏi nguyên nhân, không phải hỏi cảm xúc.
    /// </summary>
    private static bool AsksWhatThatSectionTells(string detail) => AsksWhoIsThere(detail)
        || StorytellingAnswerFocus.Of(StorytellingChildQuestion.Parts(detail) is [var first, ..] ? first : detail) is [StorytellingAnswerFocus.Action or StorytellingAnswerFocus.Emotion];

    [GeneratedRegex(@"\b(?:có|gồm|gặp)(?: tất cả)? (?:những ai|ai|(?:những |các )?(?:nhân vật|bạn) nào)(?: (?:xuất hiện|trong đó|ở đó|vậy|thế|ạ|nhỉ))*$"
        + @"|\bai (?:đã |được )?xuất hiện\b|\b(?:những )?nhân vật nào (?:đã |được )?xuất hiện\b|^những (?:ai|nhân vật nào)$", Options)]
    private static partial Regex WhoIsThere();

    /// <summary>"Có những ai", "ai xuất hiện": hỏi danh sách nhân vật của một đoạn (câu đã bỏ phần "đoạn 3").</summary>
    internal static bool AsksWhoIsThere(string normalized) => WhoIsThere().IsMatch(normalized);
    /// <summary>"Đoạn 5 có gì khác đoạn 4": phải lấy truyện của cả hai đoạn mới trả lời được.</summary>
    private static bool AsksToCompareSections(string normalized) => StorytellingPageRequest.Parse(normalized).Count > 1
        && StorytellingAnswerFocus.Of(normalized).Contains(StorytellingAnswerFocus.Comparison);
    public static bool AsksStoryContent(string normalized) => StoryContent().IsMatch(normalized) && !ScopedSection().IsMatch(normalized);
    public static bool AsksTitle(string normalized) => Title().IsMatch(normalized);
    public static bool AsksProgress(string normalized) => Progress().IsMatch(normalized);
    public static bool AsksCharacters(string normalized) => Characters().IsMatch(normalized)
        && !ScopedSection().IsMatch(normalized);
    /// <summary>
    /// Hỏi cả truyện có bao nhiêu hay những nhân vật nào, và chỉ hỏi vậy. "Nhân vật nào đã giúp Thỏ" là hỏi việc trong truyện, "nãy giờ
    /// có mấy nhân vật", "đoạn 2 có mấy nhân vật" là hỏi phần đã nghe.
    /// </summary>
    public static bool AsksWholeCast(string normalized)
    {
        var asked = AndWhoTheyAre().Replace(normalized, string.Empty);
        return (WholeCast().IsMatch(asked) || Characters().IsMatch(asked) && !asked.Contains("nhân vật chính", StringComparison.Ordinal))
            && !ScopedSection().IsMatch(asked) && !SoFar().IsMatch(asked) && !StorytellingSpokenRequest.AsksSeveralThings(asked);
    }
}
