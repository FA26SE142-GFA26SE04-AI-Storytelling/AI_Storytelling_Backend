using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Moq;
using StoryPlatform.Api.Controllers;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Application.Features.Notifications.DTOs;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.RoadmapTemplates.DTOs;
using StoryPlatform.Application.Features.RoadmapTemplates.Services;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.SystemSettings;
using Xunit;

namespace StoryPlatform.UnitTests.Features.RoadmapTemplates;

public class RoadmapTemplateServiceTests
{
    private readonly RoadmapHarness _h = new();
    private readonly ModerationQueueService _queue;
    private readonly RoadmapTemplateService _sut;

    private const int Moderator = RoadmapHarness.ModeratorId;
    private const int OtherModerator = RoadmapHarness.OtherModeratorId;

    public RoadmapTemplateServiceTests()
    {
        _queue = new ModerationQueueService(_h.UnitOfWork.Object, _h.Audit.Object);
        _sut = new RoadmapTemplateService(
            _h.UnitOfWork.Object,
            new RoadmapSubmissionChecker(_h.UnitOfWork.Object),
            _queue,
            _h.Audit.Object);
    }

    private static SaveRoadmapRequestDto ValidRequest() => new()
    {
        Name = "  Bộ tình bạn  ",
        Description = "  Học cách chia sẻ  ",
        AgeBand = "6-8",
        CategoryIds = [5],
        ReadingLevelMin = 1,
        ReadingLevelMax = 3,
        DefaultDaysPerStory = 2,
        TargetAge = 7,
        Domain = "Thinking",
        SkillCodes = ["Sequencing"],
        OutcomeGoal = "Bé kể lại truyện đúng trình tự"
    };

    [Fact]
    public async Task CreateAsync_Valid_CreatesOwnedDraftAndReturnsChecks()
    {
        var result = await _sut.CreateAsync(Moderator, ValidRequest());

        var roadmap = Assert.Single(_h.Roadmaps);
        Assert.Equal("Bộ tình bạn", roadmap.Name);
        Assert.Equal("Học cách chia sẻ", roadmap.Description);
        Assert.Equal(RoadmapTemplateStatus.Draft, roadmap.Status);
        Assert.Equal(Moderator, roadmap.CreatedByUserId);
        Assert.Equal("6-8", result.AgeBand);
        Assert.True(result.IsMine);
        Assert.False(result.CanSubmit);
        Assert.Equal(10, result.Checks.Count);
        _h.Audit.Verify(audit => audit.LogAsync(
            Moderator, "RoadmapTemplateCreated", nameof(ReadingRoadmap), roadmap.Id,
            null, It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateAsync_UsesConfiguredCategoryLimit()
    {
        RoadmapTemplateService Sut(int max) => new(_h.UnitOfWork.Object, new RoadmapSubmissionChecker(_h.UnitOfWork.Object), _queue,
            _h.Audit.Object, settings: new StubSystemSettings((SystemSettingKeys.RoadmapMaxCategories, max)));
        var request = ValidRequest();
        request.CategoryIds = [5, 6];

        var error = await Assert.ThrowsAsync<BadRequestException>(() => Sut(1).CreateAsync(Moderator, request));
        Assert.Equal("Phải chọn từ 1 đến 1 chủ đề.", error.Message);

        await Sut(2).CreateAsync(Moderator, request);
        Assert.Single(_h.Roadmaps);
    }

    [Theory]
    [InlineData(RoadmapHarness.AdminId)]
    [InlineData(RoadmapHarness.ParentId)]
    public async Task CreateAsync_NonModerator_IsForbidden(int actorId)
    {
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.CreateAsync(actorId, ValidRequest()));
        Assert.Empty(_h.Roadmaps);
    }

    [Fact]
    public async Task CreateAsync_ValidatesNameCategoryRangeAndDays()
    {
        var request = ValidRequest();
        request.Name = " ";
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreateAsync(Moderator, request));

        request = ValidRequest();
        request.CategoryIds = [7];
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreateAsync(Moderator, request));

        request = ValidRequest();
        request.CategoryIds = [];
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreateAsync(Moderator, request));

