# Thống kê Admin có bộ lọc — Kế hoạch triển khai Backend

> **For agentic workers:** Người triển khai là Codex (`codex exec`), mỗi lần một Task, theo `D:\University\Term9\SEP490\CLAUDE.md`. Claude review diff và tự chạy test sau mỗi Task. Steps dùng checkbox (`- [ ]`). Không commit.

**Goal:** Thêm 5 API thống kê cho Administrator (`/api/v1/AdminStatistics/{revenue|users|content|creators|credits}`). Mỗi API nhận khoảng ngày, đơn vị gộp, cờ so sánh kỳ trước và bộ lọc riêng của tab, rồi trả chỉ số tổng, chuỗi số liệu theo thời gian và các bảng phân tách trong một lần gọi.

**Architecture:**
- Feature mới `Application/Features/AdminStatistics/` gồm:
  - `StatBuckets`: hàm thuần chia kỳ, tính kỳ trước, tính % thay đổi;
  - `AdminStatisticsService`: một class `partial`, mỗi tab một file;
  - DTO và query cho từng tab.
- Controller mới `AdminStatisticsController`.
- Tab Nhà sáng tạo dùng lại phần tính toán của `CreatorStatisticsService` qua một method mới `GetAdminActivityAsync`. `GetAdminOverviewAsync` giữ nguyên kết quả.
- Không có migration.

**Tech Stack:** .NET / ASP.NET Core, EF Core (`IGenericRepository<T>.Query()` / `FindAsync`), xUnit, `InMemoryUnitOfWork` (unit), `ApiFactory` (integration).

**Spec:** `docs/superpowers/specs/2026-12-01-admin-statistics-design.md`

## Global Constraints

- **Quyền:** mọi action có `[HasPermission(Permissions.Admin.BusinessReportView)]`.
- **Kỳ:** `from` / `to` dạng `yyyy-MM-dd`, tính trọn ngày UTC, gồm cả ngày `to`. Dùng `ReportPeriod.Resolve`; `to < from` → 400 `"PeriodEnd không được trước PeriodStart."`
- **Giới hạn:**
  - Kỳ dài hơn 731 ngày → 400 `"Khoảng thời gian tối đa là 2 năm."`
  - Quá 120 điểm → 400 `"Khoảng thời gian quá dài để xem theo đơn vị này, hãy chọn tuần hoặc tháng."`
- **Tự chọn đơn vị gộp:** kỳ ≤ 31 ngày → `day`; ≤ 182 ngày → `week`; dài hơn → `month`.
- **Điểm biểu đồ:**
  - Tuần bắt đầu thứ Hai.
  - Điểm đầu và cuối bị cắt theo kỳ.
  - Trả đủ mọi điểm, kể cả điểm 0.
  - `GroupBy` trong phản hồi là chuỗi thường: `"day"`, `"week"` hoặc `"month"`.
- **Kỳ trước:** `prevTo = from − 1 ngày`, `prevFrom = prevTo − (số ngày − 1)`. Chỉ có số tổng, không có chuỗi.
- **% thay đổi:**
  - `ChangePercent = round((Value − Previous) / Previous × 100, 1)`, làm tròn bằng `MidpointRounding.AwayFromZero`.
  - Null khi `Previous = 0` hoặc `Previous = null`.
- **Bộ lọc mảng:** rỗng hoặc không gửi thì coi như không lọc. Id không tồn tại cho ra số 0, không báo lỗi.
- **Không sửa** các API cũ của `BusinessReportController` và kết quả của chúng.
- **Khớp số liệu cũ:** với bộ lọc mặc định, kỳ trọn tháng, `compare=false`, các số trong spec mục 6 phải bằng đúng số của API cũ.
- Không đọc, in hay chép `appsettings.*.json`, `.env` hay connection string.

## Review Focus

1. **Truyện có 2 danh mục.** Truyện được đếm ở cả hai dòng `byCategory`, nhưng chỉ được tính một lần trong `storiesCreated`. Test nằm ở Task 4.
2. **Lọc Creator theo `tiers`.** Bộ lọc không được làm đổi `EstimatedEarningsVnd` của từng Creator, vì quỹ vẫn chia trên mọi Creator. Test nằm ở Task 5.
3. **Kỳ bắt đầu giữa tuần, kéo sang tháng sau** (ví dụ 2026-11-26 → 2026-12-03, `week`). Điểm đầu là 26–29/11, điểm sau là 30/11–03/12. Mỗi giao dịch rơi vào đúng một điểm, tổng các điểm bằng tổng summary. Test nằm ở Task 1 và Task 2.
4. **Bộ lọc `statuses` không có `Paid`.** `revenue = 0` và có cờ `RevenueExcludedByStatusFilter = true`, nhưng `pendingTransactions` vẫn đúng. Test nằm ở Task 2.
5. **Lượt AI đã hoàn trả.** Không tính vào `used`, nhưng được tính vào `refunded` nếu thời điểm hoàn (`RefundedAt`) nằm trong kỳ. Test nằm ở Task 6.

---

### Task 1: Khung chung — chia kỳ, kỳ trước, DTO dùng chung

**Việc này làm gì (nói dễ hiểu):**
Tạo phần nền mà cả 5 tab thống kê dùng chung:
- kiểm tra khoảng ngày admin chọn;
- tự chọn xem theo ngày, tuần hay tháng;
- cắt kỳ thành các điểm trên biểu đồ;
- tính kỳ trước để so sánh và tính % tăng/giảm.

Task này chưa có API nào, chỉ có hàm thuần và kiểu dữ liệu.

**Cần thêm / còn thiếu:**
- Đã có:
  - `ReportPeriod.Resolve` trong `RevenueStatisticsService.cs` (kiểm `to < from`, đổi sang UTC trọn ngày).
  - `BadRequestException`.
- Cần thêm:
  - enum `StatGroupBy`, record `StatWindow`;
  - class tĩnh `StatBuckets`;
  - các DTO chung `StatPeriodDto`, `StatMetricDto`, `StatSeriesPointDto`, `StatBreakdownRowDto`, `AdminStatisticsBaseDto`;
  - query chung `AdminStatisticsQueryDto`.
