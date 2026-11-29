# Tương tác lúc nghe cho bé 10 tuổi — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Bé 10 tuổi (nhóm 9-10) nghe truyện sẽ gặp đúng 5 tương tác riêng của tuổi 10 (Câu đố logic, Bảng so sánh giống và khác, Lập kế hoạch giải quyết vấn đề, Khám phá chuỗi hệ quả, Ghép các tuyến truyện), không dùng chung với tuổi khác.

**Architecture:** Dùng lại khung `TargetAge` và nhóm 9-10 đã có từ tuổi 9. Thêm 5 loại mới (`LogicPuzzle`, `CompareTable`, `ProblemPlan`, `ConsequenceChain`, `ParallelTracks`); cả năm loại đều **chấm trên máy chủ** (không có lời tự do, không có ghi âm), bé được chọn lại 1 lần, lần hai vẫn chưa được thì hiện đáp án mẫu. Dùng lại các vai trò thẻ `Node`, `Card` của tuổi 9, thêm vai trò `Fact`, và **một cột JSON mới** `LayoutJson` cho hai loại có cấu trúc riêng (Câu đố logic, Ghép tuyến truyện). Mọi nội dung cho trẻ do AI soạn nháp rồi người duyệt xác nhận.

**Tech Stack:** .NET 10, EF Core (PostgreSQL), xUnit + Moq, dịch vụ AI riêng ở `src/AI`, Gemini TTS (kèm mốc chữ qua STT).

**Spec:** `C:\Users\Admin\Downloads\Tương tác truyện cho trẻ 6–10 tuổi – Tớ Kể Chuyện.docx`, mục "10 tuổi" và "Nguyên tắc chung". Nền tảng: `docs/superpowers/plans/2026-12-03-age-8-…`, `2026-12-04-age-9-listening-interactions.md`.

## Global Constraints

- Mỗi tuổi có 5 tương tác, **không trùng nhau giữa các tuổi**; bé chỉ thấy bộ đúng tuổi mình.
- Mỗi tương tác gắn với nội dung truyện, không thêm trò chơi phụ.
- Không hiện điểm hay chữ "sai" cho bé; kết quả lưu cho phụ huynh xem.
- Chạy trên web, bé thao tác bằng ngón tay hoặc chuột: **kéo thả có phương án chạm** (chạm thẻ rồi chạm ô), ô thả to, không dùng đường nối mỏng làm điểm thả.
- Mọi nội dung cho trẻ (dữ kiện, thẻ đặc điểm, thẻ hành động, ưu và hạn chế, thẻ sự kiện, điểm gặp nhau) **soạn sẵn từ trước**: AI soạn nháp, người duyệt xác nhận; guardrail an toàn không bị bỏ qua.
- Chọn lại **1 lần** cho cả năm loại; chỉ các phần chưa hợp mới được đặt lại; lần hai chưa được thì hệ thống hiện đáp án mẫu và giải thích rồi truyện chạy tiếp (dùng lại `ChildListeningContent.MaxChoiceAttempts = 2`).
- Kế hoạch (`ProblemPlan`) có nhiều đáp án hợp lý: không báo sai cứng, chỉ tô sáng bước không khả thi hoặc sai thứ tự.
- Không đổi hành vi của bộ tuổi 6, 7, 8, 9.
- Không áp migration lên DB thật trong plan này; chỉ tạo migration và test.

## Năm tương tác của tuổi 10 (thiết kế đề xuất)

| # | Loại (enum) | Bé làm gì | Dữ liệu chính | Chấm / kết quả |
|---|---|---|---|---|
| 1 | Câu đố logic (`LogicPuzzle = 23`) | Đọc 3–4 dữ kiện lấy từ truyện, đọc một câu hỏi ("Ai đến đầu tiên?"), chọn 1 trong 3–4 đáp án | `Prompt` = câu hỏi, option `Fact` (dữ kiện, `SourceQuote` nguyên văn), 3–4 option đáp án (1 `IsMatch`), `Explanation` = các bước suy ra, `LayoutJson` = {"usedFacts":[chỉ số dữ kiện dùng]} | Đúng khi chọn đúng đáp án; giải thích từng bước và **tô sáng dữ kiện đã dùng**; chưa đúng → gợi ý, chọn lại 1 lần; lần 2 hiện đáp án |
| 2 | Bảng so sánh giống và khác (`CompareTable = 24`) | Phân loại 6–8 thẻ đặc điểm vào 3 cột: chỉ có ở A, chung, chỉ có ở B | 2 option `Node` (hai nhân vật hoặc hai tình huống, có hình), 6–8 option `Card` (`CorrectOrder` 1 = chỉ A, 2 = chung, 3 = chỉ B; `SourceQuote` căn cứ; `Feedback` = giải thích bằng chi tiết truyện) | Chấm từng thẻ; thẻ xếp chưa đúng → giải thích bằng chi tiết truyện, sửa 1 lần; lần 2 hiện bảng mẫu |
| 3 | Lập kế hoạch giải quyết vấn đề (`ProblemPlan = 25`) | Đọc vấn đề, mục tiêu và ràng buộc; chọn 3–4 trong 6 thẻ hành động xếp vào các ô theo thứ tự | `Prompt` = vấn đề + mục tiêu + ràng buộc, 6 option `Card` (`IsMatch` = khả thi; `Feedback` = ưu điểm; `Counterpoint` = hạn chế), `AcceptedOrdersJson` = các kế hoạch hợp lý (danh sách chỉ số thẻ theo thứ tự, dùng lại cột của SentenceBuilder) | Hợp lệ khi chuỗi thẻ nằm trong các kế hoạch chấp nhận; thẻ không khả thi và bước sai thứ tự được **tô sáng**, không nói "sai"; đọc ưu và hạn chế từng bước; sửa 1 lần; lần 2 hiện một kế hoạch mẫu |
| 4 | Khám phá chuỗi hệ quả (`ConsequenceChain = 26`) | Từ một sự kiện đầu chuỗi, kéo 3 trong 5–6 thẻ vào các ô nối bằng mũi tên theo thứ tự "vì… nên…" | `SourceQuote` = sự kiện đầu chuỗi (`Prompt` = cách nói lại), 3 thẻ chuỗi (`Role.Card`, `IsMatch`, `CorrectOrder` 1..3, `Feedback` = câu "Vì … nên …" nối với thẻ trước), 2–3 thẻ gây nhiễu (`Feedback` = vì sao không thuộc chuỗi) | Chấm từng mối nối; mối nối chưa hợp sáng lên, thử lại 1 lần; khi xong đọc lại chuỗi thành câu và giải thích thẻ gây nhiễu |
| 5 | Ghép các tuyến truyện (`ParallelTracks = 27`) | Hai hàng hành trình của hai nhân vật, mỗi hàng có sự kiện điền sẵn và 2 ô trống, cùng 1 ô "điểm gặp nhau"; kéo 4–5 thẻ vào ô trống đúng hàng, đúng thứ tự và vào "điểm gặp nhau" | 2 option `Node` (nhân vật có hình), 4–5 option `Card` (1–2 gây nhiễu), `LayoutJson` = hai hàng (sự kiện điền sẵn, vị trí ô trống, thẻ đúng), thẻ "điểm gặp nhau", câu giải thích "Vì A làm… nên B…" | Chấm từng ô; ô chưa hợp sáng lên kèm gợi ý, thử lại 1 lần; xong đọc giải thích và hiện mũi tên nối hai hàng |

## Quyết định thiết kế (đề xuất, bạn có thể đổi trước khi làm)

