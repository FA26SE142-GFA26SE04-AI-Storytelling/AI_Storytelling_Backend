# Khóa API đọc truyện phụ huynh và giảm CPU khi ký link ảnh

Ngày: 2026-12-18 · Trạng thái: người dùng đã duyệt ("Duyệt spec", 2026-12-18)

## Lý do

### 1. Lỗ hổng: khách đọc được truyện riêng của phụ huynh

`StoryController.GetStories` (`GET /api/v1/Story`) và `StoryController.GetStoryById` (`GET /api/v1/Story/{id}`) đang có `[AllowAnonymous]`. Snapshot phân quyền ghi cả hai cho `anonymous` và `child`.

Hai API này trả truyện `Scope = Parent`, nhưng:

- không lọc theo người sở hữu: ai cũng xem được truyện của mọi phụ huynh;
- không bắt buộc truyện đã publish: `IsPublished` chỉ là bộ lọc tùy chọn;
- trả cả `Content`, tên tác giả và link ảnh bìa đã ký.

Kiểm chứng trên prod ngày 2026-12-18, không đăng nhập, gọi `GET /api/v1/Story?PageNumber=1&PageSize=10`: 10/10 truyện chưa publish (7 `Ready`, 2 `MediaProcessing`, 1 `Draft`), 9 truyện có toàn bộ nội dung.

Điều này trái ràng buộc của dự án: nội dung chỉ đến người đọc sau khi người duyệt. Nó cũng làm lộ dữ liệu riêng của gia đình. Token của bé cũng gọi được, nên bé đọc được bản nháp chưa duyệt.

Ai đang gọi hai API này:

- `GET /Story`: frontend và mobile **không gọi**.
- `GET /Story/{id}`: frontend gọi qua `storyService.getStoryById` ở 3 chỗ, đều trong khu phụ huynh đã đăng nhập: `story-workflow/resumeStory.ts`, `studio/StudioMedia.tsx`, `roadmap/roadmapData.ts`. Chỗ roadmap đã có sẵn nhánh lỗi: không tải được thì dùng ảnh bìa mặc định.

### 2. CPU: ký lại link ảnh bìa ở mỗi request

Load test ngày 2026-12-18 trên prod (0.25 vCPU) gọi 3 API đọc truyện. Kết quả: CPU đầy 100% ngay từ 5 người dùng ảo, chỉ đạt 13–15 request/giây. DB chỉ dùng tối đa 10% CPU.

`S3MediaStorage.SignCannedUrl` làm lại toàn bộ việc ký ở mỗi link: `RSA.Create()`, rồi `ImportFromPem`, rồi `SignData`. Đo trên laptop: 3.0 ms mỗi lần, trong khi dùng lại khóa đã đọc chỉ mất 0.9 ms. Trên 0.25 vCPU, mỗi link tốn ước khoảng 12 ms CPU. Một trang danh sách 5 ảnh bìa tốn khoảng 60 ms CPU chỉ để ký.

Hạn link lại tính theo giây (`now + expiry`), nên link của cùng một file thay đổi ở mọi request. Hệ quả: không cache được link đã ký, và trình duyệt cũng không cache được ảnh.

### 3. API danh sách trả cả nội dung truyện

Trong 72 KB của trang 10 truyện, `content` chiếm 88% (61 KB). Danh sách không cần nội dung; màn hình nào cần thì gọi API chi tiết.

## Mục tiêu

1. `GET /Story` và `GET /Story/{id}` chỉ cho phụ huynh đã đăng nhập, và chỉ trả truyện do chính họ tạo.
2. Không lần nào ký link phải đọc lại khóa RSA.
3. Cùng một file, trong cùng một khung 10 phút, luôn nhận đúng một link đã ký. Link đó lấy từ cache, không ký lại.
4. `GET /Story` không trả `Content`.

## Không làm

- **Không đổi `GET /Story/community/...`.** Truyện Creator đã duyệt vẫn đi qua các API community như hiện tại.
- **Không sửa cách đếm lượt xem, lượt thích, số sao** (`BuildCommunityDtosAsync` load hết dòng rồi đếm trong RAM). Để DB tự đếm cần thêm một lớp truy vấn mới ở Infrastructure, vì Application không gọi được EF async. Đó là thay đổi kiến trúc, nên làm spec riêng. Hiện đã có cache Redis 1 phút đỡ phần này.
- **Không đổi `StoryCoverResolver` sang chỉ lấy vài cột.** Lý do tương tự mục trên. Các dòng ảnh minh họa cũng nhỏ.
- **Không thêm lùi thời gian thử lại cho job backfill word timing** khi Google lỗi. Việc này để task riêng.
- **Không đổi `ChildMediaUrlSigner`, `SupabaseMediaStorage`,** hay hạn link `ChildMediaUrlSigner.Expiry` (2 giờ).
- **Không đổi hạ tầng:** CPU/RAM của task, CloudFront, Redis.

