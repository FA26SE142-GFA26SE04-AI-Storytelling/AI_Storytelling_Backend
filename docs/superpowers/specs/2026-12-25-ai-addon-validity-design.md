# Lượt truyện AI mua thêm dùng được 90 ngày, gợi ý mua thêm khi hết lượt — thiết kế

- **Ngày:** 2026-12-25
- **Trạng thái:** đã triển khai trên nhánh `feat/ai-addon-validity` 2026-12-25 (Codex hết hạn mức, người dùng cho phép Claude code Task 1–4), chưa commit; plan: `docs/superpowers/plans/2026-12-25-ai-addon-validity.md`.
- **Phạm vi:** Backend và Frontend, chỉ tài khoản phụ huynh. Tạo nhánh mới từ `origin/main` ở cả hai repo.

## 1. Vì sao cần sửa

Phụ huynh dùng Gói Sáng tạo đã hết lượt truyện AI nhưng gói còn hạn. Gia hạn thì chu kỳ mới nối sau, nên chưa có lượt ngay. Cách có lượt ngay là mua "Thêm truyện AI" (39.000 đ), nhưng lượt này hết hạn cùng chu kỳ. Ví dụ mua ngày 25/12/2026, gói đến 8/1/2027, thì chỉ dùng được 14 ngày.

Các nền tảng truyện AI cho bé có ghi hạn lượt mua thêm đều cho dài hơn: KidsStoryteller 90 ngày; Childbook.ai và StoryPix không hết hạn khi tài khoản còn hoạt động. Hộp xác nhận gia hạn hiện cũng không nói rõ ngày nào có lượt AI mới.

## 2. Mục tiêu, không làm, phản mục tiêu

**Mục tiêu**
- Lượt truyện AI mua thêm dùng được 90 ngày từ lúc thanh toán, kể cả khi gói tháng đã hết hoặc đã sang chu kỳ mới.
- Hết lượt AI mà bấm gia hạn thì biết ngày nào có lượt mới và biết có thể mua thêm để dùng ngay.
- Xem được lượt mua thêm dùng đến ngày nào.

**Không làm**
- Không đổi luật gia hạn, nâng cấp, chuyển gói. Không thêm lựa chọn "bắt đầu chu kỳ mới ngay".
- Không đổi hạn của lượt đọc, hồ sơ bé, trợ lý viết mua thêm: vẫn hết hạn cùng chu kỳ.
- Không đổi gói bổ sung của Creator (lượt AI và lượt gửi duyệt).
- Không đổi giá, số lượt, điều kiện mua hay cách khóa mua khi gói sắp hết.
- Không kéo dài các lượt đã mua trước khi deploy. Không thêm migration.

**Phản mục tiêu**
- Nâng cấp gói làm lượt mua thêm **ngắn hạn đi**.
- Màn hình hứa 90 ngày nhưng hệ thống cấp theo chu kỳ, hoặc ngược lại.
- Lượt đọc mua thêm vô tình được kéo dài, làm lệch hạn mức chu kỳ và quỹ Creator.

## 3. Phương án

| Phương án | Kết luận |
|---|---|
| **A. 90 ngày từ lúc thanh toán** | **Chọn.** Dễ giải thích, giống KidsStoryteller, vẫn có hạn để giới hạn chi phí AI phải trả về sau |
| B. Không hết hạn | Loại. Giá bán 39.000 đ sát chi phí ước tính khoảng 38.000 đ/truyện; giữ lượt vô hạn thì chịu mọi lần tăng giá AI về sau |
| C. Hết hạn cuối chu kỳ kế tiếp | Loại. Phụ thuộc việc có gia hạn hay không, khó nói trước cho phụ huynh |

90 là hằng số trong code. `main` đã có `SystemSettingCatalog` cho Admin sửa cấu hình, nhưng không dùng ở đây: phụ huynh thấy số ngày trước khi trả tiền, nên nếu Admin đổi số giữa lúc tạo và lúc thanh toán giao dịch thì phải chốt số trên giao dịch, tức cần thêm cột và migration. Làm sau nếu cần.

## 4. Quy tắc nghiệp vụ

