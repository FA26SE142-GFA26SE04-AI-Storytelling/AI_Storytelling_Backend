# Lượt truyện AI mua thêm dùng 90 ngày Implementation Plan

> **For agentic workers:** Trong dự án này Codex triển khai từng task theo mẫu ở `SEP490/CLAUDE.md`, Claude review và tự chạy test sau mỗi task. Các bước dùng ô tích (`- [ ]`) để theo dõi.

**Goal:** Lượt truyện AI phụ huynh mua thêm dùng được 90 ngày từ lúc thanh toán, và khi hết lượt AI thì trang gói nói rõ cách có lượt ngay.

**Architecture:** Số ngày nằm ở một hàm trong `PlanRules`, dùng chung cho danh sách gói và bước cấp lượt. Backend trả thêm hai trường tùy chọn; Frontend dựa vào đó để chọn câu chữ và giữ câu cũ khi thiếu trường. Không có migration.

**Tech Stack:** .NET, xUnit, Moq; Next.js, React, TypeScript, Vitest.

**Spec:** `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-25-ai-addon-validity-design.md`

## Global Constraints

- Thứ tự: Task 1 → 2 → 3 → 4 → 5. Deploy Backend trước, Frontend sau.
- Mỗi repo một nhánh mới từ `origin/main`, tạo sau khi người dùng đồng ý. Tên đề xuất ở cả hai repo: `feat/ai-addon-validity`.
- Task 1–4 do Codex code. Task 5 do Claude làm.
- Không commit, push, mở PR hay tạo worktree. Plan này không có bước commit.
- Không thêm migration, không đổi giá, điều kiện mua, luật gia hạn hay cách trừ lượt.
- Hạn của lượt đọc, hồ sơ bé, trợ lý viết mua thêm và mọi gói bổ sung của Creator giữ nguyên.
- DTO chỉ thêm trường. Câu tiếng Việt trong plan phải chép đúng từng chữ.
- Test cũ chỉ được đổi kỳ vọng khi có tên trong task. Test khác hỏng thì dừng và báo.
- Không đọc, in hoặc chép `appsettings.*.json`, `.env`, connection string.
- Không tạo file ngoài mục `Files`.

## Review Focus

1. Tiền về trễ, giao dịch được xác nhận vài ngày sau khi trả → 90 ngày tính từ `PaidAt`, không phải từ lúc xác nhận (Task 1).
2. Webhook gửi lại → vẫn một lô, hạn không đổi (Task 1).
3. Gói tháng đã hết nhưng lượt mua thêm còn hạn → vẫn tạo truyện được và vẫn thấy ngày hết hạn (Task 2, 4).
4. Frontend mới gặp Backend cũ, thiếu hai trường mới → giữ câu cũ, không hiện `undefined` hay `—` (Task 3, 4).
5. Gói tháng còn dưới 15 phút nên gói bổ sung bị khóa → không gợi ý mua thứ không mua được (Task 3).

---

### Task 1: Cấp lượt 90 ngày và không rút ngắn khi nâng cấp

**Việc này làm gì (nói dễ hiểu):** Phụ huynh mua thêm truyện AI thì có 90 ngày để dùng, không mất lượt khi gói tháng kết thúc. Nếu sau đó nâng cấp gói, lượt đã mua không bị ngắn hạn đi.

