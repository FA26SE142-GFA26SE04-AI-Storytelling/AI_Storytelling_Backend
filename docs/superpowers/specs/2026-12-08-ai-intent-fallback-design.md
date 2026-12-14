# OpenAI hiểu câu hỏi của bé khi từ khoá không đủ (AI intent fallback)

Ngày: 2026-12-08 · Tài liệu nguồn: "Phát triển Hệ thống Phản hồi Thông Minh" v1.3, mục 5.2 EP-06, ST-019, ST-022, mục 11.2 (Intent Accuracy ≥90%, Local Command Latency P95 ≤300 ms, Prepared Response Latency P95 ≤2 s). Nối tiếp: `2026-12-07-storytelling-response-bank-design.md`.

## 1. Mục đích và lý do

Hiện tại câu bé nói đi qua `StorytellingIntentResolver.ResolveFromSpeech` (từ khoá). Câu hỏi nội dung được phân loại bằng dấu hiệu ("là gì", "vì sao", "là ai"), rồi `ChildStorytellingService.BuildGroundedResponseAsync` tìm câu trả lời đã duyệt (từ vựng → kho hỏi–đáp/nhân vật → dự phòng). Lỗi điển hình: "ý tưởng của Pin Vuông là gì" bị "là gì" kéo sang WORD_MEANING; không có từ vựng → câu dự phòng, dù kho có thể có câu trả lời đúng. So khớp kho hiện dựa trên trùng từ nên cách hỏi khác chữ cũng trượt.

Mục tiêu: khi từ khoá không tìm được câu trả lời đã duyệt cho một câu hỏi nội dung, nhờ mô hình ngôn ngữ của **OpenAI** chọn ý định và **chọn một mục đã duyệt** trong danh sách hợp lệ. Mô hình không bao giờ viết câu trả lời.

Nhà cung cấp: người dùng quyết định (2026-12-08) phần **giao tiếp trực tiếp với trẻ lúc runtime dùng OpenAI**, không dùng Gemini. Lý do: Gemini API Additional Terms (hiệu lực 2026-03-23) cấm dùng trong dịch vụ trẻ dưới 18 có khả năng truy cập; OpenAI cho phép phục vụ trẻ vị thành niên kèm đồng ý của phụ huynh, biện pháp bảo vệ, và yêu cầu Zero Data Retention trước khi xử lý dữ liệu cá nhân của trẻ dưới 13. Audio truyện (Gemini TTS) và phần soạn nội dung phía người tạo giữ nguyên trong đợt này.

Người dùng: bé (nghe câu trả lời đúng hơn), phụ huynh (quyết định có cho dùng AI hay không).

## 2. Mục tiêu / Không làm / Chống mục tiêu

Mục tiêu
- Câu hỏi nội dung mà từ khoá trả dự phòng được OpenAI xét lại, chọn mục đã duyệt phù hợp nếu có.
- Phụ huynh có công tắc "Cho bé dùng AI để hiểu câu hỏi", mặc định tắt; có migration, DTO, trang cài đặt.
- Máy chủ có cờ tắt toàn cục.

Không làm
- OpenAI cho lệnh điều khiển (kể lại, chậm, dừng, tiếp, sợ, đồng ý, từ chối, bỏ qua): giữ xử lý tại chỗ.
- OpenAI cho câu nhận dạng kém (dưới ngưỡng tin cậy ASR) hoặc câu hỏi phần sau (FUTURE_SPOILER).
- Gửi văn bản truyện cho OpenAI lúc runtime.
- Đổi UI màn đọc của bé.

Chống mục tiêu
- Bất kỳ câu nào chưa được người tạo xác nhận đến tai bé.
- Mục của cảnh bé chưa nghe (hoặc lật qua) được chọn.
- Lệnh điều khiển phải chờ mạng.
- Gọi OpenAI khi phụ huynh chưa bật hoặc chưa đồng ý giọng nói.

## 3. Các cách đã xét

- **A — OpenAI chỉ khi từ khoá không ra câu trả lời đã duyệt (đã chọn).** Lệnh vẫn nhanh; chỉ câu hỏi trượt chờ thêm ≤2 s; OpenAI chỉ chọn mã trong danh sách.
- B — OpenAI cho mọi câu, từ khoá dự phòng: hiểu tốt nhất nhưng lệnh phải chờ mạng, vượt 300 ms, chi phí cao.
- C — So độ giống nghĩa (embedding) với câu hỏi đã duyệt: nhanh, rẻ, nhưng không xử lý nghĩa từ/nhân vật và cần lưu vector khi tạo gói.

