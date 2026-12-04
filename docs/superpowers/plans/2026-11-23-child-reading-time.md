# "Thời gian & thói quen" — Đợt 1 (kiểm soát thời gian) — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Phụ huynh cấu hình cho từng bé: khung giờ được dùng app (ngày thường / cuối tuần), giờ đi ngủ, nghỉ mắt bắt buộc kèm loại nhắc (mắt / nước / vận động), giới hạn phút nhìn màn hình mỗi ngày. Backend chặn bé vào phiên và mở truyện khi không được phép, đếm thời gian màn hình, và báo trạng thái qua `signal` và `/me`.

**Architecture:**
- **Dữ liệu:** hai bảng mới `reading_schedules` (1–1 với hồ sơ bé, chứa cấu hình, trạng thái nghỉ mắt và số giây dùng app trong ngày) và `reading_schedule_windows`.
- **Luật:** lớp thuần `ReadingSchedulePolicy` tính trạng thái tại một thời điểm, đếm đọc liên tục, cộng thời gian màn hình và validate.
- **Service:** `ReadingScheduleService` cài 3 interface: `IReadingScheduleService` (API phụ huynh), `IReadingTimeGate` (cổng kiểm tra phía bé) và `IScreenTimeRecorder` (middleware gọi).
- **Nối cổng:** cổng được gắn vào `ChildAccessCredentialService` và `ChildReadingService` qua tham số tùy chọn cuối constructor, giống `IReadingSlotService`.

**Tech Stack:** .NET 10, ASP.NET Core, EF Core + Npgsql (SQLite trong test), xUnit + Moq. Dùng lại các helper test có sẵn: `InMemoryUnitOfWork`, `ManualTimeProvider`, `ReadingHarness`, `ApiFactory`.

**Spec:** `docs/superpowers/specs/2026-11-23-child-reading-time-design.md` (phần "Thiết kế đợt 1"). Đợt 2 (thói quen đọc) có plan riêng sau.

## Global Constraints

- Múi giờ Việt Nam qua `StoryPlatform.Application.Common.Time.VietnamTime` (`Offset`, `LocalDate`, `StartOfDayUtc`). Thứ 7 và Chủ nhật là cuối tuần. `DateTime` lưu và trả về đều là UTC. `UsageDate` là `DateOnly` theo ngày Việt Nam.
- **Định dạng qua API:** giờ là chuỗi `"HH:mm"`; `DayType` là `"Weekday"` / `"Weekend"`.
- **Khung giờ:** tối đa **2** khung mỗi loại ngày; `StartTime < EndTime`; không chồng nhau. Chạm nhau thì hợp lệ và được gộp khi đánh giá.
- **Giá trị cho phép:**
  - Giờ ngủ **18:00–23:30** (null = không đặt). Giờ thức là đầu khung sớm nhất của ngày hôm sau, nếu không có thì **06:00**.
  - Nghỉ mắt: `BreakAfterMinutes` **15–60**, `BreakDurationMinutes` **1–15**. Bật nghỉ mắt thì phải chọn ≥ 1 loại nhắc.
  - Màn hình: **10–240** phút mỗi loại ngày.
  - Các giá trị trên luôn được validate, kể cả khi đang tắt.
- **Mốc thời gian:**
  - Báo trước **5** phút (`EndingSoon`). Gia hạn **10** phút (`Grace`) cho phiên đọc đang mở.
  - Ngưỡng coi như đã nghỉ = `max(BreakDurationMinutes, 2)` phút. `LastReadingSeenAt` ghi tối đa 1 lần mỗi phút.
  - Thời gian màn hình chỉ cộng khoảng cách ≤ **2** phút giữa hai lần ghi hoạt động.
- **Thứ tự ưu tiên:** `Break` > `Bedtime` > `ScreenLimitReached` > `Outside` > `EndingSoon` / `Allowed`. `Grace` thay cho ba trạng thái chặn ở giữa khi có phiên đọc đủ điều kiện.
- **Mặc định tắt:** chưa có dòng `reading_schedules` thì không chặn gì và không đếm màn hình. Không thêm seed.
- **Mã lỗi 403:** `READING_TIME_BREAK`, `READING_TIME_BEDTIME`, `READING_TIME_SCREEN_LIMIT`, `READING_TIME_OUTSIDE`.
- **Câu báo (chép đúng):**
  - Cho bé:
    - Nghỉ: `"Bé nghỉ mắt một chút nhé, còn N phút."`
    - Giờ ngủ: `"Đến giờ đi ngủ rồi, chúc bé ngủ ngon!"`
    - Hết phút: `"Hôm nay bé dùng đủ thời gian rồi, mai mình đọc tiếp nhé!"`
    - Ngoài khung: `"Giờ đọc hôm nay hết rồi, hẹn bé lần sau nhé!"`
    - Sắp hết: `"Sắp đến giờ nghỉ rồi, bé đọc nốt nhé!"`
    - Gia hạn: `"Đến giờ nghỉ rồi, bé đọc nốt đoạn này nhé!"`
    - Đã thoát vì hết giờ: `"Hết giờ đọc rồi, hẹn bé lần sau nhé!"`
  - Cho phụ huynh:
    - Giờ ngủ: `"Đã qua giờ đi ngủ của bé (20:30)."`
    - Hết phút: `"Bé đã dùng hết 45 phút hôm nay."`
    - Ngoài khung: `"Ngoài khung giờ đọc của bé (khung kế tiếp: Thứ 7 08:00)."` hoặc `"Ngoài khung giờ đọc của bé."`
  - Nhắc khi nghỉ:
    - Mắt: `"Nhìn ra xa một chút cho mắt nghỉ nhé!"`
    - Nước: `"Bé uống một ngụm nước nhé!"`
    - Vận động: `"Bé đứng dậy vươn vai, nhảy nhẹ vài cái nhé!"`
  - Lưu thành công: `"Lưu cấu hình thời gian đọc thành công."`
- **Route:** `/api/v1/ReadingSchedule/{childProfileId}`, role `User`, chỉ chủ hồ sơ.
- Khi không truyền cổng vào thì hành vi phải giữ nguyên: các test cũ tạo service không có cổng phải xanh nguyên.
- Không commit / push (CLAUDE.md). Không sửa file ngoài danh sách của từng task.
- Khi Visual Studio khóa DLL: thêm `--artifacts-path <thư-mục-project-test>/obj/claude-tmp` vào `dotnet test` / `dotnet build`, rồi xóa thư mục đó sau khi chạy.

## Bản đồ file

| File | Việc |
|---|---|
| `src/Core/StoryPlatform.Domain/Enums/ScheduleDayType.cs` | **Create** |
| `src/Core/StoryPlatform.Domain/Entities/ReadingSchedule.cs` | **Create** |
| `src/Core/StoryPlatform.Domain/Entities/ReadingScheduleWindow.cs` | **Create** |
| `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ReadingScheduleConfiguration.cs` | **Create** |
| `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ReadingScheduleWindowConfiguration.cs` | **Create** |
| `src/Core/StoryPlatform.Infrastructure/Persistence/ApplicationDbContext.cs` | Modify: 2 DbSet |
| `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AddReadingSchedules.cs` (+ Designer, snapshot) | **Create** bằng `dotnet ef` |
| `src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/ReadingSchedulePolicy.cs` | **Create** |
| `src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/DTOs/ReadingScheduleDtos.cs` | **Create** |
| `src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/Interfaces/IReadingScheduleService.cs` | **Create**: 3 interface |
| `src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/Services/ReadingScheduleService.cs` | **Create** |
| `src/Core/StoryPlatform.Application/Common/Exceptions/AppException.cs` | Modify: `ForbiddenException` nhận `errorCode` |
| `src/Core/StoryPlatform.Application/DependencyInjection.cs` | Modify |
| `src/Core/StoryPlatform.Api/Controllers/ReadingScheduleController.cs` | **Create** |
| `src/Core/StoryPlatform.Api/Extensions/ServiceExtensions.cs` | Modify: middleware gọi `IScreenTimeRecorder` |
| `src/Core/StoryPlatform.Application/Features/ChildProfiles/AccessCredentials/Services/ChildAccessCredentialService.cs` | Modify |
| `src/Core/StoryPlatform.Application/Features/ChildProfiles/AccessCredentials/DTOs/ChildAccessCredentialDtos.cs` | Modify |
| `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildReadingService.cs` | Modify |
| `src/Core/StoryPlatform.Application/Features/ReadingSessions/DTOs/ReadingSessionInterruptDtos.cs` | Modify |
| `tests/StoryPlatform.UnitTests/Features/ChildProfiles/ReadingTime/ReadingSchedulePolicyTests.cs` | **Create** |
| `tests/StoryPlatform.UnitTests/Features/ChildProfiles/ReadingTime/ReadingScheduleServiceTests.cs` | **Create** |
| `tests/StoryPlatform.UnitTests/Features/ChildProfiles/AccessCredentials/ChildAccessCredentialServiceTests.cs` | Modify |
| `tests/StoryPlatform.UnitTests/Features/ReadingSessions/ChildReadingServiceTests.cs` | Modify |
| `tests/StoryPlatform.IntegrationTests/Api/ReadingScheduleApiTests.cs` | **Create** (gồm `ReadingTimeApiFactory`) |
| `docs/api/reading-time-api-test-guide.html` | **Create** từ template |

---

### Task 1: Bảng dữ liệu và migration

**Việc này làm gì (nói dễ hiểu):**
Tạo chỗ lưu cấu hình "Thời gian & thói quen" trong cơ sở dữ liệu. Mỗi bé có tối đa một dòng cấu hình, gồm: bật/tắt, giờ đi ngủ, nghỉ mắt và loại nhắc, giới hạn phút màn hình. Kèm theo là danh sách khung giờ được dùng app cho ngày thường và cuối tuần. Dòng cấu hình cũng giữ vài con số do hệ thống tự ghi: bé đã đọc liên tục bao lâu, đang nghỉ đến mấy giờ, hôm nay đã dùng app bao nhiêu giây. Bước này chưa có API hay luật nào.

**Cần thêm / còn thiếu:**
- Đã có: `BaseEntity`, quy ước cấu hình EF (`SafetyPolicyConfiguration`), `ApplyConfigurationsFromAssembly`, `DesignTimeDbContextFactory`, test `MigrationChainSchemaTests`.
- Cần thêm: enum `ScheduleDayType`; entity `ReadingSchedule`, `ReadingScheduleWindow`; 2 cấu hình EF; 2 DbSet; migration `AddReadingSchedules`.
- Còn thiếu / ngoài phạm vi: không seed (mặc định tắt). Cột của đợt 2 (giờ đọc, mục tiêu tuần) chưa thêm.

**Files:**
- Create: `src/Core/StoryPlatform.Domain/Enums/ScheduleDayType.cs`
- Create: `src/Core/StoryPlatform.Domain/Entities/ReadingSchedule.cs`
- Create: `src/Core/StoryPlatform.Domain/Entities/ReadingScheduleWindow.cs`
- Create: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ReadingScheduleConfiguration.cs`
- Create: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ReadingScheduleWindowConfiguration.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/Persistence/ApplicationDbContext.cs`
- Create (sinh tự động): migration `AddReadingSchedules` + Designer; Modify: `ApplicationDbContextModelSnapshot.cs`
- Test: `tests/StoryPlatform.UnitTests/MigrationChainSchemaTests.cs` (chạy, không sửa)

**Interfaces:**
- Produces:
  - `enum ScheduleDayType { Weekday = 1, Weekend = 2 }` (namespace `StoryPlatform.Domain.Enums`)
  - `ReadingSchedule : BaseEntity` với các thuộc tính:
    - `int ChildProfileId`, `ChildProfile? ChildProfile`, `bool Enabled`
    - `TimeOnly? BedtimeWeekday`, `TimeOnly? BedtimeWeekend`
    - `bool BreakEnabled`, `int BreakAfterMinutes` (= 20), `int BreakDurationMinutes` (= 5)
    - `bool BreakRemindEyes`, `bool BreakRemindWater`, `bool BreakRemindMove` (đều = true)
    - `bool ScreenLimitEnabled`, `int ScreenLimitWeekdayMinutes` (= 60), `int ScreenLimitWeekendMinutes` (= 120)
    - `DateTime? ContinuousReadingSince`, `DateTime? LastReadingSeenAt`, `DateTime? BreakUntil`
    - `DateOnly? UsageDate`, `int UsageSeconds`
  - `ReadingScheduleWindow : BaseEntity` với `int ReadingScheduleId`, `ReadingSchedule? ReadingSchedule`, `ScheduleDayType DayType`, `int Slot`, `TimeOnly StartTime`, `TimeOnly EndTime`
  - `ApplicationDbContext.ReadingSchedules`, `ApplicationDbContext.ReadingScheduleWindows`

- [ ] **Step 1: Tạo enum**

`src/Core/StoryPlatform.Domain/Enums/ScheduleDayType.cs`:

```csharp
namespace StoryPlatform.Domain.Enums;

/// <summary>Loại ngày của khung giờ: Thứ 2–Thứ 6 hoặc Thứ 7–Chủ nhật (giờ Việt Nam).</summary>
public enum ScheduleDayType
{
    Weekday = 1,
    Weekend = 2
}
```

- [ ] **Step 2: Tạo hai entity**

`src/Core/StoryPlatform.Domain/Entities/ReadingSchedule.cs`:

```csharp
using System;

namespace StoryPlatform.Domain.Entities;

/// <summary>
/// Cấu hình "Thời gian &amp; thói quen" của một hồ sơ trẻ: khung giờ được dùng app (reading_schedule_windows),
/// giờ đi ngủ, nghỉ mắt bắt buộc, giới hạn thời gian màn hình. Chưa có dòng = tắt.
/// </summary>
public class ReadingSchedule : BaseEntity
{
    public int ChildProfileId { get; set; }
    public virtual ChildProfile? ChildProfile { get; set; }

    public bool Enabled { get; set; }

    // Giờ đi ngủ (giờ Việt Nam); null = không đặt.
    public TimeOnly? BedtimeWeekday { get; set; }
    public TimeOnly? BedtimeWeekend { get; set; }

    // Nghỉ mắt bắt buộc và loại lời nhắc hiện trên màn nghỉ.
    public bool BreakEnabled { get; set; }
    public int BreakAfterMinutes { get; set; } = 20;
    public int BreakDurationMinutes { get; set; } = 5;
    public bool BreakRemindEyes { get; set; } = true;
    public bool BreakRemindWater { get; set; } = true;
    public bool BreakRemindMove { get; set; } = true;

    // Giới hạn thời gian nhìn màn hình mỗi ngày.
    public bool ScreenLimitEnabled { get; set; }
    public int ScreenLimitWeekdayMinutes { get; set; } = 60;
    public int ScreenLimitWeekendMinutes { get; set; } = 120;

    // Trạng thái lúc chạy do backend ghi (UTC); xóa mỗi lần phụ huynh lưu cấu hình.
    public DateTime? ContinuousReadingSince { get; set; }
    public DateTime? LastReadingSeenAt { get; set; }
    public DateTime? BreakUntil { get; set; }

    // Thời gian dùng app trong ngày Việt Nam UsageDate; KHÔNG xóa khi phụ huynh lưu cấu hình.
    public DateOnly? UsageDate { get; set; }
    public int UsageSeconds { get; set; }
}
```

`src/Core/StoryPlatform.Domain/Entities/ReadingScheduleWindow.cs`:

```csharp
using System;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Domain.Entities;

/// <summary>Một khung giờ được dùng app (giờ Việt Nam, không vắt qua nửa đêm). Tối đa 2 khung mỗi loại ngày.</summary>
public class ReadingScheduleWindow : BaseEntity
{
    public int ReadingScheduleId { get; set; }
    public virtual ReadingSchedule? ReadingSchedule { get; set; }

    public ScheduleDayType DayType { get; set; }
    public int Slot { get; set; }
    public TimeOnly StartTime { get; set; }
    public TimeOnly EndTime { get; set; }
}
```

- [ ] **Step 3: Tạo cấu hình EF**

`src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ReadingScheduleConfiguration.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class ReadingScheduleConfiguration : IEntityTypeConfiguration<ReadingSchedule>
{
    public void Configure(EntityTypeBuilder<ReadingSchedule> builder)
    {
        builder.ToTable("reading_schedules");

        builder.HasKey(x => x.Id);

        builder.HasOne(x => x.ChildProfile)
            .WithMany()
            .HasForeignKey(x => x.ChildProfileId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.ChildProfileId)
            .IsUnique();

        builder.HasQueryFilter(x => !x.IsDeleted);
    }
}
```

`src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ReadingScheduleWindowConfiguration.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class ReadingScheduleWindowConfiguration : IEntityTypeConfiguration<ReadingScheduleWindow>
{
    public void Configure(EntityTypeBuilder<ReadingScheduleWindow> builder)
    {
        builder.ToTable("reading_schedule_windows");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.DayType)
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();

        builder.HasOne(x => x.ReadingSchedule)
            .WithMany()
            .HasForeignKey(x => x.ReadingScheduleId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.ReadingScheduleId, x.DayType, x.Slot })
            .IsUnique();

        builder.HasQueryFilter(x => !x.IsDeleted);
    }
}
```

- [ ] **Step 4: Thêm DbSet**

Trong `ApplicationDbContext.cs`, ngay dưới `public DbSet<SafetyPolicy> SafetyPolicies => Set<SafetyPolicy>();`:

```csharp
    public DbSet<ReadingSchedule> ReadingSchedules => Set<ReadingSchedule>();
    public DbSet<ReadingScheduleWindow> ReadingScheduleWindows => Set<ReadingScheduleWindow>();
```

- [ ] **Step 5: Build**

Run: `dotnet build src/Core/StoryPlatform.Infrastructure/StoryPlatform.Infrastructure.csproj`
Expected: Build succeeded, 0 error.

- [ ] **Step 6: Sinh migration**

Run: `dotnet ef migrations add AddReadingSchedules --project src/Core/StoryPlatform.Infrastructure/StoryPlatform.Infrastructure.csproj --startup-project src/Core/StoryPlatform.Api/StoryPlatform.Api.csproj`

Expected: `Up()` chỉ có các thao tác sau:
- `CreateTable("reading_schedules")`:
  - FK `child_profiles` (Restrict).
  - `BedtimeWeekday` / `BedtimeWeekend` kiểu `time without time zone` nullable.
  - `UsageDate` kiểu `date` nullable.
  - Các cột int/bool NOT NULL.
- `CreateTable("reading_schedule_windows")`: `DayType` `character varying(20)`, FK Cascade.
- Index unique `ChildProfileId`.
- Index unique (`ReadingScheduleId`, `DayType`, `Slot`).

Nếu `Up()` có thao tác trên bảng khác thì dừng lại và báo người dùng.

- [ ] **Step 7: Kiểm migration khớp model**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~MigrationChainSchemaTests"`
Expected: PASS.

Run: `dotnet ef migrations has-pending-model-changes --project src/Core/StoryPlatform.Infrastructure/StoryPlatform.Infrastructure.csproj --startup-project src/Core/StoryPlatform.Api/StoryPlatform.Api.csproj`
Expected: `No changes have been made to the model since the last migration.`

---

### Task 2: Bộ luật `ReadingSchedulePolicy`

**Việc này làm gì (nói dễ hiểu):**
Tạo "bộ não" quyết định lúc này bé đang ở trạng thái nào: được dùng, sắp hết (còn ≤ 5 phút), đang được đọc nốt (gia hạn 10 phút), ngoài giờ, đã tới giờ ngủ, đã dùng hết phút màn hình hôm nay, hay đang nghỉ mắt. Kèm theo:
- Đếm bé đã đọc liên tục bao lâu để bắt nghỉ, và chọn lời nhắc (nhìn xa, uống nước, vận động) cho màn nghỉ.
- Cộng thời gian dùng app trong ngày.
- Kiểm tra cấu hình phụ huynh gửi lên và soạn sẵn các câu báo.

Phần này không đụng cơ sở dữ liệu nên kiểm tra được bằng giờ giả.

**Cần thêm / còn thiếu:**
- Đã có: `VietnamTime`, entity ở Task 1.
- Cần thêm: `ReadingTimeState`, `ReadingTimeEndReason`, `BreakActivity`, `ReadingTimeStatus`, `ScheduleWindowInput`, `ScheduleSettingsInput`, `ReadingSchedulePolicy` (`Evaluate`, `TrackReading`, `AddScreenTime`, `Validate`, `PickBreakActivity`, `EndsSession`, `DayTypeOf`, câu báo).
- Còn thiếu / ngoài phạm vi: chưa đọc/ghi DB, chưa chặn gì (Task 3, 5).

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/ReadingSchedulePolicy.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ChildProfiles/ReadingTime/ReadingSchedulePolicyTests.cs`

**Interfaces:**
- Consumes: entity và enum của Task 1; `VietnamTime.Offset`, `VietnamTime.LocalDate(DateTime)`.
- Produces (namespace `StoryPlatform.Application.Features.ChildProfiles.ReadingTime`):
  - **Enum:**
    - `ReadingTimeState { Allowed, EndingSoon, Grace, Outside, Bedtime, ScreenLimitReached, Break }`
    - `ReadingTimeEndReason { Window, Bedtime, ScreenLimit }`
    - `BreakActivity { Eyes, Water, Move }`
  - **`sealed record ReadingTimeStatus`** (init-only):
    - `State`, `EndReason?`, `EndsAt?`, `GraceEndsAt?`, `BreakUntil?`, `BreakActivity?`
    - `NextAllowedAt?`, `BedtimeAt?`, `int? ScreenMinutesUsed`, `int? ScreenMinutesLimit`
    - `static Free`
  - **Input:**
    - `readonly record struct ScheduleWindowInput(ScheduleDayType DayType, TimeOnly Start, TimeOnly End)`
    - `sealed record ScheduleSettingsInput(bool BreakEnabled, int BreakAfterMinutes, int BreakDurationMinutes, bool RemindEyes, bool RemindWater, bool RemindMove, int ScreenLimitWeekdayMinutes, int ScreenLimitWeekendMinutes, TimeOnly? BedtimeWeekday, TimeOnly? BedtimeWeekend, IReadOnlyCollection<ScheduleWindowInput> Windows)`
  - **Phương thức của `ReadingSchedulePolicy`:**
    - `Evaluate(ReadingSchedule? schedule, IReadOnlyCollection<ReadingScheduleWindow> windows, DateTime nowUtc, DateTime? readingStartedAtUtc = null) : ReadingTimeStatus`
    - `TrackReading(ReadingSchedule, DateTime nowUtc) : bool`
    - `AddScreenTime(ReadingSchedule, DateTime previousActivityUtc, DateTime nowUtc) : bool`
    - `Validate(ScheduleSettingsInput) : string?`
    - `PickBreakActivity(ReadingSchedule) : BreakActivity?`
    - `EndsSession(string? state) : bool`
    - `DayTypeOf(DateTime localDate) : ScheduleDayType`
    - `MessageFor(ReadingTimeStatus, DateTime nowUtc) : string?`
    - `BreakMessage(DateTime breakUntilUtc, DateTime nowUtc) : string`
    - `BreakActivityMessage(BreakActivity) : string`
    - `ParentOutsideMessage(DateTime?) : string`
    - `ParentBedtimeMessage(DateTime?) : string`
    - `ParentScreenLimitMessage(int?) : string`
  - **Hằng:**
    - Mã lỗi: `BreakErrorCode`, `BedtimeErrorCode`, `ScreenLimitErrorCode`, `OutsideErrorCode`.
    - Câu cho bé: `ChildOutsideMessage`, `ChildBedtimeMessage`, `ChildScreenLimitMessage`, `ChildTimeUpMessage`, `EndingSoonMessage`, `GraceMessage`.
    - Câu validate: `InvalidTimeMessage`, `InvalidDayTypeMessage`, `StartBeforeEndMessage`, `MaxWindowsMessage`, `BreakAfterMessage`, `BreakDurationMessage`, `BreakActivityRequiredMessage`, `ScreenLimitMessage`, `BedtimeRangeMessage`, `static OverlapMessage(ScheduleDayType)`.

- [ ] **Step 1: Viết test (đỏ)**

`tests/StoryPlatform.UnitTests/Features/ChildProfiles/ReadingTime/ReadingSchedulePolicyTests.cs`:

```csharp
using System.Globalization;
using StoryPlatform.Application.Common.Time;
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildProfiles.ReadingTime;

