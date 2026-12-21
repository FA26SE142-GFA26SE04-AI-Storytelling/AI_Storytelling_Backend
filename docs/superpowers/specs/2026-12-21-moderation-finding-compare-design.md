# So sánh phiên bản có tô sáng mục lỗi (Phần D) — Thiết kế

Ngày: 2026-12-21. Tiếp nối Phần A (mục lỗi theo vị trí, phản hồi, kết luận), B (mức độ + hạn sửa), C (AI gợi ý sửa chữ,
C2 tạo lại ảnh). Phần D nối **mục lỗi** với **màn so sánh phiên bản** đã có.

## 1. Mục tiêu

Khi so sánh phiên bản, người dùng thấy ngay **từng mục lỗi đã được xử lý hay chưa tại đúng vị trí đó**:

- **Kiểm duyệt viên** (duyệt lại bản gửi lại): thấy mỗi mục lỗi vòng trước "Đã thay đổi / Chưa đổi gì / Đã bỏ" so với bản trước,
  ngay cạnh ô Đạt / Chưa đạt, kèm cảnh báo khi người sáng tác trả lời "Đã sửa" nhưng chỗ đó chưa thay đổi.
- **Người sáng tác**: tự xem bản nháp so với bản bị yêu cầu sửa trước khi gửi duyệt lại, cùng cảnh báo đó.

Đã chốt với người dùng (2026-12-21): phạm vi = duyệt lại của kiểm duyệt viên **và** so sánh của người sáng tác (không làm
duyệt báo cáo nội dung); "Đã sửa" mà chưa đổi gì chỉ **cảnh báo, không chặn** gửi duyệt hay ra quyết định.

## 2. Hiện trạng (đã kiểm code)

- `GET /PublicStoryReview/{itemId}/compare?against=previous|public` → `PublicVersionComparisonDto` (số liệu, `textDiff`,
  `changedFields`, `sceneChanges`, `artifactChanges`); `PublicVersionComparer` là hàm thuần trên hai `PublicVersionSnapshot`.
- `GET /creator/stories/{storyId}/history/compare?from&to` (`StoryHistoryService.CompareAsync`) dùng cùng comparer. **Frontend
  chưa có chỗ nào gọi API này.**
- Frontend: `VersionComparison.tsx` hiển thị DTO; `PublicStoryReviewPanel` có nút so sánh; mục lỗi vòng trước nằm riêng ở
  `FindingVerdictsSection`.
- Mục lỗi (`ModerationReviewFinding`) lưu `StoryVersionId`, `PartType`, `PartId`, `SceneIndex`, `Quote`, `Severity`, phản hồi của
  người sáng tác (`FindingCreatorResponse`: `Fixed`, `Explained`) và `TargetSnapshotJson`.
- `PublicVersionSnapshot` chứa cảnh, câu đố, từ vựng, tương tác nghe, media của một phiên bản; `ListeningKey` = `Type@AnchorOffset`.
- Ảnh bìa nằm ở truyện (không thuộc phiên bản), mô tả truyện cũng vậy; so sánh phiên bản không thấy hai thứ này.

## 3. Dữ liệu và quy tắc ghép (Backend, không đổi schema)

`PublicVersionComparisonDto` thêm `FindingMarks: List<FindingChangeMarkDto>` (luôn có, rỗng khi không có mục lỗi phù hợp).

```
FindingChangeMarkDto {
  FindingId, PartType, PartId?, SceneIndex?, Quote?, Severity, Note,
  CreatorResponse?  // "Fixed" | "Explained" | null
  Status            // "Changed" | "Unchanged" | "Removed" | "NotComparable"
  FixedButUnchanged // CreatorResponse == Fixed && Status == Unchanged
  Before?, After?   // đoạn ngắn (≤ 300 ký tự) để người dùng thấy chỗ đổi
}
```

