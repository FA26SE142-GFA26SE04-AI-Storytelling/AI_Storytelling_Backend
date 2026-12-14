# Phase 1 TTS/STT feasibility prototype

## Gate 0 Intelligent Storytelling

> **Gate 0 TTS, Core STT/Orchestration và Vertex AI Intent đã có kết quả đo đạt chuẩn.**
> - **TTS A/B/C (`GO_A_RAW_TTS` với `gemini-3.8-flash-tts`):** Đợt `gemini-2.5-flash-tts` (05/12/2026) trên truyện **Ánh Sáng Trong Rừng Cổ Thụ** trả `NO_GO_HUMAN_REVIEW_REQUIRED`. Đợt `gemini-3.8-flash-tts` (06/12/2026, `--unblind` ngày 09/12/2026 trên `output/story-95-gemini38/storytelling-89f7a33ae5544f35a4aa32c6e0f37bbf/`) trả **`GO_A_RAW_TTS`**: Phương án **A** (`clip-1`, `5/5/5`, `0/0/0` lỗi từ, `16427 ms`, `1827` tokens) và **C** (`clip-2`, `5/5/5`, `0/0/0` lỗi từ, `17682 ms`, `2102` tokens) đều đạt rubric; **B** (`clip-3`, `5/3/5`, `0/0/0` lỗi từ, `16729 ms`, `1965` tokens) không đạt ở tiêu chí nhịp (`3 < 4`). Theo nguyên tắc chọn phương án đơn giản nhất đạt tiêu chí, chọn **A (`gemini-3.8-flash-tts` raw)** làm baseline TTS, không bắt buộc dựng pipeline Narration Director riêng cho luồng TTS chính.
> - **Google STT V2 (`long`) live (07/12/2026):** Đạt **2/2** câu người lớn trong `output/adult-conversation/prototype-results-20261207T054043008Z-192faecd824948dba37c3ff0a6e2d5d2.json` (`doc-lai`: 5/5 từ, `1799 ms`, khớp `Replay`; `hoi-dom-dom`: 7/7 từ, `1024 ms`, khớp `ExplainFireflies`, 0 lỗi từ).
> - **Vertex AI Intent live (09/12/2026):** Đã chuyển `IStorytellingIntentClassifier` từ OpenAI (`gpt-6-luna`, `HTTP 401`) về **Google Vertex AI** (`GeminiStorytellingIntentClassifier`, `gemini-2.5-flash`, `ThinkingBudget = 0`). Đo `gemini-3.8-flash` trước đó trên Vertex `global` cho thấy `1844–9349 ms` (vượt ngân sách `1500 ms` của `AiCallLimit`). `tools/Test-GeminiIntentConnection.ps1 -Live` với `gemini-2.5-flash` (`ThinkingBudget = 0`) đạt **`OK: WORD_MEANING / c1` trong `1032 ms` và `871 ms` (≤ `1500 ms`)**. `AI:StorytellingIntent:ZeroDataRetentionConfirmed` mặc định giữ `false` cho đến khi xác nhận ZDR trên project GCP.
> - **Edge Smoke & Live Core E2E (09/12/2026):** `storytelling-recorder.mjs` qua cả recorder smoke và playback smoke (consent, skip, giới hạn giờ, từ chối quyền, thu hồi quyền, resume chính xác, xung đột Learning, push-to-talk, replay, hủy kết quả đến muộn); `core-flows.mjs` trên `http://localhost:3000` qua **48/48** ca (gồm `KidListenOnlyNarration`, `KidNarrationLearningCheckpoint`, `KidStorytellingPreferences`, `KidStorytellingBedtime`, `KidStorytellingHandsFreeQuiet`, `KidStorytellingHandsFree`, `KidStorytellingConversation`, `KidFamilyPackageStorytelling`, `KidSingleChildManualStorytelling`). Chạy live trên `http://localhost:5259/api/v1` với Story `101` (**Món Quà Ấm Áp Của Pin Vuông**, gói hội thoại rev `1` đã xác nhận) và `ChildProfileId = 1` (`Be An`): mở phiên, tải lời mời & audio (`HTTP 200`), ghi telemetry `TtsCompleted`, kiểm tra `REPEAT` (`19 ms`), chống trùng `clientEventId` (`25 ms`), `SLOW_DOWN` (`17 ms`), `RECAP` (`763 ms`, `HTTP 200` audio), `EXPLAIN` (`971 ms`, `HTTP 200` audio), chặn `FUTURE_SPOILER` (`193 ms`), nhận giọng nói `interact-voice` qua Google STT V2 thật trong Core API (`doc-lai.wav` → `REPEAT`, `1017 ms`), và luồng Edge UI thật (`http://localhost:3000` → `http://localhost:5259`) gửi `Kể chậm` nhận `HTTP 200`, 0 `pageerror`, 0 HTTP `5xx`. Hội thoại trong phiên đọc mặc định vẫn tắt khi không cấu hình (`AI__StorytellingConversation__Enabled=true`).

