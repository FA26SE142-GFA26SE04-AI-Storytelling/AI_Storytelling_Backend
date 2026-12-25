# Ảnh bìa nhẹ dạng WebP cho các danh sách truyện

- **Ngày:** 2026-12-25
- **Trạng thái:** Đã duyệt ngày 2026-12-25
- **Repo:** Backend. Frontend không phải sửa.

## 1. Lý do

Thư viện hiện ảnh bìa rất chậm: ảnh hiện dần từ trên xuống, nhiều thẻ chỉ thấy hình hoa sen. Đo trên production ngày 25/12/2026:

- 10 ảnh bìa đầu của `community/showcase` đều là PNG 1376×768, nặng 1,6–2,1 MB. Mỗi ảnh tải mất khoảng 1–3 giây, dù CloudFront đã có sẵn trong cache.
- Thư viện có 40 truyện, tức khoảng 80 MB nếu ảnh nào cũng cỡ này.
- Ảnh đi thẳng từ CloudFront nên nâng server API không giúp được.
- Link ký đổi mỗi 10 phút (`S3MediaStorage.SignedUrlExpiryStepSeconds`), nên trình duyệt phải tải lại ảnh đã có.

Nén thử 6 ảnh bằng SkiaSharp 3.119.4, thư viện Backend đang dùng, giữ nguyên kích thước:

| Chất lượng | Dung lượng mỗi ảnh | PSNR | Thời gian trên máy dev |
|---|---|---|---|
| 80 | 117–236 KB | 34,6–37,2 dB | 106–133 ms |
| **85 (chọn)** | **147–282 KB** | 36,3–38,5 dB | 116–143 ms |
| 90 | 202–364 KB | 38,6–40,4 dB | 132–158 ms |

Mức 85 giảm khoảng 9 lần. Đặt cạnh ảnh gốc ở tỉ lệ 1:1 (một ảnh), không thấy khác biệt bằng mắt.

## 2. Mục tiêu

- Mọi nơi hiện bìa cho phụ huynh, bé, Creator và khách dùng bản WebP khi đã có.
- Truyện cũ và mới đều có bản nhẹ mà không cần thao tác tay.
- Cùng một bìa giữ nguyên link ít nhất 2 giờ.

## 3. Không làm

- Không đổi ảnh minh họa trong màn đọc, trình chọn ảnh bìa và màn duyệt. Các nơi đó vẫn dùng ảnh gốc. Ảnh trong màn đọc cũng nặng như vậy, nên là việc kế tiếp nếu cách này cho kết quả tốt.
- Không thu nhỏ kích thước, không tạo nhiều cỡ.
- Không đổi DTO, route, CDK, CloudFront.
- Không xử lý bìa là link ngoài (`https://…`).

**Phản mục tiêu:** không sửa hay xóa ảnh gốc; không để kiểm duyệt viên duyệt trên bản nén; không để lộ bìa cho người không có quyền.

## 4. Phương án

| Phương án | Nhận xét |
|---|---|
| **Worker tạo file WebP cạnh ảnh gốc, `StoryCoverResolver` chọn file (chọn)** | Một cơ chế cho cả truyện cũ và mới, không làm chậm việc tạo truyện, Frontend không phải sửa |
| Đổi PNG sang WebP ngay lúc lưu ảnh sinh ra | Đơn giản nhưng mất ảnh gốc, và không sửa được ảnh cũ |
| `next/image` ở Frontend | Link ký đổi liên tục nên cache kém; nhiều bìa là CSS background; tốn hạn mức Vercel |
| CloudFront + Lambda đổi ảnh | Thêm hạ tầng và phải `cdk deploy` |

## 5. Quy tắc

### 5.1 Dữ liệu

- Thêm cột `PreviewUrl` (nullable, tối đa 520 ký tự) vào `media_assets`, kèm migration. Không thêm index.
- Khóa file suy ra từ ảnh gốc: `{Url}.preview.webp`. Một hàm dùng chung `MediaPreview.KeyFor(url)` ở tầng Application.
- **Bản nhẹ chỉ hợp lệ khi `PreviewUrl == KeyFor(Url)`.** Nếu `Url` của asset đổi, bản cũ tự hết hiệu lực mà không phải sửa những nơi đang ghi `Url`. File ảnh có GUID trong tên và không bị ghi đè, nên khóa này luôn ứng với đúng một ảnh.

