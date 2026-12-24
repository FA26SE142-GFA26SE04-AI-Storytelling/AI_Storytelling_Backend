# Phụ huynh đăng truyện lên thư viện cộng đồng và nhận thu nhập — Kế hoạch Backend

> **Thực thi:** theo `D:\University\Term9\SEP490\CLAUDE.md`, Codex code từng Task; Claude review diff và tự chạy test sau mỗi Task. Làm tuần tự vì các Task dùng chung service và controller.

**Goal:** Phụ huynh tạo bản chia sẻ từ truyện của mình, moderator duyệt thì truyện mới lên thư viện cộng đồng, và lượt đọc hợp lệ của truyện đó sinh thu nhập được chi trả.

**Architecture:** Bản chia sẻ là một `Story` mới có `Scope = Creator`, `Source = Manual`, `ChildProfileId = null` và tác giả vai trò `User`. Nhờ vậy hàng đợi duyệt, thư viện, báo cáo và thu nhập dùng lại nguyên trạng. Phần thêm mới là quyền, tạo bản, kiểm tra riêng tư, hạn mức và chi trả cho vai trò `User`.

**Tech Stack:** .NET 10, ASP.NET Core, EF Core (PostgreSQL), xUnit.

**Spec:** `docs/superpowers/specs/2026-12-24-parent-community-publishing-design.md`. Đọc spec trước khi code.

**Plan giao diện:** `AI_Storytelling_Frontend/docs/superpowers/plans/2026-12-24-parent-community-publishing.md`, làm sau Task 7.

## Global Constraints

- Truyện chỉ vào thư viện khi moderator (hoặc admin theo `AdminFallback`) duyệt. Không thêm chỗ nào đặt `IsPublished = true`.
- Không cấp `creator.studio` cho `User`. Không cho thư viện đọc `StoryScope.Parent`.
- Bản chia sẻ chỉ có `OutputMode = ReadingMediaOnly`.
- Hạn mức mặc định: **2** lượt gửi duyệt mỗi tháng. Tạo media tốn 1 lượt AI của phụ huynh cho mỗi truyện.
- Tên tác giả công khai của phụ huynh: đúng chuỗi `Phụ huynh`.
- Không đổi route hay DTO cũ, trừ trường mới nêu trong plan. Không đổi công thức chia quỹ và luật lượt đọc hợp lệ.
- Không đổi kỳ vọng của test cũ. Ngoại lệ duy nhất: `endpoint-authorization.snapshot.json` và test liệt kê permission, vì spec thêm quyền; diff của snapshot chỉ được đổi ở endpoint nêu trong Task 1, Task 5 và endpoint mới.
- Không thêm package. Không chạy migration lên database thật.
- Không commit, push, tạo branch hay worktree khi người dùng chưa yêu cầu.
- Không đọc hay in `appsettings.*.json`, `.env`, connection string. Không log tên bé.

## Review Focus

1. Phụ huynh gọi thẳng `PublicStorySubmission/submit` hoặc nộp qua sự kiện để né bước đồng ý và riêng tư: bị từ chối (Task 3).
2. Số điện thoại nằm trong mô tả, là phần không sửa được sau khi tạo: bị chặn ngay lúc tạo, không để bản bị kẹt (Task 2).
3. Phụ huynh hết lượt AI: nhận câu báo dành cho phụ huynh, và lượt không bị trừ hai lần khi bấm lại (Task 4).
4. Admin bấm chi đúng lúc phụ huynh xóa tài khoản: không chi vào tài khoản đã xóa, sổ không âm (Task 7).
5. Phụ huynh từng đăng truyện rồi gỡ hết: vẫn xem và nhận được số dư đã có (Task 5).

## File Structure

| Hành động | Đường dẫn (tính từ `src/Core`) | Task |
|---|---|---|
| Create | `StoryPlatform.Api/Authorization/HasAnyPermissionAttribute.cs` | 1 |
| Create | `StoryPlatform.Application/Common/CommunityAuthorAccess.cs` | 1 |
| Create | `StoryPlatform.Application/Features/ParentCommunity/ParentCommunityDtos.cs` | 2 |
| Create | `StoryPlatform.Application/Features/ParentCommunity/IParentCommunityStoryService.cs` | 2 |
| Create | `StoryPlatform.Application/Features/ParentCommunity/ParentCommunityStoryService.cs` | 2 |
| Create | `StoryPlatform.Application/Common/PersonalInfoScanner.cs` | 2 |
| Create | `StoryPlatform.Api/Controllers/ParentCommunityStoriesController.cs` | 2 |
| Create | Migration `AddParentMonthlySubmitCredits` trong `StoryPlatform.Infrastructure/Migrations` | 4 |
| Modify | Các file nêu trong từng Task | 1–7 |
| Create | `docs/PARENT_COMMUNITY_PUBLISHING_API_GUIDE.md`, `docs/api/parent-community-publishing-api-test-guide.html` | 8 (Claude) |

---

### Task 1: Quyền và kiểm tra tác giả

**Việc này làm gì (nói dễ hiểu):** Tạo một quyền riêng cho phụ huynh muốn chia sẻ truyện. Quyền này mở đúng những thao tác cần để sửa và theo dõi bản chia sẻ, không biến phụ huynh thành nhà sáng tạo. Mỗi người vẫn chỉ đụng được vào truyện của mình.