| Câu hỏi | Chốt trong plan |
|---|---|
| Bộ tuổi 10 là bộ thứ hai của nhóm 9-10 | Thêm `10` vào `ListeningAgeCatalog.BuiltAges` ở **task cuối**. Từ đó truyện nhóm 9-10 từ 2 đoạn trở lên **bắt buộc có cả bộ tuổi 9 và bộ tuổi 10**; truyện 9-10 đã có phải sinh bù bộ tuổi 10 bằng `artifacts/generate`. Mỗi truyện nhóm 9-10 sinh thêm 5 job (tổng 10 job). `ListeningAgeSets.AgesIn(9-10) = [9, 10]` đã sẵn. |
| Cột mới | `ListeningInteraction.LayoutJson` (text, null). Chỉ `LogicPuzzle` (`usedFacts`) và `ParallelTracks` (hai hàng) dùng. Ba loại còn lại dùng lại cột đã có (`CorrectOrder`, `AcceptedOrdersJson`, `Counterpoint`). |
| Vai trò thẻ mới | `ListeningOptionRole.Fact = 6` (dữ kiện của Câu đố logic). Dùng lại `Node = 4`, `Card = 5` của tuổi 9. |
| Cột của Bảng so sánh | Mã hóa bằng `CorrectOrder`: 1 = chỉ A, 2 = chung, 3 = chỉ B (A, B là hai option `Node` theo `SortOrder`). Tên cột "chỉ có ở A / chung / chỉ có ở B" do hệ thống hiển thị theo tên hai nhân vật. |
| Kế hoạch nhiều đáp án hợp lý | `AcceptedOrdersJson` liệt kê 2–3 kế hoạch hợp lý (mỗi kế hoạch 3–4 chỉ số thẻ khả thi, theo thứ tự). Bé hợp lệ khi chuỗi của bé bằng một kế hoạch chấp nhận. Gợi ý khi chưa hợp lệ: thẻ không khả thi (theo `IsMatch = false`) và vị trí đầu tiên mà chuỗi lệch khỏi **mọi** kế hoạch chấp nhận (so tiền tố). |
| Ghép tuyến truyện không áp dụng cho mọi truyện | Tài liệu: chỉ hiện với truyện có hai nhân vật chính có hành trình riêng. **Planner chỉ xếp `ParallelTracks` khi truyện có ≥ 2 tên riêng cùng xuất hiện trong ≥ 3 đoạn khác nhau.** Khi không đủ, bộ tuổi 10 của truyện đó chỉ có **4 tương tác** (giống cách tuổi 8 bỏ "Đọc luân phiên" khi truyện không có lời thoại); luật "đủ bộ" của người duyệt tính theo kế hoạch. **Cần bạn chốt:** tài liệu nói dùng "Bảng so sánh" làm dự phòng — plan hiểu là *bỏ tương tác thứ 5* thay vì sinh hai bảng so sánh; nếu bạn muốn bảng so sánh thứ hai, báo mình sửa Task 4. |
| Thứ tự ưu tiên khi truyện ngắn | `LogicPuzzle → ConsequenceChain → CompareTable → ProblemPlan → ParallelTracks` (truyện ít chỗ neo thì lấy từ đầu danh sách). |
| Vùng đặt (AssignZones) | `LogicPuzzle` ở vùng sớm nhất có nhiều dữ kiện (≥ 3 mốc thời gian / thứ tự); `CompareTable` vùng đã giới thiệu cả hai nhân vật; `ProblemPlan` vùng có vấn đề/ràng buộc (giữa truyện); `ConsequenceChain` vùng muộn; `ParallelTracks` vùng muộn nhất (cần đủ hành trình hai nhân vật). Nếu không đủ thông tin, dùng cách chia vùng đều của các tuổi trước. |
| Hàm chấm | Pure functions mới, dùng lại ở cả luật (kiểm đáp án mẫu hợp lệ) và máy chủ chấm: `PlanGrader`, `ChainGrader`, `CompareGrader`, `ParallelTracksDefinition`, `PuzzleLayout`. |
| Mốc chữ khi đọc | `NeedsWordTimings`: câu hỏi và dữ kiện của Câu đố logic, vấn đề của Lập kế hoạch, sự kiện đầu chuỗi và các câu "vì… nên…" có mốc từng chữ. |
| Sinh | Truyện nhóm 9-10 sinh hai bộ (tuổi 9, tuổi 10); handler AI thêm `("9-10", 10)` vào bảng loại cho phép. |
| Seed | Thêm truyện mẫu **903** (nhóm 9-10, 6 đoạn, hai nhân vật có hành trình riêng, có mốc thứ tự, vấn đề có ràng buộc, chuỗi nhân quả) và bộ tuổi 10 của nó. Truyện 902 và bộ tuổi 9 giữ nguyên (902 sẽ thiếu bộ tuổi 10 như 901 đang thiếu bộ tuổi 9; chỉ ảnh hưởng readiness, không ảnh hưởng test seed). Id kế tiếp: tương tác **945–949**, thẻ **984** trở đi. |
| Code cũ không còn dùng | Giữ nguyên, không dọn trong plan này. |

## File Structure

- `src/Shared/StoryPlatform.Contracts/AI/Models/ListeningAgeCatalog.cs` — thêm 10 (task cuối).
- `src/Core/StoryPlatform.Domain/Enums/ListeningInteractionType.cs`, `ListeningOptionRole.cs` — loại 23–27, vai trò `Fact = 6`.
- `src/Core/StoryPlatform.Domain/Entities/ListeningInteraction.cs` (`LayoutJson`) + cấu hình EF.
- `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AddAge10ListeningInteractions.cs` — migration (EF sinh).
- `.../ListeningInteractions/Services/`: `PuzzleLayout.cs`, `ParallelTracksDefinition.cs`, `Age10Graders.cs` (gom `PlanGrader`, `ChainGrader`, `CompareGrader`) (**mới**), `ListeningInteractionRules.Age10.cs` (**mới**), và sửa `ListeningInteractionPlanner.cs`, `ListeningInteractionRules.cs`, `ListeningInteractionAiMapper.cs`, `ListeningInteractionMapper.cs`, `ListeningAudioParts.cs`, `ListeningMediaRequirements.cs`.
- `src/Shared/StoryPlatform.Contracts/AI/Models/StoryContentModels.cs`, `Responses/GenerationResponses.cs`; `src/AI/.../GenerateListeningInteractionHandler.cs`, `GenerationEnums.cs`, `PromptTemplateProvider.cs`.
- `src/Core/.../ReadingSessions/ChildListeningContent.cs`, `DTOs/ChildReadingDtos.cs`, `DTOs/ChildListeningDtos.cs`, `Services/ChildListeningService.cs`, `Services/ParentReadingFeedbackService.cs`, `DTOs/ParentReadingFeedbackDtos.cs`.
- `src/Core/.../StoryReview/Services/StoryReviewService.Listening.cs`, `DTOs/ReviewDtos.cs`, `MediaGeneration/Services/MediaGenerationService.ListeningMedia.cs`.
- `Database/Seed/11_stories.sql`, `13_story_versions.sql`, `60_…`, `61_…` (+ các seed phụ trợ của truyện mới, xem Task 12).
- `docs/api/age-10-interactions-api-test-guide.html` — **mới** (Task 12, cần bạn duyệt; thư mục bị `.gitignore` chặn).

---

### Task 1: Dịch vụ AI nhận bộ tuổi 10

**Việc này làm gì (nói dễ hiểu):** Dịch vụ AI hiện chỉ biết tuổi 9 cho nhóm 9-10. Task này dạy nó rằng nhóm 9-10 còn có tuổi 10 với 5 loại riêng, để các yêu cầu sinh tuổi 10 sau này không bị từ chối.

**Cần thêm / còn thiếu:**
- Đã có: bảng `TypesByAge` trong `ListeningGenerationContract`, `AllowedTypes(band, age)`, kiểm `targetAge` ở handler.
- Cần thêm: `("9-10", 10)` → 5 loại mới; handler từ chối loại tuổi 10 khi `targetAge != 10`; kiểm nhóm 9-10 cho loại mới trong hàm kiểm nhóm tuổi.
- Còn thiếu / ngoài phạm vi: schema và prompt (Task 6).

