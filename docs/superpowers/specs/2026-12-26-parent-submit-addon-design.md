# Gói bổ sung lượt gửi duyệt cho phụ huynh — Thiết kế

> **Đã bị thay thế** (2026-12-26): tính năng này đã bỏ, xem `2026-12-26-remove-parent-community-sharing-design.md`. Giữ lại làm lịch sử.

Ngày: 2026-12-26
Phạm vi: Backend (`AI_Storytelling_Backend`), Frontend (`AI_Storytelling_Frontend`), tài liệu. Không đụng ứng dụng Mobile.
Trạng thái: **người dùng đã duyệt ngày 2026-12-26** (giữ cả ba đề xuất ở mục 2), đã code trên nhánh `feat/parent-submit-addon`
Nối tiếp: `2026-12-24-parent-community-publishing-design.md`, `2026-12-25-addon-quantity-discount-design.md`, `2026-12-25-ai-addon-validity-design.md`

## 1. Lý do

- Phụ huynh có 2 lượt gửi duyệt miễn phí mỗi tháng (`PlanSettings.ParentMonthlySubmitCredits`, Admin chỉnh được). Hết lượt thì chỉ còn cách chờ tháng sau.
- Gói "Thêm lượt gửi duyệt" hiện chỉ bán cho Creator. Spec 2026-12-24 đã để việc bán cho phụ huynh ngoài phạm vi đợt đó; spec này bổ sung.
- Người dùng muốn trang gói của phụ huynh có thêm gói này và mua được theo số lượng, giống gói truyện AI.

### Mục tiêu

1. Phụ huynh đang có gói tháng mua thêm được lượt gửi duyệt, chọn số lượng, mua nhiều được giảm giá.
2. Khi hết lượt ở màn chia sẻ, phụ huynh thấy lối đi tới chỗ mua.
3. Số lượt miễn phí và số lượt mua thêm hiển thị đúng, kèm hạn dùng.
4. Admin tạo, sửa, ngừng bán gói này như các gói bổ sung khác.

### Không làm

- Không đổi thẻ lượt đọc, kể cả cách hiển thị khi đang đọc không giới hạn.
- Không đổi gói, giá và hạn dùng của Creator.
- Không đổi 2 lượt miễn phí và luật trừ, hoàn lượt.
- Không bán gói này cho phụ huynh chưa có gói tháng.
- Không gộp lượt AI và lượt gửi duyệt vào một gói mặc định.
- Không hoàn tiền phần chưa dùng.

### Phản mục tiêu

- Trả tiền để được duyệt: mua thêm lượt chỉ cho **gửi** thêm. Truyện vẫn phải qua kiểm tra an toàn và kiểm duyệt viên như mọi truyện khác, không được ưu tiên trong hàng đợi.
- Phụ huynh trả tiền rồi không dùng được vì quyền chia sẻ đang tắt.
- Màn hình ghi "lượt tháng này" cho cả lượt mua thêm có hạn dài hơn.

## 2. Điểm cần người dùng chốt

Spec viết theo cột "Đề xuất". Đổi điểm nào thì sửa đúng mục ghi ở cột cuối.

| # | Điểm | Đề xuất | Lý do | Nếu chọn khác |
|---|---|---|---|---|
| Q1 | Ai được mua | Phụ huynh đang có gói tháng | Cùng quy tắc với mọi gói bổ sung | Cho cả tài khoản miễn phí: phải tách điều kiện khóa theo từng gói và hiện phần Gói bổ sung khi chưa có gói (mục 4.2, 6.1) |
| Q2 | Hạn dùng | 90 ngày từ lúc thanh toán | Mỗi truyện chia sẻ cần 1 lượt AI để tạo tranh và giọng đọc, mà lượt AI mua thêm có hạn 90 ngày. Hai loại nên dùng được cùng nhau | Hết cùng gói tháng: bỏ mục 4.3 và trường `SubmitCreditsValidDays` |
| Q3 | Giá và mức giảm | 4.000 đ mỗi lượt, bậc giảm ở mục 4.1 (5 lượt vẫn là 19.000 đ) | 5 lượt bằng giá Creator đang mua | Chỉ đổi số trong migration và seed |

