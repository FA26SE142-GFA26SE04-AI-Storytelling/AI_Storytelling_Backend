using Moq;
using StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Services;
using StoryPlatform.Application.Features.ChildRoadmaps;
using StoryPlatform.Application.Features.ChildRoadmaps.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildRoadmaps;

public class RoadmapLibraryServiceTests
{
    private void SetTemplatePhases(int roadmapId)
    {
        var rows = _h.RoadmapItems.Where(item => item.ReadingRoadmapId == roadmapId).OrderBy(item => item.Position).ToList();
        rows[0].Phase = RoadmapPhase.Familiarize;
        rows[0].FocusInteractionType = ListeningInteractionType.EventOrdering;
        rows[1].Phase = RoadmapPhase.Practice;
        rows[1].FocusInteractionType = ListeningInteractionType.TrueFalse;
    }

    [Fact]
    public async Task Copy_CreatesAnEnrollment_TagsTheCopiedStepsAndStartsIt()
    {
        Published(1, 5, 10, 11);
        SetTemplatePhases(1);

        var result = await _sut.CopyAsync(Owner, 1, Copy(new[] { Child }));

        var child = Assert.Single(result.Children);
        var enrollment = Assert.Single(_h.Enrollments);
        Assert.Equal("Copied", child.Outcome);
        Assert.Equal(enrollment.Id, child.EnrollmentId);
        Assert.Equal((Child, 1, Owner), (enrollment.ChildProfileId, enrollment.ReadingRoadmapId, enrollment.EnrolledByUserId));
        Assert.Equal(ChildRoadmapEnrollmentStatus.InProgress, enrollment.Status);
        Assert.NotNull(enrollment.StartedAt);
        var steps = _h.Items.Where(item => item.ChildProfileId == Child).OrderBy(item => item.StoryId).ToList();
        Assert.All(steps, item => Assert.Equal(enrollment.Id, item.EnrollmentId));
        Assert.Equal([RoadmapPhase.Familiarize, RoadmapPhase.Practice], steps.Select(item => item.Phase!.Value));
        Assert.Equal([ListeningInteractionType.EventOrdering, ListeningInteractionType.TrueFalse],
            steps.Select(item => item.FocusInteractionType!.Value));
    }

    [Fact]
    public async Task Copy_WhileTheChildIsAlreadyReadingAnotherStory_LeavesTheEnrollmentNotStarted()
    {
        _h.AddItem(1, Child, 12, ChildRoadmapItemStatus.Open);
        Published(1, 5, 10, 11);

        await _sut.CopyAsync(Owner, 1, Copy(new[] { Child }));

        Assert.Equal(ChildRoadmapEnrollmentStatus.NotStarted, Assert.Single(_h.Enrollments).Status);
        Assert.Null(_h.Enrollments[0].StartedAt);
    }

    [Fact]
    public async Task Copy_SameTemplateWhileEnrollmentIsActive_IsSkippedAsAlreadyEnrolled_AlsoInPreview()
    {
        Published(1, 5, 10, 11);
        _h.AddEnrollment(1, Child, 1, ChildRoadmapEnrollmentStatus.InProgress);

        var preview = (await _sut.PreviewAsync(Owner, 1, Copy(new[] { Child }))).Children.Single();
        var copy = (await _sut.CopyAsync(Owner, 1, Copy(new[] { Child }))).Children.Single();

        Assert.All(new[] { preview, copy }, child =>
        {
            Assert.Equal("Skipped", child.Outcome);
            Assert.Equal(ChildRoadmapSkipCodes.AlreadyEnrolled, child.SkipCode);
            Assert.Equal("Bé đang học lộ trình này rồi.", child.Message);
        });
        Assert.Single(_h.Enrollments);
        Assert.Empty(_h.Items);
    }