Lớp thuần mới `FindingChangeMarker.Build(findings, before, current, comparison)` (cùng kiểu `PublicVersionComparer`, dựa trên
kết quả so sánh sẵn có, không đọc DB):

| Loại phần | Quy tắc |
|---|---|
| `scene_text` | Cảnh theo `SceneIndex`. Cảnh không còn → `Removed`. Có `Quote`: `Changed` khi câu trích (chuẩn hóa khoảng trắng) **không còn** trong chữ cảnh mới, ngược lại `Unchanged`. Không có `Quote`: theo `TextChanged` của cảnh. `Before/After` = chữ cảnh (cắt). |
| `scene_image`, `scene_audio` | Theo `ImageChanged` / `AudioChanged` của cảnh; cảnh không còn → `Removed`. |
| `quiz`, `vocabulary`, `listening` | Tìm mục ở bản gốc theo `PartId` → khóa (câu hỏi, từ, `ListeningKey`) → tra `artifactChanges` cùng khóa (không phân biệt hoa thường): `modified` → `Changed`, `removed` → `Removed`, không có → `Unchanged`; `Before/After` lấy từ `artifactChanges`. Không tìm thấy mục ở bản gốc → `NotComparable`. |
| `metadata` | `Changed` nếu `title` hoặc `lesson` nằm trong `changedFields`, ngược lại `Unchanged`; `Before/After` = hai trường đổi. Mô tả truyện không có trong so sánh nên không đánh giá được riêng. |
| `cover` | `NotComparable` (ảnh bìa không thuộc phiên bản). |

`Status = Changed` / `Removed` không có nghĩa là sửa **đúng**; chỉ có nghĩa là chỗ đó **có đổi**. Quyết định đúng/sai vẫn là của
kiểm duyệt viên.

Chỉ gắn dấu cho mục lỗi có `StoryVersionId == comparison.BaseVersionId`. So sánh hai bản không liên quan tới bản bị yêu cầu sửa
thì `FindingMarks` rỗng.

## 4. Nguồn mục lỗi theo từng nơi

- **Duyệt lại** (`PublicStoryReviewService.CompareAsync`): khi `against = previous` (có `PreviousItemId`), lấy mục lỗi của mục
  trước (`ListForItemAsync(previousItemId)`), lọc theo `BaseVersionId`. `against = public` không gắn dấu (mục lỗi thuộc bản đã
  gửi trước, không phải bản công khai).
- **Người sáng tác** (`StoryHistoryService.CompareAsync`, phạm vi Creator): lấy mục lỗi của lần trả về gần nhất
  (`FindLatestChangesRequestedAsync` + `ListForItemAsync`), lọc theo `from`. Mục lỗi sinh từ cả duyệt công khai lẫn báo cáo
  nội dung. Phạm vi Parent không có mục lỗi nên `FindingMarks` rỗng. Kiểm tra quyền giữ nguyên như hiện nay (đúng tác giả,
  truyện chưa bị xóa).
- Không thêm endpoint mới, không thêm cột, không đổi quyền.

## 5. Frontend

- `VersionComparison` nhận `FindingMarks`: thêm khối **"Mục lỗi và thay đổi tương ứng"** ở đầu. Mỗi mục: nhãn mức độ
  (`findingSeverity.tsx`), loại phần và cảnh, ghi chú, chip trạng thái (**Đã thay đổi / Chưa đổi gì / Đã bỏ / Không so sánh tự
  động được**), phản hồi của người sáng tác, đoạn trước/sau, và cảnh báo khi `FixedButUnchanged`
  ("Bạn chọn Đã sửa nhưng chỗ này chưa thay đổi" với người sáng tác; "Người sáng tác chọn Đã sửa nhưng chỗ này chưa thay đổi"
  với kiểm duyệt viên — cùng component, đổi chữ theo thuộc tính `viewer`).
- Tô sáng ngay trong các khối đã có, gắn nhãn "Mục lỗi #n": dòng "Cảnh N" trong thay đổi theo cảnh, mục khác biệt văn bản
  có chứa câu trích, và mục học liệu cùng khóa.