## 3. Phương án

| Phương án | Được | Mất |
|---|---|---|
| **A. Thêm một gói `AddOn` cho phụ huynh, dùng cột `SubmitCredits` có sẵn (đề xuất)** | Dùng lại luồng mua, áp gói, đối soát và mua nhiều; không thêm cột | Phải nới các quy tắc đang chặn lượt gửi duyệt với phụ huynh |
| B. Mở gói của Creator cho cả hai đối tượng | Không thêm gói | Một gói chỉ có một `Audience`; hai bên khác điều kiện mua và hạn dùng |
| C. Cộng lượt gửi duyệt vào Gói Sáng tạo | Không cần thẻ mới | Không mua được theo nhu cầu; đổi quyền lợi gói đang bán |

## 4. Quy tắc nghiệp vụ

### 4.1 Gói mặc định

| Trường | Giá trị |
|---|---|
| Tên | `Thêm lượt gửi duyệt truyện` |
| `PlanType` / `Audience` | `AddOn` / `User` |
| Một đơn vị | 1 lượt gửi duyệt |
| Giá một đơn vị | 4.000 đ |
| Tối đa mỗi lần mua | 25 lượt |
| Bậc giảm | từ 5 → 5%, từ 15 → 10%, từ 25 → 14% |

Tên phải khác `Thêm lượt gửi duyệt` của Creator vì tên gói là duy nhất trong toàn hệ thống (`EnsureUniqueNameAsync`).

| Mua | Tổng tiền | Mỗi lượt |
|---:|---:|---:|
| 1 lượt | 4.000 đ | 4.000 đ |
| 5 lượt | 19.000 đ | 3.800 đ |
| 7 lượt | 26.000 đ | 3.714 đ |
| 15 lượt | 54.000 đ | 3.600 đ |
| 24 lượt | 86.000 đ | 3.583 đ |
| 25 lượt | 86.000 đ | 3.440 đ |

Bậc cuối là 14%, không phải 15%: với 15% thì 25 lượt (85.000 đ) rẻ hơn 24 lượt (86.000 đ).

Cách tính tiền và làm tròn giữ nguyên theo `PlanRules.TotalPrice`. Giới hạn 25 lượt để một tài khoản không dồn quá nhiều truyện vào hàng đợi của kiểm duyệt viên trong một lần mua.

### 4.2 Điều kiện mua

- Giữ nguyên các điều kiện của gói bổ sung: tài khoản đã xác thực, đang có gói tháng chưa sắp hết, không có giao dịch bổ sung khác đang chờ.
- Thêm một điều kiện: gói của phụ huynh có `SubmitCredits > 0` chỉ mua được khi vai trò `User` có quyền `parent.community.publish`.
  - Danh sách gói: `IsPurchasable = false`, `LockedReason = "Chia sẻ truyện lên cộng đồng đang tạm tắt."`
  - Tạo giao dịch: 409 với cùng câu.
  - Kiểm bằng `IAccessPolicy.RoleHoldsAsync(RoleCodes.User, Permissions.Parent.CommunityPublish)`.
- Khi nhiều lý do khóa cùng đúng, báo lý do về gói tháng trước.
- Quyền bị tắt sau khi đã tạo giao dịch: tiền về vẫn cộng lượt, vì phụ huynh đã trả tiền.

### 4.3 Hạn dùng

- Lượt gửi duyệt phụ huynh mua thêm dùng được **90 ngày từ lúc thanh toán** (`PaidAt`), không phụ thuộc chu kỳ gói. Gói tháng hết trước thì lượt vẫn dùng được, vì gửi duyệt không yêu cầu gói tháng.
- Lượt gửi duyệt trong gói bổ sung của Creator vẫn hết hạn cùng chu kỳ.
- Nâng gói tháng: luật hiện có chỉ kéo dài lô có hạn ngắn hơn chu kỳ mới, không rút ngắn. Giữ nguyên.

