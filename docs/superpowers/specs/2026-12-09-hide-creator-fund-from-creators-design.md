# Ẩn quỹ nhà sáng tạo khỏi Creator

Ngày: 09/12/2026 · Phạm vi: `AI_Storytelling_Backend` và `AI_Storytelling_Frontend` · Nhánh hiện tại của cả hai repo: `feat/creator-fund-by-cycle-days`

## 1. Lý do

Tab **Thống kê → Thu nhập** của Creator (`/staff/stats?tab=income`) đang hiện thẻ "Quỹ nhà sáng tạo kỳ". Đây là tổng tiền chia cho mọi Creator của cả nền tảng, tức số liệu kinh doanh. Chỉ Admin được xem số này. Creator chỉ nên thấy số liệu của chính mình.

Chỉ bỏ thẻ thì chưa đủ vì còn hai chỗ lộ quỹ:

1. Dòng phụ "Chiếm x% tổng lượt của mọi nhà sáng tạo" dưới thẻ Lượt hợp lệ. Thu nhập ÷ x% ra đúng quỹ (ví dụ thật: 886 đ ÷ 6% ≈ 14.800 đ, quỹ là 15.069 đ). Dòng này cũng cho biết tổng lượt hợp lệ của cả nền tảng.
2. API `GET /api/v1/CreatorStatistics/revenue` trả `creatorFundVnd` và `totalValidReadsAllCreators` cho Creator. Mở DevTools là đọc được.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- API dành cho Creator không còn trả `creatorFundVnd` và `totalValidReadsAllCreators`.
- Tab Thu nhập của Creator không còn thẻ quỹ và dòng "Chiếm x%".
- Thu nhập ước tính của Creator vẫn tính đúng như cũ.

**Không làm**
- Không đổi công thức chia quỹ (`quỹ × lượt của mình ÷ tổng lượt`, làm tròn xuống).
- Không đổi các màn của Admin: thống kê Creator, thống kê doanh thu, báo cáo kinh doanh, chốt kỳ. Admin vẫn xem được quỹ và tổng lượt.
- Không đổi `GetPeriodEarningsAsync` / `CreatorPeriodEarningsDto`. Hai thứ này chỉ dùng nội bộ khi chốt kỳ.
- Không bỏ `readingFundRate`, `creativeFundRate` và chú thích (i). Đó là luật chia tiền, không phải số tiền cụ thể.
- Không bỏ thẻ "Thu nhập mỗi lượt hợp lệ". Chỉ nhìn số này thì không suy ra được quỹ.

**Phản mục tiêu** (làm thế này là sai dù chạy được)
- Chỉ ẩn trên giao diện mà API vẫn trả hai trường.
- Trả `0` hoặc `null` thay vì bỏ hẳn trường, vì client cũ có thể hiển thị "0 đ" như số thật.
- Thu nhập ước tính đổi giá trị sau thay đổi này.

## 3. Phương án

| Phương án | Kết quả |
|---|---|
| A. Chỉ sửa frontend | Bị loại: số vẫn nằm trong dữ liệu API trả về |
| **B. Sửa backend và frontend (đã chọn)** | Bỏ hai trường khỏi DTO dành cho Creator, bỏ thẻ và dòng % trên giao diện |

Người dùng chọn B ngày 09/12/2026.

## 4. Backend

### 4.1 DTO
Trong `CreatorRevenueStatisticsDto` (`StoryPlatform.Application/Features/CreatorStatistics/DTOs/CreatorStatisticsDtos.cs`):
- Xoá thuộc tính `CreatorFundVnd` và `TotalValidReadsAllCreators`.
- Sửa summary của `EstimatedEarningsVnd` để không nhắc tới thuộc tính đã xoá, ví dụ: "Phần của Creator trong quỹ Creator của kỳ: lượt hợp lệ của mình × quỹ ÷ tổng lượt hợp lệ của mọi Creator, làm tròn xuống đến đồng."

`GetRevenueAsync` chỉ có một nơi gọi là `CreatorStatisticsController.GetRevenue` (route Creator), nên xoá ở DTO không ảnh hưởng Admin.

