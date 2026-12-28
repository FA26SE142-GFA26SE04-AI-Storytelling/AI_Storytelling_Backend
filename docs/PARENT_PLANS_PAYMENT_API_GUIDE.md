# Gói và thanh toán cho phụ huynh — Hướng dẫn tích hợp API (Luồng 2, đợt 1)

Cập nhật: 27/12/2026 (giá các gói có lượt AI và gói Thêm hồ sơ bé, thiết kế [2026-12-27-ai-plan-pricing-2027-design.md](superpowers/specs/2026-12-27-ai-plan-pricing-2027-design.md)); 25/12/2026 (bộ gói tháng mới, migration `AddMonthlyPlanLineup`, thiết kế [2026-12-25-plan-price-update-design.md](superpowers/specs/2026-12-25-plan-price-update-design.md)). Thiết kế gốc: [2026-11-10-parent-plans-payment-design.md](superpowers/specs/2026-11-10-parent-plans-payment-design.md).
Cần áp migration `AddSubscriptionCyclesAndCreditLots` trên môi trường đích trước khi dùng.

Tài liệu này thay cho các mô tả `Payment` và `TokenQuota` trong
[API_FRONTEND_ACTOR_FLOWS.md](API_FRONTEND_ACTOR_FLOWS.md). Mọi response dùng envelope `ApiResponse` chung.

## 1. Mô hình gói

| Id | Tên | `planType` | Giá | `aiCredits` | Ghi chú |
|---|---|---|---|---|---|
| 1 | Personal | `Legacy` | 49.000 đ | 50 | Đã xóa mềm cùng các giao dịch của nó; lượt đã cấp vẫn giữ |
| 2 | Gói Đọc | `Reading` | 49.000 đ / tháng | 0 | Không có lượt AI |
| 3 | Gói Sáng tạo | `Creative` | 149.000 đ / tháng (129.000 đ và 3 lượt trước 27/12/2026) | 2 | Lượt cấp mỗi chu kỳ, không cộng dồn |
| 4 | Thêm truyện AI | `AddOn` | 69.000 đ (45.000 đ trước 27/12/2026) | 1 | Chỉ mua khi đang có gói; mua 1–20 đơn vị một lần, giảm 3% từ 3, 5% từ 5, 8% từ 10; lượt AI dùng trong 90 ngày từ lúc thanh toán (từ 25/12/2026). Gói bổ sung còn cộng được hồ sơ trẻ, lượt đọc thư viện, trợ lý viết (mục 10.5) |
| 6 | Gói Đọc Gia đình | `Reading` | 89.000 đ / tháng | 0 | 120 lượt đọc, 6 hồ sơ trẻ |
| 9 | Thêm lượt đọc | `AddOn` | 19.000 đ | 0 | +20 lượt đọc thư viện trong chu kỳ; mua 1–10 đơn vị một lần, giảm 5% từ 3, 10% từ 5; có góp quỹ Creator (mục 6.1) |
| 13 | Thêm hồ sơ bé | `AddOn` | 19.000 đ | 0 | +1 hồ sơ trẻ trong chu kỳ; mỗi lần mua 1 đơn vị, không giảm giá (từ 27/12/2026) |
| 12 | Thêm lượt gửi duyệt truyện | `AddOn` | 4.000 đ | 0 | **Ngừng bán.** Tính năng chia sẻ truyện lên cộng đồng của phụ huynh đã bỏ; migration `RemoveParentCommunitySharing` đặt `isActive = false` cho mọi Gói bổ sung của phụ huynh có `submitCredits > 0`. Không xóa vì giao dịch cũ còn tham chiếu |

Gói của Creator (Id 5, 7, 8, 10, 11) ở mục 8. Id trên là của dữ liệu seed; database đã có gói do Admin tạo thì Id gói mới có thể khác,
nên client không ghi cứng Id. Giao dịch đã tạo trước khi đổi giá giữ giá và số lượt đã chốt.

- Tài khoản không có gói còn hiệu lực ở mức **Miễn phí**. Tài khoản phụ huynh có hồ sơ trẻ Active đầu tiên được cấp
  **1 lượt dùng thử**, một lần duy nhất, không hết hạn.
- Chu kỳ dài 1 tháng tính từ lúc giao dịch Paid (UTC).
- Lượt AI được trừ ngay khi gửi yêu cầu tạo truyện (chưa có giữ – trả lượt). Lô sắp hết hạn được dùng trước.

## 2. Endpoint

### GET /api/v1/Payment/plans — đăng nhập

Trả các gói đang bán (không gồm `Legacy`).

```json
[
  { "id": 2, "name": "Gói Đọc", "planType": "Reading", "priceVnd": 49000, "aiCredits": 0, "isPurchasable": true, "lockedReason": null, "changeType": "New" },
  { "id": 3, "name": "Gói Sáng tạo", "planType": "Creative", "priceVnd": 149000, "aiCredits": 2, "isPurchasable": true, "lockedReason": null, "changeType": "New" },
  { "id": 9, "name": "Thêm lượt đọc", "planType": "AddOn", "priceVnd": 19000, "aiCredits": 0, "isPurchasable": false, "changeType": null,
    "lockedReason": "Hãy đăng ký Gói Đọc hoặc Gói Sáng tạo trước khi mua Gói bổ sung.",
    "addOnBenefits": { "childProfiles": 0, "libraryStories": 20, "writingAssistPerDay": 0 }, "addOnExpiresAt": null, "aiCreditsValidDays": null,
    "maxQuantity": 10, "quantityDiscounts": [{ "minQuantity": 3, "discountPercent": 5 }, { "minQuantity": 5, "discountPercent": 10 }] }
]
```

Gói tháng xếp trước gói bổ sung, rồi theo giá. Bổ sung 25/12/2026, trường `changeType` cho biết mua gói đó là gì so với gói đang dùng:

| `changeType` | Khi nào | Hiệu lực |
|---|---|---|
| `New` | Chưa có gói đang dùng | Ngay khi Paid |
| `Renew` | Cùng gói | Nối sau chu kỳ cuối (trừ khi mở sớm, mục 4.1) |
| `Upgrade` | Gói loại `Reading` lên `Creative`, hoặc gói khác cùng loại có giá cao hơn | Ngay khi Paid, ngày còn lại không quy đổi |
| `Switch` | Các trường hợp đổi gói còn lại | Nối sau chu kỳ cuối (trừ khi mở sớm, mục 4.1) |
| `null` | Gói `AddOn` | Cộng vào chu kỳ đang dùng |

Thay đổi so với bản cũ: bỏ `quotaAmount`; thêm `planType`, `aiCredits`, `isPurchasable`, `lockedReason`.

Bổ sung 12/12/2026 (chỉ có ở gói `AddOn`, gói khác trả `null`):

| Trường | Ý nghĩa |
|---|---|
| `addOnBenefits.childProfiles` | Số hồ sơ trẻ cộng thêm |
| `addOnBenefits.libraryStories` | Số lượt đọc thư viện cộng thêm vào hạn mức của chu kỳ đang dùng |
| `addOnBenefits.writingAssistPerDay` | Số lượt trợ lý viết cộng thêm mỗi ngày |
| `addOnExpiresAt` | Ngày các phần cộng thêm hết hạn cùng chu kỳ (UTC) = ngày kết thúc chu kỳ đang dùng; lượt AI của phụ huynh theo `aiCreditsValidDays`. `null` khi chưa mua được |
| `aiCreditsValidDays` | Từ 25/12/2026. Số ngày dùng được của lượt AI mua thêm, tính từ lúc thanh toán: `90` với Gói bổ sung của phụ huynh có `aiCredits > 0`. `null` với mọi gói khác, gồm gói bổ sung của Creator (lượt vẫn hết hạn cùng chu kỳ) |
| `submitCreditsValidDays` | Luôn `null` với gói đang bán: Gói bổ sung của phụ huynh không còn lượt gửi duyệt |

Lượt AI cộng thêm vẫn là `aiCredits`. Khi chu kỳ đang dùng còn không quá 15 phút (`EndAt <= now + 15 phút`), Gói bổ sung có
`isPurchasable = false` và `lockedReason = "Chu kỳ hiện tại sắp kết thúc. Hãy gia hạn gói trước khi mua Gói bổ sung."`
Mục đích là không để tiền về sau khi chu kỳ đã hết.

Mua theo số lượng (bổ sung 25/12/2026, có ở mọi gói):

| Trường | Ý nghĩa |
|---|---|
| `maxQuantity` | Số đơn vị tối đa mỗi lần mua. Một đơn vị là toàn bộ lượt ghi trên gói (1 truyện AI hoặc 20 lượt đọc). `1` = chỉ mua từng đơn vị |
| `quantityDiscounts[]` | Bậc giảm giá tăng dần: mua từ `minQuantity` đơn vị thì giảm `discountPercent` phần trăm. Rỗng = không giảm |

Tổng tiền: `priceVnd × quantity`; nếu có giảm thì trừ phần trăm rồi làm tròn xuống nghìn đồng. Ví dụ 5 truyện AI:
69.000 × 5 giảm 5% = 327.000 đ. Client chỉ tính để hiển thị, số phải trả luôn là `amount` của giao dịch.

### POST /api/v1/Payment/transactions — role `User`

Body `{ "planId": 3 }`, hoặc `{ "planId": 4, "quantity": 5 }` để mua nhiều đơn vị (từ 25/12/2026; bỏ trống `quantity` là 1). Trả 201 với `PaymentTransactionDto` (Pending, hết hạn sau 15 phút, có `qrCodeUrl`).

| Tình huống | HTTP |
|---|---|
| Gói không tồn tại | 404 |
| Gói ngừng bán hoặc là gói `Legacy` | 400 |
| Người gọi không phải role `User` | 403 |
| Mua Gói Đọc / Gói Sáng tạo khi đang có một giao dịch gói Pending còn hạn | 409 |
| Mua Add-on khi không có gói còn hiệu lực | 409 |
| Mua Add-on khi đang có một giao dịch Add-on Pending còn hạn | 409 |
| Mua Add-on khi chu kỳ đang dùng còn không quá 15 phút (bổ sung 12/12/2026) | 409, "Chu kỳ hiện tại sắp kết thúc. Hãy gia hạn gói trước khi mua Gói bổ sung." |
| `quantity` nhỏ hơn 1 hoặc lớn hơn `maxQuantity` của gói (gói không cho mua nhiều có tối đa là 1) | 400, "Số lượng phải từ 1 đến {maxQuantity}." |

Từ 12/12/2026, giao dịch chốt quyền lợi của gói lúc tạo: Gói Đọc / Gói Sáng tạo chốt số hồ sơ, quyền sao chép lộ trình mẫu,
đọc to mỗi tháng và trợ lý viết mỗi ngày (cờ `BenefitsSnapshotted = true`); Gói bổ sung chốt 3 phần cộng thêm. Admin sửa gói
sau đó không ảnh hưởng giao dịch đã tạo. Từ 25/12/2026 giao dịch chốt thêm số lượng, mức giảm và tổng số lượt đã nhân số lượng;
cả lần mua là một lô lượt, cùng một ngày hết hạn. Giao dịch tạo trước ngày này (`BenefitsSnapshotted = false`) vẫn đọc quyền lợi từ gói.

