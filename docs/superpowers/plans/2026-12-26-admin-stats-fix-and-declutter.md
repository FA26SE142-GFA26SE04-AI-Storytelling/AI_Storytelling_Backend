# Thống kê Admin: sửa 5 lỗi và bỏ phần lặp — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Trang Thống kê của Admin cho số đúng và khớp giữa các tab, mỗi số chỉ hiện một lần.

**Architecture:** Backend gom quy tắc "ngày đã chốt lấy quỹ đã lưu, ngày chưa chốt thì tính" vào `CreatorFundCalculator` để tab Doanh thu và tab Tác giả dùng chung. Frontend sửa trạng thái trống, biểu đồ và nhãn, rồi bỏ hoặc chuyển các khối lặp.

**Tech Stack:** .NET / xUnit; Next.js 16, React 19, TypeScript, Vitest.

**Spec:** `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-26-admin-stats-fix-and-declutter-design.md`

## Global Constraints

- Không đổi route, schema, migration. DTO chỉ thêm `TopStoryDto.AuthorName`.
- Không thêm chỉ số mới. Không sửa `AdminReportDetail`, trang Tổng quan, cách chốt kỳ hay chi trả.
- Không lộ tên phụ huynh ở danh sách truyện.
- Chữ hiển thị bằng tiếng Việt. Màu, cỡ chữ chỉ dùng token trong `styles/tokens.css`. Import bằng `@/app/...` hoặc `./`, không dùng `../`.
- Đọc `src/AGENTS.md` và tài liệu Next trong `node_modules/next/dist/docs/` trước khi sửa frontend.
- Làm trên nhánh mới từ `origin/main` ở từng repo. **Không commit, push hay tạo PR.** Không đụng hai file chưa commit `2026-12-26-parent-submit-addon*`.
- Không đọc hay in `appsettings.*.json`, `.env`, connection string.
- Chỉ đổi kỳ vọng test cũ ở nơi plan ghi rõ. Test cũ khác hỏng thì dừng và báo.

## Review Focus

1. Khoảng xem phủ một phần kỳ chốt rồi sang ngày chưa chốt: mỗi điểm biểu đồ và thẻ phải theo cùng quy tắc (Task 1).
2. Kỳ trước dương nhỏ, kỳ này âm, và ngược lại: mũi tên phải chỉ đúng hướng (Task 2).
3. Tác giả có `FullName` chỉ gồm khoảng trắng, hoặc không tìm thấy tài khoản: không hiện " · " thừa (Task 3, Task 8).
4. Tỉ lệ có kỳ trước bằng 0 hoặc thiếu kỳ trước: không hiện "điểm" vô nghĩa (Task 5).
5. Biểu đồ có 1 điểm, hoặc mọi ngày bằng 0: không lỗi, trục giao dịch vẫn là số nguyên (Task 6).

## Thứ tự

Backend 1 → 2 → 3 → 4. Frontend 5 → 6 → 7 → 8 → 9. Hai repo làm song song được. Task 7, 8, 9 cùng sửa `statLabels.ts` nên làm lần lượt.

`B` = `AI_Storytelling_Backend/src/Core/StoryPlatform.Application/Features`, `BT` = `AI_Storytelling_Backend/tests/StoryPlatform.UnitTests/Features`. Đường dẫn frontend tính từ `AI_Storytelling_Frontend/src`; `S` = `app/features/staff/admin-statistics`.

---

### Task 1: Hai tab dùng chung một cách tính quỹ

**Việc này làm gì (nói dễ hiểu):** Hiện tab Doanh thu tính lại quỹ tác giả bằng tỉ lệ hôm nay, kể cả với tháng đã chốt. Vì vậy nó lệch với tab Tác giả. Task này cho cả hai dùng một công thức: tháng đã chốt lấy đúng số đã chốt, phần còn lại mới tính.

**Cần thêm / còn thiếu:**
- Đã có: thuật toán đúng ở `RevenueStatisticsService.CalculateCreatorFundAsync`; `CalculateManyAsync` tính nhiều khoảng một lần.
- Cần thêm: hàm dùng chung nhận nhiều khoảng; tab Doanh thu gọi hàm đó khi không lọc gói.
- Còn thiếu / ngoài phạm vi: quỹ đã chốt không lưu theo gói, nên khi lọc gói vẫn là số ước tính.

**Files:**
- Modify: `B/BusinessReports/Services/CreatorFundCalculator.cs`, `B/BusinessReports/Services/RevenueStatisticsService.cs:138-178`, `B/AdminStatistics/Services/AdminStatisticsService.Revenue.cs:58-72,194-203`
- Test: `BT/BusinessReports/RevenueStatisticsServiceTests.cs`, `BT/AdminStatistics/RevenueStatsTabTests.cs`

