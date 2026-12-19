# Chi trả Creator: hiện Creator chưa có thông tin nhận tiền + nhắc bổ sung khi chốt kỳ — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Admin thấy mọi Creator có số dư chờ chi (kể cả chưa có tài khoản nhận tiền); khi chốt kỳ, Creator chưa có tài khoản nhận thông báo riêng yêu cầu bổ sung.

**Architecture:** Backend bỏ điều kiện "có `CreatorPayoutAccount`" khỏi `ListDueAsync`, trả cờ `HasPayoutAccount`; thêm `NotificationType.CreatorPayoutAccountRequired = 56` lưu trong transaction chốt kỳ; phát real-time cho Admin khi Creator lưu tài khoản. Frontend hiển thị dòng thiếu tài khoản, khoá "Đã chi", chỉ đếm dòng chi được.

**Tech Stack:** .NET (xUnit, Moq), Next.js + Vitest.

**Spec:** `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-17-creator-payout-missing-account-design.md`

## Global Constraints

- Không migration, không đổi route.
- `ListDueAsync` là nguồn duy nhất của quy tắc "chờ chi".
- `dueCreators` / `dueTotalVnd` / `payoutsDue` chỉ tính dòng `HasPayoutAccount == true`.
- Thông báo `CreatorPeriodEarningCredited` giữ nguyên payload và chữ.
- Chữ hiển thị: copy nguyên văn từ spec §5.
- Không commit, push.

## Review Focus

1. Creator có số dư tồn, kỳ này không được cộng, chưa có tài khoản → vẫn nhận đúng một lời nhắc (Task 1, test 2).
2. Chốt kỳ bị 409 / rollback → không có lời nhắc nào (Task 1, test 5).
3. Dòng thiếu tài khoản có `bankName = null` → frontend không vỡ khi hiển thị và không mở được hộp thoại Đã chi (Task 2, test adminCreatorPayouts).
4. Thông báo admin cũ (không có `missingAccountCreators`) vẫn hiện câu như trước (Task 2, test notifications).
5. Creator bị vô hiệu hoá / đã xoá có số dư → không nhận nhắc (Task 1, test 4).

---

### Task 1: Backend — danh sách chi, thông báo nhắc, real-time khi lưu tài khoản

**Việc này làm gì (nói dễ hiểu):**
API Danh sách chi của Admin sẽ trả cả những Creator có tiền nhưng chưa nhập ngân hàng, kèm cờ cho biết chưa chi được. Mỗi lần chốt kỳ, hệ thống gửi cho từng Creator còn thiếu thông tin nhận tiền một thông báo riêng nhắc họ nhập ngay. Khi Creator nhập xong, màn hình Admin được báo để tự tải lại.

**Cần thêm / còn thiếu:**
- Đã có: `ListDueAsync`, `StorePeriodClosedNoticesAsync`, `PublishPayoutsChangedAsync`, `TryPublishAsync`, `RealtimeTopics.CreatorPayouts` / `AdminTodo`, thông báo 53/54.
- Cần thêm: cờ `HasPayoutAccount` + trường ngân hàng nullable trong `CreatorPayoutDueDto`; enum 56; lời nhắc khi chốt kỳ; `missingAccountCreators` / `missingAccountTotalVnd` trong payload Admin; phát real-time trong `UpdatePayoutAccountAsync`.
- Còn thiếu / ngoài phạm vi: nút "Nhắc bổ sung" cho Admin (không làm, phương án B); giao diện (Task 2).

