# Giới hạn số lần sinh lại học liệu cho mỗi truyện

Ngày: 2026-12-20. Trạng thái: **đã duyệt, đã code ngày 2026-12-20** (Claude code theo yêu cầu của người dùng); chưa deploy. Ảnh hưởng: Backend (Core API, có 1 migration) và Frontend. Không đổi AI API.

## 1. Lý do

Sau khi truyện tạo xong, người dùng bấm "Sinh lại" từ vựng, câu hỏi và tương tác nghe không giới hạn. Các lần này không trừ lượt và không tính vào ngân sách 250.000 token, nên chỉ có giới hạn tốc độ (mặc định 20 yêu cầu mỗi phút) chặn lại.

Số đo trên prod ngày 2026-12-20:

| | Token |
|---|---|
| Một lần sinh lại một loại tương tác nghe | khoảng 7.000–8.500 (suy ra từ tổng token và số lần bấm) |
| Câu hỏi, cả ngày, có 1 truyện hoàn thành | 65.191 |
| Từ vựng, cả ngày, có 1 truyện hoàn thành | 18.953 |
| Truyện dùng nhiều nhất sau nhiều lần bấm thử | 382.082, gấp 1,5 lần ngân sách một lượt |

Hệ thống đã có giới hạn sinh lại cho dàn ý (3), ảnh (3) và audio (2), admin chỉnh được trong "Cài đặt tạo truyện AI" → "Sinh lại". Học liệu là phần còn thiếu.

## 2. Mục tiêu, không làm, phản mục tiêu

**Mục tiêu**
- Mỗi phần học liệu của một truyện có số lần sinh lại tối đa, admin chỉnh được.
- Người dùng thấy còn bao nhiêu lần trước khi bấm.

**Không làm**
- Không giới hạn "Sửa đoạn bằng AI". Đây là sửa nội dung, không phải sinh lại; nếu cần thì làm việc riêng.
- Không cho mua thêm lần sinh lại, không trừ lượt, không tính vào ngân sách token.
- Không đổi giới hạn dàn ý, ảnh, audio. Không đổi giới hạn tốc độ.
- Không tính ngược các lần đã bấm trước khi triển khai: mọi truyện bắt đầu từ 0.

**Phản mục tiêu**
- Không để truyện bị kẹt: hết lần sinh lại thì vẫn phải tạo được phần thiếu hoặc lỗi thời để duyệt truyện.
- Không nới bước kiểm duyệt hay bước người dùng xác nhận.

## 3. Phương án

| Phương án | Ưu | Nhược |
|---|---|---|
| **A. Đếm riêng từng phần, một mức chung (đề xuất)** | Giống cách dàn ý, ảnh, audio đang làm; mỗi nút hiện đúng số lần của nó; sinh lại nhiều lần một phần không làm hết lần của phần khác | Cần bảng mới để đếm |
| B. Một bộ đếm chung cho cả truyện | Một con số | Câu hỏi tốn nhiều token hơn hẳn một tương tác nghe mà vẫn tính như nhau; người dùng khó hiểu vì sao nút khác bị khóa |
| C. Trần token cho mỗi truyện | Sát chi phí nhất | Người dùng không đoán được còn bấm được mấy lần; một lần bấm có thể vượt trần giữa chừng |

Không đếm được từ dữ liệu hiện có: đề xuất chỉ nằm trong cache, còn sổ token ghi theo từng lần gọi AI (một lần bấm câu hỏi gọi AI ít nhất 2–3 lần).

Với mức mặc định 3 và bộ 5 tương tác nghe, phần sinh lại thành công của một truyện tối đa khoảng 3×19.000 + 3×65.000 + 15×8.500 ≈ 380.000 token. Đây là ước tính trên, vì số của từ vựng và câu hỏi là tổng cả ngày. Admin có thể hạ mức nếu thấy cao.

## 4. Quy tắc

### 4.1 Phần được đếm

| Phần | Khóa đếm (`Part`, `TargetAge`) | Tên trong thông báo |
|---|---|---|
| Từ vựng | `vocabulary`, null | từ vựng |
| Câu hỏi đọc hiểu | `quiz`, null | câu hỏi đọc hiểu |
| Từng loại tương tác nghe, theo tuổi | `listening:<Type>`, tuổi | tương tác “<tên tiếng Việt của loại>” |

Mức tối đa là `LearningRegenerationLimit`, mặc định **3**, từ 0 đến 20 (dùng lại `MaxRegenerationLimit`). Đếm theo truyện: sửa truyện ra phiên bản mới **không** đặt lại bộ đếm. Áp dụng như nhau cho phụ huynh và nhà sáng tạo.