- `PublicStoryReviewPanel`: khi có `previousFindings`, tự gọi so sánh `previous` **một lần**, dùng kết quả cho (a) chip và
  cảnh báo cạnh ô Đạt / Chưa đạt trong `FindingVerdictsSection` (prop tùy chọn `marks`), (b) khối so sánh khi bấm nút. Tải lỗi
  thì ẩn chip, không chặn việc duyệt. Cảnh báo chỉ nhắc, **không khóa** nút quyết định.
- Người sáng tác: trong `CreatorFindingsPanel` thêm nút **"Xem thay đổi so với bản bị yêu cầu sửa"** (chỉ khi có bản nháp
  khác bản bị yêu cầu sửa) mở `Dialog` hiển thị `VersionComparison` với `viewer="creator"`; gọi
  `GET /creator/stories/{id}/history/compare?from=<bản bị yêu cầu sửa>&to=<bản nháp hiện hành>` qua service mới trong
  `creatorPublicationService.ts`. Kế hoạch xác nhận trường nào đang chứa mã bản bị yêu cầu sửa; nếu DTO danh sách mục lỗi của
  người sáng tác chưa có thì thêm `reviewedVersionId` (không đổi schema).
- Tuân `src/AGENTS.md`: token, `.btn`, `Dialog`, tiếng Việt, component ≤ ~250 dòng (`VersionComparison` hiện 39 dòng; khối
  mới tách thành `FindingMarksSection.tsx`), không mock trong `app/`.

## 6. Kiểm thử

- Backend unit (`FindingChangeMarker`): từng loại phần × (đổi / không đổi / bỏ); `scene_text` có và không có câu trích (câu
  trích còn / mất, khác khoảng trắng); `quiz/vocabulary/listening` khớp khóa; `PartId` không còn ở bản gốc → `NotComparable`;
  `cover` → `NotComparable`; `FixedButUnchanged` chỉ khi `Fixed` + `Unchanged`; mục lỗi khác phiên bản gốc bị bỏ qua.
- Service test: `PublicStoryReviewService.CompareAsync` (previous có dấu, public không, không phải bản gửi lại không dấu) và
  `StoryHistoryService.CompareAsync` (Creator có dấu khi `from` đúng, `from` khác thì rỗng, Parent rỗng, người lạ vẫn 404).
- Frontend: khối mục lỗi (chip, cảnh báo theo `viewer`), tô sáng, `FindingVerdictsSection` hiện chip khi có `marks`, panel tự
  tải một lần và bỏ qua khi lỗi, nút của người sáng tác chỉ hiện khi có bản nháp; cập nhật `backendContracts.ts`,
  `core-api-coverage.json`.
- Cập nhật trang hướng dẫn test API: thêm các ca cho `findingMarks` ở hai endpoint (và nêu rõ cần dữ liệu vòng yêu cầu sửa).

## 7. Ngoài phạm vi

So sánh trong duyệt báo cáo nội dung; so sánh ảnh theo điểm ảnh; tự chặn gửi duyệt hay ra quyết định; đánh giá mô tả truyện
và ảnh bìa; dấu cho mục lỗi của các vòng cũ hơn vòng gần nhất; phạm vi Parent.

## 8. Lưu ý

- Tự tải so sánh khi mở màn duyệt lại ghi thêm một dòng nhật ký `PublicStoryReviewCompared` mỗi lần mở (chấp nhận để không
  phải làm API mới).
- `Changed` chỉ báo "có đổi tại vị trí này". Cách sửa hợp lệ mà phép so sánh không nhìn thấy (ví dụ chỉ đổi mô tả truyện) sẽ
  hiện `Unchanged` (có thể kèm cảnh báo `FixedButUnchanged`) hoặc `NotComparable`; vì vậy cảnh báo chỉ nhắc và không bao giờ chặn.
