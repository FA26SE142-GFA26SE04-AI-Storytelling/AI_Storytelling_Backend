# Quỹ nhà sáng tạo chia theo ngày dùng gói (hướng B)

Ngày: 2026-12-08 · Trạng thái: chờ duyệt

## 1. Lý do

Trên taletale.site, kỳ 01/12–08/12 một creator có 11 lượt đọc hợp lệ nhưng thu nhập ước tính bằng 0 đ.

Điều tra cho thấy code chạy đúng theo thiết kế hiện tại, nhưng thiết kế có lỗ hổng:

- **Lượt đọc hợp lệ** đòi hỏi gia đình có gói còn hạn lúc đọc, bất kể gói được trả tiền khi nào ([CreatorStatisticsService.cs:466](../../../src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs)).
- **Quỹ của kỳ** chỉ lấy giao dịch Gói Đọc / Gói Sáng tạo có `PaidAt` nằm trong kỳ ([RevenueStatisticsService.cs:134](../../../src/Core/StoryPlatform.Application/Features/BusinessReports/Services/RevenueStatisticsService.cs)).
- Mỗi gói kéo dài 1 tháng tính từ lúc trả tiền. Phụ huynh trả ngày 25/11 thì gói dùng tới 25/12, nhưng toàn bộ tiền vào quỹ tháng 11.
- Tháng 12 đến nay chỉ có giao dịch Gói Creator (297.000 đ), mà gói này không vào quỹ. Vì vậy quỹ = 0, và 11 lượt đọc chia nhau 0 đ.

[package_design.md](../../../../docs/report5/package_design.md) §7.2 mục 3 đã ghi rủi ro này. §7.4 mục 3 đã đề xuất cách sửa: phân bổ doanh thu gói theo số ngày của chu kỳ.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Phần tiền vào quỹ của mỗi gói phụ huynh được chia đều theo thời gian chu kỳ của gói. Mỗi kỳ chỉ nhận phần của những ngày nằm trong kỳ.
- Kỳ nào có gia đình còn gói, kỳ đó có quỹ, kể cả khi trong kỳ không có khoản trả nào.
- Thống kê doanh thu của admin, thu nhập của creator và chốt kỳ dùng chung đúng một con số quỹ.
- Chuyển sang cách tính mới không làm một khoản tiền bị chia hai lần.

**Không làm**
- Không đổi cách chia quỹ cho creator. Vẫn là `quỹ × lượt của creator ÷ tổng lượt của mọi creator`, làm tròn xuống.
- Không đổi điều kiện lượt đọc hợp lệ.
- Không đổi tỷ lệ quỹ (30% / 10%) hay cách admin cấu hình tỷ lệ.
- Không đổi "Doanh thu", số giao dịch, người mua và các số kế toán khác. Những số này vẫn tính theo `PaidAt`.
- Không chia quỹ riêng theo từng gia đình (hướng C) và không có quỹ bảo trợ (hướng D).
- Không thêm thẻ "Quỹ chờ phân bổ" hay "Quỹ dự kiến cả tháng". Để giai đoạn sau.
- Không sửa số của các kỳ đã chốt và không sửa báo cáo đã lưu (snapshot).

**Phản mục tiêu.** Những điều sau là thất bại, dù code chạy:
- Tổng tiền chia cho creator qua các kỳ vượt tổng phần trích quỹ từ tiền phụ huynh đã trả.
- Một giao dịch vừa được tính trọn vào một kỳ đã chốt theo cách cũ, vừa được chia thêm theo ngày vào kỳ sau.
- Màn admin và màn creator hiện hai con số quỹ khác nhau cho cùng một kỳ.

## 3. Phương án đã chọn

