# Tính lượt đọc thư viện (kể cả đọc lại) — Implementation Plan

> **For agentic workers:** Thực hiện từng task theo thứ tự, mỗi task theo TDD (test fail → code → test pass). Steps dùng checkbox (`- [ ]`). Không commit — chủ repo tự commit.

**Goal:** Hạn mức thư viện tính theo lượt đọc (1 truyện / 1 ngày VN / cả nhà, đọc lại cũng tính): Miễn phí 7/tuần, Gói Đọc 60/chu kỳ, Gói Sáng tạo không giới hạn. Chu kỳ đã mua giữ quy tắc cũ.

**Architecture:** Cờ `LibraryLimitRule` (NewStories/Reads) chốt trên `PaymentTransaction` cạnh `NewLibraryStoriesLimit`. `PlanBenefitService` trả quy tắc của kỳ; `PlanUsageService` có thêm cách đếm lượt đọc; `ChildReadingService` rẽ nhánh theo quy tắc. Migration thêm cột và đổi số 24→60, 3→7 có điều kiện.

**Tech Stack:** .NET 10, EF Core (PostgreSQL), xUnit; Next.js/React + TypeScript, Vitest.

**Spec:** `docs/superpowers/specs/2026-11-29-library-read-quota-design.md` (và spec gốc `2026-11-28-reading-plan-cycle-library-limit-design.md`).

## Global Constraints

- `enum LibraryLimitRule { NewStories = 0, Reads = 1 }` (Domain/Enums). DTO dùng chuỗi `"NewStories"` / `"Reads"`.
- Một lượt = cặp khác nhau `(StoryId, VietnamTime.LocalDate(StartedAt))` của phiên mới, gộp mọi hồ sơ trẻ của `OwnerUserId`, chỉ truyện `Scope == Creator`, bỏ phiên `FamilyConfirmationId != null` và phiên có waiver sự kiện.
- Thông báo (chính xác):
  - `"Đã dùng hết {0} lượt đọc thư viện trong tuần. Lượt đọc mới có lại vào thứ Hai."`
  - `"Đã dùng hết {0} lượt đọc thư viện trong chu kỳ. Lượt đọc mới có lại từ ngày {1:dd/MM/yyyy} nếu gia hạn gói."`
- Migration `AddLibraryLimitRuleToPaymentTransactions` là migration **được yêu cầu rõ**: thêm cột (dòng cũ = `NewStories`) và `UPDATE` có điều kiện (Reading 24 → 60; Free 3 → 7); `Down` đối xứng.
- Chuỗi Frontend:
  - `Lượt đọc thư viện: {used}/{limit} trong chu kỳ|trong tuần · làm mới ngày {dd/MM/yyyy}`
  - `Lượt đọc thư viện: không giới hạn`
  - `Đã dùng hết lượt đọc thư viện. Đọc lại truyện cũ cũng tính lượt.`
  - `{n} lượt đọc thư viện mỗi chu kỳ (đọc lại cũng tính)`
  - Nhãn: `Lượt đọc thư viện mỗi chu kỳ`, `Lượt đọc thư viện mỗi tuần`; ghi chú `Đọc lại cũng tính; mỗi truyện một lượt mỗi ngày.`
- Không đổi tên cột/trường; không đổi lượt đọc hợp lệ của Creator; không commit/push/branch; không đọc `appsettings.*.json`, `.env`.

## Review Focus

1. Admin đã tự đổi Gói Đọc thành 30, hoặc Miễn phí thành 5 → migration **không** ghi đè. *(Task 1: kiểm SQL `UPDATE … WHERE … = 24` / `= 3`)*
2. Lượt đọc qua nửa đêm UTC nhưng cùng ngày VN → 1 lượt. *(Task 2: `CountReads_SameVietnamDayAcrossUtcMidnight_IsOne`)*
3. Hết lượt rồi tiếp tục phiên còn mở của truyện chưa tính hôm nay → bị chặn. *(Task 3: `StartReading_ReadsExhausted_ResumeOpenSessionNotCountedToday_Forbidden`)*
4. Gia đình đang ở chu kỳ giao dịch cũ (`NewStories`, 24) → hành vi y như trước, kể cả đọc lại miễn phí. *(Task 3: test cũ của `ChildReadingLibraryLimitTests` giữ nguyên + `StartReading_LegacyNewStoriesCycle_RereadStillFree`)*
5. Frontend gọi Backend cũ chưa có `libraryLimitRule` → hiện dòng "Truyện thư viện mới" như cũ. *(Task 4: `falls back to new-story wording without rule`)*

---

