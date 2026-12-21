# Thiết kế: dừng gọi lại Google không giới hạn khi căn chữ và định vị đồ vật

Ngày: 2026-12-21. Phạm vi: chỉ Backend (`AI_Storytelling_Backend`). Không đổi Frontend, Mobile, API hay DTO.

Trạng thái: người dùng đã duyệt ngày 21/12/2026 và cho Claude viết code. Đã bổ sung quy tắc riêng cho Tìm trong tranh khi triển khai (mục 6.3).

## 1. Lý do

Khi rảnh, `MediaGenerationWorker` chạy bù cho truyện đã có media. Hai việc trong đó gọi Google có tính tiền và **không có điểm dừng khi kết quả luôn không đạt**:

| Việc | Khi nào làm lại | Vì sao không dừng |
|---|---|---|
| Căn chữ theo giọng đọc (`BackfillWordTimingsAsync`) | Mỗi 1 giờ, từng audio | Chữ nghe lại khớp dưới 80% thì `return true` mà không lưu gì. Audio vẫn thiếu mốc nên lại vào danh sách |
| Định vị đồ vật trên tranh (`BackfillListeningHotspotsAsync`) | Mỗi 15 phút, từng truyện | Không thấy đồ vật thì khung vẫn trống nên lại vào danh sách |

Lần thử gần nhất chỉ nhớ trong bộ nhớ (`WordTimingAttempts`, `HotspotAttempts`), nên mỗi lần deploy hoặc khởi động lại là thử lại ngay từ đầu.

Hai chỗ gọi thừa khác có cùng nguyên nhân:

- Lúc tạo truyện, `SttAlignedTtsProvider` đã nghe lại audio và bị loại. Vòng rảnh sau đó nghe lại đúng audio ấy lần nữa.
- `LocateListeningHotspotsAsync` chạy sau **mỗi** ảnh vẽ xong (`MediaGenerationService.ImageTasks.cs`). Đồ vật không thấy trên một tranh đã có sẽ bị hỏi lại mỗi khi một ảnh khác của truyện xong.

Hậu quả thứ ba: mỗi vòng chỉ lấy 100 audio (hoặc 50 mục định vị) có Id nhỏ nhất. Mục hỏng mãi chiếm chỗ, mục mới hơn có thể không bao giờ được chạy bù.

**Số liệu đã có:**

- Log prod ngày 21/12/2026: truyện thử #151 có 8 audio bị loại lúc tạo. Các ngày 15, 19 và 20/12 cũng có (8, 5 và 3 audio).
- Giá đang lưu là 416đ/phút nghe lại. Một audio dài 1 phút hỏng mãi tốn tối đa 416 × 24 ≈ 10.000đ/ngày.
- **Chưa đo được** tổng tiền thật do chạy bù. Các con số trên suy ra từ code và đơn giá.

## 2. Mục tiêu

1. Google đã trả lời mà audio vẫn không căn được chữ thì không nghe lại audio đó nữa, kể cả sau khi khởi động lại.
2. Mỗi đồ vật trên mỗi tranh được hỏi tối đa 3 lần. Riêng Tìm trong tranh sau đó còn được hỏi lại mỗi ngày một lần (mục 6.3).
3. Người duyệt đổi tên đồ vật, đổi câu trích, hoặc tranh được thay thì được định vị lại như hiện nay.
4. Lỗi tạm thời (mạng, 403, 429, 5xx, hết thời gian chờ, lỗi kho lưu trữ) không làm mất lượt thử.
5. Mục đã dừng không chiếm chỗ của mục khác.

## 3. Không làm

- Không đổi ngưỡng khớp 80%, cách so chữ, model hay prompt. Vì sao audio khớp thấp là việc khác (mục 12).
- Không đổi hai việc chạy bù còn lại (câu hướng dẫn, giọng đọc câu đố): chúng đã có `_assetMaxAttempts`.
- Không giảm số lần vẽ lại ảnh.
- Không thêm ô cấu hình trên trang admin.

**Phản mục tiêu:** truyện bị chặn hoặc hiện lỗi vì thiếu mốc chữ hay thiếu khung. Mốc chữ và khung của câu Đúng/Sai là phần phụ, thiếu thì truyện vẫn đọc và chơi được. Khung của Tìm trong tranh thì bắt buộc, nên có quy tắc riêng ở mục 6.3.

## 4. Các cách đã cân nhắc

