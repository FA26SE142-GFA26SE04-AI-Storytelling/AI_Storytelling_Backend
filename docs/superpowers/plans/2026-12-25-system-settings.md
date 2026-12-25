# System Settings (Admin) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Admin xem và sửa 18 số vận hành qua API, có phiên bản và lịch sử, và hệ thống chạy theo số mới mà không cần triển khai lại.

**Architecture:** Tên, mô tả, khoảng cho phép và mặc định nằm trong `SystemSettingCatalog` (code); DB chỉ giữ giá trị, phiên bản và lịch sử. Các service đọc qua `ISystemSettingsProvider`, đọc thẳng DB, không cache. Riêng hạn khiếu nại được chép vào từng sự kiện lúc tạo, nên đổi cấu hình không đụng tới sự kiện đã có.

**Tech Stack:** .NET 10, ASP.NET Core, EF Core (PostgreSQL; test dùng SQLite), xUnit, Moq.

**Spec:** `docs/superpowers/specs/2026-12-25-system-settings-design.md`. Đọc spec trước khi code.

## Global Constraints

- Đúng 18 khóa, mặc định và khoảng như bảng ở mục 2 của spec. Tất cả là số nguyên.
- Chỉ Administrator có quyền `system.setting.manage`. Moderator nhận 403 ở mọi endpoint.
- Với giá trị mặc định, hành vi hệ thống giữ nguyên. Không đổi kỳ vọng của test cũ, trừ các test nêu đích danh trong từng Task.
- Không đưa vào cấu hình: ngưỡng vùng xám, giới hạn token AI, `plan_settings`. Không đụng logic an toàn trẻ em.
- Lịch sử chỉ thêm, không sửa, không xóa.
- Không chạy migration lên database thật. Không đọc hay in `appsettings.*.json`, `.env`, connection string.
- Không thêm package. Không commit, push, tạo branch hay worktree khi người dùng chưa yêu cầu.
- Thông báo cho người dùng viết tiếng Việt có dấu.
- Đường dẫn viết tắt trong plan: `APP` = `src/Core/StoryPlatform.Application`, `API` = `src/Core/StoryPlatform.Api`, `INFRA` = `src/Core/StoryPlatform.Infrastructure`, `DOMAIN` = `src/Core/StoryPlatform.Domain`, `UT` = `tests/StoryPlatform.UnitTests`, `IT` = `tests/StoryPlatform.IntegrationTests`. Số dòng là của code ngày 2026-12-25; tìm theo đoạn code nếu đã lệch.

## Review Focus

1. Hai Admin cùng sửa một khóa: người lưu sau nhận 409, không ghi đè (Task 2).
2. Giảm hạn khiếu nại khi sự kiện đang mở: hạn của sự kiện đó không đổi, giải không mở sớm (Task 5).
3. #7 và #8 bị sửa đồng thời thành cặp sai: job nhắc hạn vẫn chạy an toàn vì tự kẹp (Task 4).
4. Production đang đặt `Moderation:MinorRevision` hoặc `Moderation:AiFix` trong cấu hình: lần khởi động đầu lấy đúng số đó (Task 1).
5. Bảng còn trống hoặc thiếu dòng: service dùng mặc định, không lỗi (Task 1).

## File Structure

| Hành động | Đường dẫn | Trách nhiệm | Task |
|---|---|---|---|
| Create | `DOMAIN/Entities/SystemSetting.cs` | Hai entity: giá trị hiện tại và lịch sử | 1 |
| Create | `APP/Features/SystemSettings/SystemSettingCatalog.cs` | Khóa, định nghĩa 18 cấu hình | 1 |
| Create | `APP/Features/SystemSettings/Interfaces/ISystemSettingsProvider.cs` | Hợp đồng đọc cấu hình | 1 |
| Create | `APP/Features/SystemSettings/Services/SystemSettingsProvider.cs` | Đọc DB, thiếu thì trả mặc định | 1 |
| Create | `APP/Features/SystemSettings/Services/SystemSettingSeeder.cs` | Thêm khóa còn thiếu | 1 |
| Create | `INFRA/Persistence/Configurations/SystemSettingConfiguration.cs` | Bảng, chỉ mục, concurrency token | 1 |
| Create | Migration `AddSystemSettings` | Hai bảng mới | 1 |
| Create | `APP/Features/SystemSettings/DTOs/SystemSettingDtos.cs` | DTO của API | 2 |
| Create | `APP/Features/SystemSettings/Interfaces/ISystemSettingAdminService.cs` | Hợp đồng xem, sửa, lịch sử | 2 |
| Create | `APP/Features/SystemSettings/Services/SystemSettingAdminService.cs` | Kiểm tra và ghi thay đổi | 2 |
| Create | `API/Controllers/AdminSystemSettingsController.cs` | Ba endpoint | 2 |
| Create | Migration `AddEventAppealWindowHours` | Cột ở bảng `events` | 5 |
| Create | `UT/Features/SystemSettings/*.cs` (4 file), `IT/Api/AdminSystemSettingsApiTests.cs` | Test | 1, 2 |
| Create | `docs/api/system-settings-api-test-guide.html` | Hướng dẫn test API | 8 |
| Modify | Các file nêu trong từng Task | | 1–8 |

---

### Task 1: Danh mục, bảng dữ liệu và cách đọc cấu hình

**Việc này làm gì (nói dễ hiểu):** Tạo chỗ chứa 18 con số và cách để các phần khác hỏi "số này đang là bao nhiêu". Lần chạy đầu, hệ thống tự điền giá trị đang dùng hiện nay nên không có gì thay đổi. Nếu chưa có dữ liệu thì dùng số mặc định, hệ thống không bị lỗi.

**Cần thêm / còn thiếu:**
- Đã có: `PlanSettingsProvider` (mẫu đọc thẳng DB), `PermissionCatalogSeeder` (mẫu nạp lúc khởi động), `MinorRevisionOptions` và `AiFixOptions` đọc từ `appsettings`.
- Cần thêm: danh mục 18 cấu hình, hai bảng `system_settings` và `system_setting_histories`, provider, seeder, bước nạp lúc khởi động.
- Còn thiếu / ngoài phạm vi: chưa có API (Task 2), chưa service nào dùng số trong DB (Task 3–7).

**Files:**
- Create: `DOMAIN/Entities/SystemSetting.cs`, `APP/Features/SystemSettings/SystemSettingCatalog.cs`, `APP/Features/SystemSettings/Interfaces/ISystemSettingsProvider.cs`, `APP/Features/SystemSettings/Services/SystemSettingsProvider.cs`, `APP/Features/SystemSettings/Services/SystemSettingSeeder.cs`, `INFRA/Persistence/Configurations/SystemSettingConfiguration.cs`, migration `AddSystemSettings`
- Modify: `INFRA/Persistence/ApplicationDbContext.cs:108`, `APP/DependencyInjection.cs:139`, `API/Extensions/DatabaseSeedExtensions.cs`, `API/Program.cs:99-100`, `IT/Api/ApiFactory.cs:52`
- Test: `UT/Features/SystemSettings/SystemSettingCatalogTests.cs`, `UT/Features/SystemSettings/SystemSettingSeederTests.cs`, `UT/Features/SystemSettings/StubSystemSettings.cs`

**Interfaces:**
- Consumes: `IUnitOfWork`, `MinorRevisionOptions`, `AiFixOptions`, `RoleCodes`.
- Produces:
  - `SystemSettingKeys.*` (18 hằng `string`)
  - `SystemSettingCatalog.All`, `.Find(string) : SystemSettingDefinition?`, `.Get(string) : SystemSettingDefinition`, `.GroupLabels`
  - `ISystemSettingsProvider.GetIntAsync(string key, CancellationToken ct = default) : Task<int>`
  - `new SystemSettingsProvider(IUnitOfWork)`
  - `SystemSettingSeeder.SeedAsync(CancellationToken) : Task<int>` (số khóa đã thêm)
  - Test: `new StubSystemSettings(params (string Key, int Value)[])`

- [ ] **Step 1: Viết test**

`UT/Features/SystemSettings/StubSystemSettings.cs`:

```csharp
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;

namespace StoryPlatform.UnitTests.Features.SystemSettings;

/// <summary>Cấu hình giả: trả giá trị được đặt, khóa khác trả mặc định của danh mục.</summary>
public sealed class StubSystemSettings(params (string Key, int Value)[] values) : ISystemSettingsProvider
{
    public Task<int> GetIntAsync(string key, CancellationToken cancellationToken = default)
    {
        foreach (var (candidate, value) in values)
            if (candidate == key) return Task.FromResult(value);
        return Task.FromResult(SystemSettingCatalog.Get(key).Default);
    }
}
```

`UT/Features/SystemSettings/SystemSettingCatalogTests.cs`:

```csharp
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
    public void Catalog_HasEighteenUniqueKeys_MatchingTheConstants()
    {
        var constants = typeof(SystemSettingKeys).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => (string)field.GetRawConstantValue()!).OrderBy(key => key, StringComparer.Ordinal);

        Assert.Equal(18, SystemSettingCatalog.All.Count);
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
```

`UT/Features/SystemSettings/SystemSettingSeederTests.cs`:

```csharp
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
```

- [ ] **Step 2: Chạy test để thấy thất bại**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Features.SystemSettings"`
Expected: lỗi biên dịch vì chưa có namespace `StoryPlatform.Application.Features.SystemSettings`.

- [ ] **Step 3: Tạo entity và cấu hình EF**

`DOMAIN/Entities/SystemSetting.cs`:

```csharp
using System;

namespace StoryPlatform.Domain.Entities;

/// <summary>
/// Giá trị đang áp dụng của một cấu hình vận hành. Tên, mô tả, mặc định và khoảng cho phép nằm trong SystemSettingCatalog.
/// </summary>
public class SystemSetting : BaseEntity
{
    public string Key { get; set; } = string.Empty;
    public int Value { get; set; }

    /// <summary>Tăng 1 mỗi lần sửa; là concurrency token.</summary>
    public int Version { get; set; } = 1;

    /// <summary>Null khi do hệ thống tạo lúc khởi động.</summary>
    public int? UpdatedByUserId { get; set; }
}

/// <summary>Một lần đổi giá trị của <see cref="SystemSetting"/>. Chỉ thêm, không sửa, không xóa.</summary>
public class SystemSettingHistory : BaseEntity
{
    public int SystemSettingId { get; set; }
    public int Version { get; set; }
    public int? OldValue { get; set; }
    public int NewValue { get; set; }
    public string? Reason { get; set; }
    public int? ChangedByUserId { get; set; }
    public DateTime ChangedAt { get; set; } = DateTime.UtcNow;
}
```

`INFRA/Persistence/Configurations/SystemSettingConfiguration.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public sealed class SystemSettingConfiguration : IEntityTypeConfiguration<SystemSetting>
{
    public void Configure(EntityTypeBuilder<SystemSetting> b)
    {
        b.ToTable("system_settings");
        b.HasKey(x => x.Id);
        b.Property(x => x.Key).HasMaxLength(100).IsRequired();
        b.Property(x => x.Version).IsConcurrencyToken();
        b.HasIndex(x => x.Key).IsUnique();
        b.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.UpdatedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasQueryFilter(x => !x.IsDeleted);
    }
}

public sealed class SystemSettingHistoryConfiguration : IEntityTypeConfiguration<SystemSettingHistory>
{
    public void Configure(EntityTypeBuilder<SystemSettingHistory> b)
    {
        b.ToTable("system_setting_histories");
        b.HasKey(x => x.Id);
        b.Property(x => x.Reason).HasMaxLength(500);
        b.HasIndex(x => new { x.SystemSettingId, x.Version }).IsUnique();
        b.HasOne<SystemSetting>().WithMany().HasForeignKey(x => x.SystemSettingId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ChangedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasQueryFilter(x => !x.IsDeleted);
    }
}
```

`INFRA/Persistence/ApplicationDbContext.cs`, ngay sau dòng `DbSet<PlanSettings>`:

```csharp
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();
    public DbSet<SystemSettingHistory> SystemSettingHistories => Set<SystemSettingHistory>();
```

- [ ] **Step 4: Tạo danh mục 18 cấu hình**

`APP/Features/SystemSettings/SystemSettingCatalog.cs`:

```csharp
using StoryPlatform.Application.Features.AccessControl;

namespace StoryPlatform.Application.Features.SystemSettings;

public static class SystemSettingKeys
{
    public const string ModerationClaimTimeoutHours = "Moderation_ClaimTimeoutHours";
    public const string ModerationReviewViewHours = "Moderation_ReviewViewHours";
    public const string ModerationResubmissionPriorityHours = "Moderation_ResubmissionPriorityHours";
    public const string ModerationSlaGrayZoneHours = "Moderation_SlaGrayZoneHours";
    public const string ModerationSlaContentReportHours = "Moderation_SlaContentReportHours";
    public const string ModerationSlaDefaultHours = "Moderation_SlaDefaultHours";
    public const string MinorRevisionDeadlineDays = "MinorRevision_DeadlineDays";
    public const string MinorRevisionReminderDaysBefore = "MinorRevision_ReminderDaysBefore";
    public const string AiFixMaxAttemptsPerFinding = "AiFix_MaxAttemptsPerFinding";
    public const string AiFixMaxImageRegenerationsPerFinding = "AiFix_MaxImageRegenerationsPerFinding";
    public const string AiFixExecutionBudgetSeconds = "AiFix_ExecutionBudgetSeconds";
    public const string EventAppealWindowHours = "Event_AppealWindowHours";
    public const string RoadmapMinStoriesPerSkill = "Roadmap_MinStoriesPerSkill";
    public const string RoadmapMaxCategories = "Roadmap_MaxCategories";
    public const string AiRetryMaxConsecutiveSystemFailures = "AiRetry_MaxConsecutiveSystemFailures";
    public const string AiRetryCooldownMinutes = "AiRetry_CooldownMinutes";
    public const string AiRetryMaxArtifactRetries = "AiRetry_MaxArtifactRetries";
    public const string AiRetryRefundGraceDays = "AiRetry_RefundGraceDays";
}

/// <param name="Code">Mã role trong <see cref="RoleCodes"/>.</param>
/// <param name="Name">Tên hiển thị, nói rõ nhóm người trong role đó.</param>
public sealed record AffectedRole(string Code, string Name);

/// <param name="Example">Câu ví dụ, "{0}" được thay bằng giá trị đang áp dụng.</param>
/// <param name="ZeroExample">Câu dùng thay Example khi giá trị là 0 (0 = tắt).</param>
public sealed record SystemSettingDefinition(
    string Key, string Group, string Name, string Unit, string Description, string UsedFor, string Example,
    IReadOnlyList<AffectedRole> AffectedRoles, int Default, int Min, int Max, string? ZeroExample = null)
{
    public string DescribeWith(int value) =>
        $"{Description} {(value == 0 && ZeroExample is not null ? ZeroExample : string.Format(Example, value))}";
}

/// <summary>18 cấu hình vận hành Admin sửa được. Thêm khóa ở đây thì SystemSettingSeeder tự thêm vào DB lúc khởi động.</summary>
public static class SystemSettingCatalog
{
    public const string ModerationGroup = "Moderation";
    public const string MinorRevisionGroup = "MinorRevision";
    public const string AiFixGroup = "AiFix";
    public const string EventGroup = "Event";
    public const string RoadmapGroup = "Roadmap";
    public const string AiRetryGroup = "AiRetry";

    public static readonly IReadOnlyDictionary<string, string> GroupLabels = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ModerationGroup] = "Hàng đợi kiểm duyệt",
        [MinorRevisionGroup] = "Sửa lỗi nhẹ",
        [AiFixGroup] = "AI gợi ý sửa",
        [EventGroup] = "Sự kiện",
        [RoadmapGroup] = "Lộ trình mẫu",
        [AiRetryGroup] = "Thử lại AI",
    };

    private static readonly AffectedRole Moderator = new(RoleCodes.Moderator, "Kiểm duyệt viên");
    private static readonly AffectedRole Creator = new(RoleCodes.ContentCreator, "Nhà sáng tạo");
    private static readonly AffectedRole Parent = new(RoleCodes.User, "Phụ huynh");
    private static readonly AffectedRole SharingParent = new(RoleCodes.User, "Phụ huynh đăng truyện");
    private static readonly AffectedRole ReportingParent = new(RoleCodes.User, "Phụ huynh gửi báo cáo");

    public static readonly IReadOnlyList<SystemSettingDefinition> All =
    [
        new(SystemSettingKeys.ModerationClaimTimeoutHours, ModerationGroup, "Thời gian giữ mục đã nhận", "giờ",
            "Kiểm duyệt viên nhận một mục mà chưa quyết định trong thời gian này thì mục tự trả về hàng đợi.",
            "Nhận và xử lý mục trong hàng đợi kiểm duyệt",
            "Hiện tại: giữ được {0} giờ kể từ lúc nhận. Đổi số này áp dụng cả cho mục đang được giữ.",
            [Moderator], 2, 1, 24),
        new(SystemSettingKeys.ModerationReviewViewHours, ModerationGroup, "Quyền xem để rà soát", "giờ",
            "Thời gian được đọc nội dung đã công khai sau khi bấm \"Xem để rà soát\".",
            "Rà soát nội dung đã công khai",
            "Hiện tại: xem được {0} giờ, sau đó phải bấm lại.",
            [Moderator], 2, 1, 24),
        new(SystemSettingKeys.ModerationResubmissionPriorityHours, ModerationGroup, "Khung ưu tiên bài gửi lại", "giờ",
            "Bài gửi lại được xếp lên trước với kiểm duyệt viên đã xử lý lần trước. Đặt 0 để tắt.",
            "Xếp thứ tự hàng đợi kiểm duyệt",
            "Hiện tại: ưu tiên trong {0} giờ đầu kể từ lúc gửi lại.",
            [Moderator, Creator, SharingParent], 24, 0, 168, "Hiện tại: đang tắt, bài gửi lại xếp như bài thường."),
        new(SystemSettingKeys.ModerationSlaGrayZoneHours, ModerationGroup, "Hạn xử lý truyện vùng xám", "giờ",
            "Quá hạn này mà chưa xử lý thì kiểm duyệt viên nhận cảnh báo.",
            "Duyệt truyện vùng xám đúng hạn",
            "Hiện tại: {0} giờ, tính cho mục mới.",
            [Moderator, Creator, Parent], 24, 1, 720),
        new(SystemSettingKeys.ModerationSlaContentReportHours, ModerationGroup, "Hạn xử lý báo cáo nội dung", "giờ",
            "Quá hạn này mà chưa xử lý thì kiểm duyệt viên nhận cảnh báo.",
            "Xử lý báo cáo nội dung đúng hạn",
            "Hiện tại: {0} giờ, tính cho mục mới.",
            [Moderator, ReportingParent], 48, 1, 720),
        new(SystemSettingKeys.ModerationSlaDefaultHours, ModerationGroup, "Hạn xử lý các loại mục khác", "giờ",
            "Áp dụng cho truyện công khai, lộ trình, đánh giá và yêu cầu gỡ. Quá hạn thì kiểm duyệt viên nhận cảnh báo.",
            "Duyệt truyện công khai, lộ trình, đánh giá và yêu cầu gỡ đúng hạn",
            "Hiện tại: {0} giờ, tính cho mục mới.",
            [Moderator, Creator, SharingParent], 72, 1, 720),

        new(SystemSettingKeys.MinorRevisionDeadlineDays, MinorRevisionGroup, "Hạn sửa lỗi nhẹ", "ngày",
            "Thời gian tác giả được sửa truyện công khai bị báo cáo lỗi nhẹ. Quá hạn thì truyện bị gỡ khỏi thư viện.",
            "Sửa truyện công khai bị báo cáo lỗi nhẹ",
            "Hiện tại: có {0} ngày để sửa, tính cho quyết định mới.",
            [Creator, SharingParent], 14, 1, 90),
        new(SystemSettingKeys.MinorRevisionReminderDaysBefore, MinorRevisionGroup, "Nhắc trước hạn sửa", "ngày",
            "Gửi thông báo cho tác giả trước hạn sửa. Phải nhỏ hơn hạn sửa lỗi nhẹ. Đặt 0 để không nhắc.",
            "Nhắc tác giả sắp hết hạn sửa",
            "Hiện tại: nhắc khi còn {0} ngày.",
            [Creator, SharingParent], 3, 0, 89, "Hiện tại: đang tắt, không gửi thông báo nhắc."),

        new(SystemSettingKeys.AiFixMaxAttemptsPerFinding, AiFixGroup, "Số lượt AI gợi ý cho mỗi lỗi", "lượt",
            "Số lần nhà sáng tạo được xin AI gợi ý cách sửa một lỗi kiểm duyệt viên đã nêu.",
            "Dùng AI gợi ý cách sửa lỗi kiểm duyệt viên nêu",
            "Hiện tại: tối đa {0} lượt cho mỗi lỗi, tính cả lượt đã dùng.",
            [Creator], 3, 1, 10),
        new(SystemSettingKeys.AiFixMaxImageRegenerationsPerFinding, AiFixGroup, "Số lần tạo lại ảnh cho mỗi lỗi ảnh", "lần",
            "Số lần tác giả được tạo lại một ảnh bị kiểm duyệt viên nêu lỗi. Không trừ vào giới hạn tạo lại của gói.",
            "Tạo lại ảnh bị kiểm duyệt viên nêu lỗi",
            "Hiện tại: tối đa {0} lần cho mỗi lỗi ảnh, tính cả lần đã dùng.",
            [Creator, SharingParent], 2, 1, 5),
        new(SystemSettingKeys.AiFixExecutionBudgetSeconds, AiFixGroup, "Thời gian chờ AI gợi ý", "giây",
            "Quá thời gian này mà AI chưa trả lời thì báo AI chưa sẵn sàng và không tính lượt.",
            "Chờ AI trả gợi ý sửa",
            "Hiện tại: chờ tối đa {0} giây.",
            [Creator], 60, 10, 120),

        new(SystemSettingKeys.EventAppealWindowHours, EventGroup, "Hạn khiếu nại sự kiện", "giờ",
            "Thời gian được gửi khiếu nại sau khi có kết quả. Giải thưởng mở nhận sau thời gian này.",
            "Khiếu nại kết quả sự kiện",
            "Hiện tại: {0} giờ, tính cho sự kiện tạo hoặc nhân bản từ lúc này. Sự kiện đã có giữ hạn cũ.",
            [Parent, Creator, Moderator], 48, 1, 168),

        new(SystemSettingKeys.RoadmapMinStoriesPerSkill, RoadmapGroup, "Số truyện tối thiểu cho mỗi kỹ năng", "truyện",
            "Kỹ năng có ít truyện hơn số này thì hiện cảnh báo dữ liệu đánh giá ít. Vẫn gửi duyệt được.",
            "Kiểm tra lộ trình trước khi gửi duyệt",
            "Hiện tại: cảnh báo khi dưới {0} truyện.",
            [Moderator], 5, 1, 20),
        new(SystemSettingKeys.RoadmapMaxCategories, RoadmapGroup, "Số chủ đề tối đa mỗi lộ trình", "chủ đề",
            "Số chủ đề được chọn cho một lộ trình mẫu.",
            "Chọn chủ đề khi soạn lộ trình",
            "Hiện tại: chọn tối đa {0} chủ đề. Lộ trình đã lưu chỉ bị kiểm lại khi lưu lần sau.",
            [Moderator], 5, 1, 10),

        new(SystemSettingKeys.AiRetryMaxConsecutiveSystemFailures, AiRetryGroup, "Số lỗi hệ thống liên tiếp để tạm khóa", "lần",
            "AI lỗi liên tiếp đủ số lần này, không do người dùng, thì tạm khóa nút thử lại của truyện.",
            "Thử lại khi AI tạo truyện bị lỗi",
            "Hiện tại: tạm khóa sau {0} lần lỗi liên tiếp.",
            [Parent, Creator], 5, 1, 20),
        new(SystemSettingKeys.AiRetryCooldownMinutes, AiRetryGroup, "Thời gian tạm khóa thử lại", "phút",
            "Thời gian phải chờ trước khi thử lại. Cũng là khoảng thời gian dùng để đếm số lần thử lại học liệu.",
            "Chờ hết tạm khóa để thử lại",
            "Hiện tại: chờ {0} phút.",
            [Parent, Creator], 60, 1, 1440),
        new(SystemSettingKeys.AiRetryMaxArtifactRetries, AiRetryGroup, "Số lần thử lại học liệu", "lần",
            "Số lần thử lại từ vựng, câu hỏi hoặc sửa độ dễ đọc của một truyện trong một khoảng tạm khóa.",
            "Thử lại phần học liệu hoặc sửa độ dễ đọc",
            "Hiện tại: tối đa {0} lần trong thời gian tạm khóa.",
            [Parent, Creator], 5, 1, 20),
        new(SystemSettingKeys.AiRetryRefundGraceDays, AiRetryGroup, "Thời gian dùng thêm của lượt trả lại", "ngày",
            "Lượt AI được trả lại vì lỗi không do người dùng mà lượt gốc đã hết hạn thì dùng thêm được thời gian này.",
            "Hoàn lượt AI khi lỗi không do người dùng",
            "Hiện tại: dùng thêm {0} ngày, tính cho lượt trả lại mới.",
            [Parent, Creator], 7, 1, 30),
    ];

    public static SystemSettingDefinition? Find(string key) => All.FirstOrDefault(x => x.Key == key);

    public static SystemSettingDefinition Get(string key) =>
        Find(key) ?? throw new KeyNotFoundException($"System setting '{key}' is not in the catalog.");
}
```

- [ ] **Step 5: Tạo provider và seeder**

`APP/Features/SystemSettings/Interfaces/ISystemSettingsProvider.cs`:

```csharp
namespace StoryPlatform.Application.Features.SystemSettings.Interfaces;

public interface ISystemSettingsProvider
{
    /// <summary>Giá trị đang áp dụng của khóa trong SystemSettingKeys; chưa có trong DB thì trả mặc định.</summary>
    Task<int> GetIntAsync(string key, CancellationToken cancellationToken = default);
}
```

`APP/Features/SystemSettings/Services/SystemSettingsProvider.cs`:

```csharp
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.SystemSettings.Services;

/// <summary>Đọc thẳng DB, không cache: Admin sửa xong thì mọi instance dùng giá trị mới ở lần đọc kế tiếp.</summary>
public sealed class SystemSettingsProvider(IUnitOfWork unitOfWork) : ISystemSettingsProvider
{
    public async Task<int> GetIntAsync(string key, CancellationToken cancellationToken = default)
    {
        var definition = SystemSettingCatalog.Get(key);
        var repository = unitOfWork.Repository<SystemSetting>();
        var row = repository is null
            ? null
            : await repository.FirstOrDefaultAsync(x => x.Key == key, cancellationToken: cancellationToken);
        // Kẹp lại phòng khi DB bị sửa tay ngoài khoảng.
        return row is null ? definition.Default : Math.Clamp(row.Value, definition.Min, definition.Max);
    }
}
```

`APP/Features/SystemSettings/Services/SystemSettingSeeder.cs`:

```csharp
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.SystemSettings.Services;

/// <summary>
/// Thêm các khóa chưa có trong DB ở phiên bản 1. Idempotent, không động tới khóa đã có. Nhóm MinorRevision và AiFix lấy giá trị
/// đang chạy từ appsettings để lần nâng cấp đầu không đổi hành vi; sau đó DB là nguồn duy nhất.
/// </summary>
public sealed class SystemSettingSeeder(IUnitOfWork unitOfWork, MinorRevisionOptions minorRevision, AiFixOptions aiFix)
{
    /// <summary>Trả về số khóa đã thêm.</summary>
    public async Task<int> SeedAsync(CancellationToken cancellationToken)
    {
        var repository = unitOfWork.Repository<SystemSetting>();
        var existing = (await repository.GetAllAsync(cancellationToken)).Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        var missing = SystemSettingCatalog.All.Where(x => !existing.Contains(x.Key))
            .Select(x => new SystemSetting { Key = x.Key, Value = InitialValue(x) }).ToList();
        if (missing.Count == 0) return 0;

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await repository.AddRangeAsync(missing, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken); // có Id để ghi lịch sử
            await unitOfWork.Repository<SystemSettingHistory>().AddRangeAsync(missing.Select(row => new SystemSettingHistory
            {
                SystemSettingId = row.Id, Version = row.Version, NewValue = row.Value, ChangedAt = row.CreatedAt
            }), cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await unitOfWork.RollbackTransactionAsync(cancellationToken);
            throw;
        }

        return missing.Count;
    }

    private int InitialValue(SystemSettingDefinition definition)
    {
        var value = definition.Key switch
        {
            SystemSettingKeys.MinorRevisionDeadlineDays => minorRevision.EffectiveDeadlineDays,
            SystemSettingKeys.MinorRevisionReminderDaysBefore => minorRevision.EffectiveReminderDaysBefore,
            SystemSettingKeys.AiFixMaxAttemptsPerFinding => aiFix.EffectiveMaxAttemptsPerFinding,
            SystemSettingKeys.AiFixMaxImageRegenerationsPerFinding => aiFix.EffectiveMaxImageRegenerationsPerFinding,
            SystemSettingKeys.AiFixExecutionBudgetSeconds => aiFix.EffectiveExecutionBudgetSeconds,
            _ => definition.Default
        };
        return Math.Clamp(value, definition.Min, definition.Max);
    }
}
```

- [ ] **Step 6: Đăng ký DI và nạp lúc khởi động**

`APP/DependencyInjection.cs`, ngay sau `services.TryAddSingleton(new AiFixOptions());`:

```csharp
        services.AddScoped<Features.SystemSettings.Interfaces.ISystemSettingsProvider, Features.SystemSettings.Services.SystemSettingsProvider>();
        services.AddScoped<Features.SystemSettings.Services.SystemSettingSeeder>();
```

`API/Extensions/DatabaseSeedExtensions.cs`, thêm `using StoryPlatform.Application.Features.SystemSettings.Services;` và phương thức sau `SeedPermissionsAsync`:

```csharp
    /// <summary>
    /// Thêm các cấu hình hệ thống chưa có trong DB. Idempotent, không ghi đè giá trị Admin đã sửa; lỗi chỉ ghi log vì
    /// SystemSettingsProvider tự dùng giá trị mặc định khi thiếu dòng.
    /// </summary>
    public static async Task SeedSystemSettingsAsync(this IHost host)
    {
        using var scope = host.Services.CreateScope();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("SystemSettingSeed");
        try
        {
            var added = await scope.ServiceProvider.GetRequiredService<SystemSettingSeeder>().SeedAsync(CancellationToken.None);
            logger.LogInformation("System settings synchronized ({Added} added).", added);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to synchronize system settings.");
        }
    }
```

`API/Program.cs`, sau `await app.SeedPermissionsAsync();`:

```csharp
if (builder.Configuration.GetValue("SystemSettings:SeedOnStartup", true))
    await app.SeedSystemSettingsAsync();
```

`IT/Api/ApiFactory.cs`, sau dòng `Permissions:SeedOnStartup` (schema SQLite chỉ có sau khi app khởi động):

```csharp
        builder.UseSetting("SystemSettings:SeedOnStartup", "false");
```

- [ ] **Step 7: Chạy test để thấy đạt**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Features.SystemSettings"`
Expected: PASS, 26 test.

- [ ] **Step 8: Tạo migration và xem nội dung**

Run: `dotnet ef migrations add AddSystemSettings --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api`
Expected: `Up` chỉ có hai `CreateTable` (`system_settings`, `system_setting_histories`) và các `CreateIndex` của chúng; `Down` chỉ `DropTable` hai bảng này. Có thay đổi ở bảng khác thì dừng lại và báo. Không chạy `database update`.

---

### Task 2: API cho Admin xem, sửa và xem lịch sử

**Việc này làm gì (nói dễ hiểu):** Tạo ba API cho trang cấu hình: xem danh sách, sửa một số và xem ai đã sửa gì. Mỗi lần sửa phải ghi lý do. Nếu hai Admin cùng sửa một số, người lưu sau được báo tải lại để không đè mất thay đổi của người trước. Chỉ Admin dùng được.

