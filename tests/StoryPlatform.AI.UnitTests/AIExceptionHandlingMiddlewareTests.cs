using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using StoryPlatform.AI.Api.Middleware;
using Xunit;

namespace StoryPlatform.AI.UnitTests;

public sealed class AIExceptionHandlingMiddlewareTests
{
    [Fact]
    public async Task AbortedRequestWithTokens_LogsUndeliveredTotals()
    {
        // Core thôi chờ: header không về được Core, AI API ghi lại tổng token để đối soát. Không ghi nội dung.
        using var aborted = new CancellationTokenSource();
        var context = new DefaultHttpContext { RequestAborted = aborted.Token, TraceIdentifier = "aborted-trace" };
        context.Request.Path = "/api/ai/outline";
        context.Request.QueryString = new QueryString("?secret=private-query");
        context.Response.Body = new MemoryStream();
        var logger = new RecordingLogger<AIExceptionHandlingMiddleware>();

        await new AIExceptionHandlingMiddleware(_ =>
        {
            StoryPlatform.AI.Application.Abstractions.LLM.LlmTokenUsage.Add(1200, 340);
            aborted.Cancel();
            throw new OperationCanceledException(aborted.Token);
        }, logger).InvokeAsync(context);

        var entry = Assert.Single(logger.Entries, x => x.Message.Contains("AI_TOKENS_UNDELIVERED"));
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("/api/ai/outline", entry.Message);
        Assert.Contains("1200", entry.Message);
        Assert.Contains("340", entry.Message);
        Assert.DoesNotContain("private-query", entry.Message);
    }

    [Fact]
    public async Task RejectedOutline_TellsTheCallerWhyButLogsOnlyTheReasonCode()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var logger = new RecordingLogger<AIExceptionHandlingMiddleware>();

        await new AIExceptionHandlingMiddleware(
            _ => throw new StoryPlatform.AI.Application.OutlineGeneration.OutlineRejectedException("OUTLINE_RELATION_NOT_MET", "Private child story"),
            logger).InvokeAsync(context);

        Assert.Equal(422, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        Assert.Contains("Private child story", await new StreamReader(context.Response.Body).ReadToEndAsync());
        var entry = Assert.Single(logger.Entries);
        Assert.Contains("OUTLINE_RELATION_NOT_MET", entry.Message);
        Assert.DoesNotContain("Private child story", entry.Message);
        Assert.Empty(logger.Exceptions);
    }

    [Fact]
    public async Task AbortedRequestWithoutTokens_DoesNotLogUndelivered()
    {
        using var aborted = new CancellationTokenSource();
        var context = new DefaultHttpContext { RequestAborted = aborted.Token };
        context.Request.Path = "/api/ai/outline";
        context.Response.Body = new MemoryStream();
        var logger = new RecordingLogger<AIExceptionHandlingMiddleware>();

        await new AIExceptionHandlingMiddleware(_ =>
        {
            aborted.Cancel();
            throw new OperationCanceledException(aborted.Token);
        }, logger).InvokeAsync(context);

        Assert.DoesNotContain(logger.Entries, x => x.Message.Contains("AI_TOKENS_UNDELIVERED"));
    }

    [Fact]
    public async Task Quiz_validation_includes_item_index_without_exposing_the_question()
    {
        var context = new DefaultHttpContext(); context.Response.Body = new MemoryStream();
        var error = new JsonException("QUIZ_HINT_REQUIRED"); error.Data["LearningItemIndex"] = 3;
        var logger = new RecordingLogger<AIExceptionHandlingMiddleware>();
        await new AIExceptionHandlingMiddleware(_ => throw error, logger).InvokeAsync(context);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal(502, context.Response.StatusCode);
        Assert.Equal("QUIZ_HINT_REQUIRED", body.RootElement.GetProperty("validationCode").GetString());
        Assert.Equal(3, body.RootElement.GetProperty("itemIndex").GetInt32());
        Assert.Contains(logger.Entries, x => x.Message.Contains("ItemIndex=3"));
    }

    [Theory]
    [InlineData("QUIZ_OPTIONS_INVALID", "QUIZ_OPTIONS_INVALID")]
    [InlineData("LEARNING_EVIDENCE_NOT_IN_STORY", "LEARNING_EVIDENCE_NOT_IN_STORY")]
    [InlineData("private story text and token", "LEARNING_JSON_INVALID")]
    public async Task Output_validation_reports_safe_code_and_trace_without_logging_payload(string message, string expectedCode)
    {
        var context = new DefaultHttpContext { TraceIdentifier = "validation-trace" };
        context.Response.Body = new MemoryStream();
        var logger = new RecordingLogger<AIExceptionHandlingMiddleware>();
        await new AIExceptionHandlingMiddleware(_ => throw new JsonException(message), logger).InvokeAsync(context);
        Assert.Equal(502, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal("AI_OUTPUT_INVALID", body.RootElement.GetProperty("errorCode").GetString());
        Assert.Equal(expectedCode, body.RootElement.GetProperty("validationCode").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("traceId").GetString()));
        Assert.Contains(logger.Entries, x => x.Level == LogLevel.Warning && x.Message.Contains(expectedCode));
        Assert.DoesNotContain(logger.Entries, x => x.Message.Contains("private story"));
        Assert.DoesNotContain("private story", body.RootElement.GetRawText());
    }