**Cần thêm / còn thiếu:**
- Đã có: `GrantAsync` cấp lô lượt có ngày hết hạn; đoạn dời hạn lô mua thêm khi nâng cấp.
- Cần thêm: quy tắc 90 ngày cho lượt AI của phụ huynh; khi nâng cấp thì giữ ngày muộn hơn.
- Còn thiếu / ngoài phạm vi: lượt đã mua trước khi deploy giữ hạn cũ; Creator không đổi.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Payments/PlanRules.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/Payments/Services/SubscriptionService.cs` (nhánh `PlanType.AddOn` của `ApplyPaidTransactionAsync`; vòng lặp `addOnLots` của `ApplyMonthlyPlanAsync`)
- Test: `tests/StoryPlatform.UnitTests/Features/Payments/SubscriptionServiceTests.cs`
- Test: `tests/StoryPlatform.IntegrationTests/Api/SubscriptionPurchaseApiTests.cs`

**Interfaces:**
- Produces: `public const int PlanRules.ParentAiAddOnValidDays = 90;`
- Produces: `public static int? PlanRules.AiCreditsValidDays(SubscriptionPlan plan, int aiCredits)` — trả `90` khi `PlanType == AddOn`, `Audience == User` và `aiCredits > 0`; còn lại `null`.

- [ ] **Step 1: Sửa kỳ vọng của ba test cũ khóa luật cũ**

  - `Apply_AddOn_WithActivePlan_GrantsLotExpiringAtCycleEnd` → đổi tên `Apply_AddOn_WithActivePlan_GrantsAiLotValid90Days`; hạn mong đợi `(DateTime?)Now.AddDays(90)`. Các dòng kiểm khác giữ nguyên.
  - `Apply_AddOn_NoActivePlan_GrantsLotValidOneMonthFromPaidAt` → đổi tên `Apply_AddOn_NoActivePlan_GrantsAiLotValid90DaysFromPaidAt`; hạn mong đợi `(DateTime?)Now.AddDays(90)`.
  - `SubscriptionPurchaseApiTests`, đoạn so danh sách `[Cycle, AddOn]`: lấy giao dịch gói bổ sung đã Paid của `parent.Id` từ `db`, hạn lô `AddOn` mong đợi là `PaidAt!.Value.AddDays(90)`. Lô `Cycle` giữ nguyên.

- [ ] **Step 2: Viết test mới trong `SubscriptionServiceTests`**

```csharp
[Fact]
public async Task Apply_AddOn_PaidEarlier_CountsFromPaidAt_AndReplayKeepsOneLot()
{
    SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, Now.AddDays(-5), Now.AddDays(25));
    var transaction = PaidTransaction(AddOnPlanId, paidAt: Now.AddDays(-3));

    await _sut.ApplyPaidTransactionAsync(transaction, Plan(AddOnPlanId), Now);
    await _sut.ApplyPaidTransactionAsync(transaction, Plan(AddOnPlanId), Now.AddDays(1));

    Assert.Equal((DateTime?)Now.AddDays(87), Assert.Single(Lots).ExpiresAt);
}

[Fact]
public async Task Apply_AddOn_Mixed_OnlyAiCreditsLast90Days()
{
    var cycleEnd = Now.AddDays(25);
    SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, Now.AddDays(-5), cycleEnd);
    var transaction = PaidAddOn(libraryStories: 20);

    await _sut.ApplyPaidTransactionAsync(transaction, Plan(AddOnPlanId), Now);

    Assert.Equal((DateTime?)Now.AddDays(90), Assert.Single(Lots).ExpiresAt);
    Assert.Equal(cycleEnd, Assert.Single(AddOns).ExpiresAt);
}

[Fact]
public async Task Apply_CreatorAiAddOn_StillExpiresWithTheCycle()
{
    SeedMonthlyLineup();
    var cycleEnd = Now.AddDays(20);
    SeedSubscription(CreatorMonthlyPlanId, SubscriptionStatus.Active, Now.AddDays(-10), cycleEnd);
    _store.Seed(new SubscriptionPlan { Id = 90, Name = "Thêm lượt AI", PlanType = PlanType.AddOn, Audience = PlanAudience.Creator, PriceVnd = 39000, AiCredits = 1 });

    await _sut.ApplyPaidTransactionAsync(PaidTransaction(90), Plan(90), Now);

    Assert.Equal((DateTime?)cycleEnd, Assert.Single(Lots).ExpiresAt);
}

