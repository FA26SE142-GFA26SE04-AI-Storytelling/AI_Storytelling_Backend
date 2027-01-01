using System.Reflection;
using Moq;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.SystemSettings;

public sealed class SystemSettingCatalogTests
{
    [Fact]
    public void Catalog_HasTwentyFourUniqueKeys_MatchingTheConstants()
    {
        var constants = typeof(SystemSettingKeys).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => (string)field.GetRawConstantValue()!).OrderBy(key => key, StringComparer.Ordinal);

        Assert.Equal(24, SystemSettingCatalog.All.Count);
        Assert.Equal(constants, SystemSettingCatalog.All.Select(x => x.Key).OrderBy(key => key, StringComparer.Ordinal));
    }

    [Fact]
    public void EveryDefinition_IsComplete_AndDefaultIsInRange()
    {
        Assert.All(SystemSettingCatalog.All, x =>
        {
            Assert.InRange(x.Default, x.Min, x.Max);
            Assert.All(new[] { x.Name, x.Unit, x.Description, x.UsedFor, x.Example }, text => Assert.False(string.IsNullOrWhiteSpace(text)));
            Assert.Contains("{0}", x.Example);
            Assert.NotEmpty(x.AffectedRoles);
            Assert.All(x.AffectedRoles, role => Assert.Contains(role.Code, RoleCodes.All));
            Assert.True(SystemSettingCatalog.GroupLabels.ContainsKey(x.Group));
            Assert.True(x.Min > 0 || x.ZeroExample is not null, x.Key);
        });
    }

    [Theory]
    [InlineData(SystemSettingKeys.ModerationClaimTimeoutHours, 2, 1, 24)]
    [InlineData(SystemSettingKeys.ModerationReviewViewHours, 2, 1, 24)]
    [InlineData(SystemSettingKeys.ModerationResubmissionPriorityHours, 24, 0, 168)]
    [InlineData(SystemSettingKeys.ModerationSlaGrayZoneHours, 24, 1, 720)]
    [InlineData(SystemSettingKeys.ModerationSlaContentReportHours, 48, 1, 720)]
    [InlineData(SystemSettingKeys.ModerationSlaDefaultHours, 72, 1, 720)]
    [InlineData(SystemSettingKeys.MinorRevisionDeadlineDays, 14, 1, 90)]
    [InlineData(SystemSettingKeys.MinorRevisionReminderDaysBefore, 3, 0, 89)]
    [InlineData(SystemSettingKeys.AiFixMaxAttemptsPerFinding, 3, 1, 10)]
    [InlineData(SystemSettingKeys.AiFixMaxImageRegenerationsPerFinding, 2, 1, 5)]
    [InlineData(SystemSettingKeys.AiFixExecutionBudgetSeconds, 60, 10, 120)]
    [InlineData(SystemSettingKeys.EventAppealWindowHours, 48, 1, 168)]
    [InlineData(SystemSettingKeys.RoadmapMinStoriesPerSkill, 5, 1, 20)]
    [InlineData(SystemSettingKeys.RoadmapMaxCategories, 5, 1, 10)]
    [InlineData(SystemSettingKeys.AiRetryMaxConsecutiveSystemFailures, 5, 1, 20)]
    [InlineData(SystemSettingKeys.AiRetryCooldownMinutes, 60, 1, 1440)]
    [InlineData(SystemSettingKeys.AiRetryMaxArtifactRetries, 5, 1, 20)]
    [InlineData(SystemSettingKeys.AiRetryRefundGraceDays, 7, 1, 30)]
    [InlineData(SystemSettingKeys.StoryTrashRetentionDays, 15, 7, 90)]
    [InlineData(SystemSettingKeys.StoryMaxConcurrentAiStories, 2, 1, 5)]
    [InlineData(SystemSettingKeys.StoryOutlineSectionEditLimit, 5, 1, 20)]
    [InlineData(SystemSettingKeys.TaleEnabled, 1, 0, 1)]
    [InlineData(SystemSettingKeys.TaleMemoryTurns, 6, 1, 10)]
    [InlineData(SystemSettingKeys.SubscriptionRenewalReminderDaysBefore, 3, 0, 14)]
    public void Definition_MatchesTheApprovedSpec(string key, int value, int min, int max)
    {
        var definition = SystemSettingCatalog.Get(key);
        Assert.Equal((value, min, max), (definition.Default, definition.Min, definition.Max));
    }

    [Fact]
    public async Task Provider_ReadsTheStoredValue_AndFallsBackToTheDefault()
    {
        var store = new InMemoryUnitOfWork();
        var provider = new SystemSettingsProvider(store);
        Assert.Equal(2, await provider.GetIntAsync(SystemSettingKeys.ModerationClaimTimeoutHours));

        var row = store.Seed(new SystemSetting { Key = SystemSettingKeys.ModerationClaimTimeoutHours, Value = 5 });
        Assert.Equal(5, await provider.GetIntAsync(SystemSettingKeys.ModerationClaimTimeoutHours));

        row.Value = 9999; // ai đó sửa tay trong DB
        Assert.Equal(24, await provider.GetIntAsync(SystemSettingKeys.ModerationClaimTimeoutHours));
    }

    [Fact]
    public async Task Provider_WithoutTheRepository_UsesTheDefault_AndRejectsUnknownKeys()
    {
        var provider = new SystemSettingsProvider(new Mock<IUnitOfWork>().Object);
        Assert.Equal(48, await provider.GetIntAsync(SystemSettingKeys.EventAppealWindowHours));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => provider.GetIntAsync("Khong_CoKhoaNay"));
    }
}