**Cần thêm / còn thiếu:**
- Đã có: `HasPermission`, `PermissionCatalogSeeder` tự cấp quyền mới cho vai trò cũ, kiểm tra chủ truyện trong các service.
- Cần thêm: quyền `parent.community.publish`, attribute "có một trong các quyền", helper tác giả dùng chung.
- Còn thiếu / ngoài phạm vi: chưa tạo được bản chia sẻ (Task 2), chưa gửi duyệt (Task 3), chưa mở phần tiền (Task 5).

**Files:**
- Create: `HasAnyPermissionAttribute.cs`, `CommunityAuthorAccess.cs`
- Modify: `Features/AccessControl/{Permissions,PermissionCatalog,DefaultRolePermissions}.cs`; `Api/Authorization/{PermissionPolicyProvider,PermissionRequirement,PermissionAuthorizationHandler}.cs`; `Common/MediaStoryAccess.cs`; `Features/Moderation/Services/{CreatorPublicationService,GrayZoneContentCheckService}.cs`; `Features/CreatorAuthoring/Services/CreatorStoryTrashService.cs`; `Features/ManualAuthoring/Services/ManualAuthoringService.cs`; các controller ở bảng dưới
- Test: `tests/StoryPlatform.UnitTests/Authorization/*`, `tests/StoryPlatform.UnitTests/Common/CommunityAuthorAccessTests.cs`, `tests/StoryPlatform.IntegrationTests/Api/ParentCommunityAccessApiTests.cs`

**Interfaces — Produces:**

```csharp
// Permissions.Parent
public const string CommunityPublish = "parent.community.publish";

// Quyền nào trong danh sách cũng đủ; vẫn chặn token trẻ. Policy: "perm:" + các mã nối bằng '|'.
public sealed class HasAnyPermissionAttribute : AuthorizeAttribute
{
    public HasAnyPermissionAttribute(params string[] permissions);
    public IReadOnlyList<string> Permissions { get; }
}

public static class CommunityAuthorAccess
{
    // ContentCreator hoặc User; Active; chưa xóa; không bị khóa tạm tại now.
    public static bool IsActiveAuthor([NotNullWhen(true)] UserAccount? user, DateTime now);
}
```

`PermissionRequirement` giữ `Permission` và constructor một quyền; thêm `IReadOnlyList<string> AnyOf`. Handler thành công khi vai trò có ít nhất một quyền trong `AnyOf`.

**Endpoint đổi sang `HasAnyPermission(Permissions.Creator.Studio, Permissions.Parent.CommunityPublish)`:**

| Controller | Action |
|---|---|
| `CreatorAuthoringController` | `GET {storyId}`, `GET {storyId}/history`, `GET {storyId}/history/compare`, `GET {storyId}/content/versions`, `GET {storyId}/content/versions/{versionId}`, `POST {storyId}/manual/versions`, `POST {storyId}/content/restore`, `POST {storyId}/manual/confirm-content` |
| `CreatorMediaUploadsController` | cả controller |
| `CreatorModerationCheckController` | `POST {storyId}/content/check` |
| `CreatorPublicationController` | `publication`, `content-reports`, `removal-requests`, `revisions`, `findings`, `findings/{id}/response` |
| `CreatorStoryTrashController` | cả controller |
| `PublicStorySubmissionController` | chỉ `withdraw`; chuyển quyền mức lớp xuống từng action, `submit` giữ `Creator.Studio` |

`PUT` ảnh bìa và `/stories/{id}/media/*` đã dùng quyền phụ huynh có sẵn, giữ nguyên.

**Siết quyền kèm theo:** snapshot hiện tại cho thấy `POST manual`, `GET` danh sách, `imports/preview`, `imports/preview-file`, `imports/confirm` của `CreatorAuthoringController` chỉ có `[Authorize]`, nên mọi vai trò qua được cổng và chỉ bị chặn trong service. Task này nới kiểm tra trong service cho phụ huynh, nên năm action đó phải thêm `[HasPermission(Permissions.Creator.Studio)]`. Snapshot của chúng còn đúng `ContentCreator`. Các action trong bảng còn đúng `ContentCreator` và `User`.

- [ ] **Step 1: Viết test.**

| Test | Khẳng định |
|---|---|
| `Any_permission_succeeds_with_one_match` | Vai trò chỉ có quyền thứ hai → succeed; không có quyền nào → không succeed |
| `Any_permission_rejects_child_token` | Token trẻ → bị từ chối dù vai trò có quyền |
| `Default_user_role_has_community_publish_but_not_studio` | Map `User` có `parent.community.publish`, không có `creator.studio` |
| `Seeder_grants_new_permission_to_existing_user_role` | DB đã có vai trò và quyền cũ → sau seed, `User` có quyền mới; chạy lần hai không thêm dòng |
| `IsActiveAuthor_by_role_and_state` (Theory) | `ContentCreator` và `User` Active → true; Moderator, đã xóa, không Active, đang bị khóa, null → false |
| `Parent_cannot_call_closed_creator_endpoints` (Theory) | Phụ huynh nhận 403 ở `POST creator/stories/manual`, `POST {id}/imports/preview`, `POST {id}/manual/learning/quiz/generate`, `POST {id}/findings/{fid}/ai-suggestions`, `POST PublicStorySubmission/submit` |
| `Service_rejects_parent_creating_creator_draft` | Gọi thẳng `CreatorAuthoringService.CreateDraftAsync` với tài khoản `User` → `ForbiddenException`, không có `Story` mới |
| `Parent_can_only_manage_own_creator_scope_story` | Seed truyện `Scope = Creator` của phụ huynh A: A đọc được `publication`; B nhận 404 ở đọc, lưu phiên bản, tạo bản sửa, thùng rác, upload |

