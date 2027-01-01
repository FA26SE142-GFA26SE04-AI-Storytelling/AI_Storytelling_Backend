# Quản lý tài khoản phụ huynh cho Admin — thiết kế

Ngày: 2026-11-29 · Trạng thái: chờ duyệt

## 1. Vì sao

Admin hiện quản lý được tài khoản vận hành và Content Creator, nhưng **không có chỗ nào cho tài khoản phụ huynh**. Admin không xem được gói, chu kỳ hay hạn mức của một gia đình. Ví dụ ngày 2026-11-29: sau khi Gói Đọc được đặt 24 truyện mỗi chu kỳ, một phụ huynh vẫn thấy "không giới hạn", và Admin không có cách nào xem chu kỳ của họ bắt đầu khi nào để giải thích. Admin cũng không khóa được tài khoản phụ huynh vi phạm.

Người dùng (chủ dự án) yêu cầu đúng hai việc: **xem chi tiết gói, chu kỳ** và **khóa / mở khóa tài khoản**. Phương án được chọn: **A — làm theo mẫu Quản lý Creator**.

## 2. Hiện trạng trong code

- **Mẫu Creator** (sao chép cấu trúc):
  - API: `CreatorAccountController` (`api/v1/admin/creators`, `[HasPermission(Permissions.Admin.CreatorAccountManage)]`) có List (status, search, paging), Get, `POST {id}/deactivate` (body `{ reason }`), `POST {id}/reactivate`.
  - Service: `CreatorAccountService`. Khi vô hiệu hóa: `Status = Suspended`, `TokenVersion += 1`, thu hồi refresh token (`RevokeRefreshTokensAsync`), ghi nhật ký `ContentCreatorDeactivated` với before/after và lý do. Mở lại: `Suspended → Active` và ghi nhật ký.
  - DTO: `CreatorAccountDtos.cs`. Frontend: `AdminCreators.tsx` → `CreatorAccountsTab.tsx`, service `adminCreatorService.ts`.
- **Chặn người lớn**: middleware JWT (`ServiceExtensions.cs`) từ chối token người lớn khi `TokenVersion` lệch hoặc `Status == Suspended`. Đăng nhập cũng chặn tài khoản Suspended.
- **Trẻ KHÔNG bị chặn khi phụ huynh bị khóa (lỗ hổng):**
  - Middleware với token trẻ (`ChildTokenType`) chỉ kiểm tra hồ sơ trẻ còn Active và phiên chưa hết hạn, không kiểm tra tài khoản phụ huynh.
  - `ChildAccessCredentialService.EnsureChildCanEnterAsync` là cổng chung cho mọi cách trẻ vào (EasyLogin QR, phiên có giám sát, chuyển truyện cho trẻ). Cổng này không kiểm tra trạng thái phụ huynh.
- **Dữ liệu gói/chu kỳ đã có:** `UserSubscription` (một dòng mỗi chu kỳ: `StartAt`, `EndAt`, `Status` Scheduled/Active/Superseded/Expired, `PaymentId`), `PaymentTransaction` (kèm `NewLibraryStoriesLimit` đã chốt, `Amount`, `Status`, `PaidAt`), `IPlanBenefitService.GetForUserAsync`, `IPlanUsageService.CountNewLibraryStoriesInPeriodAsync`, `ITokenQuotaService` (lượt AI, dùng ở `GET /TokenQuota/admin/users/{userId}`).
- **Quyền:** thêm hằng vào `Permissions.Admin`, mô tả vào `PermissionCatalog`, gán mặc định vào `DefaultRolePermissions` (Administrator). `PermissionCatalogSeeder` tự tạo quyền mới và cấp cho role Administrator đã có khi deploy, nên không cần migration.
- Bảng `ChildSession` có `IsDeleted`; `EndChildSessionsAsync` đang kết thúc phiên theo credential bằng cách đặt `IsDeleted = true`.

## 3. Mục tiêu, không làm, phản mục tiêu

**Mục tiêu**
- Admin tìm và xem danh sách tài khoản phụ huynh (role `User`).
- Admin xem chi tiết một tài khoản: thông tin cơ bản, gói và chu kỳ hiện tại kèm hạn mức truyện mới, chu kỳ đã trả trước, lịch sử chu kỳ, giao dịch gần đây, lượt AI, số hồ sơ trẻ.
- Admin khóa (bắt buộc nhập lý do) và mở khóa tài khoản. Khóa thì **cả phụ huynh lẫn các con** đều không dùng được, mở khóa thì dùng lại bình thường.
- Mọi thao tác khóa và mở khóa đều ghi nhật ký.

