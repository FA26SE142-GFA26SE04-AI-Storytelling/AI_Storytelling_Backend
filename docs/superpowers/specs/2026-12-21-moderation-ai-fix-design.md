# AI gợi ý sửa theo từng mục lỗi (Phần C) — Thiết kế

Ngày: 2026-12-21. Tiếp nối Phần A (`2026-12-20-moderation-findings-design.md`: mục lỗi theo vị trí) và Phần B
(`2026-12-20-moderation-severity-design.md`: mức độ, hạn sửa).

## 1. Mục tiêu

Khi kiểm duyệt viên yêu cầu sửa và chỉ ra từng vị trí lỗi kèm ghi chú, người sáng tác có thể bấm **"AI gợi ý sửa"**
trên một mục lỗi. AI viết lại **đúng phần bị đánh dấu** theo ghi chú; người sáng tác xem bản cũ và bản gợi ý cạnh
nhau rồi chọn Áp dụng, Sửa rồi áp dụng hoặc Bỏ qua. Mọi thay đổi vẫn phải gửi duyệt lại; nội dung AI không bao giờ tới
trẻ mà chưa qua người duyệt.

Đã chốt với người dùng (2026-12-21):

- Cách dùng: **gợi ý từng mục, người sáng tác duyệt rồi mới áp dụng** (không tự sửa hàng loạt).
- Phạm vi: **chỉ nội dung chữ** — `scene_text`, `vocabulary`, `quiz`, `listening`, `metadata`.
- Kiến trúc: **thêm endpoint AI mới chuyên sửa một phần** (không tái dùng `RefineStoryContent`).
- Giới hạn: **3 lần gợi ý cho mỗi mục lỗi**, không tính vào hạn mức sinh lại của gói.

## 2. Phạm vi

### 2.1 Trong phạm vi

| Loại phần (`partType`) | Nội dung AI viết lại | Thay thế trong bản sửa |
|---|---|---|
| `scene_text` | Có `quote`: chỉ đoạn trích; không có `quote`: cả đoạn văn của cảnh | Ghép vào văn bản cảnh |
| `vocabulary` | Một từ vựng (từ, nghĩa, ví dụ…) | Cập nhật đúng từ vựng đó |
| `quiz` | Một câu đố (câu hỏi, đáp án, giải thích) | Cập nhật đúng câu đố đó |
| `listening` | Một tương tác nghe | Cập nhật đúng tương tác đó |
| `metadata` | Tiêu đề và/hoặc bài học của truyện | Cập nhật các trường chữ tương ứng |

### 2.2 Ngoài phạm vi

- `scene_image`, `scene_audio`, `cover`: nút "AI gợi ý sửa" không hiện; vẫn dùng chức năng sinh lại ảnh/audio có sẵn.
- Nút "gợi ý cho tất cả mục lỗi".
- Tự đánh dấu "Đã sửa" cho mục lỗi khi áp dụng (người sáng tác vẫn tự bấm như Phần A).
- AI cho phía kiểm duyệt viên; đánh dấu "do AI viết" cho kiểm duyệt viên.
- So sánh có tô sáng (Phần D).
- Màn quản trị để chỉnh `MaxAttemptsPerFinding`.

## 3. Dữ liệu

### 3.1 Bảng `moderation_finding_suggestions` (entity `ModerationFindingSuggestion`)

| Cột | Kiểu | Ghi chú |
|---|---|---|
| `Id` | int PK | |
| `FindingId` | int FK → `moderation_findings` | |
| `RequestedByUserId` | int FK → `users` | |
| `PartType`, `PartId` | string(32), int? | chụp từ mục lỗi lúc yêu cầu |
| `OriginalJson` | jsonb not null | nội dung gốc của phần (sau khi áp dụng quy tắc ở 4.2) |
| `SuggestedJson` | jsonb null | null khi `SafetyRejected` |
| `Explanation` | string(500) null | AI giải thích đã đổi gì |
| `Status` | string(16) | enum `FindingSuggestionStatus { Ready = 1, Applied = 2, Discarded = 3, SafetyRejected = 4 }` |
| `AppliedVersionId` | int? | bản sửa nháp đã nhận nội dung |
| `AppliedAt`, `CreatedAt` | timestamptz | |
| `IsDeleted` | bool | theo mẫu entity hiện có |

