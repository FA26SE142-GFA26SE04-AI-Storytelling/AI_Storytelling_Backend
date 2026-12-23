# Ảnh học liệu bị giới hạn tốc độ không được tính là một lần thử hỏng

Ngày: 2026-12-22

## Lý do
Ở chế độ "Tự chọn từng phần" (`mediaMode = choose`), ảnh học liệu (Đoán tranh, Ai nói câu này...) được tạo kèm trong task tạo giọng đọc
(`EnsureCreatorLearningMediaAsync`). Khi Google trả 429, mỗi lần gọi vẫn trừ lượt thử của ảnh. Trên prod ngày 22/12/2026, ảnh hết lượt
sau khoảng 2 phút (`ILLUSTRATION_RETRY_EXHAUSTED`) và cả gói media báo lỗi, dù giọng đọc đã đủ 7/7.
Tranh truyện và luồng tạo tự động đã có quy tắc hoãn (`IsProviderDeferral`); task giọng đọc thì chưa.

## Mục tiêu
- Ảnh học liệu bị hoãn trong task giọng đọc không trừ lượt thử của ảnh lẫn của task, và chờ đúng `RetryAfter` rồi thử lại.

## Không làm
- Không đổi API, DTO, schema, giới hạn lượt thử hay luồng tạo tự động.
- Không đổi cách thử lại khi chính giọng đọc bị giới hạn tốc độ.
- Không tách ảnh học liệu thành task riêng.

## Quy tắc
1. Lỗi hoãn là các mã trong `IsProviderDeferral` (429 ảnh, cooldown, circuit mở) xảy ra trước khi có ảnh.
2. Chỉ áp dụng khi lỗi phát sinh ở bước tạo ảnh học liệu của task giọng đọc: ảnh về `Queued` và trả lại lượt, task về `Pending` và trả lại lượt.
3. Giọng đọc đã `Ready` giữ nguyên, không tạo lại và không bị trừ lượt.
4. Ảnh không đạt kiểm tra an toàn hoặc độ khớp vẫn tính là một lần thử; không bỏ qua kiểm tra nào.

## File
- `MediaGenerationService.CreatorUploadTasks.cs`, `MediaGenerationService.cs`
- Test: `CreatorMediaUploadTests.cs`

## Test
- Ảnh học liệu bị hoãn 4 lần (nhiều hơn số lượt thử): lượt thử giữ 0, task `Pending`, chờ đúng thời gian; lần sau thành công và không tạo lại giọng.
- Ảnh không đạt kiểm tra: vẫn bị tính lượt thử, task không được hoãn.
