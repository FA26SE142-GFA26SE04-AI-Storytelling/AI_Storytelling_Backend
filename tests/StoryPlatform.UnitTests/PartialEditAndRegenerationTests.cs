using System.Text.Json;
using Moq;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.CreatorAssistance;
using StoryPlatform.Application.Features.CreatorAssistance.Interfaces;
using StoryPlatform.Application.Features.StoryReview.DTOs;
using StoryPlatform.Application.Features.StoryReview.Services;
using StoryPlatform.Contracts.AI.CreatorAssistance;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Contracts.AI.Responses;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;
using AiQuizItem = StoryPlatform.Contracts.AI.Models.QuizItemDto;
using Store = StoryPlatform.UnitTests.StoryReviewServiceTests.FakeUnitOfWork;

namespace StoryPlatform.UnitTests;

/// <summary>AI hỗ trợ viết giả: trả về đúng một đoạn thay thế cho phần được chọn.</summary>
internal sealed class FakeAssistanceClient(string text = "Refined content...") : ICreatorAssistanceAiClient
{
    public AssistanceAiRequest? Last { get; private set; }

    public Task<AssistanceAiResult> GenerateAsync(AssistanceAiRequest request, CancellationToken ct = default)
    {
        Last = request;
        return Task.FromResult(new AssistanceAiResult
        {
            ResultType = "Trial",
            Patch = new("replace", request.Target.Start, request.Target.Length, text, "")
        });
    }
}

public sealed class PartialEditAndRegenerationTests
{
    private const string Quote = "Cáo nhỏ có chuyến phiêu lưu cùng bạn bè.";
    private readonly Mock<IAIStoryGenerationClient> _ai = new();
    private readonly InMemoryProposalCache _cache = new();
    private readonly FakeAssistanceClient _assistance = new("Cáo nhỏ vui vẻ.");

    private StoryReviewService Review(Store store, ICreatorAssistanceAiClient? assistance = null, TimeSpan? timeout = null) =>
        new(store, _ai.Object, _cache, assistance: assistance ?? _assistance) { PartialEditTimeout = timeout ?? TimeSpan.FromSeconds(30) };

    private static PartialEditRequestDto Edit(int start, int end, string instruction = "Vui hơn") =>
        new() { VersionId = 1, Selection = new() { Start = start, EndExclusive = end }, Instruction = instruction };

    private static void SetSafetyThreshold(Store store) =>
        store.Seed(new SafetyPolicy { Id = 1, ChildProfileId = 1, SafetyScoreThreshold = 80, MaxStoryLength = 900 });

