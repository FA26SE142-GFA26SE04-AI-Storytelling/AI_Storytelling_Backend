using System.Net;
using StoryPlatform.AI.Application.OutlineGeneration;

namespace StoryPlatform.AI.Api.Middleware;

public sealed class AIExceptionHandlingMiddleware
{
    /// <summary>Exception.Data key carrying the provider-requested backoff in seconds.</summary>
    private const string RetryAfterSecondsDataKey = "RetryAfterSeconds";

    private readonly RequestDelegate _next;
    private readonly ILogger<AIExceptionHandlingMiddleware> _logger;

    public AIExceptionHandlingMiddleware(RequestDelegate next, ILogger<AIExceptionHandlingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    /// <summary>Tổng token mô hình đã tiêu cho request, gửi về Core để trừ vào ngân sách token của truyện.</summary>
    public const string InputTokensHeader = "X-AI-Input-Tokens";
    public const string OutputTokensHeader = "X-AI-Output-Tokens";

    public async Task InvokeAsync(HttpContext context)
    {
        StoryPlatform.AI.Application.Abstractions.LLM.LlmTokenUsageCounter? usage = null;
        if (context.Request.Path.StartsWithSegments("/api/ai", StringComparison.OrdinalIgnoreCase))
        {
            usage = StoryPlatform.AI.Application.Abstractions.LLM.LlmTokenUsage.BeginRequest();
            // Registered before the pipeline runs so both success and error responses carry the totals,
            // including tokens from attempts that were later rejected.
            context.Response.OnStarting(() =>
            {
                context.Response.Headers[InputTokensHeader] = usage.InputTokens.ToString(System.Globalization.CultureInfo.InvariantCulture);
                context.Response.Headers[OutputTokensHeader] = usage.OutputTokens.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return Task.CompletedTask;
            });
        }

        try
        {
            await _next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            _logger.LogInformation("AI request aborted by caller. TraceId={TraceId}", System.Diagnostics.Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier);
            // The caller is gone. Do not write an error response to the aborted connection.
        }
        catch (StoryPlatform.AI.Application.Moderation.GrayZoneAiException exception)
        {
            _logger.LogWarning("Gray zone evaluation failed: {ErrorCode}", exception.Code);
            await WriteErrorAsync(context, (HttpStatusCode)exception.StatusCode, "Gray zone evaluation is unavailable.", exception.Code);
        }
        catch (TimeoutException)
        {
            _logger.LogWarning("AI upstream timed out. TraceId={TraceId}", System.Diagnostics.Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier);
            await WriteErrorAsync(context, HttpStatusCode.GatewayTimeout, "AI generation timed out.", "AI_TIMEOUT");
        }
        catch (OperationCanceledException)
        {
            // An SDK may cancel independently of RequestAborted; that alone does not prove a timeout.
            _logger.LogWarning("AI provider cancelled with caller still connected. TraceId={TraceId}", System.Diagnostics.Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier);
            await WriteErrorAsync(context, HttpStatusCode.ServiceUnavailable, "The AI provider request was cancelled.", "AI_SERVICE_UNAVAILABLE");
        }
        catch (StoryPlatform.AI.Domain.Generation.LlmOutputTruncatedException exception)
        {
            // Not a retryable provider fault: the same request under the same ceiling truncates again.
            _logger.LogError(exception, "AI provider stopped at the configured output token limit. Path={Path} TraceId={TraceId}",
                context.Request.Path.Value, System.Diagnostics.Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier);
            await WriteErrorAsync(context, HttpStatusCode.BadGateway, "AI output exceeded the configured token budget.", "AI_OUTPUT_TRUNCATED");
        }
        catch (StoryPlatform.AI.Application.CreatorAssistance.AssistanceOutputException exception)
        {
            _logger.LogWarning("Creator assistance output rejected: {ErrorCode}", exception.Code);
            await WriteErrorAsync(context, HttpStatusCode.BadGateway, "Creator assistance output could not be accepted.", exception.Code);
        }
        catch (OutlineRejectedException exception)
        {
            // Câu lý do có thể trích truyện của bé: trả cho Core, không ghi vào log.
            _logger.LogWarning("Generated outline rejected. ReasonCode={ReasonCode}", exception.ReasonCode);
            await WriteErrorAsync(context, HttpStatusCode.UnprocessableEntity, exception.Message, exception.ReasonCode);
        }
        catch (ArgumentException exception)
        {
            _logger.LogWarning(exception, "Invalid AI generation request.");
            await WriteErrorAsync(context, HttpStatusCode.BadRequest, exception.Message);
        }
        catch (System.Text.Json.JsonException exception)
        {
            var validationCode = StoryPlatform.Contracts.AI.Models.LearningValidationFeedback.Normalize(exception.Message)
                ?? "LEARNING_JSON_INVALID";
            int? itemIndex = exception.Data["LearningItemIndex"] is int index && index is >= 0 and < 40 ? index : null;
            _logger.LogWarning("AI output rejected. ValidationCode={ValidationCode} ItemIndex={ItemIndex} Path={Path} TraceId={TraceId}",
                validationCode, itemIndex, context.Request.Path.Value, System.Diagnostics.Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier);
            await WriteErrorAsync(context, HttpStatusCode.BadGateway, "Generated learning output failed validation.", "AI_OUTPUT_INVALID", validationCode, itemIndex);
        }
        catch (InvalidOperationException exception)
        {
            _logger.LogError(exception, "AI generation service is not configured or returned invalid output.");
            await WriteErrorAsync(context, HttpStatusCode.ServiceUnavailable, "AI generation is currently unavailable.");
        }
        catch (HttpRequestException exception)
        {
            _logger.LogError(exception, "AI provider request failed.");
            var permanent = exception.StatusCode is not null && (int)exception.StatusCode is >= 400 and < 500
                && exception.StatusCode is not (HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests);
            // Forward the provider's requested backoff so Core can wait instead of retrying into the same window.
            if (exception.Data[RetryAfterSecondsDataKey] is double retryAfterSeconds && retryAfterSeconds > 0)
                context.Response.Headers.RetryAfter = Math.Ceiling(retryAfterSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
            await WriteErrorAsync(context, permanent ? HttpStatusCode.BadRequest : exception.StatusCode == HttpStatusCode.TooManyRequests ? HttpStatusCode.TooManyRequests : HttpStatusCode.BadGateway,
                "The AI provider request failed.", permanent ? "AI_PROVIDER_CONFIGURATION_REJECTED" : exception.StatusCode == HttpStatusCode.TooManyRequests ? "AI_PROVIDER_429" : "AI_PROVIDER_FAILED");
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Unhandled AI service error.");
            await WriteErrorAsync(context, HttpStatusCode.InternalServerError, "An internal AI service error occurred.");
        }
        finally
        {
            // Core đã thôi chờ nên không nhận được header token: ghi lại tổng để đối soát với hoá đơn.
            // Chỉ ghi path, số token và trace id; không ghi body hay query string.
            if (context.RequestAborted.IsCancellationRequested && usage is { } spent && spent.InputTokens + spent.OutputTokens > 0)
                _logger.LogWarning("AI_TOKENS_UNDELIVERED Path={Path} InputTokens={InputTokens} OutputTokens={OutputTokens} TraceId={TraceId}",
                    context.Request.Path.Value, spent.InputTokens, spent.OutputTokens,
                    System.Diagnostics.Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier);
        }
    }

    private static async Task WriteErrorAsync(
        HttpContext context,
        HttpStatusCode statusCode,
        string message,
        string? errorCode = null,
        string? validationCode = null,
        int? itemIndex = null)
    {
        if (context.RequestAborted.IsCancellationRequested || context.Response.HasStarted) return;
        context.Response.StatusCode = (int)statusCode;
        try
        {
            await context.Response.WriteAsJsonAsync(new { errorCode, error = message, validationCode, itemIndex,
                traceId = System.Diagnostics.Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier }, cancellationToken: context.RequestAborted);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
    }
}
