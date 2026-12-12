# Báo cáo đã lưu: tạm tính khi kỳ còn chạy, tự chốt khi hết kỳ — Thiết kế

Ngày: 2026-12-12 · Phạm vi: Backend (`AI_Storytelling_Backend`) + Frontend (`AI_Storytelling_Frontend`) · Bước 5.5 (Business Report), F-15, F-16

## 1. Lý do

Trang **Báo cáo đã lưu** (`/staff/saved-reports`) hiện doanh thu tháng 12/2026 là 99.000 đ, thấp hơn nhiều so với doanh thu thật.

Nguyên nhân: `BusinessReportService.GenerateAsync` tính số liệu **một lần, lúc bấm "Tổng hợp"**, rồi lưu cố định vào `RevenueSnapshotJson`, `AccountSnapshotJson`, `CreatorSnapshotJson` và các cột `StoriesGenerated`, `StoriesApproved`, `StoriesRejected`, `ReadingSessionsCompleted`. Báo cáo tháng 12 được tạo vào ngày 11/12, nên chỉ chứa giao dịch Paid đến lúc đó (1 giao dịch, 99.000 đ). Kỳ báo cáo vẫn ghi đủ 1/12–31/12, nhưng số liệu sau thời điểm tạo không bao giờ được cộng thêm.

Lỗi này dễ lặp lại vì:
- Bộ chọn kỳ mặc định là "Tháng này" (`defaultPeriod` trong `app/lib/monthPeriods.ts`), nên cứ bấm "Tổng hợp" là chụp một tháng chưa hết.
- Không có cách làm mới. Backend chặn tạo báo cáo chồng kỳ (409), không có API tạo lại hay xoá. Nút "Tổng hợp" ở frontend chỉ mở lại báo cáo cũ.
- Báo cáo chụp giữa kỳ vẫn công bố được (`PublishAsync` không kiểm tra kỳ), và báo cáo đã công bố hiện cho phụ huynh qua `GET /BusinessReport/latest-published`.

Ngoài ra, phần so sánh với kỳ trước ("▼ 87,5 %") đặt một tháng mới chạy 11 ngày cạnh một tháng đủ, nên con số giảm này gây hiểu nhầm.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Vẫn tổng hợp được báo cáo cho kỳ đang chạy (kể cả "Tháng này"). Trong lúc kỳ chưa hết, báo cáo là **tạm tính**: mỗi lần xem, số liệu được tính lại trực tiếp và kèm thời điểm tính.
- Khi kỳ đã hết, báo cáo được **chốt**: tính lần cuối, lưu cố định, rồi không đổi nữa.
- Chỉ báo cáo của kỳ đã hết mới công bố được. Bấm công bố một báo cáo chưa chốt (kỳ đã hết) thì chốt luôn rồi công bố.
- Báo cáo tháng 12/2026 hiện có tự trở về đúng mà không cần chạy SQL tay trên prod (xem mục 6).

**Không làm**
- Không đổi công thức trong `RevenueStatisticsService`, `UserAccountStatisticsService`, `CreatorStatisticsService` (chỉ Paid, theo `PaidAt`, kỳ cắt theo UTC… giữ nguyên).
- Không lưu lịch sử các lần tổng hợp (đó là cách 5, đã bỏ).
- Không thêm worker chạy nền để chốt. Việc chốt diễn ra khi có người đọc báo cáo hoặc bấm công bố (mục 4.3).
- Không thêm API xoá báo cáo.
- Không đổi trang **Thống kê** hay API `admin/revenue|accounts|creators`.
- Không đổi `BusinessReportDto` (DTO công khai cho phụ huynh).

**Phản mục tiêu** (có chạy được vẫn coi là hỏng)
- Báo cáo đã chốt thay đổi số liệu sau khi chốt.
- Báo cáo của kỳ chưa hết có trạng thái "Đã công bố" sau khi triển khai (kể cả báo cáo cũ).
- Các báo cáo seed của những tháng trước bị tính lại và mất số liệu seed.
- Phụ huynh thấy số liệu tạm tính qua `latest-published`.

## 3. Phương án

