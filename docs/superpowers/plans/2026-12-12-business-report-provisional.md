# Báo cáo đã lưu: tạm tính / tự chốt — Implementation Plan

> **For agentic workers:** Theo `D:\University\Term9\SEP490\CLAUDE.md`: Codex làm từng Task qua `codex exec`, Claude review diff và tự chạy test. Steps dùng checkbox (`- [ ]`).

**Goal:** Báo cáo của kỳ còn chạy được tính trực tiếp mỗi lần xem (tạm tính). Khi kỳ hết, báo cáo được chốt một lần rồi cố định. Chỉ công bố được báo cáo của kỳ đã hết.

**Architecture:** Thêm cột `BusinessReport.FinalizedAt`. `BusinessReportService` tách phần tính số liệu thành một hàm dùng chung. Mỗi lần đọc, service quyết định trả số đã lưu, chốt rồi trả, hay tính trực tiếp mà không ghi DB. Frontend suy ra 3 nhãn từ `status` + `isFinalized`; khi tạm tính thì tắt nút Công bố và ẩn phần so sánh.

**Tech Stack:** .NET 10, EF Core + PostgreSQL, xUnit + Moq; Next.js + React, Vitest.

**Spec:** `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-12-business-report-provisional-design.md`

## Global Constraints

- Kỳ đã kết thúc ⇔ `DateTime.UtcNow >= toExclusive`, với `(from, toExclusive) = ReportPeriod.Resolve(PeriodStart, PeriodEnd)`.
- Không thêm endpoint, không đổi route, không đổi `BusinessReportDto` (DTO công khai). Chỉ `AdminBusinessReportDto` có trường mới.
- Không đổi `RevenueStatisticsService`, `UserAccountStatisticsService`, `CreatorStatisticsService`.
- Audit action mới: `"BusinessReportFinalized"`. `afterState` có `periodStart`, `periodEnd`, `TotalRevenueVnd`, `PaidTransactionCount`, `trigger` (`"read"` | `"publish"`).
- Message 409 khi công bố kỳ chưa hết: `"Kỳ báo cáo chưa kết thúc, chưa công bố được. Báo cáo đang ở dạng tạm tính."`
- Frontend: chỉ dùng biến màu token, chữ tiếng Việt, import alias `@/app/...`, không `../`.
- Không đọc, in hay chép `appsettings.*.json`, `.env`, connection string. Không commit.

## Review Focus

1. Kỳ kết thúc đúng hôm nay (`PeriodEnd = UtcNow.Date`) phải là tạm tính, không phải đã chốt → test ở Task 2 (`GenerateAsync_PeriodEndsToday_IsProvisional`).
2. Báo cáo cũ đã chốt nhưng cột JSON null không được tính bù → test ở Task 2 (`GetByIdAsync_FinalizedLegacyWithoutSnapshot_ReturnsNullRevenue_NoRecompute`).
3. Đọc danh sách có báo cáo tạm tính không được gọi `Update`/`SaveChanges` → kiểm trong test 6 của Task 2.
4. Công bố báo cáo tạm tính không được đổi entity, không lưu, không ghi audit → kiểm trong test 7 của Task 2.
5. Migration không chuyển nhầm báo cáo tháng đã qua thành tạm tính, và seed không bị tính lại → bước kiểm SQL ở Task 1.

---

### Task 1: Cột `FinalizedAt`, migration sửa dữ liệu cũ, seed

**Việc này làm gì (nói dễ hiểu):**
Thêm vào bảng báo cáo một mốc "đã chốt lúc nào". Báo cáo cũ được tạo sau khi kỳ đã hết thì đánh dấu là đã chốt. Báo cáo đã lỡ công bố khi kỳ chưa hết (báo cáo tháng 12/2026 trên prod) được gỡ công bố và trở về tạm tính, nên phụ huynh thấy lại báo cáo tháng 11. Dữ liệu seed cũng ghi luôn mốc chốt để không bị tính lại.

