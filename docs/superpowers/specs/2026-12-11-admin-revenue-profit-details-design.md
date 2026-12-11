# Thống kê chi tiết doanh số và lợi nhuận (tab Doanh thu, Admin)

- Ngày: 2026-12-11
- Repo: `AI_Storytelling_Backend` (API) và `AI_Storytelling_Frontend` (giao diện)
- Tiền đề: spec `2026-12-11-admin-revenue-platform-profit-design.md` (đã có `creatorFund`, `platformProfit`, biểu đồ gộp).

## 1. Lý do

Rà soát ngày 2026-12-11 cho thấy tab Doanh thu có đủ con số tổng, nhưng:

1. **Lợi nhuận bị báo thấp ở các kỳ đã chốt.** Khi chốt kỳ, chỉ phần chia được cho creator có lượt hợp lệ mới vào số dư của creator (`CreatorEarningPeriod.DistributedVnd ≤ CreatorFundVnd`). Phần còn lại (kỳ không có lượt hợp lệ, tiền lẻ do làm tròn) ở lại với nền tảng. Nhưng `platformProfit` vẫn trừ trọn quỹ.
2. Không thấy **tiền đã thực chi** cho creator và **số dư còn nợ** creator.
3. Không thấy **gói nào lời** (Add-on và Gói Creator không trích quỹ, Gói Đọc và Gói Sáng tạo có trích), cũng không thấy **số giao dịch theo gói**.
4. Không thấy **tình trạng giao dịch**: chờ thanh toán, hết hạn, sai số tiền, Admin xác nhận tay. Backend đã có các số này trong `RevenueStatisticsService` (báo cáo kinh doanh) nhưng tab thống kê không dùng.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- M1. `platformProfit` cộng lại phần quỹ chưa phân phối của các kỳ đã chốt; có thêm chỉ số `undistributedFund`.
- M2. Khối "Chi trả nhà sáng tạo": thu nhập đã chốt, đã chi, số lần chi, số creator được chi, số dư còn nợ, số creator còn số dư.
- M3. Bảng "Chi tiết theo gói": số giao dịch, doanh thu, quỹ trích, lợi nhuận, tỉ suất lợi nhuận.
- M4. Khối "Tình trạng giao dịch": đã thanh toán, chờ thanh toán, hết hạn, sai số tiền, Admin xác nhận tay, tỉ lệ thanh toán thành công.

**Không làm**
- Không thêm chi phí vận hành (AI, hạ tầng, phí cổng thanh toán, thuế): hệ thống chưa có dữ liệu này.
- Không tách người mua phụ huynh / creator và không sửa báo cáo kinh doanh đã lưu (mục 5, 6 của đợt rà soát, để sau).
- Không đổi cách tính quỹ (`CreatorFundCalculator`), cách chốt kỳ hay cách chi trả.
- Không thêm so sánh kỳ trước hay biểu đồ theo thời gian cho ba khối mới.
- Không đổi schema, không migration.

**Phản mục tiêu**
- Không phân bổ quỹ chưa phân phối theo từng gói (không có cơ sở để chia); bảng theo gói dùng quỹ trích trước khi chốt.
- Không cho bộ lọc gói làm sai số tiền chi trả: chi trả không gắn với gói.

## 3. Phương án đã chọn

### 3.1 Quỹ chưa phân phối (M1)

Với mỗi kỳ đã chốt `p` (`CreatorEarningPeriod`, chưa xóa):

```
retained(p) = p.CreatorFundVnd − p.DistributedVnd            (≥ 0)
days(p)     = số ngày từ p.PeriodStart đến p.PeriodEnd, tính cả hai đầu
```

Với một cửa sổ `[from, toExclusive)` (tổng của kỳ, kỳ so sánh, hoặc một điểm biểu đồ):

```
overlapDays(p) = số ngày lịch của p nằm trong cửa sổ
undistributedFund = floor( Σ_p retained(p) × overlapDays(p) / days(p) )
platformProfit    = revenue − creatorFund + undistributedFund
```

