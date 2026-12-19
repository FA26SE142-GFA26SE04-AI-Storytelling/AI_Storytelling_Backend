# Sửa lỗi "Sửa đoạn bằng AI" và sinh lại học liệu

Ngày: 2026-12-19. Trạng thái: **đã duyệt, đã code**. Ảnh hưởng: Backend (Core API) và Frontend (màn duyệt truyện). Không đổi AI API, database, endpoint hay DTO công khai.

## 1. Lý do

Kiểm thử trên prod ngày 2026-12-19 phát hiện ba lỗi.

| # | Hiện tượng | Bằng chứng |
|---|---|---|
| 1 | "Sửa đoạn bằng AI": chọn một câu ở phần kết, AI trả về 301 ký tự kể lại từ đầu truyện. Bấm áp dụng thì đoạn đó nằm giữa phần kết. | Truyện #141 |
| 2 | "Tạo lại câu đố" trả 3 câu thay cho 24, không có giải thích, gợi ý, trích dẫn. "Tạo lại từ vựng" trả 8 từ thay cho 12, không có trích dẫn, ví dụ. Áp dụng sẽ xoá toàn bộ bản cũ. | Truyện #141 |
| 3 | Truyện tự viết: nút AI tạo câu đố chỉ ra 2 câu ở cả 3 lần thử, trong khi bắt buộc tối thiểu 3. | Bản nháp #143 |

### Nguyên nhân gốc

**Lỗi 1.** `StoryReviewService.CreateProposalAsync` gọi `RefineStoryContentAsync`, là chức năng viết lại cả truyện. Request chỉ chứa câu được chọn như thể đó là toàn bộ truyện, kèm nhân vật và bối cảnh. AI không biết câu đó nằm ở đâu nên kể lại truyện.

**Lỗi 2 và 3 chung một nguyên nhân.** AI API có hai chế độ sinh học liệu:

- Có `Batch` (luồng tạo truyện chính dùng): có số lượng mục tiêu, bắt buộc trích dẫn, giải thích, gợi ý.
- Không có `Batch`: không có số lượng, không có các trường trên. AI tự chọn, thường trả 3 câu, mỗi dạng một câu.

Ba nơi vẫn gọi chế độ không có `Batch`:

| Nơi gọi | Dùng khi |
|---|---|
| `StoryReviewService.CreateVocabularyProposalAsync`, `CreateQuizProposalAsync` | "Tạo lại" ở màn duyệt (lỗi 2) |
| `CreatorManualLearningService.GenerateVocabularyAsync`, `GenerateQuizAsync` | Truyện tự viết của nhà sáng tạo (lỗi 3) |
| `LearningArtifactService` (`review/artifacts/generate`) | Tạo học liệu còn thiếu. Cùng cách gọi nên cùng lỗi, chưa thử trên prod |

Lỗi 3 nặng hơn vì nhóm 6–8 tuổi không dùng câu trả lời ngắn: 3 câu, bỏ 1 câu trả lời ngắn, còn 2.

**Lỗi đi kèm tìm thấy khi đọc code** (chưa tái hiện trên prod):

- Phụ huynh áp dụng bản sửa AI thì nội dung đổi nhưng `SafetyScore` vẫn là điểm của nội dung cũ. Sửa tay (`UpdateStoryAsync`) thì có chấm lại.
- Áp dụng đề xuất học liệu xoá bản cũ trước khi biết đề xuất có mục hợp lệ hay không.
- Đề xuất câu đố không gửi danh sách hiện tại, nên giao diện không cảnh báo được "24 → 3". Từ vựng thì có.

## 2. Mục tiêu, không làm, phản mục tiêu

**Mục tiêu**
- Sửa đoạn bằng AI chỉ trả về phần thay cho đoạn được chọn, ăn khớp với đoạn trước và sau.
- Cả ba nơi sinh học liệu có số lượng và chất lượng như luồng tạo truyện chính.
- Nội dung vừa được AI sửa phải có điểm an toàn của chính nó trước khi duyệt.

**Không làm**
- Không đổi prompt hay code AI API, nên chỉ cần deploy Core API và Frontend.
- Không đổi luồng tạo truyện chính (`LearningBatchService`, `LearningBatchProcessor`), trừ việc tách hàm kiểm tra an toàn ở mục 4.2.
- Không sửa giới hạn 2 truyện cùng lúc, cảnh báo ý tưởng bạo lực, trò chuyện với người kể. Đây là các việc riêng.
- Không migration, không chạy nền cho ba chức năng này.

