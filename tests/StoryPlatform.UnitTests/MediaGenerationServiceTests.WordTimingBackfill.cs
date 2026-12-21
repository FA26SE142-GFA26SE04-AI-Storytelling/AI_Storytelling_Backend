using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed partial class MediaGenerationServiceTests
{
    // Mỗi test dùng Id audio riêng: thời gian chờ thử lại lưu theo Id nên dùng chung sẽ lẫn giữa các test.
    private sealed class FakeWordAligner(params string[] words) : IAudioWordAligner
    {
        public int Calls;
        public Task<IReadOnlyList<TimedWord>> RecognizeWordsAsync(byte[] audio, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<TimedWord>>(words.Select((w, i) => new TimedWord(w, i * 0.5, i * 0.5 + 0.4)).ToList());
        }
    }

    private static MediaAsset SeedNarration(StoryReviewServiceTests.FakeUnitOfWork uow, int id, string text = "Thỏ con đi lạc",
        string provider = "GeminiTTS", string? timings = null, int? packageId = null)
    {
        uow.Seed(new StorySegment { Id = id, StorySceneId = 100, SegmentOrder = 1, TextContent = text });
        var asset = new MediaAsset
        {
            Id = id, StoryVersionId = 10, StorySegmentId = id, Type = MediaType.TtsAudio, Status = MediaStatus.Ready,
            ValidationStatus = ValidationStatus.Passed, IsCurrent = true, Url = $"audio-{id}.wav", Provider = provider,
            WordTimings = timings, ParentStoryPackageId = packageId
        };
        uow.Seed(asset);
        return asset;
    }

    [Fact]
    public async Task WordTimingBackfill_AddsTimingsToGeminiNarration()
    {
        var uow = Seed();
        var asset = SeedNarration(uow, 7001);
        var aligner = new FakeWordAligner("thỏ", "con", "đi", "lạc");
        var service = Create(uow, storage: new ReadableStorage(), aligner: aligner);

        Assert.True(await service.BackfillWordTimingsAsync());

        Assert.NotNull(asset.WordTimings);
        Assert.Equal("Thỏ", System.Text.Json.JsonDocument.Parse(asset.WordTimings!).RootElement[0].GetProperty("word").GetString());
        Assert.Equal(1, aligner.Calls);
        Assert.False(await service.BackfillWordTimingsAsync());   // đã có mốc: hết việc
    }

    [Fact]
    public async Task WordTimingBackfill_WithoutAligner_DoesNothing()
    {
        var uow = Seed();
        var asset = SeedNarration(uow, 7002);
        var service = Create(uow, storage: new ReadableStorage());

        Assert.False(await service.BackfillWordTimingsAsync());
        Assert.Null(asset.WordTimings);
    }

    [Fact]
    public async Task WordTimingBackfill_SkipsNonGeminiAlreadyTimedAndPackageAudio()
    {
        var uow = Seed();
        SeedNarration(uow, 7003, provider: "GoogleCloud");
        SeedNarration(uow, 7004, timings: "[{\"word\":\"x\",\"start\":0,\"end\":1}]");
        SeedNarration(uow, 7005, packageId: 3);
        var aligner = new FakeWordAligner("thỏ");
        var service = Create(uow, storage: new ReadableStorage(), aligner: aligner);

        Assert.False(await service.BackfillWordTimingsAsync());
        Assert.Equal(0, aligner.Calls);
    }

    [Fact]
    public async Task WordTimingBackfill_PoorAlignment_LeavesAudioUntouchedAndRetriesOnlyAfterTheCooldown()
    {
        var uow = Seed();
        var asset = SeedNarration(uow, 7006, "Thỏ con đi lạc vào rừng");
        var aligner = new FakeWordAligner("xe", "buýt");
        var service = Create(uow, storage: new ReadableStorage(), aligner: aligner);

        Assert.True(await service.BackfillWordTimingsAsync());
        Assert.Null(asset.WordTimings);
        Assert.False(await service.BackfillWordTimingsAsync());   // chưa hết thời gian chờ: không gọi dồn STT
        Assert.Equal(1, aligner.Calls);
    }

    [Fact]
    public async Task WordTimingBackfill_ListeningHighlightPart_UsesThePartText_ButOtherPartsAreSkipped()
    {
        var uow = Seed();
        uow.Seed(new ListeningInteraction
        {
            Id = 7007, StoryVersionId = 10, TargetAge = 6, Type = ListeningInteractionType.Checkpoint, Kind = CheckpointKind.Literal,
            AnchorOffset = FirstBlockEnd, Prompt = "Ai đi lạc vào rừng", StorySceneId = 600
        });
        var prompt = new MediaAsset
        {
            Id = 7008, StoryVersionId = 10, ListeningInteractionId = 7007, AudioPartKey = "prompt", Type = MediaType.ListeningAudio,
            Status = MediaStatus.Ready, IsCurrent = true, Url = "prompt.wav", Provider = "GeminiTTS"
        };
        var feedback = new MediaAsset
        {
            Id = 7009, StoryVersionId = 10, ListeningInteractionId = 7007, AudioPartKey = "match", Type = MediaType.ListeningAudio,
            Status = MediaStatus.Ready, IsCurrent = true, Url = "match.wav", Provider = "GeminiTTS"
        };
        uow.Seed(prompt);
        uow.Seed(feedback);
        var aligner = new FakeWordAligner("ai", "đi", "lạc", "vào", "rừng");
        var service = Create(uow, storage: new ReadableStorage(), aligner: aligner);

        Assert.True(await service.BackfillWordTimingsAsync());
        Assert.NotNull(prompt.WordTimings);
        Assert.False(await service.BackfillWordTimingsAsync());
        Assert.Null(feedback.WordTimings);
        Assert.Equal(1, aligner.Calls);
    }
    [Fact]
    public async Task WordTimingBackfill_AlternateReadingLine_UsesTheLineTextOfThatOption()
    {
        var uow = Seed();
        uow.Seed(new ListeningInteraction { Id = 7011, StoryVersionId = 10, TargetAge = 8, Type = ListeningInteractionType.AlternateReading,
            AnchorOffset = FirstBlockEnd, StorySceneId = 600, MatchFeedback = "Con đọc hay quá!" });
        uow.Seed(new ListeningInteractionOption { Id = 7012, ListeningInteractionId = 7011, SortOrder = 1, Text = "Cậu đang làm gì đấy?", CorrectOrder = 1, Speaker = "Thỏ" });
        uow.Seed(new ListeningInteractionOption { Id = 7013, ListeningInteractionId = 7011, SortOrder = 2, Text = "Mình đang tìm hạt dẻ.", CorrectOrder = 2, Speaker = "Sóc" });
        MediaAsset Line(int id, int option, string part) => new()
        {
            Id = id, StoryVersionId = 10, ListeningInteractionId = 7011, ListeningInteractionOptionId = option, AudioPartKey = part,
            Type = MediaType.ListeningAudio, Status = MediaStatus.Ready, IsCurrent = true, Url = $"line-{id}.wav", Provider = "GeminiTTS"
        };
        var line = Line(7014, 7013, "text");
        var firstLine = Line(7015, 7012, "text");
        var firstLineTimed = firstLine;
        firstLineTimed.WordTimings = "[{\"word\":\"Cậu\",\"start\":0,\"end\":0.3}]";   // đã có mốc: bỏ qua
        var feedback = Line(7016, 7013, "feedback");                                      // không cần mốc: bỏ qua
        uow.Seed(line); uow.Seed(firstLineTimed); uow.Seed(feedback);
        var aligner = new FakeWordAligner("mình", "đang", "tìm", "hạt", "dẻ");
        var service = Create(uow, storage: new ReadableStorage(), aligner: aligner);

        Assert.True(await service.BackfillWordTimingsAsync());
        Assert.NotNull(line.WordTimings);
        Assert.Equal("Mình", System.Text.Json.JsonDocument.Parse(line.WordTimings!).RootElement[0].GetProperty("word").GetString());
        Assert.Null(feedback.WordTimings);
        Assert.False(await service.BackfillWordTimingsAsync());
        Assert.Equal(1, aligner.Calls);
    }
    [Fact]
    public async Task WordTimingBackfill_PicturePredictionOption_BackfillsAnswerTextButNotFeedback()
    {
        var uow = Seed();
        uow.Seed(new ListeningInteraction { Id = 7021, StoryVersionId = 10, TargetAge = 6, Type = ListeningInteractionType.PicturePrediction,
            AnchorOffset = FirstBlockEnd, StorySceneId = 600, Prompt = "Điều gì nổi lên?" });
        uow.Seed(new ListeningInteractionOption { Id = 7022, ListeningInteractionId = 7021, SortOrder = 1, Text = "Những bong bóng nước" });
        MediaAsset Part(int id, string part) => new()
        {
            Id = id, StoryVersionId = 10, ListeningInteractionId = 7021, ListeningInteractionOptionId = 7022, AudioPartKey = part,
            Type = MediaType.ListeningAudio, Status = MediaStatus.Ready, IsCurrent = true, Url = $"opt-{id}.wav", Provider = "GeminiTTS"
        };
        var text = Part(7023, "text");
        var feedback = Part(7024, "feedback");
        uow.Seed(text); uow.Seed(feedback);
        var aligner = new FakeWordAligner("những", "bong", "bóng", "nước");
        var service = Create(uow, storage: new ReadableStorage(), aligner: aligner);

        Assert.True(await service.BackfillWordTimingsAsync());
        Assert.NotNull(text.WordTimings);
        Assert.Null(feedback.WordTimings);
        Assert.False(await service.BackfillWordTimingsAsync());
    }

    // ---- Dừng gọi lại Google khi đã biết audio không căn được chữ ----

    private sealed class ScriptedWordAligner(Func<IReadOnlyList<TimedWord>> heard) : IAudioWordAligner
    {
        public int Calls;
        public Task<IReadOnlyList<TimedWord>> RecognizeWordsAsync(byte[] audio, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(heard());
        }
    }

    private sealed class FailingReadStorage(byte[]? content = null) : StoryPlatform.Application.Features.MediaStorage.Interfaces.IMediaStorage
    {
        public Task<GeneratedMedia> ReadAsync(string storagePath, CancellationToken cancellationToken = default) =>
            content is null ? throw new IOException("storage down") : Task.FromResult(new GeneratedMedia(content, "audio/wav"));
        public Task<string> UploadAsync(string storagePath, Stream stream, string mimeType, CancellationToken cancellationToken = default) => Task.FromResult(storagePath);
        public Task<string> GetSignedUrlAsync(string storagePath, TimeSpan expiry, CancellationToken cancellationToken = default) => Task.FromResult(storagePath);
        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    // Đẩy đồng hồ qua thời gian chờ trong bộ nhớ: nếu vẫn không gọi thì việc dừng đến từ dữ liệu đã lưu.
    private static void Skip(MediaGenerationService service, TimeSpan time)
    {
        var clock = MediaTestPump.ClockOf(service);
        clock.AdvanceTo(clock.GetUtcNow().UtcDateTime + time);
    }

    [Fact]
    public async Task WordTimingBackfill_PoorAlignment_IsNeverHeardAgain()
    {
        var uow = Seed();
        var asset = SeedNarration(uow, 7101, "Thỏ con đi lạc vào rừng");
        var aligner = new FakeWordAligner("xe", "buýt");
        var service = Create(uow, storage: new ReadableStorage(), aligner: aligner);

        Assert.True(await service.BackfillWordTimingsAsync());
        Assert.True(asset.WordTimingUnavailable);
        Skip(service, TimeSpan.FromDays(30));

        Assert.False(await service.BackfillWordTimingsAsync());
        Assert.Equal(1, aligner.Calls);
        Assert.Equal(MediaStatus.Ready, asset.Status);
    }

    [Fact]
    public async Task WordTimingBackfill_SpeechServiceError_IsRetriedAfterTheCooldown()
    {
        var uow = Seed();
        var asset = SeedNarration(uow, 7102);
        var aligner = new ScriptedWordAligner(() => throw new HttpRequestException("403"));
        var service = Create(uow, storage: new ReadableStorage(), aligner: aligner);

        Assert.True(await service.BackfillWordTimingsAsync());
        Assert.False(asset.WordTimingUnavailable);
        Skip(service, TimeSpan.FromMinutes(61));

        Assert.True(await service.BackfillWordTimingsAsync());
        Assert.Equal(2, aligner.Calls);
    }

    [Fact]
    public async Task WordTimingBackfill_StorageError_DoesNotGiveUp()
    {
        var uow = Seed();
        var asset = SeedNarration(uow, 7103);
        var aligner = new FakeWordAligner("thỏ");
        Assert.True(await Create(uow, storage: new FailingReadStorage(), aligner: aligner).BackfillWordTimingsAsync());
        Assert.False(asset.WordTimingUnavailable);
        Assert.Equal(0, aligner.Calls);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2_800_001)]
    public async Task WordTimingBackfill_AudioThatCanNeverBeSent_GivesUpWithoutCallingGoogle(int bytes)
    {
        var uow = Seed();
        var asset = SeedNarration(uow, bytes == 0 ? 7104 : 7105);
        var aligner = new FakeWordAligner("thỏ");
        await Create(uow, storage: new FailingReadStorage(new byte[bytes]), aligner: aligner).BackfillWordTimingsAsync();
        Assert.True(asset.WordTimingUnavailable);
        Assert.Equal(0, aligner.Calls);
    }

    [Fact]
    public async Task WordTimingBackfill_SourceTextGone_GivesUpWithoutCallingGoogle()
    {
        var uow = Seed();
        var asset = SeedNarration(uow, 7106);
        uow.Items<StorySegment>().Single(x => x.Id == 7106).IsDeleted = true;
        var aligner = new FakeWordAligner("thỏ");
        await Create(uow, storage: new ReadableStorage(), aligner: aligner).BackfillWordTimingsAsync();
        Assert.True(asset.WordTimingUnavailable);
        Assert.Equal(0, aligner.Calls);
    }

    [Fact]
    public async Task WordTimingBackfill_AudioReplacedWhileListening_IsNotMarked()
    {
        var uow = Seed();
        var asset = SeedNarration(uow, 7107);
        var aligner = new ScriptedWordAligner(() => { asset.Url = "audio-moi.wav"; return []; });
        await Create(uow, storage: new ReadableStorage(), aligner: aligner).BackfillWordTimingsAsync();
        Assert.Equal(1, aligner.Calls);
        Assert.False(asset.WordTimingUnavailable);
    }

    [Fact]
    public async Task WordTimingBackfill_GivenUpAudio_DoesNotStarveNewerAudio()
    {
        var uow = Seed();
        for (var i = 0; i < 100; i++) SeedNarration(uow, 7200 + i).WordTimingUnavailable = true;
        var newer = SeedNarration(uow, 7400);
        var aligner = new FakeWordAligner("thỏ", "con", "đi", "lạc");
        Assert.True(await Create(uow, storage: new ReadableStorage(), aligner: aligner).BackfillWordTimingsAsync());
        Assert.NotNull(newer.WordTimings);
        Assert.Equal(1, aligner.Calls);
    }

    private sealed class RejectedTimingTtsProvider : ITtsProvider
    {
        public bool Rejected = true;
        public Task<GeneratedMedia> GenerateAsync(string text, CancellationToken ct = default) =>
            Task.FromResult(new GeneratedMedia([4, 5, 6], "audio/mpeg", Rejected
                ? new Dictionary<string, string> { ["provider"] = "GeminiTTS", ["wordTimingRejected"] = "true" }
                : new Dictionary<string, string> { ["provider"] = "GeminiTTS", ["wordTimingsJson"] = WordTimings }));
    }

    [Fact]
    public async Task Generation_RejectedAlignment_IsRememberedForNarrationAndHighlightedParts_SoTheBackfillDoesNotListenAgain()
    {
        var uow = Seed();
        SeedCheckpoint(uow);
        var aligner = new FakeWordAligner("x");
        var service = Create(uow, tts: new RejectedTimingTtsProvider(), storage: new ReadableStorage(), aligner: aligner);
        Assert.True((await service.RunPackageAsync()).Success);

        var audio = uow.Items<MediaAsset>().Where(x => x.Type is MediaType.TtsAudio or MediaType.ListeningAudio).ToList();
        Assert.All(audio.Where(x => x.Type == MediaType.TtsAudio), x => Assert.True(x.WordTimingUnavailable));
        Assert.True(audio.Single(x => x.AudioPartKey == "prompt").WordTimingUnavailable);
        Assert.All(audio.Where(x => x.AudioPartKey == "feedback"), x => Assert.False(x.WordTimingUnavailable));   // phần không cần mốc
        Assert.Contains(audio, x => x.AudioPartKey == "feedback");
        Assert.False(await service.BackfillWordTimingsAsync());
        Assert.Equal(0, aligner.Calls);
    }

    [Fact]
    public async Task Generation_RegeneratedNarration_StartsFromScratch()
    {
        var uow = Seed();
        var tts = new RejectedTimingTtsProvider();
        var service = Create(uow, tts: tts);
        Assert.True((await service.RunPackageAsync()).Success);
        await service.ConfirmAsync(1, 1, new(10, 1));
        var target = uow.Items<MediaAsset>().First(x => x.Type == MediaType.TtsAudio);
        Assert.True(target.WordTimingUnavailable);
        tts.Rejected = false;

        await service.RegenerateSegmentAudioAsync(1, 1, target.StorySegmentId!.Value, new(10, 1, true, "regen-timing"));
        Assert.True((await service.RunPackageAsync()).Success);

        var replacement = uow.Items<MediaAsset>().Single(x => x.ReplacesMediaAssetId == target.Id);
        Assert.False(replacement.WordTimingUnavailable);
        Assert.Equal(WordTimings, replacement.WordTimings);
    }
}
