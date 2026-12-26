# Thống kê Admin, tab Doanh thu: thêm lợi nhuận nền tảng và gộp biểu đồ doanh thu với giao dịch — Thiết kế

Ngày: 2026-12-11

> **Cập nhật:** công thức `platformProfit` đã đổi thành `revenue − creatorFund + undistributedFund` theo spec `2026-12-11-admin-revenue-profit-details-design.md` (mục 3.1).
> Từ 26/12/2026, `creatorFund` lấy quỹ đã lưu cho ngày đã chốt, xem mục 4.1 của `2026-12-26-admin-stats-fix-and-declutter-design.md`.
Phạm vi: Backend (`AI_Storytelling_Backend`) và Frontend (`AI_Storytelling_Frontend/src`)

## 1. Lý do

Tab **Doanh thu** của trang Thống kê (Admin) hiện có:
- 4 ô KPI: Doanh thu, Phụ huynh mua, Giá trị đơn trung bình, Tỉ lệ mua lại;
- một biểu đồ theo thời gian, có nút chuyển giữa **Doanh thu** và **Giao dịch đã thanh toán**;
- khối riêng "Quỹ nhà sáng tạo", bảng xếp hạng theo loại gói và theo gói.

Hai thiếu sót:
1. Admin không thấy nền tảng thực sự giữ lại bao nhiêu sau khi trích quỹ cho creator.
2. Muốn so doanh thu với số giao dịch thì phải bấm qua lại giữa hai biểu đồ.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Thêm chỉ số **Lợi nhuận nền tảng = Doanh thu − Quỹ nhà sáng tạo**, cùng kỳ và cùng bộ lọc gói. Có KPI, so sánh kỳ trước và biểu đồ theo thời gian.
- Gộp **Doanh thu** và **Giao dịch đã thanh toán** vào **một** biểu đồ kết hợp: cột là doanh thu (trục trái, đồng), đường là số giao dịch (trục phải).

**Không làm**
- Không trừ chi phí AI, hạ tầng hay thuế. Hệ thống chưa có các dữ liệu này.
- Không đổi cách tính Doanh thu (tổng tiền giao dịch `Paid` theo `PaidAt` trong kỳ) hay Quỹ nhà sáng tạo (`CreatorFundCalculator`).
- Không đổi tab Tổng quan, tab Creator, báo cáo kinh doanh đã lưu hay chốt kỳ.
- Không đổi màn của Creator. Creator vẫn không thấy quỹ (spec `2026-12-09-hide-creator-fund-from-creators-design.md`).

**Phản mục tiêu**
- Tính lợi nhuận ở frontend bằng `revenue − creatorFund`. Backend phải trả sẵn `platformProfit`, để mọi client dùng chung một con số.
- Dùng quỹ của **toàn bộ** gói khi đang lọc theo gói. Quỹ phải theo cùng bộ lọc như hiện có (`includePlan`).
- Kẹp lợi nhuận về 0 khi âm. Số âm phải hiện đúng là âm.

## 3. Phương án đã chọn

### 3.1 Cách tính

`platformProfit = revenue − creatorFund`, cả hai đều của cùng một khoảng thời gian và cùng bộ lọc `planIds` / `planTypes`:
- `revenue`: như hiện tại, tổng `Amount` giao dịch `Paid` có `PaidAt` trong khoảng.
- `creatorFund`: như hiện tại, `CreatorFundCalculator.CalculateAsync(..., includePlan)`.

Áp dụng cho:
- `Summary` của kỳ đang xem và kỳ so sánh, để KPI có % thay đổi.
- Từng điểm của `Series` và `PreviousSeries`.

**Lưu ý đã chấp nhận (ghi trong chú thích UI):** doanh thu tính theo ngày thanh toán, còn quỹ chia đều theo những ngày gói còn hạn. Tháng bán nhiều gói sẽ có lợi nhuận cao, tháng sau đó có thể thấp hoặc âm.

### 3.2 Hiệu năng của quỹ theo từng điểm