Số lần đã dùng của một mục lỗi = số dòng chưa xóa của mục đó (mọi trạng thái, kể cả `SafetyRejected`).
Chỉ mục: `(FindingId, CreatedAt)`.

### 3.2 Cấu hình

`Moderation:AiFix` (options class theo mẫu `MinorRevisionOptions`):

| Khóa | Mặc định | Ràng buộc |
|---|---|---|
| `MaxAttemptsPerFinding` | 3 | 1..10 (kẹp giá trị, không ném lỗi) |
| `ExecutionBudgetSeconds` | 60 | 10..180 |

Một migration thêm bảng. Cập nhật `Database/ai_storytelling_platform.dbml`. Không cần seed.

## 4. Backend (Core)

### 4.1 API (người sáng tác, `CreatorPublicationController`, cùng nhóm route với `findings/{id}/response`)

- `POST /api/v1/creator/stories/{storyId}/findings/{findingId}/ai-suggestions` — tạo gợi ý. Không body.
- `GET  /api/v1/creator/stories/{storyId}/findings/{findingId}/ai-suggestions` — danh sách gợi ý của mục lỗi và
  `attemptsUsed`, `attemptsMax`.
- `POST /api/v1/creator/stories/{storyId}/ai-suggestions/{suggestionId}/apply` — áp dụng; body tùy chọn
  `{ "editedJson": {...} }` (bản người sáng tác chỉnh tay; thiếu thì dùng `SuggestedJson`).
- `POST /api/v1/creator/stories/{storyId}/ai-suggestions/{suggestionId}/discard` — bỏ qua.

DTO ra: `FindingSuggestionDto { id, findingId, partType, partId, status, original, suggested, explanation,
createdAt, appliedAt }`; `FindingSuggestionListDto { items, attemptsUsed, attemptsMax }`.

### 4.2 Tạo gợi ý (`ModerationFindingSuggestionService.CreateAsync`)

Điều kiện, kiểm theo thứ tự, mỗi lỗi ném mã riêng (thông điệp tiếng Việt trong `UserFacingMessages`):

1. Truyện thuộc người gọi; không bị khóa/xóa/trong thùng rác (`CreatorPublicationGuard.EnsureActiveAndUnlocked`) —
   quyền như các API Creator hiện có.
2. Mục lỗi thuộc truyện và nằm trong **vòng yêu cầu sửa mới nhất** (`ListLatestRoundAsync`), đơn ở trạng thái
   `ChangesRequested` → ngược lại `FINDING_NOT_EDITABLE` (mã Phần A).
3. `partType` thuộc 2.1 → ngược lại 400 `AI_FIX_PART_NOT_SUPPORTED`.
4. Chưa hết lượt → ngược lại 409 `AI_FIX_ATTEMPTS_EXHAUSTED`.
5. Không có gợi ý khác của cùng mục lỗi đang xử lý (khóa theo truyện qua `AcquireTransactionLockAsync`).

Xử lý:

1. Nội dung gốc lấy từ phiên bản bị yêu cầu sửa (`item.TargetVersionId ?? item.StoryVersionId`):
   - `scene_text`: văn bản cảnh (`partId` = cảnh); có `quote` thì chỉ đoạn trích, kèm hai câu liền kề làm ngữ cảnh.
     Nếu `quote` không còn nằm trong văn bản → 409 `AI_FIX_QUOTE_NOT_FOUND`.
   - `vocabulary`/`quiz`/`listening`: bản ghi theo `partId`.
   - `metadata`: tiêu đề và bài học.
2. Dựng `RewriteFragmentRequest` (mục 5.1) từ ghi chú của mục lỗi, `Severity`/`SafetyReasons`, độ tuổi, mức đọc, mức từ
   vựng, ngôn ngữ, ngữ cảnh truyện (tiêu đề, dàn ý).
