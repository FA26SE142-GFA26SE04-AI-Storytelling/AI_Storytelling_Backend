using Microsoft.EntityFrameworkCore;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed partial class MediaGenerationServiceTests
{
    // Mỗi test dùng Id tương tác riêng: thời gian chờ thử lại của worker lưu theo Id nên dùng chung sẽ lẫn giữa các test.
    private sealed class FakeLocator(LocatedObject? answer) : IPictureObjectLocator
    {
        public List<string> Labels { get; } = [];
        public Task<LocatedObject?> LocateAsync(GeneratedMedia picture, string objectLabel, CancellationToken ct = default)
        {
            Labels.Add(objectLabel);
            return Task.FromResult(answer);
        }
    }

    private sealed class ReadableStorage : IMediaStorage
    {
        public Task<GeneratedMedia> ReadAsync(string storagePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GeneratedMedia([1, 2, 3], "image/png"));
        public Task<string> UploadAsync(string storagePath, Stream content, string mimeType, CancellationToken cancellationToken = default) =>
            Task.FromResult(storagePath);
        public Task<string> GetSignedUrlAsync(string storagePath, TimeSpan expiry, CancellationToken cancellationToken = default) =>
            Task.FromResult(storagePath);
        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private static readonly LocatedObject Found = new(0.40, 0.50, 0.20, 0.20, 0.9);

    // Một scene [0,3) có một beat và một tranh minh họa đã duyệt; Id 600/601/602.
    private static MediaAsset SeedPicture(StoryReviewServiceTests.FakeUnitOfWork uow)
    {
        uow.Seed(new StoryScene { Id = 600, StoryVersionId = 10, SceneIndex = 0, TextRangeStart = 0, TextRangeEnd = 3 });
        uow.Seed(new IllustrationBeat { Id = 601, StorySceneId = 600, BeatOrder = 1, StartOffset = 0, EndOffset = 3, VisualFocus = "x" });
        var picture = new MediaAsset
        {
            Id = 602, StoryVersionId = 10, StorySceneId = 600, IllustrationBeatId = 601, Type = MediaType.Illustration,
            Status = MediaStatus.Ready, ValidationStatus = ValidationStatus.Passed, IsCurrent = true, Url = "scene-0.png"
        };
        uow.Seed(picture);
        return picture;
    }

    private static ListeningInteraction SeedSearch(StoryReviewServiceTests.FakeUnitOfWork uow, int id, string? label = "Thỏ",
        int? packageId = null, bool deleted = false, int? sceneId = 600, string? hotspot = null)
    {
        var interaction = new ListeningInteraction
        {
            Id = id, StoryVersionId = 10, TargetAge = 7, Type = ListeningInteractionType.PictureSearch, AnchorOffset = FirstBlockEnd,
            SourceStart = 0, SourceEnd = 1, TargetLabel = label, Prompt = $"Tìm {label}", StorySceneId = sceneId,
            ParentStoryPackageId = packageId, IsDeleted = deleted, HotspotJson = hotspot
        };
        uow.Seed(interaction);
        return interaction;
    }

    [Fact]
    public async Task HotspotBackfill_LocatesTheMissingBox_OnTheCurrentPicture()
    {
        var uow = Seed();
        var picture = SeedPicture(uow);
        var interaction = SeedSearch(uow, 810);
        var locator = new FakeLocator(Found);
        var service = Create(uow, storage: new ReadableStorage(), locator: locator);

        Assert.True(await service.BackfillListeningHotspotsAsync());

        var box = HotspotBox.TryParse(interaction.HotspotJson);
        Assert.NotNull(box);
        Assert.Equal(picture.Id, box!.AssetId);
        Assert.Equal((0.40, 0.50, 0.20, 0.20), (box.X, box.Y, box.W, box.H));
        Assert.Equal(["Thỏ"], locator.Labels);
    }

    [Fact]
    public async Task HotspotBackfill_ProviderFindsNothing_RetriesOnlyAfterTheCooldown()
    {
        var uow = Seed();
        SeedPicture(uow);
        var interaction = SeedSearch(uow, 811);
        var locator = new FakeLocator(null);
        var service = Create(uow, storage: new ReadableStorage(), locator: locator);

        Assert.True(await service.BackfillListeningHotspotsAsync());
        Assert.Null(interaction.HotspotJson);
        Assert.False(await service.BackfillListeningHotspotsAsync());     // chưa hết thời gian chờ: không gọi dồn nhà cung cấp
        Assert.Single(locator.Labels);
    }

    [Fact]
    public async Task HotspotBackfill_ReviewerEditsTheLabel_IsLocatedAgainWithoutWaiting()
    {
        var uow = Seed();
        SeedPicture(uow);
        var interaction = SeedSearch(uow, 812, "Thỏ");
        var locator = new FakeLocator(null);
        var service = Create(uow, storage: new ReadableStorage(), locator: locator);
        Assert.True(await service.BackfillListeningHotspotsAsync());       // lần đầu không thấy "Thỏ"

        interaction.TargetLabel = "bụi cây";                                // người duyệt đổi tên đồ vật (hotspot vẫn null)
        Assert.True(await service.BackfillListeningHotspotsAsync());

        Assert.Equal(["Thỏ", "bụi cây"], locator.Labels);
    }

    [Fact]
    public async Task HotspotBackfill_AfterEditClearedAnOldBox_FindsTheNewOne()
    {
        var uow = Seed();
        var picture = SeedPicture(uow);
        var interaction = SeedSearch(uow, 813, "Thỏ", hotspot: new HotspotBox(picture.Id, 0.1, 0.1, 0.2, 0.2).ToJson());
        var service = Create(uow, storage: new ReadableStorage(), locator: new FakeLocator(Found));
        Assert.False(await service.BackfillListeningHotspotsAsync());       // đã có khung: không việc gì
        interaction.HotspotJson = null;                                      // review đã xóa khung sau khi sửa
        Assert.True(await service.BackfillListeningHotspotsAsync());
        Assert.Equal(0.40, HotspotBox.TryParse(interaction.HotspotJson)!.X);
    }

    [Theory]
    [InlineData(1, "Thỏ", false, 600)]      // gói phụ huynh: manifest đã chốt media
    [InlineData(2, "Thỏ", true, 600)]       // đã xóa mềm
    [InlineData(3, null, false, 600)]       // chưa có tên đồ vật
    [InlineData(4, "Thỏ", false, null)]     // chưa gắn scene
    public async Task HotspotBackfill_SkipsIneligibleInteractions(int variant, string? label, bool deleted, int? sceneId)
    {
        var uow = Seed();
        SeedPicture(uow);
        var locator = new FakeLocator(Found);
        SeedSearch(uow, 820 + variant, label, packageId: variant == 1 ? 5 : null, deleted: deleted, sceneId: sceneId);
        var service = Create(uow, storage: new ReadableStorage(), locator: locator);

        Assert.False(await service.BackfillListeningHotspotsAsync());

        Assert.Empty(locator.Labels);
    }

    [Fact]
    public async Task HotspotBackfill_NoLocatorConfigured_DoesNothing()
    {
        var uow = Seed();
        SeedPicture(uow);
        var interaction = SeedSearch(uow, 830);
        Assert.False(await Create(uow, storage: new ReadableStorage()).BackfillListeningHotspotsAsync());
        Assert.Null(interaction.HotspotJson);
    }

    [Fact]
    public async Task HotspotBackfill_PictureNotReadyYet_LeavesTheBoxEmpty()
    {
        var uow = Seed();
        var picture = SeedPicture(uow);
        picture.ValidationStatus = ValidationStatus.Pending;
        var interaction = SeedSearch(uow, 831);
        var locator = new FakeLocator(Found);
        await Create(uow, storage: new ReadableStorage(), locator: locator).BackfillListeningHotspotsAsync();
        Assert.Null(interaction.HotspotJson);
        Assert.Empty(locator.Labels);
    }

    [Fact]
    public async Task HotspotBackfill_UnusableBoxFromProvider_IsRejected()
    {
        var uow = Seed();
        SeedPicture(uow);
        var interaction = SeedSearch(uow, 832);
        var service = Create(uow, storage: new ReadableStorage(), locator: new FakeLocator(new LocatedObject(0.9, 0.9, 0.5, 0.5, 0.9)));
        await service.BackfillListeningHotspotsAsync();
        Assert.Null(interaction.HotspotJson);
    }

    [Fact]
    public async Task HotspotBackfill_TrueFalseEvidence_IsLocatedOnThePictureOfTheAnchorScene()
    {
        var uow = Seed();
        var picture = SeedPicture(uow);
        uow.Seed(new ListeningInteraction { Id = 833, StoryVersionId = 10, TargetAge = 7, Type = ListeningInteractionType.TrueFalse,
            AnchorOffset = FirstBlockEnd, StorySceneId = 600 });
        var evidence = new ListeningInteractionOption { Id = 940, ListeningInteractionId = 833, SortOrder = 1, Text = "Thỏ nghe tiếng động",
            IsMatch = true, ImageDescription = "bụi cây" };
        var noEvidence = new ListeningInteractionOption { Id = 941, ListeningInteractionId = 833, SortOrder = 2, Text = "Thỏ ngủ" };
        uow.Seed(evidence);
        uow.Seed(noEvidence);
        var locator = new FakeLocator(Found);
        Assert.True(await Create(uow, storage: new ReadableStorage(), locator: locator).BackfillListeningHotspotsAsync());
        Assert.Equal(["bụi cây"], locator.Labels);
        Assert.Equal(picture.Id, HotspotBox.TryParse(evidence.HotspotJson)!.AssetId);
        Assert.Null(noEvidence.HotspotJson);
    }

    [Fact]
    public async Task RunPackage_LocatesPictureSearchHotspotsOnceTheIllustrationIsReady()
    {
        var uow = Seed();
        var interaction = new ListeningInteraction { Id = 834, StoryVersionId = 10, TargetAge = 7, Type = ListeningInteractionType.PictureSearch,
            AnchorOffset = FirstBlockEnd, SourceStart = 0, SourceEnd = 1, TargetLabel = "A", Prompt = "Tìm A" };
        uow.Seed(interaction);
        var locator = new FakeLocator(Found);
        Assert.True((await Create(uow, storage: new ReadableStorage(), locator: locator).RunPackageAsync()).Success);
        var box = HotspotBox.TryParse(interaction.HotspotJson);
        Assert.NotNull(box);
        Assert.Contains(uow.Items<MediaAsset>(), x => x.Id == box!.AssetId && x.Type == MediaType.Illustration && x.IsCurrent);
        Assert.NotEmpty(locator.Labels);
    }

    // Bộ điều phối chạy song song có thể kiểm tra gói đúng lúc đang chờ định vị đồ vật trên tranh vẽ xong sau cùng.
    private sealed class LocatorDuringCheck(Func<Task> check) : IPictureObjectLocator
    {
        public int Calls { get; private set; }
        public async Task<LocatedObject?> LocateAsync(GeneratedMedia picture, string objectLabel, CancellationToken ct = default)
        {
            Calls++;
            await check();
            return Found;
        }
    }

    [Fact]
    public async Task PackageCheckedWhileTheLastPictureIsBeingLocated_WaitsForTheBox()
    {
        var uow = Seed();
        var story = uow.Items<Story>().Single();
        (story.Source, story.Scope, story.ChildProfileId) = (StorySource.Manual, StoryScope.Creator, null);
        (story.OutputMode, story.AgeBand, story.ListeningTargetAge) = (StoryOutputMode.Learning, "6-8", 7);
        uow.Items<UserAccount>().Single().Role = UserRole.ContentCreator;
        // Đồ vật nằm trong tranh của đoạn cuối, tranh được vẽ sau cùng.
        uow.Seed(new ListeningInteraction { Id = 835, StoryVersionId = 10, TargetAge = 7, Type = ListeningInteractionType.PictureSearch,
            AnchorOffset = StoryEnd, SourceStart = FirstBlockEnd, SourceEnd = StoryEnd, TargetLabel = "B", Prompt = "Tìm B" });
        var coordinator = Create(uow, storage: new ReadableStorage());
        var parent = uow.Items<StoryGenerationJob>().Single();
        var branchDuringCall = GenerationJobStatus.Pending;
        var locator = new LocatorDuringCheck(async () =>
        {
            await coordinator.ProcessNextAsync();
            branchDuringCall = uow.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateIllustration).Status;
        });
        var worker = Create(uow, storage: new ReadableStorage(), locator: locator);

        Assert.True((await worker.ProcessNextAsync()).Success);
        while ((await worker.ProcessBranchNextAsync(MediaType.TtsAudio)).JobFound) { }
        while ((await worker.ProcessBranchNextAsync(MediaType.Illustration)).JobFound) { }

        Assert.Equal(1, locator.Calls);
        Assert.Equal(GenerationJobStatus.Processing, branchDuringCall);
        Assert.NotEqual(GenerationJobStatus.Failed, parent.Status);
        await coordinator.ProcessNextAsync();
        Assert.Null(parent.ErrorCode);
        Assert.Equal(GenerationJobStatus.Completed, parent.Status);
        Assert.NotNull(HotspotBox.TryParse(uow.Items<ListeningInteraction>().Single(x => x.Id == 835).HotspotJson));
    }

    [Fact]
    public async Task LocatorTimesOut_ThePictureStillFinishes()
    {
        var uow = Seed();
        uow.Seed(new ListeningInteraction { Id = 836, StoryVersionId = 10, TargetAge = 7, Type = ListeningInteractionType.PictureSearch,
            AnchorOffset = FirstBlockEnd, SourceStart = 0, SourceEnd = 1, TargetLabel = "A", Prompt = "Tìm A" });
        var locator = new LocatorDuringCheck(() => throw new TaskCanceledException());
        Assert.True((await Create(uow, storage: new ReadableStorage(), locator: locator).RunPackageAsync()).Success);
        Assert.NotEqual(0, locator.Calls);
        Assert.All(uow.Items<MediaAssetGenerationTask>(), x => Assert.Equal(GenerationJobStatus.Completed, x.Status));
        Assert.Null(uow.Items<ListeningInteraction>().Single(x => x.Id == 836).HotspotJson);
    }

    // ---- Readiness: tương tác Tìm chi tiết cần khung đồ vật trên tranh hiện tại ----
    private static async Task<IReadOnlyList<string>> MissingMedia(StoryReviewServiceTests.FakeUnitOfWork uow)
    {
        var story = uow.Items<Story>().Single();
        story.Source = StorySource.Ai;
        story.OutputMode = StoryOutputMode.Learning;
        story.AgeBand = "6-8";
        return (await new MediaReadinessService(uow).CheckAsync(10, null)).MissingListeningMedia;
    }

    [Fact]
    public async Task Readiness_PictureSearchWithoutABox_IsNotReady()
    {
        var uow = Seed();
        SeedPicture(uow);
        SeedSearch(uow, 840);
        Assert.Contains("840:i:hotspot", await MissingMedia(uow));
    }

    [Fact]
    public async Task Readiness_PictureSearchWithABoxOnTheCurrentPicture_DoesNotNeedAHotspot()
    {
        var uow = Seed();
        var picture = SeedPicture(uow);
        SeedSearch(uow, 841, hotspot: new HotspotBox(picture.Id, 0.4, 0.5, 0.2, 0.2).ToJson());
        Assert.DoesNotContain("841:i:hotspot", await MissingMedia(uow));
    }

    [Fact]
    public async Task Readiness_BoxOfARetiredPicture_IsNotReady()
    {
        var uow = Seed();
        var picture = SeedPicture(uow);
        SeedSearch(uow, 842, hotspot: new HotspotBox(picture.Id, 0.4, 0.5, 0.2, 0.2).ToJson());
        picture.IsCurrent = false;
        Assert.Contains("842:i:hotspot", await MissingMedia(uow));
    }

    [Fact]
    public async Task Readiness_BoxOfAnotherScenesPicture_IsNotReady()
    {
        var uow = Seed();
        SeedPicture(uow);
        SeedSearch(uow, 843, hotspot: new HotspotBox(9999, 0.4, 0.5, 0.2, 0.2).ToJson());
        Assert.Contains("843:i:hotspot", await MissingMedia(uow));
    }

    // ---- Giới hạn số lần hỏi Google cho một đồ vật trên một tranh ----

    private sealed class ScriptedLocator(Func<string, LocatedObject?> answer) : IPictureObjectLocator
    {
        public List<string> Labels { get; } = [];
        public Task<LocatedObject?> LocateAsync(GeneratedMedia picture, string objectLabel, CancellationToken ct = default)
        {
            Labels.Add(objectLabel);
            return Task.FromResult(answer(objectLabel));
        }
    }

    private static ListeningInteractionOption SeedEvidence(StoryReviewServiceTests.FakeUnitOfWork uow, int id, string detail = "bụi cây")
    {
        uow.Seed(new ListeningInteraction { Id = id, StoryVersionId = 10, TargetAge = 7, Type = ListeningInteractionType.TrueFalse,
            AnchorOffset = FirstBlockEnd, StorySceneId = 600 });
        var option = new ListeningInteractionOption { Id = id, ListeningInteractionId = id, SortOrder = 1, Text = "Câu", IsMatch = true, ImageDescription = detail };
        uow.Seed(option);
        return option;
    }

    // Chạy bù nhiều lần, mỗi lần cách nhau quá thời gian chờ.
    private static async Task Backfill(MediaGenerationService service, int times, TimeSpan gap)
    {
        for (var i = 0; i < times; i++)
        {
            await service.BackfillListeningHotspotsAsync();
            Skip(service, gap);
        }
    }

    [Fact]
    public async Task HotspotBackfill_TrueFalseDetailNeverFound_StopsAfterThreeAnswers()
    {
        var uow = Seed();
        SeedPicture(uow);
        var option = SeedEvidence(uow, 8501);
        var locator = new FakeLocator(null);
        var service = Create(uow, storage: new ReadableStorage(), locator: locator);

        await Backfill(service, 10, TimeSpan.FromDays(2));

        Assert.Equal(3, locator.Labels.Count);
        Assert.Equal((3, 602), (option.HotspotMisses, option.HotspotMissAssetId!.Value));
        Assert.False(await service.BackfillListeningHotspotsAsync());
    }

    [Fact]
    public async Task HotspotBackfill_PictureSearchNeverFound_SlowsDownToOncePerDay_BecauseItBlocksTheStory()
    {
        var uow = Seed();
        SeedPicture(uow);
        var search = SeedSearch(uow, 8502);
        LocatedObject? answer = null;
        var locator = new ScriptedLocator(_ => answer);
        var service = Create(uow, storage: new ReadableStorage(), locator: locator);
        await Backfill(service, 3, TimeSpan.FromMinutes(16));
        Assert.Equal(3, locator.Labels.Count);

        await Backfill(service, 80, TimeSpan.FromMinutes(16));       // hơn 21 giờ tiếp theo
        Assert.Equal(3, locator.Labels.Count);

        Skip(service, TimeSpan.FromHours(4));
        answer = Found;
        Assert.True(await service.BackfillListeningHotspotsAsync());
        Assert.Equal(4, locator.Labels.Count);
        Assert.NotNull(search.HotspotJson);
        Assert.Equal(0, search.HotspotMisses);
        Assert.Null(search.HotspotMissAssetId);
    }

    [Fact]
    public async Task HotspotBackfill_ServiceUnavailable_DoesNotCountAsAMiss()
    {
        var uow = Seed();
        SeedPicture(uow);
        var option = SeedEvidence(uow, 8503);
        var locator = new ScriptedLocator(_ => throw new PictureLocatorUnavailableException("HTTP_403"));
        var service = Create(uow, storage: new ReadableStorage(), locator: locator);
        await Backfill(service, 6, TimeSpan.FromMinutes(16));
        Assert.Equal(6, locator.Labels.Count);
        Assert.Equal(0, option.HotspotMisses);
    }

    [Fact]
    public async Task HotspotBackfill_StorageError_DoesNotCountAsAMiss()
    {
        var uow = Seed();
        SeedPicture(uow);
        var option = SeedEvidence(uow, 8504);
        await Backfill(Create(uow, storage: new FailingReadStorage(), locator: new FakeLocator(null)), 4, TimeSpan.FromMinutes(16));
        Assert.Equal(0, option.HotspotMisses);
    }

    [Fact]
    public async Task HotspotBackfill_UnusableBox_CountsAsAMiss()
    {
        var uow = Seed();
        SeedPicture(uow);
        var option = SeedEvidence(uow, 8505);
        var locator = new FakeLocator(new LocatedObject(0.9, 0.9, 0.5, 0.5, 0.9));
        await Backfill(Create(uow, storage: new ReadableStorage(), locator: locator), 5, TimeSpan.FromMinutes(16));
        Assert.Equal(3, locator.Labels.Count);
        Assert.Null(option.HotspotJson);
    }

    [Fact]
    public async Task HotspotBackfill_ExhaustedDetailInTheSameStory_IsNotAskedAgainWithTheOthers()
    {
        var uow = Seed();
        SeedPicture(uow);
        SeedEvidence(uow, 8506, "đã hết lượt").HotspotMisses = 3;
        uow.Items<ListeningInteractionOption>().Single(x => x.Id == 8506).HotspotMissAssetId = 602;
        var search = SeedSearch(uow, 8507, "cái ao");
        (search.HotspotMisses, search.HotspotMissAssetId) = (3, 602);
        SeedSearch(uow, 8508, "Thỏ");
        var locator = new FakeLocator(null);
        var service = Create(uow, storage: new ReadableStorage(), locator: locator);

        await Backfill(service, 1, TimeSpan.FromMinutes(16));        // lần đầu sau khởi động: mục chặn truyện được thử một lần
        Assert.Equal(["Thỏ", "cái ao"], locator.Labels.Order(StringComparer.Ordinal));
        await Backfill(service, 1, TimeSpan.FromMinutes(16));
        Assert.Equal(["Thỏ", "Thỏ", "cái ao"], locator.Labels.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task HotspotBackfill_MissesOnAnotherPicture_DoNotCount()
    {
        var uow = Seed();
        SeedPicture(uow);
        var search = SeedSearch(uow, 8509);
        (search.HotspotMisses, search.HotspotMissAssetId) = (2, 9999);
        await Create(uow, storage: new ReadableStorage(), locator: new FakeLocator(null)).BackfillListeningHotspotsAsync();
        Assert.Equal((1, 602), (search.HotspotMisses, search.HotspotMissAssetId!.Value));
    }

    [Fact]
    public async Task HotspotBackfill_ItemRemovedDuringTheCall_IsNotCounted()
    {
        var uow = Seed();
        SeedPicture(uow);
        var option = SeedEvidence(uow, 8510);
        var search = SeedSearch(uow, 8516, "cái cây");
        var locator = new ScriptedLocator(_ => { option.IsDeleted = search.IsDeleted = true; return null; });
        await Create(uow, storage: new ReadableStorage(), locator: locator).BackfillListeningHotspotsAsync();
        Assert.NotEmpty(locator.Labels);
        Assert.Equal(0, option.HotspotMisses);
        Assert.Equal(0, search.HotspotMisses);
    }

    [Fact]
    public async Task HotspotBackfill_ExhaustedSearchOfAnOldVersion_IsNotRetriedDaily()
    {
        var uow = Seed();
        SeedPicture(uow);
        var search = SeedSearch(uow, 8517, "cổng làng");
        (search.HotspotMisses, search.HotspotMissAssetId) = (3, 602);
        uow.Items<StoryVersion>().Single().IsCurrent = false;
        var locator = new FakeLocator(null);
        Assert.False(await Create(uow, storage: new ReadableStorage(), locator: locator).BackfillListeningHotspotsAsync());
        Assert.Empty(locator.Labels);
    }

    [Fact]
    public async Task HotspotBackfill_StoryInTrash_IsNotLocated()
    {
        var uow = Seed();
        SeedPicture(uow);
        SeedSearch(uow, 8511);
        SeedEvidence(uow, 8512);
        uow.Items<Story>().Single().IsDeleted = true;
        var locator = new FakeLocator(null);
        Assert.False(await Create(uow, storage: new ReadableStorage(), locator: locator).BackfillListeningHotspotsAsync());
        Assert.Empty(locator.Labels);
    }

    [Fact]
    public async Task HotspotBackfill_FiftyFailingSearches_DoNotStarveANewerOne()
    {
        var uow = Seed();
        SeedPicture(uow);
        for (var i = 0; i < 50; i++)
        {
            var old = SeedSearch(uow, 8600 + i, "cũ");
            (old.HotspotMisses, old.HotspotMissAssetId) = (3, 602);
        }
        SeedSearch(uow, 8700, "mới");
        var locator = new FakeLocator(null);
        await Create(uow, storage: new ReadableStorage(), locator: locator).BackfillListeningHotspotsAsync();
        Assert.Contains("mới", locator.Labels);
    }

    [Fact]
    public async Task RunPackage_ObjectNotOnItsPicture_IsAskedAtMostThreeTimes_HoweverManyImagesFinish()
    {
        var uow = Seed();
        var version = uow.Items<StoryVersion>().Single();
        version.Content = "A\n\nB\n\nC\n\nD\n\nE\n\nF";
        uow.Seed(new ListeningInteraction { Id = 8513, StoryVersionId = 10, TargetAge = 7, Type = ListeningInteractionType.PictureSearch,
            AnchorOffset = FirstBlockEnd, SourceStart = 0, SourceEnd = 1, TargetLabel = "A", Prompt = "Tìm A" });
        var locator = new FakeLocator(null);
        await Create(uow, storage: new ReadableStorage(), locator: locator).RunPackageAsync();
        Assert.True(uow.Items<MediaAsset>().Count(x => x.Type == MediaType.Illustration) >= 5);
        Assert.Equal(3, locator.Labels.Count);
    }

    [Fact]
    public async Task ReplacingThePicture_ClearsMissesOfThatPicture()
    {
        var uow = Seed();
        var service = Create(uow, storage: new ReadableStorage(), locator: new FakeLocator(null));
        Assert.True((await service.RunPackageAsync()).Success);
        await service.ConfirmAsync(1, 1, new(10, 1));
        var target = uow.Items<MediaAsset>().First(x => x.Type == MediaType.Illustration);
        var search = SeedSearch(uow, 8514, sceneId: target.StorySceneId);
        (search.HotspotMisses, search.HotspotMissAssetId) = (3, target.Id);
        var evidence = SeedEvidence(uow, 8515);
        (evidence.HotspotMisses, evidence.HotspotMissAssetId) = (3, target.Id);

        await service.RegenerateIllustrationBeatAsync(1, 1, target.IllustrationBeatId!.Value, new(10, 1, true, "swap-picture"));
        await service.RunPackageAsync();

        Assert.False(target.IsCurrent);
        Assert.NotEqual(target.Id, search.HotspotMissAssetId);
        Assert.NotEqual(target.Id, evidence.HotspotMissAssetId);
        Assert.True(search.HotspotMisses < 3);
        Assert.True(evidence.HotspotMisses < 3);
    }

    [Fact]
    public void BackfillQueries_TranslateToPostgresSql_AndFilterGivenUpItemsInTheDatabase()
    {
        using var db = new StoryPlatform.Infrastructure.Persistence.ApplicationDbContext(
            new DbContextOptionsBuilder<StoryPlatform.Infrastructure.Persistence.ApplicationDbContext>()
                .UseNpgsql("Host=localhost;Database=metadata_only;Username=unused;Password=unused").Options);
        static string Sql<T>(IQueryable<T> query) => query.Take(50).ToQueryString();
        var interactions = db.Set<ListeningInteraction>();
        var versions = db.Set<StoryVersion>();
        var stories = db.Set<Story>();

        Assert.Contains("HotspotMisses", Sql(MediaGenerationService.SearchHotspotCandidates(interactions, versions, stories)));
        Assert.Contains("HotspotMisses", Sql(MediaGenerationService.EvidenceHotspotCandidates(
            db.Set<ListeningInteractionOption>(), interactions, versions, stories)));
        Assert.Contains("WordTimingUnavailable", Sql(MediaGenerationService.WordTimingCandidates(db.Set<MediaAsset>(), interactions)));
    }
}
