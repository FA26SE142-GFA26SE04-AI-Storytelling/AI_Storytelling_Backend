# Giảm CPU nền: worker nghỉ lâu hơn khi rảnh, đánh thức khi có job, cache quyền trong RAM

Ngày: 2026-12-18 · Trạng thái: người dùng đã duyệt ("Duyệt spec", 2026-12-18)

## Lý do

Core API chạy 1 task Fargate 0.25 vCPU. Load test ngày 2026-12-18 cho thấy CPU là nút thắt duy nhất: chỉ đạt 13–15 request/giây và CPU đầy 100% ngay từ 5 người dùng ảo. Lúc không ai dùng, CPU vẫn trung bình 8%. Mọi chu kỳ CPU dùng ở nền đều bớt đi phần dành cho request.

### 1. Worker quét DB mỗi 2 giây khi rảnh

Các worker cùng chạy trong process API:

| Worker | File | Khi không có job |
|---|---|---|
| `OutlineGenerationWorker` | `src/Core/StoryPlatform.Infrastructure/BackgroundServices/OutlineGenerationWorker.cs` | nghỉ `IdleDelaySeconds` = 2 giây |
| `ContentGenerationWorker` | `.../ContentGenerationWorker.cs` | nghỉ 2 giây |
| `MediaGenerationWorker` | `.../MediaGenerationWorker.cs` | chạy 4 hàm tạo bù, rồi nghỉ 2 giây |
| `ImageGenerationWorker`, `TtsGenerationWorker` (lớp cha `MediaBranchGenerationWorker`) | `.../MediaBranchGenerationWorker.cs` | mỗi luồng (`Concurrency`) nghỉ 2 giây |

Tất cả đều quét bảng `StoryGenerationJob`. Mỗi vòng tạo một scope DI, một `DbContext` và ít nhất một truy vấn.

Riêng `MediaGenerationWorker`, mỗi vòng rảnh còn chạy lần lượt `BackfillListeningInstructionAudioAsync`, `BackfillQuizAudioAsync`, `BackfillListeningHotspotsAsync` và `BackfillWordTimingsAsync`:

- `BackfillWordTimingsAsync` load tối đa **100 dòng** `MediaAsset`, rồi lọc trong RAM theo thời gian chờ (1 giờ).
- `BackfillListeningHotspotsAsync` chạy 3 truy vấn đồng bộ (`.ToList()`), mỗi truy vấn tối đa 50 dòng, rồi lọc theo thời gian chờ (15 phút).

Khi mọi ứng viên còn trong thời gian chờ (ví dụ từ 2026-12-16 Google bị khóa nên mọi lần bù đều lỗi), hai hàm này vẫn load lại 100–150 dòng **mỗi 2 giây** mà không làm được gì.

Nếu chỉ tăng thời gian nghỉ thì job mới (người dùng vừa bấm tạo truyện) phải chờ lâu hơn mới được nhận. Vì vậy cần thêm **tín hiệu đánh thức**: lưu job xong thì worker dậy ngay.

### 2. Kiểm quyền gọi Redis ở mỗi request

`PermissionAuthorizationHandler` gọi `IPermissionService.RoleHasAsync` cho mọi endpoint có `[HasPermission]`. `PermissionService` là scoped:

- chỉ nhớ trong phạm vi một request (`_requestMemo`);
- ngoài ra luôn đọc Redis (`IAppCache`, TTL 60 giây).

Redis ở ngoài mạng, nên mỗi request mất một vòng mạng. Trong load test đã có `RedisTimeoutException` (khi Redis lỗi thì đọc thẳng DB). Danh sách quyền theo role gần như không đổi: chỉ đổi khi Administrator sửa quyền, và lúc đó đã có `InvalidateAsync`.

## Mục tiêu