**Cần thêm / còn thiếu:**
- Đã có: bảng `business_reports`, `BusinessReportConfiguration`, seed `33_business_reports.sql` (10 tháng, `CreatedAt` = ngày đầu tháng kế tiếp).
- Cần thêm: cột `"FinalizedAt"` (timestamptz, nullable); SQL dữ liệu trong `Up`; cột `"FinalizedAt"` trong seed.
- Còn thiếu / ngoài phạm vi: logic đọc/chốt (Task 2), giao diện (Task 3).

**Files:**
- Modify: `src/Core/StoryPlatform.Domain/Entities/BusinessReport.cs`
- Create: `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AddBusinessReportFinalizedAt.cs` + `.Designer.cs` (sinh bằng EF)
- Modify: `src/Core/StoryPlatform.Infrastructure/Migrations/ApplicationDbContextModelSnapshot.cs` (EF tự sửa)
- Modify: `Database/Seed/33_business_reports.sql`

**Interfaces:**
- Produces: `public DateTime? FinalizedAt { get; set; }` trên `BusinessReport`, có XML doc: "Thời điểm chốt số liệu (UTC). Null = tạm tính: kỳ chưa kết thúc, số liệu tính trực tiếp khi đọc."

- [ ] **Step 1: Thêm property `FinalizedAt` vào `BusinessReport`.**
- [ ] **Step 2: Sinh migration**

Run: `dotnet ef migrations add AddBusinessReportFinalizedAt --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api`
Expected: tạo 2 file migration; `Up` có `AddColumn<DateTime>("FinalizedAt", "business_reports", type: "timestamp with time zone", nullable: true)`.

- [ ] **Step 3: Thêm SQL dữ liệu vào cuối `Up` (sau `AddColumn`), đúng thứ tự:**

```csharp
migrationBuilder.Sql("UPDATE business_reports SET \"FinalizedAt\" = \"CreatedAt\" WHERE \"CreatedAt\" >= \"PeriodEnd\" + INTERVAL '1 day';");
migrationBuilder.Sql("UPDATE business_reports SET \"Status\" = 'Compiling', \"PublishedAt\" = NULL WHERE \"FinalizedAt\" IS NULL AND \"Status\" = 'Published' AND \"PeriodEnd\" + INTERVAL '1 day' > NOW();");
```

`Down` chỉ giữ `DropColumn` do EF sinh.

- [ ] **Step 4: Seed.** Thêm `"FinalizedAt"` vào danh sách cột của `INSERT` trong `33_business_reports.sql`. Giá trị mỗi dòng bằng đúng biểu thức `"CreatedAt"` của dòng đó.
- [ ] **Step 5: Build**

Run: `dotnet build`
Expected: Build succeeded, 0 error.

- [ ] **Step 6: Xem SQL của migration**

Run: `dotnet ef migrations script AddBadgeDefinitions AddBusinessReportFinalizedAt --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api`
Expected: có `ALTER TABLE business_reports ADD "FinalizedAt" timestamp with time zone;` và hai câu `UPDATE` ở Step 3, theo đúng thứ tự đó.

---

### Task 2: Service tạm tính / chốt / công bố + DTO

**Việc này làm gì (nói dễ hiểu):**
Khi admin mở một báo cáo của kỳ còn chạy, hệ thống tính lại số liệu ngay lúc đó và ghi rõ "tính đến mấy giờ". Báo cáo không lưu số này. Khi kỳ đã hết, lần mở đầu tiên (hoặc lần bấm công bố) sẽ tính lần cuối, lưu lại và đánh dấu đã chốt; từ đó số liệu không đổi. Công bố báo cáo của kỳ chưa hết bị từ chối.

