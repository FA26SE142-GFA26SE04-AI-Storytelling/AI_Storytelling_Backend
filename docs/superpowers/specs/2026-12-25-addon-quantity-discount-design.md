# Mua Gói bổ sung theo số lượng, giảm giá khi mua nhiều — Thiết kế

Ngày: 2026-12-25. Phạm vi: Backend, Frontend, tài liệu. Không đụng ứng dụng Mobile.

Trạng thái: **người dùng đã duyệt ngày 2026-12-25**, plan đã duyệt cùng ngày. Người dùng đã chốt giá gốc truyện AI 45.000 đ và mức giảm 5–10% theo mẫu vẽ ngày 2026-12-25. Đã code trên nhánh `feat/addon-quantity-discount`; lớp CSS dùng tiền tố `.ppa-` vì `.pa-` đã thuộc trang tự viết truyện.

Làm trên nhánh và PR riêng, sau khi hai PR của `feat/ai-addon-validity` (Backend 390, Frontend 259) được merge: phần giao diện sửa tiếp đúng các file của PR đó.

## 1. Lý do

- Mỗi lần chỉ mua được đúng 1 truyện AI hoặc 20 lượt đọc. Nhà cần 5 truyện phải trả tiền 5 lần, mỗi lần chờ giao dịch trước xong.
- Người dùng muốn phụ huynh mua theo số lượng mình cần, kèm các mức gợi ý có giảm giá.
- Giá truyện AI 39.000 đ chỉ hơn chi phí ước tính 38.000 đ khoảng 1.000 đ, nên muốn giảm giá thì phải tăng giá gốc.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**

1. Phụ huynh chọn số lượng trong một lần mua, thấy tổng tiền và số tiền tiết kiệm trước khi trả.
2. Mức gợi ý và mức giảm do Admin chỉnh, không ghi cứng trong code.
3. Mọi mức bán truyện AI theo giá mặc định đều cao hơn chi phí ước tính.

**Không làm**

- Không đổi gói bổ sung của Creator (lượt AI, lượt gửi duyệt), gói tháng và hạn dùng của lượt.
- Không gộp nhiều loại lượt vào một giao dịch, không có giỏ hàng, mã giảm giá hay khuyến mãi theo thời gian.
- Không hoàn tiền phần chưa dùng.

**Phản mục tiêu**

- Trang web tự tính số tiền phải trả rồi gửi lên. Backend luôn là nơi tính và chốt.
- Mua nhiều hơn lại trả ít tiền hơn.
- Đổi giá hoặc mức giảm làm thay đổi giao dịch đã tạo.

## 3. Các cách đã cân nhắc

| Cách | Được | Mất |
|---|---|---|
| **A. Số lượng trên một gói + bậc giảm giá (chọn)** | Mua số bất kỳ; Admin chỉnh bậc; một gói cho mỗi loại lượt | Thêm cột, đổi API |
| B. Tạo sẵn nhiều gói (1, 3, 5 truyện…) | Không đổi Backend | Không mua được số tự chọn; danh sách gói dài |
| C. Tạo nhiều giao dịch cho một lần mua | Không đổi cách chốt lượt | Mỗi tài khoản chỉ được một giao dịch chờ; phụ huynh phải quét nhiều mã |

Cách A hợp với hệ thống hiện tại vì `PaymentTransaction` đã chốt `Amount`, `AiCredits` và `AddOnLibraryStories` lúc tạo; bước cộng lượt đọc các số đã chốt nên không phải đổi.

## 4. Giá và mức giảm mặc định

"Đơn vị" là nội dung một lần bán hiện tại của gói: 1 truyện AI, hoặc 20 lượt đọc.

| Gói | Giá một đơn vị | Bậc giảm (từ số đơn vị → %) | Tối đa mỗi lần mua |
|---|---:|---|---|
| Thêm truyện AI | **45.000 đ** (từ 39.000 đ) | 3 → 5%, 5 → 8%, 10 → 10% | 20 (20 truyện) |
| Thêm lượt đọc | 19.000 đ (giữ nguyên) | 3 → 5%, 5 → 10% | 10 (200 lượt) |

| Mua | Tổng tiền | Mỗi lượt | Còn lại sau chi phí AI ước tính hoặc phần trích quỹ |
|---|---:|---:|---:|
| 1 truyện AI | 45.000 đ | 45.000 đ | 7.000 đ |
| 3 truyện AI | 128.000 đ | ≈ 42.667 đ | 14.000 đ |
| 5 truyện AI | 207.000 đ | 41.400 đ | 17.000 đ |
| 10 truyện AI | 405.000 đ | 40.500 đ | 25.000 đ |
| 20 truyện AI | 810.000 đ | 40.500 đ | 50.000 đ |
| 20 lượt đọc | 19.000 đ | 950 đ | 13.300 đ |
| 60 lượt đọc | 54.000 đ | 900 đ | 37.800 đ |
| 100 lượt đọc | 85.000 đ | 850 đ | 59.500 đ |
| 200 lượt đọc | 171.000 đ | 855 đ | 119.700 đ |

