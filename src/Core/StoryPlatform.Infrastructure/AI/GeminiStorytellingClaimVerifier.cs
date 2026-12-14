using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;

namespace StoryPlatform.Infrastructure.AI;

/// <summary>
/// Kiểm tra độc lập trên Vertex AI xem từng ý trong câu trả lời có hoàn toàn được dữ kiện đã dẫn hỗ trợ hay không.
/// Chặn các trường hợp dẫn đúng mã dữ kiện nhưng tự thêm nhân vật, nguyên nhân, kết quả hoặc bài học.
/// Nguyên tắc fail-closed: lỗi hoặc không chắc chắn thì trả null để Core dùng lời dự phòng.
/// </summary>
public sealed class GeminiStorytellingClaimVerifier(
    HttpClient client,
    IOptions<StorytellingIntentOptions> options,
    IOptions<VertexOptions> vertexOptions,
    IMediaOutboundPrivacyGuard privacyGuard,
    ILogger<GeminiStorytellingClaimVerifier>? logger = null) : IStorytellingClaimVerifier
{
    private const string OperationName = "StorytellingClaimVerify";
    private const string Provider = "VertexAI";
    private const string Invalid = "GEMINI_VERIFY_INVALID_RESPONSE";
    private const string Blocked = "GEMINI_VERIFY_BLOCKED";
    private readonly ILogger _logger = logger ?? NullLogger<GeminiStorytellingClaimVerifier>.Instance;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private const string Instructions =
        "You are a strict fact-checking verifier for a children's storytelling app. " +
        "Given claims (each with factIds referencing f# facts and/or s# heardSentences) alongside the supplied facts and verbatim heardSentences (s# take precedence if summaries differ), verify whether EVERY single detail in EVERY claim " +
        "(characters, actions, causes, effects, emotions, negations, and moral lessons) is explicitly supported by the items cited in its factIds. " +
        "A valid factId (f# or s#) is NOT enough if the claim adds any unstated cause, extra character, extra event, negation flip, or moral lesson not explicitly present in its cited items. " +
        "Be strict and conservative: if anything is added, extrapolated, contradicted, or uncertain, return supported=false with a short reason code.";

    private static readonly object ResponseSchema = new
    {
        type = "OBJECT",
        properties = new
        {
            supported = new { type = "BOOLEAN" },
            reason = new { type = "STRING" }
        },
        required = new[] { "supported", "reason" }
    };

    public bool CanDispatch(ClaimVerificationRequest request)
    {
        var current = options.Value;
        var vertex = vertexOptions.Value;
        var hasEvidence = request.Facts.Count > 0 || request.HeardSentences is { Count: > 0 };
        if (!current.LiveGenerativeAiEnabled || !current.ZeroDataRetentionConfirmed || string.IsNullOrWhiteSpace(current.Model)
            || !vertex.UseVertex || string.IsNullOrWhiteSpace(vertex.ProjectId) || string.IsNullOrWhiteSpace(vertex.Location)
            || request.Claims.Count == 0 || !hasEvidence)
            return false;

        try
        {
            privacyGuard.EnsureSafeForProvider(
                OperationName,
                request.Claims.Select(c => c.Text)
                    .Concat(request.Facts.Select(f => $"{f.Title}: {f.Statement}"))
                    .Concat((request.HeardSentences ?? []).Select(s => s.Text)));
            return true;
        }
        catch (MediaProviderPrivacyException)
        {
            return false;
        }
    }

    public async Task<ClaimVerificationResult?> VerifyAsync(ClaimVerificationRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!CanDispatch(request)) return null;

        var current = options.Value;
        var generationConfig = new Dictionary<string, object>
        {
            ["temperature"] = 0,
            ["maxOutputTokens"] = 128,
            ["responseMimeType"] = "application/json",
            ["responseSchema"] = ResponseSchema
        };
        if (current.ThinkingBudget.HasValue)
            generationConfig["thinkingConfig"] = new { thinkingBudget = current.ThinkingBudget.Value };
        else if (!string.IsNullOrWhiteSpace(current.ThinkingLevel))
            generationConfig["thinkingConfig"] = new { thinkingLevel = current.ThinkingLevel };

        var body = new
        {
            systemInstruction = new { parts = new[] { new { text = Instructions } } },
            contents = new[]
            {
                new { role = "user", parts = new[] { new { text = JsonSerializer.Serialize(request, JsonOptions) } } }
            },
            generationConfig
        };

        var payload = JsonSerializer.Serialize(body, JsonOptions);
        var elapsed = Stopwatch.StartNew();
        MediaProviderDiagnostics.LogStarted(_logger, OperationName, Provider, current.Model,
            request.Claims.Sum(c => c.Text.Length), Encoding.UTF8.GetByteCount(payload));
        using var message = new HttpRequestMessage(HttpMethod.Post,
            VertexUrlResolver.Resolve(vertexOptions.Value, new GeminiOptions(), current.Model))
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };

        try
        {
            using var response = await client.SendAsync(message, ct);
            var requestId = MediaProviderDiagnostics.ExtractAllowlistedRequestId(response);
            if (!response.IsSuccessStatusCode)
            {
                MediaProviderDiagnostics.LogFailed(_logger, OperationName, Provider, current.Model,
                    elapsed.Elapsed.TotalMilliseconds, (int)response.StatusCode,
                    $"GEMINI_VERIFY_HTTP_{(int)response.StatusCode}",
                    MediaProviderDiagnostics.GetRetryAfterSeconds(response), requestId, nameof(HttpRequestException));
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(ct);
            var (result, errorCode) = Parse(json);
            if (result is null)
            {
                MediaProviderDiagnostics.LogFailed(_logger, OperationName, Provider, current.Model,
                    elapsed.Elapsed.TotalMilliseconds, (int)response.StatusCode, errorCode, null, requestId, "InvalidResponse");
                return null;
            }

            MediaProviderDiagnostics.LogCompleted(_logger, OperationName, Provider, current.Model,
                elapsed.Elapsed.TotalMilliseconds, (int)response.StatusCode, requestId,
                Encoding.UTF8.GetByteCount(json), "application/json");
            return result;
        }
        catch (OperationCanceledException)
        {
            MediaProviderDiagnostics.LogCancelled(_logger, OperationName, Provider, current.Model,
                elapsed.Elapsed.TotalMilliseconds, ct.IsCancellationRequested);
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            MediaProviderDiagnostics.LogFailed(_logger, OperationName, Provider, current.Model,
                elapsed.Elapsed.TotalMilliseconds, null, "GEMINI_VERIFY_UNAVAILABLE", null, null, ex.GetType().Name);
            return null;
        }
    }

    private static (ClaimVerificationResult? Result, string ErrorCode) Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.TryGetProperty("promptFeedback", out var feedback) && feedback.TryGetProperty("blockReason", out _))
                return (null, Blocked);
            if (!root.TryGetProperty("candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array
                || candidates.GetArrayLength() != 1)
                return (null, Invalid);
            var candidate = candidates[0];
            var finish = candidate.TryGetProperty("finishReason", out var reason) ? reason.GetString() : null;
            if (finish is "SAFETY" or "PROHIBITED_CONTENT" or "BLOCKLIST" or "SPII" or "RECITATION") return (null, Blocked);
            if (finish != "STOP") return (null, Invalid);

            var text = string.Concat(candidate.GetProperty("content").GetProperty("parts").EnumerateArray()
                .Where(part => !(part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True))
                .Select(part => part.TryGetProperty("text", out var value) ? value.GetString() : null));

            using var parsed = JsonDocument.Parse(text);
            if (parsed.RootElement.ValueKind != JsonValueKind.Object)
                return (null, Invalid);
            if (!parsed.RootElement.TryGetProperty("supported", out var supportedEl)
                || supportedEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return (null, Invalid);
            var reasonText = parsed.RootElement.TryGetProperty("reason", out var reasonEl) && reasonEl.ValueKind == JsonValueKind.String
                ? reasonEl.GetString()
                : null;
            return (new ClaimVerificationResult(supportedEl.GetBoolean(), reasonText), string.Empty);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException
            or IndexOutOfRangeException or ArgumentException)
        {
            return (null, Invalid);
        }
    }
}
