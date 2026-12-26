using Microsoft.EntityFrameworkCore;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed partial class MediaGenerationServiceTests
{
    private const int FirstBlockEnd = 3;
    private const int StoryEnd = 4;

    [Theory]
    [InlineData(ListeningInteractionType.WhoSaidIt, 2)]
    [InlineData(ListeningInteractionType.CharacterLetter, 1)]
    public async Task ProcessNext_NewTypes_GenerateOnlyRequiredCharacterImages(ListeningInteractionType type, int imageCount)
    {
        var uow = Seed();
        uow.Seed(new ListeningInteraction { Id = 71, StoryVersionId = 10, TargetAge = 6, Type = type,
            AnchorOffset = FirstBlockEnd, CharacterName = "Thỏ", BlankIndex = 0,
            SourceQuote = type == ListeningInteractionType.WhoSaidIt ? "Ai đó?" : null, MatchFeedback = "Giỏi quá!" });
        uow.Seed(new ListeningInteractionOption { Id = 90, ListeningInteractionId = 71, SortOrder = 0,
            Text = type == ListeningInteractionType.CharacterLetter ? "th" : "Thỏ", IsMatch = true, ImageDescription = "Thỏ con" });
        uow.Seed(new ListeningInteractionOption { Id = 91, ListeningInteractionId = 71, SortOrder = 1,
            Text = type == ListeningInteractionType.CharacterLetter ? "b" : "Gấu", ImageDescription = "Bác Gấu" });
        Assert.True((await Create(uow).RunPackageAsync()).Success);
        var images = uow.Items<MediaAsset>().Where(x => x.Type == MediaType.ListeningImage).ToArray();
        Assert.Equal(imageCount, images.Length);
        Assert.All(images, x => Assert.Equal(ValidationStatus.Passed, x.ValidationStatus));
    }

    private static void SeedCheckpoint(StoryReviewServiceTests.FakeUnitOfWork uow)
    {
        uow.Seed(new ListeningInteraction
        {
            Id = 70, StoryVersionId = 10, Type = ListeningInteractionType.Checkpoint, Kind = CheckpointKind.Emotion,
            AnchorOffset = FirstBlockEnd, Prompt = "Thỏ thấy thế nào?", NoMatchFeedback = "Ý của con cũng hay."
        });
        uow.Seed(new ListeningInteractionOption { Id = 80, ListeningInteractionId = 70, SortOrder = 1,
            Text = "Vui", Feedback = "Thỏ vui lắm.", IsMatch = true });
        uow.Seed(new ListeningInteractionOption { Id = 81, ListeningInteractionId = 70, SortOrder = 2,
            Text = "Buồn", Feedback = "Thỏ không buồn đâu." });
    }

    private static void SeedPicturePrediction(StoryReviewServiceTests.FakeUnitOfWork uow)
    {
        uow.Seed(new ListeningInteraction
        {
            Id = 71, StoryVersionId = 10, Type = ListeningInteractionType.PicturePrediction,
            AnchorOffset = FirstBlockEnd, RevealOffset = StoryEnd,
            Prompt = "Ai đến giúp Thỏ?", WaitFeedback = "Nghe tiếp nhé!"
        });
        uow.Seed(new ListeningInteractionOption { Id = 90, ListeningInteractionId = 71, SortOrder = 1,
            Text = "Bác Gấu", Feedback = "Đúng là bác Gấu.", IsMatch = true,
            ImageDescription = "Bác Gấu cầm đèn lồng" });
        uow.Seed(new ListeningInteractionOption { Id = 91, ListeningInteractionId = 71, SortOrder = 2,
            Text = "Chim Sẻ", Feedback = "Hóa ra là bác Gấu.", ImageDescription = "Chim Sẻ bay tới" });
    }

    [Fact]
    public async Task ProcessNext_BindsListeningInteractionsToAnchorScenes()
    {
        var uow = Seed();
        uow.Seed(new ListeningInteraction { Id = 70, StoryVersionId = 10,
            Type = ListeningInteractionType.Checkpoint, AnchorOffset = FirstBlockEnd });
        uow.Seed(new ListeningInteraction { Id = 72, StoryVersionId = 10,
            Type = ListeningInteractionType.EventOrdering, AnchorOffset = StoryEnd });

        Assert.True((await Create(uow).RunPackageAsync()).Success);

        var scenes = uow.Items<StoryScene>().OrderBy(x => x.SceneIndex).ToArray();
        Assert.Equal(scenes[0].Id, uow.Items<ListeningInteraction>().Single(x => x.Id == 70).StorySceneId);
        Assert.Equal(scenes[^1].Id, uow.Items<ListeningInteraction>().Single(x => x.Id == 72).StorySceneId);
    }

    [Fact]
    public async Task ProcessNext_GeneratesListeningAudioForEveryPart()
    {
        var uow = Seed();
        SeedCheckpoint(uow);
        var tts = new RecordingTtsProvider();
        var storage = new RecordingMediaStorage();

        Assert.True((await Create(uow, tts: tts, storage: storage).RunPackageAsync()).Success);

        var audio = uow.Items<MediaAsset>().Where(x => x.Type == MediaType.ListeningAudio).ToArray();
        Assert.Equal(6, audio.Length);
        Assert.All(audio, x =>
        {
            Assert.Equal(MediaStatus.Ready, x.Status);
            Assert.Equal(70, x.ListeningInteractionId);
            Assert.Null(x.StorySceneId);
        });
        Assert.Equal(new[] { "i:noMatch", "i:prompt", "o80:feedback", "o80:text", "o81:feedback", "o81:text" },
            audio.Select(x => $"{(x.ListeningInteractionOptionId is int id ? $"o{id}" : "i")}:{x.AudioPartKey}")
                .Order(StringComparer.Ordinal));
        Assert.Contains("Thỏ thấy thế nào?", tts.Inputs);
        Assert.Contains(storage.UploadedPaths, x => x.Contains("/listening-70-i-prompt-asset-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ListeningMedia_ReturnsEveryPictureAndSoundWithASignedLink()
    {
        var uow = Seed();
        SeedPicturePrediction(uow);
        var service = Create(uow);
        Assert.True((await service.RunPackageAsync()).Success);

        var preview = await service.GetListeningMediaAsync(1, 1);

        var item = Assert.Single(preview.Items);
        Assert.Equal((71, "PicturePrediction", 0, "Ai đến giúp Thỏ?"), (item.InteractionId, item.Type, item.SceneIndex, item.Prompt));
        Assert.Equal(["Bác Gấu", "Chim Sẻ"], item.Images.Select(x => x.Text));
        Assert.Equal(["prompt:Ai đến giúp Thỏ?", "wait:Nghe tiếp nhé!", "text:Bác Gấu", "feedback:Đúng là bác Gấu.", "text:Chim Sẻ", "feedback:Hóa ra là bác Gấu."],
            item.Audio.Where(x => x.PartKey != ListeningAudioParts.Instruction).Select(x => $"{x.PartKey}:{x.Text}"));
        Assert.All(item.Images, x => Assert.True(x is { Status: "Ready", Url.Length: > 0 }));
        Assert.All(item.Audio, x => Assert.True(x is { Status: "Ready", Url.Length: > 0 }));
        // Link trả về phải là link đã ký, không phải đường dẫn trong kho.
        var stored = uow.Items<MediaAsset>().Select(x => x.Url).ToHashSet();
        Assert.DoesNotContain(item.Images.Select(x => x.Url).Concat(item.Audio.Select(x => x.Url)), stored.Contains);
    }

    [Fact]
    public async Task ListeningMedia_ShowsTheStatusOfAFileThatFailed_WithoutALink()
    {
        var uow = Seed();
        SeedPicturePrediction(uow);
        var service = Create(uow);
        Assert.True((await service.RunPackageAsync()).Success);
        uow.Items<MediaAsset>().Single(x => x.Type == MediaType.ListeningImage && x.ListeningInteractionOptionId == 90).Status = MediaStatus.Failed;
        uow.Items<MediaAsset>().Single(x => x.Type == MediaType.ListeningAudio && x.AudioPartKey == ListeningAudioParts.Wait).IsCurrent = false;

        var item = Assert.Single((await service.GetListeningMediaAsync(1, 1)).Items);

        Assert.Equal(("Failed", null), (item.Images[0].Status, item.Images[0].Url));
        var wait = item.Audio.Single(x => x.PartKey == ListeningAudioParts.Wait);
        Assert.Equal(("Queued", null), (wait.Status, wait.Url));
    }

    [Fact]
    public async Task ListeningMedia_IsOnlyForTheAuthor()
    {
        var uow = Seed();
        SeedPicturePrediction(uow);
        await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.ForbiddenException>(() => Create(uow).GetListeningMediaAsync(999, 1));
    }

    [Fact]
    public async Task ProcessNext_RelationshipAudio_UsesStorageSafePathAndPreservesPartKey()
    {
        var uow = Seed();
        uow.Seed(new ListeningInteraction
        {
            Id = 72, StoryVersionId = 10, TargetAge = 9, Type = ListeningInteractionType.RelationshipMap,
            AnchorOffset = FirstBlockEnd, MatchFeedback = "Đúng rồi!",
            RelationsJson = """{"edges":[{"from":0,"to":1,"accepted":[0],"evidence":"An giúp Bình.","explanation":"An giúp Bình."}]}"""
        });
        var storage = new RecordingMediaStorage();

        Assert.True((await Create(uow, storage: storage).RunPackageAsync()).Success);

        var relationAudio = uow.Items<MediaAsset>().Single(x => x.AudioPartKey == "relation:0");
        Assert.Equal(MediaStatus.Ready, relationAudio.Status);
        Assert.Contains(storage.UploadedPaths, path =>
            path.Contains("/listening-72-i-relation-0-asset-", StringComparison.Ordinal) &&
            !path.Contains(':'));
    }

    [Fact]
    public async Task ProcessNext_LiteralCheckpoint_GeneratesPictureForEveryOption()
    {
        var uow = Seed();
        uow.Seed(new ListeningInteraction { Id = 73, StoryVersionId = 10, TargetAge = 6, Type = ListeningInteractionType.Checkpoint,
            Kind = CheckpointKind.Literal, AnchorOffset = FirstBlockEnd, Prompt = "Ai đi lạc vào rừng?", NoMatchFeedback = "Bé nhìn lại tranh nhé." });
        uow.Seed(new ListeningInteractionOption { Id = 92, ListeningInteractionId = 73, SortOrder = 1, Text = "Thỏ con",
            Feedback = "Đúng là Thỏ con!", IsMatch = true, ImageDescription = "Thỏ con đứng trước rừng" });
        uow.Seed(new ListeningInteractionOption { Id = 93, ListeningInteractionId = 73, SortOrder = 2, Text = "bác Gấu",
            Feedback = "Mình xem lại nhé.", ImageDescription = "Bác Gấu nâu to" });
        Assert.True((await Create(uow).RunPackageAsync()).Success);
        var images = uow.Items<MediaAsset>().Where(x => x.Type == MediaType.ListeningImage).ToArray();
        Assert.Equal([92, 93], images.Select(x => x.ListeningInteractionOptionId!.Value).Order());
        Assert.All(images, x => Assert.Equal(ValidationStatus.Passed, x.ValidationStatus));
    }

    private const string WordTimings = "[{\"word\":\"Thỏ\",\"start\":0.0,\"end\":0.4},{\"word\":\"thấy\",\"start\":0.4,\"end\":0.8}]";

    [Fact]
    public async Task ProcessNext_ListeningAudio_StoresWordTimingsOnlyForHighlightedParts()
    {
        var uow = Seed();
        SeedCheckpoint(uow);
        Assert.True((await Create(uow, tts: new TimedTtsProvider(WordTimings)).RunPackageAsync()).Success);
        var audio = uow.Items<MediaAsset>().Where(x => x.Type == MediaType.ListeningAudio).ToArray();
        Assert.Equal(WordTimings, audio.Single(x => x.AudioPartKey == ListeningAudioParts.Prompt).WordTimings);
        // Chữ trên đáp án (option-level text) cũng tô theo giọng đọc; các phần khác (phản hồi, câu cố định) thì không.
        Assert.All(audio.Where(x => x.AudioPartKey == ListeningAudioParts.Text && x.ListeningInteractionOptionId is not null),
            x => Assert.Equal(WordTimings, x.WordTimings));
        Assert.All(audio.Where(x => x.AudioPartKey != ListeningAudioParts.Prompt &&
                !(x.AudioPartKey == ListeningAudioParts.Text && x.ListeningInteractionOptionId is not null)),
            x => Assert.Null(x.WordTimings));
    }

    [Fact]
    public async Task ProcessNext_ListeningAudio_ProviderWithoutTimings_LeavesThemEmpty()
    {
        var uow = Seed();
        SeedCheckpoint(uow);
        Assert.True((await Create(uow, tts: new TimedTtsProvider(null)).RunPackageAsync()).Success);
        Assert.All(uow.Items<MediaAsset>().Where(x => x.Type == MediaType.ListeningAudio), x => Assert.Null(x.WordTimings));
    }

    [Fact]
    public async Task ProcessNext_ListeningAudioFailingEveryAttempt_GoesToManualReview()
    {
        var uow = Seed();
        SeedCheckpoint(uow);
        Assert.False((await Create(uow, tts: new FailingTextTtsProvider("Ý của con cũng hay.")).RunPackageAsync()).Success);
        var failed = uow.Items<MediaAsset>().Single(x => x.Type == MediaType.ListeningAudio && x.AudioPartKey == "noMatch");
        Assert.Equal(MediaStatus.ManualReview, failed.Status);
        Assert.Equal(3, failed.AttemptCount);
        Assert.NotEqual(StoryStatus.MediaReview, uow.Items<Story>().Single().Status);
    }

    [Fact]
    public async Task TtsBranch_ListeningAudioAlreadyInManualReview_FailsBranchInsteadOfRequeueing()
    {
        // Prod job 30: asset parked in ManualReview with AttemptCount below the budget kept the
        // branch Pending and the worker re-claimed it every few seconds forever.
        var uow = Seed();
        SeedCheckpoint(uow);
        uow.Seed(new MediaAsset
        {
            Id = 500, StoryVersionId = 10, ListeningInteractionId = 70, AudioPartKey = "noMatch",
            Type = MediaType.ListeningAudio, Status = MediaStatus.ManualReview,
            ValidationStatus = ValidationStatus.Failed, AttemptCount = 1, IsCurrent = true
        });
        var tts = new RecordingTtsProvider();
        var service = Create(uow, tts: tts);

        Assert.True((await service.ProcessNextAsync()).Success);
        var result = await service.ProcessBranchNextAsync(MediaType.TtsAudio);

        Assert.False(result.Success);
        Assert.True(result.IsPermanentFailure);
        Assert.Equal("LISTENING_AUDIO_RETRY_EXHAUSTED", result.ErrorCode);
        var branch = uow.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateTts);
        Assert.Equal(GenerationJobStatus.Failed, branch.Status);
        Assert.Equal("LISTENING_AUDIO_RETRY_EXHAUSTED", branch.ErrorCode);
        Assert.Null(branch.NextAttemptAt);
        // The asset stays parked for a human; nothing re-generates it behind the reviewer's back.
        var parked = uow.Items<MediaAsset>().Single(x => x.Id == 500);
        Assert.Equal(MediaStatus.ManualReview, parked.Status);
        Assert.Equal(1, parked.AttemptCount);
        Assert.DoesNotContain("Ý của con cũng hay.", tts.Inputs);
        Assert.False((await service.ProcessBranchNextAsync(MediaType.TtsAudio)).JobFound);
    }

    [Fact]
    public async Task ProcessNext_GeneratesCheckedImageForEachPicturePredictionOption()
    {
        var uow = Seed();
        SeedPicturePrediction(uow);
        var images = new RecordingImageProvider();
        var storage = new RecordingMediaStorage();

        Assert.True((await Create(uow, image: images, storage: storage).RunPackageAsync()).Success);

        var pictures = uow.Items<MediaAsset>().Where(x => x.Type == MediaType.ListeningImage)
            .OrderBy(x => x.ListeningInteractionOptionId).ToArray();
        Assert.Equal(new int?[] { 90, 91 }, pictures.Select(x => x.ListeningInteractionOptionId));
        Assert.All(pictures, x =>
        {
            Assert.Equal(MediaStatus.Ready, x.Status);
            Assert.Equal(ValidationStatus.Passed, x.ValidationStatus);
            Assert.Equal(71, x.ListeningInteractionId);
            Assert.Null(x.StorySceneId);
            Assert.Null(x.IllustrationBeatId);
        });
        var firstScene = uow.Items<StoryScene>().Single(x => x.SceneIndex == 0);
        Assert.Contains(images.Specs, x => x.BeatText == "Bác Gấu cầm đèn lồng" &&
            x.StorySceneId == firstScene.Id && x.MustShow.SequenceEqual(["Bác Gấu cầm đèn lồng"]));
        Assert.Contains(storage.UploadedPaths, x => x.Contains("/listening-71-o90-asset-", StringComparison.Ordinal));
        Assert.Contains(storage.UploadedPaths, x => x.Contains("/scene-0-beat-1-asset-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ProcessNext_PicturePredictionImageFailingEveryAttempt_GoesToManualReview()
    {
        var uow = Seed();
        SeedPicturePrediction(uow);
        Assert.False((await Create(uow, image: new FailingBeatTextImageProvider("Chim Sẻ bay tới")).RunPackageAsync()).Success);
        var failed = uow.Items<MediaAsset>().Single(x => x.Type == MediaType.ListeningImage && x.ListeningInteractionOptionId == 91);
        Assert.Equal(MediaStatus.ManualReview, failed.Status);
        Assert.NotEqual(StoryStatus.MediaReview, uow.Items<Story>().Single().Status);
    }

    [Fact]
    public async Task Readiness_RequiresEveryListeningAudioPart()
    {
        var uow = Seed();
        SeedCheckpoint(uow);
        Assert.True((await Create(uow).RunPackageAsync()).Success);
        ConfigureAge6Readiness(uow);
        uow.Items<ListeningInteraction>().Single(x => x.Id == 70).TargetAge = 6;
        var readiness = new MediaReadinessService(uow);
        Assert.Equal(["age:7:listening-set", "age:8:listening-set"], (await readiness.CheckAsync(10, null)).MissingListeningMedia);

        uow.Items<MediaAsset>().Single(x => x.Type == MediaType.ListeningAudio && x.AudioPartKey == "prompt").Status = MediaStatus.ManualReview;
        uow.Items<MediaAsset>().Single(x => x.Type == MediaType.ListeningAudio &&
            x.ListeningInteractionOptionId == 81 && x.AudioPartKey == "text").IsCurrent = false;

        var result = await readiness.CheckAsync(10, null);
        Assert.False(result.IsReady);
        Assert.Equal(new[] { "age:7:listening-set", "age:8:listening-set", "70:i:prompt", "70:o81:text" }, result.MissingListeningMedia);
    }

    [Fact]
    public async Task Readiness_TargetAgeDoesNotRequireOtherAgeSets()
    {
        var uow = Seed();
        SeedCheckpoint(uow);
        Assert.True((await Create(uow).RunPackageAsync()).Success);
        ConfigureAge6Readiness(uow);
        uow.Items<Story>().Single().ListeningTargetAge = 6;
        uow.Items<ListeningInteraction>().Single(x => x.Id == 70).TargetAge = 6;
        Assert.Empty((await new MediaReadinessService(uow).CheckAsync(10, null)).MissingListeningMedia);
    }

    [Fact]
    public async Task Readiness_RequiresListeningMediaForCreatorManualStory()
    {
        var uow = Seed();
        Assert.True((await Create(uow).RunPackageAsync()).Success);
        var story = uow.Items<Story>().Single();
        story.Source = StorySource.Manual;
        story.Scope = StoryScope.Creator;
        story.ExperienceMode = "listening";
        story.AgeBand = "6-8";
        story.ListeningTargetAge = 6;

        var result = await new MediaReadinessService(uow).CheckAsync(10, null);

        Assert.False(result.IsReady);
        Assert.Contains("age:6:listening-set", result.MissingListeningMedia);
        Assert.DoesNotContain("age:7:listening-set", result.MissingListeningMedia);
    }

    [Fact]
    public async Task Readiness_RequiresBoundSceneAndPassedPicturePredictionImages()
    {
        var uow = Seed();
        SeedPicturePrediction(uow);
        Assert.True((await Create(uow).RunPackageAsync()).Success);
        ConfigureAge6Readiness(uow);
        uow.Items<ListeningInteraction>().Single(x => x.Id == 71).TargetAge = 6;
        var readiness = new MediaReadinessService(uow);
        Assert.Equal(["age:6:listening-set", "age:7:listening-set", "age:8:listening-set"],
            (await readiness.CheckAsync(10, null)).MissingListeningMedia);
        uow.Items<ListeningInteraction>().Single(x => x.Id == 71).StorySceneId = null;
        uow.Items<MediaAsset>().Single(x => x.Type == MediaType.ListeningImage &&
            x.ListeningInteractionOptionId == 90).ValidationStatus = ValidationStatus.Failed;

        var result = await readiness.CheckAsync(10, null);
        Assert.False(result.IsReady);
        Assert.Equal(new[] { "age:6:listening-set", "age:7:listening-set", "age:8:listening-set", "71:scene", "71:o90:image" },
            result.MissingListeningMedia);
    }

    private static void ConfigureAge6Readiness(StoryReviewServiceTests.FakeUnitOfWork uow)
    {
        var story = uow.Items<Story>().Single();
        story.Source = StorySource.Ai;
        story.OutputMode = StoryOutputMode.Learning;
        story.AgeBand = "6-8";
    }

    [Fact]
    public async Task Readiness_LegacyRowsDoNotSatisfyBuiltAgeSet()
    {
        var uow = Seed();
        SeedCheckpoint(uow);
        Assert.True((await Create(uow).RunPackageAsync()).Success);
        ConfigureAge6Readiness(uow);
        var result = await new MediaReadinessService(uow).CheckAsync(10, null);
        Assert.Equal(["age:6:listening-set", "age:7:listening-set", "age:8:listening-set"], result.MissingListeningMedia);
        Assert.False(result.IsReady);
    }

    [Fact]
    public async Task Progress_ReportsAgesMissingTheirListeningSet()
    {
        var uow = Seed();
        SeedCheckpoint(uow);
        Assert.True((await Create(uow).RunPackageAsync()).Success);
        ConfigureAge6Readiness(uow);
        uow.Items<ListeningInteraction>().Single(x => x.Id == 70).TargetAge = 6;

        var progress = await Create(uow).GetProgressAsync(1, 1);

        Assert.Equal([7, 8], progress.MissingListeningAges);
    }

    [Fact]
    public async Task Readiness_Ages9And10RequireTheirOwnSets_AndIgnoreLegacyRows()
    {
        var uow = Seed();
        Assert.True((await Create(uow).RunPackageAsync()).Success);
        ConfigureAge6Readiness(uow);
        uow.Items<Story>().Single().AgeBand = "9-10";
        uow.Seed(new ListeningInteraction { Id = 99, StoryVersionId = 10, Type = ListeningInteractionType.Checkpoint, Prompt = "Legacy" });
        var result = await new MediaReadinessService(uow).CheckAsync(10, null);
        Assert.False(result.IsReady);
        Assert.Equal(["age:9:listening-set", "age:10:listening-set"], result.MissingListeningMedia);
    }

    [Fact]
    public async Task Readiness_IgnoresDeletedInteractions()
    {
        var uow = Seed();
        Assert.True((await Create(uow).RunPackageAsync()).Success);
        uow.Seed(new ListeningInteraction { Id = 73, StoryVersionId = 10,
            Type = ListeningInteractionType.Checkpoint, AnchorOffset = FirstBlockEnd,
            Prompt = "Đã xoá", IsDeleted = true });
        var result = await new MediaReadinessService(uow).CheckAsync(10, null);
        Assert.True(result.IsReady);
        Assert.Empty(result.MissingListeningMedia);
    }

    private const string OrderingInstruction = "Bé hãy chạm vào các thẻ theo đúng thứ tự chuyện xảy ra trong truyện nhé!";

    // Tương tác có media từ trước khi có câu hướng dẫn: đã có audio thẻ, chưa có audio "instruction".
    private static void SeedOldOrdering(StoryReviewServiceTests.FakeUnitOfWork uow, int id = 74, int? packageId = null,
        ListeningInteractionType type = ListeningInteractionType.EventOrdering, bool mediaDone = true)
    {
        uow.Seed(new ListeningInteraction { Id = id, StoryVersionId = 10, Type = type, AnchorOffset = StoryEnd,
            StorySceneId = 500, ParentStoryPackageId = packageId, CharacterName = type == ListeningInteractionType.RolePlay ? "Thỏ" : null });
        if (mediaDone)
            uow.Seed(new MediaAsset { Id = 900 + id, StoryVersionId = 10, ParentStoryPackageId = packageId, ListeningInteractionId = id,
                AudioPartKey = ListeningAudioParts.Match, Type = MediaType.ListeningAudio, Status = MediaStatus.Ready,
                ValidationStatus = ValidationStatus.Passed, Url = $"old-{id}.mp3" });
    }

    private static MediaAsset[] InstructionAudio(StoryReviewServiceTests.FakeUnitOfWork uow) =>
        uow.Items<MediaAsset>().Where(x => x.AudioPartKey == ListeningAudioParts.Instruction).ToArray();

    [Fact]
    public async Task BackfillInstruction_CreatesMissingAudioForOldInteraction_ThenHasNothingLeft()
    {
        var uow = Seed();
        SeedOldOrdering(uow);
        var tts = new RecordingTtsProvider();
        var storage = new RecordingMediaStorage();
        var service = Create(uow, tts: tts, storage: storage);

        Assert.True(await service.BackfillListeningInstructionAudioAsync());

        var asset = Assert.Single(InstructionAudio(uow));
        Assert.Equal(74, asset.ListeningInteractionId);
        Assert.Null(asset.ListeningInteractionOptionId);
        Assert.Null(asset.ParentStoryPackageId);
        Assert.Equal(MediaStatus.Ready, asset.Status);
        Assert.Equal(ValidationStatus.Passed, asset.ValidationStatus);
        Assert.False(string.IsNullOrWhiteSpace(asset.Url));
        Assert.Equal([OrderingInstruction], tts.Inputs);
        Assert.Contains(storage.UploadedPaths, path => path.StartsWith("1/versions/10/listening-74-i-instruction-", StringComparison.Ordinal));
        Assert.Empty(ListeningMediaRequirements.Missing(
            uow.Items<ListeningInteraction>().Single(), [], uow.Items<MediaAsset>().ToList()));

        Assert.False(await service.BackfillListeningInstructionAudioAsync());
        Assert.Single(tts.Inputs);
    }

    [Fact]
    public async Task BackfillInstruction_CharacterLetterWithoutInstructionAudio_IsRecreatedWithoutTheFullName()
    {
        var uow = Seed();
        SeedOldOrdering(uow, 74, type: ListeningInteractionType.CharacterLetter);
        uow.Items<ListeningInteraction>().Single().CharacterName = "Na";
        var tts = new RecordingTtsProvider();

        Assert.True(await Create(uow, tts: tts).BackfillListeningInstructionAudioAsync());

        Assert.Equal(["Bé hãy nhìn tranh rồi chọn chữ còn thiếu trong tên bạn nhé!"], tts.Inputs);
        Assert.DoesNotContain("Na", tts.Inputs.Single());
        Assert.Equal(MediaStatus.Ready, Assert.Single(InstructionAudio(uow)).Status);
    }

    [Fact]
    public async Task BackfillInstruction_SkipsParentPackagesUnfinishedMediaAndTypesWithPrompt()
    {
        var uow = Seed();
        SeedOldOrdering(uow, 74, packageId: 5);
        SeedOldOrdering(uow, 75, mediaDone: false);
        SeedOldOrdering(uow, 76, type: ListeningInteractionType.Checkpoint);
        var tts = new RecordingTtsProvider();

        Assert.False(await Create(uow, tts: tts).BackfillListeningInstructionAudioAsync());

        Assert.Empty(InstructionAudio(uow));
        Assert.Empty(tts.Inputs);
    }

    [Fact]
    public async Task BackfillInstruction_RetriesFailuresUpToTheAssetLimit()
    {
        var uow = Seed();
        SeedOldOrdering(uow);
        var service = Create(uow, tts: new FailingTextTtsProvider(OrderingInstruction));

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            Assert.True(await service.BackfillListeningInstructionAudioAsync());
            var asset = Assert.Single(InstructionAudio(uow));
            Assert.Equal(attempt, asset.AttemptCount);
            Assert.Equal(MediaStatus.Failed, asset.Status);
        }

        Assert.False(await service.BackfillListeningInstructionAudioAsync());
        Assert.Equal(3, Assert.Single(InstructionAudio(uow)).AttemptCount);
    }

    [Fact]
    public void BackfillInstruction_QueryTranslatesToPostgresSql()
    {
        using var db = new StoryPlatform.Infrastructure.Persistence.ApplicationDbContext(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<StoryPlatform.Infrastructure.Persistence.ApplicationDbContext>()
                .UseNpgsql("Host=localhost;Database=metadata_only;Username=unused;Password=unused").Options);

        var sql = Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToQueryString(
            MediaGenerationService.InstructionBackfillCandidates(db.Set<ListeningInteraction>(), db.Set<MediaAsset>(), 3, DateTime.UtcNow).Take(1));

        Assert.Contains("EXISTS", sql);
        Assert.Contains("instruction", sql);
    }

    private sealed class FailingTextTtsProvider(string failingText) : ITtsProvider
    {
        public Task<GeneratedMedia> GenerateAsync(string exactSceneText, CancellationToken cancellationToken = default) =>
            exactSceneText == failingText
                ? throw new InvalidOperationException("TTS_PROVIDER_TEST_FAILURE")
                : Task.FromResult(new GeneratedMedia([4, 5, 6], "audio/mpeg"));
    }

    private sealed class TimedTtsProvider(string? wordTimingsJson) : ITtsProvider
    {
        public Task<GeneratedMedia> GenerateAsync(string exactSceneText, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GeneratedMedia([4, 5, 6], "audio/mpeg", wordTimingsJson is null ? null
                : new Dictionary<string, string> { ["wordTimingsJson"] = wordTimingsJson }));
    }

    private sealed class RecordingImageProvider : IImageGenerationProvider
    {
        public List<SceneSpecification> Specs { get; } = [];
        public Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default)
        {
            Specs.Add(specification);
            return Task.FromResult(new GeneratedMedia([1, 2, 3], "image/png"));
        }
    }

    private sealed class FailingBeatTextImageProvider(string failingBeatText) : IImageGenerationProvider
    {
        public Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default) =>
            specification.BeatText == failingBeatText
                ? throw new InvalidOperationException("IMAGE_PROVIDER_TEST_FAILURE")
                : Task.FromResult(new GeneratedMedia([1, 2, 3], "image/png"));
    }
}
