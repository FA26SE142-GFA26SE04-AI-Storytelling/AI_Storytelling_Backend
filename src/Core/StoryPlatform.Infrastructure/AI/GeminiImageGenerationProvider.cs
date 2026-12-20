using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.MediaStorage.Models;

namespace StoryPlatform.Infrastructure.AI;

/// <summary>
/// Image generation provider — routes to either Vertex AI (OAuth2 Bearer token) or the public
/// Gemini REST API (x-goog-api-key header) based on <c>VertexOptions.UseVertex</c>.
/// Uses AspectRatio applied via generationConfig.responseFormat.image.aspectRatio,
/// validates magic bytes of the returned image, and retries transient transport errors.
/// </summary>
public sealed class GeminiImageGenerationProvider : IImageGenerationProvider
{
    private const string OperationName = "ImageGeneration";
    internal const string PriorityHeader = "X-Vertex-AI-LLM-Shared-Request-Type";
    private readonly HttpClient _httpClient;
    private readonly GeminiOptions _gemini;
    private readonly VertexOptions _vertex;
    private readonly ImageGenerationOptions _image;
    private readonly ILogger<GeminiImageGenerationProvider> _logger;
    private readonly IMediaOutboundPrivacyGuard _privacyGuard;

    public GeminiImageGenerationProvider(
        HttpClient httpClient,
        IOptions<GeminiOptions> geminiOptions,
        IOptions<VertexOptions> vertexOptions,
        IOptions<ImageGenerationOptions> imageOptions,
        ILogger<GeminiImageGenerationProvider> logger,
        IMediaOutboundPrivacyGuard? privacyGuard = null)
    {
        _httpClient = httpClient;
        _gemini = geminiOptions.Value;
        _vertex = vertexOptions.Value;
        _image = imageOptions.Value;
        _logger = logger;
        _privacyGuard = privacyGuard ?? new DeterministicMediaOutboundPrivacyGuard();
        if (_httpClient.Timeout == Timeout.InfiniteTimeSpan || _httpClient.Timeout > TimeSpan.FromSeconds(_image.TimeoutSeconds))
            _httpClient.Timeout = TimeSpan.FromSeconds(_image.TimeoutSeconds);
    }

    /// <summary>Cùng cấu hình và HttpClient, nhưng gọi một khu vực Vertex AI khác.</summary>
    internal GeminiImageGenerationProvider At(string location) => new(_httpClient, Options.Create(_gemini),
        Options.Create(new VertexOptions { UseVertex = _vertex.UseVertex, ProjectId = _vertex.ProjectId, Location = location }),
        Options.Create(_image), _logger, _privacyGuard);