- Cửa sổ không giao kỳ đã chốt nào (phần chưa chốt): `undistributedFund = 0`, lợi nhuận vẫn là ước tính `revenue − creatorFund`.
- Chia theo ngày vì quỹ đã chia theo ngày gói còn hạn; một kỳ chốt có thể ngắn hơn tháng (Admin bấm "Chốt kỳ ngay").
- Làm tròn xuống **một lần** cho mỗi cửa sổ. Tổng các điểm biểu đồ có thể lệch tổng của kỳ vài đồng, chấp nhận (giống `creatorFund`).
- **Khi có bộ lọc gói hoặc loại gói:** `undistributedFund = 0` và không cộng vào lợi nhuận, vì phần dư không gắn với gói. Giao diện ghi rõ (mục 3.5).
- Khóa `undistributedFund` có trong summary (có `Previous` khi so sánh) và trong mỗi điểm `series` / `previousSeries`.
- Hai giá trị `CreatorFundVnd` của kỳ chốt và `creatorFund` tính sống có thể khác nhau ở kỳ cũ chốt theo `FundBasis = PaidAt`. Chấp nhận: `undistributedFund` chỉ dùng số đã ghi lúc chốt.

### 3.2 Chi trả nhà sáng tạo (M2)

DTO mới `RevenueCreatorPayoutsDto` trong `RevenueStatsTabDto.CreatorPayouts`. Cửa sổ là `[from, toExclusive)` của bộ lọc thời gian. **Bỏ qua bộ lọc gói.**

| Trường | Cách tính |
|---|---|
| `ClosedEarningsVnd` | Σ `DistributedVnd` của kỳ có `ClosedAt` trong cửa sổ |
| `ClosedFundVnd` | Σ `CreatorFundVnd` của các kỳ đó |
| `RetainedFundVnd` | `ClosedFundVnd − ClosedEarningsVnd` |
| `PaidOutVnd` | Σ `−AmountVnd` của bút toán `Payout` có `CancelledAt == null` và `TransferredOn ?? CreatedAt` trong cửa sổ |
| `PayoutCount` | Số bút toán đó |
| `CreatorsPaid` | Số `CreatorUserId` khác nhau trong số đó |
| `OutstandingBalanceVnd` | Σ `AmountVnd` của mọi bút toán có `CreatedAt < toExclusive`, cộng theo creator, chỉ lấy creator có tổng > 0 |
| `CreatorsWithBalance` | Số creator có tổng > 0 ở dòng trên |

- Lần chi bị hủy: lần chi có `CancelledAt` không tính vào `PaidOutVnd`. Bút toán `PayoutReversal` vẫn tham gia số dư (đúng sổ cái).
- Preset "Tất cả": cửa sổ từ mốc đầu tiên của bộ lọc; số dư còn nợ là số dư hiện tại.

### 3.3 Chi tiết theo gói (M3)

DTO mới `RevenuePlanDetailDto` trong `RevenueStatsTabDto.PlanDetails`, **có tôn trọng bộ lọc gói**.

| Trường | Cách tính |
|---|---|
| `PlanId`, `PlanName`, `PlanType` | Từ gói |
| `PaidTransactions` | Số giao dịch `Paid` có `PaidAt` trong cửa sổ, của gói |
| `RevenueVnd` | Tổng tiền các giao dịch đó (cùng định nghĩa với `revenue`) |
| `CreatorFundVnd` | Quỹ trích từ giao dịch của gói rơi vào cửa sổ, cùng thuật toán `CreatorFundCalculator`, làm tròn xuống theo từng gói |
| `ProfitVnd` | `RevenueVnd − CreatorFundVnd` |
| `MarginPercent` | `ProfitVnd ÷ RevenueVnd × 100`, làm tròn 1 chữ số; `null` khi `RevenueVnd = 0` |

