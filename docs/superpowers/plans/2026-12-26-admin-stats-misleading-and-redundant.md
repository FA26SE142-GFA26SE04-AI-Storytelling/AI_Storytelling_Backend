# Thống kê Admin: sửa 3 chỗ gây hiểu sai và bỏ khối dư — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Trang Thống kê của Admin chỉ gọi là lỗi khi có sự cố thật, chỉ so sánh khi so được, và không lặp số.

**Architecture:** Backend đổi cách đếm ở tab Lỗi AI và AI & an toàn, và không trả kỳ trước cho số hiện tại. Frontend có một quy tắc chung cho phần so sánh (`metric.previous !== null`), rồi bỏ khối lặp ở từng tab.

**Tech Stack:** .NET 10 / xUnit; Next.js 16, React 19, TypeScript, Vitest.

**Spec:** `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-26-admin-stats-misleading-and-redundant-design.md`

## Global Constraints

- Không đổi route, schema, migration, DTO. Không xoá field khỏi API hay khỏi `types/adminStatistics.ts`.
- Không thêm chỉ số mới. Không sửa báo cáo đã lưu, thống kê của creator và phụ huynh.
- Không đổi luồng kiểm duyệt hay bộ lọc an toàn; chỉ đổi cách thống kê.
- Không trả hoặc hiện nội dung bị chặn, tên bé, tên phụ huynh.
- Chữ hiển thị bằng tiếng Việt. Màu, cỡ chữ chỉ dùng token trong `styles/tokens.css`. Import bằng `@/app/...` hoặc `./`, không dùng `../`.
- Đọc `src/AGENTS.md` và tài liệu Next trong `node_modules/next/dist/docs/` trước khi sửa frontend.
- Nhánh mới từ `origin/main` ở từng repo. **Không commit, push hay tạo PR.**
- Không đọc hay in `appsettings.*.json`, `.env`, connection string.
- Không tạo và không xoá file code. Chỉ đổi kỳ vọng test cũ ở nơi plan ghi rõ; test cũ khác hỏng thì dừng và báo.

## Review Focus

1. Truyện phụ huynh tải lên bị chặn: phải thấy ở tab AI & an toàn, kể cả khi lọc phạm vi (Task 1).
2. AI từ chối vẽ hoặc truyện AI viết ra không an toàn: vẫn là lỗi, không bị bỏ nhầm (Task 1).
3. Kỳ trước bằng 0 thật (không phải null): vẫn hiện "Mới" (Task 3).
4. Admin chưa nhập đơn giá: vẫn xem được token theo việc (Task 7).
5. Màn hẹp dưới 768px: 3 thẻ không để hở ô (Task 4, Task 8).

## Thứ tự

Backend 1 → 2. Frontend 3 → 4 → 5 → 6 → 7. Hai repo làm song song được. Task 8 làm cuối, cần cả hai.

`B` = `AI_Storytelling_Backend/src/Core/StoryPlatform.Application/Features/AdminStatistics`, `BT` = `AI_Storytelling_Backend/tests/StoryPlatform.UnitTests/Features/AdminStatistics`. Đường dẫn frontend tính từ `AI_Storytelling_Frontend/src`; `S` = `app/features/staff/admin-statistics`, `T` = `tests/unit`.

---

### Task 1: Yêu cầu bị chặn chuyển từ "lỗi" sang "an toàn"

**Việc này làm gì (nói dễ hiểu):** Khi người dùng nhập ý tưởng không phù hợp và bị chặn, hệ thống đang chạy đúng. Task này không đếm các lần đó là lỗi AI nữa, và bảo đảm chúng vẫn được đếm đủ ở tab AI & an toàn, kể cả truyện phụ huynh tải lên.

**Cần thêm / còn thiếu:**
- Đã có: thẻ "Yêu cầu bị chặn tự động", nhưng chỉ đếm truyện AI.
- Cần thêm: thẻ này đếm cả truyện tải lên; tab Lỗi AI bỏ request `InputBlocked`.
- Còn thiếu / ngoài phạm vi: số đang chờ duyệt, tỉ lệ lỗi AI.