| Cách | Ưu | Nhược |
|---|---|---|
| **A. Lưu kết quả "đã thử, không được" vào bảng (chọn)** | Dừng hẳn, còn hiệu lực sau deploy, lọc được bằng SQL nên không chiếm chỗ | Cần migration thêm cột |
| B. Chỉ đếm trong bộ nhớ | Không cần migration | Mỗi lần deploy lại tính tiền từ đầu; nhiều máy chạy song song thì đếm riêng |
| C. Chỉ kéo dài thời gian chờ (1 giờ thành 7 ngày) | Sửa một dòng | Vẫn trả tiền mãi; bộ nhớ vẫn mất khi deploy; vẫn chiếm chỗ |

## 5. Thay đổi dữ liệu

Một migration, tên `AddMediaBackfillStops`:

| Bảng | Cột | Kiểu | Ý nghĩa |
|---|---|---|---|
| `media_assets` | `WordTimingUnavailable` | boolean, not null, mặc định `false` | Audio hiện tại đã xác định là không căn được chữ |
| `listening_interactions` | `HotspotMisses` | integer, not null, mặc định `0` | Số lần Google trả lời mà không có khung dùng được |
| `listening_interactions` | `HotspotMissAssetId` | integer, null | Tranh ứng với số lần trên |
| `listening_interaction_options` | `HotspotMisses`, `HotspotMissAssetId` | như trên | Như trên, cho câu Đúng/Sai |

`HotspotMissAssetId` không có khoá ngoại, giống `AssetId` đang nằm trong `HotspotJson`. Thêm CHECK `HotspotMisses >= 0` cho hai bảng.

Không sửa dữ liệu cũ trong migration. Sau deploy, audio cũ đang hỏng được nghe thêm **đúng một lần** rồi dừng; đồ vật cũ được hỏi thêm tối đa 3 lần rồi dừng.

## 6. Quy tắc

### 6.1. Căn chữ

`BackfillWordTimingsAsync` chỉ lấy audio có `WordTimingUnavailable = false`, lọc ngay trong truy vấn trước `Take(100)`.

| Kết quả | Xử lý |
|---|---|
| Khớp đủ | Lưu mốc như hiện nay |
| Google đã trả lời nhưng khớp dưới ngưỡng, hoặc không nghe ra chữ nào | Đặt `WordTimingUnavailable = true` |
| Audio rỗng hoặc lớn hơn `WordTimingBackfillMaxBytes`; không còn văn bản gốc | Đặt `true` (không gọi Google) |
| STT lỗi hoặc hết thời gian chờ; kho lưu trữ lỗi | Không đặt, thử lại sau 1 giờ như hiện nay |

Một lần trả lời là đủ vì cùng audio, cùng model thì nghe lại gần như không đổi.

Trước khi đặt cờ phải đọc lại dòng như nhánh thành công: audio đã đổi `Url`, đã xoá hoặc đã có mốc thì bỏ qua.

Lúc tạo audio:

- `SttAlignedTtsProvider`: khi khớp dưới ngưỡng, trả audio kèm metadata `wordTimingRejected = "true"`. Chỉ nhánh này. Nhánh lỗi và nhánh không cắt được lát giữ nguyên.
- Hai nơi lưu audio (đoạn kể trong `MediaGenerationService.cs`, phần nghe trong `MediaGenerationService.ListeningMedia.cs`) luôn gán `WordTimingUnavailable`: `true` khi có metadata trên, còn lại `false`. Phần nghe không cần mốc thì gán `false`. Nhờ vậy audio tạo lại luôn được tính từ đầu.
- Nhánh dùng lại audio của truyện khác (`TryGetCrossStoryAudio`) gán `false`.

### 6.2. Định vị đồ vật

Hằng số `HotspotMaxMisses = 3`.

`IPictureObjectLocator.LocateAsync` giữ nguyên chữ ký, nhưng làm rõ hai loại kết quả đang bị trộn vào `null`:

| Tình huống | Hiện nay | Mới |
|---|---|---|
| Google trả lời: không thấy, độ tin dưới 0,5, khung sai hoặc JSON hỏng | `null` | `null`, tính là một lần trượt |
| HTTP lỗi, lỗi mạng, hết thời gian chờ, chưa cấu hình khoá | `null` | Ném `PictureLocatorUnavailableException`, không tính |

`TryLocateAsync` bắt exception này, ghi cảnh báo chỉ gồm loại lỗi và id, rồi coi như chưa có khung. Lỗi đọc tranh từ kho cũng không tính. Khung Google trả về không hợp lệ theo `HotspotBox.IsValid` thì tính là trượt.

Trong `LocateListeningHotspotsAsync` (dùng chung cho lúc tạo truyện, gói phụ huynh và chạy bù):