Chi phí 38.000 đ/truyện là ước tính từ 01/01/2027, chưa gồm hạ tầng và phí thanh toán, chưa phải số đo. Truyện dài có thể tốn khoảng 53.000 đ, cao hơn giá bán. Cần theo dõi trang Chi phí AI sau khi bán.

Gói tháng vẫn lợi hơn: Gói Sáng tạo 129.000 đ có 3 truyện AI kèm 100 lượt đọc; Gói Đọc khoảng 817 đ mỗi lượt đọc.

## 5. Quy tắc

### 5.1 Tính tiền

- `phần trăm giảm` = mức của bậc cao nhất có `minQuantity <= quantity`; không có bậc nào thì 0.
- `tổng` = `giá × số lượng × (100 − phần trăm) / 100`. Khi phần trăm > 0 thì làm tròn **xuống** nghìn đồng; phần trăm = 0 thì giữ nguyên, không làm tròn.
- Tính bằng `long`, chỉ dùng số nguyên. Hàm tính là một hàm thuần trong `PlanRules`, dùng chung cho tạo giao dịch và kiểm tra cấu hình.

### 5.2 Số lượng khi mua

- `quantity` bỏ trống thì là 1, nên trang web cũ vẫn mua được như trước.
- `quantity < 1` hoặc lớn hơn `maxQuantity` của gói: 400 `Số lượng phải từ 1 đến {max}.`
- Gói không cho mua nhiều có `maxQuantity = 1`, gồm gói tháng và mọi gói của Creator.
- Lượt chốt trên giao dịch = lượt của gói × số lượng (`AiCredits`, `AddOnLibraryStories`). Quỹ Creator tính trên số tiền **sau giảm giá**, theo cách hiện tại.
- Các điều kiện khác giữ nguyên: phải đang có gói tháng, chỉ một giao dịch bổ sung chờ thanh toán.

### 5.3 Cấu hình của Admin

- Chỉ gói `AddOn` của phụ huynh bán **đúng một loại**: chỉ lượt AI hoặc chỉ lượt đọc. Gói có hồ sơ bé, trợ lý viết hoặc gộp nhiều loại phải để `maxQuantity = 1` và không có bậc giảm.
- `maxQuantity` từ 1 đến 100.
- Tối đa 5 bậc. Mỗi bậc: `minQuantity` từ 2 đến `maxQuantity`, `discountPercent` từ 1 đến 50. Bậc sau phải có cả số lượng và phần trăm lớn hơn bậc trước.
- Mua thêm một đơn vị không được làm tổng tiền giảm: kiểm mọi số lượng từ 1 đến `maxQuantity`; sai thì 400 `Mức giảm này làm mua {n+1} rẻ hơn mua {n}.`
- Tổng tiền của `maxQuantity` không vượt 100.000.000 đ; tổng lượt đọc không vượt 10.000; tổng lượt AI không vượt 100.000.
- Sửa gói mà không gửi hai trường mới thì giữ nguyên; các quy tắc trên vẫn kiểm trên giá trị cuối cùng. Thay đổi được ghi vào nhật ký như các trường khác.
- Trang quản lý không tự chặn giá bán thấp hơn chi phí AI, vì chi phí là số ước tính.

## 6. Backend

### 6.1 Dữ liệu

| Bảng | Cột mới | Ý nghĩa |
|---|---|---|
| `subscription_plans` | `MaxQuantity` integer, mặc định 1 | Số đơn vị tối đa mỗi lần mua |
| `subscription_plans` | `QuantityDiscounts` jsonb, cho phép null | Danh sách `{ minQuantity, discountPercent }`; null là không giảm |
| `payment_transactions` | `Quantity` integer, mặc định 1 | Số đơn vị đã mua |
| `payment_transactions` | `DiscountPercent` integer, mặc định 0 | Mức giảm đã áp |

Bậc giảm để trong một cột jsonb vì luôn đọc và ghi cả danh sách, không truy vấn riêng từng bậc.

Migration `AddAddOnQuantityDiscounts`:

- Thêm bốn cột. Giao dịch cũ nhận `Quantity = 1`, `DiscountPercent = 0`.
- Cập nhật dữ liệu theo cách của `AddMonthlyPlanLineup`: chỉ đổi khi vẫn còn giá trị mặc định cũ, để không ghi đè mức Admin đã chỉnh.
  - Thêm truyện AI: `Id = 4`, `AddOn`, `User`, 39.000 đ, 1 lượt AI → 45.000 đ, bậc và giới hạn ở mục 4.
  - Thêm lượt đọc: `AddOn`, `User`, tên `Thêm lượt đọc`, 19.000 đ, 20 lượt → bậc và giới hạn ở mục 4.
