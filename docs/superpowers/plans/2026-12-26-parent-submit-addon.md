# Gói bổ sung lượt gửi duyệt cho phụ huynh Implementation Plan

> **For agentic workers:** Triển khai từng task theo `SEP490/CLAUDE.md`: Codex code, Claude review và tự chạy test. Claude chỉ code thay khi người dùng cho phép riêng cho plan này. Các bước dùng ô tích (`- [ ]`) để theo dõi.

**Goal:** Phụ huynh đang có gói tháng mua thêm được lượt gửi duyệt theo số lượng, có giảm giá, dùng trong 90 ngày.

**Architecture:** Thêm một gói `AddOn` cho phụ huynh, dùng cột `SubmitCredits` có sẵn. Backend nới quy tắc bán và mua nhiều, tính hạn riêng khi áp gói, trả thêm số lượt mua thêm ở API hạn mức. Frontend thêm loại thẻ thứ ba và lối mua từ màn chia sẻ.

**Tech Stack:** .NET 10, EF Core, PostgreSQL, xUnit; Next.js, React, TypeScript, Vitest.

**Spec:** `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-26-parent-submit-addon-design.md`

## Global Constraints

- Điều kiện bắt đầu: thay đổi "3 cấu hình hệ thống" đang nằm trong thư mục làm việc của cả hai repo đã được commit, hoặc người dùng đồng ý dùng worktree. Mỗi repo một nhánh mới từ `origin/main`, tên đề xuất `feat/parent-submit-addon`, tạo khi người dùng đồng ý.
- Thứ tự: Backend 1 → 2 → 3 → 4, Frontend 5 → 6 → 7, rồi 8. Deploy Backend và migration trước, Frontend ngay sau.
- Gói: `Thêm lượt gửi duyệt truyện`, `AddOn`/`User`, **5 lượt / 19.000 đ**, tối đa **5** đơn vị, bậc `3→5, 5→10`. Hạn **90 ngày** từ `PaidAt`.
- Chỉ phụ huynh đang có gói tháng mua được. Không đổi thẻ lượt đọc, gói của Creator, 2 lượt miễn phí, cách trừ và hoàn lượt.
- Mua lượt chỉ để gửi thêm truyện. Không sửa kiểm tra an toàn, kiểm thông tin cá nhân, hàng đợi và bước duyệt.
- API chỉ thêm trường. Backend tính và chốt số tiền; Frontend chỉ gửi `planId` và `quantity`.
- Câu tiếng Việt trong plan phải chép đúng từng chữ. CSS chỉ dùng lớp, biến màu và cỡ chữ có sẵn.
- Test cũ chỉ được đổi kỳ vọng khi có tên trong task. Test khác hỏng thì dừng và báo.
- Không đọc, in hoặc chép `appsettings.*.json`, `.env`, connection string. Không commit, push, mở PR hay tạo worktree. Không tạo file ngoài mục `Files`.

## Review Focus

1. Admin chỉ đổi giá, không gửi `submitCredits` → gói vẫn giữ số lượt, `MaxQuantity` và bậc giảm, không bị báo "bán một loại lượt" (Task 1).
2. Quyền chia sẻ bị tắt sau khi phụ huynh đã tạo giao dịch → tiền về vẫn cộng lượt (Task 1).
3. Webhook gửi lại cho giao dịch chỉ có lượt gửi duyệt → chỉ cộng một lần (Task 2).
4. Lượt mua thêm hết hạn trước cuối tháng → được trừ trước lượt miễn phí (Task 3).
5. Backend cũ không trả trường mới → trang gói và màn chia sẻ vẫn hiện như hiện nay (Task 5, 6).

---

### Task 1: Backend cho bán lượt gửi duyệt cho phụ huynh

**Việc này làm gì (nói dễ hiểu):** Cho phép gói bổ sung của phụ huynh có lượt gửi duyệt và mua nhiều một lần. Khi Admin đang tắt quyền chia sẻ, gói bị khóa để phụ huynh không trả tiền cho thứ chưa dùng được.

