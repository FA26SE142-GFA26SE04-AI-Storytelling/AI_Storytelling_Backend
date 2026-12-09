# Webhook SePay không nhận giao dịch đã quá hạn, ghi dấu tiền chuyển trễ — Thiết kế

Ngày: 2026-12-09
Phạm vi: `AI_Storytelling_Backend` (chính) và một dòng nhãn ở `AI_Storytelling_Frontend`.
Nguồn: phát hiện khi validation diagram `DiagramSystem_updated_07-12-2026.drawio` (AD-01, SQ-02, SQ-03, ST-01).

## 1. Lý do

Giao dịch thanh toán có hạn 15 phút (`PaymentService.TransactionTtl`). Hiện có hai chỗ vênh nhau:

- Giao diện coi giao dịch là hết hạn ngay khi quá `ExpiresAt`: `PaymentService.MapToDto` trả `Status = "Expired"` và ẩn `qrCodeUrl`.
- `PaymentService.HandleWebhookAsync` chỉ lọc `Status == Pending`, không xét `ExpiresAt`. Worker `PaymentExpirySweepWorker` mới
  chuyển Pending sang Expired sau mỗi `IntervalMinutes` (mặc định 5, tối đa 60). Trong khoảng đó, tiền chuyển tới vẫn được nhận:
  giao dịch thành Paid và gói được áp, dù người dùng đã thấy "Expired".

Ngoài ra, tiền tới sau khi giao dịch đã Expired hiện bị webhook bỏ qua **không để lại dấu vết**. Admin chỉ biết khi đối chiếu sao kê
ngân hàng rồi dùng mark-paid.

Người dùng chọn (2026-12-09): webhook không áp gói cho giao dịch đã quá hạn; tiền tới trễ được ghi audit log để Admin xử lý tay.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Giao dịch Pending đã quá `ExpiresAt` khi webhook tới: chuyển `Expired`, không áp gói, ghi audit `PaymentLateTransfer`.
- Giao dịch đã `Expired` (gần đây) khi webhook tới: giữ nguyên trạng thái, ghi audit `PaymentLateTransfer`.
- Admin thấy tiền chuyển trễ trong nhật ký hoạt động (lọc theo action) và xử lý bằng mark-paid như hiện nay.

**Không làm**
- Không đổi luồng của giao dịch Pending còn hạn (đúng tiền → Paid và áp gói; sai tiền → MismatchAmount).
- Không đổi worker quét hết hạn, TTL 15 phút, mark-paid, đối soát (reconciliation).
- Không gửi thông báo cho người mua hay Admin khi có tiền trễ (có thể làm sau).
- Không hoàn tiền tự động.
- Không thêm thời gian ân hạn sau `ExpiresAt`.

**Phản mục tiêu**
- Giao dịch quá hạn vẫn thành Paid hoặc vẫn được áp gói qua webhook.
- Tiền chuyển trễ (trong khoảng tra cứu ở mục 4.3) không để lại dấu vết.
- Webhook trả lỗi (khác 200) cho tiền trễ, khiến SePay gửi lại liên tục.
- Đổi hành vi của test webhook hiện có (các test đó dùng `ExpiresAt` còn hạn).

## 3. Phương án đã chọn

Đã xét ba cách cho tiền tới trễ:

1. **Chuyển Expired ngay và ghi audit `PaymentLateTransfer`, áp dụng cả cho giao dịch đã Expired** — người dùng chọn.
2. Bỏ qua im lặng như với giao dịch đã Expired hiện nay — loại vì tiền thật không có dấu vết.
3. Cho thêm thời gian ân hạn sau `ExpiresAt` — loại vì "15 phút" trên giao diện không còn đúng.

## 4. Quy tắc nghiệp vụ

Sửa trong `PaymentService.HandleWebhookAsync`. Lấy `now = DateTime.UtcNow` **một lần** ở đầu hàm (sau bước xác thực) và dùng cho mọi so
sánh bên dưới.

### 4.1 Còn hạn hay quá hạn

