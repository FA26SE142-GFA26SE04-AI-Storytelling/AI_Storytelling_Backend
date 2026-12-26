# Thêm 3 cấu hình hệ thống: thùng rác, nhắc gia hạn, số truyện AI cùng lúc — Thiết kế

Ngày: 2026-12-26
Phạm vi: Backend (`AI_Storytelling_Backend`) và Frontend (`AI_Storytelling_Frontend`)
Trạng thái: **đã duyệt** (2026-12-26), đã code
Nối tiếp: `2026-12-25-system-settings-design.md` (18 cấu hình đang có)

## 1. Lý do

Ba số vận hành sau đang cố định trong code. Muốn đổi phải sửa code và triển khai lại:

| Số | Hiện tại | Nơi đặt |
|---|---|---|
| Thời gian giữ truyện trong thùng rác | 15 ngày | `CreatorStoryTrashService`, `ParentStoryTrashService` |
| Nhắc gia hạn gói trước khi hết hạn | 3 ngày | `SubscriptionService.RenewalReminderWindow` |
| Số truyện AI làm cùng lúc mỗi tài khoản | 2 | `AiStoryConcurrencyLimits.MaxConcurrentStories` |

### Mục tiêu

- Admin đổi được 3 số này ở trang Cấu hình hệ thống, kèm lý do và lịch sử như 18 cấu hình cũ.
- Khi chưa ai đổi, thời hạn và giới hạn giữ đúng như hiện nay.
- Mọi câu chữ người dùng thấy đều đúng với giá trị đang áp dụng.

### Không làm

- Không thêm bảng, cột, migration, endpoint hay trường DTO.
- Không đổi hạn của truyện đang nằm trong thùng rác.
- Không đổi giới hạn "2 truyện tự soạn dở dang" của phụ huynh (`MAX_UNFINISHED`, chỉ có ở Frontend). Đó là truyện tự viết, không phải truyện AI.
- Không đặt giới hạn AI riêng theo gói hoặc vai trò.
- Không đổi hạn dùng lượt AI mua thêm (90 ngày), hạn thanh toán, hạn lưu thông báo và các số bảo mật.
- Không sửa giới hạn chọn chủ đề lộ trình và câu báo tạm khóa thử lại AI. Hai việc đó làm riêng.

### Phản mục tiêu

- Màn hình ghi "15 ngày" hoặc "2 truyện" trong khi Admin đã đặt số khác.
- Giảm số ngày làm truyện đang ở thùng rác bị xóa sớm hơn hạn đã báo.
- Giảm số truyện cùng lúc làm truyện đang tạo dở bị dừng.

## 2. Ba cấu hình mới

Thêm vào cuối `SystemSettingCatalog.All`, theo thứ tự này. Tổng số cấu hình là 21.

| # | Khóa | Nhóm | Tên hiển thị | Đơn vị | Mặc định | Khoảng |
|---|---|---|---|---|---|---|
| 19 | `Story_TrashRetentionDays` | `Story` | Thời gian giữ truyện trong thùng rác | ngày | 15 | 7–90 |
| 20 | `Story_MaxConcurrentAiStories` | `Story` | Số truyện AI làm cùng lúc | truyện | 2 | 1–5 |
| 21 | `Subscription_RenewalReminderDaysBefore` | `Subscription` | Nhắc gia hạn trước khi hết gói | ngày | 3 | 0–14, 0 = không nhắc |

Nhãn nhóm mới: `Story` là "Truyện", `Subscription` là "Gói dịch vụ".

Lý do chọn khoảng:

- **Thùng rác, tối thiểu 7 ngày:** bản nháp Creator bị xóa vĩnh viễn khi hết hạn. Dưới một tuần dễ làm người dùng mất truyện.
- **Truyện AI, tối đa 5:** mỗi truyện chạy nhiều lượt gọi AI. Tăng cao dễ chạm giới hạn của nhà cung cấp và tăng chi phí cùng lúc.
- **Nhắc gia hạn, tối đa 14 ngày:** chu kỳ gói là 1 tháng. Nhắc sớm hơn nửa chu kỳ thì không còn ý nghĩa.

### Nội dung hiển thị