1. Khi không có việc, mỗi worker nghỉ tăng dần từ `IdleDelaySeconds` lên tối đa `MaxIdleDelaySeconds` (mặc định 30 giây).
2. Job vừa được lưu thì worker dậy ngay, không phải chờ hết thời gian nghỉ. Thời gian từ lúc lưu job đến lúc worker bắt đầu quét không tệ hơn hiện tại (≤ 2 giây).
3. Các hàm tạo bù của `MediaGenerationWorker`: khi đã hết việc thì chỉ kiểm lại sau `BackfillIntervalSeconds` (mặc định 120 giây). Khi còn việc thì vẫn làm liên tục như hiện tại.
4. Quyền theo role được nhớ trong RAM của process 15 giây. Trong thời gian đó, request không gọi Redis hay DB để kiểm quyền.

## Không làm

- Không đổi cách **nhận job** (`ProcessNextAsync`, `ProcessBranchNextAsync`), thứ tự ưu tiên, số lần thử lại hay `NextAttemptAt`.
- Không đổi nội dung 4 hàm tạo bù, kể cả `.ToList()` đồng bộ. Application không gọi được EF async; đổi phần này là việc riêng.
- Không đổi phần kiểm `UserAccount` (`TokenVersion`, `Status`, role) ở `OnTokenValidated`. Phần này phải đọc DB mỗi request để đăng xuất và khóa tài khoản có hiệu lực ngay.
- Không đổi phần xác thực token bé.
- Không đổi thời gian kiểm tra mỗi 8 giây ở màn đọc của bé. Việc này cần quyết định về sản phẩm, để spec riêng.
- Không đổi các truy vấn thống kê "load hết rồi đếm", không đổi pool kết nối DB, không đổi `AddDbContext` sang pool.
- Không đổi CDK, cấu hình prod hay secret.

## Phản mục tiêu

- **Không được làm job chờ lâu hơn.** Job lưu qua `ApplicationDbContext` phải đánh thức worker ngay. Job đến từ ngoài (SQL tay, seed) hoặc job thử lại có `NextAttemptAt` trong tương lai được nhận chậm nhất sau `MaxIdleDelaySeconds`. Đây là đánh đổi đã chấp nhận.
- **Không được mất tín hiệu.** Job được lưu trong lúc worker đang quét (sau khi đọc DB, trước khi bắt đầu nghỉ) thì worker không được ngủ hết thời gian nghỉ.
- **Không được để quyền cũ tồn tại lâu.** Administrator sửa quyền thì `InvalidateAsync` xóa luôn bản trong RAM của process đó. Nếu chạy nhiều instance, instance khác có thể dùng quyền cũ tối đa 15 giây. Prod hiện chỉ có 1 task.
- Không cache kết quả `UserAccount`, `TokenVersion` hay bất cứ gì theo từng người dùng.

## Phương án đã chọn

### A. Tín hiệu đánh thức worker

**`GenerationJobWakeSignal`**: singleton, tạo mới ở `src/Core/StoryPlatform.Infrastructure/BackgroundServices/GenerationJobWakeSignal.cs`.

- `long Version { get; }`: số lần đã gọi `Notify`.
- `void Notify()`: tăng `Version` và đánh thức **mọi** worker đang chờ (phát cho tất cả, không chỉ một worker).
- `Task WaitAsync(long seenVersion, TimeSpan timeout, CancellationToken ct)`:
  - nếu `Version != seenVersion` thì trả về ngay;
  - nếu không thì chờ `Notify` hoặc hết `timeout`;
  - huỷ `ct` thì ném `OperationCanceledException` như `Task.Delay`.
- Cách làm gợi ý: một `TaskCompletionSource` được thay mới mỗi lần `Notify`, kết hợp `Task.WhenAny(tcs.Task, Task.Delay(timeout, ct))`. Có thể chọn cách khác, miễn đúng hành vi ở trên.

**`GenerationJobWakeInterceptor : SaveChangesInterceptor`**: tạo mới ở `src/Core/StoryPlatform.Infrastructure/Persistence/GenerationJobWakeInterceptor.cs`.

