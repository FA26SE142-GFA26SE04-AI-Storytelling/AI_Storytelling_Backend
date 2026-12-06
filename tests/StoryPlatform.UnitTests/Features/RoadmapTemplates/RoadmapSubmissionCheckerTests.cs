using StoryPlatform.Application.Features.RoadmapTemplates.Interfaces;
using StoryPlatform.Application.Features.RoadmapTemplates.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.RoadmapTemplates;

public class RoadmapSubmissionCheckerTests
{
    private readonly RoadmapHarness _h = new();
    private readonly RoadmapSubmissionChecker _sut;

    public RoadmapSubmissionCheckerTests()
    {
        _sut = new RoadmapSubmissionChecker(_h.UnitOfWork.Object);
    }

    private Task<List<RoadmapCheck>> Evaluate(ReadingRoadmap roadmap) =>
        _sut.EvaluateAsync(roadmap, _h.RoadmapItems.Where(item => item.ReadingRoadmapId == roadmap.Id).ToList());

    private static RoadmapCheck Get(List<RoadmapCheck> checks, string code) =>
        checks.Single(check => check.Code == code);

    [Fact]
    public async Task EvaluateAsync_ValidSkillRoadmap_ReturnsElevenChecksInStableOrder_OnlyEvidenceWarns()
    {
        var roadmap = _h.AddSkillReadyRoadmap(1, RoadmapTemplateStatus.Draft, RoadmapHarness.ModeratorId);

        var checks = await Evaluate(roadmap);

        Assert.Equal(new[]
        {
            RoadmapCheckCodes.NotEmpty, RoadmapCheckCodes.StoriesReady, RoadmapCheckCodes.AgeMatch,
            RoadmapCheckCodes.LevelInRange, RoadmapCheckCodes.NoDuplicateStories, RoadmapCheckCodes.SkillsValid,
            RoadmapCheckCodes.PhasesComplete, RoadmapCheckCodes.FocusReady, RoadmapCheckCodes.SkillsCovered,
            RoadmapCheckCodes.EnoughEvidence, RoadmapCheckCodes.ComboUnique
        }, checks.Select(check => check.Code));
        Assert.All(checks.Where(check => !check.IsWarning), check => Assert.True(check.Passed, check.Code));
        var evidence = Get(checks, RoadmapCheckCodes.EnoughEvidence);
        Assert.True(evidence.IsWarning);
        Assert.False(evidence.Passed);
        Assert.Equal("Dữ liệu đánh giá ít: Trình tự.", evidence.Message);
    }

    [Fact]
    public async Task EvaluateAsync_EmptyRoadmap_FailsNotEmpty()
    {
        var roadmap = _h.AddRoadmap(
            1, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Draft, RoadmapHarness.ModeratorId);

        var checks = await _sut.EvaluateAsync(roadmap, []);

        Assert.False(checks.Single(check => check.Code == RoadmapCheckCodes.NotEmpty).Passed);
        Assert.Equal(11, checks.Count);
    }

    [Fact]
    public async Task EvaluateAsync_IneligibleMissingAndArchivedStories_FailsStoriesReady()
    {
        var roadmap = _h.AddRoadmap(
            1, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Draft,
            RoadmapHarness.ModeratorId, 10, 999);
        _h.Stories.Single(story => story.Id == 10).ArchivedAt = DateTime.UtcNow;

        var check = (await _sut.EvaluateAsync(roadmap, _h.RoadmapItems))
            .Single(candidate => candidate.Code == RoadmapCheckCodes.StoriesReady);

        Assert.False(check.Passed);
        Assert.Contains("10", check.Message);
        Assert.Contains("999", check.Message);
    }

    [Fact]
    public async Task EvaluateAsync_WrongAgeAndLevel_FailsCorrespondingChecks()
    {
        var roadmap = _h.AddRoadmap(
            1, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Draft,
            RoadmapHarness.ModeratorId, 12);

        var checks = await _sut.EvaluateAsync(roadmap, _h.RoadmapItems);

        Assert.False(checks.Single(check => check.Code == RoadmapCheckCodes.AgeMatch).Passed);
        Assert.False(checks.Single(check => check.Code == RoadmapCheckCodes.LevelInRange).Passed);
    }

