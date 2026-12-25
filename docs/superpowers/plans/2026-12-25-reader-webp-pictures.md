# Tranh nhẹ cho màn đọc của bé — Kế hoạch triển khai

> **Thực thi:** theo `D:\University\Term9\SEP490\CLAUDE.md`, Codex code từng Task, Claude review và tự chạy test. Codex hết hạn mức đến 23:09 ngày 06/01/2027; Claude chỉ code thay khi người dùng cho phép riêng cho plan này.

**Goal:** Tranh trong màn đọc của bé dùng bản WebP nhẹ, gồm cả truyện gia đình; người duyệt vẫn thấy ảnh gốc.

**Architecture:** `CoverPreviewWorker` tạo bản nhẹ cho mọi tranh đang dùng, không chỉ ảnh bìa. Các service đọc đổi đường dẫn gốc sang bản nhẹ ngay lúc ký link, không đụng tới entity. Route ảnh truyện gia đình đọc bản nhẹ từ kho và quay về ảnh gốc khi lỗi.

**Tech Stack:** .NET 10, EF Core 8 (Npgsql), SkiaSharp 3.119.4, xUnit, Moq. Không thêm package.

**Spec:** `docs/superpowers/specs/2026-12-25-reader-webp-pictures-design.md`. Đọc spec trước khi code.

## Global Constraints

- Không migration, không đổi DTO, route, schema, CDK, Frontend, tên worker hay section cấu hình `MediaPreview`.
- **Không gán đường dẫn bản nhẹ vào `MediaAsset.Url`.**
- Route ảnh truyện gia đình giữ hai lần `AuthorizeAssetAsync` (trước và sau khi đọc file) và `no-store`.
- Moderator, báo cáo nội dung, xem trước gói media, trình chọn bìa và các bước AI đọc ảnh vẫn dùng ảnh gốc.
- Chỉ đổi kỳ vọng của hai test nêu ở Task 1. Test cũ khác bị hỏng thì dừng và báo.
- Log chỉ ghi mã asset và loại lỗi; không ghi link ký hay mã của bé.
- Không commit, push khi người dùng chưa yêu cầu. Không đọc hay in `appsettings.*.json`, `.env`, connection string.

## Review Focus

1. Bản sao trong gói gia đình có cùng `Url` nhưng chưa có `PreviewUrl`: vẫn dùng bản nhẹ nếu asset khác trong cùng lượt đọc đã có (Task 2).
2. Nội dung truyện gia đình có `Url` dạng `/api/…`: hàm tra không được đổi (Task 2).
3. File bản nhẹ bị mất: bé vẫn nhận ảnh gốc ở truyện gia đình (Task 3).
4. Yêu cầu bị hủy khi đang đọc bản nhẹ: không đọc tiếp ảnh gốc (Task 3).
5. Ảnh lỗi nhiều lần không chặn các tranh còn lại khi số ảnh vượt một lượt (Task 1, test `Missing_files_do_not_starve_other_covers` sẵn có phải vẫn pass).

## File Structure

`Application` = `src/Core/StoryPlatform.Application/Features`, `Unit` = `tests/StoryPlatform.UnitTests`, `Integration` = `tests/StoryPlatform.IntegrationTests`.

| Hành động | Đường dẫn | Task |
|---|---|---|
| Modify | `src/Core/StoryPlatform.Infrastructure/BackgroundServices/CoverPreviewWorker.cs` | 1 |
| Modify | `Unit/BackgroundServices/CoverPreviewWorkerTests.cs`, `Integration/Postgres/CoverPreviewPostgresTests.cs` | 1 |
| Modify | `Application/MediaStorage/MediaPreview.cs`, `Unit/MediaPreviewTests.cs` | 2 |
| Modify | `Application/ReadingSessions/Services/ChildMediaUrlSigner.cs`, `ChildReadingService.cs`, `ChildListeningService.cs`, `ParentStoryReflectionService.cs`, `ParentStorySummaryService.cs` | 2 |
| Modify | `Application/Stories/Services/StoryCoverResolver.cs` | 2 |
| Modify | `Unit/Features/ReadingSessions/`: `ChildMediaUrlSignerTests.cs`, `ChildReadingServiceTests.cs`, `ChildListeningServiceTests.cs`, `ParentStoryReflectionServiceTests.cs`, `ParentStorySummaryServiceTests.cs` | 2 |
| Modify | `src/Core/StoryPlatform.Api/Controllers/ChildPackageAssetsController.cs`, `Unit/ParentStoryPackageTests.Boundary.cs` | 3 |
| Modify | `docs/API_FRONTEND_ACTOR_FLOWS.md` | 4 |

