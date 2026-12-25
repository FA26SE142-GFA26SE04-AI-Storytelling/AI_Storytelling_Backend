# Giọng đọc nhẹ dạng MP3 — Kế hoạch triển khai

> **Thực thi:** theo `D:\University\Term9\SEP490\CLAUDE.md`, Codex code từng Task, Claude review và tự chạy test. Codex hết hạn mức đến 23:09 ngày 06/01/2027; Claude chỉ code thay khi người dùng cho phép riêng cho plan này.

**Goal:** Giọng kể, âm thanh tương tác và quiz trong màn của bé dùng bản MP3 nhẹ hơn 6 lần; người duyệt vẫn nghe bản gốc.

**Architecture:** `CoverPreviewWorker` gọi thêm bộ nén chạy tiến trình `lame` và ghi khóa MP3 vào cột `PreviewUrl` có sẵn. Các service của bé đổi sang bản nhẹ ngay lúc ký link. Quiz được ký link như các màn khác.

**Tech Stack:** .NET 10, EF Core 8 (Npgsql), LAME (gói hệ điều hành), xUnit, Moq. Không thêm package NuGet.

**Spec:** `docs/superpowers/specs/2026-12-25-narration-mp3-design.md`. Đọc spec trước khi code.

## Global Constraints

- Không migration, không đổi DTO, route, schema, CDK, Frontend, tên worker hay section cấu hình `MediaPreview`.
- **Không gán đường dẫn bản nhẹ vào `MediaAsset.Url`.** Không làm bản nhẹ cho `VocabularyAudio`.
- MP3: 64 kbps cố định, mono. Chạy `lame` bằng `ArgumentList`, không qua shell, tối đa 60 giây.
- Màn duyệt, xem trước gói, báo cáo nội dung và căn mốc chữ vẫn dùng WAV gốc.
- Không đổi kỳ vọng của test cũ. Test cũ hỏng thì dừng và báo.
- Log chỉ ghi mã asset và loại lỗi.
- Không commit, push khi người dùng chưa yêu cầu. Không đọc hay in `appsettings.*.json`, `.env`, connection string.

## Review Focus

1. MP3 bị cụt vì `lame` dừng giữa chừng: bé không được nghe bản cụt (Task 2, so thời lượng).
2. Máy không có `lame`: tranh vẫn được nén, không có vòng lặp cảnh báo (Task 2 và 3).
3. Server tắt khi đang nén: tiến trình `lame` dừng, file tạm được xóa (Task 2).
4. Bé trả lời lại câu tương tác đã xong: link vẫn là bản nhẹ như lần đầu (Task 4).
5. Ký link quiz lỗi sau khi đã lưu câu trả lời: câu trả lời và EXP không mất, chỉ thiếu tiếng (Task 5).

## File Structure

`Application` = `src/Core/StoryPlatform.Application/Features`, `Infrastructure` = `src/Core/StoryPlatform.Infrastructure`, `Unit` = `tests/StoryPlatform.UnitTests`.

| Hành động | Đường dẫn | Task |
|---|---|---|
| Modify | `Application/MediaStorage/MediaPreview.cs`, `Unit/MediaPreviewTests.cs`, `Unit/Features/CreatorAuthoring/Wave3StoryTrashTests.cs` | 1 |
| Create | `Infrastructure/Storage/Mp3PreviewEncoder.cs` (interface và bộ nén), `Unit/Mp3PreviewEncoderTests.cs` | 2 |
| Modify | `Infrastructure/AI/PcmAudioConverter.cs`, `Infrastructure/DependencyInjection.cs` | 2 |
| Modify | `Dockerfile`, `.github/workflows/dotnet-ci.yml`, `.github/workflows/deploy-core-api.yml` | 2 |
| Modify | `Infrastructure/BackgroundServices/CoverPreviewWorker.cs`, `Unit/BackgroundServices/CoverPreviewWorkerTests.cs`, `tests/StoryPlatform.IntegrationTests/Postgres/CoverPreviewPostgresTests.cs` | 3 |
| Modify | `Application/ReadingSessions/Services/ChildListeningService.cs`, `src/Core/StoryPlatform.Api/Controllers/ChildPackageAssetsController.cs` (câu log) | 4 |
| Modify | `Unit/Features/ReadingSessions/ChildReadingServiceTests.cs`, `ChildListeningServiceTests.cs`, `Unit/ParentStoryPackageTests.Boundary.cs` | 4 |
| Modify | `Application/ReadingSessions/Services/ChildQuizService.cs`, `Unit/Features/ReadingSessions/ChildQuizServiceTests.cs` | 5 |
| Modify | `docs/API_FRONTEND_ACTOR_FLOWS.md` | 6 |

