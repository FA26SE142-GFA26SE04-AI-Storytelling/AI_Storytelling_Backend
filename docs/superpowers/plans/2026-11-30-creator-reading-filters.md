# Bộ lọc chi tiết cho thống kê lượt đọc của Creator — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Tab "Lượt đọc" của Creator có tìm theo tên, lọc theo độ tuổi, thể loại và trạng thái, sắp xếp theo mọi cột, và nút "Xem riêng" một truyện. Ô tổng và biểu đồ đi theo bộ lọc.

**Architecture:** Backend trả thêm `ageBand`, `genre`, `isPublished` cho mỗi dòng, và gồm cả truyện không còn xuất bản nhưng có hoạt động trong kỳ. Frontend lọc, tìm và sắp xếp trên trình duyệt bằng hàm thuần. "Xem riêng" dùng tham số `storyId` mà API đã có.

**Tech Stack:** .NET 10, xUnit; Next.js, TypeScript, Vitest.

**Spec:** `docs/superpowers/specs/2026-11-30-creator-reading-filters-design.md`.

## Global Constraints

- Nhánh `feat/creator-reading-filters` đã có ở cả hai repo. Codex không tạo branch, không commit, không push.
- Không thêm dữ liệu của trẻ vào response. Không đổi cách tính các chỉ số.
- Không đổi schema, không migration, không thêm thư viện.
- Test cũ hỏng vì thay đổi thì dừng và báo, không sửa kỳ vọng.
- Không đọc `appsettings.*.json`, `.env`.
- Deploy Backend trước, Frontend sau.

Task 1 (Backend) và Task 2 (Frontend) ở hai repo khác nhau, chạy song song được. Task 3 do Claude làm.

---

### Task 1: Backend — thêm thông tin mỗi dòng và gồm truyện đã gỡ có hoạt động

**Việc này làm gì (nói dễ hiểu):**
Khi Creator xem thống kê lượt đọc, mỗi truyện trả kèm độ tuổi, thể loại, và cho biết truyện còn đang xuất bản hay không. Danh sách cũng gồm thêm những truyện đã gỡ nhưng vẫn có người đọc trong khoảng thời gian đang xem, để Creator không bị mất số liệu của chúng.

**Cần thêm / còn thiếu:**
- Đã có:
  - `GetReadingAsync`, `SelectOwnStories` (chỉ truyện đang xuất bản khi không có `storyId`);
  - `IsCurrentlyPublished`;
  - `GetValidReadsAsync`;
  - phần đếm phiên mở trong kỳ;
  - xử lý `storyId` (403 với truyện của Creator khác, 404 khi không tồn tại).
- Cần thêm: 3 trường ở `CreatorStoryReadingDto`; chọn dòng theo spec mục 4.2.
- Còn thiếu / ngoài phạm vi: giao diện (Task 2); các tab khác.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorStatistics/DTOs/CreatorStatisticsDtos.cs`, `.../Services/CreatorStatisticsService.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`, `tests/StoryPlatform.IntegrationTests/Api/CreatorStatisticsApiTests.cs`

- [ ] **Step 1: Test fail.** Năm unit test ở spec mục 7 và phần kiểm thêm trong integration test. Chạy `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorStatistics"` phải FAIL.
- [ ] **Step 2: Implement.** Không đổi `SelectOwnStories` nếu `GetRevenueAsync` còn dùng; viết phần chọn dòng riêng cho `GetReadingAsync`.
- [ ] **Step 3: Chạy**:
  - `dotnet build StoryPlatform.sln` → 0 lỗi.
  - `dotnet test tests/StoryPlatform.UnitTests` → pass.
  - `dotnet test tests/StoryPlatform.IntegrationTests` → pass. Nếu sandbox báo `Cannot open log for source '.NET Runtime'` thì ghi lại; Claude sẽ tự chạy.

---

### Task 2: Frontend — thanh lọc, sắp xếp theo cột, xem riêng một truyện

**Việc này làm gì (nói dễ hiểu):**
Trên tab Lượt đọc, Creator có ô tìm truyện và ba ô chọn: độ tuổi, thể loại, trạng thái. Bấm vào tiêu đề cột để sắp xếp. Mỗi dòng có nút "Xem riêng" để các ô tổng và biểu đồ 6 tháng chỉ tính truyện đó. Các ô tổng luôn khớp với các truyện đang hiện trong bảng.

**Cần thêm / còn thiếu:**
- Đã có: `CreatorReadingTab.tsx` (tải dữ liệu, ô tổng, `MonthBars`, bảng), `useMonthlyStats`, `StatCard`, `count` / `pct`, `creatorStatisticsService.reading`.
- Cần thêm:
  - 3 trường trong type;
  - tham số `storyId` cho service;
  - hàm thuần `readingFilters.ts`;
  - hai component `CreatorReadingFilters.tsx` và `CreatorReadingTable.tsx`;
  - dải "Đang xem riêng";
  - ghi chú "Tính trên tất cả truyện" dưới biểu đồ khi không xem riêng.
- Còn thiếu / ngoài phạm vi: lưu bộ lọc khi tải lại trang; bộ lọc cho các tab khác.

**Files** (tính từ `AI_Storytelling_Frontend/src`):
- Modify:
  - `app/types/backendContracts.ts`
  - `app/services/creatorStatisticsService.ts`
  - `app/features/staff/CreatorReadingTab.tsx`
- Create:
  - `app/features/staff/creator-reading/CreatorReadingFilters.tsx`
  - `app/features/staff/creator-reading/CreatorReadingTable.tsx`
  - `app/features/staff/creator-reading/readingFilters.ts`
- CSS nếu cần: trong `app/styles/features/staff/…`
- Test:
  - Create: `tests/unit/staff/creatorReadingFilters.test.ts`
  - Modify: `tests/unit/staff/creatorStatistics.test.tsx` (thêm 3 trường vào fixture và các test ở spec mục 7)

- [ ] **Step 1: Test fail.** Test hàm thuần và test giao diện ở spec mục 7. Chạy `npm test -- tests/unit/staff` phải FAIL.
- [ ] **Step 2: Implement** đúng quy tắc ở spec mục 5.2 và quy ước trong `src/AGENTS.md`.
- [ ] **Step 3: Chạy** `npm test`: chỉ được phép fail `coreCompletion.test.ts`. `npm run build` nếu lỗi Google Fonts trong sandbox thì ghi lại.

---

### Task 3 (Claude): Review, kiểm chứng, tài liệu

- [ ] **Step 1:** `git status`, `git diff` ở hai repo, đối chiếu spec. Kiểm không lộ dữ liệu trẻ, ô tổng khớp các dòng đang hiện, và tìm kiếm không phân biệt dấu.
- [ ] **Step 2:** Tự chạy mọi lệnh ở spec mục 7. Mở giao diện bằng trình duyệt nếu có thể.
- [ ] **Step 3:** Cập nhật tài liệu theo spec mục 9.
