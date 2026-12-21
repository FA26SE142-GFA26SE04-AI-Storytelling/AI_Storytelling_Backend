# Mức độ lỗi khi kiểm duyệt (Phần B) — Thiết kế

Ngày: 2026-12-20. Tiếp nối Phần A (`2026-12-20-moderation-findings-design.md`: mục lỗi theo vị trí, phản hồi của
người sáng tác, kết luận Đạt/Chưa đạt, chọn phiên bản gốc).

## 1. Mục tiêu

Hiện nay, khi kiểm duyệt viên chọn "Yêu cầu sửa và gửi lại" ở **Báo cáo nội dung**, truyện đang công khai luôn bị
gỡ khỏi thư viện ngay (`Story.IsPublished = false`), kể cả khi lỗi chỉ là chính tả. Phần B gắn mức độ cho từng mục
lỗi:

- **Nhẹ (`Minor`)**: lỗi làm truyện kém đi nhưng không gây hại cho trẻ. Truyện vẫn công khai trong lúc sửa, có
  hạn sửa 14 ngày; quá hạn mà chưa gửi lại thì tự gỡ.
- **An toàn (`Safety`)**: lỗi có thể gây hại cho trẻ ngay khi đọc. Có ít nhất một mục An toàn thì gỡ truyện ngay
  (như hành vi hiện tại).

Mọi quyết định gỡ hay giữ vẫn do kiểm duyệt viên (người thật) đưa ra; người báo cáo không chọn mức độ.

## 2. Định nghĩa mức độ

### 2.1 An toàn — 10 mã lý do

Dùng lại mã trong `StoryRejectionReasons.Labels` (`StoryModerationParts.cs`), không tạo mã mới:

| Mã | Nhãn |
|---|---|
| `severe_violence` | Bạo lực nghiêm trọng |
| `sexual_content` | Nội dung tình dục không phù hợp |
| `dangerous_behavior` | Kích động hành vi nguy hiểm |
| `self_harm` | Cổ súy tự làm hại bản thân |
| `discrimination_hate` | Phân biệt đối xử và thù ghét |
| `bullying_abuse` | Cổ súy bắt nạt và xâm hại |
| `psychological_impact` | Nội dung gây ảnh hưởng tâm lý |
| `misinformation` | Thông tin sai lệch nghiêm trọng |
| `social_vices` | Cổ súy tệ nạn xã hội |
| `privacy_child_exploitation` | Xâm phạm quyền riêng tư và lợi dụng trẻ em |

Tập này đặt tên `StoryRejectionReasons.FindingSafetyCodes` (public). Tập `SafetyCodes` hiện có (7 mã, dùng để phân
loại `ArchivedReason` khi Gỡ và khóa) **giữ nguyên**, không đổi hành vi Gỡ và khóa.

### 2.2 Nhẹ

Mọi lỗi khác: chính tả, câu khó hiểu, đoạn quá dài so với lứa tuổi; ảnh mờ hoặc lệch nội dung, giọng đọc sai; từ
vựng giải nghĩa chưa chuẩn, câu đố sai đáp án, tương tác khó hiểu; ảnh bìa, thông tin chung. Hai mã
`idea_deviation` và `education_message` thuộc mức Nhẹ (không được chọn cho mục An toàn).

## 3. Phạm vi áp dụng

- **Báo cáo nội dung, quyết định `RequestEditAndResubmit`**: mức độ quyết định gỡ hay giữ công khai.
- **Duyệt truyện (`PublicStoryReview`)**: mục lỗi cũng mang mức độ, nhưng **chỉ để thông tin** cho người sáng tác;
  không gỡ gì (nội dung đang duyệt chưa công khai; bản công khai cũ vẫn được phục vụ như hiện nay).
- **Gỡ và khóa (`RemoveAndLock`)**, **Bỏ qua (Dismiss)**, **Từ chối**: không đổi.
- **Ưu tiên hàng chờ**: báo cáo có lý do `SafetyConcern` đã được gán ưu tiên Cao
  (`ModerationQueuePolicy.GetPriority`) và hàng chờ xếp ưu tiên Cao lên trước. Đây là hành vi sẵn có, Phần B không
  đổi; chỉ thêm test giữ hành vi này.

