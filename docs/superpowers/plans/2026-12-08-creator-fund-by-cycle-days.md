# Quỹ nhà sáng tạo chia theo ngày dùng gói — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking. Trong SEP490, code do Codex viết theo `D:\University\Term9\SEP490\CLAUDE.md`; Claude review.

**Goal:** Quỹ nhà sáng tạo của mỗi kỳ = phần trích quỹ của các gói phụ huynh, chia đều theo thời gian chu kỳ gói rơi vào kỳ, không còn theo ngày trả tiền.

**Architecture:**
- Chỉ đổi cách tính `CreatorFundVnd` trong `RevenueStatisticsService`. Thống kê creator, thống kê admin và chốt kỳ đều đọc số này nên tự khớp.
- `CreatorEarningPeriod` có thêm `FundBasis`. Giao dịch trả trong một kỳ đã chốt theo cách cũ giữ trọn ở ngày trả, nên không bị chia hai lần.

**Tech Stack:** .NET 10, EF Core (PostgreSQL), xUnit với `InMemoryUnitOfWork`; Next.js / Vitest ở FE.

**Spec:** `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-08-creator-fund-by-cycle-days-design.md`

## Global Constraints

- Không đổi route, request hay response của API nào.
- Doanh thu, số giao dịch, người mua và lượt AI vẫn tính theo `PaidAt`. Chỉ `CreatorFundVnd` đổi.
- Chỉ giao dịch `Paid` của `PlanType.Reading` / `PlanType.Creative` vào quỹ. Tỷ lệ lấy từ `PlanSettings` hiện tại.
- Phần rơi vào kỳ = `phần quỹ × thời gian trùng ÷ độ dài chu kỳ`, tính bằng ticks và `decimal`. Cộng mọi giao dịch rồi **làm tròn xuống một lần**.
- Không mở lại và không sửa số của kỳ đã chốt hay báo cáo đã lưu.
- Enum `CreatorFundBasis { PaidAt = 1, CycleDays = 2 }`, lưu dạng string giống `CreatorBalanceEntry.Type` (`HasConversion<string>()`).
- Không commit, push, tạo branch hay worktree. Không đọc `appsettings.*.json`, `.env` hay connection string.

## Review Focus

1. **Giao dịch có dòng gói `Scheduled` nằm hoàn toàn sau kỳ:** không được đóng góp gì cho kỳ trả tiền. Test 5 của Task 2 khóa điều này.
2. **Kỳ hỏi giữa chừng một kỳ đã chốt `PaidAt`** (ví dụ thống kê 15/11–20/11 khi tháng 11 đã chốt cũ): giao dịch trả 17/11 phải nằm trọn ở 17/11. Thêm test `CreatorFund_SubRangeOfClosedPaidAtPeriod_KeepsPaymentOnPaidAtDay` vào Task 2:
   - Kỳ 15/11–20/11 → **14.700**.
   - Kỳ 21/11–30/11 → **0**.
3. **Kỳ một ngày** (`GetAsync(day, day)`) với chu kỳ đi qua ngày đó: nhận đúng 1/độ dài chu kỳ. Thêm test `CreatorFund_SingleDayPeriod_GetsOneDayOfTheCycle`: Gói Đọc 01/11–01/12 (30 ngày), kỳ 10/11–10/11 → **490**.
4. **Hai dòng gói cùng `PaymentId`:** chỉ dùng dòng có `Id` nhỏ nhất, không cộng hai lần. Thêm test `CreatorFund_DuplicateSubscriptionRows_CountsPaymentOnce`: hai dòng 01/11–01/12 cùng một giao dịch, kỳ tháng 11 → **14.700**.
5. **Migration trên dữ liệu đang có:** các kỳ đã chốt phải nhận `PaidAt`, kỳ mới phải là `CycleDays`. Task 1 kiểm bằng cách đọc file migration và test chốt kỳ.

---

### Task 1: Đánh dấu cách tính quỹ trên kỳ đã chốt

**Việc này làm gì (nói dễ hiểu):**
Mỗi kỳ chia tiền đã chốt sẽ ghi lại quỹ của kỳ đó được tính theo cách nào: cách cũ (tiền về ngày nào tính ngày đó) hay cách mới (chia theo ngày dùng gói). Các kỳ đã chốt từ trước được đánh dấu là cách cũ, kỳ chốt từ nay là cách mới. Nhờ vậy, khi chuyển sang cách mới, hệ thống biết khoản tiền nào đã được chia hết, để không chia lại lần nữa.

