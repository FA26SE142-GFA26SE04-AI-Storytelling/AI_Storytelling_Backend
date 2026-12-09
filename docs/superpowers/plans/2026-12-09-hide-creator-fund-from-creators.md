# Ẩn quỹ nhà sáng tạo khỏi Creator — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking. Trong dự án này, Codex làm từng task (xem `SEP490/CLAUDE.md`).

**Goal:** Creator không còn thấy quỹ nhà sáng tạo của kỳ và tổng lượt hợp lệ của cả nền tảng, cả trên giao diện lẫn trong dữ liệu API.

**Architecture:** Bỏ hai thuộc tính khỏi DTO trả cho Creator. Service vẫn tính chúng bên trong để ra thu nhập. Frontend bỏ thẻ quỹ và dòng "Chiếm x%", hàng KPI còn 3 thẻ.

**Tech Stack:** .NET (xUnit) · Next.js + Vitest

**Spec:** `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-09-hide-creator-fund-from-creators-design.md`

## Global Constraints

- Không đổi công thức thu nhập: `myValidReads × fund ÷ totalValidReads`, làm tròn xuống đến đồng.
- Bỏ hẳn trường, không trả `0` hoặc `null` thay thế.
- Không đụng màn và DTO của Admin, `GetPeriodEarningsAsync`, `CreatorPeriodEarningsDto`, `readingFundRate`, `creativeFundRate`, chú thích (i).
- Không nới lỏng kỳ vọng của test cũ (không đổi `Equal` thành `True(x > 0)`).
- Không commit, push, tạo branch hay worktree.
- Task 1 và Task 2 không chung file, chạy song song được.

## Review Focus

1. Thu nhập ước tính và thu nhập từng truyện không đổi giá trị: test viết lại phải assert số cụ thể. Nằm ở Task 1, Step 4.
2. Creator có quỹ > 0 nhưng chưa có lượt hợp lệ: tab hiện `StatsEmpty`. Nằm ở Task 2, Step 1.
3. Ba tab Tổng quan, Lượt đọc, Nội dung vẫn 4 thẻ một hàng: luật CSS chung không đổi, chỉ thêm `crs-kpis-3`. Reviewer kiểm diff CSS.
4. Màn hẹp (< 768px): thẻ hero chiếm cả hàng, hai thẻ sau chia đôi hàng dưới. Reviewer kiểm trên trình duyệt.
5. JSON trả về không còn key `creatorFundVnd` hay `totalValidReadsAllCreators`. Test reflection ở Task 1, Step 1.

---

### Task 1: Backend — bỏ hai trường khỏi DTO thu nhập của Creator

**Việc này làm gì (nói dễ hiểu):**
API thống kê thu nhập dành cho Creator đang gửi kèm tổng quỹ của cả nền tảng và tổng lượt đọc của mọi Creator. Task này bỏ hai số đó khỏi dữ liệu gửi cho Creator. Server vẫn dùng chúng bên trong để tính thu nhập, nên số tiền Creator thấy không đổi. Admin vẫn xem được quỹ ở các màn của mình.

**Cần thêm / còn thiếu:**
- Đã có: `CreatorRevenueStatisticsDto`, `CreatorStatisticsService.GetRevenueAsync` (chỉ `CreatorStatisticsController.GetRevenue` gọi), các test service.
- Cần thêm: test reflection chứng minh DTO không còn hai thuộc tính; viết lại các test cũ đang assert hai thuộc tính đó.
- Còn thiếu / ngoài phạm vi: cập nhật `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md` (Claude làm); giao diện (Task 2).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorStatistics/DTOs/CreatorStatisticsDtos.cs` (lớp `CreatorRevenueStatisticsDto`, khoảng dòng 44–65)
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs` (`GetRevenueAsync`, khoảng dòng 258–270)
- Modify: `src/Core/StoryPlatform.Api/Controllers/CreatorStatisticsController.cs` (XML summary của `GetRevenue`, khoảng dòng 52–54)
- Test: `tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`
- Test: `tests/StoryPlatform.IntegrationTests/Postgres/SubscriptionPostgresTests.cs` (khoảng dòng 500, 573)

