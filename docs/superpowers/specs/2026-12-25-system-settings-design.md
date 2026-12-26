# Trang cấu hình hệ thống cho Admin — Thiết kế

Ngày: 2026-12-25
Phạm vi: Backend (`AI_Storytelling_Backend`). Giao diện Frontend làm sau, khi API xong.
Trạng thái: **đã duyệt** (2026-12-25)
Bổ sung: 3 cấu hình #19–#21 ở `2026-12-26-three-more-system-settings-design.md`.

## 1. Lý do

Nhiều số vận hành (thời gian giữ mục, SLA, hạn khiếu nại, số lần thử lại AI...) đang fix cứng trong code hoặc chỉ đổi được qua `appsettings`. Muốn đổi phải sửa code hoặc triển khai lại.

Yêu cầu đã chốt với người dùng:

1. Có trang cấu hình dạng thẻ: khóa, kiểu dữ liệu, phiên bản, giá trị, mô tả, ngày cập nhật, nút Chỉnh sửa và Lịch sử.
2. Chỉ Admin xem và sửa. Moderator không vào được trang này.
3. Đưa đúng 18 cấu hình ở mục 2 vào trang.

## 2. Danh sách 18 cấu hình

Tất cả đều là số nguyên.

| # | Khóa | Tên hiển thị | Mặc định | Khoảng | Nguồn hiện tại |
|---|---|---|---|---|---|
| 1 | `Moderation_ClaimTimeoutHours` | Thời gian giữ mục đã nhận (giờ) | 2 | 1–24 | `ModerationQueuePolicy.ClaimTimeout` |
| 2 | `Moderation_ReviewViewHours` | Quyền xem để rà soát (giờ) | 2 | 1–24 | `ModerationQueuePolicy.ReviewViewLifetime` |
| 3 | `Moderation_ResubmissionPriorityHours` | Khung ưu tiên bài gửi lại (giờ), 0 = tắt | 24 | 0–168 | `ModerationQueuePolicy.ResubmissionPriorityWindow` |
| 4 | `Moderation_SlaGrayZoneHours` | SLA truyện vùng xám (giờ) | 24 | 1–720 | `ModerationQueuePolicy.GetSla` |
| 5 | `Moderation_SlaContentReportHours` | SLA báo cáo nội dung (giờ) | 48 | 1–720 | `ModerationQueuePolicy.GetSla` |
| 6 | `Moderation_SlaDefaultHours` | SLA các loại mục khác (giờ) | 72 | 1–720 | `ModerationQueuePolicy.GetSla` |
| 7 | `MinorRevision_DeadlineDays` | Hạn sửa lỗi nhẹ (ngày) | 14 | 1–90 | `MinorRevisionOptions` |
| 8 | `MinorRevision_ReminderDaysBefore` | Nhắc trước hạn (ngày), 0 = không nhắc | 3 | 0 đến #7 trừ 1 | `MinorRevisionOptions` |
| 9 | `AiFix_MaxAttemptsPerFinding` | Số lượt AI gợi ý cho mỗi lỗi | 3 | 1–10 | `AiFixOptions` |
| 10 | `AiFix_MaxImageRegenerationsPerFinding` | Số lần tạo lại ảnh cho mỗi lỗi ảnh | 2 | 1–5 | `AiFixOptions` |
| 11 | `AiFix_ExecutionBudgetSeconds` | Thời gian chờ AI gợi ý (giây) | 60 | 10–120 | `AiFixOptions` |
| 12 | `Event_AppealWindowHours` | Hạn khiếu nại sự kiện (giờ) | 48 | 1–168 | `EventAppealWindow.Hours` |
| 13 | `Roadmap_MinStoriesPerSkill` | Số truyện mỗi kỹ năng, ít hơn thì cảnh báo | 5 | 1–20 | `RoadmapTemplatePolicy.MinStoriesPerSkillForEvidence` |
| 14 | `Roadmap_MaxCategories` | Số chủ đề tối đa mỗi lộ trình | 5 | 1–10 | `RoadmapCategories.MaxPerRoadmap` |
| 15 | `AiRetry_MaxConsecutiveSystemFailures` | Số lỗi hệ thống liên tiếp thì tạm khóa thử lại | 5 | 1–20 | `TokenQuotaService.MaxConsecutiveSystemFailures` |
| 16 | `AiRetry_CooldownMinutes` | Thời gian tạm khóa thử lại (phút) | 60 | 1–1440 | `TokenQuotaService.RetryCooldown` |
| 17 | `AiRetry_MaxArtifactRetries` | Số lần thử lại học liệu trong thời gian #16 | 5 | 1–20 | `TokenQuotaService.MaxArtifactRetries` |
| 18 | `AiRetry_RefundGraceDays` | Thời gian dùng thêm của lượt trả lại (ngày) | 7 | 1–30 | `TokenQuotaService.RefundGracePeriod` |

