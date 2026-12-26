# Bỏ tính năng phụ huynh chia sẻ truyện lên cộng đồng — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Phụ huynh không còn đưa truyện lên thư viện được, truyện đã đưa lên được gỡ, và số dư cũ vẫn chi trả được.

**Architecture:** Làm phần giữ lại (nhận tiền) trước, rồi migration dữ liệu, rồi mới xóa code. Mỗi task để repo ở trạng thái build được. Truyện chia sẻ được gỡ bằng SQL trong migration EF; không xóa bảng, cột hay lịch sử.

**Tech Stack:** .NET / EF Core / PostgreSQL / xUnit; Next.js / TypeScript / Vitest.

**Spec:** `D:/University/Term9/SEP490/AI_Storytelling_Backend/docs/superpowers/specs/2026-12-26-remove-parent-community-sharing-design.md` (đã duyệt 2026-12-26)

Đường dẫn viết gọn: `BE/` = repo `AI_Storytelling_Backend`, `APP/` = `BE/src/Core/StoryPlatform.Application`, `API/` = `BE/src/Core/StoryPlatform.Api`, `FE/` = `AI_Storytelling_Frontend/src`.

## Global Constraints

- Không đổi hành vi của Content Creator. Test creator ngoài danh sách nêu trong task mà hỏng thì dừng và báo, không sửa kỳ vọng.
- Không sửa hay xóa migration đã có. Không xóa cột `ParentMonthlySubmitCredits`.
- Không đổi `Scope`, `AuthorUserId`, `PublishedAt`, `ArchivedAt` của bản chia sẻ.
- Quyền mới: đúng chuỗi `parent.payout.view_own`.
- Lý do đóng yêu cầu: đúng chuỗi `parent_community_removed`.
- Câu trên thẻ số dư: "Tính năng chia sẻ truyện lên cộng đồng đã ngừng. Bạn vẫn nhận được số dư còn lại."
- Không commit, push, tạo PR, chạy lên production. Không đọc hoặc in `appsettings.*.json`, `.env`, connection string.
- Làm trên nhánh mới `chore/remove-parent-community-sharing` từ `origin/main` ở cả hai repo. Checkout Backend chính đang có thay đổi chưa commit ở `PersonalInfoScanner`: không đụng vào.
- Backend PR 399 và Frontend PR 270 đã được merge trước khi làm: cũng bỏ, theo mục 14 của spec.

## Review Focus

1. Phụ huynh có số dư nhỏ hơn mức chi tối thiểu: phải chi được (Task 1).
2. Truyện đã rời thư viện từ trước: migration không ghi đè `UnpublishedAt`, nếu không lượt đọc cũ bị tính sai (Task 2).
3. Tiền mua lượt gửi duyệt về sau khi ngừng bán: giao dịch vẫn được ghi nhận, không lỗi webhook (Task 3).
4. Yêu cầu duyệt lọt qua lúc hai phiên bản backend chạy cùng nhau: moderator không duyệt được (Task 4).
5. Frontend mới chạy với backend cũ và ngược lại: thẻ số dư không hiện khung lỗi, form admin không gửi trường đã bỏ (Task 5, 7).

---

### Task 1: Giữ đường nhận tiền cho phụ huynh

**Việc này làm gì (nói dễ hiểu):** Phụ huynh đã có tiền từ truyện chia sẻ vẫn phải nhập được tài khoản ngân hàng và được admin chuyển khoản. Hiện quyền này nằm chung với quyền chia sẻ sắp bị xóa, nên tách ra trước. Vì phụ huynh không kiếm thêm được nữa, số dư nhỏ cũng được chi.

**Cần thêm / còn thiếu:**
- `Đã có:` API `creator-payouts/me`, `me/account`; danh sách chi và ghi nhận chi đã nhận tài khoản `User`.
- `Cần thêm:` quyền `parent.payout.view_own`; bỏ mức chi tối thiểu cho `User`.
- `Còn thiếu / ngoài phạm vi:` giao diện (Task 5).

**Files:**
- Modify: `APP/Features/AccessControl/{Permissions,PermissionCatalog,DefaultRolePermissions}.cs`
- Modify: `API/Controllers/CreatorPayoutController.cs:28,37`
- Modify: `APP/Features/CreatorPayouts/Services/CreatorPayoutService.cs` (dòng 96, 258, 371, 654)
- Test: `BE/tests/StoryPlatform.UnitTests/Features/CreatorPayouts/CreatorPayoutServiceTests.cs`, `BE/tests/StoryPlatform.UnitTests/Authorization/PermissionAuthorizationTests.cs`, `BE/tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json`

**Interfaces:**
- Produces: `Permissions.Parent.PayoutViewOwn = "parent.payout.view_own"`; `private static long MinimumFor(UserRole role, PlanSettings settings)` trong `CreatorPayoutService` (trả 0 cho `UserRole.User`, còn lại `settings.MinimumPayoutVnd`).

