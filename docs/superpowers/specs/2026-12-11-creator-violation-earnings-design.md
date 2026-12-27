# Thu nhập Creator khi truyện bị xử lý báo cáo — Thiết kế

Ngày: 2026-12-11
Phạm vi: Backend (`AI_Storytelling_Backend`) và Frontend (`AI_Storytelling_Frontend/src`)

## 1. Lý do

Thu nhập của Creator là phần chia từ quỹ: `quỹ × lượt đọc hợp lệ của mình ÷ tổng lượt hợp lệ của mọi Creator`, làm tròn xuống (`CreatorStatisticsService.Share`). Khi xử lý báo cáo truyện, Moderator có hai mức:

| Quyết định | Ý muốn của sản phẩm |
|---|---|
| Yêu cầu chỉnh sửa & gửi lại (`RequestEditAndResubmit`) | **Không** trừ thu nhập |
| Gỡ & khóa (`RemoveAndLock`, lý do `SafetyConcern` / `Copyright` / `Inappropriate`) | **Trừ** thu nhập: mất toàn bộ lượt hợp lệ của tháng bị gỡ (giữ như hiện tại) |

Khi rà code, nhóm thấy hai vấn đề.

**Vấn đề 1: "Yêu cầu chỉnh sửa" vẫn có thể làm mất tiền.** `ContentReportReviewService.DecideRequestEditAsync` chỉ đặt `IsPublished = false`, không có `ArchivedAt`. Khi `ArchivedAt == null`, `WasPublishedAt` trả về giá trị `IsPublished` **hiện tại** chứ không xét trạng thái lúc trẻ đọc. Vì vậy, trong lúc truyện chờ sửa, mọi lượt hợp lệ của truyện trong tháng (kể cả lượt trước khi bị báo cáo) bị tính bằng 0. Nếu kỳ được chốt đúng lúc đó, các lượt này mất vĩnh viễn. Creator tự xin gỡ truyện (`CreatorPublicationService`, duyệt `PublicStoryRemoval`) cũng gặp lỗi này: họ mất cả tháng dù không vi phạm.

**Vấn đề 2: Creator không thấy phần bị trừ.** `CreatorRevenueStatisticsDto` và tab Thu nhập không có thông tin gì về lượt hay tiền bị loại do vi phạm. Truyện bị gỡ trong kỳ biến mất khỏi bảng "Theo từng truyện". Creator chỉ thấy thu nhập giảm mà không biết vì sao.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Truyện bị gỡ khỏi thư viện mà **không** bị gỡ & khóa (yêu cầu chỉnh sửa, Creator tự gỡ) vẫn giữ các lượt hợp lệ hoàn thành **trước** thời điểm gỡ.
- API thu nhập của Creator trả thêm số lượt bị loại và số tiền ước tính bị mất do vi phạm, tổng và theo từng truyện.
- Tab Thu nhập hiện rõ phần bị trừ do vi phạm và giữ truyện bị gỡ trong bảng kèm nhãn.

**Không làm**
- Không đổi luật phạt của gỡ & khóa: vẫn mất toàn bộ lượt hợp lệ của tháng bị gỡ, kỳ đã chốt trước đó không bị thu hồi.
- Không phân mức phạt theo lý do gỡ (ba lý do vẫn như nhau).
- Không thêm bút toán âm vào `CreatorBalanceEntry`. Không đổi `CreatorBalanceEntryType`.
- Không tính lại các kỳ đã chốt trước khi triển khai.
- Không đổi màn của Admin (thống kê Creator, chốt kỳ, báo cáo kinh doanh), `GetPeriodEarningsAsync` / `CreatorPeriodEarningsDto` (trừ thay đổi gián tiếp ở mục 4.1 qua `WasPublishedAt`), hay tiêu chí Partner `no_violation_removals`.
- Không trả lại `creatorFundVnd` hay tổng lượt của mọi Creator cho Creator (xem spec `2026-12-09-hide-creator-fund-from-creators-design.md`).
- Không đổi Mobile.

**Phản mục tiêu** (làm thế này là sai dù chạy được)
- Trừ `ForfeitedEarningsVnd` khỏi `EstimatedEarningsVnd`. Phần bị loại vốn chưa bao giờ được cộng, trừ thêm là trừ hai lần.
- Coi mọi truyện `IsPublished == false` có `UnpublishedAt` là "đã xuất bản" khi chưa có `PublishedAt`, tức là tính lượt cho bản nháp.
- Hiện phần bị trừ chỉ ở giao diện bằng cách tự tính phía client.
- Đổi giá trị `EstimatedEarningsVnd` / `ClosedEarningsVnd` của truyện **không** liên quan tới thay đổi này.

