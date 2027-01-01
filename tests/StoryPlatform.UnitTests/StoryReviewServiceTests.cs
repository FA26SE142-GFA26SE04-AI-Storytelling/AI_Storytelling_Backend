using System.Linq.Expressions;
using Moq;
using System.Text.Json;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ContentGeneration.Quality;
using StoryPlatform.Application.Features.StoryReview.DTOs;
using StoryPlatform.Application.Features.StoryReview.Interfaces;
using StoryPlatform.Application.Features.StoryReview.Services;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Contracts.AI.Responses;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

// Type aliases to avoid ambiguity with AI.Contracts models
using AppVocabularyItemDto = StoryPlatform.Application.Features.StoryReview.DTOs.VocabularyItemDto;
using AppQuizItemDto = StoryPlatform.Application.Features.StoryReview.DTOs.QuizItemDto;

namespace StoryPlatform.UnitTests;

public sealed class StoryReviewServiceTests
{
    [Theory]
    [InlineData("valid")]
    [InlineData("other-story")]
    [InlineData("old-version")]
    [InlineData("old-revision")]
    public async Task AI_review_validates_assistance_provenance_before_creating_version(string scenario)
    {
        var store = SeedContentReview(); var story = store.Items<Story>().Single();
        story.Scope = StoryScope.Parent; story.Language = "vi"; story.AgeBand = "6-8";
        store.Seed(new ChildProfile { Id = 1, OwnerUserId = 1, Status = ChildProfileStatus.Active, Language = "vi", AgeBand = AgeBand.Age_6_8 });
        store.Seed(new SafetyPolicy { Id = 1, ChildProfileId = 1, MaxStoryLength = 2000, ConsentRecorded = true,
            ConsentRecordedAt = DateTime.UtcNow, ConsentPolicyVersion = StoryPlatform.Application.Features.ChildProfiles.Safety.ConsentPolicy.CurrentVersion });
        var policy = new StoryPlatform.Application.Features.ParentAuthoring.ParentAssistanceAccessPolicy(store,
            new StoryPlatform.Application.Features.ChildProfiles.Profiles.Services.ChildProfileAccessGuard(store));
        var snapshot = await policy.CaptureContextAsync(story, default);
        var token = story.AuthoringRevisionToken;
        store.Seed(new StoryAssistanceTask { Id = 5, OwnerUserId = 1, StoryId = scenario == "other-story" ? 99 : 1,
            SourceVersionId = scenario == "old-version" ? 99 : 1, SourceRevisionToken = scenario == "old-revision" ? "old" : token,
            AudienceRevision = story.AudienceRevision, SnapshotHash = "snapshot", ContextJson =
            StoryPlatform.Application.Features.CreatorAssistance.Services.AssistanceContextStorage.Store(new(), snapshot) });
        store.Seed(new StoryAssistanceStep { Id = 8, TaskId = 5, Kind = "Trial", Status = "Succeeded", OutputJson = "{}", Provider = "fixture" });
        var service = Service(store);
        Assert.Equal(token, (await service.GetReviewPackageAsync(1, 1)).AssistanceRevisionToken);
        var request = new UpdateStoryRequestDto { VersionId = 1, Title = "Mi và mẹ", Content = "Mi rủ mẹ cùng sửa hộp.", Lesson = "Hợp tác",
            AssistanceReferences = [new(5, 8, "TrialUsed")] };
        if (scenario != "valid")
        {
            var error = await Assert.ThrowsAsync<StoryPlatform.Application.Features.CreatorAssistance.AssistanceException>(()=>service.UpdateStoryAsync(1, 1, request));
            Assert.Equal(scenario == "other-story" ? "INVALID_ASSISTANCE_REFERENCES" : "EDITOR_CONTEXT_STALE", error.Code);
            Assert.Single(store.Items<StoryVersion>()); Assert.Equal(token, story.AuthoringRevisionToken);
            return;
        }
        await service.UpdateStoryAsync(1, 1, request);
        Assert.Equal(2, store.Items<StoryVersion>().Count);
        Assert.NotEqual(token, story.AuthoringRevisionToken);
        Assert.Contains("TrialUsed", store.Items<StoryVersion>().Single(v=>v.IsCurrent).AuthoringMetadata.AssistanceProvenanceJson);
        Assert.Null(store.Items<StoryVersion>().Single(v=>!v.IsCurrent).AuthoringMetadata.AssistanceProvenanceJson);
    }
    [Theory]
    [InlineData(99, true)]
    [InlineData(20, false)]
    public async Task Creator_EditsRecheckSafetyAndPreserveVersionHistory(int score, bool accepted)
    {
        var store = SeedContentReviewWithAllArtifacts();
        store.Items<UserAccount>().Single().Role = UserRole.ContentCreator;
        var story = store.Items<Story>().Single();
        var request = new StoryGenerationRequest
        {
            Id = 1,
            StoryId = 1,
            Status = GenerationInputStatus.InputAccepted,
            ContextSnapshotJson = JsonSerializer.Serialize(new StoryPlatform.Application.Features.AIStoryInput.Models.AIStoryInputContextSnapshot(
                1, "6-8", 2, "level_2", "vi", 1000, "always_manual", [], [], [], [], SafetyScoreThreshold: 90m),
                new JsonSerializerOptions(JsonSerializerDefaults.Web))
        };
        CreatorGenerationTestContext.Configure(story, request);
        store.Seed(request);
        var ai = new Moq.Mock<IAIStoryGenerationClient>(Moq.MockBehavior.Strict);
        ai.Setup(x => x.EvaluateContentSafetyAsync(Moq.It.IsAny<EvaluateContentSafetyRequest>(), Moq.It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EvaluateContentSafetyResponse { IsAllowed = true, SafetyScore = score });
        var service = Service(store, ai.Object);
        var before = store.Items<StoryVersion>().Single();
        var update = new UpdateStoryRequestDto
        {
            VersionId = before.Id,
            Title = before.Title,
            Content = "Lan gặp Minh trong rừng. Hai bạn cùng đọc sách.",
            Lesson = before.Lesson!
        };
        if (!accepted)
        {
            await Assert.ThrowsAsync<BadRequestException>(() => service.UpdateStoryAsync(1, 1, update));
            Assert.Single(store.Items<StoryVersion>());
            Assert.True(before.IsCurrent);
        }
        else
        {
            await service.UpdateStoryAsync(1, 1, update);
            Assert.Equal(2, store.Items<StoryVersion>().Count);
            Assert.False(before.IsCurrent);
            Assert.Equal((decimal)score, store.Items<StoryVersion>().Single(x => x.IsCurrent).SafetyScore);
            story.Status = StoryStatus.Ready;
            await Assert.ThrowsAsync<ConflictException>(() => service.UpdateStoryAsync(1, 1, update));
        }
    }

    [Fact]
    public async Task Creator_ConfirmsVersionIntoMediaQueueButCannotApproveOrPublish()
    {
        var store = SeedContentReviewWithAllArtifacts();
        store.Items<UserAccount>().Single().Role = UserRole.ContentCreator;
        var story = store.Items<Story>().Single();
        story.Scope = StoryScope.Creator; story.ChildProfileId = null;
        var context = new StoryPlatform.Application.Features.AIStoryInput.Models.AIStoryInputContextSnapshot(
            null, "6-8", 2, "level_2", "vi", 1000, "always_manual", [], [], [], [],
            SafetyScoreThreshold: 90m, AudienceScope: "Creator", CreatorUserId: 1);
        store.Seed(new StoryGenerationRequest
        {
            Id = 1,
            StoryId = 1,
            SubmittedByUserId = 1,
            Status = GenerationInputStatus.InputAccepted,
            ContextSnapshotJson = JsonSerializer.Serialize(context,
                new JsonSerializerOptions(JsonSerializerDefaults.Web))
        });
        store.Items<StoryVersion>().Single().SafetyScore = 99m;
        var service = Service(store);
        await Assert.ThrowsAsync<NotFoundException>(() => service.GetReviewPackageAsync(99, 1));
        await Assert.ThrowsAsync<NotFoundException>(() => service.GetVocabularyForReviewAsync(99, 1));
        Assert.Null(await service.EvaluateAndApplyAutoPublishAsync(1));
        await Assert.ThrowsAsync<ForbiddenException>(() => service.ApproveAsync(1, 1));
        await Assert.ThrowsAsync<NotFoundException>(() => service.ConfirmCreatorContentAsync(99, 1,
            new ConfirmCreatorContentRequestDto { VersionId = store.Items<StoryVersion>().Single().Id }));
        await Assert.ThrowsAsync<ConflictException>(() => service.ConfirmCreatorContentAsync(1, 1,
            new ConfirmCreatorContentRequestDto { VersionId = 999 }));
        Assert.Empty(store.Items<StoryGenerationJob>());
        var version = store.Items<StoryVersion>().Single();
        var reviewStatus = version.Moderation.ReviewStatus;
        var validation = await service.ValidateAsync(1, 1);
        Assert.False(validation.CanApprove);
        Assert.True(validation.CanConfirmContent);
        var package = await service.GetReviewPackageAsync(1, 1);
        Assert.False(package.CanApprove);
        Assert.True(package.CanConfirmContent);
        // A previous release's completed media job must not block this version's new media package.
        store.Seed(new StoryGenerationJob
        {
            Id = 99,
            StoryId = 1,
            StoryVersionId = 999,
            Operation = GenerationJobOperation.GenerateMediaPackage,
            Status = GenerationJobStatus.Completed
        });
        var result = await service.ConfirmCreatorContentAsync(1, 1,
            new ConfirmCreatorContentRequestDto { VersionId = version.Id });
        Assert.Equal(version.Id, result.VersionId);
        Assert.Equal("MediaProcessing", result.Status);
        Assert.Equal(StoryStatus.MediaProcessing, story.Status);
        Assert.Equal(reviewStatus, version.Moderation.ReviewStatus);
        Assert.False(story.IsPublished);
        await Assert.ThrowsAsync<ConflictException>(() => service.ConfirmCreatorContentAsync(1, 1,
            new ConfirmCreatorContentRequestDto { VersionId = version.Id }));
        var job = Assert.Single(store.Items<StoryGenerationJob>(), x => x.StoryVersionId == version.Id);
        Assert.Equal(GenerationJobOperation.GenerateMediaPackage, job.Operation);
        Assert.Equal(version.Id, job.StoryVersionId);
        Assert.Equal(version.Id, job.BaseStoryVersionId);
        Assert.False((await service.ValidateAsync(1, 1)).CanConfirmContent);
    }

    [Fact]
    public async Task Parent_CannotUseCreatorContentConfirmation()
    {
        var store = SeedContentReviewWithAllArtifacts();
        await Assert.ThrowsAsync<ForbiddenException>(() => Service(store).ConfirmCreatorContentAsync(1, 1,
            new ConfirmCreatorContentRequestDto { VersionId = store.Items<StoryVersion>().Single().Id }));
        Assert.Empty(store.Items<StoryGenerationJob>());
        Assert.Equal(StoryStatus.ContentReview, store.Items<Story>().Single().Status);
    }

    #region Get Review Package Tests

    [Fact]
    public async Task GetReviewPackage_ReturnsCorrectPackage()
    {
        var unitOfWork = SeedContentReview();
        var service = Service(unitOfWork);

        var result = await service.GetReviewPackageAsync(1, 1);

        Assert.Equal(1, result.StoryId);
        Assert.Equal(StoryStatus.ContentReview.ToString(), result.StoryStatus);
        Assert.True(result.CanEdit);
        Assert.True(result.CanApprove);
    }

    [Fact]
    public async Task GetReviewPackage_ThrowsNotFound_WhenStoryNotExists()
    {
        var unitOfWork = SeedContentReview();
        var service = Service(unitOfWork);

        await Assert.ThrowsAsync<NotFoundException>(() => service.GetReviewPackageAsync(1, 999));
    }

    #endregion

    #region Story Review Tests

    [Fact]
    public async Task UpdateStory_RecalculatesVietnameseReadabilityAndReturnsMetrics()
    {
        var unitOfWork = SeedContentReview();
        var oldVersion = unitOfWork.Items<StoryVersion>().Single();
        oldVersion.ReadabilityFkgl = 99m;
        oldVersion.ReadabilityFre = 1m;
        const string updatedContent = "Lan gặp Minh trong rừng. Hai bạn cùng đọc sách và giúp đỡ nhau.";

        var result = await Service(unitOfWork).UpdateStoryAsync(1, 1, new UpdateStoryRequestDto
        {
            VersionId = oldVersion.Id,
            Title = oldVersion.Title,
            Content = updatedContent,
            Lesson = oldVersion.Lesson!
        });

        var expected = ReadabilityCalculator.Calculate(updatedContent, "vi");
        var current = unitOfWork.Items<StoryVersion>().Single(version => version.IsCurrent);
        Assert.Equal("VI_READABILITY_V1", result.ReadabilityAlgorithm);
        Assert.Equal(expected.Fkgl, current.ReadabilityFkgl);
        Assert.Equal(expected.Fre, current.ReadabilityFre);
        Assert.Equal(current.ReadabilityFkgl, result.ReadabilityFkgl);
        Assert.Equal(current.ReadabilityFre, result.ReadabilityFre);
        Assert.NotEqual(99m, current.ReadabilityFkgl);
        Assert.NotEqual(1m, current.ReadabilityFre);
    }

    [Fact]
    public async Task Update_story_links_the_new_version_to_the_edited_one()
    {
        var store = SeedContentReview();
        var edited = store.Items<StoryVersion>().Single();

        await Service(store).UpdateStoryAsync(1, 1, new UpdateStoryRequestDto
        {
            VersionId = edited.Id, Title = "Tên mới", Content = edited.Content!, Lesson = edited.Lesson!
        });

        // Bước media lần theo liên kết này để giữ lại tranh, giọng đọc của bản trước.
        Assert.Equal(edited.Id, store.Items<StoryVersion>().Single(x => x.IsCurrent).BaseVersionId);
    }

    [Fact]
    public async Task Update_story_limits_the_title_to_200_characters()
    {
        var store = SeedContentReview();
        UpdateStoryRequestDto Edit(int length) => new()
        {
            VersionId = 1, Title = $" {new string('a', length)} ", Content = "Cáo nhỏ chia bánh cho Thỏ.", Lesson = "Biết chia sẻ"
        };

        var error = await Assert.ThrowsAsync<BadRequestException>(() => Service(store).UpdateStoryAsync(1, 1, Edit(201)));
        Assert.Equal("Tiêu đề truyện tối đa 200 ký tự.", error.Message);
        Assert.Single(store.Items<StoryVersion>());

        await Service(store).UpdateStoryAsync(1, 1, Edit(200));
        Assert.Equal(200, store.Items<StoryVersion>().Single(v => v.IsCurrent).Title.Length);
    }

    // ---------- Lời nhắn cho bé ----------

    private static UpdateStoryRequestDto MessageEdit(string? message) => new()
    {
        VersionId = 1, Title = "Cáo nhỏ tốt bụng", Content = "Cáo nhỏ chia bánh cho Thỏ.", Lesson = "Biết chia sẻ", LessonMessage = message
    };

    [Theory]
    [InlineData("Lời cũ.", null, "Lời cũ.")] // client cũ không gửi: giữ nguyên
    [InlineData("Lời cũ.", "  Cáo nhỏ đã chia bánh. ", "Cáo nhỏ đã chia bánh.")]
    [InlineData("", "Cáo nhỏ đã chia bánh.", "Cáo nhỏ đã chia bánh.")]
    [InlineData(null, "", null)] // truyện vốn không có lời nhắn
    [InlineData(null, "Cáo nhỏ đã chia bánh.", "Cáo nhỏ đã chia bánh.")] // truyện cũ được viết thêm
    public async Task Update_story_saves_and_safety_checks_the_lesson_message(string? saved, string? sent, string? expected)
    {
        var store = SeedContentReview();
        store.Items<StoryVersion>().Single().LessonMessage = saved;
        store.Seed(new SafetyPolicy { Id = 1, ChildProfileId = 1, SafetyScoreThreshold = 80m });
        EvaluateContentSafetyRequest? scanned = null;
        var ai = new Moq.Mock<IAIStoryGenerationClient>(Moq.MockBehavior.Strict);
        ai.Setup(x => x.EvaluateContentSafetyAsync(Moq.It.IsAny<EvaluateContentSafetyRequest>(), Moq.It.IsAny<CancellationToken>()))
            .Callback<EvaluateContentSafetyRequest, CancellationToken>((request, _) => scanned = request)
            .ReturnsAsync(new EvaluateContentSafetyResponse { IsAllowed = true, SafetyScore = 100 });
        var service = Service(store, ai.Object);

        var result = await service.UpdateStoryAsync(1, 1, MessageEdit(sent));

        Assert.Equal(expected, result.LessonMessage);
        Assert.Equal(expected, store.Items<StoryVersion>().Single(v => v.IsCurrent).LessonMessage);
        Assert.Equal(expected, scanned!.Story.LessonMessage);
        Assert.Equal(expected, (await service.GetReviewPackageAsync(1, 1)).LessonMessage);
    }

    [Theory]
    [InlineData("  ", "đang trống")]
    [InlineData(null, "tối đa 600")]
    public async Task Update_story_rejects_a_blank_or_too_long_lesson_message(string? sent, string expected)
    {
        var store = SeedContentReview();
        store.Items<StoryVersion>().Single().LessonMessage = "Lời cũ.";

        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            Service(store).UpdateStoryAsync(1, 1, MessageEdit(sent ?? new string('a', StoryVersion.LessonMessageMaxLength + 1))));

        Assert.Contains(expected, error.Message);
        Assert.Single(store.Items<StoryVersion>());
    }

