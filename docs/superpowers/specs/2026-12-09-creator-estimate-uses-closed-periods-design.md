# Thu nhập của Creator: ngày đã chốt lấy số đã chốt, phần chưa chốt chỉ tính tới hôm nay

Ngày: 09/12/2026 · Trạng thái: chờ duyệt · Phạm vi: `AI_Storytelling_Backend`, `AI_Storytelling_Frontend`

## 1. Lý do

Tab **Thống kê → Thu nhập** của Creator hiện số khác với số đã được cộng vào số dư khi chốt kỳ. Đối chiếu dữ liệu thật trên taletale.site ngày 09/12/2026:

| Kỳ | Tab Thu nhập hiện | Đã cộng vào số dư khi chốt | Nguyên nhân |
|---|---|---|---|
| Tháng 11 (creator #15) | 118.200 đ | 88.500 đ | Tỷ lệ quỹ Gói Sáng tạo đổi 10% → 20% ngày 08/12. Ước tính dùng tỷ lệ mới cho tháng đã chốt: 297.000 × 20% = 59.400 thay vì 29.700. |
| Tháng 12 (creator #15) | 886 đ | 0 đ | (a) "Tháng này" gửi kỳ 01/12–31/12, nên quỹ gồm cả những ngày chưa tới (15.069 đ), trong khi lượt đọc chỉ tính tới hôm nay. Quỹ thật tới hôm nay là 1.018 đ. (b) Lượt đọc của creator rơi vào kỳ đã chốt 01–04/12, mà quỹ kỳ đó bằng 0 đ. |

Gốc chung: `CreatorStatisticsService.GetRevenueAsync` luôn tính lại từ đầu bằng cài đặt và dữ liệu hiện tại. Nó không đọc kỳ đã chốt (`CreatorEarningPeriod`) hay bút toán đã cộng (`CreatorBalanceEntry`).

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
1. Với những ngày đã chốt, số tiền Creator thấy đúng bằng số đã cộng vào số dư.
2. Với những ngày chưa chốt, số ước tính chỉ dùng quỹ và lượt đọc tính tới hết hôm nay (giờ Việt Nam). Nói cách khác: "nếu chốt ngay hôm nay, bạn được bao nhiêu".
3. Creator thấy rõ phần nào đã chốt, phần nào còn là ước tính.

**Không làm**
- Không đổi cách chốt kỳ, cách tính quỹ (`CreatorFundCalculator`) hay `GetPeriodEarningsAsync`.
- Không sửa số của kỳ đã chốt hay bút toán đã có.
- Không đổi màn thống kê Creator của Admin (`AdminStatisticsService.Creators`, `BusinessReport/admin/creators`). Màn này vẫn tính lại theo cài đặt hiện tại. Ghi vào mục 9 để làm sau.
- Không đổi cách đếm lượt hợp lệ. Lượt hợp lệ vẫn đếm theo cài đặt hiện tại cho mọi ngày, kể cả ngày đã chốt.
- Không lưu thu nhập theo từng truyện lúc chốt kỳ (không thêm bảng hay cột).

**Phản mục tiêu** (làm thế này là sai dù chạy được)
- Tổng tiền của các ngày đã chốt khác số đã cộng vào số dư của Creator trong cùng các kỳ đó (khi kỳ nằm trọn trong khoảng xem).
- Đổi tỷ lệ quỹ hay cài đặt lượt đọc làm thay đổi số tiền của tháng đã chốt.
- Phần ước tính cộng cả quỹ của những ngày chưa tới.

## 3. Phương án đã chọn

Người dùng chọn kết hợp hướng 1 và 2 ngày 09/12/2026:
- **Hướng 1:** ngày đã chốt lấy từ bút toán đã cộng.
- **Hướng 2:** phần chưa chốt chỉ tính tới hôm nay.

Đã loại hướng 3 (chỉ thêm câu giải thích), vì không sửa được số sai.

## 4. Quy tắc nghiệp vụ

### 4.1 Chia khoảng xem thành hai phần
Khoảng xem là `[from, lastDay]` (ngày Việt Nam, như `ReportPeriod.Resolve` trả). Đặt `today = VietnamTime.LocalDate(UtcNow)`.

- **Ngày đã chốt:** những ngày trong khoảng xem thuộc một `CreatorEarningPeriod` nào đó (`PeriodStart ≤ ngày ≤ PeriodEnd`).
- **Ngày chưa chốt:** những ngày trong khoảng xem không thuộc kỳ nào **và** `≤ today`.
- **Ngày tương lai** (`> today`, chưa chốt): không tính quỹ, không tính lượt.

Các kỳ chốt liền nhau theo cách tạo hiện tại (`NextPeriodStartAsync`), nên ngày chưa chốt là một đoạn liền `[unclosedStart, unclosedEnd]`:
- `unclosedStart = max(from, ngày sau PeriodEnd lớn nhất)`. Nếu chưa có kỳ nào thì bằng `from`.
- `unclosedEnd = min(lastDay, today)`.
- Nếu `unclosedStart > unclosedEnd` thì không có phần chưa chốt.

### 4.2 Tiền của phần đã chốt (theo từng kỳ chạm khoảng xem)
Với mỗi kỳ `P` có giao với khoảng xem:
- `credited(P)` = tổng `AmountVnd` của các `CreatorBalanceEntry` có `Type = PeriodEarning`, `EarningPeriodId = P.Id`, `CreatorUserId` = Creator đang xem. Bằng 0 nếu không có bút toán, vì lúc chốt Creator được 0 đ thì không có bút toán.
- **Kỳ nằm trọn trong khoảng xem:** lấy trọn `credited(P)`.
- **Kỳ nằm một phần trong khoảng xem** (ví dụ ngày chốt là 8 còn khoảng xem là tháng dương lịch): chia theo lượt đọc.
  `phần = floor(credited(P) × lượtCủaMìnhTrongPhầnGiao / lượtCủaMìnhTrongCảKỳ)`, với lượt là lượt hợp lệ đếm theo cách hiện tại.
  Nếu `lượtCủaMìnhTrongCảKỳ = 0` (ví dụ truyện bị gỡ sau khi chốt) thì chia theo số ngày: `floor(credited(P) × sốNgàyGiao / sốNgàyCủaKỳ)`.
- `ClosedEarningsVnd` = tổng các phần trên.

### 4.3 Tiền của phần chưa chốt
Tính đúng như cách chốt kỳ sẽ tính nếu chốt ngay hôm nay:
- `fund` = quỹ của `[unclosedStart, unclosedEnd]` lấy từ `_revenueStatisticsService.GetAsync` (giống hiện nay, chỉ đổi khoảng).
- `all` = tổng lượt hợp lệ của mọi Creator trong `[unclosedStart, unclosedEnd]`.
- `mine` = lượt hợp lệ của Creator trong đoạn đó.
- `UnclosedEstimatedEarningsVnd = Share(mine, fund, all)`, dùng hàm `Share` hiện có (làm tròn xuống).

### 4.4 Tổng và lượt
- `EstimatedEarningsVnd = ClosedEarningsVnd + UnclosedEstimatedEarningsVnd`. Giữ tên cũ để biểu đồ 6 tháng, tab Tổng quan và phần so sánh kỳ trước không phải sửa.
- `MyValidReads` = lượt hợp lệ của Creator trong khoảng xem, chỉ tính tới hết `today`, đếm theo cài đặt hiện tại (như nay).
- `ClosedThrough` = `PeriodEnd` lớn nhất trong các kỳ chạm khoảng xem, hoặc `null` nếu không có.

### 4.5 Theo từng truyện (`Stories[]`)
- Phần chưa chốt của truyện: `Share(lượtTruyện, fund, all)` trên đoạn chưa chốt.
- Phần đã chốt của truyện, với mỗi kỳ `P`: `floor(phầnCủaKỳ(P) × lượtTruyệnTrongPhầnGiao / lượtCủaMìnhTrongPhầnGiao)`. Ở đây `phầnCủaKỳ(P)` là số đã tính ở 4.2 cho kỳ đó. Bằng 0 nếu mẫu số bằng 0.
- `EstimatedEarningsVnd` của truyện = tổng hai phần. Tổng các truyện có thể nhỏ hơn tổng của Creator vài đồng vì làm tròn xuống. Chấp nhận như quy ước hiện nay.
- Truyện được liệt kê giữ nguyên quy tắc hiện tại (truyện đang xuất bản và truyện có lượt hợp lệ trong khoảng xem).

### 4.6 Lọc theo truyện (`storyId`)
Khi có `storyId`, `ClosedEarningsVnd` và `UnclosedEstimatedEarningsVnd` là phần của riêng truyện đó, tính theo 4.5. `EstimatedEarningsVnd` là tổng hai phần.

## 5. Backend

### 5.1 DTO `CreatorRevenueStatisticsDto`
Thêm:
- `long ClosedEarningsVnd`: phần đã chốt (4.2).
- `long UnclosedEstimatedEarningsVnd`: phần ước tính chưa chốt (4.3).
- `DateTime? ClosedThrough`: ngày cuối đã chốt trong khoảng xem (4.4).

Giữ `EstimatedEarningsVnd` (nghĩa mới: tổng hai phần), `MyValidReads`, `Stories`, các tỷ lệ và giới hạn. Không thêm lại `CreatorFundVnd` hay `TotalValidReadsAllCreators` (xem spec `2026-12-09-hide-creator-fund-from-creators-design.md`).

### 5.2 `CreatorStatisticsService.GetRevenueAsync`
- Lấy "bây giờ" bằng `_clock.GetUtcNow().UtcDateTime`. Service đã có `TimeProvider _clock` (constructor nhận `TimeProvider? clock`), test truyền `FakeTimeProvider` hoặc lớp tương tự đang dùng trong test. Không gọi `DateTime.UtcNow` trực tiếp.
- Đọc `CreatorEarningPeriod` giao với `[from, lastDay]` và `CreatorBalanceEntry` (`PeriodEarning`) của Creator cho các kỳ đó.
- Đếm lượt hợp lệ một lần cho `[from, min(lastDay, today)]`, cộng thêm phần của các kỳ chạm biên nằm ngoài khoảng xem (cần cho mẫu số ở 4.2). Rồi chia theo `ValidRead.Day`.
- Gọi `_revenueStatisticsService.GetAsync` chỉ cho đoạn chưa chốt. Không gọi nếu không có đoạn chưa chốt.
- Giữ nguyên kiểm tra quyền (truyện của Creator khác trả 403, truyện không tồn tại trả 404).
- Sửa XML summary của DTO và endpoint theo nghĩa mới.

### 5.3 Không đổi
`GetPeriodEarningsAsync`, `CreatorPayoutService`, `CreatorFundCalculator`, `RevenueStatisticsService`, các DTO và màn Admin.

## 6. Frontend (`AI_Storytelling_Frontend/src`)

- `app/types/backendContracts.ts`: thêm `closedEarningsVnd: number`, `unclosedEstimatedEarningsVnd: number`, `closedThrough: string | null` vào `CreatorRevenueStatisticsDto`.
- `app/features/staff/CreatorIncomeTab.tsx`, thẻ hero "Thu nhập ước tính":
  - Đổi nhãn thành **"Thu nhập"**. Giá trị vẫn là `estimatedEarningsVnd`.
  - Dòng phụ thay "Ước tính, chốt khi hết tháng" bằng:
    - Có cả hai phần: `Đã chốt {money(closed)} · Ước tính chưa chốt {money(unclosed)}`
    - Chỉ có phần đã chốt (`unclosed = 0` và `closedThrough ≥ ngày cuối khoảng xem`): `Đã chốt toàn bộ`
    - Chưa chốt gì (`closedThrough = null`): `Ước tính tới hôm nay, chưa chốt`
  - Câu `earningsInfo` thêm cuối: `Ngày đã chốt hiện đúng số đã cộng vào số dư. Ngày chưa chốt là ước tính nếu chốt ngay hôm nay.`
- Bảng "Theo từng truyện": cột "Thu nhập ước tính" đổi tên thành "Thu nhập".
- Biểu đồ "Thu nhập ước tính 6 tháng gần nhất" đổi thành "Thu nhập 6 tháng gần nhất". Vẫn dùng `estimatedEarningsVnd` nên tự đúng.
- Tab Tổng quan (`CreatorOverviewTab`): thẻ thu nhập đổi nhãn thành "Thu nhập". (Quyết định bổ sung 09/12/2026 khi review) Dòng phụ "Ước tính, chốt khi hết tháng" cũng thay bằng đúng ba trường hợp như thẻ hero tab Thu nhập. Logic chọn câu đặt trong một hàm thuần dùng chung `earningsSubline(data, periodEnd)` ở `app/features/staff/creator-statistics/creatorStatsMetrics.ts`, để hai tab không lệch nhau.
- Câu cuối tab ("Số tiền là ước tính trước thuế; …") đổi thành: `Số tiền trước thuế. Phần đã chốt đã được cộng vào số dư ở tab Nhận tiền; phần chưa chốt là ước tính.`

## 7. Trường hợp biên

| Tình huống | Kỳ vọng |
|---|---|
| Tháng 11 đã chốt trọn, tỷ lệ quỹ đổi sau đó | `ClosedEarningsVnd` = số đã cộng (ví dụ 88.500), `Unclosed = 0`, tổng không đổi khi đổi tỷ lệ |
| Tháng hiện tại chưa chốt gì | `Closed = 0`. Phần chưa chốt dùng quỹ `[01, hôm nay]`, không dùng quỹ tới cuối tháng |
| Tháng hiện tại đã chốt một phần (ví dụ 01–04 và 05–09), xem ngày 09 | `Closed` = bút toán của hai kỳ. Không có phần chưa chốt nếu đã chốt tới hết hôm nay |
| Kỳ chốt 08/11–07/12, xem tháng 12 | Phần 01–07/12 chia theo lượt (4.2). Phần sau 07/12 tính như chưa chốt |
| Creator được 0 đ lúc chốt (không có bút toán) | Phần đã chốt = 0, dù hôm nay đếm lại thấy có lượt |
| Khoảng xem hoàn toàn trong tương lai | Tất cả bằng 0 |
| Payout hay huỷ payout | Không ảnh hưởng (chỉ cộng bút toán `PeriodEarning`) |
| Lọc một truyện | Theo 4.6 |

## 8. Test

### Backend (`tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`)
Cố định "hôm nay" bằng cơ chế thời gian ở 5.2. Test mới:
1. `GetRevenueAsync_FullyClosedPeriod_ReturnsCreditedAmount_EvenAfterFundRateChange`: dựng kỳ đã chốt có bút toán 88.500 cho Creator; đổi `CreativeFundPercent` sau đó; kỳ vọng `Closed = 88500`, `Unclosed = 0`, `Estimated = 88500`.
2. `GetRevenueAsync_UnclosedPart_UsesFundOnlyUpToToday`: chưa có kỳ chốt; một giao dịch Gói Sáng tạo có chu kỳ kéo qua cuối tháng; xem cả tháng khi "hôm nay" là ngày 9. Kỳ vọng phần chưa chốt dùng quỹ `[01, 09]`, bằng đúng số mà `GetPeriodEarningsAsync(01, 09)` trả cho Creator này.
3. `GetRevenueAsync_ClosedPeriodWithNoEntry_ReturnsZeroForClosedDays`: kỳ đã chốt không có bút toán cho Creator; có lượt trong kỳ; kỳ vọng `Closed = 0`.
4. `GetRevenueAsync_PeriodPartlyInRange_SplitsByOwnValidReads`: kỳ 08/11–07/12 có bút toán 1.000; Creator có 3 lượt trong 08–30/11 và 1 lượt trong 01–07/12; xem tháng 12 → phần đã chốt = `floor(1000 × 1 / 4) = 250`.
5. `GetRevenueAsync_FutureRange_ReturnsZero`.
6. `GetRevenueAsync_StoryRows_SplitClosedAmountByStoryReads`: hai truyện có lượt 2 và 1 trong kỳ đã chốt với bút toán 900 → 600 và 300.

Test cũ: nhiều test hiện dựng giao dịch và lượt đọc rồi kiểm `EstimatedEarningsVnd` mà không có kỳ chốt nào. Kết quả không đổi **nếu** khoảng xem kết thúc trước hoặc đúng "hôm nay" đã cố định. Nếu test cũ hỏng vì khoảng xem vượt quá "hôm nay", **được phép** cố định "hôm nay" bằng ngày cuối của khoảng xem trong test đó. Không đổi số kỳ vọng. Test nào cần đổi số kỳ vọng thì dừng và báo.

### Backend API (`tests/StoryPlatform.IntegrationTests/Api/CreatorStatisticsApiTests.cs`)
Test `Creator_SeesOwnReadingAndEstimatedEarnings_ButNotAnotherCreators`: thêm assert JSON có `closedEarningsVnd`, `unclosedEstimatedEarningsVnd`, `closedThrough`. Giữ `(myValidReads, estimatedEarningsVnd) == (1, 2500)`.

### Frontend (`src/tests/unit/staff/creatorStatistics.test.tsx`)
- Thẻ hero có nhãn "Thu nhập" và dòng phụ `Đã chốt 200.000 đ · Ước tính chưa chốt 50.000 đ` khi fixture có `closed = 200000`, `unclosed = 50000`.
- `closedThrough = null` → dòng phụ "Ước tính tới hôm nay, chưa chốt".
- Cập nhật fixture và test (b) cho nhãn mới. Test (b) đang kiểm danh sách nhãn KPI, nên đổi "Thu nhập ước tính" thành "Thu nhập" là thay đổi được phép.

### Lệnh
- Backend: `dotnet build StoryPlatform.slnx`; `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorStatistics"`; `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~CreatorStatisticsApiTests"` (máy Windows cần biến `Logging__EventLog__LogLevel__Default=None`).
- Frontend (trong `src`): `npx vitest run tests/unit/staff`; `npx tsc --noEmit -p .`

## 9. Tài liệu và việc sau

- Claude cập nhật `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md` mục 7.2: ba trường mới và nghĩa mới của `estimatedEarningsVnd`.
- Việc sau, không làm ở đây: màn thống kê Creator của Admin vẫn tính lại theo cài đặt hiện tại. Sau thay đổi này, với kỳ đã chốt, màn Admin và màn Creator có thể hiện hai số khác nhau. Nếu cần khớp thì làm spec riêng.

## 10. Ràng buộc

- Hai repo sửa song song được vì không chung file. Deploy backend trước hoặc cùng lúc. Frontend phải chịu được thiếu ba trường mới: coi như `closed = 0`, `unclosed = estimatedEarningsVnd`, `closedThrough = null`.
- Không commit hay push. Người dùng tự commit.