- [ ] **Step 1: Viết test fail** trong `CreatorPayoutServiceTests`, mức tối thiểu đặt 200.000 đ:
  - `Parent_below_minimum_is_due_and_can_be_paid`: phụ huynh số dư 35.000 đ, có tài khoản. `GetDueAsync` có dòng với `AccountRole == "User"`; `MarkPaidAsync` với 35.000 đ thành công; số dư sau là 0.
  - `Creator_below_minimum_is_not_due_and_cannot_be_paid`: creator số dư 35.000 đ không có trong danh sách; `MarkPaidAsync` ném `ConflictException`.
  - `Parent_overview_has_no_minimum`: `GetOverviewAsync(...).MinimumPayoutVnd == 0`; với creator là 200.000.
  - `Period_close_marks_small_parent_balance_as_due`: phụ huynh có tài khoản được cộng 35.000 đ; payload `CreatorPeriodEarningCredited` có `payoutStatus == "Due"` và `minimumPayoutVnd == 0`.
  - `Parent_with_zero_balance_is_not_due`: số dư 0 không có trong danh sách.
- [ ] **Step 2: Viết test quyền** `Default_user_role_can_view_own_payout`: `DefaultRolePermissions.Map[RoleCodes.User]` chứa `"parent.payout.view_own"`.
- [ ] **Step 3: Chạy cho thấy fail.** Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorPayoutServiceTests|FullyQualifiedName~PermissionAuthorizationTests"`. Expected: FAIL, thiếu `PayoutViewOwn` hoặc sai kỳ vọng mức tối thiểu.
- [ ] **Step 4: Thêm quyền.** Catalog dùng `Own(..., ParentGroup, "Xem số dư thu nhập và nhập thông tin nhận tiền của mình")`; thêm vào danh sách mặc định của `RoleCodes.User`. Hai API đổi thành `HasAnyPermission(Permissions.Creator.PayoutViewOwn, Permissions.Parent.PayoutViewOwn)`.
- [ ] **Step 5: Thêm `MinimumFor`** và dùng ở cả bốn chỗ. `ListDueAsync` hiện lọc mức tối thiểu trước khi biết vai trò: đổi thành lấy số dư > 0, tải tài khoản, rồi lọc theo `MinimumFor`. `StorePeriodClosedNoticesAsync` tính `minimum` theo từng người nhận, gồm cả lời nhắc thiếu tài khoản.
- [ ] **Step 6: Cập nhật snapshot quyền.** Run (PowerShell): `$env:UPDATE_AUTHZ_SNAPSHOT='1'; dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~EndpointAuthorizationMatrixTests"; Remove-Item Env:UPDATE_AUTHZ_SNAPSHOT`. Xem `git diff`: vai trò gọi được hai API trên không đổi.
- [ ] **Step 7: Chạy lại lệnh Step 3 và test snapshot (không đặt biến môi trường).** Expected: PASS.

---

### Task 2: Migration gỡ truyện và ngừng bán gói

**Việc này làm gì (nói dễ hiểu):** Khi bản mới lên production, mọi truyện phụ huynh đã chia sẻ tự rời thư viện, yêu cầu đang chờ duyệt được đóng và gói mua lượt gửi duyệt ngừng bán. Lịch sử và tiền không bị xóa.

**Cần thêm / còn thiếu:**
- `Đã có:` cách đóng yêu cầu trong `ParentCommunityAccountCleanup.CloseOpenItemsAsync`; cách test migration trong `SubscriptionPostgresTests`.
- `Cần thêm:` migration `RemoveParentCommunitySharing`, test trên PostgreSQL.
- `Còn thiếu / ngoài phạm vi:` hoàn tiền lượt đã mua, admin làm thủ công (Task 8 có hướng dẫn).

**Files:**
- Create: `BE/src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_RemoveParentCommunitySharing.cs` (và `.Designer.cs` do EF sinh)
- Modify: `BE/Database/Seed/37_subscription_plans.sql` (gói id 12: `IsActive` thành `false`)
- Create: `BE/tests/StoryPlatform.IntegrationTests/Postgres/RemoveParentCommunitySharingPostgresTests.cs`
- Modify: `StartupSeedPostgresTests.cs`, `SubscriptionPostgresTests.cs` chỉ khi chúng khóa danh sách gói đang bán

**Interfaces:**
- Produces: hằng `public const string TakeDownSql` trong lớp migration, để test chạy lại lần hai.

- [ ] **Step 1: Sinh migration rỗng.** Run: `dotnet ef migrations add RemoveParentCommunitySharing --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api`. Expected: `Up` và `Down` rỗng, model snapshot không đổi. Nếu không rỗng thì dừng và báo.
- [ ] **Step 2: Viết test fail** (`[PostgresFact]`, migrate tới `SellParentSubmitCreditsSingly`, thêm dữ liệu, rồi migrate tới `RemoveParentCommunitySharing`):
  - `Takes_down_published_shares`: truyện đang đăng → `IsPublished = false`, `UnpublishedAt` khác null, `ChildVisibleAt` null; `Scope`, `AuthorUserId`, `PublishedAt`, `ArchivedAt` giữ nguyên.
  - `Keeps_earlier_unpublished_time`: truyện đã rời thư viện với `UnpublishedAt` = 2026-12-25T00:00Z vẫn giữ đúng mốc đó.
  - `Closes_open_items`: `Pending` → `Withdrawn` có `WithdrawnAt`; `Claimed` → `Closed` có `DecidedAt`; cả hai có `ClosedReason = "parent_community_removed"` và `RowVersion` tăng 1; phiên bản đang `Pending` về `None`. Yêu cầu `Approved` và `ContentReport` không đổi.
  - `Stops_selling_every_parent_submit_add_on`: gói mặc định và một gói admin đã đổi tên đều `IsActive = false`; gói id 9, 10, 11 vẫn bán.
  - `Leaves_creator_and_family_stories`: truyện của `ContentCreator` đang đăng và truyện `Scope = Parent` có `IsPublished = true` không đổi.
  - `Running_twice_changes_nothing_more`: chạy `TakeDownSql` lần hai, mọi dòng trên giữ nguyên kể cả `RowVersion`.
