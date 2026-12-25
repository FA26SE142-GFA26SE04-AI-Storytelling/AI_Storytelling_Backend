# Mua Gói bổ sung theo số lượng, giảm giá khi mua nhiều Implementation Plan

> **For agentic workers:** Triển khai từng task theo `SEP490/CLAUDE.md`: Codex code, Claude review và tự chạy test. Codex hết hạn mức đến 2027-01-06; Claude chỉ code thay khi người dùng cho phép riêng cho plan này. Các bước dùng ô tích (`- [ ]`) để theo dõi.

**Goal:** Phụ huynh mua một lần nhiều truyện AI hoặc nhiều lượt đọc, được giảm giá theo số lượng; Admin chỉnh được mức giảm.

**Architecture:** Gói có thêm số lượng tối đa và danh sách bậc giảm. Backend tính tiền bằng một hàm thuần trong `PlanRules`, rồi nhân số lượt và chốt lên `PaymentTransaction` như hiện nay, nên bước cộng lượt không đổi. Frontend tạo một "gói đã nhân số lượng" để thẻ, hộp xác nhận và câu chữ dùng lại code sẵn có.

**Tech Stack:** .NET 10, EF Core, PostgreSQL, xUnit; Next.js, React, TypeScript, Vitest.

**Spec:** `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-25-addon-quantity-discount-design.md`

## Global Constraints

- Bắt đầu sau khi PR Backend 390 và Frontend 259 đã merge. Mỗi repo một nhánh mới từ `origin/main`, tên đề xuất `feat/addon-quantity-discount`, tạo khi người dùng đồng ý.
- Thứ tự: Task 1 → 2 → 3 (Backend), 4 → 5 → 6 (Frontend), 7. Deploy Backend trước.
- "Đơn vị" là nội dung một lần bán hiện tại của gói: 1 truyện AI, hoặc 20 lượt đọc.
- Giá: truyện AI **45.000 đ**, bậc `3→5, 5→8, 10→10`, tối đa **20**. Lượt đọc **19.000 đ**/20 lượt, bậc `3→5, 5→10`, tối đa **10**.
- Có giảm thì làm tròn **xuống** nghìn đồng; không giảm thì không làm tròn.
- Không đổi gói tháng, gói của Creator, hạn dùng của lượt và cách áp gói. DTO chỉ thêm trường.
- Backend tính và chốt số tiền; Frontend chỉ gửi `planId` và `quantity`.
- Câu tiếng Việt trong plan phải chép đúng từng chữ. CSS chỉ dùng biến màu và cỡ chữ có sẵn.
- Test cũ chỉ được đổi kỳ vọng khi có tên trong task. Test khác hỏng thì dừng và báo.
- Không đọc, in hoặc chép `appsettings.*.json`, `.env`, connection string. Không commit, push, mở PR hay tạo worktree. Không tạo file ngoài mục `Files`.

## Review Focus

1. Trang web cũ không gửi `quantity` → vẫn mua đúng 1 đơn vị với giá một đơn vị (Task 2).
2. Admin đổi giá giữa lúc phụ huynh đang chọn → màn mã QR báo giá vừa thay đổi (Task 5).
3. Admin đã tự sửa giá truyện AI trước khi deploy → migration không ghi đè (Task 1).
4. Admin đổi gói sang bán nhiều loại lượt khi gói đang có bậc giảm → bị chặn trên Backend; form gửi kèm việc xóa bậc giảm (Task 3, 6).
5. Webhook gửi lại cho giao dịch nhiều đơn vị → chỉ cộng lượt một lần (Task 2).

---

### Task 1: Cột mới, giá mới và hàm tính tiền

**Việc này làm gì (nói dễ hiểu):** Cho hệ thống chỗ lưu "mua tối đa bao nhiêu" và "mua nhiều thì giảm mấy phần trăm", đổi giá truyện AI thành 45.000 đ, và viết công thức tính tiền dùng chung.

**Cần thêm / còn thiếu:**
- Đã có: bảng gói, bảng giao dịch; cách cập nhật dữ liệu gói bằng migration trong `AddMonthlyPlanLineup`.
- Cần thêm: hai cột cho gói, hai cột cho giao dịch, dữ liệu mặc định, hàm tính tiền.
- Còn thiếu / ngoài phạm vi: chưa ai dùng số lượng ở task này; gói của Creator giữ 39.000 đ.