**Cần thêm / còn thiếu:**
- Đã có: bảng `creator_earning_periods`, `CreatorPayoutService.ClosePeriodAsync`, seed `74_creator_earning_periods.sql`.
- Cần thêm:
  - Enum `CreatorFundBasis` và cột `FundBasis`, lưu dạng string.
  - Migration gán `PaidAt` cho các dòng cũ.
  - Lúc chốt kỳ ghi `CycleDays`.
  - Cập nhật seed và dbml.
- Còn thiếu / ngoài phạm vi: cách tính quỹ dùng `FundBasis` thuộc Task 2.

**Files:**
- Create: `src/Core/StoryPlatform.Domain/Enums/CreatorFundBasis.cs`
- Modify: `src/Core/StoryPlatform.Domain/Entities/CreatorEarningPeriod.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/CreatorEarningPeriodConfiguration.cs`
- Create (generated): `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AddFundBasisToCreatorEarningPeriods.cs` (+ `.Designer.cs`, cập nhật `ApplicationDbContextModelSnapshot.cs`)
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorPayouts/Services/CreatorPayoutService.cs` (khối `new CreatorEarningPeriod { ... }` ở khoảng dòng 509)
- Modify: `Database/Seed/74_creator_earning_periods.sql`
- Modify: `Database/ai_storytelling_platform.dbml` (bảng `creator_earning_periods`, khoảng dòng 1009)
- Test: `tests/StoryPlatform.UnitTests/Features/CreatorPayouts/CreatorPayoutServiceTests.cs`

**Interfaces:**
- Produces:
  - `enum CreatorFundBasis { PaidAt = 1, CycleDays = 2 }` (namespace `StoryPlatform.Domain.Enums`).
  - `CreatorEarningPeriod.FundBasis` (`CreatorFundBasis`, mặc định `CycleDays` ở property initializer).

- [ ] **Step 1: Viết test fail**

Trong `CreatorPayoutServiceTests.cs`, dùng các helper sẵn có (`SetupEarnings`, `Day`, `SeedCreator`), viết test `CloseNow_RecordsCycleDaysFundBasis`. Gọi `CloseNowAsync` như test `CloseNow_NothingClosedYet_StartsFromDay1OfPreviousMonth`, rồi khẳng định:
```csharp
var period = _store.Items<CreatorEarningPeriod>().Single();
Assert.Equal(CreatorFundBasis.CycleDays, period.FundBasis);
```

- [ ] **Step 2: Chạy test, xác nhận fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorPayoutServiceTests.CloseNow_RecordsCycleDaysFundBasis"`
Expected: build fail vì chưa có `CreatorFundBasis` / `FundBasis`.

- [ ] **Step 3: Thêm enum và property**
  - Enum có comment tiếng Việt:
    - `PaidAt`: quỹ tính theo ngày tiền về, dùng cho các kỳ chốt trước 2026-12-08.
    - `CycleDays`: quỹ chia theo thời gian chu kỳ gói.
  - Property trong entity có `<summary>` tiếng Việt.
  - Trong `ClosePeriodAsync` gán tường minh `FundBasis = CreatorFundBasis.CycleDays`.

- [ ] **Step 4: Cấu hình EF**
  - `builder.Property(x => x.FundBasis).HasConversion<string>().HasMaxLength(20).IsRequired();`
  - Không đặt `HasDefaultValue` trong model.

- [ ] **Step 5: Tạo migration**

Run: `dotnet ef migrations add AddFundBasisToCreatorEarningPeriods --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api`

Sửa `Up` để `AddColumn` có `defaultValue: "PaidAt"` (các dòng đã chốt nhận `PaidAt`). `Down` xóa cột.

Kiểm: `dotnet ef migrations has-pending-model-changes --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api`. Expected: không có thay đổi chờ.

- [ ] **Step 6: Seed và dbml**
  - `74_creator_earning_periods.sql`: thêm cột `"FundBasis"` với giá trị `'PaidAt'` cho kỳ mẫu.
  - dbml: thêm `FundBasis varchar(20) [not null]` theo thứ tự chữ cái như các cột khác.

- [ ] **Step 7: Chạy test, xác nhận pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorPayoutServiceTests"`
Expected: PASS toàn bộ.

---

