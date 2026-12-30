# Báo cáo đã lưu: sửa 5 điểm logic và làm lại giao diện — Thiết kế

Ngày: 2026-12-30 · Trạng thái: **đã duyệt 2026-12-30, đã code** · Phạm vi: Backend + Frontend · Nối tiếp `2026-12-12-business-report-provisional-design.md`

## 1. Lý do

Trang `/staff/saved-reports` khó nhìn, khó dùng và có 5 điểm logic chưa đúng:

1. Báo cáo tháng tự chốt ở lần đọc đầu tiên sau khi hết kỳ (07:00 ngày 1, giờ Việt Nam). Thu nhập tác giả của tháng đó lại được chốt muộn hơn (`PlanSettings.CreatorPeriodCloseDay`). Báo cáo vì vậy giữ mãi số "dự kiến", có thể lệch số thực trả.
2. "Kỳ trước" đang lấy là dòng kế tiếp trong danh sách. Thiếu tháng 10 thì tháng 11 bị so với tháng 9; dòng cuối mỗi trang danh sách không có so sánh.
3. Thanh "Lượt AI đã dùng 60 / 72 đã cấp" không phải tỷ lệ: lượt dùng trong kỳ có thể lấy từ lô cấp ở kỳ trước. Dùng nhiều hơn cấp thì thanh dừng ở 100%.
4. Kỳ tuỳ chọn (ví dụ 1–15/1) chặn vĩnh viễn báo cáo cả tháng, vì không cho chồng kỳ và không có chức năng xoá.
5. "Công bố" ghi là "sẽ hiện cho quản trị viên", nhưng quản trị viên đã xem được từ trước, và không có màn hình web hay mobile nào đọc `latest-published`.

## 2. Mục tiêu / Không làm

**Mục tiêu**
- Báo cáo tháng chỉ chốt khi thu nhập tác giả của tháng đó đã chốt.
- Mỗi số trên trang đọc đúng nghĩa và so đúng tháng liền trước.
- Người dùng thấy ngay tháng nào có, tháng nào thiếu, và cần làm gì.

**Không làm**
- Không đổi công thức doanh thu, quỹ, lượt AI, số truyện. Không đổi cách cắt kỳ theo UTC.
- Không thêm migration, endpoint, quyền mới hay chức năng xoá, huỷ công bố.
- Không sửa báo cáo đã chốt.
- Không đổi cách đếm "được duyệt": truyện chờ xác nhận hình và giọng đọc vẫn nằm trong nhóm "đang xử lý", giống trang Thống kê.
- Không xây màn hình xem báo cáo cho phụ huynh.

## 3. Phương án

| Điểm | Phương án | Kết luận |
|---|---|---|
| 1 | **A. Hoãn chốt báo cáo tháng đến khi thu nhập đã chốt** | Chọn: giữ được nguyên tắc "đã chốt là không đổi" |
| 1 | B. Chốt ngay, sau đó cập nhật riêng phần tác giả | Bỏ: báo cáo đã công bố vẫn đổi số |
| 4 | **A. Giao diện chỉ tạo báo cáo theo tháng, API giữ nguyên** | Chọn: gọn, trang này là nơi duy nhất gọi API tạo |
| 4 | B. Backend từ chối kỳ không trọn tháng | Bỏ: phải viết lại nhiều test đang dùng kỳ một ngày, không thêm lợi ích cho demo |
| 5 | **A. Giữ "Công bố", ghi đúng ý nghĩa** | Chọn: tài liệu của nhóm đã mô tả chức năng này |
| 5 | B. Bỏ nút Công bố | Bỏ: lệch với tài liệu, mất một bước nghiệp vụ |

## 4. Quy tắc nghiệp vụ

### 4.1 Khi nào báo cáo được chốt

Báo cáo chưa chốt được chốt khi kỳ đã kết thúc **và** không phải chờ thu nhập tác giả.

**Phải chờ thu nhập** khi đủ cả ba điều kiện:
- kỳ là đúng một tháng dương lịch;
- hôm nay (giờ Việt Nam) còn nằm trong tháng liền sau kỳ đó;
- chưa có `CreatorEarningPeriod` nào có `PeriodEnd >=` ngày cuối của kỳ báo cáo.

Hệ quả:
- Bình thường, báo cáo tháng 12 chốt ở lần đọc đầu tiên sau khi thu nhập tháng 12 được chốt.
- Nếu việc chốt thu nhập không chạy, sang tháng thứ hai báo cáo vẫn chốt được, nên không bị treo mãi.
- Kỳ không trọn tháng và tháng cũ hơn giữ hành vi hiện tại.
- Khi `_creatorStatisticsService` là null (không có số liệu tác giả) thì không chờ.

Quy tắc dùng chung cho `GenerateAsync`, `ResolveAsync` (đọc) và `PublishAsync`. Trong lúc chờ, số liệu tính trực tiếp như báo cáo tạm tính và không ghi DB khi đọc.

