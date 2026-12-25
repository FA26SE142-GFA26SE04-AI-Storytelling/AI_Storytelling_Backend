# Bộ gói tháng và gói bổ sung mới — Thiết kế

Ngày: 2026-12-25. Phạm vi: Backend, Frontend, tài liệu. Không đụng ứng dụng Mobile.

Trạng thái: người dùng đã duyệt bộ gói (giá, quyền lợi, quy tắc gói tháng) ngày 2026-12-25. Bản thiết kế cũng đã được duyệt cùng ngày. Plan: `docs/superpowers/plans/2026-12-25-monthly-plan-lineup.md`. Nó thay toàn bộ nội dung cũ của file.

## 1. Lý do

- **Lượt AI đang bán lỗ.** Google tăng gấp đôi giá văn bản và giọng đọc từ **01/01/2027**. Khi khách dùng hết lượt, Gói Sáng tạo, Gói bổ sung và Gói Creator đều lỗ.
- **Thiếu bậc giữa.** Nhà có nhiều bé đọc nhiều nhưng không cần AI không có gói phù hợp.
- **Quy tắc không đồng nhất.** Gói phụ huynh theo tháng, còn Gói Creator mua một lần và không hết hạn. Người dùng muốn mọi gói đều là gói tháng: hết hạn thì quyền lợi của gói hết cùng lúc.

### Chi phí một truyện AI (ước tính)

| Khoản | Truyện trung bình, từ 01/01/2027 |
|---|---:|
| Văn bản | 14.300 đ |
| Ảnh, gồm 1 ảnh vẽ lại | 9.800 đ |
| Kiểm tra ảnh | 2.200 đ |
| Giọng đọc, gồm câu đố và hoạt động nghe | 8.100 đ |
| Nghe lại để căn chữ | 3.200 đ |
| **Tổng** | **≈ 38.000 đ** |

Truyện ngắn khoảng 32.000 đ, truyện dài có 3 ảnh vẽ lại khoảng 53.000 đ. **Đây là ước tính, chưa phải số đo.** Giả định: 25.000 đ/USD; 173.000 token văn bản, chia 70% vào và 30% ra; ảnh vẽ chung tấm 4K nhân 1,8 vì production bật chế độ ưu tiên; 12 phút giọng đọc; 8 phút nghe lại. Giá văn bản đọc trực tiếp từ trang giá của Google; giá ảnh và giọng đọc lấy từ bản tóm tắt, phải đối chiếu lại trước khi deploy (mục 11).

## 2. Bộ gói đã duyệt

### Gói tháng

| Gói | Loại | Giá | Quyền lợi mỗi chu kỳ | Thay đổi |
|---|---|---:|---|---|
| Gói Đọc | `Reading` | 49.000 đ | 60 lượt đọc, 4 hồ sơ, 5 trợ lý/ngày, lộ trình mẫu | Giữ nguyên |
| Gói Đọc Gia đình | `Reading` | 89.000 đ | 120 lượt đọc, 6 hồ sơ, 5 trợ lý/ngày, lộ trình mẫu | Mới |
| Gói Sáng tạo | `Creative` | 129.000 đ | 3 lượt AI, 100 lượt đọc, 4 hồ sơ, 20 trợ lý/ngày, lộ trình mẫu | Từ 99.000 đ, 4 lượt AI |
| Gói Creator | `CreatorMonthly` | 129.000 đ | 3 lượt AI, 10 lượt gửi duyệt | Từ gói mua một lần 99.000 đ, 6 AI + 20 gửi duyệt |
| Gói Gửi duyệt | `CreatorMonthly` | 49.000 đ | 20 lượt gửi duyệt | Mới |

### Gói bổ sung (loại `AddOn`)

| Gói | Đối tượng | Giá | Cộng thêm | Thay đổi |
|---|---|---:|---|---|
| Thêm truyện AI | Phụ huynh | 39.000 đ | 1 lượt AI | Đổi tên từ "Gói bổ sung", từ 29.000 đ, 2 lượt AI |
| Thêm lượt đọc | Phụ huynh | 19.000 đ | 20 lượt đọc | Mới |
| Thêm lượt AI | Creator | 39.000 đ | 1 lượt AI | Mới |
| Thêm lượt gửi duyệt | Creator | 19.000 đ | 5 lượt gửi duyệt | Mới |

