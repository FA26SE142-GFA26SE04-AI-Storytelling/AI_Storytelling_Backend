# Ghi thời gian xử lý từng API vào log

- **Ngày:** 2026-12-23
- **Trạng thái:** Đã duyệt ngày 2026-12-23
- **Repo:** Backend (Core API)

## 1. Lý do

Số đo production 7 ngày (16–23/12/2026) cho biết CPU, RAM và database, nhưng không cho biết API nào chậm với người dùng. Các lần tối ưu trước dựa vào đọc code và đếm truy vấn. Lần tối ưu sau, và buổi thử tải trước demo, cần số đo theo từng API.

Hiện trạng liên quan:
- Production đặt `Logging__LogLevel__Default=Warning` trong CDK, nên log mức `Information` không hiện.
- `.dockerignore` loại `appsettings*.json`, nên không thể bật log qua `appsettings.json`.
- Workflow deploy không chạy `cdk deploy`, nên đổi biến môi trường phải làm tay.
- Log group `/ecs/storyplatform-core-api` giữ 7 ngày.

## 2. Mục tiêu

- Mỗi request API ghi một mục log gồm: phương thức, mẫu đường dẫn, mã trạng thái, thời gian xử lý.
- Có sẵn câu truy vấn CloudWatch Logs Insights để xem API nào chậm nhất.
- Có hiệu lực ngay sau lần deploy bình thường, không cần `cdk deploy`.

## 3. Không làm

- Không thêm OpenTelemetry, X-Ray, dashboard, alarm hay thư viện mới.
- Không ghi số truy vấn DB của từng request.
- Không đo AI API, worker nền hay thời gian phía trình duyệt.
- Không đổi API, DTO, database, CDK.

**Phản mục tiêu:** log không được chứa dữ liệu cá nhân, và việc ghi log không được làm request lỗi hay đổi phản hồi.

## 4. Phương án

| Phương án | Nhận xét |
|---|---|
| **Middleware tự viết, mỗi request một mục log (chọn)** | Một file nhỏ, kiểm soát được đúng những trường được ghi |
| `UseHttpLogging` có sẵn của ASP.NET | Ghi đường dẫn thật, có mã bé và mã truyện; phải cấu hình nhiều để che |
| Gộp số liệu theo phút trong RAM rồi mới ghi | Ít log hơn nhưng phức tạp hơn và không tính được p95 chính xác. Chỉ cần khi lượng request lớn |

## 5. Quy tắc

### 5.1 Nội dung log

Category: `RequestTiming`. Mức: `Information`. Mẫu:

```text
RequestTiming Method={Method} Route={Route} Status={Status} DurationMs={DurationMs}
```

Ví dụ: `RequestTiming Method=GET Route=api/v1/child/reading/stories Status=200 DurationMs=143`

| Trường | Quy tắc |
|---|---|
| `Method` | GET, POST, PUT, PATCH, DELETE hoặc HEAD. Giá trị khác ghi `OTHER`, vì đây là chữ do client gửi |
| `Route` | `RoutePattern.RawText` của endpoint đã khớp. Không khớp thì ghi `(unmatched)` |
| `Status` | Mã trạng thái cuối cùng, sau `ExceptionHandlingMiddleware`. Client ngắt trước khi có phản hồi thì ghi `499` |
| `DurationMs` | Số nguyên mili giây, tính đến khi pipeline xử lý xong |

**Không bao giờ ghi:** đường dẫn thật, query string, header, body, IP, mã người dùng, mã bé, mã truyện, email, token. Mẫu đường dẫn chỉ chứa tên tham số như `{id:int}`.

### 5.2 Request không ghi log

- `OPTIONS` (CORS preflight).
- Đường dẫn bắt đầu bằng `/health`, `/healthz`, `/hubs`, `/swagger`. Kết nối SignalR kéo dài nên thời gian của nó không có ý nghĩa.

### 5.3 Vị trí

Đặt ngay sau `UseForwardedHeaders()`, trước `SecurityHeadersMiddleware` và `ExceptionHandlingMiddleware`. Nhờ vậy thời gian bao trọn xác thực, giới hạn tần suất, cache và xử lý lỗi, và mã trạng thái là mã người dùng thật sự nhận.

### 5.4 Bật và tắt

- Mặc định bật. Cấu hình `RequestTiming:Enabled=false` thì không gắn middleware.
- `Program.cs` thêm `builder.Logging.AddFilter("RequestTiming", LogLevel.Information)`. Quy tắc theo category thắng mức mặc định `Warning`, nên log hiện trên production mà không làm hiện thêm log `Information` khác. Đã thử trên .NET 10.