[Fact]
public async Task Apply_Upgrade_DoesNotShortenLongerAddOnLot()
{
    SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, Now.AddDays(-20), Now.AddDays(10));
    var lot = SeedLot(CreditSource.AddOn, 1, Now.AddDays(80));

    await _sut.ApplyPaidTransactionAsync(PaidTransaction(CreativePlanId), Plan(CreativePlanId), Now);

    Assert.Equal((1, (DateTime?)Now.AddDays(80)), (lot.Remaining, lot.ExpiresAt));
}
```

  `PaidAddOn` là hàm có sẵn trong file; các tham số không truyền dùng mặc định của hàm.

- [ ] **Step 3: Chạy và xác nhận fail đúng chỗ**

  Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~SubscriptionServiceTests"`
  Expected: hai test đã sửa kỳ vọng, `PaidEarlier`, `Mixed`, `DoesNotShorten` FAIL vì sai ngày hết hạn. `CreatorAiAddOn` PASS sẵn (khóa hành vi không đổi).

- [ ] **Step 4: Thêm hằng và hàm vào `PlanRules`** theo mục Interfaces, có chú thích tiếng Việt nêu lý do dùng chung.

- [ ] **Step 5: Sửa nhánh `PlanType.AddOn`**

  Chỉ lô `CreditType.AI` đổi hạn: `PlanRules.AiCreditsValidDays(plan, CreditsFor(transaction, plan))` có giá trị thì hạn là `paidAt.AddDays(giá trị)`, ngược lại là `addOnExpiresAt`. Lô `Submit` và `AddUserAddOnAsync` tiếp tục dùng `addOnExpiresAt`. Sửa chú thích đầu nhánh cho đúng.

- [ ] **Step 6: Sửa vòng lặp `addOnLots` khi nâng cấp**

  Lô có `ExpiresAt >= started.EndAt` thì bỏ qua, không cập nhật. Lô khác dời đến `started.EndAt` như hiện nay. Vòng lặp `liveAddOns` không đổi.

- [ ] **Step 7: Chạy lại**

  Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Features.Payments"`
  Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~SubscriptionPurchaseApiTests"`
  Expected: tất cả PASS, gồm `Apply_Creative_WhileReadingActive_UpgradesImmediately` và `Apply_CreatorUpgrade_KeepsOldCycleLot_AndMovesAddOnSubmitLot` không sửa.

---

### Task 2: Trả hạn của lượt mua thêm qua API

**Việc này làm gì (nói dễ hiểu):** Cho web biết lượt AI mua thêm dùng được bao nhiêu ngày và lượt đang có hết hạn khi nào. Đồng thời sửa câu báo hết lượt để không khuyên người đang dùng Gói Sáng tạo nâng lên chính gói đó.