**Files:**
- Modify: `B/Services/AdminStatisticsService.AiErrors.cs` (`LoadAiErrorsAsync`), `B/Services/AdminStatisticsService.AiSafety.cs`
- Test: `BT/AiErrorStatsTabTests.cs`, `BT/AiSafetyStatsTabTests.cs`

**Interfaces:**
- Produces: `summary.totalErrors` và mọi số của `ai-errors` không gồm `InputBlocked`; `summary.guardrailBlocked` và `series[].values.guardrailBlocked` gồm mọi nguồn truyện.

- [ ] **Step 1: Test mới cho tab Lỗi AI**

```csharp
[Fact]
public async Task BlockedInput_IsNotAnError_ButBlockedOutputIs()
{
    AddStory(1);
    Request(1, GenerationInputStatus.InputBlocked, "BLOCKED_TERM");
    Request(1, GenerationInputStatus.InputBlocked, "BLOCKED_TERM", at: Day.AddDays(-1));
    Request(1, GenerationInputStatus.InputCheckFailed, "INPUT_GUARDRAIL_UNAVAILABLE");
    Job(1, GenerationJobOperation.GenerateContent, "CONTENT_SAFETY_BLOCKED", source: GenerationFailureSource.User);
    Job(1, GenerationJobOperation.GrayZoneCheck, "GRAY_ZONE_BLOCKED");

    var result = await GetStats(compare: true);

    Assert.Equal((3m, 0m), (result.Summary["totalErrors"].Value, result.Summary["totalErrors"].Previous));
    Assert.Equal(3m, Assert.Single(result.Series).Values["totalErrors"]);
    Assert.Equal(3m, result.BySource.Sum(row => row.Value));
    Assert.Equal(3m, result.ByStep.Sum(row => row.Value));
    Assert.Equal([("content", "blockedContent"), ("idea", "providerUnavailable"), ("safetyCheck", "blockedContent")],
        result.Rows.Select(row => (row.Step, row.Category)).OrderBy(row => row.Step, StringComparer.Ordinal));
}
```

- [ ] **Step 2: Đổi kỳ vọng ở `BT/AiSafetyStatsTabTests.cs`**
  - `GuardrailBlocked_OnlyBlockOnAiStories` đổi tên thành `GuardrailBlocked_CountsEverySource_PipelineOnlyAi`; `guardrailBlocked` từ `1m` thành `2m`; `Pipeline[0]` giữ `3m`.
  - `ScopesFilter_AppliesToStoriesRequestsAndReviews`: thêm `AddRequest(manual, "Block");`. `guardrailBlocked` thành `2m`; `Pipeline[0]` giữ `1m`.
  - Thêm test request mà truyện không còn:

```csharp
[Fact]
public async Task GuardrailBlocked_MissingStory_CountsOnlyWithoutScopeFilter()
{
    _store.Seed(new StoryGenerationRequest { StoryId = 99, CreatedAt = Day, GuardrailDecision = "Block" });

    Assert.Equal(1m, (await GetStats()).Summary["guardrailBlocked"].Value);
    Assert.Equal(0m, (await GetStats(scopes: [StoryScope.Parent])).Summary["guardrailBlocked"].Value);
}
```

- [ ] **Step 3: Chạy, phải thất bại**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~AiErrorStatsTabTests|FullyQualifiedName~AiSafetyStatsTabTests"`
Expected: FAIL ở 4 test của Step 1 và 2, vì số đếm còn theo quy tắc cũ.

- [ ] **Step 4: Sửa `LoadAiErrorsAsync`**
  - Truy vấn `requests` chỉ lấy `Status == GenerationInputStatus.InputCheckFailed`.
  - Bỏ biến `blocked`; request luôn dùng `AiErrorCategory.Of(request.ReasonCode)` và `GenerationFailureSource.System`.

- [ ] **Step 5: Sửa `GetAiSafetyAsync`**
  - Thêm `scopedRequests` theo đúng mẫu của `scopedReports`: `requests.Where(request => !filterByScope || storiesById.ContainsKey(request.StoryId))`.
  - `guardrailBlocked` đếm trên `scopedRequests`. `aiRequests` chỉ còn dùng cho `pipeline`.