- Trong `SavingChanges`/`SavingChangesAsync`: ghi nhận lần lưu này có entry `StoryGenerationJob` ở trạng thái `Added` hoặc `Modified` hay không. Lưu cờ theo từng `DbContext`, ví dụ bằng `ConditionalWeakTable<DbContext, ...>`.
- Trong `SavedChanges`/`SavedChangesAsync`: nếu có cờ thì gọi `Notify()` rồi xóa cờ.
- Trong `SaveChangesFailed`/`SaveChangesFailedAsync`: xóa cờ, không gọi `Notify()`.
- Đăng ký trong `src/Core/StoryPlatform.Infrastructure/DependencyInjection.cs`:
  - `services.AddSingleton<GenerationJobWakeSignal>()` và `services.AddSingleton<GenerationJobWakeInterceptor>()`;
  - đổi `AddDbContext<ApplicationDbContext>(options => ...)` thành `(sp, options) => ...` rồi thêm `options.AddInterceptors(sp.GetRequiredService<GenerationJobWakeInterceptor>())`. Phần `UseNpgsql` giữ nguyên.

### B. Nghỉ tăng dần khi rảnh

**`IdleBackoff`**: lớp nhỏ tạo mới ở `src/Core/StoryPlatform.Infrastructure/BackgroundServices/IdleBackoff.cs`.

- Khởi tạo với `baseSeconds` và `maxSeconds`:
  - `baseSeconds` kẹp trong 1–30, như `Math.Clamp` hiện tại;
  - `maxSeconds` kẹp trong `baseSeconds`–300.
- `TimeSpan Next()`: trả thời gian nghỉ hiện tại rồi nhân đôi, không vượt `maxSeconds`. Với 2/30, dãy là 2, 4, 8, 16, 30, 30, …
- `void Reset()`: quay về `baseSeconds`.

Mỗi worker dùng chung mẫu:

```
var seen = wake.Version;               // đọc TRƯỚC khi quét DB
var found = await ProcessNext...;
if (found) { backoff.Reset(); continue; }
await wake.WaitAsync(seen, backoff.Next(), ct);
if (wake.Version != seen) backoff.Reset();   // bị đánh thức: lần nghỉ sau lại từ base
```

Áp dụng như sau:

- **`OutlineGenerationWorker`, `ContentGenerationWorker`:** thay `Task.Delay(IdleDelay)` bằng mẫu trên. Thêm `MaxIdleDelaySeconds` (mặc định 30) vào `OutlineWorkerOptions` và `ContentGenerationWorkerOptions`.
- **`MediaBranchGenerationWorker`:** mỗi luồng có một `IdleBackoff` riêng. Nhánh hiện đang nghỉ khi `!result.JobFound || !result.Success`:
  - `!JobFound` thì dùng backoff;
  - `JobFound && !Success` thì giữ nguyên nghỉ `IdleDelaySeconds` như cũ, không tăng dần.
- **`MediaGenerationWorker`:** giống trên, kết hợp mục C.
- **Không đổi:** nhánh lỗi (`catch`) vẫn nghỉ `ErrorDelaySeconds` hoặc 5 giây như cũ.

Thêm `MaxIdleDelaySeconds` (mặc định 30) và `BackfillIntervalSeconds` (mặc định 120) vào `MediaGenerationOptions` (`src/Core/StoryPlatform.Application/Features/MediaGeneration/MediaGenerationOptions.cs`). Cấu hình cũ không có hai khóa này vẫn chạy với giá trị mặc định.

### C. Giãn lịch tạo bù của `MediaGenerationWorker`

- Worker giữ `nextBackfillAt`, ban đầu bằng thời điểm khởi động, nghĩa là chạy được ngay.
- Khi `!result.JobFound`:
  - nếu `now >= nextBackfillAt` thì chạy chuỗi 4 hàm tạo bù như hiện tại (dừng ở hàm đầu tiên trả `true`);
  - nếu không thì bỏ qua chuỗi này.