---

### Task 1: Khóa bản nhẹ cho âm thanh

**Việc này làm gì (nói dễ hiểu):** Quy ước tên file cho bản MP3, để mọi nơi trong hệ thống nhận ra đâu là bản nhẹ của một file giọng đọc.

**Cần thêm / còn thiếu:**
- Đã có: `KeyFor`, `ValidKey`, `DisplayPath`, `DisplayPaths` cho tranh; việc dọn truyện đã xóa bản nhẹ theo các hàm này.
- Cần thêm: file `.wav` có đuôi bản nhẹ riêng.
- Còn thiếu / ngoài phạm vi: tạo ra file MP3 (Task 2, 3).

**Interfaces — Produces:** `MediaPreview.AudioSuffix = ".preview.mp3"`, `MediaPreview.AudioSourceExtension = ".wav"`; `KeyFor(string url)` trả `url + AudioSuffix` khi `url` kết thúc bằng `.wav` (không phân biệt hoa thường), còn lại `url + Suffix`.

- [ ] **Step 1: Viết test.** `MediaPreviewTests`: `KeyFor("1/a.wav") == "1/a.wav.preview.mp3"`; `KeyFor("1/a.png")` giữ nguyên; `ValidKey("1/a.wav", "1/a.wav.preview.webp")` là null; `DisplayPaths` đổi đúng cho một asset WAV. `Wave3StoryTrashTests`: test mới `ExpirationService_DeletesAudioPreviewsTogetherWithTheirOriginals`, xóa cả `s/voice.wav` và `s/voice.wav.preview.mp3`.
- [ ] **Step 2:** Chạy filter `MediaPreviewTests|Wave3StoryTrashTests`, thấy test mới fail.
- [ ] **Step 3:** Sửa `MediaPreview`, chạy lại, pass.

---

### Task 2: Bộ nén MP3

**Việc này làm gì (nói dễ hiểu):** Biến một file giọng đọc nặng thành MP3 nhẹ. Nếu kết quả bị thiếu đoạn hoặc công cụ nén không có, hệ thống bỏ kết quả đó và bé vẫn nghe bản gốc.

**Cần thêm / còn thiếu:**
- Đã có: `PcmAudioConverter` biết đọc WAV 16-bit mono; `MagicByteValidators` nhận ra MP3; `Dockerfile` đã có bước cài gói bằng `apt-get`.
- Cần thêm: bộ nén, gói `lame` trong image và trong CI.
- Còn thiếu / ngoài phạm vi: gọi bộ nén (Task 3).

**Interfaces — Produces:**

```csharp
public interface IAudioPreviewEncoder
{
    /// <summary>False khi máy không có lame; giữ nguyên tới khi khởi động lại.</summary>
    bool IsAvailable { get; }
    /// <summary>Null khi nên giữ bản gốc. Ném InvalidDataException hoặc TimeoutException khi nén lỗi và nên thử lại.</summary>
    Task<byte[]?> TryEncodeAsync(byte[] wav, CancellationToken ct);
}
internal sealed class Mp3PreviewEncoder(ILogger<Mp3PreviewEncoder> logger) : IAudioPreviewEncoder
// Hằng: Kbps = 64, MaxSizeRatio = 0.8, MaxDurationDriftSeconds = 0.3. Timeout và tên file chạy là thuộc tính internal init để test đổi được
// (mặc định 60 giây và "lame").
// PcmAudioConverter
internal static double? PcmWavSeconds(byte[] wav);   // null khi không phải WAV PCM 16-bit mono
```

