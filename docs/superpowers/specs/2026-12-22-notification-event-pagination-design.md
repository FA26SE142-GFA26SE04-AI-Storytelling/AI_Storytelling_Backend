# Phân trang thông báo và danh sách của sự kiện

Ngày: 2026-12-22. Trạng thái: đã duyệt.
Phạm vi: `AI_Storytelling_Backend` và `AI_Storytelling_Frontend`. Đường dẫn backend tính từ `src/Core/`, đường dẫn web tính từ `src/`.

## 1. Lý do

- **Thông báo:** `GET /Notification` trả toàn bộ thông báo của người dùng. Chuông (`NotificationBell.tsx`) chỉ vẽ `items.slice(0, 30)`, nên không có cách nào xem mục cũ hơn. Danh sách đầy đủ vẫn bị tải lại mỗi lần mở chuông, có thông báo mới hoặc đọc/xóa một mục.
- **Sự kiện:** bài dự thi, phiếu bầu và khiếu nại đều trả và hiện hết. `ListSubmissionsAsync` còn chạy một truy vấn `EventEvaluation` cho từng bài (N+1), tải mọi phiếu của sự kiện và gửi kèm toàn văn bài của phụ huynh dù danh sách chấm điểm không dùng.

## 2. Mục tiêu

1. Người dùng xem được mọi thông báo, 20 mục mỗi trang.
2. Moderator/Admin lật trang được bài dự thi, bài chờ duyệt, phiếu bầu và khiếu nại; phân trang ở server.
3. Số trên tiêu đề luôn là tổng thật, không phải số mục của trang.
4. Pop-up kết quả sự kiện và chức năng thu hồi giải không bỏ sót dữ liệu vì phân trang.

**Không làm**
- Không phân trang danh sách sự kiện, truyện bình chọn, kết quả và phần thưởng của tôi, ứng viên nhận giải.
- Không thêm ô tìm kiếm, bộ lọc nhóm thông báo hay trang thông báo riêng.
- Không đổi schema, không thêm migration. `Notification` đã có index `RecipientUserId`; các bảng sự kiện đã có index bắt đầu bằng `EventId`, trừ khiếu nại (số lượng nhỏ).
- Không sửa giới hạn 100 truyện ở ô chọn truyện dự thi.

**Phản mục tiêu:** đơn khiếu nại đang mở nằm ở trang 2 mà nút hoặc ô chọn ở bảng giải coi như không có; web hoặc client cũ hỏng vì API đổi kiểu trả về.

## 3. Phương án

| Phương án | Ưu | Nhược |
|---|---|---|
| **A. Thêm endpoint `/paged` cạnh endpoint cũ (chọn)** | Client cũ chạy tiếp; kiểu trả về rõ ràng; deploy backend trước an toàn | Có hai endpoint cho mỗi danh sách |
| B. Đổi endpoint cũ sang `PagedResult` | Ít endpoint | Web đang chạy và mobile hỏng ngay khi deploy backend |
| C. Chỉ chia trang trên web | Không đụng backend | Vẫn tải hết, vẫn N+1 |

Chọn A. Endpoint cũ giữ nguyên hợp đồng; việc gỡ bỏ để sau, khi chắc chắn không còn client nào dùng.

## 4. Backend

### 4.1 Endpoint mới

Tất cả trả `ApiResponse<PagedResult<T>>`. `pageIndex` mặc định 1, nhỏ hơn 1 thì coi là 1. `pageSize` mặc định 20, kẹp trong 1..100. Trang vượt quá cuối trả `items` rỗng kèm `totalCount` đúng.

| Endpoint | Tham số thêm | Thứ tự |
|---|---|---|
| `GET /Notification/paged` | `group` (như cũ), `unreadOnly=false` | `CreatedAt` giảm, rồi `Id` giảm |
| `GET /events/{eventId}/submissions/paged` | `pendingParentReview=false` | `Id` giảm |
| `GET /events/{eventId}/votes/paged` | không | `CreatedAt` giảm, rồi `Id` giảm |
| `GET /events/{eventId}/appeals/paged` | `openOnly=false` | `CreatedAt` giảm, rồi `Id` giảm |

`Id` là khóa phụ bắt buộc: nhiều bản ghi trùng thời điểm mà không có nó thì có thể lặp hoặc mất mục giữa hai trang.

### 4.2 Quy tắc

- **Quyền:** endpoint thông báo chỉ trả dữ liệu của người dùng hiện tại. Ba endpoint sự kiện dùng `[HasPermission(Permissions.Moderation.EventOperate)]` và gọi `EnsureStaffEventAccessAsync` trước khi đọc, giống endpoint cũ.
- **Thông báo:** `group` sai trả lỗi 400 như `ListAsync`. `unreadOnly` lọc `Status != Read`. Chỉ bổ sung tên truyện cho mục trong trang.
- **`pendingParentReview=true`:** chỉ lấy bài có `Status == PendingReview` và `ParentSubmissionText` khác null, khác chuỗi rỗng. Đúng bằng bộ lọc web đang dùng.
- **`SubmittedText`:** chỉ điền khi `pendingParentReview=true`; danh sách thường trả null. `SubmittedTitle` luôn điền.
- **`openOnly=true`:** `Status` là `Open`, `UnderReview` hoặc `Escalated`.
- **Truy vấn:** dùng `GetPagedAsync`. Dữ liệu phụ (đánh giá, phiếu, tên truyện, tên người bầu, lượt đọc, giải) chỉ tải cho các mục trong trang, mỗi loại một truy vấn `Contains`, bỏ qua khi trang rỗng.
- **Số phiếu của bài:** giữ quy tắc cũ, gồm phiếu chưa bị loại, chưa xóa và có `StoryVersionId == LockedStoryVersionId`.