Đã cân nhắc:
- **A. Giữ cách tính theo ngày trả tiền, chỉ giải thích trên UI.** Loại: không sửa được việc lượt đọc có mà quỹ bằng 0.
- **B. Chia tiền gói theo thời gian chu kỳ.** **Chọn.**
- **C. Chia quỹ theo từng gia đình.** Để sau: thay đổi lớn hơn, có thể dựng tiếp trên B.
- **D. Nền tảng bù quỹ lên một mức sàn.** Là quyết định kinh doanh, không phải sửa lỗi.

Người dùng đã chọn B.

## 4. Quy tắc nghiệp vụ

### 4.1. Giao dịch được tính vào quỹ
Chỉ giao dịch `Status = Paid` của gói có `PlanType` là `Reading` hoặc `Creative`. AddOn, CreatorPack, Legacy và mọi trạng thái khác không vào quỹ (giữ như hiện nay).

### 4.2. Phần trích quỹ của một giao dịch
`phần quỹ = Amount × tỷ lệ / 100`. Tỷ lệ lấy từ `PlanSettings` hiện tại: `ReadingFundPercent` hoặc `CreativeFundPercent`.

Giữ quy ước hiện nay: kỳ chưa chốt luôn dùng tỷ lệ đang cấu hình, còn kỳ đã chốt giữ số đã lưu. Giữ nguyên `Amount` lưu trên giao dịch, không dùng giá gói hiện tại. (Ghi chú 09/12/2026: việc "kỳ đã chốt giữ số đã lưu" cho thống kê doanh thu và thống kê Admin được làm ở spec `2026-12-09-admin-stats-use-closed-periods-design.md`.)

### 4.3. Chu kỳ của giao dịch
- Chu kỳ là `[StartAt, EndAt)` của dòng `UserSubscription` có `PaymentId` bằng giao dịch, đọc ngày tại thời điểm tính.
- Dòng có `Status` nào cũng dùng: `Active`, `Scheduled`, `Expired` hay `Superseded`.
- Gói bị thay thế giữa chừng (nâng Gói Đọc lên Gói Sáng tạo, hoặc chu kỳ kế bật sớm vì đọc hết lượt thư viện) **giữ nguyên `StartAt` và `EndAt` gốc**. Phần tiền của những ngày sau lúc bị thay thế vẫn vào quỹ theo các ngày gốc. Code hiện nay khi thay thế không sửa `EndAt` của dòng cũ, nên dùng thẳng dữ liệu đang lưu.
- Giao dịch Paid chưa có dòng `UserSubscription` (webhook đã về nhưng chưa áp gói): chu kỳ tạm là `[PaidAt, PaidAt + 1 tháng)`, cùng cách cộng tháng `AddMonths(1)` như `SubscriptionService`.
- Có hơn một dòng cùng `PaymentId` (không mong đợi): lấy dòng có `Id` nhỏ nhất.
- Chu kỳ có `EndAt <= StartAt` (dữ liệu hỏng): không tính vào quỹ.

### 4.4. Phần quỹ rơi vào một kỳ
Kỳ là `[from, toExclusive)` theo `ReportPeriod.Resolve`, cùng cách tính hiện có. Thời gian trùng giữa chu kỳ và kỳ là `max(0, min(EndAt, toExclusive) − max(StartAt, from))`.

```
phần rơi vào kỳ = phần quỹ × thời gian trùng ÷ độ dài chu kỳ
```

- Tính theo thời gian chính xác (ticks), không làm tròn ra ngày. Với chu kỳ bắt đầu lúc 00:00 thì kết quả đúng bằng "số ngày trong kỳ ÷ số ngày chu kỳ". Tháng 28–31 ngày tự đúng vì độ dài chu kỳ là độ dài thật.
- Cộng phần của mọi giao dịch bằng `decimal`, **làm tròn xuống đến đồng một lần ở cuối**. Không làm tròn từng giao dịch.

### 4.5. Chuyển đổi: giao dịch đã chia theo cách cũ
- Thêm vào `CreatorEarningPeriod` trường `FundBasis`, kiểu enum mới `CreatorFundBasis` gồm `PaidAt = 1` và `CycleDays = 2`.
  - Kỳ đã chốt trước thay đổi này: `PaidAt`.
  - Kỳ chốt sau thay đổi: `CycleDays`.
