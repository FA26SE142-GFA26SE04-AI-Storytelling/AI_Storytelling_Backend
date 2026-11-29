# Quản lý tài khoản phụ huynh cho Admin — Implementation Plan

> **For agentic workers:** Thực hiện từng task theo thứ tự, mỗi task theo TDD (test fail → code → test pass). Steps dùng checkbox (`- [ ]`). Không commit — chủ repo tự commit.

**Goal:** Admin tìm, xem gói/chu kỳ và khóa/mở khóa tài khoản phụ huynh; khóa phụ huynh chặn cả các con.

**Architecture:** Sao chép mẫu Quản lý Creator: `ParentAccountController` (`api/v1/admin/parents`) + `ParentAccountService` trong `Features/Administration`, quyền mới `parent.account.manage`. Chặn trẻ ở cổng chung `ChildAccessCredentialService.EnsureChildCanEnterAsync` và đóng các `ChildSession` lúc khóa. Frontend thêm mục menu Admin *Tài khoản phụ huynh*.

**Tech Stack:** .NET 10, EF Core, xUnit + `InMemoryUnitOfWork` / Moq; Next.js/React + TypeScript, Vitest.

**Spec:** `docs/superpowers/specs/2026-11-29-admin-parent-accounts-design.md`

## Global Constraints

- Mã quyền: `Permissions.Admin.ParentAccountManage = "parent.account.manage"`, mô tả `"Quản lý tài khoản phụ huynh"`, chỉ Administrator.
- Route gốc: `api/v1/admin/parents`; endpoint: `GET`, `GET {parentUserId:int}`, `POST {parentUserId:int}/lock`, `POST {parentUserId:int}/unlock`.
- Message (chính xác):
  - `"Không tìm thấy tài khoản phụ huynh"` (404)
  - `"Tài khoản phụ huynh này đã bị khóa."` (409)
  - `"Chỉ khóa được tài khoản đang hoạt động."` (409)
  - `"Tài khoản phụ huynh này không bị khóa."` (409)
  - Thông báo thành công: `"Lấy danh sách tài khoản phụ huynh thành công."`, `"Lấy thông tin tài khoản phụ huynh thành công."`, `"Đã khóa tài khoản phụ huynh."`, `"Đã mở khóa tài khoản phụ huynh."`
- Nhật ký: `ParentAccountLocked`, `ParentAccountUnlocked`, entity type `nameof(UserAccount)`.
- Lý do khóa: bắt buộc, cắt khoảng trắng, 1–500 ký tự.
- `pageSize` mặc định 20, tối đa 100; sắp xếp `CreatedAt` giảm dần, rồi `Id` giảm dần.
- Không đưa tên, ảnh hay lịch sử đọc của trẻ ra API này; không migration; không đổi hành vi Creator/vận hành/thanh toán.
- Không commit/push/branch/worktree; không đọc `appsettings.*.json`, `.env`.

## Review Focus

1. Trẻ đang trong phiên lúc phụ huynh bị khóa → request kế tiếp của trẻ bị từ chối, vì phiên đã bị đóng. *(Task 3: `Lock_EndsEveryChildSessionOfTheFamily_AndNextChildRequestFails`)*
2. Khóa không làm mất mã QR của trẻ: mở khóa xong quét lại vẫn vào được. *(Task 1: `EasyLogin_AfterParentUnlocked_Succeeds`)*
3. Gọi lock/get với id của Creator hoặc Moderator → 404, không đụng tài khoản đó. *(Task 2/3: `Get_NonParentId_Returns404`, `Lock_NonParentId_Returns404_AndLeavesAccountUntouched`)*
4. Phụ huynh có giao dịch chờ đang `Pending` lúc bị khóa → không bị hủy; khóa không đụng tới giao dịch. *(Task 3: `Lock_DoesNotTouchPaymentsOrSubscriptions`)*
5. Lọc `plan=Free` gồm cả gia đình có chu kỳ đã hết hạn hoặc chỉ có chu kỳ Scheduled chưa bắt đầu. *(Task 2: `List_PlanFree_IncludesExpiredAndScheduledOnly`)*