**Cần thêm / còn thiếu:**
- Đã có: `GET /Payment/plans` với `addOnExpiresAt`; `GET /TokenQuota/me` với `addOnCredits`.
- Cần thêm: `aiCreditsValidDays`, `addOnCreditsExpiresAt`; câu báo hết lượt mới.
- Còn thiếu / ngoài phạm vi: API của Creator không đổi.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Payments/DTOs/PaymentDtos.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/Payments/Services/PaymentService.cs` (`ListActivePlansAsync`)
- Modify: `src/Core/StoryPlatform.Application/Features/TokenQuota/DTOs/TokenQuotaDtos.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/TokenQuota/Services/TokenQuotaService.cs` (`OutOfCreditsMessage`, `BuildCreditsAsync`)
- Test: `tests/StoryPlatform.UnitTests/Features/Payments/PaymentServiceTests.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/TokenQuota/TokenQuotaServiceTests.cs`

**Interfaces:**
- Consumes: `PlanRules.AiCreditsValidDays(SubscriptionPlan plan, int aiCredits)` từ Task 1.
- Produces: `SubscriptionPlanDto.AiCreditsValidDays` (`int?`, JSON `aiCreditsValidDays`).
- Produces: `MyQuotaDto.AddOnCreditsExpiresAt` (`DateTime?`, JSON `addOnCreditsExpiresAt`).

- [ ] **Step 1: Viết test**

```csharp
// PaymentServiceTests
[Fact]
public async Task ListActivePlans_AiCreditsValidDays_OnlyForParentAiAddOn()
{
    SeedMonthlyLineup();
    _store.Seed(new SubscriptionPlan { Id = 25, Name = "Thêm lượt đọc", PlanType = PlanType.AddOn, PriceVnd = 19000, AddOnLibraryStories = 20 });
    _store.Seed(new SubscriptionPlan { Id = 26, Name = "Thêm lượt AI", PlanType = PlanType.AddOn, Audience = PlanAudience.Creator, PriceVnd = 39000, AiCredits = 1 });

    // Chưa có gói tháng: gói bổ sung đang bị khóa nhưng vẫn phải trả số ngày.
    var parent = await _sut.ListActivePlansAsync(ParentId);
    Assert.False(parent.Single(plan => plan.Id == AddOnPlanId).IsPurchasable);
    Assert.Equal([AddOnPlanId], parent.Where(plan => plan.AiCreditsValidDays != null).Select(plan => plan.Id));
    Assert.Equal(90, parent.Single(plan => plan.Id == AddOnPlanId).AiCreditsValidDays);

    Assert.All(await _sut.ListActivePlansAsync(CreatorId), plan => Assert.Null(plan.AiCreditsValidDays));
}

// TokenQuotaServiceTests
[Fact]
public async Task GetMyQuotaAsync_AddOnCreditsExpiresAt_IsEarliestUsableAddOnLot_EvenWithoutPlan()
{
    var now = DateTime.UtcNow;
    SeedLot(CreditSource.AddOn, remaining: 1, expiresAt: now.AddDays(60));
    SeedLot(CreditSource.AddOn, remaining: 1, expiresAt: now.AddDays(30));
    SeedLot(CreditSource.AddOn, remaining: 0, expiresAt: now.AddDays(5));
    SeedLot(CreditSource.AddOn, remaining: 1, expiresAt: now.AddDays(-1));
    SeedLot(CreditSource.Cycle, remaining: 1, expiresAt: now.AddDays(2));

    var result = await _sut.GetMyQuotaAsync(OwnerId);

    Assert.Null(result.Plan);
    Assert.Equal((2, (DateTime?)now.AddDays(30)), (result.AddOnCredits, result.AddOnCreditsExpiresAt));
}

[Fact]
public async Task EnsureWithinQuotaAsync_PlanEnded_AddOnLotStillUsable()
{
    var now = DateTime.UtcNow;
    SeedChild();
    SeedLot(CreditSource.Trial, remaining: 0);
    SeedLot(CreditSource.AddOn, remaining: 1, expiresAt: now.AddDays(40));
    SeedSubscription(PlanType.Creative, "Gói Sáng tạo", SubscriptionStatus.Expired, now.AddDays(-50), now.AddDays(-20));

    await _sut.EnsureWithinQuotaAsync(ChildId);
}
```

  Trong `GetMyQuotaAsync_FreeAccount_PlanIsNull` thêm `Assert.Null(result.AddOnCreditsExpiresAt);`. Trong `EnsureWithinQuotaAsync_OnlyExpiredLots_ThrowsConflict`, dòng `Assert.Contains("Gói bổ sung", exception.Message)` khóa câu cũ; thay bằng `Assert.Equal` với đúng câu:

  `Bạn đã hết lượt tạo truyện AI. Hãy mua thêm lượt hoặc chọn gói có truyện AI.`

- [ ] **Step 2: Chạy và xác nhận fail**

  Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~PaymentServiceTests|FullyQualifiedName~TokenQuotaServiceTests"`
  Expected: lỗi biên dịch vì thiếu hai thuộc tính.

