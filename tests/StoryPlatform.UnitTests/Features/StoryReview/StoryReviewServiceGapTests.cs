using System.Text.Json;
using Moq;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AIStoryInput.Models;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Application.Features.StoryReview.DTOs;
using StoryPlatform.Application.Features.StoryReview.Services;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Contracts.AI.Responses;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;
using Store = StoryPlatform.UnitTests.StoryReviewServiceTests.FakeUnitOfWork;

namespace StoryPlatform.UnitTests.Features.StoryReview;

// Guard cases of StoryReviewService not covered elsewhere (Report 5 unit-test sheets REVIEW-*).
public sealed class StoryReviewServiceGapTests
{
    public enum ReviewOp
    {
        CompleteStory, CompleteVocabulary, CompleteQuiz, CreateProposal, CreateQuizProposal, CreateVocabularyProposal,
        GetListening, GetQuiz, GetVocabulary, GetPackage, GetStory, UpdateQuiz, UpdateStory, UpdateVocabulary, Validate,
        Approve, ConfirmCreator, AutoPublish
    }

    private const string ReviewForbidden = "Bạn không có quyền duyệt hoặc lưu trữ Story này.";
    private const string NotReadyPrefix = "Truyện chưa sẵn sàng để tạo hình ảnh và giọng đọc:";

    private static StoryReviewService Service(Store store, IAIStoryGenerationClient? ai = null, GrayZoneContentCheckService? moderation = null) =>
        new(store, ai ?? new Mock<IAIStoryGenerationClient>().Object, new InMemoryProposalCache(), moderation: moderation);

    private static Store CreatorStore(bool withRequest = true)
    {
        var store = StoryReviewServiceTests.SeedContentReviewWithAllArtifacts();
        store.Items<UserAccount>().Single().Role = UserRole.ContentCreator;
        var story = store.Items<Story>().Single();
        story.Scope = StoryScope.Creator;
        story.ChildProfileId = null;
        store.Items<StoryVersion>().Single().SafetyScore = 99m;
        if (withRequest)
            store.Seed(new StoryGenerationRequest
            {
                Id = 1, StoryId = 1, SubmittedByUserId = 1, Status = GenerationInputStatus.InputAccepted,
                ContextSnapshotJson = JsonSerializer.Serialize(new AIStoryInputContextSnapshot(null, "6-8", 2, "level_2", "vi", 1000,
                    "always_manual", [], [], [], [], SafetyScoreThreshold: 90m, AudienceScope: "Creator", CreatorUserId: 1),
                    new JsonSerializerOptions(JsonSerializerDefaults.Web))
            });
        return store;
    }

    private static void MakeEditorStory(Store store)
    {
        var story = store.Items<Story>().Single();
        story.Scope = StoryScope.Parent;
        story.Source = StorySource.Manual;
        story.CreateOperationId = "parent-draft-op";
    }

    private static Task Call(StoryReviewService service, ReviewOp op, int userId = 1, int storyId = 1) => op switch
    {
        ReviewOp.CompleteStory => service.CompleteStoryReviewAsync(userId, storyId),
        ReviewOp.CompleteVocabulary => service.CompleteVocabularyReviewAsync(userId, storyId),
        ReviewOp.CompleteQuiz => service.CompleteQuizReviewAsync(userId, storyId),
        ReviewOp.CreateProposal => service.CreateProposalAsync(userId, storyId, new PartialEditRequestDto
            { VersionId = 1, Instruction = "Viết lại vui hơn", Selection = new TextSelectionDto { Start = 0, EndExclusive = 3 } }),
        ReviewOp.CreateQuizProposal => service.CreateQuizProposalAsync(userId, storyId),
        ReviewOp.CreateVocabularyProposal => service.CreateVocabularyProposalAsync(userId, storyId),
        ReviewOp.GetListening => service.GetListeningForReviewAsync(userId, storyId),
        ReviewOp.GetQuiz => service.GetQuizForReviewAsync(userId, storyId),
        ReviewOp.GetVocabulary => service.GetVocabularyForReviewAsync(userId, storyId),
        ReviewOp.GetPackage => service.GetReviewPackageAsync(userId, storyId),
        ReviewOp.GetStory => service.GetStoryForReviewAsync(userId, storyId),
        ReviewOp.UpdateQuiz => service.UpdateQuizAsync(userId, storyId, new UpdateQuizRequestDto { VersionId = 1 }),
        ReviewOp.UpdateStory => service.UpdateStoryAsync(userId, storyId, new UpdateStoryRequestDto
            { VersionId = 1, Title = "Cáo nhỏ", Content = "Cáo nhỏ đi chơi trong rừng cùng bạn bè.", Lesson = "Chia sẻ" }),
        ReviewOp.UpdateVocabulary => service.UpdateVocabularyAsync(userId, storyId, new UpdateVocabularyRequestDto { VersionId = 1 }),
        ReviewOp.Validate => service.ValidateAsync(userId, storyId),
        ReviewOp.Approve => service.ApproveAsync(userId, storyId),
        ReviewOp.AutoPublish => service.EvaluateAndApplyAutoPublishForUserAsync(userId, storyId),
        ReviewOp.ConfirmCreator => service.ConfirmCreatorContentAsync(userId, storyId, new ConfirmCreatorContentRequestDto { VersionId = 1 }),
        _ => throw new ArgumentOutOfRangeException(nameof(op))
    };