### Mức miễn phí

- Phụ huynh: giữ nguyên (1 hồ sơ, 7 lượt đọc/tuần, 1 lượt AI dùng thử, 5 trợ lý/ngày, 2 lượt gửi duyệt/tháng).
- Creator: **1** lượt AI/tháng (từ 2), giữ 5 lượt gửi duyệt.
- Creator đối tác: **3** lượt AI/tháng (từ 6), giữ 10 lượt gửi duyệt.

## 3. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**

1. Mọi môi trường có đúng bộ gói ở mục 2.
2. Creator mua gói tháng có ngày bắt đầu, ngày hết hạn, gia hạn nối tiếp và nhắc gia hạn, giống phụ huynh.
3. Mỗi nhóm khách có cách mua thêm loại lượt mình có thể hết giữa tháng (trừ lượt gửi duyệt của phụ huynh).
4. Tiền bán thêm lượt đọc được trích vào quỹ tác giả.

**Không làm**

- Không có gói 6 tháng, 12 tháng, không tự gia hạn, không hoàn tiền phần ngày còn lại.
- Không bán thêm lượt gửi duyệt cho phụ huynh. Không bán riêng hồ sơ trẻ hoặc trợ lý viết.
- Không giới hạn "đọc to" (đang lưu nhưng chưa áp dụng), không quảng cáo nó như một quyền lợi.
- Không đổi model AI. Việc thử model rẻ hơn là việc riêng.
- Không đổi quy trình duyệt nội dung hay kiểm tra an toàn. Mua gói không giúp truyện được ưu tiên duyệt.

**Phản mục tiêu** (xảy ra thì coi như làm hỏng)

- Lượt Creator đã mua theo cam kết "không hết hạn" bị mất hoặc bị đặt hạn.
- Khách đã trả tiền hoặc đang chờ chuyển khoản bị đổi giá, bị giảm lượt.
- Ghi đè giá, quyền lợi hoặc cấu hình mà Admin đã tự chỉnh.
- Creator mua gói rồi lượt đọc trong nhà mình được tính vào thu nhập tác giả.
- Quỹ tác giả của kỳ đã qua thay đổi.

## 4. Phương án

| Cách | Đánh giá |
|---|---|
| **A. Thêm loại `CreatorMonthly`, ngừng bán `CreatorPack` (chọn)** | Giao dịch cũ vẫn đi theo nhánh cũ nên giữ đúng cam kết. Báo cáo cũ không đổi. Phải bổ sung loại mới ở các nơi liệt kê loại gói. |
| B. Đổi nghĩa `CreatorPack` thành gói tháng | Ít chỗ sửa hơn, nhưng giao dịch chờ và lịch sử trộn hai nghĩa, dễ đặt nhầm hạn cho lượt cũ. |
| C. Viết lại thành hệ gói chung, quyền lợi khai báo tự do | Linh hoạt nhất nhưng thay đổi quá lớn so với nhu cầu. |

Giá trong database đổi bằng migration có điều kiện, theo tiền lệ `ApplyCreativePlanLibraryLimitAndFund`. Không sửa `HasData` để EF tự cập nhật, vì cách đó ghi đè giá Admin đã chỉnh.

## 5. Quy tắc nghiệp vụ

**Gói tháng**

1. Mỗi tài khoản có tối đa một chu kỳ đang dùng. `CreatorMonthly` dùng chung `UserSubscription` và luồng chu kỳ hiện có.
2. Mua cùng gói, hoặc chuyển sang gói không phải nâng cấp: chu kỳ mới nối sau chu kỳ cuối.
3. **Nâng cấp có hiệu lực ngay** khi:
   - từ `Reading` sang `Creative` (như hiện tại, gồm cả Gói Đọc Gia đình sang Gói Sáng tạo); hoặc
   - hai gói khác nhau, cùng `PlanType`, và giá hiện tại của gói mới cao hơn gói đang dùng. Áp dụng cho Gói Đọc lên Gói Đọc Gia đình và Gói Gửi duyệt lên Gói Creator.