**Interfaces:**
- Produces: `CreatorFundCalculator.CalculateWithClosedPeriodsAsync(IUnitOfWork, PlanSettings, IReadOnlyDictionary<int, SubscriptionPlan>, IReadOnlyList<(DateTime From, DateTime ToExclusive)> windows, CancellationToken = default) : Task<IReadOnlyList<long>>`

- [ ] **Step 1: Viết test fail** trong `RevenueStatsTabTests` (helper `ClosedPeriod`, `SeedCyclePayment` đã có)

```csharp
[Theory]
[InlineData("2026-11-01", "2026-11-30")] // trọn kỳ chốt
[InlineData("2026-11-16", "2026-11-30")] // một phần kỳ
[InlineData("2026-11-16", "2026-12-15")] // chốt + chưa chốt
public async Task CreatorFund_ClosedPeriod_MatchesRevenueStatisticsService(string fromText, string toText)
{
    var from = DateTime.Parse(fromText); var to = DateTime.Parse(toText);
    ClosedPeriod(new DateTime(2026, 11, 1), new DateTime(2026, 11, 30), 88501, 60000);
    SeedCyclePayment(3, new DateTime(2026, 11, 10), new DateTime(2026, 12, 10), 1);
    var legacy = new RevenueStatisticsService(_store);

    var result = await _sut.GetRevenueAsync(new RevenueStatsQuery { From = from, To = to, Compare = true });

    Assert.Equal((await legacy.GetAsync(from, to)).CreatorFundVnd, result.Summary["creatorFund"].Value);
    var days = (to - from).Days + 1;
    Assert.Equal((await legacy.GetAsync(from.AddDays(-days), from.AddDays(-1))).CreatorFundVnd,
        result.Summary["creatorFund"].Previous);
}

[Fact]
public async Task CreatorFund_ClosedPeriod_SeriesUsesStoredFund()
{
    ClosedPeriod(new DateTime(2026, 11, 1), new DateTime(2026, 11, 30), 88501, 60000);
    SeedCyclePayment(3, new DateTime(2026, 11, 10), new DateTime(2026, 12, 10), 1);
    var result = await _sut.GetRevenueAsync(new RevenueStatsQuery
    {
        From = new DateTime(2026, 11, 16), To = new DateTime(2026, 12, 15), GroupBy = StatGroupBy.Week
    });
    var legacy = new RevenueStatisticsService(_store);
    foreach (var point in result.Series)
        Assert.Equal((await legacy.GetAsync(point.BucketStart, point.BucketEnd)).CreatorFundVnd,
            point.Values["creatorFund"]);
}

[Fact]
public async Task CreatorFund_PlanFilter_IgnoresStoredFund()
{
    SeedCyclePayment(3, new DateTime(2026, 11, 1), new DateTime(2026, 12, 1), 1);
    var query = new RevenueStatsQuery { From = new DateTime(2026, 11, 1), To = new DateTime(2026, 11, 30), PlanIds = [3] };
    var before = (await _sut.GetRevenueAsync(query)).Summary["creatorFund"].Value;
    ClosedPeriod(new DateTime(2026, 11, 1), new DateTime(2026, 11, 30), 1, 1);
    Assert.True(before > 1);
    Assert.Equal(before, (await _sut.GetRevenueAsync(query)).Summary["creatorFund"].Value);
}
```

Nếu `BucketStart`/`BucketEnd` là `DateOnly` hoặc chuỗi thì đổi sang `DateTime` trong test, không đổi DTO.

Trong `RevenueStatisticsServiceTests` thêm `CalculateWithClosedPeriods_ManyWindows_MatchesSingleWindow`: seed kỳ chốt 01–15/11 (30.000) và 16–30/11 (50.000), một chu kỳ 25/11–25/12; bốn cửa sổ `[10/11,20/11)`, `[25/11,05/12)`, `[01/11,01/12)`, `[01/12,01/01)`. Kết quả gọi chung bằng kết quả gọi từng cửa sổ. Thêm một kỳ `IsDeleted = true` và khẳng định kết quả không đổi.

- [ ] **Step 2: Chạy, thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RevenueStatsTabTests|FullyQualifiedName~RevenueStatisticsServiceTests"`
Expected: không biên dịch được vì thiếu `CalculateWithClosedPeriodsAsync`. Khi tạm bỏ test đó, hai test `CreatorFund_ClosedPeriod_*` FAIL; `CreatorFund_PlanFilter_IgnoresStoredFund` PASS (giữ hành vi cũ).

- [ ] **Step 3: Viết `CalculateWithClosedPeriodsAsync`**

