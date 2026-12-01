# Thống kê Admin có bộ lọc — thiết kế Backend

Ngày: 2026-12-01 · Phần Frontend: `AI_Storytelling_Frontend/src/docs/superpowers/specs/2026-12-01-admin-statistics-ui-design.md`

## 1. Lý do

Số liệu thống kê cho Administrator đang rối và trùng:

- Trang **Tổng quan** và trang **Báo cáo nghiệp vụ** cùng hiện doanh thu, tài khoản mới và Creator, mỗi trang dùng một cách chọn kỳ khác nhau.
- Biểu đồ 6 tháng gọi `GET /BusinessReport/admin/revenue` 6 lần (mỗi tháng một lần).
- Chỉ lọc được theo tháng. Không lọc được theo gói, trạng thái, danh mục…, không xem được theo ngày/tuần, không so sánh với kỳ trước.
- Một số dữ liệu đã có nhưng chưa được hiện ở đâu: truyện tạo/duyệt/từ chối, lượt đọc hoàn thành, lượt AI theo nguồn.

Người dùng cần một trang thống kê **đầy đủ chi tiết** và **lọc được nhiều tiêu chí**, mỗi con số chỉ xuất hiện ở một nơi.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**

- 5 API mới, mỗi tab một API. Mỗi lần gọi trả đủ dữ liệu cho tab: chỉ số tổng, chuỗi số liệu theo thời gian, các bảng phân tách và (nếu bật) số của kỳ trước.
- Bộ lọc chung: khoảng ngày, đơn vị gộp (ngày/tuần/tháng), so sánh kỳ trước.
- Bộ lọc riêng từng tab (mục 5).

**Không làm**

- Không sửa hay xoá các API cũ `admin/revenue`, `admin/accounts`, `admin/creators`, `generate`, `publish`, `admin`, `admin/{id}`, `latest-published`. "Báo cáo đã lưu" và số liệu đã chụp trong đó giữ nguyên.
- Không xuất file (CSV/Excel).
- Không thêm bảng, migration hay job tổng hợp trước.
- Không thống kê chi phí AI hay lãi/lỗ.

**Phản mục tiêu (làm thế này là hỏng dù chạy được)**

- Cùng một chỉ số mà API mới tính khác API cũ, khi dùng cùng điều kiện lọc mặc định (xem mục 6, "Khớp số liệu cũ").
- Một tab phải gọi nhiều API, hoặc frontend phải tự ghép số kỳ trước.
- Lộ dữ liệu cá nhân của trẻ (tên, hồ sơ) trong API thống kê. API chỉ trả số đếm. Riêng bảng Creator được trả tên Creator, như API cũ.

## 3. Phương án đã chọn

| Phương án | Đánh đổi | Kết quả |
|---|---|---|
| **1. Mỗi tab một API, trả đủ dữ liệu cho tab** | Thêm 5 endpoint. Bù lại mỗi tab gọi một lần, bộ lọc gom một chỗ, dễ test. | **Chọn** |
| 2. Thêm tham số lọc vào API cũ, thêm API chuỗi thời gian | Mỗi tab gọi 2–3 lần, frontend tự ghép kỳ trước, dễ làm hỏng snapshot của Báo cáo đã lưu. | Bỏ |
| 3. Bảng tổng hợp theo ngày và job chạy nền | Nhanh khi dữ liệu lớn, nhưng thêm migration, job và việc tính lại. Quá nặng với quy mô đồ án. | Bỏ |

## 4. Hợp đồng API chung

Controller mới: `AdminStatisticsController` (route `api/v1/AdminStatistics`). Mọi action có `[HasPermission(Permissions.Admin.BusinessReportView)]`, cùng quyền với trang báo cáo hiện tại.

| Method | Route | Tab |
|---|---|---|
| GET | `/api/v1/AdminStatistics/revenue` | Doanh thu |
| GET | `/api/v1/AdminStatistics/users` | Người dùng |
| GET | `/api/v1/AdminStatistics/content` | Nội dung |
| GET | `/api/v1/AdminStatistics/creators` | Nhà sáng tạo |
| GET | `/api/v1/AdminStatistics/credits` | Lượt AI |

