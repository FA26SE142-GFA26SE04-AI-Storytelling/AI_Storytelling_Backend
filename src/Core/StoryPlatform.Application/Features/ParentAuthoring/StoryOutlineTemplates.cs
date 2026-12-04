using System.Text.RegularExpressions;
using StoryPlatform.Application.Common.Exceptions;

namespace StoryPlatform.Application.Features.ParentAuthoring;

public sealed record OutlineField(string Key, string Label, string SupportGroup, bool IsRequired,
    int MaxLength, string[] Suggestions, string Example);
public sealed record OutlineTemplateSection(string Title, string TemplateText);
public sealed record StoryOutlineTemplate(string Id, string Title, string Description, string Purpose,
    int MinAge, int MaxAge, string Instruction, OutlineField[] Fields, OutlineTemplateSection[] Sections,
    IReadOnlyDictionary<string, string> ExampleValues);
public sealed record StoryOutlineTemplatePage(string Locale, string? Purpose, int Age, StoryOutlineTemplate[] Items);
public sealed record RenderStoryOutlineRequest(Dictionary<string, string>? Values);
public sealed record RenderStoryOutlineResult(string TemplateId, string Text, bool IsPlainText = true);

/// <summary>Deterministic story outlines for the parent manual editor. No AI or database writes.</summary>
public sealed class StoryOutlineTemplateService
{
    private static readonly Regex Slot = new(@"\{\{([a-z_]+)\}\}", RegexOptions.Compiled);
    private static readonly string[] Purposes = ["free", "family_memory", "understanding", "message"];

