# Kỳ báo cáo thiếu hoặc ngoài khoảng trả 400 thay vì 500

Ngày: 22/12/2026 · Phạm vi: Backend (Core API) · Không đổi API, DTO hay schema.

## 1. Lý do

Khi chạy kiểm thử credit/token trên local (22/12/2026), có hai API trả 500 "Đã xảy ra lỗi nội bộ trên máy chủ. Vui lòng thử lại sau." vì người gọi không gửi `periodStart` / `periodEnd`:

| API | Exception | Vị trí |
|---|---|---|
| `GET /api/v1/BusinessReport/admin/revenue` | `ArgumentOutOfRangeException` (Parameter 'months') | `CreatorFundCalculator.ShareByWindowAsync` dòng 63 |
| `GET /api/v1/CreatorStatistics/reading` | `ArgumentOutOfRangeException` (Parameter 't') | `VietnamTime.StartOfMonthUtc` ← `CreatorStatisticsService.GetValidReadsAsync` dòng 625 |

Nguyên nhân gốc:
- Các controller nhận `[FromQuery] DateTime periodStart, DateTime periodEnd` (kiểu không null). Khi thiếu tham số, model binding gán `default(DateTime)` = 01/01/0001.
- `ReportPeriod.Resolve` (trong `Features/BusinessReports/Services/RevenueStatisticsService.cs`) chỉ chặn trường hợp `PeriodEnd < PeriodStart`. Vì vậy kỳ 01/01/0001 đi tiếp vào service.
- Khi service lùi tháng hoặc đổi múi giờ, ngày vượt khỏi giới hạn của `DateTime` và gây exception.

Các API khác dùng chung `ReportPeriod.Resolve` (admin/accounts, admin/creators, thống kê kiểm duyệt, thống kê Admin qua `StatBuckets`...) không vỡ. Tuy vậy chúng trả 200 với số liệu vô nghĩa của ngày 01/01/0001.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Mọi API thống kê dùng `ReportPeriod.Resolve` trả 400 kèm message tiếng Việt rõ ràng khi kỳ báo cáo thiếu hoặc nằm ngoài khoảng hợp lệ.
- Sửa ở một chỗ chung.

**Không làm**
- Không đổi kiểu tham số controller sang `DateTime?`.
- Không thêm FluentValidation mới.
- Không đổi route, DTO hay message thành công.
- Không sửa `CreatorFundCalculator` hay `VietnamTime`. Khi kỳ đã được chặn từ đầu thì hai chỗ này không còn nhận ngày tràn.
- Không sửa `CreatorPayoutService` (có kiểm tra kỳ riêng, không dùng `ReportPeriod`).

**Phản mục tiêu** (coi là hỏng dù chạy được)
- Một kỳ hợp lệ đang dùng (ví dụ 01/11/2026–30/11/2026, hoặc kỳ 2 năm của `StatBuckets`) bị từ chối.
- Message lộ chi tiết kỹ thuật như stack trace hoặc tên exception.
- Thứ tự kiểm cũ thay đổi khiến test hiện có về "PeriodEnd không được trước PeriodStart." bị hỏng.

## 3. Phương án đã chọn

Thêm kiểm tra khoảng ngày vào đầu `ReportPeriod.Resolve`, trước kiểm tra `lastDay < from` đã có.

Phương án không chọn:
- Đổi controller sang `DateTime?` rồi kiểm null: phải sửa khoảng 13 action ở nhiều controller, mà ngày nhỏ (ví dụ `0001-01-02`) gửi tường minh vẫn gây tràn.
- Sửa riêng `CreatorFundCalculator` và `VietnamTime`: chỉ chữa triệu chứng ở hai chỗ, các API khác vẫn trả số liệu vô nghĩa.

## 4. Quy tắc nghiệp vụ

Trong `ReportPeriod.Resolve(periodStart, periodEnd)`, sau khi tính `from = periodStart.Date` và `lastDay = periodEnd.Date` (UTC như hiện tại):

1. Nếu `from < 2000-01-01` hoặc `lastDay < 2000-01-01` hoặc `from > 2100-12-31` hoặc `lastDay > 2100-12-31`:
   - ném `BadRequestException("Vui lòng chọn ngày bắt đầu và ngày kết thúc hợp lệ cho kỳ báo cáo (từ năm 2000 đến năm 2100).")`
   - Thiếu tham số (01/01/0001) rơi vào nhánh này.
2. Nếu `lastDay < from`: giữ nguyên `BadRequestException("PeriodEnd không được trước PeriodStart.")`.
3. Còn lại: trả `(from, lastDay.AddDays(1))` như cũ.

Khai báo hai mốc `2000-01-01` và `2100-12-31` (Kind = Utc) là hằng `private static readonly` trong `ReportPeriod`. Message viết đúng nguyên văn như trên.

`BadRequestException` đã được middleware chuyển thành HTTP 400 với message trong `ApiResponse`, nên không cần sửa controller.