**Files:**
- Modify: `src/AI/StoryPlatform.AI.Application/ContentGeneration/GenerateListeningInteractionHandler.cs`
- Test: `tests/StoryPlatform.AI.IntegrationTests/ListeningHttpContractTests.cs`, test unit AI sẵn có của handler

**Interfaces:**
- Produces: `ListeningGenerationContract.AllowedTypes("9-10", 10)` = {"LogicPuzzle","CompareTable","ProblemPlan","ConsequenceChain","ParallelTracks"}.

- [ ] **Step 1: Viết test thất bại** — nhóm 9-10 + tuổi 10 nhận 5 loại mới; tuổi 10 + loại của tuổi 9 bị từ chối; loại tuổi 10 + `targetAge = 9` hoặc nhóm 6-8 bị từ chối; hành vi tuổi 6–9 không đổi.
- [ ] **Step 2: Chạy test, thấy thất bại.**
- [ ] **Step 3: Cài đặt** như mục "Cần thêm".
- [ ] **Step 4:** `dotnet test tests/StoryPlatform.AI.IntegrationTests` và `…AI.UnitTests`. Kết quả mong đợi: PASS.

---

### Task 2: Mô hình dữ liệu cho năm loại mới

**Việc này làm gì (nói dễ hiểu):** Thêm vào cơ sở dữ liệu chỗ chứa cho năm loại tương tác mới: năm tên loại, một vai trò thẻ mới (dữ kiện), và một ô lưu "bố cục" (JSON) cho câu đố logic và ghép tuyến truyện. Chưa đổi hành vi nào.

**Cần thêm / còn thiếu:**
- Đã có: `ListeningInteractionType` đến 22, `ListeningOptionRole` đến `Card = 5` (lưu dạng chữ), `RelationsJson`, `Counterpoint`, `AcceptedOrdersJson`.
- Cần thêm: enum `LogicPuzzle = 23`, `CompareTable = 24`, `ProblemPlan = 25`, `ConsequenceChain = 26`, `ParallelTracks = 27`; `ListeningOptionRole.Fact = 6`; `ListeningInteraction.LayoutJson`; cấu hình EF; migration; `LayoutJson` trong `ListeningInteractionDraft`, mapper hai chiều (`ListeningInteractionMapper`).
- Còn thiếu / ngoài phạm vi: luật và chấm (các task sau).

**Files:**
- Modify: `src/Core/StoryPlatform.Domain/Enums/ListeningInteractionType.cs`, `ListeningOptionRole.cs`, `Entities/ListeningInteraction.cs`, `Infrastructure/Persistence/Configurations/ListeningInteractionConfiguration.cs`, `ListeningInteractions/Models/ListeningInteractionModels.cs`, `ListeningInteractionMapper.cs`
- Create: migration `<timestamp>_AddAge10ListeningInteractions` (+ `.Designer.cs`, snapshot cập nhật) — **do `dotnet ef migrations add` sinh**
- Test: `tests/StoryPlatform.UnitTests/Age10ListeningMigrationTests.cs` (**mới**, theo mẫu `Age9ListeningMigrationTests.cs`)

**Interfaces:**
- Produces: `ListeningInteraction.LayoutJson : string?`, `ListeningInteractionDraft.LayoutJson : string?`, vai trò `Fact`.

- [ ] **Step 1: Viết test thất bại** — snapshot có cột `LayoutJson` (text, null); enum số khớp (23–27, `Fact = 6`); `Resolve` giữ `LayoutJson` hai chiều; cột cũ không đổi.
- [ ] **Step 2: Chạy test, thấy thất bại.**
- [ ] **Step 3: Cài đặt**, rồi sinh migration:

```powershell
dotnet ef migrations add AddAge10ListeningInteractions --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api
```
  Kiểm migration chỉ `AddColumn LayoutJson`.
- [ ] **Step 4:** `dotnet build` và `dotnet test --filter "FullyQualifiedName~Age10ListeningMigration|FullyQualifiedName~ListeningInteractionMapper"`. Kết quả mong đợi: PASS.

---

### Task 3: Hàm thuần — chấm kế hoạch, chuỗi, bảng so sánh, tuyến truyện, bố cục câu đố

**Việc này làm gì (nói dễ hiểu):** Viết các "cái cân" nhỏ, dễ thử: kiểm một kế hoạch có hợp lệ không và chỗ nào lệch, kiểm chuỗi nhân quả từng mối nối, kiểm mỗi thẻ so sánh vào đúng cột, kiểm từng ô của hai hàng hành trình, đọc bố cục câu đố logic. Luật kiểm tra (Task 5) và máy chủ chấm (Task 9–10) cùng dùng các hàm này nên không lệch nhau.

**Cần thêm / còn thiếu:**
- Đã có: `SentenceOrders` (đọc `AcceptedOrdersJson`), `RelationMap` (mẫu parse JSON), `EditorSentences` (mẫu hàm chấm thuần).
- Cần thêm (không phụ thuộc DB):
  - `PlanGrader.Grade(accepted, feasible, chosen)` → `PlanGrade(Valid, InfeasibleCards, FirstDivergence)`: `Valid` khi `chosen` bằng một kế hoạch; `FirstDivergence` = vị trí đầu tiên lệch khỏi **mọi** kế hoạch theo tiền tố (null nếu mọi bước đều là tiền tố của một kế hoạch); `Model(accepted)` = kế hoạch đầu tiên.
  - `ChainGrader.Grade(chainOrder, placed)` → từng mối nối đúng/sai: ô i đúng khi thẻ ở ô i là thẻ có `CorrectOrder = i`; thẻ gây nhiễu luôn sai.
  - `CompareGrader.Grade(columns, placed)` → thẻ nào đặt đúng cột (cột 1/2/3); thẻ chưa đặt tính là chưa đúng.
  - `ParallelTracksDefinition` (record + `TryParse`, `IsValid`, `Grade`): hai hàng, mỗi hàng 3–4 sự kiện có sẵn xen 2 ô trống, ô gặp nhau; `Grade` trả từng ô (hàng, vị trí) đúng/sai.
  - `PuzzleLayout.TryParse(json)` → `UsedFacts` (chỉ số dữ kiện); `IsValid(factCount)`.
- Còn thiếu / ngoài phạm vi: luật nội dung và nối vào dịch vụ.

**Files:**
- Create: `.../Services/PuzzleLayout.cs`, `ParallelTracksDefinition.cs`, `Age10Graders.cs` (xem "File Structure")
- Test: `tests/StoryPlatform.UnitTests/Features/ListeningInteractions/Age10PureFunctionsTests.cs` (**mới**)

**Interfaces:**
- Produces:

```csharp
public sealed record PlanGrade(bool Valid, IReadOnlyList<int> InfeasibleCards, int? FirstDivergence);
public static class PlanGrader
{
    public static PlanGrade Grade(IReadOnlyList<IReadOnlyList<int>> accepted, IReadOnlySet<int> feasible, IReadOnlyList<int> chosen);
    public static IReadOnlyList<int> Model(IReadOnlyList<IReadOnlyList<int>> accepted);
}
public static class ChainGrader
{
    public static IReadOnlyList<bool> Grade(IReadOnlyDictionary<int, int> chainOrderByCard, IReadOnlyList<int> placedCards);
}
public static class CompareGrader
{
    public static IReadOnlyDictionary<int, bool> Grade(IReadOnlyDictionary<int, int> columnByCard, IReadOnlyDictionary<int, int> placedColumnByCard);
}
public sealed record TrackSlot(int Row, int Position, int CardIndex);
public sealed record ParallelTracksDefinition(...) { public bool IsValid(int nodeCount, int cardCount); public IReadOnlyList<bool> Grade(...); }
public sealed record PuzzleLayout(IReadOnlyList<int> UsedFacts) { public bool IsValid(int factCount); public static PuzzleLayout? TryParse(string? json); }
```