    [Fact]
    public async Task EvaluateAsync_DuplicateStory_FailsDuplicateCheck()
    {
        var roadmap = _h.AddRoadmap(
            1, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Draft,
            RoadmapHarness.ModeratorId, 10, 10);

        var check = (await _sut.EvaluateAsync(roadmap, _h.RoadmapItems))
            .Single(candidate => candidate.Code == RoadmapCheckCodes.NoDuplicateStories);

        Assert.False(check.Passed);
        Assert.Contains("10", check.Message);
    }

    [Fact]
    public async Task EvaluateAsync_RoadmapWithoutTargetAge_FailsSkillsValidAndSkipsTheOtherSkillChecks()
    {
        var roadmap = _h.AddRoadmap(
            1, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Draft, RoadmapHarness.ModeratorId, 10);

        var checks = await Evaluate(roadmap);

        var skills = Get(checks, RoadmapCheckCodes.SkillsValid);
        Assert.False(skills.Passed);
        Assert.Equal("Bộ phải có tuổi, lĩnh vực và kỹ năng hợp lệ.", skills.Message);
        Assert.True(Get(checks, RoadmapCheckCodes.PhasesComplete).Passed);
        Assert.True(Get(checks, RoadmapCheckCodes.FocusReady).Passed);
        Assert.True(Get(checks, RoadmapCheckCodes.SkillsCovered).Passed);
    }

    [Fact]
    public async Task EvaluateAsync_SkillOfAnotherAge_FailsSkillsValid()
    {
        var roadmap = _h.AddRoadmap(
            1, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Draft, RoadmapHarness.ModeratorId, [10],
            7, SkillDomain.Thinking, ["Inference"]);

        Assert.False(Get(await Evaluate(roadmap), RoadmapCheckCodes.SkillsValid).Passed);
    }

    [Fact]
    public async Task EvaluateAsync_PhaseMissingOrGoingBack_FailsPhasesComplete()
    {
        var roadmap = _h.AddSkillReadyRoadmap(1, RoadmapTemplateStatus.Draft, RoadmapHarness.ModeratorId);
        var items = _h.RoadmapItems.Where(item => item.ReadingRoadmapId == 1).OrderBy(item => item.Position).ToList();
        (items[0].Phase, items[1].Phase) = (items[1].Phase, items[0].Phase);

        var check = Get(await Evaluate(roadmap), RoadmapCheckCodes.PhasesComplete);

        Assert.False(check.Passed);
        Assert.Equal(
            "Mỗi truyện cần giai đoạn; bộ cần đủ Làm quen, Rèn luyện, Vận dụng theo đúng thứ tự.", check.Message);

        items[0].Phase = null;
        Assert.False(Get(await Evaluate(roadmap), RoadmapCheckCodes.PhasesComplete).Passed);
    }

    [Fact]
    public async Task EvaluateAsync_FocusNotReadyForTheAge_FailsFocusReadyListingStories()
    {
        var roadmap = _h.AddSkillReadyRoadmap(1, RoadmapTemplateStatus.Draft, RoadmapHarness.ModeratorId);
        _h.Interactions.Single(x => x.StoryVersionId == 11).TargetAge = 8;
        _h.Interactions.Single(x => x.StoryVersionId == 13).StorySceneId = null;

        var check = Get(await Evaluate(roadmap), RoadmapCheckCodes.FocusReady);

        Assert.False(check.Passed);
        Assert.Equal("Truyện chưa có tương tác trọng tâm dùng được cho bé 7 tuổi: “Truyện 11”, “Truyện 13”.", check.Message);
    }