Ghi chú #11: `AiFixOptions` hiện cho tối đa 180 giây. Core cộng thêm 15 giây chờ, trong khi `AIService:TimeoutSeconds` là 150 giây, nên đặt quá 135 giây thì kết nối có thể bị cắt trước khi hết thời gian chờ. Trần trên trang là 120.

### Dùng cho việc gì, của role nào

Admin là người chỉnh cả 18 cấu hình. Bảng này cho biết số đó phục vụ công việc nào và **role nào chịu ảnh hưởng** khi đổi.

| # | Công việc | Role chịu ảnh hưởng | Ví dụ với giá trị mặc định |
|---|---|---|---|
| 1 | Nhận và xử lý mục trong hàng đợi kiểm duyệt | Moderator | Nhận truyện lúc 8:00, đến 10:00 chưa quyết định thì mục trả về hàng đợi |
| 2 | Bấm "Xem để rà soát" nội dung đã công khai | Moderator | Bấm lúc 8:00 thì xem được đến 10:00, sau đó phải bấm lại |
| 3 | Xếp thứ tự hàng đợi, đưa bài gửi lại lên trước | Moderator, Nhà sáng tạo, Phụ huynh đăng truyện | Bài gửi lại được xếp lên trước trong 24 giờ đầu kể từ lúc gửi |
| 4 | Duyệt truyện vùng xám đúng hạn | Moderator, tác giả chờ kết quả (Nhà sáng tạo, Phụ huynh) | Quá 24 giờ chưa xử lý thì Moderator nhận cảnh báo |
| 5 | Xử lý báo cáo nội dung đúng hạn | Moderator, Phụ huynh gửi báo cáo | Quá 48 giờ chưa xử lý thì Moderator nhận cảnh báo |
| 6 | Duyệt truyện công khai, lộ trình, đánh giá và yêu cầu gỡ đúng hạn | Moderator, người gửi mục đó | Quá 72 giờ chưa xử lý thì Moderator nhận cảnh báo |
| 7 | Sửa truyện công khai bị báo cáo lỗi nhẹ | Nhà sáng tạo, Phụ huynh đăng truyện | Có 14 ngày để sửa, quá hạn thì truyện bị gỡ khỏi thư viện |
| 8 | Nhắc tác giả sắp hết hạn sửa | Nhà sáng tạo, Phụ huynh đăng truyện | Nhận thông báo khi còn 3 ngày |
| 9 | Dùng AI gợi ý cách sửa lỗi Moderator nêu | Nhà sáng tạo | Mỗi lỗi xin gợi ý tối đa 3 lần |
| 10 | Tạo lại ảnh bị Moderator nêu lỗi | Nhà sáng tạo, Phụ huynh đăng truyện | Mỗi lỗi ảnh tạo lại tối đa 2 lần |
| 11 | Chờ AI trả gợi ý sửa | Nhà sáng tạo | Quá 60 giây thì báo AI chưa sẵn sàng |
| 12 | Khiếu nại kết quả sự kiện | Phụ huynh và Nhà sáng tạo dự thi, Moderator xử lý đơn | Có 48 giờ để gửi đơn; giải mở nhận sau thời gian này |
| 13 | Kiểm lộ trình trước khi gửi duyệt | Moderator soạn lộ trình | Kỹ năng có dưới 5 truyện thì hiện cảnh báo, vẫn gửi được |
| 14 | Chọn chủ đề khi soạn lộ trình | Moderator soạn lộ trình | Chọn tối đa 5 chủ đề |
| 15 | Thử lại khi AI tạo truyện bị lỗi | Phụ huynh, Nhà sáng tạo | Lỗi hệ thống 5 lần liên tiếp thì tạm khóa thử lại |
| 16 | Chờ hết tạm khóa để thử lại | Phụ huynh, Nhà sáng tạo | Chờ 60 phút rồi thử lại được |
| 17 | Thử lại phần học liệu (từ vựng, câu hỏi...) hoặc sửa độ dễ đọc | Phụ huynh, Nhà sáng tạo | Tối đa 5 lần trong 60 phút |
| 18 | Hoàn lượt AI khi lỗi không do người dùng mà lượt gốc đã hết hạn | Phụ huynh, Nhà sáng tạo | Lượt được trả lại dùng thêm 7 ngày |