### 5.2 Tạo bản nhẹ

`CoverPreviewWorker` chạy nền:

1. Mỗi 2 phút lấy các `CoverImageUrl` dạng `scene:` khác nhau của truyện chưa xóa (chỉ cột đó), tách mã asset bằng `StoryCover.TryParse`.
2. Chọn asset `Illustration`, `Ready`, `Url` là khóa trong kho, và chưa có bản nhẹ hợp lệ.
3. Xử lý **lần lượt từng ảnh**, nghỉ 2 giây giữa hai ảnh, tối đa 20 ảnh mỗi lượt, để không chiếm CPU của server 0,25 vCPU.
4. Đọc ảnh, đổi sang WebP chất lượng 85, tải lên khóa ở 5.1.
5. Ghi `PreviewUrl` bằng `ExecuteUpdateAsync`, điều kiện `Id` khớp và `Url` vẫn là ảnh vừa đọc. Chỉ ghi cột này để không đè thay đổi khác.

Giữ ảnh gốc, không tạo bản nhẹ, khi:

| Trường hợp | Lý do |
|---|---|
| Ảnh có hướng xoay EXIF khác bình thường | Bản nén mất thông tin xoay, ảnh và vùng cắt sẽ lệch |
| Ảnh động | Bản nén chỉ còn một khung hình |
| Lớn hơn 25 triệu điểm ảnh | Tốn RAM; đọc kích thước từ header trước khi giải mã |
| Bản WebP không nhỏ hơn ít nhất 20% | Không đáng |
| Không giải mã được | Ảnh lỗi |

Các asset trên được nhớ trong RAM để không thử lại tới lần khởi động sau. Lỗi kho hoặc mạng thì thử lại ở lượt sau, xếp sau các ảnh chưa từng lỗi để ảnh mất file không chiếm hết lượt. Một ảnh lỗi không dừng cả lượt. Log chỉ ghi mã asset và loại lỗi.

Nền trong suốt được giữ. Màu được chuyển về sRGB.

Cấu hình `MediaPreview:Enabled` mặc định `true`, nên không cần `cdk deploy`.

### 5.3 Chọn ảnh để hiển thị

`StoryCoverResolver.ResolveAsync`: dùng `PreviewUrl` khi hợp lệ, ngược lại dùng `Url`. Phần `#crop=…` giữ nguyên, vì kích thước ảnh không đổi nên vùng cắt vẫn đúng.

**Màn duyệt luôn dùng ảnh gốc.** Thêm `ResolveOriginalAsync` vào `IStoryCoverResolver`; mọi service trong `Features/Moderation` và `Features/ContentReports` chuyển sang hàm này.

Quyền xem không đổi: resolver chỉ chạy sau khi service đã lọc truyện theo quyền, và bản nhẹ cũng nằm trong kho riêng, chỉ mở bằng link ký.

### 5.4 Link ổn định

Bìa (cả bản nhẹ lẫn ảnh gốc qua `ResolveAsync`) dùng hạn ký theo mốc 2 giờ: hết hạn tại mốc 2 giờ kế tiếp cộng thêm 2 giờ. Link sống 2–4 giờ và không đổi trong mỗi khung 2 giờ. Hiện nay link sống 2 giờ đến 2 giờ 10 phút.

Hạn được trừ 30 giây trước khi gọi `GetSignedUrlAsync`, để bước làm tròn lên 10 phút sẵn có rơi đúng vào mốc. Media trong màn đọc giữ cách ký cũ.

**Đánh đổi:** sau khi thu hồi một truyện, link bìa đã cấp có thể còn mở được tối đa 4 giờ thay vì khoảng 2 giờ. Chỉ áp dụng cho ảnh bìa, không cho nội dung truyện.

### 5.5 Xóa file

`StoryTrashExpirationService` xóa `KeyFor(path)` cùng lúc với ảnh gốc `path` khi asset có `PreviewUrl`. Ảnh gốc còn được truyện hoặc gói khác dùng thì giữ cả hai. File không tồn tại không phải là lỗi.

## 6. File cần sửa