- Còn thiếu / ngoài phạm vi: service và API của từng tab (Task 2–6).

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/AdminStatistics/StatBuckets.cs`
- Create: `src/Core/StoryPlatform.Application/Features/AdminStatistics/DTOs/AdminStatisticsDtos.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/AdminStatistics/StatBucketsTests.cs`

**Interfaces:**
- Produces (namespace `StoryPlatform.Application.Features.AdminStatistics`):
  ```csharp
  public enum StatGroupBy { Day, Week, Month }
  public sealed record StatWindow(DateTime From, DateTime ToExclusive)
  {
      public DateTime LastDay => ToExclusive.AddDays(-1);
      public int Days => (int)(ToExclusive - From).TotalDays;
      public bool Contains(DateTime at) => at >= From && at < ToExclusive;
  }
  public static class StatBuckets
  {
      public const int MaxDays = 731;
      public const int MaxBuckets = 120;
      public static StatWindow Resolve(DateTime from, DateTime to);                         // ReportPeriod.Resolve + check MaxDays
      public static StatGroupBy ResolveGroupBy(StatWindow window, StatGroupBy? requested);  // auto: <=31 Day, <=182 Week, else Month
      public static IReadOnlyList<StatWindow> Split(StatWindow window, StatGroupBy groupBy); // throws BadRequest if > MaxBuckets
      public static StatWindow Previous(StatWindow window);
      public static decimal? ChangePercent(decimal value, decimal? previous);
      public static StatMetricDto Metric(decimal value, decimal? previous);                 // fills ChangePercent
      public static string ToApiString(StatGroupBy groupBy);                                // "day" | "week" | "month"
  }
  ```
- Produces (namespace `...AdminStatistics.DTOs`):
  ```csharp
  public class StatPeriodDto { public DateTime From { get; set; } public DateTime To { get; set; } }
  public class StatMetricDto { public decimal Value { get; set; } public decimal? Previous { get; set; } public decimal? ChangePercent { get; set; } }
  public class StatSeriesPointDto { public DateTime BucketStart { get; set; } public DateTime BucketEnd { get; set; } public Dictionary<string, decimal> Values { get; set; } = new(); }
  public class StatBreakdownRowDto { public string Key { get; set; } = ""; public string Label { get; set; } = ""; public decimal Value { get; set; } public decimal? Share { get; set; } }
  public abstract class AdminStatisticsBaseDto
  {
      public StatPeriodDto Period { get; set; } = new();
      public StatPeriodDto? PreviousPeriod { get; set; }
      public string GroupBy { get; set; } = "day";
      public Dictionary<string, StatMetricDto> Summary { get; set; } = new();
      public List<StatSeriesPointDto> Series { get; set; } = [];
  }
  public class AdminStatisticsQueryDto
  {
      public DateTime From { get; set; }
      public DateTime To { get; set; }
      public StatGroupBy? GroupBy { get; set; }
      public bool Compare { get; set; }
  }
  ```
  - `BucketEnd` và `StatPeriodDto.To` là **ngày cuối** của điểm, tính cả ngày đó (`LastDay`).
  - `Share` làm tròn 4 chữ số thập phân.

- [ ] **Step 1: Viết test thất bại** trong `StatBucketsTests.cs`.

  ```csharp
  [Fact] Resolve_RejectsRangeLongerThan731Days()
    // Resolve(2026-01-01, 2028-01-02) → BadRequestException "Khoảng thời gian tối đa là 2 năm."
    // Resolve(2026-01-01, 2028-01-01) (731 ngày) → không lỗi
  [Fact] Resolve_RejectsEndBeforeStart()
    // message "PeriodEnd không được trước PeriodStart."
  [Theory] ResolveGroupBy_AutoPicksByLength(days, expected)
    // (1, Day), (31, Day), (32, Week), (182, Week), (183, Month)
  [Fact] ResolveGroupBy_KeepsRequestedValue()
    // requested Month cho kỳ 7 ngày → Month
  [Fact] Split_Week_StartsMondayAndClipsEnds()
    // 2026-11-26..2026-12-03, Week → 2 điểm:
    //   [26/11 → 30/11)  (LastDay 29/11)
    //   [30/11 → 04/12)  (LastDay 03/12)
  [Fact] Split_Month_ClipsToPeriod()
    // 2026-10-15..2026-12-10, Month → [15/10,01/11), [01/11,01/12), [01/12,11/12)
  [Fact] Split_Day_ReturnsEveryDay()
    // 2026-12-01..2026-12-07 → 7 điểm liên tiếp
  [Fact] Split_TooManyBuckets_Throws()
    // 2026-01-01..2026-12-31, Day (365 điểm) → BadRequestException
    //   "Khoảng thời gian quá dài để xem theo đơn vị này, hãy chọn tuần hoặc tháng."
  [Fact] Previous_IsSameLengthImmediatelyBefore()
    // 2026-12-01..2026-12-31 → From 2026-10-31, LastDay 2026-11-30
  [Theory] ChangePercent_Cases(value, previous, expected)
    // (150, 100, 50.0), (75, 100, -25.0), (1, 3, -66.7), (5, 0, null), (5, null, null)
  ```

- [ ] **Step 2: Chạy test, phải thất bại**

  Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~AdminStatistics.StatBucketsTests"`

  Expected: lỗi biên dịch vì `StatBuckets` chưa có.

- [ ] **Step 3: Tạo `AdminStatisticsDtos.cs` (các kiểu dùng chung ở trên) và `StatBuckets.cs`.**
  - Tuần: điểm bắt đầu là thứ Hai ≤ ngày đó (`(7 + (int)day.DayOfWeek − 1) % 7` ngày lùi lại).
  - Tháng: ngày 1 của tháng.
  - Mỗi điểm: `From = max(mốc, window.From)`, `ToExclusive = min(mốc kế tiếp, window.ToExclusive)`.

