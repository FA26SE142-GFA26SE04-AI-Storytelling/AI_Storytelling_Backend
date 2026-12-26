using System.Text.Json;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ReadingSessions.DTOs;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

public sealed class TaleOperationsService(
    IUnitOfWork unitOfWork, StorytellingConversationOptions options, ISystemSettingAdminService settings, TimeProvider? clock = null)
    : ITaleOperationsService
{
    private const string DefaultPeriod = "24h";
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<TaleOperationsDto> GetAsync(string? period, CancellationToken cancellationToken = default)
    {
        var chosen = string.IsNullOrWhiteSpace(period) ? DefaultPeriod : period.Trim();
        var since = _clock.GetUtcNow().UtcDateTime - WindowOf(chosen);

        // Dòng lịch sử mới nhất chính là giá trị đang dùng, kèm phiên bản, người đổi và lý do.
        var current = (await settings.GetHistoryAsync(SystemSettingKeys.TaleEnabled, 1, 1, cancellationToken)).Items[0];
        var enabled = current.NewValue != 0;

        var logs = await unitOfWork.Repository<TelemetryLog>().FindAsync(
            x => x.EventType == TelemetryEventType.StorytellingTurn && x.OccurredAt >= since && !x.IsDeleted,
            cancellationToken: cancellationToken);
        var turns = logs.Select(x => Read(x.EventPayload)).OfType<Turn>().ToArray();
        var counts = turns.Where(x => x.Unanswered is not null).CountBy(x => x.Unanswered!).ToDictionary();

        return new TaleOperationsDto(
            !options.Enabled ? TaleStates.NotDeployed : enabled ? TaleStates.Running : TaleStates.PausedByAdmin,
            enabled, current.Version,
            current.OldValue is null ? null : new TaleSwitchChangeDto(current.ChangedByName, current.ChangedAt, current.Reason),
            chosen, turns.Length, turns.Count(x => x.Unanswered is null),
            Median(turns.Select(x => x.VoiceReplyMs).OfType<int>()),
            TaleUnansweredReasons.All.Where(counts.ContainsKey).Select(reason => new TaleUnansweredDto(reason, counts[reason])).ToArray());
    }

    private static TimeSpan WindowOf(string period) => period switch
    {
        "24h" => TimeSpan.FromHours(24),
        "7d" => TimeSpan.FromDays(7),
        "30d" => TimeSpan.FromDays(30),
        _ => throw new BadRequestException("Khoảng thời gian chỉ nhận 24h, 7d hoặc 30d.")
    };

    /// <param name="Unanswered">Null khi Tale đáp được.</param>
    /// <param name="VoiceReplyMs">Chỉ có ở lượt nói; lượt bấm nút không qua nhận giọng nên nhanh hơn hẳn, tính chung sẽ lệch.</param>
    private sealed record Turn(string? Unanswered, int? VoiceReplyMs);

    private static Turn? Read(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload)) return null;
        try
        {
            using var json = JsonDocument.Parse(payload);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var fallback = root.TryGetProperty("fallback", out var value) && value.ValueKind == JsonValueKind.True;
            int? latency = Text(root, "inputMode") == ChildStorytellingService.VoiceInputMode
                           && root.TryGetProperty("latencyMs", out var ms) && ms.TryGetInt32(out var parsed) ? parsed : null;
            return new Turn(fallback ? ReasonOf(Text(root, "intent"), Text(root, "intentSource")) : null, latency);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string ReasonOf(string? intent, string? source) =>
        intent == StorytellingIntents.FutureSpoiler ? TaleUnansweredReasons.NotReachedYet
        : source switch
        {
            "grounded_unheard" => TaleUnansweredReasons.NotReachedYet,
            "grounded_insufficient" or "grounded_out_of_story" => TaleUnansweredReasons.NotInStory,
            "grounded_timeout" or "grounded_error" or "grounded_tts_error" or "ai_error" or "ai_capped" => TaleUnansweredReasons.AiFailed,
            "grounded_rejected" => TaleUnansweredReasons.Rejected,
            _ => TaleUnansweredReasons.Other
        };

    private static int? Median(IEnumerable<int> values)
    {
        var sorted = values.Order().ToArray();
        if (sorted.Length == 0) return null;
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (int)(((long)sorted[middle - 1] + sorted[middle]) / 2);
    }
}