    private static readonly Dictionary<string, OutlineField> FieldLibrary = new(StringComparer.Ordinal)
    {
        ["person"] = F("person", "Nhân vật chính là ai?", "starting_point", "Bé Na", "Bé trai", "Bé gái", "Chú thỏ", "Chú mèo", "Robot"),
        ["place"] = F("place", "Câu chuyện diễn ra ở đâu?", "opening", "Công viên", "Gia đình", "Trường học", "Khu rừng", "Công viên", "Vũ trụ"),
        ["event"] = F("event", "Chuyện gì đã xảy ra?", "events", "Chiếc diều mắc trên cây", "Bị lạc đường", "Gặp bạn mới", "Mắc sai lầm", "Mất đồ vật", "Gặp thử thách"),
        ["ending"] = F("ending", "Câu chuyện kết thúc thế nào?", "ending", "Cả nhà vui vẻ trở về", "Tìm được đường về", "Làm hòa với bạn", "Cùng giải quyết vấn đề"),
        ["goal"] = F("goal", "Nhân vật muốn làm gì?", "starting_point", "Tìm một bông hoa phát sáng", "Khám phá khu rừng", "Giúp một người bạn", "Tìm đồ bị mất"),
        ["feeling"] = F("feeling", "Nhân vật cảm thấy thế nào?", "emotion", "Lo lắng", "Vui vẻ", "Buồn bã", "Lo lắng", "Tò mò", "Tức giận"),
        ["action"] = F("action", "Nhân vật giải quyết thế nào?", "events", "Nhờ chú sóc chỉ đường", "Nhờ người lớn giúp", "Thử một cách khác", "Cùng bạn tìm cách"),
        ["lesson"] = F("lesson", "Bài học muốn gửi đến trẻ", "ending", "Biết nhờ giúp đỡ", "Trung thực", "Chia sẻ", "Dũng cảm", "Kiên trì", "Yêu thương"),
        ["companion"] = F("companion", "Ai tham gia cùng nhân vật?", "starting_point", "Bố và mẹ", "Bố", "Mẹ", "Ông bà", "Một người bạn"),
        ["time"] = F("time", "Chuyện diễn ra khi nào?", "opening", "Chủ nhật tuần trước", "Buổi sáng", "Cuối tuần", "Ngày sinh nhật"),
        ["activity"] = F("activity", "Mọi người đang làm gì?", "opening", "Cùng nhau thả diều", "Đi dạo", "Làm bánh", "Cùng chơi"),
        ["message"] = F("message", "Điều muốn con ghi nhớ", "ending", "Niềm vui khi ở bên gia đình", "Bố mẹ luôn yêu con", "Cùng nhau cố gắng", "Biết quan tâm người khác"),
        ["mistake"] = F("mistake", "Nhân vật làm gì chưa đúng?", "events", "Tự ý lấy đồ chơi của bạn", "Quên giữ lời hứa", "Nói dối", "Không chia sẻ"),
        ["consequence"] = F("consequence", "Hành động đó dẫn đến điều gì?", "events", "Bạn thỏ buồn", "Bạn buồn", "Đồ chơi bị hỏng", "Mọi người lo lắng"),
        ["helper"] = F("helper", "Ai giúp nhân vật hiểu vấn đề?", "dialogue", "Cô giáo", "Bố", "Mẹ", "Một người bạn"),
        ["problem"] = F("problem", "Nhân vật gặp vấn đề gì?", "events", "Chưa biết bay", "Chưa biết làm", "Mất tự tin", "Gặp thử thách"),
        ["support"] = F("support", "Nhân vật nhận được giúp đỡ gì?", "dialogue", "Chim mẹ hướng dẫn tập bay", "Bố mẹ lắng nghe", "Bạn cùng luyện tập", "Cô giáo chỉ dẫn"),
        ["words"] = F("words", "Lời động viên là gì?", "dialogue", "Con hãy thử thêm một lần nữa nhé!", "Con làm được mà!", "Mình cùng thử nhé!", "Đừng bỏ cuộc!"),
        ["reason"] = F("reason", "Vì sao vấn đề xảy ra?", "events", "Nhân vật vội vàng", "Hiểu lầm", "Thiếu chuẩn bị", "Chưa lắng nghe"),
        ["choice"] = F("choice", "Nhân vật đã cân nhắc lựa chọn nào?", "events", "Tự thử lại hoặc nhờ giúp đỡ", "Tự giải quyết", "Nhờ bạn giúp", "Hỏi người lớn"),
        ["change"] = F("change", "Nhân vật thay đổi thế nào?", "emotion", "Tự tin hơn", "Biết lắng nghe", "Biết chia sẻ", "Can đảm hơn"),
        ["transition"] = F("transition", "Điều gì dẫn sang phần tiếp theo?", "transition", "Sáng hôm sau, nhân vật thử lại", "Một lúc sau", "Sáng hôm sau", "Đúng lúc ấy"),
    };

