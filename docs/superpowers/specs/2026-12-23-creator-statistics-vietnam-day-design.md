# Thống kê và chốt thu nhập Creator theo ngày Việt Nam

Trạng thái: đã duyệt ngày 23/12/2026.

## 1. Lý do

Một lượt đọc hợp lệ đang được xếp ngày theo hai cách khác nhau:

- `GetValidReadsAsync` gắn `ValidRead.Day` theo giờ Việt Nam.
- Kỳ thống kê (`ReportPeriod.Resolve`) cắt theo ngày UTC, tức từ 07:00 hôm nay tới 07:00 hôm sau giờ Việt Nam.

Vì vậy lượt đọc từ 00:00 tới 07:00 giờ Việt Nam bị tính sai. Kết quả chạy code hiện tại với một lượt lúc 06:30 ngày 15/11:

| Kỳ xem | Tab Lượt đọc | Tab Thu nhập | Chốt kỳ |
|---|---|---|---|
| Ngày 14 | 1 (sai) | 0 | 1 (sai) |
| Ngày 15 | 0 (sai) | 0 (sai) | 0 (sai) |
| Cả tháng 11 | 1 | 1 | 1 |

Hậu quả với tiền:

1. **Lệch múi giờ khi chốt giữa ngày.** Admin chốt lúc 20:00 ngày 22. Kỳ sau bắt đầu ngày 23, nhưng theo UTC là 07:00 ngày 23. Lượt lúc 03:00 ngày 23 không thuộc kỳ nào.
2. **Ngày chốt chưa kết thúc.** "Chốt kỳ ngay" chốt đến hết hôm nay, nên lượt đọc sau lúc bấm tới hết ngày không được tính. Đây là hành vi đã ghi trong `ICreatorPayoutService` và hộp xác nhận của Admin, nhưng chú thích ở `CreatorPayoutController` lại nói phần đó tính vào lần chốt sau.
3. **Chốt tự động hằng tháng** không mất lượt, nhưng lượt đọc sáng sớm ngày 1 vào tháng trước.

`CreatorStatistics_RunAgainstPostgres` cũng fail khi chạy từ 00:00 tới 07:00 giờ Việt Nam vì lỗi này.

## 2. Phạm vi

**Mục tiêu**

- Mỗi lượt đọc hợp lệ thuộc đúng một ngày Việt Nam, giống nhau ở tab Lượt đọc, tab Thu nhập và chốt kỳ.
- Từ kỳ chốt đầu tiên sau khi deploy, không lượt nào bị bỏ sót hoặc trả hai lần.

**Không làm**

- Không đổi các thống kê khác của Admin (doanh thu, tài khoản, AI, kiểm duyệt, lượt xem): vẫn theo ngày UTC như spec 2026-12-01.
- Không tính lại kỳ đã chốt, không bù tiền cho lượt đã mất trước đây.
- Không đổi điều kiện lượt hợp lệ, các hạn mức, tỷ lệ quỹ, route hay cấu trúc DTO.

**Phản mục tiêu:** không sửa `ReportPeriod.Resolve`, vì mọi báo cáo khác đang dùng nó.

## 3. Phương án

| Phương án | Đánh giá |
|---|---|
| A. Đổi `ReportPeriod` sang giờ Việt Nam | Loại: đổi số của mọi báo cáo Admin, kể cả báo cáo đã công bố |
| B. Gắn `ValidRead.Day` theo UTC | Loại: hạn mức ngày và tháng của trẻ phải theo giờ Việt Nam |
| **C. Chỉ đổi cửa sổ thống kê Creator, quỹ giữ nguyên** | **Chọn** |

Quỹ Creator vẫn chia theo ngày như hiện nay (`CreatorFundCalculator`, mốc 00:00 UTC). Quỹ là tiền chia đều theo thời gian của gói; các kỳ vẫn nối khít nhau nên tổng quỹ không đổi và không có điểm nối cần xử lý. Độ lệch 7 giờ giữa quỹ và lượt đọc chỉ ảnh hưởng nhỏ tới cách chia, không làm mất hay nhân đôi tiền.

## 4. Quy tắc

**R1. Cửa sổ ngày Việt Nam.** Với kỳ gồm các ngày `[D1, D2]`, cửa sổ là từ 00:00 ngày D1 tới 00:00 ngày D2 + 1 giờ Việt Nam, đổi sang UTC. `PeriodStart` / `PeriodEnd` trong DTO và trong bảng vẫn là nhãn ngày (`00:00Z`), không trừ 7 giờ. Kiểm tra ngày hợp lệ vẫn dùng `ReportPeriod.Resolve`.

**R2. Nơi áp dụng R1**