    [Theory]
    [InlineData("Mô tả cũ.", null, "Mô tả cũ.")] // client cũ không gửi: giữ nguyên
    [InlineData("Mô tả cũ.", "  Cáo nhỏ\nchia bánh. ", "Cáo nhỏ chia bánh.")]
    [InlineData(null, "Cáo nhỏ chia bánh.", "Cáo nhỏ chia bánh.")]
    [InlineData(null, " ", null)] // truyện vốn không có mô tả
    public async Task Update_story_saves_and_safety_checks_the_description(string? saved, string? sent, string? expected)
    {
        var store = SeedContentReview();
        store.Items<Story>().Single().Description = saved;
        store.Seed(new SafetyPolicy { Id = 1, ChildProfileId = 1, SafetyScoreThreshold = 80m });
        EvaluateContentSafetyRequest? scanned = null;
        var ai = new Moq.Mock<IAIStoryGenerationClient>(Moq.MockBehavior.Strict);
        ai.Setup(x => x.EvaluateContentSafetyAsync(Moq.It.IsAny<EvaluateContentSafetyRequest>(), Moq.It.IsAny<CancellationToken>()))
            .Callback<EvaluateContentSafetyRequest, CancellationToken>((request, _) => scanned = request)
            .ReturnsAsync(new EvaluateContentSafetyResponse { IsAllowed = true, SafetyScore = 100 });
        var service = Service(store, ai.Object);

        var result = await service.UpdateStoryAsync(1, 1, MessageEdit(null) with { Description = sent });

        Assert.Equal(expected, result.Description);
        Assert.Equal(expected, store.Items<Story>().Single().Description);
        Assert.Equal(expected, scanned!.Story.Description);
        Assert.Equal(expected, (await service.GetStoryForReviewAsync(1, 1)).Description);
    }

    [Theory]
    [InlineData("  ", "đang trống")]
    [InlineData(null, "tối đa 1000")]
    public async Task Update_story_rejects_a_blank_or_too_long_description(string? sent, string expected)
    {
        var store = SeedContentReview();
        store.Items<Story>().Single().Description = "Mô tả cũ.";

        var error = await Assert.ThrowsAsync<BadRequestException>(() => Service(store).UpdateStoryAsync(1, 1,
            MessageEdit(null) with { Description = sent ?? new string('a', Story.DescriptionMaxLength + 1) }));

        Assert.Contains(expected, error.Message);
        Assert.Equal("Mô tả cũ.", store.Items<Story>().Single().Description);
        Assert.Single(store.Items<StoryVersion>());
    }