- `Down`: trả giá về 39.000 đ khi vẫn đúng là 45.000 đ, rồi bỏ bốn cột.
- Kiểm `HasData` trong `SubscriptionPlanConfiguration` để migration sinh ra không ghi đè giá đang có.

Cập nhật `Database/Seed/37_subscription_plans.sql` cho khớp.

### 6.2 API (chỉ thêm trường)

| DTO | Trường mới |
|---|---|
| `CreatePaymentTransactionRequestDto` | `Quantity` (`int?`) |
| `SubscriptionPlanDto`, `AdminSubscriptionPlanDto` | `MaxQuantity` (`int`), `QuantityDiscounts` (danh sách, rỗng khi không giảm) |
| `CreateSubscriptionPlanRequestDto`, `UpdateSubscriptionPlanRequestDto` | `MaxQuantity` (`int?`), `QuantityDiscounts` (danh sách, cho phép null) |
| `PaymentTransactionDto` (và bản Admin kế thừa) | `Quantity`, `DiscountPercent` |

### 6.3 File cần sửa

- `Domain/Entities/{SubscriptionPlan,PaymentTransaction}.cs` và cấu hình EF tương ứng.
- `Features/Payments/PlanRules.cs`: hàm tính mức giảm và tổng tiền.
- `Features/Payments/DTOs/PaymentDtos.cs`.
- `Features/Payments/Services/PaymentService.cs`: tạo giao dịch (kiểm số lượng, `Amount`, mã QR, số lượt chốt), tạo và sửa gói, nhật ký, các hàm chuyển DTO.
- `PaymentReconciliationService.cs` và `SubscriptionService.cs`: không đổi cách tính, vì đã đọc số chốt trên giao dịch; chỉ thêm test.

## 7. Frontend

### 7.1 Phần "Gói bổ sung" (theo mẫu đã duyệt)

- Vẫn chỉ hiện khi đang có gói tháng.
- Dòng phụ: `Chọn đúng số lượt nhà mình cần. Mua nhiều được giảm giá.` khi có ít nhất một gói có bậc giảm; ngược lại giữ câu hiện tại. Hạn dùng ghi ngay trên từng thẻ.
- Mỗi gói một thẻ. Gói có `maxQuantity > 1` có thêm:
  - **Ba ô gợi ý**: lấy các bậc giảm; nếu có ít hơn ba bậc thì thêm mức 1 đơn vị ở đầu. Nhiều hơn ba bậc thì lấy ba bậc đầu. Ô ghi số lượt và `Giảm {n}%`, mức không giảm thì ghi giá.
  - **Tự chọn**: nút bớt, số lượt, nút thêm, mỗi lần một đơn vị; khóa nút ở mức 1 và mức tối đa.
  - **Tổng tiền**: khi có giảm thì thêm giá gốc gạch ngang và `Tiết kiệm {tiền}`.
  - Nút `Mua {số} {truyện AI|lượt đọc} · {tổng}`.
- Mức chọn sẵn là **1 đơn vị**, để không đẩy phụ huynh mua nhiều hơn ý định.
- Gói bị khóa: hiện lý do như hiện tại, không hiện phần chọn số lượng.
- Backend cũ không trả `maxQuantity`: thẻ hiện như bây giờ.
- Số lượt và tổng tiền được đọc lên khi đổi (`aria-live="polite"`); ô gợi ý dùng `aria-pressed`; nút bớt và thêm có nhãn riêng cho từng loại.
- Điện thoại: hai thẻ xếp dọc, ba ô gợi ý vẫn một hàng ở 375px, nút cộng trừ cao ít nhất 44px.

### 7.2 Hộp xác nhận và thanh toán

- Hộp xác nhận ghi đúng số lượt đã chọn, tổng tiền và mức giảm: `Thêm 5 lượt tạo truyện AI`, `Đã giảm 8%, tiết kiệm 18.000 đ`.
- Màn mã QR lấy số tiền từ giao dịch Backend trả về. Nếu Admin vừa đổi giá, số này có thể khác số trên thẻ; khi khác thì báo `Giá vừa thay đổi. Số tiền cần trả là {tiền}.` trên màn mã QR.
- Gợi ý mua thêm trong hộp gia hạn mở hộp của gói AI với 1 đơn vị.
- Lịch sử giao dịch ghi `× {số lượng}` sau tên gói khi lớn hơn 1, cả trang phụ huynh và bảng giao dịch của Admin. Bảng giao dịch trong chi tiết phụ huynh giữ nguyên vì dùng API riêng.

### 7.3 Trang quản lý gói