- Một giao dịch là **đã chia theo cách cũ** khi `PaidAt` nằm trong một kỳ đã chốt có `FundBasis = PaidAt`, tức `PeriodStart <= PaidAt < PeriodEnd + 1 ngày`.
- Với giao dịch đã chia theo cách cũ, toàn bộ phần quỹ coi như rơi vào **thời điểm `PaidAt`**, giống cách tính hiện nay. Nó chỉ thuộc về kỳ chứa `PaidAt` và không chia sang kỳ khác.
- Mọi giao dịch còn lại chia theo §4.3–4.4.

Hệ quả:
- Xem lại thống kê của một tháng đã chốt theo cách cũ vẫn ra đúng số cũ.
- Nếu tháng 11 đã chốt theo cách cũ, các gói trả trong tháng 11 không đóng góp gì cho tháng 12. Tháng 12 chỉ có quỹ từ các gói trả từ ngày sau kỳ chốt cuối.
- Nếu tháng 11 chưa chốt khi triển khai, tháng 11 và tháng 12 đều chia theo ngày.

### 4.6. Chốt kỳ
`CreatorPayoutService.ClosePeriodAsync` ghi `FundBasis = CycleDays` cho kỳ mới. Số quỹ lưu là số tính theo §4.4–4.5, lấy qua `GetPeriodEarningsAsync` như hiện nay. Luồng chốt và chi trả không đổi gì khác.

### 4.7. Tab Doanh thu của màn Thống kê admin (bổ sung sau review, 2026-12-08)
Khi đối chiếu tài liệu với code, phát hiện `AdminStatisticsService.GetRevenueAsync` ([AdminStatisticsService.Revenue.cs:92](../../../src/Core/StoryPlatform.Application/Features/AdminStatistics/Services/AdminStatisticsService.Revenue.cs)) **tự tính** `summary.creatorFund` theo `PaidAt`, không qua `RevenueStatisticsService`. Đây chính là thẻ "Quỹ nhà sáng tạo" ở `/staff/business` → tab Doanh thu. Nếu để nguyên, màn này lệch với màn creator, vi phạm phản mục tiêu ở §2.

Quyết định:
- Tách phần tính quỹ ở §4.3–4.5 ra một lớp dùng chung, không đổi hành vi: `public static class CreatorFundCalculator` (namespace `StoryPlatform.Application.Features.BusinessReports.Services`) với method
  ```csharp
  public static Task<long> CalculateAsync(
      IUnitOfWork unitOfWork, PlanSettings settings, IReadOnlyDictionary<int, SubscriptionPlan> plans,
      DateTime from, DateTime toExclusive, Func<SubscriptionPlan, bool>? includePlan = null,
      CancellationToken cancellationToken = default)
  ```
  `includePlan` (nếu có) lọc thêm các gói được tính, sau điều kiện Reading/Creative. `RevenueStatisticsService` gọi không có bộ lọc.
- `AdminStatisticsService.GetRevenueAsync` tính `creatorFund` của kỳ hiện tại và kỳ so sánh bằng `CreatorFundCalculator.CalculateAsync(..., window.From, window.ToExclusive, includePlan)`. `includePlan` áp đúng bộ lọc `planIds` / `planTypes` của tab, giống cách tab đang lọc giao dịch. Không lọc thì tính mọi gói Đọc / Sáng tạo.
- Không đổi constructor của `AdminStatisticsService`, không đổi API hay DTO. `creatorFund` vẫn chỉ có ở `summary`, không có trong `series`.

## 5. File cần sửa

