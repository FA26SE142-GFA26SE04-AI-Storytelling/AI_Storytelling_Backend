# Tính năng "Thử lại AI"

Tài liệu mô tả cách hoạt động của nhóm cấu hình **Thử lại AI**, đối chiếu với code và test trên môi trường local ngày 2026-12-28.

## 1. Tính năng này làm gì

Khi AI tạo truyện bị lỗi, người dùng được bấm **Thử lại**. Tính năng này đặt giới hạn cho việc đó, nhằm ba mục đích:

- **Không tốn tiền AI vô ích** khi hệ thống đang hỏng mà người dùng cứ bấm lại.
- **Không để người dùng mất lượt oan** vì lỗi không do họ.
- **Cho Admin tự chỉnh giới hạn** trên trang quản trị, không cần sửa code.

Áp dụng cho Phụ huynh và Nhà sáng tạo. Chỉ Admin được sửa.

## 2. Bốn cấu hình

Vào **Trang quản trị → Cấu hình hệ thống → Thử lại AI**.

| # | Tên trên màn hình | Mặc định | Cho phép | Khóa trong hệ thống |
|---|---|---:|---:|---|
| 1 | Số lỗi hệ thống liên tiếp để tạm khóa | 5 lần | 1–20 | `AiRetry_MaxConsecutiveSystemFailures` |
| 2 | Thời gian tạm khóa thử lại | 60 phút | 1–1440 | `AiRetry_CooldownMinutes` |
| 3 | Số lần thử lại học liệu và sửa độ dễ đọc | 5 lần | 1–20 | `AiRetry_MaxArtifactRetries` |
| 4 | Thời gian dùng thêm của lượt trả lại | 7 ngày | 1–30 | `AiRetry_RefundGraceDays` |

- Admin phải nhập lý do khi sửa. Hệ thống lưu lịch sử: giá trị cũ, giá trị mới, lý do, người sửa, thời điểm.
- Số 1, 2 và 3 có hiệu lực ngay, kể cả với truyện đang bị khóa.
- Số 4 chỉ áp dụng cho lượt được trả lại sau khi sửa.

## 3. Khái niệm

| Từ | Nghĩa |
|---|---|
| **Lượt** | Một lần tạo truyện bằng AI. Lượt được **giữ** khi gửi yêu cầu và chỉ bị **trừ** khi AI viết xong truyện, hoặc khi bỏ truyện mà không được trả lại (mục 6). |
| **Học liệu** | Từ vựng, câu hỏi đọc hiểu và hoạt động nghe, AI tạo sau khi viết xong truyện. |
| **Lỗi do hệ thống** | AI không phản hồi, hết giờ, sai định dạng, hoặc bản viết không đạt chuẩn độ dài, độ dễ đọc. |
| **Lỗi do người dùng** | Nội dung bị chặn vì phần người dùng nhập không phù hợp với trẻ. |

Nếu nội dung bị chặn mà không xác định được do ai, hệ thống xử lý có lợi cho người dùng: tính như lỗi hệ thống.

## 4. Khóa khi AI lỗi liên tiếp (cấu hình 1 và 2)

Áp dụng cho bước tạo dàn ý và viết truyện.

```mermaid
flowchart TD
    A[AI tạo dàn ý hoặc viết truyện] --> B{Thành công?}
    B -- Có --> C[Chuỗi lỗi liên tiếp kết thúc]
    B -- Không --> D{Lỗi do người dùng?}
    D -- Có --> E[Không tính vào chuỗi lỗi<br/>Người dùng phải sửa nội dung]
    D -- Không --> F{Đủ số lỗi liên tiếp?}
    F -- Chưa --> J{Lượt còn ngân sách AI?}
    F -- Đủ --> H[Khóa nút và hiện giờ mở lại]
    H --> I[Hết thời gian khóa]
    I --> J
    J -- Còn --> G[Cho bấm Thử lại, không mất thêm lượt]
    J -- Hết --> K[Phải dùng thêm 1 lượt mới thử lại được]
    G --> A
    K --> G
```