**Phản mục tiêu**
- Không tự áp dụng đề xuất. Người dùng vẫn xem trước rồi quyết định.
- Không bịa thêm câu cho đủ số. Truyện ngắn thì ít câu hơn là đúng.
- Không để lần tạo lại kém làm mất học liệu đang dùng được.
- Không nới bất kỳ bước kiểm tra an toàn nào.

## 3. Phương án

### 3.1 Sửa đoạn

| Phương án | Ưu | Nhược |
|---|---|---|
| **A. Dùng AI hỗ trợ viết, chế độ `Trial` + `SupportSelection` (đề xuất)** | Đã chạy tốt trên prod; gửi cả truyện làm ngữ cảnh; hợp đồng buộc chỉ trả phần thay thế; có sẵn bước kiểm an toàn đầu ra | Thêm một lần gọi kiểm an toàn, đã nằm trong chức năng này |
| B. Giữ `RefineStoryContentAsync`, thêm ngữ cảnh | Ít đổi ở Core | Prompt vẫn là "viết lại truyện", phải sửa AI API |
| C. Viết endpoint AI mới | Chủ động hoàn toàn | Trùng với A |

### 3.2 Sinh học liệu

| Phương án | Ưu | Nhược |
|---|---|---|
| **A. Bộ sinh dùng chung, gửi `Batch` như luồng chính, chạy ngay trong request (đề xuất)** | Sửa một chỗ cho cả ba nơi; không đổi AI API và giao diện chờ | Người dùng chờ khoảng 30–70 giây |
| B. Dùng thẳng `LearningBatchService` (job nền) | Bền hơn khi mất kết nối | Cần job gốc, trạng thái mới và giao diện theo dõi |
| C. Chỉ thêm "tạo N câu" vào prompt | Nhỏ nhất | Phải sửa AI API; vẫn thiếu trích dẫn, giải thích |

## 4. Thiết kế

### 4.1 Sửa đoạn bằng AI

`StoryReviewService` nhận thêm tham số tuỳ chọn cuối constructor `ICreatorAssistanceAiClient? assistance = null`. DI đã đăng ký sẵn. Khi là null: `ConflictException("AI_EDIT_NOT_CONFIGURED")`.

`CreateProposalAsync` giữ nguyên các bước kiểm quyền, phiên bản và đoạn chọn, rồi gửi `AssistanceAiRequest`:

| Trường | Giá trị |
|---|---|
| `Mode`, `EntryPoint` | `Trial`, `SupportSelection` |
| `Snapshot` | tiêu đề và **toàn bộ** nội dung bản hiện tại |
| `Target` | `selection`, vị trí và độ dài đoạn chọn |
| `Goal`, `ConfirmedDirection` | yêu cầu của người dùng, đã trim |
| `Language`, `AgeBand` | của truyện; `Age_6_8` / `Age_9_10` đổi thành `6-8` / `9-10` |
| `Constraints.Keep` | tên nhân vật và bối cảnh từ `AcceptedStoryParametersAsync`; tối đa 10 mục, mỗi mục tối đa 500 ký tự; không có thì để rỗng |
| `ChildPolicy` | truyện phụ huynh: lấy từ `SafetyPolicy` và `LearningProfile` của bé, cùng cách `ParentAssistanceAccessPolicy` đang dựng; truyện nhà sáng tạo: null |
| `MaximumTrialCharacters` | `Clamp(độ dài đoạn chọn × 3, 600, 10000)` |

Quy tắc:

