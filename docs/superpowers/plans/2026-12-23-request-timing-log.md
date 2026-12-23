# Ghi thời gian xử lý từng API vào log — Kế hoạch triển khai

> **Thực thi:** theo `D:\University\Term9\SEP490\CLAUDE.md`, Codex code từng Task, Claude review và tự chạy test sau mỗi Task. Codex hết hạn mức đến 23:09 ngày 06/01/2027; Claude chỉ code thay khi người dùng cho phép riêng cho plan này.

**Goal:** Mỗi request API ghi một mục log gồm phương thức, mẫu đường dẫn, mã trạng thái và số mili giây, đủ để tìm API chậm bằng CloudWatch Logs Insights.

**Architecture:** Một middleware ở vị trí ngoài cùng của pipeline đo bằng `TimeProvider` và ghi qua category `RequestTiming`. Bộ lọc log khai báo trong code nên có hiệu lực dù production đặt mức mặc định `Warning`.

**Tech Stack:** .NET 10, ASP.NET Core, xUnit.

**Spec:** `docs/superpowers/specs/2026-12-23-request-timing-log-design.md`. Đọc spec trước khi code.

## Global Constraints

- Không đổi phản hồi, route, DTO, quyền, database, CDK stack. Không thêm package.
- Log không chứa đường dẫn thật, query string, header, body, IP, mã người dùng, mã bé, mã truyện, email hay token.
- Không đổi giá trị mong đợi của test cũ. Test cũ hỏng thì dừng và báo.
- Không commit, push, tạo branch hay worktree khi người dùng chưa yêu cầu.
- Không đọc hay in nội dung `appsettings.*.json`, `.env`, connection string.

## Review Focus

Các trường hợp spec chưa nêu test riêng, đã gán vào Task:

1. `/healthy-stories` không phải `/health`: vẫn ghi log (Task 1).
2. Client ngắt **sau khi** phản hồi đã bắt đầu: giữ mã đã gửi, không ghi `499` (Task 1).
3. Exception nghiệp vụ được `ExceptionHandlingMiddleware` đổi mã: log ghi mã cuối cùng, không phải 200 (Task 2).
4. Bật `RequestTiming` không làm hiện log `Information` của category khác (Task 2).
5. Phản hồi từ output cache vẫn có mục log riêng (Task 2).

## File Structure

| Hành động | Đường dẫn | Task |
|---|---|---|
| Create | `src/Core/StoryPlatform.Api/Middleware/RequestTimingMiddleware.cs` | 1 |
| Create | `tests/StoryPlatform.UnitTests/RequestTimingMiddlewareTests.cs` | 1 |
| Modify | `src/Core/StoryPlatform.Api/Program.cs` | 2 |
| Create | `tests/StoryPlatform.IntegrationTests/Api/RequestTimingApiTests.cs` | 2 |
| Modify | `infra/aws-cdk/RUNBOOK.md` | 3 |

---

### Task 1: Middleware đo thời gian

**Việc này làm gì (nói dễ hiểu):** Thêm một "đồng hồ bấm giờ" cho mỗi request. Khi request xong, đồng hồ ghi lại đó là loại API nào, kết quả ra sao và mất bao lâu. Nó chỉ ghi tên loại API, không ghi bé nào hay truyện nào.

**Cần thêm / còn thiếu:**
- Đã có: `TimeProvider` đăng ký trong Infrastructure; `SecurityHeadersMiddleware` làm mẫu cách viết middleware.
- Cần thêm: `RequestTimingMiddleware` và test.
- Còn thiếu / ngoài phạm vi: chưa gắn vào pipeline (Task 2).

**Files:** Create `RequestTimingMiddleware.cs`, `RequestTimingMiddlewareTests.cs`.

**Interfaces — Produces:**

```csharp
public sealed class RequestTimingMiddleware(RequestDelegate next, ILoggerFactory loggers, TimeProvider clock)
{
    public const string Category = "RequestTiming";
    public Task InvokeAsync(HttpContext context);
}
```