- Có dòng khi `RevenueVnd > 0` hoặc `CreatorFundVnd > 0`. Sắp xếp `RevenueVnd` giảm dần, rồi `PlanId` tăng dần.
- Thêm vào `CreatorFundCalculator` một hàm trả quỹ **theo gói** cho một cửa sổ (ví dụ `CalculateByPlanAsync(... (From, ToExclusive) window, includePlan, ct) → IReadOnlyDictionary<int, long>`), dùng chung phần lọc giao dịch và chia ngày với `CalculateManyAsync`; không nhân bản thuật toán. Kết quả `CalculateAsync` / `CalculateManyAsync` hiện có phải giữ nguyên.
- Tổng `CreatorFundVnd` các dòng có thể nhỏ hơn summary `creatorFund` tối đa (số gói − 1) đồng do làm tròn theo gói. Chấp nhận.
- Gói Add-on và Gói Creator có `CreatorFundVnd = 0`, tỉ suất 100%.
- Một gói có thể có `ProfitVnd < 0` (doanh thu theo ngày trả, quỹ theo ngày còn hạn); hiển thị như số âm của lợi nhuận.

### 3.4 Tình trạng giao dịch (M4)

DTO mới `RevenueTransactionHealthDto` trong `RevenueStatsTabDto.TransactionHealth`, **có tôn trọng bộ lọc gói**. Định nghĩa trùng `RevenueStatisticsService` (`TransactionStatusCountsDto` và phần xác nhận tay, dòng ~42–90):

| Trường | Cách tính |
|---|---|
| `Paid` | Giao dịch `Paid` có `PaidAt` trong cửa sổ |
| `Pending`, `Expired`, `MismatchAmount` | Giao dịch có trạng thái tương ứng, `CreatedAt` trong cửa sổ |
| `MismatchAmountVnd` | Tổng `Amount` của các giao dịch `MismatchAmount` ở dòng trên |
| `ManuallyMarkedPaid`, `ManuallyMarkedPaidVnd` | Trong số `Paid` ở trên, giao dịch có `AuditLog` `Action = "PaymentMarkedPaidManually"`, `EntityType = PaymentTransaction` |
| `PaymentSuccessRate` | Trong các giao dịch **tạo** trong cửa sổ, tỉ lệ đang ở `Paid`, ×100, làm tròn 1 chữ số; `null` khi không có giao dịch nào |

Không sửa `RevenueStatisticsService`. Nếu tách được phần tính chung thành hàm dùng lại mà không đổi hành vi của nó thì nên làm; nếu không, viết truy vấn riêng nhưng phải cùng định nghĩa, và test ở mục 6 chốt điều đó.

### 3.5 Giao diện (Frontend)

Trong tab Doanh thu, giữ nguyên 6 KPI và biểu đồ hiện có, thêm bên dưới theo thứ tự:

1. **Dòng phụ KPI Lợi nhuận nền tảng:**
   - `undistributedFund > 0`: "Doanh thu trừ quỹ nhà sáng tạo, đã cộng lại {tiền} quỹ chưa phân phối. Chưa trừ chi phí vận hành."
   - Có bộ lọc gói: "Doanh thu trừ quỹ nhà sáng tạo của các gói đang lọc. Chưa trừ chi phí vận hành."
   - Còn lại giữ câu hiện có.
2. **Chi tiết theo gói** (bảng, full width): Gói, Loại gói, Giao dịch, Doanh thu, Quỹ trích, Lợi nhuận, Tỉ suất. Số âm dùng `--danger`. Tỉ suất `null` hiện "—". Không có dòng nào: "Không có giao dịch trong kỳ."
3. **Tình trạng giao dịch** (khối nửa rộng): các ô số Đã thanh toán, Chờ thanh toán, Hết hạn, Sai số tiền (kèm số tiền), Admin xác nhận tay (kèm số tiền), Tỉ lệ thanh toán thành công.
4. **Chi trả nhà sáng tạo** (khối nửa rộng): Thu nhập đã chốt, Quỹ chưa phân phối (`RetainedFundVnd`), Đã chi (kèm "N lần cho M nhà sáng tạo"), Số dư còn nợ (kèm "M nhà sáng tạo"). Ghi chú nhỏ: "Không áp dụng bộ lọc gói."

