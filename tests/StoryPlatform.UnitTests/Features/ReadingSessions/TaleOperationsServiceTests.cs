using System.Text.Json;
using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.DTOs;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.DTOs;
using StoryPlatform.Application.Features.SystemSettings.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

public sealed class TaleOperationsServiceTests
{
    private const int AdminId = 1;
    private readonly InMemoryUnitOfWork _store = new();
    private readonly SystemSettingAdminService _settings;

    public TaleOperationsServiceTests()
    {
        _store.Seed(new UserAccount { Id = AdminId, Role = UserRole.Administrator, Status = AccountStatus.Active, Username = "admin_demo", FullName = "Admin Demo" });
        _settings = new SystemSettingAdminService(_store, new SystemSettingSeeder(_store, new(), new()), new Mock<IAuditLogWriter>().Object);
    }

    private Task<TaleOperationsDto> Get(string? period = null, bool deployed = true) =>
        new TaleOperationsService(_store, new StorytellingConversationOptions { Enabled = deployed }, _settings).GetAsync(period);

    private Task Switch(int value, int version, string reason) =>
        _settings.UpdateAsync(AdminId, SystemSettingKeys.TaleEnabled, new UpdateSystemSettingRequestDto { Value = value, Version = version, Reason = reason });

    private void Log(object payload, double hoursAgo = 1, TelemetryEventType type = TelemetryEventType.StorytellingTurn) =>
        _store.Seed(new TelemetryLog
        {
            ReadingSessionId = 1, EventType = type, OccurredAt = DateTime.UtcNow.AddHours(-hoursAgo),
            EventPayload = payload as string ?? JsonSerializer.Serialize(payload)
        });

    private void Missed(string intent, string? intentSource) => Log(new { intent, intentSource, fallback = true, inputMode = "Voice", latencyMs = 3000 });

    [Fact]
    public async Task State_TellsAdminWhyTaleIsOnOrOff()
    {
        var untouched = await Get();
        Assert.Equal((TaleStates.Running, true, 1, (TaleSwitchChangeDto?)null), (untouched.State, untouched.Enabled, untouched.Version, untouched.LastChange));

        await Switch(0, 1, "Tale đáp sai nhiều");
        var paused = await Get();
        Assert.Equal((TaleStates.PausedByAdmin, false, 2), (paused.State, paused.Enabled, paused.Version));
        Assert.Equal(("Admin Demo", "Tale đáp sai nhiều"), (paused.LastChange!.ChangedByName, paused.LastChange.Reason));

        await Switch(1, 2, "Đã sửa");
        Assert.Equal(TaleStates.Running, (await Get()).State);
        Assert.Equal((TaleStates.NotDeployed, true), ((await Get(deployed: false)).State, (await Get(deployed: false)).Enabled));
    }

    [Fact]
    public async Task Figures_CountTurnsAnswersAndReasons()
    {
        Log(new { intent = "EXPLAIN", intentSource = "grounded_ai", fallback = false, inputMode = "Voice", latencyMs = 5000 });
        Log(new { intent = "REPEAT", intentSource = "keyword", fallback = false, inputMode = "Voice", latencyMs = 1000 });
        Log(new { intent = "REPEAT", fallback = false, inputMode = "Button", latencyMs = 90000 });
        Missed("FUTURE_SPOILER", "keyword");
        Missed("UNKNOWN", "grounded_unheard");
        Missed("UNKNOWN", "grounded_insufficient");
        Missed("UNKNOWN", "grounded_out_of_story");
        foreach (var source in new[] { "grounded_timeout", "grounded_error", "grounded_tts_error", "ai_error", "ai_capped" }) Missed("EXPLAIN", source);
        Missed("EXPLAIN", "grounded_rejected");
        Missed("UNKNOWN", "keyword");
        Missed("UNKNOWN", null);

        var result = await Get();

        Assert.Equal((15, 3), (result.Turns, result.Answered));
        Assert.Equal(3000, result.MedianReplyMs);
        Assert.Equal(
            [(TaleUnansweredReasons.NotReachedYet, 2), (TaleUnansweredReasons.NotInStory, 2), (TaleUnansweredReasons.AiFailed, 5),
                (TaleUnansweredReasons.Rejected, 1), (TaleUnansweredReasons.Other, 2)],
            result.Unanswered.Select(x => (x.Reason, x.Count)));
        Assert.Equal(result.Turns, result.Answered + result.Unanswered.Sum(x => x.Count));
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("24h", 1)]
    [InlineData("7d", 2)]
    [InlineData("30d", 3)]
    public async Task Figures_FollowThePeriod_AndIgnoreOtherEventsAndBrokenRows(string? period, int expected)
    {
        foreach (var hoursAgo in new[] { 23.0, 24 * 6, 24 * 29, 24 * 31 }) Log(new { fallback = false, inputMode = "Voice", latencyMs = 1000 }, hoursAgo);
        Log(new { fallback = false }, type: TelemetryEventType.StorytellingWakeCheck);
        Log("{hỏng");
        Log("[]");

        Assert.Equal(expected, (await Get(period)).Turns);
    }

    [Fact]
    public async Task NoTurns_ReturnsNoMedianInsteadOfZero()
    {
        var result = await Get();
        Assert.Equal((0, 0, (int?)null), (result.Turns, result.Answered, result.MedianReplyMs));
        Assert.Empty(result.Unanswered);
    }

    [Fact]
    public async Task UnknownPeriod_IsRejected() => await Assert.ThrowsAsync<BadRequestException>(() => Get("1y"));

    [Fact]
    public async Task Response_NeverCarriesStoryTextOrTheRawCheckerReason()
    {
        Log(new
        {
            intent = "EXPLAIN", intentSource = "grounded_rejected", fallback = true, inputMode = "Voice", latencyMs = 10,
            verificationOutcome = "Bé Tít nói Sóc Nâu bị ngã", clientEventId = "evt-bi-mat"
        });

        var json = JsonSerializer.Serialize(await Get(), new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

        Assert.DoesNotContain("Sóc Nâu", json);
        Assert.DoesNotContain("evt-bi-mat", json);
        Assert.DoesNotContain("grounded_rejected", json);
    }
}
