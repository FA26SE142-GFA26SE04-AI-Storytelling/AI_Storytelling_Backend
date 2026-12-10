# "Thời gian & thói quen" — Đợt 2 (thói quen đọc) — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Phụ huynh đặt giờ đọc hằng ngày (nhắc nhở) và mục tiêu số ngày đọc mỗi tuần cho từng bé; backend trả tiến độ tuần, chuỗi ngày đọc, lịch nhắc 7 ngày tới và các khoảng giờ yên lặng để app của bé tự đặt thông báo cục bộ.

**Architecture:** Mở rộng bảng `reading_schedules` của đợt 1 bằng 4 cột. `ReadingSchedulePolicy` (lớp thuần) thêm luật kiểm tra giờ nhắc, mục tiêu tuần và hai hàm sinh lịch (`BuildReminders`, `BuildQuietPeriods`). `ReadingHabitService` (mới, chỉ đọc DB) tính tiến độ tuần từ `reading_sessions` và chuỗi ngày đọc từ `achievements`; `ReadingScheduleService` gắn tiến độ vào `GET/PUT`, `ChildAccessCredentialService` gắn khối `habit` vào `/me`. Không push, không job nền.

**Tech Stack:** .NET 10, ASP.NET Core, EF Core + Npgsql (SQLite trong test), xUnit + Moq, `InMemoryUnitOfWork` / `ManualTimeProvider` trong `StoryPlatform.UnitTests`, `ApiFactory` / `ReadingTimeApiFactory` trong `StoryPlatform.IntegrationTests`.

**Spec:** `docs/superpowers/specs/2026-11-23-child-reading-time-design.md` (mục "Thiết kế đợt 2 — Thói quen đọc"). Đợt 1 đã có sẵn trong mã nguồn (commit `875c9da`).

## Global Constraints

- Múi giờ Việt Nam qua `StoryPlatform.Application.Common.Time.VietnamTime` (`Offset`, `LocalDate`, `StartOfWeekUtc`, `StartOfNextWeekUtc`). Thứ 7 và Chủ nhật là cuối tuần (`ReadingSchedulePolicy.DayTypeOf`). Mốc thời gian lưu và trả về là UTC; giờ cấu hình là `TimeOnly` giờ Việt Nam, qua API dạng `"HH:mm"`.
- **Ngày "bé có đọc"** = ngày Việt Nam có ≥ 1 phiên đọc `SessionStatus.Completed` với `CompletedAt` (UTC) rơi trong ngày đó. Tuần tính từ Thứ 2 đến Chủ nhật. Chuỗi ngày đọc là `Achievement.StreakDays` với quy tắc "còn hiệu lực" (0 nếu `LastStreakDate` trước hôm qua).
- **Giá trị cho phép:** giờ nhắc từ **06:00** (= `ReadingSchedulePolicy.DefaultWakeTime`), nhỏ hơn giờ ngủ cùng loại ngày nếu có đặt, nằm trong một khung cùng loại ngày nếu loại ngày đó có khung (cho phép sát đầu khung, loại trừ giờ kết thúc khung); mục tiêu tuần **1–7**. Luôn kiểm khi lưu, kể cả khi `HabitEnabled = false`.
- **Câu lỗi (chép đúng):** `"Giờ nhắc đọc phải từ 06:00."`, `"Giờ nhắc đọc phải trước giờ đi ngủ."`, `"Giờ nhắc đọc phải nằm trong khung giờ được dùng."`, `"Mục tiêu từ 1 đến 7 ngày mỗi tuần."`. Giờ sai định dạng dùng lại `"Giờ không hợp lệ, hãy dùng dạng HH:mm."`. Câu nhắc: `"Đến giờ đọc truyện rồi, bé vào đọc nhé!"`.
- **Lịch nhắc:** 7 ngày kể từ hôm nay (giờ Việt Nam); bỏ thời điểm đã qua (`at <= now`); bỏ lần nhắc hôm nay nếu hôm nay bé đã hoàn thành ≥ 1 truyện; chỉ khi `HabitEnabled = true`. **Giờ yên lặng:** từ giờ ngủ ngày D đến giờ thức ngày D+1 (quy tắc giờ thức của đợt 1: đầu khung sớm nhất của D+1, nếu không có thì 06:00), xét D từ hôm qua đến hôm nay + 6, chỉ giữ khoảng có `ToUtc > now`; chỉ khi `HabitEnabled = true`.
- **Gợi ý theo tuổi** (chỉ điền sẵn form, vẫn tắt): giờ nhắc 19:00 ngày thường, 09:00 cuối tuần; mục tiêu 3 ngày (6–8 tuổi), 4 ngày (9–10 tuổi).
- **Khi `HabitEnabled = false` hoặc chưa có cấu hình**, `/me` trả `habit.enabled = false`, `reminders` và `quietPeriods` rỗng, `weeklyGoalDays = null`, `goalMetThisWeek = false`; `streakDays` và `daysReadThisWeek` vẫn trả.
- `/me` chỉ đọc (không ghi DB). Hồ sơ cũ và dữ liệu seed không đổi hành vi. Không thêm seed.
- Khi không truyền dịch vụ tính thói quen vào (tham số tùy chọn cuối constructor) thì hành vi đợt 1 giữ nguyên; test cũ không được hỏng.
- Không commit / push (CLAUDE.md). Không sửa file ngoài danh sách của từng task.
- Build solution bằng `dotnet build StoryPlatform.slnx` (thư mục gốc có cả `.sln` lẫn `.slnx`). Khi Visual Studio khóa DLL: thêm `--artifacts-path <thư-mục-project-test>/obj/claude-tmp` vào `dotnet test` / `dotnet build`, rồi xóa thư mục đó sau khi chạy.

## Bản đồ file

| File | Việc |
|---|---|
| `src/Core/StoryPlatform.Domain/Entities/ReadingSchedule.cs` | Modify: 4 thuộc tính |
| `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AddReadingHabits.cs` (+ Designer, snapshot) | **Create** bằng `dotnet ef` |
| `src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/ReadingSchedulePolicy.cs` | Modify: validation, `BuildReminders`, `BuildQuietPeriods`, hằng số |
| `src/Core/StoryPlatform.Application/Features/ReadingSessions/RewardPolicy.cs` | Modify: `LiveStreakDays` |
| `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildRewardService.cs` | Modify: dùng `LiveStreakDays` |
| `src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/DTOs/ReadingScheduleDtos.cs` | Modify: trường mới, `ReadingHabitProgressDto`, `ChildHabitDto`… |
| `src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/Services/ReadingScheduleService.cs` | Modify: lưu / trả các trường mới, gắn tiến độ |
| `src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/Interfaces/IReadingHabitService.cs` | **Create** |
| `src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/Services/ReadingHabitService.cs` | **Create** |
| `src/Core/StoryPlatform.Application/DependencyInjection.cs` | Modify: đăng ký |
| `src/Core/StoryPlatform.Application/Features/ChildProfiles/AccessCredentials/DTOs/ChildAccessCredentialDtos.cs` | Modify: `ChildSessionProfileDto.Habit` |
| `src/Core/StoryPlatform.Application/Features/ChildProfiles/AccessCredentials/Services/ChildAccessCredentialService.cs` | Modify: `/me` |
| `tests/StoryPlatform.UnitTests/Features/ChildProfiles/ReadingTime/ReadingHabitPolicyTests.cs` | **Create** |
| `tests/StoryPlatform.UnitTests/Features/ReadingSessions/RewardPolicyLiveStreakTests.cs` | **Create** |
| `tests/StoryPlatform.UnitTests/Features/ChildProfiles/ReadingTime/ReadingScheduleServiceTests.cs` | Modify: thêm test |
| `tests/StoryPlatform.UnitTests/Features/ChildProfiles/ReadingTime/ReadingHabitServiceTests.cs` | **Create** |
| `tests/StoryPlatform.UnitTests/Features/ChildProfiles/AccessCredentials/ChildAccessCredentialServiceTests.cs` | Modify: thêm test |
| `tests/StoryPlatform.IntegrationTests/Api/ReadingScheduleApiTests.cs` | Modify: thêm test |
| `docs/api/reading-time-api-test-guide.html` | Modify (gitignored): thêm trường và Task 3 |

---

### Task 1: Cột dữ liệu và migration

**Việc này làm gì (nói dễ hiểu):**
Thêm chỗ lưu cấu hình thói quen đọc cho từng bé: có bật thói quen không, giờ nhắc đọc cho ngày thường và cuối tuần, và mục tiêu đọc bao nhiêu ngày mỗi tuần. Chỉ thêm cột vào bảng cấu hình đã có, nên bé nào chưa đặt gì vẫn như cũ (tắt, không nhắc, không có mục tiêu).

**Cần thêm / còn thiếu:**
- Đã có: bảng `reading_schedules` và entity `ReadingSchedule` (đợt 1), test `MigrationChainSchemaTests`.
- Cần thêm: 4 thuộc tính trong `ReadingSchedule`; migration `AddReadingHabits` (4 cột nullable hoặc có mặc định).
- Còn thiếu / ngoài phạm vi: luật kiểm tra và API (Task 2–4). Không cần sửa cấu hình EF vì mặc định của EF đủ dùng.

**Files:**
- Modify: `src/Core/StoryPlatform.Domain/Entities/ReadingSchedule.cs`
- Create (sinh tự động): migration `AddReadingHabits` + Designer; Modify: `ApplicationDbContextModelSnapshot.cs`
- Test: `tests/StoryPlatform.UnitTests/MigrationChainSchemaTests.cs` (chạy, không sửa)

**Interfaces:**
- Produces: bốn thuộc tính của `ReadingSchedule`: `bool HabitEnabled`, `TimeOnly? ReadingReminderWeekday`, `TimeOnly? ReadingReminderWeekend`, `int? WeeklyGoalDays`.

- [ ] **Step 1: Thêm 4 thuộc tính**

Trong `ReadingSchedule.cs`, ngay sau khối giới hạn màn hình (sau dòng `public int ScreenLimitWeekendMinutes { get; set; } = 120;`) thêm:

```csharp

    // Thói quen đọc (đợt 2): nhắc giờ đọc và mục tiêu số ngày đọc mỗi tuần. Công tắc riêng, độc lập với Enabled.
    public bool HabitEnabled { get; set; }

    // Giờ nhắc đọc mỗi ngày (giờ Việt Nam); null = không nhắc loại ngày đó.
    public TimeOnly? ReadingReminderWeekday { get; set; }
    public TimeOnly? ReadingReminderWeekend { get; set; }

    // Mục tiêu: số ngày bé hoàn thành ≥ 1 truyện trong tuần (1–7); null = không đặt mục tiêu.
    public int? WeeklyGoalDays { get; set; }
```

- [ ] **Step 2: Build**

Run: `dotnet build src/Core/StoryPlatform.Infrastructure/StoryPlatform.Infrastructure.csproj`
Expected: Build succeeded, 0 error.

- [ ] **Step 3: Sinh migration**

Run: `dotnet ef migrations add AddReadingHabits --project src/Core/StoryPlatform.Infrastructure/StoryPlatform.Infrastructure.csproj --startup-project src/Core/StoryPlatform.Api/StoryPlatform.Api.csproj`

