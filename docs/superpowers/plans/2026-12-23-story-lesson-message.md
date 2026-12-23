# Bài học của truyện và lời nhắn cho bé — Kế hoạch triển khai

> **Thực thi:** làm trực tiếp trong phiên, tuần tự từng Task theo các bước đánh dấu `- [x]`.

**Goal:** Phụ huynh xem, sửa bài học ngay ở bước dàn ý; duyệt một lời nhắn đầy đủ dựa trên truyện; bé đọc xong thì nghe lời nhắn đó rồi mới sang cảm xúc và câu đố.

**Architecture:** Bài học định hướng dùng lại `StoryVersion.Lesson` (đang để trống ở bản dàn ý). Lời nhắn cho bé là cột mới `StoryVersion.LessonMessage`, do cùng lượt AI viết truyện sinh ra nên không thêm lượt gọi AI. Giọng đọc tạo ở nền theo cơ chế của giọng câu đố.

**Tech Stack:** .NET (EF Core, PostgreSQL, xUnit), Next.js + vitest.

**Spec:** trao đổi ngày 2026-12-23 (bảng "Hai nội dung bài học" và mục Global Constraints dưới đây).

## Global Constraints

- Thứ tự màn của bé do người dùng chốt: **Bài học → Cảm xúc → Kể lại, thắc mắc → Câu đố**.
- Bài học định hướng: 1–3 câu, tối đa 500 ký tự (bằng `Story.MoralLesson`). Lời nhắn cho bé: 3–4 câu, khoảng 40–70 từ, tối đa 600 ký tự.
- Bài học phụ huynh đã duyệt ở dàn ý phải được dùng để viết truyện và không bị AI ghi đè.
- Lời nhắn là nội dung tới bé: phải qua kiểm tra an toàn, vùng xám, và người duyệt. Không nới bất kỳ cổng an toàn nào.
- `LessonMessage = null`: truyện cũ, tự viết, gói gia đình; không chặn duyệt, bé không thấy trang bài học. `LessonMessage = ""`: truyện AI mới nhưng thiếu lời nhắn; chặn duyệt cho tới khi có.
- API chỉ **thêm** trường. `EditOutlineRequestDto.Lesson` và `UpdateStoryRequestDto.LessonMessage` bằng `null` nghĩa là giữ nguyên, để client cũ vẫn chạy.
- Không commit/push. Không đụng `models.json`.
- Build/test Backend kèm `--artifacts-path` trỏ vào thư mục scratchpad vì Visual Studio có thể khóa `bin`.

## File Structure

| Hành động | Đường dẫn | Task |
|---|---|---|
| Modify | `src/Shared/StoryPlatform.Contracts/AI/Responses/GenerationResponses.cs` | 1 |
| Modify | `src/AI/StoryPlatform.AI.Application/Common/GenerationSchemas.cs`, `OutlineGeneration/GenerateOutlineHandler.cs`, `OutlineGeneration/RuleBasedOutlineOutputGuardrail.cs` | 1 |
| Modify | `src/Core/StoryPlatform.Application/Features/Outline/**` (DTO, guardrail, service) | 1 |
| Modify | `src/Core/StoryPlatform.Application/Features/ContentGeneration/Services/ContentGenerationService.cs` | 1, 2 |
| Modify | `src/Core/StoryPlatform.Infrastructure/AI/GeminiDirectClient.cs` | 1, 2 |
| Modify | `src/Shared/StoryPlatform.Contracts/AI/Models/StoryContentModels.cs`; AI `ContentWritingPrompt.cs`, `StoryContentGenerationHandlers.cs` | 2 |
| Modify | `StoryVersion.cs`, `StoryVersionConfiguration.cs`, `ReviewDtos.cs`, `StoryReviewService.cs`, `ProposalService.cs` | 2 |
| Create | `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AddStoryLessonMessage.cs` (+ Designer, snapshot do EF sinh) | 2 |
| Modify | Moderation: `PublicVersionSnapshot.cs`, `PublicVersionComparer.cs`, `FindingChangeMarker.cs`, `ModerationFindingService.cs`, `PublicStoryReviewService.cs`, `CreatorPublicationService.cs`, `CreatorSafetyCheckService.cs`, `GrayZoneContentCheckService.cs`, DTO | 3 |
| Create | `src/Core/StoryPlatform.Application/Features/MediaGeneration/Services/MediaGenerationService.LessonMedia.cs` | 4 |
| Modify | `MediaType.cs`, `IMediaGenerationServices.cs`, `MediaGenerationWorker.cs`, `ChildReadingService.cs`, `ChildReadingDtos.cs` | 4 |
| Modify (FE) | `OutlinePanel.tsx`, `ReviewGate.tsx`, `StoryTab.tsx`, `KidAfterReading.tsx` và type / service liên quan | 5 |

Test thêm vào các file test sẵn có của từng phần.

---

### Task 1: Bài học ở bước dàn ý