**Cần thêm / còn thiếu:**
- Đã có: cột `SubmitCredits` trên gói và giao dịch, công thức giá theo số lượng, điều kiện phải có gói tháng.
- Cần thêm: phụ huynh được bán lượt gửi duyệt, quy tắc mua nhiều cho loại thứ ba, khóa theo quyền chia sẻ, trường số ngày dùng.
- Còn thiếu / ngoài phạm vi: hạn 90 ngày khi cộng lượt ở Task 2; gói mặc định ở Task 4.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Payments/PlanRules.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/Payments/Services/PaymentService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/Payments/DTOs/PaymentDtos.cs`
- Modify: `src/Core/StoryPlatform.Domain/Entities/SubscriptionPlan.cs` (chỉ chú thích)
- Test: `tests/StoryPlatform.UnitTests/Features/Payments/{PlanRulesTests,PaymentServiceTests}.cs`

**Interfaces:**
- Consumes: `IAccessPolicy.RoleHoldsAsync(string roleCode, string permission, CancellationToken)`, `PlanRules.TotalPrice`, `PlanRules.DiscountPercentFor`.
- Produces trong `PlanRules`: `public const int ParentSubmitAddOnValidDays = 90;` và `public static int? SubmitCreditsValidDays(SubscriptionPlan plan, int submitCredits)`; trả 90 khi `AddOn` + `User` + `submitCredits > 0`, còn lại null.
- Produces trên `SubscriptionPlanDto`: `int? SubmitCreditsValidDays`.

- [ ] **Step 1: Viết test cho `PlanRules`**

`SubmitCreditsValidDays` trả 90 cho gói bổ sung phụ huynh có 5 lượt; trả null khi 0 lượt, khi là gói bổ sung Creator, khi là `Reading`. Thêm một `[Theory]` tính tổng tiền với giá 19.000 và bậc `(3,5),(5,10)`: `1→19000, 2→38000, 3→54000, 4→72000, 5→85000`.

- [ ] **Step 2: Viết test cho `PaymentService`**

Thêm hằng `SubmitsPlanId = 32` và hàm `SeedSubmitsPlan()` tạo gói ở Global Constraints. Để thử lúc quyền bị tắt, tạo thêm một `PaymentService` với `Mock<IAccessPolicy>` có `RoleHoldsAsync(...)` trả `false`.

| Tên test | Kỳ vọng |
|---|---|
| `CreatePlan_ParentAddOnSellingOnlySubmits_WithQuantity_Succeeds` | Lưu `SubmitCredits = 5`, `MaxQuantity = 5`, hai bậc giảm |
| `CreatePlan_ParentAddOnSellingSubmitsAndAi_SingleUnit_Succeeds` | `MaxQuantity = 1` thì tạo được |
| `CreatePlan_ParentAddOnTwoKinds_WithQuantity_Throws` | Lượt gửi duyệt cùng lượt AI, và cùng lượt đọc: `SingleKindMessage` |
| `CreatePlan_CreatorSubmitAddOn_WithQuantity_Throws` | `SingleKindMessage` |
| `CreatePlan_SubmitsTotalOverCap_Throws` | 30.000 lượt × 5: `Tổng số lượt một lần mua vượt giới hạn cho phép.` |
| `UpdatePlan_SubmitsPriceOnly_KeepsSubmitsAndTiers` | Không gửi `SubmitCredits`, `MaxQuantity`, `QuantityDiscounts`: ba giá trị giữ nguyên |
| `ListActivePlans_Submits_ReturnsValidDays` | Phụ huynh có gói tháng: 90, `IsPurchasable = true`. Gói bổ sung Creator: null |
| `ListActivePlans_SharingDisabled_LocksOnlySubmits` | Gói gửi duyệt có `LockedReason` ở Step 4; gói lượt AI vẫn mua được |
| `ListActivePlans_NoPlanAndSharingDisabled_ReportsMissingPlanFirst` | `LockedReason = AddOnLockedReason` |
| `CreateTransaction_Submits_SnapshotsQuantity` | Mua 3: `Amount 54000`, `Quantity 3`, `DiscountPercent 5`, `SubmitCredits 15`, `AiCredits 0`, `AddOnFundPercent` null |
| `CreateTransaction_SubmitsOverMax_Throws` | Mua 6: `Số lượng phải từ 1 đến 5.` |
| `CreateTransaction_SharingDisabled_Throws` | `ConflictException`, không tạo giao dịch |
| `Webhook_SharingDisabledAfterCheckout_StillAppliesPlan` | Giao dịch đang chờ, webhook đúng tiền: gọi áp gói một lần |

Test cũ được đổi trong task này:
- `UpdatePlan_AddOnWithSubmitCredits_ThrowsAndPlanUnchanged` → `UpdatePlan_ParentAddOn_AcceptsSubmitCredits`, kỳ vọng `(AiCredits, SubmitCredits) = (5, 5)`.
- Hằng `SingleKindMessage` → câu ở Step 4.

- [ ] **Step 3: Chạy cho thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~PlanRulesTests|FullyQualifiedName~PaymentServiceTests"`
Expected: không biên dịch được vì thiếu `SubmitCreditsValidDays`. Sau khi thêm chữ ký rỗng, các test mới FAIL.

- [ ] **Step 4: Sửa code**

