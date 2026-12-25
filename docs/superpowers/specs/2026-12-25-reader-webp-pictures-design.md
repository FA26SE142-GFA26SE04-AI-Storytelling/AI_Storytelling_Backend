# Tranh nhẹ dạng WebP cho màn đọc của bé

- **Ngày:** 2026-12-25
- **Trạng thái:** Đã duyệt ngày 2026-12-25
- **Repo:** Backend. Frontend không phải sửa.
- **Nối tiếp:** `2026-12-25-cover-webp-preview-design.md` (PR #384, đã deploy)

## 1. Lý do

Bìa truyện đã nhẹ đi khoảng 8 lần, nhưng tranh khi bé đọc vẫn là PNG gốc. Số liệu kho media production ngày 25/12/2026, gồm cả các bản cũ:

| Loại ảnh | Số file | Dung lượng giữa (median) | Tổng |
|---|---|---|---|
| Tranh cảnh (`scene…png`) | 815 | 2.034 KB | 1.594 MB |
| Tranh câu hỏi tương tác (`listening…png`) | 263 | 1.859 KB | 463 MB |

- Màn đọc tải cùng lúc 1–3 tranh khi vào mỗi cảnh (`ScenePictures`), nên một cảnh có thể tới khoảng 6 MB.
- Truyện gia đình còn chậm hơn: tranh đi qua server API (`ChildPackageAssetsController`, 0,25 vCPU) với `no-store`, không qua CloudFront.

Nén thử bằng `WebpPreviewEncoder` đang chạy, giữ nguyên 1376×768: 8 tranh cảnh giảm từ 14,9 MB xuống khoảng 1,7 MB; 7 tranh tương tác giảm từ 12,2 MB xuống 1,3 MB.

## 2. Mục tiêu

- Mọi tranh trong màn đọc của bé dùng bản WebP khi đã có, gồm cả truyện gia đình.
- Tranh cũ và mới đều có bản nhẹ mà không cần thao tác tay.
- Bé vẫn thấy tranh gốc nếu bản nhẹ chưa có hoặc bị lỗi.

## 3. Không làm

- **Âm thanh.** Giọng đọc cảnh là WAV, median khoảng 2,2 MB, nặng ngang tranh. Đây là việc đáng làm kế tiếp, nhưng cần spec riêng vì ảnh hưởng tới mốc tô chữ và trình phát.
- Không thu nhỏ kích thước, không đổi DTO, route, schema, CDK, Frontend.
- Không đổi thời hạn link trong màn đọc (2 giờ, đổi mỗi 10 phút). Kéo dài sẽ làm link tranh sống lâu hơn sau khi thu hồi truyện.

**Phản mục tiêu:** không để người duyệt xem bản nén thay cho tranh gốc; không bỏ qua bước kiểm quyền truyện gia đình; không ghi đường dẫn bản nhẹ vào cột `Url`.

## 4. Phương án

| Phương án | Nhận xét |
|---|---|
| **Mở rộng `CoverPreviewWorker` và chọn bản nhẹ lúc ký link (chọn)** | Dùng lại cột, bộ đổi ảnh, worker và luồng xóa file đang chạy; không migration |
| Tra bản nhẹ trong `ChildMediaUrlSigner` theo đường dẫn | Một chỗ duy nhất, nhưng thêm một truy vấn theo cột `Url` không có index cho mọi lần ký, kể cả âm thanh |
| Lưu WebP ngay khi sinh ảnh, bỏ PNG | Mất ảnh gốc và không sửa được ảnh cũ |

## 5. Quy tắc

### 5.1 Worker tạo bản nhẹ cho nhiều ảnh hơn

Ngoài ảnh bìa, `CoverPreviewWorker` xử lý thêm mọi asset `Illustration` và `ListeningImage` đang dùng (`IsCurrent`), `Ready`, chưa xóa, có `Url` là khóa trong kho.

- Thứ tự: ảnh chưa từng lỗi trước; trong đó bìa trước, rồi tới asset mới nhất.
- Điều kiện "chưa có bản nhẹ hợp lệ" (`PreviewUrl` null hoặc khác `Url + ".preview.webp"`) lọc ngay trong SQL, để mỗi lượt không tải các ảnh đã xong.
- Giữ nguyên: mỗi lượt 20 ảnh, nghỉ 2 giây giữa hai ảnh, 2 phút một lượt, quy tắc giữ ảnh gốc, cách ghi `PreviewUrl`, công tắc `MediaPreview:Enabled`.
- Tên worker và section cấu hình không đổi, để không đổi cấu hình đang chạy.

### 5.2 Chọn đường dẫn để hiển thị

Thêm vào `MediaPreview`:

- `DisplayPath(MediaAsset asset)`: khóa bản nhẹ hợp lệ, không có thì `Url`.
- `DisplayPaths(IEnumerable<MediaAsset> assets)`: hàm tra `Url` gốc → đường dẫn hiển thị; đường dẫn lạ trả nguyên.

Chỉ dùng lúc tạo link. **Không gán vào `asset.Url`**, vì entity có thể đang được EF theo dõi và sẽ bị ghi xuống database.

| Nơi | Thay đổi |
|---|---|
| `ChildReadingService.GetContentAsync` | Truyền hàm tra vào `SignAsync(content, …)`. Hàm ký áp cho mọi đường dẫn, nên phủ tranh cảnh, tranh tương tác, tranh tìm vật, tranh nhân vật |
| `ChildListeningService` (`RevealImageUrl`) | `DisplayPath(picture)` |
| `ParentStoryReflectionService`, `ParentStorySummaryService` | Tranh phụ huynh xem lại dùng `DisplayPath` |
| `StoryCoverResolver` | Dùng chung `DisplayPath`, hành vi không đổi |

Tọa độ vùng tranh (hotspot, tìm vật) là tỉ lệ 0–1 và kích thước ảnh không đổi, nên vẫn đúng.

### 5.3 Truyện gia đình

`ParentStoryPackageReader.ProxyAsset` đổi `Url` thành `/api/v1/child/manual-stories/…`, không đi qua ký link. `ChildPackageAssetsController` sẽ:

1. Kiểm quyền bằng `AuthorizeAssetAsync` như hiện nay.
2. Đọc bản nhẹ nếu `ValidKey` có giá trị. Đọc lỗi thì ghi cảnh báo (mã asset, loại lỗi) và đọc ảnh gốc. Yêu cầu bị hủy thì dừng, không đọc tiếp.
3. **Kiểm quyền lần hai sau khi đọc**, như hiện nay, rồi mới trả file. Giữ `no-store`.

`ParentPackageAssetsController` (phụ huynh xem trước khi xác nhận) giữ ảnh gốc.

### 5.4 Nơi vẫn dùng ảnh gốc

Màn duyệt của Moderator, báo cáo nội dung, xem trước gói media của Creator và phụ huynh, trình chọn ảnh bìa, và mọi bước AI đọc ảnh (định vị vật thể, kiểm tra khớp nội dung).

### 5.5 Xóa file

Không đổi. `StoryTrashExpirationService` đã xóa bản nhẹ của mọi asset thuộc truyện.

## 6. Trường hợp biên

| Trường hợp | Xử lý |
|---|---|
| Phiên đọc dùng phiên bản cũ, ảnh không còn `IsCurrent` | Có bản nhẹ thì dùng, không thì ảnh gốc |
| Ảnh vừa được sinh lại | `Url` khác nên bản nhẹ cũ tự hết hiệu lực |
| Gói gia đình sao chép ảnh từ truyện gốc | Dùng chung một file bản nhẹ; worker ghi `PreviewUrl` cho bản sao |
| Ảnh tương tác có nền trong suốt | Bộ đổi ảnh đã giữ độ trong suốt |
| Hai asset cùng `Url`, chỉ một có `PreviewUrl` | Hàm tra dùng bản nhẹ, vì cùng một ảnh |

## 7. File cần sửa

| File | Thay đổi |
|---|---|
| `Application/Features/MediaStorage/MediaPreview.cs` | `DisplayPath`, `DisplayPaths` |
| `Application/Features/ReadingSessions/Services/ChildMediaUrlSigner.cs` | `SignAsync(content, …)` nhận thêm hàm tra tùy chọn |
| `ChildReadingService.cs`, `ChildListeningService.cs`, `ParentStoryReflectionService.cs`, `ParentStorySummaryService.cs`, `StoryCoverResolver.cs` | 5.2 |
| `Api/Controllers/ChildPackageAssetsController.cs` | 5.3 |
| `Infrastructure/BackgroundServices/CoverPreviewWorker.cs` | 5.1 |
| `docs/API_FRONTEND_ACTOR_FLOWS.md` | Ghi chú ở API nội dung đọc và API ảnh truyện gia đình |

## 8. Test

**Worker**
1. Tạo bản nhẹ cho tranh cảnh và tranh tương tác đang dùng; bỏ qua ảnh không `IsCurrent` (trừ khi là bìa), chưa `Ready`, đã xóa, và âm thanh.
2. Bìa được xử lý trước tranh khác khi vượt quá một lượt.
3. Ảnh đã có bản nhẹ không bị đọc lại; ảnh có `PreviewUrl` lệch `Url` được làm lại.

**Nội dung đọc**
4. Tranh cảnh, tranh tương tác và `RevealImageUrl` trỏ tới bản nhẹ khi hợp lệ, tới ảnh gốc khi chưa có. Âm thanh không đổi.
5. Sau khi lấy nội dung, `Url` của entity không đổi.
6. Tranh phụ huynh xem lại (cảm nhận, bản kể) dùng bản nhẹ.

**Truyện gia đình**
7. Trả bản nhẹ với `image/webp`; chưa có hoặc đọc lỗi thì trả ảnh gốc.
8. Mất quyền giữa lúc đọc file → không trả ảnh. Âm thanh vẫn hỗ trợ tải theo đoạn (Range).

**Không đổi**
9. Màn duyệt và xem trước gói media vẫn nhận ảnh gốc.
10. PostgreSQL thật: truy vấn mới của worker chạy đúng.

**Test cũ phải đổi**, vì quy tắc đã đổi có chủ đích, đều ở `CoverPreviewWorkerTests`:
- `Creates_preview_for_cover_only`: tranh không làm bìa nay cũng có bản nhẹ.
- `Skips_unready_deleted_and_external`: dòng asset 5 (truyện có bìa là link ngoài) nay được xử lý vì là tranh đang dùng.

Test cũ khác bị hỏng thì dừng và báo.

## 9. Kiểm chứng và triển khai

- Trước khi merge: người dùng duyệt trang so sánh ảnh, lần này gồm tranh tương tác và tranh tìm vật ở cỡ thật.
- Không có migration, không cần `cdk deploy`.
- Còn tối đa khoảng 1.000 ảnh cũ. Lần trước mỗi ảnh mất khoảng 3,5 giây kể cả nghỉ, tức khoảng **3 giờ** cho toàn bộ. CPU sẽ tăng từng đợt trong thời gian này, nên deploy vào lúc ít người dùng và không ngay trước buổi demo.
- Dung lượng kho tăng khoảng 0,25 GB. Ảnh gốc vẫn giữ.
- Sau deploy: đo tranh của một truyện, xem CPU, log cảnh báo và số bản nhẹ đã tạo.
- Tắt tạo mới: `MediaPreview:Enabled=false`. Quay về ảnh gốc hoàn toàn: revert code.

## 10. Ràng buộc

- Chỉ dùng ảnh `Ready` đã qua kiểm tra an toàn. Bản nhẹ được tạo từ đúng tấm ảnh đã duyệt và gắn với `Url` của nó; quy trình duyệt không đổi.
- Log không chứa link ký hay mã của bé.
- Không đọc hay in `appsettings.*.json`, `.env`, connection string.