- [ ] **Step 2: Chạy, thấy fail.** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Authorization|FullyQualifiedName~CommunityAuthorAccess"` và `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~ParentCommunityAccess"`
- [ ] **Step 3: Viết attribute, requirement, handler, quyền và mô tả catalog** `"Chia sẻ truyện lên thư viện cộng đồng và nhận thu nhập"` (nhóm Phụ huynh, `IsStaffGrantable` giống các quyền phụ huynh khác). Bảng điều kiện của (`User`, quyền mới): `[OwnCreatorStory, PlanLimits]`. Cập nhật helper test `AuthorizeAttributeTestExtensions` và `PermissionUsageTests` để hiểu attribute mới.
- [ ] **Step 4: Thay kiểm tra vai trò** bằng `CommunityAuthorAccess.IsActiveAuthor` ở `MediaStoryAccess.AuthorizeCreatorAsync`, hai chỗ trong `CreatorPublicationService`, và nhánh `Scope == Creator` của `GrayZoneContentCheckService`. Giữ nguyên kiểm tra `AuthorUserId`.
- [ ] **Step 5: Thùng rác.** `EnsureCreatorAccessAsync` dùng `Permissions.Parent.CommunityPublish` khi tài khoản là `User`, ngược lại dùng `Creator.Studio`; nhánh dự phòng dùng `IsActiveAuthor`.
- [ ] **Step 6: `CreateDraftWithContextAsync`** với `_policy.Scope == Creator` từ chối tài khoản không phải `ContentCreator`.
- [ ] **Step 7: Đổi attribute ở các controller**, cập nhật snapshot và so diff snapshot với bảng trên.
- [ ] **Step 8: Chạy lại Step 2**, rồi toàn bộ `dotnet test tests/StoryPlatform.UnitTests`. Tất cả pass.

---

### Task 2: Tạo bản chia sẻ và quét thông tin riêng

**Việc này làm gì (nói dễ hiểu):** Phụ huynh chọn một truyện và hệ thống tạo một bản riêng để công khai. Bản này không gắn với hồ sơ của bé và không mang theo tranh, giọng đọc cũ. Hệ thống cũng chỉ ra chỗ nào trong truyện có tên bé hoặc tên phụ huynh.

**Cần thêm / còn thiếu:**
- Đã có: `Story.SourceStoryId`, `CreateOperationId`, regex email và số điện thoại trong `RuleBasedInputGuardrail`.
- Cần thêm: service, bốn API đọc/tạo, bộ quét thông tin cá nhân.
- Còn thiếu / ngoài phạm vi: gửi duyệt (Task 3), API hạn mức (Task 4).

**Files:**
- Create: các file `ParentCommunity`, `PersonalInfoScanner.cs`, `ParentCommunityStoriesController.cs`
- Modify: `Features/AIStoryInput/Guardrails/RuleBasedInputGuardrail.cs`, `DependencyInjection.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ParentCommunity/ParentCommunityStoryServiceTests.cs`, `tests/StoryPlatform.UnitTests/Common/PersonalInfoScannerTests.cs`, `tests/StoryPlatform.IntegrationTests/Api/ParentCommunityStoriesApiTests.cs`, `tests/StoryPlatform.IntegrationTests/Postgres/ParentCommunityStoryPostgresTests.cs`

**Interfaces:**
- Consumes: `Permissions.Parent.CommunityPublish`, `CommunityAuthorAccess`.
- Produces:

```csharp
public static class PersonalInfoScanner
{
    public static bool ContainsContactInfo(params string?[] texts);           // email hoặc số điện thoại
    public static IReadOnlyList<PersonalInfoMatch> FindNames(
        IEnumerable<string> names, IReadOnlyDictionary<string, string?> fields); // khóa: title | description | content
}
public sealed record PersonalInfoMatch(string Field, int Start, int Length, string Text);

public sealed record CreateCommunityShareRequest(
    int SourceStoryId, string OperationId, string Description, string SourceDeclaration, string RightsDeclaration);
public sealed record CommunityShareDto(
    int StoryId, int? SourceStoryId, string Title, string? CoverImageUrl, string Status, string ReviewStatus,
    bool IsPublished, bool IsLocked, bool IsTrashed, int? OpenReviewItemId, string? LastDecisionReason, DateTime CreatedAt);
public sealed record PersonalInfoReportDto(int StoryVersionId, bool HasContactInfo, IReadOnlyList<PersonalInfoMatch> Warnings);