## Phản mục tiêu

- **Không để lộ truyện có tồn tại hay không.** Truyện của người khác, hoặc truyện không có, đều trả 404 với cùng message `NotFoundException("Câu chuyện", id)` như hiện tại. Không trả 403.
- **Không rút ngắn hạn link.** Hạn chỉ được làm tròn **lên**, không bao giờ xuống. Vì vậy link luôn sống ít nhất bằng `expiry` mà nơi gọi yêu cầu.
- **Không để cache link lớn không giới hạn,** và không dùng chung một đối tượng `RSA` cho nhiều luồng mà không có khóa.
- **Không ghi khóa riêng hay link đã ký vào log.**

## Phương án đã chọn

### A. Quyền và phạm vi của hai API đọc truyện phụ huynh

`StoryController`:

- `GetStories` và `GetStoryById`: bỏ `[AllowAnonymous]`, thêm `[HasPermission(Permissions.Parent.StoryAuthor)]`. Đây cũng là quyền của `POST/PUT/DELETE/PATCH` trên cùng controller. Snapshot hiện ghi các API đó là `["User"]`, nên khách và token bé bị chặn.
- Truyền `GetCurrentUserId()` xuống service.

`IStoryService` / `StoryService`:

- `GetStoriesAsync(int currentUserId, StoryFilterRequestDto filter, CancellationToken)`:
  - Predicate giữ nguyên các điều kiện hiện có. Thêm điều kiện bắt buộc `s.AuthorUserId == currentUserId`.
  - `filter.AuthorUserId` không còn tác dụng ở API này: luôn lấy người đang đăng nhập. Nếu client gửi `AuthorUserId` của người khác, **bỏ qua** giá trị đó, không trả lỗi, và kết quả vẫn chỉ gồm truyện của người gọi.
  - Mỗi item trả `Content = null`. Các trường khác giữ nguyên.
- `GetStoryByIdAsync(int id, int currentUserId, CancellationToken)`:
  - Thêm `s.AuthorUserId == currentUserId` vào điều kiện tìm.
  - Không thấy thì ném `NotFoundException("Câu chuyện", id)` như cũ.
  - Vẫn trả `Content` đầy đủ.

DTO và route giữ nguyên. Thay đổi hợp đồng duy nhất là `Content` của API danh sách luôn bằng `null`.

### B. Ký link CloudFront: đọc khóa một lần, cache link theo khung 10 phút

Thêm một singleton `CloudFrontUrlSigner` trong `src/Core/StoryPlatform.Infrastructure/Storage/CloudFrontUrlSigner.cs`:

- Nhận `S3StorageOptions`. Đọc PEM bằng `NormalizePem` hiện có, sau đó đọc khóa RSA **một lần**, lazy, an toàn khi nhiều luồng gọi cùng lúc.
- `string Sign(string resourceUrl, long expiresEpochSeconds)`:
  - Dựng policy, ký RSA-SHA1 PKCS1 và mã hóa base64 URL-safe y hệt `SignCannedUrl` hiện tại. Định dạng link không đổi.
  - Lời gọi `SignData` đặt trong `lock`.
- Cache link đã ký:
  - Khóa cache là `resourceUrl`. Giá trị là `(expires, signedUrl)`.
  - Khi `expires` khớp thì trả bản đã cache. Khác thì ký lại và ghi đè.
  - Dùng `ConcurrentDictionary`. Khi vượt 10 000 mục thì `Clear()` trước khi thêm.

`S3MediaStorage.GetSignedUrlAsync`:

- Validation giữ nguyên thứ tự: `ValidateSignedUrlExpiry`, `NormalizePath`, kiểm cấu hình CDN.
- `expires` được làm tròn **lên** mốc 600 giây kế tiếp: `expires = ceil((now + expiry) / 600) * 600`. Nếu `now + expiry` đã đúng mốc thì giữ nguyên.
- Gọi `CloudFrontUrlSigner.Sign(url, expires)` thay cho `SignCannedUrl`.
- `S3MediaStorage` vẫn là scoped. Signer được đăng ký singleton trong `DependencyInjection.cs`, cạnh chỗ đăng ký `S3MediaStorage` (nhánh S3).
- Constructor mà test đang dùng vẫn phải dùng được. Nếu không truyền signer thì `S3MediaStorage` tự tạo một signer riêng từ options.