- [ ] **Step 1: Viết test thất bại** — Plan: trúng kế hoạch, đúng thẻ nhưng sai thứ tự (lệch ở vị trí đầu), có thẻ không khả thi, chọn thiếu hoặc thừa số thẻ, tiền tố hợp lệ nhưng chưa đủ; Chain: đúng cả ba, hai mối nối đảo, thẻ gây nhiễu chen vào; Compare: mỗi thẻ đúng/sai, thẻ chưa đặt; Tracks: hợp lệ/không hợp lệ (ô trống ≠ 2 mỗi hàng, chỉ số thẻ ngoài miền, thẻ dùng hai lần), chấm từng ô; Layout: JSON hỏng → null, chỉ số ngoài miền → không hợp lệ.
- [ ] **Step 2: Chạy test, thấy thất bại.**
- [ ] **Step 3: Cài đặt** thuần, không DI, không DB.
- [ ] **Step 4:** `dotnet test --filter "FullyQualifiedName~Age10PureFunctions"`. Kết quả mong đợi: PASS.

---

### Task 4: Planner bộ tuổi 10

**Việc này làm gì (nói dễ hiểu):** Quyết định truyện nhóm 9-10 có tương tác nào của tuổi 10 và đặt sau đoạn nào: câu đố logic ở chỗ có nhiều mốc thứ tự, bảng so sánh sau khi hai nhân vật đã xuất hiện, kế hoạch ở chỗ nhân vật gặp vấn đề, chuỗi hệ quả ở đoạn muộn, ghép tuyến truyện chỉ khi truyện có hai nhân vật cùng đi qua nhiều đoạn.

**Cần thêm / còn thiếu:**
- Đã có: `ListeningInteractionPlanner` (6–9), `AssignZones`, `FindDialogueBlockIds`.
- Cần thêm: `CreateAge10`; thứ tự ưu tiên ở bảng "Quyết định thiết kế"; hàm `HasTwoJourneys(blocks)` (≥ 2 tên riêng viết hoa cùng xuất hiện trong ≥ 3 đoạn khác nhau); khi `HasTwoJourneys` sai thì `ParallelTracks` bị bỏ khỏi plan (bộ còn 4); `AssignZones` biết loại tuổi 10.
- Còn thiếu / ngoài phạm vi: nội dung hợp lệ của từng mục (Task 5).

**Files:**
- Modify: `.../Services/ListeningInteractionPlanner.cs` (`Create`, `CreateAge10`, `AssignZones`)
- Test: `tests/StoryPlatform.UnitTests/Features/ListeningInteractions/ListeningInteractionPlannerTests.cs`

**Interfaces:**
- Consumes: `StoryTextBlock`, `ListeningPlanItem`.
- Produces: `ListeningInteractionPlanner.Create(10, blocks)` trả plan `TargetAge = 10`, tối đa 5 mục, mỗi mục một vùng riêng.

- [ ] **Step 1: Viết test thất bại** — (a) truyện 6 đoạn có hai nhân vật qua nhiều đoạn → 5 mục đủ loại, 5 vùng khác nhau, `ParallelTracks` ở vùng muộn nhất; (b) truyện chỉ một nhân vật chính → 4 mục, không có `ParallelTracks`; (c) 2, 3, 4 đoạn → 1, 2, 3 mục theo thứ tự ưu tiên; (d) 1 đoạn → rỗng; (e) tuổi 9 và 11 không đổi; (f) không loại nào là "cuối truyện".
- [ ] **Step 2: Chạy test, thấy thất bại.**
- [ ] **Step 3: Cài đặt** như mục "Cần thêm".
- [ ] **Step 4:** `dotnet test --filter "FullyQualifiedName~ListeningInteractionPlanner"`. Kết quả mong đợi: PASS.

---

### Task 5: Luật kiểm tra bộ tuổi 10

**Việc này làm gì (nói dễ hiểu):** Mọi nội dung AI soạn phải qua bộ kiểm trước khi tới người duyệt. Task này viết bộ kiểm cho năm tương tác tuổi 10: dữ kiện lấy đúng từ truyện và đủ để suy ra đáp án, thẻ so sánh có căn cứ, ít nhất một kế hoạch hợp lý chỉ gồm thẻ khả thi, chuỗi nhân quả có đủ ba thẻ, hai hành trình khớp nhau và có điểm gặp.

**Cần thêm / còn thiếu:**
- Đã có: `ListeningInteractionRules.Validate`, `AppearsBefore`, `PositionBefore`, `CountWords`, `HasDuplicateText`, `ValidateFields`, `RequiredFeedback`, `Forbid`.
- Cần thêm (`ListeningInteractionRules.Age10.cs`):
  - **LogicPuzzle:** `Prompt` là câu hỏi kết thúc "?"; 3–4 option `Fact`, mỗi cái ≤ 12 từ, `SourceQuote` là câu nguyên văn trước neo mà dữ kiện được suy ra; 3–4 đáp án (không `Fact`), đúng 1 `IsMatch`, ≤ 6 từ, không trùng; `LayoutJson.usedFacts` hợp lệ, ≥ 2 dữ kiện, chỉ số trong miền; `Explanation` bắt buộc. Mã lỗi: `PUZZLE_FACTS_INVALID`, `OPTION_COUNT_INVALID`, `MATCH_RULE_INVALID`.
  - **CompareTable:** đúng 2 option `Node` (tên xuất hiện trước neo, có `ImageDescription`); 6–8 option `Card` ≤ 10 từ, không trùng; mỗi thẻ có `CorrectOrder ∈ {1,2,3}`, `SourceQuote` nguyên văn trước neo, `Feedback` không rỗng; mỗi cột có ≥ 1 thẻ; thẻ ở cột 1 hoặc 3 phải được căn cứ bởi câu có tên nhân vật tương ứng. Mã lỗi: `COMPARE_TABLE_INVALID`.
  - **ProblemPlan:** `Prompt` (vấn đề + mục tiêu + ràng buộc) ≤ 50 từ, căn cứ trong truyện; đúng 6 option `Card` ≤ 10 từ, không trùng, 4–5 thẻ khả thi (`IsMatch`) và 1–2 không khả thi; mỗi thẻ có `Feedback` (ưu) và `Counterpoint` (hạn chế); `AcceptedOrdersJson` có 1–3 kế hoạch, mỗi kế hoạch dài 3–4, chỉ số hợp lệ, không lặp, **chỉ gồm thẻ khả thi**. Mã lỗi: `PLAN_INVALID`, `TWO_SIDES_MISSING`.
  - **ConsequenceChain:** `SourceQuote` (sự kiện đầu chuỗi) nguyên văn trước neo; 5–6 option `Card`, đúng 3 `IsMatch` có `CorrectOrder` 1..3, 2–3 thẻ gây nhiễu không `IsMatch` và `CorrectOrder` null; thẻ chuỗi có `SourceQuote` nguyên văn của sự kiện **nằm sau** neo của thẻ trước (đúng thứ tự trong truyện, và chỉ dùng điều bé đã nghe: trước điểm neo); `Feedback` thẻ chuỗi là câu bắt đầu "Vì" và chứa "nên"; thẻ gây nhiễu có `Feedback`. Mã lỗi: `CHAIN_INVALID`.
  - **ParallelTracks:** 2 option `Node` (tên nhân vật, có hình); 4–5 option `Card`; `ParallelTracksDefinition` hợp lệ (mỗi hàng 3–4 sự kiện điền sẵn + 2 ô trống, thẻ cho ô trống và điểm gặp tham chiếu thẻ có thật, thẻ đúng nhiều hơn số ô trống 0–2 thẻ nhiễu); sự kiện điền sẵn là câu nguyên văn trước neo và có tên nhân vật của hàng; câu giải thích "Vì … nên …" bắt buộc. Mã lỗi: `TRACKS_INVALID`.