## 4. Dữ liệu

### 4.1 `moderation_findings` (entity `ModerationReviewFinding`)

| Cột | Kiểu | Ghi chú |
|---|---|---|
| `Severity` | string(16), not null, mặc định `Minor` | enum `FindingSeverity { Minor = 1, Safety = 2 }`, lưu dạng chuỗi như `Verdict` |
| `SafetyReasonsJson` | jsonb, null | mảng mã ở mục 2.1; bắt buộc ≥ 1 mã khi `Safety`, phải null/rỗng khi `Minor` |

Mục được mang sang vòng sau (Chưa đạt) **giữ nguyên** `Severity` và `SafetyReasonsJson` của mục gốc.

### 4.2 `moderation_items` (entity `ModerationItem`)

| Cột | Kiểu | Ghi chú |
|---|---|---|
| `RevisionDueAt` | timestamptz, null | hạn sửa khi giữ công khai |
| `RevisionReminderSentAt` | timestamptz, null | đã gửi nhắc; tránh nhắc lặp |

Một migration thêm 4 cột. Dòng cũ: `Severity = 'Minor'`, các cột khác null. Cập nhật
`Database/ai_storytelling_platform.dbml` và `Database/Seed/104_moderation_findings.sql` (thêm cột `Severity`).

### 4.3 Cấu hình

Section `Moderation:MinorRevision` trong `appsettings` (options class theo mẫu `ModerationSweepWorkerOptions`):

| Khóa | Mặc định | Ràng buộc |
|---|---|---|
| `DeadlineDays` | 14 | 1..90 |
| `ReminderDaysBefore` | 3 | 0..`DeadlineDays - 1`; 0 = không nhắc |

## 5. Hợp đồng API

### 5.1 Đầu vào

`ChangeRequestPartDto` (dùng chung cho Duyệt truyện và Báo cáo nội dung) thêm:

```json
{ "partType": "scene_text", "partId": 19, "quote": "…", "note": "…",
  "severity": "Safety", "safetyReasons": ["dangerous_behavior"] }
```

- Thiếu `severity` → `Minor` (tương thích Frontend hiện tại).
- `severity` không phải `Minor`/`Safety` → 400 `MODERATION_DECISION_INVALID` (như loại phần không hợp lệ).
- `Safety` mà `safetyReasons` rỗng → 400 `FINDING_SAFETY_REASON_REQUIRED`.
- Mã không thuộc mục 2.1, hoặc `Minor` mà có `safetyReasons` → 400 `FINDING_SAFETY_REASON_INVALID`.
- Mã được chuẩn hóa (trim, lowercase, bỏ trùng).

Hai mã lỗi mới có thông báo tiếng Việt trong `UserFacingMessages` và truyền `errorCode` như các mã lỗi Phần A:

- `FINDING_SAFETY_REASON_REQUIRED`: "Mục lỗi mức An toàn cần chọn ít nhất một lý do."
- `FINDING_SAFETY_REASON_INVALID`: "Lý do an toàn không hợp lệ cho mục lỗi này."

### 5.2 Đầu ra

- `ModerationFindingDto` thêm `severity` (chuỗi) và `safetyReasons` (mảng mã).
- Kết quả quyết định báo cáo (`ContentReportDecisionResultDto`) thêm `keptPublic` (bool) và `revisionDueAt`.
- Trạng thái truyện của người sáng tác (`CreatorPublicationStatus`) và danh sách báo cáo của người sáng tác
  (`CreatorContentReportDto`) thêm `revisionDueAt` (của lần yêu cầu sửa mới nhất còn hiệu lực, null nếu không có).
- Feedback JSON (`item.Feedback`, `ReviewFeedback`) của mỗi phần thêm `severity`, `safetyReasons`.

### 5.3 Thông báo (`NotificationType`)

- `ContentModerationResult` (đã có): payload thêm `keptPublic`, `revisionDueAt`.
- Thêm `ContentRevisionDueSoon = 57`: payload `storyId`, `storyTitle`, `moderationItemId`, `revisionDueAt`.
- Thêm `ContentRevisionExpiredUnpublished = 58`: payload `storyId`, `storyTitle`, `moderationItemId`, `revisionDueAt`.