**Cần thêm / còn thiếu:**
- Đã có: `GenerateAsync` (tính và lưu), `PublishAsync`, `GetByIdAsync`, `ListAsync`, `MapToAdminDto`, cache `LatestPublishedCacheKey`, `IAuditLogWriter.LogAsync(int? actorUserId, …)`.
- Cần thêm: 3 trường DTO; hàm tính dùng chung; logic 3 trường hợp khi đọc; chặn công bố kỳ chưa hết; tự chốt khi công bố; audit `BusinessReportFinalized`.
- Còn thiếu / ngoài phạm vi: worker chốt nền (không làm theo spec), giao diện (Task 3).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/BusinessReports/DTOs/BusinessReportDtos.cs` (`AdminBusinessReportDto`)
- Modify: `src/Core/StoryPlatform.Application/Features/BusinessReports/Services/BusinessReportService.cs`
- Modify: `src/Core/StoryPlatform.Api/Controllers/BusinessReportController.cs` (chỉ XML doc của `Generate`, `Publish`, `List`, `GetById`)
- Test: `tests/StoryPlatform.UnitTests/Features/BusinessReports/BusinessReportServiceTests.cs`

**Interfaces:**
- Consumes: `BusinessReport.FinalizedAt` (Task 1).
- Produces (JSON camelCase mà Task 3 dùng): trên `AdminBusinessReportDto`:
  - `public bool IsFinalized { get; set; }`
  - `public DateTime? FinalizedAt { get; set; }`
  - `public DateTime DataAsOf { get; set; }`: đã chốt thì bằng `FinalizedAt`; tạm tính thì bằng `UtcNow` lúc tính.
- Nội bộ `BusinessReportService` (tên gợi ý, private):
  - `sealed record ReportFigures(int StoriesGenerated, int StoriesApproved, int StoriesRejected, int ReadingSessionsCompleted, RevenueStatisticsDto Revenue, UserAccountStatisticsDto Accounts, AdminCreatorStatisticsDto? Creators)`
  - `Task<ReportFigures> ComputeAsync(DateTime from, DateTime lastDay, CancellationToken ct)`: chuyển nguyên phần tính ở dòng 72–90 hiện tại.
  - `static void Apply(BusinessReport report, ReportFigures figures)`: ghi 4 cột số + 3 cột JSON.
  - `static bool PeriodEnded(BusinessReport report, DateTime utcNow)`
  - `Task<AdminBusinessReportDto> ResolveAsync(BusinessReport report, CancellationToken ct)`: 3 trường hợp ở spec mục 4.3. Chốt khi đọc dùng actor `null`, `trigger = "read"`.
  - `Task FinalizeAsync(BusinessReport report, int? actorUserId, string trigger, CancellationToken ct)`: tính, `Apply`, đặt `FinalizedAt`, `Update`, `SaveChangesAsync`, audit. Nếu `report.Status == Published` thì xoá cache `LatestPublishedCacheKey`.

Ghi chú test: các test hiện có dùng kỳ 1–31/1/2026 (đã qua). Với kỳ chưa hết, dùng `DateTime.UtcNow.Date.AddDays(-5)` → `DateTime.UtcNow.Date.AddDays(10)`. Repository là mock Moq: báo cáo đọc qua `FirstOrDefaultAsync` (GetById), `GetPagedAsync` (List), `GetByIdAsync` (Publish).

- [ ] **Step 1: Viết các test fail** (thêm vào `BusinessReportServiceTests`):

1. `GenerateAsync_PeriodEnded_SetsFinalizedAt`: kỳ 1/2026 → `added.FinalizedAt` khác null; `result.IsFinalized == true`; `result.DataAsOf == added.FinalizedAt`.
2. `GenerateAsync_PeriodNotEnded_LeavesFinalizedAtNull_AndReturnsProvisional`: kỳ chưa hết → `added.FinalizedAt == null`; `result.IsFinalized == false`; `result.DataAsOf` cách `UtcNow` dưới 1 phút.
3. `GenerateAsync_PeriodEndsToday_IsProvisional`: `PeriodEnd = UtcNow.Date` → `added.FinalizedAt == null`.
4. `GetByIdAsync_Provisional_ComputesLive_DoesNotPersist`: báo cáo kỳ chưa hết, `FinalizedAt = null`, `RevenueSnapshotJson` chứa `TotalRevenueVnd = 99000`; mock revenue trả `TotalRevenueVnd = 500000` → `result.Revenue!.TotalRevenueVnd == 500000`; `result.IsFinalized == false`; `Update` và `SaveChangesAsync` không được gọi (`Times.Never`).
5. `GetByIdAsync_FinalizedReport_ReturnsStoredSnapshot_IgnoresNewData`: báo cáo kỳ 1/2026, `FinalizedAt` có giá trị, snapshot 99000; mock revenue trả 500000 → kết quả 99000; `_revenueStatistics.GetAsync` không được gọi.
6. `GetByIdAsync_FinalizedLegacyWithoutSnapshot_ReturnsNullRevenue_NoRecompute`: đã chốt, cả 3 cột JSON null → `Revenue`, `Accounts`, `Creators` null; không gọi service thống kê.
7. `GetByIdAsync_UnfinalizedAndPeriodEnded_FinalizesOnce_AndAudits`: kỳ 1/2026, `FinalizedAt = null`, mock trả 500000 → `report.FinalizedAt` khác null; `report.RevenueSnapshotJson` chứa 500000; `SaveChangesAsync` gọi đúng 1 lần; audit `LogAsync(null, "BusinessReportFinalized", nameof(BusinessReport), id, …)` gọi 1 lần.
8. `ListAsync_MixedReports_ProvisionalLive_FinalizedStored`: một báo cáo tạm tính (kỳ chưa hết) và một báo cáo đã chốt (snapshot 99000), mock trả 500000 → báo cáo tạm tính ra 500000, báo cáo đã chốt ra 99000; `Update` không được gọi.
9. `PublishAsync_PeriodNotEnded_ThrowsConflict_NoChanges`: kỳ chưa hết, `Compiling` → `ConflictException` có đúng message trong Global Constraints; `report.Status` vẫn `Compiling`, `PublishedAt` null; `SaveChangesAsync` và `LogAsync` không được gọi.
10. `PublishAsync_PeriodEndedNotFinalized_FinalizesThenPublishes`: kỳ 1/2026, `FinalizedAt = null` → `report.FinalizedAt` khác null; `Status == Published`; audit `LogAsync(10, "BusinessReportFinalized", …)` và `LogAsync(10, "BusinessReportPublished", …)` mỗi cái 1 lần.
11. `GetByIdAsync_FinalizesPublishedLegacyReport_InvalidatesLatestPublishedCache`: kỳ 1/2026, `Published`, `FinalizedAt = null`, dùng cache giả như test `PublishAsync_InvalidatesLatestPublishedCache` hiện có → sau khi đọc, key `BusinessReportService.LatestPublishedCacheKey` đã bị xoá.

- [ ] **Step 2: Chạy test, thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~BusinessReportServiceTests"`
Expected: các test mới FAIL (lỗi biên dịch vì chưa có `FinalizedAt`/`IsFinalized`, hoặc assert sai).