`PublishAsync` khi đang chờ trả 409: "Thu nhập tác giả của tháng này chưa chốt, chưa công bố được."

### 4.2 Trường mới trên `AdminBusinessReportDto`

`AwaitingEarningsClose` (bool): kỳ đã hết nhưng đang chờ chốt thu nhập. `IsFinalized` khi đó vẫn là false.

### 4.3 So sánh với tháng trước

- Chỉ so khi báo cáo đã chốt, là báo cáo trọn tháng, và có báo cáo đã chốt của **đúng tháng dương lịch liền trước**.
- Không có thì không hiện mũi tên, và ghi "Chưa có báo cáo tháng 10 để so sánh".

### 4.4 Lượt AI

Bỏ thanh phần trăm. Hiện hai số riêng: "Lượt AI cấp trong kỳ" và "Lượt AI dùng trong kỳ".

### 4.5 Công bố

- Công bố = đánh dấu báo cáo tháng là bản chính thức. Không hoàn tác.
- Hộp xác nhận: "Công bố báo cáo tháng 11/2026? Báo cáo sẽ được đánh dấu là bản chính thức và không thể hoàn tác."
- Sửa chú thích XML của `Publish` và `GetLatestPublished`, hiện nói là "hiển thị trên Parent Dashboard".

## 5. Giao diện

```
┌ 2026 ▾ ────────────────┐ ┌ Tháng 12/2026                 Cập nhật 12:55 30/12 ┐
│ Tháng 12   1.414.000 đ │ │ [!] Số liệu tạm tính. Công bố được sau khi ...     │
│   Tạm tính             │ │                                                     │
│ Tháng 11     790.000 đ │ │ Doanh thu │ PH trả phí │ PH mới │ Đọc hoàn thành    │
│ Tháng 10         [Tạo] │ │                                                     │
│   Chưa có báo cáo      │ │ 52 truyện AI được tạo                               │
│ Tháng 9              — │ │ ████████████████░░░▓  40 duyệt · 8 xử lý · 4 từ chối │
│ ...                    │ │                                                     │
├ 2025 ▸ ────────────────┤ │ Tài chính              Người dùng và lượt AI         │
│                        │ │ Tên ............ số    Tên ............ số           │
└────────────────────────┘ │ ▸ Chi tiết 6 tác giả                                │
                           └─────────────────────────────────────────────────────┘
```

**Danh sách tháng (trái)**
- Bỏ bộ chọn kỳ, nút "Tổng hợp" và phân trang. Tải một lần với `pageSize = 100` (mức tối đa của API).
- Nhóm theo năm, mới nhất trước. Năm mới nhất mở sẵn; các năm khác gập lại.
- Liệt kê mọi tháng từ báo cáo cũ nhất đến tháng hiện tại. Tháng thiếu hiện "Chưa có báo cáo" và nút **Tạo**. Chưa có báo cáo nào thì hiện tháng này và tháng trước.
- Tháng bị một báo cáo cũ có kỳ lẻ chồng lên thì không hiện là thiếu; báo cáo kỳ lẻ đó hiện một dòng riêng với khoảng ngày.
- Chỉ gắn nhãn cho dòng cần chú ý: "Tạm tính", "Chờ chốt thu nhập", "Chưa công bố". Báo cáo đã công bố không có nhãn.
- Báo cáo cũ không lưu doanh thu hiện "—", không ghi 0 đ.
- Mở trang thì chọn sẵn báo cáo mới nhất. Tạo xong thì chọn báo cáo vừa tạo.

**Chi tiết (phải)**
- Dòng thông báo theo trạng thái:

| Trạng thái | Nội dung | Nút Công bố |
|---|---|---|
| Kỳ chưa hết | "Số liệu tạm tính. Công bố được sau khi tháng 12 kết thúc và thu nhập tác giả đã chốt." | Ẩn |
| Chờ chốt thu nhập | "Tháng 12 đã kết thúc, đang chờ chốt thu nhập tác giả." | Ẩn |
| Đã chốt, chưa công bố | "Số liệu đã chốt, sẵn sàng công bố." | Hiện |
| Đã công bố | Không có thông báo; ghi ngày công bố cạnh tiêu đề | Ẩn |

- 4 số chính: Doanh thu, Phụ huynh trả phí, Phụ huynh mới, Lượt đọc hoàn thành. Báo cáo cũ thiếu dữ liệu thì bỏ thẻ tương ứng.
- Thanh truyện: đã duyệt, đang xử lý (= được tạo − duyệt − từ chối, không âm), bị từ chối. Luôn có chữ và số, không chỉ dựa vào màu. 0 truyện thì ghi "Chưa có truyện AI nào được tạo trong kỳ" và không vẽ thanh.
- **Tài chính:** Giao dịch đã trả, Quỹ tác giả, Tác giả nhận, Quỹ chưa chia (= quỹ − tác giả nhận, không âm).
  - "Tác giả nhận" kèm chữ "(dự kiến)" khi còn phần chưa chốt.
  - Quỹ tác giả có chú thích: "Trích từ tiền gói theo tỷ lệ, chia theo số ngày của gói nằm trong kỳ."
