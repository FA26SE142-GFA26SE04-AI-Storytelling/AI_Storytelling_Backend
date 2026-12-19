using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

public class ChildNotebookServiceTests
{
    private readonly ReadingHarness _h = new();
    private readonly ChildNotebookService _sut;

    public ChildNotebookServiceTests()
    {
        _sut = new ChildNotebookService(_h.UnitOfWork.Object, new ChildRewardService(_h.UnitOfWork.Object, TimeProvider.System));
    }

    [Fact]
    public async Task GetDefinitionAsync_ReturnsMeaning_AndLogsOpen()
    {
        var session = _h.AddSession();
        _h.AddVocabulary(1, "cà rốt", "củ màu cam");

        var result = await _sut.GetDefinitionAsync(ReadingHarness.Child, session.Id, 1);

        Assert.Equal("củ màu cam", result.Definition);
        Assert.False(result.IsCollected);
        Assert.Contains(_h.Telemetry, t => t.EventType == TelemetryEventType.VocabularyOpened);
    }

    [Fact]
    public async Task GetDefinitionAsync_ReturnsPronunciationAudio_WhenReady()
    {
        var session = _h.AddSession();
        var word = _h.AddVocabulary(1, "cà rốt", "củ màu cam");
        _h.AddVocabularyAudio(word, "10/versions/50/v1/vocab-1.mp3");

        var result = await _sut.GetDefinitionAsync(ReadingHarness.Child, session.Id, 1);

        Assert.Equal("10/versions/50/v1/vocab-1.mp3", result.AudioUrl);
    }

    [Fact]
    public async Task GetDefinitionAsync_WordFromAnotherStoryVersion_IsNotFound()
    {
        var session = _h.AddSession();
        _h.Vocabulary.Add(new StoryVocabulary { Id = 7, StoryVersionId = 999, Term = "lạ", Definition = "x" });

        await Assert.ThrowsAsync<NotFoundException>(() =>
            _sut.GetDefinitionAsync(ReadingHarness.Child, session.Id, 7));
    }

    [Fact]
    public async Task CollectAsync_SavesOnce_EvenWhenCalledTwice()
    {
        var session = _h.AddSession();
        _h.AddVocabulary(1, "cà rốt");

        var first = await _sut.CollectAsync(ReadingHarness.Child, session.Id, 1);
        var second = await _sut.CollectAsync(ReadingHarness.Child, session.Id, 1);

        Assert.Single(_h.Notebook);
        Assert.Equal(first.EntryId, second.EntryId);
        Assert.Single(_h.Telemetry, t => t.EventType == TelemetryEventType.VocabularyCollected);
    }

    [Fact]
    public async Task ListAsync_ReturnsOnlyMyWords_WithFirstSceneContainingTheTerm()
    {
        var session = _h.AddSession();
        _h.AddScene(0, "Thỏ ra vườn.");
        _h.AddScene(1, "Thỏ thấy cà rốt to.");
        _h.AddVocabulary(1, "cà rốt");
        _h.AddVocabulary(2, "vườn");
        await _sut.CollectAsync(ReadingHarness.Child, session.Id, 1);
        await _sut.CollectAsync(ReadingHarness.Child, session.Id, 2);
        _h.Notebook.Add(new VocabularyNotebookEntry
            { Id = 50, ChildProfileId = ReadingHarness.OtherChild, StoryVocabularyId = 1, CollectedAt = DateTime.UtcNow });

        var list = await _sut.ListAsync(ReadingHarness.Child);

        Assert.Equal(2, list.Count);
        Assert.Equal(1, list.Single(e => e.Term == "cà rốt").SceneIndex);
        Assert.Equal(0, list.Single(e => e.Term == "vườn").SceneIndex);
        Assert.All(list, e => Assert.Equal("Truyện 10", e.StoryTitle));
    }

    [Fact]
    public async Task ListAsync_CarriesPronunciationAudio_AndNullWhenMissing()
    {
        var session = _h.AddSession();
        _h.AddScene(0, "Thỏ thấy cà rốt trong vườn.");
        var carrot = _h.AddVocabulary(1, "cà rốt");
        _h.AddVocabulary(2, "vườn");
        _h.AddVocabularyAudio(carrot, "10/versions/50/v1/vocab-1.mp3");
        await _sut.CollectAsync(ReadingHarness.Child, session.Id, 1);
        await _sut.CollectAsync(ReadingHarness.Child, session.Id, 2);

        var list = await _sut.ListAsync(ReadingHarness.Child);

        Assert.Equal("10/versions/50/v1/vocab-1.mp3", list.Single(e => e.Term == "cà rốt").AudioUrl);
        Assert.Null(list.Single(e => e.Term == "vườn").AudioUrl);
    }