**#19**
- Mô tả: "Truyện chuyển vào thùng rác được khôi phục trong thời gian này. Quá hạn thì không khôi phục được nữa, bản nháp của nhà sáng tạo bị xóa vĩnh viễn."
- Dùng cho: "Khôi phục truyện đã chuyển vào thùng rác"
- Ví dụ: "Hiện tại: giữ {0} ngày, tính cho truyện chuyển vào từ lúc này. Truyện đang ở thùng rác giữ hạn cũ."
- Ảnh hưởng: Phụ huynh, Nhà sáng tạo

**#20**
- Mô tả: "Số truyện AI một tài khoản được làm cùng lúc, tính cả truyện đang chờ người dùng duyệt. Tăng số này làm tăng chi phí AI cùng thời điểm."
- Dùng cho: "Bắt đầu tạo truyện bằng AI"
- Ví dụ: "Hiện tại: tối đa {0} truyện. Giảm số này không dừng truyện đang làm."
- Ảnh hưởng: Phụ huynh, Nhà sáng tạo

**#21**
- Mô tả: "Gửi thông báo cho người dùng trước khi gói tháng hết hạn. Mỗi chu kỳ chỉ nhắc một lần. Đặt 0 để không nhắc."
- Dùng cho: "Nhắc gia hạn gói tháng"
- Ví dụ: "Hiện tại: nhắc khi gói còn {0} ngày."
- Ví dụ khi bằng 0: "Hiện tại: đang tắt, không gửi thông báo nhắc."
- Ảnh hưởng: Phụ huynh, Nhà sáng tạo

## 3. Phương án

### Đọc giá trị

Dùng lại `ISystemSettingsProvider` và `SystemSettingCatalog`. Không chọn `plan_settings`: bảng đó cần thêm cột và migration, lại không có lịch sử từng giá trị. Không chọn `appsettings`: đổi số vẫn phải triển khai lại.

### Số ngày trên màn hình thùng rác

| Phương án | Đánh giá |
|---|---|
| **A. Bỏ số ngày khỏi câu cố định, hiện hạn thật sau khi chuyển** | **Chọn.** API chuyển vào thùng rác đã trả `restoreDeadlineAt`, danh sách cũng đã có hạn từng truyện. Không cần đổi API và không thể hiện sai số |
| B. Thêm API trả giới hạn cho người dùng | Báo được số ngày ngay trong hộp xác nhận, nhưng thêm endpoint và một lần tải chỉ để hiện một con số |
| C. Giữ chữ "15 ngày" | Loại, vì sai ngay khi Admin đổi số |

Đánh đổi của A: hộp xác nhận chỉ nói truyện khôi phục được trong thời gian có hạn. Người dùng thấy ngày chính xác ngay sau khi chuyển.

### Câu báo đủ số truyện AI

Backend tạo câu có số thật và Frontend hiện câu đó. Hiện Frontend luôn thay câu của Backend bằng câu cố định "Bạn đang tạo 2 truyện".

## 4. Quy tắc nghiệp vụ

### 4.1 Thùng rác

- `RestoreDeadlineAt = lúc chuyển + Story_TrashRetentionDays`, áp dụng giống nhau cho phụ huynh và Creator.
- Hạn được chốt vào từng truyện lúc chuyển. Đổi cấu hình không sửa các hạn đã lưu.
- Khôi phục rồi chuyển vào lại thì tính hạn mới theo giá trị lúc đó.
- Khôi phục, xóa ngay và job dọn thùng rác giữ nguyên, tiếp tục đọc `RestoreDeadlineAt`.
- `ListTrashAsync` có nhánh dự phòng `trashedAt.AddDays(15)` cho dòng cũ thiếu hạn. Nhánh này dùng `SystemSettingCatalog.Get(...).Default`, không dùng giá trị đang áp dụng, để hạn hiển thị của dòng cũ không thay đổi theo cấu hình.

### 4.2 Số truyện AI cùng lúc

