# Giảm tải màn chờ tạo gói truyện của phụ huynh

Ngày: 2026-12-23. Trạng thái: đã duyệt (2026-12-23).

Phạm vi: `AI_Storytelling_Backend` (danh sách gói, thêm một trường) và `AI_Storytelling_Frontend` (cách màn gói tự làm mới). Đường dẫn trong spec tính từ gốc của repo được nêu tên.

## 1. Lý do

Khi gói đang kiểm tra hoặc đang tạo, màn gói gia đình (`FamilyPackages.tsx`) chạy hai vòng làm mới cùng lúc:

| Vòng | Nhịp | Số truy vấn DB mỗi lần |
|---|---|---|
| Danh sách gói, `GET /packages` | 3 giây sau khi lượt trước xong | 3 + 7 × số gói, tính cả các bản (revision) cũ |
| Bản xem trước, `GET /packages/{id}/preview` | 5 giây, riêng cho từng gói đang hiện | Ít nhất 27 |

Số truy vấn được đếm từ code, chưa đo trên hệ thống thật. Gói có hội thoại cần thêm truy vấn. Ví dụ truyện có 3 bé, mỗi bé một gói, đang ở bước tranh và giọng đọc: khoảng 480 truy vấn mỗi phút cho danh sách và 970 cho bản xem trước, tổng khoảng 1.450. Worker tạo tranh và giọng đọc chạy cùng tiến trình với API, nên tải này đến đúng lúc server bận nhất.

Các vấn đề cụ thể:

1. Bản xem trước (toàn bộ lời truyện, học liệu, danh sách tranh và giọng đọc) được tải lại dù không có gì đổi.
2. Cả hai vòng vẫn chạy khi tab bị ẩn.
3. Vòng 5 giây dùng `setInterval`, nên server chậm thì các request chồng lên nhau. `docs/PARENT_MULTI_CHILD_PACKAGES_API_GUIDE.md` mục 10 đã yêu cầu không làm vậy.
4. `ParentStoryPackageService.ListAsync` gọi `GetAsync` cho từng gói, mỗi lần đọc lại truyện, tài khoản và gói.
5. **Lỗi có sẵn:** nếu một lần tải danh sách thất bại, state không đổi nên vòng 3 giây dừng hẳn. Màn hình đứng ở "Đang tạo học liệu" và khóa các nút cho đến khi phụ huynh bấm "Tải lại".

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Chỉ còn một vòng làm mới cho cả màn: danh sách gói.
- Bản xem trước chỉ tải lại khi nội dung của gói đó đã đổi, và không quá một lần mỗi 5 giây.
- Tab ẩn thì không gửi request định kỳ; quay lại tab thì cập nhật ngay.
- Số truy vấn của `GET /packages` không tăng theo số gói.
- Lỗi mạng tạm thời không làm vòng làm mới dừng hẳn.

**Không làm**
- Không dùng SignalR cho tiến độ gói. Cách này cần sự kiện mới ở worker và vẫn phải có vòng dự phòng.
- Không giảm truy vấn bên trong `PreviewAsync`. Số lần gọi giảm là đủ cho lần này.
- Không cache ở server.
- Không đổi database, index, worker, hay quy tắc kiểm tra, chốt và giao gói.
- Không sửa lần gọi danh sách khi mở `ParentAuthoringWorkspace`, và không sửa `CoverFrame`.

**Phản mục tiêu**
- Tranh hoặc giọng đọc xong mà màn hình không hiện cho đến khi cả gói xong.
- Màn hình báo xong hoặc mở khóa nút trong khi gói vẫn đang tạo.
- Bản xem trước được tải nhiều hơn hiện nay trong trường hợp xấu nhất.

## 3. Phương án

| Phương án | Đánh giá |
|---|---|
| **A. Danh sách gói mang dấu thay đổi, giao diện tải bản xem trước khi dấu đổi (chọn)** | Thêm một trường, dùng lại vòng danh sách đang có |
| B. Chỉ sửa giao diện, dựa vào `packageToken` | Không đủ: token không đổi khi từng tranh hoặc giọng đọc xong, nên mất hiệu ứng tranh hiện dần |
| C. SignalR | Phạm vi lớn hơn nhiều, xem mục "Không làm" |

## 4. Backend

### 4.1. Trường mới `mediaRevision`

Thêm vào `ParentPackageDto`: `public string MediaRevision { get; init; } = "";`