| Hàm | Phần đổi |
|---|---|
| `GetReadingAsync` | Lượt xem, lượt đọc hoàn thành, lượt hợp lệ |
| `GetRevenueAsync`, `CalculateCreatorEarningsAsync` | Lượt hợp lệ |
| `GetPeriodEarningsAsync` | Lượt hợp lệ. Quỹ vẫn lấy theo nhãn ngày như cũ |
| `GetContentAsync` | Quyết định duyệt và lượt rút trong kỳ |
| `GetPartnerProgressAsync` | `today` là ngày Việt Nam; cả cửa sổ trượt theo R1 |
| `GetAdminActivityAsync` | Chỉ lượt hợp lệ. Lượt xem và truyện tạo mới vẫn theo UTC. Sự kiện `ValidRead` dùng `read.Day` làm ngày để tổng các cột biểu đồ bằng số tổng |

`GetValidReadsAsync` nhận nhãn ngày và tự đổi sang UTC, để không nơi gọi nào truyền nhầm mốc.

**R3. "Chốt kỳ ngay" chốt đến hết hôm qua** (giờ Việt Nam). Lượt đọc của hôm nay sang kỳ sau. Nếu đã chốt tới hôm qua trở đi: 409, "Thu nhập đã được chốt đến hết hôm qua. Lượt đọc của hôm nay chốt được từ ngày mai."

**R4. Ghi mốc lượt đọc đã tính.** Thêm cột `ReadsCountedUntil` (`timestamptz`, cho phép null) vào `creator_earning_periods`.

- Kỳ chốt mới: ghi 00:00 giờ Việt Nam của ngày sau `PeriodEnd`.
- Kỳ cũ: để null. Mốc của kỳ cũ là giá trị nhỏ hơn giữa `ClosedAt` và 00:00 UTC của ngày sau `PeriodEnd`. Đây đúng là thời điểm cuối mà cách cũ có thể đã đếm.

**R5. Điểm nối.** Khi tính phần chưa chốt hoặc chốt kỳ bắt đầu ngày D, tìm kỳ đã chốt có `PeriodEnd = D - 1`. Chỉ tính lượt có `CompletedAt` từ mốc R4 của kỳ đó trở đi, và vẫn phải thuộc ngày D trở đi. Bộ lọc này chạy **sau** khi áp hạn mức, nên lượt đã trả ở kỳ cũ vẫn chiếm hạn mức ngày và tháng.

Trong `CalculateCreatorEarningsAsync`, danh sách kỳ hiện chỉ gồm kỳ giao với khoảng xem. Phải tải thêm kỳ có `PeriodEnd = unclosedStart - 1`; nếu không, khi xem tháng 12 sẽ không thấy kỳ tháng 11 và tính trùng lượt sáng ngày 1/12. Kỳ tải thêm chỉ dùng lấy mốc, không vào `ClosedThrough` hay phần đã chốt. Bộ lọc áp cho cả lượt thật, lượt giả định của truyện bị gỡ, và danh sách tính lại trong `GetRevenueAsync`.

**R6. Ước tính vẫn tới hết hôm nay.** Số ước tính ở tab Thu nhập gồm cả hôm nay, nên có thể khác số nhận được khi Admin bấm chốt trong ngày. Câu giải thích phải nói đúng điều này.

## 5. Ví dụ điểm nối

| Kỳ cũ | Lượt đọc (giờ Việt Nam) | Kết quả |
|---|---|---|
| Tháng 11, chốt ngày 8/12 | 03:00 ngày 1/12 | Mốc là 07:00 ngày 1/12. Đã trả ở kỳ cũ, không tính lại |
| Tháng 11, chốt ngày 8/12 | 08:00 ngày 1/12 | Tính vào kỳ tháng 12 |
| 1–22/11, bấm chốt 20:00 ngày 22 | 03:00 ngày 23/11 | Mốc là 20:00 ngày 22. Chưa trả, tính vào kỳ sau |
| 1–22/11, bấm chốt 20:00 ngày 22 | 22:00 ngày 22/11 | Thuộc ngày đã chốt theo quy tắc cũ, không bù |

## 6. File cần sửa

**Backend**

- `Application/Common/Time/VietnamTime.cs`: thêm hàm đổi nhãn ngày sang mốc UTC.
- `Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs`: R1, R2, R5.
- `Application/Features/CreatorPayouts/Services/CreatorPayoutService.cs`: R3, ghi `ReadsCountedUntil`.
- `Domain/Entities/CreatorEarningPeriod.cs`: cột mới, sửa chú thích. Kèm một migration chỉ thêm cột.
- `Api/Controllers/CreatorPayoutController.cs`, `ICreatorPayoutService.cs`, `CreatorStatisticsDtos.cs`: sửa chú thích và thông báo thành "đến hết hôm qua".

