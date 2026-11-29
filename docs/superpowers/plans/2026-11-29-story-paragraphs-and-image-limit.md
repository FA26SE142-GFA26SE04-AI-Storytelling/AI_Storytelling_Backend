# Tự chia đủ số đoạn cho truyện có tương tác và giới hạn ảnh — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Truyện do AI sinh ở chế độ có tương tác luôn có ít nhất 6 đoạn (đủ 5 chỗ neo cho một bộ 5 tương tác của một tuổi) mà **không gọi AI sinh lại**: code tự chia đoạn ngay sau khi AI viết xong. Việc đó không làm tăng số ảnh: mỗi cảnh bị cắt vì tương tác chỉ có một ảnh.

**Architecture:** (1) Một hàm thuần `StoryParagraphSplitter.EnsureMinimum` chèn dòng trống tại ranh giới câu cho tới khi đủ số đoạn; nó chạy trên `StoryContentDto` đầu vào của vòng kiểm chất lượng trong `ContentGenerationService`, trước `Evaluate` và trước khi lưu, nên chữ không đổi và không có cổng kiểm mới. (2) Lời nhắc viết truyện thêm một dòng "viết 6 đến 8 đoạn" để AI chia tốt ngay lần đầu; hàm tự chia chỉ là lưới an toàn. (3) Bước lập tranh nhận giới hạn số tranh mỗi cảnh; truyện có tương tác dùng 1 tranh (bỏ luôn lần gọi lập tranh nhiều tranh).

**Tech Stack:** .NET 10, xUnit; dịch vụ AI (`StoryPlatform.AI.*`) và Core dùng chung `StoryPlatform.Contracts`.

**Spec:** Quyết định của người dùng (29/11/2026): ép đủ số đoạn lúc viết truyện kèm giới hạn ảnh, và **tự chia luôn bằng code thay vì kiểm duyệt rồi gọi AI sinh lại**. Nguồn vấn đề: số tương tác tối đa của một tuổi = số đoạn − 1 (`ListeningInteractionPlanner`, `slots = blocks.Count - 1`).

## Global Constraints

- Nội dung truyện cho bé vẫn phải qua người duyệt; người duyệt thấy đúng văn bản đã chia. Không bỏ cổng an toàn, độ dễ đọc, độ dài hiện có.
- Hàm tự chia **không đổi chữ**: chỉ thay khoảng trắng tại điểm cắt bằng dòng trống. Số từ, số câu, độ dễ đọc giữ nguyên.
- Chỉ áp dụng cho truyện sinh mới và sinh lại ở chế độ học do AI sinh. Truyện chỉ-đọc (`ReadingMediaOnly`), truyện có sẵn, truyện viết tay/nhập: không đụng. Truyện đã lưu và đã duyệt: không đổi.
- Số đoạn tối thiểu **6**, tối đa **8**. Hàm không cắt giữa một câu, không cắt giữa câu thoại có ngoặc kép, mỗi đoạn sau khi cắt có ít nhất 2 câu khi có thể.
- Không thêm dependency. Trường mới của hợp đồng AI có giá trị mặc định tương thích ngược.
- Tin nhắn và thông báo cho người dùng bằng tiếng Việt; mã lỗi, định danh bằng tiếng Anh.

---

## File Structure

| File | Việc |
|---|---|
| `src/Core/StoryPlatform.Application/Features/ListeningInteractions/Services/ListeningInteractionPlanner.cs` | MODIFY: hằng số `FullSetBlockCount = 6`, `MaxBlockCount = 8` |
| `src/Core/StoryPlatform.Application/Features/ContentGeneration/Quality/StoryParagraphSplitter.cs` | **CREATE (cần bạn duyệt)**: hàm thuần chia đoạn tại ranh giới câu |
| `src/Shared/StoryPlatform.Contracts/AI/Models/GenerationConstraintsDto.cs` | MODIFY: `MinimumParagraphs`, `MaximumParagraphs` (mặc định 0) |
| `src/AI/StoryPlatform.AI.Application/ContentGeneration/ContentWritingPrompt.cs` | MODIFY: dòng nhắc số đoạn |
| `src/Core/StoryPlatform.Application/Features/ContentGeneration/Services/ContentGenerationService.cs` | MODIFY: gọi hàm chia và truyền ràng buộc |
| `src/Core/StoryPlatform.Application/Features/MediaGeneration/Models/MediaGenerationModels.cs`, `Interfaces/IMediaGenerationServices.cs`, `Services/MediaGenerationService.cs`, `src/Core/StoryPlatform.Infrastructure/AI/GeminiIllustrationBeatPlanner.cs` | MODIFY: giới hạn số tranh mỗi cảnh |
| Tests trong `tests/StoryPlatform.UnitTests` | MODIFY file có sẵn; thêm `Features/ContentGeneration/StoryParagraphSplitterTests.cs` (**mới, cần bạn duyệt**) |