Giao dịch gói và giao dịch Add-on được tính riêng: có thể cùng lúc có một giao dịch gói và một giao dịch Add-on Pending.

### GET /api/v1/Payment/transactions/me?pageIndex=1&pageSize=20 — đăng nhập

Lịch sử giao dịch của chính người gọi, mới nhất trước. `pageSize` tối đa 50. Trả `PagedResult<PaymentTransactionDto>`
(`items`, `pageIndex`, `pageSize`, `totalCount`, `totalPages`, `hasPreviousPage`, `hasNextPage`).

`PaymentTransactionDto`: `id`, `planId`, `planName`, `planType`, `amount`, `transactionCode`, `qrCodeUrl`, `status`,
`createdAt`, `expiresAt`, `paidAt`, `sepayTransactionId`; từ 25/12/2026 thêm `quantity` và `discountPercent` (giao dịch cũ: `1` và `0`).

- `status`: `Pending`, `Paid`, `Expired`, `MismatchAmount`. Giao dịch Pending đã quá `expiresAt` được trả là `Expired`
  ngay cả khi worker chưa quét.
- `qrCodeUrl` chỉ có khi giao dịch Pending còn hạn; các trường hợp khác là `null`.
- Màn hình QR gọi lại endpoint này để biết giao dịch đã `Paid` hay chưa.
- `MismatchAmount`: hiển thị "đang chờ quản trị viên xử lý"; phụ huynh không cần chuyển lại.

### GET /api/v1/TokenQuota/me — role `User`

```json
{
  "plan": { "planType": "Creative", "planName": "Gói Sáng tạo", "startAt": "2026-11-10T03:00:00Z", "endAt": "2026-12-10T03:00:00Z" },
  "nextPlan": null,
  "trialCredits": 0,
  "cycleCredits": 4,
  "addOnCredits": 2,
  "addOnCreditsExpiresAt": "2027-02-13T03:00:00Z",
  "otherCredits": 0,
  "totalRemaining": 6,
  "benefits": {
    "tier": "Gói Sáng tạo",
    "planId": 3,
    "maxChildProfiles": 4,
    "weeklyNewLibraryStories": null,
    "libraryLimitRule": "Opens",
    "newLibraryStoriesPeriod": "Cycle",
    "newLibraryStoriesPeriodStart": "2026-11-10T03:00:00Z",
    "newLibraryStoriesResetsAt": "2026-12-10T03:00:00Z",
    "canCopyRoadmapTemplates": true,
    "readAloudPerMonth": 60,
    "writingAssistPerDay": 20
  },
  "newLibraryStoriesThisWeek": 2,
  "newLibraryStoriesUsed": 5,
  "writingAssistsToday": 0
}
```

- `plan` là `null` khi ở mức Miễn phí. `nextPlan` là chu kỳ đã thanh toán trước (gia hạn sớm hoặc hạ gói), bắt đầu khi
  chu kỳ hiện tại kết thúc.
- `addOnCreditsExpiresAt` (từ 25/12/2026): hạn sớm nhất (UTC) trong các lượt AI mua thêm còn dùng được; `null` khi không còn lượt nào.
- `otherCredits`: lượt còn dư chuyển từ gói Personal cũ, không hết hạn.
- `newLibraryStoriesUsed` đếm mức đã dùng trong kỳ theo `benefits.libraryLimitRule` (`Opens`, `Reads` hoặc `NewStories`).
  `newLibraryStoriesThisWeek` vẫn đếm số truyện thư viện mở lần đầu trong tuần Việt Nam.

### GET /api/v1/TokenQuota/child/{childProfileId} — đăng nhập (giữ tạm)

Vẫn trả `TokenQuotaStatusDto` cho màn Trang chủ và Studio. Lượt tính theo tài khoản chủ hồ sơ: `isUnlimited = false`,
`remaining` = `quotaLimit` = tổng lượt còn lại, `quotaUsed = 0`, `periodEnd` = ngày kết thúc gói (nếu có).

### Tạo truyện AI khi hết lượt

`POST /api/v1/AIStoryInput/...` trả **409** với thông báo
"Bạn đã hết lượt tạo truyện AI. Hãy mua thêm lượt hoặc chọn gói có truyện AI." Content Creator không bị kiểm tra.

### Webhook và Admin (không đổi đường dẫn)

- `POST /api/v1/Payment/webhook/sepay` — SePay gọi; giao dịch Pending còn hạn (`expiresAt` > thời điểm nhận) và đúng số tiền thì Paid
  và áp gói theo loại; sai số tiền thì `MismatchAmount`.
  - Tiền tới khi giao dịch đã quá `expiresAt` (Pending chưa bị worker quét, hoặc đã `Expired` trong vòng 7 ngày kể từ hạn): giao dịch
    chuyển / giữ `Expired`, **không áp gói**, ghi audit log `PaymentLateTransfer` (số tiền nhận, số tiền cần, mã tham chiếu SePay).
    Admin lọc nhật ký hoạt động theo action này, đối chiếu sao kê rồi dùng mark-paid. Webhook vẫn trả 200.
  - Khách chuyển thêm tiền cho giao dịch đã `Paid` hoặc `MismatchAmount` (trong vòng 7 ngày kể từ hạn): giữ nguyên trạng thái, không
    áp gói, ghi audit log `PaymentExtraTransfer` (số tiền nhận, số tiền cần, mã tham chiếu mới và mã tham chiếu đầu). Cùng mã tham
    chiếu với khoản đầu là SePay gửi lại webhook nên không ghi.
  - Tiền tới sau 7 ngày kể từ hạn: bị bỏ qua, không ghi log.
- `GET /api/v1/Payment/mismatched`, `POST /api/v1/Payment/transactions/{id}/mark-paid` — Admin; mark-paid áp gói như webhook.

### Đã gỡ

`POST /api/v1/TokenQuota/config` và `GET /api/v1/TokenQuota/config`. Bảng `token_quota_configs` còn giữ dữ liệu nhưng
không còn được đọc. Admin cấp / điều chỉnh lượt cho từng tài khoản: xem mục 5.2.

## 3. Quy tắc áp gói khi Paid

| Gói mua | Tình trạng lúc Paid | Kết quả |
|---|---|---|
| Gói Đọc / Gói Sáng tạo | Chưa có gói hoặc gói đã hết | Chu kỳ mới 1 tháng từ lúc Paid; cấp số lượt AI đã chốt trên giao dịch (Gói Sáng tạo hiện là 3) |
| Gói Sáng tạo khi đang có gói loại `Reading`, hoặc gói khác cùng loại giá cao hơn (Gói Đọc lên Gói Đọc Gia đình) | Đang có gói | Nâng gói ngay: chu kỳ mới 1 tháng; ngày còn lại không quy đổi; lượt chưa dùng của chu kỳ cũ vẫn dùng được tới ngày hết hạn ban đầu; phần mua thêm còn hiệu lực chuyển sang chu kỳ mới, riêng lượt AI có hạn muộn hơn ngày kết thúc chu kỳ mới thì giữ hạn cũ |
| Gói Đọc | Đang có Gói Đọc **đã hết lượt đọc thư viện** của chu kỳ | Kích hoạt ngay (mục 4.1): chu kỳ cũ `Superseded`, chu kỳ vừa mua chạy 1 tháng từ lúc Paid với hạn mức của giao dịch mới |
| Các trường hợp khác khi đang có gói | Gia hạn sớm khi còn lượt, hạ Gói Sáng tạo xuống Gói Đọc | Chu kỳ kế tiếp nối ngay sau chu kỳ cuối đã trả; lượt hiện tại không đổi |
| Add-on | Đang có gói | Cộng phần đã chốt trên giao dịch. Lượt AI của phụ huynh dùng trong 90 ngày từ lúc Paid (giao dịch cũ có lượt gửi duyệt vẫn được ghi nhận cùng hạn này); các phần khác và Add-on của Creator hết hạn cùng ngày kết thúc chu kỳ |
| Add-on | Gói vừa hết lúc tiền về | Cộng phần đã chốt trên giao dịch. Lượt AI của phụ huynh dùng trong 90 ngày từ lúc Paid (giao dịch cũ có lượt gửi duyệt vẫn được ghi nhận cùng hạn này); các phần khác và Add-on của Creator dùng trong 1 tháng từ lúc Paid |
| Add-on có phần cộng thêm (từ 12/12/2026) | Bất kỳ | Ngoài lượt AI, tạo một dòng `user_add_ons` với số chốt trên giao dịch, hết hạn cùng chu kỳ (không theo hạn 90 ngày của lượt AI); vòng đời ở mục 10.5. Add-on chỉ có lượt AI không tạo dòng này |

Một giao dịch chỉ được áp một lần: webhook gửi lại hoặc mark-paid sau đó không tạo thêm chu kỳ hay lượt.
Áp gói lỗi thì giao dịch vẫn Paid và có audit `PaymentCreditFailed`; Admin xử lý ở mục 5.3.

## 4. Chu kỳ và thông báo

Worker `SubscriptionCycleWorker` chạy mỗi 15 phút (`Payments:SubscriptionCycleWorker:IntervalMinutes`):

- Gói quá ngày kết thúc mà không gia hạn → về mức Miễn phí. Lượt chu kỳ và phần mua thêm của chu kỳ cũ hết hạn; riêng lượt AI mua thêm của phụ huynh vẫn dùng được tới hết hạn riêng (90 ngày từ lúc Paid).
- Chu kỳ đã gia hạn sớm đến ngày bắt đầu → kích hoạt; Gói Sáng tạo được cấp 4 lượt mới.
- Gói còn không quá 3 ngày và chưa gia hạn → thông báo `SubscriptionExpiring` (type 32), mỗi chu kỳ một lần.
  Payload: `{ "subscriptionId": 12, "planName": "Gói Sáng tạo", "endAt": "2026-12-10T03:00:00Z" }`.

### 4.1 Kích hoạt sớm khi hết lượt đọc thư viện (bổ sung 30/11/2026)

Khi chu kỳ `Active` có giới hạn lượt đọc thư viện theo chu kỳ (Gói Đọc) **đã dùng hết lượt**, gồm cả hạn mức riêng do Admin
đặt, và tài khoản **có chu kỳ `Scheduled`** đã thanh toán, thì chu kỳ chờ sớm nhất được kích hoạt ngay:

- chu kỳ đang chạy chuyển `Superseded`;
- chu kỳ chờ chuyển `Active`, `startAt` = lúc kích hoạt, `endAt` = lúc kích hoạt + 1 tháng; lượt đọc thư viện đếm lại từ 0
  theo hạn mức của giao dịch đó;
- các chu kỳ chờ còn lại dời nối tiếp; lượt AI của chu kỳ được cấp một lần.

