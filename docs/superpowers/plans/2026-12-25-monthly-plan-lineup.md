# Bộ gói tháng và gói bổ sung mới Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Bán 5 gói tháng và 4 gói bổ sung mới; Creator chuyển sang gói tháng; lượt Creator đã mua trước đây vẫn không hết hạn.

**Architecture:** Thêm `PlanType.CreatorMonthly` dùng chung luồng chu kỳ `UserSubscription`; `CreatorPack` chỉ còn để xử lý giao dịch cũ. Quy tắc nâng cấp nằm ở một hàm chung `PlanRules` cho cả màn mua gói và lúc áp gói. Dữ liệu đổi bằng một migration có điều kiện.

**Tech Stack:** .NET, EF Core, PostgreSQL, xUnit, Moq; Next.js, React, TypeScript, Vitest.

**Spec:** `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-25-plan-price-update-design.md`

## Global Constraints

- Làm Backend (Task 1–6) trước, Frontend (Task 7–9) sau, tài liệu (Task 10) cuối. Mỗi repo một nhánh mới từ `origin/main`; không trộn vào nhánh đang mở của việc khác.
- Codex viết code, trừ khi người dùng cho phép Claude trong tin nhắn giao việc. Task 10 do Claude làm.
- Không commit, push, mở PR khi người dùng chưa yêu cầu. Plan này không có bước commit.
- Không đọc, in hoặc chép `appsettings.*.json`, `.env`, connection string. Test Postgres chỉ chạy với database tạm qua biến `STORYPLATFORM_TEST_PG`.
- Không sửa `HasData`, giá trị mặc định của entity, hay `Database/Seed/39_payment_transactions.sql`.
- DTO chỉ thêm trường, không xóa hoặc đổi tên. Không đổi endpoint hay quyền.
- `CreatorPack` cũ: giao dịch đang chờ vẫn cấp lượt **không hết hạn**.
- Test cũ chỉ được đổi kỳ vọng khi nó khóa giá, danh sách gói, mức miễn phí hoặc việc bán `CreatorPack`. Test khác hỏng thì dừng và báo.
- Không tạo file ngoài danh sách `Files` của từng task.

## Review Focus

1. Chu kỳ Creator đã trả trước tự bắt đầu qua worker → phải cấp cả lượt gửi duyệt, không chỉ lượt AI (Task 3).
2. Giao dịch Gói Creator cũ được trả sau khi deploy → vẫn cấp 6 AI và 20 gửi duyệt, không hết hạn (Task 3, 6).
3. Phụ huynh lên Gói Sáng tạo từ Gói Đọc Gia đình → phải được báo trước rằng hồ sơ giảm 6 còn 4, lượt đọc giảm 120 còn 100 (Task 7).
4. Admin đã tạo sẵn gói trùng tên, hoặc gói có Id lớn hơn 5 → migration không lỗi, không tạo trùng (Task 1).
5. Frontend mới gặp Backend cũ, thiếu `changeType` và các trường lượt mới → trang vẫn hiện, không ra `NaN` hay trắng trang (Task 7, 8).

---

### Task 1: Loại gói mới, migration và seed

**Việc này làm gì (nói dễ hiểu):** Đưa bộ giá mới và sáu gói mới vào database. Giá nào Admin đã tự chỉnh thì giữ nguyên. Gói Creator cũ ngừng bán nhưng vẫn còn trong lịch sử giao dịch.

**Cần thêm / còn thiếu:**
- Đã có: bảng `subscription_plans`, `plan_settings`; mẫu migration có điều kiện `ApplyCreativePlanLibraryLimitAndFund`.
- Cần thêm: loại `CreatorMonthly`; cột `AddOnFundPercent`; migration dữ liệu; hai file seed theo mức mới.
- Còn thiếu / ngoài phạm vi: mua và áp gói mới (Task 2, 3).

**Files:**
- Modify: `src/Core/StoryPlatform.Domain/Enums/PlanType.cs`, `src/Core/StoryPlatform.Domain/Enums/CreditSource.cs` (chỉ chú thích), `src/Core/StoryPlatform.Domain/Entities/PaymentTransaction.cs`
- Create: `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AddMonthlyPlanLineup.cs` và `.Designer.cs` (EF sinh ra)
- Modify: `src/Core/StoryPlatform.Infrastructure/Migrations/ApplicationDbContextModelSnapshot.cs` (EF sinh ra)
- Modify: `Database/Seed/37_subscription_plans.sql`, `Database/Seed/68_plan_settings.sql`
- Test: `tests/StoryPlatform.IntegrationTests/Postgres/SubscriptionPostgresTests.cs`

**Interfaces:**
- Produces: `PlanType.CreatorMonthly = 5`; `PaymentTransaction.AddOnFundPercent` (`int?`, null = không góp quỹ); migration `AddMonthlyPlanLineup`.

- [ ] **Step 1: Thêm enum và cột**

`CreatorMonthly = 5` kèm chú thích "gói tháng của Creator"; chú thích `CreatorPack` thành "gói cũ mua một lần, ngừng bán". Thêm `public int? AddOnFundPercent { get; set; }`.

- [ ] **Step 2: Viết test thất bại**

Theo mẫu `Migration_CreativePlanLimitAndFund_*`. `previous` là migration cuối cùng của `main` lúc tạo nhánh (hiện là `20261225050343_AddMediaAssetPreviewUrl`; kiểm lại). Đọc database bằng SQL khi đang ở bản cũ.

- `Migration_MonthlyLineup_UpdatesOldDefaultsAndAddsPlans`: sau Up, mỗi gói chưa xóa có dạng `Name|PlanType|Audience|PriceVnd|AiCredits|SubmitCredits|IsActive|MaxChildProfiles|WeeklyNewLibraryStories|WritingAssistPerDay|AddOnLibraryStories`. Kỳ vọng:

```text
Gói Đọc|Reading|User|49000|0|0|True|4||5|0
Gói Sáng tạo|Creative|User|129000|3|0|True|4|100|20|0
Thêm truyện AI|AddOn|User|39000|1|0|True|0||0|0
Gói Creator (mua một lần)|CreatorPack|Creator|99000|6|20|False|0||0|0
Gói Đọc Gia đình|Reading|User|89000|0|0|True|6|120|5|0
Gói Creator|CreatorMonthly|Creator|129000|3|10|True|0||0|0
Gói Gửi duyệt|CreatorMonthly|Creator|49000|0|20|True|0||0|0
Thêm lượt đọc|AddOn|User|19000|0|0|True|0||0|20
Thêm lượt AI|AddOn|Creator|39000|1|0|True|0||0|0
Thêm lượt gửi duyệt|AddOn|Creator|19000|0|5|True|0||0|0
```

  Hạn mức đọc của Gói Đọc rỗng ở đây vì con số 60 đến từ seed. Kiểm thêm: Id của sáu gói mới là 6 đến 11; Gói Đọc Gia đình có `CanCopyRoadmapTemplates = true`, `ReadAloudPerMonth = 60`; `CreatorMonthlyAiCredits = 1`, `PartnerMonthlyAiCredits = 3`; 5 và 10 lượt gửi duyệt không đổi.
