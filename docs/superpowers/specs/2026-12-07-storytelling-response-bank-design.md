# Kho câu trả lời kể chuyện đã duyệt theo cảnh (AI-authored approved response bank)

Ngày: 2026-12-07 · Tài liệu nguồn: "Phát triển Hệ thống Phản hồi Thông Minh" v1.3, mục 5.2 EP-06, ST-021/ST-022, ST-BR-10/11/23.

## 1. Mục đích và lý do

Hiện tại gói kể chuyện (`StorytellingPackageService.GenerateAsync`) chỉ chứa câu mẫu cố định (`StorytellingAudioCatalog.BuildPartsForScene`): lời mời giống nhau mọi truyện, tóm tắt/giải thích = tiền tố + trích câu của cảnh. Khi bé hỏi tự do ("ý tưởng của Pin Vuông là gì?") hệ thống trích nguyên câu chưa duyệt (`ResolveGroundedExcerptAsync`) hoặc trả dự phòng. Điều này lệch v1.3: "Tại runtime chỉ chọn phản hồi đã xác nhận", "không giả vờ hiểu", ST-BR-11.

Mục tiêu: lúc người tạo bấm "Tạo gói hội thoại", Gemini soạn sẵn theo từng cảnh lời mời, tóm tắt, giải thích, vài cặp hỏi–đáp và giới thiệu nhân vật; người tạo duyệt chữ + audio; lúc bé nghe, hệ thống chỉ chọn câu đã duyệt.

## 2. Mục tiêu / Không làm / Chống mục tiêu

Mục tiêu
- Mỗi cảnh có câu mời, tóm tắt, giải thích riêng do AI viết, bám nội dung cảnh.
- Mỗi cảnh có tối đa 3 cặp hỏi–đáp (kèm 2–4 cách hỏi để so khớp) và giới thiệu các nhân vật xuất hiện lần đầu trong cảnh đó (tối đa 3).
- Runtime: câu hỏi nội dung được so khớp với kho đã duyệt; không khớp → câu dự phòng đã duyệt. Bỏ trích câu chưa duyệt.

Không làm (đợt này)
- Gemini phân loại ý định lúc bé nói (dự án 2, ST-019) — đợt này so khớp bằng mức trùng từ.
- Migration DB, bảng mới, giọng riêng từng nhân vật, đổi UI màn kể của bé.

Chống mục tiêu (làm thế này là hỏng dù chạy được)
- AI sinh câu trả lời lúc runtime cho bé.
- Câu trả lời ở cảnh N tiết lộ tình tiết cảnh sau.
- Câu chưa được người tạo xác nhận đến tai bé.
- Gemini lỗi làm hỏng cả gói hoặc chặn việc tạo gói.

## 3. Ràng buộc

- Gói lưu JSON trong `StoryAuthoringOperation` (`StorytellingPackageState`, `SchemaVersion = 1`). Thêm trường mới dạng nullable để gói cũ vẫn đọc được; không tăng SchemaVersion.
- Mọi mục phải `Ready` + đúng `SourceTextHash` mới xác nhận được (giữ `CanConfirmPackage`).
- Không gửi dữ liệu trẻ ra ngoài; chỉ gửi nội dung truyện, qua privacy guard như `GeminiNarrationDirector`.
- Không migration, không commit/push tự động.

## 4. Các cách đã cân nhắc

- A. Một lượt Gemini cho cả truyện: ít lượt gọi nhưng Gemini thấy phần sau → dễ lộ tình tiết, một lỗi hỏng cả gói.
- **B. Một lượt Gemini cho mỗi cảnh, chạy song song (đã chọn).** Lượt của cảnh N chỉ nhận nội dung cảnh 1..N nên không thể lộ phần sau; lỗi cảnh nào thì cảnh đó quay về câu mẫu.
- C. Sinh trong luồng tạo truyện ở AI API: phải sửa luồng tạo truyện, nội dung còn có thể sửa trước khi duyệt; loại.

Người dùng chọn B.

## 5. Thiết kế

### 5.1 Sinh nội dung (Core, lúc tạo gói)