Hệ thống xét ở hai thời điểm:

1. Khi giao dịch gia hạn Gói Đọc chuyển Paid (mục 3).
2. Khi trẻ gọi `POST /child/reading/sessions` mở truyện thư viện mà vừa chạm giới hạn. Nếu kích hoạt được, phiên đọc
   được tạo bình thường thay vì trả 403. Nhờ vậy, chu kỳ đã mua trước khi có luật này cũng tự kích hoạt ở lần mở truyện
   kế tiếp.

Chu kỳ còn lượt thì không kích hoạt: gia hạn sớm vẫn nối sau, không mất ngày. Gói không giới hạn lượt thì không
áp dụng. Gói Sáng tạo có hạn mức (từ 08/12/2026, 100 lượt/chu kỳ) dùng thời điểm 2: lúc giao dịch gia hạn chuyển
Paid, code hiện chỉ xét kích hoạt ngay với Gói Đọc. Thao tác dùng khóa tài khoản chung với luồng mở truyện và luồng thanh toán, nên không kích hoạt hai lần.

Thông báo `PaymentConfirmed` (type 17) được gửi sau khi đã áp gói, nên tải lại `TokenQuota/me` ngay khi nhận là có số mới.

## 5. Admin (bổ sung 10/11/2026)

Thiết kế: [2026-11-10-admin-plans-payment-design.md](superpowers/specs/2026-11-10-admin-plans-payment-design.md).
Cần thêm migration `AddCreditAdjustmentsAndReconciliationExceptions`. Mọi endpoint trong mục này chỉ cho role
`Administrator` (người khác nhận 403).

### 5.1 Xem và xác nhận tay giao dịch

`GET /api/v1/Payment/admin/transactions?pageIndex=1&pageSize=20&status=Pending&search=abc`

- `status` (tuỳ chọn): `Pending`, `Paid`, `Expired`, `MismatchAmount`; giá trị khác → 400.
- `search` (tuỳ chọn): khớp một phần mã giao dịch, email hoặc tên đăng nhập người mua, không phân biệt hoa thường.
- `pageSize` tối đa 100. Mới nhất trước.
- Mỗi dòng là `PaymentTransactionDto` cộng `payerUserId`, `payerEmail`, `payerName`. Khác với lịch sử của phụ huynh,
  `status` và `qrCodeUrl` là giá trị đang lưu: giao dịch Pending quá hạn mà worker chưa quét vẫn hiện `Pending`.

Khi SePay chưa gọi webhook về được, Admin tìm giao dịch ở đây rồi gọi
`POST /api/v1/Payment/transactions/{id}/mark-paid` (nhận mọi giao dịch chưa Paid). Gói được áp y như webhook.

### 5.2 Cấp hoặc trừ lượt cho một tài khoản (UC-L2-08)

`POST /api/v1/TokenQuota/admin/adjustments` — body `{ "userId": 12, "amount": 3, "reason": "Bù lỗi sinh truyện" }`

- `amount` dương là cấp, âm là trừ. Lượt được cấp không hết hạn và nằm trong `otherCredits` của `GET TokenQuota/me`.
- Trừ lượt lấy từ lô sắp hết hạn trước.

| Tình huống | HTTP |
|---|---|
| `reason` rỗng hoặc dài quá 500 ký tự; `amount = 0` | 400 |
| Tài khoản không phải phụ huynh (role `User`) | 400 |
| Trừ nhiều hơn số lượt còn lại | 400, không đổi gì |
| Không tìm thấy tài khoản | 404 |

Response `CreditAdjustmentDto`: `id`, `userId`, `amount`, `reason`, `adminId`, `adminName`, `createdAt`,
`totalRemainingAfter`. Mỗi lần điều chỉnh ghi audit `CreditAdjusted` và gửi phụ huynh thông báo `CreditAdjusted`
(nhóm `account`, payload `{ amount, totalRemaining, reason }`); phụ huynh đọc được `reason`.

`GET /api/v1/TokenQuota/admin/adjustments?userId=12&pageIndex=1&pageSize=20` — lịch sử, mới nhất trước; bỏ `userId` để
xem mọi tài khoản. `totalRemainingAfter` là `null` trong danh sách.

`GET /api/v1/TokenQuota/admin/users/{userId}` — gói và lượt của một tài khoản, cùng dạng với `GET TokenQuota/me`.

### 5.3 Giao dịch đã trả tiền nhưng chưa được áp gói (UC-L2-13)

Worker (mỗi 15 phút) tìm giao dịch `Paid` đã quá 5 phút mà chưa có chu kỳ (Gói Đọc, Gói Sáng tạo), hoặc chưa có lô lượt
lẫn phần cộng thêm (Add-on, Gói Creator, kể cả gói 0 lượt AI) và tạo một ngoại lệ `Open`. Worker không tự áp gói. Tài khoản đã xoá được bỏ qua.

`GET /api/v1/Payment/admin/reconciliation?status=Open&pageIndex=1&pageSize=20` — mặc định `Open`; `status` khác
`Open` / `Resolved` → 400. Mỗi dòng: `id`, `status`, `reason`, `createdAt`, `resolvedAt`, `resolvedByName`,
`transaction` (dạng ở mục 5.1). `reason` là nội dung audit `PaymentCreditFailed` gần nhất, hoặc `NotApplied`.

`POST /api/v1/Payment/admin/reconciliation/{id}/resolve`

| Tình huống | Kết quả |
|---|---|
| Áp lại gói thành công, hoặc gói đã được áp từ trước | 200, ngoại lệ thành `Resolved`, audit `PaymentReconciliationResolved`; không cộng hai lần |
| Ngoại lệ đã `Resolved` | 409 |
| Áp lại gói vẫn lỗi | 409, ngoại lệ giữ `Open`, `reason` được cập nhật |

### 5.4 Quản lý gói (Luồng 5, 5a)

`GET /api/v1/Payment/admin/plans` — mọi gói, gồm gói tắt bán và gói `Legacy`: `id`, `name`, `planType`, `priceVnd`,
`aiCredits`, `isActive`, từ 12/12/2026 `addOnBenefits` (chỉ gói `AddOn`), từ 25/12/2026 `maxQuantity` và `quantityDiscounts`.

`PUT /api/v1/Payment/admin/plans/{id}` — body `{ "name": "Gói Sáng tạo", "priceVnd": 109000, "aiCredits": 5, "isActive": true }`

- 400 khi: tên rỗng hoặc quá 150 ký tự; `priceVnd <= 0`; `aiCredits < 0`; bật bán gói `Legacy`; vi phạm R2–R9 (mục 10.1).
- 409 khi tên trùng gói khác (R1).
- Không đổi được loại gói. Tạo gói mới và quyền lợi của gói: xem mục 10.
- Số tiền, số lượt và hạn mức thư viện chỉ thay đổi với giao dịch tạo sau khi lưu.
- Gói tắt bán biến mất khỏi `GET Payment/plans` và không mua được nữa. Ghi audit `SubscriptionPlanUpdated`.

## 6. Thống kê doanh thu và tài khoản cho Admin (F-15, F-16, bổ sung 10/11/2026)

Cần thêm migration `AddCreditUsagesAndRevenueSnapshot`. Các endpoint `admin/...` chỉ cho role `Administrator`.

**Kỳ báo cáo** tính trọn ngày theo UTC và gồm cả ngày `periodEnd`: gửi `2026-11-01` và `2026-11-30` là từ 00:00 ngày 01
đến hết ngày 30. `periodEnd` trước `periodStart` → 400.

### 6.1 Xem doanh thu của một kỳ bất kỳ

`GET /api/v1/BusinessReport/admin/revenue?periodStart=2026-11-01&periodEnd=2026-11-30` — tính trực tiếp, không cần tạo báo cáo.

| Trường | Ý nghĩa |
|---|---|
| `totalRevenueVnd`, `paidTransactionCount` | Chỉ giao dịch `Paid`, theo `paidAt`, dùng số tiền lưu trên giao dịch (đổi giá gói về sau không ảnh hưởng) |
| `transactionsByStatus` | `paid` đếm theo `paidAt`; `pending`, `expired`, `mismatchAmount` đếm theo thời điểm tạo giao dịch |
| `revenueByPlan[]` | Mỗi gói có giao dịch Paid trong kỳ: `planId`, `planName`, `planType`, `transactionCount`, `revenueVnd` |
| `revenueByPlanType[]` | Luôn có `Reading`, `Creative`, `AddOn`, `CreatorMonthly`, `CreatorPack` (kể cả khi bằng 0); thêm `Legacy` nếu có |
| `buyingParents` | Số phụ huynh có ít nhất một giao dịch Paid trong kỳ |
| `repeatBuyingParents` | Trong số đó, người tính đến cuối kỳ đã có từ 2 giao dịch Paid |
| `manuallyMarkedPaidCount`, `manuallyMarkedPaidRevenueVnd` | Giao dịch do Admin xác nhận tay: đã nằm trong doanh thu, đếm riêng |
| `creditsGranted`, `creditsGrantedBySource[]` | Tổng lượt của các lô được cấp trong kỳ, tách theo nguồn (`Trial`, `Cycle`, `AddOn`, `AdminAdjust`, `Legacy`) |
| `creditsUsed` | Tổng lượt bị trừ trong kỳ (tạo truyện AI và Admin trừ), theo bảng `credit_usages` |
| `readingFundRate`, `creativeFundRate`, `creatorFundVnd` | Quỹ Creator của kỳ (cập nhật 08/12/2026): phần trích quỹ (mặc định 30% Gói Đọc, 20% Gói Sáng tạo; từ 27/12/2026 theo `CycleFundPercent` chốt trên giao dịch lúc mua gói) của mỗi giao dịch Paid **chia đều theo thời gian chu kỳ gói**, kỳ chỉ nhận phần của những ngày nằm trong kỳ; cộng mọi gói rồi làm tròn xuống một lần. Gói của Creator không tính. Từ 25/12/2026, gói bổ sung của phụ huynh có bán lượt đọc góp quỹ theo `AddOnFundPercent` chốt trên giao dịch (tỷ lệ Gói Đọc nếu không kèm lượt AI, tỷ lệ Gói Sáng tạo nếu có), tính trọn vào ngày trả tiền; gói bổ sung khác và giao dịch trước đó để `null`, không góp. Khác các trường doanh thu ở trên, trường này không tính theo `PaidAt` (xem mục 7.2). Từ 09/12/2026, ngày thuộc kỳ đã chốt lấy đúng quỹ đã lưu lúc chốt (kỳ chỉ nằm một phần trong khoảng xem thì chia theo số ngày); chỉ ngày chưa chốt mới tính lại, theo tỷ lệ đã chốt trên từng giao dịch. `readingFundRate`, `creativeFundRate` là tỷ lệ đang cấu hình, không nhân với doanh thu để suy ra quỹ. Ngày chưa chốt vẫn tính cả những ngày chưa tới trong khoảng |

