# Khôi phục giới hạn "số lượt mỗi gia đình / tháng" — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Admin chỉnh lại được "Số lượt mỗi gia đình / tháng" (mặc định 200, khoảng 1–3000). Phép tính lượt hợp lệ áp lại giới hạn này đúng như trước PR 243.

**Architecture:** Đảo ngược phần code của commit Backend `909ee96e` và Frontend `bd4c07d`, trừ migration. Thêm migration mới `20261202120000_AddFamilyMonthlyValidReadLimit` để thêm lại cột. Mặc định đổi thành 200.

**Tech Stack:** .NET 10, EF Core (PostgreSQL), xUnit; Next.js, TypeScript, Vitest.

**Spec:** `docs/superpowers/specs/2026-11-30-restore-family-monthly-valid-read-limit-design.md`.

## Global Constraints

- Nhánh `feat/restore-family-monthly-limit` đã có ở cả hai repo. Codex không tạo branch, không commit, không push.
- Không sửa hay xóa migration đã có. Không dùng `git revert`.
- Thứ tự deploy: Backend trước, Frontend sau (spec mục 6).
- Chỉ được xóa, khôi phục hoặc đổi những test spec mục 7 ghi tên. Test khác hỏng thì dừng và báo. Riêng `coreCompletion.test.ts` của Frontend đang fail sẵn, bỏ qua.
- Không đọc `appsettings.*.json`, `.env`.

Task 1 và Task 2 ở hai repo khác nhau, chạy song song được. Task 3 do Claude làm.

---

### Task 1: Backend — thêm lại giới hạn gia đình / tháng

**Việc này làm gì (nói dễ hiểu):**
Hệ thống lại đếm "cả nhà đã có bao nhiêu lượt hợp lệ trong tháng". Qua con số Admin đặt thì các lượt sau không được tính tiền nữa. Mặc định là 200, đủ rộng để gia đình đọc thật không bị thiệt, nhưng vẫn làm việc tạo tài khoản phụ để kiếm tiền bị lỗ. Admin đổi con số này trên trang cấu hình, không cần sửa code.

**Cần thêm / còn thiếu:**
- Đã có:
  - Toàn bộ code trước khi xóa nằm ở `909ee96e^`. Xem bằng `git show 909ee96e^:<đường dẫn>`, hoặc xem phần bị xóa bằng `git show 909ee96e`.
  - `PlanSettings` hiện có hai giới hạn theo trẻ.
  - Migration mới nhất là `20261202110000_RemoveFamilyMonthlyValidReadLimit`.
- Cần thêm:
  - Khôi phục thuộc tính, DTO, validate, map, check constraint, seed, bước tính gia đình, cửa sổ đầu tháng, trường trong revenue DTO, với mặc định **200**.
  - Migration `20261202120000_AddFamilyMonthlyValidReadLimit`.
- Còn thiếu / ngoài phạm vi: Frontend (Task 2); tài liệu (Task 3); ngưỡng xét Creator đối tác.

**Files:**
- Modify:
  - `src/Core/StoryPlatform.Domain/Entities/PlanSettings.cs`
  - `src/Core/StoryPlatform.Application/Features/PlanBenefits/DTOs/PlanSettingsDtos.cs`
  - `src/Core/StoryPlatform.Application/Features/PlanBenefits/Services/PlanSettingsService.cs`
  - `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/PlanSettingsConfiguration.cs`
  - `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs`
  - `src/Core/StoryPlatform.Application/Features/CreatorStatistics/DTOs/CreatorStatisticsDtos.cs`
  - `Database/Seed/72_plan_settings.sql`
- Create: `src/Core/StoryPlatform.Infrastructure/Migrations/20261202120000_AddFamilyMonthlyValidReadLimit.cs` + `.Designer.cs`. Modify `ApplicationDbContextModelSnapshot.cs`. Sinh bằng `dotnet ef migrations add AddFamilyMonthlyValidReadLimit --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api`, rồi đổi timestamp trong tên file và attribute `[Migration]` thành `20261202120000`. Bỏ `UpdateData` thừa nếu có.
- Test:
  - `tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`
  - `tests/StoryPlatform.UnitTests/Features/PlanBenefits/PlanSettingsServiceTests.cs`
  - `tests/StoryPlatform.IntegrationTests/Api/PlanBenefitsApiTests.cs`

- [ ] **Step 1: Test.** Khôi phục, xóa và thêm test đúng bảng ở spec mục 7. Chạy `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorStatistics|FullyQualifiedName~PlanSettings"`. Phải FAIL hoặc không biên dịch được.
- [ ] **Step 2: Implement** theo spec mục 4–5.
- [ ] **Step 3: Migration** như mục Files. Kiểm bằng lệnh `dotnet ef migrations script` ở spec mục 7. Không chạy lên DB.
- [ ] **Step 4: Chạy**:
  - `dotnet build StoryPlatform.sln` → 0 lỗi.
  - `dotnet test tests/StoryPlatform.UnitTests` → pass.
  - `dotnet test tests/StoryPlatform.IntegrationTests` → pass. Nếu sandbox báo `Cannot open log for source '.NET Runtime'` thì ghi lại; Claude sẽ tự chạy.

---

### Task 2: Frontend — thêm lại ô "Số lượt mỗi gia đình / tháng"

**Việc này làm gì (nói dễ hiểu):**
Hộp thoại cấu hình gói có lại ô thứ 4 để Admin đặt số lượt tối đa của một gia đình trong tháng. Ở tab Thu nhập, Creator lại thấy vế "mỗi gia đình tối đa … lượt mỗi tháng" với đúng con số Admin đang cài.

**Cần thêm / còn thiếu:**
- Đã có: code trước khi xóa nằm ở `bd4c07d^`. Xem phần bị xóa bằng `git show bd4c07d`.
- Cần thêm: đảo ngược đúng phần code và test của `bd4c07d`, theo spec mục 5 và 7.
- Còn thiếu / ngoài phạm vi: Backend (Task 1); lỗi có sẵn của `coreCompletion.test.ts`.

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
- [ ] **Step 3: Chạy** `npm test`: chỉ được phép fail `coreCompletion.test.ts`. `npm run build` có thể lỗi trong sandbox vì không tải được Google Fonts; khi đó ghi lại, Claude sẽ tự chạy.

---

### Task 3 (Claude): Review, kiểm chứng, tài liệu

- [ ] **Step 1:** Ở cả hai repo: `git status`, `git diff`, đối chiếu với spec. So phần đảo ngược với `909ee96e` và `bd4c07d`.
- [ ] **Step 2:** Tự chạy mọi lệnh ở spec mục 7, kể cả integration test, script migration và `npm run build`.
- [ ] **Step 3:** Cập nhật tài liệu theo spec mục 8.