### 4.1 Tham số chung (query)

| Tham số | Kiểu | Mặc định | Quy tắc |
|---|---|---|---|
| `from` | `yyyy-MM-dd` | bắt buộc | Ngày đầu kỳ, tính trọn ngày UTC (dùng lại `ReportPeriod.Resolve`). |
| `to` | `yyyy-MM-dd` | bắt buộc | Ngày cuối kỳ, **tính cả ngày này**. `to < from` → 400 `"PeriodEnd không được trước PeriodStart."` (message cũ). |
| `groupBy` | `day` \| `week` \| `month` | tự chọn | Không gửi: kỳ ≤ 31 ngày → `day`; ≤ 182 ngày → `week`; dài hơn → `month`. |
| `compare` | bool | `false` | `true`: trả thêm số của kỳ trước. |

**Giới hạn**

- Kỳ dài tối đa **731 ngày**. Vượt quá → 400 `"Khoảng thời gian tối đa là 2 năm."`
- Số điểm trên biểu đồ tối đa **120**. Vượt quá (ví dụ `day` cho kỳ 1 năm) → 400 `"Khoảng thời gian quá dài để xem theo đơn vị này, hãy chọn tuần hoặc tháng."`
- Giá trị enum không hợp lệ → 400 theo cách validate hiện có của project.

**Kỳ trước**

Kỳ dài bằng kỳ đang xem, nằm ngay trước nó: `prevTo = from − 1 ngày`, `prevFrom = prevTo − (số ngày của kỳ − 1)`. Ví dụ kỳ 01/12–31/12 có kỳ trước là 31/10–30/11 (31 ngày), không phải "tháng trước theo lịch". Đây là cách tính được chọn để đơn giản và nhất quán. Kỳ trước dùng đúng bộ lọc riêng của tab như kỳ đang xem.

**Gộp theo thời gian (bucket)**

- `day`: mỗi ngày UTC là một điểm.
- `week`: tuần bắt đầu từ **thứ Hai**.
- `month`: tháng dương lịch.
- Điểm đầu và điểm cuối bị cắt theo `from` / `to`: `bucketStart = max(đầu tuần/tháng, from)`, `bucketEnd = min(cuối tuần/tháng, to)`.
- Trả **đủ mọi điểm** trong kỳ, kể cả điểm có giá trị 0, theo thứ tự thời gian.
- Chuỗi số liệu chỉ có cho kỳ đang xem. Kỳ trước chỉ có số tổng.

### 4.2 Khung phản hồi chung

Mọi API trả `ApiResponse<T>` như các controller khác. Các kiểu dùng chung:

```csharp
public class StatPeriodDto { DateTime From; DateTime To; }                    // To là ngày cuối, tính cả ngày đó
public class StatMetricDto { decimal Value; decimal? Previous; decimal? ChangePercent; }
public class StatSeriesPointDto { DateTime BucketStart; DateTime BucketEnd; Dictionary<string, decimal> Values; }
public class StatBreakdownRowDto { string Key; string Label; decimal Value; decimal? Share; }  // Share = Value / tổng nhóm, 0..1

public abstract class AdminStatisticsBaseDto
{
    StatPeriodDto Period; StatPeriodDto? PreviousPeriod; string GroupBy;      // "day" | "week" | "month"
    Dictionary<string, StatMetricDto> Summary;                                // khoá camelCase, liệt kê ở từng tab
    List<StatSeriesPointDto> Series;
}
```

- `Previous` và `ChangePercent` là null khi `compare=false`.
- `ChangePercent = (Value − Previous) / Previous × 100`, làm tròn 1 chữ số thập phân. **Null khi `Previous = 0`** (frontend hiện "mới").
- Số tiền là VND nguyên. Kiểu `decimal` chỉ để dùng chung một kiểu.
- `Summary` và `Series.Values` dùng **cùng tên khoá** cho cùng một chỉ số.