- [ ] **Step 6: Đổi ba test cũ của tab Lỗi AI**
  - `EverySource_IsCountedWithItsStepUserAndTime`: request thành `InputCheckFailed` với mã `INPUT_CHECK_TIMEOUT`. Các kỳ vọng giữ nguyên.
  - `IdeaSource_BlockedIsUser_CheckFailedIsSystem`: đổi tên thành `IdeaSource_CheckFailedIsSystem`; bỏ request bị chặn; chỉ còn `("providerUnavailable", "system")`.
  - `Filters_ApplyToEveryNumber`: thay request bị chặn bằng `Job(2, GenerationJobOperation.GenerateContent, "CONTENT_SAFETY_BLOCKED", source: GenerationFailureSource.User)`. Các kỳ vọng giữ nguyên.

- [ ] **Step 7: Chạy lại lệnh ở Step 3**

Expected: PASS toàn bộ.

---

### Task 2: "Truyện đang công khai" không có kỳ trước, và cập nhật tài liệu

**Việc này làm gì (nói dễ hiểu):** Số truyện đang công khai là số của lúc này, nên không thể so với tháng trước. Backend thôi trả số kỳ trước giả. Tài liệu API ghi lại các thay đổi của Task 1 và 2.

**Cần thêm / còn thiếu:**
- Đã có: `activeCreators` và `favorites` được xử lý đúng như vậy.
- Cần thêm: đưa `publishedStories` vào cùng nhóm; dòng tab Lỗi AI trong tài liệu AD2.
- Còn thiếu / ngoài phạm vi: lưu lại số truyện công khai theo ngày để so sánh thật.

**Files:**
- Modify: `B/Services/AdminStatisticsService.Creators.cs` (chỗ dựng `Summary`), `docs/API_FRONTEND_ACTOR_FLOWS.md` (AD2), `docs/superpowers/specs/2026-12-19-ai-error-statistics-design.md`
- Test: `BT/CreatorsStatsTabTests.cs`

**Interfaces:**
- Produces: `creators.summary.publishedStories.previous === null`.

- [ ] **Step 1: Thêm vào `Compare_SnapshotMetricsHaveNoPrevious`**

```csharp
Assert.Null(result.Summary["publishedStories"].Previous);
Assert.Null(result.Summary["publishedStories"].ChangePercent);
```

- [ ] **Step 2: Chạy, phải thất bại**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorsStatsTabTests"`
Expected: FAIL tại `publishedStories`.

- [ ] **Step 3: Thêm `"publishedStories"` vào mẫu `metric.Key is "activeCreators" or "favorites"`**

- [ ] **Step 4: Chạy lại lệnh ở Step 2.** Expected: PASS.

- [ ] **Step 5: Cập nhật tài liệu**
  - AD2, bảng tab: thêm dòng `Lỗi AI | GET /api/v1/AdminStatistics/ai-errors | scopes, steps, sources | bySource, byStep, rows`.
  - AD2, phần `summary`: `publishedStories` cũng luôn có `previous` null vì là số tại thời điểm xem.
  - AD2: `guardrailBlocked` gồm cả truyện phụ huynh tải lên, `pipeline` chỉ gồm truyện AI; `ai-errors` không tính yêu cầu bị chặn ở bước nhập.
  - Spec 19/12: thêm một dòng ngay dưới dòng trạng thái, ghi cập nhật 26/12/2026 và trỏ tới spec của plan này.

- [ ] **Step 6: Kiểm cả backend**

Run: `dotnet build StoryPlatform.slnx` và `dotnet test tests/StoryPlatform.UnitTests`
Expected: 0 cảnh báo, 0 lỗi; không có test thất bại.

---

### Task 3: Chỉ hiện so sánh khi có kỳ trước, "Mới" của lỗi là màu xấu

**Việc này làm gì (nói dễ hiểu):** "Toàn thời gian" không có kỳ trước để so, nên thẻ không ghi "Mới" hay "so với…" nữa. Ở các kỳ khác, một loại lỗi vừa xuất hiện sẽ có nhãn đỏ thay vì xanh.