    [Fact]
    public async Task RemoveAsync_HidesMyEntry_ButNotSomeoneElses()
    {
        var session = _h.AddSession();
        _h.AddVocabulary(1, "cà rốt");
        var mine = await _sut.CollectAsync(ReadingHarness.Child, session.Id, 1);
        _h.Notebook.Add(new VocabularyNotebookEntry
            { Id = 50, ChildProfileId = ReadingHarness.OtherChild, StoryVocabularyId = 1, CollectedAt = DateTime.UtcNow });

        await Assert.ThrowsAsync<NotFoundException>(() => _sut.RemoveAsync(ReadingHarness.Child, 50));
        await _sut.RemoveAsync(ReadingHarness.Child, mine.EntryId);

        Assert.Equal(2, _h.Notebook.Count);
        Assert.NotNull(_h.Notebook.Single(e => e.Id == mine.EntryId).RemovedAt);
        Assert.Null(_h.Notebook.Single(e => e.Id == 50).RemovedAt);
        Assert.Empty(await _sut.ListAsync(ReadingHarness.Child));
    }

    private Achievement? Row() => _h.Achievements.SingleOrDefault(a => a.ChildProfileId == ReadingHarness.Child);

    [Fact]
    public async Task CollectAsync_NewWord_GivesOneExp()
    {
        var session = _h.AddSession();
        _h.AddVocabulary(1, "cà rốt");

        var result = await _sut.CollectAsync(ReadingHarness.Child, session.Id, 1);

        Assert.Equal(RewardPolicy.WordCollectedExp, result.ExpGained);
        Assert.Empty(result.NewBadges);
        Assert.Equal(1, Row()!.ExpTotal);
        Assert.Contains(_h.Telemetry, t => t.EventType == TelemetryEventType.RewardGranted);
    }

    [Fact]
    public async Task CollectAsync_SameWordTwice_GivesExpOnlyOnce()
    {
        var session = _h.AddSession();
        _h.AddVocabulary(1, "cà rốt");

        await _sut.CollectAsync(ReadingHarness.Child, session.Id, 1);
        var second = await _sut.CollectAsync(ReadingHarness.Child, session.Id, 1);

        Assert.Equal(0, second.ExpGained);
        Assert.Equal(1, Row()!.ExpTotal);
    }

    [Fact]
    public async Task CollectAsync_WordRemovedEarlier_ShowsItAgain_WithoutExp()
    {
        var session = _h.AddSession();
        _h.AddVocabulary(1, "cà rốt");
        var first = await _sut.CollectAsync(ReadingHarness.Child, session.Id, 1);
        await _sut.RemoveAsync(ReadingHarness.Child, first.EntryId);

        var again = await _sut.CollectAsync(ReadingHarness.Child, session.Id, 1);

        Assert.Equal(first.EntryId, again.EntryId);
        Assert.Equal(0, again.ExpGained);
        Assert.Single(_h.Notebook);
        Assert.Null(_h.Notebook.Single().RemovedAt);
        Assert.Equal(1, Row()!.ExpTotal);
        Assert.Single(await _sut.ListAsync(ReadingHarness.Child));
    }