- `SellsSubmitCredits`: mọi gói `AddOn` đều được bán lượt gửi duyệt, cùng `CreatorMonthly` và `CreatorPack`.
- `EnsureQuantityRules`: gói phải là `AddOn`/`User`, không có hồ sơ bé và trợ lý viết, có đúng một trong `AiCredits`, `AddOnLibraryStories`, `SubmitCredits` lớn hơn 0. Thêm `SubmitCredits * MaxQuantity <= MaxCredits`, nhân bằng `long`.
- `UpdatePlanAsync`: gói tạm truyền vào `EnsureQuantityRules` phải có `SubmitCredits = submitCredits`.
- Câu lỗi: `Chỉ Gói bổ sung của phụ huynh bán một loại lượt (truyện AI, lượt đọc hoặc lượt gửi duyệt) mới cho mua nhiều.`
- Khóa theo quyền: gói `AddOn`/`User` có `SubmitCredits > 0` và `RoleHoldsAsync(RoleCodes.User, Permissions.Parent.CommunityPublish)` trả false. Câu: `Chia sẻ truyện lên cộng đồng đang tạm tắt.` Lý do về gói tháng được xét trước. Dùng chung một hàm cho danh sách gói và tạo giao dịch; danh sách chỉ hỏi quyền một lần.
- Danh sách gói trả `SubmitCreditsValidDays`.
- Sửa chú thích còn nói lượt gửi duyệt chỉ của Creator hoặc mua nhiều chỉ có hai loại.

- [ ] **Step 5: Chạy lại lệnh ở Step 3**

Expected: PASS toàn bộ hai lớp test.

---

### Task 2: Cộng lượt với hạn 90 ngày

**Việc này làm gì (nói dễ hiểu):** Khi tiền về, hệ thống cộng đúng số lượt gửi duyệt đã mua và cho dùng trong 90 ngày, kể cả khi gói tháng hết trước.

**Cần thêm / còn thiếu:**
- Đã có: bước áp gói bổ sung đã cộng lượt gửi duyệt, chống cộng hai lần, đối soát giao dịch chưa áp.
- Cần thêm: hạn riêng cho lượt gửi duyệt của phụ huynh.
- Còn thiếu / ngoài phạm vi: lượt của Creator vẫn hết hạn cùng chu kỳ.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Payments/Services/SubscriptionService.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/Payments/{SubscriptionServiceTests,PaymentReconciliationServiceTests}.cs`
- Test: `tests/StoryPlatform.IntegrationTests/Api/SubscriptionPurchaseApiTests.cs`

**Interfaces:**
- Consumes: `PlanRules.SubmitCreditsValidDays(SubscriptionPlan, int)` từ Task 1.
- Produces: lô `CreditLot` có `Source = AddOn`, `CreditType = Submit`, `ExpiresAt = PaidAt + 90 ngày`.

- [ ] **Step 1: Viết test unit**

| Tên test | Kỳ vọng |
|---|---|
| `Apply_ParentSubmitAddOn_GrantsSubmitLotValid90Days` | Giao dịch chốt 15 lượt, `PaidAt = Now.AddHours(-1)`, đang có gói: đúng một lô `(AddOn, Submit, 15, PaidAt + 90 ngày)`; không có lô AI, không có `UserAddOn` |
| `Apply_ParentSubmitAddOn_NoActivePlan_StillValid90Days` | Cùng hạn như trên |
| `Apply_ParentSubmitAddOn_Twice_GrantsOnce` | Một lô |
| `Apply_CreatorSubmitAddOn_ExpiresWithCycle` | `ExpiresAt` bằng `EndAt` của chu kỳ |
| `Apply_Upgrade_DoesNotShortenSubmitLot` | Lô `Submit` còn 80 ngày giữ nguyên hạn khi nâng gói |
| `Detect_SubmitAddOn_NotApplied_CreatesOpenException` | `AiCredits = 0`, `SubmitCredits = 5`, chưa có lô: một mục cần xử lý |

Nếu đã có test Creator tương đương thì giữ test đó, không viết trùng.

- [ ] **Step 2: Viết test API `PurchaseSubmitAddOn_WithQuantity_IncreasesParentQuota`**

Theo mẫu `PurchaseAddOn_WithQuantity_GrantsAllCredits`, kể cả phần `finally` ngừng bán gói. Mua 3 đơn vị giá 54.000 đ, gửi webhook hai lần. Kỳ vọng `GET /api/v1/parent/community-stories/quota` có `remaining = 17` (2 miễn phí + 15), và `/TokenQuota/me` trước và sau khi mua giống nhau.

- [ ] **Step 3: Chạy cho thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~SubscriptionServiceTests|FullyQualifiedName~PaymentReconciliationServiceTests"`
Expected: hai test hạn 90 ngày FAIL vì lô đang hết hạn cùng chu kỳ.

- [ ] **Step 4: Sửa nhánh `PlanType.AddOn` trong `ApplyPaidTransactionAsync`**