**Cần thêm / còn thiếu:**
- Đã có: hệ thống quyền lưu trong DB, `IAuditLogWriter`, `PagedResult<T>`, danh mục và seeder ở Task 1.
- Cần thêm: quyền `system.setting.manage`, ba endpoint, kiểm tra khoảng và ràng buộc #7/#8, ghi lịch sử và audit.
- Còn thiếu / ngoài phạm vi: giao diện Frontend, nút khôi phục phiên bản cũ. Sửa số xong chưa có tác dụng tới khi làm Task 3–7.

**Files:**
- Create: `APP/Features/SystemSettings/DTOs/SystemSettingDtos.cs`, `APP/Features/SystemSettings/Interfaces/ISystemSettingAdminService.cs`, `APP/Features/SystemSettings/Services/SystemSettingAdminService.cs`, `API/Controllers/AdminSystemSettingsController.cs`
- Modify: `APP/Features/AccessControl/Permissions.cs:83`, `APP/Features/AccessControl/PermissionCatalog.cs:87`, `APP/Features/AccessControl/DefaultRolePermissions.cs:83`, `APP/DependencyInjection.cs`, `UT/Authorization/endpoint-authorization.snapshot.json`
- Test: `UT/Features/SystemSettings/SystemSettingAdminServiceTests.cs`, `UT/Features/AccessControl/PermissionCatalogTests.cs`, `IT/Api/AdminSystemSettingsApiTests.cs`

**Interfaces:**
- Consumes: mọi thứ Task 1 tạo ra; `ModerationQueuePolicy.DisplayName(UserAccount?)` (internal, cùng assembly).
- Produces:
  - `Permissions.Admin.SystemSettingManage = "system.setting.manage"`
  - `ISystemSettingAdminService.ListAsync(string? group, string? role, string? search, CancellationToken)`, `.UpdateAsync(int adminUserId, string key, UpdateSystemSettingRequestDto request, CancellationToken)`, `.GetHistoryAsync(string key, int pageIndex, int pageSize, CancellationToken)`

- [ ] **Step 1: Viết unit test**

Thêm vào `UT/Features/AccessControl/PermissionCatalogTests.cs`:

```csharp
    [Fact]
    public void SystemSettingManage_IsGrantedByDefaultOnlyToAdministrator()
    {
        const string permission = "system.setting.manage";
        Assert.Equal("Xem và sửa cấu hình hệ thống", PermissionCatalog.Find(permission)?.Description);
        Assert.Equal(new[] { RoleCodes.Administrator },
            DefaultRolePermissions.Map.Where(pair => pair.Value.Contains(permission)).Select(pair => pair.Key));
    }
```

`UT/Features/SystemSettings/SystemSettingAdminServiceTests.cs`:

```csharp
using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.DTOs;
using StoryPlatform.Application.Features.SystemSettings.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.SystemSettings;

public sealed class SystemSettingAdminServiceTests
{
    private const int AdminId = 1;
    private const string Claim = SystemSettingKeys.ModerationClaimTimeoutHours;
    private readonly InMemoryUnitOfWork _store = new();
    private readonly Mock<IAuditLogWriter> _audit = new();
    private readonly SystemSettingAdminService _sut;

    public SystemSettingAdminServiceTests()
    {
        _store.Seed(new UserAccount { Id = AdminId, Role = UserRole.Administrator, Status = AccountStatus.Active, Username = "admin_demo", FullName = "Admin Demo" });
        _store.Seed(new UserAccount { Id = 11, Role = UserRole.Moderator, Status = AccountStatus.Active, Username = "moderator_demo1" });
        _sut = new SystemSettingAdminService(_store, new SystemSettingSeeder(_store, new(), new()), _audit.Object);
    }

    private static UpdateSystemSettingRequestDto Change(int? value, int? version = 1, string? reason = "Theo yêu cầu vận hành") =>
        new() { Value = value, Version = version, Reason = reason };

    private Task<SystemSettingDto> Update(string key, int value, int version = 1) => _sut.UpdateAsync(AdminId, key, Change(value, version));

    [Fact]
    public async Task List_ReturnsAllSettings_WithTheLiveValueInTheDescription()
    {
        await Update(Claim, 5);

        var items = await _sut.ListAsync(null, null, null);

        Assert.Equal(SystemSettingCatalog.All.Select(x => x.Key), items.Select(x => x.Key));
        var item = items[0];
        Assert.Equal((Claim, "Moderation", "Hàng đợi kiểm duyệt", "Integer", "giờ"), (item.Key, item.Group, item.GroupLabel, item.DataType, item.Unit));
        Assert.Equal((5, 2, 1, 24, 2, 2), (item.Value, item.DefaultValue, item.Min, item.Max, item.Version, item.HistoryCount));
        Assert.Contains("giữ được 5 giờ", item.Description);
        Assert.Equal("Admin Demo", item.UpdatedByName);
        Assert.Equal(("Moderator", "Kiểm duyệt viên"), (item.AffectedRoles.Single().Code, item.AffectedRoles.Single().Name));
        Assert.Null(items[1].UpdatedByName);
    }

    [Theory]
    [InlineData("Roadmap", null, null, 2)]
    [InlineData(null, "User", "lượt trả lại", 1)]
    [InlineData(null, null, "CLAIMTIMEOUT", 1)]
    [InlineData(null, null, "khiếu nại kết quả", 1)]
    [InlineData("Event", "Moderator", null, 1)]
    [InlineData("AiFix", "Moderator", null, 0)]
    [InlineData(" ", " ", " ", 18)]
    public async Task List_FiltersByGroupRoleAndText(string? group, string? role, string? search, int expected) =>
        Assert.Equal(expected, (await _sut.ListAsync(group, role, search)).Count);

    [Fact]
    public async Task Update_RaisesTheVersion_WritesHistoryAndAudit_InOneTransaction()
    {
        await _sut.ListAsync(null, null, null); // seed trước để chỉ đếm giao dịch của lần sửa
        _store.Calls.Clear();

        var result = await _sut.UpdateAsync(AdminId, Claim, Change(3, reason: "  Hàng đợi đông  "));

        Assert.Equal((3, 2, 2), (result.Value, result.Version, result.HistoryCount));
        Assert.Equal(["begin", "commit"], _store.Calls);
        var row = _store.Items<SystemSetting>().Single(x => x.Key == Claim);
        Assert.Equal((3, 2, (int?)AdminId), (row.Value, row.Version, row.UpdatedByUserId));
        Assert.NotNull(row.UpdatedAt);
        var history = _store.Items<SystemSettingHistory>().Single(x => x.SystemSettingId == row.Id && x.Version == 2);
        Assert.Equal(((int?)2, 3, "Hàng đợi đông", (int?)AdminId), (history.OldValue, history.NewValue, history.Reason, history.ChangedByUserId));
        _audit.Verify(x => x.LogAsync(AdminId, "SystemSettingUpdated", nameof(SystemSetting), row.Id,
            It.IsNotNull<object>(), It.IsNotNull<object>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Update_WhenTheAuditFails_RollsBack()
    {
        await _sut.ListAsync(null, null, null);
        _store.Calls.Clear();
        _audit.Setup(x => x.LogAsync(It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(),
            It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException());

        await Assert.ThrowsAsync<InvalidOperationException>(() => Update(Claim, 3));

        Assert.Equal(["begin", "rollback"], _store.Calls);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(25)]
    public async Task Update_OutOfRange_NamesTheLimits(int value)
    {
        var error = await Assert.ThrowsAsync<BadRequestException>(() => Update(Claim, value));
        Assert.Equal("Thời gian giữ mục đã nhận: giá trị phải từ 1 đến 24.", error.Message);
        Assert.Equal(2, _store.Items<SystemSetting>().Single(x => x.Key == Claim).Value);
    }

    [Fact]
    public async Task Update_SameValue_IsRejected() =>
        Assert.Equal("Giá trị mới giống giá trị đang dùng.", (await Assert.ThrowsAsync<BadRequestException>(() => Update(Claim, 2))).Message);

    [Fact]
    public async Task Update_ReasonIsRequired_AndAtMost500Characters()
    {
        foreach (var reason in new[] { null, "   ", new string('a', 501) })
            await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdateAsync(AdminId, Claim, Change(3, reason: reason)));
        Assert.Equal(3, (await _sut.UpdateAsync(AdminId, Claim, Change(3, reason: new string('a', 500)))).Value);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(3, null)]
    public async Task Update_MissingValueOrVersion_IsRejected(int? value, int? version) =>
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdateAsync(AdminId, Claim, Change(value, version)));

    [Fact]
    public async Task Update_StaleVersion_Conflicts_AndKeepsTheFirstChange()
    {
        await Update(Claim, 3);
        await Assert.ThrowsAsync<ConflictException>(() => Update(Claim, 4));
        Assert.Equal(3, _store.Items<SystemSetting>().Single(x => x.Key == Claim).Value);
    }

    [Fact]
    public async Task UnknownKey_IsNotFound()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => Update("Khong_CoKhoaNay", 3));
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetHistoryAsync("Khong_CoKhoaNay", 1, 20));
    }

    [Fact]
    public async Task Update_ByModerator_IsForbidden() =>
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.UpdateAsync(11, Claim, Change(3)));

    [Fact]
    public async Task ReminderMustStayBelowTheDeadline_WhicheverIsEdited()
    {
        // Mặc định: hạn 14, nhắc trước 3.
        await Assert.ThrowsAsync<BadRequestException>(() => Update(SystemSettingKeys.MinorRevisionReminderDaysBefore, 14));
        await Assert.ThrowsAsync<BadRequestException>(() => Update(SystemSettingKeys.MinorRevisionDeadlineDays, 3));
        Assert.Equal(4, (await Update(SystemSettingKeys.MinorRevisionDeadlineDays, 4)).Value);

        var items = await _sut.ListAsync("MinorRevision", null, null);
        Assert.Equal((4, 90), (items[0].Min, items[0].Max));
        Assert.Equal((0, 3), (items[1].Min, items[1].Max));
    }

    [Fact]
    public async Task History_IsNewestFirst_AndPaged()
    {
        await Update(Claim, 3);
        await Update(Claim, 4, version: 2);

        var first = await _sut.GetHistoryAsync(Claim, 1, 2);
        var last = await _sut.GetHistoryAsync(Claim, 2, 2);

        Assert.Equal(3, first.TotalCount);
        Assert.Equal([3, 2], first.Items.Select(x => x.Version));
        Assert.Equal(((int?)3, 4, "Theo yêu cầu vận hành", "Admin Demo"),
            (first.Items[0].OldValue, first.Items[0].NewValue, first.Items[0].Reason, first.Items[0].ChangedByName));
        Assert.Equal((1, (int?)null, 2, (string?)null), (last.Items.Single().Version, last.Items.Single().OldValue, last.Items.Single().NewValue, last.Items.Single().ChangedByName));
    }
}
```

- [ ] **Step 2: Chạy test để thấy thất bại**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Features.SystemSettings|FullyQualifiedName~PermissionCatalogTests"`
Expected: lỗi biên dịch vì chưa có `SystemSettingAdminService`.

- [ ] **Step 3: Thêm quyền**

`Permissions.cs`, cuối lớp `Admin`:

```csharp
        public const string SystemSettingManage = "system.setting.manage";
```

`PermissionCatalog.cs`, sau dòng `BadgeApprove`:

```csharp
        P(Permissions.Admin.SystemSettingManage, AdminGroup, "Xem và sửa cấu hình hệ thống"),
```

`DefaultRolePermissions.cs`, trong tập của `RoleCodes.Administrator`, sau `Permissions.Admin.BadgeApprove,`:

```csharp
                Permissions.Admin.SystemSettingManage,
```

- [ ] **Step 4: Tạo DTO, interface và service**

`APP/Features/SystemSettings/DTOs/SystemSettingDtos.cs`:

```csharp
namespace StoryPlatform.Application.Features.SystemSettings.DTOs;

public sealed class SystemSettingDto
{
    public string Key { get; set; } = string.Empty;
    public string Group { get; set; } = string.Empty;
    public string GroupLabel { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    /// <summary>Giải thích kèm ví dụ theo giá trị đang áp dụng.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Công việc dùng cấu hình này.</summary>
    public string UsedFor { get; set; } = string.Empty;

    /// <summary>Role chịu ảnh hưởng khi đổi; người sửa luôn là Administrator.</summary>
    public IReadOnlyList<AffectedRole> AffectedRoles { get; set; } = [];
    public string DataType { get; set; } = "Integer";
    public string Unit { get; set; } = string.Empty;
    public int Value { get; set; }
    public int DefaultValue { get; set; }

    /// <summary>Khoảng được nhập lúc này; hai khóa hạn sửa và nhắc trước hạn giới hạn lẫn nhau.</summary>
    public int Min { get; set; }
    public int Max { get; set; }
    public int Version { get; set; }
    public int HistoryCount { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>Null khi giá trị do hệ thống tạo.</summary>
    public string? UpdatedByName { get; set; }
}

public sealed class UpdateSystemSettingRequestDto
{
    public int? Value { get; set; }

    /// <summary>Phiên bản client đang xem; khác phiên bản trong DB thì trả 409.</summary>
    public int? Version { get; set; }
    public string? Reason { get; set; }
}

public sealed class SystemSettingHistoryDto
{
    public int Version { get; set; }
    public int? OldValue { get; set; }
    public int NewValue { get; set; }
    public string? Reason { get; set; }
    public string? ChangedByName { get; set; }
    public DateTime ChangedAt { get; set; }
}
```

`APP/Features/SystemSettings/Interfaces/ISystemSettingAdminService.cs`:

```csharp
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.SystemSettings.DTOs;

namespace StoryPlatform.Application.Features.SystemSettings.Interfaces;

public interface ISystemSettingAdminService
{
    /// <param name="role">Mã role chịu ảnh hưởng.</param>
    /// <param name="search">Tìm trong khóa, tên hiển thị và công việc; không phân biệt hoa thường.</param>
    Task<IReadOnlyList<SystemSettingDto>> ListAsync(
        string? group, string? role, string? search, CancellationToken cancellationToken = default);

    Task<SystemSettingDto> UpdateAsync(
        int adminUserId, string key, UpdateSystemSettingRequestDto request, CancellationToken cancellationToken = default);

    Task<PagedResult<SystemSettingHistoryDto>> GetHistoryAsync(
        string key, int pageIndex, int pageSize, CancellationToken cancellationToken = default);
}
```

`APP/Features/SystemSettings/Services/SystemSettingAdminService.cs`:

```csharp
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AccessControl.Services;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.SystemSettings.DTOs;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.SystemSettings.Services;

public sealed class SystemSettingAdminService(
    IUnitOfWork unitOfWork, SystemSettingSeeder seeder, IAuditLogWriter audit, IAccessPolicy? accessPolicy = null)
    : ISystemSettingAdminService
{
    private const int MaxReasonLength = 500;
    private const int MaxPageSize = 100;
    private const string StaleMessage = "Cấu hình vừa được người khác thay đổi. Vui lòng tải lại trang rồi sửa lại.";

    public async Task<IReadOnlyList<SystemSettingDto>> ListAsync(
        string? group, string? role, string? search, CancellationToken cancellationToken = default)
    {
        var rows = await LoadRowsAsync(cancellationToken);
        var names = await LoadNamesAsync(rows.Values.Select(x => x.UpdatedByUserId), cancellationToken);
        var term = search?.Trim();
        return SystemSettingCatalog.All
            .Where(x => string.IsNullOrWhiteSpace(group) || x.Group == group.Trim())
            .Where(x => string.IsNullOrWhiteSpace(role) || x.AffectedRoles.Any(affected => affected.Code == role.Trim()))
            .Where(x => string.IsNullOrEmpty(term) || new[] { x.Key, x.Name, x.UsedFor }
                .Any(text => text.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .Select(x => ToDto(x, rows, names)).ToList();
    }

    public async Task<SystemSettingDto> UpdateAsync(
        int adminUserId, string key, UpdateSystemSettingRequestDto request, CancellationToken cancellationToken = default)
    {
        await (accessPolicy ?? AccessPolicy.Default(unitOfWork)).EnsureAsync(
            adminUserId, Permissions.Admin.SystemSettingManage,
            deniedMessage: "Chỉ quản trị viên đang hoạt động mới thực hiện được thao tác này.", cancellationToken: cancellationToken);
        var definition = Require(key);
        var reason = request.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > MaxReasonLength)
            throw new BadRequestException($"Hãy nhập lý do thay đổi, tối đa {MaxReasonLength} ký tự.");
        if (request.Value is not { } value || request.Version is not { } version)
            throw new BadRequestException("Hãy gửi đủ giá trị mới và phiên bản đang xem.");

        var rows = await LoadRowsAsync(cancellationToken);
        var current = rows[definition.Key];
        if (current.Version != version) throw new ConflictException(StaleMessage);
        if (current.Value == value) throw new BadRequestException("Giá trị mới giống giá trị đang dùng.");
        var (min, max) = AllowedRange(definition, rows);
        if (value < min || value > max)
            throw new BadRequestException($"{definition.Name}: giá trị phải từ {min} đến {max}.");

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var repository = unitOfWork.Repository<SystemSetting>();
            // GetByIdAsync trả entity được theo dõi nên EF so đúng Version cũ khi lưu; bản FindAsync thì không.
            var row = await repository.GetByIdAsync(current.Id, cancellationToken) ?? throw new NotFoundException("Cấu hình", key);
            if (row.Version != version) throw new ConflictException(StaleMessage);
            var now = DateTime.UtcNow;
            var before = new { row.Key, row.Value, row.Version };
            row.Value = value;
            row.Version = version + 1;
            row.UpdatedByUserId = adminUserId;
            row.UpdatedAt = now;
            repository.Update(row);
            await unitOfWork.Repository<SystemSettingHistory>().AddAsync(new SystemSettingHistory
            {
                SystemSettingId = row.Id, Version = row.Version, OldValue = before.Value, NewValue = value,
                Reason = reason, ChangedByUserId = adminUserId, ChangedAt = now
            }, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await audit.LogAsync(adminUserId, "SystemSettingUpdated", nameof(SystemSetting), row.Id,
                before, new { row.Key, row.Value, row.Version, reason }, cancellationToken);
            await unitOfWork.CommitTransactionAsync(cancellationToken);
            rows[definition.Key] = row;
        }
        catch
        {
            await unitOfWork.RollbackTransactionAsync(cancellationToken);
            throw;
        }

        return ToDto(definition, rows, await LoadNamesAsync([adminUserId], cancellationToken));
    }

    public async Task<PagedResult<SystemSettingHistoryDto>> GetHistoryAsync(
        string key, int pageIndex, int pageSize, CancellationToken cancellationToken = default)
    {
        var settingId = (await LoadRowsAsync(cancellationToken))[Require(key).Key].Id;
        pageIndex = Math.Max(1, pageIndex);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        var (items, total) = await unitOfWork.Repository<SystemSettingHistory>().GetPagedAsync(
            pageIndex, pageSize, x => x.SystemSettingId == settingId, query => query.OrderByDescending(x => x.Version),
            cancellationToken: cancellationToken);
        var names = await LoadNamesAsync(items.Select(x => x.ChangedByUserId), cancellationToken);
        return new PagedResult<SystemSettingHistoryDto>(items.Select(x => new SystemSettingHistoryDto
        {
            Version = x.Version, OldValue = x.OldValue, NewValue = x.NewValue, Reason = x.Reason,
            ChangedByName = NameOf(x.ChangedByUserId, names), ChangedAt = x.ChangedAt
        }).ToList(), total, pageIndex, pageSize);
    }

    private static SystemSettingDefinition Require(string key) =>
        SystemSettingCatalog.Find(key) ?? throw new NotFoundException("Cấu hình", key);

    /// <summary>Mọi khóa trong danh mục đều có dòng: seed lúc khởi động lỗi hoặc chưa chạy thì thêm tại đây.</summary>
    private async Task<Dictionary<string, SystemSetting>> LoadRowsAsync(CancellationToken cancellationToken)
    {
        var repository = unitOfWork.Repository<SystemSetting>();
        var rows = (await repository.GetAllAsync(cancellationToken)).ToDictionary(x => x.Key, StringComparer.Ordinal);
        if (SystemSettingCatalog.All.All(x => rows.ContainsKey(x.Key))) return rows;
        await seeder.SeedAsync(cancellationToken);
        return (await repository.GetAllAsync(cancellationToken)).ToDictionary(x => x.Key, StringComparer.Ordinal);
    }

    /// <summary>Số ngày nhắc trước luôn nhỏ hơn hạn sửa, dù Admin sửa khóa nào trong hai khóa.</summary>
    private static (int Min, int Max) AllowedRange(SystemSettingDefinition definition, IReadOnlyDictionary<string, SystemSetting> rows) =>
        definition.Key switch
        {
            SystemSettingKeys.MinorRevisionDeadlineDays =>
                (Math.Max(definition.Min, rows[SystemSettingKeys.MinorRevisionReminderDaysBefore].Value + 1), definition.Max),
            SystemSettingKeys.MinorRevisionReminderDaysBefore =>
                (definition.Min, Math.Min(definition.Max, rows[SystemSettingKeys.MinorRevisionDeadlineDays].Value - 1)),
            _ => (definition.Min, definition.Max)
        };

    private async Task<Dictionary<int, string?>> LoadNamesAsync(IEnumerable<int?> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.OfType<int>().Distinct().ToList();
        return ids.Count == 0
            ? []
            : (await unitOfWork.Repository<UserAccount>().FindAsync(x => ids.Contains(x.Id), cancellationToken: cancellationToken))
                .ToDictionary(x => x.Id, x => ModerationQueuePolicy.DisplayName(x));
    }

    private static string? NameOf(int? userId, IReadOnlyDictionary<int, string?> names) =>
        userId is { } id && names.TryGetValue(id, out var name) ? name : null;

    private static SystemSettingDto ToDto(SystemSettingDefinition definition, IReadOnlyDictionary<string, SystemSetting> rows,
        IReadOnlyDictionary<int, string?> names)
    {
        var row = rows[definition.Key];
        var (min, max) = AllowedRange(definition, rows);
        return new SystemSettingDto
        {
            Key = definition.Key, Group = definition.Group, GroupLabel = SystemSettingCatalog.GroupLabels[definition.Group],
            Name = definition.Name, Description = definition.DescribeWith(row.Value), UsedFor = definition.UsedFor,
            AffectedRoles = definition.AffectedRoles, Unit = definition.Unit, Value = row.Value, DefaultValue = definition.Default,
            Min = min, Max = max, Version = row.Version,
            HistoryCount = row.Version, // mỗi phiên bản, kể cả phiên bản 1, có đúng một dòng lịch sử
            UpdatedAt = row.UpdatedAt ?? row.CreatedAt, UpdatedByName = NameOf(row.UpdatedByUserId, names)
        };
    }
}
```

`APP/DependencyInjection.cs`, ngay sau dòng đăng ký `SystemSettingSeeder`:

```csharp
        services.AddScoped<Features.SystemSettings.Interfaces.ISystemSettingAdminService, Features.SystemSettings.Services.SystemSettingAdminService>();
```

- [ ] **Step 5: Tạo controller**

`API/Controllers/AdminSystemSettingsController.cs`:

```csharp
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.SystemSettings.DTOs;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;

namespace StoryPlatform.Api.Controllers;

/// <summary>Administrator xem và sửa cấu hình vận hành. Không tạo hay xóa được khóa.</summary>
[Route("api/v1/admin/system-settings")]
[HasPermission(Permissions.Admin.SystemSettingManage)]
public class AdminSystemSettingsController(ISystemSettingAdminService service) : BaseApiController
{
    /// <summary>Danh sách cấu hình; lọc theo nhóm, role chịu ảnh hưởng hoặc từ khóa.</summary>
    [HttpGet]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<SystemSettingDto>>>> List(
        [FromQuery] string? group, [FromQuery] string? role, [FromQuery] string? search, CancellationToken cancellationToken) =>
        HandleResult(await service.ListAsync(group, role, search, cancellationToken), "Lấy cấu hình hệ thống thành công.");

    /// <summary>Đổi giá trị một cấu hình; 409 khi phiên bản gửi lên đã cũ.</summary>
    [HttpPut("{key}")]
    public async Task<ActionResult<ApiResponse<SystemSettingDto>>> Update(
        string key, [FromBody] UpdateSystemSettingRequestDto request, CancellationToken cancellationToken) =>
        HandleResult(await service.UpdateAsync(GetCurrentUserId(), key, request, cancellationToken), "Đã cập nhật cấu hình.");

    /// <summary>Lịch sử thay đổi của một cấu hình, mới nhất trước.</summary>
    [HttpGet("{key}/history")]
    public async Task<ActionResult<ApiResponse<PagedResult<SystemSettingHistoryDto>>>> History(
        string key, [FromQuery] int pageIndex = 1, [FromQuery] int pageSize = 20, CancellationToken cancellationToken = default) =>
        HandleResult(await service.GetHistoryAsync(key, pageIndex, pageSize, cancellationToken), "Lấy lịch sử cấu hình thành công.");
}
```

- [ ] **Step 6: Chạy unit test, cập nhật snapshot phân quyền**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Features.SystemSettings|FullyQualifiedName~AccessControl"`
Expected: PASS.

Cập nhật snapshot (Bash): `UPDATE_AUTHZ_SNAPSHOT=1 dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~EndpointAuthorizationMatrixTests"`, rồi chạy lại `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Authorization"`.
Expected: PASS; `git diff` của file snapshot chỉ thêm ba khóa `AdminSystemSettingsController.*`, mỗi khóa chỉ có `Administrator`.

- [ ] **Step 7: Viết integration test**

`IT/Api/AdminSystemSettingsApiTests.cs`:

```csharp
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

/// <summary>Trang cấu hình hệ thống qua HTTP thật: phân quyền, khóa phiên bản, lịch sử và audit trên SQLite.</summary>
public sealed class AdminSystemSettingsApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Url = "/api/v1/admin/system-settings";

    [Fact]
    public async Task Admin_ListsUpdatesAndReadsHistory()
    {
        const string key = "Roadmap_MaxCategories";
        var admin = await factory.AddUserAsync(UserRole.Administrator);
        var client = factory.ClientFor(admin);

        Assert.Equal(18, (await AdminApi.GetDataAsync(client, Url)).GetArrayLength());
        var before = (await AdminApi.GetDataAsync(client, $"{Url}?search={key}"))[0];
        Assert.Equal((5, 1), (before.GetProperty("value").GetInt32(), before.GetProperty("version").GetInt32()));
        Assert.Equal("Moderator", before.GetProperty("affectedRoles")[0].GetProperty("code").GetString());

        var body = new { value = 7, version = 1, reason = "Lộ trình cần nhiều chủ đề hơn" };
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{Url}/{key}", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"{Url}/{key}", body with { value = 8 })).StatusCode);

        var after = (await AdminApi.GetDataAsync(client, $"{Url}?search={key}"))[0];
        Assert.Equal((7, 2, 2), (after.GetProperty("value").GetInt32(), after.GetProperty("version").GetInt32(), after.GetProperty("historyCount").GetInt32()));

        var history = await AdminApi.GetDataAsync(client, $"{Url}/{key}/history");
        Assert.Equal(2, history.GetProperty("totalCount").GetInt32());
        var latest = history.GetProperty("items")[0];
        Assert.Equal((5, 7, body.reason, admin.FullName), (latest.GetProperty("oldValue").GetInt32(), latest.GetProperty("newValue").GetInt32(),
            latest.GetProperty("reason").GetString(), latest.GetProperty("changedByName").GetString()));

        var audits = await factory.WithDbAsync(db => db.AuditLogs.AsNoTracking()
            .Where(x => x.Action == "SystemSettingUpdated" && x.ActorUserId == admin.Id).ToListAsync());
        Assert.Contains("\"Value\":5", Assert.Single(audits).BeforeState);
        Assert.Contains("\"Value\":7", audits[0].AfterState);
    }

    [Theory]
    [InlineData("Moderation_ClaimTimeoutHours", 25, HttpStatusCode.BadRequest)]
    [InlineData("MinorRevision_ReminderDaysBefore", 14, HttpStatusCode.BadRequest)]
    [InlineData("Khong_CoKhoaNay", 3, HttpStatusCode.NotFound)]
    public async Task Admin_InvalidChange_IsRejected(string key, int value, HttpStatusCode expected)
    {
        var client = await factory.ClientForNewUserAsync(UserRole.Administrator);
        Assert.Equal(expected, (await client.PutAsJsonAsync($"{Url}/{key}", new { value, version = 1, reason = "Thử" })).StatusCode);
    }

    [Theory]
    [InlineData(UserRole.Moderator)]
    [InlineData(UserRole.User)]
    [InlineData(UserRole.ContentCreator)]
    public async Task OtherRoles_AreForbidden(UserRole role) =>
        await AssertDenied(await factory.ClientForNewUserAsync(role), HttpStatusCode.Forbidden);

    [Fact]
    public async Task Anonymous_IsUnauthorized() => await AssertDenied(factory.CreateClient(), HttpStatusCode.Unauthorized);

    private static async Task AssertDenied(HttpClient client, HttpStatusCode expected)
    {
        const string key = "Moderation_ClaimTimeoutHours";
        Assert.Equal(expected, (await client.GetAsync(Url)).StatusCode);
        Assert.Equal(expected, (await client.GetAsync($"{Url}/{key}/history")).StatusCode);
        Assert.Equal(expected, (await client.PutAsJsonAsync($"{Url}/{key}", new { value = 3, version = 1, reason = "Thử" })).StatusCode);
    }
}
```

- [ ] **Step 8: Chạy integration test**

Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~AdminSystemSettingsApiTests"`
Expected: PASS, 8 test.

---

### Task 3: Hàng đợi kiểm duyệt dùng cấu hình (#1–#6)

**Việc này làm gì (nói dễ hiểu):** Thời gian giữ mục, thời gian xem để rà soát, khung ưu tiên bài gửi lại và hạn xử lý từng loại mục sẽ theo số Admin đặt. Câu báo lỗi cũng nói đúng số giờ thật, không còn ghi cứng "2 giờ".

**Cần thêm / còn thiếu:**
- Đã có: `ModerationQueuePolicy` giữ các số cố định, chín nơi kiểm tra "quá giờ giữ mục".
- Cần thêm: đọc sáu cấu hình #1–#6 ở các service này, câu báo theo số thật.
- Còn thiếu / ngoài phạm vi: mức ưu tiên Cao/Trung bình/Thấp và quyền nhận mục vẫn là quy tắc trong code.

**Files:**
- Modify: `APP/Features/Moderation/ModerationQueuePolicy.cs`; `APP/Features/Moderation/Services/{ModerationQueueService,ModerationSweepService,ModerationReviewViewService,GrayZoneWorkflowService,CreatorPublicationService,PublicStoryReviewService,PublicStoryReviewService.Decision}.cs`; `APP/Features/ContentReports/Services/ContentReportReviewService.cs`; `APP/Features/RoadmapTemplates/Services/RoadmapReviewService.cs`; `APP/Features/StoryRatings/Services/StoryRatingModerationService.cs`; `APP/Features/AccessControl/AccessConditions.cs:34,67`; `API/Controllers/ModerationQueueController.cs:61,67`
- Modify (chỉ chú thích): `API/Controllers/PublicStoryReviewController.cs:25`, `APP/Features/Moderation/DTOs/ModerationQueueDtos.cs:88`, `APP/Features/Moderation/Interfaces/{IModerationQueueService.cs:24,IModerationReviewViewService.cs:6,IModerationSweepService.cs:4-8}`, `DOMAIN/Entities/ModerationReviewView.cs:6`, `INFRA/BackgroundServices/ModerationSweepWorker.cs:17`
- Test: `UT/Features/Moderation/{ModerationQueueServiceTests,ModerationSweepServiceTests,ModerationReviewViewServiceTests}.cs`

**Interfaces:**
- Consumes: `ISystemSettingsProvider`, `SystemSettingKeys`, `StubSystemSettings` (Task 1).
- Produces: `ModerationQueuePolicy.SlaSettingKey(ModerationItemType) : string`, `.IsClaimExpired(ModerationItem, int claimHours, DateTime now) : bool`, `.ClaimExpiredMessage(int claimHours) : string`. Các constructor nhận thêm tham số cuối `ISystemSettingsProvider? settings = null`; `ContentReportReviewService._settings` được Task 4 dùng lại.

