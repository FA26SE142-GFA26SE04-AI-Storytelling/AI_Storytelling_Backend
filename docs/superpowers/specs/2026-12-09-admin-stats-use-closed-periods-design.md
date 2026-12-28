# Thống kê Admin dùng số đã chốt cho những ngày đã chốt

Ngày: 09/12/2026 · Trạng thái: chờ duyệt · Phạm vi: `AI_Storytelling_Backend`, `AI_Storytelling_Frontend`
Tiếp nối: `2026-12-09-creator-estimate-uses-closed-periods-design.md` (màn Creator đã dùng số đã chốt).

## 1. Lý do

Sau khi sửa màn Creator, màn Admin vẫn tính lại quỹ và thu nhập theo cài đặt hiện tại. Ví dụ tháng 11 trên taletale.site:

| Nơi | Quỹ tháng 11 | Thu nhập creator #15 |
|---|---|---|
| Lúc chốt kỳ (30/11, đã cộng vào số dư) | 88.500 đ | 88.500 đ |
| Màn Creator (sau spec trước) | (không hiện) | 88.500 đ |
| Admin → Thống kê → Doanh thu | **118.200 đ** | — |
| Admin → Thống kê → Creator | **118.200 đ** | **118.200 đ** |

Nguyên nhân: `CreatorFundCalculator` áp tỷ lệ quỹ **hiện tại** (Gói Sáng tạo 20% từ 08/12) cho cả những ngày đã chốt. Spec `2026-12-08-creator-fund-by-cycle-days-design.md` mục 4.2 đã ghi "kỳ đã chốt giữ số đã lưu", nhưng code chưa làm. Còn `GetAdminActivityAsync` thì chia quỹ cho creator bằng công thức, không đọc bút toán đã cộng.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
1. Quỹ nhà sáng tạo của một khoảng thời gian: ngày đã chốt lấy **quỹ đã lưu lúc chốt**, ngày chưa chốt tính như hiện nay.
2. Thu nhập từng creator trên màn Admin dùng đúng cách của màn Creator: ngày đã chốt lấy bút toán, ngày chưa chốt ước tính tới hết hôm nay.
3. Mọi nơi dùng quỹ (màn Doanh thu, màn Creator của Admin, báo cáo **mới** tạo) ra cùng một số cho cùng một khoảng.

**Không làm**
- Không đổi cách chốt kỳ, `GetPeriodEarningsAsync`, `CreatorPayoutService`.
- Không sửa báo cáo đã lưu (snapshot) hay kỳ đã chốt.
- Không đổi các số kế toán khác của màn Doanh thu (doanh thu, số giao dịch… vẫn theo `PaidAt`).
- Không đổi màn Creator (đã làm ở spec trước), trừ việc dùng chung hàm tính (mục 4.3).

**Phản mục tiêu**
- Chốt kỳ cộng sai tiền vì quỹ của ngày chưa chốt bị lẫn số đã lưu.
- Màn Doanh thu và màn Creator của Admin hiện hai số quỹ khác nhau cho cùng một khoảng.
- Đổi tỷ lệ quỹ làm thay đổi quỹ hoặc thu nhập của tháng đã chốt.

## 3. Phương án

| Phương án | Kết quả |
|---|---|
| A. Chỉ sửa màn Creator của Admin | Bị loại: màn Doanh thu vẫn hiện 118.200 đ cho tháng 11 |
| **B. Sửa ở chỗ tính quỹ + thu nhập Admin dùng chung cách của màn Creator (đã chọn)** | Mọi màn ra cùng số |

Người dùng chọn B ngày 09/12/2026.

**Đề xuất của Claude** (nêu khi trình bày phương án; người dùng duyệt cùng spec này): quỹ của khoảng có ngày tương lai trên màn Doanh thu **vẫn tính cả những ngày chưa tới**, vì đây là số kế toán (tiền phụ huynh đã trả, phân bổ theo ngày dùng gói). Chỉ **thu nhập** của creator mới tính tới hôm nay. Vì vậy với tháng hiện tại, tổng thu nhập creator có thể nhỏ hơn quỹ.

