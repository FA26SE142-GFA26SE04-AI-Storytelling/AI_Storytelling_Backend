# Giảm truy vấn ở thư viện gia đình, sổ từ vựng và tín hiệu đọc của bé

Trạng thái: đã duyệt ngày 23/12/2026, gồm R5 (tín hiệu bỏ kiểm tra phần học) và R6 (tab ẩn không tính giờ đọc).

## 1. Lý do

Core API production chạy 0,25 vCPU, dùng chung với các worker. Ba chỗ dưới đây chạy mỗi khi bé vào sảnh hoặc đang đọc, và gọi DB nhiều hơn cần thiết. Số liệu đếm từ code, chưa đo trên hệ thống thật, và không tính bước xác thực token.

Một lần kiểm tra đầy đủ gói gia đình (`ParentStoryPackageReader.AuthorizeAsync`) cần khoảng 20 truy vấn:

- 12 truy vấn về quyền: xác nhận gia đình, gói, truyện, phiên bản, tài khoản phụ huynh, hồ sơ bé (2 lần), chính sách an toàn, hồ sơ học, luật chủ đề, chủ đề, mục kiểm duyệt.
- Tối đa 8 truy vấn về nội dung gói: đếm từ vựng, quiz và bài nghe; media; câu hỏi nghe, lựa chọn, cảnh, đoạn.

| Nơi | Hiện tại |
|---|---|
| `ParentAuthoringService.ChildLibraryAsync` (`GET child/manual-stories`), gọi khi bé vào sảnh | Khoảng 22 truy vấn cho **mỗi** truyện. 10 truyện là khoảng 220 |
| `ChildNotebookService.BuildAsync` (`GET child/notebook`) | Khoảng 22 truy vấn cho **mỗi từ** thuộc gói gia đình, kể cả khi nhiều từ cùng một gói. 30 từ là khoảng 660 |
| Frontend: `ChildReadingLibrary` và `KidLobbySide` | Vào sảnh thì sổ từ vựng được tải **hai lần** |
| `ChildReadingService.GetSignalAsync`, gọi mỗi 8 giây khi bé đọc truyện gia đình | Khoảng 21 truy vấn cộng 2 truy vấn giờ đọc, kể cả khi tab bị ẩn |

## 2. Phạm vi

**Mục tiêu**

- Số truy vấn của thư viện gia đình không tăng theo số truyện có gói.
- Số truy vấn của sổ từ vựng không tăng theo số từ hay số gói.
- Tín hiệu đọc chỉ kiểm tra những gì có thể khiến bé phải dừng đọc.
- Vào sảnh chỉ tải sổ từ vựng một lần.

**Không làm**

- Không đổi route, DTO, schema, index, mã lỗi.
- Không đổi chu kỳ 8 giây khi tab đang hiện. Tài liệu API yêu cầu gọi mỗi 10 giây trở xuống để bé dừng trong vòng 15 giây.
- Không gộp truy vấn cho xác nhận kiểu cũ (`ParentStoryPackageId == null`). Các xác nhận này giữ đường kiểm tra hiện tại, nên vẫn tăng theo số truyện kiểu cũ.
- Không sửa phiên đọc truyện cộng đồng. Tín hiệu của loại này chỉ cần vài truy vấn.

**Phản mục tiêu**

- Không cache kết quả kiểm tra quyền, chính sách an toàn hay trạng thái gói giữa các request. Thu hồi phải có hiệu lực ở request kế tiếp.
- Không bỏ điều kiện quyền, đồng thuận, chính sách an toàn hay kiểm duyệt nào.
- Không để quy tắc kiểm tra gói tồn tại thành hai bản.

## 3. Phương án

| Phương án | Đánh giá |
|---|---|
| A. Cache kết quả kiểm tra vài giây | Loại: bé có thể còn thấy truyện sau khi phụ huynh thu hồi |
| B. Giữ vòng lặp, chỉ nhớ dữ liệu của bé trong một request | Chưa đủ: vẫn khoảng 13 truy vấn mỗi truyện |
| C. Danh sách chỉ xem trạng thái xác nhận, bỏ kiểm tra gói | Loại: bé thấy truyện bị kiểm duyệt chặn hoặc không còn hợp với chính sách |
| **D. Tách "nạp dữ liệu" khỏi "xét điều kiện", nạp một lần cho nhiều gói** | **Chọn** |