- [ ] **Step 1: Sửa và thêm test**

Trong `ModerationQueueServiceTests.cs`, thêm `using StoryPlatform.Application.Features.SystemSettings;` và `using StoryPlatform.UnitTests.Features.SystemSettings;`. Dòng 82 đổi thành:

```csharp
        Assert.Equal(slaHours, SystemSettingCatalog.Get(ModerationQueuePolicy.SlaSettingKey(type)).Default);
```

Thay cả test `Policy_ClaimAndReviewViewTimeoutsAreTwoHours` bằng:

```csharp
    [Fact]
    public void Policy_ClaimExpiry_UsesTheGivenHours()
    {
        var now = DateTime.UtcNow;
        var item = new ModerationItem { ClaimedAt = now.AddHours(-3) };
        Assert.True(ModerationQueuePolicy.IsClaimExpired(item, 3, now));
        Assert.False(ModerationQueuePolicy.IsClaimExpired(item, 4, now));
        Assert.True(ModerationQueuePolicy.IsClaimExpired(new ModerationItem(), 4, now));
        Assert.Equal("Mục đã quá 4 giờ kể từ lúc nhận và sẽ được trả về hàng đợi. Vui lòng nhận lại.",
            ModerationQueuePolicy.ClaimExpiredMessage(4));
    }

    private ModerationQueueService WithSettings(params (string Key, int Value)[] values) =>
        new(_unitOfWorkMock.Object, _auditLogWriterMock.Object, settings: new StubSystemSettings(values));

    [Theory]
    [InlineData(ModerationItemType.GrayZoneStory, 6)]
    [InlineData(ModerationItemType.ContentReport, 7)]
    [InlineData(ModerationItemType.PublicStoryReview, 8)]
    public async Task EnqueueAsync_UsesConfiguredSla(ModerationItemType type, int hours)
    {
        var sut = WithSettings((SystemSettingKeys.ModerationSlaGrayZoneHours, 6),
            (SystemSettingKeys.ModerationSlaContentReportHours, 7), (SystemSettingKeys.ModerationSlaDefaultHours, 8));
        var before = DateTime.UtcNow;

        var item = await sut.EnqueueAsync(new EnqueueModerationItemCommand { ItemType = type, StoryId = 4, CreatedByUserId = 8 });

        Assert.InRange(item.SlaDueAt!.Value, before.AddHours(hours), DateTime.UtcNow.AddHours(hours));
    }

    [Fact]
    public async Task OpenAsync_UsesConfiguredClaimTimeout_InCheckAndMessageAndExpiry()
    {
        var item = PendingItem();
        item.Status = ModerationItemStatus.Claimed;
        item.ClaimedByUserId = _moderatorA.Id;
        item.ClaimedAt = DateTime.UtcNow.AddHours(-3);
        _itemRepoMock.Setup(r => r.GetByIdAsync(item.Id, It.IsAny<CancellationToken>())).ReturnsAsync(item);

        var opened = await WithSettings((SystemSettingKeys.ModerationClaimTimeoutHours, 4)).OpenAsync(_moderatorA.Id, item.Id);
        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            WithSettings((SystemSettingKeys.ModerationClaimTimeoutHours, 3)).OpenAsync(_moderatorA.Id, item.Id));

        Assert.Equal(item.ClaimedAt.Value.AddHours(4), opened.ClaimExpiresAt);
        Assert.StartsWith("Mục đã quá 3 giờ", error.Message);
    }
```

Trong `ListAsync_RecentResubmission_IsBoostedOnlyForPreviousModeratorFor24Hours`, xóa dòng `Assert.Equal(TimeSpan.FromHours(24), ModerationQueuePolicy.ResubmissionPriorityWindow);` và thêm vào cuối test:

```csharp
        await WithSettings((SystemSettingKeys.ModerationResubmissionPriorityHours, 48)).ListAsync(_moderatorA.Id, new ModerationQueueQueryDto());
        Assert.Equal(new[] { 1, 2 }, capturedOrder!(items).Select(item => item.Id));

        boosted.CreatedAt = DateTime.UtcNow.AddMinutes(-1);
        await WithSettings((SystemSettingKeys.ModerationResubmissionPriorityHours, 0)).ListAsync(_moderatorA.Id, new ModerationQueueQueryDto());
        Assert.Equal(new[] { 2, 1 }, capturedOrder!(items).Select(item => item.Id));
```

`ModerationSweepServiceTests.cs` (thêm hai `using` như trên):

```csharp
    [Theory]
    [InlineData(4, 0)]
    [InlineData(3, 1)]
    public async Task ReleaseExpiredClaimsAsync_UsesConfiguredTimeout(int hours, int released)
    {
        var item = ClaimedItem(1, 11);
        item.ClaimedAt = DateTime.UtcNow.AddMinutes(-190);
        ReturnItems(item);
        var sut = new ModerationSweepService(_unitOfWorkMock.Object, _notificationServiceMock.Object,
            new StubSystemSettings((SystemSettingKeys.ModerationClaimTimeoutHours, hours)));

        Assert.Equal(released, await sut.ReleaseExpiredClaimsAsync());
    }
```

`ModerationReviewViewServiceTests.cs` (thêm hai `using` như trên):

```csharp
    [Fact]
    public async Task GrantAsync_UsesConfiguredLifetime()
    {
        ReturnStory(published: true);
        var sut = new ModerationReviewViewService(_unitOfWorkMock.Object, _auditLogWriterMock.Object,
            settings: new StubSystemSettings((SystemSettingKeys.ModerationReviewViewHours, 5)));

        var view = await sut.GrantAsync(11, new GrantReviewViewRequestDto { StoryId = 10, SourceTab = "published_content" });

        Assert.Equal(view.GrantedAt.AddHours(5), view.ExpiresAt);
    }
```

- [ ] **Step 2: Chạy test để thấy thất bại**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ModerationQueueServiceTests|FullyQualifiedName~ModerationSweepServiceTests|FullyQualifiedName~ModerationReviewViewServiceTests"`
Expected: lỗi biên dịch vì chưa có `SlaSettingKey` và tham số `settings`.

- [ ] **Step 3: Đổi `ModerationQueuePolicy`**

Xóa `ClaimTimeout`, `ReviewViewLifetime`, `ResubmissionPriorityWindow`, `GetSla`. Thêm `using StoryPlatform.Application.Features.SystemSettings;`, sửa chú thích lớp thành "Quy tắc của hàng đợi kiểm duyệt; các mốc thời gian do Admin cấu hình (SystemSettingCatalog)." và thêm:

```csharp
    /// <summary>Quá số giờ này kể từ lúc nhận mà chưa quyết định thì mục tự trả về hàng đợi.</summary>
    /// <param name="claimHours">Giá trị của <see cref="SystemSettingKeys.ModerationClaimTimeoutHours"/>.</param>
    public static bool IsClaimExpired(ModerationItem item, int claimHours, DateTime now) =>
        item.ClaimedAt is not { } claimedAt || claimedAt.AddHours(claimHours) <= now;

    public static string ClaimExpiredMessage(int claimHours) =>
        $"Mục đã quá {claimHours} giờ kể từ lúc nhận và sẽ được trả về hàng đợi. Vui lòng nhận lại.";

    /// <summary>Khóa cấu hình hạn xử lý (giờ) của một loại mục.</summary>
    public static string SlaSettingKey(ModerationItemType itemType) => itemType switch
    {
        ModerationItemType.GrayZoneStory => SystemSettingKeys.ModerationSlaGrayZoneHours,
        ModerationItemType.ContentReport => SystemSettingKeys.ModerationSlaContentReportHours,
        _ => SystemSettingKeys.ModerationSlaDefaultHours
    };
```

- [ ] **Step 4: Cấp provider cho các service**

Mỗi file sửa dưới đây thêm:

```csharp
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;
using StoryPlatform.Application.Features.SystemSettings.Services;
```

Với `ModerationQueueService`, `ModerationSweepService`, `ModerationReviewViewService`, `PublicStoryReviewService`, `ContentReportReviewService`, `RoadmapReviewService`, `StoryRatingModerationService` (constructor thường): thêm tham số **cuối** `ISystemSettingsProvider? settings = null`, trường và phép gán:

```csharp
    private readonly ISystemSettingsProvider _settings;
    // trong constructor:
        _settings = settings ?? new SystemSettingsProvider(unitOfWork);
```

Với `GrayZoneWorkflowService` và `CreatorPublicationService` (primary constructor): thêm tham số cuối như trên và trường:

```csharp
    private readonly ISystemSettingsProvider _settings = settings ?? new SystemSettingsProvider(uow);
```

- [ ] **Step 5: Đổi từng nơi dùng**

`ModerationQueueService.cs`:

```csharp
// EnqueueAsync: thêm trước `var item = new ModerationItem`
        var slaHours = await _settings.GetIntAsync(ModerationQueuePolicy.SlaSettingKey(command.ItemType), cancellationToken);
// và trong initializer
            SlaDueAt = DateTime.UtcNow.AddHours(slaHours)

// ListAsync, dòng 106
        var resubmissionCutoff = now.AddHours(
            -await _settings.GetIntAsync(SystemSettingKeys.ModerationResubmissionPriorityHours, cancellationToken));
// dòng 169
        var claimHours = await _settings.GetIntAsync(SystemSettingKeys.ModerationClaimTimeoutHours, cancellationToken);
        var summaries = items.Select(item => MapSummary(item, now, claimHours)).ToList();

// ClaimAsync, dòng 329
        var claimed = MapDetail(item, now, await _settings.GetIntAsync(SystemSettingKeys.ModerationClaimTimeoutHours, cancellationToken));

// OpenAsync, thay khối kiểm tra dòng 369-373
        var claimHours = await _settings.GetIntAsync(SystemSettingKeys.ModerationClaimTimeoutHours, cancellationToken);
        if (ModerationQueuePolicy.IsClaimExpired(item, claimHours, now))
        {
            // Tác vụ quét nền có thể chưa kịp trả mục về hàng đợi; vẫn không cho đọc khi đã quá thời gian giữ.
            throw new ConflictException(ModerationQueuePolicy.ClaimExpiredMessage(claimHours));
        }
// dòng 393
        var opened = MapDetail(item, now, claimHours);

// MapSummary, MapDetail, FillSummary: thêm tham số cuối `int claimHours`, truyền tiếp xuống FillSummary; dòng 522-524
        dto.ClaimExpiresAt = item.Status == ModerationItemStatus.Claimed && item.ClaimedAt != null
            ? item.ClaimedAt.Value.AddHours(claimHours)
            : null;
```

`ModerationSweepService.cs:23`:

```csharp
        var threshold = DateTime.UtcNow.AddHours(
            -await _settings.GetIntAsync(SystemSettingKeys.ModerationClaimTimeoutHours, cancellationToken));
```

`ModerationReviewViewService.cs:67` (và chú thích dòng 47 đổi "2 giờ tính từ" thành "thời hạn tính từ"):

```csharp
                ExpiresAt = now.AddHours(await _settings.GetIntAsync(SystemSettingKeys.ModerationReviewViewHours, cancellationToken))
```

`ContentReportReviewService.cs:199-204`, `PublicStoryReviewService.cs:140-144`, `StoryRatingModerationService.cs:397-401`, cùng một dạng thay cho khối `if (item.ClaimedAt == null || ...)`:

```csharp
        var claimHours = await _settings.GetIntAsync(SystemSettingKeys.ModerationClaimTimeoutHours, cancellationToken);
        if (ModerationQueuePolicy.IsClaimExpired(item, claimHours, DateTime.UtcNow))
        {
            throw new ConflictException(ModerationQueuePolicy.ClaimExpiredMessage(claimHours));
        }
```

`PublicStoryReviewService.Decision.cs:380-384`:

```csharp
                var claimHours = await _settings.GetIntAsync(SystemSettingKeys.ModerationClaimTimeoutHours, cancellationToken);
                if (ModerationQueuePolicy.IsClaimExpired(fresh, claimHours, now))
                {
                    throw new ConflictException(ModerationQueuePolicy.ClaimExpiredMessage(claimHours));
                }
```

`RoadmapReviewService.cs`:

```csharp
// dòng 98
            ClaimExpiresAt = context.Item.ClaimedAt!.Value.AddHours(
                await _settings.GetIntAsync(SystemSettingKeys.ModerationClaimTimeoutHours, cancellationToken))
// dòng 181-185
        var claimHours = await _settings.GetIntAsync(SystemSettingKeys.ModerationClaimTimeoutHours, cancellationToken);
        if (ModerationQueuePolicy.IsClaimExpired(item, claimHours, DateTime.UtcNow))
        {
            throw new ForbiddenException($"Lượt nhận mục đã quá {claimHours} giờ; hãy nhận lại mục từ hàng đợi.");
        }
```

`GrayZoneWorkflowService.cs:146-149`:

```csharp
        var claimHours = await _settings.GetIntAsync(SystemSettingKeys.ModerationClaimTimeoutHours, ct);
        if (item.ItemType != ModerationItemType.GrayZoneStory || item.Status != ModerationItemStatus.Claimed
            || item.ClaimedByUserId != userId || ModerationQueuePolicy.IsClaimExpired(item, claimHours, DateTime.UtcNow)
            || item.CreatedByUserId == userId) throw new ForbiddenException("VALID_MODERATION_CLAIM_REQUIRED");
```

`CreatorPublicationService.cs:414-416`:

```csharp
            var claimHours = await _settings.GetIntAsync(SystemSettingKeys.ModerationClaimTimeoutHours, ct);
            if (item.Status != ModerationItemStatus.Claimed || item.ClaimedByUserId != userId ||
                ModerationQueuePolicy.IsClaimExpired(item, claimHours, DateTime.UtcNow) ||
                item.RowVersion != input.RowVersion) throw new ConflictException("STALE_REMOVAL_DECISION");
```

`ModerationQueueController.cs:67` (dùng thời hạn thật của quyền trả về, kể cả khi dùng lại quyền cũ):

```csharp
        return HandleResult(result, $"Đã cấp quyền xem trong {(result.ExpiresAt - result.GrantedAt).TotalHours:0} giờ.");
```

`AccessConditions.cs:67`:

```csharp
        [ClaimedBySelf] = "Chỉ trên mục do chính mình nhận, còn trong thời gian giữ",
```

Các chú thích ở danh sách "chỉ chú thích" và `AccessConditions.cs:34`, `ModerationQueueController.cs:61`: thay "2 giờ" bằng "thời gian giữ mục Admin cấu hình" (mục đã nhận) hoặc "thời hạn Admin cấu hình" (quyền xem để rà soát).

- [ ] **Step 6: Chạy test**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Moderation|FullyQualifiedName~ContentReports|FullyQualifiedName~RoadmapTemplates|FullyQualifiedName~StoryRatings|FullyQualifiedName~AccessControl"`
Expected: PASS. `ContentReportGapTests.ClaimOlderThanTwoHours_ThrowsConflict` giữ nguyên câu "quá 2 giờ" và vẫn đạt.

Run: `git grep -nE "ClaimTimeout\b|ReviewViewLifetime|ResubmissionPriorityWindow|GetSla\(|quá 2 giờ" -- "src/Core/*.cs"`
Expected: không còn kết quả.

---

### Task 4: Sửa lỗi nhẹ và AI gợi ý dùng cấu hình (#7–#11)

**Việc này làm gì (nói dễ hiểu):** Hạn sửa truyện bị báo lỗi nhẹ, ngày nhắc trước hạn, số lượt xin AI gợi ý, số lần tạo lại ảnh và thời gian chờ AI sẽ theo số Admin đặt trên trang. Trước đây muốn đổi phải sửa file cấu hình rồi khởi động lại.

**Cần thêm / còn thiếu:**
- Đã có: `MinorRevisionOptions` và `AiFixOptions` đọc từ `appsettings`.
- Cần thêm: bốn service đọc từ DB thay cho hai lớp options.
- Còn thiếu / ngoài phạm vi: hai lớp options được giữ lại, chỉ còn seeder ở Task 1 dùng.