4. Khi nâng cấp: ngày còn lại của gói cũ không quy đổi. Lượt AI và lượt gửi duyệt chưa dùng của chu kỳ cũ vẫn dùng được đến ngày hết hạn ban đầu. Phần mua thêm còn hiệu lực chuyển sang chu kỳ mới. Các chu kỳ đã trả trước dời ra sau.
5. Bắt đầu mỗi chu kỳ, cấp lượt AI và lượt gửi duyệt đã chốt trên giao dịch, nguồn `Cycle`, hết hạn cùng chu kỳ. Quy tắc này áp dụng ở cả ba nơi đang cấp lượt chu kỳ: áp gói ngay, chuyển sang chu kỳ kế tiếp, và mở sớm chu kỳ khi hết lượt đọc.
6. Mở sớm chu kỳ kế tiếp khi hết lượt vẫn chỉ áp dụng cho lượt đọc của phụ huynh. Creator hết lượt giữa chu kỳ thì mua thêm.

**Khi gói hết hạn:** lượt chưa dùng của gói và phần mua thêm hết hiệu lực; tài khoản về mức miễn phí. Truyện, tiến độ đọc và thu nhập giữ nguyên. Hồ sơ trẻ vượt mức xử lý như hiện tại. Lượt được trả lại do lỗi hệ thống vẫn có 7 ngày dùng thêm như hiện tại.

**Gói bổ sung**

7. Chỉ mua khi có gói tháng đang hiệu lực và chu kỳ còn hơn 15 phút, mua nhiều lần được, hết hạn cùng chu kỳ. Tiền về sau khi chu kỳ đã hết thì dùng được 1 tháng từ lúc trả, như hiện tại.
8. `AddOn` của phụ huynh được bán lượt AI, lượt đọc, hồ sơ trẻ, trợ lý viết; không bán lượt gửi duyệt. `AddOn` của Creator chỉ được bán lượt AI và lượt gửi duyệt. Phải có ít nhất một phần lớn hơn 0.
9. Câu báo khóa của Creator: "Hãy đăng ký Gói Creator hoặc Gói Gửi duyệt trước khi mua thêm lượt."

**Thứ tự trừ lượt:** giữ quy tắc hiện tại, lô hết hạn sớm nhất trừ trước. Vì vậy lượt miễn phí của tháng không phải lúc nào cũng trừ trước lượt trong gói; bỏ câu "Chỉ trừ sau khi dùng hết lượt miễn phí của tháng". Lượt cũ không hết hạn luôn trừ sau cùng.

**Gói Creator cũ (`CreatorPack`)**

10. Không hiện để mua, không tạo giao dịch mới, Admin không tạo mới hoặc mở bán lại được.
11. Giao dịch chờ tạo trước khi deploy vẫn nhận tiền theo giá cũ và cấp lượt không hết hạn. Lượt đã mua giữ nguyên.

**Quỹ tác giả**

12. `Reading` 30%, `Creative` 20%, tính theo ngày của chu kỳ: giữ nguyên. Gói Đọc Gia đình là `Reading` nên tự góp 30%.
13. `AddOn` của phụ huynh có bán lượt đọc thì góp quỹ: dùng tỷ lệ `Reading` nếu không kèm lượt AI, tỷ lệ `Creative` nếu có kèm. Tỷ lệ được chốt trên giao dịch lúc tạo. Phần góp tính trọn vào kỳ chứa ngày trả tiền, vì ngày hết hạn của phần mua thêm có thể dời khi nâng cấp.
14. Giao dịch `AddOn` tạo trước thay đổi này không góp quỹ, để số liệu cũ không đổi. Gói của Creator không góp quỹ.
15. Khi tính lượt đọc hợp lệ, chỉ chu kỳ `Reading` hoặc `Creative` của phụ huynh được tính là "gia đình có gói". Hiện code nhận mọi `UserSubscription`; nếu không sửa, Creator mua gói tháng sẽ thỏa điều kiện này.

**Giải thưởng sự kiện "Gói Creator"**

16. Danh sách gói làm giải lấy từ `CreatorMonthly` đang bán. Giải vẫn cấp đúng số lượt AI và gửi duyệt của gói, **không hết hạn**, như hiện tại: đây là phần thưởng, không phải mua gói.
17. Giải đã chốt số lượt giữ nguyên. Sự kiện còn là bản nháp sẽ lấy 3 lượt AI và 10 lượt gửi duyệt khi gửi duyệt.

## 6. Kết quả dự kiến mỗi lần bán