## 4. Quy tắc nghiệp vụ

### 4.1 Quỹ của một khoảng `[from, lastDay]` (`RevenueStatisticsService.GetAsync`)
- Lấy các `CreatorEarningPeriod` giao với khoảng.
- **Phần đã chốt**, với mỗi kỳ `P`:
  - Kỳ nằm trọn trong khoảng: cộng `P.CreatorFundVnd`.
  - Kỳ nằm một phần: cộng `floor(P.CreatorFundVnd × sốNgàyGiao / sốNgàyCủaKỳ)`. Chia theo **ngày**, không theo lượt, vì quỹ là của cả nền tảng và service doanh thu không đếm lượt đọc.
- **Phần chưa chốt:** các đoạn ngày trong khoảng không thuộc kỳ nào (có thể ở trước kỳ đầu tiên hoặc sau kỳ cuối). Mỗi đoạn tính bằng `CreatorFundCalculator.CalculateAsync` như hiện nay. Không cắt tới hôm nay.
- `CreatorFundVnd = phần đã chốt + phần chưa chốt`.
- Tính phần chưa chốt theo từng đoạn rồi cộng, mỗi đoạn làm tròn xuống. Có thể lệch vài đồng so với tính một lần; chấp nhận.

Hệ quả cần giữ: chốt kỳ (`GetPeriodEarningsAsync`) và phần chưa chốt của màn Creator chỉ hỏi quỹ của **ngày chưa chốt**, nên kết quả không đổi so với hiện nay.

### 4.2 Thu nhập từng creator trên màn Admin (`GetAdminActivityAsync`)
Mỗi creator dùng đúng quy tắc 4.1–4.4 của spec màn Creator:
- Ngày đã chốt: tổng bút toán `PeriodEarning` của creator đó trong các kỳ chạm khoảng. Kỳ nằm một phần thì chia theo lượt của chính creator (không có lượt thì chia theo ngày). **Từ 2026-12-28:** luôn chia theo ngày, để đổi cài đặt lượt đọc không làm đổi số đã chốt.
- Ngày chưa chốt: `Share(lượt của creator, quỹ của đoạn chưa chốt tới hôm nay, tổng lượt mọi creator trong đoạn đó)`.
- `EstimatedEarningsVnd` của dòng = tổng hai phần. Thêm `ClosedEarningsVnd`, `UnclosedEstimatedEarningsVnd` vào dòng.
- `AdminCreatorStatisticsDto.EstimatedEarningsVnd` = tổng các dòng. Thêm `ClosedEarningsVnd`, `UnclosedEstimatedEarningsVnd`, `ClosedThrough` ở cấp tổng.
- `AdminCreatorStatisticsDto.CreatorFundVnd` vẫn lấy từ `RevenueStatisticsService` (đã đúng theo 4.1).
- `ValidReads` của dòng giữ cách đếm hiện tại cho cả khoảng (không cắt tới hôm nay), để các biểu đồ hoạt động không đổi. Chỉ phần tiền dùng lượt tới hôm nay.

### 4.3 Một chỗ tính duy nhất
Logic "chia đã chốt / chưa chốt" hiện nằm trong `GetRevenueAsync`. Tách thành một hàm private dùng chung trong `CreatorStatisticsService`, tính cho **nhiều creator một lần** (đọc kỳ, bút toán, lượt đọc và quỹ một lần). Cả `GetRevenueAsync` (một creator, có thể lọc truyện) và `GetAdminActivityAsync` (mọi creator) đều gọi hàm này. Kết quả của `GetRevenueAsync` phải giữ nguyên: mọi test hiện có của nó pass mà không sửa.

