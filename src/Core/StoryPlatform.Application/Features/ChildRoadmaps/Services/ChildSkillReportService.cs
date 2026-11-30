using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;
using StoryPlatform.Application.Features.RoadmapTemplates;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Application.Features.RoadmapTemplates.DTOs;

namespace StoryPlatform.Application.Features.ChildRoadmaps.Services;

/// <summary>Hồ sơ kỹ năng, báo cáo đăng ký và đề xuất lộ trình cho phụ huynh (chỉ đọc).</summary>
public partial class ChildSkillReportService : IChildSkillReportService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IChildProfileAccessGuard _guard;
    private readonly IChildRoadmapEnrollmentService _enrollments;

    public ChildSkillReportService(
        IUnitOfWork unitOfWork, IChildProfileAccessGuard guard, IChildRoadmapEnrollmentService enrollments)
    {
        _unitOfWork = unitOfWork;
        _guard = guard;
        _enrollments = enrollments;
    }

    public async Task<ChildSkillProfileDto> GetSkillProfileAsync(
        int actorUserId, int childProfileId, CancellationToken cancellationToken = default)
    {
        await _guard.EnsureOwnerAsync(childProfileId, actorUserId, cancellationToken);
        var profile = new ChildSkillProfileDto
        {
            ChildProfileId = childProfileId,
            WindowDays = SkillReportPolicy.WindowDays
        };
        var age = await LoadAgeAsync(childProfileId, cancellationToken);
        if (age == null)
        {
            profile.Message = "Hồ sơ chưa có tuổi cụ thể nên chưa có hồ sơ kỹ năng.";
            return profile;
        }

        profile.Age = age;
        profile.Skills = await BuildProfileAsync(childProfileId, age.Value, cancellationToken);
        return profile;
    }

    private async Task<int?> LoadAgeAsync(int childProfileId, CancellationToken cancellationToken)
    {
        var child = await _unitOfWork.Repository<ChildProfile>().GetByIdAsync(childProfileId, cancellationToken);
        return child?.Age is >= RoadmapSkillCatalog.MinAge and <= RoadmapSkillCatalog.MaxAge ? child.Age : null;
    }

    private async Task<List<ChildSkillResultDto>> BuildProfileAsync(
        int childProfileId, int age, CancellationToken cancellationToken)
    {
        var scored = await ChildSkillScores.LoadAsync(_unitOfWork, childProfileId, cancellationToken);
        var voice = await ChildSkillScores.LoadVoiceAsync(_unitOfWork, childProfileId, cancellationToken);
        return SkillProfileBuilder.Build(RoadmapSkillCatalog.ForAge(age), scored, voice, DateTime.UtcNow);
    }

    public async Task<ChildEnrollmentReportDto> GetEnrollmentReportAsync(
        int actorUserId, int childProfileId, int enrollmentId, CancellationToken cancellationToken = default)
    {
        // GetAsync kiểm quyền chủ hồ sơ và trả 404 khi đăng ký không thuộc bé.
        var detail = await _enrollments.GetAsync(actorUserId, childProfileId, enrollmentId, cancellationToken);
        var report = new ChildEnrollmentReportDto { Enrollment = detail };

        var roadmap = await _unitOfWork.Repository<ReadingRoadmap>().GetByIdAsync(detail.RoadmapId, cancellationToken);
        if (roadmap?.TargetAge == null)
        {
            return report;
        }

        var items = (await _unitOfWork.Repository<ChildRoadmapItem>().FindAsync(
            item => item.EnrollmentId == enrollmentId && !item.IsDeleted, cancellationToken: cancellationToken)).ToList();
        var codes = (await _unitOfWork.Repository<ReadingRoadmapSkill>().FindAsync(
                skill => skill.ReadingRoadmapId == detail.RoadmapId && !skill.IsDeleted, cancellationToken: cancellationToken))
            .Select(skill => skill.SkillCode).ToHashSet();
        // Theo thứ tự danh mục; mã không còn trong danh mục hoặc khác tuổi của bộ bị bỏ.
        var skills = RoadmapSkillCatalog.All
            .Where(skill => codes.Contains(skill.Code) && skill.Age == roadmap.TargetAge).ToList();

        var scored = await ChildSkillScores.LoadAsync(_unitOfWork, childProfileId, cancellationToken);
        var voice = await ChildSkillScores.LoadVoiceAsync(_unitOfWork, childProfileId, cancellationToken);
        report.Skills = skills.Select(skill => EnrollmentReportBuilder.Build(skill, items, scored, voice)).ToList();

        var storyIds = items.Select(item => item.StoryId).ToHashSet();
        var counted = scored.Where(item => item.Score != null && item.TargetAge == roadmap.TargetAge
                                           && storyIds.Contains(item.StoryId)).ToList();
        report.ValidInteractionCount = counted.Count;
        report.NeededRetryCount = counted.Count(item => item.Score < 100);
        return report;
    }

    public async Task<ChildRoadmapRecommendationsDto> GetRecommendationsAsync(
        int actorUserId, int childProfileId, CancellationToken cancellationToken = default)
    {
        await _guard.EnsureOwnerAsync(childProfileId, actorUserId, cancellationToken);
        var result = new ChildRoadmapRecommendationsDto { ChildProfileId = childProfileId };
        var age = await LoadAgeAsync(childProfileId, cancellationToken);
        if (age == null)
        {
            result.Mode = "NoAge";
            result.Message = "Hồ sơ chưa có tuổi cụ thể nên chưa gợi ý được lộ trình.";
            return result;
        }

        result.Age = age;
        var profile = await BuildProfileAsync(childProfileId, age.Value, cancellationToken);
        var scoredSkills = profile.Where(skill => skill.ScoringMode is "A" or "B").ToList();
        result.WeakSkills = scoredSkills.Where(skill => skill.Label == SkillLabels.NeedsPractice).ToList();
        var anyData = scoredSkills.Any(skill => skill.Label != SkillLabels.InsufficientData);

        var enrollments = await _unitOfWork.Repository<ChildRoadmapEnrollment>().FindAsync(
            enrollment => enrollment.ChildProfileId == childProfileId && !enrollment.IsDeleted, cancellationToken: cancellationToken);
        var openIds = enrollments.Where(enrollment => enrollment.Status is ChildRoadmapEnrollmentStatus.NotStarted
            or ChildRoadmapEnrollmentStatus.InProgress).Select(enrollment => enrollment.ReadingRoadmapId).ToHashSet();
        var completedIds = enrollments.Where(enrollment => enrollment.Status == ChildRoadmapEnrollmentStatus.Completed)
            .Select(enrollment => enrollment.ReadingRoadmapId).ToHashSet();
        var candidates = await LoadCandidatesAsync(age.Value, openIds, completedIds, cancellationToken);

        if (result.WeakSkills.Count > 0)
        {
            var weakCodes = result.WeakSkills.Select(skill => skill.Code).ToHashSet();
            foreach (var candidate in candidates)
            {
                candidate.MatchedSkillCodes = candidate.Skills.Select(skill => skill.Code).Where(weakCodes.Contains).ToList();
                candidate.Reason = candidate.MatchedSkillCodes.Count == 0 ? null
                    : "Bao phủ kỹ năng cần ưu tiên: "
                      + string.Join(", ", result.WeakSkills.Where(skill => candidate.MatchedSkillCodes.Contains(skill.Code))
                          .Select(skill => skill.Name));
            }

            var childLevel = (await _unitOfWork.Repository<LearningProfile>().FirstOrDefaultAsync(
                learning => learning.ChildProfileId == childProfileId && !learning.IsDeleted,
                cancellationToken: cancellationToken))?.ReadingLevel;
            var targeted = candidates.Where(candidate => candidate.MatchedSkillCodes.Count > 0)
                .OrderByDescending(candidate => candidate.MatchedSkillCodes.Count)
                .ThenBy(candidate => LevelFits(candidate, childLevel) ? 0 : 1)
                .ThenBy(candidate => candidate.CompletedBefore ? 1 : 0)
                .ThenByDescending(candidate => candidate.PublishedAt)
                .ThenBy(candidate => candidate.RoadmapId).ToList();
            if (targeted.Count > 0)
            {
                result.Mode = "Targeted";
                result.Message = "Gợi ý theo kỹ năng cần ưu tiên rèn luyện.";
                result.Roadmaps = targeted.Select(candidate => candidate.ToDto()).ToList();
                return result;
            }

            result.Mode = "NoMatch";
            result.Message = "Chưa có lộ trình công khai phù hợp với kỹ năng cần ưu tiên; ba mẹ có thể chọn từ danh sách theo tuổi.";
        }
        else if (anyData)
        {
            result.Mode = "NoWeakSkill";
            result.Message = "Con chưa có kỹ năng nào cần ưu tiên; ba mẹ chọn lộ trình theo sở thích của con.";
        }
        else
        {
            result.Mode = "NoData";
            result.Message = "Chưa đủ dữ liệu để biết kỹ năng cần ưu tiên; ba mẹ chọn lộ trình theo tuổi của con.";
        }

        result.Roadmaps = candidates.OrderByDescending(candidate => candidate.PublishedAt)
            .ThenBy(candidate => candidate.RoadmapId).Select(candidate => candidate.ToDto()).ToList();
        return result;
    }

    private static bool LevelFits(Candidate candidate, int? childLevel) =>
        childLevel is int level && level >= candidate.LevelMin && level <= candidate.LevelMax;

    private sealed class Candidate : RoadmapRecommendationDto
    {
        public DateTime? PublishedAt { get; set; }
        public int LevelMin { get; set; }
        public int LevelMax { get; set; }

        public RoadmapRecommendationDto ToDto() => new()
        {
            RoadmapId = RoadmapId, Name = Name, TargetAge = TargetAge, Domain = Domain, Skills = Skills,
            OutcomeGoal = OutcomeGoal, StoryCount = StoryCount, TotalDays = TotalDays,
            MatchedSkillCodes = MatchedSkillCodes, CompletedBefore = CompletedBefore, Reason = Reason
        };
    }

    private async Task<List<Candidate>> LoadCandidatesAsync(
        int age, HashSet<int> openIds, HashSet<int> completedIds, CancellationToken cancellationToken)
    {
        var roadmaps = (await _unitOfWork.Repository<ReadingRoadmap>().FindAsync(
                roadmap => !roadmap.IsDeleted && roadmap.Status == RoadmapTemplateStatus.Published
                           && roadmap.ArchivedAt == null && roadmap.TargetAge == age,
                cancellationToken: cancellationToken))
            .Where(roadmap => !openIds.Contains(roadmap.Id)).ToList();
        var ids = roadmaps.Select(roadmap => roadmap.Id).ToList();
        var skillRows = await _unitOfWork.Repository<ReadingRoadmapSkill>().FindAsync(
            skill => ids.Contains(skill.ReadingRoadmapId) && !skill.IsDeleted, cancellationToken: cancellationToken);
        var itemRows = await _unitOfWork.Repository<ReadingRoadmapItem>().FindAsync(
            item => ids.Contains(item.ReadingRoadmapId) && !item.IsDeleted, cancellationToken: cancellationToken);

        return roadmaps.Select(roadmap =>
        {
            var items = itemRows.Where(item => item.ReadingRoadmapId == roadmap.Id).ToList();
            return new Candidate
            {
                RoadmapId = roadmap.Id,
                Name = roadmap.Name,
                TargetAge = roadmap.TargetAge,
                Domain = RoadmapSkillDtos.DomainOrNull(roadmap.Domain),
                Skills = RoadmapSkillDtos.ForCodes(
                    skillRows.Where(skill => skill.ReadingRoadmapId == roadmap.Id).Select(skill => skill.SkillCode)),
                OutcomeGoal = roadmap.OutcomeGoal,
                StoryCount = items.Count,
                TotalDays = items.Sum(item => item.Days ?? roadmap.DefaultDaysPerStory),
                CompletedBefore = completedIds.Contains(roadmap.Id),
                PublishedAt = roadmap.PublishedAt,
                LevelMin = roadmap.ReadingLevelMin,
                LevelMax = roadmap.ReadingLevelMax
            };
        }).ToList();
    }
}