## 3. Phương án đã chọn

### 3.1 Mốc "rời thư viện không bị khóa": cột mới `Story.UnpublishedAt`

Thêm `DateTime? UnpublishedAt` (UTC) vào entity `Story`. Đây là thời điểm truyện đang xuất bản bị đưa khỏi thư viện mà **không** bị gỡ & khóa.

Phương án khác đã cân nhắc: suy mốc từ `ModerationItem.DecidedAt` / `RemovedAt`. Không chọn, vì phải tra nhiều loại mục kiểm duyệt cho mỗi truyện ở mỗi lần tính, dễ sai khi có nhiều mục chồng nhau. Một cột trên `Story` rõ ràng và rẻ hơn.

### 3.2 Phần bị loại do vi phạm: so với một lần tính "giả sử không bị phạt"

Lượt bị loại của một truyện = số lượt hợp lệ của truyện đó khi tính **như thể truyện chỉ bị gỡ bình thường** (giữ lượt trước `ArchivedAt`), trừ đi số lượt hợp lệ thật của truyện. Tiền ước tính bị mất = số lượt bị loại × giá trị trung bình một lượt hợp lệ của kỳ tương ứng.

Cách này dùng lại đúng bộ lọc lượt hợp lệ (thời gian đọc tối thiểu, đọc đủ trang, các giới hạn theo trẻ/ngày/gia đình) nên con số khớp với luật đang áp dụng.

## 4. Quy tắc nghiệp vụ

### 4.1 Ghi và xóa `UnpublishedAt`

| Nơi | Điều kiện | Hành động |
|---|---|---|
| `ContentReportReviewService.DecideRequestEditAsync` | `unpublishedNow == true` (truyện đang xuất bản) | `story.UnpublishedAt = now` (cùng `now` đã dùng cho `DecidedAt`) |
| `CreatorPublicationService` (duyệt yêu cầu gỡ `PublicStoryRemoval`, nhánh `input.Approve`) | luôn, vì nhánh này đã kiểm `story.IsPublished` | `story.UnpublishedAt = <cùng thời điểm gán cho item.RemovedAt>` |
| `PublicStoryReviewService.Decision` nhánh `publish` (đặt `IsPublished = true`) | luôn | `story.UnpublishedAt = null` |
| `StoryService` chỗ đặt `story.IsPublished = true` (khoảng dòng 382) | luôn | `story.UnpublishedAt = null` |
| Gỡ & khóa (`DecideRemoveAndLockAsync`, `PublicStoryReviewService` nhánh `RemoveAndLock`, `ExistingStoryService` đặt `SafetyConcern`) | — | **Không** đụng `UnpublishedAt`. `ArchivedAt` được ưu tiên ở 4.2 |

Nếu truyện đã không còn xuất bản (`unpublishedNow == false`) thì không ghi đè `UnpublishedAt` cũ.

### 4.2 `WasPublishedAt` mới

Thứ tự kiểm tra (`readAt` = `CompletedAt` của phiên):

1. `PublishedAt == null` hoặc `readAt < PublishedAt` hoặc (`Status == Rejected` **và** `ArchivedAt == null`) → **không tính**.
   *Quyết định bổ sung khi review (2026-12-11):* gỡ & khóa (`DecideRemoveAndLockAsync`, `PublicStoryReviewService` nhánh `RemoveAndLock`) luôn đặt `Status = Rejected` cùng `ArchivedAt`. Code cũ loại mọi truyện `Rejected` ngay ở bước này nên luật "gỡ sau kỳ vẫn giữ lượt của kỳ" ở bước 2 không bao giờ chạy với dữ liệu thật, và phần bị loại ở 4.3 luôn bằng 0. Từ nay truyện `Rejected` **có** `ArchivedAt` đi tiếp sang bước 2. Truyện `Rejected` không có `ArchivedAt` (bị từ chối khi duyệt) vẫn không được tính.
2. `ArchivedAt != null` → giữ **nguyên** logic hiện tại: gỡ vì vi phạm (`ArchivedReason != SupervisorPreference`) trong cửa sổ `[from, toExclusive)` thì không tính, ngược lại tính nếu `readAt < ArchivedAt`.
   *Cập nhật 27/12/2026:* bỏ cửa sổ `[from, toExclusive)`. Gỡ vì vi phạm loại mọi lượt từ đầu tháng bị gỡ theo giờ Việt Nam. Xem `2026-12-27-violation-removal-month-scope-design.md`.
