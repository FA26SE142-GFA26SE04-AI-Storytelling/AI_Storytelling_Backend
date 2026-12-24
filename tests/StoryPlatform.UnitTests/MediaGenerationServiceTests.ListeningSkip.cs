using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests;

/// <summary>Tranh của một tương tác không vẽ được: người tạo bỏ tương tác đó để phần còn lại của gói hoàn tất.</summary>
public sealed partial class MediaGenerationServiceTests
{
    private sealed class RefusesOnePicture : IImageGenerationProvider
    {
        public int Calls { get; private set; }
        public Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default)
        {
            Calls++;
            if (specification.MustShow.Any(x => x.Contains("đèn lồng"))) throw new PermanentMediaGenerationException("GEMINI_IMAGE_LIKENESS_REFUSED");
            return Task.FromResult(new GeneratedMedia([1, 2, 3], "image/png"));
        }
    }

    private static StoryReviewServiceTests.FakeUnitOfWork SeedStuckPicture()
    {
        var uow = Seed();
        SeedCheckpoint(uow);
        SeedPicturePrediction(uow);
        uow.Items<Story>().Single().Source = StorySource.Ai;
        foreach (var interaction in uow.Items<ListeningInteraction>()) interaction.TargetAge = 7;
        return uow;
    }

    [Fact]
    public async Task Skipping_a_stuck_interaction_finishes_the_stopped_package_without_redrawing()
    {
        var uow = SeedStuckPicture();
        var images = new RefusesOnePicture();
        var service = Create(uow, image: images);
        Assert.False((await service.RunPackageAsync()).Success);
        var issue = Assert.Single((await service.GetProgressAsync(1, 1)).ListeningIssues);
        Assert.True(issue.CanSkip);
        var calls = images.Calls;

        await service.SkipListeningInteractionAsync(1, 1, issue.InteractionId);
        Assert.True((await service.RunPackageAsync()).Success);

        Assert.Equal(calls, images.Calls);
        Assert.True(uow.Items<ListeningInteraction>().Single(x => x.Id == 71).IsDeleted);
        Assert.False(uow.Items<ListeningInteraction>().Single(x => x.Id == 70).IsDeleted);
        var progress = await service.GetProgressAsync(1, 1);
        Assert.True(progress.IsGenerated);
        Assert.Empty(progress.ListeningIssues);
        Assert.Contains("7:PicturePrediction", uow.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateMediaPackage).GenerationMetadataJson);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("{\"narrationMode\":\"directed\",\"skippedListening\":[\"7:{0}\"]}", true)]
    [InlineData("{\"skippedListening\":[\"6:{0}\",\"7:Unknown\",5]}", false)]
    [InlineData("not json", false)]
    public async Task A_skipped_type_is_no_longer_required_for_its_age_only(string? metadata, bool complete)
    {
        var uow = Seed();
        var story = uow.Items<Story>().Single();
        (story.Source, story.OutputMode, story.AgeBand, story.ListeningTargetAge) = (StorySource.Ai, StoryOutputMode.Learning, "6-8", 7);
        var version = uow.Items<StoryVersion>().Single();
        version.Content = string.Join("\n\n", Enumerable.Range(1, 12).Select(i =>
            $"Đoạn {i}. Thỏ Trắng đi vào rừng tìm bạn. Thỏ Trắng nói: “Chào bạn Sóc Nhỏ!” Sóc Nhỏ vui vẻ chạy tới bên gốc cây sồi thật to."));
        var plan = ListeningInteractionPlanner.Create(7, new StoryBlockParser().Parse(version.Content));
        Assert.True(plan.Items.Count > 1);
        var id = 700;
        foreach (var item in plan.Items.Skip(1)) uow.Seed(new ListeningInteraction { Id = id++, StoryVersionId = 10, TargetAge = 7, Type = item.Type, StorySceneId = 1 });
        uow.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateMediaPackage).GenerationMetadataJson =
            metadata?.Replace("{0}", plan.Items[0].Type.ToString());

        var missing = (await new MediaReadinessService(uow).CheckAsync(10, null)).MissingListeningMedia;
        Assert.Equal(!complete, missing.Contains("age:7:listening-set"));
    }

    [Fact]
    public async Task Skipping_while_narration_is_still_running_completes_only_the_picture_branch()
    {
        var uow = SeedStuckPicture();
        var service = Create(uow, image: new RefusesOnePicture());
        await service.ProcessNextAsync();
        for (var i = 0; i < 10; i++) await service.ProcessBranchNextAsync(MediaType.Illustration);
        var branch = uow.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateIllustration);
        Assert.Equal(GenerationJobStatus.Failed, branch.Status);

        await service.SkipListeningInteractionAsync(1, 1, 71);

        Assert.Equal(GenerationJobStatus.Completed, branch.Status);
        Assert.True((await service.RunPackageAsync()).Success);
    }

    [Fact]
    public async Task Only_a_stuck_interaction_that_is_not_the_last_of_its_age_can_be_skipped()
    {
        var uow = SeedStuckPicture();
        var service = Create(uow, image: new RefusesOnePicture());
        Assert.False((await service.RunPackageAsync()).Success);

        Assert.Equal("LISTENING_INTERACTION_NOT_STUCK",
            (await Assert.ThrowsAsync<ConflictException>(() => service.SkipListeningInteractionAsync(1, 1, 70))).Message);
        await Assert.ThrowsAsync<NotFoundException>(() => service.SkipListeningInteractionAsync(1, 1, 999));
        uow.Items<ListeningInteraction>().Single(x => x.Id == 70).TargetAge = 8;
        Assert.False(Assert.Single((await service.GetProgressAsync(1, 1)).ListeningIssues).CanSkip);
        Assert.Equal("LISTENING_INTERACTION_REQUIRED",
            (await Assert.ThrowsAsync<ConflictException>(() => service.SkipListeningInteractionAsync(1, 1, 71))).Message);
        Assert.All(uow.Items<ListeningInteraction>(), x => Assert.False(x.IsDeleted));
    }
}