**Files:**
- Create: `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AddAddOnQuantityDiscounts.cs` (và file Designer do EF sinh)
- Create: `tests/StoryPlatform.UnitTests/Features/Payments/PlanRulesTests.cs`
- Modify: `src/Core/StoryPlatform.Domain/Entities/{SubscriptionPlan,PaymentTransaction}.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/{SubscriptionPlanConfiguration,PaymentTransactionConfiguration}.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/Migrations/ApplicationDbContextModelSnapshot.cs` (EF sinh)
- Modify: `src/Core/StoryPlatform.Application/Features/Payments/PlanRules.cs`
- Modify: `Database/Seed/37_subscription_plans.sql`
- Test: `tests/StoryPlatform.IntegrationTests/Postgres/SubscriptionPostgresTests.cs`

**Interfaces:**
- Produces trên `SubscriptionPlan`: `int MaxQuantity` (mặc định 1), `string? QuantityDiscounts` (cột `jsonb`, dạng `[{"minQuantity":3,"discountPercent":5}]`).
- Produces trên `PaymentTransaction`: `int Quantity` (mặc định 1), `int DiscountPercent` (mặc định 0).
- Produces trong `PlanRules`:
  - `public sealed record QuantityDiscount(int MinQuantity, int DiscountPercent);`
  - `public static IReadOnlyList<QuantityDiscount> ReadDiscounts(string? json)` — null hoặc rỗng trả danh sách rỗng.
  - `public static string? WriteDiscounts(IReadOnlyList<QuantityDiscount> tiers)` — danh sách rỗng trả null; khóa JSON kiểu camelCase.
  - `public static int DiscountPercentFor(IReadOnlyList<QuantityDiscount> tiers, int quantity)`
  - `public static long TotalPrice(int unitPriceVnd, int quantity, int discountPercent)`

- [ ] **Step 1: Viết `PlanRulesTests` cho hàm tính tiền**

```csharp
private static readonly QuantityDiscount[] Ai = [new(3, 5), new(5, 8), new(10, 10)];
private static readonly QuantityDiscount[] Reads = [new(3, 5), new(5, 10)];

[Theory]
[InlineData(1, 0, 45_000)]
[InlineData(2, 0, 90_000)]
[InlineData(3, 5, 128_000)]
[InlineData(4, 5, 171_000)]
[InlineData(5, 8, 207_000)]
[InlineData(9, 8, 372_000)]
[InlineData(10, 10, 405_000)]
[InlineData(20, 10, 810_000)]
public void AiPack_DiscountAndTotal(int quantity, int percent, long total)
{
    Assert.Equal(percent, PlanRules.DiscountPercentFor(Ai, quantity));
    Assert.Equal(total, PlanRules.TotalPrice(45_000, quantity, percent));
}

[Theory]
[InlineData(1, 0, 19_000)]
[InlineData(3, 5, 54_000)]
[InlineData(5, 10, 85_000)]
[InlineData(10, 10, 171_000)]
public void ReadPack_DiscountAndTotal(int quantity, int percent, long total)
{
    Assert.Equal(percent, PlanRules.DiscountPercentFor(Reads, quantity));
    Assert.Equal(total, PlanRules.TotalPrice(19_000, quantity, percent));
}

[Fact]
public void TotalPrice_NoDiscount_IsNotRounded_AndDoesNotOverflow()
{
    Assert.Equal(39_500, PlanRules.TotalPrice(39_500, 1, 0));
    Assert.Equal(10_000_000_000, PlanRules.TotalPrice(100_000_000, 100, 0));
}

[Fact]
public void Discounts_RoundTrip()
{
    Assert.Equal("""[{"minQuantity":3,"discountPercent":5}]""", PlanRules.WriteDiscounts([new(3, 5)]));
    Assert.Equal([new QuantityDiscount(3, 5)], PlanRules.ReadDiscounts("""[{"minQuantity":3,"discountPercent":5}]"""));
    Assert.Null(PlanRules.WriteDiscounts([]));
    Assert.Empty(PlanRules.ReadDiscounts(null));
}
```