**Việc này làm gì (nói dễ hiểu):** Hiện phụ huynh chỉ gõ một câu bài học lúc nhập ý tưởng rồi không thấy lại cho tới khi truyện viết xong. Sau task này, AI viết bài học cùng với dàn ý, phụ huynh xem và sửa được, và truyện được viết theo đúng bài học đã duyệt.

**Cần thêm / còn thiếu:**
- `Đã có:` cột `StoryVersion.Lesson`, API xem / sửa / viết lại / duyệt dàn ý, kiểm tra an toàn dàn ý.
- `Cần thêm:` trường bài học trong kết quả AI và API dàn ý; bài học đi qua guardrail và kiểm duyệt vùng xám; bước viết truyện dùng và giữ bài học đã duyệt.
- `Còn thiếu / ngoài phạm vi:` không đổi form nhập ý tưởng; giao diện nằm ở Task 5.

**Interfaces — Produces:**
- `GenerateOutlineResponse.Lesson : string`
- `OutlineVersionDto.Lesson : string?`, `EditOutlineRequestDto.Lesson : string?` (null = giữ nguyên, trắng = 400)
- `IOutlineReviewGuardrail.Validate(title, opening, development, ending, blockedTerms, restrictedTerms, string? lesson = null)`

- [x] **Step 1:** Viết test hỏng trong `OutlineServiceTests`: AI trả `Lesson` thì bản dàn ý lưu lại; sửa kèm `Lesson` thì bản mới đổi; `Lesson = null` giữ bản cũ; bài học chứa từ bị chặn thì 400. Trong `ContentGenerationServiceTests`: bản dàn ý có `Lesson` thì `GenerateStoryContentRequest.StoryParameters.Lesson` và `StoryVersion.Lesson` cuối cùng đều bằng bài học đó dù AI trả bài học khác. Trong `GenerateOutlineHandlerTests`: đọc `lesson` từ JSON; thiếu thì dùng bài học đầu vào.
- [x] **Step 2:** Chạy test, xác nhận hỏng.
- [x] **Step 3:** Schema `Outline` thêm `"lesson":{"type":"string"}` (bắt buộc). Prompt thêm: 1–3 câu, tối đa 400 ký tự, nêu bé học được gì qua dàn ý này, bám mục tiêu của ô `lesson`. Quá 500 ký tự hoặc trống thì dùng bài học đầu vào.
- [x] **Step 4:** Core: lưu, sửa, so khác biệt (`IsSameOutline`), guardrail, vùng xám `phase2` đều tính bài học.
- [x] **Step 5:** `LoadContentHandoffAsync` thay `input.Lesson` bằng bài học của bản dàn ý khi có; `ProcessContentWithinBudgetAsync` ghim bài học đó vào mọi bản AI trả về.
- [x] **Step 6:** Chạy lại test, xác nhận đạt.

### Task 2: Lời nhắn cho bé ở bước Duyệt

**Việc này làm gì (nói dễ hiểu):** Khi viết xong truyện, AI viết thêm một đoạn ngắn nói thẳng với bé, nhắc lại nhân vật và tình huống trong truyện. Ở bước Duyệt, phụ huynh đọc đúng đoạn bé sẽ nghe, sửa được rồi mới duyệt.

**Cần thêm / còn thiếu:**
- `Đã có:` sửa truyện tạo phiên bản mới và chấm lại an toàn; bước kiểm tra trước khi duyệt.
- `Cần thêm:` cột `LessonMessage`, trường trong schema / prompt AI, kiểm tra an toàn và độ dài, mục kiểm tra `lesson_message` trước khi duyệt.
- `Còn thiếu / ngoài phạm vi:` không viết bù cho truyện cũ; không có nút "viết lại riêng lời nhắn" (sửa tay được).

**Interfaces — Produces:**
- `StoryContentDto.LessonMessage : string?`; `StoryVersion.LessonMessage : string?`
- `StoryReviewDto.LessonMessage`, `ReviewPackageDto.LessonMessage : string?`; `UpdateStoryRequestDto.LessonMessage : string?`
- `StoryVersion.LessonMessageMaxLength = 600`

- [x] **Step 1:** Test hỏng: `ContentGenerationServiceTests` (lời nhắn được lưu; AI bỏ trống thì lưu `""`; lời nhắn chứa từ bị chặn thì không đạt), `StoryReviewServiceTests` (sửa lời nhắn tạo bản mới; `null` giữ nguyên; quá 600 ký tự thì 400; `""` chặn duyệt, `null` không chặn), `StoryContentGenerationHandlerTests` (đọc trường mới; request an toàn kèm lời nhắn).
- [x] **Step 2:** Chạy test, xác nhận hỏng.
- [x] **Step 3:** Contract, schema, prompt, `VisibleText`, đoạn kiểm bằng chứng an toàn (AI service và `GeminiDirectClient`).
- [x] **Step 4:** Entity, cấu hình cột `text`, migration bằng `dotnet ef migrations add AddStoryLessonMessage`; kiểm migration chỉ thêm một cột cho phép null.
- [x] **Step 5:** Bộ chấm chất lượng tính lời nhắn khi kiểm an toàn (không tính vào khớp dàn ý, độ dài, độ dễ đọc). Vùng xám `phase3` thêm phần `lesson-message` khi có chữ.
- [x] **Step 6:** Review service, DTO, `ProposalService` chấm an toàn kèm lời nhắn.
- [x] **Step 7:** Chạy lại test, xác nhận đạt.