Hiện `CreatorFundCalculator.CalculateAsync` chạy 4 truy vấn mỗi lần gọi. Gọi lần lượt cho từng điểm biểu đồ (tới khoảng 31 điểm, nhân đôi khi so sánh) là quá nhiều. Thêm:

```csharp
public static async Task<IReadOnlyList<long>> CalculateManyAsync(
    IUnitOfWork unitOfWork, PlanSettings settings, IReadOnlyDictionary<int, SubscriptionPlan> plans,
    IReadOnlyList<(DateTime From, DateTime ToExclusive)> windows, Func<SubscriptionPlan, bool>? includePlan = null,
    CancellationToken cancellationToken = default)
```

- Tải dữ liệu **một lần** cho khoảng bao trùm mọi cửa sổ (`min(From)` .. `max(ToExclusive)`), theo đúng điều kiện truy vấn hiện có.
- Mỗi cửa sổ tính giống hệt thuật toán hiện tại và làm tròn xuống riêng (`decimal.Floor`).
- `CalculateAsync` gọi `CalculateManyAsync` với một cửa sổ và trả phần tử đầu. Kết quả của `CalculateAsync` phải **không đổi** với mọi đầu vào.

### 3.3 Hợp đồng API (`RevenueStatsTabDto`, không đổi kiểu)

`Summary` và `values` của mỗi điểm series là dictionary sẵn có. Thêm khóa:

| Khóa | Ở `Summary` | Ở mỗi điểm `Series` / `PreviousSeries` |
|---|---|---|
| `creatorFund` | đã có | **mới** |
| `platformProfit` | **mới** (`StatBuckets.Metric(current, previous)`) | **mới** |

Các khóa cũ (`revenue`, `paidTransactions`, `averageOrderValue`, `buyingParents`, `repeatRate`, `repeatBuyingParents`) giữ nguyên.

Tổng `platformProfit` của các điểm có thể lệch vài đồng so với `Summary.platformProfit`, do quỹ được làm tròn xuống ở từng điểm. Chấp nhận, không ép cho bằng.

### 3.4 Giao diện tab Doanh thu (frontend)

**Hàng KPI**: đổi thành 6 ô, 2 hàng × 3 ô trên desktop (mỗi ô `span 4` trong lưới 12 cột, chỉ áp cho tab Doanh thu). Mobile giữ quy tắc hiện có.
- Hàng 1, dòng tiền: **Doanh thu** (ô chính), **Quỹ nhà sáng tạo**, **Lợi nhuận nền tảng**.
- Hàng 2, người mua: Phụ huynh trả phí, Giá trị TB / giao dịch, Tỉ lệ mua lại. *Làm rõ khi review:* giữ **nguyên nhãn hiện có** trong `SUMMARY_LABEL`, không đổi tên ba ô này. Chỉ `creatorFund` hiện là "Quỹ nhà sáng tạo" trong tab này.
- Ô **Doanh thu** có dòng phụ `từ {count(paidTransactions)} giao dịch đã thanh toán`.
- Ô **Quỹ nhà sáng tạo** có dòng phụ là chú thích hiện tại ("Phần trích từ Gói Đọc và Gói Sáng tạo…"). **Bỏ** khối riêng "Quỹ nhà sáng tạo" bên dưới để không lặp.
- Ô **Lợi nhuận nền tảng** có dòng phụ `Doanh thu trừ quỹ nhà sáng tạo, chưa trừ chi phí vận hành.` Số âm hiện dấu trừ, màu `--danger`.

