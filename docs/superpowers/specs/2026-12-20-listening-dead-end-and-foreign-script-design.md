# Sửa truyện kẹt ở bước học liệu và chữ nước ngoài lọt vào truyện

Ngày: 2026-12-20. Trạng thái: **đã duyệt và đã code (Claude), chưa deploy**. Ảnh hưởng: Backend (Core API và AI API). Không đổi Frontend, database, endpoint hay DTO công khai.

Số dòng và tên hàm trong spec lấy theo `origin/main` tại `29db6ee0`.

## 1. Lý do

Kiểm thử trên prod ngày 2026-12-20 bằng truyện AI #148 (bé 8 tuổi, kèm học liệu).

| # | Hiện tượng | Bằng chứng |
|---|---|---|
| 1 | Truyện dừng ở bước 5/8, bấm "Thử lại" vẫn lỗi. Nội dung, từ vựng, câu đố và 4 trò nghe khác đã xong. Lượt AI đã bị trừ. | Job 804 lỗi 2 lần: `ALTERNATE_READING_VALIDATION_FAILED`, `ValidationCode=NOT_GROUNDED` |
| 2 | Dàn ý bản 1 có câu "Hai bạn nhỏ rất hào hứng准备chạy đua cùng gió". | Phản hồi của `POST /stories/148/outline/versions/1/regenerate` |

### Nguyên nhân gốc

**Lỗi 1.** Hai nơi dùng hai điều kiện khác nhau cho trò "Đọc luân phiên":

- **Lập kế hoạch** (`ListeningInteractionPlanner.CreateAge8`) xếp trò này khi truyện có ít nhất **một** đoạn có thoại.
- **Kiểm tra kết quả** (`ListeningInteractionRules.ValidateAlternateReading`) đòi ít nhất **hai** lượt thoại (`AlternateMinLines = 2`) của đúng hai nhân vật, nằm trước điểm neo.

Truyện #148 có 7 đoạn. `AssignZones` chia 6 đoạn đầu thành 5 vùng: `[1] [2] [3] [4] [5, 6]`. Không đoạn nào có 4 lượt thoại, nên `TakeBestDialogue` lấy vùng có thoại gần giữa nhất là đoạn 3. Số lượt thoại thật: đoạn 3 có 1, đoạn 4 có 2, đoạn 5 và 6 mỗi đoạn 1. AI được giao một đoạn không thể làm ra kết quả hợp lệ. Kế hoạch tính lại từ nội dung nên lần thử lại nào cũng ra đoạn 3.

Đây là kết luận từ việc chạy tay thuật toán trên nội dung thật của truyện; log chỉ ghi mã lỗi, không ghi đoạn được giao.

**Lỗi 2.** AI API không kiểm tra chữ viết của kết quả. `RuleBasedOutlineOutputGuardrail` và các bước đọc kết quả nội dung chỉ xét độ dài, dữ liệu cá nhân và chủ đề bị chặn.

## 2. Mục tiêu, không làm, phản mục tiêu

**Mục tiêu**
- Truyện không có đoạn phù hợp cho "Đọc luân phiên" vẫn hoàn tất, với các trò còn lại.
- Truyện đang kẹt vì lỗi này hoàn tất được khi bấm "Thử lại", không tốn thêm lượt và không gọi AI thêm cho trò đó.
- Dàn ý và nội dung truyện tiếng Việt không chứa chữ ngoài hệ Latin do AI tự thêm.

**Không làm**
- Không đổi cách chia vùng hay chọn đoạn (lý do ở mục 3).
- Không cho truyện đi tiếp khi một trò **khả thi** bị AI làm sai hết số lần thử. Lỗi đó giữ như cũ: dừng và cho thử lại miễn phí. Muốn bỏ qua phải lưu trạng thái "đã bỏ" vào database và sửa mọi nơi kiểm tra đủ bộ.
- Không đổi quy tắc trừ và hoàn lượt.
- Không kiểm chữ viết của từ vựng, câu đố và trò nghe.
- Không sửa nhãn "Chờ bạn duyệt dàn ý" khi truyện lỗi ở học liệu, số "truyện hoàn thành" và cách đếm "Lỗi AI". Đây là các việc riêng.

**Phản mục tiêu** (xảy ra là hỏng dù lỗi đã hết)
- Truyện đã có trò "Đọc luân phiên" hợp lệ bị báo thiếu, thừa hoặc phải tạo lại.
- Điểm neo của các trò khác bị lệch vùng.
- Nới `ValidateAlternateReading` để kết quả sai lọt tới bé.

## 3. Phương án đã cân nhắc cho lỗi 1