### Task 1: Cờ quy tắc trên giao dịch, migration, seed

**Việc này làm gì (nói dễ hiểu):**
Mỗi đơn mua gói giờ ghi thêm "đơn này dùng quy tắc nào". Đơn cũ là "truyện mới", đơn mới là "lượt đọc". Cùng lúc, đổi con số trên dữ liệu thật: Gói Đọc 24 thành 60, mức Miễn phí 3 thành 7, và chỉ đổi khi Admin chưa tự sửa con số đó.

**Cần thêm / còn thiếu:**
- Đã có: `PaymentTransaction.NewLibraryStoriesLimit` chốt trong `PaymentService` (chỗ tạo `new PaymentTransaction`); seed 37 và 72; `PlanSettings.FreeWeeklyNewLibraryStories = 3`.
- Cần thêm: enum, cột + migration có `UPDATE`, gán quy tắc lúc tạo giao dịch, sửa seed và giá trị mặc định.
- Còn thiếu / ngoài phạm vi: dùng quy tắc để đếm và chặn (Task 2–3).

**Files:**
- Create: `src/Core/StoryPlatform.Domain/Enums/LibraryLimitRule.cs`
- Modify: `src/Core/StoryPlatform.Domain/Entities/PaymentTransaction.cs`, `src/Core/StoryPlatform.Domain/Entities/PlanSettings.cs` (mặc định 7)
- Create: migration `…_AddLibraryLimitRuleToPaymentTransactions.cs` + `.Designer.cs`; Modify `ApplicationDbContextModelSnapshot.cs` (sinh bằng `dotnet ef migrations add`, rồi thêm `migrationBuilder.Sql(...)` cho 2 câu `UPDATE` và `Down` đối xứng; đặt timestamp sau migration cuối)
- Modify: `src/Core/StoryPlatform.Application/Features/Payments/Services/PaymentService.cs`
- Modify: `Database/Seed/37_subscription_plans.sql` (Gói Đọc 60), `Database/Seed/72_plan_settings.sql` (Free 7), cập nhật comment
- Test: `tests/StoryPlatform.UnitTests/Features/Payments/PaymentServiceTests.cs`

**Interfaces:**
- Produces: `LibraryLimitRule`; `PaymentTransaction.LibraryLimitRule` (mặc định `NewStories`).

- [ ] **Step 1: Test fail:** `CreatePayment_ReadingAndCreative_RuleReads`, `CreatePayment_AddOnAndCreatorPack_RuleNewStories`, `PaymentTransaction_DefaultRule_IsNewStories`, `PlanSettings_DefaultFreeLibraryLimit_Is7`.
- [ ] **Step 2: Chạy** `--filter "FullyQualifiedName~PaymentServiceTests|FullyQualifiedName~PlanSettings"` → FAIL.
- [ ] **Step 3: Implement** enum, property, gán quy tắc, mặc định 7, seed.
- [ ] **Step 4: Migration** như mục Files. Kiểm bằng `dotnet ef migrations script <migration trước> <migration mới> --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api --no-build`: có `ADD "LibraryLimitRule"` với default 0, và đúng 2 `UPDATE` có `WHERE` theo giá trị cũ. Không chạy lên DB.
- [ ] **Step 5: Chạy lại** → PASS; `dotnet build StoryPlatform.sln` → 0 lỗi.

> **Quyết định khi triển khai (2026-11-29):** Các test cũ kiểm **giá trị mặc định** của hạn mức Miễn phí: `PlanBenefitServiceTests.GetForUser_NoActiveCycle_ReturnsFreeSettings` (3 trường hợp), `GetForUser_ReadingOverride_RaisesOnlyTheTargetAccountLimit` (tài khoản dùng mặc định), `GetForUser_Creator_KeepsFreeReadingBenefits_SoOwnChildrenAreNotViewOnly`, `PlanSettingsServiceTests.Get_ReturnsDefaults`. Spec chủ động đổi mặc định 3 → 7, và Creator dùng chung cấu hình Miễn phí. Được đổi **đúng kỳ vọng 3 → 7** ở các test này, không đổi gì khác; liệt kê trong báo cáo.

---

### Task 2: Quyền lợi trả quy tắc và hàm đếm lượt đọc

**Việc này làm gì (nói dễ hiểu):**
Khi hệ thống hỏi "gia đình này đang dùng quy tắc nào", câu trả lời có thêm loại quy tắc. Đồng thời có hàm đếm số lượt đọc trong kỳ theo đúng định nghĩa: mỗi truyện mỗi ngày tính một lượt, cả nhà dùng chung.