**Biểu đồ theo thời gian**: nút chuyển có 2 lựa chọn:
1. **Doanh thu & giao dịch** (mặc định): biểu đồ kết hợp. Cột là `revenue` (trục trái, định dạng tiền rút gọn), đường kèm chấm là `paidTransactions` (trục phải, số nguyên). Có chú giải 2 mục. Tooltip mỗi điểm: `{ngày}: {money(revenue)} · {count(paidTransactions)} giao dịch`. Khi có kỳ so sánh, thêm `· kỳ trước {money} · {count} giao dịch`. Biểu đồ này không vẽ đường kỳ trước.
2. **Lợi nhuận nền tảng**: dùng `SeriesChart` hiện có với `platformProfit` (có đường kỳ trước như các chỉ số khác). Biểu đồ phải vẽ đúng giá trị âm, cột âm nằm dưới đường 0. `SeriesChart` đã tính `min` từ dữ liệu; nếu thực tế chưa vẽ đúng số âm thì sửa trong `app/components/stats/SeriesChart.tsx` và thêm test, không đổi hành vi với dữ liệu không âm.

Bỏ lựa chọn riêng "Giao dịch đã thanh toán".

## 4. Trường hợp biên

| Tình huống | Kết quả |
|---|---|
| Lọc chỉ gói Add-on / Creator Pack | `creatorFund = 0`, `platformProfit = revenue` |
| Kỳ không có giao dịch nhưng còn gói đang chạy | `revenue = 0`, `creatorFund > 0`, `platformProfit` âm, hiện số âm màu đỏ |
| Không bật so sánh | `PreviousSeries = null`, KPI không có %, tooltip không có phần kỳ trước |
| Kỳ toàn số 0 | Giữ trạng thái `StatsEmpty` như hiện tại. Danh sách khóa dùng để xét rỗng thêm `platformProfit` và `creatorFund` |
| Một điểm có doanh thu 0 nhưng có giao dịch 0 đồng | Cột bằng 0, đường vẫn có chấm đúng số giao dịch |
| Client cũ không biết `platformProfit` | Không ảnh hưởng (chỉ thêm khóa) |

## 5. File cần sửa

### Backend
- `src/Core/StoryPlatform.Application/Features/BusinessReports/Services/CreatorFundCalculator.cs`: thêm `CalculateManyAsync`, `CalculateAsync` gọi lại nó.
- `src/Core/StoryPlatform.Application/Features/AdminStatistics/Services/AdminStatisticsService.Revenue.cs`: thêm `platformProfit` vào summary; thêm `creatorFund` và `platformProfit` vào từng điểm series (một lần `CalculateManyAsync` cho mọi bucket của kỳ hiện tại và kỳ trước).
- Nếu `StatSeries.Build` chỉ nhận hàm đồng bộ cho từng bucket: tính trước quỹ theo bucket (dictionary theo `bucketStart`) rồi tra trong hàm đó. Không đổi chữ ký `StatSeries.Build` nếu không bắt buộc.
- `tests/StoryPlatform.UnitTests/Features/AdminStatistics/RevenueStatsTabTests.cs`
- `tests/StoryPlatform.UnitTests/Features/BusinessReports/RevenueStatisticsServiceTests.cs`: hoặc file test sẵn có gần nhất của `CreatorFundCalculator`, để thêm test so `CalculateManyAsync` với `CalculateAsync`.

### Frontend
- `app/features/staff/admin-statistics/RevenueStatsTab.tsx`: KPI 6 ô, dòng phụ, bỏ khối quỹ riêng, biểu đồ mới.
- `app/features/staff/admin-statistics/StatsSeriesSection.tsx`: thêm prop tùy chọn cho phép tab tự vẽ phần biểu đồ (ví dụ `renderSeries?: (data) => ReactNode`) và prop cho dòng phụ KPI động (subtitles đã có). Tab khác giữ nguyên hành vi.
- `app/features/staff/admin-statistics/statLabels.ts`: `SUMMARY_LABEL.platformProfit = 'Lợi nhuận nền tảng'`, `creatorFund` (đã có thì giữ), thêm `platformProfit` vào `MONEY_KEYS`.
- `app/components/stats/RevenueTransactionsChart.tsx` (**file mới**, cần cho biểu đồ 2 trục): biểu đồ cột + đường, SVG, cùng phong cách và token màu với `SeriesChart`, tôn trọng `prefersReducedMotion`, có `aria-label`/bảng tóm tắt cho trình đọc màn hình như `SeriesChart`. Dưới khoảng 250 dòng.
- `app/styles/features/staff/admin-statistics/AdminStatistics.css`: lớp bổ sung cho lưới 3 ô/hàng của tab Doanh thu, màu số âm. Style biểu đồ mới đặt trong file CSS của `components/stats` hiện có (cùng chỗ với `SeriesChart`).
- `tests/unit/staff/revenueStatsTab.test.tsx`; thêm `tests/unit/components/revenueTransactionsChart.test.tsx` nếu thư mục test component đã có, nếu không thì gộp vào `revenueStatsTab.test.tsx`.