### 4.2 Khi nào tính một lần

| Thao tác | Có tính? |
|---|---|
| "Sinh lại" ở màn duyệt (ra đề xuất để xem trước) | **Luôn tính**, kể cả khi phần đó đang lỗi thời, và kể cả khi sau đó bấm "Bỏ đề xuất" |
| "Tạo học liệu còn thiếu" cho phần thiếu hoặc lỗi | Không tính, không bị chặn |
| `artifacts/generate` cho phần đang có và hợp lệ | Tính |
| Nút tạo ở truyện tự viết của nhà sáng tạo, phần chưa có, dưới mức tối thiểu hoặc lỗi thời | Không tính, không bị chặn |
| Nút tạo ở truyện tự viết, phần đang có và hợp lệ | Tính |
| AI lỗi, kết quả không đạt, hết thời gian, người dùng ngắt giữa chừng | Không tính, giống dàn ý và ảnh |

Lý do tách hai nhóm: thao tác tạo phần thiếu **lưu thẳng**, nên xong là phần đó hết thiếu và lần sau sẽ được tính. Đề xuất thì không lưu; nếu cho miễn phí khi lỗi thời, người dùng có thể bấm rồi bỏ mãi.

"Thiếu hoặc lỗi" dùng đúng quy tắc đang có:
- Màn duyệt: từ vựng hoặc câu hỏi có 0 mục; tương tác nghe theo `InspectMissingAsync`.
- Truyện tự viết: từ vựng và câu hỏi theo cờ `Valid` mà gói học liệu đang trả (dưới 5 từ, dưới 3 câu hỏi, từ không còn trong truyện hoặc lỗi khác đều là "không hợp lệ"); tương tác nghe chưa có hoặc có lỗi theo `ListeningInteractionGenerator.InspectAsync`.

### 4.3 Hết lần

- Trả **409**, thông báo dùng lại `StoryRegenerationLimits.EnsureAvailable`: `REGENERATION_LIMIT_REACHED: đã dùng hết 3 lần sinh lại từ vựng miễn phí của truyện này.`
- Kiểm tra **sau** quyền, phiên bản và trạng thái truyện, **trước** khi gọi AI và trước khi giữ lượt.
- `artifacts/generate` yêu cầu nhiều phần: giữ chỗ cho tất cả phần cần tính trước khi gọi AI. Có một phần hết lần thì trả 409 cho cả yêu cầu, không tạo phần nào và không giữ chỗ phần nào.

### 4.4 Hai yêu cầu cùng lúc

Mỗi lần tính có một dòng với trạng thái `Running`, `Succeeded` hoặc `Failed`.

1. **Giữ chỗ:** trong transaction ngắn có `AcquireTransactionLockAsync(storyId)`, đếm số dòng `Succeeded` cộng số dòng `Running` tạo trong **5 phút** gần nhất. Còn lần thì thêm dòng `Running`.
2. **Gọi AI** ngoài transaction.
3. **Kết thúc:** tạo đề xuất hoặc lưu xong thì đổi sang `Succeeded`; mọi lỗi khác đổi sang `Failed`.

Bước 3 dùng `CancellationToken.None` để người dùng đóng trang vẫn ghi được. Máy chủ tắt giữa chừng thì dòng `Running` tự hết hiệu lực sau 5 phút. Con số này dài hơn hạn chờ 85 giây của từ vựng và câu hỏi.

Không ghi được `Succeeded` thì ghi cảnh báo vào log và vẫn trả kết quả cho người dùng; không làm mất kết quả AI vì lỗi của bộ đếm.

## 5. Thay đổi Backend

**Domain**
- `PlanSettings.LearningRegenerationLimit`, mặc định 3.
- Entity mới `StoryLearningRegeneration : BaseEntity` gồm `StoryId`, `UserId`, `Part` (tối đa 64 ký tự), `TargetAge` (null được), `Status`.
- Enum mới `LearningRegenerationStatus { Running, Succeeded, Failed }`.

**Infrastructure**
- Bảng `story_learning_regenerations`: khóa ngoại tới truyện, xóa hẳn truyện thì xóa theo; chỉ mục `(StoryId, Part, TargetAge)`; enum lưu theo cách các bảng khác đang lưu.
- Cột `LearningRegenerationLimit` có `HasDefaultValue(3).HasSentinel(3)`, để admin đặt được mức 0.
- Một migration cho cả bảng và cột. Không sửa hay xóa dữ liệu cũ.