Danh sách cửa sổ rỗng trả danh sách rỗng. Tải các kỳ chưa xoá giao với khoảng `[min From, max ToExclusive)` một lần, xếp theo `PeriodStart`. Với từng cửa sổ, chạy đúng vòng `cursor` của hàm cũ, nhưng thay vì tính ngay thì gom đoạn chưa chốt vào một danh sách kèm số thứ tự cửa sổ. Gọi `CalculateManyAsync(..., includePlan: null)` một lần cho danh sách đó rồi cộng về cửa sổ tương ứng. Phần kỳ chốt giữ nguyên phép `(long)((decimal)fund * overlapDays / periodDays)`.

- [ ] **Step 4: Nối hai nơi dùng**

- `RevenueStatisticsService`: xoá `CalculateCreatorFundAsync`, gọi hàm mới với một cửa sổ.
- `AdminStatisticsService.Revenue`: đưa `useRetainedFund` lên trước chỗ tính `fundValues`. `useRetainedFund` đúng thì gọi hàm mới, sai thì giữ `CalculateManyAsync(includePlan)`. `SummarizeAsync` luôn đọc từ từ điển đã tính; bỏ nhánh gọi `CalculateAsync` khi `currentFund` là null và cho tham số này bắt buộc. `CalculateByPlanAsync` không đổi.

- [ ] **Step 5: Chạy lại lệnh ở Step 2 và nhóm Tác giả**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~AdminStatistics|FullyQualifiedName~BusinessReports|FullyQualifiedName~CreatorStatistics"`
Expected: PASS hết, không sửa kỳ vọng test cũ.

---

### Task 2: Phần trăm thay đổi khi kỳ trước âm

**Việc này làm gì (nói dễ hiểu):** Khi kỳ trước lỗ, trang đang báo ngược: lỗ ít đi lại hiện mũi tên giảm màu đỏ. Task này sửa phép chia để lỗ ít đi là tăng, lỗ nhiều hơn là giảm.

**Cần thêm / còn thiếu:**
- Đã có: `StatBuckets.ChangePercent` và test `ChangePercent_Cases`.
- Cần thêm: chia cho giá trị tuyệt đối của kỳ trước.
- Còn thiếu / ngoài phạm vi: không có.

**Files:** Modify `B/AdminStatistics/StatBuckets.cs:84`; Test `BT/AdminStatistics/StatBucketsTests.cs`

- [ ] **Step 1: Thêm dữ liệu vào `ChangePercentData`**

```csharp
{ -86900m, -158000m, 45.0m },
{ -150m, -100m, -50.0m },
{ 50m, -100m, 150.0m },
{ -50m, 100m, -150.0m },
```

- [ ] **Step 2:** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ChangePercent_Cases"`. Expected: 3 dòng có kỳ trước âm FAIL.
- [ ] **Step 3:** Đổi mẫu số thành `Math.Abs(previous.Value)`; giữ quy tắc null và làm tròn 1 chữ số.
- [ ] **Step 4:** Chạy lại. Expected: PASS.

---

### Task 3: Tên tác giả trong "Truyện được đọc nhiều nhất"

**Việc này làm gì (nói dễ hiểu):** Danh sách có nhiều truyện trùng tên nên không phân biệt được. Task này trả thêm tên tác giả. Truyện phụ huynh chia sẻ chỉ ghi "Phụ huynh", vì Moderator cũng xem danh sách này.

**Cần thêm / còn thiếu:**
- Đã có: `ModerationQueuePolicy.DisplayName(UserAccount?)`, `StoryService.CommunityParentAuthorName`.
- Cần thêm: trường `AuthorName`.
- Còn thiếu / ngoài phạm vi: phần hiển thị ở Task 8.

**Files:** Modify `B/AdminStatistics/DTOs/AdminStatisticsDtos.cs:5`, `B/AdminStatistics/Services/AdminStatisticsService.Learning.cs:84-118`; Test `BT/AdminStatistics/LearningStatsTabTests.cs`

**Interfaces:** Produces `TopStoryDto.AuthorName : string?` (JSON `authorName`).

- [ ] **Step 1: Viết test fail** `TopStories_AuthorName`

```csharp
[Theory]
[InlineData(StoryScope.Creator, UserRole.ContentCreator, "Lan Anh", "lananh", "Lan Anh")]
[InlineData(StoryScope.Creator, UserRole.ContentCreator, "  ", "lananh", "lananh")]
[InlineData(StoryScope.Creator, UserRole.User, "Tên Thật", "phuhuynh1", "Phụ huynh")]
[InlineData(StoryScope.Parent, UserRole.User, "Tên Thật", "phuhuynh1", null)]
public async Task TopStories_AuthorName(StoryScope scope, UserRole role, string fullName, string username, string? expected)
{
    var author = _store.Seed(new UserAccount { Id = 9, Role = role, FullName = fullName, Username = username });
    Read(story: new Story { Id = 1, Scope = scope, AuthorUserId = author.Id });
    Assert.Equal(expected, Assert.Single((await Service().GetLearningAsync(Query())).TopStories).AuthorName);
}
```