public sealed class ReadingSchedulePolicyTests
{
    // 23/11/2026 là Thứ Hai; 20/11 Thứ Sáu; 21–22/11 Thứ Bảy, Chủ nhật; 24/11 Thứ Ba; 28–29/11 Thứ Bảy, Chủ nhật.
    private static DateTime Vn(int day, int hour, int minute) =>
        new DateTime(2026, 11, day, hour, minute, 0, DateTimeKind.Utc).AddHours(-7);

    private static TimeOnly T(string value) => TimeOnly.ParseExact(value, "HH:mm", CultureInfo.InvariantCulture);

    private static ReadingSchedule Schedule(bool breakEnabled = false) => new()
    {
        Id = 1, ChildProfileId = 1, Enabled = true, BreakEnabled = breakEnabled,
        BreakAfterMinutes = 20, BreakDurationMinutes = 5
    };

    private static ReadingSchedule WithBedtime(string weekday = "20:30", string weekend = "21:00")
    {
        var schedule = Schedule();
        schedule.BedtimeWeekday = T(weekday);
        schedule.BedtimeWeekend = T(weekend);
        return schedule;
    }

    private static ReadingSchedule WithScreenLimit(int usedMinutes, int usageDay = 23, int weekday = 45, int weekend = 90)
    {
        var schedule = Schedule();
        schedule.ScreenLimitEnabled = true;
        schedule.ScreenLimitWeekdayMinutes = weekday;
        schedule.ScreenLimitWeekendMinutes = weekend;
        schedule.UsageDate = new DateOnly(2026, 11, usageDay);
        schedule.UsageSeconds = usedMinutes * 60;
        return schedule;
    }

    private static ReadingScheduleWindow W(ScheduleDayType type, string start, string end) => new()
    {
        ReadingScheduleId = 1, DayType = type, StartTime = T(start), EndTime = T(end)
    };

    private static readonly ReadingScheduleWindow[] Default =
    [
        W(ScheduleDayType.Weekday, "07:00", "20:30"),
        W(ScheduleDayType.Weekend, "08:00", "11:00"),
        W(ScheduleDayType.Weekend, "15:00", "20:00")
    ];

    private static readonly ReadingScheduleWindow[] LongWeekday = [W(ScheduleDayType.Weekday, "07:00", "22:00")];

    private static ScheduleWindowInput In(ScheduleDayType type, string start, string end) => new(type, T(start), T(end));

    private static ScheduleSettingsInput Settings(
        IReadOnlyCollection<ScheduleWindowInput>? windows = null, bool breakEnabled = true, int breakAfter = 20,
        int breakDuration = 5, bool eyes = true, bool water = true, bool move = true, int screenWeekday = 60,
        int screenWeekend = 120, string? bedtimeWeekday = null, string? bedtimeWeekend = null) =>
        new(breakEnabled, breakAfter, breakDuration, eyes, water, move, screenWeekday, screenWeekend,
            bedtimeWeekday == null ? null : T(bedtimeWeekday), bedtimeWeekend == null ? null : T(bedtimeWeekend),
            windows ?? []);

    // ---------- Khung giờ ----------

    [Fact]
    public void Evaluate_NoSchedule_IsAllowed() =>
        Assert.Equal(ReadingTimeState.Allowed, ReadingSchedulePolicy.Evaluate(null, [], Vn(23, 3, 0)).State);

    [Fact]
    public void Evaluate_Disabled_IsAllowedAnyTime()
    {
        var schedule = WithBedtime();
        schedule.Enabled = false;

        Assert.Equal(ReadingTimeState.Allowed, ReadingSchedulePolicy.Evaluate(schedule, Default, Vn(23, 23, 0)).State);
    }

    [Fact]
    public void Evaluate_EnabledWithNothingSet_IsAllowedWithoutEnd()
    {
        var status = ReadingSchedulePolicy.Evaluate(Schedule(), [], Vn(23, 23, 0));

        Assert.Equal(ReadingTimeState.Allowed, status.State);
        Assert.Null(status.EndsAt);
        Assert.Null(status.ScreenMinutesLimit);
    }

    [Theory]
    [InlineData(6, 59, ReadingTimeState.Outside)]
    [InlineData(7, 0, ReadingTimeState.Allowed)]
    [InlineData(20, 24, ReadingTimeState.Allowed)]
    [InlineData(20, 25, ReadingTimeState.EndingSoon)]
    [InlineData(20, 30, ReadingTimeState.Outside)]
    public void Evaluate_WeekdayBoundaries(int hour, int minute, ReadingTimeState expected) =>
        Assert.Equal(expected, ReadingSchedulePolicy.Evaluate(Schedule(), Default, Vn(23, hour, minute)).State);

    [Fact]
    public void Evaluate_InsideWindow_EndsAtWindowEnd()
    {
        var status = ReadingSchedulePolicy.Evaluate(Schedule(), Default, Vn(23, 10, 0));

        Assert.Equal(Vn(23, 20, 30), status.EndsAt);
        Assert.Equal(ReadingTimeEndReason.Window, status.EndReason);
    }

    [Fact]
    public void Evaluate_BeforeFirstWindow_ReturnsNextAllowed()
    {
        var status = ReadingSchedulePolicy.Evaluate(Schedule(), Default, Vn(23, 6, 59));

        Assert.Equal(ReadingTimeState.Outside, status.State);
        Assert.Equal(Vn(23, 7, 0), status.NextAllowedAt);
    }

    [Fact]
    public void Evaluate_Weekend_UsesWeekendWindows()
    {
        Assert.Equal(ReadingTimeState.Outside, ReadingSchedulePolicy.Evaluate(Schedule(), Default, Vn(21, 7, 30)).State);
        Assert.Equal(ReadingTimeState.Allowed, ReadingSchedulePolicy.Evaluate(Schedule(), Default, Vn(23, 7, 30)).State);
    }

    [Fact]
    public void DayTypeOf_SwitchesAtVietnamMidnight()
    {
        Assert.Equal(ScheduleDayType.Weekday, ReadingSchedulePolicy.DayTypeOf(VietnamTime.LocalDate(Vn(20, 23, 59))));
        Assert.Equal(ScheduleDayType.Weekend, ReadingSchedulePolicy.DayTypeOf(VietnamTime.LocalDate(Vn(21, 0, 0))));
    }

    [Fact]
    public void Evaluate_OnlyWeekdayWindows_WeekendIsOutsideUntilMonday()
    {
        var status = ReadingSchedulePolicy.Evaluate(
            Schedule(), [W(ScheduleDayType.Weekday, "07:00", "20:30")], Vn(21, 10, 0));

        Assert.Equal(ReadingTimeState.Outside, status.State);
        Assert.Equal(Vn(23, 7, 0), status.NextAllowedAt);
    }

    [Fact]
    public void Evaluate_ReadingStartedBeforeWindowEnd_GetsTenMinutesGrace()
    {
        var started = Vn(23, 20, 0);

        var atEnd = ReadingSchedulePolicy.Evaluate(Schedule(), Default, Vn(23, 20, 30), started);
        var lastMinute = ReadingSchedulePolicy.Evaluate(Schedule(), Default, Vn(23, 20, 39), started);
        var over = ReadingSchedulePolicy.Evaluate(Schedule(), Default, Vn(23, 20, 40), started);

        Assert.Equal(ReadingTimeState.Grace, atEnd.State);
        Assert.Equal(ReadingTimeEndReason.Window, atEnd.EndReason);
        Assert.Equal(Vn(23, 20, 30), atEnd.EndsAt);
        Assert.Equal(Vn(23, 20, 40), atEnd.GraceEndsAt);
        Assert.Equal(ReadingTimeState.Grace, lastMinute.State);
        Assert.Equal(ReadingTimeState.Outside, over.State);
    }

    [Fact]
    public void Evaluate_ResumedSessionStartedDaysAgo_StillGetsGrace() =>
        Assert.Equal(ReadingTimeState.Grace,
            ReadingSchedulePolicy.Evaluate(Schedule(), Default, Vn(23, 20, 35), Vn(20, 19, 0)).State);

    [Fact]
    public void Evaluate_WithoutReadingSession_HasNoGrace() =>
        Assert.Equal(ReadingTimeState.Outside, ReadingSchedulePolicy.Evaluate(Schedule(), Default, Vn(23, 20, 35)).State);

    [Fact]
    public void Evaluate_WindowGraceCrossesMidnight()
    {
        var status = ReadingSchedulePolicy.Evaluate(
            Schedule(), [W(ScheduleDayType.Weekday, "07:00", "23:59")], Vn(24, 0, 5), Vn(23, 23, 50));

        Assert.Equal(ReadingTimeState.Grace, status.State);
        Assert.Equal(Vn(24, 0, 9), status.GraceEndsAt);
    }

    [Fact]
    public void Evaluate_TouchingWindows_AreOneWindow()
    {
        var windows = new[] { W(ScheduleDayType.Weekday, "07:00", "08:00"), W(ScheduleDayType.Weekday, "08:00", "09:00") };

        var status = ReadingSchedulePolicy.Evaluate(Schedule(), windows, Vn(23, 7, 57));

        Assert.Equal(ReadingTimeState.Allowed, status.State);
        Assert.Equal(Vn(23, 9, 0), status.EndsAt);
    }

    // ---------- Giờ ngủ ----------

    [Fact]
    public void Evaluate_BeforeBedtime_EndsAtBedtime()
    {
        var status = ReadingSchedulePolicy.Evaluate(WithBedtime(), LongWeekday, Vn(23, 19, 0));

        Assert.Equal(ReadingTimeState.Allowed, status.State);
        Assert.Equal(ReadingTimeEndReason.Bedtime, status.EndReason);
        Assert.Equal(Vn(23, 20, 30), status.EndsAt);
        Assert.Equal(Vn(23, 20, 30), status.BedtimeAt);
    }

    [Fact]
    public void Evaluate_AfterBedtime_IsBedtimeUntilFirstWindowTomorrow()
    {
        var status = ReadingSchedulePolicy.Evaluate(WithBedtime(), LongWeekday, Vn(23, 21, 0));

        Assert.Equal(ReadingTimeState.Bedtime, status.State);
        Assert.Equal(Vn(23, 20, 30), status.BedtimeAt);
        Assert.Equal(Vn(24, 7, 0), status.NextAllowedAt);
    }

    [Fact]
    public void Evaluate_AfterMidnight_StillBedtime() =>
        Assert.Equal(ReadingTimeState.Bedtime, ReadingSchedulePolicy.Evaluate(WithBedtime(), LongWeekday, Vn(24, 2, 0)).State);

    [Fact]
    public void Evaluate_BedtimeWithoutWindows_WakesAtSix()
    {
        var night = ReadingSchedulePolicy.Evaluate(WithBedtime(), [], Vn(24, 5, 59));
        var morning = ReadingSchedulePolicy.Evaluate(WithBedtime(), [], Vn(24, 6, 0));

        Assert.Equal(ReadingTimeState.Bedtime, night.State);
        Assert.Equal(Vn(24, 6, 0), night.NextAllowedAt);
        Assert.Equal(ReadingTimeState.Allowed, morning.State);
    }

    [Fact]
    public void Evaluate_ReadingAtBedtime_GetsGraceThenBedtime()
    {
        var started = Vn(23, 20, 0);

        var grace = ReadingSchedulePolicy.Evaluate(WithBedtime(), LongWeekday, Vn(23, 20, 35), started);
        var over = ReadingSchedulePolicy.Evaluate(WithBedtime(), LongWeekday, Vn(23, 20, 40), started);

        Assert.Equal(ReadingTimeState.Grace, grace.State);
        Assert.Equal(ReadingTimeEndReason.Bedtime, grace.EndReason);
        Assert.Equal(Vn(23, 20, 40), grace.GraceEndsAt);
        Assert.Equal(ReadingTimeState.Bedtime, over.State);
    }

    [Fact]
    public void Evaluate_WeekendUsesWeekendBedtime()
    {
        Assert.Equal(ReadingTimeState.Bedtime, ReadingSchedulePolicy.Evaluate(WithBedtime(), [], Vn(20, 20, 45)).State);
        var saturday = ReadingSchedulePolicy.Evaluate(WithBedtime(), [], Vn(21, 20, 45));
        Assert.Equal(ReadingTimeState.Allowed, saturday.State);
        Assert.Equal(Vn(21, 21, 0), saturday.EndsAt);
    }

    // ---------- Thời gian màn hình ----------

    [Fact]
    public void AddScreenTime_ShortGap_IsCounted()
    {
        var schedule = WithScreenLimit(0);

        Assert.True(ReadingSchedulePolicy.AddScreenTime(schedule, Vn(23, 10, 0).AddSeconds(-70), Vn(23, 10, 0)));
        Assert.Equal(70, schedule.UsageSeconds);
    }

    [Fact]
    public void AddScreenTime_GapOverTwoMinutes_IsNotCounted()
    {
        var schedule = WithScreenLimit(5);

        Assert.False(ReadingSchedulePolicy.AddScreenTime(schedule, Vn(23, 10, 0).AddMinutes(-3), Vn(23, 10, 0)));
        Assert.Equal(300, schedule.UsageSeconds);
    }

    [Fact]
    public void AddScreenTime_NewDay_ResetsCounter()
    {
        var schedule = WithScreenLimit(50, usageDay: 22);

        Assert.True(ReadingSchedulePolicy.AddScreenTime(schedule, Vn(23, 10, 0).AddSeconds(-60), Vn(23, 10, 0)));
        Assert.Equal(new DateOnly(2026, 11, 23), schedule.UsageDate);
        Assert.Equal(60, schedule.UsageSeconds);
    }

    [Fact]
    public void Evaluate_ScreenAlmostUsedUp_IsEndingSoon()
    {
        var status = ReadingSchedulePolicy.Evaluate(WithScreenLimit(41), [], Vn(23, 10, 0));

        Assert.Equal(ReadingTimeState.EndingSoon, status.State);
        Assert.Equal(ReadingTimeEndReason.ScreenLimit, status.EndReason);
        Assert.Equal(Vn(23, 10, 4), status.EndsAt);
        Assert.Equal(41, status.ScreenMinutesUsed);
        Assert.Equal(45, status.ScreenMinutesLimit);
    }

    [Fact]
    public void Evaluate_ScreenUsedUp_IsScreenLimitReached() =>
        Assert.Equal(ReadingTimeState.ScreenLimitReached,
            ReadingSchedulePolicy.Evaluate(WithScreenLimit(45), [], Vn(23, 10, 0)).State);

    [Fact]
    public void Evaluate_ScreenUsedUpWhileReading_GraceUpToTenMoreMinutes()
    {
        var grace = ReadingSchedulePolicy.Evaluate(WithScreenLimit(50), [], Vn(23, 10, 0), Vn(23, 9, 30));
        var over = ReadingSchedulePolicy.Evaluate(WithScreenLimit(55), [], Vn(23, 10, 0), Vn(23, 9, 30));

        Assert.Equal(ReadingTimeState.Grace, grace.State);
        Assert.Equal(ReadingTimeEndReason.ScreenLimit, grace.EndReason);
        Assert.Equal(Vn(23, 10, 5), grace.GraceEndsAt);
        Assert.Equal(ReadingTimeState.ScreenLimitReached, over.State);
    }

    [Fact]
    public void Evaluate_UsageFromYesterday_DoesNotCount()
    {
        var status = ReadingSchedulePolicy.Evaluate(WithScreenLimit(500, usageDay: 22), [], Vn(23, 10, 0));

        Assert.Equal(ReadingTimeState.Allowed, status.State);
        Assert.Equal(0, status.ScreenMinutesUsed);
    }

    [Fact]
    public void Evaluate_Weekend_UsesWeekendScreenLimit() =>
        Assert.Equal(ReadingTimeState.Allowed,
            ReadingSchedulePolicy.Evaluate(WithScreenLimit(60, usageDay: 21), [], Vn(21, 10, 0)).State);

    // ---------- Nghỉ mắt và thứ tự ưu tiên ----------

    [Fact]
    public void Evaluate_DuringBreak_IsBreakWithActivity()
    {
        var schedule = Schedule(breakEnabled: true);
        schedule.BreakUntil = Vn(23, 10, 3);

        var status = ReadingSchedulePolicy.Evaluate(schedule, Default, Vn(23, 10, 0));

        Assert.Equal(ReadingTimeState.Break, status.State);
        Assert.Equal(Vn(23, 10, 3), status.BreakUntil);
        Assert.NotNull(status.BreakActivity);
    }

    [Fact]
    public void Evaluate_BreakOver_IsNotBreak()
    {
        var schedule = Schedule(breakEnabled: true);
        schedule.BreakUntil = Vn(23, 10, 0);

        Assert.Equal(ReadingTimeState.Allowed, ReadingSchedulePolicy.Evaluate(schedule, Default, Vn(23, 10, 0)).State);
    }

    [Fact]
    public void Evaluate_BreakBeatsBedtime()
    {
        var schedule = WithBedtime();
        schedule.BreakEnabled = true;
        schedule.BreakUntil = Vn(23, 21, 3);

        Assert.Equal(ReadingTimeState.Break, ReadingSchedulePolicy.Evaluate(schedule, LongWeekday, Vn(23, 21, 0)).State);
    }

    [Fact]
    public void Evaluate_BedtimeBeatsScreenLimit()
    {
        var schedule = WithScreenLimit(60);
        schedule.BedtimeWeekday = T("20:30");

        Assert.Equal(ReadingTimeState.Bedtime, ReadingSchedulePolicy.Evaluate(schedule, [], Vn(23, 21, 0)).State);
    }

    [Fact]
    public void Evaluate_ScreenLimitBeatsOutside() =>
        Assert.Equal(ReadingTimeState.ScreenLimitReached,
            ReadingSchedulePolicy.Evaluate(WithScreenLimit(60), Default, Vn(23, 6, 0)).State);

    [Fact]
    public void PickBreakActivity_RotatesAmongSelectedOnly()
    {
        var schedule = Schedule(breakEnabled: true);
        schedule.BreakRemindEyes = false;
        schedule.BreakUntil = Vn(23, 10, 0);
        var first = ReadingSchedulePolicy.PickBreakActivity(schedule);
        schedule.BreakUntil = Vn(23, 10, 1);
        var second = ReadingSchedulePolicy.PickBreakActivity(schedule);

        Assert.NotEqual(first, second);
        Assert.Contains(first, new BreakActivity?[] { BreakActivity.Water, BreakActivity.Move });
        Assert.Contains(second, new BreakActivity?[] { BreakActivity.Water, BreakActivity.Move });
    }

    [Fact]
    public void PickBreakActivity_NoneSelected_IsNull()
    {
        var schedule = Schedule(breakEnabled: true);
        schedule.BreakRemindEyes = schedule.BreakRemindWater = schedule.BreakRemindMove = false;
        schedule.BreakUntil = Vn(23, 10, 0);

        Assert.Null(ReadingSchedulePolicy.PickBreakActivity(schedule));
    }

    [Theory]
    [InlineData("Outside", true)]
    [InlineData("Bedtime", true)]
    [InlineData("ScreenLimitReached", true)]
    [InlineData("Break", false)]
    [InlineData("Grace", false)]
    [InlineData("EndingSoon", false)]
    [InlineData(null, false)]
    public void EndsSession_OnlyForBlockingStates(string? state, bool expected) =>
        Assert.Equal(expected, ReadingSchedulePolicy.EndsSession(state));

    // ---------- Đếm đọc liên tục ----------

    [Fact]
    public void TrackReading_FirstSignal_StartsCounting()
    {
        var schedule = Schedule(breakEnabled: true);

        Assert.True(ReadingSchedulePolicy.TrackReading(schedule, Vn(23, 10, 0)));
        Assert.Equal(Vn(23, 10, 0), schedule.ContinuousReadingSince);
        Assert.Equal(Vn(23, 10, 0), schedule.LastReadingSeenAt);
    }

    [Fact]
    public void TrackReading_WithinAMinute_WritesNothing()
    {
        var schedule = Schedule(breakEnabled: true);
        ReadingSchedulePolicy.TrackReading(schedule, Vn(23, 10, 0));

        Assert.False(ReadingSchedulePolicy.TrackReading(schedule, Vn(23, 10, 0).AddSeconds(50)));
    }

    [Fact]
    public void TrackReading_TwentyMinutesStraight_StartsFiveMinuteBreak()
    {
        var schedule = Schedule(breakEnabled: true);
        var start = Vn(23, 10, 0);
        for (var minute = 0; minute < 20; minute++)
        {
            ReadingSchedulePolicy.TrackReading(schedule, start.AddMinutes(minute));
        }

        Assert.Null(schedule.BreakUntil);
        Assert.True(ReadingSchedulePolicy.TrackReading(schedule, start.AddMinutes(20)));
        Assert.Equal(start.AddMinutes(25), schedule.BreakUntil);
        Assert.Null(schedule.ContinuousReadingSince);
    }

    [Fact]
    public void TrackReading_DuringBreak_ChangesNothing()
    {
        var schedule = Schedule(breakEnabled: true);
        schedule.BreakUntil = Vn(23, 10, 5);

        Assert.False(ReadingSchedulePolicy.TrackReading(schedule, Vn(23, 10, 2)));
    }

    [Fact]
    public void TrackReading_AfterBreak_StartsNewCount()
    {
        var schedule = Schedule(breakEnabled: true);
        schedule.BreakUntil = Vn(23, 10, 5);

        Assert.True(ReadingSchedulePolicy.TrackReading(schedule, Vn(23, 10, 5)));
        Assert.Null(schedule.BreakUntil);
        Assert.Equal(Vn(23, 10, 5), schedule.ContinuousReadingSince);
    }

    [Fact]
    public void TrackReading_PauseAsLongAsBreak_ResetsCount()
    {
        var schedule = Schedule(breakEnabled: true);
        schedule.ContinuousReadingSince = Vn(23, 10, 0);
        schedule.LastReadingSeenAt = Vn(23, 10, 10);

        Assert.True(ReadingSchedulePolicy.TrackReading(schedule, Vn(23, 10, 15)));
        Assert.Equal(Vn(23, 10, 15), schedule.ContinuousReadingSince);
    }