Expected: `Up()` chỉ có 4 `AddColumn` trên bảng `reading_schedules`:
- `HabitEnabled` kiểu `boolean`, NOT NULL, `defaultValue: false`.
- `ReadingReminderWeekday` và `ReadingReminderWeekend` kiểu `time without time zone`, nullable.
- `WeeklyGoalDays` kiểu `integer`, nullable.

`Down()` chỉ `DropColumn` 4 cột đó. Nếu `Up()` có thao tác trên bảng khác, dừng lại và báo người dùng (model đang lệch với migration cũ).

- [ ] **Step 4: Kiểm migration khớp model**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~MigrationChainSchemaTests"`
Expected: PASS.

Run: `dotnet ef migrations has-pending-model-changes --project src/Core/StoryPlatform.Infrastructure/StoryPlatform.Infrastructure.csproj --startup-project src/Core/StoryPlatform.Api/StoryPlatform.Api.csproj`
Expected: `No changes have been made to the model since the last migration.`

---

### Task 2: Luật thói quen trong `ReadingSchedulePolicy` và hàm streak dùng chung

**Việc này làm gì (nói dễ hiểu):**
Dạy "bộ não" tính toán biết thêm ba việc: (1) kiểm tra giờ nhắc và mục tiêu tuần phụ huynh gửi lên có hợp lý không (không sớm hơn 06:00, trước giờ ngủ, nằm trong khung giờ được dùng, mục tiêu 1–7 ngày); (2) từ cấu hình, liệt kê các thời điểm nhắc đọc trong 7 ngày tới (bỏ giờ đã qua, bỏ hôm nay nếu bé đã đọc xong một truyện); (3) liệt kê các khoảng giờ ngủ trong 7 ngày tới để app không gửi thông báo lúc bé ngủ. Ngoài ra tách quy tắc "chuỗi ngày đọc còn hiệu lực" ra thành một hàm dùng chung để màn thưởng và màn thói quen luôn cho cùng một con số. Phần này không đụng cơ sở dữ liệu nên kiểm tra được bằng giờ giả.

**Cần thêm / còn thiếu:**
- Đã có: `ReadingSchedulePolicy` (đợt 1: `Validate`, `DayTypeOf`, `BedtimeOf`, `WakeUtc`, `ToUtc`), `ScheduleSettingsInput`, quy tắc streak nằm sẵn trong `ChildRewardService.GetSummaryAsync`.
- Cần thêm: 3 tham số tùy chọn cuối `ScheduleSettingsInput`; hằng số và câu báo; luật trong `Validate`; `BuildReminders`, `BuildQuietPeriods`, `QuietPeriod`; `RewardPolicy.LiveStreakDays`.
- Còn thiếu / ngoài phạm vi: chưa đọc/ghi DB và chưa lộ ra API (Task 3–4).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/ReadingSchedulePolicy.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/RewardPolicy.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildRewardService.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ChildProfiles/ReadingTime/ReadingHabitPolicyTests.cs` (mới)
- Test: `tests/StoryPlatform.UnitTests/Features/ReadingSessions/RewardPolicyLiveStreakTests.cs` (mới)

**Interfaces:**
- Consumes: `ReadingSchedule` (Task 1), các hàm private sẵn có `BedtimeOf`, `WakeUtc`, `ToUtc`, `DayTypeOf`.
- Produces (namespace `StoryPlatform.Application.Features.ChildProfiles.ReadingTime`):
  - `readonly record struct QuietPeriod(DateTime FromUtc, DateTime ToUtc)`
  - `ScheduleSettingsInput(..., IReadOnlyCollection<ScheduleWindowInput> Windows, TimeOnly? ReminderWeekday = null, TimeOnly? ReminderWeekend = null, int? WeeklyGoalDays = null)`
  - `static IReadOnlyList<DateTime> ReadingSchedulePolicy.BuildReminders(ReadingSchedule schedule, DateTime nowUtc, bool readToday)`
  - `static IReadOnlyList<QuietPeriod> ReadingSchedulePolicy.BuildQuietPeriods(ReadingSchedule schedule, IReadOnlyCollection<ReadingScheduleWindow> windows, DateTime nowUtc)`
  - Hằng: `ReminderEarliestMessage`, `ReminderBeforeBedtimeMessage`, `ReminderInWindowMessage`, `WeeklyGoalMessage`, `ReadingReminderMessage`, `MinWeeklyGoalDays`, `MaxWeeklyGoalDays`, `ReminderHorizonDays`
  - `static int RewardPolicy.LiveStreakDays(Achievement? achievement, DateOnly today)` (namespace `StoryPlatform.Application.Features.ReadingSessions`)

- [ ] **Step 1: Viết test cho `LiveStreakDays` (đỏ)**

`tests/StoryPlatform.UnitTests/Features/ReadingSessions/RewardPolicyLiveStreakTests.cs`:

```csharp
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Domain.Entities;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

public sealed class RewardPolicyLiveStreakTests
{
    private static readonly DateOnly Today = new(2026, 11, 26);

    private static Achievement Streak(int days, DateOnly? last) =>
        new() { ChildProfileId = 1, StreakDays = days, LastStreakDate = last };

    [Fact]
    public void NoAchievement_IsZero() => Assert.Equal(0, RewardPolicy.LiveStreakDays(null, Today));

    [Fact]
    public void NeverRead_IsZero() => Assert.Equal(0, RewardPolicy.LiveStreakDays(Streak(0, null), Today));

    [Fact]
    public void ReadToday_KeepsStreak() => Assert.Equal(5, RewardPolicy.LiveStreakDays(Streak(5, Today), Today));

    [Fact]
    public void ReadYesterday_KeepsStreak() =>
        Assert.Equal(5, RewardPolicy.LiveStreakDays(Streak(5, Today.AddDays(-1)), Today));

    [Fact]
    public void LastReadTwoDaysAgo_StreakIsOver() =>
        Assert.Equal(0, RewardPolicy.LiveStreakDays(Streak(5, Today.AddDays(-2)), Today));
}
```

- [ ] **Step 2: Viết test thói quen cho policy (đỏ)**

`tests/StoryPlatform.UnitTests/Features/ChildProfiles/ReadingTime/ReadingHabitPolicyTests.cs`:

```csharp
using System.Globalization;
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildProfiles.ReadingTime;

public sealed class ReadingHabitPolicyTests
{
    // Tháng 11/2026: 23 = Thứ Hai, 26 = Thứ Năm, 27 = Thứ Sáu, 28 = Thứ Bảy, 29 = Chủ nhật. 1/12 = Thứ Ba.
    private static DateTime Vn(int month, int day, int hour, int minute) =>
        new DateTime(2026, month, day, hour, minute, 0, DateTimeKind.Utc).AddHours(-7);

    private static DateTime Nov(int day, int hour, int minute) => Vn(11, day, hour, minute);

    private static TimeOnly T(string value) => TimeOnly.ParseExact(value, "HH:mm", CultureInfo.InvariantCulture);

    private static ReadingSchedule Schedule(
        bool habit = true, string? reminderWeekday = null, string? reminderWeekend = null,
        string? bedtimeWeekday = null, string? bedtimeWeekend = null) => new()
    {
        Id = 1, ChildProfileId = 1, HabitEnabled = habit,
        ReadingReminderWeekday = reminderWeekday == null ? null : T(reminderWeekday),
        ReadingReminderWeekend = reminderWeekend == null ? null : T(reminderWeekend),
        BedtimeWeekday = bedtimeWeekday == null ? null : T(bedtimeWeekday),
        BedtimeWeekend = bedtimeWeekend == null ? null : T(bedtimeWeekend)
    };

    private static ReadingScheduleWindow W(ScheduleDayType type, string start, string end) => new()
    {
        ReadingScheduleId = 1, DayType = type, StartTime = T(start), EndTime = T(end)
    };

    private static ScheduleWindowInput In(ScheduleDayType type, string start, string end) => new(type, T(start), T(end));

    private static ScheduleSettingsInput Settings(
        IReadOnlyCollection<ScheduleWindowInput>? windows = null, string? bedtimeWeekday = null,
        string? bedtimeWeekend = null, string? reminderWeekday = null, string? reminderWeekend = null,
        int? goal = null) =>
        new(true, 20, 5, true, true, true, 60, 120,
            bedtimeWeekday == null ? null : T(bedtimeWeekday), bedtimeWeekend == null ? null : T(bedtimeWeekend),
            windows ?? [],
            reminderWeekday == null ? null : T(reminderWeekday), reminderWeekend == null ? null : T(reminderWeekend),
            goal);

    // ---------- Validate ----------

    [Fact]
    public void Validate_NoHabitSettings_IsValid() => Assert.Null(ReadingSchedulePolicy.Validate(Settings()));

    [Theory]
    [InlineData("05:59")]
    [InlineData("00:00")]
    public void Validate_ReminderBeforeSix_IsRejected(string time) =>
        Assert.Equal(ReadingSchedulePolicy.ReminderEarliestMessage,
            ReadingSchedulePolicy.Validate(Settings(reminderWeekday: time)));

    [Fact]
    public void Validate_ReminderAtSix_IsValid() =>
        Assert.Null(ReadingSchedulePolicy.Validate(Settings(reminderWeekend: "06:00")));

    [Fact]
    public void Validate_ReminderNotBeforeBedtime_IsRejected()
    {
        Assert.Equal(ReadingSchedulePolicy.ReminderBeforeBedtimeMessage,
            ReadingSchedulePolicy.Validate(Settings(bedtimeWeekday: "20:30", reminderWeekday: "20:30")));
        Assert.Null(ReadingSchedulePolicy.Validate(Settings(bedtimeWeekday: "20:30", reminderWeekday: "20:29")));
    }

    [Fact]
    public void Validate_WeekendReminderIsComparedWithWeekendBedtime()
    {
        Assert.Null(ReadingSchedulePolicy.Validate(
            Settings(bedtimeWeekday: "19:00", bedtimeWeekend: "21:00", reminderWeekend: "20:00")));
        Assert.Equal(ReadingSchedulePolicy.ReminderBeforeBedtimeMessage,
            ReadingSchedulePolicy.Validate(Settings(bedtimeWeekday: "21:00", bedtimeWeekend: "19:00", reminderWeekend: "20:00")));
    }

    [Theory]
    [InlineData("07:59", false)]
    [InlineData("08:00", true)]
    [InlineData("08:59", true)]
    [InlineData("09:00", false)]
    public void Validate_ReminderMustBeInsideAWindowOfItsDayType(string time, bool valid)
    {
        var windows = new[] { In(ScheduleDayType.Weekday, "08:00", "09:00") };

        var error = ReadingSchedulePolicy.Validate(Settings(windows, reminderWeekday: time));

        Assert.Equal(valid ? null : ReadingSchedulePolicy.ReminderInWindowMessage, error);
    }

    [Fact]
    public void Validate_DayTypeWithoutWindows_ReminderAnywhereAfterSix() =>
        Assert.Null(ReadingSchedulePolicy.Validate(
            Settings([In(ScheduleDayType.Weekday, "08:00", "09:00")], reminderWeekend: "15:00")));

