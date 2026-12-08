# Admin chỉnh tiêu chí Creator đối tác — Implementation Plan

> **For agentic workers:** Triển khai qua Codex (`codex exec`, sandbox `workspace-write`) theo CLAUDE.md gốc SEP490, mỗi lần một task. Steps dùng checkbox (`- [ ]`). Không commit/push.

**Goal:** Chuyển 4 ngưỡng xét Creator đối tác (số ngày, số truyện, tỷ lệ đọc hết, lượt đọc hợp lệ) từ hằng số sang `plan_settings`, để Admin chỉnh được trong dialog "Cài đặt gói dịch vụ".

**Architecture:** Thêm 4 cột vào bảng singleton `plan_settings`, theo đúng mẫu `ValidReadsPer*`: entity, EF config, check constraint, migration, seed, DTO, validate. `CreatorStatisticsService.GetPartnerProgressAsync` đọc ngưỡng qua `IPlanSettingsProvider` (đã inject sẵn) và trả thêm `WindowDays`. Frontend thêm một section vào tab Nhà sáng tạo và bỏ chữ "90 ngày" ghi cứng.

**Tech Stack:** .NET 10 / EF Core (PostgreSQL) / xUnit + Moq; Next.js + Vitest.

**Spec:** `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-08-partner-criteria-settings-design.md`

## Global Constraints

- Mặc định đúng bằng hằng số cũ: `PartnerWindowDays = 90`, `PartnerMinPublishedStories = 10`, `PartnerMinCompletionPercent = 60`, `PartnerMinValidReads = 600`.
- Khoảng hợp lệ: ngày 30–365; truyện 1–1000; % 0–100; lượt 0–1 000 000.
- Message lỗi (chính xác từng ký tự):
  - `"Số ngày tính tiêu chí đối tác phải từ 30 đến 365."`
  - `"Số truyện công khai tối thiểu để lên đối tác phải từ 1 đến 1000."`
  - `"Tỷ lệ đọc hết tối thiểu để lên đối tác phải từ 0 đến 100%."`
  - `"Số lượt đọc hợp lệ tối thiểu để lên đối tác phải từ 0 đến 1.000.000."`
- Request: 4 trường `int?`. `null` thì giữ giá trị đang lưu.
- Không đổi `key` tiêu chí. `completion_rate.Target` vẫn là tỷ lệ 0–1 (`percent / 100m`). Không đổi `CreatorTierService.Decide`, không đổi quyền endpoint.
- Tiêu chí `no_violation_removals` giữ nguyên (`Target = 0`).
- Không sửa kỳ vọng test cũ để cho pass. Bổ sung trường mới vào fixture dữ liệu đầu vào thì được.
- Không commit/push. Không đọc/in `appsettings.*.json`, `.env`.
- Frontend: chữ tiếng Việt; màu chỉ từ `styles/tokens.css`; cỡ chữ `--fs-*`; import `@/app/...`; không `../`.

## Review Focus

1. **Client cũ không gửi 4 trường:** giá trị đang lưu phải giữ nguyên, không về 0. Task 1 có test `Update_PartnerCriteriaOmitted_KeepsStoredValues`.
2. **Migration trên DB đang chạy:** dòng Id = 1 phải nhận 90/10/60/600. Task 1 có bước đọc lại `defaultValue` trong migration và snapshot.
3. **Admin đặt tỷ lệ đọc hết 0%, Creator chưa có phiên đọc nào:** tiêu chí phải đạt (`0 >= 0`). Task 2 có test `Content_PartnerProgress_ZeroCompletionPercent_MetWithoutSessions`.
4. **Frontend chạy với Backend cũ (thiếu 4 trường):** dialog không được khóa nút Lưu của các trường khác. Task 3 cho `toDraft` dùng mặc định 90/10/60/600 khi trường thiếu (quyết định của Claude, ghi vào spec 5.1) và có test.
5. **Backend cũ không trả `windowDays`:** nhãn hiện không kèm số ngày, không tự điền 90. Task 4 có test.

---

### Task 1: Lưu và chỉnh 4 ngưỡng trong cấu hình chung (Backend)