Từng tab kế thừa `AdminStatisticsBaseDto` và thêm các bảng riêng (mục 5).

**Danh sách lựa chọn cho bộ lọc.** Admin chỉ có quyền `report.business.view` có thể không gọi được API gói (`payment.manage`) hay API danh mục (quyền của Moderator). Vì vậy API thống kê tự trả danh sách lựa chọn, gồm cả mục đã ngừng dùng:

Hai danh sách dùng chung một dạng `StatOptionDto { id, name, type, isActive }`:

- Tab Doanh thu: `planOptions`, gồm mọi gói. `type` là `PlanType`.
- Tab Nội dung: `categoryOptions`, gồm mọi `ContentCategory`. `name` là `DisplayName`, `type` là `Group`.

Danh sách này không phụ thuộc bộ lọc.

## 5. Từng tab

### 5.1 Doanh thu — `GET /revenue`

**Bộ lọc riêng**

- `planIds` (int[], lặp tham số)
- `planTypes` (`Reading|Creative|AddOn|CreatorPack|Legacy`[])
- `statuses` (`Paid|Pending|Expired|MismatchAmount`[])
- `confirmation` (`all|auto|manual`, mặc định `all`)

**Quy tắc**

- Doanh thu luôn chỉ tính giao dịch `Paid`, theo `PaidAt`, như `RevenueStatisticsService`.
- Giao dịch chưa thanh toán (`Pending`, `Expired`, `MismatchAmount`) tính theo `CreatedAt`, như service cũ.
- `planIds` và `planTypes` lọc mọi giao dịch. Gửi cả hai thì giao dịch phải thoả cả hai.
- `statuses` chỉ ảnh hưởng tới số đếm giao dịch và bảng `byStatus`. Nếu `statuses` không có `Paid`:
  - `revenue`, `paidTransactions` và chuỗi doanh thu bằng 0;
  - phản hồi có `"revenueExcludedByStatusFilter": true` để frontend giải thích.
- `confirmation=manual`: giao dịch Paid có audit `PaymentMarkedPaidManually`. `auto`: phần còn lại. Bộ lọc này chỉ áp cho giao dịch Paid.

**Summary**

- `revenue`
- `paidTransactions`
- `pendingTransactions`
- `expiredTransactions`
- `mismatchTransactions`
- `averageOrderValue` (= revenue / paidTransactions, 0 nếu không có)
- `buyingParents`
- `repeatBuyingParents`
- `manualPaidRevenue`
- `creatorFund`

Định nghĩa người mua, người mua lại và quỹ Creator giữ nguyên như service cũ.

**Series:** `revenue`, `paidTransactions`.

**Bảng phân tách:** `byPlan`, `byPlanType` (luôn đủ các loại gói đang bán, như service cũ), `byStatus`, `byConfirmation`.

### 5.2 Người dùng — `GET /users`

Người dùng ở đây là tài khoản phụ huynh (role `User`), như service cũ.

**Bộ lọc riêng**

- `accountStatuses` (`Registered|Active|PasswordResetPending|Suspended|AwaitingApproval`[]) — lọc theo trạng thái **hiện tại** của tài khoản.
- `purchase` (`all|buyer|nonBuyer`) — `buyer` là tài khoản có ít nhất một giao dịch Paid của gói dành cho phụ huynh, tính đến cuối kỳ.

**Summary**

- `totalAccounts` — tạo trước cuối kỳ và thoả bộ lọc.
- `newAccounts`
- `activeAccounts` — định nghĩa "hoạt động" như service cũ.
- `suspendedAccounts`
- `childProfiles`
- `buyers`
- `conversionRate` — buyers / totalAccounts × 100, 1 chữ số thập phân.

**Series:** `newAccounts`, `activeAccounts`. "Hoạt động" tính riêng cho từng điểm của biểu đồ.

**Bảng phân tách:** `byStatus`, `byPurchase` (buyer / nonBuyer).

### 5.3 Nội dung — `GET /content`

**Bộ lọc riêng**