**Không làm**
- Xem tên, ảnh hay lịch sử đọc của trẻ (chỉ hiện số hồ sơ; từ 28/12/2026 thêm tuổi và trạng thái từng hồ sơ).
- Sửa thông tin tài khoản, đổi gói, hoàn tiền, cộng lượt (cộng lượt AI đã có ở trang "Lượt tạo truyện").
- Đặt `WeeklyNewLibraryStoriesOverride`.
- Tạm dừng hay kéo dài chu kỳ khi bị khóa.
- Gộp chung với trang Creator hoặc trang vận hành.

**Phản mục tiêu** (tính là hỏng dù chạy được)
- Phụ huynh bị khóa nhưng trẻ vẫn đọc truyện được, qua phiên đang mở hoặc quét QR đăng nhập lại.
- Mở khóa xong mà EasyLogin QR của trẻ không dùng được nữa (không được thu hồi credential khi khóa).
- Admin xem được tên hay lịch sử đọc của trẻ qua API này.
- Moderator hoặc role không có quyền gọi được API (phải 403).
- Khóa một tài khoản không phải phụ huynh (Creator, vận hành) qua API này.

## 4. Phương án

| | Phương án | Kết luận |
|---|---|---|
| **A** | API riêng `api/v1/admin/parents` + menu Admin *Tài khoản phụ huynh*, theo mẫu Creator | **Chọn** (người dùng chọn 2026-11-29) |
| B | Gộp thành trang "Người dùng" chung cho mọi role | Loại: phải làm lại 2 màn hình đang ổn, mỗi role có thao tác khác nhau |
| C | Mở rộng trang "Lượt tạo truyện" (tra theo mã người dùng) | Loại: không có danh sách và tìm kiếm |

## 5. Quy tắc nghiệp vụ

1. **Đối tượng:** chỉ `UserAccount` có `Role == UserRole.User` và `!IsDeleted`. Gọi với id của role khác → 404 `"Không tìm thấy tài khoản phụ huynh"` (dùng `NotFoundException` theo mẫu `RequireCreatorAsync`).
2. **Danh sách:**
   - Lọc theo `status` (`Registered` | `Active` | `Suspended`) và theo `plan` (`Free` | `Reading` | `Creative`, theo chu kỳ Active tại thời điểm gọi).
   - `search` không phân biệt hoa thường, tìm trong username, email, họ tên.
   - Phân trang `pageIndex` (mặc định 1), `pageSize` (mặc định 20, tối đa 100). Sắp xếp `CreatedAt` giảm dần, rồi `Id` giảm dần.
3. **Khóa** (`POST {id}/lock`, body `{ reason }`):
   - `reason` bắt buộc, cắt khoảng trắng, 1–500 ký tự.
   - Chỉ khóa được tài khoản đang `Active`. Đã `Suspended` → 409 `"Tài khoản phụ huynh này đã bị khóa."`. `Registered` → 409 `"Chỉ khóa được tài khoản đang hoạt động."`
   - Trong một transaction: `Status = Suspended`, `TokenVersion += 1`, `UpdatedAt = now`, thu hồi refresh token, **kết thúc mọi `ChildSession` của mọi hồ sơ trẻ thuộc tài khoản** (`IsDeleted = true`, `UpdatedAt = now`).
   - **Không** thu hồi `ChildAccessCredential` (EasyLogin) và không đổi trạng thái hồ sơ trẻ.
   - Nhật ký `ParentAccountLocked`: before `{ status: "Active" }`, after `{ status: "Suspended", reason, endedChildSessions }`.
4. **Mở khóa** (`POST {id}/unlock`):
   - Chỉ khi đang `Suspended`. Ngược lại → 409 `"Tài khoản phụ huynh này không bị khóa."`
   - `Status = Active`, `UpdatedAt = now`. Nhật ký `ParentAccountUnlocked`.
   - Không cấp lại phiên; phụ huynh và trẻ tự đăng nhập lại.