| Phương án | Được | Mất |
|---|---|---|
| **A. Bỏ trò khi vùng được giao không đủ hai lượt thoại (chọn)** | Dùng lại cơ chế `Optional` có sẵn. Truyện đang kẹt thoát được ngay. Vùng của các trò khác giữ nguyên. | Truyện như #148 có 4 trò thay vì 5, dù đoạn 4 làm được |
| B. Chọn vùng có hai lượt thoại | Giữ đủ 5 trò cho truyện mới | Vùng của các trò khác đổi theo. Ở #148, "Đọc luân phiên" sang đoạn 4, nơi một trò đã lưu đang neo. Kết quả là `ANCHOR_INVALID` hoặc `ANCHOR_OUT_OF_ZONE`, truyện vẫn kẹt |
| C. Bỏ qua mọi trò lỗi | Không truyện nào kẹt vì trò nghe | Cần cột mới và sửa nhiều nơi: duyệt truyện, media, gói của phụ huynh, bé đọc |

Chọn A vì an toàn cho truyện đã có và không cần dữ liệu mới. Từ 12/12 đến 20/12 log prod chỉ có một truyện dính lỗi này, nên số truyện mất một trò là ít.

## 4. Quy tắc

### 4.1. Điều kiện của "Đọc luân phiên" (Core)

File: `src/Core/StoryPlatform.Application/Features/ListeningInteractions/Services/ListeningInteractionPlanner.cs`

1. Trò này chỉ bắt buộc khi **cả hai** điều kiện đúng:
   - Không phải truyện chỉ có một người nói (`!HasOneSpeakerOnly`, như hiện tại).
   - Trong `item.Zones` có ít nhất một đoạn với `DialogueLineCount(đoạn) >= ListeningInteractionRules.AlternateMinLines`.
2. Kiểm tra ở `HasEnoughCharacters`, tức **sau** khi đã chia vùng. Không đạt thì trò chuyển sang `Optional`. Tách nhánh `AlternateReading` khỏi nhánh chung với `WhoSaidIt`; `WhoSaidIt` giữ nguyên điều kiện.
3. Đổi tên `HasEnoughCharacters` thành tên đúng nghĩa mới, ví dụ `IsFeasible`, và sửa chú thích đi kèm.
4. `TakeBestDialogue`, `AssignZones` và `CreateAge8` không đổi.

Các hệ quả sau đã có sẵn trong code, chỉ cần test xác nhận:

- `ProcessListeningAsync`: trò không còn trong `Items` nhưng thuộc bộ của tuổi thì job hoàn tất mà không gọi AI. Nhờ vậy #148 thoát khi bấm "Thử lại".
- `ItemsWithSaved`: truyện đã lưu trò này vẫn được giữ và kiểm tra như thường.
- `Optional` không ghi ra JSON, nhưng `Items` thì có. Job đang chạy đúng lúc deploy của truyện có kế hoạch thay đổi sẽ báo `LISTENING_SOURCE_STALE`; bấm "Thử lại" là chạy tiếp. Chấp nhận, vì các truyện này đằng nào cũng kẹt.

### 4.2. Lời nhắn cho người tạo truyện (Core)

`UnmetRequirement` phải có lời nhắn khi trò bị bỏ vì thiếu lượt thoại, để người tự viết biết cần thêm gì. Xét theo thứ tự:

| Tình huống | Lời nhắn |
|---|---|
| Không có thoại | Giữ câu hiện tại |
| Chỉ một người nói | Giữ `SecondSpeakerNeed` |
| Vùng được giao không đủ hai lượt thoại | `hãy thêm vào đoạn {n} ít nhất hai câu thoại ngắn trong dấu ngoặc kép của hai nhân vật` |

`{n}` là số thứ tự (từ 1) của đoạn có thoại đầu tiên trong vùng của trò; vùng không có đoạn thoại nào thì lấy đoạn đầu của vùng. Vùng lấy từ `plan.Optional`. Câu này ghép vào mẫu "Muốn có tương tác “Đọc luân phiên”: … Nếu không thêm thì bộ sẽ không có tương tác này." đang có.

Với truyện tự viết của nhà sáng tạo, `CreatorManualLearningService` và `CreatorManualListeningService` đòi đủ 5 trò. Truyện thiếu lượt thoại sẽ bị chặn ngay từ đầu kèm lời nhắn trên, thay vì gọi AI rồi lỗi. Đây là hành vi đã có với truyện thiếu nhân vật.