- [ ] **Step 1: Viết test.** Dùng `DefaultHttpContext`, một `ILoggerFactory` giả thu category, mức và câu log đã định dạng, và một `TimeProvider` giả ghi đè `GetTimestamp()` cùng `TimestampFrequency`. Endpoint giả là `RouteEndpoint` đặt qua `context.SetEndpoint(...)`. Request bị ngắt mô phỏng bằng `context.RequestAborted = new CancellationToken(true)`; phản hồi đã bắt đầu mô phỏng bằng `IHttpResponseFeature` giả có `HasStarted = true`.

| Test | Khẳng định |
|---|---|
| `Logs_method_route_status_and_duration` | GET, route `api/v1/x/{id:int}`, mã 200, đồng hồ tăng 143 ms → đúng một mục, mức `Information`, category `RequestTiming`, câu bằng `RequestTiming Method=GET Route=api/v1/x/{id:int} Status=200 DurationMs=143` |
| `Never_logs_the_real_path_or_query` | Path `/api/v1/x/98765`, query `?token=secret-value` → câu log không chứa `98765` và `secret-value` |
| `Unmatched_request_hides_its_path` | Không endpoint, path `/wp-admin/98765` → `Route=(unmatched)`, không chứa `wp-admin` |
| `Skips_preflight_health_hubs_and_swagger` (Theory) | `OPTIONS /api/v1/x`; GET `/health`, `/healthz`, `/hubs/notifications`, `/swagger/index.html` → không có mục nào, `next` vẫn được gọi |
| `Similar_prefix_is_still_logged` | GET `/healthy-stories` → một mục |
| `Unknown_method_is_logged_as_other` | Method `X-98765` → `Method=OTHER`, không chứa `98765` |
| `Exception_is_logged_as_500_and_rethrown` | `next` ném → `Assert.Same` với exception gốc, log `Status=500` |
| `Aborted_before_response_is_499` | Request bị ngắt, phản hồi chưa bắt đầu → `Status=499` |
| `Aborted_after_response_started_keeps_status` | Request bị ngắt, `HasStarted = true`, mã 200 → `Status=200` |

- [ ] **Step 2: Chạy, thấy fail** (chưa có lớp):
  `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RequestTimingMiddlewareTests"`

- [ ] **Step 3: Viết middleware.**
  - Bỏ qua bằng `HttpMethods.IsOptions` và `Request.Path.StartsWithSegments` với `/health`, `/healthz`, `/hubs`, `/swagger`; khi bỏ qua thì trả thẳng `next(context)`.
  - Đo bằng `clock.GetTimestamp()` và `clock.GetElapsedTime(start)`; `DurationMs` là `(long)elapsed.TotalMilliseconds`.
  - Ghi log trong `finally`. Dùng một biến `failed`, đặt `true` trước `await next(context)` và `false` sau đó; không `catch`, để exception đi tiếp nguyên vẹn.
  - Mã trạng thái, xét theo thứ tự: phản hồi đã bắt đầu → `Response.StatusCode`; `RequestAborted` đã hủy → `499`; `failed` → `500`; còn lại → `Response.StatusCode`.
  - Route: `(context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "(unmatched)"`, đọc **sau** `next`.
  - Phương thức: GET, POST, PUT, PATCH, DELETE, HEAD giữ nguyên (chữ hoa); còn lại `OTHER`.

- [ ] **Step 4: Chạy lại lệnh Step 2.** Tất cả pass.

---

### Task 2: Gắn vào pipeline và bật log

**Việc này làm gì (nói dễ hiểu):** Đặt đồng hồ ở cửa ngoài cùng của server, để tính cả thời gian đăng nhập, kiểm quyền và xử lý lỗi. Đồng thời cho phép riêng loại log này hiện trên production, nơi các log mức thấp đang bị tắt.

**Cần thêm / còn thiếu:**
- Đã có: `ApiFactory` dựng pipeline thật; `ShowcaseApiFactory` làm mẫu factory con.
- Cần thêm: bộ lọc log, dòng gắn middleware, công tắc `RequestTiming:Enabled`, test.
- Còn thiếu / ngoài phạm vi: không thêm biến môi trường vào CDK, vì mặc định đã bật.

**Files:** Modify `Program.cs`. Create `RequestTimingApiTests.cs`.

**Interfaces — Consumes:** `RequestTimingMiddleware`, `RequestTimingMiddleware.Category`.

