# Thống kê Admin: sửa 5 lỗi và bỏ phần lặp

- Ngày: 26/12/2026 · Trạng thái: đã duyệt ngày 26/12/2026
- Repo: `AI_Storytelling_Backend` (B) và `AI_Storytelling_Frontend` (F, đường dẫn tính từ `src/`)
- Liên quan: `2026-12-09-admin-stats-use-closed-periods-design.md`, `2026-12-11-admin-revenue-platform-profit-design.md`, `2026-12-11-admin-revenue-profit-details-design.md`

## 1. Lý do

Rà soát ngày 26/12/2026 trên app thật (DB local, tài khoản admin) cho thấy:

| # | Lỗi | Bằng chứng | Nguyên nhân |
|---|---|---|---|
| 1 | Quỹ tác giả lệch giữa hai tab | 27/11–26/12: Doanh thu 679.294 đ, Tác giả 614.756 đ | Tab Tác giả dùng `RevenueStatisticsService` (ngày đã chốt lấy quỹ đã lưu). Tab Doanh thu gọi thẳng `CreatorFundCalculator`, bỏ qua quỹ đã lưu. Trái phản mục tiêu của spec 09/12 |
| 2 | Báo cáo nội dung bị giấu | 13–19/12 có 1 báo cáo nhưng tab ghi "Chưa có dữ liệu trong kỳ này" | `StatsTabResults` chỉ xét các thẻ KPI, mà thẻ không gồm báo cáo |
| 3 | Biểu đồ doanh thu bị cắt bên phải | 1280px: mất khoảng 5 ngày cuối và trục giao dịch. 375px: thấy 10/30 ngày. Khung chú thích che cột | `RevenueTransactionsChart` vẽ cố định 760px với `slice` |
| 4 | Mũi tên lợi nhuận ngược khi kỳ trước âm | Lỗ ít hơn kỳ trước vẫn hiện "▼ 45,1 %" đỏ | `ChangePercent` chia cho số âm |
| 5 | Lọc gói ra hai số giao dịch | Lọc Gói Đọc: 12 và 142 | `RevenueFactsBlock` không nhận bộ lọc gói |

Ngoài ra trang lặp nhiều số (nhất là tab Doanh thu) và có vài nhãn dễ hiểu sai.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Sửa 5 lỗi trên.
- Mỗi số chỉ hiện một lần trong một tab.
- Sửa các nhãn dễ hiểu sai nêu ở mục 5.

**Không làm (để đợt sau)**
- Chỉ số mới: lợi nhuận sau chi phí AI, gói đang hoạt động, tỉ lệ lỗi AI, số đang chờ duyệt, số dư từng tác giả, thẻ KPI "Báo cáo nội dung".
- Đổi cách tính quỹ, chốt kỳ, chi trả; đổi schema.
- Báo cáo đã lưu (`AdminReportDetail`) và trang Tổng quan.

**Phản mục tiêu**
- Hai tab hiện hai số quỹ khác nhau cho cùng một khoảng, khi không lọc gói.
- Ẩn dữ liệu an toàn trẻ em hoặc tiền còn nợ chỉ vì các thẻ KPI bằng 0.
- Lộ tên phụ huynh ở danh sách truyện (danh sách này dùng chung với Moderator).

## 3. Phương án

| Phương án | Đánh giá |
|---|---|
| A. Chỉ thêm ghi chú giải thích chỗ lệch | Loại: số vẫn sai, trang dài thêm |
| **B. Sửa tại nguồn và bỏ khối lặp (đã chọn)** | Một định nghĩa cho mỗi số; ít thay đổi |
| C. Thiết kế lại cả trang kèm chỉ số mới | Để đợt 3 |

Người dùng chọn B ngày 26/12/2026 ("Sửa lỗi và gọn").

## 4. Sửa 5 lỗi

### 4.1 Lỗi 1: một cách tính quỹ (B)
- Chuyển thuật toán ở `RevenueStatisticsService.CalculateCreatorFundAsync` sang `CreatorFundCalculator`, nhận **nhiều cửa sổ**:

```csharp
/// Ngày đã chốt lấy quỹ đã lưu (chia theo ngày), ngày chưa chốt tính bằng CalculateManyAsync.
public static Task<IReadOnlyList<long>> CalculateWithClosedPeriodsAsync(
    IUnitOfWork unitOfWork, PlanSettings settings, IReadOnlyDictionary<int, SubscriptionPlan> plans,
    IReadOnlyList<(DateTime From, DateTime ToExclusive)> windows,
    CancellationToken cancellationToken = default)
```

- Mỗi cửa sổ cho đúng kết quả của thuật toán hiện tại, kể cả cách làm tròn xuống từng đoạn. Đọc kỳ chốt một lần; gom mọi đoạn chưa chốt vào **một** lần `CalculateManyAsync`. Không truy vấn trong vòng lặp cửa sổ. Bỏ qua kỳ `IsDeleted`.
- `RevenueStatisticsService` gọi hàm này với một cửa sổ. Kết quả không đổi.
- `AdminStatisticsService.Revenue`:
  - **Không lọc gói:** dùng hàm này cho summary, kỳ trước và mọi điểm biểu đồ.
  - **Có lọc gói hoặc loại gói:** giữ `CalculateManyAsync(includePlan)` như cũ, vì quỹ đã lưu không tách theo gói.
- Công thức `platformProfit = revenue − creatorFund + undistributedFund` giữ nguyên.
- `PlanDetails` giữ cách tính cũ. Dưới bảng "Chi tiết theo gói" (F) thêm ghi chú: `Quỹ trích của từng gói là số ước tính, không gồm quỹ chưa phân phối. Tổng có thể khác thẻ Quỹ tác giả và Lợi nhuận.`

### 4.2 Lỗi 2: không giấu dữ liệu (F)
- `StatsTabResults` nhận thêm `hasOtherData?: boolean`. Chỉ hiện trạng thái trống khi mọi KPI bằng 0 **và** `hasOtherData` không đúng.
- **AI & an toàn:** đúng khi `contentReports > 0`, hoặc `aiStoriesCreated > 0`, hoặc có dòng khác 0 trong `pipeline` hay `byReviewOutcome`.
- **Doanh thu:** đúng khi một trường bất kỳ của `transactionHealth` (trừ tỉ lệ) hoặc `creatorPayouts` khác 0.
- Tab khác không truyền, giữ hành vi cũ.

### 4.3 Lỗi 3: biểu đồ doanh thu (F)
- `RevenueTransactionsChart` đo bề rộng bằng `ResizeObserver` như `SeriesChart`. Chưa đo được thì dùng 760.
- Lề trái `min(76, width / 3)`, lề phải đủ cho trục giao dịch (46px). Mọi cột, chấm và trục phải nằm trong khung ở 300px trở lên.
- Chú thích là một dòng riêng giữa chú giải và vùng vẽ, nên không đè lên cột ở mọi bề rộng, kể cả khi có số kỳ trước.
- Điểm chọn mặc định là ngày có doanh thu cao nhất (hòa thì lấy ngày sớm nhất).
- Bấm (`onClick`) cũng chọn điểm, để dùng được trên màn cảm ứng.
- Trục giao dịch có 4 khoảng chia số nguyên (đỉnh là bội của 4), để không còn mức lẻ như 1,25 giao dịch.

### 4.4 Lỗi 4: phần trăm khi số âm (B)
- `ChangePercent = (value − previous) / |previous| × 100`. Với `previous > 0` kết quả không đổi.

| Trước → nay | Kết quả |
|---|---|
| −158.000 → −86.900 | +45,0 (▲, xanh) |
| −100 → −150 | −50,0 (▼, đỏ) |
| −100 → 50 | +150,0 |

### 4.5 Lỗi 5: bỏ khối không theo bộ lọc (F)
- Bỏ `RevenueFactsBlock` khỏi tab Doanh thu. Khối "Tình trạng giao dịch" đã có đủ số và theo đúng bộ lọc gói.

## 5. Gọn trang và sửa nhãn (F, trừ mục ghi B)