    [Fact]
    public void Validate_TouchingWindows_ReminderAtJoinIsValid() =>
        Assert.Null(ReadingSchedulePolicy.Validate(Settings(
            [In(ScheduleDayType.Weekday, "07:00", "08:00"), In(ScheduleDayType.Weekday, "08:00", "09:00")],
            reminderWeekday: "08:00")));

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(-1)]
    public void Validate_GoalOutOfRange_IsRejected(int goal) =>
        Assert.Equal(ReadingSchedulePolicy.WeeklyGoalMessage, ReadingSchedulePolicy.Validate(Settings(goal: goal)));

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    public void Validate_GoalBounds_AreValid(int goal) =>
        Assert.Null(ReadingSchedulePolicy.Validate(Settings(goal: goal)));

    // ---------- BuildReminders ----------

    [Fact]
    public void BuildReminders_HabitDisabled_IsEmpty() =>
        Assert.Empty(ReadingSchedulePolicy.BuildReminders(
            Schedule(habit: false, reminderWeekday: "19:00"), Nov(23, 10, 0), readToday: false));

    [Fact]
    public void BuildReminders_NoTimes_IsEmpty() =>
        Assert.Empty(ReadingSchedulePolicy.BuildReminders(Schedule(), Nov(23, 10, 0), readToday: false));

    [Fact]
    public void BuildReminders_WeekdayOnly_ListsRemainingWeekdaysOfNextSevenDays()
    {
        var reminders = ReadingSchedulePolicy.BuildReminders(
            Schedule(reminderWeekday: "19:00"), Nov(23, 10, 0), readToday: false);

        // Hôm nay Thứ Hai đến Chủ nhật 29/11: Thứ Hai–Thứ Sáu.
        Assert.Equal([Nov(23, 19, 0), Nov(24, 19, 0), Nov(25, 19, 0), Nov(26, 19, 0), Nov(27, 19, 0)], reminders);
    }

    [Fact]
    public void BuildReminders_UsesWeekendTimeOnWeekend_AndSkipsPastTimeToday()
    {
        // Thứ Sáu 27/11 20:00: giờ nhắc 19:00 hôm nay đã qua.
        var reminders = ReadingSchedulePolicy.BuildReminders(
            Schedule(reminderWeekday: "19:00", reminderWeekend: "09:00"), Nov(27, 20, 0), readToday: false);

        Assert.Equal(
            [Nov(28, 9, 0), Nov(29, 9, 0), Vn(11, 30, 19, 0), Vn(12, 1, 19, 0), Vn(12, 2, 19, 0), Vn(12, 3, 19, 0)],
            reminders);
    }

    [Fact]
    public void BuildReminders_ReminderExactlyNow_IsSkipped()
    {
        var reminders = ReadingSchedulePolicy.BuildReminders(
            Schedule(reminderWeekday: "19:00"), Nov(23, 19, 0), readToday: false);

        Assert.Equal(Nov(24, 19, 0), reminders[0]);
    }

    [Fact]
    public void BuildReminders_AlreadyReadToday_SkipsTodayOnly()
    {
        var reminders = ReadingSchedulePolicy.BuildReminders(
            Schedule(reminderWeekday: "19:00"), Nov(23, 10, 0), readToday: true);

        Assert.Equal([Nov(24, 19, 0), Nov(25, 19, 0), Nov(26, 19, 0), Nov(27, 19, 0)], reminders);
    }

    [Fact]
    public void BuildReminders_OnlyWeekendTime_OnWeekdayStartListsWeekendDays()
    {
        var reminders = ReadingSchedulePolicy.BuildReminders(
            Schedule(reminderWeekend: "09:00"), Nov(23, 10, 0), readToday: false);

        Assert.Equal([Nov(28, 9, 0), Nov(29, 9, 0)], reminders);
    }

    // ---------- BuildQuietPeriods ----------

    [Fact]
    public void BuildQuietPeriods_HabitDisabled_IsEmpty() =>
        Assert.Empty(ReadingSchedulePolicy.BuildQuietPeriods(
            Schedule(habit: false, bedtimeWeekday: "20:30"), [], Nov(23, 10, 0)));

    [Fact]
    public void BuildQuietPeriods_NoBedtime_IsEmpty() =>
        Assert.Empty(ReadingSchedulePolicy.BuildQuietPeriods(Schedule(), [], Nov(23, 10, 0)));

    [Fact]
    public void BuildQuietPeriods_SevenNights_WakeAtSixWithoutWindows()
    {
        var periods = ReadingSchedulePolicy.BuildQuietPeriods(
            Schedule(bedtimeWeekday: "20:30", bedtimeWeekend: "21:00"), [], Nov(23, 10, 0));

        // Đêm Chủ nhật 22/11 đã hết lúc 06:00 sáng nay; còn 7 đêm từ Thứ Hai 23/11 đến Chủ nhật 29/11.
        Assert.Equal(7, periods.Count);
        Assert.Equal(new QuietPeriod(Nov(23, 20, 30), Nov(24, 6, 0)), periods[0]);
        Assert.Equal(new QuietPeriod(Nov(28, 21, 0), Nov(29, 6, 0)), periods[5]);
        Assert.Equal(new QuietPeriod(Nov(29, 21, 0), Vn(11, 30, 6, 0)), periods[6]);
    }

    [Fact]
    public void BuildQuietPeriods_WakeTimeIsFirstWindowOfNextDay()
    {
        var periods = ReadingSchedulePolicy.BuildQuietPeriods(
            Schedule(bedtimeWeekday: "20:30"), [W(ScheduleDayType.Weekend, "08:00", "11:00")], Nov(23, 10, 0));

        // Đêm Thứ Sáu 27/11 thức dậy đầu khung cuối tuần Thứ Bảy 08:00.
        Assert.Contains(new QuietPeriod(Nov(27, 20, 30), Nov(28, 8, 0)), periods);
    }

    [Fact]
    public void BuildQuietPeriods_NightInProgress_IsIncluded()
    {
        var periods = ReadingSchedulePolicy.BuildQuietPeriods(
            Schedule(bedtimeWeekday: "20:30"), [], Nov(24, 2, 0));

        Assert.Equal(new QuietPeriod(Nov(23, 20, 30), Nov(24, 6, 0)), periods[0]);
    }

    [Fact]
    public void BuildQuietPeriods_OnlyWeekdayBedtime_SkipsWeekendNights()
    {
        var periods = ReadingSchedulePolicy.BuildQuietPeriods(
            Schedule(bedtimeWeekday: "20:30"), [], Nov(23, 10, 0));

        Assert.Equal(5, periods.Count);
        Assert.DoesNotContain(periods, period => period.FromUtc == Nov(28, 20, 30));
    }
}
```

- [ ] **Step 3: Chạy test để thấy đỏ**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ReadingHabitPolicyTests|FullyQualifiedName~RewardPolicyLiveStreakTests"`
Expected: FAIL do lỗi biên dịch (thiếu `LiveStreakDays`, `BuildReminders`, `BuildQuietPeriods`, `QuietPeriod`, các hằng số mới và tham số `ScheduleSettingsInput`).

- [ ] **Step 4: Thêm `LiveStreakDays`**

Trong `RewardPolicy.cs`, thêm `using StoryPlatform.Domain.Entities;` ở đầu file (sau dòng `namespace` dạng file-scoped thì để `using` lên trên cùng), rồi trong class thêm sau `LocalToday`:

```csharp

    /// <summary>
    /// Chuỗi ngày đọc còn hiệu lực: giữ nguyên nếu lần đọc cuối là hôm nay hoặc hôm qua, ngược lại là 0.
    /// Dùng chung cho màn thưởng và màn thói quen để hai nơi luôn cho cùng một con số.
    /// </summary>
    public static int LiveStreakDays(Achievement? achievement, DateOnly today)
    {
        var last = achievement?.LastStreakDate;
        var alive = last.HasValue && (last.Value == today || last.Value == today.AddDays(-1));
        return alive ? achievement!.StreakDays : 0;
    }
```

Trong `ChildRewardService.GetSummaryAsync`, thay:

```csharp
        var today = RewardPolicy.LocalToday(_clock);
        var last = achievement?.LastStreakDate;
        var alive = last.HasValue && (last.Value == today || last.Value == today.AddDays(-1));
        var tree = await FindTreeAsync(childProfileId, ct) ?? new KnowledgeTree { ChildProfileId = childProfileId };
```

bằng:

```csharp
        var today = RewardPolicy.LocalToday(_clock);
        var tree = await FindTreeAsync(childProfileId, ct) ?? new KnowledgeTree { ChildProfileId = childProfileId };
```

và thay `StreakDays = alive ? achievement!.StreakDays : 0,` bằng `StreakDays = RewardPolicy.LiveStreakDays(achievement, today),`.

- [ ] **Step 5: Mở rộng `ReadingSchedulePolicy`**

(a) Sau record `ScheduleWindowInput` thêm:

```csharp
/// <summary>Khoảng giờ yên lặng (giờ ngủ): app của bé không gửi thông báo trong khoảng này. Mốc là UTC.</summary>
public readonly record struct QuietPeriod(DateTime FromUtc, DateTime ToUtc);
```

(b) Thay record `ScheduleSettingsInput` bằng bản có thêm ba tham số tùy chọn ở cuối:

```csharp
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
    IReadOnlyCollection<ScheduleWindowInput> Windows,
    TimeOnly? ReminderWeekday = null,
    TimeOnly? ReminderWeekend = null,
    int? WeeklyGoalDays = null);
```

(c) Trong class, cạnh các hằng `MaxScreenLimitMinutes`, thêm:

```csharp
    public const int MinWeeklyGoalDays = 1;
    public const int MaxWeeklyGoalDays = 7;
    public const int ReminderHorizonDays = 7;
```

và cạnh các câu `BedtimeRangeMessage` thêm:

```csharp
    public const string ReminderEarliestMessage = "Giờ nhắc đọc phải từ 06:00.";
    public const string ReminderBeforeBedtimeMessage = "Giờ nhắc đọc phải trước giờ đi ngủ.";
    public const string ReminderInWindowMessage = "Giờ nhắc đọc phải nằm trong khung giờ được dùng.";
    public const string WeeklyGoalMessage = "Mục tiêu từ 1 đến 7 ngày mỗi tuần.";
    public const string ReadingReminderMessage = "Đến giờ đọc truyện rồi, bé vào đọc nhé!";
```

(d) Trong `Validate`, ngay sau khối `foreach (var group in input.Windows.GroupBy(window => window.DayType)) { ... }` và trước `return null;` cuối hàm, thêm:

```csharp
        if (input.WeeklyGoalDays is { } goal && (goal < MinWeeklyGoalDays || goal > MaxWeeklyGoalDays))
        {
            return WeeklyGoalMessage;
        }

        var reminders = new[]
        {
            (DayType: ScheduleDayType.Weekday, Reminder: input.ReminderWeekday, Bedtime: input.BedtimeWeekday),
            (DayType: ScheduleDayType.Weekend, Reminder: input.ReminderWeekend, Bedtime: input.BedtimeWeekend)
        };
        foreach (var (dayType, reminder, bedtime) in reminders)
        {
            if (reminder is not { } time)
            {
                continue;
            }

            if (time < DefaultWakeTime)
            {
                return ReminderEarliestMessage;
            }

            if (bedtime is { } bedtimeValue && time >= bedtimeValue)
            {
                return ReminderBeforeBedtimeMessage;
            }

            var dayWindows = input.Windows.Where(window => window.DayType == dayType).ToList();
            if (dayWindows.Count > 0 && !dayWindows.Any(window => time >= window.Start && time < window.End))
            {
                return ReminderInWindowMessage;
            }
        }
```