Hạn của lô `Submit` = `paidAt.AddDays(n)` khi `SubmitCreditsValidDays` có giá trị, ngược lại là `addOnExpiresAt`. Tính số lượt một lần rồi dùng cho cả hai chỗ. Giữ nguyên `SubmitCreditsFor`, chỉ sửa chú thích: dự phòng theo gói chỉ dành cho Creator.

- [ ] **Step 5: Chạy lại lệnh ở Step 3 và test API**

Run thêm: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~SubscriptionPurchaseApiTests"`
Expected: PASS.

---

### Task 3: API hạn mức tách lượt mua thêm

**Việc này làm gì (nói dễ hiểu):** API cho biết trong số lượt còn lại có bao nhiêu lượt mua thêm và lượt nào hết hạn sớm nhất. Câu báo hết lượt cũng chỉ phụ huynh chỗ mua thêm.

**Cần thêm / còn thiếu:**
- Đã có: `GET /quota` trả tổng số lượt; luật trừ lô sắp hết hạn trước.
- Cần thêm: hai trường mới và câu báo mới.
- Còn thiếu / ngoài phạm vi: không đổi luật trừ, hoàn lượt.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/TokenQuota/DTOs/TokenQuotaDtos.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/TokenQuota/Services/TokenQuotaService.Creator.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/TokenQuota/TokenQuotaServiceParentShareTests.cs`
- Test: `tests/StoryPlatform.IntegrationTests/Api/ParentCommunityModerationApiTests.cs`

**Interfaces:**
- Produces: `ParentSubmitQuotaDto(int MonthlyAllowance, int Remaining, DateTime ResetsAt, int PurchasedRemaining, DateTime? PurchasedExpiresAt)`.

- [ ] **Step 1: Viết test**

| Tên test | Kỳ vọng |
|---|---|
| `Quota_without_purchase_has_no_purchased_part` | `(2, 0, null)` cho `Remaining, PurchasedRemaining, PurchasedExpiresAt` |
| `Quota_reports_purchased_lots_and_earliest_expiry` | Hai lô `AddOn` còn 5 và 3, hạn +80 và +20 ngày, thêm một lô đã hết hạn: `(10, 8, hạn +20 ngày)` |
| `Free_lot_is_charged_before_a_later_purchased_lot` | Lô mua hạn sau cuối tháng: hai lần gửi đầu trừ lô miễn phí, lần ba trừ lô mua |
| `Purchased_lot_expiring_before_month_end_is_charged_first` | Đặt hạn lô mua giữa thời điểm hiện tại và `ResetsAt`: lần gửi đầu trừ lô mua |
| `Withdraw_refunds_the_purchased_lot` | Lô mua trở lại số cũ |
| `Zero_monthly_allowance_can_still_use_purchased_credits` | `ParentMonthlySubmitCredits = 0`, có lô mua: gửi được |

Test cũ được đổi trong task này:
- `Third_submission_is_refused_resubmit_is_free_and_withdraw_refunds`: so với câu mới ở Step 3.
- `ParentCommunityModerationApiTests`, dòng so `hết lượt gửi duyệt của tháng này`: đổi thành `mua thêm lượt ở trang Nâng cấp gói`.

- [ ] **Step 2: Chạy cho thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~TokenQuotaServiceParentShareTests"`
Expected: không biên dịch được vì thiếu hai trường mới.

- [ ] **Step 3: Sửa code**

- Lô mua thêm là lô trong `lots` có `Source == CreditSource.AddOn`.
- Câu mới: `Bạn đã hết lượt gửi duyệt. Hãy chờ hạn mức tháng sau hoặc mua thêm lượt ở trang Nâng cấp gói.`

- [ ] **Step 4: Chạy lại**

Run: lệnh ở Step 2, rồi `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~ParentCommunity"`
Expected: PASS.

---

### Task 4: Gói mặc định trong database

**Việc này làm gì (nói dễ hiểu):** Thêm sẵn gói 5 lượt giá 19.000 đ vào hệ thống đang chạy và vào dữ liệu mẫu, không đụng tới gói Admin đã chỉnh.

**Cần thêm / còn thiếu:**
- Đã có: cách chèn gói theo tên trong `AddMonthlyPlanLineup`.
- Cần thêm: migration dữ liệu và một dòng seed.
- Còn thiếu / ngoài phạm vi: không thêm cột, không sửa `HasData`.

**Files:**
- Create: `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AddParentSubmitAddOn.cs` (và file Designer do EF sinh)
- Modify: `Database/Seed/37_subscription_plans.sql`
- Test: `tests/StoryPlatform.IntegrationTests/Postgres/SubscriptionPostgresTests.cs`

**Interfaces:**
- Produces: gói `Thêm lượt gửi duyệt truyện`; Id do sequence cấp trên DB đang chạy, Id 12 trong seed.

- [ ] **Step 1: Viết test PostgreSQL**