## 4. Quy tắc

### R1. Tách nạp dữ liệu và xét điều kiện

Trong `ParentPackageContext`:

- Tách `CaptureAsync` thành hai phần: nạp dữ liệu (tài khoản, hồ sơ bé, chính sách, hồ sơ học, luật, chủ đề) và một hàm thuần dựng `ParentPackageAudience` từ dữ liệu đó cùng `generationProfile`. `CaptureAsync` gọi hai phần này; chữ ký, thứ tự lỗi và `Fingerprint` không đổi.
- Tách phần so sánh trong `ValidateAsync` (nguồn truyện, `ContextFingerprint`, đồng thuận) thành hàm thuần dùng chung.

Trong `ParentStoryPackageReader`:

- Điều kiện của xác nhận và gói trong `AuthorizePackageAsync` thành một hàm thuần.
- `ValidateManifestAsync` tách thành nạp dữ liệu cho **một hoặc nhiều** gói, và hàm thuần xét từng gói. Hàm công khai giữ nguyên chữ ký và gọi hai phần này cho một gói.
- Từ vựng, quiz và bài nghe được nạp dòng rồi đếm trong RAM với đúng điều kiện cũ (`ParentStoryPackageId`, `StoryVersionId`, chưa xóa). Danh sách id rỗng thì không truy vấn.
- Id truyền vào truy vấn là `List<int>`, không phải mảng, vì EF Core trên .NET 10 không dịch được `int[].Contains`.
- Giữ thứ tự kiểm tra và mã lỗi hiện nay.

### R2. Kiểm tra nhiều gói một lần

Thêm vào `ParentStoryPackageReader`:

```csharp
public sealed record PackageAccess(
    ParentStoryPackage? Package, StoryVersion? Version, IReadOnlyList<MediaAsset> Media, Exception? Failure)
{
    public bool Allowed => Failure is null;
}

/// <summary>Cùng điều kiện với AuthorizeAsync cho nhiều xác nhận. Khóa là id xác nhận; mỗi xác nhận đều có kết quả.</summary>
public Task<IReadOnlyDictionary<int, PackageAccess>> AuthorizeManyAsync(
    int childId, IReadOnlyCollection<int> grantIds, CancellationToken ct)
```

- Tự nạp lại xác nhận từ DB theo id, không tin đối tượng do nơi gọi truyền vào.
- Mỗi bảng được đọc tối đa một lần cho cả danh sách. Dữ liệu của bé và phụ huynh được nạp một lần cho mỗi `CreatedByUserId` khác nhau; bình thường chỉ có một.
- Mục kiểm duyệt `Blocked` được nạp bằng một truy vấn cho mọi truyện, cùng điều kiện với `GrayZoneGate.HasModeratorBlockAsync`. Đặt hàm nhiều truyện trong `GrayZoneGate`, cạnh hàm cũ. `HardBlock` vẫn được xét.
- Lỗi của một gói chỉ ảnh hưởng gói đó. `AppException` và `JsonException` khi xét một gói được ghi vào `Failure`. Lỗi DB và `OperationCanceledException` vẫn ném ra ngoài.
- Thiếu dữ liệu, thiếu kết quả hoặc không chắc chắn đều là **không được phép**.
- Danh sách rỗng: trả kết quả rỗng, không truy vấn.

### R3. Thư viện gia đình

`ChildLibraryAsync`:

1. Nạp các xác nhận còn hiệu lực của bé như hiện nay.
2. Gọi `AuthorizeManyAsync` một lần cho mọi xác nhận có gói.
3. Duyệt theo id giảm dần. Mỗi truyện lấy xác nhận **mới nhất còn hợp lệ**: xác nhận mới bị loại thì xét tiếp xác nhận cũ hơn, như hiện nay.
4. Xác nhận có gói: dùng kết quả ở bước 2, `Title` lấy từ phiên bản của gói. Không nạp cảnh vì danh sách không dùng.
5. Xác nhận kiểu cũ: gọi `ReadChildPackageAsync(..., includeMedia: false)` như hiện nay.
6. Truyện bị loại được ghi log cảnh báo cùng nội dung hiện nay.