- [ ] **Step 3: Thêm hai trường DTO** và sửa chú thích `AddOnExpiresAt` thành: ngày các phần mua thêm hết hạn cùng chu kỳ; lượt AI của phụ huynh theo `AiCreditsValidDays`.

- [ ] **Step 4: Điền giá trị**

  - `ListActivePlansAsync`: `AiCreditsValidDays = PlanRules.AiCreditsValidDays(plan, plan.AiCredits)`, không phụ thuộc `locked`.
  - `BuildCreditsAsync`: `ExpiresAt` nhỏ nhất trong `lots` có `Source == AddOn`. `lots` đã lọc lô hết hạn và hết lượt. Ghi rõ `DateTimeKind.Utc` như các chỗ khác trong service.
  - `OutOfCreditsMessage`: câu ở Step 1. Câu của Creator không đổi.

- [ ] **Step 5: Chạy lại và build**

  Run: `dotnet build`, rồi `dotnet test tests/StoryPlatform.UnitTests`
  Expected: build không lỗi, tất cả PASS.

---

### Task 3: Câu xác nhận khi gia hạn và khi mua thêm

**Việc này làm gì (nói dễ hiểu):** Trước khi trả tiền gia hạn, phụ huynh hết lượt AI biết rằng lượt mới chưa dùng được ngay, và biết mua gì để dùng ngay. Hộp mua thêm ghi đúng hạn 90 ngày. Câu báo sai khi gia hạn Gói Sáng tạo lúc hết lượt đọc cũng được sửa.

**Cần thêm / còn thiếu:**
- Đã có: hàm `action()` dựng câu xác nhận; `addOnConfirm()` cho gói bổ sung.
- Cần thêm: câu báo lượt AI, gợi ý gói bổ sung rẻ nhất đang mua được, câu hạn 90 ngày.
- Còn thiếu / ngoài phạm vi: không thêm nút mua ngay trong hộp gia hạn; không đổi trang Creator.

**Files** (tính từ `AI_Storytelling_Frontend/src/`):
- Modify: `app/types/backendContracts.ts`
- Modify: `app/features/account/PaymentSection.tsx`
- Modify: `app/features/account/addOnText.ts` (chỉ `addOnConfirm`)
- Test: `tests/unit/account/paymentSectionLibraryLimit.test.tsx`
- Test: `tests/unit/account/paymentSectionAddOn.test.ts`

**Interfaces:**
- Consumes: JSON `aiCreditsValidDays`, `addOnCreditsExpiresAt` từ Task 2.
- Produces: `SubscriptionPlanDto['aiCreditsValidDays']?: number | null`; `MyQuotaDto['addOnCreditsExpiresAt']?: string | null`.

- [ ] **Step 1: Viết test cho `addOnConfirm`** trong `paymentSectionAddOn.test.ts`

```ts
it('lượt AI có hạn riêng thì ghi số ngày, không ghi hạn của gói', () => {
  expect(addOnConfirm({ ...base, aiCreditsValidDays: 90, addOnExpiresAt: '2027-01-05T00:00:00Z' }, null))
    .toBe('Mua Gói bổ sung (29.000 đ): thêm 2 lượt tạo truyện AI, dùng trong 90 ngày từ lúc thanh toán.');
});
it('gói gộp thì tách hạn của lượt AI và phần còn lại', () => {
  expect(addOnConfirm({ ...withProfile, aiCreditsValidDays: 90 }, null))
    .toBe('Mua Gói bổ sung (29.000 đ): thêm 1 hồ sơ trẻ, 2 lượt tạo truyện AI. Lượt truyện AI dùng trong 90 ngày từ lúc thanh toán; phần còn lại hết hạn cùng gói ngày 05/01/2027.');
});
```

  Các test cũ trong file không có `aiCreditsValidDays` nên phải pass nguyên trạng.