| Cách | Mô tả | Lý do bỏ / chọn |
|---|---|---|
| 1 | Chặn tổng hợp kỳ chưa hết, thêm nút "Tổng hợp lại" cho báo cáo chụp sớm | Không xem được số giữa tháng trên trang này |
| 2 | Cho tổng hợp lại khi còn là bản nháp, khoá khi công bố | Vẫn công bố được số liệu chưa đủ kỳ; báo cáo tháng 12 phải sửa bằng SQL |
| 3 | Chỉ chặn kỳ chưa hết | Báo cáo tháng 12 phải xoá bằng SQL tay trên prod |
| **4 (đã chọn)** | **Tạm tính khi kỳ còn chạy, tự chốt khi hết kỳ** | Xem được số giữa kỳ, đồng thời báo cáo công bố luôn đủ kỳ; khối lượng vừa phải |
| 5 | Lưu lịch sử mọi lần tổng hợp, công bố theo bản chọn | Nặng gấp 2–3 lần, vẫn công bố nhầm được bản giữa kỳ |

Người dùng chọn cách 4 ngày 12/12/2026.

## 4. Quy tắc nghiệp vụ

### 4.1 Khái niệm

- **Kỳ đã kết thúc**: `DateTime.UtcNow >= toExclusive`, với `(from, toExclusive) = ReportPeriod.Resolve(PeriodStart, PeriodEnd)`. Cắt theo UTC như toàn bộ phần báo cáo hiện nay. Với giờ Việt Nam, kỳ tháng 12 kết thúc lúc 07:00 ngày 1/1. *(Quyết định của Claude: giữ nhất quán với cách cắt kỳ hiện có.)*
- **Đã chốt**: cột mới `BusinessReport.FinalizedAt` (`DateTime?`, UTC) khác null. Khi đã chốt, các cột số và ba cột JSON là số liệu cố định.
- **Tạm tính**: `FinalizedAt == null`. Số liệu lưu trong DB (nếu có) không được dùng để hiển thị.

Ba trạng thái hiển thị (không thêm giá trị enum, suy từ `Status` + `FinalizedAt`):

| `Status` | `FinalizedAt` | Hiển thị |
|---|---|---|
| Compiling | null | **Tạm tính** |
| Compiling | có | **Bản nháp** (đã chốt, chưa công bố) |
| Published | có | **Đã công bố** |
| Published | null | Không được tồn tại sau khi triển khai (mục 6) |

### 4.2 Tổng hợp (`GenerateAsync`)

- Giữ nguyên: kiểm tra quyền, `ReportPeriod.Resolve`, chặn chồng kỳ (409), audit `BusinessReportGenerated`.
- Tính số liệu như hiện nay (tách ra một hàm dùng chung, mục 4.5) và lưu vào entity.
- Kỳ đã kết thúc → `FinalizedAt = UtcNow` (giống hành vi cũ, nay có đánh dấu).
- Kỳ chưa kết thúc → `FinalizedAt = null` (tạm tính). Số liệu vừa tính vẫn lưu vào DB, nhưng chỉ là bản ghi tham khảo, không dùng để hiển thị.
- Audit `BusinessReportGenerated` thêm trường `finalized` (bool) vào `afterState`.

### 4.3 Đọc (`GetByIdAsync`, `ListAsync`)

Với mỗi báo cáo trả về:
1. Đã chốt → trả số liệu đã lưu như hiện nay.
2. Chưa chốt và kỳ đã kết thúc → **chốt**: tính lại, ghi vào entity, đặt `FinalizedAt = UtcNow`, `SaveChanges`, ghi audit `BusinessReportFinalized` (actor `null`, `afterState` gồm `periodStart`, `periodEnd`, `TotalRevenueVnd`, `PaidTransactionCount`, `trigger = "read"`), rồi trả số liệu đó. Nếu báo cáo đang `Published` (trường hợp báo cáo cũ ở mục 6), xoá cache `LatestPublishedCacheKey` sau khi lưu.
3. Chưa chốt và kỳ chưa kết thúc → tính trực tiếp, **không ghi DB**, trả số liệu đó.

DTO admin (`AdminBusinessReportDto`) thêm:
- `IsFinalized` (bool).
- `FinalizedAt` (`DateTime?`).
- `DataAsOf` (`DateTime`): thời điểm của số liệu trả về. Đã chốt thì bằng `FinalizedAt`; tạm tính thì bằng `UtcNow` lúc tính.

