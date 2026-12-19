using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;

namespace StoryPlatform.Infrastructure.AI;

/// <summary>
/// Đạo diễn giọng kể thử nghiệm: Gemini đọc đoạn và cảnh rồi đề xuất cách kể (cảm xúc, nhịp, chỗ ngừng, từ nhấn, giọng lời thoại).
/// Lỗi hoặc trả lời sai dạng thì trả null để ứng dụng dùng luật tất định; chỉ hủy từ phía gọi mới ném ra.
/// </summary>
public sealed class GeminiNarrationDirector : INarrationDirector
{
    private const string Model = "gemini-3.8-flash";
    private const string OperationName = "NarrationDirection";
    private readonly HttpClient _httpClient;
    private readonly GeminiOptions _gemini;
    private readonly VertexOptions _vertex;
    private readonly ILogger<GeminiNarrationDirector> _logger;
    private readonly IMediaOutboundPrivacyGuard _privacyGuard;

    public GeminiNarrationDirector(
        HttpClient httpClient,
        IOptions<GeminiOptions> gemini,
        IOptions<VertexOptions> vertex,
        ILogger<GeminiNarrationDirector> logger,
        IMediaOutboundPrivacyGuard? privacyGuard = null)
    {
        _httpClient = httpClient;
        _gemini = gemini.Value;
        _vertex = vertex.Value;
        _logger = logger;
        _privacyGuard = privacyGuard ?? new DeterministicMediaOutboundPrivacyGuard();
        if (_httpClient.Timeout == Timeout.InfiniteTimeSpan || _httpClient.Timeout.TotalSeconds > _gemini.TimeoutSeconds)
            _httpClient.Timeout = TimeSpan.FromSeconds(_gemini.TimeoutSeconds);
    }