### Task 2: Tính quỹ theo thời gian chu kỳ gói

**Việc này làm gì (nói dễ hiểu):**
Đổi cách tính quỹ nhà sáng tạo. Tiền mỗi gói phụ huynh không còn dồn hết vào ngày trả tiền nữa. Nó được chia đều cho những ngày gói còn hạn, và mỗi kỳ chỉ nhận phần của những ngày nằm trong kỳ. Nhờ vậy, kỳ nào có gia đình đang dùng gói thì kỳ đó có quỹ để chia cho lượt đọc, kể cả khi trong kỳ chưa ai trả tiền mới. Đây là lỗi đã gặp ở kỳ 01/12–08/12. Màn admin, màn creator và lần chốt kỳ tự dùng con số mới.

**Cần thêm / còn thiếu:**
- Đã có: `RevenueStatisticsService.GetAsync` tính `CreatorFundVnd`; `UserSubscription` có `PaymentId`, `StartAt`, `EndAt`; `CreatorEarningPeriod.FundBasis` (Task 1).
- Cần thêm:
  - Lấy chu kỳ của từng giao dịch theo spec §4.3.
  - Chia theo thời gian trùng (§4.4).
  - Giữ trọn ở `PaidAt` cho giao dịch thuộc kỳ đã chốt `PaidAt` (§4.5).
  - Sửa comment và `<summary>` mô tả quỹ.
  - Cập nhật các test cũ khẳng định quỹ theo ngày trả.
- Còn thiếu / ngoài phạm vi:
  - Câu giải thích trên FE thuộc Task 3.
  - Tài liệu thuộc Task 4.
  - "Quỹ chờ phân bổ": không làm (spec §2).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/BusinessReports/Services/RevenueStatisticsService.cs` (dòng 13, 133–135, cùng phần đọc dữ liệu)
- Modify: `src/Core/StoryPlatform.Application/Features/BusinessReports/DTOs/BusinessReportDtos.cs:64`
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorStatistics/DTOs/CreatorStatisticsDtos.cs:49`
- Test: `tests/StoryPlatform.UnitTests/Features/BusinessReports/RevenueStatisticsServiceTests.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`
- Có thể phải cập nhật test cũ (chỉ phần về quỹ):
  - `AdminStatistics/CreatorsStatsTabTests.cs`
  - `AdminStatistics/RevenueStatsTabTests.cs`
  - `BusinessReports/BusinessReportRevenueSnapshotTests.cs`
  - `IntegrationTests/Api/CreatorStatisticsApiTests.cs`
  - `IntegrationTests/Postgres/SubscriptionPostgresTests.cs`

**Interfaces:**
- Consumes: `CreatorFundBasis`, `CreatorEarningPeriod.FundBasis` (Task 1).
- Produces: `RevenueStatisticsDto.CreatorFundVnd` mang nghĩa mới. Chữ ký `GetAsync(DateTime periodStart, DateTime periodEnd, CancellationToken)` không đổi.

- [ ] **Step 1: Viết test mới (fail)**

Trong `RevenueStatisticsServiceTests.cs`:
- Thêm helper:
  - `Cycle(PaymentTransaction payment, DateTime startAt, DateTime endAt, SubscriptionStatus status = SubscriptionStatus.Active)`: seed `UserSubscription` có `UserId = payment.PayerUserId`, `PlanId = payment.PlanId`, `PaymentId = payment.Id`.
  - `ClosedPeriod(DateTime start, DateTime end, CreatorFundBasis basis)`.
  - `Utc(int y, int m, int d)`.
- Kỳ gọi bằng `_sut.GetAsync(start, end)` với ngày cuối tính cả ngày.

