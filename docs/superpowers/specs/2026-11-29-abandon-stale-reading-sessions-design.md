# Tự đóng phiên đọc bỏ dở khi sang ngày mới — Thiết kế

Ngày: 2026-11-29
Liên quan: `2026-11-29-library-open-quota-design.md` (quy tắc Opens: mỗi lần bắt đầu đọc một truyện thư viện tính 1 lượt, đọc tiếp phiên đang mở không tính).

## 1. Lý do

Phiên đọc chỉ đóng khi trẻ bấm "Em đã đọc xong" (`Completed`), khi hết giờ đọc theo lịch phụ huynh (`ForceExited`) hoặc khi truyện bị gỡ vì an toàn (`ForceExited`). Trạng thái `Abandoned` có trong enum nhưng không chỗ nào gán.

Hệ quả (đã thấy khi test prod 2026-11-29): trẻ mở một truyện (mất 1 lượt) rồi không bấm "đọc xong" thì phiên mở mãi. Mỗi lần mở lại truyện đó là "đọc tiếp", không tính lượt, kể cả khi gói đã hết lượt. Trẻ có thể đọc lại truyện đó vô hạn, trái với quy tắc Opens.

## 2. Mục tiêu / Không làm / Phản mục tiêu

- **Mục tiêu:** phiên đang mở mà bắt đầu từ **ngày trước** (theo giờ Việt Nam) không còn được coi là "đang đọc dở". Mở lại truyện đó là bắt đầu phiên mới, tính lượt và bị chặn nếu đã hết lượt.
- **Không làm:** không thêm job nền, không có migration, không đổi API/DTO, không đổi giao diện, không đóng hàng loạt các phiên cũ trong DB.
- **Phản mục tiêu:** trẻ đang đọc dở trong cùng ngày mà mở lại lại bị trừ lượt; mất trang đang đọc (tiến độ `LastPageRead` phải giữ nguyên).

## 3. Phương án đã chọn

Người dùng đã chọn **A: tự đóng phiên bỏ dở khi sang ngày mới (giờ Việt Nam)**. Đã loại hai phương án khác:
- B (tự tính đọc xong khi tới trang cuối): không chặn được trường hợp trẻ dừng giữa truyện.
- C (đọc tiếp sau X giờ thì tính lượt): khó giải thích cho phụ huynh.

Cách làm là **đóng lười (lazy)**: chỉ xử lý lúc trẻ bắt đầu đọc (`ChildReadingService.StartAsync`), không cần tác vụ chạy định kỳ.

## 4. Quy tắc nghiệp vụ

1. **Phiên cũ (stale):** phiên có trạng thái đang mở (`Started`/`Reading`/`Activity`, `ForceExitRequestedAt == null`, chưa xoá) và `StartedAt < VietnamTime.StartOfDayUtc(now)`. `now` lấy từ `_clock` (TimeProvider) của service, không dùng `DateTime.UtcNow`.
2. **Phiên đọc dở hợp lệ** = phiên đang mở **và** `StartedAt >= VietnamTime.StartOfDayUtc(now)`. Chỉ phiên này được "đọc tiếp".
3. Trong `StartAsync`, cho cùng (trẻ, truyện, phiên bản, `FamilyConfirmationId`):
   - Mọi phiên cũ chuyển sang `Abandoned`, `UpdatedAt = now`, `CompletedAt` giữ `null`. Làm trong cùng transaction và sau khi đã lấy khoá, trước khi tìm phiên để đọc tiếp.
   - Sau đó chạy như hiện tại: không còn phiên đọc dở hợp lệ thì kiểm tra lượt (nếu gói có hạn mức) rồi tạo phiên mới.
4. Quy tắc áp dụng cho **mọi** phiên đọc (thư viện, gói truyện gia đình, sự kiện, gói không giới hạn), để có một định nghĩa "đọc dở" duy nhất. Với gói không giới hạn, khác biệt duy nhất là có thêm phiên mới, trẻ vẫn đọc tiếp đúng trang nhờ `ReadingProgress.LastPageRead`.
5. Kiểm tra lượt theo quy tắc Opens (`HasOpenLibrarySessionAsync`) dùng đúng định nghĩa ở mục 2: phiên cũ **không** được coi là đã tính lượt.
6. Phiên đang mở trên một tab qua nửa đêm vẫn lưu tiến độ và hoàn thành bình thường, cho tới khi có một lần `StartAsync` mới cho cùng truyện đánh dấu nó `Abandoned`. Sau đó tab cũ nhận lỗi sẵn có: lưu tiến độ → 409 "Phiên đọc này đã kết thúc."; hoàn thành → 403 thông báo ngắt phiên. Không thêm xử lý riêng.

## 5. File cần sửa

- `src/Core/StoryPlatform.Application/Features/PlanBenefits/Services/PlanUsageService.cs`
  - `OpenSessionFilter(int childProfileId, int storyId, int storyVersionId, int? familyConfirmationId, DateTime startedOnOrAfterUtc)`: thêm điều kiện `session.StartedAt >= startedOnOrAfterUtc`.
  - Thêm `internal static Expression<Func<ReadingSession, bool>> StaleOpenSessionFilter(int childProfileId, int storyId, int storyVersionId, int? familyConfirmationId, DateTime startOfTodayUtc)` (điều kiện đang mở và `StartedAt < startOfTodayUtc`).
  - `HasOpenLibrarySessionAsync(int childProfileId, int storyId, int storyVersionId, DateTime utcNow, CancellationToken ct = default)`: dùng `VietnamTime.StartOfDayUtc(utcNow)`.