- `Migration_MonthlyLineup_KeepsAdminValues`: trước Up đặt Id 3 thành 109000/4, Id 4 tên "Gói thêm lượt" giá 29000/3 lượt, Id 5 giá 150000, `CreatorMonthlyAiCredits = 4`. Sau Up các giá trị này giữ nguyên; Id 5 vẫn `IsActive = false`; đối tác vẫn thành 3.
- `Migration_MonthlyLineup_SkipsExistingNames`: trước Up thêm gói Id 50 tên "gói đọc gia đình". Sau Up chỉ có một gói tên đó, giữ giá cũ; năm gói còn lại được thêm với Id lớn hơn 50.
- `Migration_MonthlyLineup_KeepsTransactionsAndLots`: giao dịch `Pending` của Id 5 với 99000/6/20 và một lô `CreatorPack` có `ExpiresAt = null`. Sau Up cả hai không đổi, `AddOnFundPercent` là null.
- `Migration_MonthlyLineup_DownWorksWithSoldPlans`: Up, thêm giao dịch đã trả cho "Gói Creator" mới, rồi Down. Id 3, 4, 5 và cấu hình về mức cũ; gói chưa bán bị xóa; "Gói Creator" mới đổi tên thành "Gói Creator (gói tháng)", `PlanType = 'CreatorPack'`, `IsActive = false`; không còn dòng nào `CreatorMonthly`.

- [ ] **Step 3: Chạy để thấy test thất bại**

Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~Migration_MonthlyLineup"` với `STORYPLATFORM_TEST_PG` trỏ tới Postgres tạm.
Expected: FAIL vì chưa có migration `AddMonthlyPlanLineup`. Nếu test bị Skip thì chưa đặt biến; không tính là đã chạy.

- [ ] **Step 4: Tạo migration**

Tạo bằng `dotnet ef migrations add AddMonthlyPlanLineup` như các migration trước. EF chỉ được sinh ra một `AddColumn` cho `AddOnFundPercent`; nếu có thay đổi khác thì dừng và báo. Thêm SQL sau vào `Up`, ngay sau `AddColumn`:

```sql
UPDATE subscription_plans SET "PriceVnd" = 129000, "AiCredits" = 3, "UpdatedAt" = NOW()
WHERE "Id" = 3 AND "PlanType" = 'Creative' AND "PriceVnd" = 99000 AND "AiCredits" = 4;

UPDATE subscription_plans SET "PriceVnd" = 39000, "AiCredits" = 1, "UpdatedAt" = NOW()
WHERE "Id" = 4 AND "PlanType" = 'AddOn' AND "PriceVnd" = 29000 AND "AiCredits" = 2;

UPDATE subscription_plans SET "Name" = 'Thêm truyện AI', "UpdatedAt" = NOW()
WHERE "Id" = 4 AND "PlanType" = 'AddOn' AND "Name" = 'Gói bổ sung'
  AND NOT EXISTS (SELECT 1 FROM subscription_plans WHERE NOT "IsDeleted" AND LOWER("Name") = LOWER('Thêm truyện AI'));

UPDATE subscription_plans SET "Name" = 'Gói Creator (mua một lần)', "UpdatedAt" = NOW()
WHERE "Id" = 5 AND "PlanType" = 'CreatorPack' AND "Name" = 'Gói Creator';

UPDATE subscription_plans SET "IsActive" = FALSE, "UpdatedAt" = NOW()
WHERE "PlanType" = 'CreatorPack' AND "IsActive";

SELECT setval(pg_get_serial_sequence('subscription_plans', 'Id'), (SELECT MAX("Id") FROM subscription_plans));

INSERT INTO subscription_plans ("Name", "PlanType", "Audience", "PriceVnd", "AiCredits", "SubmitCredits", "IsActive",
    "MaxChildProfiles", "WeeklyNewLibraryStories", "CanCopyRoadmapTemplates", "ReadAloudPerMonth", "WritingAssistPerDay",
    "AddOnChildProfiles", "AddOnLibraryStories", "AddOnWritingAssistPerDay", "CreatedAt", "IsDeleted")
SELECT v.name, v.type, v.audience, v.price, v.ai, v.submit, TRUE,
    v.profiles, v.library, v.copy, v.read_aloud, v.assist, 0, v.add_library, 0, NOW(), FALSE
FROM (VALUES
    (1, 'Gói Đọc Gia đình', 'Reading', 'User', 89000, 0, 0, 6, 120, TRUE, 60, 5, 0),
    (2, 'Gói Creator', 'CreatorMonthly', 'Creator', 129000, 3, 10, 0, NULL::int, FALSE, NULL::int, 0, 0),
    (3, 'Gói Gửi duyệt', 'CreatorMonthly', 'Creator', 49000, 0, 20, 0, NULL, FALSE, NULL, 0, 0),
    (4, 'Thêm lượt đọc', 'AddOn', 'User', 19000, 0, 0, 0, NULL, FALSE, NULL, 0, 20),
    (5, 'Thêm lượt AI', 'AddOn', 'Creator', 39000, 1, 0, 0, NULL, FALSE, NULL, 0, 0),
    (6, 'Thêm lượt gửi duyệt', 'AddOn', 'Creator', 19000, 0, 5, 0, NULL, FALSE, NULL, 0, 0)
) AS v(ord, name, type, audience, price, ai, submit, profiles, library, copy, read_aloud, assist, add_library)
WHERE NOT EXISTS (SELECT 1 FROM subscription_plans p WHERE NOT p."IsDeleted" AND LOWER(p."Name") = LOWER(v.name))
ORDER BY v.ord;

UPDATE plan_settings SET "CreatorMonthlyAiCredits" = 1 WHERE "Id" = 1 AND "CreatorMonthlyAiCredits" = 2;
UPDATE plan_settings SET "PartnerMonthlyAiCredits" = 3 WHERE "Id" = 1 AND "PartnerMonthlyAiCredits" = 6;
```