**Việc này làm gì (nói dễ hiểu):**
Thêm 4 ô cấu hình mới vào bảng cài đặt chung của hệ thống: số ngày tính, số truyện công khai tối thiểu, tỷ lệ đọc hết tối thiểu và số lượt đọc hợp lệ tối thiểu để lên đối tác. Admin đọc và lưu các ô này qua API cài đặt hiện có. Giá trị nằm ngoài khoảng cho phép bị từ chối kèm thông báo rõ ràng. Dữ liệu đang có nhận đúng các con số đang áp dụng, nên sau khi nâng cấp không có gì thay đổi.

**Cần thêm / còn thiếu:**
- Đã có: bảng `plan_settings` (một dòng), `GET/PUT admin/settings` trong `PaymentController`, `PlanSettingsService` (validate, audit `PlanSettingsUpdated`), mẫu nullable "giữ giá trị khi bỏ trống" của `ValidReadsPer*`.
- Cần thêm: 4 cột, check constraint `CK_plan_settings_partner_criteria`, migration `AddPartnerCriteriaToPlanSettings`, 4 trường trong DTO/request, 4 nhánh validate, cập nhật seed và dbml.
- Còn thiếu / ngoài phạm vi: thống kê chưa dùng cấu hình (Task 2); giao diện (Task 3); tài liệu API (Task 5).

**Files:**
- Modify: `src/Core/StoryPlatform.Domain/Entities/PlanSettings.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/PlanBenefits/DTOs/PlanSettingsDtos.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/PlanBenefits/Services/PlanSettingsService.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/PlanSettingsConfiguration.cs`
- Create: `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AddPartnerCriteriaToPlanSettings.cs` + `.Designer.cs` (sinh bằng `dotnet ef migrations add`)
- Modify: `src/Core/StoryPlatform.Infrastructure/Migrations/ApplicationDbContextModelSnapshot.cs` (EF tự sinh)
- Modify: `Database/Seed/68_plan_settings.sql`, `Database/ai_storytelling_platform.dbml`
- Test: `tests/StoryPlatform.UnitTests/Features/PlanBenefits/PlanSettingsServiceTests.cs`

**Interfaces:**
- Produces (Task 2 và 3 dùng):
  - `PlanSettings`: `const int DefaultPartnerWindowDays = 90`, `DefaultPartnerMinPublishedStories = 10`, `DefaultPartnerMinCompletionPercent = 60`, `DefaultPartnerMinValidReads = 600`; property `int PartnerWindowDays`, `int PartnerMinPublishedStories`, `int PartnerMinCompletionPercent`, `int PartnerMinValidReads` khởi tạo bằng các hằng đó.
  - `PlanSettingsService`: `const int MinPartnerWindowDays = 30, MaxPartnerWindowDays = 365, MinPartnerMinPublishedStories = 1, MaxPartnerMinPublishedStories = 1000, MaxPartnerMinCompletionPercent = 100, MaxPartnerMinValidReads = 1_000_000`.
  - `PlanSettingsDto`: 4 property `int` cùng tên. `UpdatePlanSettingsRequestDto`: 4 property `int?` cùng tên.
  - JSON: `partnerWindowDays`, `partnerMinPublishedStories`, `partnerMinCompletionPercent`, `partnerMinValidReads`.

- [ ] **Step 1: Viết test fail trong `PlanSettingsServiceTests`**

  Thêm helper `PartnerCriteriaRequest(int? days, int? stories, int? percent, int? reads)` (dựa trên `Defaults()`, giống `ValidReadLimitsRequest`) và `AssertPartnerCriteria((int, int, int, int) expected, PlanSettingsDto s)`.
  - `Get_ReturnsDefaults` và `Get_NoRow_ReturnsDefaults`: thêm `AssertPartnerCriteria((90, 10, 60, 600), settings)`.
  - `Update_PartnerCriteria_AreSavedAuditedAndReturned`: gửi `(30, 3, 50, 100)`. Kết quả `UpdateAsync` và `GetAsync` đều là `(30, 3, 50, 100)`. `_audit` được gọi với action `"PlanSettingsUpdated"`, và `after` là `PlanSettingsDto` có `PartnerWindowDays == 30`.
  - `Update_PartnerCriteriaOmitted_KeepsStoredValues`: lưu `(45, 5, 70, 300)`, rồi `UpdateAsync(AdminId, Defaults())`. Cả hai lần đọc đều là `(45, 5, 70, 300)`.
  - `Update_PartnerCriterionOutOfRange_Throws` (Theory, `BadRequestException.Message` khớp đúng message trong Global Constraints):
    `(29,null,null,null)`, `(366,…)`, `(null,0,…)`, `(null,1001,…)`, `(null,null,-1,null)`, `(null,null,101,null)`, `(null,null,null,-1)`, `(null,null,null,1_000_001)`.
  - `Update_PartnerCriterionAtBoundary_Saves` (Theory): `(30,1,0,0)`, `(365,1000,100,1_000_000)`.

