# Ảnh bìa nhẹ dạng WebP — Kế hoạch triển khai

> **Thực thi:** theo `D:\University\Term9\SEP490\CLAUDE.md`, Codex code từng Task, Claude review và tự chạy test sau mỗi Task. Codex hết hạn mức đến 23:09 ngày 06/01/2027; Claude chỉ code thay khi người dùng cho phép riêng cho plan này.

**Goal:** Các danh sách truyện hiện ảnh bìa WebP nhẹ hơn khoảng 9 lần, còn ảnh gốc và màn duyệt giữ nguyên.

**Architecture:** Một worker trong Core API tạo file `{Url}.preview.webp` cạnh ảnh gốc và ghi `MediaAsset.PreviewUrl`. `StoryCoverResolver` trả bản nhẹ khi khóa đó khớp `Url` hiện tại; các service duyệt gọi hàm riêng luôn trả ảnh gốc.

**Tech Stack:** .NET 10, EF Core 8 (Npgsql), SkiaSharp 3.119.4 (đã có), xUnit, Moq.

**Spec:** `docs/superpowers/specs/2026-12-25-cover-webp-preview-design.md`. Đọc spec trước khi code.

## Global Constraints

- Không sửa hay xóa ảnh gốc, trừ luồng dọn thùng rác sẵn có.
- Không đổi DTO, route, quyền, CDK, Frontend. Không thêm package.
- **Migration (AGENTS.md):** chỉ được sinh đúng một migration `AddMediaAssetPreviewUrl`, và chỉ khi người dùng đồng ý rõ ràng. Không chạy `dotnet ef database update`, không sửa migration cũ, không chạy vào database của người dùng.
- Không đổi giá trị mong đợi của test cũ, trừ mock `IStoryCoverResolver` trong test duyệt: đổi `ResolveAsync` thành `ResolveOriginalAsync`. Test cũ khác bị hỏng thì dừng và báo.
- Log không chứa link ký; chỉ ghi mã asset và loại lỗi.
- Không commit, push khi người dùng chưa yêu cầu. Không đụng thay đổi chưa commit của branch khác.
- Không đọc hay in `appsettings.*.json`, `.env`, connection string.

## Review Focus

Các trường hợp spec chưa nêu test riêng, đã gán vào Task:

1. Asset đã bị xóa mềm nhưng truyện vẫn trỏ tới: worker bỏ qua, resolver trả null như cũ (Task 3, 4).
2. Nhiều truyện dùng chung một ảnh gốc (asset sao chép): dùng chung một file bản nhẹ, không lỗi khi tải lên lần hai (Task 3).
3. Bìa là link `https://` hoặc null: đi qua nguyên vẹn (Task 4).
4. Gọi đúng lúc sang khung 2 giờ: link mới vẫn sống gần đủ 4 giờ, không bao giờ dưới 2 giờ (Task 4).
5. Ảnh gốc xóa được nhưng xóa bản nhẹ lỗi: truyện chưa bị xóa hẳn, lượt sau thử lại (Task 5).

## File Structure

Đường dẫn dưới `src/Core/` rút gọn tên project: `Domain` = `StoryPlatform.Domain`, tương tự với `Application`, `Infrastructure`. `Unit` = `tests/StoryPlatform.UnitTests`, `Integration` = `tests/StoryPlatform.IntegrationTests`.