Dùng một `migrationBuilder.Sql` cho mỗi câu lệnh. `Down` theo đúng thứ tự:

1. Xóa gói khớp cả tên, loại, đối tượng và giá của sáu gói mới, chưa có dòng nào trong `payment_transactions` hoặc `user_subscriptions`.
2. Gói `CreatorMonthly` còn lại: thêm " (gói tháng)" vào tên, đổi `PlanType` thành `CreatorPack`, `IsActive = FALSE`. Gói `AddOn` của Creator và các gói mới còn lại của phụ huynh: `IsActive = FALSE`.
3. Id 5: nếu tên là "Gói Creator (mua một lần)" thì trả tên "Gói Creator" và `IsActive = TRUE`.
4. Id 4: tên "Thêm truyện AI" về "Gói bổ sung"; 39000/1 về 29000/2. Id 3: 129000/3 về 99000/4.
5. Cấu hình 1 về 2, 3 về 6 (chỉ Id 1).
6. `DropColumn` `AddOnFundPercent`.

- [ ] **Step 5: Sửa seed**

`37_subscription_plans.sql`: ba dòng Id 3, 4, 5 theo trạng thái sau migration; thêm Id 6 đến 11 đúng thứ tự trên. Thêm ba cột `AddOn*` vào danh sách cột. Cập nhật chú thích đầu file. `68_plan_settings.sql`: 2 thành 1, 6 thành 3.

- [ ] **Step 6: Đổi hai kỳ vọng cũ và chạy lại**

Danh sách gói trong `Migration_ConvertsLeftoverPersonalQuotaToLegacyLots_AndSeedsNewPlans` theo bộ mới. `WebhookAndMarkPaidRacingOnOneTransaction_ApplyThePlanOnce`: 4 lượt thành 3, vì giao dịch trong test không chốt số lượt.

Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~SubscriptionPostgresTests"`
Expected: PASS, không có test nào Skip.

---

### Task 2: Mua gói và quản lý gói của Admin

**Việc này làm gì (nói dễ hiểu):** Phụ huynh và Creator thấy đúng gói của mình, biết trước việc mua là đăng ký, gia hạn, nâng cấp hay chuyển gói. Admin tạo và sửa được gói tháng và gói mua thêm cho Creator.

**Cần thêm / còn thiếu:**
- Đã có: danh sách gói, tạo giao dịch QR, khóa gói bổ sung khi chưa có gói tháng, form Admin.
- Cần thêm: quy tắc nâng cấp dùng chung; `changeType`; gói bổ sung cho Creator; chặn bán `CreatorPack`; chốt lượt gửi duyệt và tỷ lệ quỹ trên giao dịch.
- Còn thiếu / ngoài phạm vi: cấp lượt sau khi trả tiền (Task 3); tính quỹ (Task 5).

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/Payments/PlanRules.cs` — quy tắc loại gói dùng chung cho hai service
- Modify: `src/Core/StoryPlatform.Application/Features/Payments/Services/PaymentService.cs`, `src/Core/StoryPlatform.Application/Features/Payments/DTOs/PaymentDtos.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/Payments/PaymentServiceTests.cs`

**Interfaces:**
- Consumes: `PlanType.CreatorMonthly`, `PaymentTransaction.AddOnFundPercent`.
- Produces:

```csharp
public static class PlanRules
{
    // Reading, Creative, CreatorMonthly
    public static bool IsMonthly(PlanType type);
    // Reading → Creative; hoặc khác Id, cùng PlanType gói tháng, next.PriceVnd > current.PriceVnd
    public static bool IsUpgrade(SubscriptionPlan current, SubscriptionPlan next);
    // null nếu next không phải gói tháng; còn lại "New" | "Renew" | "Upgrade" | "Switch"
    public static string? ChangeType(SubscriptionPlan? current, SubscriptionPlan next);
}
```

  và `SubscriptionPlanDto.ChangeType` (`string?`).

- [ ] **Step 1: Viết test thất bại**

Thêm vào fixture: `FamilyPlanId = 6` (89000, Reading), `CreatorMonthlyPlanId = 7` (129000, 3/10), `SubmitPlanId = 8` (49000, 0/20), `CreatorAddOnPlanId = 11` (AddOn, Creator, 19000, 0/5).

- `ListActivePlans_ChangeType_FollowsRules`, là `[Theory]` (gói đang dùng, gói xem, kết quả): (không, Đọc, `New`), (Đọc, Đọc, `Renew`), (Đọc, Gia đình, `Upgrade`), (Gia đình, Đọc, `Switch`), (Đọc, Sáng tạo, `Upgrade`), (Gia đình, Sáng tạo, `Upgrade`), (Sáng tạo, Gia đình, `Switch`), (Gửi duyệt, Creator, `Upgrade`), (Creator, Gửi duyệt, `Switch`), (Đọc, gói bổ sung, null).
- `ListActivePlans_SortsMonthlyFirstThenPrice`: gói tháng trước, gói bổ sung sau; trong nhóm theo giá rồi Id.
- `ListActivePlans_Creator_HidesCreatorPack_EvenWhenActive`.
- `CreateTransaction_CreatorPack_ThrowsBadRequest` với "Gói này hiện không còn hoạt động."
- `ListActivePlans_CreatorAddOn_LockedWithoutMonthlyPlan`: lý do đúng bằng "Hãy đăng ký Gói Creator hoặc Gói Gửi duyệt trước khi mua thêm lượt."; mở khi có gói tháng, kèm `AddOnExpiresAt`. `CreateTransaction` khi bị khóa ném `ConflictException` cùng câu.
- `CreateTransaction_CreatorMonthly_SnapshotsBothCredits`: `AiCredits = 3`, `SubmitCredits = 10`, `BenefitsSnapshotted = false`. Gói bổ sung Creator: `SubmitCredits = 5`.
- `CreateTransaction_PendingSubmitPlan_BlocksCreatorMonthly` ném `ConflictException`.
- `CreateTransaction_AddOnFundPercent`, `[Theory]` với cấu hình 30/20: chỉ lượt đọc → 30; lượt đọc và AI → 20; chỉ AI → null; gói Creator → null; gói tháng → null.
- `CreatePlan_CreatorTypes`: `CreatorMonthly` 0/20 và `AddOn` Creator 0/5 được tạo; `CreatorPack` bị từ chối; `CreatorMonthly` 0/0 bị từ chối.
- `CreatePlan_AddOn_FieldsMatchAudience`: phụ huynh có `SubmitCredits` → 400; Creator có hồ sơ trẻ, lượt đọc hoặc trợ lý viết → 400. `UpdatePlan` kiểm giống vậy và không đổi gói khi lỗi.
- `UpdatePlan_ReactivateCreatorPack_ThrowsBadRequest`.

- [ ] **Step 2: Chạy để thấy test thất bại**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~PaymentServiceTests"`
Expected: không build được vì thiếu `ChangeType`, rồi FAIL sau khi có khai báo rỗng.

