# Ẩn nút gửi duyệt khi phiên bản đã có yêu cầu duyệt bị đóng

Ngày: 2026-12-23

## Lý do
Khi Admin vô hiệu hoá Creator lúc Moderator đã nhận bài, mục duyệt chuyển sang `Closed` và phiên bản về `ReviewStatus = None`.
`CreatorPublicationService.GetStatusAsync` tính `CanSubmitReview` chỉ theo `ReviewStatus`, nên vẫn trả `true`. Khi bấm gửi,
`PublicStorySubmissionService` gọi `CreatorPublicationGuard.EnsureWritableAsync` và từ chối bằng
`SUBMITTED_VERSION_IMMUTABLE_CREATE_REVISION`, vì phiên bản đã từng có mục duyệt. Trang vì thế hiện một nút không dùng được.

## Mục tiêu
- `CanSubmitReview` khớp với quy tắc API dùng khi nhận yêu cầu gửi duyệt.
- Creator thấy rõ cần tạo bản chỉnh sửa, thay vì dòng "Chưa gửi duyệt".

## Không làm
- Không đổi quy tắc gửi duyệt, trừ/trả lượt, DTO, schema hay cách đóng mục duyệt.
- Không cho gửi lại phiên bản Moderator đã từng nhận.

## Quy tắc
Giữ mọi điều kiện hiện có của `CanSubmitReview`. Riêng nhánh `ReviewStatus == None` chỉ được gửi khi một trong hai điều đúng:
1. Phiên bản chưa từng gửi duyệt (`versionImmutable == false`).
2. Mọi mục duyệt của phiên bản đều do Creator rút hoặc được rút hộ khi còn chờ (`CanResubmitWithdrawn == true`).

Nhánh trả về chỉ vì nhãn (`CanResubmitLabels`) giữ nguyên.

## File
Backend
- `CreatorPublicationService.cs`: tính `FindReusableAsync` một lần, dùng cho cả `CanResubmitWithdrawn` và `CanSubmitReview`.
- `CreatorPublicationServiceTests.cs`

Frontend
- `CreatorPublication.tsx`: nút đã ẩn sẵn khi `canSubmitReview === false`. Thêm tiêu đề "Cần tạo bản chỉnh sửa" và gợi ý
  "Yêu cầu duyệt trước của bản này đã đóng. Muốn gửi duyệt lại, hãy tạo bản chỉnh sửa mới." khi truyện sẵn sàng, đã có ảnh bìa,
  `reviewStatus === 'None'`, không có mục mở, `canSubmitReview === false` và được tạo bản chỉnh sửa.
- `creatorPublicationLifecycle.test.tsx`

## Test
Backend (`ReviewStatus = None`, `Ready`, có ảnh bìa)
- Có mục `Closed`: `CanSubmitReview = false`, `CanCreateRevision = true`.
- Có cả mục `Withdrawn` và `Closed`: `false`.
- Chỉ có mục `Withdrawn` hợp lệ: `true`.
- Chưa từng gửi: `true`.
- Trả về chỉ vì nhãn: vẫn `true`.

Frontend
- `canSubmitReview: false`, `canCreateRevision: true`, có ảnh bìa: không có nút gửi, có nút "Tạo bản chỉnh sửa" và dòng gợi ý.
- Thiếu ảnh bìa: không hiện dòng gợi ý này.
- Bài đã rút: vẫn có nút "Gửi lại phiên bản hiện tại".

## Triển khai
Chỉ cần deploy Backend là nút biến mất. Phần Frontend bổ sung lời giải thích và có thể deploy sau.

## Trường hợp biên phía Frontend
Ngay sau khi lưu ảnh bìa, trang còn giữ `canSubmitReview = false` của lúc chưa có bìa. Không hiện gợi ý "đã đóng" cho tới khi trạng thái mới về.