### 4.4 Trừ và hoàn lượt

Không đổi code trừ và hoàn. `OrderForUse` dùng lô hết hạn sớm trước, nên lượt miễn phí của tháng thường được dùng trước lượt mua thêm. Nếu lô mua thêm hết hạn trước cuối tháng thì lô đó được dùng trước, có lợi cho phụ huynh.

- Gửi lại sau khi bị yêu cầu sửa: không trừ thêm.
- Rút yêu cầu khi còn chờ: hoàn về đúng lô đã trừ. Lô đã hết hạn thì lượt hoàn cũng hết hạn, như hiện nay.
- Hạn mức AI (`MyQuotaDto`) không đổi khi mua gói này.

### 4.5 Quy tắc cấu hình của Admin

- Gói `AddOn` của phụ huynh được có `SubmitCredits` từ 0 đến 100.000. Gói `Reading`, `Creative` vẫn không được có trường này.
- Gói bổ sung phải có ít nhất một quyền lợi; `SubmitCredits` được tính là một quyền lợi (`EnsureSellsSomething` đã cộng sẵn).
- Mua nhiều: gói phải bán **đúng một** trong ba loại: lượt AI, lượt đọc, lượt gửi duyệt. Gói có hồ sơ bé hoặc trợ lý viết vẫn không cho mua nhiều. Gói bổ sung của Creator vẫn giữ `MaxQuantity = 1`.
- `SubmitCredits × MaxQuantity` không vượt 100.000.
- Câu lỗi mới khi gói không được mua nhiều: `Chỉ Gói bổ sung của phụ huynh bán một loại lượt (truyện AI, lượt đọc hoặc lượt gửi duyệt) mới cho mua nhiều.`

### 4.6 Doanh thu và quỹ Creator

- Doanh thu tính vào nhóm Gói bổ sung như hiện nay.
- Gói này không góp quỹ Creator. `AddOnFundPercent` chỉ chốt khi gói có lượt đọc; giữ nguyên điều kiện đó.

## 5. Backend

Đường dẫn tính từ `src/Core/StoryPlatform.Application/Features/`, trừ khi ghi khác.

| File | Việc cần làm |
|---|---|
| `Payments/PlanRules.cs` | Thêm `ParentSubmitAddOnValidDays = 90` và `SubmitCreditsValidDays(plan, submitCredits)`, cùng dạng với `AiCreditsValidDays` |
| `Payments/Services/PaymentService.cs` | `SellsSubmitCredits` nhận `AddOn` của cả hai đối tượng; điều kiện quyền ở 4.2; `EnsureQuantityRules` theo 4.5; `UpdatePlanAsync` truyền `SubmitCredits` vào gói tạm dùng để kiểm quy tắc; trả `SubmitCreditsValidDays` |
| `Payments/Services/SubscriptionService.cs` | Nhánh `AddOn`: hạn của lô `Submit` lấy theo `PlanRules.SubmitCreditsValidDays`, null thì theo chu kỳ. Sửa chú thích "Chỉ gói của Creator bán lượt gửi duyệt" |
| `Payments/DTOs/PaymentDtos.cs` | `SubscriptionPlanDto.SubmitCreditsValidDays` (`int?`); sửa chú thích của `AddOnExpiresAt` |
| `TokenQuota/DTOs/TokenQuotaDtos.cs` | `ParentSubmitQuotaDto` thêm `PurchasedRemaining` (`int`) và `PurchasedExpiresAt` (`DateTime?`) ở cuối |
| `TokenQuota/Services/TokenQuotaService.Creator.cs` | Tính hai trường mới; đổi câu hết lượt của phụ huynh |
| `src/Core/StoryPlatform.Domain/Entities/SubscriptionPlan.cs` | Chỉ sửa chú thích của `SubmitCredits`, `MaxQuantity` |
| `src/Core/StoryPlatform.Infrastructure/Migrations/` | Migration dữ liệu `AddParentSubmitAddOn` |
| `Database/Seed/37_subscription_plans.sql` | Thêm gói Id 12, cập nhật dòng mô tả và số gói |

