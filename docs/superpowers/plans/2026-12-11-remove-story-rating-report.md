# Bỏ chức năng báo cáo đánh giá truyện — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Bỏ hẳn chức năng phụ huynh / nhà sáng tạo báo cáo đánh giá của người khác (`POST /api/v1/StoryRating/{ratingId}/reports`), vì Moderator đã tự xem và xóa đánh giá qua `/api/v1/moderation/story-ratings`.

**Architecture:** Gỡ code trong module `Features/StoryRatings` (`StoryPlatform.Application` + `StoryPlatform.Api`): action, method service, DTO, hằng số và phụ thuộc `IModerationQueueService` chỉ còn phục vụ báo cáo. Gỡ quyền `story.rating.report` khỏi danh mục quyền trong code; `PermissionCatalogSeeder` tự đánh dấu `IsDeleted` cho quyền không còn trong code lúc khởi động. Không đổi schema DB: bảng `story_rating_reports` và dữ liệu cũ giữ nguyên.

**Tech Stack:** .NET / ASP.NET Core, EF Core qua `IUnitOfWork`, xUnit + Moq (`StoryRatingHarness`), integration test qua `ApiFactory`.

**Spec:** Không có file spec riêng. Quyết định của người dùng ngày 2026-12-11: "bỏ phần ReportStoryRating". Tiếp nối plan đã làm `docs/superpowers/plans/2026-12-11-story-rating-publish-immediately.md` (đánh giá đăng ngay + Moderator xem / xóa). Sequence cũ `Untitled Diagram-Seq_ReportStoryRating.drawio.html` không còn đúng sau plan này.

## Global Constraints

- Không xóa entity `StoryRatingReport`, bảng `story_rating_reports`, migration, `DbSet`, cấu hình EF, seed `Database/Seed/70_story_rating_reports.sql`. `CreatorStoryTrashPolicy` và `StoryRatingModerationService` (chi tiết mục cũ, xóa đánh giá đóng báo cáo đang mở, `OpenReportCount`) vẫn đọc bảng này.
- Không đụng luồng hàng kiểm duyệt có sẵn (`StoryRatingModerationController` GET `{itemId}` / approve / hide): vẫn dùng cho mục cũ trong DB.
- Gọi `POST /api/v1/StoryRating/{ratingId}/reports` sau thay đổi trả `404` (route không còn).
- Không commit / push; không đụng các file ngoài danh sách của từng task.
- Lệnh test nhanh: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~StoryRatings"`.
- Trạng thái hiện tại cần biết: thay đổi của plan "đăng ngay" chưa commit (12 file). `tests/StoryPlatform.IntegrationTests/Api/StoryRatingApiTests.cs` **chưa được sửa theo plan đó** nên đang kỳ vọng `PendingModeration` (sai với code hiện tại); Task 3 viết lại test này.

---

### Task 1: Gỡ API và code báo cáo đánh giá

**Việc này làm gì (nói dễ hiểu):**
Bỏ nút "Báo cáo" phía máy chủ: phụ huynh và nhà sáng tạo không gửi được báo cáo về đánh giá của người khác nữa (gọi vào sẽ nhận 404). Đồng thời dọn phần code chỉ phục vụ báo cáo, gồm đoạn tạo mục trong hàng kiểm duyệt cho đánh giá — sau khi bỏ báo cáo và bỏ chờ duyệt thì không còn gì tạo mục kiểm duyệt cho đánh giá nữa.

**Cần thêm / còn thiếu:**
- Đã có:
  - `StoryRatingController.Report` (`POST {ratingId:int}/reports`, quyền `Shared.StoryRatingReport`).
  - `IStoryRatingService.ReportAsync`, `StoryRatingService.ReportAsync` (trong `StoryRatingService.Reports.cs`, cùng file với `GetForCreatorAsync`).
  - DTO `ReportStoryRatingRequestDto`, `StoryRatingReportResultDto` (`StoryRatingDtos.cs`), hằng `StoryRatingRules.MaxReportNoteLength`.
  - `StoryRatingService.EnsureOpenItemAsync` + field / tham số `IModerationQueueService _queue` (chỉ `ReportAsync` còn gọi).
  - `tests/.../StoryRatings/StoryRatingReportTests.cs` (toàn bộ test nhắm `ReportAsync`).