    private static async Task Throws<T>(Func<Task> call, string? message = null) where T : Exception
    {
        var error = await Assert.ThrowsAsync<T>(call);
        if (message is not null) Assert.Equal(message, error.Message);
    }

    // ---------- Guards shared by the review APIs ----------

    [Theory]
    [InlineData(ReviewOp.CompleteStory)]
    [InlineData(ReviewOp.CompleteVocabulary)]
    [InlineData(ReviewOp.CompleteQuiz)]
    [InlineData(ReviewOp.CreateProposal)]
    [InlineData(ReviewOp.CreateQuizProposal)]
    [InlineData(ReviewOp.CreateVocabularyProposal)]
    [InlineData(ReviewOp.GetListening)]
    [InlineData(ReviewOp.GetQuiz)]
    [InlineData(ReviewOp.GetVocabulary)]
    [InlineData(ReviewOp.UpdateQuiz)]
    [InlineData(ReviewOp.UpdateVocabulary)]
    [InlineData(ReviewOp.AutoPublish)]
    public async Task UnknownStory_ThrowsNotFound(ReviewOp op)
    {
        var store = StoryReviewServiceTests.SeedContentReviewWithAllArtifacts();
        await Throws<NotFoundException>(() => Call(Service(store), op, storyId: 999));
    }

    [Theory]
    [InlineData(ReviewOp.CompleteStory)]
    [InlineData(ReviewOp.CompleteVocabulary)]
    [InlineData(ReviewOp.CompleteQuiz)]
    [InlineData(ReviewOp.CreateProposal)]
    [InlineData(ReviewOp.CreateQuizProposal)]
    [InlineData(ReviewOp.CreateVocabularyProposal)]
    [InlineData(ReviewOp.GetQuiz)]
    [InlineData(ReviewOp.GetVocabulary)]
    [InlineData(ReviewOp.GetPackage)]
    [InlineData(ReviewOp.GetStory)]
    [InlineData(ReviewOp.UpdateQuiz)]
    [InlineData(ReviewOp.UpdateStory)]
    [InlineData(ReviewOp.UpdateVocabulary)]
    [InlineData(ReviewOp.Validate)]
    [InlineData(ReviewOp.Approve)]
    [InlineData(ReviewOp.ConfirmCreator)]
    [InlineData(ReviewOp.AutoPublish)]
    public async Task ParentManualEditorStory_ThrowsUseAuthoringApi(ReviewOp op)
    {
        var store = StoryReviewServiceTests.SeedContentReviewWithAllArtifacts();
        MakeEditorStory(store);
        await Throws<ConflictException>(() => Call(Service(store), op), "PARENT_MANUAL_USE_AUTHORING_API");
    }

    [Theory]
    [InlineData(ReviewOp.CompleteVocabulary)]
    [InlineData(ReviewOp.CompleteQuiz)]
    [InlineData(ReviewOp.CreateQuizProposal)]
    [InlineData(ReviewOp.CreateVocabularyProposal)]
    [InlineData(ReviewOp.GetQuiz)]
    [InlineData(ReviewOp.GetVocabulary)]
    [InlineData(ReviewOp.UpdateQuiz)]
    [InlineData(ReviewOp.UpdateVocabulary)]
    public async Task ReadingMediaOnlyStory_ThrowsLearningArtifactNotEnabled(ReviewOp op)
    {
        var store = StoryReviewServiceTests.SeedContentReviewWithAllArtifacts();
        store.Items<Story>().Single().OutputMode = StoryOutputMode.ReadingMediaOnly;
        await Throws<ConflictException>(() => Call(Service(store), op), "LEARNING_ARTIFACT_NOT_ENABLED");
    }

