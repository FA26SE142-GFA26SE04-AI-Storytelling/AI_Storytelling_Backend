# Vá các chỗ thiếu phân quyền — Thiết kế

Ngày: 2026-12-27. **Trạng thái: đã duyệt ngày 2026-12-27, chưa sửa code.** Plan: `docs/superpowers/plans/2026-12-27-permission-gaps.md`.
Phạm vi: `AI_Storytelling_Backend` (phần A, B) và `AI_Storytelling_Frontend` (phần C).
Nền tảng có sẵn: `2026-11-22-phan-quyen-permission-design.md`, `2026-11-24-permission-policies-owner-design.md`, `2026-11-25-permission-aware-ui-design.md`.

## 1. Vấn đề

**A. 47 API soạn truyện chỉ yêu cầu đăng nhập.** Khi Administrator thu `parent.story.author` hoặc `creator.studio`, người dùng không tạo được truyện mới nhưng vẫn sửa, tạo lại và gọi AI trên truyện đã có. Spec 22/11 (mục 5.3) cố ý để `[Authorize]` cho nhóm này; spec này thay quyết định đó.

**B. Bốn API trong nhóm trên không kiểm chủ truyện với truyện gia đình** (đọc code ngày 27/12, chưa chạy thử). `AuthorizeCreatorOperationAsync` chỉ kiểm truyện của Creator; các hàm dưới đây không gọi thêm `EnsureReviewPermissionAsync` như những hàm khác:

| API (`api/v1/stories/{storyId}/review/…`) | Hàm trong `StoryReviewService` | Hậu quả |
|---|---|---|
| `GET` (gốc) | `GetReviewPackageAsync` | Người lớn đã đăng nhập bất kỳ đọc được nội dung truyện gia đình của người khác |
| `GET story` | `GetStoryForReviewAsync` | Như trên, kèm cảnh báo an toàn |
| `GET validation` | `ValidateAsync` | Lộ kết quả kiểm tra của truyện người khác |
| `POST auto-publish-check` | `EvaluateAndApplyAutoPublishAsync` | Không nhận người gọi: người khác kích hoạt được bước tự duyệt. Chỉ có tác dụng khi chủ truyện đã bật tự duyệt và truyện đạt mọi kiểm tra |

Phần B nằm ngoài yêu cầu ban đầu nhưng phải làm cùng phần A: chỉ gắn quyền thì phụ huynh khác vẫn giữ `parent.story.author` nên vẫn vào được. Ngoài ra `CrossOwnerAccessApiTests` tự quét mọi endpoint có quyền, nên sẽ fail ở các API này ngay khi gắn quyền.

**C. Giao diện kiểm quyền thiếu hoặc lệch** ở ba chỗ (mục 5). API vẫn chặn đúng; người dùng thấy nút hoặc màn hình báo lỗi.

## 2. Mục tiêu, không làm, điều cấm

**Mục tiêu**
- G1. Thu `parent.story.author` / `creator.studio` thì cả 47 API trả 403 cho role đó.
- G2. Truyện gia đình chỉ chủ hồ sơ trẻ đọc, kiểm tra và kích hoạt tự duyệt được.
- G3. Thiếu quyền thì giao diện ẩn phần tương ứng và không gọi API đó.
- G4. API mới chỉ có `[Authorize]` phải bị test phát hiện.

**Không làm**
- Không thêm mã quyền, migration hay seed. Không đổi bản gán mặc định, route, DTO.
- Không thêm quyền mua gói, không tách quyền Safety Policy, không làm "chuyển lên Admin" hay quyền theo từng người.
- Không thay các kiểm tra role còn lại trong service.

**Điều cấm**
- Với bản gán mặc định, chủ truyện (phụ huynh, Creator) không được mất chức năng nào.
- Không nới bước duyệt của người, ngưỡng an toàn hay luật tự duyệt.
- Không sửa kỳ vọng của test cũ để cho pass, trừ snapshot và ngoại lệ đã duyệt ở mục 6.1.

## 3. Phần A: gắn quyền

Phương án: dùng `[HasPermission]` / `[HasAnyPermission]` có sẵn. Đã loại: mã quyền mới như `story.edit` (thêm một công tắc trùng nghĩa, phải seed prod); kiểm quyền trong service (nhiều chỗ sửa, khác cách làm hiện tại).