| File | Thay đổi |
|---|---|
| `Domain/Entities/MediaAsset.cs`, `MediaAssetConfiguration.cs`, migration mới | Cột `PreviewUrl` |
| `Application/Features/MediaStorage/MediaPreview.cs` (mới) | `KeyFor`, kiểm tra hợp lệ |
| `Application/Features/Stories/Services/StoryCoverResolver.cs` và interface | 5.3, 5.4 |
| `Application/Features/ReadingSessions/Services/ChildMediaUrlSigner.cs` và interface | Cho phép ký với hạn riêng |
| Service trong `Features/Moderation`, `Features/ContentReports` có gọi `ResolveAsync` | Dùng `ResolveOriginalAsync` |
| `Application/Features/CreatorAuthoring/Services/StoryTrashExpirationService.cs` | 5.5 |
| `Infrastructure/Storage/WebpPreviewEncoder.cs` (mới) | Đổi ảnh bằng SkiaSharp |
| `Infrastructure/BackgroundServices/CoverPreviewWorker.cs` (mới), `DependencyInjection.cs` | 5.2 |
| Tài liệu API có mô tả `coverImageUrl` | Ghi chú: có thể là WebP, link đổi theo khung 2 giờ, không được lưu lại |

## 7. Test

**Bộ đổi ảnh**
1. PNG lớn → WebP cùng kích thước, nhỏ hơn.
2. Giữ nền trong suốt.
3. EXIF xoay, ảnh quá lớn, file hỏng, ảnh không giảm đủ 20% → không tạo.

**Worker**
4. Tạo bản nhẹ cho bìa đang dùng; bỏ qua tranh không làm bìa và asset chưa `Ready`.
5. Chạy lần hai không đọc hay tải lên lại.
6. Một ảnh lỗi, ảnh sau vẫn xong; lỗi mạng được thử lại, ảnh hỏng thì không.
7. `Url` đổi giữa lúc xử lý → không ghi `PreviewUrl`.

**Resolver**
8. Có bản nhẹ hợp lệ → link bản nhẹ, giữ nguyên `#crop`.
9. Chưa có, hoặc `PreviewUrl` không khớp `Url` → ảnh gốc.
10. `ResolveOriginalAsync` luôn trả ảnh gốc; các service duyệt dùng hàm này.
11. Hai lần gọi trong cùng khung 2 giờ cho cùng link; sang khung sau thì đổi; link luôn còn ít nhất gần 2 giờ.

**Xóa:** 12. Xóa cả hai file; ảnh dùng chung thì giữ cả hai.

**PostgreSQL thật:** 13. Migration chạy được; truy vấn ở 5.2 và `ExecuteUpdateAsync` đúng.

## 8. Kiểm chứng trước khi bàn giao

- Trang so sánh ảnh gốc và bản WebP của ít nhất 6 bìa, ở cỡ thẻ và cỡ thật, để người dùng duyệt chất lượng trước khi merge.
- Bộ đổi ảnh chạy được trên Linux ARM64. `SkiaSharp.NativeAssets.Linux.NoDependencies` đã có trong dự án và `ImageSheetProvider` đang dùng SkiaSharp trên production.
- Sau deploy: đo lại dung lượng bìa của `community/showcase`.

## 9. Triển khai

- Migration chỉ thêm một cột nullable, chạy theo cơ chế hiện có của dự án.
- Sau deploy, worker xử lý dần ảnh cũ, tối đa 20 ảnh mỗi 2 phút. Trong lúc chờ, bìa chưa xử lý vẫn dùng ảnh gốc. Truyện mới có bản nhẹ sau khoảng 2 phút.
- Tắt việc tạo mới: `MediaPreview:Enabled=false`. Muốn quay về ảnh gốc hoàn toàn: revert code; cột và file thừa không gây hại.

## 10. Ràng buộc

- Bản nhẹ chỉ tạo từ ảnh `Ready`, tức ảnh đã qua kiểm tra an toàn. Không thay đổi quy trình duyệt của người.
- Không đổi kỳ vọng của test cũ, trừ mock của `IStoryCoverResolver` trong test duyệt, vì các service đó gọi hàm mới.
- Không đọc hay in `appsettings.*.json`, `.env`, connection string.
