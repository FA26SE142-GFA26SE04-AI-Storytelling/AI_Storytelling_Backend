using System.Text.Json;
using Moq;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AiActivity.Services;
using StoryPlatform.Application.Features.StoryReview.DTOs;
using StoryPlatform.Application.Features.StoryReview.Services;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Contracts.AI.Responses;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;
using Store = StoryPlatform.UnitTests.StoryReviewServiceTests.FakeUnitOfWork;

namespace StoryPlatform.UnitTests;

/// <summary>Truyện AI viết chung cho nhóm bé: sửa bản chung phải theo hồ sơ chặt nhất của cả nhóm.</summary>
public sealed class FamilyAiStoryReviewTests
{
    private readonly Mock<IAIStoryGenerationClient> _ai = new();
    private readonly FakeAssistanceClient _assistance = new("Cáo nhỏ vui vẻ.");
    private EvaluateContentSafetyRequest? _safety;

    private StoryReviewService Review(Store store)
    {
        _ai.Setup(x => x.EvaluateContentSafetyAsync(It.IsAny<EvaluateContentSafetyRequest>(), It.IsAny<CancellationToken>()))
            .Callback<EvaluateContentSafetyRequest, CancellationToken>((request, _) => _safety = request)
            .ReturnsAsync(new EvaluateContentSafetyResponse { IsAllowed = true, SafetyScore = 91 });
        return new(store, _ai.Object, new InMemoryProposalCache(), assistance: _assistance);
    }

    private static Store Family()
    {
        var store = StoryReviewServiceTests.SeedContentReview();
        var story = store.Items<Story>().Single();
        story.Scope = StoryScope.Parent;
        story.Source = StorySource.Ai;
        story.AuthorUserId = 1;
        story.ChildProfileId = null;
        story.FamilyAudienceChildIdsJson = JsonSerializer.Serialize(new[] { 11, 12 });
        if (!store.Items<UserAccount>().Any(x => x.Id == 1))
            store.Seed(new UserAccount { Id = 1, Role = UserRole.User, Status = AccountStatus.Active });
        store.Seed(new SafetyPolicy { Id = 21, ChildProfileId = 11, SafetyScoreThreshold = 75, ReadabilityScoreThreshold = 60, MaxStoryLength = 320 });
        store.Seed(new SafetyPolicy { Id = 22, ChildProfileId = 12, SafetyScoreThreshold = 90, ReadabilityScoreThreshold = 40, MaxStoryLength = 900 });
        store.Seed(new LearningProfile { Id = 31, ChildProfileId = 11, ReadingLevel = 1 });
        store.Seed(new LearningProfile { Id = 32, ChildProfileId = 12, ReadingLevel = 3 });
        store.Seed(new ContentCategory { Id = 5, Code = "ghost", DisplayName = "Ma quỷ", IsActive = true });
        store.Seed(new ContentCategory { Id = 6, Code = "war", DisplayName = "Chiến tranh", IsActive = true });
        store.Seed(new SafetyPolicyCategory { Id = 1, SafetyPolicyId = 21, ContentCategoryId = 5, Rule = PolicyRule.Blocked });
        store.Seed(new SafetyPolicyCategory { Id = 2, SafetyPolicyId = 22, ContentCategoryId = 6, Rule = PolicyRule.Blocked });
        return store;
    }

    [Fact]
    public async Task Saving_the_shared_text_scores_it_against_the_blocked_topics_of_every_child()
    {
        var store = Family();
        var before = store.Items<StoryVersion>().Single(x => x.IsCurrent);

        await Review(store).UpdateStoryAsync(1, 1, new UpdateStoryRequestDto { VersionId = before.Id, Title = "Mới", Content = "Cáo nhỏ về nhà.", Lesson = "Chia sẻ" });

        Assert.Equal(["Chiến tranh", "Ma quỷ", "ghost", "war"], _safety!.BlockedTopics.Order(StringComparer.Ordinal));
        var saved = store.Items<StoryVersion>().Single(x => x.IsCurrent);
        Assert.Equal((before.Id, VersionEditType.HumanEdited, 91m), (saved.BaseVersionId, saved.EditType, saved.SafetyScore));
    }

    [Fact]
    public async Task Ai_rewrite_of_a_passage_receives_the_strictest_policy_of_the_group()
    {
        var store = Family();

        await Review(store).CreateProposalAsync(1, 1, new PartialEditRequestDto
            { VersionId = 1, Selection = new() { Start = 0, EndExclusive = 3 }, Instruction = "Dễ đọc hơn" });

        var policy = _assistance.Last!.ChildPolicy!;
        Assert.Equal((320, 1, 60m, 90m), (policy.MaxStoryWords, policy.ReadingLevel, policy.ReadabilityThreshold, policy.SafetyThreshold));
        Assert.Equal(["ghost: Ma quỷ", "war: Chiến tranh"], policy.BlockedCategories);
    }