    [Fact]
    public async Task Blocked_topic_in_the_description_stops_approval()
    {
        var store = SeedContentReviewWithAllArtifacts();
        store.Seed(new SafetyPolicy { Id = 1, ChildProfileId = 1 });
        store.Seed(new ContentCategory { Id = 1, Code = "VIOLENCE", DisplayName = "bạo lực", IsActive = true });
        store.Seed(new SafetyPolicyCategory { Id = 1, SafetyPolicyId = 1, ContentCategoryId = 1, Rule = PolicyRule.Blocked });
        store.Items<Story>().Single().Description = "Cáo nhỏ chia bánh.";
        Assert.True((await Service(store).ValidateAsync(1, 1)).CanApprove);

        store.Items<Story>().Single().Description = "Cáo nhỏ dùng bạo lực.";
        Assert.False((await Service(store).ValidateAsync(1, 1)).CanApprove);
    }

    [Fact]
    public async Task Blocked_topic_in_the_lesson_message_stops_approval()
    {
        var store = SeedContentReviewWithAllArtifacts();
        store.Seed(new SafetyPolicy { Id = 1, ChildProfileId = 1 });
        store.Seed(new ContentCategory { Id = 1, Code = "VIOLENCE", DisplayName = "bạo lực", IsActive = true });
        store.Seed(new SafetyPolicyCategory { Id = 1, SafetyPolicyId = 1, ContentCategoryId = 1, Rule = PolicyRule.Blocked });
        store.Items<StoryVersion>().Single().LessonMessage = "Cáo nhỏ đã chia bánh.";
        Assert.True((await Service(store).ValidateAsync(1, 1)).CanApprove);

        store.Items<StoryVersion>().Single().LessonMessage = "Cáo nhỏ đã dùng bạo lực.";
        Assert.False((await Service(store).ValidateAsync(1, 1)).CanApprove);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("Cáo nhỏ đã chia bánh.", true)]
    [InlineData("", false)] // truyện AI thiếu lời nhắn: phải viết trước khi duyệt
    public async Task Missing_lesson_message_blocks_approval_only_for_stories_that_need_one(string? message, bool approvable)
    {
        var store = SeedContentReviewWithAllArtifacts();
        store.Items<StoryVersion>().Single().LessonMessage = message;

        var result = await Service(store).ValidateAsync(1, 1);

        Assert.Equal(approvable, result.CanApprove);
        Assert.Equal(message is not null, result.Checks.Any(c => c.Name == "lesson_message"));
    }