public interface IParentCommunityStoryService
{
    Task<CommunityShareDto> CreateAsync(int userId, CreateCommunityShareRequest request, CancellationToken ct = default);
    Task<PagedResult<CommunityShareDto>> ListAsync(int userId, int? sourceStoryId, int pageIndex, int pageSize, CancellationToken ct = default);
    Task<PersonalInfoReportDto> GetPersonalInfoAsync(int userId, int storyId, CancellationToken ct = default);
}
```

Route: `api/v1/parent/community-stories` — `POST /` (201), `GET /`, `GET /{storyId:int}/personal-info`.

- [ ] **Step 1: Viết test scanner.** `a@b.vn`, `0912 345 678`, `+84912345678` → true; `Năm 2026 có 365 ngày` → false. Tên `Bống` khớp `bống` và `Bống,`, không khớp trong `Bốngs`; tên `An` không khớp trong `Ánh` hay `Lan`; tên rỗng bị bỏ qua; vị trí trả về đúng trên chuỗi gốc có dấu.
- [ ] **Step 2: Viết test service và API.**

| Test | Khẳng định |
|---|---|
| `Creates_private_draft_copy` | `Scope=Creator`, `Source=Manual`, `OutputMode=ReadingMediaOnly`, `ExperienceMode="reading"`, `Status=Draft`, `IsPublished=false`, `ChildProfileId=null`, `SourceStoryId` đúng; `Title`, `Content`, `Language`, `AgeBand`, `TargetAge`, `ReadingLevel`, `Genre` bằng truyện gốc; một `StoryVersion` hiện hành có `EditorUserId` là phụ huynh, khai báo nguồn và quyền đúng |
| `Does_not_copy_private_or_media_data` | Bìa, `WritingPurpose`, `MoralLesson` null; không có `MediaAsset`, `QuizItem`, `StoryVocabulary`, `ListeningInteraction`; mô tả là bản nhập mới; truyện gốc không đổi trường nào |
| `Rejects_ineligible_source` (Theory) | Người khác, `Scope=Creator`, đã xóa, bé không thuộc mình → 404; AI chưa `Ready`, `Rejected`, đã lưu trữ, nội dung rỗng hoặc quá dài → 409 `COMMUNITY_SHARE_SOURCE_NOT_READY` |
| `Accepts_editor_story_without_ready_status` | Truyện tự viết `Draft` có nội dung → tạo được |
| `Second_share_returns_existing_id` | 409 `COMMUNITY_SHARE_EXISTS`; `GET /?sourceStoryId=` trả đúng bản cũ; bản nằm trong thùng rác vẫn tính là tồn tại |
| `Locked_share_blocks_new_copy` | Bản cũ bị gỡ và khóa, kể cả đã xóa khỏi không gian làm việc → 409 `COMMUNITY_SHARE_LOCKED` |
| `Replay_returns_same_share` | Cùng `OperationId` và body → cùng `StoryId`; khác body → 409 |
| `Contact_info_in_description_is_rejected` | 409 `PERSONAL_INFO_BLOCKED`, không có bản mới |
| `Personal_info_lists_child_and_parent_names` | Báo mọi biệt danh bé của tài khoản và họ tên phụ huynh, theo phiên bản hiện hành |
| `Lists_only_own_shares` | Không có truyện của người khác hay truyện `Scope=Parent` |
| `Source_deleted_or_edited_keeps_share` | Sửa truyện gốc → bản chia sẻ không đổi; truyện gốc bị xóa hẳn → bản chia sẻ còn, `SourceStoryId=null` |
| `Concurrent_creates_make_one_share` (Postgres) | Hai lệnh song song khác `OperationId` → một thành công, một `COMMUNITY_SHARE_EXISTS` |

- [ ] **Step 3: Chạy, thấy fail.** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ParentCommunity|FullyQualifiedName~PersonalInfoScanner"`
- [ ] **Step 4: Viết scanner.** Chuyển hai regex từ `RuleBasedInputGuardrail` sang và cho guardrail gọi lại. So tên theo ranh giới `\p{L}\p{N}`, không phân biệt hoa thường, giữ dấu.
- [ ] **Step 5: Viết service.** Một transaction, khóa `-userId` rồi `sourceStoryId`; `CreateOperationId`, `CreateRequestHash`, `CreateResponseJson` lưu để gửi lặp. Giới hạn: mô tả 1.000 ký tự, khai báo 1–2.000 ký tự, `OperationId` 1–100. Ghi audit `ParentCommunityShareCreated` với id bản mới và id truyện gốc, không ghi nội dung.
- [ ] **Step 6: Viết controller, đăng ký DI, cập nhật snapshot quyền.** Lỗi 409 dùng `new ConflictException(message, errorCode)`; lớp này không mang được id, nên giao diện tìm bản cũ qua `GET /?sourceStoryId=`. Không đổi khung phản hồi lỗi chung.
- [ ] **Step 7: Chạy lại Step 3**, test API và test Postgres. Báo rõ nếu test Postgres bị bỏ qua vì thiếu môi trường.

---

### Task 3: Gửi moderator duyệt và rào chặn thư viện

**Việc này làm gì (nói dễ hiểu):** Phụ huynh gửi bản chia sẻ cho moderator. Trước khi gửi, họ phải đồng ý công khai và xác nhận đã xem cảnh báo tên riêng. Truyện chỉ xuất hiện trong thư viện sau khi moderator bấm duyệt.

**Cần thêm / còn thiếu:**
- Đã có: hàng đợi `PublicStoryReview`, kiểm tra an toàn, duyệt, trả về, rút, tạo bản sửa.
- Cần thêm: lối gửi riêng cho phụ huynh, che tên tác giả, bộ test khóa quy tắc duyệt.
- Còn thiếu / ngoài phạm vi: trừ lượt gửi duyệt của phụ huynh ở Task 4. Cho tới lúc đó phụ huynh gửi sẽ gặp 409 hết lượt khi có `ITokenQuotaService`; test Task này seed sẵn lô lượt.