## 5. File cần sửa

- Sửa: `src/Core/StoryPlatform.Application/Features/BusinessReports/Services/RevenueStatisticsService.cs`. Chỉ sửa lớp `ReportPeriod` ở cuối file.
- Thêm test: `tests/StoryPlatform.UnitTests/Features/BusinessReports/ReportPeriodTests.cs` (file mới, đặt cạnh các test BusinessReports hiện có).
- Thêm test vào file có sẵn:
  - `tests/StoryPlatform.UnitTests/Features/BusinessReports/RevenueStatisticsServiceTests.cs`
  - `tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`
  - `tests/StoryPlatform.IntegrationTests/Api/RevenueStatisticsApiTests.cs`

## 6. Trường hợp biên

| Đầu vào | Kết quả |
|---|---|
| Thiếu cả hai tham số (`default`) | 400, message ở mục 4 |
| Chỉ thiếu `periodEnd` (start 01/11/2026) | 400, message ở mục 4 (lastDay = 01/01/0001) |
| Chỉ thiếu `periodStart` | 400, message ở mục 4 |
| `0001-01-02` gửi tường minh | 400, message ở mục 4 |
| `2000-01-01` → `2000-01-01` | Hợp lệ, trả `(2000-01-01, 2000-01-02)` |
| `2100-12-31` → `2100-12-31` | Hợp lệ, `ToExclusive = 2101-01-01` |
| `2101-01-01` | 400, message ở mục 4 |
| End trước Start, cả hai trong khoảng | 400 "PeriodEnd không được trước PeriodStart." như cũ |
| Kỳ 01/11/2026–30/11/2026 | Như cũ |

## 7. Test cần viết (viết trước, chạy thấy fail rồi mới sửa)

`ReportPeriodTests` (xUnit, theo phong cách test hiện có của repo):
- `Resolve_DefaultDates_ThrowsBadRequestWithPeriodMessage`: `Resolve(default, default)` ném `BadRequestException` có `Message` đúng nguyên văn mục 4.
- `Resolve_MissingEnd_ThrowsBadRequest`: `Resolve(new DateTime(2026,11,1), default)`.
- `Resolve_DateBefore2000_ThrowsBadRequest`: `Resolve(new DateTime(1999,12,31), new DateTime(2026,1,1))`.
- `Resolve_DateAfter2100_ThrowsBadRequest`: `Resolve(new DateTime(2026,1,1), new DateTime(2101,1,1))`.
- `Resolve_BoundaryDates_AreAccepted`: `(2000-01-01, 2000-01-01)` trả `(2000-01-01, 2000-01-02)`, và `(2100-12-31, 2100-12-31)` trả `ToExclusive = 2101-01-01`.
- `Resolve_EndBeforeStart_KeepsExistingMessage`: message "PeriodEnd không được trước PeriodStart."
- `Resolve_ValidPeriod_IsUnchanged`: `(2026-11-01, 2026-11-30)` trả `(2026-11-01, 2026-12-01)`, Kind Utc.

Test hồi quy cho đúng hai lỗi đã gặp:
- `RevenueStatisticsServiceTests`: `GetAsync(default, default)` ném `BadRequestException`, không phải `ArgumentOutOfRangeException`.
- `CreatorStatisticsServiceTests`: `GetReadingAsync(creatorId, default, default, null)` ném `BadRequestException`.

Test tích hợp xác nhận mã HTTP:
- `RevenueStatisticsApiTests.Revenue_MissingPeriod_Returns400WithMessage`: gọi `/api/v1/BusinessReport/admin/revenue` không có tham số → 400 với message ở mục 4.
- Quyết định khi triển khai (22/12/2026): bản đầu của spec đặt test này ở `AdminStatisticsApiTests` (`/overview` thiếu `from`/`to`). Nhưng API đó đã kiểm `from`/`to` trước khi gọi `ReportPeriod` và trả 400 "Vui lòng cung cấp ngày bắt đầu và ngày kết thúc." nên không phải chỗ lỗi. Test được chuyển sang đúng API đã trả 500.

Lệnh chạy:
```
dotnet build
dotnet test tests/StoryPlatform.UnitTests
dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~RevenueStatisticsApiTests|FullyQualifiedName~AdminStatisticsApiTests"
```
Mọi test phải pass. Không sửa kỳ vọng của test cũ. Nếu test cũ hỏng thì dừng và báo.

## 8. Tài liệu cần cập nhật (Claude làm sau khi review)

- `docs/api/credit-token-impact-api-test-guide.html`, Task 8: đổi hai ca "Thiếu periodStart / periodEnd" từ "Hiện trả 500" sang 400 kèm message mới.

## 9. Ràng buộc

- Codex chỉ sửa các file ở mục 5.
- Không đọc hoặc in `appsettings.*.json`, `.env` hay connection string.
- Không commit, push hay tạo branch.
- Không đổi route, DTO, schema hay migration.