5. **Chặn trẻ khi phụ huynh bị khóa:** trong `EnsureChildCanEnterAsync`, sau khi kiểm tra hồ sơ trẻ, nếu tài khoản chủ (`profile.OwnerUserId`) không tồn tại, đã xóa hoặc `Status != Active` → `ForbiddenException(ChildEntryBlockedMessage)`, đúng thông điệp chung đang dùng cho trẻ, không lộ lý do. Áp dụng cho mọi đường vào đang đi qua cổng này.
6. **Gói khi bị khóa:** chu kỳ vẫn chạy và hết hạn như bình thường, không tạm dừng hay hoàn tiền. Giao dịch đang chờ mà SePay báo đã thanh toán vẫn được áp gói như cũ (tiền đã nhận).
7. **Quyền:** hằng mới `Permissions.Admin.ParentAccountManage = "parent.account.manage"`, nhóm Admin, mô tả `"Quản lý tài khoản phụ huynh"`, gán mặc định cho Administrator, không cấp cho Moderator. Service tự kiểm tra lại bằng `_accessPolicy.EnsureAsync(adminUserId, Permissions.Admin.ParentAccountManage, …)` giống `RequireAdministratorAsync` của Creator.

## 6. Thiết kế Backend (repo `AI_Storytelling_Backend`)

**File mới** (cùng chỗ với bản Creator):
- `src/Core/StoryPlatform.Api/Controllers/ParentAccountController.cs`: `[HasPermission(Permissions.Admin.ParentAccountManage)]`, `[Route("api/v1/admin/parents")]`.
  - `GET` (`status`, `plan`, `search`, `pageIndex`, `pageSize`) → `PagedResult<ParentAccountDto>`.
  - `GET {parentUserId:int}` → `ParentAccountDetailDto`.
  - `POST {parentUserId:int}/lock` (body `LockParentAccountRequestDto`) → `ParentAccountDto`.
  - `POST {parentUserId:int}/unlock` → `ParentAccountDto`.
  - Câu thông báo: `"Lấy danh sách tài khoản phụ huynh thành công."`, `"Lấy thông tin tài khoản phụ huynh thành công."`, `"Đã khóa tài khoản phụ huynh."`, `"Đã mở khóa tài khoản phụ huynh."`
- `src/Core/StoryPlatform.Application/Features/Administration/Interfaces/IParentAccountService.cs`
- `src/Core/StoryPlatform.Application/Features/Administration/Services/ParentAccountService.cs`: dùng `IUnitOfWork`, `IAccessPolicy`, audit log writer, `IPlanBenefitService`, `IPlanUsageService`, `ITokenQuotaService` (cách lấy lượt AI như `GET /TokenQuota/admin/users/{userId}`). Nếu cần thu hồi refresh token theo đúng cách Creator đang làm thì dùng lại code đó (tách helper dùng chung hoặc làm y hệt), không đổi hành vi của Creator.
- `src/Core/StoryPlatform.Application/Features/Administration/DTOs/ParentAccountDtos.cs`:
  - `ParentAccountDto`: `Id`, `Username`, `FullName`, `Email`, `Status`, `CreatedAt`, `LastLoginAt`, `CurrentPlanType` (`"Free"`/`"Reading"`/`"Creative"`), `CurrentPlanName`, `CurrentCycleEndAt` (null nếu Free), `ChildProfileCount`.
  - `ParentAccountDetailDto`: mọi trường của `ParentAccountDto`, thêm:
    - `ActiveChildProfileCount`.
    - `CurrentCycle` (`ParentCycleDto?`).
    - `UpcomingCycles` (Scheduled, theo `StartAt` tăng dần).
    - `CycleHistory` (Superseded/Expired, theo `StartAt` giảm dần, tối đa 12).
    - `LibraryStories` gồm `Limit` (int?), `Used`, `Period` (`"Week"`/`"Cycle"`), `PeriodStart`, `ResetsAt`, lấy từ `IPlanBenefitService` + `IPlanUsageService` như `GET /TokenQuota/me`.
    - `AiCredits` gồm tổng còn lại và tách theo nguồn, như `MyQuotaDto`.
    - `RecentPayments` (10 giao dịch mới nhất: `Id`, `PlanName`, `PlanType`, `Amount`, `Status`, `CreatedAt`, `PaidAt`).
    - `LockReason`, `LockedAt`: lấy từ nhật ký `ParentAccountLocked` mới nhất khi đang Suspended; null nếu không.
  - `ParentCycleDto`: `SubscriptionId`, `PlanName`, `PlanType`, `Status`, `StartAt`, `EndAt`, `PaymentId`, `NewLibraryStoriesLimit` (giá trị đã chốt trên giao dịch; null là không giới hạn).
  - `LockParentAccountRequestDto { Reason }`: `[Required]`, `[StringLength(500)]`, message tiếng Việt theo mẫu `DeactivateCreatorRequestDto`.