- Là chuỗi ngắn, đổi khi danh sách hoặc trạng thái tranh và âm thanh của gói đổi. Client chỉ so sánh bằng nhau, không suy ra ý nghĩa.
- Tính từ các `MediaAsset` có `ParentStoryPackageId` là gói đó, `IsCurrent` và chưa xóa. Sắp theo `Id`; mỗi asset đóng góp `Id`, `Status` và cờ "dùng được". Kết quả là 16 ký tự hex đầu của SHA-256.
- Cờ "dùng được" theo đúng điều kiện của `DetailedPreviewAsync`: `Status == Ready`, `ValidationStatus == Passed` và `Url` có giá trị. Hai nơi phải dùng chung một định nghĩa.
- Gói chưa có asset nào: chuỗi rỗng.
- Không đưa `Url`, `UpdatedAt` hay số lần thử vào dấu. Các giá trị này không làm đổi bản xem trước, hoặc là dữ liệu nội bộ.

Khi gói hoàn tất, bản xem trước chuyển sang danh sách asset trong manifest. Lúc đó `packageToken` cũng đổi, nên không cần đưa manifest vào dấu.

`GET /packages`, `GET /packages/{id}` và `package` trong bản xem trước đều trả giá trị thật. Các lệnh POST trả DTO gọn, `mediaRevision` rỗng, giống `componentStatus` hiện nay.

### 4.2. Gộp truy vấn của danh sách

Tách phần dựng DTO trong `GetAsync` thành một hàm nhận nhiều gói. `ListAsync` và `GetAsync` cùng dùng hàm này.

| Dữ liệu | Số truy vấn cho cả danh sách |
|---|---|
| Truyện và tài khoản (`Owner`) | 2 |
| Các gói | 1 |
| Job: chỉ lấy mã gói, `Operation`, `Status` | 1 |
| Số từ vựng, câu đố, tương tác, nhóm theo gói | 3 |
| Asset: chỉ lấy các cột cần cho `mediaRevision` | 1 |
| **Tổng khi không có hội thoại** | **8** |

- Hội thoại: gọi `ApprovedStorytellingRevisionAsync` một lần cho mỗi `StoryVersionId` khác nhau trong các gói có chọn hội thoại, và chỉ cho các gói đó.
- Không có gói nào thì trả mảng rỗng ngay, không chạy các truy vấn sau.
- Dùng `Query()` với `Select` cho job, số đếm và asset để không kéo các cột JSON lớn (`GenerationMetadataJson`, `WordTimings`, `ValidationResultJson`). `Query()` chạy đồng bộ; code hiện có đã dùng cách này và Application không tham chiếu EF Core. Không thêm hàm vào `IGenericRepository`.

**Giữ nguyên:** thứ tự `Id` giảm dần, cách tính `componentStatus`, trả cả bản cũ, kiểm tra chủ truyện, và lỗi 404 khi danh sách có gói không do người gọi tạo.

## 5. Frontend

### 5.1. Vòng danh sách

Chuyển phần tải danh sách từ `FamilyPackages` sang hook `usePackageList`.

1. Chỉ lặp khi `runningBannerText` cho thấy còn gói đang chạy, như hiện nay.
2. Lượt sau bắt đầu 3 giây sau khi lượt trước xong. Mỗi lúc chỉ có một request định kỳ.
3. Tab ẩn: không đặt lượt mới. Request đang chạy được để chạy xong.
4. Tab hiện lại: nếu còn gói đang chạy thì tải ngay, rồi tiếp tục nhịp 3 giây.
5. Lỗi mạng hoặc 5xx: giữ danh sách cũ và thử lại sau 3, 6, 12, 24 rồi tối đa 30 giây. Thành công thì về 3 giây. Trong lúc lỗi hiện dòng "Chưa cập nhật được tiến độ. Đang thử lại…", không bật toast ở mỗi lượt.
6. Lỗi 401, 403, 404: dừng vòng và báo lỗi một lần. "Tải lại" vẫn dùng được và khởi động lại vòng nếu thành công.
7. Tải do người dùng hoặc sau một lệnh vẫn chạy ngay, lỗi vẫn báo bằng toast. Nếu hai lượt tải chạy cùng lúc, chỉ kết quả của lượt bắt đầu sau cùng được dùng.
8. Rời màn hoặc đổi truyện: hủy hẹn giờ và bỏ kết quả đến muộn.

### 5.2. Bản xem trước

Thay `useLivePreview` và phần tự tải của `PreviewDialog` bằng hook chung `usePackagePreview(storyId, pkg)`. Hook không có vòng lặp định kỳ riêng; nó dựa vào `pkg` mới từ danh sách.