    private static readonly StoryOutlineTemplate[] Templates =
    [
        T("adventure", "Chuyến phiêu lưu kỳ thú", "free", "Khám phá, vượt qua thử thách", "person place goal event feeling action ending lesson transition",
            ("Mở đầu", "{{person}} ở {{place}}. Nhân vật muốn {{goal}}."),
            ("Diễn biến", "Nhân vật gặp {{event}}. Nhân vật cảm thấy {{feeling}}."), ("Chuyển tiếp", "{{transition}}."),
            ("Giải quyết", "Nhân vật vượt qua khó khăn bằng cách {{action}}."),
            ("Kết thúc", "{{ending}}."), ("Bài học", "{{lesson}}.")),
        T("special-friend", "Một người bạn đặc biệt", "free", "Tình bạn, gặp gỡ nhân vật mới", "person place event ending companion feeling action lesson",
            ("Mở đầu", "{{person}} ở {{place}}. Nhân vật gặp {{companion}}."), ("Diễn biến", "{{event}}. {{person}} cảm thấy {{feeling}}."),
            ("Giải quyết", "Hai bạn {{action}}."), ("Kết thúc", "{{ending}}."), ("Bài học", "{{lesson}}.")),
        T("surprise", "Điều bất ngờ hôm nay", "free", "Phát triển từ một sự kiện bất ngờ", "person place event ending activity feeling action lesson",
            ("Mở đầu", "{{person}} ở {{place}}. Nhân vật đang {{activity}}."), ("Diễn biến", "Bất ngờ, {{event}}. Nhân vật cảm thấy {{feeling}}."),
            ("Giải quyết", "Nhân vật {{action}}."), ("Kết thúc", "{{ending}}."), ("Bài học", "{{lesson}}.")),
        T("memorable-day", "Một ngày đáng nhớ", "family_memory", "Kể lại kỷ niệm gia đình", "person companion time place activity event action feeling ending message",
            ("Mở đầu", "{{person}} ở {{place}}. Vào {{time}}, nhân vật cùng {{companion}} đến đó."),
            ("Diễn biến", "Mọi người cùng {{activity}}. Trong lúc đó, {{event}}."), ("Giải quyết", "Cả nhà {{action}}."),
            ("Cảm xúc", "{{person}} cảm thấy {{feeling}}."), ("Kết thúc", "{{ending}}. {{message}}.")),
        T("first-time", "Lần đầu tiên của con", "family_memory", "Trải nghiệm mới của trẻ", "person place event ending companion time activity feeling action message",
            ("Mở đầu", "{{person}} ở {{place}}. Vào {{time}}, nhân vật cùng {{companion}} đến đó."), ("Diễn biến", "{{event}}. Lần đầu {{activity}}."),
            ("Giải quyết", "Cả nhà {{action}}."), ("Cảm xúc", "{{person}} cảm thấy {{feeling}}."), ("Kết thúc", "{{ending}}. {{message}}.")),
        T("family-moment", "Khoảnh khắc bên gia đình", "family_memory", "Những điều giản dị, ý nghĩa", "person place event ending companion time activity feeling action message",
            ("Mở đầu", "{{person}} ở {{place}}. {{time}}, nhân vật cùng {{companion}} bên nhau."), ("Diễn biến", "{{event}}. Cả nhà {{activity}}."),
            ("Giải quyết", "Mọi người {{action}}."), ("Cảm xúc", "{{person}} cảm thấy {{feeling}}."), ("Kết thúc", "{{ending}}. {{message}}.")),
        T("learn-mistake", "Học từ một sai lầm", "understanding", "Nhận ra và sửa chữa lỗi sai", "person place mistake consequence event feeling helper action ending lesson",
            ("Mở đầu", "{{person}} đang ở {{place}}."), ("Diễn biến", "{{event}}. Nhân vật đã {{mistake}}, dẫn đến {{consequence}}."),
            ("Cảm xúc", "Nhân vật cảm thấy {{feeling}}."), ("Nhận thức", "Nhờ {{helper}}, nhân vật hiểu ra sai lầm."),
            ("Giải quyết", "Nhân vật {{action}}."), ("Kết thúc", "{{ending}}."), ("Bài học", "{{lesson}}.")),
        T("discover", "Khám phá điều mới", "understanding", "Giải đáp sự tò mò của trẻ", "person place event ending goal feeling helper action lesson",
            ("Mở đầu", "{{person}} ở {{place}}. Nhân vật muốn {{goal}}."), ("Diễn biến", "{{event}}. Nhân vật cảm thấy {{feeling}}."),
            ("Giải quyết", "Nhờ {{helper}}, nhân vật {{action}}."), ("Kết thúc", "{{ending}}."), ("Bài học", "{{lesson}}.")),
        T("face-fear", "Vượt qua nỗi sợ", "understanding", "Hiểu và kiểm soát cảm xúc", "person place event ending problem feeling helper action lesson",
            ("Mở đầu", "{{person}} ở {{place}}. Nhân vật gặp {{problem}}."), ("Diễn biến", "{{event}}. Nhân vật cảm thấy {{feeling}}."),
            ("Giải quyết", "Nhờ {{helper}}, nhân vật {{action}}."), ("Kết thúc", "{{ending}}."), ("Bài học", "{{lesson}}.")),
        T("parents-message", "Điều bố mẹ muốn nói", "message", "Truyền tải lời nhắn yêu thương", "person companion place problem event feeling support words action ending message",
            ("Mở đầu", "{{person}} ở {{place}}. Nhân vật cùng {{companion}}."), ("Diễn biến", "{{event}}. Nhân vật gặp {{problem}}. Nhân vật cảm thấy {{feeling}}."),
            ("Đồng hành", "Nhân vật nhận được sự giúp đỡ: {{support}}."), ("Lời thoại", "“{{words}}”"),
            ("Giải quyết", "Nhân vật cố gắng {{action}}."), ("Kết thúc", "{{ending}}."), ("Thông điệp", "{{message}}.")),
        T("you-can-do-it", "Con có thể làm được", "message", "Khích lệ sự tự tin", "person place event ending companion problem feeling support words action message",
            ("Mở đầu", "{{person}} ở {{place}}. Nhân vật cùng {{companion}}."), ("Diễn biến", "{{event}}. Nhân vật gặp {{problem}}. Nhân vật cảm thấy {{feeling}}."),
            ("Đồng hành", "{{support}}."), ("Lời thoại", "“{{words}}”"), ("Giải quyết", "Nhân vật {{action}}."),
            ("Kết thúc", "{{ending}}."), ("Thông điệp", "{{message}}.")),
        T("kind-act", "Một hành động tử tế", "message", "Chia sẻ, giúp đỡ người khác", "person place event ending companion feeling support words action message",
            ("Mở đầu", "{{person}} ở {{place}}. Nhân vật gặp {{companion}}."), ("Diễn biến", "{{event}}. Nhân vật cảm thấy {{feeling}}."),
            ("Đồng hành", "{{support}}."), ("Lời thoại", "“{{words}}”"), ("Giải quyết", "Nhân vật {{action}}."),
            ("Kết thúc", "{{ending}}."), ("Thông điệp", "{{message}}.")),
    ];

