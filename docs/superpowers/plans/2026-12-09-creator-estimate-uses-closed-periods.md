# Thu nhập của Creator theo kỳ đã chốt — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking. Trong dự án này, Codex làm từng task (xem `SEP490/CLAUDE.md`).

**Goal:** Tab Thu nhập của Creator hiện đúng số đã chốt cho những ngày đã chốt, và chỉ ước tính phần chưa chốt tới hết hôm nay.

**Architecture:** `GetRevenueAsync` chia khoảng xem thành ngày đã chốt (đọc `CreatorEarningPeriod` + `CreatorBalanceEntry`) và ngày chưa chốt tới hôm nay (tính quỹ như hiện nay, nhưng chỉ trên đoạn đó). DTO thêm 3 trường. Frontend hiện hai phần ở thẻ hero.

**Tech Stack:** .NET (xUnit, `InMemoryUnitOfWork`) · Next.js + Vitest

**Spec:** `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-09-creator-estimate-uses-closed-periods-design.md`

## Global Constraints

- Không đổi `GetPeriodEarningsAsync`, `CreatorPayoutService`, `CreatorFundCalculator`, `RevenueStatisticsService`, DTO và màn Admin.
- Không thêm bảng hay cột, không migration.
- Chỉ cộng bút toán `CreatorBalanceEntryType.PeriodEarning`; bỏ qua `Payout`, `PayoutReversal`.
- "Hôm nay" = `VietnamTime.LocalDate(_clock.GetUtcNow().UtcDateTime)`; không gọi `DateTime.UtcNow`.
- Làm tròn xuống bằng `floor` / hàm `Share` hiện có.
- Không thêm lại `CreatorFundVnd`, `TotalValidReadsAllCreators` vào DTO.
- Không commit, push, tạo branch hay worktree. Task 1 và Task 2 không chung file.

## Review Focus

1. Kỳ chốt nằm một phần trong khoảng xem (ngày chốt 8, xem tháng dương lịch): phần giao chia theo lượt của chính Creator. Test 4 ở Task 1.
2. Đổi tỷ lệ quỹ sau khi chốt không làm đổi số của tháng đã chốt. Test 1 ở Task 1.
3. Ngày tương lai không đóng góp quỹ. Test 2 và 5 ở Task 1.
4. Frontend nhận response cũ thiếu 3 trường (backend chưa deploy): không vỡ, hiện "Ước tính tới hôm nay, chưa chốt". Test ở Task 2 Step 1.
5. Lọc một truyện: phần đã chốt của truyện chia theo lượt truyện. Test 6 ở Task 1 kiểm cả `storyId`.

---

### Task 1: Backend — tính thu nhập theo phần đã chốt và phần chưa chốt tới hôm nay

**Việc này làm gì (nói dễ hiểu):**
Hiện nay mỗi lần Creator mở tab Thu nhập, hệ thống tính lại tiền từ đầu bằng cài đặt mới nhất, nên tháng đã chốt có thể hiện số khác số đã cộng vào số dư. Tháng hiện tại thì cộng cả quỹ của những ngày chưa tới. Task này sửa API: ngày đã chốt lấy đúng số đã cộng vào số dư, ngày chưa chốt chỉ tính tới hôm nay. API trả thêm phần đã chốt, phần ước tính và ngày chốt cuối.

**Cần thêm / còn thiếu:**
- Đã có: `GetRevenueAsync`, `GetValidReadsAsync` (mỗi `ValidRead` có `Day`), hàm `Share`, `_clock` (`TimeProvider`), `FixedClock` trong test, bảng `CreatorEarningPeriod` và `CreatorBalanceEntry`.
- Cần thêm: 3 trường DTO; logic chia ngày đã chốt và chưa chốt (spec 4.1–4.6); 6 test mới; assert JSON ở test API.
- Còn thiếu / ngoài phạm vi: giao diện (Task 2); tài liệu API (Claude làm); màn Admin (spec mục 9).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorStatistics/DTOs/CreatorStatisticsDtos.cs` (`CreatorRevenueStatisticsDto`)
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs` (`GetRevenueAsync` và hàm private mới cạnh nó)
- Modify: `src/Core/StoryPlatform.Api/Controllers/CreatorStatisticsController.cs` (chỉ XML summary của `GetRevenue`)
- Test: `tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`
- Test: `tests/StoryPlatform.IntegrationTests/Api/CreatorStatisticsApiTests.cs`

**Interfaces:**
- Produces (JSON `GET /api/v1/CreatorStatistics/revenue`, Task 2 dùng):
  - `closedEarningsVnd: long`
  - `unclosedEstimatedEarningsVnd: long`
  - `closedThrough: DateTime?` (ngày, cùng quy ước `PeriodEnd`)
  - `estimatedEarningsVnd` = `closedEarningsVnd + unclosedEstimatedEarningsVnd`
  - `stories[].estimatedEarningsVnd` theo spec 4.5

- [ ] **Step 1: Viết 6 test (fail)**