    [Theory]
    [InlineData(ReviewOp.CompleteStory)]
    [InlineData(ReviewOp.CompleteVocabulary)]
    [InlineData(ReviewOp.CompleteQuiz)]
    [InlineData(ReviewOp.CreateQuizProposal)]
    [InlineData(ReviewOp.CreateVocabularyProposal)]
    [InlineData(ReviewOp.GetQuiz)]
    [InlineData(ReviewOp.GetVocabulary)]
    [InlineData(ReviewOp.UpdateStory)]
    [InlineData(ReviewOp.ConfirmCreator)]
    [InlineData(ReviewOp.GetPackage)]
    [InlineData(ReviewOp.GetStory)]
    [InlineData(ReviewOp.Validate)]
    [InlineData(ReviewOp.AutoPublish)]
    public async Task CallerDoesNotOwnTheChild_ThrowsForbidden(ReviewOp op)
    {
        var store = StoryReviewServiceTests.SeedContentReviewWithAllArtifacts();
        store.Seed(new UserAccount { Id = 2, Role = UserRole.User, Status = AccountStatus.Active });
        await Throws<ForbiddenException>(() => Call(Service(store), op, userId: 2), ReviewForbidden);
    }

    [Theory]
    [InlineData(ReviewOp.CompleteStory)]
    [InlineData(ReviewOp.CompleteVocabulary)]
    [InlineData(ReviewOp.CompleteQuiz)]
    [InlineData(ReviewOp.CreateQuizProposal)]
    [InlineData(ReviewOp.CreateVocabularyProposal)]
    [InlineData(ReviewOp.GetQuiz)]
    [InlineData(ReviewOp.GetVocabulary)]
    [InlineData(ReviewOp.UpdateStory)]
    [InlineData(ReviewOp.ConfirmCreator)]
    [InlineData(ReviewOp.GetPackage)]
    [InlineData(ReviewOp.GetStory)]
    [InlineData(ReviewOp.Validate)]
    [InlineData(ReviewOp.AutoPublish)]
    public async Task ChildProfileDeleted_ThrowsForbidden(ReviewOp op)
    {
        var store = StoryReviewServiceTests.SeedContentReviewWithAllArtifacts();
        store.Items<ChildProfile>().Single().Status = ChildProfileStatus.Deleted;
        await Throws<ForbiddenException>(() => Call(Service(store), op), ReviewForbidden);
    }

    [Fact]
    public async Task AutoPublish_CreatorAuthor_ReturnsNull() =>
        Assert.Null(await Service(CreatorStore()).EvaluateAndApplyAutoPublishForUserAsync(1, 1));

    [Theory]
    [InlineData(ReviewOp.Approve)]
    [InlineData(ReviewOp.ConfirmCreator)]
    [InlineData(ReviewOp.UpdateStory)]
    public async Task CreatorStoryOfAnotherAuthor_ThrowsNotFound(ReviewOp op)
    {
        var store = CreatorStore();
        store.Seed(new UserAccount { Id = 2, Role = UserRole.ContentCreator, Status = AccountStatus.Active });
        await Throws<NotFoundException>(() => Call(Service(store), op, userId: 2));
    }

    [Theory]
    [InlineData(ReviewOp.Approve)]
    [InlineData(ReviewOp.ConfirmCreator)]
    [InlineData(ReviewOp.UpdateStory)]
    public async Task CreatorAccountSuspended_ThrowsForbidden(ReviewOp op)
    {
        var store = CreatorStore();
        store.Items<UserAccount>().Single().Status = AccountStatus.Suspended;
        await Throws<ForbiddenException>(() => Call(Service(store), op));
    }

    [Theory]
    [InlineData(ReviewOp.UpdateStory)]
    [InlineData(ReviewOp.Validate)]
    public async Task CreatorStoryWithoutAcceptedRequest_ThrowsCreatorContextMissing(ReviewOp op)
    {
        var store = CreatorStore(withRequest: false);
        await Throws<ConflictException>(() => Call(Service(store), op), "CREATOR_CONTEXT_MISSING");
    }

