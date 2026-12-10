# Nút "Xét lại ngay" hạng Creator đối tác — Thiết kế

Ngày: 2026-12-09
Phạm vi: `AI_Storytelling_Backend` và `AI_Storytelling_Frontend`.
Liên quan: `2026-12-08-partner-criteria-settings-design.md`, `2026-12-09-partner-violation-limit-design.md`.

## 1. Lý do

Hạng đối tác chỉ được xét một lần mỗi tháng, do worker chạy hoặc lần đầu Creator dùng lượt trong tháng. Kết quả lưu ở `creator_tier_evaluations`
(unique theo Creator và tháng, lọc `NOT "IsDeleted"`). Khi Admin đổi ngưỡng giữa tháng, dialog "Cấp đối tác" báo Creator đã đạt đủ tiêu chí
nhưng hạng không đổi cho tới tháng sau. Admin không có cách nào để xét lại. Người dùng chọn thêm nút "Xét lại ngay" (2026-12-09).

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Admin có quyền `CreatorTierManage` bấm "Xét lại ngay" cho một Creator. Hệ thống bỏ kết quả xét của tháng hiện tại và xét lại ngay theo
  ngưỡng đang cấu hình, dùng đúng quy tắc `Decide` như lần xét tự động.
- Kết quả cũ vẫn giữ trong DB (xóa mềm), có audit trước/sau.

**Không làm**
- Không thêm nút "cấp tay" bỏ qua tiêu chí.
- Không đổi `Decide`, cách tính tiêu chí, worker hằng tháng.
- Không xét lại hàng loạt; mỗi lần một Creator.

**Phản mục tiêu**
- Có hai dòng xét chưa xóa cho cùng Creator và tháng.
- Xét lại đồng thời với worker hoặc với lần cấp lượt làm sinh dòng trùng hoặc hạng sai.
- Xét lại mà không để lại dấu vết kết quả cũ.

## 3. Phương án đã chọn

Xóa mềm dòng xét tháng hiện tại rồi chạy lại `EvaluateCreatorsAsync` cho Creator đó, trong cùng một transaction có khóa theo tài khoản
(cùng khóa worker và luồng cấp lượt dùng). Đã loại:
- Sửa thẳng dòng cũ: mất bản ghi kết quả ban đầu.
- Xóa tay trong DB: không có audit, không cho Admin tự làm.

## 4. Quy tắc nghiệp vụ

### 4.1 API
- `POST /api/v1/admin/creators/{creatorUserId}/partner-tier/reevaluate`, trong `CreatorTierController` (đã có
  `[HasPermission(Permissions.Admin.CreatorTierManage)]` ở mức controller). Không có body. Trả `CreatorTierOverviewDto` như `GET` và
  `revoke`. HTTP 200.
- `ICreatorTierService.ReevaluateAsync(int adminUserId, int creatorUserId, CancellationToken cancellationToken = default)`
  trả `Task<CreatorTierOverviewDto>`.

### 4.2 Các bước trong `ReevaluateAsync`
1. `_accessPolicy.EnsureAsync(adminUserId, Permissions.Admin.CreatorTierManage, deniedMessage: "Chỉ quản trị viên đang hoạt động mới xét lại được cấp nhà sáng tạo đối tác.")`.
2. `RequireCreatorAsync(creatorUserId)` (đã có; không phải Creator thì lỗi như hiện tại).
3. Creator không `Active` hoặc đã xóa → `ConflictException("Chỉ xét lại được nhà sáng tạo đang hoạt động.")`.
4. `now = DateTime.UtcNow`, `month = VietnamTime.StartOfMonthUtc(now)`.
5. Mở transaction, `AcquireTransactionLockAsync(creatorUserId)`.
6. Tìm dòng `CreatorTierEvaluation` của Creator và `month` (chưa xóa). Nếu có: lưu lại `TierBefore`, `TierAfter`, `Eligible`, số liệu 4
   tiêu chí để ghi audit; đặt `IsDeleted = true` (và `UpdatedAt = now` nếu entity có), `SaveChangesAsync`.
7. Gọi `EvaluateCreatorsAsync([creatorUserId], now, ownTransaction: false, cancellationToken)` (chạy trong transaction đang mở, giống
   `EnsureEvaluatedAsync`).
8. Ghi audit `CreatorPartnerReevaluated`, entity `UserAccount`, id Creator, actor Admin:
   - `beforeState`: `{ periodMonth, previousEvaluation: { eligible, tierBefore, tierAfter, publishedStories, completionRate, validReads, violationRemovals } | null, tier }` (tier của Creator trước khi xét lại).
   - `afterState`: `{ periodMonth, eligible, tierAfter, tier }` từ dòng mới.
9. Commit. Lỗi thì rollback, `DiscardTrackedChanges`, ném lại.
10. Trả `GetOverviewAsync(creatorUserId)`.