### 4.1 Hạn của lượt AI mua thêm

- Áp cho gói `PlanType.AddOn`, `Audience = User`, phần lượt `CreditType.AI`.
- `ExpiresAt = paidAt.AddDays(90)`, với `paidAt = transaction.PaidAt ?? now` như code hiện có. Áp như nhau dù lúc tiền về còn hay đã hết gói tháng.
- Gói bổ sung gộp nhiều phần: lượt AI 90 ngày, phần `UserAddOn` (lượt đọc, hồ sơ bé, trợ lý viết) vẫn theo `addOnExpiresAt` hiện tại.
- Gói bổ sung của Creator giữ nguyên hạn hiện tại.
- Giao dịch tạo trước deploy nhưng thanh toán sau deploy được tính 90 ngày.

### 4.2 Nâng cấp gói

`ApplyMonthlyPlanAsync` hiện đặt `lot.ExpiresAt = started.EndAt` cho mọi lô Add-on còn dư. Giữ nguyên dòng này thì lô 90 ngày bị rút còn khoảng 1 tháng. Đổi thành lấy **ngày muộn hơn** giữa hạn hiện có và `started.EndAt`. Chỉ cập nhật lô khi hạn thật sự đổi.

Quy tắc áp cho mọi lô Add-on, nên lô cũ và lô của Creator vẫn được dời như trước. Phần `UserAddOn` không đổi.

### 4.3 Thứ tự dùng lượt

Không đổi `OrderForUse`: lô sắp hết hạn dùng trước. Vì vậy lượt trong gói thường được dùng trước lượt mua thêm.

### 4.4 Khi gói tháng đã hết

Lượt mua thêm còn hạn vẫn dùng được, vì `GetUsableLotsAsync` chỉ xét hạn của lô.

## 5. API (chỉ thêm trường)

| DTO | Trường mới | Ý nghĩa |
|---|---|---|
| `SubscriptionPlanDto` | `AiCreditsValidDays` (`int?`) | `90` với gói bổ sung của phụ huynh có `AiCredits > 0`, kể cả khi đang bị khóa mua; còn lại `null` |
| `MyQuotaDto` | `AddOnCreditsExpiresAt` (`DateTime?`) | Hạn **sớm nhất** trong các lô Add-on lượt AI còn dùng được; không có thì `null` |

`AddOnExpiresAt` giữ nguyên giá trị (cuối chu kỳ), nay chỉ mô tả các phần không phải lượt AI của phụ huynh. Sửa chú thích trường cho đúng. Frontend cũ vẫn chạy và chỉ hiện hạn ngắn hơn thực tế, nên **deploy Backend trước, Frontend sau**.

## 6. Giao diện

### 6.1 Hộp xác nhận gia hạn hoặc chuyển gói

Áp khi đủ các điều kiện: phụ huynh có gói hiện tại; `totalRemaining <= 0`; gói định mua có `aiCredits > 0`; `changeType` là `Renew` hoặc `Switch`. Thêm vào sau câu về thời điểm bắt đầu:

> Bạn đã hết lượt truyện AI: {n} lượt của lần mua này dùng được khi chu kỳ mới bắt đầu.

Khi có gói bổ sung lượt AI đang mua được (`planType = AddOn`, `aiCredits > 0`, `isPurchasable`), thêm tiếp:

> Cần tạo truyện ngay thì chọn Huỷ rồi mua {tên gói} ({giá}).

Có nhiều gói thì chọn gói rẻ nhất. Với tài khoản trong ví dụ, đoạn đầu hộp là:

> Gia hạn Gói Sáng tạo (129.000 đ): chu kỳ mới bắt đầu sau ngày 8/1/2027, lượt hiện tại giữ nguyên. Bạn đã hết lượt truyện AI: 3 lượt của lần mua này dùng được khi chu kỳ mới bắt đầu. Cần tạo truyện ngay thì chọn Huỷ rồi mua Thêm truyện AI (39.000 đ).

Câu cũ "Nếu dùng hết lượt trước ngày đó…" đổi thành "Nếu dùng hết lượt đọc trước ngày đó…" để không bị hiểu là lượt AI (người dùng duyệt 2026-12-25; được đổi kỳ vọng của các test cũ khóa câu này).