Giao dịch Pending **còn hạn** khi `ExpiresAt > now`, cùng quy ước với `MapToDto` và với phần kiểm tra Pending trùng trong
`CreateTransactionAsync`. `ExpiresAt <= now` là quá hạn.

### 4.2 Thứ tự xử lý

1. Xác thực webhook như cũ (sai → `UnauthorizedException`, 401).
2. Tìm giao dịch có `TransactionCode` nằm trong `payload.Content` (không phân biệt hoa thường, như cũ), trong tập ứng viên ở 4.3. Ưu tiên
   giao dịch `Pending`; chỉ khi không có Pending khớp mới xét `Expired`.
3. Không có giao dịch khớp → return (200), như cũ.
4. Khớp **Pending còn hạn** → giữ nguyên luồng hiện tại (so số tiền, Paid hoặc MismatchAmount).
5. Khớp **Pending quá hạn** → bất kể số tiền đúng hay sai:
   - `Status = Expired`, `Update` + `SaveChangesAsync` (giống worker quét). Không đặt `PaidAt`, không đặt `SepayTransactionId`.
   - Ghi audit `PaymentLateTransfer` (mục 4.4).
   - Không gửi `PaymentConfirmed`, không gọi `ApplyPlanSafelyAsync`, không đặt `MismatchAmount`.
6. Khớp **Expired** → không đổi trạng thái, không lưu entity; chỉ ghi audit `PaymentLateTransfer`.
7. Mọi nhánh trên đều kết thúc bình thường (controller trả 200 `{ success: true }`).

### 4.3 Tập ứng viên

- Tất cả giao dịch `Pending` (như hiện nay).
- Giao dịch `Expired` có `ExpiresAt >= now - LateTransferLookback`, với hằng `private static readonly TimeSpan LateTransferLookback =
  TimeSpan.FromDays(7)` trong `PaymentService`. Mục đích: không phải tải toàn bộ giao dịch Expired từ trước tới nay mỗi lần webhook tới.
- Tiền tới sau 7 ngày kể từ hạn: không khớp, bị bỏ qua im lặng như hiện nay. *(Quyết định của Claude; Admin vẫn đối chiếu sao kê được.)*

### 4.4 Audit log `PaymentLateTransfer`

`_auditLogWriter.LogAsync(null, "PaymentLateTransfer", nameof(PaymentTransaction), transaction.Id, before, after)`:

- `before`: `{ status = <trạng thái trước khi xử lý> }` (`"Pending"` hoặc `"Expired"`).
- `after`: `{ status = "Expired", receivedAmount = payload.TransferAmount, expectedAmount = transaction.Amount,
  referenceCode = payload.ReferenceCode, expiresAt = transaction.ExpiresAt }`.

SePay chỉ gửi lại khi nhận mã khác 200, nên thông thường mỗi lần chuyển tiền có một dòng audit. Nếu SePay vẫn gửi trùng thì chấp nhận có
nhiều dòng; không chống trùng. *(Quyết định của Claude.)*

### 4.5 Admin xử lý

Không đổi API. Admin lọc nhật ký hoạt động theo action `PaymentLateTransfer`, đối chiếu sao kê, rồi gọi
`POST /api/v1/Payment/transactions/{id}/mark-paid` (đã nhận giao dịch Expired). Mark-paid áp gói như cũ.

## 5. File cần sửa

**Backend** (`AI_Storytelling_Backend`)
- `src/Core/StoryPlatform.Application/Features/Payments/Services/PaymentService.cs` — `HandleWebhookAsync`, hằng `LateTransferLookback`.
- `tests/StoryPlatform.UnitTests/Features/Payments/PaymentServiceTests.cs` — test mục 7.1.
- `tests/StoryPlatform.IntegrationTests/Api/SubscriptionPurchaseApiTests.cs` — test mục 7.2.

**Frontend** (`AI_Storytelling_Frontend`)
- `src/app/lib/auditLabels.ts` — thêm `PaymentLateTransfer: 'Tiền chuyển sau khi giao dịch hết hạn'` cạnh các nhãn `Payment*`.