**Files:**
- Modify: `src/Core/StoryPlatform.Domain/Enums/NotificationType.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorPayouts/DTOs/CreatorPayoutDtos.cs` (`CreatorPayoutDueDto`)
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorPayouts/Services/CreatorPayoutService.cs`
- Modify: `Database/ai_storytelling_platform.dbml`
- Test: `tests/StoryPlatform.UnitTests/Features/CreatorPayouts/CreatorPayoutServiceTests.cs`
- Test: `tests/StoryPlatform.IntegrationTests/Api/CreatorPayoutApiTests.cs`

**Interfaces:**
- Produces (JSON `GET /api/v1/admin/creator-payouts/due`, mỗi phần tử): `creatorUserId:int, username, fullName, balanceVnd:long, hasPayoutAccount:bool, bankName:string|null, accountNumber:string|null, accountHolderName:string|null, holdUntil:string|null`. Thứ tự: `hasPayoutAccount` true trước, rồi `balanceVnd` giảm dần, rồi `creatorUserId` tăng dần.
- Produces: `NotificationType.CreatorPayoutAccountRequired = 56`, key frontend `creator_payout_account_required`, payload `{ periodId, periodStart:"yyyy-MM-dd", periodEnd:"yyyy-MM-dd", balanceVnd, minimumPayoutVnd }`.
- Produces: payload `CreatorEarningPeriodClosed` thêm `missingAccountCreators:int`, `missingAccountTotalVnd:long`.
- Produces: real-time sau `UpdatePayoutAccountAsync` tới vai trò `Administrator`: `(CreatorPayouts, "payout_account_updated", EntityId = creator.Id)` và `(AdminTodo, "creator_payout_account_updated", EntityId = creator.Id)`.

- [ ] **Step 1: Sửa 2 test cũ theo spec §8 và viết test mới (fail)**
  - `GetDue_DefaultMinimum_…` → đổi tên thành `GetDue_DefaultMinimum_ListsActiveCreatorsFrom200k_FlagsMissingAccount`; `CreatorB` có mặt, `HasPayoutAccount == false`, `BankName/AccountNumber/AccountHolderName == null`, `HoldUntil == null`, đứng sau mọi dòng có tài khoản.
  - `CloseNow_AdminDueCounts_MatchGetDue`: `dueCreators`/`dueTotalVnd` = dòng `HasPayoutAccount` true; `missingAccountCreators`/`missingAccountTotalVnd` = dòng false (CreatorC 20_000 không tài khoản → tuỳ mức tối thiểu của test; assert theo `GetDueAsync`).
  - Mới:
    1. `CloseNow_CreatorWithoutAccount_GetsAccountRequiredNotice` — đúng 1 `CreatorPayoutAccountRequired` cho A; payload `balanceVnd`, `periodStart`, `periodEnd`, `minimumPayoutVnd` đúng; vẫn có `CreatorPeriodEarningCredited` với `payoutStatus == "MissingPayoutAccount"`.
    2. `CloseNow_CarryOverBalanceWithoutAccount_GetsReminder_NotCredited`.
    3. `CloseNow_BelowMinimumWithoutAccount_StillReminded`.
    4. `CloseNow_NoReminder_ForCreatorWithAccount_ZeroBalance_Suspended_Deleted` — không có `CreatorPayoutAccountRequired` cho các Creator này.
    5. Mở rộng `CloseNow_Conflict_SendsNothing`: không có `CreatorPayoutAccountRequired`.
    6. `UpdatePayoutAccount_PublishesCreatorPayoutsAndAdminTodoToAdmins` — `PublishToRolesAsync(["Administrator"], …)` đúng 2 lần với hai topic/action trên; biến thể publisher ném lỗi → vẫn trả DTO, tài khoản đã lưu.
  - Integration: `GetDue_IncludesCreatorWithoutPayoutAccount_Flagged` — `hasPayoutAccount == false`, `bankName == null`. Không có sẵn cách tạo số dư cho Creator chưa có tài khoản thì dừng và báo.

- [ ] **Step 2: Chạy, thấy fail**
  Run: `dotnet test tests/StoryPlatform.UnitTests --filter FullyQualifiedName~CreatorPayout`
  Expected: các test trên FAIL (thiếu enum / cờ / thông báo).

- [ ] **Step 3: Cài đặt**
  - Enum 55 kèm `<summary>`; dbml thêm `CreatorPayoutAccountRequired`.
  - `ListDueAsync`: dựng từ `creators` (không từ `accounts`), tra tài khoản qua dictionary theo `CreatorUserId`; sắp xếp như Interfaces.
  - `StorePeriodClosedNoticesAsync`: sau khối thông báo credited, truy vấn Creator Active/không xoá/`ContentCreator` có tổng số dư > 0 và không có tài khoản → `CreateStoredAsync(id, CreatorPayoutAccountRequired, payload)`. Trả thêm danh sách id được nhắc để `ClosePeriodAsync` hợp vào `creatorIds` của `PublishPayoutsChangedAsync` (không trùng id). Payload admin: tính `due` một lần, tách theo `HasPayoutAccount`.
  - `UpdatePayoutAccountAsync`: sau khi lưu + audit, nếu `_activityPublisher != null` gọi 2 lần `TryPublishAsync(() => _activityPublisher.PublishToRolesAsync([RoleCodes.Administrator], …))`.

- [ ] **Step 4: Chạy, thấy pass**
  Run: `dotnet build` rồi `dotnet test tests/StoryPlatform.UnitTests --filter FullyQualifiedName~CreatorPayout` và `dotnet test tests/StoryPlatform.IntegrationTests --filter FullyQualifiedName~CreatorPayout`
  Expected: 0 failed. Test nào khác hỏng → dừng và báo.

---

### Task 2: Frontend — tab Chi trả, số đếm việc cần làm, chữ thông báo

**Việc này làm gì (nói dễ hiểu):**
Bảng Danh sách chi của Admin hiện thêm Creator chưa nhập ngân hàng, gắn nhãn "Chưa có thông tin nhận tiền" và khoá nút "Đã chi". Dòng tiêu đề tách số tiền chi được ngay với số tiền đang chờ Creator bổ sung. Số đếm trên menu chỉ tính người chi được. Creator thấy thông báo mới, rõ ràng, yêu cầu nhập thông tin nhận tiền.

**Cần thêm / còn thiếu:**
- Đã có: `AdminCreatorPayouts.tsx` (pill tạm giữ, khoá nút theo `holdUntil`), `adminTodo.ts`, `notifications.ts` (`TEXT`, `detailedText`, nhánh `creator_payout_` trong `staffNotificationAction`).
- Cần thêm: kiểu `hasPayoutAccount` + trường nullable; hiển thị dòng thiếu tài khoản; dòng tiêu đề hai phần; đoạn mô tả; `payoutsDue` lọc; chữ `creator_payout_account_required`; câu thêm cho `creator_earning_period_closed`.
- Còn thiếu / ngoài phạm vi: không đổi điều hướng (nhánh có sẵn đã đúng); không đổi tab Nhận tiền của Creator.

**Files** (gốc `AI_Storytelling_Frontend/src`):
- Modify: `app/types/creatorAdmin.ts`, `app/features/staff/AdminCreatorPayouts.tsx`, `app/features/staff/adminTodo.ts`, `app/lib/notifications.ts`
- Test: `tests/unit/staff/adminCreatorPayouts.test.tsx`, `tests/unit/staff/adminTodo.test.ts`, `tests/unit/guardian/notifications.test.ts`

**Interfaces:**
- Consumes: JSON danh sách chi và payload thông báo như Interfaces của Task 1.

- [ ] **Step 1: Viết test (fail)**
  - `adminCreatorPayouts.test.tsx`: dòng `{ hasPayoutAccount:false, bankName:null, accountNumber:null, accountHolderName:null, holdUntil:null }` → có chữ `Chưa có thông tin nhận tiền`; nút "Đã chi" `disabled` và `title` = `Nhà sáng tạo chưa nhập thông tin nhận tiền; hệ thống đã nhắc họ bổ sung khi chốt kỳ.`; nút "Lịch sử" bật; ba ô hiện `—`. Hai dòng (một có tài khoản 945 đ, một không 7.169 đ) → tiêu đề chứa `1 nhà sáng tạo có thể chi · tổng 945 đ` và `1 chờ bổ sung thông tin nhận tiền (7.169 đ)` (định dạng theo `formatVnd`). Các fixture cũ thêm `hasPayoutAccount: true`.
  - `adminTodo.test.ts`: `payoutsDue` trả 3 dòng, 1 dòng `hasPayoutAccount:false` → `payoutsDue == 2`.
  - `notifications.test.ts`: chữ chi tiết `creator_payout_account_required` đúng câu spec §5.4 với `periodStart "2026-12-12"`, `periodEnd "2026-12-17"`, `balanceVnd 7169`; thiếu `balanceVnd` → `Hãy bổ sung thông tin nhận tiền để được chi trả`; `staffNotificationAction(n('CreatorPayoutAccountRequired'), 'ContentCreator')` → `{ page: 'stats', query: { tab: 'payouts' } }`; `creator_earning_period_closed` có `missingAccountCreators: 1, missingAccountTotalVnd: 7169` → kết thúc bằng ` 1 nhà sáng tạo chưa có thông tin nhận tiền (…).`; không có trường đó → câu như test hiện có.

- [ ] **Step 2: Chạy, thấy fail**
  Run (trong `AI_Storytelling_Frontend/src`): `npx vitest run tests/unit/staff/adminCreatorPayouts.test.tsx tests/unit/staff/adminTodo.test.ts tests/unit/guardian/notifications.test.ts`
  Expected: các test mới FAIL.

- [ ] **Step 3: Cài đặt** theo spec §5.1–5.4 (chữ nguyên văn). Trong luồng tải lại của `useAction`, dòng đang chi trở thành `hasPayoutAccount === false` → đóng hộp thoại (như nhánh `holdUntil`).

- [ ] **Step 4: Chạy, thấy pass**
  Run: `npx vitest run tests/unit/staff tests/unit/guardian/notifications.test.ts`, `npx tsc --noEmit`, `npm run build`
  Expected: tất cả pass, không lỗi type.