- Cần thêm (thực chất là gỡ):
  - Xóa action, method interface + service, 2 DTO, hằng `MaxReportNoteLength`, `EnsureOpenItemAsync`, `_queue`.
  - Xóa file test `StoryRatingReportTests.cs`; sửa `StoryRatingHarness.Service()` theo constructor mới.
  - Test mới khẳng định không còn `ReportAsync` / `Report`.
- Còn thiếu / ngoài phạm vi:
  - Quyền `story.rating.report` — Task 2.
  - Snapshot quyền, integration test, tài liệu — Task 2 và Task 3.
  - Frontend bỏ nút "Báo cáo" và gọi API báo cáo — repo Frontend.

**Files:**
- Modify: `src/Core/StoryPlatform.Api/Controllers/StoryRatingController.cs` (xóa action `Report`, dòng ~54–62)
- Modify: `src/Core/StoryPlatform.Application/Features/StoryRatings/Interfaces/IStoryRatingService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/StoryRatings/Services/StoryRatingService.Reports.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/StoryRatings/Services/StoryRatingService.cs` (usings, field, constructor dòng ~29–47, `EnsureOpenItemAsync` dòng ~278–297)
- Modify: `src/Core/StoryPlatform.Application/Features/StoryRatings/DTOs/StoryRatingDtos.cs` (dòng 1 và ~87–104)
- Modify: `src/Core/StoryPlatform.Application/Features/StoryRatings/StoryRatingRules.cs:13`
- Modify: `tests/StoryPlatform.UnitTests/Features/StoryRatings/StoryRatingHarness.cs` (dòng ~95–96)
- Modify: `tests/StoryPlatform.UnitTests/Features/StoryRatings/StoryRatingServiceTests.cs` (thêm 1 test)
- Delete: `tests/StoryPlatform.UnitTests/Features/StoryRatings/StoryRatingReportTests.cs`

**Interfaces:**
- Consumes: không.
- Produces:
  - Constructor: `public StoryRatingService(IUnitOfWork unitOfWork, INotificationService notifications, IAuditLogWriter audit, IRealtimeActivityPublisher? activityPublisher = null)`.
  - `IStoryRatingService` còn 4 method: `GetForStoryAsync`, `UpsertMineAsync`, `DeleteMineAsync`, `GetForCreatorAsync`.

- [ ] **Step 1: Viết test fail**

Thêm vào cuối class `StoryRatingServiceTests`:

```csharp
    [Fact]
    public void RatingReports_AreNoLongerOffered()
    {
        Assert.Null(typeof(StoryPlatform.Application.Features.StoryRatings.Interfaces.IStoryRatingService).GetMethod("ReportAsync"));
        Assert.Null(typeof(StoryPlatform.Api.Controllers.StoryRatingController).GetMethod("Report"));
    }
```

(`StoryPlatform.UnitTests` đã tham chiếu project Api — `StoryRatingModerationServiceTests` dùng `StoryPlatform.Api.Controllers`.)

- [ ] **Step 2: Chạy test để thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RatingReports_AreNoLongerOffered"`
Expected: FAIL (`Assert.Null` nhận về một `MethodInfo`).

- [ ] **Step 3: Gỡ action và method báo cáo**

1. `StoryRatingController.cs`: xóa nguyên khối từ `/// <summary>Báo cáo một đánh giá đang hiện; mỗi người một lần. Creator chỉ báo cáo đánh giá truyện của mình.</summary>` tới hết method `Report` (gồm `[HasPermission(Permissions.Shared.StoryRatingReport)]` và `[HttpPost("{ratingId:int}/reports")]`).
2. `IStoryRatingService.cs`: xóa

```csharp
    Task<StoryRatingReportResultDto> ReportAsync(
        int userId, int ratingId, ReportStoryRatingRequestDto request, CancellationToken cancellationToken = default);
```

3. `StoryRatingService.Reports.cs`: thay toàn bộ nội dung file bằng (giữ `GetForCreatorAsync`, bỏ `ReportAsync`):

```csharp
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.StoryRatings.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.StoryRatings.Services;

public partial class StoryRatingService
{
    /// <summary>Creator xem đánh giá đang hiện của truyện mình (kể cả khi truyện đã thôi công khai).</summary>
    public async Task<StoryRatingListDto> GetForCreatorAsync(
        int creatorUserId, int storyId, StoryRatingQueryDto query, CancellationToken cancellationToken = default)
    {
        var creator = await RequireActorAsync(creatorUserId, UserRole.ContentCreator, cancellationToken);
        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(storyId, cancellationToken);
        if (story == null || story.IsDeleted || story.Scope != StoryScope.Creator || story.AuthorUserId != creator.Id)
        {
            throw new NotFoundException("Truyện", storyId);
        }

        return await BuildListAsync(story.Id, query, cancellationToken);
    }
}
```