- Còn thiếu / ngoài phạm vi: kiểm "độ hợp lý" của lời giải thích (người duyệt lo); chất lượng ưu/nhược của kế hoạch.

**Files:**
- Create: `.../Services/ListeningInteractionRules.Age10.cs`
- Modify: `.../Services/ListeningInteractionRules.cs` (switch, `ValidateFields`, `RequiredFeedback`, ngoại lệ `Forbid` cho trường mới: `LayoutJson` chỉ cho `LogicPuzzle`/`ParallelTracks`; `CorrectOrder` cho `CompareTable`/`ConsequenceChain`; `Counterpoint` cho `ProblemPlan`; `AcceptedOrdersJson` cho `ProblemPlan`; vai trò `Fact`, `Node`, `Card` theo loại; ảnh cho `Node` của `CompareTable`/`ParallelTracks`), `…Models/ListeningInteractionModels.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ListeningInteractions/ListeningInteractionRulesAge10Tests.cs` (**mới**, theo mẫu `…Age9Tests.cs`, kèm test "phản hồi AI mẫu đạt luật")

**Interfaces:**
- Consumes: Task 3. Produces: mã lỗi mới `PUZZLE_FACTS_INVALID`, `COMPARE_TABLE_INVALID`, `PLAN_INVALID`, `CHAIN_INVALID`, `TRACKS_INVALID`.

- [ ] **Step 1: Viết test thất bại** — mỗi loại: một bản hợp lệ và mỗi luật bị vi phạm (đúng mã lỗi + trường); ca biên: 2 hoặc 5 dữ kiện, dữ kiện không nằm trong truyện, `usedFacts` ngoài miền, bảng có cột rỗng, thẻ cột sai căn cứ, kế hoạch dùng thẻ không khả thi, 5 hoặc 7 thẻ hành động, 2 hoặc 4 thẻ chuỗi, thẻ chuỗi sai thứ tự truyện, thẻ chuỗi dùng chi tiết sau neo, ô trống ≠ 2, thẻ dùng hai lần, hàng thiếu tên nhân vật.
- [ ] **Step 2: Chạy test, thấy thất bại.**
- [ ] **Step 3: Cài đặt.**
- [ ] **Step 4:** `dotnet test --filter "FullyQualifiedName~ListeningInteractionRules"`. Kết quả mong đợi: PASS (tuổi 6–9 không đổi).

---

### Task 6: Hợp đồng AI và prompt cho bộ tuổi 10

**Việc này làm gì (nói dễ hiểu):** Dạy dịch vụ AI cách soạn nháp năm loại mới: mỗi loại có một khuôn trả lời (schema) và một đoạn hướng dẫn riêng, và Core đổi câu trả lời của AI thành bản nháp để chạy bộ kiểm.

**Cần thêm / còn thiếu:**
- Đã có: `ListeningGenerationContract` (`Template`, `Schema`, `Validate`), `PromptType` đến 34, `GenerateListeningInteractionResponse`, `ListeningInteractionAiMapper`.
- Cần thêm: `PromptType` 35–39; DTO `LogicPuzzleItemDto`, `CompareTableItemDto`, `ProblemPlanItemDto`, `ConsequenceChainItemDto`, `ParallelTracksItemDto` và 5 danh sách trong `GenerateListeningInteractionResponse`; template + schema từng loại (mảng độ dài cố định, chỉ số nguyên có min/max, tên cột/vai trò bị ràng buộc); `ToDrafts` cho 5 loại (kể cả dựng `LayoutJson` và `AcceptedOrdersJson`); đăng ký trong `PromptTemplateProvider`.
- Còn thiếu / ngoài phạm vi: chất lượng nội dung thật (cần Gemini thật, ngoài môi trường test).

**Files:**
- Modify: `src/Shared/StoryPlatform.Contracts/AI/Models/StoryContentModels.cs`, `Responses/GenerationResponses.cs`; `src/AI/StoryPlatform.AI.Domain/Enums/GenerationEnums.cs`; `src/AI/StoryPlatform.AI.Application/ContentGeneration/GenerateListeningInteractionHandler.cs`; `src/AI/StoryPlatform.AI.Infrastructure/PromptCatalog/PromptTemplateProvider.cs`; `…/Services/ListeningInteractionAiMapper.cs`
- Test: `tests/StoryPlatform.AI.IntegrationTests/ListeningHttpContractTests.cs`, `tests/StoryPlatform.UnitTests/Features/ListeningInteractions/ListeningInteractionGeneratorTests.cs`, `…Age10Tests.cs` ("phản hồi AI mẫu → bản nháp → đạt luật")

**Interfaces:**
- Consumes: Task 1, 2, 5. Produces: `ListeningInteractionAiMapper.ToDrafts(response, type)` cho 5 loại mới; `ListeningGenerationContract.Schema/Template` cho 5 loại.

- [ ] **Step 1: Viết test thất bại** — mỗi loại: phản hồi mẫu qua `Validate` của schema; `ToDrafts` ra đúng số option, vai trò, `CorrectOrder`, `LayoutJson`, `AcceptedOrdersJson`; phản hồi sai khuôn (thiếu trường, chỉ số vượt miền, cột lạ) bị từ chối; hợp đồng HTTP AI nhận và trả đúng loại tuổi 10.
- [ ] **Step 2: Chạy test, thấy thất bại.**
- [ ] **Step 3: Cài đặt.**
- [ ] **Step 4:** `dotnet test tests/StoryPlatform.AI.IntegrationTests` và `tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ListeningInteractionGenerator|FullyQualifiedName~Age10"`. Kết quả mong đợi: PASS.

---

### Task 7: Audio và yêu cầu media cho năm loại mới

**Việc này làm gì (nói dễ hiểu):** Mỗi tương tác tuổi 10 cần giọng đọc sinh sẵn (câu hỏi, dữ kiện, thẻ, lời giải thích, câu "vì… nên…") và hình nhân vật cho bảng so sánh và hai hàng hành trình. Task này liệt kê đúng những gì cần sinh để bé chỉ thấy tương tác khi đủ media.

**Cần thêm / còn thiếu:**
- Đã có: `ListeningAudioParts` (danh sách phần audio theo loại, câu cố định), `ListeningMediaRequirements`, `NeedsWordTimings`, `MediaGenerationService.ListeningMedia`.
- Cần thêm: phần audio mới — `LogicPuzzle`: câu hỏi, từng dữ kiện, từng đáp án, giải thích; `CompareTable`: tên hai nhân vật, từng thẻ, giải thích từng thẻ; `ProblemPlan`: vấn đề, từng thẻ, `positive`/`limitation` từng thẻ (dùng lại khóa của tuổi 9); `ConsequenceChain`: sự kiện đầu, từng thẻ, câu nối "vì… nên…" của thẻ chuỗi, lời giải thích thẻ nhiễu; `ParallelTracks`: sự kiện điền sẵn, từng thẻ, giải thích "Vì A… nên B…". Hình: `Node` của `CompareTable` và `ParallelTracks` (như `RelationshipMap` của tuổi 9). Hướng dẫn cố định cho từng loại (`InstructionFor`). Mốc chữ cho các phần liệt kê ở bảng quyết định.
- Còn thiếu / ngoài phạm vi: giọng thật do worker tạo sau khi duyệt (Phase 5).

**Files:**
- Modify: `.../Services/ListeningAudioParts.cs`, `ListeningMediaRequirements.cs`; `…/MediaGeneration/Services/MediaGenerationService.ListeningMedia.cs` (nếu cần cho hình nút)
- Test: `tests/StoryPlatform.UnitTests/Features/ListeningInteractions/ListeningAudioPartsAge10Tests.cs` (**mới**), `tests/StoryPlatform.UnitTests/MediaGenerationServiceTests.Listening.cs`

**Interfaces:**
- Consumes: Task 2, 3. Produces: `ListeningAudioParts.For(interaction, options)` liệt kê đúng phần audio tuổi 10; `ListeningMediaRequirements.Missing(...)` thiếu `:i:` (hình) và `:a:` (audio) tương ứng.