**Files:**
- Modify: `APP/Features/ContentReports/Services/ContentReportReviewService.cs:29,51,60,104`, `APP/Features/ContentReports/Services/ContentReportReviewService.Decision.cs:267`, `APP/Features/Moderation/Services/MinorRevisionSweepService.cs`, `APP/Features/Moderation/Services/ModerationFindingSuggestionService.cs`, `APP/Features/MediaGeneration/Services/MediaGenerationService.cs:60,89,95`, `APP/Features/MediaGeneration/Services/MediaGenerationService.FindingImages.cs:26,78`, `APP/Features/Moderation/{MinorRevisionOptions,AiFixOptions}.cs` (chú thích)
- Test: `UT/Features/ContentReports/ContentReportReviewServiceTests.cs:1583`, `UT/Features/Moderation/MinorRevisionSweepServiceTests.cs:37,94`, `UT/Features/Moderation/ModerationFindingSuggestionServiceTests.cs:630`, `UT/MediaGenerationServiceTests.cs:2886`

**Interfaces:**
- Consumes: `ISystemSettingsProvider`, `StubSystemSettings` (Task 1); `ContentReportReviewService._settings` (Task 3).
- Produces: `MinorRevisionSweepService`, `ModerationFindingSuggestionService`, `MediaGenerationService` bỏ tham số options, có tham số cuối `ISystemSettingsProvider? settings = null`. `ContentReportReviewService` bỏ `minorRevisionOptions`.

- [ ] **Step 1: Sửa và thêm test**

Các file test dưới đây thêm `using StoryPlatform.Application.Features.SystemSettings;` và `using StoryPlatform.UnitTests.Features.SystemSettings;`.

`ContentReportReviewServiceTests.DecideStoryAsync_RequestEdit_UsesConfiguredDeadlineDays`, đổi dòng tạo `sut`:

```csharp
        var sut = new ContentReportReviewService(_h.UnitOfWork.Object, _h.Audit.Object, _h.Notifications.Object,
            _consequences.Object, settings: new StubSystemSettings((SystemSettingKeys.MinorRevisionDeadlineDays, 7)));
```

`MinorRevisionSweepServiceTests`, đổi `Sut` và `SendReminders_ReminderDaysZero_NeverSends`, thêm hai test:

```csharp
    private MinorRevisionSweepService Sut(params (string Key, int Value)[] settings) =>
        new(_h.UnitOfWork.Object, _h.Notifications.Object, _h.Audit.Object,
            notificationPublisher: _publisher.Object, settings: new StubSystemSettings(settings));

    [Fact]
    public async Task SendReminders_ReminderDaysZero_NeverSends()
    {
        KeptPublicItem(Now.AddHours(1));
        Assert.Equal(0, await Sut((SystemSettingKeys.MinorRevisionReminderDaysBefore, 0)).SendRemindersAsync(Now));
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task SendReminders_UsesConfiguredDays()
    {
        KeptPublicItem(Now.AddDays(5));
        Assert.Equal(1, await Sut((SystemSettingKeys.MinorRevisionReminderDaysBefore, 6)).SendRemindersAsync(Now));
    }

    [Fact]
    public async Task SendReminders_ReminderNotBelowDeadline_IsClamped()
    {
        // Hai Admin sửa hai khóa cùng lúc có thể để lại cặp sai: hạn 3, nhắc trước 10 thì chỉ nhắc khi còn 2 ngày.
        KeptPublicItem(Now.AddDays(5));
        Assert.Equal(0, await Sut((SystemSettingKeys.MinorRevisionDeadlineDays, 3), (SystemSettingKeys.MinorRevisionReminderDaysBefore, 10)).SendRemindersAsync(Now));
    }
```

`ModerationFindingSuggestionServiceTests`: dòng 630 đang truyền `new AiFixOptions { MaxAttemptsPerFinding = 1 }` theo vị trí, đổi thành `settings: new StubSystemSettings((SystemSettingKeys.AiFixMaxAttemptsPerFinding, 1))`. Thêm vào lớp test của `CreateAsync` (kế thừa `SuggestionHarnessBase`):

```csharp
    [Fact]
    public async Task Create_UsesConfiguredAttemptsAndTimeBudget()
    {
        var sut = new ModerationFindingSuggestionService(H.UnitOfWork.Object, Ai.Object, H.Audit.Object, settings: new StubSystemSettings(
            (SystemSettingKeys.AiFixMaxAttemptsPerFinding, 1), (SystemSettingKeys.AiFixExecutionBudgetSeconds, 30)));

        await sut.CreateAsync(Creator, StoryId, FindingId);
        await Assert.ThrowsAsync<ConflictException>(() => sut.CreateAsync(Creator, StoryId, FindingId));

        Assert.Equal((1, 1), ((await sut.ListAsync(Creator, StoryId, FindingId)).AttemptsUsed, (await sut.ListAsync(Creator, StoryId, FindingId)).AttemptsMax));
        Ai.Verify(x => x.RewriteFragmentAsync(It.Is<RewriteFragmentRequest>(r => r.ExecutionBudgetSeconds == 30), It.IsAny<CancellationToken>()), Times.Once);
    }
```

`MediaGenerationServiceTests`, thêm sau `FindingImageOptions_ListsTheDraftScenesBeats_WithAttempts`:

```csharp
    [Fact]
    public async Task FindingImageOptions_UsesConfiguredLimit()
    {
        var store = Seed(); var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var (finding, _) = SeedImageFinding(store);
        store.Seed(new SystemSetting { Id = 1, Key = SystemSettingKeys.AiFixMaxImageRegenerationsPerFinding, Value = 4 });

        Assert.Equal(4, (await service.GetFindingImageOptionsAsync(1, 1, finding.Id)).AttemptsMax);
    }
```

- [ ] **Step 2: Chạy test để thấy thất bại**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~MinorRevision|FullyQualifiedName~FindingSuggestion|FullyQualifiedName~FindingImage|FullyQualifiedName~ContentReportReview"`
Expected: lỗi biên dịch vì các constructor chưa có `settings`.

- [ ] **Step 3: Đổi `ContentReportReviewService`**

Xóa trường `_minorRevision`, tham số `minorRevisionOptions` và phép gán. Đổi hai nơi dùng:

```csharp
// GetDetailAsync, dòng 104
            MinorRevisionDeadlineDays = await _settings.GetIntAsync(SystemSettingKeys.MinorRevisionDeadlineDays, cancellationToken),
// Decision.cs, dòng 267 (thêm using StoryPlatform.Application.Features.SystemSettings;)
        DateTime? revisionDueAt = keptPublic
            ? now.AddDays(await _settings.GetIntAsync(SystemSettingKeys.MinorRevisionDeadlineDays, cancellationToken))
            : null;
```

- [ ] **Step 4: Đổi `MinorRevisionSweepService`**

Bỏ tham số `MinorRevisionOptions options`, thêm tham số cuối `ISystemSettingsProvider? settings = null` và ba `using` như Task 3. Thêm:

```csharp
    private readonly ISystemSettingsProvider _settings = settings ?? new SystemSettingsProvider(uow);

    /// <summary>Luôn nhỏ hơn hạn sửa, kể cả khi hai khóa bị sửa cùng lúc thành cặp không hợp lệ.</summary>
    private async Task<int> ReminderDaysAsync(CancellationToken ct) => Math.Min(
        await _settings.GetIntAsync(SystemSettingKeys.MinorRevisionReminderDaysBefore, ct),
        await _settings.GetIntAsync(SystemSettingKeys.MinorRevisionDeadlineDays, ct) - 1);
```

Trong `SendRemindersAsync`:

```csharp
        var days = await ReminderDaysAsync(ct);
        // ...
        return await ProcessEachAsync(candidates, (id, storyId, notices) => RemindOneAsync(id, storyId, days, utcNow, notices, ct), ct);
```

`RemindOneAsync` nhận thêm `int reminderDays` sau `storyId`; điều kiện cuối thành `|| due > utcNow.AddDays(reminderDays))`.

- [ ] **Step 5: Đổi `ModerationFindingSuggestionService`**

Bỏ tham số `AiFixOptions? options` và trường `_options`; thêm tham số cuối `ISystemSettingsProvider? settings = null`, ba `using`, trường `_settings` như Step 4. Đổi bốn nơi dùng:

```csharp
// CreateAsync, dòng 47
        if (await CountAttemptsAsync(finding.Id, ct) >= await _settings.GetIntAsync(SystemSettingKeys.AiFixMaxAttemptsPerFinding, ct))
// dòng 58
        var budget = await _settings.GetIntAsync(SystemSettingKeys.AiFixExecutionBudgetSeconds, ct);
// ListAsync, dòng 109
            AttemptsMax = await _settings.GetIntAsync(SystemSettingKeys.AiFixMaxAttemptsPerFinding, ct),
// SaveAsync, dòng 198
        var max = await _settings.GetIntAsync(SystemSettingKeys.AiFixMaxAttemptsPerFinding, ct);
```

- [ ] **Step 6: Đổi `MediaGenerationService`**

Thay trường `_aiFix`, tham số `aiFixOptions` và phép gán bằng:

```csharp
    private readonly StoryPlatform.Application.Features.SystemSettings.Interfaces.ISystemSettingsProvider _settings;
    // tham số cuối của constructor
        StoryPlatform.Application.Features.SystemSettings.Interfaces.ISystemSettingsProvider? settings = null)
    // trong constructor
        _settings = settings ?? new StoryPlatform.Application.Features.SystemSettings.Services.SystemSettingsProvider(unitOfWork);
```

`MediaGenerationService.FindingImages.cs` (thêm `using StoryPlatform.Application.Features.SystemSettings;`):

```csharp
// dòng 26
        var max = await _settings.GetIntAsync(SystemSettingKeys.AiFixMaxImageRegenerationsPerFinding, ct);
// dòng 78
        if (await CountFindingRegenerationsAsync(findingId, ct)
            >= await _settings.GetIntAsync(SystemSettingKeys.AiFixMaxImageRegenerationsPerFinding, ct))
```

- [ ] **Step 7: Ghi rõ vai trò còn lại của hai lớp options**

Thêm vào cuối `<summary>` của `MinorRevisionOptions` và `AiFixOptions`:

```csharp
/// Chỉ dùng làm giá trị ban đầu khi SystemSettingSeeder tạo cấu hình trong DB; sau đó Admin sửa trên trang cấu hình hệ thống.
```

- [ ] **Step 8: Chạy test**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~MinorRevision|FullyQualifiedName~FindingSuggestion|FullyQualifiedName~AiFixOptions|FullyQualifiedName~MediaGenerationServiceTests|FullyQualifiedName~ContentReports"`
Expected: PASS.

Run: `git grep -nE "MinorRevisionOptions|AiFixOptions" -- "src/Core/*.cs"`
Expected: chỉ còn hai file options, hai file `DependencyInjection.cs` và `SystemSettingSeeder.cs`.

---

### Task 5: Hạn khiếu nại lưu theo từng sự kiện (#12)

**Việc này làm gì (nói dễ hiểu):** Khi tạo sự kiện, hệ thống chép hạn khiếu nại đang cấu hình vào chính sự kiện đó. Admin đổi số sau này chỉ áp dụng cho sự kiện mới. Người đang trong hạn khiếu nại không bị mất quyền, và giải thưởng không mở sớm.

**Cần thêm / còn thiếu:**
- Đã có: `EventAppealWindow` với hằng 48 giờ, dùng ở sáu service sự kiện.
- Cần thêm: cột `events.AppealWindowHours`, chép giá trị lúc tạo và nhân bản, mọi phép tính hạn đọc từ sự kiện.
- Còn thiếu / ngoài phạm vi: không có màn sửa hạn riêng cho một sự kiện.

**Files:**
- Modify: `DOMAIN/Entities/Events/EventEntities.cs:7`, `INFRA/Persistence/Configurations/Events/EventConfigurations.cs:22`, `APP/Features/Events/Services/{EventAppealWindow,EventManagementService,EventManagementService.Activities,EventParticipationService,EventParticipationService.Activities,EventResultSweepService,EventResultsQueryService,EventRewardService,EventRewardService.Activities}.cs`, `APP/Features/Events/DTOs/EventDtos.cs:131` (chú thích), `APP/Features/SystemSettings/SystemSettingCatalog.cs`
- Create: migration `AddEventAppealWindowHours`
- Test: `UT/Features/Events/EventWorkflowRegressionTests.cs`, `UT/Features/Events/EventManagementTests.cs`, `UT/Features/Events/ActivityBasedEventTests.cs`

**Interfaces:**
- Consumes: `ISystemSettingsProvider`, `SystemSettingKeys.EventAppealWindowHours`, `StubSystemSettings`.
- Produces: `Event.DefaultAppealWindowHours = 48`, `Event.AppealWindowHours`; `EventAppealWindow.HoursOf(Event?)`, `.ResultsDeadline(Event) : DateTime?`, `.DeadlineFor(EventParticipation?, Event?)`, `.GetLatestOpenDeadlineAsync(IUnitOfWork, Event, DateTime, CancellationToken)`, `.EnsureNoOpenWindowAsync(IUnitOfWork, Event, DateTime, CancellationToken)`. `EventManagementService` có tham số cuối `ISystemSettingsProvider? settings = null`.

- [ ] **Step 1: Viết test**

`EventManagementTests.cs` (thêm `using StoryPlatform.Application.Features.SystemSettings;` và `using StoryPlatform.UnitTests.Features.SystemSettings;`):

```csharp
    [Fact]
    public async Task CreateEvent_SnapshotsTheConfiguredAppealWindow_AndLaterChangesDoNotTouchIt()
    {
        var store = new InMemoryUnitOfWork();
        store.Seed(new ContentCategory { Id = 1, IsActive = true });
        var now = DateTime.UtcNow;
        CreateEventRequestDto Request(string title) => new()
        {
            Title = title, Description = "Mô tả", MainCategoryId = 1, ConfigVersion = EventConfigVersion.ActivityBased,
            OpensAt = now, ClosesAt = now.AddDays(3),
            Activities = [new UpsertEventActivityDto { ActivityType = EventActivityType.Submission, AllowedAudience = EventAudience.Creator, RegistrationStartAt = now, RegistrationEndAt = now.AddDays(1), StartAt = now, EndAt = now.AddDays(2) }]
        };
        EventManagementService Service(int hours) => new(store, _audit.Object,
            settings: new StubSystemSettings((SystemSettingKeys.EventAppealWindowHours, hours)));

        var first = await Service(72).CreateEventAsync(9, Request("Trước khi đổi"));
        var second = await Service(24).CreateEventAsync(9, Request("Sau khi đổi"));
        await Service(24).UpdateEventAsync(9, first.Id, Request("Sửa nội dung"));

        int Hours(int id) => store.Items<Event>().Single(x => x.Id == id).AppealWindowHours;
        Assert.Equal((72, 24), (Hours(first.Id), Hours(second.Id)));
    }
```

`ActivityBasedEventTests.CloneLegacyDraftToActivityBased_MapsCompatibleFields_AndReportsUnmappedWarnings`: đổi dòng tạo `svc` và thêm một assert ngay sau dòng `var cloned = ...` (thêm hai `using` như trên):

```csharp
        var svc = new EventManagementService(_uow, _audit.Object,
            settings: new StubSystemSettings((SystemSettingKeys.EventAppealWindowHours, 36)));
        var cloned = await svc.CloneLegacyDraftToActivityBasedAsync(9, 1);
        Assert.Equal(36, _uow.Items<Event>().Single(x => x.Id == cloned.Draft.Id).AppealWindowHours);
```

`EventWorkflowRegressionTests.cs`, sau `CreateAppeal_AfterFortyEightHours_RejectsRequest`:

```csharp
    [Theory]
    [InlineData(72, 49, true)]
    [InlineData(24, 25, false)]
    public async Task CreateAppeal_UsesTheEventsOwnWindow(int windowHours, int hoursSinceVerification, bool allowed)
    {
        store.Seed(new Event { Id = 1, Status = EventStatus.Published, AppealWindowHours = windowHours });
        store.Seed(new EventParticipation { Id = 3, EventId = 1, UserId = 50,
            Status = EventParticipationStatus.VerificationFailed, VerifiedAt = now.AddHours(-hoursSinceVerification) });
        // Giá trị cấu hình hiện tại không được ảnh hưởng tới sự kiện đã tạo.
        store.Seed(new SystemSetting { Key = SystemSettingKeys.EventAppealWindowHours, Value = 48 });
        var service = new EventParticipationService(store, audit);
        var request = new CreateAppealRequestDto { ParticipationId = 3, ReasonText = "Kiểm tra lại kết quả." };

        if (allowed)
            Assert.NotNull(await service.CreateAppealAsync(50, 1, request));
        else
            Assert.Contains($"{windowHours} giờ", (await Assert.ThrowsAsync<ConflictException>(() => service.CreateAppealAsync(50, 1, request))).Message);
        Assert.Equal(now.AddHours(windowHours - hoursSinceVerification), Assert.Single(await service.ListMyParticipationsAsync(50)).AppealDeadlineAt);
    }

    [Fact]
    public async Task ApproveAwards_WaitsForTheEventsOwnWindow()
    {
        store.Seed(new Event { Id = 1, Status = EventStatus.Published, ScoringMode = EventScoringMode.MissionCompletion, AppealWindowHours = 72 });
        store.Seed(new EventTrack { Id = 2, EventId = 1, TrackType = EventTrackType.Parent, ExecutionEndAt = now.AddDays(-3) });
        store.Seed(new EventParticipation { Id = 3, EventId = 1, UserId = 50, TrackId = 2,
            Status = EventParticipationStatus.VerificationFailed, VerifiedAt = now.AddHours(-49) });

        var error = await Assert.ThrowsAsync<ConflictException>(() => new EventRewardService(store, audit).ApproveAwardsAsync(9, 1));
        Assert.Contains("hạn khiếu nại", error.Message);
    }
```

File này thêm `using StoryPlatform.Application.Features.SystemSettings;`.

- [ ] **Step 2: Chạy test để thấy thất bại**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Features.Events"`
Expected: lỗi biên dịch vì `Event` chưa có `AppealWindowHours`.

- [ ] **Step 3: Thêm cột**

`EventEntities.cs`, trong `Event`:

```csharp
    public const int DefaultAppealWindowHours = 48;

    /// <summary>Hạn khiếu nại (giờ), chép từ cấu hình lúc tạo; đổi cấu hình sau đó không ảnh hưởng sự kiện này.</summary>
    public int AppealWindowHours { get; set; } = DefaultAppealWindowHours;
```

`EventConfigurations.cs`, trong `EventConfiguration`:

```csharp
        builder.Property(x => x.AppealWindowHours)
            .HasDefaultValue(Event.DefaultAppealWindowHours).HasSentinel(Event.DefaultAppealWindowHours);
```

`SystemSettingCatalog.cs`: ở mục `EventAppealWindowHours`, thay số mặc định `48` bằng `Event.DefaultAppealWindowHours` và thêm `using StoryPlatform.Domain.Entities;`.

- [ ] **Step 4: Đổi `EventAppealWindow`**

Xóa `Hours` và `DeadlineFor` cũ, thay bằng:

```csharp
    public static int HoursOf(Event? ev) => ev?.AppealWindowHours ?? Event.DefaultAppealWindowHours;

    /// <summary>Hạn khiếu nại kết quả của sự kiện theo hoạt động; null khi chưa công bố kết quả.</summary>
    public static DateTime? ResultsDeadline(Event ev) => ev.ResultsPublishedAt?.AddHours(ev.AppealWindowHours);

    public static DateTime? DeadlineFor(EventParticipation? participation, Event? ev) =>
        participation?.Status == EventParticipationStatus.VerificationFailed
            ? participation.VerifiedAt?.AddHours(HoursOf(ev))
            : null;
```

Hai hàm còn lại nhận `Event ev` thay cho `int eventId`:

```csharp
    public static async Task<DateTime?> GetLatestOpenDeadlineAsync(IUnitOfWork uow, Event ev, DateTime now, CancellationToken ct)
    {
        var eventId = ev.Id;
        var cutoff = now.AddHours(-ev.AppealWindowHours);
        // phần truy vấn failed, resolved, rejected giữ nguyên
        return failed.Where(p => !resolvedOrIneligible.Contains(p.Id)).Select(p => DeadlineFor(p, ev)).Max();
    }

    public static async Task EnsureNoOpenWindowAsync(IUnitOfWork uow, Event ev, DateTime now, CancellationToken ct)
    {
        var latestDeadline = await GetLatestOpenDeadlineAsync(uow, ev, now, ct);
        // phần ném ConflictException giữ nguyên
    }
```

- [ ] **Step 5: Đổi các nơi dùng**

| Nơi | Thành |
|---|---|
| `EventManagementService.Activities.cs:352` | `? EventAppealWindow.ResultsDeadline(ev)` |
| `EventManagementService.cs:596` | `if (EventAppealWindow.ResultsDeadline(ev) is { } appealDeadline && DateTime.UtcNow < appealDeadline)` |
| `EventManagementService.cs:615`, `EventRewardService.cs:379` | `await EventAppealWindow.EnsureNoOpenWindowAsync(_uow, ev, DateTime.UtcNow, ct);` |
| `EventManagementService.cs:757` | `? EventAppealWindow.ResultsDeadline(ev)` |
| `EventManagementService.cs:759` | `? await EventAppealWindow.GetLatestOpenDeadlineAsync(_uow, ev, DateTime.UtcNow, ct)` |
| `EventParticipationService.cs:637` | `var deadline = ev.ResultsPublishedAt.Value.AddHours(ev.AppealWindowHours);` |
| `EventParticipationService.cs:639, 684` | `throw new ConflictException($"Đã quá hạn {ev.AppealWindowHours} giờ để gửi khiếu nại.");` |
| `EventParticipationService.cs:683` | `if (EventAppealWindow.DeadlineFor(participation, ev) is { } deadline && DateTime.UtcNow >= deadline)` |
| `EventResultSweepService.cs:90-91` | `if (candidate.Status is (EventStatus.Published or EventStatus.Paused) && EventAppealWindow.ResultsDeadline(candidate) is { } appealDeadline && DateTime.UtcNow >= appealDeadline)` |
| `EventResultSweepService.cs:238-239` | `EventAppealWindow.ResultsDeadline(ev) is not { } appealDeadline \|\| now < appealDeadline)` (thay cả hai vế `!ev.ResultsPublishedAt.HasValue \|\| now < ...`) |
| `EventResultsQueryService.cs:64` | `var appealDeadline = EventAppealWindow.ResultsDeadline(ev);` |
| `EventRewardService.Activities.cs:342` | `var inWindow = EventAppealWindow.ResultsDeadline(ev) is { } appealDeadline && now < appealDeadline;` |
| `EventRewardService.cs:562-564` | `if (evHold is not null && EventAppealWindow.ResultsDeadline(evHold) is { } opensAt)` và bỏ dòng `var opensAt = ...` |

Trong bảng trên, `\|\|` là `||`. Nếu tên `appealDeadline` trùng biến có sẵn trong cùng phạm vi thì đổi thành `resultsDeadline`.

`MapParticipation` và `MapActivityParticipation` nhận thêm tham số cuối `Event? ev` và gán `AppealDeadlineAt = EventAppealWindow.DeadlineFor(p, ev)`. Nơi gọi:

- Truyền `ev` có sẵn: `EventParticipationService.cs:86, 175, 468, 469, 954`; `EventParticipationService.Activities.cs:67, 142, 410`.
- `GetMyParticipationAsync` (dòng 1054):

```csharp
        return p == null ? null : MapParticipation(p, trackType, null, await _uow.Repository<Event>().GetByIdAsync(eventId, ct));
```

- `ListMyParticipationsAsync` (dòng 1074-1079):

```csharp
        var eventIds = list.Select(p => p.EventId).Distinct().ToList();
        var events = (await _uow.Repository<Event>().FindAsync(e => eventIds.Contains(e.Id), cancellationToken: ct)).ToDictionary(e => e.Id);

        return list.OrderByDescending(p => p.Id)
            .Select(p => p.EventActivityId.HasValue && acts.TryGetValue(p.EventActivityId.Value, out var at)
                ? MapActivityParticipation(p, at, role, null, events.GetValueOrDefault(p.EventId))
                : MapParticipation(p, p.TrackId.HasValue && tracks.TryGetValue(p.TrackId.Value, out var tt) ? tt : EventTrackType.Parent, null,
                    events.GetValueOrDefault(p.EventId)))
            .ToList();
```

`EventManagementService`: thêm tham số cuối `ISystemSettingsProvider? settings = null`, ba `using` như Task 3, trường `_settings = settings ?? new SystemSettingsProvider(uow)`. Trong `new Event` ở `CreateEventAsync` và `cloned` ở `CloneLegacyDraftToActivityBasedAsync` thêm:

```csharp
                AppealWindowHours = await _settings.GetIntAsync(SystemSettingKeys.EventAppealWindowHours, ct),
```

Chú thích có "48 giờ" ở `EventDtos.cs:131` và `EventResultSweepService.cs:22` đổi thành "hạn khiếu nại của sự kiện".

- [ ] **Step 6: Chạy test**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Features.Events|FullyQualifiedName~Features.SystemSettings"`
Expected: PASS. Các test cũ dùng 48 giờ vẫn đạt vì `new Event()` mặc định 48.

Run: `git grep -n "EventAppealWindow.Hours\b" -- "src/Core/*.cs"`
Expected: không còn kết quả.

- [ ] **Step 7: Tạo migration và xem nội dung**

Run: `dotnet ef migrations add AddEventAppealWindowHours --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api`
Expected: `Up` chỉ có một `AddColumn<int>` `AppealWindowHours` trên `events`, `nullable: false`, `defaultValue: 48`; `Down` chỉ `DropColumn`. Không chạy `database update`.

---

### Task 6: Lộ trình mẫu dùng cấu hình (#13–#14)

**Việc này làm gì (nói dễ hiểu):** Số truyện tối thiểu cho mỗi kỹ năng (ít hơn thì cảnh báo) và số chủ đề tối đa của một lộ trình sẽ theo số Admin đặt. Lộ trình đã lưu không bị sửa, chỉ được kiểm lại khi người soạn mở kiểm tra hoặc lưu lần sau.

**Cần thêm / còn thiếu:**
- Đã có: hai hằng `MinStoriesPerSkillForEvidence` và `MaxPerRoadmap`.
- Cần thêm: đọc hai cấu hình này khi kiểm tra và khi lưu lộ trình.
- Còn thiếu / ngoài phạm vi: độ dài tên, mô tả, reading level và số ngày mỗi truyện vẫn là quy tắc trong code.

**Files:**
- Modify: `APP/Features/RoadmapTemplates/RoadmapTemplatePolicy.cs:14-15,56`, `APP/Features/RoadmapTemplates/Services/RoadmapSubmissionChecker.cs:12,157`, `APP/Features/RoadmapTemplates/Services/RoadmapTemplateService.cs:319`, `APP/Features/RoadmapTemplates/DTOs/RoadmapTemplateDtos.cs:12` (chú thích)
- Test: `UT/Features/RoadmapTemplates/RoadmapSubmissionCheckerTests.cs`, `UT/Features/RoadmapTemplates/RoadmapTemplateServiceTests.cs`

**Interfaces:**
- Consumes: `ISystemSettingsProvider`, `StubSystemSettings`.
- Produces: `RoadmapSubmissionChecker(IUnitOfWork unitOfWork, ISystemSettingsProvider? settings = null)`; `RoadmapTemplateService` có tham số cuối `ISystemSettingsProvider? settings = null`.

- [ ] **Step 1: Viết test**

Cả hai file thêm `using StoryPlatform.Application.Features.SystemSettings;` và `using StoryPlatform.UnitTests.Features.SystemSettings;`.

`RoadmapSubmissionCheckerTests.cs` (lộ trình mẫu có 3 truyện luyện kỹ năng Trình tự):

```csharp
    [Theory]
    [InlineData(3, true)]
    [InlineData(4, false)]
    public async Task EvaluateAsync_EvidenceWarning_UsesConfiguredMinimum(int minimum, bool passed)
    {
        var roadmap = _h.AddSkillReadyRoadmap(1, RoadmapTemplateStatus.Draft, RoadmapHarness.ModeratorId);
        var sut = new RoadmapSubmissionChecker(_h.UnitOfWork.Object,
            new StubSystemSettings((SystemSettingKeys.RoadmapMinStoriesPerSkill, minimum)));

        var checks = await sut.EvaluateAsync(roadmap, _h.RoadmapItems.Where(item => item.ReadingRoadmapId == 1).ToList());

        Assert.Equal(passed, Get(checks, RoadmapCheckCodes.EnoughEvidence).Passed);
    }
```

`RoadmapTemplateServiceTests.cs`:

```csharp
    [Fact]
    public async Task CreateAsync_UsesConfiguredCategoryLimit()
    {
        RoadmapTemplateService Sut(int max) => new(_h.UnitOfWork.Object, new RoadmapSubmissionChecker(_h.UnitOfWork.Object), _queue,
            _h.Audit.Object, settings: new StubSystemSettings((SystemSettingKeys.RoadmapMaxCategories, max)));
        var request = ValidRequest();
        request.CategoryIds = [5, 6];

        var error = await Assert.ThrowsAsync<BadRequestException>(() => Sut(1).CreateAsync(Moderator, request));
        Assert.Equal("Phải chọn từ 1 đến 1 chủ đề.", error.Message);

        await Sut(2).CreateAsync(Moderator, request);
        Assert.Single(_h.Roadmaps);
    }
```

- [ ] **Step 2: Chạy test để thấy thất bại**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RoadmapTemplates"`
Expected: lỗi biên dịch vì constructor chưa có `settings`.

- [ ] **Step 3: Sửa code**

Xóa `MinStoriesPerSkillForEvidence` (kèm chú thích) và `RoadmapCategories.MaxPerRoadmap`. Hai service thêm ba `using`, tham số cuối và trường `_settings` như Task 3 Step 4.

`RoadmapSubmissionChecker.CheckSkillsAsync`, dòng 157:

```csharp
        var minStories = await _settings.GetIntAsync(SystemSettingKeys.RoadmapMinStoriesPerSkill, cancellationToken);
        var thin = skills.Where(skill => skill.Mode is SkillScoringMode.C or SkillScoringMode.D
                                         || focusTypes.Count(skill.InteractionTypes.Contains) < minStories)
            .ToList();
```

`RoadmapTemplateService.cs:319`:

```csharp
        var maxCategories = await _settings.GetIntAsync(SystemSettingKeys.RoadmapMaxCategories, cancellationToken);
        if (categoryIds.Count == 0 || categoryIds.Count > maxCategories)
        {
            throw new BadRequestException($"Phải chọn từ 1 đến {maxCategories} chủ đề.");
        }
```

`RoadmapTemplateDtos.cs:12`: đổi "RoadmapCategories.MaxPerRoadmap" thành "số tối đa Admin cấu hình (Roadmap_MaxCategories)".

- [ ] **Step 4: Chạy test**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Roadmap"`
Expected: PASS.

---

### Task 7: Thử lại AI và lượt trả lại dùng cấu hình (#15–#18)

**Việc này làm gì (nói dễ hiểu):** Khi AI hỏng liên tục, hệ thống tạm khóa nút thử lại để không tốn tiền vô ích. Số lần lỗi, thời gian khóa, số lần thử lại học liệu và thời gian dùng thêm của lượt được trả sẽ theo số Admin đặt. Giảm thời gian khóa thì truyện đang bị khóa cũng được mở sớm hơn.

**Cần thêm / còn thiếu:**
- Đã có: bốn hằng trong `TokenQuotaService.AiBudget.cs`, các hàm static nhận `IUnitOfWork`.
- Cần thêm: đọc bốn cấu hình trong các hàm static đó.
- Còn thiếu / ngoài phạm vi: ngân sách token mỗi lượt vẫn ở `plan_settings`.

**Files:**
- Modify: `APP/Features/TokenQuota/Services/TokenQuotaService.AiBudget.cs:26-34,140-171`, `APP/Features/TokenQuota/Services/TokenQuotaService.cs:194,230`, `DOMAIN/Enums/CreditSource.cs:22` (chú thích)
- Test: `UT/Features/TokenQuota/TokenQuotaServiceTests.cs`

**Interfaces:**
- Consumes: `SystemSettingsProvider(IUnitOfWork)`, `SystemSettingKeys`, entity `SystemSetting`.
- Produces: không đổi chữ ký public nào; `ContentGenerationService` không phải sửa.

- [ ] **Step 1: Viết test**