    [Fact]
    public void TrackReading_OneMinuteBreakSetting_UsesTwoMinuteGap()
    {
        var schedule = Schedule(breakEnabled: true);
        schedule.BreakDurationMinutes = 1;
        schedule.ContinuousReadingSince = Vn(23, 10, 0);
        schedule.LastReadingSeenAt = Vn(23, 10, 5);

        Assert.True(ReadingSchedulePolicy.TrackReading(schedule, Vn(23, 10, 6)));
        Assert.Equal(Vn(23, 10, 0), schedule.ContinuousReadingSince);
    }

    [Fact]
    public void TrackReading_BreakDisabled_DoesNothing() =>
        Assert.False(ReadingSchedulePolicy.TrackReading(Schedule(breakEnabled: false), Vn(23, 10, 0)));

    // ---------- Validate ----------

    [Fact]
    public void Validate_FullSchedule_IsValid() =>
        Assert.Null(ReadingSchedulePolicy.Validate(Settings(
            [In(ScheduleDayType.Weekday, "07:00", "20:30"), In(ScheduleDayType.Weekend, "08:00", "11:00"),
             In(ScheduleDayType.Weekend, "15:00", "20:00")],
            bedtimeWeekday: "20:30", bedtimeWeekend: "21:00")));

    [Fact]
    public void Validate_NothingSet_IsValid() => Assert.Null(ReadingSchedulePolicy.Validate(Settings()));

    [Theory]
    [InlineData("08:00", "08:00")]
    [InlineData("09:00", "08:00")]
    public void Validate_StartNotBeforeEnd_IsRejected(string start, string end) =>
        Assert.Equal(ReadingSchedulePolicy.StartBeforeEndMessage,
            ReadingSchedulePolicy.Validate(Settings([In(ScheduleDayType.Weekday, start, end)])));

    [Fact]
    public void Validate_ThreeWindowsSameDayType_IsRejected() =>
        Assert.Equal(ReadingSchedulePolicy.MaxWindowsMessage, ReadingSchedulePolicy.Validate(Settings(
            [In(ScheduleDayType.Weekday, "06:00", "07:00"), In(ScheduleDayType.Weekday, "12:00", "13:00"),
             In(ScheduleDayType.Weekday, "18:00", "19:00")])));

    [Fact]
    public void Validate_OverlappingWeekday_IsRejected() =>
        Assert.Equal("Hai khung giờ ngày thường đang chồng nhau.", ReadingSchedulePolicy.Validate(Settings(
            [In(ScheduleDayType.Weekday, "07:00", "09:00"), In(ScheduleDayType.Weekday, "08:30", "10:00")])));

    [Fact]
    public void Validate_OverlappingWeekend_IsRejected() =>
        Assert.Equal("Hai khung giờ cuối tuần đang chồng nhau.", ReadingSchedulePolicy.Validate(Settings(
            [In(ScheduleDayType.Weekend, "15:00", "20:00"), In(ScheduleDayType.Weekend, "08:00", "15:30")])));

    [Fact]
    public void Validate_TouchingWindows_AreValid() =>
        Assert.Null(ReadingSchedulePolicy.Validate(Settings(
            [In(ScheduleDayType.Weekday, "07:00", "08:00"), In(ScheduleDayType.Weekday, "08:00", "09:00")])));

    [Fact]
    public void Validate_UnknownDayType_IsRejected() =>
        Assert.Equal(ReadingSchedulePolicy.InvalidDayTypeMessage,
            ReadingSchedulePolicy.Validate(Settings([In((ScheduleDayType)0, "07:00", "08:00")])));

    [Theory]
    [InlineData(14)]
    [InlineData(61)]
    public void Validate_BreakAfterOutOfRange_IsRejected(int minutes) =>
        Assert.Equal(ReadingSchedulePolicy.BreakAfterMessage, ReadingSchedulePolicy.Validate(Settings(breakAfter: minutes)));

    [Theory]
    [InlineData(0)]
    [InlineData(16)]
    public void Validate_BreakDurationOutOfRange_IsRejected(int minutes) =>
        Assert.Equal(ReadingSchedulePolicy.BreakDurationMessage, ReadingSchedulePolicy.Validate(Settings(breakDuration: minutes)));

    [Fact]
    public void Validate_BreakWithoutActivity_IsRejected() =>
        Assert.Equal(ReadingSchedulePolicy.BreakActivityRequiredMessage,
            ReadingSchedulePolicy.Validate(Settings(eyes: false, water: false, move: false)));

    [Fact]
    public void Validate_BreakOffWithoutActivity_IsValid() =>
        Assert.Null(ReadingSchedulePolicy.Validate(Settings(breakEnabled: false, eyes: false, water: false, move: false)));

    [Theory]
    [InlineData(9, 120)]
    [InlineData(60, 241)]
    public void Validate_ScreenLimitOutOfRange_IsRejected(int weekday, int weekend) =>
        Assert.Equal(ReadingSchedulePolicy.ScreenLimitMessage,
            ReadingSchedulePolicy.Validate(Settings(screenWeekday: weekday, screenWeekend: weekend)));

    [Theory]
    [InlineData("17:59", null)]
    [InlineData(null, "23:31")]
    public void Validate_BedtimeOutOfRange_IsRejected(string? weekday, string? weekend) =>
        Assert.Equal(ReadingSchedulePolicy.BedtimeRangeMessage,
            ReadingSchedulePolicy.Validate(Settings(bedtimeWeekday: weekday, bedtimeWeekend: weekend)));

    [Fact]
    public void Validate_BedtimeBoundaries_AreValid() =>
        Assert.Null(ReadingSchedulePolicy.Validate(Settings(bedtimeWeekday: "18:00", bedtimeWeekend: "23:30")));

    // ---------- Câu báo ----------

    [Fact]
    public void ParentMessages_NameTheirTimes()
    {
        Assert.Equal("Ngoài khung giờ đọc của bé (khung kế tiếp: Thứ 7 08:00).", ReadingSchedulePolicy.ParentOutsideMessage(Vn(28, 8, 0)));
        Assert.Equal("Ngoài khung giờ đọc của bé (khung kế tiếp: Chủ nhật 08:00).", ReadingSchedulePolicy.ParentOutsideMessage(Vn(29, 8, 0)));
        Assert.Equal("Ngoài khung giờ đọc của bé (khung kế tiếp: Thứ 2 07:00).", ReadingSchedulePolicy.ParentOutsideMessage(Vn(23, 7, 0)));
        Assert.Equal("Ngoài khung giờ đọc của bé.", ReadingSchedulePolicy.ParentOutsideMessage(null));
        Assert.Equal("Đã qua giờ đi ngủ của bé (20:30).", ReadingSchedulePolicy.ParentBedtimeMessage(Vn(23, 20, 30)));
        Assert.Equal("Bé đã dùng hết 45 phút hôm nay.", ReadingSchedulePolicy.ParentScreenLimitMessage(45));
    }

    [Fact]
    public void BreakMessage_RoundsRemainingMinutesUp() =>
        Assert.Equal("Bé nghỉ mắt một chút nhé, còn 5 phút.",
            ReadingSchedulePolicy.BreakMessage(Vn(23, 10, 4).AddSeconds(30), Vn(23, 10, 0)));

    [Fact]
    public void MessageFor_BreakAppendsActivity()
    {
        var status = new ReadingTimeStatus
        {
            State = ReadingTimeState.Break, BreakUntil = Vn(23, 10, 3), BreakActivity = BreakActivity.Water
        };

        Assert.Equal("Bé nghỉ mắt một chút nhé, còn 3 phút. Bé uống một ngụm nước nhé!",
            ReadingSchedulePolicy.MessageFor(status, Vn(23, 10, 0)));
    }

    [Fact]
    public void MessageFor_AllowedHasNoMessage() =>
        Assert.Null(ReadingSchedulePolicy.MessageFor(ReadingTimeStatus.Free, Vn(23, 10, 0)));
}
```

- [ ] **Step 2: Chạy test để thấy đỏ**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ReadingSchedulePolicyTests"`
Expected: FAIL do lỗi biên dịch (thiếu namespace `StoryPlatform.Application.Features.ChildProfiles.ReadingTime`).

- [ ] **Step 3: Viết `ReadingSchedulePolicy`**

`src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/ReadingSchedulePolicy.cs`:

```csharp
using System.Globalization;
using StoryPlatform.Application.Common.Time;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ChildProfiles.ReadingTime;

public enum ReadingTimeState
{
    Allowed,
    EndingSoon,
    Grace,
    Outside,
    Bedtime,
    ScreenLimitReached,
    Break
}

/// <summary>Mốc kết thúc gần nhất khiến bé phải dừng.</summary>
public enum ReadingTimeEndReason
{
    Window,
    Bedtime,
    ScreenLimit
}

/// <summary>Lời nhắc trên màn nghỉ mắt.</summary>
public enum BreakActivity
{
    Eyes,
    Water,
    Move
}

/// <summary>Trạng thái "Thời gian &amp; thói quen" tại một thời điểm. Mọi mốc là UTC.</summary>
public sealed record ReadingTimeStatus
{
    public static readonly ReadingTimeStatus Free = new() { State = ReadingTimeState.Allowed };

    public ReadingTimeState State { get; init; }
    public ReadingTimeEndReason? EndReason { get; init; }
    public DateTime? EndsAt { get; init; }
    public DateTime? GraceEndsAt { get; init; }
    public DateTime? BreakUntil { get; init; }
    public BreakActivity? BreakActivity { get; init; }
    public DateTime? NextAllowedAt { get; init; }
    /// <summary>Giờ ngủ đang áp dụng (khi Bedtime) hoặc sắp tới trong hôm nay.</summary>
    public DateTime? BedtimeAt { get; init; }
    public int? ScreenMinutesUsed { get; init; }
    public int? ScreenMinutesLimit { get; init; }
}

public readonly record struct ScheduleWindowInput(ScheduleDayType DayType, TimeOnly Start, TimeOnly End);

public sealed record ScheduleSettingsInput(
    bool BreakEnabled,
    int BreakAfterMinutes,
    int BreakDurationMinutes,
    bool RemindEyes,
    bool RemindWater,
    bool RemindMove,
    int ScreenLimitWeekdayMinutes,
    int ScreenLimitWeekendMinutes,
    TimeOnly? BedtimeWeekday,
    TimeOnly? BedtimeWeekend,
    IReadOnlyCollection<ScheduleWindowInput> Windows);

/// <summary>
/// Luật "Thời gian &amp; thói quen" của hồ sơ trẻ (giờ Việt Nam): khung giờ, giờ ngủ, giới hạn màn hình,
/// nghỉ mắt bắt buộc; báo trước 5 phút, gia hạn 10 phút cho truyện đang đọc. Không truy cập DB.
/// </summary>
public static class ReadingSchedulePolicy
{
    public static readonly TimeSpan WarningLead = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan GracePeriod = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan MinimumRestGap = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan StateWriteInterval = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan MaxCountedGap = TimeSpan.FromMinutes(2);
    public static readonly TimeOnly EarliestBedtime = new(18, 0);
    public static readonly TimeOnly LatestBedtime = new(23, 30);
    public static readonly TimeOnly DefaultWakeTime = new(6, 0);

    public const int MaxWindowsPerDayType = 2;
    public const int MinBreakAfterMinutes = 15;
    public const int MaxBreakAfterMinutes = 60;
    public const int MinBreakDurationMinutes = 1;
    public const int MaxBreakDurationMinutes = 15;
    public const int MinScreenLimitMinutes = 10;
    public const int MaxScreenLimitMinutes = 240;

    public const string BreakErrorCode = "READING_TIME_BREAK";
    public const string BedtimeErrorCode = "READING_TIME_BEDTIME";
    public const string ScreenLimitErrorCode = "READING_TIME_SCREEN_LIMIT";
    public const string OutsideErrorCode = "READING_TIME_OUTSIDE";

    public const string ChildOutsideMessage = "Giờ đọc hôm nay hết rồi, hẹn bé lần sau nhé!";
    public const string ChildBedtimeMessage = "Đến giờ đi ngủ rồi, chúc bé ngủ ngon!";
    public const string ChildScreenLimitMessage = "Hôm nay bé dùng đủ thời gian rồi, mai mình đọc tiếp nhé!";
    public const string ChildTimeUpMessage = "Hết giờ đọc rồi, hẹn bé lần sau nhé!";
    public const string EndingSoonMessage = "Sắp đến giờ nghỉ rồi, bé đọc nốt nhé!";
    public const string GraceMessage = "Đến giờ nghỉ rồi, bé đọc nốt đoạn này nhé!";

    public const string InvalidTimeMessage = "Giờ không hợp lệ, hãy dùng dạng HH:mm.";
    public const string InvalidDayTypeMessage = "Loại ngày không hợp lệ.";
    public const string StartBeforeEndMessage = "Giờ bắt đầu phải trước giờ kết thúc.";
    public const string MaxWindowsMessage = "Mỗi loại ngày tối đa 2 khung giờ.";
    public const string BreakAfterMessage = "Nghỉ sau mỗi 15–60 phút đọc.";
    public const string BreakDurationMessage = "Thời gian nghỉ từ 1 đến 15 phút.";
    public const string BreakActivityRequiredMessage = "Hãy chọn ít nhất một lời nhắc khi nghỉ (mắt, uống nước, vận động).";
    public const string ScreenLimitMessage = "Giới hạn màn hình từ 10 đến 240 phút mỗi ngày.";
    public const string BedtimeRangeMessage = "Giờ đi ngủ phải từ 18:00 đến 23:30.";

    public static string OverlapMessage(ScheduleDayType dayType) =>
        $"Hai khung giờ {(dayType == ScheduleDayType.Weekday ? "ngày thường" : "cuối tuần")} đang chồng nhau.";

    public static ScheduleDayType DayTypeOf(DateTime localDate) =>
        localDate.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday
            ? ScheduleDayType.Weekend
            : ScheduleDayType.Weekday;

    /// <param name="readingStartedAtUtc">Lúc phiên đọc đang mở bắt đầu; có giá trị thì được xét gia hạn.</param>
    public static ReadingTimeStatus Evaluate(
        ReadingSchedule? schedule, IReadOnlyCollection<ReadingScheduleWindow> windows,
        DateTime nowUtc, DateTime? readingStartedAtUtc = null)
    {
        if (schedule is not { Enabled: true })
        {
            return ReadingTimeStatus.Free;
        }

        var today = VietnamTime.LocalDate(nowUtc);
        var limitSeconds = ScreenLimitSeconds(schedule, today);
        var usedSeconds = UsedSecondsOn(schedule, today);
        var night = BedtimePeriodAt(schedule, windows, nowUtc);
        var status = new ReadingTimeStatus
        {
            State = ReadingTimeState.Allowed,
            BedtimeAt = night?.StartUtc ?? UpcomingBedtime(schedule, today, nowUtc),
            ScreenMinutesUsed = limitSeconds == null ? null : usedSeconds / 60,
            ScreenMinutesLimit = limitSeconds / 60
        };

        // 1. Nghỉ mắt
        if (schedule.BreakEnabled && schedule.BreakUntil is { } breakUntil && nowUtc < breakUntil)
        {
            return status with
            {
                State = ReadingTimeState.Break, BreakUntil = breakUntil, BreakActivity = PickBreakActivity(schedule)
            };
        }

        // 2. Giờ ngủ
        if (night is { } period)
        {
            return readingStartedAtUtc < period.StartUtc && nowUtc < period.StartUtc + GracePeriod
                ? status with
                {
                    State = ReadingTimeState.Grace, EndReason = ReadingTimeEndReason.Bedtime,
                    EndsAt = period.StartUtc, GraceEndsAt = period.StartUtc + GracePeriod
                }
                : status with { State = ReadingTimeState.Bedtime, NextAllowedAt = period.EndUtc };
        }

        // 3. Hết phút màn hình
        if (limitSeconds is { } limit && usedSeconds >= limit)
        {
            var graceLimit = limit + (int)GracePeriod.TotalSeconds;
            return readingStartedAtUtc != null && usedSeconds < graceLimit
                ? status with
                {
                    State = ReadingTimeState.Grace, EndReason = ReadingTimeEndReason.ScreenLimit,
                    GraceEndsAt = nowUtc.AddSeconds(graceLimit - usedSeconds)
                }
                : status with { State = ReadingTimeState.ScreenLimitReached };
        }

        // 4. Ngoài khung
        (DateTime StartUtc, DateTime EndUtc)? window = null;
        if (windows.Count > 0)
        {
            window = FindInterval(windows, nowUtc);
            if (window == null)
            {
                if (readingStartedAtUtc is { } startedAt
                    && LatestEndAtOrBefore(windows, nowUtc) is { } lastEnd
                    && startedAt < lastEnd
                    && nowUtc < lastEnd + GracePeriod)
                {
                    return status with
                    {
                        State = ReadingTimeState.Grace, EndReason = ReadingTimeEndReason.Window,
                        EndsAt = lastEnd, GraceEndsAt = lastEnd + GracePeriod
                    };
                }

                return status with { State = ReadingTimeState.Outside, NextAllowedAt = NextWindowStart(windows, nowUtc) };
            }
        }

        // 5. Được dùng: mốc kết thúc sớm nhất
        var ends = new List<(DateTime At, ReadingTimeEndReason Reason)>();
        if (window is { } current)
        {
            ends.Add((current.EndUtc, ReadingTimeEndReason.Window));
        }

        if (status.BedtimeAt is { } bedtime)
        {
            ends.Add((bedtime, ReadingTimeEndReason.Bedtime));
        }

        if (limitSeconds is { } dailyLimit)
        {
            ends.Add((nowUtc.AddSeconds(dailyLimit - usedSeconds), ReadingTimeEndReason.ScreenLimit));
        }

        if (ends.Count == 0)
        {
            return status;
        }

        var first = ends.MinBy(end => end.At);
        return status with
        {
            State = first.At - nowUtc <= WarningLead ? ReadingTimeState.EndingSoon : ReadingTimeState.Allowed,
            EndReason = first.Reason,
            EndsAt = first.At
        };
    }

    /// <summary>Cập nhật bộ đếm đọc liên tục khi app gọi signal. Trả true nếu có thay đổi cần lưu.</summary>
    public static bool TrackReading(ReadingSchedule schedule, DateTime nowUtc)
    {
        if (!schedule.Enabled || !schedule.BreakEnabled)
        {
            return false;
        }

        if (schedule.BreakUntil is { } breakUntil)
        {
            if (nowUtc < breakUntil)
            {
                return false;
            }

            schedule.BreakUntil = null;
            schedule.ContinuousReadingSince = nowUtc;
            schedule.LastReadingSeenAt = nowUtc;
            return true;
        }

        var restGap = TimeSpan.FromMinutes(Math.Max(schedule.BreakDurationMinutes, MinimumRestGap.TotalMinutes));
        if (schedule.ContinuousReadingSince == null
            || schedule.LastReadingSeenAt == null
            || nowUtc - schedule.LastReadingSeenAt.Value >= restGap)
        {
            schedule.ContinuousReadingSince = nowUtc;
            schedule.LastReadingSeenAt = nowUtc;
            return true;
        }

        if (nowUtc - schedule.ContinuousReadingSince.Value >= TimeSpan.FromMinutes(schedule.BreakAfterMinutes))
        {
            schedule.BreakUntil = nowUtc.AddMinutes(schedule.BreakDurationMinutes);
            schedule.ContinuousReadingSince = null;
            schedule.LastReadingSeenAt = nowUtc;
            return true;
        }

        if (nowUtc - schedule.LastReadingSeenAt.Value >= StateWriteInterval)
        {
            schedule.LastReadingSeenAt = nowUtc;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Cộng thời gian dùng app khi middleware ghi hoạt động của phiên bé. Khoảng cách &gt; 2 phút coi như bé đã rời app.
    /// Trả true nếu có thay đổi cần lưu.
    /// </summary>
    public static bool AddScreenTime(ReadingSchedule schedule, DateTime previousActivityUtc, DateTime nowUtc)
    {
        var today = DateOnly.FromDateTime(VietnamTime.LocalDate(nowUtc));
        var changed = false;
        if (schedule.UsageDate != today)
        {
            schedule.UsageDate = today;
            schedule.UsageSeconds = 0;
            changed = true;
        }

        var gap = nowUtc - previousActivityUtc;
        if (gap > TimeSpan.Zero && gap <= MaxCountedGap)
        {
            schedule.UsageSeconds += (int)gap.TotalSeconds;
            changed = true;
        }

        return changed;
    }

    /// <summary>Câu lỗi đầu tiên, hoặc null khi hợp lệ.</summary>
    public static string? Validate(ScheduleSettingsInput input)
    {
        if (input.BreakAfterMinutes is < MinBreakAfterMinutes or > MaxBreakAfterMinutes)
        {
            return BreakAfterMessage;
        }

        if (input.BreakDurationMinutes is < MinBreakDurationMinutes or > MaxBreakDurationMinutes)
        {
            return BreakDurationMessage;
        }

        if (input.BreakEnabled && !input.RemindEyes && !input.RemindWater && !input.RemindMove)
        {
            return BreakActivityRequiredMessage;
        }

        if (input.ScreenLimitWeekdayMinutes is < MinScreenLimitMinutes or > MaxScreenLimitMinutes
            || input.ScreenLimitWeekendMinutes is < MinScreenLimitMinutes or > MaxScreenLimitMinutes)
        {
            return ScreenLimitMessage;
        }

        foreach (var bedtime in new[] { input.BedtimeWeekday, input.BedtimeWeekend })
        {
            if (bedtime is { } value && (value < EarliestBedtime || value > LatestBedtime))
            {
                return BedtimeRangeMessage;
            }
        }

        foreach (var window in input.Windows)
        {
            if (!Enum.IsDefined(window.DayType))
            {
                return InvalidDayTypeMessage;
            }

            if (window.Start >= window.End)
            {
                return StartBeforeEndMessage;
            }
        }

        foreach (var group in input.Windows.GroupBy(window => window.DayType))
        {
            var ordered = group.OrderBy(window => window.Start).ToList();
            if (ordered.Count > MaxWindowsPerDayType)
            {
                return MaxWindowsMessage;
            }

            for (var i = 1; i < ordered.Count; i++)
            {
                if (ordered[i].Start < ordered[i - 1].End)
                {
                    return OverlapMessage(group.Key);
                }
            }
        }

        return null;
    }

    /// <summary>Lời nhắc của lượt nghỉ: xoay vòng trong các loại đã bật, cố định trong cùng một lượt nghỉ.</summary>
    public static BreakActivity? PickBreakActivity(ReadingSchedule schedule)
    {
        var options = new List<BreakActivity>();
        if (schedule.BreakRemindEyes)
        {
            options.Add(BreakActivity.Eyes);
        }

        if (schedule.BreakRemindWater)
        {
            options.Add(BreakActivity.Water);
        }

        if (schedule.BreakRemindMove)
        {
            options.Add(BreakActivity.Move);
        }

        if (options.Count == 0 || schedule.BreakUntil is not { } breakUntil)
        {
            return null;
        }

        return options[(int)(breakUntil.Ticks / TimeSpan.TicksPerMinute % options.Count)];
    }

    /// <summary>Trạng thái làm phiên đọc đang mở phải kết thúc (sau khi hết gia hạn).</summary>
    public static bool EndsSession(string? state) =>
        state is nameof(ReadingTimeState.Outside)
            or nameof(ReadingTimeState.Bedtime)
            or nameof(ReadingTimeState.ScreenLimitReached);

    public static string? MessageFor(ReadingTimeStatus status, DateTime nowUtc) => status.State switch
    {
        ReadingTimeState.EndingSoon => EndingSoonMessage,
        ReadingTimeState.Grace => GraceMessage,
        ReadingTimeState.Outside => ChildOutsideMessage,
        ReadingTimeState.Bedtime => ChildBedtimeMessage,
        ReadingTimeState.ScreenLimitReached => ChildScreenLimitMessage,
        ReadingTimeState.Break => status.BreakActivity is { } activity
            ? $"{BreakMessage(status.BreakUntil ?? nowUtc, nowUtc)} {BreakActivityMessage(activity)}"
            : BreakMessage(status.BreakUntil ?? nowUtc, nowUtc),
        _ => null
    };

    public static string BreakMessage(DateTime breakUntilUtc, DateTime nowUtc)
    {
        var minutes = Math.Max(1, (int)Math.Ceiling((breakUntilUtc - nowUtc).TotalMinutes));
        return $"Bé nghỉ mắt một chút nhé, còn {minutes} phút.";
    }

    public static string BreakActivityMessage(BreakActivity activity) => activity switch
    {
        BreakActivity.Eyes => "Nhìn ra xa một chút cho mắt nghỉ nhé!",
        BreakActivity.Water => "Bé uống một ngụm nước nhé!",
        _ => "Bé đứng dậy vươn vai, nhảy nhẹ vài cái nhé!"
    };

    public static string ParentOutsideMessage(DateTime? nextWindowStartUtc)
    {
        if (nextWindowStartUtc is not { } next)
        {
            return "Ngoài khung giờ đọc của bé.";
        }

        var local = next + VietnamTime.Offset;
        var day = local.DayOfWeek == DayOfWeek.Sunday ? "Chủ nhật" : $"Thứ {(int)local.DayOfWeek + 1}";
        return $"Ngoài khung giờ đọc của bé (khung kế tiếp: {day} {LocalTime(next)}).";
    }

    public static string ParentBedtimeMessage(DateTime? bedtimeUtc) =>
        bedtimeUtc is { } bedtime ? $"Đã qua giờ đi ngủ của bé ({LocalTime(bedtime)})." : "Đã qua giờ đi ngủ của bé.";

    public static string ParentScreenLimitMessage(int? limitMinutes) => $"Bé đã dùng hết {limitMinutes} phút hôm nay.";

    private static string LocalTime(DateTime utc) =>
        (utc + VietnamTime.Offset).ToString("HH:mm", CultureInfo.InvariantCulture);

    private static int? ScreenLimitSeconds(ReadingSchedule schedule, DateTime localDate) =>
        !schedule.ScreenLimitEnabled
            ? null
            : (DayTypeOf(localDate) == ScheduleDayType.Weekday
                ? schedule.ScreenLimitWeekdayMinutes
                : schedule.ScreenLimitWeekendMinutes) * 60;

    private static int UsedSecondsOn(ReadingSchedule schedule, DateTime localDate) =>
        schedule.UsageDate == DateOnly.FromDateTime(localDate) ? schedule.UsageSeconds : 0;

    private static TimeOnly? BedtimeOf(ReadingSchedule schedule, DateTime localDate) =>
        DayTypeOf(localDate) == ScheduleDayType.Weekday ? schedule.BedtimeWeekday : schedule.BedtimeWeekend;

    private static DateTime? UpcomingBedtime(ReadingSchedule schedule, DateTime today, DateTime nowUtc) =>
        BedtimeOf(schedule, today) is { } bedtime && ToUtc(today, bedtime) > nowUtc ? ToUtc(today, bedtime) : null;

    // Giai đoạn ngủ chứa nowUtc: từ giờ ngủ của ngày D tới giờ thức của D+1 (xét D = hôm qua và hôm nay).
    private static (DateTime StartUtc, DateTime EndUtc)? BedtimePeriodAt(
        ReadingSchedule schedule, IReadOnlyCollection<ReadingScheduleWindow> windows, DateTime nowUtc)
    {
        var today = VietnamTime.LocalDate(nowUtc);
        foreach (var day in new[] { today.AddDays(-1), today })
        {
            if (BedtimeOf(schedule, day) is not { } bedtime)
            {
                continue;
            }

            var start = ToUtc(day, bedtime);
            var end = WakeUtc(windows, day.AddDays(1));
            if (nowUtc >= start && nowUtc < end)
            {
                return (start, end);
            }
        }

        return null;
    }

    private static DateTime WakeUtc(IReadOnlyCollection<ReadingScheduleWindow> windows, DateTime localDate) =>
        IntervalsOn(windows, localDate).Select(interval => (DateTime?)interval.StartUtc).FirstOrDefault()
        ?? ToUtc(localDate, DefaultWakeTime);

    // Khung của một ngày (giờ Việt Nam) đổi sang UTC, xếp theo giờ bắt đầu; khung chạm nhau được gộp.
    private static IEnumerable<(DateTime StartUtc, DateTime EndUtc)> IntervalsOn(
        IReadOnlyCollection<ReadingScheduleWindow> windows, DateTime localDate)
    {
        var dayType = DayTypeOf(localDate);
        (DateTime StartUtc, DateTime EndUtc)? current = null;
        foreach (var window in windows.Where(value => value.DayType == dayType).OrderBy(value => value.StartTime))
        {
            var start = ToUtc(localDate, window.StartTime);
            var end = ToUtc(localDate, window.EndTime);
            if (current is { } open && start <= open.EndUtc)
            {
                current = (open.StartUtc, end > open.EndUtc ? end : open.EndUtc);
                continue;
            }

            if (current is { } done)
            {
                yield return done;
            }

            current = (start, end);
        }

        if (current is { } last)
        {
            yield return last;
        }
    }

    private static DateTime ToUtc(DateTime localDate, TimeOnly time) =>
        DateTime.SpecifyKind(localDate.Date + time.ToTimeSpan() - VietnamTime.Offset, DateTimeKind.Utc);

    private static (DateTime StartUtc, DateTime EndUtc)? FindInterval(
        IReadOnlyCollection<ReadingScheduleWindow> windows, DateTime instantUtc)
    {
        foreach (var interval in IntervalsOn(windows, VietnamTime.LocalDate(instantUtc)))
        {
            if (instantUtc >= interval.StartUtc && instantUtc < interval.EndUtc)
            {
                return interval;
            }
        }

        return null;
    }

    private static DateTime? LatestEndAtOrBefore(IReadOnlyCollection<ReadingScheduleWindow> windows, DateTime instantUtc)
    {
        var today = VietnamTime.LocalDate(instantUtc);
        return IntervalsOn(windows, today.AddDays(-1))
            .Concat(IntervalsOn(windows, today))
            .Select(interval => interval.EndUtc)
            .Where(end => end <= instantUtc)
            .Select(end => (DateTime?)end)
            .Max();
    }

    private static DateTime? NextWindowStart(IReadOnlyCollection<ReadingScheduleWindow> windows, DateTime nowUtc)
    {
        var today = VietnamTime.LocalDate(nowUtc);
        for (var offset = 0; offset <= 7; offset++)
        {
            foreach (var interval in IntervalsOn(windows, today.AddDays(offset)))
            {
                if (interval.StartUtc > nowUtc)
                {
                    return interval.StartUtc;
                }
            }
        }

        return null;
    }
}
```