- [ ] **Step 1: Viết test thất bại** — danh sách phần audio của mỗi loại đúng khóa và văn bản; thẻ không cần audio thì không có; media thiếu → interaction không tới bé; `NeedsWordTimings` đúng cho các phần liệt kê.
- [ ] **Step 2: Chạy test, thấy thất bại.**
- [ ] **Step 3: Cài đặt.**
- [ ] **Step 4:** `dotnet test --filter "FullyQualifiedName~ListeningAudioParts|FullyQualifiedName~MediaGenerationService"`. Kết quả mong đợi: PASS.

---

### Task 8: Gửi cho bé đúng bộ tuổi 10 (DTO nội dung)

**Việc này làm gì (nói dễ hiểu):** Quyết định bé 10 tuổi nhìn thấy gì khi tới một tương tác: dữ kiện và câu hỏi, hai cột và các thẻ, vấn đề và thẻ hành động, sự kiện đầu chuỗi và các thẻ, hai hàng hành trình. Quan trọng: **không được lộ đáp án** (cột đúng, thẻ khả thi, thứ tự chuỗi, thẻ nào ở ô nào).

**Cần thêm / còn thiếu:**
- Đã có: `ChildListeningContent` (lọc theo tuổi, ẩn khi thiếu media), `ReadingInteractionDto`, `ShuffleItems` (trộn cố định theo phiên), đường dựng DTO tuổi 9.
- Cần thêm: DTO mới trong `ReadingInteractionDto` (`Facts`, `Subjects` cho hai cột, `CompareCards`, `PlanCards`, `PlanSlots` (số ô), `ChainStart`, `ChainCards`, `Tracks` (hai hàng với ô trống), `MeetingSlot`); dựng cho 5 loại, thẻ trộn theo phiên, không có `IsMatch`/`CorrectOrder`/`Counterpoint`/`usedFacts`/`AcceptedOrders`; `Graded = true`; ẩn tương tác nếu bố cục hỏng (`LayoutJson` không hợp lệ, số thẻ sai) như cách tuổi 8/9 ẩn.
- Còn thiếu / ngoài phạm vi: nộp câu trả lời (Task 9–10).

**Files:**
- Modify: `…/ReadingSessions/ChildListeningContent.cs`, `DTOs/ChildReadingDtos.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ReadingSessions/ChildListeningContentAge10Tests.cs` (**mới**)

**Interfaces:**
- Consumes: Task 2, 3, 7. Produces: các DTO ở trên; `ChildListeningContent.Build(...)` trả đúng loại tuổi 10 cho bé tuổi 10.

- [ ] **Step 1: Viết test thất bại** — bé 10 thấy bộ tuổi 10, bé 9 thấy bộ tuổi 9 (không lẫn); mỗi loại: có đủ trường cho giao diện và **không** có trường đáp án (kiểm bằng JSON tuần tự hóa); thẻ trộn ổn định trong một phiên; thiếu media hoặc bố cục hỏng → ẩn.
- [ ] **Step 2: Chạy test, thấy thất bại.**
- [ ] **Step 3: Cài đặt.**
- [ ] **Step 4:** `dotnet test --filter "FullyQualifiedName~ChildListeningContent"`. Kết quả mong đợi: PASS.

---

### Task 9: Nộp câu trả lời — Câu đố logic, Bảng so sánh, Lập kế hoạch, Chuỗi hệ quả

**Việc này làm gì (nói dễ hiểu):** Máy chủ nhận câu trả lời của bé, chấm bằng các hàm ở Task 3, rồi trả kết quả đúng theo từng loại: đúng thì khen và giải thích, chưa đúng thì gợi ý (không nói "sai") và cho chọn lại 1 lần, hết lượt thì hiện đáp án mẫu. Mỗi lần nộp được lưu cho phụ huynh.

**Cần thêm / còn thiếu:**
- Đã có: `ChildListeningService.SubmitAttemptAsync`, `ListeningInteractionAttempt` (`AnswerText`, `OrderedOptionIdsJson`, `IsMatch`), `Age9Result`/`Age8Result` (mẫu), `MaxChoiceAttempts`, khóa audio `RetryLookClose`/`RetryTry`/`RetryHear`.
- Cần thêm: trường request `Placements` dạng chung `{ SlotKey, CardOptionId }` (dùng lại `PlacementDto` của tuổi 9 nếu phù hợp, hoặc `SlotPlacementDto(string SlotKey, int CardOptionId)`); xử lý 4 loại trong `SubmitAttemptAsync`:
  - **LogicPuzzle:** `OptionId` là đáp án (không phải `Fact`); `IsMatch = option.IsMatch`; kết quả: `Explanation`, `UsedFactOptionIds` (chỉ khi đúng hoặc hết lượt), `CorrectOptionId` khi hết lượt.
  - **CompareTable:** `Placements` mỗi thẻ → cột (1/2/3), phải đủ mọi thẻ; chấm bằng `CompareGrader`; kết quả: `CardResults` (đúng/sai từng thẻ); `Feedback` của thẻ chỉ trả cho thẻ chưa đúng sau lần cuối hoặc hết lượt; **thẻ đã đúng khóa lại** ở lần chọn lại.
  - **ProblemPlan:** `Placements` các ô theo thứ tự 1..N (N = 3–4 = độ dài kế hoạch), thẻ không lặp; chấm bằng `PlanGrader`; kết quả: `Valid`, `InfeasibleOptionIds`, `FirstDivergence`, và (đã hợp lệ hoặc hết lượt) `Pros/Cons` từng bước đã chọn (`Feedback`, `Counterpoint` kèm audio) + `ModelPlanOptionIds` khi hết lượt.
  - **ConsequenceChain:** `Placements` ba ô theo thứ tự; chấm bằng `ChainGrader`; kết quả: `LinkResults`, đúng cả chuỗi → các câu "vì… nên…" kèm audio và giải thích thẻ nhiễu; hết lượt → chuỗi mẫu.
  - Kết quả dùng chung `Completed`, `Matched`, `CanRetry`, `Revealed` như tuổi 8/9. Kiểm đầu vào: số ô, thẻ lạ, thẻ lặp → `LISTENING_ANSWER_INVALID`.
- Còn thiếu / ngoài phạm vi: Ghép tuyến truyện (Task 10).

**Files:**
- Modify: `…/ReadingSessions/Services/ChildListeningService.cs`, `DTOs/ChildListeningDtos.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ReadingSessions/ChildListeningServiceAge10Tests.cs` (**mới**, theo mẫu `…Age9Tests.cs`)

**Interfaces:**
- Consumes: Task 3, 7, 8. Produces: `SubmitListeningAttemptRequestDto.Placements` (dùng chung), các trường kết quả mới trong `ListeningAttemptResultDto`; ký hiệu ô: `"slot:1"…` cho kế hoạch/chuỗi, `"column:1|2|3"` cho bảng so sánh (mỗi thẻ một phần tử).

- [ ] **Step 1: Viết test thất bại** — mỗi loại: đúng ngay → `Completed`, giải thích đúng; sai lần 1 → `CanRetry`, không lộ đáp án; sai lần 2 → `Revealed`, có đáp án mẫu; đầu vào sai → 400; thẻ đã đúng không đổi được ở lần chọn lại (Compare, Chain); Plan: kế hoạch hợp lý khác với kế hoạch mẫu vẫn `Valid`; mọi attempt được lưu một dòng.
- [ ] **Step 2: Chạy test, thấy thất bại.**
- [ ] **Step 3: Cài đặt.**
- [ ] **Step 4:** `dotnet test --filter "FullyQualifiedName~ChildListeningService"`. Kết quả mong đợi: PASS.

---

### Task 10: Ghép các tuyến truyện — chấm theo ô