Người dùng chọn A (2026-12-08).

## 4. Thiết kế

### 4.1 Khi nào gọi OpenAI
Tất cả điều kiện phải đúng:
1. Lượt nói bằng giọng (có văn bản đã chuẩn hoá), ASR đạt ngưỡng tin cậy hiện có.
2. Ý định từ khoá ∈ {UNKNOWN có văn bản, WORD_MEANING, EXPLAIN, CHARACTER_INFO} **và** kết quả xây câu trả lời là dự phòng (không có mục đã duyệt).
3. Không phải trường hợp bị chặn spoiler (câu hỏi chỉ chứa từ của phần chưa nghe → giữ câu dự phòng chống spoiler hiện có).
4. `SafetyPolicy.AiIntentUnderstandingEnabled = true`, có bản ghi đồng ý AI còn hiệu lực của Owner hiện tại (`AiIntentConsentAt`, `AiIntentConsentByUserId`) và quyền giọng nói hiệu lực (`VoiceAnswersEnabled` + `VoiceConsentAt`). Kiểm lại trước khi gửi và trước khi dùng kết quả.
5. Cờ máy chủ `AI:MediaGeneration:EnableAiIntentFallback = true`, `AI:OpenAI:ZeroDataRetentionConfirmed = true`, có khoá API, và có gói kể chuyện đã duyệt cho phiên bản truyện.
6. Danh sách ứng viên (4.2) không rỗng.
7. Câu hỏi đã qua lọc riêng tư, còn thời gian trong ngân sách lượt và lượt đã giữ được một suất trong giới hạn 20 request OpenAI của phiên đọc.

Lượt bấm nút không đi qua đường này (không có văn bản).

### 4.2 Danh sách ứng viên gửi OpenAI
Chỉ mục đã duyệt, có audio, bé được phép nghe, theo đúng luật hiện có:
- Hỏi–đáp (`st:qa*`) và nhân vật (`st:char*`) của cảnh trong `HeardSceneIndexes`; nhân vật cần tên chính đã có trong phần đã nghe (`BankContext`). Tách luật này khỏi `StorytellingResponseBankMatcher.Match` thành hàm dùng chung `EligibleItems(items, context)` để hai đường không lệch nhau.
- Từ vựng đã duyệt đã xuất hiện trong phần bé nghe (cùng nguồn `heardVocab` của đường từ khoá).
- Tóm tắt/giải thích cảnh hiện tại (khi đã nghe hết) hoặc cảnh đã nghe gần nhất — đúng luật `ResolveSceneSummaryAsync`.

Mỗi ứng viên gửi: mã nội bộ ngắn (`c1`, `c2`…; ánh xạ về item thật ở máy chủ), loại (`qa|character|vocab|recap|explain`), và nhãn: cách hỏi (qa), tên + cách gọi (character), từ (vocab), "tóm tắt đoạn vừa nghe"/"giải thích đoạn vừa nghe". **Không gửi câu trả lời, văn bản truyện, tên bé hay mã phiên.** Tối đa 40 ứng viên (ưu tiên cảnh gần nhất).

### 4.3 Hợp đồng OpenAI
Port `IStorytellingIntentClassifier.ClassifyAsync(IntentClassificationRequest, ct) → IntentClassification?` (Application), adapter `OpenAiStorytellingIntentClassifier` (Infrastructure), HTTP thuần qua `HttpClient` (không thêm SDK), theo khuôn chẩn đoán/privacy của `GeminiStorytellingResponseAuthor`: privacy guard trước khi gửi, structured output (JSON schema strict) để ép dạng đầu ra, lỗi/timeout/sai dạng/từ chối → null, chỉ hủy từ phía gọi mới ném. Không log nội dung câu bé nói.

Cấu hình `AI:OpenAI` (`OpenAiOptions`) gồm `ApiKey` qua user-secrets hoặc biến môi trường, `IntentModel` và `ZeroDataRetentionConfirmed` (mặc định false). Adapter dùng địa chỉ HTTPS cố định của Chat Completions. Thiếu khóa hoặc ZDR chưa xác nhận thì trả null trước khi gửi. Adapter gửi `store: false`, dùng cancellation token của lượt và không retry.

Đầu ra JSON: `{"intent": "WORD_MEANING|EXPLAIN|CHARACTER_INFO|RECAP|NONE", "candidateId": "c3"|null}`.
Kiểm tra: intent trong enum; `candidateId` null hoặc có trong danh sách và **cùng loại với intent** (WORD_MEANING↔vocab, CHARACTER_INFO↔character, RECAP↔recap, EXPLAIN↔qa|explain). Sai bất kỳ điều gì → coi như null.