Lưu ý:

- `SubmitCreditsFor` giữ nguyên: ưu tiên số chốt trên giao dịch, dự phòng theo gói chỉ dành cho Creator. Giao dịch mới của phụ huynh luôn chốt `SubmitCredits = plan.SubmitCredits × quantity`, kể cả khi bằng 0.
- `PaymentReconciliationService` đã cộng `transaction.SubmitCredits` cho gói `AddOn`, không cần sửa. Giao dịch cũ có giá trị null vẫn tính là 0.
- `PurchasedRemaining` là tổng `Remaining` của các lô `Submit` có nguồn `AddOn` còn hạn. `PurchasedExpiresAt` là hạn sớm nhất trong các lô đó, null khi không có lô nào. `Remaining` vẫn là tổng tất cả, nên Frontend cũ chạy đúng.
- Câu hết lượt mới: `Bạn đã hết lượt gửi duyệt. Hãy chờ hạn mức tháng sau hoặc mua thêm lượt ở trang Nâng cấp gói.`

### Migration

- Không thêm cột. `Up` chèn gói ở 4.1 theo cách của `AddMonthlyPlanLineup`: Id lấy từ sequence, chỉ chèn khi chưa có gói chưa xóa cùng tên (không phân biệt hoa thường).
- `Down`: xóa gói khi còn đúng tên, loại, đối tượng và chưa có giao dịch nào; đã có giao dịch thì chỉ đặt `IsActive = FALSE`.
- Không sửa gói đang có và không thêm vào `HasData`.

### API

Chỉ thêm trường, không đổi đường dẫn và không bỏ trường cũ.

```json
// GET /api/v1/parent/community-stories/quota
{ "monthlyAllowance": 2, "remaining": 6, "resetsAt": "...", "purchasedRemaining": 5, "purchasedExpiresAt": "..." }
```

## 6. Frontend

Đường dẫn tính từ `src/app/`.

### 6.1 Trang gói của phụ huynh

Thứ tự thẻ: truyện AI, lượt đọc, lượt gửi duyệt, loại khác. Thẻ mới:

```
[hình]  Thêm lượt gửi duyệt
        4.000 đ mỗi lượt
        Dùng trong 90 ngày từ lúc thanh toán
        Mỗi lượt gửi một truyện cho kiểm duyệt viên. Tranh và giọng đọc tính riêng 1 lượt AI.
[ 5 lượt · Giảm 5% ] [ 15 lượt · Giảm 10% ] [ 25 lượt · Giảm 14% ]
Hoặc tự chọn                      ( − )  7 lượt  ( + )
Tổng 7 lượt
26.000 đ   (28.000 đ)   Tiết kiệm 2.000 đ
[ Mua 7 lượt gửi duyệt · 26.000 đ ]
```

Câu "Tranh và giọng đọc tính riêng 1 lượt AI" là bắt buộc: mua lượt gửi duyệt mà hết lượt AI thì vẫn chưa chia sẻ được truyện mới.

| File | Việc cần làm |
|---|---|
| `features/account/addOnText.ts` | `addOnKind` thêm `'submits'` khi gói chỉ có lượt gửi duyệt; `addOnTitle` thêm phần lượt gửi duyệt; `addOnConfirm` và `addOnValidity` ghi hạn riêng của lượt gửi duyệt |
| `features/account/addOnPrice.ts` | `withQuantity` nhân cả `submitCredits` |
| `features/account/AddOnCard.tsx` | Chữ, đơn vị và số lượt theo ba loại; dòng giải thích cho lượt gửi duyệt |
| `features/account/PlanArt.tsx` | Hình `add-submits`, ghép từ hình có sẵn (sách và tia sáng) |
| `features/account/ParentPlans.tsx` | Thứ tự thẻ; câu giới thiệu không nói sai hạn của lượt gửi duyệt |
| `types/backendContracts.ts` | `submitCreditsValidDays` |