    public StoryOutlineTemplatePage Get(string locale = "vi", string? purpose = null, int age = 8)
    {
        Validate(locale, purpose, age);
        return new(locale, purpose, age, Templates.Where(t => purpose is null || t.Purpose == purpose)
            .Select(t => ForAge(t, age)).ToArray());
    }

    public StoryOutlineTemplate GetById(string id, int age = 8)
    {
        Validate("vi", null, age);
        return ForAge(Templates.SingleOrDefault(t => t.Id == id) ?? throw new NotFoundException("StoryOutlineTemplate", id), age);
    }

    public RenderStoryOutlineResult Render(string id, int age, RenderStoryOutlineRequest request)
    {
        var template = GetById(id, age);
        var values = request.Values ?? new Dictionary<string, string>();
        var allowed = template.Fields.Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        if (values.Keys.Any(k => !allowed.Contains(k)) || template.Fields.Any(f =>
                (f.IsRequired && (!values.TryGetValue(f.Key, out var value) || string.IsNullOrWhiteSpace(value))) ||
                (values.TryGetValue(f.Key, out var entered) && entered is { Length: > 500 })))
            throw new BadRequestException("OUTLINE_VALUES_INVALID");

        var lines = new List<string>();
        foreach (var section in template.Sections)
        {
            var sentences = Regex.Split(section.TemplateText, @"(?<=[.!?])\s+")
                .Where(sentence => Slot.Matches(sentence).All(m =>
                    values.TryGetValue(m.Groups[1].Value, out var value) && !string.IsNullOrWhiteSpace(value)))
                .Select(sentence => Slot.Replace(sentence, m => values[m.Groups[1].Value].Trim()))
                .ToArray();
            if (sentences.Length > 0) lines.Add(section.Title + "\n" + string.Join(" ", sentences));
        }
        return new(id, string.Join("\n\n", lines));
    }