- [ ] **Step 2: Chạy, thấy fail (lỗi biên dịch vì chưa có property)**

  Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~PlanSettingsServiceTests"`
  Expected: build error `'PlanSettingsDto' does not contain a definition for 'PartnerWindowDays'`.

- [ ] **Step 3: Entity, DTO, service**

  - `PlanSettings`: thêm hằng và property theo Interfaces. Sửa comment `/// Hạn mức Creator đối tác; chỉ lưu, chưa có hạng đối tác.` thành `/// Hạn mức hằng tháng của Creator đối tác.`.
  - `PlanSettingsDtos.cs`: thêm 4 property vào DTO và request. Comment request: `/// Bỏ trống thì giữ giá trị hiện tại.`. Sửa comment `— chỉ lưu, chưa có hạng đối tác` tương tự.
  - `PlanSettingsService.UpdateAsync`: `settings.PartnerWindowDays = request.PartnerWindowDays ?? settings.PartnerWindowDays;` và tương tự cho 3 trường còn lại.
  - `Validate`: 4 nhánh `is < Min or > Max` với message ở Global Constraints. Đặt sau nhánh `ValidReadsPerFamilyPerMonth`.
  - `Map`: thêm 4 trường.

- [ ] **Step 4: Chạy lại test service**

  Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~PlanSettingsServiceTests"`
  Expected: PASS toàn bộ, kể cả test cũ.

- [ ] **Step 5: EF config và migration**

  - `PlanSettingsConfiguration`:
    - Thêm `table.HasCheckConstraint("CK_plan_settings_partner_criteria", ...)`. SQL dựng từ hằng của `PlanSettingsService`: `"PartnerWindowDays" BETWEEN 30 AND 365 AND "PartnerMinPublishedStories" BETWEEN 1 AND 1000 AND "PartnerMinCompletionPercent" BETWEEN 0 AND 100 AND "PartnerMinValidReads" BETWEEN 0 AND 1000000`.
    - Thêm `builder.Property(x => x.PartnerWindowDays).HasDefaultValue(PlanSettings.DefaultPartnerWindowDays);` và tương tự cho 3 cột còn lại.
  - Sinh migration, chạy từ thư mục repo Backend:
    `dotnet ef migrations add AddPartnerCriteriaToPlanSettings --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api`
    (nếu lệnh cần project/startup khác, dùng cặp mà các migration trước đã dùng; không đọc appsettings).
  - Mở file migration vừa sinh và kiểm: 4 `AddColumn<int>` có `defaultValue` lần lượt 90, 10, 60, 600 và `nullable: false`; có `AddCheckConstraint("CK_plan_settings_partner_criteria", ...)`; `Down` gỡ constraint và 4 cột.

- [ ] **Step 6: Seed và dbml**

  - `Database/Seed/68_plan_settings.sql`: thêm 4 cột `"PartnerWindowDays", "PartnerMinPublishedStories", "PartnerMinCompletionPercent", "PartnerMinValidReads"` với giá trị `90, 10, 60, 600`. Cập nhật dòng comment đầu file để nhắc tiêu chí đối tác.
  - `Database/ai_storytelling_platform.dbml` bảng `plan_settings`: thêm 4 dòng `PartnerMinCompletionPercent int [not null]`... theo thứ tự chữ cái như bảng đang dùng. Thêm `CK_plan_settings_partner_criteria: ...` vào `Note`.

- [ ] **Step 7: Build và chạy test**

  Run: `dotnet build` rồi `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~PlanSettings"`
  Expected: build 0 error; PASS.