    [Theory]
    [InlineData(ChildRoadmapEnrollmentStatus.Completed)]
    [InlineData(ChildRoadmapEnrollmentStatus.Cancelled)]
    public async Task Copy_AgainAfterTheEnrollmentIsFinished_IsAllowed(ChildRoadmapEnrollmentStatus finished)
    {
        Published(1, 5, 10, 11);
        _h.AddEnrollment(1, Child, 1, finished);

        var child = (await _sut.CopyAsync(Owner, 1, Copy(new[] { Child }))).Children.Single();

        Assert.Equal("Copied", child.Outcome);
        Assert.Equal(2, _h.Enrollments.Count);
        Assert.Equal(2, child.EnrollmentId);
    }

    [Fact]
    public async Task Copy_WhenNothingIsActuallyInserted_CancelsTheNewEnrollmentAndReportsSkipped()
    {
        Published(1, 5, 10, 11);
        var inserter = new Mock<IChildRoadmapInserter>();
        inserter.Setup(i => i.InsertAsync(It.IsAny<InsertRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new InsertedStep(10, 0, false, false), new InsertedStep(11, 0, false, false)]);
        var eligibility = new ChildRoadmapEligibility(_h.UnitOfWork.Object);
        var sut = new RoadmapLibraryService(
            _h.UnitOfWork.Object,
            new ChildProfileAccessGuard(_h.UnitOfWork.Object),
            eligibility,
            inserter.Object,
            new ChildRoadmapAdvancer(_h.UnitOfWork.Object, eligibility),
            new ChildRoadmapNotifier(_h.UnitOfWork.Object, _h.Notifications.Object),
            _h.Audit.Object);

        var child = (await sut.CopyAsync(Owner, 1, Copy(new[] { Child }))).Children.Single();

        Assert.Equal("Skipped", child.Outcome);
        Assert.Equal(RoadmapLibrarySkipCodes.NoValidStory, child.SkipCode);
        var enrollment = Assert.Single(_h.Enrollments);
        Assert.Equal(ChildRoadmapEnrollmentStatus.Cancelled, enrollment.Status);
        Assert.Null(enrollment.CancelledByUserId);
    }
    private readonly ChildRoadmapHarness _h = new();
    private readonly RoadmapLibraryService _sut;

    private const int Child = ChildRoadmapHarness.Child;
    private const int OtherChild = ChildRoadmapHarness.OtherChild;
    private const int Owner = ChildRoadmapHarness.ParentId;
    private const int Second = ChildRoadmapHarness.SecondSupervisorId;

    public RoadmapLibraryServiceTests()
    {
        var eligibility = new ChildRoadmapEligibility(_h.UnitOfWork.Object);
        _sut = new RoadmapLibraryService(
            _h.UnitOfWork.Object,
            new ChildProfileAccessGuard(_h.UnitOfWork.Object),
            eligibility,
            new ChildRoadmapInserter(_h.UnitOfWork.Object),
            new ChildRoadmapAdvancer(_h.UnitOfWork.Object, eligibility),
            new ChildRoadmapNotifier(_h.UnitOfWork.Object, _h.Notifications.Object),
            _h.Audit.Object);
    }

    private ReadingRoadmap Published(int id = 1, int categoryId = 5, params int[] storyIds) =>
        _h.AddTemplate(
            id,
            AgeBand.Age_6_8,
            categoryId,
            RoadmapTemplateStatus.Published,
            storyIds.Length == 0 ? new[] { 10, 11, 12 } : storyIds);

    private static RoadmapCopyRequestDto Copy(
        int[] children,
        RoadmapInsertPosition position = RoadmapInsertPosition.End,
        int? days = null) => new()
    {
        ChildProfileIds = children.ToList(),
        Position = position,
        DaysPerStory = days
    };

    private int[] WaitingStories() => _h.Items
        .Where(item => item.ChildProfileId == Child && item.Status == ChildRoadmapItemStatus.Waiting)
        .OrderBy(item => item.Position).Select(item => item.StoryId).ToArray();