3. `IsPublished == true` → **tính**.
4. `UnpublishedAt != null` → **tính** nếu `readAt < UnpublishedAt`.
5. Còn lại → **không tính** (giữ nguyên, ví dụ truyện cũ không có mốc).

Thêm tham số `bool ignoreViolationRemoval` (mặc định `false`) cho `WasPublishedAt` và `GetValidReadsAsync`. Khi `true`, bước 2 bỏ nhánh "gỡ vì vi phạm trong cửa sổ" và luôn dùng `readAt < ArchivedAt`. Tham số này chỉ dùng cho phép tính ở 4.3, không dùng khi chốt kỳ hay tính thu nhập thật.

### 4.3 Tính phần bị loại cho `GetRevenueAsync`

Trong `CalculateCreatorEarningsAsync` (hoặc hàm phụ gọi từ `GetRevenueAsync`), với cùng `readStart` / `readEndExclusive`:

1. `actualReads` = danh sách lượt hợp lệ hiện có.
2. `hypotheticalReads` = `GetValidReadsAsync(..., ignoreViolationRemoval: true)`.
3. Truyện bị phạt của Creator: truyện của mình có `ArchivedAt != null` và `ArchivedReason != SupervisorPreference`.
4. Với mỗi truyện bị phạt và mỗi đoạn thời gian (mỗi kỳ đã chốt chạm khoảng xem, phần giao với khoảng xem; và đoạn chưa chốt `unclosedStart..cappedEnd`):
   - `forfeitedReads = max(0, đếm hypotheticalReads của truyện trong đoạn − đếm actualReads của truyện trong đoạn)`.
   - Đoạn đã chốt: `forfeitedVnd = Share(forfeitedReads, period.CreatorFundVnd, period.TotalValidReads)`.
   - Đoạn chưa chốt: `forfeitedVnd = Share(forfeitedReads, unclosedFund, unclosedReads.Count)` (cùng `unclosedReads` dùng cho ước tính hiện tại).
   - `Share` trả 0 khi mẫu số bằng 0. Chấp nhận trường hợp này (xem mục 5).
5. Cộng theo truyện, rồi cộng thành tổng của Creator. Khi gọi với `storyId`, tổng chỉ tính truyện đó.

`hypotheticalReads` chỉ để báo cáo. Không dùng nó để tính `EstimatedEarningsVnd`, `ClosedEarningsVnd`, `UnclosedEstimatedEarningsVnd` hay `MyValidReads`.

### 4.4 Hợp đồng API (`GET` thống kê thu nhập của Creator, `CreatorRevenueStatisticsDto`)

Thêm vào `CreatorRevenueStatisticsDto`:

| Trường | Kiểu | Ý nghĩa |
|---|---|---|
| `ForfeitedValidReads` | `int` | Tổng lượt hợp lệ bị loại do truyện bị gỡ & khóa trong khoảng xem |
| `ForfeitedEarningsVnd` | `long` | Ước tính số tiền lẽ ra nhận được từ các lượt đó. **Không** bị trừ thêm vào `EstimatedEarningsVnd` |

Thêm vào `CreatorStoryRevenueDto`:

| Trường | Kiểu | Ý nghĩa |
|---|---|---|
| `ForfeitedValidReads` | `int` | Như trên, cho một truyện |
| `ForfeitedEarningsVnd` | `long` | Như trên, cho một truyện |
| `RemovedForViolationAt` | `DateTime?` | `ArchivedAt` khi truyện bị gỡ vì vi phạm, ngược lại `null` |
| `ArchivedReason` | `ArchivedReason?` (JSON là chuỗi tên enum như các DTO khác) | Lý do gỡ khi `RemovedForViolationAt != null`, ngược lại `null` |

Danh sách `Stories`: ngoài các dòng hiện có, thêm truyện của Creator có `ForfeitedValidReads > 0` trong khoảng xem (khi có `storyId` thì chỉ truyện đó). Dòng này có `ValidReads = 0` và `EstimatedEarningsVnd` tính như hiện tại (thường bằng 0).

## 5. Trường hợp biên