- Chuỗi trả `false` (hết việc) thì đặt `nextBackfillAt = now + BackfillIntervalSeconds`.
- Chuỗi trả `true` (vừa làm một mục) thì giữ `nextBackfillAt`, sang vòng sau ngay như hiện tại, để rút hết việc tồn nhanh.
- Lấy thời gian từ `TimeProvider` (đã đăng ký singleton) để test được.
- Nên tách phần quyết định "có chạy tạo bù không" thành một lớp nhỏ trong cùng file, ví dụ `BackfillSchedule` với `ShouldRun(now)` và `Completed(now, didWork)`, để test không cần chạy `BackgroundService`.

### D. Nhớ quyền theo role trong RAM

**`RolePermissionMemoryCache`**: singleton, tạo mới ở `src/Core/StoryPlatform.Application/Features/AccessControl/Services/RolePermissionMemoryCache.cs`.

- `TimeSpan Ttl` = 15 giây.
- `bool TryGet(string roleCode, out IReadOnlySet<string> codes)`: còn hạn thì trả bản đã nhớ.
- `void Set(string roleCode, IReadOnlySet<string> codes)`.
- `void Remove(string roleCode)`.
- Dùng `ConcurrentDictionary` và `TimeProvider`. Không thêm package.

`PermissionService`:

- Thêm tham số constructor tùy chọn `RolePermissionMemoryCache? memory = null`, đặt sau `cache`. Test hiện tại gọi `new PermissionService(uow, cache)` vẫn chạy và không có bản RAM.
- `GetForRoleAsync`: thứ tự đọc là `_requestMemo`, rồi `memory`, rồi Redis/DB như cũ. Kết quả cuối cùng (kể cả bản mặc định khi role chưa có trong DB) được ghi vào `memory` và `_requestMemo`.
- `InvalidateAsync`: thêm `memory?.Remove(roleCode)` trước khi xóa Redis.
- Đăng ký trong `src/Core/StoryPlatform.Application/DependencyInjection.cs`: `services.AddSingleton<RolePermissionMemoryCache>()`. `PermissionService` vẫn là scoped; DI tự truyền singleton vào.

## Trường hợp biên

| Tình huống | Kết quả mong đợi |
|---|---|
| Lưu một `StoryGenerationJob` mới qua `ApplicationDbContext` | `Notify()` được gọi một lần sau khi lưu thành công |
| Cập nhật trạng thái một job đã có | `Notify()` được gọi |
| Lưu không có job | Không gọi `Notify()` |
| Lưu lỗi (exception) | Không gọi `Notify()`, cờ được xóa |
| `Notify()` xảy ra sau khi worker đọc `Version` và trước khi gọi `WaitAsync` | `WaitAsync` trả về ngay |
| Nhiều worker cùng chờ, một lần `Notify()` | Tất cả cùng dậy |
| Không có job trong 1 phút | Các lần nghỉ: 2, 4, 8, 16, 30 giây, rồi giữ 30 giây |
| Đang nghỉ 30 giây thì có job mới được lưu | Worker dậy ngay và nhận job; lần nghỉ sau quay về 2 giây |
| Job thử lại có `NextAttemptAt` = 10 giây sau | Được nhận chậm nhất sau `NextAttemptAt` + 30 giây |
| Tạo bù hết việc lúc T | Không chạy lại trước T + 120 giây, dù worker dậy nhiều lần |
| Tạo bù còn việc (trả `true`) | Vòng sau chạy tiếp ngay, như hiện tại |
| Hàm tạo bù ném exception | Vào `catch` của worker như cũ; `nextBackfillAt` không đổi |
| Gọi `RoleHasAsync` 2 lần trong 15 giây, từ 2 scope khác nhau | Lần 2 không gọi `IAppCache` hay DB |
| Sau 15 giây | Đọc lại Redis/DB |
| `InvalidateAsync(role)` | Lần gọi kế tiếp đọc lại Redis/DB ngay |
| Role chưa có trong DB (dùng bản mặc định) | Bản mặc định cũng được nhớ 15 giây |