## 6. Luồng xử lý

### 6.1 Quyết định `RequestEditAndResubmit` ở Báo cáo nội dung

Sau khi chuẩn bị mục lỗi (gồm mục mới và mục mang sang):

1. `hasSafety` = có ít nhất một mục `Safety`.
2. Nếu `hasSafety`: gỡ truyện ngay như hiện nay (`IsPublished = false`, `UnpublishedAt`, `ChildVisibleAt = null`,
   đổi `AuthoringRevisionToken`); `RevisionDueAt = null`; `keptPublic = false`.
3. Nếu không `hasSafety` và truyện đang công khai: **không** gỡ; `item.RevisionDueAt = now + DeadlineDays`;
   `keptPublic = true`. Các trường kiểm duyệt khác của truyện (`ModerationOutcome`, `ViolatedPartsJson`,
   `ModerationTargetVersionId`) ghi như hiện nay.
4. Nếu truyện không công khai sẵn: không gỡ, không hạn; `keptPublic = false`.
5. Mọi ghi chép nằm trong transaction của quyết định; nhật ký kiểm toán ghi thêm `keptPublic`, `revisionDueAt`.

Truyện giữ công khai vẫn được thư viện phục vụ như cũ (bản đã duyệt gần nhất). Phần B không đổi đường đọc của
thư viện.

### 6.2 Job hạn sửa

Thêm vào `ModerationSweepWorker` (đã chạy 5 phút/lần) một service mới `MinorRevisionSweepService` với hai bước, mỗi
bước xử lý từng đơn trong transaction riêng, lỗi một đơn không chặn đơn khác:

**Nhắc** — chọn đơn `ContentReport` có `Status = ChangesRequested`, `RevisionDueAt != null`,
`RevisionReminderSentAt == null`, `ReminderDaysBefore > 0`, `now >= RevisionDueAt - ReminderDaysBefore`,
`now < RevisionDueAt`, truyện còn công khai và chưa có bản gửi lại đang chờ duyệt: gửi `ContentRevisionDueSoon`
cho người sáng tác, ghi `RevisionReminderSentAt = now`.

**Hết hạn** — chọn đơn `ContentReport` có `Status = ChangesRequested`, `RevisionDueAt != null`,
`now >= RevisionDueAt`, truyện còn công khai, và thỏa cả hai:

- không có đơn `PublicStoryReview` nào có `PreviousItemId` = đơn này và `Status` ∈ {Pending, Claimed} (bản gửi lại
  đang chờ duyệt);
- không có đơn `PublicStoryReview` nào thuộc chuỗi gửi lại từ đơn này đã `Approved` sau `DecidedAt` của đơn này.

Thì gỡ truyện (cùng các trường như mục 6.1 bước 2), gửi `ContentRevisionExpiredUnpublished`, ghi nhật ký kiểm toán
`ContentRevisionExpiredUnpublished`. `RevisionDueAt` giữ nguyên (để hiển thị lý do).

Hệ quả:

- Gửi lại trước hạn và đang chờ duyệt: không gỡ (người sáng tác đã làm đúng hạn).
- Bản gửi lại được duyệt: bản mới thay bản công khai; không gỡ.
- Bản gửi lại bị rút, hoặc bị yêu cầu sửa tiếp, khi đã quá hạn: lần chạy kế tiếp gỡ (lỗi gốc vẫn công khai).
- Truyện đã bị gỡ vì lý do khác: bỏ qua.

### 6.2a Người sáng tác bắt đầu sửa khi truyện còn công khai

Trẻ đọc theo phiên bản `IsCurrent` (`ChildStoryLookup`), và tạo bản sửa chuyển `IsCurrent` sang bản mới. Để trẻ
không bao giờ thấy bản nháp chưa duyệt (quyết định của người dùng ngày 2026-12-20, "Cách 1"):

- `CreateRevisionAsync` (và các kiểm tra `ComputeCanCreateRevision`, gửi duyệt) cho phép tạo bản sửa khi truyện
  đang công khai **và** đang ở trạng thái "giữ công khai chờ sửa nhẹ": `ModerationOutcome == RequestEditAndResubmit`,
  `ModerationTargetVersionId` là bản hiện tại, và yêu cầu sửa gần nhất là đơn `ContentReport` có `RevisionDueAt`.