---

### Task 2: Tính tiến độ đối tác theo cấu hình (Backend)

**Việc này làm gì (nói dễ hiểu):**
Phần tính "Creator này đã đủ điều kiện lên đối tác chưa" sẽ đọc các ngưỡng Admin đã cài thay vì các con số viết cứng. Vì việc xét cấp hằng tháng dùng chung phép tính này, ngưỡng mới cũng áp dụng cho lần xét tháng tới. Kết quả trả thêm số ngày đang dùng để tính, để giao diện ghi đúng "trong N ngày gần nhất".

**Cần thêm / còn thiếu:**
- Đã có: `CreatorStatisticsService` đã nhận `IPlanSettingsProvider?` và có `GetPlanSettingsAsync` (trả `new PlanSettings()` khi không có provider); `CreatorTierService` gọi `GetPartnerProgressAsync` nên không cần sửa.
- Cần thêm: bỏ 4 hằng `Partner*`; đọc settings một lần mỗi lần gọi; `PartnerProgressDto.WindowDays`.
- Còn thiếu / ngoài phạm vi: không xét lại Creator đã xét trong tháng; không lưu ngưỡng vào `creator_tier_evaluations` (spec mục 2).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs:29-33, 108-154`
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorStatistics/DTOs/CreatorStatisticsDtos.cs:103-121`
- Test: `tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`

**Interfaces:**
- Consumes: 4 property và hằng `Default*` của `PlanSettings` (Task 1).
- Produces: `PartnerProgressDto.WindowDays : int` (JSON `windowDays`). Chữ ký `GetPartnerProgressAsync` không đổi.

- [ ] **Step 1: Viết test fail**

  Thêm helper `ContentSutWith(Action<PlanSettings> configure)`: seed `PlanSettings { Id = SingletonId }` đã qua `configure`, tạo `PlanSettingsProvider(_store)` rồi `new CreatorStatisticsService(_store, new RevenueStatisticsService(_store, settings), settings, Quota(), new FixedClock(ContentNow))`.
  - Sửa `Content_PartnerProgress_ReportsEachCriterion_AndViolationRemovalBreaksEligibility`, chỉ **thêm** assert: `Assert.Equal(90, progress.WindowDays)` và `Assert.Equal((10m, 0.6m, 600m, 0m), targets của 4 tiêu chí)`.
  - `Content_PartnerProgress_UsesConfiguredThresholds`: `ContentSutWith(s => { s.PartnerMinPublishedStories = 2; s.PartnerMinValidReads = 0; s.PartnerMinCompletionPercent = 0; })`. Creator có sẵn 2 truyện Published, 0 lượt đọc, nên `IsEligible == true` và `Target` lần lượt là `(2m, 0m, 0m, 0m)`. Cùng dữ liệu nhưng dùng `ContentSut()` thì `IsEligible == false`.
  - `Content_PartnerProgress_ZeroCompletionPercent_MetWithoutSessions`: `PartnerMinCompletionPercent = 0`, không có phiên đọc. `criteria[1]` có `Current == 0m` và `Met == true`.
  - `Content_PartnerProgress_CompletionPercentIsComparedAsRate` (Theory): `PartnerMinCompletionPercent = 50`. Seed phiên đọc mở trên truyện Published sao cho tỷ lệ = 0.5 thì `Met == true`; tỷ lệ 0.25 (1/4) thì `Met == false`. Cả hai trường hợp `Target == 0.5m`.
  - `Content_PartnerProgress_WindowDaysLimitsWhatIsCounted`: `PartnerWindowDays = 30`. Với `ContentNow` = 2026-11-30, `WindowStart == 2026-10-31` và `WindowDays == 30`. Seed 1 phiên đọc Completed (có subscription bao trùm) vào `ContentNow.AddDays(-40)` và 1 vào `ContentNow.AddDays(-20)`. Với window 30 thì `valid_reads.Current == 1`; với `ContentSut()` (90 ngày) thì `== 2`.

- [ ] **Step 2: Chạy, thấy fail**

  Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorStatisticsServiceTests.Content_PartnerProgress"`
  Expected: build error `'PartnerProgressDto' does not contain a definition for 'WindowDays'`.