**Giờ mở khóa** = thời điểm lỗi gần nhất + thời gian tạm khóa.

Màn hình báo: *"Hệ thống đang gặp sự cố. Bạn có thể thử lại lúc 21:40."*

**Ví dụ** với 2 lần và 2 phút: lỗi lần 1 lúc 21:37:47, lỗi lần 2 lúc 21:38:01 thì khóa đến 21:40:01.

**Cần nhớ:**

- Hết giờ khóa thì nút mở, nhưng chuỗi lỗi **không về 0**. Nếu lần thử tiếp theo lại lỗi thì bị khóa tiếp ngay. Chuỗi chỉ kết thúc khi có một lần thành công, hoặc một lần lỗi do người dùng.
- Mỗi truyện đếm riêng. Truyện này bị khóa không ảnh hưởng truyện khác.
- Khóa này chỉ áp dụng cho truyện có lượt kèm ngân sách AI. Truyện cũ, tạo trước khi có ngân sách, không bị khóa.
- Hết giờ khóa chưa chắc thử lại được. Nếu truyện đã dùng hết ngân sách AI của lượt, hệ thống từ chối với mã `AI_TOKEN_BUDGET_EXHAUSTED`. Người dùng phải dùng thêm 1 lượt cho truyện đó để có ngân sách mới.
- Token của lần chạy lỗi do hệ thống không tính vào ngân sách của người dùng.

## 5. Giới hạn thử lại học liệu (cấu hình 3 và 2)

Áp dụng khi truyện đã viết xong nhưng phần học liệu bị lỗi, hoặc khi AI sửa lại truyện chưa đạt độ dễ đọc.

Bước này **không trừ lượt** của người dùng nhưng hệ thống vẫn tốn tiền AI, nên có giới hạn riêng. Hệ thống đếm **số lần người dùng bấm Thử lại** của truyện đó trong khoảng thời gian tạm khóa gần nhất. Đủ số lần thì khóa, dù các lần đó thành công hay lỗi.

**Giờ mở khóa** = thời điểm bấm của lần thử lại cũ nhất còn tính trong giới hạn + thời gian tạm khóa.

Màn hình báo: *"Bạn đã thử lại nhiều lần. Bạn có thể thử lại lúc 22:07."*

**Ví dụ** với 1 lần và 10 phút: bấm Thử lại lúc 21:57 thì khóa đến 22:07.

### So sánh hai loại khóa

| | Mục 4 | Mục 5 |
|---|---|---|
| Bước bị lỗi | Dàn ý, viết truyện | Học liệu, sửa độ dễ đọc |
| Đếm | Số lần **AI lỗi** liên tiếp | Số lần **người dùng bấm** Thử lại |
| Tính giờ từ | Lần lỗi gần nhất | Lần bấm Thử lại |
| Câu báo | "Hệ thống đang gặp sự cố" | "Bạn đã thử lại nhiều lần" |

## 6. Trả lại lượt khi bỏ truyện (cấu hình 4)

Khi người dùng bỏ một truyện AI chưa viết xong, hệ thống xét lần chạy dàn ý hoặc viết truyện gần nhất:

| Tình huống | Kết quả |
|---|---|
| AI chưa chạy lần nào | Trả lại lượt, giữ hạn cũ |
| Lần gần nhất lỗi do hệ thống, gói gốc còn hạn | Trả lại lượt, giữ hạn cũ |
| Lần gần nhất lỗi do hệ thống, **gói gốc đã hết hạn** | Trả lại lượt, **dùng thêm được số ngày ở cấu hình 4** |
| Như dòng trên, nhưng lượt đó là lượt đã được gia hạn trước đây hoặc lượt tặng trong sự kiện | Không gia hạn. Lượt về gói cũ đã hết hạn nên **không dùng được nữa** |
| Lần gần nhất lỗi do người dùng | Không trả lại |
| Lần gần nhất thành công, người dùng tự bỏ (ví dụ không thích dàn ý) | Không trả lại |