- [ ] **Step 4: Chạy lại test ở Step 2.** Expected: PASS hết.

---

### Task 2: Tab Doanh thu — `GET /api/v1/AdminStatistics/revenue`

**Việc này làm gì (nói dễ hiểu):**
Admin xem doanh thu theo kỳ đã chọn, lọc được theo gói, loại gói, trạng thái giao dịch và cách xác nhận (tự động hay đánh dấu tay). API trả:
- các con số tổng;
- biểu đồ doanh thu và số giao dịch theo ngày, tuần hoặc tháng;
- bảng phân tách theo gói, loại gói, trạng thái, cách xác nhận;
- danh sách gói để làm ô lọc.

Task này cũng tạo controller và service mà các tab sau sẽ thêm vào.

**Cần thêm / còn thiếu:**
- Đã có:
  - `RevenueStatisticsService` (định nghĩa doanh thu, người mua, người mua lại, quỹ Creator, giao dịch đánh dấu tay qua audit `PaymentMarkedPaidManually`);
  - `IPlanSettingsProvider`;
  - `HasPermission`;
  - snapshot phân quyền.
- Cần thêm:
  - `IAdminStatisticsService`;
  - `AdminStatisticsService` (partial) với `GetRevenueAsync`;
  - `AdminStatisticsController` với action `Revenue`;
  - DTO và query của tab;
  - đăng ký DI;
  - một dòng trong snapshot phân quyền.
- Còn thiếu / ngoài phạm vi:
  - các tab khác (Task 3–6);
  - test HTTP đầy đủ (Task 7).
  - `RevenueStatisticsService` giữ nguyên, không sửa.

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/AdminStatistics/Interfaces/IAdminStatisticsService.cs`
- Create: `src/Core/StoryPlatform.Application/Features/AdminStatistics/Services/AdminStatisticsService.cs` (constructor, các helper chung)
- Create: `src/Core/StoryPlatform.Application/Features/AdminStatistics/Services/AdminStatisticsService.Revenue.cs`
- Create: `src/Core/StoryPlatform.Application/Features/AdminStatistics/DTOs/RevenueStatsTabDtos.cs`
- Create: `src/Core/StoryPlatform.Api/Controllers/AdminStatisticsController.cs`
- Modify: `src/Core/StoryPlatform.Application/DependencyInjection.cs` (đăng ký `IAdminStatisticsService` → `AdminStatisticsService`, scoped, cạnh các service BusinessReports)
- Modify: `tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json`
- Test: `tests/StoryPlatform.UnitTests/Features/AdminStatistics/RevenueStatsTabTests.cs`

**Interfaces:**
- Consumes: Task 1 (`StatBuckets`, `StatWindow`, DTO chung, `AdminStatisticsQueryDto`).
- Produces:
  ```csharp
  public interface IAdminStatisticsService
  {
      Task<RevenueStatsTabDto> GetRevenueAsync(RevenueStatsQuery query, CancellationToken cancellationToken = default);
      // Task 3–6 thêm: GetUsersAsync, GetContentAsync, GetCreatorsAsync, GetCreditsAsync
  }
  public partial class AdminStatisticsService : IAdminStatisticsService
  {
      public AdminStatisticsService(IUnitOfWork unitOfWork, ICreatorStatisticsService creatorStatistics, IPlanSettingsProvider? planSettings = null);
  }
  public enum PaymentConfirmationFilter { All, Auto, Manual }
  public class RevenueStatsQuery : AdminStatisticsQueryDto
  {
      public List<int> PlanIds { get; set; } = [];
      public List<PlanType> PlanTypes { get; set; } = [];
      public List<PaymentStatus> Statuses { get; set; } = [];
      public PaymentConfirmationFilter Confirmation { get; set; } = PaymentConfirmationFilter.All;
  }
  public class StatOptionDto { public int Id { get; set; } public string Name { get; set; } = ""; public string? Type { get; set; } public bool IsActive { get; set; } }
  public class RevenueStatsTabDto : AdminStatisticsBaseDto
  {
      public bool RevenueExcludedByStatusFilter { get; set; }
      public List<StatBreakdownRowDto> ByPlan { get; set; } = [];         // Key = planId, Label = plan name
      public List<StatBreakdownRowDto> ByPlanType { get; set; } = [];     // đủ Reading, Creative, AddOn, CreatorPack + loại khác nếu có
      public List<StatBreakdownRowDto> ByStatus { get; set; } = [];       // Paid, Pending, Expired, MismatchAmount (số giao dịch)
      public List<StatBreakdownRowDto> ByConfirmation { get; set; } = []; // Auto, Manual (doanh thu)
      public List<StatOptionDto> PlanOptions { get; set; } = [];          // mọi SubscriptionPlan, Type = PlanType
  }
  ```
  - Khoá summary: `revenue`, `paidTransactions`, `pendingTransactions`, `expiredTransactions`, `mismatchTransactions`, `averageOrderValue`, `buyingParents`, `repeatBuyingParents`, `manualPaidRevenue`, `creatorFund`.
  - Khoá series: `revenue`, `paidTransactions`.
  - `ByPlan` có `Value` = doanh thu.
  - Quy tắc lọc và định nghĩa đúng như spec mục 5.1.
  - `creatorFund` tính trên doanh thu **đã lọc**.
- Controller:
  - `[HttpGet("revenue")] Task<ActionResult<ApiResponse<RevenueStatsTabDto>>> Revenue([FromQuery] RevenueStatsQuery query, CancellationToken ct)`, trả `HandleResult(result, "Lấy thống kê doanh thu thành công.")`.
  - Route class: `api/v1/AdminStatistics`, kế thừa `BaseApiController`.

- [ ] **Step 1: Viết test thất bại** trong `RevenueStatsTabTests.cs`. Seed dữ liệu theo kiểu `RevenueStatisticsServiceTests` (gói Id 1–4, kỳ 2026-11-01..2026-11-30); tạo SUT bằng `new AdminStatisticsService(store, creatorStatisticsStub)` (stub chỉ để thoả constructor).

  ```csharp
  [Fact] DefaultFilters_MatchLegacyRevenueStatistics()
    // cùng dữ liệu, so với new RevenueStatisticsService(store).GetAsync:
    // revenue, paidTransactions, buyingParents, repeatBuyingParents, creatorFund bằng nhau
  [Fact] PlanTypeFilter_KeepsOnlyThatType()
    // Paid Reading 49000 + Paid Creative 99000; PlanTypes=[Creative] → revenue 99000, paidTransactions 1
  [Fact] ConfirmationManual_CountsOnlyMarkedPaid()
    // 2 Paid, 1 có audit PaymentMarkedPaidManually → Manual: paidTransactions 1; Auto: 1
  [Fact] StatusesWithoutPaid_ZeroRevenueAndFlag()
    // Statuses=[Pending]; 1 Paid + 2 Pending → revenue 0, paidTransactions 0,
    // pendingTransactions 2, RevenueExcludedByStatusFilter true
  [Fact] Series_WeekBuckets_SumEqualsSummary()
    // kỳ 2026-11-26..2026-12-03, GroupBy Week; Paid ngày 27/11 và 01/12
    // → Series[0].Values["revenue"] = giao dịch 27/11, Series[1] = giao dịch 01/12, tổng = Summary["revenue"].Value
  [Fact] Compare_FillsPreviousAndChange()
    // kỳ 2026-11-01..2026-11-30 doanh thu 99000; kỳ trước (2026-10-02..2026-10-31) 49000
    // → Summary["revenue"].Previous 49000, ChangePercent 102.0; PreviousPeriod.From 2026-10-02
  [Fact] ByPlanType_AlwaysListsSellingTypes()
    // không có giao dịch → ByPlanType có đủ 4 key Reading, Creative, AddOn, CreatorPack với Value 0
  [Fact] UnknownPlanId_ReturnsZeros()
    // PlanIds=[999] → revenue 0, không ném lỗi
  [Fact] PlanOptions_ListsAllPlansIncludingInactive()
    // 4 dòng, Id 1 có IsActive false
  [Fact] AverageOrderValue_ZeroWhenNoPaid()
  ```

- [ ] **Step 2: Chạy test, phải thất bại**

  Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~AdminStatistics.RevenueStatsTabTests"`

  Expected: lỗi biên dịch.

