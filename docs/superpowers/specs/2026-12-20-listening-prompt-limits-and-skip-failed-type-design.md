# Thiết kế: câu lệnh tương tác nghe nêu đủ giới hạn, và một loại hỏng không chặn các loại sau

Ngày: 2026-12-20. Phạm vi: Backend (Core API, AI API) và Frontend.

Trạng thái: đã duyệt và đã code ngày 2026-12-20 (Claude code theo yêu cầu của người dùng); đã deploy cùng ngày (PR Backend #344, Frontend #209).

Tiếp theo spec `2026-12-20-cause-effect-listening-failure-design.md` (PR Backend #343, đã deploy).

## 1. Lý do

Kiểm trên prod ngày 2026-12-20 với truyện #146, bản #295 (tuổi 8), sau khi deploy #343:

| Loại | Số lần yêu cầu | Thành công | Lượt AI bị loại (theo log) |
|---|---|---|---|
| `CauseEffect` ("Nối nguyên nhân và kết quả") | 6 | 6 | 4 lượt, đều `PAIR_INVALID@0:options` |
| `InferenceQuestion` ("Suy luận từ chi tiết") | 2 | 1 | 3 lượt: cả 3 có `LENGTH_LIMIT@0:options[0].text`, 2 lượt có thêm `LENGTH_LIMIT@0:passage` |

### Vấn đề 1: luật kiểm có giới hạn mà câu lệnh không nói

- `InferenceQuestion`: luật giới hạn đáp án 12 tiếng (`InferenceAnswerMaxWords`), câu lệnh không nhắc. Đây là nguyên nhân trực tiếp của lần hỏng.
- Đối chiếu luật với câu lệnh của mọi loại cho thấy còn thiếu ở sáu loại khác (bảng mục 5B).

### Vấn đề 2: `PAIR_INVALID` không nói rõ sai gì

Mã này dùng cho ba lỗi khác nhau, đều ghi trường `options`: sai số cặp, hai thẻ trùng chữ, và hai vế của một cặp dùng cùng câu trích. Log không phân biệt được, AI cũng không biết phải sửa gì ở lượt hai.

Giả thuyết: AI dùng cùng một câu cho cả hai vế, ví dụ "Cậu ấy hơi nhút nhát và đi sau." Giả thuyết này chưa được chứng minh; phần A giúp kiểm chứng.

### Vấn đề 3: ví dụ trong câu lệnh lấy từ chính truyện test

Câu lệnh `CauseEffect` có ví dụ "Thỏ hơi nhút nhát" / "Thỏ đi phía sau", trùng với truyện #146. Cả 5 đề xuất đều mở đầu bằng cặp này. Vì vậy kết quả 6/6 ở trên có thể cao hơn thực tế, và với truyện khác AI có thể chép ví dụ vào.

### Vấn đề 4: một loại hỏng chặn các loại sau

`GenerateNextMissingListeningAsync` luôn làm `missing[0]`. Loại đó hỏng thì API trả 409 và Frontend dừng. Trên prod, `InferenceQuestion` hỏng nên `CauseEffect` không được tạo trong lần bấm đó. Nếu loại đầu hỏng mãi, nút này không bao giờ tạo được các loại sau.

## 2. Mục tiêu

1. Câu lệnh nêu đủ giới hạn mà luật kiểm ở những loại còn thiếu.
2. Log và `previousErrors` phân biệt được ba lỗi của `PAIR_INVALID`.
3. Một lần bấm "Tạo học liệu còn thiếu" thử hết các loại còn thiếu, rồi báo loại nào chưa tạo được.

## 3. Không làm

- Không nới luật, giới hạn số tiếng hay số cặp. Không tăng số lượt thử AI của mỗi loại.
- Không cho duyệt truyện khi còn thiếu loại bắt buộc.
- Không đổi thứ tự loại, không nhớ loại hỏng giữa hai lần bấm. Bấm lại thì thử lại từ đầu danh sách còn thiếu.
- Không đổi job nền sinh tương tác cho gói truyện, nút "Sinh lại", từ vựng và câu hỏi.
- Không đổi luồng tạo toàn bộ (`missingListeningOnly: false`).
- Không có migration hay cấu hình mới.

**Phản mục tiêu:** màn hình báo "đã tạo đủ" khi còn loại hỏng; lỗi mạng hoặc hết hạn mức AI bị coi là "loại hỏng" rồi gọi AI tiếp.

## 4. Phương án cho vấn đề 4

| Phương án | Ưu | Nhược |
|---|---|---|
| **1. Frontend gửi danh sách loại cần bỏ qua, Backend trả loại vừa hỏng (chọn)** | Mỗi request vẫn ngắn; Backend không phải nhớ gì; bản cũ và mới chạy lẫn được | Thêm một trường request và một trường response |
| 2. Backend thử lần lượt mọi loại trong một request | Frontend gần như không đổi | Request dài trở lại, dễ bị ngắt kết nối, đúng lỗi mà PR #342 vừa sửa |
| 3. Backend nhớ loại hỏng trong bộ nhớ | Không đổi API | Mất khi khởi động lại, sai khi chạy nhiều máy, khó biết khi nào thử lại |

## 5. Quy tắc

### A. Tách trường lỗi của `PAIR_INVALID` (Core API)

Trong `ValidateCauseEffect`, giữ nguyên mã `PAIR_INVALID`, chỉ đổi tên trường:

| Lỗi | Trường |
|---|---|
| Sai số cặp hoặc vai trò thẻ | `options` (như cũ) |
| Hai thẻ trùng chữ | `options.text` |
| Hai vế của một cặp cùng câu trích | `options.sourceQuote` |

Thứ tự kiểm và việc chấp nhận hay loại một kết quả không đổi. Vẫn dừng sớm khi sai số cặp hoặc trùng chữ; nếu sai cả hai thì báo cả hai. Nhiều cặp cùng lỗi câu trích thì chỉ báo một lần.

### B. Câu lệnh (AI API)

Sửa trong `ListeningGenerationContract.Template`. Không đổi schema trả về và tên phiên bản câu lệnh.

**Câu dùng chung.** Thêm vào phần mở đầu chung của mọi loại, ngay trước câu "On previousErrors…":

> Every word limit counts whitespace-separated units: each Vietnamese syllable is one unit. Count the units of every limited field before answering.

Các câu tương tự đã có ở từng loại vẫn giữ nguyên.

**Từng loại.** Câu in nghiêng là câu thêm vào cuối câu lệnh hiện có, trừ khi ghi khác.

| Loại | Luật đang thiếu trong câu lệnh | Câu thêm |
|---|---|---|
| `InferenceQuestion` | Đáp án tối đa 12 tiếng | *Every answer, correct or not, is a short phrase of 4 to 10 units (hard limit 12), never a long sentence; put the reasoning in explanation. If three sentences exceed 40 units, use two; if two still exceed 40, choose another passage. On previousErrors: LENGTH_LIMIT on passage means a shorter passage of two or three sentences; LENGTH_LIMIT on options means shorten that answer; CLUE_INVALID means exactly three non-overlapping phrases copied verbatim from the passage; NOT_INFERENCE means reword the correct answer so it is not a phrase of the passage.* |
| `SceneTitle` | Mỗi tiêu đề phải có từ của truyện | *Every title names a character, object or action using words from the story.* |
| `AlternateReading` | Tên người nói tối đa 3 tiếng | *speaker is at most 3 units.* |
| `EventOrdering:Age7` | Sự kiện phải theo thứ tự truyện | *List the events in increasing story order with order 1,2,3.* |
| `CharacterTrial` | Tình huống tối đa 40 tiếng, lí do tối đa 12 tiếng | *situation is at most 40 units in total; each reason text is at most 12 units, all different.* |
| `FindWrongDetail` | Câu gốc tối đa 60 tiếng, lựa chọn tối đa 6 tiếng | *originalQuote is at most 60 units; every choice text and wrongDetail are at most 6 units; wrongDetail appears exactly once in retold.* |
| `WhatIf` | Câu trích nguyên văn, kết cục tối đa 12 tiếng | *decisionQuote is copied verbatim; each outcome text is at most 12 units, all different; the reasoning goes only in because.* |

**`CauseEffect`.** Ba thay đổi:

1. Thay ví dụ `cause 'Thỏ hơi nhút nhát' and effect 'Thỏ đi phía sau'` bằng `cause 'Trời mưa rất to' and effect 'Lan ở trong nhà' (this only shows the form; never reuse it)`.
2. Thay câu `The cause and the effect of a pair use different quotes.` bằng: *The cause and the effect of a pair never share the same sourceQuote. When one story sentence holds both, split it: quote only the words of the cause for the cause and only the words of the effect for the effect, each copied verbatim.*
3. Thay phần `PAIR_INVALID, use six different texts and two different quotes in each pair.` bằng: *PAIR_INVALID on options.sourceQuote, give the cause and the effect of every pair two different quotes; PAIR_INVALID on options.text, make all six texts different; PAIR_INVALID on options, return exactly three pairs.*

Cách tách câu ở điểm 2 đã hợp luật hiện nay: câu trích chỉ cần là một đoạn liền mạch có trong truyện, không cần trọn câu.

### C. Bỏ qua loại hỏng (Core API)

**Request.** `GenerateArtifactsRequestDto` thêm `skipListening`, kiểu danh sách `{ type, targetAge }`, có thể `null`. Chỉ có tác dụng khi `missingListeningOnly: true`.

- Không gửi hoặc `null`: giữ hành vi hiện nay, loại hỏng trả 409.
- Gửi danh sách, kể cả rỗng: bật cách xử lý mới bên dưới.
- Mục không nằm trong danh sách còn thiếu thì bỏ qua, không báo lỗi.
- `type` không phải tên loại hợp lệ: 400.
- Danh sách dài tối đa 50 mục, quá thì 400.

**Xử lý khi có `skipListening`:**

1. Tính danh sách còn thiếu như hiện nay, bỏ các loại nằm trong `skipListening`, rồi làm loại đầu tiên còn lại.
2. Loại đó hỏng vì nội dung AI không đạt luật (`<LOẠI>_VALIDATION_FAILED`): trả 200 kèm `listeningFailed`. Không lưu gì cho loại đó; bản cũ của nó, nếu có, giữ nguyên.
3. Mọi lỗi khác vẫn trả như hiện nay và không bị coi là loại hỏng: 429, mất kết nối AI, truyện vừa bị đổi, `LISTENING_CONTEXT_MISSING`, `LISTENING_PLAN_INFEASIBLE`, `LISTENING_TYPE_NOT_IN_PLAN`.

**Response.** `ArtifactGenerationResultDto` thêm `listeningFailed`, có thể `null`:

| Trường | Ý nghĩa |
|---|---|
| `type` | Tên loại, ví dụ `InferenceQuestion` |
| `targetAge` | Tuổi của bộ tương tác |
| `message` | Câu cho người dùng, lấy từ `UserFacingMessages.Translate` |

Khi có `skipListening`, `listeningRemaining` là số loại **còn phải thử**: không tính loại trong `skipListening` và loại vừa hỏng. `success` vẫn là `true` vì request đã xử lý xong.

Bước dọn tương tác cũ không gắn tuổi (`RetireUntaggedListeningAsync`) chỉ chạy khi thật sự không còn loại nào thiếu, tính cả loại bị bỏ qua.

Loại hỏng vẫn ghi log `Listening output rejected` như hiện nay.

### D. Nút "Tạo học liệu còn thiếu" (Frontend)

Trong `generateMissingLearning` của `useStoryReview.ts`:

1. Mỗi request phần nghe gửi `skipListening` gồm các loại đã hỏng trong lần bấm này. Request đầu gửi danh sách rỗng.
2. Nhận `listeningFailed` thì thêm vào danh sách và làm tiếp. Điều kiện dừng giữ như cũ: `listeningRemaining` bằng 0, không giảm, hoặc đủ 12 request.
3. Làm xong thì tải lại truyện một lần như hiện nay. Nếu có loại hỏng, hiện thông báo màu cảnh báo:
   - Một loại: `{message của loại đó} Các phần đã tạo xong vẫn được giữ.`
   - Nhiều loại: `AI chưa tạo được {n} tương tác: “{tên 1}”, “{tên 2}”. Các phần đã tạo xong vẫn được giữ; bấm lại để thử tiếp.` Tên lấy từ `LISTENING_TYPE_LABELS`; hai tuổi cùng hỏng một loại thì chỉ ghi tên một lần, `n` là số tên.
   - Nếu không có phần nào được tạo trong lần bấm này thì bỏ vế "Các phần đã tạo xong vẫn được giữ" (trường hợp nhiều loại còn lại "Bấm lại để thử tiếp.").
4. Sau khi tải lại, nếu bản thảo đã đổi thì ưu tiên thông báo "Bản thảo đã thay đổi…" như hiện nay.
5. Lỗi mạng, 429 hay lỗi khác: dừng ngay và báo như hiện nay.

Trong lúc chờ vẫn hiện "Đang tạo tương tác khi nghe, còn N phần…".

### Chạy lẫn bản cũ và mới

| Frontend | Backend | Kết quả |
|---|---|---|
| Cũ | Mới | Như hiện nay: loại hỏng trả 409 |
| Mới | Cũ | Backend bỏ qua trường lạ và trả 409, Frontend báo lỗi như hiện nay |

Thứ tự deploy tùy ý.

### Token

Một lần bấm có thể tốn nhiều token hơn khi có loại hỏng, vì các loại sau cũng được thử. Mức tối đa không đổi: 12 request, mỗi loại tối đa 2 lượt AI. Số lượt tạo truyện không bị trừ.

## 6. File cần sửa

**Backend**

| File | Thay đổi |
|---|---|
| `src/Core/StoryPlatform.Application/Features/ListeningInteractions/Services/ListeningInteractionRules.Age8.cs` | Phần A |
| `src/AI/StoryPlatform.AI.Application/ContentGeneration/GenerateListeningInteractionHandler.cs` | Phần B |
| `src/Core/StoryPlatform.Application/Features/StoryReview/DTOs/ReviewDtos.cs` | `SkipListening`, `ListeningFailed` và hai record nhỏ |
| `src/Core/StoryPlatform.Application/Features/StoryReview/Services/LearningArtifactService.cs` | Phần C |
| `tests/StoryPlatform.UnitTests/Features/ListeningInteractions/ListeningInteractionRulesAge8Tests.cs` | Test phần A |
| `tests/StoryPlatform.AI.IntegrationTests/ListeningHttpContractTests.cs` | Test phần B |
| `tests/StoryPlatform.UnitTests/StoryReviewListeningTests.cs` | Test phần C |
| `docs/API_FRONTEND_ACTOR_FLOWS.md` | Hai trường mới |

**Frontend**

| File | Thay đổi |
|---|---|
| `src/app/types/aiStory.ts` | Hai trường mới |
| `src/app/features/story-workflow/useStoryReview.ts` | Phần D |
| `src/tests/unit/story-workflow/storyReviewLearningFeedback.test.ts` | Test phần D |

Không tạo file code mới.

## 7. Trường hợp biên

- Mọi loại còn thiếu đều nằm trong `skipListening`: không gọi AI, trả `listeningCount: 0`, `listeningRemaining: 0`, `listeningFailed: null`.
- Loại cuối cùng hỏng: `listeningRemaining: 0`, Frontend dừng và báo loại hỏng, không báo "đã tạo đủ".
- Loại đang lỗi thời mà tạo lại hỏng: bản cũ giữ nguyên, kiểm tra nội dung vẫn báo chưa đạt, truyện chưa duyệt được.
- Tương tác mới làm loại khác trùng điểm dừng: danh sách còn thiếu được tính lại như hiện nay. Loại đã hỏng vẫn bị bỏ qua trong lần bấm này.
- Đang chạy mà 429: Frontend dừng, các phần đã lưu vẫn còn.
- Truyện có bộ tương tác của nhiều tuổi: bỏ qua theo cặp loại và tuổi, không bỏ qua cùng loại ở tuổi khác.

## 8. Test cần viết

**Core API**

1. `CauseEffect_SameQuoteOnBothCards_NamesTheQuoteField`: `PAIR_INVALID`, trường `options.sourceQuote`.
2. `CauseEffect_DuplicateText_NamesTheTextField`: trường `options.text`.
3. `CauseEffect_WrongPairCount_KeepsTheOptionsField`.
4. `CauseEffect_OneSentenceSplitIntoTwoQuotes_IsAccepted`: hai phần của cùng một câu truyện được chấp nhận.
5. `GenerateMissing_WithSkipList_ReportsTheFailedTypeAndKeepsGoing`: lần một trả `listeningFailed`; lần hai gửi loại đó trong `skipListening` thì tạo loại kế tiếp.
6. `GenerateMissing_WithoutSkipList_StillThrowsConflict`.
7. `GenerateMissing_RemainingExcludesSkippedAndFailedTypes`.
8. `GenerateMissing_AllMissingTypesSkipped_CallsNoAi`.
9. `GenerateMissing_FailedStaleType_KeepsTheOldInteraction`.
10. `GenerateMissing_SkipMatchesTypeAndAge`.
11. `GenerateMissing_ProviderErrorWithSkipList_IsNotReportedAsFailedType`: lỗi mạng vẫn ném ra.
12. `GenerateMissing_SkippedTypeStillMissing_DoesNotRetireUntaggedRows`.
13. `GenerateMissing_InvalidSkipType_IsRejected` và danh sách quá 50 mục bị từ chối.

**AI API**

14. `Every_template_defines_the_word_unit`: mọi loại có "each Vietnamese syllable is one unit".
15. `Templates_state_every_core_word_limit` (chạy theo từng loại): `InferenceQuestion` có "hard limit 12" và "40"; `CharacterTrial` có "40 units", "12 units"; `FindWrongDetail` có "60 units", "6 units"; `WhatIf` có "12 units"; `SceneTitle` có "words from the story"; `AlternateReading` có "3 units"; `EventOrdering:Age7` có "increasing story order".
16. `CauseEffect_prompt_uses_a_neutral_example_and_explains_split_quotes`: không còn "nhút nhát", có "never reuse it", `options.sourceQuote`, `options.text`.

**Frontend**

17. Một loại hỏng rồi loại sau thành công: request thứ hai gửi đúng `skipListening`; thông báo cảnh báo có tên loại hỏng.
18. Hai loại hỏng: thông báo nêu số lượng và đủ tên, không lặp tên.
19. Loại cuối hỏng: không hiện "Đã tạo đủ học liệu".
20. Không tạo được phần nào: thông báo không nói "Các phần đã tạo xong vẫn được giữ".
21. Lỗi mạng giữa chừng: dừng và báo như cũ.

**Kỳ vọng cũ được phép đổi (cần người dùng đồng ý khi duyệt spec):** trong `storyReviewLearningFeedback.test.ts`, hai chỗ so đúng nội dung request phần nghe (dòng 91 và 153) thêm `skipListening: []`. Các test cũ khác giữ nguyên; nếu hỏng thì dừng và báo.

Chạy: `dotnet build StoryPlatform.slnx`, bốn bộ test `UnitTests`, `IntegrationTests`, `AI.UnitTests`, `AI.IntegrationTests`; Frontend `npm run build` và `npm test`.

## 9. Kiểm trên prod sau deploy

Cần deploy Core API, AI API và Frontend. Đăng nhập tài khoản phụ huynh.

1. Trên #146, bản có câu "Cậu ấy hơi nhút nhát và đi sau.":
   - "Sinh lại" `InferenceQuestion` 5 lần, bỏ đề xuất sau mỗi lần. Đạt khi ít nhất 4/5 thành công.
   - "Sinh lại" `CauseEffect` 5 lần. Đạt khi ít nhất 4/5 thành công và có không quá 2 lượt `PAIR_INVALID` trong log.
2. Trên một truyện tuổi 8 khác, không phải truyện Thỏ Bông: "Sinh lại" `CauseEffect` 3 lần. Đạt khi không đề xuất nào chứa ví dụ trong câu lệnh và các cặp bám truyện.
3. Sửa một câu để nhiều loại bị lỗi thời, rồi bấm "Tạo học liệu còn thiếu". Nếu có loại hỏng thì các loại sau vẫn phải được tạo. Trường hợp hỏng không chủ động tạo ra được trên prod; nếu không gặp thì dựa vào test tự động và ghi rõ là chưa kiểm được.
4. Số lượt tạo truyện không đổi. Trả truyện test về thùng rác.

Ước tính khoảng 100.000–180.000 token, không tốn lượt tạo truyện. Ước tính dựa trên khoảng 8.000–15.000 token mỗi lần tạo ở các đợt trước, chưa đo riêng từng loại.

Các loại tuổi 7, 9 và 10 chỉ được kiểm bằng test tự động về câu lệnh; chất lượng thật theo dõi qua log `Listening output rejected`.

## 10. Ràng buộc

- Nội dung vẫn phải qua đủ luật, guardrail và người duyệt trước khi tới trẻ.
- Log chỉ có mã luật và tên trường, không có nội dung truyện hay văn bản AI.
- Không đọc, in hay chép `appsettings.*.json`, `.env`, connection string.
- Code trên nhánh mới tạo từ `origin/main` ở mỗi repo. Không commit hoặc push khi chưa được yêu cầu.
- Khi code, sửa luôn dòng "Trạng thái" của spec `2026-12-20-cause-effect-listening-failure-design.md` thành đã deploy (PR #343).
