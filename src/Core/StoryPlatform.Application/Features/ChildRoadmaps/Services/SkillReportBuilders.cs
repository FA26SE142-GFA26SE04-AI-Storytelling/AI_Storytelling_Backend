using StoryPlatform.Application.Features.RoadmapTemplates;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.ChildRoadmaps.Services;

public static class SkillLabels
{
    public const string Good = "Good";
    public const string Developing = "Developing";
    public const string NeedsPractice = "NeedsPractice";
    public const string InsufficientData = "InsufficientData";
    public const string VoiceObservation = "VoiceObservation";
    public const string ParticipationOnly = "ParticipationOnly";

    public static string Text(string label) => label switch
    {
        Good => "Thực hiện tốt",
        Developing => "Đang phát triển",
        NeedsPractice => "Cần ưu tiên rèn luyện",
        VoiceObservation => "Quan sát riêng",
        ParticipationOnly => "Chỉ ghi nhận",
        _ => "Chưa đủ dữ liệu"
    };
}

/// <summary>Hồ sơ kỹ năng của bé theo cửa sổ 30 ngày (spec 2026-11-30 mục 5). Thuần, không truy cập DB.</summary>
public static class SkillProfileBuilder
{
    public static bool Matches(RoadmapSkill skill, ListeningInteractionType type, int? targetAge) =>
        targetAge == skill.Age && skill.InteractionTypes.Contains(type);

    public static List<ChildSkillResultDto> Build(
        IEnumerable<RoadmapSkill> skills, IReadOnlyList<ScoredInteraction> scored,
        IReadOnlyList<VoiceRecord> voice, DateTime now)
    {
        var since = now.AddDays(-SkillReportPolicy.WindowDays);
        return skills.Select(skill => BuildOne(
            skill,
            scored.Where(item => item.At >= since && item.At <= now && Matches(skill, item.Type, item.TargetAge)).ToList(),
            voice.Where(item => item.At >= since && item.At <= now && Matches(skill, item.Type, item.TargetAge)).ToList())).ToList();
    }

    public static ChildSkillVoiceDto? VoiceStats(RoadmapSkill skill, IEnumerable<VoiceRecord> voice)
    {
        var records = voice.Where(item => Matches(skill, item.Type, item.TargetAge)).ToList();
        return records.Count == 0
            ? null
            : new ChildSkillVoiceDto
            {
                Recordings = records.Count,
                GoodWords = records.Sum(item => item.Good),
                RetryWords = records.Sum(item => item.Retry),
                SkippedWords = records.Sum(item => item.Skipped),
                TotalWords = records.Sum(item => item.Total)
            };
    }

    private static ChildSkillResultDto BuildOne(
        RoadmapSkill skill, IReadOnlyList<ScoredInteraction> scored, IReadOnlyList<VoiceRecord> voice)
    {
        var valid = scored.Where(item => item.Score != null && skill.Mode is SkillScoringMode.A or SkillScoringMode.B).ToList();
        var dto = new ChildSkillResultDto
        {
            Code = skill.Code,
            Name = skill.Name,
            Domain = skill.Domain.ToString(),
            DomainName = RoadmapSkillCatalog.DomainName(skill.Domain),
            ScoringMode = skill.Mode.ToString(),
            ValidTurns = valid.Count,
            StoryCount = valid.Select(item => item.StoryId).Distinct().Count(),
            ParticipatedCount = scored.Count(item => item.Participated)
        };

        switch (skill.Mode)
        {
            case SkillScoringMode.C:
                dto.Voice = VoiceStats(skill, voice);
                dto.Label = dto.Voice == null ? SkillLabels.InsufficientData : SkillLabels.VoiceObservation;
                dto.Note = "Chỉ quan sát, không dùng để xếp hạng hay kết luận.";
                break;
            case SkillScoringMode.D:
                dto.Label = SkillLabels.ParticipationOnly;
                dto.Note = "Chỉ ghi nhận việc tham gia, không tính điểm.";
                break;
            default:
                if (valid.Count > 0)
                {
                    dto.ObservedScore = Math.Round(valid.Average(item => item.Score!.Value), 1);
                }

                if (valid.Count >= SkillReportPolicy.MinTurns && dto.StoryCount >= SkillReportPolicy.MinStories)
                {
                    dto.Score = dto.ObservedScore;
                    var average = valid.Average(item => item.Score!.Value);
                    dto.Label = average >= SkillReportPolicy.GoodAt ? SkillLabels.Good
                        : average >= SkillReportPolicy.DevelopingAt ? SkillLabels.Developing
                        : SkillLabels.NeedsPractice;
                }
                else
                {
                    dto.Label = SkillLabels.InsufficientData;
                    dto.Note = $"Cần ít nhất {SkillReportPolicy.MinTurns} lượt từ {SkillReportPolicy.MinStories} truyện trong {SkillReportPolicy.WindowDays} ngày.";
                }

                break;
        }

        dto.LabelText = SkillLabels.Text(dto.Label);
        return dto;
    }
}