| Test | Dữ liệu | Kỳ → `CreatorFundVnd` mong đợi |
|---|---|---|
| `CreatorFund_CycleInsidePeriod_CountsWholeShare` | Gói Đọc trả 01/11, chu kỳ 01/11–01/12 | 01/11–30/11 → 14700 |
| `CreatorFund_CycleSpanningTwoPeriods_SplitsByTime` | Gói Đọc trả 25/11, chu kỳ 25/11–25/12 | 01/11–30/11 → 2940; 01/12–31/12 → 11760; `TotalRevenueVnd` lần lượt 49000 và 0 |
| `CreatorFund_SumsExactSharesAndRoundsDownOnce` | A Gói Đọc 25/11–25/12; B Gói Sáng tạo 10/11–10/12; C Gói Đọc 05/12–05/01/2027 | 01/12–31/12 → 27533 |
| `CreatorFund_PeriodWithReadsButNoPaymentsInPeriod_IsNotZero` | A và B như trên | 01/12–08/12 → 6560 |
| `CreatorFund_EarlyRenewal_CountsInTheCycleMonths` | Gói Đọc trả 20/11, chu kỳ `Scheduled` 25/12–25/01/2027 | 01/11–30/11 → 0; 01/12–31/12 → 3319 |
| `CreatorFund_SupersededCycle_KeepsOriginalDates` | Gói Đọc chu kỳ `Superseded` 01/11–01/12 | 01/11–30/11 → 14700 |
| `CreatorFund_PaidWithoutSubscriptionRow_UsesOneMonthFromPaidAt` | Gói Đọc trả 16/11 00:00, không có dòng gói | 01/11–30/11 → 7350 |
| `CreatorFund_PaymentInsideClosedPaidAtPeriod_StaysAtPaidAt` | Kỳ đã chốt 01/11–30/11 `PaidAt`; Gói Đọc trả 25/11, chu kỳ 25/11–25/12 | 01/11–30/11 → 14700; 01/12–31/12 → 0 |
| `CreatorFund_SubRangeOfClosedPaidAtPeriod_KeepsPaymentOnPaidAtDay` | Kỳ đã chốt 01/11–30/11 `PaidAt`; Gói Đọc trả 17/11 09:00, chu kỳ từ đó + 1 tháng | 15/11–20/11 → 14700; 21/11–30/11 → 0 |
| `CreatorFund_PaymentInsideClosedCycleDaysPeriod_StillSplitsByTime` | Như test thứ 8 nhưng kỳ đã chốt `CycleDays` | 01/11–30/11 → 2940; 01/12–31/12 → 11760 |
| `CreatorFund_ExcludesNonFundPlansAndUnpaid` | Dòng gói 01/11–01/12 cho giao dịch AddOn Paid, CreatorPack Paid (plan Id 5 như test sẵn có) và Gói Đọc `MismatchAmount` | 01/11–30/11 → 0 |
| `CreatorFund_UsesConfiguredRates` | `PlanSettings` 20/5; Gói Đọc 100000 và Gói Sáng tạo 100000, chu kỳ 01/11–01/12; dùng `new RevenueStatisticsService(_store, new PlanSettingsProvider(_store))` | 01/11–30/11 → 25000 |
| `CreatorFund_InvalidCycle_IsIgnored` | Gói Đọc chu kỳ 10/11–10/11 | 01/11–30/11 → 0 |
| `CreatorFund_SingleDayPeriod_GetsOneDayOfTheCycle` | Gói Đọc chu kỳ 01/11–01/12 | 10/11–10/11 → 490 |
| `CreatorFund_DuplicateSubscriptionRows_CountsPaymentOnce` | Hai dòng 01/11–01/12 cùng một giao dịch Gói Đọc | 01/11–30/11 → 14700 |

Trong `CreatorStatisticsServiceTests.cs`, thêm `Revenue_ValidReadsInPeriodWithoutNewPayments_EarnFromActiveCycles`:
- Dùng helper sẵn có để tạo lượt đọc hợp lệ trong tháng 12/2026 của gia đình có gói Gói Đọc trả 25/11 (chu kỳ 25/11–25/12), không có giao dịch nào trong tháng 12.
- Gọi `GetRevenueAsync` cho kỳ 01/12–08/12.
- Khẳng định:
  - `CreatorFundVnd == 3920`, chỉ có chu kỳ của gia đình này: 14.700 × 8/30.
  - `EstimatedEarningsVnd == CreatorFundVnd * MyValidReads / TotalValidReadsAllCreators`.
  - `EstimatedEarningsVnd > 0`.

- [ ] **Step 2: Chạy test, xác nhận fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RevenueStatisticsServiceTests|FullyQualifiedName~CreatorStatisticsServiceTests"`
Expected: các test mới FAIL (quỹ vẫn tính theo ngày trả).

- [ ] **Step 3: Cài cách tính trong `RevenueStatisticsService.GetAsync`**