**Khóa nội dung** của gói gồm: `packageId`, `packageToken`, `status`, `componentStatus`, `vocabularyCount`, `quizCount`, `listeningCount` và `mediaRevision`. Các số đếm là cần thiết vì worker lưu từng phần học liệu mà không đổi `packageToken`.

1. Mở lần đầu: tải ngay.
2. Khóa đổi: tải lại. Nếu lần tải trước bắt đầu chưa đủ 5 giây thì hẹn đến đủ 5 giây rồi tải một lần với khóa mới nhất.
3. Khóa không đổi: không tải.
4. Tải lỗi: giữ dữ liệu đang có và tự thử lại sau 5 giây, tối đa 3 lần liên tiếp, kể cả khi vòng danh sách đã dừng. Tab ẩn thì chờ đến khi tab hiện lại. Hết 3 lần thì chỉ thử lại khi khóa đổi, khi danh sách được tải lại hoặc khi người dùng bấm nút.
5. Mỗi lúc chỉ có một request. Khóa đổi trong lúc đang tải thì tải thêm một lần sau khi xong, theo giới hạn 5 giây.
6. Nút "Làm mới" và "Thử tải lại" trong hộp thoại bỏ qua giới hạn 5 giây.
7. Đóng thẻ hoặc hộp thoại: hủy hẹn giờ và bỏ kết quả đến muộn.

`PreviewDialog` phải nhận gói mới nhất từ danh sách. `FamilyPackages` lưu `packageId` đang xem thay vì lưu bản chụp của gói lúc bấm. Nếu gói không còn trong danh sách thì đóng hộp thoại.

### 5.3. Điều phụ huynh nhìn thấy

- Tranh và giọng đọc vẫn hiện dần, chậm nhất khoảng 8 giây sau khi xong (3 giây chờ danh sách và tối đa 5 giây giới hạn), chưa kể thời gian mạng. Hiện nay là khoảng 5 giây.
- Tab ẩn thì thanh tiến độ đứng yên và cập nhật ngay khi quay lại. Việc tạo gói ở server không bị ảnh hưởng.
- Mất mạng tạm thời thì màn hình tự hồi phục.

## 6. Kết quả dự kiến

Với ví dụ 3 bé ở mục 1, đếm từ code:

| | Trước | Sau |
|---|---|---|
| Danh sách, mỗi phút | khoảng 480 | khoảng 160 |
| Bản xem trước khi không có gì đổi | khoảng 970 | 0 |
| Bản xem trước khi thay đổi liên tục | khoảng 970 | không quá khoảng 970 |
| Tab ẩn | như khi đang mở | 0 |

Mức giảm thật phụ thuộc tốc độ tạo tranh và giọng đọc. Spec không cam kết thời gian phản hồi.

## 7. File cần sửa

**Backend**
- `src/Core/StoryPlatform.Application/Features/ParentAuthoring/ParentStoryPackageDtos.cs`: thêm `MediaRevision`.
- `.../ParentAuthoring/ParentStoryPackageService.cs`: hàm dựng DTO theo lô, `ListAsync`, `GetAsync`, tính `mediaRevision`.
- `.../ParentAuthoring/ParentStoryPackageService.Delivery.cs`: dùng chung điều kiện "dùng được".
- `tests/StoryPlatform.UnitTests/ParentStoryPackageTests.Media.cs`: test mới.
- `docs/PARENT_MULTI_CHILD_PACKAGES_API_GUIDE.md`.

**Frontend** (`src/`)
- Tạo `app/features/authoring/useFamilyPackages.ts`: `usePackageList`, `usePackagePreview` và hàm tạo khóa nội dung. Cần file mới vì `FamilyPackages.tsx` đã vượt xa giới hạn khoảng 250 dòng của repo và quy ước đặt polling trong hook.
- `app/features/authoring/FamilyPackages.tsx`: dùng hai hook, bỏ hai `setInterval` và vòng `setTimeout`.
- `app/services/parentPackageService.ts`: thêm `mediaRevision?: string` vào `ParentPackage`.
- Tạo `tests/unit/features/authoring/useFamilyPackages.test.tsx`.
- `docs/core-api-coverage.json`: tạo lại bằng `node scripts/audit-core-api.mjs` (chạy trong `src/`), không sửa tay.

## 8. Trường hợp biên