### Backend (`AI_Storytelling_Backend`)
| File | Thay đổi |
|---|---|
| `src/Core/StoryPlatform.Domain/Enums/CreatorFundBasis.cs` (**mới**) | Enum `CreatorFundBasis { PaidAt = 1, CycleDays = 2 }`, có comment tiếng Việt |
| `src/Core/StoryPlatform.Domain/Entities/CreatorEarningPeriod.cs` | Thêm `public CreatorFundBasis FundBasis { get; set; } = CreatorFundBasis.CycleDays;` |
| `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/CreatorEarningPeriodConfiguration.cs` | Lưu enum theo đúng cách cấu hình enum đang dùng cho `CreatorBalanceEntry.Type` |
| Migration mới `AddFundBasisToCreatorEarningPeriods` (tạo bằng `dotnet ef migrations add`) | Thêm cột NOT NULL. Các dòng đã có được gán `PaidAt` |
| `Database/Seed/74_creator_earning_periods.sql` | Kỳ mẫu ghi rõ `FundBasis` = `PaidAt` |
| `Database/ai_storytelling_platform.dbml` | Thêm cột `FundBasis` |
| `src/Core/StoryPlatform.Application/Features/BusinessReports/Services/RevenueStatisticsService.cs` | `CreatorFundVnd` tính theo §4. Các số khác giữ nguyên. Sửa comment ở dòng 13 và 133 |
| `src/Core/StoryPlatform.Application/Features/BusinessReports/DTOs/BusinessReportDtos.cs` | Sửa `<summary>` của `CreatorFundVnd` |
| `src/Core/StoryPlatform.Application/Features/CreatorStatistics/DTOs/CreatorStatisticsDtos.cs` | Sửa `<summary>` của `CreatorFundVnd` (dòng 49), nội dung "theo PaidAt" không còn đúng |
| `src/Core/StoryPlatform.Application/Features/BusinessReports/Services/CreatorFundCalculator.cs` (**mới**, bổ sung §4.7) | Lớp tính quỹ dùng chung, chuyển nguyên logic `CreatorFundAsync` sang và thêm `includePlan` |
| `src/Core/StoryPlatform.Application/Features/AdminStatistics/Services/AdminStatisticsService.Revenue.cs` (bổ sung §4.7) | `creatorFund` của `summary` (kỳ hiện tại và kỳ so sánh) lấy từ `CreatorFundCalculator` |
| `src/Core/StoryPlatform.Application/Features/CreatorPayouts/Services/CreatorPayoutService.cs` | Kỳ mới ghi `FundBasis = CycleDays` (gán tường minh) |

Không đổi route, request hay response của API nào. `CreatorStatisticsService` và `AdminStatisticsService` vẫn lấy quỹ từ `RevenueStatisticsService` nên tự khớp, không cần sửa.

**Gợi ý truy vấn**, phần còn lại để người code tự quyết. Lấy các `UserSubscription` có `StartAt < toExclusive && EndAt > from`, các giao dịch Paid Reading/Creative có `PaidAt < toExclusive` tương ứng, và các giao dịch Paid chưa có dòng gói với `PaidAt` trong `[from − 1 tháng, toExclusive)`. Đọc các kỳ đã chốt `FundBasis = PaidAt` một lần.

### Frontend (`AI_Storytelling_Frontend`)
| File | Thay đổi |
|---|---|
| `src/app/features/staff/admin-statistics/RevenueStatsTab.tsx` (dòng 69) | Đổi thành: "Phần trích từ Gói Đọc và Gói Sáng tạo, chia đều theo những ngày gói còn hạn trong kỳ." |
| `src/app/features/staff/CreatorIncomeTab.tsx` (dòng 46) | Câu cuối đổi thành: `Quỹ nhà sáng tạo lấy ${pct(readingFundRate)} tiền Gói Đọc và ${pct(creativeFundRate)} tiền Gói Sáng tạo, chia đều theo những ngày gói còn hạn trong kỳ.` |
| Test FE đang so khớp các câu trên (nếu có) | Cập nhật theo câu mới |

Không đổi kiểu dữ liệu FE.

## 6. Trường hợp biên

