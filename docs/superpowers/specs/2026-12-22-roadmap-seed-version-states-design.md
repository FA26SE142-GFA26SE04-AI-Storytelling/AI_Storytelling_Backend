# Seed: thêm trạng thái phiên bản cho 6 truyện mẫu lộ trình

Ngày: 22/12/2026. Phát hiện khi chạy local ca "Gửi duyệt khi hết lượt" (Task 9, giao diện Creator) trong `docs/api/credit-token-impact-api-test-guide.html`.

## 1. Lý do

Trên DB vừa áp migration và chạy `Database/Seed-Database.ps1`:

- Đăng nhập `creator_demo` rồi gọi `GET /api/v1/creator/stories?pageIndex=1&pageSize=100` thì nhận **500**.
- Log ghi `System.InvalidCastException: Column 'StoryVersionId' is null` tại `ManualAuthoringService.MapDraftsAsync` (truy vấn `StoryVersion`, dòng ~430).
- Trang "Truyện của tôi" của Creator nuốt lỗi này và báo sai là "Bạn chưa tạo truyện nào".

**Nguyên nhân:**
- `StoryVersion` có 3 owned type nằm ở bảng riêng: `AuthoringMetadata` → `story_version_authoring_metadata`, `Moderation` → `story_version_moderation_states`, `MediaState` → `story_version_media_states`. Mỗi bảng có khoá chính là `StoryVersionId`, và EF luôn join cả 3 bảng khi đọc `StoryVersion`.
- Mọi phiên bản trong seed đều có đủ một dòng ở cả 3 bảng ("one row per seeded content version"), **trừ 6 phiên bản 2000–2005**.
- 6 phiên bản này được thêm bằng `INSERT … SELECT … FROM (VALUES (2000, 902), …) AS fixture(id, source_id)` trong `Database/Seed/13_story_versions.sql` (commit 6a4277b8, "chore(seed): add sample roadmap…"). Đó là 6 truyện Creator công khai "mẫu lộ trình 9A–10C" của `creator_demo` (id truyện = id phiên bản = 2000–2005).
- Khi EF đọc một phiên bản thiếu dòng owned, cột `StoryVersionId` của bảng owned bị null và gây lỗi cast.
- `SeedDataAlignmentTests.VersionRows` không bắt được lỗi này, vì nó chỉ đọc các insert dạng `VALUES`. Các insert dẫn xuất (`INSERT … SELECT`) bị bỏ qua.

Đã kiểm trên DB thử: chỉ 6 phiên bản này thiếu dòng. Sau khi thêm dòng cho chúng, `GET /creator/stories` trả 200 và trang hiện đủ 11 truyện công khai cùng các truyện khác.

**Ảnh hưởng:**
- Mọi môi trường dùng seed (local, demo, test thủ công) đều hỏng trang "Truyện của tôi" của `creator_demo`.
- Mọi API đọc phiên bản của 6 truyện này cũng có thể lỗi: chi tiết truyện, lộ trình, bản sao lộ trình cho phụ huynh.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Mỗi phiên bản 2000–2005 có đúng một dòng ở mỗi bảng `story_version_authoring_metadata`, `story_version_moderation_states`, `story_version_media_states`.
- Có test seed bắt được việc thiếu dòng owned cho cả các phiên bản thêm bằng insert dẫn xuất.

**Không làm**
- Không sửa code ứng dụng (`ManualAuthoringService`, cấu hình EF), không thêm migration.
- Không sửa dữ liệu truyện, phiên bản hay cảnh của 2000–2005, ngoài 3 bảng owned.
- Không đổi cách trang "Truyện của tôi" xử lý lỗi API. Việc giao diện báo "Bạn chưa tạo truyện nào" khi API lỗi là vấn đề riêng của Frontend, không thuộc spec này.

**Phản mục tiêu**
- Không được làm 6 truyện này đổi trạng thái công khai, kiểm duyệt hay media so với hiện nay. Không giả lập media có trả phí: theo comment trong `11_stories.sql`, "no paid media is fabricated".
- Seed phải chạy lại được nhiều lần (giữ `ON CONFLICT ("StoryVersionId") DO NOTHING`).

## 3. Phương án đã chọn

Thêm dòng `VALUES` tường minh cho 2000–2005 vào 3 file seed owned, đặt trong một khối `INSERT` riêng có comment, giống cách các file này đã thêm khối cho phiên bản 903. Giá trị giống phiên bản nguồn 902/903 (cùng là bản sao bộ nghe):

- `50_story_version_authoring_metadata.sql`: `(id, id, NULL, NULL, '', '', NULL, NULL, NULL)`. Ở đây `StoryId` = id của truyện, cũng là 2000–2005.
- `51_story_version_moderation_states.sql`: `(id, NULL, NULL, false, NULL, NULL, 'None', NULL, NULL, NULL, NULL)`.
- `52_story_version_media_states.sql`: `(id, 0, NULL, NULL, NULL)`.

