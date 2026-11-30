# Bỏ giới hạn "số lượt mỗi gia đình / tháng" — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Lượt đọc hợp lệ chỉ còn giới hạn theo từng bé: mỗi truyện / trẻ / ngày và mỗi trẻ / ngày. Cấu hình, trường API và cột DB `ValidReadsPerFamilyPerMonth` bị xóa.

**Architecture:** Xóa bước `GroupBy((OwnerUserId, Month))` và thu cửa sổ đọc dữ liệu về đầu ngày giờ Việt Nam trong `CreatorStatisticsService.GetValidReadsAsync`. Xóa thuộc tính khỏi `PlanSettings` và các DTO. Tạo migration mới để xóa cột và tạo lại check constraint. Frontend bỏ ô cấu hình và vế câu giải thích về gia đình.

**Tech Stack:** .NET 10, EF Core (PostgreSQL), xUnit; Next.js, TypeScript, Vitest.

**Spec:** `docs/superpowers/specs/2026-11-30-remove-family-monthly-valid-read-limit-design.md`.

## Global Constraints

- Nhánh `feat/remove-family-monthly-limit` đã tạo từ `main` mới nhất ở cả hai repo. Codex không tạo branch, không commit, không push.
- Không sửa migration đã có. Migration mới là `20261202110000_RemoveFamilyMonthlyValidReadLimit`.
- Thứ tự deploy: Frontend trước, Backend sau (spec mục 6).
- Chỉ được xóa, thay hoặc đổi kỳ vọng của những test spec mục 7 ghi tên. Test khác hỏng thì dừng và báo.
- Không đọc `appsettings.*.json`, `.env`.

Task 1 và Task 2 ở hai repo khác nhau, không đụng chung file, nên chạy song song được. Task 3 do Claude làm.

---

### Task 1: Backend — bỏ giới hạn gia đình / tháng

**Việc này làm gì (nói dễ hiểu):**
Hệ thống thôi đếm "cả nhà đã có bao nhiêu lượt trong tháng". Từ giờ mỗi lượt đọc hết truyện chỉ còn bị chặn theo từng bé: bé đọc truyện đó bao nhiêu lần trong ngày, và bé có bao nhiêu lượt trong ngày. Ô cấu hình và cột trong DB bị xóa. Chốt kỳ giữa ngày vẫn không được tính trùng.

**Cần thêm / còn thiếu:**
- Đã có:
  - `PlanSettings.ValidReadsPerFamilyPerMonth` với cột, default 60 và check constraint (đã deploy).
  - Bước giới hạn gia đình trong `GetValidReadsAsync`; cửa sổ `budgetStart = StartOfMonthUtc(from)`.
  - Trường trong `PlanSettingsDto`, request và `CreatorRevenueStatisticsDto`.
  - `VietnamTime.StartOfDayUtc` (đang được `ChildReadingService` dùng).
- Cần thêm:
  - Xóa các phần trên.
  - Cửa sổ đọc `windowStart = VietnamTime.StartOfDayUtc(from)`.
  - Migration `20261202110000_RemoveFamilyMonthlyValidReadLimit`.
  - Sửa seed 72 và comment XML.
- Còn thiếu / ngoài phạm vi: chống gian lận Gói Sáng tạo; Frontend (Task 2); tài liệu (Task 3).

**Files:**
- Modify:
  - `src/Core/StoryPlatform.Domain/Entities/PlanSettings.cs`
  - `src/Core/StoryPlatform.Application/Features/PlanBenefits/DTOs/PlanSettingsDtos.cs`
  - `src/Core/StoryPlatform.Application/Features/PlanBenefits/Services/PlanSettingsService.cs`
  - `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/PlanSettingsConfiguration.cs`
  - `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs`
  - `src/Core/StoryPlatform.Application/Features/CreatorStatistics/DTOs/CreatorStatisticsDtos.cs`
  - `Database/Seed/72_plan_settings.sql`