Theo mẫu nhóm `Migration_AddOnQuantity_*`, so cả `MaxQuantity` và `QuantityDiscounts`:

| Tên test | Kỳ vọng |
|---|---|
| `Migration_ParentSubmitAddOn_AddsOnePlan` | Thêm đúng một gói với giá trị ở Global Constraints; các gói cũ không đổi |
| `Migration_ParentSubmitAddOn_SkipsExistingName` | Đã có gói `thêm lượt gửi duyệt truyện` (chữ thường): không thêm, không sửa |
| `Migration_ParentSubmitAddOn_Down_RemovesUnsoldAndKeepsSold` | Chưa bán thì bị xóa; đã có giao dịch thì còn lại với `IsActive = false`; giao dịch vẫn còn |

Test cũ được đổi trong task này: `Migration_ConvertsLeftoverPersonalQuotaToLegacyLots_AndSeedsNewPlans` chạy tới migration mới nhất, nên danh sách gói có thêm `12:AddOn:User:19000:0:5:True` và gói tạo sau đó có Id `13` (đang là 12).

- [ ] **Step 2: Tạo migration**

Run: `dotnet ef migrations add AddParentSubmitAddOn -p src/Core/StoryPlatform.Infrastructure -s src/Core/StoryPlatform.Api`
Expected: `Up` và `Down` rỗng, snapshot không có thay đổi. Nếu EF sinh thay đổi schema thì dừng và báo.

- [ ] **Step 3: Viết SQL cho `Up` và `Down`**

- `Up`: `INSERT ... SELECT ... WHERE NOT EXISTS` theo `LOWER("Name")` trong các gói chưa xóa. Không ghi `Id`. Điền đủ các cột như `AddMonthlyPlanLineup`, thêm `MaxQuantity` và `QuantityDiscounts`.
- `Down`: xóa khi đúng tên, `AddOn`, `User` và không có dòng nào trong `payment_transactions`; sau đó đặt `IsActive = FALSE` cho gói còn lại khớp ba điều kiện tên, loại, đối tượng.

- [ ] **Step 4: Cập nhật seed**

Thêm dòng Id 12 với cùng giá trị. Sửa dòng mô tả đầu file: số gói từ 10 thành 11, thêm tên gói mới vào phần gói mua thêm của phụ huynh.

- [ ] **Step 5: Chạy test**

Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~SubscriptionPostgresTests"`
Expected: PASS khi biến môi trường `STORYPLATFORM_TEST_PG` trỏ tới PostgreSQL thử nghiệm. Không có biến này thì test bị bỏ qua: phải báo là **chưa kiểm chứng**, không báo là pass.

---

### Task 5: Thẻ mua lượt gửi duyệt trên trang gói

**Việc này làm gì (nói dễ hiểu):** Trang "Nâng cấp gói" có thêm thẻ thứ ba để phụ huynh chọn số lượt gửi duyệt, xem tổng tiền và mua như gói truyện AI.

**Cần thêm / còn thiếu:**
- Đã có: thẻ chọn số lượng, hộp xác nhận, thanh toán QR, lịch sử giao dịch.
- Cần thêm: loại thẻ lượt gửi duyệt, hình, câu chữ và hạn dùng.
- Còn thiếu / ngoài phạm vi: thẻ lượt đọc bị khóa giữ nguyên.

**Files** (từ `AI_Storytelling_Frontend/src/`):
- Modify: `app/types/backendContracts.ts`
- Modify: `app/features/account/{addOnText,addOnPrice}.ts`
- Modify: `app/features/account/{AddOnCard,PlanArt,ParentPlans}.tsx`
- Test: `tests/unit/account/{addOnPrice.test.ts,paymentSectionAddOn.test.ts,planArt.test.tsx,paymentSectionLibraryLimit.test.tsx}`

**Interfaces:**
- Consumes: `submitCreditsValidDays` từ API ở Task 1.
- Produces: `addOnKind(plan): 'ai' | 'reads' | 'submits' | 'other'`; `PlanArtKind` thêm `'add-submits'`; `SubscriptionPlanDto['submitCreditsValidDays']?: number | null`.

- [ ] **Step 1: Viết test câu chữ và giá**

Gói mẫu `submits`: giá 19.000, `aiCredits: 0`, `submitCredits: 5`, `submitCreditsValidDays: 90`, tối đa 5, bậc `3→5, 5→10`.

