# Nút "Xét lại ngay" hạng Creator đối tác — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Admin xét lại hạng đối tác của một Creator ngay trong tháng theo ngưỡng hiện tại.

**Architecture:** Thêm endpoint `POST .../partner-tier/reevaluate`. Trong một transaction có khóa theo tài khoản, endpoint xóa mềm dòng xét của tháng rồi gọi lại `EvaluateCreatorsAsync(ownTransaction: false)` và ghi audit. Frontend thêm một nút có bước xác nhận vào `CreatorPartnerTierDialog`.

**Tech Stack:** .NET 10, EF Core, xUnit; Next.js, Vitest.

**Spec:** `docs/superpowers/specs/2026-12-09-partner-tier-reevaluate-design.md`

## Global Constraints
- Quyền `Permissions.Admin.CreatorTierManage`. Message: `"Chỉ quản trị viên đang hoạt động mới xét lại được cấp nhà sáng tạo đối tác."`, `"Chỉ xét lại được nhà sáng tạo đang hoạt động."`
- Audit `CreatorPartnerReevaluated`. Không đổi `Decide`. Không cần migration.
- BE: `dotnet build StoryPlatform.slnx`, `dotnet test tests/StoryPlatform.UnitTests`. FE (trong `src/`): `npx vitest run tests/unit/staff`, `npx tsc --noEmit`.

## Review Focus
1. Chỉ một dòng xét chưa xóa cho mỗi Creator và tháng sau khi xét lại, kể cả khi gọi hai lần. Test ở Task 1.
2. Việc xóa mềm và xét lại nằm trong cùng một transaction có khóa; lỗi giữa chừng thì rollback, dòng cũ không mất. Đọc code ở Task 1.
3. Thông báo lên hạng vẫn được gửi đúng một lần khi hạng đổi. Đọc code ở Task 1.
4. Hủy xác nhận ở dialog thì không gọi API. Test ở Task 2.
5. Thiếu quyền hoặc Creator bị khóa thì dialog hiện message lỗi của API. Test ở Task 2.

---

### Task 1: Backend — endpoint xét lại

**Việc này làm gì (nói dễ hiểu):**
Admin có một API để bảo hệ thống "xét lại hạng đối tác của Creator này ngay bây giờ". Kết quả xét đầu tháng được cất đi (vẫn còn trong DB) và hệ thống xét lại theo tiêu chí đang cấu hình. Creator đủ điều kiện thì lên đối tác ngay. Mọi lần xét lại đều được ghi nhật ký.

**Cần thêm / còn thiếu:**
- Đã có: `EvaluateCreatorsAsync` (chạy được trong transaction của nơi gọi), `RequireCreatorAsync`, `GetOverviewAsync`, `_accessPolicy`, khóa `AcquireTransactionLockAsync`, unique index lọc theo `IsDeleted`, controller `CreatorTierController` cùng endpoint `revoke`.
- Cần thêm: `ReevaluateAsync` trong interface và service; endpoint `POST reevaluate`; audit `CreatorPartnerReevaluated`; 5 test.
- Còn thiếu / ngoài phạm vi: nút trên giao diện (Task 2), tài liệu (Task 3). Không có xét lại hàng loạt.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorTiers/Interfaces/ICreatorTierService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorTiers/Services/CreatorTierService.cs`
- Modify: `src/Core/StoryPlatform.Api/Controllers/CreatorTierController.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/CreatorTiers/CreatorTierServiceTests.cs`

**Interfaces:**
- Produces: `Task<CreatorTierOverviewDto> ReevaluateAsync(int adminUserId, int creatorUserId, CancellationToken cancellationToken = default)`; `POST /api/v1/admin/creators/{creatorUserId}/partner-tier/reevaluate` → 200 `CreatorTierOverviewDto`.

- [ ] **Step 1: Viết 5 test theo spec §7 Backend.**
- [ ] **Step 2: Chạy, thấy fail.** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorTierServiceTests"`
- [ ] **Step 3: Cài `ReevaluateAsync` theo spec §4.2 (các bước 1–10), thêm vào interface và action `[HttpPost("reevaluate")]` theo mẫu `revoke`.**
- [ ] **Step 4: Chạy test mục tiêu cho pass, rồi `dotnet build StoryPlatform.slnx` và `dotnet test tests/StoryPlatform.UnitTests`.**

### Task 2: Frontend — nút "Xét lại ngay"

**Việc này làm gì (nói dễ hiểu):**
Trong dialog "Cấp đối tác" có thêm nút "Xét lại ngay". Admin bấm, xác nhận, và dialog hiện ngay cấp mới cùng dòng lịch sử xét mới.

**Cần thêm / còn thiếu:**
- Đã có: `CreatorPartnerTierDialog` (tải tổng quan, thu hồi có lý do, `busy`, `Notice`), `creatorAdminService.partnerTier`, `confirmDialog`, toast.
- Cần thêm: hàm service `reevaluatePartnerTier`; nút có bước xác nhận; cập nhật dữ liệu sau khi xét lại; test.
- Còn thiếu / ngoài phạm vi: App Mobile.

**Files:**
- Modify: `src/app/services/creatorAdminService.ts`
- Modify: `src/app/features/staff/CreatorPartnerTierDialog.tsx`
- Test: file test của `CreatorPartnerTierDialog` trong `src/tests/unit/staff/` (tạo `creatorPartnerTierDialog.test.tsx` nếu chưa có)

**Interfaces:**
- Consumes: endpoint của Task 1; kiểu `CreatorTierOverview`.

- [ ] **Step 1: Viết test theo spec §7 Frontend.**
- [ ] **Step 2: Chạy, thấy fail.** (trong `src/`) `npx vitest run tests/unit/staff`
- [ ] **Step 3: Thêm service và nút theo spec §4.3.**
- [ ] **Step 4: `npx vitest run tests/unit/staff` và `npx tsc --noEmit` pass.**

### Task 3: Tài liệu (Claude)

**Việc này làm gì (nói dễ hiểu):**
Ghi vào tài liệu API rằng Admin có thể xét lại hạng đối tác ngay, và sửa câu "Creator đã được xét trong tháng không bị xét lại" thành "trừ khi Admin bấm Xét lại".

**Cần thêm / còn thiếu:**
- Đã có: mục partner-tier trong `API_FRONTEND_ACTOR_FLOWS.md`, đoạn cấu hình đối tác trong `PARENT_PLANS_PAYMENT_API_GUIDE.md`.
- Cần thêm: endpoint mới và ngoại lệ xét lại.
- Còn thiếu / ngoài phạm vi: không có.

**Files:**
- Modify: `docs/API_FRONTEND_ACTOR_FLOWS.md`, `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`

- [ ] **Step 1: Cập nhật hai tài liệu theo spec §4.**
