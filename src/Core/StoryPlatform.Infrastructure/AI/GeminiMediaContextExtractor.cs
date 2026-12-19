using System;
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
using StoryPlatform.Infrastructure.AI;

namespace StoryPlatform.Infrastructure.AI;

/// <summary>
/// Gemini text-only extraction of rich semantic context from a story version.
/// Routes to either Vertex AI (OAuth2 Bearer token) or the public Gemini REST API
/// (x-goog-api-key header) based on <c>VertexOptions.UseVertex</c>.
/// </summary>
public sealed class GeminiMediaContextExtractor : IMediaContextExtractor
{
    private readonly HttpClient _httpClient;
    private readonly GeminiOptions _gemini;
    private readonly VertexOptions _vertex;
    private readonly ILogger<GeminiMediaContextExtractor> _logger;
    private readonly IMediaOutboundPrivacyGuard _privacyGuard;

    public GeminiMediaContextExtractor(
        HttpClient httpClient,
        IOptions<GeminiOptions> geminiOptions,
        IOptions<VertexOptions> vertexOptions,
        ILogger<GeminiMediaContextExtractor> logger,
        IMediaOutboundPrivacyGuard? privacyGuard = null)
    {
        _httpClient = httpClient;
        _gemini = geminiOptions.Value;
        _vertex = vertexOptions.Value;
        _logger = logger;
        _privacyGuard = privacyGuard ?? new DeterministicMediaOutboundPrivacyGuard();
        if (_httpClient.Timeout == Timeout.InfiniteTimeSpan || _httpClient.Timeout.TotalSeconds > _gemini.TimeoutSeconds)
            _httpClient.Timeout = TimeSpan.FromSeconds(_gemini.TimeoutSeconds);
    }

    public async Task<ExtractedMediaContext> ExtractAsync(
        MediaContextBuildRequest request, CancellationToken cancellationToken = default)
    {
        var prompt = BuildPrompt(request);
        _privacyGuard.EnsureSafeForProvider("MediaContextExtraction", prompt);

        if (!_vertex.UseVertex && string.IsNullOrWhiteSpace(_gemini.ApiKey))
            return FallbackResult();

        try
        {
            var body = BuildRequestBody(prompt);
            using var httpRequest = BuildRequest(body);
            using var response = await _httpClient.SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);

            var statusCode = response.StatusCode;
            var content = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!IsSuccess(statusCode))
            {
                _logger.LogWarning("Context extractor HTTP {Status}, using fallback", (int)statusCode);
                return FallbackResult();
            }
            return ParseResponse(content);
        }
        catch (MediaProviderPrivacyException)
        {
            throw;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Context extraction failed ErrorType={ErrorType}, using fallback", ex.GetType().Name);
            return FallbackResult();
        }
    }

    private static bool IsSuccess(System.Net.HttpStatusCode code)
    {
        var n = (int)code;
        return n >= 200 && n < 300;
    }

    private HttpRequestMessage BuildRequest(object body)
    {
        var url = VertexUrlResolver.Resolve(_vertex, _gemini, "gemini-3.8-flash");
        var msg = new HttpRequestMessage(HttpMethod.Post, url);
        if (!_vertex.UseVertex)
        {
            msg.Headers.Add("x-goog-api-key", _gemini.ApiKey);
        }
        msg.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        return msg;
    }

    private static string BuildPrompt(MediaContextBuildRequest request)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Extract semantic context from this children's story for illustration generation.");
        sb.AppendLine();
        sb.AppendLine("STORY TITLE: " + request.Title);
        sb.AppendLine("LESSON: " + (request.Lesson ?? "(none)"));
        sb.AppendLine("CONTENT:");
        sb.AppendLine(request.Content);
        sb.AppendLine();
        if (request.AuthorCharacters is { Count: > 0 } authored)
        {
            sb.AppendLine("AUTHOR'S CHARACTERS (authoritative, one per line as 'name – description'):");
            foreach (var character in authored) sb.AppendLine("- " + character);
            sb.AppendLine("Use these names exactly. Base each character's look on the author's description; invent only details the description does not give.");
            sb.AppendLine();
        }
        if (!string.IsNullOrWhiteSpace(request.AuthorSetting))
        {
            sb.AppendLine("AUTHOR'S SETTING (place and time for all backgrounds): " + request.AuthorSetting);
            sb.AppendLine();
        }
        sb.AppendLine("Write a fixed visual design so every illustration of this story looks like the same book.");
        sb.AppendLine("characterList: one line per character or important recurring object, 'Name: age, gender, skin tone, hair style and color, eye color, exact outfit with colors, signature accessories'. Invent concrete details when the story does not give them, and keep them consistent with the story.");
        sb.AppendLine("visualStyleGuidance: ONE art style only (medium, line work, shading, color palette, lighting, level of detail), the same for all pages.");
        sb.AppendLine("Do not describe plot events. Both values must be plain strings.");
        sb.AppendLine("Respond ONLY with valid JSON:");
        sb.AppendLine(@"{ ""characterList"": ""..."", ""visualStyleGuidance"": ""..."", ""safetyConstraints"": ""..."" }");
        return sb.ToString();
    }

    private static object BuildRequestBody(string prompt) => new
    {
        contents = new[] { new { role = "user", parts = new[] { new { text = prompt } } } },
        generationConfig = new { thinkingConfig = new { thinkingLevel = "LOW" } }
    };

    private static ExtractedMediaContext ParseResponse(string content)
    {
        try
        {
            var payload = GeminiResponseJson.ExtractFirstTextPayload(content);
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            var chars = ReadText(root, "characterList");
            var style = ReadText(root, "visualStyleGuidance");
            var safety = ReadText(root, "safetyConstraints");
            return new ExtractedMediaContext(payload, chars, style, safety);
        }
        catch
        {
            return new ExtractedMediaContext(content, null, null, null);
        }
    }

    // The model sometimes returns an array/object instead of a string; keep its text rather than dropping the guide.
    private static string? ReadText(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element)) return null;
        var text = element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Array => string.Join("\n", element.EnumerateArray()
                .Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : x.GetRawText())),
            JsonValueKind.Object or JsonValueKind.Number => element.GetRawText(),
            _ => null
        };
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private static ExtractedMediaContext FallbackResult() =>
        new("{}", null, null, null);
}