| Hành động | Đường dẫn | Task |
|---|---|---|
| Modify | `Domain/Entities/MediaAsset.cs` | 1 |
| Modify | `Infrastructure/Persistence/Configurations/MediaAssetConfiguration.cs` | 1 |
| Create | `Infrastructure/Migrations/<timestamp>_AddMediaAssetPreviewUrl.cs` và Designer; snapshot cập nhật theo | 1 |
| Create | `Application/Features/MediaStorage/MediaPreview.cs` | 1 |
| Create | `Unit/MediaPreviewTests.cs` | 1 |
| Create | `Infrastructure/Storage/WebpPreviewEncoder.cs` | 2 |
| Create | `Unit/WebpPreviewEncoderTests.cs` | 2 |
| Create | `Infrastructure/BackgroundServices/CoverPreviewWorker.cs` | 3 |
| Modify | `Infrastructure/DependencyInjection.cs` | 3 |
| Create | `Unit/BackgroundServices/CoverPreviewWorkerTests.cs` | 3 |
| Create | `Integration/Postgres/CoverPreviewPostgresTests.cs` | 3 |
| Modify | `Application/Features/Stories/Interfaces/IStoryCoverResolver.cs`, `Services/StoryCoverResolver.cs` | 4 |
| Modify | `Application/Features/ReadingSessions/Interfaces/IChildMediaUrlSigner.cs`, `Services/ChildMediaUrlSigner.cs` | 4 |
| Modify | `Application/Features/Moderation/ModerationFindingService.cs`, `Moderation/Services/ModerationQueueService.cs`, `ContentReports/Services/PublishedContentReviewService.cs` | 4 |
| Create | `Unit/StoryCoverResolverTests.cs` | 4 |
| Modify | 4 file test duyệt có mock resolver: `PublishedContentReviewServiceTests`, `CreatorPublicationServiceTests`, `ModerationQueueAuthorWorkTests`, `PublicStoryReviewServiceTests` | 4 |
| Modify | `Application/Features/CreatorAuthoring/Services/StoryTrashExpirationService.cs`, `Unit/Features/CreatorAuthoring/Wave3StoryTrashTests.cs` | 5 |
| Modify | `docs/API_FRONTEND_ACTOR_FLOWS.md` (mục `PUT /stories/{storyId}/cover`) | 6 |

---

### Task 1: Cột `PreviewUrl` và quy tắc khóa file

**Việc này làm gì (nói dễ hiểu):** Cho mỗi ảnh một chỗ để ghi "bản nhẹ của tôi nằm ở đâu". Kèm một quy tắc đặt tên, để nếu ảnh gốc bị thay thì bản nhẹ cũ tự bị bỏ qua.

**Cần thêm / còn thiếu:**
- Đã có: bảng `media_assets` với `Url`; tên file ảnh có GUID nên không bị ghi đè.
- Cần thêm: cột nullable, migration, hàm quy tắc.
- Còn thiếu / ngoài phạm vi: chưa có file nào được tạo (Task 3).

**Interfaces — Produces:**

```csharp
public static class MediaPreview   // StoryPlatform.Application.Features.MediaStorage
{
    public static string KeyFor(string url);                          // url + ".preview.webp"
    public static string? ValidKey(string? url, string? previewUrl);  // previewUrl nếu == KeyFor(url), ngược lại null
}
// MediaAsset: public string? PreviewUrl { get; set; }   — HasMaxLength(520)
```

- [ ] **Step 1:** Viết `MediaPreviewTests`: `KeyFor("1/a.png")` là `1/a.png.preview.webp`; `ValidKey` trả khóa khi khớp, trả null khi `PreviewUrl` null, khi `Url` null, và khi `Url` đã đổi sang ảnh khác.
- [ ] **Step 2:** Chạy `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~MediaPreviewTests"`, thấy fail.
- [ ] **Step 3:** Thêm `MediaPreview`, thuộc tính và cấu hình cột. Chạy lại, pass.
- [ ] **Step 4 (cần người dùng đồng ý):** Sinh migration bằng `dotnet ef migrations add AddMediaAssetPreviewUrl` với project Infrastructure và startup project Api. Mở file kiểm tra: `Up` chỉ có một `AddColumn` nullable trên `media_assets`, `Down` chỉ `DropColumn`; snapshot chỉ thêm thuộc tính này. Có thay đổi khác thì dừng và báo.

---

### Task 2: Đổi ảnh sang WebP

**Việc này làm gì (nói dễ hiểu):** Nhận một tấm ảnh và trả về bản nhẹ cùng kích thước. Nếu ảnh thuộc loại dễ bị sai khi nén thì trả lời "giữ ảnh gốc" thay vì cố nén.

**Cần thêm / còn thiếu:**
- Đã có: SkiaSharp và thư viện native Linux trong Infrastructure.
- Cần thêm: bộ đổi ảnh và test.
- Còn thiếu / ngoài phạm vi: thu nhỏ kích thước.