> **Đã thay thế:** quy tắc "đòi đủ 5 trò" ở đoạn trên được thay bằng mục 4.1 của `2026-12-20-creator-manual-learning-fairness-design.md`. Truyện từ 6 đoạn bỏ qua trò không làm được; chỉ truyện 2–5 đoạn bị chặn.

### 4.3. Chặn chữ ngoài hệ Latin (AI API)

File mới: `src/AI/StoryPlatform.AI.Application/ContentGeneration/ForeignScriptCheck.cs`

```csharp
public static class ForeignScriptCheck
{
    // Ném JsonException("AI_OUTPUT_FOREIGN_SCRIPT") khi output có chữ lạ.
    public static void EnsureVietnamese(string? language, string source, params string?[] output);
}
```

1. Chỉ áp dụng khi `language` là `vi` (không phân biệt hoa thường, chấp nhận `vi-VN`). Ngôn ngữ khác thì bỏ qua.
2. Chữ lạ là ký tự `Rune.IsLetter` nằm ngoài `U+0041–U+024F` và `U+1E00–U+1EFF`. Số, dấu câu, emoji và dấu tổ hợp không phải chữ nên không bị xét.
3. Chữ lạ đã có trong `source` (nội dung người dùng gửi, dàn ý hoặc truyện gốc) thì cho qua. Người dùng có thể cố ý đặt tên nhân vật như vậy.
4. Thông báo lỗi và log chỉ có mã cố định, không chứa nội dung truyện.

`JsonException` đã nằm trong nhóm được gọi lại của cả hai bộ chạy, nên không cần thêm vòng lặp. Chỗ gọi:

| Nơi | Vị trí | `source` | `output` |
|---|---|---|---|
| `GenerateOutlineHandler.HandleAsync` | Ngay sau khi tạo `response`, trước `_outputGuardrail.Validate` | Ô người dùng nhập (`StoryParameters`, sở thích, mục tiêu đọc hiểu). **Không** tính dàn ý trước: nếu bản cũ dính chữ lạ thì viết lại phải sạch | Tiêu đề, mở đầu, diễn biến, kết thúc |
| `GenerateStoryContentHandler` | Trong hàm `deserialize` truyền cho executor | Tham số truyện và dàn ý đã duyệt | Mọi trường chữ của `StoryContentDto` mà người đọc thấy |
| `RefineStoryContentHandler` | Như trên | Truyện gốc gửi vào | Như trên |

Hết số lần thử thì lỗi đi theo đường "AI trả kết quả hỏng" hiện có: nguồn lỗi là hệ thống, người dùng thử lại miễn phí. Không thêm mã lỗi mới ra API.

## 5. Trường hợp biên

| Trường hợp | Kết quả mong đợi |
|---|---|
| Vùng `[5, 6]`, mỗi đoạn một lượt thoại | Bỏ trò. Prompt yêu cầu các lượt nằm trong một đoạn |
| Đoạn có hai lượt bằng gạch đầu dòng | Giữ trò (`DialogueLineCount` đã đếm gạch ngang) |
| Đoạn có hai lượt nhưng cùng một người nói | Vẫn giữ trò và AI có thể lỗi. Code không biết chắc ai nói. Ghi nhận là giới hạn còn lại |
| Truyện 2 đoạn, đoạn 1 có một lượt thoại | Kế hoạch tuổi 8 chỉ có trò này nên `Items` rỗng sau khi bỏ. Xem dưới |
| Dàn ý có tên "Anh-xtanh", "café", "Zoë" | Cho qua, đều là chữ Latin |
| Người dùng nhập nhân vật "小明" và AI dùng lại | Cho qua |
| AI chèn chữ Nga, Hàn, Nhật, Thái | Gọi lại AI |

**`Items` rỗng.** `ProcessListeningAsync` ném `INVALID_PHASE3_HANDOFF` khi `Items.Count == 0`, và `ParentStoryPackageProcessor` ném `LISTENING_PLAN_INFEASIBLE`. Để không tạo ngõ cụt mới: nếu bỏ trò làm `Items` rỗng và truyện còn ít nhất một chỗ trống, thay bằng một `InferenceQuestion` dùng chính vùng đó. `CreateAge8` đã làm như vậy với truyện không có thoại.

## 6. Test

Viết trước, chạy cho thấy fail, rồi mới sửa code.

**`ListeningInteractionPlannerTests`**
1. Truyện 7 đoạn có số lượt thoại `0,0,1,2,1,1,0`: `Items` không có `AlternateReading`, `Optional` có; vùng của bốn trò còn lại giống hệt khi trò chưa bị bỏ.
2. Cùng truyện, thêm lượt thoại thứ hai vào đoạn 3: `Items` có `AlternateReading` với vùng là đoạn 3.
3. Lời nhắn của truyện ở test 1 có "đoạn 3" và "Đọc luân phiên".
4. Đoạn có hai lượt bằng gạch đầu dòng: giữ trò.
5. Truyện 2 đoạn, đoạn 1 có một lượt thoại: `Items` là một `InferenceQuestion`.