- `withQuantity(submits, 3)` có `submitCredits = 15`, `priceVnd = 54000`; gói gốc không đổi. `suggestedQuantities(submits)` là `[1, 3, 5]`.
- `addOnTitle(submits)` là `Thêm 5 lượt gửi duyệt`.
- `addOnKind`: chỉ có lượt gửi duyệt là `submits`; có thêm lượt AI là `ai`; có thêm lượt đọc là `reads`; có thêm hồ sơ bé hoặc trợ lý viết là `other`.
- `addOnValidity(submits, null)` là `{ title: 'Dùng trong 90 ngày từ lúc thanh toán' }`.
- `addOnConfirm(submits, null)` là `Mua {tên} (19.000 đ): thêm 5 lượt gửi duyệt, dùng trong 90 ngày từ lúc thanh toán.`
- Gói có cả lượt AI và lượt gửi duyệt, cùng 90 ngày: một câu hạn chung, không có "phần còn lại".
- Gói có lượt gửi duyệt và 1 hồ sơ bé: title `Lượt gửi duyệt dùng trong 90 ngày từ lúc thanh toán`, note `Phần còn lại hết hạn cùng gói ngày 05/01/2027`.
- Gói có cả ba phần: title `Lượt truyện AI và lượt gửi duyệt dùng trong 90 ngày từ lúc thanh toán`, note như trên.
- Thiếu `submitCreditsValidDays`: hết hạn cùng gói như câu hiện nay.
- Mọi kỳ vọng cũ của gói lượt AI và gói lượt đọc giữ nguyên.

- [ ] **Step 2: Viết test thẻ**

Trong `paymentSectionLibraryLimit.test.tsx`, dùng hàm `card` có sẵn:

- Thẻ có `Thêm lượt gửi duyệt`, `19.000 đ mỗi 5 lượt`, `Dùng trong 90 ngày từ lúc thanh toán` và câu ở Step 4.
- Ba mức: `5 lượt`/`19.000 đ`, `15 lượt`/`Giảm 5%`, `25 lượt`/`Giảm 10%`.
- Bấm `25 lượt`: nút là `Mua 25 lượt gửi duyệt · 85.000 đ`, nút cộng bị khóa, bấm mua gọi `onBuy(submits, 5)`.
- Bị khóa: hiện `Chia sẻ truyện lên cộng đồng đang tạm tắt.`, không có nút.
- Đang đọc không giới hạn: gói có cả lượt đọc và lượt gửi duyệt vẫn mua được; gói chỉ có lượt đọc vẫn khóa như cũ.
- Thứ tự thẻ khi đưa vào theo thứ tự ngược: AI, lượt đọc, lượt gửi duyệt.
- Hộp xác nhận khi mua 3 đơn vị: `Thêm 15 lượt gửi duyệt`, và `create` được gọi với `(id, 3)`.

`planArt.test.tsx`: thêm `add-submits`, kỳ vọng 7 hình khác nhau (đang là 6).

- [ ] **Step 3: Chạy cho thấy fail**

Run (trong `src/`): `npx vitest run tests/unit/account`
Expected: các test mới FAIL, test cũ PASS.

- [ ] **Step 4: Sửa code**

- `addOnConfirm` và `addOnValidity` dùng chung một hàm nội bộ để gom các phần có hạn riêng theo số ngày. Tên từng phần: `lượt truyện AI`, `lượt gửi duyệt`. Nếu hai phần khác số ngày thì mỗi phần một vế, nối bằng `; `.
- `AddOnCard`: số lượt mỗi đơn vị, đơn vị và tên lấy theo ba loại. Thẻ gửi duyệt có thêm dòng: `Mỗi lượt gửi một truyện cho kiểm duyệt viên. Tranh và giọng đọc tính riêng 1 lượt AI.` Dòng này hiện cả khi Admin để `maxQuantity = 1`, và ẩn khi thẻ bị khóa.
- `AddOnCard`, dạng mua từng gói: có `submitCreditsValidDays` thì hiện `Lượt gửi duyệt dùng trong {n} ngày`.
- `PlanArt`: `add-submits` ghép `Book` và `Spark` có sẵn, khác hình `add-reads`.
- `ParentPlans`: `onlyReads` trong `blockedReason` phải loại gói có `submitCredits > 0`. Thứ tự `{ ai: 0, reads: 1, submits: 2, other: 3 }`. Khi không gói nào giảm giá và có gói gửi duyệt có hạn riêng, câu giới thiệu là `Mua lẻ khi thiếu lượt. Hạn dùng ghi trên từng gói.` Các trường hợp khác giữ câu cũ.

- [ ] **Step 5: Chạy lại**

Run: `npx vitest run tests/unit/account` rồi `npm run typecheck:strict`
Expected: PASS, không lỗi kiểu.

---

### Task 6: Số lượt và lối mua ở màn chia sẻ

**Việc này làm gì (nói dễ hiểu):** Màn chia sẻ ghi rõ lượt nào là mua thêm và dùng đến khi nào. Khi hết lượt, phụ huynh bấm được sang trang gói để mua.