- [ ] **Step 3: Thêm 3 trường vào `AdminBusinessReportDto`** (XML doc tiếng Việt).
- [ ] **Step 4: Sửa `BusinessReportService`** theo Interfaces:
  - `GenerateAsync`: dùng `ComputeAsync` + `Apply`; `FinalizedAt = PeriodEnded ? UtcNow : null`; thêm `finalized` vào `afterState` của audit `BusinessReportGenerated`; trả `ResolveAsync`. Số liệu của báo cáo vừa tạo không bị tính hai lần: dùng luôn `figures` vừa tính để dựng DTO.
  - `GetByIdAsync`, `ListAsync`: trả qua `ResolveAsync`, xử lý tuần tự từng báo cáo (không `Task.WhenAll` trên cùng `IUnitOfWork`).
  - `PublishAsync`: sau các kiểm tra 404/409 hiện có, kỳ chưa hết → `ConflictException` (message ở Global Constraints); chưa chốt → `FinalizeAsync(report, adminUserId, "publish", ct)`; rồi publish như cũ.
- [ ] **Step 5: Sửa XML doc ở controller**: `Generate` (kỳ chưa hết → tạm tính), `Publish` (409 khi kỳ chưa hết; tự chốt), `List`/`GetById` (tạm tính tính trực tiếp, kỳ đã hết thì tự chốt khi đọc).
- [ ] **Step 6: Chạy test báo cáo**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~BusinessReports"`
Expected: PASS hết, gồm cả các test cũ. Có thể **thêm setup mock** cho test cũ (ví dụ `FindAsync` của `Story`/`ReadingSession` trả danh sách rỗng, vì `PublishAsync_Valid_SetsPublishedStatusAndAudits` giờ sẽ tự chốt), nhưng **không đổi assert**. Nếu một assert cũ hỏng thì dừng lại và báo.

