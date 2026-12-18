# Cache trang giới thiệu truyện cộng đồng và tách `/health` khỏi kiểm Google

Ngày: 2026-12-18 · Trạng thái: người dùng đã duyệt ("Duyệt spec", 2026-12-18)

## Lý do

Core API chạy 1 task Fargate 0.25 vCPU, dùng chung CPU với `cloudflared`. Load test ngày 2026-12-18 (04:55 UTC) chạm 99% CPU ở mức 60 người dùng ảo trong khi DB gần như rảnh (CPU 4–6%). Mỗi request còn chạm tới server đều tốn phần CPU ít ỏi này.

### 1. `GET /api/v1/Story/community/showcase` tính lại từ đầu ở mỗi lần gọi

Endpoint này nằm ở `StoryCommunityController.GetShowcase`:

- Ai cũng gọi được, không cần đăng nhập. Trang chủ web (`storyService.getCommunityShowcase`) gọi nó với `anonymous: true`, tức không gửi header `Authorization`.
- Kết quả **không phụ thuộc người gọi**: 1–24 truyện Creator công khai, xếp theo lượt xem, mỗi truyện chỉ có `id`, `title`, `coverImageUrl`, `ageBand`, `targetAge`.
- Mỗi lần gọi đều truy vấn DB (`GetPublishedCreatorStoriesAsync`), ký link bìa CloudFront và serialize JSON.
- Link bìa có chữ ký còn hạn khoảng 2 giờ (đo trên prod: 122 phút). Vì vậy cache kết quả 60 giây không làm link hết hạn.

**Vì sao không cache ở Cloudflare như đề xuất ban đầu.** Prod cho phép 2 origin CORS (`https://www.taletale.site` và `https://taletale.site`). API trả lại đúng origin của người gọi trong `Access-Control-Allow-Origin`. Cloudflare bỏ qua `Vary: Origin` khi cache, nên một bản cache tạo từ `www` sẽ bị trả cho trang gọi từ `taletale.site`, và trình duyệt chặn vì sai CORS.

Spec này vì vậy cache **trong app** (ASP.NET Core Output Caching), có phân biệt theo `Origin`. Cách này bỏ được phần truy vấn DB, ký link và serialize. Phần đi qua tunnel và Kestrel vẫn còn.

### 2. `/health` mở kết nối ra Google ở mỗi lần gọi

`app.MapHealthChecks("/health")` hiện chạy **mọi** health check, kể cả `MediaServicesHealthCheck`. Check đó tra DNS rồi mở kết nối TCP tới endpoint Vertex/Gemini, timeout 5 giây. `/health` được gọi:

- mỗi 30 giây bởi health check của container ECS (`curl -f http://localhost:8080/health`, CDK);
- mỗi lần tải trang web (`authService.checkBackendHealth`, có timeout 3 giây phía trình duyệt);
- bởi bước kiểm tra sau deploy (`deploy-core-api.yml`, `API_HEALTH_URL`);
- bởi bất kỳ ai trên internet: mỗi lần gọi đều khiến server mở một kết nối ra ngoài.

Check media chỉ trả `Healthy` hoặc `Degraded`, mà `/health` lại trả 200 cho cả hai, nên việc gọi Google ở đây không thay đổi kết quả. `/healthz` (chỉ chạy check có tag `ready`, `Degraded` trả 503) mới là nơi dùng thông tin này.

## Mục tiêu

1. Gọi showcase lặp lại trong 60 giây (cùng `pageSize`, cùng `Origin`, không đăng nhập) không truy vấn DB và không ký link lại.
2. Header CORS của bản lấy từ cache luôn đúng với `Origin` của request hiện tại.
3. `/health` chỉ báo process còn chạy: trả 200 `Healthy` mà không chạy health check nào, không gọi ra mạng.
4. `/healthz` giữ nguyên hành vi.

## Không làm

- Không cấu hình cache ở Cloudflare (Cache Rule), không thêm `Cache-Control: public`.
- Không cache endpoint nào khác (`/Story/community`, `/recommended`, `/media`...). Các endpoint đó cần đăng nhập hoặc kết quả theo người dùng.
- Không đổi truy vấn, DTO, thứ tự sắp xếp hay giới hạn `pageSize` của showcase.
- Không đổi `MediaServicesHealthCheck`, `/healthz`, health check của container trong CDK, workflow deploy hay frontend.
- Không thêm package. Output Caching có sẵn trong ASP.NET Core.

## Phản mục tiêu