**Cần thêm / còn thiếu:**
- Đã có: `KpiCard` có `showChange` và `invert`; biểu đồ tự ẩn kỳ trước khi không có dữ liệu.
- Cần thêm: không xin số kỳ trước khi xem toàn thời gian; quy tắc ẩn chung ở `StatsTabResults`; màu của nhãn "Mới".
- Còn thiếu / ngoài phạm vi: thống kê của creator vẫn giữ cách hiện hiện tại.

**Files:**
- Modify: `S/useAdminStats.ts`, `app/services/adminStatisticsService.ts`, `app/services/moderationStatisticsService.ts`, `S/StatsSeriesSection.tsx`, `app/components/stats/KpiCard.tsx`, `app/styles/components/stats/KpiCard.css`
- Test: `T/components/kpiCard.test.tsx`, `T/staff/adminStatistics.test.tsx`, `T/staff/overviewStatsTab.test.tsx`

**Interfaces:**
- Produces: `toCommonQuery(filter).compare === (filter.range.preset !== 'all')`; `StatsTabResults` tự ẩn phần so sánh khi `metric.previous === null`.

- [ ] **Step 1: Viết test**
  - `kpiCard.test.tsx`:

```tsx
it('"Mới" của chỉ số càng tăng càng xấu hiện màu xấu', () => {
  const metric = { value: 1, previous: 0, changePercent: null };
  expect(renderToStaticMarkup(<KpiCard {...props} metric={metric} invert />)).toContain('kpi-card-change--new is-bad');
  expect(renderToStaticMarkup(<KpiCard {...props} metric={metric} />)).not.toContain('is-bad');
  const css = readFileSync(new URL('../../../app/styles/components/stats/KpiCard.css', import.meta.url), 'utf8');
  expect(css).toMatch(/\.kpi-card-change--new\.is-bad\s*\{[^}]*color:\s*var\(--danger\)/);
});
```

  - `adminStatistics.test.tsx`, test "chuyển sang Toàn thời gian…": lần gọi cuối thành `{ ...period, compare: false }`. Các test khác vẫn đòi `compare: true`.
  - `overviewStatsTab.test.tsx`: thêm một test với `previousPeriod` có giá trị. Chỉ số có `previous: null` thì thẻ không có `kpi-card-change` và không có `so với`; chỉ số có `previous: 0, value: 5` thì có `Mới` và `so với`.

- [ ] **Step 2: Chạy, phải thất bại**

Run: `npx vitest run tests/unit/components/kpiCard.test.tsx tests/unit/staff/adminStatistics.test.tsx tests/unit/staff/overviewStatsTab.test.tsx`
Expected: FAIL ở 3 chỗ vừa thêm hoặc đổi.

- [ ] **Step 3: Sửa code**
  - `toCommonQuery`: `compare: range.preset !== 'all'` ở cả hai nhánh `groupBy`.
  - Hai service thống kê: bỏ `compare: true` ghi đè, gửi `compare` của nơi gọi. Test ở `T/services/adminStatisticsService.test.ts`.
  - `StatsTabResults`: thêm `showChange={data.summary[key].previous !== null}` cho `KpiCard`.
  - `KpiCard`: `color` là `is-bad` khi `change.kind === 'new' && invert`. Nhánh tăng/giảm giữ nguyên. `changeState` không đổi.
  - CSS: thêm `.kpi-card-change--new.is-bad { color: var(--danger); }` sau `.kpi-card-change--new`.

- [ ] **Step 4: Chạy lại lệnh ở Step 2, rồi `npx vitest run tests/unit/staff tests/unit/components`.** Expected: PASS.

---

### Task 4: Tab Lỗi AI và AI & an toàn

**Việc này làm gì (nói dễ hiểu):** Tab Lỗi AI còn 3 thẻ và một bảng, không lặp lại số của bảng. Hai tab ghi rõ yêu cầu bị chặn nằm ở đâu để Admin không tưởng bị mất số.

**Cần thêm / còn thiếu:**
- Đã có: bảng lỗi có cột Bước, Truyện và bộ lọc Bước.
- Cần thêm: bố cục 3 thẻ dùng chung; hai câu ghi chú.
- Còn thiếu / ngoài phạm vi: tỉ lệ lỗi trên tổng lần gọi AI.