- [ ] **Step 3: Tạo interface, DTO, service (`AdminStatisticsService.cs`, `AdminStatisticsService.Revenue.cs`), controller; đăng ký DI.**
  - Mỗi bảng truy vấn **một lần** cho khoảng từ đầu kỳ trước (hoặc đầu kỳ nếu không so sánh) tới cuối kỳ, rồi chia vào kỳ, kỳ trước và các điểm trong bộ nhớ.
  - Người mua lại vẫn cần truy vấn giao dịch Paid tính đến cuối kỳ, như service cũ.
  - Tỷ lệ quỹ lấy từ `IPlanSettingsProvider`; null thì dùng `new PlanSettings()`.

- [ ] **Step 4: Chạy lại test ở Step 2.** Expected: PASS hết.

- [ ] **Step 5: Cập nhật snapshot phân quyền.**

  Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Authorization"`

  Nếu thất bại chỉ vì thiếu route mới: thêm đúng một mục cho `GET api/v1/AdminStatistics/revenue` với quyền `report.business.view`, theo định dạng các mục `BusinessReport` sẵn có. Chạy lại phải PASS. Không sửa mục nào khác.

---

### Task 3: Tab Người dùng — `GET /api/v1/AdminStatistics/users`

**Việc này làm gì (nói dễ hiểu):**
Admin xem số tài khoản phụ huynh: tổng, mới đăng ký, đang hoạt động, bị khoá, số hồ sơ trẻ, số người đã mua gói và tỉ lệ chuyển đổi. Có thể lọc theo trạng thái tài khoản và theo "đã mua / chưa mua". Biểu đồ hiện tài khoản mới và tài khoản hoạt động theo thời gian.

**Cần thêm / còn thiếu:**
- Đã có: `UserAccountStatisticsService` (định nghĩa phụ huynh, "hoạt động" = refresh token cấp trong kỳ, hoặc `LastLoginAt` trong kỳ, hoặc phiên đọc của hồ sơ trẻ).
- Cần thêm: `GetUsersAsync`, DTO và query tab, action `Users`, mục snapshot.
- Còn thiếu / ngoài phạm vi: không thống kê tài khoản Creator hay nhân viên ở tab này.

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/AdminStatistics/Services/AdminStatisticsService.Users.cs`
- Create: `src/Core/StoryPlatform.Application/Features/AdminStatistics/DTOs/UsersStatsTabDtos.cs`
- Modify: `IAdminStatisticsService.cs`, `AdminStatisticsController.cs`, `endpoint-authorization.snapshot.json`
- Test: `tests/StoryPlatform.UnitTests/Features/AdminStatistics/UsersStatsTabTests.cs`

**Interfaces:**
- Consumes: Task 1, Task 2 (constructor, controller).
- Produces:
  ```csharp
  Task<UsersStatsTabDto> GetUsersAsync(UsersStatsQuery query, CancellationToken cancellationToken = default);
  public enum PurchaseFilter { All, Buyer, NonBuyer }
  public class UsersStatsQuery : AdminStatisticsQueryDto
  {
      public List<AccountStatus> AccountStatuses { get; set; } = [];
      public PurchaseFilter Purchase { get; set; } = PurchaseFilter.All;
  }
  public class UsersStatsTabDto : AdminStatisticsBaseDto
  {
      public List<StatBreakdownRowDto> ByStatus { get; set; } = [];   // theo AccountStatus hiện tại
      public List<StatBreakdownRowDto> ByPurchase { get; set; } = []; // Buyer, NonBuyer
  }
  ```
  - Khoá summary: `totalAccounts`, `newAccounts`, `activeAccounts`, `suspendedAccounts`, `childProfiles`, `buyers`, `conversionRate`.
  - Khoá series: `newAccounts`, `activeAccounts`.
  - Buyer: có ít nhất một giao dịch `Paid` với `PaidAt` trước cuối kỳ (`ToExclusive`) của gói có `Audience == PlanAudience.User` (gói không tìm thấy cũng tính là gói phụ huynh, như service cũ).
  - `childProfiles` chỉ đếm hồ sơ trẻ của tài khoản thoả bộ lọc.
  - Action: `[HttpGet("users")]`, message `"Lấy thống kê người dùng thành công."`

- [ ] **Step 1: Viết test thất bại** trong `UsersStatsTabTests.cs`.

  ```csharp
  [Fact] DefaultFilters_MatchLegacyAccountStatistics()
    // so với UserAccountStatisticsService: totalAccounts, newAccounts, activeAccounts, suspendedAccounts, childProfiles bằng nhau
  [Fact] AccountStatusFilter_CountsOnlyThatStatus()
    // 2 Active + 1 Suspended; AccountStatuses=[Suspended] → totalAccounts 1
  [Fact] PurchaseBuyer_RequiresParentPlanPaidBeforePeriodEnd()
    // A: Paid gói Reading trong kỳ; B: Paid sau kỳ; C: chỉ Paid gói CreatorPack
    // → Buyer: buyers 1 (A), totalAccounts 1
  [Fact] ConversionRate_RoundsToOneDecimal()
    // 1 buyer / 3 accounts → 33.3
  [Fact] Series_ActiveCountedPerBucket()
    // kỳ 3 ngày Day; tài khoản X đăng nhập ngày 1 và ngày 3
    // → activeAccounts mỗi ngày [1,0,1]; summary activeAccounts 1
  [Fact] EmptyPeriod_ZeroConversion()
  ```

- [ ] **Step 2: Chạy test, phải thất bại.**

  Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~AdminStatistics.UsersStatsTabTests"`

  Expected: lỗi biên dịch.