**File mới cần duyệt (CLAUDE.md mục 3):**
- `src/Core/StoryPlatform.Application/Features/ContentGeneration/Quality/StoryParagraphSplitter.cs` — chứa hàm thuần `EnsureMinimum`; cần để gom logic chia đoạn vào một chỗ dễ test, đặt cạnh `CanonicalStoryContent` vì cùng làm việc trên cách nối văn bản chuẩn.
- `tests/StoryPlatform.UnitTests/Features/ContentGeneration/StoryParagraphSplitterTests.cs` — test của hàm trên theo mẫu các test hàm thuần có sẵn (ví dụ `Age10PureFunctionsTests`).

---

### Task 1: Hàm tự chia đoạn

**Việc này làm gì (nói dễ hiểu):**
Một bộ 5 tương tác cần ít nhất 6 đoạn (đoạn cuối không gắn được tương tác). Khi AI viết truyện ít hơn 6 đoạn, code tự chia các đoạn dài thành đoạn nhỏ tại chỗ hết câu cho tới khi đủ 6, thay vì bắt AI viết lại. Chữ của truyện không đổi, chỉ có thêm chỗ xuống dòng.

**Cần thêm / còn thiếu:**
- Đã có: `StoryBlockParser` (đoạn = khối cách nhau dòng trống; nội dung chuẩn do `CanonicalStoryContent.Render` nối các section bằng dòng trống, tiêu đề section nối bằng một dòng mới), `SentenceSplitter.Split` (tách câu, giữ nguyên câu thoại có ngoặc kép), `ListeningInteractionPlanner` tính số chỗ neo.
- Cần thêm: hằng số `ListeningInteractionPlanner.FullSetBlockCount = 6` và `MaxBlockCount = 8`; hàm `StoryParagraphSplitter.EnsureMinimum(StoryContentDto story, int minimum, int maximum)` trả về `StoryContentDto` mới. Thuật toán: đếm khối bằng `StoryBlockParser` trên `CanonicalStoryContent.Render(story)`; khi còn thiếu, chọn khối dài nhất (theo số từ) có từ 4 câu trở lên (nếu không có thì khối có từ 2 câu), tìm điểm cắt ở cuối câu gần giữa khối nhất sao cho mỗi vế có ít nhất 2 câu (hoặc 1 câu nếu không thể), cắt bằng cách thay khoảng trắng giữa hai câu bằng `"\n\n"` trong `Content` của section chứa khối đó; lặp lại tới khi đủ `minimum` hoặc không còn điểm cắt. Không cắt khi sau cắt vượt `maximum`. Tìm vị trí câu bằng offset trong chuỗi gốc (không nối lại các câu đã tách) để giữ nguyên từng ký tự.
- Còn thiếu / ngoài phạm vi: không gộp đoạn khi quá nhiều (tối đa chỉ được dùng để dừng cắt); không dùng AI để chọn điểm cắt; truyện ít hơn 6 câu không chia đủ được (giữ nguyên, bộ tương tác tự giảm số lượng như hiện nay).

**Files:** Create `StoryParagraphSplitter.cs` và `StoryParagraphSplitterTests.cs` (cần bạn duyệt); modify `ListeningInteractionPlanner.cs`.

**Interfaces:**
- Produces: `const int ListeningInteractionPlanner.FullSetBlockCount = 6`, `MaxBlockCount = 8`; `static StoryContentDto StoryParagraphSplitter.EnsureMinimum(StoryContentDto story, int minimum, int maximum)`.