(e) Ngay trước dòng `/// <summary>Lời nhắc của lượt nghỉ` thêm hai hàm:

```csharp
    /// <summary>
    /// Các thời điểm nhắc đọc trong 7 ngày kể từ hôm nay (giờ Việt Nam). Bỏ thời điểm đã qua và, nếu hôm nay bé
    /// đã hoàn thành truyện, bỏ lần nhắc hôm nay. Rỗng khi chưa bật thói quen.
    /// </summary>
    public static IReadOnlyList<DateTime> BuildReminders(ReadingSchedule schedule, DateTime nowUtc, bool readToday)
    {
        var reminders = new List<DateTime>();
        if (!schedule.HabitEnabled)
        {
            return reminders;
        }

        var today = VietnamTime.LocalDate(nowUtc);
        for (var offset = 0; offset < ReminderHorizonDays; offset++)
        {
            var day = today.AddDays(offset);
            var reminder = DayTypeOf(day) == ScheduleDayType.Weekday
                ? schedule.ReadingReminderWeekday
                : schedule.ReadingReminderWeekend;
            if (reminder is not { } time)
            {
                continue;
            }

            var at = ToUtc(day, time);
            if (at <= nowUtc || (offset == 0 && readToday))
            {
                continue;
            }

            reminders.Add(at);
        }

        return reminders;
    }

    /// <summary>
    /// Các khoảng giờ ngủ (từ giờ ngủ ngày D đến giờ thức ngày D+1) chưa kết thúc, D từ hôm qua đến hôm nay + 6.
    /// Rỗng khi chưa bật thói quen.
    /// </summary>
    public static IReadOnlyList<QuietPeriod> BuildQuietPeriods(
        ReadingSchedule schedule, IReadOnlyCollection<ReadingScheduleWindow> windows, DateTime nowUtc)
    {
        var periods = new List<QuietPeriod>();
        if (!schedule.HabitEnabled)
        {
            return periods;
        }

        var today = VietnamTime.LocalDate(nowUtc);
        for (var offset = -1; offset < ReminderHorizonDays; offset++)
        {
            var day = today.AddDays(offset);
            if (BedtimeOf(schedule, day) is not { } bedtime)
            {
                continue;
            }

            var end = WakeUtc(windows, day.AddDays(1));
            if (end > nowUtc)
            {
                periods.Add(new QuietPeriod(ToUtc(day, bedtime), end));
            }
        }

        return periods;
    }

```

- [ ] **Step 6: Chạy test để thấy xanh**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ReadingHabitPolicyTests|FullyQualifiedName~RewardPolicyLiveStreakTests|FullyQualifiedName~ReadingSchedulePolicyTests|FullyQualifiedName~ChildRewardService"`
Expected: PASS toàn bộ, gồm các test cũ của policy đợt 1 và của `ChildRewardService` (hành vi streak không đổi).

---

### Task 3: Phụ huynh cấu hình giờ nhắc và mục tiêu (GET/PUT)

**Việc này làm gì (nói dễ hiểu):**
Cho phụ huynh nhìn thấy và lưu các cài đặt thói quen ngay trên màn "Thời gian & thói quen": bật/tắt thói quen, giờ nhắc đọc cho ngày thường và cuối tuần, mục tiêu số ngày đọc mỗi tuần. Nếu phụ huynh chưa từng lưu thì màn hình được điền sẵn gợi ý theo tuổi (nhắc 19:00 ngày thường, 09:00 cuối tuần; mục tiêu 3 hoặc 4 ngày) nhưng vẫn tắt. Gửi lên giờ nhắc không hợp lý thì bị từ chối với câu giải thích rõ.

**Cần thêm / còn thiếu:**
- Đã có: `ReadingScheduleService` (`GetAsync`, `SetAsync`, `Suggestion`, `ToDto`, `Snapshot`), các DTO của đợt 1, `Validate` mở rộng ở Task 2.
- Cần thêm: 4 trường trong DTO phản hồi và request; lưu / trả / ghi audit các trường mới; gợi ý theo tuổi; khai báo `ReadingHabitProgressDto` (chỉ để chờ Task 4 điền).
- Còn thiếu / ngoài phạm vi: tiến độ tuần và chuỗi ngày đọc (khối `habit`, Task 4); `/me` (Task 4).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/DTOs/ReadingScheduleDtos.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/Services/ReadingScheduleService.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ChildProfiles/ReadingTime/ReadingScheduleServiceTests.cs`

**Interfaces:**
- Consumes: `ReadingSchedule` (Task 1); `ScheduleSettingsInput`, hằng câu báo (Task 2).
- Produces:
  - `ReadingScheduleDto` thêm `bool HabitEnabled`, `string? ReadingReminderWeekday`, `string? ReadingReminderWeekend`, `int? WeeklyGoalDays`, `ReadingHabitProgressDto? Habit`.
  - `SetReadingScheduleRequestDto` thêm `bool HabitEnabled`, `string? ReadingReminderWeekday`, `string? ReadingReminderWeekend`, `int? WeeklyGoalDays`.
  - `ReadingHabitProgressDto { int StreakDays; int DaysReadThisWeek; bool GoalMetThisWeek }`.

- [ ] **Step 1: Viết test (đỏ)**

Trong `ReadingScheduleServiceTests.cs`, thêm vào cuối class (trước dấu `}` đóng class). Các test dùng các helper sẵn có `Request(...)`, `Describe(...)`, `SeedSchedule(...)`, `_sut`, `_child`, `_uow`, `OwnerId`, `ChildId`, `T(...)`:

```csharp
    // ---------- Thói quen đọc (đợt 2) ----------

    [Fact]
    public async Task Get_NoSchedule_SuggestsHabitByAge()
    {
        var young = await _sut.GetAsync(ChildId, OwnerId);
        _child.AgeBand = AgeBand.Age_9_10;
        var older = await _sut.GetAsync(ChildId, OwnerId);

        Assert.False(young.HabitEnabled);
        Assert.Equal("19:00", young.ReadingReminderWeekday);
        Assert.Equal("09:00", young.ReadingReminderWeekend);
        Assert.Equal(3, young.WeeklyGoalDays);
        Assert.Equal(4, older.WeeklyGoalDays);
        Assert.Null(young.Habit);
    }

    [Fact]
    public async Task Set_SavesHabitFieldsAndGetReturnsThem()
    {
        var request = Request();
        request.HabitEnabled = true;
        request.ReadingReminderWeekday = "19:00";
        request.ReadingReminderWeekend = "09:30";
        request.WeeklyGoalDays = 5;

        var saved = await _sut.SetAsync(ChildId, OwnerId, request);
        var read = await _sut.GetAsync(ChildId, OwnerId);

        Assert.True(saved.HabitEnabled);
        Assert.Equal("19:00", read.ReadingReminderWeekday);
        Assert.Equal("09:30", read.ReadingReminderWeekend);
        Assert.Equal(5, read.WeeklyGoalDays);
        var schedule = Assert.Single(_uow.Items<ReadingSchedule>());
        Assert.True(schedule.HabitEnabled);
        Assert.Equal(T("09:30"), schedule.ReadingReminderWeekend);
        Assert.Equal(5, schedule.WeeklyGoalDays);
    }

    [Fact]
    public async Task Set_EmptyReminder_IsStoredAsNull()
    {
        var request = Request();
        request.ReadingReminderWeekday = "";
        request.ReadingReminderWeekend = null;

        var dto = await _sut.SetAsync(ChildId, OwnerId, request);

        Assert.Null(dto.ReadingReminderWeekday);
        Assert.Null(dto.ReadingReminderWeekend);
        Assert.Null(dto.WeeklyGoalDays);
    }

    [Fact]
    public async Task Set_BadReminderFormat_IsRejected()
    {
        var request = Request();
        request.ReadingReminderWeekday = "7pm";

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.SetAsync(ChildId, OwnerId, request));

        Assert.Equal(ReadingSchedulePolicy.InvalidTimeMessage, error.Message);
        Assert.Empty(_uow.Items<ReadingSchedule>());
    }

    [Fact]
    public async Task Set_ReminderAfterBedtime_IsRejected()
    {
        var request = Request(); // giờ ngủ ngày thường 20:30
        request.ReadingReminderWeekday = "20:45";

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.SetAsync(ChildId, OwnerId, request));

        Assert.Equal(ReadingSchedulePolicy.ReminderBeforeBedtimeMessage, error.Message);
    }

    [Fact]
    public async Task Set_GoalOutOfRange_IsRejected()
    {
        var request = Request();
        request.WeeklyGoalDays = 8;

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.SetAsync(ChildId, OwnerId, request));

        Assert.Equal(ReadingSchedulePolicy.WeeklyGoalMessage, error.Message);
    }

    [Fact]
    public async Task Set_Existing_ReplacesHabitFields()
    {
        var schedule = SeedSchedule(false);
        schedule.HabitEnabled = true;
        schedule.ReadingReminderWeekday = T("19:00");
        schedule.WeeklyGoalDays = 3;

        var request = Request();
        request.HabitEnabled = false;
        request.ReadingReminderWeekday = null;
        request.WeeklyGoalDays = null;
        var dto = await _sut.SetAsync(ChildId, OwnerId, request);

        Assert.False(dto.HabitEnabled);
        Assert.Null(schedule.ReadingReminderWeekday);
        Assert.Null(schedule.WeeklyGoalDays);
    }
```

- [ ] **Step 2: Chạy test để thấy đỏ**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ReadingScheduleServiceTests"`
Expected: FAIL do lỗi biên dịch (DTO chưa có `HabitEnabled`, `ReadingReminderWeekday`…).

- [ ] **Step 3: Cập nhật DTO**

Trong `ReadingScheduleDtos.cs`:

(a) Trong `ReadingScheduleDto`, ngay sau `public int ScreenLimitWeekendMinutes { get; set; }` thêm:

```csharp
    public bool HabitEnabled { get; set; }
    /// <summary>Giờ nhắc đọc dạng HH:mm (giờ Việt Nam); null = không nhắc loại ngày đó.</summary>
    public string? ReadingReminderWeekday { get; set; }
    public string? ReadingReminderWeekend { get; set; }
    /// <summary>Mục tiêu số ngày đọc mỗi tuần (1–7); null = không đặt.</summary>
    public int? WeeklyGoalDays { get; set; }
    /// <summary>Tiến độ tuần và chuỗi ngày đọc; null khi chưa lưu cấu hình lần nào.</summary>
    public ReadingHabitProgressDto? Habit { get; set; }
```

(b) Trong `SetReadingScheduleRequestDto`, ngay sau `public int ScreenLimitWeekendMinutes { get; set; } = 120;` thêm:

```csharp
    public bool HabitEnabled { get; set; }
    /// <summary>HH:mm từ 06:00, trước giờ ngủ, trong khung giờ được dùng; null hoặc rỗng = không nhắc.</summary>
    public string? ReadingReminderWeekday { get; set; }
    public string? ReadingReminderWeekend { get; set; }
    /// <summary>1–7; null = không đặt mục tiêu.</summary>
    public int? WeeklyGoalDays { get; set; }
```