3. Gọi `IAIStoryGenerationClient.RewriteFragmentAsync`. Lỗi AI/hết giờ → 502/503 theo mẫu các tính năng AI khác
   (`AI_FIX_UNAVAILABLE`), **không** tính một lượt.
4. Kiểm tra hình dạng và quy tắc của kết quả bằng đúng các validator đang dùng cho loại đó (độ dài, số đáp án câu
   đố, quy tắc tương tác nghe…). Sai hình dạng → coi như AI lỗi (như bước 3, không tính lượt).
5. Chạy `EvaluateContentSafetyAsync` trên nội dung gợi ý. Không đạt → lưu dòng `SafetyRejected` (**tính một lượt**),
   không trả `SuggestedJson`, trả thông điệp "AI chưa tạo được gợi ý phù hợp, hãy sửa tay".
6. Đạt → lưu `Ready`; audit log `ModerationFindingSuggestionCreated`.

### 4.3 Áp dụng (`ApplyAsync`)

Điều kiện: gợi ý thuộc truyện của người gọi, `Status = Ready`, mục lỗi còn trong vòng yêu cầu sửa mới nhất.

1. Phải có **bản sửa nháp** đang mở: bản hiện tại (`IsCurrent`) khác phiên bản bị yêu cầu sửa, chưa gửi duyệt và
   do người gọi sở hữu → ngược lại 409 `AI_FIX_REVISION_REQUIRED`.
2. **Ánh xạ** phần tương ứng trong bản sửa nháp (bản sửa chép nội dung sang dòng có id mới):
   - theo **thứ tự** trong phiên bản gốc → cùng thứ tự trong bản nháp (cảnh theo `SceneNo`, từ vựng/câu đố/tương tác
     theo thứ tự lưu hiện có); `metadata` là trường của chính bản nháp;
   - xác minh nội dung hiện tại của phần đó trong bản nháp **vẫn bằng `OriginalJson`** (với `scene_text` có quote:
     `quote` vẫn xuất hiện đúng một lần); khác → 409 `AI_FIX_TARGET_CHANGED` ("Phần này đã bị chỉnh sửa, hãy sửa tay").
3. Nội dung ghi = `editedJson` nếu có, ngược lại `SuggestedJson`. **`editedJson` đi qua đúng bước 4.2.4 và 4.2.5**
   (validator + kiểm tra an toàn) — người sáng tác không thể dùng nút này để lách an toàn.
4. Ghi vào bản nháp, `Status = Applied`, `AppliedVersionId`, `AppliedAt`; audit `ModerationFindingSuggestionApplied`.
5. Các thành phần học liệu phụ thuộc phần vừa đổi (ví dụ câu đố tham chiếu từ vựng, audio của cảnh) giữ cơ chế hiện
   có của bản sửa (media của văn bản đã sửa phải được sinh lại như khi sửa tay); phần C không tự sinh media.

`DiscardAsync`: `Ready → Discarded`; không hoàn lượt.

### 4.4 Bất biến an toàn

- Nội dung AI chỉ vào bản nháp qua `ApplyAsync`; bản nháp vẫn phải gửi duyệt lại và được người duyệt chấp thuận trước
  khi trẻ thấy. Phần C **không** đổi bất kỳ đường đọc nào của trẻ.
- Mọi nội dung ghi vào bản nháp (kể cả bản người sáng tác sửa tay trước khi áp dụng) phải qua kiểm tra an toàn.
- Gợi ý không đạt kiểm tra an toàn không bao giờ được trả về client.

## 5. Dịch vụ AI (`src/AI/StoryPlatform.AI.Api`)

### 5.1 Hợp đồng

`POST /api/ai/story-content/fragment-rewrite` trong `StoryContentGenerationController` (cùng nhóm `content/refine`).

Request `RewriteFragmentRequest` (trong `StoryPlatform.Contracts/AI/Requests`):

