# Mục lỗi theo vị trí khi yêu cầu chỉnh sửa truyện (Phần A)

Ngày: 2026-12-20
Trạng thái: Đã duyệt thiết kế; sửa lần 1 (dùng lại contract `parts` có sẵn)
Phạm vi: Backend (`src/Core`). Frontend làm theo contract này ở repo riêng.

## 1. Bối cảnh và mục tiêu

Hiện trạng:

- **Duyệt truyện** (`PublicStoryReviewService.RequestChangesAsync`) đã nhận `parts: [{ partType, partId, note }]` (`ChangeRequestPartDto`), kiểm vị trí theo version qua `NormalizeChangePart`, tối đa `PublicReviewRequirements.MaxChangeParts` (50) phần, ghi chú mỗi phần tối đa `MaxPartNoteLength` (1000). Các mã phần: `scene_text`, `scene_image`, `scene_audio` (`partId` = id `StoryScene`), `quiz`, `vocabulary`, `listening` (`partId` = id mục), `metadata` (không có `partId`). Nhưng:
  - `parts` là **tùy chọn**: chỉ gửi `ViolatedParts` cũng qua.
  - `parts` chỉ lưu trong JSON `ModerationItem.Feedback`; creator nhận nguyên chuỗi `ReviewFeedback`.
  - Chưa có phản hồi của creator, chưa có kết luận Đạt / Chưa đạt khi duyệt lại.
- **Báo cáo nội dung** (`ContentReportReviewService`, outcome `RequestEditAndResubmit` / `RemoveAndLock`, DTO `ContentReportStoryDecisionDto`) chỉ có `ViolatedParts` và `Reason`, chưa có `parts`.

Mục tiêu phần A:

1. Cả hai luồng dùng chung contract `parts` để chỉ **từng mục lỗi theo vị trí**, bắt buộc ≥ 1 phần khi yêu cầu chỉnh sửa.
2. Mỗi phần được lưu thành một dòng `ModerationFinding` có snapshot. Creator phản hồi **Đã sửa** hoặc **Giải trình**, chỉ gửi duyệt lại được khi mọi mục đã có phản hồi.
3. Khi duyệt lại, moderator kết luận **Đạt / Chưa đạt** cho từng mục; mục chưa đạt chuyển sang vòng sau.
4. Creator được chọn **bản gốc** (bất kỳ version nào của truyện) để tạo bản sửa.

Toàn bộ project chia 4 phần; spec này chỉ là phần A:

| Phần | Nội dung | Trạng thái |
|---|---|---|
| A | Mục lỗi theo vị trí + phản hồi + kết luận + chọn bản gốc | Spec này |
| B | Mức độ lỗi; lỗi nhẹ giữ bản công khai trong lúc sửa, duyệt xong thay bản cũ | Sau A |
| C | AI sửa theo từng mục lỗi | Sau A |
| D | So sánh có tô vị trí mục lỗi | Sau A |

Ràng buộc an toàn không đổi: mọi bản sửa vẫn qua duyệt đầy đủ trước khi tới trẻ. Phần A không đổi hành vi gỡ truyện khi yêu cầu chỉnh sửa (thuộc phần B).

## 2. Contract `parts` (mở rộng)

### 2.1 `ChangeRequestPartDto`

```json
{ "partType": "scene_text", "partId": 31, "quote": "Mọi người cùng gỡ lưới", "note": "Tránh gợi ý trẻ tự gỡ lưới" }
```

Thêm trường `Quote` (string?, tối đa 500). Giữ `PartType`, `PartId`, `Note`.

### 2.2 Mã phần (8 loại vị trí)