4. `StoryRatingDtos.cs`: xóa hai class `ReportStoryRatingRequestDto` và `StoryRatingReportResultDto`, xóa dòng 1 `using System.Text.Json.Serialization;` (chỉ DTO báo cáo dùng `JsonConverter`).
5. `StoryRatingRules.cs`: xóa `public const int MaxReportNoteLength = 500;`.

- [ ] **Step 4: Gỡ hàng kiểm duyệt khỏi `StoryRatingService`**

Trong `StoryRatingService.cs`:

1. Xóa `using StoryPlatform.Application.Features.Moderation.DTOs;` và `using StoryPlatform.Application.Features.Moderation.Interfaces;`.
2. Thay khối field + constructor (từ `private readonly IUnitOfWork _unitOfWork;` tới hết constructor) bằng:

```csharp
    private readonly IUnitOfWork _unitOfWork;
    private readonly INotificationService _notifications;
    private readonly IAuditLogWriter _audit;
    private readonly IRealtimeActivityPublisher? _activityPublisher;
    private static readonly string[] StaffRoles = ["Moderator", "Administrator"];

    public StoryRatingService(
        IUnitOfWork unitOfWork,
        INotificationService notifications,
        IAuditLogWriter audit,
        IRealtimeActivityPublisher? activityPublisher = null)
    {
        _unitOfWork = unitOfWork;
        _notifications = notifications;
        _audit = audit;
        _activityPublisher = activityPublisher;
    }
```

3. Xóa nguyên method `EnsureOpenItemAsync` (khối bắt đầu bằng `/// <summary>Mỗi đánh giá tối đa một mục mở; báo cáo / lần lọc sau gộp vào mục đó.</summary>`).

Giữ lại: `FindOpenItemAsync`, `StaffRoles` (`UpsertMineAsync` đóng mục cũ khi sửa, `DeleteMineAsync` đóng mục cũ khi xóa), hằng `SourceScreening`, `SourceReport` (`StoryRatingModerationService.ReadFlags` đọc mục cũ). `JsonSerializer` vẫn dùng trong `NotifyCreatorAsync`.

DI (`DependencyInjection.cs:151`, `AddScoped<IStoryRatingService, StoryRatingService>()`) tự nhận constructor mới, không cần sửa.

- [ ] **Step 5: Sửa harness, xóa file test báo cáo**

`StoryRatingHarness.cs`: thay

```csharp
    public StoryRatingService Service() => new(
        UnitOfWork.Object, new ModerationQueueService(UnitOfWork.Object, Audit.Object), Notifications.Object, Audit.Object);
```

bằng

```csharp
    public StoryRatingService Service() => new(UnitOfWork.Object, Notifications.Object, Audit.Object);
```

và xóa `using StoryPlatform.Application.Features.Moderation.Services;` (không còn dùng). `AddReport` và list `Reports` giữ nguyên (test Moderator vẫn dựng dữ liệu báo cáo cũ).

Xóa file `tests/StoryPlatform.UnitTests/Features/StoryRatings/StoryRatingReportTests.cs`.

- [ ] **Step 6: Chạy test để thấy pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~StoryRatings"`
Expected: PASS (gồm `RatingReports_AreNoLongerOffered`).

---

### Task 2: Gỡ quyền `story.rating.report` và cập nhật snapshot quyền

**Việc này làm gì (nói dễ hiểu):**
Quyền "Báo cáo một nhận xét truyện" không còn chức năng nào dùng, nên bỏ khỏi danh mục quyền. Màn quản lý phân quyền của Administrator sẽ không hiện quyền này nữa; lúc khởi động hệ thống tự đánh dấu quyền này đã xóa trong DB. Đồng thời cập nhật ảnh chụp "ai gọi được API nào" cho khớp việc mất API báo cáo.

