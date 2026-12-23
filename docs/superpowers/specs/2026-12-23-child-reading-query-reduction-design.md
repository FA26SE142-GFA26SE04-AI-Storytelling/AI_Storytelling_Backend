# Giảm truy vấn DB ở luồng đọc và danh sách truyện của bé

Trạng thái: đã duyệt ngày 23/12/2026.

## 1. Lý do

Core API production chạy 0,25 vCPU, 1 GB RAM, dùng chung với các worker. Luồng của bé gọi DB nhiều hơn cần thiết. Số liệu dưới đây đếm từ code, chưa đo trên hệ thống thật. N là số media trong gói truyện gia đình.

| Nơi | Hiện tại |
|---|---|
| `ParentStoryPackageReader.ValidateManifestAsync` | 1 truy vấn cho **mỗi** media trong gói (N truy vấn) |
| `GET child/manual-stories/{confirmationId}/assets/{assetId}` | Kiểm tra cả gói 2 lần: hơn 2N truy vấn cho một file. Tải hết gói thì tăng theo N² |
| `GET sessions/{sessionId}/signal` (frontend gọi mỗi 8 giây) | Kiểm tra cả gói: hơn N truy vấn mỗi lần |
| `ChildReadingService.GetContentAsync` | Kiểm tra cả gói 2 lần liên tiếp |
| `ChildStoryBrowseService.SearchAsync` | Mỗi truyện đọc lại chính sách an toàn, luật và chủ đề: khoảng 3 truy vấn mỗi truyện, khoảng 60 cho trang 20 truyện |

Ví dụ gói 40 media: tải một file cần hơn 80 truy vấn, tải đủ 40 file cần hơn 3.200.

## 2. Phạm vi

**Mục tiêu**

- Số truy vấn kiểm tra gói không còn tăng theo số media.
- Tải một file chỉ kiểm tra quyền và chính file đó, vẫn kiểm tra lại sau khi đọc file.
- Số truy vấn xét điều kiện truyện trong danh sách không còn tăng theo số truyện.

**Không làm**

- Không đổi route, DTO, schema, index, mã lỗi hay frontend.
- Không đổi chu kỳ 8 giây của tín hiệu phiên.
- Không gộp truy vấn giữa các gói trong `ParentAuthoringService.ChildLibraryAsync`. Hàm này vẫn có lợi từ R1.
- Không sửa `ParentPackageAssetsController` (phía phụ huynh, đi qua `PreviewAsync`) và các vòng lặp xét điều kiện trong lộ trình.
- Không đổi cấu hình server.

**Phản mục tiêu**

- Không cache kết quả kiểm tra quyền, chính sách an toàn hay trạng thái gói. Thu hồi quyền phải có hiệu lực ngay ở request kế tiếp.
- Không nới bất kỳ điều kiện an toàn nào để giảm truy vấn.

## 3. Phương án

| Phương án | Đánh giá |
|---|---|
| A. Cache kết quả kiểm tra gói vài giây | Loại: bé có thể còn đọc được sau khi phụ huynh thu hồi |
| B. Chỉ gộp vòng lặp media thành một truy vấn | Chưa đủ: mỗi file vẫn nạp toàn bộ media và dữ liệu bài nghe của gói 2 lần |
| **C. Gộp truy vấn, thêm đường kiểm tra riêng cho một file và hàm xét nhiều truyện** | **Chọn** |

## 4. Quy tắc

### R1. Gộp truy vấn media khi kiểm tra cả gói

Trong `ValidateManifestAsync`:

- Nạp mọi media của manifest bằng **một** `FindAsync` với điều kiện `ids.Contains(x.Id) && !x.IsDeleted`. `ids` là `List<int>`, không phải mảng, vì EF Core trên .NET 10 không dịch được `int[].Contains`. Manifest không có media thì không truy vấn.
- Duyệt `manifest.MediaAssetIds` theo đúng thứ tự cũ và giữ nguyên điều kiện cùng mã lỗi. Thiếu dòng nghĩa là `PACKAGE_MEDIA_UNAVAILABLE`. Id lặp trong manifest vẫn hợp lệ như hiện nay.
- Phần kiểm tra bài nghe dùng lại danh sách media vừa nạp, không truy vấn lần hai. Giữ thứ tự dòng mà truy vấn trả về.
- Ba truy vấn đếm từ vựng, quiz, bài nghe và các kiểm tra còn lại giữ nguyên.