- `storyStatuses` (`draft|inReview|approved|rejected`[]). Đây là nhóm trạng thái, không phải enum gốc:
  - `draft` = `Draft`
  - `inReview` = `OutlineReview`, `ContentReview`, `MediaReview`
  - `approved` = `Approved`, `MediaProcessing`, `Ready` (giống `ApprovedOrPastStatuses`)
  - `rejected` = `Rejected`

  Không gửi tham số này thì tính mọi truyện được tạo trong kỳ. `storiesCreated` luôn là tổng các truyện thoả bộ lọc.
- `categoryIds` (int[], theo `StoryCategory.ContentCategoryId`)
- `sources` (`Ai|Manual`[])
- `scopes` (`Parent|Creator`[])

**Quy tắc**

- Truyện được tính theo `CreatedAt` nằm trong kỳ, trạng thái lấy theo **hiện tại**. Cách này giống `BusinessReportService`.
- Truyện có nhiều danh mục được đếm trong mỗi danh mục của nó. Vì vậy tổng của bảng `byCategory` có thể lớn hơn `storiesCreated`, và `Share` tính trên tổng truyện chứ không phải tổng các dòng.
- Lượt đọc hoàn thành là `ReadingSession` có `Status = Completed`, tính theo `CompletedAt`, và truyện của phiên đọc phải thoả bộ lọc `categoryIds`, `sources`, `scopes`. Bộ lọc `storyStatuses` không áp cho lượt đọc.

**Summary:** `storiesCreated`, `storiesInReview`, `storiesApproved`, `storiesRejected`, `approvalRate` (approved / (approved + rejected) × 100), `readingSessionsCompleted`.

**Series:** `storiesCreated`, `storiesApproved`, `readingSessionsCompleted`.

**Bảng phân tách:**

- `byCategory` (Label = `ContentCategory.DisplayName`)
- `bySource`
- `byScope`
- `byStatusGroup`
- `topStories` — 10 truyện có nhiều lượt đọc hoàn thành nhất trong kỳ, gồm `storyId`, `title`, `source`, `scope`, `completedReadings`.

### 5.4 Nhà sáng tạo — `GET /creators`

**Bộ lọc riêng**

- `tiers` (`Standard|Partner`[], theo enum `CreatorTier`; frontend hiện `Standard` là "Creator", `Partner` là "Đối tác")
- `statuses` (trạng thái tài khoản Creator[])
- `search` (chứa trong `username` hoặc `fullName`, không phân biệt hoa thường)
- `sortBy` (`validReads|estimatedEarnings|views|storiesCreated|favorites`, mặc định `validReads`)
- `sortDir` (`desc|asc`, mặc định `desc`)
- `pageIndex` (mặc định 1)
- `pageSize` (mặc định 20, tối đa 100)

**Quy tắc**

- Dùng lại logic tính từng Creator của `CreatorStatisticsService.GetAdminOverviewAsync`. Tách phần tính thành một hàm dùng chung, không viết lại công thức.
- Thu nhập dự kiến vẫn chia quỹ của **cả kỳ** cho **mọi** Creator theo lượt đọc hợp lệ, rồi mới lọc. Lọc chỉ để xem, không làm đổi số tiền của từng Creator.
- Summary tính trên các Creator thoả bộ lọc. `search` và phân trang **không** ảnh hưởng tới summary.
- Chuỗi số liệu cũng tính trên các Creator thoả `tiers` và `statuses`.
- Hai số chụp tại thời điểm xem, không theo kỳ: `activeCreators` và `favorites`. Hai số này có `Previous = null` kể cả khi `compare=true`.

**Summary:**

- `totalCreators`
- `activeCreators`
- `partnerCreators`
- `creatorsWithActivity`
- `storiesCreated`
- `publishedStories`
- `views`
- `favorites`
- `validReads`
- `estimatedEarnings`
- `creatorFund`

**Series:** `storiesCreated`, `validReads`, `views`. Không có chuỗi thu nhập, vì quỹ chỉ chia theo cả kỳ.

**Bảng:**