```json
{ "requestId": "…", "executionBudgetSeconds": 60, "snapshot": null,
  "partType": "scene_text|vocabulary|quiz|listening|metadata",
  "original": { },            // nội dung gốc đúng hình dạng cũ
  "quote": "…",               // chỉ scene_text, tùy chọn
  "instruction": "ghi chú của kiểm duyệt viên",
  "severity": "Minor|Safety", "safetyReasons": ["…"],
  "context": { "title": "…", "outline": {…}, "before": "…", "after": "…" },
  "ageBand": "…", "readingLevel": "…", "vocabularyLevel": "…", "language": "vi" }
```

Response `RewriteFragmentResponse`: `{ "replacement": { }, "explanation": "…", usage/model metadata như các response hiện có }`.
Với `scene_text` có `quote`, `replacement` là chuỗi thay cho đúng `quote`; Core tự ghép vào văn bản.

### 5.2 Hành vi

- Một prompt cho mỗi loại, theo mẫu `ListeningGenerationContract`; ràng buộc: giữ nguyên ý nghĩa và các phần không bị
  đánh dấu, đúng độ tuổi và mức đọc, loại bỏ đúng nội dung mà `instruction`/`safetyReasons` chỉ ra, trả đúng hình dạng
  của `original`.
- Phần prompt/endpoint nên được người phụ trách dịch vụ AI xem lại trước khi gộp (ghi trong PR).

## 6. Frontend

- Bảng "Việc cần sửa" của người sáng tác (`CreatorFindingsPanel`): mỗi mục lỗi loại hỗ trợ có nút **"AI gợi ý sửa"**
  kèm "Còn N/M lần"; không hiện cho `scene_image`, `scene_audio`, `cover`.
- Thẻ kết quả cạnh nhau (bản cũ, bản gợi ý) + câu giải thích + ba nút **Áp dụng**, **Sửa rồi áp dụng** (mở khung sửa
  chữ), **Bỏ qua**. Chưa có bản sửa nháp → Áp dụng khóa kèm "Hãy bấm Tạo bản chỉnh sửa trước".
- Dòng cố định: "Đây là gợi ý do AI tạo; bạn kiểm tra kỹ trước khi gửi duyệt lại."
- Thông báo cho các mã lỗi mới và trạng thái đang xử lý; lưu lịch sử gợi ý của mục lỗi (mở lại không tốn lượt).
- Tách component mới (thẻ gợi ý) để các file hiện có không vượt ~250 dòng; theo `src/AGENTS.md` (token màu, `.btn`,
  Dialog/toast, chữ Việt).

## 7. Kiểm thử

- Backend unit (`ModerationFindingSuggestionServiceTests`, harness danh sách như Phần A):
  - điều kiện tạo: đúng chủ truyện, vòng yêu cầu sửa mới nhất, loại phần hỗ trợ/không hỗ trợ, truyện bị khóa;
  - giới hạn lượt (3), `SafetyRejected` vẫn tính lượt, lỗi AI/sai hình dạng không tính lượt;
  - `quote` không còn khớp; áp dụng cho từng loại phần (`scene_text` có/không quote, vocabulary, quiz, listening,
    metadata); không có bản nháp → `AI_FIX_REVISION_REQUIRED`; nội dung bản nháp đã đổi → `AI_FIX_TARGET_CHANGED`;
  - `editedJson` bị kiểm tra an toàn/validator; người sáng tác khác bị chặn; gợi ý đã `Applied`/`Discarded` không áp
    dụng lại.
- Test model/migration; `UserFacingMessagesTests` cho các mã mới.
- Dịch vụ AI: test endpoint (hình dạng request/response, từng loại phần) theo mẫu test hiện có của controller AI.
- Frontend unit: nút theo loại phần, thẻ so sánh, khóa Áp dụng khi chưa có bản nháp, đếm lượt, các trạng thái lỗi.
- Cập nhật `docs/api/moderation-findings-api-test-guide.html` (dữ liệu, theo CLAUDE.md §13).

## 8. Mã lỗi mới