Điều kiện của từng media tách thành một hàm dùng chung cho R1 và R2, để hai đường không lệch nhau.

### R2. Kiểm tra quyền cho một file

Thêm vào `ParentStoryPackageReader`:

```csharp
public Task<MediaAsset> AuthorizeAssetAsync(int childId, int grantId, int assetId, CancellationToken ct)
```

Thứ tự kiểm tra:

1. Xác nhận gia đình và gói: đúng các điều kiện đang có trong `AuthorizeAsync` (chưa thu hồi, đúng bé, gói `Confirmed`, khớp truyện, phiên bản, người cấp và `ContextFingerprint`).
2. `ParentPackageContext.ValidateAsync`: nguồn truyện, chủ hồ sơ, hồ sơ bé và chính sách an toàn không đổi.
3. `GrayZoneGate.EnsureCanContinueAsync`.
4. `assetId` có trong `manifest.MediaAssetIds`, không thì `NotFoundException("MediaAsset", assetId)`.
5. Đọc file đó bằng `FirstOrDefaultAsync` (không tracking), áp dụng hàm điều kiện chung ở R1.

Bước 1 đến 3 tách thành hàm private mà cả `AuthorizeAsync` và `AuthorizeAssetAsync` cùng gọi. `AuthorizeAsync` gọi thêm `ValidateManifestAsync` như cũ. Manifest thiếu hoặc không đọc được trả `PACKAGE_MANIFEST_INVALID`.

`ChildPackageAssetsController.Get`:

1. Gọi `AuthorizeAssetAsync`, lấy media.
2. `storage.ReadAsync(asset.Url!)`.
3. Gọi lại `AuthorizeAssetAsync` rồi mới trả file. Không được bỏ lần gọi này.

Giữ `NoStore` và `enableRangeProcessing`. Bỏ `IUnitOfWork` khỏi constructor vì không còn dùng.

**Thay đổi hành vi (đã duyệt):** hiện nay nếu một media khác trong gói bị hỏng, mọi file của gói đều bị chặn. Sau thay đổi, file còn hợp lệ vẫn tải được. Mở truyện, lấy nội dung và tín hiệu 8 giây vẫn kiểm tra cả gói, nên bé vẫn không mở được gói hỏng. Các kiểm tra ở bước 1 đến 3 vẫn chạy cho từng file.

### R3. Không kiểm tra gói hai lần khi lấy nội dung

- Tách phần thân của `RequireSessionAsync` thành hàm private trả `(ReadingSession Session, ParentStoryPackage? Package)`. `RequireSessionAsync` gọi hàm này và trả `Session`; các nơi gọi khác không đổi.
- `GetContentAsync` dùng `Package` từ hàm mới, bỏ lần gọi `ForSessionAsync` thứ hai.
- `GetSignalAsync` không đổi logic, chỉ hưởng lợi từ R1.

### R4. Xét điều kiện nhiều truyện một lần

Thêm vào `IChildRoadmapEligibility`:

```csharp
/// <summary>Id các truyện hợp lệ với bé. Truyện không có trong kết quả là không hợp lệ.</summary>
Task<IReadOnlySet<int>> FindEligibleIdsAsync(
    ChildProfile child, IReadOnlyCollection<Story> stories, CancellationToken cancellationToken = default);
```

Trả danh sách **hợp lệ** chứ không trả danh sách bị loại, để thiếu dữ liệu thì truyện bị ẩn chứ không lọt tới bé.

`ChildRoadmapEligibility` thực hiện:

- Danh sách rỗng: trả tập rỗng, không truy vấn.
- Đọc `SafetyPolicy` và `SafetyPolicyCategory` của bé tối đa một lần.
- Đọc `StoryCategory` của mọi truyện bằng một truy vấn. Bé không có chính sách thì không đọc luật và chủ đề, như hiện nay.
- Chỉ khi có truyện khác tuổi mới đọc các lựa chọn của phụ huynh, bằng một truy vấn, cùng điều kiện với `ParentStorySelection.ExistsAsync`. Đặt hàm nhiều truyện cạnh hàm cũ và dùng chung biểu thức trạng thái nếu EF dịch được.
- Quy tắc từng truyện (đã xóa, truyện từ trình soạn của gia đình, đọc được lúc này, tuổi, chủ đề, độ dài) nằm trong một hàm thuần dùng chung với `EvaluateCoreAsync`. Không chép quy tắc thành hai bản.