**Việc này làm gì (nói dễ hiểu):** Chấm tương tác phức tạp nhất: hai hàng hành trình song song với hai ô trống mỗi hàng và một ô "điểm gặp nhau". Mỗi ô chấm riêng; ô chưa hợp thì sáng lên kèm gợi ý, bé đặt lại chỉ những ô đó 1 lần; xong thì đọc giải thích "Vì A làm… nên B…" và hiện mũi tên nối hai hàng.

**Cần thêm / còn thiếu:**
- Đã có: `ParallelTracksDefinition` (Task 3), khung nộp của Task 9, quy tắc "chỉ đặt lại ô chưa đúng" của `RelationshipMap` tuổi 9.
- Cần thêm: xử lý `ParallelTracks` trong `SubmitAttemptAsync`: `Placements` phủ đủ mọi ô trống và ô gặp; ô đúng ở lần trước không được đổi; kết quả `SlotResults` (đúng/sai từng ô + gợi ý ngắn từ `Feedback` của thẻ, không lộ thẻ đúng trước khi hết lượt), khi xong `CrossExplanation` + audio, danh sách mũi tên nối (`CrossLinks`: hàng nguồn → hàng đích) và khi hết lượt `ModelPlacements`.
- Còn thiếu / ngoài phạm vi: giao diện vẽ hai hàng, mũi tên (phía client).

**Files:**
- Modify: `…/ReadingSessions/Services/ChildListeningService.cs`, `DTOs/ChildListeningDtos.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ReadingSessions/ChildListeningServiceAge10Tests.cs`

**Interfaces:**
- Consumes: Task 3, 8, 9. Produces: ký hiệu ô `"track:{row}:{position}"` và `"meet"`; `SlotResults`, `CrossExplanation`, `CrossLinks` trong `ListeningAttemptResultDto`.

- [ ] **Step 1: Viết test thất bại** — đúng hết → hoàn thành + giải thích + mũi tên; một ô sai → chỉ ô đó sáng, đặt lại ô đúng bị từ chối; đặt lại đúng → hoàn thành; hết lượt → hiện bản mẫu; thiếu ô, thẻ lặp, ô lạ → 400; thẻ nhiễu đặt vào ô → chưa đúng.
- [ ] **Step 2: Chạy test, thấy thất bại.**
- [ ] **Step 3: Cài đặt.**
- [ ] **Step 4:** `dotnet test --filter "FullyQualifiedName~ChildListeningServiceAge10"`. Kết quả mong đợi: PASS.

---

### Task 11: Người duyệt, phụ huynh và readiness bộ tuổi 10

**Việc này làm gì (nói dễ hiểu):** Người duyệt cần thấy và sửa được bộ tuổi 10 (câu chữ, thẻ, cột, kế hoạch mẫu, hàng hành trình) mà không phá luật; phụ huynh cần xem bé đã xếp gì và đúng ở đâu; và hệ thống phải đòi bộ tuổi 10 trước khi cho một truyện nhóm 9-10 qua bước duyệt.

**Cần thêm / còn thiếu:**
- Đã có: `StoryReviewService.Listening` (sửa chữ, chạy lại luật, sinh lại một loại, hoàn tất duyệt), `ParentReadingFeedbackService`, `ListeningAgeSets` (bộ cần có theo nhóm), readiness `age:N:listening-set`.
- Cần thêm: DTO review cho `LayoutJson`, `CorrectOrder` (cột/thứ tự), `AcceptedOrders` (kế hoạch) và `Counterpoint`; cho sửa chữ các trường này nhưng **không** cho đổi vai trò thẻ hay cấu trúc (số thẻ, số hàng) → `FIELD_NOT_EDITABLE`; chạy lại luật tuổi 10 sau mỗi sửa; sinh lại một loại tuổi 10 (`targetAge = 10`) không đụng bộ tuổi khác; hoàn tất duyệt chỉ khi đủ **bộ theo kế hoạch** (4 hoặc 5 tương tác tuổi 10 + bộ tuổi 9 + …); phụ huynh thấy lựa chọn của bé: đáp án câu đố, vị trí thẻ so sánh, kế hoạch bé xếp (kèm ưu/hạn chế), chuỗi bé xếp, vị trí các thẻ ở hai hàng, kèm đúng/chưa đúng từng phần.
- Còn thiếu / ngoài phạm vi: giao diện review/parent (client).

**Files:**
- Modify: `…/StoryReview/Services/StoryReviewService.Listening.cs`, `DTOs/ReviewDtos.cs`; `…/ReadingSessions/Services/ParentReadingFeedbackService.cs`, `DTOs/ParentReadingFeedbackDtos.cs`
- Test: `tests/StoryPlatform.UnitTests/StoryReviewListeningAge10Tests.cs` (**mới**, theo mẫu `StoryReviewListeningAge8Tests.cs`), `tests/StoryPlatform.UnitTests/Features/ReadingSessions/ParentReadingFeedbackServiceTests.cs`

**Interfaces:**
- Consumes: Task 5, 9, 10. Produces: review DTO có `Layout`, `AcceptedOrders`, `Counterpoint`; mã `FIELD_NOT_EDITABLE` cho thay đổi cấu trúc.

- [ ] **Step 1: Viết test thất bại** — review hiện bộ tuổi 10 cạnh các tuổi khác; sửa chữ hợp lệ lưu được và xóa xác nhận cũ + media cũ; sửa phá luật (đáp án đúng trùng dữ kiện, kế hoạch dùng thẻ không khả thi, thẻ nhiễu thành thẻ chuỗi) bị từ chối và không lưu; đổi vai trò/cấu trúc → `FIELD_NOT_EDITABLE`; thiếu bộ tuổi 10 → `LISTENING_PACKAGE_INVALID`; sinh lại một loại tuổi 10 không đụng tuổi 9; phụ huynh thấy lựa chọn của bé.
- [ ] **Step 2: Chạy test, thấy thất bại.**
- [ ] **Step 3: Cài đặt.**
- [ ] **Step 4:** `dotnet test --filter "FullyQualifiedName~StoryReviewListening|FullyQualifiedName~ParentReadingFeedback"`. Kết quả mong đợi: PASS.

---

### Task 12: Mở tuổi 10, seed và trang hướng dẫn test API (cần bạn duyệt trước khi tạo file)

**Việc này làm gì (nói dễ hiểu):** Bật chính thức tuổi 10 (bé 10 tuổi bắt đầu có tương tác lúc nghe), nạp sẵn một truyện mẫu có đủ 6 đoạn và bộ tuổi 10 để thử ngay không cần AI, và làm trang HTML hướng dẫn test API như các tuổi trước.

**Cần thêm / còn thiếu:**
- Đã có: seed 900 (bộ 6–8), 902 (bộ 9), `SeedDataAlignmentTests`, mẫu `docs/api/_template-api-test-guide.html`.
- Cần thêm:
  - `ListeningAgeCatalog.BuiltAges = [6, 7, 8, 9, 10]` (một chỗ duy nhất); cập nhật test đang giả định "tuổi 10 chưa có bộ" (`ListeningAgeSetsTests`, readiness/review/generation của nhóm 9-10: job tăng từ 5 lên 10 cho truyện 9-10, `missing` thêm `age:10:listening-set`; fixture `ListeningTestStory` có truyện 9-10 hai nhân vật + `Age10AiResponse`, `SeedPackageAsync` sinh thêm bộ tuổi 10).
  - **Truyện mẫu 903** (nhóm 9-10, 6 đoạn): hai nhân vật có hành trình riêng, mốc thứ tự (cho câu đố), một vấn đề có ràng buộc (cho kế hoạch), chuỗi 3 hệ quả; các dòng seed phụ trợ như cách 902 được seed (đọc `Database/Seed` để biết file nào có hàng cho truyện 902 và nhân bản tối thiểu: `11_stories`, `12_story_categories`, `13_story_versions`, vocabulary, quiz, generation request, các bảng trạng thái media/moderation nếu test seed yêu cầu), 5 tương tác (id **945–949**) và thẻ (id **984** trở đi) của bộ tuổi 10 viết bám **đúng** văn bản 903; bé mẫu tuổi 10 (thêm một dòng trong `04_child_profiles.sql` hoặc đặt tuổi cho bé có sẵn, kiểm quyền sở hữu). Truyện 902 và bộ tuổi 9 giữ nguyên.
  - Mở rộng `SeedDataAlignmentTests.ListeningSeed_PassesTheRulesOfItsAge` cho tuổi 10 (đọc truyện 903).
  - Trang `docs/api/age-10-interactions-api-test-guide.html` dựng từ template (CLAUDE.md mục 13): sinh/sinh lại tuổi 10, nội dung cho bé 10 tuổi, nộp từng loại (kể cả lần chọn lại và hết lượt), ghép tuyến truyện, duyệt/phụ huynh; localStorage `age10-interactions-guide-vars/checks`.