Hộp xác nhận nói rõ kết quả trước khi người dùng đồng ý, ví dụ: *"Bạn sẽ được trả lại 1 lượt, dùng được đến 22:19 ngày 31/12/2026."*

**Chống lợi dụng:**

- Hệ thống tạo riêng một phần lượt mới, không kéo dài gói cũ. Các lượt thừa đã hết hạn trong gói cũ không dùng lại được.
- Mỗi lượt chỉ được gia hạn một lần.
- Lượt tặng trong sự kiện không được gia hạn.

Bảng trên áp dụng cho truyện AI có lượt kèm ngân sách. Lượt cũ, không có ngân sách, vẫn được trả lại khi bỏ truyện. Truyện tự viết của Nhà sáng tạo thì không được trả nếu AI đã tạo học liệu bằng lượt đó.

## 7. Nằm ở đâu trong hệ thống

### API

| API | Dùng để |
|---|---|
| `GET /api/v1/admin/system-settings?group=AiRetry` | Admin xem cấu hình |
| `PUT /api/v1/admin/system-settings/{key}` | Admin sửa cấu hình |
| `GET /api/v1/admin/system-settings/{key}/history` | Admin xem lịch sử sửa |
| `GET /api/v1/stories/{storyId}/ai-budget` | Lấy giờ mở khóa và thông tin trả lượt |
| `POST /api/v1/stories/{storyId}/outline/retry` | Thử lại tạo dàn ý |
| `POST /api/v1/stories/{storyId}/generation/retry` | Thử lại viết truyện, học liệu |

Backend tự kiểm tra khóa, không chỉ dựa vào nút bị mờ. Gọi thẳng API khi đang khóa sẽ nhận lỗi **409**, mã `AI_RETRY_COOLDOWN`.

### Code chính

| Phần | File |
|---|---|
| Khai báo 4 cấu hình | Backend: `Features/SystemSettings/SystemSettingCatalog.cs` |
| Quy tắc khóa và trả lượt | Backend: `Features/TokenQuota/Services/TokenQuotaService.AiBudget.cs` |
| Tạo lượt dùng thêm | Backend: `Features/TokenQuota/Services/TokenQuotaService.cs` |
| Phân loại lỗi do ai | Backend: `Features/GenerationFailures/` |
| Nút Thử lại | Frontend: `features/story-workflow/CreditFailureActions.tsx` |
| Câu báo khóa và trả lượt | Frontend: `features/story-workflow/useStoryAiBudget.ts` |

### Bảng dữ liệu

| Bảng | Lưu gì |
|---|---|
| `system_settings`, `system_setting_histories` | Giá trị cấu hình và lịch sử sửa |
| `story_generation_jobs` | Từng lần AI chạy, kết quả và nguồn lỗi (`FailureSource`) |
| `story_authoring_operations` | Các lần thử lại học liệu (`learning-retry`) và sửa độ dễ đọc (`content-repair`) |
| `credit_usages` | Lượt đang giữ, đã trừ hoặc đã trả |
| `credit_lots` | Các gói lượt; lượt dùng thêm có `Source = RefundGrace` |

## 8. Kết quả kiểm thử

Test trên giao diện local ngày 2026-12-28, dùng số nhỏ để không phải chờ lâu. Cả 4 cấu hình đều đạt với cả hai loại tài khoản.

| Cấu hình | Số đặt khi test | Cách tạo tình huống | Phụ huynh | Nhà sáng tạo |
|---|---|---|---|---|
| 1. Số lỗi liên tiếp | 2 lần | Tắt AI local rồi duyệt dàn ý | Đạt | Đạt: lỗi lần 2 thì khóa |
| 2. Thời gian tạm khóa | 2 phút | Bật lại AI, chờ hết giờ | Đạt | Đạt: nút tự mở đúng giờ, truyện viết xong |
| 3. Thử lại học liệu | 1 lần, khóa 10 phút | Tắt AI khi bắt đầu tạo từ vựng | Đạt | Đạt: khóa sau 1 lần thử lại |
| 4. Dùng thêm | 3 ngày | Chuyển lượt đang giữ sang gói đã hết hạn trong database local, rồi hủy truyện | Đạt | Đạt: có đúng 1 lượt mới, hạn sau 3 ngày |