- [ ] **Step 1: Viết test.** Test cần `lame` dùng thuộc tính `LameFact` (đặt trong file test, bỏ qua khi không chạy được `lame --version`).

| Test | Khẳng định |
|---|---|
| `Keeps_audio_that_is_not_16_bit_mono_wav` | Byte rác, MP3, WAV stereo → null, không chạy tiến trình |
| `Missing_tool_disables_audio_once` | Tên file chạy không tồn tại → null, `IsAvailable` false; gọi hai lần chỉ có một cảnh báo |
| `Encodes_speech_to_64_kbps_mp3` (`LameFact`) | WAV 5 giây tự tạo → MP3 hợp lệ, dung lượng trong khoảng 38–44 KB |
| `Shortened_result_is_rejected` | Kiểm hàm nội bộ `IsComplete(int mp3Bytes, double wavSeconds)`: đủ → true; thiếu 1 giây → false |
| `Cancel_and_timeout_leave_no_files` (`LameFact`) | Token đã hủy → `OperationCanceledException`; `Timeout` bằng 0 → `TimeoutException`; thư mục tạm không còn |

- [ ] **Step 2:** Thêm khung lớp cho đủ biên dịch, chạy filter `Mp3PreviewEncoderTests`, thấy fail.
- [ ] **Step 3: Viết bộ nén.**
  - Thư mục tạm riêng cho mỗi lần: `Directory.CreateTempSubdirectory("audio-preview-")`, xóa trong `finally`.
  - Tham số: `--quiet --cbr -b 64 -m m -q 2 in.wav out.mp3`. Đọc hết stderr để tiến trình không bị treo, không ghi nội dung đó vào log.
  - Hết giờ hoặc bị hủy: `Kill(entireProcessTree: true)` và chờ thoát trước khi xóa thư mục.
  - `Win32Exception` khi khởi động: đặt `IsAvailable = false`, cảnh báo một lần, trả null.
  - Mã thoát khác 0, không phải MP3 hoặc sai thời lượng: ném `InvalidDataException`. Lớn hơn 80% bản gốc: trả null.
- [ ] **Step 4:** Đăng ký singleton `IAudioPreviewEncoder` cạnh `CoverPreviewWorker` trong `DependencyInjection.cs`.
- [ ] **Step 5: Dockerfile.** Trong stage `core-api`: `USER root`, `apt-get update && apt-get install --yes --no-install-recommends lame && rm -rf /var/lib/apt/lists/*`, rồi `USER $APP_UID`. Không đổi stage `runtime` và `ai-api`.
- [ ] **Step 6: CI.** Ở job chạy `dotnet test StoryPlatform.sln` của hai workflow, thêm bước cài `lame` bằng `sudo apt-get` trước bước test.

---

### Task 3: Tác vụ nền nén giọng đọc

**Việc này làm gì (nói dễ hiểu):** Hệ thống tự nén dần giọng đọc cũ và mới, từng file một. Tranh làm trước, rồi tới giọng kể, tương tác và quiz.

**Cần thêm / còn thiếu:**
- Đã có: vòng lặp, đẩy file lỗi xuống cuối, ghi một cột `PreviewUrl`.
- Cần thêm: chọn file WAV đang dùng, thứ tự theo loại, nhánh nén MP3.
- Còn thiếu / ngoài phạm vi: chỉnh nhịp chạy; giữ như hiện tại.

**Interfaces — Consumes:** `IAudioPreviewEncoder` (Task 2), `MediaPreview.AudioSuffix` (Task 1).
**Produces:** constructor `CoverPreviewWorker` thêm tham số cuối `IAudioPreviewEncoder? audio = null`; null nghĩa là không nén âm thanh, nên các test cũ biên dịch và chạy như trước.

- [ ] **Step 1: Viết test** với bộ nén giả ghi lại đầu vào.