- [ ] **Step 3: Viết `PlanRules` và sửa `PaymentService`**

- Lấy chu kỳ đang dùng cho cả hai đối tượng; nạp gói của chu kỳ đó, kể cả khi gói đã ngừng bán, để tính `ChangeType`.
- Đổi `AddOnLockReason` nhận thêm `PlanAudience`. Câu "Chu kỳ hiện tại sắp kết thúc…" giữ nguyên.
- `PendingGroupOf` dùng `PlanRules.IsMonthly`. Câu trùng giao dịch của `CreatorMonthly` là câu chung "Bạn đang có một giao dịch gói chờ thanh toán…".
- `IsCyclePlan` giữ nghĩa cũ (chỉ `Reading`, `Creative`), vì chỉ hai loại này có `Benefits`.
- Tỷ lệ quỹ đọc từ dòng `PlanSettings` hiện hành trong `_unitOfWork`, thiếu dòng thì dùng `new PlanSettings()`. Không đổi constructor của `PaymentService`.
- `EnsureFieldsBelongToType` và `EnsureSellsSomething` nhận thêm `PlanAudience`; tổng của `AddOn` cộng cả `SubmitCredits`. Câu lỗi mới: "Gói bổ sung của phụ huynh không có lượt gửi duyệt.", "Gói bổ sung của nhà sáng tạo chỉ có lượt AI và lượt gửi duyệt.", "Gói nhà sáng tạo mua một lần đã ngừng bán."
- `PlanTypeLabel(CreatorMonthly)` là "Gói tháng nhà sáng tạo".

- [ ] **Step 4: Chạy lại**

Run: lệnh ở Step 2. Expected: PASS. Các test cũ về bán `CreatorPack` (`ListActivePlansAsync_Creator_SeesOnlyTheCreatorPack`, `CreateTransactionAsync_Creator_BuysTheCreatorPack_WithCreditsSnapshotted`, `CreateTransactionAsync_SecondPendingCreatorPack_ThrowsConflict`, `CreatePlan_CreatorPack_KeepsSubmitCredits`, các dòng `CreatorPack` trong `[Theory]`) chuyển sang `CreatorMonthly` với cùng ý kiểm tra.

---

### Task 3: Áp gói, gia hạn, nâng cấp và đối soát

**Việc này làm gì (nói dễ hiểu):** Khi tiền về, Creator có gói một tháng với đủ lượt AI và lượt gửi duyệt. Gia hạn thì tháng sau nối tiếp, nâng cấp thì dùng ngay, hết tháng thì lượt của gói hết.

**Cần thêm / còn thiếu:**
- Đã có: chu kỳ tháng, nối chu kỳ, worker chuyển chu kỳ, nhắc gia hạn 3 ngày trước, đối soát giao dịch chưa áp gói.
- Cần thêm: `CreatorMonthly` đi vào luồng này; cấp lượt gửi duyệt ở mọi nơi cấp lượt chu kỳ; gói bổ sung có lượt gửi duyệt; nâng cấp trong cùng loại gói.
- Còn thiếu / ngoài phạm vi: tự gia hạn, quy đổi ngày còn lại (không làm).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Payments/Services/SubscriptionService.cs`, `src/Core/StoryPlatform.Application/Features/Payments/Services/PaymentReconciliationService.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/Payments/SubscriptionServiceTests.cs`, `tests/StoryPlatform.UnitTests/Features/Payments/PaymentReconciliationServiceTests.cs`

**Interfaces:**
- Consumes: `PlanRules.IsMonthly`, `PlanRules.IsUpgrade`.
- Produces: lô `CreditSource.Cycle` và `CreditSource.AddOn` cho cả `CreditType.AI` và `CreditType.Submit`, `ExpiresAt` bằng ngày hết chu kỳ.

- [ ] **Step 1: Viết test thất bại**

Thêm vào fixture các gói Id 6, 7, 8, 11 như Task 2.

- `Apply_CreatorMonthly_StartsCycleAndGrantsBothCredits`: một chu kỳ `Active`, `EndAt = Now.AddMonths(1)`; lô AI 3 và lô Submit 10, nguồn `Cycle`, `ExpiresAt == EndAt`. Áp lại lần hai không thêm gì.
- `Apply_SubmitPlan_GrantsOnlySubmitCredits`: không có lô AI.
- `Advance_ScheduledCreatorMonthly_GrantsBothCredits`: chu kỳ kế tiếp tới hạn thì cấp 3 AI và 10 Submit theo số đã chốt trên giao dịch, không theo gói đã sửa.
- `Apply_Upgrade_SameType`, `[Theory]`: (Đọc → Gia đình) và (Gửi duyệt → Creator): chu kỳ cũ `Superseded`, chu kỳ mới bắt đầu ngay.
- `Apply_Downgrade_SameType_Schedules`, `[Theory]`: (Gia đình → Đọc), (Creator → Gửi duyệt), (Sáng tạo → Gia đình): nối sau chu kỳ hiện tại.
- `Apply_CreatorUpgrade_KeepsOldLotUntilOriginalEnd_AndMovesAddOnLots`: lô Submit `Cycle` cũ giữ `ExpiresAt` cũ; lô Submit `AddOn` chuyển sang `EndAt` mới.
- `Apply_CreatorAddOn_GrantsSubmitLotExpiringWithCycle`: 5 lượt Submit, hết hạn cùng chu kỳ, không tạo `UserAddOn`.
- `Sweep_CreatorMonthlyEndingSoon_SendsReminder`.
- Test cũ `Apply_CreatorPack_GrantsAiAndSubmissionCreditsThatNeverExpire_Once` giữ nguyên và phải PASS.
- Đối soát: `Detect_CreatorMonthlyWithoutSubscription_CreatesOpenException`; `Detect_AddOnSellingOnlySubmitCredits_NotApplied_CreatesOpenException` và bản đã áp thì bỏ qua.

- [ ] **Step 2: Chạy để thấy test thất bại**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~SubscriptionServiceTests|FullyQualifiedName~PaymentReconciliationServiceTests"`
Expected: FAIL ở các test mới; `CreatorMonthly` đang rơi vào nhánh `default` và cấp lô `Legacy`.

- [ ] **Step 3: Sửa code**