### 4.4 Báo cáo đã lưu
Báo cáo tạo **sau** thay đổi tự dùng số mới, vì chụp từ `RevenueStatisticsService` và `GetAdminOverviewAsync`. Báo cáo cũ giữ nguyên.

## 5. Frontend (`AI_Storytelling_Frontend/src`)

- `app/types/creatorAdmin.ts` (kiểu dòng ở dòng 147, kiểu tổng ở dòng 164): thêm `closedEarningsVnd?`, `unclosedEstimatedEarningsVnd?` cho dòng, và ba trường tổng tương tự spec trước. Để optional.
- `app/features/staff/admin-statistics/CreatorStatsTable.tsx`: cột "Thu nhập dự kiến" đổi thành **"Thu nhập"**, ô vẫn hiện `estimatedEarningsVnd`. Thêm `title` cho ô: `Đã chốt {money(closed)} · Ước tính chưa chốt {money(unclosed)}` khi có số liệu.
- `AdminReportDetailDialog.tsx`: không đổi (báo cáo là ảnh chụp).
- Màn Doanh thu và thẻ "Quỹ chi trả": không đổi giao diện. Nếu thẻ quỹ có chỗ `info`, thêm câu `Ngày đã chốt lấy đúng quỹ lúc chốt kỳ.`; không có thì bỏ qua.

## 6. Trường hợp biên

| Tình huống | Kỳ vọng |
|---|---|
| Tháng 11 đã chốt trọn (quỹ lưu 88.500), tỷ lệ đổi sau đó | Quỹ tháng 11 = 88.500 ở màn Doanh thu và màn Creator của Admin |
| Khoảng gồm tháng 10 (chưa từng chốt) và tháng 11 (đã chốt) | Tháng 10 tính bằng calculator, tháng 11 lấy số lưu |
| Kỳ 08/11–07/12 nằm một phần trong tháng 12 | Quỹ: chia theo ngày (7/30). Thu nhập creator: chia theo lượt của creator |
| Tháng hiện tại, chưa chốt | Quỹ: tính cả tháng như cũ. Thu nhập: tới hôm nay |
| Chốt kỳ ngay | Cộng tiền như trước, vì chỉ hỏi quỹ của ngày chưa chốt |

## 7. Test

### Backend
- `tests/StoryPlatform.UnitTests/Features/BusinessReports/RevenueStatisticsServiceTests.cs`:
  1. `CreatorFund_FullyClosedPeriod_UsesStoredFund_EvenAfterRateChange`: kỳ 01–30/11 lưu quỹ 88500; giao dịch Gói Sáng tạo trong tháng; tỷ lệ hiện tại 20% → `CreatorFundVnd(01–30/11) == 88500`.
  2. `CreatorFund_PartlyClosedPeriod_ProratesStoredFundByDays`: kỳ 08/11–07/12 lưu 3000; xem 01–31/12, không giao dịch nào khác → phần đã chốt `floor(3000 × 7 / 30) = 700`.
  3. `CreatorFund_MixedRange_AddsCalculatedUnclosedDays`: khoảng gồm đoạn chưa chốt trước và sau một kỳ đã chốt → tổng = số lưu + calculator của từng đoạn.
- `tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`:
  4. `GetAdminOverviewAsync_RowEarnings_MatchCreatorRevenue`: cùng dữ liệu (một kỳ đã chốt có bút toán và ngày chưa chốt có lượt), mỗi dòng Admin có `EstimatedEarningsVnd`, `ClosedEarningsVnd`, `UnclosedEstimatedEarningsVnd` bằng đúng `GetRevenueAsync` của creator đó.
  5. `GetAdminOverviewAsync_FundMatchesRevenueStatistics`: `CreatorFundVnd` bằng `RevenueStatisticsService.GetAsync` cùng khoảng.
  6. `ClosePeriod_AfterChange_CreditsSameAmounts`: hoặc chứng minh bằng test hiện có của chốt kỳ. Nếu đã có test kiểm số tiền cộng khi chốt và vẫn pass thì không cần test mới; ghi rõ test nào.
