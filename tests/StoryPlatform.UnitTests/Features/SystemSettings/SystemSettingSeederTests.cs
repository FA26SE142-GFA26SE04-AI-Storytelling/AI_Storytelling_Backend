using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.SystemSettings;

public sealed class SystemSettingSeederTests
{
    private readonly InMemoryUnitOfWork _store = new();

    private Task<int> SeedAsync(MinorRevisionOptions? minor = null, AiFixOptions? aiFix = null) =>
        new SystemSettingSeeder(_store, minor ?? new(), aiFix ?? new()).SeedAsync(CancellationToken.None);

    private int Value(string key) => _store.Items<SystemSetting>().Single(x => x.Key == key).Value;

    [Fact]
    public async Task FirstRun_AddsEveryKeyAtVersionOne_WithOneHistoryRowEach()
    {
        Assert.Equal(18, await SeedAsync());

        Assert.All(_store.Items<SystemSetting>(), row =>
        {
            Assert.Equal((1, (int?)null), (row.Version, row.UpdatedByUserId));
            Assert.Equal(SystemSettingCatalog.Get(row.Key).Default, row.Value);
            var history = Assert.Single(_store.Items<SystemSettingHistory>(), x => x.SystemSettingId == row.Id);
            Assert.Equal((1, (int?)null, row.Value, (string?)null, (int?)null),
                (history.Version, history.OldValue, history.NewValue, history.Reason, history.ChangedByUserId));
        });
    }

    [Fact]
    public async Task SecondRun_ChangesNothing_AndKeepsAdminValues()
    {
        await SeedAsync();
        _store.Items<SystemSetting>().Single(x => x.Key == SystemSettingKeys.MinorRevisionDeadlineDays).Value = 30;

        Assert.Equal(0, await SeedAsync(new MinorRevisionOptions { DeadlineDays = 7 }));

        Assert.Equal(30, Value(SystemSettingKeys.MinorRevisionDeadlineDays));
        Assert.Equal(18, _store.Items<SystemSettingHistory>().Count);
    }

    [Fact]
    public async Task FirstRun_KeepsTheRunningAppsettingsValues()
    {
        await SeedAsync(new MinorRevisionOptions { DeadlineDays = 10, ReminderDaysBefore = 4 },
            new AiFixOptions { MaxAttemptsPerFinding = 6, MaxImageRegenerationsPerFinding = 3, ExecutionBudgetSeconds = 90 });

        Assert.Equal((10, 4, 6, 3, 90), (Value(SystemSettingKeys.MinorRevisionDeadlineDays), Value(SystemSettingKeys.MinorRevisionReminderDaysBefore),
            Value(SystemSettingKeys.AiFixMaxAttemptsPerFinding), Value(SystemSettingKeys.AiFixMaxImageRegenerationsPerFinding),
            Value(SystemSettingKeys.AiFixExecutionBudgetSeconds)));
    }

    [Fact]
    public async Task FirstRun_ClampsAppsettingsValuesIntoRange()
    {
        await SeedAsync(new MinorRevisionOptions { DeadlineDays = 5, ReminderDaysBefore = 50 }, new AiFixOptions { ExecutionBudgetSeconds = 180 });

        Assert.Equal(4, Value(SystemSettingKeys.MinorRevisionReminderDaysBefore));
        Assert.Equal(120, Value(SystemSettingKeys.AiFixExecutionBudgetSeconds));
    }
}
