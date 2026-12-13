# Gói bổ sung có quyền lợi và chốt quyền lợi theo giao dịch — Implementation Plan

> **For agentic workers:** Theo CLAUDE.md gốc của SEP490: Codex làm từng Task bằng `codex exec`, Claude review diff và tự chạy test sau mỗi Task. Task 8 (tài liệu) do Claude làm. Steps dùng checkbox (`- [ ]`). Không commit.

**Goal:** Gói bổ sung cộng thêm được hồ sơ trẻ, lượt đọc thư viện và lượt trợ lý viết (hết hạn theo chu kỳ). Mọi giao dịch chốt quyền lợi lúc tạo. Kiểm tra dữ liệu gói đầy đủ.

**Architecture:** Thêm 3 cột `AddOn*` trên `SubscriptionPlan` và các cột chốt quyền lợi trên `PaymentTransaction`. Thêm bảng `UserAddOn` ghi Add-on đã áp. `PlanBenefitService.GetForUserAsync` là nơi duy nhất cộng phần mua thêm, nên các service chặn hồ sơ, đọc thư viện, trợ lý viết không phải sửa.

**Tech Stack:** .NET 10, EF Core (PostgreSQL), xUnit + Moq + `InMemoryUnitOfWork`; Next.js + Vitest.

**Spec:** `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-12-plan-addon-benefits-design.md` (đã duyệt 2026-12-12). Mọi mã quy tắc (R1–R8) và trường hợp biên (E1–E25) bên dưới tham chiếu spec.

## Global Constraints

- Không đổi route hay tên trường hiện có. Chỉ thêm trường mới, nullable hoặc có default.
- Giao dịch và chu kỳ cũ phải chạy y như trước (`BenefitsSnapshotted = false` thì đọc từ gói).
- Không sửa kỳ vọng của test cũ để cho pass. Nếu test cũ hỏng thì dừng và báo.
- Thông báo lỗi dùng đúng câu tiếng Việt trong spec mục 5.
- Mức trần: giá ≤ 100.000.000; `AiCredits`, `SubmitCredits` ≤ 100.000; `MaxChildProfiles` 1–20; `WeeklyNewLibraryStories`, `ReadAloudPerMonth` ≤ 10.000; `WritingAssistPerDay` ≤ 1.000; `AddOnChildProfiles` ≤ 10; `AddOnLibraryStories` ≤ 10.000; `AddOnWritingAssistPerDay` ≤ 1.000.
- Khóa mua Add-on khi `active.EndAt <= now + TransactionTtl` (15 phút).
- Không đọc, in hoặc chép `appsettings.*.json`, `.env`, connection string.

Lệnh test chung:
- Backend: `dotnet build AI_Storytelling_Backend/StoryPlatform.sln` và `dotnet test AI_Storytelling_Backend/tests/StoryPlatform.UnitTests --filter "<lọc>"`
- Frontend (cwd `AI_Storytelling_Frontend/src`): `npx vitest run <file>`, `npm test`, `npm run build`

## Review Focus

1. **Áp hai lần một Add-on không có lượt AI** (webhook và đánh dấu đã trả cùng đến). Kỳ vọng: chỉ một `UserAddOn`. Test ở Task 4 (`Apply_AddOnWithoutAi_Twice_CreatesSingleUserAddOn`).
2. **Admin sửa gói khi phụ huynh đang dùng.** Kỳ vọng: quyền lợi giữ nguyên đến hết chu kỳ. Test ở Task 5 (`GetForUser_PlanEditedAfterPurchase_UsesSnapshot`).
3. **Client cũ tạo AddOn chỉ gửi `aiCredits`, không có `addOnBenefits`.** Kỳ vọng: vẫn tạo được như hôm nay. Test ở Task 2 (`CreatePlan_AddOnWithoutAddOnBenefits_TreatsAsZero`).
4. **Gói chốt `ReadAloudPerMonth = null`.** Kỳ vọng: hiểu là không giới hạn, không quay về đọc từ gói. Test ở Task 5 (`GetForUser_SnapshotReadAloudNull_StaysUnlimited`).
5. **Hồ sơ dư sau khi Add-on hết hạn.** Kỳ vọng: không cho tạo thêm, không xóa hồ sơ. Test ở Task 5 (`CreateChildProfile_AfterAddOnExpired_Rejected`).

---

### Task 1: Schema — cột mới, bảng `UserAddOn`, migration