Thêm `TopStories_MissingAuthor_ReturnsNull`: truyện `Scope = Creator`, `AuthorUserId = 99`, không seed tài khoản → `null`.

- [ ] **Step 2:** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~LearningStatsTabTests"`. Expected: lỗi biên dịch, thiếu `AuthorName`.
- [ ] **Step 3:** Lấy top 10 trước, rồi đọc `UserAccount` của các `AuthorUserId` đó bằng **một** lần `FindAsync`. Gán tên theo thứ tự: `Scope != Creator` → `null`; vai trò `User` → `CommunityParentAuthorName`; còn lại → `ModerationQueuePolicy.DisplayName`. Không trả tên thật trong bất kỳ trường nào khác.
- [ ] **Step 4:** Chạy lại. Expected: PASS.

---

### Task 4: Tài liệu và kiểm tra toàn backend

**Việc này làm gì (nói dễ hiểu):** Cập nhật tài liệu để người đọc API biết số quỹ lấy từ đâu, rồi chạy toàn bộ kiểm tra. Claude viết phần tài liệu.

**Cần thêm / còn thiếu:**
- Đã có: mô tả ở hai tài liệu dưới.
- Cần thêm: các câu mô tả hành vi mới.
- Còn thiếu / ngoài phạm vi: không có.

**Files (repo backend):** `docs/API_FRONTEND_ACTOR_FLOWS.md` (AD2, dòng 563–611), `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md` (mục 6.1, dòng 412–421), `docs/superpowers/specs/2026-12-11-admin-revenue-platform-profit-design.md`

- [ ] **Step 1:** AD2 ghi: `changePercent` chia cho giá trị tuyệt đối của kỳ trước; `topStories[].authorName` và quy tắc ẩn tên phụ huynh; quỹ tab Doanh thu lấy số đã chốt, trừ khi lọc gói; bỏ dòng về khối "Cần xử lý".
- [ ] **Step 2:** Mục 6.1 ghi tab Doanh thu dùng cùng quy tắc. Spec 11/12 thêm một dòng đầu file trỏ tới mục 4.1 của spec mới.
- [ ] **Step 3:** `dotnet build StoryPlatform.slnx` và `dotnet test tests/StoryPlatform.UnitTests`. Expected: build 0 lỗi, test PASS hết.

---

### Task 5: Điểm phần trăm và thanh tab tự cuộn

**Việc này làm gì (nói dễ hiểu):** Tỉ lệ mua lại từ 27% lên 54,5% đang hiện "tăng 101,9%", dễ hiểu sai. Task này đổi thành "27,5 điểm". Trên điện thoại, tab đang mở cũng tự cuộn vào khung nhìn.

**Cần thêm / còn thiếu:**
- Đã có: `KpiCard`, `changeState`, `StatTabs`.
- Cần thêm: chế độ điểm phần trăm; cuộn thanh tab.
- Còn thiếu / ngoài phạm vi: thẻ ở màn Creator và chia sẻ cộng đồng giữ nguyên `%`.

**Files:** Modify `app/components/stats/KpiCard.tsx`, `app/components/stats/StatTabs.tsx`, `app/styles/components/stats/StatTabs.css`, `S/statLabels.ts`, `S/StatsSeriesSection.tsx`; Test `tests/unit/components/kpiCard.test.tsx`; Create `tests/unit/components/statTabs.test.tsx`

**Interfaces:**
- `changeState(metric: StatMetric, points = false)`; `KpiCard` thêm prop `points?: boolean`
- `statLabels.ts`: `export const POINT_KEYS = new Set(['repeatRate', 'approvalRate', 'quizAccuracy'])`
- `StatTabs.tsx`: `export function tabScrollLeft(list: { scrollLeft: number; clientWidth: number }, tab: { offsetLeft: number; offsetWidth: number }): number`

- [ ] **Step 1: Viết test fail**

```tsx
it.each([
  [54.5, 27, 101.9, 'up', '27,5 điểm'],
  [40, 50, -20, 'down', '10,0 điểm'],
  [50, 50, 0, 'flat', '0,0 điểm'],
  [40, 0, null, 'new', 'Mới'],
  [40, null, null, 'none', '—'],
])('tỉ lệ %s so với %s hiện điểm phần trăm', (value, previous, changePercent, kind, text) => {
  expect(changeState({ value, previous, changePercent }, true)).toEqual({ kind, text });
});

it('đọc mức thay đổi theo điểm phần trăm', () => {
  const html = renderToStaticMarkup(<KpiCard {...props} points metric={{ value: 54.5, previous: 27, changePercent: 101.9 }} />);
  expect(html).toContain('tăng 27,5 điểm phần trăm so với');
});
```