Khi không còn Moderator hoạt động, Admin làm thay một số việc kiểm duyệt và soạn lộ trình nên cũng chịu các số tương ứng. Trẻ không chịu ảnh hưởng trực tiếp từ cấu hình nào.

### Không đưa vào

- **An toàn trẻ em:** ngưỡng vùng xám và giới hạn token của AI chấm vùng xám. Vẫn đổi qua triển khai như hiện nay.
- **Giới hạn độ dài chữ, thang sao, độ tuổi, reading level:** quy tắc cố định hoặc gắn với cột DB.
- **Kỹ thuật và bảo mật:** thời hạn link ảnh/audio, cache, mã khóa DB, dung lượng file, chu kỳ job nền.
- **`plan_settings`:** giữ nguyên bảng, API và trang hiện có.

## 3. Dữ liệu

### `system_settings`

| Cột | Ghi chú |
|---|---|
| `Key` | varchar(100), duy nhất |
| `Value` | int |
| `Version` | int, bắt đầu từ 1, dùng làm concurrency token |
| `UpdatedByUserId` | null khi do hệ thống tạo |
| các cột `BaseEntity` | theo quy ước hiện có |

### `system_setting_histories`

| Cột | Ghi chú |
|---|---|
| `SystemSettingId`, `Version` | duy nhất theo cặp |
| `OldValue` | null ở phiên bản 1 |
| `NewValue` | int |
| `Reason` | varchar(500), null ở phiên bản 1 |
| `ChangedByUserId`, `ChangedAt` | người sửa và thời điểm |

Lịch sử chỉ thêm, không sửa, không xóa.

### `events`

Thêm cột `AppealWindowHours` (int, bắt buộc, mặc định DB là 48). Sự kiện đang có nhận 48, đúng hành vi hiện tại.

### Khai báo trong code

`SystemSettingCatalog` giữ khóa, nhóm, tên, đơn vị, mô tả, công việc, role chịu ảnh hưởng, ví dụ, mặc định, min và max. DB chỉ giữ giá trị và phiên bản. Admin không tạo hay xóa được khóa.

### Seeder khởi động

`SystemSettingSeeder` chạy lúc khởi động, theo cách của `PermissionCatalogSeeder`:

- Khóa chưa có trong DB được thêm ở phiên bản 1, kèm một dòng lịch sử.
- Năm khóa #7–#11 lấy giá trị đang chạy từ `appsettings` (kẹp vào khoảng cho phép), để production không đổi hành vi. Các khóa còn lại lấy mặc định.
- Khóa đã có thì không động tới. Lỗi chỉ ghi log, ứng dụng vẫn chạy.

Sau khi seed, **DB là nguồn duy nhất**. Sửa `Moderation:MinorRevision` hoặc `Moderation:AiFix` trong `appsettings` không còn tác dụng với khóa đã có.

## 4. API

Tất cả yêu cầu quyền mới `system.setting.manage`, mặc định chỉ cấp cho Administrator. `PermissionCatalogSeeder` tự cấp quyền mới cho role đã có trong DB.

### `GET /api/v1/admin/system-settings?group=&role=&search=`

Trả về danh sách theo nhóm. Mỗi mục có: `key`, `group`, `groupLabel`, `name`, `description`, `usedFor` (công việc), `affectedRoles` (mã và tên role), `dataType` (`Integer`), `unit`, `value`, `defaultValue`, `min`, `max`, `version`, `historyCount`, `updatedAt`, `updatedByName`. `role` lọc theo role chịu ảnh hưởng, `search` tìm theo khóa, tên hiển thị và công việc.

`description` gồm câu giải thích và ví dụ. Ví dụ dùng giá trị đang áp dụng, không viết cứng số mặc định.

### `PUT /api/v1/admin/system-settings/{key}`

Body: `{ "value": 3, "version": 1, "reason": "..." }`

| Trường hợp | Kết quả |
|---|---|
| Hợp lệ | 200, trả mục sau khi sửa với `version` tăng 1 |
| Khóa không tồn tại | 404 |
| Ngoài khoảng cho phép | 400, thông báo nêu rõ min và max |
| Giá trị giống hiện tại | 400 |
| Thiếu lý do hoặc quá 500 ký tự | 400 |
| #8 không nhỏ hơn #7, khi sửa một trong hai | 400 |
| `version` không khớp | 409, yêu cầu tải lại |
| Không phải Admin | 403 |