**Cần thêm / còn thiếu:**
- Đã có: `PlanBenefitsDto` (period/start/resetsAt), `PlanBenefitService` đọc giao dịch theo `PaymentId`; `PlanUsageService.FirstOpenedLibraryStoriesAsync` (lọc truyện Creator + `FamilyConfirmationId == null`), lọc waiver bằng `TelemetryLog` `EventWeeklyLimitWaiver`.
- Cần thêm: `PlanBenefitsDto.LibraryLimitRule` + hằng; 2 hàm mới trong `IPlanUsageService`.
- Còn thiếu / ngoài phạm vi: chặn khi mở truyện, quota, trang Admin (Task 3).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/PlanBenefits/DTOs/PlanBenefitsDto.cs`, `.../Services/PlanBenefitService.cs`, `.../Interfaces/IPlanUsageService.cs`, `.../Services/PlanUsageService.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/PlanBenefits/PlanBenefitServiceTests.cs`, `.../PlanUsageServiceTests.cs`

**Interfaces:**
- Consumes: Task 1.
- Produces:
  - `PlanBenefitsDto.LibraryLimitRule : string` (hằng `NewStoriesRule = "NewStories"`, `ReadsRule = "Reads"`).
  - `Task<int> CountLibraryReadsInPeriodAsync(int ownerUserId, DateTime periodStart, DateTime periodEnd, CancellationToken cancellationToken = default)`
  - `Task<bool> HasCountedLibraryReadTodayAsync(int ownerUserId, int storyId, DateTime utcNow, CancellationToken cancellationToken = default)`

- [ ] **Step 1: Test fail:**
  - Benefits: `GetForUser_CycleFromReadsTransaction_RuleReads`, `GetForUser_CycleFromLegacyTransaction_RuleNewStories`, `GetForUser_Free_RuleReads`, `GetForUser_Creator_RuleReads`.
  - Usage: `CountReads_SameStorySameDay_TwoChildrenThreeSessions_IsOne`, `CountReads_SameStoryTwoDays_IsTwo`, `CountReads_SameVietnamDayAcrossUtcMidnight_IsOne` (23:30 UTC ngày 14 + 01:00 UTC ngày 15), `CountReads_ExcludesFamilyPackageWaiverAndNonLibrary`, `CountReads_OnlyInsidePeriod`, `HasCountedToday_TrueOnlyForNonWaivedSessionStartedTodayVietnam`.
- [ ] **Step 2: Chạy** `--filter "FullyQualifiedName~PlanBenefitServiceTests|FullyQualifiedName~PlanUsageServiceTests"` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Chạy lại** → PASS (test cũ giữ nguyên kỳ vọng).

---

### Task 3: Chặn khi mở truyện, quota, quản lý tài khoản phụ huynh, tài liệu API

**Việc này làm gì (nói dễ hiểu):**
Khi bé mở truyện thư viện theo quy tắc lượt đọc: truyện đã tính trong hôm nay thì mở thoải mái; truyện sự kiện được miễn thì không tính; còn lại, đã đủ lượt thì chặn và báo ngày có lượt lại. Số lượt đã dùng cũng hiện đúng ở API quota và trang quản lý tài khoản phụ huynh. Gia đình đang ở chu kỳ cũ vẫn chạy như trước.

**Cần thêm / còn thiếu:**
- Đã có: `EnsureWeeklyLibraryAllowanceAsync` (khóa theo tài khoản, waiver, 2 thông báo cũ); `TokenQuotaService.BuildQuotaAsync` (`NewLibraryStoriesUsed`); `ParentAccountService` (`ParentLibraryStoriesDto`, `ParentCycleDto`).
- Cần thêm: nhánh `Reads`, 2 hằng thông báo, quota theo quy tắc, trường quy tắc trong DTO phụ huynh, tài liệu API.
- Còn thiếu / ngoài phạm vi: Frontend (Task 4); `package_design.md` (Claude sửa).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildReadingService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/TokenQuota/Services/TokenQuotaService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/Administration/DTOs/ParentAccountDtos.cs`, `.../Services/ParentAccountService.cs`
- Modify: `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`
- Test: `tests/StoryPlatform.UnitTests/Features/ReadingSessions/ChildReadingLibraryLimitTests.cs`, `.../TokenQuota/TokenQuotaServiceTests.cs`, `.../Administration/ParentAccountServiceTests.cs`