| Test | Khẳng định |
|---|---|
| `Creates_mp3_previews_for_audio_in_use` | `TtsAudio`, `LessonAudio`, `ListeningAudio`, `QuizAudio` có `….wav.preview.mp3`, upload `audio/mpeg` |
| `Pictures_then_narration_then_the_rest` | Thứ tự đọc: tranh, giọng kể và lời nhắn, tương tác, quiz, dù `Id` ngược lại |
| `Skips_audio_that_should_stay` | `.mp3`, `VocabularyAudio`, không `IsCurrent` → không đọc |
| `Without_the_tool_pictures_still_work` | `IsAvailable` false → không đọc file WAV nào, tranh vẫn có bản nhẹ |
| `Tool_lost_midway_does_not_mark_audio_as_kept` | Bộ nén trả null và chuyển `IsAvailable` false → không ghi vào danh sách giữ gốc, các file âm thanh còn lại của lượt được bỏ qua |
| `Failed_audio_goes_last_and_is_retried` | Bộ nén ném `InvalidDataException` → file khác được làm trước, lượt sau thử lại |

- [ ] **Step 2:** Chạy filter `CoverPreviewWorkerTests`, thấy test mới fail.
- [ ] **Step 3: Sửa worker.** Thêm nhánh âm thanh vào truy vấn: `IsCurrent`, một trong bốn loại, `Url` kết thúc `.wav`, `PreviewUrl` null hoặc khác `Url + AudioSuffix`. Danh sách loại dùng `List` (không dùng mảng trong truy vấn). Sắp xếp: số lần lỗi, nhóm loại, `Id` giảm dần. `CreatePreviewAsync` chọn bộ nén và MIME theo đuôi `.wav`. Câu log đổi thành "Media preview …".
- [ ] **Step 4:** Chạy lại, pass. Mở rộng `CoverPreviewPostgresTests` với một asset `TtsAudio` và bộ nén giả.

---

### Task 4: Màn đọc trả bản nhẹ

**Việc này làm gì (nói dễ hiểu):** Khi bé nghe truyện, trả lời câu hỏi hay mở truyện gia đình, hệ thống đưa bản MP3 nếu đã có.

**Cần thêm / còn thiếu:**
- Đã có: nội dung đọc và truyện gia đình đã dùng bản nhẹ cho mọi asset từ PR #386, nên tự đúng sau Task 1. Task này thêm test để giữ điều đó.
- Cần thêm: link trong kết quả trả lời tương tác.
- Còn thiếu / ngoài phạm vi: sổ từ vựng.

- [ ] **Step 1: Viết test.**
  - `ChildReadingServiceTests.GetContentAsync_AudioUsesPreviewsAndKeepsWordTimings`: link đoạn đọc là MP3, `WordTimingsJson` không đổi, `Url` trong dữ liệu không đổi.
  - `ChildListeningServiceTests.Answers_use_audio_previews`: phản hồi là MP3 ở lần trả lời đầu và khi gửi lại câu đã xong.
  - `ParentStoryPackageTests.Asset_download_uses_the_audio_preview`: route trả `audio/mpeg`, vẫn hỗ trợ tải từng phần.
- [ ] **Step 2:** Chạy ba nhóm test, thấy test trả lời tương tác fail; hai test còn lại phải pass ngay.
- [ ] **Step 3:** `ChildListeningService.SignAsync(result, assets, ct)`: tạo hàm tra `MediaPreview.DisplayPaths(assets)` và áp cho mọi link trước khi ký; ba nơi gọi truyền `context.Assets`.
- [ ] **Step 4:** Câu log của `ChildPackageAssetsController` đổi "Picture preview" thành "Media preview".
- [ ] **Step 5:** Chạy lại, pass.

---

### Task 5: Quiz ký link âm thanh

**Việc này làm gì (nói dễ hiểu):** Quiz đang trả đường dẫn âm thanh mà trình duyệt không mở được. Sau bước này bé nghe được giọng kể đã tạo sẵn cho câu hỏi, đáp án, lời khen và gợi ý.

**Cần thêm / còn thiếu:**
- Đã có: `IChildMediaUrlSigner` dùng ở các màn khác; Frontend đã phát được các link này.
- Cần thêm: ký link và dùng bản nhẹ trong `ChildQuizService`.
- Còn thiếu / ngoài phạm vi: quiz của truyện gia đình không có âm thanh tạo sẵn, giữ như cũ.

