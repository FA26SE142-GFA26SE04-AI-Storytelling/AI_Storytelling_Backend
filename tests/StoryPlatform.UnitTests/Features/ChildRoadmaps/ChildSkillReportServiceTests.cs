using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Services;
using StoryPlatform.Application.Features.ChildRoadmaps.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildRoadmaps;

public class ChildSkillReportServiceTests
{
    private readonly ChildRoadmapHarness _h = new();
    private readonly ChildSkillReportService _sut;

    private const int Child = ChildRoadmapHarness.Child;
    private const int Owner = ChildRoadmapHarness.ParentId;
    private const int Stranger = ChildRoadmapHarness.StrangerId;

    public ChildSkillReportServiceTests()
    {
        var guard = new ChildProfileAccessGuard(_h.UnitOfWork.Object);
        var eligibility = new ChildRoadmapEligibility(_h.UnitOfWork.Object);
        var enrollments = new ChildRoadmapEnrollmentService(
            _h.UnitOfWork.Object, guard,
            new ChildRoadmapAdvancer(_h.UnitOfWork.Object, eligibility),
            new ChildRoadmapNotifier(_h.UnitOfWork.Object, _h.Notifications.Object),
            _h.Audit.Object);
        _sut = new ChildSkillReportService(_h.UnitOfWork.Object, guard, enrollments);
    }

    private void SetAge(int? age) => _h.Children.Single(child => child.Id == Child).Age = age;

    [Theory]
    [InlineData(5)]
    [InlineData(11)]
    public async Task OutOfRangeAge_HasNoProfileOrRecommendations(int age)
    {
        SetAge(age);
        Assert.Empty((await _sut.GetSkillProfileAsync(Owner, Child)).Skills);
        var result = await _sut.GetRecommendationsAsync(Owner, Child);
        Assert.Equal("NoAge", result.Mode);
        Assert.Empty(result.Roadmaps);
    }

    [Fact]
    public async Task Recommendations_PrioritizeCoverageBeforePublicationDate()
    {
        MakeInferenceWeak();
        for (var index = 20; index < 25; index++)
        {
            _h.AddInteraction(index, index % 2 == 0 ? 10 : 11, ListeningInteractionType.SceneTitle, 8);
            _h.AddAttempt(index, Child, index, false);
            _h.AddAttempt(100 + index, Child, index, false, minutes: 1);
        }
        Template(1, 8, ["Inference"], daysAgo: 1);
        Template(2, 8, ["Inference", "MainIdea"], daysAgo: 10);

        var result = await _sut.GetRecommendationsAsync(Owner, Child);

        Assert.Equal([2, 1], result.Roadmaps.Select(item => item.RoadmapId));
        Assert.Equal(2, result.Roadmaps[0].MatchedSkillCodes.Count);
    }

    [Fact]
    public async Task Recommendations_ExcludeUnavailableAndOwnOpenTemplates()
    {
        SetAge(8);
        Template(1, 8, ["Inference"]).Status = RoadmapTemplateStatus.Draft;
        Template(2, 8, ["Inference"]).ArchivedAt = DateTime.UtcNow;
        Template(3, 8, ["Inference"]).IsDeleted = true;
        Template(4, 8, ["Inference"]);
        Template(5, 8, ["Inference"]);
        _h.AddEnrollment(1, Child, 4, ChildRoadmapEnrollmentStatus.NotStarted);
        _h.AddEnrollment(2, ChildRoadmapHarness.OtherChild, 5, ChildRoadmapEnrollmentStatus.InProgress);

        var result = await _sut.GetRecommendationsAsync(Owner, Child);

        Assert.Equal([5], result.Roadmaps.Select(item => item.RoadmapId));
    }