**Việc này làm gì (nói dễ hiểu):**
Chuẩn bị chỗ lưu dữ liệu. Gói có thêm 3 ô "cộng thêm" cho Gói bổ sung. Mỗi giao dịch có thêm các ô ghi lại quyền lợi tại thời điểm mua. Có thêm một bảng ghi lại Gói bổ sung nào đang có hiệu lực cho tài khoản nào và đến khi nào. Task này chưa đổi hành vi gì.

**Cần thêm / còn thiếu:**
- Đã có: `SubscriptionPlan`, `PaymentTransaction`, `SubscriptionPlanConfiguration`, `PaymentTransactionConfiguration`, `ApplicationDbContext`.
- Cần thêm: 3 cột `AddOn*` trên gói; 8 cột trên giao dịch (`MaxChildProfiles`, `CanCopyRoadmapTemplates`, `ReadAloudPerMonth`, `WritingAssistPerDay`, `BenefitsSnapshotted`, `AddOnChildProfiles`, `AddOnLibraryStories`, `AddOnWritingAssistPerDay`); entity và bảng `UserAddOn`; migration `AddPlanAddOnBenefits`.
- Còn thiếu / ngoài phạm vi: logic ghi và đọc các cột này nằm ở Task 2–5.

**Files:**
- Modify: `src/Core/StoryPlatform.Domain/Entities/SubscriptionPlan.cs`
- Modify: `src/Core/StoryPlatform.Domain/Entities/PaymentTransaction.cs`
- Create: `src/Core/StoryPlatform.Domain/Entities/UserAddOn.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/SubscriptionPlanConfiguration.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/PaymentTransactionConfiguration.cs`
- Create: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/UserAddOnConfiguration.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/Persistence/ApplicationDbContext.cs` (thêm `DbSet<UserAddOn> UserAddOns`)
- Create: migration `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AddPlanAddOnBenefits.cs` (+ Designer, snapshot)
- Modify: `Database/Seed/39_payment_transactions.sql` (thêm giao dịch Add-on demo 9 có cột chốt `AddOn*`)
- Create: `Database/Seed/101_user_add_ons.sql`

> Bổ sung khi làm (2026-12-12): `SeedDataAlignmentTests` yêu cầu mọi bảng có INSERT trong `Database/Seed` và cột NOT NULL không có default phải có trong seed. Vì vậy thêm 2 file seed trên và giữ `HasDefaultValue(0)` cho 3 cột `AddOn*` của gói. EF sinh 5 lệnh `UpdateData` rỗng cho các dòng `HasData` của `subscription_plans`, tạo ra câu `UPDATE ... SET` sai cú pháp, nên đã xóa tay khỏi migration (có ghi chú trong file).

**Interfaces:**
- Produces:
  - `SubscriptionPlan`: `int AddOnChildProfiles`, `int AddOnLibraryStories`, `int AddOnWritingAssistPerDay` (default 0)
  - `PaymentTransaction`: `int? MaxChildProfiles`, `bool? CanCopyRoadmapTemplates`, `int? ReadAloudPerMonth`, `int? WritingAssistPerDay`, `bool BenefitsSnapshotted` (default false), `int? AddOnChildProfiles`, `int? AddOnLibraryStories`, `int? AddOnWritingAssistPerDay`
  - `UserAddOn : BaseEntity`: `int UserId`, `UserAccount? User`, `int PaymentId`, `PaymentTransaction? Payment`, `int? SubscriptionId`, `UserSubscription? Subscription`, `int ChildProfiles`, `int LibraryStories`, `int WritingAssistPerDay`, `DateTime StartAt`, `DateTime ExpiresAt`

- [ ] **Step 1: Thêm thuộc tính entity và `UserAddOn.cs`** đúng như Interfaces, kèm `/// <summary>` tiếng Việt theo spec 4.1–4.3.
- [ ] **Step 2: Cấu hình EF.** Các cột `AddOn*` của gói: `HasDefaultValue(0)`. `BenefitsSnapshotted`: `HasDefaultValue(false)`. `UserAddOn`: unique index `PaymentId`, index `(UserId, ExpiresAt)`; FK `UserId` và `PaymentId` dùng `Restrict`, FK `SubscriptionId` dùng `SetNull`; theo cách đặt tên bảng của các configuration lân cận.
- [ ] **Step 3: Sinh migration**
  Run: `dotnet ef migrations add AddPlanAddOnBenefits --project src/Core/StoryPlatform.Infrastructure/StoryPlatform.Infrastructure.csproj --startup-project src/Core/StoryPlatform.Api/StoryPlatform.Api.csproj`
  Expected: migration chỉ có `AddColumn` ×11 và `CreateTable UserAddOns` + 2 index, không đụng bảng khác.