- Trong **cùng transaction** tạo bản sửa: gỡ truyện (`IsPublished = false`, `UnpublishedAt`, `ChildVisibleAt = null`),
  ghi nhật ký kiểm toán `CreatorRevisionStartedWhilePublic`. Không chạy archive handler (tiền lệ `DecideRemovalAsync`).
- Như vậy "giữ công khai" kéo dài tới khi người sáng tác bắt đầu sửa hoặc tới hạn; sau đó truyện chờ duyệt lại như
  luồng cũ. Các trường hợp khác vẫn bị chặn như hiện nay (`MODERATOR_REMOVAL_REQUIRED`).
- Không đổi đường đọc của trẻ (ngoài phạm vi).

### 6.3 Duyệt truyện

`PrepareAsync` nhận và lưu mức độ như Báo cáo nội dung; không có bước gỡ hay hạn. Màn duyệt lại hiển thị mục An
toàn lên đầu.

## 7. Frontend

- **Khung nhập vị trí lỗi** (`ChangePartsEditor`): mỗi dòng có lựa chọn Nhẹ / An toàn (mặc định Nhẹ); chọn An toàn
  hiện danh sách 10 mã (chọn nhiều). Hộp thoại Báo cáo nội dung hiện dòng tóm tắt: "Truyện sẽ bị gỡ khỏi thư viện
  ngay" nếu có mục An toàn và truyện đang công khai; ngược lại "Truyện vẫn công khai, hạn sửa đến dd/mm".
- **Duyệt lại** (`FindingVerdictsSection`): huy hiệu mức độ, mục An toàn xếp lên đầu.
- **Người sáng tác** (`CreatorFindingsPanel`, thông báo kiểm duyệt): huy hiệu mức độ và nhãn lý do từng mục; nếu
  `revisionDueAt` có giá trị và truyện còn công khai thì hiện dải "Truyện vẫn đang công khai, cần gửi lại trước
  dd/mm (còn N ngày)"; nếu đã bị gỡ vì quá hạn thì hiện lý do đó. Danh sách báo cáo hiện hạn sửa.
- Nhãn mã dùng lại `REJECTION_REASON_OPTIONS`, lọc theo 10 mã ở mục 2.1.

## 8. Kiểm thử

- Backend unit:
  - Chuẩn hóa và kiểm tra `severity` / `safetyReasons` (thiếu → Minor; Safety thiếu mã; mã ngoài 10 mã; Minor có
    mã; mã trùng; `idea_deviation` không được dùng cho Safety).
  - Quyết định báo cáo: có Safety → gỡ, không hạn; toàn Minor + công khai → giữ, có hạn đúng `DeadlineDays`;
    toàn Minor + không công khai → không hạn; mục mang sang giữ mức độ.
  - Job: nhắc đúng một lần trong cửa sổ; không nhắc khi `ReminderDaysBefore = 0`; gỡ khi quá hạn; không gỡ khi có
    bản gửi lại đang chờ; không gỡ khi đã có bản gửi lại được duyệt; gỡ khi bản gửi lại bị rút sau hạn; bỏ qua
    truyện đã không công khai; lỗi một đơn không chặn đơn khác.
  - Ưu tiên hàng chờ: báo cáo `SafetyConcern` → `High` (giữ hành vi sẵn có).
- Test model metadata cho 4 cột mới; `SeedDataAlignmentTests` qua.
- Frontend unit: khung nhập (mức độ, mã), dòng tóm tắt, dải hạn sửa.
- Cập nhật `docs/api/moderation-findings-api-test-guide.html` (thêm bước Phần B, theo CLAUDE.md §13).

## 9. Ngoài phạm vi

- Màn quản trị chỉnh `DeadlineDays` / `ReminderDaysBefore`.
- Gỡ bản công khai từ luồng Duyệt truyện khi lỗi An toàn cũng có trong bản công khai.
- Phần C (AI sửa theo từng mục lỗi) và Phần D (so sánh có tô sáng vị trí lỗi).