`ListAsync`: số báo cáo chưa chốt tối đa chỉ vài cái (không có kỳ chồng nhau), nên tính trực tiếp từng cái trong trang là chấp nhận được. Tính tuần tự, không chạy song song trên cùng `IUnitOfWork`.

Hai yêu cầu đọc cùng lúc có thể cùng chốt một báo cáo. Lần ghi sau đè lần ghi trước, số liệu gần như giống nhau (cùng dữ liệu nguồn, kỳ đã đóng). Chấp nhận, không thêm khoá. *(Quyết định của Claude.)*

### 4.4 Công bố (`PublishAsync`)

Theo thứ tự:
1. Kiểm tra quyền, không tìm thấy → 404, đã `Published` → 409 (giữ nguyên).
2. **Mới:** kỳ chưa kết thúc → `ConflictException("Kỳ báo cáo chưa kết thúc, chưa công bố được. Báo cáo đang ở dạng tạm tính.")` (409).
3. **Mới:** chưa chốt (kỳ đã hết) → chốt như mục 4.3 bước 2, nhưng audit `BusinessReportFinalized` dùng actor là admin và `trigger = "publish"`.
4. Đặt `Published`, `PublishedAt`, lưu, audit `BusinessReportPublished`, xoá cache (giữ nguyên).

### 4.5 Hàm tính dùng chung

Tách phần tính trong `GenerateAsync` (dòng 72–90 hiện tại: truyện AI trong kỳ, phiên đọc hoàn thành, ba service thống kê) thành một hàm private, ví dụ `ComputeAsync(from, lastDay, ct)`. Hàm trả một kiểu nội bộ chứa đủ 4 số truyện/phiên đọc cùng 3 DTO. Có thêm một hàm áp kết quả này vào entity và một hàm dựng `AdminBusinessReportDto` từ kết quả. Generate, chốt và tạm tính đều dùng chung, không chép code.

### 4.6 Phụ huynh (`GetLatestPublishedAsync`)

Không đổi. Nhờ mục 4.4 và mục 6, báo cáo `Published` luôn là báo cáo đã chốt.

## 5. Frontend

- **Kiểu dữ liệu** (`app/types/backendContracts.ts`): `AdminBusinessReportDto` thêm `isFinalized: boolean; finalizedAt: string | null; dataAsOf: string`.
- **Nhãn trạng thái** (`AdminReportDetail.tsx`, `ReportStatusPill`): nhận cả báo cáo (hoặc `status` + `isFinalized`) để hiện 3 nhãn ở mục 4.1. Tạm tính dùng tông `wait`, Bản nháp dùng tông `draft`, Đã công bố dùng tông `ok`. Danh sách bên trái (`AdminSavedReportsTab.tsx`) dùng cùng nhãn này.
- **Chi tiết khi tạm tính**:
  - Cạnh nhãn hiện dòng phụ "số liệu tính đến HH:mm dd/MM/yyyy" (theo `dataAsOf`, giờ máy người xem). Báo cáo đã chốt hiện "chốt HH:mm dd/MM/yyyy".
  - Nút **Công bố** bị tắt, kèm `title`: "Kỳ chưa kết thúc, chưa công bố được."
  - **Ẩn mũi tên % so với kỳ trước** trên các thẻ KPI và ẩn chữ "so với …", vì so một kỳ chưa đủ với một kỳ đủ là sai lệch. *(Quyết định của Claude.)*
- **Bộ chọn kỳ**: giữ mặc định "Tháng này" (giờ đã hợp lệ).
- **Sau khi bấm "Tổng hợp"**: toast "Đã tổng hợp báo cáo kỳ này." khi báo cáo đã chốt; "Đã tạo báo cáo tạm tính. Số liệu sẽ tự chốt khi kỳ kết thúc." khi `isFinalized = false`.
- **Lỗi 409 khi công bố**: hiện toast `warn` với message của backend (nút đã tắt nên chỉ gặp khi dữ liệu cũ trên màn hình).
- Màu chỉ dùng biến token, chữ tiếng Việt, kiểm tra cả theme tối (theo `AGENTS.md` của frontend).

## 6. Dữ liệu cũ (migration)