- Thêm một hàm dùng ở cả ba nơi cấp lượt chu kỳ (`AdvanceCyclesAsync`, `ActivateNextCycleIfLibraryExhaustedAsync`, `ApplyMonthlyPlanAsync`): `private async Task GrantCycleCreditsAsync(int userId, PaymentTransaction? payment, SubscriptionPlan? plan, int paymentId, DateTime expiresAt, CancellationToken cancellationToken)`.
- Lượt lấy từ giao dịch, thiếu thì từ gói. Riêng `SubmitCredits` chỉ lấy từ gói khi gói là loại của Creator.
- Nhánh `AddOn` cấp thêm `transaction.SubmitCredits ?? 0` lượt Submit.
- `isUpgrade` thay bằng `PlanRules.IsUpgrade`. Việc mở sớm khi hết lượt đọc giữ nguyên, chỉ cho `PlanType.Reading`.
- Nhánh `default` chỉ còn dành cho `Legacy`; loại chưa biết ném `InvalidOperationException` để đối soát bắt được, không âm thầm cấp lượt.
- `IsApplied`: dùng `PlanRules.IsMonthly`; `AddOn` cộng `transaction.SubmitCredits ?? 0`.

- [ ] **Step 4: Chạy lại**

Run: lệnh ở Step 2. Expected: PASS toàn bộ.

---

### Task 4: Số lượt và gói đang dùng của Creator

**Việc này làm gì (nói dễ hiểu):** Creator xem được mình đang dùng gói nào, đến ngày nào, và từng loại lượt còn bao nhiêu: miễn phí, trong gói, mua thêm, và lượt cũ không hết hạn.

**Cần thêm / còn thiếu:**
- Đã có: `GET /TokenQuota/creator/me` với lượt tháng, lượt mua, lượt khác; thứ tự trừ lượt theo ngày hết hạn.
- Cần thêm: gói đang dùng, gói kế tiếp, lượt trong gói, lượt mua thêm; câu báo hết lượt mới.
- Còn thiếu / ngoài phạm vi: giao diện (Task 8).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/TokenQuota/Services/TokenQuotaService.Creator.cs`, `src/Core/StoryPlatform.Application/Features/TokenQuota/DTOs/TokenQuotaDtos.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/TokenQuota/TokenQuotaServiceCreatorTests.cs`

**Interfaces:**
- Produces: `CreatorQuotaDto.Plan`, `CreatorQuotaDto.NextPlan` (`QuotaPlanDto?`); `CreatorCreditBalanceDto.PlanRemaining`, `CreatorCreditBalanceDto.AddOnRemaining` (`int`). `PurchasedRemaining` chỉ còn lô `CreatorPack`.

- [ ] **Step 1: Viết test thất bại**

- `GetCreatorQuota_SplitsPlanAddOnAndOldPurchases`: lô AI `Cycle` 3, `AddOn` 1, `CreatorPack` 6, `AdminAdjust` 2 và 2 lượt tháng mặc định → 3, 1, 6, 2, 2; tổng 14.
- `GetCreatorQuota_ReturnsCurrentAndNextPlan`; chu kỳ đã qua `EndAt` thì `Plan` là null.
- `ExpiredPlanLots_AreNotUsable_OldPurchasesStillAre`: lô `Cycle` và `AddOn` đã hết hạn không tính; lô `CreatorPack` còn dùng được.
- `CreatorCredits_UseSoonestExpiryFirst`: lô `Cycle` hết hạn trước cuối tháng thì trừ trước lượt miễn phí; lô `CreatorPack` trừ sau cùng.
- Hết lượt AI: "Bạn đã hết lượt tạo truyện AI. Hãy chờ hạn mức tháng sau, đăng ký gói tháng hoặc mua thêm lượt."; hết lượt gửi duyệt: "Bạn đã hết lượt gửi duyệt. Hãy chờ hạn mức tháng sau, đăng ký gói tháng hoặc mua thêm lượt."

- [ ] **Step 2: Chạy để thấy test thất bại**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~TokenQuotaServiceCreatorTests"`
Expected: không build được vì thiếu thuộc tính mới.

- [ ] **Step 3: Sửa code**

Dùng lại cách tìm chu kỳ hiện tại và kế tiếp trong `BuildCreditsAsync`, tách thành một hàm private dùng chung, cùng `MapPlan`. Cập nhật chú thích đầu file.

- [ ] **Step 4: Chạy lại**

Run: lệnh ở Step 2. Expected: PASS.

---

### Task 5: Quỹ tác giả, lượt đọc hợp lệ và thống kê

**Việc này làm gì (nói dễ hiểu):** Tiền bán "Thêm lượt đọc" góp vào quỹ trả cho tác giả. Creator không thể mua gói cho mình rồi dùng lượt đọc trong nhà để làm tăng thu nhập. Báo cáo doanh thu hiện đủ loại gói mới.

**Cần thêm / còn thiếu:**
- Đã có: quỹ 30% và 20% theo ngày của chu kỳ; kỳ đã chốt giữ số cũ; thống kê doanh thu theo loại gói.
- Cần thêm: phần góp của gói bổ sung có lượt đọc; lọc loại gói khi xét lượt đọc hợp lệ; loại `CreatorMonthly` trong báo cáo.
- Còn thiếu / ngoài phạm vi: trừ chi phí AI hoặc máy chủ trong báo cáo lợi nhuận.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/BusinessReports/Services/CreatorFundCalculator.cs`, `src/Core/StoryPlatform.Application/Features/BusinessReports/Services/RevenueStatisticsService.cs`, `src/Core/StoryPlatform.Application/Features/AdminStatistics/Services/AdminStatisticsService.Revenue.cs`, `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/BusinessReports/RevenueStatisticsServiceTests.cs`, `tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`, `tests/StoryPlatform.UnitTests/Features/AdminStatistics/RevenueStatsTabTests.cs`

**Interfaces:**
- Consumes: `PaymentTransaction.AddOnFundPercent`, `PlanType.CreatorMonthly`.

- [ ] **Step 1: Viết test thất bại**

- `CreatorFund_ReadingAddOn_CountsWholeShareOnPaidDate`: 19000, `AddOnFundPercent = 30`, trả ngày 28/11 → quỹ tháng 11 là 5700, tháng 12 là 0; vẫn vậy khi `UserAddOn.ExpiresAt` dời sang tháng 1.
- `CreatorFund_AddOnWithoutPercent_IsExcluded` và `CreatorFund_CreatorMonthly_IsExcluded` → 0.
- `CreatorFund_FamilyPlan_UsesReadingRate`: 89000 nằm trọn trong kỳ → 26700.
- `CreatorFund_ByPlan_IncludesReadingAddOn`: `CalculateByPlanAsync` trả 5700 cho gói đó.
- `ValidRead_HomeWithOnlyCreatorMonthlyPlan_DoesNotCount`; đổi chu kỳ sang gói `Reading` thì được tính.
- Doanh thu ở cả hai service: 129000 của `CreatorMonthly` có dòng riêng; `CreatorPack` cũ vẫn được tính; hai loại này không làm tăng số phụ huynh mua gói.

- [ ] **Step 2: Chạy để thấy test thất bại**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RevenueStatisticsServiceTests|FullyQualifiedName~CreatorStatisticsServiceTests|FullyQualifiedName~RevenueStatsTabTests"`
Expected: FAIL ở các test mới.