### 4.2 Service
`CreatorStatisticsService.GetRevenueAsync` vẫn tính `fund` và `allValidReads` như cũ để ra `EstimatedEarningsVnd` và thu nhập từng truyện. Chỉ bỏ hai dòng gán vào DTO. Không đổi gì khác.

### 4.3 Controller
`CreatorStatisticsController.GetRevenue`: sửa XML summary. Bỏ cụm "Quỹ Creator của kỳ và", chỉ còn mô tả thu nhập dự kiến của Creator.

## 5. Frontend (`AI_Storytelling_Frontend/src`)

- `app/types/backendContracts.ts`: bỏ `creatorFundVnd` và `totalValidReadsAllCreators` khỏi kiểu `CreatorRevenueStatisticsDto` (khoảng dòng 3387–3391). Không đụng kiểu khác có `creatorFundVnd` (ví dụ dòng 3371, `types/creatorAdmin.ts`), vì đó là kiểu của Admin.
- `app/features/staff/CreatorIncomeTab.tsx`:
  - Bỏ thẻ "Quỹ nhà sáng tạo kỳ". Hàng KPI còn 3 thẻ theo thứ tự: Thu nhập ước tính (hero), Lượt hợp lệ của bạn, Thu nhập mỗi lượt hợp lệ.
  - Bỏ `validReadsSub` (dòng "Chiếm x%…"). Thẻ Lượt hợp lệ không có dòng phụ.
  - Điều kiện `empty` bỏ `data.creatorFundVnd`, còn `[estimatedEarningsVnd, myValidReads, incomePerRead]`.
  - Giữ nguyên `earningsInfo`.
- CSS (`app/styles/features/staff/creator-statistics/CreatorStatistics.css`): lưới `.crs-kpis` có 12 cột, mỗi thẻ `span 3`. Lưới này dùng chung cho cả 4 tab (Tổng quan, Lượt đọc, Nội dung, Thu nhập), nên không sửa luật chung. Thêm class phụ `crs-kpis-3` cho riêng tab Thu nhập (`<div className="crs-kpis crs-kpis-3">`):
  - Mặc định: `.crs-kpis-3 > .kpi-card { grid-column: span 4; }`, 3 thẻ đầy một hàng.
  - `width < 768px` (luật chung đang là `span 6`): thẻ hero `span 12` ở hàng đầu, hai thẻ còn lại `span 6` ở hàng dưới, không để ô trống.
  - Đặt luật `crs-kpis-3` sau luật chung tương ứng để thắng theo thứ tự. Các breakpoint nhỏ hơn đang có giữ nguyên.
- Ba tab còn lại không đọc hai trường này (đã kiểm `grep` ngày 09/12/2026). Chỗ khác trong `app/` đọc `creatorFundVnd` hoặc `totalValidReadsAllCreators` từ dữ liệu `revenue` của Creator: sau khi bỏ kiểu, `tsc` sẽ báo. Sửa theo cùng nguyên tắc (không hiển thị quỹ cho Creator).

## 6. Trường hợp biên

- Creator chưa có lượt hợp lệ nào nhưng quỹ > 0: trước đây tab không rỗng vì thẻ quỹ khác 0. Nay hiện `StatsEmpty`. Đây là hành vi đúng vì không còn gì của riêng Creator để hiện.
- So sánh với kỳ trước (`previous`) của ba thẻ còn lại giữ nguyên.

## 7. Test