- [ ] **Step 3: Sửa service và DTO**

  - Xóa 4 hằng `Partner*` (dòng 29-33) và comment đi kèm.
  - Trong `GetPartnerProgressAsync` (private): `var settings = await GetPlanSettingsAsync(cancellationToken);` đặt trước vòng lặp. Thay `PartnerWindowDays` → `settings.PartnerWindowDays`, `PartnerMinPublishedStories` → `settings.PartnerMinPublishedStories`, `PartnerMinValidReads` → `settings.PartnerMinValidReads`. Thêm `var minCompletionRate = settings.PartnerMinCompletionPercent / 100m;` và dùng làm `Target`/ngưỡng của `completion_rate`.
  - Gán `WindowDays = settings.PartnerWindowDays` vào `PartnerProgressDto`.
  - Sửa comment XML của hàm và của `PartnerProgressDto`: thay "90 ngày" bằng "số ngày cấu hình trong `PlanSettings.PartnerWindowDays` (mặc định 90)".

- [ ] **Step 4: Chạy test liên quan**

  Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorStatisticsServiceTests|FullyQualifiedName~CreatorTierServiceTests|FullyQualifiedName~AdminStatistics|FullyQualifiedName~Wave3StoryTrashTests"`
  Expected: PASS.

- [ ] **Step 5: Toàn bộ unit test Backend**

  Run: `dotnet build` rồi `dotnet test tests/StoryPlatform.UnitTests`
  Expected: 0 failed.

---

### Task 3: Mục "Tiêu chí lên nhà sáng tạo đối tác" trong dialog cài đặt (Frontend)

**Việc này làm gì (nói dễ hiểu):**
Trong cửa sổ "Cài đặt gói dịch vụ", tab Nhà sáng tạo có thêm một mục gồm 4 ô để Admin nhập ngưỡng lên đối tác. Ô nào nhập sai khoảng thì tab bị đánh dấu lỗi và không lưu được. Dưới mục có ghi chú: ngưỡng mới áp dụng từ lần xét cấp tháng sau. Đồng thời bỏ nhãn "Chưa áp dụng" đã cũ ở mục Hạn mức đối tác.

**Cần thêm / còn thiếu:**
- Đã có: `PlanSettingsDialog` (draft, validate theo `INTEGER_RANGES`, đánh dấu tab, chỉ hiện nút Lưu khi có thay đổi), `PlanNumberField`, mẫu `PlanValidReadSection`.
- Cần thêm: section mới, 4 key trong draft/body/tab, mặc định khi API thiếu trường.
- Còn thiếu / ngoài phạm vi: nhãn "90 ngày" ở màn tiến độ (Task 4).

**Files:**
- Create: `AI_Storytelling_Frontend/src/app/features/staff/plan-settings/PlanPartnerCriteriaSection.tsx`
- Modify: `AI_Storytelling_Frontend/src/app/types/planSettings.ts`
- Modify: `AI_Storytelling_Frontend/src/app/features/staff/PlanSettingsDialog.tsx`
- Modify: `AI_Storytelling_Frontend/src/app/features/staff/plan-settings/PlanSettingsTabs.tsx`
- Modify: `AI_Storytelling_Frontend/src/app/features/staff/plan-settings/PlanQuotaSections.tsx:71`
- Test: `AI_Storytelling_Frontend/src/tests/unit/staff/planSettingsTabs.test.tsx`

**Interfaces:**
- Consumes: JSON từ Task 1 (`partnerWindowDays`, `partnerMinPublishedStories`, `partnerMinCompletionPercent`, `partnerMinValidReads`).
- Produces: `export const partnerCriteriaFields` (readonly array `{ key, label, min, max, suffix }`) và `export default function PlanPartnerCriteriaSection({ draft, onChange }: PlanFreeSectionsProps)`.

