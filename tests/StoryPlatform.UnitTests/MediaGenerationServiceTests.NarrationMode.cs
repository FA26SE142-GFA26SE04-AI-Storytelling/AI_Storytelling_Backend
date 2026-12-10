using System.Text.Json;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed partial class MediaGenerationServiceTests
{
    [Fact]
    public async Task StandardJob_DefaultsNarrationModeAndAllowsPreviewLater()
    {
        var store = Seed();
        var director = new StubNarrationDirector(_ => new("vui", null, null, null, null));
        var tts = new RecordingTtsProvider();
        var service = Create(store, tts: tts, director: director,
            options: new() { EnableNarrationPreview = true, EnableAiNarrationDirector = true });

        Assert.True((await service.RunPackageAsync()).Success);

        Assert.Equal(0, director.Calls);
        Assert.Empty(tts.Directions);
        var progress = await service.GetProgressAsync(1, 1);
        var pack = await service.GetPackageAsync(1, 1);
        Assert.Equal(NarrationModeSelection.Standard, progress.NarrationMode);
        Assert.Equal(NarrationModeSelection.Standard, pack.NarrationMode);
        Assert.All(pack.Scenes.SelectMany(s => s.Audio), a =>
        {
            Assert.Null(a.NarrationDirectionSource);
            Assert.True(a.CanPreviewNarration);
        });
    }

    [Fact]
    public async Task DirectedJob_WithAiDirector_AppliesDirectionsRecordsSourceAndHidesPerSegmentPreviewButton()
    {
        var store = Seed();
        store.Items<StoryGenerationJob>().Single().GenerationMetadataJson =
            NarrationModeSelection.WriteMetadata(null, NarrationModeSelection.Directed);
        var director = new StubNarrationDirector(_ => new("vui tươi", "vừa phải", null, null, null));
        var tts = new RecordingTtsProvider();
        var service = Create(store, tts: tts, director: director,
            options: new() { EnableNarrationPreview = true, EnableAiNarrationDirector = true });

        Assert.True((await service.RunPackageAsync()).Success);

        var ttsAssets = store.Items<MediaAsset>().Where(x => x.Type == MediaType.TtsAudio).ToList();
        Assert.NotEmpty(ttsAssets);
        Assert.Equal(ttsAssets.Count, director.Calls);
        Assert.Equal(ttsAssets.Count, tts.Directions.Count);
        Assert.All(ttsAssets, asset =>
        {
            var root = JsonDocument.Parse(asset.ValidationResultJson!).RootElement;
            Assert.Equal("ai", root.GetProperty("narrationDirectionSource").GetString());
        });

        var progress = await service.GetProgressAsync(1, 1);
        var pack = await service.GetPackageAsync(1, 1);
        Assert.Equal(NarrationModeSelection.Directed, progress.NarrationMode);
        Assert.Equal(NarrationModeSelection.Directed, pack.NarrationMode);
        Assert.All(pack.Scenes.SelectMany(s => s.Audio), a =>
        {
            Assert.Equal("ai", a.NarrationDirectionSource);
            Assert.False(a.CanPreviewNarration);
        });
    }

    [Fact]
    public async Task DirectedJob_WhenAiDirectorReturnsNull_FallsBackToRuleDirection()
    {
        var store = Seed();
        store.Items<StoryGenerationJob>().Single().GenerationMetadataJson =
            NarrationModeSelection.WriteMetadata(null, NarrationModeSelection.Directed);
        var director = new StubNarrationDirector(_ => null);
        var tts = new RecordingTtsProvider();
        var service = Create(store, tts: tts, director: director,
            options: new() { EnableNarrationPreview = true, EnableAiNarrationDirector = true });

        Assert.True((await service.RunPackageAsync()).Success);

        var pack = await service.GetPackageAsync(1, 1);
        var audioItems = pack.Scenes.SelectMany(s => s.Audio).ToList();
        Assert.NotEmpty(audioItems);
        Assert.Equal(audioItems.Count, tts.Directions.Count);
        Assert.All(audioItems, a =>
        {
            Assert.Equal("rule", a.NarrationDirectionSource);
            Assert.False(a.CanPreviewNarration);
        });
    }

    [Fact]
    public async Task DirectedJob_WhenNarrationPreviewOptionDisabled_FallsBackToStandardTtsWithoutFailing()
    {
        var store = Seed();
        store.Items<StoryGenerationJob>().Single().GenerationMetadataJson =
            NarrationModeSelection.WriteMetadata(null, NarrationModeSelection.Directed);
        var director = new StubNarrationDirector(_ => new("vui tươi", null, null, null, null));
        var tts = new RecordingTtsProvider();
        var service = Create(store, tts: tts, director: director,
            options: new() { EnableNarrationPreview = false, EnableAiNarrationDirector = true });

        Assert.True((await service.RunPackageAsync()).Success);

        Assert.Equal(0, director.Calls);
        Assert.Empty(tts.Directions);
        var pack = await service.GetPackageAsync(1, 1);
        Assert.All(pack.Scenes.SelectMany(s => s.Audio), a =>
        {
            Assert.Null(a.NarrationDirectionSource);
            Assert.Equal("Ready", a.Status);
        });
    }
}