- [ ] **Step 4: Build và chạy toàn bộ unit test**
  Run: `dotnet build StoryPlatform.sln` rồi `dotnet test tests/StoryPlatform.UnitTests`
  Expected: build 0 lỗi; mọi test cũ pass.

---

### Task 2: Admin tạo/sửa gói — DTO và quy tắc R1–R8

**Việc này làm gì (nói dễ hiểu):**
Admin tạo được Gói bổ sung cộng hồ sơ trẻ, lượt đọc, lượt trợ lý viết. Hệ thống chặn các gói sai: gói trả tiền mà không cộng gì, số quá lớn, tên trùng, hoặc gửi ô không thuộc loại gói. Khi sửa gói, lượt gửi duyệt chỉ được ghi vào Gói nhà sáng tạo.

**Cần thêm / còn thiếu:**
- Đã có: `CreatePlanAsync`, `UpdatePlanAsync`, `ValidatePlanName`, `ValidatePriceAndCredits`, `ApplyBenefits`, `AuditState`, `MapToAdminDto` trong `PaymentService.cs`.
- Cần thêm: `AddOnBenefitsDto`; trường `AddOnBenefits` trên 3 DTO admin; R1 trùng tên (409); R2–R5 mức trần; R6 Add-on phải cộng ít nhất một thứ; R7 Gói Creator phải có lượt; R8 từ chối trường không thuộc loại gói; `SubmitCredits` chỉ ghi cho CreatorPack; audit thêm 3 cột.
- Còn thiếu / ngoài phạm vi: chốt trên giao dịch (Task 3); giao diện (Task 6).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Payments/DTOs/PaymentDtos.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/Payments/Services/PaymentService.cs` (khoảng dòng 320–480)
- Test: `tests/StoryPlatform.UnitTests/Features/Payments/PaymentServiceTests.cs`

**Interfaces:**
- Consumes: cột `AddOn*` của `SubscriptionPlan` (Task 1).
- Produces:
  - `public class AddOnBenefitsDto { int ChildProfiles; int LibraryStories; int WritingAssistPerDay; }` trong `PaymentDtos.cs`
  - `AddOnBenefitsDto? AddOnBenefits` trên `CreateSubscriptionPlanRequestDto`, `UpdateSubscriptionPlanRequestDto`, `AdminSubscriptionPlanDto` (admin DTO: có giá trị khi `PlanType == AddOn`, ngược lại null)
  - `private static AddOnBenefitsDto? AddOnBenefitsOf(SubscriptionPlan plan)`; Task 3 dùng lại hàm này.

- [ ] **Step 1: Viết test fail** trong `PaymentServiceTests.cs`:
  - `CreatePlan_AddOnChildOnly_Succeeds` (E1): AddOn `AiCredits=0`, `AddOnBenefits={ChildProfiles=1}` → gói lưu `AddOnChildProfiles == 1`, `result.AddOnBenefits.ChildProfiles == 1`.
  - `CreatePlan_AddOnAllZero_Throws` (E2): `BadRequestException`, message `"Gói bổ sung phải cộng thêm ít nhất một quyền lợi."`
  - `CreatePlan_AddOnWithoutAddOnBenefits_TreatsAsZero`: AddOn `AiCredits=2`, `AddOnBenefits=null` → thành công, 3 cột = 0.
  - `CreatePlan_CreatorPackNoCredits_Throws` (E3): message `"Gói nhà sáng tạo phải có lượt AI hoặc lượt gửi duyệt."`
  - `CreatePlan_DuplicateName_Throws` (E4): đã có gói "Gói Đọc"; tạo `"  gói đọc "` → `ConflictException` `"Tên gói đã tồn tại."`
  - `UpdatePlan_KeepsOwnName_Succeeds` (E5).
  - `CreatePlan_ReadingWithAddOnBenefits_Throws` (E6): `BadRequestException`, message bắt đầu bằng `"Gói "`.
  - `UpdatePlan_AddOnWithSubmitCredits_ThrowsAndPlanUnchanged` (E7).
  - ~~`CreatePlan_AddOnWithBenefits_Throws` (R8)~~: bỏ, vì test cũ `CreatePlan_AddOn_IgnoresBenefits` giữ hành vi bỏ qua (spec R8, quyết định 2026-12-12). Thay bằng `CreatePlan_ReadingWithSubmitCredits_Throws`.
  - `[Theory] CreatePlan_OverCaps_Throws`: giá 100_000_001; `AiCredits` 100_001; `MaxChildProfiles` 21; `WritingAssistPerDay` 1_001; `AddOnChildProfiles` 11; `AddOnLibraryStories` 10_001 → `BadRequestException`.
  - `UpdatePlan_AddOnAiToZeroWithNoExtras_Throws` (R6 trên giá trị sau sửa).
  - `UpdatePlan_AddOnBenefitsNull_KeepsExisting`.
  - `UpdatePlan_AuditIncludesAddOnColumns`: `IAuditLogWriter.LogAsync` nhận state có `AddOnChildProfiles`.
- [ ] **Step 2: Chạy, xác nhận fail**
  Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~PaymentServiceTests"`
  Expected: các test mới FAIL (biên dịch hoặc assert); test cũ pass.