Migration EF mới `AddBusinessReportFinalizedAt`:
1. Thêm cột `"FinalizedAt"` (timestamp with time zone, nullable) vào `business_reports`.
2. Báo cáo được tạo sau khi kỳ đã hết thì coi là đã chốt:
   `UPDATE business_reports SET "FinalizedAt" = "CreatedAt" WHERE "CreatedAt" >= "PeriodEnd" + INTERVAL '1 day';`
3. Báo cáo đã công bố khi kỳ chưa hết thì trả về tạm tính:
   `UPDATE business_reports SET "Status" = 'Compiling', "PublishedAt" = NULL WHERE "FinalizedAt" IS NULL AND "Status" = 'Published' AND "PeriodEnd" + INTERVAL '1 day' > NOW();`
   → Báo cáo tháng 12/2026 trên prod trở thành **Tạm tính**, phụ huynh thấy lại báo cáo tháng 11.
4. Báo cáo chụp sớm nhưng kỳ đã hết (`FinalizedAt` null, kỳ đã qua) giữ nguyên trạng thái. Lần đọc tiếp theo tự chốt lại với số liệu đủ kỳ (mục 4.3), kể cả khi đang `Published`.
5. `Down`: chỉ xoá cột. Không khôi phục trạng thái `Published` đã gỡ ở bước 3.

`PeriodEnd` và `CreatedAt` đều là `timestamp with time zone` (theo `ApplicationDbContextModelSnapshot`), và `PeriodEnd` lưu 00:00 UTC của ngày cuối kỳ. Vì vậy so trực tiếp với `NOW()` là đúng, không dùng `AT TIME ZONE`.

**Seed** (`Database/Seed/33_business_reports.sql`): seed chạy sau migration, nên phải ghi thêm cột `"FinalizedAt"` = cùng giá trị `"CreatedAt"` cho mọi dòng. Nếu không, lần đọc đầu tiên sẽ tính lại các tháng seed và ghi đè số liệu seed (vi phạm phản mục tiêu). Mọi dòng seed đều là tháng đã qua và `CreatedAt` = ngày đầu tháng kế tiếp, nên điều kiện đã chốt luôn đúng.

## 7. File cần sửa

Backend:
- `src/Core/StoryPlatform.Domain/Entities/BusinessReport.cs`: thêm `FinalizedAt`.
- `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AddBusinessReportFinalizedAt.cs` (+ `.Designer.cs`, cập nhật `ApplicationDbContextModelSnapshot.cs`): tạo bằng `dotnet ef migrations add`, rồi thêm SQL dữ liệu ở mục 6.
- `src/Core/StoryPlatform.Application/Features/BusinessReports/DTOs/BusinessReportDtos.cs`: 3 trường mới trên `AdminBusinessReportDto`.
- `src/Core/StoryPlatform.Application/Features/BusinessReports/Services/BusinessReportService.cs`: mục 4.2–4.5. `MapToAdminDto` không còn là static thuần nếu cần tính trực tiếp.
- `src/Core/StoryPlatform.Api/Controllers/BusinessReportController.cs`: chỉ cập nhật XML doc của `Generate` và `Publish` cho đúng hành vi mới; không đổi route.
- `Database/Seed/33_business_reports.sql`: thêm cột `"FinalizedAt"`.
- `tests/StoryPlatform.UnitTests/Features/BusinessReports/BusinessReportServiceTests.cs` (và `BusinessReportRevenueSnapshotTests.cs` nếu cần).

Frontend:
- `src/app/types/backendContracts.ts`
- `src/app/features/staff/AdminReportDetail.tsx`
- `src/app/features/staff/AdminSavedReportsTab.tsx`
- `src/app/services/staffService.ts` (chỉ sửa kiểu trả của `generateReport` sang `AdminBusinessReportDto` nếu cần để đọc `isFinalized`)
- Test Vitest trong `src/tests/unit/staff/` (file mới hoặc thêm vào file có sẵn).

Không file nào khác.

## 8. Trường hợp biên

