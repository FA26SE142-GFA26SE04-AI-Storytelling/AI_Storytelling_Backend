using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AIStoryInput.Interfaces;
using StoryPlatform.Application.Features.AIStoryInput.Models;
using StoryPlatform.Application.Features.CreatorAuthoring.Services;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.ListeningInteractions;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed class CreatorManualListeningServiceTests
{
    private static (StoryReviewServiceTests.FakeUnitOfWork Uow, CreatorManualListeningService Service,
        Mock<StoryPlatform.Application.Abstractions.AI.IAIStoryGenerationClient> Ai) Setup(
        StoryPlatform.Application.Features.TokenQuota.Interfaces.ITokenQuotaService? quota = null,
        StoryPlatform.Application.Abstractions.AI.IAccountAiActivityService? activity = null)
    {
        var uow = ListeningTestStory.SeedReviewStory();
        var story = uow.Items<Story>().Single();
        story.Scope = StoryScope.Creator;
        story.Source = StorySource.Manual;
        story.ChildProfileId = null;
        story.Status = StoryStatus.Draft;
        story.OutputMode = StoryOutputMode.ReadingMediaOnly;
        story.ReadingLevel = null;
        story.ExperienceMode = "listening";
        story.ListeningTargetAge = 6;
        uow.Items<UserAccount>().Single(x => x.Id == story.AuthorUserId).Role = UserRole.ContentCreator;
        var input = new Mock<IAIStoryInputService>();
        input.Setup(x => x.ResolveCreatorSnapshotAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AIStoryInputContextSnapshot(null, "6-8", 2, "level_2", "vi", 1000,
                "always_manual", [], [], [], []));
        var ai = ListeningTestStory.AiClient();
        return (uow, new CreatorManualListeningService(uow,
            new ListeningInteractionGenerator(uow, ai.Object), input.Object, quota, activity), ai);
    }

    [Theory]
    [InlineData(StoryOutputMode.ReadingMediaOnly)]
    [InlineData(StoryOutputMode.Learning)]
    public async Task Status_RejectsStoriesCreatedWithExplicitOutputMode(StoryOutputMode outputMode)
    {
        var (uow, service, _) = Setup();
        var story = uow.Items<Story>().Single();
        story.OutputMode = outputMode;
        story.ReadingLevel = 2;

        var error = await Assert.ThrowsAsync<ConflictException>(() => service.GetStatusAsync(story.AuthorUserId, story.Id));

        Assert.Equal("MANUAL_LISTENING_NOT_ENABLED", error.Message);
    }

    [Fact]
    public async Task Generate_HoldsCreditOnceInsideTransactionAndAdmitsAiActivity()
    {
        StoryReviewServiceTests.FakeUnitOfWork? fake = null;
        var inTransactionAtHold = false;
        var quota = new Mock<StoryPlatform.Application.Features.TokenQuota.Interfaces.ITokenQuotaService>(MockBehavior.Strict);
        quota.Setup(x => x.HoldStoryCreditOnceAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback(() => inTransactionAtHold = fake!.InTransaction).ReturnsAsync(true);
        var activity = new Mock<StoryPlatform.Application.Abstractions.AI.IAccountAiActivityService>();
        var (uow, service, _) = Setup(quota.Object, activity.Object);
        fake = uow;
        var story = uow.Items<Story>().Single();
        await service.GenerateAsync(story.AuthorUserId, story.Id, ListeningInteractionType.Checkpoint);
        Assert.True(inTransactionAtHold);
        quota.Verify(x => x.HoldStoryCreditOnceAsync(story.Id, It.IsAny<CancellationToken>()), Times.Once);
        activity.Verify(x => x.AdmitStoryAsync(story.AuthorUserId, It.IsAny<Story>(), AiActivityMode.FullCreation,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Generate_WhenAiFails_ReleasesTheCreditItJustHeld()
    {
        var quota = new Mock<StoryPlatform.Application.Features.TokenQuota.Interfaces.ITokenQuotaService>(MockBehavior.Strict);
        quota.Setup(x => x.HoldStoryCreditOnceAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        quota.Setup(x => x.ReleaseStoryCreditAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var activity = new Mock<StoryPlatform.Application.Abstractions.AI.IAccountAiActivityService>();
        var (uow, service, ai) = Setup(quota.Object, activity.Object);
        ai.Setup(x => x.GenerateListeningInteractionAsync(It.IsAny<StoryPlatform.Contracts.AI.Requests.GenerateListeningInteractionRequest>(),
            It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("AI down"));
        var story = uow.Items<Story>().Single();
        await Assert.ThrowsAnyAsync<Exception>(() => service.GenerateAsync(story.AuthorUserId, story.Id, ListeningInteractionType.Checkpoint));
        quota.Verify(x => x.ReleaseStoryCreditAsync(story.Id, It.IsAny<CancellationToken>()), Times.Once);
        activity.Verify(x => x.ReconcileStoryAiActivityAsync(story.AuthorUserId, story.Id, It.IsAny<CancellationToken>(), null), Times.Once);
    }

    [Fact]
    public async Task Status_ListsFiveTypesForPinnedAge()
    {
        var (uow, service, _) = Setup();
        var status = await service.GetStatusAsync(uow.Items<Story>().Single().AuthorUserId, uow.Items<Story>().Single().Id);
        Assert.Equal(6, status.Age);
        Assert.Equal(5, status.Types.Count);
        Assert.All(status.Types, item => Assert.False(item.Done));
        Assert.False(status.Complete);
    }

    [Fact]
    public async Task Generate_InsertsOneTypeAndIsIdempotent()
    {
        var (uow, service, ai) = Setup();
        var story = uow.Items<Story>().Single();
        var first = await service.GenerateAsync(story.AuthorUserId, story.Id, ListeningInteractionType.Checkpoint);
        var second = await service.GenerateAsync(story.AuthorUserId, story.Id, ListeningInteractionType.Checkpoint);
        Assert.True(first.Types.Single(x => x.Type == "Checkpoint").Done);
        Assert.True(second.Types.Single(x => x.Type == "Checkpoint").Done);
        Assert.Single(uow.Items<ListeningInteraction>(), x => x.Type == ListeningInteractionType.Checkpoint);
        Assert.All(uow.Items<ListeningInteraction>(), x => Assert.Equal(6, x.TargetAge));
        ai.Verify(x => x.GenerateListeningInteractionAsync(It.IsAny<StoryPlatform.Contracts.AI.Requests.GenerateListeningInteractionRequest>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Generate_AllPlannedTypes_CompletesValidatedSet()
    {
        var (uow, service, _) = Setup();
        var story = uow.Items<Story>().Single();
        var types = (await service.GetStatusAsync(story.AuthorUserId, story.Id)).Types;
        foreach (var item in types)
            await service.GenerateAsync(story.AuthorUserId, story.Id,
                Enum.Parse<ListeningInteractionType>(item.Type));

        var status = await service.GetStatusAsync(story.AuthorUserId, story.Id);
        Assert.True(status.Complete);
        Assert.All(status.Types, item => Assert.True(item.Done));
    }

    [Fact]
    public async Task ReadingStory_RejectsListeningStatus()
    {
        var (uow, service, _) = Setup();
        var story = uow.Items<Story>().Single();
        story.ExperienceMode = "reading";
        var error = await Assert.ThrowsAsync<ConflictException>(() => service.GetStatusAsync(story.AuthorUserId, story.Id));
        Assert.Equal("MANUAL_LISTENING_NOT_ENABLED", error.Message);
    }

    [Fact]
    public async Task Generate_RejectsTypeOutsidePinnedAgePlan()
    {
        var (uow, service, _) = Setup();
        var story = uow.Items<Story>().Single();
        var error = await Assert.ThrowsAsync<ConflictException>(() => service.GenerateAsync(story.AuthorUserId,
            story.Id, ListeningInteractionType.RelationshipMap));
        Assert.Equal("LISTENING_TYPE_NOT_IN_PLAN", error.Message);
    }

    [Fact]
    public async Task Generate_RejectsAnotherCreatorsStory()
    {
        var (uow, service, ai) = Setup();
        var story = uow.Items<Story>().Single();
        var other = new UserAccount { Id = story.AuthorUserId + 1, Role = UserRole.ContentCreator,
            Status = AccountStatus.Active };
        uow.Seed(other);
        await Assert.ThrowsAsync<NotFoundException>(() => service.GenerateAsync(other.Id,
            story.Id, ListeningInteractionType.Checkpoint));
        ai.Verify(x => x.GenerateListeningInteractionAsync(It.IsAny<StoryPlatform.Contracts.AI.Requests.GenerateListeningInteractionRequest>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task StoryCannotSupportOneType_OtherTypesStillComplete()
    {
        var (uow, service, _) = Setup();
        var story = uow.Items<Story>().Single();
        story.ListeningTargetAge = 8;
        uow.Items<StoryVersion>().Single(x => x.IsCurrent).Content = CreatorManualLearningServiceTests.OneLineDialogue;

        var status = await service.GetStatusAsync(story.AuthorUserId, story.Id);
        Assert.True(status.CanGenerate);
        Assert.Equal(4, status.Types.Count);
        foreach (var item in status.Types)
        {
            Assert.False(status.Complete);
            status = await service.GenerateAsync(story.AuthorUserId, story.Id, Enum.Parse<ListeningInteractionType>(item.Type));
        }

        Assert.True(status.Complete);
    }

    [Fact]
    public async Task TooFewParagraphs_IsRejected()
    {
        var (uow, service, _) = Setup();
        var story = uow.Items<Story>().Single();
        uow.Items<StoryVersion>().Single(x => x.IsCurrent).Content =
            string.Join("\n\n", ListeningTestStory.Content.Split("\n\n").Take(5));

        Assert.False((await service.GetStatusAsync(story.AuthorUserId, story.Id)).CanGenerate);
        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            service.GenerateAsync(story.AuthorUserId, story.Id, ListeningInteractionType.Checkpoint));
        Assert.Equal("LISTENING_PLAN_INFEASIBLE", error.Message);
    }
}