- `src/Core/StoryPlatform.Application/Features/PlanBenefits/Interfaces/IPlanUsageService.cs`: đổi chữ ký `HasOpenLibrarySessionAsync` như trên.
- `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildReadingService.cs`
  - `StartAsync`: đánh dấu phiên cũ `Abandoned` (quy tắc 3); truyền `startOfToday` vào `OpenSessionFilter`.
  - `EnsureWeeklyLibraryAllowanceAsync`: truyền `utcNow` vào `HasOpenLibrarySessionAsync`.
- Test (mục 7).

Không sửa: controller, DTO, migration, frontend, các service khác.

## 6. Trường hợp biên

| Tình huống | Kết quả |
|---|---|
| Mở truyện 10:00, mở lại 15:00 cùng ngày | Đọc tiếp, không tính lượt (như hiện tại) |
| Mở truyện hôm qua, không bấm đọc xong, hôm nay mở lại, còn lượt | Phiên cũ → `Abandoned`; phiên mới; +1 lượt; trẻ vẫn ở trang đã đọc |
| Như trên nhưng đã hết lượt | Phiên cũ → `Abandoned`; 403 thông báo hết lượt hiện có; không tạo phiên mới |
| Mở 23:50, mở lại 00:05 hôm sau | Coi là ngày mới → tính lượt (chấp nhận, mốc rõ ràng) |
| Nửa đêm theo UTC khác nửa đêm VN (17:00 UTC) | Dùng ngày VN (UTC+7) |
| Phiên cũ có `ForceExitRequestedAt` hoặc đã `ForceExited`/`Completed` | Không đụng tới |
| Phiên gói gia đình cũ | Cũng `Abandoned`; phiên gia đình vẫn không tính lượt |
| Hai yêu cầu Start đồng thời | Đã có khoá tài khoản + khoá truyện; việc đánh dấu `Abandoned` nằm sau khoá |

## 7. Test cần viết (viết trước, chạy thấy fail)

Unit (`tests/StoryPlatform.UnitTests`):
- `PlanUsageServiceTests`: `HasOpenLibrarySessionAsync` trả `false` cho phiên mở bắt đầu trước 00:00 giờ VN hôm nay; trả `true` cho phiên bắt đầu sau mốc đó; kiểm mốc 16:59:59 UTC / 17:00:00 UTC. Sửa các test hiện có để truyền `utcNow` (chỉ đổi lời gọi, không đổi kỳ vọng).
- `ChildReadingLibraryLimitTests` (hoặc file test StartAsync phù hợp):
  - Phiên mở từ hôm qua + còn lượt → phiên cũ `Abandoned`, `CompletedAt == null`, tạo phiên mới, `Resumed == false`, lượt tăng 1.
  - Phiên mở từ hôm qua + đã hết lượt → 403 đúng thông báo chu kỳ; phiên cũ `Abandoned`; không có phiên mới.
  - Phiên mở hôm nay + đã hết lượt → vẫn đọc tiếp, `Resumed == true` (giữ hành vi cũ).
  - Gói không giới hạn: phiên mở từ hôm qua → `Abandoned` + phiên mới, `LastPage` giữ giá trị tiến độ cũ.
  - Phiên cũ của truyện khác / trẻ khác không bị đổi.
- Cập nhật mock `HasOpenLibrarySessionAsync` theo chữ ký mới.

Integration (`tests/StoryPlatform.IntegrationTests`): toàn bộ suite phải pass. Nếu có test API đọc truyện dựa vào phiên mở từ ngày trước rồi đọc tiếp → dừng và báo.

## 8. Tài liệu cần cập nhật (Claude làm)

- `docs/report5/package_design.md`: thêm câu "Đọc tiếp truyện đang dở trong ngày không mất lượt; sang ngày hôm sau mở lại tính lượt mới".
- Lời nhắc trên giao diện ("đọc tiếp truyện đang dở không tính") giữ nguyên; sẽ cân nhắc thêm "trong ngày" ở một thay đổi frontend riêng nếu người dùng muốn.

## 9. Ràng buộc

- Không bỏ qua guardrail an toàn trẻ em; không đổi kiểm tra quyền/đủ điều kiện truyện.
- Không migration; `Abandoned` đã có trong enum và cột hiện có.
- Không commit/push.

## 10. Quyết định khi triển khai (2026-11-29)

- Test cũ `ChildReadingLibraryLimitTests.StartReading_OpensCycle_ResumesAfterTwoDaysEvenAtLimit` kiểm đúng hành vi mà spec này thay (đọc tiếp phiên mở từ hai ngày trước khi đã hết lượt). Quyết định: đổi tên thành `StartReading_OpensCycle_StaleSessionFromTwoDaysAgo_BlockedAtLimit`, kỳ vọng 403 với thông báo chu kỳ, phiên cũ thành `Abandoned`, không tạo phiên mới. Không đổi test nào khác.
