# Phụ huynh chia sẻ truyện lên cộng đồng: hướng dẫn API

Phụ huynh (`UserRole.User`) sao chép truyện của gia đình thành một **bản chia sẻ**, soạn lại, gửi kiểm duyệt viên. Muốn nhận thu nhập khi gia đình khác đọc thì cần Admin duyệt riêng ([hướng dẫn](PARENT_INCOME_ENROLLMENT_API_GUIDE.md)). Bản chia sẻ chỉ vào thư viện cộng đồng sau khi kiểm duyệt viên duyệt.

Trang bấm thử: [parent-community-publishing-api-test-guide.html](api/parent-community-publishing-api-test-guide.html). Thiết kế: [spec](superpowers/specs/2026-12-24-parent-community-publishing-design.md).

## 1. Luồng

1. `POST /parent/community-stories` tạo bản chia sẻ (Draft). Truyện gốc không đổi.
2. Soạn bằng các API sẵn có của nhà sáng tạo: lưu nội dung, kiểm tra an toàn, chốt nội dung, xác nhận media, chọn bìa.
3. `GET {id}/personal-info` cho biết email, số điện thoại và tên người trong gia đình còn trong truyện.
4. `POST {id}/submit` gửi kiểm duyệt viên. `isPublished` vẫn là `false`.
5. Kiểm duyệt viên xử lý:
   - **Duyệt**: truyện vào thư viện, tên tác giả là bút danh nếu phụ huynh đã được duyệt nhận thu nhập, nếu chưa là "Phụ huynh".
   - **Yêu cầu sửa**: phụ huynh tạo bản chỉnh sửa rồi gửi lại, không tốn lượt.
   - **Từ chối**: truyện không công khai.
6. Muốn gỡ hoặc sửa truyện đang đăng: gửi yêu cầu gỡ và chờ kiểm duyệt viên.

## 2. Quyền

Quyền `parent.community.publish` mặc định có ở vai trò `User`. Mọi API chỉ làm việc trên bản chia sẻ của chính người gọi. Token trẻ, Moderator, Administrator và ContentCreator nhận 403 ở `/parent/community-stories`.

API của nhà sáng tạo mà phụ huynh cũng dùng được:

| Nhóm | Đường dẫn |
|---|---|
| Đọc, lưu, khôi phục phiên bản | `/creator/stories/{id}`, `/history`, `/manual/versions`, `/content/versions`, `/content/restore` |
| Kiểm tra và chốt nội dung | `/creator/stories/{id}/content/check`, `/manual/confirm-content` |
| Trạng thái, góp ý, bản sửa, xin gỡ | `/creator/stories/{id}/publication`, `/findings`, `/revisions`, `/removal-requests` |
| Rút yêu cầu duyệt | `/PublicStorySubmission/{itemId}/withdraw` |
| Thùng rác | `/creator/stories/trash`, `/{id}/trash`, `/{id}/restore` |
| Thu nhập | `/CreatorStatistics/reading`, `/CreatorStatistics/revenue`, `/creator-payouts/me`, `/creator-payouts/me/account` |

Vẫn chỉ dành cho nhà sáng tạo: tạo truyện mới trong studio, danh sách studio, nhập file, học liệu, gợi ý sửa bằng AI, `/CreatorStatistics/content`, `/PublicStorySubmission/submit`.

## 3. API mới

Gốc: `/api/v1/parent/community-stories`.

### `POST /`: tạo bản chia sẻ

```json
{
  "sourceStoryId": 1,
  "operationId": "mã-do-client-sinh",
  "description": "Giới thiệu ngắn",
  "sourceDeclaration": "Gia đình tự viết",
  "rightsDeclaration": "Gia đình có quyền chia sẻ"
}
```

Trả 201 "Đã tạo bản chia sẻ. Truyện chưa công khai." cùng một `CommunityShareDto`. Mất mạng thì gửi lại đúng `operationId` và nội dung cũ; hệ thống trả lại bản đã tạo.

### `GET /`: danh sách