---

### Task 1: Quyền mới và chặn trẻ khi phụ huynh bị khóa

**Việc này làm gì (nói dễ hiểu):**
Tạo quyền "Quản lý tài khoản phụ huynh" cho Admin. Đồng thời sửa cổng mà mọi lần trẻ vào app đều phải đi qua: nếu tài khoản bố mẹ đang bị khóa thì trẻ không vào được, và trẻ chỉ thấy thông báo chung như các trường hợp bị chặn khác.

**Cần thêm / còn thiếu:**
- Đã có: `Permissions`, `PermissionCatalog`, `DefaultRolePermissions`, `PermissionCatalogSeeder` (tự cấp quyền mới cho Administrator); `EnsureChildCanEnterAsync`, `ChildEntryBlockedMessage`.
- Cần thêm: hằng quyền + mô tả + gán mặc định; kiểm tra trạng thái phụ huynh trong cổng của trẻ.
- Còn thiếu / ngoài phạm vi: đóng các phiên đang mở (Task 3).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/AccessControl/Permissions.cs` (nhóm `Admin`, cạnh `CreatorAccountManage`)
- Modify: `src/Core/StoryPlatform.Application/Features/AccessControl/PermissionCatalog.cs` (cạnh dòng `CreatorAccountManage`, nhóm `AdminGroup`)
- Modify: `src/Core/StoryPlatform.Application/Features/AccessControl/DefaultRolePermissions.cs` (danh sách Administrator)
- Modify: `src/Core/StoryPlatform.Application/Features/ChildProfiles/AccessCredentials/Services/ChildAccessCredentialService.cs` (`EnsureChildCanEnterAsync`)
- Test: `tests/StoryPlatform.UnitTests/Features/ChildProfiles/AccessCredentials/ChildAccessCredentialServiceTests.cs`; test catalog/role mặc định hiện có nếu repo có (tìm test đang kiểm `DefaultRolePermissions`).

**Interfaces:**
- Produces: `Permissions.Admin.ParentAccountManage` (const string `"parent.account.manage"`).

- [ ] **Step 1: Viết test fail** trong `ChildAccessCredentialServiceTests.cs`:
  - `EasyLogin_ParentSuspended_IsBlockedWithGenericChildMessage`: phụ huynh `Status = Suspended`, credential hợp lệ → `ForbiddenException` với đúng `ChildEntryBlockedMessage`; bộ đếm quét sai **không** tăng.
  - `StartSupervisedSession_ParentSuspended_IsBlocked`, `StartStoryHandover_ParentSuspended_IsBlocked` → `ForbiddenException`.
  - `EasyLogin_AfterParentUnlocked_Succeeds`: Suspended → chặn; đổi về Active → cùng secret đăng nhập được.
  - `EasyLogin_ParentActive_Unchanged`: hành vi cũ giữ nguyên.
  - Quyền: `DefaultRolePermissions.Map[RoleCodes.Administrator]` chứa `"parent.account.manage"`, Moderator không chứa; `PermissionCatalog.Find("parent.account.manage")` có mô tả `"Quản lý tài khoản phụ huynh"`.
- [ ] **Step 2: Chạy** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ChildAccessCredentialServiceTests|FullyQualifiedName~Permission"` → FAIL.
- [ ] **Step 3: Implement:** thêm quyền vào 3 file. Trong `EnsureChildCanEnterAsync`, ngay sau kiểm tra hồ sơ trẻ: đọc `UserAccount` theo `profile.OwnerUserId`; nếu null, `IsDeleted` hoặc `Status != AccountStatus.Active` → `throw new ForbiddenException(ChildEntryBlockedMessage)`.
- [ ] **Step 4: Chạy lại** → PASS; chạy cả `--filter "FullyQualifiedName~ChildProfiles|FullyQualifiedName~AccessControl"` → PASS.