/// <summary>Báo cáo một kỹ năng của một đăng ký lộ trình: tổng quan và so sánh trước / sau (spec 2026-11-30 mục 6).</summary>
public static class EnrollmentReportBuilder
{
    public static ChildEnrollmentSkillReportDto Build(
        RoadmapSkill skill, IReadOnlyList<ChildRoadmapItem> items,
        IReadOnlyList<ScoredInteraction> scored, IReadOnlyList<VoiceRecord> voice)
    {
        var storyIds = items.Select(item => item.StoryId).ToHashSet();
        var mine = scored.Where(item => storyIds.Contains(item.StoryId)
                                        && SkillProfileBuilder.Matches(skill, item.Type, item.TargetAge)).ToList();
        var valid = mine.Where(item => item.Score != null).ToList();
        var dto = new ChildEnrollmentSkillReportDto
        {
            Code = skill.Code,
            Name = skill.Name,
            ScoringMode = skill.Mode.ToString(),
            ParticipatedCount = mine.Count(item => item.Participated)
        };

        if (skill.Mode is SkillScoringMode.C or SkillScoringMode.D)
        {
            dto.Voice = skill.Mode == SkillScoringMode.C
                ? SkillProfileBuilder.VoiceStats(skill, voice.Where(item => storyIds.Contains(item.StoryId)))
                : null;
            dto.Comparison = NotComparable("mode_not_scored", "Kỹ năng này không chấm điểm nên không so sánh trước và sau.");
            return dto;
        }

        dto.OverallTurns = valid.Count;
        dto.OverallScore = valid.Count == 0 ? null : Math.Round(valid.Average(item => item.Score!.Value), 1);
        dto.Comparison = Compare(
            valid.Where(item => StoriesOf(items, RoadmapPhase.Familiarize).Contains(item.StoryId)).ToList(),
            valid.Where(item => StoriesOf(items, RoadmapPhase.Apply).Contains(item.StoryId)).ToList());
        return dto;
    }

    private static HashSet<int> StoriesOf(IReadOnlyList<ChildRoadmapItem> items, RoadmapPhase phase) =>
        items.Where(item => item.Phase == phase).Select(item => item.StoryId).ToHashSet();

    private static ChildSkillComparisonDto Compare(List<ScoredInteraction> before, List<ScoredInteraction> after)
    {
        if (before.Count == 0)
        {
            return NotComparable("no_before", "Chưa có kết quả ở giai đoạn Làm quen.", before.Count, after.Count);
        }

        if (after.Count == 0)
        {
            return NotComparable("no_after", "Chưa có kết quả ở giai đoạn Vận dụng.", before.Count, after.Count);
        }

        if (before.Concat(after).Any(item => item.ReadingLevel == null))
        {
            return NotComparable(
                "difficulty_unknown", "Thiếu mức độ khó của truyện nên không so sánh.", before.Count, after.Count);
        }

        var gap = Math.Abs(before.Average(item => item.ReadingLevel!.Value) - after.Average(item => item.ReadingLevel!.Value));
        if (gap > SkillReportPolicy.MaxReadingLevelGap)
        {
            return NotComparable(
                "difficulty_gap", "Độ khó hai giai đoạn chênh nhau nhiều nên không so sánh.", before.Count, after.Count);
        }

        var beforeScore = before.Average(item => item.Score!.Value);
        var afterScore = after.Average(item => item.Score!.Value);
        var small = before.Count < SkillReportPolicy.MinTurns || after.Count < SkillReportPolicy.MinTurns;
        return new ChildSkillComparisonDto
        {
            Status = "Compared",
            BeforeScore = Math.Round(beforeScore, 1),
            AfterScore = Math.Round(afterScore, 1),
            BeforeTurns = before.Count,
            AfterTurns = after.Count,
            Delta = Math.Round(afterScore - beforeScore, 1),
            SmallSample = small,
            Note = small ? "Mẫu nhỏ, chỉ tham khảo." : null
        };
    }

    private static ChildSkillComparisonDto NotComparable(string reason, string note, int before = 0, int after = 0) => new()
    {
        Status = "NotComparable", Reason = reason, Note = note, BeforeTurns = before, AfterTurns = after
    };
}