- [ ] **Step 3: Chạy cho thấy fail.** Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~RemoveParentCommunitySharingPostgresTests"`. Expected: FAIL ở kỳ vọng dữ liệu. Nếu test bị skip vì thiếu PostgreSQL thì dừng và báo.
- [ ] **Step 4: Viết SQL.** Thứ tự bắt buộc: phiên bản trước, yêu cầu sau, vì bước đầu dựa vào trạng thái còn mở.

```sql
UPDATE story_version_moderation_states v SET "ReviewStatus" = 'None', "ReviewSubmittedAt" = NULL
FROM moderation_items m JOIN stories s ON s."Id" = m."StoryId" JOIN user_accounts u ON u."Id" = s."AuthorUserId"
WHERE v."StoryVersionId" = m."StoryVersionId" AND v."ReviewStatus" = 'Pending'
  AND m."ItemType" = 'PublicStoryReview' AND m."Status" IN ('Pending', 'Claimed')
  AND s."Scope" = 'Creator' AND u."Role" = 'User';

UPDATE moderation_items m SET
  "WithdrawnAt" = CASE WHEN m."Status" = 'Pending' THEN NOW() ELSE m."WithdrawnAt" END,
  "DecidedAt" = CASE WHEN m."Status" = 'Claimed' THEN NOW() ELSE m."DecidedAt" END,
  "Status" = CASE WHEN m."Status" = 'Pending' THEN 'Withdrawn' ELSE 'Closed' END,
  "ClosedReason" = 'parent_community_removed', "RowVersion" = m."RowVersion" + 1, "UpdatedAt" = NOW()
FROM stories s JOIN user_accounts u ON u."Id" = s."AuthorUserId"
WHERE s."Id" = m."StoryId" AND m."ItemType" IN ('PublicStoryReview', 'PublicStoryRemoval')
  AND m."Status" IN ('Pending', 'Claimed') AND s."Scope" = 'Creator' AND u."Role" = 'User';

UPDATE stories s SET
  "UnpublishedAt" = CASE WHEN s."IsPublished" THEN NOW() ELSE s."UnpublishedAt" END,
  "IsPublished" = FALSE, "ChildVisibleAt" = NULL, "UpdatedAt" = NOW()
FROM user_accounts u
WHERE u."Id" = s."AuthorUserId" AND s."Scope" = 'Creator' AND u."Role" = 'User'
  AND (s."IsPublished" OR s."ChildVisibleAt" IS NOT NULL);

UPDATE subscription_plans SET "IsActive" = FALSE, "UpdatedAt" = NOW()
WHERE "PlanType" = 'AddOn' AND "Audience" = 'User' AND "SubmitCredits" > 0 AND "IsActive";
```

  `Down()` không chạy SQL, có ghi chú: "Không tự đăng lại truyện đã gỡ."
- [ ] **Step 5: Sửa seed gói id 12 và chạy lại.** Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~RemoveParentCommunitySharingPostgresTests|FullyQualifiedName~StartupSeedPostgresTests|FullyQualifiedName~SubscriptionPostgresTests"`. Expected: PASS. Chỉ đổi kỳ vọng cũ nào khóa việc gói id 12 đang bán.

---

### Task 3: Ngừng bán và cấu hình lượt gửi duyệt của phụ huynh

**Việc này làm gì (nói dễ hiểu):** Admin không tạo hay bật lại được gói bán lượt gửi duyệt cho phụ huynh, và không còn ô cấu hình lượt miễn phí. Người đã trả tiền trước đó vẫn được ghi nhận để admin hoàn tiền.

**Cần thêm / còn thiếu:**
- `Đã có:` kiểm tra loại gói trong `PaymentService`; giao dịch giữ số lượt đã chốt lúc tạo.
- `Cần thêm:` luật từ chối gói; bỏ trường cấu hình.
- `Còn thiếu / ngoài phạm vi:` xóa cột `ParentMonthlySubmitCredits`, làm ở thay đổi sau.

**Files:**
- Modify: `APP/Features/Payments/Services/PaymentService.cs`
- Modify: `APP/Features/PlanBenefits/DTOs/PlanSettingsDtos.cs:16,83`, `APP/Features/PlanBenefits/Services/PlanSettingsService.cs:46,194,243`
- Modify: `BE/src/Core/StoryPlatform.Domain/Entities/PlanSettings.cs` (chỉ thêm ghi chú: cột không còn dùng, giữ để bản cũ chạy lúc triển khai)
- Test: `PaymentServiceTests.cs`, `PlanSettingsServiceTests.cs`, `BE/tests/StoryPlatform.IntegrationTests/Api/SubscriptionPurchaseApiTests.cs`