187 test tự động của phần lượt AI và danh mục cấu hình đều đạt.

Với tài khoản Nhà sáng tạo còn gọi thẳng API khi đang khóa, ở cả bước viết truyện và học liệu: Backend từ chối với mã `AI_RETRY_COOLDOWN`.

**Sửa độ dễ đọc** (cũng dùng cấu hình 3). Để tạo tình huống, chuẩn độ dễ đọc của một truyện thử được tạm nâng lên trong database local cho cao hơn điểm của truyện, rồi tắt AI. Lần sửa đầu gửi qua API, các lần sau bấm trên giao diện. Giới hạn đặt 2 lần, khóa 6 phút.

| Kiểm tra | Phụ huynh | Nhà sáng tạo |
|---|---|---|
| Sửa lỗi 2 lần thì khóa, API từ chối với mã `AI_RETRY_COOLDOWN` | Đạt | Đạt |
| Bản truyện cũ giữ nguyên khi sửa lỗi | Đạt | Đạt |
| Hết giờ khóa thì nút tự mở | Đạt (rút giờ khóa còn 2 phút) | Đạt (khóa 3 phút, test ngày 2026-12-29) |
| Thử lại học liệu và sửa độ dễ đọc đếm chung | Đạt: giới hạn 8 lần, 7 lần sửa thì chưa khóa, thêm 2 lần học liệu thì khóa | Đạt: giới hạn 2 lần, 1 lần mỗi loại thì khóa |
| Bật lại AI rồi thử lại thì có bản mới đạt chuẩn | Đạt: 59,68 lên 70,9 (chuẩn 61) | Đạt: 58,13 lên 63,97 (chuẩn 60) |

## 9. Cách demo nhanh

Dùng môi trường local và một hồ sơ bé để độ dễ đọc ở mức mặc định. Đặt ngưỡng quá cao thì AI dễ viết không đạt, lẫn với lỗi đang demo.

1. Admin đặt **2 lần** và **2 phút**.
2. Phụ huynh tạo truyện AI, chờ dàn ý hiện ra, chưa duyệt.
3. Tắt AI:

   ```powershell
   docker stop story-platform-backend-ai-api-1
   ```

4. Duyệt dàn ý, chờ lỗi, bấm **Thử lại**, chờ lỗi lần 2. Nút bị khóa và hiện giờ mở lại.
5. Bật lại AI:

   ```powershell
   docker start story-platform-backend-ai-api-1
   ```

6. Hết 2 phút, bấm **Thử lại**. Truyện được viết tiếp, không mất thêm lượt.
7. Trả cấu hình về mặc định: 5 lần, 60 phút, 5 lần, 7 ngày.

## 10. Câu hỏi có thể gặp khi bảo vệ

**Vì sao phải khóa, không cho thử lại thoải mái?**
Khi hệ thống AI đang hỏng, thử lại liên tục hầu như chắc chắn lỗi tiếp mà vẫn có thể tốn tiền. Khóa một lúc để hệ thống kịp hồi phục.

**Người dùng có mất lượt khi AI lỗi không?**
Không, nếu lỗi do hệ thống. Lượt được giữ để thử lại, hoặc được trả lại khi bỏ truyện.

**Người dùng có thể cố tình gây lỗi để dùng AI miễn phí không?**
Khó. Lỗi do nội dung người dùng nhập thì không được trả lượt, số lần thử lại có giới hạn, và lượt được gia hạn không gia hạn thêm lần nữa.

**Vì sao học liệu có giới hạn riêng?**
Vì lúc đó truyện đã viết xong và lượt đã bị trừ, nên thử lại học liệu không tốn thêm lượt. Không có giới hạn riêng thì có thể bấm mãi.

**Đổi cấu hình có phải khởi động lại hệ thống không?**
Không. Hệ thống đọc giá trị từ database mỗi khi kiểm tra.
