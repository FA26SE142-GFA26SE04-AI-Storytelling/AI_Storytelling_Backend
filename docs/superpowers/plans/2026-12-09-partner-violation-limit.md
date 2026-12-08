# Ngưỡng truyện bị gỡ vì vi phạm cho tiêu chí Creator đối tác — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Admin đặt được số truyện bị gỡ vì vi phạm tối đa trong cửa sổ xét đối tác. Ngưỡng này áp cho cả tiêu chí lên hạng lẫn việc mất hạng ngay.

**Architecture:** Thêm một cột `PartnerMaxViolationRemovals` vào `plan_settings`, theo đúng mẫu 4 cột `Partner*` đã có. `CreatorStatisticsService` so `≤` ngưỡng. `CreatorTierService.HandleAsync` đếm số truyện bị gỡ trong cửa sổ, tính cả truyện vừa gỡ, và chỉ hạ hạng khi vượt ngưỡng. Frontend thêm một ô vào mục tiêu chí đối tác và đổi nhãn tiêu chí trên màn Creator.

**Tech Stack:** .NET 10, EF Core (PostgreSQL), xUnit; Next.js, Vitest.

**Spec:** `docs/superpowers/specs/2026-12-09-partner-violation-limit-design.md`

## Global Constraints
- Mặc định `0` và khoảng hợp lệ `0–50`. Message lỗi: `"Số truyện bị gỡ vì vi phạm tối đa để lên đối tác phải từ 0 đến 50."`
- Không đổi `key` tiêu chí `no_violation_removals`, không đổi `CreatorTierService.Decide`, không đổi luồng gỡ truyện.
- Ngưỡng 0 phải cho đúng hành vi cũ.
- Chạy BE: `dotnet build StoryPlatform.slnx`, `dotnet test tests/StoryPlatform.UnitTests`. Chạy FE (trong `src/`): `npx vitest run tests/unit/staff`, `npx tsc --noEmit`.

## Review Focus
1. Truyện vừa bị gỡ chưa được lưu xuống DB lúc `HandleAsync` chạy: đếm loại trừ `context.Story.Id` rồi cộng 1, không đếm thiếu và không đếm trùng. Test ở Task 1.
2. Truyện gỡ ngoài cửa sổ `PartnerWindowDays` không được tính vào mất hạng ngay. Test ở Task 1.
3. Client cũ không gửi trường mới thì giữ giá trị đang lưu. Test ở Task 1 (gửi null).
4. Backend cũ chưa trả trường mới: dialog vẫn lưu được các trường khác (`toDraft` dùng 0). Test ở Task 2.
5. Màn Creator với ngưỡng 0 hiển thị giống hệt hiện nay. Test ở Task 2.

---

### Task 1: Backend — cột cấu hình, tiêu chí và mất hạng theo ngưỡng

**Việc này làm gì (nói dễ hiểu):**
Admin có thêm một ô cấu hình "số truyện bị gỡ vì vi phạm tối đa". Khi xét lên hạng đối tác, Creator đạt tiêu chí này nếu số truyện bị gỡ vì vi phạm không vượt quá con số đó. Creator đang là đối tác chỉ mất hạng ngay khi số truyện bị gỡ vượt quá con số đó. Mặc định là 0, nên mọi thứ chạy như cũ cho đến khi Admin đổi.

**Cần thêm / còn thiếu:**
- Đã có: bảng `plan_settings` và API `GET/PUT /api/v1/Payment/admin/settings`, 4 cột `Partner*` cùng validate và audit, cách đếm truyện bị gỡ vì vi phạm trong `GetPartnerProgressAsync`, handler mất hạng `CreatorTierService.HandleAsync`.
- Cần thêm: cột `PartnerMaxViolationRemovals` (migration, constraint, seed, dbml); trường trong DTO, validate và map; so `≤` ngưỡng trong tiêu chí; đếm trong cửa sổ và so `>` ngưỡng trước khi hạ hạng; audit `CreatorPartnerViolationWithinLimit` khi chưa vượt ngưỡng.
- Còn thiếu / ngoài phạm vi: giao diện (Task 2), tài liệu (Task 3). Không xét lại các lần gỡ truyện trước khi đổi ngưỡng.

**Files:**
- Modify: `src/Core/StoryPlatform.Domain/Entities/PlanSettings.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/PlanSettingsConfiguration.cs`
- Create: `src/Core/StoryPlatform.Infrastructure/Migrations/<ts>_AddPartnerMaxViolationRemovalsToPlanSettings.cs` (+ `.Designer.cs`); Modify snapshot
- Modify: `src/Core/StoryPlatform.Application/Features/PlanBenefits/DTOs/PlanSettingsDtos.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/PlanBenefits/Services/PlanSettingsService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorTiers/Services/CreatorTierService.cs`
- Modify: `Database/Seed/68_plan_settings.sql`, `Database/ai_storytelling_platform.dbml`
- Test: `tests/StoryPlatform.UnitTests/Features/PlanBenefits/PlanSettingsServiceTests.cs`, `.../CreatorStatistics/CreatorStatisticsServiceTests.cs`, `.../CreatorTiers/CreatorTierServiceTests.cs`

**Interfaces:**
- Produces: JSON `partnerMaxViolationRemovals` (int) trong `GET admin/settings`; trường `int?` trong body `PUT admin/settings`. Tiêu chí `no_violation_removals` có `Target` bằng ngưỡng.