**Interfaces:**
- Produces: `private static void EnsureParentAddOnHasNoSubmitCredits(PlanType planType, PlanAudience audience, int submitCredits)`, ném `BadRequestException("Gói bổ sung của phụ huynh không còn bán lượt gửi duyệt.")`.

- [ ] **Step 1: Viết test fail** trong `PaymentServiceTests`:
  - `Parent_add_on_with_submit_credits_cannot_be_created`: `SubmitCredits = 1` → `BadRequestException` với đúng câu trên.
  - `Existing_parent_submit_add_on_cannot_be_updated_or_reactivated`: gói cũ có `SubmitCredits = 1`, request không gửi `SubmitCredits`, thử cả `IsActive` true và false → cùng lỗi.
  - `Creator_add_on_with_submit_credits_still_works`: tạo và sửa thành công.
- [ ] **Step 2: Sửa `PurchaseSubmitAddOn_WithQuantity_IncreasesParentQuota`** thành `Late_payment_for_retired_submit_add_on_is_recorded_once`: tạo giao dịch khi gói còn bán, đặt `IsActive = false`, gửi webhook hai lần. Kiểm qua DB: giao dịch `Paid`; đúng một `CreditLot` với `CreditType.Submit`, `Source = AddOn`, `Total = 15`; `/TokenQuota/me` không đổi. Không còn gọi API quota.
- [ ] **Step 3: Chạy cho thấy fail.** Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~PaymentServiceTests|FullyQualifiedName~PlanSettingsServiceTests"`. Expected: hai test đầu FAIL.
- [ ] **Step 4: Thêm hàm kiểm tra**, gọi trên giá trị `submitCredits` cuối cùng ở cả tạo và sửa gói.
- [ ] **Step 5: Xóa** `SharingDisabledReason`, `SharingLockReasonAsync`, `IsParentSubmitAddOn` và cách dùng ở danh sách gói lẫn lúc tạo giao dịch. Giữ `PlanRules.SubmitCreditsValidDays` và phần cộng lượt trong `SubscriptionService`.
- [ ] **Step 6: Bỏ `ParentMonthlySubmitCredits`** khỏi hai DTO, map và validation. Giữ thuộc tính entity và cấu hình EF.
- [ ] **Step 7: Dọn test cũ.** Xóa các test khóa `SharingDisabledReason` và `ParentMonthlySubmitCredits`; đổi các test bán gói gửi duyệt cho phụ huynh theo luật mới.
- [ ] **Step 8: Chạy lại lệnh Step 3 và** `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~SubscriptionPurchaseApiTests"`. Expected: PASS.

---

### Task 4: Xóa tính năng chia sẻ ở Backend

**Việc này làm gì (nói dễ hiểu):** Xóa API chia sẻ và lấy lại các quyền phụ huynh đang mượn của Creator. Nếu một yêu cầu duyệt cũ lọt qua lúc triển khai, moderator cũng không đăng được truyện đó.

**Cần thêm / còn thiếu:**
- `Đã có:` Task 1 giữ đường nhận tiền; Task 3 đã gỡ chỗ `PaymentService` dùng quyền chia sẻ.
- `Cần thêm:` rào chặn duyệt truyện của tác giả không phải Creator; `PayoutAccountCleanup`.
- `Còn thiếu / ngoài phạm vi:` số liệu phụ huynh trong thống kê admin được giữ có chủ ý.

**Files:**
- Delete: `API/Controllers/ParentCommunityStoriesController.cs`, `APP/Features/ParentCommunity/*`
- Create: `APP/Features/CreatorPayouts/Services/PayoutAccountCleanup.cs`
- Modify: `APP/DependencyInjection.cs:80-81`, `APP/Features/Auth/Services/AccountDeletionService.cs`, `APP/Features/Auth/DTOs/AuthDtos.cs`
- Modify: `APP/Common/{CommunityAuthorAccess,PersonalInfoScanner}.cs`, `APP/Features/AccessControl/*`
- Modify: `APP/Features/Moderation/Services/PublicStorySubmissionService.cs`, `APP/Features/Moderation/Interfaces/IPublicStorySubmissionService.cs`, `APP/Features/Moderation/Services/PublicStoryReviewService.Decision.cs`
- Modify: `APP/Features/CreatorAuthoring/Services/CreatorStoryTrashService.cs:262-280`
- Modify: `APP/Features/TokenQuota/Services/{TokenQuotaService,TokenQuotaService.Creator}.cs`, `ITokenQuotaService.cs`, `TokenQuotaDtos.cs`
- Modify: `CreatorAuthoringController`, `CreatorMediaUploadsController`, `CreatorModerationCheckController`, `CreatorPublicationController`, `CreatorStatisticsController`, `CreatorStoryTrashController`, `PublicStorySubmissionController`
- Test: các file nêu trong từng bước

**Interfaces:**
- Consumes: `Permissions.Parent.PayoutViewOwn` (Task 1).
- Produces:
  - `IPayoutAccountCleanup.GetUnpaidBalanceAsync(int userId, CancellationToken ct = default) : Task<long>`
  - `IPayoutAccountCleanup.LockAsync(int userId, CancellationToken ct = default) : Task`
  - `IPayoutAccountCleanup.CleanUpAsync(int userId, bool forfeitBalance, long? expectedForfeitVnd, CancellationToken ct = default) : Task`
  - `PayoutAccountCleanup.BalanceChangedCode = "FORFEIT_BALANCE_CHANGED"`
  - `CommunityAuthorAccess.IsActiveAuthor` giữ chữ ký, chỉ nhận `UserRole.ContentCreator`.