- *Điều chỉnh khi review (2026-12-11):* để không có ô trống cạnh khối "Theo gói" (nửa rộng), thứ tự thực tế là: Theo gói | Tình trạng giao dịch (cùng hàng), Chi tiết theo gói (full), Chi trả nhà sáng tạo (full, 4 ô một hàng; màn hẹp 2 cột).
- Biểu đồ "Lợi nhuận nền tảng" tự dùng `platformProfit` mới của từng điểm, không cần đổi.
- Component mới, mỗi file dưới ~250 dòng, đặt trong `app/features/staff/admin-statistics/`: `RevenuePlanTable.tsx`, `RevenueTransactionHealth.tsx`, `RevenueCreatorPayouts.tsx`.
- Bảng dùng `<table>` có `<caption>` và `<th scope>`; mọi màu từ token; cỡ chữ theo `--fs-*`; chuỗi tiếng Việt viết trực tiếp.
- Ba trường mới là tùy chọn trong kiểu TypeScript; thiếu trường (backend cũ) thì không hiện khối tương ứng.

## 4. Quy tắc nghiệp vụ và trường hợp biên

1. Kỳ chốt có `CreatorFundVnd = 0`: `retained = 0`.
2. Kỳ chốt có `TotalValidReads = 0`: `DistributedVnd = 0`, toàn bộ quỹ là `retained`.
3. Cửa sổ cắt ngang kỳ chốt: chỉ tính phần ngày giao nhau (ví dụ kỳ 01–30/11, cửa sổ 16–30/11 → 15/30).
4. Kỳ chốt bị xóa mềm (`IsDeleted`) không tính.
5. Preset "Tất cả": `undistributedFund` = Σ `retained` của mọi kỳ chốt.
6. Bộ lọc gói bật: `undistributedFund = 0` ở summary và mọi điểm biểu đồ; `CreatorPayouts` vẫn trả đủ (không lọc).
7. Creator có số dư âm (không xảy ra trong luồng hiện tại) không cộng vào `OutstandingBalanceVnd`.
8. Gói đã ngừng bán nhưng có giao dịch trong kỳ vẫn có dòng.
9. Giao dịch `Paid` được Admin xác nhận tay vẫn nằm trong `Paid` và doanh thu, chỉ đếm riêng để đối chiếu.

## 5. File cần sửa

**Backend**
- `src/Core/StoryPlatform.Application/Features/AdminStatistics/Services/AdminStatisticsService.Revenue.cs`: `undistributedFund`, sửa `platformProfit`, ba khối mới.
- `src/Core/StoryPlatform.Application/Features/AdminStatistics/DTOs/RevenueStatsTabDtos.cs`: ba DTO mới và ba thuộc tính trên `RevenueStatsTabDto`.
- `src/Core/StoryPlatform.Application/Features/BusinessReports/Services/CreatorFundCalculator.cs`: hàm quỹ theo gói.
- Có thể thêm một file partial mới `AdminStatisticsService.RevenueDetails.cs` nếu `.Revenue.cs` quá dài.
- Test: `tests/StoryPlatform.UnitTests/Features/AdminStatistics/RevenueStatsTabTests.cs`, `tests/StoryPlatform.UnitTests/Features/BusinessReports/RevenueStatisticsServiceTests.cs` (hoặc test của calculator nếu có file riêng).

**Frontend** (`AI_Storytelling_Frontend/src`)
- `app/types/adminStatistics.ts`: kiểu cho ba trường mới.
- `app/features/staff/admin-statistics/RevenueStatsTab.tsx`: dòng phụ mới, gắn ba khối.
- Mới: `RevenuePlanTable.tsx`, `RevenueTransactionHealth.tsx`, `RevenueCreatorPayouts.tsx` (cùng thư mục).
- `app/styles/features/staff/admin-statistics/AdminStatistics.css`.
- Test: `tests/unit/staff/revenueStatsTab.test.tsx` (và file test mới cho component nếu cần).