**Files:**
- Modify: `Features/Moderation/Interfaces/IPublicStorySubmissionService.cs`, `Features/Moderation/Services/PublicStorySubmissionService.cs`, các file `ParentCommunity`, `ParentCommunityStoriesController.cs`, `Features/Stories/Services/StoryService.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ParentCommunity/ParentCommunitySubmissionTests.cs`, `tests/StoryPlatform.IntegrationTests/Api/ParentCommunityModerationApiTests.cs`

**Interfaces — Produces:**

```csharp
public sealed record ParentPublishConsent(bool ConsentToPublish, bool AcknowledgePersonalInfo);

// IPublicStorySubmissionService
Task<PublicStorySubmissionResultDto> SubmitForParentAsync(
    int parentUserId, SubmitPublicStoryRequestDto request, ParentPublishConsent consent, CancellationToken ct = default);

public sealed record SubmitCommunityShareRequest(
    int StoryVersionId, List<int> ContentCategoryIds, bool ConsentToPublish, bool AcknowledgePersonalInfo);
// IParentCommunityStoryService
Task<PublicStorySubmissionResultDto> SubmitAsync(int userId, int storyId, SubmitCommunityShareRequest request, CancellationToken ct = default);
```

Route: `POST api/v1/parent/community-stories/{storyId:int}/submit`.

- [ ] **Step 1: Viết test gửi.**

| Test | Khẳng định |
|---|---|
| `Requires_consent` | `ConsentToPublish=false` → 400, không có `ModerationItem` |
| `Contact_info_blocks_submission` | Trong tiêu đề, mô tả, nội dung → 409 `PERSONAL_INFO_BLOCKED` |
| `Names_need_acknowledgement` | Có tên bé, chưa xác nhận → 409 `PERSONAL_INFO_ACKNOWLEDGEMENT_REQUIRED`; đã xác nhận → gửi được |
| `Creates_normal_priority_review_item` | Loại `PublicStoryReview`, `Pending`, `IsPartnerCreator=false`; moderator nhận thông báo |
| `Audit_has_warning_count_but_no_names` | Audit có `consentToPublish`, `personalInfoWarningCount`; không chứa biệt danh bé |
| `Creator_paths_reject_parent` | `SubmitAsync` và `SubmitForEventAsync` với tài khoản `User` → `ForbiddenException` |
| `Parent_path_rejects_creator_account` | `SubmitForParentAsync` với `ContentCreator` → `ForbiddenException` |

- [ ] **Step 2: Viết test duyệt qua API**, mỗi trạng thái kiểm đủ bốn nơi: `GET Story/community`, gợi ý cho bé, danh sách truyện của bé (`ChildStoryBrowseService`), và API đọc truyện công khai theo id.

| Test | Khẳng định |
|---|---|
| `Share_is_hidden_until_approved` (Theory: Draft, Pending, Claimed, ChangesRequested, Rejected, Withdrawn) | Không có ở cả bốn nơi |
| `Moderator_approval_publishes` | Duyệt → có ở cả bốn nơi (xóa cache thư viện trong test) |
| `Parent_cannot_approve_or_publish` | Phụ huynh gọi API quyết định duyệt → 403; `PATCH Story/{shareId}/publish` → 404, vẫn ẩn |
| `Old_publish_endpoint_does_not_expose_source` | `PATCH Story/{sourceId}/publish` trên truyện gốc → truyện gốc không có ở cả bốn nơi |
| `Revision_leaves_library_until_reapproved` | Moderator trả về bằng yêu cầu sửa hoặc duyệt gỡ, phụ huynh tạo bản sửa → ẩn; duyệt lại → hiện bản mới |
| `Public_author_name_is_masked` | Thư viện trả `AuthorName = "Phụ huynh"`; truyện của creator vẫn hiện tên; màn moderator thấy tên thật |

- [ ] **Step 3: Chạy, thấy fail.** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ParentCommunitySubmission"` và `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~ParentCommunityModeration"`
- [ ] **Step 4: Viết luồng gửi.** `SubmitLockedAsync` nhận thêm `ParentPublishConsent? consent`. Null thì tác giả phải là `ContentCreator`; có giá trị thì phải là `User`. Kiểm đồng ý và riêng tư **bên trong khóa truyện**, trên phiên bản đang gửi, trước khi tạo mục duyệt. `WithdrawLockedAsync` dùng `CommunityAuthorAccess` và chỉ cho người tạo rút.
- [ ] **Step 5: Che tên** trong `StoryService.Fill`: `story.Scope == Creator && story.Author?.Role == User` → `"Phụ huynh"`. Tìm các DTO khác trả tên tác giả cho người đọc hoặc trẻ và áp dụng cùng quy tắc; DTO của moderator và admin giữ nguyên.
- [ ] **Step 6: Chạy lại Step 3**, rồi `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Moderation|FullyQualifiedName~StoryPublishing"`. Tất cả pass.

---

### Task 4: Hạn mức gửi duyệt và lượt AI

**Việc này làm gì (nói dễ hiểu):** Mỗi phụ huynh có 2 lượt gửi duyệt miễn phí mỗi tháng, admin đổi được con số này. Tạo tranh và giọng cho một bản chia sẻ dùng 1 lượt AI sẵn có của phụ huynh.

