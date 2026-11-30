# 2B — Đăng ký lộ trình của bé — Thiết kế

Ngày: 2026-11-29. Nguồn nghiệp vụ: `Plan_lo_trinh_To_Ke_Chuyen.docx` mục 5.2–5.3 và mục 8 (ChildRoadmap), kèm các điều chỉnh đã chốt với user. Phụ thuộc 2A (`docs/superpowers/specs/2026-11-29-roadmap-skill-templates-design.md`). Chấm điểm và báo cáo là spec 3.

## 1. Mục tiêu

Hiện bé chỉ có **một dòng thời gian** `ChildRoadmapItem`. Chép bộ mẫu chỉ ghi `SourceReadingRoadmapId` để truy vết, nên không có chỗ nào lưu trạng thái và tiến độ của *một lộ trình*.

Sau thay đổi: mỗi lần phụ huynh chép một bộ mẫu cho bé tạo ra một **đăng ký** (`ChildRoadmapEnrollment`) với trạng thái `NotStarted → InProgress → Completed` hoặc `Cancelled`. Mỗi truyện chép từ bộ mẫu thuộc về một đăng ký, kèm giai đoạn và tương tác trọng tâm của bộ. Phụ huynh xem tiến độ từng lộ trình và hủy được. Dòng thời gian, luật chặng và API đọc lộ trình của bé giữ nguyên.

## 2. Quyết định đã chốt

| Câu hỏi | Chọn |
|---|---|
| Một bé học nhiều lộ trình cùng lúc? | Có (giai đoạn 4 cần) |
| Trùng đăng ký cùng bộ | Mỗi bé chỉ một đăng ký đang mở (`NotStarted` / `InProgress`) cho mỗi bộ; đã xong hoặc đã hủy thì đăng ký lại được |
| Phiên bản mẫu | `ReadingRoadmapId` đủ: sửa bộ công khai tạo bản nhân bản có Id mới, bé giữ bộ đã đăng ký |
| Hoàn thành | Hết truyện sống và có ít nhất một truyện `Completed`; không đòi điểm tối thiểu, bỏ qua / gỡ không bị coi là yếu |
| Tạo đăng ký | Dùng lại `POST /RoadmapLibrary/{id}/copy`, không thêm API đăng ký |
| Truyện đã có sẵn trong lộ trình của bé | Bị bỏ qua khi chép, nên không thuộc đăng ký mới (hạn chế chấp nhận cho MVP) |

## 3. Dữ liệu (một migration EF, PostgreSQL)

### 3.1 Bảng mới `child_roadmap_enrollments` (entity `ChildRoadmapEnrollment`)
`Id`, `ChildProfileId` (FK), `ReadingRoadmapId` (FK), `Status` (chuỗi, mặc định `NotStarted`), `EnrolledByUserId` (FK), `EnrolledAt`, `StartedAt?`, `CompletedAt?`, `CancelledAt?`, `CancelledByUserId?` (FK, null khi hệ thống tự hủy), `CreatedAt`, `UpdatedAt`, `IsDeleted`.
- Enum `ChildRoadmapEnrollmentStatus { NotStarted = 1, InProgress = 2, Completed = 3, Cancelled = 4 }`.
- Mọi FK `Restrict`. Query filter `!IsDeleted`.
- Unique index `(ChildProfileId, ReadingRoadmapId)` có filter `"Status" IN ('NotStarted','InProgress') AND NOT "IsDeleted"`. Index `(ChildProfileId, Status)`.

### 3.2 `child_roadmap_items` thêm 3 cột tùy chọn
`EnrollmentId` (FK `Restrict`, index), `Phase` (`RoadmapPhase`, chuỗi), `FocusInteractionType` (`ListeningInteractionType`, chuỗi). Truyện thêm tay, điều ước hay bộ cũ để NULL.

### 3.3 Backfill trong migration
Với mỗi cặp (`ChildProfileId`, `SourceReadingRoadmapId` khác NULL) trong `child_roadmap_items`, tạo một đăng ký và gán `EnrollmentId` cho các dòng đó:
- `EnrolledByUserId` = `AddedByUserId` của dòng sớm nhất; `EnrolledAt` = `MIN(CreatedAt)`; `StartedAt` = `MIN(OpenedAt)`.
- Trạng thái: còn dòng `Open` hoặc `Completed` và còn dòng `Open` / `Waiting` → `InProgress`; chỉ còn `Waiting` → `NotStarted`; hết dòng sống và có `Completed` → `Completed` (`CompletedAt` = `MAX(CompletedAt)`); còn lại → `Cancelled` (`CancelledAt` = `MAX(COALESCE(RemovedAt, SkippedAt))`).
- `Down` bỏ cột và bảng. Phase / Focus của dòng cũ để NULL.