Các ghi chú phía sau (giảm lượt đọc, giảm hồ sơ, chi tiết gói) giữ nguyên.

### 6.2 Sửa câu báo sai khi gia hạn Gói Sáng tạo lúc hết lượt đọc

Web đang báo chu kỳ mới bắt đầu "ngay khi thanh toán xong", nhưng Backend chỉ mở ngay lúc thanh toán khi gói vừa mua là `Reading`. Với gói khác, chu kỳ mở ở lần bé mở truyện thư viện tiếp theo. Khi `Renew`, đã hết lượt đọc, chưa có `nextPlan` và `planType` khác `Reading`, đổi thành:

> bạn đã dùng hết lượt đọc thư viện, nên chu kỳ mới bắt đầu khi bé mở truyện thư viện tiếp theo.

Gia hạn Gói Đọc giữ câu hiện tại. Không sửa luật Backend. Trong trường hợp này câu ở 6.1 vẫn đúng.

### 6.2b Màn "Thanh toán thành công" (người dùng duyệt 2026-12-25)

Câu "Gói đã được áp cho tài khoản của bạn." dễ làm phụ huynh tưởng lượt mới dùng được ngay. Khi gói vừa mua chưa bắt đầu ngay thì thay bằng (phần sau dấu `;` chỉ có khi `aiCredits > 0`):

- Gia hạn: `Chu kỳ mới bắt đầu từ ngày {ngày}; {n} lượt truyện AI của gói dùng được từ ngày đó.`
- Chuyển gói: `{tên gói} bắt đầu từ ngày {ngày}; …`
- Gia hạn gói khác Gói Đọc khi đã hết lượt đọc (6.2): `Chu kỳ mới bắt đầu khi bé mở truyện thư viện tiếp theo; {n} lượt truyện AI của gói dùng được từ lúc đó.`

Ngày là ngày trong hộp xác nhận, chốt lúc mở màn thanh toán: quota tải lại sau đó có thể đã gồm chu kỳ vừa mua. Đăng ký mới, nâng cấp, gói bổ sung, gia hạn Gói Đọc khi hết lượt đọc: giữ câu cũ. Creator dùng chung màn này nên cũng theo quy tắc trên.

### 6.2c Hộp xác nhận mua gói của phụ huynh, mẫu D (người dùng duyệt 2026-12-25)

Thay cho hộp chữ chung (`confirmDialog`) khi phụ huynh mua gói tháng hoặc gói bổ sung. Creator và mọi hộp xác nhận khác giữ nguyên. Câu chữ của hộp ở 6.1 và 6.3 chuyển thành các phần dưới đây; quy tắc khi nào hiện thì giữ nguyên.

- Bố cục: trái là cảnh đầm sen với hình của gói (`PlanArt`), phải là thông tin. Màn hẹp thì xếp dọc, nút luôn thấy ở đáy hộp.
- Đầu: việc sẽ làm (Đăng ký / Gia hạn / Nâng cấp / Chuyển gói / Mua gói / Mua thêm), tên gói, giá.
- Ô ngày bắt đầu:
  - Đăng ký mới: `Dùng ngay khi thanh toán xong`, phụ `Không tự gia hạn, không tự trừ tiền`.
  - Nâng cấp: `Dùng ngay khi thanh toán xong`, phụ `Số ngày còn lại của {gói cũ} không được quy đổi`.
  - Gia hạn: `Bắt đầu từ {ngày}`, phụ `Lượt hiện tại giữ nguyên đến ngày đó.`; gói có hạn mức lượt đọc theo chu kỳ thì thêm `Hết lượt đọc sớm hơn thì chu kỳ mới bắt đầu ngay.`
  - Chuyển gói: `Bắt đầu từ {ngày}`, phụ `Gói hiện tại vẫn dùng đến ngày đó`.
  - Đã hết lượt đọc: `Bắt đầu ngay khi thanh toán xong` hoặc `Bắt đầu khi bé mở truyện thư viện tiếp theo` (6.2), phụ `Bạn đã dùng hết lượt đọc thư viện`.
  - Gói bổ sung: hạn dùng. Không biết gói đang dùng: không có ô này, không hứa ngày.