Đợt kiểm thử Edge ngày 06/12/2026 trước đó cũng xác nhận mở và phát được giọng đọc trang đầu ở bản xem trước, và luồng **Cho bé đọc ngay** áp dụng đúng giới hạn chủ đề và độ tuổi của hai hồ sơ có sẵn.

Chạy kiểm tra cấu trúc A/B/C với câu chuyện tổng hợp:

```powershell
dotnet run --project tools/TtsFeasibility/TtsFeasibility.csproj -- --storytelling --dataset tools/TtsFeasibility/storytelling.sample.json
```

Mỗi lượt lấy đúng một đoạn gốc. A gửi nguyên văn, B thêm chỉ dẫn chung và C thêm chỉ dẫn gắn với các câu mốc có thật trong đoạn. Cả ba dùng cùng model và giọng. Tool đảo thứ tự, ghi `clip-1` đến `clip-3` và lưu khóa A/B/C riêng. Khi đủ ba WAV, mở `blind-review.html` trong thư mục kết quả để nghe và tải `blind-scores.json`. Chỉ mở `blind-key.json` sau khi chấm.

Để chạy thật, dùng một bản đã duyệt trong thư mục `output/`. Chỉ đặt `approvedForProvider` thành `true` khi đoạn được phép gửi đến project đã chọn. Chế độ này gửi ba yêu cầu TTS tuần tự và dừng nếu Vertex báo 429.

```powershell
dotnet run --project tools/TtsFeasibility/TtsFeasibility.csproj -- --storytelling --live --dataset <approved-dataset-inside-repo> --project <dev-project-id>
```