    [Fact]
    public async Task Parent_ManualEdit_StoresSafetyScore_SoThresholdCheckCanPass()
    {
        var store = SeedContentReview();
        store.Seed(new SafetyPolicy { Id = 1, ChildProfileId = 1, SafetyScoreThreshold = 80m });
        var ai = new Moq.Mock<IAIStoryGenerationClient>(Moq.MockBehavior.Strict);
        ai.Setup(x => x.EvaluateContentSafetyAsync(Moq.It.IsAny<EvaluateContentSafetyRequest>(), Moq.It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EvaluateContentSafetyResponse { IsAllowed = true, SafetyScore = 95 });
        var service = Service(store, ai.Object);
        var before = store.Items<StoryVersion>().Single();

        await service.UpdateStoryAsync(1, 1, new UpdateStoryRequestDto
        {
            VersionId = before.Id,
            Title = before.Title,
            Content = "Lan gặp Minh trong rừng. Hai bạn cùng đọc sách.",
            Lesson = before.Lesson!
        });

        var current = store.Items<StoryVersion>().Single(v => v.IsCurrent);
        Assert.Equal(95m, current.SafetyScore);
        var validation = await service.ValidateAsync(1, 1);
        Assert.DoesNotContain(validation.Issues, issue => issue.Contains("Điểm an toàn"));
    }

    [Fact]
    public async Task Parent_ManualEdit_WithoutThreshold_DoesNotCallSafetyProvider()
    {
        var store = SeedContentReview();
        store.Seed(new SafetyPolicy { Id = 1, ChildProfileId = 1, SafetyScoreThreshold = null });
        var ai = new Moq.Mock<IAIStoryGenerationClient>(Moq.MockBehavior.Strict);
        var before = store.Items<StoryVersion>().Single();

        await Service(store, ai.Object).UpdateStoryAsync(1, 1, new UpdateStoryRequestDto
        {
            VersionId = before.Id, Title = before.Title, Content = "Nội dung mới", Lesson = before.Lesson!
        });

        Assert.Null(store.Items<StoryVersion>().Single(v => v.IsCurrent).SafetyScore);
    }

    [Fact]
    public async Task Parent_ApplyStoryProposal_SyncsStoryHeaderAndReadability()
    {
        var unitOfWork = SeedContentReview();
        var cache = new InMemoryProposalCache();
        var reviewService = new StoryReviewService(unitOfWork, new FakeAIClient(), cache, assistance: new FakeAssistanceClient());
        var created = await reviewService.CreateProposalAsync(1, 1, new PartialEditRequestDto
        {
            VersionId = 1,
            Selection = new TextSelectionDto { Start = 0, EndExclusive = 3, Text = "Đây" },
            Instruction = "Make simpler"
        });

        await new ProposalService(cache, unitOfWork).ApplyProposalAsync(1, 1, created.ProposalId);

        var version = unitOfWork.Items<StoryVersion>().Single();
        var story = unitOfWork.Items<Story>().Single();
        Assert.Equal(version.Content, story.Content);
        var expected = ReadabilityCalculator.Calculate(version.Content!, "vi");
        Assert.Equal(expected.Fkgl, version.ReadabilityFkgl);
        Assert.Equal(expected.Fre, version.ReadabilityFre);
    }

    [Fact]
    public async Task Edit_keeps_learning_items_and_flags_only_those_touching_the_edited_passage()
    {
        const string before = "Mít đi học sớm.\n\nNa tưới cây trong vườn.\n\nCuối ngày hai bạn chia bánh.";
        const string after = "Mít dậy thật sớm rồi đi học.\n\nNa tưới cây trong vườn.\n\nCuối ngày hai bạn chia kẹo.";
        var store = SeedContentReview();
        store.Items<StoryVersion>().Single().Content = before;
        int At(string quote) => before.IndexOf(quote, StringComparison.Ordinal);
        const string garden = "Na tưới cây trong vườn.", cake = "Cuối ngày hai bạn chia bánh.";
        store.Seed(new StoryVocabulary { Id = 1, StoryVersionId = 1, Term = "vườn", Definition = "Nơi trồng cây",
            SourceQuote = garden, SourceStart = At(garden), SourceEnd = At(garden) + garden.Length });
        store.Seed(new StoryVocabulary { Id = 2, StoryVersionId = 1, Term = "bánh", Definition = "Món ăn",
            SourceQuote = cake, SourceStart = At(cake), SourceEnd = At(cake) + cake.Length });
        store.Seed(new QuizItem { Id = 1, StoryVersionId = 1, Type = QuizType.ShortAnswer, Question = "Na làm gì?", CorrectAnswer = "Tưới cây",
            SourceQuote = garden, SourceStart = At(garden), SourceEnd = At(garden) + garden.Length });
        var anchor = At(garden) + garden.Length;
        store.Seed(new ListeningInteraction { Id = 1, StoryVersionId = 1, Type = ListeningInteractionType.RolePlay, StorySceneId = 7,
            AnchorOffset = anchor, SourceQuote = garden, SourceStart = At(garden), SourceEnd = anchor });
        store.Seed(new ListeningInteractionOption { Id = 1, ListeningInteractionId = 1, Text = "Tưới cây",
            SourceQuote = garden, SourceStart = At(garden), SourceEnd = anchor });
        var service = Service(store);

        await service.UpdateStoryAsync(1, 1, new UpdateStoryRequestDto { VersionId = 1, Title = "Mít và Na", Content = after, Lesson = "Chia sẻ" });

        var current = store.Items<StoryVersion>().Single(v => v.IsCurrent);
        var shift = after.IndexOf(garden, StringComparison.Ordinal) - At(garden);
        // Mục không dính tới chỗ sửa được giữ và dời đúng vị trí; mục dính tới chỗ sửa bị đánh dấu cần xem lại.
        var vocabulary = await service.GetVocabularyForReviewAsync(1, 1);
        Assert.Equal(current.Id, vocabulary.VersionId);
        Assert.False(vocabulary.Items.Single(v => v.Term == "vườn").NeedsReview);
        Assert.Equal(At(garden) + shift, vocabulary.Items.Single(v => v.Term == "vườn").SourceStart);
        Assert.True(vocabulary.Items.Single(v => v.Term == "bánh").NeedsReview);
        var quiz = store.Items<QuizItem>().Single(q => q.StoryVersionId == current.Id);
        Assert.Equal(At(garden) + shift, quiz.SourceStart);
        var listening = store.Items<ListeningInteraction>().Single(x => x.StoryVersionId == current.Id);
        Assert.Equal(anchor + shift, listening.AnchorOffset);
        Assert.Null(listening.StorySceneId);
        Assert.Equal(At(garden) + shift, store.Items<ListeningInteractionOption>().Single(o => o.ListeningInteractionId == listening.Id).SourceStart);
        // Bản cũ giữ nguyên học liệu của nó (audit trail).
        Assert.Equal(2, store.Items<StoryVocabulary>().Count(v => v.StoryVersionId == 1));

        var validation = await service.ValidateAsync(1, 1);
        Assert.Contains(validation.Issues, issue => issue.StartsWith("1 mục từ vựng/câu hỏi cần xem lại"));
    }

    [Fact]
    public async Task Vocabulary_quote_can_be_replaced_with_another_story_sentence_and_other_terms_stay()
    {
        const string content = "Bông bay lơ lửng trên bầu trời xanh. Gió nhẹ đưa Bông đi.";
        const string breeze = "Gió nhẹ đưa Bông đi.", sky = "Bông bay lơ lửng trên bầu trời xanh.";
        var store = SeedContentReview();
        store.Items<StoryVersion>().Single().Content = content;
        store.Seed(new StoryVocabulary { Id = 1, StoryVersionId = 1, Term = "lơ lửng", Definition = "Trôi nhẹ", SourceQuote = "Bông bay lơ lửng trên bầu trời xanh biếc." });
        store.Seed(new StoryVocabulary { Id = 2, StoryVersionId = 1, Term = "gió nhẹ", Definition = "Gió thổi êm",
            SourceQuote = breeze, SourceStart = content.IndexOf(breeze, StringComparison.Ordinal), SourceEnd = content.Length });
        var service = Service(store);
        var items = (await service.GetVocabularyForReviewAsync(1, 1)).Items;
        Assert.Equal(1, Assert.Single(items, v => v.NeedsReview).Id);
        Task<VocabularyReviewDto> Save(string quote) => service.UpdateVocabularyAsync(1, 1, new UpdateVocabularyRequestDto { VersionId = 1, Items =
            [new() { Id = 1, Term = "lơ lửng", Definition = "Trôi nhẹ", SourceQuote = quote, Reviewed = true }, items.Single(v => v.Id == 2)] });

        await Assert.ThrowsAsync<BadRequestException>(() => Save("Bông lơ lửng trên núi."));
        await Assert.ThrowsAsync<BadRequestException>(() => Save(breeze));
        var saved = await Save(sky);

        Assert.DoesNotContain(saved.Items, v => v.NeedsReview);
        Assert.Equal(sky, saved.Items.Single(v => v.Id == 1).SourceQuote);
        var kept = saved.Items.Single(v => v.Id == 2);
        Assert.Equal(("gió nhẹ", "Gió thổi êm", breeze), (kept.Term, kept.Definition, kept.SourceQuote));
    }

    [Fact]
    public async Task Outdated_learning_items_block_approval_until_each_one_is_reviewed()
    {
        var store = SeedContentReviewWithAllArtifacts();
        foreach (var q in store.Items<QuizItem>())
            (q.SourceQuote, q.SourceStart, q.SourceEnd) = ("Câu đã bị sửa khỏi truyện.", 0, 26);
        var service = Service(store);
        Assert.False((await service.ValidateAsync(1, 1)).CanApprove);

        // Form gửi cả danh sách: sửa câu 1, xác nhận câu 2 vẫn đúng, chưa xem câu 3.
        var items = (await service.GetQuizForReviewAsync(1, 1)).Items;
        Assert.All(items, q => Assert.True(q.NeedsReview));
        var saved = await service.UpdateQuizAsync(1, 1, new UpdateQuizRequestDto { VersionId = 1, Items =
            [.. items.Select(q => q.Id switch { 1 => q with { Question = "Câu 1 đã sửa?" }, 2 => q with { Reviewed = true }, _ => q })] });

        Assert.Equal(3, Assert.Single(saved.Items, q => q.NeedsReview).Id);
        Assert.False((await service.ValidateAsync(1, 1)).CanApprove);

        await service.UpdateQuizAsync(1, 1, new UpdateQuizRequestDto { VersionId = 1, Items = [.. saved.Items.Select(q => q with { Reviewed = q.NeedsReview })] });
        Assert.True((await service.ValidateAsync(1, 1)).CanApprove);
    }

    [Fact]
    public async Task Saving_vocabulary_keeps_the_flag_of_untouched_items()
    {
        var store = SeedContentReviewWithVocabulary();
        foreach (var v in store.Items<StoryVocabulary>())
            (v.SourceQuote, v.SourceStart, v.SourceEnd) = ("Câu đã bị sửa khỏi truyện.", 0, 26);
        var service = Service(store);
        var items = (await service.GetVocabularyForReviewAsync(1, 1)).Items;

        var saved = await service.UpdateVocabularyAsync(1, 1, new UpdateVocabularyRequestDto { VersionId = 1,
            Items = [.. items.Select(v => v.Id == 1 ? v with { Definition = "Nơi nhiều cây cao" } : v)] });

        Assert.Equal([2, 3], saved.Items.Where(v => v.NeedsReview).Select(v => v.Id!.Value).Order());
    }

    [Theory]
    [InlineData("Doan mot.\n\nDoan hai.", "Doan mot. Them cau.\n\nDoan hai.", 11, 21)]
    [InlineData("Doan mot.", "Doan mot. Them cau.", 9, 19)]
    [InlineData("Doan mot.", "Doan mot.\n\nDoan hai.", 9, 11)]
    public async Task Appending_text_after_an_anchored_paragraph_moves_the_anchor_to_a_paragraph_end(string before, string after, int anchor, int expected)
    {
        var store = SeedContentReview();
        store.Items<StoryVersion>().Single().Content = before;
        store.Seed(new ListeningInteraction { Id = 1, StoryVersionId = 1, Type = ListeningInteractionType.RolePlay, AnchorOffset = anchor });

        await Service(store).UpdateStoryAsync(1, 1, new UpdateStoryRequestDto { VersionId = 1, Title = "Mít", Content = after, Lesson = "Chia sẻ" });

        var current = store.Items<StoryVersion>().Single(v => v.IsCurrent);
        Assert.Equal(expected, store.Items<ListeningInteraction>().Single(x => x.StoryVersionId == current.Id).AnchorOffset);
    }

    [Theory]
    [InlineData("{\"title\":\"Truyện nhập\",\"length\":300}", false)]
    [InlineData("{\"topic\":\"Đi học\",\"lesson\":\"Chăm chỉ\",\"characters\":[\"Cáo Nhỏ\"],\"setting\":\"Khu rừng\"}", true)]
    public async Task Partial_edit_sends_story_parameters_only_when_the_story_has_an_accepted_brief(string inputJson, bool expected)
    {
        var store = SeedContentReview();
        store.Seed(new StoryGenerationRequest { Id = 1, StoryId = 1, Status = GenerationInputStatus.InputAccepted, AcceptedInputJson = inputJson });
        var assistance = new FakeAssistanceClient();

        await Service(store, assistance: assistance).CreateProposalAsync(1, 1, SelectionEdit());

        Assert.Equal(expected ? ["Cáo Nhỏ", "Khu rừng"] : [], assistance.Last!.Constraints.Keep);
    }

    [Fact]
    public async Task Another_account_cannot_create_or_apply_a_proposal_on_a_parent_story()
    {
        var store = SeedContentReview();
        store.Seed(new UserAccount { Id = 2, Role = UserRole.User, Status = AccountStatus.Active });
        var original = store.Items<StoryVersion>().Single().Content;
        var cache = new InMemoryProposalCache();
        var service = Service(store, cache: cache);

        await Assert.ThrowsAsync<ForbiddenException>(() => service.CreateProposalAsync(2, 1, SelectionEdit()));
        var created = await service.CreateProposalAsync(1, 1, SelectionEdit());
        var foreign = await cache.CreateAsync((await cache.GetAsync(created.ProposalId))! with { RequestedByUserId = 2 });
        await Assert.ThrowsAsync<ForbiddenException>(() => new ProposalService(cache, store).ApplyProposalAsync(2, 1, foreign));

        Assert.Equal(original, store.Items<StoryVersion>().Single().Content);
    }

    [Fact]
    public async Task An_approved_parent_story_rejects_creating_and_applying_proposals()
    {
        var store = SeedContentReviewWithAllArtifacts();
        var original = store.Items<StoryVersion>().Single().Content;
        var cache = new InMemoryProposalCache();
        var service = Service(store, cache: cache);
        string[] pending = [(await service.CreateProposalAsync(1, 1, SelectionEdit())).ProposalId,
            (await service.CreateVocabularyProposalAsync(1, 1)).ProposalId, (await service.CreateQuizProposalAsync(1, 1)).ProposalId];
        store.Items<Story>().Single().Status = StoryStatus.Ready;

        await Assert.ThrowsAsync<ConflictException>(() => service.CreateProposalAsync(1, 1, SelectionEdit()));
        await Assert.ThrowsAsync<ConflictException>(() => service.CreateVocabularyProposalAsync(1, 1));
        await Assert.ThrowsAsync<ConflictException>(() => service.CreateQuizProposalAsync(1, 1));
        foreach (var id in pending)
            Assert.Equal("INVALID_STORY_STATUS", (await Assert.ThrowsAsync<ConflictException>(() =>
                new ProposalService(cache, store).ApplyProposalAsync(1, 1, id))).Message);

        Assert.Equal(original, store.Items<StoryVersion>().Single().Content);
        Assert.Equal(5, store.Items<StoryVocabulary>().Count());
        Assert.Equal(3, store.Items<QuizItem>().Count());
    }

    private static PartialEditRequestDto SelectionEdit() => new()
    {
        VersionId = 1,
        Selection = new TextSelectionDto { Start = 0, EndExclusive = 3, Text = "Đây" },
        Instruction = "Make simpler"
    };

    [Fact]
    public async Task Parent_ApplyStoryProposal_ShiftsLearningSourcesInPlace()
    {
        var unitOfWork = SeedContentReview();
        var content = unitOfWork.Items<StoryVersion>().Single().Content!;
        const string quote = "Cáo nhỏ có chuyến phiêu lưu cùng bạn bè.";
        var start = content.IndexOf(quote, StringComparison.Ordinal);
        unitOfWork.Seed(new StoryVocabulary { Id = 1, StoryVersionId = 1, Term = "phiêu lưu", Definition = "Đi chơi xa",
            SourceQuote = quote, SourceStart = start, SourceEnd = start + quote.Length });
        var cache = new InMemoryProposalCache();
        var created = await new StoryReviewService(unitOfWork, new FakeAIClient(), cache, assistance: new FakeAssistanceClient()).CreateProposalAsync(1, 1, new PartialEditRequestDto
        {
            VersionId = 1,
            Selection = new TextSelectionDto { Start = 0, EndExclusive = 3, Text = "Đây" },
            Instruction = "Make simpler"
        });

        await new ProposalService(cache, unitOfWork).ApplyProposalAsync(1, 1, created.ProposalId);

        var next = unitOfWork.Items<StoryVersion>().Single().Content!;
        var vocabulary = unitOfWork.Items<StoryVocabulary>().Single();
        Assert.Equal(next.IndexOf(quote, StringComparison.Ordinal), vocabulary.SourceStart);
        Assert.Equal(quote, next[vocabulary.SourceStart!.Value..vocabulary.SourceEnd!.Value]);
    }

    [Fact]
    public async Task UpdateStory_Success()
    {
        var unitOfWork = SeedContentReview();
        var service = Service(unitOfWork);

        var result = await service.UpdateStoryAsync(1, 1, new UpdateStoryRequestDto
        {
            VersionId = 1,
            Title = "Tiêu đề mới",
            Content = "Nội dung mới",
            Lesson = "Bài học mới"
        });

        Assert.Equal("Tiêu đề mới", result.Title);
        Assert.Equal("Nội dung mới", result.Content);
        Assert.Equal("Bài học mới", result.Lesson);
    }

    [Fact]
    public async Task UpdateStory_SetsEditorAndEditType()
    {
        var unitOfWork = SeedContentReview();
        var service = Service(unitOfWork);

        var result = await service.UpdateStoryAsync(1, 1, new UpdateStoryRequestDto
        {
            VersionId = 1,
            Title = "New Title",
            Content = "New Content",
            Lesson = "New Lesson"
        });

        // Sau khi update: phải có version mới (id khác 1) với EditorUserId=1 và EditType=HumanEdited.
        var newVersion = unitOfWork.Items<StoryVersion>().Single(version => version.Id == result.VersionId);
        Assert.Equal(1, newVersion.EditorUserId);
        Assert.Equal(VersionEditType.HumanEdited, newVersion.EditType);
        Assert.True(newVersion.IsCurrent);
        Assert.False(unitOfWork.Items<StoryVersion>().Single(version => version.Id == 1).IsCurrent);
    }

    [Fact]
    public async Task UpdateStory_KeepsEditedVersionAsCurrent()
    {
        var unitOfWork = SeedContentReview();
        var service = Service(unitOfWork);

        var result = await service.UpdateStoryAsync(1, 1, new UpdateStoryRequestDto
        {
            VersionId = 1,
            Title = "Current title",
            Content = "Current content",
            Lesson = "Current lesson"
        });

        var current = unitOfWork.Items<StoryVersion>().Single(version => version.Id == result.VersionId);
        Assert.True(current.IsCurrent);
        Assert.Equal(2, current.VersionNo); // Version mới phải là v2 (v1 cũ bị IsCurrent=false)
        Assert.Single(unitOfWork.Items<StoryVersion>(), version => version.IsCurrent);
    }

    [Fact]
    public async Task UpdateStory_RejectsNonCurrentVersion()
    {
        var unitOfWork = SeedContentReview();
        unitOfWork.Seed(new StoryVersion
        {
            Id = 2,
            StoryId = 1,
            VersionNo = 2,
            Title = "Old title",
            Content = "Old content",
            Lesson = "Old lesson",
            IsCurrent = false
        });
        var service = Service(unitOfWork);

        await Assert.ThrowsAsync<NotFoundException>(() => service.UpdateStoryAsync(1, 1, new UpdateStoryRequestDto
        {
            VersionId = 2,
            Title = "Should not change",
            Content = "Should not change",
            Lesson = "Should not change"
        }));

        Assert.Equal("Old content", unitOfWork.Items<StoryVersion>().Single(version => version.Id == 2).Content);
    }

    [Fact]
    public async Task UpdateStory_ThrowsNotFound_WhenVersionNotExists()
    {
        var unitOfWork = SeedContentReview();
        var service = Service(unitOfWork);

        await Assert.ThrowsAsync<NotFoundException>(() => service.UpdateStoryAsync(1, 1, new UpdateStoryRequestDto
        {
            VersionId = 999,
            Title = "Test",
            Content = "Test",
            Lesson = "Test"
        }));
    }

    [Fact]
    public async Task UpdateStory_ThrowsBadRequest_WhenRequiredContentIsBlank()
    {
        var service = Service(SeedContentReview());

        await Assert.ThrowsAsync<BadRequestException>(() => service.UpdateStoryAsync(1, 1, new UpdateStoryRequestDto
        {
            VersionId = 1,
            Title = " ",
            Content = "Valid content",
            Lesson = "Valid lesson"
        }));
    }

    #endregion

    #region Vocabulary Review Tests

    [Fact]
    public async Task GetVocabulary_ReturnsItems()
    {
        var unitOfWork = SeedContentReviewWithVocabulary();
        var service = Service(unitOfWork);

        var result = await service.GetVocabularyForReviewAsync(1, 1);

        Assert.Equal(3, result.Items.Count);
        Assert.Contains(result.Items, i => i.Term == "rừng");
        Assert.Contains(result.Items, i => i.Term == "phiêu lưu");
    }

    [Fact]
    public async Task UpdateVocabulary_AddNewItem()
    {
        var unitOfWork = SeedContentReview();
        var service = Service(unitOfWork);

        var result = await service.UpdateVocabularyAsync(1, 1, new UpdateVocabularyRequestDto
        {
            VersionId = 1,
            Items = new List<AppVocabularyItemDto>
            {
                new() { Term = "mới", Definition = "Từ mới" }
            }
        });

        Assert.Single(result.Items);
        Assert.Equal("mới", result.Items[0].Term);
    }

    [Fact]
    public async Task UpdateVocabulary_UpdateExistingItem()
    {
        var unitOfWork = SeedContentReviewWithVocabulary();
        var service = Service(unitOfWork);

        var result = await service.UpdateVocabularyAsync(1, 1, new UpdateVocabularyRequestDto
        {
            VersionId = 1,
            Items = new List<AppVocabularyItemDto>
            {
                new() { Id = 1, Term = "rừng", Definition = "Nơi có nhiều cây xanh" }
            }
        });

        var updated = result.Items.First(i => i.Id == 1);
        Assert.Equal("Nơi có nhiều cây xanh", updated.Definition);
    }

    [Fact]
    public async Task UpdateVocabulary_DeleteRemovedItem()
    {
        var unitOfWork = SeedContentReviewWithVocabulary();
        var service = Service(unitOfWork);

        var result = await service.UpdateVocabularyAsync(1, 1, new UpdateVocabularyRequestDto
        {
            VersionId = 1,
            Items = new List<AppVocabularyItemDto>() // Empty - delete all
        });

        Assert.Empty(result.Items);
    }

    [Fact]
    public async Task UpdateVocabulary_ThrowsBadRequest_OnDuplicateTerms()
    {
        var service = Service(SeedContentReview());

        await Assert.ThrowsAsync<BadRequestException>(() => service.UpdateVocabularyAsync(1, 1, new UpdateVocabularyRequestDto
        {
            VersionId = 1,
            Items =
            [
                new() { Term = "rừng", Definition = "Nơi có nhiều cây" },
                new() { Term = "RỪNG", Definition = "Khu vực nhiều cây" }
            ]
        }));
    }

    #endregion

    #region Quiz Review Tests

    [Fact]
    public async Task GetQuiz_ReturnsItems()
    {
        var unitOfWork = SeedContentReviewWithQuiz();
        var service = Service(unitOfWork);

        var result = await service.GetQuizForReviewAsync(1, 1);

        Assert.Equal(3, result.Items.Count);
    }

    [Fact]
    public async Task UpdateQuiz_AddNewQuestion()
    {
        var unitOfWork = SeedContentReview();
        var service = Service(unitOfWork);

        var result = await service.UpdateQuizAsync(1, 1, new UpdateQuizRequestDto
        {
            VersionId = 1,
            Items = new List<AppQuizItemDto>
            {
                new()
                {
                    Type = "MultipleChoice",
                    Question = "Con gì?",
                    CorrectAnswer = "Mèo",
                    Choices = new List<string> { "Mèo", "Chó", "Heo" }
                }
            }
        });

        Assert.Single(result.Items);
    }

    [Theory]
    [InlineData("Câu 3?", "Gợi ý cũ", true)]
    [InlineData("Câu 3?", "Gợi ý mới", false)]
    [InlineData("Câu 3 đã đổi?", "Gợi ý cũ", false)]
    public async Task UpdateQuiz_ChangingTheQuestionOrHint_NeedsApprovalAgain(string question, string hint, bool stillApproved)
    {
        var unitOfWork = SeedContentReviewWithAllArtifacts();
        var item = unitOfWork.Items<QuizItem>().Single(q => q.Id == 3);
        item.Hint = "Gợi ý cũ";
        item.HintApproved = true;

        await Service(unitOfWork).UpdateQuizAsync(1, 1, new UpdateQuizRequestDto
        {
            VersionId = 1,
            Items = [new AppQuizItemDto { Id = 3, Type = "ShortAnswer", Question = question, CorrectAnswer = "Bài học", Hint = hint }]
        });

        var saved = unitOfWork.Items<QuizItem>().Single(q => q.Id == 3);
        Assert.Equal(hint, saved.Hint);
        Assert.Equal(stillApproved, saved.HintApproved);
    }

    [Fact]
    public async Task UpdateQuiz_ThrowsOnInvalidType()
    {
        var service = Service(SeedContentReview());

        await Assert.ThrowsAsync<BadRequestException>(() => service.UpdateQuizAsync(1, 1, new UpdateQuizRequestDto
        {
            VersionId = 1,
            Items = new List<AppQuizItemDto>
            {
                new() { Type = "Unsupported", Question = "Test?", CorrectAnswer = "A" }
            }
        }));
    }

    [Fact]
    public async Task UpdateQuiz_ThrowsBadRequest_WhenCorrectAnswerIsNotAChoice()
    {
        var service = Service(SeedContentReview());

        await Assert.ThrowsAsync<BadRequestException>(() => service.UpdateQuizAsync(1, 1, new UpdateQuizRequestDto
        {
            VersionId = 1,
            Items =
            [
                new()
                {
                    Type = "MultipleChoice",
                    Question = "Con gì?",
                    CorrectAnswer = "Cá",
                    Choices = ["Mèo", "Chó"]
                }
            ]
        }));
    }

    #endregion

    #region Validation Tests

    [Fact]
    public async Task Validate_ReturnsCanApprove_WhenAllValid()
    {
        var unitOfWork = SeedContentReviewWithAllArtifacts();
        var service = Service(unitOfWork);

        var result = await service.ValidateAsync(1, 1);

        Assert.True(result.CanApprove);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public async Task Validate_ReturnsCanApproveFalse_WhenVocabularyInsufficient()
    {
        var unitOfWork = SeedContentReviewWithQuiz();
        var service = Service(unitOfWork);

        var result = await service.ValidateAsync(1, 1);

        Assert.False(result.CanApprove);
        Assert.Contains(result.Issues, i => i.Contains("Từ vựng"));
    }

    [Fact]
    public async Task Validate_ReturnsCanApproveFalse_WhenQuizInsufficient()
    {
        var unitOfWork = SeedContentReviewWithVocabulary();
        var service = Service(unitOfWork);

        var result = await service.ValidateAsync(1, 1);

        Assert.False(result.CanApprove);
        Assert.Contains(result.Issues, i => i.Contains("Câu hỏi đọc hiểu"));
    }

    #endregion

    #region Approval Tests

    [Fact]
    public async Task Approve_SetsStatusToApproved()
    {
        var unitOfWork = SeedContentReviewWithAllArtifacts();
        var service = Service(unitOfWork);

        var result = await service.ApproveAsync(1, 1);

        Assert.True(result.Success);
        Assert.Equal("Approved", result.Status);

        var story = unitOfWork.Items<Story>().First();
        Assert.Equal(StoryStatus.Approved, story.Status);
        var mediaJob = Assert.Single(unitOfWork.Items<StoryGenerationJob>(), job =>
            job.Operation == GenerationJobOperation.GenerateMediaPackage);
        Assert.Equal(1, mediaJob.StoryVersionId);
        Assert.Equal("p5:1:1", mediaJob.OperationKey);
        Assert.Equal(JobStage.MediaPending, mediaJob.Stage);
    }

    [Fact]
    public async Task Approve_Throws_WhenValidationFails()
    {
        var unitOfWork = SeedContentReview();
        var service = Service(unitOfWork);

        await Assert.ThrowsAsync<BadRequestException>(() => service.ApproveAsync(1, 1));
    }

    [Fact]
    public async Task Approve_WithoutStoryPermission_ThrowsForbidden()
    {
        var unitOfWork = SeedContentReviewWithAllArtifacts();
        unitOfWork.Items<Story>().Single().AuthorUserId = 99;

        await Assert.ThrowsAsync<ForbiddenException>(() => Service(unitOfWork).ApproveAsync(2, 1));
        Assert.Empty(unitOfWork.Items<StoryGenerationJob>());
    }

    [Fact]
    public async Task Approve_ChildOwner_Succeeds()
    {
        var unitOfWork = SeedContentReviewWithAllArtifacts();
        unitOfWork.Items<Story>().Single().AuthorUserId = 99;
        unitOfWork.Items<ChildProfile>().Single().OwnerUserId = 2;

        var result = await Service(unitOfWork).ApproveAsync(2, 1);

        Assert.True(result.Success);
    }

    [Fact]
    public async Task Approve_WhenMediaJobAlreadyExists_ThrowsConflictWithoutDuplicate()
    {
        var unitOfWork = SeedContentReviewWithAllArtifacts();
        unitOfWork.Seed(new StoryGenerationJob
        {
            Id = 10,
            StoryId = 1,
            StoryVersionId = 1,
            Operation = GenerationJobOperation.GenerateMediaPackage,
            Status = GenerationJobStatus.Pending
        });

        var exception = await Assert.ThrowsAsync<ConflictException>(() => Service(unitOfWork).ApproveAsync(1, 1));

        Assert.Equal("MEDIA_JOB_ALREADY_EXISTS", exception.Message);
        Assert.Single(unitOfWork.Items<StoryGenerationJob>());
        Assert.Equal(StoryStatus.ContentReview, unitOfWork.Items<Story>().Single().Status);
    }

    [Fact]
    public async Task Reject_SetsStatusToRejected()
    {
        var unitOfWork = SeedContentReview();
        var service = Service(unitOfWork);

        var result = await service.RejectAsync(1, 1, new RejectStoryRequestDto { Reason = "Test" });

        Assert.True(result.Success);
        Assert.Equal("Rejected", result.Status);

        var story = unitOfWork.Items<Story>().First();
        Assert.Equal(StoryStatus.Rejected, story.Status);
    }

    // Truyện của phụ huynh đã qua bước duyệt (đang làm media hoặc bé đã đọc): mọi sửa nội dung phải bị chặn,
    // nếu không bản bé đọc đổi ngay mà không được duyệt lại và không khớp ảnh/giọng đọc.
    [Theory]
    [InlineData(StoryStatus.Approved)]
    [InlineData(StoryStatus.MediaProcessing)]
    [InlineData(StoryStatus.MediaReview)]
    [InlineData(StoryStatus.Ready)]
    public async Task Parent_ContentEdits_OutsideContentReview_AreRejectedAndChangeNothing(StoryStatus status)
    {
        var unitOfWork = SeedContentReviewWithAllArtifacts();
        unitOfWork.Items<Story>().Single().Status = status;
        var before = unitOfWork.Items<StoryVersion>().Single();
        var service = Service(unitOfWork);

        async Task Rejected(Func<Task> edit) =>
            Assert.Equal("INVALID_STORY_STATUS", (await Assert.ThrowsAsync<ConflictException>(edit)).Message);

        await Rejected(() => service.UpdateStoryAsync(1, 1, new UpdateStoryRequestDto
            { VersionId = before.Id, Title = before.Title, Content = "Nội dung bị đổi sau khi duyệt.", Lesson = before.Lesson! }));
        await Rejected(() => service.UpdateVocabularyAsync(1, 1, new UpdateVocabularyRequestDto
            { VersionId = before.Id, Items = [new AppVocabularyItemDto { Id = 1, Term = "rừng", Definition = "Đổi nghĩa" }] }));
        await Rejected(() => service.UpdateQuizAsync(1, 1, new UpdateQuizRequestDto
            { VersionId = before.Id, Items = [new AppQuizItemDto { Id = 3, Type = "ShortAnswer", Question = "Đổi câu?", CorrectAnswer = "Đổi" }] }));
        await Rejected(() => service.UpdateListeningInteractionAsync(1, 1, 999, new UpdateListeningInteractionRequestDto { VersionId = before.Id }));

        Assert.Single(unitOfWork.Items<StoryVersion>());
        Assert.Equal(before.Content, unitOfWork.Items<StoryVersion>().Single().Content);
        Assert.Equal("Nơi có nhiều cây", unitOfWork.Items<StoryVocabulary>().Single(v => v.Id == 1).Definition);
        Assert.Equal("Câu 3?", unitOfWork.Items<QuizItem>().Single(q => q.Id == 3).Question);
        Assert.Equal(status, unitOfWork.Items<Story>().Single().Status);
        Assert.False((await service.GetReviewPackageAsync(1, 1)).CanEdit);
    }

    [Fact]
    public async Task Parent_ContentReview_StillAllowsEditing()
    {
        var unitOfWork = SeedContentReview();
        var service = Service(unitOfWork);
        Assert.True((await service.GetReviewPackageAsync(1, 1)).CanEdit);

        await service.UpdateStoryAsync(1, 1, new UpdateStoryRequestDto { VersionId = 1, Title = "Tiêu đề", Content = "Nội dung đã sửa", Lesson = "Bài học" });

        Assert.Equal("Nội dung đã sửa", unitOfWork.Items<StoryVersion>().Single(v => v.IsCurrent).Content);
    }

    [Theory]
    [InlineData(StoryStatus.Approved)]
    [InlineData(StoryStatus.MediaReview)]
    [InlineData(StoryStatus.Ready)]
    public async Task Reject_OutsideContentReview_ThrowsConflictAndKeepsStatus(StoryStatus status)
    {
        var unitOfWork = SeedContentReview();
        unitOfWork.Items<Story>().Single().Status = status;

        var exception = await Assert.ThrowsAsync<ConflictException>(() =>
            Service(unitOfWork).RejectAsync(1, 1, new RejectStoryRequestDto { Reason = "Late" }));

        Assert.Equal("INVALID_STORY_STATUS", exception.Message);
        Assert.Equal(status, unitOfWork.Items<Story>().Single().Status);
    }

    [Fact]
    public async Task Reject_WithoutStoryPermission_ThrowsForbidden()
    {
        var unitOfWork = SeedContentReview();
        unitOfWork.Items<Story>().Single().AuthorUserId = 99;

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            Service(unitOfWork).RejectAsync(2, 1, new RejectStoryRequestDto { Reason = "No access" }));

        Assert.Equal(StoryStatus.ContentReview, unitOfWork.Items<Story>().Single().Status);
    }

    #endregion

    #region Proposal Tests

    [Fact]
    public async Task CreateProposal_StoresInCache()
    {
        var unitOfWork = SeedContentReview();
        var cache = new InMemoryProposalCache();
        var service = new StoryReviewService(unitOfWork, new FakeAIClient(), cache, assistance: new FakeAssistanceClient());

        var result = await service.CreateProposalAsync(1, 1, new PartialEditRequestDto
        {
            VersionId = 1,
            Selection = new TextSelectionDto { Start = 0, EndExclusive = 3, Text = "Đây" },
            Instruction = "Make simpler"
        });

        Assert.False(string.IsNullOrWhiteSpace(result.ProposalId));
        var proposal = await cache.GetAsync(result.ProposalId);
        Assert.NotNull(proposal);
        Assert.Equal(1, proposal.RequestedByUserId);
    }

    [Fact]
    public async Task ApplyStoryProposal_ReplacesOnlySelection_AndSetsEditor()
    {
        var unitOfWork = SeedContentReview();
        var cache = new InMemoryProposalCache();
        var reviewService = new StoryReviewService(unitOfWork, new FakeAIClient(), cache, assistance: new FakeAssistanceClient());
        var created = await reviewService.CreateProposalAsync(1, 1, new PartialEditRequestDto
        {
            VersionId = 1,
            Selection = new TextSelectionDto { Start = 0, EndExclusive = 3, Text = "Đây" },
            Instruction = "Make simpler"
        });

        var proposalService = new ProposalService(cache, unitOfWork);
        await proposalService.ApplyProposalAsync(1, 1, created.ProposalId);

        var version = unitOfWork.Items<StoryVersion>().Single();
        Assert.StartsWith("Refined content...", version.Content);
        Assert.Contains(" là nội dung truyện", version.Content);
        Assert.Equal(1, version.EditorUserId);
        Assert.Equal(VersionEditType.AiRefined, version.EditType);
    }

    [Fact]
    public async Task DiscardStoryProposal_DoesNotChangeStory()
    {
        var unitOfWork = SeedContentReview();
        var original = unitOfWork.Items<StoryVersion>().Single().Content;
        var cache = new InMemoryProposalCache();
        var reviewService = new StoryReviewService(unitOfWork, new FakeAIClient(), cache, assistance: new FakeAssistanceClient());
        var created = await reviewService.CreateProposalAsync(1, 1, new PartialEditRequestDto
        {
            VersionId = 1,
            Selection = new TextSelectionDto { Start = 0, EndExclusive = 3, Text = "Đây" },
            Instruction = "Make simpler"
        });

        var proposalService = new ProposalService(cache, unitOfWork);
        await proposalService.DiscardProposalAsync(1, 1, created.ProposalId);

        Assert.Equal(original, unitOfWork.Items<StoryVersion>().Single().Content);
    }

    #endregion

    #region Helper Methods


    [Theory]
    [InlineData("vocabulary")]
    [InlineData("quiz")]
    public async Task ApplyArtifactProposal_AcceptsLegacyPascalCaseItems(string artifact)
    {
        var store = SeedContentReview();
        var cache = new InMemoryProposalCache();
        object items = artifact switch
        {
            "vocabulary" => new[] { new { Term = "friend", Definition = "A companion" } },
            "quiz" => new[] { new { Type = "MultipleChoice", Question = "Who helped?", CorrectAnswer = "Lan", Choices = new[] { "Lan", "Minh" } } },
            _ => throw new ArgumentOutOfRangeException(nameof(artifact))
        };
        var id = await cache.CreateAsync(new AIProposalDto
        {
            RequestedByUserId = 1,
            StoryId = 1,
            StoryVersionId = 1,
            ArtifactType = artifact,
            OperationType = "regenerate",
            Status = "pending",
            SuggestedContent = JsonSerializer.SerializeToElement(new { items }),
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddHours(1)
        });
        var applied = await new ProposalService(cache, store).ApplyProposalAsync(1, 1, id);
        Assert.True(applied.Success);
        Assert.Equal("applied", (await cache.GetAsync(id))!.Status);
        if (artifact == "vocabulary") Assert.Equal("friend", Assert.Single(store.Items<StoryVocabulary>()).Term);
        if (artifact == "quiz")
        {
            var quiz = Assert.Single(store.Items<QuizItem>());
            Assert.Equal("Who helped?", quiz.Question);
            Assert.Equal("Lan", quiz.CorrectAnswer);
            Assert.Contains("Minh", quiz.Choices!);
        }
    }

    [Theory]
    [InlineData("vocabulary", "term")]
    [InlineData("quiz", "question")]
    public async Task GeneratedArtifactProposal_IsCamelCase_AndCanApply(string artifact, string field)
    {
        var store = SeedContentReview();
        var cache = new InMemoryProposalCache();
        var review = Service(store, cache: cache);
        var created = artifact switch
        {
            "vocabulary" => await review.CreateVocabularyProposalAsync(1, 1),
            "quiz" => await review.CreateQuizProposalAsync(1, 1),
            _ => throw new ArgumentOutOfRangeException(nameof(artifact))
        };
        var proposal = (await cache.GetAsync(created.ProposalId))!;
        var suggested = Assert.IsType<JsonElement>(proposal.SuggestedContent);
        Assert.True(suggested.GetProperty("items")[0].TryGetProperty(field, out _));
        Assert.True((await new ProposalService(cache, store).ApplyProposalAsync(1, 1, created.ProposalId)).Success);
    }

    [Fact]
    public async Task GetStoryForReview_ParentGrayZone_ReturnsSafetyWarningsWithoutInternalMetadata()
    {
        var store = SeedContentReview();
        var story = store.Items<Story>().Single();
        story.Scope = StoryScope.Parent;
        var version = store.Items<StoryVersion>().Single();
        version.Moderation.ModerationZone = ModerationZone.GrayZone;
        version.Moderation.GrayZoneFlags = JsonSerializer.Serialize(new
        {
            assessment = new StoryPlatform.Application.Features.Moderation.GrayZoneAssessment(
                ModerationZone.GrayZone,
                "0123456789abcdef0123456789abcdef",
                "phase3",
                "policy-1",
                "Vertex",
                "gemini-internal",
                52m,
                [
                    new("paragraph", "paragraph:0", "GZ03", "Cần phụ huynh xem lại ngữ cảnh (liên hệ test@example.com).", 0, 20),
                    new("section", "title", "GZ04", "Tiêu đề cần lưu ý.", null, null)
                ])
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        var dto = await Service(store).GetStoryForReviewAsync(1, 1);

        Assert.Equal(2, dto.SafetyWarnings.Count);
        Assert.Equal("GZ03", dto.SafetyWarnings[0].Category);
        Assert.Equal("Cần phụ huynh xem lại ngữ cảnh (liên hệ [email]).", dto.SafetyWarnings[0].Reason);
        Assert.Equal("paragraph", dto.SafetyWarnings[0].Kind);
        Assert.Equal("paragraph:0", dto.SafetyWarnings[0].Name);
        Assert.Equal(0, dto.SafetyWarnings[0].StartOffset);
        Assert.Equal(20, dto.SafetyWarnings[0].EndOffset);
        Assert.Null(dto.SafetyWarnings[1].StartOffset);
        Assert.Null(dto.SafetyWarnings[1].EndOffset);

        var json = JsonSerializer.Serialize(dto, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.DoesNotContain("gemini-internal", json);
        Assert.DoesNotContain("\"provider\"", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"model\"", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"riskScore\"", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetStoryForReview_NonGrayZoneOrCreator_ReturnsEmptySafetyWarnings()
    {
        var store = SeedContentReview();
        var story = store.Items<Story>().Single();
        var version = store.Items<StoryVersion>().Single();
        var assessment = new StoryPlatform.Application.Features.Moderation.GrayZoneAssessment(
            ModerationZone.GrayZone,
            "0123456789abcdef0123456789abcdef",
            "phase3",
            "policy-1",
            "Vertex",
            "gemini",
            50m,
            [new("paragraph", "paragraph:0", "GZ03", "Flagged", 0, 10)]);
        version.Moderation.ModerationZone = ModerationZone.GrayZone;
        version.Moderation.GrayZoneFlags = JsonSerializer.Serialize(new { assessment }, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        // Creator scope -> empty
        story.Scope = StoryScope.Creator;
        story.ChildProfileId = null;
        store.Items<UserAccount>().Single().Role = UserRole.ContentCreator;
        Assert.Empty((await Service(store).GetStoryForReviewAsync(1, 1)).SafetyWarnings);

        // Parent scope but Safe -> empty (even if findings exist)
        story.Scope = StoryScope.Parent;
        story.ChildProfileId = 1;
        store.Items<UserAccount>().Single().Role = UserRole.User;
        version.Moderation.ModerationZone = ModerationZone.Safe;
        version.Moderation.GrayZoneFlags = JsonSerializer.Serialize(
            new { assessment = assessment with { Zone = ModerationZone.Safe } },
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Empty((await Service(store).GetStoryForReviewAsync(1, 1)).SafetyWarnings);
    }

    [Fact]
    public async Task ParentGrayZone_CanValidateAndApprove_WhileHardBlockRemainsBlocked()
    {
        var store = SeedContentReviewWithAllArtifacts();
        var story = store.Items<Story>().Single();
        var version = store.Items<StoryVersion>().Single();
        version.SafetyScore = 95m;
        version.Moderation.ModerationZone = ModerationZone.GrayZone;
        version.Moderation.GrayZoneCleared = false;

        var service = Service(store);
        var validation = await service.ValidateAsync(1, 1);
        Assert.True(validation.CanApprove);
        Assert.DoesNotContain("SAFETY_MODERATION_REQUIRED", validation.Issues);

        var approved = await service.ApproveAsync(1, 1);
        Assert.True(approved.Success);
        Assert.Single(store.Items<StoryGenerationJob>(), x => x.Operation == GenerationJobOperation.GenerateMediaPackage);

        // HardBlock still blocks validation and approval
        story.Status = StoryStatus.ContentReview;
        version.Moderation.ModerationZone = ModerationZone.HardBlock;
        var blocked = await service.ValidateAsync(1, 1);
        Assert.False(blocked.CanApprove);
        Assert.Contains("SAFETY_MODERATION_REQUIRED", blocked.Issues);
        await Assert.ThrowsAsync<BadRequestException>(() => service.ApproveAsync(1, 1));
    }

    private static StoryReviewService Service(
        FakeUnitOfWork unitOfWork,
        IAIStoryGenerationClient? aiClient = null,
        IProposalCache? cache = null,
        FakeAssistanceClient? assistance = null)
    {
        return new StoryReviewService(
            unitOfWork,
            aiClient ?? new FakeAIClient(),
            cache ?? new InMemoryProposalCache(), assistance: assistance ?? new FakeAssistanceClient());
    }

    internal static FakeUnitOfWork SeedContentReview()
    {
        var unitOfWork = new FakeUnitOfWork();

        // Seed User
        unitOfWork.Seed(new UserAccount { Id = 1, Role = UserRole.User, Status = AccountStatus.Active });
        unitOfWork.Seed(new ChildProfile { Id = 1, OwnerUserId = 1, Status = ChildProfileStatus.Active });

        // Seed Story in ContentReview status
        unitOfWork.Seed(new Story
        {
            Id = 1,
            ChildProfileId = 1,
            AuthorUserId = 1,
            Source = StorySource.Ai,
            Status = StoryStatus.ContentReview
        });

        // Seed Supervision

        // Seed StoryVersion
        unitOfWork.Seed(new StoryVersion
        {
            Id = 1,
            StoryId = 1,
            VersionNo = 1,
            Title = "Cáo nhỏ tốt bụng",
            Content = "Đây là nội dung truyện mới trong rừng. Cáo nhỏ có chuyến phiêu lưu cùng bạn bè.",
            Lesson = "Biết chia sẻ với bạn bè",
            IsCurrent = true,
            EditType = VersionEditType.Initial
        });

        return unitOfWork;
    }

    internal static FakeUnitOfWork SeedContentReviewWithVocabulary()
    {
        var unitOfWork = SeedContentReview();
        unitOfWork.Seed(new StoryVocabulary { Id = 1, StoryVersionId = 1, Term = "rừng", Definition = "Nơi có nhiều cây" });
        unitOfWork.Seed(new StoryVocabulary { Id = 2, StoryVersionId = 1, Term = "phiêu lưu", Definition = "Đi chơi xa" });
        unitOfWork.Seed(new StoryVocabulary { Id = 3, StoryVersionId = 1, Term = "bạn bè", Definition = "Người cùng chơi" });
        return unitOfWork;
    }

    internal static FakeUnitOfWork SeedContentReviewWithQuiz()
    {
        var unitOfWork = SeedContentReview();
        unitOfWork.Seed(new QuizItem { Id = 1, StoryVersionId = 1, Type = QuizType.MultipleChoice, Question = "Câu 1?" });
        unitOfWork.Seed(new QuizItem { Id = 2, StoryVersionId = 1, Type = QuizType.TrueFalse, Question = "Câu 2?" });
        unitOfWork.Seed(new QuizItem { Id = 3, StoryVersionId = 1, Type = QuizType.ShortAnswer, Question = "Câu 3?" });
        return unitOfWork;
    }

    internal static FakeUnitOfWork SeedContentReviewWithAllArtifacts()
    {
        var unitOfWork = SeedContentReview();
        // Vocabulary (5 valid, unique terms that occur in story content)
        unitOfWork.Seed(new StoryVocabulary { Id = 1, StoryVersionId = 1, Term = "rừng", Definition = "Nơi có nhiều cây" });
        unitOfWork.Seed(new StoryVocabulary { Id = 2, StoryVersionId = 1, Term = "phiêu lưu", Definition = "Đi chơi xa" });
        unitOfWork.Seed(new StoryVocabulary { Id = 3, StoryVersionId = 1, Term = "bạn bè", Definition = "Người cùng chơi" });
        unitOfWork.Seed(new StoryVocabulary { Id = 4, StoryVersionId = 1, Term = "nội dung", Definition = "Điều được kể" });
        unitOfWork.Seed(new StoryVocabulary { Id = 5, StoryVersionId = 1, Term = "chuyến", Definition = "Một lần đi" });
        // Quiz (3 items, all types)
        unitOfWork.Seed(new QuizItem { Id = 1, StoryVersionId = 1, Type = QuizType.MultipleChoice, Question = "Câu 1?", Choices = "[\"A\",\"B\"]", CorrectAnswer = "A" });
        unitOfWork.Seed(new QuizItem { Id = 2, StoryVersionId = 1, Type = QuizType.TrueFalse, Question = "Câu 2?", CorrectAnswer = "true" });
        unitOfWork.Seed(new QuizItem { Id = 3, StoryVersionId = 1, Type = QuizType.ShortAnswer, Question = "Câu 3?", CorrectAnswer = "Bài học" });
        return unitOfWork;
    }

    private sealed class FakeAIClient : IAIStoryGenerationClient
    {
        public Task<GenerateOutlineResponse> GenerateOutlineAsync(GenerateOutlineRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<GenerateStoryResponse> GenerateStoryAsync(GenerateStoryRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RefineStoryResponse> RefineStoryAsync(RefineStoryRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<EvaluateStoryResponse> EvaluateStoryAsync(EvaluateStoryRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<GenerateStoryContentResponse> GenerateStoryContentAsync(GenerateStoryContentRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RefineStoryContentResponse> RefineStoryContentAsync(RefineStoryContentRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RefineStoryContentResponse
            {
                RequestId = request.RequestId,
                GenerationId = "gen-1",
                Story = new StoryContentDto
                {
                    Title = request.Story.Title,
                    Lesson = request.Story.Lesson,
                    StorySections = new List<StorySectionDto>
                    {
                        new(1, "", "Refined content...")
                    }
                },
                Metadata = new GenerationMetadataDto { ModelProvider = "test", Model = "test" }
            });

        public Task<GenerateVocabularyResponse> GenerateVocabularyAsync(GenerateVocabularyRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GenerateVocabularyResponse
            {
                RequestId = request.RequestId,
                Items = new List<GeneratedVocabularyItemDto>
                {
                    new("mới", "Từ mới")
                },
                Metadata = new GenerationMetadataDto { ModelProvider = "test", Model = "test" }
            });

        public Task<GenerateQuizResponse> GenerateQuizAsync(GenerateQuizRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GenerateQuizResponse
            {
                RequestId = request.RequestId,
                Items = new List<Contracts.AI.Models.QuizItemDto>
                {
                    new() { Type = "MultipleChoice", Question = "New Question?", Options = new[] { "A", "B", "C" } }
                },
                Metadata = new GenerationMetadataDto { ModelProvider = "test", Model = "test" }
            });

        public Task<EvaluateContentSafetyResponse> EvaluateContentSafetyAsync(EvaluateContentSafetyRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new EvaluateContentSafetyResponse
            {
                RequestId = request.RequestId,
                IsAllowed = true,
                CanRefine = true,
                Metadata = new GenerationMetadataDto { ModelProvider = "test", Model = "test" }
            });
    }

    internal sealed class FakeUnitOfWork : IUnitOfWork
    {
        private readonly Dictionary<Type, object> _repositories = [];
        public int LockCount { get; private set; }
        public int? FailCommitNumber { get; set; }
        public int CommitCount { get; private set; }
        public IGenericRepository<T> Repository<T>() where T : class =>
            (IGenericRepository<T>)(_repositories.TryGetValue(typeof(T), out var repository)
                ? repository
                : _repositories[typeof(T)] = new FakeRepository<T>());

        public void Seed<T>(T item) where T : class => ((FakeRepository<T>)Repository<T>()).Items.Add(item);
        public IReadOnlyList<T> Items<T>() where T : class => ((FakeRepository<T>)Repository<T>()).Items;
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
        public bool InTransaction { get; private set; }
        public Task BeginTransactionAsync(CancellationToken cancellationToken = default)
        {
            InTransaction = true;
            return Task.CompletedTask;
        }
        public Task AcquireTransactionLockAsync(int resourceId, CancellationToken cancellationToken = default)
        {
            LockCount++;
            return Task.CompletedTask;
        }
        public Task RollbackTransactionAsync(CancellationToken cancellationToken = default)
        {
            InTransaction = false;
            return Task.CompletedTask;
        }
        public Task CommitTransactionAsync(CancellationToken cancellationToken = default)
        {
            CommitCount++;
            InTransaction = false;
            return Task.CompletedTask;
        }
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeRepository<T> : IGenericRepository<T> where T : class
    {
        public List<T> Items { get; } = [];
        public Task<T?> GetByIdAsync(object id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Items.FirstOrDefault(item => item is BaseEntity entity && entity.Id == Convert.ToInt32(id)));
        public Task<IReadOnlyList<T>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<T>>(Items);
        public Task<IReadOnlyList<T>> FindAsync(Expression<Func<T, bool>> predicate, string? includeProperties = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<T>>(Items.Where(predicate.Compile()).ToArray());
        public Task<T?> FirstOrDefaultAsync(Expression<Func<T, bool>> predicate, string? includeProperties = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(Items.FirstOrDefault(predicate.Compile()));
        public Task<(IReadOnlyList<T> Items, int TotalCount)> GetPagedAsync(int pageIndex, int pageSize, Expression<Func<T, bool>>? filter = null, Func<IQueryable<T>, IOrderedQueryable<T>>? orderBy = null, string? includeProperties = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<(IReadOnlyList<T> Items, int TotalCount)> GetPagedIncludingDeletedAsync(int pageIndex, int pageSize,
            Expression<Func<T, bool>> filter, Func<IQueryable<T>, IOrderedQueryable<T>> orderBy, CancellationToken cancellationToken = default)
        {
            var found = orderBy(Items.AsQueryable().Where(filter)).ToArray();
            return Task.FromResult<(IReadOnlyList<T>, int)>((found.Skip((pageIndex - 1) * pageSize).Take(pageSize).ToArray(), found.Length));
        }
        public Task<T> AddAsync(T entity, CancellationToken cancellationToken = default)
        {
            if (entity is BaseEntity baseEntity && baseEntity.Id == 0)
            {
                baseEntity.Id = Items.OfType<BaseEntity>().Select(item => item.Id).DefaultIfEmpty().Max() + 1;
            }
            Items.Add(entity);
            return Task.FromResult(entity);
        }
        public async Task AddRangeAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default) { foreach (var entity in entities) await AddAsync(entity, cancellationToken); }
        public void Update(T entity) { }
        public void Delete(T entity) => Items.Remove(entity);
        public void DeleteRange(IEnumerable<T> entities) { foreach (var entity in entities.ToArray()) Items.Remove(entity); }
        public Task<int> CountAsync(Expression<Func<T, bool>>? predicate = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(predicate is null ? Items.Count : Items.Count(predicate.Compile()));
        public Task<bool> ExistsAsync(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) =>
            Task.FromResult(Items.Any(predicate.Compile()));
        public IQueryable<T> Query() => Items.AsQueryable();
    }

    #endregion
}