**Interfaces:**
- Produces: JSON của `GET /api/v1/CreatorStatistics/revenue` không còn `creatorFundVnd` và `totalValidReadsAllCreators`. Các trường khác giữ nguyên tên và giá trị. Task 2 dựa vào điều này.

- [ ] **Step 1: Viết test reflection (fail)**

```csharp
[Fact]
public void CreatorRevenueStatisticsDto_DoesNotExposeCreatorFundOrTotalValidReads()
{
    var type = typeof(CreatorRevenueStatisticsDto);
    Assert.Null(type.GetProperty("CreatorFundVnd"));
    Assert.Null(type.GetProperty("TotalValidReadsAllCreators"));
}
```

- [ ] **Step 2: Chạy, thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorRevenueStatisticsDto_DoesNotExposeCreatorFundOrTotalValidReads"`
Expected: FAIL (`Assert.Null` nhận được PropertyInfo).

- [ ] **Step 3: Bỏ hai thuộc tính khỏi DTO, bỏ hai dòng gán trong `GetRevenueAsync`, sửa summary**

Summary của `EstimatedEarningsVnd`: "Phần của Creator trong quỹ Creator của kỳ: lượt hợp lệ của mình × quỹ ÷ tổng lượt hợp lệ của mọi Creator, làm tròn xuống đến đồng." Summary controller bỏ cụm "Quỹ Creator của kỳ và". Biến `fund`, `allValidReads` trong service giữ nguyên.

- [ ] **Step 4: Viết lại các test cũ không còn biên dịch**

`dotnet build` sẽ chỉ ra từng chỗ (unit: khoảng dòng 301, 374–376, 572, 595, 624, 817, 843–844, 855, 908; Postgres: 500, 573). Với mỗi chỗ:
- Bỏ phần assert `CreatorFundVnd` / `TotalValidReadsAllCreators` trên kết quả `GetRevenueAsync`, giữ các phần assert khác trong tuple.
- Nếu test đang kiểm công thức (ví dụ dòng 376, 844), thay bằng `Assert.Equal(<số cụ thể>, result.EstimatedEarningsVnd)`, tính từ dữ liệu của chính test. Ví dụ dòng 817: quỹ 24600, tổng 7, của mình 3 → `10542L`. Nếu cần quỹ để tính số kỳ vọng, lấy từ dịch vụ thống kê doanh thu mà test đã dựng, hoặc từ `GetPeriodEarningsAsync` cùng kỳ (assert `earnings.CreatorFundVnd` trên DTO đó vẫn hợp lệ).
- Nếu test chỉ kiểm tổng lượt (ví dụ 301, 572, 624), chuyển sang `GetPeriodEarningsAsync(...).TotalValidReads` cùng kỳ, hoặc bỏ nếu test khác đã phủ. Ghi rõ lựa chọn trong báo cáo.
- Test của `GetPeriodEarningsAsync` (khoảng 1207, 1237) và test Admin giữ nguyên.

- [ ] **Step 5: Build và chạy test**

Run: `dotnet build` rồi `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorStatistics"`
Expected: build 0 error; mọi test PASS, gồm test mới ở Step 1.
Nếu có Docker: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~SubscriptionPostgresTests"` PASS. Không có Docker thì ghi rõ là chưa chạy.

---

### Task 2: Frontend — bỏ thẻ quỹ và dòng "Chiếm x%", hàng KPI 3 thẻ

**Việc này làm gì (nói dễ hiểu):**
Tab Thu nhập của Creator bỏ thẻ "Quỹ nhà sáng tạo kỳ" và dòng "Chiếm x% tổng lượt của mọi nhà sáng tạo", vì cả hai cho Creator biết số tiền của toàn nền tảng. Hàng trên cùng còn 3 thẻ trải đều: Thu nhập ước tính, Lượt hợp lệ của bạn, Thu nhập mỗi lượt hợp lệ. Ba tab thống kê khác giữ nguyên bố cục 4 thẻ.

