# Hội thoại với người kể cho gói truyện gia đình (ParentStoryPackage)

Ngày: 2026-12-09 · Nguồn: tài liệu v1.3 mục 6/8 ("Parent manifest phải chứa plan/response asset refs đã xác nhận"), lỗi P1 "gói truyện riêng chưa hỗ trợ hội thoại". Người dùng chọn cách A ngày 2026-12-09.

## 1. Mục đích
Bé đọc truyện phụ huynh tự viết (gói gia đình) cũng được nói chuyện với người kể như với truyện của Creator: người kể mời bé nói, bé tự hỏi "kể lại", "từ này nghĩa là gì". Mọi câu bé nghe phải là câu phụ huynh đã nghe thử và xác nhận.

## 2. Phạm vi
- Có: phụ huynh tạo, sửa, nghe thử, xác nhận gói hội thoại cho truyện tự viết; thêm thành phần "Hội thoại với người kể" khi tạo gói cho từng bé; màn đọc và Core chỉ cho hội thoại khi gói của bé có thành phần này và đúng bản đã xác nhận.
- Không: câu hội thoại riêng cho từng bé (cách B); thay đổi luồng Creator; ứng dụng di động.
- Không được: bé nghe câu chưa được phụ huynh xác nhận; bỏ qua cài đặt EP-07 (tắt hội thoại, trước giờ ngủ, cách dùng micro).

## 3. Cách làm đã chọn và các cách khác
- **A (đã chọn):** dùng lại gói hội thoại gắn với phiên bản truyện (`StorytellingPackageService`, lưu ở `StoryAuthoringOperation`). Phụ huynh xác nhận một lần cho truyện; gói của mỗi bé ghi lại bản đã xác nhận. Ít việc, dùng lại màn `StorytellingMediaReview`, audio tạo một lần. Đổi lại: câu như nhau cho mọi bé đọc truyện đó.
- **B (không chọn):** câu hội thoại riêng trong từng gói của bé. Hợp từng bé hơn nhưng cần kho lưu mới, thêm bước tạo/xem trước, chi phí nhân theo số bé, khoảng gấp 3 khối lượng.

## 4. Lưu trữ (không cần migration)
- `ParentPackageComponents` thêm `Conversation` (bool, mặc định false), nằm trong cột JSON `ComponentsJson` đã có. Gói cũ đọc ra `false`.
- `ParentPackageManifest` thêm `StorytellingRevision` (int?, mặc định null), nằm trong `ManifestJson` đã có. Gói cũ đọc ra `null` = không có hội thoại.
- Gói hội thoại theo phiên bản truyện giữ nguyên cách lưu hiện có. Đã xác nhận thì không sửa được (giữ quy tắc `STORYTELLING_PACKAGE_ALREADY_CONFIRMED`), nên bản ghi trong manifest không bị đổi ngầm. Truyện sửa chữ thì có phiên bản mới, gói của bé chuyển Stale như hiện nay và cần gói hội thoại mới.

## 5. Phía phụ huynh (backend)
- `StorytellingPackageService` cho truyện tự viết (`ParentStoryContext.IsEditorStory`): quyền đã đi qua `MediaStoryAccess.AuthorizeAuthorAsync` → `ParentManualAuthoringPolicy`; các route `api/v1/stories/{storyId}/media/storytelling*` đã mở cho vai trò `User` (phụ huynh) theo snapshot quyền, nên không thêm route hay đổi quyền. Bổ sung: khi truyện tự viết chưa có cảnh cho phiên bản hiện tại thì tạo cảnh/đoạn bằng `ParentStoryPackageLayout.EnsureAsync` trước khi tạo gói (thay vì trả `STORYTELLING_SCENES_NOT_READY`). Trạng thái truyện cho phép giữ như cũ (`MediaReview` hoặc `Ready`).
- Tạo gói cho bé và chọn lại thành phần: `Conversation = true` bắt buộc `Narration = true`, nếu không trả 400 `PACKAGE_CONVERSATION_REQUIRES_NARRATION` (hội thoại chỉ chạy khi có giọng kể). Không cần gói hội thoại đã xác nhận ở bước này.
- Xác nhận gói của bé (`ConfirmAsync`): nếu có `Conversation` thì gọi `LoadApprovedForVersionAsync(storyId, versionId)`; không có bản đã xác nhận → 409 `PACKAGE_CONVERSATION_NOT_READY`; có → ghi `StorytellingRevision = PackageRevision` vào manifest.
- `ValidateManifestAsync` kiểm thêm: manifest có `StorytellingRevision` thì phải còn đúng bản đã xác nhận của phiên bản đó.
- Trạng thái gói cho giao diện: thêm khoá `conversation` — `NotRequested` khi không chọn, `Completed` khi đã có gói hội thoại xác nhận, `Pending` khi chưa.

## 6. Phía bé (Core)
- `ChildReadingService.GetContentAsync`: hội thoại bật khi cấu hình bật, phụ huynh không tắt (EP-07) và **hoặc** phiên không dùng gói gia đình, **hoặc** manifest có `StorytellingRevision` bằng `PackageRevision` của gói hội thoại đã xác nhận. Lời mời, tốc độ, Bedtime, kiểu micro giữ nguyên như truyện Creator.
- `ChildStorytellingService.ProcessAsync`: thay chỗ từ chối mọi phiên có gói gia đình bằng cùng điều kiện trên; sai bản → 403 `DisabledMessage`. Phần phân giải câu hỏi đã nhận `parentPackage`/`manifest` để giới hạn từ vựng theo gói, giữ nguyên.

## 7. Giao diện phụ huynh (frontend)
- Màn gói gia đình (`FamilyPackages.tsx`) thêm mục "Hội thoại với người kể" dùng lại `StorytellingMediaReview` (tạo, sửa, nghe thử, xác nhận). Tách thành component riêng vì `FamilyPackages.tsx` đã 422 dòng.
- Chọn thành phần cho bé và chọn lại thành phần: thêm ô "Hội thoại với người kể". Khoá khi chưa chọn "Giọng đọc". **Mặc định bật khi truyện đã có gói hội thoại được xác nhận, tắt khi chưa** (quyết định của Claude: câu đã được chính phụ huynh xác nhận; đổi được nếu bạn muốn mặc định tắt).
- Nút xác nhận gói của bé: nếu gói có hội thoại mà chưa xác nhận gói hội thoại thì hiện lý do và dẫn tới mục hội thoại.

## 8. Kiểm thử
- Backend unit: thành phần mới đọc được từ JSON cũ; tạo gói hội thoại cho truyện tự viết (kể cả khi chưa có cảnh); hội thoại thiếu giọng đọc → 400; xác nhận gói thiếu gói hội thoại → 409, đủ → manifest có revision; nội dung đọc bật/tắt hội thoại theo manifest; interact với gói gia đình: đúng bản → xử lý, không có thành phần → 403, sai bản → 403; EP-07 vẫn áp dụng.
- Frontend unit + smoke Edge: mục hội thoại trong màn gói gia đình; ô chọn thành phần và quy tắc khoá; bé đọc gói gia đình có hội thoại.
- Toàn bộ suite cả hai repo; tsc, eslint; snapshot quyền và danh sách API nếu có route mới (dự kiến không có route mới).

## 9. Để lại cho người làm
Tên khoá/chuỗi tiếng Việt chi tiết, vị trí mục hội thoại trong màn gói gia đình, cách hiển thị trạng thái `conversation` theo các nhóm trạng thái đang có.