Giữ nguyên mọi số khác. Tách phần quỹ ra method riêng `private async Task<long> CreatorFundAsync(DateTime from, DateTime toExclusive, PlanSettings settings, IReadOnlyDictionary<int, SubscriptionPlan> plans, CancellationToken ct)`, chạy theo thứ tự:
1. Đọc các kỳ đã chốt có `FundBasis == PaidAt`, đổi thành các khoảng `[PeriodStart, PeriodEnd + 1 ngày)`.
2. Đọc `UserSubscription` có `StartAt < toExclusive && EndAt > from`. Đọc giao dịch `Paid` thuộc Reading/Creative mà `Id` nằm trong `PaymentId` của các dòng đó.
3. Đọc thêm giao dịch `Paid` Reading/Creative chưa có dòng gói và có `PaidAt` trong `[from.AddMonths(-1), toExclusive)`. Chu kỳ tạm của chúng là `[PaidAt, PaidAt.AddMonths(1))`.
4. Đọc thêm giao dịch `Paid` Reading/Creative có `PaidAt` trong `[from, toExclusive)` và thuộc một khoảng đã chốt `PaidAt`. Những giao dịch này cộng trọn phần quỹ, kể cả khi chu kỳ không trùng kỳ.
5. Với mỗi giao dịch (một lần, dòng gói có `Id` nhỏ nhất):
   - Nếu `PaidAt` thuộc khoảng đã chốt `PaidAt`: cộng trọn phần quỹ khi `from <= PaidAt < toExclusive`, ngược lại cộng 0.
   - Ngược lại, khi `EndAt > StartAt`: cộng `share * overlapTicks / cycleTicks` (decimal).
6. Trả `(long)Math.Floor(tổng)`.

Phần quỹ `share = Amount * percent / 100m`, với `percent` là `ReadingFundPercent` hoặc `CreativeFundPercent` theo `PlanType`. Sửa comment dòng 13 và 133 cho đúng cách tính mới.

- [ ] **Step 4: Sửa `<summary>`**

Đổi `BusinessReportDtos.cs:64` và `CreatorStatisticsDtos.cs:49` thành: "Quỹ Creator của kỳ: phần trích (ReadingFundRate / CreativeFundRate) của mỗi giao dịch Gói Đọc / Gói Sáng tạo đã trả, chia đều theo thời gian chu kỳ gói rơi vào kỳ; giao dịch thuộc kỳ đã chốt theo ngày trả giữ trọn ở ngày trả. Làm tròn xuống một lần."

- [ ] **Step 5: Chạy test mới, xác nhận pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RevenueStatisticsServiceTests|FullyQualifiedName~CreatorStatisticsServiceTests"`
Expected: các test mới PASS.

- [ ] **Step 6: Cập nhật test cũ về quỹ**

Chạy `dotnet test tests/StoryPlatform.UnitTests`, rồi xử lý từng test hỏng:
- Test hỏng **vì khẳng định quỹ hoặc thu nhập theo ngày trả** (ví dụ `GetAsync_CreatorFund_Is30PercentOfReadingPlus10PercentOfCreative_RoundedDown`, `GetAsync_UsesConfiguredFundRates`, `GetAsync_CreatorPackRevenue_IsReportedButNotCountedAsParentsBuyingOrInTheCreatorFund`):
  - Ưu tiên thêm dòng `UserSubscription` có chu kỳ trọn trong kỳ của test cho giao dịch đó, giữ nguyên con số mong đợi.
  - Chỉ khi không làm được mới tính lại theo spec §4 và ghi comment giải thích.
- Test hỏng **vì lý do khác** thì dừng lại và báo, không sửa.

- [ ] **Step 7: Chạy toàn bộ**

Run:
- `dotnet build`
- `dotnet test tests/StoryPlatform.UnitTests`

Expected: build 0 error, test 0 failed.

Nếu môi trường có Postgres / integration test chạy được: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~CreatorStatisticsApiTests|FullyQualifiedName~SubscriptionPostgresTests"`. Expected: PASS, hoặc báo rõ là không chạy được.

---

### Task 3: Câu giải thích quỹ trên Frontend

**Việc này làm gì (nói dễ hiểu):**
Sửa câu chữ giải thích quỹ nhà sáng tạo trên màn thống kê của admin và màn thu nhập của creator, để người xem hiểu quỹ được lấy từ phần tiền của những ngày gói còn hạn trong kỳ, không phải từ tiền trả trong kỳ. Không đổi số liệu hay bố cục.