**Interfaces:**
- Consumes: Task 2.
- Produces:
  - `ChildReadingService.WeeklyLibraryReadLimitMessageFormat`, `CycleLibraryReadLimitMessageFormat` (chuỗi ở Global Constraints).
  - `ParentLibraryStoriesDto` thêm tham số cuối `string Rule`; `ParentCycleDto` thêm tham số cuối `string LibraryLimitRule`.

- [ ] **Step 1: Test fail** (`ChildReadingLibraryLimitTests`, gia đình chu kỳ `Reads` hạn mức 60 trừ khi ghi khác):
  - `StartReading_Reads_SixtiethAllowed_SixtyFirstForbidden_WithCycleMessage` (ngày `EndAt` theo giờ VN).
  - `StartReading_ReadsExhausted_StoryCountedToday_Allowed`.
  - `StartReading_ReadsExhausted_StoryReadYesterday_Forbidden`.
  - `StartReading_ReadsExhausted_ResumeOpenSessionNotCountedToday_Forbidden`.
  - `StartReading_ReadsExhausted_EventExemptStory_AllowedAndNotCounted`.
  - `StartReading_FreeReads_EighthForbidden_WithWeekMessage` (Free 7).
  - `StartReading_LegacyNewStoriesCycle_RereadStillFree` (giao dịch `NewStories`, 24; thông báo cũ).
  - `StartReading_CreativeReadsUnlimited_Allowed`.
  - Quota: `GetMyQuota_ReadsRule_UsedCountsReads`.
  - Phụ huynh: `Get_ReturnsRuleForLibraryAndCycles`.
- [ ] **Step 2: Chạy** `--filter "FullyQualifiedName~ChildReadingLibraryLimitTests|FullyQualifiedName~TokenQuotaServiceTests|FullyQualifiedName~ParentAccountServiceTests"` → FAIL.

