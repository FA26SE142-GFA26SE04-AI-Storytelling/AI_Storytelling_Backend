# Admin quản lý hoạt động Trợ lý kể chuyện (Tale): thiết kế

Ngày: 2026-12-25, sửa 2026-12-26. Trạng thái: **đã duyệt và triển khai 2026-12-26**. Ảnh hưởng: Backend (Core) và Frontend (Admin, Phụ huynh, màn đọc của bé).

## 1. Lý do

- Tale chỉ bật/tắt được bằng cấu hình deploy. Khi Tale trả lời không ổn, Admin không tự dừng được.
- Admin không biết Tale đang mở hay tắt, được hỏi bao nhiêu, trả lời được bao nhiêu.
- Ngày 2026-12-26: phụ huynh đã bật hết công tắc nhưng Tale không hiện, vì production để `taleLiveAi: false`. Không màn hình nào nói điều đó.

Người dùng chốt:
- 2026-12-25: *"Tôi chỉ quản lí hoạt động còn chi phí để xét sau"*.
- 2026-12-26: *"nên thiết lập thêm admin cho việc quản lí hoạt động của trợ lý kể chuyện trước"*.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Admin tắt hoặc bật lại Tale trên web, có hiệu lực từ lần hỏi kế tiếp, có lý do và lịch sử.
- Admin thấy Tale đang ở trạng thái nào và **vì sao**.
- Admin thấy Tale hoạt động tốt hay không qua số liệu tổng hợp.
- Phụ huynh thấy rõ khi hệ thống chưa mở Tale.

**Không làm đợt này**
- Chi phí; giới hạn số lần gọi AI; chọn model; sửa câu lệnh AI.
- Theo dõi AI tạo truyện và kiểm tra an toàn (mục 9).
- Tắt Tale theo từng bé hay từng truyện; tự động tắt khi lỗi nhiều.

**Phản mục tiêu** (có chạy được vẫn coi là hỏng)
- Admin bật được Tale khi cấu hình deploy đang tắt, hoặc khi phụ huynh không đồng ý.
- Tắt Tale làm truyện dừng hoặc làm bé mất tiến độ đọc.
- Màn hình hoặc API trả về lời của bé, câu trong truyện, tên bé.
- Phải soạn hay duyệt lời thoại trước cho Tale.

## 3. Quy tắc bật/tắt

```
Tale hiện với bé = cấu hình deploy mở  VÀ  Admin đang bật  VÀ  phụ huynh cho phép
```

Admin chỉ thu hẹp được, không mở rộng được. Điều kiện của Google về độ tuổi và không lưu dữ liệu vẫn được xác nhận ở bước deploy.

| Deploy | Admin | Trang Admin hiện |
|---|---|---|
| Mở | Bật | **Đang hoạt động** |
| Mở | Tắt | **Admin đã tắt**: ai tắt, lúc nào, lý do |
| Tắt | Bất kỳ | **Chưa mở trên hệ thống này**. Công tắc bị khóa, kèm câu "Đội kỹ thuật cần mở ở cấu hình deploy sau khi đủ xác nhận từ Google" |

Mặc định Admin là "Bật", nên deploy xong mọi thứ chạy như trước. Production vẫn tắt cho tới khi cấu hình deploy được mở.

## 4. Phương án

| | **A. Dùng lại Cấu hình hệ thống (đề xuất)** | B. Bảng công tắc riêng | C. Đổi biến môi trường |
|---|---|---|---|
| Ưu | Có sẵn bảng, quyền, lịch sử, lý do bắt buộc, chống sửa trùng | Tách bạch | Không cần code |
| Nhược | Giá trị là số, nên bật/tắt lưu thành 1/0 | Thêm bảng, migration, quyền; làm lại thứ đã có | Phải deploy; Admin không tự làm được |

## 5. Nhóm "Trợ lý kể chuyện" trong trang Cấu hình hệ thống

Đổi ngày 2026-12-26: ban đầu là một trang riêng trong menu, nay là một nhóm trong Cấu hình hệ thống, mỗi mục một dòng như các cấu hình khác.

```
Cấu hình hệ thống > Trợ lý kể chuyện            [24 giờ | 7 ngày | 30 ngày]

Hoạt động của Tale            Đang bật          [Tắt] [Lịch sử]
Số lượt Tale nhớ              6 lượt            [Sửa] [Lịch sử]
Lượt nói với Tale             312 lượt
Đáp được                      91%
Thời gian đáp thường gặp      5,2 giây
Câu chưa đáp được             28 lượt
  Truyện chưa kể tới đoạn đó      14
  Truyện không nói tới             8
  AI lỗi hoặc quá thời gian        5
  Câu trả lời bị kiểm tra loại     1
  Chưa hiểu câu hỏi hoặc lý do khác
```