- [ ] **Step 3: Cài đặt** trong `PaymentService.cs`:
  - `private async Task EnsureUniqueNameAsync(string name, int? exceptPlanId, CancellationToken ct)`: so sánh `Trim()` và không phân biệt hoa thường với mọi gói.
  - `private static void ValidatePlanShape(PlanType type, int priceVnd, int aiCredits, int submitCredits, PlanBenefitsInputDto? benefits, AddOnBenefitsDto? addOn)`: gom R2–R8 trên **giá trị cuối** (với update là giá trị sau khi trộn với giá trị hiện có).
  - Mức trần đặt thành `private const` ở đầu class.
  - Update: dựng bản nháp giá trị cuối → validate → mới ghi vào entity. Chỉ gán `SubmitCredits` khi CreatorPack.
- [ ] **Step 4: Chạy lại**, Expected: PASS toàn bộ `PaymentServiceTests`.

---

### Task 3: Tạo giao dịch — chốt quyền lợi, khóa mua Add-on sát hạn, danh sách gói cho phụ huynh

**Việc này làm gì (nói dễ hiểu):**
Khi phụ huynh bấm mua, hệ thống ghi lại đúng quyền lợi của gói lúc đó vào giao dịch, để sau này admin sửa gói cũng không ảnh hưởng. Danh sách gói cho phụ huynh hiện Gói bổ sung cộng những gì và hiệu lực đến ngày nào. Khi chu kỳ còn 15 phút trở xuống thì không cho mua Gói bổ sung.

**Cần thêm / còn thiếu:**
- Đã có: `CreateTransactionAsync` đã chốt `AiCredits`, `SubmitCredits`, `NewLibraryStoriesLimit`; `ListActivePlansAsync` đã có `IsPurchasable`/`LockedReason`.
- Cần thêm: chốt 4 cột quyền lợi + `BenefitsSnapshotted=true` cho Reading/Creative; chốt 3 cột `AddOn*` cho AddOn; quy tắc 15 phút; `SubscriptionPlanDto.AddOnBenefits`, `SubscriptionPlanDto.AddOnExpiresAt`.
- Còn thiếu / ngoài phạm vi: áp giao dịch (Task 4); đọc phần chốt (Task 5).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Payments/DTOs/PaymentDtos.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/Payments/Services/PaymentService.cs` (`ListActivePlansAsync` khoảng 55–90, `CreateTransactionAsync` khoảng 92–178)
- Test: `tests/StoryPlatform.UnitTests/Features/Payments/PaymentServiceTests.cs`

**Interfaces:**
- Consumes: `AddOnBenefitsOf` (Task 2); các cột giao dịch (Task 1).
- Produces: `SubscriptionPlanDto.AddOnBenefits : AddOnBenefitsDto?`, `SubscriptionPlanDto.AddOnExpiresAt : DateTime?`; hằng `private const string AddOnCycleEndingReason = "Chu kỳ hiện tại sắp kết thúc. Hãy gia hạn gói trước khi mua Gói bổ sung.";`

- [ ] **Step 1: Viết test fail**:
  - `CreateTransaction_Reading_SnapshotsBenefits`: các cột giao dịch bằng giá trị gói, `BenefitsSnapshotted == true`, 3 cột `AddOn*` null.
  - `CreateTransaction_ReadingReadAloudNull_SnapshotsNullWithFlag`.
  - `CreateTransaction_AddOn_SnapshotsAddOnColumns`: `AddOnChildProfiles == plan.AddOnChildProfiles`…, `BenefitsSnapshotted == false`.
  - `CreateTransaction_CreatorPack_NoBenefitSnapshot`.
  - `CreateTransaction_AddOnCycleEndsWithin15Min_Throws` (E21): chu kỳ `EndAt = now + 10 phút` → `ConflictException` với `AddOnCycleEndingReason`.
  - `CreateTransaction_AddOnCycleEndsIn16Min_Succeeds`.
  - `ListActivePlans_AddOn_HasBenefitsAndExpiry`: `AddOnBenefits` khác null, `AddOnExpiresAt == active.EndAt`.
  - `ListActivePlans_AddOnCycleEnding_Locked`: `IsPurchasable == false`, `LockedReason == AddOnCycleEndingReason`.
  - `ListActivePlans_AddOnNoCycle_KeepsExistingLockedReason`.
- [ ] **Step 2: Chạy, xác nhận fail** (`--filter "FullyQualifiedName~PaymentServiceTests"`).
- [ ] **Step 3: Cài đặt.** Dùng chung `TransactionTtl` cho quy tắc 15 phút ở cả danh sách lẫn tạo giao dịch. Thứ tự kiểm khi tạo giao dịch: chưa có gói (giữ thông báo cũ) → chu kỳ sắp hết → giao dịch chờ trùng.
- [ ] **Step 4: Chạy lại**, Expected: PASS.

---

### Task 4: Áp Add-on đã thanh toán và vòng đời `UserAddOn`

**Việc này làm gì (nói dễ hiểu):**
Khi tiền về, ngoài cộng lượt AI như cũ, hệ thống ghi một dòng "Gói bổ sung đang hiệu lực" có hạn bằng ngày hết chu kỳ. Nâng Gói Đọc lên Gói Sáng tạo thì dòng này kéo dài theo chu kỳ mới. Webhook và admin đánh dấu đã trả cùng lúc cũng chỉ ghi một lần.

**Cần thêm / còn thiếu:**
- Đã có: `ApplyPaidTransactionAsync` (nhánh `PlanType.AddOn`), `IsAlreadyAppliedAsync`, `ApplyMonthlyPlanAsync` (kéo dài lô AI khi nâng gói), khóa tài khoản. `TokenQuotaService.GrantAsync` bỏ qua amount ≤ 0.
- Cần thêm: tạo `UserAddOn` khi tổng 3 số > 0; `IsAlreadyAppliedAsync` kiểm thêm `UserAddOn.PaymentId`; khi nâng gói, chuyển `UserAddOn` còn hiệu lực sang chu kỳ mới.
- Còn thiếu / ngoài phạm vi: kích hoạt sớm vì hết lượt đọc và gia hạn sớm **không** đổi `UserAddOn` (spec 5.5), chỉ cần test khẳng định không đổi.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Payments/Services/SubscriptionService.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/Payments/SubscriptionServiceTests.cs`