- `creators`: `PagedResult<AdminCreatorStatisticsRowDto>`, dùng lại DTO dòng cũ.
- `byTier`

### 5.5 Lượt AI — `GET /credits`

**Bộ lọc riêng:** `sources` (`CreditSource`[]).

**Quy tắc**

- Chỉ tính lượt AI (`CreditType.AI`), như service cũ.
- Lượt cấp: `CreditLot` theo `CreatedAt`.
- Lượt dùng: `CreditUsage` có `Reason != PublicSubmission` và `RefundedAt == null`, theo `CreatedAt`.
- `sources` lọc lượt cấp theo `CreditLot.Source`, và lọc lượt dùng theo `Source` của lot mà lượt dùng trừ vào (`CreditUsage.LotId`).

**Summary:** `granted`, `used`, `refunded` (lượt dùng có `RefundedAt` trong kỳ), `usageRate` (used / granted × 100; nếu granted = 0 thì `Value = 0`, `ChangePercent = null`, và frontend hiện "—").

**Series:** `granted`, `used`.

**Bảng phân tách:** `grantedBySource`, `usedBySource`. Label lấy tên enum, frontend tự dịch.

## 6. Ràng buộc và quy tắc chung

- **Khớp số liệu cũ.** Với bộ lọc mặc định, kỳ trọn tháng và `compare=false`, các số sau phải bằng đúng số của API cũ cho cùng kỳ:

  | API mới | API cũ |
  |---|---|
  | `revenue`, `paidTransactions`, `buyingParents`, `repeatBuyingParents`, `creatorFund` | `admin/revenue` |
  | `totalAccounts`, `newAccounts`, `activeAccounts`, `suspendedAccounts`, `childProfiles` | `admin/accounts` |
  | summary của tab Nhà sáng tạo | `admin/creators` |
  | `granted`, `used` | `CreditsGranted`, `CreditsUsed` của `admin/revenue` |

  Viết test so khớp cho các cặp này.
- **Ngoại lệ có chủ đích.** `storiesCreated` mặc định gồm cả truyện thủ công, nên khác `StoriesGenerated` của báo cáo đã lưu (báo cáo đó chỉ đếm truyện AI). Lọc `sources=Ai` thì phải khớp.
- **Truy vấn.** Ưu tiên tổng hợp trong DB qua `IGenericRepository<T>.Query()` (`GroupBy`, `Count`, `Sum`). Cách tải danh sách đã lọc bằng `FindAsync` rồi gộp trong bộ nhớ như các service cũ vẫn chấp nhận được. Tránh truy vấn N+1 theo từng điểm biểu đồ: mỗi bảng chỉ truy vấn một lần cho cả kỳ (và một lần cho kỳ trước), rồi chia vào các điểm.
- **Múi giờ.** Ngày và điểm biểu đồ tính theo UTC, đúng như `ReportPeriod` hiện tại.
- **Cấu trúc code.** Đặt trong `Application/Features/AdminStatistics/`:
  - `DTOs/AdminStatisticsDtos.cs`
  - `Interfaces/IAdminStatisticsService.cs`
  - `Services/AdminStatisticsService*.cs` — được tách theo tab, kiểu `partial` như `EventParticipationService.*.cs`.
  - `StatBuckets.cs` — hàm thuần: chia điểm, tính kỳ trước, tính % thay đổi.

  Đăng ký trong `DependencyInjection.cs`.
- **Phân quyền.** Thêm 5 route mới vào `tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json`.

## 7. File cần sửa

**Tạo mới**

- `src/Core/StoryPlatform.Api/Controllers/AdminStatisticsController.cs`
- `src/Core/StoryPlatform.Application/Features/AdminStatistics/` (các file ở mục 6)
- `tests/StoryPlatform.UnitTests/Features/AdminStatistics/` (các file test ở mục 9)
- `tests/StoryPlatform.IntegrationTests/Api/AdminStatisticsApiTests.cs`

**Sửa**

