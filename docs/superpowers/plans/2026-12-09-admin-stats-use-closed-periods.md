# Thống kê Admin dùng số đã chốt — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Quỹ nhà sáng tạo và thu nhập từng creator trên màn Admin lấy số đã lưu cho ngày đã chốt, khớp với màn Creator và số dư.

**Architecture:** `RevenueStatisticsService.GetAsync` ghép quỹ đã lưu của các `CreatorEarningPeriod` với `CreatorFundCalculator` cho các đoạn chưa chốt. Logic chia đã chốt / chưa chốt trong `CreatorStatisticsService.GetRevenueAsync` được tách thành một hàm private dùng chung cho nhiều creator, và `GetAdminActivityAsync` gọi hàm đó.

**Tech Stack:** .NET 10, xUnit, InMemoryUnitOfWork; Next.js + Vitest.

**Spec:** `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-09-admin-stats-use-closed-periods-design.md`

## Global Constraints

- Không đổi `GetPeriodEarningsAsync`, `CreatorPayoutService`, snapshot báo cáo, schema hay migration.
- Kết quả `GetRevenueAsync` giữ nguyên: mọi test hiện có của nó pass **không sửa**.
- Test cũ có kỳ đã chốt mà kỳ vọng quỹ tính lại theo tỷ lệ hiện tại: dừng và báo, không tự đổi số.
- Làm tròn xuống (`floor`) ở mọi phép chia tiền.
- Frontend chịu được thiếu trường mới (các trường mới là optional).

## Review Focus

1. Chốt kỳ: `CreatorPayoutService` gọi `GetPeriodEarningsAsync` **trước** khi thêm kỳ mới, và khoảng đó luôn là ngày chưa chốt → số tiền cộng không đổi. Test `GetPeriodEarnings_MatchesEachCreatorsEstimatedEarnings` và test chốt kỳ trong `CreatorPayoutServiceTests` phải pass không sửa.
2. Khoảng có hai kỳ đã chốt liền nhau và một khoảng trống giữa chúng: đoạn trống được tính bằng calculator, không bị bỏ.
3. Creator không có bút toán ở kỳ đã chốt: phần đã chốt = 0, không ném lỗi.
4. Tổng thu nhập các dòng Admin bằng tổng của từng `GetRevenueAsync` (không lọc truyện) của từng creator.
5. Khoảng hoàn toàn ở tương lai: thu nhập = 0, quỹ vẫn tính theo calculator.

---

### Task 1: Backend — quỹ đã lưu và thu nhập Admin theo số đã chốt

**Việc này làm gì (nói dễ hiểu):**
Màn Doanh thu và màn thống kê Creator của Admin đang tính lại quỹ tháng đã chốt theo tỷ lệ hiện tại, nên tháng 11 hiện 118.200 đ thay vì 88.500 đ đã trả. Việc này cho các màn đó lấy đúng số đã lưu lúc chốt kỳ. Thu nhập từng creator trên màn Admin sẽ bằng đúng số creator thấy ở màn của họ.