        request = ValidRequest();
        request.CategoryIds = [5, 6, 5, 6, 5, 6, 1, 2, 3, 4, 8];
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreateAsync(Moderator, request));

        request = ValidRequest();
        request.ReadingLevelMin = 4;
        request.ReadingLevelMax = 3;
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreateAsync(Moderator, request));

        request = ValidRequest();
        request.DefaultDaysPerStory = 31;
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreateAsync(Moderator, request));
    }

    [Fact]
    public async Task UpdateAsync_OwnerDraft_UpdatesMetadata()
    {
        _h.AddRoadmap(1, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Draft, Moderator);
        var request = ValidRequest();
        request.Name = "Bộ mới";
        request.AgeBand = "9-10";
        request.TargetAge = 9;
        request.SkillCodes = ["Inconsistency"];
        request.CategoryIds = [6, 5];

        var result = await _sut.UpdateAsync(Moderator, 1, request);

        Assert.Equal("Bộ mới", result.Name);
        Assert.Equal("9-10", result.AgeBand);
        Assert.Equal(9, result.TargetAge);
        Assert.Equal(["Inconsistency"], result.Skills.Select(skill => skill.Code));
        Assert.Equal([6, 5], result.Categories.Select(category => category.Id));
    }

    [Fact]
    public async Task UpdateAsync_RejectsOtherOwnerAndNonDraft()
    {
        _h.AddRoadmap(1, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Draft, Moderator);
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            _sut.UpdateAsync(OtherModerator, 1, ValidRequest()));

        _h.Roadmaps.Single().Status = RoadmapTemplateStatus.PendingReview;
        await Assert.ThrowsAsync<ConflictException>(() =>
            _sut.UpdateAsync(Moderator, 1, ValidRequest()));
    }

    [Theory]
    [InlineData(RoadmapTemplateStatus.Draft)]
    [InlineData(RoadmapTemplateStatus.PendingReview)]
    [InlineData(RoadmapTemplateStatus.Published)]
    [InlineData(RoadmapTemplateStatus.Archived)]
    public async Task GetAsync_AnotherModeratorOrAdministrator_CanSeeEveryStatus(
        RoadmapTemplateStatus status)
    {
        _h.AddRoadmap(1, AgeBand.Age_6_8, 5, status, Moderator, 10);

        var byModerator = await _sut.GetAsync(OtherModerator, 1);
        var byAdmin = await _sut.GetAsync(RoadmapHarness.AdminId, 1);

        Assert.False(byModerator.IsMine);
        Assert.False(byAdmin.IsMine);
        Assert.Equal(status.ToString(), byModerator.Status);
    }

    [Fact]
    public async Task ListCandidatesAsync_ReturnsOnlyEligibleMetadataWithFilters()
    {
        _h.StoryCategories.Add(new StoryCategory
        {
            Id = 1, StoryId = 10, ContentCategoryId = 5
        });
        _h.StoryCategories.Add(new StoryCategory
        {
            Id = 2, StoryId = 12, ContentCategoryId = 5
        });
        _h.Stories.Single(story => story.Id == 11).Status = StoryStatus.Rejected;

        var result = await _sut.ListCandidatesAsync(RoadmapHarness.AdminId, new CandidateQueryDto
        {
            AgeBand = "6-8",
            ReadingLevelMin = 2,
            ReadingLevelMax = 2,
            ContentCategoryId = 5
        });

        var story = Assert.Single(result.Items);
        Assert.Equal(10, story.StoryId);
        Assert.Equal("friendship", story.Labels.Single().Code);
        Assert.Equal("LifeValue", story.Labels.Single().Group);
    }

    [Fact]
    public async Task GetAndCandidates_ReturnCoverResolvedByStoryCoverResolver()
    {
        _h.Stories.Single(story => story.Id == 10).CoverImageUrl = "scene:1";
        _h.AddRoadmap(1, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Draft, Moderator, 10);
        var covers = new Mock<StoryPlatform.Application.Features.Stories.Interfaces.IStoryCoverResolver>();
        covers.Setup(resolver => resolver.ResolveAsync(It.IsAny<IEnumerable<string?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string? value) => value == "scene:1" ? "https://cdn/signed-1.png" : null);
        var sut = new RoadmapTemplateService(_h.UnitOfWork.Object, new RoadmapSubmissionChecker(_h.UnitOfWork.Object),
            _queue, _h.Audit.Object, covers: covers.Object);

        var detail = await sut.GetAsync(Moderator, 1);
        var candidates = await sut.ListCandidatesAsync(Moderator, new CandidateQueryDto { AgeBand = "6-8" });

        Assert.Equal("https://cdn/signed-1.png", detail.Stories.Single().CoverImageUrl);
        Assert.Equal("https://cdn/signed-1.png", candidates.Items.Single(story => story.StoryId == 10).CoverImageUrl);
    }

    [Fact]
    public async Task SetItemsAsync_ReplacesListInOrderAndPersistsDays()
    {
        _h.AddRoadmap(1, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Draft, Moderator, 10);

        var result = await _sut.SetItemsAsync(Moderator, 1, new SetRoadmapItemsRequestDto
        {
            Items =
            [
                new RoadmapItemInputDto { StoryId = 11, Days = 5 },
                new RoadmapItemInputDto { StoryId = 10 }
            ]
        });

        Assert.Equal(new[] { 11, 10 }, result.Stories.Select(story => story.StoryId));
        Assert.Equal(new[] { 1, 2 }, result.Stories.Select(story => story.Position));
        Assert.Equal(5, result.Stories[0].Days);
        _h.UnitOfWork.Verify(unit => unit.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
        _h.UnitOfWork.Verify(unit => unit.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SetItemsAsync_RejectsDuplicateBadDaysAndIneligibleStory()
    {
        _h.AddRoadmap(1, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Draft, Moderator);
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.SetItemsAsync(
            Moderator, 1, new SetRoadmapItemsRequestDto
            {
                Items =
                [
                    new RoadmapItemInputDto { StoryId = 10 },
                    new RoadmapItemInputDto { StoryId = 10 }
                ]
            }));
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.SetItemsAsync(
            Moderator, 1, new SetRoadmapItemsRequestDto
            {
                Items = [new RoadmapItemInputDto { StoryId = 10, Days = 31 }]
            }));

        _h.Stories.Single(story => story.Id == 10).IsPublished = false;
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.SetItemsAsync(
            Moderator, 1, new SetRoadmapItemsRequestDto
            {
                Items = [new RoadmapItemInputDto { StoryId = 10 }]
            }));
    }

    [Fact]
    public async Task SubmitAsync_ValidRoadmap_QueuesLowPriorityItemAndHidesItFromCreator()
    {
        var roadmap = _h.AddSkillReadyRoadmap(1, RoadmapTemplateStatus.Draft, Moderator);
        var before = DateTime.UtcNow;

        var result = await _sut.SubmitAsync(Moderator, 1);

        var item = Assert.Single(_h.Items);
        Assert.Equal("PendingReview", result.Status);
        Assert.Equal(RoadmapTemplateStatus.PendingReview, roadmap.Status);
        Assert.True(roadmap.SubmittedAt >= before);
        Assert.Equal(ModerationItemType.RoadmapTemplateReview, item.ItemType);
        Assert.Equal(ModerationPriority.Low, item.Priority);
        Assert.InRange(item.SlaDueAt!.Value, before.AddHours(71), before.AddHours(73));
        Assert.Empty((await _queue.ListAsync(Moderator, new ModerationQueueQueryDto())).Items);
        Assert.Contains((await _queue.ListAsync(OtherModerator, new ModerationQueueQueryDto())).Items,
            candidate => candidate.Id == item.Id);
        await Assert.ThrowsAsync<ForbiddenException>(() => _queue.ClaimAsync(Moderator, item.Id));
    }

    [Fact]
    public async Task SubmitAsync_NotifiesOtherActiveModeratorsAfterQueueCommit()
    {
        _h.AddSkillReadyRoadmap(1, RoadmapTemplateStatus.Draft, Moderator);
        _h.AddUser(30, "inactive_moderator", UserRole.Moderator).Status = AccountStatus.Suspended;
        _h.AddUser(31, "locked_moderator", UserRole.Moderator).LockedUntil = DateTime.UtcNow.AddHours(1);
        var notice = new NotificationDto { Id = 90, Type = nameof(NotificationType.RoadmapTemplateReviewRequested) };
        _h.Notifications.Setup(service => service.CreateStoredAsync(
                OtherModerator, NotificationType.RoadmapTemplateReviewRequested,
                It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(notice);
        var publisher = new Mock<INotificationRealtimePublisher>();
        var sut = new RoadmapTemplateService(_h.UnitOfWork.Object,
            new RoadmapSubmissionChecker(_h.UnitOfWork.Object), _queue, _h.Audit.Object,
            notificationService: _h.Notifications.Object, notificationPublisher: publisher.Object);

        var result = await sut.SubmitAsync(Moderator, 1);

        _h.Notifications.Verify(service => service.CreateStoredAsync(
            OtherModerator, NotificationType.RoadmapTemplateReviewRequested,
            It.Is<string>(payload => payload.Contains($"\"itemId\":{result.ItemId}")
                                     && payload.Contains("\"roadmapId\":1")),
            It.IsAny<CancellationToken>()), Times.Once);
        _h.Notifications.Verify(service => service.CreateStoredAsync(
            It.Is<int>(id => id != OtherModerator), It.IsAny<NotificationType>(),
            It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        publisher.Verify(delivery => delivery.PublishAsync(
            OtherModerator, notice, It.IsAny<CancellationToken>()), Times.Once);
        _h.UnitOfWork.Verify(unit => unit.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SubmitAsync_FailingChecksAndExistingOpenItem_DoNotChangeRoadmap()
    {
        var empty = _h.AddRoadmap(
            2, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Draft, Moderator);
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.SubmitAsync(Moderator, 2));
        Assert.Equal(RoadmapTemplateStatus.Draft, empty.Status);

        var roadmap = _h.AddSkillReadyRoadmap(1, RoadmapTemplateStatus.Draft, Moderator);
        _h.Items.Add(new ModerationItem
        {
            Id = 40,
            ItemType = ModerationItemType.RoadmapTemplateReview,
            Status = ModerationItemStatus.Pending,
            ReadingRoadmapId = 1,
            CreatedByUserId = Moderator
        });
        await Assert.ThrowsAsync<ConflictException>(() => _sut.SubmitAsync(Moderator, 1));
        Assert.Equal(RoadmapTemplateStatus.Draft, roadmap.Status);
    }

    [Fact]
    public async Task SubmitAsync_AuditFailure_RollsBackTransaction()
    {
        _h.AddSkillReadyRoadmap(1, RoadmapTemplateStatus.Draft, Moderator);
        _h.Audit.Setup(audit => audit.LogAsync(
                It.IsAny<int?>(), "RoadmapTemplateSubmitted", It.IsAny<string>(), It.IsAny<int>(),
                It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _sut.SubmitAsync(Moderator, 1));

        _h.UnitOfWork.Verify(unit => unit.RollbackTransactionAsync(CancellationToken.None), Times.Once);
        _h.UnitOfWork.Verify(unit => unit.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task WithdrawAsync_PendingItem_ReturnsRoadmapToDraftAndKeepsStories()
    {
        var roadmap = _h.AddRoadmap(
            1, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.PendingReview, Moderator, 10, 11);
        var item = new ModerationItem
        {
            Id = 40,
            ItemType = ModerationItemType.RoadmapTemplateReview,
            Status = ModerationItemStatus.Pending,
            ReadingRoadmapId = 1,
            CreatedByUserId = Moderator
        };
        _h.Items.Add(item);

        var result = await _sut.WithdrawAsync(Moderator, 1);

        Assert.Equal("Draft", result.Status);
        Assert.Equal(RoadmapTemplateStatus.Draft, roadmap.Status);
        Assert.Null(roadmap.SubmittedAt);
        Assert.Equal(ModerationItemStatus.Withdrawn, item.Status);
        Assert.NotNull(item.WithdrawnAt);
        Assert.Equal(1, item.RowVersion);
        Assert.Equal(2, _h.RoadmapItems.Count);
    }

    [Fact]
    public async Task WithdrawAsync_ClaimedOrForeignItem_IsRejected()
    {
        _h.AddRoadmap(
            1, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.PendingReview, Moderator, 10);
        _h.Items.Add(new ModerationItem
        {
            Id = 40,
            ItemType = ModerationItemType.RoadmapTemplateReview,
            Status = ModerationItemStatus.Claimed,
            ReadingRoadmapId = 1,
            CreatedByUserId = Moderator,
            ClaimedByUserId = OtherModerator
        });

        await Assert.ThrowsAsync<ConflictException>(() => _sut.WithdrawAsync(Moderator, 1));
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.WithdrawAsync(OtherModerator, 1));
    }

    [Fact]
    public async Task ListAsync_ReturnsTheRequestedGroupsAndOnlyOwnDraftsAndPending()
    {
        _h.AddRoadmap(1, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Draft, Moderator, 10);
        _h.AddRoadmap(2, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Draft, OtherModerator, 10);
        _h.AddRoadmap(3, AgeBand.Age_6_8, 6, RoadmapTemplateStatus.PendingReview, OtherModerator, 10, 11);
        _h.AddRoadmap(4, AgeBand.Age_9_10, 6, RoadmapTemplateStatus.Published, OtherModerator, 12);
        _h.AddRoadmap(5, AgeBand.Age_9_10, 6, RoadmapTemplateStatus.Archived, Moderator, 12);
        _h.AddRoadmap(6, AgeBand.Age_9_10, 6, RoadmapTemplateStatus.PendingReview, Moderator, 12);

        var drafts = await _sut.ListAsync(Moderator,
            new RoadmapListQueryDto { Group = RoadmapListGroup.Drafts });
        var pending = await _sut.ListAsync(OtherModerator,
            new RoadmapListQueryDto { Group = RoadmapListGroup.Pending });
        var published = await _sut.ListAsync(Moderator,
            new RoadmapListQueryDto { Group = RoadmapListGroup.Published });
        var archived = await _sut.ListAsync(Moderator,
            new RoadmapListQueryDto { Group = RoadmapListGroup.Archived });

        Assert.Equal(1, Assert.Single(drafts.Items).Id);
        Assert.Equal(3, Assert.Single(pending.Items).Id);
        Assert.Equal(2, Assert.Single(pending.Items).StoryCount);
        Assert.Equal(4, Assert.Single(published.Items).Id);
        Assert.Equal(5, Assert.Single(archived.Items).Id);
    }

    [Fact]
    public async Task ListAsync_RejectsInvalidGroupAndNonStaff()
    {
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.ListAsync(
            Moderator, new RoadmapListQueryDto { Group = (RoadmapListGroup)99 }));
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.ListAsync(
            RoadmapHarness.ParentId, new RoadmapListQueryDto { Group = RoadmapListGroup.Published }));
    }

    private static SaveRoadmapRequestDto SkillRequest(
        int? age = 8, string? domain = "Thinking", params string[] skills) => new()
    {
        Name = "Thám tử nhí",
        CategoryIds = [5],
        ReadingLevelMin = 1,
        ReadingLevelMax = 3,
        DefaultDaysPerStory = 2,
        TargetAge = age,
        Domain = domain,
        SkillCodes = skills.Length == 0 ? ["Inference", "CauseEffect"] : skills.ToList(),
        OutcomeGoal = "  Bé tìm được manh mối  "
    };

    [Fact]
    public async Task CreateAsync_SkillRoadmap_SavesAgeDomainSkillsGoalAndDerivesBand()
    {
        var dto = await _sut.CreateAsync(Moderator, SkillRequest());

        var saved = _h.Roadmaps.Single(roadmap => roadmap.Id == dto.Id);
        Assert.Equal(8, saved.TargetAge);
        Assert.Equal(SkillDomain.Thinking, saved.Domain);
        Assert.Equal(AgeBand.Age_6_8, saved.AgeBand);
        Assert.Equal("Bé tìm được manh mối", saved.OutcomeGoal);
        Assert.Equal(["CauseEffect", "Inference"],
            _h.RoadmapSkills.Where(skill => skill.ReadingRoadmapId == dto.Id).Select(skill => skill.SkillCode).Order());
        Assert.Equal("6-8", dto.AgeBand);
        Assert.Equal(["Inference", "CauseEffect"], dto.Skills.Select(skill => skill.Code));
        Assert.Equal("Thinking", dto.Domain!.Code);
        Assert.Equal("Tư duy và suy luận", dto.Domain.Name);
    }

    [Theory]
    [InlineData(null, "Thinking", "Inference", "Phải chọn tuổi mục tiêu từ 6 đến 10.")]
    [InlineData(5, "Thinking", "Inference", "Phải chọn tuổi mục tiêu từ 6 đến 10.")]
    [InlineData(11, "Thinking", "Inference", "Phải chọn tuổi mục tiêu từ 6 đến 10.")]
    [InlineData(6, "ProblemSolving", "Inference", "Lĩnh vực không có kỹ năng cho bé 6 tuổi.")]
    [InlineData(8, "Bogus", "Inference", "Lĩnh vực không có kỹ năng cho bé 8 tuổi.")]
    [InlineData(8, "Thinking,Language", "Inference", "Lĩnh vực không có kỹ năng cho bé 8 tuổi.")]
    [InlineData(8, null, "Inference", "Lĩnh vực không có kỹ năng cho bé 8 tuổi.")]
    [InlineData(8, "Thinking", "Logic", "Kỹ năng không thuộc tuổi 8 và lĩnh vực Thinking: Logic.")]
    [InlineData(8, "Thinking", "CharacterThought",
        "Kỹ năng không thuộc tuổi 8 và lĩnh vực Thinking: CharacterThought.")]
    [InlineData(8, "Thinking", "NoSuchSkill", "Kỹ năng không thuộc tuổi 8 và lĩnh vực Thinking: NoSuchSkill.")]
    public async Task CreateAsync_InvalidSkillInput_Returns400WithExactMessage(
        int? age, string? domain, string skill, string message)
    {
        var ex = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.CreateAsync(Moderator, SkillRequest(age, domain, skill)));

        Assert.Equal(message, ex.Message);
        Assert.Empty(_h.Roadmaps);
    }

    [Fact]
    public async Task CreateAsync_NoSkills_Returns400()
    {
        var request = SkillRequest();
        request.SkillCodes = [" ", ""];

        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreateAsync(Moderator, request));

        Assert.Equal("Phải chọn ít nhất một kỹ năng mục tiêu.", ex.Message);
    }

    [Fact]
    public async Task CreateAsync_AgeBandDisagreesWithTargetAge_Returns400()
    {
        var request = SkillRequest();
        request.AgeBand = "9-10";

        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreateAsync(Moderator, request));

        Assert.Equal("Độ tuổi không khớp tuổi mục tiêu.", ex.Message);
    }

    [Fact]
    public async Task CreateAsync_OutcomeGoalOver500Characters_Returns400_And500IsAccepted()
    {
        var request = SkillRequest();
        request.OutcomeGoal = new string('a', 501);
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreateAsync(Moderator, request));
        Assert.Equal("Mục tiêu đầu ra tối đa 500 ký tự.", ex.Message);

        request.OutcomeGoal = new string('a', 500);
        Assert.Equal(500, (await _sut.CreateAsync(Moderator, request)).OutcomeGoal!.Length);
    }

    [Fact]
    public async Task UpdateAsync_ReplacesSkillsAndDeduplicatesCodes()
    {
        var created = await _sut.CreateAsync(Moderator, SkillRequest());

        await _sut.UpdateAsync(Moderator, created.Id, SkillRequest(8, "Thinking", "MainIdea", "MainIdea"));

        Assert.Equal(["MainIdea"],
            _h.RoadmapSkills.Where(skill => skill.ReadingRoadmapId == created.Id).Select(skill => skill.SkillCode));
    }

    [Fact]
    public async Task GetSkillsAsync_Age8_GroupsSkillsByDomain_AndRejectsOutOfRangeAge()
    {
        var dto = await _sut.GetSkillsAsync(Moderator, 8);

        Assert.Equal(8, dto.Age);
        Assert.Equal(["Language", "Thinking", "SocialEmotional"], dto.Domains.Select(domain => domain.Code));
        Assert.Equal(["Inference", "CauseEffect", "MainIdea"], dto.Domains[1].Skills.Select(skill => skill.Code));
        Assert.Equal("A", dto.Domains[1].Skills[0].ScoringMode);
        Assert.Equal(["InferenceQuestion"], dto.Domains[1].Skills[0].InteractionTypes);
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _sut.GetSkillsAsync(Moderator, 5));
        Assert.Equal("Tuổi phải từ 6 đến 10.", ex.Message);
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.GetSkillsAsync(RoadmapHarness.ParentId, 8));
    }

    private ReadingRoadmap SkillDraft() => _h.AddRoadmap(
        1, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Draft, Moderator, [],
        8, SkillDomain.Thinking, ["Inference", "CauseEffect"]);

    [Fact]
    public async Task SetItemsAsync_SavesPhaseAndFocus_AndReportsFocusReady()
    {
        SkillDraft();
        _h.AddReadyInteraction(10, ListeningInteractionType.InferenceQuestion, 8);

        var dto = await _sut.SetItemsAsync(Moderator, 1, new SetRoadmapItemsRequestDto
        {
            Items =
            [
                new RoadmapItemInputDto
                {
                    StoryId = 10, Phase = "Familiarize", FocusInteractionType = "InferenceQuestion"
                },
                new RoadmapItemInputDto { StoryId = 11 }
            ]
        });

        var saved = _h.RoadmapItems.Where(item => item.ReadingRoadmapId == 1).OrderBy(item => item.Position).ToList();
        Assert.Equal(RoadmapPhase.Familiarize, saved[0].Phase);
        Assert.Equal(ListeningInteractionType.InferenceQuestion, saved[0].FocusInteractionType);
        Assert.Null(saved[1].Phase);
        Assert.Null(saved[1].FocusInteractionType);
        Assert.True(dto.Stories[0].FocusReady);
        Assert.Equal("Familiarize", dto.Stories[0].Phase);
        Assert.False(dto.Stories[1].FocusReady);
    }

    [Fact]
    public async Task SetItemsAsync_BadPhaseOrFocusOutsideRoadmapSkills_Returns400()
    {
        SkillDraft();

        var bad = await Assert.ThrowsAsync<BadRequestException>(() => _sut.SetItemsAsync(Moderator, 1,
            new SetRoadmapItemsRequestDto { Items = [new RoadmapItemInputDto { StoryId = 10, Phase = "Later" }] }));
        Assert.Equal("Giai đoạn hoặc tương tác trọng tâm không hợp lệ: 10.", bad.Message);

        var notAType = await Assert.ThrowsAsync<BadRequestException>(() => _sut.SetItemsAsync(Moderator, 1,
            new SetRoadmapItemsRequestDto
                { Items = [new RoadmapItemInputDto { StoryId = 10, FocusInteractionType = "7" }] }));
        Assert.Equal("Giai đoạn hoặc tương tác trọng tâm không hợp lệ: 10.", notAType.Message);

        var outside = await Assert.ThrowsAsync<BadRequestException>(() => _sut.SetItemsAsync(Moderator, 1,
            new SetRoadmapItemsRequestDto
                { Items = [new RoadmapItemInputDto { StoryId = 10, FocusInteractionType = "TrueFalse" }] }));
        Assert.Equal("Tương tác trọng tâm không thuộc kỹ năng của bộ: 10.", outside.Message);
        Assert.Empty(_h.RoadmapItems);
    }

    [Fact]
    public async Task ListCandidatesAsync_WithTargetAge_ReturnsReadyTypesAndFiltersByType()
    {
        _h.AddReadyInteraction(10, ListeningInteractionType.InferenceQuestion, 8);
        _h.AddReadyInteraction(11, ListeningInteractionType.SceneTitle, 8);
        _h.AddReadyInteraction(11, ListeningInteractionType.CauseEffect, 7);

        var all = await _sut.ListCandidatesAsync(Moderator, new CandidateQueryDto { TargetAge = 8 });
        Assert.Equal(["InferenceQuestion"], all.Items.Single(candidate => candidate.StoryId == 10).ReadyInteractionTypes);
        Assert.Equal(["SceneTitle"], all.Items.Single(candidate => candidate.StoryId == 11).ReadyInteractionTypes);
        Assert.DoesNotContain(all.Items, candidate => candidate.StoryId == 12);

        var filtered = await _sut.ListCandidatesAsync(Moderator,
            new CandidateQueryDto { TargetAge = 8, InteractionType = "SceneTitle" });
        Assert.Equal([11], filtered.Items.Select(candidate => candidate.StoryId));
        Assert.Equal(1, filtered.TotalCount);
    }

    [Fact]
    public async Task ListCandidatesAsync_InvalidAgeOrType_Returns400()
    {
        await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.ListCandidatesAsync(Moderator, new CandidateQueryDto { TargetAge = 12 }));
        var needsAge = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.ListCandidatesAsync(Moderator, new CandidateQueryDto { InteractionType = "SceneTitle" }));
        Assert.Equal("Phải chọn tuổi mục tiêu để lọc theo loại tương tác.", needsAge.Message);
        var badType = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.ListCandidatesAsync(Moderator, new CandidateQueryDto { TargetAge = 8, InteractionType = "Nope" }));
        Assert.Equal("Loại tương tác không hợp lệ.", badType.Message);
    }

    [Fact]
    public async Task SubmitAsync_StoryWithoutReadyFocusInteraction_IsBlockedWithTheStoryIds()
    {
        _h.AddSkillReadyRoadmap(1, RoadmapTemplateStatus.Draft, Moderator);
        _h.Interactions.RemoveAll(x => x.StoryVersionId == 13);

        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _sut.SubmitAsync(Moderator, 1));

        Assert.Contains("Truyện không có tương tác của kỹ năng “Trình tự” cho bé 7 tuổi: “Truyện 13”.", ex.Message);
    }

    [Fact]
    public async Task GetAsync_SkillReadyRoadmap_CanSubmitDespiteEvidenceWarning()
    {
        _h.AddSkillReadyRoadmap(1, RoadmapTemplateStatus.Draft, Moderator);

        var dto = await _sut.GetAsync(Moderator, 1);

        Assert.True(dto.CanSubmit);
        Assert.Contains(dto.Checks, check => check.Code == "enough_evidence" && check.IsWarning && !check.Passed);
    }

    [Fact]
    public void Controller_IsRestrictedToStaffAndWriteEndpointsRequireTemplateAuthors()
    {
        var authorize = typeof(RoadmapTemplateController).GetCustomAttribute<AuthorizeAttribute>();
        var methods = typeof(RoadmapTemplateController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .OrderBy(method => method.Name).ToArray();

        Assert.NotNull(authorize);
        Assert.Equal("Moderator,Administrator", authorize!.GrantedRoles());
        Assert.Equal(new[]
        {
            "Archive", "Clone", "Create", "Get", "GetSkills", "List", "ListCandidates", "SetItems", "Submit",
            "Update",
            "Withdraw"
        }, methods.Select(method => method.Name));
        Assert.All(methods.Where(method => method.Name is
                "Archive" or "Clone" or "Create" or "SetItems" or "Submit" or "Update" or "Withdraw"),
            // Administrator giữ quyền soạn nhưng service chỉ cho ghi khi không còn Moderator (NoActiveModerator).
            method => Assert.Equal("Moderator,Administrator",
                method.GetCustomAttribute<AuthorizeAttribute>()?.GrantedRoles()));
    }
}