### Doanh thu
Thứ tự sau khi sửa: 6 thẻ → biểu đồ và "Theo loại gói" → "Chi tiết theo gói" → "Tình trạng giao dịch" → "Chi trả tác giả".

- Bỏ biểu đồ "Theo gói" (trùng cột Doanh thu của bảng). Khối "Tình trạng giao dịch" thành toàn chiều rộng.
- Bỏ nhóm "Giao dịch", "Mua lại và trích quỹ". Tỉ lệ trích quỹ xem ở Cấu hình hệ thống.
- Thẻ "Tỉ lệ mua lại" có dòng phụ `{repeatBuyingParents} trên {buyingParents} phụ huynh đã mua từ 2 lần`.
- "Chi trả tác giả": ghi chú thành `Thu nhập đã chốt và quỹ chưa phân phối tính theo ngày chốt kỳ. Không áp dụng bộ lọc gói.`
- Thẻ "Quỹ tác giả", dòng phụ: `Phần trích từ các gói của phụ huynh, chia theo ngày dùng. Ngày đã chốt lấy đúng quỹ lúc chốt.` Khi lọc gói bỏ câu thứ hai.

### Chi phí AI
- Thêm khối "Lượt tạo truyện AI" (chuyển từ Doanh thu) ở cuối tab, **ngoài** `StatsTabResults`, để vẫn hiện khi chưa có chi phí. Gồm: tổng đã cấp, đã dùng, đã cấp theo nguồn. Ghi chú `Không áp dụng bộ lọc phạm vi.`
- Biểu tượng, nhãn và số nằm sát nhau. Hiện dòng phụ dài đẩy chúng ra xa: sửa bằng CSS trong `.admin-stats-fact-metrics`, không đổi `StatCard`.
- "Cấu hình hiện tại" rút còn dòng `Ngân sách: N token / lượt`, thêm `Còn đơn giá chưa nhập` khi có giá bằng 0, và nút chỉnh như cũ. Bỏ bảng đơn giá.

### Toàn cảnh
- Bỏ khối "Cần xử lý" (đã có ở trang Tổng quan và menu). Xoá `AttentionList.tsx`, CSS và test riêng của nó; bỏ dòng nạp trong `staffStyles.ts`; bỏ trường hợp "Thống kê" trong `adminTodoLinks.test.tsx`. Giữ `adminTodo.ts`.
- Khối "Tài khoản" bỏ thẻ "Đăng ký mới" (đã có ở phễu và biểu đồ). Bỏ luôn prop `skipActive` và thẻ "Đang hoạt động", vì không nơi nào khác dùng.

### Bé học tập (dùng chung với Moderator)
- "Truyện được đọc nhiều nhất": nhãn là `{tên truyện} · {tác giả}`.
  - B: `TopStoryDto` thêm `AuthorName`. Truyện `Scope = Creator` của nhà sáng tạo: `FullName`, trống thì `Username`. Truyện cộng đồng do phụ huynh chia sẻ: `StoryService.CommunityParentAuthorName` ("Phụ huynh"). Truyện gia đình (`Scope = Parent`): `null`.
  - F: `authorName` là tùy chọn. Truyện gia đình ghi `Truyện gia đình`; thiếu dữ liệu thì chỉ hiện tên truyện.
- Phần trăm của danh sách này chia cho **tổng lượt đọc hoàn thành trong kỳ** (`shareTotal`), không phải tổng của top 10.
- Khối độ tuổi dùng `RankedBars`, chuyển lên cột bên cạnh biểu đồ, dưới "Điểm quiz mỗi lượt đọc".

### AI & an toàn
- Nhãn kết quả duyệt: `Cleared` → `Cho qua sau kiểm tra`, `Blocked` → `Chặn sau kiểm tra`. Hai trạng thái này là kết quả kiểm tra vùng xám, khác `Đã duyệt` và `Bị từ chối`.

### Tác giả
- Nhãn `creatorFund` thành "Quỹ tác giả" trong `SUMMARY_LABEL`; bỏ `summaryLabels` riêng ở tab Doanh thu.
- Thẻ "Quỹ tác giả" và "Lượt AI đã dùng" có dòng phụ `Toàn hệ thống, không theo bộ lọc tác giả`.
- Cột "Thu nhập": hiện dòng nhỏ `Đã chốt X · Ước tính Y` ngay trong ô, thay cho `title`, để xem được trên điện thoại. Thiếu một trong hai số thì không hiện dòng này.