Chi phí 38.000 đ mỗi truyện, dùng hết lượt, chưa trừ máy chủ, công kiểm duyệt và trợ lý viết:

| Gói | Vào quỹ | Chi phí AI | Còn lại | Hòa vốn khi một truyện tốn |
|---|---:|---:|---:|---:|
| Gói Đọc | 14.700 đ | 0 đ | 34.300 đ | – |
| Gói Đọc Gia đình | 26.700 đ | 0 đ | 62.300 đ | – |
| Gói Sáng tạo | 25.800 đ | 114.000 đ | **−10.800 đ** | 34.400 đ |
| Gói Creator | 0 đ | 114.000 đ | 15.000 đ | 43.000 đ |
| Gói Gửi duyệt | 0 đ | 0 đ | 49.000 đ | – |
| Thêm truyện AI / Thêm lượt AI | 0 đ | 38.000 đ | 1.000 đ | 39.000 đ |
| Thêm lượt đọc | 5.700 đ | 0 đ | 13.300 đ | – |
| Thêm lượt gửi duyệt | 0 đ | 0 đ | 19.000 đ | – |

**Người dùng đã biết và chấp nhận:** Gói Sáng tạo lỗ khoảng 10.800 đ nếu khách dùng hết lượt; nếu dùng khoảng 70% thì còn khoảng 23.000 đ.

## 7. Backend

**Domain và database**

- `PlanType` thêm `CreatorMonthly = 5`. Cột lưu dạng chuỗi tối đa 20 ký tự nên không đổi cấu trúc.
- `PaymentTransaction` thêm `AddOnFundPercent` (`int?`). Null nghĩa là không góp quỹ. Đây là thay đổi cấu trúc duy nhất.

**Migration `AddMonthlyPlanLineup`**, tạo trên `main` mới nhất, gồm cột trên và SQL dữ liệu:

| Đối tượng | Điều kiện | Thay đổi |
|---|---|---|
| Gói Id 3 | `Creative`, còn 99000 và 4 lượt | 129000, 3 lượt |
| Gói Id 4, giá | `AddOn`, còn 29000 và 2 lượt | 39000, 1 lượt |
| Gói Id 4, tên | Tên còn là "Gói bổ sung" và chưa có gói tên "Thêm truyện AI" | "Thêm truyện AI" |
| Gói Id 5, tên | `CreatorPack`, tên còn là "Gói Creator" | "Gói Creator (mua một lần)" |
| Mọi gói `CreatorPack` | – | `IsActive = false` |
| Sáu gói mới ở mục 2 | Chưa có gói chưa xóa cùng tên, không phân biệt hoa thường | Thêm mới, không ghi Id cố định |
| `plan_settings` Id 1, Creator | `CreatorMonthlyAiCredits = 2` | 1 |
| `plan_settings` Id 1, đối tác | `PartnerMonthlyAiCredits = 6` | 3 |

- Đổi tên Id 5 phải chạy trước khi thêm "Gói Creator" mới. Không ghi Id cố định vì Admin có thể đã tạo gói với Id lớn hơn 5.
- Gói Đọc Gia đình đặt `ReadAloudPerMonth = 60` như hai gói phụ huynh kia.
- Lượt miễn phí đã cấp trong tháng giữ nguyên; mức mới áp dụng từ lần cấp sau.
- `Down`: trả giá trị về mức cũ với điều kiện đang là mức mới; mở bán lại Id 5 và trả tên cũ. Gói mới chưa có giao dịch thì xóa; đã có giao dịch thì ngừng bán, và `CreatorMonthly` đổi thành `CreatorPack` vì code cũ không đọc được loại mới. Việc này mất thông tin loại gói, nên `Down` chỉ dành cho rollback khẩn cấp.
- Giữ nguyên `HasData` và giá trị mặc định của entity.

**`PaymentService`**