- **Không được trả dữ liệu theo người dùng từ cache.** Chỉ cache request **không có** `Authorization` (mặc định của Output Caching). Request có token luôn đi thẳng vào controller.
- **Không được trả sai header CORS.** Bản cache tạo cho origin A không bao giờ được trả cho origin B.
- **Không để truyện vừa bị gỡ hiện lâu.** Khi Creator gỡ truyện hoặc moderator ẩn truyện, trang giới thiệu (chưa đăng nhập) có thể còn hiện tên và bìa của truyện đó tối đa 60 giây. Đây là đánh đổi đã chấp nhận: truyện đã qua duyệt của người trước khi công khai, showcase không trả nội dung truyện, và mở truyện vẫn phải đăng nhập và qua kiểm tra như cũ. Không dùng thời gian cache lớn hơn 60 giây.
- **Không để cache chiếm nhiều RAM.** Giới hạn tổng dung lượng output cache 8 MB, vì `pageSize` và `Origin` do người gọi tự đặt.
- `/health` không được trả lỗi khi Google không truy cập được.

## Phương án đã chọn

### A. Output cache cho showcase

`src/Core/StoryPlatform.Api/Program.cs`:

- Đăng ký:
  ```csharp
  builder.Services.AddOutputCache(options =>
  {
      options.SizeLimit = 8 * 1024 * 1024;
      options.AddPolicy(OutputCachePolicies.CommunityShowcase, policy => policy
          .Expire(TimeSpan.FromSeconds(60))
          .SetVaryByQuery("pageSize")
          .SetVaryByHeader("Origin")
          .Tag(OutputCachePolicies.CommunityShowcase));
  });
  ```
  `AddPolicy` với builder giữ chính sách mặc định: chỉ cache GET/HEAD trả 200, request không có `Authorization`, response không có `Set-Cookie`.
- Thêm `app.UseOutputCache();` ngay sau `app.UseRateLimiter();`, tức là sau `UseCors`, `UseAuthentication`, `UseAuthorization`, và trước `MapControllers`.
- Tên policy để trong lớp hằng `public static class OutputCachePolicies { public const string CommunityShowcase = "community-showcase"; }`, đặt cuối file `src/Core/StoryPlatform.Api/Extensions/RateLimitingExtensions.cs` cạnh `RateLimitPolicies`, để không tạo file mới.

`StoryCommunityController.GetShowcase`: thêm `[OutputCache(PolicyName = OutputCachePolicies.CommunityShowcase)]`. Không đổi thân hàm.

**Vì sao vary theo `Origin`:** CORS middleware gắn `Access-Control-Allow-Origin` vào response trước khi controller chạy, nên header này nằm trong bản được cache. Có `Origin` trong khóa cache thì mỗi origin có bản riêng, đúng header.

### B. `/health` chỉ báo còn sống

`src/Core/StoryPlatform.Api/Program.cs`: đổi

```csharp
app.MapHealthChecks("/health");
```

thành

```csharp
// Liveness: không chạy check nào (không gọi ra mạng). Kiểm Google/Vertex ở /healthz.
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
```

Kết quả vẫn là 200, body `Healthy`, như hiện tại khi mọi thứ bình thường. ECS, frontend và workflow deploy không phải đổi gì.

## Trường hợp biên

| Tình huống | Kết quả mong đợi |
|---|---|
| Gọi showcase 2 lần trong 60 giây, cùng `pageSize`, cùng `Origin`, không token | Lần 2 không gọi `IStoryService` |
| Khác `pageSize` (12 và 6) | Hai bản cache riêng; mỗi bản gọi service 1 lần |
| Lần 1 `Origin: https://www.taletale.site`, lần 2 `Origin: https://taletale.site` (cả hai được phép) | Lần 2 nhận `Access-Control-Allow-Origin: https://taletale.site` |
| Origin không được phép | Không có `Access-Control-Allow-Origin`, kể cả khi đã có bản cache của origin khác |
| Request có header `Authorization` | Không đọc, không ghi cache; luôn gọi service |
| Sau 60 giây | Gọi service lại |
| Service trả lỗi (không phải 200) | Không được cache |
| `/health` khi check media báo Degraded hoặc ném lỗi | 200 `Healthy`, check media không chạy |
| `/healthz` khi check media báo Degraded | 503 như hiện tại |
| Có nhiều instance | Mỗi instance có cache riêng, không ảnh hưởng tính đúng |

## File cần sửa

| File | Thay đổi |
|---|---|
| `src/Core/StoryPlatform.Api/Program.cs` | `AddOutputCache`, `UseOutputCache`, `/health` với `Predicate = _ => false` |
| `src/Core/StoryPlatform.Api/Controllers/StoryCommunityController.cs` | `[OutputCache(...)]` trên `GetShowcase` |
| `src/Core/StoryPlatform.Api/Extensions/RateLimitingExtensions.cs` | Thêm lớp hằng `OutputCachePolicies` |
| `tests/StoryPlatform.IntegrationTests/Api/...` | Test mới (xem dưới) |