**Cần thêm / còn thiếu:**
- Đã có: `CreatorIncomeTab.tsx`, `KpiCard`, lưới `.crs-kpis` (12 cột, mỗi thẻ `span 3`, dưới 768px là `span 6`) dùng chung cho 4 tab.
- Cần thêm: class `crs-kpis-3` cho tab Thu nhập; kiểu `CreatorRevenueStatisticsDto` bỏ hai trường; test đổi kỳ vọng.
- Còn thiếu / ngoài phạm vi: backend (Task 1); màn Admin không đổi.

**Files:**
- Modify: `src/app/types/backendContracts.ts` (kiểu `CreatorRevenueStatisticsDto`, khoảng dòng 3387–3391; không đụng dòng 3371)
- Modify: `src/app/features/staff/CreatorIncomeTab.tsx`
- Modify: `src/app/styles/features/staff/creator-statistics/CreatorStatistics.css`
- Test: `src/tests/unit/staff/creatorStatistics.test.tsx`
- Test: `src/tests/unit/staff/creatorOverviewTab.test.tsx` (chỉ fixture)

**Interfaces:**
- Consumes: JSON revenue không còn `creatorFundVnd`, `totalValidReadsAllCreators` (Task 1).

- [ ] **Step 1: Sửa test (fail)**

Trong `creatorStatistics.test.tsx`, `describe('CreatorIncomeTab')`:
- Đổi tên test "(b)…" thành `'(b) displays "250.000 đ", "25" and hides platform fund'`. Thay `expect(text).toContain('Quỹ nhà sáng tạo')` bằng:
  ```ts
  expect(text).not.toContain('Quỹ nhà sáng tạo kỳ');
  expect(text).not.toContain('tổng lượt của mọi nhà sáng tạo');
  const labels = nodes(tree, (n) => n.props?.className === 'kpi-card-label').map((n) => allText(n).trim());
  expect(labels).toEqual(['Thu nhập ước tính', 'Lượt hợp lệ của bạn', 'Thu nhập mỗi lượt hợp lệ']);
  ```
  Hai assert về tooltip giữ nguyên. Nếu nhãn hero chứa thêm chữ của `InfoTip`, so khớp bằng `startsWith` cho đúng ba nhãn theo thứ tự.
- Thêm test `'shows StatsEmpty when creator has no valid reads even if fund > 0'`: revenue `{ ...revenueFixture, myValidReads: 0, estimatedEarningsVnd: 0, stories: [] }` → không có phần tử `.kpi-card`. Kiểm theo cách test hiện có nhận biết `StatsEmpty` trong file này.
- Bỏ `creatorFundVnd`, `totalValidReadsAllCreators` khỏi `revenueFixture` ở `creatorStatistics.test.tsx` và fixture tương ứng ở `creatorOverviewTab.test.tsx`.

- [ ] **Step 2: Chạy, thấy fail**

Run (trong `src`): `npx vitest run tests/unit/staff/creatorStatistics.test.tsx`
Expected: FAIL ở test (b) (vẫn còn 4 nhãn) và test StatsEmpty.

- [ ] **Step 3: Sửa kiểu, component, CSS**

- `backendContracts.ts`: bỏ `'creatorFundVnd'` và `'totalValidReadsAllCreators'` khỏi `CreatorRevenueStatisticsDto`.
- `CreatorIncomeTab.tsx`: bỏ `validReadsSub` và prop `sub` của thẻ Lượt hợp lệ; bỏ `KpiCard` "Quỹ nhà sáng tạo kỳ"; `empty` = `[data.estimatedEarningsVnd, data.myValidReads, incomePerRead].every((v) => v === 0)`; wrapper `className="crs-kpis crs-kpis-3"`. Nếu `pct` không còn dùng thì bỏ khỏi import (vẫn dùng trong `earningsInfo` thì giữ).
- `CreatorStatistics.css`: ngay sau luật `.crs-kpis > .kpi-card { span 3 }` thêm `.crs-kpis-3 > .kpi-card { grid-column: span 4; }`. Trong `@media (width < 768px)`, sau luật `span 6`, thêm `.crs-kpis-3 > .kpi-card--hero { grid-column: span 12; }`. Không sửa luật khác.

- [ ] **Step 4: Chạy test và kiểm kiểu**

Run (trong `src`): `npx vitest run tests/unit/staff` rồi `npx tsc --noEmit -p .`
Expected: mọi test PASS; `tsc` exit 0.