    [Fact]
    public async Task List_ReturnsOnlyPublishedUnarchivedRoadmapsNewestFirst()
    {
        Published(1).PublishedAt = DateTime.UtcNow.AddDays(-5);
        Published(2, 6).PublishedAt = DateTime.UtcNow.AddDays(-1);
        _h.AddTemplate(3, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Draft, 10);
        _h.AddTemplate(4, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Archived, 10);
        Published(5).ArchivedAt = DateTime.UtcNow;

        var result = await _sut.ListAsync(Owner, new RoadmapLibraryQueryDto());

        Assert.Equal(new[] { 2, 1 }, result.Items.Select(item => item.Id));
        Assert.Equal(2, result.TotalCount);
    }

    [Fact]
    public async Task List_FiltersAndReturnsNeedsUpdateMetadata()
    {
        var roadmap = Published(1);
        roadmap.ReadingLevelMax = 4;
        _h.Stories.Single(story => story.Id == 12).Status = StoryStatus.Rejected;
        _h.AddTemplate(2, AgeBand.Age_9_10, 6, RoadmapTemplateStatus.Published, 10)
            .ReadingLevelMin = 5;

        var result = await _sut.ListAsync(Owner, new RoadmapLibraryQueryDto
            { AgeBand = "6-8", ReadingLevel = 3, ContentCategoryId = 5 });

        var row = Assert.Single(result.Items);
        Assert.Equal("friendship", row.Categories.Single().Code);
        Assert.Equal("LifeValue", row.Categories.Single().Group);
        Assert.Equal(3, row.StoryCount);
        Assert.True(row.NeedsUpdate);
    }

    private ReadingRoadmap SkillTemplate(int id, int age, SkillDomain domain, string[] skills, int categoryId = 5)
    {
        var roadmap = Published(id, categoryId);
        roadmap.TargetAge = age;
        roadmap.Domain = domain;
        roadmap.OutcomeGoal = $"Mục tiêu bộ {id}";
        foreach (var code in skills)
        {
            _h.RoadmapSkills.Add(new ReadingRoadmapSkill
                { Id = _h.RoadmapSkills.Count + 1, ReadingRoadmapId = id, SkillCode = code });
        }

        return roadmap;
    }

    [Fact]
    public async Task List_FiltersByTargetAgeDomainAndSkill_AndReturnsSkillFields()
    {
        SkillTemplate(1, 8, SkillDomain.Thinking, ["Inference"]);
        SkillTemplate(2, 8, SkillDomain.Language, ["OralReading"], 6);
        SkillTemplate(3, 7, SkillDomain.Thinking, ["Sequencing"], 6);
        Published(4, 7);

        var byAge = await _sut.ListAsync(Owner, new RoadmapLibraryQueryDto { TargetAge = 8 });
        Assert.Equal([1, 2], byAge.Items.Select(item => item.Id).Order());

        var byDomain = await _sut.ListAsync(Owner,
            new RoadmapLibraryQueryDto { TargetAge = 8, Domain = "language" });
        Assert.Equal([2], byDomain.Items.Select(item => item.Id));

        var bySkill = await _sut.ListAsync(Owner, new RoadmapLibraryQueryDto { SkillCode = "Inference" });
        var row = Assert.Single(bySkill.Items);
        Assert.Equal(1, row.Id);
        Assert.Equal(8, row.TargetAge);
        Assert.Equal("Thinking", row.Domain!.Code);
        Assert.Equal("Mục tiêu bộ 1", row.OutcomeGoal);
        Assert.Equal(["Inference"], row.Skills.Select(skill => skill.Code));
        Assert.Equal(6, row.TotalDays);

        var legacy = (await _sut.ListAsync(Owner, new RoadmapLibraryQueryDto()))
            .Items.Single(item => item.Id == 4);
        Assert.Null(legacy.TargetAge);
        Assert.Null(legacy.Domain);
        Assert.Empty(legacy.Skills);
    }