Comment khối: "Truyện mẫu lộ trình 2000–2005 (bản sao của 902/903 trong 13_story_versions.sql): mỗi phiên bản cần một dòng trạng thái."

**Vì sao chọn `ReviewStatus = 'None'`, không phải `'Approved'`:**
- Phiên bản nguồn 902/903 dùng `'None'`.
- Trên DB thử, với `'None'`, các truyện này vẫn hiện "Đã công khai", vì trạng thái công khai lấy từ `stories.IsPublished` và `PublishedAt`.
- Không có yêu cầu nào đòi đổi trạng thái kiểm duyệt của dữ liệu mẫu.

**Phương án đã loại**
- *Viết `INSERT … SELECT` chép từ 902/903:* bộ đọc `SeedDataAlignmentTests` không kiểm được insert dẫn xuất, nên test hiện có vẫn mù.
- *Tạo dòng owned trong code khi thiếu:* che lỗi dữ liệu và ngoài phạm vi.

## 4. Quy tắc

1. Mỗi `story_versions."Id"` trong seed, kể cả id thêm bằng insert dẫn xuất, có đúng một dòng ở mỗi bảng trong 3 bảng owned.
2. `story_version_authoring_metadata."StoryId"` bằng `story_versions."StoryId"` của phiên bản đó.

## 5. File cần sửa

- `Database/Seed/50_story_version_authoring_metadata.sql`
- `Database/Seed/51_story_version_moderation_states.sql`
- `Database/Seed/52_story_version_media_states.sql`
- `tests/StoryPlatform.UnitTests/SeedDataAlignmentTests.cs`: thêm test (mục 7). Không sửa test cũ.

## 6. Trường hợp biên

| Trường hợp | Kỳ vọng |
|---|---|
| Chạy seed trên DB mới | `GET /api/v1/creator/stories` của `creator_demo` trả 200; danh sách gồm 2000–2005 |
| Chạy seed lần hai | Không lỗi trùng khoá (nhờ `ON CONFLICT DO NOTHING`) |
| Sau này thêm phiên bản mới bằng insert dẫn xuất mà quên dòng owned | Test mới fail và chỉ ra id thiếu |

## 7. Test cần viết (viết trước, chạy thấy fail rồi mới sửa)

Trong `tests/StoryPlatform.UnitTests/SeedDataAlignmentTests.cs`, thêm test `SeedDerivedStoryVersions_HaveOwnedStateRows`:
- Đọc `Database/Seed/13_story_versions.sql` (cùng cách test hiện có tìm thư mục seed). Lấy mọi id trong các khối `FROM (VALUES (…), …) AS fixture(id, …)` thuộc lệnh `INSERT INTO story_versions`; hiện là 2000–2005. Bắt buộc phải tìm thấy ít nhất 1 id, để test không pass rỗng khi định dạng file đổi.
- Với mỗi id và mỗi bảng trong `story_version_authoring_metadata`, `story_version_moderation_states`, `story_version_media_states`: phải có đúng một dòng có `StoryVersionId` = id. Dùng `Rows(inserts, table)` sẵn có, vì các dòng mới viết dạng `VALUES`.
- Thông báo khi fail phải nêu id và bảng bị thiếu.
- **Trước khi sửa seed, test phải fail** với 2000–2005.

**Lệnh chạy**
- `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~SeedDataAlignmentTests"`: cả test cũ và test mới đều pass.
- `dotnet build StoryPlatform.slnx`.

**Kiểm chứng thủ công (Claude làm khi review)**
- DB PostgreSQL tạm → áp migration (chạy Core API) → `Database/Seed-Database.ps1`.
- Đăng nhập `creator_demo`, `GET /api/v1/creator/stories?pageIndex=1&pageSize=100` → 200.
- Trang "Truyện của tôi" hiện các truyện mẫu lộ trình.
- Chạy seed lần hai → không lỗi.

## 8. Tài liệu cần cập nhật (Claude làm sau khi review)

`docs/api/credit-token-impact-api-test-guide.html`, Task 9:
- đổi dòng "LỖI seed: Truyện của tôi của creator_demo" thành ghi chú đã sửa;
- bỏ câu "đã vá tạm trên DB thử" ở ca gửi duyệt.

## 9. Ràng buộc

- Chỉ sửa file trong mục 5. Không commit, không push.
- Không đọc hoặc in `appsettings.*.json`, `.env` hay chuỗi kết nối.
- Giữ định dạng file seed: thụt lề 4 dấu cách, dấu phẩy cuối dòng, `ON CONFLICT ("StoryVersionId") DO NOTHING;` cuối mỗi khối.
