# Biểu đồ doanh thu cộng dồn và danh sách giao dịch trong kỳ

Ngày: 28/12/2026. Người dùng đã chọn mẫu C trong các bản vẽ.

## Lý do

Trong 30 ngày thường chỉ khoảng 9 ngày có giao dịch. Cột từng ngày thì trống phần lớn, còn gộp theo tuần thì mất chi tiết từng giao dịch.

## Mục tiêu

- Biểu đồ "Doanh thu & giao dịch" thành đường cộng dồn: mỗi bậc là một mốc có tiền vào, có đường kỳ trước để so.
- Dưới biểu đồ có thanh doanh thu theo gói và danh sách giao dịch trong kỳ.

## Không làm

- Không đổi công thức tiền, database, thẻ số liệu, bảng Chi tiết theo gói hay tab Lợi nhuận nền tảng.
- Không thêm API mới hay phân trang phía server.

## Quy tắc

- `GET /AdminStatistics/revenue` trả thêm `transactions`: `{ totalCount, payersVisible, items[] }`.
- `items` là tối đa 100 giao dịch đã thanh toán mới nhất trong kỳ, theo đúng bộ lọc gói và ngày UTC của `paidTransactions`. Mỗi dòng: `id`, `paidAt`, `planName`, `planType`, `amountVnd`, `payerName`.
- `totalCount` luôn bằng `summary.paidTransactions`.
- Tên người mua chỉ trả khi role có quyền `payment.manage` (cùng quyền với trang Thanh toán). Không có quyền thì `payersVisible` là false và `payerName` null.
- `payerName`: họ tên, trống thì username. Tài khoản đã xóa vẫn lấy tên đang lưu.
- Điểm cuối của đường cộng dồn bằng thẻ Doanh thu.

## Trường hợp biên

- Backend cũ chưa trả `transactions`: Frontend ẩn danh sách, biểu đồ vẫn chạy.
- Kỳ có ngày trong tương lai: đường kỳ này dừng ở hôm nay.
- Quá nhiều mốc nên nhãn chồng nhau: bỏ bớt nhãn, chi tiết vẫn xem được ở dòng phía trên biểu đồ.

## File

- Backend: `RevenueStatsTabDtos.cs`, `IAdminStatisticsService.cs`, `AdminStatisticsService.Revenue.cs`, `AdminStatisticsController.cs`, `API_FRONTEND_ACTOR_FLOWS.md`.
- Frontend: `RevenueCumulativeChart.tsx` thay `RevenueTransactionsChart.tsx`, thêm `RevenueTransactionList.tsx`, sửa `RevenueStatsTab.tsx`, kiểu dữ liệu và CSS.

## Test

- Backend: đúng kỳ, đúng bộ lọc, thứ tự mới nhất trước, giới hạn 100, ẩn/hiện tên người mua.
- Frontend: tổng cuối đường bằng tổng doanh thu, nhãn không chồng nhau, danh sách mở rộng, ẩn khi thiếu dữ liệu.

Deploy Backend trước, Frontend sau.