- Cách đếm giữ nguyên: truyện của tài khoản có `AiActivityMode` khác `None`, chưa xóa và không ở thùng rác.
- Kiểm tra ở lần bắt đầu kế tiếp, với giá trị mới nhất.
- Truyện đã được nhận vẫn làm tiếp dù số đang làm lớn hơn giới hạn mới. `AdmitStoryAsync` đã trả về trước bước kiểm tra với các truyện này; giữ đúng thứ tự đó.
- `GetCapacityAsync` trả `Limit` theo cấu hình; `CanStartNewStory = ActiveCount < Limit`. Có thể gặp `ActiveCount > Limit` ngay sau khi Admin giảm số.
- `ErrorCode` giữ nguyên `AI_STORY_CONCURRENCY_LIMIT`, HTTP vẫn là 409.
- Câu báo mới: `Mỗi tài khoản được làm tối đa {limit} truyện AI cùng lúc. Hãy hoàn tất hoặc bỏ bớt truyện đang làm rồi bắt đầu truyện mới.`

Câu này không ghi "Bạn đang tạo {limit} truyện" vì số đang làm có thể lớn hơn giới hạn.

### 4.3 Nhắc gia hạn

- Job hiện có chạy mỗi 15 phút (theo cấu hình mặc định) và nhắc khi `now < EndAt <= now + số ngày`.
- Giá trị 0: không gửi nhắc và không đặt `RenewalReminderSentAt`. Bước chuyển chu kỳ trong cùng job vẫn chạy.
- Mỗi chu kỳ nhắc một lần. Đã nhắc rồi thì đổi cấu hình không nhắc lại.
- Đã có chu kỳ kế tiếp thì không nhắc, như hiện nay.
- Tăng số ngày: ở lần quét kế tiếp, mọi gói vừa rơi vào khoảng mới và chưa được nhắc sẽ nhận thông báo cùng lúc. Đây là hành vi mong muốn.
- Bật lại từ 0: gói còn trong khoảng và chưa nhắc sẽ được nhắc ở lần quét kế tiếp.

## 5. Thay đổi Backend

Đường dẫn tính từ `src/Core/StoryPlatform.Application/`.

| File | Việc cần làm |
|---|---|
| `Features/SystemSettings/SystemSettingCatalog.cs` | 3 khóa, 2 nhóm, 3 định nghĩa; chú thích "18" thành "21" |
| `Features/CreatorAuthoring/Services/CreatorStoryTrashService.cs` | Đọc cấu hình ở `MoveToTrashAsync`; nhánh dự phòng dùng mặc định của danh mục |
| `Features/ParentAuthoring/ParentStoryTrashService.cs` | Đọc cấu hình ở `MoveAsync` |
| `Features/Payments/Services/SubscriptionService.cs` | Xóa `RenewalReminderWindow`; đọc cấu hình ở `SendRenewalRemindersAsync`, thoát sớm khi bằng 0 |
| `Abstractions/AI/IAccountAiActivityService.cs` | Xóa `MaxConcurrentStories`; đổi `ErrorMessage` thành hàm nhận `limit` |
| `Features/AiActivity/Services/AccountAiActivityService.cs` | Đọc cấu hình ở `GetCapacityAsync` và `EnsureCanAdmitNewStoryAsync` |
| `Common/Exceptions/UserFacingMessages.cs` | Bỏ số cố định ở `TRASH_RESTORE_EXPIRED` và `AI_STORY_CONCURRENCY_LIMIT` |

- Các dịch vụ nhận thêm `ISystemSettingsProvider? settings = null` ở **cuối** constructor và dùng `settings ?? new SystemSettingsProvider(unitOfWork)`, giống các dịch vụ đang có. Nhờ vậy những nơi tự tạo `new AccountAiActivityService(unitOfWork)` vẫn đọc đúng cấu hình trong DB.
- `SystemSettingSeeder` không cần sửa. Nó tự thêm 3 khóa còn thiếu với giá trị mặc định khi khởi động, không động tới 18 khóa cũ.
- Câu tĩnh mới:
  - `TRASH_RESTORE_EXPIRED`: "Truyện đã hết hạn lưu trong thùng rác hoặc đang được dọn dẹp vĩnh viễn nên không thể khôi phục."
  - `AI_STORY_CONCURRENCY_LIMIT`: "Bạn đã đạt số truyện AI được làm cùng lúc. Hãy hoàn tất hoặc bỏ bớt truyện đang làm rồi bắt đầu truyện mới."
- Các chú thích code còn ghi "15 ngày" được sửa thành "thời hạn lưu" ở: `ICreatorStoryTrashService`, `IStoryTrashExpirationService`, `CreatorStoryTrashPolicy`, `StoryTrashExpirationService`, `StoryTrashKind` và `StoryTrashExpirationWorker`. Chỉ sửa chú thích, không sửa logic.