Quy tắc câu về hạn dùng khi một gói có nhiều phần (Admin tự tạo): các phần cùng số ngày thì gộp một câu, phần còn lại ghi "hết hạn cùng gói". Gói đang bán hiện nay phải giữ nguyên câu chữ. `submitCreditsValidDays` không có (Backend cũ) thì ghi hết hạn cùng gói.

Hộp xác nhận, thanh toán và lịch sử giao dịch dùng lại, không thêm màn mới.

### 6.2 Màn chia sẻ cộng đồng

| File | Việc cần làm |
|---|---|
| `types/parentCommunity.ts` | Thêm hai trường mới, để tùy chọn cho Backend cũ |
| `features/community-share/shareState.ts` | Hàm tạo câu số lượt, dùng chung cho hai nơi dưới |
| `features/community-share/ShareList.tsx` | Dùng câu mới |
| `features/community-share/ShareSubmitStep.tsx` | Dùng câu mới; khi hết lượt thì hiện thêm liên kết "Xem gói bổ sung" tới `/app/account-payment` |

Câu số lượt:

| Trường hợp | Câu |
|---|---|
| Không có lượt mua thêm | `Còn 2 lượt gửi duyệt tháng này` (giữ nguyên) |
| Còn đúng 1 lượt mua thêm | `Còn 3 lượt gửi duyệt, gồm 1 lượt mua thêm dùng đến 26/03/2027` |
| Còn từ 2 lượt mua thêm | `Còn 6 lượt gửi duyệt, gồm 5 lượt mua thêm, sớm nhất hết hạn 26/03/2027` |
| Hết lượt | `Bạn đã hết lượt gửi duyệt. Hãy chờ đến {ngày làm mới} hoặc mua thêm lượt.` |

Từ 2 lượt trở lên ghi "sớm nhất hết hạn" vì các lượt có thể thuộc nhiều lần mua mà API chỉ trả hạn sớm nhất. Ô Truyện AI đang ghi theo cách này.

Liên kết chỉ hiện khi hết lượt và lần gửi này cần trừ lượt. Phụ huynh chưa có gói tháng vẫn thấy liên kết; trang gói sẽ hiện các gói tháng để đăng ký.

### 6.3 Trang quản lý gói của Admin

| File | Việc cần làm |
|---|---|
| `features/staff/planBenefits.ts` | `submitEditable` đúng cho gói của Creator và gói bổ sung của phụ huynh; tách `addOnEditable` khỏi `submitEditable`; `canSellMany` và `quantityError` nhận thêm lượt gửi duyệt; chip lượt gửi duyệt cho gói phụ huynh khi > 0 |
| `features/staff/CreatePlanDialog.tsx` | Hiện ô "Lượt gửi duyệt" cho gói bổ sung của phụ huynh và gửi giá trị lên |
| `features/staff/AdminSystem.tsx` | Dùng cờ mới, không thêm logic riêng |
| `features/staff/plan-settings/QuantityDiscountSection.tsx` | Chỉ sửa khi câu chữ còn nói hai loại lượt |

## 7. Trường hợp biên