`statTabs.test.tsx`:

```tsx
it.each([
  [{ scrollLeft: 0, clientWidth: 300 }, { offsetLeft: 500, offsetWidth: 100 }, 300],   // khuất phải
  [{ scrollLeft: 400, clientWidth: 300 }, { offsetLeft: 100, offsetWidth: 100 }, 100], // khuất trái
  [{ scrollLeft: 0, clientWidth: 300 }, { offsetLeft: 50, offsetWidth: 100 }, 0],      // đang thấy
])('cuộn vừa đủ để thấy tab đang chọn', (list, tab, expected) => {
  expect(tabScrollLeft(list, tab)).toBe(expected);
});
```

- [ ] **Step 2:** `npx vitest run tests/unit/components/kpiCard.test.tsx tests/unit/components/statTabs.test.tsx`. Expected: FAIL.
- [ ] **Step 3: Sửa code**
  - `changeState`: `points` chỉ có tác dụng khi `previous !== null && previous !== 0`; tính `value − previous`, làm tròn 1 chữ số rồi mới xét hướng.
  - `StatsTabResults` truyền `points={POINT_KEYS.has(key)}`.
  - `StatTabs`: giữ node bằng `useState`, dùng `useEffect` theo `[node, value, items.length]`; tìm `[aria-selected="true"]` và gán `node.scrollLeft`. **Không** dùng `useRef` (nhiều test giả lập React chỉ có `useState`/`useEffect`) và không dùng `scrollIntoView` (làm cuộn cả trang). CSS thêm `position: relative` cho `.stat-tabs` trong `app/styles/components/stats/StatTabs.css` để `offsetLeft` tính từ thanh tab.
- [ ] **Step 4:** Chạy lại Step 2 và `npx vitest run tests/unit/staff tests/unit/features/community-share`. Expected: PASS.

---

### Task 6: Biểu đồ doanh thu không bị cắt

**Việc này làm gì (nói dễ hiểu):** Biểu đồ đang vẽ cứng 760px nên màn hẹp mất các ngày cuối. Task này cho biểu đồ co theo khung, và đưa dòng chú thích lên trên để không che cột.

**Cần thêm / còn thiếu:**
- Đã có: cách đo bề rộng của `SeriesChart`.
- Cần thêm: hàm bố cục thử được, dòng chú thích riêng.
- Còn thiếu / ngoài phạm vi: không đổi `SeriesChart`.

**Files:** Modify `app/components/stats/RevenueTransactionsChart.tsx`, `app/styles/components/stats/SeriesChart.css`; Test `tests/unit/components/revenueTransactionsChart.test.tsx`

**Interfaces:** `export function revenueChartLayout(width: number, points: RevenueTransactionPoint[]): { left; right; step; barWidth; labelStride; revenueMax; transactionsMax; defaultIndex }` (đều là `number`)

- [ ] **Step 1: Viết test fail**

```tsx
const month = Array.from({ length: 30 }, (_, i) => {
  const day = `2026-11-${String(i + 1).padStart(2, '0')}`;
  return { bucketStart: day, bucketEnd: day, revenue: i === 20 ? 900000 : 1000, paidTransactions: i % 6 };
});

it.each([300, 375, 760, 1200])('ở %ipx mọi cột và trục phải nằm trong khung', (width) => {
  const l = revenueChartLayout(width, month);
  expect(l.left).toBeGreaterThanOrEqual(0);
  expect(l.left + 30 * l.step).toBeCloseTo(l.right);
  expect(l.right + 46).toBeLessThanOrEqual(width);
  expect(l.barWidth).toBeLessThanOrEqual(l.step);
});

it('chọn sẵn ngày doanh thu cao nhất, hòa thì ngày sớm nhất', () => {
  expect(revenueChartLayout(760, month).defaultIndex).toBe(20);
  expect(revenueChartLayout(760, month.map((p) => ({ ...p, revenue: 0 }))).defaultIndex).toBe(0);
});

it.each([[0, 4], [1, 4], [5, 8], [12, 12]])('trục giao dịch chia số nguyên khi cao nhất là %i', (max, top) => {
  expect(revenueChartLayout(760, [{ ...month[0], paidTransactions: max }]).transactionsMax).toBe(top);
});

it('dòng chú thích nằm ngoài vùng vẽ', () => {
  const html = renderToStaticMarkup(<RevenueTransactionsChart points={month} groupBy="day" />);
  expect(html).not.toContain('series-chart-tooltip');
  expect(html).toMatch(/class="revenue-transactions-readout"[^>]*>21\/11\/2026: 900\.000 đ/);
  expect(html.indexOf('revenue-transactions-readout')).toBeLessThan(html.indexOf('<svg'));
});
```