Dựng service bằng `new CreatorStatisticsService(_store, new RevenueStatisticsService(_store, settings), settings, clock: new FixedClock(<UTC>))` (theo cách `ContentSutWith` đang làm). Seed kỳ chốt bằng `_store.Seed(new CreatorEarningPeriod { Id, PeriodStart, PeriodEnd, PeriodMonth, FundBasis = CreatorFundBasis.CycleDays, ClosedAt })` và `_store.Seed(new CreatorBalanceEntry { CreatorUserId, Type = CreatorBalanceEntryType.PeriodEarning, AmountVnd, EarningPeriodId })`. Lượt đọc dựng bằng helper sẵn có trong file.

| Test | Dữ liệu | Assert |
|---|---|---|
| `GetRevenueAsync_FullyClosedPeriod_ReturnsCreditedAmount_EvenAfterFundRateChange` | Kỳ 01–30/11 có bút toán 88500 cho `CreatorId`; settings `CreativeFundPercent = 20`; đồng hồ 09/12/2026 | `(Closed, Unclosed, Estimated) == (88500, 0, 88500)`; `ClosedThrough == 30/11/2026` |
| `GetRevenueAsync_UnclosedPart_UsesFundOnlyUpToToday` | Không có kỳ chốt; 1 giao dịch Gói Sáng tạo paid 08/12/2026 có `UserSubscription` 08/12/2026–08/01/2027; 1 lượt hợp lệ của Creator ngày 08/12; đồng hồ 09/12/2026 10:00 giờ VN; xem 01/12–31/12 | `Unclosed == GetPeriodEarningsAsync(01/12, 09/12).Creators[CreatorId].EarningsVnd`; `Unclosed` nhỏ hơn số `GetPeriodEarningsAsync(01/12, 31/12)` trả cho Creator; `Closed == 0`; `ClosedThrough == null` |
| `GetRevenueAsync_ClosedPeriodWithNoEntry_ReturnsZeroForClosedDays` | Kỳ 01–30/11 không có bút toán cho Creator; Creator có lượt trong 11/2026; đồng hồ 09/12 | `Closed == 0`, `Estimated == 0`, `MyValidReads > 0` |
| `GetRevenueAsync_PeriodPartlyInRange_SplitsByOwnValidReads` | Kỳ 08/11–07/12 bút toán 1000; Creator 3 lượt trong 08–30/11, 1 lượt trong 01–07/12; đồng hồ 07/12/2026 (đã chốt hết); xem 01/12–31/12 | `Closed == 250` (`floor(1000×1/4)`), `Unclosed == 0` |
| `GetRevenueAsync_FutureRange_ReturnsZero` | Đồng hồ 09/12/2026; xem 01/01–31/01/2027 | `(Closed, Unclosed, Estimated, MyValidReads) == (0, 0, 0, 0)` |
| `GetRevenueAsync_StoryRows_SplitClosedAmountByStoryReads` | Kỳ 01–30/11 bút toán 900; `StoryId` 2 lượt, `SecondStoryId` 1 lượt trong 11/2026; đồng hồ 09/12 | Dòng `StoryId` 600, `SecondStoryId` 300; gọi lại với `storyId: SecondStoryId` → `(Closed, Estimated) == (300, 300)` |

Thêm vào test reflection sẵn có (hoặc test riêng) rằng DTO có `ClosedEarningsVnd`, `UnclosedEstimatedEarningsVnd`, `ClosedThrough`. Thiếu property thì test không biên dịch; đó là "fail" chấp nhận được ở bước này.

- [ ] **Step 2: Chạy, thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorStatisticsServiceTests"`
Expected: build lỗi vì thiếu property, hoặc 6 test mới FAIL.

- [ ] **Step 3: Thêm 3 property vào DTO và cài đặt logic trong `GetRevenueAsync`**

Theo spec 4.1–4.6 và 5.2. Gợi ý cấu trúc: một hàm private `ClosedShares(...)` trả `(long Closed, IReadOnlyDictionary<int, long> ClosedByStory, DateTime? ClosedThrough)` cho Creator. Phần chưa chốt dùng lại đoạn code quỹ + `Share` hiện có, chạy trên `[unclosedStart, unclosedEnd]`. Lượt hợp lệ lấy một lần cho đoạn từ `min(from, PeriodStart nhỏ nhất của kỳ chạm biên)` tới `max(min(lastDay, today), PeriodEnd lớn nhất của kỳ chạm biên)`, rồi lọc theo `ValidRead.Day`. `MyValidReads` chỉ đếm `from ≤ Day ≤ min(lastDay, today)`. Sửa XML summary của DTO và controller theo nghĩa mới.

- [ ] **Step 4: Cập nhật test API**

`CreatorStatisticsApiTests.Creator_SeesOwnReadingAndEstimatedEarnings_ButNotAnotherCreators`: giữ `(myValidReads, estimatedEarningsVnd) == (1, 2500)`; thêm `Assert.True(revenue.TryGetProperty("closedEarningsVnd", out _))`, tương tự cho `unclosedEstimatedEarningsVnd` và `closedThrough`.

- [ ] **Step 5: Chạy toàn bộ test liên quan**