- Thông báo lên/xuống hạng mà `EvaluateCreatorsAsync` đang gửi khi hạng đổi vẫn giữ nguyên (không thêm thông báo mới). Nếu phần gửi thông
  báo chạy sau vòng lặp trong `EvaluateCreatorsAsync` và có thể ghi DB, nó vẫn nằm trong transaction đang mở; Codex kiểm và báo nếu thứ tự
  này gây vấn đề.
- Quy tắc `Decide` giữ nguyên, nên: đủ tiêu chí → Partner; Creator thường không đủ → giữ thường; đối tác không đủ → chỉ xuống hạng khi
  tháng trước cũng trượt.

### 4.3 Frontend (`AI_Storytelling_Frontend/src`)
- `creatorAdminService`: thêm `reevaluatePartnerTier(creatorUserId)` gọi endpoint trên, trả `CreatorTierOverview`.
- `CreatorPartnerTierDialog.tsx`: nút `Xét lại ngay` (icon `RefreshCw`, class `.btn` phụ) đặt cạnh tiêu đề mục "Lịch sử xét cấp" hoặc dưới bảng
  tiến độ. Bấm → `confirmDialog` với nội dung: "Xét lại cấp tháng này theo tiêu chí hiện tại? Kết quả xét trước của tháng này sẽ được thay
  thế." Đồng ý → gọi API, cập nhật `tier` bằng dữ liệu trả về, toast "Đã xét lại cấp nhà sáng tạo." Lỗi → hiện `message` của API.
- Khi đang gọi, nút bị khóa (dùng `busy` đã có).

## 5. File cần sửa

**Backend (Task 1, Codex)**
- `src/Core/StoryPlatform.Application/Features/CreatorTiers/Interfaces/ICreatorTierService.cs`
- `src/Core/StoryPlatform.Application/Features/CreatorTiers/Services/CreatorTierService.cs`
- `src/Core/StoryPlatform.Api/Controllers/CreatorTierController.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/CreatorTiers/CreatorTierServiceTests.cs`

- Snapshot `EndpointAuthorizationMatrixTests` (quyết định 2026-12-09): endpoint mới làm snapshot ma trận phân quyền đổi; cập nhật snapshot để thêm đúng một dòng `CreatorTierController.Reevaluate` với quyền `CreatorTierManage`, không đổi dòng nào khác.

**Frontend (Task 2, Codex)**
- `src/app/services/creatorAdminService.ts`
- `src/app/features/staff/CreatorPartnerTierDialog.tsx`
- Test cho dialog trong `src/tests/unit/staff/` (file đang test `CreatorPartnerTierDialog`, nếu chưa có thì `creatorPartnerTierDialog.test.tsx`).

**Tài liệu (Task 3, Claude)**
- `docs/API_FRONTEND_ACTOR_FLOWS.md` (mục partner-tier), `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md` (đoạn "xét cấp hằng tháng ... không bị xét lại").

## 6. Trường hợp biên
- Tháng hiện tại chưa có dòng xét: xét như lần đầu, audit có `previousEvaluation = null`.
- Creator bị khóa: 409.
- Admin thiếu quyền: lỗi từ `EnsureAsync` như `revoke`.
- Bấm hai lần liên tiếp: lần hai xóa mềm dòng của lần một và xét lại; không có dòng trùng.
- Xét lại đầu tháng mới khi worker chưa chạy: hoạt động như xét lần đầu tháng đó.

## 7. Test cần viết
**Backend (`CreatorTierServiceTests`)**
- `Reevaluate_AfterThresholdChange_PromotesEligibleCreator`: Creator thường có dòng xét tháng này `Eligible = false`; đổi ngưỡng để đủ tiêu
  chí; `ReevaluateAsync` → Creator thành `Partner`, `PartnerSince` có giá trị; dòng cũ `IsDeleted = true`; có đúng một dòng chưa xóa của
  tháng với `Eligible = true`, `TierAfter = Partner`; audit `CreatorPartnerReevaluated` có `previousEvaluation.eligible = false`.
- `Reevaluate_WithoutEvaluationThisMonth_EvaluatesOnce`: không có dòng tháng này → tạo đúng một dòng; audit `previousEvaluation = null`.
- `Reevaluate_StillNotEligible_KeepsStandard`: không đủ tiêu chí → vẫn `Standard`, dòng mới `Eligible = false`.
- `Reevaluate_InactiveCreator_Conflict`: Creator không Active → `ConflictException` với message ở 4.2.
- `Reevaluate_Twice_LeavesOneActiveRow`: gọi hai lần → chỉ một dòng chưa xóa cho tháng.

**Frontend**
- Dialog có nút "Xét lại ngay"; bấm và xác nhận → gọi `reevaluatePartnerTier(id)`, hiển thị cấp mới từ dữ liệu trả về.
- Hủy xác nhận → không gọi API.
- API lỗi → hiện message lỗi.

## 8. Ràng buộc
- An toàn trẻ em không bị ảnh hưởng: chỉ thay đổi hạng Creator.
- Không đọc, in hoặc chép `appsettings.*.json`, `.env`, connection string. Không commit, push. Không chạy migration (không cần migration).