`AI_FIX_PART_NOT_SUPPORTED`, `AI_FIX_ATTEMPTS_EXHAUSTED`, `AI_FIX_QUOTE_NOT_FOUND`, `AI_FIX_UNAVAILABLE`,
`AI_FIX_REVISION_REQUIRED`, `AI_FIX_TARGET_CHANGED`, `AI_FIX_SAFETY_REJECTED` (dùng cho thông điệp của dòng
`SafetyRejected`). Mỗi mã có thông điệp tiếng Việt trong `UserFacingMessages`, ném theo mẫu
`new BadRequestException(code, code)` / `ConflictException(code)`.

## 9. Điều chỉnh sau khi đối chiếu code (2026-12-21, khi lập kế hoạch)

Các điểm dưới đây **thay thế** phần tương ứng ở mục 3–4; chi tiết thực thi nằm trong
`docs/superpowers/plans/2026-12-21-moderation-ai-fix.md` (mục "Quyết định / sai lệch giữa spec và code").

1. **Cảnh không có trong bản sửa nháp.** `CreateRevisionAsync` chép nội dung, từ vựng, câu đố và tương tác nghe, nhưng
   không chép `StoryScene`. Vì vậy `scene_text` được coi là một vùng văn bản trong `StoryVersion.Content`: đoạn cần sửa
   là đúng `quote` (so khớp chịu được khác biệt khoảng trắng) hoặc toàn bộ văn bản cảnh của phiên bản mà kiểm duyệt
   viên đã xem. Khi áp dụng, đoạn đó phải xuất hiện **đúng một lần** trong `Content` của bản nháp: không có →
   `AI_FIX_TARGET_CHANGED`; nhiều hơn một → `AI_FIX_QUOTE_NOT_FOUND`. Nếu bản nháp đã có `StoryScene` thì trả
   `AI_FIX_TARGET_CHANGED` (sửa tay).
2. **Sửa tại chỗ bản nháp, không tạo `StoryVersion` mới** (theo tiền lệ `ProposalService`): `AppliedVersionId` là id của
   bản nháp; không gửi duyệt, không đụng kết quả duyệt của kiểm duyệt viên.
3. **Điều kiện "bản nháp đang mở"**: bản `IsCurrent` khác phiên bản bị yêu cầu sửa, `ReviewStatus == None`,
   `ReviewSubmittedAt == null`, chưa có `PublicStoryReview` cho bản đó; kiểm ở cả lúc tạo và lúc áp dụng.
4. **Tương tác nghe**: AI chỉ sửa các trường chữ (prompt, hint, explanation, targetLabel, các feedback, chữ/feedback/
   counterpoint của lựa chọn). Số lựa chọn, thứ tự, mỏ neo, loại và đáp án đúng giữ nguyên; media của phần đổi bị
   thu hồi sau khi ghi.
5. **Đếm lượt**: lượt dùng = số dòng đã lưu (kể cả `Discarded`, `SafetyRejected`); AI lỗi/không khả dụng/sai hình dạng
   không lưu dòng nên không tốn lượt. Quy trình: kiểm trước → gọi AI ngoài transaction → đếm lại và ghi trong khóa truyện.
6. **An toàn**: lúc tạo kiểm danh sách từ cấm + `EvaluateContentSafetyAsync` (ngưỡng
   `CreatorAuthoringOptions.GenerationSafetyScoreThreshold`); lúc áp dụng luôn kiểm từ cấm, và chạy lại điểm an toàn AI
   khi `editedJson` khác bản đã lưu.
7. **Mã trạng thái HTTP**: `AI_FIX_PART_NOT_SUPPORTED` 400; `AI_FIX_ATTEMPTS_EXHAUSTED`, `AI_FIX_QUOTE_NOT_FOUND`,
   `AI_FIX_REVISION_REQUIRED`, `AI_FIX_TARGET_CHANGED`, `AI_FIX_SAFETY_REJECTED` 409; `AI_FIX_UNAVAILABLE` 503.
8. **Nhật ký kiểm toán vẫn bắt buộc** (mục 4.2 bước 6 và 4.3 bước 4: `ModerationFindingSuggestionCreated`,
   `ModerationFindingSuggestionApplied`): kế hoạch phải ghi nhật ký qua `IAuditLogWriter`; nếu kế hoạch thiếu, người
   thực thi bổ sung theo spec.
