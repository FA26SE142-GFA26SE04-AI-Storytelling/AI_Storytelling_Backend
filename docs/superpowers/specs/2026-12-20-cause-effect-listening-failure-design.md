# Thiết kế: tương tác "Nối nguyên nhân và kết quả" hay bị loại, không rõ lý do

Ngày: 2026-12-20. Phạm vi: Backend (`AI_Storytelling_Backend`, Core API và AI API). Frontend không đổi.

Trạng thái: đã duyệt và đã code ngày 2026-12-20 (Claude code theo yêu cầu của người dùng); đã deploy (PR #343). Kết quả kiểm trên prod và phần sửa tiếp: `2026-12-20-listening-prompt-limits-and-skip-failed-type-design.md`.

## 1. Lý do

Test trên prod ngày 2026-12-20 với truyện #146 (phụ huynh, tuổi 8, 7 đoạn), nút "Tạo học liệu còn thiếu":

| Bản truyện | Lần bấm | Kết quả của loại `CauseEffect` |
|---|---|---|
| #287 | 3 | Cả 3 lần trả 409 `CAUSE_EFFECT_VALIDATION_FAILED` |
| #294 (đoạn 1 đổi "Cậu ấy hơi nhút nhát và đi sau." thành "Vì hơi nhút nhát, cậu ấy đi sau.") | 1 | Tạo được |

Mỗi lần bấm, `ListeningInteractionGenerator.GenerateAsync` gọi AI tối đa 2 lượt (`ArtifactMaxAttempts` mặc định 2). Log 4 ngày gần nhất không có lỗi này ở truyện khác.

Hậu quả:

- Thiếu một loại bắt buộc thì không xác nhận được phần nghe, nên không duyệt được truyện.
- Mỗi lần bấm hỏng vẫn tốn token. Cả buổi test dùng 60.320 token.
- **Không biết AI sai ở đâu.** `Failure(...)` có đặt `Data["ValidationCode"]`, nhưng ba nơi gọi trực tiếp bắt lỗi rồi ném `ConflictException(ex.Message)`, làm mất dữ liệu đó. Chỉ job nền ghi được `ValidationCode`.
- **Người dùng không biết phải làm gì.** `UserFacingMessages.Translate` không có mã này nên trả câu chung "Yêu cầu chưa thực hiện được…".

### Nguyên nhân gốc: chưa xác định

Các giả thuyết, đều chưa có bằng chứng trực tiếp:

1. Thẻ dài hơn 10 tiếng (`LENGTH_LIMIT`). Câu lệnh của các loại tuổi 10 đã được viết rõ "mỗi âm tiết tiếng Việt là một đơn vị, nhãn 3–8, tối đa 10" (commit `74d6a61e`); câu lệnh của `CauseEffect` thì chưa.
2. Truyện ít câu nêu rõ nguyên nhân, nên AI diễn giải câu trích (`QUOTE_NOT_FOUND`) hoặc dùng một câu cho cả hai vế (`PAIR_INVALID`).
3. AI trích câu nằm sau điểm dừng (`QUOTE_NOT_FOUND`).

Vì vậy phần A (ghi log) là bắt buộc. Phần B sửa theo giả thuyết và phải được kiểm lại bằng số liệu từ phần A.

## 2. Mục tiêu

1. Mỗi lượt AI bị loại ở mọi luồng tạo tương tác nghe đều có log nêu đủ mã luật và trường bị sai.
2. Câu lệnh `CauseEffect` nêu rõ mọi điều mà luật kiểm.
3. Khi một loại tương tác nghe hỏng, người dùng biết loại nào hỏng và nên làm gì.

## 3. Không làm

- Không nới luật kiểm `ValidateCauseEffect`, giới hạn 10 tiếng hay số cặp.
- Không tăng số lượt thử AI.
- Không bỏ `CauseEffect` khỏi bộ bắt buộc của tuổi 8 và không cho bỏ qua loại hỏng. Nếu log cho thấy có truyện thật sự không làm được loại này thì bàn ở spec riêng.
- Không đưa lỗi của luồng bấm nút vào tab "Lỗi AI". Tab này đọc từ bảng job; luồng bấm nút không có job nên cần chỗ lưu mới và migration.
- Không đổi câu lệnh của loại khác, API, DTO hay schema.

**Phản mục tiêu:** log chứa nội dung truyện hoặc văn bản AI sinh ra; nội dung chưa đạt luật được lưu để "cho qua".

## 4. Phương án

| Phương án | Ưu | Nhược |
|---|---|---|
| **1. Log trong `GenerateAsync` (chọn)** | Một chỗ, phủ đủ job và ba luồng bấm nút; thấy từng lượt, kể cả lượt đầu hỏng rồi lượt sau qua | Thêm tham số logger tùy chọn vào hàm dựng |
| 2. Truyền `ValidationCode` qua `ConflictException` rồi log ở middleware | Không đụng generator | Sửa ba nơi; chỉ thấy lỗi đầu tiên của lượt cuối |
| 3. Nới luật (12 tiếng, 2 cặp) | Dễ qua hơn | Chưa biết có đúng nguyên nhân; đổi trải nghiệm của bé |

## 5. Quy tắc

### A. Ghi log mỗi lượt bị loại (Core API)

- `ListeningInteractionGenerator` nhận thêm tham số cuối `ILogger<ListeningInteractionGenerator>? logger = null`. DI tự cấp; các chỗ dựng trực tiếp không phải sửa.
- Ghi một dòng `Warning` mỗi khi `ValidationFailures` tăng, gồm cả hai nhánh: AI API trả `AI_OUTPUT_INVALID` và kết quả sai luật.
- Mẫu log:

  `Listening output rejected StoryId={StoryId} VersionId={VersionId} Type={Type} TargetAge={TargetAge} Attempt={Attempt} Errors={Errors}`

- `Attempt` là `state.ProviderCalls`. `Errors` là chuỗi `Code@ItemIndex:Field` nối bằng `, `, ví dụ `LENGTH_LIMIT@0:options[2].text`. Bỏ phần không có giá trị. Nhánh `AI_OUTPUT_INVALID` ghi `SCHEMA_INVALID`.
- Chỉ ghi mã và tên trường. Không ghi nội dung truyện, thẻ, câu trích hay thông báo lỗi của AI API.
- Lượt đạt luật thì không ghi.

### B. Câu lệnh `CauseEffect` (AI API)

Trong `ListeningGenerationContract.Template`, thay câu lệnh của `CauseEffect` bằng:

> Pick exactly three cause-and-effect pairs from the story already heard, meaning only blocks up to and including afterBlockId. Each pair has an effect (what happened) and a cause (why). Word limits count whitespace-separated units (each Vietnamese syllable is one unit): every effect and cause text is a short label of 3 to 8 units (hard limit 10), never the full story sentence, for example cause 'Thỏ hơi nhút nhát' and effect 'Thỏ đi phía sau'. The full wording goes only in sourceQuote, which is one continuous passage copied verbatim from the story, never paraphrased or joined from separate places. The cause and the effect of a pair use different quotes. When the story does not say 'vì' or 'nên', use two nearby events where the first clearly leads to the second; never invent a reason. All six texts are different and the three pairs are about different events. The cause text must read naturally after 'Vì' and the effect after 'nên', without repeating those words. matchFeedback praises the child's connections without grading words. If previousErrors contains LENGTH_LIMIT, shorten the texts; QUOTE_NOT_FOUND, copy the quotes again exactly from blocks up to afterBlockId; PAIR_INVALID, use six different texts and two different quotes in each pair.

- Giữ tên phiên bản `story-causeeffect-v1` như lần đổi ở `74d6a61e`. Core lấy câu lệnh từ AI API cho mỗi yêu cầu mới. Job đang chạy dở vẫn dùng câu lệnh đã ghim.
- Schema trả về không đổi.

### C. Thông báo cho người dùng (Core API)

`UserFacingMessages.Translate` nhận mã `<LOẠI>_VALIDATION_FAILED` của cả 27 giá trị `ListeningInteractionType`:

- `CAUSE_EFFECT_VALIDATION_FAILED`: "AI chưa tạo được tương tác “Nối nguyên nhân và kết quả” đạt yêu cầu. Bạn hãy thử tạo lại; nếu vẫn lỗi, hãy sửa truyện để có vài câu nêu rõ nguyên nhân, ví dụ “Vì hơi nhút nhát, Thỏ đi phía sau.”"
- Các loại còn lại: "AI chưa tạo được tương tác “{tên loại}” đạt yêu cầu. Bạn hãy thử tạo lại; nếu vẫn lỗi, hãy liên hệ quản trị viên."

Tên loại lấy đúng theo `LISTENING_TYPE_LABELS` của Frontend (`src/app/types/aiStory.ts`). `QUIZ_VALIDATION_FAILED` và `VOCABULARY_VALIDATION_FAILED` giữ như hiện nay. Mã HTTP vẫn là 409, log của middleware vẫn giữ mã gốc.

Frontend ghép sẵn câu của máy chủ, nên màn hình sẽ hiện: "Chưa hoàn tất tạo học liệu. AI chưa tạo được tương tác “Nối nguyên nhân và kết quả” đạt yêu cầu. …". Nhờ vậy không cần sửa Frontend.

## 6. File cần sửa

| File | Thay đổi |
|---|---|
| `src/Core/StoryPlatform.Application/Features/ListeningInteractions/Services/ListeningInteractionGenerator.cs` | Thêm logger, ghi log ở hai nhánh bị loại |
| `src/Core/StoryPlatform.Application/Common/Exceptions/UserFacingMessages.cs` | Thêm thông báo cho 27 loại |
| `src/AI/StoryPlatform.AI.Application/ContentGeneration/GenerateListeningInteractionHandler.cs` | Câu lệnh `CauseEffect` |
| `tests/StoryPlatform.UnitTests/Features/ListeningInteractions/ListeningInteractionGeneratorTests.cs` | Test phần A |
| `tests/StoryPlatform.UnitTests/Common/UserFacingMessagesTests.cs` | Test phần C |
| `tests/StoryPlatform.AI.IntegrationTests/ListeningHttpContractTests.cs` | Test phần B |

Không có file mới, migration hay cấu hình mới.

## 7. Trường hợp biên

- Lượt 1 sai, lượt 2 đạt: có một dòng log, kết quả vẫn được lưu như hiện nay.
- Một lượt sai nhiều luật: ghi đủ mọi lỗi trong cùng một dòng.
- AI API trả 429 hoặc mất kết nối: không phải lỗi luật, không ghi dòng log này, xử lý như hiện nay.
- Không có logger (test dựng trực tiếp): chạy bình thường.
- Job nền dùng lại `durableState`: `Attempt` tiếp tục tăng theo `ProviderCalls`.
- Nhà sáng tạo bấm tạo tương tác: nhận cùng thông báo; việc trả lại lượt giữ nguyên.

## 8. Test cần viết

1. `GenerateAsync_LogsEveryRejectedAttemptWithAllErrorCodes`: hai lượt đều sai, có 2 dòng `Warning` nêu loại, tuổi, số lượt, mã và trường.
2. `GenerateAsync_LogsRejectedAttempt_WhenRetrySucceeds`: lượt 1 sai, lượt 2 đạt, có đúng 1 dòng và vẫn trả kết quả.
3. `GenerateAsync_LogsSchemaInvalid_WhenAiOutputInvalid`.
4. `GenerateAsync_LogNeverContainsStoryOrAiText`: đặt một chuỗi riêng biệt trong truyện và trong thẻ, log không chứa chuỗi nào.
5. `GenerateAsync_DoesNotLog_WhenFirstAttemptIsValid`.
6. `Translate_NamesTheListeningType_ForEveryValidationFailure`: chạy qua mọi giá trị enum, không loại nào trả câu chung, câu có tên loại.
7. `Translate_CauseEffectFailure_SuggestsStatingTheCause`: đúng nguyên văn ở mục 5C.
8. `Translate_QuizAndVocabularyFailures_AreUnchanged`.
9. `CauseEffect_prompt_states_core_limits_and_quote_rules`: câu lệnh có "each Vietnamese syllable is one unit", "hard limit 10", "up to and including afterBlockId", và ba mã `LENGTH_LIMIT`, `QUOTE_NOT_FOUND`, `PAIR_INVALID`.

Chạy: `dotnet build StoryPlatform.slnx`, `StoryPlatform.UnitTests`, `StoryPlatform.IntegrationTests`, `StoryPlatform.AI.IntegrationTests`. Không sửa kỳ vọng của test cũ.

## 9. Kiểm trên prod sau deploy

Phải deploy **cả Core API và AI API**, thứ tự nào cũng được.

1. Khôi phục #146, đổi câu ở đoạn 1 về như bản #287.
2. Tạo loại "Nối nguyên nhân và kết quả" 5 lần, dùng nút "Sinh lại" và từ chối đề xuất sau mỗi lần. Đạt khi ít nhất 4/5 lần thành công.
3. Đọc log `Listening output rejected` để biết mã luật sai thật. Nếu chưa đạt 4/5, sửa tiếp theo mã đó, không đoán thêm.
4. Kiểm số lượt tạo truyện không đổi và chất lượng các cặp: nguyên nhân đúng với truyện, không bịa.

Ước tính khoảng 40.000–75.000 token. Không tốn lượt tạo truyện.

## 10. Tài liệu

`docs/API_FRONTEND_ACTOR_FLOWS.md`: ghi câu thông báo mới cho lỗi 409 của `artifacts/generate`.

## 11. Ràng buộc

- Nội dung vẫn phải qua đủ luật, guardrail và người duyệt trước khi tới trẻ.
- Không đọc, in hay chép `appsettings.*.json`, `.env`, connection string.
- Code trên nhánh mới tạo từ `origin/main`. Không commit hoặc push khi chưa được yêu cầu.
