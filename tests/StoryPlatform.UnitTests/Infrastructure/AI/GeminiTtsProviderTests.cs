using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Infrastructure.AI;
using Xunit;

namespace StoryPlatform.UnitTests.Infrastructure.AI;

public sealed class GeminiTtsProviderTests
{
    // Valid 12-byte WAV header (RIFF....WAVE)
    private static readonly byte[] ValidWavBytes = [0x52, 0x49, 0x46, 0x46, 0x00, 0x00, 0x00, 0x00, 0x57, 0x41, 0x56, 0x45];

    private static string CreateGeminiAudioResponseJson(byte[] audioBytes, string mimeType = "audio/wav")
    {
        var base64 = Convert.ToBase64String(audioBytes);
        return $$"""
        {
          "candidates": [
            {
              "content": {
                "parts": [
                  {
                    "inlineData": {
                      "mimeType": "{{mimeType}}",
                      "data": "{{base64}}"
                    }
                  }
                ]
              }
            }
          ]
        }
        """;
    }

    private static GeminiTtsProvider CreateProvider(
        HttpMessageHandler handler,
        TtsServiceOptions? ttsOptions = null,
        VertexOptions? vertexOptions = null,
        GeminiOptions? geminiOptions = null,
        bool useResiliencePipeline = false,
        ILogger<GeminiTtsProvider>? logger = null)
    {
        var resolvedTtsOptions = ttsOptions ?? new TtsServiceOptions();
        HttpClient client;
        if (useResiliencePipeline)
        {
            var services = new ServiceCollection();
            var builder = services.AddHttpClient("media-tts-test")
                .ConfigurePrimaryHttpMessageHandler(() => handler);
            builder.AddMediaResiliencePipeline(
                new MediaGenerationOptions(),
                resolvedTtsOptions.TransportRetryCount,
                resolvedTtsOptions.TransportRetryBaseDelayMs);
            client = services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>()
                .CreateClient("media-tts-test");
        }
        else
        {
            client = new HttpClient(handler);
        }
        var ttsOpts = Options.Create(resolvedTtsOptions);
        var vtxOpts = Options.Create(vertexOptions ?? new VertexOptions { UseVertex = true, ProjectId = "test-proj", Location = "global" });
        var gemOpts = Options.Create(geminiOptions ?? new GeminiOptions());
        return new GeminiTtsProvider(client, gemOpts, vtxOpts, ttsOpts, logger ?? NullLogger<GeminiTtsProvider>.Instance);
    }

    [Fact]
    public async Task GenerateAsync_ValidText_RequestsAudioModalitiesAndPrebuiltVoice()
    {
        string? capturedBody = null;
        var json = CreateGeminiAudioResponseJson(ValidWavBytes);
        var handler = new MockHttpMessageHandler(async (req, ct) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        });

        var provider = CreateProvider(handler, new TtsServiceOptions { Model = "gemini-2.5-flash-tts", VoiceName = "Kore", LanguageCode = "vi-VN" });
        const string canonical = "Xin chào các bạn nhỏ!";
        await provider.GenerateAsync(canonical);

        Assert.NotNull(capturedBody);
        using var doc = JsonDocument.Parse(capturedBody);
        Assert.Equal(canonical, doc.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString());
        var genConfig = doc.RootElement.GetProperty("generationConfig");
        var modalities = genConfig.GetProperty("responseModalities");
        Assert.Equal("AUDIO", modalities[0].GetString());

