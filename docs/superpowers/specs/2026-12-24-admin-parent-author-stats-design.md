# Tách số liệu phụ huynh và nhà sáng tạo trong thống kê admin

Ngày: 2026-12-24. Trạng thái: đã duyệt (phương án B, người dùng cho phép Claude tự code). Nối tiếp `2026-12-24-parent-community-publishing-design.md`.

## Lý do
Phụ huynh đã đăng truyện cộng đồng và nhận tiền từ cùng quỹ với nhà sáng tạo. Tổng tiền trên màn admin đã đúng, nhưng admin không tách được hai nhóm và nhiều nhãn ghi sai người nhận.

## Mục tiêu / không làm
- Admin lọc được theo loại tác giả, thấy thu nhập và lượt đọc hợp lệ của từng nhóm, thấy bao nhiêu phụ huynh được chi và còn số dư.
- Không đổi công thức chia tiền, quỹ, schema, quyền. Không đổi tên trường API đang có.

## Phương án
- A. Chỉ đổi chữ ở frontend: nhanh, nhưng không tách được số liệu.
- **B (chọn).** Đổi chữ, và backend thêm một bộ lọc cùng bốn trường mới.

## Quy tắc
1. `GET /AdminStatistics/creators` nhận `authorRoles` (lặp được): `ContentCreator`, `User`. Bỏ trống = tất cả. Áp cho bảng, KPI, biểu đồ và kỳ trước, giống `tiers`.
2. Bộ lọc kết hợp bằng "và". `tiers` chỉ có nghĩa với nhà sáng tạo, nên `tiers` cùng `authorRoles=User` cho kết quả rỗng.
3. Trả thêm `earningsByRole` và `validReadsByRole`: luôn đủ hai dòng `ContentCreator`, `User` theo thứ tự đó. Tổng hai dòng bằng `summary.estimatedEarnings` và `summary.validReads`.
4. `totalCreators`, `activeCreators`, `partnerCreators`, `byTier` vẫn chỉ đếm nhà sáng tạo. `creatorFund` và lượt AI là số toàn hệ thống, không theo bộ lọc.
5. `creatorPayouts` của tab Doanh thu trả thêm `parentsPaid` và `parentsWithBalance`, là phần nằm trong `creatorsPaid` và `creatorsWithBalance`.
6. Frontend phải chạy được với backend cũ: thiếu trường mới thì ẩn phần tương ứng.

## Nhãn trên giao diện admin
| Chỗ | Nhãn mới |
|---|---|
| Tab thống kê, tiêu đề và cột bảng, ô tìm | "Tác giả" |
| Khối chi trả ở Doanh thu | "Chi trả tác giả", "N tác giả (M phụ huynh)"; M = 0 thì bỏ phần trong ngoặc |
| Quỹ (Doanh thu, báo cáo, cấu hình gói) | "Quỹ tác giả" |
| Phạm vi truyện (Chi phí AI, Lỗi AI, An toàn) | `Parent` = "Truyện gia đình", `Creator` = "Truyện cộng đồng" |
| Việc cần làm | "Tác giả đến hạn chi trả" |
| Màn chi trả của admin | "Tác giả" thay "Nhà sáng tạo" ở cột và các câu nói về người nhận tiền |
| Cấu hình lượt đọc và mức chi | "Lượt đọc hợp lệ cho tác giả", "Mức chi tối thiểu cho tác giả" |

Không đổi: các nhãn chỉ nói về nhà sáng tạo (cấp, đối tác, hạn mức, đơn đăng ký) và màn của chính nhà sáng tạo.

## File
- Backend: `CreatorsStatsTabDtos.cs`, `RevenueStatsTabDtos.cs`, `AdminStatisticsService.Creators.cs`, `AdminStatisticsService.Revenue.cs`, nhãn phạm vi trong `AdminStatisticsService.AiCost.cs`; test `CreatorsStatsTabTests.cs`, `RevenueStatsTabTests.cs`; `docs/PARENT_COMMUNITY_PUBLISHING_API_GUIDE.md`.
- Frontend: các màn trong `features/staff/admin-statistics`, `AdminReportDetail.tsx`, `AdminCreatorPayouts.tsx`, `CreatorPayoutHistoryDialog.tsx`, `PlanCreatorFundSection.tsx`, `PlanValidReadSection.tsx`, `AttentionList.tsx`, `AdminOverview.tsx`, `types/adminStatistics.ts`.

## Test
- Lọc phụ huynh: bảng, KPI và chuỗi chỉ còn phụ huynh; lọc nhà sáng tạo thì ngược lại; `tiers` cùng `User` cho rỗng.
- Tổng theo loại bằng KPI; nhóm không có ai vẫn có dòng 0.
- Chi trả: đếm đúng phụ huynh, kể cả phụ huynh đã xóa tài khoản; tài khoản không tìm thấy không bị đếm là phụ huynh.
- Frontend: gửi `authorRoles` và về trang 1; ẩn biểu đồ khi thiếu trường; câu "(M phụ huynh)".
- Test cũ của frontend chỉ đổi phần câu chữ theo bảng nhãn, không đổi kỳ vọng về số liệu.

## Triển khai
Deploy backend trước frontend. Không có migration.