- Tắt hoặc bật đều cần xác nhận và nhập lý do.
- **Số lượt Tale nhớ** (`Tale_MemoryTurns`, mặc định 6, từ 1 đến 10): số lượt hỏi–đáp gần nhất dùng để hiểu câu nối tiếp, không giới hạn số câu bé hỏi. Lời xin phép phụ huynh ghi "tối đa 10 lượt", nên Admin đổi trong khoảng này không cần xin phép lại; muốn nâng trần thì phải tăng phiên bản xin phép.
- Nhóm "Chưa hiểu câu hỏi hoặc lý do khác" thêm khi triển khai: nhật ký có nhiều lượt không thuộc bốn nhóm đầu, bỏ qua thì tổng không khớp.
- Menu không có mục riêng cho Tale; nhóm "Hệ thống" giữ 4 mục như spec menu 2026-12-14.
- Chưa có lượt nào thì ghi "Chưa có số liệu", không hiện 0%.
- Số liệu lấy từ nhật ký lượt hỏi đã có. Chỉ trả số đếm theo nhóm cố định; không trả lý do gốc mà AI kiểm tra ghi lại, vì trong đó có thể có câu của truyện.

## 6. Phía phụ huynh và bé

- **Phụ huynh:** khi Tale chưa mở hoặc Admin đang tắt, nhóm "Kể chuyện" hiện "Trợ lý kể chuyện đang tạm chưa hoạt động trên hệ thống" và khóa công tắc. Lựa chọn đã lưu được giữ nguyên.
- **Bé đang đọc:** truyện vẫn chạy. Lần hỏi kế tiếp không gọi AI, nút Tale ẩn đi, không hiện thông báo lỗi. Câu đang nói dở được nói nốt. Truyện được cho kể tiếp trước rồi mới ẩn Tale; ẩn trước thì truyện đứng yên. Bật lại thì bé mở lại truyện là thấy Tale.

## 7. Thiết kế kỹ thuật

- **Khóa mới** `Tale_Enabled` (0/1, mặc định 1) trong `SystemSettingCatalog`; bộ seed sẵn có tự thêm dòng. **Không có migration mới.**
- **Quyền:** dùng lại `system.setting.manage` (Administrator).
- **Bật/tắt và lịch sử:** dùng lại `PUT` và `GET history` của `/api/v1/admin/system-settings/Tale_Enabled`. Trang "Cấu hình hệ thống" không hiện khóa này, để không phải nhập 0/1.
- **API mới** `GET /api/v1/admin/tale-operations?period=24h|7d|30d`: trạng thái, người và lý do lần đổi gần nhất, số liệu.
- **`ITaleAvailability`** (Application): gộp cấu hình deploy và `Tale_Enabled`. Dùng ở `ChildStorytellingService` (thay `_enabled`), `ChildReadingService` (cờ `StorytellingConversationEnabled`) và `SafetyPolicyService` (báo cho trang phụ huynh).
- Không đọc được cài đặt thì Tale coi như tắt; truyện vẫn mở được.

## 8. Kiểm thử

- Đủ các tổ hợp deploy / Admin / phụ huynh; Tale chỉ hiện khi cả ba đều mở.
- Tắt giữa lúc bé đang đọc: truyện không dừng, không có lần gọi AI nào sau đó; bật lại thì dùng tiếp được.
- Moderator, Creator, Parent gọi API nhận 403; thiếu lý do nhận 400; hai Admin sửa cùng lúc thì người sau nhận 409.
- Phản hồi không chứa lời của bé, câu truyện hay lý do gốc của AI kiểm tra.
- Trang cài đặt của phụ huynh giữ nguyên lựa chọn cũ sau khi Tale mở lại.
- Giao diện: sáng/tối, điện thoại, bàn phím.

## 9. Để lại sau

- Theo dõi AI tạo truyện (chỉ xem) và các bước kiểm tra an toàn (chỉ xem, luôn bật).
- Vùng xám: thống nhất ngưỡng giữa máy phát triển và bản deploy, bắt buộc chạy thử trước khi kích hoạt bộ tiêu chí.
- Chi phí, giới hạn số lần gọi AI, tự động tắt khi lỗi nhiều.