`ReadChildPackageAsync` khi bé mở một truyện không đổi.

**Khác biệt nhỏ:** hiện nay một gói có JSON hỏng làm cả thư viện báo lỗi. Sau thay đổi chỉ truyện đó bị ẩn.

### R4. Sổ từ vựng

Trong `BuildAsync`:

- Lấy các gói của những từ thuộc gói gia đình, rồi nạp xác nhận còn hiệu lực của đúng bé cho các gói đó bằng một truy vấn.
- Gọi `AuthorizeManyAsync` một lần. Mỗi gói dùng xác nhận có id lớn nhất.
- Từ được hiện khi gói hợp lệ **và** manifest có từ đó. Audio lấy từ `Media` của kết quả, đúng từ và đúng loại `VocabularyAudio`, qua `ProxyAsset`. Nhiều file khớp thì lấy id nhỏ nhất để kết quả ổn định.
- Từ không hợp lệ bị ẩn, như hiện nay. Từ của truyện thường không đổi.
- Hiện mọi nơi gọi `BuildAsync` chỉ truyền mục của một bé. Xác nhận phải được lọc theo đúng `ChildProfileId` đó; không dùng quyền của bé này cho bé khác.

`PackageWordAccessAsync` vẫn dùng cho các luồng xem một từ. Hàm này gọi lại cùng logic để không có hai bản quy tắc.

### R5. Tín hiệu đọc ở backend

`GetSignalAsync` với phiên đọc từ gói:

| Kiểm tra | Mỗi 8 giây |
|---|---|
| Phiên đúng bé, chưa bị phụ huynh ngắt | Giữ |
| Xác nhận chưa thu hồi, gói `Confirmed`, đúng truyện và phiên bản | Giữ |
| Phụ huynh, hồ sơ bé, đồng thuận, chính sách an toàn, nội dung truyện không đổi | Giữ |
| Truyện không bị kiểm duyệt chặn | Giữ |
| Mọi media của gói còn `Ready` và `Passed` | Giữ, một truy vấn |
| Giờ đọc | Giữ |
| Đếm từ vựng, quiz, bài nghe; bài nghe đủ audio | **Bỏ khỏi tín hiệu** |

Nhóm bị bỏ chỉ cho biết gói có đủ phần học hay không, không quyết định bé có được phép đọc. Nhóm này vẫn được kiểm tra khi mở truyện, lấy nội dung và làm hoạt động, vì các luồng đó vẫn gọi `ForSessionAsync` đầy đủ.

Thêm một đường kiểm tra riêng cho tín hiệu, dùng lại các hàm ở R1. `RequireSessionAsync` và mọi luồng khác giữ kiểm tra đầy đủ. Các điều kiện khớp phiên trong `ForSessionAsync` (id gói, phiên bản, truyện) cũng áp dụng cho đường mới.

### R6. Tín hiệu đọc khi tab bị ẩn

Trong `useChildReader`:

- Mỗi nhịp 8 giây, nếu tab bị ẩn **và** không có giọng đọc đang phát (`isNarrating()`), bỏ qua nhịp đó.
- Đang ẩn mà vẫn phát giọng đọc thì vẫn hỏi, để thu hồi quyền hoặc hết giờ vẫn dừng được tiếng.
- `isNarrating()` nhận ra giọng đọc chính của truyện (`KidNarrator` dùng thẻ `<audio>` trong trang) và giọng của trình duyệt. Nó không nhận ra các đoạn tiếng ngắn phát bằng `new Audio()` trong quiz, bài nghe và lúc hỏi chuyện Tale. Chấp nhận được: mỗi chuỗi tiếng tự kết thúc, và mọi lần gửi câu trả lời hay câu hỏi tiếp theo đều được backend kiểm tra quyền đầy đủ.
- Tab hiện lại thì hỏi ngay, không chờ nhịp kế tiếp. Không tạo hai request cùng lúc.
- Lần hỏi đầu khi mở phiên vẫn chạy ngay.
- Tín hiệu SignalR khi phụ huynh cất truyện vào thùng rác không đổi.