| Tình huống | Kết quả |
|---|---|
| Gói xong trong lúc tab ẩn | Quay lại tab: danh sách tải ngay, bản xem trước tải theo khóa mới, vòng dừng |
| Gói xong đúng lúc bản xem trước đang tải | Tải thêm một lần để lấy trạng thái cuối, kể cả khi vòng danh sách đã dừng |
| Một tranh lỗi rồi được thử lại | `Status` đổi nên `mediaRevision` đổi, giao diện cập nhật |
| Chỉ gia hạn lease hoặc tăng số lần thử | Khóa không đổi, không tải |
| Chuyển từ bước 3 sang bước 4 | Component mới mở nên tải một lần |
| Tạo bản gói mới trong khi xem bản cũ | Hộp thoại vẫn hiện đúng bản đã mở |
| Frontend mới chạy với Backend cũ | `mediaRevision` không có; tranh chỉ cập nhật khi phần khác của khóa đổi. Vì vậy phải deploy Backend trước |
| Frontend cũ chạy với Backend mới | Trường thừa bị bỏ qua, hoạt động như hiện nay |

## 9. Test

**Backend (unit)**
1. `ListAsync` với 1 gói và 5 gói dùng cùng số lần gọi repository.
2. `ListAsync` và `GetAsync` trả cùng dữ liệu cho từng gói: trạng thái từng phần, số đếm, `mediaRevision`; thứ tự `Id` giảm dần.
3. Job, học liệu và asset của gói này không lẫn sang gói khác.
4. `mediaRevision` đổi khi thêm asset, khi `Status` đổi, và khi asset trở nên dùng được.
5. `mediaRevision` không đổi khi chỉ đổi `AttemptCount` hoặc `UpdatedAt`, và khi thứ tự đọc khác nhau. Gói không có asset trả chuỗi rỗng.
6. Asset đã xóa hoặc không còn `IsCurrent` không được tính.
7. Hai gói cùng phiên bản có hội thoại chỉ tra bản hội thoại một lần. Không gói nào chọn hội thoại thì không tra.
8. Người không phải chủ truyện vẫn bị từ chối như trước.

**Frontend (Vitest, đồng hồ giả)**
1. Danh sách trả về nhiều lần với khóa không đổi: bản xem trước chỉ tải một lần.
2. `mediaRevision` đổi: tải lại. Đổi ba lần trong 5 giây: chỉ thêm một lần tải, dùng dữ liệu mới nhất.
3. Số từ vựng đổi mà `packageToken` không đổi: tải lại.
4. Khóa đổi trong lúc đang tải: không có hai request cùng lúc, và có một lần tải sau đó.
5. Bản xem trước lỗi khi gói đã xong và vòng danh sách đã dừng: giữ dữ liệu cũ, thử lại sau 5 giây, dừng sau 3 lần liên tiếp.
6. Tab ẩn: không có request danh sách mới. Hiện lại: tải ngay một lần.
7. Danh sách lỗi 503 rồi thành công: vòng tiếp tục theo nhịp 3, 6 giây và danh sách cũ được giữ.
8. Danh sách lỗi 403: vòng dừng. Tải lại thành công thì vòng chạy tiếp.
9. Kết quả của lượt tải cũ đến sau không ghi đè kết quả mới.
10. Không còn gói đang chạy hoặc rời màn: không còn request định kỳ.

**Kiểm tra tay:** mở truyện có hai bé, tạo tranh, xem tab Network để thấy tranh hiện dần, mỗi lúc một request danh sách, và không có request khi chuyển tab.

**Lệnh**
- Backend: `dotnet build StoryPlatform.sln`, rồi `dotnet test tests/StoryPlatform.UnitTests`. Chạy thêm test Postgres nếu máy có `STORYPLATFORM_TEST_PG`; các truy vấn nhóm mới chưa được coi là kiểm chứng trên Postgres khi thiếu biến này.
- Frontend, trong `src/`: `npm test`, `npm run lint`, `npm run build`.

## 10. Tài liệu cần cập nhật

`docs/PARENT_MULTI_CHILD_PACKAGES_API_GUIDE.md` của Backend: thêm `mediaRevision` vào phần theo dõi gói và mục 10.2, và nêu khi nào client nên tải lại bản xem trước.

## 11. Ràng buộc

- Không nới quyền: danh sách và bản xem trước vẫn chỉ dành cho phụ huynh sở hữu truyện. `mediaRevision` không chứa đường dẫn hay dữ liệu của bé.
- Trước khi gửi lệnh trên một gói, giao diện vẫn đọc gói mới nhất bằng `GET /packages/{id}` như hiện nay.
- Mỗi repo có branch và PR riêng. Backend phải merge và deploy trước Frontend.
- Không sửa kỳ vọng của test cũ để cho pass.