- [ ] **Step 1: Đổi seed test khỏi API sắp xóa.** `ParentCommunitySeed.ShareAsync` và `SubmitOkAsync` ghi thẳng `Story` (`Scope = Creator`), `StoryVersion`, `ModerationItem` vào DB. Giữ helper duyệt, media và token bé; bỏ `Url`, `Body`, `SubmitAsync`.
- [ ] **Step 2: Viết test fail** trong `ParentCommunityAccessApiTests`:
  - `Sharing_api_is_gone`: GET và POST `/api/v1/parent/community-stories`, GET `.../quota` trả 404.
  - Thêm vào danh sách bị cấm (403) của `Parent_cannot_call_closed_creator_endpoints`: đọc và lưu bản nháp, media, `content/check`, `publication`, `findings`, `revisions`, `removal-requests`, rút yêu cầu duyệt, thùng rác, `creator-statistics/reading`, `creator-statistics/revenue`. Lấy method và đường dẫn từ các attribute `HasAnyPermission` hiện có.
  - `Child_token_cannot_open_payout`: token bé gọi `/api/v1/creator-payouts/me` trả 403.
- [ ] **Step 3: Viết test fail** trong `ParentCommunityModerationApiTests`:
  - `Moderator_cannot_approve_a_parent_share`: yêu cầu `Claimed` của tác giả `User` → `approve` trả 409, code `AUTHOR_CANNOT_PUBLISH`; truyện vẫn `IsPublished = false`.
  - Giữ `Creator_name_is_still_shown` và `Old_publish_endpoint_does_not_expose_source`.
- [ ] **Step 4: Viết test cho phần tiền.**
  - `CreatorStatisticsServiceTests.Reads_before_takedown_are_still_paid`: truyện của tác giả `User` có `UnpublishedAt`; một lượt hợp lệ trước mốc được tính, một lượt sau mốc thì không.
  - `ParentCommunityEarningsApiTests`: giữ các ca số dư, đồng ý bỏ tiền, số dư vừa đổi. `delete-preview` không còn `publishedStoryCount`. Đổi `Deletion_unpublishes_shares_...` thành `Deletion_removes_bank_details_and_keeps_ledger`. Đổi `Parent_reads_only_own_statistics` thành kỳ vọng 403.
  - `TokenQuotaServiceParentShareTests`: chỉ giữ ca trả lượt, đổi tên `Held_share_credit_can_still_be_released`; thêm sẵn lượt đang giữ vào kho dữ liệu thay vì gọi hàm giữ lượt.
- [ ] **Step 5: Chạy cho thấy fail.** Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~ParentCommunity"`. Expected: FAIL vì API còn tồn tại và moderator vẫn duyệt được.
- [ ] **Step 6: Thêm rào duyệt** trong `ApproveAsync`, trước khi ghi dữ liệu: tác giả không phải `ContentCreator` → `ConflictException("Tác giả của truyện này không còn được đăng truyện lên thư viện.", "AUTHOR_CANNOT_PUBLISH")`. Đọc vai trò tác giả từ DB, không dựa vào navigation có thể null. Từ chối và yêu cầu sửa vẫn hoạt động.
- [ ] **Step 7: Tạo `PayoutAccountCleanup`** từ phần số dư và tài khoản ngân hàng của `ParentCommunityAccountCleanup`. `LockAsync` lấy khóa `CreatorPayoutService.PeriodCloseLockId`, rồi khóa `userId`, rồi bỏ dữ liệu đã đọc. Audit ghi khi bỏ số dư: action `PayoutBalanceForfeited`, dữ liệu `{ forfeitedVnd }`. `AccountDeletionService` dùng interface mới; bỏ `PublishedStoryCount` khỏi DTO xem trước khi xóa.
- [ ] **Step 8: Xóa luồng chia sẻ:** controller, thư mục `ParentCommunity`, đăng ký DI, `SubmitForParentAsync`, tham số `consent`, `EnsurePersonalInfoHandledAsync`. `SubmitLockedAsync` luôn yêu cầu `ContentCreator`.
- [ ] **Step 9: Thu quyền:** đổi mọi `HasAnyPermission(Creator.Studio, Parent.CommunityPublish)` về `HasPermission(Creator.Studio)`; `CommunityAuthorAccess` chỉ nhận `ContentCreator`; thùng rác luôn kiểm `Creator.Studio`; xóa `CommunityPublish` ở ba file quyền. Giữ `HasAnyPermissionAttribute`.
- [ ] **Step 10: Dọn lượt:** xóa `GetParentSubmitQuotaAsync`, `EnsureParentSubmitGrantedAsync`, `ParentSubmitQuotaDto`, `ParentOutOfSubmitCreditsMessage` và nhánh phụ huynh trong `ChargeSubmissionAsync`. Thay `IsPaidByCreatorAsync` bằng `story.Scope == StoryScope.Creator`. Giữ `ReleaseStoryCreditAsync` và `RefundSubmissionAsync`.
- [ ] **Step 11: Xóa `FindNames`**, `PersonalInfoMatch` và các hàm riêng chỉ nó dùng. Giữ `ContainsContactInfo` và test của nó.
- [ ] **Step 12: Dọn test.** Xóa `ParentCommunityStoriesApiTests` và các ca chỉ kiểm gửi duyệt của phụ huynh. Trong `ParentCommunityStoryPostgresTests`, xóa `Concurrent_creates_make_one_share`, giữ bốn ca khóa tiền và đổi lớp thành `PayoutAccountPostgresTests`; ca hoàn lượt dùng tài khoản creator. Cập nhật kỳ vọng ở `PermissionAuthorizationTests`, `CommunityAuthorAccessTests`, `Wave3StoryTrashTests`, `CreatorStatisticsApiTests`, `CreatorPublicationApiFlowTests`, `CreatorMediaUploadApiTests`, `AccountDeletionServiceTests`: phụ huynh nay bị 403.
- [ ] **Step 13: Cập nhật snapshot quyền** như Task 1 Step 6. Trong diff chỉ được có: vai trò `User` biến mất khỏi API creator ở Step 9, và các API chia sẻ biến mất.
- [ ] **Step 14: Kiểm không còn sót.** Run: `git grep -nE "ParentCommunityStor|CommunityPublish|SubmitForParent|ParentPublishConsent|ParentSubmitQuota|IParentCommunityAccountCleanup|FindNames" -- src`. Expected: không có kết quả.
- [ ] **Step 15: Chạy** `dotnet build` rồi `dotnet test`. Expected: PASS toàn bộ.