Run:
- `dotnet build StoryPlatform.slnx`
- `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorStatistics"`
- `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~CreatorStatisticsApiTests"` (Windows: đặt `Logging__EventLog__LogLevel__Default=None` trong tiến trình test)

Expected: 0 lỗi build; mọi test PASS.
Test cũ hỏng vì khoảng xem vượt quá "hôm nay": được cố định đồng hồ bằng `FixedClock` tại ngày cuối khoảng xem trong test đó, không đổi số kỳ vọng. Test cũ cần đổi số kỳ vọng: dừng và báo.

---

### Task 2: Frontend — thẻ Thu nhập hiện phần đã chốt và phần ước tính

**Việc này làm gì (nói dễ hiểu):**
Thẻ chính của tab Thu nhập đổi tên thành "Thu nhập". Dòng phụ cho Creator biết bao nhiêu tiền đã chốt (đã vào số dư) và bao nhiêu còn là ước tính. Biểu đồ và bảng theo truyện bỏ chữ "ước tính" vì giờ có cả số đã chốt. Nếu backend chưa cập nhật, tab vẫn chạy bình thường.

**Cần thêm / còn thiếu:**
- Đã có: `CreatorIncomeTab.tsx` (3 thẻ), `KpiCard` có prop `sub`, `money()`, fixture `revenueFixture`.
- Cần thêm: 3 trường kiểu dữ liệu; dòng phụ 3 trường hợp; đổi nhãn và câu chữ theo spec mục 6.
- Còn thiếu / ngoài phạm vi: backend (Task 1).

**Files:**
- Modify: `src/app/types/backendContracts.ts` (`CreatorRevenueStatisticsDto`)
- Modify: `src/app/features/staff/CreatorIncomeTab.tsx`
- Modify (chỉ khi có chữ "ước tính" trong nhãn thu nhập): `src/app/features/staff/creator-statistics/CreatorOverviewTab.tsx`
- Test: `src/tests/unit/staff/creatorStatistics.test.tsx`, `src/tests/unit/staff/creatorOverviewTab.test.tsx` (fixture, và nhãn nếu đổi)

**Interfaces:**
- Consumes: JSON của Task 1. Kiểu: `closedEarningsVnd?: number; unclosedEstimatedEarningsVnd?: number; closedThrough?: string | null` (optional để chịu được response cũ).

- [ ] **Step 1: Viết test (fail)**

Trong `describe('CreatorIncomeTab')`:
- `'hero shows closed and unclosed parts'`: fixture `{ ...revenueFixture, estimatedEarningsVnd: 250000, closedEarningsVnd: 200000, unclosedEstimatedEarningsVnd: 50000, closedThrough: '2026-11-20' }` → text chứa `Đã chốt 200.000 đ · Ước tính chưa chốt 50.000 đ`.
- `'hero says fully closed when nothing is unclosed'`: `closed: 250000, unclosed: 0, closedThrough` ≥ `period.end` của test → text chứa `Đã chốt toàn bộ`.
- `'hero falls back when backend has no closed fields'`: fixture không có 3 trường → text chứa `Ước tính tới hôm nay, chưa chốt`.
- Test (b): danh sách nhãn KPI đổi thành `['Thu nhập', 'Lượt hợp lệ của bạn', 'Thu nhập mỗi lượt hợp lệ']`.
- Bảng có tiêu đề cột `Thu nhập` (không còn `Thu nhập ước tính`).

- [ ] **Step 2: Chạy, thấy fail**

Run (trong `src`): `npx vitest run tests/unit/staff/creatorStatistics.test.tsx`
Expected: FAIL ở các test trên.

- [ ] **Step 3: Sửa kiểu và component theo spec mục 6**

Chữ đúng nguyên văn:
- Nhãn hero: `Thu nhập`
- Dòng phụ: `Đã chốt {money(closed)} · Ước tính chưa chốt {money(unclosed)}` / `Đã chốt toàn bộ` / `Ước tính tới hôm nay, chưa chốt`
- Thêm cuối `earningsInfo`: ` Ngày đã chốt hiện đúng số đã cộng vào số dư. Ngày chưa chốt là ước tính nếu chốt ngay hôm nay.`
- Tiêu đề biểu đồ: `Thu nhập 6 tháng gần nhất`
- Cột bảng: `Thu nhập` (cả `th` và `data-label`)
- Câu cuối tab: `Số tiền trước thuế. Phần đã chốt đã được cộng vào số dư ở tab Nhận tiền; phần chưa chốt là ước tính.`

Quy tắc chọn dòng phụ: `closedThrough` null hoặc không có → câu "chưa chốt"; `unclosed === 0` và `closedThrough >= period.end` → "Đã chốt toàn bộ"; còn lại → câu hai phần. Khi thiếu trường: `closed = 0`, `unclosed = estimatedEarningsVnd`.

- [ ] **Step 4: Chạy test và kiểm kiểu**

Run (trong `src`): `npx vitest run tests/unit/staff` rồi `npx tsc --noEmit -p .`
Expected: mọi test PASS; `tsc` exit 0. Test cũ khác (ngoài test (b) và fixture) hỏng thì dừng và báo.