- Interface mới trong Application `MediaGeneration/Interfaces`:
  ```csharp
  public sealed record StorytellingSceneBrief(int SceneIndex, string SceneText, IReadOnlyList<string> PriorScenesText, IReadOnlyList<string> KnownCharacters, bool HasProactiveCue);
  public sealed record AuthoredQuestion(IReadOnlyList<string> Phrasings, string Answer);
  public sealed record AuthoredCharacter(string Name, IReadOnlyList<string> Aliases, string Intro);
  public sealed record AuthoredSceneResponses(string? Invite, string? Recap, string? Explain,
      IReadOnlyList<AuthoredQuestion> Questions, IReadOnlyList<AuthoredCharacter> NewCharacters);
  public interface IStorytellingResponseAuthor
  {
      Task<AuthoredSceneResponses?> AuthorAsync(StorytellingSceneBrief brief, CancellationToken ct = default);
  }
  ```
- Hiện thực `GeminiStorytellingResponseAuthor` trong Infrastructure/AI, theo khuôn `GeminiNarrationDirector` (model `gemini-3.8-flash`, privacy guard, bỏ ``` fence, JSON-only, lỗi HTTP/timeout/parse → null, hủy từ caller thì ném lại).
- Prompt tiếng Việt: người kể cho trẻ 3–8 tuổi; chỉ dùng thông tin trong SCENES 1..N; câu ngắn ≤ 25 từ; không hỏi lại trẻ; không thêm tình tiết; nhân vật chỉ liệt kê nếu xuất hiện lần đầu ở cảnh N (truyền `KnownCharacters` của các cảnh trước).
- `StorytellingPackageService.GenerateAsync`: nếu cờ `AI:MediaGeneration:EnableAiStorytellingResponses` bật và có author → gọi song song mỗi cảnh (giới hạn đồng thời 4, ngân sách 45 s/cảnh). Vì nhân vật "lần đầu" cần danh sách cảnh trước, cho phép trùng tên giữa các cảnh rồi khử trùng sau (giữ lần xuất hiện sớm nhất) thay vì chạy tuần tự.
- Validator (thuần, unit test được) cho từng cảnh:
  - độ dài mỗi câu 1–300 ký tự sau khi chuẩn hoá (NFC, gộp khoảng trắng, bỏ ký tự markup);
  - tối đa 3 câu hỏi, mỗi câu 1–4 cách hỏi; tối đa 3 nhân vật;
  - tên nhân vật (hoặc alias) phải xuất hiện trong văn bản cảnh N; bỏ nhân vật nào không thỏa;
  - câu trả lời phải có ít nhất một từ nội dung xuất hiện trong văn bản cảnh 1..N (kiểm tra bám truyện thô);
  - qua guardrail văn bản rule-based hiện có (`RuleBasedInputGuardrail`, cách dùng như `ExistingStoryService` kiểm tra full content); mục bị chặn thì bỏ.
  - Trường nào trượt thì dùng câu mẫu hiện tại cho trường đó (invite/recap/explain); câu hỏi/nhân vật trượt thì bỏ.
- Cờ tắt hoặc author null/lỗi → giữ nguyên hành vi hiện tại (câu mẫu).

### 5.2 Mô hình dữ liệu gói (không migration)

- `StorytellingPackageItemState` thêm (nullable, mặc định null):
  - `IReadOnlyList<string>? MatchPhrases` — các cách hỏi (Q&A) hoặc tên + alias (nhân vật);
  - `string? Origin` — `"ai"` hoặc `"template"`.
- PartKey mới: `st:qa1..st:qa3`, `st:char1..st:char3` (không có `:` thứ hai để ItemId/đường dẫn audio sạch); ItemId theo `BuildItemId` → `s{idx}-qa1`, `s{idx}-char1`.
- Lời mời vẫn chỉ sinh khi cảnh không có hoạt động Learning và dài ≥ 60 ký tự (giữ luật hiện tại); Q&A, nhân vật, tóm tắt, giải thích sinh cho mọi cảnh.
- `st:invite`, `st:recap`, `st:explain` giữ PartKey cũ, chỉ đổi nội dung khi AI có kết quả. `st:agree/decline/afraid/fallback` giữ câu mẫu chung (dùng chung một file audio như hiện tại).
- DTO `StorytellingPackageItemDto` thêm `MatchPhrases`, `Origin` để màn duyệt hiển thị.

### 5.3 Duyệt (Creator/Parent studio)

- `StorytellingMediaReview.tsx`: gom mục theo cảnh, trong mỗi cảnh theo nhóm "Lời mời", "Tóm tắt / Giải thích", "Hỏi – đáp" (hiện các cách hỏi), "Nhân vật"; nhãn "AI soạn" cho `Origin = ai`.
- Sửa câu trả lời bằng endpoint sửa mục hiện có (đánh dấu Stale, đọc lại audio).
- Endpoint mới `DELETE .../storytelling-package/items/{itemId}` chỉ cho mục `st:qa:*` và `st:char:*` (gói chưa xác nhận; tăng revision). Lý do: câu hỏi AI viết dở thì người tạo bỏ đi, không phải sửa.
- Các cách hỏi (`MatchPhrases`) chỉ hiển thị, không sửa trong đợt này.

### 5.4 Runtime (ChildStorytellingService)

- Bộ nhận ý định từ khóa giữ nguyên; lệnh điều khiển (REPEAT/PAUSE/RESUME/tốc độ/STOP) không đổi.
- Thêm `StorytellingResponseBankMatcher` (thuần, unit test được):
  - đầu vào: câu bé nói đã chuẩn hoá, các mục đủ điều kiện;
  - điều kiện: Q&A của cảnh < cảnh hiện tại, hoặc cảnh hiện tại khi đã nghe hết cảnh; nhân vật khi tên/alias đã có trong phần đã nghe;
  - điểm: nhân vật — tên/alias nằm trong câu hỏi và câu có dấu hiệu hỏi người ("là ai", "là gì", "thế nào"…); Q&A — tỉ lệ từ nội dung trùng giữa câu hỏi và cách hỏi tốt nhất ≥ ngưỡng (khởi điểm 0,5, chỉnh theo bộ câu thử);
  - hoà điểm → ưu tiên cảnh gần nhất.
- Luồng:
  - EXPLAIN có đối tượng, CHARACTER_INFO, WORD_MEANING không khớp từ vựng, UNKNOWN có transcript → thử kho; khớp → `PlayApprovedResponse` với audio mục đó, `isApprovedResponse = true`.
  - Kiểm tra tiết lộ trước (từ chỉ có ở phần sau) giữ nguyên và chạy trước khi so khớp.
  - RECAP/EXPLAIN không đối tượng → mục đã duyệt của cảnh (cảnh hiện tại nếu đã nghe hết, nếu không thì cảnh trước).
  - Không khớp / không có gói xác nhận → câu dự phòng đã duyệt (hoặc câu dự phòng hệ thống nếu không có gói), không trích câu truyện.
- Xoá `ResolveGroundedExcerptAsync` và nhánh `BuildRecapExcerpt` ở runtime.

## 6. Kiểm thử

- Validator: độ dài, giới hạn số lượng, nhân vật không có trong cảnh, câu trả lời không bám truyện, guardrail chặn.
- Matcher, dùng truyện 101 làm dữ liệu: "ý tưởng của Pin Vuông là gì", "Pin Vuông định làm gì", "Pin Vuông là ai" khớp; câu ngoài truyện và câu về cảnh chưa nghe không khớp.
- Service gói: cờ tắt → câu mẫu; AI lỗi một cảnh → cảnh đó câu mẫu, cảnh khác AI; khử trùng nhân vật; xoá mục Q&A; không xoá được mục bắt buộc.
- ChildStorytellingService: khớp kho → audio đã duyệt; không khớp → dự phòng; không còn trả câu trích chưa duyệt; chống tiết lộ.
- Infrastructure HTTP tests cho `GeminiStorytellingResponseAuthor` (JSON có fence, JSON sai, HTTP lỗi, timeout, privacy, hủy).
- Frontend: test màn duyệt gom nhóm + nút xoá.
- Hồi quy: các bộ EP-05/06, gói kể chuyện, ChildReading, frontend kid + studio.
- Kiểm tra tay trên local: tạo lại gói truyện 101, duyệt, hỏi bằng giọng nói ở màn kể.

## 7. Để lại cho người làm

- Ngưỡng so khớp chính xác và danh sách từ dừng tiếng Việt (chỉnh theo test).
- Gói đã xác nhận trước đây vẫn chạy (chỉ có câu mẫu); muốn có kho AI thì người tạo bấm tạo lại gói.
- Wording chi tiết của prompt.

## 8. Các quyết định do tôi đề xuất (chưa được người dùng nói rõ)

- Giữ câu đồng ý/từ chối/sợ/dự phòng chung; chỉ lời mời là theo cảnh.
- Tối đa 3 Q&A + 3 nhân vật mỗi cảnh.
- Thêm endpoint xoá mục Q&A/nhân vật; cách hỏi chỉ xem, không sửa.
- Cờ mới `EnableAiStorytellingResponses`, mặc định tắt.
- Bỏ hẳn trích câu chưa duyệt ở runtime (theo v1.3).