- [ ] **Step 1: Viết test fail trong `planSettingsTabs.test.tsx`**

  Bổ sung 4 trường (90/10/60/600) vào object `PlanSettings` mẫu (dòng ~92).
  - Tab Nhà sáng tạo hiện 4 ô với nhãn bắt đầu bằng "Số ngày tính", "Số truyện công khai tối thiểu", "Tỷ lệ đọc hết tối thiểu", "Lượt đọc hợp lệ tối thiểu" và giá trị 90/10/60/600.
  - Nhập `29` vào "Số ngày tính" thì tab Nhà sáng tạo có trạng thái lỗi (theo cách test hiện có kiểm trạng thái `invalid`) và không có nút "Lưu thay đổi".
  - Nhập `45` rồi lưu (confirm mock trả true) thì body gửi `updateSettings` có `partnerWindowDays: 45`, `partnerMinPublishedStories: 10`, `partnerMinCompletionPercent: 60`, `partnerMinValidReads: 600`.
  - API trả settings **không có** 4 trường: ô hiện 90/10/60/600. Sửa một trường khác hợp lệ thì nút "Lưu thay đổi" vẫn hiện.
  - Mục "Hạn mức đối tác" không còn chữ "Chưa áp dụng".

- [ ] **Step 2: Chạy, thấy fail**

  Run (trong `AI_Storytelling_Frontend/src`): `npx vitest run tests/unit/staff/planSettingsTabs.test.tsx`
  Expected: FAIL, không tìm thấy nhãn "Số ngày tính".

- [ ] **Step 3: Cài đặt**

  - `planSettings.ts`: thêm 4 trường `number` (kèm JSDoc tiếng Việt) vào `PlanSettings`.
  - `PlanPartnerCriteriaSection.tsx` theo mẫu `PlanValidReadSection`:
    - `partnerCriteriaFields` gồm `partnerWindowDays` "Số ngày tính" 30–365 "ngày"; `partnerMinPublishedStories` "Số truyện công khai tối thiểu" 1–1000 "truyện"; `partnerMinCompletionPercent` "Tỷ lệ đọc hết tối thiểu" 0–100 "%"; `partnerMinValidReads` "Lượt đọc hợp lệ tối thiểu" 0–1000000 "lượt".
    - Nhãn ô dạng `${label} * (${min}–${max})`. Icon `Award`, tiêu đề "Tiêu chí lên nhà sáng tạo đối tác".
    - Chú thích `<small>`: "Không có truyện bị gỡ vì vi phạm là tiêu chí bắt buộc. Ngưỡng mới áp dụng từ lần xét cấp tháng sau; nhà sáng tạo đã được xét trong tháng này không bị xét lại."
  - `PlanSettingsDialog.tsx`:
    - Thêm 4 key vào `DraftState`, `SETTINGS_KEYS` và body (`Math.floor(Number(...))`).
    - `toDraft` dùng `settings.partnerWindowDays ?? 90` (tương tự 10/60/600) và khai báo `DEFAULT_PARTNER_CRITERIA` một chỗ.
    - `INTEGER_RANGES` thêm `...Object.fromEntries(partnerCriteriaFields.map(({ key, min, max }) => [key, [min, max] as const]))`.
    - `isFieldDirty`: so với `original[key] ?? DEFAULT_PARTNER_CRITERIA[key]` cho 4 key này.
    - Render `<PlanPartnerCriteriaSection>` sau `<PlanQuotaSections>` trong tab `creators`.
  - `PlanSettingsTabs.tsx`: thêm 4 key vào `keys` của tab `creators`.
  - `PlanQuotaSections.tsx`: xóa `<span className="cp-gold-badge">Chưa áp dụng</span>`.

- [ ] **Step 4: Chạy test, lint, build**

  Run (trong `AI_Storytelling_Frontend/src`): `npx vitest run tests/unit/staff/planSettingsTabs.test.tsx tests/unit/staff/adminPlansLibraryLimit.test.tsx`, rồi `npm run lint`, rồi `npm run build`
  Expected: PASS; lint 0 error; build thành công.

---

### Task 4: Bỏ chữ "90 ngày" ghi cứng ở màn tiến độ đối tác (Frontend)

**Việc này làm gì (nói dễ hiểu):**
Màn thống kê của Creator và cửa sổ "Cấp đối tác" của Admin đang ghi cứng "90 ngày". Khi Admin đổi số ngày, các chữ này phải hiện đúng số mới theo giá trị API trả về. Nếu API cũ chưa trả số ngày thì chỉ bỏ phần số ngày, không đoán.