## 6. Thay đổi Frontend

Đường dẫn tính từ `src/app/`.

### Trang cấu hình

`features/staff/AdminSystemSettings.tsx`: thêm biểu tượng cho nhóm `Story` và `Subscription` trong `GROUP_ICON`; sửa chú thích "18 cấu hình". Phần còn lại tự hiện theo dữ liệu Backend.

### Thùng rác

| File | Câu mới |
|---|---|
| `features/trash/trashActions.ts` | Hỏi: `Chuyển truyện "{tên}" vào thùng rác? Bạn có thể khôi phục trước khi hết hạn lưu.` Báo xong: `Đã chuyển truyện vào thùng rác. Khôi phục được đến {hạn}.` |
| `features/staff/CreatorMyStories.tsx` | Hỏi: `Chuyển truyện này vào thùng rác? Bạn có thể khôi phục trước khi hết hạn lưu.` và giữ phần báo về lượt AI. Báo xong như trên |
| `features/authoring/ParentAuthoringWorkspace.tsx` | Hỏi: `Bỏ truyện này? Truyện sẽ chuyển vào thùng rác và khôi phục được trước khi hết hạn lưu.` Báo xong: `Đã bỏ truyện. Khôi phục được đến {hạn}.` |
| `features/staff/CreatorTrashView.tsx` | `Bạn có thể khôi phục truyện trước hạn ghi ở từng truyện.` và giữ nguyên câu sau về việc hết hạn |
| `features/staff/creatorPublicationState.ts` | `Truyện đang nằm trong thùng rác. Hãy khôi phục nếu muốn tiếp tục thao tác.` |
| `lib/backendMessages.ts` | `Truyện đã hết hạn khôi phục trong thùng rác.` |
| `features/trash/StoryTrashView.tsx` | Sửa chú thích code |

- `{hạn}` lấy từ `restoreDeadlineAt` trong kết quả trả về, định dạng bằng `formatTrashTime` (giờ Việt Nam). Thiếu hạn thì bỏ câu "Khôi phục được đến…".
- Không tự tính hạn từ số ngày ở Frontend.

### Số truyện AI cùng lúc

- `services/aiStoryCreationService.ts` thay hằng câu báo bằng hàm `aiStoryConcurrencyMessage(limit?: number)`. Có `limit` thì dùng câu ở mục 4.2; không có thì dùng câu tĩnh ở mục 5.
- `services/apiClient.ts` và `aiStoryCreationService.ts`: khi nhận 409 với mã này, hiện `message` của Backend; `message` rỗng thì dùng câu tĩnh. Cách nhận biết lỗi theo mã giữ nguyên.
- `features/studio/AiCapacityBanner.tsx`: dùng `capacity.limit`; bỏ số dự phòng `?? 2`.
- `features/staff/CreatorBrief.tsx`: nhận thêm `limit` từ `CreatorGeneration.tsx` để nêu lý do khóa nút.
- Sửa chú thích "2 truyện cùng lúc" ở `CreatorGeneration.tsx` và chú thích của `MAX_UNFINISHED` để không còn nói hai giới hạn luôn khớp nhau.

## 7. Trường hợp biên

| Tình huống | Kết quả |
|---|---|
| Giảm thùng rác từ 15 xuống 7 khi đang có truyện ở thùng rác | Truyện đó giữ hạn cũ |
| Admin đổi số ngày khi hộp xác nhận đang mở | Áp dụng số mới; thông báo hiện hạn thật |
| Giảm truyện AI từ 2 xuống 1 khi tài khoản đang làm 2 | Cả hai làm tiếp; chỉ bắt đầu truyện mới được khi không còn truyện nào đang làm |
| Banner lúc đang làm 2 và giới hạn là 1 | Hiện câu đủ số lượng với số 1 và danh sách 2 truyện |
| Nhắc gia hạn bằng 0 | Không nhắc; gói vẫn hết hạn và chuyển chu kỳ đúng |
| DB thiếu khóa hoặc bị sửa tay ngoài khoảng | Dùng mặc định hoặc kẹp về khoảng cho phép, như `SystemSettingsProvider` đang làm |
| Backend mới, Frontend cũ | Chạy được nhưng câu chữ vẫn ghi số cũ. Không đổi 3 cấu hình trên production trước khi Frontend mới lên |
| Frontend mới, Backend cũ | Chạy được; câu báo giới hạn lấy từ Backend cũ |

