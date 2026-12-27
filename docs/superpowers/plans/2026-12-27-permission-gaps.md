# Vá các chỗ thiếu phân quyền Implementation Plan

> **For agentic workers:** Triển khai từng task theo `SEP490/CLAUDE.md`: Codex code, Claude review và tự chạy test. Claude chỉ code thay khi người dùng cho phép riêng cho plan này. Các bước dùng ô tích (`- [ ]`) để theo dõi. Plan không có bước commit; người dùng tự commit.

**Goal:** Chặn người lớn khác đọc truyện gia đình qua API review, gắn quyền cho 47 API soạn truyện, và ẩn đúng phần giao diện khi thiếu quyền.

**Architecture:** Backend dùng lại `EnsureReviewPermissionAsync` và `[HasPermission]` / `[HasAnyPermission]`, thêm một hàm tự duyệt có kiểm chủ truyện. Frontend dùng lại `useAccess`, `useAccessLookup`, `useAccessReady`.

**Tech Stack:** .NET 10, EF Core, xUnit; Next.js, React, TypeScript, Vitest.

**Spec:** `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-27-permission-gaps-design.md`

## Global Constraints

- Mỗi repo một nhánh mới từ `origin/main`, tên đề xuất `fix/permission-gaps`, tạo khi người dùng đồng ý.
- Thứ tự: Backend 1 → 2; Frontend 3 → 4 → 5 → 6 → 7; cuối cùng 8. Frontend không phụ thuộc Backend. Task 1 deploy riêng được.
- Không thêm mã quyền, migration, seed. Không đổi bản gán mặc định, route, DTO.
- Không nới bước duyệt của người, ngưỡng an toàn hay luật tự duyệt.
- Không sửa kỳ vọng của test cũ, trừ snapshot ở Task 2 và ngoại lệ đã duyệt ghi ở mục 6.1 của spec. Được bổ sung dữ liệu chủ hồ sơ trẻ và mock quyền cho test cũ. Test cũ hỏng vì lý do khác thì dừng và báo.
- Không đọc, in hoặc chép `appsettings.*.json`, `.env`, connection string.
- Đường dẫn Backend tính từ `AI_Storytelling_Backend/`; Frontend tính từ `AI_Storytelling_Frontend/src/`, chạy lệnh tại đó.

## Review Focus

- Quyền tải xong **sau** khi trang mở: không gọi API rồi mới ẩn, không tải danh sách hai lần (Task 4, 5, 6).
- Không tải được quyền (mạng lỗi, backend cũ): mọi phần vẫn hiện như hiện nay (Task 4, 5, 6 giữ ca "có quyền").
- Mở thẳng `?tab=payouts` từ thông báo: có quyền thì vào đúng tab, thiếu quyền thì về "Tổng quan" (Task 4).
- Hồ sơ trẻ đã xóa: chủ cũ nhận 403 ở API review (Task 1).
- Administrator vẫn gọi được `approve` / `reject` sau khi gắn quyền (Task 2, snapshot).

---

### Task 1: Chỉ chủ truyện đọc và kích hoạt tự duyệt được

**Việc này làm gì (nói dễ hiểu):** Hiện bất kỳ phụ huynh nào đã đăng nhập cũng đọc được truyện gia đình của người khác nếu biết số truyện, và kích hoạt được bước tự duyệt của truyện đó. Task này chặn lại: chỉ chủ hồ sơ trẻ mới vào được.