**Cần thêm / còn thiếu:**
- Đã có: `partnerProgress.windowStart/windowEnd` và nhãn tiêu chí trong `CreatorContentTab`, `CreatorPartnerTierDialog`.
- Cần thêm: trường `windowDays?` trong 2 kiểu; nhãn dùng số ngày.
- Còn thiếu / ngoài phạm vi: Mobile chưa hiện tiến độ đối tác (đã grep, không có).

**Files:**
- Modify: `AI_Storytelling_Frontend/src/app/types/backendContracts.ts:3378` (`PartnerProgressDto`)
- Modify: `AI_Storytelling_Frontend/src/app/types/creatorAdmin.ts:13` (`PartnerProgress`)
- Modify: `AI_Storytelling_Frontend/src/app/features/staff/CreatorContentTab.tsx:132`
- Modify: `AI_Storytelling_Frontend/src/app/features/staff/CreatorPartnerTierDialog.tsx:11-22`
- Test: `AI_Storytelling_Frontend/src/tests/unit/staff/creatorStatistics.test.tsx`

**Interfaces:**
- Consumes: JSON `partnerProgress.windowDays` (Task 2).
- Produces: không có.

- [ ] **Step 1: Viết test fail trong `creatorStatistics.test.tsx`**
  - Với `partnerProgress.windowDays = 30`, InfoTip của mục tiến độ có text "Tính trong 30 ngày gần nhất. Đạt cả 4 tiêu chí để lên hạng đối tác."
  - Không có `windowDays`: text là "Tính trong những ngày gần nhất theo cấu hình. Đạt cả 4 tiêu chí để lên hạng đối tác." và không chứa "90".

- [ ] **Step 2: Chạy, thấy fail**

  Run: `npx vitest run tests/unit/staff/creatorStatistics.test.tsx`
  Expected: FAIL, text vẫn là "90 ngày".

- [ ] **Step 3: Cài đặt**
  - Thêm `windowDays?: number` vào 2 kiểu.
  - `CreatorContentTab`: dựng text InfoTip theo 2 trường hợp ở Step 1.
  - `CreatorPartnerTierDialog`: nhãn tiêu chí dùng hậu tố `(${days} ngày)` khi có `tier.progress.windowDays`, không có thì bỏ hậu tố. Cách tổ chức (hàm hay map) do người code chọn. Sửa JSDoc dòng 22 bỏ "90 ngày".

- [ ] **Step 4: Chạy toàn bộ test, lint, build Frontend**

  Run: `npm test`, `npm run lint`, `npm run build`
  Expected: PASS / 0 error / build OK.

---

### Task 5: Cập nhật tài liệu (Claude tự làm, không giao Codex)

**Việc này làm gì (nói dễ hiểu):**
Sửa tài liệu API cho khớp hành vi mới, để người làm Frontend/Mobile và người test đọc đúng ngưỡng và trường mới.

**Cần thêm / còn thiếu:**
- Đã có: mục `CreatorContentStatisticsDto` trong `docs/API_FRONTEND_ACTOR_FLOWS.md` (~dòng 2516). Mục này đang sai: `valid_reads ≥200`, "tier hiện luôn Creator", "chưa nâng hạng".
- Cần thêm: ngưỡng lấy từ `plan_settings` (mặc định 10 / 0.6 / 600, cửa sổ 90 ngày); trường `windowDays`; 4 trường mới của `GET/PUT admin/settings` nếu tài liệu có mục này.
- Còn thiếu / ngoài phạm vi: file HTML hướng dẫn test API, chỉ làm khi người dùng yêu cầu.

**Files:**
- Modify: `docs/API_FRONTEND_ACTOR_FLOWS.md`

- [ ] **Step 1:** Sửa đoạn ~2516 và tìm mục `admin/settings` (grep `admin/settings`, `PlanSettings`) để bổ sung 4 trường.

---

## Thứ tự và song song

- Task 1 → Task 2 (Task 2 dùng property của Task 1). Cả hai ở repo Backend.
- Task 3 và Task 4 ở repo Frontend, không đụng chung file. Có thể chạy song song với nhau và với Backend (chỉ dựa vào hợp đồng JSON ở mục Interfaces).
- Task 5 làm sau khi review xong Task 2.
- Deploy: Backend trước, Frontend sau.
