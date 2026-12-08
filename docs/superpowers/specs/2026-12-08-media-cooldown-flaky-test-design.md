# Sửa test flaky `MediaProviderCooldownTests`

Ngày: 2026-12-08 · Trạng thái: người dùng yêu cầu sửa ("sửa test MediaProviderCooldownTests bị flaky đi")

## Lý do

Run "Deploy Core API" 47869633778 (lần chạy 1, ngày 2026-12-07) fail ở đúng 1/6070 test:

```
MediaProviderCooldownTests.Worker_already_waiting_for_a_rate_token_rechecks_shared_cooldown
Assert.Throws() Failure: Expected TransientMediaGenerationException, Actual System.TimeoutException
```

Chạy lại cùng commit thì pass. Code của PR không liên quan đến media.

Nguyên nhân:

- Test tạo `MediaBranchProviderGate` **không truyền clock**, nên gate dùng `TimeProvider.System`.
- `MediaRequestRateLimiter` luôn dùng `DateTime.UtcNow` và `Task.Delay` thật. Với `BurstSize = 1, RequestsPerMinute = 60`, request thứ hai phải chờ khoảng 1 giây thật mới lấy được token.
- Test cho request thứ hai `WaitAsync(TimeSpan.FromSeconds(5))`. CI chạy song song khoảng 6000 test (có test tự chờ hơn 30 giây), thread pool bị nghẽn. Continuation của `Task.Delay` vì thế có thể trễ hơn 4 giây, vượt ngân sách 5 giây.
- Rủi ro phụ: cooldown mặc định là `QuotaRetryBaseDelaySeconds = 15` giây thật. Chỉ cần nới timeout mà không nới cooldown thì nếu bị trễ hơn 15 giây, cooldown hết hạn, request thứ hai gọi được provider và test fail theo kiểu khác.

`Cancellation_while_waiting_for_rate_token_never_calls_provider` cũng dùng thời gian thật (hủy sau 50 ms, token kế tiếp sau 60 giây), nhưng biên an toàn rất rộng nên không cần sửa.

## Mục tiêu

- Test `Worker_already_waiting_for_a_rate_token_rechecks_shared_cooldown` không còn fail vì máy CI chậm, nhưng vẫn kiểm đúng hành vi: worker đang chờ token phải kiểm tra lại cooldown chung và không gọi provider.

## Không làm

- Không sửa code production (`MediaBranchProviderGate`, `MediaRequestRateLimiter`). Muốn inject `TimeProvider` vào limiter thì phải đổi production code và có thể cần thêm package; việc đó không cần thiết để hết flaky.
- Không đổi các test khác trong file, ngoài việc cả class được chạy tuần tự (xem dưới).

## Phản mục tiêu

- Không xóa test, không đánh `Skip`, không nới assertion (vẫn phải là `MEDIA_PROVIDER_COOLDOWN` và `calls == 1`).

## Phương án

Chỉ sửa `tests/StoryPlatform.UnitTests/Infrastructure/AI/MediaProviderCooldownTests.cs`:

1. **Chạy class tuần tự với các test khác**, giống tiền lệ `AICredentialEnvironmentCollection` trong `AIServiceCredentialConfigurationTests.cs`:
   - Thêm `[CollectionDefinition("Media provider real-time gate", DisableParallelization = true)] public sealed class MediaProviderRealTimeGateCollection;` trong cùng file.
   - Gắn `[Collection("Media provider real-time gate")]` lên `MediaProviderCooldownTests`.
   - Cả class chạy dưới 2 giây nên không làm CI chậm đáng kể.
2. **Trong `Worker_already_waiting_for_a_rate_token_rechecks_shared_cooldown`:**
   - Options thêm `QuotaRetryBaseDelaySeconds = 300` và `QuotaRetryMaxDelaySeconds = 300`. Cooldown dài 5 phút nên không thể hết hạn trước khi worker thứ hai kiểm tra lại.
   - Đổi `second.WaitAsync(TimeSpan.FromSeconds(5))` thành `TimeSpan.FromSeconds(30)`.
   - Giữ `BurstSize = 1, RequestsPerMinute = 60` và giữ nguyên các assertion.

## Trường hợp biên

- Trên máy bình thường, test vẫn kết thúc sau khoảng 1 giây. Timeout 30 giây chỉ có tác dụng khi máy bị nghẽn.
- Thời gian chờ token (1 giây) được giữ nguyên để test vẫn đi qua nhánh "đang chờ token rồi kiểm tra lại". Không giảm số này: nếu token tới trước khi catch của request đầu kịp đặt cooldown, test sẽ sai theo kiểu khác.

## Test

- `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~MediaProviderCooldownTests"` pass.
- Chạy filter trên 10 lần liên tiếp, đều pass.
- `dotnet test tests/StoryPlatform.UnitTests` pass toàn bộ.
- Không có bước "viết test fail trước" vì đây là sửa test flaky, không phải thêm hành vi.

## Tài liệu

Không cần.