- Quyền lợi: mỗi phần một dòng. Cảnh báo giảm lượt đọc hoặc hồ sơ bé: dòng riêng, chỉ khi có.
- Khung "Bạn đã hết lượt tạo truyện AI" (điều kiện như 6.1): `{Gia hạn|Chuyển gói} xong, {đến {ngày}|khi bé mở truyện thư viện tiếp theo} mới có {n} lượt mới.` Có gói bổ sung mua được thì có nút `Thêm {n} lượt dùng ngay · {giá}`: chuyển sang hộp xác nhận của gói bổ sung đó, chưa tạo giao dịch.
- Nút chính ghi việc và số tiền, không dùng màu cảnh báo xóa. Chỉ nút chính mới tạo giao dịch; Để sau, Escape, bấm nền chỉ đóng hộp. Phím Tab chỉ chạy trong hộp; đóng hộp thì con trỏ về nút đã mở.

### 6.3 Gói bổ sung lượt AI

- Phần "Gói bổ sung" chỉ hiện khi đang có gói tháng. Chưa có gói, hoặc chưa biết đang dùng gói nào, thì ẩn cả phần (người dùng yêu cầu 2026-12-25).
- Hộp xác nhận mua (`addOnConfirm`), khi có `aiCreditsValidDays`:
  - Chỉ có lượt AI: `Mua Thêm truyện AI (39.000 đ): thêm 1 lượt tạo truyện AI, dùng trong 90 ngày từ lúc thanh toán.`
  - Gộp nhiều phần: `…: thêm {các phần}. Lượt truyện AI dùng trong 90 ngày từ lúc thanh toán; phần còn lại hết hạn cùng gói ngày {ngày}.`
- Thẻ gói có lượt AI: thêm dòng nhỏ dưới giá `Lượt AI dùng trong 90 ngày`.
- Dòng dưới tiêu đề "Gói bổ sung": khi có ít nhất một gói trả `aiCreditsValidDays`, đổi thành `Mua lẻ khi thiếu lượt. Lượt đọc dùng đến hết gói tháng hiện tại; lượt truyện AI có hạn riêng.` Ngược lại giữ câu cũ.
- Thiếu `aiCreditsValidDays` (Backend cũ, gói Creator): giữ nguyên câu chữ hiện tại.

### 6.4 Dải "Gói đang dùng" (người dùng yêu cầu làm lại 2026-12-25)

Câu cũ `Trong đó 32 lượt không hết hạn` khó hiểu, và sai khi có lượt hoàn lại do lỗi hệ thống (`RefundGrace`, chỉ dùng thêm vài ngày nhưng nằm trong `otherCredits`). Thay bằng:

- Trái: hình của gói, tên gói, `Dùng đến {ngày}`, gói nối tiếp nếu có. Phải: hai ô "Truyện AI" và "Đọc truyện". Màn hẹp xếp dọc.
- Ô "Truyện AI" ghi tổng rồi tách từng phần, mỗi phần một dòng, chỉ phần > 0:
  - `{n} lượt của gói, dùng đến {ngày hết gói}` (`cycleCredits`)
  - 1 lượt: `1 lượt mua thêm, dùng đến {ngày}`; nhiều lượt: `{n} lượt mua thêm, sớm nhất hết hạn {ngày}`; Backend cũ không trả ngày thì không ghi ngày.
  - `{n} lượt được tặng hoặc còn từ trước`: phần còn lại của `totalRemaining` (dùng thử, Admin cấp, thưởng sự kiện, gói cũ, lượt hoàn). Không hứa "không hết hạn".
  - Chưa có gói và không có lượt mua thêm: ghi `Được tặng hoặc còn từ trước` và `Mỗi lượt tạo một truyện`, không lặp lại con số.