    [Theory]
    [InlineData(ReviewOp.UpdateStory)]
    [InlineData(ReviewOp.Validate)]
    public async Task CreatorRequestWithEmptySnapshot_ThrowsCreatorContextMissing(ReviewOp op)
    {
        var store = CreatorStore();
        store.Items<StoryGenerationRequest>().Single().ContextSnapshotJson = "null";
        await Throws<ConflictException>(() => Call(Service(store), op), "CREATOR_CONTEXT_MISSING");
    }

    // ---------- Approve / ConfirmCreatorContent ----------

    [Fact]
    public async Task Approve_CreatorStory_ThrowsForbiddenUseConfirmContent()
    {
        var store = CreatorStore();
        await Throws<ForbiddenException>(() => Service(store).ApproveAsync(1, 1),
            "Nhà sáng tạo phải xác nhận nội dung ở bước xác nhận nội dung; duyệt công khai thuộc kiểm duyệt viên.");
    }

    [Fact]
    public async Task ConfirmCreatorContent_ParentStory_ThrowsForbiddenUseConfirmContent()
    {
        var store = StoryReviewServiceTests.SeedContentReviewWithAllArtifacts();
        await Throws<ForbiddenException>(() => Service(store).ConfirmCreatorContentAsync(1, 1, new() { VersionId = 1 }),
            "Nhà sáng tạo phải xác nhận nội dung ở bước xác nhận nội dung; duyệt công khai thuộc kiểm duyệt viên.");
    }

    [Fact]
    public async Task ConfirmCreatorContent_VersionIdZero_ThrowsBadRequest()
    {
        var store = CreatorStore();
        await Throws<BadRequestException>(() => Service(store).ConfirmCreatorContentAsync(1, 1, new() { VersionId = 0 }), "VersionId phải lớn hơn 0.");
    }

    private static GrayZoneContentCheckService ConfiguredModeration(Store store)
    {
        var evaluator = new Mock<IGrayZoneEvaluator>();
        evaluator.SetupGet(x => x.IsConfigured).Returns(true);
        return new GrayZoneContentCheckService(store, evaluator.Object,
            new GrayZoneWorkflowService(store, new Mock<IAuditLogWriter>().Object), new Mock<IChildProfileAccessGuard>().Object);
    }

    [Theory]
    [InlineData(ReviewOp.Approve)]
    [InlineData(ReviewOp.ConfirmCreator)]
    public async Task ModerationConfiguredWithoutCurrentVersion_ThrowsSavedVersionRequired(ReviewOp op)
    {
        var store = op == ReviewOp.Approve ? StoryReviewServiceTests.SeedContentReviewWithAllArtifacts() : CreatorStore();
        store.Items<StoryVersion>().Single().IsCurrent = false;
        await Throws<ConflictException>(() => Call(Service(store, moderation: ConfiguredModeration(store)), op), "SAVED_VERSION_REQUIRED");
    }

    [Theory]
    [InlineData(ReviewOp.Approve)]
    [InlineData(ReviewOp.ConfirmCreator)]
    public async Task ContentNotReadyForMedia_ThrowsBadRequest(ReviewOp op)
    {
        var store = op == ReviewOp.Approve ? StoryReviewServiceTests.SeedContentReview() : CreatorStore();
        if (op == ReviewOp.ConfirmCreator)
        {
            store.Repository<StoryVocabulary>().DeleteRange(store.Items<StoryVocabulary>());
            store.Repository<QuizItem>().DeleteRange(store.Items<QuizItem>());
        }
        var error = await Assert.ThrowsAsync<BadRequestException>(() => Call(Service(store), op));
        Assert.StartsWith(NotReadyPrefix, error.Message);
        Assert.Empty(store.Items<StoryGenerationJob>());
    }

    [Fact]
    public async Task ConfirmCreatorContent_CurrentVersionWithoutContent_ThrowsBadRequest()
    {
        var store = CreatorStore();
        store.Items<StoryVersion>().Single().Content = null!;
        await Throws<BadRequestException>(() => Service(store).ConfirmCreatorContentAsync(1, 1, new() { VersionId = 1 }),
            "Truyện chưa có phiên bản hiện tại nên chưa tạo được hình ảnh và giọng đọc.");
    }

    // ---------- Story review ----------

    [Fact]
    public async Task CompleteStoryReview_ReadingOnlyStoryOutsideContentReview_ThrowsNotReady()
    {
        var store = StoryReviewServiceTests.SeedContentReview();
        var story = store.Items<Story>().Single();
        story.OutputMode = StoryOutputMode.ReadingMediaOnly;
        story.Status = StoryStatus.Draft;
        await Throws<ConflictException>(() => Service(store).CompleteStoryReviewAsync(1, 1), "STORY_NOT_READY_FOR_REVIEW");
    }