**Lọc riêng tư và giới hạn lượt gọi**

- Trước khi dựng payload, Core thay tên hoặc biệt danh có sẵn trong hồ sơ bằng `[TÊN_BÉ]`. Hiện `ChildProfile` có `Nickname`; dùng trường đó và chỉ dùng thêm tên nếu có nguồn hồ sơ đã được phép đọc. So khớp cụm từ nguyên vẹn, không phân biệt hoa thường, chịu được dấu tiếng Việt và dấu câu từ ASR. Giữ dấu và văn bản ngoài vùng thay thế. Kiểm tra các dấu hiệu chia sẻ danh tính hoặc nơi ở, như “con tên là” và “nhà con ở”, trên câu gốc. Khi phát hiện dấu hiệu hoặc không xác minh được kết quả lọc thì dùng dự phòng. Chạy bộ lọc email, số điện thoại, thông tin xác thực và URL trên payload sau khi lọc. Bộ lọc nhận diện theo mẫu vẫn có thể bỏ sót dữ liệu cá nhân, nên ZDR tiếp tục là điều kiện bắt buộc.
- Tối đa 20 suất gửi OpenAI cho mỗi phiên đọc. Dùng bảng `TelemetryLog` trên PostgreSQL và mẫu khóa giao dịch `pg_advisory_xact_lock` sẵn có trong `UnitOfWork`. `IStorytellingAiDispatchLimiter` ở Application có adapter `PostgresStorytellingAiDispatchLimiter` ở Infrastructure. Adapter mở giao dịch ngắn với `ReadCommitted`, lấy khóa theo namespace riêng và ID phiên, rồi kiểm trùng lượt, đếm và ghi một dòng `StorytellingAiDispatchReserved` trước khi commit. Chỉ gửi HTTP sau khi commit và giải phóng khóa. Các Core instance dùng cùng PostgreSQL sẽ tuần tự hóa thao tác giữ suất của một phiên. `EventType` hiện được ánh xạ sang chuỗi, nên thêm giá trị enum này dùng schema hiện có.
- Dấu giữ suất chỉ server tạo. Payload chứa dấu băm của mã lượt đã chuẩn hóa; phiên và thời điểm dùng các cột có sẵn. Trùng lượt không gọi lại; chạm trần dùng dự phòng với `intentSource=ai_capped`; lỗi DB hoặc hết ngân sách khi chờ khóa dùng dự phòng. Suất đã commit không hoàn lại kể cả khi provider lỗi, hết giờ hoặc Core bị dừng trước khi gửi. Các gate được kiểm trước khi giữ suất. Dấu giữ suất phải còn suốt thời gian phiên hoạt động và tách khỏi telemetry kết quả hội thoại. `StorytellingTurnGuard` vẫn xử lý vòng đời lượt trong từng process; khóa DB chỉ cung cấp chống trùng và hạn mức cho đường gửi OpenAI.

**Ngân sách thời gian:** Bắt đầu đo ngay khi Core nhận lượt nói, trước khi đọc audio và gọi ASR. Dùng đồng hồ đơn điệu và token liên kết với request. Trước bước AI, tính thời gian còn lại trong ngân sách 2 s và dành phần cần thiết để kiểm tra kết quả, ký URL và trả phản hồi. Timeout của AI tối đa `min(1.500 ms, thời gian còn lại sau phần dự trữ)`. Nếu hết thời gian thì bỏ bước gọi AI; kết quả đến muộn bị bỏ qua. Đo P95 từ lúc bé kết thúc lượt nói đến lúc trình phát bắt đầu lời đáp hoặc dự phòng để tính cả độ trễ ngoài Core.

### 4.4 Kết quả cho bé
- OpenAI chọn được mục hợp lệ → phát mục đó qua đúng đường ký URL audio hiện có (`SignItemAsync`); vocab → câu trả lời từ vựng đã duyệt hiện có.
- Không chọn được / lỗi / tắt → câu dự phòng đã duyệt như hiện nay.
- Ghi telemetry lượt nói như hiện tại, thêm `intentSource` (`keyword|ai|ai_none|ai_error|ai_capped`) và `aiLatencyMs` khi có lần gọi. Chỉ ghi mã trạng thái và số đo, loại transcript, tên và payload nhà cung cấp khỏi log.