### Chung
- Thẻ tỉ lệ (`repeatRate`, `approvalRate`, `quizAccuracy`) hiện mức thay đổi theo **điểm phần trăm**: `▲ 27,5 điểm`, trình đọc màn hình đọc "tăng 27,5 điểm phần trăm". Tính từ `value − previous`. Kỳ trước bằng 0 giữ cách hiện cũ ("Mới" hoặc "—"). Hướng và màu theo hiệu số.
- `StatTabs` cuộn ngang tab đang chọn vào khung nhìn khi mở và khi đổi tab. Chỉ cuộn thanh tab, không cuộn trang.

## 6. Trường hợp biên

| Tình huống | Kỳ vọng |
|---|---|
| Kỳ gồm ngày đã chốt và chưa chốt, không lọc | Quỹ ở Doanh thu bằng quỹ ở Tác giả, từng đồng |
| Kỳ chốt nằm một phần trong khoảng | Chia theo ngày, làm tròn xuống, giống `RevenueStatisticsService` |
| Tổng các điểm biểu đồ lệch vài đồng với thẻ | Chấp nhận, do làm tròn từng điểm |
| Có lọc gói | Quỹ ước tính theo gói, `undistributedFund = 0` như cũ |
| Không KPI, không báo cáo, không tiền nợ | Vẫn hiện trạng thái trống |
| Mọi ngày doanh thu bằng 0 | Biểu đồ chọn ngày đầu, không lỗi |
| Backend cũ thiếu `authorName` | Hiện tên truyện như trước |

## 7. File cần sửa

**Backend** (`src/Core/StoryPlatform.Application/Features/`)
- `BusinessReports/Services/CreatorFundCalculator.cs`, `RevenueStatisticsService.cs`
- `AdminStatistics/Services/AdminStatisticsService.Revenue.cs`, `AdminStatisticsService.Learning.cs`
- `AdminStatistics/StatBuckets.cs`, `AdminStatistics/DTOs/AdminStatisticsDtos.cs`

**Frontend** (`app/`)
- `features/staff/admin-statistics/`: `StatsSeriesSection.tsx`, `RevenueStatsTab.tsx`, `RevenuePlanTable.tsx`, `RevenueTransactionHealth.tsx`, `RevenueCreatorPayouts.tsx`, `FinanceFacts.tsx`, `OverviewStatsTab.tsx`, `LearningStatsTab.tsx`, `AiSafetyStatsTab.tsx`, `AiCostStatsTab.tsx`, `AiCostBudgetPanel.tsx`, `CreatorsStatsTab.tsx`, `CreatorStatsTable.tsx`, `statLabels.ts`
- `components/stats/`: `RevenueTransactionsChart.tsx`, `KpiCard.tsx`, `StatTabs.tsx`; xoá `AttentionList.tsx`
- `styles/`: `features/staff/admin-statistics/AdminStatistics.css`, `components/stats/SeriesChart.css`, `components/stats/StatTabs.css`; xoá `components/stats/AttentionList.css`
- `features/staff/staffStyles.ts`, `types/adminStatistics.ts`

`FinanceFacts.tsx`: chỉ hai tab Thống kê dùng file này (báo cáo đã lưu tự vẽ riêng, chú thích trong code đã cũ). Thay `RevenueFacts`/`RevenueFactsBlock` bằng `AiCreditFacts`/`AiCreditFactsBlock`, chỉ còn nhóm "Lượt tạo truyện AI"; xoá các nhóm khác và prop `totals`.

## 8. Test