**Cần thêm / còn thiếu:**
- Đã có: nhãn số lượt ở danh sách và ở bước gửi duyệt, câu báo hết lượt.
- Cần thêm: câu tách lượt mua thêm, liên kết tới trang gói.
- Còn thiếu / ngoài phạm vi: không mua trực tiếp ngay trong màn chia sẻ.

**Files** (từ `AI_Storytelling_Frontend/src/`):
- Modify: `app/types/parentCommunity.ts`
- Modify: `app/features/community-share/{shareState.ts,ShareList.tsx,ShareSubmitStep.tsx}`
- Test: `tests/unit/features/community-share/{shareState.test.ts,shareSubmitStep.test.tsx,communityShareWorkspace.test.tsx}`

**Interfaces:**
- Consumes: `purchasedRemaining?: number`, `purchasedExpiresAt?: string | null` trên `ParentSubmitQuota`.
- Produces trong `shareState.ts`: `submitQuotaText(quota: ParentSubmitQuota): string` và `outOfSubmitsText(quota: ParentSubmitQuota): string`.

- [ ] **Step 1: Viết test**

| Dữ liệu | `submitQuotaText` |
|---|---|
| còn 2, thiếu hai trường mới, hoặc mua thêm 0 | `Còn 2 lượt gửi duyệt tháng này` |
| còn 3, mua thêm 1, hạn 26/03/2027 | `Còn 3 lượt gửi duyệt, gồm 1 lượt mua thêm dùng đến 26/03/2027` |
| còn 6, mua thêm 5, hạn 26/03/2027 | `Còn 6 lượt gửi duyệt, gồm 5 lượt mua thêm, sớm nhất hết hạn 26/03/2027` |

- `outOfSubmitsText` với `resetsAt` là 01/01/2027 giờ Việt Nam: `Bạn đã hết lượt gửi duyệt. Hãy chờ đến 01/01/2027 hoặc mua thêm lượt.` Thử với `2026-12-31T17:00:00Z` để bắt lỗi lệch ngày.
- `ShareSubmitStep`, hết lượt: có câu trên, nút gửi bị khóa, có liên kết `Xem gói bổ sung` với `href="/app/account-payment"`.
- `ShareSubmitStep`, còn lượt hoặc được gửi lại miễn phí: không có liên kết.
- `ShareList`: hiện câu của `submitQuotaText`.

- [ ] **Step 2: Chạy cho thấy fail**

Run: `npx vitest run tests/unit/features/community-share`
Expected: FAIL vì chưa có hai hàm.

- [ ] **Step 3: Sửa code**

Ngày dùng `formatVnDate`. Liên kết dùng `Link` của Next như `ChildrenWorkspace.tsx`, lớp `btn btn-s`, đặt cạnh câu lý do trong `pa-actions bar`. Điều kiện hiện là hết lượt và lần gửi cần trừ lượt, không phụ thuộc lý do chặn nào đang hiện.

- [ ] **Step 4: Chạy lại**

Run: `npx vitest run tests/unit/features/community-share` rồi `npm run typecheck:strict`
Expected: PASS.

---

### Task 7: Admin quản lý gói gửi duyệt của phụ huynh

**Việc này làm gì (nói dễ hiểu):** Admin tạo và sửa được số lượt gửi duyệt, giá và mức giảm của gói bổ sung cho phụ huynh ngay trên trang quản lý gói.

**Cần thêm / còn thiếu:**
- Đã có: ô lượt gửi duyệt cho gói Creator, phần mua nhiều cho gói AI và gói đọc.
- Cần thêm: mở hai phần đó cho gói bổ sung có lượt gửi duyệt của phụ huynh.
- Còn thiếu / ngoài phạm vi: không đổi gói tháng và gói Creator.

**Files** (từ `AI_Storytelling_Frontend/src/`):
- Modify: `app/features/staff/planBenefits.ts`
- Modify: `app/features/staff/{CreatePlanDialog,AdminSystem}.tsx`
- Modify: `app/features/staff/plan-settings/QuantityDiscountSection.tsx` (chỉ khi câu chữ hoặc chú thích còn nói hai loại lượt)
- Test: `tests/unit/staff/{adminPlanQuantity,adminPlanAddOnBenefits,adminPlanBenefits}.test.ts`

**Interfaces:**
- Produces: `canSellMany(aiCredits: number, a: AddOnBenefits, submitCredits?: number): boolean` (mặc định 0); tham số của `quantityError` thêm `submitCredits?: number` (mặc định 0).
- `planDraft` vẫn trả `submitEditable` và `addOnEditable`; cả hai cùng `true` với gói bổ sung của phụ huynh khi Backend trả `submitCredits`.

- [ ] **Step 1: Viết test**