Query: `sourceStoryId` (tùy chọn), `pageIndex` từ 1, `pageSize` từ 1 đến 100. Mỗi dòng:

| Trường | Ý nghĩa |
|---|---|
| `storyId`, `sourceStoryId`, `title`, `coverImageUrl`, `createdAt` | Thông tin truyện |
| `status` | Trạng thái soạn: Draft, MediaProcessing, MediaReview, Ready, Archived |
| `reviewStatus` | Trạng thái duyệt của phiên bản hiện hành: None, Pending, Approved, ChangesRequested, Rejected |
| `isPublished` | Đang ở thư viện |
| `isLocked` | Bị gỡ và khóa vì vi phạm |
| `isTrashed` | Đang trong thùng rác |
| `openReviewItemId` | Yêu cầu duyệt đang mở, dùng để rút |
| `removalPending` | Đã xin gỡ, kiểm duyệt viên chưa xử lý |
| `lastDecisionReason` | Lý do của lần trả về, từ chối hoặc gỡ gần nhất |

### `GET /{storyId}/personal-info`

`{ storyVersionId, hasContactInfo, warnings: [{ field, start, length, text }] }`. `hasContactInfo = true` thì không gửi duyệt được. `warnings` là tên bé hoặc tên phụ huynh; phụ huynh được gửi nếu xác nhận.

### `PUT /{storyId}/description`

`{ "description": "..." }`, 1 đến 1.000 ký tự. Trả 200 cùng bản chia sẻ. Có email hoặc số điện thoại thì trả 409 `PERSONAL_INFO_BLOCKED`. Truyện đang công khai, có yêu cầu đang mở, trong thùng rác hoặc bị khóa cũng trả 409.

### `POST /{storyId}/submit`

```json
{ "storyVersionId": 2008, "contentCategoryIds": [11], "consentToPublish": true, "acknowledgePersonalInfo": true }
```

Trả 200 "Đã gửi kiểm duyệt viên. Truyện chỉ xuất hiện trong thư viện sau khi được duyệt." và `itemId`.

### `GET /quota`

`{ monthlyAllowance, remaining, resetsAt, purchasedRemaining, purchasedExpiresAt }`. Hạn mức riêng của phụ huynh, mặc định 2 lượt mỗi tháng theo giờ Việt Nam. Rút yêu cầu thì được hoàn lượt.

Từ 26/12/2026 phụ huynh đang có gói tháng mua thêm được lượt gửi duyệt (gói `Thêm lượt gửi duyệt truyện`, xem `PARENT_PLANS_PAYMENT_API_GUIDE.md`):
- `remaining` gồm cả lượt của tháng và lượt mua thêm.
- `purchasedRemaining`: phần mua thêm còn dùng được. `purchasedExpiresAt`: hạn sớm nhất của phần đó (UTC), `null` khi không có.
- `resetsAt` chỉ áp dụng cho lượt của tháng. Lượt mua thêm dùng trong 90 ngày từ lúc thanh toán, kể cả khi gói tháng đã hết.

## 4. Bảng lỗi