**Interfaces — Produces:**

```csharp
internal static class WebpPreviewEncoder
{
    public const int Quality = 85;
    public const int MaxPixels = 25_000_000;
    public static byte[]? TryEncode(byte[] image);   // null = giữ ảnh gốc
}
```

- [ ] **Step 1: Viết test.** Ảnh mẫu tạo bằng SkiaSharp trong test, nội dung nhiều chi tiết (nhiễu màu cố định theo seed) để PNG đủ lớn.

| Test | Khẳng định |
|---|---|
| `Large_png_becomes_smaller_webp_of_same_size` | Đầu file là WebP, cùng rộng × cao, nhỏ hơn 80% bản gốc |
| `Keeps_transparency` | Điểm trong suốt vẫn có alpha 0 |
| `Rotated_exif_image_is_kept` | JPEG có EXIF orientation 6 → null |
| `Too_many_pixels_is_kept` | PNG chỉ có header khai 6000×5000 → null, không giải mã |
| `Broken_file_is_kept` | Byte ngẫu nhiên và mảng rỗng → null, không ném |
| `Little_gain_is_kept` | Đưa chính bản WebP vừa tạo vào → null |

- [ ] **Step 2:** Chạy với filter `WebpPreviewEncoderTests`, thấy fail.
- [ ] **Step 3:** Viết bộ đổi ảnh. Dùng `SKCodec` đọc kích thước, `EncodedOrigin` và `FrameCount` trước; chỉ giải mã khi origin là `TopLeft`, `FrameCount <= 1` và số điểm ảnh không quá `MaxPixels`. Giải mã về sRGB. Giải phóng mọi đối tượng Skia. Trả null khi kết quả lớn hơn 80% bản gốc.
- [ ] **Step 4:** Chạy lại, pass.

---

### Task 3: Worker tạo bản nhẹ

**Việc này làm gì (nói dễ hiểu):** Một tác vụ nền cứ 2 phút lại tìm những ảnh bìa chưa có bản nhẹ rồi làm từng cái một. Truyện cũ và mới đều được xử lý, và server nhỏ không bị nghẽn.

**Cần thêm / còn thiếu:**
- Đã có: `StoryTrashExpirationWorker` làm mẫu; `IMediaStorage.ReadAsync/UploadAsync`; `StoryCover.TryParse`.
- Cần thêm: worker, tùy chọn, đăng ký DI.
- Còn thiếu / ngoài phạm vi: ảnh trong màn đọc.

**Interfaces — Consumes:** `MediaPreview`, `WebpPreviewEncoder.TryEncode`.
**Produces:** section cấu hình `MediaPreview` với `Enabled = true`, `IntervalSeconds = 120`, `BatchSize = 20`, `PauseSeconds = 2`; `public Task<int> RunOnceAsync(CancellationToken ct)` trả số bản nhẹ vừa tạo (public vì project Integration không thấy được thành viên internal).

- [ ] **Step 1: Viết unit test** trên SQLite trong bộ nhớ với `ApplicationDbContext`, kho ảnh giả ghi lại lượt đọc và tải lên, `PauseSeconds = 0`.

| Test | Khẳng định |
|---|---|
| `Creates_preview_for_cover_only` | Bìa có `PreviewUrl` đúng khóa, file tải lên có MIME `image/webp`; tranh không làm bìa không bị đọc |
| `Skips_unready_deleted_and_external` | Asset chưa Ready, đã xóa mềm, `Url` là `https://…` hoặc `/api/…` → không đọc |
| `Second_run_does_nothing` | Lượt hai không đọc, không tải lên |
| `Shared_original_uses_one_key` | Hai asset cùng `Url` → cùng `PreviewUrl`, không lỗi |
| `Bad_image_does_not_block_others_or_retry` | Ảnh hỏng đứng trước: ảnh sau vẫn xong; lượt hai không đọc lại ảnh hỏng |
| `Storage_error_is_retried` | Kho ném lỗi lượt đầu → lượt hai tạo được |
| `Changed_url_is_not_overwritten` | `Url` đổi trong lúc kho đang đọc → `PreviewUrl` vẫn null |
| `Batch_is_limited` | 25 bìa, lượt đầu tạo 20 |
| `Disabled_does_nothing` | `Enabled = false` → `ExecuteAsync` kết thúc ngay |