Giữ model hiện tại khi cần đối chiếu với bản triển khai. Nếu project thử nghiệm dùng Gemini 3.8, truyền `--tts-model gemini-3.8-flash-tts` hoặc `--tts-model gemini-3.8-flash-lite-tts`. Ba bản trong một lượt vẫn dùng cùng model. Với Gemini 3.8, chỉ dẫn nằm trong `speechMetadata.style` và văn bản nguồn được gửi nguyên văn. [Hướng dẫn chính thức của Google Cloud](https://docs.cloud.google.com/gemini-enterprise-agent-platform/models/text-to-speech/migration-guide)

Nghe mù từng clip với cùng văn bản và tranh gốc. Ghi riêng số từ bị thêm, mất hoặc đổi. Chấm từ 1 đến 5 cho độ tự nhiên, cách ngắt theo tình tiết và độ dễ phân biệt nhân vật. Ghi thời gian tạo, số token và chi phí theo giá project tại thời điểm đo. Dùng bản đơn giản nhất đạt tiêu chí đã thống nhất. Thiếu WAV, thiếu đánh giá mù hoặc chưa xác nhận bản đọc trung thành thì ghi *chưa nghiệm thu*.

Sau khi chấm, đặt `blind-scores.json` vào đúng thư mục của lượt tạo và chạy:

```powershell
dotnet run --project tools/TtsFeasibility/TtsFeasibility.csproj -- --unblind <run-directory-inside-repo>
```

Lệnh ghép điểm từng bản với model, độ trễ và token. Nó từ chối phiếu khác lượt và giữ các số đo thiếu ở trạng thái chưa có dữ liệu. Quyết định go/no-go dùng ngưỡng được chốt cho lượt đánh giá.

Với ASR, tạo dataset riêng gồm hai câu do người lớn thu và đặt hai file WAV theo ID ở thư mục `output/` đã chọn. Dùng `expectedIntent: "Replay"` cho câu yêu cầu đọc lại và `expectedIntent: "ExplainFireflies"` cùng `hasHeardExplanation: true` cho câu hỏi về đom đóm. Chạy bằng `--live --stt-only --adult-conversation --take 2 --stt-model long` cùng `--project`, `--dataset` và `--output`. Mỗi WAV được gửi đến ASR một lần. Báo cáo giữ số đo, ý định và mã phản hồi, không ghi transcript. Bộ đối chiếu trong tool chỉ phục vụ hai ý định của mẫu thử. Trường hợp độ tin cậy thấp hoặc chưa nghe lời giải thích trả mã fallback.

Từ thư mục `src` của frontend, chạy `node tests/smoke/storytelling-recorder.mjs --manual` để mở trang thu mẫu giọng người lớn. Với lệnh bỏ `--manual`, Edge dùng micro mô phỏng và WAV kiểm thử để kiểm tra nhường lượt, thời hạn chờ, vị trí phát tiếp, thao tác đọc lại và việc bỏ kết quả đến muộn. Kết quả này chỉ xác minh trình duyệt và điều phối, không đo chất lượng TTS hay ASR.

### Nghe thử trong Media Review

Đặt `AI__MediaGeneration__EnableNarrationPreview=true` khi chạy Core trong môi trường thử nghiệm có Gemini TTS. Trong Media Review của gói media gốc chưa xác nhận, chọn **Thử giọng kể diễn cảm** ở đoạn có audio AI đã sẵn sàng. Worker tạo bản nghe thử theo văn bản của đoạn, dùng cùng cơ chế hàng đợi, căn mốc và kiểm tra audio hiện có. Nghe lại rồi xác nhận gói hoặc chọn **Khôi phục giọng cũ** trước khi xác nhận. Tùy chọn mặc định tắt, audio Creator tải lên không dùng luồng này. Phần nghe thử chưa áp dụng cho gói phân phối riêng theo từng trẻ.

Đặt `AI__MediaGeneration__EnableStorytellingAudio=true` để mở mục **Hội thoại cùng người kể** trong Media Review của gói media gốc. Parent hoặc Creator tạo lời mời và lời đáp, chỉnh nội dung, tạo lại giọng và nghe thử từng mục trước khi xác nhận revision. Gói hội thoại đã xác nhận giữ cố định theo phiên bản truyện. Gói cá nhân hóa theo trẻ chưa hỗ trợ hội thoại.

Đặt `AI__StorytellingConversation__Enabled=true` để thử ChildReader. Lượt tự mời dùng audio đã xác nhận và tránh cảnh có checkpoint Learning. Bé có thể chọn **Hỏi người kể**, **Nói** nếu phụ huynh đã cho phép giọng nói, hoặc dùng các nút kể lại và kể chậm. **Tắt hội thoại** là tùy chọn riêng trong phiên đọc. Recap và giải thích chỉ dùng các đoạn có telemetry báo đã phát hết từ đầu đến cuối.

Đây là console tool **cô lập**, không chạy trong Core worker, không kết nối PostgreSQL/Supabase và không thay đổi story hay migration. Nó dùng `GeminiTtsProvider` thật từ Core để tạo audio qua Vertex (khi có `--live`) rồi thử STT V2 `short`/`long`. Report chỉ có ID mẫu và số đo; không ghi text hoặc transcript. WAV mẫu được lưu trong `output/`, thư mục này được gitignore. Chỉ sử dụng dataset mà bạn có quyền gửi đến Google Cloud.

## Chạy an toàn, không gọi cloud

```powershell
dotnet run --project tools/TtsFeasibility/TtsFeasibility.csproj -- --self-test
dotnet run --project tools/TtsFeasibility/TtsFeasibility.csproj
```

Mặc định tool đo 20 mẫu **tổng hợp** trong `dataset.sample.json`, chỉ thống kê UTF-8 bytes và read-along tokens. Dataset này không thay thế 20–50 `StorySegment` thực tế cần cho Decision Gate A.

## Chạy provider thật (có thể phát sinh phí)

Đảm bảo Vertex AI, Speech-to-Text V2, billing, quota và ADC/IAM đều được cấu hình và người vận hành đồng ý chi phí. Chạy **một mẫu trước**:

```powershell
dotnet run --project tools/TtsFeasibility/TtsFeasibility.csproj -- --live --take 1 --project <project-id>
```

Sau khi kiểm tra sample đầu và kết quả STT, mới tăng `--take` tối đa 50. `--location` mặc định `global`. Để thử STT lại trên audio WAV đã tạo mà **không gọi lại TTS**:

```powershell
dotnet run --project tools/TtsFeasibility/TtsFeasibility.csproj -- --live --stt-only --take 1 --project <project-id>
```

Report nằm ở `tools/TtsFeasibility/output/prototype-results-<timestamp>-<id>.json`; mỗi lượt chạy ghi report riêng. WAV cũ không bị ghi đè: nếu chạy live cùng sample ID lần nữa, hãy truyền `--output <folder-mới-bên-trong-repo>`; `--stt-only` vẫn đọc WAV từ folder đã chỉ định. `--dataset` và `--output` chỉ chấp nhận đường dẫn bên trong repository, không đi qua symlink/junction; sample ID chỉ chấp nhận ký tự ASCII an toàn cho tên file. Với dataset riêng, không đưa text nhạy cảm vào file được commit. Không in access token, credentials hay full HTTP error body.

## Phạm vi số liệu và giới hạn

- Report có độ dài text UTF-8, số token nguồn, latency TTS/STT, audio bytes/duration/MIME, số recognized word/offset, match/insert/delete/substitute, `textCoverage` và `coverage` cho mỗi model. `coverage` chỉ đếm token nguồn khớp **và** có cặp offset hợp lệ; `textCoverage` đếm token khớp dù thiếu offset.
- So khớp token đã lowercase/NFC và offset hợp lệ chỉ là phép đo prototype, **chưa phải thuật toán production hoặc threshold readiness**. Dữ liệu STT có thể không ổn định; cần nghe và kiểm timing thủ công.
- Tool không tự tính cost vì giá thay đổi; lấy usage thật và bảng giá tại thời điểm nghiệm thu.
- Nếu TTS audio vượt 60 giây/10 MB, tool không gọi STT đồng bộ và báo `STT_SYNC_LIMIT_EXCEEDED`. Chưa hỗ trợ batch/GCS staging hoặc chunking; Decision Gate B sẽ chốt.
- Tool chưa persist audio checkpoint; đó là Phase 3/4 sau Decision Gate A/B/C.