| Controller | Số API | Thay đổi |
|---|---|---|
| `CreatorAssistanceController` | 10 | Cấp class: `[Authorize]` → `[HasPermission(Permissions.Creator.Studio)]` |
| `OutlineController` | 9 | Cấp class: `[Authorize]` → `[HasAnyPermission(Permissions.Parent.StoryAuthor, Permissions.Creator.Studio)]` |
| `ContentGenerationController` | 2 | Như `OutlineController` |
| `StoryAiBudgetController` | 2 | Như `OutlineController` |
| `ReviewController` | 24 route (23 action) | Gắn cùng `[HasAnyPermission(...)]` **trên từng action**, giữ `[Authorize]` ở class |

**Vì sao `ReviewController` phải gắn từng action:** `Approve` và `Reject` cho User và Administrator. Attribute ở class và action được cộng dồn, nên gắn ở class sẽ chặn Administrator. Ba action đã có quyền riêng (`ConfirmCreatorContent`, `Approve`, `Reject`) giữ nguyên.

23 action cần gắn: `GetReviewPackage`, `GenerateArtifacts` (hai route), `GetStory`, `UpdateStory`, `PartialEdit`, `CompleteStory`, `GetVocabulary`, `UpdateVocabulary`, `RegenerateVocabulary`, `CompleteVocabulary`, `GetQuiz`, `UpdateQuiz`, `RegenerateQuiz`, `CompleteQuiz`, `GetListening`, `UpdateListening`, `RegenerateListening`, `CompleteListening`, `Validate`, `AutoPublishCheck`, `GetProposal`, `ApplyProposal`, `DiscardProposal`.

**Quyền truy cập sau khi sửa (bản gán mặc định):** `CreatorAssistance` chỉ còn ContentCreator; 37 API còn lại là ContentCreator và User. Administrator, Moderator và CreatorApplicant nhận 403 ngay ở endpoint.

## 4. Phần B: kiểm chủ truyện

Sửa trong `StoryReviewService`, dùng lại `EnsureReviewPermissionAsync` (Creator: đúng tác giả; phụ huynh: đúng chủ hồ sơ trẻ). Người không phải chủ nhận 403 với truyện gia đình, 404 với truyện Creator, giống các API review khác.

1. `GetReviewPackageAsync`, `GetStoryForReviewAsync`: gọi `EnsureReviewPermissionAsync(story, userId, ct)` ngay sau `EnsureSupported`, trước khi đọc phiên bản truyện.
2. `ValidateCoreAsync`: gọi ngay sau kiểm tra `IsEditorStory`, trước khi đọc phiên bản truyện. Truyện không tồn tại vẫn trả kết quả `story_exists` như cũ.
3. Tự duyệt: thêm vào `IStoryReviewService`:
   ```csharp
   Task<ApproveResponseDto?> EvaluateAndApplyAutoPublishForUserAsync(int userId, int storyId, CancellationToken cancellationToken = default);
   ```
   Hàm tải truyện (không có → `NotFoundException`), gọi `EnsureReviewPermissionAsync`, rồi gọi `EvaluateAndApplyAutoPublishAsync(storyId, ct)`. `ReviewController.AutoPublishCheck` chuyển sang hàm này.
   Giữ nguyên `EvaluateAndApplyAutoPublishAsync(storyId)` vì hai nơi chạy nền đang dùng (`ContentGenerationService`, `StableVersionArtifactHandoffService`).

**Trường hợp biên**
- Truyện tự viết của phụ huynh (`IsEditorStory`) vẫn trả 409 `PARENT_MANUAL_USE_AUTHORING_API` như hiện nay.
- Tác giả gọi auto-publish-check trên truyện Creator của mình: vẫn trả 200 với `data = null`.
- auto-publish-check với truyện không tồn tại: từ 200 `null` thành 404. Đây là thay đổi có chủ đích.
- Hồ sơ trẻ đã xóa: `ChildOwnership` trả false, nên phụ huynh nhận 403 ở bốn API này, giống các API review còn lại.
- Tự duyệt chạy nền gọi `ValidateAsync` bằng `story.AuthorUserId`, nên cần tác giả là chủ hồ sơ trẻ. `ApproveCoreAsync` ngay sau đó đã yêu cầu điều này (qua `EnsureReviewPermissionAsync`). Trường hợp không thỏa sẽ ném lỗi ở bước kiểm tra, sớm hơn trước.

## 5. Phần C: giao diện

Đường dẫn tính từ `AI_Storytelling_Frontend/src/app/`. Dùng `useAccess` / `useAccessLookup` có sẵn; `state === "Hidden"` nghĩa là không có quyền. Nơi gọi API theo quyền phải chờ `useAccessReady()` để không gọi thừa trong lúc quyền đang tải. Không tải được quyền thì vẫn cho phép như quy ước hiện tại, API tự chặn.

