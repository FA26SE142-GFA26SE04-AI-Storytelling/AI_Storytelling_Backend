using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.RoadmapTemplates.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.RoadmapTemplates.Services;

public class RoadmapSubmissionChecker : IRoadmapSubmissionChecker
{
    private readonly IUnitOfWork _unitOfWork;

    public RoadmapSubmissionChecker(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<List<RoadmapCheck>> EvaluateAsync(
        ReadingRoadmap roadmap,
        IReadOnlyList<ReadingRoadmapItem> items,
        CancellationToken cancellationToken = default)
    {
        var storyIds = items.Select(item => item.StoryId).Distinct().ToList();
        var stories = await _unitOfWork.Repository<Story>().FindAsync(
            story => storyIds.Contains(story.Id), cancellationToken: cancellationToken);
        var byId = stories.ToDictionary(story => story.Id);

        var checks = new List<RoadmapCheck>
        {
            items.Count > 0
                ? Pass(RoadmapCheckCodes.NotEmpty, "Bộ có truyện.")
                : Fail(RoadmapCheckCodes.NotEmpty, "Bộ phải có ít nhất một truyện.")
        };

        var notReady = items
            .Where(item => !byId.TryGetValue(item.StoryId, out var story) || !RoadmapEligibility.IsEligible(story))
            .Select(item => item.StoryId).ToList();
        checks.Add(notReady.Count == 0
            ? Pass(RoadmapCheckCodes.StoriesReady, "Mọi truyện là thư viện công khai đang công khai.")
            : Fail(RoadmapCheckCodes.StoriesReady,
                $"Truyện không phải thư viện công khai đang công khai: {Names(notReady, byId)}."));

        var ageText = RoadmapAge.ToText(roadmap.AgeBand);
        var wrongAge = items
            .Where(item => byId.TryGetValue(item.StoryId, out var story) && story.AgeBand != ageText)
            .Select(item => item.StoryId).ToList();
        checks.Add(wrongAge.Count == 0
            ? Pass(RoadmapCheckCodes.AgeMatch, "Độ tuổi từng truyện trùng độ tuổi của bộ.")
            : Fail(RoadmapCheckCodes.AgeMatch,
                $"Truyện lệch độ tuổi {ageText} của bộ: {Names(wrongAge, byId)}."));

        var wrongLevel = items
            .Where(item => byId.TryGetValue(item.StoryId, out var story)
                           && (!story.ReadingLevel.HasValue
                               || story.ReadingLevel < roadmap.ReadingLevelMin
                               || story.ReadingLevel > roadmap.ReadingLevelMax))
            .Select(item => item.StoryId).ToList();
        checks.Add(wrongLevel.Count == 0
            ? Pass(RoadmapCheckCodes.LevelInRange, "Reading level từng truyện nằm trong khoảng của bộ.")
            : Fail(RoadmapCheckCodes.LevelInRange,
                $"Truyện thiếu hoặc lệch reading level {roadmap.ReadingLevelMin}-{roadmap.ReadingLevelMax}: "
                + $"{Names(wrongLevel, byId)}."));

        var duplicated = items.GroupBy(item => item.StoryId).Where(group => group.Count() > 1)
            .Select(group => group.Key).ToList();
        checks.Add(duplicated.Count == 0
            ? Pass(RoadmapCheckCodes.NoDuplicateStories, "Không có truyện trùng.")
            : Fail(RoadmapCheckCodes.NoDuplicateStories, $"Truyện bị trùng trong bộ: {Names(duplicated, byId)}."));

        var roadmapId = roadmap.Id;
        var codes = (await _unitOfWork.Repository<ReadingRoadmapSkill>().FindAsync(
                skill => skill.ReadingRoadmapId == roadmapId && !skill.IsDeleted,
                cancellationToken: cancellationToken))
            .Select(skill => skill.SkillCode).Distinct().ToList();
        checks.AddRange(await CheckSkillsAsync(roadmap, items, codes, byId, cancellationToken));
        checks.Add(await CheckComboAsync(roadmap, codes, cancellationToken));
        return checks;
    }

    private async Task<List<RoadmapCheck>> CheckSkillsAsync(
        ReadingRoadmap roadmap, IReadOnlyList<ReadingRoadmapItem> items, IReadOnlyList<string> codes,
        IReadOnlyDictionary<int, Story> byId, CancellationToken cancellationToken)
    {
        var skills = RoadmapSkillCatalog.All.Where(skill => codes.Contains(skill.Code)).ToList();
        var valid = roadmap.TargetAge is int age && roadmap.Domain is { } domain && codes.Count > 0
                    && skills.Count == codes.Count
                    && skills.All(skill => skill.Age == age && skill.Domain == domain);
        var result = new List<RoadmapCheck>
        {
            valid
                ? Pass(RoadmapCheckCodes.SkillsValid, "Bộ có tuổi, lĩnh vực và kỹ năng hợp lệ.")
                : Fail(RoadmapCheckCodes.SkillsValid, "Bộ phải có tuổi, lĩnh vực và kỹ năng hợp lệ.")
        };
        if (!valid)
        {
            const string skipped = "Bỏ qua vì bộ chưa có kỹ năng hợp lệ.";
            result.Add(Pass(RoadmapCheckCodes.PhasesComplete, skipped));
            result.Add(Pass(RoadmapCheckCodes.FocusReady, skipped));
            result.Add(Pass(RoadmapCheckCodes.SkillsCovered, skipped));
            result.Add(Pass(RoadmapCheckCodes.EnoughEvidence, skipped));
            return result;
        }

        var targetAge = roadmap.TargetAge!.Value;
        var phases = items.OrderBy(item => item.Position).Select(item => item.Phase).ToList();
        var phasesOk = phases.All(phase => phase.HasValue)
                       && Enum.GetValues<RoadmapPhase>().All(phase => phases.Contains(phase))
                       && phases.Zip(phases.Skip(1)).All(pair => pair.First <= pair.Second);
        result.Add(phasesOk
            ? Pass(RoadmapCheckCodes.PhasesComplete, "Đủ ba giai đoạn theo đúng thứ tự.")
            : Fail(RoadmapCheckCodes.PhasesComplete,
                "Mỗi truyện cần giai đoạn; bộ cần đủ Làm quen, Rèn luyện, Vận dụng theo đúng thứ tự."));

        var allowed = RoadmapSkillCatalog.TypesFor(codes);
        var ready = await RoadmapInteractionReadiness.LoadAsync(
            _unitOfWork, items.Select(item => item.StoryId).ToList(), targetAge, cancellationToken);
        var notReady = items
            .Where(item => item.FocusInteractionType is not { } focus
                           || !allowed.Contains(focus) || !ready[item.StoryId].Contains(focus))
            .Select(item => item.StoryId).ToList();
        result.Add(notReady.Count == 0
            ? Pass(RoadmapCheckCodes.FocusReady, "Mọi truyện có tương tác trọng tâm dùng được.")
            : Fail(RoadmapCheckCodes.FocusReady,
                $"Truyện chưa có tương tác trọng tâm dùng được cho bé {targetAge} tuổi: {Names(notReady, byId)}."));

        var focusTypes = items.Where(item => item.FocusInteractionType.HasValue)
            .Select(item => item.FocusInteractionType!.Value).ToList();
        var uncovered = skills.Where(skill => !skill.InteractionTypes.Any(focusTypes.Contains)).ToList();
        result.Add(uncovered.Count == 0
            ? Pass(RoadmapCheckCodes.SkillsCovered, "Mỗi kỹ năng có truyện luyện.")
            : Fail(RoadmapCheckCodes.SkillsCovered,
                $"Kỹ năng chưa có truyện luyện: {string.Join(", ", uncovered.Select(skill => skill.Name))}."));

        var thin = skills.Where(skill => skill.Mode is SkillScoringMode.C or SkillScoringMode.D
                                         || focusTypes.Count(skill.InteractionTypes.Contains)
                                         < RoadmapTemplatePolicy.MinStoriesPerSkillForEvidence)
            .ToList();
        result.Add(thin.Count == 0
            ? Pass(RoadmapCheckCodes.EnoughEvidence, "Đủ dữ liệu đánh giá.")
            : new RoadmapCheck(RoadmapCheckCodes.EnoughEvidence, false,
                $"Dữ liệu đánh giá ít: {string.Join(", ", thin.Select(skill => skill.Name))}.", IsWarning: true));
        return result;
    }

    /// <summary>Trùng khi có bộ công khai khác cùng tuổi đích và cùng tập kỹ năng (bộ mẫu cũ không tuổi không chặn).</summary>
    private async Task<RoadmapCheck> CheckComboAsync(
        ReadingRoadmap roadmap, IReadOnlyList<string> codes, CancellationToken cancellationToken)
    {
        const string ok = "Không có bộ công khai trùng tuổi và kỹ năng.";
        if (roadmap.TargetAge is not int age)
        {
            return Pass(RoadmapCheckCodes.ComboUnique, ok);
        }

        var roadmapId = roadmap.Id;
        var sourceId = roadmap.ClonedFromId ?? 0;
        var others = await _unitOfWork.Repository<ReadingRoadmap>().FindAsync(
            other => other.Id != roadmapId
                     && other.Id != sourceId
                     && !other.IsDeleted
                     && other.Status == RoadmapTemplateStatus.Published
                     && other.ArchivedAt == null
                     && other.TargetAge == age,
            cancellationToken: cancellationToken);
        var otherIds = others.Select(other => other.Id).ToList();
        var otherSkills = otherIds.Count == 0
            ? new List<ReadingRoadmapSkill>()
            : (await _unitOfWork.Repository<ReadingRoadmapSkill>().FindAsync(
                skill => otherIds.Contains(skill.ReadingRoadmapId) && !skill.IsDeleted,
                cancellationToken: cancellationToken)).ToList();
        var mine = codes.ToHashSet();
        var existing = others.OrderBy(other => other.Id).FirstOrDefault(other => otherSkills
            .Where(skill => skill.ReadingRoadmapId == other.Id).Select(skill => skill.SkillCode)
            .ToHashSet().SetEquals(mine));
        return existing == null
            ? Pass(RoadmapCheckCodes.ComboUnique, ok)
            : new RoadmapCheck(
                RoadmapCheckCodes.ComboUnique,
                false,
                $"Đã có bộ công khai cùng tuổi và cùng kỹ năng (bộ {existing.Id}). "
                + "Hãy Nhân bản bộ đó thay vì tạo bộ mới.",
                existing.Id);
    }

    private static RoadmapCheck Pass(string code, string message) => new(code, true, message);
    private static RoadmapCheck Fail(string code, string message) => new(code, false, message);
    /// <summary>Tên truyện để người soạn nhận ra truyện nào lỗi; thiếu truyện thì ghi "Truyện #id".</summary>
    private static string Names(IEnumerable<int> ids, IReadOnlyDictionary<int, Story> byId) => string.Join(", ",
        ids.Distinct().OrderBy(id => id).Select(id =>
            byId.TryGetValue(id, out var story) && !string.IsNullOrWhiteSpace(story.Title)
                ? $"“{story.Title.Trim()}”"
                : $"Truyện #{id}"));
}