- [ ] **Step 1: Viết test theo spec §7 Backend** (PlanSettings: mặc định 0, lưu 2, null giữ nguyên, -1/51 lỗi đúng message; tiến độ: 0/1 → không đạt, 2/2 → đạt, 2/3 → không đạt, `SupervisorPreference` không tính; HandleAsync: 5 trường hợp ở spec, gồm truyện chưa lưu xuống DB được tính đúng 1 lần và truyện ngoài cửa sổ không tính).
- [ ] **Step 2: Chạy test, thấy fail.** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~PlanSettingsServiceTests|FullyQualifiedName~CreatorStatisticsServiceTests|FullyQualifiedName~CreatorTierServiceTests"`
- [ ] **Step 3: Thêm cột, hằng, configuration, migration (`dotnet ef migrations add AddPartnerMaxViolationRemovalsToPlanSettings`), seed, dbml** theo spec §4.1. Migration phải gỡ rồi tạo lại `CK_plan_settings_partner_criteria`.
- [ ] **Step 4: DTO, `Validate`, `Map`** theo spec §4.2.
- [ ] **Step 5: Tiêu chí `no_violation_removals`** theo spec §4.3.
- [ ] **Step 6: `HandleAsync`** theo spec §4.4. Đọc cấu hình qua `IServiceProvider` mà `CreatorTierService` đang giữ (`_services`, như cách nó lấy `ICreatorStatisticsService`): `_services.GetService<IPlanSettingsProvider>()`, không có thì `new PlanSettings()`. Không đổi constructor.
- [ ] **Step 7: Chạy test mục tiêu cho pass, rồi `dotnet build StoryPlatform.slnx` và `dotnet test tests/StoryPlatform.UnitTests`.** Tất cả pass; test cũ không bị sửa kỳ vọng.

### Task 2: Frontend — ô cấu hình và nhãn tiêu chí

**Việc này làm gì (nói dễ hiểu):**
Trong dialog "Cài đặt gói dịch vụ", mục "Tiêu chí lên nhà sáng tạo đối tác" có thêm ô "Số truyện bị gỡ vì vi phạm tối đa". Dòng chú thích giải thích ngưỡng này cũng quyết định việc mất hạng. Trên màn thống kê của Creator, tiêu chí vi phạm hiện đúng ngưỡng Admin đặt.

**Cần thêm / còn thiếu:**
- Đã có: `PlanPartnerCriteriaSection` với 4 ô `partner*`, cách nối trường trong `PlanSettingsDialog`/`PlanSettingsTabs`, nhãn tiêu chí trong `CreatorContentTab` và `CreatorPartnerTierDialog` (dialog Admin đã hiện "tối đa N").
- Cần thêm: trường `partnerMaxViolationRemovals` trong type, field, draft, body, ranges và keys của tab; dòng chú thích mới; nhãn và giá trị tiêu chí theo `target` trong `CreatorContentTab`.
- Còn thiếu / ngoài phạm vi: App Mobile (chưa hiển thị tiêu chí đối tác). Không đổi `CreatorPartnerTierDialog`.

**Files:**
- Modify: `src/app/types/planSettings.ts`
- Modify: `src/app/features/staff/plan-settings/PlanPartnerCriteriaSection.tsx`, `PlanSettingsDialog.tsx`, `PlanSettingsTabs.tsx`
- Modify: `src/app/features/staff/CreatorContentTab.tsx`
- Test: test của dialog cài đặt gói trong `src/tests/unit/staff/` và `src/tests/unit/staff/creatorStatistics.test.tsx` (hoặc file test của `CreatorContentTab`)

**Interfaces:**
- Consumes: `partnerMaxViolationRemovals` từ Task 1; `PartnerCriterionDto` có `key`, `current`, `target`, `met`.

- [ ] **Step 1: Viết test theo spec §7 Frontend** (ô mới hiện và gửi trong body; nhập 51 báo lỗi khoảng và không lưu; API thiếu trường thì `toDraft` dùng 0 và vẫn lưu được; `target = 0` hiện "Không bị gỡ vì vi phạm"; `target = 2, current = 1` hiện "Bị gỡ vì vi phạm tối đa 2 truyện" và "1/2 truyện").
- [ ] **Step 2: Chạy test, thấy fail.** (trong `src/`) `npx vitest run tests/unit/staff`
- [ ] **Step 3: Sửa type, field, dialog, tabs, chú thích, `CreatorContentTab`** theo spec §5. Fixture `PlanSettings` cũ chỉ được thêm trường mới.
- [ ] **Step 4: Chạy `npx vitest run tests/unit/staff` và `npx tsc --noEmit`, tất cả pass.**

### Task 3: Tài liệu (Claude)

**Việc này làm gì (nói dễ hiểu):**
Cập nhật tài liệu API và tài liệu thiết kế gói để ghi rằng tiêu chí vi phạm giờ là một ngưỡng do Admin đặt, mặc định 0, và việc mất hạng ngay cũng theo ngưỡng đó.

**Cần thêm / còn thiếu:**
- Đã có: bảng `admin/settings` trong `PARENT_PLANS_PAYMENT_API_GUIDE.md`; spec 2026-12-08 ghi "không cho chỉnh".
- Cần thêm: dòng `partnerMaxViolationRemovals` trong bảng; cập nhật mô tả tiêu chí và luật mất hạng ở các tài liệu có nhắc tới.
- Còn thiếu / ngoài phạm vi: không có.

**Files:**
- Modify: `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`, `docs/API_FRONTEND_ACTOR_FLOWS.md` (nếu có mô tả), `D:\University\Term9\SEP490\docs\report5\package_design.md` (nếu có nhắc)

- [ ] **Step 1: Tìm các chỗ nhắc tiêu chí vi phạm và luật mất hạng, sửa theo spec §4.**