Không tạo file source hay test mới.

---

### Task 1: Worker tạo bản nhẹ cho mọi tranh đang dùng

**Việc này làm gì (nói dễ hiểu):** Tác vụ nền hiện chỉ nén ảnh bìa. Sau bước này nó nén cả tranh trong truyện và tranh câu hỏi, vẫn từng ảnh một và ưu tiên ảnh bìa.

**Cần thêm / còn thiếu:**
- Đã có: worker, bộ đổi ảnh, cách ghi `PreviewUrl`, đẩy ảnh lỗi xuống cuối.
- Cần thêm: chọn thêm `Illustration` và `ListeningImage` đang dùng; lọc ảnh đã xong ngay trong SQL.
- Còn thiếu / ngoài phạm vi: âm thanh (spec riêng).

**Interfaces — Produces:** chữ ký `RunOnceAsync(CancellationToken)` không đổi.

- [ ] **Step 1: Sửa hai test cũ theo quy tắc mới.**
  - `Creates_preview_for_cover_only` → `Creates_previews_for_covers_and_pictures_in_use`: bìa, tranh cảnh `IsCurrent` và `ListeningImage` `IsCurrent` đều có bản nhẹ, bìa được đọc trước.
  - `Skips_unready_deleted_and_external`: thay dòng asset 5 bằng tranh không `IsCurrent` và không làm bìa. Thêm một asset `VocabularyAudio`. Vẫn không có lượt đọc nào.
- [ ] **Step 2: Thêm test.**

| Test | Khẳng định |
|---|---|
| `Cover_that_is_no_longer_current_still_gets_a_preview` | Asset `IsCurrent = false` nhưng là bìa → có bản nhẹ |
| `Covers_come_before_other_pictures` | `BatchSize = 1`, bìa có `Id` nhỏ hơn tranh khác → lượt đầu đọc bìa |
| `Outdated_preview_is_made_again` | `PreviewUrl` không khớp `Url` → làm lại, khóa mới đúng `KeyFor(Url)` |

- [ ] **Step 3:** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CoverPreviewWorkerTests"`, thấy các test mới fail.
- [ ] **Step 4: Sửa `FindPendingAsync`.** Lấy mã bìa như cũ thành `List<int> coverIds`. Truy vấn asset: `Ready`, `Url != null`, (`PreviewUrl == null` hoặc `PreviewUrl != Url + ".preview.webp"`), và một trong hai: `coverIds.Contains(Id)` với `Illustration`, hoặc `IsCurrent` với `Illustration`/`ListeningImage`. Hậu tố đưa thành hằng `MediaPreview.Suffix` để SQL và `KeyFor` dùng chung. Không thoát sớm khi không có bìa. Sắp xếp: số lần lỗi, bìa trước, `Id` giảm dần. Cập nhật mô tả của lớp.
- [ ] **Step 5:** Chạy lại Step 3, pass.
- [ ] **Step 6:** Mở rộng `CoverPreviewPostgresTests`: thêm một tranh cảnh không làm bìa; chạy hai lượt, cả hai asset có `PreviewUrl` đúng, lượt hai trả 0.

---

### Task 2: Nội dung đọc trả link bản nhẹ