**Cần thêm / còn thiếu:**
- Đã có: `RevenueStatsTab.tsx` và `CreatorIncomeTab.tsx` hiện câu giải thích quỹ.
- Cần thêm: hai câu mới theo spec §5 (Frontend).
- Còn thiếu / ngoài phạm vi: thẻ "Quỹ chờ phân bổ" / "Quỹ dự kiến" (spec §2).

Task 3 chạy song song được với Task 2 vì không đụng chung file.

**Files (repo `AI_Storytelling_Frontend`):**
- Modify: `src/app/features/staff/admin-statistics/RevenueStatsTab.tsx:69`
- Modify: `src/app/features/staff/CreatorIncomeTab.tsx:46`
- Test: các test FE đang so khớp hai câu cũ (tìm bằng `grep -rn "chia theo tỉ lệ" tests src`)

**Interfaces:** không đổi kiểu dữ liệu.

- [ ] **Step 1: Cập nhật test đang so khớp câu cũ thành câu mới (fail)**
  - Admin: `Phần trích từ Gói Đọc và Gói Sáng tạo, chia đều theo những ngày gói còn hạn trong kỳ.`
  - Creator (câu cuối của `earningsInfo`): `` `Quỹ nhà sáng tạo lấy ${pct(data.readingFundRate)} tiền Gói Đọc và ${pct(data.creativeFundRate)} tiền Gói Sáng tạo, chia đều theo những ngày gói còn hạn trong kỳ.` ``
  - Nếu không có test nào so khớp: thêm một assert vào test sẵn có của `CreatorIncomeTab`, khẳng định InfoTip chứa `chia đều theo những ngày gói còn hạn trong kỳ`.

- [ ] **Step 2: Chạy test, xác nhận fail.** Dùng lệnh vitest cho đúng file test liên quan.

- [ ] **Step 3: Sửa hai câu trong component.**

- [ ] **Step 4: Chạy kiểm tra**

Run: `npx vitest run <các file test liên quan>`, `npx tsc --noEmit`, `npm run build`.
Expected: PASS. Test `coreCompletion.test.ts` có thể fail sẵn từ trước (manifest endpoint), không liên quan; ghi chú lại, không sửa.

---

### Task 4: Cập nhật tài liệu (Claude tự làm)

**Việc này làm gì (nói dễ hiểu):**
Ghi lại cách tính quỹ mới vào tài liệu thiết kế gói và tài liệu API, để người đọc (giảng viên, nhóm FE, admin) hiểu vì sao quỹ của mỗi tháng khác trước, và rủi ro "quỹ theo ngày thanh toán" đã được xử lý.

**Cần thêm / còn thiếu:**
- Đã có: `docs/report5/package_design.md`, `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`, `docs/API_FRONTEND_ACTOR_FLOWS.md`.
- Cần thêm: nội dung theo spec §8.
- Còn thiếu / ngoài phạm vi: giữ 10% dự phòng và hướng C / D vẫn là đề xuất.

**Files:**
- Modify: `D:\University\Term9\SEP490\docs\report5\package_design.md`
  - §5.2 và câu ở §6.2: "Quỹ của một tháng được tính trên doanh thu ghi nhận trong tháng đó".
  - §7.2 mục 3: đánh dấu đã xử lý.
  - §7.4 mục 3: đã triển khai phần chia theo ngày.
  - Sửa "60 lượt mỗi gia đình" thành 200.
- Modify: `AI_Storytelling_Backend/docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`: dòng 262, 332 và phần chốt kỳ (thêm `FundBasis`).
- Modify: `AI_Storytelling_Backend/docs/API_FRONTEND_ACTOR_FLOWS.md`: đoạn giải thích quỹ / thu nhập dự kiến.

- [ ] **Step 1: Sửa ba tài liệu.**
- [ ] **Step 2: Đối chiếu từng con số và tên trường trong tài liệu với code đã merge của Task 1–3.**

---

### Task 5: Tab Doanh thu của admin dùng chung cách tính quỹ (bổ sung sau review, spec §4.7)

**Việc này làm gì (nói dễ hiểu):**
Thẻ "Quỹ nhà sáng tạo" ở màn Thống kê → tab Doanh thu của admin đang tự tính quỹ theo ngày tiền về, chưa theo cách mới. Task này cho thẻ đó dùng đúng cách tính đã làm ở Task 2, để admin và creator thấy cùng một con số quỹ cho cùng một kỳ. Bộ lọc gói của tab vẫn có tác dụng như trước: lọc Gói Sáng tạo thì chỉ thấy phần quỹ từ Gói Sáng tạo.