- **Người dùng và lượt AI:** Tổng phụ huynh, Hồ sơ bé, Lượt AI cấp trong kỳ, Lượt AI dùng trong kỳ.
- Giữ cảnh báo giao dịch sai số tiền, tài khoản bị khoá và bảng chi tiết tác giả (gập sẵn). Dưới bảng ghi: "Gồm cả phụ huynh có truyện chia sẻ và tác giả không còn hoạt động."
- Tải lỗi (danh sách hoặc chi tiết): hiện lỗi và nút "Thử lại", không đứng ở "Đang tải…".
- Màn hình hẹp: danh sách nằm trên, chi tiết nằm dưới, bảng số còn một cột. Màu chỉ dùng biến token, kiểm tra cả theme tối.

## 6. File cần sửa

Backend:
- `Features/BusinessReports/Services/BusinessReportService.cs`: quy tắc 4.1; thêm tham số tuỳ chọn `TimeProvider? clock` ở cuối constructor để test được mốc ngày.
- `Features/BusinessReports/DTOs/BusinessReportDtos.cs`: trường 4.2.
- `Controllers/BusinessReportController.cs`: chỉ sửa chú thích XML.
- `tests/StoryPlatform.UnitTests/Features/BusinessReports/BusinessReportRevenueSnapshotTests.cs` (test mục 7, dùng kho dữ liệu trong bộ nhớ có sẵn).
- `docs/API_FRONTEND_ACTOR_FLOWS.md`: quy tắc chốt và trường mới.

Frontend (`src/`):
- `app/features/staff/AdminSavedReportsTab.tsx`, `app/features/staff/AdminReportDetail.tsx`.
- `app/features/staff/savedReportMonths.ts` (mới): hàm thuần dựng danh sách tháng và tìm tháng liền trước.
- `app/types/backendContracts.ts`: trường 4.2.
- `app/styles/features/staff/staff.css`: khối `.sr-*`.
- `tests/unit/staff/`: test mới; `adminReportState.test.tsx` thêm trạng thái mới; giữ `adminSavedReportsOverlap.test.ts`.
- `docs/core-api-coverage.json`: `getReport` không còn nơi gọi, vì danh sách đã trả đủ số liệu của từng báo cáo.

`PeriodPicker`, `KpiCard`, `StatCard` dùng chung với trang khác nên không sửa.

## 7. Test

Backend, dùng đồng hồ giả:
1. Tháng vừa hết, thu nhập chưa chốt: đọc không chốt, không ghi DB, `AwaitingEarningsClose = true`.
2. Có kỳ thu nhập phủ đến ngày cuối tháng: đọc thì chốt.
3. Kỳ thu nhập mới phủ một phần tháng: vẫn chờ.
4. Sang tháng thứ hai mà thu nhập chưa chốt: vẫn chốt báo cáo.
5. Kỳ không trọn tháng đã hết: chốt ngay như cũ.
6. Công bố khi đang chờ: 409, không đổi DB, không ghi audit.
7. Tạo báo cáo cho tháng vừa hết khi thu nhập chưa chốt: chưa chốt.

Frontend:
8. Danh sách tháng: chèn tháng thiếu, qua ranh giới năm, danh sách rỗng, kỳ lẻ chồng tháng.
9. Tháng liền trước: tháng 11 không so với tháng 9; tháng 1 so với tháng 12 năm trước.
10. Bốn trạng thái: đúng thông báo, nút Công bố chỉ hiện khi đã chốt và chưa công bố.
11. Thanh truyện và "Quỹ chưa chia" đúng số, gồm trường hợp 0 truyện.

Test cũ phải vẫn pass. Một ngoại lệ đã biết: `BusinessReportRevenueSnapshotTests.GenerateAsync_WithCreatorStatistics_SnapshotsCreatorFiguresOfThePeriod` chốt báo cáo tháng 11/2026 bằng giờ thật và không có kỳ thu nhập, nên sẽ hỏng khi chạy trong tháng 12/2026. Chỉ truyền đồng hồ giả (tháng 1/2027) vào test này, giữ nguyên mọi kỳ vọng. Test cũ khác hỏng do quy tắc mới thì dừng và báo.

## 8. Thứ tự và triển khai

1. Backend trước, frontend sau. Trường mới chỉ là thêm vào, nên frontend cũ vẫn chạy với backend mới.
2. Quy tắc 4.1 cần lên prod **trước 07:00 ngày 1/1/2027** để kịp cho báo cáo tháng 12. Merge vào `main` của Backend sẽ tự deploy Core API, nên việc merge do người dùng quyết định.
3. Nếu không kịp, không mở trang Báo cáo đã lưu từ 07:00 ngày 1/1 đến khi thu nhập tháng 12 được chốt. Báo cáo đã chốt sớm thì bản sửa này không tự sửa lại.