    [Fact]
    public async Task RemoveAsync_KeepsExp_AndAlreadyRemovedIsNotFound()
    {
        var session = _h.AddSession();
        _h.AddVocabulary(1, "cà rốt");
        var entry = await _sut.CollectAsync(ReadingHarness.Child, session.Id, 1);

        await _sut.RemoveAsync(ReadingHarness.Child, entry.EntryId);

        Assert.Equal(1, Row()!.ExpTotal);
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.RemoveAsync(ReadingHarness.Child, entry.EntryId));
    }

    [Fact]
    public async Task GetDefinitionAsync_RemovedWord_IsNotCollected()
    {
        var session = _h.AddSession();
        _h.AddVocabulary(1, "cà rốt");
        var entry = await _sut.CollectAsync(ReadingHarness.Child, session.Id, 1);
        await _sut.RemoveAsync(ReadingHarness.Child, entry.EntryId);

        var result = await _sut.GetDefinitionAsync(ReadingHarness.Child, session.Id, 1);

        Assert.False(result.IsCollected);
    }

    [Fact]
    public async Task CollectAsync_FiftiethVisibleWord_AwardsWordCollector_RemovedWordsDoNotCount()
    {
        var session = _h.AddSession();
        for (var id = 1; id <= 49; id++)
        {
            _h.Notebook.Add(new VocabularyNotebookEntry
                { Id = id, ChildProfileId = ReadingHarness.Child, StoryVocabularyId = 1000 + id, CollectedAt = DateTime.UtcNow });
        }

        _h.Notebook.Add(new VocabularyNotebookEntry
        {
            Id = 60, ChildProfileId = ReadingHarness.Child, StoryVocabularyId = 2000, CollectedAt = DateTime.UtcNow,
            RemovedAt = DateTime.UtcNow
        });
        _h.AddVocabulary(1, "cà rốt");
        _h.AddVocabulary(2, "vườn");

        var fiftieth = await _sut.CollectAsync(ReadingHarness.Child, session.Id, 1);
        var fiftyFirst = await _sut.CollectAsync(ReadingHarness.Child, session.Id, 2);

        Assert.Equal(new[] { BadgeCatalog.WordCollector50 }, fiftieth.NewBadges);
        Assert.Empty(fiftyFirst.NewBadges);
        Assert.Single(_h.Badges, b => b.BadgeCode == BadgeCatalog.WordCollector50);
    }

    [Fact]
    public async Task EnsureVocabularyAudioAsync_ReturnsExistingReadyAsset_WithoutCallingTts()
    {
        var tts = new Mock<ITtsProvider>(MockBehavior.Strict);
        var storage = new Mock<IMediaStorage>(MockBehavior.Strict);
        var signer = new Mock<IChildMediaUrlSigner>();
        signer.Setup(s => s.SignAsync(It.IsAny<IEnumerable<string?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Func<string?, string?>)(path => path is null ? null : $"https://signed.test/{path}"));
        var sut = new ChildNotebookService(_h.UnitOfWork.Object, new ChildRewardService(_h.UnitOfWork.Object, TimeProvider.System),
            signer.Object, tts.Object, storage.Object);

        var session = _h.AddSession();
        var word = _h.AddVocabulary(1, "cà rốt", "củ màu cam");
        _h.AddVocabularyAudio(word, "10/versions/50/v1/vocab-1.mp3");

        var result = await sut.EnsureVocabularyAudioAsync(ReadingHarness.Child, session.Id, word.Id);

        Assert.Equal("https://signed.test/10/versions/50/v1/vocab-1.mp3", result.AudioUrl);
        tts.VerifyNoOtherCalls();
        storage.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task EnsureVocabularyAudioAsync_ReusesSameTermSameLanguage_AndIgnoresDifferentLanguage()
    {
        var tts = new Mock<ITtsProvider>(MockBehavior.Strict);
        var storage = new Mock<IMediaStorage>(MockBehavior.Strict);
        var sut = new ChildNotebookService(_h.UnitOfWork.Object, new ChildRewardService(_h.UnitOfWork.Object, TimeProvider.System),
            null, tts.Object, storage.Object);

        var session = _h.AddSession();
        var story = _h.Stories.Single(s => s.Id == ReadingHarness.Story);
        story.Language = "vi";
        var word = _h.AddVocabulary(1, "Bầu trời", "khoảng không trên cao");

        var enStory = _h.AddLibraryStory(20, "EN story");
        enStory.Language = "en";
        _h.Versions.Add(new StoryVersion { Id = 200, StoryId = 20, VersionNo = 1, Title = "EN", IsCurrent = true });
        var enWord = new StoryVocabulary { Id = 201, StoryVersionId = 200, Term = "bầu trời", Definition = "sky" };
        _h.Vocabulary.Add(enWord);
        _h.AddVocabularyAudio(enWord, "vocab-cache/en/other.mp3");

        var viStory = _h.AddLibraryStory(21, "VI story");
        viStory.Language = "vi";
        _h.Versions.Add(new StoryVersion { Id = 210, StoryId = 21, VersionNo = 1, Title = "VI", IsCurrent = true });
        var viWord = new StoryVocabulary { Id = 211, StoryVersionId = 210, Term = "bầu trời", Definition = "trên cao" };
        _h.Vocabulary.Add(viWord);
        _h.AddVocabularyAudio(viWord, "vocab-cache/vi/shared.mp3");

        var result = await sut.EnsureVocabularyAudioAsync(ReadingHarness.Child, session.Id, word.Id);

        Assert.Equal("vocab-cache/vi/shared.mp3", result.AudioUrl);
        var saved = Assert.Single(_h.Assets, a => a.StoryVocabularyId == word.Id && a.Type == MediaType.VocabularyAudio);
        Assert.Equal("vocab-cache/vi/shared.mp3", saved.Url);
        Assert.Equal(MediaStatus.Ready, saved.Status);
        tts.VerifyNoOtherCalls();
        storage.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task EnsureVocabularyAudioAsync_CacheMiss_GeneratesUploadsAndUpdatesFailedAssetInPlace()
    {
        var tts = new Mock<ITtsProvider>();
        tts.Setup(t => t.GenerateAsync("dũng cảm", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GeneratedMedia([1, 2, 3], "audio/mpeg", new Dictionary<string, string> { ["provider"] = "GeminiTTS", ["model"] = "tts-test" }));
        var storage = new Mock<IMediaStorage>();
        storage.Setup(s => s.UploadAsync(It.Is<string>(p => p.StartsWith("vocab-cache/vi/") && p.EndsWith(".mp3")),
                It.IsAny<Stream>(), "audio/mpeg", It.IsAny<CancellationToken>()))
            .ReturnsAsync((string path, Stream _, string _, CancellationToken _) => path);
        var sut = new ChildNotebookService(_h.UnitOfWork.Object, new ChildRewardService(_h.UnitOfWork.Object, TimeProvider.System),
            null, tts.Object, storage.Object);

        var session = _h.AddSession();
        _h.Stories.Single(s => s.Id == ReadingHarness.Story).Language = "vi";
        var word = _h.AddVocabulary(1, "  dũng cảm  ", "không sợ");
        var failed = _h.AddVocabularyAudio(word, "", MediaStatus.Failed);

        var result = await sut.EnsureVocabularyAudioAsync(ReadingHarness.Child, session.Id, word.Id);

        Assert.NotNull(result.AudioUrl);
        Assert.StartsWith("vocab-cache/vi/", result.AudioUrl);
        var asset = Assert.Single(_h.Assets, a => a.StoryVocabularyId == word.Id && a.Type == MediaType.VocabularyAudio);
        Assert.Same(failed, asset);
        Assert.Equal(MediaStatus.Ready, asset.Status);
        Assert.Equal(ValidationStatus.Passed, asset.ValidationStatus);
        Assert.Equal(result.AudioUrl, asset.Url);
        Assert.Equal("GeminiTTS", asset.Provider);
    }

    [Fact]
    public async Task EnsureVocabularyAudioAsync_StorageFailure_ReturnsDataUriWithoutPersistingDataUri()
    {
        var tts = new Mock<ITtsProvider>();
        tts.Setup(t => t.GenerateAsync("róc rách", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GeneratedMedia([7, 8, 9], "audio/wav"));
        var storage = new Mock<IMediaStorage>();
        storage.Setup(s => s.UploadAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("UPLOAD_FAILED"));
        var sut = new ChildNotebookService(_h.UnitOfWork.Object, new ChildRewardService(_h.UnitOfWork.Object, TimeProvider.System),
            null, tts.Object, storage.Object);

        var session = _h.AddSession();
        var word = _h.AddVocabulary(1, "róc rách", "tiếng nước chảy");

        var result = await sut.EnsureVocabularyAudioAsync(ReadingHarness.Child, session.Id, word.Id);

        Assert.Equal($"data:audio/wav;base64,{Convert.ToBase64String([7, 8, 9])}", result.AudioUrl);
        Assert.DoesNotContain(_h.Assets, a => a.StoryVocabularyId == word.Id);
    }

    [Fact]
    public async Task EnsureVocabularyAudioAsync_TtsFailure_ReturnsNullAudioUrlGracefully()
    {
        var tts = new Mock<ITtsProvider>();
        tts.Setup(t => t.GenerateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("TTS_DOWN"));
        var sut = new ChildNotebookService(_h.UnitOfWork.Object, new ChildRewardService(_h.UnitOfWork.Object, TimeProvider.System),
            null, tts.Object, null);

        var session = _h.AddSession();
        var word = _h.AddVocabulary(1, "lấp lánh", "sáng nhẹ");

        var result = await sut.EnsureVocabularyAudioAsync(ReadingHarness.Child, session.Id, word.Id);

        Assert.Equal(word.Id, result.VocabularyId);
        Assert.Null(result.AudioUrl);
    }

    [Fact]
    public async Task EnsureVocabularyAudioAsync_RejectedByQualityGate_IsNeitherStoredNorPlayed()
    {
        var tts = new Mock<ITtsProvider>();
        tts.Setup(t => t.GenerateAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GeneratedMedia([1, 2, 3], "audio/mpeg"));
        var storage = new Mock<IMediaStorage>(MockBehavior.Strict);
        var quality = new Mock<IAudioQualityGate>();
        quality.Setup(q => q.Validate(It.IsAny<GeneratedMedia>(),
                It.IsAny<IReadOnlyList<StoryPlatform.Application.Features.MediaGeneration.Services.TimingMark>>()))
            .Returns(AudioQualityGateResult.Fail("AUDIO_MAGIC_BYTES_INVALID"));
        var sut = new ChildNotebookService(_h.UnitOfWork.Object, new ChildRewardService(_h.UnitOfWork.Object, TimeProvider.System),
            null, tts.Object, storage.Object, quality.Object);
        var session = _h.AddSession();
        var word = _h.AddVocabulary(1, "lung linh", "sáng đẹp");

        var result = await sut.EnsureVocabularyAudioAsync(ReadingHarness.Child, session.Id, word.Id);

        Assert.Null(result.AudioUrl);
        Assert.DoesNotContain(_h.Assets, a => a.StoryVocabularyId == word.Id);
        storage.VerifyNoOtherCalls();
    }
}