## 4. Tính lại trạng thái (`ChildRoadmapEnrollments.RecomputeAsync`)

Lớp tĩnh `ChildRoadmapEnrollments` (`Features/ChildRoadmaps/Services`), `Task RecomputeAsync(IUnitOfWork, int childProfileId, CancellationToken)`:
1. Lấy các đăng ký `NotStarted` / `InProgress` của bé; không có thì dừng.
2. Với mỗi đăng ký, xét các dòng có `EnrollmentId` đó:
   - có dòng `Open` → `InProgress`;
   - không `Open`, còn `Waiting` → `InProgress` nếu đã có `StartedAt` hoặc đã có dòng `Completed`, ngược lại `NotStarted`;
   - hết `Open` / `Waiting` → `Completed` nếu có dòng `Completed`, ngược lại `Cancelled` (hệ thống tự hủy, `CancelledByUserId` null).
3. `StartedAt` ghi lần đầu khi trạng thái thành `InProgress`; `CompletedAt` / `CancelledAt` ghi khi chuyển sang trạng thái đó. Lưu bằng `SaveChangesAsync` chỉ khi có thay đổi.

Gọi (đều đang trong giao dịch có khóa theo bé `-childProfileId`):
- cuối `ChildRoadmapAdvancer.AdvanceAsync` (mọi lối ra sau khi đã xử lý bé hợp lệ);
- `ChildRoadmapProgressRecorder` sau khi lưu truyện hoàn thành;
- `ChildRoadmapService.RemoveAsync` và `ClearAsync` sau khi lưu;
- `ChildRoadmapArchiveHandler` cho từng bé bị ảnh hưởng, sau khi lưu.

## 5. Tạo đăng ký khi chép bộ

`RoadmapLibraryService.CopyForChildAsync`:
- `PlanForChildAsync` thêm kiểm: bé đã có đăng ký đang mở cho bộ này → `SkippedChild(childId, "already_enrolled")`, thông báo `"Bé đang học lộ trình này rồi."` (áp dụng cả xem trước).
- Trong giao dịch, trước khi chèn: tạo `ChildRoadmapEnrollment` (`NotStarted`, `EnrolledByUserId` = người gọi, `EnrolledAt` = bây giờ) và lưu để có Id.
- `NewRoadmapStep` thêm `RoadmapPhase? Phase`, `ListeningInteractionType? Focus`; `InsertRequest` thêm `int? EnrollmentId`. `ChildRoadmapInserter` gán `EnrollmentId`, `Phase`, `FocusInteractionType` cho dòng mới. Giá trị lấy từ `ReadingRoadmapItem` cùng `StoryId` của bộ.
- Sau `AdvanceAsync` (đã tự tính lại trạng thái), nếu không dòng nào được tạo thì đánh dấu đăng ký `Cancelled` (hệ thống) và trả `Skipped`.
- `RoadmapChildPlanDto` thêm `int? EnrollmentId` (có khi `Outcome = "Copied"`).
- Audit `ChildRoadmapTemplateCopied` thêm `enrollmentId`.

## 6. API cho phụ huynh (chủ hồ sơ), controller `ChildRoadmapController`

| API | Việc |
|---|---|
| `GET /api/v1/ChildRoadmap/{childProfileId}/enrollments?status=` | Danh sách đăng ký của bé, mới nhất trước; `status` tùy chọn (tên enum, không phân biệt hoa thường; sai → 400 `"Trạng thái không hợp lệ."`) |
| `GET /api/v1/ChildRoadmap/{childProfileId}/enrollments/{enrollmentId}` | Chi tiết một đăng ký kèm danh sách truyện |
| `POST /api/v1/ChildRoadmap/{childProfileId}/enrollments/{enrollmentId}/cancel` | Hủy đăng ký đang mở |

Quyền: `Parent.ChildProfileManage` ở controller; service gọi `_guard.EnsureOwnerAsync`. Đăng ký không thuộc bé trong URL → 404 `"Đăng ký lộ trình"`.