### 4.3 Endpoint cũ

Tách phần ghép dữ liệu thành hàm private dùng chung cho bản cũ và bản phân trang. Nhờ đó `ListSubmissionsAsync` cũng hết N+1. Dữ liệu trả về của ba endpoint sự kiện cũ và `GET /Notification` không đổi, kể cả `SubmittedText`.

### 4.4 File

- `StoryPlatform.Api/Controllers/NotificationController.cs`, `EventsController.cs`
- `StoryPlatform.Application/Features/Notifications/Interfaces/INotificationService.cs`, `Services/NotificationService.cs`: thêm `ListPagedAsync`
- `StoryPlatform.Application/Features/Events/Interfaces/IEventServices.cs`, `Services/EventParticipationService.cs`: thêm `ListSubmissionsPagedAsync`, `ListVotesPagedAsync`, `ListAppealsPagedAsync`

## 5. Web

### 5.1 Phần dùng chung

- **`app/hooks/usePagedList.ts` (mới):** nhận hàm tải một trang, khóa đặt lại và cờ bật/tắt. Trả `items`, `totalCount`, `page`, `totalPages`, `hasPrev`, `hasNext`, `loading`, `error`, `setPage`, `reload`.
  - Khóa đổi (đổi sự kiện, đổi người dùng) thì xóa dữ liệu cũ và về trang 1.
  - `reload` giữ trang đang xem. Nếu trang đó rỗng mà `totalCount > 0` thì chuyển về trang cuối còn dữ liệu.
  - Phản hồi đến muộn của yêu cầu cũ bị bỏ qua.
  - Tải lỗi thì giữ dữ liệu đang có và đặt `error`; không biến lỗi thành danh sách rỗng.
- **`app/lib/loadAllPages.ts` (mới):** tải lần lượt mọi trang, 100 mục mỗi lần, dừng khi `hasNextPage` là false. Một trang lỗi thì trả lỗi cho cả lần tải, không trả danh sách thiếu. Loại mục trùng `id`. Không gộp với hàm cùng tên trong thư viện ở task này.
- Nút chuyển trang dùng `Pager` có sẵn.

### 5.2 Chuông thông báo

- Mỗi trang 20 mục, `Pager` ở cuối bảng. Mở chuông thì về trang 1; chuyển trang thì cuộn bảng về đầu.
- Số chưa đọc lấy từ `GET /Notification/unread-count`, không đếm từ danh sách nữa. `load` gọi song song danh sách và số chưa đọc.
- Hỏi số chưa đọc mỗi 60 giây, nhận thông báo realtime, "Đọc hết", đọc một mục và xóa một mục giữ hành vi như cũ, rồi tải lại trang đang xem.
- Tải lỗi khi chưa có dữ liệu thì hiện "Không tải được thông báo." và nút "Thử lại", không hiện "Chưa có thông báo."

### 5.3 Pop-up kết quả sự kiện

`useEventResultPopups.ts` chỉ dùng thông báo chưa đọc, nên chuyển sang `loadAllPages` với `unreadOnly=true`. `pickEventPopups` không đổi. Tải lỗi thì xử lý như hiện nay: vẫn hiện pop-up giải thưởng lấy từ `myResults`.

### 5.4 Bảng điều phối sự kiện

`EventsWorkspace.tsx` giữ việc tải dữ liệu và truyền xuống `EventModeratorPanel`. Prop `appeals`, `submissions` là mục của trang hiện tại; các prop phân trang mới là tùy chọn để test cũ vẫn chạy.

| Danh sách | Mỗi trang | Nguồn |
|---|---|---|
| Duyệt truyện dự thi của Parent (chỉ Moderator) | 10 | `submissions/paged?pendingParentReview=true` |
| Chấm điểm bài dự thi | 20 | `submissions/paged` |
| Quản lý phiếu bình chọn | 20 | `votes/paged`, vẫn chỉ tải khi bấm "Tải danh sách phiếu" |
| Đơn khiếu nại | 10 | `appeals/paged` |
| Đơn đang mở cho bảng giải | tất cả | `loadAllPages` với `appeals/paged?openOnly=true` |