- [ ] **Step 2: Viết test gia hạn** trong `describe('PaymentSection monthly plans and add-ons')`

  Mở rộng `confirmOf` nhận thêm tham số cuối `others: SubscriptionPlanDto[] = []` và trả `plans` là `[plan, ...others]`. Dùng `creativePlan` (100.000 đ, 30 lượt) với `changeType: 'Renew'`; `D` là `new Date('2026-12-15T12:00:00Z').toLocaleDateString('vi-VN')`.

  | Tên test | Quota | `others` | Câu mong đợi |
  |---|---|---|---|
  | hết lượt AI thì gợi ý gói bổ sung rẻ nhất | `using('Creative', 'Gói Sáng tạo', { weeklyNewLibraryStories: null })`, `totalRemaining: 0` | `aiAddOn` và một bản `id: 14, name: 'Thêm 3 truyện AI', priceVnd: 99000` | bằng đúng `Gia hạn Gói Sáng tạo (100.000 đ): chu kỳ mới bắt đầu sau ngày ${D}, lượt hiện tại giữ nguyên. Bạn đã hết lượt truyện AI: 30 lượt của lần mua này dùng được khi chu kỳ mới bắt đầu. Cần tạo truyện ngay thì chọn Huỷ rồi mua Thêm truyện AI (39.000 đ).` |
  | gói bổ sung bị khóa thì không gợi ý | như trên | `{ ...aiAddOn, isPurchasable: false }` | có `Bạn đã hết lượt truyện AI`, không có `Cần tạo truyện ngay` |
  | còn lượt AI thì không nhắc | `totalRemaining: 1` | `aiAddOn` | không có `Bạn đã hết lượt truyện AI` |
  | Gói Đọc không nhắc lượt AI | gia hạn `readingPlan`, `using('Reading', 'Gói Đọc')`, `totalRemaining: 0` | `aiAddOn` | không có `Bạn đã hết lượt truyện AI` |
  | nâng cấp không nhắc | `creativePlan`, `changeType: 'Upgrade'`, `using('Reading', 'Gói Đọc')`, `totalRemaining: 0`, nút `Nâng cấp` | `aiAddOn` | không có `Bạn đã hết lượt truyện AI` |
  | Gói Sáng tạo hết lượt đọc | `using('Creative', 'Gói Sáng tạo', {}, 24)` | không | có `bạn đã dùng hết lượt đọc thư viện, nên chu kỳ mới bắt đầu khi bé mở truyện thư viện tiếp theo.` và không có `ngay khi thanh toán xong` |

- [ ] **Step 3: Chạy và xác nhận fail**

  Run (trong `AI_Storytelling_Frontend/src`): `npx vitest run tests/unit/account`
  Expected: hai test `addOnConfirm` mới, hai test đầu bảng và test cuối bảng FAIL; các test còn lại PASS.

- [ ] **Step 4: Thêm hai trường** vào `backendContracts.ts`; sửa chú thích `addOnExpiresAt` giống Task 2.

- [ ] **Step 5: Sửa `addOnConfirm`**

  Có `aiCreditsValidDays` và `aiCredits > 0` thì dùng hai mẫu câu ở Step 1. Gói gộp mà không có ngày nào (`addOnExpiresAt` và `currentEndAt` đều trống) thì kết thúc bằng `phần còn lại hết hạn cùng gói.` Không sửa `addOnBenefitLines` vì chỉ trang Creator dùng.

- [ ] **Step 6: Sửa `action()` trong `PaymentSection.tsx`**

  - `CurrentPlan` thêm `totalRemaining` tùy chọn. Tài khoản Creator không truyền trường này nên không bao giờ có câu mới.
  - Chữ ký mới: `action(plan, quota, quotaHidden = false, aiAddOn?: SubscriptionPlanDto)`. `actionOf` của phụ huynh truyền gói `AddOn` có `aiCredits > 0`, `isPurchasable`, giá thấp nhất.
  - Nối câu lượt AI vào sau câu thời điểm ở cả `Renew` và `Switch`, khi `totalRemaining` là số `<= 0` và `plan.aiCredits > 0`.
  - `Renew` lúc `startsImmediately`: `planType === 'Reading'` giữ câu hiện tại; loại khác dùng câu ở dòng cuối bảng Step 2.