- [ ] **Step 2:** `npx vitest run tests/unit/components/revenueTransactionsChart.test.tsx`. Expected: FAIL.
- [ ] **Step 3: Sửa code**
  - `left = Math.min(76, width / 3)`, `right = width - 46`, `barWidth = Math.min(64, step * 0.56)`, `labelStride = Math.max(1, Math.ceil(62 / step))`.
  - `transactionsMax = 4 * Math.max(1, Math.ceil(max / 4))` để hai trục cùng 4 khoảng và không có số lẻ. `revenueMax` giữ `niceMaximum`.
  - Đo bề rộng như `SeriesChart` (`useState` node, `useEffect` + `ResizeObserver`, mặc định 760).
  - Thêm `onClick` cùng `onFocus`, `onMouseEnter`. `activeIndex` vượt số điểm mới thì về `defaultIndex`.
  - Thay tooltip nổi bằng `<p className="revenue-transactions-readout" aria-hidden="true">` giữa chú giải và vùng vẽ; `min-height` đủ 2 dòng để không giật khi đổi ngày.
- [ ] **Step 4:** Chạy lại. Expected: PASS, kể cả hai test cũ của file.

---

### Task 7: Không giấu dữ liệu và gọn tab Doanh thu, Chi phí AI

**Việc này làm gì (nói dễ hiểu):** Báo cáo nội dung và tiền còn nợ tác giả vẫn hiện dù các thẻ chính bằng 0. Tab Doanh thu bỏ khối lặp và khối không theo bộ lọc. Phần lượt AI chuyển sang tab Chi phí AI.

**Cần thêm / còn thiếu:**
- Đã có: `RevenueTransactionHealth`, `RevenuePlanTable`, `RevenueCreatorPayouts` theo đúng bộ lọc.
- Cần thêm: `hasOtherData`, vùng `footer`, khối lượt AI riêng.
- Còn thiếu / ngoài phạm vi: không thêm thẻ KPI "Báo cáo nội dung".

**Files:**
- Modify trong `S/`: `StatsSeriesSection.tsx`, `AiSafetyStatsTab.tsx`, `RevenueStatsTab.tsx`, `RevenuePlanTable.tsx`, `RevenueTransactionHealth.tsx`, `RevenueCreatorPayouts.tsx`, `FinanceFacts.tsx`, `AiCostStatsTab.tsx`, `AiCostBudgetPanel.tsx`, `statLabels.ts`
- Modify: `app/styles/features/staff/admin-statistics/AdminStatistics.css`
- Test: `tests/unit/staff/{aiSafetyStatsTab,revenueStatsTab,financeFacts,aiCostStatsTab}.test.tsx`

**Interfaces:**
- `StatsTabResults` thêm `hasOtherData?: boolean` và `footer?: ReactNode`. `footer` nằm sau lưới, hiện cả khi trạng thái trống.
- `FinanceFacts.tsx`: `AiCreditFacts({ revenue }: { revenue: RevenueStatisticsDto })`, `AiCreditFactsBlock({ range })`; xoá `RevenueFacts`, `RevenueFactsBlock`, prop `totals`.
- `SUMMARY_LABEL.creatorFund = 'Quỹ tác giả'`.

- [ ] **Step 1: Viết test fail**
  - `aiSafetyStatsTab`: `render` nhận thêm `{ created, reports, byReportReason }`, mặc định `140`, `2`, `[]`. Test mới: KPI bằng 0, `reports: 1`, một dòng lý do → có `Lý do báo cáo nội dung`, không có `Chưa có dữ liệu trong kỳ này`. Test trạng thái trống cũ đổi thành `created: 0, reports: 0`. Test nhãn: `Cleared` → `Cho qua sau kiểm tra`, `Blocked` → `Chặn sau kiểm tra`.
  - `revenueStatsTab`: KPI bằng 0 và `outstandingBalanceVnd: 80000` → có `Số dư còn nợ`. Mọi tab: không có `Theo gói` (tiêu đề biểu đồ), có `Theo loại gói` và `Chi tiết theo gói`. `buyingParents = 11`, `repeatBuyingParents = 6` → `6 trên 11 phụ huynh đã mua từ 2 lần`. Bảng gói có ghi chú ở spec 4.1. Dòng phụ quỹ theo spec mục 5, có và không có bộ lọc gói. "Chi tiết theo gói" đứng trước "Tình trạng giao dịch".
  - `financeFacts`: thay hai test của `RevenueFacts` bằng một test `AiCreditFacts`: có `Tổng lượt AI đã cấp`, `Lượt AI đã dùng`, `Lượt đã cấp theo nguồn`, `Không áp dụng bộ lọc phạm vi.`; không có `Giao dịch`, `Trích quỹ Gói Đọc`.
  - `aiCostStatsTab`: `vi.mock` `FinanceFacts` để `AiCreditFactsBlock` trả `<div>Khối lượt AI</div>`; khối này hiện cả khi KPI bằng 0. Cấu hình có `Ngân sách: 250.000 token / lượt`, không còn `đ / 1 triệu token`; một giá bằng 0 → `Còn đơn giá chưa nhập`; đủ giá → không có dòng đó; trường giá media thiếu (`undefined`) không tính là chưa nhập.