- Kỳ kết thúc đúng hôm nay: `PeriodEnd = hôm nay` thì kỳ kết thúc lúc 00:00 UTC ngày mai. Trước mốc đó là tạm tính.
- Kỳ bắt đầu trong tương lai: vẫn cho tạo (như hiện nay), là tạm tính, số liệu bằng 0.
- Kỳ tuỳ chọn nhiều tháng (ví dụ "3 tháng gần đây" kết thúc hôm nay): tạm tính cho đến hết ngày cuối.
- Báo cáo cũ có cột JSON null (trước khi có snapshot) và đã chốt: trả `Revenue/Accounts/Creators = null` như hiện nay, không tính bù.
- Báo cáo cũ chưa chốt, kỳ đã qua, đang `Published`: lần đọc đầu tự chốt lại, số liệu công bố được sửa cho đủ kỳ, cache phụ huynh bị xoá.
- `CreatorStatisticsService` null (DI tuỳ chọn): `Creators = null` cả khi tạm tính và khi chốt.
- Công bố báo cáo tạm tính: 409, không đổi gì trong DB, không ghi audit.

## 9. Test cần viết

Backend (xUnit, `BusinessReportServiceTests`). Dùng mốc thời gian tương đối với `DateTime.UtcNow` như các test hiện có.
1. `GenerateAsync_PeriodEnded_SetsFinalizedAt`.
2. `GenerateAsync_PeriodNotEnded_LeavesFinalizedAtNull_AndReturnsProvisional` (`IsFinalized = false`, `DataAsOf` gần `UtcNow`).
3. `GetByIdAsync_Provisional_ComputesLive_DoesNotPersist`: thêm một giao dịch Paid sau khi tạo, đọc lại thì doanh thu tăng, entity trong DB không đổi.
4. `GetByIdAsync_FinalizedReport_ReturnsStoredSnapshot_IgnoresNewData`.
5. `GetByIdAsync_UnfinalizedAndPeriodEnded_FinalizesOnce_AndAudits` (`BusinessReportFinalized`, actor null).
6. `ListAsync_MixedReports_ProvisionalLive_FinalizedStored`.
7. `PublishAsync_PeriodNotEnded_ThrowsConflict_NoChanges`.
8. `PublishAsync_PeriodEndedNotFinalized_FinalizesThenPublishes` (audit có actor admin, `trigger = "publish"`).
9. `GetByIdAsync_FinalizesPublishedLegacyReport_InvalidatesLatestPublishedCache`.

Các test hiện có (`GenerateAsync_ComputesMetricsFromStoriesAndReadingSessions`, `PublishAsync_Valid_SetsPublishedStatusAndAudits`, …) phải vẫn pass. Nếu một test cũ dựng báo cáo có kỳ chưa kết thúc rồi công bố, test đó hỏng là **do quy tắc mới**: người triển khai dừng lại và báo, không tự sửa kỳ vọng.

**Quyết định 12/12/2026 (sau khi CI fail):** integration test `RevenueStatisticsApiTests.Admin_SeesPaidRevenueForThePeriod_ThenGeneratesAndPublishesTheReport` công bố một báo cáo kỳ hôm nay và kỳ vọng số liệu đã chụp không đổi. Cả hai điều này trái với quy tắc mới. Test được sửa như sau, vẫn giữ đủ các luồng nó kiểm:
- Báo cáo kỳ hôm nay là tạm tính (`isFinalized = false`). Công bố báo cáo này trả 409. Sau khi có giao dịch mới, đọc lại báo cáo thấy doanh thu tăng (206.000).
- Luồng công bố thành công, công bố lần hai bị 409, và phần phụ huynh xem `latest-published` chuyển sang một báo cáo của kỳ đã kết thúc (30 ngày trước, được chốt ngay khi tạo).

Frontend (Vitest):
10. Nhãn trạng thái: đủ 3 trường hợp Tạm tính / Bản nháp / Đã công bố.
11. Báo cáo tạm tính: nút Công bố bị tắt, không hiện "so với …", có dòng "số liệu tính đến".

## 10. Tài liệu cần cập nhật

- Tài liệu API / test guide của Business Report trong `docs/` (nếu có trang nhắc hành vi "chụp tại thời điểm tạo"): Claude cập nhật sau khi code xong.
- `AI_Storytelling_Frontend/src/docs/core-api-coverage.json`: không cần đổi (không có endpoint mới).

## 11. Ràng buộc

- Không đổi route, không thêm endpoint, không đổi `BusinessReportDto` công khai.
- Migration phải chạy an toàn trên prod có dữ liệu, không xoá dòng nào.
- Deploy Core API không chạy CDK. Thay đổi này không đụng hạ tầng.
- Không đọc, in hay chép `appsettings.*.json` / connection string.