## File cần sửa

| File | Thay đổi |
|---|---|
| `src/Core/StoryPlatform.Infrastructure/BackgroundServices/GenerationJobWakeSignal.cs` | **Tạo mới** (mục A) |
| `src/Core/StoryPlatform.Infrastructure/Persistence/GenerationJobWakeInterceptor.cs` | **Tạo mới** (mục A) |
| `src/Core/StoryPlatform.Infrastructure/BackgroundServices/IdleBackoff.cs` | **Tạo mới** (mục B) |
| `src/Core/StoryPlatform.Infrastructure/BackgroundServices/OutlineGenerationWorker.cs` | Mục B; thêm `MaxIdleDelaySeconds` vào options |
| `src/Core/StoryPlatform.Infrastructure/BackgroundServices/ContentGenerationWorker.cs` | Mục B; thêm `MaxIdleDelaySeconds` vào options |
| `src/Core/StoryPlatform.Infrastructure/BackgroundServices/MediaBranchGenerationWorker.cs` | Mục B (các lớp con `ImageGenerationWorker`/`TtsGenerationWorker` nhận thêm tham số constructor nếu cần) |
| `src/Core/StoryPlatform.Infrastructure/BackgroundServices/MediaGenerationWorker.cs` | Mục B và C (`BackfillSchedule` trong cùng file) |
| `src/Core/StoryPlatform.Application/Features/MediaGeneration/MediaGenerationOptions.cs` | Thêm `MaxIdleDelaySeconds`, `BackfillIntervalSeconds` |
| `src/Core/StoryPlatform.Infrastructure/DependencyInjection.cs` | Đăng ký signal, interceptor; `AddDbContext` thêm interceptor |
| `src/Core/StoryPlatform.Application/Features/AccessControl/Services/RolePermissionMemoryCache.cs` | **Tạo mới** (mục D) |
| `src/Core/StoryPlatform.Application/Features/AccessControl/Services/PermissionService.cs` | Mục D |
| `src/Core/StoryPlatform.Application/DependencyInjection.cs` | Đăng ký `RolePermissionMemoryCache` singleton |
| Test mới trong `tests/StoryPlatform.UnitTests/` | Xem mục Test |

## Test cần viết

Viết test trước, chạy cho thấy fail, rồi mới sửa code. Dùng `TimeProvider` giả (`Microsoft.Extensions.Time.Testing.FakeTimeProvider` nếu test project đã có, không thì tự viết lớp giả nhỏ). Không dùng `Task.Delay` thật dài trong test; test chạm thời gian thật thì timeout ≤ 1 giây.

`IdleBackoffTests`:

1. Với 2/30, `Next()` trả lần lượt 2, 4, 8, 16, 30, 30.
2. `Reset()` đưa về 2.
3. Kẹp giá trị: base 0 thành 1; max nhỏ hơn base thành base; max 1000 thành 300.

`GenerationJobWakeSignalTests`:

4. `WaitAsync(seen, 5s)` trả về trước 1 giây khi có `Notify()` từ luồng khác.
5. `Notify()` trước `WaitAsync(seenCũ, ...)` thì `WaitAsync` trả về ngay (không mất tín hiệu).
6. Ba lời gọi `WaitAsync` đang chờ cùng dậy sau một `Notify()`.
7. Không có `Notify()` thì trả về sau timeout (dùng timeout ngắn, ví dụ 50 ms).
8. Huỷ token thì ném `OperationCanceledException`.

`GenerationJobWakeInterceptorTests` (SQLite in-memory như `CreatorRemovalPersistenceTests`, thêm interceptor vào options):