- `canSellMany`: `(0, ZERO, 5)` true; `(1, ZERO, 5)` false; `(0, reads(20), 5)` false; `(0, có hồ sơ bé, 5)` false.
- `quantityError` với 30.000 lượt gửi duyệt × 5: `Tổng số lượt một lần mua vượt giới hạn cho phép.` Gói mặc định ở Global Constraints: null.
- `planDraft`, gói phụ huynh có 5 lượt gửi duyệt: đổi thành 6 thì `request.submitCredits = 6`, `valid` và `quantityEditable` đều true, không có `addOnBenefits`.
- `planDraft`, đưa về 0: lỗi `Gói bổ sung phải cộng thêm ít nhất một quyền lợi.`
- `planDraft`, thêm lượt AI vào gói đang có bậc giảm: gửi `maxQuantity = 1` và `quantityDiscounts = []`.
- `planBenefitItems`: gói phụ huynh có 5 lượt có chip `submit`; có 0 lượt thì không có chip.
- Test cũ `gói mua thêm của phụ huynh không gửi submitCredits` giữ nguyên và phải PASS: gói mẫu không có trường `submitCredits`, tức Backend cũ.

- [ ] **Step 2: Chạy cho thấy fail**

Run: `npx vitest run tests/unit/staff/adminPlanQuantity.test.ts tests/unit/staff/adminPlanAddOnBenefits.test.ts tests/unit/staff/adminPlanBenefits.test.ts`
Expected: các test mới FAIL.

- [ ] **Step 3: Sửa code**

- `planDraft`: `addOnEditable` là `AddOn` không phải của Creator. `submitEditable` là gói của Creator, hoặc `addOnEditable` và `plan.submitCredits !== undefined`.
- `CreatePlanDialog`: ô "Lượt gửi duyệt" hiện khi là gói Creator hoặc gói bổ sung của phụ huynh; kiểm số, kiểm quyền lợi, kiểm mua nhiều và nội dung gửi lên dùng cùng điều kiện đó. Đổi sang loại gói không có ô này thì gửi 0. Lỗi quyền lợi chỉ hiện một lần.
- `AdminSystem`: chỉ sửa nếu lỗi quyền lợi bị hiện hai lần hoặc không hiện.

- [ ] **Step 4: Chạy lại**

Run: lệnh ở Step 2, rồi `npm run typecheck:strict`
Expected: PASS.

---

### Task 8: Tài liệu và kiểm chứng toàn bộ (Claude làm)

**Việc này làm gì (nói dễ hiểu):** Cập nhật tài liệu cho đúng cách bán mới và kiểm tra cả hệ thống trước khi giao cho người dùng.

**Cần thêm / còn thiếu:**
- Đã có: tài liệu API gói, tài liệu chia sẻ cộng đồng, trang hướng dẫn test.
- Cần thêm: gói mới, trường mới, câu báo mới.
- Còn thiếu / ngoài phạm vi: deploy và commit do người dùng quyết định.

**Files:**
- Modify: `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md` (mục 1, 2, 3, 10.1, 10.5)
- Modify: `docs/PARENT_COMMUNITY_PUBLISHING_API_GUIDE.md` (`GET /quota`, bảng lỗi)
- Modify: `docs/api/parent-community-publishing-api-test-guide.html` (chỉ phần dữ liệu, không sửa engine)
- Modify: `docs/superpowers/specs/2026-12-24-parent-community-publishing-design.md` (ghi chú đã được thay thế)
- Modify: `docs/superpowers/specs/2026-12-26-parent-submit-addon-design.md` (trạng thái)

- [ ] **Step 1: Review diff của Codex.** `git status` và `git diff` ở cả hai repo chỉ có file nêu trong plan. Đối chiếu từng mục spec và Review Focus. Lỗi thì gửi lại đúng phiên Codex.
- [ ] **Step 2: Chạy Backend.** `dotnet build StoryPlatform.sln`, rồi chạy song song `dotnet test tests/StoryPlatform.UnitTests --no-build` và `dotnet test tests/StoryPlatform.IntegrationTests --no-build`. Expected: 0 lỗi. Ghi riêng số test PostgreSQL bị bỏ qua.
- [ ] **Step 3: Chạy Frontend** trong `src/`: `npm run typecheck:strict`, `npm run lint`, `npm test`, sau đó `npm run build`. Expected: tất cả thành công.
- [ ] **Step 4: Xem trên trình duyệt** với Backend local: thẻ mới ở màn rộng và màn điện thoại, mua 15 lượt tới màn QR hiện 54.000 đ, màn chia sẻ khi còn lượt và khi hết lượt, form tạo và sửa gói của Admin.
- [ ] **Step 5: Cập nhật tài liệu** theo danh sách `Files`, mở trang HTML kiểm không có lỗi console.
- [ ] **Step 6: Báo cáo** theo mẫu Created / Modified / Deleted / Tests / Notes, ghi rõ phần chưa kiểm chứng.