**C1. Nút "Cấp đối tác"** (`features/staff/CreatorAccountsTab.tsx`): chỉ hiện khi có `creator.tier.manage`. Khai báo hằng `TIER_PERMISSION` cạnh các hằng quyền trong `creatorMonthEarnings.ts`.

**C2. Trang "Hồ sơ gỡ truyện"**
- `features/staff/staffPageAccess.ts`: `Moderator['removal-records']` đổi từ `[QUEUE]` thành `['moderation.report.review']`, đúng quyền của `ModerationRemovalRecordsController`.
- `features/staff/RemovalRequestsWorkspace.tsx`: ẩn nút mở trang này khi thiếu quyền đó.

**C3. Màn hình của Creator và phụ huynh**

| Quyền | File | Khi thiếu quyền |
|---|---|---|
| `creator.payout.view_own` | `features/staff/CreatorStatistics.tsx` | Bỏ tab "Nhận tiền"; URL `?tab=payouts` về "Tổng quan"; không mount `CreatorPayoutsTab` |
| `quota.creator.view` | `features/staff/CreatorQuotaChip.tsx` | Không gọi `creatorQuota`, trả `null` |
| `quota.creator.view` | `features/account/PaymentSection.tsx`, `CreatorPlans.tsx` | Không gọi `creatorQuota`, không báo lỗi; ẩn khung "Gói đang dùng" (prop `showQuota`, như `ParentPlans`); vẫn hiện danh sách gói. `actionOf` coi như chưa biết gói hiện tại |
| `creator.rating.view_own` | `features/staff/CreatorMyStories.tsx` | Không gọi `listForCreator`; ẩn dòng điểm và nút "Xem đánh giá" |
| `creator.community.manage` | `features/staff/CreatorMyStories.tsx` | Không gọi `creatorPublishedStories`; danh sách truyện vẫn tải, chỉ thiếu lượt xem và yêu thích |
| `parent.payout.view_own` | `features/account/ParentBalanceCard.tsx` | Không gọi `payouts`, không hiện thẻ |

`CreatorPayoutsTab` dùng chung cho Creator và phụ huynh, nên kiểm quyền ở nơi mount nó, không kiểm bên trong. Tab "Thu nhập" dùng `creator.studio`, giữ nguyên.

Không xử lý: `event.*` (Sự kiện đang ẩn với phụ huynh và Creator); `creator.application.*` (màn hình đơn đăng ký, không thuộc ba chỗ đã chốt).

## 6. Test

Viết test trước, chạy cho thấy fail, rồi mới sửa code.

### 6.1 Backend
1. **Snapshot** `endpoint-authorization.snapshot.json`: cập nhật bằng `UPDATE_AUTHZ_SNAPSHOT=1`. Diff phải có **đúng 47 mục đổi**: 10 mục thành `ContentCreator`, 37 mục thành `ContentCreator, User`. Không thêm hoặc bớt mục.
2. **Chặn tái diễn (G4)**, trong `PermissionUsageTests`: action không `[AllowAnonymous]`, không có quyền và không dùng `ChildSession` phải nằm trong danh sách miễn trừ có ghi lý do. Danh sách gồm 27 API còn lại:
   - `Auth` (11), `Notification` (6): dữ liệu của chính tài khoản.
   - `ContentCategory` (2 API đọc), `Events` (`List`, `Detail`, `Leaderboard`), `BusinessReport.GetLatestPublished`: dữ liệu chung.
   - `Payment` (`ListActivePlans`, `ListMyTransactions`, `CreateTransaction`), `TokenQuota.GetChildStatus`: service tự kiểm; chưa có quyền riêng theo quyết định ở mục 2.
   Mục miễn trừ không còn tồn tại cũng làm test fail.
3. **Thu quyền có hiệu lực** (integration, theo mẫu `MyAccessApiTests`): mỗi controller kiểm một API.
   - Thu `parent.story.author` của User: chủ truyện nhận 403 ở `outline`, `review/story`, `generation/progress`, `ai-budget`.
   - Thu `creator.studio` của ContentCreator: tác giả nhận 403 ở bốn API trên và `assistance-tasks`.
   - Dùng `ApiFactory` riêng hoặc trả lại quyền cuối test, để không ảnh hưởng test khác.
4. **Chủ truyện** (integration): với truyện gia đình của A đang `ContentReview`, phụ huynh B và một Creator nhận 403 ở cả bốn API mục 4; A nhận 200. Với tự duyệt, bật tự duyệt cho hồ sơ của A, B gọi rồi kiểm trạng thái truyện **không đổi**.
5. `CrossOwnerAccessApiTests` phải pass mà không thêm miễn trừ.
6. `ReviewControllerAuthorizationTests`, `CreatorAssistanceContractTests`, `StoryAiBudgetApiTests` pass nguyên trạng.

