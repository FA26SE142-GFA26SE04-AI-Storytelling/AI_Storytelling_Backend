using Moq;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AIStoryInput.Interfaces;
using StoryPlatform.Application.Features.AIStoryInput.Models;
using StoryPlatform.Application.Features.CreatorAuthoring.DTOs;
using StoryPlatform.Application.Features.CreatorAuthoring.Services;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.StoryReview.DTOs;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Contracts.AI.Responses;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.ListeningInteractions;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed class CreatorManualLearningServiceTests
{
    private static (StoryReviewServiceTests.FakeUnitOfWork Uow, CreatorManualLearningService Service,
        Mock<IAIStoryGenerationClient> Ai) Setup(
        ITokenQuotaService? quota = null,
        IAccountAiActivityService? activity = null,
        int age = 6)
    {
        var uow = ListeningTestStory.SeedReviewStory();
        var story = uow.Items<Story>().Single();
        story.Scope = StoryScope.Creator;
        story.Source = StorySource.Manual;
        story.ChildProfileId = null;
        story.Status = StoryStatus.Draft;
        story.OutputMode = StoryOutputMode.Learning;
        story.AgeBand = age <= 8 ? "6-8" : "9-10";
        story.ListeningTargetAge = age;
        story.ReadingLevel = Math.Clamp(age - 5, 1, 5);
        foreach (var v in uow.Items<StoryVocabulary>().ToList()) uow.Repository<StoryVocabulary>().Delete(v);
        foreach (var q in uow.Items<QuizItem>().ToList()) uow.Repository<QuizItem>().Delete(q);
        uow.Items<UserAccount>().Single(x => x.Id == story.AuthorUserId).Role = UserRole.ContentCreator;

        var input = new Mock<IAIStoryInputService>();
        input.Setup(x => x.ResolveCreatorSnapshotAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AIStoryInputContextSnapshot(null, story.AgeBand, story.ReadingLevel ?? 2,
                $"level_{story.ReadingLevel ?? 2}", "vi", 1000, "always_manual", [], [], [], []));

        var ai = ListeningTestStory.AiClient();
        ai.Setup(x => x.GenerateVocabularyAsync(It.IsAny<GenerateVocabularyRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GenerateVocabularyResponse
            {
                Items =
                [
                    new("Thỏ", "Bạn thỏ nhỏ"),
                    new("rừng", "Nơi có nhiều cây"),
                    new("sột soạt", "Tiếng lá cây khẽ kêu"),
                    new("bụi cây", "Lùm cây thấp"),
                    new("bác Gấu", "Người bạn lớn tốt bụng")
                ]
            });
        ai.Setup(x => x.GenerateQuizAsync(It.IsAny<GenerateQuizRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GenerateQuizResponse
            {
                Items =
                [
                    new() { Type = "multiple_choice", Question = "Ai giúp Thỏ tìm đường về?", CorrectAnswer = "Bác Gấu", Options = ["Bác Gấu", "Sóc", "Cáo"] },
                    new() { Type = "true_false", Question = "Thỏ đi lạc vào rừng khi trời tối.", CorrectAnswer = "true", Options = ["Đúng", "Sai"] },
                    new() { Type = "multiple_choice", Question = "Thỏ gặp bác Gấu ở đâu?", CorrectAnswer = "Gần bụi cây", Options = ["Gần bụi cây", "Bên bờ suối", "Trên núi"] }
                ]
            });

        return (uow, new CreatorManualLearningService(uow, ai.Object,
            new ListeningInteractionGenerator(uow, ai.Object), input.Object, quota, activity), ai);
    }

    [Fact]
    public async Task Generate_FullPackage_HoldsCreditOnceAndPassesEnsureReady()
    {
        var quota = new Mock<ITokenQuotaService>();
        var holds = 0;
        quota.Setup(x => x.HoldStoryCreditOnceAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Interlocked.Increment(ref holds) == 1);
        var activity = new Mock<IAccountAiActivityService>();
        var (uow, service, _) = Setup(quota.Object, activity.Object);
        var story = uow.Items<Story>().Single();
        var version = uow.Items<StoryVersion>().Single(x => x.IsCurrent);

        var afterVocab = await service.GenerateVocabularyAsync(story.AuthorUserId, story.Id);
        Assert.True(afterVocab.Vocabulary.Valid);
        Assert.False(afterVocab.ReadyToConfirm);

        var afterQuiz = await service.GenerateQuizAsync(story.AuthorUserId, story.Id);
        Assert.True(afterQuiz.Quiz.Valid);
        Assert.False(afterQuiz.ReadyToConfirm);

        ManualLearningPackageDto? pkg = afterQuiz;
        foreach (var item in pkg.Listening.Plan)
            pkg = await service.GenerateListeningAsync(story.AuthorUserId, story.Id,
                Enum.Parse<ListeningInteractionType>(item.Type));

        Assert.True(pkg!.Listening.Complete);
        Assert.True(pkg.ReadyToConfirm);
        Assert.Empty(pkg.BlockingIssues);
        await service.EnsureReadyForMediaAsync(story.AuthorUserId, story, version);
        quota.Verify(x => x.HoldStoryCreditOnceAsync(story.Id, It.IsAny<CancellationToken>()), Times.Exactly(7));
        quota.Verify(x => x.ReleaseStoryCreditAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GenerateVocabulary_FirstCallFails_ReleasesCreditAndReconciles()
    {
        var quota = new Mock<ITokenQuotaService>();
        quota.Setup(x => x.HoldStoryCreditOnceAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var activity = new Mock<IAccountAiActivityService>();
        var (uow, service, ai) = Setup(quota.Object, activity.Object);
        var story = uow.Items<Story>().Single();
        ai.Setup(x => x.GenerateVocabularyAsync(It.IsAny<GenerateVocabularyRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("AI_UNAVAILABLE"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GenerateVocabularyAsync(story.AuthorUserId, story.Id));
        quota.Verify(x => x.ReleaseStoryCreditAsync(story.Id, CancellationToken.None), Times.Once);
        activity.Verify(x => x.ReconcileStoryAiActivityAsync(story.AuthorUserId, story.Id, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task GenerateVocabulary_StoryConfirmedBeforeAiReturns_LeavesLearningAndMediaCreditIntact()
    {
        var quota = new Mock<ITokenQuotaService>();
        quota.Setup(x => x.HoldStoryCreditOnceAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var (uow, service, ai) = Setup(quota.Object);
        var story = uow.Items<Story>().Single();
        ai.Setup(x => x.GenerateVocabularyAsync(It.IsAny<GenerateVocabularyRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                story.Status = StoryStatus.MediaProcessing;
                return new GenerateVocabularyResponse { Items = [new("Thỏ", "Bạn thỏ nhỏ")] };
            });

        var error = await Assert.ThrowsAsync<ConflictException>(
            () => service.GenerateVocabularyAsync(story.AuthorUserId, story.Id));

        Assert.Equal("INVALID_STORY_STATUS", error.Message);
        Assert.Empty(uow.Items<StoryVocabulary>());
        quota.Verify(x => x.ReleaseStoryCreditAsync(story.Id, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GenerateQuiz_NormalizesLooseAiAnswersAndDropsShortAnswerForYoungAge()
    {
        var (uow, service, ai) = Setup();
        var story = uow.Items<Story>().Single();
        await service.GenerateVocabularyAsync(story.AuthorUserId, story.Id);
        ai.Setup(x => x.GenerateQuizAsync(It.IsAny<GenerateQuizRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GenerateQuizResponse
            {
                Items =
                [
                    new() { Type = "multiple_choice", Question = "Ai giúp Thỏ tìm đường về?", CorrectAnswer = "B", CorrectOptionIndex = 1, Options = ["Sóc", "Bác Gấu", "Cáo"] },
                    new() { Type = "true_false", Question = "Thỏ đi lạc vào rừng khi trời tối.", CorrectAnswer = "Đúng", Options = ["Đúng", "Sai"] },
                    new() { Type = "true_false", Question = "Thỏ gặp Cáo ở bụi cây.", CorrectAnswer = "Sai", CorrectOptionIndex = 1, Options = ["Đúng", "Sai"] },
                    new() { Type = "short_answer", Question = "Vì sao Thỏ sợ?", CorrectAnswer = "Vì trời tối", Options = [] },
                    new() { Type = "multiple_choice", Question = "Thỏ gặp bác Gấu ở đâu?", CorrectAnswer = "gần bụi cây", CorrectOptionIndex = 2, Options = ["Bên bờ suối", "Trên núi", "Gần bụi cây"] },
                    new() { Type = "multiple_choice", Question = "Câu hỏi hỏng", CorrectAnswer = "Z", CorrectOptionIndex = 9, Options = ["A1", "A2"] }
                ]
            });

        var pkg = await service.GenerateQuizAsync(story.AuthorUserId, story.Id);

        Assert.True(pkg.Quiz.Valid, pkg.Quiz.Issue);
        Assert.Equal(4, pkg.Quiz.Items.Count);
        Assert.DoesNotContain(pkg.Quiz.Items, x => x.Type == nameof(QuizType.ShortAnswer));
        Assert.Equal("Bác Gấu", pkg.Quiz.Items[0].CorrectAnswer);
        Assert.Equal("true", pkg.Quiz.Items[1].CorrectAnswer);
        Assert.Equal("false", pkg.Quiz.Items[2].CorrectAnswer);
        Assert.Equal("Gần bụi cây", pkg.Quiz.Items[3].CorrectAnswer);
    }

    [Fact]
    public async Task GenerateQuiz_YoungAge_AsksForTheFullSetWithoutShortAnswers()
    {
        var (uow, service, ai) = Setup();
        var story = uow.Items<Story>().Single();
        var requests = new List<GenerateQuizRequest>();
        ai.Setup(x => x.GenerateQuizAsync(It.IsAny<GenerateQuizRequest>(), It.IsAny<CancellationToken>()))
            .Callback<GenerateQuizRequest, CancellationToken>((request, _) => requests.Add(request))
            .ReturnsAsync(() => new GenerateQuizResponse
            {
                Items =
                [
                    new() { Type = "true_false", Question = $"Câu {requests.Count} về Thỏ?", CorrectAnswer = "true", Options = ["Đúng", "Sai"],
                        Explanation = "Theo truyện.", Hint = "Đọc lại", LearningGoal = "recall", OptionFeedback = ["Đúng rồi", "Chưa đúng"] },
                    new() { Type = "short_answer", Question = $"Vì sao {requests.Count}?", CorrectAnswer = "Vì trời tối" }
                ]
            });
        await service.GenerateVocabularyAsync(story.AuthorUserId, story.Id);

        var pkg = await service.GenerateQuizAsync(story.AuthorUserId, story.Id);

        Assert.Equal(24, requests.Sum(x => x.Batch!.TargetCount));
        Assert.All(requests, x => Assert.DoesNotContain("short_answer", x.Batch!.RequiredQuestionTypes));
        Assert.True(pkg.Quiz.Valid, pkg.Quiz.Issue);
        Assert.Equal(3, pkg.Quiz.Items.Count);
        Assert.All(pkg.Quiz.Items, x => Assert.Equal(("Theo truyện.", "Đọc lại", "recall"), (x.Explanation, x.Hint, x.LearningGoal)));
    }

    [Theory]
    [InlineData(5, 5)]
    [InlineData(0, 2)]
    public async Task GenerateQuiz_TooFewItems_NeverReplacesABiggerSet(int current, int expected)
    {
        var quota = new Mock<ITokenQuotaService>();
        quota.Setup(x => x.HoldStoryCreditOnceAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var (uow, service, ai) = Setup(quota.Object);
        var story = uow.Items<Story>().Single();
        for (var i = 1; i <= current; i++)
            uow.Seed(new QuizItem { Id = 100 + i, StoryVersionId = uow.Items<StoryVersion>().Single().Id, Type = QuizType.TrueFalse, Question = $"Cũ {i}", CorrectAnswer = "true" });
        ai.Setup(x => x.GenerateQuizAsync(It.IsAny<GenerateQuizRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GenerateQuizResponse
            {
                Items = [new() { Type = "true_false", Question = "Mới 1", CorrectAnswer = "true" }, new() { Type = "true_false", Question = "Mới 2", CorrectAnswer = "false" }]
            });

        if (current > 0)
        {
            var error = await Assert.ThrowsAsync<ConflictException>(() => service.GenerateQuizAsync(story.AuthorUserId, story.Id));
            Assert.Equal("LEARNING_ITEMS_NOT_ENOUGH", error.Message);
        }
        else await service.GenerateQuizAsync(story.AuthorUserId, story.Id);

        Assert.Equal(expected, uow.Items<QuizItem>().Count());
        quota.Verify(x => x.ReleaseStoryCreditAsync(story.Id, CancellationToken.None), current > 0 ? Times.Once() : Times.Never());
    }

    [Fact]
    public async Task GenerateQuiz_NoUsableItemAfterNormalizing_ThrowsAndReleasesCredit()
    {
        var quota = new Mock<ITokenQuotaService>();
        quota.Setup(x => x.HoldStoryCreditOnceAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var (uow, service, ai) = Setup(quota.Object);
        var story = uow.Items<Story>().Single();
        ai.Setup(x => x.GenerateQuizAsync(It.IsAny<GenerateQuizRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GenerateQuizResponse
            {
                Items = [new() { Type = "short_answer", Question = "Vì sao Thỏ sợ?", CorrectAnswer = "Vì trời tối" }]
            });

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GenerateQuizAsync(story.AuthorUserId, story.Id));
        Assert.Empty(uow.Items<QuizItem>());
        quota.Verify(x => x.ReleaseStoryCreditAsync(story.Id, CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task UpdateVocabularyAndQuiz_ValidatesAndPersistsCreatorEdits()
    {
        var (uow, service, _) = Setup();
        var story = uow.Items<Story>().Single();
        var version = uow.Items<StoryVersion>().Single(x => x.IsCurrent);

        var notInStory = await Assert.ThrowsAsync<BadRequestException>(() => service.UpdateVocabularyAsync(story.AuthorUserId, story.Id,
            new UpdateManualVocabularyRequestDto
            {
                VersionId = version.Id,
                Items =
                [
                    new() { Term = "Không có trong truyện", Definition = "Nghĩa" }
                ]
            }));
        Assert.Contains("nội dung truyện", notInStory.Message);

        var updatedVocab = await service.UpdateVocabularyAsync(story.AuthorUserId, story.Id, new UpdateManualVocabularyRequestDto
        {
            VersionId = version.Id,
            Items =
            [
                new() { Term = "Thỏ", Definition = "Bạn thỏ nhỏ" },
                new() { Term = "rừng", Definition = "Khu rừng nhiều cây" },
                new() { Term = "bụi cây", Definition = "Lùm cây xanh" },
                new() { Term = "bác Gấu", Definition = "Bác gấu hiền lành" },
                new() { Term = "Mẹ Thỏ", Definition = "Mẹ của thỏ con" }
            ]
        });
        Assert.True(updatedVocab.Vocabulary.Valid);
        Assert.Equal(5, updatedVocab.Vocabulary.Items.Count);

        var shortAnswerBlocked = await Assert.ThrowsAsync<BadRequestException>(() => service.UpdateQuizAsync(story.AuthorUserId, story.Id,
            new UpdateManualQuizRequestDto
            {
                VersionId = version.Id,
                Items = [new() { Type = "ShortAnswer", Question = "Ai giúp Thỏ?", CorrectAnswer = "Bác Gấu" }]
            }));
        Assert.Equal("QUIZ_TYPE_NOT_ALLOWED", shortAnswerBlocked.Message);

        var updatedQuiz = await service.UpdateQuizAsync(story.AuthorUserId, story.Id, new UpdateManualQuizRequestDto
        {
            VersionId = version.Id,
            Items =
            [
                new() { Type = "MultipleChoice", Question = "Ai tìm đường giúp Thỏ?", CorrectAnswer = "Bác Gấu", Choices = ["Bác Gấu", "Sóc"] },
                new() { Type = "TrueFalse", Question = "Trời tối làm Thỏ đi lạc?", CorrectAnswer = "true", Choices = ["Đúng", "Sai"] },
                new() { Type = "MultipleChoice", Question = "Ai ôm Thỏ ở cửa hang?", CorrectAnswer = "Mẹ Thỏ", Choices = ["Mẹ Thỏ", "Cáo"] }
            ]
        });
        Assert.True(updatedQuiz.Quiz.Valid);
        Assert.Equal(3, updatedQuiz.Quiz.Items.Count);
    }

    [Fact]
    public async Task GenerateListening_AllowsRegeneratingExistingType()
    {
        var (uow, service, ai) = Setup();
        var story = uow.Items<Story>().Single();
        await service.GenerateListeningAsync(story.AuthorUserId, story.Id, ListeningInteractionType.Checkpoint);
        await service.GenerateListeningAsync(story.AuthorUserId, story.Id, ListeningInteractionType.Checkpoint);

        ai.Verify(x => x.GenerateListeningInteractionAsync(
            It.Is<GenerateListeningInteractionRequest>(r => r.InteractionType == "Checkpoint"),
            It.IsAny<CancellationToken>()), Times.Exactly(2));
        Assert.Single(uow.Items<ListeningInteraction>(), x => !x.IsDeleted && x.Type == ListeningInteractionType.Checkpoint);
        Assert.Single(uow.Items<ListeningInteraction>(), x => x.IsDeleted && x.Type == ListeningInteractionType.Checkpoint);
    }

    [Fact]
    public async Task EnsureReadyForMedia_ThrowsSpecificCodeForEachMissingSection()
    {
        var (uow, service, _) = Setup();
        var story = uow.Items<Story>().Single();
        var version = uow.Items<StoryVersion>().Single(x => x.IsCurrent);

        var e1 = await Assert.ThrowsAsync<ConflictException>(() => service.EnsureReadyForMediaAsync(story.AuthorUserId, story, version));
        Assert.Equal("MANUAL_VOCABULARY_REQUIRED", e1.Message);

        await service.GenerateVocabularyAsync(story.AuthorUserId, story.Id);
        var e2 = await Assert.ThrowsAsync<ConflictException>(() => service.EnsureReadyForMediaAsync(story.AuthorUserId, story, version));
        Assert.Equal("MANUAL_QUIZ_REQUIRED", e2.Message);

        await service.GenerateQuizAsync(story.AuthorUserId, story.Id);
        var e3 = await Assert.ThrowsAsync<ConflictException>(() => service.EnsureReadyForMediaAsync(story.AuthorUserId, story, version));
        Assert.Equal("MANUAL_LISTENING_REQUIRED", e3.Message);
    }

    [Fact]
    public async Task ReadingMediaOnlyStory_RejectsLearningPackage()
    {
        var (uow, service, _) = Setup();
        var story = uow.Items<Story>().Single();
        story.OutputMode = StoryOutputMode.ReadingMediaOnly;

        var error = await Assert.ThrowsAsync<ConflictException>(() => service.GetPackageAsync(story.AuthorUserId, story.Id));
        Assert.Equal("LEARNING_ARTIFACT_NOT_ENABLED", error.Message);
    }

    // Chỉ một lượt thoại nên không làm được "Đọc luân phiên"; các loại khác vẫn đủ điều kiện.
    internal static readonly string OneLineDialogue = ListeningTestStory.Content.Replace("\nBác Gấu đáp: \"Bác đây, đừng sợ nhé!\"", "");

    [Fact]
    public async Task Listening_StoryCannotSupportOneType_OtherTypesStillCompleteThePackage()
    {
        var (uow, service, _) = Setup(age: 8);
        var story = uow.Items<Story>().Single();
        var version = uow.Items<StoryVersion>().Single(x => x.IsCurrent);
        version.Content = OneLineDialogue;

        var start = await service.GetPackageAsync(story.AuthorUserId, story.Id);
        Assert.True(start.Listening.CanGenerate);
        Assert.Contains("Đọc luân phiên", start.Listening.ShortfallReason);
        Assert.Equal(4, start.Listening.Plan.Count);
        Assert.Contains("Cần sinh đủ bộ tương tác khi nghe.", start.BlockingIssues);
        Assert.DoesNotContain(start.Listening.ShortfallReason, start.BlockingIssues);
        var missing = await Assert.ThrowsAsync<ConflictException>(() =>
            service.GenerateListeningAsync(story.AuthorUserId, story.Id, ListeningInteractionType.AlternateReading));
        Assert.Equal("LISTENING_TYPE_NOT_IN_PLAN", missing.Message);

        await service.GenerateVocabularyAsync(story.AuthorUserId, story.Id);
        var package = await service.GenerateQuizAsync(story.AuthorUserId, story.Id);
        foreach (var item in start.Listening.Plan)
        {
            Assert.False(package.Listening.Complete);
            package = await service.GenerateListeningAsync(story.AuthorUserId, story.Id, Enum.Parse<ListeningInteractionType>(item.Type));
        }

        Assert.True(package.Listening.Complete);
        Assert.True(package.ReadyToConfirm);
        await service.EnsureReadyForMediaAsync(story.AuthorUserId, story, version);
    }

    [Fact]
    public async Task Listening_TooFewParagraphs_IsRejectedBeforeAiAndCredit()
    {
        var quota = new Mock<ITokenQuotaService>(MockBehavior.Strict);
        var (uow, service, ai) = Setup(quota.Object);
        var story = uow.Items<Story>().Single();
        uow.Items<StoryVersion>().Single(x => x.IsCurrent).Content =
            string.Join("\n\n", ListeningTestStory.Content.Split("\n\n").Take(5));

        var package = await service.GetPackageAsync(story.AuthorUserId, story.Id);
        Assert.False(package.Listening.CanGenerate);
        Assert.False(package.Listening.Complete);
        Assert.Contains(package.BlockingIssues, x => x.Contains("ít nhất 6 đoạn"));

        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            service.GenerateListeningAsync(story.AuthorUserId, story.Id, ListeningInteractionType.Checkpoint));
        Assert.Equal("LISTENING_PLAN_INFEASIBLE", error.Message);
        ai.Verify(x => x.GenerateListeningInteractionAsync(It.IsAny<GenerateListeningInteractionRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
