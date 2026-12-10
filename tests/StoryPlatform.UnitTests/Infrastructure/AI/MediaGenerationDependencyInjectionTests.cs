using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StoryPlatform.Application;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Infrastructure;
using StoryPlatform.Infrastructure.AI;
using Xunit;

namespace StoryPlatform.UnitTests.Infrastructure.AI;

public sealed class MediaGenerationDependencyInjectionTests
{
    [Fact]
    public void Registrations_resolve_semantic_segmenter_with_paragraph_fallback()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AI:Vertex:UseVertex"] = "false",
                ["AI:MediaGeneration:WorkerEnabled"] = "false"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddInfrastructure(configuration);

        using var provider = services.BuildServiceProvider();

        Assert.IsType<ParagraphSceneSegmentationProvider>(
            provider.GetRequiredService<IParagraphSceneSegmentationProvider>());
        Assert.IsType<SemanticSceneSegmentationService>(
            provider.GetRequiredService<ISceneSegmentationProvider>());
    }

    [Theory]
    [InlineData("GeminiTTS")]
    [InlineData("gemini")]
    public async Task Registrations_resolve_configured_gemini_tts_provider(string configuredProvider)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AI:Vertex:UseVertex"] = "false",
                ["AI:MediaGeneration:WorkerEnabled"] = "false",
                ["AI:TTS:Provider"] = configuredProvider
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddInfrastructure(configuration);

        using var provider = services.BuildServiceProvider();

        var tts = provider.GetRequiredService<ITtsProvider>();
        Assert.Same(tts, provider.GetRequiredService<ITtsProvider>());
        var error = await Assert.ThrowsAsync<StoryPlatform.Application.Features.MediaGeneration.PermanentMediaGenerationException>(
            () => tts.GenerateAsync("Test without credentials"));
        Assert.Equal("TTS_PROVIDER_NOT_CONFIGURED", error.ErrorCode);
    }

    [Fact]
    public void Registrations_reject_unsupported_tts_provider()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AI:Vertex:UseVertex"] = "false",
                ["AI:MediaGeneration:WorkerEnabled"] = "false",
                ["AI:TTS:Provider"] = "UnsupportedTts"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddInfrastructure(configuration);

        using var provider = services.BuildServiceProvider();

        var exception = Assert.Throws<InvalidOperationException>(
            () => provider.GetRequiredService<ITtsProvider>());
        Assert.Contains("Unsupported AI:TTS:Provider", exception.Message);
    }

    [Fact]
    public void Registrations_resolve_gemini_vertex_storytelling_intent_classifier()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AI:Vertex:UseVertex"] = "false",
                ["AI:MediaGeneration:WorkerEnabled"] = "false",
                ["AI:StorytellingIntent:Model"] = "gemini-2.5-flash",
                ["AI:StorytellingIntent:ThinkingBudget"] = "0"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddInfrastructure(configuration);

        using var provider = services.BuildServiceProvider();

        Assert.IsType<GeminiStorytellingIntentClassifier>(
            provider.GetRequiredService<IStorytellingIntentClassifier>());
        var options = provider.GetRequiredService<IOptions<StorytellingIntentOptions>>().Value;
        Assert.Equal("gemini-2.5-flash", options.Model);
        Assert.Equal(0, options.ThinkingBudget);
        Assert.False(options.ZeroDataRetentionConfirmed);
    }

    [Fact]
    public void Registrations_resolve_grounded_storytelling_services_and_direct_tts_synthesizer()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AI:Vertex:UseVertex"] = "false",
                ["AI:MediaGeneration:WorkerEnabled"] = "false",
                ["AI:TTS:Provider"] = "GeminiTTS",
                ["AI:TTS:AlignWordTimingsWithStt"] = "true",
                ["AI:StorytellingIntent:Model"] = "gemini-2.5-flash",
                ["AI:StorytellingIntent:GroundedTurnTimeoutMs"] = "18000"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddInfrastructure(configuration);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        Assert.IsType<GeminiStorytellingFactAuthor>(provider.GetRequiredService<IStorytellingFactAuthor>());
        Assert.IsType<GeminiStorytellingGroundedAnswerComposer>(scope.ServiceProvider.GetRequiredService<IStorytellingGroundedAnswerComposer>());
        Assert.IsType<GeminiStorytellingClaimVerifier>(scope.ServiceProvider.GetRequiredService<IStorytellingClaimVerifier>());
        Assert.NotNull(provider.GetRequiredService<IStorytellingSpeechSynthesizer>());
        Assert.Same(
            provider.GetRequiredService<StoryPlatform.Application.Features.ReadingSessions.Services.StorytellingSessionMemory>(),
            scope.ServiceProvider.GetRequiredService<StoryPlatform.Application.Features.ReadingSessions.Services.StorytellingSessionMemory>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IStorytellingPackageService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IChildStorytellingService>());

        var convOpts = provider.GetRequiredService<StoryPlatform.Application.Features.ReadingSessions.StorytellingConversationOptions>();
        Assert.Equal(18000, convOpts.GroundedTurnTimeoutMs);
    }

    [Fact]
    public void Registrations_resolve_dedicated_lite_tts_for_storytelling_reply_when_configured()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AI:Vertex:UseVertex"] = "false",
                ["AI:MediaGeneration:WorkerEnabled"] = "false",
                ["AI:TTS:Provider"] = "GeminiTTS",
                ["AI:TTS:Model"] = "gemini-3.8-flash-tts",
                ["AI:TTS:StorytellingReplyModel"] = "gemini-3.8-flash-lite-tts"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddInfrastructure(configuration);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        var ttsOpts = provider.GetRequiredService<IOptions<TtsServiceOptions>>().Value;
        Assert.Equal("gemini-3.8-flash-tts", ttsOpts.Model);
        Assert.Equal("gemini-3.8-flash-lite-tts", ttsOpts.StorytellingReplyModel);
        Assert.NotNull(provider.GetRequiredService<ITtsProvider>());
        Assert.NotNull(provider.GetRequiredService<IStorytellingSpeechSynthesizer>());
    }
}