1. Yêu cầu dài hơn 2.000 ký tự: 400, "Yêu cầu sửa dài quá 2.000 ký tự. Bạn viết ngắn lại nhé."
2. Đoạn chọn dài hơn 10.000 ký tự (giới hạn đầu ra của AI): 400, "Đoạn chọn quá dài. Bạn chọn đoạn ngắn hơn nhé." Chọn cả truyện: 400, "Bạn chọn một đoạn thôi nhé, không chọn cả truyện."
3. Gọi `AssistanceValidation.ValidateTarget` trước khi gọi AI; `ArgumentException` đổi thành 400 với câu "đoạn chọn không còn khớp" đang có.
4. Đoạn đề xuất là `Patch.Text` đã trim, ghép lại khoảng trắng và xuống dòng ở đầu, cuối của đoạn gốc.
5. `Patch` null hoặc rỗng: lỗi, không tạo đề xuất rỗng (áp dụng đề xuất rỗng sẽ xoá đoạn).
6. Tự đặt hạn chờ **60 giây**, vì `CreatorAssistanceAiClient` không có timeout. Quá hạn: `AssistanceException("AI_TIMEOUT", 504)`. Người dùng tự huỷ thì trả về như hiện nay.
7. Cấu trúc đề xuất lưu cache không đổi, nên `ApplyStoryProposalAsync` và giao diện không cần sửa cho phần này.

### 4.2 Bộ sinh học liệu dùng chung

Thêm `LearningItemGenerator` tại `Features/ContentGeneration/Services/`, đăng ký Scoped. Chỉ gọi AI và chuẩn hoá, **không đọc hay ghi database**.

```csharp
public sealed record LearningItemSource(StoryContentDto Story, string AgeBand, int? ReadingLevel,
    string VocabularyLevel, string Language, string? ComprehensionGoal,
    IReadOnlyList<string> BlockedTerms, bool AllowShortAnswer);

Task<IReadOnlyList<VocabularyItemDto>> VocabularyAsync(LearningItemSource source, CancellationToken ct);
Task<IReadOnlyList<QuizItemDto>> QuizAsync(LearningItemSource source,
    IReadOnlyList<GeneratedVocabularyItemDto> vocabulary, CancellationToken ct);
```

DTO trả về là của `StoryReview.DTOs`, đã có đủ trường trích dẫn, giải thích, gợi ý.

**Số lượng** lấy từ `LearningBatchOptions.Profile(ageBand, readingLevel: ...)`, giống luồng chính: 12 từ và 24 câu; 18 từ và 36 câu cho nhóm 9–10 tuổi hoặc mức đọc từ 4.

**Từ vựng**: một batch `vocabulary`.

**Câu đố**: chạy song song các batch, chia đều mục tiêu:
- Có từ vựng: `quiz_facts`, `quiz_reasoning`, `quiz_vocabulary`, mỗi batch một phần ba. Batch `quiz_vocabulary` gửi kèm từ vựng.
- Chưa có từ vựng: `quiz_facts`, `quiz_reasoning`, mỗi batch một nửa.
- `RequiredQuestionTypes = QuizTypesForBatch(kind, count)`; khi `AllowShortAnswer = false` thì bỏ `short_answer` khỏi danh sách.
- Kết quả gộp theo thứ tự facts, reasoning, vocabulary rồi bỏ câu trùng bằng `LearningArtifactGrounding.Key(question)`.

**Gọi AI**
- Mỗi lần gọi đi qua `ILearningRequestGate` để dùng chung giới hạn lượt gọi với luồng chính.
- Mỗi batch tối đa 2 lần. Chỉ thử lại với `JsonException`, `HttpRequestException`, timeout, và `AIServiceRequestException` mã 408, 429 hoặc từ 500, trừ `AI_OUTPUT_TRUNCATED` và `AI_PROVIDER_CONFIGURATION_REJECTED`. Lần hai gửi `ValidationErrorCode` đã qua `LearningValidationFeedback.Normalize`.
- Hạn chờ chung **85 giây** cho cả thao tác. Lý do: prod đi qua tunnel, và mình **giả định** tunnel ngắt request sau khoảng 100 giây. Con số này chưa đo trên hệ thống; nếu đo được thấp hơn thì giảm hạn chờ theo. Hết hạn hoặc Google báo chờ lâu hơn thời gian còn lại thì không thử lại.
- Câu đố: một batch hỏng mà các batch khác có kết quả thì vẫn trả phần có được. Tất cả hỏng thì ném lỗi của batch đầu tiên.