| Tình huống | Kết quả mong đợi |
|---|---|
| Truyện bị yêu cầu chỉnh sửa ngày 10, kỳ chốt ngày 25 khi chưa sửa xong | Lượt hoàn thành trước ngày 10 **được** tính và cộng vào số dư khi chốt |
| Như trên, Creator sửa và được duyệt lại ngày 15 | `UnpublishedAt = null`. Lượt trước ngày 10 và sau ngày 15 đều được tính. `PublishedAt` không đổi |
| Phiên bắt đầu trước lúc gỡ tạm, hoàn thành sau | Không tính (xét theo `CompletedAt`) |
| Yêu cầu chỉnh sửa, rồi sau đó bị gỡ & khóa trong cùng tháng | Áp luật gỡ & khóa: mất cả tháng. Phần này hiện trong `Forfeited*` |
| Gỡ & khóa ở tháng sau tháng đang xem | Tháng đang xem giữ nguyên lượt, `Forfeited* = 0` (truyện có `Status = Rejected` + `ArchivedAt` như dữ liệu thật) |
| Gỡ & khóa ngày 2/12, kỳ tháng 11 chưa chốt | Lượt tháng 11 vẫn được tính khi chốt kỳ tháng 11; tháng 12 mất hết |
| Gỡ & khóa trong tháng đang xem nhưng kỳ đó đã chốt trước lúc gỡ | Số dư đã cộng không bị thu hồi. `ClosedEarningsVnd` giữ nguyên. Lượt tính lại của truyện trong kỳ đó là 0 nên có `Forfeited*` > 0 (ước tính), bảng theo truyện có thể chia lại tiền đã chốt cho truyện khác (hành vi hiện có, không sửa ở spec này) |
| Creator tự xin gỡ truyện, Moderator duyệt | Giữ lượt trước lúc gỡ, không có `Forfeited*` |
| Truyện cũ đang ẩn chờ sửa trước khi triển khai (`UnpublishedAt == null`) | Hành vi cũ: không tính cho tới khi được duyệt lại. Không backfill (xem mục 8) |
| Mọi lượt của đoạn chưa chốt đều bị loại (`unclosedReads.Count == 0`) | `ForfeitedValidReads > 0`, `ForfeitedEarningsVnd = 0`. Chấp nhận |
| Phụ huynh gỡ (`SupervisorPreference`) | Không phải vi phạm. Không có `Forfeited*` (giữ nguyên) |
| Truyện Parent scope | Không liên quan (chỉ truyện `StoryScope.Creator` được tính) |

## 6. File cần sửa

### Backend (`AI_Storytelling_Backend`)
- `src/Core/StoryPlatform.Domain/Entities/Story.cs`: thêm `UnpublishedAt`.
- `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/StoryConfiguration.cs`: chỉ thêm cấu hình nếu file đang khai báo tường minh các cột thời gian tương tự. Cột cho phép null, không index.
- `src/Core/StoryPlatform.Infrastructure/Migrations/`: migration mới `AddStoryUnpublishedAt` (tạo bằng `dotnet ef migrations add`, kèm cập nhật `ApplicationDbContextModelSnapshot.cs`). Chỉ thêm cột, không backfill.
- `src/Core/StoryPlatform.Application/Features/ContentReports/Services/ContentReportReviewService.Decision.cs`: ghi `UnpublishedAt` (4.1).
- `src/Core/StoryPlatform.Application/Features/Moderation/Services/CreatorPublicationService.cs`: ghi `UnpublishedAt` (4.1).
- `src/Core/StoryPlatform.Application/Features/Moderation/Services/PublicStoryReviewService.Decision.cs`: xóa `UnpublishedAt` khi publish (4.1).
- `src/Core/StoryPlatform.Application/Features/Stories/Services/StoryService.cs`: xóa `UnpublishedAt` khi publish (4.1).
- `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs`: `WasPublishedAt` (4.2), tham số `ignoreViolationRemoval`, tính phần bị loại (4.3), gán DTO (4.4). Cập nhật `<summary>` của `GetValidReadsAsync` / `WasPublishedAt`.
- `src/Core/StoryPlatform.Application/Features/CreatorStatistics/DTOs/CreatorStatisticsDtos.cs`: thêm trường (4.4) kèm `<summary>` tiếng Việt.
- `tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`: test mục 7.
- Test của `ContentReportReviewService`, `CreatorPublicationService`, `PublicStoryReviewService` (file test hiện có của từng service trong `tests/StoryPlatform.UnitTests`): test ghi/xóa `UnpublishedAt`.
- `tests/StoryPlatform.IntegrationTests/Api/CreatorStatisticsApiTests.cs`: kiểm tra JSON có các trường mới.