- [ ] **Step 3: Viết `GetUsersAsync`, DTO, action.**

- [ ] **Step 4: Chạy lại test ở Step 2.** Expected: PASS.

- [ ] **Step 5: Thêm mục snapshot `GET api/v1/AdminStatistics/users`, rồi chạy test `Authorization`.** Expected: PASS.

---

### Task 4: Tab Nội dung — `GET /api/v1/AdminStatistics/content`

**Việc này làm gì (nói dễ hiểu):**
Admin xem số truyện được tạo, đang chờ duyệt, đã duyệt, bị từ chối, tỉ lệ duyệt và số lượt đọc hoàn thành. Có thể lọc theo nhóm trạng thái, danh mục, nguồn tạo (AI / thủ công) và phạm vi (phụ huynh / Creator). API trả kèm top 10 truyện được đọc nhiều nhất và danh sách danh mục để làm ô lọc.

**Cần thêm / còn thiếu:**
- Đã có:
  - các bảng `Story`, `StoryCategory`, `ContentCategory`, `ReadingSession`;
  - định nghĩa "đã duyệt" (`ApprovedOrPastStatuses`) trong `BusinessReportService`.
- Cần thêm: `GetContentAsync`, DTO và query, action `Content`, mục snapshot.
- Còn thiếu / ngoài phạm vi:
  - Chưa có API thống kê nội dung nào trước đây.
  - Không đổi số `StoriesGenerated` của báo cáo đã lưu (báo cáo đó chỉ đếm truyện AI).

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/AdminStatistics/Services/AdminStatisticsService.Content.cs`
- Create: `src/Core/StoryPlatform.Application/Features/AdminStatistics/DTOs/ContentStatsTabDtos.cs`
- Modify: `IAdminStatisticsService.cs`, `AdminStatisticsController.cs`, `endpoint-authorization.snapshot.json`
- Test: `tests/StoryPlatform.UnitTests/Features/AdminStatistics/ContentStatsTabTests.cs`

**Interfaces:**
- Consumes: Task 1, Task 2.
- Produces:
  ```csharp
  Task<ContentStatsTabDto> GetContentAsync(ContentStatsQuery query, CancellationToken cancellationToken = default);
  public enum StoryStatusGroup { Draft, InReview, Approved, Rejected }
  public class ContentStatsQuery : AdminStatisticsQueryDto
  {
      public List<StoryStatusGroup> StoryStatuses { get; set; } = [];
      public List<int> CategoryIds { get; set; } = [];
      public List<StorySource> Sources { get; set; } = [];
      public List<StoryScope> Scopes { get; set; } = [];
  }
  public class TopStoryDto { public int StoryId { get; set; } public string Title { get; set; } = ""; public string Source { get; set; } = ""; public string Scope { get; set; } = ""; public int CompletedReadings { get; set; } }
  public class ContentStatsTabDto : AdminStatisticsBaseDto
  {
      public List<StatBreakdownRowDto> ByCategory { get; set; } = [];     // Label = DisplayName; Share = Value / storiesCreated
      public List<StatBreakdownRowDto> BySource { get; set; } = [];
      public List<StatBreakdownRowDto> ByScope { get; set; } = [];
      public List<StatBreakdownRowDto> ByStatusGroup { get; set; } = [];  // Draft, InReview, Approved, Rejected
      public List<TopStoryDto> TopStories { get; set; } = [];             // tối đa 10, CompletedReadings giảm dần, rồi StoryId tăng
      public List<StatOptionDto> CategoryOptions { get; set; } = [];      // mọi ContentCategory; Name = DisplayName, Type = Group
  }
  ```
  - Nhóm trạng thái:

    | Nhóm | Trạng thái gốc |
    |---|---|
    | `Draft` | `Draft` |
    | `InReview` | `OutlineReview`, `ContentReview`, `MediaReview` |
    | `Approved` | `Approved`, `MediaProcessing`, `Ready` |
    | `Rejected` | `Rejected` |

  - Khoá summary: `storiesCreated`, `storiesInReview`, `storiesApproved`, `storiesRejected`, `approvalRate`, `readingSessionsCompleted`.
  - Khoá series: `storiesCreated`, `storiesApproved`, `readingSessionsCompleted`.
  - `approvalRate = approved / (approved + rejected) × 100`, 1 chữ số thập phân, 0 khi mẫu số bằng 0.
  - Lượt đọc chịu bộ lọc `CategoryIds`, `Sources`, `Scopes` của truyện, **không** chịu `StoryStatuses`.
  - Action: `[HttpGet("content")]`, message `"Lấy thống kê nội dung thành công."`

- [ ] **Step 1: Viết test thất bại** trong `ContentStatsTabTests.cs`.

  ```csharp
  [Fact] SourceAi_MatchesLegacyBusinessReportCounts()
    // Sources=[Ai] → storiesCreated, storiesApproved, storiesRejected bằng StoriesGenerated/Approved/Rejected
    // mà BusinessReportService tính cho cùng kỳ (so với công thức, hoặc gọi GenerateAsync nếu test dựng được)
  [Fact] DefaultFilters_IncludeManualStories()
    // 2 Ai + 1 Manual → storiesCreated 3
  [Fact] StoryInTwoCategories_CountedOncePerCategoryOnceInTotal()
    // 1 truyện, 2 danh mục → storiesCreated 1; ByCategory có 2 dòng Value 1, Share 1.0
  [Fact] StatusGroupFilter_InReviewIncludesAllReviewStatuses()
    // OutlineReview, ContentReview, MediaReview, Ready → StoryStatuses=[InReview]: storiesCreated 3
  [Fact] ReadingSessions_IgnoreStatusFilterButFollowCategory()
    // phiên hoàn thành trên truyện Ready; StoryStatuses=[Rejected] → readingSessionsCompleted vẫn đếm;
    // CategoryIds=[danh mục khác] → 0
  [Fact] TopStories_MaxTenOrderedByReads()
    // 12 truyện có lượt đọc khác nhau → 10 dòng, dòng đầu có nhiều lượt nhất
  [Fact] ApprovalRate_ZeroWhenNoDecisions()
  [Fact] CategoryOptions_IncludeInactive()
  ```

- [ ] **Step 2: Chạy test, phải thất bại.**

  Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~AdminStatistics.ContentStatsTabTests"`

  Expected: lỗi biên dịch.