    [Fact]
    public async Task Finalized_shared_text_cannot_be_rewritten_by_ai()
    {
        var store = Family();
        store.Seed(new StoryAuthoringOperation { Id = 1, StoryId = 1, StoryVersionId = 1, Kind = "parent-content-finalize" });

        var error = await Assert.ThrowsAsync<ConflictException>(() => Review(store).CreateProposalAsync(1, 1, new PartialEditRequestDto
            { VersionId = 1, Selection = new() { Start = 0, EndExclusive = 3 }, Instruction = "Dễ đọc hơn" }));

        Assert.Equal("FAMILY_AI_CONTENT_FINALIZED", error.Message);
        Assert.Null(_assistance.Last);
    }

    [Theory]
    [InlineData("Review", AiActivityMode.FullCreation)]
    [InlineData("Generating", AiActivityMode.FullCreation)]
    [InlineData("Confirmed", AiActivityMode.None)]
    [InlineData("Failed", AiActivityMode.None)]
    [InlineData("Stale", AiActivityMode.FullCreation)]
    public async Task Ai_slot_follows_the_packages_of_the_group(string secondPackage, AiActivityMode expected)
    {
        var store = Family();
        var story = store.Items<Story>().Single();
        story.AiActivityMode = AiActivityMode.FullCreation;
        store.Seed(new ParentStoryPackage { Id = 1, StoryId = 1, StoryVersionId = 1, ChildProfileId = 11, Status = secondPackage == "Stale" ? "Stale" : "Confirmed" });
        store.Seed(new ParentStoryPackage { Id = 2, StoryId = 1, StoryVersionId = 1, ChildProfileId = 12, Status = secondPackage });

        await new AccountAiActivityService(store).ReconcileStoryAiActivityAsync(1, 1);

        Assert.Equal(expected, story.AiActivityMode);
    }

    [Fact]
    public async Task Applying_a_partial_edit_proposal_creates_an_ai_refined_version_scores_safety_and_rotates_token()
    {
        var store = Family();
        var cache = new InMemoryProposalCache();
        _ai.Setup(x => x.EvaluateContentSafetyAsync(It.IsAny<EvaluateContentSafetyRequest>(), It.IsAny<CancellationToken>()))
            .Callback<EvaluateContentSafetyRequest, CancellationToken>((request, _) => _safety = request)
            .ReturnsAsync(new EvaluateContentSafetyResponse { IsAllowed = true, SafetyScore = 94 });
        var review = new StoryReviewService(store, _ai.Object, cache, assistance: _assistance);
        var proposals = new ProposalService(cache, store, review);
        var story = store.Items<Story>().Single();
        var oldToken = story.AuthoringRevisionToken;
        var before = store.Items<StoryVersion>().Single(x => x.IsCurrent);

        var created = await review.CreateProposalAsync(1, 1, new PartialEditRequestDto
            { VersionId = before.Id, Selection = new() { Start = 0, EndExclusive = 3 }, Instruction = "Dễ đọc hơn" });
        var applied = await proposals.ApplyProposalAsync(1, 1, created.ProposalId);

        Assert.True(applied.Success);
        Assert.False(before.IsCurrent);
        var current = store.Items<StoryVersion>().Single(x => x.IsCurrent);
        Assert.Equal((before.Id, VersionEditType.AiRefined, 94m), (current.BaseVersionId, current.EditType, current.SafetyScore));
        Assert.StartsWith("Cáo nhỏ vui vẻ.", current.Content);
        Assert.Equal(current.Content, story.Content);
        Assert.NotEqual(oldToken, story.AuthoringRevisionToken);
        Assert.Equal(["Chiến tranh", "Ma quỷ", "ghost", "war"], _safety!.BlockedTopics.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Applying_a_proposal_is_blocked_when_finalized_or_by_stranger_or_for_non_story_artifact()
    {
        var store = Family();
        var cache = new InMemoryProposalCache();
        var review = new StoryReviewService(store, _ai.Object, cache, assistance: _assistance);
        var proposals = new ProposalService(cache, store, review);
        var created = await review.CreateProposalAsync(1, 1, new PartialEditRequestDto
            { VersionId = 1, Selection = new() { Start = 0, EndExclusive = 3 }, Instruction = "Dễ đọc hơn" });

        // Người lạ không áp dụng được đề xuất của phụ huynh.
        await Assert.ThrowsAsync<NotFoundException>(() => proposals.ApplyProposalAsync(99, 1, created.ProposalId));

        // Đề xuất học liệu không áp dụng cho bản chung.
        var vocabProposalId = await cache.CreateAsync(new AIProposalDto
        {
            StoryId = 1, StoryVersionId = 1, RequestedByUserId = 1, ArtifactType = "vocabulary",
            OperationType = "regenerate", Status = "pending", CreatedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddHours(1)
        });
        await Assert.ThrowsAsync<ForbiddenException>(() => proposals.ApplyProposalAsync(1, 1, vocabProposalId));

        // Chốt bản chung rồi thì không áp dụng được đề xuất cũ.
        store.Seed(new StoryAuthoringOperation { Id = 1, StoryId = 1, StoryVersionId = 1, Kind = "parent-content-finalize" });
        var finalizedError = await Assert.ThrowsAsync<ConflictException>(() => proposals.ApplyProposalAsync(1, 1, created.ProposalId));
        Assert.Equal("FAMILY_AI_CONTENT_FINALIZED", finalizedError.Message);
    }
}