Không đổi DTO, API, schema, migration.

## 6. Trường hợp biên

| Tình huống | Kết quả |
|---|---|
| Pending, `ExpiresAt` còn 1 giây, đúng tiền | Paid, áp gói (như cũ) |
| Pending, quá hạn 1 giây, đúng tiền | Expired, audit `PaymentLateTransfer`, không áp gói |
| Pending quá hạn, sai tiền | Expired (không phải MismatchAmount), audit `PaymentLateTransfer` |
| Expired, hạn cách đây 2 ngày | Giữ Expired, audit `PaymentLateTransfer` |
| Expired, hạn cách đây 8 ngày | Không khớp, không làm gì |
| Paid hoặc MismatchAmount khớp mã | Không khớp (không thuộc tập ứng viên), không làm gì (như cũ) |
| Nội dung chứa mã của một Pending còn hạn và một Expired | Xử lý Pending |
| SePay gửi lại cùng webhook trễ | Thêm một dòng audit; trạng thái không đổi |

## 7. Test cần viết

Viết test trước, chạy cho thấy fail, rồi sửa code.

### 7.1 Unit (`PaymentServiceTests`)

1. `HandleWebhookAsync_PendingPastExpiry_AmountMatches_SetsExpiredLogsLateTransferWithoutPlan`: helper tạo giao dịch với
   `expiresAt: DateTime.UtcNow.AddSeconds(-1)`. Kiểm `Status == Expired`, `PaidAt == null`, không gọi `ApplyPaidTransactionAsync`, không
   gửi notification, có audit `PaymentLateTransfer` với `receivedAmount`.
2. `HandleWebhookAsync_PendingPastExpiry_AmountDiffers_SetsExpiredNotMismatch`.
3. `HandleWebhookAsync_RecentlyExpired_LogsLateTransferWithoutStateChange`: giao dịch `Expired`, `ExpiresAt` = 2 ngày trước. Kiểm trạng thái
   vẫn `Expired`, `PaidAt == null`, không áp gói, có audit.
4. `HandleWebhookAsync_ExpiredBeyondLookback_NoOp`: `ExpiresAt` = 8 ngày trước. Không audit, không lưu.
5. `HandleWebhookAsync_PendingAndExpiredBothMatch_HandlesPending`.

Các test webhook hiện có phải pass nguyên vẹn, không sửa kỳ vọng.

### 7.2 Integration (`SubscriptionPurchaseApiTests`)

`Webhook_ForExpiredPendingTransaction_Returns200_DoesNotApplyPlan_AdminCanMarkPaid`:
- Tạo giao dịch Pending của một phụ huynh, đặt `ExpiresAt` về quá khứ qua `factory.WithDbAsync`.
- Gọi webhook đúng tiền → 200; giao dịch `Expired`; không có `UserSubscription` cho giao dịch đó; có dòng audit `PaymentLateTransfer`.
- Admin gọi mark-paid → 200; giao dịch `Paid`; có `UserSubscription`.

### 7.3 Lệnh chạy

```
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~PaymentServiceTests"
dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~SubscriptionPurchaseApiTests"
dotnet build
```

Frontend: `npm run build` (và `npm test` nếu có test cho `auditLabels`).

## 8. Tài liệu cần cập nhật (Claude làm sau khi review code)

- `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`, mục "Webhook và Admin": thêm quy tắc tiền trễ và action `PaymentLateTransfer`.
- `DiagramSystem_updated_07-12-2026.drawio`:
  - SQ-02: thêm nhánh "Pending quá hạn hoặc Expired" (Expired + `LogAsync(PaymentLateTransfer)`).
  - ST-01: transition `Pending → Expired` thêm "webhook after ExpiresAt".
  - AD-01, SQ-03: cập nhật ghi chú về tiền trễ.

## 9. Ràng buộc

- Giữ kiến trúc và convention hiện có; không đổi API, DTO, schema.
- Không commit, push. Không đọc `appsettings.*.json`, `.env` hay connection string.
- Hành vi với giao dịch Pending còn hạn phải giữ nguyên từng bước.