**Việc này làm gì (nói dễ hiểu):** Khi bé mở truyện, API đưa link tranh nhẹ nếu đã có, chưa có thì đưa tranh gốc. Tranh phụ huynh xem lại sau khi bé đọc cũng vậy.

**Cần thêm / còn thiếu:**
- Đã có: mọi link của nội dung đọc được ký ở một chỗ, `ChildMediaUrlSigning.SignAsync(content, …)`; danh sách asset đã nạp sẵn.
- Cần thêm: hàm tra đường dẫn hiển thị và áp nó lúc ký.
- Còn thiếu / ngoài phạm vi: tranh truyện gia đình đi qua route riêng (Task 3).

**Interfaces — Produces:**

```csharp
// MediaPreview
public const string Suffix = ".preview.webp";
public static string? DisplayPath(MediaAsset asset);                                  // ValidKey(...) ?? asset.Url
public static Func<string?, string?> DisplayPaths(IEnumerable<MediaAsset> assets);    // đường dẫn lạ hoặc null trả nguyên
// ChildMediaUrlSigning
public static Task SignAsync(this IChildMediaUrlSigner? signer, ReadingContentDto content, CancellationToken ct,
    Func<string?, string?>? displayPath = null);
```

- [ ] **Step 1: Viết test.**

| File | Test | Khẳng định |
|---|---|---|
| `MediaPreviewTests` | `Display_paths_use_valid_previews_only` | Hợp lệ → bản nhẹ; không khớp → gốc; `/api/…`, null, đường dẫn lạ → nguyên vẹn; hai asset cùng `Url`, một có bản nhẹ → bản nhẹ |
| `ChildMediaUrlSignerTests` | `Content_pictures_use_previews` | `IllustrationUrl`, `Illustrations`, tranh của lựa chọn và `SearchImageUrl` là link ký của bản nhẹ; âm thanh giữ đường dẫn cũ |
| `ChildReadingServiceTests` | `Content_uses_previews_and_leaves_assets_untouched` | Link trỏ tới bản nhẹ; `Url` của asset trong kho dữ liệu giả không đổi |
| `ChildListeningServiceTests` | `Reveal_uses_the_preview` | Cùng dữ liệu với test dòng 327, thêm `PreviewUrl` hợp lệ → `RevealImageUrl` là bản nhẹ |
| `ParentStoryReflectionServiceTests`, `ParentStorySummaryServiceTests` | `Picture_uses_the_preview` | Ảnh cảnh yêu thích, ảnh của câu hỏi (nhánh có `MediaAssetId` và nhánh dữ liệu cũ) là bản nhẹ |

- [ ] **Step 2:** Chạy filter `MediaPreviewTests|ReadingSessions`, thấy test mới fail.
- [ ] **Step 3: Sửa code.**
  - `SignAsync(content, …)`: ký các đường dẫn đã qua `displayPath`, và tra kết quả bằng `displayPath(path)`. Tham số null giữ hành vi cũ.
  - `ChildReadingService.GetContentAsync`: truyền `MediaPreview.DisplayPaths(assets)`.
  - `ChildListeningService.RevealStatement`, `ParentStoryReflectionService`, hai chỗ `asset.Url!` trong `ParentStorySummaryService.LoadPicturesAsync`: dùng `DisplayPath`.
  - `StoryCoverResolver.ResolveAsync`: dùng `DisplayPath`; `ResolveOriginalAsync` giữ `Url`.
- [ ] **Step 4:** Chạy lại Step 2 cùng `StoryCoverResolverTests`, pass.

---

### Task 3: Ảnh truyện gia đình

**Việc này làm gì (nói dễ hiểu):** Tranh truyện gia đình đi qua server nhỏ của mình. Gửi bản nhẹ giúp bé chờ ít hơn và server đỡ tải. Kiểm quyền giữ nguyên như cũ.

**Cần thêm / còn thiếu:**
- Đã có: kiểm quyền trước và sau khi đọc file, có test cho cả hai.
- Cần thêm: đọc bản nhẹ trước, quay về ảnh gốc khi lỗi.
- Còn thiếu / ngoài phạm vi: phần phụ huynh xem trước vẫn dùng ảnh gốc.