**Cần thêm / còn thiếu:**
- Đã có: `CreditLot`, `CreditUsage`, luật trừ/hoàn/gửi lại của creator, màn cấu hình gói.
- Cần thêm: cột cấu hình, cấp lượt cho `User`, API xem hạn mức, câu báo cho phụ huynh.
- Còn thiếu / ngoài phạm vi: không bán thêm lượt gửi duyệt cho phụ huynh.

**Files:**
- Modify: `Domain/Entities/PlanSettings.cs`, cấu hình EF của nó, `Features/PlanBenefits/DTOs/PlanSettingsDtos.cs`, `Features/PlanBenefits/Services/PlanSettingsService.cs`, `Features/TokenQuota/Services/TokenQuotaService.cs`, `TokenQuotaService.Creator.cs`, `ITokenQuotaService`, các file `ParentCommunity`, `Database/ai_storytelling_platform.dbml`, `Database/Seed/68_plan_settings.sql`
- Create: migration `AddParentMonthlySubmitCredits`
- Test: `tests/StoryPlatform.UnitTests/Features/TokenQuota/TokenQuotaServiceParentShareTests.cs`, `PlanSettingsServiceTests.cs`, `tests/StoryPlatform.IntegrationTests/Api/ParentCommunityStoriesApiTests.cs`

**Interfaces — Produces:**

```csharp
public int ParentMonthlySubmitCredits { get; set; } = 2;   // PlanSettings; DTO đọc trả int
public sealed record ParentSubmitQuotaDto(int MonthlyAllowance, int Remaining, DateTime ResetsAt);
Task<ParentSubmitQuotaDto> GetParentSubmitQuotaAsync(int parentUserId, CancellationToken cancellationToken = default); // ITokenQuotaService
```

DTO cập nhật cấu hình dùng `int? ParentMonthlySubmitCredits`: null thì giữ giá trị cũ, để giao diện admin bản cũ không vô tình đặt về 0. Route: `GET api/v1/parent/community-stories/quota`.

- [ ] **Step 1: Viết test.**

| Test | Khẳng định |
|---|---|
| `Parent_gets_two_submissions_per_month` | Gửi lần 1, 2 được; lần 3 → 409, cả yêu cầu bị hủy, không có `ModerationItem` thừa |
| `Submission_lot_expires_at_vietnam_month_end` | Qua 00:00 ngày 1 giờ Việt Nam → lại có 2, không cộng dồn |
| `Resubmit_after_changes_is_free_and_withdraw_refunds` | Giống luật creator |
| `Submit_lot_does_not_change_ai_quota` | `MyQuotaDto` trước và sau khi cấp lô gửi duyệt bằng nhau |
| `Parent_never_gets_creator_ai_lot_or_tier_evaluation` | Không có lô `CreatorMonthly` loại `AI`; dịch vụ xét cấp không được gọi |
| `Share_media_holds_one_parent_ai_credit` | Trừ đúng 1 lượt; gọi lại không trừ thêm; media lỗi thì trả lại; thử lại giữ lại 1 lượt |
| `Out_of_credit_messages_are_for_parents` | Hết lượt AI dùng `OutOfCreditsMessage` hiện có; hết lượt gửi: `Bạn đã hết lượt gửi duyệt của tháng này. Hãy chờ hạn mức tháng sau.` |
| `Settings_null_keeps_value_and_negative_is_rejected` | null giữ 2; 0 hợp lệ; -1 → 400 |

- [ ] **Step 2: Chạy, thấy fail.** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~TokenQuota|FullyQualifiedName~PlanSettings"`
- [ ] **Step 3: Thêm cấu hình và migration.** `dotnet ef migrations add AddParentMonthlySubmitCredits` với project Infrastructure và startup Api, giống các migration gần nhất. Migration chỉ thêm một cột `integer NOT NULL DEFAULT 2`; có thay đổi khác thì dừng và báo.
- [ ] **Step 4: Cấp lượt.** `EnsureCreatorMonthlyGrantedAsync` nhận `User` Active, chỉ tạo lô `Submit` nguồn `CreatorMonthly`, bỏ qua xét cấp.
- [ ] **Step 5: Lượt AI.** Trong `HoldStoryCreditOnceAsync` và `HoldStoryCreditForRetryAsync`, chọn nhánh theo **vai trò người trả lượt** thay cho `story.Scope`: `User` dùng `EnsureTrialGrantedAsync` và `OutOfCreditsMessage`.
- [ ] **Step 6: Thêm API hạn mức, cập nhật DBML và seed.** Chạy lại Step 2, `MigrationChainSchemaTests` và `SeedDataAlignmentTests`. Tất cả pass.

---

### Task 5: Thu nhập và chi trả

**Việc này làm gì (nói dễ hiểu):** Lượt đọc bản chia sẻ được chia tiền như truyện của creator. Phụ huynh xem được thu nhập, nhập tài khoản ngân hàng, và admin thấy họ trong danh sách chi.

**Cần thêm / còn thiếu:**
- Đã có: tính lượt hợp lệ, chốt kỳ, sổ số dư, tạm giữ khi đổi tài khoản ngân hàng.
- Cần thêm: mở quyền, chấp nhận vai trò `User` ở phần chi, tính phụ huynh vào thống kê admin.
- Còn thiếu / ngoài phạm vi: không có tiêu chí Đối tác cho phụ huynh.