- `GetPlans`: ẩn `CreatorPack`; lấy chu kỳ đang dùng cho cả Creator để khóa hoặc mở gói bổ sung. Sắp xếp: gói tháng trước, gói bổ sung sau, rồi theo giá, rồi theo Id.
- `SubscriptionPlanDto` thêm `changeType`: `New`, `Renew`, `Upgrade`, `Switch`; null với gói bổ sung. Dùng chung một hàm quy tắc nâng cấp với `SubscriptionService` để màn hình và lúc áp gói không lệch nhau.
- `CreateTransaction`: từ chối `CreatorPack`; chốt `SubmitCredits` cho `CreatorMonthly` và `AddOn`; chốt `AddOnFundPercent` theo quy tắc 13. `CreatorMonthly` thuộc nhóm "gói tháng" khi chặn giao dịch chờ trùng.
- `CreatePlan`/`UpdatePlan`: Creator được tạo `CreatorMonthly` và `AddOn`, không tạo `CreatorPack`. Kiểm tra trường theo quy tắc 8. `CreatorMonthly` phải có lượt AI hoặc lượt gửi duyệt, và không có `Benefits`.
- Các câu lỗi đang nhắc "Gói nhà sáng tạo" hoặc chỉ nhắc Gói Đọc và Gói Sáng tạo phải đúng với Creator.

**`SubscriptionService`:** nhánh `CreatorMonthly` đi vào luồng gói tháng; cấp hai loại lượt qua một hàm chung; `AddOn` cấp thêm lượt gửi duyệt; quy tắc nâng cấp mới. Nhánh `CreatorPack` giữ nguyên.

**`PaymentReconciliationService`:** `CreatorMonthly` kiểm theo chu kỳ như gói tháng; `AddOn` cộng thêm lượt gửi duyệt khi xét đã áp gói chưa.

**`TokenQuotaService`:** `CreatorQuotaDto` thêm `plan`, `nextPlan` (dùng `QuotaPlanDto`). `CreatorCreditBalanceDto` thêm `planRemaining` (nguồn `Cycle`) và `addOnRemaining` (nguồn `AddOn`); `purchasedRemaining` chỉ còn là lượt cũ không hết hạn; `otherRemaining` trừ thêm hai phần mới. Câu báo hết lượt của Creator: "… Hãy chờ hạn mức tháng sau, đăng ký gói tháng hoặc mua thêm lượt."

**Quỹ và thống kê:** `CreatorFundCalculator` cộng `AddOn` theo `AddOnFundPercent` và ngày trả tiền. `CreatorStatisticsService` bỏ chu kỳ của gói dành cho Creator theo quy tắc 15. Hai danh sách loại gói trong thống kê doanh thu thêm `CreatorMonthly` và giữ `CreatorPack` cho dữ liệu cũ.

**Sự kiện:** `GetCreatorRewardPlansAsync` lấy `CreatorMonthly`.

Endpoint và quyền truy cập không đổi. Các trường DTO chỉ thêm, không xóa.

## 8. Frontend

- **Trang gói của phụ huynh:** hai nhóm "Gói tháng" và "Mua thêm". Nút theo `changeType`: Đăng ký, Gia hạn, Nâng cấp, Chuyển gói; nếu thiếu trường này thì dùng cách tính cũ. Câu xác nhận nâng cấp dùng tên gói đang dùng thay vì ghi cứng "Gói Đọc".
- Khi gói mới có ít hồ sơ trẻ hơn gói đang dùng, câu xác nhận phải nói rõ, giống cảnh báo giảm lượt đọc đã có. Trường hợp thường gặp là Gói Đọc Gia đình (6 hồ sơ, 120 lượt) lên Gói Sáng tạo (4 hồ sơ, 100 lượt).
- Khi hết lượt đọc, gợi ý mua "Thêm lượt đọc" hoặc nâng cấp nếu gói đó mua được.
- Dưới lưới gói của phụ huynh thêm câu: "Chia sẻ truyện lên cộng đồng: tạo tranh và giọng đọc cho bản chia sẻ dùng 1 lượt AI."
- **Trang gói của Creator:** hiện gói đang dùng, ngày hết hạn, chu kỳ kế tiếp; danh sách gói tháng và gói mua thêm thay cho một thẻ duy nhất. Lượt còn lại tách: tháng này, trong gói, mua thêm, "đã mua, không hết hạn", khác. Bỏ câu "Lượt mua không hết hạn" ở gói đang bán.
- **Admin:** form tạo và sửa gói hỗ trợ `CreatorMonthly` và `AddOn` cho Creator, bỏ `CreatorPack` khỏi danh sách tạo mới. `CreatorMonthly` hiện "/ tháng". Câu xác nhận thanh toán tay phân biệt gói tháng với gói cộng lượt. Nhãn thống kê có loại mới; nhãn nguồn `Cycle` và `AddOn` không còn ghi riêng "phụ huynh".
- Thông báo nhắc gia hạn đã có; kiểm tra khi Creator bấm vào thì mở đúng trang gói của Creator.