(c) Cuối file (ngoài mọi class) thêm:

```csharp
/// <summary>Tiến độ thói quen đọc hiển thị cho phụ huynh.</summary>
public class ReadingHabitProgressDto
{
    /// <summary>Chuỗi ngày đọc còn hiệu lực (0 nếu bé đã bỏ lỡ từ hôm kia trở đi).</summary>
    public int StreakDays { get; set; }
    /// <summary>Số ngày trong tuần này (từ Thứ 2, giờ Việt Nam) bé hoàn thành ≥ 1 truyện.</summary>
    public int DaysReadThisWeek { get; set; }
    public bool GoalMetThisWeek { get; set; }
}
```

- [ ] **Step 4: Cập nhật `ReadingScheduleService`**

(a) Trong `SetAsync`, ngay sau dòng `var bedtimeWeekend = ParseOptionalTime(request.BedtimeWeekend);` thêm:

```csharp
        var reminderWeekday = ParseOptionalTime(request.ReadingReminderWeekday);
        var reminderWeekend = ParseOptionalTime(request.ReadingReminderWeekend);
```

và đổi lời gọi `Validate` thành:

```csharp
        var error = ReadingSchedulePolicy.Validate(new ScheduleSettingsInput(
            request.BreakEnabled, request.BreakAfterMinutes, request.BreakDurationMinutes,
            request.BreakRemindEyes, request.BreakRemindWater, request.BreakRemindMove,
            request.ScreenLimitWeekdayMinutes, request.ScreenLimitWeekendMinutes,
            bedtimeWeekday, bedtimeWeekend, windowsInput,
            reminderWeekday, reminderWeekend, request.WeeklyGoalDays));
```

(b) Ngay sau dòng `schedule.ScreenLimitWeekendMinutes = request.ScreenLimitWeekendMinutes;` trong `SetAsync` thêm:

```csharp
        schedule.HabitEnabled = request.HabitEnabled;
        schedule.ReadingReminderWeekday = reminderWeekday;
        schedule.ReadingReminderWeekend = reminderWeekend;
        schedule.WeeklyGoalDays = request.WeeklyGoalDays;
```

(c) Trong `Suggestion(...)`, thêm vào object initializer của `new ReadingSchedule { ... }` (sau `ScreenLimitWeekendMinutes = young ? 90 : 120`, nhớ thêm dấu phẩy):

```csharp
            ScreenLimitWeekendMinutes = young ? 90 : 120,
            HabitEnabled = false,
            ReadingReminderWeekday = new TimeOnly(19, 0),
            ReadingReminderWeekend = new TimeOnly(9, 0),
            WeeklyGoalDays = young ? 3 : 4
```

(d) Trong `ToDto(...)`, ngay sau `ScreenLimitWeekendMinutes = schedule.ScreenLimitWeekendMinutes,` thêm:

```csharp
        HabitEnabled = schedule.HabitEnabled,
        ReadingReminderWeekday = FormatOptional(schedule.ReadingReminderWeekday),
        ReadingReminderWeekend = FormatOptional(schedule.ReadingReminderWeekend),
        WeeklyGoalDays = schedule.WeeklyGoalDays,
```

(e) Trong `Snapshot(...)`, ngay sau `schedule.ScreenLimitWeekendMinutes,` thêm:

```csharp
        schedule.HabitEnabled,
        ReadingReminderWeekday = FormatOptional(schedule.ReadingReminderWeekday),
        ReadingReminderWeekend = FormatOptional(schedule.ReadingReminderWeekend),
        schedule.WeeklyGoalDays,
```

- [ ] **Step 5: Chạy test để thấy xanh**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ReadingScheduleServiceTests|FullyQualifiedName~ReadingSchedulePolicyTests|FullyQualifiedName~ReadingHabitPolicyTests"`
Expected: PASS toàn bộ, gồm các test cũ của đợt 1.

Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~ReadingScheduleApiTests"`
Expected: PASS (các test đợt 1 vẫn xanh vì trường mới có mặc định).

---

### Task 4: Tiến độ tuần, chuỗi ngày đọc, lịch nhắc cho phụ huynh và `/me` của bé

**Việc này làm gì (nói dễ hiểu):**
Tính con số thật để hiển thị: tuần này bé đọc xong truyện được bao nhiêu ngày, đã đạt mục tiêu chưa, chuỗi ngày đọc liên tiếp hiện tại là bao nhiêu. Phụ huynh thấy các số này ngay trên màn cấu hình. Với bé, màn thông tin của bé (`/me`) trả thêm lịch nhắc đọc cho 7 ngày tới và các khoảng giờ ngủ để app của bé tự đặt thông báo trên máy, không gửi nhắc vào giờ bé đang ngủ và không nhắc nếu hôm nay bé đã đọc xong một truyện.

**Cần thêm / còn thiếu:**
- Đã có: `ReadingSession` (`Status`, `CompletedAt`), `Achievement` (`StreakDays`, `LastStreakDate`), `RewardPolicy.LiveStreakDays` và `BuildReminders` / `BuildQuietPeriods` (Task 2), DTO tiến độ (Task 3), `/me` của đợt 1 (`ChildSessionProfileDto.ReadingTime`).
- Cần thêm: `IReadingHabitService` + `ReadingHabitService`; DTO `ChildHabitDto`, `HabitReminderDto`, `HabitQuietPeriodDto`; gắn `Habit` vào `GET/PUT` của phụ huynh và `/me`; đăng ký DI.
- Còn thiếu / ngoài phạm vi: push từ backend, huy hiệu hay thông báo khi đạt mục tiêu (ngoài phạm vi spec).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/DTOs/ReadingScheduleDtos.cs`
- Create: `src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/Interfaces/IReadingHabitService.cs`
- Create: `src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/Services/ReadingHabitService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/Services/ReadingScheduleService.cs`
- Modify: `src/Core/StoryPlatform.Application/DependencyInjection.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ChildProfiles/AccessCredentials/DTOs/ChildAccessCredentialDtos.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ChildProfiles/AccessCredentials/Services/ChildAccessCredentialService.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ChildProfiles/ReadingTime/ReadingHabitServiceTests.cs` (mới)
- Test: `tests/StoryPlatform.UnitTests/Features/ChildProfiles/ReadingTime/ReadingScheduleServiceTests.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ChildProfiles/AccessCredentials/ChildAccessCredentialServiceTests.cs`

**Interfaces:**
- Consumes: Task 1–3.
- Produces:
  - `IReadingHabitService.GetProgressAsync(int childProfileId, int? weeklyGoalDays, CancellationToken)` → `Task<ReadingHabitProgressDto>`; `GetChildHabitAsync(int childProfileId, CancellationToken)` → `Task<ChildHabitDto>`.
  - `ChildHabitDto { bool Enabled; int StreakDays; int DaysReadThisWeek; int? WeeklyGoalDays; bool GoalMetThisWeek; List<HabitReminderDto> Reminders; List<HabitQuietPeriodDto> QuietPeriods }`, `HabitReminderDto { DateTime At; string Message }`, `HabitQuietPeriodDto { DateTime From; DateTime To }`.
  - `ReadingHabitService(IUnitOfWork, TimeProvider)`.
  - `ReadingScheduleService(IUnitOfWork, IChildProfileAccessGuard, IAuditLogWriter, TimeProvider, IReadingHabitService? habit = null)`.
  - `ChildAccessCredentialService(..., IChildFeatureService? childFeatures = null, IReadingHabitService? readingHabit = null)`; `ChildSessionProfileDto.Habit : ChildHabitDto?`.

- [ ] **Step 1: Viết test cho `ReadingHabitService` (đỏ)**

`tests/StoryPlatform.UnitTests/Features/ChildProfiles/ReadingTime/ReadingHabitServiceTests.cs`:

```csharp
using System.Globalization;
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime;
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.ReadingSessions;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildProfiles.ReadingTime;

public sealed class ReadingHabitServiceTests
{
    private const int ChildId = 1;
    // Thứ Năm 26/11/2026, 10:00 giờ Việt Nam. Tuần này bắt đầu Thứ Hai 23/11 00:00 giờ Việt Nam.
    private static readonly DateTime Now = new(2026, 11, 26, 3, 0, 0, DateTimeKind.Utc);

    private readonly InMemoryUnitOfWork _uow = new();
    private readonly ManualTimeProvider _clock = new(Now);
    private readonly ReadingHabitService _sut;
    private int _nextSessionId = 1;

    public ReadingHabitServiceTests()
    {
        _sut = new ReadingHabitService(_uow, _clock);
    }

    private static DateTime Vn(int month, int day, int hour, int minute) =>
        new DateTime(2026, month, day, hour, minute, 0, DateTimeKind.Utc).AddHours(-7);

    private static TimeOnly T(string value) => TimeOnly.ParseExact(value, "HH:mm", CultureInfo.InvariantCulture);

    private void Done(DateTime completedAtUtc, int childId = ChildId, SessionStatus status = SessionStatus.Completed,
        bool hasCompletedAt = true) => _uow.Seed(new ReadingSession
    {
        Id = _nextSessionId++, ChildProfileId = childId, StoryId = 1, Status = status,
        StartedAt = completedAtUtc.AddMinutes(-10), CompletedAt = hasCompletedAt ? completedAtUtc : null
    });

    private ReadingSchedule Schedule(bool habit = true, int? goal = 3) => _uow.Seed(new ReadingSchedule
    {
        Id = 1, ChildProfileId = ChildId, HabitEnabled = habit, WeeklyGoalDays = goal,
        ReadingReminderWeekday = T("19:00"), ReadingReminderWeekend = T("09:00"),
        BedtimeWeekday = T("20:30"), BedtimeWeekend = T("21:00")
    });

    // ---------- GetProgressAsync ----------

    [Fact]
    public async Task Progress_CountsDistinctVietnamDaysOfThisWeekOnly()
    {
        Done(Vn(11, 23, 9, 0));
        Done(Vn(11, 23, 15, 0));     // cùng ngày Thứ Hai: chỉ tính 1
        Done(Vn(11, 25, 20, 0));     // Thứ Tư
        Done(Vn(11, 22, 23, 59));    // Chủ nhật tuần trước: không tính
        Done(Vn(11, 23, 0, 0));      // đúng 00:00 Thứ Hai: tính (cùng ngày Thứ Hai)

        var progress = await _sut.GetProgressAsync(ChildId, 3);

        Assert.Equal(2, progress.DaysReadThisWeek);
    }

    [Fact]
    public async Task Progress_IgnoresUnfinishedOtherChildAndMissingCompletedAt()
    {
        Done(Vn(11, 24, 10, 0), status: SessionStatus.Reading);
        Done(Vn(11, 24, 10, 0), status: SessionStatus.Abandoned);
        Done(Vn(11, 24, 10, 0), status: SessionStatus.ForceExited);
        Done(Vn(11, 24, 10, 0), childId: 2);
        Done(Vn(11, 24, 10, 0), hasCompletedAt: false);

        Assert.Equal(0, (await _sut.GetProgressAsync(ChildId, 3)).DaysReadThisWeek);
    }