`ChildStoryBrowseService.SearchAsync` gọi `FindEligibleIdsAsync` một lần cho `rows`, rồi bỏ qua truyện không có trong tập. Thứ tự, `TotalCount`, phân trang và các trường DTO giữ nguyên. `EvaluateAsync` và `EvaluateForParentSelectionAsync` giữ nguyên chữ ký và kết quả.

## 5. Kết quả mong đợi

Chỉ tính phần kiểm tra gói và xét điều kiện, không tính xác thực token và các phần khác của request.

| Nơi | Trước | Sau |
|---|---|---|
| Kiểm tra media của một gói | N, thêm 1 nếu có bài nghe | 1 |
| Tải một file | Hơn 2N | Cố định, khoảng 26 |
| Một lần signal | Hơn N | Cố định, khoảng 16 đến 20 |
| Xét điều kiện trang 20 truyện | Khoảng 60 | Tối đa 4 |

Tiêu chí nghiệm thu là số truy vấn **không đổi** khi tăng số media hoặc số truyện. Các con số "khoảng" chỉ để tham khảo.

## 6. File cần sửa

Đường dẫn tính từ `src/Core/`.

| File | Thay đổi |
|---|---|
| `StoryPlatform.Application/Features/ParentAuthoring/ParentStoryPackageReader.cs` | R1, R2 |
| `StoryPlatform.Api/Controllers/ChildPackageAssetsController.cs` | R2 |
| `StoryPlatform.Application/Features/ReadingSessions/Services/ChildReadingService.cs` | R3 |
| `StoryPlatform.Application/Features/ChildRoadmaps/Interfaces/IChildRoadmapEligibility.cs` | R4 |
| `StoryPlatform.Application/Features/ChildRoadmaps/Services/ChildRoadmapEligibility.cs` | R4 |
| `StoryPlatform.Application/Features/ChildRoadmaps/Services/ParentStorySelection.cs` | R4 |
| `StoryPlatform.Application/Features/ReadingSessions/Services/ChildStoryBrowseService.cs` | R4 |

Test, tính từ `tests/`:

| File | Thay đổi |
|---|---|
| `StoryPlatform.UnitTests/ParentStoryPackageTests.Boundary.cs` | Test R1, R2, R3. Fixture ở đây đã có sẵn gói gia đình thật |
| `StoryPlatform.UnitTests/Features/ChildRoadmaps/ChildRoadmapEligibilityTests.cs` | Test R4 |
| `StoryPlatform.UnitTests/Features/ReadingSessions/ChildStoryBrowseServiceTests.cs` | Test R4; thêm setup cho hàm mới |
| `StoryPlatform.IntegrationTests/Postgres/PlanBenefitsPostgresTests.cs` | `AllowAll` cài thêm hàm mới, trả mọi id |

Trong test cũ, chỉ được đổi phần setup của mock hoặc lớp giả để có hàm mới. Mock của `ChildStoryBrowseServiceTests` nên dựng `FindEligibleIdsAsync` từ `EvaluateAsync` đã setup, để các test cũ giữ nguyên ý nghĩa. Không đổi giá trị mong đợi. Test cũ hỏng vì lý do khác thì dừng và báo.

## 7. Trường hợp biên

| Trường hợp | Kết quả |
|---|---|
| Phụ huynh thu hồi trong lúc đang đọc file từ storage | Lần kiểm tra thứ hai ném `NotFoundException`, không trả file |
| Chính sách an toàn đổi hoặc truyện bị chặn trong lúc đọc file | Lần kiểm tra thứ hai ném lỗi như hiện nay, không trả file |
| File của gói khác hoặc không có trong manifest | 404, không đọc storage |
| File chưa `Ready`, chưa `Passed`, đã xóa hoặc thiếu URL | `PACKAGE_MEDIA_UNAVAILABLE`, không đọc storage |
| File thuộc gói khác và không phải tranh hay giọng đọc | `PACKAGE_MANIFEST_INVALID` |
| Manifest có id lặp hoặc không có media | Giữ kết quả hiện nay |
| Truyện khác tuổi nhưng phụ huynh đã chọn | Hợp lệ, vẫn xét chủ đề và độ dài |
| Lựa chọn của phụ huynh đã bị gỡ | Không hợp lệ |
| Bé không có chính sách an toàn | Bỏ qua chủ đề và độ dài, như hiện nay |

