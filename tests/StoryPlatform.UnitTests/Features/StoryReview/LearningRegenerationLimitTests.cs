using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AIStoryInput.Interfaces;
using StoryPlatform.Application.Features.AIStoryInput.Models;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.CreatorAuthoring.Services;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Application.Features.StoryReview.DTOs;
using StoryPlatform.Application.Features.StoryReview.Interfaces;
using StoryPlatform.Application.Features.StoryReview.Services;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Contracts.AI.Responses;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.ListeningInteractions;
using Xunit;
using Store = StoryPlatform.UnitTests.StoryReviewServiceTests.FakeUnitOfWork;

namespace StoryPlatform.UnitTests.Features.StoryReview;

/// <summary>Giới hạn sinh lại học liệu theo từng phần của một truyện (spec 2026-12-20-learning-regeneration-limit).</summary>
public sealed class LearningRegenerationLimitTests
{
    private readonly PlanSettings _settings = new();
    private readonly InMemoryProposalCache _cache = new();
    private readonly Mock<IAIStoryGenerationClient> _ai = ListeningTestStory.AiClient();
    private bool _aiFails;

    public LearningRegenerationLimitTests()
    {
        _ai.Setup(x => x.GenerateVocabularyAsync(It.IsAny<GenerateVocabularyRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _aiFails ? throw new InvalidOperationException("AI hỏng") : new GenerateVocabularyResponse
            {
                Items = [new("Thỏ", "Bạn thỏ nhỏ"), new("rừng", "Nơi có nhiều cây"), new("sột soạt", "Tiếng lá cây khẽ kêu"),
                    new("bụi cây", "Lùm cây thấp"), new("bác Gấu", "Người bạn lớn tốt bụng")]
            });
        _ai.Setup(x => x.GenerateQuizAsync(It.IsAny<GenerateQuizRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _aiFails ? throw new InvalidOperationException("AI hỏng") : new GenerateQuizResponse
            {
                Items =
                [
                    new() { Type = "multiple_choice", Question = "Ai giúp Thỏ?", CorrectAnswer = "Bác Gấu", Options = ["Bác Gấu", "Sóc", "Cáo"] },
                    new() { Type = "true_false", Question = "Thỏ đi lạc.", CorrectAnswer = "true", Options = ["Đúng", "Sai"] },
                    new() { Type = "multiple_choice", Question = "Thỏ gặp ai?", CorrectAnswer = "Bác Gấu", Options = ["Bác Gấu", "Hổ", "Voi"] }
                ]
            });
    }

    private LearningRegenerationLedger Ledger(Store uow)
    {
        var settings = new Mock<IPlanSettingsProvider>();
        settings.Setup(x => x.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(_settings);
        var services = new ServiceCollection();
        services.AddScoped<IUnitOfWork>(_ => uow);
        services.AddSingleton(settings.Object);
        return new(uow, settings.Object, services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<LearningRegenerationLedger>.Instance);
    }

    private StoryReviewService Review(Store uow) =>
        new(uow, _ai.Object, _cache, new InMemoryReviewCompletionStore(), regenerations: Ledger(uow));

    private LearningArtifactService Artifacts(Store uow)
    {
        var guard = new Mock<IChildProfileAccessGuard>();
        return new(uow, _ai.Object, guard.Object, regenerations: Ledger(uow));
    }

    private static async Task<Store> SeedAsync(int age = 6)
    {
        var uow = ListeningTestStory.SeedReviewStory();
        uow.Items<Story>().Single().ListeningTargetAge = age;
        await ListeningTestStory.SeedPackageAsync(uow);
        return uow;
    }

    private static int Used(Store uow) => uow.Items<StoryLearningRegeneration>().Count(x => x.Status == LearningRegenerationStatus.Succeeded);

    private int AiCalls => _ai.Invocations.Count(x => x.Method.Name is "GenerateVocabularyAsync" or "GenerateQuizAsync" or "GenerateListeningInteractionAsync");

    private static void SeedRow(Store uow, LearningPart part, LearningRegenerationStatus status, TimeSpan age, int storyId = 1) =>
        uow.Seed(new StoryLearningRegeneration
        {
            Id = uow.Items<StoryLearningRegeneration>().Count + 1, StoryId = storyId, UserId = 1, Part = part.Key, TargetAge = part.TargetAge,
            Status = status, CreatedAt = DateTime.UtcNow - age
        });

    [Theory]
    [InlineData("vocabulary", "từ vựng")]
    [InlineData("quiz", "câu hỏi đọc hiểu")]
    public async Task Fourth_proposal_is_rejected_before_calling_ai(string artifact, string name)
    {
        var uow = await SeedAsync();
        var review = Review(uow);
        Task<CreateProposalResponseDto> Click() => artifact == "quiz" ? review.CreateQuizProposalAsync(1, 1) : review.CreateVocabularyProposalAsync(1, 1);
        for (var i = 0; i < 3; i++) await Click();
        var calls = AiCalls;

        var error = await Assert.ThrowsAsync<ConflictException>(Click);

        Assert.Equal($"REGENERATION_LIMIT_REACHED: đã dùng hết 3 lần sinh lại {name} miễn phí của truyện này.", error.Message);
        Assert.Equal((calls, 3), (AiCalls, Used(uow)));
        var counter = artifact == "quiz" ? (await review.GetQuizForReviewAsync(1, 1)).Regeneration : (await review.GetVocabularyForReviewAsync(1, 1)).Regeneration;
        Assert.Equal((3, 3, 0), (counter!.Used, counter.Limit, counter.Remaining));
    }

    [Fact]
    public async Task Each_listening_type_and_age_has_its_own_counter()
    {
        _settings.LearningRegenerationLimit = 1;
        var uow = await SeedAsync();
        var review = Review(uow);
        await review.CreateListeningProposalAsync(1, 1, ListeningInteractionType.RolePlay);

        var error = await Assert.ThrowsAsync<ConflictException>(() => review.CreateListeningProposalAsync(1, 1, ListeningInteractionType.RolePlay));
        await review.CreateListeningProposalAsync(1, 1, ListeningInteractionType.Checkpoint);

        Assert.Contains("“Nhập vai”", error.Message);
        Assert.Equal([("listening:RolePlay", (int?)6), ("listening:Checkpoint", 6)],
            uow.Items<StoryLearningRegeneration>().Select(x => (x.Part, x.TargetAge)));
        var counters = (await review.GetListeningForReviewAsync(1, 1)).Regenerations!;
        Assert.Equal(0, counters.Single(x => x is { Type: "RolePlay", TargetAge: 6 }).Remaining);
        var usage = await Ledger(uow).GetUsageAsync(1);
        Assert.Equal(1, usage.For(LearningPart.Listening(ListeningInteractionType.RolePlay, 7)).Remaining);
    }

    [Fact]
    public async Task Failed_generation_is_not_counted_and_discarding_does_not_give_the_turn_back()
    {
        var uow = await SeedAsync();
        var review = Review(uow);
        _aiFails = true;
        await Assert.ThrowsAnyAsync<Exception>(() => review.CreateVocabularyProposalAsync(1, 1));
        Assert.Equal(LearningRegenerationStatus.Failed, Assert.Single(uow.Items<StoryLearningRegeneration>()).Status);
        _aiFails = false;

        var created = await review.CreateVocabularyProposalAsync(1, 1);
        await new ProposalService(_cache, uow, review).DiscardProposalAsync(1, 1, created.ProposalId);

        Assert.Equal(1, (await review.GetVocabularyForReviewAsync(1, 1)).Regeneration!.Used);
    }

    [Fact]
    public async Task Cancelled_request_is_released()
    {
        var uow = await SeedAsync();
        using var cancel = new CancellationTokenSource();
        _ai.Setup(x => x.GenerateVocabularyAsync(It.IsAny<GenerateVocabularyRequest>(), It.IsAny<CancellationToken>()))
            .Returns(() => { cancel.Cancel(); return Task.FromCanceled<GenerateVocabularyResponse>(cancel.Token); });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Review(uow).CreateVocabularyProposalAsync(1, 1, cancel.Token));

        Assert.Equal(LearningRegenerationStatus.Failed, Assert.Single(uow.Items<StoryLearningRegeneration>()).Status);
    }

    [Fact]
    public async Task Only_recent_running_rows_count_and_remaining_never_goes_negative()
    {
        _settings.LearningRegenerationLimit = 2;
        var uow = await SeedAsync();
        SeedRow(uow, LearningPart.Quiz, LearningRegenerationStatus.Running, TimeSpan.FromMinutes(1));
        SeedRow(uow, LearningPart.Quiz, LearningRegenerationStatus.Running, TimeSpan.FromMinutes(6));
        SeedRow(uow, LearningPart.Quiz, LearningRegenerationStatus.Failed, TimeSpan.Zero);
        SeedRow(uow, LearningPart.Quiz, LearningRegenerationStatus.Succeeded, TimeSpan.Zero, storyId: 2);
        var ledger = Ledger(uow);
        Assert.Equal(1, (await ledger.GetUsageAsync(1)).For(LearningPart.Quiz).Used);

        for (var i = 0; i < 3; i++) SeedRow(uow, LearningPart.Quiz, LearningRegenerationStatus.Succeeded, TimeSpan.FromDays(9));
        Assert.Equal((4, 0), ((await ledger.GetUsageAsync(1)).For(LearningPart.Quiz).Used, (await ledger.GetUsageAsync(1)).For(LearningPart.Quiz).Remaining));
    }

    [Fact]
    public async Task Missing_learning_is_created_free_even_with_no_turns_left()
    {
        _settings.LearningRegenerationLimit = 0;
        var uow = await SeedAsync();
        foreach (var item in uow.Items<ListeningInteraction>().Where(x => x.Type == ListeningInteractionType.RolePlay)) item.IsDeleted = true;
        foreach (var word in uow.Items<StoryVocabulary>().ToList()) uow.Repository<StoryVocabulary>().Delete(word);

        var result = await Artifacts(uow).GenerateArtifactsAsync(1, 1,
            new() { IncludeVocabulary = true, IncludeQuiz = false, IncludeListening = true, MissingListeningOnly = true, SkipListening = [] });

        Assert.Equal((5, 1, 0), (result.VocabularyCount, result.ListeningCount, result.ListeningRemaining));
        Assert.Empty(uow.Items<StoryLearningRegeneration>());
        await Assert.ThrowsAsync<ConflictException>(() => Review(uow).CreateListeningProposalAsync(1, 1, ListeningInteractionType.RolePlay));
    }

    [Fact]
    public async Task Replacing_existing_learning_counts_and_one_exhausted_part_blocks_the_whole_request()
    {
        _settings.LearningRegenerationLimit = 1;
        var uow = await SeedAsync();
        uow.Seed(new StoryVocabulary { Id = 900, StoryVersionId = uow.Items<StoryVersion>().Single(x => x.IsCurrent).Id, Term = "Thỏ", Definition = "Bạn thỏ" });
        uow.Seed(new QuizItem { Id = 900, StoryVersionId = uow.Items<StoryVersion>().Single(x => x.IsCurrent).Id, Question = "Ai?", CorrectAnswer = "true", Type = QuizType.TrueFalse });
        var artifacts = Artifacts(uow);
        await artifacts.GenerateArtifactsAsync(1, 1, new() { IncludeVocabulary = false, IncludeQuiz = true, IncludeListening = false });
        Assert.Equal("quiz", Assert.Single(uow.Items<StoryLearningRegeneration>()).Part);
        var calls = AiCalls;

        await Assert.ThrowsAsync<ConflictException>(() =>
            artifacts.GenerateArtifactsAsync(1, 1, new() { IncludeVocabulary = true, IncludeQuiz = true, IncludeListening = false }));

        Assert.Equal(calls, AiCalls);
        Assert.Single(uow.Items<StoryLearningRegeneration>());
    }

    [Fact]
    public async Task Rebuilding_a_valid_listening_set_counts_every_type()
    {
        var uow = await SeedAsync();

        await Artifacts(uow).GenerateArtifactsAsync(1, 1, new() { IncludeVocabulary = false, IncludeQuiz = false, IncludeListening = true });

        Assert.NotEmpty(uow.Items<StoryLearningRegeneration>());
        Assert.All(uow.Items<StoryLearningRegeneration>(), x => Assert.Equal((LearningRegenerationStatus.Succeeded, (int?)6), (x.Status, x.TargetAge)));
        Assert.Equal(uow.Items<ListeningInteraction>().Where(x => !x.IsDeleted && x.TargetAge == 6).Select(x => "listening:" + x.Type).Distinct().Order(),
            uow.Items<StoryLearningRegeneration>().Select(x => x.Part).Order());
    }

    [Fact]
    public async Task A_new_version_keeps_the_counter()
    {
        var uow = await SeedAsync();
        await Review(uow).CreateVocabularyProposalAsync(1, 1);
        uow.Items<StoryVersion>().Single(x => x.IsCurrent).Id = 77;

        Assert.Equal(1, (await Review(uow).GetVocabularyForReviewAsync(1, 1)).Regeneration!.Used);
    }

    [Fact]
    public async Task Someone_without_access_gets_the_old_error_and_reserves_nothing()
    {
        _settings.LearningRegenerationLimit = 0;
        var uow = await SeedAsync();

        var error = await Assert.ThrowsAnyAsync<Exception>(() => Review(uow).CreateVocabularyProposalAsync(999, 1));

        Assert.DoesNotContain("REGENERATION_LIMIT_REACHED", error.Message);
        Assert.Empty(uow.Items<StoryLearningRegeneration>());
    }

    [Fact]
    public async Task Manual_story_counts_only_after_the_first_complete_set_and_blocks_before_holding_credit()
    {
        _settings.LearningRegenerationLimit = 1;
        var (uow, service, quota) = Manual();
        var user = uow.Items<Story>().Single().AuthorUserId;
        await service.GenerateVocabularyAsync(user, 1);
        await service.GenerateQuizAsync(user, 1);
        await service.GenerateListeningAsync(user, 1, ListeningInteractionType.Checkpoint);
        Assert.Empty(uow.Items<StoryLearningRegeneration>());

        await service.GenerateVocabularyAsync(user, 1);
        await service.GenerateQuizAsync(user, 1);
        var package = await service.GenerateListeningAsync(user, 1, ListeningInteractionType.Checkpoint);
        Assert.Equal((3, 0, 0), (Used(uow), package.Vocabulary.Regeneration!.Remaining, package.Quiz.Regeneration!.Remaining));
        Assert.Equal(0, package.Listening.Regenerations!.Single(x => x.Type == "Checkpoint").Remaining);

        quota.Invocations.Clear();
        var calls = AiCalls;
        await Assert.ThrowsAsync<ConflictException>(() => service.GenerateVocabularyAsync(user, 1));
        await Assert.ThrowsAsync<ConflictException>(() => service.GenerateQuizAsync(user, 1));
        await Assert.ThrowsAsync<ConflictException>(() => service.GenerateListeningAsync(user, 1, ListeningInteractionType.Checkpoint));
        Assert.Equal(calls, AiCalls);
        Assert.Empty(quota.Invocations);

        // Bộ từ vựng không còn hợp lệ thì tạo lại được, không tính lần.
        foreach (var word in uow.Items<StoryVocabulary>().Skip(2).ToList()) uow.Repository<StoryVocabulary>().Delete(word);
        await service.GenerateVocabularyAsync(user, 1);
        Assert.Equal(3, Used(uow));
    }

    [Fact]
    public async Task Manual_EditingTheStory_DoesNotMakeRegenerationFreeAgain()
    {
        var (uow, service, quota) = Manual();
        var story = uow.Items<Story>().Single();
        (story.AuthoringRevisionToken, var user) = ("r0", story.AuthorUserId);
        await service.GenerateVocabularyAsync(user, 1);
        for (var i = 0; i < 3; i++) await service.GenerateVocabularyAsync(user, 1);
        Assert.Equal(3, Used(uow));

        var authoring = new CreatorAuthoringService(uow, new StoryPlatform.Application.Features.CreatorAuthoring.CreatorAuthoringOptions(),
            Mock.Of<StoryPlatform.Application.Features.CreatorAuthoring.Interfaces.IImportPreviewProtector>());
        await authoring.SaveContentAsync(user, 1, new()
        {
            OperationId = "edit", RevisionToken = story.AuthoringRevisionToken, BaseVersionId = uow.Items<StoryVersion>().Single(x => x.IsCurrent).Id,
            Title = "Thỏ", Content = ListeningTestStory.Content.Replace("ôm Thỏ vào lòng", "ôm chặt Thỏ vào lòng")
        });
        quota.Invocations.Clear();

        Assert.True((await service.GetPackageAsync(user, 1)).Vocabulary.Valid);
        await Assert.ThrowsAsync<ConflictException>(() => service.GenerateVocabularyAsync(user, 1));
        Assert.Equal(3, Used(uow));
        quota.Verify(x => x.HoldStoryCreditOnceAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private (Store Uow, CreatorManualLearningService Service, Mock<ITokenQuotaService> Quota) Manual()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        var story = uow.Items<Story>().Single();
        (story.Scope, story.Source, story.ChildProfileId, story.Status) = (StoryScope.Creator, StorySource.Manual, null, StoryStatus.Draft);
        (story.OutputMode, story.AgeBand, story.ListeningTargetAge, story.ReadingLevel) = (StoryOutputMode.Learning, "6-8", 6, 1);
        foreach (var v in uow.Items<StoryVocabulary>().ToList()) uow.Repository<StoryVocabulary>().Delete(v);
        foreach (var q in uow.Items<QuizItem>().ToList()) uow.Repository<QuizItem>().Delete(q);
        uow.Items<UserAccount>().Single(x => x.Id == story.AuthorUserId).Role = UserRole.ContentCreator;
        var input = new Mock<IAIStoryInputService>();
        input.Setup(x => x.ResolveCreatorSnapshotAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AIStoryInputContextSnapshot(null, "6-8", 1, "level_1", "vi", 1000, "always_manual", [], [], [], []));
        var quota = new Mock<ITokenQuotaService>();
        return (uow, new(uow, _ai.Object, new ListeningInteractionGenerator(uow, _ai.Object), input.Object, quota.Object, regenerations: Ledger(uow)), quota);
    }
}