### Task 3: Kiểm duyệt truyện công khai

**Việc này làm gì (nói dễ hiểu):** Truyện của nhà sáng tạo tới nhiều bé, nên kiểm duyệt viên phải thấy lời nhắn. Khi nhà sáng tạo sửa lời nhắn, hệ thống phải coi đó là có thay đổi và cho so sánh trước / sau.

**Cần thêm / còn thiếu:**
- `Đã có:` xem, so sánh và chụp dấu vân tay phiên bản với bài học ngắn.
- `Cần thêm:` lời nhắn trong màn duyệt, dấu vân tay, so sánh, mục lỗi loại `metadata`, quét vùng xám, và bản sửa được chép từ bản cũ.
- `Còn thiếu / ngoài phạm vi:` AI sửa lỗi kiểm duyệt chỉ sửa tiêu đề và bài học ngắn; lời nhắn sửa tay.

- [x] **Step 1:** Test hỏng: chỉ đổi lời nhắn thì `IsIdentical = false` và `FieldChanges` có `lessonMessage`; tạo bản sửa thì lời nhắn được chép; `FindingChangeMarker` coi `metadata` là đã đổi; hai nơi quét `phase3` cho cùng dấu vân tay với lúc viết truyện.
- [x] **Step 2:** Sửa các file ở bảng trên. Dấu vân tay chỉ thêm dòng khi lời nhắn có chữ, nên truyện cũ không đổi.
- [x] **Step 3:** Chạy lại test.

### Task 4: Giọng đọc và API cho bé

**Việc này làm gì (nói dễ hiểu):** Hệ thống tạo sẵn giọng đọc cho lời nhắn khi truyện đã sẵn sàng, rồi gửi chữ kèm giọng đọc xuống màn của bé.

**Cần thêm / còn thiếu:**
- `Đã có:` tạo giọng câu đố ở nền, lấy mốc từng chữ, ký link media.
- `Cần thêm:` `MediaType.LessonAudio = 7`, tạo giọng ở nền, ba trường trong API đọc truyện.
- `Còn thiếu / ngoài phạm vi:` phụ huynh chưa nghe thử giọng này trước khi duyệt; chưa có giọng thì trình duyệt tự đọc.

**Interfaces — Produces:**
- `IMediaGenerationJobProcessor.BackfillLessonAudioAsync(CancellationToken) : Task<bool>`
- `LessonAudioParts.KeyFor(string text) : string` = `"lesson:"` + 16 ký tự hex SHA-256 của chữ; đổi chữ thì khóa đổi nên giọng cũ không bị dùng nhầm.
- `ReadingContentDto.LessonMessage`, `LessonAudioUrl`, `LessonWordTimingsJson : string?`

- [x] **Step 1:** Test hỏng trong `MediaGenerationServiceTests.Quiz.cs` và test đọc truyện: tạo một giọng rồi hết việc; bỏ qua truyện chưa `Ready`, bản cũ, lời nhắn trống; đổi chữ thì tạo lại; API trả chữ và link; truyện cũ trả `null`.
- [x] **Step 2:** Cài đặt, gọi trong `MediaGenerationWorker` ngay sau giọng câu đố.
- [x] **Step 3:** Chạy lại test.

### Task 5: Frontend

**Việc này làm gì (nói dễ hiểu):** Phụ huynh thấy ô "Bài học" ở dàn ý và khung "Lời nhắn cho bé" ở bước Duyệt. Bé đọc xong thì trang đầu tiên của popup là bài học, tự đọc to; nghe xong bé bấm "Tiếp theo" để sang cảm xúc.

**Cần thêm / còn thiếu:**
- `Đã có:` popup nhiều trang, bộ đọc `useNarrator` (tự dùng giọng trình duyệt), khung sửa truyện.
- `Cần thêm:` ô sửa ở hai bước, trang bài học, nút nghe lại, mở khóa "Tiếp theo" khi nghe xong hoặc khi âm thanh lỗi.
- `Còn thiếu / ngoài phạm vi:` ứng dụng Mobile (không có repo ở máy này).

- [x] **Step 1:** Test vitest: trang bài học đứng đầu; "Tiếp theo" khóa khi đang đọc, mở khi đọc xong hoặc lỗi; không có lời nhắn thì vào thẳng cảm xúc.
- [x] **Step 2:** Type và service, `OutlinePanel`, `StoryTab`, `ReviewGate`, `KidAfterReading`, màn kiểm duyệt.
- [x] **Step 3:** `npx tsc --noEmit`, `npx eslint app`, `npx vitest run`; kiểm trên trình duyệt.

### Kiểm tra cuối

- [x] `dotnet build`, chạy các project test (song song, tách theo project), `git diff --stat`, đối chiếu danh sách file.