- [ ] **Step 2: Chạy, thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter PlanRulesTests`
Expected: lỗi biên dịch vì chưa có `QuantityDiscount`.

- [ ] **Step 3: Thêm thuộc tính, cấu hình EF và các hàm ở mục Interfaces.** Trong EF: `MaxQuantity`, `Quantity` mặc định 1; `DiscountPercent` mặc định 0; `QuantityDiscounts` kiểu `jsonb`. Tính tiền bằng `long`.

- [ ] **Step 4: Chạy lại `PlanRulesTests`.** Expected: PASS.

- [ ] **Step 5: Viết test migration trong `SubscriptionPostgresTests`**

  - `Migration_AddOnQuantity_UpdatesDefaults`: sau migration, gói 4 là `45000`, `MaxQuantity 20`, ba bậc của truyện AI; gói `Thêm lượt đọc` là `19000`, `MaxQuantity 10`, hai bậc của lượt đọc; gói 2, 3, 6, 10, 11 có `MaxQuantity 1` và `QuantityDiscounts` null, gói 10 vẫn `39000`. Giao dịch có sẵn trước migration nhận `Quantity 1`, `DiscountPercent 0`, `Amount` không đổi.
  - `Migration_AddOnQuantity_KeepsAdminValues`: đặt gói 4 giá `42000` và gói lượt đọc giá `25000` trước migration → giá giữ nguyên, `MaxQuantity 1`, không có bậc.
  - `Migration_AddOnQuantity_Down_RestoresPrice`: lên rồi xuống → gói 4 về `39000`, bốn cột mới không còn.
  - Test cũ được đổi kỳ vọng: danh sách gói sau khi chạy **hết** migration, dòng `"4:AddOn:User:39000:1:0:True"` thành `"4:AddOn:User:45000:1:0:True"`. `Migration_MonthlyLineup_*` dừng ở `LineupMigration` nên giữ nguyên.

- [ ] **Step 6: Sinh migration và thêm phần dữ liệu**

Run: `dotnet ef migrations add AddAddOnQuantityDiscounts --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api --output-dir Migrations`

Mở file sinh ra, phần tự sinh chỉ được có bốn `AddColumn`/`DropColumn`; có `UpdateData` nào đụng `PriceVnd`, `AiCredits` hay `Name` thì xóa dòng đó. Thêm vào cuối `Up`:

```sql
UPDATE subscription_plans SET "PriceVnd" = 45000, "MaxQuantity" = 20, "UpdatedAt" = NOW(),
    "QuantityDiscounts" = '[{"minQuantity":3,"discountPercent":5},{"minQuantity":5,"discountPercent":8},{"minQuantity":10,"discountPercent":10}]'
WHERE "Id" = 4 AND "PlanType" = 'AddOn' AND "Audience" = 'User' AND "PriceVnd" = 39000 AND "AiCredits" = 1
  AND "AddOnChildProfiles" = 0 AND "AddOnLibraryStories" = 0 AND "AddOnWritingAssistPerDay" = 0;

UPDATE subscription_plans SET "MaxQuantity" = 10, "UpdatedAt" = NOW(),
    "QuantityDiscounts" = '[{"minQuantity":3,"discountPercent":5},{"minQuantity":5,"discountPercent":10}]'
WHERE "Name" = 'Thêm lượt đọc' AND "PlanType" = 'AddOn' AND "Audience" = 'User' AND "PriceVnd" = 19000 AND "AiCredits" = 0
  AND "AddOnChildProfiles" = 0 AND "AddOnLibraryStories" = 20 AND "AddOnWritingAssistPerDay" = 0;
```

Ở đầu `Down`, trước khi bỏ cột: đưa gói 4 về `39000` khi `"PriceVnd" = 45000 AND "MaxQuantity" = 20`.

- [ ] **Step 7: Cập nhật seed 37** cho khớp Step 6 (thêm hai cột vào danh sách cột và mọi dòng; gói khác là `1, NULL`).

- [ ] **Step 8: Chạy kiểm tra**

Run: `dotnet build StoryPlatform.sln`, rồi `dotnet test tests/StoryPlatform.UnitTests --filter Payments` và `dotnet test tests/StoryPlatform.IntegrationTests --filter "SubscriptionPostgresTests|StartupSeedPostgresTests"`
Expected: PASS. Test Postgres bị bỏ qua vì thiếu cơ sở dữ liệu thì ghi rõ trong báo cáo, không tính là đã qua.

---

### Task 2: Mua theo số lượng

**Việc này làm gì (nói dễ hiểu):** Phụ huynh gửi "mua 5" thì mã QR ra đúng tổng tiền đã giảm, và trả xong được đúng 5 lượt.

**Cần thêm / còn thiếu:**
- Đã có: giao dịch chốt `Amount`, `AiCredits`, `AddOnLibraryStories`; bước áp gói đọc các số đã chốt.
- Cần thêm: trường `quantity` khi mua; trả số lượng, mức giảm trong danh sách gói và giao dịch.
- Còn thiếu / ngoài phạm vi: không có giỏ hàng; vẫn chỉ một giao dịch bổ sung chờ thanh toán.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Payments/DTOs/PaymentDtos.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/Payments/Services/PaymentService.cs` (`CreateTransactionAsync`, `ListActivePlansAsync`, `SnapshotBenefits`, các hàm `MapTo...`)
- Test: `tests/StoryPlatform.UnitTests/Features/Payments/{PaymentServiceTests,SubscriptionServiceTests}.cs`
- Test: `tests/StoryPlatform.IntegrationTests/Api/SubscriptionPurchaseApiTests.cs`