**Interfaces — Produces:** constructor `ChildQuizService(IUnitOfWork, IChildRewardService, IChildMediaUrlSigner? mediaUrls = null)`; null thì trả đường dẫn như cũ để test cũ không đổi.

- [ ] **Step 1: Viết test.**

| Test | Khẳng định |
|---|---|
| `GetQuizAsync_SignsQuestionAndChoiceAudio_UsingPreviews` | Link là bản ký của MP3; mốc chữ không đổi |
| `GetQuizAsync_UnsignableChoice_IsLeftOut` | Bộ ký trả null cho một đáp án → đáp án đó không có trong `ChoiceAudios`, các lựa chọn chữ vẫn đủ |
| `SubmitAnswerAsync_SignsFeedbackAndHintAudio` | Cả hai link được ký |
| `SubmitAnswerAsync_SigningFailure_KeepsTheAnswer` | Bộ ký ném lỗi → câu trả lời đã commit, không rollback, kết quả trả về không có link tiếng |

- [ ] **Step 2:** Chạy filter `ChildQuizServiceTests`, thấy test mới fail.
- [ ] **Step 3:** Ký mọi link của một lần gọi trong một lượt. Trong `SubmitAnswerAsync`, dựng kết quả như cũ rồi ký **sau** khối `try/catch` có rollback; lỗi ký được bắt riêng (trừ khi yêu cầu bị hủy) và hai link trả null.
- [ ] **Step 4:** Chạy lại cùng `ReadingQuizBranchTests` và `ReadingGapTests`, pass.

---

### Task 6: Kiểm chứng và tài liệu (Claude làm)

**Việc này làm gì (nói dễ hiểu):** Chạy toàn bộ test, thử công cụ nén trong image thật và gửi trang nghe thử. Người dùng nghe và đồng ý thì mới merge.

**Cần thêm / còn thiếu:**
- Đã có: cách chạy test song song với PostgreSQL tạm.
- Cần thêm: bản `lame` trên máy này, trang nghe thử, số đo độ lệch.
- Còn thiếu / ngoài phạm vi: Safari chỉ thử được khi có thiết bị; đo production sau khi deploy.

- [ ] **Step 1:** Xin người dùng một cách có `lame`: mở Docker Desktop (cách này kiểm được luôn image ARM64), hoặc cho phép tải bản `lame` cho Windows về thư mục tạm ngoài repo.
- [ ] **Step 2:** Build image `core-api` cho `linux/arm64`, chạy `lame --version` bên trong bằng user không phải root.
- [ ] **Step 3:** Trang nghe thử ngoài repo: ít nhất 6 đoạn thật, nhiều giọng, có đoạn trên 60 giây; WAV và MP3 cạnh nhau. Đo độ lệch trên Chrome bằng cách giải mã hai bản và so vị trí khớp nhất; tối đa 60 ms. **Dừng chờ người dùng nghe và đồng ý.** Nghe kém thì đổi `Kbps` thành 80 và làm lại bước này.
- [ ] **Step 4:** `dotnet build StoryPlatform.sln`: 0 lỗi, không có cảnh báo mới. Chạy song song bốn bộ test, bộ integration dùng PostgreSQL tạm; xong thì tắt và xóa dữ liệu tạm. Test `LameFact` phải thực sự chạy ít nhất một lần, trên máy này hoặc trên CI.
- [ ] **Step 5:** `git grep`: bản nhẹ không xuất hiện trong `Moderation`, `ContentReports`, `MediaGeneration`, `ParentPackageAssetsController`, `ChildNotebookService`; không có chỗ nào gán vào `Url`.
- [ ] **Step 6:** Cập nhật `API_FRONTEND_ACTOR_FLOWS.md`: âm thanh nội dung đọc và truyện gia đình có thể là MP3; link âm thanh quiz đã ký và có hạn.
- [ ] **Step 7:** `git status`, `git diff`: chỉ có file trong bảng File Structure, spec và plan.
- [ ] **Step 8 (sau khi deploy, khi người dùng yêu cầu):** sau khoảng 2 giờ đo số file đã nén, dung lượng, CPU và cảnh báo; mở thử một truyện thường, một truyện gia đình và một quiz.