- [ ] **Step 7: Chạy lại**

  Run: `npx vitest run tests/unit/account` và `npm run typecheck:strict`
  Expected: PASS, không lỗi kiểu. `paymentSectionCreator.test.tsx` không sửa.

---

### Task 4: Hiện hạn lượt mua thêm trên trang gói và màn tạo truyện

**Việc này làm gì (nói dễ hiểu):** Phụ huynh nhìn dải "Gói đang dùng" là biết lượt đã mua thêm dùng đến ngày nào, và nhìn thẻ gói bổ sung là biết lượt AI dùng được 90 ngày. Ở màn tạo truyện, khi hết lượt thì được chỉ đúng chỗ mua thêm.

**Cần thêm / còn thiếu:**
- Đã có: nút "Mua thêm" cạnh chữ "Hết lượt", cuộn tới phần Gói bổ sung.
- Cần thêm: dòng hạn trên dải gói, trên thẻ gói bổ sung, câu giới thiệu phần Gói bổ sung; câu và nút mới ở màn tạo truyện.
- Còn thiếu / ngoài phạm vi: không liệt kê từng lô lượt, chỉ hiện hạn sớm nhất.

**Files** (tính từ `AI_Storytelling_Frontend/src/`):
- Modify: `app/features/account/ParentPlans.tsx`
- Modify: `app/features/studio/BriefForm.tsx` (thông báo `outOfQuota`, khoảng dòng 493)
- Modify, chỉ khi dòng nhỏ mới hiển thị sai: `app/styles/features/children/children.css` (khối `.pp-addon`)
- Test: `tests/unit/account/paymentSectionLibraryLimit.test.tsx`

**Interfaces:**
- Consumes: `aiCreditsValidDays`, `addOnCreditsExpiresAt` từ Task 3.

- [ ] **Step 1: Viết test**, dùng `show`, `credit`, `addOnCards` có sẵn. `E = '2027-03-25T05:00:00Z'`.

  | Tên test | Dữ liệu | Mong đợi |
  |---|---|---|
  | một lượt mua thêm | `using('Creative', 'Gói Sáng tạo')`, `addOnCredits: 1`, `addOnCreditsExpiresAt: E` | cột Truyện AI có `Trong đó 1 lượt mua thêm, dùng đến 25/03/2027` |
  | nhiều lượt mua thêm | như trên, `addOnCredits: 3` | có `Trong đó 3 lượt mua thêm, sớm nhất hết hạn 25/03/2027` |
  | kèm lượt không hết hạn | `addOnCredits: 1`, `trialCredits: 1` | có `Trong đó 1 lượt mua thêm, dùng đến 25/03/2027 · 1 lượt không hết hạn` |
  | gói tháng đã hết | `baseQuota`, `addOnCredits: 1`, `addOnCreditsExpiresAt: E` | có `Trong đó 1 lượt mua thêm, dùng đến 25/03/2027` |
  | Backend cũ | `addOnCredits: 1`, không có `addOnCreditsExpiresAt` | không có `mua thêm,` và không có `—` |
  | thẻ gói AI ghi hạn | `[readsAddOn, { ...aiAddOn, aiCreditsValidDays: 90 }]` | thẻ AI có `Lượt AI dùng trong 90 ngày`, thẻ lượt đọc không có; trang có `Mua lẻ khi thiếu lượt. Lượt đọc dùng đến hết gói tháng hiện tại; lượt truyện AI có hạn riêng.` |

  Test cũ kiểm `Trong đó 3 lượt không hết hạn` và `Mua lẻ khi thiếu lượt. Dùng đến hết gói tháng hiện tại.` phải pass nguyên trạng.