| `partType` | Vị trí | `partId` | Kiểm tra trên bản bị báo cáo | `ViolatedParts` suy ra |
|---|---|---|---|---|
| `metadata` | Ý tưởng / đầu vào (tiêu đề, mô tả, bài học) | không có | — | `content` (giữ ánh xạ hiện tại) |
| `scene_text` | Văn bản cảnh | id cảnh | Cảnh thuộc version; `quote` (nếu có) nằm trong `SceneText` sau khi chuẩn hóa khoảng trắng | `content` |
| `scene_image` | Tranh minh họa của cảnh | id cảnh | Cảnh thuộc version | `illustration` |
| **`cover`** (mới) | Ảnh bìa | không có | — | `cover` |
| `scene_audio` | Giọng đọc của cảnh | id cảnh | Cảnh thuộc version | `audio` |
| `vocabulary` | Một từ vựng | id `StoryVocabulary` | Thuộc version | `content` |
| `quiz` | Một câu đố | id `QuizItem` | Thuộc version | `content` |
| `listening` | Một tương tác khi nghe | id `ListeningInteraction` | Thuộc version | `content` |

- `quote` chỉ dùng với `scene_text`; loại khác gửi `quote` thì bỏ qua (lưu `null`).
- Ánh xạ `ViolatedParts` dùng `StoryModerationParts.FromChangeParts`, chỉ thêm `cover → cover`.
- `UnsupportedChangeParts` (`stop_point`, `character_card`, `summary`) giữ nguyên.
- Kiểm vị trí dùng lại `NormalizeChangePart`; đưa hàm này về một chỗ dùng chung cho cả hai luồng (mục 5).

### 2.3 Quy tắc chung

- Yêu cầu chỉnh sửa (`RequestEditAndResubmit`) ở cả hai luồng: **bắt buộc ≥ 1 phần**, tối đa 50 (`MaxChangeParts`).
- `ViolatedParts` luôn **suy ra** từ `parts`. Client vẫn gửi `ViolatedParts` thì bỏ qua khi yêu cầu chỉnh sửa (Frontend cũ không lỗi).
- `RemoveAndLock` (Báo cáo nội dung) và `reject` (Duyệt truyện): `parts` tùy chọn; giữ nguyên quy tắc `ViolatedParts` / `RejectionReasons` hiện có. Có `parts` thì vẫn lưu `ModerationFinding` để creator xem lý do, nhưng không có vòng phản hồi.
- `Feedback` JSON của `ModerationItem` (và `ReviewFeedback` của version) vẫn ghi `parts` như hiện tại, thêm `quote`, để Frontend hiện có tiếp tục đọc được.

## 3. Mô hình dữ liệu: `ModerationFinding` (bảng `moderation_findings`)

| Trường | Kiểu | Ghi chú |
|---|---|---|
| `Id` | int | `BaseEntity` |
| `ModerationItemId` | int, FK `ModerationItem` | Quyết định tạo ra mục lỗi |
| `StoryId` | int, FK `Story` | |
| `StoryVersionId` | int, FK `StoryVersion` | Bản bị báo cáo |
| `PreviousFindingId` | int?, FK tự tham chiếu | Mục `NotPassed` vòng trước mà mục này kế thừa |
| `PartType` | string(32) | Đúng mã `partType` |
| `PartId` | int? | Như `ChangeRequestPartDto.PartId` |
| `SceneIndex` | int? | Server tự điền từ `StoryScene.SceneIndex` (với `scene_*`) hoặc cảnh của tương tác (với `listening`) |
| `Quote` | string?(500) | |
| `TargetSnapshotJson` | string (json) | Server chụp, mục 3.1 |
| `Note` | string(1000), bắt buộc | |
| `CreatedByUserId` | int, FK `UserAccount` | Không trả cho creator |
| `CreatorResponse` | string?(16): `Fixed` / `Explained` | |
| `CreatorResponseText` | string?(1000) | Bắt buộc khi `Explained` |
| `RespondedAt` | DateTime? | |
| `Verdict` | string?(16): `Passed` / `NotPassed` | |
| `VerdictByUserId` | int? | |
| `VerdictAt` | DateTime? | |