    [Fact]
    public async Task GetStoryForReview_NoCurrentVersion_ThrowsNotFound()
    {
        var store = StoryReviewServiceTests.SeedContentReview();
        store.Items<StoryVersion>().Single().IsCurrent = false;
        await Throws<NotFoundException>(() => Service(store).GetStoryForReviewAsync(1, 1));
    }

    [Fact]
    public async Task UpdateStory_CreatorEditFailsSafetyCheck_ThrowsSafetyScoreNotMet()
    {
        var store = CreatorStore();
        var ai = new Mock<IAIStoryGenerationClient>();
        ai.Setup(x => x.EvaluateContentSafetyAsync(It.IsAny<EvaluateContentSafetyRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EvaluateContentSafetyResponse { IsAllowed = false, SafetyScore = 20 });
        await Throws<BadRequestException>(() => Call(Service(store, ai.Object), ReviewOp.UpdateStory), "CONTENT_SAFETY_SCORE_NOT_MET");
        Assert.Single(store.Items<StoryVersion>());
    }

    [Fact]
    public async Task CreateProposal_BlankInstruction_ThrowsBadRequest()
    {
        var store = StoryReviewServiceTests.SeedContentReview();
        await Throws<BadRequestException>(() => Service(store).CreateProposalAsync(1, 1, new PartialEditRequestDto
            { VersionId = 1, Instruction = " ", Selection = new TextSelectionDto { Start = 0, EndExclusive = 3 } }),
            "A valid text selection and edit instruction are required.");
    }

    [Fact]
    public async Task CreateProposal_SelectedTextNoLongerMatches_ThrowsBadRequest()
    {
        var store = StoryReviewServiceTests.SeedContentReview();
        await Throws<BadRequestException>(() => Service(store).CreateProposalAsync(1, 1, new PartialEditRequestDto
            { VersionId = 1, Instruction = "Vui hơn", Selection = new TextSelectionDto { Start = 0, EndExclusive = 3, Text = "Xyz" } }),
            "Đoạn bạn chọn không còn khớp với nội dung truyện hiện tại. Bạn tải lại trang rồi chọn lại nhé.");
    }

    // ---------- Quiz / vocabulary editing ----------

    [Theory]
    [InlineData("TrueFalse", "Đúng", "Câu hỏi đúng/sai cần chọn đáp án Đúng hoặc Sai.")]
    [InlineData("ShortAnswer", " ", "Câu hỏi trả lời ngắn cần có đáp án đúng.")]
    public async Task UpdateQuiz_InvalidCorrectAnswer_ThrowsBadRequest(string type, string answer, string message)
    {
        var store = StoryReviewServiceTests.SeedContentReviewWithAllArtifacts();
        await Throws<BadRequestException>(() => Service(store).UpdateQuizAsync(1, 1, new UpdateQuizRequestDto
        {
            VersionId = 1,
            Items = [new QuizItemDto { Type = type, Question = "Cáo nhỏ có vui không?", CorrectAnswer = answer }]
        }), message);
    }

    [Fact]
    public async Task UpdateVocabulary_BlankTerm_ThrowsBadRequest()
    {
        var store = StoryReviewServiceTests.SeedContentReviewWithAllArtifacts();
        await Throws<BadRequestException>(() => Service(store).UpdateVocabularyAsync(1, 1, new UpdateVocabularyRequestDto
        {
            VersionId = 1, Items = [new VocabularyItemDto { Term = " ", Definition = "Nơi có nhiều cây" }]
        }), "Mỗi từ vựng cần có từ và giải nghĩa, và các từ không được trùng nhau.");
    }

    [Fact]
    public async Task UpdateVocabulary_TermNotInStory_ThrowsBadRequest()
    {
        var store = StoryReviewServiceTests.SeedContentReviewWithAllArtifacts();
        await Throws<BadRequestException>(() => Service(store).UpdateVocabularyAsync(1, 1, new UpdateVocabularyRequestDto
        {
            VersionId = 1, Items = [new VocabularyItemDto { Term = "biển cả", Definition = "Vùng nước rộng" }]
        }), "Mỗi từ vựng phải xuất hiện trong nội dung truyện.");
    }
}