**Ngoại lệ đã duyệt ngày 2026-12-27:** `ParentManualApiFlowTests.Parent_assistance_HTTP_endpoints_and_provenance_work_without_generation` gọi `CreatorAssistance` bằng tài khoản phụ huynh và chờ 404 từ service. Quyền `creator.studio` chặn trước ở endpoint, nên kỳ vọng đổi thành 403.

Test đơn vị cũ của `StoryReviewService` có thể thiếu dữ liệu chủ hồ sơ trẻ và nhận 403. Được bổ sung dữ liệu chuẩn bị cho đúng chủ, không được đổi kỳ vọng. Nếu test cũ chủ đích cho người khác đọc thì dừng và báo.

### 6.2 Frontend (vitest)
- `staffPageAccess.test.ts`: `removal-records` mở với `moderation.report.review`, không mở khi chỉ có `moderation.queue.process`.
- C1: nút ẩn khi thiếu quyền, hiện khi có.
- C2: nút tắt trong trang yêu cầu gỡ ẩn khi thiếu quyền.
- C3: với mỗi dòng của bảng, thiếu quyền thì phần đó không hiện **và API không được gọi**; có quyền thì giữ hành vi cũ. Thêm ca `?tab=payouts` khi thiếu quyền.
- Test cũ mock `staffAccess` có thể cần thêm mã quyền mới hoặc `useAccessReady` vào mock.

### 6.3 Lệnh kiểm chứng
```powershell
dotnet build StoryPlatform.sln
dotnet test tests/StoryPlatform.UnitTests
dotnet test tests/StoryPlatform.IntegrationTests
```
Trong `AI_Storytelling_Frontend/src`:
```powershell
npm test
npm run lint
npm run build
```

## 7. File cần sửa

**Backend**
- `src/Core/StoryPlatform.Api/Controllers/`: `CreatorAssistanceController.cs`, `OutlineController.cs`, `ContentGenerationController.cs`, `StoryAiBudgetController.cs`, `ReviewController.cs`
- `src/Core/StoryPlatform.Application/Features/StoryReview/`: `Interfaces/IStoryReviewService.cs`, `Services/StoryReviewService.cs`
- Test: `PermissionUsageTests.cs`, `endpoint-authorization.snapshot.json`, một file integration mới; bản giả của `IStoryReviewService` trong test nếu có; dữ liệu chuẩn bị của test cũ theo mục 6.1

**Frontend**
- `features/staff/`: `CreatorAccountsTab.tsx`, `creatorMonthEarnings.ts`, `staffPageAccess.ts`, `RemovalRequestsWorkspace.tsx`, `CreatorStatistics.tsx`, `CreatorQuotaChip.tsx`, `CreatorMyStories.tsx`
- `features/account/`: `PaymentSection.tsx`, `CreatorPlans.tsx`, `ParentBalanceCard.tsx`
- Test tương ứng trong `tests/unit/staff`, `tests/unit/account`

**Tài liệu (Claude cập nhật sau khi code xong)**
- `docs/API_FRONTEND_ACTOR_FLOWS.md`: đoạn "Chênh lệch phân quyền hiện tại" đã cũ; ghi quyền mới của năm controller.
- `2026-11-22-phan-quyen-permission-design.md`, mục 5.3: ghi chú nhóm "Giữ nguyên, không gắn permission" đã được spec này thay một phần.

## 8. Triển khai và rủi ro

- Backend và frontend độc lập, deploy theo thứ tự nào cũng được. Nên deploy backend sớm vì có phần B.
- Quyền dùng lại mã có sẵn nên không cần thao tác dữ liệu. **Trước khi deploy**, mở trang Phân quyền trên prod để xem User còn `parent.story.author` và ContentCreator còn `creator.studio` không; nếu đang bị thu thì các API này sẽ bị chặn ngay.
- Truyện đang soạn dở khi quyền bị thu sẽ bị khóa cho tới khi trả quyền; dữ liệu không mất. Việc AI đang chạy nền vẫn chạy tiếp.

| Rủi ro | Cách giảm |
|---|---|
| Gắn nhầm ở class `ReviewController`, Administrator mất `approve` / `reject` | Snapshot và `ReviewControllerAuthorizationTests` |
| Màn hình nào đó đang đọc API review bằng tài khoản không phải chủ | Trong frontend, `aiStoryCreationService` không được màn hình kiểm duyệt nào gọi; test A nhận 200 giữ luồng của chủ |
| Phần B làm hỏng tự duyệt chạy nền | Hàm nền giữ nguyên chữ ký; chạy lại toàn bộ test tự duyệt cũ |