- [ ] **Step 7: Chạy toàn bộ unit test + build**

Run: `dotnet build` rồi `dotnet test tests/StoryPlatform.UnitTests`
Expected: Build succeeded; không có test fail mới so với trước khi sửa.

---

### Task 3: Frontend — nhãn 3 trạng thái, chặn công bố, ẩn so sánh khi tạm tính

Repo: `D:\University\Term9\SEP490\AI_Storytelling_Frontend\src` (đường dẫn dưới đây tính từ thư mục này). Task này chạy song song được với Task 1–2 vì khác repo; chỉ dựa vào tên trường ở Interfaces của Task 2.

**Việc này làm gì (nói dễ hiểu):**
Danh sách và chi tiết báo cáo hiện rõ 3 nhãn: Tạm tính, Bản nháp, Đã công bố. Báo cáo tạm tính ghi "số liệu tính đến…", nút Công bố bị tắt, và không hiện % tăng giảm so với kỳ trước, vì so tháng chưa đủ với tháng đủ dễ gây hiểu nhầm. Báo cáo đã chốt ghi "chốt lúc…".

**Cần thêm / còn thiếu:**
- Đã có: `ReportStatusPill`, `AdminReportDetail`, `AdminSavedReports`, `fmt` trong `features/staff/ui`, class `.pill.wait|draft|ok` trong `styles/base.css`.
- Cần thêm: 3 trường kiểu dữ liệu; hàm thuần `reportState`; pill nhận cả báo cáo; dòng thời điểm số liệu; tắt nút Công bố; ẩn so sánh; toast riêng khi tạo báo cáo tạm tính.
- Còn thiếu / ngoài phạm vi: không đổi bộ chọn kỳ, không thêm CSS mới.

**Files:**
- Modify: `app/types/backendContracts.ts` (`AdminBusinessReportDto`, dòng ~3371)
- Modify: `app/features/staff/AdminReportDetail.tsx`
- Modify: `app/features/staff/AdminSavedReportsTab.tsx`
- Modify (chỉ khi cần, kiểu trả của `generateReport`): `app/services/staffService.ts`
- Create: `tests/unit/staff/adminReportState.test.tsx`

**Interfaces:**
- Consumes: JSON `isFinalized: boolean`, `finalizedAt: string | null`, `dataAsOf: string` (Task 2).
- Produces (export từ `AdminReportDetail.tsx`):
  - `export type ReportState = "provisional" | "draft" | "published"`
  - `export function reportState(r: Pick<AdminBusinessReportDto, "status" | "isFinalized">): ReportState`: `status === "Published"` → `"published"`; `!isFinalized` → `"provisional"`; còn lại → `"draft"`.
  - `export function ReportStatusPill({ report }: { report: Pick<AdminBusinessReportDto, "status" | "isFinalized"> })`: provisional → `pill wait` "Tạm tính"; draft → `pill draft` "Bản nháp"; published → `pill ok` "Đã công bố".
  - `export function reportAsOfText(r: Pick<AdminBusinessReportDto, "isFinalized" | "dataAsOf">): string`: tạm tính → `` `số liệu tính đến ${fmt(r.dataAsOf)}` ``; đã chốt → `` `chốt ${fmt(r.dataAsOf)}` ``.