Lưu ý: `creditsUsed` chỉ có dữ liệu từ khi migration này được áp; các lần trừ lượt trước đó không được ghi lại.
Gói của Creator xem mục 8.6. Tỷ lệ quỹ cấu hình ở mục 10.2.

### 6.2 Báo cáo kỳ

- `POST /api/v1/BusinessReport/generate` — body `{ "periodStart": "2026-11-01", "periodEnd": "2026-11-30" }`. Tạo báo cáo
  `Compiling` và chụp số liệu doanh thu của kỳ vào trường `revenue` (cùng dạng mục 6.1). Kỳ trùng hoặc chồng lên một
  báo cáo đã có → 409; kỳ kế tiếp phải bắt đầu vào ngày sau ngày kết thúc của kỳ trước.
- `POST /api/v1/BusinessReport/{id}/publish` — `Compiling` → `Published`; publish lại → 409.
- `GET /api/v1/BusinessReport/admin?pageIndex=1&pageSize=20` — mọi báo cáo, kỳ mới nhất trước.
- `GET /api/v1/BusinessReport/admin/{id}` — chi tiết một báo cáo.

Số liệu đã chụp không đổi khi có giao dịch đến sau; muốn số mới nhất thì gọi mục 6.1. Báo cáo tạo trước đợt này có
`revenue = null`.

`GET /api/v1/BusinessReport/latest-published` vẫn mở cho mọi tài khoản đã đăng nhập và **không** trả `revenue`.

### 6.3 Thống kê tài khoản người dùng (F-16)

Cần thêm migration `AddBusinessReportAccountSnapshot`.

`GET /api/v1/BusinessReport/admin/accounts?periodStart=2026-11-01&periodEnd=2026-11-30` — tính trực tiếp, cùng quy tắc kỳ
như mục 6. Chỉ tính tài khoản phụ huynh (role `User`) chưa bị xoá.

| Trường | Ý nghĩa |
|---|---|
| `totalParentAccounts` | Số tài khoản phụ huynh đã đăng ký tính đến cuối kỳ |
| `newAccounts` | Số tài khoản đăng ký trong kỳ |
| `activeAccounts` | Số tài khoản có đăng nhập trong kỳ, hoặc có phiên đọc của một hồ sơ trẻ thuộc tài khoản trong kỳ |
| `lockedOrDisabledAccounts` | Số tài khoản đang ở trạng thái `Suspended` tại thời điểm tính |
| `childProfiles` | Số hồ sơ trẻ đã tạo tính đến cuối kỳ, không gồm hồ sơ đã xoá |

Khi tạo báo cáo kỳ (`POST BusinessReport/generate`), các số này được chụp vào trường `accounts` của báo cáo, bên cạnh
`revenue`. `latest-published` không trả `accounts`.

Lưu ý: tài khoản đã xoá không còn được đếm, kể cả cho các kỳ trước khi nó bị xoá. `lockedOrDisabledAccounts` là trạng
thái lúc tính, không phải trạng thái ở cuối kỳ; khoá tạm 15 phút do nhập sai mật khẩu không được tính.

## 7. Thống kê của Content Creator (F-20, F-21, bổ sung 11/11/2026)

Chỉ role `ContentCreator`. Mã Creator luôn lấy từ token đăng nhập, không nhận từ request. Kết quả chỉ là số tổng hợp theo
truyện, không có dữ liệu của trẻ. Không cần migration mới.

Tham số chung: `periodStart`, `periodEnd` (từ 23/12/2026 kỳ tính trọn ngày theo **giờ Việt Nam**,
gồm cả ngày cuối; khác mục 6 vẫn theo UTC) và `storyId` (tuỳ chọn).
Không truyền `storyId` thì trả các truyện đang Published của Creator. Truyền `storyId` của Creator khác → 403; truyện
không tồn tại → 404; `periodEnd` trước `periodStart` → 400.

### 7.1 Lượt đọc — `GET /api/v1/CreatorStatistics/reading`

Trả tổng của kỳ và `stories[]`. Không truyền `storyId` thì `stories[]` gồm mọi truyện đang Published của Creator, kể cả
truyện 0 lượt, **cộng thêm** các truyện không còn Published (đã gỡ, bị từ chối, về nháp) có ít nhất 1 phiên mở hoặc 1 lượt
đọc hợp lệ trong kỳ (bổ sung 30/11/2026). Tổng của kỳ là tổng mọi dòng trả về. Mỗi truyện gồm:

| Trường | Ý nghĩa |
|---|---|
| `ageBand` | Nhóm tuổi của truyện, ví dụ `"6-8"`, `"9-10"` |
| `genre` | Thể loại, có thể `null` |
| `isPublished` | `true` nếu truyện đang Published |
| `views` | Số phiên đọc được mở trong kỳ |
| `favorites` | Số trẻ đang đánh dấu yêu thích truyện (số hiện tại, không theo kỳ) |
| `completedReadings` | Trong các phiên mở trong kỳ, số phiên đã đọc hết |
| `validReads` | Lượt đọc hợp lệ của kỳ (định nghĩa bên dưới) |
| `completionRate` | `completedReadings ÷ views`, từ 0 đến 1; bằng 0 khi chưa có lượt xem |

### 7.2 Thu nhập dự kiến — `GET /api/v1/CreatorStatistics/revenue`

| Trường | Ý nghĩa |
|---|---|
| `readingFundRate`, `creativeFundRate` | Tỷ lệ đang cấu hình, mặc định 0.30 và 0.20 (Sáng tạo 0.10 trước 08/12/2026) |
| `addOnFundRate` | Tỷ lệ đang cấu hình của Gói bổ sung có lượt đọc, dạng số thập phân (từ 27/12/2026) |
| `minimumReadSeconds` | Thời gian đọc tối thiểu của một lượt hợp lệ, hiện là 60 giây |
| `validReadsPerStoryPerChildPerDay` | Số lượt hợp lệ tối đa của một trẻ cho một truyện mỗi ngày (cấu hình hiện tại, mặc định 3) |
| `validReadsPerChildPerDay` | Số lượt hợp lệ tối đa của một trẻ mỗi ngày (mặc định 10) |
| `validReadsPerFamilyPerMonth` | Số lượt hợp lệ tối đa của một tài khoản phụ huynh mỗi tháng (mặc định 200) |
| `myValidReads` | Lượt đọc hợp lệ của Creator đang gọi, tính tới hết hôm nay (giờ Việt Nam), đếm theo cài đặt hiện tại |
| `closedEarningsVnd` | Phần thu nhập của những ngày đã chốt: đúng số đã cộng vào số dư khi chốt kỳ. Kỳ chốt chỉ nằm một phần trong khoảng xem được chia theo số ngày nằm trong khoảng xem, làm tròn xuống, giống cách chia quỹ của kỳ (từ 28/12/2026; trước đó chia theo lượt hợp lệ nên số này đổi khi Admin đổi cài đặt lượt đọc) |
| `unclosedEstimatedEarningsVnd` | Ước tính cho những ngày chưa chốt, chỉ tới hết hôm nay: `lượt của mình × quỹ của đoạn đó ÷ tổng lượt hợp lệ của mọi Creator trong đoạn đó`, làm tròn xuống. "Chốt kỳ ngay" chỉ chốt đến hết hôm qua nên số nhận được có thể khác |
| `closedThrough` | Ngày cuối đã chốt trong khoảng xem, `null` nếu chưa chốt ngày nào |
| `estimatedEarningsVnd` | `closedEarningsVnd + unclosedEstimatedEarningsVnd` |
| `stories[]` | Mỗi truyện: `storyId`, `title`, `validReads`, `estimatedEarningsVnd`. Phần đã chốt của truyện chia từ `closedEarningsVnd` theo lượt của truyện trong cả kỳ chốt, đếm theo cài đặt hiện tại, nên truyện có thể có tiền dù `validReads` trong khoảng xem bằng 0; phần chưa chốt tính như trên |

Từ 09/12/2026, ngày đã chốt không bị tính lại khi đổi tỷ lệ quỹ hay cài đặt lượt đọc, và những ngày chưa tới không
đóng góp quỹ. Ngày tương lai trả 0.

Từ 09/12/2026, API này không trả quỹ Creator của kỳ và tổng lượt hợp lệ của mọi Creator, vì đây là số liệu của
toàn nền tảng. Chỉ Admin xem được hai số này, ở thống kê doanh thu (mục 6.1) và thống kê Creator.

**Thống kê Creator của Admin** (`GET /api/v1/AdminStatistics/creators`, báo cáo kỳ): từ 09/12/2026, thu nhập mỗi
Creator tính đúng như API này. Mỗi dòng có thêm `closedEarningsVnd`, `unclosedEstimatedEarningsVnd`;
`estimatedEarningsVnd` là tổng hai số. Phần tổng có thêm `closedEarningsVnd`, `unclosedEstimatedEarningsVnd`,
`closedThrough`. `creatorFundVnd` lấy như mục 6.1, nên với kỳ còn ngày chưa tới, tổng thu nhập các Creator có thể nhỏ
hơn quỹ.

Đây là số dự kiến; việc chi trả thực hiện ngoài hệ thống. Vì làm tròn xuống, tổng phần chia của các Creator có thể nhỏ
hơn quỹ vài đồng.

**Tab Doanh thu** (`GET /api/v1/AdminStatistics/revenue`): từ 26/12/2026, `creatorFund` cũng lấy quỹ đã lưu cho ngày đã
chốt, nên bằng `creatorFundVnd` của cùng khoảng khi không lọc gói. Có lọc gói thì là số ước tính theo gói.

**Cách tính `creatorFundVnd` (cập nhật 08/12/2026).** Với mỗi giao dịch Paid của Gói Đọc / Gói Sáng tạo:

```
phần rơi vào kỳ = Amount × tỷ lệ quỹ ÷ 100 × (thời gian chu kỳ nằm trong kỳ) ÷ (độ dài chu kỳ)
```

- Tỷ lệ quỹ là `payment_transactions.CycleFundPercent`, chốt lúc tạo giao dịch. Chỉ khi cột là `null` mới dùng tỷ lệ đang
  cấu hình; `0` là tỷ lệ hợp lệ. Migration ngày 27/12/2026 điền tỷ lệ đang cấu hình cho giao dịch cũ.
- Chu kỳ là `StartAt`–`EndAt` của dòng `user_subscriptions` có `PaymentId` bằng giao dịch (mọi trạng thái, kể cả
  `Scheduled` và `Superseded`; gói bị thay thế giữa chừng vẫn chia theo ngày gốc). Có nhiều dòng thì lấy dòng `Id` nhỏ
  nhất. Giao dịch chưa có dòng gói thì tạm coi chu kỳ là `PaidAt` đến `PaidAt` + 1 tháng.