### 4.5 Cài đặt phụ huynh
- Một migration dự kiến `AddAiIntentUnderstandingToSafetyPolicy` thêm `AiIntentUnderstandingEnabled` (mặc định false), `AiIntentConsentAt` và `AiIntentConsentByUserId` (cả hai nullable, dữ liệu cũ là null).
- Owner phải xác nhận nội dung đồng ý khi bật. Backend lấy người đồng ý từ tài khoản xác thực và thời gian UTC từ máy chủ, rồi ghi audit khi cấp hoặc thu hồi. DTO ghi nhận thao tác xác nhận rõ ràng, còn định danh và thời gian được ghi từ server. Hiệu lực yêu cầu đủ cả đồng ý AI riêng của Owner hiện tại và quyền giọng nói.
- Frontend mở popup giải thích rằng một số câu hỏi dạng chữ đã qua lọc được gửi tới OpenAI để chọn câu đáp đã duyệt. Hủy popup giữ nguyên trạng thái. Tắt AI hoặc tắt giọng nói thu hồi đồng ý AI đang hiệu lực và giữ lịch sử audit. Bật lại cần Owner xác nhận lại. Nếu DTO cũ bỏ trường AI và quyền giọng nói vẫn hiệu lực, giữ nguyên trạng thái AI.
- Cập nhật seed demo nếu seed có ghi SafetyPolicy (giá trị false).

## 5. Ràng buộc
- Mọi câu phát cho bé vẫn là mục đã duyệt (ST-BR-11).
- Tạo hoặc áp dụng migration cần yêu cầu rõ thao tác tương ứng theo `AGENTS.md`.
- Không đổi hợp đồng API của màn đọc; chỉ mở rộng DTO chính sách an toàn và frontend phụ huynh.
- Frontend không mock dữ liệu trong app.

## 6. Kiểm thử
- Unit: chọn đường (từ khoá trúng → không gọi OpenAI; lệnh → không gọi; ASR kém → không gọi; spoiler → không gọi; công tắc tắt/thiếu consent/cờ tắt → không gọi).
- Unit: ca "ý tưởng của Pin Vuông là gì" → OpenAI (stub) chọn qa → phát đúng mục.
- Unit: OpenAI trả mã ngoài danh sách / sai loại / cảnh chưa nghe → dự phòng; timeout → dự phòng; lỗi → dự phòng; hủy từ phía gọi → ném.
- Unit: danh sách ứng viên không chứa mục cảnh chưa nghe/lật qua, không chứa câu trả lời hay văn bản truyện (kiểm prompt).
- HTTP boundary: adapter OpenAI (đầu ra hợp lệ, refusal, JSON sai dạng, HTTP lỗi, timeout, privacy guard, thiếu khoá, ZDR chưa xác nhận → không gửi request, `store:false` trong body, khoá chỉ nằm ở header).
- Task 5: biệt danh không còn trong payload (kể cả chữ hoa, không dấu và cạnh dấu câu); câu tự giới thiệu hoặc địa chỉ không gửi request; kiểm thử song song, request trùng, lượt thứ 21 và phiên khác; ASR đã dùng hết ngân sách thì bỏ AI, thời gian còn lại ngắn thì dùng phần còn lại.
- SafetyPolicy: Owner xác nhận rõ thì mới bật, ghi đúng người và UTC, từ chối người giám sát phụ, thu hồi khi tắt AI hoặc giọng nói, yêu cầu đồng ý lại khi bật lại.
- Migration: model snapshot, bool mặc định false, hai trường consent mặc định null.
- Frontend: Vitest cho popup đồng ý, thao tác hủy, quyền Owner, trạng thái khóa khi giọng nói tắt và payload xác nhận.
- E2E local (thủ công, tài khoản demo): truyện có gói đã duyệt, bật công tắc, hỏi câu lệch từ khoá → nghe câu trả lời đã duyệt.

## 7. Để lại cho người xây
- Câu chữ prompt, cách sắp ứng viên khi >40, tên hằng số.
- Vị trí đặt hàm `EligibleItems` và cách tái dùng luật tóm tắt/giải thích.

## 8. Quyết định của tôi (người dùng chưa nói rõ)
- Công tắc phụ huynh mặc định **tắt** (hỏi nhưng người dùng chỉ trả lời chọn cách A).
- Mô hình chỉ chọn mục, không cho đổi lệnh điều khiển.
- Không gửi câu trả lời/văn bản truyện cho OpenAI để giảm dữ liệu ra ngoài.
- Ngân sách 2 s cho cả lượt, AI tối đa 1,5 s từ phần còn lại.
- Chỉ phần runtime nhận câu nói của bé dùng OpenAI; Gemini TTS, đạo diễn giọng kể và soạn kho câu trả lời (phía người tạo) giữ Gemini theo lời người dùng.
- Tên model OpenAI là cấu hình, không cố định trong code.