**Cần thêm / còn thiếu:**
- Đã có:
  - `Permissions.Shared.StoryRatingReport = "story.rating.report"` (`Permissions.cs:24`), dòng khai báo trong `PermissionCatalog.cs:40`, 2 dòng gán cho `User` và `ContentCreator` trong `DefaultRolePermissions.cs` (dòng ~35, ~43).
  - `PermissionCatalogSeeder` đánh dấu `IsDeleted = true` cho permission có trong DB nhưng không còn trong `PermissionCatalog` (dòng ~68–70).
  - Snapshot `tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json` (khóa `"StoryRatingController.Report#POST {ratingId:int}/reports"`).
- Cần thêm: xóa 4 dòng trên; test khẳng định catalog không còn mã `story.rating.report`; sinh lại snapshot.
- Còn thiếu / ngoài phạm vi: dòng `role_permissions` cũ trỏ tới quyền này trong DB — seeder chỉ đánh dấu permission `IsDeleted`, không xóa dòng gán; không viết migration dọn.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/AccessControl/Permissions.cs:24`
- Modify: `src/Core/StoryPlatform.Application/Features/AccessControl/PermissionCatalog.cs:40`
- Modify: `src/Core/StoryPlatform.Application/Features/AccessControl/DefaultRolePermissions.cs` (dòng ~35 và ~43)
- Modify: `tests/StoryPlatform.UnitTests/Features/StoryRatings/StoryRatingServiceTests.cs` (thêm 1 test)
- Modify: `tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json` (sinh lại)

**Interfaces:**
- Consumes: Task 1 (không còn `[HasPermission(Permissions.Shared.StoryRatingReport)]` nào trong code).
- Produces: không.

- [ ] **Step 1: Viết test fail**

Thêm vào cuối class `StoryRatingServiceTests`:

```csharp
    [Fact]
    public void RatingReportPermission_IsRemovedFromCatalog()
    {
        Assert.Null(StoryPlatform.Application.Features.AccessControl.PermissionCatalog.Find("story.rating.report"));
        Assert.Null(typeof(StoryPlatform.Application.Features.AccessControl.Permissions.Shared).GetField("StoryRatingReport"));
    }
```

- [ ] **Step 2: Chạy test để thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RatingReportPermission_IsRemovedFromCatalog"`
Expected: FAIL.

- [ ] **Step 3: Xóa quyền**

1. `Permissions.cs`: xóa dòng `public const string StoryRatingReport = "story.rating.report";` trong `class Shared`.
2. `PermissionCatalog.cs`: xóa dòng `P(Permissions.Shared.StoryRatingReport, SharedGroup, "Báo cáo một nhận xét truyện"),`.
3. `DefaultRolePermissions.cs`: xóa 2 dòng `Permissions.Shared.StoryRatingReport,` (trong `Set(...)` của `RoleCodes.User` và `RoleCodes.ContentCreator`).

Kiểm tra không còn tham chiếu:

Run: `git grep -n "StoryRatingReport\b" -- src tests ":!*Migrations*"`
Expected: chỉ còn tên entity `StoryRatingReport` (Domain, Infrastructure, `CreatorStoryTrashPolicy`, `StoryRatingModerationService`, harness, `Wave3StoryTrashTests`, `StoryRatingModelTests`) — không còn `Permissions.Shared.StoryRatingReport`.

- [ ] **Step 4: Chạy test để thấy pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~StoryRatings|FullyQualifiedName~AccessControl"`
Expected: PASS (các test đếm `PermissionCatalog.All.Count` tự khớp vì so với chính catalog).

- [ ] **Step 5: Sinh lại snapshot quyền**

Run (PowerShell):

```powershell
$env:UPDATE_AUTHZ_SNAPSHOT = "1"; dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~EndpointAuthorizationMatrixTests"; Remove-Item Env:UPDATE_AUTHZ_SNAPSHOT
```

Run: `git diff tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json`
Expected: so với bản hiện tại (đã có 2 route `/api/v1/moderation/story-ratings`), chỉ mất khối:

```json
  "StoryRatingController.Report#POST {ratingId:int}/reports": [
    "ContentCreator",
    "User"
  ],
```

Nếu diff có thay đổi khác thì dừng lại, báo người dùng.

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~EndpointAuthorizationMatrixTests"`
Expected: PASS.

---

### Task 3: Integration test, tài liệu API và kiểm tra toàn bộ