## 6. Test cần viết

**Backend**
1. Kỳ chốt 01–30/11, quỹ 300.000, đã phân phối 240.000; cửa sổ 01–30/11, không lọc → `undistributedFund = 60.000`, `platformProfit = revenue − creatorFund + 60.000`.
2. Cùng kỳ, cửa sổ 16–30/11 → `undistributedFund = 30.000`.
3. Kỳ không có lượt hợp lệ (`DistributedVnd = 0`) → toàn bộ quỹ được cộng lại.
4. Không có kỳ chốt → `undistributedFund = 0`, lợi nhuận như cũ.
5. Có `PlanIds` hoặc `PlanTypes` → `undistributedFund = 0` ở summary và series.
6. Mỗi điểm series: `platformProfit = revenue − creatorFund + undistributedFund`; khóa có trong `previousSeries` khi so sánh; summary có `Previous`.
7. Kỳ chốt `IsDeleted` không tính.
8. Chi trả: một lần chi trong cửa sổ, một lần chi bị hủy, một lần chi ngoài cửa sổ → `PaidOutVnd`, `PayoutCount`, `CreatorsPaid` chỉ tính lần đầu.
9. Số dư còn nợ: thu nhập 100.000 − chi 60.000 → 40.000; thêm lần hủy chi 60.000 → 100.000; bút toán sau `toExclusive` không tính.
10. Chi trả không đổi khi bật bộ lọc gói.
11. Chi tiết theo gói: Gói Đọc có quỹ, Add-on không có quỹ → tỉ suất Add-on 100, Gói Đọc `(doanh thu − quỹ)/doanh thu`; sắp xếp đúng; bộ lọc gói chỉ giữ gói được chọn.
12. Gói chỉ có quỹ (giao dịch trả trước kỳ, gói còn hạn trong kỳ) → có dòng, `RevenueVnd = 0`, `MarginPercent = null`, `ProfitVnd < 0`.
13. Quỹ theo gói: tổng các gói ≤ `CalculateAsync` cùng cửa sổ và chênh không quá (số gói − 1); `CalculateAsync` / `CalculateManyAsync` giữ nguyên kết quả (test hiện có không đổi).
14. Tình trạng giao dịch: cùng bộ dữ liệu, các số khớp `RevenueStatisticsService.TransactionsByStatus` và phần xác nhận tay; `PaymentSuccessRate` đúng và `null` khi không có giao dịch.
15. Test danh sách khóa chính xác (`Summary_DoesNotContainOperationalKeys`, `AssertSeriesKeys`): chỉ bổ sung `undistributedFund`.

**Frontend**
16. Bảng theo gói hiện đúng cột, số âm có lớp màu nguy hiểm, tỉ suất `null` hiện "—", không có dòng hiện câu trống.
17. Khối tình trạng giao dịch hiện đủ 6 ô và số tiền đi kèm.
18. Khối chi trả hiện 4 ô, câu "N lần cho M nhà sáng tạo" và ghi chú bộ lọc.
19. Dòng phụ Lợi nhuận đổi theo ba trường hợp ở 3.5.
20. Thiếu ba trường mới trong dữ liệu → không lỗi, không hiện khối.

Test hiện có giữ nguyên kỳ vọng, trừ test danh sách khóa ở mục 15.

## 7. Tài liệu cần cập nhật

- Spec `2026-12-11-admin-revenue-platform-profit-design.md`: thêm một dòng trỏ sang spec này cho công thức `platformProfit` mới.

## 8. Ràng buộc

- Không đổi route, không migration; chỉ thêm trường vào DTO trả về.
- Mỗi lần gọi tab tải dữ liệu kỳ chốt, bút toán và audit log tối đa một lần; không truy vấn theo vòng lặp từng gói hay từng điểm biểu đồ.
- Không đọc hay in `appsettings.*.json`, `.env`, connection string.
- Không ảnh hưởng luồng nội dung cho trẻ.