Ảnh hưởng hạn link: link sống từ `expiry` đến `expiry + 10 phút`. Ví dụ link 2 giờ thành 2 giờ đến 2 giờ 10 phút; link xem trước 10 phút thành 10 đến 20 phút. Mức này chấp nhận được, vì link vẫn có hạn và vẫn chỉ đọc được đúng một file.

CloudFront đã bỏ query string ra khỏi cache key (`CACHING_OPTIMIZED`), nên phía CDN không đổi gì. Trình duyệt sẽ cache được ảnh trong khung 10 phút vì link giống nhau.

## Trường hợp biên

| Tình huống | Kết quả mong đợi |
|---|---|
| Không token gọi `GET /Story` hoặc `GET /Story/{id}` | 401 |
| Token bé gọi | 403 (policy mặc định chặn token bé) |
| Phụ huynh A gọi `GET /Story/{id}` với truyện của phụ huynh B | 404, message như truyện không tồn tại |
| Phụ huynh A gọi `GET /Story?AuthorUserId=<B>` | 200, chỉ truyện của A |
| Phụ huynh xem truyện chưa publish hoặc Draft **của chính mình** | Được: danh sách có, chi tiết có `Content` |
| Truyện Creator hoặc truyện editor (manual) của chính mình | Vẫn 404, như hiện tại (`Scope`/`IsEditorStory`) |
| Hai request ký cùng file trong cùng khung 10 phút | Link giống hệt nhau, chỉ ký RSA một lần |
| Ký khi `now + expiry` rơi đúng mốc 600 giây | Giữ nguyên mốc, không cộng thêm 10 phút |
| Qua khung 10 phút mới | Ký link mới với `expires` mới |
| 50 lời ký song song (nhiều file và cùng file) | Mọi link verify được bằng public key, không lỗi |
| Thiếu cấu hình CDN | Vẫn ném `S3_STORAGE_NOT_CONFIGURED` trước khi đụng khóa |
| PEM có `\n` escape | Vẫn đọc được (test hiện có) |

## File cần sửa

| File | Thay đổi |
|---|---|
| `src/Core/StoryPlatform.Api/Controllers/StoryController.cs` | Mục A: đổi attribute, truyền `GetCurrentUserId()` |
| `src/Core/StoryPlatform.Application/Features/Stories/Interfaces/IStoryService.cs` | Thêm tham số `currentUserId` cho 2 method |
| `src/Core/StoryPlatform.Application/Features/Stories/Services/StoryService.cs` | Mục A: lọc theo tác giả, danh sách trả `Content = null` |
| `src/Core/StoryPlatform.Infrastructure/Storage/CloudFrontUrlSigner.cs` | **Tạo mới**: signer singleton và cache (mục B) |
| `src/Core/StoryPlatform.Infrastructure/Storage/S3MediaStorage.cs` | Mục B: làm tròn `expires`, dùng signer, bỏ `SignCannedUrl` cũ |
| `src/Core/StoryPlatform.Infrastructure/DependencyInjection.cs` | Đăng ký `CloudFrontUrlSigner` singleton trong nhánh S3 |
| `tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json` | `GetStories` và `GetStoryById` đổi thành `["User"]`. Tạo lại bằng `UPDATE_AUTHZ_SNAPSHOT=1`; diff chỉ được có 2 mục này |
| `tests/StoryPlatform.UnitTests/StoryScopeBoundaryTests.cs`, `tests/StoryPlatform.UnitTests/ParentAuthoringBoundaryTests.cs` | Đổi lời gọi theo chữ ký mới. Kỳ vọng cũ giữ nguyên, chỉ thêm `currentUserId` khớp tác giả trong dữ liệu test |
| `tests/StoryPlatform.UnitTests/S3MediaStorageTests.cs` | Thêm test mục B. Test cũ phải pass không sửa kỳ vọng (`FixedNow` 00:00 rơi đúng mốc) |
| Test mới cho `StoryService` (đặt cạnh `StoryScopeBoundaryTests.cs`) | Test mục A |

## Test cần viết

Viết test trước, chạy cho thấy fail, rồi mới sửa code.

Mục A (unit test `StoryService`, cộng snapshot phân quyền):

