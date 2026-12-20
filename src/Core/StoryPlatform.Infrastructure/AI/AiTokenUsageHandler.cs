using System.Globalization;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.AI;

namespace StoryPlatform.Infrastructure.AI;

/// <summary>
/// Đọc số token AI API báo về qua header (kể cả phản hồi lỗi) và ghi vào truyện của <see cref="AiUsageContext"/> (job nền hoặc API bước duyệt);
/// ngoài ngữ cảnh truyện thì ghi dòng không gắn truyện để chi phí AI không bị thiếu.
/// Không bao giờ làm hỏng lời gọi AI: lỗi ghi chỉ log cảnh báo.
/// </summary>
public sealed class AiTokenUsageHandler(IStoryAiTokenRecorder recorder, ILogger<AiTokenUsageHandler> logger) : DelegatingHandler
{
    public const string InputTokensHeader = "X-AI-Input-Tokens";
    public const string OutputTokensHeader = "X-AI-Output-Tokens";
    private const int MaxEndpointLength = 100;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        var context = AiUsageContext.Current;
        var input = ReadTokens(response, InputTokensHeader);
        var output = ReadTokens(response, OutputTokensHeader);
        if (input + output <= 0) return response;

        var endpoint = (request.RequestUri?.AbsolutePath ?? string.Empty).TrimStart('/');
        if (endpoint.Length > MaxEndpointLength) endpoint = endpoint[..MaxEndpointLength];
        try
        {
            await recorder.RecordAsync(context?.StoryId, context?.GenerationJobId, endpoint, (int)response.StatusCode,
                input, output, CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning("AI_TOKEN_RECORD_FAILED StoryId={StoryId} JobId={JobId} ExceptionType={ExceptionType}",
                context?.StoryId, context?.GenerationJobId, exception.GetType().Name);
        }

        return response;
    }

    /// <summary>Header thiếu, hỏng hoặc âm thì coi là 0.</summary>
    private static int ReadTokens(HttpResponseMessage response, string header) =>
        response.Headers.TryGetValues(header, out var values) &&
        int.TryParse(values.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var tokens)
            ? tokens
            : 0;
}