- [ ] **Step 3: Sửa code**

- `planIds` thêm `AddOn`. Trong `Share`: với `AddOn`, tỷ lệ là `payment.AddOnFundPercent ?? 0`, trả trọn phần góp khi `PaidAt` nằm trong cửa sổ, ngược lại 0; xử lý trước nhánh chu kỳ.
- `CreatorStatisticsService`: lấy tập Id của gói `Audience == PlanAudience.Creator` một lần, rồi bỏ các chu kỳ thuộc tập đó khỏi `plansByUser`. Loại trừ thay vì chỉ nhận `Reading`/`Creative`, vì gói đã xóa mềm không đọc được qua repository; cách này giữ nguyên kết quả của mọi chu kỳ phụ huynh cũ.
- Hai danh sách loại gói thêm `CreatorMonthly`, giữ `CreatorPack`.

- [ ] **Step 4: Chạy lại**

Run: lệnh ở Step 2. Expected: PASS. Test khóa danh sách đủ loại gói thêm một dòng `CreatorMonthly` giá trị 0.

---

### Task 6: Giải thưởng sự kiện và kiểm tra Backend từ đầu đến cuối

**Việc này làm gì (nói dễ hiểu):** Giải thưởng "Gói Creator" của sự kiện lấy đúng gói mới. Sau đó chạy thử toàn bộ đường đi qua API: Creator mua gói, trả tiền, thấy lượt, mua thêm.

**Cần thêm / còn thiếu:**
- Đã có: giải "Gói Creator" cấp lượt không hết hạn; số lượt được chốt khi gửi duyệt sự kiện.
- Cần thêm: danh sách gói làm giải lấy từ `CreatorMonthly`; test API cho gói mới.
- Còn thiếu / ngoài phạm vi: đổi cách cấp giải (giữ không hết hạn).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Events/Services/EventManagementService.Validation.cs`
- Test: `tests/StoryPlatform.IntegrationTests/Api/CreatorPackApiTests.cs`, `tests/StoryPlatform.IntegrationTests/Postgres/SubscriptionPostgresTests.cs`, và các test sự kiện đang tạo gói `CreatorPack` làm giải: `tests/StoryPlatform.UnitTests/Features/Events/{ActivityBasedEventTests,EventWorkflowRegressionTests,SharedCreatorParentEventTests}.cs`, `tests/StoryPlatform.IntegrationTests/Api/{SharedCreatorParentEventApiTests,EventSubmissionModerationQueueApiTests}.cs`

**Interfaces:**
- Consumes: mọi thứ từ Task 1–5.

- [ ] **Step 1: Viết test thất bại**

- Sự kiện: danh sách gói làm giải có "Gói Creator" loại `CreatorMonthly`, không có `CreatorPack` dù còn `IsActive`; giải bản nháp chốt 3/10; giải đã chốt 6/20 vẫn cấp 6/20 với `ExpiresAt = null`.
- API (`EnsureCreated` lấy gói từ `HasData`, nên test tự thêm gói mới): `Creator_BuysMonthlyPlan_ThenAddOn_SeesPlanAndCredits`. Trước khi có gói, mua gói bổ sung trả 409. Mua gói tháng và gửi webhook hai lần → `plan.planName = "Gói Creator"`, `planRemaining` là 3 và 10. Mua "Thêm lượt gửi duyệt" → `addOnRemaining = 5`.
- API: `Creator_OldPackPendingBeforeSwitch_StillGetsNonExpiringCredits`: thêm thẳng giao dịch chờ của gói Id 5, gửi webhook → `purchasedRemaining` là 6 và 20, `plan` là null.
- Postgres: `CreatorMonthlyRacingWebhookAndMarkPaid_CreatesOneCycleAndTwoLots`, theo mẫu `CreatorPackRacingWebhookAndMarkPaid_GrantsOneAiAndOneSubmitLot`; giữ cả test mẫu.

- [ ] **Step 2: Chạy để thấy test thất bại**

Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~CreatorPackApiTests"` và `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Features.Events"`
Expected: test sự kiện FAIL vì danh sách giải còn lọc `CreatorPack`. Test API có thể PASS ngay nhờ Task 1–5; nếu vậy ghi rõ trong báo cáo.

- [ ] **Step 3: Sửa bộ lọc**

`GetCreatorRewardPlansAsync` lọc `PlanType.CreatorMonthly`. Không đổi `EventRewardService`.

- [ ] **Step 4: Kiểm tra toàn Backend**

Run, song song khi đã build xong: `dotnet build`; `dotnet test tests/StoryPlatform.UnitTests --no-build`; `dotnet test tests/StoryPlatform.IntegrationTests --no-build` với `STORYPLATFORM_TEST_PG`.
Expected: build 0 lỗi, mọi test PASS, không có test Postgres nào bị Skip.

Sau đó tạo database tạm, chạy toàn bộ migration rồi các file `Database/Seed` theo cách `Seed-Database.ps1` làm; xác nhận có 10 gói Id 2–11 đúng bảng ở Task 1, riêng Gói Đọc có 60 lượt đọc.

---

### Task 7: Trang gói của phụ huynh

**Việc này làm gì (nói dễ hiểu):** Phụ huynh thấy gói tháng tách khỏi gói mua thêm, và biết rõ trước khi trả tiền rằng gói bắt đầu ngay hay sau khi gói cũ hết. Nếu gói mới ít hồ sơ hoặc ít lượt đọc hơn thì được báo trước.

**Cần thêm / còn thiếu:**
- Đã có: lưới gói, câu xác nhận mua, cảnh báo giảm lượt đọc, popup QR.
- Cần thêm: hai nhóm gói; nút theo `changeType`; cảnh báo giảm hồ sơ; gợi ý mua "Thêm lượt đọc"; câu về lượt AI khi chia sẻ.
- Còn thiếu / ngoài phạm vi: trang Creator (Task 8).