    [Theory]
    [InlineData(5, null, null, "Tuổi phải từ 6 đến 10.")]
    [InlineData(11, null, null, "Tuổi phải từ 6 đến 10.")]
    [InlineData(null, "TD", null, "Lĩnh vực không hợp lệ.")]
    [InlineData(null, null, "Nope", "Kỹ năng không hợp lệ.")]
    public async Task List_InvalidSkillFilters_Return400(int? age, string? domain, string? skill, string message)
    {
        Published();

        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _sut.ListAsync(Owner,
            new RoadmapLibraryQueryDto { TargetAge = age, Domain = domain, SkillCode = skill }));

        Assert.Equal(message, ex.Message);
    }

    [Fact]
    public async Task Get_ReturnsPhaseAndFocusPerStory()
    {
        SkillTemplate(1, 8, SkillDomain.Thinking, ["Inference"]);
        var item = _h.RoadmapItems.First(row => row.ReadingRoadmapId == 1);
        item.Phase = RoadmapPhase.Practice;
        item.FocusInteractionType = ListeningInteractionType.InferenceQuestion;

        var detail = await _sut.GetAsync(Owner, 1);

        Assert.Equal("Practice", detail.Stories[0].Phase);
        Assert.Equal("InferenceQuestion", detail.Stories[0].FocusInteractionType);
        Assert.Null(detail.Stories[1].Phase);
        Assert.Equal(["Inference"], detail.Skills.Select(skill => skill.Code));
    }

    [Theory]
    [InlineData(6, true)]
    [InlineData(8, false)]
    public async Task Preview_ChildAgeDifferentFromTarget_WarnsButStillCopies(int childAge, bool warns)
    {
        SkillTemplate(1, 8, SkillDomain.Thinking, ["Inference"]);
        _h.Children.Single(child => child.Id == Child).Age = childAge;

        var plan = await _sut.PreviewAsync(Owner, 1, Copy(new[] { Child }));

        var result = Assert.Single(plan.Children);
        Assert.Equal("Copy", result.Outcome);
        Assert.Equal(warns, result.Warnings.Contains("target_age_mismatch"));
    }

    [Fact]
    public async Task List_ValidatesAgeAndRequiresActiveParent()
    {
        Published();
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.ListAsync(
            Owner, new RoadmapLibraryQueryDto { AgeBand = "11-12" }));
        _h.AddUser(30, UserRole.Moderator);
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.ListAsync(
            30, new RoadmapLibraryQueryDto()));
    }

    [Fact]
    public async Task Get_ReturnsOrderedStoriesWithDaysAndAvailability()
    {
        Published(1, 5, 12, 10, 11);
        _h.SetItemDays(1, 10, 5);
        _h.Stories.Single(story => story.Id == 11).Status = StoryStatus.Rejected;

        var detail = await _sut.GetAsync(Owner, 1);

        Assert.Equal(new[] { 12, 10, 11 }, detail.Stories.Select(story => story.StoryId));
        Assert.Equal(5, detail.Stories[1].Days);
        Assert.False(detail.Stories[2].IsAvailable);
        Assert.True(detail.NeedsUpdate);
    }

    private StoryPlatform.Domain.Entities.Story CreatorStory(int id)
    {
        var story = _h.Stories.Single(candidate => candidate.Id == id);
        story.Scope = StoryScope.Creator;
        story.IsPublished = true;
        return story;
    }

    [Fact]
    public async Task Get_UnpublishedCreatorStory_IsNotAvailable_ButTemplateDoesNotNeedUpdate()
    {
        Published(1, 5, 10, 11);
        CreatorStory(10);
        var edited = CreatorStory(11);
        edited.IsPublished = false;
        edited.ModerationOutcome = StoryModerationOutcome.RequestEditAndResubmit;

        var detail = await _sut.GetAsync(Owner, 1);

        Assert.True(detail.Stories.Single(story => story.StoryId == 10).IsAvailable);
        Assert.False(detail.Stories.Single(story => story.StoryId == 11).IsAvailable);
        Assert.False(detail.NeedsUpdate);
    }

    [Fact]
    public async Task Get_RemovedAndLockedStory_IsNotAvailable_AndTemplateNeedsUpdate()
    {
        Published(1, 5, 10, 11);
        var locked = CreatorStory(11);
        locked.IsPublished = false;
        locked.ModerationOutcome = StoryModerationOutcome.RemoveAndLock;

        var detail = await _sut.GetAsync(Owner, 1);

        Assert.False(detail.Stories.Single(story => story.StoryId == 11).IsAvailable);
        Assert.True(detail.NeedsUpdate);
    }

    [Fact]
    public async Task Get_StoryInMediaProcessing_IsNotAvailable()
    {
        Published(1, 5, 10, 11);
        CreatorStory(11).Status = StoryStatus.MediaProcessing;

        var detail = await _sut.GetAsync(Owner, 1);

        Assert.False(detail.Stories.Single(story => story.StoryId == 11).IsAvailable);
        Assert.False(detail.NeedsUpdate);
    }

    [Theory]
    [InlineData(RoadmapTemplateStatus.Draft)]
    [InlineData(RoadmapTemplateStatus.PendingReview)]
    [InlineData(RoadmapTemplateStatus.Archived)]
    public async Task Get_NonPublishedTemplate_IsNotFound(RoadmapTemplateStatus status)
    {
        _h.AddTemplate(1, AgeBand.Age_6_8, 5, status, 10);
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetAsync(Owner, 1));
    }

    [Fact]
    public async Task Preview_ListsCopyAndSkippedStepsWithoutWriting()
    {
        Published(1, 5, 12, 10, 11);
        _h.SetItemDays(1, 10, 5);
        _h.Block(Child, 5);
        _h.Tag(11, 5);

        var plan = await _sut.PreviewAsync(Owner, 1, Copy(new[] { Child }));

        var child = Assert.Single(plan.Children);
        Assert.Equal("Copy", child.Outcome);
        Assert.Equal(new[] { 2, 5, 2 }, child.Steps.Select(step => step.Days));
        Assert.Equal(ChildRoadmapSkipCodes.BlockedTopic,
            child.Steps.Single(step => step.StoryId == 11).SkipCode);
        Assert.Equal("Truyện có chủ đề Tình bạn mà bạn đã chặn với bé này.",
            child.Steps.Single(step => step.StoryId == 11).Message);
        Assert.Empty(_h.Items);
        _h.UnitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("wrong-age", "wrong_age")]
    [InlineData("too-long", "too_long")]
    [InlineData("archived", "story_unavailable")]
    [InlineData("deleted", "story_unavailable")]
    public async Task Preview_MapsEligibilityProblemsToSkipCodes(string problem, string code)
    {
        Published();
        var story = _h.Stories.Single(existing => existing.Id == 10);
        if (problem == "wrong-age")
        {
            story.AgeBand = "9-10";
            // Truyện riêng của chính bé không bị lọc tuổi, nên đổi thành truyện thư viện.
            story.Scope = StoryScope.Creator;
            story.ChildProfileId = null;
        }
        if (problem == "too-long")
        {
            _h.AddPolicy(Child, 100);
            story.Content = string.Join(' ', Enumerable.Repeat("bé", 500));
        }
        if (problem == "archived") story.Status = StoryStatus.Rejected;
        if (problem == "deleted") story.IsDeleted = true;

        var child = (await _sut.PreviewAsync(Owner, 1, Copy(new[] { Child }))).Children.Single();
        Assert.Equal(code, child.Steps.Single(step => step.StoryId == 10).SkipCode);
    }

    [Fact]
    public async Task Preview_DetectsDuplicatesAndReadingLevelWarning()
    {
        Published();
        _h.AddItem(1, Child, 10, ChildRoadmapItemStatus.Open);
        _h.AddLearning(Child, 7);

        var child = (await _sut.PreviewAsync(Owner, 1, Copy(new[] { Child }))).Children.Single();

        Assert.Equal(ChildRoadmapSkipCodes.AlreadyInRoadmap,
            child.Steps.Single(step => step.StoryId == 10).SkipCode);
        Assert.Contains("reading_level_outside_range", child.Warnings);
    }

    [Fact]
    public async Task Preview_EvaluatesPermissionAndProfilePerChild()
    {
        Published();
        _h.Children.Single(child => child.Id == OtherChild).Status = ChildProfileStatus.Suspended;

        var plan = await _sut.PreviewAsync(Owner, 1, Copy(new[] { Child, OtherChild, 999 }));

        Assert.Equal("Copy", plan.Children.Single(child => child.ChildProfileId == Child).Outcome);
        Assert.Equal(ChildRoadmapSkipCodes.ProfileInactive,
            plan.Children.Single(child => child.ChildProfileId == OtherChild).SkipCode);
        Assert.Equal(ChildRoadmapSkipCodes.NoPermission,
            plan.Children.Single(child => child.ChildProfileId == 999).SkipCode);
    }

    [Fact]
    public async Task Preview_ValidatesRequest()
    {
        Published();
        await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.PreviewAsync(Owner, 1, Copy(Array.Empty<int>())));
        await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.PreviewAsync(Owner, 1, Copy(new[] { Child }, days: 91)));
    }

    [Fact]
    public async Task Copy_EmptyRoadmapCopiesInOrderOpensFirstAndStoresSource()
    {
        Published(1, 5, 12, 10, 11);
        _h.SetItemDays(1, 10, 5);

        var result = await _sut.CopyAsync(Owner, 1, Copy(new[] { Child }));

        Assert.Equal("Copied", result.Children.Single().Outcome);
        var items = _h.Items.OrderBy(item => item.Position).ToList();
        Assert.Equal(new[] { 12, 10, 11 }, items.Select(item => item.StoryId));
        Assert.Equal(ChildRoadmapItemStatus.Open, items[0].Status);
        Assert.All(items, item => Assert.Equal(ChildRoadmapItemSource.TemplateCopy, item.Source));
        Assert.All(items, item => Assert.Equal(1, item.SourceReadingRoadmapId));
        Assert.Equal(new int?[] { 2, 5, 2 }, items.Select(item => item.ExpectedDays));
    }

    [Fact]
    public async Task Copy_NextUpPreservesTemplateOrderAheadOfExistingQueue()
    {
        _h.AddStory(14);
        _h.AddItem(1, Child, 13, ChildRoadmapItemStatus.Open);
        _h.AddItem(2, Child, 14, ChildRoadmapItemStatus.Waiting);
        Published();

        await _sut.CopyAsync(Owner, 1, Copy(new[] { Child }, RoadmapInsertPosition.NextUp));

        Assert.Equal(new[] { 10, 11, 12, 14 }, WaitingStories());
    }

    [Fact]
    public async Task Copy_SkipsInvalidAndExistingStories()
    {
        Published();
        _h.AddItem(1, Child, 10, ChildRoadmapItemStatus.Waiting);
        _h.Stories.Single(story => story.Id == 11).Status = StoryStatus.Rejected;

        var result = await _sut.CopyAsync(Owner, 1, Copy(new[] { Child }));

        Assert.Equal(2, _h.Items.Count);
        Assert.Equal(ChildRoadmapSkipCodes.AlreadyInRoadmap,
            result.Children.Single().Steps.Single(step => step.StoryId == 10).SkipCode);
        Assert.Equal(ChildRoadmapSkipCodes.StoryUnavailable,
            result.Children.Single().Steps.Single(step => step.StoryId == 11).SkipCode);
    }

    [Fact]
    public async Task Copy_NotifiesOnceAuditsAndCommitsPerChild()
    {
        Published();

        await _sut.CopyAsync(Owner, 1, Copy(new[] { Child }));

        _h.Notifications.Verify(n => n.CreateAsync(
            Owner,
            NotificationType.RoadmapStoryAdded,
            It.Is<string?>(payload => payload!.Contains("\"roadmapId\":1") && payload.Contains("\"count\":3")),
            It.IsAny<CancellationToken>()), Times.Never);
        _h.Audit.Verify(a => a.LogAsync(
            Owner, "ChildRoadmapTemplateCopied", nameof(ChildProfile), Child,
            It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
        _h.UnitOfWork.Verify(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Copy_NoValidStorySkipsWithoutNotification()
    {
        Published();
        foreach (var story in _h.Stories.Where(story => new[] { 10, 11, 12 }.Contains(story.Id)))
        {
            story.Status = StoryStatus.Rejected;
        }

        var result = await _sut.CopyAsync(Owner, 1, Copy(new[] { Child }));

        Assert.Equal(RoadmapLibrarySkipCodes.NoValidStory, result.Children.Single().SkipCode);
        Assert.Empty(_h.Items);
        _h.Notifications.Verify(n => n.CreateAsync(
            It.IsAny<int>(), It.IsAny<NotificationType>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory]
    [InlineData(RoadmapTemplateStatus.Draft)]
    [InlineData(RoadmapTemplateStatus.PendingReview)]
    [InlineData(RoadmapTemplateStatus.Archived)]
    public async Task Copy_NonPublishedTemplateIsConflict(RoadmapTemplateStatus status)
    {
        _h.AddTemplate(1, AgeBand.Age_6_8, 5, status, 10);
        await Assert.ThrowsAsync<ConflictException>(() =>
            _sut.CopyAsync(Owner, 1, Copy(new[] { Child })));
    }

    // ---------- F-17: sao chép bộ truyện mẫu theo gói ----------

    private RoadmapLibraryService WithBenefits(bool canCopy)
    {
        var benefits = new Mock<StoryPlatform.Application.Features.PlanBenefits.Interfaces.IPlanBenefitService>();
        benefits.Setup(service => service.GetForUserAsync(Owner, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StoryPlatform.Application.Features.PlanBenefits.DTOs.PlanBenefitsDto { MaxChildProfiles = 4, CanCopyRoadmapTemplates = canCopy });
        var eligibility = new ChildRoadmapEligibility(_h.UnitOfWork.Object);
        return new RoadmapLibraryService(
            _h.UnitOfWork.Object, new ChildProfileAccessGuard(_h.UnitOfWork.Object), eligibility,
            new ChildRoadmapInserter(_h.UnitOfWork.Object), new ChildRoadmapAdvancer(_h.UnitOfWork.Object, eligibility),
            new ChildRoadmapNotifier(_h.UnitOfWork.Object, _h.Notifications.Object), _h.Audit.Object, benefits.Object);
    }

    [Fact]
    public async Task Copy_FreeAccount_ThrowsForbidden()
    {
        Published();

        var error = await Assert.ThrowsAsync<ForbiddenException>(() => WithBenefits(canCopy: false).CopyAsync(Owner, 1, Copy(new[] { Child })));

        Assert.Contains("sao chép bộ truyện mẫu", error.Message);
        Assert.Empty(WaitingStories());
    }

    [Fact]
    public async Task Copy_ReadingPlan_Proceeds()
    {
        Published();

        await WithBenefits(canCopy: true).CopyAsync(Owner, 1, Copy(new[] { Child }));

        Assert.NotEmpty(_h.Items);
    }

    [Fact]
    public async Task Preview_FreeAccount_Allowed()
    {
        Published();

        var plan = await WithBenefits(canCopy: false).PreviewAsync(Owner, 1, Copy(new[] { Child }));

        Assert.Single(plan.Children);
    }

    [Fact]
    public async Task Copy_StagePosition_IsBadRequest()
    {
        Published();

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.CopyAsync(
            Owner, 1, Copy(new[] { Child }, RoadmapInsertPosition.Stage)));
        Assert.Equal("Lộ trình mẫu chỉ thêm được vào Đọc tiếp theo hoặc Cuối lộ trình.", error.Message);
    }
}