### Frontend (`AI_Storytelling_Frontend/src`)
- `app/types/backendContracts.ts`: thêm trường vào `CreatorRevenueStatisticsDto` (`forfeitedValidReads?`, `forfeitedEarningsVnd?`) và `CreatorStoryRevenueDto` (`forfeitedValidReads?`, `forfeitedEarningsVnd?`, `removedForViolationAt?: string | null`, `archivedReason?: ArchivedReasonName | null`). Để optional cho client cũ.
- `app/features/staff/CreatorIncomeTab.tsx`: giao diện ở mục 6.1. Nếu file vượt ~250 dòng thì tách phần thông báo vi phạm sang `app/features/staff/creator-statistics/CreatorForfeitNotice.tsx`.
- `app/features/staff/creator-statistics/creatorStatsMetrics.ts`: hàm thuần nếu cần (ví dụ lọc dòng bị gỡ). Không đổi công thức hiện có.
- `app/styles/features/staff/creator-statistics/CreatorStatistics.css`: style cho thông báo và nhãn, chỉ dùng biến token (`--danger`, `--line`…, tông nhạt qua `color-mix`).
- `tests/unit/staff/creatorStatistics.test.tsx` (hoặc file test tab Thu nhập hiện có): test mục 7.

#### 6.1 Giao diện tab Thu nhập

- **Thông báo vi phạm**: khi `forfeitedValidReads > 0`, hiện ngay dưới hàng KPI một khối `.st-card` viền/chữ màu `--danger` với nội dung:
  `Bị trừ do vi phạm: {count(forfeitedValidReads)} lượt hợp lệ (ước tính {money(forfeitedEarningsVnd)}). Truyện bị gỡ & khóa vì vi phạm không được tính thu nhập trong tháng bị gỡ.`
  Khối này vẫn hiện cả khi trạng thái `empty` đúng (mọi chỉ số khác bằng 0). Nghĩa là `empty` phải tính cả `forfeitedValidReads`, hoặc khối hiện ngoài nhánh `empty`.
- **Bảng "Theo từng truyện"**: thêm cột `Bị trừ do vi phạm`. Ô hiện `{count(forfeitedValidReads)} lượt · ~{money(forfeitedEarningsVnd)}` khi > 0, ngược lại `—`. Dòng có `removedForViolationAt` thì sau tiêu đề có nhãn `Đã gỡ & khóa · {nhãn lý do}`, nhãn lý do lấy từ `ARCHIVE_REASON_OPTIONS` trong `ModerationStoryOutcomeFields.tsx` (không viết lại bảng nhãn).
- **Chú thích (i) của thẻ Thu nhập**: thêm câu `Truyện bị gỡ & khóa vì vi phạm mất toàn bộ lượt hợp lệ của tháng bị gỡ; truyện được yêu cầu chỉnh sửa vẫn giữ lượt đọc trước lúc bị ẩn.`
- Thông báo dùng tiếng Việt, hiển thị đúng ở theme sáng và tối.

## 7. Test cần viết

Backend, `CreatorStatisticsServiceTests` (theo kiểu dữ liệu sẵn có: `Completed(...)`, `StoryOf(...)`, `Morning`, `PeriodStart`/`PeriodEnd`):
1. `ValidRead_StoryUnpublishedForEdit_KeepsReadsBeforeUnpublishedAt`: `IsPublished = false`, `ArchivedAt = null`, `UnpublishedAt = Morning.AddDays(1)`. Lượt lúc `Morning` được tính, lượt sau `UnpublishedAt` không được tính.
2. `ValidRead_StoryRepublishedAfterEdit_KeepsReadsOfThePeriod`: `IsPublished = true`, `UnpublishedAt = null`, `PublishedAt` cũ. Lượt trước được tính.
3. `ValidRead_UnpublishedWithoutTimestamp_StillDoesNotCount`: giữ hành vi cũ khi `UnpublishedAt == null` và `IsPublished == false`.
4. `ValidRead_UnpublishedForEditThenRemovedForViolation_LosesAllReadsOfThePeriod`: có cả `UnpublishedAt` và `ArchivedAt` (Inappropriate) trong kỳ → 0.
5. `Revenue_StoryRemovedForViolation_ReportsForfeitedReadsAndEstimate`: hai truyện, một bị gỡ vì vi phạm trong kỳ. `ForfeitedValidReads` bằng số lượt lẽ ra hợp lệ, `ForfeitedEarningsVnd = Share(...)` theo 4.3, `EstimatedEarningsVnd` **không đổi** so với test hiện có, dòng truyện bị gỡ có trong `Stories` với `ValidReads = 0`, `RemovedForViolationAt` và `ArchivedReason` đúng.
6. `Revenue_StoryRemovedAfterThePeriod_HasNoForfeit`.
7. `Revenue_SupervisorPreferenceRemoval_HasNoForfeit`.
8. `Revenue_ForfeitInClosedPeriod_UsesThePeriodFundAndTotalReads`: có `CreatorEarningPeriod` đã chốt, `ClosedEarningsVnd` giữ đúng bút toán, phần bị loại dùng `period.CreatorFundVnd` / `period.TotalValidReads`.
9. `Revenue_WithStoryId_ForfeitOnlyForThatStory`.
10. `PeriodEarnings_IgnoresHypotheticalReads`: `GetPeriodEarningsAsync` cho cùng dữ liệu ở test 5 trả `TotalValidReads` như cũ.