**Thay đổi hành vi (đã duyệt):** hiện nay thời gian tab ẩn trong lúc mở truyện vẫn được tính vào thời gian dùng màn hình và thời gian đọc liên tục, vì tín hiệu vẫn chạy. Sau thay đổi, thời gian ẩn mà không nghe truyện không được tính. Cách này khớp với `useChildStatus`, vốn đã ngừng hỏi khi tab ẩn. Rời truyện từ 2 phút trở lên, hoặc bằng thời gian nghỉ phụ huynh đặt nếu dài hơn, được tính là đã nghỉ mắt theo quy tắc sẵn có. Giờ ngủ, khung giờ và giới hạn phút vẫn được kiểm tra ngay khi bé quay lại.

### R7. Không tải sổ từ vựng hai lần

`ChildReadingLibrary` chỉ tải sổ khi bé đang mở khu "Sổ tay". `KidLobbySide` vẫn tải cho ô từ vựng ở sảnh. Khi `revision` đổi mà khu Sổ tay không mở thì không tải; lần mở kế tiếp lấy bản mới. Mở khu Sổ tay sẽ hiện trạng thái đang tải trong giây lát, thay vì có sẵn dữ liệu.

## 5. Kết quả mong đợi

| Nơi | Trước | Sau |
|---|---|---|
| Thư viện, 10 truyện có gói | khoảng 220 | tối đa khoảng 20 |
| Sổ từ vựng, 30 từ thuộc gói | khoảng 660 | tối đa khoảng 25 |
| Số lần tải sổ khi vào sảnh | 2 | 1 |
| Một lần tín hiệu, truyện gia đình có bài nghe | khoảng 23 | khoảng 16 |
| Tín hiệu khi ẩn tab, không phát tiếng | mỗi 8 giây | 0 |

Tiêu chí nghiệm thu là số truy vấn **không đổi** khi tăng số truyện, số từ hoặc số gói. Các con số "khoảng" chỉ để tham khảo.

## 6. File cần sửa

Backend, tính từ `src/Core/StoryPlatform.Application/Features/`:

| File | Thay đổi |
|---|---|
| `ParentAuthoring/ParentPackageContext.cs` | R1 |
| `ParentAuthoring/ParentStoryPackageReader.cs` | R1, R2, R5 |
| `Moderation/GrayZoneGate.cs` | R2 |
| `ParentAuthoring/ParentAuthoringService.cs` | R3 |
| `ReadingSessions/Services/ChildNotebookService.cs` | R4 |
| `ReadingSessions/Services/ChildReadingService.cs` | R5 |

Frontend, tính từ `src/`:

| File | Thay đổi |
|---|---|
| `app/features/kid/useChildReader.ts` | R6 |
| `app/features/kid/useNotebookEntries.ts` (tạo mới) | R7: hook tải sổ, tách ra để test được |
| `app/features/kid/ChildReadingLibrary.tsx` | R7: dùng hook trên |

Test: `ParentStoryPackageTests.Boundary.cs`, `ChildNotebookServiceTests.cs` (nếu cần) ở backend; `childReaderConnection.test.tsx` và file mới `useNotebookEntries.test.tsx` ở frontend. Không đổi giá trị mong đợi của test cũ. Test cũ hỏng vì lý do khác thì dừng và báo.

Hai repo độc lập: API không đổi nên deploy theo thứ tự nào cũng được.

## 7. Trường hợp biên