- [ ] **Step 2:** `npx vitest run tests/unit/staff/aiSafetyStatsTab.test.tsx tests/unit/staff/revenueStatsTab.test.tsx tests/unit/staff/financeFacts.test.tsx tests/unit/staff/aiCostStatsTab.test.tsx`. Expected: FAIL.
- [ ] **Step 3: Sửa trạng thái trống**
  - `empty = data && !hasOtherData && isAllZero(data.summary, keys)`.
  - AI & an toàn và Doanh thu truyền `hasOtherData` theo spec 4.2. Doanh thu xét mọi trường số của `transactionHealth` trừ `paymentSuccessRate`, và mọi trường của `creatorPayouts`; thiếu khối thì coi là không có.
- [ ] **Step 4: Gọn Doanh thu và Chi phí AI** theo spec mục 5
  - Doanh thu: thứ tự `RevenuePlanTable` → `RevenueTransactionHealth` (đổi lớp sang `admin-stats-full`) → `RevenueCreatorPayouts`. Bỏ `RevenueFactsBlock` và `summaryLabels`.
  - Chi phí AI: `footer={<AiCreditFactsBlock range={props.filter.range} />}`. Bỏ `dl` và `priceText`.
  - CSS: `.admin-stats-fact-metrics .ce-stat-sub { grid-column: 2; }` (dòng phụ đang rơi vào cột biểu tượng nên đẩy số ra xa). Xoá rule `.admin-ai-budget-settings dl` và `dt`.
- [ ] **Step 5: Đổi kỳ vọng test cũ, chỉ các test sau**
  - `aiCostStatsTab`: "chưa nhập giá thì nhắc nhập giá…", "hiện cấu hình hiện tại", "cấu hình hiện tại có thêm 3 giá media…". Các test khác giữ nguyên, kể cả test bấm nút sửa giá qua `side`/`notice`.
  - `revenueStatsTab`: test về khối "Theo gói", nhãn và dòng phụ quỹ; đổi mock `FinanceFacts` cho đúng tên mới.
- [ ] **Step 6:** Chạy lại Step 2. Expected: PASS.

---

### Task 8: Toàn cảnh, Bé học tập và Tác giả

**Việc này làm gì (nói dễ hiểu):** Toàn cảnh bỏ phần đã có ở nơi khác. Bé học tập ghi tên tác giả và chia phần trăm đúng. Tab Tác giả nói rõ thẻ nào không theo bộ lọc và cho xem thu nhập đã chốt trên điện thoại.

**Cần thêm / còn thiếu:**
- Đã có: `RankedBars` nhận `shareTotal`; dữ liệu `closedEarningsVnd`, `unclosedEstimatedEarningsVnd`.
- Cần thêm: dùng `authorName`; các dòng phụ.
- Còn thiếu / ngoài phạm vi: việc đang chờ xem ở trang Tổng quan và menu.

**Files:**
- Modify trong `S/`: `OverviewStatsTab.tsx`, `FinanceFacts.tsx`, `LearningStatsTab.tsx`, `CreatorsStatsTab.tsx`, `CreatorStatsTable.tsx`, `statLabels.ts`
- Modify: `app/types/adminStatistics.ts:129`, `app/features/staff/staffStyles.ts:49`, `AdminStatistics.css`
- Delete: `app/components/stats/AttentionList.tsx`, `app/styles/components/stats/AttentionList.css`, `tests/unit/components/attentionList.test.tsx`
- Test: `tests/unit/staff/{overviewStatsTab,financeFacts,learningStatsTab,creatorsStatsTab,adminTodoLinks}.test.tsx`

**Interfaces:**
- Consumes: `authorName` (Task 3), `SUMMARY_LABEL.creatorFund` (Task 7).
- Produces: `TopStory.authorName?: string | null`; `AccountFacts({ accounts })` không còn `skipActive`.