- [ ] **Step 3: Viết `GetContentAsync`, DTO, action.**

- [ ] **Step 4: Chạy lại test ở Step 2.** Expected: PASS.

- [ ] **Step 5: Thêm mục snapshot `GET api/v1/AdminStatistics/content`, rồi chạy test `Authorization`.** Expected: PASS.

---

### Task 5: Tab Nhà sáng tạo — `GET /api/v1/AdminStatistics/creators`

**Việc này làm gì (nói dễ hiểu):**
Admin xem số liệu Creator theo kỳ và bảng từng Creator. Có thể lọc theo cấp và trạng thái, tìm theo tên, sắp xếp theo lượt đọc hợp lệ, thu nhập, lượt xem… và phân trang. Thu nhập dự kiến vẫn chia quỹ trên tất cả Creator như trước, nên bộ lọc chỉ thay đổi những gì hiện ra, không thay đổi số tiền của ai.

**Cần thêm / còn thiếu:**
- Đã có: `CreatorStatisticsService.GetAdminOverviewAsync` (tính từng Creator: truyện tạo, đang công khai, lượt xem, yêu thích, lượt đọc hợp lệ, thu nhập dự kiến), `AdminCreatorStatisticsRowDto`, `PagedResult<T>`.
- Cần thêm:
  - method `GetAdminActivityAsync` trả kết quả overview kèm danh sách sự kiện có thời điểm (tạo truyện, lượt xem, lượt đọc hợp lệ) để vẽ biểu đồ.
  - `GetAdminOverviewAsync` gọi lại method mới và trả `.Overview`, kết quả không đổi.
  - `GetCreatorsAsync`, DTO và query, action `Creators`, mục snapshot.
- Còn thiếu / ngoài phạm vi:
  - Không có biểu đồ thu nhập theo thời gian, vì quỹ chỉ chia theo cả kỳ.
  - Không đổi các API thống kê của chính Creator.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Interfaces/ICreatorStatisticsService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs` (khoảng dòng 306–379)
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorStatistics/DTOs/CreatorStatisticsDtos.cs` (thêm record sự kiện)
- Create: `src/Core/StoryPlatform.Application/Features/AdminStatistics/Services/AdminStatisticsService.Creators.cs`
- Create: `src/Core/StoryPlatform.Application/Features/AdminStatistics/DTOs/CreatorsStatsTabDtos.cs`
- Modify: `IAdminStatisticsService.cs`, `AdminStatisticsController.cs`, `endpoint-authorization.snapshot.json`
- Test: `tests/StoryPlatform.UnitTests/Features/AdminStatistics/CreatorsStatsTabTests.cs`