**Chuẩn hoá từng mục.** Mục hỏng thì bỏ riêng mục đó, không bỏ cả bộ:
- Từ vựng: cần từ, giải nghĩa, không trùng.
- Câu đố: dùng lại quy tắc của `NormalizeGeneratedQuiz` (đáp án trắc nghiệm theo lựa chọn hoặc chỉ số; đúng/sai về `true`/`false`; `AllowShortAnswer = false` thì bỏ câu trả lời ngắn). Chuyển hàm này vào bộ sinh.
- `OptionFeedback` chỉ giữ khi số phần tử bằng số lựa chọn.
- `SourceQuote` và `Example` chỉ giữ khi `TryAnchor` tìm thấy trong truyện; lưu đúng nguyên văn của truyện và vị trí. Không tìm thấy thì để null. AI API đã bắt buộc trích dẫn khi có `Batch`; phần này là lớp phòng thủ.
- Bỏ mục chứa từ bị chặn, email hoặc số điện thoại. Tách phần kiểm tra trong `LearningBatchProcessor.ValidateSafety` thành hàm dùng chung `LearningSafetyText.IsAllowed(text, blockedTerms)`; hành vi luồng chính giữ nguyên.

Không còn mục nào sau chuẩn hoá: ném `InvalidOperationException` với thông báo đang dùng ở nơi gọi.

### 4.3 Ba nơi gọi

| | `AllowShortAnswer` | `BlockedTerms` |
|---|---|---|
| Đề xuất ở màn duyệt | true | Phụ huynh: chủ đề chặn và hạn chế trong `SafetyPolicy`. Nhà sáng tạo: chủ đề hệ thống chặn theo nhóm tuổi |
| Truyện tự viết | false với nhóm 6–8, true với 9–10 | Chủ đề hệ thống chặn theo nhóm tuổi |
| `LearningArtifactService` | true | Như đề xuất ở màn duyệt |

Câu trả lời ngắn giữ như hiện nay ở từng nơi; spec này không đổi quy tắc đó.

**Đề xuất ở màn duyệt**
- `SuggestedContent.items` có đủ trường của DTO.
- `OriginalContent.items` của câu đố chứa danh sách hiện tại, giống từ vựng.

**Áp dụng đề xuất** (`ProposalService`)
1. Đọc và kiểm tra các mục trước. Không có mục hợp lệ: 400 "Đề xuất không có mục nào dùng được. Bạn tạo đề xuất mới nhé.", **chưa xoá gì**.
2. Xoá bản cũ, thêm bản mới kèm trích dẫn, ví dụ, giải thích, gợi ý, mục tiêu học, phản hồi từng lựa chọn.
3. Neo lại trích dẫn theo nội dung hiện tại. Không còn khớp thì giữ câu trích với vị trí null, để cơ chế "cần xem lại" có sẵn đánh dấu.
4. Đề xuất cũ trong cache thiếu các trường này vẫn áp dụng được.

**Truyện tự viết.** Chức năng này ghi ngay, không có xem trước. Vì vậy nếu bộ mới dưới mức tối thiểu (5 từ, 3 câu) **và** ít hơn bộ đang có thì giữ bộ cũ, trả 409 `LEARNING_ITEMS_NOT_ENOUGH`: "AI chưa tạo đủ học liệu nên bộ hiện tại được giữ nguyên. Bạn thử lại hoặc tự thêm nhé." Lưu kèm các trường chi tiết như trên. Quy tắc giữ và trả lượt AI không đổi.

### 4.4 Điểm an toàn khi áp dụng bản sửa

Với truyện phụ huynh, `ProposalService` chấm an toàn toàn bộ nội dung **sau khi sửa** rồi mới mở transaction, và ghi điểm mới vào `version.SafetyScore` cùng lúc với nội dung. Dùng lại `EvaluateParentEditSafetyAsync` qua một hàm mới của `IStoryReviewService`.

- Gọi AI chấm bị lỗi: không áp dụng, báo lỗi, đề xuất vẫn ở trạng thái chờ.
- Bé chưa đặt ngưỡng an toàn: điểm là null, giống khi sửa tay.
- Điểm thấp: vẫn lưu, bước duyệt sẽ chặn. Giống hệt khi phụ huynh sửa tay.
- Không có `IStoryReviewService`: đặt `SafetyScore = null`, tức là phải chấm lại, không giữ điểm cũ.
- Trong transaction, nội dung phải còn đúng bằng nội dung lúc chấm; khác thì 409 `STALE_PROPOSAL_VERSION`.

Truyện nhà sáng tạo đã đi qua `UpdateStoryAsync` và được chấm ở đó, không đổi.