| Tình huống | Kết quả mong đợi |
|---|---|
| Chu kỳ nằm trọn trong kỳ | Trọn phần quỹ |
| Chu kỳ vắt qua hai kỳ | Chia theo thời gian trùng. Tổng hai kỳ bằng phần quỹ, sai số không quá 1 đ cho mỗi kỳ do làm tròn |
| Gia hạn sớm: trả trong tháng 11, chu kỳ `Scheduled` 25/12–25/01 | Tháng 11 nhận 0 từ giao dịch này. Tháng 12 nhận 7/31, tháng 1 nhận 24/31 |
| Nâng gói giữa chừng | Gói Đọc cũ vẫn chia theo ngày gốc. Gói Sáng tạo chia theo chu kỳ mới. Hai khoản cộng dồn |
| Chu kỳ `Scheduled` bị dời ngày (`ShiftScheduledCycles`) | Dùng ngày đang lưu lúc tính |
| Giao dịch Paid chưa có dòng gói | Chu kỳ tạm `[PaidAt, PaidAt + 1 tháng)` |
| `PaidAt` nằm trong kỳ đã chốt `PaidAt` | Toàn bộ phần quỹ ở thời điểm `PaidAt`, không chia sang kỳ khác |
| `PaidAt` nằm trong kỳ đã chốt `CycleDays` | Vẫn chia theo ngày như thường |
| Gói áp sau khi kỳ chứa ngày bắt đầu chu kỳ đã chốt `CycleDays` (hiếm, webhook trễ qua lần chốt) | Phần rơi vào kỳ đã chốt không được chi, kỳ đã chốt không mở lại. **Chấp nhận** vì rất hiếm, ghi vào tài liệu |
| Admin đổi tỷ lệ quỹ | Kỳ chưa chốt tính theo tỷ lệ mới, kỳ đã chốt giữ số đã lưu (giữ như hiện nay) |
| Kỳ không có gói nào còn hạn | Quỹ = 0 |
| Giao dịch AddOn, CreatorPack, Legacy, MismatchAmount, Pending, Expired | Không vào quỹ |
| Báo cáo đã lưu | Đọc snapshot cũ, không đổi |

## 7. Test cần viết

Tất cả viết vào `tests/StoryPlatform.UnitTests/Features/BusinessReports/RevenueStatisticsServiceTests.cs`, trừ khi ghi khác. Ngày theo UTC, chu kỳ bắt đầu lúc 00:00. Gói Đọc 49.000 đ (phần quỹ 14.700 đ), Gói Sáng tạo 99.000 đ (phần quỹ 9.900 đ).

1. `CreatorFund_CycleInsidePeriod_CountsWholeShare`: chu kỳ Gói Đọc 01/11–01/12, kỳ 01/11–30/11 → **14.700**.
2. `CreatorFund_CycleSpanningTwoPeriods_SplitsByTime`: Gói Đọc trả và chu kỳ 25/11–25/12.
   - Kỳ 01/11–30/11 → **2.940**.
   - Kỳ 01/12–31/12 → **11.760**.
3. `CreatorFund_SumsExactSharesAndRoundsDownOnce`: kỳ 01/12–31/12 gồm:
   - A: Gói Đọc 25/11–25/12
   - B: Gói Sáng tạo 10/11–10/12
   - C: Gói Đọc 05/12–05/01
   
   Kết quả **27.533** (11.760 + 2.970 + 12.803,2258…, làm tròn xuống một lần).
4. `CreatorFund_PeriodWithReadsButNoPaymentsInPeriod_IsNotZero`: tái hiện lỗi. Kỳ 01/12–08/12, không có giao dịch trả trong kỳ, có A và B như test 3 → **6.560** (3.920 + 2.640).
5. `CreatorFund_EarlyRenewal_CountsInTheCycleMonths`: giao dịch trả 20/11, dòng `Scheduled` 25/12–25/01.
   - Kỳ tháng 11 → **0**.
   - Kỳ tháng 12 → **3.319** (14.700 × 7/31 = 3.319,35…).