    [Theory]
    [InlineData(400, 400, "AI_PROVIDER_CONFIGURATION_REJECTED")]
    [InlineData(403, 400, "AI_PROVIDER_CONFIGURATION_REJECTED")]
    [InlineData(429, 429, "AI_PROVIDER_429")]
    [InlineData(500, 502, "AI_PROVIDER_FAILED")]
    public async Task Provider_errors_keep_retryable_and_permanent_failures_distinct(int upstream, int expected, string code)
    {
        var context = new DefaultHttpContext(); context.Response.Body = new MemoryStream();
        await new AIExceptionHandlingMiddleware(_ => throw new HttpRequestException("private provider body", null, (System.Net.HttpStatusCode)upstream),
            new RecordingLogger<AIExceptionHandlingMiddleware>()).InvokeAsync(context);
        Assert.Equal(expected, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal(code, body.RootElement.GetProperty("errorCode").GetString());
        Assert.DoesNotContain("private provider body", body.RootElement.GetRawText());
    }

    [Fact]
    public async Task Provider_backoff_is_forwarded_as_retry_after_header()
    {
        var context = new DefaultHttpContext(); context.Response.Body = new MemoryStream();
        var error = new HttpRequestException("Sensitive AI provider failed.", null, System.Net.HttpStatusCode.TooManyRequests);
        error.Data["RetryAfterSeconds"] = 21.4;
        await new AIExceptionHandlingMiddleware(_ => throw error, new RecordingLogger<AIExceptionHandlingMiddleware>()).InvokeAsync(context);
        Assert.Equal(429, context.Response.StatusCode);
        Assert.Equal("22", context.Response.Headers.RetryAfter.ToString());
    }

    [Fact]
    public async Task Missing_provider_backoff_leaves_retry_after_unset()
    {
        var context = new DefaultHttpContext(); context.Response.Body = new MemoryStream();
        await new AIExceptionHandlingMiddleware(_ => throw new HttpRequestException("Sensitive AI provider failed.", null, System.Net.HttpStatusCode.TooManyRequests),
            new RecordingLogger<AIExceptionHandlingMiddleware>()).InvokeAsync(context);
        Assert.Equal(429, context.Response.StatusCode);
        Assert.True(string.IsNullOrEmpty(context.Response.Headers.RetryAfter.ToString()));
    }

    [Fact]
    public async Task DisconnectedCallerDoesNotReceiveResponseOrUnhandledError()
    {
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        var context = new DefaultHttpContext { RequestAborted = cancelled.Token };
        context.Response.Body = new MemoryStream();
        var logger = new RecordingLogger<AIExceptionHandlingMiddleware>();
        await new AIExceptionHandlingMiddleware(_ => throw new TaskCanceledException(), logger).InvokeAsync(context);
        Assert.Equal(0, context.Response.Body.Length);
        Assert.DoesNotContain(logger.Entries, x => x.Level == LogLevel.Error);
        Assert.Contains(logger.Entries, x => x.Message.Contains("aborted by caller"));
    }

    [Theory]
    [InlineData("provider-cancel", 503, "AI_SERVICE_UNAVAILABLE")]
    [InlineData("timeout", 504, "AI_TIMEOUT")]
    [InlineData("unexpected", 500, null)]
    public async Task ConnectedCallerReceivesClassifiedError(string kind, int status, string? code)
    {
        var context = new DefaultHttpContext(); context.Response.Body = new MemoryStream();
        var logger = new RecordingLogger<AIExceptionHandlingMiddleware>();
        Exception exception = kind switch { "provider-cancel" => new TaskCanceledException("private data"), "timeout" => new TimeoutException("private data"), _ => new Exception("unexpected") };
        await new AIExceptionHandlingMiddleware(_ => throw exception, logger).InvokeAsync(context);
        Assert.Equal(status, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal(code, body.RootElement.GetProperty("errorCode").GetString());
        Assert.DoesNotContain("private data", body.RootElement.GetRawText());
        if (kind != "unexpected") Assert.DoesNotContain(logger.Entries, x => x.Level == LogLevel.Error);
        else Assert.Contains(logger.Entries, x => x.Level == LogLevel.Error);
    }

    [Fact]
    public async Task TruncatedOutputIsReportedAsItsOwnCodeRatherThanAJsonFailure()
    {
        var context = new DefaultHttpContext(); context.Response.Body = new MemoryStream();
        var logger = new RecordingLogger<AIExceptionHandlingMiddleware>();
        await new AIExceptionHandlingMiddleware(_ => throw new StoryPlatform.AI.Domain.Generation.LlmOutputTruncatedException(
            "secret prompt"), logger).InvokeAsync(context);
        Assert.Equal(502, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        // The operator needs to see capacity, not a JSON bug: retrying truncation just re-burns quota.
        Assert.Equal("AI_OUTPUT_TRUNCATED", body.RootElement.GetProperty("errorCode").GetString());
        Assert.DoesNotContain("secret prompt", body.RootElement.GetRawText());
        Assert.Contains(logger.Entries, x => x.Level == LogLevel.Error && x.Message.Contains("output token limit"));
    }

    [Fact]
    public async Task DisconnectDuringProviderFailureDoesNotWriteResponse()
    {
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        var context = new DefaultHttpContext { RequestAborted = cancelled.Token }; context.Response.Body = new MemoryStream();
        await new AIExceptionHandlingMiddleware(_ => throw new HttpRequestException(), new RecordingLogger<AIExceptionHandlingMiddleware>()).InvokeAsync(context);
        Assert.Equal(0, context.Response.Body.Length);
    }

    [Fact]
    public async Task WritesTokenHeaders_OnSuccess()
    {
        var (context, starting) = TokenContext("/api/ai/outline");
        await new AIExceptionHandlingMiddleware(async http =>
        {
            StoryPlatform.AI.Application.Abstractions.LLM.LlmTokenUsage.Add(1000, 250);
            StoryPlatform.AI.Application.Abstractions.LLM.LlmTokenUsage.Add(200, 50);
            await http.Response.WriteAsync("{}");
        }, new RecordingLogger<AIExceptionHandlingMiddleware>()).InvokeAsync(context);
        await starting.FireAsync();

        Assert.Equal(200, context.Response.StatusCode);
        Assert.Equal("1200", context.Response.Headers["X-AI-Input-Tokens"].ToString());
        Assert.Equal("300", context.Response.Headers["X-AI-Output-Tokens"].ToString());
    }

    [Fact]
    public async Task WritesTokenHeaders_OnUnhandledError()
    {
        var (context, starting) = TokenContext("/api/ai/story-content/content");
        await new AIExceptionHandlingMiddleware(_ =>
        {
            StoryPlatform.AI.Application.Abstractions.LLM.LlmTokenUsage.Add(1200, 300);
            throw new Exception("boom");
        }, new RecordingLogger<AIExceptionHandlingMiddleware>()).InvokeAsync(context);
        await starting.FireAsync();

        Assert.Equal(500, context.Response.StatusCode);
        Assert.Equal("1200", context.Response.Headers["X-AI-Input-Tokens"].ToString());
        Assert.Equal("300", context.Response.Headers["X-AI-Output-Tokens"].ToString());
    }

    [Fact]
    public async Task WritesZeroTokenHeaders_WhenNoModelCallHappened()
    {
        var (context, starting) = TokenContext("/api/ai/outline");
        await new AIExceptionHandlingMiddleware(_ => throw new TimeoutException(),
            new RecordingLogger<AIExceptionHandlingMiddleware>()).InvokeAsync(context);
        await starting.FireAsync();

        Assert.Equal(504, context.Response.StatusCode);
        Assert.Equal("0", context.Response.Headers["X-AI-Input-Tokens"].ToString());
        Assert.Equal("0", context.Response.Headers["X-AI-Output-Tokens"].ToString());
    }

    [Fact]
    public async Task OmitsTokenHeaders_OutsideAiRoutes()
    {
        var (context, starting) = TokenContext("/health");
        await new AIExceptionHandlingMiddleware(http => http.Response.WriteAsync("ok"),
            new RecordingLogger<AIExceptionHandlingMiddleware>()).InvokeAsync(context);
        await starting.FireAsync();

        Assert.False(context.Response.Headers.ContainsKey("X-AI-Input-Tokens"));
        Assert.False(context.Response.Headers.ContainsKey("X-AI-Output-Tokens"));
    }

    private static (DefaultHttpContext Context, StartingResponseFeature Starting) TokenContext(string path)
    {
        var context = new DefaultHttpContext();
        var starting = new StartingResponseFeature();
        context.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpResponseFeature>(starting);
        context.Response.Body = new MemoryStream();
        context.Request.Path = path;
        return (context, starting);
    }
}

/// <summary>Records OnStarting callbacks so a test can run them the way the server does before the first flush.</summary>
internal sealed class StartingResponseFeature : Microsoft.AspNetCore.Http.Features.HttpResponseFeature
{
    private readonly List<(Func<object, Task> Callback, object State)> _callbacks = [];
    public override void OnStarting(Func<object, Task> callback, object state) => _callbacks.Add((callback, state));

    public async Task FireAsync()
    {
        // The server runs OnStarting callbacks in reverse registration order.
        for (var index = _callbacks.Count - 1; index >= 0; index--)
            await _callbacks[index].Callback(_callbacks[index].State);
    }
}

internal sealed class RecordingLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, string Message)> Entries { get; } = [];
    public List<Exception> Exceptions { get; } = [];
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel level) => true;
    public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> formatter)
    {
        Entries.Add((level, formatter(state, error)));
        if (error is not null) Exceptions.Add(error);
    }
}