**Cần thêm / còn thiếu:**
- Đã có: `CreatorFundCalculator.CalculateAsync`; bảng `CreatorEarningPeriod` (lưu `CreatorFundVnd`); bút toán `PeriodEarning`; logic chia đã chốt / chưa chốt trong `GetRevenueAsync`; helper `Proportion`, `Share`, `Min`, `Max`.
- Cần thêm: quỹ ghép số lưu + calculator trong `RevenueStatisticsService.GetAsync`; hàm dùng chung tính thu nhập nhiều creator; trường `ClosedEarningsVnd`, `UnclosedEstimatedEarningsVnd` cho dòng Admin và `ClosedEarningsVnd`, `UnclosedEstimatedEarningsVnd`, `ClosedThrough` cho tổng Admin.
- Còn thiếu / ngoài phạm vi: giao diện (Task 2); báo cáo cũ giữ nguyên.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/BusinessReports/Services/RevenueStatisticsService.cs` (dòng ~129–132)
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs` (`GetRevenueAsync` ~220–355, `GetAdminActivityAsync` ~390–480)
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorStatistics/DTOs/CreatorStatisticsDtos.cs` (`AdminCreatorStatisticsDto`, `AdminCreatorStatisticsRowDto`)
- Test: `tests/StoryPlatform.UnitTests/Features/BusinessReports/RevenueStatisticsServiceTests.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`
- Test (chỉ khi test cũ cần thêm dữ liệu, không đổi kỳ vọng): `tests/StoryPlatform.UnitTests/Features/AdminStatistics/CreatorsStatsTabTests.cs`, `RevenueStatsTabTests.cs`

**Interfaces:**
- Produces (JSON camelCase): dòng Admin có `closedEarningsVnd`, `unclosedEstimatedEarningsVnd`; tổng Admin có `closedEarningsVnd`, `unclosedEstimatedEarningsVnd`, `closedThrough` (nullable). `estimatedEarningsVnd` = đã chốt + chưa chốt.

- [ ] **Step 1: Viết test quỹ (RevenueStatisticsServiceTests)**
  - `CreatorFund_FullyClosedPeriod_UsesStoredFund_EvenAfterRateChange`: kỳ 01/11–30/11 `CreatorFundVnd = 88500`; có giao dịch Gói Sáng tạo trong tháng; tỷ lệ hiện tại 20% → `GetAsync(01/11, 30/11).CreatorFundVnd == 88500`.
  - `CreatorFund_PartlyClosedPeriod_ProratesStoredFundByDays`: kỳ 08/11–07/12 lưu 3000; không giao dịch nào khác → `GetAsync(01/12, 31/12).CreatorFundVnd == 700`.
  - `CreatorFund_MixedRange_AddsCalculatedUnclosedDays`: kỳ 01/11–30/11 lưu 88500; khoảng 01/10–31/12 có giao dịch ở tháng 10 và 12 → kết quả `== 88500 + calc(01/10–31/10) + calc(01/12–31/12)`, với `calc` gọi trực tiếp `CreatorFundCalculator.CalculateAsync` trong test.
- [ ] **Step 2: Viết test thu nhập Admin (CreatorStatisticsServiceTests)**
  - `GetAdminOverviewAsync_RowEarnings_MatchCreatorRevenue`: hai creator; một kỳ đã chốt có bút toán cho cả hai, kỳ chạm biên khoảng xem; ngày chưa chốt có lượt đọc; đồng hồ cố định. Với mỗi dòng: `EstimatedEarningsVnd`, `ClosedEarningsVnd`, `UnclosedEstimatedEarningsVnd` bằng giá trị tương ứng của `GetRevenueAsync` khi đăng nhập là creator đó (không lọc truyện). Tổng Admin `ClosedThrough` bằng `PeriodEnd` lớn nhất.
  - `GetAdminOverviewAsync_FundMatchesRevenueStatistics`: `overview.CreatorFundVnd == revenueStatistics.GetAsync(cùng khoảng).CreatorFundVnd`.
- [ ] **Step 3: Chạy test, xác nhận fail**
  Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorFund_|FullyQualifiedName~GetAdminOverviewAsync_"` → FAIL (thiếu trường / số sai).
- [ ] **Step 4: Sửa `RevenueStatisticsService.GetAsync`**
  Đọc `CreatorEarningPeriod` giao `[from, lastDay]`. Cộng quỹ lưu (trọn kỳ) hoặc `floor(fund × ngàyGiao / ngàyKỳ)` (một phần). Các đoạn ngày không thuộc kỳ nào: gọi `CreatorFundCalculator.CalculateAsync` cho từng đoạn rồi cộng. Không có kỳ nào thì gọi một lần như cũ.