1. `GetStoriesAsync` chỉ trả truyện của `currentUserId` khi trong kho có truyện của nhiều tác giả.
2. `GetStoriesAsync` bỏ qua `filter.AuthorUserId` của người khác.
3. Mọi item của `GetStoriesAsync` có `Content == null`, còn `Title`/`Description` vẫn có.
4. `GetStoryByIdAsync` với truyện của người khác ném `NotFoundException`.
5. `GetStoryByIdAsync` với truyện của chính mình trả `Content` đầy đủ, kể cả truyện chưa publish.
6. `EndpointAuthorizationMatrixTests` pass với snapshot mới. Hai mục `StoryController.GetStories#GET ` và `StoryController.GetStoryById#GET {id:int}` bằng `["User"]`.

Mục B (`S3MediaStorageTests`):

7. `expires` được làm tròn lên mốc 600 giây. Ví dụ `now = 00:03:20`, `expiry = 2h` thì `expires` = 02:10:00.
8. `now + expiry` đúng mốc thì giữ nguyên (test cũ `GetSignedUrlAsync_ReturnsCloudFrontCannedSignedUrlVerifiableWithPublicKey`).
9. Hai lần ký cùng path trong cùng khung cho ra chuỗi giống hệt nhau. Signer chỉ ký RSA một lần: đếm qua một bộ đếm `internal` hoặc seam test.
10. Sang khung mới (đổi `utcNow`) thì link khác, và chữ ký mới verify được.
11. Gọi song song 50 lần (gồm cả cùng path và khác path): mọi chữ ký verify được bằng public key.
12. Test cũ về PEM escape, expiry ngoài khoảng và thiếu cấu hình CDN vẫn pass.

Lệnh chạy:

```
dotnet build src/Core/StoryPlatform.Api/StoryPlatform.Api.csproj
dotnet test tests/StoryPlatform.UnitTests
```

Toàn bộ phải pass. Không được sửa kỳ vọng của test cũ, trừ việc đổi chữ ký method và tạo lại snapshot như bảng trên.

## Quyết định khi triển khai (2026-12-18)

- `ParentManualApiFlowTests` (dòng ~96) gọi `GET /Story/{id}` không token và mong 404 cho truyện manual. Theo quy tắc mới, gọi không token sẽ nhận 401. Ý định của test là truyện manual không đọc được qua API cũ, nên đổi như sau:
  - gọi không token thì mong **401**;
  - thêm một lần gọi bằng chính phụ huynh sở hữu, mong **404**, vì truyện editor vẫn bị chặn qua API cũ.
- `AuthAuthorizationTests.GuardianRoutes_AllowOnlyParentRole` đang khẳng định `GetStories`/`GetStoryById` có `[AllowAnonymous]`. Đây chính là quy tắc cũ mà spec này cố ý bỏ, nên sửa test như sau:
  - thêm hai action vào danh sách chỉ phụ huynh (`User`) được gọi;
  - đổi kiểm tra thành **không** có `[AllowAnonymous]`.
- Codex hết hạn mức nên người dùng cho phép Claude tự code task này.

## Kiểm chứng sau deploy (Claude)

1. Không token: `GET https://api.taletale.site/api/v1/Story` trả 401, và `GET .../Story/20` trả 401.
2. Chạy lại `load.py` với cùng cấu hình (5 → 60 người dùng ảo, 45 giây mỗi mức), rồi so request/giây, p95 và CPU với lần trước (13–15 request/giây, CPU 100% từ 5 người dùng ảo).
   - Sau thay đổi, chỉ còn `GET /Story/community/showcase` là công khai. Danh sách showcase được cache Redis 1 phút cả phần ảnh bìa, nên ít khi phải ký.
   - Để đo đúng phần ký link, cần token của một tài khoản phụ huynh thử nghiệm. **Người dùng tự đăng nhập và tự đặt token vào biến môi trường `LOADTEST_TOKEN`**; Claude không nhập mật khẩu.
   - Có token thì `load.py` gọi `GET /Story` và `GET /Story/{id}` của chính tài khoản đó. Không có token thì chỉ so phần showcase, và ghi rõ giới hạn này trong báo cáo.

## Tài liệu cần cập nhật (Claude)

- `docs/API_FRONTEND_ACTOR_FLOWS.md`, đoạn quanh dòng 2997: sửa "GET list/detail AllowAnonymous" thành "chỉ phụ huynh tác giả, chỉ truyện của chính mình; danh sách không trả `Content`".

## Ràng buộc

- Không đổi route, DTO hay schema DB.
- Không thêm package.
- Không đọc, in hay chép `appsettings.*.json`, `.env` hoặc khóa CloudFront.
- Không commit hay push. Người dùng tự commit.