- Thời gian tính chính xác (không làm tròn ra ngày); cộng mọi giao dịch rồi làm tròn xuống một lần.
- Ví dụ: Gói Đọc 49.000 đ, chu kỳ 25/11–25/12 → quỹ tháng 11 nhận 2.940 đ, quỹ tháng 12 nhận 11.760 đ. Vì vậy tháng có
  lượt đọc hợp lệ luôn có quỹ, kể cả khi trong tháng chưa có giao dịch mới.
- Bảng `creator_earning_periods` có cột `FundBasis` (`PaidAt` / `CycleDays`). Các kỳ chốt trước thay đổi này là
  `PaidAt`: giao dịch có `PaidAt` thuộc những kỳ đó giữ trọn phần quỹ ở ngày trả và không chia sang kỳ sau, để không chi
  trùng. Kỳ chốt từ nay là `CycleDays`. Số của kỳ đã chốt không thay đổi.
- Từ 23/12/2026 (migration `AddCreatorPeriodReadsCountedUntil`): `POST /api/v1/admin/creator-payouts/periods/close-now` chốt đến
  hết **hôm qua** giờ Việt Nam, lượt đọc của hôm nay sang kỳ sau; đã chốt tới hôm qua thì trả 409. Cột `ReadsCountedUntil` ghi mốc
  lượt đọc đã đếm để kỳ sau không trả trùng; `null` là kỳ chốt theo cách cũ. Quỹ vẫn chia theo ngày UTC như trên.

### 7.3 Lượt đọc hợp lệ

Một phiên đọc được tính là lượt đọc hợp lệ khi thoả tất cả:

1. Phiên đã `Completed`, thời điểm hoàn thành nằm trong kỳ.
2. Truyện là truyện Creator và đang Published lúc đọc.
3. Tài khoản của trẻ có gói trả phí đang hiệu lực lúc đọc.
4. Thời gian đọc đạt `minimumReadSeconds` (mặc định 60 giây, Admin đổi được ở mục 10.2). Hệ thống lấy số giây
   nhỏ hơn giữa thời gian ứng dụng gửi và thời gian từ lúc mở đến lúc hoàn thành phiên. Thời gian thực tế được
   làm tròn xuống và tính là 0 nếu phiên hoàn thành trước lúc bắt đầu.
5. Trẻ không phải con của chính Creator.
6. Mỗi trẻ tối đa `validReadsPerStoryPerChildPerDay` lượt cho mỗi truyện mỗi ngày (mặc định 3, giữ các lượt hoàn
   thành sớm nhất, nên đọc lại truyện yêu thích trong ngày vẫn được tính), và tối đa `validReadsPerChildPerDay` lượt
   mỗi ngày trên mọi truyện (mặc định 10). "Ngày" ở đây tính theo giờ Việt Nam. Admin đổi được ở mục 10.2.
7. Truyện bị gỡ vì vi phạm mất toàn bộ lượt đọc hợp lệ của tháng bị gỡ (tháng dương lịch, giờ Việt Nam); lượt của các
   tháng trước được giữ, kể cả khi xem hoặc chốt một khoảng gồm nhiều tháng.
8. Sau giới hạn theo trẻ ở điều 6, mỗi tài khoản phụ huynh được tính tối đa `validReadsPerFamilyPerMonth` lượt
   (mặc định 200, Admin đổi được ở mục 10.2) mỗi tháng dương lịch theo giờ Việt Nam, gộp mọi hồ sơ trẻ và mọi truyện.
   Giữ các lượt hoàn thành sớm nhất. Nếu trùng thời điểm, ưu tiên mã truyện nhỏ hơn rồi mã hồ sơ trẻ nhỏ hơn. Khi chốt
   giữa tháng, các lượt đã dùng từ đầu tháng vẫn trừ vào hạn mức và chỉ các lượt hoàn thành trong kỳ mới được tính
   vào kỳ đó. (Giới hạn này bị bỏ ngày 30/11/2026 rồi được khôi phục cùng ngày với mặc định 200.)
9. **Đọc hết truyện.** Trong cùng phiên, trẻ đã xem mọi trang của phiên bản truyện trừ trang đầu, căn cứ vào sự kiện
   `PageViewed` ghi khi lưu tiến độ (`PUT .../progress`). Trang đầu không bắt buộc vì nó hiện ngay khi mở truyện mà
   không có lần lưu tiến độ. Truyện 1 trang chỉ cần phiên `Completed`. Phiên không có `StoryVersionId` không được tính.

Đổi cấu hình ở mục 10.2 áp dụng cho mọi kỳ chưa chốt, kể cả các ngày trước lúc đổi; kỳ đã chốt không thay đổi.
Riêng tỷ lệ quỹ (`readingFundPercent`, `creativeFundPercent`) từ 27/12/2026 chỉ áp cho giao dịch tạo sau khi lưu.

Liên quan: khi trẻ mở lại một truyện mà phiên gần nhất đã `Completed`, `POST /child/reading/sessions` trả
`lastPage = 1` để trẻ đọc lại từ đầu. Phiên gần nhất đang dở (kể cả bị đóng do qua ngày) thì giữ trang đang dở.

## 8. Gói Creator, hạn mức tháng và lượt gửi duyệt của Content Creator (Luồng 2, 2f, bổ sung 11/11/2026)

Cần thêm migration `AddCreatorPackAndSubmissionCredits`.

### 8.1 Gói theo đối tượng

- Mỗi gói có `audience`: `User` (phụ huynh) hoặc `Creator`. `GET /Payment/plans` chỉ trả gói đang bán của đối tượng người
  gọi; Admin và Moderator nhận danh sách rỗng.
- Gói đang bán cho Creator (giá và lượt AI cập nhật 27/12/2026):

  | Id seed | Tên | `planType` | Giá | Lượt AI | Lượt gửi duyệt |
  |---|---|---|---|---|---|
  | 7 | Gói Creator | `CreatorMonthly` | 129.000 đ / tháng | 2 | 10 |
  | 8 | Gói Gửi duyệt | `CreatorMonthly` | 49.000 đ / tháng | 0 | 20 |
  | 10 | Thêm lượt AI | `AddOn` | 69.000 đ | 1 | 0 |
  | 11 | Thêm lượt gửi duyệt | `AddOn` | 19.000 đ | 0 | 5 |

- `CreatorMonthly` chạy theo chu kỳ 1 tháng như gói tháng của phụ huynh: gia hạn, nâng cấp, nhắc gia hạn và `changeType` giống nhau.
  Lượt trong gói hết hạn cùng chu kỳ. Hết lượt giữa chu kỳ thì không mở sớm chu kỳ sau; Creator mua gói bổ sung.
- Gói bổ sung chỉ mua được khi đang có gói tháng; chưa có → 409 "Hãy đăng ký Gói Creator hoặc Gói Gửi duyệt trước khi mua thêm lượt."
- **Gói Creator (mua một lần)** (Id 5, `CreatorPack`) đã ngừng bán: không hiện trong danh sách, không tạo giao dịch mới, Admin không bật
  bán lại được. Giao dịch chờ tạo từ trước vẫn nhận tiền theo giá cũ; lượt đã mua vẫn không hết hạn. Trường `submitCredits` có trên `SubscriptionPlanDto` và DTO gói của Admin.
- `POST /Payment/transactions`:
  - Mua gói khác đối tượng (phụ huynh mua Gói Creator hoặc ngược lại) → 403.
  - Tài khoản chưa Active → 403: phụ huynh chưa xác thực email, hoặc Creator chưa được Admin duyệt. Thực tế tài khoản
    chưa Active thường bị chặn ngay ở bước xác thực (401).
  - Mỗi Creator chỉ có một giao dịch gói tháng và một giao dịch gói bổ sung đang chờ thanh toán.
  - Giao dịch chốt số lượt AI, số lượt gửi duyệt, hạn mức và quy tắc thư viện áp dụng cho loại gói lúc tạo.
- Khi giao dịch `Paid` (webhook hoặc Admin xác nhận tay): cộng số lượt AI và lượt gửi duyệt đã chốt trên giao dịch, không cộng hai lần.
- `PUT /Payment/admin/plans/{id}` nhận thêm `submitCredits` (tuỳ chọn; bỏ trống thì giữ nguyên).

### 8.2 Hạn mức tháng

- Mỗi Creator đang Active có **1 lượt AI và 5 lượt gửi duyệt** mỗi tháng (đối tác: 3 và 10), không cộng dồn. Tháng tính theo giờ Việt Nam;
  hạn mức hết hạn lúc 00:00 ngày 1 tháng sau.
- Hạn mức được cấp ở lần đầu Creator cần dùng trong tháng (khi xem lượt, gửi yêu cầu AI hoặc gửi duyệt).
- Lô hết hạn sớm nhất bị trừ trước, nên hạn mức tháng không phải lúc nào cũng trừ trước lượt trong gói. Lượt không hết hạn trừ sau cùng.

### 8.3 Lượt AI của Creator

`POST /creator/ai-story-input/requests`: hết lượt → **409**; còn lượt thì trừ 1 lượt ngay khi gửi (như phụ huynh).
Gửi lại cùng `idempotencyKey` không trừ thêm.

### 8.4 Lượt gửi duyệt

| Việc | Lượt |
|---|---|
| `POST /PublicStorySubmission/submit` | Trừ 1 lượt; hết lượt → **409** kèm gợi ý đăng ký gói tháng hoặc mua thêm lượt, không tạo yêu cầu duyệt |
| Gửi lại sau khi bị yêu cầu sửa (`ChangesRequested`) | Không trừ thêm |
| Gửi lại sau khi bị từ chối | Trừ 1 lượt (lượt cũ đã được hoàn) |
| Moderator từ chối (`Rejected`) | Hoàn 1 lượt |
| Creator rút yêu cầu khi còn chờ (`withdraw`) | Hoàn 1 lượt |
| Hệ thống rút yêu cầu đang chờ khi truyện bị lưu trữ | Hoàn 1 lượt |
| Yêu cầu đã có Moderator nhận rồi bị đóng vì truyện bị lưu trữ | Không hoàn |
| Moderator duyệt (`Approved`) | Không đổi |

Lượt được hoàn về đúng lô đã trừ. Nếu đó là lô hạn mức của tháng đã qua thì lượt hoàn cũng đã hết hạn.

### 8.5 Creator xem lượt — `GET /api/v1/TokenQuota/creator/me` (role `ContentCreator`)

```json
{
  "aiCredits":     { "monthlyAllowance": 1, "monthlyRemaining": 1, "planRemaining": 3,  "addOnRemaining": 0, "purchasedRemaining": 0, "otherRemaining": 0, "totalRemaining": 4 },
  "submitCredits": { "monthlyAllowance": 5, "monthlyRemaining": 5, "planRemaining": 10, "addOnRemaining": 5, "purchasedRemaining": 0, "otherRemaining": 0, "totalRemaining": 20 },
  "monthlyAllowanceResetsAt": "2026-12-31T17:00:00Z",
  "plan": { "planType": "CreatorMonthly", "planName": "Gói Creator", "startAt": "2026-12-25T09:00:00Z", "endAt": "2027-01-25T09:00:00Z" },
  "nextPlan": null
}
```