| Tình huống | Kết quả |
|---|---|
| Phụ huynh chưa có gói tháng gọi thẳng API mua | 409, câu khóa hiện có |
| Creator mua gói này | 403 như hiện nay |
| Gói tháng hết hạn sau khi mua | Lượt gửi duyệt vẫn dùng đến hết 90 ngày |
| Tiền về khi gói tháng đã hết | Vẫn cộng lượt, hạn 90 ngày từ lúc thanh toán |
| Webhook và Admin xác nhận tay cùng lúc | Chỉ cộng một lần, nhờ khóa và kiểm `CreditLot.PaymentId` hiện có |
| Admin đặt hạn mức miễn phí bằng 0 | Phụ huynh vẫn gửi được bằng lượt mua thêm |
| Admin tắt quyền chia sẻ khi phụ huynh còn lượt đã mua | Không gửi được trong lúc tắt; hạn 90 ngày không được bù. Admin cần cân nhắc trước khi tắt |
| Admin sửa gói sau khi giao dịch đã tạo | Giao dịch giữ số lượt và số tiền đã chốt |
| Phụ huynh đọc không giới hạn, gói vừa có lượt đọc vừa có lượt gửi duyệt | Vẫn mua được; chỉ khóa gói chỉ có lượt đọc |
| Gói vừa có lượt AI vừa có lượt gửi duyệt | Tạo được, mua từng gói một; hai phần cùng hạn 90 ngày |
| Backend mới, Frontend cũ | Gói mới hiện ở nhóm "loại khác" với chữ chưa đầy đủ và không ghi lượt gửi duyệt trên thẻ. Nên triển khai Frontend ngay sau Backend |
| Frontend mới, Backend cũ | Không có gói mới, không có trường mới; màn hình như hiện nay |

## 8. Kiểm thử

### Backend, unit

- **Tạo và sửa gói:** gói bổ sung phụ huynh có lượt gửi duyệt được lưu; `Reading` có lượt gửi duyệt vẫn bị từ chối; mua nhiều được với gói chỉ có lượt gửi duyệt; bị từ chối khi gộp hai loại hoặc là gói của Creator; vượt 100.000 lượt bị từ chối ở cả tạo và sửa.
- **Danh sách gói:** có `SubmitCreditsValidDays = 90` cho phụ huynh, null cho Creator; khóa đúng lý do khi quyền tắt và khi chưa có gói tháng.
- **Tạo giao dịch:** mua 3 đơn vị cho `Amount = 54000`, `SubmitCredits = 15`, `DiscountPercent = 5`, `AiCredits = 0`, `AddOnFundPercent` null; quyền tắt trả 409; vượt 5 đơn vị trả 400.
- **Áp gói:** lô `Submit` có hạn `PaidAt + 90 ngày`, không tạo lô AI hay `UserAddOn`; áp hai lần chỉ cộng một lần; gói bổ sung của Creator vẫn hết hạn cùng chu kỳ; nâng gói không rút ngắn hạn.
- **Hạn mức:** `Remaining`, `PurchasedRemaining`, `PurchasedExpiresAt` đúng khi có 0, 1 và 2 lô; bỏ qua lô hết hạn; trừ lượt miễn phí trước; hết miễn phí thì trừ lượt mua thêm; rút yêu cầu hoàn đúng lô; `MyQuotaDto` không đổi.
- **Đối soát:** giao dịch chỉ có lượt gửi duyệt đã trả mà chưa có lô thì bị báo chưa áp.

**Test cũ phải đổi do quy tắc mới**, người triển khai được sửa đúng các test này:

- `PaymentServiceTests.UpdatePlan_AddOnWithSubmitCredits_ThrowsAndPlanUnchanged`: thay bằng test xác nhận gói bổ sung phụ huynh nhận `SubmitCredits`.
- Hằng câu lỗi mua nhiều trong `PaymentServiceTests`: đổi sang câu ở 4.5.
- `TokenQuotaServiceParentShareTests` và `ParentCommunityModerationApiTests`: đổi câu hết lượt sang câu ở mục 5.
- `SubscriptionPostgresTests.Migration_ConvertsLeftoverPersonalQuotaToLegacyLots_AndSeedsNewPlans`: danh sách gói có thêm Id 12, gói tạo sau đó có Id 13.
- Test Frontend của `ShareSubmitStep` nếu so nguyên văn câu hết lượt: đổi sang câu ở 6.2.