Index: `(ModerationItemId)`, `(StoryId)`, `(PreviousFindingId)`.
`CreatorResponse` và `Verdict` là enum C# (`FindingCreatorResponse`, `FindingVerdict`) lưu dạng string theo cấu hình enum hiện có trong Infrastructure.

Mục lỗi được tạo **trong cùng transaction** với quyết định; lỗi kiểm tra thì không lưu gì.

### 3.1 Snapshot (server chụp, không nhận từ client)

- `scene_text`: số cảnh, `SceneText`, `quote`.
- `scene_image` / `scene_audio` / `cover`: id `MediaAsset` hiện hành (`IsCurrent`, `Ready`) của cảnh / bìa và khóa lưu trữ (không lưu URL đã ký; khi đọc thì ký lại theo cơ chế media hiện có). Không tìm thấy asset thì snapshot chỉ có số cảnh.
- `vocabulary`: `Term`, `Definition`, `SourceQuote`.
- `quiz`: `Type`, `Question`, `Choices`, `CorrectAnswer`.
- `listening`: `Type`, `TargetLabel`, số cảnh.
- `metadata`: `Title`, `Description`, `Lesson` của bản bị báo cáo.

## 4. Luồng

### 4.1 Moderator yêu cầu chỉnh sửa (vòng đầu)

1. `GET` chi tiết item: Duyệt truyện đã trả nội dung kèm id cảnh/mục; Báo cáo nội dung trả thêm id cảnh, từ vựng, câu đố, tương tác của bản bị báo cáo (nếu `ReportedContentBuilder` chưa có id thì bổ sung).
2. Moderator gửi quyết định kèm `parts`.
3. Server kiểm vị trí (2.2), chụp snapshot, lưu `ModerationFinding`, suy ra `ViolatedParts`, rồi chạy phần quyết định như hiện nay. Thông báo creator kèm số mục lỗi.

### 4.2 Creator sửa và phản hồi

1. `GET /creator/stories/{storyId}/findings`: các mục của **vòng mới nhất**: `ModerationItem` mới nhất của truyện có `Status = ChangesRequested` và có mục lỗi, bất kể loại `PublicStoryReview` hay `ContentReport`.
2. Creator tạo bản sửa (mục 4.4).
3. Creator phản hồi từng mục; sửa lại phản hồi được cho tới khi gửi duyệt.
4. Gửi duyệt lại (`POST /public-story-submissions/submit`): chặn nếu vòng mới nhất còn mục chưa phản hồi.

### 4.3 Moderator duyệt lại

1. Item duyệt mới có `PreviousItemId` trỏ tới item đã yêu cầu sửa. **Cần bổ sung:** `PublicStorySubmissionService.FindReturnedItemAsync` hiện chỉ tìm item `PublicStoryReview`; mở rộng để item `ContentReport` có `ChangesRequested` của truyện cũng được chọn làm `previous`, lấy item mới nhất theo thời điểm quyết định.
2. `GET` chi tiết trả `previousFindings`: mục lỗi của `PreviousItem` kèm phản hồi creator.
3. Khi `PreviousItem` có mục lỗi, `approve`, `request-changes`, `reject` phải kèm `findingVerdicts: [{ findingId, verdict, noteOverride? }]` đủ cho từng mục, không thừa:
   - `approve`: mọi mục phải `Passed`.
   - `request-changes`: mỗi mục `NotPassed` sinh mục mới ở vòng này: giữ `PartType`, `Quote`, `SceneIndex`, snapshot cũ; **bỏ `PartId`** (id ở bản mới đã khác); `Note` = `noteOverride` nếu có, không thì giữ ghi chú cũ; `PreviousFindingId` trỏ về dòng cũ. Cộng thêm các phần mới trong `parts`. Tổng ≥ 1 và ≤ 50.
   - `reject`: ghi kết luận, không sinh mục mới.
   - Mục kế thừa không có `PartId` vẫn hợp lệ dù loại đó thường đòi `partId`; kiểm vị trí chỉ áp cho phần mới trong `parts`.