- Đăng ký DI cho `IParentAccountService` cùng chỗ với `ICreatorAccountService`.

**File sửa:**
- `Permissions.cs`, `PermissionCatalog.cs`, `DefaultRolePermissions.cs`: thêm quyền theo quy tắc 7.
- `ChildAccessCredentialService.EnsureChildCanEnterAsync`: thêm kiểm tra theo quy tắc 5.
- Snapshot ma trận phân quyền endpoint (`endpoint-authorization.snapshot.json`, kiểm tra bởi `EndpointAuthorizationMatrixTests`): cập nhật cho 4 endpoint mới, theo cách repo đang làm.
- `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md` hoặc tài liệu Admin tương ứng: thêm mục API quản lý tài khoản phụ huynh.

## 7. Thiết kế Frontend (repo `AI_Storytelling_Frontend`, code ở `src/`)

- Menu Admin (`app/features/staff/StaffApp.tsx`, danh sách mục Administrator): thêm `{ id: "parents", label: "Tài khoản phụ huynh", icon: <icon người dùng của lucide đang dùng trong repo>, view: AdminParents }`, đặt ngay sau mục `creators`. Mục chỉ hiện khi có quyền `parent.account.manage`, theo cơ chế `staffAccess` đang dùng.
- `app/services/adminParentService.ts`: `list`, `get`, `lock`, `unlock` theo mẫu `adminCreatorService.ts`.
- Type trong `app/types/backendContracts.ts`, khớp DTO ở mục 6 (camelCase).
- `app/features/staff/AdminParents.tsx`:
  - Bảng danh sách theo mẫu `CreatorAccountsTab.tsx`, gồm các cột: Họ tên / username, Email, Gói hiện tại, Hết chu kỳ, Số hồ sơ trẻ, Trạng thái, Lần đăng nhập cuối. Có ô tìm, bộ lọc trạng thái, bộ lọc gói, phân trang.
  - Bấm một dòng mở hộp thoại chi tiết gồm:
    - Thông tin tài khoản.
    - Khối *Chu kỳ hiện tại*: gói, `dd/MM/yyyy – dd/MM/yyyy`, hạn mức truyện mới đã chốt (`24` / `Không giới hạn`), dòng `Truyện thư viện mới: X/Y trong chu kỳ · làm mới ngày …` như trang phụ huynh, lượt AI.
    - Bảng *Chu kỳ đã trả trước* và *Lịch sử chu kỳ*.
    - Bảng *Giao dịch gần đây*.
    - Số hồ sơ trẻ (`3 hồ sơ, 2 đang hoạt động`).
  - Ngày giờ hiển thị theo giờ Việt Nam bằng hàm định dạng đang có.
  - Nút **Khóa tài khoản** (khi Active) mở hộp thoại nhập lý do (bắt buộc, tối đa 500 ký tự), kèm cảnh báo: `Phụ huynh và các con sẽ bị đăng xuất và không đăng nhập được cho tới khi mở khóa. Chu kỳ gói vẫn tính tiếp.`
  - Nút **Mở khóa** (khi Suspended) có xác nhận. Khi đang khóa thì hiện lý do và thời điểm khóa.
  - Sau thao tác thì tải lại chi tiết và danh sách, hiện thông báo thành công hoặc lỗi theo mẫu `useAction` / `Notice` đang dùng.
- `docs/core-api-coverage.json`: thêm 4 endpoint mới với `CONNECTED_SOURCE` để `coreCompletion.test.ts` pass (chạy `node scripts/audit-core-api.mjs` khi Backend đã có endpoint).

## 8. Test

**Backend** (`tests/StoryPlatform.UnitTests`, file mới `Features/Administration/ParentAccountServiceTests.cs` theo mẫu `CreatorAccountServiceTests.cs`, cùng file test hiện có của `ChildAccessCredentialService` và ma trận phân quyền). Viết test trước.