> **Quyết định khi triển khai (2026-11-29):** `PermissionUsageTests.Every_catalog_permission_is_used` fail ở cuối Task 1. Lý do: quyền mới đã có trong catalog nhưng controller dùng nó nằm ở Task 3. Đây là trạng thái trung gian **được chấp nhận**; không sửa test, không tạm bỏ quyền khỏi catalog. Test này **bắt buộc pass** ở bước kiểm tra cuối Task 3.

---

### Task 2: Danh sách và chi tiết tài khoản phụ huynh

**Việc này làm gì (nói dễ hiểu):**
Cho Admin tìm và xem tài khoản phụ huynh. Trang chi tiết có gói đang dùng, chu kỳ hiện tại kèm hạn mức truyện mới đã chốt, các chu kỳ đã trả trước, lịch sử chu kỳ, giao dịch gần đây, lượt AI và số hồ sơ trẻ. Không có thông tin nhận diện trẻ.

**Cần thêm / còn thiếu:**
- Đã có: `UserSubscription`, `PaymentTransaction.NewLibraryStoriesLimit`, `IPlanBenefitService.GetForUserAsync`, `IPlanUsageService.CountNewLibraryStoriesInPeriodAsync`, `ITokenQuotaService.GetQuotaForUserAsync(int userId, …)`, `AuditLog` (`Action`, `EntityType`, `EntityId`, `AfterState`, `OccurredAt`), `PagedResult<T>`.
- Cần thêm: DTO, interface, service (List/Get), đăng ký DI.
- Còn thiếu / ngoài phạm vi: lock/unlock và controller (Task 3).

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/Administration/DTOs/ParentAccountDtos.cs`
- Create: `src/Core/StoryPlatform.Application/Features/Administration/Interfaces/IParentAccountService.cs`
- Create: `src/Core/StoryPlatform.Application/Features/Administration/Services/ParentAccountService.cs`
- Modify: `src/Core/StoryPlatform.Application/DependencyInjection.cs` (cạnh dòng `AddScoped<ICreatorAccountService, CreatorAccountService>()`)
- Create (test): `tests/StoryPlatform.UnitTests/Features/Administration/ParentAccountServiceTests.cs` theo mẫu `CreatorAccountServiceTests.cs`

**Interfaces:**
- Produces (trong `IParentAccountService`):
  - `Task<PagedResult<ParentAccountDto>> ListAsync(int adminUserId, AccountStatus? status, string? plan, string? search, int pageIndex, int pageSize, CancellationToken cancellationToken = default)` — `plan` ∈ `"Free" | "Reading" | "Creative"` hoặc null; giá trị khác → `BadRequestException`.
  - `Task<ParentAccountDetailDto> GetAsync(int adminUserId, int parentUserId, CancellationToken cancellationToken = default)`
  - (Task 3 thêm `LockAsync`, `UnlockAsync`.)
- DTO đúng tên trường ở spec mục 6: `ParentAccountDto`, `ParentAccountDetailDto` (kèm `ParentLibraryStoriesDto { int? Limit; int Used; string Period; DateTime PeriodStart; DateTime ResetsAt }`), `ParentCycleDto`, `ParentPaymentDto { Id, PlanName, PlanType, Amount, Status, CreatedAt, PaidAt }`, `LockParentAccountRequestDto`. Lượt AI: dùng lại `MyQuotaDto` lấy từ `GetQuotaForUserAsync`, đặt trong trường `AiCredits`.
- Service kiểm quyền bằng `_accessPolicy.EnsureAsync(adminUserId, Permissions.Admin.ParentAccountManage, …)` như `CreatorAccountService.RequireAdministratorAsync`.

- [ ] **Step 1: Viết test fail:**
  - `List_ReturnsOnlyParents`: có 2 phụ huynh, 1 Creator, 1 Moderator → 2 dòng.
  - `List_SearchMatchesEmailUsernameFullName_CaseInsensitive`.
  - `List_FilterByStatusSuspended`, `List_FilterByPlanReading` (chu kỳ Active là Gói Đọc).
  - `List_PlanFree_IncludesExpiredAndScheduledOnly`: gia đình chỉ có chu kỳ Expired, gia đình chỉ có chu kỳ Scheduled → cả hai nằm trong `plan=Free`.
  - `List_PageSizeCappedAt100`; `List_SortedByCreatedAtDescThenIdDesc`.
  - `List_RowHasCurrentPlanAndChildCount`: `CurrentPlanType == "Reading"`, `CurrentCycleEndAt == cycle.EndAt`, `ChildProfileCount == 3`.
  - `Get_NonParentId_Returns404` (`NotFoundException`, message chứa `"Không tìm thấy tài khoản phụ huynh"`).
  - `Get_ReturnsCyclesLibraryAndChildCounts`: chu kỳ Active (giao dịch chốt 24), 1 Scheduled, 2 Expired, 3 hồ sơ (2 Active), 5 truyện mới trong chu kỳ → `CurrentCycle.NewLibraryStoriesLimit == 24`, `UpcomingCycles.Count == 1`, `CycleHistory.Count == 2`, `LibraryStories == (24, 5, "Cycle")`, `ActiveChildProfileCount == 2`.
  - `Get_LegacyCycle_LimitIsNull`.
  - `Get_RecentPaymentsAtMost10_NewestFirst`.
  - `Get_SuspendedShowsLatestLockReason`: 2 nhật ký `ParentAccountLocked` → lấy lý do và `OccurredAt` của bản mới nhất.
  - `Dtos_ContainNoChildIdentityFields`: dùng reflection trên `ParentAccountDto`, `ParentAccountDetailDto`, `ParentCycleDto`; không có property nào tên chứa `Child` ngoài `ChildProfileCount` và `ActiveChildProfileCount`.
  - `List_CallerWithoutPermission_Denied` (theo cách test Creator đang kiểm).
- [ ] **Step 2: Chạy** `--filter "FullyQualifiedName~ParentAccountServiceTests"` → FAIL (chưa biên dịch được).
- [ ] **Step 3: Implement** DTO, interface, service, DI theo spec mục 5–6.
- [ ] **Step 4: Chạy lại** → PASS.

---

### Task 3: Khóa / mở khóa, controller, ma trận phân quyền, tài liệu

**Việc này làm gì (nói dễ hiểu):**
Thêm nút khóa và mở khóa cho Admin. Khóa thì phụ huynh bị đăng xuất, mọi phiên đang mở của các con bị đóng, và cả nhà không vào được cho tới khi mở khóa. Gói và giao dịch giữ nguyên. Mọi thao tác đều ghi nhật ký. Sau đó mở 4 API ra ngoài và cập nhật tài liệu.

**Cần thêm / còn thiếu:**
- Đã có: cách khóa trong `CreatorAccountService.DeactivateAsync` (`TokenVersion += 1`, `RevokeRefreshTokensAsync`, transaction, `IAuditLogWriter.LogAsync`), `ChildSession.IsDeleted`, `EndChildSessionsAsync` làm mẫu, `EndpointAuthorizationMatrixTests` + `endpoint-authorization.snapshot.json` (cập nhật bằng `UPDATE_AUTHZ_SNAPSHOT=1`).
- Cần thêm: `LockAsync`, `UnlockAsync`, `ParentAccountController`, snapshot phân quyền, tài liệu API.
- Còn thiếu / ngoài phạm vi: giao diện (Task 4).

**Files:**
- Modify: `IParentAccountService.cs`, `ParentAccountService.cs`
- Create: `src/Core/StoryPlatform.Api/Controllers/ParentAccountController.cs` (mẫu `CreatorAccountController.cs`)
- Modify: `tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json` (sinh lại bằng `UPDATE_AUTHZ_SNAPSHOT=1`, chỉ được thêm 4 endpoint mới)
- Modify: `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md` — thêm mục "Admin quản lý tài khoản phụ huynh" (4 endpoint, quyền, lỗi, hành vi khóa)
- Test: `ParentAccountServiceTests.cs`, và test controller/authorization theo mẫu `StaffAccountControllerAuthorizationTests.cs` nếu repo kiểm controller như vậy

**Interfaces:**
- Consumes: Task 1 (quyền, cổng trẻ), Task 2 (`ParentAccountDto`, `LockParentAccountRequestDto`).
- Produces:
  - `Task<ParentAccountDto> LockAsync(int adminUserId, int parentUserId, LockParentAccountRequestDto request, CancellationToken cancellationToken = default)`
  - `Task<ParentAccountDto> UnlockAsync(int adminUserId, int parentUserId, CancellationToken cancellationToken = default)`
  - Controller trả `ApiResponse<…>` qua `HandleResult` với đúng message ở Global Constraints.

- [ ] **Step 1: Viết test fail:**
  - `Lock_EmptyOrTooLongReason_BadRequest` (`""`, `"   "`, 501 ký tự).
  - `Lock_Active_SuspendsBumpsTokenVersionRevokesRefreshToken`.
  - `Lock_EndsEveryChildSessionOfTheFamily_AndNextChildRequestFails`: 2 hồ sơ, 3 phiên → cả 3 `IsDeleted`; phiên của gia đình khác giữ nguyên.
  - `Lock_KeepsEasyLoginCredentials`: `ChildAccessCredential.RevokedAt` vẫn null.
  - `Lock_DoesNotTouchPaymentsOrSubscriptions`: giao dịch `Pending` và chu kỳ Active không đổi.
  - `Lock_WritesAuditWithReasonAndEndedSessions`: `Action == "ParentAccountLocked"`, after có `reason` và `endedChildSessions == 3`.
  - `Lock_AlreadySuspended_Conflict`, `Lock_Registered_Conflict` (đúng message).
  - `Lock_NonParentId_Returns404_AndLeavesAccountUntouched`.
  - `Unlock_Suspended_ActivatesAndAudits` (`ParentAccountUnlocked`); `Unlock_Active_Conflict`.
- [ ] **Step 2: Chạy** `--filter "FullyQualifiedName~ParentAccountServiceTests"` → FAIL.
- [ ] **Step 3: Implement** `LockAsync` / `UnlockAsync` (một transaction như Creator; rollback và `DiscardTrackedChanges` khi lỗi) và `ParentAccountController`.
- [ ] **Step 4: Ma trận phân quyền:** chạy `EndpointAuthorizationMatrixTests` → FAIL vì có endpoint mới; sinh lại snapshot (`UPDATE_AUTHZ_SNAPSHOT=1`), xác nhận diff chỉ thêm 4 endpoint `api/v1/admin/parents…` với quyền `parent.account.manage`; chạy lại → PASS.
- [ ] **Step 5: Tài liệu** API.
- [ ] **Step 6: Kiểm tra toàn bộ Backend:**
  - `dotnet test tests/StoryPlatform.UnitTests` → 0 fail.
  - `dotnet build StoryPlatform.sln` → 0 lỗi.
  - `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~Admin|FullyQualifiedName~ChildAccess|FullyQualifiedName~Authorization"` → 0 fail (nếu môi trường chạy được; sandbox có thể chặn Windows Event Log, khi đó báo lại).