4. Kết luận ghi lên dòng vòng trước (`Verdict`, `VerdictByUserId`, `VerdictAt`) trong cùng transaction với quyết định.
5. `compare` khi duyệt lại đối chiếu với **bản bị báo cáo** (`PreviousItem.StoryVersionId`), không phải bản gốc creator chọn.

Báo cáo nội dung không có vòng "duyệt lại" riêng: bản sửa luôn quay về hàng Duyệt truyện, nên `findingVerdicts` chỉ thêm vào các API của Duyệt truyện.

### 4.4 Chọn bản gốc khi tạo bản sửa

Sửa `CreatorPublicationService.CreateRevisionAsync`:

- Bỏ điều kiện `current.Id != input.SourceVersionId → STALE_STORY_VERSION`; `SourceVersionId` phải là version của truyện, chưa xóa, không thì 404 `StoryVersion`.
- Giữ các điều kiện trạng thái hiện có (đang công khai, bị khóa, review đang mở…).
- Các kiểm tra hiện đang xét `source` (yêu cầu sửa của moderator, đã nộp duyệt, cần gỡ trước) chuyển sang xét **bản hiện tại** (`current`), vì chúng nói về trạng thái truyện chứ không phải bản gốc.
- Bản sửa copy từ bản gốc theo logic copy hiện có; `BaseVersionId = SourceVersionId`; bản hiện tại cũ bỏ `IsCurrent`.
- Mục lỗi vẫn gắn với bản bị báo cáo; creator vẫn phải phản hồi mọi mục.

## 5. API

### 5.1 Moderator (sửa API có sẵn, không thêm route)

| API | Thay đổi |
|---|---|
| `POST .../public-story-reviews/{itemId}/request-changes` (`RequestChangesDto`) | `parts` bắt buộc ≥ 1 (kể cả mục kế thừa); `parts[].quote`; mã `cover`; thêm `findingVerdicts` |
| `POST .../public-story-reviews/{itemId}/approve` | Thêm `findingVerdicts` |
| `POST .../public-story-reviews/{itemId}/reject` (`RejectRequestDto`) | Thêm `parts` (tùy chọn), `findingVerdicts` |
| `POST .../content-reports/{itemId}/decision` (`ContentReportStoryDecisionDto`) | Thêm `parts`: bắt buộc khi `RequestEditAndResubmit`, tùy chọn khi `RemoveAndLock` |
| `GET` chi tiết hai loại item | Thêm `findings` (của chính item, nếu đã quyết định) và `previousFindings` |

`NormalizeChangePart` và việc lưu `ModerationFinding` gom vào một service dùng chung (`ModerationFindingService` trong `Features/Moderation`), được cả `PublicStoryReviewService` và `ContentReportReviewService` gọi.

### 5.2 Creator

| Method | Route | Mục đích |
|---|---|---|
| GET | `/api/v1/creator/stories/{storyId}/findings` | Mục lỗi vòng mới nhất + snapshot + phản hồi (không có id moderator) |
| PUT | `/api/v1/creator/stories/{storyId}/findings/{findingId}/response` | `{ "response": "Fixed" \| "Explained", "text": "..." }` |
| POST | `/api/v1/creator/stories/{storyId}/revisions` | `SourceVersionId` nhận version bất kỳ của truyện |

`GET /creator/stories/{storyId}/publication` và `GET /creator/content-reports`: thêm `findingCount`, `answeredFindingCount`.
Hai route mới đặt trong `CreatorPublicationController`.

### 5.3 Mã lỗi

Giữ các message hiện có của `NormalizeChangePart` cho lỗi vị trí và ghi chú. Thêm:

| Mã | HTTP | Khi nào |
|---|---|---|
| `FINDINGS_REQUIRED` | 400 | Yêu cầu chỉnh sửa mà không có phần nào (kể cả mục kế thừa) |
| `FINDING_QUOTE_NOT_FOUND` | 400 | `quote` không có trong cảnh |
| `FINDING_VERDICTS_INCOMPLETE` | 400 | Thiếu/thừa kết luận, hoặc `approve` khi còn mục `NotPassed` |
| `FINDING_RESPONSE_TEXT_REQUIRED` | 400 | `Explained` mà không có `text` |
| `FINDING_NOT_EDITABLE` | 409 | Mục không thuộc vòng mới nhất, hoặc truyện đã gửi duyệt lại |
| `FINDINGS_UNANSWERED` | 409 | Gửi duyệt lại khi còn mục chưa phản hồi |

Thông báo hiện tại "Phải đánh dấu ít nhất một phần cần sửa." đổi sang `FINDINGS_REQUIRED` (cập nhật test liên quan).
Ngoại lệ dùng lớp có sẵn (`BadRequestException`, `ConflictException`, `NotFoundException`).

## 6. Phân quyền

- Tạo mục lỗi, ghi kết luận: moderator đang claim item; dùng lại kiểm tra của hai luồng quyết định.
- Xem/phản hồi mục lỗi: creator sở hữu truyện (`AuthorizeCreator`); người khác nhận 404.
- Creator không thấy `CreatedByUserId`, `VerdictByUserId`.
- Quyết định cũ không có `ModerationFinding`: hiển thị theo `Feedback` / `ViolatedPartsJson` như hiện tại; không chuyển dữ liệu. Vòng mới nhất không có mục lỗi thì gửi duyệt lại không bị chặn.

## 7. Kiểm thử

Theo cấu trúc trong `tests/StoryPlatform.UnitTests/Features/Moderation` và `.../ContentReports` (harness `PublicStoryReviewHarness`, `ContentReportHarness`).

- **`ModerationFindingService`:** từng `partType` hợp lệ/không hợp lệ; `cover`; `quote` có/không có trong cảnh; snapshot từng loại; suy ra `ViolatedParts`; quá 50 phần.
- **Duyệt truyện:** request-changes không có `parts` → `FINDINGS_REQUIRED` (kể cả khi có `ViolatedParts`); lưu `ModerationFinding`; `Feedback` có `quote`.
- **Báo cáo nội dung:** `RequestEditAndResubmit` bắt buộc `parts`; `RemoveAndLock` không bắt buộc; lần gửi lại nối `PreviousItemId` về item báo cáo.
- **Creator:** xem vòng mới nhất; phản hồi, sửa phản hồi; `Explained` thiếu text; phản hồi sau khi gửi lại → 409; gửi lại còn mục chưa phản hồi → 409.
- **Duyệt lại:** approve thiếu kết luận / có `NotPassed` → 400; request-changes sinh mục kế thừa (bỏ `PartId`, `noteOverride`, `PreviousFindingId`); reject chỉ ghi kết luận.
- **Bản gốc:** tạo bản sửa từ version cũ copy đủ từ vựng và câu đố, `BaseVersionId` đúng; version của truyện khác → 404.
- Model test cho cấu hình EF bảng mới (theo kiểu `*SchemaModelTests` trong `StoryPlatform.IntegrationTests`).
- Chạy `dotnet build`, các test liên quan, rồi toàn bộ `dotnet test`.

## 8. Tài liệu và migration

- EF migration thêm bảng `moderation_findings` (chỉ thêm).
- Cập nhật `Database/ai_storytelling_platform.dbml`.
- Trang hướng dẫn test API trong `docs/api/` dựng từ `docs/api/_template-api-test-guide.html` (CLAUDE.md mục 13).

## 9. Ngoài phạm vi

- Mức độ lỗi, giữ bản công khai trong lúc sửa, thay bản cũ khi duyệt: phần B.
- AI sửa theo mục lỗi: phần C.
- Tô vị trí mục lỗi trên màn so sánh: phần D.
- Giao diện Frontend: repo Frontend, theo contract mục 5.