| Nhóm | Tình huống | Kỳ vọng |
|---|---|---|
| List | Có phụ huynh, Creator, Moderator | Chỉ trả phụ huynh |
| List | `search` theo một phần email (khác hoa thường) / username / họ tên | Đúng tài khoản |
| List | `status=Suspended`; `plan=Reading` (chu kỳ Active là Gói Đọc); `plan=Free` | Lọc đúng |
| List | `pageSize = 500` | Trả tối đa 100 |
| Get | Id của Creator | 404 |
| Get | Phụ huynh có chu kỳ Active (giao dịch chốt 24), 1 Scheduled, 2 Expired, 3 hồ sơ (2 Active), đã mở 5 truyện mới trong chu kỳ | `CurrentCycle.NewLibraryStoriesLimit == 24`, `UpcomingCycles.Count == 1`, `CycleHistory.Count == 2`, `LibraryStories = {24, 5, "Cycle"}`, `ChildProfileCount == 3`, `ActiveChildProfileCount == 2` |
| Get | Chu kỳ từ giao dịch cũ `null` | `CurrentCycle.NewLibraryStoriesLimit == null`, `LibraryStories.Limit == null` |
| Get | DTO không có trường tên trẻ | Kiểm bằng reflection hoặc so danh sách trường |
| Lock | Lý do rỗng / 501 ký tự | 400 |
| Lock | Active | `Suspended`, `TokenVersion` +1, refresh token bị thu hồi, mọi `ChildSession` của các con `IsDeleted`, credential EasyLogin còn nguyên, nhật ký `ParentAccountLocked` có lý do và `endedChildSessions` |
| Lock | Đã Suspended; Registered | 409 đúng message |
| Lock | Người gọi không có quyền | Bị từ chối như mẫu Creator |
| Unlock | Suspended | `Active`, nhật ký `ParentAccountUnlocked` |
| Unlock | Active | 409 |
| Get | Đang Suspended | `LockReason`, `LockedAt` lấy từ nhật ký mới nhất |
| Trẻ | Phụ huynh Suspended, trẻ quét EasyLogin hợp lệ | 403 `ChildEntryBlockedMessage` |
| Trẻ | Phụ huynh Suspended, `StartSupervisedSessionAsync` / `StartStoryHandoverAsync` | 403 |
| Trẻ | Mở khóa xong, quét lại cùng EasyLogin | Đăng nhập được |
| Phân quyền | Ma trận endpoint | 4 endpoint mới cần `parent.account.manage`; Moderator 403 |

Chạy:
```
dotnet test tests/StoryPlatform.UnitTests
dotnet build StoryPlatform.sln
dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~Admin|FullyQualifiedName~ChildAccess|FullyQualifiedName~Authorization"
```
Test cũ không được sửa kỳ vọng; nếu hỏng thì dừng và báo.

**Frontend** (`src/tests/unit/staff/adminParents.test.tsx`, mới):
- Hiện danh sách và áp bộ lọc.
- Chi tiết hiện chu kỳ `24` và `Không giới hạn`.
- Khóa: lý do rỗng thì nút khóa bị vô hiệu; gửi đúng `{ reason }`.
- Mở khóa có xác nhận.
- Mục menu ẩn khi không có quyền.

Chạy `npx vitest run tests`, `npx eslint` cho file sửa/tạo, `npx tsc --noEmit -p . --incremental false`.

## 9. Ràng buộc triển khai

- Không commit, push, branch, worktree; chủ repo tự commit.
- Không đổi hành vi của Creator, vận hành hay các luồng thanh toán.
- Không thêm migration (không đổi schema).
- Không đọc hoặc in `appsettings.*.json`, `.env`, connection string.
- Ràng buộc an toàn trẻ em: không đưa dữ liệu nhận diện trẻ ra API Admin này.

## 10. Phần để người triển khai tự quyết

- Tách helper dùng chung cho việc thu hồi refresh token, hay viết lại như bản Creator.
- Cách truy vấn để lọc theo gói hiện tại (một truy vấn gộp hay hai bước), miễn đúng và có phân trang.
- Icon và bố cục chi tiết của hộp thoại, theo các component đang có.