**Backend**
1. `CreatorFund_ClosedPeriod_MatchesRevenueStatisticsService`: có kỳ chốt với quỹ lưu khác quỹ tính lại, xét trọn kỳ, một phần kỳ và khoảng trộn; summary bằng `RevenueStatisticsService`, cả kỳ trước.
2. `CreatorFund_ClosedPeriod_SeriesUsesStoredFund`: mỗi điểm bằng kết quả tính riêng cho cửa sổ đó.
3. `CreatorFund_PlanFilter_IgnoresStoredFund`: có kỳ chốt, lọc gói vẫn ra số ước tính.
4. `CalculateWithClosedPeriods_ManyWindows_MatchesSingleWindow`.
5. `ChangePercent_Cases`: thêm ba dòng ở mục 4.4.
6. `TopStories_AuthorName`: nhà sáng tạo có tên, trống tên thì dùng username; phụ huynh chia sẻ ra "Phụ huynh"; truyện gia đình ra `null`.

**Frontend**
7. AI & an toàn: bốn KPI bằng 0, có 1 báo cáo → hiện lý do báo cáo, không hiện trạng thái trống. Mọi thứ bằng 0 → trạng thái trống.
8. Doanh thu: KPI bằng 0, còn số dư nợ → vẫn hiện "Chi trả tác giả".
9. Biểu đồ ở 300px và 760px: mọi cột và nhãn trục phải nằm trong khung; chọn mặc định ngày cao nhất; bấm thì đổi chú thích.
10. Doanh thu: không còn "Theo gói", "Admin đánh dấu tay", "Trích quỹ Gói Đọc"; dòng phụ mua lại đúng.
11. Chi phí AI: khối lượt AI hiện cả khi KPI bằng 0; cấu hình chỉ còn một dòng.
12. Toàn cảnh: không còn "Cần xử lý" và "Đăng ký mới"; vẫn có Tổng phụ huynh, Bị khoá, Hồ sơ bé.
13. Bé học tập: nhãn có tác giả; phần trăm chia cho tổng lượt đọc.
14. `KpiCard`: tỉ lệ 27,0 → 54,5 hiện `27,5 điểm`; số thường vẫn hiện `%`.
15. Bảng Tác giả: dòng "Đã chốt · Ước tính" hiện trong ô.
16. `StatTabs`: gọi cuộn đúng tab đang chọn.

**Test cũ được phép đổi kỳ vọng**, chỉ ở phần nêu trên:
- `revenueStatsTab` (khối "Theo gói", dòng phụ quỹ), `overviewStatsTab` ("Cần xử lý"), `financeFacts` (viết lại theo hai khối còn lại), `aiCostStatsTab` (cấu hình và đơn giá), `aiSafetyStatsTab` (trạng thái trống, nhãn duyệt), `learningStatsTab` (độ tuổi), `creatorsStatsTab` (nhãn quỹ, `title` thu nhập), `adminTodoLinks`, `attentionList` (xoá).

Test cũ khác hỏng thì dừng và báo.

**Lệnh**
- Backend: `dotnet build StoryPlatform.slnx`; `dotnet test tests/StoryPlatform.UnitTests`
- Frontend, trong `src`: `npx vitest run tests`; `npm run lint`; `npm run build`

**Kiểm tay:** 1280px và 375px, sáng và tối. So quỹ hai tab ở kỳ 30 ngày; mở kỳ 13–19/12 ở AI & an toàn; lọc Gói Đọc ở Doanh thu. Tab Chi phí AI chưa có dữ liệu local nên cần fixture hoặc môi trường có số liệu.

## 9. Tài liệu
- `docs/API_FRONTEND_ACTOR_FLOWS.md` (AD2): `changePercent` khi kỳ trước âm; `topStories[].authorName`; quỹ tab Doanh thu; bỏ dòng về "Cần xử lý".
- `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`: quỹ của tab Doanh thu theo kỳ chốt.
- Spec `2026-12-11-admin-revenue-platform-profit-design.md`: ghi chú cách tính quỹ được thay bởi mục 4.1.

## 10. Ràng buộc
- Không đổi route hay schema, không migration. DTO chỉ thêm `authorName`.
- Hai repo làm song song được; deploy theo thứ tự nào cũng chạy.
- Làm trên nhánh mới từ `main` ở cả hai repo. Không commit hay push khi người dùng chưa yêu cầu.
- Màu và cỡ chữ chỉ dùng token; chữ hiển thị bằng tiếng Việt.