`plan` null là mức Miễn phí; `nextPlan` là chu kỳ đã trả trước. `planRemaining` là lượt trong gói tháng, `addOnRemaining` là lượt mua thêm,
`purchasedRemaining` chỉ còn là lượt không hết hạn từ gói mua một lần trước đây.

Lịch sử mua của Creator dùng chung `GET /Payment/transactions/me`.

### 8.6 Thống kê doanh thu

`revenueByPlanType` có dòng `CreatorMonthly` và `CreatorPack`; gói bổ sung của Creator nằm trong `AddOn`. Gói của Creator tính vào doanh thu
nhưng không vào quỹ Creator, và người mua không được đếm vào `buyingParents`. `creditsGranted` và `creditsUsed` chỉ tính lượt AI.

### 8.7 Lệch so với tài liệu Luồng 2 (để đợt sau)

1. Tài liệu muốn **giữ – trừ – trả** lượt AI của Creator: trừ khi AI sinh xong, trả lại khi lỗi hoặc bị chặn. Hiện vẫn
   trừ ngay khi gửi, giống phụ huynh, và không trả lại khi lỗi.
2. Tài liệu muốn **worker cấp hạn mức tháng vào ngày 1**. Hiện cấp ở lần dùng đầu trong tháng.
3. Tài liệu tính 1 lượt AI khi **sinh ảnh và audio bằng AI cho truyện tự viết**. Hiện chưa tính.
4. **Hệ thống rút yêu cầu đang chờ** (khi truyện bị lưu trữ) cũng được hoàn lượt. Tài liệu chỉ nói tới việc Creator tự rút.

Chưa có Creator đối tác: mọi Creator dùng hạn mức thường. Hạn mức đối tác (6 lượt AI, 10 lượt gửi duyệt, trợ lý viết
40 lần/ngày) đã lưu trong cấu hình (mục 10.2) nhưng chưa dùng. Admin chưa cấp hoặc điều chỉnh được lượt cho Creator.
Hạn mức tháng của Creator (2 và 5) nay Admin cấu hình được (mục 10.2).

## 9. Ngoài phạm vi

Giữ – trừ – trả lượt; Creator đối tác; Admin điều chỉnh lượt cho Creator; chặn số lần đọc to (chỉ lưu theo gói) và
giới hạn xem tiến độ 7 ngày của mức Miễn phí (để sau Defense 1.1); giới hạn sinh lại trong một truyện (dàn ý, nội dung,
ảnh, audio) chưa do Admin cấu hình; cảnh báo khi xoá tài khoản còn gói; giao diện Admin trên web.

## 10. Quản lý gói, quyền lợi theo gói và cấu hình chung (F-17, bổ sung 11/11/2026)

Cần thêm migration `AddPlanBenefitsAndSettings` (cột quyền lợi trên `subscription_plans`, bảng `plan_settings` một dòng,
cột `child_profiles.ReadingSlotSelectedAt`). Seed: `37_subscription_plans.sql`, `72_plan_settings.sql`.

**Giờ Việt Nam:** "ngày" bắt đầu 00:00, "tuần" bắt đầu 00:00 thứ Hai (UTC+7).

### 10.1 Gói và quyền lợi (Admin)

`POST /api/v1/Payment/admin/plans` (role `Administrator`) → **201**

```json
{
  "name": "Gói Đọc Gia đình", "audience": "User", "planType": "Reading",
  "priceVnd": 69000, "aiCredits": 0, "submitCredits": 0, "isActive": true,
  "benefits": { "maxChildProfiles": 6, "weeklyNewLibraryStories": null, "canCopyRoadmapTemplates": true,
                "readAloudPerMonth": 90, "writingAssistPerDay": 10 }
}
```

- Cặp hợp lệ: `audience = User` với `Reading` / `Creative` / `AddOn`; `audience = Creator` với `CreatorMonthly` / `AddOn`. Không tạo
  được `Legacy` và `CreatorPack`. Sai cặp, giá `<= 0`, số lượt âm, tên rỗng hoặc dài hơn 150 ký tự → 400.
- `Reading` / `Creative` bắt buộc có `benefits` với `maxChildProfiles >= 1`; các số lần không âm.
  `weeklyNewLibraryStories` là số lượt đọc thư viện mỗi chu kỳ thanh toán cho giao dịch mới, `null` là không giới hạn.
  Add-on và gói của Creator bỏ qua `benefits`.
- `submitCredits` chỉ dùng cho gói có `audience = Creator`. Ghi audit `SubscriptionPlanCreated`.
- Gói `AddOn` của phụ huynh nhận `addOnBenefits` (bổ sung 12/12/2026), ví dụ thêm 1 hồ sơ trẻ:

```json
{
  "name": "Thêm 1 hồ sơ bé", "audience": "User", "planType": "AddOn",
  "priceVnd": 19000, "aiCredits": 0, "submitCredits": 0, "isActive": true,
  "addOnBenefits": { "childProfiles": 1, "libraryStories": 0, "writingAssistPerDay": 0 }
}
```

  Để `addOnBenefits` là `null` khi tạo Gói bổ sung thì cả 3 số bằng 0 (client cũ chỉ gửi lượt AI vẫn chạy).

Quy tắc kiểm tra khi tạo và sửa gói (bổ sung 12/12/2026). Khi sửa, quy tắc được kiểm trên giá trị **sau khi sửa**:

| # | Quy tắc | Lỗi |
|---|---|---|
| R1 | Tên không trùng gói khác, kể cả gói ngừng bán (so sau khi trim, không phân biệt hoa thường; khi sửa bỏ qua chính gói đó) | 409, "Tên gói đã tồn tại." |
| R2 | `priceVnd` ≤ 100.000.000 | 400, "Giá gói không được vượt quá 100.000.000đ." |
| R3 | `aiCredits` và `submitCredits` ≤ 100.000 | 400, "Số lượt không được vượt quá 100.000." |
| R4 | Gói chu kỳ: `maxChildProfiles` 1–20; `weeklyNewLibraryStories` và `readAloudPerMonth` (nếu có) ≤ 10.000; `writingAssistPerDay` ≤ 1.000 | 400, "Quyền lợi vượt giới hạn cho phép." |
| R5 | `AddOn`: mỗi số cộng thêm ≥ 0; `childProfiles` ≤ 10; `libraryStories` ≤ 10.000; `writingAssistPerDay` ≤ 1.000 | 400, "Số lần trong quyền lợi không được âm." hoặc "Quyền lợi cộng thêm vượt giới hạn cho phép." |
| R6 | `AddOn`: phụ huynh `aiCredits` + 3 số cộng thêm > 0; Creator `aiCredits` + `submitCredits` > 0 | 400, "Gói bổ sung phải cộng thêm ít nhất một quyền lợi." |
| R7 | `CreatorMonthly`, `CreatorPack`: `aiCredits + submitCredits` > 0 | 400, "Gói nhà sáng tạo phải có lượt AI hoặc lượt gửi duyệt." |
| R8 | `addOnBenefits` gửi với gói không phải `AddOn` của phụ huynh, hoặc `submitCredits > 0` với Gói Đọc / Gói Sáng tạo | 400, "{tên loại gói} không có trường AddOnBenefits." / "... không có trường SubmitCredits." |
| R9 | Mua nhiều (từ 25/12/2026), xem bảng dưới | 400 |
| R10 | `AddOn` của phụ huynh có `submitCredits > 0` sau khi tạo hoặc sửa, kể cả khi chỉ bật bán lại gói cũ | 400, "Gói bổ sung của phụ huynh không còn bán lượt gửi duyệt." |

`benefits` gửi kèm Gói bổ sung hoặc gói của Creator vẫn bị bỏ qua, không báo lỗi. Khi sửa, `submitCredits` chỉ được ghi với
gói của Creator và Gói bổ sung (Gói bổ sung của phụ huynh chỉ nhận `0`, xem R10); gửi `0` hoặc bỏ trống với gói khác thì bỏ qua.

R9, bổ sung 25/12/2026: tạo và sửa gói nhận thêm `maxQuantity` và `quantityDiscounts`. Khi tạo, bỏ trống là `1` và không giảm.
Khi sửa, bỏ trống là giữ nguyên, gửi `[]` là xóa hết bậc giảm. Kiểm lần lượt, lỗi đầu tiên được trả:

| Quy tắc | Lỗi |
|---|---|
| `maxQuantity` 1–100 | "Số lượng tối đa phải từ 1 đến 100." |
| Lớn hơn 1 hoặc có bậc giảm: chỉ `AddOn` của phụ huynh bán đúng một loại lượt (AI, đọc hoặc gửi duyệt), không kèm hồ sơ hay trợ lý viết | "Chỉ Gói bổ sung của phụ huynh bán một loại lượt (truyện AI, lượt đọc hoặc lượt gửi duyệt) mới cho mua nhiều." |
| Tối đa 5 bậc | "Gói chỉ có tối đa 5 bậc giảm giá." |
| `minQuantity` từ 2 đến `maxQuantity` | "Số lượng của bậc giảm phải từ 2 đến số lượng tối đa." |
| `discountPercent` 1–50 | "Mức giảm phải từ 1% đến 50%." |
| Bậc sau lớn hơn bậc trước ở cả hai số | "Bậc sau phải có số lượng và mức giảm lớn hơn bậc trước." |
| Mua nhiều hơn không được có tổng tiền thấp hơn | "Mức giảm này làm mua {n} rẻ hơn mua {n-1}." |
| Tổng tiền ở số lượng tối đa ≤ 100.000.000 | "Tổng tiền một lần mua không được vượt quá 100.000.000đ." |
| Tổng lượt ở số lượng tối đa: AI ≤ 100.000, gửi duyệt ≤ 100.000, lượt đọc ≤ 10.000 | "Tổng số lượt một lần mua vượt giới hạn cho phép." |

`PUT /api/v1/Payment/admin/plans/{id}` nhận thêm `benefits` và `addOnBenefits` (tuỳ chọn, bỏ trống thì giữ nguyên). Giá, số lượt và hạn mức
thư viện được chốt trên giao dịch cùng quy tắc tính. Thay đổi hạn mức chỉ áp dụng cho giao dịch tạo sau khi lưu.
Chu kỳ đang dùng và chu kỳ đã trả trước giữ hạn mức và quy tắc đã chốt. Giao dịch cũ chưa chốt hạn mức được dùng không giới hạn.
Từ 12/12/2026 các quyền lợi khác (số hồ sơ, sao chép lộ trình mẫu, đọc to, trợ lý viết) cũng được chốt trên giao dịch
(mục 2, `POST /Payment/transactions`). Chỉ giao dịch tạo trước ngày này mới lấy các quyền lợi đó trực tiếp từ cấu hình gói.

`GET /Payment/plans` và `GET /Payment/admin/plans` trả thêm `benefits` cho gói `Reading` / `Creative` (null với gói khác).

