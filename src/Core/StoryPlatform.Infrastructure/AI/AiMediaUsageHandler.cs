using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.AI;

namespace StoryPlatform.Infrastructure.AI;

/// <summary>
/// Đọc số dùng Google báo về trong thân phản hồi và ghi vào truyện của <see cref="AiUsageContext"/>. Đặt trong cùng của chuỗi
/// handler để mỗi lần thử lại đều được ghi. Chỉ đọc số đếm, không giữ prompt hay nội dung; không bao giờ làm hỏng lời gọi.
/// </summary>
public sealed class AiMediaUsageHandler(string operation, IAiMediaUsageRecorder recorder, ILogger<AiMediaUsageHandler> logger)
    : DelegatingHandler
{
    private const int MaxModelLength = 100;
    private const string SpeechToTextModel = "speech-to-text";

    public string Operation { get; } = operation;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        // Đọc bằng mảng byte: HttpContent chỉ giữ một stream, đọc bằng stream sẽ để provider nhận stream đã ở cuối.
        await response.Content.LoadIntoBufferAsync(cancellationToken);
        var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);

        var context = AiUsageContext.Current;
        try
        {
            var usage = Read(body);
            if (usage is { } read)
            {
                await recorder.RecordAsync(new AiMediaUsageEntry(context?.StoryId, context?.GenerationJobId, Operation,
                    ModelOf(request.RequestUri), (int)response.StatusCode, read.Input, read.Text, read.Media, read.Seconds),
                    CancellationToken.None);
            }
            else if (response.IsSuccessStatusCode)
            {
                logger.LogWarning("AI_MEDIA_USAGE_MISSING Operation={Operation} StoryId={StoryId} JobId={JobId}",
                    Operation, context?.StoryId, context?.GenerationJobId);
            }
        }
        catch (Exception exception)
        {
            logger.LogWarning("AI_MEDIA_USAGE_RECORD_FAILED StoryId={StoryId} JobId={JobId} ExceptionType={ExceptionType}",
                context?.StoryId, context?.GenerationJobId, exception.GetType().Name);
        }

        return response;
    }

    /// <summary>null khi phản hồi không có số dùng nào lớn hơn 0.</summary>
    private (int Input, int Text, int Media, int Seconds)? Read(byte[] body)
    {
        if (body.Length == 0) return null;
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (Operation == AiMediaOperations.WordTiming)
            {
                var seconds = BilledSeconds(root);
                return seconds > 0 ? (0, 0, 0, seconds) : null;
            }

            if (Child(root, "usageMetadata") is not { ValueKind: JsonValueKind.Object } usage) return null;
            var input = Number(usage, "promptTokenCount");
            var output = Number(usage, "candidatesTokenCount");
            var media = MediaTokens(usage) ?? (Operation is AiMediaOperations.Image or AiMediaOperations.Speech ? output : 0);
            var text = Math.Max(0, output - media) + Number(usage, "thoughtsTokenCount");
            return input + text + media > 0 ? (input, text, media, 0) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Tổng token ảnh và âm thanh đầu ra; null khi Google không tách theo loại.</summary>
    private static int? MediaTokens(JsonElement usage)
    {
        if (Child(usage, "candidatesTokensDetails") is not { ValueKind: JsonValueKind.Array } details || details.GetArrayLength() == 0)
            return null;
        return details.EnumerateArray()
            .Where(item => Child(item, "modality") is { ValueKind: JsonValueKind.String } modality
                && modality.GetString() is "IMAGE" or "AUDIO")
            .Sum(item => Number(item, "tokenCount"));
    }

    /// <summary>Google trả dạng "12.500s"; tính tiền theo giây, làm tròn lên.</summary>
    private static int BilledSeconds(JsonElement root)
    {
        if (Child(root, "metadata") is not { } metadata
            || Child(metadata, "totalBilledDuration") is not { ValueKind: JsonValueKind.String } duration) return 0;
        return decimal.TryParse(duration.GetString()!.TrimEnd('s'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
            out var seconds) && seconds is > 0 and < int.MaxValue ? (int)Math.Ceiling(seconds) : 0;
    }

    private static JsonElement? Child(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var child) ? child : null;

    private static int Number(JsonElement parent, string name) =>
        Child(parent, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var number) && number > 0 ? number : 0;

    /// <summary>Tên model nằm giữa "/models/" và ":generateContent" trong URL.</summary>
    private string ModelOf(Uri? uri)
    {
        if (Operation == AiMediaOperations.WordTiming) return SpeechToTextModel;
        const string marker = "/models/";
        var path = uri?.AbsolutePath ?? string.Empty;
        var start = path.LastIndexOf(marker, StringComparison.Ordinal);
        var model = start < 0 ? "unknown" : path[(start + marker.Length)..].Split(':')[0];
        return model.Length > MaxModelLength ? model[..MaxModelLength] : model;
    }
}