### 6.1 DTO
`ChildRoadmapEnrollmentDto`: `Id`, `ChildProfileId`, `RoadmapId`, `RoadmapName`, `TargetAge?`, `Domain?` (`{code, name}`), `Skills[]`, `OutcomeGoal?`, `Status`, `EnrolledAt`, `StartedAt?`, `CompletedAt?`, `CancelledAt?`, `TotalCount`, `CompletedCount`, `SkippedCount`, `RemovedCount`.
- `TotalCount` = số dòng của đăng ký **không** ở trạng thái `Skipped` / `Removed`; `CompletedCount` = số dòng `Completed`. Tiến độ chỉ đếm truyện, tách khỏi kỹ năng.
`ChildRoadmapEnrollmentDetailDto : ChildRoadmapEnrollmentDto` thêm `Stories[]`: `ItemId`, `StoryId`, `Title?`, `Status`, `Position`, `Phase?`, `FocusInteractionType?`, `OpenedAt?`, `CompletedAt?`.

### 6.2 Hủy
1. Quyền chủ hồ sơ; đăng ký thuộc bé; nếu không `NotStarted` / `InProgress` → 409 `"Lộ trình này đã hoàn thành hoặc đã hủy nên không hủy được nữa."`
2. Trong giao dịch có khóa `-childProfileId`: các dòng `Open` / `Waiting` của đăng ký → `Removed` (`RemovedAt`, `RemovedByUserId` = người gọi); dòng đã `Completed` giữ nguyên; đăng ký → `Cancelled` (`CancelledAt`, `CancelledByUserId`).
3. Đánh số lại chặng chờ, gọi advancer (mở chặng kế của lộ trình khác nếu có), audit `ChildRoadmapEnrollmentCancelled` (trước / sau, số truyện gỡ), thông báo người giám hộ khác `RoadmapStoryRemoved` với `{ childProfileId, enrollmentId, cancelled = true, count }`.
4. Trả `ChildRoadmapEnrollmentDetailDto`.

## 7. Seed
- `Seed-Database.ps1`: tên file cho phép 2–3 chữ số (`^\d{2,3}_`) và sắp xếp theo số thứ tự thay vì theo tên, vì `100_` xếp trước `11_` nếu sắp theo chuỗi. Giữ luật số liên tục từ 01.
- File mới `100_child_roadmap_enrollments.sql`: đăng ký 1 (Bé An Id 1, bộ 5, `NotStarted`, người đăng ký Id 2) và đăng ký 2 (Bé Chi Id 3, bộ 5, `InProgress`, người đăng ký Id 3); kèm `UPDATE child_roadmap_items SET "EnrollmentId"` cho dòng 4 và 5 (dòng seed đã chép từ bộ 5) và `Phase` / `FocusInteractionType` NULL.
- `SeedDataAlignmentTests`: bảng mới có seed; đăng ký seed khớp trạng thái các dòng.

## 8. Ngoài phạm vi
Chấm điểm và báo cáo kỹ năng (spec 3); lời mời lộ trình và bé tự chọn (giai đoạn 4); thông báo khi hoàn thành một lộ trình; màn hình bé xem theo đăng ký; frontend; gộp truyện đã có sẵn vào đăng ký mới.

## 9. Kiểm thử
Unit (`tests/StoryPlatform.UnitTests/Features/ChildRoadmaps`):
- `ChildRoadmapEnrollments.RecomputeAsync`: từng luật trạng thái ở mục 4; đăng ký đã xong / hủy và của bé khác không bị đụng.
- Chép bộ: tạo đăng ký, gán `EnrollmentId` / `Phase` / `Focus`, `InProgress` khi mở được chặng đầu, `NotStarted` khi bé đang đọc truyện khác; chép lần hai khi còn đang mở → `already_enrolled` (cả xem trước); chép lại sau khi xong / hủy được; không dòng nào chép được → không giữ đăng ký.
- Tiến độ: đọc xong từng truyện → `Completed` khi hết; gỡ hết → `Cancelled`; bỏ qua do truyện bị lưu trữ không làm hỏng trạng thái.
- Dịch vụ đọc / hủy: DTO và số đếm, lọc `status`, quyền, 404 / 409, hủy gỡ đúng dòng, giữ dòng đã đọc, mở chặng kế của lộ trình khác.
- Controller (thuộc `HasPermission`), snapshot phân quyền endpoint.
Integration: `Luong5ModeratorSchemaModelTests` hoặc test schema tương đương cho bảng mới và unique index. Chạy `dotnet build`, `dotnet test`.
Tài liệu test API: `docs/api/dang-ky-lo-trinh-api-test-guide.html` dựng từ template.