**Việc này làm gì (nói dễ hiểu):**
Viết lại bài kiểm tra chạy qua HTTP thật cho đúng luồng hiện tại (đánh giá hiện ngay → không báo cáo được → Moderator xem và xóa), sửa tài liệu API và trang hướng dẫn test để Frontend / người test không còn thấy API báo cáo, rồi chạy build và toàn bộ test.

**Cần thêm / còn thiếu:**
- Đã có:
  - `tests/StoryPlatform.IntegrationTests/Api/StoryRatingApiTests.cs` — test `ParentRates_ModeratorDecides_LibraryCountsOnlyPublishedRatings` đang theo luồng cũ (1 sao chờ duyệt, báo cáo, claim / approve / hide) và đang sai với code hiện tại; test `RatingModeration_IsModeratorOnly` chỉ kiểm `/StoryRatingModeration/1`.
  - `docs/API_FRONTEND_ACTOR_FLOWS.md`: nhắc API báo cáo ở dòng ~3 (đếm route), ~217, ~448, bảng endpoint ~3106, mục ~3141, bảng DTO ~3977, mục DTO ~7229.
  - `docs/api/danh-gia-truyen-creator-api-test-guide.html`: API báo cáo ở Task 4 của trang (dòng ~308–340), `SEEDAPI` / `OVERRIDES` (~458–460, ~509), test Swagger (~493–494).
- Cần thêm: integration test luồng mới + kiểm quyền 2 route Moderator; gỡ API báo cáo khỏi 2 tài liệu.
- Còn thiếu / ngoài phạm vi:
  - Các test trong trang HTML về "chờ duyệt" / `LOW_RATING_WITH_TEXT` thuộc plan "đăng ngay" — nếu chưa sửa thì làm cùng lúc ở Step 4 (đã liệt kê).
  - Sơ đồ draw.io trong `Downloads` (`Seq_ReportStoryRating`, `Class_ParentStoryRating`) — cập nhật riêng nếu người dùng yêu cầu.

**Files:**
- Modify: `tests/StoryPlatform.IntegrationTests/Api/StoryRatingApiTests.cs`
- Modify: `docs/API_FRONTEND_ACTOR_FLOWS.md`
- Modify: `docs/api/danh-gia-truyen-creator-api-test-guide.html` (chỉ phần dữ liệu trong `<script>` và section `#chung`)

**Interfaces:**
- Consumes: Task 1–2; endpoint `GET /api/v1/moderation/story-ratings`, `DELETE /api/v1/moderation/story-ratings/{ratingId}` của plan "đăng ngay".
- Produces: không.

- [ ] **Step 1: Viết lại integration test**

Trong `StoryRatingApiTests.cs`, thay summary class và test `ParentRates_ModeratorDecides_LibraryCountsOnlyPublishedRatings` bằng:

```csharp
/// <summary>Đánh giá truyện Creator qua HTTP thật: phụ huynh đăng ngay → Moderator xem và xóa → thư viện.</summary>
public sealed class StoryRatingApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task ParentRatesPublishedAtOnce_ModeratorRemoves_LibraryCountsRemaining()
    {
        var creator = await factory.AddUserAsync(UserRole.ContentCreator);
        var parent = await factory.AddUserAsync(UserRole.User);
        var otherParent = await factory.AddUserAsync(UserRole.User);
        var moderator = await factory.AddUserAsync(UserRole.Moderator);
        var storyId = await SeedReadStoryAsync(creator, parent, otherParent);
        var parentClient = factory.ClientFor(parent);
        var otherClient = factory.ClientFor(otherParent);
        var url = $"/api/v1/StoryRating/story/{storyId}";

        // 5 sao, nhận xét sạch: hiện ngay, số điện thoại bị che.
        var mine = await PutDataAsync(parentClient, $"{url}/me", new { rating = 5, comment = "Bé rất thích, gọi 0912345678 nhé" });
        Assert.Equal("Published", mine.GetProperty("status").GetString());
        Assert.DoesNotContain("0912345678", mine.GetProperty("comment").GetString());

        // 1 sao kèm chữ: cũng hiện ngay, được tính điểm.
        var other = await PutDataAsync(otherClient, $"{url}/me", new { rating = 1, comment = "Kết truyện hơi vội" });
        Assert.Equal("Published", other.GetProperty("status").GetString());

        // Nhận xét có link: bị từ chối, không lưu.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await otherClient.PutAsJsonAsync($"{url}/me", new { rating = 3, comment = "Xem www.abc.vn" })).StatusCode);

        var list = await AdminApi.GetDataAsync(parentClient, url);
        Assert.Equal(2, list.GetProperty("summary").GetProperty("ratingCount").GetInt32());
        Assert.Equal(3.0, list.GetProperty("summary").GetProperty("averageRating").GetDouble());
        var raw = list.GetRawText();
        Assert.DoesNotContain(parent.Email, raw);
        Assert.DoesNotContain(parent.Username, raw);

        // API báo cáo đã bỏ.
        var otherRatingId = other.GetProperty("ratingId").GetInt32();
        Assert.Equal(HttpStatusCode.NotFound,
            (await parentClient.PostAsJsonAsync($"/api/v1/StoryRating/{otherRatingId}/reports", new { reason = "Spam" })).StatusCode);

        // Moderator xem đánh giá đang hiện của truyện rồi xóa đánh giá 1 sao.
        var moderatorClient = factory.ClientFor(moderator);
        var page = await AdminApi.GetDataAsync(moderatorClient, $"/api/v1/moderation/story-ratings?storyId={storyId}");
        Assert.Equal(2, page.GetProperty("totalCount").GetInt32());
        Assert.DoesNotContain(otherParent.Username, page.GetRawText());

        var remove = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/moderation/story-ratings/{otherRatingId}")
        {
            Content = JsonContent.Create(new { reason = "Nhận xét không phù hợp" })
        };
        Assert.Equal(HttpStatusCode.OK, (await moderatorClient.SendAsync(remove)).StatusCode);

        // Kết quả: chỉ còn đánh giá 5 sao; người bị xóa có thể viết đánh giá mới.
        var after = await AdminApi.GetDataAsync(otherClient, url);
        Assert.Equal(1, after.GetProperty("summary").GetProperty("ratingCount").GetInt32());
        Assert.Equal(5.0, after.GetProperty("summary").GetProperty("averageRating").GetDouble());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("myRating").ValueKind);

        var library = await AdminApi.GetDataAsync(parentClient, $"/api/v1/Story/community?authorUserId={creator.Id}");
        var row = Assert.Single(library.GetProperty("items").EnumerateArray().ToArray());
        Assert.Equal((5.0, 1), (row.GetProperty("averageRating").GetDouble(), row.GetProperty("ratingCount").GetInt32()));

        var creatorView = await AdminApi.GetDataAsync(factory.ClientFor(creator), $"/api/v1/creator/stories/{storyId}/ratings");
        Assert.Equal(1, creatorView.GetProperty("ratings").GetProperty("totalCount").GetInt32());
    }
```

Thay test `RatingModeration_IsModeratorOnly` bằng:

```csharp
    [Fact]
    public async Task RatingModeration_IsModeratorOnly()
    {
        foreach (var role in new[] { UserRole.User, UserRole.ContentCreator, UserRole.Administrator })
        {
            var client = await factory.ClientForNewUserAsync(role);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/StoryRatingModeration/1")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/moderation/story-ratings")).StatusCode);
            var remove = new HttpRequestMessage(HttpMethod.Delete, "/api/v1/moderation/story-ratings/1")
            {
                Content = JsonContent.Create(new { reason = "x" })
            };
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(remove)).StatusCode);
        }
    }
```

`OnlyParentsWhoseChildReadTheStory_CanRate`, `PutDataAsync`, `SeedReadStoryAsync` giữ nguyên.

- [ ] **Step 2: Chạy integration test**

Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~StoryRatingApiTests"`
Expected: PASS. Nếu môi trường integration test (DB test) không dựng được, ghi rõ trong báo cáo là chưa chạy được — không đánh dấu hoàn thành bước này.

- [ ] **Step 3: Cập nhật `docs/API_FRONTEND_ACTOR_FLOWS.md`**