1. Số lần trượt hiện hành = `HotspotMisses` nếu `HotspotMissAssetId` đúng bằng tranh đang xét, ngược lại là 0.
2. Đủ 3 thì bỏ qua, không gọi Google (trừ mục 6.3).
3. Trượt thì cộng 1 và ghi `HotspotMissAssetId`. Nếu người duyệt vừa sửa trong lúc chờ (`PictureSearchUnchanged` hoặc `EvidenceUnchanged` trả `false`) thì không cộng.
4. Tìm thấy thì lưu khung và đưa số lần trượt về 0.

`BackfillListeningHotspotsAsync` lọc `HotspotMisses < 3` trong truy vấn, trước `Take(50)`, và lấy mục ít lần trượt trước. Thời gian chờ 15 phút giữ nguyên. Bỏ qua truyện trong thùng rác.

Đưa số lần trượt về 0 (và `HotspotMissAssetId` về null) tại:

| Nơi | Khi nào |
|---|---|
| `StoryReviewService.Listening.cs` | Cùng điều kiện đang xoá `HotspotJson` của tương tác hoặc của câu |
| `FindingFragmentApplier.cs` | `TargetLabel` thật sự đổi. Đồng thời xoá `HotspotJson`, vì hiện nay khung của đồ vật cũ vẫn còn sau khi đổi tên |
| `InvalidateListeningHotspotsAsync` | Tranh bị thay: đưa về 0 các mục Tìm đồ vật và câu Đúng/Sai có `HotspotMissAssetId` là tranh bị thay |

Bản sao tương tác sang phiên bản truyện mới bắt đầu từ 0. Không cần sửa nơi sao chép.

### 6.3. Riêng Tìm trong tranh: thử lại thưa, không dừng hẳn

Phát hiện khi triển khai: `MediaReadinessService` coi khung của Tìm trong tranh là media bắt buộc (`"{id}:i:hotspot"`). Thiếu khung thì gói media chưa đủ (`MEDIA_PACKAGE_INCOMPLETE`) và truyện không đi tiếp được. Dừng hẳn sau 3 lần sẽ làm truyện kẹt, trong khi trước đây việc thử lại vẫn có thể tìm ra.

Quy tắc: trượt đủ 3 lần thì chạy bù chỉ hỏi lại mỗi 24 giờ (`ExhaustedSearchRetryAfter`), và chỉ với phiên bản hiện tại của truyện không nằm trong thùng rác. Bước định vị sau mỗi ảnh không dùng ngoại lệ này. Mốc 24 giờ nhớ trong bộ nhớ, nên sau mỗi lần khởi động lại có thể thêm một lần hỏi.

## 7. File cần sửa

- `StoryPlatform.Domain/Entities/`: `MediaAsset.cs`, `ListeningInteraction.cs`, `ListeningInteractionOption.cs`.
- `StoryPlatform.Infrastructure/Persistence/Configurations/`: ba file cấu hình tương ứng; migration `AddMediaBackfillStops` và snapshot.
- `StoryPlatform.Infrastructure/AI/`: `SttAlignedTtsProvider.cs`, `GeminiPictureObjectLocator.cs`.
- `StoryPlatform.Application/Features/MediaGeneration/`: `Interfaces/IMediaGenerationServices.cs` (exception mới đặt cạnh interface), `Services/MediaGenerationService.cs`, `.ListeningMedia.cs`, `.WordTimingBackfill.cs`, `.ListeningHotspots.cs`.
- `StoryPlatform.Application/Features/StoryReview/Services/StoryReviewService.Listening.cs`.
- `StoryPlatform.Application/Features/Moderation/Services/FindingFragmentApplier.cs`.
- `Database/ai_storytelling_platform.dbml`. Seed không cần sửa vì các cột đều có mặc định hoặc cho phép null.

## 8. Trường hợp biên

| Tình huống | Kết quả mong đợi |
|---|---|
| Google bị khoá dự án vài ngày (403) | Không audio hay đồ vật nào mất lượt; có lại thì chạy bù tiếp |
| Khởi động lại sau khi đã dừng | Không gọi Google |
| Tạo lại giọng đọc của đoạn đã bị đánh dấu | Cờ theo audio mới; audio mới khớp thì có mốc |
| Truyện có 9 ảnh, một đồ vật không thấy trên tranh đã xong | Tối đa 3 lần hỏi, không phải mỗi ảnh một lần |
| Ảnh thứ 5 mới là tranh của tương tác | Trước đó chưa có tranh thì không gọi, không tính trượt |
| Người duyệt đổi tên đồ vật sau khi đã dừng | Được định vị lại ngay |
| Tìm trong tranh không thấy đồ vật sau 3 lần | Hỏi lại mỗi 24 giờ, từ trước là mỗi 15 phút |
| Phiên bản cũ hoặc truyện trong thùng rác đã đủ 3 lần | Không hỏi nữa |
| 100 audio cũ đã dừng, có 1 audio mới thiếu mốc | Audio mới vẫn được chạy bù |
| Muốn chạy lại sau khi cải thiện cách căn chữ | Đặt `WordTimingUnavailable` về `false` bằng SQL |