**Interfaces:**
- Consumes: Task 1, Task 2.
- Produces:
  ```csharp
  // CreatorStatisticsDtos.cs
  public enum CreatorActivityKind { StoryCreated, View, ValidRead }
  public sealed record CreatorActivityEvent(int CreatorUserId, CreatorActivityKind Kind, DateTime At);
  public sealed record AdminCreatorActivity(AdminCreatorStatisticsDto Overview, IReadOnlyList<CreatorActivityEvent> Events);
  // ICreatorStatisticsService
  Task<AdminCreatorActivity> GetAdminActivityAsync(DateTime periodStart, DateTime periodEnd, CancellationToken cancellationToken = default);
  // At: StoryCreated = Story.CreatedAt; View = ReadingSession.StartedAt; ValidRead = ValidRead.CompletedAt (chỉ sự kiện trong kỳ)

  // AdminStatistics
  Task<CreatorsStatsTabDto> GetCreatorsAsync(CreatorsStatsQuery query, CancellationToken cancellationToken = default);
  public enum CreatorSortBy { ValidReads, EstimatedEarnings, Views, StoriesCreated, Favorites }
  public enum SortDirection { Desc, Asc }
  public class CreatorsStatsQuery : AdminStatisticsQueryDto
  {
      public List<CreatorTier> Tiers { get; set; } = [];
      public List<AccountStatus> Statuses { get; set; } = [];
      public string? Search { get; set; }
      public CreatorSortBy SortBy { get; set; } = CreatorSortBy.ValidReads;
      public SortDirection SortDir { get; set; } = SortDirection.Desc;
      public int PageIndex { get; set; } = 1;
      public int PageSize { get; set; } = 20;   // kẹp vào 1..100; PageIndex < 1 → 1
  }
  public class CreatorsStatsTabDto : AdminStatisticsBaseDto
  {
      public PagedResult<AdminCreatorStatisticsRowDto> Creators { get; set; } = new();
      public List<StatBreakdownRowDto> ByTier { get; set; } = [];
  }
  ```
  - Khoá summary: `totalCreators`, `activeCreators`, `partnerCreators`, `creatorsWithActivity`, `storiesCreated`, `publishedStories`, `views`, `favorites`, `validReads`, `estimatedEarnings`, `creatorFund`.
  - `activeCreators` và `favorites` luôn có `Previous = null`.
  - `creatorFund` là quỹ của cả kỳ, không lọc.
  - Khoá series: `storiesCreated`, `validReads`, `views`.
  - Summary và series tính trên các Creator thoả `Tiers` và `Statuses`. `Search` và phân trang chỉ áp cho bảng.
  - Sắp xếp phụ: `CreatorUserId` tăng dần, để thứ tự ổn định.
  - `Search` không phân biệt hoa thường, tìm trong `Username` hoặc `FullName`.
  - Khi `compare=true`: gọi `GetAdminActivityAsync` thêm một lần cho kỳ trước.
  - Action: `[HttpGet("creators")]`, message `"Lấy thống kê nhà sáng tạo thành công."`

- [ ] **Step 1: Viết test thất bại** trong `CreatorsStatsTabTests.cs`. Dựng `CreatorStatisticsService` thật trên `InMemoryUnitOfWork`, cùng cách `CreatorStatisticsServiceTests` đang dựng.

  ```csharp
  [Fact] DefaultFilters_SummaryMatchesAdminOverview()
    // mọi khoá summary bằng trường tương ứng của GetAdminOverviewAsync cùng kỳ
  [Fact] AdminOverview_UnchangedAfterRefactor()
    // GetAdminOverviewAsync trả đúng như trước (chạy lại CreatorStatisticsServiceTests hiện có cũng phải PASS)
  [Fact] TierFilter_DoesNotChangeIndividualEarnings()
    // Partner P và Creator C cùng có lượt đọc hợp lệ; Tiers=[Partner]
    // → bảng chỉ có P, EstimatedEarningsVnd của P bằng giá trị khi không lọc
  [Fact] Search_FiltersTableOnly()
    // Search="ECH" khớp username "ech_con" (không phân biệt hoa thường; bỏ dấu tiếng Việt là ngoài phạm vi)
    // → Creators.TotalCount 1, Summary["totalCreators"] vẫn bằng tổng
  [Fact] SortAndPaging()
    // 3 Creator, SortBy Views Asc, PageSize 2, PageIndex 2 → 1 dòng là Creator nhiều lượt xem nhất; TotalCount 3
  [Fact] PageBeyondLast_EmptyItemsWithTotal()
  [Fact] Series_ValidReadsPerBucket()
    // lượt đọc hợp lệ ngày 2 và ngày 5 của kỳ 7 ngày → Values["validReads"] ở đúng 2 điểm đó
  [Fact] Compare_SnapshotMetricsHaveNoPrevious()
    // compare=true → Summary["favorites"].Previous null, Summary["views"].Previous không null
  ```

- [ ] **Step 2: Chạy test, phải thất bại.**

  Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~AdminStatistics.CreatorsStatsTabTests"`

  Expected: lỗi biên dịch.

- [ ] **Step 3: Tách phần thân `GetAdminOverviewAsync` sang `GetAdminActivityAsync`** (giữ nguyên công thức; ghi thêm sự kiện) và cho `GetAdminOverviewAsync` trả `.Overview`.
- [ ] **Step 4: Viết `GetCreatorsAsync`, DTO, action.**

- [ ] **Step 5: Chạy test.**

  Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~AdminStatistics.CreatorsStatsTabTests|FullyQualifiedName~CreatorStatistics|FullyQualifiedName~BusinessReports"`

  Expected: PASS hết. Test cũ của `CreatorStatistics` và `BusinessReports` không được sửa kỳ vọng.

- [ ] **Step 6: Thêm mục snapshot `GET api/v1/AdminStatistics/creators`, rồi chạy test `Authorization`.** Expected: PASS.

---

### Task 6: Tab Lượt AI — `GET /api/v1/AdminStatistics/credits`

**Việc này làm gì (nói dễ hiểu):**
Admin xem số lượt AI đã cấp, đã dùng và đã hoàn trả trong kỳ, cùng tỉ lệ sử dụng. Có thể lọc theo nguồn cấp (dùng thử, chu kỳ gói, gói bổ sung, sự kiện…). Biểu đồ hiện lượt cấp và lượt dùng theo thời gian.