---

### Task 5: Thẻ "Số dư thu nhập" ở trang tài khoản

**Việc này làm gì (nói dễ hiểu):** Phụ huynh từng có thu nhập thấy số dư và nhập tài khoản ngân hàng ngay trong "Thông tin cá nhân". Người chưa từng có thu nhập không thấy gì mới.

**Cần thêm / còn thiếu:**
- `Đã có:` `CreatorPayoutsTab audience="parent"`, `PayoutSummary`.
- `Cần thêm:` thẻ mới, chế độ phụ huynh cho `PayoutSummary`, CSS.
- `Còn thiếu / ngoài phạm vi:` xóa màn chia sẻ (Task 6).

**Files:**
- Create: `FE/app/features/account/ParentBalanceCard.tsx`, `FE/app/styles/features/account/parent-balance.css`
- Modify: `FE/app/features/account/AccountWorkspace.tsx`, `FE/app/features/staff/{CreatorPayoutsTab,PayoutSummary}.tsx`, `FE/app/components/shell/parentStyles.ts`
- Test: `FE/tests/unit/account/parentBalanceCard.test.tsx`

**Interfaces:**
- Produces: `export default function ParentBalanceCard()`, không có prop; `PayoutSummary({ data, audience = 'creator' }: { data: CreatorPayoutOverview; audience?: 'creator' | 'parent' })`.

- [ ] **Step 1: Viết test fail**, dùng `createHost` và cách mock ở `shareIncomeTab.test.tsx`:
  - API lỗi, đang tải, hoặc số dư 0 cùng `payouts` và `earnings` rỗng → không hiện chữ nào.
  - Số dư 35.000 → có "Số dư thu nhập", câu ở Global Constraints, "35.000" và nút "Nhập thông tin".
  - Số dư 0 nhưng có một lần chi → vẫn hiện.
  - Backend cũ trả `minimumPayoutVnd: 200000`, số dư 35.000 → không có "mức chi tối thiểu".
  - `creatorStatisticsService.revenue` không được gọi; không có chữ "Chưa chốt (ước tính)".
  - Đổi từ số dư 0 sang 35.000 qua sự kiện `creator_payouts` → thẻ hiện lên.
- [ ] **Step 2: Chạy cho thấy fail.** Run trong `FE/`: `npx vitest run tests/unit/account/parentBalanceCard.test.tsx`. Expected: FAIL, thiếu module.
- [ ] **Step 3: Viết `ParentBalanceCard`:** gọi `creatorSelfService.payouts()`, lắng nghe `subscribeActivity(['creator_payouts'], ...)`, trả `null` khi lỗi hoặc không có dữ liệu tiền; ngược lại vẽ `<section className="acc-card parent-balance">` chứa tiêu đề, câu giải thích và `CreatorPayoutsTab audience="parent"`.
- [ ] **Step 4: Sửa `PayoutSummary`:** với `audience="parent"` không gọi API thu nhập, ẩn dòng ước tính, coi mức tối thiểu là 0. `CreatorPayoutsTab` truyền `audience` xuống.
- [ ] **Step 5: Gắn thẻ** sau `ProfileSection` khi `page === 'profile' && audience === 'parent'`. Khu nhân viên không truyền `page` nên không hiện. Chuyển hai quy tắc `:where(.community-share .st-card)` và khoảng cách `.creator-payouts-tab` sang CSS mới dưới `.parent-balance`; nạp file ở cuối `parentStyles.ts`.
- [ ] **Step 6: Chạy lại Step 2 và** `npx vitest run tests/unit/staff tests/unit/account`. Expected: PASS.

---