- [ ] **Step 1: Viết test fail** `tests/unit/staff/adminReportState.test.tsx` (dùng `renderToStaticMarkup`, mock `@/app/lib/motion` như `adminOverview.test.tsx` nếu import kéo theo):
  - `reportState({status:"Compiling",isFinalized:false})` → `"provisional"`; `({status:"Compiling",isFinalized:true})` → `"draft"`; `({status:"Published",isFinalized:true})` → `"published"`.
  - `renderToStaticMarkup(<ReportStatusPill report={{status:"Compiling",isFinalized:false}} />)` chứa `pill wait` và `Tạm tính`; với `isFinalized:true` chứa `pill draft` và `Bản nháp`; với `Published` chứa `pill ok` và `Đã công bố`.
  - `reportAsOfText({isFinalized:false,dataAsOf:X})` bắt đầu bằng `"số liệu tính đến "`; với `isFinalized:true` bắt đầu bằng `"chốt "`.
- [ ] **Step 2: Chạy test, thấy fail**

Run: `npx vitest run tests/unit/staff/adminReportState.test.tsx`
Expected: FAIL (`reportState` / `reportAsOfText` chưa có).

- [ ] **Step 3: Thêm 3 trường vào `AdminBusinessReportDto`** trong `backendContracts.ts`.
- [ ] **Step 4: Sửa `AdminReportDetail.tsx`:**
  - Thêm `reportState`, `reportAsOfText`; `ReportStatusPill` đổi sang prop `report` (bỏ bảng `REPORT_STATUS` cũ).
  - Ở đầu khung: dòng `<span className="sub">{reportAsOfText(report)}</span>` cạnh nhãn (giữ dòng "công bố …" khi có `publishedAt`).
  - `const provisional = reportState(report) === "provisional"`. Khi `provisional`: không hiện "so với …", `showChange` của mọi `KpiCard` là `false`, nút Công bố có `disabled` và `title="Kỳ chưa kết thúc, chưa công bố được."` (nút vẫn chỉ hiện khi chưa `Published`).
- [ ] **Step 5: Sửa `AdminSavedReportsTab.tsx`:**
  - Danh sách: `<ReportStatusPill report={item} />`.
  - `generate`: khi thành công, nếu `r.data` có `isFinalized === false` thì toast `"Đã tạo báo cáo tạm tính. Số liệu sẽ tự chốt khi kỳ kết thúc."`, ngược lại giữ `"Đã tổng hợp báo cáo kỳ này."`. `generateReport` hiện có kiểu trả `BusinessReport`; đọc `isFinalized` qua kiểu `AdminBusinessReportDto` (chỉnh kiểu trả của `staffService.generateReport` sang `B.AdminBusinessReportDto` nếu cần; đây là sửa kiểu, không đổi request).
  - `publish`: khi `r.status === 409` hiện toast `warn` với `r.message`; các lỗi khác giữ toast `err`.
- [ ] **Step 6: Chạy test + lint + build**

Run: `npx vitest run tests/unit/staff` rồi `npm run lint` rồi `npm run build`
Expected: test PASS (gồm `adminSavedReportsOverlap.test.ts`, `adminSidebar.test.tsx`); lint không lỗi mới; build thành công.

Nếu Step 5 phải sửa `app/services/staffService.ts` (kiểu trả của `generateReport`), file đó được phép sửa trong Task 3.
