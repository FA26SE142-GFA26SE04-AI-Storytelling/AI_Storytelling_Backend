using System.Collections.Concurrent;
using System.Security.Cryptography;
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
    internal const string RequestTypeHeader = "X-Vertex-AI-LLM-Request-Type";
    internal const string PriorityHeader = "X-Vertex-AI-LLM-Shared-Request-Type";
    private readonly HttpClient _httpClient;
    private readonly GeminiOptions _gemini;
    private readonly VertexOptions _vertex;
    private readonly ImageGenerationOptions _image;
    private readonly ILogger<GeminiImageGenerationProvider> _logger;
    private readonly IMediaOutboundPrivacyGuard _privacyGuard;
    private const int MaxRefusedPrompts = 1000;
    // Mã băm của mô tả từng bị từ chối; các khu vực dùng chung để lượt thử lại (kể cả sau 429) không gửi lại mô tả đó.
    private ConcurrentDictionary<string, bool> _refusedPrompts = new(StringComparer.Ordinal);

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

    /// <summary>Cùng cấu hình và HttpClient, nhưng gọi một khu vực Vertex AI khác (tùy chọn bật/tắt Priority PayGo).</summary>
    internal GeminiImageGenerationProvider At(string location) => At(location, (bool?)null);

    internal GeminiImageGenerationProvider At(string location, bool? usePriority) =>
        At(location, usePriority.HasValue ? _image.WithPriority(usePriority.Value) : _image);

    /// <summary>Cùng tài khoản nhưng dùng model nhanh, vốn chỉ có ở global.</summary>
    internal GeminiImageGenerationProvider Fast() => At("global", _image.WithFastModel());

    private GeminiImageGenerationProvider At(string location, ImageGenerationOptions options) => new(_httpClient, Options.Create(_gemini),
        Options.Create(new VertexOptions { UseVertex = _vertex.UseVertex, ProjectId = _vertex.ProjectId, Location = location }),
        Options.Create(options), _logger, _privacyGuard)
        { _refusedPrompts = _refusedPrompts };

    /// <summary>Google từ chối vì hình quá giống nhân vật, tác phẩm có sẵn.</summary>
    internal const string LikenessRefused = "GEMINI_IMAGE_LIKENESS_REFUSED";
    /// <summary>Google từ chối vì lý do khác, thường là an toàn.</summary>
    internal const string Refused = "GEMINI_IMAGE_REFUSED";
    private const string NoPicture = "GEMINI_IMAGE_NO_INLINE_DATA";

    // Chỉ thêm khi bị từ chối: nhân vật của truyện là nhân vật mới, không được giống nhân vật đã có.
    internal const string OriginalDesignPolicy =
        "\n--- Original character design ---\n" +
        "Every character here is an ORIGINAL character invented for this story. Design it with its own face, proportions and markings. " +
        "It must not look like, or be a variation of, any existing character from a film, cartoon, game, book or brand.\n";

    // Chân dung cận mặt trên nền trơn dễ giống nhân vật có sẵn nhất; đặt nhân vật vào bối cảnh truyện như tranh cảnh thì được chấp nhận.
    private const string PortraitInStorySetting =
        "This replaces the portrait framing above: show the same single character full body, seen from a little further away, inside the place where the story happens, " +
        "calmly doing something simple. Keep the clothing and colors from the design sheet and still show no other character.\n";

    public async Task<GeneratedMedia> GenerateAsync(
        SceneSpecification specification, CancellationToken cancellationToken = default)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(BuildPrompt(specification, _image))));
        if (_refusedPrompts.ContainsKey(key))
            return await GenerateOnceAsync(specification, originalDesign: true, cancellationToken).ConfigureAwait(false);
        try
        {
            return await GenerateOnceAsync(specification, originalDesign: false, cancellationToken).ConfigureAwait(false);
        }
        catch (PermanentMediaGenerationException ex) when (ex.ErrorCode is LikenessRefused or NoPicture)
        {
            if (ex.ErrorCode == LikenessRefused)
            {
                if (_refusedPrompts.Count >= MaxRefusedPrompts) _refusedPrompts.Clear();
                _refusedPrompts[key] = true;
            }
            // Gửi lại y nguyên thì vẫn bị từ chối, nên lần này yêu cầu thiết kế riêng. Chỉ thêm đúng một lần.
            _logger.LogWarning("Image drawn again after a reply without a picture Model={Model} Code={Code}", _image.Model, ex.ErrorCode);
            return await GenerateOnceAsync(specification, originalDesign: ex.ErrorCode == LikenessRefused, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async Task<GeneratedMedia> GenerateOnceAsync(
        SceneSpecification specification, bool originalDesign, CancellationToken cancellationToken)
    {
        var provider = _vertex.UseVertex ? "VertexAI" : "Gemini";
        var elapsed = Stopwatch.StartNew();
        ProviderMediaContextSerializer.Validate(specification.MediaContext);

        var prompt = BuildPrompt(specification, _image);
        if (originalDesign) prompt += OriginalDesignPolicy + (specification.IsCharacterPortrait ? PortraitInStorySetting : string.Empty);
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

        var body = BuildRequestBody(prompt, specification, _image, _vertex.UseVertex);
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
            {
                if (string.Equals(trafficType, "ON_DEMAND_PRIORITY", StringComparison.OrdinalIgnoreCase))
                    _logger.LogInformation("Image traffic type Model={Model} Region={Region} TrafficType={TrafficType}",
                        _image.Model, _vertex.UseVertex ? _vertex.Location : "Gemini", trafficType);
                else
                    _logger.LogWarning("Image priority request downgraded Model={Model} Region={Region} TrafficType={TrafficType}",
                        _image.Model, _vertex.UseVertex ? _vertex.Location : "Gemini", trafficType);
            }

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
            message.Headers.Add(RequestTypeHeader, "shared");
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

    internal const string SheetPolicy =
        "Every panel has exactly the same size and is a complete 16:9 picture on its own. Separate the panels with straight, plain pure white gutters of equal width " +
        "at exactly equal spacing, with no outer border. No drawing, character or object may cross a gutter, and no panel may be divided further. " +
        "Never write numbers, position names or captions on the panels. Each panel shows ONLY its own description; never mix characters, objects or events between panels. " +
        "The rules about drawing something only once and about one frozen moment apply inside EACH panel.";

    // Gọi ô theo vị trí chứ không đánh số: có số thì model viết luôn số vào hình.
    private static string PanelName(int index, int side) => side == 2
        ? new[] { "top-left", "top-right", "bottom-left", "bottom-right" }[index]
        : new[] { "top-left", "top-center", "top-right", "middle-left", "center", "middle-right", "bottom-left", "bottom-center", "bottom-right" }[index];

    private static string KeyMoment(SceneSpecification panel) =>
        panel.IsCharacterPortrait ? panel.SceneText : panel.BeatVisualFocus ?? panel.VisualDescription ?? panel.SceneText;

    // Nhiều hình trên một tấm: chỉ gửi ý chính của từng hình, không gửi cả đoạn văn, để nội dung các ô không lẫn nhau.
    private static string BuildSheetPrompt(SceneSpecification spec, IReadOnlyList<SceneSpecification> panels, ImageGenerationOptions options)
    {
        var side = (int)Math.Sqrt(panels.Count);
        var sb = new StringBuilder();
        sb.AppendLine($"Create ONE image that is a contact sheet of exactly {panels.Count} separate, finished, wordless paintings for children, arranged in an exact grid of {side} columns and {side} rows. " +
            "It is not a comic page: the paintings will be cut apart and shown one at a time, and each one tells its moment only through faces, poses and scenery, with no speech bubbles, captions or sound words.");
        sb.AppendLine(IllustrationTextPolicy.Instruction);
        sb.AppendLine("Avoid any unsafe content for children aged 6-12.");
        sb.AppendLine(SheetPolicy);
        sb.AppendLine($"People policy: {options.PersonGeneration}. Do not depict children in unsafe, sexualized, or exploitative situations.");
        ProviderMediaContextSerializer.Validate(spec.MediaContext);
        sb.AppendLine(spec.MediaContext.VisualDesign.ContinuityRule);
        if (!string.IsNullOrWhiteSpace(spec.MediaContext.VisualDesign.Setting))
        {
            sb.AppendLine("--- Setting of the whole story ---");
            sb.AppendLine(spec.MediaContext.VisualDesign.Setting);
        }
        if (!string.IsNullOrWhiteSpace(spec.MediaContext.VisualDesign.Characters))
        {
            sb.AppendLine("--- Character design sheet (fixed for the whole story) ---");
            sb.AppendLine("Draw each character below with EXACTLY this face, hair, skin tone, clothing and colors in every panel, unless a panel says otherwise:");
            sb.AppendLine(spec.MediaContext.VisualDesign.Characters);
        }
        sb.AppendLine("--- Art style (identical in every panel) ---");
        sb.AppendLine(spec.MediaContext.VisualDesign.Style);
        sb.AppendLine("--- What to paint at each position in the grid (instructions for the painter, never words to write) ---");
        for (var i = 0; i < panels.Count; i++)
        {
            var panel = panels[i];
            var same = panels.Take(i).ToList().FindIndex(x => ReferenceEquals(x, panel));
            var content = IllustrationTextPolicy.WithoutQuotedWords(KeyMoment(panel));
            // Hai cảnh khác nhau có khi chung một ý chính; thêm đoạn văn riêng để model vẽ ra hai tranh khác nhau.
            if (same < 0 && !panel.IsCharacterPortrait && panel.BeatText is { Length: > 0 } own &&
                panels.Any(x => !ReferenceEquals(x, panel) && KeyMoment(x) == KeyMoment(panel)))
                content += " This picture shows this part of it: " + IllustrationTextPolicy.WithoutQuotedWords(own);
            sb.AppendLine($"- {PanelName(i, side)} picture: " +
                (same >= 0 ? $"Same moment as the {PanelName(same, side)} picture, seen from a slightly different angle. " : string.Empty) +
                (panel.IsCharacterPortrait
                    ? "Portrait of ONLY this single character, centered, facing the viewer, head and upper body fully visible, on a simple soft pastel background that is not white, no other character or animal: "
                    : string.Empty) + content +
                (string.IsNullOrWhiteSpace(panel.PromptFeedback) ? string.Empty
                    : " Corrections for this picture only: " + string.Join(' ', panel.PromptFeedback.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))));
        }
        sb.AppendLine("--- Must not contradict ---");
        foreach (var mustNot in spec.MustNotContradict) sb.AppendLine($"- {mustNot}");
        sb.AppendLine("--- Mandatory final image constraint ---");
        sb.AppendLine(IllustrationTextPolicy.Instruction);
        sb.AppendLine(SingleSubjectPolicy);
        sb.AppendLine(AnatomyPolicy);
        sb.AppendLine(SheetPolicy);
        return sb.ToString();
    }

    private static string BuildPrompt(SceneSpecification spec, ImageGenerationOptions options)
    {
        if (spec.Panels is { Count: > 1 } panels) return BuildSheetPrompt(spec, panels, options);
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

    private static object BuildRequestBody(string prompt, SceneSpecification spec, ImageGenerationOptions options, bool vertex)
    {
        var imageSize = spec.Panels is { } panels
            ? (spec.IsListeningImage, panels.Count > 4) switch
            {
                (true, false) => options.IllustrationImageSize,
                (false, true) => options.LargeSheetImageSize,
                _ => options.SheetImageSize
            }
            : spec.IsListeningImage ? options.ListeningImageSize : options.IllustrationImageSize;
        var modalities = options.ResponseModalities is { Length: > 0 }
            ? options.ResponseModalities.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToArray()
            : ["TEXT", "IMAGE"];
        if (modalities.Length == 0) modalities = ["TEXT", "IMAGE"];

        var imageConfig = new Dictionary<string, object> { ["aspectRatio"] = options.AspectRatio };
        if (!string.IsNullOrWhiteSpace(imageSize))
            imageConfig["imageSize"] = imageSize.Trim();
        // Mặc định là PNG, nặng gấp khoảng 6 lần nên tải về và lưu đều chậm. Chỉ Vertex có tuỳ chọn này.
        if (vertex) imageConfig["imageOutputOptions"] = new { mimeType = MagicByteValidators.JpegMime, compressionQuality = 95 };

        var generationConfig = new Dictionary<string, object>
        {
            ["responseModalities"] = modalities,
            ["candidateCount"] = 1,
            ["imageConfig"] = imageConfig
        };
        if (!string.IsNullOrWhiteSpace(options.ThinkingLevel))
            generationConfig["thinkingConfig"] = new { thinkingLevel = options.ThinkingLevel.Trim() };

        return new
        {
            contents = new[]
            {
                new { role = "user", parts = new[] { new { text = prompt } } }
            },
            generationConfig,
            safetySettings = BuildSafetySettings(options.SafetySetting)
        };
    }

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
            throw new PermanentMediaGenerationException(
                root.TryGetProperty("promptFeedback", out var feedback) && feedback.ValueKind == JsonValueKind.Object &&
                feedback.TryGetProperty("blockReason", out _) ? Refused : "GEMINI_IMAGE_NO_CANDIDATES");
        // Bị từ chối thì phản hồi vẫn là 200 nhưng không có "parts", chỉ có finishReason.
        if (!candidates[0].TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Object ||
            !content.TryGetProperty("parts", out var parts) || parts.ValueKind != JsonValueKind.Array)
            throw new PermanentMediaGenerationException(RefusalCode(candidates[0]) ?? NoPicture);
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
        throw new PermanentMediaGenerationException(RefusalCode(candidates[0]) ?? NoPicture);
    }

    private static string? RefusalCode(JsonElement candidate) =>
        (candidate.TryGetProperty("finishReason", out var reason) && reason.ValueKind == JsonValueKind.String ? reason.GetString() : null) switch
        {
            "IMAGE_PROHIBITED_CONTENT" or "IMAGE_RECITATION" or "RECITATION" => LikenessRefused,
            "IMAGE_SAFETY" or "SAFETY" or "PROHIBITED_CONTENT" or "BLOCKLIST" or "SPII" => Refused,
            _ => null
        };
}