**Cần thêm / còn thiếu:**
- Đã có: cách tính quỹ theo chu kỳ trong `RevenueStatisticsService.CreatorFundAsync` (Task 2); tab Doanh thu với bộ lọc `planIds` / `planTypes`.
- Cần thêm:
  - Chuyển logic tính quỹ sang lớp dùng chung `CreatorFundCalculator`, có thêm bộ lọc gói.
  - `RevenueStatisticsService` và tab Doanh thu cùng gọi lớp này.
- Còn thiếu / ngoài phạm vi: `creatorFund` theo từng điểm của biểu đồ (`series`) vẫn không có, như hiện nay.

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/BusinessReports/Services/CreatorFundCalculator.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/BusinessReports/Services/RevenueStatisticsService.cs` (bỏ `CreatorFundAsync`, gọi `CreatorFundCalculator`)
- Modify: `src/Core/StoryPlatform.Application/Features/AdminStatistics/Services/AdminStatisticsService.Revenue.cs` (dòng 85–95: `Summarize` và nơi gọi)
- Test: `tests/StoryPlatform.UnitTests/Features/AdminStatistics/RevenueStatsTabTests.cs`

**Interfaces:**
- Consumes: `CreatorFundBasis`, `CreatorEarningPeriod.FundBasis` (Task 1); logic tính quỹ (Task 2).
- Produces:
  ```csharp
  public static class CreatorFundCalculator
  {
      public static Task<long> CalculateAsync(
          IUnitOfWork unitOfWork, PlanSettings settings, IReadOnlyDictionary<int, SubscriptionPlan> plans,
          DateTime from, DateTime toExclusive, Func<SubscriptionPlan, bool>? includePlan = null,
          CancellationToken cancellationToken = default);
  }
  ```

- [ ] **Step 1: Viết test fail** trong `RevenueStatsTabTests.cs`, theo spec §7 phần "Test cho §4.7":
  - `CreatorFund_FollowsCycleDays`: kỳ 01/12–31/12/2026 có so sánh kỳ trước. `Summary["creatorFund"].Value == 11760`, `.Previous == 2940`.
  - `CreatorFund_MatchesRevenueStatisticsService`: dữ liệu A/B/C như test `CreatorFund_SumsExactSharesAndRoundsDownOnce`. Giá trị của tab == giá trị từ `RevenueStatisticsService` == 27533.
  - `CreatorFund_RespectsPlanTypeFilter`: lọc `Creative` → 2970; lọc `AddOn` → 0.

- [ ] **Step 2: Chạy test, xác nhận fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RevenueStatsTabTests"`
Expected: các test mới FAIL, vì tab vẫn tính theo `PaidAt`.

- [ ] **Step 3: Tạo `CreatorFundCalculator`**
  - Chuyển nguyên logic `CreatorFundAsync` sang `CreatorFundCalculator.CalculateAsync`, không đổi hành vi.
  - `includePlan` lọc thêm sau điều kiện Reading/Creative.
  - `RevenueStatisticsService` gọi với `includePlan: null`.

- [ ] **Step 4: Sửa `AdminStatisticsService.GetRevenueAsync`**
  - `Summarize` nhận thêm kết quả quỹ: tính bằng `CreatorFundCalculator.CalculateAsync(_unitOfWork, settings, plans, period.From, period.ToExclusive, includePlan, cancellationToken)` cho `window` và cho `previous` (nếu có).
  - `includePlan = plan => (planIds.Count == 0 || planIds.Contains(plan.Id)) && (planTypes.Count == 0 || planTypes.Contains(plan.PlanType))`.
  - Không đổi constructor, DTO hay `series`.

- [ ] **Step 5: Chạy toàn bộ**

Run:
- `dotnet build StoryPlatform.slnx`
- `dotnet test tests/StoryPlatform.UnitTests`

Expected: 0 lỗi, 0 test fail. Không sửa kỳ vọng của test cũ; nếu test cũ hỏng thì dừng và báo.

---

## Thứ tự thực hiện
1. Task 1.
2. Task 2 và Task 3 song song: khác repo, không chung file.
3. Task 4 sau khi Task 2 và Task 3 được review xong.
4. Task 5: bổ sung sau review, chạy sau Task 2.