- [ ] **Step 1:** Viết test: truyện 4 đoạn dài (nhiều câu) + `minimum = 6` → đúng 6 khối sau khi chia, từ ghép lại bỏ khoảng trắng giống hệt bản gốc, số từ không đổi; truyện đã có 6 đoạn → trả về y nguyên (cùng nội dung); truyện 9 đoạn → không đổi; câu thoại có ngoặc kép không bị cắt đôi; đoạn chỉ có 1 câu không bị cắt; section có tiêu đề: tiêu đề vẫn dính với đoạn đầu; truyện quá ít câu → không lỗi, trả về số đoạn tối đa chia được; chạy hai lần cho cùng kết quả (idempotent); `Render` của kết quả có đúng `minimum` khối theo `StoryBlockParser`.
- [ ] **Step 2:** Chạy test, thấy thất bại.
- [ ] **Step 3:** Thêm hằng số và hàm chia.
- [ ] **Step 4:** Chạy test, thấy đạt; chạy nhóm test `Listening` và `ContentGeneration` để chắc không vỡ chỗ cũ.

---

### Task 2: Lời nhắc viết truyện (dịch vụ AI)

**Việc này làm gì (nói dễ hiểu):**
Bảo AI chia đoạn đủ ngay từ đầu để chỗ cắt tự nhiên hơn chỗ máy cắt. Hàm tự chia ở Task 1 chỉ cứu khi AI vẫn thiếu.

**Cần thêm / còn thiếu:**
- Đã có: `ContentWritingPrompt.Append` thêm dòng về số từ, đoạn mở đầu/phát triển/kết, độ dễ đọc, và phản hồi sửa.
- Cần thêm: trường `MinimumParagraphs`, `MaximumParagraphs` (mặc định 0) trong `GenerationConstraintsDto`; khi `MinimumParagraphs > 0` thêm dòng: "Write between {min} and {max} paragraphs in storySections[].content. Separate paragraphs with a blank line, either inside a section or by splitting sections. Each paragraph is about {target / min} lexical units and ends with a complete small moment. Do not use headings to reach the count."
- Còn thiếu / ngoài phạm vi: không thêm cổng kiểm hay phản hồi sửa số đoạn (đã thay bằng hàm tự chia); `RuleBasedStoryEvaluationService` của dịch vụ AI không đổi.

**Files:** Modify `GenerationConstraintsDto.cs`, `ContentWritingPrompt.cs`; test `ContentWritingPromptTests` (file có sẵn nếu có, nếu không dùng test của handler viết nội dung).

**Interfaces:**
- Produces: `GenerationConstraintsDto.MinimumParagraphs/MaximumParagraphs`.

- [ ] **Step 1:** Viết test: constraints có `MinimumParagraphs = 6, MaximumParagraphs = 8` → prompt chứa câu nhắc số đoạn; không có → prompt không đổi so với trước (snapshot test hiện có vẫn đạt).
- [ ] **Step 2:** Chạy test, thấy thất bại. **Step 3:** Thêm trường và dòng nhắc. **Step 4:** Chạy test AI unit và integration, thấy đạt.

---

### Task 3: Nối vào luồng sinh nội dung (Core)

**Việc này làm gì (nói dễ hiểu):**
Chỉ bật việc ép số đoạn cho truyện thật sự có tương tác (chế độ học, do AI sinh). Truyện chỉ-đọc không bị ảnh hưởng. Mọi lần AI trả truyện (lần đầu, sau khi sửa độ dài hoặc độ dễ đọc, sửa chữa) đều được chia đủ đoạn trước khi chấm chất lượng và lưu.

**Cần thêm / còn thiếu:**
- Đã có: `ContentGenerationService` lấy `storyContent` từ AI (dòng ~454, nhánh sửa dòng ~445, nhánh bản nháp đã lưu dòng ~460) rồi vào vòng `for (;;)` bắt đầu bằng `_qualityEvaluator.Evaluate(storyContent, ...)` (dòng ~471); biết `story.OutputMode` (dòng ~130 `readingMediaOnly`) và dựng ràng buộc gửi AI (dòng ~1024).
- Cần thêm: ngay đầu mỗi vòng, trước `Evaluate`, nếu truyện là `Source == Ai` và `OutputMode == Learning` thì `storyContent = StoryParagraphSplitter.EnsureMinimum(storyContent, FullSetBlockCount, MaxBlockCount)`; ghi log mức Information khi đã chia (kèm số đoạn trước và sau, không ghi nội dung); đặt `MinimumParagraphs = FullSetBlockCount`, `MaximumParagraphs = MaxBlockCount` vào ràng buộc gửi AI cho truyện Learning.
- Còn thiếu / ngoài phạm vi: cần xác nhận khi làm cách lấy `story.OutputMode` tại điểm gắn (đọc từ `handoff` hay nạp lại `Story`); bản nháp đã lưu từ trước (persisted candidate) vẫn được chia nhưng vì hàm idempotent nên không đổi nếu đã đủ.