- [ ] **Step 4: Chạy test để thấy xanh**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ReadingSchedulePolicyTests"`
Expected: PASS toàn bộ.

---

### Task 3: Service cấu hình, cổng kiểm tra và bộ đếm màn hình

**Việc này làm gì (nói dễ hiểu):**
Tạo phần xử lý phía máy chủ cho ba việc:
1. Phụ huynh xem và lưu cấu hình. Nếu chưa từng lưu thì trả gợi ý theo độ tuổi để form điền sẵn.
2. Một "cổng" để các chỗ khác hỏi: bé có được vào bây giờ không, trạng thái hiện tại là gì, và khi bé đang đọc thì đếm thời gian để bắt nghỉ.
3. Một bộ đếm cộng thời gian bé dùng app.

Lỗi chặn mang mã riêng để app phân biệt "nghỉ mắt", "giờ ngủ", "hết phút" và "ngoài giờ".

**Cần thêm / còn thiếu:**
- Đã có: `IUnitOfWork`, `IChildProfileAccessGuard.EnsureOwnerAsync` (403 "Bạn không có quyền với hồ sơ trẻ này."), `IAuditLogWriter.LogAsync`, `TimeProvider` (singleton trong Infrastructure), `BadRequestException`, `NotFoundException`, `AppException.ErrorCode`.
- Cần thêm: `ForbiddenException(message, errorCode)`; DTO; `IReadingScheduleService`, `IReadingTimeGate`, `IScreenTimeRecorder`; `ReadingScheduleService`; DI.
- Còn thiếu / ngoài phạm vi: controller (Task 4); gắn vào đăng nhập, đọc truyện và middleware (Task 5).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Common/Exceptions/AppException.cs`
- Create: `src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/DTOs/ReadingScheduleDtos.cs`
- Create: `src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/Interfaces/IReadingScheduleService.cs`
- Create: `src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/Services/ReadingScheduleService.cs`
- Modify: `src/Core/StoryPlatform.Application/DependencyInjection.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ChildProfiles/ReadingTime/ReadingScheduleServiceTests.cs`

**Interfaces:**
- Consumes: Task 1–2.
- Produces:
  - **`ForbiddenException`:** constructor `ForbiddenException(string message = "...", string? errorCode = null)`.
  - **DTO** (namespace `...ChildProfiles.ReadingTime.DTOs`):
    - `ReadingScheduleDto`: `ChildProfileId`, `Enabled`, `BedtimeWeekday?`, `BedtimeWeekend?`, `BreakEnabled`, `BreakAfterMinutes`, `BreakDurationMinutes`, `BreakRemindEyes`, `BreakRemindWater`, `BreakRemindMove`, `ScreenLimitEnabled`, `ScreenLimitWeekdayMinutes`, `ScreenLimitWeekendMinutes`, `List<ReadingScheduleWindowDto> Windows`, `IsSuggested`.
    - `ReadingScheduleWindowDto`: `DayType`, `Slot`, `StartTime`, `EndTime` (chuỗi).
    - `SetReadingScheduleRequestDto` và `SetReadingScheduleWindowRequestDto`: cùng các trường; các giờ là `string?`.
    - `ReadingTimeStatusDto`: `State`, `EndReason?`, `EndsAt?`, `GraceEndsAt?`, `BreakUntil?`, `BreakActivity?`, `NextAllowedAt?`, `BedtimeAt?`, `ScreenMinutesUsed?`, `ScreenMinutesLimit?`, `Message?`.
  - **Interface:**
    - `IReadingScheduleService.GetAsync(int childProfileId, int currentUserId, CancellationToken)` và `SetAsync(int childProfileId, int currentUserId, SetReadingScheduleRequestDto, CancellationToken)`, đều trả `Task<ReadingScheduleDto>`.
    - `IReadingTimeGate.EnsureCanStartAsync(int childProfileId, bool childFacing, CancellationToken)`, `GetStatusAsync(int, CancellationToken)`, `TrackReadingAsync(int, DateTime readingStartedAtUtc, CancellationToken)`.
    - `IScreenTimeRecorder.RecordActivityAsync(int childProfileId, DateTime previousActivityUtc, CancellationToken)`. Không gọi `SaveChanges`; caller tự lưu.
  - **`ReadingScheduleService`:** constructor `(IUnitOfWork, IChildProfileAccessGuard, IAuditLogWriter, TimeProvider)`, cài cả 3 interface. Audit action `"SET_READING_SCHEDULE"`.

- [ ] **Step 1: Viết test (đỏ)**

`tests/StoryPlatform.UnitTests/Features/ChildProfiles/ReadingTime/ReadingScheduleServiceTests.cs`:

```csharp
using System.Globalization;
using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime;
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.DTOs;
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.ReadingSessions;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildProfiles.ReadingTime;

public sealed class ReadingScheduleServiceTests
{
    private const int OwnerId = 7;
    private const int ChildId = 1;
    // Thứ Hai 23/11/2026, 10:00 giờ Việt Nam.
    private static readonly DateTime Now = new(2026, 11, 23, 3, 0, 0, DateTimeKind.Utc);

    private readonly InMemoryUnitOfWork _uow = new();
    private readonly Mock<IChildProfileAccessGuard> _guard = new();
    private readonly Mock<IAuditLogWriter> _audit = new();
    private readonly ManualTimeProvider _clock = new(Now);
    private readonly ChildProfile _child;
    private readonly ReadingScheduleService _sut;

    public ReadingScheduleServiceTests()
    {
        _child = _uow.Seed(new ChildProfile
        {
            Id = ChildId, OwnerUserId = OwnerId, Nickname = "Bé An", AgeBand = AgeBand.Age_6_8,
            Status = ChildProfileStatus.Active
        });
        _sut = new ReadingScheduleService(_uow, _guard.Object, _audit.Object, _clock);
    }

    private static TimeOnly T(string value) => TimeOnly.ParseExact(value, "HH:mm", CultureInfo.InvariantCulture);

    private ReadingSchedule SeedSchedule(bool breakEnabled, params (ScheduleDayType Type, string Start, string End)[] windows)
    {
        var schedule = _uow.Seed(new ReadingSchedule
        {
            Id = 1, ChildProfileId = ChildId, Enabled = true, BreakEnabled = breakEnabled,
            BreakAfterMinutes = 20, BreakDurationMinutes = 5
        });
        var id = 0;
        foreach (var window in windows)
        {
            id++;
            _uow.Seed(new ReadingScheduleWindow
            {
                Id = id, ReadingScheduleId = 1, DayType = window.Type, Slot = id,
                StartTime = T(window.Start), EndTime = T(window.End)
            });
        }

        return schedule;
    }

    private static SetReadingScheduleRequestDto Request(params (ScheduleDayType Type, string Start, string End)[] windows) => new()
    {
        Enabled = true, BedtimeWeekday = "20:30", BedtimeWeekend = "21:00",
        BreakEnabled = true, BreakAfterMinutes = 20, BreakDurationMinutes = 5,
        BreakRemindEyes = true, BreakRemindWater = false, BreakRemindMove = true,
        ScreenLimitEnabled = true, ScreenLimitWeekdayMinutes = 45, ScreenLimitWeekendMinutes = 90,
        Windows = windows.Select(window => new SetReadingScheduleWindowRequestDto
        {
            DayType = window.Type, StartTime = window.Start, EndTime = window.End
        }).ToList()
    };

    private static string[] Describe(ReadingScheduleDto dto) =>
        dto.Windows.Select(window => $"{window.DayType} {window.Slot} {window.StartTime}-{window.EndTime}").ToArray();

    // ---------- GetAsync ----------

    [Fact]
    public async Task Get_NoSchedule_Age6To8_ReturnsSuggestion()
    {
        var dto = await _sut.GetAsync(ChildId, OwnerId);

        Assert.True(dto.IsSuggested);
        Assert.False(dto.Enabled);
        Assert.Equal("20:30", dto.BedtimeWeekday);
        Assert.Equal("20:30", dto.BedtimeWeekend);
        Assert.True(dto.BreakEnabled);
        Assert.Equal(20, dto.BreakAfterMinutes);
        Assert.Equal(5, dto.BreakDurationMinutes);
        Assert.True(dto.BreakRemindEyes && dto.BreakRemindWater && dto.BreakRemindMove);
        Assert.True(dto.ScreenLimitEnabled);
        Assert.Equal(45, dto.ScreenLimitWeekdayMinutes);
        Assert.Equal(90, dto.ScreenLimitWeekendMinutes);
        Assert.Equal(new[] { "Weekday 1 18:00-20:00", "Weekend 1 08:00-11:00", "Weekend 2 15:00-20:00" }, Describe(dto));
        Assert.Empty(_uow.Items<ReadingSchedule>());
    }

    [Fact]
    public async Task Get_NoSchedule_Age9To10_ReturnsSuggestion()
    {
        _child.AgeBand = AgeBand.Age_9_10;

        var dto = await _sut.GetAsync(ChildId, OwnerId);

        Assert.Equal("21:00", dto.BedtimeWeekday);
        Assert.Equal(30, dto.BreakAfterMinutes);
        Assert.Equal(60, dto.ScreenLimitWeekdayMinutes);
        Assert.Equal(120, dto.ScreenLimitWeekendMinutes);
        Assert.Equal(new[] { "Weekday 1 18:00-20:30", "Weekend 1 08:00-11:30", "Weekend 2 15:00-20:30" }, Describe(dto));
    }

    [Fact]
    public async Task Get_NotOwner_IsForbidden()
    {
        _guard.Setup(guard => guard.EnsureOwnerAsync(ChildId, 99, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ForbiddenException("Bạn không có quyền với hồ sơ trẻ này."));

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.GetAsync(ChildId, 99));
    }

    // ---------- SetAsync ----------