**`ContentGenerationServiceTests`**
6. Job `AlternateReading` vừa được mở lại, nội dung chỉ có một lượt thoại trong vùng: xử lý job thì job hoàn tất, bốn trò kia tạo tiếp bình thường, truyện sang bước duyệt nội dung, AI không được gọi cho trò này. Bước mở lại job khi bấm "Thử lại" đã có test trong `LearningBatchPersistenceTests`.
7. Trò đã lưu mà kế hoạch mới chuyển sang `Optional` vẫn được giữ: dùng test có sẵn của `ItemsWithSaved` (`DroppedTypeIsKeptAsOptional_OnlyCountedWhenSaved_AndNotSerialized`), vì cơ chế chung cho mọi loại.

**`ForeignScriptCheckTests`** (dự án test của AI)
8. Câu thật "hào hứng准备chạy đua" bị chặn; chữ Nga, Hàn, Nhật, Thái bị chặn.
9. Đoạn tiếng Việt đủ dấu ở cả dạng dựng sẵn và tổ hợp, "café", emoji, ngoặc kép cong: cho qua.
10. Chữ lạ có trong `source`: cho qua. `language = "en"`: cho qua.

**`GenerateOutlineHandlerTests`, `StoryContentGenerationHandlerTests`**
11. Lần 1 có chữ Trung, lần 2 sạch: trả lần 2, AI được gọi hai lần. Làm cho dàn ý, nội dung và viết lại nội dung.
12. Mọi lần đều có chữ Trung: ném lỗi như khi JSON hỏng, thông báo không chứa nội dung truyện.

**Test cũ phải đổi dữ liệu.** `Story(...)` trong `ListeningInteractionPlannerTests` chỉ có một lượt thoại (`Thỏ hỏi: "Ai đó?"`) mà vẫn đòi có `AlternateReading`, tức là ghi lại đúng lỗi này. Thêm lượt thứ hai vào dữ liệu đó, **giữ nguyên mọi kỳ vọng**. Dữ liệu `Named(...)` trong cùng file cũng vậy và được sửa y như thế. Nếu `Friends(...)` trong `StoryCharacterNamesTests` hoặc `ListeningTestStory` gặp cùng vấn đề thì xử lý như vậy. Test cũ khác mà hỏng thì dừng và báo.

**Lệnh**

```powershell
dotnet build
dotnet test tests/StoryPlatform.UnitTests
dotnet test tests/StoryPlatform.AI.UnitTests
dotnet test tests/StoryPlatform.AI.IntegrationTests
```

## 7. File được sửa

- `src/Core/.../ListeningInteractions/Services/ListeningInteractionPlanner.cs`
- `src/AI/StoryPlatform.AI.Application/ContentGeneration/ForeignScriptCheck.cs` (mới)
- `src/AI/StoryPlatform.AI.Application/ContentGeneration/StoryContentGenerationHandlers.cs`
- `src/AI/StoryPlatform.AI.Application/OutlineGeneration/GenerateOutlineHandler.cs`
- Các file test ở mục 6.

Không sửa prompt, rules, schema, seed hay cấu hình.

## 8. An toàn trẻ em

- Không nới luật nào. `ValidateAlternateReading`, guardrail dàn ý, kiểm duyệt vùng xám và bước phụ huynh duyệt giữ nguyên.
- Kiểm tra chữ viết chạy **trước** guardrail, nên kết quả gọi lại vẫn đi qua đủ các bước kiểm tra.

## 9. Triển khai và kiểm chứng trên prod

Cần deploy cả Core API (lỗi 1) và AI API (lỗi 2), thứ tự nào cũng được. Không có migration.

1. Mở truyện #148, bấm "Thử lại": phải sang bước duyệt nội dung, số lượt vẫn là 0.
2. Dùng tiếp #148 để thử sửa đoạn, tạo lại học liệu, tranh và giọng đọc, đối chiếu lượt và token.
3. Xong thì chuyển #148 vào thùng rác.

Lỗi 2 không tái hiện theo ý muốn được nên trên prod chỉ theo dõi; bằng chứng chính là test 8 đến 12.

## 10. Tài liệu cần cập nhật

Đổi trạng thái spec này sau khi code xong. Không tài liệu API nào đổi.