Trong phần tạo và sửa Gói bổ sung của phụ huynh: ô `Số lượng tối đa mỗi lần mua` và danh sách bậc giảm (thêm, sửa, xóa), kèm bảng xem trước tổng tiền từng bậc. Báo lỗi theo mục 5.3. Gói không đủ điều kiện thì ẩn phần này.

### 7.4 File cần sửa

- `app/features/account/`: `ParentPlans.tsx`, `PaymentSection.tsx`, `PlanConfirm.tsx`, `addOnText.ts`; file mới `AddOnCard.tsx` (thẻ chọn số lượng) và `addOnPrice.ts` (tính tiền để hiển thị).
- `app/services/paymentService.ts`, `app/types/{backendContracts,adminPlan,planSettings}.ts`.
- `app/features/staff/`: `CreatePlanDialog.tsx`, `AdminSystem.tsx`, `planBenefits.ts`; file mới `plan-settings/QuantityDiscountSection.tsx`.
- `app/styles/features/children/children.css`, chỉ dùng biến màu và cỡ chữ có sẵn.

## 8. Trường hợp biên

| Trường hợp | Kết quả |
|---|---|
| Trang web cũ không gửi `quantity` | Mua 1 đơn vị |
| Admin đổi giá sau khi giao dịch đã tạo | Giao dịch giữ số tiền và số lượt đã chốt |
| Chuyển tiền muộn, giao dịch đã hết hạn | Theo quy tắc hiện tại, dùng số đã chốt |
| Chuyển sai số tiền | `MismatchAmount` như hiện tại |
| Webhook gửi lại | Chỉ cộng lượt một lần |
| Mua lượt đọc khi đang đọc không giới hạn | Trang web khóa thẻ như hiện tại |
| Nâng gói sau khi mua nhiều lượt | Theo quy tắc hiện tại của lượt mua thêm |
| Mua 20 truyện AI nhưng không dùng hết trong 90 ngày | Lượt còn lại hết hạn; hạn dùng ghi trên thẻ và trong hộp xác nhận |

## 9. Test cần viết

**Backend**

- Tính tiền: đủ các dòng ở mục 4; ngay dưới và ngay tại mỗi bậc; giá lẻ không giảm thì không làm tròn.
- Tạo giao dịch: bỏ trống số lượng; 0, số âm, vượt tối đa; gói tháng và gói Creator với số lượng 2; mã QR, `Amount`, `AiCredits`, `AddOnLibraryStories`, `DiscountPercent` đúng.
- Áp gói: 5 truyện AI thành 5 lượt hạn 90 ngày; 60 lượt đọc cộng vào chu kỳ; webhook lặp không cộng hai lần; quỹ Creator tính trên tiền sau giảm.
- Admin: từng quy tắc ở mục 5.3; sửa gói không gửi trường mới thì giữ nguyên; nhật ký có trường mới.
- Postgres: migration lên và xuống; giá Admin đã chỉnh không bị ghi đè; danh sách gói mẫu khớp.

**Frontend**

- Tính tiền khớp Backend ở các dòng của mục 4.
- Thẻ: ba ô gợi ý, cộng trừ, giới hạn hai đầu, tổng tiền và tiết kiệm, mức chọn sẵn, gói bị khóa, Backend cũ.
- Hộp xác nhận ghi đúng số lượng; bấm trả tiền gửi đúng `quantity`; báo khi số tiền Backend trả về khác.
- Lịch sử giao dịch có `× n`; form Admin gửi và kiểm lỗi đúng.
- Xem trên trình duyệt: máy tính, 375px, nền sáng và tối.

## 10. Tài liệu cần cập nhật

- `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`: bảng gói, trường mới, lỗi mới.
- `SEP490/docs/report5/package_design.md`: mục 4 (gói bổ sung), 6.2 và 6.4 (giá, phần còn lại).

## 11. Triển khai

1. Merge và deploy Backend trước. Migration tự đổi giá và thêm bậc giảm trên hệ thống thật.
2. Ngay sau đó truyện AI bán giá 45.000 đ cả trên trang web cũ, vì giá lấy từ Backend.
3. Deploy Frontend để hiện phần chọn số lượng.

Trước khi deploy, kiểm trên trang quản lý rằng gói "Thêm truyện AI" vẫn là 39.000 đ và 1 lượt; nếu Admin đã sửa thì migration bỏ qua và phải chỉnh tay.

## 12. Ràng buộc

- Không đọc, in hoặc chép nội dung file cấu hình bí mật hay connection string.
- Không xóa dữ liệu; migration không xóa hay sửa giao dịch cũ ngoài việc thêm cột có giá trị mặc định.
- Truyện AI tạo từ lượt mua thêm vẫn qua đủ bước kiểm duyệt như hiện tại.