---

### Task 4: Frontend — trang *Tài khoản phụ huynh*

**Việc này làm gì (nói dễ hiểu):**
Thêm mục *Tài khoản phụ huynh* vào nhóm menu "Người dùng" của Admin. Admin tìm và lọc tài khoản, bấm vào một dòng để xem gói, chu kỳ và giao dịch, rồi khóa (nhập lý do) hoặc mở khóa. Mục này chỉ hiện với người có quyền `parent.account.manage`.

**Cần thêm / còn thiếu:**
- Đã có: mẫu `AdminCreators.tsx` / `CreatorAccountsTab.tsx` / `adminCreatorService.ts`; `staffPageAccess.ts` (map section → quyền); nhóm menu `"Người dùng"` trong `StaffApp.tsx` (dòng có `items: ["staff", "creators", "permissions", "audit"]`); `useAction`, `Notice`, `Dialog`, `Pager`; `formatVnDate`; `docs/core-api-coverage.json` + `scripts/audit-core-api.mjs`.
- Cần thêm: service, type, component, mục menu, quyền trang, test, 4 dòng manifest.
- Còn thiếu / ngoài phạm vi: Mobile (repo trống).

**Files** (repo `AI_Storytelling_Frontend`, trong `src/`):
- Create: `app/services/adminParentService.ts`
- Modify: `app/types/backendContracts.ts` (type khớp DTO Task 2–3, camelCase)
- Create: `app/features/staff/AdminParents.tsx`
- Modify: `app/features/staff/StaffApp.tsx` (thêm `{ id: "parents", label: "Tài khoản phụ huynh", icon: <icon lucide đang dùng>, view: AdminParents }` cạnh `creators`; thêm `"parents"` vào nhóm `"Người dùng"` ngay sau `"creators"`)
- Modify: `app/features/staff/staffPageAccess.ts` (`parents: [['parent.account.manage']]`)
- Modify: `docs/core-api-coverage.json` (chèn 4 dòng từ `out/core-api-audit.json`, disposition `CONNECTED_SOURCE`; không sửa dòng khác)
- Create: `tests/unit/staff/adminParents.test.tsx`

