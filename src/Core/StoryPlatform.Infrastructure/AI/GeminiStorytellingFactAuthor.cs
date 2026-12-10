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
/// Gemini đề xuất bộ dữ kiện căn cứ (nhân vật, sự kiện, nguyên nhân, kết quả, bài học) kèm mã đoạn truyện
/// làm căn cứ để Creator xem, chỉnh sửa và duyệt từng mục trước khi xác nhận gói.
/// </summary>
public sealed class GeminiStorytellingFactAuthor : IStorytellingFactAuthor
{
    private const string DefaultModel = "gemini-2.5-flash";
    private const string OperationName = "StorytellingFacts";
    private readonly HttpClient _httpClient;
    private readonly GeminiOptions _gemini;
    private readonly VertexOptions _vertex;
    private readonly StorytellingIntentOptions _intentOptions;
    private readonly ILogger<GeminiStorytellingFactAuthor> _logger;
    private readonly IMediaOutboundPrivacyGuard _privacyGuard;

    private static readonly object ResponseSchema = new
    {
        type = "OBJECT",
        properties = new
        {
            facts = new
            {
                type = "ARRAY",
                items = new
                {
                    type = "OBJECT",
                    properties = new
                    {
                        category = new { type = "STRING", @enum = new[] { "Character", "Event", "Cause", "Effect", "Lesson" } },
                        title = new { type = "STRING" },
                        statement = new { type = "STRING" },
                        keywords = new { type = "ARRAY", items = new { type = "STRING" } },
                        evidenceSegmentIds = new { type = "ARRAY", items = new { type = "INTEGER" } }
                    },
                    required = new[] { "category", "title", "statement", "keywords", "evidenceSegmentIds" }
                }
            }
        },
        required = new[] { "facts" }
    };

    public GeminiStorytellingFactAuthor(
        HttpClient httpClient,
        IOptions<GeminiOptions> gemini,
        IOptions<VertexOptions> vertex,
        IOptions<StorytellingIntentOptions> intentOptions,
        ILogger<GeminiStorytellingFactAuthor> logger,
        IMediaOutboundPrivacyGuard? privacyGuard = null)
    {
        _httpClient = httpClient;
        _gemini = gemini.Value;
        _vertex = vertex.Value;
        _intentOptions = intentOptions.Value;
        _logger = logger;
        _privacyGuard = privacyGuard ?? new DeterministicMediaOutboundPrivacyGuard();
        if (_httpClient.Timeout == Timeout.InfiniteTimeSpan || _httpClient.Timeout.TotalSeconds > _gemini.TimeoutSeconds)
            _httpClient.Timeout = TimeSpan.FromSeconds(_gemini.TimeoutSeconds);
    }

    public async Task<IReadOnlyList<AuthoredStorytellingFact>> SuggestAsync(
        StorytellingFactExtractionBrief brief, CancellationToken ct = default)
    {
        if (brief.Segments.Count == 0) return [];
        var model = string.IsNullOrWhiteSpace(_intentOptions.Model) ? DefaultModel : _intentOptions.Model.Trim();
        var provider = _vertex.UseVertex ? "VertexAI" : "Gemini";
        var elapsed = Stopwatch.StartNew();
        var prompt = BuildPrompt(brief);

        try
        {
            _privacyGuard.EnsureSafeForProvider(OperationName, prompt);
        }
        catch (MediaProviderPrivacyException ex)
        {
            MediaProviderDiagnostics.LogFailed(
                _logger, OperationName, provider, model, elapsed.Elapsed.TotalMilliseconds,
                null, ex.ErrorCode, null, null, ex.GetType().Name);
            return [];
        }

        if (!_vertex.UseVertex && string.IsNullOrWhiteSpace(_gemini.ApiKey)) return [];

        var generationConfig = new Dictionary<string, object>
        {
            ["temperature"] = 0.2,
            ["maxOutputTokens"] = 2048,
            ["responseMimeType"] = "application/json",
            ["responseSchema"] = ResponseSchema
        };
        if (_intentOptions.ThinkingBudget.HasValue)
            generationConfig["thinkingConfig"] = new { thinkingBudget = _intentOptions.ThinkingBudget.Value };

        var body = new
        {
            contents = new[] { new { role = "user", parts = new[] { new { text = prompt } } } },
            generationConfig
        };
        var payloadJson = JsonSerializer.Serialize(body);
        MediaProviderDiagnostics.LogStarted(_logger, OperationName, provider, model, prompt.Length, Encoding.UTF8.GetByteCount(payloadJson));

        using var message = new HttpRequestMessage(HttpMethod.Post, VertexUrlResolver.Resolve(_vertex, _gemini, model));
        if (!_vertex.UseVertex) message.Headers.Add("x-goog-api-key", _gemini.ApiKey);
        message.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");
        try
        {
            using var response = await _httpClient.SendAsync(message, ct).ConfigureAwait(false);
            var providerRequestId = MediaProviderDiagnostics.ExtractAllowlistedRequestId(response);
            if (!response.IsSuccessStatusCode)
            {
                MediaProviderDiagnostics.LogFailed(
                    _logger, OperationName, provider, model, elapsed.Elapsed.TotalMilliseconds,
                    (int)response.StatusCode, $"GEMINI_STORYTELLING_FACTS_HTTP_{(int)response.StatusCode}",
                    MediaProviderDiagnostics.GetRetryAfterSeconds(response), providerRequestId, nameof(HttpRequestException));
                return [];
            }

            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            MediaProviderDiagnostics.LogCompleted(
                _logger, OperationName, provider, model, elapsed.Elapsed.TotalMilliseconds, (int)response.StatusCode,
                providerRequestId, Encoding.UTF8.GetByteCount(json), "application/json", MediaProviderDiagnostics.ExtractUsageMetadata(json));
            return Parse(json);
        }
        catch (OperationCanceledException)
        {
            MediaProviderDiagnostics.LogCancelled(
                _logger, OperationName, provider, model, elapsed.Elapsed.TotalMilliseconds, ct.IsCancellationRequested);
            if (ct.IsCancellationRequested) throw;
            return [];
        }
        catch (Exception ex)
        {
            MediaProviderDiagnostics.LogFailed(
                _logger, OperationName, provider, model, elapsed.Elapsed.TotalMilliseconds,
                null, "GEMINI_STORYTELLING_FACTS_UNAVAILABLE", null, null, ex.GetType().Name);
            return [];
        }
    }