**Files:**
- Modify: `S/AiErrorsStatsTab.tsx`, `S/AiSafetyStatsTab.tsx`, `app/styles/features/staff/admin-statistics/AdminStatistics.css`
- Test: `T/staff/aiErrorsStatsTab.test.tsx`, `T/staff/aiSafetyStatsTab.test.tsx`

**Interfaces:**
- Produces: class `admin-stats-three-cards`, truyền qua `gridClassName` của `StatsTabResults`. Task 5 dùng lại.

- [ ] **Step 1: Viết và đổi test**
  - `aiErrorsStatsTab`: "hiện đúng bốn KPI" thành "hiện đúng ba KPI": `['Lần lỗi', 'Người gặp lỗi', 'Lỗi hệ thống']`. HTML chứa `admin-stats-three-cards`, không chứa `Lỗi theo bước`, chứa `Yêu cầu bị chặn vì nội dung không phù hợp nằm ở tab AI &amp; an toàn.`
  - `aiSafetyStatsTab`: HTML chứa `Gồm cả truyện phụ huynh tải lên`, và vẫn chứa `trên 140 truyện AI tạo ra`.

- [ ] **Step 2: Chạy, phải thất bại**

Run: `npx vitest run tests/unit/staff/aiErrorsStatsTab.test.tsx tests/unit/staff/aiSafetyStatsTab.test.tsx`

- [ ] **Step 3: Sửa code**
  - `AiErrorsStatsTab`: `keys = ['totalErrors', 'affectedUsers', 'systemErrors']`; bỏ section `byStep`; thêm `gridClassName`; ghi chú đúng nguyên văn ở spec mục 4.1. `STEP_OPTIONS` vẫn dùng cho bộ lọc.
  - `AiSafetyStatsTab`: `subtitles` luôn có `guardrailBlocked`; `humanApproved` chỉ thêm khi có `created`.
  - CSS: `.admin-stats-three-cards > .kpi-card { grid-column: span 4; }` đặt cạnh quy tắc của `admin-stats-revenue-grid`. Trong `@media (width < 768px)`, sau quy tắc `span 6`: `.admin-stats-three-cards > .kpi-card:first-child { grid-column: 1 / -1; }`.

- [ ] **Step 4: Chạy lại lệnh ở Step 2.** Expected: PASS.

---

### Task 5: Tab Tác giả

**Việc này làm gì (nói dễ hiểu):** Tab Tác giả chỉ còn số về tác giả. Lượt AI của cả hệ thống đã có ở tab Chi phí AI nên bỏ khỏi đây.

**Cần thêm / còn thiếu:**
- Đã có: tổng lượt AI ở tab Chi phí AI; số đối tác ở dòng phụ thẻ đầu.
- Cần thêm: nhãn "Truyện đang công khai" và ghi chú thời điểm.
- Còn thiếu / ngoài phạm vi: lượt AI đã dùng theo nguồn và theo ngày không còn hiện ở tab nào (đã chấp nhận trong spec); số dư từng tác giả.

**Files:**
- Modify: `S/CreatorsStatsTab.tsx`, `S/statLabels.ts`
- Test: `T/staff/creatorsStatsTab.test.tsx`

**Interfaces:**
- Consumes: `admin-stats-three-cards` (Task 4); quy tắc ẩn so sánh (Task 3); `publishedStories.previous === null` (Task 2).

- [ ] **Step 1: Đổi test đầu tiên và test trạng thái rỗng**
  - Nhãn thẻ: `['Lượt đọc hợp lệ', 'Truyện đang công khai', 'Quỹ tác giả']`.
  - Có `Toàn hệ thống, không theo bộ lọc tác giả`: `[false, false, true]`. Sparkline: `[true, false, false]`.
  - Thẻ thứ hai chứa `Tính tại thời điểm xem`.
  - Cả tab không chứa `Theo cấp`, `Lượt AI đã dùng`, `Cấp dùng thử (tài khoản mới)`.
  - Phần bấm nút biểu đồ dùng `Truyện được tạo` thay cho `Lượt AI đã dùng`.
  - Đổi "bốn KPI" thành "ba KPI" trong tên hai test. Fixture giữ các trường API vẫn trả.