    private static void Validate(string locale, string? purpose, int age)
    {
        if (locale != "vi" || age is < 6 or > 10 || (purpose is not null && !Purposes.Contains(purpose)))
            throw new BadRequestException("OUTLINE_FILTER_INVALID");
    }

    private static StoryOutlineTemplate ForAge(StoryOutlineTemplate template, int age)
    {
        var youngKeys = template.Fields.Where(f => f.IsRequired).Select(f => f.Key)
            .Concat(template.Fields.Where(f => !f.IsRequired).Take(4).Select(f => f.Key)).ToHashSet(StringComparer.Ordinal);
        var fields = age <= 8 ? template.Fields.Where(f => youngKeys.Contains(f.Key)).ToArray() :
            template.Fields.Concat(new[] { "reason", "choice", "change" }
                .Take(Math.Max(0, 12 - template.Fields.Length)).Select(k => FieldLibrary[k])).ToArray();
        return template with
        {
            MinAge = age <= 8 ? 6 : 9, MaxAge = age <= 8 ? 8 : 10, Fields = fields,
            Sections = age <= 8 ? template.Sections : template.Sections.Concat(new[]
            {
                new OutlineTemplateSection("Suy ngẫm", "Vấn đề xảy ra vì {{reason}}. Nhân vật cân nhắc {{choice}}. Sau câu chuyện, nhân vật {{change}}.")
            }).ToArray(),
            ExampleValues = fields.ToDictionary(f => f.Key, f => f.Example)
        };
    }

    private static OutlineField F(string key, string label, string group, string example, params string[] suggestions) =>
        new(key, label, group, false, 500, suggestions, example);

    private static StoryOutlineTemplate T(string id, string title, string purpose, string description, string fieldKeys,
        params (string Title, string Text)[] sections)
    {
        var keys = fieldKeys.Split(' ');
        var fields = keys.Select(k => FieldLibrary[k] with { IsRequired = k is "person" or "place" or "event" or "ending" }).ToArray();
        var examples = fields.ToDictionary(f => f.Key, f => f.Example);
        if (id == "adventure")
        {
            examples["person"] = "Chú thỏ Bông";
            examples["place"] = "Khu rừng Cầu Vồng";
            examples["event"] = "Bị lạc đường";
            examples["ending"] = "Tìm được bông hoa và trở về nhà";
            examples["feeling"] = "Lo lắng và sợ hãi";
            examples["action"] = "Nhờ chú sóc chỉ đường";
            examples["lesson"] = "Biết nhờ giúp đỡ khi gặp khó khăn";
        }
        if (id == "learn-mistake")
        {
            examples["person"] = "Chú gấu Nâu";
            examples["place"] = "Lớp học";
            examples["event"] = "Bạn thỏ buồn vì mất đồ chơi";
            examples["ending"] = "Hai bạn lại chơi cùng nhau";
            examples["feeling"] = "Hối hận";
            examples["action"] = "Xin lỗi và trả lại đồ chơi";
            examples["lesson"] = "Tôn trọng đồ dùng của người khác";
        }
        if (id == "parents-message")
        {
            examples["person"] = "Chú chim nhỏ";
            examples["companion"] = "Chim mẹ";
            examples["place"] = "Tổ chim";
            examples["event"] = "Chú chim muốn thử bay";
            examples["ending"] = "Có thể tự bay";
            examples["feeling"] = "Thiếu tự tin";
            examples["action"] = "Tập bay mỗi ngày";
            examples["message"] = "Bố mẹ luôn tin tưởng con";
        }
        return new(id, title, description, purpose, 6, 10,
            "Điền ý ngắn, xem trước dàn ý rồi xác nhận chèn vào bản thảo. Bạn có thể sửa toàn bộ nội dung sau khi chèn.",
            fields.Select(f => f with { Example = examples[f.Key] }).ToArray(),
            sections.Select(s => new OutlineTemplateSection(s.Title, s.Text)).ToArray(), examples);
    }
}