## 9. File cần sửa

**Backend** (`src/Core/...`)

- CREATE migration `AddMonthlyPlanLineup` và `.Designer.cs`; MODIFY model snapshot
- MODIFY `Domain`: `PlanType.cs`, `CreditSource.cs` (chỉ chú thích), `PaymentTransaction.cs`
- CREATE `Payments/PlanRules.cs`: quy tắc nâng cấp và `changeType` dùng chung
- MODIFY `Payments`: `PaymentService.cs`, `SubscriptionService.cs`, `PaymentReconciliationService.cs`, DTO gói
- MODIFY `TokenQuota`: `TokenQuotaService.Creator.cs`, DTO của Creator
- MODIFY `CreatorFundCalculator.cs`, `RevenueStatisticsService.cs`, `AdminStatisticsService.Revenue.cs`, `CreatorStatisticsService.cs`, `EventManagementService.Validation.cs`
- MODIFY `Database/Seed/37_subscription_plans.sql`, `Database/Seed/68_plan_settings.sql`

Trong seed, gói mới dùng Id 6 đến 11 theo thứ tự: Gói Đọc Gia đình, Gói Creator, Gói Gửi duyệt, Thêm lượt đọc, Thêm lượt AI, Thêm lượt gửi duyệt. Không sửa `39_payment_transactions.sql`: đó là giao dịch trong quá khứ.

**Frontend** (`src/app/...`)

- MODIFY `features/account/PaymentSection.tsx`, `CreatorQuotaPanel.tsx`, `addOnText.ts` và CSS tương ứng
- MODIFY `features/staff/CreatePlanDialog.tsx`, `AdminSystem.tsx`, `planBenefits.ts`, `RevenueByPlanDonut.tsx`, `admin-statistics/statLabels.ts`
- MODIFY `types/backendContracts.ts`, `types/planSettings.ts`, `types/adminPlan.ts`

**Tài liệu (Claude viết):** `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`; `docs/api/credit-token-impact-api-test-guide.html`, chỉ phần hướng dẫn chạy; `docs/report5/package_design.md` ở thư mục gốc SEP490. Spec và plan cũ là bản ghi lịch sử, không sửa.

## 10. Test

**Migration (Postgres)**

1. Database còn mặc định cũ → đúng bộ gói và cấu hình ở mục 2.
2. Admin đã chỉnh giá, số lượt, tên hoặc cấu hình → phần đó giữ nguyên.
3. Admin đã có gói trùng tên hoặc Id lớn hơn 5 → không lỗi, không tạo trùng.
4. Giao dịch và lô lượt cũ không đổi. `Down` chạy được cả khi gói mới đã có giao dịch.

**Mua và chu kỳ**

5. Creator mua gói tháng: có chu kỳ, cấp đủ hai loại lượt với đúng ngày hết hạn. Webhook và xác nhận tay cùng đến chỉ áp một lần.
6. Gia hạn: nối sau; chu kỳ kế tiếp bắt đầu thì cấp cả lượt gửi duyệt.
7. Hết hạn: lượt trong gói và phần mua thêm không dùng được; lượt miễn phí và lượt cũ không hết hạn vẫn còn.
8. Nâng cấp ngay: Đọc lên Gia đình, Gia đình lên Sáng tạo, Gửi duyệt lên Creator; phần mua thêm chuyển theo. Chiều ngược lại thì nối sau. `changeType` khớp kết quả thật trong mọi trường hợp.
9. Giao dịch chờ của `CreatorPack` vẫn cấp lượt không hết hạn; tạo giao dịch mới bị từ chối.
10. Gói bổ sung của Creator: bị khóa khi chưa có gói tháng, cấp đúng loại lượt khi có. Phụ huynh không mua được gói của Creator và ngược lại.
11. Admin tạo gói sai trường theo quy tắc 8 → 400.

**Quỹ và thống kê**