- [ ] **Step 2: Chạy, phải thất bại.** Run: `npx vitest run tests/unit/staff/creatorsStatsTab.test.tsx`

- [ ] **Step 3: Sửa code**
  - `keys = ['validReads', 'publishedStories', 'creatorFund']`; `metrics = ['validReads', 'storiesCreated']`.
  - Bỏ hai `RankedBars` `byTier` và `creditsUsedBySource`; bỏ subtitle `aiCreditsUsed`; thêm `publishedStories: 'Tính tại thời điểm xem'`; thêm `gridClassName`.
  - `statLabels.ts`: `publishedStories: 'Truyện đang công khai'`. Bỏ `aiCreditsUsed` khỏi `SUMMARY_LABEL` vì không còn nơi dùng.
  - Bỏ import `CREDIT_SOURCE_LABEL`. `CREATOR_TIER_LABEL` còn dùng cho bộ lọc.

- [ ] **Step 4: Chạy lại lệnh ở Step 2.** Expected: PASS.

---

### Task 6: Tab Doanh thu

**Việc này làm gì (nói dễ hiểu):** Bỏ khối "Theo loại gói" vì bảng bên dưới đã có đủ. Biểu đồ được rộng hết hàng.

**Cần thêm / còn thiếu:**
- Đã có: bảng "Chi tiết theo gói" có Loại gói và Doanh thu.
- Cần thêm: `StatsTabResults` chạy được khi không có khối bên cạnh.
- Còn thiếu / ngoài phạm vi: gói đang hoạt động, lợi nhuận sau chi phí AI.

**Files:**
- Modify: `S/StatsSeriesSection.tsx`, `S/RevenueStatsTab.tsx`
- Test: `T/staff/revenueStatsTab.test.tsx`

**Interfaces:**
- Produces: `StatsTabResults` có `side?: ReactNode`; `StatsSeriesSection` có `wide?: boolean`, khi đúng thì section có thêm class `admin-stats-full` (đã có sẵn trong CSS, đứng sau `admin-stats-series` nên thắng).

- [ ] **Step 1: Đổi và thêm test**
  - Trong "hiện sáu KPI…": bỏ `Theo loại gói` khỏi danh sách phải có; thêm khẳng định không có `h3` nào là `Theo loại gói`.
  - Test mới: không có phần tử nào có class `admin-stats-side`, và section `admin-stats-series` có class `admin-stats-full`.

- [ ] **Step 2: Chạy, phải thất bại.** Run: `npx vitest run tests/unit/staff/revenueStatsTab.test.tsx`

- [ ] **Step 3: Sửa code**
  - `StatsTabResults`: `side` tuỳ chọn. Khi `side === undefined` thì không vẽ section `admin-stats-side` và truyền `wide` cho biểu đồ. `side` là `null` hoặc `false` vẫn vẽ như cũ.
  - `RevenueStatsTab`: bỏ `side` và import `RankedBars`. `PLAN_TYPE_LABEL` còn dùng cho bộ lọc.

- [ ] **Step 4: Chạy lại lệnh ở Step 2.** Expected: PASS.

---

### Task 7: Tab Chi phí AI

**Việc này làm gì (nói dễ hiểu):** Token và chi phí của cùng một việc nằm trên một dòng. Khi Admin chưa nhập đơn giá, chi phí toàn 0 đ, nên tab hiện token để vẫn có số mà xem.

**Cần thêm / còn thiếu:**
- Đã có: `byOperationTokens` và `byOperationCost` dùng chung khoá việc.
- Cần thêm: một khối gộp có hai chế độ.
- Còn thiếu / ngoài phạm vi: câu chữ khi tab trống.

**Files:**
- Modify: `S/AiCostStatsTab.tsx`
- Test: `T/staff/aiCostStatsTab.test.tsx`

**Interfaces:**
- Produces: `OperationSection({ data }: { data: AiCostStats })` trong cùng file, không export.