1. Dòng ~3 (ghi chú 2026-11-12): thêm câu cuối `Từ 2026-12-11 đã bỏ POST /StoryRating/{ratingId}/reports (controller StoryRating còn 4 route).`
2. Dòng ~217: xóa câu `Báo cáo đánh giá của người khác: POST /StoryRating/{ratingId}/reports { reason, note? } (409 đã báo cáo, 400 tự báo cáo hoặc đánh giá không hiện).`
3. Dòng ~448: xóa câu `báo cáo nhận xét sai phạm qua POST /StoryRating/{ratingId}/reports.` và thay bằng `nhận xét sai phạm do Moderator tự xem và xóa.`
4. Bảng endpoint (~3106): xóa dòng `| [POST /api/v1/StoryRating/{ratingId}/reports](#ep-storyrating-report-post) | ... |`.
5. Xóa cả mục `#### POST /api/v1/StoryRating/{ratingId}/reports` (~3141, tới trước tiêu đề endpoint kế tiếp) cùng thẻ `<a id="ep-storyrating-report-post">` phía trên nếu có.
6. Bảng DTO: xóa dòng `ReportStoryRatingRequestDto` (~3977) và dòng `StoryRatingReportResultDto` (~4016); xóa mục DTO `<a id="dto-reportstoryratingrequestdto"></a>` (~7229) và mục `<a id="dto-storyratingreportresultdto"></a>`, mỗi mục tới trước thẻ `<a id="dto-...">` kế tiếp.
7. Giữ mục `reports` trong chi tiết mục kiểm duyệt (~7917) — vẫn trả báo cáo cũ.

Run: `git grep -n "reports\b" -- docs/API_FRONTEND_ACTOR_FLOWS.md`
Expected: không còn dòng nào nói tới `POST /StoryRating/{ratingId}/reports` hoặc `ReportStoryRatingRequestDto`.

- [ ] **Step 4: Cập nhật `docs/api/danh-gia-truyen-creator-api-test-guide.html`**

Chỉ sửa dữ liệu trong `<script>` (tới dòng `HẾT PHẦN DỮ LIỆU`) và section `#chung`, không sửa engine (CLAUDE.md mục 13):

1. Task 4 của trang (`id: "t4"`): đổi `title` thành `"Task 4 — API Creator xem đánh giá"`, bỏ các bước trong `flow` nói về `POST reports`, xóa nguyên object API `{ m: "POST", p: "/api/v1/StoryRating/{ratingId}/reports", ... }` (dòng ~317–340). Thêm vào `apis` của t4 một API kiểm tra thủ công:

```js
  { m: "POST", p: "/api/v1/StoryRating/{ratingId}/reports", role: "User",
    what: "Đã bỏ từ 2026-12-11: phụ huynh không báo cáo đánh giá nữa, Moderator tự xem và xóa.",
    tests: [
      ["neg", "Gọi API báo cáo đã bỏ", "404 (route không còn)", `Đăng nhập ${P2}. POST /api/v1/StoryRating/1/reports với { "reason": "Spam" }`]
    ] },
```

2. `SEEDAPI` / `OVERRIDES`: xóa object `POST /api/v1/StoryRating/2/reports` (dòng ~458–460) và khóa `["/reports", ...]` (dòng ~509).
3. Test Swagger (dòng ~493–494): đổi "Nhóm StoryRating (5 route: ...)" thành 4 route (bỏ `POST {ratingId}/reports`), nhóm StoryRatingModeration thành 5 route (thêm `GET /api/v1/moderation/story-ratings`, `DELETE /api/v1/moderation/story-ratings/{ratingId}`); xóa test "Schema report dùng chuỗi enum".
4. Nếu trang vẫn còn test kỳ vọng `PendingModeration` / `LOW_RATING_WITH_TEXT` khi phụ huynh gửi đánh giá (Task 2–3 và dòng ~412 của trang), sửa theo hành vi hiện tại: link / từ cấm → `400 "Nhận xét có đường link hoặc từ ngữ không phù hợp. Bạn sửa lại giúp nhé."`; 1–2 sao kèm chữ → `200; status Published`; sửa đánh giá đang chờ / bị ẩn → `200; status Published`.

Sau khi sửa: mở file trong trình duyệt, kiểm không có lỗi console, số API / test case hiển thị khớp, và request dựng ra cho test "Gọi API báo cáo đã bỏ" đúng tài khoản `parent_demo2`, URL `POST /api/v1/StoryRating/1/reports`.

- [ ] **Step 5: Build và chạy toàn bộ unit test**

Run: `dotnet build`
Expected: Build succeeded, 0 error.

Run: `dotnet test tests/StoryPlatform.UnitTests`
Expected: PASS.

- [ ] **Step 6: Kiểm tra diff cuối**

Run: `git status --short` và `git diff --stat`
Expected: ngoài 12 file của plan "đăng ngay" (chưa commit), chỉ thêm các file trong plan này; file `StoryRatingReportTests.cs` hiện trạng thái `D`.