- Ô "Đọc truyện": thanh tiến độ, `Đã đọc {a}/{b} lần`, `Làm mới ngày {ngày}`.
- Kỳ tuần (gói Miễn phí): thêm `tuần này` sau số lượt còn lại. Hạn mức từ 1 đến 10 lượt vẽ mỗi lượt một lá sen thay cho thanh tiến độ: lá đặc là còn, lá rỗng là đã dùng.
- Backend không trả đủ số (bản cũ): ghi `Chưa xem được số lượt`, không để ô trống và không đoán.
- Nền là cảnh đầm sen (trăng, lau sậy, mặt nước), áp dụng cho mọi gói (người dùng duyệt mẫu 1).
- Lời mời nâng gói, chỉ khi chưa có gói: `Bé muốn đọc nhiều hơn? {tên gói} có {n} lần đọc mỗi tháng, {giá}/tháng.` kèm nút `Xem {tên gói}` mở hộp xác nhận (6.2c), chưa tạo giao dịch. Chọn gói rẻ nhất đang mua được và có nhiều lượt đọc hơn mức Miễn phí tính theo tháng 31 ngày; không có gói nào hoặc không biết mức Miễn phí thì không hiện.
- Mọi ngày trong dải ghi dạng `dd/MM/yyyy`. Nút "Mua thêm" khi hết lượt giữ nguyên quy tắc.

### 6.5 Thông báo hết lượt khi tạo truyện

Câu hiện tại bảo "nâng lên Gói Sáng tạo", không hợp với người đang dùng chính gói đó. Đổi ở cả `OutOfCreditsMessage` (Backend) và `BriefForm.tsx` thành:

> Bạn đã hết lượt tạo truyện AI. Hãy mua thêm lượt hoặc chọn gói có truyện AI.

Nút trong `BriefForm` đổi chữ "Nâng cấp gói" thành "Mua thêm lượt", vẫn mở `/app/account-payment`. Câu dùng chung cho cả người chưa có gói (chưa mua được gói bổ sung), nên không nêu tên gói cụ thể.

## 7. File cần sửa

**Backend** (`src/Core/StoryPlatform.Application/Features/`)

| File | Thay đổi |
|---|---|
| `Payments/PlanRules.cs` | Hằng `ParentAiAddOnValidDays = 90` và hàm trả số ngày cho một gói (null nếu không áp), dùng chung cho màn mua và bước cấp lượt |
| `Payments/Services/SubscriptionService.cs` | Mục 4.1 (nhánh `PlanType.AddOn`) và 4.2 |
| `Payments/DTOs/PaymentDtos.cs`, `Payments/Services/PaymentService.cs` | `AiCreditsValidDays` |
| `TokenQuota/DTOs/TokenQuotaDtos.cs`, `TokenQuota/Services/TokenQuotaService.cs` | `AddOnCreditsExpiresAt`; câu ở 6.5 |

**Frontend** (`src/app/`)

| File | Thay đổi |
|---|---|
| `types/backendContracts.ts` | Hai trường mới, tùy chọn |
| `features/account/PaymentSection.tsx` | 6.1, 6.2 |
| `features/account/addOnText.ts` | 6.3 |
| `features/account/ParentPlans.tsx` | 6.3, 6.4; CSS của trang nếu dòng nhỏ mới cần |
| `features/studio/BriefForm.tsx` | 6.5 |

## 8. Trường hợp biên

| Tình huống | Kết quả |
|---|---|
| Mua ngày 25/12/2026, gói đến 8/1/2027 | Lượt dùng đến 25/3/2027 |
| Tiền về khi gói tháng vừa hết | Vẫn 90 ngày từ `PaidAt` |
| Lô mua thêm còn 80 ngày, nâng cấp gói | Giữ 80 ngày |
| Lô mua thêm còn 10 ngày, nâng cấp gói | Dời đến cuối chu kỳ mới, như hiện nay |
| Lô đã hết hạn, nâng cấp gói | Không sống lại |
| Webhook gửi lại | Không cấp thêm, không đổi hạn |
| Còn lượt trong gói và lượt mua thêm | Dùng lượt hết hạn sớm hơn trước |
| Hết lượt AI, đã có gói kế tiếp, mua thêm một chu kỳ | Câu ngày bắt đầu lấy theo cuối gói kế tiếp như hiện nay; câu 6.1 vẫn đúng |
| Hết lượt AI nhưng gói bổ sung đang bị khóa | Chỉ hiện câu thứ nhất ở 6.1 |
| Creator mua thêm lượt | Không đổi |

