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
/// Gemini soạn sẵn lời mời, tóm tắt, giải thích, hỏi–đáp và giới thiệu nhân vật cho một cảnh, chỉ dựa trên các cảnh
/// đã kể tới cảnh đó. Kết quả là bản nháp để người tạo duyệt, không bao giờ phát thẳng cho trẻ.
/// Lỗi hoặc trả lời sai dạng thì trả null (dùng câu mẫu); chỉ hủy từ phía gọi mới ném ra.
/// </summary>
public sealed class GeminiStorytellingResponseAuthor : IStorytellingResponseAuthor
{
    private const string Model = "gemini-3.8-flash";
    private const string OperationName = "StorytellingResponses";
    private readonly HttpClient _httpClient;
    private readonly GeminiOptions _gemini;
    private readonly VertexOptions _vertex;
    private readonly ILogger<GeminiStorytellingResponseAuthor> _logger;
    private readonly IMediaOutboundPrivacyGuard _privacyGuard;

    public GeminiStorytellingResponseAuthor(
        HttpClient httpClient,
        IOptions<GeminiOptions> gemini,
        IOptions<VertexOptions> vertex,
        ILogger<GeminiStorytellingResponseAuthor> logger,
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

    public async Task<AuthoredSceneResponses?> AuthorAsync(StorytellingSceneBrief brief, CancellationToken ct = default)
    {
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
            using var response = await _httpClient.SendAsync(message, ct).ConfigureAwait(false);
            var providerRequestId = MediaProviderDiagnostics.ExtractAllowlistedRequestId(response);
            if (!response.IsSuccessStatusCode)
            {
                MediaProviderDiagnostics.LogFailed(
                    _logger, OperationName, provider, Model, elapsed.Elapsed.TotalMilliseconds,
                    (int)response.StatusCode, $"GEMINI_STORYTELLING_RESPONSES_HTTP_{(int)response.StatusCode}",
                    MediaProviderDiagnostics.GetRetryAfterSeconds(response), providerRequestId, nameof(HttpRequestException));
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            MediaProviderDiagnostics.LogCompleted(
                _logger, OperationName, provider, Model, elapsed.Elapsed.TotalMilliseconds, (int)response.StatusCode,
                providerRequestId, Encoding.UTF8.GetByteCount(json), "application/json", MediaProviderDiagnostics.ExtractUsageMetadata(json));
            return Parse(json);
        }
        catch (OperationCanceledException)
        {
            MediaProviderDiagnostics.LogCancelled(
                _logger, OperationName, provider, Model, elapsed.Elapsed.TotalMilliseconds, ct.IsCancellationRequested);
            if (ct.IsCancellationRequested) throw;
            return null;
        }
        catch (Exception exception)
        {
            MediaProviderDiagnostics.LogFailed(
                _logger, OperationName, provider, Model, elapsed.Elapsed.TotalMilliseconds,
                null, "GEMINI_STORYTELLING_RESPONSES_UNAVAILABLE", null, null, exception.GetType().Name);
            return null;
        }
    }

    private static string BuildPrompt(StorytellingSceneBrief brief)
    {
        var builder = new StringBuilder()
            .AppendLine("Bạn là người kể chuyện cho trẻ 3–8 tuổi. Hãy soạn sẵn các câu người kể sẽ nói ở CURRENT SCENE.")
            .AppendLine("Chỉ dùng thông tin có trong PRIOR SCENES và CURRENT SCENE. Không thêm tình tiết, không nhắc điều chưa xảy ra,")
            .AppendLine("không đoán phần sau của truyện. Mỗi câu tối đa 25 từ, tiếng Việt, ấm áp, dễ hiểu; câu trả lời không hỏi ngược lại trẻ.")
            .AppendLine(brief.HasProactiveCue
                ? "- invite: một câu mời trẻ nói cảm nghĩ, chỉ dựa vào PRIOR SCENES và INVITE CONTEXT (phần trẻ đã nghe lúc mời), không nhắc phần sau."
                : "- invite: null.")
            .AppendLine("- recap: tóm tắt CURRENT SCENE trong 1–2 câu.")
            .AppendLine("- explain: giải thích điều quan trọng nhất ở CURRENT SCENE cho trẻ hiểu.")
            .AppendLine("- questions: 6–8 câu KHÁC NHAU trẻ có thể hỏi về CURRENT SCENE, trải đều các loại có trong cảnh: ai, ở đâu, khi nào, màu gì,")
            .AppendLine("  trông thế nào, có mấy, làm gì, vì sao, cảm thấy thế nào, chuyện gì vừa xảy ra. Cảnh không nói tới loại nào thì bỏ, không đoán.")
            .AppendLine("  Mỗi câu 3–5 cách hỏi tự nhiên của trẻ, cách nào cũng nêu rõ tên nhân vật hoặc đồ vật, kèm câu trả lời ngắn.")
            .AppendLine("  Không thêm lời gọi hay từ đệm vào cách hỏi (\"cô ơi\", \"bác ơi\", \"thế cô\", \"vậy ạ\").")
            .AppendLine("- newCharacters: chỉ nhân vật xuất hiện LẦN ĐẦU ở CURRENT SCENE (không có trong PRIOR SCENES), tên viết đúng như")
            .AppendLine("  trong truyện, aliases là cách gọi khác có trong truyện, intro là một câu giới thiệu nhân vật.")
            .AppendLine("Return ONLY a JSON object {\"invite\":string|null,\"recap\":string,\"explain\":string," +
                        "\"questions\":[{\"phrasings\":[string],\"answer\":string}]," +
                        "\"newCharacters\":[{\"name\":string,\"aliases\":[string],\"intro\":string}]}")
            .AppendLine("PRIOR SCENES:");
        foreach (var prior in brief.PriorScenesText)
            builder.AppendLine(prior.ReplaceLineEndings(" ").Trim());
        if (brief.PriorScenesText.Count == 0) builder.AppendLine("(không có)");
        builder.AppendLine("INVITE CONTEXT:")
            .AppendLine(string.IsNullOrWhiteSpace(brief.SceneTextBeforeInvite)
                ? "(không có)"
                : brief.SceneTextBeforeInvite.ReplaceLineEndings(" ").Trim());
        if (brief.ExistingQuestions is { Count: > 0 } existing)
        {
            builder.AppendLine("EXISTING QUESTIONS (đã có, hãy soạn câu hỏi về điều khác):");
            foreach (var question in existing) builder.AppendLine(question.ReplaceLineEndings(" ").Trim());
        }

        return builder.AppendLine("CURRENT SCENE:").Append(brief.SceneText.Trim()).ToString();
    }

    private static AuthoredSceneResponses? Parse(string envelopeJson)
    {
        try
        {
            using var envelope = JsonDocument.Parse(envelopeJson);
            var parts = envelope.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts");
            var answerPart = parts.EnumerateArray().First(part =>
                part.TryGetProperty("text", out _)
                && !(part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True));
            var answer = (answerPart.GetProperty("text").GetString() ?? "").Trim();
            if (answer.StartsWith("```", StringComparison.Ordinal))
            {
                var firstNewline = answer.IndexOf('\n');
                answer = firstNewline < 0 ? "" : answer[(firstNewline + 1)..];
                if (answer.EndsWith("```", StringComparison.Ordinal)) answer = answer[..^3].Trim();
            }

            using var result = JsonDocument.Parse(answer);
            var root = result.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!TryText(root, "invite", out var invite) || !TryText(root, "recap", out var recap)
                || !TryText(root, "explain", out var explain))
                return null;
            if (!TryArray(root, "questions", out var questionElements)
                || !TryArray(root, "newCharacters", out var characterElements))
                return null;

            var questions = new List<AuthoredQuestion>();
            foreach (var element in questionElements)
            {
                if (element.ValueKind != JsonValueKind.Object
                    || !TryText(element, "answer", out var questionAnswer)
                    || !TryStrings(element, "phrasings", out var phrasings))
                    return null;
                if (questionAnswer is not null) questions.Add(new AuthoredQuestion(phrasings, questionAnswer));
            }

            var characters = new List<AuthoredCharacter>();
            foreach (var element in characterElements)
            {
                if (element.ValueKind != JsonValueKind.Object
                    || !TryText(element, "name", out var name)
                    || !TryText(element, "intro", out var intro)
                    || !TryStrings(element, "aliases", out var aliases))
                    return null;
                if (name is not null && intro is not null) characters.Add(new AuthoredCharacter(name, aliases, intro));
            }

            return new AuthoredSceneResponses(invite, recap, explain, questions, characters);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>Trường vắng hoặc null là hợp lệ; sai kiểu thì cả kết quả bị loại.</summary>
    private static bool TryText(JsonElement root, string name, out string? value)
    {
        value = null;
        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null) return true;
        if (element.ValueKind != JsonValueKind.String) return false;
        value = element.GetString();
        return true;
    }

    private static bool TryArray(JsonElement root, string name, out JsonElement[] items)
    {
        items = [];
        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null) return true;
        if (element.ValueKind != JsonValueKind.Array) return false;
        items = element.EnumerateArray().ToArray();
        return true;
    }

    private static bool TryStrings(JsonElement root, string name, out IReadOnlyList<string> values)
    {
        values = [];
        if (!TryArray(root, name, out var items)) return false;
        values = items.Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray();
        return true;
    }
}