- [ ] **Step 1: Viết test.** Factory con `RequestTimingApiFactory : ApiFactory` đặt `Logging:LogLevel:Default=Warning` và thêm một `ILoggerProvider` thu mọi mục log. Mỗi test xóa log đã thu trước khi gọi API. Request trong bộ nhớ có thể trả về trước khi mục log được ghi, nên test chờ mục đó tối đa 5 giây trước khi khẳng định.

| Test | Khẳng định |
|---|---|
| `Anonymous_request_is_logged_once_in_production_level` | `GET /api/v1/Story/community/showcase` → 200; đúng một mục `RequestTiming` có `Status=200`, route kết thúc bằng `showcase` |
| `Cached_response_is_logged_too` | Gọi showcase hai lần cùng URL → hai mục |
| `Unauthorized_request_logs_final_status_and_route` | `GET /api/v1/child/reading/stories` không token → `Status=401`, `Route=` khác `(unmatched)` |
| `Business_error_logs_the_translated_status` | `POST /api/v1/Auth/login` với email không tồn tại → log cùng mã 4xx mà client nhận, không phải 200 |
| `Other_information_logs_stay_hidden` | Lấy `ILoggerFactory` của host, ghi một mục `Information` category `Other` → không được thu |
| `Can_be_disabled` | `RequestTiming:Enabled=false` → gọi showcase, không có mục `RequestTiming` |

- [ ] **Step 2: Chạy, thấy fail:**
  `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~RequestTimingApiTests"`
  Bốn test đầu fail vì chưa có mục nào; hai test cuối có thể đã pass.

- [ ] **Step 3: Sửa `Program.cs`.**
  - Sau khối cấu hình logging Development: `builder.Logging.AddFilter(RequestTimingMiddleware.Category, LogLevel.Information);`
  - Ngay sau `app.UseForwardedHeaders();`: gắn middleware khi `builder.Configuration.GetValue("RequestTiming:Enabled", true)`, kèm một dòng ghi chú lý do đặt ở ngoài cùng.

- [ ] **Step 4: Chạy lại lệnh Step 2.** Tất cả pass.

---

### Task 3: Tài liệu cách xem số liệu (Claude làm)

**Việc này làm gì (nói dễ hiểu):** Ghi lại cách mở CloudWatch và câu truy vấn để bất kỳ ai trong nhóm cũng tìm được API chậm.

**Cần thêm / còn thiếu:**
- Đã có: `RUNBOOK.md`, mục "Alarm: no running API task".
- Cần thêm: mục "Request timing" ngay sau mục đó, bằng tiếng Anh như phần còn lại của file.
- Còn thiếu / ngoài phạm vi: dashboard và alarm theo thời gian phản hồi.

**Files:** Modify `infra/aws-cdk/RUNBOOK.md`.

- [ ] **Step 1:** Viết mục gồm: mẫu dòng log; những gì không được ghi; hai truy vấn ở mục 7 của spec; ba lưu ý khi đọc số liệu; cách tắt.
- [ ] **Step 2:** Chạy cả hai truy vấn trên log group production (chỉ đọc). Trạng thái phải là `Complete`; chưa có dữ liệu trước khi deploy là bình thường.

---

### Task 4: Kiểm chứng (Claude làm)

**Việc này làm gì (nói dễ hiểu):** Chạy toàn bộ test để chắc chắn không API nào bị ảnh hưởng.

**Cần thêm / còn thiếu:**
- Đã có: bộ unit, integration và AI test.
- Cần thêm: không.
- Còn thiếu / ngoài phạm vi: đo trên production chỉ làm được sau khi deploy.

- [ ] **Step 1:** `dotnet build StoryPlatform.sln`: 0 lỗi, 0 cảnh báo.
- [ ] **Step 2:** Chạy song song `StoryPlatform.UnitTests`, `StoryPlatform.IntegrationTests`, `StoryPlatform.AI.UnitTests`, `StoryPlatform.AI.IntegrationTests` với `--no-build`. Tất cả pass.
- [ ] **Step 3:** `git status`, `git diff`: chỉ có file trong bảng File Structure, spec và plan.
- [ ] **Step 4:** Đối chiếu diff với mục 5 của spec, nhất là danh sách không được ghi.
- [ ] **Step 5 (sau khi deploy, khi người dùng yêu cầu):** chạy truy vấn trong RUNBOOK và báo các API chậm nhất.