    private static string BuildPrompt(StorytellingFactExtractionBrief brief)
    {
        var sb = new StringBuilder()
            .AppendLine("Bạn là biên tập viên truyện thiếu nhi (3–8 tuổi). Hãy trích xuất bộ dữ kiện căn cứ chính xác từ các đoạn truyện bên dưới.")
            .AppendLine("Chỉ dùng thông tin có thật trong văn bản truyện. KHÔNG suy diễn hay bịa thêm chi tiết.")
            .AppendLine("Mỗi dữ kiện thuộc một trong 5 loại:")
            .AppendLine("- Character: nhân vật trong truyện (tên đúng như trong truyện, vai trò/đặc điểm được nêu).")
            .AppendLine("- Event: sự kiện chính diễn ra trong đoạn truyện.")
            .AppendLine("- Cause: nguyên nhân dẫn đến một sự việc được nêu rõ trong truyện.")
            .AppendLine("- Effect: kết quả của hành động/sự việc trong truyện.")
            .AppendLine("- Lesson: bài học của câu chuyện; CHỈ gắn với các đoạn cuối hoặc đoạn thực sự làm rõ bài học để không tiết lộ sớm.")
            .AppendLine("Mỗi dữ kiện gồm:")
            .AppendLine("- title: nhãn ngắn (<= 60 ký tự).")
            .AppendLine("- statement: 1–2 câu tiếng Việt ngắn gọn, ấm áp, dễ hiểu (<= 220 ký tự).")
            .AppendLine("- keywords: 2–5 từ khóa ngắn liên quan.")
            .AppendLine("- evidenceSegmentIds: danh sách mã segmentId thật sự chứa căn cứ (phải lấy đúng số ID từ danh sách bên dưới).")
            .AppendLine($"Tên truyện: {brief.Title}");
        if (!string.IsNullOrWhiteSpace(brief.Lesson))
            sb.AppendLine($"Bài học gốc của tác giả: {brief.Lesson.Trim()}");
        sb.AppendLine("CÁC ĐOẠN TRUYỆN:");
        foreach (var seg in brief.Segments)
        {
            sb.AppendLine($"[segmentId={seg.SegmentId} | Cảnh {seg.SceneIndex + 1} | Đoạn {seg.SegmentOrder + 1}] {seg.Text.ReplaceLineEndings(" ").Trim()}");
        }
        return sb.ToString();
    }

    private static IReadOnlyList<AuthoredStorytellingFact> Parse(string envelopeJson)
    {
        try
        {
            using var envelope = JsonDocument.Parse(envelopeJson);
            var parts = envelope.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts");
            var text = string.Concat(parts.EnumerateArray()
                .Where(part => !(part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True))
                .Select(part => part.TryGetProperty("text", out var value) ? value.GetString() : null)).Trim();
            if (text.StartsWith("```", StringComparison.Ordinal))
            {
                var nl = text.IndexOf('\n');
                text = nl < 0 ? string.Empty : text[(nl + 1)..];
                if (text.EndsWith("```", StringComparison.Ordinal)) text = text[..^3].Trim();
            }

            using var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("facts", out var factsEl) || factsEl.ValueKind != JsonValueKind.Array)
                return [];

            var list = new List<AuthoredStorytellingFact>();
            foreach (var item in factsEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var category = item.TryGetProperty("category", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                var title = item.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                var statement = item.TryGetProperty("statement", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
                if (string.IsNullOrWhiteSpace(category) || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(statement))
                    continue;

                var keywords = item.TryGetProperty("keywords", out var k) && k.ValueKind == JsonValueKind.Array
                    ? k.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray()
                    : Array.Empty<string>();
                var segmentIds = item.TryGetProperty("evidenceSegmentIds", out var e) && e.ValueKind == JsonValueKind.Array
                    ? e.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out _)).Select(x => x.GetInt32()).ToArray()
                    : Array.Empty<int>();
                list.Add(new AuthoredStorytellingFact(category, title, statement, keywords, segmentIds));
            }
            return list;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            return [];
        }
    }
}