- `src/Core/StoryPlatform.Application/DependencyInjection.cs` — đăng ký service.
- `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs` — tách phần tính từng Creator thành hàm dùng chung. `GetAdminOverviewAsync` giữ nguyên kết quả.
- `tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json`

## 8. Trường hợp biên

- Kỳ 1 ngày: `groupBy` tự chọn `day`, có 1 điểm.
- `from` rơi vào giữa tuần hoặc giữa tháng: điểm đầu bị cắt (mục 4.1).
- Kỳ không có dữ liệu: mọi số bằng 0, vẫn đủ các điểm. Các tỉ lệ (`averageOrderValue`, `conversionRate`, `approvalRate`) trả 0. Riêng `usageRate` được frontend hiện "—" khi `granted = 0`.
- `compare=true` và kỳ trước bằng 0: `ChangePercent = null`.
- Bộ lọc chứa id không tồn tại (`planIds=999`): trả số 0, không báo lỗi.
- Lọc mảng rỗng hoặc không gửi: coi như không lọc.
- Kỳ trong tương lai: hợp lệ, trả 0.
- `pageIndex` vượt quá số trang: trả danh sách rỗng, `TotalCount` vẫn đúng.
- Tài khoản và truyện đã xoá mềm: bị query filter ẩn, không đếm, như service cũ.

## 9. Test cần viết

**Unit** (`StatBuckets`)

- Chia điểm `day`, `week`, `month`: cắt đầu và cuối, tuần bắt đầu thứ Hai, có điểm giá trị 0.
- Tự chọn `groupBy` ở các mốc 31/32 ngày và 182/183 ngày.
- Lỗi khi kỳ quá 731 ngày, khi quá 120 điểm, khi `to < from`.
- Tính kỳ trước. `ChangePercent` khi Previous = 0, khi tăng và khi giảm.

**Unit** (từng tab, dữ liệu in-memory như `RevenueStatisticsServiceTests`)

- Doanh thu: lọc theo gói, loại gói, `confirmation`; `statuses` không có `Paid` thì doanh thu bằng 0 kèm cờ báo; `byPlanType` đủ loại gói.
- Người dùng: lọc theo trạng thái và `purchase`; `conversionRate`.
- Nội dung: nhóm trạng thái; truyện nhiều danh mục; lượt đọc không chịu bộ lọc `storyStatuses`; `topStories` tối đa 10.
- Nhà sáng tạo: lọc không đổi thu nhập dự kiến từng người; `search` không đổi summary; phân trang; sắp xếp.
- Lượt AI: lọc nguồn áp cho cả lượt cấp lẫn lượt dùng (qua lot); lượt đã hoàn không tính là đã dùng.
- Khớp số liệu cũ (mục 6) cho cả 4 cặp.

**Integration** (`AdminStatisticsApiTests`)

- Admin có quyền gọi được cả 5 API (200).
- Moderator, Creator, phụ huynh và người không có token bị từ chối (403/401).
- Tham số sai (400) trả đúng message.
- Snapshot phân quyền cập nhật.

## 10. Tài liệu cần cập nhật

- `docs/API_FRONTEND_ACTOR_FLOWS.md`: thêm 5 API vào luồng Administrator.
- Hướng dẫn test API (`docs/api/admin-statistics-api-test-guide.html`) dựng từ template theo mục 13 của `CLAUDE.md`. Claude viết sau khi code xong.

## 11. Quyết định của Claude (người dùng chưa duyệt riêng)

- Route và tên controller `AdminStatistics`. Dùng chung quyền `report.business.view`.
- Kỳ trước là đoạn liền trước cùng độ dài, không theo tháng dương lịch.
- Ngưỡng tự chọn `groupBy` (31 / 182 ngày), giới hạn 731 ngày và 120 điểm.
- Ngày tính theo UTC, giữ như hệ thống hiện tại (với giờ Việt Nam, một ngày UTC bắt đầu lúc 7 giờ sáng).
- Bộ lọc trạng thái doanh thu không làm doanh thu tính cả giao dịch chưa thanh toán.
- Nội dung đếm cả truyện thủ công theo mặc định.
