# Giọng đọc nhẹ dạng MP3 cho màn đọc của bé

- **Ngày:** 2026-12-25
- **Trạng thái:** Đã duyệt ngày 2026-12-25
- **Repo:** Backend. Frontend không phải sửa.
- **Nối tiếp:** `2026-12-25-reader-webp-pictures-design.md` (PR #386, đã deploy)

## 1. Lý do

Tranh đã nhẹ đi khoảng 8 lần. Phần nặng nhất còn lại khi bé mở truyện là giọng đọc, lưu dạng WAV không nén. Số liệu kho media production ngày 25/12/2026, gồm cả bản cũ:

| Loại âm thanh | Số file | Dung lượng giữa (median) | Tổng |
|---|---|---|---|
| Giọng kể (`audio-…wav`) | 625 | 2.211 KB | 1.442 MB |
| Câu hỏi quiz (`quiz-…wav`) | 4.806 | 167 KB | 859 MB |
| Tương tác nghe (`listening-…wav`) | 3.140 | 164 KB | 543 MB |
| Từ vựng (`vocab-…wav`) | 996 | 55 KB | 54 MB |

13 file lấy mẫu đều là 24 kHz, 16-bit, mono, tức 48 KB mỗi giây. MP3 64 kbps cố định là 8 KB mỗi giây, **nhẹ hơn 6 lần**. Ví dụ đoạn kể 44,7 giây: 2.096 KB còn khoảng 357 KB.

**Lợi ích thật nằm ở đâu:**
- **Truyện gia đình:** Frontend phải tải xong cả file qua server API rồi mới phát được. Đây là nơi bé chờ lâu nhất.
- **Mạng yếu và 4G:** giọng kể đang cần 384 kbps liên tục, sau khi nén chỉ cần 64 kbps.
- **Tải sẵn trang sau:** xong sớm hơn, ít tranh băng thông với tranh.

Với truyện thường trên mạng nhanh, trình duyệt vừa tải vừa phát nên bé có thể không thấy khác nhiều.

## 2. Mục tiêu

- Giọng kể, lời nhắn cuối truyện, âm thanh tương tác và quiz trong màn của bé dùng bản MP3 khi đã có, gồm cả truyện gia đình.
- Âm thanh cũ và mới đều có bản nhẹ mà không cần thao tác tay.
- Chữ vẫn sáng đúng theo giọng đọc.
- Bé vẫn nghe bản gốc nếu bản nhẹ chưa có hoặc bị lỗi.

## 3. Không làm

- **Từ vựng.** File chỉ khoảng 55 KB. Sổ từ còn chép đường dẫn âm thanh sang asset khác (`ChildNotebookService`), nên đưa bản nhẹ vào đó dễ lưu nhầm.
- Bản ghi âm của bé, lời của bạn kể chuyện (`storytelling/…`) và file âm thanh cố định của Frontend.
- Đổi định dạng lúc tạo giọng. Bản gốc WAV vẫn là bản lưu, bản để duyệt và bản để căn mốc chữ.
- Xóa WAV gốc để tiết kiệm kho.

**Phản mục tiêu:** không đưa đường dẫn MP3 vào `MediaAsset.Url`; không để lỗi nén làm bé mất tiếng; không cho màn duyệt nghe bản nén.

## 4. Phương án

| | A. LAME, MP3 64 kbps (chọn) | B. Opus bằng thư viện C# | C. AAC/ffmpeg |
|---|---|---|---|
| Phát trên iPad, iPhone cũ | Có | Ogg Opus chỉ chạy trên Safari mới | Có |
| Thứ cần thêm | Gói hệ điều hành `lame` trong Dockerfile | Một package NuGet | Gói ffmpeg, kéo theo nhiều thư viện |
| Dung lượng | Nhẹ hơn 6 lần | Có thể nhẹ hơn 10 lần | Tương đương A |

Chọn A vì mọi trình duyệt đều phát được. Bitrate cố định giúp tua đúng chỗ, điều mà việc tô chữ và chạm vào chữ để nghe cần tới. Chạy `lame` như tiến trình riêng: treo thì dừng được, hỏng cũng không kéo sập API.

Không thêm package .NET. Cần thêm một gói hệ điều hành, phải được duyệt cùng spec này.

## 5. Thiết kế

### 5.1. Khóa bản nhẹ

`MediaPreview.KeyFor(url)` chọn đuôi theo file gốc: `.wav` → `<url>.preview.mp3`, còn lại giữ `<url>.preview.webp`. `ValidKey`, `DisplayPath`, `DisplayPaths` và việc xóa file khi dọn truyện dùng chung hàm này nên tự đúng cho âm thanh. Dùng lại cột `MediaAsset.PreviewUrl`, **không có migration**.

### 5.2. Bộ nén `Mp3PreviewEncoder` (Infrastructure/Storage, file mới)

`Task<byte[]?> TryEncodeAsync(byte[] wav, CancellationToken ct)`:
1. Chỉ nhận WAV PCM 16-bit mono (dùng kiểm tra sẵn có của `PcmAudioConverter`). Loại khác trả null, giữ bản gốc.
2. Ghi file tạm trong một thư mục tạm riêng, chạy `lame --quiet --cbr -b 64 -m m -q 2 <vào> <ra>` bằng danh sách tham số, không qua shell. Tên file do server tự sinh.
3. Quá 60 giây hoặc bị hủy thì dừng tiến trình. Thư mục tạm luôn được xóa.
4. Chỉ nhận kết quả khi: `lame` trả mã 0, là MP3 hợp lệ, nhỏ hơn 80% bản gốc, và **thời lượng khớp bản gốc trong 0,3 giây** (tính từ dung lượng và bitrate). Điều này chặn trường hợp bé nghe một bản bị cụt.
5. Máy không có `lame`: ghi một cảnh báo rồi tắt phần âm thanh tới khi khởi động lại. Phần tranh vẫn chạy.

### 5.3. Tác vụ nền

`CoverPreviewWorker` giữ nguyên tên, công tắc và nhịp chạy, chọn thêm asset `Ready`, `IsCurrent`, có `Url` đuôi `.wav`, loại `TtsAudio`, `LessonAudio`, `ListeningAudio`, `QuizAudio`.

Thứ tự: file chưa từng lỗi, ảnh bìa, tranh khác, giọng kể và lời nhắn, tương tác, quiz; trong mỗi nhóm thì file mới trước. Vẫn xử lý từng file một.

Ước tính theo nhịp đo được của PR #386 (khoảng 8 giây mỗi file): giọng kể xong trong khoảng 1,5 giờ, toàn bộ tối đa khoảng 19 giờ. Trong lúc đó bé vẫn nghe bản gốc.

### 5.4. Trả link cho bé

- **Nội dung đọc:** `ChildReadingService` đã truyền `DisplayPaths(assets)` cho mọi link nên tự có bản nhẹ.
- **Truyện gia đình:** `ChildPackageAssetsController` đã đọc bản nhẹ và quay về bản gốc khi lỗi. Sửa câu log cho đúng với cả âm thanh.
- **Kết quả câu trả lời tương tác:** `ChildListeningService.SignAsync` nhận thêm hàm tra từ `context.Assets` và áp cho mọi link âm thanh, ở cả ba nơi gọi.
- **Quiz:** xem 5.5.

### 5.5. Quiz: ký link âm thanh

`ChildQuizService` đang trả thẳng khóa file trong kho (`101/versions/…wav`), không qua `IChildMediaUrlSigner` như các màn khác. Theo code, trình duyệt không tải được đường dẫn này; Frontend (`useNarrator`) có giọng đọc của trình duyệt làm phương án dự phòng, nên bé nhiều khả năng nghe giọng máy hoặc không nghe gì thay vì giọng kể đã tạo sẵn. **Điều này mới đọc từ code, chưa thử trên production.**

Sửa cùng lúc vì nằm đúng những dòng cần đổi: thêm `IChildMediaUrlSigner?` tùy chọn vào constructor; ký link câu hỏi, đáp án, phản hồi và gợi ý bằng đường dẫn hiển thị. Link không ký được thì trả null; đáp án không có link thì bỏ khỏi `ChoiceAudios`.

Việc ký phải nằm ngoài transaction của `SubmitAnswerAsync`.

### 5.6. Dockerfile

Cài `lame` trong stage `core-api` của `Dockerfile` ở gốc repo, rồi trả lại user không phải root. Không đổi stage của AI API.

## 6. Quy tắc nghiệp vụ và an toàn

- MP3 là cùng nội dung đã được người duyệt, chỉ đổi cách nén. Không tạo âm thanh mới, không đổi trạng thái duyệt.
- Moderator, Creator, phụ huynh xem trước và báo cáo nội dung vẫn nghe WAV gốc.
- Căn mốc chữ vẫn đọc WAV gốc.
- Truyện gia đình giữ hai lần kiểm quyền và `no-store`.
- Log chỉ ghi mã asset và loại lỗi.

## 7. Trường hợp biên

| Trường hợp | Kết quả |
|---|---|
| Âm thanh được tạo lại | `Url` đổi, bản nhẹ cũ hết hiệu lực, bé nghe bản gốc mới tới khi có MP3 |
| File gốc đã là MP3 | Không chọn, giữ nguyên |
| Asset dùng chung một file | Nén một lần, ghi cho mọi asset cùng `Url` |
| Server khởi động lại giữa chừng | Lượt sau làm lại từ đầu file đó |
| File gốc mất | Cảnh báo một lần, xếp xuống cuối, thử lại sau |
| MP3 có khoảng lặng đầu do cách mã hóa | Khoảng 46 ms ở 24 kHz nếu trình duyệt không tự bỏ; phải đo ở mục 9 |

## 8. Test

- `MediaPreview`: `.wav` → `.preview.mp3`; ảnh giữ nguyên; bản nhẹ sai đuôi không hợp lệ.
- `Mp3PreviewEncoder`: đầu vào không phải WAV mono 16-bit → null; không có `lame` → null và chỉ cảnh báo một lần; hủy → dừng và dọn file tạm; kết quả cụt bị từ chối. Test nén thật chỉ chạy khi máy có `lame`; CI cài gói này để test luôn chạy.
- Worker: chọn đúng loại, đúng thứ tự; bỏ `.mp3`, từ vựng, asset không còn dùng; thiếu `lame` vẫn làm tranh; câu truy vấn chạy trên PostgreSQL.
- Nội dung đọc, câu trả lời tương tác và truyện gia đình trả bản MP3; `Url` trong dữ liệu không đổi.
- Quiz: mọi link được ký; thiếu bản nhẹ dùng bản gốc; ký lỗi không làm hỏng câu trả lời.
- Dọn truyện xóa cả `.preview.mp3`.

Test cũ không được đổi kỳ vọng. Test nào hỏng thì dừng và báo.

## 9. Kiểm trước khi merge

`lame` chưa có trên máy đang dùng nên **chất lượng và độ lệch chưa được thử**. Trước khi merge phải có:
1. Trang nghe thử ít nhất 6 đoạn thật (nhiều giọng, có đoạn dài trên 60 giây), WAV và MP3 cạnh nhau, người dùng nghe và đồng ý. Nếu 64 kbps nghe kém thì thử 80 kbps.
2. Đo độ lệch giữa WAV và MP3 trên Chrome; chấp nhận tối đa 60 ms. Thử thêm Safari nếu có thiết bị.
3. Build image Docker cho ARM64 và chạy được `lame` bên trong.

## 10. Sau khi deploy

Đo số file đã nén, dung lượng, CPU và cảnh báo sau khoảng 2 giờ, rồi mở thử một truyện thường, một truyện gia đình và một quiz bằng tài khoản bé.

Tắt nhanh: `MediaPreview:Enabled = false` ngừng tạo bản mới (cả tranh lẫn âm thanh). Bản đã tạo vẫn được dùng; muốn quay hẳn về WAV thì revert PR.

## 11. File dự kiến sửa

- **Tạo:** `Mp3PreviewEncoder.cs` và file test của nó.
- **Sửa:** `MediaPreview.cs`, `PcmAudioConverter.cs`, `CoverPreviewWorker.cs`, `ChildPackageAssetsController.cs`, `ChildListeningService.cs`, `ChildQuizService.cs`, `Dockerfile`, `.github/workflows/dotnet-ci.yml` và `deploy-core-api.yml` (cài `lame` cho test), các file test liên quan, `docs/API_FRONTEND_ACTOR_FLOWS.md`.