**Files:** Modify `ContentGenerationService.cs`; test `ContentGenerationServiceTests`/`Phase1To4SequentialWorkflowTests` (file có sẵn).

**Interfaces:**
- Consumes: Task 1 (hàm chia, hằng số) và Task 2 (trường ràng buộc).

- [ ] **Step 1:** Viết test: truyện Learning, AI giả trả 4 đoạn → nội dung lưu có 6 khối, chữ không đổi, không gọi thêm lượt AI để sửa số đoạn; truyện `ReadingMediaOnly` 4 đoạn → giữ 4 đoạn; AI giả trả 3 đoạn quá ít câu → không lỗi; ràng buộc gửi AI có `MinimumParagraphs = 6` chỉ với truyện Learning.
- [ ] **Step 2:** Chạy test, thấy thất bại. **Step 3:** Gắn hàm chia vào đầu vòng kiểm và truyền ràng buộc. **Step 4:** Chạy test, thấy đạt; chạy `Phase1To4SequentialWorkflowTests`.

---

### Task 4: Giới hạn ảnh — một ảnh cho cảnh bị cắt vì tương tác

**Việc này làm gì (nói dễ hiểu):**
Khi truyện có tương tác, hệ thống cắt cảnh sau mỗi đoạn có tương tác, nên số cảnh tăng khi truyện có nhiều đoạn hơn. Để không tăng thêm tiền ảnh, mỗi cảnh chỉ vẽ một tranh thay vì tối đa ba. Làm vậy cũng bỏ luôn lần gọi AI "lập 1 đến 3 tranh" cho từng cảnh.

**Cần thêm / còn thiếu:**
- Đã có: `GetOrCreateBeatsAsync` (`MediaGenerationService.cs` ~dòng 670) gọi `IIllustrationBeatPlanner.PlanAsync` ("Plan 1 to 3 distinct illustrations"); nếu lập tranh lỗi hoặc `quick` thì dùng 1 tranh cho cả cảnh (`selections = [new IllustrationBeatSelection(1, 0, scene.SceneText.Length, ...)]`); `InteractionSceneBoundaryEnforcer` cắt cảnh sau mỗi đoạn neo tương tác.
- Cần thêm: tùy chọn cấu hình `MediaGeneration:IllustrationsPerSceneWithInteractions` (mặc định 1, giá trị 1–3); `IllustrationBeatPlanRequest` có thêm `MaxBeats` (mặc định 3); `GeminiIllustrationBeatPlanner` dùng "Plan 1 to {MaxBeats}"; trong `GetOrCreateBeatsAsync`, nếu phiên bản truyện có tương tác (có dòng `ListeningInteraction` chưa xóa, `ParentStoryPackageId == null`) và giới hạn = 1 thì bỏ qua lần gọi lập tranh, dùng thẳng 1 tranh cho cả cảnh; giới hạn > 1 thì truyền `MaxBeats`.
- Còn thiếu / ngoài phạm vi: cảnh đã có tranh (đã lập trước) không đổi; không tạo lại ảnh cũ. Tương tác chọn tranh theo vị trí chữ (Bong bóng suy nghĩ, Tìm vật trong tranh) vẫn tìm được tranh vì một tranh phủ cả cảnh — cần kiểm bằng test (`StoryPicture` chọn tranh chứa vị trí chữ).

**Files:** Modify `MediaGenerationModels.cs`, `IMediaGenerationServices.cs` (nếu đổi chữ ký), `MediaGenerationService.cs`, `GeminiIllustrationBeatPlanner.cs`, lớp cấu hình media (xác định khi làm), test `MediaGenerationServiceTests`.