**Files** (từ `AI_Storytelling_Frontend/src`):
- Modify: `app/features/account/PaymentSection.tsx`, `app/types/backendContracts.ts`, `app/styles/features/children/children.css` (chỉ khi hai nhóm cần khoảng cách riêng)
- Test: `tests/unit/account/paymentSectionLibraryLimit.test.tsx`

**Interfaces:**
- Produces: `PlanType` thêm `'CreatorMonthly'`; `SubscriptionPlanDto.changeType?: 'New' | 'Renew' | 'Upgrade' | 'Switch' | null`; `CreatorQuotaDto.plan?`, `nextPlan?`; `CreatorCreditBalanceDto.planRemaining?`, `addOnRemaining?`. Các trường mới đều tùy chọn vì Backend cũ chưa trả.

- [ ] **Step 1: Viết test thất bại**

- Hai tiêu đề "Gói tháng" và "Mua thêm"; gói `AddOn` chỉ nằm ở nhóm sau; không có gói bổ sung thì không hiện nhóm đó.
- Đang dùng Gói Đọc, gói Gia đình có `changeType: 'Upgrade'` → nút "Nâng cấp"; câu xác nhận: "Nâng lên Gói Đọc Gia đình (89.000 đ): bắt đầu ngay khi thanh toán xong. Số ngày còn lại của Gói Đọc không được quy đổi."
- Đang dùng Gia đình, xem Gói Đọc với `'Switch'` → "Chuyển gói", bắt đầu sau ngày hết hạn. Nếu lượt đọc đã hết, câu xác nhận nói gói mới bắt đầu ngay khi thanh toán xong, vì Backend mở sớm chu kỳ cho mọi gói `Reading`.
- Gia đình lên Sáng tạo → có " Gói mới có tối đa 4 hồ sơ bé, thay vì 6 như hiện tại." và cảnh báo 100 thay vì 120 lượt đọc. Hồ sơ hiện tại không tính phần cộng thêm của gói bổ sung.
- Thiếu `changeType` → nhãn và câu xác nhận như hiện nay.
- Hết lượt đọc: có "Thêm lượt đọc" mua được thì gợi ý "Bạn có thể mua Thêm lượt đọc bên dưới."; có gói nâng cấp thì gợi ý nâng cấp đúng tên gói đó.
- Khi có ít nhất một gói, hiện: "Chia sẻ truyện lên cộng đồng: tạo tranh và giọng đọc cho bản chia sẻ dùng 1 lượt AI." Không hiện khi đang tải, khi danh sách rỗng, hoặc với Creator.

- [ ] **Step 2: Chạy để thấy test thất bại**

Run: `npx vitest run tests/unit/account`
Expected: FAIL ở các test mới.

- [ ] **Step 3: Sửa `PaymentSection.tsx` và kiểu dữ liệu**

`action()` ưu tiên `plan.changeType`, thiếu thì suy ra bằng cách so `planType` như cũ. Quyền lợi hiện trên thẻ lấy từ API; không thêm "đọc to". `BENEFITS`, `PLAN_ICON` phải có đủ `CreatorMonthly` để TypeScript biên dịch.

- [ ] **Step 4: Chạy lại**

Run: `npx vitest run tests/unit/account` và `npx tsc --noEmit`. Expected: PASS, 0 lỗi kiểu. Nếu TypeScript báo thiếu `CreatorMonthly` ở file của Task 9 thì làm phần nhãn đó cùng lúc.

---

### Task 8: Trang gói của Creator

**Việc này làm gì (nói dễ hiểu):** Creator thấy gói đang dùng, ngày hết hạn, từng loại lượt còn lại, và chọn được giữa Gói Creator, Gói Gửi duyệt và các gói mua thêm.

**Cần thêm / còn thiếu:**
- Đã có: khung lượt và một thẻ gói duy nhất; thông báo nhắc gia hạn mở trang `account-plan`.
- Cần thêm: gói đang dùng và kế tiếp; danh sách gói; tách lượt theo nguồn; bỏ câu "không hết hạn" ở gói đang bán.
- Còn thiếu / ngoài phạm vi: `CreatorQuotaChip` giữ nguyên vì chỉ dùng tổng lượt.

**Files:**
- Modify: `app/features/account/CreatorQuotaPanel.tsx`, `app/features/account/PaymentSection.tsx`, `app/features/account/addOnText.ts`, `app/styles/features/account/CreatorQuotaPanel.css`
- Test: `tests/unit/account/paymentSectionCreator.test.tsx`

**Interfaces:**
- Consumes: kiểu dữ liệu từ Task 7.
- Produces: `CreatorQuotaPanel` nhận `plans: SubscriptionPlanDto[]`, `plansLoading: boolean`, `benefitsOf: (p: SubscriptionPlanDto) => string[]`, `buyLabelOf: (p: SubscriptionPlanDto) => string` thay cho `pack`, `packLoading`, `benefits`, `buyLabel`.

- [ ] **Step 1: Viết test thất bại**

- Có gói → "Gói Creator", "Đến <ngày>", và gói kế tiếp nếu có; chưa có → "Miễn phí".
- Lượt: "Tháng này: 1/1", "Trong gói: 3", "Mua thêm: 1", "Đã mua, không hết hạn: 6", "Khác: 2"; phần bằng 0 thì ẩn, trừ "Tháng này". Thiếu `planRemaining` hoặc `addOnRemaining` → không hiện `NaN` hay `undefined`.
- Thẻ Gói Creator: "3 lượt tạo truyện AI mỗi tháng", "10 lượt gửi duyệt mỗi tháng", "Lượt chưa dùng hết hạn cùng gói"; ghi "/ tháng". Gói Gửi duyệt không hiện dòng "0 lượt tạo truyện AI".
- Đăng ký: "Đăng ký Gói Creator (129.000 đ/tháng). Gói bắt đầu ngay khi thanh toán thành công." Gia hạn, nâng cấp, chuyển gói dùng chung câu với phụ huynh, nhưng không nhắc lượt đọc thư viện.
- "Thêm lượt gửi duyệt": "Thêm 5 lượt gửi duyệt"; khi bị khóa thì nút tắt và hiện `lockedReason`.
- Không còn chữ "Lượt mua không hết hạn" và "Chỉ trừ sau khi dùng hết lượt miễn phí của tháng".
- Trợ lý viết và lượt miễn phí của tài khoản không đưa vào thẻ gói.