6. `CreatorFund_SupersededCycle_KeepsOriginalDates`: dòng `Superseded` 01/11–01/12, kỳ 01/11–30/11 → **14.700**.
7. `CreatorFund_PaidWithoutSubscriptionRow_UsesOneMonthFromPaidAt`: trả 16/11 00:00, chưa có dòng gói, kỳ tháng 11 → **7.350** (15/30).
8. `CreatorFund_PaymentInsideClosedPaidAtPeriod_StaysAtPaidAt`: có kỳ đã chốt 01/11–30/11 `FundBasis = PaidAt`, Gói Đọc trả 25/11 có dòng gói 25/11–25/12.
   - Kỳ tháng 11 → **14.700**.
   - Kỳ tháng 12 → **0**.
9. `CreatorFund_PaymentInsideClosedCycleDaysPeriod_StillSplitsByTime`: như test 8 nhưng kỳ đã chốt `FundBasis = CycleDays`. Tháng 11 → **2.940**, tháng 12 → **11.760**.
10. `CreatorFund_ExcludesNonFundPlansAndUnpaid`: có dòng gói cho AddOn / CreatorPack và giao dịch `MismatchAmount` Gói Đọc có dòng gói → **0**.
11. `CreatorFund_UsesConfiguredRates`: tỷ lệ 20 / 5, Gói Đọc 100.000 đ và Gói Sáng tạo 100.000 đ, chu kỳ trọn trong kỳ → **25.000**.
12. `CreatorFund_InvalidCycle_IsIgnored`: dòng gói có `EndAt <= StartAt` → **0**.
13. Doanh thu không đổi: trong test 2, `TotalRevenueVnd` của tháng 11 = **49.000** và của tháng 12 = **0**.

Test các service khác:
- `tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`: `Revenue_ValidReadsInPeriodWithoutNewPayments_EarnFromActiveCycles`. Creator có lượt hợp lệ trong tháng 12, gói của gia đình trả 25/11 (chu kỳ 25/11–25/12), tháng 12 không có giao dịch nào → `EstimatedEarningsVnd > 0` và bằng `CreatorFundVnd × lượt ÷ tổng lượt`.
- `tests/StoryPlatform.UnitTests/Features/CreatorPayouts/CreatorPayoutServiceTests.cs`: `CloseNow_RecordsCycleDaysFundBasis`. Kỳ mới chốt có `FundBasis == CycleDays`. Test này giả lập (mock) `ICreatorStatisticsService` nên không kiểm số quỹ; số quỹ đã được kiểm ở các test của `RevenueStatisticsService`.

Test cho §4.7, viết vào `tests/StoryPlatform.UnitTests/Features/AdminStatistics/RevenueStatsTabTests.cs`:
- `CreatorFund_FollowsCycleDays`: Gói Đọc trả 25/11/2026, dòng gói 25/11–25/12. Tab Doanh thu kỳ 01/12–31/12 có so sánh kỳ trước:
  - `summary.creatorFund.value` = **11.760**.
  - Giá trị kỳ trước (kỳ trước liền 31 ngày, 31/10–30/11) = **2.940**.
- `CreatorFund_MatchesRevenueStatisticsService`: cùng dữ liệu ở test 3 của §7. `summary.creatorFund.value` của tab kỳ 01/12–31/12 bằng đúng `RevenueStatisticsService.GetAsync(01/12, 31/12).CreatorFundVnd` = **27.533**.
- `CreatorFund_RespectsPlanTypeFilter`: dữ liệu như test trên, lọc `planTypes = [Creative]` → **2.970**. Lọc `planTypes = [AddOn]` → **0**.