- Create: `src/Core/StoryPlatform.Infrastructure/Migrations/20261202110000_RemoveFamilyMonthlyValidReadLimit.cs` + `.Designer.cs`. Modify `ApplicationDbContextModelSnapshot.cs`. Sinh bằng `dotnet ef migrations add RemoveFamilyMonthlyValidReadLimit --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api`, rồi đổi timestamp trong tên file và attribute `[Migration]` thành `20261202110000`. Nếu EF sinh `UpdateData` cho dòng seed thì bỏ.
- Test:
  - `tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`
  - `tests/StoryPlatform.UnitTests/Features/PlanBenefits/PlanSettingsServiceTests.cs`
  - Test API cấu hình gói trong `tests/StoryPlatform.IntegrationTests`.

- [ ] **Step 1: Test.** Xóa, thay và thêm test đúng bảng ở spec mục 7. Chạy `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorStatistics|FullyQualifiedName~PlanSettings"`. Phải FAIL hoặc không biên dịch được.
- [ ] **Step 2: Implement** theo mục "Cần thêm" và spec mục 4–5.
- [ ] **Step 3: Migration** như mục Files. Kiểm bằng `dotnet ef migrations script` ở spec mục 7. Không chạy lên DB.
- [ ] **Step 4: Chạy**:
  - `dotnet build StoryPlatform.sln` → 0 lỗi.
  - `dotnet test tests/StoryPlatform.UnitTests` → pass.
  - `dotnet test tests/StoryPlatform.IntegrationTests` → pass. Nếu sandbox báo `Cannot open log for source '.NET Runtime'` thì ghi lại; Claude sẽ tự chạy.

---

### Task 2: Frontend — bỏ ô "Số lượt mỗi gia đình / tháng"

**Việc này làm gì (nói dễ hiểu):**
Hộp thoại cấu hình gói còn 3 ô trong mục "Lượt đọc hợp lệ cho nhà sáng tạo". Câu giải thích ở tab Thu nhập không còn nhắc tới gia đình, chỉ còn giới hạn theo từng bé. Frontend cũng thôi đọc và gửi trường này, để vẫn chạy đúng khi Backend mới lên sau.

**Cần thêm / còn thiếu:**
- Đã có: `validReadLimitFields`, draft, keys và body trong `PlanSettingsDialog.tsx`; `earningsInfo` trong `CreatorIncomeTab.tsx`; các kiểu dữ liệu.
- Cần thêm: xóa trường ở mọi chỗ; câu giải thích mới đúng spec mục 5.
- Còn thiếu / ngoài phạm vi: Backend (Task 1).

**Files** (tính từ `AI_Storytelling_Frontend/src`):
- Modify:
  - `app/types/planSettings.ts`
  - `app/types/backendContracts.ts`
  - `app/features/staff/plan-settings/PlanValidReadSection.tsx`
  - `app/features/staff/PlanSettingsDialog.tsx`
  - `app/features/staff/CreatorIncomeTab.tsx`
- Test:
  - `tests/unit/staff/adminPlansLibraryLimit.test.tsx`
  - `tests/unit/services/planSettingsContracts.test.ts`
  - `tests/unit/staff/creatorStatistics.test.tsx`

- [ ] **Step 1: Test** theo spec mục 7 phần Frontend. Chạy `npm test -- tests/unit/staff tests/unit/services/planSettingsContracts.test.ts` → FAIL.
- [ ] **Step 2: Implement.**
- [ ] **Step 3: Chạy** `npm test` → pass. `npm run build` có thể lỗi trong sandbox vì không tải được Google Fonts; khi đó ghi lại, Claude sẽ tự chạy.

---

### Task 3 (Claude): Review, kiểm chứng, tài liệu

- [ ] **Step 1:** Ở cả hai repo: `git status`, `git diff`, đối chiếu với spec.
- [ ] **Step 2:** Tự chạy mọi lệnh ở spec mục 7, kể cả integration test, script migration và `npm run build`.
- [ ] **Step 3:** Cập nhật tài liệu theo spec mục 8.