**Backend** (`tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`, `tests/StoryPlatform.IntegrationTests/Postgres/SubscriptionPostgresTests.cs`)
- Test mới `CreatorRevenueStatisticsDto_DoesNotExposeCreatorFundOrTotalValidReads`: dùng reflection kiểm `typeof(CreatorRevenueStatisticsDto)` không có thuộc tính `CreatorFundVnd` và `TotalValidReadsAllCreators`.
- Quyết định thiết kế cho các test cũ đang assert hai trường đã xoá trên kết quả `GetRevenueAsync`: **được phép viết lại** vì yêu cầu đã đổi. Cách viết lại: bỏ phần assert hai trường đó và assert `EstimatedEarningsVnd` (cùng thu nhập từng truyện nếu test đã kiểm) bằng **số cụ thể** tính từ dữ liệu của chính test. Ví dụ quỹ 24600, tổng 7 lượt, của mình 3 lượt → `EstimatedEarningsVnd == 10542`. Nếu test cần quỹ để tính số kỳ vọng thì lấy từ dịch vụ thống kê doanh thu mà test đã dựng, hoặc từ `GetPeriodEarningsAsync` của cùng kỳ. Không nới lỏng kỳ vọng (không đổi `Equal` thành `True(x > 0)`).
- Test của `GetPeriodEarningsAsync` (ví dụ quanh dòng 1207, 1237) và test Admin giữ nguyên.
- (Bổ sung 09/12/2026 sau khi CI lỗi) `tests/StoryPlatform.IntegrationTests/Api/CreatorStatisticsApiTests.cs`, test `Creator_SeesOwnReadingAndEstimatedEarnings_ButNotAnotherCreators`: đang đọc `creatorFundVnd`, `totalValidReadsAllCreators` từ JSON của `/CreatorStatistics/revenue`. Viết lại thành assert `(myValidReads, estimatedEarningsVnd) == (1, 2500)`, và thêm assert JSON `revenue` không có thuộc tính `creatorFundVnd` hay `totalValidReadsAllCreators` (`TryGetProperty` trả `false`). `RevenueStatisticsApiTests` gọi API Admin nên giữ nguyên.

**Frontend** (`tests/unit/staff/`)
- `creatorStatistics.test.tsx`, test "(b) displays … 'Quỹ nhà sáng tạo'": đổi kỳ vọng. Tab Thu nhập **không** chứa "Quỹ nhà sáng tạo kỳ" và không chứa "tổng lượt của mọi nhà sáng tạo"; vẫn chứa "250.000 đ" và "25".
- Thêm kiểm tra hàng KPI có đúng 3 thẻ với nhãn: "Thu nhập ước tính", "Lượt hợp lệ của bạn", "Thu nhập mỗi lượt hợp lệ".
- Bỏ `creatorFundVnd`, `totalValidReadsAllCreators` khỏi fixture revenue trong `creatorStatistics.test.tsx` và `creatorOverviewTab.test.tsx`.
- Test của màn Admin (`creatorsStatsTab`, `revenueStatsTab`, `planSettingsTabs`) giữ nguyên.

**Lệnh**
- Backend: `dotnet build` và `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorStatistics"`. Test Postgres chạy khi có Docker. Bắt buộc chạy thêm `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~CreatorStatisticsApiTests|FullyQualifiedName~RevenueStatisticsApiTests"` (không cần Docker).
- Frontend (trong `src`): `npx vitest run tests/unit/staff` và `npx tsc --noEmit -p .`

## 8. Tài liệu (Claude cập nhật)

- `AI_Storytelling_Backend/docs/PARENT_PLANS_PAYMENT_API_GUIDE.md` mục 7.2: bỏ hai dòng `creatorFundVnd`, `totalValidReadsAllCreators`. Viết lại dòng `estimatedEarningsVnd` thành "phần của Creator trong quỹ của kỳ: lượt hợp lệ của mình × quỹ ÷ tổng lượt hợp lệ của mọi Creator (hai số này chỉ Admin xem), làm tròn xuống". Thêm một câu: quỹ và tổng lượt chỉ Admin xem.
- `AI_Storytelling_Frontend/src/docs/superpowers/specs/2026-12-03-creator-statistics-redesign-design.md`: ghi chú ở bảng KPI rằng thẻ 3 và dòng phụ của thẻ 2 đã bỏ theo spec này.

## 9. Ràng buộc

- Hai repo sửa song song được vì không chung file. Phải deploy backend và frontend cùng đợt. Nếu chỉ deploy frontend thì không lỗi, nhưng quỹ vẫn lộ qua API.
- Không commit hay push. Người dùng tự commit.