**Files:**
- Modify: `Features/CreatorPayouts/Services/CreatorPayoutService.cs`, `Features/CreatorPayouts/DTOs/CreatorPayoutDtos.cs`, `Features/CreatorStatistics/Services/CreatorStatisticsService.cs`, `Features/CreatorStatistics/DTOs/CreatorStatisticsDtos.cs`, `Api/Controllers/{CreatorPayoutController,CreatorStatisticsController}.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/{CreatorPayouts,CreatorStatistics}`, `tests/StoryPlatform.IntegrationTests/Api/ParentCommunityEarningsApiTests.cs`

**Interfaces — Produces:** `string AccountRole` (`"ContentCreator"` / `"User"`) trên `CreatorPayoutDueDto` và `AdminCreatorStatisticsRowDto`; `int ParentAuthors` trên `AdminCreatorStatisticsDto`.

- [ ] **Step 1: Viết test.**

| Test | Khẳng định |
|---|---|
| `Other_family_read_earns_for_parent` | Trẻ gia đình khác, có gói trả phí, đọc hợp lệ → phụ huynh có trong `GetPeriodEarningsAsync`; tổng chia không vượt quỹ |
| `Own_child_read_earns_nothing` | Con của tác giả đọc → 0 lượt hợp lệ |
| `Unapproved_share_earns_nothing` | Bản chưa duyệt có phiên đọc → 0 |
| `Closed_period_credits_parent_and_lists_due` | Chốt kỳ → có `CreatorBalanceEntry`; đủ mức tối thiểu → có trong danh sách chi với `AccountRole="User"`; thiếu tài khoản ngân hàng → được nhắc |
| `Admin_can_pay_and_cancel_parent_payout` | Chi, hủy và số dư đúng như creator; phụ huynh bị khóa → 409 và không có trong danh sách chi |
| `Admin_totals_match_distributed_money` | Một creator và một phụ huynh có lượt → `ClosedEarningsVnd` bằng tổng bút toán; `TotalCreators=1`, `ParentAuthors=1` |
| `Parent_without_share_is_not_listed` | Không xuất hiện trong thống kê admin |
| `Parent_with_only_unpublished_shares_keeps_balance` | Đã gỡ hết truyện → `creator-payouts/me` vẫn trả số dư |
| `Parent_reads_only_own_statistics` | `reading`, `revenue` của mình → 200; id truyện người khác → 403; `content` → 403 |

- [ ] **Step 2: Chạy, thấy fail.** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorPayouts|FullyQualifiedName~CreatorStatistics"`
- [ ] **Step 3: Sửa `CreatorPayoutService`**: `ListDueAsync`, `StoreAccountRequiredNoticesAsync`, `RequireCreatorAsync` nhận `ContentCreator` và `User`. Không đổi điều kiện `Active`. Câu báo lỗi dùng "tác giả" thay cho "nhà sáng tạo" chỉ khi tài khoản là `User`, để giữ kỳ vọng test cũ.
- [ ] **Step 4: Sửa `GetAdminActivityAsync`**: thêm `User` có ít nhất một truyện `Scope = Creator`. `TotalCreators`, `ActiveCreators`, `PartnerCreators` lọc riêng `ContentCreator`.
- [ ] **Step 5: Mở quyền.** `CreatorStatisticsController`: `reading` và `revenue` dùng `HasAnyPermission(Creator.Studio, Parent.CommunityPublish)`, `content` giữ `Creator.Studio`; chuyển quyền mức lớp xuống từng action. `creator-payouts/me` và `me/account` dùng `HasAnyPermission(Creator.PayoutViewOwn, Parent.CommunityPublish)`. Cập nhật snapshot.
- [ ] **Step 6: Chạy lại Step 2** và test API của Task. Tất cả pass.

---

### Task 6: Không cho tự đánh giá truyện của mình

**Việc này làm gì (nói dễ hiểu):** Trước đây phụ huynh không thể là tác giả nên hệ thống chưa chặn việc tự chấm sao. Task này chặn để điểm trong thư viện công bằng.

**Cần thêm / còn thiếu:**
- Đã có: luật phải có bé đọc rồi mới được đánh giá.
- Cần thêm: chặn tác giả đánh giá truyện của chính mình.
- Còn thiếu / ngoài phạm vi: trang quản lý đánh giá cho phụ huynh tác giả.

**Files:** Modify `Features/StoryRatings/Services/StoryRatingService.cs`; Test `tests/StoryPlatform.UnitTests/Features/StoryRatings`.

- [ ] **Step 1: Viết test.** `Author_cannot_rate_own_story`: tác giả là phụ huynh, bé của họ đã đọc → `UpsertMineAsync` ném `ForbiddenException("Bạn không thể đánh giá truyện của chính mình.")`, không có `StoryRating`; danh sách trả `CanRate = false`. `Other_parent_can_still_rate`: phụ huynh khác đã có bé đọc → lưu được.
- [ ] **Step 2: Chạy, thấy fail.** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~StoryRatings"`
- [ ] **Step 3: Thêm kiểm tra** `story.AuthorUserId == parent.Id` ở `UpsertMineAsync` và ở phép tính `CanRate`.
- [ ] **Step 4: Chạy lại Step 2.** Tất cả pass.

---