**Test cũ.** Đây là thay đổi thiết kế đã duyệt. Các test đang khẳng định "quỹ = phần trích của giao dịch trả trong kỳ" sẽ được cập nhật:
- Cách ưu tiên: thêm dòng `UserSubscription` có chu kỳ nằm trọn trong kỳ cho giao dịch đó, để giữ nguyên con số kỳ vọng.
- Chỉ khi không làm được mới tính lại con số theo §4 và ghi rõ trong comment.

Danh sách đã biết:
- `RevenueStatisticsServiceTests.cs`
- `CreatorStatisticsServiceTests.cs`
- `CreatorPayoutServiceTests.cs`
- `AdminStatistics/CreatorsStatsTabTests.cs`
- `AdminStatistics/RevenueStatsTabTests.cs`
- `BusinessReports/BusinessReportRevenueSnapshotTests.cs`
- `IntegrationTests/Api/CreatorStatisticsApiTests.cs`
- `IntegrationTests/Postgres/SubscriptionPostgresTests.cs`

- `IntegrationTests/Api/RevenueStatisticsApiTests.cs` (bổ sung sau khi CI lỗi, 2026-12-08)

**Quyết định cho `RevenueStatisticsApiTests.Admin_SeesPaidRevenueForThePeriod_ThenGeneratesAndPublishesTheReport`.** Test mua gói qua API thật, nên chu kỳ bắt đầu lúc thanh toán và kéo dài khoảng 1 tháng, không thể chèn chu kỳ nằm trọn trong kỳ một ngày. Theo §4.4, kỳ "hôm nay" chỉ nhận phần quỹ từ lúc trả đến hết ngày. Số này phụ thuộc giờ chạy test: CI ghi nhận 314 thay vì 24.600. Cách sửa:
- Ở kỳ `today..today`, bỏ khẳng định `creatorFundVnd == 24600`. Thay bằng `0 < creatorFundVnd < 24600`.
- Thêm một lần gọi `GET /api/v1/BusinessReport/admin/revenue` với kỳ `today..today + 2 tháng`. Kỳ này chứa trọn hai chu kỳ, nên khẳng định `creatorFundVnd == 24600` (30% × 49.000 + 10% × 99.000). Comment ghi rõ lý do.
- Gọi kỳ dài này ngay sau khẳng định kỳ một ngày, trước bước mua Add-on muộn. Add-on không vào quỹ, nhưng đặt ở đây để luồng test dễ đọc.
- Không đổi các khẳng định khác của test.

Test khẳng định điều không liên quan đến quỹ mà bị hỏng thì dừng lại và báo.

## 8. Tài liệu cần cập nhật (Claude viết)
- `docs/report5/package_design.md` (repo `docs`):
  - §5.2: câu "Quỹ của một tháng được tính trên doanh thu ghi nhận trong tháng đó" ở §6.2.
  - §7.2 mục 3: đánh dấu đã xử lý.
  - §7.4 mục 3: đã triển khai phần chia theo ngày. Phần giữ 10% dự phòng chưa làm.
  - Sửa chỗ cũ "60 lượt mỗi gia đình" thành 200.
- `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`: dòng 262, 332 và phần chốt kỳ (ghi thêm `FundBasis`).
- `docs/API_FRONTEND_ACTOR_FLOWS.md`: nơi giải thích quỹ / thu nhập dự kiến của creator.

## 9. Ràng buộc
- Không đổi API contract. Chỉ thêm một cột vào `creator_earning_periods`. Migration phải an toàn với dữ liệu đang có.
- Không mở lại hay sửa số của kỳ đã chốt.
- Không ảnh hưởng an toàn trẻ em hay luồng duyệt nội dung.
- Kiểm tra sau khi code:
  - `dotnet build`
  - `dotnet test tests/StoryPlatform.UnitTests`
  - Integration test liên quan (nếu môi trường chạy được)
  - `npm run build` và test FE liên quan
- **Trước khi deploy:** xem trang chi trả creator của admin để biết tháng 11 đã chốt chưa, rồi báo người dùng hệ quả theo §4.5.