Seed mới cấp cho Gói Đọc 4 hồ sơ, 60 lượt đọc thư viện mỗi chu kỳ, quyền sao chép bộ truyện mẫu, đọc to 60 lần/tháng
và trợ lý viết 5 lần/ngày. Gói Sáng tạo có 100 lượt đọc thư viện mỗi chu kỳ (từ 08/12/2026, trước đó không giới hạn) và trợ lý viết 20 lần/ngày.
Migration `ApplyCreativePlanLibraryLimitAndFund` đổi Gói Sáng tạo từ không giới hạn sang 100 và quỹ Sáng tạo từ 10% sang 20%,
chỉ khi giá trị còn là mặc định cũ; giá trị Admin đã tự chỉnh được giữ nguyên.

### 10.2 Cấu hình chung (Admin)

`GET /api/v1/Payment/admin/settings` và `PUT /api/v1/Payment/admin/settings` (role `Administrator`, PUT gửi đủ mọi trường):

| Trường | Mặc định | Ý nghĩa |
|---|---|---|
| `readingFundPercent`, `creativeFundPercent` | 30, 20 | Tỷ lệ quỹ Creator (0–100). Mặc định 20% của Sáng tạo là giá trị do migration đặt; seed và prod dùng 15% từ 27/12/2026. Chỉ áp cho giao dịch tạo sau khi lưu; gói đã mua giữ tỷ lệ cũ đến hết chu kỳ |
| `addOnFundPercent` | 30 | Tỷ lệ quỹ Creator (0–100) của Gói bổ sung phụ huynh có lượt đọc, kể cả gói có thêm lượt AI (từ 27/12/2026; trước đó theo tỷ lệ Gói Đọc hoặc Gói Sáng tạo). Độc lập với hai tỷ lệ trên. Migration `AddAddOnFundPercentToPlanSettings` lấy giá trị ban đầu bằng `readingFundPercent`. Chỉ áp cho giao dịch tạo sau khi lưu. Bỏ trống khi PUT thì giữ giá trị cũ |
| `creatorMonthlyAiCredits`, `creatorMonthlySubmitCredits` | 2, 5 | Hạn mức tháng của Creator |
| `partnerMonthlyAiCredits`, `partnerMonthlySubmitCredits` | 6, 10 | Hạn mức tháng của Creator đối tác |
| `partnerWindowDays` | 90 | Số ngày của cửa sổ trượt tính tiêu chí đối tác (30–365). Bỏ trống thì giữ giá trị cũ |
| `partnerMinPublishedStories` | 10 | Số truyện đang công khai tối thiểu để lên đối tác (1–1000). Bỏ trống thì giữ giá trị cũ |
| `partnerMinCompletionPercent` | 60 | Tỷ lệ phiên đọc hoàn thành tối thiểu, tính bằng % (0–100). Bỏ trống thì giữ giá trị cũ |
| `partnerMinValidReads` | 600 | Số lượt đọc hợp lệ tối thiểu trong cửa sổ (0–1.000.000). Bỏ trống thì giữ giá trị cũ |
| `partnerMaxViolationRemovals` | 0 | Số truyện bị gỡ vì vi phạm tối đa trong cửa sổ (0–50). Bỏ trống thì giữ giá trị cũ |
| `minimumReadSeconds` | 60 | Thời gian đọc tối thiểu của lượt đọc hợp lệ (1–3600) |
| `validReadsPerStoryPerChildPerDay` | 3 | Lượt hợp lệ tối đa mỗi truyện của một trẻ mỗi ngày (1–10). Bỏ trống thì giữ giá trị cũ |
| `validReadsPerChildPerDay` | 10 | Lượt hợp lệ tối đa của một trẻ mỗi ngày (1–100). Bỏ trống thì giữ giá trị cũ |
| `validReadsPerFamilyPerMonth` | 200 | Lượt hợp lệ tối đa của một tài khoản phụ huynh mỗi tháng (1–3000). Bỏ trống thì giữ giá trị cũ |
| `trialAiCredits` | 1 | Lượt AI dùng thử |
| `freeMaxChildProfiles` | 1 | Mức Miễn phí: số hồ sơ trẻ (≥ 1) |
| `freeWeeklyNewLibraryStories` | 7 | Hạn mức lượt đọc thư viện mỗi tuần của mức Miễn phí (null = không giới hạn) |
| `freeCanCopyRoadmapTemplates` | false | Mức Miễn phí: sao chép bộ truyện mẫu |
| `freeReadAloudPerMonth` | 5 | Mức Miễn phí: đọc to mỗi tháng (chỉ lưu) |
| `freeWritingAssistPerDay` | 5 | Mức Miễn phí: trợ lý viết mỗi ngày |
| `creatorWritingAssistPerDay`, `partnerWritingAssistPerDay` | 20, 40 | Trợ lý viết của Creator / Creator đối tác |
| `aiInputPricePerMillionTokensVnd`, `aiOutputPricePerMillionTokensVnd` | 0, 0 | Giá VND cho 1 triệu token văn bản vào / ra (0–10.000.000; 0 = chưa nhập). Bỏ trống thì giữ giá trị cũ |
| `aiImageOutputPricePerMillionTokensVnd`, `aiSpeechOutputPricePerMillionTokensVnd` | 0, 0 | Giá VND cho 1 triệu token ảnh / giọng đọc tạo ra (từ 21/12/2026), cùng giới hạn. Bỏ trống thì giữ giá trị cũ |
| `aiSpeechToTextPricePerMinuteVnd` | 0 | Giá VND cho 1 phút nghe lại giọng đọc để căn chữ (từ 21/12/2026), cùng giới hạn. Bỏ trống thì giữ giá trị cũ |

Sai giới hạn → 400. Ghi audit `PlanSettingsUpdated` trước/sau. Báo cáo kỳ đã Published giữ tỷ lệ cũ; lô hạn mức tháng của
Creator đã cấp giữ số cũ, số mới áp dụng từ lần cấp sau.

Năm trường `partner*` (ngưỡng xét Creator đối tác, Luồng 5, 5g): tiến độ đối tác trả về cho Creator và Admin dùng ngưỡng mới
ngay; việc xét cấp hằng tháng dùng ngưỡng mới từ lần xét chưa diễn ra, Creator đã được xét trong tháng hiện tại không bị
xét lại tự động. Admin có thể xét lại ngay một Creator (từ 09/12/2026) qua
`POST /api/v1/admin/creators/{creatorUserId}/partner-tier/reevaluate` (quyền `CreatorTierManage`, không có body, trả
`CreatorTierOverviewDto`): kết quả xét của tháng hiện tại bị xóa mềm, Creator được xét lại theo ngưỡng đang cấu hình với
cùng quy tắc lên/xuống cấp, ghi audit `CreatorPartnerReevaluated` (kết quả cũ và mới). Creator không hoạt động → 409.

`partnerMaxViolationRemovals` (từ 09/12/2026, trước đó cố định 0) dùng cho hai việc:
- Tiêu chí `no_violation_removals` đạt khi số truyện bị gỡ vì vi phạm (mọi lý do trừ `SupervisorPreference`) trong cửa sổ
  không vượt ngưỡng.
- Creator đối tác bị gỡ một truyện vì vi phạm chỉ mất hạng ngay (audit `CreatorPartnerLostByViolation`) khi tổng số truyện bị
  gỡ trong cửa sổ, tính cả truyện vừa gỡ, vượt ngưỡng. Chưa vượt thì giữ hạng và ghi audit `CreatorPartnerViolationWithinLimit`.

Ngưỡng 0 giữ đúng hành vi cũ. Ngưỡng chỉ ảnh hưởng hạng Creator; truyện vi phạm vẫn bị gỡ như cũ.

### 10.3 Chặn theo quyền lợi

Quyền lợi hiệu lực = gói `Reading` / `Creative` có chu kỳ `Active` còn hạn; không có thì là mức Miễn phí.
Từ 12/12/2026 cộng thêm phần của các Gói bổ sung còn hiệu lực (mục 10.5) trước khi áp mức nâng riêng của Admin.

| Việc | Điều kiện chặn | Lỗi |
|---|---|---|
| Tạo hồ sơ trẻ, khôi phục hồ sơ đã lưu trữ | Số hồ sơ Draft / Active / Suspended đã bằng `maxChildProfiles` | 409 |
| Trẻ mở truyện thư viện công khai (truyện Creator) | Đã dùng hết hạn mức và truyện chưa đủ điều kiện mở lại theo quy tắc của kỳ | 403 với thông báo theo kỳ bên dưới |
| `POST /RoadmapLibrary/{id}/copy` | `canCopyRoadmapTemplates = false` (xem trước vẫn được) | 403 |
| Tạo yêu cầu trợ lý viết (`.../assistance-tasks`, phụ huynh và Creator) | Đã tạo đủ `writingAssistPerDay` task trong ngày; gửi lại cùng `operationId` không tính | 429, mã `ASSISTANCE_DAILY_LIMIT` |
| Trẻ vào đọc bằng QR, phiên giám sát, "Cho bé đọc truyện này", mở phiên đọc | Hồ sơ đang chỉ xem (mục 10.4) | 403 |

Hạn mức dùng chung cho các hồ sơ trẻ trong gia đình. Quy tắc `Opens` tính một lượt cho mỗi phiên đọc thư viện mới.
Đọc lại sau khi hoàn thành và hai trẻ mở cùng một truyện đều tính theo từng phiên. Trẻ có thể tiếp tục phiên đang mở
của đúng truyện và phiên bản, kể cả khi đã hết lượt. Phiên qua gói truyện gia đình, phiên được miễn do sự kiện
và truyện ngoài thư viện công khai được loại khỏi số lượt đã dùng.

Quy tắc `Reads` của các chu kỳ đã mua tính một lượt cho mỗi truyện thư viện có phiên đọc mới
trong một ngày theo giờ Việt Nam. Đọc lại vào ngày khác cũng tính một lượt nếu tạo phiên mới. Phiên đọc qua gói truyện gia đình,
phiên được miễn do sự kiện và truyện ngoài thư viện công khai không tính. Tiếp tục phiên còn mở không tạo lượt mới, nhưng khi
đã hết hạn mức thì vẫn bị chặn nếu truyện chưa tính lượt hôm nay và không được miễn do sự kiện.

Quy tắc `NewStories` áp dụng cho giao dịch chu kỳ đã tạo trước khi đổi quy tắc. Kỳ chỉ tính lần mở đầu tiên của truyện trên
cả tài khoản, từ mốc bắt đầu đến trước mốc kết thúc. Đọc lại truyện đã mở được miễn.

| Quy tắc | Kỳ | Thông báo 403 |
|---|---|---|
| `Opens` / `Reads` | Tuần | Đã dùng hết {0} lượt đọc thư viện trong tuần. Lượt đọc mới có lại vào thứ Hai. |
| `Opens` / `Reads` | Chu kỳ | Đã dùng hết {0} lượt đọc thư viện trong chu kỳ. Lượt đọc mới có lại từ ngày {1:dd/MM/yyyy} nếu gia hạn gói. |
| `NewStories` | Tuần | Đã mở đủ {0} truyện thư viện mới trong tuần. Truyện mới mở lại vào thứ Hai. |
| `NewStories` | Chu kỳ | Đã mở đủ {0} truyện thư viện mới trong chu kỳ. Truyện mới mở lại từ ngày {1:dd/MM/yyyy} nếu gia hạn gói. |