**Cần thêm / còn thiếu:**
- Đã có: `CreditLot`, `CreditUsage` (`LotId`, `Reason`, `RefundedAt`), và cách đếm lượt cấp, lượt dùng trong `RevenueStatisticsService`.
- Cần thêm: `GetCreditsAsync`, DTO và query, action `Credits`, mục snapshot.
- Còn thiếu / ngoài phạm vi: lượt gửi duyệt của Creator (đơn vị khác) không tính.

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/AdminStatistics/Services/AdminStatisticsService.Credits.cs`
- Create: `src/Core/StoryPlatform.Application/Features/AdminStatistics/DTOs/CreditsStatsTabDtos.cs`
- Modify: `IAdminStatisticsService.cs`, `AdminStatisticsController.cs`, `endpoint-authorization.snapshot.json`
- Test: `tests/StoryPlatform.UnitTests/Features/AdminStatistics/CreditsStatsTabTests.cs`

**Interfaces:**
- Consumes: Task 1, Task 2.
- Produces:
  ```csharp
  Task<CreditsStatsTabDto> GetCreditsAsync(CreditsStatsQuery query, CancellationToken cancellationToken = default);
  public class CreditsStatsQuery : AdminStatisticsQueryDto { public List<CreditSource> Sources { get; set; } = []; }
  public class CreditsStatsTabDto : AdminStatisticsBaseDto
  {
      public List<StatBreakdownRowDto> GrantedBySource { get; set; } = [];  // Key = Label = tên enum
      public List<StatBreakdownRowDto> UsedBySource { get; set; } = [];
  }
  ```
  - Lượt cấp: `CreditLot` có `CreditType == AI`, theo `CreatedAt`.
  - Lượt dùng: `CreditUsage` có `Reason != PublicSubmission`, `RefundedAt == null`, theo `CreatedAt`, và lot của nó (`LotId`) có `CreditType == AI`.
  - Lượt hoàn trả: `CreditUsage` có `Reason != PublicSubmission` và `RefundedAt` nằm trong kỳ.
  - `Sources` lọc theo `CreditLot.Source`; với lượt dùng và lượt hoàn trả thì lọc theo source của lot.
  - Khoá summary: `granted`, `used`, `refunded`, `usageRate`. `usageRate` được để `Value = 0` và `ChangePercent = null` khi granted = 0. Frontend dựa vào `granted = 0` để hiện "—".
  - Khoá series: `granted`, `used`.
  - Action: `[HttpGet("credits")]`, message `"Lấy thống kê lượt AI thành công."`

- [ ] **Step 1: Viết test thất bại** trong `CreditsStatsTabTests.cs`.

  ```csharp
  [Fact] DefaultFilters_MatchLegacyCreditCounts()
    // granted, used bằng CreditsGranted, CreditsUsed của RevenueStatisticsService cùng kỳ
  [Fact] RefundedUsage_NotUsedButRefunded()
    // usage 2 lượt, RefundedAt trong kỳ → used 0, refunded 2
  [Fact] SourceFilter_AppliesToUsageViaLot()
    // lot Trial 3 lượt dùng 1; lot AddOn 2 lượt dùng 2; Sources=[AddOn] → granted 2, used 2
  [Fact] PublicSubmissionUsage_Ignored()
  [Fact] UsageRate_OneDecimal()
    // granted 3, used 1 → 33.3
  ```

- [ ] **Step 2: Chạy test, phải thất bại.**

  Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~AdminStatistics.CreditsStatsTabTests"`

  Expected: lỗi biên dịch.

- [ ] **Step 3: Viết `GetCreditsAsync`, DTO, action.**

- [ ] **Step 4: Chạy lại test ở Step 2.** Expected: PASS.

- [ ] **Step 5: Thêm mục snapshot `GET api/v1/AdminStatistics/credits`, rồi chạy test `Authorization`.** Expected: PASS.

---

### Task 7: Kiểm tra qua HTTP thật và tài liệu luồng

**Việc này làm gì (nói dễ hiểu):**
Chạy cả 5 API qua HTTP thật để chắc rằng:
- Administrator gọi được;
- Moderator, Creator, phụ huynh và người chưa đăng nhập bị chặn;
- tham số sai trả đúng thông báo lỗi;
- tham số dạng mảng (`planIds=1&planIds=2`) được đọc đúng.

Sau đó ghi 5 API mới vào tài liệu luồng của Administrator.

**Cần thêm / còn thiếu:**
- Đã có: `ApiFactory`, `AddUserAsync`, `WithDbAsync`, mẫu `CreatorStatisticsApiTests`.
- Cần thêm: `AdminStatisticsApiTests`, một mục trong `docs/API_FRONTEND_ACTOR_FLOWS.md`.
- Còn thiếu / ngoài phạm vi: file HTML hướng dẫn test API do Claude viết sau khi review xong.

**Files:**
- Create: `tests/StoryPlatform.IntegrationTests/Api/AdminStatisticsApiTests.cs`
- Modify: `docs/API_FRONTEND_ACTOR_FLOWS.md` (luồng Administrator)

**Interfaces:**
- Consumes: 5 route từ Task 2–6.

- [ ] **Step 1: Viết test** trong `AdminStatisticsApiTests.cs`.

  ```csharp
  [Theory] Admin_CanCallEveryTab(route)   // revenue, users, content, creators, credits; ?from=2026-11-01&to=2026-11-30 → 200, data.groupBy "day"
  [Theory] NonAdmin_IsDenied(role)        // Moderator, ContentCreator, User → 403
  [Fact]   Anonymous_IsUnauthorized()     // 401
  [Fact]   EndBeforeStart_Returns400WithMessage()      // "PeriodEnd không được trước PeriodStart."
  [Fact]   DayBucketsForOneYear_Returns400WithMessage() // groupBy=day, 2026-01-01..2026-12-31
  [Fact]   RepeatedArrayParams_AreBound()
    // seed 2 giao dịch Paid khác gói; revenue?planIds=A&planIds=B → paidTransactions 2; chỉ planIds=A → 1
  [Fact]   Compare_ReturnsPreviousPeriod()  // compare=true → data.previousPeriod khác null
  ```

  Admin tạo bằng role có quyền `report.business.view` theo cách các test admin khác đang làm.

- [ ] **Step 2: Chạy test.**

  Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~AdminStatisticsApiTests"`

  Expected: PASS. Nếu có test fail do lỗi ở Task 2–6, dừng lại và báo, không sửa ngoài phạm vi.

- [ ] **Step 3: Cập nhật `docs/API_FRONTEND_ACTOR_FLOWS.md`.** Ở luồng Administrator, thêm 5 API: method, route, tham số chung, bộ lọc riêng, ghi chú "mỗi tab gọi một lần".

- [ ] **Step 4: Chạy build và toàn bộ test.**

  Run: `dotnet build` rồi `dotnet test`

  Expected: build không lỗi; mọi test PASS.