- [ ] **Step 1: Thêm test vào `ParentStoryPackageTests.Boundary.cs`**, dùng `DeliveredAssets`, `AssetStorage`, `AssetController` sẵn có.

| Test | Khẳng định |
|---|---|
| `Asset_download_prefers_the_preview` | Đọc đúng khóa bản nhẹ một lần, trả `image/webp` |
| `Asset_download_falls_back_to_the_original` | Đọc bản nhẹ ném `IOException` → trả ảnh gốc `image/png` |
| `Cancelled_download_does_not_read_the_original` | Token đã hủy và lượt đọc đầu ném `OperationCanceledException` → ném tiếp, không đọc lần hai |
| `Preview_download_is_refused_when_access_is_revoked_while_reading` | Thu hồi quyền trong lúc đọc bản nhẹ → không trả file |
| `Parent_preview_keeps_the_original` | `ParentPackageAssetsController` đọc `Url` gốc dù có `PreviewUrl` |

- [ ] **Step 2:** Chạy filter `ParentStoryPackageTests`, thấy test mới fail.
- [ ] **Step 3:** Sửa `ChildPackageAssetsController`: thêm tham số cuối `ILogger<ChildPackageAssetsController>? logger = null`; đọc `MediaPreview.ValidKey` nếu có, bắt mọi lỗi khi `ct` chưa bị hủy, ghi cảnh báo rồi đọc `Url`. Giữ lần `AuthorizeAssetAsync` thứ hai ngay trước `File(...)`.
- [ ] **Step 4:** Chạy lại, pass. Các test tải file cũ của route này phải pass mà không sửa.

---

### Task 4: Kiểm chứng và tài liệu (Claude làm)

**Việc này làm gì (nói dễ hiểu):** Chạy toàn bộ test, kiểm lại các màn duyệt vẫn dùng ảnh gốc, và gửi trang so sánh tranh cho người dùng xem trước khi merge.

**Cần thêm / còn thiếu:**
- Đã có: cách chạy với PostgreSQL tạm; công cụ làm trang so sánh ở scratchpad.
- Cần thêm: ghi chú tài liệu; so sánh tranh tương tác và tranh tìm vật.
- Còn thiếu / ngoài phạm vi: đo production chỉ làm được sau khi deploy.

- [ ] **Step 1:** Cập nhật `API_FRONTEND_ACTOR_FLOWS.md` ở API nội dung đọc và API ảnh truyện gia đình: tranh có thể là WebP cùng kích thước với ảnh gốc; màn duyệt và xem trước gói media nhận ảnh gốc.
- [ ] **Step 2:** `dotnet build StoryPlatform.sln`: 0 lỗi, không có cảnh báo mới (hiện có một cảnh báo sẵn ở `ChildStorytellingService.GroundedFacts.cs`).
- [ ] **Step 3:** Chạy song song bốn bộ test với `--no-build`, bộ integration dùng PostgreSQL tạm; xong thì tắt server và xóa dữ liệu tạm.
- [ ] **Step 4:** `git grep` `DisplayPath` và `PreviewUrl`: không xuất hiện trong `Moderation`, `ContentReports`, `MediaGeneration`, `ParentPackageAssetsController`; không có chỗ nào gán bản nhẹ vào `Url`.
- [ ] **Step 5:** Trang so sánh ít nhất 8 tranh (tranh cảnh, tranh tương tác, tranh tìm vật) ở cỡ thật, lưu ngoài repo, gửi người dùng duyệt.
- [ ] **Step 6:** `git status`, `git diff`: chỉ có file trong bảng File Structure, spec và plan.
- [ ] **Step 7 (sau khi deploy, khi người dùng yêu cầu):** theo dõi CPU, log cảnh báo và số bản nhẹ trong khoảng 3 giờ xử lý ảnh cũ; đo tranh của một truyện.