**Application**
- `ILearningRegenerationLedger` và bản triển khai, đăng ký Scoped:
  - `ReserveAsync(storyId, userId, parts, ct)`: làm bước giữ chỗ ở 4.4, trả mã các dòng đã giữ, hết lần thì ném 409.
  - `CompleteAsync(ids, succeeded)`.
  - `GetUsageAsync(storyId, ct)`: số đã dùng theo từng phần và mức tối đa.
  - Bản triển khai chạy trong DI scope riêng như `StoryAiTokenRecorder`, để không dính transaction hoặc thực thể đang theo dõi của nơi gọi.
- `StoryReviewService`: bọc `CreateVocabularyProposalAsync`, `CreateQuizProposalAsync`, `CreateListeningProposalAsync`. Không bọc `CreateProposalAsync` (sửa đoạn).
- `LearningArtifactService.GenerateArtifactsAsync`: xác định phần đang hợp lệ rồi giữ chỗ. Đường `MissingListeningOnly = true` không giữ chỗ cho tương tác nghe.
- `CreatorManualLearningService`: bọc ba hàm tạo, chỉ khi phần đó đang có và hợp lệ. Giữ chỗ trước `AdmitAndHoldAsync`; nếu `AdmitAndHoldAsync` ném lỗi thì cũng đổi sang `Failed`.
- `PlanSettingsDto` thêm `LearningRegenerationLimit`. `UpdatePlanSettingsRequestDto` thêm cùng tên, kiểu `int?`, bỏ trống thì giữ giá trị cũ. `Validate` kiểm 0–20 với thông báo đang dùng. Nhật ký thao tác tự có trường mới.

**DTO trả về** (chỉ thêm trường)
- `VocabularyReviewDto.Regeneration`, `QuizReviewDto.Regeneration`: `RegenerationCounterDto?`.
- `ListeningReviewDto.Regenerations`: danh sách `{ type, targetAge, used, limit, remaining }` cho mọi loại trong kế hoạch.
- Gói học liệu truyện tự viết trả các bộ đếm tương ứng.
- API xem trước công khai (`CommunityLearningPreviewDto`) để các trường này là null.

## 6. Thay đổi Frontend

- Nút "Sinh lại" và "Sinh lại bằng AI" hiện số còn lại: `Sinh lại (còn 2)`. Không có bộ đếm (Backend cũ) thì hiện như hiện nay.
- Còn 0: khóa nút, kèm chữ ngay cạnh: "Đã hết lần sinh lại phần này." Không chỉ dùng `title`, vì điện thoại không rê chuột được. Nút "Sửa", "Thêm từ" và "Chỉnh sửa" vẫn dùng được.
- Khung "Chưa thể xác nhận" ở tab "Khi nghe": loại còn 0 lần thì không hiện nút sinh lại mà ghi "Hãy bấm “Tạo học liệu còn thiếu” để tạo lại phần này."
- Truyện tự viết: phần thiếu hoặc "Cần sinh lại" thì nút vẫn bấm được dù còn 0.
- Sau khi tạo đề xuất, số còn lại phải giảm ngay, kể cả khi người dùng bỏ đề xuất.
- Lỗi 409 đi qua `regenerationMessage` để bỏ mã lỗi.
- "Cài đặt tạo truyện AI" → "Sinh lại": thêm ô **"Học liệu (lần mỗi phần) *"**, từ 0 đến 20.

## 7. File dự kiến

| Repo | Tạo | Sửa |
|---|---|---|
| Backend | Entity, enum, cấu hình EF, ledger và interface, migration, file test | `PlanSettings`, `PlanSettingsConfiguration`, `PlanSettingsDtos`, `PlanSettingsService`, `ReviewDtos`, DTO gói truyện tự viết, `StoryReviewService` (hai file), `LearningArtifactService`, `CreatorManualLearningService`, đăng ký DI, `docs/API_FRONTEND_ACTOR_FLOWS.md` |
| Frontend | Không | `planSettings.ts`, `aiStory.ts`, type truyện tự viết, `planSettingsDraft.ts`, `PlanRegenerationSection.tsx`, `StoryAiSettingsDialog.tsx`, `auditLabels.ts`, `VocabularyPanel.tsx`, `ReviewGate.tsx`, `ListeningPanel.tsx`, `CreatorManualLearningPanel.tsx`, `useStoryReview.ts`, các test liên quan |