### Task 6: Xóa màn chia sẻ ở Frontend

**Việc này làm gì (nói dễ hiểu):** Menu "Chia sẻ cộng đồng" và nút chia sẻ trong "Truyện của tôi" biến mất. Bấm vào thông báo cũ vẫn mở được một trang hợp lý.

**Cần thêm / còn thiếu:**
- `Đã có:` đường dẫn không hợp lệ tự về trang mặc định; thẻ số dư ở Task 5.
- `Cần thêm:` đích mới cho thông báo.
- `Còn thiếu / ngoài phạm vi:` gói và cấu hình (Task 7).

**Files:**
- Delete: `FE/app/features/community-share/*`, `FE/app/services/parentCommunityService.ts`, `FE/app/types/parentCommunity.ts`, `FE/app/styles/features/community-share/community-share.css`, và test: `FE/tests/unit/features/community-share/*`, `FE/tests/unit/created/shareButton.test.tsx`, `FE/tests/unit/services/parentCommunityService.test.ts`
- Modify: `FE/app/components/shell/{nav.ts,ParentShell.tsx,parentStyles.ts}`, `FE/app/lib/{notifications,workspaceLocation}.ts`, `FE/app/features/created/CreatedStories.tsx`, `FE/app/features/children/ProfileTab.tsx`, `FE/app/features/account/DeleteAccountSection.tsx`, `FE/app/types/auth.ts`
- Modify: `FE/app/features/staff/{CreatorContentCheck,CreatorFindingsPanel,CreatorIncomeTab}.tsx`
- Test: `FE/tests/unit/lib/parentCommunityNotifications.test.ts`, `FE/tests/unit/account/deleteAccountSection.test.tsx`

**Interfaces:**
- Consumes: `ParentBalanceCard` (Task 5) là nơi thông báo tiền dẫn tới.

- [ ] **Step 1: Sửa test thông báo cho fail:** bốn loại thu nhập và chi trả → `notificationTarget` là `'account'`, `notificationQuery` là `null`. `content_moderation_result` với `PublicStoryReview`, `PublicStoryRemoval`, `ContentReport` và bốn loại `creator_content_*`, `content_revision_*` → `'created'`. Thêm: `WORKSPACES` không có `community-share`.
- [ ] **Step 2: Chạy cho thấy fail.** Run: `npx vitest run tests/unit/lib/parentCommunityNotifications.test.ts`. Expected: FAIL.
- [ ] **Step 3: Sửa `notifications.ts`,** bỏ `SHARE_ITEM_TYPES` và nhánh `tab: "income"`. Phần thông báo khu nhân viên giữ nguyên. Thông báo cũ của bản chia sẻ không được truyền id truyện sang `created`, vì bản đó không có trong "Truyện của tôi": `ParentShell` chỉ truyền `storyId` khi thông báo không thuộc nhóm bản chia sẻ; thêm test cho điều này.
- [ ] **Step 4: Xóa file và mọi chỗ nối.** Bỏ câu chia sẻ và `canShare` ở `ProfileTab`; bỏ dòng "truyện bạn chia sẻ" ở `DeleteAccountSection`, giữ phần đồng ý bỏ số dư. Bỏ `hasContent` ở `storyView.ts` nếu không còn nơi dùng.
- [ ] **Step 5: Bỏ prop chỉ phụ huynh dùng:** `stepNo`, `allowAiSuggestions`, `forParent`, `audience` của `CreatorIncomeTab`; giữ đúng kết quả của giá trị mặc định dành cho Creator. Prop nào còn nơi khác dùng thì giữ.
- [ ] **Step 6: Dọn `parentStyles.ts`.** Bỏ CSS chia sẻ. Giữ `CreatorStatistics.css` (thẻ số dư cần). Chỉ bỏ CSS thống kê khác khi `git grep` cho thấy không màn phụ huynh nào dùng class của nó.
- [ ] **Step 7: Kiểm không còn sót.** Run: `git grep -nE "community-share|parentCommunity|ShareStoryButton|parent\.community" -- app`. Expected: không có kết quả.
- [ ] **Step 8: Chạy** `npm test` và `npm run build`. Expected: PASS.

---

### Task 7: Bỏ lượt gửi duyệt khỏi gói phụ huynh và form admin

**Việc này làm gì (nói dễ hiểu):** Trang nâng cấp gói của phụ huynh không còn nhắc đến chia sẻ hay lượt gửi duyệt. Admin không còn ô nhập lượt này cho phụ huynh. Gói Creator giữ nguyên.

**Cần thêm / còn thiếu:**
- `Đã có:` backend đã từ chối ở Task 3.
- `Cần thêm:` bỏ loại `submits` và các ô nhập.
- `Còn thiếu / ngoài phạm vi:` `addOnParts`, `addOnConfirm`, `addOnValidity`, `addOnPrice.ts` vẫn giữ lượt gửi duyệt vì gói bổ sung của Creator dùng chung.