    [Fact]
    public async Task Progress_NextWeekBoundaryIsMondayInVietnam()
    {
        Done(Vn(11, 30, 0, 0)); // 00:00 Thứ Hai 30/11 giờ Việt Nam: thuộc tuần sau

        Assert.Equal(0, (await _sut.GetProgressAsync(ChildId, null)).DaysReadThisWeek);
    }

    [Fact]
    public async Task Progress_GoalMetOnlyWhenEnoughDays()
    {
        Done(Vn(11, 23, 9, 0));
        Done(Vn(11, 25, 9, 0));

        Assert.True((await _sut.GetProgressAsync(ChildId, 2)).GoalMetThisWeek);
        Assert.False((await _sut.GetProgressAsync(ChildId, 3)).GoalMetThisWeek);
        Assert.False((await _sut.GetProgressAsync(ChildId, null)).GoalMetThisWeek);
    }

    [Fact]
    public async Task Progress_StreakIsAliveYesterdayAndOverAfterTwoDays()
    {
        var achievement = _uow.Seed(new Achievement { Id = 1, ChildProfileId = ChildId, StreakDays = 5 });
        achievement.LastStreakDate = new DateOnly(2026, 11, 25);
        Assert.Equal(5, (await _sut.GetProgressAsync(ChildId, null)).StreakDays);

        achievement.LastStreakDate = new DateOnly(2026, 11, 24);
        Assert.Equal(0, (await _sut.GetProgressAsync(ChildId, null)).StreakDays);
    }

    // ---------- GetChildHabitAsync ----------

    [Fact]
    public async Task ChildHabit_NoSchedule_IsDisabledButKeepsStreakAndDays()
    {
        _uow.Seed(new Achievement { Id = 1, ChildProfileId = ChildId, StreakDays = 4, LastStreakDate = new DateOnly(2026, 11, 26) });
        Done(Vn(11, 24, 10, 0));

        var habit = await _sut.GetChildHabitAsync(ChildId);

        Assert.False(habit.Enabled);
        Assert.Equal(4, habit.StreakDays);
        Assert.Equal(1, habit.DaysReadThisWeek);
        Assert.Null(habit.WeeklyGoalDays);
        Assert.False(habit.GoalMetThisWeek);
        Assert.Empty(habit.Reminders);
        Assert.Empty(habit.QuietPeriods);
    }

    [Fact]
    public async Task ChildHabit_HabitSwitchedOff_HidesGoalAndSchedules()
    {
        Schedule(habit: false, goal: 3);

        var habit = await _sut.GetChildHabitAsync(ChildId);

        Assert.False(habit.Enabled);
        Assert.Null(habit.WeeklyGoalDays);
        Assert.Empty(habit.Reminders);
        Assert.Empty(habit.QuietPeriods);
    }

    [Fact]
    public async Task ChildHabit_Enabled_ListsSevenDaysOfRemindersAndNights()
    {
        Schedule();

        var habit = await _sut.GetChildHabitAsync(ChildId);

        Assert.True(habit.Enabled);
        Assert.Equal(3, habit.WeeklyGoalDays);
        // Thứ Năm 26, Thứ Sáu 27 (19:00), Thứ Bảy 28, Chủ nhật 29 (09:00), Thứ Hai 30, Thứ Ba 1/12, Thứ Tư 2/12 (19:00).
        Assert.Equal(
            [Vn(11, 26, 19, 0), Vn(11, 27, 19, 0), Vn(11, 28, 9, 0), Vn(11, 29, 9, 0), Vn(11, 30, 19, 0), Vn(12, 1, 19, 0), Vn(12, 2, 19, 0)],
            habit.Reminders.Select(reminder => reminder.At));
        Assert.All(habit.Reminders, reminder => Assert.Equal(ReadingSchedulePolicy.ReadingReminderMessage, reminder.Message));
        Assert.Equal(7, habit.QuietPeriods.Count);
        Assert.Equal(Vn(11, 26, 20, 30), habit.QuietPeriods[0].From);
        Assert.Equal(Vn(11, 27, 6, 0), habit.QuietPeriods[0].To);
        Assert.Equal(Vn(11, 28, 21, 0), habit.QuietPeriods[2].From);
    }

    [Fact]
    public async Task ChildHabit_AlreadyReadToday_SkipsTodaysReminder()
    {
        Schedule();
        Done(Vn(11, 26, 8, 0));

        var habit = await _sut.GetChildHabitAsync(ChildId);

        Assert.Equal(Vn(11, 27, 19, 0), habit.Reminders[0].At);
        Assert.Equal(6, habit.Reminders.Count);
    }