**Interfaces:**
- Produces: `IllustrationBeatPlanRequest(string SceneText, string? SceneVisualDescription, ProviderMediaContext MediaContext, int MaxBeats = 3)`; cấu hình `IllustrationsPerSceneWithInteractions`.

- [ ] **Step 1:** Viết test: truyện có tương tác, giới hạn 1 → mỗi cảnh đúng 1 tranh, bộ lập tranh không được gọi; truyện không có tương tác → giữ hành vi cũ (tối đa 3); giới hạn 2 → bộ lập tranh nhận `MaxBeats = 2`; tương tác chọn tranh theo vị trí chữ vẫn tìm được tranh khi cảnh chỉ có 1 tranh.
- [ ] **Step 2:** Chạy test, thấy thất bại. **Step 3:** Thêm tùy chọn, tham số `MaxBeats` và nhánh bỏ qua lập tranh. **Step 4:** Chạy nhóm test `MediaGeneration` và `Listening`, thấy đạt.

---

### Task 5: Kiểm chứng tổng và ghi chú tác động

**Việc này làm gì (nói dễ hiểu):**
Chạy toàn bộ test, kiểm tra thay đổi trong git, và ghi rõ tác động thực tế để bạn quyết định có bật mặc định không.

**Cần thêm / còn thiếu:**
- Cần thêm: chạy `dotnet build` và toàn bộ `dotnet test`; đối chiếu `git diff` với danh sách file.
- Còn thiếu / ngoài phạm vi: thử với Gemini thật để xem AI có tự chia ≥ 6 đoạn ở lần viết đầu không và chỗ máy chia nhìn có tự nhiên không (không thể kiểm bằng test giả); trang hướng dẫn test API chỉ cần ghi chú "truyện sinh mới có ≥ 6 đoạn" nếu bạn muốn.

- [ ] **Step 1:** `dotnet build StoryPlatform.slnx` và `dotnet test StoryPlatform.slnx` (dùng `--artifacts-path` nằm trong repo nếu API đang khóa file; xóa thư mục tạm sau khi xong). Kỳ vọng: 0 lỗi, mọi test đạt (trừ test Postgres bị bỏ qua sẵn).
- [ ] **Step 2:** Kiểm `git status` và `git diff`.

---

## Đối chiếu spec

| Yêu cầu | Task |
|---|---|
| Truyện có tương tác luôn đủ chỗ neo cho 5 tương tác (≥ 6 đoạn), không gọi AI sinh lại | 1, 3 (2 hỗ trợ) |
| Chữ truyện không đổi, người duyệt vẫn thấy đúng văn bản | 1 (test chữ giống hệt) |
| Không ép truyện chỉ-đọc, truyện có sẵn, truyện viết tay | 3 |
| Ảnh không tăng khi thêm đoạn | 4 |
| Có thể chỉnh giới hạn ảnh bằng cấu hình | 4 |

## Rủi ro đã biết

- **Chỗ cắt máy móc:** cắt ở ranh giới câu gần giữa đoạn có thể không trùng chỗ kết một ý, nên điểm dừng tương tác có thể kém tự nhiên hơn khi AI tự chia. Giảm thiểu bằng Task 2 (nhắc AI chia đoạn từ đầu); người duyệt vẫn có thể thấy và yêu cầu viết lại.
- **Truyện 900 từ chia 6 đoạn:** mỗi đoạn khoảng 150 từ; một số loại tương tác cần đủ thoại (tuổi 6) hoặc hai nhân vật xuyên suốt (tuổi 10, Ghép tuyến truyện): chia đoạn không bảo đảm các điều kiện này. Phần "giảm số lượng và ghi lý do" vẫn giữ làm chốt chặn.
- **Truyện ít câu:** truyện có dưới 6 câu không chia đủ; giữ nguyên, không lỗi.
- **Một ảnh mỗi cảnh:** cảnh có nhiều khoảnh khắc sẽ kém sinh động hơn; chỉnh bằng cấu hình `IllustrationsPerSceneWithInteractions` nếu cần.
- **Chỉ áp dụng khi sinh/sinh lại nội dung:** truyện đã lưu và đã duyệt không bị chia lại.
- **Chưa thử với Gemini thật.**