    [Fact]
    public async Task Set_New_SavesEverythingWithSlotsOrderedByStart()
    {
        var dto = await _sut.SetAsync(ChildId, OwnerId, Request(
            (ScheduleDayType.Weekend, "15:00", "20:00"),
            (ScheduleDayType.Weekend, "08:00", "11:00"),
            (ScheduleDayType.Weekday, "18:00", "20:00")));

        Assert.False(dto.IsSuggested);
        Assert.Equal(new[] { "Weekday 1 18:00-20:00", "Weekend 1 08:00-11:00", "Weekend 2 15:00-20:00" }, Describe(dto));
        var schedule = Assert.Single(_uow.Items<ReadingSchedule>());
        Assert.Equal(T("20:30"), schedule.BedtimeWeekday);
        Assert.Equal(T("21:00"), schedule.BedtimeWeekend);
        Assert.False(schedule.BreakRemindWater);
        Assert.True(schedule.ScreenLimitEnabled);
        Assert.Equal(45, schedule.ScreenLimitWeekdayMinutes);
        Assert.All(_uow.Items<ReadingScheduleWindow>(), window => Assert.Equal(schedule.Id, window.ReadingScheduleId));
        _audit.Verify(audit => audit.LogAsync(OwnerId, "SET_READING_SCHEDULE", nameof(ReadingSchedule), schedule.Id,
            null, It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Set_EmptyBedtime_IsStoredAsNull()
    {
        var request = Request();
        request.BedtimeWeekday = null;
        request.BedtimeWeekend = "";

        var dto = await _sut.SetAsync(ChildId, OwnerId, request);

        Assert.Null(dto.BedtimeWeekday);
        Assert.Null(dto.BedtimeWeekend);
    }

    [Fact]
    public async Task Set_Existing_ReplacesWindowsClearsBreakStateKeepsUsage()
    {
        var schedule = SeedSchedule(true, (ScheduleDayType.Weekday, "07:00", "08:00"), (ScheduleDayType.Weekend, "08:00", "09:00"));
        schedule.BreakUntil = Now.AddMinutes(3);
        schedule.ContinuousReadingSince = Now.AddMinutes(-10);
        schedule.LastReadingSeenAt = Now;
        schedule.UsageDate = new DateOnly(2026, 11, 23);
        schedule.UsageSeconds = 1200;

        var dto = await _sut.SetAsync(ChildId, OwnerId, Request((ScheduleDayType.Weekday, "18:00", "20:00")));

        Assert.Equal(new[] { "Weekday 1 18:00-20:00" }, Describe(dto));
        Assert.Single(_uow.Items<ReadingScheduleWindow>());
        Assert.Null(schedule.BreakUntil);
        Assert.Null(schedule.ContinuousReadingSince);
        Assert.Null(schedule.LastReadingSeenAt);
        Assert.Equal(1200, schedule.UsageSeconds);
        _audit.Verify(audit => audit.LogAsync(OwnerId, "SET_READING_SCHEDULE", nameof(ReadingSchedule), schedule.Id,
            It.IsNotNull<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("7h", "08:00")]
    [InlineData("07:00", "")]
    [InlineData("25:00", "26:00")]
    public async Task Set_BadWindowTime_IsRejectedWithoutSaving(string start, string end)
    {
        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.SetAsync(ChildId, OwnerId, Request((ScheduleDayType.Weekday, start, end))));

        Assert.Equal(ReadingSchedulePolicy.InvalidTimeMessage, error.Message);
        Assert.Empty(_uow.Items<ReadingSchedule>());
    }

    [Fact]
    public async Task Set_BadBedtimeFormat_IsRejected()
    {
        var request = Request();
        request.BedtimeWeekday = "8:30pm";

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.SetAsync(ChildId, OwnerId, request));

        Assert.Equal(ReadingSchedulePolicy.InvalidTimeMessage, error.Message);
    }

    [Fact]
    public async Task Set_RuleViolation_UsesPolicyMessage()
    {
        var request = Request();
        request.ScreenLimitWeekdayMinutes = 5;

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.SetAsync(ChildId, OwnerId, request));

        Assert.Equal(ReadingSchedulePolicy.ScreenLimitMessage, error.Message);
        Assert.Empty(_uow.Items<ReadingSchedule>());
    }

    [Fact]
    public async Task Set_NotOwner_WritesNothing()
    {
        _guard.Setup(guard => guard.EnsureOwnerAsync(ChildId, 99, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ForbiddenException("Bạn không có quyền với hồ sơ trẻ này."));

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.SetAsync(ChildId, 99, Request()));
        Assert.Empty(_uow.Items<ReadingSchedule>());
    }

    // ---------- IReadingTimeGate ----------

    [Fact]
    public async Task EnsureCanStart_NoSchedule_Passes() =>
        await _sut.EnsureCanStartAsync(ChildId, childFacing: true);

    [Fact]
    public async Task EnsureCanStart_InsideWindow_Passes()
    {
        SeedSchedule(false, (ScheduleDayType.Weekday, "07:00", "20:30"));

        await _sut.EnsureCanStartAsync(ChildId, childFacing: true);
    }

    [Fact]
    public async Task EnsureCanStart_OutsideWindow_UsesAudienceMessage()
    {
        SeedSchedule(false, (ScheduleDayType.Weekday, "18:00", "20:00"));

        var child = await Assert.ThrowsAsync<ForbiddenException>(() => _sut.EnsureCanStartAsync(ChildId, childFacing: true));
        var parent = await Assert.ThrowsAsync<ForbiddenException>(() => _sut.EnsureCanStartAsync(ChildId, childFacing: false));

        Assert.Equal(ReadingSchedulePolicy.OutsideErrorCode, child.ErrorCode);
        Assert.Equal(ReadingSchedulePolicy.ChildOutsideMessage, child.Message);
        Assert.Equal("Ngoài khung giờ đọc của bé (khung kế tiếp: Thứ 2 18:00).", parent.Message);
    }

    [Fact]
    public async Task EnsureCanStart_DuringBreak_ThrowsBreakCode()
    {
        var schedule = SeedSchedule(true, (ScheduleDayType.Weekday, "07:00", "20:30"));
        schedule.BreakUntil = Now.AddMinutes(3);

        var error = await Assert.ThrowsAsync<ForbiddenException>(() => _sut.EnsureCanStartAsync(ChildId, childFacing: true));

        Assert.Equal(ReadingSchedulePolicy.BreakErrorCode, error.ErrorCode);
        Assert.Equal("Bé nghỉ mắt một chút nhé, còn 3 phút.", error.Message);
    }

    [Fact]
    public async Task EnsureCanStart_AfterBedtime_ThrowsBedtimeCode()
    {
        var schedule = SeedSchedule(false);
        schedule.BedtimeWeekday = T("20:30");
        _clock.Advance(TimeSpan.FromHours(11)); // 21:00 giờ Việt Nam

        var child = await Assert.ThrowsAsync<ForbiddenException>(() => _sut.EnsureCanStartAsync(ChildId, childFacing: true));
        var parent = await Assert.ThrowsAsync<ForbiddenException>(() => _sut.EnsureCanStartAsync(ChildId, childFacing: false));

        Assert.Equal(ReadingSchedulePolicy.BedtimeErrorCode, child.ErrorCode);
        Assert.Equal(ReadingSchedulePolicy.ChildBedtimeMessage, child.Message);
        Assert.Equal("Đã qua giờ đi ngủ của bé (20:30).", parent.Message);
    }

    [Fact]
    public async Task EnsureCanStart_ScreenUsedUp_ThrowsScreenLimitCode()
    {
        var schedule = SeedSchedule(false);
        schedule.ScreenLimitEnabled = true;
        schedule.ScreenLimitWeekdayMinutes = 45;
        schedule.UsageDate = new DateOnly(2026, 11, 23);
        schedule.UsageSeconds = 45 * 60;

        var child = await Assert.ThrowsAsync<ForbiddenException>(() => _sut.EnsureCanStartAsync(ChildId, childFacing: true));
        var parent = await Assert.ThrowsAsync<ForbiddenException>(() => _sut.EnsureCanStartAsync(ChildId, childFacing: false));

        Assert.Equal(ReadingSchedulePolicy.ScreenLimitErrorCode, child.ErrorCode);
        Assert.Equal(ReadingSchedulePolicy.ChildScreenLimitMessage, child.Message);
        Assert.Equal("Bé đã dùng hết 45 phút hôm nay.", parent.Message);
    }

    [Fact]
    public async Task GetStatus_InsideWindow_ReturnsWindowEnd()
    {
        SeedSchedule(false, (ScheduleDayType.Weekday, "07:00", "20:30"));

        var status = await _sut.GetStatusAsync(ChildId);

        Assert.Equal("Allowed", status.State);
        Assert.Equal("Window", status.EndReason);
        Assert.Equal(Now.AddHours(10).AddMinutes(30), status.EndsAt);
        Assert.Null(status.Message);
    }

    [Fact]
    public async Task TrackReading_TwentyMinutesStraight_ReturnsBreakWithActivity()
    {
        SeedSchedule(true, (ScheduleDayType.Weekday, "07:00", "20:30"));
        var started = Now;
        var status = await _sut.TrackReadingAsync(ChildId, started);
        for (var minute = 1; minute <= 20; minute++)
        {
            _clock.Advance(TimeSpan.FromMinutes(1));
            status = await _sut.TrackReadingAsync(ChildId, started);
        }

        Assert.Equal("Break", status.State);
        Assert.Equal(Now.AddMinutes(25), status.BreakUntil);
        Assert.NotNull(status.BreakActivity);
        Assert.StartsWith("Bé nghỉ mắt một chút nhé, còn 5 phút.", status.Message);
    }

    [Fact]
    public async Task TrackReading_JustAfterWindowEnd_ReturnsGrace()
    {
        SeedSchedule(false, (ScheduleDayType.Weekday, "07:00", "10:00"));

        var status = await _sut.TrackReadingAsync(ChildId, Now.AddMinutes(-30));

        Assert.Equal("Grace", status.State);
        Assert.Equal("Window", status.EndReason);
        Assert.Equal(Now.AddMinutes(10), status.GraceEndsAt);
        Assert.Equal(ReadingSchedulePolicy.GraceMessage, status.Message);
    }

    // ---------- IScreenTimeRecorder ----------

    [Fact]
    public async Task RecordActivity_AddsGapToToday()
    {
        var schedule = SeedSchedule(false);

        await _sut.RecordActivityAsync(ChildId, Now.AddSeconds(-70));

        Assert.Equal(new DateOnly(2026, 11, 23), schedule.UsageDate);
        Assert.Equal(70, schedule.UsageSeconds);
    }

    [Fact]
    public async Task RecordActivity_NoSchedule_DoesNothing()
    {
        await _sut.RecordActivityAsync(ChildId, Now.AddSeconds(-70));

        Assert.Empty(_uow.Items<ReadingSchedule>());
    }
}
```

- [ ] **Step 2: Chạy test để thấy đỏ**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ReadingScheduleServiceTests"`
Expected: FAIL do lỗi biên dịch (thiếu service, DTO, `ForbiddenException` chưa nhận `errorCode`).

- [ ] **Step 3: Cho `ForbiddenException` nhận mã lỗi**

Trong `AppException.cs`, thay class `ForbiddenException` bằng:

```csharp
public class ForbiddenException : AppException
{
    public ForbiddenException(string message = "Bạn không có quyền truy cập tài nguyên này.", string? errorCode = null)
        : base(message, 403, errorCode)
    {
    }
}
```

- [ ] **Step 4: Tạo DTO**

`src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/DTOs/ReadingScheduleDtos.cs`:

```csharp
using System.Text.Json.Serialization;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ChildProfiles.ReadingTime.DTOs;

public class ReadingScheduleDto
{
    public int ChildProfileId { get; set; }
    public bool Enabled { get; set; }
    /// <summary>Giờ đi ngủ dạng HH:mm (giờ Việt Nam); null = không đặt.</summary>
    public string? BedtimeWeekday { get; set; }
    public string? BedtimeWeekend { get; set; }
    public bool BreakEnabled { get; set; }
    public int BreakAfterMinutes { get; set; }
    public int BreakDurationMinutes { get; set; }
    public bool BreakRemindEyes { get; set; }
    public bool BreakRemindWater { get; set; }
    public bool BreakRemindMove { get; set; }
    public bool ScreenLimitEnabled { get; set; }
    public int ScreenLimitWeekdayMinutes { get; set; }
    public int ScreenLimitWeekendMinutes { get; set; }
    public List<ReadingScheduleWindowDto> Windows { get; set; } = new();
    /// <summary>true khi chưa lưu lần nào: đây là gợi ý theo độ tuổi để form điền sẵn.</summary>
    public bool IsSuggested { get; set; }
}

public class ReadingScheduleWindowDto
{
    public string DayType { get; set; } = string.Empty;
    public int Slot { get; set; }
    /// <summary>Giờ Việt Nam dạng HH:mm.</summary>
    public string StartTime { get; set; } = string.Empty;
    public string EndTime { get; set; } = string.Empty;
}

public class SetReadingScheduleRequestDto
{
    public bool Enabled { get; set; }
    /// <summary>HH:mm từ 18:00 đến 23:30; null hoặc rỗng = không đặt.</summary>
    public string? BedtimeWeekday { get; set; }
    public string? BedtimeWeekend { get; set; }
    public bool BreakEnabled { get; set; }
    public int BreakAfterMinutes { get; set; } = 20;
    public int BreakDurationMinutes { get; set; } = 5;
    public bool BreakRemindEyes { get; set; } = true;
    public bool BreakRemindWater { get; set; } = true;
    public bool BreakRemindMove { get; set; } = true;
    public bool ScreenLimitEnabled { get; set; }
    public int ScreenLimitWeekdayMinutes { get; set; } = 60;
    public int ScreenLimitWeekendMinutes { get; set; } = 120;
    public List<SetReadingScheduleWindowRequestDto>? Windows { get; set; } = new();
}

public class SetReadingScheduleWindowRequestDto
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ScheduleDayType DayType { get; set; }

    /// <summary>Giờ Việt Nam dạng HH:mm.</summary>
    public string? StartTime { get; set; }
    public string? EndTime { get; set; }
}

/// <summary>Trạng thái "Thời gian &amp; thói quen" trả cho app của bé (signal, /me).</summary>
public class ReadingTimeStatusDto
{
    /// <summary>Allowed | EndingSoon | Grace | Outside | Bedtime | ScreenLimitReached | Break.</summary>
    public string State { get; set; } = string.Empty;
    /// <summary>Window | Bedtime | ScreenLimit — mốc kết thúc gần nhất (khi Allowed/EndingSoon/Grace).</summary>
    public string? EndReason { get; set; }
    public DateTime? EndsAt { get; set; }
    public DateTime? GraceEndsAt { get; set; }
    public DateTime? BreakUntil { get; set; }
    /// <summary>Eyes | Water | Move — lời nhắc trên màn nghỉ.</summary>
    public string? BreakActivity { get; set; }
    public DateTime? NextAllowedAt { get; set; }
    public DateTime? BedtimeAt { get; set; }
    public int? ScreenMinutesUsed { get; set; }
    public int? ScreenMinutesLimit { get; set; }
    public string? Message { get; set; }
}
```

- [ ] **Step 5: Tạo interface**

`src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/Interfaces/IReadingScheduleService.cs`:

```csharp
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.DTOs;

namespace StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Interfaces;

/// <summary>Phụ huynh (chủ hồ sơ) xem / lưu cấu hình "Thời gian &amp; thói quen".</summary>
public interface IReadingScheduleService
{
    Task<ReadingScheduleDto> GetAsync(int childProfileId, int currentUserId, CancellationToken cancellationToken = default);

    Task<ReadingScheduleDto> SetAsync(
        int childProfileId, int currentUserId, SetReadingScheduleRequestDto request,
        CancellationToken cancellationToken = default);
}

/// <summary>Cổng kiểm tra cho các lối vào phiên bé và phiên đọc.</summary>
public interface IReadingTimeGate
{
    /// <summary>Ném ForbiddenException (READING_TIME_*) khi bé không được vào / mở truyện lúc này.</summary>
    /// <param name="childFacing">true: câu báo cho bé; false: câu báo cho phụ huynh.</param>
    Task EnsureCanStartAsync(int childProfileId, bool childFacing, CancellationToken cancellationToken = default);

    /// <summary>Trạng thái hiện tại, chỉ đọc.</summary>
    Task<ReadingTimeStatusDto> GetStatusAsync(int childProfileId, CancellationToken cancellationToken = default);

    /// <summary>Gọi từ signal của phiên đọc đang mở: cập nhật đếm nghỉ mắt rồi trả trạng thái (có xét gia hạn).</summary>
    Task<ReadingTimeStatusDto> TrackReadingAsync(
        int childProfileId, DateTime readingStartedAtUtc, CancellationToken cancellationToken = default);
}

/// <summary>Middleware JWT gọi khi ghi hoạt động phiên bé (tối đa 1 lần/phút). Không SaveChanges; caller tự lưu.</summary>
public interface IScreenTimeRecorder
{
    Task RecordActivityAsync(int childProfileId, DateTime previousActivityUtc, CancellationToken cancellationToken = default);
}
```

- [ ] **Step 6: Viết service**

`src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/Services/ReadingScheduleService.cs`:

```csharp
using System.Globalization;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.DTOs;
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Services;

public class ReadingScheduleService : IReadingScheduleService, IReadingTimeGate, IScreenTimeRecorder
{
    private const string TimeFormat = "HH:mm";

    private readonly IUnitOfWork _unitOfWork;
    private readonly IChildProfileAccessGuard _accessGuard;
    private readonly IAuditLogWriter _auditLogWriter;
    private readonly TimeProvider _clock;

    public ReadingScheduleService(
        IUnitOfWork unitOfWork,
        IChildProfileAccessGuard accessGuard,
        IAuditLogWriter auditLogWriter,
        TimeProvider clock)
    {
        _unitOfWork = unitOfWork;
        _accessGuard = accessGuard;
        _auditLogWriter = auditLogWriter;
        _clock = clock;
    }

    private DateTime UtcNow => _clock.GetUtcNow().UtcDateTime;

    public async Task<ReadingScheduleDto> GetAsync(
        int childProfileId, int currentUserId, CancellationToken cancellationToken = default)
    {
        await _accessGuard.EnsureOwnerAsync(childProfileId, currentUserId, cancellationToken);
        var (schedule, windows) = await LoadAsync(childProfileId, cancellationToken);
        if (schedule != null)
        {
            return ToDto(childProfileId, schedule, windows, isSuggested: false);
        }

        var child = await _unitOfWork.Repository<ChildProfile>().GetByIdAsync(childProfileId, cancellationToken)
                    ?? throw new NotFoundException("Hồ sơ trẻ", childProfileId);
        return Suggestion(childProfileId, child.AgeBand);
    }

    public async Task<ReadingScheduleDto> SetAsync(
        int childProfileId, int currentUserId, SetReadingScheduleRequestDto request,
        CancellationToken cancellationToken = default)
    {
        await _accessGuard.EnsureOwnerAsync(childProfileId, currentUserId, cancellationToken);
        var windowsInput = ParseWindows(request.Windows ?? []);
        var bedtimeWeekday = ParseOptionalTime(request.BedtimeWeekday);
        var bedtimeWeekend = ParseOptionalTime(request.BedtimeWeekend);
        var error = ReadingSchedulePolicy.Validate(new ScheduleSettingsInput(
            request.BreakEnabled, request.BreakAfterMinutes, request.BreakDurationMinutes,
            request.BreakRemindEyes, request.BreakRemindWater, request.BreakRemindMove,
            request.ScreenLimitWeekdayMinutes, request.ScreenLimitWeekendMinutes,
            bedtimeWeekday, bedtimeWeekend, windowsInput));
        if (error != null)
        {
            throw new BadRequestException(error);
        }

        var scheduleRepo = _unitOfWork.Repository<ReadingSchedule>();
        var windowRepo = _unitOfWork.Repository<ReadingScheduleWindow>();
        var (schedule, existing) = await LoadAsync(childProfileId, cancellationToken);
        var beforeState = schedule == null ? null : Snapshot(schedule, existing);
        if (schedule == null)
        {
            schedule = new ReadingSchedule { ChildProfileId = childProfileId };
            await scheduleRepo.AddAsync(schedule, cancellationToken);
        }
        else
        {
            schedule.UpdatedAt = UtcNow;
            scheduleRepo.Update(schedule);
            if (existing.Count > 0)
            {
                windowRepo.DeleteRange(existing);
            }
        }

        schedule.Enabled = request.Enabled;
        schedule.BedtimeWeekday = bedtimeWeekday;
        schedule.BedtimeWeekend = bedtimeWeekend;
        schedule.BreakEnabled = request.BreakEnabled;
        schedule.BreakAfterMinutes = request.BreakAfterMinutes;
        schedule.BreakDurationMinutes = request.BreakDurationMinutes;
        schedule.BreakRemindEyes = request.BreakRemindEyes;
        schedule.BreakRemindWater = request.BreakRemindWater;
        schedule.BreakRemindMove = request.BreakRemindMove;
        schedule.ScreenLimitEnabled = request.ScreenLimitEnabled;
        schedule.ScreenLimitWeekdayMinutes = request.ScreenLimitWeekdayMinutes;
        schedule.ScreenLimitWeekendMinutes = request.ScreenLimitWeekendMinutes;
        // Trạng thái nghỉ mắt bắt đầu lại; thời gian màn hình đã dùng hôm nay được giữ.
        schedule.ContinuousReadingSince = null;
        schedule.LastReadingSeenAt = null;
        schedule.BreakUntil = null;

        var windows = new List<ReadingScheduleWindow>();
        foreach (var group in windowsInput.GroupBy(window => window.DayType))
        {
            var slot = 1;
            foreach (var input in group.OrderBy(window => window.Start))
            {
                var window = new ReadingScheduleWindow
                {
                    ReadingSchedule = schedule,
                    ReadingScheduleId = schedule.Id,
                    DayType = input.DayType,
                    Slot = slot++,
                    StartTime = input.Start,
                    EndTime = input.End
                };
                await windowRepo.AddAsync(window, cancellationToken);
                windows.Add(window);
            }
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        await _auditLogWriter.LogAsync(
            currentUserId, "SET_READING_SCHEDULE", nameof(ReadingSchedule), schedule.Id,
            beforeState, Snapshot(schedule, windows), cancellationToken);

        return ToDto(childProfileId, schedule, windows, isSuggested: false);
    }

    public async Task EnsureCanStartAsync(
        int childProfileId, bool childFacing, CancellationToken cancellationToken = default)
    {
        var (schedule, windows) = await LoadAsync(childProfileId, cancellationToken);
        var now = UtcNow;
        var status = ReadingSchedulePolicy.Evaluate(schedule, windows, now);
        switch (status.State)
        {
            case ReadingTimeState.Break:
                throw new ForbiddenException(
                    ReadingSchedulePolicy.BreakMessage(status.BreakUntil ?? now, now),
                    ReadingSchedulePolicy.BreakErrorCode);
            case ReadingTimeState.Bedtime:
                throw new ForbiddenException(
                    childFacing
                        ? ReadingSchedulePolicy.ChildBedtimeMessage
                        : ReadingSchedulePolicy.ParentBedtimeMessage(status.BedtimeAt),
                    ReadingSchedulePolicy.BedtimeErrorCode);
            case ReadingTimeState.ScreenLimitReached:
                throw new ForbiddenException(
                    childFacing
                        ? ReadingSchedulePolicy.ChildScreenLimitMessage
                        : ReadingSchedulePolicy.ParentScreenLimitMessage(status.ScreenMinutesLimit),
                    ReadingSchedulePolicy.ScreenLimitErrorCode);
            case ReadingTimeState.Outside:
                throw new ForbiddenException(
                    childFacing
                        ? ReadingSchedulePolicy.ChildOutsideMessage
                        : ReadingSchedulePolicy.ParentOutsideMessage(status.NextAllowedAt),
                    ReadingSchedulePolicy.OutsideErrorCode);
        }
    }

    public async Task<ReadingTimeStatusDto> GetStatusAsync(
        int childProfileId, CancellationToken cancellationToken = default)
    {
        var (schedule, windows) = await LoadAsync(childProfileId, cancellationToken);
        var now = UtcNow;
        return ToStatusDto(ReadingSchedulePolicy.Evaluate(schedule, windows, now), now);
    }

    public async Task<ReadingTimeStatusDto> TrackReadingAsync(
        int childProfileId, DateTime readingStartedAtUtc, CancellationToken cancellationToken = default)
    {
        var (schedule, windows) = await LoadAsync(childProfileId, cancellationToken);
        var now = UtcNow;
        if (schedule != null && ReadingSchedulePolicy.TrackReading(schedule, now))
        {
            schedule.UpdatedAt = now;
            _unitOfWork.Repository<ReadingSchedule>().Update(schedule);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return ToStatusDto(ReadingSchedulePolicy.Evaluate(schedule, windows, now, readingStartedAtUtc), now);
    }

    public async Task RecordActivityAsync(
        int childProfileId, DateTime previousActivityUtc, CancellationToken cancellationToken = default)
    {
        var repository = _unitOfWork.Repository<ReadingSchedule>();
        var schedule = await repository.FirstOrDefaultAsync(
            value => value.ChildProfileId == childProfileId, cancellationToken: cancellationToken);
        if (schedule != null && ReadingSchedulePolicy.AddScreenTime(schedule, previousActivityUtc, UtcNow))
        {
            repository.Update(schedule);
        }
    }

    private async Task<(ReadingSchedule? Schedule, IReadOnlyList<ReadingScheduleWindow> Windows)> LoadAsync(
        int childProfileId, CancellationToken cancellationToken)
    {
        var schedule = await _unitOfWork.Repository<ReadingSchedule>().FirstOrDefaultAsync(
            value => value.ChildProfileId == childProfileId, cancellationToken: cancellationToken);
        if (schedule == null)
        {
            return (null, Array.Empty<ReadingScheduleWindow>());
        }

        var windows = await _unitOfWork.Repository<ReadingScheduleWindow>().FindAsync(
            value => value.ReadingScheduleId == schedule.Id, cancellationToken: cancellationToken);
        return (schedule, windows);
    }

    private static List<ScheduleWindowInput> ParseWindows(IEnumerable<SetReadingScheduleWindowRequestDto> windows)
    {
        var parsed = new List<ScheduleWindowInput>();
        foreach (var window in windows)
        {
            if (!TryParseTime(window.StartTime, out var start) || !TryParseTime(window.EndTime, out var end))
            {
                throw new BadRequestException(ReadingSchedulePolicy.InvalidTimeMessage);
            }

            parsed.Add(new ScheduleWindowInput(window.DayType, start, end));
        }

        return parsed;
    }

    private static TimeOnly? ParseOptionalTime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return TryParseTime(value, out var time)
            ? time
            : throw new BadRequestException(ReadingSchedulePolicy.InvalidTimeMessage);
    }

    private static bool TryParseTime(string? value, out TimeOnly time) =>
        TimeOnly.TryParseExact(value, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    private static string Format(TimeOnly time) => time.ToString(TimeFormat, CultureInfo.InvariantCulture);

    private static string? FormatOptional(TimeOnly? time) => time is { } value ? Format(value) : null;

    private static ReadingScheduleDto Suggestion(int childProfileId, AgeBand ageBand)
    {
        var young = ageBand == AgeBand.Age_6_8;
        var bedtime = young ? new TimeOnly(20, 30) : new TimeOnly(21, 0);
        var schedule = new ReadingSchedule
        {
            ChildProfileId = childProfileId,
            Enabled = false,
            BedtimeWeekday = bedtime,
            BedtimeWeekend = bedtime,
            BreakEnabled = true,
            BreakAfterMinutes = young ? 20 : 30,
            BreakDurationMinutes = 5,
            BreakRemindEyes = true,
            BreakRemindWater = true,
            BreakRemindMove = true,
            ScreenLimitEnabled = true,
            ScreenLimitWeekdayMinutes = young ? 45 : 60,
            ScreenLimitWeekendMinutes = young ? 90 : 120
        };
        var windows = young
            ? new[]
            {
                Window(ScheduleDayType.Weekday, 1, new TimeOnly(18, 0), new TimeOnly(20, 0)),
                Window(ScheduleDayType.Weekend, 1, new TimeOnly(8, 0), new TimeOnly(11, 0)),
                Window(ScheduleDayType.Weekend, 2, new TimeOnly(15, 0), new TimeOnly(20, 0))
            }
            : new[]
            {
                Window(ScheduleDayType.Weekday, 1, new TimeOnly(18, 0), new TimeOnly(20, 30)),
                Window(ScheduleDayType.Weekend, 1, new TimeOnly(8, 0), new TimeOnly(11, 30)),
                Window(ScheduleDayType.Weekend, 2, new TimeOnly(15, 0), new TimeOnly(20, 30))
            };
        return ToDto(childProfileId, schedule, windows, isSuggested: true);
    }

    private static ReadingScheduleWindow Window(ScheduleDayType dayType, int slot, TimeOnly start, TimeOnly end) =>
        new() { DayType = dayType, Slot = slot, StartTime = start, EndTime = end };

    private static ReadingScheduleDto ToDto(
        int childProfileId, ReadingSchedule schedule, IEnumerable<ReadingScheduleWindow> windows, bool isSuggested) => new()
    {
        ChildProfileId = childProfileId,
        Enabled = schedule.Enabled,
        BedtimeWeekday = FormatOptional(schedule.BedtimeWeekday),
        BedtimeWeekend = FormatOptional(schedule.BedtimeWeekend),
        BreakEnabled = schedule.BreakEnabled,
        BreakAfterMinutes = schedule.BreakAfterMinutes,
        BreakDurationMinutes = schedule.BreakDurationMinutes,
        BreakRemindEyes = schedule.BreakRemindEyes,
        BreakRemindWater = schedule.BreakRemindWater,
        BreakRemindMove = schedule.BreakRemindMove,
        ScreenLimitEnabled = schedule.ScreenLimitEnabled,
        ScreenLimitWeekdayMinutes = schedule.ScreenLimitWeekdayMinutes,
        ScreenLimitWeekendMinutes = schedule.ScreenLimitWeekendMinutes,
        IsSuggested = isSuggested,
        Windows = windows
            .OrderBy(window => window.DayType)
            .ThenBy(window => window.Slot)
            .Select(window => new ReadingScheduleWindowDto
            {
                DayType = window.DayType.ToString(),
                Slot = window.Slot,
                StartTime = Format(window.StartTime),
                EndTime = Format(window.EndTime)
            })
            .ToList()
    };

    private static ReadingTimeStatusDto ToStatusDto(ReadingTimeStatus status, DateTime nowUtc) => new()
    {
        State = status.State.ToString(),
        EndReason = status.EndReason?.ToString(),
        EndsAt = status.EndsAt,
        GraceEndsAt = status.GraceEndsAt,
        BreakUntil = status.BreakUntil,
        BreakActivity = status.BreakActivity?.ToString(),
        NextAllowedAt = status.NextAllowedAt,
        BedtimeAt = status.BedtimeAt,
        ScreenMinutesUsed = status.ScreenMinutesUsed,
        ScreenMinutesLimit = status.ScreenMinutesLimit,
        Message = ReadingSchedulePolicy.MessageFor(status, nowUtc)
    };

    private static object Snapshot(ReadingSchedule schedule, IEnumerable<ReadingScheduleWindow> windows) => new
    {
        schedule.ChildProfileId,
        schedule.Enabled,
        BedtimeWeekday = FormatOptional(schedule.BedtimeWeekday),
        BedtimeWeekend = FormatOptional(schedule.BedtimeWeekend),
        schedule.BreakEnabled,
        schedule.BreakAfterMinutes,
        schedule.BreakDurationMinutes,
        schedule.BreakRemindEyes,
        schedule.BreakRemindWater,
        schedule.BreakRemindMove,
        schedule.ScreenLimitEnabled,
        schedule.ScreenLimitWeekdayMinutes,
        schedule.ScreenLimitWeekendMinutes,
        Windows = windows
            .OrderBy(window => window.DayType)
            .ThenBy(window => window.StartTime)
            .Select(window => $"{window.DayType} {Format(window.StartTime)}-{Format(window.EndTime)}")
            .ToList()
    };
}
```

- [ ] **Step 7: Đăng ký DI**

Trong `src/Core/StoryPlatform.Application/DependencyInjection.cs`, thêm `using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Interfaces;` và `using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Services;`, rồi ngay dưới `services.AddScoped<ISafetyPolicyService, SafetyPolicyService>();` thêm:

```csharp
        services.AddScoped<ReadingScheduleService>();
        services.AddScoped<IReadingScheduleService>(provider => provider.GetRequiredService<ReadingScheduleService>());
        services.AddScoped<IReadingTimeGate>(provider => provider.GetRequiredService<ReadingScheduleService>());
        services.AddScoped<IScreenTimeRecorder>(provider => provider.GetRequiredService<ReadingScheduleService>());
```

- [ ] **Step 8: Chạy test để thấy xanh**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ReadingScheduleServiceTests|FullyQualifiedName~ReadingSchedulePolicyTests"`
Expected: PASS toàn bộ.

---

### Task 4: API phụ huynh `ReadingScheduleController`

**Việc này làm gì (nói dễ hiểu):**
Mở hai địa chỉ API để app phụ huynh mở màn "Thời gian & thói quen" (xem cấu hình hoặc gợi ý theo tuổi) và bấm Lưu. Chỉ phụ huynh sở hữu hồ sơ bé mới gọi được. Kèm bài kiểm tra chạy thật qua HTTP với cơ sở dữ liệu tạm: bảng mới lưu được, sửa lại được, giờ và các trường mới đi đúng qua JSON, và chặn đúng quyền.

**Cần thêm / còn thiếu:**
- Đã có: `BaseApiController` (`api/v1/[controller]`, `HandleResult`, `GetCurrentUserId`), service ở Task 3, `ApiFactory`, `ApiSeed.ChildAsync`.
- Cần thêm: `ReadingScheduleController`; file integration test (phần API phụ huynh) cùng `ReadingTimeApiFactory` với đồng hồ cố định.
- Còn thiếu / ngoài phạm vi: chặn bé (Task 5 thêm test vào cùng file).

**Files:**
- Create: `src/Core/StoryPlatform.Api/Controllers/ReadingScheduleController.cs`
- Test: `tests/StoryPlatform.IntegrationTests/Api/ReadingScheduleApiTests.cs`

**Interfaces:**
- Consumes: `IReadingScheduleService`, DTO của Task 3.
- Produces: `GET` / `PUT /api/v1/ReadingSchedule/{childProfileId}`; `ReadingTimeApiFactory : ApiFactory` với `static DateTime NoonVietnamUtc`; helper `Body(...)`, `Url(...)` trong `ReadingScheduleApiTests` (dùng tiếp ở Task 5).

- [ ] **Step 1: Viết test (đỏ)**

`tests/StoryPlatform.IntegrationTests/Api/ReadingScheduleApiTests.cs`:

```csharp
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using StoryPlatform.Application.Common.Time;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

/// <summary>Đồng hồ ứng dụng đứng ở 12:00 giờ Việt Nam hôm nay: gần giờ thật (JWT vẫn hợp lệ) nhưng cố định.</summary>
public sealed class ReadingTimeApiFactory : ApiFactory
{
    public static readonly DateTime NoonVietnamUtc = VietnamTime.StartOfDayUtc(DateTime.UtcNow).AddHours(12);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll(descriptor => descriptor.ServiceType == typeof(TimeProvider));
            services.AddSingleton<TimeProvider>(new FixedTimeProvider(NoonVietnamUtc));
        });
    }

    private sealed class FixedTimeProvider(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utcNow, TimeSpan.Zero);
    }
}

public sealed class ReadingScheduleApiTests(ReadingTimeApiFactory factory) : IClassFixture<ReadingTimeApiFactory>
{
    private static string Url(int childProfileId) => $"/api/v1/ReadingSchedule/{childProfileId}";

    private static object Body(
        bool enabled, string? bedtime = null, bool screenLimitEnabled = false, int screenMinutes = 60,
        params (string DayType, string Start, string End)[] windows) => new
    {
        enabled,
        bedtimeWeekday = bedtime,
        bedtimeWeekend = bedtime,
        breakEnabled = true,
        breakAfterMinutes = 25,
        breakDurationMinutes = 5,
        breakRemindEyes = true,
        breakRemindWater = false,
        breakRemindMove = true,
        screenLimitEnabled,
        screenLimitWeekdayMinutes = screenMinutes,
        screenLimitWeekendMinutes = screenMinutes,
        windows = windows.Select(window => new { dayType = window.DayType, startTime = window.Start, endTime = window.End }).ToArray()
    };

    private static string[] Describe(JsonElement data) => data.GetProperty("windows").EnumerateArray()
        .Select(window => $"{window.GetProperty("dayType").GetString()} {window.GetProperty("slot").GetInt32()} " +
                          $"{window.GetProperty("startTime").GetString()}-{window.GetProperty("endTime").GetString()}")
        .ToArray();

    [Fact]
    public async Task Get_without_schedule_suggests_by_age_then_put_round_trips_and_replaces_windows()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var child = await ApiSeed.ChildAsync(factory, parent.Id);
        var client = factory.ClientFor(parent);

        var suggested = (await client.GetFromJsonAsync<JsonElement>(Url(child.Id))).GetProperty("data");
        Assert.True(suggested.GetProperty("isSuggested").GetBoolean());
        Assert.False(suggested.GetProperty("enabled").GetBoolean());
        Assert.Equal("20:30", suggested.GetProperty("bedtimeWeekday").GetString());
        Assert.Equal(45, suggested.GetProperty("screenLimitWeekdayMinutes").GetInt32());

        var first = await client.PutAsJsonAsync(Url(child.Id),
            Body(true, "21:00", true, 50, ("Weekend", "15:00", "20:00"), ("Weekend", "08:00", "11:00")));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("Lưu cấu hình thời gian đọc thành công.",
            (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());

        var saved = (await client.GetFromJsonAsync<JsonElement>(Url(child.Id))).GetProperty("data");
        Assert.False(saved.GetProperty("isSuggested").GetBoolean());
        Assert.Equal("21:00", saved.GetProperty("bedtimeWeekend").GetString());
        Assert.False(saved.GetProperty("breakRemindWater").GetBoolean());
        Assert.True(saved.GetProperty("screenLimitEnabled").GetBoolean());
        Assert.Equal(50, saved.GetProperty("screenLimitWeekendMinutes").GetInt32());
        Assert.Equal(new[] { "Weekend 1 08:00-11:00", "Weekend 2 15:00-20:00" }, Describe(saved));

        var second = await client.PutAsJsonAsync(Url(child.Id),
            Body(true, null, false, 60, ("Weekend", "08:00", "09:00"), ("Weekday", "18:00", "20:00")));
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var replaced = (await client.GetFromJsonAsync<JsonElement>(Url(child.Id))).GetProperty("data");
        Assert.Equal(JsonValueKind.Null, replaced.GetProperty("bedtimeWeekday").ValueKind);
        Assert.Equal(new[] { "Weekday 1 18:00-20:00", "Weekend 1 08:00-09:00" }, Describe(replaced));
    }

    [Fact]
    public async Task Put_invalid_values_return_400_with_message()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var child = await ApiSeed.ChildAsync(factory, parent.Id);
        var client = factory.ClientFor(parent);

        var overlap = await client.PutAsJsonAsync(Url(child.Id),
            Body(true, null, false, 60, ("Weekday", "07:00", "09:00"), ("Weekday", "08:30", "10:00")));
        var bedtime = await client.PutAsJsonAsync(Url(child.Id), Body(true, "17:00"));

        Assert.Equal(HttpStatusCode.BadRequest, overlap.StatusCode);
        Assert.Equal("Hai khung giờ ngày thường đang chồng nhau.",
            (await overlap.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, bedtime.StatusCode);
        Assert.Equal("Giờ đi ngủ phải từ 18:00 đến 23:30.",
            (await bedtime.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
    }

    [Fact]
    public async Task Other_parent_moderator_and_anonymous_are_rejected()
    {
        var owner = await factory.AddUserAsync(UserRole.User);
        var child = await ApiSeed.ChildAsync(factory, owner.Id);

        var otherParent = await factory.ClientForNewUserAsync(UserRole.User);
        Assert.Equal(HttpStatusCode.Forbidden, (await otherParent.GetAsync(Url(child.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await otherParent.PutAsJsonAsync(Url(child.Id), Body(false))).StatusCode);

        var moderator = await factory.ClientForNewUserAsync(UserRole.Moderator);
        Assert.Equal(HttpStatusCode.Forbidden, (await moderator.GetAsync(Url(child.Id))).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync(Url(child.Id))).StatusCode);
    }
}
```

- [ ] **Step 2: Chạy test để thấy đỏ**

Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~ReadingScheduleApiTests"`
Expected: FAIL, các test nhận 404 vì chưa có controller.

- [ ] **Step 3: Viết controller**

`src/Core/StoryPlatform.Api/Controllers/ReadingScheduleController.cs`:

```csharp
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.DTOs;
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Interfaces;

namespace StoryPlatform.Api.Controllers;

/// <summary>Cấu hình "Thời gian &amp; thói quen" của hồ sơ trẻ (khung giờ, giờ ngủ, nghỉ mắt, giới hạn màn hình) — chỉ chủ hồ sơ.</summary>
public class ReadingScheduleController : BaseApiController
{
    private readonly IReadingScheduleService _readingScheduleService;

    public ReadingScheduleController(IReadingScheduleService readingScheduleService)
    {
        _readingScheduleService = readingScheduleService;
    }

    /// <summary>Cấu hình hiện tại; chưa lưu lần nào thì trả gợi ý theo độ tuổi (isSuggested = true).</summary>
    [HttpGet("{childProfileId:int}")]
    [Authorize(Roles = "User")]
    public async Task<ActionResult<ApiResponse<ReadingScheduleDto>>> GetReadingSchedule(
        int childProfileId, CancellationToken cancellationToken)
    {
        var result = await _readingScheduleService.GetAsync(childProfileId, GetCurrentUserId(), cancellationToken);
        return HandleResult(result, "Lấy cấu hình thời gian đọc thành công.");
    }

    /// <summary>Lưu toàn bộ cấu hình (thay danh sách khung giờ); có hiệu lực ngay từ lần kiểm tra kế tiếp.</summary>
    [HttpPut("{childProfileId:int}")]
    [Authorize(Roles = "User")]
    public async Task<ActionResult<ApiResponse<ReadingScheduleDto>>> SetReadingSchedule(
        int childProfileId,
        [FromBody] SetReadingScheduleRequestDto request,
        CancellationToken cancellationToken)
    {
        var result = await _readingScheduleService.SetAsync(
            childProfileId, GetCurrentUserId(), request, cancellationToken);
        return HandleResult(result, "Lưu cấu hình thời gian đọc thành công.");
    }
}
```

- [ ] **Step 4: Chạy test để thấy xanh**

Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~ReadingScheduleApiTests"`
Expected: PASS 3 test. Nếu PUT lần hai lỗi trùng index unique (`ReadingScheduleId`, `DayType`, `Slot`), dừng lại và báo người dùng thay vì đổi index.

---

### Task 5: Chặn phía bé, đếm thời gian màn hình và báo trạng thái

**Việc này làm gì (nói dễ hiểu):**
Nối "cổng" vào những chỗ bé đi qua:
- **Khi vào app và mở truyện:** lúc bé quét QR, lúc phụ huynh bàn giao thiết bị hoặc bấm "Cho bé đọc truyện này", và lúc bé mở truyện. Nếu đang nghỉ mắt, đã tới giờ ngủ, đã hết phút màn hình hoặc ngoài giờ thì bị chặn với câu báo phù hợp.
- **Trong lúc đọc:** tín hiệu app hỏi mỗi 10 giây kèm trạng thái. Sắp hết hoặc đang đọc nốt thì chỉ báo. Nghỉ mắt thì phủ màn nghỉ nhưng không thoát truyện. Hết giờ thì thoát về bản đồ và giữ tiến độ.
- **Đếm thời gian màn hình:** mỗi phút bé dùng app được cộng vào số phút trong ngày.
- **Màn bản đồ hành trình:** đọc trạng thái qua `/me` để hiện đếm ngược.

**Cần thêm / còn thiếu:**
- Đã có:
  - `EnsureChildCanEnterAsync` (đã có tham số `childFacing`), `GetMySessionProfileAsync`.
  - `ChildReadingService.StartAsync`, `GetSignalAsync`.
  - `ForceExitSignalDto`; middleware ghi `LastActivityAt` trong `ServiceExtensions.cs`.
  - Mẫu tham số tùy chọn `IReadingSlotService? readingSlots = null`.
- Cần thêm:
  - Tham số `IReadingTimeGate? readingTime = null` cho hai service.
  - `ReadingTime` trong hai DTO.
  - Thoát phiên khi `EndsSession` trong `GetSignalAsync`.
  - Middleware gọi `IScreenTimeRecorder`.
- Còn thiếu / ngoài phạm vi: các endpoint khác của phiên đọc không bị chặn thêm; chưa có thông báo cho phụ huynh.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ChildProfiles/AccessCredentials/DTOs/ChildAccessCredentialDtos.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ChildProfiles/AccessCredentials/Services/ChildAccessCredentialService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/DTOs/ReadingSessionInterruptDtos.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildReadingService.cs`
- Modify: `src/Core/StoryPlatform.Api/Extensions/ServiceExtensions.cs` (khối `if (session.ShouldRecordActivity(now))`)
- Test: `tests/StoryPlatform.UnitTests/Features/ChildProfiles/AccessCredentials/ChildAccessCredentialServiceTests.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ReadingSessions/ChildReadingServiceTests.cs`
- Test: `tests/StoryPlatform.IntegrationTests/Api/ReadingScheduleApiTests.cs`

**Interfaces:**
- Consumes: `IReadingTimeGate`, `IScreenTimeRecorder`, `ReadingTimeStatusDto`, `ReadingSchedulePolicy.EndsSession`, `ReadingSchedulePolicy.ChildTimeUpMessage`, các mã lỗi và câu báo (Task 2–3).
- Produces:
  - `ChildSessionProfileDto.ReadingTime` và `ForceExitSignalDto.ReadingTime`, kiểu `ReadingTimeStatusDto?`.
  - Constructor `ChildAccessCredentialService(..., IReadingSlotService? readingSlots = null, IReadingTimeGate? readingTime = null)`.
  - Constructor `ChildReadingService(..., IPlanUsageService? planUsage = null, IReadingTimeGate? readingTime = null)`.

- [ ] **Step 1: Viết test unit cho đăng nhập (đỏ)**

Trong `ChildAccessCredentialServiceTests.cs`, thêm `using StoryPlatform.Application.Features.ChildProfiles.ReadingTime;`, `using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.DTOs;`, `using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Interfaces;` và thêm cuối class:

```csharp
    // ---------- Thời gian & thói quen ----------

    private readonly Mock<IReadingTimeGate> _readingTime = new();

    private ChildAccessCredentialService SutWithReadingTime() => new(
        _unitOfWork.Object, _guard.Object, _jwtTokenGenerator.Object, _limiter.Object,
        _auditLogWriter.Object, _eligibility.Object, _protector, readingTime: _readingTime.Object);

    [Theory]
    [InlineData(ReadingSchedulePolicy.OutsideErrorCode)]
    [InlineData(ReadingSchedulePolicy.BedtimeErrorCode)]
    [InlineData(ReadingSchedulePolicy.ScreenLimitErrorCode)]
    [InlineData(ReadingSchedulePolicy.BreakErrorCode)]
    public async Task LoginWithEasyLoginAsync_BlockedByReadingTime_IsNotCountedAsFailure(string code)
    {
        SetupCredentials(Credential("qr-secret"));
        _readingTime.Setup(gate => gate.EnsureCanStartAsync(1, true, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ForbiddenException("chặn", code));

        var error = await Assert.ThrowsAsync<ForbiddenException>(() =>
            SutWithReadingTime().LoginWithEasyLoginAsync("qr-secret", ClientKey));

        Assert.Equal(code, error.ErrorCode);
        _sessionRepo.Verify(r => r.AddAsync(It.IsAny<ChildSession>(), It.IsAny<CancellationToken>()), Times.Never);
        _limiter.Verify(l => l.RegisterFailure(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task LoginWithEasyLoginAsync_Allowed_ChecksGateAsChildFacing()
    {
        SetupCredentials(Credential("qr-secret"));
        _jwtTokenGenerator.Setup(g => g.GenerateChildAccessToken(1, It.IsAny<string>())).Returns("child-jwt");
        var addedSession = CaptureAddedSession();

        await SutWithReadingTime().LoginWithEasyLoginAsync("qr-secret", ClientKey);

        Assert.NotNull(addedSession());
        _readingTime.Verify(gate => gate.EnsureCanStartAsync(1, true, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetMySessionProfileAsync_WithGate_ReturnsReadingTime()
    {
        _profileRepo.Setup(repository => repository.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildProfile { Id = 1, Nickname = "Bé An", AgeBand = AgeBand.Age_6_8 });
        _readingTime.Setup(gate => gate.GetStatusAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ReadingTimeStatusDto { State = "EndingSoon", EndReason = "ScreenLimit", ScreenMinutesUsed = 41, ScreenMinutesLimit = 45 });

        var result = await SutWithReadingTime().GetMySessionProfileAsync(1);

        Assert.Equal("EndingSoon", result.ReadingTime!.State);
        Assert.Equal(45, result.ReadingTime.ScreenMinutesLimit);
    }

    [Fact]
    public async Task GetMySessionProfileAsync_WithoutGate_HasNoReadingTime()
    {
        _profileRepo.Setup(repository => repository.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildProfile { Id = 1, Nickname = "Bé An", AgeBand = AgeBand.Age_6_8 });

        Assert.Null((await _sut.GetMySessionProfileAsync(1)).ReadingTime);
    }
```

- [ ] **Step 2: Viết test unit cho phiên đọc (đỏ)**

Trong `ChildReadingServiceTests.cs`, thêm `using StoryPlatform.Application.Features.ChildProfiles.ReadingTime;`, `using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.DTOs;`, `using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Interfaces;`. Sau đó thêm ngay sau dòng `// ---- GetSignalAsync ----`:

```csharp
    private readonly Mock<IReadingTimeGate> _readingTime = new();

    private ChildReadingService SutWithReadingTime() => new(
        _h.UnitOfWork.Object, _eligibility.Object, _recorder.Object, _rewards.Object, readingTime: _readingTime.Object);

    private void ReadingTimeIs(string state, string? message = null) => _readingTime
        .Setup(gate => gate.TrackReadingAsync(ReadingHarness.Child, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync(new ReadingTimeStatusDto { State = state, Message = message });

    [Fact]
    public async Task StartAsync_BlockedByReadingTime_CreatesNoSession()
    {
        _readingTime.Setup(gate => gate.EnsureCanStartAsync(ReadingHarness.Child, true, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ForbiddenException(ReadingSchedulePolicy.ChildScreenLimitMessage, ReadingSchedulePolicy.ScreenLimitErrorCode));

        var error = await Assert.ThrowsAsync<ForbiddenException>(() =>
            SutWithReadingTime().StartAsync(ReadingHarness.Child, ReadingHarness.SessionKey, Start()));

        Assert.Equal(ReadingSchedulePolicy.ScreenLimitErrorCode, error.ErrorCode);
        Assert.Empty(_h.Sessions);
    }

    [Theory]
    [InlineData("Outside", ReadingSchedulePolicy.ChildOutsideMessage)]
    [InlineData("Bedtime", ReadingSchedulePolicy.ChildBedtimeMessage)]
    [InlineData("ScreenLimitReached", ReadingSchedulePolicy.ChildScreenLimitMessage)]
    public async Task GetSignalAsync_TimeUp_ExitsWithStatusMessage(string state, string message)
    {
        var session = _h.AddSession();
        ReadingTimeIs(state, message);

        var signal = await SutWithReadingTime().GetSignalAsync(ReadingHarness.Child, session.Id);

        Assert.True(signal.ShouldExit);
        Assert.Equal(ReadingSessionInterruptPolicy.ReturnToJourneyMap, signal.ReturnTo);
        Assert.Equal(message, signal.Message);
        Assert.Equal(state, signal.ReadingTime!.State);
        Assert.Equal(SessionStatus.ForceExited, session.Status);
        _readingTime.Verify(gate => gate.TrackReadingAsync(ReadingHarness.Child, session.StartedAt, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetSignalAsync_AfterTimeUpExit_StaysExitedWithoutTracking()
    {
        var session = _h.AddSession(SessionStatus.ForceExited);

        var signal = await SutWithReadingTime().GetSignalAsync(ReadingHarness.Child, session.Id);

        Assert.True(signal.ShouldExit);
        Assert.Equal(ReadingSchedulePolicy.ChildTimeUpMessage, signal.Message);
        _readingTime.Verify(gate => gate.TrackReadingAsync(It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("Break")]
    [InlineData("Grace")]
    [InlineData("EndingSoon")]
    [InlineData("Allowed")]
    public async Task GetSignalAsync_NotBlocking_KeepsReading(string state)
    {
        var session = _h.AddSession();
        ReadingTimeIs(state, "câu báo");

        var signal = await SutWithReadingTime().GetSignalAsync(ReadingHarness.Child, session.Id);

        Assert.False(signal.ShouldExit);
        Assert.Null(signal.Message);
        Assert.Equal(state, signal.ReadingTime!.State);
        Assert.Equal(SessionStatus.Reading, session.Status);
    }

    [Fact]
    public async Task GetSignalAsync_InterruptedByParent_SkipsReadingTime()
    {
        var session = _h.AddSession();
        session.ForceExitRequestedAt = DateTime.UtcNow;

        var signal = await SutWithReadingTime().GetSignalAsync(ReadingHarness.Child, session.Id);

        Assert.Equal(ReadingSessionInterruptPolicy.ChildMessage, signal.Message);
        Assert.Null(signal.ReadingTime);
        _readingTime.Verify(gate => gate.TrackReadingAsync(It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }
```

- [ ] **Step 3: Chạy test để thấy đỏ**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ChildAccessCredentialServiceTests|FullyQualifiedName~ChildReadingServiceTests"`
Expected: FAIL do lỗi biên dịch (constructor chưa có `readingTime`, DTO chưa có `ReadingTime`).

- [ ] **Step 4: Thêm `ReadingTime` vào hai DTO**

Trong `ChildAccessCredentialDtos.cs`, thêm `using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.DTOs;` và sửa:

```csharp
public class ChildSessionProfileDto
{
    public int ChildProfileId { get; set; }
    public string Nickname { get; set; } = string.Empty;
    public string AgeBand { get; set; } = string.Empty;
    /// <summary>Trạng thái "Thời gian &amp; thói quen" (null khi không bật cổng kiểm tra). App gọi /me mỗi ≤ 60 giây khi ở ngoài truyện.</summary>
    public ReadingTimeStatusDto? ReadingTime { get; set; }
}
```

Trong `ReadingSessionInterruptDtos.cs`, thêm `using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.DTOs;` và thêm vào cuối `ForceExitSignalDto`:

```csharp
    /// <summary>Trạng thái "Thời gian &amp; thói quen"; null khi không có cổng kiểm tra hoặc phiên bị phụ huynh ngắt.</summary>
    public ReadingTimeStatusDto? ReadingTime { get; set; }
```

- [ ] **Step 5: Gắn cổng vào `ChildAccessCredentialService`**

Thêm `using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Interfaces;`, field `private readonly IReadingTimeGate? _readingTime;`, rồi thay constructor bằng:

```csharp
    /// <param name="readingSlots">Chặn hồ sơ đang chỉ xem khi vượt số hồ sơ của gói; null thì không chặn.</param>
    /// <param name="readingTime">Chặn theo "Thời gian &amp; thói quen" (nghỉ mắt, giờ ngủ, hết phút, ngoài giờ); null thì không chặn.</param>
    public ChildAccessCredentialService(
        IUnitOfWork unitOfWork,
        IChildProfileAccessGuard accessGuard,
        IJwtTokenGenerator jwtTokenGenerator,
        IClientAttemptLimiter attemptLimiter,
        IAuditLogWriter auditLogWriter,
        IChildRoadmapEligibility eligibility,
        IEasyLoginSecretProtector secretProtector,
        IReadingSlotService? readingSlots = null,
        IReadingTimeGate? readingTime = null)
    {
        _readingSlots = readingSlots;
        _readingTime = readingTime;
        _secretProtector = secretProtector;
        _unitOfWork = unitOfWork;
        _accessGuard = accessGuard;
        _jwtTokenGenerator = jwtTokenGenerator;
        _attemptLimiter = attemptLimiter;
        _auditLogWriter = auditLogWriter;
        _eligibility = eligibility;
    }
```

Trong `GetMySessionProfileAsync`, thay khối `return new ChildSessionProfileDto { ... };` bằng:

```csharp
        return new ChildSessionProfileDto
        {
            ChildProfileId = profile.Id,
            Nickname = profile.Nickname,
            AgeBand = profile.AgeBand.ToString(),
            ReadingTime = _readingTime == null
                ? null
                : await _readingTime.GetStatusAsync(profile.Id, cancellationToken)
        };
```

Trong `EnsureChildCanEnterAsync`, ngay trước `return profile;` thêm:

```csharp
        // Thời gian & thói quen: nghỉ mắt, giờ ngủ, hết phút màn hình, ngoài khung → không vào được.
        if (_readingTime != null)
        {
            await _readingTime.EnsureCanStartAsync(profile.Id, childFacing, cancellationToken);
        }
```

- [ ] **Step 6: Gắn cổng vào `ChildReadingService`**

Thêm `using StoryPlatform.Application.Features.ChildProfiles.ReadingTime;`, `using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.DTOs;`, `using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Interfaces;`. Thêm field `private readonly IReadingTimeGate? _readingTime;`, tham số cuối constructor `IReadingTimeGate? readingTime = null` (sau `IPlanUsageService? planUsage = null`) và dòng gán `_readingTime = readingTime;`.

Trong `StartAsync`, ngay sau khối kiểm `_readingSlots` (trước khi đọc `childSession`) thêm:

```csharp
        if (_readingTime != null)
        {
            await _readingTime.EnsureCanStartAsync(childProfileId, childFacing: true, ct);
        }
```

Thay toàn bộ thân `GetSignalAsync` bằng:

```csharp
    public async Task<ForceExitSignalDto> GetSignalAsync(int childProfileId, int sessionId, CancellationToken ct = default)
    {
        var session = await RequireSessionAsync(childProfileId, sessionId, ct);
        var interrupted = session.ForceExitRequestedAt != null;
        // ReadingSessionInterruptService chỉ đặt ForceExited khi có ForceExitRequestedAt, nên ForceExited không kèm
        // ForceExitRequestedAt nghĩa là phiên đã thoát vì hết giờ ở lần signal trước.
        var timeUpEarlier = !interrupted && session.Status == SessionStatus.ForceExited;

        ReadingTimeStatusDto? readingTime = null;
        if (_readingTime != null && !interrupted && ChildReadingPolicy.IsActive(session.Status))
        {
            readingTime = await _readingTime.TrackReadingAsync(childProfileId, session.StartedAt, ct);
        }

        var timeUpNow = readingTime != null && ReadingSchedulePolicy.EndsSession(readingTime.State);
        var shouldExit = interrupted || timeUpEarlier || timeUpNow;
        if (shouldExit && ChildReadingPolicy.IsActive(session.Status))
        {
            session.Status = SessionStatus.ForceExited;
            session.UpdatedAt = DateTime.UtcNow;
            _unitOfWork.Repository<ReadingSession>().Update(session);
            await _unitOfWork.SaveChangesAsync(ct);
        }

        return new ForceExitSignalDto
        {
            ShouldExit = shouldExit,
            ReturnTo = shouldExit ? ReadingSessionInterruptPolicy.ReturnToJourneyMap : null,
            Message = interrupted ? ReadingSessionInterruptPolicy.ChildMessage
                : timeUpNow ? readingTime!.Message
                : timeUpEarlier ? ReadingSchedulePolicy.ChildTimeUpMessage
                : null,
            SessionStatus = session.Status.ToString(),
            ReadingTime = readingTime
        };
    }
```

- [ ] **Step 7: Middleware đếm thời gian màn hình**

Trong `src/Core/StoryPlatform.Api/Extensions/ServiceExtensions.cs`, thêm `using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Interfaces;` và thay khối:

```csharp
                        if (session.ShouldRecordActivity(now))
                        {
                            session.LastActivityAt = now;
                            session.UpdatedAt = now;
                            sessionRepository.Update(session);
                            await childUnitOfWork.SaveChangesAsync(context.HttpContext.RequestAborted);
                        }
```

bằng:

```csharp
                        if (session.ShouldRecordActivity(now))
                        {
                            // Thời gian màn hình: cộng khoảng cách tới lần ghi trước (≤ 2 phút) vào ngày hôm nay.
                            var screenTime = context.HttpContext.RequestServices.GetService<IScreenTimeRecorder>();
                            if (screenTime != null)
                            {
                                await screenTime.RecordActivityAsync(
                                    childProfileId, session.LastActivityAt, context.HttpContext.RequestAborted);
                            }

                            session.LastActivityAt = now;
                            session.UpdatedAt = now;
                            sessionRepository.Update(session);
                            await childUnitOfWork.SaveChangesAsync(context.HttpContext.RequestAborted);
                        }
```

- [ ] **Step 8: Chạy test unit để thấy xanh**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ChildAccessCredentialServiceTests|FullyQualifiedName~ChildReadingServiceTests|FullyQualifiedName~ReadingSessionInterruptServiceTests|FullyQualifiedName~ReadingSchedule"`
Expected: PASS toàn bộ, gồm cả các test cũ của `GetSignalAsync`.

- [ ] **Step 9: Thêm test integration phía bé**

Trong `tests/StoryPlatform.IntegrationTests/Api/ReadingScheduleApiTests.cs`, thêm `using System.Net.Http.Headers;`, `using StoryPlatform.Application.Common.Security;`, `using StoryPlatform.Application.Features.ChildProfiles.ReadingTime;`, `using StoryPlatform.Domain.Entities;`. Sau đó thêm vào class `ReadingScheduleApiTests`:

```csharp
    private const string EasyLoginUrl = "/api/v1/ChildAccessCredential/easylogin/login";

    private async Task<(UserAccount Parent, ChildProfile Child, HttpClient ParentClient)> ChildWithQrAsync(string secret)
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var child = await ApiSeed.ChildAsync(factory, parent.Id);
        await factory.WithDbAsync(db =>
        {
            db.ChildAccessCredentials.Add(new ChildAccessCredential
            {
                ChildProfileId = child.Id, AvatarId = "avatar-fox", EasyLoginSecretHash = TokenHasher.Hash(secret),
                EasyLoginCreatedAt = DateTime.UtcNow, CreatedByUserId = parent.Id
            });
            return Task.CompletedTask;
        });
        return (parent, child, factory.ClientFor(parent));
    }

    private static async Task AssertBlockedAsync(HttpResponseMessage response, string message, string code)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(message, body.GetProperty("message").GetString());
        Assert.Contains(code, body.GetProperty("errors").EnumerateArray().Select(error => error.GetString()));
    }

    [Fact]
    public async Task Easy_login_outside_window_is_blocked_then_allowed_and_me_reports_reading_time()
    {
        var (_, child, parentClient) = await ChildWithQrAsync("qr-reading-time");
        // Đồng hồ ứng dụng đứng ở 12:00 giờ Việt Nam; khung 06:00–07:00 mọi ngày nên bé đang ngoài giờ.
        Assert.Equal(HttpStatusCode.OK, (await parentClient.PutAsJsonAsync(Url(child.Id),
            Body(true, null, false, 60, ("Weekday", "06:00", "07:00"), ("Weekend", "06:00", "07:00")))).StatusCode);
        var anonymous = factory.CreateClient();

        await AssertBlockedAsync(await anonymous.PostAsJsonAsync(EasyLoginUrl, new { secret = "qr-reading-time" }),
            ReadingSchedulePolicy.ChildOutsideMessage, ReadingSchedulePolicy.OutsideErrorCode);

        Assert.Equal(HttpStatusCode.OK, (await parentClient.PutAsJsonAsync(Url(child.Id),
            Body(true, null, true, 60, ("Weekday", "06:00", "23:00"), ("Weekend", "06:00", "23:00")))).StatusCode);
        var login = await anonymous.PostAsJsonAsync(EasyLoginUrl, new { secret = "qr-reading-time" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("accessToken").GetString();

        var childClient = factory.CreateClient();
        childClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var me = (await childClient.GetFromJsonAsync<JsonElement>("/api/v1/ChildAccessCredential/me")).GetProperty("data");
        var readingTime = me.GetProperty("readingTime");
        Assert.Equal("Allowed", readingTime.GetProperty("state").GetString());
        Assert.Equal(60, readingTime.GetProperty("screenMinutesLimit").GetInt32());
    }

    [Fact]
    public async Task Easy_login_after_screen_limit_used_up_is_blocked()
    {
        var (_, child, parentClient) = await ChildWithQrAsync("qr-screen-limit");
        Assert.Equal(HttpStatusCode.OK, (await parentClient.PutAsJsonAsync(Url(child.Id), Body(true, null, true, 10))).StatusCode);
        var today = DateOnly.FromDateTime(VietnamTime.LocalDate(ReadingTimeApiFactory.NoonVietnamUtc));
        await factory.WithDbAsync(async db =>
        {
            var schedule = await db.ReadingSchedules.SingleAsync(value => value.ChildProfileId == child.Id);
            schedule.UsageDate = today;
            schedule.UsageSeconds = 600;
        });

        await AssertBlockedAsync(
            await factory.CreateClient().PostAsJsonAsync(EasyLoginUrl, new { secret = "qr-screen-limit" }),
            ReadingSchedulePolicy.ChildScreenLimitMessage, ReadingSchedulePolicy.ScreenLimitErrorCode);
    }
```

Thêm `using Microsoft.EntityFrameworkCore;` (cho `SingleAsync`).

- [ ] **Step 10: Chạy integration test**

Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~ReadingScheduleApiTests"`
Expected: PASS 5 test. Xử lý khi gặp lỗi:
- `message` khác câu mong đợi: kiểm `UserFacingMessages.Translate` có đổi câu tiếng Việt không, rồi báo lại thay vì sửa test.
- `/me` không có `readingTime` (null): kiểm DI đã đăng ký `IReadingTimeGate` chưa.

---

### Task 6: Trang hướng dẫn test API và kiểm tra toàn bộ

**Việc này làm gì (nói dễ hiểu):**
Làm trang HTML hướng dẫn người test bấm thử các API mới trên dữ liệu seed thật (theo mẫu bắt buộc của dự án). Sau đó chạy lại toàn bộ build và test để chắc chắn không làm hỏng chỗ khác, rồi xem lại danh sách file đã đổi.

**Cần thêm / còn thiếu:**
- Đã có:
  - Template `docs/api/_template-api-test-guide.html`.
  - Seed: `parent_demo1` (Id 2) sở hữu bé 1 "Bé An" (6–8 tuổi, QR `demo-qr-child-01`) và bé 2 "Bé Bình" (9–10 tuổi); `parent_demo2` (Id 3) không sở hữu bé 1; `moderator_demo1`.
  - Truyện 900 đọc được với bé 1 (theo `api-test-tuong-tac-cua-tre.html`).
  - Seed chưa có dòng `reading_schedules`.
- Cần thêm: `docs/api/reading-time-api-test-guide.html`.
- Còn thiếu / ngoài phạm vi: cập nhật tài liệu nghiệp vụ WF-L1A / SCR-L1A-02 và tài liệu 99 (làm riêng); đợt 2.

**Files:**
- Create: `docs/api/reading-time-api-test-guide.html`

- [ ] **Step 1: Copy template**

Run: `cp docs/api/_template-api-test-guide.html docs/api/reading-time-api-test-guide.html`

- [ ] **Step 2: Sửa phần được phép sửa** (không đụng engine bên dưới `HẾT PHẦN DỮ LIỆU`)

1. `<title>` và `<h1>`: `API và test case — Thời gian & thói quen của bé`. Đoạn `.sub`: `AI Storytelling Backend · phụ huynh cấu hình khung giờ, giờ ngủ, nghỉ mắt, giới hạn màn hình cho bé; bé bị chặn khi không được phép …` (giữ phần câu còn lại của template).
2. Section `#chung`:
   - **Cách gọi:**
     - `DayType` là `"Weekday"` (Thứ 2–6) / `"Weekend"` (Thứ 7, CN).
     - Giờ dạng `"HH:mm"` giờ Việt Nam; mốc trả về là UTC.
     - Lỗi chặn bé 403 có `errors` = `["READING_TIME_BREAK"]` / `["READING_TIME_BEDTIME"]` / `["READING_TIME_SCREEN_LIMIT"]` / `["READING_TIME_OUTSIDE"]`.
     - App gọi `/me` mỗi ≤ 60 giây khi ở ngoài truyện để đếm thời gian màn hình.
   - **Trước hết:** áp migration `AddReadingSchedules` (`dotnet ef database update …` như README), rồi chạy `Database/Seed-Database.ps1`.
   - **Tài khoản:** `parent_demo1` (Id 2, chủ bé 1 và 2), `parent_demo2` (Id 3), `moderator_demo1`. Bé 1 đăng nhập bằng `{ "secret": "demo-qr-child-01" }`.
   - **Dữ liệu seed liên quan:** chưa có `reading_schedules` / `reading_schedule_windows`; bé 1 6–8 tuổi, bé 2 9–10 tuổi.
   - **Id kế tiếp:** `reading_schedules.Id` = 1 sau lần PUT đầu.
   - **Lưu ý:**
     - Task 1 chạy trước Task 2.
     - Test cuối Task 2 tắt lịch để trả bé 1 về như seed.
     - Test giờ ngủ chỉ chạy được sau 18:00 giờ máy chủ.
3. Đổi `"TEMPLATE-guide-vars"` thành `"reading-time-guide-vars"`, và `"TEMPLATE-guide-checks"` thành `"reading-time-guide-checks"`.
4. Giữ nguyên `const COPY`, `J`, `A`. Thay phần từ `const STEPS = [` tới hết `CONTROLLER_ROUTES` bằng:

```js
const W = (dayType, startTime, endTime) => ({ dayType, startTime, endTime });
const BODY = (windows, extra = {}) => J(Object.assign({
  enabled: true, bedtimeWeekday: null, bedtimeWeekend: null,
  breakEnabled: true, breakAfterMinutes: 20, breakDurationMinutes: 5,
  breakRemindEyes: true, breakRemindWater: true, breakRemindMove: true,
  screenLimitEnabled: false, screenLimitWeekdayMinutes: 60, screenLimitWeekendMinutes: 120,
  windows }, extra));
const BODY_FULL = BODY([W("Weekday", "18:00", "20:00"), W("Weekend", "15:00", "20:00"), W("Weekend", "08:00", "11:00")],
  { bedtimeWeekday: "20:30", bedtimeWeekend: "21:00", screenLimitEnabled: true, screenLimitWeekdayMinutes: 45, screenLimitWeekendMinutes: 90 });
const ALWAYS_OUTSIDE = BODY([W("Weekday", "00:00", "00:01"), W("Weekend", "00:00", "00:01")], { breakEnabled: false });
const ALL_DAY = BODY([W("Weekday", "00:00", "23:59"), W("Weekend", "00:00", "23:59")], { breakEnabled: false });
const ALL_DAY_SCREEN_10 = BODY([W("Weekday", "00:00", "23:59"), W("Weekend", "00:00", "23:59")], { breakEnabled: false, screenLimitEnabled: true, screenLimitWeekdayMinutes: 10, screenLimitWeekendMinutes: 10 });
const BEDTIME_18 = BODY([], { breakEnabled: false, bedtimeWeekday: "18:00", bedtimeWeekend: "18:00" });
const SUGGESTED_6_8 = { childProfileId: 1, enabled: false, bedtimeWeekday: "20:30", bedtimeWeekend: "20:30", breakEnabled: true, breakAfterMinutes: 20, breakDurationMinutes: 5,
  breakRemindEyes: true, breakRemindWater: true, breakRemindMove: true, screenLimitEnabled: true, screenLimitWeekdayMinutes: 45, screenLimitWeekendMinutes: 90,
  windows: [ { dayType: "Weekday", slot: 1, startTime: "18:00", endTime: "20:00" }, { dayType: "Weekend", slot: 1, startTime: "08:00", endTime: "11:00" }, { dayType: "Weekend", slot: 2, startTime: "15:00", endTime: "20:00" } ], isSuggested: true };

const STEPS = [
{
  id: "t1", title: "Task 1 — Phụ huynh cấu hình Thời gian & thói quen",
  desc: "Phụ huynh (chủ hồ sơ) xem cấu hình hoặc gợi ý theo tuổi, rồi lưu khung giờ ngày thường / cuối tuần (tối đa 2 khung, không chồng nhau), giờ ngủ 18:00–23:30, nghỉ mắt (15–60 / 1–15 phút, ≥ 1 lời nhắc) và giới hạn màn hình 10–240 phút/ngày.",
  flow: [
    "Bắt đầu từ DB vừa nạp seed (chưa có lịch nào).",
    "GET lịch bé 1 → gợi ý 6–8 tuổi (isSuggested = true).",
    "PUT lịch đầy đủ cho bé 1 → GET lại thấy đúng, slot xếp theo giờ bắt đầu."
  ],
  apis: [
  { m: "GET", p: "/api/v1/ReadingSchedule/{childProfileId}", role: "User (chủ hồ sơ)",
    what: "Lấy cấu hình; chưa lưu lần nào thì trả gợi ý theo độ tuổi để form điền sẵn (không ghi DB).",
    detail: [
      ["Hệ thống kiểm lần lượt", ["Token role User → nếu không: 403 body rỗng / 401.", "Là chủ hồ sơ → nếu không: 403 \"Bạn không có quyền với hồ sơ trẻ này.\""]],
      ["Xử lý", ["Đọc reading_schedules + reading_schedule_windows; không có thì dựng gợi ý theo AgeBand."]],
      ["Kết quả", ["enabled, bedtimeWeekday/Weekend, breakEnabled, breakAfterMinutes, breakDurationMinutes, breakRemindEyes/Water/Move, screenLimitEnabled, screenLimitWeekdayMinutes/WeekendMinutes, windows[], isSuggested."]]
    ],
    warn: null,
    resp: J({ success: true, message: "Lấy cấu hình thời gian đọc thành công.", data: SUGGESTED_6_8, errors: null }),
    tests: [
      ["ok", "Bé 1 (6–8) chưa có lịch", "200; isSuggested = true; enabled = false; bedtime 20:30 / 20:30; nghỉ sau 20 phút, nghỉ 5 phút, cả 3 lời nhắc; màn hình bật 45 / 90; windows = Weekday 1 18:00–20:00, Weekend 1 08:00–11:00, Weekend 2 15:00–20:00", `Đăng nhập parent_demo1. GET /api/v1/ReadingSchedule/1`],
      ["ok", "Bé 2 (9–10) chưa có lịch", "200; isSuggested = true; bedtime 21:00 / 21:00; breakAfterMinutes = 30; màn hình 60 / 120; windows = Weekday 1 18:00–20:30, Weekend 1 08:00–11:30, Weekend 2 15:00–20:30", `Đăng nhập parent_demo1. GET /api/v1/ReadingSchedule/2`],
      ["ok", "Sau khi PUT lịch đầy đủ", "200; isSuggested = false; đúng dữ liệu vừa lưu", `Đăng nhập parent_demo1. GET /api/v1/ReadingSchedule/1`],
      ["neg", "Hồ sơ của phụ huynh khác", "403 \"Bạn không có quyền với hồ sơ trẻ này.\"", `Đăng nhập parent_demo2. GET /api/v1/ReadingSchedule/1`],
      ["neg", "Hồ sơ không tồn tại", "403 \"Bạn không có quyền với hồ sơ trẻ này.\"", `Đăng nhập parent_demo1. GET /api/v1/ReadingSchedule/999`],
      ["neg", "Gọi bằng token Moderator", "403 (body rỗng)"],
      ["neg", "Gọi bằng token bé", "403 (body rỗng)"],
      ["neg", "Không gửi token", "401"]
    ] },
  { m: "PUT", p: "/api/v1/ReadingSchedule/{childProfileId}", role: "User (chủ hồ sơ)",
    what: "Lưu toàn bộ cấu hình: thay hết khung, xóa trạng thái nghỉ mắt đang chạy, giữ số phút màn hình đã dùng hôm nay, ghi audit SET_READING_SCHEDULE. Có hiệu lực ngay.",
    detail: [
      ["Hệ thống kiểm lần lượt", ["Là chủ hồ sơ → nếu không: 403.", "Giờ dạng HH:mm → 400 \"Giờ không hợp lệ, hãy dùng dạng HH:mm.\"", "breakAfterMinutes 15–60 → 400 \"Nghỉ sau mỗi 15–60 phút đọc.\"", "breakDurationMinutes 1–15 → 400 \"Thời gian nghỉ từ 1 đến 15 phút.\"", "Bật nghỉ mắt phải chọn ≥ 1 lời nhắc → 400 \"Hãy chọn ít nhất một lời nhắc khi nghỉ (mắt, uống nước, vận động).\"", "Màn hình 10–240 → 400 \"Giới hạn màn hình từ 10 đến 240 phút mỗi ngày.\"", "Giờ ngủ 18:00–23:30 → 400 \"Giờ đi ngủ phải từ 18:00 đến 23:30.\"", "Bắt đầu < kết thúc → 400 \"Giờ bắt đầu phải trước giờ kết thúc.\"", "≤ 2 khung mỗi loại ngày → 400 \"Mỗi loại ngày tối đa 2 khung giờ.\"", "Không chồng nhau → 400 \"Hai khung giờ ngày thường đang chồng nhau.\" / \"Hai khung giờ cuối tuần đang chồng nhau.\""]],
      ["Xử lý", ["Upsert reading_schedules; xóa rồi thêm lại reading_schedule_windows (slot 1–2 theo giờ bắt đầu); ContinuousReadingSince / LastReadingSeenAt / BreakUntil = null; UsageDate / UsageSeconds giữ nguyên; audit SET_READING_SCHEDULE."]],
      ["Kết quả", ["Như GET, isSuggested = false."]]
    ],
    warn: null,
    body: BODY_FULL,
    resp: J({ success: true, message: "Lưu cấu hình thời gian đọc thành công.", data: Object.assign({}, SUGGESTED_6_8, { enabled: true, bedtimeWeekend: "21:00", isSuggested: false }), errors: null }),
    tests: [
      ["ok", "Lưu lịch đầy đủ (khung cuối tuần gửi lộn thứ tự)", "200 \"Lưu cấu hình thời gian đọc thành công.\"; windows = Weekday 1 18:00–20:00, Weekend 1 08:00–11:00, Weekend 2 15:00–20:00; bedtimeWeekend = \"21:00\"; screenLimitEnabled = true", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, BODY_FULL],
      ["edge", "Hai khung chạm nhau 07:00–08:00 và 08:00–09:00", "200; 2 khung Weekday slot 1, 2", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, BODY([W("Weekday", "07:00", "08:00"), W("Weekday", "08:00", "09:00")])],
      ["edge", "Bật nhưng không có khung, không giờ ngủ", "200; windows = []; bedtimeWeekday = null", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, BODY([])],
      ["edge", "Biên: nghỉ 60 / 15, màn hình 240, giờ ngủ 23:30", "200", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, BODY([], { breakAfterMinutes: 60, breakDurationMinutes: 15, screenLimitWeekdayMinutes: 240, bedtimeWeekday: "23:30" })],
      ["edge", "Tắt nghỉ mắt và bỏ hết lời nhắc", "200", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, BODY([], { breakEnabled: false, breakRemindEyes: false, breakRemindWater: false, breakRemindMove: false })],
      ["neg", "Giờ sai định dạng \"7h\"", "400 \"Giờ không hợp lệ, hãy dùng dạng HH:mm.\"", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, BODY([W("Weekday", "7h", "08:00")])],
      ["neg", "Giờ ngủ sai định dạng \"8:30pm\"", "400 \"Giờ không hợp lệ, hãy dùng dạng HH:mm.\"", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, BODY([], { bedtimeWeekday: "8:30pm" })],
      ["neg", "Giờ ngủ 17:00", "400 \"Giờ đi ngủ phải từ 18:00 đến 23:30.\"", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, BODY([], { bedtimeWeekday: "17:00" })],
      ["neg", "Giờ ngủ 23:45", "400 \"Giờ đi ngủ phải từ 18:00 đến 23:30.\"", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, BODY([], { bedtimeWeekend: "23:45" })],
      ["neg", "Giờ bắt đầu bằng giờ kết thúc", "400 \"Giờ bắt đầu phải trước giờ kết thúc.\"", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, BODY([W("Weekday", "08:00", "08:00")])],
      ["neg", "3 khung ngày thường", "400 \"Mỗi loại ngày tối đa 2 khung giờ.\"", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, BODY([W("Weekday", "06:00", "07:00"), W("Weekday", "12:00", "13:00"), W("Weekday", "18:00", "19:00")])],
      ["neg", "Khung ngày thường chồng nhau", "400 \"Hai khung giờ ngày thường đang chồng nhau.\"", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, BODY([W("Weekday", "07:00", "09:00"), W("Weekday", "08:30", "10:00")])],
      ["neg", "Khung cuối tuần chồng nhau", "400 \"Hai khung giờ cuối tuần đang chồng nhau.\"", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, BODY([W("Weekend", "08:00", "15:30"), W("Weekend", "15:00", "20:00")])],
      ["neg", "breakAfterMinutes = 14", "400 \"Nghỉ sau mỗi 15–60 phút đọc.\"", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, BODY([], { breakAfterMinutes: 14 })],
      ["neg", "breakDurationMinutes = 16", "400 \"Thời gian nghỉ từ 1 đến 15 phút.\"", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, BODY([], { breakDurationMinutes: 16 })],
      ["neg", "Bật nghỉ mắt nhưng bỏ hết lời nhắc", "400 \"Hãy chọn ít nhất một lời nhắc khi nghỉ (mắt, uống nước, vận động).\"", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, BODY([], { breakRemindEyes: false, breakRemindWater: false, breakRemindMove: false })],
      ["neg", "Màn hình 9 phút", "400 \"Giới hạn màn hình từ 10 đến 240 phút mỗi ngày.\"", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, BODY([], { screenLimitWeekdayMinutes: 9 })],
      ["neg", "Màn hình 241 phút", "400 \"Giới hạn màn hình từ 10 đến 240 phút mỗi ngày.\"", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, BODY([], { screenLimitWeekendMinutes: 241 })],
      ["neg", "dayType không có (\"Holiday\")", "400 \"Dữ liệu đầu vào không hợp lệ.\"", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, BODY([W("Holiday", "08:00", "09:00")])],
      ["neg", "Hồ sơ của phụ huynh khác", "403 \"Bạn không có quyền với hồ sơ trẻ này.\"", `Đăng nhập parent_demo2. PUT /api/v1/ReadingSchedule/1`, BODY_FULL],
      ["neg", "Gọi bằng token Moderator", "403 (body rỗng)"],
      ["neg", "Gọi bằng token bé", "403 (body rỗng)"],
      ["neg", "Không gửi token", "401"]
    ] },
  { m: "SQL", p: "(SQL) kiểm bảng và audit", role: "Người test (DB)",
    what: "Kiểm dữ liệu sau PUT lịch đầy đủ (chỉ đọc).",
    tests: [
      ["ok", "Một dòng lịch cho bé 1", "1 dòng; Enabled = true; BedtimeWeekday 20:30; ScreenLimitWeekdayMinutes 45; BreakUntil NULL", `Chạy: SELECT "Id", "Enabled", "BedtimeWeekday", "BedtimeWeekend", "BreakEnabled", "BreakRemindWater", "ScreenLimitEnabled", "ScreenLimitWeekdayMinutes", "UsageDate", "UsageSeconds", "BreakUntil" FROM reading_schedules WHERE "ChildProfileId" = 1`],
      ["ok", "Khung giờ đúng slot", "3 dòng: Weekday 1 18:00–20:00; Weekend 1 08:00–11:00; Weekend 2 15:00–20:00", `Chạy: SELECT "DayType", "Slot", "StartTime", "EndTime" FROM reading_schedule_windows w JOIN reading_schedules s ON s."Id" = w."ReadingScheduleId" WHERE s."ChildProfileId" = 1 ORDER BY "DayType", "Slot"`],
      ["ok", "Có audit", "≥ 1 dòng Action = SET_READING_SCHEDULE", `Chạy: SELECT "Action", "EntityType", "EntityId" FROM audit_logs WHERE "Action" = 'SET_READING_SCHEDULE' ORDER BY "Id" DESC`]
    ] }
  ]
},
{
  id: "t2", title: "Task 2 — Bé bị chặn, đếm thời gian màn hình và trạng thái",
  desc: "Mọi lối vào phiên bé (quét QR, phụ huynh bàn giao) và việc mở truyện đều qua cổng. Thứ tự: nghỉ mắt (READING_TIME_BREAK) > giờ ngủ (READING_TIME_BEDTIME) > hết phút màn hình (READING_TIME_SCREEN_LIMIT) > ngoài khung (READING_TIME_OUTSIDE). Mỗi phút bé dùng app được cộng vào UsageSeconds. signal và /me trả readingTime.",
  flow: [
    "Chạy sau Task 1.",
    "PUT lịch 00:00–00:01 → bé quét QR bị chặn ngoài giờ.",
    "PUT lịch cả ngày → bé vào được; mở truyện 900 → nhập sessionId vào ô <SESSION_ID>; gọi signal và /me vài lần cách nhau ≤ 60 giây → UsageSeconds tăng.",
    "PUT lịch cả ngày + màn hình 10 phút, SQL đặt UsageSeconds = 600 → bị chặn hết phút; signal thoát truyện.",
    "SQL đặt BreakUntil → bị chặn nghỉ mắt; signal không thoát.",
    "(Sau 18:00) PUT giờ ngủ 18:00 → bị chặn giờ ngủ.",
    "Cuối cùng PUT enabled = false để trả bé 1 về như seed."
  ],
  apis: [
  { m: "PUT", p: "/api/v1/ReadingSchedule/{childProfileId}", role: "User (chủ hồ sơ)",
    what: "Chuẩn bị lịch cho các test của Task 2.",
    tests: [
      ["ok", "Lịch luôn ngoài giờ (00:00–00:01)", "200", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, ALWAYS_OUTSIDE],
      ["ok", "Lịch cả ngày (00:00–23:59)", "200", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, ALL_DAY],
      ["ok", "Lịch cả ngày + màn hình 10 phút", "200", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, ALL_DAY_SCREEN_10],
      ["ok", "Giờ ngủ 18:00 (chạy sau 18:00)", "200", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, BEDTIME_18],
      ["ok", "Tắt lịch (trả về như seed)", "200; enabled = false", `Đăng nhập parent_demo1. PUT /api/v1/ReadingSchedule/1`, BODY([], { enabled: false })]
    ] },
  { m: "POST", p: "/api/v1/ChildAccessCredential/easylogin/login", role: "Ẩn danh (bé quét QR)",
    what: "Bé quét QR vào phiên; bị chặn khi nghỉ mắt / giờ ngủ / hết phút / ngoài giờ (không tính là quét sai).",
    detail: [
      ["Hệ thống kiểm lần lượt", ["QR hợp lệ.", "Hồ sơ Active, được đọc theo gói.", "Thời gian & thói quen theo thứ tự ưu tiên."]],
      ["Kết quả", ["accessToken của bé khi được vào."]]
    ],
    body: J({ secret: "demo-qr-child-01" }),
    tests: [
      ["neg", "Ngoài khung (lịch 00:00–00:01)", "403 \"Giờ đọc hôm nay hết rồi, hẹn bé lần sau nhé!\"; errors = [\"READING_TIME_OUTSIDE\"]", `POST /api/v1/ChildAccessCredential/easylogin/login với { "secret": "demo-qr-child-01" }`],
      ["ok", "Trong khung (lịch cả ngày)", "200; data.accessToken có giá trị", `POST /api/v1/ChildAccessCredential/easylogin/login với { "secret": "demo-qr-child-01" }`],
      ["neg", "Hết phút màn hình (lịch màn hình 10 phút + SQL UsageSeconds = 600)", "403 \"Hôm nay bé dùng đủ thời gian rồi, mai mình đọc tiếp nhé!\"; errors = [\"READING_TIME_SCREEN_LIMIT\"]", `POST /api/v1/ChildAccessCredential/easylogin/login với { "secret": "demo-qr-child-01" }`],
      ["neg", "Đang nghỉ mắt (SQL đặt BreakUntil)", "403 \"Bé nghỉ mắt một chút nhé, còn 5 phút.\" (số phút giảm dần); errors = [\"READING_TIME_BREAK\"]", `POST /api/v1/ChildAccessCredential/easylogin/login với { "secret": "demo-qr-child-01" }`],
      ["neg", "Sau giờ ngủ (giờ ngủ 18:00, chạy sau 18:00)", "403 \"Đến giờ đi ngủ rồi, chúc bé ngủ ngon!\"; errors = [\"READING_TIME_BEDTIME\"]", `POST /api/v1/ChildAccessCredential/easylogin/login với { "secret": "demo-qr-child-01" }`],
      ["ok", "Lịch đã tắt", "200", `POST /api/v1/ChildAccessCredential/easylogin/login với { "secret": "demo-qr-child-01" }`]
    ] },
  { m: "POST", p: "/api/v1/child/reading/sessions", role: "ChildSession (token bé)",
    what: "Bé mở truyện; bị chặn như đăng nhập.",
    body: J({ storyId: 900 }),
    tests: [
      ["ok", "Trong khung: mở truyện 900", "200; có data.sessionId. Nhập vào ô <SESSION_ID>.", `Token bé 1 (lịch cả ngày). POST /api/v1/child/reading/sessions với { "storyId": 900 }`],
      ["neg", "Ngoài khung (PUT 00:00–00:01 sau khi đã có token)", "403 \"Giờ đọc hôm nay hết rồi, hẹn bé lần sau nhé!\"; errors = [\"READING_TIME_OUTSIDE\"]", `Token bé 1. POST /api/v1/child/reading/sessions với { "storyId": 900 }`],
      ["neg", "Hết phút màn hình", "403 \"Hôm nay bé dùng đủ thời gian rồi, mai mình đọc tiếp nhé!\"; errors = [\"READING_TIME_SCREEN_LIMIT\"]", `Token bé 1. POST /api/v1/child/reading/sessions với { "storyId": 900 }`]
    ] },
  { m: "GET", p: "/api/v1/child/reading/sessions/{sessionId}/signal", role: "ChildSession (token bé)",
    what: "App gọi mỗi ≤ 10 giây; kèm readingTime. Ngoài khung / giờ ngủ / hết phút (sau gia hạn) → shouldExit = true, phiên ForceExited, giữ tiến độ. Nghỉ mắt → không thoát, có breakActivity.",
    tests: [
      ["ok", "Lịch cả ngày", "200; shouldExit = false; readingTime.state = \"Allowed\" (hoặc \"EndingSoon\" gần 23:59); readingTime.endReason = \"Window\"", `Token bé 1. GET /api/v1/child/reading/sessions/<SESSION_ID>/signal`],
      ["edge", "Đổi lịch sang màn hình 10 phút + SQL UsageSeconds = 1300 trong lúc đọc", "200; shouldExit = true; message = \"Hôm nay bé dùng đủ thời gian rồi, mai mình đọc tiếp nhé!\"; readingTime.state = \"ScreenLimitReached\"; sessionStatus = \"ForceExited\" (đã quá giới hạn + 10 phút gia hạn)", `Token bé 1. GET /api/v1/child/reading/sessions/<SESSION_ID>/signal`],
      ["edge", "Màn hình 10 phút + SQL UsageSeconds = 700 (phiên mới)", "200; shouldExit = false; readingTime.state = \"Grace\"; readingTime.endReason = \"ScreenLimit\"; graceEndsAt ≈ 8 phút 20 giây tới (giới hạn 600 + gia hạn 600 − đã dùng 700 = 500 giây)", `Token bé 1. GET /api/v1/child/reading/sessions/<SESSION_ID>/signal`],
      ["edge", "Đang nghỉ mắt (SQL đặt BreakUntil, phiên mới)", "200; shouldExit = false; readingTime.state = \"Break\"; readingTime.breakActivity là Eyes / Water / Move; message có câu nhắc", `Token bé 1. GET /api/v1/child/reading/sessions/<SESSION_ID>/signal`]
    ] },
  { m: "GET", p: "/api/v1/ChildAccessCredential/me", role: "ChildSession (token bé)",
    what: "Thông tin phiên bé kèm readingTime (đếm ngược trên bản đồ). Gọi mỗi ≤ 60 giây cũng giữ việc đếm thời gian màn hình.",
    tests: [
      ["ok", "Lịch cả ngày + màn hình 10 phút", "200; data.readingTime.state = \"Allowed\" hoặc \"EndingSoon\"; screenMinutesLimit = 10; screenMinutesUsed tăng sau mỗi lần gọi cách nhau ~1 phút", `Token bé 1. GET /api/v1/ChildAccessCredential/me`],
      ["ok", "Lịch đã tắt", "200; data.readingTime.state = \"Allowed\"; endsAt = null", `Token bé 1. GET /api/v1/ChildAccessCredential/me`]
    ] },
  { m: "SQL", p: "(SQL) giả lập và kiểm đếm", role: "Người test (DB)",
    what: "Đặt số giây đã dùng / mốc nghỉ mắt cho bé 1, kiểm việc đếm.",
    tests: [
      ["ok", "Xem số giây đã dùng", "UsageDate = hôm nay; UsageSeconds tăng ~60 sau mỗi phút bé dùng app", `Chạy: SELECT "UsageDate", "UsageSeconds" FROM reading_schedules WHERE "ChildProfileId" = 1`],
      ["ok", "Đặt đã dùng 10 phút", "1 dòng được cập nhật", `Chạy: UPDATE reading_schedules SET "UsageDate" = (NOW() AT TIME ZONE 'Asia/Ho_Chi_Minh')::date, "UsageSeconds" = 600 WHERE "ChildProfileId" = 1`],
      ["ok", "Đặt đã dùng quá giới hạn + gia hạn", "1 dòng được cập nhật", `Chạy: UPDATE reading_schedules SET "UsageDate" = (NOW() AT TIME ZONE 'Asia/Ho_Chi_Minh')::date, "UsageSeconds" = 1300 WHERE "ChildProfileId" = 1`],
      ["ok", "Đặt nghỉ mắt 5 phút tới", "1 dòng được cập nhật", `Chạy: UPDATE reading_schedules SET "BreakEnabled" = true, "BreakUntil" = NOW() + INTERVAL '5 minutes' WHERE "ChildProfileId" = 1`],
      ["ok", "Bỏ nghỉ mắt và số giây", "1 dòng được cập nhật", `Chạy: UPDATE reading_schedules SET "BreakUntil" = NULL, "UsageSeconds" = 0 WHERE "ChildProfileId" = 1`]
    ] }
  ]
}
];

const OVERRIDES = [];

const SEEDAPI = [
  ["GET /api/v1/ReadingSchedule/{childProfileId}", { as: "parent_demo1", url: "GET /api/v1/ReadingSchedule/1", note: "Bé 1 (Bé An, 6–8 tuổi) của parent_demo1; seed chưa có lịch." }],
  ["PUT /api/v1/ReadingSchedule/{childProfileId}", { as: "parent_demo1", url: "PUT /api/v1/ReadingSchedule/1", body: BODY_FULL, note: "Bé 1 của parent_demo1." }],
  ["POST /api/v1/ChildAccessCredential/easylogin/login", { as: "(ẩn danh)", url: "POST /api/v1/ChildAccessCredential/easylogin/login", body: J({ secret: "demo-qr-child-01" }), note: "QR demo của bé 1." }]
];
const TESTDATA = [];
const GENERIC = [
  ["Gọi bằng token User", "Đăng nhập parent_demo1 (Demo@123), gọi cùng URL."],
  ["Gọi bằng token Moderator", "Đăng nhập moderator_demo1 (Demo@123), gọi cùng URL."],
  ["Gọi bằng token bé", "Token bé 1: lấy bằng ChildAccessCredential/easylogin/login với { \"secret\": \"demo-qr-child-01\" } (lịch phải đang cho phép), rồi gọi cùng URL."],
  ["Không gửi token", "Bỏ header Authorization khi gọi."]
];

const VAR_DEFS = [
  ["SESSION_ID", "", "Id phiên đọc (data.sessionId khi bé mở truyện 900)"]
];

const BASE_CONTROLLERS = ["Auth", "ReadingSchedule", "ChildAccessCredential"];
const CONTROLLER_ROUTES = BASE_CONTROLLERS.map(n => ["/api/v1/" + n, n + "Controller"]).concat([
  ["/api/v1/child/reading", "ChildReadingController"]
]);
```

- [ ] **Step 3: Kiểm trang trong trình duyệt**

Mở `docs/api/reading-time-api-test-guide.html` bằng built-in browser (`mcp__Claude_Browser__preview_start` với `url` = đường dẫn file), rồi kiểm:
- `mcp__Claude_Browser__read_console_messages` với `onlyErrors: true`: không có lỗi.
- Thanh điều hướng có 2 Task:
  - Task 1 có 3 API (GET, PUT, SQL), PUT có 23 test case.
  - Task 2 có 6 API (PUT, POST login, POST sessions, GET signal, GET me, SQL).
- Mở test "Lưu lịch đầy đủ": request là `PUT /api/v1/ReadingSchedule/1`, đăng nhập `parent_demo1`, body chứa `bedtimeWeekday: "20:30"` và `screenLimitWeekdayMinutes: 45`.
- Mở test "Ngoài khung" của login: request là `POST /api/v1/ChildAccessCredential/easylogin/login`, body `{ "secret": "demo-qr-child-01" }`.

- [ ] **Step 4: Build và test toàn bộ**

Run: `dotnet build`
Expected: Build succeeded, 0 error, không có cảnh báo mới ở file đã sửa.

Run: `dotnet test tests/StoryPlatform.UnitTests`
Expected: PASS toàn bộ.

Run: `dotnet test tests/StoryPlatform.IntegrationTests`
Expected: PASS toàn bộ.

Run: `dotnet ef migrations has-pending-model-changes --project src/Core/StoryPlatform.Infrastructure/StoryPlatform.Infrastructure.csproj --startup-project src/Core/StoryPlatform.Api/StoryPlatform.Api.csproj`
Expected: `No changes have been made to the model since the last migration.`

- [ ] **Step 5: Xem lại diff**

Run: `git status --short` và `git diff --stat`
Expected: chỉ có các file trong "Bản đồ file", cộng file spec và plan chưa track. Không có file tạm, không còn sót thư mục `obj/claude-tmp`.