### 5.5 Trường hợp biên

| Tình huống | Kết quả |
|---|---|
| Exception trong controller | `ExceptionHandlingMiddleware` xử lý như cũ; log ghi mã 4xx/5xx |
| Exception đi qua cả `ExceptionHandlingMiddleware` | Vẫn ghi log trong `finally`, ghi `Status=500` nếu phản hồi chưa bắt đầu; exception được ném tiếp nguyên vẹn |
| Client ngắt giữa chừng | `499` nếu phản hồi chưa bắt đầu, ngược lại giữ mã đã gửi |
| Phản hồi lấy từ output cache | Vẫn ghi, thời gian ngắn |
| Đường dẫn lạ do bot quét | `(unmatched)`, không ghi đường dẫn |

## 6. File cần sửa

| File | Thay đổi |
|---|---|
| `src/Core/StoryPlatform.Api/Middleware/RequestTimingMiddleware.cs` (mới) | Middleware theo mục 5, dùng `TimeProvider` đã đăng ký để đo |
| `src/Core/StoryPlatform.Api/Program.cs` | Bộ lọc log và gắn middleware |
| `infra/aws-cdk/RUNBOOK.md` | Mục "Request timing" gồm cách xem và các truy vấn ở mục 7 |
| `tests/StoryPlatform.UnitTests/RequestTimingMiddlewareTests.cs` (mới) | Mục 8 |
| `tests/StoryPlatform.IntegrationTests/Api/RequestTimingApiTests.cs` (mới) | Mục 8 |

## 7. Cách xem số liệu

CloudWatch Logs Insights, log group `/ecs/storyplatform-core-api`:

```text
filter @message like /RequestTiming Method=/
| parse @message "Method=* Route=* Status=* DurationMs=*" as method, route, status, ms
| stats count(*) as requests, pct(ms, 50) as p50, pct(ms, 95) as p95, max(ms) as slowest by method, route
| sort p95 desc
| limit 30
```

API tốn thời gian nhất tính gộp: thay `stats` bằng `sum(ms) as totalMs, count(*) as requests` và sắp theo `totalMs`.

Khi đọc cần nhớ:
- API gọi AI trực tiếp chậm do nhà cung cấp, không phải do code.
- Vài phút đầu sau deploy chậm hơn bình thường.
- API có ít request thì p95 không đáng tin.

## 8. Test

**Unit** (`DefaultHttpContext`, logger giả, `TimeProvider` giả):
1. Ghi đúng phương thức, mẫu đường dẫn, mã trạng thái và số mili giây.
2. Đường dẫn có mã bé và query có token: log không chứa hai giá trị đó.
3. Không khớp endpoint: ghi `(unmatched)`, không có đường dẫn thật.
4. `OPTIONS`, `/health`, `/healthz`, `/hubs/notifications`, `/swagger`: không ghi.
5. Phương thức lạ: ghi `OTHER`.
6. Bước sau ném exception: vẫn ghi `Status=500` và ném lại đúng exception đó.
7. Client ngắt trước khi có phản hồi: `499`.

**Integration** (`ApiFactory`, thu log):
8. Đặt `Logging:LogLevel:Default=Warning`: gọi `GET /api/v1/Story/community/showcase`, có đúng một mục `RequestTiming` mã 200.
9. Gọi một API cần đăng nhập mà không có token: ghi `401` và mẫu đường dẫn.
10. `RequestTiming:Enabled=false`: không có mục nào.

## 9. Ảnh hưởng và giới hạn

- **Lượng log:** khoảng 200 byte mỗi request, tức khoảng 20 MB cho 100.000 request. Log group giữ 7 ngày nên không tăng mãi.
- **CPU:** một lần đo giờ và một lần ghi console mỗi request, nhỏ so với truy vấn DB.
- **Không gồm** thời gian mạng, Cloudflare, và thời gian request chờ trước khi vào pipeline. Khi CPU quá tải, người dùng có thể thấy chậm hơn số trong log.
- **Độ sẵn sàng của số liệu:** production đang ít người dùng, nên cần vài ngày hoặc một buổi thử tải mới đủ dữ liệu.

## 10. Triển khai và quay lại

Deploy như bình thường, không cần migration hay `cdk deploy`. Muốn tắt: revert commit, hoặc đặt biến `RequestTiming__Enabled=false` trong CDK rồi deploy CDK bằng tay.

## 11. Ràng buộc

- Không đổi hành vi phản hồi của API nào.
- Không đổi kỳ vọng của test cũ.
- Không đọc hay in `appsettings.*.json`, `.env`, connection string.