## 8. Test

Viết trước, chạy cho thấy fail, rồi mới sửa code.

**R1**

1. Với gói nhiều media, `ValidateManifestAsync` gọi `FindAsync` của `MediaAsset` đúng một lần và không gọi `FirstOrDefaultAsync`, kể cả khi có bài nghe.
2. Theory cho media thiếu, đã xóa, chưa `Ready`, chưa `Passed`, thiếu URL: `PACKAGE_MEDIA_UNAVAILABLE`.
3. Media thuộc gói khác, không phải tranh hay giọng đọc: `PACKAGE_MANIFEST_INVALID`.
4. Id lặp trong manifest vẫn hợp lệ.

**R2**

5. File hợp lệ: trả đúng nội dung và MIME.
6. Tải file không nạp media khác của gói.
7. Media khác trong gói hỏng: file này vẫn tải được, còn `AuthorizeAsync` vẫn ném lỗi.
8. File ngoài manifest, xác nhận của bé khác, xác nhận đã thu hồi: `NotFoundException`, storage không được gọi.
9. Thu hồi xác nhận bên trong `storage.ReadAsync`: action ném `NotFoundException`.
10. Đổi chính sách an toàn của bé bên trong `storage.ReadAsync`: action ném lỗi, không trả file.
11. Truyện bị kiểm duyệt viên chặn: ném `SAFETY_MODERATION_REQUIRED`.

**R3**

12. `GetContentAsync` với gói gia đình đọc `ParentStoryPackage` đúng một lần và trả nội dung như trước.
13. Xác nhận bị thu hồi thì `GetContentAsync` và `GetSignalAsync` vẫn ném lỗi.

**R4**

14. Một danh sách trộn đủ các loại truyện (hợp lệ, đã xóa, chưa sẵn sàng, truyện từ trình soạn, khác tuổi, khác tuổi nhưng đã được chọn, chủ đề bị chặn, quá dài): kết quả khớp với việc gọi `EvaluateAsync` từng truyện.
15. Với 1 truyện và 20 truyện, số lần gọi repository bằng nhau; mỗi bảng chính sách, luật, chủ đề được đọc tối đa một lần.
16. Danh sách rỗng: không truy vấn.
17. `SearchAsync` gọi `FindEligibleIdsAsync` một lần, không gọi `EvaluateAsync`, và ẩn truyện không có trong tập.

**Lệnh chạy**

```powershell
dotnet build
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ParentStoryPackageTests|FullyQualifiedName~ChildReadingService|FullyQualifiedName~ChildRoadmapEligibilityTests|FullyQualifiedName~ChildStoryBrowseServiceTests"
dotnet test tests/StoryPlatform.UnitTests
dotnet test tests/StoryPlatform.IntegrationTests
```

Test Postgres bị bỏ qua vì thiếu môi trường thì phải ghi rõ trong báo cáo. Khi đó truy vấn của R1 và R4 chưa được kiểm chứng trên Postgres thật.

## 9. Tài liệu

- `docs/PARENT_MULTI_CHILD_PACKAGES_API_GUIDE.md`: nếu tài liệu mô tả việc tải file kiểm tra cả gói thì sửa theo R2. Claude làm sau khi code xong.
- Không cần cập nhật Swagger hay hướng dẫn frontend vì hợp đồng API không đổi.

## 10. Ràng buộc và triển khai

- Không migration, không biến môi trường mới. Hoàn tác bằng cách deploy lại bản trước.
- Nội dung cho trẻ vẫn phải qua duyệt của người. Mọi kiểm tra thu hồi, đồng ý, chính sách an toàn và kiểm duyệt giữ nguyên như R2 và R4 mô tả.
- Làm trên branch riêng do người dùng tạo; không trộn với `fix/creator-vietnam-day`.
- Sau deploy, so sánh CPU của ECS và thời gian phản hồi của ba API (tải file, signal, danh sách truyện) trước khi quyết định nâng cấu hình server.