- [ ] **Step 5: Tách hàm dùng chung trong `CreatorStatisticsService`**
  Một hàm private, đọc kỳ, bút toán, lượt đọc và quỹ của đoạn chưa chốt (tới hôm nay VN) **một lần**, trả cho mỗi creator: thu nhập đã chốt, thu nhập chưa chốt, và đủ dữ liệu để `GetRevenueAsync` chia theo truyện như hiện nay. Quy tắc giữ nguyên mục 4.1–4.4 spec trước. `GetRevenueAsync` gọi hàm này; kết quả không đổi.
- [ ] **Step 6: `GetAdminActivityAsync` dùng hàm chung**
  `EstimatedEarningsVnd`, `ClosedEarningsVnd`, `UnclosedEstimatedEarningsVnd` của dòng lấy từ hàm chung. Tổng = cộng các dòng; `ClosedThrough` từ kỳ. `CreatorFundVnd` vẫn từ `_revenueStatisticsService.GetAsync(from, lastDay)`. `ValidReads`, sự kiện hoạt động giữ cách đếm cũ cho cả khoảng. Sắp xếp dòng giữ nguyên.
- [ ] **Step 7: Thêm trường DTO và XML summary** như mục Interfaces.
- [ ] **Step 8: Chạy toàn bộ**
  - `dotnet build StoryPlatform.slnx` → 0 lỗi.
  - `dotnet test tests/StoryPlatform.UnitTests` → toàn bộ pass.
  - `Logging__EventLog__LogLevel__Default=None dotnet test tests/StoryPlatform.IntegrationTests` → 0 fail.
  - Ghi rõ test chốt kỳ nào chứng minh số tiền cộng không đổi (spec mục 7, test 6).

---

### Task 2: Frontend — cột "Thu nhập" trên bảng Admin

**Việc này làm gì (nói dễ hiểu):**
Bảng creator trên màn thống kê Admin đổi cột "Thu nhập dự kiến" thành "Thu nhập". Rê chuột vào số sẽ thấy bao nhiêu đã chốt và bao nhiêu còn là ước tính.

**Cần thêm / còn thiếu:**
- Đã có: `CreatorStatsTable.tsx` hiện `estimatedEarningsVnd`; kiểu `AdminCreatorStatisticsRow`, `AdminCreatorStatistics` trong `creatorAdmin.ts`; hàm `money`.
- Cần thêm: trường optional mới; tiêu đề cột; `title` của ô.
- Còn thiếu / ngoài phạm vi: `AdminReportDetailDialog.tsx` (ảnh chụp, không đổi); màn Doanh thu không đổi giao diện.

**Files:**
- Modify: `src/app/types/creatorAdmin.ts` (dòng ~140–165)
- Modify: `src/app/features/staff/admin-statistics/CreatorStatsTable.tsx`
- Modify (chỉ nếu thẻ quỹ có prop `info`): `src/app/features/staff/admin-statistics/CreatorsStatsTab.tsx`
- Test: file test hiện có của `CreatorStatsTable` trong `src/tests/unit/staff` (tìm theo tên; không có thì tạo `creatorStatsTable.test.tsx`)

**Interfaces:**
- Consumes: dòng `closedEarningsVnd?: number`, `unclosedEstimatedEarningsVnd?: number`; tổng thêm `closedThrough?: string | null` và hai trường tương tự.

- [ ] **Step 1: Viết test**: tiêu đề cột là "Thu nhập"; với dòng `estimatedEarningsVnd = 250000`, `closedEarningsVnd = 200000`, `unclosedEstimatedEarningsVnd = 50000`, ô có `title` = `` `Đã chốt ${money(200000)} · Ước tính chưa chốt ${money(50000)}` ``; dòng thiếu hai trường thì ô không có `title`.
- [ ] **Step 2: Chạy, xác nhận fail**: `npx vitest run tests/unit/staff` (trong `src`).
- [ ] **Step 3: Sửa kiểu, cột, `data-label` và `title`.** Nếu thẻ "Quỹ chi trả" có `info`, thêm câu `Ngày đã chốt lấy đúng quỹ lúc chốt kỳ.`
- [ ] **Step 4: Chạy**: `npx vitest run tests/unit/staff` và `npx tsc --noEmit -p .` → pass.