| Mã | Khi nào | `errors` / câu báo |
|---|---|---|
| 400 | `sourceStoryId` < 1 | "Mã truyện gốc không hợp lệ." |
| 400 | Thiếu hoặc quá dài | "OperationId / Mô tả / Khai báo nguồn / Khai báo quyền sử dụng cần từ 1 đến 100 / 1000 / 2000 / 2000 ký tự." |
| 400 | Phân trang sai | "Phân trang không hợp lệ." |
| 400 | Chưa đồng ý | "Bạn cần đồng ý công khai truyện trước khi gửi duyệt." |
| 400 | Chưa có media | "Truyện chưa sẵn sàng (chưa tạo xong media) nên chưa thể gửi duyệt." |
| 400 | Chưa có bìa | "Truyện cần có ảnh bìa trước khi gửi duyệt. Hãy chọn một tranh làm ảnh bìa rồi gửi lại." |
| 403 | Tài khoản không hoạt động | "Chỉ tài khoản phụ huynh đang hoạt động mới chia sẻ được truyện của gia đình." |
| 404 | Truyện không phải của mình | |
| 409 | `operationId` cũ, nội dung khác | "OperationId đã được dùng cho yêu cầu khác." |
| 409 | Truyện gốc chưa xong | `COMMUNITY_SHARE_SOURCE_NOT_READY` |
| 409 | Đã có bản chia sẻ | `COMMUNITY_SHARE_EXISTS` |
| 409 | Bản cũ bị gỡ và khóa | `COMMUNITY_SHARE_LOCKED` |
| 409 | Còn email, số điện thoại | `PERSONAL_INFO_BLOCKED` |
| 409 | Còn tên, chưa xác nhận | `PERSONAL_INFO_ACKNOWLEDGEMENT_REQUIRED` |
| 409 | Chưa kiểm tra an toàn | `CONTENT_MODERATION_CHECK_REQUIRED`, `SAFETY_MODERATION_REQUIRED` |
| 409 | Hết lượt gửi duyệt | "Bạn đã hết lượt gửi duyệt. Hãy chờ hạn mức tháng sau hoặc mua thêm lượt ở trang Nâng cấp gói." |
| 409 | Đang có yêu cầu mở | "Phiên bản này đang chờ duyệt." hoặc "Truyện đang có yêu cầu duyệt chưa xong." |

## 5. Thu nhập

- Từ 26/12/2026, lượt đọc chỉ được tính khi phụ huynh đã được Admin duyệt nhận thu nhập hoặc còn thời gian chuyển tiếp 30 ngày. Xem [PARENT_INCOME_ENROLLMENT_API_GUIDE.md](PARENT_INCOME_ENROLLMENT_API_GUIDE.md).
- Dùng chung quỹ và luật lượt đọc hợp lệ với nhà sáng tạo. Con của chính tác giả đọc thì không được tính.
- Danh sách chi của admin (`GET /admin/creator-payouts/due`) có `accountRole = "User"` cho phụ huynh.
- `GET /AdminStatistics/creators` có dòng của phụ huynh và `parentAuthors`; số nhà sáng tạo đếm riêng.
  - Lọc theo loại tác giả bằng `authorRoles=ContentCreator` hoặc `authorRoles=User` (lặp lại được; bỏ trống = tất cả).
  - `earningsByRole` và `validReadsByRole` luôn có hai dòng `ContentCreator`, `User`; cộng lại bằng số tổng.
- `GET /AdminStatistics/revenue`: `creatorPayouts` có `parentsPaid`, `parentsWithBalance`, là số phụ huynh nằm trong `creatorsPaid`, `creatorsWithBalance`.
- Phụ huynh không chấm sao cho truyện của mình (403).

## 6. Xóa tài khoản

`GET /Auth/me/delete-preview` trả thêm `publishedStoryCount` và `unpaidBalanceVnd`. Còn số dư thì `DELETE /Auth/me` cần `forfeitBalance: true` và `expectedForfeitVnd` bằng đúng `unpaidBalanceVnd` phụ huynh đã xem. Số dư đã khác thì trả 409 `FORFEIT_BALANCE_CHANGED`, màn hình phải tải lại bản xem trước và hỏi lại. Thiếu `forfeitBalance` thì trả 400 "Bạn còn số dư thu nhập chưa nhận. Hãy xác nhận bỏ số dư này để tiếp tục." Khi xóa, hệ thống gỡ các bản chia sẻ, đóng yêu cầu duyệt đang mở và xóa thông tin ngân hàng.

## 7. Cài đặt và triển khai

- Migration `20261224094144_AddParentMonthlySubmitCredits` thêm cột `ParentMonthlySubmitCredits` (mặc định 2). Cần áp trước khi chạy bản mới.
- Admin đổi hạn mức ở `PUT /Payment/admin/settings`, trường `parentMonthlySubmitCredits`. Bỏ trống thì giữ giá trị cũ.