### 4.5 Giao diện

`ProposalCard.tsx`: khi bản mới ít mục hơn bản hiện tại, dòng thông báo thành cảnh báo:

> Bản mới ít hơn 9 mục: 24 → 15. Áp dụng sẽ thay toàn bộ danh sách.

Nhãn chờ của "Tạo lại" trong `useStoryReview.ts`: "AI đang soạn lại học liệu, có thể mất khoảng một phút…". Danh sách xem trước dùng `ArtifactItems` như hiện nay.

## 5. File cần sửa

**Backend**, gốc `src/Core/StoryPlatform.Application/`

| File | Thay đổi |
|---|---|
| `Features/ContentGeneration/Services/LearningItemGenerator.cs` | mới |
| `Features/ContentGeneration/Services/LearningSafetyText.cs` | mới, tách từ `LearningBatchProcessor` |
| `Features/ContentGeneration/Services/LearningBatchProcessor.cs` | gọi hàm vừa tách |
| `Features/StoryReview/Services/StoryReviewService.cs` | 4.1, 4.3, 4.4 |
| `Features/StoryReview/Services/StoryReviewService.PartialEdit.cs` | mới, phần gọi AI của 4.1 |
| `Features/StoryReview/Services/LearningArtifactDetails.cs` | tạo mục học liệu kèm đủ trường |
| `Features/StoryReview/Services/ProposalService.cs` | 4.3, 4.4 |
| `Features/StoryReview/Interfaces/IStoryReviewService.cs` | hàm chấm an toàn |
| `Features/StoryReview/Services/LearningArtifactService.cs` | dùng bộ sinh, lưu đủ trường |
| `Features/CreatorAuthoring/Services/CreatorManualLearningService.cs` | dùng bộ sinh, giữ bộ cũ |
| `Common/Exceptions/UserFacingMessages.cs` | `AI_EDIT_NOT_CONFIGURED`, `LEARNING_ITEMS_NOT_ENOUGH` |
| `DependencyInjection.cs` | đăng ký bộ sinh |

Các service được test tạo trực tiếp bằng `new` nên tham số mới đặt cuối và có mặc định null. Khi null, service tự tạo bộ sinh từ `IAIStoryGenerationClient` đang có, `LearningBatchOptions` mặc định và không qua cổng giới hạn.

**Frontend**, gốc `src/app/features/`: `review/ProposalCard.tsx`, `story-workflow/useStoryReview.ts`.

## 6. Test cần viết

**`LearningItemGeneratorTests` (mới)**
1. 6–8 tuổi: từ vựng `TargetCount` 12; câu đố ba batch 8/8/8, đủ ba loại.
2. 9–10 tuổi, và 6–8 tuổi mức đọc 4: 18 từ, 36 câu.
3. Không có từ vựng: hai batch, không có `quiz_vocabulary`.
4. `AllowShortAnswer = false`: không yêu cầu và không trả câu trả lời ngắn.
5. Một batch hỏng hai lần: trả phần còn lại. Tất cả hỏng: ném lỗi.
6. Lỗi thử lại được: lần hai có `ValidationErrorCode`. Lỗi `AI_OUTPUT_TRUNCATED`: chỉ gọi một lần.
7. Câu trùng giữa các batch chỉ giữ một.
8. Trích dẫn có trong truyện: lưu nguyên văn và vị trí. Không có: null.
9. Mục chứa từ bị chặn, email hoặc số điện thoại bị bỏ.
10. Hết hạn chờ: dừng, không thử lại. Người dùng huỷ: ném `OperationCanceledException`.

**Sửa đoạn**
11. Request có toàn bộ nội dung, đúng vị trí, `Trial` + `SupportSelection`; `RefineStoryContentAsync` **không** được gọi.
12. Đề xuất chỉ thay đoạn chọn; phần trước và sau giữ nguyên từng ký tự; xuống dòng ở hai đầu được giữ.
13. Chọn cả truyện, đoạn chọn quá dài, yêu cầu quá dài: 400 và không gọi AI. `Patch` rỗng: lỗi, không có đề xuất trong cache. Quá hạn: 504.