- [ ] **Step 1: Thêm tham số cuối `extra: Partial<AiCostStats> = {}` cho helper `render`, trộn vào `data`, rồi viết test**

```tsx
it('gộp token vào chi phí theo việc', () => {
  const html = render({}, {}, [], undefined, undefined, {
    byOperationCost: [
      { key: 'outline', label: 'outline', value: 143, share: null },
      { key: 'image', label: 'image', value: 900, share: null },
    ],
  });
  expect(html).toContain('Chi phí theo việc');
  expect(html).toContain('Dàn ý · 6.250 token');
  expect(html).toContain('<span>Tạo ảnh</span>');
  expect(html).not.toContain('Token theo việc');
});

it('chưa có chi phí thì hiện token theo việc', () => {
  const html = render({}, {}, [], undefined, undefined, {
    byOperationCost: [{ key: 'outline', label: 'outline', value: 0, share: null }],
  });
  expect(html).toContain('Token theo việc');
  expect(html).not.toContain('Chi phí theo việc');
});
```

  Thêm một test bố cục: có `storyCost` thì section "Chi phí theo phạm vi" có class `admin-stats-full`; không có thì `admin-stats-detail`.

- [ ] **Step 2: Chạy, phải thất bại.** Run: `npx vitest run tests/unit/staff/aiCostStatsTab.test.tsx`

- [ ] **Step 3: Sửa code**
  - `OperationSection` thay hai section "Token theo việc" và "Chi phí theo việc". Có dòng chi phí khác 0 thì hiện chi phí, `max={14}`, nhãn là tên việc, kèm ` · {count(token)} token` khi token của khoá đó lớn hơn 0. Không có thì hiện khối token như hiện tại.
  - Section "Chi phí theo phạm vi": class theo `storyCost`.

- [ ] **Step 4: Chạy lại lệnh ở Step 2.** Expected: PASS.

---

### Task 8: Kiểm toàn bộ và thử trên app

**Việc này làm gì (nói dễ hiểu):** Chạy hết kiểm tra tự động, rồi mở app xem số và bố cục có đúng không.

**Cần thêm / còn thiếu:**
- Đã có: DB local có dữ liệu mẫu; tab Chi phí AI không có dữ liệu token.
- Cần thêm: không có.
- Còn thiếu / ngoài phạm vi: tab Chi phí AI chỉ kiểm được bằng unit test với DB local.

**Files:** không sửa.

- [ ] **Step 1: Frontend** — `npx vitest run tests` (chia 2 shard chạy song song), `npx tsc --noEmit`, `npx eslint .`, `npm run build`. Expected: tất cả thoát mã 0.
- [ ] **Step 2: Backend** — kết quả Step 6 của Task 2 vẫn đúng trên bản cuối.
- [ ] **Step 3: Bật app với DB local** — `Database__RunMigrationsOnStartup=false`, cổng riêng, không đụng Docker đang chạy. Người dùng tự đăng nhập Admin.
- [ ] **Step 4: Đối chiếu, kỳ "Toàn thời gian" (từ 04/06/2026)**
  - Lỗi AI: không còn dòng "Nội dung không phù hợp" ở bước Ý tưởng; Lần lỗi là 1 nếu dữ liệu không đổi từ 26/12.
  - AI & an toàn: "Yêu cầu bị chặn tự động" ít nhất là 9.
  - Mọi tab: không có nhãn thay đổi, không có "so với", biểu đồ không có đường kỳ trước.
- [ ] **Step 5: Đối chiếu, kỳ "30 ngày"**
  - Phần so sánh hiện lại; "Lỗi hệ thống" có "Mới" màu đỏ.
  - Tác giả: "Truyện đang công khai" không có phần trăm; Quỹ tác giả vẫn bằng tab Doanh thu.
- [ ] **Step 6: Bố cục** — 7 tab ở 1280px và 375px, theme sáng và tối: 3 thẻ không hở ô, biểu đồ Doanh thu rộng hết hàng, trang không tràn ngang, console không có lỗi mới.
- [ ] **Step 7: Dọn** — tắt server đã bật, trả lại theme và khung nhìn; `git status` ở hai repo chỉ có file trong plan.