12. "Thêm lượt đọc" góp 5.700 đ vào kỳ trả tiền, không đổi khi nâng cấp dời ngày hết hạn. Gói bổ sung chỉ có AI và giao dịch cũ không góp.
13. Lượt đọc trong nhà của Creator đang có gói tháng không được tính là lượt đọc hợp lệ.
14. Doanh thu có `CreatorMonthly`; giao dịch `CreatorPack` cũ vẫn được tính.

**Sự kiện:** giải "Gói Creator" lấy đúng gói mới; giải đã chốt giữ số lượt.

**Frontend:** nhóm gói, nút theo `changeType`, cảnh báo giảm hồ sơ và lượt đọc, thẻ của Creator, trường hợp backend cũ chưa trả trường mới, form Admin.

Test cũ được đổi kỳ vọng chỉ khi nó khóa đúng giá, danh sách gói, mức miễn phí hoặc cách bán `CreatorPack` mà thiết kế này thay. Test khác hỏng thì dừng và báo.

Lệnh kiểm chứng: `dotnet build`; toàn bộ unit test; toàn bộ integration test với Postgres tạm; ở Frontend chạy test, eslint, tsc và build.

## 11. Triển khai

**Có thể làm ngay, trước 01/01/2027:** Admin sửa trên trang quản trị, không cần code: Gói Sáng tạo 129.000 đ/3 lượt, Gói bổ sung 39.000 đ/1 lượt, Gói Creator 129.000 đ/3 AI/10 gửi duyệt, lượt miễn phí Creator 1 và đối tác 3. Đến khi deploy, Gói Creator vẫn là gói mua một lần không hết hạn. Migration sau đó thấy giá trị đã đổi nên không đổi thêm.

**Trước khi deploy**

1. Xem **Báo cáo & thống kê → Chi phí AI** và đối chiếu chi phí trung bình một truyện. Trang này chưa tính phụ phí ưu tiên cho ảnh. Nếu ước tính cho 2027 cao hơn 39.000 đ thì xem lại giá, vì gói bán lẻ lượt AI bắt đầu lỗ dù chỉ bán một lượt.
2. Đối chiếu giá ảnh và giọng đọc trên trang giá của Google.
3. Kiểm tra không còn giao dịch chưa áp dụng có `AiCredits = null`: giao dịch đó lấy số lượt từ gói, tức là số mới.
4. Báo trước cho Creator rằng gói mới có thời hạn một tháng, còn lượt đã mua trước đây không hết hạn.

**Thứ tự:** Backend trước, Frontend ngay sau đó. Trong khoảng giữa, trang Creator cũ báo "Hiện chưa có Gói nhà sáng tạo"; các phần khác vẫn chạy. Nếu phải lùi Backend về bản cũ thì chạy `Down` trước, vì code cũ không đọc được `CreatorMonthly`.

**Ngày 01/01/2027:** Admin cập nhật đơn giá token và giọng đọc trong cấu hình. Không nhập sớm, vì chi phí được chụp theo giá lúc gọi AI.

**Sau khi deploy:** kiểm tra trang gói của hai vai trò, một lần mua thử, và theo dõi tỷ lệ gia hạn trong tháng đầu.

## 12. Ràng buộc

- Codex viết code, trừ khi người dùng cho phép Claude trong tin nhắn giao việc.
- Tạo nhánh mới từ `origin/main` ở mỗi repo. Thư mục Backend đang ở nhánh `feat/reader-webp-pictures` của việc khác; không trộn vào nhánh đó.
- Không chạy migration lên database thật. Không đọc, in hoặc chép `appsettings.*.json`, `.env`, connection string.
- Không commit, push hoặc mở PR khi người dùng chưa yêu cầu.

## 13. Các lựa chọn Claude tự quyết, cần người dùng xem

1. Nâng cấp trong cùng loại gói có hiệu lực ngay và không quy đổi ngày còn lại, giống Gói Đọc lên Gói Sáng tạo hiện nay.
2. Khi nâng cấp, lượt chưa dùng của chu kỳ cũ còn dùng được đến ngày hết hạn ban đầu.
3. Giải thưởng sự kiện "Gói Creator" vẫn cấp lượt không hết hạn.
4. Gói bổ sung có lượt đọc góp quỹ trọn vào kỳ trả tiền; giao dịch cũ không góp.
5. Đổi tên "Gói bổ sung" thành "Thêm truyện AI", và gói Creator cũ thành "Gói Creator (mua một lần)" trong lịch sử giao dịch.