        var speechConfig = genConfig.GetProperty("speechConfig");
        Assert.Equal("vi-VN", speechConfig.GetProperty("languageCode").GetString());
        var voiceName = speechConfig
            .GetProperty("voiceConfig")
            .GetProperty("prebuiltVoiceConfig")
            .GetProperty("voiceName")
            .GetString();
        Assert.Equal("Kore", voiceName);
    }

    [Fact]
    public async Task GenerateAsync_NarrationDirection_PreservesCanonicalTextAndReturnsUsage()
    {
        const string canonical = "Thỏ Trắng lắng nghe.\n“Chỉ là nước chảy thôi.”";
        const string direction = "Hạ giọng ở câu đầu.";
        string? prompt = null;
        var responseJson = CreateGeminiAudioResponseJson(ValidWavBytes).TrimEnd()[..^1]
            + ""","usageMetadata":{"promptTokenCount":41,"candidatesTokenCount":87,"totalTokenCount":128}}""";
        var handler = new MockHttpMessageHandler(async (request, cancellationToken) =>
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            prompt = body.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            };
        });

        var audio = await CreateProvider(handler, new TtsServiceOptions { Model = "gemini-2.5-flash-tts" }).GenerateAsync(canonical, direction);

        Assert.NotNull(prompt);
        Assert.Contains(direction, prompt);
        Assert.EndsWith($"VĂN BẢN\n{canonical}",
            prompt.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Equal("41", audio.GetMetadata("promptTokens"));
        Assert.Equal("87", audio.GetMetadata("outputTokens"));
        Assert.Equal("128", audio.GetMetadata("totalTokens"));
    }

    [Fact]
    public async Task GenerateAsync_NarrationDirectionWithContactInformation_DoesNotCallProvider()
    {
        var calls = 0;
        var handler = new MockHttpMessageHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        await Assert.ThrowsAsync<MediaProviderPrivacyException>(() => CreateProvider(handler)
            .GenerateAsync("Thỏ Trắng lắng nghe.", "Liên hệ ví dụ: sample@example.com"));
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("gemini-3.8-flash-tts", "Kể chậm, giọng trấn an.")]
    [InlineData("gemini-3.8-flash-lite-tts", null)]
    public async Task GenerateAsync_SpeechMetadataModel_SendsTranscriptVerbatim(string model, string? style)
    {
        const string transcript = "Thỏ Trắng lắng nghe.\n“Chỉ là nước chảy thôi.”";
        string? requestBody = null;
        var handler = new MockHttpMessageHandler(async (request, cancellationToken) =>
        {
            Assert.EndsWith($"/{model}:generateContent", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
            requestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(CreateGeminiAudioResponseJson(ValidWavBytes), Encoding.UTF8, "application/json")
            };
        });

        var audio = await CreateProvider(handler, new TtsServiceOptions { Model = model }).GenerateAsync(transcript, style);

        using var request = JsonDocument.Parse(Assert.IsType<string>(requestBody));
        var root = request.RootElement;
        var part = root.GetProperty("contents")[0].GetProperty("parts")[0];
        Assert.Equal(transcript, part.GetProperty("text").GetString());
        Assert.Equal(style is not null, part.TryGetProperty("speechMetadata", out var metadata));
        if (style is not null) Assert.Equal(style, metadata.GetProperty("style").GetString());
        var speech = root.GetProperty("generationConfig").GetProperty("speechConfig");
        Assert.Equal("vi-VN", speech.GetProperty("languageCode").GetString());
        Assert.Equal("Kore", speech.GetProperty("voiceConfig").GetProperty("voice").GetString());
        Assert.Equal(model, audio.GetMetadata("model"));
    }

    [Fact]
    public async Task GenerateAsync_EmptyText_ThrowsPermanentException()
    {
        var handler = new MockHttpMessageHandler((req, ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));

        var provider = CreateProvider(handler);

        var ex = await Assert.ThrowsAsync<PermanentMediaGenerationException>(() =>
            provider.GenerateAsync("   "));

        Assert.Contains("TTS_EMPTY_TEXT", ex.Message);
    }

    [Fact]
    public async Task GenerateAsync_TextOverConfiguredLimit_FailsBeforeHttpCall()
    {
        var callCount = 0;
        var handler = new MockHttpMessageHandler((req, ct) =>
        {
            callCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        var provider = CreateProvider(handler, new TtsServiceOptions { MaxTextLength = 5 });

        var ex = await Assert.ThrowsAsync<PermanentMediaGenerationException>(() =>
            provider.GenerateAsync("123456"));

        Assert.Equal("TTS_TEXT_TOO_LONG", ex.ErrorCode);
        Assert.Equal(0, callCount);
    }

    [Fact]
    public async Task GenerateAsync_ValidAudioResponse_ReturnsGeneratedMediaWithHasWordTimingsFalse()
    {
        var json = CreateGeminiAudioResponseJson(ValidWavBytes);
        var handler = new MockHttpMessageHandler((req, ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            }));

        var provider = CreateProvider(handler);
        var result = await provider.GenerateAsync("Ngày xửa ngày xưa, trong một khu rừng nọ...");

        Assert.NotNull(result);
        Assert.Equal("audio/wav", result.MimeType);
        Assert.Equal(ValidWavBytes, result.Content);
        Assert.Equal("GeminiTTS", result.GetMetadata("provider"));
        Assert.Equal("false", result.GetMetadata("hasWordTimings")); // Single TTS mode contract
        Assert.Equal("gemini-3.8-flash-tts", result.GetMetadata("model"));
    }

    [Fact]
    public async Task GenerateAsync_DefaultModel_UsesGemini38SpeechMetadataAndReturnsUsage()
    {
        const string canonical = "Thỏ Trắng lắng nghe.\n“Chỉ là nước chảy thôi.”";
        const string direction = "Hạ giọng ở câu đầu.";
        string? requestBody = null;
        var responseJson = CreateGeminiAudioResponseJson(ValidWavBytes).TrimEnd()[..^1]
            + ""","usageMetadata":{"promptTokenCount":41,"candidatesTokenCount":87,"totalTokenCount":128}}""";
        var handler = new MockHttpMessageHandler(async (request, cancellationToken) =>
        {
            Assert.EndsWith("/gemini-3.8-flash-tts:generateContent", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
            requestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            };
        });

        var audio = await CreateProvider(handler).GenerateAsync(canonical, direction);

        using var doc = JsonDocument.Parse(Assert.IsType<string>(requestBody));
        var part = doc.RootElement.GetProperty("contents")[0].GetProperty("parts")[0];
        Assert.Equal(canonical, part.GetProperty("text").GetString());
        Assert.Equal(direction, part.GetProperty("speechMetadata").GetProperty("style").GetString());
        var speech = doc.RootElement.GetProperty("generationConfig").GetProperty("speechConfig");
        Assert.Equal("Kore", speech.GetProperty("voiceConfig").GetProperty("voice").GetString());
        Assert.Equal("gemini-3.8-flash-tts", audio.GetMetadata("model"));
        Assert.Equal("41", audio.GetMetadata("promptTokens"));
        Assert.Equal("87", audio.GetMetadata("outputTokens"));
        Assert.Equal("128", audio.GetMetadata("totalTokens"));
    }

    [Fact]
    public async Task GenerateAsync_CompleteWavLabelledAsLinear16_IsKeptAsIs()
    {
        // Google khai audio/L16 nhưng gửi cả file WAV kèm nhãn nguồn gốc C2PA: bọc thêm lần nữa thì nhãn bị phát thành tiếng xoẹt.
        byte[] wav = [.. PcmAudioConverter.WrapAsWav([1, 0, 2, 0], "audio/L16;rate=24000"), .. "C2PA"u8, 2, 0, 0, 0, 9, 9];
        BitConverter.TryWriteBytes(wav.AsSpan(4), wav.Length - 8);
        var json = CreateGeminiAudioResponseJson(wav, "audio/L16;codec=pcm;rate=24000");
        var handler = new MockHttpMessageHandler((req, ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            }));

        var result = await CreateProvider(handler).GenerateAsync("Ngày xửa ngày xưa...");

        Assert.Equal("audio/wav", result.MimeType);
        Assert.Equal(wav, result.Content);
    }

    [Fact]
    public async Task GenerateAsync_Linear16Pcm_WrapsAudioAsValidWav()
    {
        var pcm = Enumerable.Range(0, 64).Select(index => (byte)index).ToArray();
        var json = CreateGeminiAudioResponseJson(pcm, "audio/L16;codec=pcm;rate=24000");
        var handler = new MockHttpMessageHandler((req, ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            }));

        var result = await CreateProvider(handler).GenerateAsync("Ngày xửa ngày xưa...");

        Assert.Equal("audio/wav", result.MimeType);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(result.Content, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(result.Content, 8, 4));
        Assert.Equal(pcm, result.Content[44..]);
    }

    [Fact]
    public async Task GenerateAsync_Http400_ThrowsPermanentExceptionWithoutRetry()
    {
        var callCount = 0;
        var handler = new MockHttpMessageHandler((req, ct) =>
        {
            callCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("{\"error\":\"Invalid argument\"}")
            });
        });

        var provider = CreateProvider(handler);

        var ex = await Assert.ThrowsAsync<PermanentMediaGenerationException>(() =>
            provider.GenerateAsync("Câu chuyện thần tiên"));

        Assert.Equal(1, callCount); // Must fail fast
        Assert.Contains("GEMINI_TTS_HTTP_400", ex.Message);
    }

    [Fact]
    public async Task GenerateAsync_Http503_RetriesCorrectly()
    {
        var callCount = 0;
        var successJson = CreateGeminiAudioResponseJson(ValidWavBytes);
        var handler = new MockHttpMessageHandler((req, ct) =>
        {
            callCount++;
            if (callCount < 2)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                {
                    Content = new StringContent("{\"error\":\"Overloaded\"}")
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(successJson, Encoding.UTF8, "application/json")
            });
        });

        var provider = CreateProvider(handler, new TtsServiceOptions
        {
            TransportRetryCount = 3,
            TransportRetryBaseDelayMs = 10
        }, useResiliencePipeline: true);

        var result = await provider.GenerateAsync("Một sớm mùa thu...");

        Assert.NotNull(result);
        Assert.Equal(2, callCount);
    }

    [Fact]
    public async Task GenerateAsync_CallerCancellationToken_PropagatesCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var callCount = 0;
        var handler = new MockHttpMessageHandler((req, ct) =>
        {
            callCount++;
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        var provider = CreateProvider(handler);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.GenerateAsync("Test", cts.Token));

        Assert.Equal(1, callCount); // Must propagate immediately after 1 attempt without retries
    }

    [Fact]
    public void Configured_timeout_overrides_shorter_HttpClient_default()
    {
        using var client=new HttpClient();
        _=new GeminiTtsProvider(client,Options.Create(new GeminiOptions()),Options.Create(new VertexOptions()),
            Options.Create(new TtsServiceOptions()),NullLogger<GeminiTtsProvider>.Instance);
        Assert.Equal(TimeSpan.FromSeconds(120),client.Timeout);
    }

    [Fact]
    public async Task Audio_returned_after_30_seconds_succeeds_with_default_budget_and_one_request()
    {
        var calls=0;
        var handler=new MockHttpMessageHandler(async (_,ct)=>
        {
            calls++;
            await Task.Delay(TimeSpan.FromSeconds(31),ct);
            return new HttpResponseMessage(HttpStatusCode.OK) {Content=new StringContent(CreateGeminiAudioResponseJson(ValidWavBytes))};
        });
        var result=await CreateProvider(handler).GenerateAsync("Đoạn kể chậm hơn ba mươi giây");
        Assert.Equal(ValidWavBytes,result.Content);
        Assert.Equal(1,calls);
    }

    [Fact]
    public async Task Http_timeout_is_logged_without_content_and_does_not_retry_inside_provider()
    {
        var calls=0;var logger=new RecordingLogger();
        var handler=new MockHttpMessageHandler(async (_,ct)=>
        {
            calls++;await Task.Delay(Timeout.Infinite,ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>CreateProvider(handler,
            new TtsServiceOptions {TimeoutSeconds=1},logger:logger).GenerateAsync("private story text"));
        Assert.Equal(1,calls);
        Assert.Contains(logger.Messages,x=>x.Contains("HttpClientTimeout"));
        Assert.DoesNotContain(logger.Messages,x=>x.Contains("private story text"));
    }

    private sealed class RecordingLogger : ILogger<GeminiTtsProvider>
    {
        public List<string> Messages {get;}=[];
        public IDisposable? BeginScope<TState>(TState state) where TState:notnull => null;
        public bool IsEnabled(LogLevel level)=>true;
        public void Log<TState>(LogLevel level,EventId id,TState state,Exception? error,Func<TState,Exception?,string> format)
            =>Messages.Add(format(state,error));
    }

    private sealed class MockHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sendAsyncFunc)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            sendAsyncFunc(request, cancellationToken);
    }
}