- [ ] **Step 1: Viết test fail**
  - `overviewStatsTab`: không có `Cần xử lý` và `Đơn đăng ký Creator chờ duyệt`, ở cả kỳ có và không có số liệu; bỏ mock `adminTodo`.
  - `financeFacts`: `AccountFacts` có `Tổng phụ huynh`, `Bị khoá`, `Hồ sơ bé`; không có `Đăng ký mới`, `Đang hoạt động`.
  - `learningStatsTab`: `{ title: 'Ếch con', scope: 'Creator', authorName: 'Lan Anh' }` → `Ếch con · Lan Anh`; `scope: 'Parent'`, `authorName: null` → `Ếch con · Truyện gia đình`; thiếu `authorName` hoặc rỗng với `scope: 'Creator'` → đúng `<span>Ếch con</span>`. `completedReadings = 200` trong summary và một truyện 50 lượt → `25,0 %`. Độ tuổi hiện `6-8 tuổi` và `1.158` trong `RankedBars`.
  - `creatorsStatsTab`: nhãn `Quỹ tác giả`; hai thẻ có `Toàn hệ thống, không theo bộ lọc tác giả`; ô Thu nhập có chữ `Đã chốt 200.000 đ · Ước tính 50.000 đ`, không có `title`; thiếu một số thì không có `Đã chốt`.
  - `adminTodoLinks`: bỏ dòng `Thống kê` và import `AttentionList`.
- [ ] **Step 2:** `npx vitest run tests/unit/staff`. Expected: FAIL ở các test mới.
- [ ] **Step 3: Sửa code** theo spec mục 5
  - Bé học tập: `side` gồm "Điểm quiz mỗi lượt đọc" rồi "Lượt đọc hoàn thành theo độ tuổi" (`sort={false}`, nhãn `AGE_BAND_CHIP(label)`). `shareTotal={data.summary.completedReadings?.value}`. Xoá CSS `.admin-stats-age-bands`.
  - Tác giả: dòng phụ của hai thẻ luôn có, kể cả khi thiếu `totalCreators`/`partnerCreators` (hiện cả `subtitles` phụ thuộc hai số này); dòng phụ "Lượt đọc hợp lệ" giữ nguyên. Dòng thu nhập là `<small className="sub">` sau số tiền.
  - Giữ `app/features/staff/adminTodo.ts`.
- [ ] **Step 4: Đổi kỳ vọng test cũ, chỉ các test sau:** `learningStatsTab` "hiện đủ mười truyện…" (nhãn thêm ` · Truyện gia đình`) và "…trên chip độ tuổi"; `creatorsStatsTab` nhãn KPI và hai test tooltip thu nhập; `overviewStatsTab` hai test nhắc "Cần xử lý"; `financeFacts` test khối Tài khoản.
- [ ] **Step 5:** Chạy lại Step 2, rồi tìm `AttentionList` và `skipActive` trong `app` và `tests`. Expected: test PASS, tìm không ra kết quả.

---

### Task 9: Kiểm tra toàn bộ và xem trên app thật

**Việc này làm gì (nói dễ hiểu):** Chạy mọi kiểm tra tự động, rồi mở app xem đúng những chỗ đã báo lỗi.

**Cần thêm / còn thiếu:**
- Đã có: DB local có đủ dữ liệu để thử lại 5 lỗi.
- Cần thêm: không có code mới.
- Còn thiếu / ngoài phạm vi: tab Chi phí AI chưa có dữ liệu local nên phần số liệu chỉ kiểm bằng test.

- [ ] **Step 1:** Trong `src`: `npx vitest run tests`, `npx tsc --noEmit`, `npm run lint`, `npm run build`. Expected: PASS hết. So lỗi lint với `origin/main`: không thêm lỗi mới.
- [ ] **Step 2:** Bật backend bằng code mới ở cổng 5261 và frontend ở 3000. Người dùng tự đăng nhập admin. Mở `/staff/business`:

| Kiểm | Kỳ vọng |
|---|---|
| 30 ngày, tab Doanh thu và Tác giả | Quỹ tác giả bằng nhau |
| 13–19/12, tab AI & an toàn | Thấy 1 báo cáo ngày 18/12 |
| Doanh thu ở 1280px và 375px | Đủ ngày cuối và trục giao dịch; chú thích không che cột |
| 7 ngày, Lợi nhuận | Lỗ ít hơn kỳ trước hiện ▲ xanh |
| Lọc Gói Đọc, toàn thời gian | Chỉ một số giao dịch đã trả (trước đây 12 và 142) |
| `?tab=creators` ở 375px | Tab "Tác giả" nằm trong khung nhìn |
| Moderator, tab Bé học tập | Truyện phụ huynh chia sẻ ghi "Phụ huynh" |

- [ ] **Step 3:** Xem lại 7 tab ở theme sáng và tối, và popup báo cáo đã lưu (không đổi).
- [ ] **Step 4:** Tắt server đã bật. `git status` ở hai repo chỉ có file trong plan. Báo cáo theo mẫu Created / Modified / Deleted / Tests / Notes.