## Test cần viết

Viết test trước, chạy cho thấy fail, rồi mới sửa code. Dùng `ApiFactory` sẵn có (SQLite, `Cors:AllowedOrigins:0` = `https://www.taletale.site`). Cần origin thứ hai thì dùng `WithWebHostBuilder` + `UseSetting("Cors:AllowedOrigins:1", "https://taletale.site")`. Thay `IStoryService` bằng bản giả đếm số lần gọi `GetPublishedCreatorStoriesAsync`, qua `ConfigureTestServices`.

`CommunityShowcaseOutputCacheTests`:

1. Gọi 2 lần cùng `pageSize=12`, cùng `Origin`, không token: cả hai 200 cùng body, service bị gọi 1 lần.
2. `pageSize=12` rồi `pageSize=6`: service bị gọi 2 lần.
3. Origin `www` rồi origin apex: lần 2 có `Access-Control-Allow-Origin: https://taletale.site`.
4. Origin không được phép sau khi đã có bản cache của `www`: không có `Access-Control-Allow-Origin`.
5. Có header `Authorization: Bearer <token hợp lệ của test>` thì 2 lần gọi đều gọi service. Nếu `ApiFactory` không tạo được token, dùng token bất kỳ: endpoint `[AllowAnonymous]` vẫn chạy, và chính sách mặc định không cache vì có header `Authorization`.

`HealthEndpointTests`:

6. Đăng ký thêm một health check giả (không tag), ném lỗi và đếm số lần chạy. `GET /health` trả 200 body `Healthy`, check giả chạy 0 lần.
7. Health check giả có tag `ready` trả `Degraded`: `GET /healthz` trả 503 (giữ hành vi cũ).

Test hiện có `SecurityApiTests` (`/health` trả 200, header CORS, security headers) phải vẫn pass, không sửa kỳ vọng.

Lệnh chạy:

```
dotnet build src/Core/StoryPlatform.Api/StoryPlatform.Api.csproj
dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~CommunityShowcaseOutputCache|FullyQualifiedName~HealthEndpoint|FullyQualifiedName~Security"
dotnet test tests/StoryPlatform.UnitTests
```

Toàn bộ phải pass. Snapshot phân quyền endpoint (`endpoint-authorization.snapshot.json`) không được đổi, vì không thêm hay bớt quyền.

## Kiểm chứng sau deploy (Claude)

1. Gọi showcase 2 lần liên tiếp trên prod, cùng `Origin: https://www.taletale.site`: cùng body, lần 2 thường nhanh hơn. Gọi với `Origin: https://taletale.site`: header CORS đúng origin.
2. `GET /health` trả 200 `Healthy`; `GET /healthz` vẫn chạy (200 hoặc 503 tùy Google).
3. Chạy lại `load2.py` và so CPU, p95 của showcase với lần đo 04:55 UTC ngày 2026-12-18 (p95 showcase 1,62 s ở 60 người dùng, CPU 99%).

## Tài liệu cần cập nhật (Claude)

- `docs/API_FRONTEND_ACTOR_FLOWS.md`: chưa có đoạn nào về showcase. Thêm một dòng ở phần thư viện cộng đồng: `GET /api/v1/Story/community/showcase` không cần đăng nhập, kết quả có thể chậm tối đa 60 giây.
- `infra/aws-cdk/RUNBOOK.md`, các đoạn nói về `/health` (dòng 64, 84, 91): ghi `/health` chỉ báo process còn sống, kiểm kết nối Google dùng `/healthz`.

## Ràng buộc

- Không thêm package; không đổi schema, route hay DTO.
- Không đọc, in hay chép `appsettings.*.json`, `.env` hoặc connection string.
- Không commit hay push. Người dùng tự commit.

## Ghi chú triển khai (2026-12-18)

- Codex hết hạn mức đến 06/01/2027. Người dùng cho phép Claude tự code spec này ("Cho phép, làm đi", 2026-12-18).
- Test ở `tests/StoryPlatform.IntegrationTests/Api/ShowcaseCacheAndHealthApiTests.cs`:
  - `IStoryService` giả dựng bằng `DispatchProxy` (project test không có Moq);
  - factory health xóa check `media_services` thật để test không gọi mạng.
- Trước khi sửa code: test cache trúng và test `/health` không chạy check đều đỏ. Năm test còn lại (khác `pageSize`, CORS theo origin, origin lạ, có token, `/healthz` 503) là test bảo vệ, pass cả trước lẫn sau.