## 9. Test cần viết

**Unit:**

1. Chạy bù căn chữ khớp thấp: lần hai không gọi STT, kể cả khi đã qua 1 giờ và với bộ nhớ thử lại trống.
2. STT lỗi và kho lỗi: không đặt cờ, qua 1 giờ thì gọi lại.
3. Audio quá lớn và mất văn bản gốc: đặt cờ, không gọi STT.
4. Audio đổi `Url` trong lúc chờ STT: không đặt cờ.
5. 100 audio đã dừng không chặn audio thứ 101.
6. `SttAlignedTtsProvider`: khớp thấp có `wordTimingRejected`; STT lỗi thì không có.
7. Lưu đoạn kể và phần nghe: đặt cờ khi có metadata; tạo lại audio khớp thì cờ về `false`.
8. Định vị trượt 3 lần thì Đúng/Sai dừng hẳn, Tìm trong tranh chuyển sang mỗi 24 giờ; HTTP lỗi không tính; khung không hợp lệ có tính. Làm cho cả Tìm đồ vật và Đúng/Sai.
9. Nhiều ảnh xong liên tiếp: tổng số lần hỏi cho một đồ vật không quá 3.
10. Đổi tên, đổi câu trích, thay tranh, áp gợi ý sửa của kiểm duyệt: số lần trượt về 0 và được định vị lại. Áp gợi ý đổi `TargetLabel` thì khung cũ bị xoá; không đổi thì giữ khung.
11. `GeminiPictureObjectLocator`: 403, 429, 500 và hết thời gian chờ thì ném exception; `found=false` và JSON hỏng thì trả `null`.

**PostgreSQL:** migration chạy lên và xuống; truy vấn lọc của hai việc chạy bù dịch được sang SQL; seed chạy được.

Test cũ `..._RetriesOnlyAfterTheCooldown` phải pass nguyên vẹn. Không sửa kỳ vọng của test cũ. Test cũ hỏng thì dừng và báo.

Biến static trong bộ nhớ dùng chung giữa các test, nên mỗi test dùng Id riêng và đẩy đồng hồ giả qua thời gian chờ, để chắc chắn việc dừng đến từ dữ liệu đã lưu.

## 10. Tài liệu cần cập nhật

- `docs/MEDIA_PHASE5_IMAGE_TTS_API_GUIDE.md`: nếu có mục chạy bù thì thêm quy tắc dừng.

## 11. Triển khai và cách kiểm

1. Trước deploy, ghi lại "Căn chữ theo giọng đọc" và "Kiểm tra ảnh" ở tab Chi phí AI, hai lần cách nhau hơn 1 giờ khi không ai tạo truyện. Phần tăng là chi phí đang bị lãng phí.
2. Deploy Backend. Migration chỉ thêm cột nên không cần dừng hệ thống.
3. Trong vài giờ đầu có thể tăng lần cuối, vì các mục hỏng cũ được thử lại theo mục 5.
4. Sau đó đo lại như bước 1. "Căn chữ" phải đứng yên khi không ai tạo truyện; "Kiểm tra ảnh" chỉ tăng tối đa một lần gọi mỗi ngày cho mỗi mục Tìm trong tranh còn thiếu khung.

## 12. Ngoài phạm vi, nên làm sau

- Vì sao nhiều audio khớp dưới 80% (8 audio ở truyện #151). Các đoạn này không tô chữ theo giọng đọc cho bé.
- Tiền tạo ảnh của truyện #151 tương đương khoảng 15 ảnh trong khi cần khoảng 9.
- Căn chữ chạy bù chưa loại truyện trong thùng rác và phiên bản cũ. Mỗi audio nay chỉ nghe thêm một lần nên không còn gấp.

## 13. Ràng buộc

- Không đổi bước duyệt nội dung cho trẻ, kiểm tra an toàn ảnh, hay luật trừ và trả lượt.
- Không đọc, in hoặc chép `appsettings.*.json`, `.env`, connection string.
- Code theo TDD: viết test, thấy fail, rồi mới sửa.
- Tạo nhánh mới từ `origin/main`. Không commit, push hoặc mở PR khi người dùng chưa yêu cầu.