**Cần thêm / còn thiếu:**
- Đã có: `EnsureReviewPermissionAsync` kiểm đúng chủ, các API review khác đang dùng.
- Cần thêm: gọi hàm đó ở ba chỗ đọc; một hàm tự duyệt nhận người gọi.
- Còn thiếu / ngoài phạm vi: chưa kiểm quyền theo role (Task 2).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/StoryReview/Services/StoryReviewService.cs` (khoảng dòng 102, 154, 788, 1232)
- Modify: `src/Core/StoryPlatform.Application/Features/StoryReview/Interfaces/IStoryReviewService.cs`
- Modify: `src/Core/StoryPlatform.Api/Controllers/ReviewController.cs` (`AutoPublishCheck`)
- Test: `tests/StoryPlatform.UnitTests/Features/StoryReview/StoryReviewServiceGapTests.cs`
- Create: `tests/StoryPlatform.IntegrationTests/Api/StoryAuthoringPermissionApiTests.cs`: kiểm chủ truyện và quyền qua HTTP thật; Task 2 thêm test vào cùng file

**Interfaces:**
- Produces: `Task<ApproveResponseDto?> EvaluateAndApplyAutoPublishForUserAsync(int userId, int storyId, CancellationToken cancellationToken = default)` trong `IStoryReviewService`.
- Giữ nguyên: `EvaluateAndApplyAutoPublishAsync(int storyId, ...)` cho `ContentGenerationService` và `StableVersionArtifactHandoffService`.

- [x] **Step 1: Viết unit test**

Trong `StoryReviewServiceGapTests`, thêm `ReviewOp.AutoPublish => service.EvaluateAndApplyAutoPublishForUserAsync(userId, storyId)` vào enum và `Call`, rồi thêm `InlineData`:

| Theory có sẵn | Thêm |
|---|---|
| `CallerDoesNotOwnTheChild_ThrowsForbidden` | `GetPackage`, `GetStory`, `Validate`, `AutoPublish` |
| `ChildProfileDeleted_ThrowsForbidden` | `GetPackage`, `GetStory`, `Validate`, `AutoPublish` |
| `UnknownStory_ThrowsNotFound` | `AutoPublish` |
| `ParentManualEditorStory_ThrowsUseAuthoringApi` | `AutoPublish` |

Thêm test mới `AutoPublish_CreatorAuthor_ReturnsNull`: dùng `CreatorStore()` có sẵn trong file, tác giả gọi hàm mới → `Assert.Null`.

- [x] **Step 2: Viết integration test** trong `StoryAuthoringPermissionApiTests(ApiFactory factory) : IClassFixture<ApiFactory>`

Dữ liệu: phụ huynh A, `ApiSeed.ChildAsync`, `ApiSeed.ParentStoryAsync(..., StoryStatus.ContentReview)`.

1. `Review_reads_are_limited_to_the_story_owner` (theory: `review`, `review/story`, `review/validation`): A → 200; phụ huynh B → 403; một ContentCreator → 403.
2. `Auto_publish_check_ignores_strangers_and_works_for_the_owner`:
   - Đặt `SafetyPolicy` của trẻ: `ParentalGateEnabled = false`, `RequiredApprovalMode = ApprovalMode.AutoPublishOnThreshold`.
   - A gọi `POST review/story/complete` → 200.
   - B gọi `POST review/auto-publish-check` → 403; trạng thái truyện trong DB vẫn `ContentReview` và không có `StoryGenerationJob` loại `GenerateMediaPackage`.
   - A gọi cùng API → 200, `data` khác null. Bước này chứng minh dữ liệu thật sự đủ điều kiện tự duyệt, nên bước của B có ý nghĩa.

- [x] **Step 3: Chạy để thấy fail**

Hàm mới chưa có nên test chưa biên dịch được. Thêm chữ ký vào interface và một bản cài đặt chỉ gọi thẳng `EvaluateAndApplyAutoPublishAsync(storyId, ct)`, rồi chạy:

```powershell
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~StoryReviewServiceGapTests"
dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~StoryAuthoringPermissionApiTests"
```

Kỳ vọng: các ca mới của người khác, hồ sơ đã xóa và truyện không tồn tại fail; B nhận 200 thay vì 403.

- [x] **Step 4: Sửa code**

- `GetReviewPackageAsync`, `GetStoryForReviewAsync`: gọi `EnsureReviewPermissionAsync(story, userId, cancellationToken)` ngay sau `GenerationStoryAccess.EnsureSupported(story)`.
- `ValidateCoreAsync`: gọi ngay sau kiểm tra `IsEditorStory`. Nhánh `story == null` giữ nguyên.
- `EvaluateAndApplyAutoPublishForUserAsync`: tải truyện, không có thì `throw new NotFoundException("Story")`; `EnsureReviewPermissionAsync`; trả kết quả của `EvaluateAndApplyAutoPublishAsync(storyId, cancellationToken)`.
- `ReviewController.AutoPublishCheck`: gọi hàm mới với `CurrentUserId()`.

- [x] **Step 5: Chạy lại**

```powershell
dotnet build StoryPlatform.sln
dotnet test tests/StoryPlatform.UnitTests
dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~StoryAuthoringPermissionApiTests|FullyQualifiedName~StoryReview"
```

Kỳ vọng: build 0 lỗi, mọi test pass, gồm các test tự duyệt cũ trong `StoryReviewListeningTests` và `StoryReviewPhase4FinalValidationTests`.

---

### Task 2: Gắn quyền cho 47 API soạn truyện

**Việc này làm gì (nói dễ hiểu):** Khi quản trị viên thu quyền soạn truyện của phụ huynh hoặc nhà sáng tạo, họ sẽ bị chặn ở mọi bước soạn, không chỉ ở bước tạo truyện mới. Thêm một test để sau này không ai thêm API mới mà quên gắn quyền.

**Cần thêm / còn thiếu:**
- Đã có: hai quyền `parent.story.author`, `creator.studio`; trang quản trị thu và trả quyền.
- Cần thêm: attribute trên 5 controller; test chặn tái diễn; cập nhật snapshot.
- Còn thiếu / ngoài phạm vi: quyền riêng cho mua gói và Safety Policy.

**Files:**
- Modify: `src/Core/StoryPlatform.Api/Controllers/` — `CreatorAssistanceController.cs`, `OutlineController.cs`, `ContentGenerationController.cs`, `StoryAiBudgetController.cs`, `ReviewController.cs`
- Modify: `tests/StoryPlatform.UnitTests/Authorization/AuthorizationMatrix.cs`, `PermissionUsageTests.cs`, `endpoint-authorization.snapshot.json`
- Test: `tests/StoryPlatform.IntegrationTests/Api/StoryAuthoringPermissionApiTests.cs`

**Interfaces:**
- Consumes: Task 1 đã xong, nếu không `CrossOwnerAccessApiTests` sẽ fail ở bốn API.
- Produces: `public static SortedSet<string> AuthorizationMatrix.ActionsWithoutPolicy()`, trả tên dạng `Controller.Action` của action không `[AllowAnonymous]` mà mọi `IAuthorizeData` đều có `Policy` rỗng (kể cả không có attribute nào).

- [x] **Step 1: Viết test chặn tái diễn** trong `PermissionUsageTests`

`Endpoints_without_a_permission_are_listed_with_a_reason`: `Assert.Equal(allowlist.Keys.Order(StringComparer.Ordinal), AuthorizationMatrix.ActionsWithoutPolicy())`. So bằng nhau nên mục thừa cũng fail. `allowlist` là `Dictionary<string, string>` gồm đúng 27 mục:

| Controller | Action | Lý do |
|---|---|---|
| `AuthController` | `ChangePassword`, `GetMyAccess`, `GetMyAuditLog`, `GetProfile`, `ListSessions`, `Logout`, `LogoutAllDevices`, `RemoveAvatar`, `RevokeSession`, `UpdateProfile`, `UploadAvatar` | Tài khoản của chính người gọi |
| `NotificationController` | `DeleteNotification`, `GetUnreadCount`, `ListNotifications`, `ListNotificationsPaged`, `MarkAllAsRead`, `MarkAsRead` | Thông báo của chính người gọi |
| `ContentCategoryController` | `GetContentCategory`, `ListContentCategories` | Danh mục dùng chung |
| `EventsController` | `Detail`, `Leaderboard`, `List` | Dữ liệu sự kiện dùng chung |
| `BusinessReportController` | `GetLatestPublished` | Báo cáo đã công bố |
| `PaymentController` | `CreateTransaction`, `ListActivePlans`, `ListMyTransactions` | Service tự kiểm; chưa có quyền riêng |
| `TokenQuotaController` | `GetChildStatus` | Service kiểm chủ hồ sơ trẻ |

- [x] **Step 2: Viết integration test thu quyền** trong `StoryAuthoringPermissionApiTests`

Seed quyền bằng `PermissionCatalogSeeder` và `PUT /api/v1/admin/roles/{role}/permissions` với `{ permissionCodes }`, như `MyAccessApiTests`. Trả lại danh sách mặc định trong `finally`, vì cả class dùng chung một `ApiFactory`.

1. `Revoking_parent_story_author_blocks_the_owner`: chủ truyện gọi `GET /api/v1/stories/{id}/outline`, `/review/story`, `/generation/progress`, `/ai-budget`. Trước khi thu: không API nào trả 403. Thu `Permissions.Parent.StoryAuthor` của `User`: cả bốn trả 403.
2. `Revoking_creator_studio_blocks_the_author`: tác giả truyện Creator (seed như `StoryAiBudgetApiTests.CreatorStoryAsync`), bốn API trên và `GET /api/v1/creator/stories/{id}/assistance-tasks`. Kỳ vọng như trên, thu `Permissions.Creator.Studio` của `ContentCreator`.
3. `Parent_cannot_open_creator_assistance`: phụ huynh gọi `assistance-tasks` của truyện Creator → 403. Hiện là 404 do service, nên test này chứng minh endpoint đã chặn.

- [x] **Step 3: Chạy để thấy fail**

```powershell
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~PermissionUsageTests"
dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~StoryAuthoringPermissionApiTests"
```

Kỳ vọng: test danh sách báo thừa 46 action (47 route, `GenerateArtifacts` có hai route); ba test thu quyền fail vì không nhận 403.

- [x] **Step 4: Gắn attribute**

- `CreatorAssistanceController`: `[Authorize]` cấp class → `[HasPermission(Permissions.Creator.Studio)]`.
- `OutlineController`, `ContentGenerationController`, `StoryAiBudgetController`: `[Authorize]` cấp class → `[HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]`.
- `ReviewController`: **giữ** `[Authorize]` cấp class; gắn cùng `[HasAnyPermission(...)]` lên 23 action liệt kê ở mục 3 của spec. Không đụng `Approve`, `Reject`, `ConfirmCreatorContent`.

- [x] **Step 5: Cập nhật snapshot và kiểm diff**

```powershell
$env:UPDATE_AUTHZ_SNAPSHOT = '1'; dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~EndpointAuthorizationMatrixTests"; Remove-Item Env:UPDATE_AUTHZ_SNAPSHOT
git diff tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json
```

Kỳ vọng: đúng 47 mục đổi. 10 mục `CreatorAssistanceController` chỉ còn `ContentCreator`; 37 mục còn lại là `ContentCreator`, `User`. Không thêm hoặc bớt khóa; `Approve`, `Reject`, `ConfirmCreatorContent` không đổi. Khác thì dừng, không chấp nhận snapshot.

- [x] **Step 6: Chạy toàn bộ**

```powershell
dotnet build StoryPlatform.sln
dotnet test tests/StoryPlatform.UnitTests
dotnet test tests/StoryPlatform.IntegrationTests
```

Kỳ vọng: tất cả pass. `CrossOwnerAccessApiTests` pass mà không thêm miễn trừ; `ReviewControllerAuthorizationTests`, `CreatorAssistanceContractTests`, `StoryAiBudgetApiTests` không bị sửa.

---

### Task 3: Khu quản trị và kiểm duyệt ẩn đúng nút

**Việc này làm gì (nói dễ hiểu):** Nhân viên không có quyền sẽ không còn thấy nút "Cấp đối tác" và trang "Hồ sơ gỡ truyện", thay vì bấm vào rồi nhận lỗi.

**Cần thêm / còn thiếu:**
- Đã có: `useAccess`, `canOpenPage`, API đã chặn đúng.
- Cần thêm: kiểm `creator.tier.manage`; đổi quyền của trang gỡ truyện sang `moderation.report.review`.
- Còn thiếu / ngoài phạm vi: không đổi quyền phía API.

**Files:**
- Modify: `app/features/staff/creatorMonthEarnings.ts`, `CreatorAccountsTab.tsx`, `staffPageAccess.ts`, `RemovalRequestsWorkspace.tsx`
- Test: `tests/unit/staff/creatorAccountsPayoutHistory.test.tsx`, `staffPageAccess.test.ts`
- Create: `tests/unit/staff/removalRequestsAccess.test.tsx`: nút tắt sang trang hồ sơ gỡ

**Interfaces:**
- Produces: `export const TIER_PERMISSION = "creator.tier.manage"` trong `creatorMonthEarnings.ts`.

- [x] **Step 1: Viết test**

- `creatorAccountsPayoutHistory.test.tsx`: thêm `tierAccess` vào `mocks` và mock `useAccess`, mặc định `"Allowed"` (đặt lại trong `beforeEach`). Test mới: `"Allowed"` thì `buttonOf(tab, active, "Cấp đối tác")` có; `"Hidden"` thì `undefined`.
- `staffPageAccess.test.ts`:
  ```ts
  expect(canOpenPage('Moderator', 'removal-records', new Set(['moderation.report.review']))).toBe(true);
  expect(canOpenPage('Moderator', 'removal-records', new Set(['moderation.queue.process']))).toBe(false);
  ```
- `removalRequestsAccess.test.tsx`: dùng `hookHost`; mock `useModerationSectionQueue` trả một mục `Claimed` của chính người dùng, `ModerationWorkspaceShell` dựng `banner` và `detail`, `PublicStoryRemovalPanel` thành nút gọi `onDecision('Approved')`. Sau khi bấm: có quyền thì thấy "Mở Hồ sơ gỡ truyện"; thiếu `moderation.report.review` thì không thấy nút nhưng vẫn thấy "Đã chấp thuận gỡ truyện khỏi thư viện công khai."

- [x] **Step 2: Chạy để thấy fail**

Run: `npx vitest run tests/unit/staff/creatorAccountsPayoutHistory.test.tsx tests/unit/staff/staffPageAccess.test.ts tests/unit/staff/removalRequestsAccess.test.tsx`
Kỳ vọng: các ca thiếu quyền fail.

- [x] **Step 3: Sửa code**

- `CreatorAccountsTab`: `const canTier = useAccess(TIER_PERMISSION).state !== "Hidden"`; bọc nút và `CreatorPartnerTierDialog`.
- `staffPageAccess.ts`: `Moderator['removal-records']` → `['moderation.report.review']`.
- `RemovalRequestsWorkspace`: `useAccess('moderation.report.review')`; điều kiện hiện nút là `go && canOpenRecords`.

- [x] **Step 4: Chạy lại** lệnh ở Step 2. Kỳ vọng: PASS.

---

### Task 4: Phần nhận tiền theo quyền

**Việc này làm gì (nói dễ hiểu):** Nhà sáng tạo hoặc phụ huynh bị thu quyền xem chi trả sẽ không thấy phần nhận tiền, và trang không gọi API để rồi báo lỗi.

**Cần thêm / còn thiếu:**
- Đã có: tab "Nhận tiền", thẻ số dư của phụ huynh.
- Cần thêm: kiểm `creator.payout.view_own` và `parent.payout.view_own`.
- Còn thiếu / ngoài phạm vi: tab "Thu nhập" dùng `creator.studio`, giữ nguyên.

**Files:**
- Modify: `app/features/staff/CreatorStatistics.tsx`, `app/features/account/ParentBalanceCard.tsx`
- Test: `tests/unit/account/parentBalanceCard.test.tsx`
- Create: `tests/unit/staff/creatorStatisticsAccess.test.tsx`: tab "Nhận tiền" theo quyền

- [x] **Step 1: Viết test**

`creatorStatisticsAccess.test.tsx` dùng `hookHost`, mock `useUrlQuery` và các tab con thành chữ nhận dạng, mock `useAccess` và `useAccessReady`:

| Quyền | URL | Kỳ vọng |
|---|---|---|
| Có | `?tab=payouts` | Tab "Nhận tiền" có, `CreatorPayoutsTab` mount |
| Thiếu | `?tab=payouts` | Không có tab "Nhận tiền", hiện "Tổng quan" và `PeriodPicker` |
| Đang tải (`useAccessReady` = false) | `?tab=payouts` | Chỉ hiện "Đang tải…", không mount tab con nào |
| Đang tải | không có `tab` | Hiện "Tổng quan" ngay, chưa có tab "Nhận tiền" |

`parentBalanceCard.test.tsx`: thêm mock `staffAccess` (`useAccess`, `useAccessReady`), mặc định có quyền và đã sẵn sàng. Ca mới: thiếu quyền → `api.payouts` không được gọi, không hiện gì, kể cả khi có sự kiện `creator_payouts`; đang tải → chưa gọi, sẵn sàng rồi mới gọi đúng một lần.

- [x] **Step 2: Chạy để thấy fail**

Run: `npx vitest run tests/unit/staff/creatorStatisticsAccess.test.tsx tests/unit/account/parentBalanceCard.test.tsx`

- [x] **Step 3: Sửa code**

- `CreatorStatistics`: `canPayouts = ready && useAccess('creator.payout.view_own').state !== 'Hidden'` (gọi hook ở cấp cao nhất, không gọi sau `&&`). Danh sách tab hợp lệ bỏ `payouts` khi `!canPayouts`. Khi `!ready` và URL là `payouts` thì hiện `<p className="sub">Đang tải…</p>` thay nội dung tab.
- `ParentBalanceCard`: `enabled = ready && có quyền 'parent.payout.view_own'`; hai effect không chạy khi `!enabled`; trả `null` khi `!enabled`.

- [x] **Step 4: Chạy lại**, thêm `tests/unit/account/parentBalancePlacement.test.tsx`. Kỳ vọng: PASS.

---

### Task 5: Lượt và gói của nhà sáng tạo theo quyền

**Việc này làm gì (nói dễ hiểu):** Nhà sáng tạo bị thu quyền xem lượt sẽ không thấy số lượt còn lại, nhưng vẫn xem được các gói đang bán và không bị báo lỗi.

**Cần thêm / còn thiếu:**
- Đã có: phía phụ huynh đã làm đúng với `canQuota` và `showQuota`.
- Cần thêm: cách tương tự cho nhà sáng tạo với `quota.creator.view`.
- Còn thiếu / ngoài phạm vi: không thêm quyền mua gói.

**Files:**
- Modify: `app/features/staff/CreatorQuotaChip.tsx`, `app/features/account/PaymentSection.tsx`, `app/features/account/CreatorPlans.tsx`
- Test: `tests/unit/staff/creatorQuotaChip.test.tsx`, `tests/unit/account/paymentSectionCreator.test.tsx`; chỉ bổ sung mock ở `tests/unit/account/paymentSectionLibraryLimit.test.tsx`

**Interfaces:**
- Produces: `CreatorPlans` nhận thêm prop bắt buộc `showQuota: boolean`.

- [x] **Step 1: Viết test** (mock `staffAccess` thêm `useAccessReady`, mặc định `true`)

- `creatorQuotaChip`: thiếu quyền hoặc đang tải → `creatorQuota` không được gọi, chip trả `null`, sự kiện `CREATOR_QUOTA_CHANGED` cũng không gọi.
- `paymentSectionCreator`, thiếu `quota.creator.view`: `creatorQuota` không được gọi; `showToast` không được gọi; không có "Chưa tải được lượt của bạn"; không có khung "Gói đang dùng"; vẫn có "Gói Creator" với nút "Mua gói"; hộp xác nhận không có "Bắt đầu" hay "Dùng ngay".
- `paymentSectionCreator`, đang tải quyền: chưa gọi `creatorQuota` và `plans`; sẵn sàng rồi thì mỗi API gọi đúng một lần.

- [x] **Step 2: Chạy để thấy fail**

Run: `npx vitest run tests/unit/staff/creatorQuotaChip.test.tsx tests/unit/account/paymentSectionCreator.test.tsx`

- [x] **Step 3: Sửa code**

- `CreatorQuotaChip`: effect không chạy khi chưa sẵn sàng hoặc thiếu quyền; trả `null` khi thiếu quyền.
- `PaymentSection`: `canCreatorQuota` từ `quota.creator.view`. Nhánh creator: chưa sẵn sàng thì chưa tải; thiếu quyền thì thay lời gọi `creatorQuota` bằng `null`, `creatorError = false`, không toast. `actionOf` nhánh creator truyền `creatorError || !canCreatorQuota`. Nhánh phụ huynh giữ nguyên.
- `CreatorPlans`: `showQuota` false thì bỏ cả thông báo lỗi và `CreatorBand`.

- [x] **Step 4: Chạy lại** lệnh ở Step 2, thêm `tests/unit/account/paymentSectionLibraryLimit.test.tsx`. Kỳ vọng: PASS.

---

### Task 6: Đánh giá và số liệu trong "Truyện của tôi"

**Việc này làm gì (nói dễ hiểu):** Nhà sáng tạo thiếu quyền xem đánh giá sẽ không thấy nút "Xem đánh giá"; thiếu quyền số liệu cộng đồng thì danh sách truyện vẫn tải bình thường, chỉ không có lượt xem.

**Cần thêm / còn thiếu:**
- Đã có: `loadStats` lỗi thì im lặng.
- Cần thêm: kiểm `creator.rating.view_own` và `creator.community.manage` trước khi gọi.
- Còn thiếu / ngoài phạm vi: các thao tác khác trên truyện.

**Files:**
- Modify: `app/features/staff/CreatorMyStories.tsx` (khoảng dòng 354–408, 437–442, 466–479, 700, 731, 750)
- Test: `tests/unit/staff/myStoriesLoadErrors.test.tsx`
- Create: `tests/unit/staff/creatorMyStoriesAccess.test.tsx`: đánh giá và số liệu theo quyền

- [x] **Step 1: Viết test** `creatorMyStoriesAccess.test.tsx`, dựng như `myStoriesLoadErrors.test.tsx`, một truyện đã xuất bản được mở qua `target`

| Quyền | Kỳ vọng |
|---|---|
| Có cả hai | `listForCreator` và `creatorPublishedStories` được gọi; có nút "Xem đánh giá" |
| Thiếu `creator.rating.view_own` | `listForCreator` không được gọi; không có nút "Xem đánh giá" và dòng điểm |
| Thiếu `creator.community.manage` | `creatorPublishedStories` không được gọi; tên truyện vẫn hiện, không có lỗi |
| Đang tải quyền rồi sẵn sàng | Trước đó `creatorService.list` chưa gọi; sau đó gọi đúng một lần |

`myStoriesLoadErrors.test.tsx`: chỉ thêm `useAccessReady: () => true` vào mock `staffAccess`.

- [x] **Step 2: Chạy để thấy fail**

Run: `npx vitest run tests/unit/staff/creatorMyStoriesAccess.test.tsx tests/unit/staff/myStoriesLoadErrors.test.tsx`

- [x] **Step 3: Sửa code**

- Dùng `useAccessLookup` và `useAccessReady`; tính hai biến boolean `canRate`, `canStats`. Chỉ đưa boolean vào dependency, vì hàm tra quyền đổi tham chiếu mỗi lần cửa sổ được focus.
- `load`: `!canStats` thì không chạy `loadStats`, đặt `statsMap` về `Map` rỗng.
- Effect tải lần đầu và `silentReload`: không chạy khi chưa sẵn sàng. Trong lúc chờ, màn hình giữ trạng thái đang tải.
- `ratingEligible = canRate && sel?.isPublished === true`; hộp `StoryRatingDialog` thêm điều kiện `canRate`.

- [x] **Step 4: Chạy lại** lệnh ở Step 2, thêm `tests/unit/staff/creatorStoryShelves.test.tsx`. Kỳ vọng: PASS.

---

### Task 7: Kiểm toàn bộ Frontend

**Việc này làm gì (nói dễ hiểu):** Chạy hết test, lint và build để chắc các thay đổi quyền không làm hỏng màn hình khác.

**Cần thêm / còn thiếu:**
- Đã có: bộ test và lệnh build của repo.
- Cần thêm: bổ sung mock quyền cho test cũ nếu còn thiếu.
- Còn thiếu / ngoài phạm vi: thử bằng tài khoản thật (Task 8).

**Files:** chỉ test cũ thiếu mock `useAccess` hoặc `useAccessReady`.

- [x] **Step 1:** Chạy lần lượt:

```powershell
npm test
npm run lint
npm run typecheck:strict
npm run build
```

Kỳ vọng: tất cả pass, không thêm lỗi lint. Lỗi có sẵn trên `origin/main` thì ghi lại kèm bằng chứng, không sửa trong plan này.

---

### Task 8: Tài liệu và nghiệm thu (Claude làm)

**Việc này làm gì (nói dễ hiểu):** Sửa tài liệu đang mô tả quyền cũ và thử lại bằng tài khoản mẫu trên máy.

**Cần thêm / còn thiếu:**
- Đã có: tài liệu luồng theo vai trò, spec phân quyền 22/11.
- Cần thêm: mô tả quyền mới của năm controller.
- Còn thiếu / ngoài phạm vi: deploy do người dùng quyết định.

**Files:**
- Modify: `docs/API_FRONTEND_ACTOR_FLOWS.md` (đoạn "Chênh lệch phân quyền hiện tại" ở dòng 384; thêm quyền của năm controller vào đoạn "Phân quyền" ở dòng 262, giữ nguyên câu về `approve` / `reject`)
- Modify: `docs/superpowers/specs/2026-11-22-phan-quyen-permission-design.md` (mục 5.3)

- [x] **Step 1:** Đọc diff của cả hai repo, đối chiếu từng quy tắc trong spec; tự chạy lại các lệnh ở Task 2 Step 6 và Task 7.
- [x] **Step 2:** Sửa hai tài liệu. Mục 5.3 chỉ ghi chú phần đã bị thay và dẫn tới spec 27/12, không xóa nội dung cũ.
- [x] **Step 3:** Chạy hai app trên máy với tài khoản mẫu:
  - Phụ huynh soạn truyện AI từ dàn ý tới duyệt; nhà sáng tạo xác nhận nội dung. Không có 403.
  - Phụ huynh khác mở `GET review/story` của truyện đó → 403.
  - Thu lần lượt các quyền ở Task 3–6, tải lại trang: phần tương ứng biến mất, tab Network không có lời gọi API đó. Trả lại quyền sau khi thử.
  - Kết quả 27/12: máy không có khoá AI nên chưa sinh nội dung thật từ dàn ý tới duyệt. Thay vào đó gọi cả 50 API của năm controller bằng chủ truyện, nhà sáng tạo và kiểm duyệt viên: không có 403 sai.
- [ ] **Step 4:** Trước khi deploy, người dùng mở trang Phân quyền trên prod, xác nhận `User` còn `parent.story.author` và `ContentCreator` còn `creator.studio`.
- [x] **Step 5:** Báo cáo theo mẫu Created / Modified / Deleted / Tests / Notes.