**Frontend** (PR riêng)

- `AdminCreatorPayouts.tsx`: hộp xác nhận "Chốt thu nhập đến hết hôm qua… Lượt đọc của hôm nay tính vào lần chốt sau."
- `creatorAdminService.ts`: chú thích.
- `CreatorIncomeTab.tsx`: "Ngày chưa chốt là ước tính, gồm cả hôm nay."

**Tài liệu:** `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md` mục 7 (kỳ theo ngày Việt Nam), 7.2 và phần chốt kỳ.

Seed không đổi: kỳ trong `74_creator_earning_periods.sql` có cột mới là null, đúng nghĩa kỳ cũ.

## 7. Test

Viết trước, xác nhận fail rồi mới sửa code.

**Unit, thống kê**

1. Lượt lúc 00:00, 06:30, 06:59, 07:00 và 23:59 ngày 15: cả ba hàm (đọc, thu nhập, chốt) cho 1 với kỳ ngày 15 và 0 với kỳ ngày 14 và 16.
2. Hai kỳ liền nhau: tổng lượt của hai kỳ bằng lượt của kỳ gộp.
3. Bốn dòng ở mục 5, kiểm ở cả chốt kỳ và phần ước tính. Riêng dòng 1 kiểm khi chỉ xem tháng 12.
4. Lượt đã trả ở kỳ cũ vẫn chiếm hạn mức ngày và tháng.
5. DTO trả nhãn ngày `00:00Z`, không lệch sang ngày trước.
6. Tab Creator của Admin: tổng `validReads` các cột bằng số tổng khi có lượt lúc 03:00.
7. Quỹ của một kỳ không đổi so với trước khi sửa.

**Unit, chốt kỳ**

8. Bấm chốt lúc 20:00 và 03:00 ngày 23: `PeriodEnd` là ngày 22, `ReadsCountedUntil` là 17:00 UTC ngày 22.
9. Bấm lần hai cùng ngày: 409, không cộng tiền. Bấm vào ngày 1: chốt tới hết tháng trước.
10. Chốt rồi có lượt mới cùng ngày: lần chốt hôm sau tính đủ lượt đó, đúng một lần.

**Integration, PostgreSQL**

11. Migration chạy được trên DB có kỳ cũ; cột mới của kỳ cũ là null.
12. Chốt hai kỳ liên tiếp qua API với lượt đọc lúc 03:00: tổng tiền và lượt đúng.

**Test cũ phải đổi vì đang cố định quy tắc cũ** (chỉ các test này; test khác hỏng thì dừng và xem lại)

| Test | Thay đổi |
|---|---|
| `ValidRead_FamilyCap_UtcWindowAndVietnamMonthBoundary` | Tháng 11: 61 → 60; tháng 12: 0 → 1, rồi 59 → 60. Đổi tên |
| `ValidRead_PerChildDailyLimit_UtcWindowAndVietnamDayBoundary` | Tháng 11: 3 → 0; tháng 12: 7 → 10. Đổi tên |
| Nhóm `CloseNow_*` | Ngày cuối kỳ là hôm qua |
| `CreatorStatistics_RunAgainstPostgres` | Truyền ngày Việt Nam thay cho ngày UTC, đúng như web gửi |
| `Reading_IncludesUnpublishedStoryWithValidReadsInPeriod` (phát hiện khi chạy) | Dữ liệu dựng quanh 00:00 UTC ngày 1; dời sang 00:00 giờ Việt Nam ngày 1, kỳ vọng giữ nguyên |

Bảng trên lập từ việc đọc code. Khi chạy thật nếu có test khác cố định mốc UTC của lượt đọc Creator thì ghi thêm vào đây trước khi sửa.

## 8. Rủi ro và triển khai

- **Demo:** sau khi sửa, lượt đọc tạo trong buổi demo không vào số dư bằng "Chốt kỳ ngay" cùng ngày. Kịch bản demo cần có sẵn lượt đọc từ hôm trước; tab Thu nhập vẫn hiện ước tính của hôm nay.
- **Số liệu cũ:** xem lại các ngày cũ ở tab Lượt đọc có thể thấy lượt chuyển sang ngày bên cạnh. Số tiền đã chốt không đổi.
- **Thứ tự:** deploy Backend trước, Frontend sau. Migration chỉ thêm cột cho phép null nên bản cũ vẫn chạy được trong lúc chuyển. Nếu phải quay lại bản cũ sau khi đã chốt kỳ theo cách mới, không bấm chốt cho tới khi kiểm lại điểm nối.