- Còn thiếu / ngoài phạm vi: truyện 9-10 đã có (seed 901, 902 và truyện trong DB thật) cần **sinh bù bộ tuổi 10** bằng `artifacts/generate` trước khi qua duyệt/media; media thật do worker tạo.

**Files:**
- Modify: `src/Shared/StoryPlatform.Contracts/AI/Models/ListeningAgeCatalog.cs`
- Modify: `Database/Seed/11_stories.sql`, `12_story_categories.sql`, `13_story_versions.sql`, `60_listening_interactions.sql`, `61_listening_interaction_options.sql`, `04_child_profiles.sql` và các seed phụ trợ cần thiết (xác định ở Step 3)
- Modify: `tests/StoryPlatform.UnitTests/SeedDataAlignmentTests.cs`, `Features/ListeningInteractions/ListeningTestStory.cs`, `ListeningAgeSetsTests.cs`, và các test bị ảnh hưởng
- **Create (cần bạn duyệt):** `docs/api/age-10-interactions-api-test-guide.html` — trang hướng dẫn test API và test case cho tuổi 10, dựng từ `docs/api/_template-api-test-guide.html`; thư mục `docs/api/` bị `.gitignore` chặn nên cần `git add -f` nếu muốn đưa vào repo.

**Interfaces:**
- Produces: `ListeningAgeSets.TargetAgesFor(AgeBand.Age_9_10) == [9, 10]`; `HasOwnSet(10)`; seed idempotent như seed hiện có.

- [ ] **Step 1: Viết test thất bại** — `TargetAgesFor(Age_9_10) == [9, 10]`, `HasOwnSet(10)`, bé 10 tuổi thấy bộ tuổi 10 và không thấy bộ tuổi 9; seed tuổi 10 qua luật; truyện 9-10 mới sinh đủ 10 job (5 tuổi 9 + 5 tuổi 10, hoặc 9 nếu không có hai tuyến).
- [ ] **Step 2: Chạy test, thấy thất bại.**
- [ ] **Step 3:** Mở `BuiltAges`; viết seed theo văn bản truyện 903; chạy `dotnet test` toàn bộ rồi sửa các test đang giả định "tuổi 10 chưa có bộ".
- [ ] **Step 4:** Sau khi bạn duyệt tạo file: dựng trang từ template (chỉ sửa phần dữ liệu và khối chung); mở trong trình duyệt: không lỗi console, đếm API/test case đúng, vài request JSON dựng đúng tài khoản/URL/body.
- [ ] **Step 5:** `dotnet build StoryPlatform.sln` và `dotnet test StoryPlatform.sln`. Kết quả mong đợi: 0 lỗi build, mọi test đạt (trừ test Postgres bị skip sẵn).

---

## Đối chiếu spec (tự rà)

| Yêu cầu trong tài liệu (mục 10 tuổi) | Task |
|---|---|
| Câu đố logic: 3–4 dữ kiện từ truyện, một câu hỏi, chọn 1 trong 3–4 đáp án, giải thích từng bước và tô sáng dữ kiện đã dùng, chưa đúng thì gợi ý + chọn lại 1 lần | 3, 5, 6, 8, 9 |
| Bảng so sánh: 2 nhân vật/tình huống + 6–8 thẻ, bảng 3 cột, kéo thẻ vào cột, giải thích thẻ chưa đúng bằng chi tiết truyện, sửa 1 lần | 3, 5, 6, 7, 8, 9 |
| Lập kế hoạch: vấn đề + mục tiêu + ràng buộc, 6 thẻ (1–2 không khả thi), chọn 3–4 xếp theo thứ tự, kiểm khả thi và thứ tự, đọc ưu và hạn chế, nhiều kế hoạch hợp lý nên không báo sai cứng, tô sáng + sửa 1 lần | 3, 5, 6, 8, 9 |
| Chuỗi hệ quả: sự kiện đầu chuỗi, 5–6 thẻ (3 chuỗi + 2–3 nhiễu), kéo vào ô nối mũi tên, kiểm từng mối nối, đọc lại thành "vì… nên…", giải thích thẻ nhiễu, thử lại 1 lần | 3, 5, 6, 8, 9 |
| Ghép tuyến truyện: hai hàng song song có ảnh nhân vật, 3–4 sự kiện điền sẵn + 2 ô trống, ô "điểm gặp nhau", 4–5 thẻ (1–2 nhiễu), kiểm từng ô, giải thích "Vì A… nên B…", mũi tên nối hai hàng; chỉ với truyện có hai nhân vật chính có hành trình riêng | 3, 4, 5, 6, 7, 8, 10 |
| Nội dung cho trẻ soạn sẵn, người duyệt xác nhận; mỗi tuổi 5 tương tác riêng; không điểm/chữ "sai"; lưu cho phụ huynh | Global Constraints, 5, 11 |

## Rủi ro đã biết

- **Ghép tuyến truyện không áp dụng cho mọi truyện:** truyện chỉ có một nhân vật chính chỉ có 4 tương tác tuổi 10 (plan chọn bỏ thay vì thay bằng bảng so sánh thứ hai — xem bảng quyết định, cần bạn chốt). Phép đo "hai nhân vật cùng xuất hiện trong ≥ 3 đoạn" là phỏng đoán dựa trên tên viết hoa; có thể bỏ sót hoặc nhận nhầm, người duyệt vẫn là chốt chặn cuối.
- **Nhóm 9-10 bị đòi thêm một bộ nữa:** mọi truyện 9-10 từ 2 đoạn trở lên sẽ không qua bước duyệt/media cho tới khi có cả bộ tuổi 10; truyện cũ cần sinh bù; mỗi truyện tốn thêm 5 lần gọi AI.
- **Nội dung suy luận khó soạn đúng:** AI dễ viết dữ kiện không đủ (hoặc thừa) để suy ra đáp án, kế hoạch "khả thi" mâu thuẫn ràng buộc, thẻ gây nhiễu thật ra cũng đúng. Luật kiểm được các điều kiện máy kiểm được (dữ kiện nằm trong truyện, kế hoạch chỉ gồm thẻ khả thi, thứ tự chuỗi theo truyện); **tính đủ của dữ kiện và tính khả thi thật của kế hoạch chỉ người duyệt kiểm được.**
- **Kéo thả trên cảm ứng:** hợp đồng API dùng "đặt thẻ vào ô" (ký hiệu ô), nên client chạm-rồi-chạm hoặc kéo thả đều được; chưa có client để thử trải nghiệm thật.
- **Độ phức tạp ParallelTracks:** `LayoutJson` hai hàng là cấu trúc lớn nhất của cả dự án; luật phải kiểm chặt (ô trống, thẻ lặp, tên nhân vật trong sự kiện) để người duyệt không phải sửa cấu trúc bằng tay (hiện chỉ cho sửa chữ).
- Chưa có Gemini thật trong môi trường test nên chất lượng nội dung AI của tuổi 10 chỉ kiểm bằng luật và người duyệt.