**Interfaces:**
- Consumes: các hàm `PlanRules` của Task 1.
- Produces: `public class QuantityDiscountDto { public int MinQuantity { get; set; } public int DiscountPercent { get; set; } }`
- Produces: `CreatePaymentTransactionRequestDto.Quantity` (`int?`); `SubscriptionPlanDto` và `AdminSubscriptionPlanDto` có `int MaxQuantity`, `List<QuantityDiscountDto> QuantityDiscounts` (không bao giờ null); `PaymentTransactionDto` có `int Quantity`, `int DiscountPercent`.

- [ ] **Step 1: Viết test trong `PaymentServiceTests`** (gói truyện AI và lượt đọc có cấu hình như Global Constraints, phụ huynh đang có Gói Đọc)

  - `CreateTransaction_AddOnQuantity_SnapshotsTotalAndCredits`: mua 5 truyện AI → `Amount 207000`, `AiCredits 5`, `Quantity 5`, `DiscountPercent 8`, và URL mã QR được dựng với `207000`. Mua 3 đơn vị lượt đọc → `Amount 54000`, `AddOnLibraryStories 60`, `AiCredits 0`, `DiscountPercent 5`, `AddOnFundPercent` vẫn theo cài đặt quỹ đọc.
  - `CreateTransaction_NoQuantity_BuysOne`: `Quantity = null` → `Amount 45000`, `AiCredits 1`, `Quantity 1`, `DiscountPercent 0`.
  - `CreateTransaction_QuantityOutOfRange_Throws` với 0, −1, 21 → `BadRequestException` `Số lượng phải từ 1 đến 20.`, không tạo giao dịch.
  - `CreateTransaction_QuantityTwo_OnSingleUnitPlans_Throws` với Gói Đọc và gói bổ sung của Creator → `Số lượng phải từ 1 đến 1.`
  - `CreateTransaction_PlanRepricedLater_KeepsSnapshot`: đổi giá và bậc sau khi tạo → giao dịch không đổi.
  - `ListActivePlans_ReturnsQuantityRules`: truyện AI có `MaxQuantity 20` và ba bậc; Gói Đọc có `MaxQuantity 1` và danh sách rỗng.

- [ ] **Step 2: Viết test áp gói trong `SubscriptionServiceTests`**

  - `Apply_AddOn_FiveUnits_GrantsOneLotOfFive_AndReplayDoesNothing`: giao dịch chốt `AiCredits 5` → một lô `Total 5`, hạn `Now.AddDays(90)`; áp lần hai vẫn một lô.
  - `Apply_ReadAddOn_SixtyReads_AddsOneRow`: `AddOnLibraryStories 60` → một dòng `UserAddOn` với `LibraryStories 60`.

- [ ] **Step 3: Chạy, thấy fail.** Run: `dotnet test tests/StoryPlatform.UnitTests --filter "PaymentServiceTests|SubscriptionServiceTests"`. Hai test ở Step 2 có thể qua ngay vì chỉ khóa hành vi sẵn có.

- [ ] **Step 4: Sửa code.** Kiểm số lượng ngay sau bước kiểm đối tượng mua, trước khi kiểm giao dịch chờ. `Amount` và mã QR dùng cùng một tổng. Nhân số lượng cho `AiCredits`, `SubmitCredits` và các cột `AddOn...`.

- [ ] **Step 5: Thêm một test API** `PurchaseAddOn_WithQuantity_GrantsAllCredits` trong `SubscriptionPurchaseApiTests`: mua 3 truyện AI, webhook báo đúng số tiền → `/TokenQuota/me` tăng 3 lượt mua thêm; webhook gửi lại không tăng tiếp.

- [ ] **Step 6: Chạy kiểm tra.** Run: lệnh ở Step 3, và `dotnet test tests/StoryPlatform.IntegrationTests --filter SubscriptionPurchaseApiTests`. Expected: PASS.

---

### Task 3: Admin chỉnh số lượng tối đa và bậc giảm

**Việc này làm gì (nói dễ hiểu):** Admin tự đổi mức khuyến mãi mà không cần lập trình viên. Hệ thống chặn cấu hình vô lý, ví dụ mua 5 lại rẻ hơn mua 4.