| Trường hợp | Kết quả |
|---|---|
| Một trong nhiều gói bị thu hồi, bị chặn, đổi ngữ cảnh hoặc hỏng media | Chỉ truyện hoặc từ của gói đó bị ẩn |
| Xác nhận mới nhất của truyện không hợp lệ, xác nhận cũ hơn hợp lệ | Hiện xác nhận cũ hơn |
| Đổi chính sách an toàn của bé | Mọi gói có `ContextFingerprint` cũ bị ẩn, như hiện nay |
| Bé có cả xác nhận kiểu cũ và có gói | Cả hai loại cùng hiện, đúng thứ tự |
| Từ thuộc gói nhưng không còn trong manifest | Ẩn |
| Từ thuộc gói không có audio | Hiện, `AudioUrl` là null |
| Media của gói bị đánh hỏng trong lúc bé đọc | Tín hiệu kế tiếp dừng phiên, như hiện nay |
| Từ vựng hoặc quiz của gói bị xóa trong lúc bé đọc | Bé đọc tiếp; lần lấy nội dung hoặc làm hoạt động kế tiếp báo lỗi |
| Thu hồi khi tab ẩn, không phát tiếng | Bé quay lại thì tín hiệu chạy ngay và đóng truyện |
| Thu hồi khi tab ẩn, đang phát tiếng | Dừng ở nhịp kế tiếp mà trình duyệt cho chạy (trình duyệt có thể giãn nhịp của tab ẩn) |

## 8. Test

Viết trước, chạy cho thấy fail, rồi mới sửa code.

**R1, R2**

1. Với danh sách trộn (hợp lệ, đã thu hồi, của bé khác, gói chưa `Confirmed`, đổi nguồn, đổi ngữ cảnh, bị moderator chặn, `HardBlock`, media hỏng, thiếu từ vựng, bài nghe thiếu audio, JSON hỏng), kết quả của `AuthorizeManyAsync` khớp với việc gọi `AuthorizeAsync` từng xác nhận.
2. Với 1 gói và 10 gói, tổng số lần gọi repository bằng nhau.
3. Danh sách rỗng: không truy vấn.
4. `OperationCanceledException` không bị nuốt.

**R3**

5. Thư viện 1 và 10 truyện có gói: số lần gọi repository bằng nhau.
6. Một gói hỏng: các truyện còn lại vẫn hiện.
7. Xác nhận mới không hợp lệ, xác nhận cũ hợp lệ: hiện xác nhận cũ.
8. Trộn xác nhận kiểu cũ và có gói: đủ truyện, đúng thứ tự và tiêu đề.

**R4**

9. Sổ có 1 và 30 từ cùng gói, và các từ thuộc nhiều gói: số lần gọi repository bằng nhau.
10. Gói bị thu hồi: từ của gói đó bị ẩn, từ của gói khác và truyện thường vẫn hiện.
11. Từ không có trong manifest bị ẩn; từ thiếu audio vẫn hiện.
12. Từ thuộc gói của bé khác không hiện.

**R5**

13. Tín hiệu dừng khi: thu hồi, đổi chính sách an toàn, moderator chặn, `HardBlock`, gói không còn `Confirmed`, media hỏng, phụ huynh bị khóa.
14. Tín hiệu không đọc `StoryVocabulary`, `QuizItem`, `ListeningInteraction`, `StoryScene`, `StorySegment`.
15. Gói thiếu từ vựng: tín hiệu cho đọc tiếp, còn `GetContentAsync` vẫn ném `PACKAGE_MANIFEST_INVALID`.

**R6, R7**

16. Tab ẩn, không phát tiếng: không gọi tín hiệu.
17. Tab ẩn, đang phát tiếng: vẫn gọi.
18. Tab hiện lại: gọi ngay một lần; đang có request chạy thì không gọi thêm.
19. Tab hiện lại và tín hiệu trả 403: truyện đóng.
20. Khu Sổ tay chưa mở: không tải sổ. Mở khu Sổ tay thì tải, và báo đang tải ngay từ lần vẽ đầu; xóa từ xong thì tải lại.

## 9. Ràng buộc

- Không sửa file ngoài mục 6 và test liên quan. Không commit, push hay tạo branch khi chưa được yêu cầu.
- Không đọc hoặc in `appsettings.*.json`, `.env`, connection string.
- Truy vấn mới phải dịch được sang SQL Postgres. Nhóm test Postgres cần `STORYPLATFORM_TEST_PG`; không có thì ghi rõ là chưa kiểm chứng.
- Sau khi code, rà `docs/` xem có tài liệu API nào mô tả hành vi tín hiệu khi tab ẩn cần cập nhật.