### Task 7: Xóa tài khoản phụ huynh có truyện công khai

**Việc này làm gì (nói dễ hiểu):** Khi phụ huynh xóa tài khoản, truyện họ đã chia sẻ rời khỏi thư viện và thông tin ngân hàng bị xóa. Nếu còn tiền chưa nhận, họ được báo số tiền và phải xác nhận bỏ.

**Cần thêm / còn thiếu:**
- Đã có: transaction xóa tài khoản, ẩn danh người dùng, giữ lịch sử giao dịch.
- Cần thêm: gỡ truyện, đóng yêu cầu duyệt, xóa thông tin ngân hàng, xác nhận bỏ số dư.
- Còn thiếu / ngoài phạm vi: không tự chuyển số dư cho phụ huynh.

**Files:**
- Modify: `Features/Auth/Services/AccountDeletionService.cs`, `Features/Auth/DTOs/AuthDtos.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/Auth`, `tests/StoryPlatform.IntegrationTests/Postgres/ParentCommunityStoryPostgresTests.cs`

**Interfaces — Produces:** `DeleteAccountPreviewDto.PublishedStoryCount` (int), `DeleteAccountPreviewDto.UnpaidBalanceVnd` (long), `DeleteAccountRequestDto.ForfeitBalance` (bool, mặc định false).

- [ ] **Step 1: Viết test.**

| Test | Khẳng định |
|---|---|
| `Preview_shows_published_count_and_balance` | Hai trường đúng; tài khoản không có gì → 0 và 0 |
| `Positive_balance_requires_forfeit_confirmation` | `ForfeitBalance=false` → 400 `Bạn còn số dư thu nhập chưa nhận. Hãy xác nhận bỏ số dư này để tiếp tục.`, không thay đổi dữ liệu nào |
| `Deletion_unpublishes_shares_and_closes_reviews` | Mọi truyện `Scope=Creator` của tác giả: `IsPublished=false`, `ChildVisibleAt=null`; truyện đang đăng có `UnpublishedAt`; mục duyệt/gỡ `Pending` hoặc `Claimed` được đóng và lượt giữ chỗ không còn mở |
| `Pending_share_cannot_be_approved_after_deletion` | Moderator bấm duyệt sau đó → 409, truyện vẫn ẩn |
| `Deletion_removes_bank_details_keeps_ledger` | Không còn dòng `CreatorPayoutAccount`; `CreatorBalanceEntry` giữ nguyên |
| `Payout_and_deletion_are_serialized` (Postgres) | Chạy song song: hoặc chi xong rồi xóa, hoặc xóa xong và lệnh chi bị từ chối; tổng sổ không âm |
| `Account_without_shares_deletes_as_before` | Hành vi cũ không đổi |

- [ ] **Step 2: Chạy, thấy fail.** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~AccountDeletion"`
- [ ] **Step 3: Sửa `DeleteAccountAsync`.** Trong transaction, lấy khóa theo `userId` (cùng khóa với `MarkPaidAsync`), rồi khóa từng truyện theo id tăng dần. Đọc lại số dư sau khi có khóa. Đóng mục duyệt theo đúng cách `CloseOtherOpenPublicReviewItemsAsync` đang làm. Audit `ParentCommunitySharesUnpublished` chỉ có số lượng.
- [ ] **Step 4: Sau commit**, phát `story_unpublished` trên `RealtimeTopics.CommunityLibrary` cho từng truyện vừa gỡ, theo kiểu best-effort như các service khác.
- [ ] **Step 5: Chạy lại Step 2** và test Postgres. Sau đó chạy toàn bộ `dotnet build` và `dotnet test`. Tất cả pass.

---

### Task 8: Tài liệu API và trang hướng dẫn test (Claude làm)

**Việc này làm gì (nói dễ hiểu):** Ghi lại cách dùng các API mới và tạo trang có sẵn từng tình huống để nhóm tự bấm thử.

**Cần thêm / còn thiếu:**
- Đã có: template bắt buộc `docs/api/_template-api-test-guide.html`.
- Cần thêm: hai file tài liệu.
- Còn thiếu / ngoài phạm vi: không sửa phần engine của template.

**Files:** Create `docs/PARENT_COMMUNITY_PUBLISHING_API_GUIDE.md`, `docs/api/parent-community-publishing-api-test-guide.html`.

- [ ] **Step 1: Viết guide** gồm luồng, quyền, request/response, bảng mã lỗi và câu báo đúng như code.
- [ ] **Step 2: Dựng trang test từ template** theo mục 13 của `CLAUDE.md`, mỗi Task 1–7 là một bước, kết quả tính từ seed thật.
- [ ] **Step 3: Mở trang trong trình duyệt**: không lỗi console, đủ số API và test case, ba request bất kỳ dựng đúng tài khoản, URL và body.

---

## Kiểm tra cuối (Claude)

- [ ] `git diff` chỉ có file trong plan; không có chỗ mới nào đặt `IsPublished = true` (`git diff -U0 -- src | grep "IsPublished = true"` không có kết quả).
- [ ] `dotnet build` và `dotnet test` pass; ghi rõ test nào bị bỏ qua và lý do.
- [ ] Đọc diff của `endpoint-authorization.snapshot.json`: chỉ đổi ở đúng endpoint trong Task 1, Task 5 và endpoint mới; năm action bị siết quyền còn đúng `ContentCreator`.