## 8. Kiểm thử

### Backend, unit

- **Danh mục:** 21 khóa; mặc định và khoảng đúng bảng ở mục 2; đủ mô tả, vai trò và câu khi bằng 0.
- **Seeder:** DB đã có 18 khóa, trong đó một khóa đã đổi giá trị, thì chỉ thêm 3 khóa mới và giữ nguyên khóa đã đổi. Chạy lại không thêm gì.
- **Thùng rác, cho cả phụ huynh và Creator:** mặc định cho hạn 15 ngày; đặt 30 cho hạn 30 ngày; đổi cấu hình sau khi chuyển thì hạn cũ giữ nguyên.
- **Truyện AI:** đặt 3 thì truyện thứ ba được nhận, truyện thứ tư bị 409 với câu có số 3. Giảm xuống 1 khi đang làm 2 thì truyện đang làm vẫn tiếp tục, truyện mới bị chặn, `GetCapacityAsync` trả `Limit = 1`, `ActiveCount = 2`.
- **Nhắc gia hạn:** đặt 7 thì gói còn 7 ngày được nhắc, gói còn 8 ngày thì không; đặt 0 thì không nhắc và `RenewalReminderSentAt` vẫn null, nhưng gói hết hạn vẫn được xử lý; tăng số sau khi đã nhắc thì không nhắc lại.

### Backend, integration

- `GET /admin/system-settings` trả 21 mục.
- Sửa từng khóa mới: hợp lệ 200, ngoài khoảng 400.
- Admin đổi `Story_MaxConcurrentAiStories` thì API capacity trả `limit` mới ngay.

### Frontend

- Nhóm mới có biểu tượng và nhãn trên trang cấu hình.
- Chuyển vào thùng rác: câu báo có hạn theo `restoreDeadlineAt`; thiếu hạn thì câu vẫn đúng.
- 409 giới hạn AI: hiện câu của Backend; `message` rỗng thì hiện câu tĩnh.
- Banner và form Creator hiện đúng `limit` là 3.
- Không còn chuỗi "15 ngày" về thùng rác hoặc "Bạn đang tạo 2 truyện" trong `app/`.

### Test cũ được phép sửa

Chỉ sửa đúng các kỳ vọng sau vì quy tắc đã đổi. Test khác hỏng thì dừng và báo.

- **Số lượng 18 thành 21:** `SystemSettingCatalogTests` (gồm tên test), `SystemSettingAdminServiceTests`, `SystemSettingSeederTests`, `AdminSystemSettingsApiTests`.
- **Câu báo giới hạn AI:** `AccountAiActivityServiceTests` gọi hàm câu báo với `limit` là 2; `aiStoryConcurrencyLimit.test.ts` chờ câu của Backend; `creatorBriefValidation.test.tsx` chờ câu mới.
- **Câu thùng rác:** `creatorTrash.test.tsx` không còn chờ "15 ngày".

### Lệnh chạy

- Backend: `dotnet build`, `dotnet test tests/StoryPlatform.UnitTests`, `dotnet test tests/StoryPlatform.IntegrationTests`
- Frontend, trong `src/`: `npx vitest run`, `npm run build`

## 9. Tài liệu cần cập nhật

- `docs/api/system-settings-api-test-guide.html`: đổi 18 thành 21; thêm test case cho 3 khóa mới.
- `2026-12-25-system-settings-design.md`: thêm một dòng dẫn tới spec này.
- `Database/ai_storytelling_platform.dbml`: không đổi, vì không có thay đổi schema.

## 10. Triển khai và ràng buộc

1. Triển khai Backend, khởi động lại để seeder thêm 3 khóa. Giá trị mặc định giữ hành vi cũ.
2. Triển khai Frontend.
3. Sau đó Admin mới đổi giá trị trên production.

- Quay lại bản cũ an toàn: Backend cũ bỏ qua 3 dòng thừa trong `system_settings`.
- Không đụng tới kiểm duyệt, guardrail hay bước người lớn duyệt nội dung cho trẻ.
- Viết code sau khi spec được duyệt. Không commit, push hay tạo branch khi chưa được yêu cầu.
