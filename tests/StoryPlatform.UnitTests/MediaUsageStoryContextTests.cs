using System.Collections.Concurrent;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests;

/// <summary>Ghi lại truyện, job và cờ ngân sách đang mở tại đúng thời điểm nhà cung cấp AI được gọi.</summary>
internal sealed class UsageContextProbe : ITtsProvider, IImageGenerationProvider, IPictureObjectLocator, IAudioWordAligner, IIllustrationBeatPlanner
{
    public ConcurrentBag<(string Call, int? StoryId, int? JobId, bool Excluded)> Seen { get; } = [];
    public string ConfigurationFingerprint => "probe-voice";

    private void Note(string call) =>
        Seen.Add((call, AiUsageContext.Current?.StoryId, AiUsageContext.Current?.GenerationJobId, AiUsageContext.ExcludedFromBudget));

    public Task<GeneratedMedia> GenerateAsync(string exactSceneText, CancellationToken cancellationToken = default)
    {
        Note("speech");
        return Task.FromResult(new GeneratedMedia([4, 5, 6], "audio/mpeg"));
    }

    public Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default)
    {
        Note("image");
        return Task.FromResult(new GeneratedMedia([1, 2, 3], "image/png"));
    }

    public Task<LocatedObject?> LocateAsync(GeneratedMedia picture, string objectLabel, CancellationToken ct = default)
    {
        Note("locate");
        return Task.FromResult<LocatedObject?>(null);
    }

    public Task<IReadOnlyList<TimedWord>> RecognizeWordsAsync(byte[] audio, CancellationToken ct = default)
    {
        Note("wordTiming");
        return Task.FromResult<IReadOnlyList<TimedWord>>([]);
    }

    public Task<IReadOnlyList<IllustrationBeatSelection>> PlanAsync(IllustrationBeatPlanRequest request, CancellationToken cancellationToken = default)
    {
        Note("plan");
        return Task.FromResult<IReadOnlyList<IllustrationBeatSelection>>([new(1, 0, request.SceneText.Length, "Main visual moment")]);
    }

    /// <summary>Có gọi đủ các loại, và mọi lần gọi đều gắn truyện 1, không trừ ngân sách.</summary>
    public void AssertAllForStoryOne(bool hasJob, params string[] calls)
    {
        Assert.Equal(calls.Order(StringComparer.Ordinal), Seen.Select(x => x.Call).Distinct().Order(StringComparer.Ordinal));
        Assert.All(Seen, x =>
        {
            Assert.Equal(1, x.StoryId);
            Assert.True(x.Excluded, "Token trong luồng media không được trừ vào ngân sách của lượt đang giữ.");
            Assert.Equal(hasJob, x.JobId is not null);
        });
        Assert.Null(AiUsageContext.Current);
    }
}

public sealed partial class MediaGenerationServiceTests
{
    [Fact]
    public async Task UsageContext_MediaPackage_CoversPreparationImagesAndNarration()
    {
        var probe = new UsageContextProbe();
        Assert.True((await Create(Seed(), image: probe, tts: probe, planner: probe,
            options: new() { IllustrationsPerSceneWithoutInteractions = 3 }).RunPackageAsync()).Success);
        probe.AssertAllForStoryOne(hasJob: true, "plan", "image", "speech");
    }

    [Fact]
    public async Task UsageContext_ListeningInstructionBackfill()
    {
        var uow = Seed();
        SeedOldOrdering(uow);
        var probe = new UsageContextProbe();
        Assert.True(await Create(uow, tts: probe).BackfillListeningInstructionAudioAsync());
        probe.AssertAllForStoryOne(hasJob: false, "speech");
    }

    [Fact]
    public async Task UsageContext_QuizBackfill()
    {
        var uow = Seed();
        SeedQuiz(uow);
        var probe = new UsageContextProbe();
        Assert.True(await Create(uow, tts: probe).BackfillQuizAudioAsync());
        probe.AssertAllForStoryOne(hasJob: false, "speech");
    }

    [Fact]
    public async Task UsageContext_HotspotBackfill()
    {
        var uow = Seed();
        SeedPicture(uow);
        SeedSearch(uow, 7801);
        var probe = new UsageContextProbe();
        Assert.True(await Create(uow, storage: new ReadableStorage(), locator: probe).BackfillListeningHotspotsAsync());
        probe.AssertAllForStoryOne(hasJob: false, "locate");
    }

    [Fact]
    public async Task UsageContext_WordTimingBackfill()
    {
        var uow = Seed();
        SeedNarration(uow, 7802);
        var probe = new UsageContextProbe();
        Assert.True(await Create(uow, storage: new ReadableStorage(), aligner: probe).BackfillWordTimingsAsync());
        probe.AssertAllForStoryOne(hasJob: false, "wordTiming");
    }

    [Fact]
    public async Task UsageContext_CreatorChosenMedia()
    {
        var setup = CreatorManualMediaTests.Setup();
        await setup.Service.ConfirmAsync(1, 1, new(10, "rev1", "choose"));
        var probe = new UsageContextProbe();
        var media = Create(setup.Store, image: probe, tts: probe);
        Assert.True((await media.ProcessNextAsync()).Success);
        var scene = (await media.GetPackageAsync(1, 1)).Scenes[0];
        CreatorMediaCommand Command(string key) =>
            new(key, 10, setup.Store.Items<StoryVersion>().Single().MediaState.MediaPackageRevision, false);
        await media.SelectCreatorMediaAsync(1, 1, scene.Illustrations[0].BeatId, true, Command("image"), null, null);
        await media.SelectCreatorMediaAsync(1, 1, scene.Audio[0].SegmentId, false, Command("audio"), null, null);

        await media.ProcessBranchNextAsync(MediaType.Illustration);
        await media.ProcessBranchNextAsync(MediaType.TtsAudio);

        probe.AssertAllForStoryOne(hasJob: true, "image", "speech");
    }
}

public sealed partial class ParentStoryPackageTests
{
    [Fact]
    public async Task UsageContext_ParentPackage_MarksTheStory_WithoutTouchingItsBudget()
    {
        var f = new Fixture(); await f.Initialize();
        var (p, job) = await QueueMedia(f, new(Listening: true));
        await AddPicture(f, p);
        var probe = new UsageContextProbe();

        var result = await MediaWorker(f, probe, probe).ProcessNextAsync(default);

        Assert.True(result.Success, result.ErrorCode);
        Assert.Contains(probe.Seen, x => x.Call == "image");
        Assert.Contains(probe.Seen, x => x.Call == "speech");
        Assert.All(probe.Seen, x => Assert.Equal((f.StoryId, (int?)job.Id, true), (x.StoryId, x.JobId, x.Excluded)));
    }
}