Test cũ khác bị hỏng thì dừng và báo, không tự sửa.

### Backend, integration

- Luồng đầy đủ trên API: có gói tháng, mua, xác nhận trả tiền, `GET /quota` tăng đúng số lượt.
- PostgreSQL: chạy migration trên DB có sẵn dữ liệu thì thêm đúng một gói và không đổi gói Creator; có gói trùng tên thì không thêm; `Down` xử lý đúng cả gói chưa bán và đã bán.

### Frontend

- `addOnPrice`, `addOnText`: nhân số lượng, tên, hạn dùng của lượt gửi duyệt; câu chữ của gói AI và gói đọc không đổi.
- Thẻ mới: mức gợi ý 5, 15, 25 lượt; tổng tiền; gửi đúng `quantity`; trạng thái khóa hiện lý do.
- `shareSubmitStep`, `communityShareWorkspace`: các câu ở 6.2; liên kết chỉ hiện khi hết lượt; thiếu trường mới vẫn chạy.
- `adminPlanQuantity`, `adminPlanAddOnBenefits`: tạo và sửa gói bổ sung phụ huynh có lượt gửi duyệt.

### Lệnh kiểm chứng

- Backend: `dotnet build`, rồi `dotnet test` cho UnitTests và IntegrationTests.
- Frontend, trong `src/`: `npm run typecheck:strict`, `npm run lint`, `npm test`, `npm run build`.

## 9. Tài liệu cần cập nhật

- `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`: mục 1, 2, 3, 10.1 (R8 và quy tắc mua nhiều), 10.5.
- `docs/PARENT_COMMUNITY_PUBLISHING_API_GUIDE.md`: `GET /quota` và câu hết lượt.
- `docs/api/parent-community-publishing-api-test-guide.html`: thêm bước mua lượt.
- `docs/superpowers/specs/2026-12-24-parent-community-publishing-design.md`: ghi chú phần "không bán gói lượt gửi duyệt" đã được spec này thay thế.

Claude cập nhật tài liệu; Codex không sửa.

### Quyết định khi triển khai (2026-12-26)

- `StartupSeedPostgresTests` đếm số gói sau migration: đổi 11 thành 12 vì migration mới thêm một gói. Test này không có tên trong plan.
- Màn chia sẻ trên điện thoại: nhãn số lượt xuống dòng và câu báo chiếm một hàng riêng (`community-share.css`), vì câu mới dài hơn màn 375px.

### Đổi sang bán từng lượt (2026-12-26, sau khi deploy)

Người dùng yêu cầu vừa mua theo phần vừa mua lẻ. Bản đầu bán theo phần 5 lượt nên chỉ chọn được 5, 10, 15, 20 hoặc 25.

- Một đơn vị thành 1 lượt; 5, 15 và 25 lượt thành ba bậc giảm giá, cũng là ba nút chọn nhanh. Không đổi API và giao diện.
- Migration `SellParentSubmitCreditsSingly` đổi gói đã bán trên production. Chỉ đổi khi gói còn đúng giá trị mặc định cũ; Admin đã chỉnh thì giữ nguyên.
- Lượt đã mua và giao dịch đang chờ không đổi, vì số tiền và số lượt đã chốt trên giao dịch.

## 10. Ràng buộc triển khai

- Tạo nhánh riêng từ `main` ở cả hai repo. `main` của cả hai repo đã có phần mua theo số lượng (kiểm ngày 2026-12-26).
- Ngày 2026-12-26, thư mục làm việc của cả hai repo đang có thay đổi chưa commit của việc "3 cấu hình hệ thống", trong đó có `SubscriptionService.cs`. Phải đợi việc đó commit xong hoặc làm trong worktree riêng, không trộn hai việc.
- Thứ tự triển khai: Backend và migration trước, Frontend ngay sau.
- Không nới lỏng kiểm tra an toàn, kiểm thông tin cá nhân hay bước duyệt của kiểm duyệt viên.