- [ ] **Step 2: Chạy và xác nhận fail**

  Run: `npx vitest run tests/unit/account/paymentSectionLibraryLimit.test.tsx`
  Expected: các test mới FAIL, trừ test "Backend cũ".

- [ ] **Step 3: Sửa `ParentPlans.tsx`** theo bảng trên. Ngày dùng `formatVnDate`. Dòng hạn trên thẻ là `<small>` ngay dưới giá. Tài khoản chưa có gói tháng vẫn thấy câu `NEEDS_PLAN` dưới tiêu đề như cũ.

- [ ] **Step 4: Sửa `BriefForm.tsx`**

  - Câu: `Bạn đã hết lượt tạo truyện AI. Hãy mua thêm lượt hoặc chọn gói có truyện AI.`
  - Chữ trên nút: `Mua thêm lượt`; `href` giữ `/app/account-payment`.
  - `submitReason` không đổi.

- [ ] **Step 5: Chạy toàn bộ kiểm tra Frontend**

  Run: `npm test`, `npm run typecheck:strict`, `npm run lint`, `npm run build`
  Expected: tất cả đạt. Lỗi lint có sẵn từ trước, không nằm trong file của task thì ghi lại, không sửa.

- [ ] **Step 6 (Claude): Xem trên trình duyệt**

  Chạy bản local, mở `/app/account-payment` ở rộng 1280px và 375px với tài khoản seed: dòng hạn không tràn, thẻ gói bổ sung không lệch, hộp xác nhận gia hạn đọc hết được trên điện thoại. Không thanh toán thật.

---

### Task 5: Tài liệu và kiểm tra cuối (Claude làm)

**Việc này làm gì (nói dễ hiểu):** Ghi luật mới vào tài liệu để báo cáo và người tích hợp API không dùng luật cũ, rồi kiểm lại toàn bộ thay đổi trước khi bàn giao.

**Cần thêm / còn thiếu:**
- Đã có: `PARENT_PLANS_PAYMENT_API_GUIDE.md`, `package_design.md`.
- Cần thêm: hạn 90 ngày, hai trường API mới, luật nâng cấp giữ ngày muộn hơn.
- Còn thiếu / ngoài phạm vi: không cập nhật ảnh hay sơ đồ.

**Files:**
- Modify: `AI_Storytelling_Backend/docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`
- Modify: `docs/report5/package_design.md`
- Modify: `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-25-ai-addon-validity-design.md` (trạng thái)

- [ ] **Step 1: Sửa hướng dẫn API**: dòng gói Id 4, dòng `addOnExpiresAt`, thêm `aiCreditsValidDays`; ví dụ `GET /TokenQuota/me` thêm `addOnCreditsExpiresAt`; đoạn mô tả nâng cấp. Ghi rõ gói Creator không đổi.
- [ ] **Step 2: Sửa `package_design.md`**: mục 3 "Hết lượt AI" và "Nâng cấp giữa kỳ"; dòng "Thêm truyện AI" ở mục 4; ghi chú biên lợi nhuận theo mục 11 của spec.
- [ ] **Step 3: Tìm chỗ còn sót**: tìm `hết hạn cùng chu kỳ` và `nâng lên Gói Sáng tạo` trong tài liệu và code; chỗ nào nói về lượt AI mua thêm của phụ huynh thì sửa, code thì gửi lại Codex.
- [ ] **Step 4: Kiểm tra cuối ở cả hai repo**: `git status`, `git diff`; chỉ có file trong plan. Backend `dotnet build` và `dotnet test tests/StoryPlatform.UnitTests`; Frontend `npm test` và `npm run build`.
- [ ] **Step 5: Báo cáo** theo mẫu Created / Modified / Deleted / Tests / Notes, nhắc deploy Backend trước. Không commit.