- [ ] **Step 2:** Chạy với filter `CoverPreviewWorkerTests`, thấy fail.
- [ ] **Step 3: Viết worker.** Dùng `ApplicationDbContext` trong scope riêng mỗi lượt.
  - Lấy `CoverImageUrl` khác nhau bắt đầu bằng `StoryCover.ScenePrefix`, chỉ chọn cột đó; tách mã thành `List<int>` (không dùng mảng trong truy vấn, xem `ArrayContainsInQueryTests`).
  - Lấy `Id, Url, PreviewUrl` của asset hợp lệ, lọc `ValidKey == null` và chưa nằm trong tập bỏ qua, sắp theo `Id` giảm dần để truyện mới được làm trước, lấy `BatchSize`.
  - `TryEncode` trả null → thêm mã vào tập bỏ qua trong RAM. Lỗi kho → ghi cảnh báo, để lượt sau.
  - Ghi bằng `ExecuteUpdateAsync` với điều kiện `Id` và `Url` cũ.
  - `OperationCanceledException` khi dừng server phải thoát ngay.
- [ ] **Step 4:** Đăng ký trong `DependencyInjection.cs` cạnh `StoryTrashExpirationWorker`. Chạy lại Step 2, pass.
- [ ] **Step 5: Test PostgreSQL** `CoverPreviewPostgresTests` với `[PostgresFact]` và `AuthoringGuidePostgresFixture`: database có đủ migration; `RunOnceAsync` ghi đúng `PreviewUrl`; các cột khác của asset không đổi.

---

### Task 4: API trả bản nhẹ, màn duyệt giữ ảnh gốc

**Việc này làm gì (nói dễ hiểu):** Khi hiện bìa cho phụ huynh, bé, Creator và khách, API đưa link bản nhẹ nếu có. Người kiểm duyệt luôn thấy ảnh gốc. Link bìa giữ nguyên trong 2 giờ để trình duyệt dùng lại ảnh đã tải.

**Cần thêm / còn thiếu:**
- Đã có: mọi bìa đi qua `IStoryCoverResolver`; phần `#crop` được nối sau link.
- Cần thêm: chọn bản nhẹ, hàm cho màn duyệt, hạn ký theo khung 2 giờ.
- Còn thiếu / ngoài phạm vi: kho Supabase không cho link cố định; ở đó link vẫn đổi mỗi lần ký, chức năng khác không ảnh hưởng.

**Interfaces — Produces:**

```csharp
// IStoryCoverResolver
Task<Func<string?, string?>> ResolveOriginalAsync(IEnumerable<string?> covers, CancellationToken cancellationToken = default);
// IChildMediaUrlSigner — có thân mặc định gọi SignAsync(paths, ct) để các signer giả trong test cũ không phải sửa
Task<Func<string?, string?>> SignForAsync(IEnumerable<string?> paths, TimeSpan expiry, CancellationToken cancellationToken = default);
// StoryCoverResolver: thêm tham số cuối TimeProvider? clock = null
```

- [ ] **Step 1: Viết `StoryCoverResolverTests`.**

| Test | Khẳng định |
|---|---|
| `Uses_preview_and_keeps_crop` | Link ký từ khóa bản nhẹ, đuôi `#crop=…` nguyên vẹn |
| `Falls_back_to_original` | `PreviewUrl` null hoặc không khớp `Url` → ảnh gốc |
| `Original_method_ignores_preview` | `ResolveOriginalAsync` → ảnh gốc |
| `Other_covers_pass_through` | `https://…` và null giữ nguyên; `scene:` trỏ tới asset đã xóa → null |
| `Link_is_stable_within_two_hours` | Dùng `S3MediaStorage` thật (constructor internal nhận `utcNow`, cùng đồng hồ với resolver) và khóa RSA sinh trong test: 10:00:05 và 11:59:50 cho cùng link; 12:00:05 cho link khác |
| `Link_lives_two_to_four_hours` | Tham số `Expires` tại 10:00:05 và 11:59:50 đều là 14:00:00; tại 12:00:05 là 16:00:00 |