**Interfaces:**
- Consumes: `UserAddOn`, các cột `AddOn*` trên giao dịch (Task 1, ghi ở Task 3).
- Produces: dòng `UserAddOn` với `SubscriptionId = active?.Id`, `StartAt = now`, `ExpiresAt = active?.EndAt ?? paidAt.AddMonths(1)`; Task 5 đọc các dòng này.

- [ ] **Step 1: Viết test fail**:
  - `Apply_AddOnWithChildProfiles_CreatesUserAddOn` (E11): 1 dòng, `ChildProfiles == 1`, `ExpiresAt == active.EndAt`, `SubscriptionId == active.Id`.
  - `Apply_AddOnAiOnly_NoUserAddOn` (E24): chỉ có `CreditLot`, 0 dòng `UserAddOn`.
  - `Apply_AddOnWithoutAi_Twice_CreatesSingleUserAddOn` (E20): gọi `ApplyPaidTransactionAsync` 2 lần → đúng 1 dòng.
  - `Apply_AddOnLegacyTransactionNullColumns_NoUserAddOn`: các cột `AddOn*` null → coi như 0.
  - `Apply_AddOnNoActiveCycle_OneMonthNullSubscription` (E22).
  - `Upgrade_ReadingToCreative_MovesUserAddOn` (E14): `ExpiresAt == started.EndAt`, `SubscriptionId == started.Id`.
  - `EarlyRenewal_KeepsUserAddOn` (E15): không đổi.
  - `ActivateNextCycleIfLibraryExhausted_KeepsUserAddOnExpiry` (E16): `ExpiresAt` và `SubscriptionId` không đổi.
- [ ] **Step 2: Chạy, xác nhận fail** (`--filter "FullyQualifiedName~SubscriptionServiceTests"`).
- [ ] **Step 3: Cài đặt** trong nhánh `PlanType.AddOn` và cuối khối `isUpgrade` của `ApplyMonthlyPlanAsync` (ngay sau vòng lặp kéo dài lô AI). Lấy số từ giao dịch (`?? 0`), không lấy từ gói.
- [ ] **Step 4: Chạy lại**, Expected: PASS; `PaymentServiceTests`, `PaymentReconciliationServiceTests` vẫn pass.

---