- **Đơn đang mở** dùng cho `canRevoke` và ô chọn đơn trong `EventAwardsTable`, vì cả hai cần đủ mọi đơn. Không truyền prop này thì panel lọc từ `appeals` như cũ.
- Tiêu đề khiếu nại ghi "Đơn khiếu nại xác minh (N)", thêm "· M đơn chờ xử lý" khi M > 0, để không sót đơn nằm ở trang sau.
- Thẻ khiếu nại hiện khi `totalCount > 0` hoặc tải lỗi. Lỗi của mỗi danh sách hiện ngay trong thẻ, có nút "Thử lại".
- Duyệt bài, chấm điểm, xử lý đơn hoặc có sự kiện realtime thì tải lại các danh sách và giữ trang đang xem. Loại phiếu thì chỉ tải lại phiếu, như hiện nay.
- Ghi chú và lý do đang gõ lưu theo `id`, nên lật trang rồi quay lại vẫn còn. Mã bài đang chấm cũng giữ nguyên khi lật trang.

### 5.5 File

- Mới: `app/hooks/usePagedList.ts`, `app/lib/loadAllPages.ts`
- Sửa: `app/components/shell/NotificationBell.tsx`, `app/services/guardianService.ts`, `app/services/eventService.ts`, `app/features/events/useEventResultPopups.ts`, `EventsWorkspace.tsx`, `EventModeratorPanel.tsx`, `app/styles/shell.css` (khoảng cách của `Pager` trong bảng thông báo)
- Sửa dữ liệu giả lập: `tests/smoke/core-flows.mjs`, thêm `/Notification/paged` và các endpoint `/paged` của sự kiện nếu kịch bản có gọi

## 6. Trường hợp biên

- Xóa mục cuối cùng của trang cuối: về trang trước.
- Có thông báo mới khi đang ở trang 2: các mục dịch xuống một vị trí, vẫn ở trang 2; số chưa đọc cập nhật.
- Duyệt hết bài ở trang cuối: về trang còn dữ liệu, hoặc hiện "Chưa có bài cần duyệt."
- Đổi sự kiện khi yêu cầu cũ chưa xong: không hiện dữ liệu của sự kiện trước.
- Đúng 20 mục: một trang, `Pager` tự ẩn. 21 mục: hai trang.
- Moderator không được phân công sự kiện: endpoint mới từ chối giống endpoint cũ.

## 7. Test

**Backend, unit:** `NotificationServiceTests`, `NotificationControllerTests`, test sự kiện trong `Features/Events`
1. Chỉ trả thông báo của người gọi; đúng trang, tổng và thứ tự khi trùng `CreatedAt`.
2. `group` và `unreadOnly` lọc đúng, dùng chung được; `group` sai báo lỗi.
3. `pageIndex` 0 và `pageSize` 0 hoặc 500 bị kẹp đúng.
4. Bài dự thi: điểm trung bình, số phiếu và số sao khớp bản cũ; phiếu bị loại hoặc sai phiên bản không tính.
5. `pendingParentReview` lọc đúng và có toàn văn; danh sách thường không có toàn văn.
6. Danh sách nhiều bài chỉ gọi truy vấn `EventEvaluation` một lần, ở cả bản cũ và bản mới.
7. Phiếu có đủ tên truyện, tên người bầu và thời điểm đọc xong; `openOnly` trả đủ ba trạng thái mở.

**Backend, integration:** bốn endpoint trả đúng dạng `PagedResult`; người không có quyền hoặc không được phân công bị từ chối; endpoint cũ vẫn trả mảng.

**Web, unit**
1. `usePagedList`: đổi trang, đổi khóa về trang 1, trang rỗng thì lùi, bỏ phản hồi muộn, lỗi không xóa dữ liệu.
2. `loadAllPages`: gộp đủ trang, loại trùng, lỗi giữa chừng trả lỗi.
3. Chuông: 45 thông báo xem được hết qua 3 trang; số chưa đọc lấy từ API; xóa mục cuối trang thì lùi trang; lỗi có nút thử lại.
4. Pop-up: thông báo thu hồi giải nằm sau 100 thông báo chưa đọc khác vẫn hiện.
5. Panel: tiêu đề dùng `totalCount`; đơn đang mở ở trang 2 vẫn bật được thu hồi và có trong ô chọn; ghi chú còn sau khi lật trang.

**Lệnh chạy**
- Backend: `dotnet build`, rồi test unit và test integration của thông báo và sự kiện.
- Web (trong `src/`): `npx vitest run tests`, `npx tsc --noEmit`, `npm run typecheck:strict`, lint file đã sửa, `npm run build`.

Không sửa kỳ vọng của test cũ. Test cũ hỏng thì dừng và xem lại thiết kế.

## 8. Thứ tự triển khai

1. Backend: thông báo, rồi sự kiện. Merge và deploy trước.
2. Web: phần dùng chung và chuông, pop-up, rồi bảng điều phối. Chỉ deploy sau khi backend đã có endpoint mới, nếu không chuông và bảng điều phối sẽ báo lỗi.

Mỗi repo một nhánh riêng tách từ `main` mới nhất.

## 9. Tài liệu và ràng buộc

- Cập nhật `docs/API_FRONTEND_ACTOR_FLOWS.md` của backend: thêm bốn endpoint mới.
- Việc duyệt nội dung của phụ huynh trước khi tới trẻ không đổi; phân trang không được tự duyệt hay bỏ qua bài nào.
- Không thêm thư viện. Không đọc hoặc in file cấu hình chứa bí mật.