    [Fact]
    public async Task ReportsAndRecommendations_DoNotWriteOrAssignRoadmaps()
    {
        SetAge(8);
        SeedEnrollment();
        await _sut.GetSkillProfileAsync(Owner, Child);
        await _sut.GetEnrollmentReportAsync(Owner, Child, 1);
        await _sut.GetRecommendationsAsync(Owner, Child);

        _h.UnitOfWork.Verify(unit => unit.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
        _h.UnitOfWork.Verify(unit => unit.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>Thêm n tương tác Suy luận tuổi 8 trên 2 truyện, mỗi cái trả lời đúng ngay lần đầu.</summary>
    private void AddInferenceTurns(int count)
    {
        for (var index = 1; index <= count; index++)
        {
            var storyId = index % 2 == 0 ? 10 : 11;
            _h.AddInteraction(index, storyId, ListeningInteractionType.InferenceQuestion, 8);
            _h.AddAttempt(index, Child, index, true);
        }
    }

    [Fact]
    public async Task GetSkillProfile_UsesOnlyTheChildsCurrentAge()
    {
        SetAge(8);
        AddInferenceTurns(5);

        var profile = await _sut.GetSkillProfileAsync(Owner, Child);

        Assert.Equal((Child, 8, 30), (profile.ChildProfileId, profile.Age, profile.WindowDays));
        Assert.Equal(["OralReading", "Inference", "CauseEffect", "MainIdea", "CharacterThought"],
            profile.Skills.Select(skill => skill.Code));
        var inference = profile.Skills.Single(skill => skill.Code == "Inference");
        Assert.Equal(("Good", 100.0, 5, 2), (inference.Label, inference.Score, inference.ValidTurns, inference.StoryCount));
        Assert.Equal("InsufficientData", profile.Skills.Single(skill => skill.Code == "CauseEffect").Label);
        Assert.Null(profile.Message);
    }

    [Fact]
    public async Task GetSkillProfile_AChildWithoutAnAgeGetsNoSkillsAndAMessage()
    {
        SetAge(null);

        var profile = await _sut.GetSkillProfileAsync(Owner, Child);

        Assert.Null(profile.Age);
        Assert.Empty(profile.Skills);
        Assert.Equal("Hồ sơ chưa có tuổi cụ thể nên chưa có hồ sơ kỹ năng.", profile.Message);
    }

    [Fact]
    public async Task GetSkillProfile_OnlyTheProfileOwnerCanRead()
    {
        SetAge(8);

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.GetSkillProfileAsync(Stranger, Child));
    }

    [Fact]
    public async Task GetSkillProfile_ShowsVoiceStatsForVoiceSkills()
    {
        SetAge(8);
        _h.AddInteraction(1, 10, ListeningInteractionType.AlternateReading, 8);
        _h.AddRecording(1, Child, 1, good: 8, retry: 1, skipped: 1);

        var oral = (await _sut.GetSkillProfileAsync(Owner, Child)).Skills.Single(skill => skill.Code == "OralReading");

        Assert.Equal("VoiceObservation", oral.Label);
        Assert.Equal(10, oral.Voice!.TotalWords);
    }
    private ChildRoadmapEnrollment SeedEnrollment()
    {
        var roadmap = _h.AddTemplate(1, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Published, 10, 11, 12);
        roadmap.TargetAge = 8;
        roadmap.Domain = SkillDomain.Thinking;
        _h.RoadmapSkills.Add(new ReadingRoadmapSkill { Id = 1, ReadingRoadmapId = 1, SkillCode = "Inference" });
        foreach (var id in new[] { 10, 11, 12 }) _h.Stories.Single(story => story.Id == id).ReadingLevel = 2;
        var enrollment = _h.AddEnrollment(1, Child, 1, ChildRoadmapEnrollmentStatus.InProgress, DateTime.UtcNow.AddDays(-5));
        RoadmapPhase[] phases = [RoadmapPhase.Familiarize, RoadmapPhase.Practice, RoadmapPhase.Apply];
        for (var index = 0; index < 3; index++)
        {
            var item = _h.AddItem(index + 1, Child, 10 + index, ChildRoadmapItemStatus.Completed);
            item.EnrollmentId = 1;
            item.Phase = phases[index];
        }

        return enrollment;
    }

    [Fact]
    public async Task GetEnrollmentReport_ComparesTheFamiliarizeAndApplyPhases()
    {
        SeedEnrollment();
        _h.AddInteraction(1, 10, ListeningInteractionType.InferenceQuestion, 8);
        _h.AddInteraction(2, 12, ListeningInteractionType.InferenceQuestion, 8);
        _h.AddAttempt(1, Child, 1, false, minutes: 0);
        _h.AddAttempt(2, Child, 1, true, minutes: 1);
        _h.AddAttempt(3, Child, 2, true, sessionId: 2);

        var report = await _sut.GetEnrollmentReportAsync(Owner, Child, 1);

        Assert.Equal("InProgress", report.Enrollment.Status);
        Assert.Equal((3, 3), (report.Enrollment.TotalCount, report.Enrollment.CompletedCount));
        Assert.Equal((2, 1), (report.ValidInteractionCount, report.NeededRetryCount));
        var skill = Assert.Single(report.Skills);
        Assert.Equal(("Inference", "A"), (skill.Code, skill.ScoringMode));
        Assert.Equal(("Compared", 50.0, 100.0, 50.0, true),
            (skill.Comparison.Status, skill.Comparison.BeforeScore, skill.Comparison.AfterScore, skill.Comparison.Delta, skill.Comparison.SmallSample));
    }

    [Fact]
    public async Task GetEnrollmentReport_WithoutAnyTurns_DrawsNoConclusion()
    {
        SeedEnrollment();

        var report = await _sut.GetEnrollmentReportAsync(Owner, Child, 1);

        Assert.Equal((0, 0), (report.ValidInteractionCount, report.NeededRetryCount));
        Assert.Equal(("NotComparable", "no_before"), (report.Skills[0].Comparison.Status, report.Skills[0].Comparison.Reason));
    }

    [Fact]
    public async Task GetEnrollmentReport_RejectsOtherOwnersAndOtherChildrensEnrollments()
    {
        SeedEnrollment();
        _h.AddEnrollment(9, ChildRoadmapHarness.OtherChild, 1);

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.GetEnrollmentReportAsync(Stranger, Child, 1));
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetEnrollmentReportAsync(Owner, Child, 9));
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetEnrollmentReportAsync(Owner, Child, 999));
    }
    /// <summary>Bộ Published cho tuổi 8: kỹ năng và (tùy chọn) khoảng reading level.</summary>
    private ReadingRoadmap Template(int id, int age, string[] skills, int levelMin = 1, int levelMax = 5, int daysAgo = 3)
    {
        var roadmap = _h.AddTemplate(id, age <= 8 ? AgeBand.Age_6_8 : AgeBand.Age_9_10, 5,
            RoadmapTemplateStatus.Published, 10, 11);
        roadmap.TargetAge = age;
        roadmap.Domain = SkillDomain.Thinking;
        roadmap.OutcomeGoal = $"Mục tiêu {id}";
        roadmap.ReadingLevelMin = levelMin;
        roadmap.ReadingLevelMax = levelMax;
        roadmap.PublishedAt = DateTime.UtcNow.AddDays(-daysAgo);
        foreach (var code in skills)
        {
            _h.RoadmapSkills.Add(new ReadingRoadmapSkill
                { Id = _h.RoadmapSkills.Count + 1, ReadingRoadmapId = id, SkillCode = code });
        }

        return roadmap;
    }

    /// <summary>Tuổi 8, kỹ năng Suy luận có đủ dữ liệu với điểm thấp (dưới 60).</summary>
    private void MakeInferenceWeak()
    {
        SetAge(8);
        for (var index = 1; index <= 5; index++)
        {
            _h.AddInteraction(index, index % 2 == 0 ? 10 : 11, ListeningInteractionType.InferenceQuestion, 8);
            _h.AddAttempt(index, Child, index, false, minutes: 0);
            _h.AddAttempt(100 + index, Child, index, false, minutes: 1);
        }
    }

    [Fact]
    public async Task Recommendations_WithAWeakSkill_RanksTemplatesByTheWeakSkillsTheyCover()
    {
        MakeInferenceWeak();
        _h.AddLearning(Child, readingLevel: 2);
        Template(1, 8, ["Inference"], daysAgo: 10);
        Template(2, 8, ["Inference", "CauseEffect"], daysAgo: 5);
        Template(3, 8, ["MainIdea"]);
        Template(4, 7, ["Inference"]);

        var result = await _sut.GetRecommendationsAsync(Owner, Child);

        Assert.Equal(("Targeted", 8), (result.Mode, result.Age));
        Assert.Equal(["Inference"], result.WeakSkills.Select(skill => skill.Code));
        Assert.Equal([2, 1], result.Roadmaps.Select(roadmap => roadmap.RoadmapId));
        Assert.Equal(["Inference"], result.Roadmaps[0].MatchedSkillCodes);
        Assert.Equal("Bao phủ kỹ năng cần ưu tiên: Suy luận", result.Roadmaps[0].Reason);
        Assert.Equal("Mục tiêu 2", result.Roadmaps[0].OutcomeGoal);
    }

    [Fact]
    public async Task Recommendations_PreferTheReadingLevelFitAndUnfinishedTemplates()
    {
        MakeInferenceWeak();
        _h.AddLearning(Child, readingLevel: 2);
        Template(1, 8, ["Inference"], levelMin: 4, levelMax: 5, daysAgo: 1);
        Template(2, 8, ["Inference"], levelMin: 1, levelMax: 3, daysAgo: 20);
        Template(3, 8, ["Inference"], levelMin: 1, levelMax: 3, daysAgo: 10);
        _h.AddEnrollment(1, Child, 3, ChildRoadmapEnrollmentStatus.Completed);

        var result = await _sut.GetRecommendationsAsync(Owner, Child);

        Assert.Equal([2, 3, 1], result.Roadmaps.Select(roadmap => roadmap.RoadmapId));
        Assert.True(result.Roadmaps.Single(roadmap => roadmap.RoadmapId == 3).CompletedBefore);
    }

    [Fact]
    public async Task Recommendations_NeverOfferATemplateTheChildIsAlreadyEnrolledIn()
    {
        MakeInferenceWeak();
        Template(1, 8, ["Inference"]);
        Template(2, 8, ["Inference"]);
        _h.AddEnrollment(1, Child, 1, ChildRoadmapEnrollmentStatus.InProgress);

        var result = await _sut.GetRecommendationsAsync(Owner, Child);

        Assert.Equal([2], result.Roadmaps.Select(roadmap => roadmap.RoadmapId));
    }

    [Fact]
    public async Task Recommendations_WhenNoTemplateCoversTheWeakSkill_ListsByAgeWithoutRanking()
    {
        MakeInferenceWeak();
        Template(1, 8, ["MainIdea"], daysAgo: 9);
        Template(2, 8, ["CauseEffect"], daysAgo: 2);

        var result = await _sut.GetRecommendationsAsync(Owner, Child);

        Assert.Equal("NoMatch", result.Mode);
        Assert.Equal([2, 1], result.Roadmaps.Select(roadmap => roadmap.RoadmapId));
        Assert.Empty(result.Roadmaps[0].MatchedSkillCodes);
        Assert.NotNull(result.Message);
    }

    [Fact]
    public async Task Recommendations_ForAChildWithoutEnoughData_JustListTemplatesByAge()
    {
        SetAge(8);
        Template(1, 8, ["Inference"]);
        Template(2, 9, ["Inconsistency"]);

        var result = await _sut.GetRecommendationsAsync(Owner, Child);

        Assert.Equal("NoData", result.Mode);
        Assert.Empty(result.WeakSkills);
        Assert.Equal([1], result.Roadmaps.Select(roadmap => roadmap.RoadmapId));
    }

    [Fact]
    public async Task Recommendations_WhenNoSkillIsWeak_ReportsNoWeakSkill()
    {
        SetAge(8);
        AddInferenceTurns(5);
        Template(1, 8, ["CauseEffect"]);

        var result = await _sut.GetRecommendationsAsync(Owner, Child);

        Assert.Equal("NoWeakSkill", result.Mode);
        Assert.Equal([1], result.Roadmaps.Select(roadmap => roadmap.RoadmapId));
    }

    [Fact]
    public async Task Recommendations_VoiceAndParticipationSkillsAreNeverTreatedAsWeak()
    {
        SetAge(9);
        _h.AddInteraction(1, 10, ListeningInteractionType.CharacterTrial, 9);
        _h.AddAttempt(1, Child, 1, null);
        Template(1, 9, ["Reasoning"]);

        var result = await _sut.GetRecommendationsAsync(Owner, Child);

        Assert.Equal("NoData", result.Mode);
        Assert.Empty(result.WeakSkills);
    }

    [Fact]
    public async Task Recommendations_AChildWithoutAnAge_GetsNothing_AndOnlyTheOwnerCanRead()
    {
        SetAge(null);

        var result = await _sut.GetRecommendationsAsync(Owner, Child);

        Assert.Equal("NoAge", result.Mode);
        Assert.Empty(result.Roadmaps);
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.GetRecommendationsAsync(Stranger, Child));
    }
}