### Task 5: Tính quyền lợi — đọc phần chốt và cộng Add-on

**Việc này làm gì (nói dễ hiểu):**
Đây là chỗ quyết định phụ huynh được bao nhiêu hồ sơ, bao nhiêu lượt đọc, bao nhiêu lượt trợ lý viết. Quyền lợi gốc lấy từ phần đã chốt lúc mua, cộng thêm các Gói bổ sung còn hạn. Hết hạn thì tự trừ đi, hồ sơ dư chuyển sang chỉ xem như hiện nay.

**Cần thêm / còn thiếu:**
- Đã có: `PlanBenefitService.GetForUserAsync`, `PlanBenefitsDto`, `ChildProfileService.EnsureProfileSlotAvailableAsync`, `ReadingSlotService` (đều đọc từ `GetForUserAsync`).
- Cần thêm: đọc 4 cột chốt khi `BenefitsSnapshotted`; cộng `Σ ChildProfiles`, `Σ WritingAssistPerDay` của `UserAddOn` còn hiệu lực; cộng `Σ LibraryStories` chỉ với dòng có `SubscriptionId == cycle.Id` và hạn mức gốc khác null; 3 trường hiển thị `AddOn*` trên `PlanBenefitsDto`; override (`Math.Max`) áp sau cùng; Creator không cộng.
- Còn thiếu / ngoài phạm vi: không sửa `ChildProfileService`, `ReadingSlotService`, `ChildReadingService`, `StoryAssistanceService`, `OutlineExpansionService`.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/PlanBenefits/DTOs/PlanBenefitsDto.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/PlanBenefits/Services/PlanBenefitService.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/PlanBenefits/PlanBenefitServiceTests.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ChildProfiles/Profiles/<file test ChildProfileService hiện có>` (E13)

**Interfaces:**
- Consumes: `UserAddOn` (Task 4), cột chốt trên giao dịch (Task 3).
- Produces: `PlanBenefitsDto.AddOnChildProfiles`, `AddOnLibraryStories`, `AddOnWritingAssistPerDay` (int, mặc định 0). `MaxChildProfiles`, `WeeklyNewLibraryStories`, `WritingAssistPerDay` **đã bao gồm** phần cộng thêm.

- [ ] **Step 1: Viết test fail** trong `PlanBenefitServiceTests.cs`:
  - `GetForUser_PlanEditedAfterPurchase_UsesSnapshot` (E8): giao dịch chốt `MaxChildProfiles=4`, gói đổi thành 2 → `MaxChildProfiles == 4`.
  - `GetForUser_LegacyTransaction_ReadsPlan` (E9).
  - `GetForUser_SnapshotReadAloudNull_StaysUnlimited` (E10): gói đổi `ReadAloudPerMonth=10` → kết quả vẫn null.
  - `GetForUser_TwoActiveAddOns_SumsChildProfiles` (E12): base 4 + 1 + 1 → `MaxChildProfiles == 6`, `AddOnChildProfiles == 2`.
  - `GetForUser_ExpiredAddOn_Ignored`.
  - `GetForUser_AddOnLibrary_AddsToCycleLimit` (E17): 60 + 20 → `WeeklyNewLibraryStories == 80`.
  - `GetForUser_AddOnLibraryOtherCycle_NotAdded` (E16): `SubscriptionId` khác cycle hiện tại → 60.
  - `GetForUser_AddOnLibraryUnlimitedBase_StaysNull` (E18).
  - `GetForUser_AddOnWritingAssist_Adds` (E19): 5 + 5 → `WritingAssistPerDay == 10`.
  - `GetForUser_FreeTierWithAddOnNoCycle_AddsChildNotLibrary` (E22).
  - `GetForUser_Creator_IgnoresAddOns` (E23).
  - `GetForUser_OverrideAppliedAfterAddOn` (E25): base 60 + 20, override 100 → 100; override 70 → 80.
  - Trong test ChildProfileService: `CreateChildProfile_WithAddOn_AllowsExtraProfile` (E11) và `CreateChildProfile_AfterAddOnExpired_Rejected` (E13): 5 hồ sơ, gói 4, Add-on đã hết → `ConflictException`; số hồ sơ vẫn là 5.
- [ ] **Step 2: Chạy, xác nhận fail** (`--filter "FullyQualifiedName~PlanBenefitServiceTests|FullyQualifiedName~ChildProfileService"`).
- [ ] **Step 3: Cài đặt** theo đúng thứ tự spec 5.6 (gốc → cộng Add-on → override). Thời điểm "còn hiệu lực" dùng `_clock` sẵn có: `StartAt <= now < ExpiresAt`.
- [ ] **Step 4: Chạy lại và chạy toàn bộ unit test**
  Run: `dotnet test tests/StoryPlatform.UnitTests`
  Expected: PASS toàn bộ, gồm `ReadingSlotServiceTests`, `SubscriptionServiceTests`, `PlanUsageServiceTests`.

---

### Task 6: Frontend — form và bảng gói của admin

**Việc này làm gì (nói dễ hiểu):**
Trong màn hình "Gói dịch vụ", khi chọn loại "Gói bổ sung", admin thấy mục "Quyền lợi cộng thêm" với 4 ô. Form báo lỗi ngay khi nhập sai hoặc để tất cả bằng 0. Bảng gói hiện các chip "+1 hồ sơ", "+20 lượt đọc" thay cho dấu "—".

**Cần thêm / còn thiếu:**
- Đã có: `CreatePlanDialog.tsx` (ô lượt AI, lượt gửi duyệt, `CreatePlanBenefitsSection`), form sửa và `PlanBenefitChips` trong `AdminSystem.tsx`, kiểu dữ liệu ở `backendContracts.ts`/`planSettings.ts`.
- Cần thêm: kiểu `AddOnBenefits`; mục "Quyền lợi cộng thêm" (tạo và sửa); kiểm tra client theo R2–R7 và `max` cho ô gói chu kỳ; hiện lỗi 409 trùng tên dưới ô Tên; chip Add-on; chuyển câu "Áp dụng cho giao dịch tạo sau khi lưu" lên đầu mục quyền lợi.
- Còn thiếu / ngoài phạm vi: trang của phụ huynh (Task 7).

**Files:**
- Modify: `AI_Storytelling_Frontend/src/app/types/backendContracts.ts`, `AI_Storytelling_Frontend/src/app/types/planSettings.ts`
- Modify: `AI_Storytelling_Frontend/src/app/features/staff/CreatePlanDialog.tsx`
- Create: `AI_Storytelling_Frontend/src/app/features/staff/plan-settings/AddOnBenefitsSection.tsx` (4 ô, dùng chung cho tạo và sửa)
- Modify: `AI_Storytelling_Frontend/src/app/features/staff/plan-settings/CreatePlanBenefitsSection.tsx` (thêm `max`)
- Modify: `AI_Storytelling_Frontend/src/app/features/staff/AdminSystem.tsx`
- Test: `AI_Storytelling_Frontend/src/tests/unit/staff/adminPlanAddOnBenefits.test.tsx` (mới)

**Interfaces:**
- Consumes: JSON `addOnBenefits: { childProfiles, libraryStories, writingAssistPerDay } | null` trên request/response admin (Task 2).
- Produces: `type AddOnBenefits = { childProfiles: number; libraryStories: number; writingAssistPerDay: number }`, export từ `planSettings.ts`.

- [ ] **Step 1: Viết test fail** `adminPlanAddOnBenefits.test.tsx`:
  - chọn "Gói bổ sung" → hiện 4 ô; chọn "Gói Đọc" → không có mục cộng thêm.
  - Add-on tất cả bằng 0 → nút Lưu bị khóa và hiện "Gói bổ sung phải cộng thêm ít nhất một quyền lợi."
  - Add-on `childProfiles=1` → `createPlan` nhận `addOnBenefits: { childProfiles: 1, libraryStories: 0, writingAssistPerDay: 0 }` và **không** có `benefits`.
  - Gói Đọc → payload không có `addOnBenefits`.
  - Gói nhà sáng tạo 0/0 → nút Lưu bị khóa.
  - Server trả 409 "Tên gói đã tồn tại." → hiện dưới ô Tên gói.
  - `PlanBenefitChips` với Add-on `{1, 20, 5}` → có chữ "+1 hồ sơ", "+20 lượt đọc", "+5 trợ lý/ngày".
- [ ] **Step 2: Chạy, xác nhận fail**
  Run (cwd `AI_Storytelling_Frontend/src`): `npx vitest run tests/unit/staff/adminPlanAddOnBenefits.test.tsx`
- [ ] **Step 3: Cài đặt.** Theo class và style của `CreatePlanBenefitsSection` có sẵn; không thêm thư viện.
- [ ] **Step 4: Chạy lại, rồi chạy toàn bộ**
  Run: `npx vitest run tests/unit/staff` → `npm test` → `npm run build`
  Expected: PASS; `adminPlanBenefits.test.ts`, `adminPlansLibraryLimit.test.tsx`, `financeFacts.test.tsx` không phải sửa.

---

### Task 7: Frontend — trang mua gói của phụ huynh

**Việc này làm gì (nói dễ hiểu):**
Phụ huynh thấy rõ Gói bổ sung cộng những gì (hồ sơ, lượt đọc, trợ lý, lượt AI) và hiệu lực đến ngày nào, cả trên thẻ gói lẫn hộp xác nhận trước khi mua. Khi chu kỳ sắp hết, thẻ gói bị khóa kèm lý do.

**Cần thêm / còn thiếu:**
- Đã có: `PaymentSection.tsx` (danh sách quyền lợi Add-on ở dòng 37, câu xác nhận ở dòng 52, hiện `lockedReason`).
- Cần thêm: liệt kê mọi phần cộng thêm lớn hơn 0; dùng `addOnExpiresAt`; nơi hiện quyền lợi hiện tại ghi dạng "4 + 1 hồ sơ" khi `addOnChildProfiles > 0` (nếu trang có hiện số hồ sơ).
- Còn thiếu / ngoài phạm vi: không đổi luồng thanh toán QR.

**Files:**
- Modify: `AI_Storytelling_Frontend/src/app/features/account/PaymentSection.tsx`
- Modify: `AI_Storytelling_Frontend/src/app/types/backendContracts.ts` (`addOnBenefits`, `addOnExpiresAt` trên plan DTO; 3 trường `addOn*` trên benefits DTO)
- Test: `AI_Storytelling_Frontend/src/tests/unit/account/paymentSectionAddOn.test.tsx` (mới)

**Interfaces:**
- Consumes: `SubscriptionPlanDto.addOnBenefits`, `SubscriptionPlanDto.addOnExpiresAt` (Task 3); `PlanBenefitsDto.addOnChildProfiles`… (Task 5); kiểu `AddOnBenefits` (Task 6).

- [ ] **Step 1: Viết test fail** `paymentSectionAddOn.test.tsx`:
  - Add-on `{aiCredits: 2, addOnBenefits: {childProfiles: 1, libraryStories: 0, writingAssistPerDay: 0}, addOnExpiresAt: "2027-01-05T00:00:00Z"}` → thẻ có "Thêm 1 hồ sơ trẻ" và "Thêm 2 lượt tạo truyện AI", không có dòng cho phần bằng 0.
  - Hộp xác nhận chứa "05/01/2027".
  - Add-on chỉ có AI (`addOnBenefits` toàn 0) → câu chữ giống hiện nay.
  - `isPurchasable=false`, `lockedReason` = câu 15 phút → nút bị khóa, hiện lý do.
- [ ] **Step 2: Chạy, xác nhận fail**: `npx vitest run tests/unit/account/paymentSectionAddOn.test.tsx`
- [ ] **Step 3: Cài đặt.**
- [ ] **Step 4: Chạy lại, rồi `npm test` và `npm run build`.** Expected: PASS; `paymentSectionCreator.test.tsx`, `paymentSectionLibraryLimit.test.tsx` không phải sửa.

---

### Task 8: Tài liệu (Claude làm)

**Việc này làm gì (nói dễ hiểu):**
Cập nhật hướng dẫn API cho người làm frontend/mobile và người test: trường mới, quy tắc kiểm tra, vòng đời Gói bổ sung, quy tắc 15 phút.

**Cần thêm / còn thiếu:**
- Đã có: `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md` (đang mô tả Add-on chỉ có lượt AI).
- Cần thêm: mục `addOnBenefits`, `addOnExpiresAt`, R1–R8 kèm thông báo, bảng vòng đời spec 5.5, ghi chú chốt quyền lợi theo giao dịch.
- Còn thiếu / ngoài phạm vi: file HTML hướng dẫn test chỉ làm khi người dùng yêu cầu.

**Files:**
- Modify: `AI_Storytelling_Backend/docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`

- [ ] **Step 1:** Sau khi Task 2–5 đã review xong, đối chiếu tên trường JSON thực tế trong diff rồi viết.
- [ ] **Step 2:** Rà tài liệu trong `docs/` còn ghi "Add-on chỉ cộng lượt AI" (`grep -rn "Add-on\|Gói bổ sung" docs`) và sửa cho khớp.

---

## Thứ tự và song song

Task 1 → 2 → 3 → 4 → 5 chạy tuần tự vì cùng sửa `PaymentService.cs`/`SubscriptionService.cs` và phụ thuộc schema. Task 6 có thể chạy song song với Task 3–5 (khác repo, chỉ cần hợp đồng JSON của Task 2). Task 7 chạy sau Task 6 vì cùng sửa `backendContracts.ts`. Task 8 chạy cuối.