    [Fact]
    public async Task ChildHabit_NightWindowEndsAtFirstWindowOfNextDay()
    {
        Schedule();
        _uow.Seed(new ReadingScheduleWindow
        {
            Id = 1, ReadingScheduleId = 1, DayType = ScheduleDayType.Weekend, Slot = 1,
            StartTime = T("08:00"), EndTime = T("11:00")
        });

        var habit = await _sut.GetChildHabitAsync(ChildId);

        Assert.Equal(Vn(11, 28, 8, 0), habit.QuietPeriods[1].To); // đêm Thứ Sáu thức dậy lúc 08:00 Thứ Bảy
    }
}
```

- [ ] **Step 2: Viết test cho `ReadingScheduleService` và `/me` (đỏ)**

Trong `ReadingScheduleServiceTests.cs`, thêm `using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Interfaces;` và thêm vào cuối class:

```csharp
    private ReadingScheduleService SutWithHabit(Mock<IReadingHabitService> habit) =>
        new(_uow, _guard.Object, _audit.Object, _clock, habit.Object);

    [Fact]
    public async Task Get_Existing_IncludesHabitProgress()
    {
        var schedule = SeedSchedule(false);
        schedule.WeeklyGoalDays = 4;
        var habit = new Mock<IReadingHabitService>();
        habit.Setup(service => service.GetProgressAsync(ChildId, 4, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ReadingHabitProgressDto { StreakDays = 3, DaysReadThisWeek = 2, GoalMetThisWeek = false });

        var dto = await SutWithHabit(habit).GetAsync(ChildId, OwnerId);

        Assert.Equal(3, dto.Habit!.StreakDays);
        Assert.Equal(2, dto.Habit.DaysReadThisWeek);
    }

    [Fact]
    public async Task Get_NoSchedule_HasNoHabitProgress()
    {
        var habit = new Mock<IReadingHabitService>();

        var dto = await SutWithHabit(habit).GetAsync(ChildId, OwnerId);

        Assert.Null(dto.Habit);
        habit.Verify(service => service.GetProgressAsync(It.IsAny<int>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Set_ReturnsHabitProgressWithSavedGoal()
    {
        var habit = new Mock<IReadingHabitService>();
        habit.Setup(service => service.GetProgressAsync(ChildId, 5, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ReadingHabitProgressDto { StreakDays = 1, DaysReadThisWeek = 1, GoalMetThisWeek = false });
        var request = Request();
        request.WeeklyGoalDays = 5;

        var dto = await SutWithHabit(habit).SetAsync(ChildId, OwnerId, request);

        Assert.Equal(1, dto.Habit!.StreakDays);
    }

    [Fact]
    public async Task Get_WithoutHabitService_LeavesHabitNull()
    {
        SeedSchedule(false);

        Assert.Null((await _sut.GetAsync(ChildId, OwnerId)).Habit);
    }
```

Trong `ChildAccessCredentialServiceTests.cs`, thêm `using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.DTOs;` (nếu chưa có) và thêm vào cuối class:

```csharp
    // ---------- Thói quen đọc (đợt 2) ----------

    private readonly Mock<IReadingHabitService> _readingHabit = new();

    private ChildAccessCredentialService SutWithHabit() => new(
        _unitOfWork.Object, _guard.Object, _jwtTokenGenerator.Object, _limiter.Object,
        _auditLogWriter.Object, _eligibility.Object, _protector, readingHabit: _readingHabit.Object);

    [Fact]
    public async Task GetMySessionProfileAsync_WithHabitService_ReturnsHabit()
    {
        _profileRepo.Setup(repository => repository.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildProfile { Id = 1, Nickname = "Bé An", AgeBand = AgeBand.Age_6_8 });
        _readingHabit.Setup(service => service.GetChildHabitAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildHabitDto { Enabled = true, StreakDays = 2, DaysReadThisWeek = 1, WeeklyGoalDays = 3 });

        var result = await SutWithHabit().GetMySessionProfileAsync(1);

        Assert.True(result.Habit!.Enabled);
        Assert.Equal(2, result.Habit.StreakDays);
        Assert.Equal(3, result.Habit.WeeklyGoalDays);
    }

    [Fact]
    public async Task GetMySessionProfileAsync_WithoutHabitService_HasNoHabit()
    {
        _profileRepo.Setup(repository => repository.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildProfile { Id = 1, Nickname = "Bé An", AgeBand = AgeBand.Age_6_8 });

        Assert.Null((await _sut.GetMySessionProfileAsync(1)).Habit);
    }
```

- [ ] **Step 3: Chạy test để thấy đỏ**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ReadingHabitServiceTests|FullyQualifiedName~ReadingScheduleServiceTests|FullyQualifiedName~ChildAccessCredentialServiceTests"`
Expected: FAIL do lỗi biên dịch (thiếu `IReadingHabitService`, `ReadingHabitService`, `ChildHabitDto`, tham số `readingHabit`…).

- [ ] **Step 4: Thêm DTO cho bé**

Trong `ReadingScheduleDtos.cs`, thêm cuối file:

```csharp
/// <summary>Khối thói quen đọc trong /me của bé: tiến độ, lịch nhắc cho app đặt thông báo cục bộ, giờ yên lặng.</summary>
public class ChildHabitDto
{
    /// <summary>false khi phụ huynh chưa bật thói quen: reminders và quietPeriods rỗng.</summary>
    public bool Enabled { get; set; }
    public int StreakDays { get; set; }
    public int DaysReadThisWeek { get; set; }
    public int? WeeklyGoalDays { get; set; }
    public bool GoalMetThisWeek { get; set; }
    public List<HabitReminderDto> Reminders { get; set; } = new();
    public List<HabitQuietPeriodDto> QuietPeriods { get; set; } = new();
}

public class HabitReminderDto
{
    /// <summary>Thời điểm nhắc (UTC).</summary>
    public DateTime At { get; set; }
    public string Message { get; set; } = string.Empty;
}

/// <summary>Khoảng giờ ngủ (UTC): app không gửi thông báo nào trong khoảng này.</summary>
public class HabitQuietPeriodDto
{
    public DateTime From { get; set; }
    public DateTime To { get; set; }
}
```

- [ ] **Step 5: Tạo interface và service**

`src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/Interfaces/IReadingHabitService.cs`:

```csharp
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.DTOs;

namespace StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Interfaces;

/// <summary>Thói quen đọc: tiến độ tuần, chuỗi ngày đọc, lịch nhắc. Chỉ đọc DB, không ghi.</summary>
public interface IReadingHabitService
{
    /// <summary>Tiến độ cho phụ huynh; <paramref name="weeklyGoalDays"/> null thì không bao giờ đạt mục tiêu.</summary>
    Task<ReadingHabitProgressDto> GetProgressAsync(
        int childProfileId, int? weeklyGoalDays, CancellationToken cancellationToken = default);

    /// <summary>Khối habit của /me: tiến độ + lịch nhắc 7 ngày + giờ yên lặng (rỗng khi chưa bật thói quen).</summary>
    Task<ChildHabitDto> GetChildHabitAsync(int childProfileId, CancellationToken cancellationToken = default);
}
```

`src/Core/StoryPlatform.Application/Features/ChildProfiles/ReadingTime/Services/ReadingHabitService.cs`:

```csharp
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Time;
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.DTOs;
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Services;

public class ReadingHabitService : IReadingHabitService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _clock;

    public ReadingHabitService(IUnitOfWork unitOfWork, TimeProvider clock)
    {
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    private DateTime UtcNow => _clock.GetUtcNow().UtcDateTime;

    public async Task<ReadingHabitProgressDto> GetProgressAsync(
        int childProfileId, int? weeklyGoalDays, CancellationToken cancellationToken = default)
    {
        var daysRead = (await ReadDaysThisWeekAsync(childProfileId, cancellationToken)).Count;
        return new ReadingHabitProgressDto
        {
            StreakDays = await LiveStreakAsync(childProfileId, cancellationToken),
            DaysReadThisWeek = daysRead,
            GoalMetThisWeek = weeklyGoalDays is { } goal && daysRead >= goal
        };
    }

    public async Task<ChildHabitDto> GetChildHabitAsync(
        int childProfileId, CancellationToken cancellationToken = default)
    {
        var now = UtcNow;
        var daysRead = await ReadDaysThisWeekAsync(childProfileId, cancellationToken);
        var schedule = await _unitOfWork.Repository<ReadingSchedule>().FirstOrDefaultAsync(
            value => value.ChildProfileId == childProfileId, cancellationToken: cancellationToken);
        var habit = new ChildHabitDto
        {
            StreakDays = await LiveStreakAsync(childProfileId, cancellationToken),
            DaysReadThisWeek = daysRead.Count
        };
        if (schedule is not { HabitEnabled: true })
        {
            return habit;
        }

        var windows = await _unitOfWork.Repository<ReadingScheduleWindow>().FindAsync(
            value => value.ReadingScheduleId == schedule.Id, cancellationToken: cancellationToken);
        var readToday = daysRead.Contains(VietnamTime.LocalDate(now));

        habit.Enabled = true;
        habit.WeeklyGoalDays = schedule.WeeklyGoalDays;
        habit.GoalMetThisWeek = schedule.WeeklyGoalDays is { } goal && daysRead.Count >= goal;
        habit.Reminders = ReadingSchedulePolicy.BuildReminders(schedule, now, readToday)
            .Select(at => new HabitReminderDto { At = at, Message = ReadingSchedulePolicy.ReadingReminderMessage })
            .ToList();
        habit.QuietPeriods = ReadingSchedulePolicy.BuildQuietPeriods(schedule, windows, now)
            .Select(period => new HabitQuietPeriodDto { From = period.FromUtc, To = period.ToUtc })
            .ToList();
        return habit;
    }

    // Các ngày Việt Nam trong tuần này (từ Thứ 2) bé hoàn thành ≥ 1 truyện.
    private async Task<HashSet<DateTime>> ReadDaysThisWeekAsync(int childProfileId, CancellationToken cancellationToken)
    {
        var now = UtcNow;
        var weekStart = VietnamTime.StartOfWeekUtc(now);
        var nextWeek = VietnamTime.StartOfNextWeekUtc(now);
        var sessions = await _unitOfWork.Repository<ReadingSession>().FindAsync(
            value => value.ChildProfileId == childProfileId
                     && value.Status == SessionStatus.Completed
                     && value.CompletedAt != null
                     && value.CompletedAt >= weekStart
                     && value.CompletedAt < nextWeek,
            cancellationToken: cancellationToken);
        return sessions.Select(value => VietnamTime.LocalDate(value.CompletedAt!.Value)).ToHashSet();
    }

    private async Task<int> LiveStreakAsync(int childProfileId, CancellationToken cancellationToken)
    {
        var achievement = await _unitOfWork.Repository<Achievement>().FirstOrDefaultAsync(
            value => value.ChildProfileId == childProfileId && !value.IsDeleted,
            cancellationToken: cancellationToken);
        return RewardPolicy.LiveStreakDays(achievement, RewardPolicy.LocalToday(_clock));
    }
}
```

- [ ] **Step 6: Gắn tiến độ vào `ReadingScheduleService`**

(a) Thêm field và tham số cuối constructor:

```csharp
    private readonly IReadingHabitService? _habit;

    public ReadingScheduleService(
        IUnitOfWork unitOfWork,
        IChildProfileAccessGuard accessGuard,
        IAuditLogWriter auditLogWriter,
        TimeProvider clock,
        IReadingHabitService? habit = null)
    {
        _unitOfWork = unitOfWork;
        _accessGuard = accessGuard;
        _auditLogWriter = auditLogWriter;
        _clock = clock;
        _habit = habit;
    }
```

(b) Trong `GetAsync`, thay:

```csharp
        if (schedule != null)
        {
            return ToDto(childProfileId, schedule, windows, isSuggested: false);
        }
```

bằng:

```csharp
        if (schedule != null)
        {
            var dto = ToDto(childProfileId, schedule, windows, isSuggested: false);
            dto.Habit = await HabitProgressAsync(childProfileId, schedule, cancellationToken);
            return dto;
        }
```

(c) Trong `SetAsync`, thay dòng cuối `return ToDto(childProfileId, schedule, windows, isSuggested: false);` bằng:

```csharp
        var result = ToDto(childProfileId, schedule, windows, isSuggested: false);
        result.Habit = await HabitProgressAsync(childProfileId, schedule, cancellationToken);
        return result;
```

(d) Thêm hàm private (cạnh `LoadAsync`):

```csharp
    private async Task<ReadingHabitProgressDto?> HabitProgressAsync(
        int childProfileId, ReadingSchedule schedule, CancellationToken cancellationToken) =>
        _habit == null ? null : await _habit.GetProgressAsync(childProfileId, schedule.WeeklyGoalDays, cancellationToken);
```

- [ ] **Step 7: Gắn khối `habit` vào `/me`**

Trong `ChildAccessCredentialDtos.cs`, trong `ChildSessionProfileDto` thêm (cạnh `ReadingTime`):

```csharp
    /// <summary>Thói quen đọc: tiến độ, lịch nhắc, giờ yên lặng (null khi không bật dịch vụ thói quen).</summary>
    public StoryPlatform.Application.Features.ChildProfiles.ReadingTime.DTOs.ChildHabitDto? Habit { get; set; }
```

Trong `ChildAccessCredentialService.cs`:
- thêm `using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Interfaces;` (đã có cho `IReadingTimeGate`, bỏ qua nếu thấy);
- thêm field `private readonly IReadingHabitService? _readingHabit;`;
- thêm tham số cuối constructor `IReadingHabitService? readingHabit = null` (sau `IChildFeatureService? childFeatures = null`) cùng dòng gán `_readingHabit = readingHabit;`, và thêm vào phần `<param>` doc: `/// <param name="readingHabit">Khối thói quen đọc trong /me; null thì không trả.</param>`;
- trong `GetMySessionProfileAsync`, thêm vào object initializer sau `DisabledFeatures = ...` (thêm dấu phẩy cho dòng đó):

```csharp
            Habit = _readingHabit == null
                ? null
                : await _readingHabit.GetChildHabitAsync(profile.Id, cancellationToken)
```

- [ ] **Step 8: Đăng ký DI**

Trong `DependencyInjection.cs`, ngay dưới bốn dòng đăng ký `ReadingScheduleService` / `IReadingScheduleService` / `IReadingTimeGate` / `IScreenTimeRecorder` thêm:

```csharp
        services.AddScoped<IReadingHabitService, ReadingHabitService>();
```

- [ ] **Step 9: Chạy test để thấy xanh**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ChildProfiles|FullyQualifiedName~ReadingSessions"`
Expected: PASS toàn bộ.

---

### Task 5: Test tích hợp và trang hướng dẫn test API

**Việc này làm gì (nói dễ hiểu):**
Chạy thử thật qua HTTP (cơ sở dữ liệu tạm) để chắc chắn phần thói quen đọc hoạt động trọn vẹn: phụ huynh lưu giờ nhắc và mục tiêu rồi đọc lại đúng; gửi giờ nhắc sai bị từ chối; bé gọi `/me` thấy lịch nhắc và giờ yên lặng. Sau đó cập nhật trang hướng dẫn test API để người test chạy tay được các tình huống này trên dữ liệu seed thật, rồi chạy lại toàn bộ test.

**Cần thêm / còn thiếu:**
- Đã có: `ReadingTimeApiFactory` (đồng hồ cố định 12:00 giờ Việt Nam), `ReadingScheduleApiTests` với `Url`, `Body`, `ChildWithQrAsync`, `EasyLoginUrl`; trang `docs/api/reading-time-api-test-guide.html` đợt 1 (gitignored).
- Cần thêm: 3 test tích hợp; trường và test mới trong trang hướng dẫn (thêm Task 3 "Thói quen đọc").
- Còn thiếu / ngoài phạm vi: cập nhật tài liệu nghiệp vụ WF-L1A / SCR-L1A-02 (làm riêng).

**Files:**
- Modify: `tests/StoryPlatform.IntegrationTests/Api/ReadingScheduleApiTests.cs`
- Modify: `docs/api/reading-time-api-test-guide.html` (gitignored — chỉ sửa phần dữ liệu trên dòng "HẾT PHẦN DỮ LIỆU" và `#chung`)

**Interfaces:**
- Consumes: Task 1–4.
- Produces: không có.

- [ ] **Step 1: Viết test tích hợp (đỏ nếu thiếu tính năng)**

Trong `ReadingScheduleApiTests.cs`, thêm vào cuối class:

```csharp
    private static object HabitBody(
        bool habitEnabled, string? reminderWeekday, string? reminderWeekend, int? goal, string? bedtime = "20:30") => new
    {
        enabled = false,
        bedtimeWeekday = bedtime,
        bedtimeWeekend = bedtime,
        breakEnabled = false,
        breakAfterMinutes = 20,
        breakDurationMinutes = 5,
        breakRemindEyes = true,
        breakRemindWater = true,
        breakRemindMove = true,
        screenLimitEnabled = false,
        screenLimitWeekdayMinutes = 60,
        screenLimitWeekendMinutes = 120,
        habitEnabled,
        readingReminderWeekday = reminderWeekday,
        readingReminderWeekend = reminderWeekend,
        weeklyGoalDays = goal,
        windows = Array.Empty<object>()
    };

    [Fact]
    public async Task Put_habit_settings_round_trip_with_progress_block()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var child = await ApiSeed.ChildAsync(factory, parent.Id);
        var client = factory.ClientFor(parent);

        var suggested = (await client.GetFromJsonAsync<JsonElement>(Url(child.Id))).GetProperty("data");
        Assert.Equal("19:00", suggested.GetProperty("readingReminderWeekday").GetString());
        Assert.Equal(3, suggested.GetProperty("weeklyGoalDays").GetInt32());
        Assert.Equal(JsonValueKind.Null, suggested.GetProperty("habit").ValueKind);

        var put = await client.PutAsJsonAsync(Url(child.Id), HabitBody(true, "19:00", "09:30", 5));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var saved = (await client.GetFromJsonAsync<JsonElement>(Url(child.Id))).GetProperty("data");
        Assert.True(saved.GetProperty("habitEnabled").GetBoolean());
        Assert.Equal("09:30", saved.GetProperty("readingReminderWeekend").GetString());
        Assert.Equal(5, saved.GetProperty("weeklyGoalDays").GetInt32());
        var habit = saved.GetProperty("habit");
        Assert.Equal(0, habit.GetProperty("streakDays").GetInt32());
        Assert.Equal(0, habit.GetProperty("daysReadThisWeek").GetInt32());
        Assert.False(habit.GetProperty("goalMetThisWeek").GetBoolean());
    }

    [Fact]
    public async Task Put_invalid_habit_values_return_400_with_message()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var child = await ApiSeed.ChildAsync(factory, parent.Id);
        var client = factory.ClientFor(parent);

        var afterBedtime = await client.PutAsJsonAsync(Url(child.Id), HabitBody(true, "20:45", null, null));
        var tooEarly = await client.PutAsJsonAsync(Url(child.Id), HabitBody(true, "05:30", null, null));
        var badGoal = await client.PutAsJsonAsync(Url(child.Id), HabitBody(true, null, null, 9));

        Assert.Equal(HttpStatusCode.BadRequest, afterBedtime.StatusCode);
        Assert.Equal("Giờ nhắc đọc phải trước giờ đi ngủ.",
            (await afterBedtime.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
        Assert.Equal("Giờ nhắc đọc phải từ 06:00.",
            (await tooEarly.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
        Assert.Equal("Mục tiêu từ 1 đến 7 ngày mỗi tuần.",
            (await badGoal.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
    }

    [Fact]
    public async Task Me_returns_reminders_and_quiet_periods_when_habit_is_on_and_none_when_off()
    {
        var (_, child, parentClient) = await ChildWithQrAsync("qr-habit");
        Assert.Equal(HttpStatusCode.OK,
            (await parentClient.PutAsJsonAsync(Url(child.Id), HabitBody(true, "19:00", "19:00", 4))).StatusCode);
        var login = await factory.CreateClient().PostAsJsonAsync(EasyLoginUrl, new { secret = "qr-habit" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("accessToken").GetString();
        var childClient = factory.CreateClient();
        childClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var on = (await childClient.GetFromJsonAsync<JsonElement>("/api/v1/ChildAccessCredential/me"))
            .GetProperty("data").GetProperty("habit");
        Assert.True(on.GetProperty("enabled").GetBoolean());
        Assert.Equal(4, on.GetProperty("weeklyGoalDays").GetInt32());
        // Đồng hồ ứng dụng đứng ở 12:00 giờ Việt Nam: 19:00 của cả 7 ngày đều ở tương lai.
        Assert.Equal(7, on.GetProperty("reminders").GetArrayLength());
        Assert.Equal(7, on.GetProperty("quietPeriods").GetArrayLength());
        Assert.Equal("Đến giờ đọc truyện rồi, bé vào đọc nhé!",
            on.GetProperty("reminders")[0].GetProperty("message").GetString());

        Assert.Equal(HttpStatusCode.OK,
            (await parentClient.PutAsJsonAsync(Url(child.Id), HabitBody(false, "19:00", "19:00", 4))).StatusCode);
        var off = (await childClient.GetFromJsonAsync<JsonElement>("/api/v1/ChildAccessCredential/me"))
            .GetProperty("data").GetProperty("habit");
        Assert.False(off.GetProperty("enabled").GetBoolean());
        Assert.Equal(0, off.GetProperty("reminders").GetArrayLength());
        Assert.Equal(0, off.GetProperty("quietPeriods").GetArrayLength());
    }
```

- [ ] **Step 2: Chạy test tích hợp**

Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~ReadingScheduleApiTests"`
Expected: PASS (các test đợt 1 và 3 test mới). Nếu `/me` không có `habit` (null), kiểm tra DI đã đăng ký `IReadingHabitService` chưa; nếu `message` khác câu mong đợi, kiểm `UserFacingMessages.Translate` và báo lại thay vì sửa test.

- [ ] **Step 3: Cập nhật trang hướng dẫn test API**

Mở `docs/api/reading-time-api-test-guide.html` và chỉ sửa phần dữ liệu trước dòng `HẾT PHẦN DỮ LIỆU` (và `#chung` nếu cần). Không sửa phần engine bên dưới.

1. **`BODY` helper:** thêm các trường mặc định `habitEnabled: false, readingReminderWeekday: null, readingReminderWeekend: null, weeklyGoalDays: null` vào object mặc định (cạnh `screenLimitWeekendMinutes`). Thêm hằng `HABIT_BODY = BODY([], { habitEnabled: true, readingReminderWeekday: "19:00", readingReminderWeekend: "09:00", weeklyGoalDays: 3, bedtimeWeekday: "20:30", bedtimeWeekend: "21:00", breakEnabled: false })`.
2. **`SUGGESTED_6_8`:** thêm `habitEnabled: false, readingReminderWeekday: "19:00", readingReminderWeekend: "09:00", weeklyGoalDays: 3, habit: null`.
3. **`#chung`:** thêm một dòng nói rõ ngày "bé có đọc" là ngày bé **hoàn thành ≥ 1 truyện**, tuần tính từ Thứ 2 giờ Việt Nam, và `/me` trả `habit` (`reminders`, `quietPeriods` ở dạng UTC).
4. **Task 1:** thêm vào `desc` một câu về giờ nhắc và mục tiêu tuần. Trong API `PUT`, thêm các test: `ok` lưu `HABIT_BODY` (kết quả mong đợi `habitEnabled = true`, `readingReminderWeekend = "09:00"`, `weeklyGoalDays = 3`); `neg` giờ nhắc `05:30` → 400 `"Giờ nhắc đọc phải từ 06:00."`; `neg` giờ nhắc `20:45` với giờ ngủ `20:30` → 400 `"Giờ nhắc đọc phải trước giờ đi ngủ."`; `neg` giờ nhắc `07:00` khi ngày thường có khung `08:00–09:00` → 400 `"Giờ nhắc đọc phải nằm trong khung giờ được dùng."`; `neg` `weeklyGoalDays = 8` → 400 `"Mục tiêu từ 1 đến 7 ngày mỗi tuần."`; `neg` giờ nhắc `"7pm"` → 400 `"Giờ không hợp lệ, hãy dùng dạng HH:mm."`; `edge` mục tiêu `1` và `7` → 200. Trong API `GET`, thêm `ok`: sau khi lưu, `data.habit` có `streakDays`, `daysReadThisWeek`, `goalMetThisWeek`; chưa lưu thì `habit = null`.
5. **Task 3 mới** `"Task 3 — Thói quen đọc: nhắc giờ đọc, mục tiêu tuần, chuỗi ngày đọc"` (`id: "t3"`), `desc` ghi rõ cách tính ngày có đọc, tuần từ Thứ 2, app của bé tự đặt thông báo cục bộ từ `reminders` và không gửi trong `quietPeriods`; `flow` gồm: PUT `HABIT_BODY` → bé đăng nhập QR → gọi `/me` → SQL hoàn thành một phiên đọc → gọi `/me` lại thấy `daysReadThisWeek` tăng và lần nhắc hôm nay biến mất → tắt thói quen. Gồm các API:
   - `GET /api/v1/ChildAccessCredential/me` (token bé 1): test `ok` bật thói quen (`habit.enabled = true`, `weeklyGoalDays = 3`, `reminders` có tối đa 7 phần tử là các thời điểm UTC, `quietPeriods` có 7 phần tử), `ok` tắt thói quen (`habit.enabled = false`, `reminders = []`, `quietPeriods = []`, `streakDays` vẫn có), `ok` sau khi SQL hoàn thành truyện hôm nay (`daysReadThisWeek` tăng, lần nhắc hôm nay không còn), kèm `detail` và `resp` mẫu theo đúng các trường của `ChildHabitDto`; thêm `neg` không gửi token → 401 và `neg` token User → 403 (body rỗng).
   - `PUT /api/v1/ReadingSchedule/{childProfileId}`: test chuẩn bị (bật thói quen, tắt thói quen).
   - `SQL`: giả lập hoàn thành truyện. Trước khi viết, đọc `Database/Seed/24_reading_sessions.sql` và cột `Status` của bảng `reading_sessions` trong migration để biết `Status` lưu dạng chuỗi hay số; câu lệnh dạng `UPDATE reading_sessions SET "Status" = '<Completed theo đúng kiểu lưu>', "CompletedAt" = NOW() WHERE "Id" = (SELECT MIN("Id") FROM reading_sessions WHERE "ChildProfileId" = 1)`, kèm câu SQL hoàn nguyên và một câu `SELECT` kiểm. Ghi rõ trong `warn` rằng đây là dữ liệu giả lập và phải hoàn nguyên.
   Thêm `ReadingSchedule` vào `SEEDAPI` nếu chưa có khóa phù hợp; đảm bảo `BASE_CONTROLLERS` / `CONTROLLER_ROUTES` vẫn đủ route đã dùng.
6. Chạy `node --check` trên script đã trích (đảm bảo đúng cú pháp JavaScript) và so phần engine bên dưới `HẾT PHẦN DỮ LIỆU` với file mẫu `docs/api/_template-api-test-guide.html` để chắc không đổi.

- [ ] **Step 4: Kiểm trang trong trình duyệt**

Mở `docs/api/reading-time-api-test-guide.html` bằng built-in browser rồi kiểm:
- `mcp__Claude_Browser__read_console_messages` với `onlyErrors: true`: không có lỗi.
- Thanh điều hướng có 3 Task. Gọi `buildRequest(api, test, dataFor(api, test))` (ba tham số) cho một test của Task 1 (lưu `HABIT_BODY`) và một test `/me` của Task 3: request dựng ra đúng tài khoản, URL và body.

- [ ] **Step 5: Build và test toàn bộ**

Run: `dotnet build StoryPlatform.slnx`
Expected: Build succeeded, 0 error, không có cảnh báo mới ở file đã sửa.

Run: `dotnet test tests/StoryPlatform.UnitTests`
Expected: PASS toàn bộ.

Run: `dotnet test tests/StoryPlatform.IntegrationTests`
Expected: PASS toàn bộ (test chỉ chạy được trên Postgres sẽ được bỏ qua như trước).

Run: `dotnet ef migrations has-pending-model-changes --project src/Core/StoryPlatform.Infrastructure/StoryPlatform.Infrastructure.csproj --startup-project src/Core/StoryPlatform.Api/StoryPlatform.Api.csproj`
Expected: `No changes have been made to the model since the last migration.`

- [ ] **Step 6: Xem lại diff**

Run: `git status --short` và `git diff --stat`
Expected: chỉ có các file trong "Bản đồ file" (trang hướng dẫn bị `.gitignore` nên không hiện), cộng file spec và plan chưa track. Không có file tạm, không còn sót thư mục `obj/claude-tmp` do mình tạo.