**Bổ sung khi code:**
- `Database/Seed` thêm file seed cho bảng mới, vì `SeedDataAlignmentTests` bắt mọi bảng phải có seed.
- Nút "AI tạo lại" trong hộp "Sửa học liệu" (`ReviewTools.tsx`) cũng tạo đề xuất nên cũng hiện số còn lại và bị khóa khi hết.
- `auditLabels.ts` không cần sửa: file này không có nhãn theo từng trường cài đặt.
- `GetUsageAsync` đọc bằng unit of work của nơi gọi, không mở scope riêng, vì có lúc nơi gọi đang mở transaction.

## 8. Trường hợp biên

- Admin hạ mức từ 5 xuống 2 khi truyện đã dùng 4: còn 0, không âm.
- Mức 0: không sinh lại được, nhưng tạo phần thiếu vẫn chạy.
- Hết lần, rồi sửa truyện làm tương tác nghe lỗi thời: "Sinh lại" bị khóa, "Tạo học liệu còn thiếu" tạo được, truyện duyệt được.
- Loại nghe bị AI làm hỏng ở "Tạo học liệu còn thiếu" (`listeningFailed`): không tính, bấm lại được.
- Phụ huynh và nhà sáng tạo dùng cùng đường API: bộ đếm theo truyện, không theo người.

**Kẽ hở chấp nhận được:** xóa hết từ vựng hoặc sửa một câu rồi tạo phần thiếu thì không bị tính. Mỗi lần như vậy phải tự sửa truyện, và giới hạn tốc độ vẫn áp dụng. Chặn kẽ hở này sẽ làm kẹt truyện của người dùng thật. Tương tự, lần AI lỗi vẫn tốn token dù không tính.

## 9. Test

**Backend**
1. Ba lần đề xuất từ vựng thành công, lần thứ tư trả 409 và AI **không** được gọi. Tương tự cho câu hỏi.
2. Hết lần `CauseEffect` tuổi 8 không ảnh hưởng `InferenceQuestion` tuổi 8 hay `CauseEffect` tuổi khác.
3. AI lỗi, `_VALIDATION_FAILED` và người dùng ngắt: số đã dùng không tăng.
4. Bỏ đề xuất: số đã dùng giữ nguyên.
5. Còn 1 lần, hai yêu cầu cùng lúc: đúng một yêu cầu qua (test tích hợp có khóa thật).
6. Dòng `Running` cũ hơn 5 phút không tính; mới hơn thì tính.
7. Hết lần và tương tác nghe lỗi thời: `MissingListeningOnly` vẫn tạo, không thêm dòng nào.
8. `artifacts/generate` với từ vựng đang có thì tính; với 0 từ thì không. Một phần hết lần thì cả yêu cầu 409 và không phần nào bị giữ chỗ.
9. Truyện tự viết: lần tạo đầu không tính, lần sau tính; hết lần thì 409 trước khi giữ lượt.
10. Sửa truyện ra phiên bản mới: bộ đếm không đặt lại.
11. Cấu hình: lưu được 0 và 20; 21 và -1 trả 400; bỏ trống giữ giá trị cũ.
12. Người không có quyền: vẫn nhận lỗi quyền như cũ, không lộ bộ đếm.

**Frontend**
1. Nút hiện đúng số còn lại; còn 0 thì khóa và có chữ giải thích.
2. Không có bộ đếm thì giao diện như cũ.
3. Khung cảnh báo chuyển sang hướng dẫn "Tạo học liệu còn thiếu" khi còn 0.
4. Bỏ đề xuất xong, số còn lại vẫn đã giảm.
5. Màn cài đặt lưu và gửi đúng trường mới.

**Lệnh:** `dotnet build StoryPlatform.slnx`, toàn bộ test Backend; `npm run build`, toàn bộ test và eslint Frontend. Không sửa kỳ vọng của test cũ để cho pass; test cũ hỏng thì dừng và báo.

## 10. Triển khai và kiểm trên prod

Deploy **Backend trước, Frontend sau**. Frontend cũ vẫn chạy với Backend mới, chỉ thấy thông báo khi hết lần. Migration chỉ thêm bảng và cột.

Sau khi deploy: admin tạm đặt mức 1, thử trên một truyện test: sinh lại một lần, kiểm nút khóa, sửa một câu rồi tạo phần thiếu, sau đó đặt lại mức 3. Trong lúc đó mức 1 áp cho mọi người dùng, nên làm nhanh và vào lúc ít người dùng.