Giá trị, lịch sử và audit log `SystemSettingUpdated` được ghi trong cùng một giao dịch.

### `GET /api/v1/admin/system-settings/{key}/history?pageIndex=&pageSize=`

Mới nhất trước: phiên bản, giá trị cũ/mới, lý do, người sửa, thời điểm.

## 5. Cách code đọc cấu hình

`ISystemSettingsProvider.GetIntAsync(key)` đọc thẳng DB như `PlanSettingsProvider`, không cache, nên thay đổi có hiệu lực ở lần đọc kế tiếp trên mọi instance. Không có dòng trong DB thì trả mặc định trong catalog.

Các const và `static readonly` của #1–#6 và #12–#18 bị xóa. Nơi dùng chuyển sang provider. Hàm static trong `TokenQuotaService.AiBudget` tạo provider từ `IUnitOfWork` đang nhận.

Câu chữ có số cố định được sửa theo giá trị thật:

- "Mục đã quá 2 giờ kể từ lúc nhận..." ở các dịch vụ duyệt truyện, báo cáo, đánh giá, lộ trình và hàng đợi.
- "Đã cấp quyền xem trong 2 giờ." ở `ModerationQueueController`.
- Mô tả điều kiện `ClaimedBySelf` trong `AccessConditions` đổi thành "còn trong thời gian giữ", không nêu số.

## 6. Hiệu lực khi đổi

| Cấu hình | Áp dụng cho |
|---|---|
| #1 thời gian giữ mục | Cả mục đang được nhận. Giảm số này có thể trả mục về hàng đợi sớm hơn. |
| #2 quyền xem | Lượt cấp mới; lượt cũ giữ hạn đã lưu |
| #3 ưu tiên gửi lại | Ngay ở lần tải hàng đợi kế tiếp |
| #4–#6 SLA | Mục mới; mục cũ giữ `SlaDueAt` |
| #7 hạn sửa | Quyết định mới; mục cũ giữ `RevisionDueAt` |
| #8 nhắc trước | Mọi mục chưa được nhắc |
| #9–#11 AI gợi ý | Lần gọi kế tiếp, tính cả số lượt đã dùng |
| #12 hạn khiếu nại | Sự kiện tạo hoặc nhân bản sau khi đổi |
| #13–#14 lộ trình | Lần kiểm tra hoặc lưu kế tiếp; lộ trình đã lưu không bị sửa |
| #15–#17 thử lại AI | Ngay, cả truyện đang bị tạm khóa |
| #18 gia hạn lượt | Lượt trả lại mới; lô đã gia hạn giữ hạn cũ |

Hạn khiếu nại đọc từ `Event.AppealWindowHours`, không đọc từ provider. Nếu đọc trực tiếp, giảm số này sẽ cắt ngắn hạn của người đang khiếu nại hoặc mở nhận thưởng sớm.

## 7. Kiểm thử

- **Unit:** catalog đủ 18 khóa, không trùng, mặc định nằm trong khoảng, có đủ công việc và ít nhất một role; mọi nhánh lỗi của `PUT`; ràng buộc #7/#8; provider trả mặc định khi thiếu dòng; seeder chạy lại không đổi dữ liệu và lấy đúng giá trị `appsettings`.
- **Hành vi:** mỗi nhóm có ít nhất một test chứng minh đổi giá trị thì dịch vụ chạy theo giá trị mới. Test hiện có vẫn đạt với giá trị mặc định.
- **Sự kiện:** đổi #12 không làm đổi hạn của sự kiện đã tạo.
- **Integration:** Admin 200; Moderator, phụ huynh và nhà sáng tạo 403; không token 401; hai lần sửa cùng `version` thì lần sau 409; lịch sử và audit log được ghi.

## 8. Tài liệu đi kèm

- Cập nhật `Database/ai_storytelling_platform.dbml` với hai bảng mới và cột mới.
- Trang hướng dẫn test API `docs/api/system-settings-api-test-guide.html`, dựng từ template của dự án.

## 9. Ngoài phạm vi

- Giao diện Frontend.
- Khôi phục về phiên bản cũ bằng một nút. Admin nhập lại giá trị cũ, thao tác đó tạo phiên bản mới.
- Kiểu dữ liệu khác số nguyên. Khi cần sẽ mở rộng cột `Value`.