9. Lưu `StoryGenerationJob` mới thì `Version` tăng 1.
10. Sửa job đã có thì `Version` tăng.
11. Lưu entity khác (không có job) thì `Version` không đổi.
12. Lưu lỗi (ví dụ vi phạm ràng buộc) thì `Version` không đổi; lần lưu job hợp lệ sau đó vẫn tăng đúng 1.

`BackfillScheduleTests`:

13. Ban đầu `ShouldRun(t0)` là true.
14. `Completed(t0, didWork:false)` thì `ShouldRun(t0+119s)` là false, `ShouldRun(t0+120s)` là true.
15. `Completed(t0, didWork:true)` thì `ShouldRun(t0)` vẫn true.

`PermissionServiceTests` (thêm vào file hiện có):

16. Hai `PermissionService` (hai scope) dùng chung một `RolePermissionMemoryCache`: lần thứ hai không gọi `IAppCache` (đếm qua `IAppCache` giả).
17. Sau 15 giây (dời `FakeTimeProvider`) thì gọi lại `IAppCache`.
18. `InvalidateAsync` thì lần sau gọi lại `IAppCache`, và trả quyền mới nếu DB đã đổi.
19. Test hiện có không truyền `memory` vẫn pass, không sửa kỳ vọng.

Lệnh chạy:

```
dotnet build src/Core/StoryPlatform.Api/StoryPlatform.Api.csproj
dotnet test tests/StoryPlatform.UnitTests
```

Toàn bộ phải pass. Không sửa kỳ vọng của test cũ. Nếu test cũ hỏng thì dừng và báo.

## Kiểm chứng sau deploy (Claude)

1. Theo dõi CloudWatch 24 giờ sau deploy, so với 3 ngày trước:
   - CPU ECS trung bình lúc rảnh (hiện khoảng 8%) và CPU RDS (hiện 4–7%);
   - log không có lỗi mới từ worker.
2. Tạo thử một truyện AI trên prod (bằng tài khoản của người dùng) và kiểm job được nhận trong vài giây. Nếu Google còn bị khóa, chỉ kiểm được job được nhận rồi lỗi, không kiểm được kết quả.
3. Chạy lại `load.py` và so request/giây cùng p95 với lần đo trước.

## Tài liệu cần cập nhật (Claude)

- `docs/MEDIA_PHASE5_IMAGE_TTS_API_GUIDE.md`, ở mục cấu hình worker media (`AI__MediaGeneration__...`): ghi hai khóa mới `MaxIdleDelaySeconds` (30) và `BackfillIntervalSeconds` (120), kèm cơ chế đánh thức khi lưu job.

## Ràng buộc

- Không thêm package. Nếu test cần `FakeTimeProvider` mà chưa có package `Microsoft.Extensions.TimeProvider.Testing`, tự viết lớp giả.
- Không đổi schema DB, route hay DTO.
- Không đọc, in hay chép `appsettings.*.json`, `.env` hoặc connection string.
- Không commit hay push. Người dùng tự commit.

## Ghi chú triển khai (2026-12-18)

- Codex hết hạn mức đến 06/01/2027. Người dùng cho phép Claude tự code spec này ("Cho phép, làm đi", 2026-12-18).
- Interceptor cũng xử lý `SaveChangesCanceled`: xóa cờ, không gọi `Notify()`.
- `RolePermissionMemoryCache` nhận `TimeProvider?` (null thì dùng đồng hồ hệ thống), để DI của Application vẫn dựng được khi chưa đăng ký `TimeProvider`.
- Gói truyện phụ huynh (`ParentStoryPackageProcessor`, chạy trong `ContentGenerationWorker`) cũng là `StoryGenerationJob`, nên được đánh thức như các job khác.
- Test nằm ở `tests/StoryPlatform.UnitTests/BackgroundServices/IdleWorkerWakeTests.cs` (IdleBackoff, tín hiệu, interceptor với SQLite, BackfillSchedule) và 4 test mới trong `PermissionServiceTests.cs`. Không test cũ nào phải sửa.