**Cần thêm / còn thiếu:**
- Đã có: tạo và sửa gói, kiểm trên giá trị cuối cùng, nhật ký thay đổi.
- Cần thêm: hai trường mới và quy tắc kiểm ở mục 5.3 của spec.
- Còn thiếu / ngoài phạm vi: không cảnh báo bán dưới chi phí AI.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Payments/DTOs/PaymentDtos.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/Payments/Services/PaymentService.cs` (`CreatePlanAsync`, `UpdatePlanAsync`, `AuditState`)
- Test: `tests/StoryPlatform.UnitTests/Features/Payments/PaymentServiceTests.cs`

**Interfaces:**
- Consumes: `QuantityDiscountDto`, các hàm `PlanRules`.
- Produces: `CreateSubscriptionPlanRequestDto` và `UpdateSubscriptionPlanRequestDto` có `int? MaxQuantity`, `List<QuantityDiscountDto>? QuantityDiscounts`. Khi sửa: null là giữ nguyên, danh sách rỗng là xóa hết bậc. Khi tạo: null là `1` và không có bậc.

- [ ] **Step 1: Viết test**

`UpdatePlan_InvalidQuantityRules_ThrowsAndPlanUnchanged`, mỗi dòng một trường hợp, trên gói truyện AI 45.000 đ:

| Cấu hình gửi lên | Câu lỗi |
|---|---|
| `maxQuantity` 0 hoặc 101 | `Số lượng tối đa phải từ 1 đến 100.` |
| 6 bậc | `Gói chỉ có tối đa 5 bậc giảm giá.` |
| bậc có `minQuantity` 1, hoặc lớn hơn `maxQuantity` | `Số lượng của bậc giảm phải từ 2 đến số lượng tối đa.` |
| `discountPercent` 0 hoặc 51 | `Mức giảm phải từ 1% đến 50%.` |
| `3→8, 5→5`, hoặc hai bậc cùng số lượng | `Bậc sau phải có số lượng và mức giảm lớn hơn bậc trước.` |
| `5→50` (mua 5 rẻ hơn mua 4) | `Mức giảm này làm mua 5 rẻ hơn mua 4.` |
| giá 10.000.000 đ, tối đa 20 | `Tổng tiền một lần mua không được vượt quá 100.000.000đ.` |
| 6.000 lượt AI mỗi đơn vị, tối đa 20; hoặc 600 lượt đọc mỗi đơn vị, tối đa 20 | `Tổng số lượt một lần mua vượt giới hạn cho phép.` |

Thêm:

  - `QuantityRules_OnPlansThatCannotSellMany_Throw`: Gói Đọc, gói bổ sung của Creator, gói gộp lượt AI và lượt đọc, gói có hồ sơ bé, với `maxQuantity 2` → `Chỉ Gói bổ sung của phụ huynh bán một loại lượt (truyện AI hoặc lượt đọc) mới cho mua nhiều.`
  - `UpdatePlan_AddingSecondBenefit_WhileManyAllowed_Throws`: thêm hồ sơ bé vào gói đang có `MaxQuantity 20` mà không gửi `maxQuantity` → cùng câu lỗi trên; gửi kèm `maxQuantity 1` và danh sách rỗng thì thành công.
  - `UpdatePlan_QuantityFieldsNull_KeepsExisting`, `UpdatePlan_EmptyDiscounts_ClearsTiers`, `CreatePlan_ReadPackWithTiers_Succeeds`.
  - `UpdatePlan_AuditIncludesQuantityRules`: trạng thái trước và sau có `MaxQuantity`, `QuantityDiscounts`.

- [ ] **Step 2: Chạy, thấy fail.** Run: `dotnet test tests/StoryPlatform.UnitTests --filter PaymentServiceTests`

- [ ] **Step 3: Thêm `private static void EnsureQuantityRules(SubscriptionPlan plan)`** trong `PaymentService`, kiểm theo đúng thứ tự bảng trên. Khi sửa gói, kiểm trên một bản tạm mang giá trị cuối cùng trước khi ghi vào gói thật. Kiểm giá tăng dần bằng vòng lặp từ 1 đến `MaxQuantity`.

- [ ] **Step 4: Chạy kiểm tra.** Run: `dotnet build StoryPlatform.sln` và `dotnet test tests/StoryPlatform.UnitTests`. Expected: PASS toàn bộ.

---

### Task 4: Thẻ chọn số lượng trên trang gói

**Việc này làm gì (nói dễ hiểu):** Phụ huynh bấm mức gợi ý hoặc nút cộng trừ, thấy ngay tổng tiền và số tiền tiết kiệm.

**Cần thêm / còn thiếu:**
- Đã có: phần Gói bổ sung chỉ hiện khi đang có gói tháng; tên, hình, lý do khóa của từng gói.
- Cần thêm: thẻ mới, hàm tính tiền để hiển thị.
- Còn thiếu / ngoài phạm vi: hộp xác nhận và gửi số lượng làm ở Task 5.

**Files:**
- Create: `AI_Storytelling_Frontend/src/app/features/account/addOnPrice.ts` (tính tiền, mức gợi ý)
- Create: `AI_Storytelling_Frontend/src/app/features/account/AddOnCard.tsx` (thẻ một gói bổ sung)
- Create: `AI_Storytelling_Frontend/src/tests/unit/account/addOnPrice.test.ts`
- Modify: `src/app/features/account/ParentPlans.tsx`, `src/app/types/backendContracts.ts`, `src/app/styles/features/children/children.css`
- Test: `src/tests/unit/account/paymentSectionLibraryLimit.test.tsx`

**Interfaces:**
- Produces trong `backendContracts.ts`: `QuantityDiscount { minQuantity: number; discountPercent: number }`; `SubscriptionPlanDto` có `maxQuantity?: number`, `quantityDiscounts?: QuantityDiscount[]`; `PaymentTransactionDto` có `quantity?: number`, `discountPercent?: number`.
- Produces trong `addOnPrice.ts`:
  - `export type AddOnQuote = { quantity: number; total: number; full: number; percent: number }`
  - `export function quote(plan: SubscriptionPlanDto, quantity: number): AddOnQuote`
  - `export function suggestedQuantities(plan: SubscriptionPlanDto): number[]` — tối đa ba mức; ít hơn ba bậc thì thêm mức 1 ở đầu.
  - `export function withQuantity(plan: SubscriptionPlanDto, quantity: number): SubscriptionPlanDto` — bản sao có `priceVnd` là tổng tiền, `aiCredits` và các số trong `addOnBenefits` đã nhân; `quantity` 1 thì trả chính `plan`.
- Produces: `AddOnCard({ plan, reason, busy, label, onBuy }: { plan: SubscriptionPlanDto; reason: string | null; busy: boolean; label: string; onBuy: (plan: SubscriptionPlanDto, quantity: number) => void })`.
- Produces: `ParentPlans` prop `onBuy: (plan: SubscriptionPlanDto, quantity?: number) => void`.

- [ ] **Step 1: Viết `addOnPrice.test.ts`** với đúng các dòng `InlineData` của Task 1 (`percent`, `total`, `full = giá × số lượng`). Thêm: `suggestedQuantities` trả `[3, 5, 10]` cho truyện AI, `[1, 3, 5]` cho lượt đọc, `[1]` khi không có bậc; `withQuantity(lượt đọc, 3)` có `priceVnd 54000`, `addOnBenefits.libraryStories 60` và không sửa gói gốc.

- [ ] **Step 2: Viết test thẻ** trong `paymentSectionLibraryLimit.test.tsx`

  - Mặc định chọn 1 đơn vị: nút `Mua 1 truyện AI · 45.000 đ`, không có chữ `Tiết kiệm`.
  - Bấm ô `5 truyện` (ghi `Giảm 8%`): nút thành `Mua 5 truyện AI · 207.000 đ`, có giá gạch `225.000 đ` và `Tiết kiệm 18.000 đ`, ô đó có `aria-pressed` là true.
  - Cộng từ 5 lên 6: `Mua 6 truyện AI · 248.000 đ`, không ô gợi ý nào đang chọn.
  - Nút bớt khóa ở 1, nút thêm khóa ở 20. Lượt đọc cộng mỗi lần 20 lượt: `Mua 40 lượt đọc · 38.000 đ`.
  - Gói bị khóa: hiện lý do, không có ô gợi ý, nút cộng trừ hay nút mua.
  - Gói thiếu `maxQuantity`: thẻ như hiện tại với nút `Mua thêm`.
  - Dòng phụ là `Chọn đúng số lượt nhà mình cần. Mua nhiều được giảm giá.` khi có gói có bậc giảm; ngược lại các test câu cũ vẫn qua.

- [ ] **Step 3: Chạy, thấy fail.** Run (trong `AI_Storytelling_Frontend/src`): `npx vitest run tests/unit/account`

- [ ] **Step 4: Viết hai file mới và nối vào `ParentPlans`.** Thẻ giữ số lượng bằng `useState(1)`. Hạn dùng trên thẻ: `Dùng trong {n} ngày từ lúc thanh toán` khi có `aiCreditsValidDays`, còn lại `Dùng đến hết gói tháng hiện tại`. Tổng tiền có `aria-live="polite"`; nhãn nút: `Bớt truyện AI`, `Thêm truyện AI`, `Bớt lượt đọc`, `Thêm lượt đọc`. CSS thêm nhóm `.pa-*`: ba ô gợi ý một hàng, nút cộng trừ tối thiểu 44px.

- [ ] **Step 5: Chạy lại lệnh ở Step 3 và `npx eslint app/features/account tests/unit/account`.** Expected: PASS.

---

### Task 5: Hộp xác nhận, thanh toán và lịch sử

**Việc này làm gì (nói dễ hiểu):** Hộp xác nhận nói đúng số lượt và số tiền đã chọn, gửi đúng số lượng cho hệ thống, và báo nếu giá vừa đổi.

**Cần thêm / còn thiếu:**
- Đã có: hộp xác nhận mẫu D, màn mã QR, lịch sử giao dịch.
- Cần thêm: mang số lượng qua các màn, dòng giảm giá, câu báo giá đổi, `× n` trong lịch sử.
- Còn thiếu / ngoài phạm vi: không sửa số lượng trong hộp xác nhận; muốn đổi thì đóng hộp và chọn lại.

**Files:**
- Modify: `src/app/features/account/{PaymentSection,PlanConfirm}.tsx`, `src/app/services/paymentService.ts`
- Modify: `src/app/features/staff/{AdminSystem,AdminOverview}.tsx` (tên gói trong bảng giao dịch). `AdminParents.tsx` giữ nguyên vì API chi tiết phụ huynh dùng DTO riêng, không có số lượng.
- Test: `src/tests/unit/account/paymentSectionLibraryLimit.test.tsx`

**Interfaces:**
- Consumes: `quote`, `withQuantity` của Task 4.
- Produces: `paymentService.create(planId: number, quantity?: number)` — chỉ gửi `quantity` khi lớn hơn 1, để dùng được với Backend cũ.
- Produces: `PlanConfirm` thêm prop `discount?: { percent: number; saved: number }`; `plan` truyền vào là kết quả của `withQuantity`.
- Produces: `PayDialog` thêm prop `priceChanged: boolean`.

- [ ] **Step 1: Viết test**

  - Chọn 5 truyện AI rồi bấm mua: hộp có `Thêm 5 lượt tạo truyện AI` ở phần quyền lợi, giá `207.000 đ`, dòng `Đã giảm 8%, tiết kiệm 18.000 đ`, nút `Mua thêm · 207.000 đ`; chưa gọi `create`.
  - Bấm nút đó: `create` được gọi đúng một lần với `(4, 5)`. Mua 1 đơn vị: gọi với `(4, 1)` và body gửi đi không có `quantity`.
  - Nút gợi ý trong hộp gia hạn mở hộp gói truyện AI với 1 đơn vị, giá `45.000 đ`.
  - Backend trả `amount` 200.000 khi trang tính 207.000: màn mã QR có `Giá vừa thay đổi. Số tiền cần trả là 200.000 đ.`; bằng nhau thì không có. Mở lại giao dịch từ lịch sử thì không có.
  - Lịch sử: giao dịch `quantity 5` hiện `Thêm truyện AI × 5`; `quantity` 1 hoặc thiếu thì chỉ có tên.
  - Test cũ được đổi: mọi chỗ mong `create` chỉ nhận mã gói, ví dụ `(4)`, thành thêm số lượng 1, ví dụ `(4, 1)`. Không đổi kỳ vọng nào khác trong các test đó.

- [ ] **Step 2: Chạy, thấy fail.** Run: `npx vitest run tests/unit/account`

- [ ] **Step 3: Sửa code.** `confirming` trong `PaymentSection` đổi thành `{ plan, quantity } | null`, trong đó `plan` là gói gốc; tính `withQuantity` lúc vẽ. `tx` giữ kèm cờ giá đổi, chốt lúc tạo giao dịch. Ghi chú sau thanh toán và cách giữ phím Tab không đổi.

- [ ] **Step 4: Chạy `npx vitest run tests/unit/account tests/unit/staff` và eslint các file đã sửa.** Expected: PASS.

---

### Task 6: Form của Admin

**Việc này làm gì (nói dễ hiểu):** Trang quản lý gói có chỗ nhập số lượng tối đa và các mức giảm, xem trước tổng tiền từng mức.

**Cần thêm / còn thiếu:**
- Đã có: form tạo và sửa gói, `planDraft` chỉ gửi phần đã đổi.
- Cần thêm: phần nhập bậc giảm, kiểm lỗi giống Backend.
- Còn thiếu / ngoài phạm vi: không có lịch khuyến mãi theo ngày.

**Files:**
- Create: `AI_Storytelling_Frontend/src/app/features/staff/plan-settings/QuantityDiscountSection.tsx`
- Create: `AI_Storytelling_Frontend/src/tests/unit/staff/adminPlanQuantity.test.ts`
- Modify: `src/app/features/staff/{planBenefits.ts,AdminSystem.tsx,CreatePlanDialog.tsx}`
- Modify: `src/app/types/{backendContracts,planSettings}.ts` (hai trường mới, tùy chọn, ở gói Admin và hai body tạo, sửa)

**Interfaces:**
- Consumes: `QuantityDiscount`, `quote` của Task 4.
- Produces trong `planBenefits.ts`:
  - `export function canSellMany(aiCredits: number, a: AddOnBenefits): boolean` — đúng một trong hai: chỉ lượt AI, hoặc chỉ lượt đọc.
  - `export function quantityError(input: { priceVnd: number; aiCredits: number; addOn: AddOnBenefits; maxQuantity: number; discounts: QuantityDiscount[] }): string | null` — cùng câu lỗi và thứ tự với bảng ở Task 3.
  - `PlanForm` thêm `maxQuantity: number`, `discounts: QuantityDiscount[]`.
- Produces: `QuantityDiscountSection({ priceVnd, maxQuantity, discounts, onChange, error })`, với `onChange: (next: { maxQuantity: number; discounts: QuantityDiscount[] }) => void`.

- [ ] **Step 1: Viết test**

  - `quantityError`: mỗi dòng của bảng Task 3 trả đúng câu; cấu hình mặc định của hai gói trả null.
  - `canSellMany`: chỉ AI là true, chỉ lượt đọc là true, gộp hai loại hoặc có hồ sơ bé là false.
  - `planDraft`: không đổi gì thì không gửi hai trường mới; đổi một bậc thì gửi cả `maxQuantity` và `quantityDiscounts`; thêm hồ sơ bé vào gói đang có bậc thì gửi `maxQuantity: 1`, `quantityDiscounts: []`.

- [ ] **Step 2: Chạy, thấy fail.** Run: `npx vitest run tests/unit/staff/adminPlanQuantity.test.ts`

- [ ] **Step 3: Viết phần nhập và nối vào hai form.** Nhãn: `Số lượng tối đa mỗi lần mua`, `Mua từ`, `Giảm (%)`, nút `Thêm bậc giảm`, nút xóa có nhãn `Xóa bậc giảm {n}`. Bảng xem trước ghi số lượng, tổng tiền, giá mỗi đơn vị. Ẩn cả phần khi `canSellMany` là false hoặc gói không phải Gói bổ sung của phụ huynh.

- [ ] **Step 4: Chạy `npx vitest run tests/unit/staff` và eslint các file đã sửa.** Expected: PASS.

---

### Task 7: Tài liệu và kiểm tra cuối (Claude làm)

**Việc này làm gì (nói dễ hiểu):** Cập nhật tài liệu cho khớp giá mới và chạy thử cả luồng mua trước khi giao.

**Cần thêm / còn thiếu:**
- Đã có: hướng dẫn API gói phụ huynh, tài liệu thiết kế gói.
- Cần thêm: trường mới, lỗi mới, giá và mức giảm, phần còn lại sau chi phí.
- Còn thiếu / ngoài phạm vi: không deploy, không trả tiền thật.

**Files:**
- Modify: `AI_Storytelling_Backend/docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`
- Modify: `SEP490/docs/report5/package_design.md` (mục 4, 6.2, 6.4)

- [ ] **Step 1: Cập nhật hai tài liệu** theo mục 4–6 của spec.
- [ ] **Step 2: Review diff từng repo với spec**, kiểm `git status` không có file ngoài mục `Files`.
- [ ] **Step 3: Chạy toàn bộ.** Backend: `dotnet build StoryPlatform.sln`, `dotnet test tests/StoryPlatform.UnitTests`, test tích hợp nhóm Payments. Frontend: `npx vitest run`, `npm run lint`, `npm run build`, rồi `npm run typecheck:strict` (chạy riêng sau build; chỉ chấp nhận 6 lỗi cũ trong 4 file test không thuộc thay đổi này).
- [ ] **Step 4: Chạy thử trên bản sao cơ sở dữ liệu local**: mua 5 truyện AI bằng tài khoản demo, thấy mã QR 207.000 đ, xác nhận giao dịch bằng Admin, thấy tăng 5 lượt; đổi bậc giảm bằng Admin và thấy thẻ đổi theo.
- [ ] **Step 5: Xem giao diện** ở máy tính, 768px, 375px, nền sáng và tối; thử bằng bàn phím.
- [ ] **Step 6: Báo cáo** theo mẫu Created / Modified / Deleted / Tests / Notes, ghi rõ phần chưa kiểm được.