    public async Task<NarrationPlan?> DirectAsync(NarrationDirectorRequest request, CancellationToken cancellationToken = default)
    {
        var provider = _vertex.UseVertex ? "VertexAI" : "Gemini";
        var elapsed = Stopwatch.StartNew();
        var position = request.IsFirstScene ? "mở đầu truyện" : request.IsLastScene ? "kết truyện" : "giữa truyện";
        var prompt = new StringBuilder()
            .AppendLine("Bạn là đạo diễn giọng kể cho truyện thiếu nhi 6–10 tuổi. Chỉ có MỘT người kể, giọng ấm áp, nhất quán.")
            .AppendLine("Hãy đề xuất cách kể đoạn SEGMENT (nằm trong SCENE). Không viết lại, không tóm tắt, không trích truyện,")
            .AppendLine("trừ các từ nhấn chép NGUYÊN VĂN từ SEGMENT. Mỗi trường là mô tả giọng ngắn (tối đa 15 từ) bằng tiếng Việt.")
            .AppendLine("Không đề xuất hiệu ứng âm thanh, tiếng cười, lời thêm, hay kịch tính quá mức. Có thể để null.")
            .AppendLine("Return ONLY a JSON object: {\"emotion\":string|null,\"pace\":string|null,\"pauses\":string|null,\"emphasis\":string[],\"dialogueTone\":string|null}")
            .AppendLine($"Vị trí: {position}.")
            .AppendLine("SCENE:").AppendLine(request.SceneText)
            .AppendLine("SEGMENT:").Append(request.SegmentText).ToString();

        try
        {
            _privacyGuard.EnsureSafeForProvider(OperationName, prompt);
        }
        catch (MediaProviderPrivacyException ex)
        {
            MediaProviderDiagnostics.LogFailed(
                _logger, OperationName, provider, Model, elapsed.Elapsed.TotalMilliseconds,
                null, ex.ErrorCode, null, null, ex.GetType().Name);
            return null;
        }

        if (!_vertex.UseVertex && string.IsNullOrWhiteSpace(_gemini.ApiKey)) return null;

        var body = new
        {
            contents = new[] { new { role = "user", parts = new[] { new { text = prompt } } } },
            generationConfig = new { thinkingConfig = new { thinkingLevel = "LOW" } }
        };
        var payloadJson = JsonSerializer.Serialize(body);
        MediaProviderDiagnostics.LogStarted(_logger, OperationName, provider, Model, prompt.Length, Encoding.UTF8.GetByteCount(payloadJson));

        using var message = new HttpRequestMessage(HttpMethod.Post, VertexUrlResolver.Resolve(_vertex, _gemini, Model));
        if (!_vertex.UseVertex) message.Headers.Add("x-goog-api-key", _gemini.ApiKey);
        message.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");
        try
        {
            using var response = await _httpClient.SendAsync(message, cancellationToken).ConfigureAwait(false);
            var providerRequestId = MediaProviderDiagnostics.ExtractAllowlistedRequestId(response);
            if (!response.IsSuccessStatusCode)
            {
                MediaProviderDiagnostics.LogFailed(
                    _logger, OperationName, provider, Model, elapsed.Elapsed.TotalMilliseconds,
                    (int)response.StatusCode, $"GEMINI_NARRATION_DIRECTOR_HTTP_{(int)response.StatusCode}",
                    MediaProviderDiagnostics.GetRetryAfterSeconds(response), providerRequestId, nameof(HttpRequestException));
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            MediaProviderDiagnostics.LogCompleted(
                _logger, OperationName, provider, Model, elapsed.Elapsed.TotalMilliseconds, (int)response.StatusCode,
                providerRequestId, Encoding.UTF8.GetByteCount(json), "application/json", MediaProviderDiagnostics.ExtractUsageMetadata(json));
            return ParsePlan(json);
        }
        catch (OperationCanceledException)
        {
            MediaProviderDiagnostics.LogCancelled(
                _logger, OperationName, provider, Model, elapsed.Elapsed.TotalMilliseconds, cancellationToken.IsCancellationRequested);
            if (cancellationToken.IsCancellationRequested) throw;
            return null;
        }
        catch (Exception exception)
        {
            MediaProviderDiagnostics.LogFailed(
                _logger, OperationName, provider, Model, elapsed.Elapsed.TotalMilliseconds,
                null, "GEMINI_NARRATION_DIRECTOR_UNAVAILABLE", null, null, exception.GetType().Name);
            return null;
        }
    }

    private static NarrationPlan? ParsePlan(string envelopeJson)
    {
        try
        {
            using var envelope = JsonDocument.Parse(envelopeJson);
            var parts = envelope.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts");
            var answer = (parts.EnumerateArray().First(x => x.TryGetProperty("text", out _)).GetProperty("text").GetString() ?? "").Trim();
            if (answer.StartsWith("```", StringComparison.Ordinal))
            {
                var firstNewline = answer.IndexOf('\n');
                answer = firstNewline < 0 ? "" : answer[(firstNewline + 1)..];
                if (answer.EndsWith("```", StringComparison.Ordinal)) answer = answer[..^3].Trim();
            }

            using var result = JsonDocument.Parse(answer);
            var root = result.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!TryText(root, "emotion", out var emotion) || !TryText(root, "pace", out var pace) ||
                !TryText(root, "pauses", out var pauses) || !TryText(root, "dialogueTone", out var dialogueTone))
                return null;

            List<string>? emphasis = null;
            if (root.TryGetProperty("emphasis", out var list) && list.ValueKind != JsonValueKind.Null)
            {
                if (list.ValueKind != JsonValueKind.Array) return null;
                emphasis = list.EnumerateArray()
                    .Where(x => x.ValueKind == JsonValueKind.String)
                    .Select(x => x.GetString()!)
                    .ToList();
            }

            return new NarrationPlan(emotion, pace, pauses, emphasis, dialogueTone);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>Trường vắng hoặc null là hợp lệ; sai kiểu (số, mảng…) thì cả bản chỉ đạo bị loại.</summary>
    private static bool TryText(JsonElement root, string name, out string? value)
    {
        value = null;
        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null) return true;
        if (element.ValueKind != JsonValueKind.String) return false;
        value = element.GetString();
        return true;
    }
}