- Test cũ của `GetRevenueAsync` và chốt kỳ phải pass **không sửa**.
- Test cũ của `RevenueStatisticsService`, `RevenueStatsTabTests`, `CreatorsStatsTabTests`, `BusinessReport*` có dựng kỳ đã chốt mà kỳ vọng quỹ tính lại: **dừng và báo**, không tự đổi số. Claude quyết định và ghi vào spec.

- (Quyết định khi review, 09/12/2026) Ba test cũ `CreatorFund_PaymentInsideClosedPaidAtPeriod_StaysAtPaidAt`, `CreatorFund_SubRangeOfClosedPaidAtPeriod_KeepsPaymentOnPaidAtDay`, `CreatorFund_PaymentInsideClosedCycleDaysPeriod_StillSplitsByTime` hỏng vì chúng kiểm **cách calculator xử lý ngày đã chốt** qua `RevenueStatisticsService`, mà nay service lấy số lưu cho những ngày đó. Quy tắc calculator (`FundBasis` PaidAt/CycleDays) vẫn còn dùng cho đoạn chưa chốt nằm sau kỳ cũ, nên phải giữ phép kiểm. Cách xử lý: giữ nguyên fixture và **mọi số kỳ vọng**, chỉ đổi lời gọi từ `_sut.GetAsync(...)` sang gọi thẳng `CreatorFundCalculator.CalculateAsync(...)` cùng khoảng (như test 3 mới đã làm). Có thể đổi tiền tố tên test thành `Calculator_`. Hành vi mới của service cho ngày đã chốt đã được test 1–3 phủ.
- (Quyết định khi review, 09/12/2026) Bản đầu gọi `GetRevenueAsync` lần lượt cho từng creator trong `GetAdminActivityAsync`: mỗi creator đọc lại toàn bộ lượt đọc, kỳ, bút toán và quỹ (N lần). Không đạt mục 4.3. Phải làm đúng 4.3: một hàm private tính cho mọi creator trong **một lần đọc**, và `GetRevenueAsync` cũng gọi hàm đó. `ClosedThrough` dùng lại danh sách kỳ hàm đó đã đọc, không đọc lại.

### Frontend
- Test bảng Admin: cột "Thu nhập", ô có `title` đúng mẫu khi fixture có `closed = 200000`, `unclosed = 50000`.

- (Quyết định khi review, 09/12/2026) Test cũ trong `creatorsStatsTab.test.tsx` "giữ tiêu đề tĩnh và nội dung cũ khi bảng không nhận sort" kỳ vọng tiêu đề "Thu nhập dự kiến". Spec này đổi tiêu đề, nên được sửa kỳ vọng đó thành "Thu nhập". Phần còn lại của test giữ nguyên.

### Lệnh
- Backend: `dotnet build StoryPlatform.slnx`; `dotnet test tests/StoryPlatform.UnitTests` (toàn bộ); `dotnet test tests/StoryPlatform.IntegrationTests` (Windows: `Logging__EventLog__LogLevel__Default=None`).
- Frontend (trong `src`): `npx vitest run tests/unit/staff`; `npx tsc --noEmit -p .`

## 8. Tài liệu (Claude cập nhật)
- `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`: mục Doanh thu (cách tính `creatorFundVnd` với ngày đã chốt) và mục thống kê Creator của Admin (trường mới của dòng và tổng).
- Spec `2026-12-08-creator-fund-by-cycle-days-design.md` mục 4.2: thêm ghi chú rằng "kỳ đã chốt giữ số đã lưu" được thực hiện ở spec này.

## 9. Ràng buộc
- Hai repo sửa song song được vì không chung file. Deploy backend trước hoặc cùng lúc. Frontend chịu được thiếu trường mới.
- Không commit hay push. Người dùng tự commit.