**Files:**
- Modify: `FE/app/features/account/{addOnText.ts,AddOnCard.tsx,ParentPlans.tsx,PlanArt.tsx}`
- Modify: `FE/app/features/staff/{CreatePlanDialog.tsx,planBenefits.ts}`, `FE/app/features/staff/plan-settings/{PlanFreeSections.tsx,planSettingGroups.tsx,planSettingsDraft.ts}`, `FE/app/types/planSettings.ts`
- Test: `paymentSectionAddOn.test.ts`, `paymentSectionLibraryLimit.test.tsx`, `planArt.test.tsx`, `adminPlanAddOnBenefits.test.ts`, `adminPlanBenefits.test.ts`, `adminPlanQuantity.test.ts`, `planSettingsDraft.test.ts`, `planSettingsContracts.test.ts`, `FE/tests/unit/helpers/planSettings.ts`

**Interfaces:**
- Produces: `addOnKind(plan): 'ai' | 'reads' | 'other'`; `ParentPlans` lọc bỏ gói `AddOn` có `submitCredits > 0`.

- [ ] **Step 1: Sửa test cho fail:**
  - Phụ huynh nhận danh sách có gói gửi duyệt (backend cũ) → thẻ đó không hiện; trang không có chữ "gửi duyệt" hay "Chia sẻ truyện lên cộng đồng".
  - Gói bổ sung Creator 5 lượt gửi duyệt → câu xác nhận vẫn có "5 lượt gửi duyệt".
  - Form tạo gói: `User` + `AddOn` không có ô "Lượt gửi duyệt" và gửi `submitCredits: 0`; `Creator` + `AddOn` vẫn có ô.
  - `planDraft` với gói `AddOn` của `User`: `submitEditable` là `false`, request không có `submitCredits`.
  - Cấu hình gói từ backend cũ có `parentMonthlySubmitCredits: 2` → không hiện ô, request không gửi trường này.
- [ ] **Step 2: Chạy cho thấy fail.** Run: `npx vitest run tests/unit/account tests/unit/staff tests/unit/services/planSettingsContracts.test.ts`. Expected: FAIL ở các ca mới.
- [ ] **Step 3: Sửa code.** `hasSubmitCredits = isCreator`; `submitEditable = plan.audience === 'Creator'`. Xóa `SUBMITS_NOTE`, `SOLD.submits`, hình `add-submits`, câu cuối trang trong `ParentPlans`, khối "Chia sẻ lên cộng đồng" trong `PlanFreeSections` và khóa `parentMonthlySubmitCredits`.
- [ ] **Step 4: Chạy lại Step 2.** Expected: PASS.

---

### Task 8: Tài liệu và kiểm chứng cuối

**Việc này làm gì (nói dễ hiểu):** Tài liệu không còn hướng dẫn một tính năng đã bỏ, và người triển khai có đủ bước để gỡ truyện, chi tiền và hoàn tiền an toàn. Claude làm task này.

**Cần thêm / còn thiếu:**
- `Đã có:` spec mục 7 và 11 có truy vấn cần dùng.
- `Cần thêm:` cập nhật tài liệu, sinh lại bảng API, chạy toàn bộ test.
- `Còn thiếu / ngoài phạm vi:` chạy trên production, do người dùng quyết định.

**Files:**
- Delete: `BE/docs/PARENT_COMMUNITY_PUBLISHING_API_GUIDE.md`, `BE/docs/api/parent-community-publishing-api-test-guide.html`
- Modify: `BE/docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`, tài liệu có nhắc chi trả của phụ huynh, `BE/Database/ai_storytelling_platform.dbml` (chỉ ghi chú), hai spec bị thay thế (thêm dòng "Đã bị thay thế")
- Modify: `FE/docs/core-api-coverage.json` (do công cụ sinh)

- [ ] **Step 1: Cập nhật tài liệu.** Ghi mới: quyền `parent.payout.view_own`, phụ huynh không có mức chi tối thiểu, `delete-preview` bỏ `publishedStoryCount`, gói bổ sung của phụ huynh không có lượt gửi duyệt.
- [ ] **Step 2: Sinh bảng API.** Công cụ đọc controller của Backend, nên phải cho nó đọc đúng checkout của nhánh này (xem `FE/scripts/audit-core-api.mjs`). Run trong `FE/`: `node scripts/audit-core-api.mjs`, rồi `npm run audit:api`. Expected: PASS và không còn `/parent/community-stories`.
- [ ] **Step 3: Chạy toàn bộ.** Backend: `dotnet build`, `dotnet test`. Frontend: `npm test`, `npm run lint`, `npm run build`. Expected: PASS; ghi lại số test bị skip.
- [ ] **Step 4: Xem thử trên máy** bằng tài khoản seed: phụ huynh có số dư nhỏ, phụ huynh không có thu nhập, Creator và admin. Kiểm: menu, trang tài khoản, nâng cấp gói, danh sách chi, đường dẫn `/app/community-share`; không có lỗi console.
- [ ] **Step 5: Review diff** của cả hai repo theo spec: không có file ngoài phạm vi, không có migration cũ bị sửa.

## Thứ tự triển khai (người dùng thực hiện)

1. Lưu id truyện sắp gỡ, số dư phụ huynh và danh sách lượt đã mua (truy vấn ở spec mục 7).
2. Triển khai Frontend, sau đó Backend. Migration tự chạy khi Backend khởi động.
3. Chạy truy vấn kiểm tra ở spec mục 11; kết quả phải là 0.
4. Hoàn tiền thủ công cho lượt đã mua chưa dùng; chạy lại danh sách sau một ngày.