**Interfaces:**
- Consumes: 4 endpoint của Task 3.
- Produces: `adminParentService.list({ status?, plan?, search?, pageIndex, pageSize })`, `.get(id)`, `.lock(id, reason)`, `.unlock(id)`, trả cùng kiểu `apiRequest` như `adminCreatorService`.

- [ ] **Step 1: Viết test fail** (mock `adminParentService`):
  - `lists parents and applies search, status and plan filters` (gọi `list` với đúng tham số).
  - `detail shows cycle limit 24 and unlimited` (`24` và `Không giới hạn`; dòng `Truyện thư viện mới: 5/24 trong chu kỳ`).
  - `lock requires a reason and sends it` (lý do rỗng → nút khóa disabled; nhập lý do → `lock(id, "Vi phạm")`; có câu cảnh báo `Phụ huynh và các con sẽ bị đăng xuất và không đăng nhập được cho tới khi mở khóa. Chu kỳ gói vẫn tính tiếp.`).
  - `unlock asks for confirmation then calls unlock`.
  - `suspended account shows lock reason and time`.
  - Quyền: `staffPageAccess` ẩn `parents` khi thiếu `parent.account.manage` (theo cách test quyền trang hiện có).
- [ ] **Step 2: Chạy** `npx vitest run tests/unit/staff/adminParents.test.tsx` → FAIL.
- [ ] **Step 3: Implement** service, type, component, menu, quyền trang (spec mục 7).
- [ ] **Step 4: Manifest:** với Backend đã có Task 3 trong cùng thư mục `SEP490`, chạy `node scripts/audit-core-api.mjs`; chèn đúng 4 dòng mới vào `docs/core-api-coverage.json`, đúng thứ tự và định dạng.
- [ ] **Step 5: Kiểm tra:** `npx vitest run tests` → 0 fail; `npx eslint` cho các file đã sửa/tạo → pass; `npx tsc --noEmit -p . --incremental false` → pass.