Thêm `using StoryPlatform.Application.Features.SystemSettings;` và:

```csharp
    // ---------- Giới hạn do Admin cấu hình ----------

    private void Configure(string key, int value) => _store.Seed(new SystemSetting { Key = key, Value = value });

    [Fact]
    public async Task RetryAvailableAt_UsesConfiguredFailuresAndCooldown()
    {
        HeldStory();
        var now = DateTime.UtcNow;
        for (var i = 0; i < 2; i++) SeedJob(GenerationJobStatus.Failed, GenerationFailureSource.System, completedAt: now.AddMinutes(-20));
        Assert.Null(await TokenQuotaService.RetryAvailableAtAsync(_store, 100, now, default));

        Configure(SystemSettingKeys.AiRetryMaxConsecutiveSystemFailures, 2);
        Configure(SystemSettingKeys.AiRetryCooldownMinutes, 30);
        Assert.Equal(now.AddMinutes(10), await TokenQuotaService.RetryAvailableAtAsync(_store, 100, now, default));

        // Giảm thời gian khóa mở ngay cả truyện đang bị khóa.
        _store.Items<SystemSetting>().Single(x => x.Key == SystemSettingKeys.AiRetryCooldownMinutes).Value = 15;
        Assert.Null(await TokenQuotaService.RetryAvailableAtAsync(_store, 100, now, default));
    }

    [Fact]
    public async Task ArtifactRetry_UsesConfiguredLimitAndCooldown()
    {
        SeedStory();
        SeedArtifactRetries(2, 10);
        await TokenQuotaService.EnsureArtifactRetryAllowedAsync(_store, 100, DateTime.UtcNow, default);

        Configure(SystemSettingKeys.AiRetryMaxArtifactRetries, 2);
        Configure(SystemSettingKeys.AiRetryCooldownMinutes, 30);

        await Assert.ThrowsAsync<ConflictException>(() => TokenQuotaService.EnsureArtifactRetryAllowedAsync(_store, 100, DateTime.UtcNow, default));
        var budget = await _sut.GetStoryAiBudgetAsync(100);
        Assert.Equal(20, (budget.RetryAvailableAt!.Value - DateTime.UtcNow).TotalMinutes, 0.1);
    }

    [Fact]
    public async Task Settle_ExpiredLot_UsesConfiguredGraceDays_InPreviewAndRefund()
    {
        Configure(SystemSettingKeys.AiRetryRefundGraceDays, 3);
        var (lot, held) = HeldStory();
        SeedJob(GenerationJobStatus.Failed, GenerationFailureSource.System);
        lot.ExpiresAt = DateTime.UtcNow.AddDays(-1);

        var budget = await _sut.GetStoryAiBudgetAsync(100);
        await SettleAsync(held);

        Assert.Equal(3, (budget.RefundUsableUntil!.Value - DateTime.UtcNow).TotalDays, 0.01);
        Assert.Equal(3, (GraceLot()!.ExpiresAt!.Value - DateTime.UtcNow).TotalDays, 0.01);
    }
```

- [ ] **Step 2: Chạy test để thấy thất bại**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~TokenQuotaServiceTests"`
Expected: ba test mới FAIL vì service vẫn dùng 5 lần, 60 phút, 7 ngày; test cũ PASS.

- [ ] **Step 3: Sửa `TokenQuotaService.AiBudget.cs`**

Thêm `using StoryPlatform.Application.Features.SystemSettings;` và `using StoryPlatform.Application.Features.SystemSettings.Services;`. Xóa `MaxConsecutiveSystemFailures`, `RetryCooldown`, `RefundGracePeriod`, `MaxArtifactRetries` cùng chú thích của chúng, thêm:

```csharp
    /// <summary>Giới hạn thử lại và gia hạn lượt do Admin cấu hình; đọc trong transaction của nơi gọi.</summary>
    private static Task<int> SettingAsync(IUnitOfWork unitOfWork, string key, CancellationToken ct) =>
        new SystemSettingsProvider(unitOfWork).GetIntAsync(key, ct);
```

Cuối `RefundPreviewAsync`:

```csharp
        return outcome == AbandonOutcome.RefundExtendExpired && CanExtend(lot)
            ? (true, now.AddDays(await SettingAsync(_unitOfWork, SystemSettingKeys.AiRetryRefundGraceDays, ct)))
            : (false, null);
```

Hai hàm tính thời điểm thử lại:

```csharp
    /// <summary>
    /// Thời điểm được thử lại khi đủ số job gần nhất đều lỗi không do người dùng (AiRetry_MaxConsecutiveSystemFailures);
    /// null khi không bị khoá.
    /// </summary>
    public static async Task<DateTime?> RetryAvailableAtAsync(IUnitOfWork unitOfWork, int storyId, DateTime now, CancellationToken ct)
    {
        var jobs = await FindStoryWritingJobsAsync(unitOfWork, storyId, ct);
        var maxFailures = await SettingAsync(unitOfWork, SystemSettingKeys.AiRetryMaxConsecutiveSystemFailures, ct);
        if (jobs.TakeWhile(IsSystemFailure).Count() < maxFailures || jobs[0].CompletedAt is not { } failedAt)
            return null;
        // Ghi rõ UTC để client không hiểu nhầm thành giờ địa phương.
        var availableAt = DateTime.SpecifyKind(failedAt, DateTimeKind.Utc)
            .AddMinutes(await SettingAsync(unitOfWork, SystemSettingKeys.AiRetryCooldownMinutes, ct));
        return now < availableAt ? availableAt : null;
    }

    /// <summary>
    /// Thời điểm được thử lại học liệu khi truyện đã thử lại bằng tay đủ AiRetry_MaxArtifactRetries lần trong
    /// AiRetry_CooldownMinutes; null khi không bị khoá. Bước này không trừ lượt nên phải có giới hạn riêng.
    /// </summary>
    private static async Task<DateTime?> ArtifactRetryAvailableAtAsync(IUnitOfWork unitOfWork, int storyId, DateTime now, CancellationToken ct)
    {
        var cooldownMinutes = await SettingAsync(unitOfWork, SystemSettingKeys.AiRetryCooldownMinutes, ct);
        var maxRetries = await SettingAsync(unitOfWork, SystemSettingKeys.AiRetryMaxArtifactRetries, ct);
        var since = now.AddMinutes(-cooldownMinutes);
        var recent = (await unitOfWork.Repository<StoryAuthoringOperation>().FindAsync(
                item => item.StoryId == storyId && item.CreatedAt > since &&
                        (item.Kind == "learning-retry" || item.Kind == "content-repair"), cancellationToken: ct))
            .OrderByDescending(item => item.CreatedAt).ToArray();
        return recent.Length < maxRetries
            ? null
            : DateTime.SpecifyKind(recent[maxRetries - 1].CreatedAt, DateTimeKind.Utc).AddMinutes(cooldownMinutes);
    }
```

- [ ] **Step 4: Sửa `TokenQuotaService.cs` và chú thích**

Trong `RefundUsagesAsync`, thêm trước vòng `foreach (var usage in held)`:

```csharp
        var graceDays = extendExpired
            ? await SettingAsync(unitOfWork, SystemSettingKeys.AiRetryRefundGraceDays, cancellationToken)
            : 0;
```

Dòng 230 đổi `ExpiresAt = now + RefundGracePeriod` thành `ExpiresAt = now.AddDays(graceDays)`. Thêm `using StoryPlatform.Application.Features.SystemSettings;`. Chú thích dòng 194 đổi `<see cref="RefundGracePeriod"/>` thành "số ngày Admin cấu hình (AiRetry_RefundGraceDays)"; `CreditSource.cs:22` đổi "7 ngày" thành "số ngày Admin cấu hình".

- [ ] **Step 5: Chạy test**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~TokenQuota|FullyQualifiedName~ContentGeneration|FullyQualifiedName~OutlineService|FullyQualifiedName~StoryTrash"`
Expected: PASS.

---

### Task 8: Tài liệu và kiểm tra toàn bộ

**Việc này làm gì (nói dễ hiểu):** Ghi hai bảng mới vào tài liệu database, làm trang hướng dẫn để người trong nhóm tự bấm test API cấu hình, rồi chạy lại toàn bộ test để chắc chắn không hỏng phần khác.

**Cần thêm / còn thiếu:**
- Đã có: `Database/ai_storytelling_platform.dbml`, template `docs/api/_template-api-test-guide.html`.
- Cần thêm: hai bảng cấu hình trong dbml, trang `system-settings-api-test-guide.html`.
- Còn thiếu / ngoài phạm vi: dbml hiện chưa có bảng sự kiện nào nên cột `events.AppealWindowHours` chưa ghi được vào đó. Bổ sung cả nhóm bảng sự kiện là việc riêng, cần người dùng quyết định.

**Files:**
- Modify: `Database/ai_storytelling_platform.dbml`
- Create: `docs/api/system-settings-api-test-guide.html`

**Interfaces:**
- Consumes: ba endpoint ở Task 2, hành vi ở Task 3–7.
- Produces: không có mã nguồn.

- [ ] **Step 1: Cập nhật dbml**

Thêm ngay trước `Table telemetry_logs {`:

```dbml
Table system_setting_histories {
  ChangedAt timestamptz [not null]
  ChangedByUserId int
  CreatedAt timestamptz [not null]
  Id int [pk, not null, increment]
  IsDeleted boolean [not null]
  NewValue int [not null]
  OldValue int
  Reason varchar(500)
  SystemSettingId int [not null]
  UpdatedAt timestamptz
  Version int [not null]
  Indexes {
    ChangedByUserId
    (SystemSettingId, Version) [unique]
  }
}

Table system_settings {
  CreatedAt timestamptz [not null]
  Id int [pk, not null, increment]
  IsDeleted boolean [not null]
  Key varchar(100) [not null]
  UpdatedAt timestamptz
  UpdatedByUserId int
  Value int [not null]
  Version int [not null]
  Indexes {
    Key [unique]
    UpdatedByUserId
  }
}
```

Thêm vào nhóm `Ref:` theo thứ tự chữ cái:

```dbml
Ref: system_setting_histories.ChangedByUserId > user_accounts.Id
Ref: system_setting_histories.SystemSettingId > system_settings.Id
Ref: system_settings.UpdatedByUserId > user_accounts.Id
```

- [ ] **Step 2: Tạo trang hướng dẫn test API**

Copy `docs/api/_template-api-test-guide.html` thành `docs/api/system-settings-api-test-guide.html`. Chỉ sửa phần CLAUDE.md §13 cho phép; đổi `TEMPLATE-guide-vars` và `TEMPLATE-guide-checks` thành `system-settings-guide-vars` và `system-settings-guide-checks`; `BASE_CONTROLLERS` là `["Auth"]`; `CONTROLLER_ROUTES` thêm `["/api/v1/admin/system-settings", "AdminSystemSettingsController"]`. Mục `#chung` ghi: tài khoản `admin_demo`, `moderator_demo1`, `parent_demo1`, `creator_demo`; kết quả tính cho DB vừa khởi động lần đầu; các test `PUT` chạy theo thứ tự vì `version` tăng dần.

Bốn bước và test case (kết quả `ok` là 200):

| Bước | API | Test case |
|---|---|---|
| Task 1 — Xem danh sách | `GET /api/v1/admin/system-settings` | ok: đủ 18 mục, mục đầu `Moderation_ClaimTimeoutHours` có `value` 2, `version` 1, `historyCount` 1, `updatedByName` null · ok: `?group=Roadmap` ra 2 mục · ok: `?role=ContentCreator` chỉ ra mục có role đó · ok: `?search=claimtimeout` ra 1 mục · edge: `?group=KhongCo` ra mảng rỗng · neg: `moderator_demo1` 403 · neg: phụ huynh 403 · neg: nhà sáng tạo 403 · neg: không token 401 · neg: token phiên trẻ 403 |
| Task 2 — Sửa cấu hình | `PUT /api/v1/admin/system-settings/{key}` | ok: `Moderation_ClaimTimeoutHours` value 3, version 1 → `version` 2, message "Đã cập nhật cấu hình." · neg: gửi lại đúng body đó → 409 "Cấu hình vừa được người khác thay đổi. Vui lòng tải lại trang rồi sửa lại." · neg: value 25, version 2 → 400 "Thời gian giữ mục đã nhận: giá trị phải từ 1 đến 24." · neg: value 0 → 400 cùng câu · edge: value 24 → 200 · neg: value trùng giá trị đang dùng → 400 "Giá trị mới giống giá trị đang dùng." · neg: thiếu `reason` → 400 "Hãy nhập lý do thay đổi, tối đa 500 ký tự." · edge: `reason` 500 ký tự → 200 · neg: 501 ký tự → 400 · neg: thiếu `version` → 400 "Hãy gửi đủ giá trị mới và phiên bản đang xem." · neg: khóa `Khong_CoKhoaNay` → 404 · neg: `MinorRevision_ReminderDaysBefore` value 14 → 400 "Nhắc trước hạn sửa: giá trị phải từ 0 đến 13." · neg: `MinorRevision_DeadlineDays` value 3 → 400 "Hạn sửa lỗi nhẹ: giá trị phải từ 4 đến 90." · edge: `Moderation_ResubmissionPriorityHours` value 0 → 200, `description` có "đang tắt" · neg: moderator, phụ huynh, nhà sáng tạo 403; không token 401 |
| Task 3 — Lịch sử | `GET /api/v1/admin/system-settings/{key}/history` | ok: mới nhất trước, dòng đầu có `oldValue`, `newValue`, `reason`, `changedByName` · ok: dòng phiên bản 1 có `oldValue`, `reason`, `changedByName` null · edge: `?pageIndex=1&pageSize=1` ra 1 dòng, `totalCount` không đổi · edge: `pageSize=1000` bị kẹp còn 100 · neg: khóa không tồn tại 404 · neg: moderator 403; không token 401 |
| Task 4 — Số mới có hiệu lực | `(thủ công)` | ok: đổi #1 thành 5, moderator nhận một mục → `claimExpiresAt` = `claimedAt` + 5 giờ · ok: đổi #2 thành 3, moderator gọi `POST /api/v1/ModerationQueue/review-views` → message "Đã cấp quyền xem trong 3 giờ." · ok: đổi #12 thành 72, sự kiện đã có vẫn giữ 48 (SQL: `SELECT "Id","AppealWindowHours" FROM events`), sự kiện tạo mới có 72 · ok: `GET /api/v1/admin/audit-logs?action=SystemSettingUpdated` có dòng tương ứng |

- [ ] **Step 3: Mở trang trong trình duyệt**

Mở file, kiểm không có lỗi console, số API và số test case đúng bảng trên, và ba request bất kỳ dựng ra đúng tài khoản, URL và body.

- [ ] **Step 4: Build rồi chạy toàn bộ test**

Run: `dotnet build StoryPlatform.sln`
Expected: 0 lỗi, không có cảnh báo mới từ file đã sửa.

Bốn project test không phụ thuộc nhau nên chạy song song sau khi build xong (Bash, thư mục gốc repo):

```bash
for p in UnitTests IntegrationTests AI.UnitTests AI.IntegrationTests; do
  (dotnet test tests/StoryPlatform.$p --no-build --nologo > "$TEMP/ss-$p.log" 2>&1; echo "$p exit=$?"; tail -n 3 "$TEMP/ss-$p.log") &
done; wait
```

Expected: cả bốn `exit=0`. Project nào lỗi thì đọc log của nó, tìm nguyên nhân, không bỏ qua. Test cần PostgreSQL mà máy không có thì ghi rõ là đã bị bỏ qua.

- [ ] **Step 5: Kiểm migration khớp model và rà diff**

Run: `dotnet ef migrations has-pending-model-changes --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api`
Expected: không có thay đổi chưa tạo migration.

Run: `git status --short` và `git diff --stat`
Expected: chỉ có file nêu trong plan; `models.json` có sẵn từ trước, không đụng tới.

- [ ] **Step 6: Báo cáo**

Báo theo mẫu Created / Modified / Deleted / Tests / Notes. Phần Notes nêu: sau khi triển khai, sửa `Moderation:MinorRevision` và `Moderation:AiFix` trong `appsettings` không còn tác dụng; dbml chưa có nhóm bảng sự kiện; trang Frontend làm sau.
