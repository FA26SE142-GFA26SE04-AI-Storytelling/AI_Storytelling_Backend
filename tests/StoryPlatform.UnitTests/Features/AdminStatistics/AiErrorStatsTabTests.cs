using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Application.Features.AdminStatistics.Services;
using StoryPlatform.Application.Features.BusinessReports.Services;
using StoryPlatform.Application.Features.CreatorStatistics.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.AdminStatistics;

/// <summary>Tab "Lỗi AI": lỗi AI người dùng hay gặp, đọc từ các bản ghi có sẵn.</summary>
public class AiErrorStatsTabTests
{
    private static readonly DateTime Day = new(2026, 11, 26, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime At = Day.AddHours(10);
    private readonly InMemoryUnitOfWork _store = new();
    private int _nextId = 1;

    [Fact]
    public async Task EmptyPeriod_AllZero_FixedRows()
    {
        var result = await GetStats();

        Assert.Equal(["affectedStories", "affectedUsers", "systemErrors", "totalErrors"],
            result.Summary.Keys.OrderBy(key => key, StringComparer.Ordinal));
        Assert.All(result.Summary.Values, metric => Assert.Equal(0m, metric.Value));
        Assert.Equal(["system", "user", "unknown"], result.BySource.Select(row => row.Key));
        Assert.Equal(["idea", "outline", "content", "learning", "media", "assistance", "safetyCheck"],
            result.ByStep.Select(row => row.Key));
        Assert.Empty(result.Rows);
        Assert.Equal(["affectedUsers", "totalErrors"],
            Assert.Single(result.Series).Values.Keys.OrderBy(key => key, StringComparer.Ordinal));
    }

    [Fact]
    public async Task EverySource_IsCountedWithItsStepUserAndTime()
    {
        AddStory(1, author: 10);
        Request(1, GenerationInputStatus.InputCheckFailed, "INPUT_CHECK_TIMEOUT", user: 11, at: At);
        Job(1, GenerationJobOperation.GenerateContent, "AI_TIMEOUT", at: At.AddHours(1));
        Step(1, "Failed", "AI_TIMEOUT", owner: 12, at: At.AddHours(2));
        Expansion(1, "Failed", "AI_SERVICE_UNAVAILABLE", owner: 13, at: At.AddHours(3));

        var result = await GetStats();

        Assert.Equal(4m, result.Summary["totalErrors"].Value);
        Assert.Equal(4m, result.Summary["affectedUsers"].Value);
        Assert.Equal(1m, result.Summary["affectedStories"].Value);
        Assert.Equal([("idea", 1m), ("content", 1m), ("assistance", 2m)],
            result.ByStep.Where(row => row.Value > 0).Select(row => (row.Key, row.Value)));
        Assert.Equal(At.AddHours(3), result.Rows.Single(row => row.Category == "providerUnavailable").LastAt);
        Assert.Equal(At, result.Rows.Single(row => row.Step == "idea").LastAt);
    }

    [Fact]
    public async Task OnlyFinalFailuresCount()
    {
        AddStory(1);
        Request(1, GenerationInputStatus.InputAccepted, "INPUT_ALLOWED");
        Job(1, GenerationJobOperation.GenerateTts, "GEMINI_TTS_HTTP_429", status: GenerationJobStatus.Pending);
        Step(1, "Succeeded", null);
        Step(1, "Cancelled", "AI_OPERATION_CANCELLED");
        Step(1, "Interrupted", "AI_OPERATION_INTERRUPTED");
        Expansion(1, "Open", "AI_OPERATION_CANCELLED");

        var row = Assert.Single((await GetStats()).Rows);

        Assert.Equal(("assistance", "interrupted", "system", 1), (row.Step, row.Category, row.Source, row.Count));
    }

    [Fact]
    public async Task IgnoredCodes_AreNotErrors()
    {
        AddStory(1);
        Request(1, GenerationInputStatus.InputCheckFailed, "INPUT_CHECK_CANCELLED");
        foreach (var code in new[] { "STALE_BASE_VERSION", "MANUAL_VERSION_SUPERSEDED", "STORY_ARCHIVED" })
            Job(1, GenerationJobOperation.GenerateOutline, code);

        Assert.Equal(0m, (await GetStats()).Summary["totalErrors"].Value);
    }

    [Fact]
    public async Task ParentJob_IsSkippedWhenAChildFailed()
    {
        AddStory(1);
        var parent = Job(1, GenerationJobOperation.GenerateMediaPackage, "MEDIA_GENERATION_FAILED");
        Job(1, GenerationJobOperation.GenerateIllustration, "GEMINI_IMAGE_HTTP_429", parent: parent.Id);
        Job(1, GenerationJobOperation.GenerateTts, "GEMINI_TTS_HTTP_429", parent: parent.Id);

        var result = await GetStats();

        Assert.Equal(2m, result.Summary["totalErrors"].Value);
        Assert.Equal(1m, result.Summary["affectedStories"].Value);
        var row = Assert.Single(result.Rows);
        Assert.Equal(("media", "providerBusy", 2, 1), (row.Step, row.Category, row.Count, row.Users));
        Assert.Equal(["GEMINI_IMAGE_HTTP_429", "GEMINI_TTS_HTTP_429"], row.Codes.Select(code => code.Code));
    }

    [Fact]
    public async Task ParentJob_StaysSkippedWhenTheChildIsOutsideThePeriodOrFilter()
    {
        AddStory(1);
        var parent = Job(1, GenerationJobOperation.GenerateMediaPackage, "MEDIA_GENERATION_FAILED");
        Job(1, GenerationJobOperation.GenerateIllustration, "GEMINI_IMAGE_HTTP_429", parent: parent.Id, at: Day.AddDays(-1));

        Assert.Equal(0m, (await GetStats()).Summary["totalErrors"].Value);
    }

    [Fact]
    public async Task ParentJob_CountsWhenNoChildReallyFailed()
    {
        AddStory(1);
        Job(1, GenerationJobOperation.GenerateMediaPackage, "MEDIA_SERVICE_NOT_CONFIGURED");
        var parent = Job(1, GenerationJobOperation.GenerateMediaPackage, "MEDIA_PROVIDER_TIMEOUT");
        Job(1, GenerationJobOperation.GenerateIllustration, "STALE_MEDIA_RESULT", parent: parent.Id);

        Assert.Equal(2m, (await GetStats()).Summary["totalErrors"].Value);
    }

    [Fact]
    public async Task PackageJob_UsesUpdatedAt_BecauseCompletedAtIsNotWritten()
    {
        AddStory(1);
        _store.Seed(new StoryGenerationJob
        {
            Id = _nextId++, StoryId = 1, ParentStoryPackageId = 5, Operation = GenerationJobOperation.BuildParentPackage,
            Status = GenerationJobStatus.Failed, ErrorCode = "AI_OUTPUT_INVALID", CreatedAt = Day.AddDays(-9),
            CompletedAt = Day.AddDays(-8), UpdatedAt = At
        });

        var row = Assert.Single((await GetStats()).Rows);

        Assert.Equal(("learning", "invalidOutput", At), (row.Step, row.Category, row.LastAt));
    }

    [Theory]
    [InlineData(GenerationJobOperation.GenerateOutline, "AI_TIMEOUT", GenerationFailureSource.System, "system")]
    [InlineData(GenerationJobOperation.GenerateContent, "CONTENT_SAFETY_BLOCKED", GenerationFailureSource.User, "user")]
    [InlineData(GenerationJobOperation.GenerateOutline, "AI_TIMEOUT", null, "unknown")]
    [InlineData(GenerationJobOperation.GenerateContent, "AI_TIMEOUT", null, "unknown")]
    [InlineData(GenerationJobOperation.GrayZoneCheck, "GRAY_ZONE_BLOCKED", null, "unknown")]
    [InlineData(GenerationJobOperation.BuildParentPackage, "CHILD_CONTEXT_CHANGED", null, "user")]
    [InlineData(GenerationJobOperation.GenerateQuiz, "QUIZ_VALIDATION_FAILED", null, "system")]
    public async Task JobSource(GenerationJobOperation operation, string code, GenerationFailureSource? stored, string expected)
    {
        AddStory(1);
        Job(1, operation, code, source: stored);

        var result = await GetStats();

        Assert.Equal(expected, Assert.Single(result.Rows).Source);
        Assert.Equal(expected == "system" ? 1m : 0m, result.Summary["systemErrors"].Value);
        Assert.Equal(1m, result.BySource.Single(row => row.Key == expected).Value);
    }

    [Fact]
    public async Task IdeaSource_CheckFailedIsSystem()
    {
        AddStory(1);
        Request(1, GenerationInputStatus.InputCheckFailed, "INPUT_GUARDRAIL_UNAVAILABLE");

        Assert.Equal([("providerUnavailable", "system")],
            (await GetStats()).Rows.Select(row => (row.Category, row.Source)));
    }

    [Fact]
    public async Task BlockedInput_IsNotAnError_ButBlockedOutputIs()
    {
        AddStory(1);
        Request(1, GenerationInputStatus.InputBlocked, "BLOCKED_TERM");
        Request(1, GenerationInputStatus.InputBlocked, "BLOCKED_TERM", at: Day.AddDays(-1));
        Request(1, GenerationInputStatus.InputCheckFailed, "INPUT_GUARDRAIL_UNAVAILABLE");
        Job(1, GenerationJobOperation.GenerateContent, "CONTENT_SAFETY_BLOCKED", source: GenerationFailureSource.User);
        Job(1, GenerationJobOperation.GrayZoneCheck, "GRAY_ZONE_BLOCKED");

        var result = await GetStats(compare: true);

        Assert.Equal((3m, 0m), (result.Summary["totalErrors"].Value, result.Summary["totalErrors"].Previous));
        Assert.Equal(3m, Assert.Single(result.Series).Values["totalErrors"]);
        Assert.Equal(3m, result.BySource.Sum(row => row.Value));
        Assert.Equal(3m, result.ByStep.Sum(row => row.Value));
        Assert.Equal([("content", "blockedContent"), ("idea", "providerUnavailable"), ("safetyCheck", "blockedContent")],
            result.Rows.Select(row => (row.Step, row.Category)).OrderBy(row => row.Step, StringComparer.Ordinal));
    }

    [Fact]
    public async Task Users_AreDistinctInTotal_NotSummedOverRows()
    {
        AddStory(1, author: 10);
        AddStory(2, author: 10);
        Job(1, GenerationJobOperation.GenerateQuiz, "AI_TIMEOUT");
        Job(2, GenerationJobOperation.GenerateQuiz, "AI_TIMEOUT");
        Job(2, GenerationJobOperation.GenerateTts, "AI_TIMEOUT");

        var result = await GetStats();

        Assert.Equal(1m, result.Summary["affectedUsers"].Value);
        Assert.Equal(2m, result.Summary["affectedStories"].Value);
        Assert.Equal([("learning", 2, 1, 2), ("media", 1, 1, 1)],
            result.Rows.Select(row => (row.Step, row.Count, row.Users, row.Stories)));
        Assert.Equal(1m, Assert.Single(result.Series).Values["affectedUsers"]);
    }

    [Fact]
    public async Task Filters_ApplyToEveryNumber()
    {
        AddStory(1, author: 10);
        AddStory(2, author: 20, scope: StoryScope.Creator);
        Job(1, GenerationJobOperation.GenerateQuiz, "AI_TIMEOUT");
        Job(2, GenerationJobOperation.GenerateTts, "AI_TIMEOUT");
        Job(2, GenerationJobOperation.GenerateContent, "CONTENT_SAFETY_BLOCKED", source: GenerationFailureSource.User);
        Job(99, GenerationJobOperation.GenerateQuiz, "AI_TIMEOUT", user: 30); // Truyện không còn.

        Assert.Equal(4m, (await GetStats()).Summary["totalErrors"].Value);
        Assert.Equal(1m, (await GetStats(scopes: [StoryScope.Parent])).Summary["totalErrors"].Value);
        Assert.Equal(2m, (await GetStats(scopes: [StoryScope.Creator])).Summary["totalErrors"].Value);
        Assert.Equal("media", Assert.Single((await GetStats(steps: [AiErrorStep.Media])).Rows).Step);
        var user = await GetStats(sources: [GenerationFailureSource.User]);
        Assert.Equal(1m, user.Summary["totalErrors"].Value);
        Assert.Equal(1m, Assert.Single(user.Series).Values["totalErrors"]);
        Assert.Equal(1m, user.ByStep.Sum(row => row.Value));
    }

    [Fact]
    public async Task PeriodEdges_AndPreviousPeriod()
    {
        AddStory(1);
        Job(1, GenerationJobOperation.GenerateQuiz, "AI_TIMEOUT", at: Day);
        Job(1, GenerationJobOperation.GenerateQuiz, "AI_TIMEOUT", at: Day.AddDays(1));
        Job(1, GenerationJobOperation.GenerateQuiz, "AI_TIMEOUT", at: Day.AddTicks(-1));
        Job(1, GenerationJobOperation.GenerateQuiz, "AI_TIMEOUT", at: Day.AddDays(-1));

        var result = await GetStats(compare: true);

        Assert.Equal((1m, 2m), (result.Summary["totalErrors"].Value, result.Summary["totalErrors"].Previous));
        Assert.Equal(1, Assert.Single(result.Rows).Count);
        Assert.Equal(2m, Assert.Single(result.PreviousSeries!).Values["totalErrors"]);
    }

    [Fact]
    public async Task Codes_TopFive_ByCountThenName_WithoutFreeText()
    {
        AddStory(1);
        foreach (var code in new[] { "F_NEW", "E_NEW", "D_NEW", "C_NEW", "B_NEW", "A_NEW", "F_NEW", "Bé An bị lỗi", "Bé An bị lỗi" })
            Job(1, GenerationJobOperation.GenerateQuiz, code);

        var row = Assert.Single((await GetStats()).Rows);

        Assert.Equal(9, row.Count);
        Assert.Equal([("F_NEW", 2), ("UNKNOWN", 2), ("A_NEW", 1), ("B_NEW", 1), ("C_NEW", 1)],
            row.Codes.Select(code => (code.Code, code.Count)));
    }

    [Fact]
    public async Task Rows_AreSortedByCountThenUsersThenStep()
    {
        AddStory(1, author: 10);
        AddStory(2, author: 20);
        Job(1, GenerationJobOperation.GenerateTts, "AI_TIMEOUT");
        Job(1, GenerationJobOperation.GenerateTts, "AI_TIMEOUT");
        Job(1, GenerationJobOperation.GrayZoneCheck, "AI_TIMEOUT");
        Job(2, GenerationJobOperation.GrayZoneCheck, "AI_TIMEOUT");
        Job(1, GenerationJobOperation.GenerateQuiz, "AI_TIMEOUT");
        Job(1, GenerationJobOperation.GenerateQuiz, "AI_TIMEOUT");

        Assert.Equal(["safetyCheck", "learning", "media"], (await GetStats()).Rows.Select(row => row.Step));
    }

    private Task<AiErrorStatsTabDto> GetStats(bool compare = false, List<StoryScope>? scopes = null,
        List<AiErrorStep>? steps = null, List<GenerationFailureSource>? sources = null) =>
        new AdminStatisticsService(_store, new CreatorStatisticsService(_store, new RevenueStatisticsService(_store)))
            .GetAiErrorsAsync(new AiErrorStatsQuery
            {
                From = Day, To = Day, Compare = compare, Scopes = scopes ?? [], Steps = steps ?? [], Sources = sources ?? []
            });

    private void AddStory(int id, int author = 10, StoryScope scope = StoryScope.Parent) =>
        _store.Seed(new Story { Id = id, AuthorUserId = author, Scope = scope, CreatedAt = Day.AddDays(-5), Source = StorySource.Ai });

    private void Request(int storyId, GenerationInputStatus status, string? reason, int user = 10, DateTime? at = null) =>
        _store.Seed(new StoryGenerationRequest
        {
            Id = _nextId++, StoryId = storyId, SubmittedByUserId = user, Status = status, ReasonCode = reason, GuardrailCheckedAt = at ?? At
        });

    private StoryGenerationJob Job(int storyId, GenerationJobOperation operation, string? code, GenerationFailureSource? source = null,
        GenerationJobStatus status = GenerationJobStatus.Failed, int? parent = null, int? user = null, DateTime? at = null) =>
        _store.Seed(new StoryGenerationJob
        {
            Id = _nextId++, StoryId = storyId, Operation = operation, Status = status, ErrorCode = code, FailureSource = source,
            ParentJobId = parent, RequestedByUserId = user, CompletedAt = at ?? At
        });

    private void Step(int storyId, string status, string? code, int owner = 10, DateTime? at = null)
    {
        var task = _store.Seed(new StoryAssistanceTask { Id = _nextId++, StoryId = storyId, OwnerUserId = owner });
        _store.Seed(new StoryAssistanceStep { Id = _nextId++, TaskId = task.Id, Status = status, ErrorCode = code, CompletedAt = at ?? At });
    }

    private void Expansion(int storyId, string status, string? code, int owner = 10, DateTime? at = null) =>
        _store.Seed(new ParentOutlineExpansion
        {
            Id = _nextId++, StoryId = storyId, OwnerUserId = owner, Status = status, ErrorCode = code,
            CreatedAt = Day.AddDays(-5), UpdatedAt = at ?? At
        });
}