Ngày trong thông báo tính theo giờ Việt Nam.

Trong `GET /api/v1/TokenQuota/me`, `benefits.weeklyNewLibraryStories` là hạn mức của kỳ hiện tại.
`benefits.newLibraryStoriesPeriod` là `Week` cho Miễn phí/Creator và `Cycle` cho gói Đọc/Sáng tạo.
`benefits.newLibraryStoriesPeriodStart` và `benefits.newLibraryStoriesResetsAt` là hai mốc UTC.
Các phiên được tính từ mốc bắt đầu đến trước mốc kết thúc. Mức Miễn phí và Creator dùng `Opens`.
Giao dịch mới của Gói Đọc và Gói Sáng tạo chốt `Opens`. Chu kỳ đã mua giữ giá trị `libraryLimitRule` của giao dịch.

### 10.4 Hồ sơ được đọc khi về Miễn phí (Luồng 1, 1e)

Khi số hồ sơ Active nhiều hơn `maxChildProfiles` (thường là lúc gói hết hạn), chỉ một số hồ sơ được vào đọc: hồ sơ phụ
huynh đã chọn, nếu chưa chọn thì hồ sơ có phiên đọc gần nhất, rồi đến hồ sơ tạo sớm nhất. Hồ sơ còn lại **chỉ xem**:
không bị xoá, không đổi trạng thái; gia hạn gói thì đọc lại bình thường.

- `GET /api/v1/ChildProfile/reading-slots` (role `User`): `slots`, `isOverLimit`, `nextChangeAllowedAt` (null = đổi được
  ngay), `profiles[]` gồm `childProfileId`, `nickname`, `canRead`, `isSelected`.
- `PUT /api/v1/ChildProfile/reading-slots` với `{ "childProfileIds": [12] }`: chọn 1 đến `slots` hồ sơ Active của chính
  tài khoản (sai → 400). Đổi tối đa **1 lần mỗi tuần**: lần thứ hai trong tuần → 409 kèm ngày được đổi tiếp. Trẻ của hồ sơ
  chuyển sang chỉ xem bị đăng xuất. Ghi audit `ReadingSlotsChanged`.

### 10.5 Gói bổ sung có quyền lợi (bổ sung 12/12/2026)

Cần migration `AddPlanAddOnBenefits`: 3 cột `AddOn*` trên `subscription_plans` (mặc định 0), các cột chốt quyền lợi trên
`payment_transactions` (`BenefitsSnapshotted` và 7 cột nullable), bảng mới `user_add_ons`. Seed: `39_payment_transactions.sql`
(giao dịch 9: phụ huynh 2 mua Gói bổ sung +1 hồ sơ, Paid), `101_user_add_ons.sql`. Không backfill: Add-on bán trước đây
chỉ có lượt AI, vẫn nằm trong `credit_lots`.

Mỗi Gói bổ sung đã Paid có ít nhất một phần cộng thêm lớn hơn 0 tạo **một** dòng `user_add_ons` (unique theo giao dịch,
áp lại không tạo thêm). Dòng này còn hiệu lực khi `StartAt <= now < ExpiresAt`. Lượt AI và lượt gửi duyệt nằm trong `credit_lots`, không tạo dòng này.

| Sự kiện | Phần cộng thêm |
|---|---|
| Chu kỳ hết hạn bình thường | `ExpiresAt` = ngày kết thúc chu kỳ nên tự hết, không cần job |
| Nâng Gói Đọc → Gói Sáng tạo | Chuyển sang chu kỳ mới, hết cùng chu kỳ mới |
| Gia hạn sớm, hạ gói (xếp lịch) | Không đổi, hết cùng chu kỳ đang dùng |
| Kích hoạt sớm vì hết lượt đọc thư viện (mục 4.1) | Giữ hạn cũ. Hồ sơ và trợ lý viết cộng thêm vẫn dùng đến hạn; lượt đọc thư viện cộng thêm **không** mang sang chu kỳ mới |
| Lúc áp không còn chu kỳ (ví dụ Admin đánh dấu đã trả muộn) | Hiệu lực 1 tháng từ lúc trả; hồ sơ và trợ lý viết cộng vào mức Miễn phí; lượt đọc thư viện cộng thêm không áp dụng |

Cách cộng vào quyền lợi (Creator không được cộng):

- `maxChildProfiles` và `writingAssistPerDay` cộng tổng các dòng còn hiệu lực.
- Lượt đọc thư viện chỉ cộng các dòng gắn với chu kỳ đang dùng. Hạn mức gốc là `null` (không giới hạn) thì vẫn `null`.
  Chu kỳ kế tiếp chỉ kích hoạt sớm khi đã dùng hết cả phần mua thêm.
- Mức nâng riêng của Admin (`WeeklyNewLibraryStoriesOverride`) áp sau cùng như trước.

Khi phần cộng thêm hết hạn, hồ sơ dư chuyển sang chỉ xem theo mục 10.4, không bị xoá. Không có endpoint mới.

## 11. Admin quản lý tài khoản phụ huynh

Chi tiết tài khoản trả `libraryStories.rule` cùng hạn mức và số đã dùng trong kỳ. Mỗi mục trong `currentCycle`,
`upcomingCycles` và `cycleHistory` có `libraryLimitRule` theo giao dịch của chu kỳ. Admin dùng `Opens` và `Reads` để hiển thị
số lượt đọc thư viện, và `NewStories` để hiển thị số truyện thư viện mới.

Bốn endpoint dưới đây yêu cầu quyền `parent.account.manage`, mặc định cấp cho Administrator.
API chỉ xử lý tài khoản có role `User` còn tồn tại.

| Endpoint | Đầu vào và kết quả |
|---|---|
| `GET /api/v1/admin/parents` | Lọc tùy chọn theo `status` (`Registered`, `Active`, `Suspended`), `plan` (`Free`, `Reading`, `Creative`), `hasChildren` (`true`: có hồ sơ trẻ, `false`: chưa có) và `search` (username, email hoặc họ tên, không phân biệt hoa thường). `pageIndex` mặc định 1, `pageSize` mặc định 20 và tối đa 100. Sắp xếp theo `createdAt` rồi `id` giảm dần; với `hasChildren=true` thì tài khoản nhiều hồ sơ trẻ đứng trước. |
| `GET /api/v1/admin/parents/{parentUserId}` | Trả thông tin tài khoản, chu kỳ hiện tại, các chu kỳ đã trả trước, tối đa 12 chu kỳ trong lịch sử, 10 giao dịch mới nhất, hạn mức và mức dùng truyện thư viện, lượt AI, số hồ sơ trẻ, `childProfiles` (tuổi, nhóm tuổi và trạng thái từng hồ sơ, tạo trước đứng trước), lý do và thời điểm khóa. |
| `POST /api/v1/admin/parents/{parentUserId}/lock` | Nhận `{ "reason": "Lý do khóa" }`, dài 1–500 ký tự sau khi cắt khoảng trắng. Khóa tài khoản Active và trả bản ghi danh sách đã cập nhật. |
| `POST /api/v1/admin/parents/{parentUserId}/unlock` | Mở khóa tài khoản Suspended và trả bản ghi danh sách đã cập nhật. |

Gói hiện tại căn cứ vào chu kỳ Active tại thời điểm gọi. Tài khoản chỉ có chu kỳ đã hết hạn hoặc chu kỳ Scheduled thuộc gói `Free`.
API chỉ trả số lượng, tuổi và trạng thái hồ sơ trẻ, không trả tên, ảnh, ngày sinh hay lịch sử đọc của trẻ.

- **400** khi giá trị bộ lọc sai hoặc lý do khóa không hợp lệ.
- **403** khi người gọi thiếu quyền.
- **404** với thông báo “Không tìm thấy tài khoản phụ huynh” nếu ID không tồn tại, đã bị xóa hoặc thuộc role khác.
- **409** khi khóa tài khoản đã khóa (“Tài khoản phụ huynh này đã bị khóa.”), khóa tài khoản chưa hoạt động (“Chỉ khóa được tài khoản đang hoạt động.”), hoặc mở khóa tài khoản đang không bị khóa (“Tài khoản phụ huynh này không bị khóa.”).

Khóa thu hồi refresh token của phụ huynh, vô hiệu hóa access token cũ và kết thúc các phiên của trẻ. Các lượt vào qua cổng chung của trẻ bị từ chối trong thời gian khóa. Mã EasyLogin vẫn dùng được sau khi mở khóa và cả gia đình phải đăng nhập lại. Chu kỳ tiếp tục chạy, giao dịch vẫn được xử lý theo luồng hiện có. Nhật ký ghi `ParentAccountLocked` (lý do và số phiên trẻ đã kết thúc) hoặc `ParentAccountUnlocked`.

## 12. Số dư thu nhập cũ của phụ huynh

Tính năng phụ huynh chia sẻ truyện lên thư viện cộng đồng, gồm cả đơn đăng ký nhận thu nhập, đã bỏ
(spec `docs/superpowers/specs/2026-12-26-remove-parent-community-sharing-design.md`). Truyện đã chia sẻ rời thư viện; số dư đã có vẫn được chi.

- Quyền `parent.payout.view_own` (mặc định cho vai trò `User`) mở `GET /api/v1/creator-payouts/me` và `PUT /api/v1/creator-payouts/me/account`. Các API khác của Creator trả 403 cho phụ huynh.
- Phụ huynh **không có mức chi tối thiểu**: `minimumPayoutVnd = 0`, số dư lớn hơn 0 là nằm trong `GET /admin/creator-payouts/due` (`accountRole = "User"`) và chi được. Các điều kiện khác giữ nguyên: có tài khoản nhận tiền, hết thời gian tạm giữ sau khi đổi tài khoản, tài khoản đang Active, số tiền chi đúng bằng số dư.
- Lượt đọc hợp lệ trước lúc truyện rời thư viện vẫn được cộng ở lần chốt kỳ kế tiếp.
- `GET /Auth/me/delete-preview` trả `childProfiles` và `unpaidBalanceVnd`; không còn `publishedStoryCount`. Còn số dư thì `DELETE /Auth/me` cần `forfeitBalance: true` và `expectedForfeitVnd` bằng đúng số đã xem; số dư đã khác thì trả 409 `FORFEIT_BALANCE_CHANGED`.
- Moderator không duyệt công khai được truyện của tác giả không phải Content Creator: 409 `AUTHOR_CANNOT_PUBLISH`.
- Lượt gửi duyệt đã mua chưa dùng: hệ thống không tự hoàn tiền, Admin xử lý theo danh sách ở mục 7 của spec trên.