    [Fact]
    public async Task EvaluateAsync_FocusOutsideTheRoadmapSkills_FailsFocusReady()
    {
        var roadmap = _h.AddSkillReadyRoadmap(1, RoadmapTemplateStatus.Draft, RoadmapHarness.ModeratorId);
        _h.RoadmapItems.Single(item => item.ReadingRoadmapId == 1 && item.StoryId == 10).FocusInteractionType =
            ListeningInteractionType.TrueFalse;
        _h.AddReadyInteraction(10, ListeningInteractionType.TrueFalse, 7);

        var check = Get(await Evaluate(roadmap), RoadmapCheckCodes.FocusReady);

        Assert.False(check.Passed);
        Assert.Contains("10", check.Message);
    }

    [Fact]
    public async Task EvaluateAsync_SkillWithoutFocusStory_FailsSkillsCovered()
    {
        var roadmap = _h.AddSkillReadyRoadmap(1, RoadmapTemplateStatus.Draft, RoadmapHarness.ModeratorId);
        _h.RoadmapSkills.Add(new ReadingRoadmapSkill { Id = 50, ReadingRoadmapId = 1, SkillCode = "FollowInstructions" });

        var check = Get(await Evaluate(roadmap), RoadmapCheckCodes.SkillsCovered);

        Assert.False(check.Passed);
        Assert.Equal("Kỹ năng chưa có truyện luyện: Thực hiện chỉ dẫn.", check.Message);
    }

    [Fact]
    public async Task EvaluateAsync_ThinEvidence_IsOnlyAWarningAndNeverBlocksSubmission()
    {
        var roadmap = _h.AddSkillReadyRoadmap(1, RoadmapTemplateStatus.Draft, RoadmapHarness.ModeratorId);

        var checks = await Evaluate(roadmap);

        Assert.True(Get(checks, RoadmapCheckCodes.EnoughEvidence).IsWarning);
        Assert.All(checks, check => Assert.True(check.Passed || check.IsWarning, check.Code));
    }

    [Fact]
    public async Task EvaluateAsync_PublishedSameAgeAndSkillSet_FailsComboUnique()
    {
        _h.AddSkillReadyRoadmap(9, RoadmapTemplateStatus.Published, RoadmapHarness.OtherModeratorId, categoryId: 6);
        var roadmap = _h.AddSkillReadyRoadmap(1, RoadmapTemplateStatus.Draft, RoadmapHarness.ModeratorId);

        var check = Get(await Evaluate(roadmap), RoadmapCheckCodes.ComboUnique);

        Assert.False(check.Passed);
        Assert.Equal(9, check.RelatedRoadmapId);
        Assert.Equal(
            "Đã có bộ công khai cùng tuổi và cùng kỹ năng (bộ 9). Hãy Nhân bản bộ đó thay vì tạo bộ mới.",
            check.Message);
    }

    [Fact]
    public async Task EvaluateAsync_SameAgeButDifferentSkills_OrLegacyPublishedRoadmap_DoNotBlock()
    {
        _h.AddRoadmap(8, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Published, RoadmapHarness.OtherModeratorId, 10);
        _h.AddRoadmap(9, AgeBand.Age_6_8, 6, RoadmapTemplateStatus.Published, RoadmapHarness.OtherModeratorId,
            [10], 7, SkillDomain.Thinking, ["FollowInstructions"]);
        var roadmap = _h.AddSkillReadyRoadmap(1, RoadmapTemplateStatus.Draft, RoadmapHarness.ModeratorId);

        Assert.True(Get(await Evaluate(roadmap), RoadmapCheckCodes.ComboUnique).Passed);
    }

    [Fact]
    public async Task EvaluateAsync_CloneDoesNotConflictWithItsSource()
    {
        _h.AddSkillReadyRoadmap(9, RoadmapTemplateStatus.Published, RoadmapHarness.OtherModeratorId, categoryId: 6);
        var roadmap = _h.AddSkillReadyRoadmap(1, RoadmapTemplateStatus.Draft, RoadmapHarness.ModeratorId);
        roadmap.ClonedFromId = 9;

        Assert.True(Get(await Evaluate(roadmap), RoadmapCheckCodes.ComboUnique).Passed);
    }
}