## 9. Test

Viết test trước, chạy thấy fail, rồi mới sửa code.

### Test cũ được phép đổi kỳ vọng

Các test này khẳng định đúng luật cũ. Ngoài danh sách này, test cũ nào hỏng thì dừng và báo.

- `SubscriptionServiceTests.Apply_AddOn_WithActivePlan_GrantsLotExpiringAtCycleEnd`: hạn thành `Now.AddDays(90)`, đổi tên cho đúng.
- `SubscriptionServiceTests.Apply_AddOn_NoActivePlan_GrantsLotValidOneMonthFromPaidAt`: như trên.
- `SubscriptionPurchaseApiTests` (đoạn kiểm hai lô `Cycle` và `AddOn`): lô `AddOn` hết hạn 90 ngày sau `PaidAt` của giao dịch.
- `TokenQuotaServiceTests.EnsureWithinQuotaAsync_OnlyExpiredLots_ThrowsConflict`: chỉ dòng kiểm câu báo hết lượt, theo câu mới ở 6.5.
- Frontend `paymentSectionLibraryLimit.test.tsx`: chỉ các kỳ vọng về câu gia hạn Gói Sáng tạo khi hết lượt đọc (6.2), nếu có.

### Test mới — Backend

- Gói bổ sung gộp AI và lượt đọc: lô AI 90 ngày, `UserAddOn` hết hạn cuối chu kỳ.
- Nâng cấp khi lô còn 80 ngày: hạn không đổi. Test nâng cấp với lô còn 10 ngày hiện có vẫn phải pass nguyên trạng.
- Gói bổ sung AI của Creator: vẫn hết hạn cùng chu kỳ.
- `ListActivePlans`: `AiCreditsValidDays` là 90 với gói AI của phụ huynh (cả khi bị khóa), null với gói chỉ có lượt đọc, gói tháng và gói Creator.
- `GetMyQuota`: hai lô Add-on trả hạn sớm nhất; bỏ qua lô đã hết hạn, đã dùng hết hoặc khác nguồn; không có lô thì null.

### Test mới — Frontend

- Gia hạn khi hết lượt AI: có câu 6.1, có và không có gói bổ sung mua được. Còn lượt AI thì không có câu này.
- Gói Đọc (`aiCredits = 0`) và tài khoản Creator không có câu 6.1.
- Gia hạn Gói Sáng tạo khi hết lượt đọc hiện câu 6.2; Gói Đọc giữ câu cũ.
- `addOnConfirm`: chỉ AI, gộp nhiều phần, thiếu `aiCreditsValidDays`.
- Dải gói: 1 lượt, nhiều lượt, kèm lượt không hết hạn, thiếu `addOnCreditsExpiresAt`.

### Lệnh kiểm chứng

- Backend: `dotnet build`; `dotnet test` cho UnitTests và nhóm `SubscriptionPurchaseApiTests` của IntegrationTests.
- Frontend (trong `src/`): `npm test`, `npm run typecheck:strict`, `npm run lint`, `npm run build`.

## 10. Tài liệu cần cập nhật (Claude làm)

- `AI_Storytelling_Backend/docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`: bảng gói, `addOnExpiresAt`, hai trường mới.
- `docs/report5/package_design.md`: mục 3 "Hết lượt AI" và "Nâng cấp giữa kỳ", bảng Add-on mục 4.

## 11. Ràng buộc và rủi ro

- Không đổi guardrail, kiểm duyệt hay cách trừ lượt.
- **Biên lợi nhuận:** `package_design.md` ước tính khoảng 38.000 đ/truyện từ 01/01/2027, giá bán 39.000 đ. Hạn dài hơn khiến nhiều lượt được dùng hơn thay vì hết hạn, nên khoản lãi từ lượt bỏ phí giảm. Đợt này không đổi giá.
- Lượt đã bán trước deploy giữ hạn cũ. Trường hợp cần hỗ trợ thì Admin cấp bù bằng chức năng điều chỉnh lượt.
- Không commit, push, tạo nhánh hay worktree khi người dùng chưa yêu cầu.