## 6. Test cần viết

Backend:
1. `Revenue_Summary_PlatformProfitIsRevenueMinusCreatorFund`: có giao dịch Gói Đọc + Add-on → `platformProfit == revenue − creatorFund`, có so sánh kỳ trước.
2. `Revenue_PlanFilter_AddOnOnly_ProfitEqualsRevenue`.
3. `Revenue_NoSalesButActiveCycles_ProfitIsNegative`.
4. `Revenue_Series_EachPointHasCreatorFundAndProfit`: mọi điểm series (và previousSeries khi `Compare`) có hai khóa, và `platformProfit == revenue − creatorFund` ở từng điểm.
5. `CreatorFund_CalculateMany_MatchesCalculateForEachWindow`: nhiều cửa sổ (ngày, tuần, tháng, có kỳ đã chốt `PaidAt`) → từng phần tử bằng `CalculateAsync` gọi riêng.
6. Test hiện có của `RevenueStatsTabTests`, `RevenueStatisticsServiceTests`, `OverviewStatsTabTests` giữ nguyên kỳ vọng, **trừ** các test khẳng định danh sách khóa chính xác.
   *Quyết định khi review (2026-12-11):* `Summary_DoesNotContainOperationalKeys`, `Series_HasExactKeys` và phần kiểm khóa trong `PreviousSeries_WhenCompare` (qua `AssertSeriesKeys`) mã hóa hợp đồng cũ. Chỉ **bổ sung** đúng các khóa mới của mục 3.3 vào danh sách mong đợi: `platformProfit` cho summary; `creatorFund` và `platformProfit` cho mỗi điểm series. Không bỏ hay đổi khóa nào khác, không sửa assert nào khác.

Frontend:
7. Tab Doanh thu hiện đủ 6 KPI theo thứ tự ở 3.4, ô Doanh thu có dòng `từ N giao dịch đã thanh toán`.
8. `platformProfit` âm → hiện dấu trừ và có lớp màu đỏ.
9. Không còn khối riêng "Quỹ nhà sáng tạo".
10. Nút chuyển biểu đồ chỉ có "Doanh thu & giao dịch" và "Lợi nhuận nền tảng"; mặc định hiện biểu đồ kết hợp.
11. Biểu đồ kết hợp: số cột và số chấm bằng số điểm; tooltip có cả tiền và số giao dịch; có kỳ trước thì tooltip có phần "kỳ trước".
12. Các tab khác dùng `StatsTabResults` (Tổng quan, Học tập, Creator, An toàn AI) không đổi: test hiện có vẫn pass.

## 7. Ràng buộc
- Backend: không đổi DTO, route hay schema. Không migration.
- Frontend: theo `src/AGENTS.md` (alias `@/app/...`, màu và cỡ chữ chỉ dùng token, chữ tiếng Việt viết trực tiếp, kiểm tra cả theme sáng và tối, không mock trong `app/`).

## 8. Lệnh kiểm chứng

Backend:
```powershell
dotnet build StoryPlatform.slnx
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~AdminStatistics|FullyQualifiedName~RevenueStatistics|FullyQualifiedName~BusinessReport|FullyQualifiedName~CreatorStatistics"
dotnet test tests/StoryPlatform.UnitTests
```

Frontend, trong `AI_Storytelling_Frontend/src`:
```powershell
npx vitest run tests/unit
npx tsc --noEmit -p .
npm run build
```