Backend, service kiểm duyệt:
11. Yêu cầu chỉnh sửa với truyện đang xuất bản → `UnpublishedAt == DecidedAt`. Với truyện đã ẩn sẵn → `UnpublishedAt` không đổi.
12. Duyệt yêu cầu tự gỡ của Creator → `UnpublishedAt` được gán.
13. Duyệt xuất bản lại → `UnpublishedAt == null`.
14. Gỡ & khóa → `UnpublishedAt` không đổi.

Backend, integration: `CreatorStatisticsApiTests` kiểm tra JSON thu nhập có `forfeitedValidReads`, `forfeitedEarningsVnd`, và các dòng `stories[]` có `forfeitedValidReads`, `removedForViolationAt`, `archivedReason`.

Frontend:
15. Có `forfeitedValidReads > 0`: hiện khối thông báo đúng số lượt và tiền.
16. Không có phần bị trừ hoặc trường vắng mặt (client cũ): không hiện khối, cột hiện `—`.
17. Dòng có `removedForViolationAt`: hiện nhãn `Đã gỡ & khóa · Không an toàn` (với `SafetyConcern`).
18. Mọi chỉ số bằng 0 nhưng có phần bị trừ: vẫn hiện khối thông báo.

Test hiện có phải giữ nguyên kỳ vọng, đặc biệt `ValidRead_StoryRemovedForViolationInThePeriod_LosesAllItsValidReadsOfThePeriod`, `ValidRead_StoryRemovedAfterThePeriod_KeepsItsValidReads`, `ValidRead_UnpublishedOrParentStories_DoNotCount`. Test cũ hỏng thì dừng và báo, không sửa kỳ vọng.

## 8. Quyết định và ràng buộc

- **Không backfill** `UnpublishedAt` cho truyện đang ẩn chờ sửa trước khi triển khai. Lý do: phải suy ngược từ nhiều loại `ModerationItem`, dễ sai. Ảnh hưởng chỉ tới truyện đang ẩn ngay lúc triển khai, và hết khi truyện được duyệt lại.
- Phần bị trừ là **ước tính để giải thích**, không phải bút toán. Tiền thật vẫn chỉ đến từ `CreatorBalanceEntry`.
- Hiệu năng: `GetRevenueAsync` gọi `GetValidReadsAsync` thêm một lần. Chỉ gọi lần thứ hai khi Creator có ít nhất một truyện bị phạt (bước 3 ở 4.3) để tránh tốn kém cho đa số Creator.
- Không trả `creatorFundVnd` hay tổng lượt toàn hệ thống cho Creator.
- Tuân thủ ràng buộc an toàn trẻ em: thay đổi không mở lại truyện bị gỡ, không đổi bộ lọc hiển thị cho trẻ.

## 9. Tài liệu cần cập nhật

- Comment `<summary>` của `GetValidReadsAsync`, `WasPublishedAt`, `CreatorRevenueStatisticsDto`, `CreatorStoryRevenueDto`.
- Nếu `docs/api/` có trang hướng dẫn test API thống kê Creator: thêm test case cho các trường mới (Claude cập nhật sau khi code xong).

## 10. Lệnh kiểm chứng

```powershell
dotnet build
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorStatistics|FullyQualifiedName~ContentReportReview|FullyQualifiedName~CreatorPublication|FullyQualifiedName~PublicStoryReview"
dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~CreatorStatisticsApiTests"
```

Frontend, chạy trong `AI_Storytelling_Frontend/src` (nơi có `package.json`):

```powershell
npm run build
npx vitest run tests/unit/staff
```