**Áp dụng đề xuất**
14. Từ vựng và câu đố lưu đủ trường chi tiết và vị trí trích dẫn.
15. Đề xuất không có mục hợp lệ: 400, bản cũ còn nguyên.
16. Đề xuất câu đố có danh sách hiện tại trong `OriginalContent`.
17. Phụ huynh: điểm an toàn là điểm của nội dung mới. Chấm lỗi: nội dung, điểm và trạng thái đề xuất không đổi. Nội dung đổi trong lúc chấm: 409.

**Truyện tự viết và học liệu còn thiếu**
18. Nhóm 6–8, AI trả đủ batch: ít nhất 3 câu hợp lệ, `Quiz.Valid = true`.
19. Bộ mới 2 câu, đang có 5 câu: giữ 5 câu, 409, trả lượt đã giữ. Đang không có câu nào: lưu 2 câu.
20. `LearningArtifactService` lưu đủ trường chi tiết.

**Frontend**
21. `ProposalCard`: ít hơn thì hiện cảnh báo đúng số; bằng hoặc nhiều hơn thì hiện thông báo thường; không có `OriginalContent.items` thì không hiện.

### Test cũ bị ảnh hưởng

Quyết định trước để người code không phải đoán:

- Các test tạo đề xuất sửa đoạn qua `FakeAIClient` (trong `StoryReviewServiceTests`, `StoryReviewServiceGapTests`, `Phase1To4SequentialWorkflowTests`): **chỉ** thêm client hỗ trợ viết giả vào phần chuẩn bị, trả `"Refined content..."`. Không đổi kỳ vọng.
- Test ở `StoryReviewServiceTests.cs:405-415` kiểm `LastRefine.StoryParameters`. Đường gọi đó không còn, nên đổi sang kiểm `Constraints.Keep` có tên nhân vật khi truyện có ô nhập và rỗng khi không có. Đây là kỳ vọng cũ duy nhất được phép đổi.
- `LearningArtifactServiceBranchTests`: ba test trả câu trắc nghiệm không có lựa chọn, nay bị loại theo mục 4.2. Chỉ thêm lựa chọn vào dữ liệu mẫu, không đổi kỳ vọng (quyết định khi code).
- Test khác hỏng thì dừng và báo.

## 7. Kiểm chứng

```powershell
dotnet build StoryPlatform.sln
dotnet test tests/StoryPlatform.UnitTests
dotnet test tests/StoryPlatform.AI.UnitTests
```

Frontend, trong `AI_Storytelling_Frontend/src`: `npx tsc --noEmit`, `npm run lint`, `npm test`, `npm run build`.

Sau khi deploy, thử trên prod bằng truyện test: sửa một câu ở phần kết, tạo lại từ vựng và câu đố (đo thời gian, phải dưới 85 giây), tạo câu đố cho bản nháp tự viết.

## 8. Tài liệu cần cập nhật

`docs/API_FRONTEND_ACTOR_FLOWS.md`: ba mục `partial-edit`, `vocabulary/ai/regenerate`, `quiz/ai/regenerate`: thời gian chờ, lỗi mới, trường trong đề xuất.

## 9. Rủi ro và giới hạn

- **Chờ lâu hơn.** Luồng chính sinh 12 từ và 24 câu hết 74 giây khi chạy tối đa 2 batch cùng lúc (đo ngày 2026-12-19). Ở đây câu đố chạy 3 batch cùng lúc; dự kiến khoảng 30–40 giây, có thử lại thì tới khoảng 70 giây. Đây là ước lượng, cần đo lại sau khi deploy.
- **Nhóm 6–8, truyện tự viết có thể được khoảng 16 câu thay vì 24**, vì prompt của AI API vẫn khuyến khích câu trả lời ngắn và các câu đó bị bỏ. Vẫn vượt mức tối thiểu 3. Muốn đủ 24 phải sửa AI API, để sau.
- **Tốn token hơn** mỗi lần tạo lại, vì tạo đủ 24 câu thay vì 3. Số lượt AI bị trừ không đổi.
- **"Tạo học liệu còn thiếu"** chạy lần lượt từ vựng, câu đố, tương tác trong một request như hiện nay; hạn 85 giây tính riêng cho từng phần nên tổng có thể vượt giới hạn tunnel khi AI chậm.
- Đề xuất vẫn nằm trong bộ nhớ và mất khi máy chủ khởi động lại, như hiện nay.