    private void OnSafety(Func<EvaluateContentSafetyResponse> response) =>
        _ai.Setup(x => x.EvaluateContentSafetyAsync(It.IsAny<EvaluateContentSafetyRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(response);

    [Fact]
    public async Task Partial_edit_gives_the_whole_story_as_context_and_replaces_only_the_selection()
    {
        const string before = "Mở đầu dài.\n\n", selected = "  Cáo nhỏ đi chơi.\n\n", after = "Kết thúc đẹp.";
        var store = StoryReviewServiceTests.SeedContentReview();
        var version = store.Items<StoryVersion>().Single();
        version.Content = before + selected + after;

        var created = await Review(store).CreateProposalAsync(1, 1, Edit(before.Length, before.Length + selected.Length));
        await new ProposalService(_cache, store).ApplyProposalAsync(1, 1, created.ProposalId);

        var request = _assistance.Last!;
        Assert.Equal(("Trial", "SupportSelection"), (request.Mode, request.EntryPoint));
        Assert.Equal(before + selected + after, request.Snapshot.Content);
        Assert.Equal(new AssistanceTarget("selection", before.Length, selected.Length), request.Target);
        Assert.Equal(("Vui hơn", "Vui hơn"), (request.Goal, request.ConfirmedDirection));
        Assert.Equal(before + "  Cáo nhỏ vui vẻ.\n\n" + after, store.Items<StoryVersion>().Single().Content);
        _ai.Verify(x => x.RefineStoryContentAsync(It.IsAny<RefineStoryContentRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Partial_edit_of_a_parent_story_sends_the_child_policy()
    {
        var store = StoryReviewServiceTests.SeedContentReview();
        store.Items<Story>().Single().Scope = StoryScope.Parent;
        SetSafetyThreshold(store);
        store.Seed(new ContentCategory { Id = 5, Code = "ghost", DisplayName = "Ma quỷ", IsActive = true });
        store.Seed(new SafetyPolicyCategory { Id = 1, SafetyPolicyId = 1, ContentCategoryId = 5, Rule = PolicyRule.Blocked });

        await Review(store).CreateProposalAsync(1, 1, Edit(0, 3));

        Assert.Equal(["ghost: Ma quỷ"], _assistance.Last!.ChildPolicy!.BlockedCategories);
        Assert.Equal(80m, _assistance.Last.ChildPolicy.SafetyThreshold);
    }

    [Fact]
    public async Task Partial_edit_rejects_the_whole_story_and_long_requests_without_calling_ai()
    {
        var store = StoryReviewServiceTests.SeedContentReview();
        var length = store.Items<StoryVersion>().Single().Content!.Length;

        await Assert.ThrowsAsync<BadRequestException>(() => Review(store).CreateProposalAsync(1, 1, Edit(0, length)));
        await Assert.ThrowsAsync<BadRequestException>(() => Review(store).CreateProposalAsync(1, 1, Edit(0, 3, new string('a', 2001))));
        store.Items<StoryVersion>().Single().Content = new string('a', 10_050);
        await Assert.ThrowsAsync<BadRequestException>(() => Review(store).CreateProposalAsync(1, 1, Edit(0, 10_001)));

        Assert.Null(_assistance.Last);
    }

    [Fact]
    public async Task Partial_edit_never_creates_an_empty_proposal_and_stops_after_the_time_limit()
    {
        var store = StoryReviewServiceTests.SeedContentReview();
        var empty = await Assert.ThrowsAsync<AssistanceException>(() =>
            Review(store, new FakeAssistanceClient(" ")).CreateProposalAsync(1, 1, Edit(0, 3)));
        Assert.Equal("AI_OUTPUT_INVALID", empty.Code);

        var slow = new Mock<ICreatorAssistanceAiClient>();
        slow.Setup(x => x.GenerateAsync(It.IsAny<AssistanceAiRequest>(), It.IsAny<CancellationToken>()))
            .Returns<AssistanceAiRequest, CancellationToken>(async (_, token) => { await Task.Delay(Timeout.Infinite, token); return new(); });
        var timeout = await Assert.ThrowsAsync<AssistanceException>(() =>
            Review(store, slow.Object, TimeSpan.FromMilliseconds(50)).CreateProposalAsync(1, 1, Edit(0, 3)));
        Assert.Equal(("AI_TIMEOUT", 504), (timeout.Code, timeout.StatusCode));
    }

    [Fact]
    public async Task Applying_a_parent_edit_stores_the_safety_score_of_the_new_content()
    {
        var store = StoryReviewServiceTests.SeedContentReview();
        SetSafetyThreshold(store);
        var version = store.Items<StoryVersion>().Single();
        version.SafetyScore = 99;
        EvaluateContentSafetyRequest? evaluated = null;
        _ai.Setup(x => x.EvaluateContentSafetyAsync(It.IsAny<EvaluateContentSafetyRequest>(), It.IsAny<CancellationToken>()))
            .Callback<EvaluateContentSafetyRequest, CancellationToken>((request, _) => evaluated = request)
            .ReturnsAsync(new EvaluateContentSafetyResponse { IsAllowed = false, SafetyScore = 30 });
        var review = Review(store);
        var created = await review.CreateProposalAsync(1, 1, Edit(0, 3));

        await new ProposalService(_cache, store, review).ApplyProposalAsync(1, 1, created.ProposalId);

        Assert.StartsWith("Cáo nhỏ vui vẻ.", version.Content);
        Assert.Equal(version.Content, Assert.Single(evaluated!.Story.StorySections).Content);
        Assert.Equal(30m, version.SafetyScore);
    }

    [Fact]
    public async Task A_failed_safety_check_leaves_the_story_and_the_proposal_untouched()
    {
        var store = StoryReviewServiceTests.SeedContentReview();
        SetSafetyThreshold(store);
        var version = store.Items<StoryVersion>().Single();
        var original = version.Content;
        version.SafetyScore = 99;
        OnSafety(() => throw new HttpRequestException("down"));
        var review = Review(store);
        var created = await review.CreateProposalAsync(1, 1, Edit(0, 3));

        await Assert.ThrowsAsync<HttpRequestException>(() => new ProposalService(_cache, store, review).ApplyProposalAsync(1, 1, created.ProposalId));

        Assert.Equal((original, 99m), (version.Content, version.SafetyScore));
        Assert.Equal("pending", (await _cache.GetAsync(created.ProposalId))!.Status);
    }

    [Fact]
    public async Task A_story_changed_while_being_checked_is_not_overwritten()
    {
        var store = StoryReviewServiceTests.SeedContentReview();
        SetSafetyThreshold(store);
        var version = store.Items<StoryVersion>().Single();
        OnSafety(() =>
        {
            version.Content = "Nội dung người khác vừa lưu.";
            return new EvaluateContentSafetyResponse { IsAllowed = true, SafetyScore = 95 };
        });
        var review = Review(store);
        var created = await review.CreateProposalAsync(1, 1, Edit(0, 3));

        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            new ProposalService(_cache, store, review).ApplyProposalAsync(1, 1, created.ProposalId));

        Assert.Equal("STALE_PROPOSAL_VERSION", error.Message);
        Assert.Equal("Nội dung người khác vừa lưu.", version.Content);
    }

    [Fact]
    public async Task Regenerated_quiz_shows_the_current_list_and_saves_every_detail()
    {
        var store = StoryReviewServiceTests.SeedContentReviewWithAllArtifacts();
        var requests = new List<GenerateQuizRequest>();
        _ai.Setup(x => x.GenerateQuizAsync(It.IsAny<GenerateQuizRequest>(), It.IsAny<CancellationToken>()))
            .Callback<GenerateQuizRequest, CancellationToken>((request, _) => requests.Add(request))
            .ReturnsAsync(new GenerateQuizResponse
            {
                Items = [new AiQuizItem
                {
                    Type = "multiple_choice", Question = "Cáo nhỏ đi cùng ai?", Options = ["Bạn bè", "Một mình"], CorrectAnswer = "Bạn bè",
                    Explanation = "Truyện kể Cáo đi cùng bạn bè.", Hint = "Đọc câu cuối", LearningGoal = "recall", SourceQuote = Quote,
                    OptionFeedback = ["Đúng rồi", "Chưa đúng"]
                }]
            });
        var review = Review(store);

        var created = await review.CreateQuizProposalAsync(1, 1);
        var original = Assert.IsType<JsonElement>((await _cache.GetAsync(created.ProposalId))!.OriginalContent);
        await new ProposalService(_cache, store, review).ApplyProposalAsync(1, 1, created.ProposalId);

        Assert.Equal(3, original.GetProperty("items").GetArrayLength());
        Assert.Equal(24, requests.Sum(x => x.Batch!.TargetCount));
        var saved = Assert.Single(store.Items<QuizItem>());
        Assert.Equal(("Truyện kể Cáo đi cùng bạn bè.", "Đọc câu cuối", "recall"), (saved.Explanation, saved.Hint, saved.LearningGoal));
        Assert.Equal(["Đúng rồi", "Chưa đúng"], JsonSerializer.Deserialize<string[]>(saved.OptionFeedbackJson!)!);
        Assert.Equal(Quote, store.Items<StoryVersion>().Single().Content![saved.SourceStart!.Value..saved.SourceEnd!.Value]);
    }

    [Fact]
    public async Task Regenerated_vocabulary_keeps_quote_and_example()
    {
        var store = StoryReviewServiceTests.SeedContentReview();
        _ai.Setup(x => x.GenerateVocabularyAsync(It.IsAny<GenerateVocabularyRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GenerateVocabularyResponse
                { Items = [new GeneratedVocabularyItemDto("phiêu lưu", "Đi khám phá nơi mới") { SourceQuote = Quote, Example = Quote }] });
        var review = Review(store);

        await new ProposalService(_cache, store, review).ApplyProposalAsync(1, 1, (await review.CreateVocabularyProposalAsync(1, 1)).ProposalId);

        var saved = Assert.Single(store.Items<StoryVocabulary>());
        Assert.Equal((Quote, Quote), (saved.SourceQuote, saved.Example));
        Assert.NotNull(saved.SourceStart);
    }

    [Theory]
    [InlineData("vocabulary", "{\"items\":[]}")]
    [InlineData("vocabulary", "{\"items\":[{\"term\":\"\",\"definition\":\"x\"}]}")]
    [InlineData("quiz", "{\"items\":[]}")]
    [InlineData("quiz", "{}")]
    public async Task A_proposal_without_usable_items_keeps_the_current_learning_material(string artifact, string suggested)
    {
        var store = StoryReviewServiceTests.SeedContentReviewWithAllArtifacts();
        var id = await _cache.CreateAsync(new AIProposalDto
        {
            RequestedByUserId = 1, StoryId = 1, StoryVersionId = 1, ArtifactType = artifact, OperationType = "regenerate", Status = "pending",
            SuggestedContent = JsonSerializer.Deserialize<JsonElement>(suggested), CreatedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddHours(1)
        });

        await Assert.ThrowsAsync<BadRequestException>(() => new ProposalService(_cache, store).ApplyProposalAsync(1, 1, id));

        Assert.Equal((5, 3), (store.Items<StoryVocabulary>().Count(), store.Items<QuizItem>().Count()));
        Assert.Equal("pending", (await _cache.GetAsync(id))!.Status);
    }
}