    public async Task<GeneratedMedia> GenerateAsync(
        SceneSpecification specification, CancellationToken cancellationToken = default)
    {
        var provider = _vertex.UseVertex ? "VertexAI" : "Gemini";
        var elapsed = Stopwatch.StartNew();
        ProviderMediaContextSerializer.Validate(specification.MediaContext);

        var prompt = BuildPrompt(specification, _image);
        try
        {
            _privacyGuard.EnsureSafeForProvider(OperationName, prompt);
        }
        catch (MediaProviderPrivacyException ex)
        {
            MediaProviderDiagnostics.LogFailed(
                _logger, OperationName, provider, _image.Model, elapsed.Elapsed.TotalMilliseconds,
                null, ex.ErrorCode, null, null, ex.GetType().Name);
            throw;
        }

        if (!_vertex.UseVertex && string.IsNullOrWhiteSpace(_gemini.ApiKey))
            throw new PermanentMediaGenerationException("IMAGE_PROVIDER_NOT_CONFIGURED");

        var body = BuildRequestBody(prompt, _image);
        var payloadJson = JsonSerializer.Serialize(body);
        var requestBytes = Encoding.UTF8.GetByteCount(payloadJson);
        MediaProviderDiagnostics.LogStarted(_logger, OperationName, provider, _image.Model, prompt.Length, requestBytes);

        int? httpStatus = null;
        string? providerRequestId = null;
        double? retryAfterSeconds = null;

        try
        {
            using var request = BuildRequest(payloadJson);
            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            httpStatus = (int)response.StatusCode;
            providerRequestId = MediaProviderDiagnostics.ExtractAllowlistedRequestId(response);
            retryAfterSeconds = MediaProviderDiagnostics.GetRetryAfterSeconds(response);

            if (!response.IsSuccessStatusCode)
            {
                // Drain body without logging or embedding it in exceptions.
                var errorBody = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                if (httpStatus == 429)
                    _logger.LogWarning("Image throttled Model={Model} Region={Region} Detail={Detail} RetryAfterSeconds={RetryAfterSeconds}",
                        _image.Model, _vertex.UseVertex ? _vertex.Location : "Gemini", ThrottleDetail(errorBody), retryAfterSeconds);
                var errorCode = $"GEMINI_IMAGE_HTTP_{(int)response.StatusCode}";
                MediaProviderDiagnostics.LogFailed(
                    _logger, OperationName, provider, _image.Model, elapsed.Elapsed.TotalMilliseconds,
                    httpStatus, errorCode, retryAfterSeconds, providerRequestId,
                    IsTransient(response.StatusCode) ? nameof(TransientMediaGenerationException) : nameof(PermanentMediaGenerationException));

                if (IsTransient(response.StatusCode))
                {
                    throw new TransientMediaGenerationException(
                        errorCode,
                        new HttpRequestException(errorCode, null, response.StatusCode),
                        MediaProviderDiagnostics.GetRetryAfterDelta(response));
                }

                throw new PermanentMediaGenerationException(errorCode);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var (bytes, _, usage, trafficType) = await ExtractFirstInlineImageAsync(stream, cancellationToken).ConfigureAwait(false);

            var validation = MagicByteValidators.ValidateImage(bytes);
            if (!validation.IsValid)
                throw new PermanentMediaGenerationException($"GEMINI_IMAGE_VALIDATION_FAILED: {validation.Reason}");

            MediaProviderDiagnostics.LogCompleted(
                _logger, OperationName, provider, _image.Model, elapsed.Elapsed.TotalMilliseconds,
                httpStatus.Value, providerRequestId, bytes.Length, validation.DetectedMime, usage);

            // ON_DEMAND dù đã xin ưu tiên nghĩa là Google chuyển ảnh này về mức thường.
            if (_image.UsePriorityPayGo)
                _logger.LogInformation("Image traffic type Model={Model} TrafficType={TrafficType}", _image.Model, trafficType);

            return new GeneratedMedia(bytes, validation.DetectedMime!, new Dictionary<string, string>
            {
                ["trafficType"] = trafficType,
                ["provider"] = provider,
                ["model"] = _image.Model,
                ["aspectRatio"] = _image.AspectRatio
            });
        }
        catch (OperationCanceledException)
        {
            MediaProviderDiagnostics.LogCancelled(
                _logger, OperationName, provider, _image.Model, elapsed.Elapsed.TotalMilliseconds,
                cancellationToken.IsCancellationRequested);
            throw;
        }
        catch (TransientMediaGenerationException)
        {
            throw;
        }
        catch (PermanentMediaGenerationException ex)
        {
            MediaProviderDiagnostics.LogFailed(
                _logger, OperationName, provider, _image.Model, elapsed.Elapsed.TotalMilliseconds,
                httpStatus, ex.ErrorCode, retryAfterSeconds, providerRequestId, ex.GetType().Name);
            throw;
        }
        catch (Exception ex)
        {
            MediaProviderDiagnostics.LogFailed(
                _logger, OperationName, provider, _image.Model, elapsed.Elapsed.TotalMilliseconds,
                httpStatus, "GEMINI_IMAGE_PROVIDER_FAILED", retryAfterSeconds, providerRequestId, ex.GetType().Name);
            throw;
        }
    }

    private HttpRequestMessage BuildRequest(string payloadJson)
    {
        var url = VertexUrlResolver.Resolve(_vertex, _gemini, _image.Model);
        var message = new HttpRequestMessage(HttpMethod.Post, url);
        if (!_vertex.UseVertex)
        {
            message.Headers.Add("x-goog-api-key", _gemini.ApiKey);
        }
        // Model ảnh chỉ hỗ trợ Priority PayGo ở global.
        else if (_image.UsePriorityPayGo && string.Equals(_vertex.Location, "global", StringComparison.OrdinalIgnoreCase))
        {
            message.Headers.Add(PriorityHeader, "priority");
        }
        // Bearer token is injected by VertexAuthDelegatingHandler in the HttpClient pipeline.
        message.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");
        return message;
    }

    // Tránh tranh bị nhân đôi nhân vật hoặc đồ vật (hai chú vịt, hai chiếc diều…) khi truyện chỉ có một.
    internal const string SingleSubjectPolicy =
        "Draw every named character and every important object exactly ONCE. Never duplicate, clone, mirror or add look-alike copies of a character or object, " +
        "and add no extra characters or animals that are not in the description. Show several of the same thing only when the description explicitly says so. " +
        "The picture is ONE frozen moment: show each object in only one state and each character in only one pose " +
        "(for example an umbrella is either open or closed, never both, and a character never holds a second copy of an object it already holds).";

    // Tránh lỗi cơ thể (hai tay trái, thừa tay để vừa cầm đồ vừa lau mồ hôi…).
    internal const string AnatomyPolicy =
        "Give every character correct, natural anatomy: exactly two arms with one left hand and one right hand, two legs and a normal number of fingers. " +
        "Never draw extra, missing, merged or floating limbs, and never two hands on the same side. " +
        "When a character does two things with its hands (for example holds an object and wipes its forehead), use one hand for each and add no extra hand; " +
        "if both actions cannot fit, show only the action named in the visual beat.";

    // Cả đoạn văn của cảnh chỉ để giữ bối cảnh; không được vẽ thêm khoảnh khắc khác ngoài beat (tránh một tranh có cả ô mở lẫn ô gập).
    internal const string BeatSceneContextLabel =
        "Full scene text, for setting and continuity ONLY. Do NOT draw any event, pose or object state from it that is not part of the visual beat above:";

    // Do not log arbitrary provider messages, quota subjects or request contents.
    internal static string ThrottleDetail(byte[] body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.Object)
                return "Unknown";
            if (error.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array)
                foreach (var detail in details.EnumerateArray())
                    if (detail.ValueKind == JsonValueKind.Object && detail.TryGetProperty("@type", out var type) &&
                        type.ValueKind == JsonValueKind.String && type.ValueEquals("type.googleapis.com/google.rpc.QuotaFailure"))
                        return "QuotaFailure";
            if (error.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String &&
                status.ValueEquals("RESOURCE_EXHAUSTED")) return "ResourceExhausted";
        }
        catch (JsonException) { }
        return "Unknown";
    }

    private static string BuildPrompt(SceneSpecification spec, ImageGenerationOptions options)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Child-friendly storybook illustration. Avoid any unsafe content for children aged 6-12.");
        sb.AppendLine(IllustrationTextPolicy.Instruction);
        sb.AppendLine(SingleSubjectPolicy);
        sb.AppendLine(AnatomyPolicy);
        sb.AppendLine($"People policy: {options.PersonGeneration}. Do not depict children in unsafe, sexualized, or exploitative situations.");
        sb.AppendLine("--- Story media context: preserve character appearance, style and safety across all beats ---");
        sb.AppendLine(ProviderMediaContextSerializer.Serialize(spec.MediaContext));
        if (!string.IsNullOrWhiteSpace(spec.MediaContext.VisualDesign.Characters))
        {
            sb.AppendLine("--- Character design sheet (fixed for the whole story) ---");
            sb.AppendLine("Draw each character below with EXACTLY this face, hair, skin tone, clothing and colors in every illustration. Never change outfits, hairstyles or colors between images:");
            sb.AppendLine(spec.MediaContext.VisualDesign.Characters);
        }
        sb.AppendLine("--- Art style (identical for every illustration of this story) ---");
        sb.AppendLine(spec.MediaContext.VisualDesign.Style);
        if (spec.IsCharacterPortrait)
        {
            sb.AppendLine("--- Character portrait ---");
            sb.AppendLine("Draw ONLY the single character described below as a clear 2D storybook portrait: the character centered, facing the viewer, " +
                          "head and upper body fully visible, on a simple soft plain background. Use the character's appearance and art style from the story media context. " +
                          "Do not show any other character or animal, and do not draw a scene.");
            sb.AppendLine(spec.SceneText);
        }
        else
        {
            sb.AppendLine("--- Visual description ---");
            if (!string.IsNullOrWhiteSpace(spec.BeatText))
            {
                sb.AppendLine("Illustrate ONLY this visual beat, while preserving the scene's continuity:");
                sb.AppendLine(IllustrationTextPolicy.WithoutQuotedWords(spec.BeatText));
                sb.AppendLine("Specific visual focus:");
                sb.AppendLine(spec.BeatVisualFocus);
                sb.AppendLine(BeatSceneContextLabel);
                sb.AppendLine(IllustrationTextPolicy.WithoutQuotedWords(spec.SceneText));
            }
            else sb.AppendLine(IllustrationTextPolicy.WithoutQuotedWords(spec.VisualDescription ?? spec.SceneText));
        }
        sb.AppendLine("--- Must show ---");
        foreach (var must in spec.MustShow) sb.AppendLine($"- {must}");
        sb.AppendLine("--- Must not contradict ---");
        foreach (var mustNot in spec.MustNotContradict) sb.AppendLine($"- {mustNot}");
        if (!string.IsNullOrWhiteSpace(spec.PromptFeedback))
        {
            sb.AppendLine("--- Constraints from previous failed attempt ---");
            sb.AppendLine(spec.PromptFeedback);
        }
        sb.AppendLine("--- Mandatory final image constraint ---");
        sb.AppendLine(IllustrationTextPolicy.Instruction);
        sb.AppendLine(SingleSubjectPolicy);
        sb.AppendLine(AnatomyPolicy);
        return sb.ToString();
    }

    private static object BuildRequestBody(string prompt, ImageGenerationOptions options) => new
    {
        contents = new[]
        {
            new { role = "user", parts = new[] { new { text = prompt } } }
        },
        generationConfig = new
        {
            responseModalities = new[] { "TEXT", "IMAGE" },
            candidateCount = 1,
            imageConfig = new
            {
                aspectRatio = options.AspectRatio
            }
        },
        safetySettings = BuildSafetySettings(options.SafetySetting)
    };

    private static object[] BuildSafetySettings(string setting)
    {
        var threshold = setting.Trim().ToLowerInvariant() switch
        {
            "block_most" => "BLOCK_LOW_AND_ABOVE",
            "block_few" => "BLOCK_ONLY_HIGH",
            "block_none" => "BLOCK_NONE",
            _ => "BLOCK_MEDIUM_AND_ABOVE"
        };
        return
        [
            new { category = "HARM_CATEGORY_HARASSMENT", threshold },
            new { category = "HARM_CATEGORY_HATE_SPEECH", threshold },
            new { category = "HARM_CATEGORY_SEXUALLY_EXPLICIT", threshold },
            new { category = "HARM_CATEGORY_DANGEROUS_CONTENT", threshold }
        ];
    }

    private static bool IsTransient(System.Net.HttpStatusCode code) =>
        code is System.Net.HttpStatusCode.TooManyRequests or System.Net.HttpStatusCode.RequestTimeout or
        System.Net.HttpStatusCode.ServiceUnavailable || (int)code >= 500;

    private static async Task<(byte[] bytes, string? mimeHint, ProviderTokenUsage usage, string trafficType)> ExtractFirstInlineImageAsync(
        Stream responseBody, CancellationToken cancellationToken)
    {
        using var ms = new MemoryStream();
        await responseBody.CopyToAsync(ms, cancellationToken).ConfigureAwait(false);
        var json = Encoding.UTF8.GetString(ms.ToArray());
        var usage = MediaProviderDiagnostics.ExtractUsageMetadata(json);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var trafficType = root.TryGetProperty("usageMetadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object &&
            metadata.TryGetProperty("trafficType", out var traffic) && traffic.ValueKind == JsonValueKind.String
            ? traffic.GetString()! : "unknown";
        if (!root.TryGetProperty("candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array || candidates.GetArrayLength() == 0)
            throw new PermanentMediaGenerationException("GEMINI_IMAGE_NO_CANDIDATES");
        var parts = candidates[0].GetProperty("content").GetProperty("parts");
        foreach (var part in parts.EnumerateArray())
        {
            if (part.TryGetProperty("inlineData", out var inline))
            {
                var b64 = inline.GetProperty("data").GetString()
                          ?? throw new PermanentMediaGenerationException("GEMINI_IMAGE_EMPTY_DATA");
                var mime = inline.TryGetProperty("mimeType", out var m) ? m.GetString() : null;
                return (Convert.FromBase64String(b64), mime, usage, trafficType);
            }
        }
        throw new PermanentMediaGenerationException("GEMINI_IMAGE_NO_INLINE_DATA");
    }
}