> **Quyết định khi triển khai (2026-11-29, lần 2):** Hai test cũ kiểm hành vi cũ của mức Miễn phí mà spec chủ động đổi:
> - `TokenQuotaServiceTests.GetMyQuota_IncludesBenefitsAndUsage`: chỉ đổi kỳ vọng hạn mức mặc định 3 → 7.
> - `ChildReadingLibraryLimitTests.StartReading_FreeWeeklyLimit_Unchanged`: chuyển thành `StartReading_FreeReads_EighthForbidden_WithWeekMessage` (7 lượt đọc trong tuần thì qua, lượt thứ 8 bị 403 với thông báo tuần mới), thay cho test cũ, không giữ hai test mâu thuẫn.
>
> Không đổi test nào khác vì lý do này.
>
> **Sửa sau CI (2026-11-29, lần 4):** `tests/StoryPlatform.IntegrationTests/Api/PlanBenefitsApiTests.cs` → `FreeParent_QuotaShowsFreeBenefits` kiểm giá trị mặc định Miễn phí qua API; chỉ đổi kỳ vọng `3` → `7`, cùng loại với các test đã duyệt ở Task 1. Kiểm chứng cuối phải chạy **toàn bộ** `tests/StoryPlatform.IntegrationTests`, không lọc.
> `PlanBenefitsPostgresTests.TwoChildrenOpenThirdAndFourthNewStoriesConcurrently_OnlyOneSucceeds` (chỉ chạy khi bật `STORYPLATFORM_TEST_PG`) giữ **mục đích** kiểm khóa chống vượt hạn mức, đổi **dữ liệu** theo hạn mức Miễn phí 7 lượt đọc: mở trước 6 truyện khác nhau, hai bé đồng thời mở truyện thứ 7 và 8 → `["Forbidden", "Started"]`, tổng 7 truyện khác nhau. Đổi tên test thành `TwoChildrenOpenSeventhAndEighthStoriesConcurrently_OnlyOneSucceeds` và comment cho đúng.
>
> **Sửa test Postgres đã hỏng từ trước (2026-11-29, lần 5):** `SubscriptionPostgresTests.Migration_SoftDeletesThePersonalPlanAndItsTransactions_KeepsCredits_AndDownRestores` lùi DB về migration trước `SoftDeleteLegacyPlan` rồi chèn dữ liệu bằng model EF hiện tại, nên hỏng từ khi `payment_transactions` có cột mới (`NewLibraryStoriesLimit` ở PR #230, `LibraryLimitRule` ở PR này). Chủ dự án yêu cầu sửa trong PR này: mọi lệnh chèn dữ liệu **khi DB đang ở schema cũ** đổi sang SQL thuần chỉ với cột có ở schema đó (theo mẫu `ExecuteSqlAsync` / `SqlQuery` đã có trong cùng file); giữ nguyên mọi assertion và luồng migrate lên / xuống.
>
> **Bổ sung phạm vi (2026-11-29, lần 3):** `SeedDataAlignmentTests` yêu cầu seed liệt kê mọi cột hiện có. Được sửa thêm `Database/Seed/39_payment_transactions.sql`: thêm cột `"LibraryLimitRule"` với giá trị `0` (`NewStories`) cho mọi dòng, nhất quán với giá trị mặc định migration gán cho giao dịch cũ. Không sửa test seed.
- [ ] **Step 3: Implement** theo spec quy tắc 4 và 8, giữ khóa và nhánh `NewStories` như cũ.
- [ ] **Step 4: Tài liệu API.**
- [ ] **Step 5: Kiểm tra toàn bộ Backend:**
  - `dotnet test tests/StoryPlatform.UnitTests` → 0 fail. Test cũ của mức Miễn phí dựa trên quy tắc "truyện mới" với giá trị 3 mà hỏng thì **dừng và báo** (Claude quyết định).
  - `dotnet build StoryPlatform.sln` → 0 lỗi.
  - Integration test (`--filter "FullyQualifiedName~ChildReading|FullyQualifiedName~TokenQuota|FullyQualifiedName~Admin|FullyQualifiedName~Payment"`): nếu sandbox chặn Windows Event Log thì ghi lại, không sửa gì vì lý do đó.

---

### Task 4: Frontend

**Việc này làm gì (nói dễ hiểu):**
Phụ huynh thấy *"Lượt đọc thư viện: X/60 trong chu kỳ"* (hoặc *"X/7 trong tuần"* với mức Miễn phí), và được nhắc rằng đọc lại cũng tính lượt. Thẻ mua gói ghi rõ 60 lượt đọc. Các form của Admin và trang quản lý tài khoản phụ huynh dùng nhãn và cách hiển thị theo đúng quy tắc của từng chu kỳ.

**Cần thêm / còn thiếu:**
- Đã có: `PaymentSection.tsx` (dòng "Truyện thư viện mới", `cycleBenefits`), `AdminSystem.tsx`, `CreatePlanBenefitsSection.tsx`, `PlanFreeSections.tsx` / `PlanSettingsDialog.tsx`, `AdminParents.tsx`, type trong `backendContracts.ts`.
- Cần thêm: type quy tắc; hiển thị theo quy tắc; nhãn mới; test.
- Còn thiếu / ngoài phạm vi: Add-on lượt đọc.

**Files** (repo `AI_Storytelling_Frontend`, trong `src/`):
- Modify: `app/types/backendContracts.ts`, `app/features/account/PaymentSection.tsx`, `app/features/staff/AdminSystem.tsx`, `app/features/staff/plan-settings/CreatePlanBenefitsSection.tsx`, `app/features/staff/plan-settings/PlanFreeSections.tsx` (hoặc file chứa nhãn ô thư viện của mức Miễn phí), `app/features/staff/AdminParents.tsx`
- Test: `tests/unit/account/paymentSectionLibraryLimit.test.tsx`, `tests/unit/staff/adminPlansLibraryLimit.test.tsx`, `tests/unit/staff/adminParents.test.tsx`, và test cấu hình Free nếu đang kiểm nhãn.

**Interfaces:**
- Consumes (JSON): `benefits.libraryLimitRule`, `libraryStories.rule`, `cycle.libraryLimitRule` (`'NewStories' | 'Reads'`, optional để tương thích).

- [ ] **Step 1: Test fail:**
  - `shows reads usage in cycle` (`Lượt đọc thư viện: 12/60 trong chu kỳ`, ngày VN).
  - `shows reads usage in week for free` (`… /7 trong tuần`).
  - `shows reads exhausted hint`.
  - `falls back to new-story wording without rule`.
  - `keeps new-story wording for NewStories rule`.
  - `plan card shows 60 reads per cycle` (`60 lượt đọc thư viện mỗi chu kỳ (đọc lại cũng tính)`).
  - `admin plan forms use read labels`, `free settings label is reads per week`.
  - `admin parents shows rule-aware limit and cycle column` (`60 lượt đọc`, `24 truyện mới`, `Không giới hạn`).
- [ ] **Step 2: Chạy** các file test trên → FAIL.
- [ ] **Step 3: Implement** theo spec mục 5.
- [ ] **Step 4: Kiểm tra:** `npx vitest run tests` → 0 fail; `npx eslint` các file đã sửa → pass; `npx tsc --noEmit -p . --incremental false` → pass. Kỳ vọng cũ chỉ được đổi khi nó kiểm đúng chuỗi nhãn bị spec thay (liệt kê trong báo cáo).