- [ ] **Step 2:** Chạy với filter `StoryCoverResolverTests`, thấy fail.
- [ ] **Step 3:** Sửa resolver và signer. `ResolveAsync` ký với hạn `mốc 2 giờ kế tiếp + 2 giờ − hiện tại − 30 giây`. `ResolveOriginalAsync` giữ cách ký 2 giờ như hiện nay.
- [ ] **Step 4:** Đổi ba chỗ gọi trong `Moderation` và `ContentReports` sang `ResolveOriginalAsync`; sửa mock ở bốn file test duyệt.
- [ ] **Step 5:** Chạy filter `StoryCoverResolverTests|ChildMediaUrlSignerTests|Moderation|ContentReports|RoadmapTemplate`, pass. Kiểm tra bằng `git grep`: không còn `ResolveAsync` của resolver bìa trong hai thư mục duyệt.

---

### Task 5: Dọn bản nhẹ khi xóa truyện

**Việc này làm gì (nói dễ hiểu):** Khi hệ thống xóa hẳn ảnh của một truyện trong thùng rác, bản nhẹ cũng được xóa theo, không để lại file rác.

**Cần thêm / còn thiếu:**
- Đã có: `CollectExclusiveStoragePathsAsync` chỉ trả những file không bị nơi khác dùng.
- Cần thêm: khóa bản nhẹ đi kèm ảnh gốc được xóa.
- Còn thiếu / ngoài phạm vi: các luồng khác hiện cũng không xóa ảnh gốc cũ nên không đổi.

- [ ] **Step 1:** Thêm test vào `Wave3StoryTrashTests`: ảnh riêng có bản nhẹ → xóa cả hai; ảnh dùng chung → không xóa file nào; ảnh không có bản nhẹ → chỉ xóa ảnh gốc; xóa bản nhẹ lỗi → truyện chưa bị xóa hẳn, lượt sau thử lại.
- [ ] **Step 2:** Chạy với filter `Wave3StoryTrashTests`, thấy fail.
- [ ] **Step 3:** Sau khi đã loại file dùng chung, với mỗi ảnh gốc sắp xóa mà asset của truyện có `PreviewUrl` hợp lệ thì thêm khóa bản nhẹ vào danh sách.
- [ ] **Step 4:** Chạy lại, pass.

---

### Task 6: Kiểm chứng và tài liệu (Claude làm)

**Việc này làm gì (nói dễ hiểu):** Chạy toàn bộ test và đưa ảnh trước/sau cho người dùng tự xem trước khi merge.

**Cần thêm / còn thiếu:**
- Đã có: các bộ test; cách dựng PostgreSQL 18 tạm trong scratchpad.
- Cần thêm: trang so sánh ảnh, cập nhật tài liệu API.
- Còn thiếu / ngoài phạm vi: đo production chỉ làm được sau khi deploy.

- [ ] **Step 1:** Cập nhật mục "Khi đọc" của `PUT /stories/{storyId}/cover`: bìa có thể là WebP, link sống 2–4 giờ và đổi theo khung 2 giờ, client không được lưu lại; màn duyệt nhận ảnh gốc.
- [ ] **Step 2:** `dotnet build StoryPlatform.sln`: 0 lỗi, 0 cảnh báo.
- [ ] **Step 3:** Chạy song song bốn bộ test với `--no-build`. Bộ integration chạy với PostgreSQL tạm; xong thì tắt server và xóa dữ liệu tạm.
- [ ] **Step 4:** Trang so sánh ít nhất 6 bìa bằng đúng `WebpPreviewEncoder`, ở cỡ thẻ và cỡ thật. Lưu ngoài repo, gửi người dùng duyệt.
- [ ] **Step 5:** `git status`, `git diff`: chỉ có file trong bảng File Structure, spec và plan. Đối chiếu với mục 5 của spec.
- [ ] **Step 6 (sau khi deploy, khi người dùng yêu cầu):** đo lại dung lượng bìa của `community/showcase` và CPU của server trong lúc worker xử lý ảnh cũ.