- [ ] **Step 2: Chạy để thấy test thất bại**

Run: `npx vitest run tests/unit/account/paymentSectionCreator.test.tsx`
Expected: FAIL.

- [ ] **Step 3: Sửa giao diện**

`PaymentSection` truyền `creatorQuota.plan` và `nextPlan` vào `action()` thay cho `null`. Lọc gói theo `audience === 'Creator'`; bỏ `CreatorPack` nếu Backend cũ còn trả, trừ khi đó là gói duy nhất. `parts()` trong `addOnText.ts` thêm lượt gửi duyệt. Hai cột hiện tại phải xếp dọc gọn trên điện thoại.

- [ ] **Step 4: Chạy lại**

Run: `npx vitest run tests/unit/account`. Expected: PASS.

---

### Task 9: Màn quản trị gói và kiểm tra Frontend

**Việc này làm gì (nói dễ hiểu):** Admin tạo và sửa được gói tháng, gói mua thêm của Creator, và đọc đúng tên loại gói trong giao dịch và thống kê.

**Cần thêm / còn thiếu:**
- Đã có: form tạo và sửa gói, bảng giao dịch, biểu đồ doanh thu theo gói.
- Cần thêm: loại `CreatorMonthly`; gói bổ sung cho Creator chỉ có lượt AI và gửi duyệt; nhãn mới.
- Còn thiếu / ngoài phạm vi: thêm biểu đồ hay báo cáo mới.

**Files:**
- Modify: `app/features/staff/CreatePlanDialog.tsx`, `app/features/staff/AdminSystem.tsx`, `app/features/staff/planBenefits.ts`, `app/features/staff/RevenueByPlanDonut.tsx`, `app/features/staff/admin-statistics/statLabels.ts`, `app/types/planSettings.ts`, `app/types/adminPlan.ts`
- Test: `tests/unit/staff/adminPlanBenefits.test.ts`, `tests/unit/staff/adminPlanAddOnBenefits.test.ts`, `tests/unit/staff/financeFacts.test.tsx`

**Interfaces:**
- Produces: `CreatablePlanType = 'Reading' | 'Creative' | 'AddOn' | 'CreatorMonthly'`; `addOnError(aiCredits: number, a: AddOnBenefits, submitCredits?: number)`.

- [ ] **Step 1: Viết test thất bại**

- `creatorPackError` áp cho cả `CreatorMonthly`: 0/0 không hợp lệ, 0/20 hợp lệ.
- `addOnError(0, ZERO_ADD_ON, 5)` là null; `addOnError(0, ZERO_ADD_ON, 0)` báo lỗi như cũ.
- `planDraft` của `AddOn` Creator: sửa lượt gửi duyệt gửi `submitCredits`, không gửi `addOnBenefits`. `AddOn` phụ huynh không gửi `submitCredits`.
- `planEffect`: `CreatorMonthly` → "sẽ được áp cho" như gói tháng; `AddOn` và `CreatorPack` vẫn "chỉ cộng lượt".
- Nhãn: `CreatorMonthly` là "Gói tháng nhà sáng tạo"; `CreatorPack` là "Gói nhà sáng tạo (mua một lần)"; nguồn `Cycle` là "Chu kỳ gói tháng"; nguồn `AddOn` là "Mua Gói bổ sung".

- [ ] **Step 2: Chạy để thấy test thất bại**

Run: `npx vitest run tests/unit/staff`
Expected: FAIL ở các test mới.

- [ ] **Step 3: Sửa form và nhãn**

Creator chọn được `CreatorMonthly` và `AddOn`. Ô lượt gửi duyệt hiện cho cả hai; phần hồ sơ, lượt đọc, trợ lý viết chỉ hiện với `AddOn` của phụ huynh. Giá của `CreatorMonthly` hiện "/ tháng". Gói `CreatorPack` không bật "Đang bán" được, kèm câu "Gói mua một lần đã ngừng bán, chỉ còn trong lịch sử giao dịch."

- [ ] **Step 4: Kiểm tra toàn Frontend**

Run, từ `AI_Storytelling_Frontend/src`: `npm test`; `npm run lint`; `npm run typecheck:strict`; `npx tsc --noEmit`; `npm run audit:api`; rồi `npm run build`.
Expected: tất cả PASS. Lỗi đã có sẵn trên `origin/main` thì ghi rõ và chứng minh bằng cách chạy trên `origin/main`.

Mở trang gói của phụ huynh, trang gói của Creator và màn Admin với Backend local dùng database tạm; xem ở khổ máy tính và 375 px. Không dùng database thật. Không chạy được Backend local thì báo rõ phần chưa xem.

---

### Task 10: Tài liệu và rà soát cuối (Claude làm)

**Việc này làm gì (nói dễ hiểu):** Cập nhật tài liệu theo bộ gói mới và kiểm tra lần cuối rằng code làm đúng những gì đã duyệt.

**Cần thêm / còn thiếu:**
- Đã có: hướng dẫn API gói, trang hướng dẫn test, tài liệu thiết kế gói.
- Cần thêm: giá, quyền lợi, quy tắc mới, checklist khi deploy.
- Còn thiếu / ngoài phạm vi: thực hiện deploy và chạy migration trên production (người dùng làm).

**Files:**
- Modify: `AI_Storytelling_Backend/docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`, `AI_Storytelling_Backend/docs/api/credit-token-impact-api-test-guide.html`, `docs/report5/package_design.md` (thư mục gốc SEP490)

- [ ] **Step 1: Cập nhật tài liệu**

Bảng gói, mức miễn phí, `changeType`, trường mới của quota Creator, quy tắc nâng cấp, quỹ, giải thưởng, chi phí ước tính. Trang hướng dẫn test chỉ sửa phần hướng dẫn chạy; kết quả ghi lại trước đây giữ nguyên. Mở trang trong trình duyệt, xác nhận không có lỗi console.

- [ ] **Step 2: Rà lại với bản thiết kế**

Đối chiếu từng quy tắc 1–17 và năm phản mục tiêu với diff. Tìm chữ còn sót: "không hết hạn", "Gói bổ sung", "99.000", "29.000" ở code và giao diện đang bán. Kiểm `git status` của hai repo: chỉ có file trong danh sách.

- [ ] **Step 3: Báo cáo**

Theo mẫu Created / Modified / Deleted / Tests / Notes, kèm checklist mục 11 của bản thiết kế: xem chi phí AI thật, đối chiếu bảng giá Google, kiểm giao dịch thiếu `AiCredits`, báo trước cho Creator, Backend trước rồi Frontend.
