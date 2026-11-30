using StoryPlatform.Domain.Enums;
using T = StoryPlatform.Domain.Enums.ListeningInteractionType;

namespace StoryPlatform.Application.Features.RoadmapTemplates;

/// <summary>A đáp án xác định · B rubric · C chấm mềm giọng nói · D chỉ ghi nhận.</summary>
public enum SkillScoringMode { A = 1, B = 2, C = 3, D = 4 }

public sealed record RoadmapSkill(string Code, string Name, int Age, SkillDomain Domain,
    IReadOnlyList<ListeningInteractionType> InteractionTypes, SkillScoringMode Mode);

/// <summary>Kỹ năng theo tuổi của lộ trình mẫu (Plan lộ trình Tớ Kể Chuyện, mục 3). Không lưu bảng.</summary>
public static class RoadmapSkillCatalog
{
    public const int MinAge = 6;
    public const int MaxAge = 10;

    public static IReadOnlyList<RoadmapSkill> All { get; } =
    [
        S("DetailRecall", "Hiểu chi tiết", 6, SkillDomain.Cognition, SkillScoringMode.A, T.Checkpoint),
        S("DialogueMemory", "Ghi nhớ lời thoại", 6, SkillDomain.Cognition, SkillScoringMode.A, T.WhoSaidIt),
        S("Pronunciation", "Phát âm", 6, SkillDomain.Language, SkillScoringMode.C, T.RolePlay),
        S("LetterRecognition", "Nhận diện chữ", 6, SkillDomain.Language, SkillScoringMode.A, T.CharacterLetter),
        S("Prediction", "Dự đoán", 6, SkillDomain.Thinking, SkillScoringMode.D, T.PicturePrediction),
        S("Observation", "Quan sát", 7, SkillDomain.Cognition, SkillScoringMode.A, T.PictureSearch),
        S("Verification", "Kiểm chứng", 7, SkillDomain.Cognition, SkillScoringMode.A, T.TrueFalse),
        S("FollowInstructions", "Thực hiện chỉ dẫn", 7, SkillDomain.Thinking, SkillScoringMode.A, T.FollowAction),
        S("Sequencing", "Trình tự", 7, SkillDomain.Thinking, SkillScoringMode.A, T.EventOrdering),
        S("SentenceBuilding", "Xây dựng câu", 7, SkillDomain.Language, SkillScoringMode.B, T.SentenceBuilder),
        S("SentenceReadAloud", "Đọc to câu", 7, SkillDomain.Language, SkillScoringMode.C, T.SentenceBuilder),
        S("OralReading", "Đọc thành tiếng", 8, SkillDomain.Language, SkillScoringMode.C, T.AlternateReading),
        S("Inference", "Suy luận", 8, SkillDomain.Thinking, SkillScoringMode.A, T.InferenceQuestion),
        S("CauseEffect", "Nhân quả", 8, SkillDomain.Thinking, SkillScoringMode.A, T.CauseEffect),
        S("MainIdea", "Ý chính", 8, SkillDomain.Thinking, SkillScoringMode.A, T.SceneTitle),
        S("CharacterThought", "Hiểu suy nghĩ nhân vật", 8, SkillDomain.SocialEmotional, SkillScoringMode.B, T.ThoughtBubble),
        S("Reasoning", "Lập luận, suy luận giả định", 9, SkillDomain.Thinking, SkillScoringMode.D, T.CharacterTrial, T.WhatIf),
        S("Inconsistency", "Phát hiện bất nhất", 9, SkillDomain.Thinking, SkillScoringMode.A, T.FindWrongDetail),
        S("MainIdeaSelection", "Chọn lọc ý chính", 9, SkillDomain.Thinking, SkillScoringMode.B, T.StoryEditor),
        S("Relationships", "Hiểu quan hệ có hướng", 9, SkillDomain.SocialEmotional, SkillScoringMode.B, T.RelationshipMap),
        S("Logic", "Logic", 10, SkillDomain.Thinking, SkillScoringMode.A, T.LogicPuzzle),
        S("Comparison", "So sánh", 10, SkillDomain.Thinking, SkillScoringMode.A, T.CompareTable),
        S("Planning", "Tính khả thi, trình tự", 10, SkillDomain.ProblemSolving, SkillScoringMode.B, T.ProblemPlan),
        S("MultiStepCause", "Nhân quả nhiều bước", 10, SkillDomain.Thinking, SkillScoringMode.A, T.ConsequenceChain),
        S("StorylineLinking", "Liên kết tuyến truyện", 10, SkillDomain.Thinking, SkillScoringMode.A, T.ParallelTracks)
    ];

    private static readonly Dictionary<string, RoadmapSkill> ByCode = All.ToDictionary(s => s.Code);
    private static readonly Dictionary<SkillDomain, string> DomainNames = new()
    {
        [SkillDomain.Cognition] = "Nhận thức và ghi nhớ",
        [SkillDomain.Language] = "Ngôn ngữ và diễn đạt",
        [SkillDomain.Thinking] = "Tư duy và suy luận",
        [SkillDomain.SocialEmotional] = "Cảm xúc và xã hội",
        [SkillDomain.ProblemSolving] = "Giải quyết vấn đề"
    };

    public static RoadmapSkill? Find(string? code) =>
        code is not null && ByCode.TryGetValue(code, out var skill) ? skill : null;

    public static IReadOnlyList<RoadmapSkill> ForAge(int age) => All.Where(s => s.Age == age).ToList();
    public static IReadOnlyList<SkillDomain> DomainsForAge(int age) =>
        ForAge(age).Select(s => s.Domain).Distinct().Order().ToList();
    public static string DomainName(SkillDomain domain) => DomainNames[domain];
    /// <summary>Chỉ nhận đúng tên lĩnh vực (không phân biệt hoa thường); số và chuỗi ghép "A,B" bị từ chối.</summary>
    public static bool TryParseDomain(string? value, out SkillDomain domain)
    {
        var name = Enum.GetNames<SkillDomain>()
            .FirstOrDefault(n => string.Equals(n, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        domain = name is null ? default : Enum.Parse<SkillDomain>(name);
        return name is not null;
    }
    public static IReadOnlySet<ListeningInteractionType> TypesFor(IEnumerable<string> codes) =>
        codes.Select(Find).Where(s => s is not null).SelectMany(s => s!.InteractionTypes).ToHashSet();
    public static AgeBand BandFor(int age) => age <= 8 ? AgeBand.Age_6_8 : AgeBand.Age_9_10;

    private static RoadmapSkill S(string code, string name, int age, SkillDomain domain,
        SkillScoringMode mode, params ListeningInteractionType[] types) =>
        new(code, name, age, domain, types, mode);
}
