# Đánh giá truyện đăng ngay + Moderator tự xóa — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Đánh giá của phụ huynh (mọi số sao, kể cả 1–2 sao có chữ) được đăng ngay, không còn chờ Moderator duyệt; Moderator có trang xem các đánh giá đang hiện và tự xóa đánh giá không phù hợp kèm lý do.

**Architecture:** Sửa trong module `Features/StoryRatings` hiện có (Clean Architecture: `StoryPlatform.Application` + `StoryPlatform.Api`). `StoryRatingScreening` chỉ còn che thông tin cá nhân và chặn link / từ cấm (trả 400, không đưa vào hàng kiểm duyệt). `StoryRatingService.UpsertMineAsync` luôn lưu `Published`. Thêm 2 method vào `StoryRatingModerationService` và 2 action vào `StoryRatingModerationController` (route tuyệt đối `/api/v1/moderation/story-ratings`). Không đổi schema DB, không thêm file mới ngoài plan này.

**Tech Stack:** .NET / ASP.NET Core, EF Core qua `IUnitOfWork` / `IGenericRepository<T>`, xUnit + Moq (`StoryRatingHarness` giữ dữ liệu trong `List<T>`).

**Spec:** Không có file spec riêng. Thiết kế đã chốt với người dùng ngày 2026-12-11 qua 2 sequence diagram trong `C:\Users\Admin\Downloads`: `Untitled Diagram-Seq_RateStory.drawio.html` (đăng ngay) và `Untitled Diagram-Seq_ModeratorDeleteStoryRating.drawio.html` (Moderator xem + xóa). Thiết kế gốc cũ: `docs/superpowers/specs/2026-11-12-danh-gia-truyen-creator-design.md` (mục lọc `LOW_RATING_WITH_TEXT` bị thay thế bởi plan này).

## Global Constraints

- Không bỏ lớp bảo vệ: link và từ cấm vẫn bị chặn (trả 400), thông tin cá nhân vẫn bị che bằng `ModeratorTextMasker`.
- Không đổi schema DB / migration; dùng các cột có sẵn của `story_ratings`, `story_rating_reports`, `moderation_items`.
- Luồng báo cáo (`POST /api/v1/StoryRating/{ratingId}/reports`) và luồng xử lý mục kiểm duyệt (`StoryRatingModerationController` approve / hide) giữ nguyên.
- Quyền Moderator: `Permissions.Moderation.RatingModerate`, `AccessMode.Read`, câu từ chối giữ nguyên: `"Chỉ kiểm duyệt viên đang hoạt động mới kiểm duyệt được đánh giá."`. Administrator không có quyền này.
- Câu chặn nhận xét mới: `"Nhận xét có đường link hoặc từ ngữ không phù hợp. Bạn sửa lại giúp nhé."`.
- Lý do xóa: bắt buộc, tối đa `StoryRatingRules.MaxHiddenReasonLength` (1000) ký tự.
- Working tree đang có thay đổi chưa commit của việc khác (badge management: `Permissions.cs`, `PermissionCatalog.cs`, `NotificationGroups.cs`, …). Plan này không đụng các file đó; không reset / stash / commit chúng.
- Lệnh test: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~StoryRatings"`.

---

### Task 1: Đánh giá được đăng ngay, chỉ chặn link và từ cấm

**Việc này làm gì (nói dễ hiểu):**
Hiện nay phụ huynh chấm 1–2 sao kèm nhận xét, hoặc nhận xét có link / từ tục, thì đánh giá bị giữ lại chờ Moderator duyệt. Sau task này, mọi đánh giá hợp lệ đều hiện ngay cho phụ huynh khác. Nhận xét có link hoặc từ tục không bị giữ nữa mà bị từ chối ngay, phụ huynh sửa lại rồi gửi. Sửa một đánh giá đang chờ hoặc đã bị ẩn cũng đăng ngay như đánh giá mới.

**Cần thêm / còn thiếu:**
- Đã có: `PUT /api/v1/StoryRating/story/{storyId}/me`, `StoryRatingService.UpsertMineAsync`, `StoryRatingScreening.Screen` (che số điện thoại / email, phát hiện link và từ cấm), thông báo `StoryRatingPublished` cho tác giả, audit `StoryRatingCreated` / `StoryRatingUpdated`.
- Cần thêm:
  - `Screen` bỏ quy tắc "1–2 sao có chữ"; kết quả đổi `NeedsModeration` → `IsBlocked`; `Version` lên `story-rating-rules-v2`.
  - `UpsertMineAsync` trả 400 khi `IsBlocked`, luôn lưu `Published`, không tạo `ModerationItem` khi đánh giá.
  - Báo tác giả khi đánh giá chuyển sang hiện lần đầu (mới, hoặc trước đó đang chờ / bị ẩn).
- Còn thiếu / ngoài phạm vi:
  - Đánh giá cũ đang `PendingModeration` trong DB vẫn nằm trong hàng kiểm duyệt; Moderator xử lý bằng approve / hide như cũ (không viết script dọn dữ liệu).
  - Frontend: bỏ dòng "đang chờ duyệt" khi gửi đánh giá và hiện câu lỗi 400 mới — việc của repo Frontend.
  - Mã `RATING_REQUIRES_READING` chưa có câu tiếng Việt trong `UserFacingMessages` — không đổi trong plan này.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/StoryRatings/StoryRatingScreening.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/StoryRatings/Services/StoryRatingService.cs` (`UpsertMineAsync`, khoảng dòng 61–163)
- Modify: `src/Core/StoryPlatform.Application/Features/StoryRatings/DTOs/StoryRatingModerationDtos.cs:26` (comment `ScreeningReasonCode`)
- Test: `tests/StoryPlatform.UnitTests/Features/StoryRatings/StoryRatingScreeningTests.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/StoryRatings/StoryRatingServiceTests.cs`

**Interfaces:**
- Consumes: không.
- Produces:
  - `public sealed record StoryRatingScreeningResult(string? Comment, bool IsBlocked, string ReasonCode);`
  - `public static StoryRatingScreeningResult StoryRatingScreening.Screen(string? comment)` (bỏ tham số `rating`).
  - Hằng số còn lại: `Version = "story-rating-rules-v2"`, `Clean`, `Link`, `BlockedTerm`. Xóa `LowRatingWithText`, `LowRatingThreshold`.

- [ ] **Step 1: Sửa test của `StoryRatingScreening` cho hành vi mới**

Trong `StoryRatingScreeningTests.cs`:

1. Đổi mọi lời gọi `StoryRatingScreening.Screen(<số>, <comment>)` thành `StoryRatingScreening.Screen(<comment>)` (các dòng 16, 24, 32, 47, 60, 69).
2. Đổi mọi `result.NeedsModeration` thành `result.IsBlocked` (các dòng 34, 49, 62, 71).
3. Đổi tên hai test `Links_WaitForModerator` → `Links_AreBlocked` và `BlockedTerms_WaitForModerator_CaseAndUnicodeFormInsensitive` → `BlockedTerms_AreBlocked_CaseAndUnicodeFormInsensitive` (thân test giữ nguyên sau bước 1–2).
4. Thay hai test `LowRatingWithText_WaitsForModerator` và `LinkIsReportedBeforeLowRating` (dòng 74–90) bằng:

```csharp
    [Fact]
    public void CriticalTextWithoutLinkOrBlockedTerm_IsClean()
    {
        var result = StoryRatingScreening.Screen("Kết truyện hơi vội");

        Assert.False(result.IsBlocked);
        Assert.Equal(StoryRatingScreening.Clean, result.ReasonCode);
        Assert.Equal("Kết truyện hơi vội", result.Comment);
    }

    [Fact]
    public void ScreeningVersion_IsV2()
    {
        Assert.Equal("story-rating-rules-v2", StoryRatingScreening.Version);
    }
```

- [ ] **Step 2: Sửa test của `UpsertMineAsync` cho hành vi mới**

Trong `StoryRatingServiceTests.cs`, thay test `Upsert_LowRatingWithText_WaitsForModerator_WithOneScreeningItem` (dòng 35–55) và `Upsert_EditingHiddenRating_GoesBackToModeration_EvenWhenClean` (dòng 57–68) bằng:

```csharp
    [Fact]
    public async Task Upsert_LowRatingWithText_IsPublishedImmediately_WithoutModerationItem()
    {
        var created = await Upsert(ParentId, 2, "Kết truyện hơi vội");

        Assert.Equal("Published", created.Status);
        Assert.Equal(StoryRatingStatus.Published, Assert.Single(_h.Ratings).Status);
        Assert.Empty(_h.Items);
        var sent = Assert.Single(_h.Sent);
        Assert.Equal((CreatorId, NotificationType.StoryRatingPublished), (sent.Recipient, sent.Type));
    }

    [Fact]
    public async Task Upsert_EditingHiddenRating_IsPublishedAgain_AndNotifiesCreator()
    {
        _h.AddRating(1, ParentId, 1, StoryRatingStatus.Hidden, "cũ", hiddenReason: "Công kích");

        var edited = await Upsert(ParentId, 5, "Xin lỗi tác giả, truyện hay");

        Assert.Equal("Published", edited.Status);
        Assert.Null(edited.HiddenReason);
        Assert.Empty(_h.Items);
        var sent = Assert.Single(_h.Sent);
        Assert.Equal((CreatorId, NotificationType.StoryRatingPublished), (sent.Recipient, sent.Type));
    }

    [Theory]
    [InlineData("Xem thêm tại www.abc.vn nhé")]
    [InlineData("Truyện như shit")]
    public async Task Upsert_CommentWithLinkOrBlockedTerm_IsBadRequest_AndSavesNothing(string comment)
    {
        var error = await Assert.ThrowsAsync<BadRequestException>(() => Upsert(ParentId, 5, comment));

        Assert.Equal("Nhận xét có đường link hoặc từ ngữ không phù hợp. Bạn sửa lại giúp nhé.", error.Message);
        Assert.Empty(_h.Ratings);
        Assert.Empty(_h.Items);
        Assert.Empty(_h.Sent);
    }
```

- [ ] **Step 3: Chạy test để thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~StoryRatings"`
Expected: build FAIL (`Screen` không nhận 1 tham số, `IsBlocked` không tồn tại).

- [ ] **Step 4: Sửa `StoryRatingScreening.cs`**

Thay record và phần đầu class:

```csharp
/// <summary>Kết quả lọc nhận xét: chữ đã che thông tin cá nhân; IsBlocked = có link hoặc từ cấm (trả 400, không lưu).</summary>
public sealed record StoryRatingScreeningResult(string? Comment, bool IsBlocked, string ReasonCode);
```

Trong class, đổi `Version` và xóa hai hằng `LowRatingWithText`, `LowRatingThreshold`:

```csharp
    public const string Version = "story-rating-rules-v2";
    public const string Clean = "CLEAN";
    public const string Link = "LINK";
    public const string BlockedTerm = "BLOCKED_TERM";
```

Thay toàn bộ method `Screen`:

```csharp
    public static StoryRatingScreeningResult Screen(string? comment)
    {
        var trimmed = comment?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return new StoryRatingScreeningResult(null, false, Clean);
        }

        var masked = ModeratorTextMasker.Mask(trimmed.Normalize(NormalizationForm.FormC), null)!;
        if (LinkPattern().IsMatch(masked))
        {
            return new StoryRatingScreeningResult(masked, true, Link);
        }

        return BlockedPatterns.Any(pattern => pattern.IsMatch(masked))
            ? new StoryRatingScreeningResult(masked, true, BlockedTerm)
            : new StoryRatingScreeningResult(masked, false, Clean);
    }
```

- [ ] **Step 5: Sửa `StoryRatingService.UpsertMineAsync`**

Thêm hằng cạnh `CommentTooLong`:

```csharp
    private const string CommentBlocked = "Nhận xét có đường link hoặc từ ngữ không phù hợp. Bạn sửa lại giúp nhé.";
```

Thay đoạn từ `var screening = StoryRatingScreening.Screen(...)` tới hết method (trước `public async Task<bool> DeleteMineAsync`) bằng:

```csharp
        var screening = StoryRatingScreening.Screen(request.Comment);
        if (screening.IsBlocked)
        {
            throw new BadRequestException(CommentBlocked);
        }

        if (screening.Comment?.Length > StoryRatingRules.MaxCommentLength)
        {
            // Nhãn che số điện thoại dài hơn số gốc.
            throw new BadRequestException(CommentTooLong);
        }

        var repository = _unitOfWork.Repository<StoryRating>();
        StoryRating rating;
        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var existing = await FindMineAsync(parent.Id, story.Id, cancellationToken);
            var before = existing?.Status;
            rating = existing ?? new StoryRating { StoryId = story.Id, ReviewerUserId = parent.Id };
            rating.Rating = request.Rating;
            rating.Comment = screening.Comment;
            rating.HiddenReason = null;
            // Đăng ngay, kể cả 1–2 sao có chữ; Moderator xem sau và tự xóa nếu cần.
            rating.Status = StoryRatingStatus.Published;

            if (existing == null)
            {
                await repository.AddAsync(rating, cancellationToken);
            }
            else
            {
                repository.Update(rating);
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);

            if (before != StoryRatingStatus.Published)
            {
                await NotifyCreatorAsync(story.AuthorUserId, rating, cancellationToken);
            }

            await _audit.LogAsync(
                parent.Id,
                existing == null ? "StoryRatingCreated" : "StoryRatingUpdated",
                nameof(StoryRating),
                rating.Id,
                beforeState: before == null ? null : new { status = before.ToString() },
                afterState: new
                {
                    status = rating.Status.ToString(),
                    rating = rating.Rating,
                    screening = screening.ReasonCode,
                    screeningVersion = StoryRatingScreening.Version
                },
                cancellationToken: cancellationToken);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }

        if (_activityPublisher != null)
        {
            await _activityPublisher.PublishToAuthenticatedAsync(
                new RealtimeActivityEvent(RealtimeTopics.CommunityLibrary, "rating_updated", rating.Id, storyId, null, parentUserId),
                cancellationToken);
        }

        return MapMine(rating, parent);
    }
```

`EnsureOpenItemAsync`, `SourceScreening`, `SourceReport` giữ nguyên (luồng báo cáo và `StoryRatingModerationService.ReadFlags` vẫn dùng).

- [ ] **Step 6: Cập nhật comment DTO**

`StoryRatingModerationDtos.cs:26`, đổi comment thành:

```csharp
    /// <summary>LINK, BLOCKED_TERM hoặc LOW_RATING_WITH_TEXT (chỉ còn ở mục cũ tạo trước rules-v2) khi HoldSource = Screening.</summary>
```

- [ ] **Step 7: Chạy test để thấy pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~StoryRatings"`
Expected: PASS toàn bộ (gồm `StoryRatingReportTests`, `StoryRatingModerationServiceTests` không đổi).

---

### Task 2: Moderator xem danh sách đánh giá đang hiện

**Việc này làm gì (nói dễ hiểu):**
Vì đánh giá không còn qua duyệt trước, Moderator cần một trang xem các đánh giá đang hiện để tự phát hiện đánh giá không phù hợp. Trang có lọc theo truyện và theo số sao, mới nhất lên đầu, và cho biết mỗi đánh giá đang có bao nhiêu báo cáo chưa xử lý.

**Cần thêm / còn thiếu:**
- Đã có: `StoryRatingModerationController` (quyền `RatingModerate`), `StoryRatingModerationService` với `IAccessPolicy`, `StoryRatingRules.FormatReviewerName`, `PagedResult<T>`, `IGenericRepository<T>.GetPagedAsync`.
- Cần thêm:
  - `GET /api/v1/moderation/story-ratings?storyId&rating&pageIndex&pageSize`.
  - DTO `ModeratorStoryRatingQueryDto`, `ModeratorStoryRatingDto`.
  - `IStoryRatingModerationService.ListPublishedAsync` + cài đặt; 400 khi lọc số sao ngoài 1–5.
  - Helper `RequireModeratorAsync` dùng chung với `LoadClaimedAsync`.
- Còn thiếu / ngoài phạm vi:
  - Tìm theo chữ trong nhận xét — chưa làm (hỏi người dùng nếu cần).
  - Màn hình Frontend cho Moderator — repo Frontend.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/StoryRatings/DTOs/StoryRatingModerationDtos.cs` (thêm 2 class cuối file)
- Modify: `src/Core/StoryPlatform.Application/Features/StoryRatings/Interfaces/IStoryRatingModerationService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/StoryRatings/Services/StoryRatingModerationService.cs`
- Modify: `src/Core/StoryPlatform.Api/Controllers/StoryRatingModerationController.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/StoryRatings/StoryRatingModerationServiceTests.cs`

**Interfaces:**
- Consumes: không (độc lập với Task 1).
- Produces:
  - `Task<PagedResult<ModeratorStoryRatingDto>> ListPublishedAsync(int actorUserId, ModeratorStoryRatingQueryDto query, CancellationToken cancellationToken = default);`
  - `private Task<UserAccount> RequireModeratorAsync(int actorUserId, CancellationToken cancellationToken)` trong `StoryRatingModerationService` (Task 3 dùng).

- [ ] **Step 1: Viết test fail**

Thêm vào cuối class `StoryRatingModerationServiceTests` (trước dấu `}` cuối):

```csharp
    [Fact]
    public async Task ListPublished_ShowsOnlyVisibleRatings_NewestFirst_WithOpenReportCount()
    {
        _h.AddRating(1, ParentId, 5, StoryRatingStatus.Published, "Hay").CreatedAt = DateTime.UtcNow.AddDays(-2);
        _h.AddRating(2, OtherParentId, 1, StoryRatingStatus.Published, "Chán").CreatedAt = DateTime.UtcNow.AddDays(-1);
        _h.AddRating(3, StrangerParentId, 2, StoryRatingStatus.Hidden, "Đã ẩn");
        _h.AddRating(4, ParentId, 4, StoryRatingStatus.Published, "Đã xóa", storyId: FamilyStoryId).IsDeleted = true;
        var item = _h.AddOpenItem(50, 2, OtherParentId, "Report");
        _h.AddReport(1, 2, ParentId, item.Id);

        var page = await _h.ModerationService().ListPublishedAsync(ModeratorId, new ModeratorStoryRatingQueryDto());

        Assert.Equal(2, page.TotalCount);
        Assert.Equal(new[] { 2, 1 }, page.Items.Select(rating => rating.RatingId));
        var first = page.Items[0];
        Assert.Equal((1, "Cá heo tốt bụng", "Phụ huynh M***", "Chán"),
            (first.OpenReportCount, first.StoryTitle, first.ReviewerName, first.Comment));
        Assert.Equal(0, page.Items[1].OpenReportCount);
    }

    [Fact]
    public async Task ListPublished_FiltersByStoryAndStars()
    {
        _h.AddRating(1, ParentId, 5, StoryRatingStatus.Published, "Hay");
        _h.AddRating(2, OtherParentId, 1, StoryRatingStatus.Published, "Chán");

        var page = await _h.ModerationService().ListPublishedAsync(
            ModeratorId, new ModeratorStoryRatingQueryDto { StoryId = PublicStoryId, Rating = 1 });

        Assert.Equal(2, Assert.Single(page.Items).RatingId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public async Task ListPublished_StarsFilterOutOfRange_IsBadRequest(int stars)
    {
        await Assert.ThrowsAsync<BadRequestException>(() =>
            _h.ModerationService().ListPublishedAsync(ModeratorId, new ModeratorStoryRatingQueryDto { Rating = stars }));
    }

    [Fact]
    public async Task ListPublished_Administrator_IsForbidden()
    {
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            _h.ModerationService().ListPublishedAsync(AdminId, new ModeratorStoryRatingQueryDto()));
    }
```

- [ ] **Step 2: Chạy test để thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~StoryRatingModerationServiceTests"`
Expected: build FAIL (`ModeratorStoryRatingQueryDto`, `ListPublishedAsync` chưa có).

- [ ] **Step 3: Thêm DTO**

Cuối `StoryRatingModerationDtos.cs`:

```csharp
/// <summary>Lọc danh sách đánh giá đang hiện cho Moderator; PageSize bị giới hạn 1–50.</summary>
public class ModeratorStoryRatingQueryDto
{
    public int? StoryId { get; set; }

    /// <summary>Lọc theo số sao 1–5; bỏ trống = mọi số sao.</summary>
    public int? Rating { get; set; }

    public int PageIndex { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

/// <summary>Một đánh giá đang hiện trong trang Moderator; tên người viết chỉ hiện chữ cái đầu.</summary>
public class ModeratorStoryRatingDto
{
    public int RatingId { get; set; }
    public int StoryId { get; set; }
    public string? StoryTitle { get; set; }
    public string ReviewerName { get; set; } = string.Empty;
    public int Rating { get; set; }
    public string? Comment { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Số báo cáo đang mở của đánh giá này.</summary>
    public int OpenReportCount { get; set; }
}
```

- [ ] **Step 4: Thêm vào interface**

`IStoryRatingModerationService.cs`, thêm `using StoryPlatform.Application.Common.Models;` ở đầu file và method trong interface:

```csharp
    Task<PagedResult<ModeratorStoryRatingDto>> ListPublishedAsync(
        int actorUserId, ModeratorStoryRatingQueryDto query, CancellationToken cancellationToken = default);
```

- [ ] **Step 5: Cài đặt trong service**

`StoryRatingModerationService.cs`: thêm `using StoryPlatform.Application.Common.Models;`. Thêm helper và method (đặt sau `HideAsync`):

```csharp
    public async Task<PagedResult<ModeratorStoryRatingDto>> ListPublishedAsync(
        int actorUserId, ModeratorStoryRatingQueryDto query, CancellationToken cancellationToken = default)
    {
        await RequireModeratorAsync(actorUserId, cancellationToken);
        var stars = query.Rating;
        if (stars is < StoryRatingRules.MinRating or > StoryRatingRules.MaxRating)
        {
            throw new BadRequestException("Số sao phải từ 1 đến 5.");
        }

        var storyId = query.StoryId;
        var pageIndex = Math.Max(query.PageIndex, 1);
        var pageSize = Math.Clamp(query.PageSize, 1, 50);
        var (rows, total) = await _unitOfWork.Repository<StoryRating>().GetPagedAsync(
            pageIndex, pageSize,
            rating => rating.Status == StoryRatingStatus.Published && !rating.IsDeleted
                      && (storyId == null || rating.StoryId == storyId)
                      && (stars == null || rating.Rating == stars),
            source => source.OrderByDescending(rating => rating.UpdatedAt ?? rating.CreatedAt).ThenByDescending(rating => rating.Id),
            cancellationToken: cancellationToken);

        var storyIds = rows.Select(rating => rating.StoryId).Distinct().ToList();
        var reviewerIds = rows.Select(rating => rating.ReviewerUserId).Distinct().ToList();
        var ratingIds = rows.Select(rating => rating.Id).ToList();
        var stories = (await _unitOfWork.Repository<Story>().FindAsync(
            story => storyIds.Contains(story.Id), cancellationToken: cancellationToken)).ToDictionary(story => story.Id);
        var reviewers = (await _unitOfWork.Repository<UserAccount>().FindAsync(
            user => reviewerIds.Contains(user.Id), cancellationToken: cancellationToken)).ToDictionary(user => user.Id);
        var openReports = await _unitOfWork.Repository<StoryRatingReport>().FindAsync(
            report => ratingIds.Contains(report.StoryRatingId) && report.Status == StoryRatingReportStatus.Open && !report.IsDeleted,
            cancellationToken: cancellationToken);

        var items = rows.Select(rating => new ModeratorStoryRatingDto
        {
            RatingId = rating.Id,
            StoryId = rating.StoryId,
            StoryTitle = stories.GetValueOrDefault(rating.StoryId)?.Title,
            ReviewerName = StoryRatingRules.FormatReviewerName(reviewers.GetValueOrDefault(rating.ReviewerUserId)),
            Rating = rating.Rating,
            Comment = rating.Comment,
            CreatedAt = rating.CreatedAt,
            UpdatedAt = rating.UpdatedAt,
            OpenReportCount = openReports.Count(report => report.StoryRatingId == rating.Id)
        }).ToList();
        return new PagedResult<ModeratorStoryRatingDto>(items, total, pageIndex, pageSize);
    }

    private Task<UserAccount> RequireModeratorAsync(int actorUserId, CancellationToken cancellationToken) =>
        _accessPolicy.EnsureAsync(
            actorUserId, Permissions.Moderation.RatingModerate, mode: AccessMode.Read,
            deniedMessage: "Chỉ kiểm duyệt viên đang hoạt động mới kiểm duyệt được đánh giá.",
            cancellationToken: cancellationToken);
```

Trong `LoadClaimedAsync`, thay khối `var actor = await _accessPolicy.EnsureAsync(...)` bằng:

```csharp
        var actor = await RequireModeratorAsync(actorUserId, cancellationToken);
```

- [ ] **Step 6: Thêm action vào controller**

`StoryRatingModerationController.cs`, thêm sau action `Hide`:

```csharp
    /// <summary>Đánh giá đang hiện (mới nhất trước), lọc theo truyện / số sao, kèm số báo cáo đang mở.</summary>
    [HttpGet("/api/v1/moderation/story-ratings")]
    public async Task<ActionResult<ApiResponse<PagedResult<ModeratorStoryRatingDto>>>> ListPublished(
        [FromQuery] ModeratorStoryRatingQueryDto query, CancellationToken cancellationToken)
    {
        var result = await _moderationService.ListPublishedAsync(GetCurrentUserId(), query, cancellationToken);
        return HandleResult(result, "Lấy danh sách đánh giá thành công.");
    }
```

- [ ] **Step 7: Chạy test để thấy pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~StoryRatings"`
Expected: PASS.

---

### Task 3: Moderator xóa đánh giá kèm lý do

**Việc này làm gì (nói dễ hiểu):**
Khi thấy một đánh giá không phù hợp trong danh sách, Moderator xóa nó và ghi lý do. Đánh giá biến mất khỏi trang truyện, các báo cáo đang mở về đánh giá đó được đóng lại, phụ huynh đã viết nhận được thông báo kèm lý do. Phụ huynh vẫn có thể viết đánh giá mới.

**Cần thêm / còn thiếu:**
- Đã có: xóa mềm (`IsDeleted`), cột `HiddenReason`, `ModeratedByUserId`, `ModeratedAt`; thông báo `StoryRatingModerated`; audit; `IRealtimeActivityPublisher`.
- Cần thêm:
  - `DELETE /api/v1/moderation/story-ratings/{ratingId}` body `{ reason }`.
  - DTO `RemoveStoryRatingRequestDto`, `StoryRatingRemovalResultDto`; hằng `DecisionRemoved = "Removed"`, `RemovedClosedReason = "RemovedByModerator"`.
  - Đóng mục kiểm duyệt đang mở (Pending / Claimed) và báo cáo đang mở của đánh giá; audit `StoryRatingRemovedByModerator`.
  - Lỗi: 400 thiếu lý do / quá 1000 ký tự; 404 không tìm thấy hoặc đã xóa; 403 không phải Moderator đang hoạt động.
- Còn thiếu / ngoài phạm vi:
  - Frontend hiện thông báo `StoryRatingModerated` với `decision = "Removed"` — repo Frontend cần thêm câu hiển thị.
  - Khôi phục đánh giá đã xóa — không làm.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/StoryRatings/DTOs/StoryRatingModerationDtos.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/StoryRatings/Interfaces/IStoryRatingModerationService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/StoryRatings/Services/StoryRatingModerationService.cs`
- Modify: `src/Core/StoryPlatform.Api/Controllers/StoryRatingModerationController.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/StoryRatings/StoryRatingModerationServiceTests.cs`

**Interfaces:**
- Consumes: `RequireModeratorAsync(int actorUserId, CancellationToken)` từ Task 2.
- Produces: `Task<StoryRatingRemovalResultDto> RemoveAsync(int actorUserId, int ratingId, RemoveStoryRatingRequestDto request, CancellationToken cancellationToken = default);`

- [ ] **Step 1: Viết test fail**

Thêm vào cuối class `StoryRatingModerationServiceTests`:

```csharp
    [Fact]
    public async Task Remove_ReportedRating_SoftDeletes_ClosesReportsAndItem_NotifiesReviewer()
    {
        var item = ReportedRatingClaimedByModerator();

        var result = await _h.ModerationService().RemoveAsync(
            ModeratorId, 1, new RemoveStoryRatingRequestDto { Reason = "  Công kích tác giả  " });

        var rating = _h.Ratings[0];
        Assert.True(rating.IsDeleted);
        Assert.Equal(("Công kích tác giả", ModeratorId), (rating.HiddenReason, rating.ModeratedByUserId));
        Assert.Equal(StoryRatingReportStatus.Hidden, _h.Reports[0].Status);
        Assert.NotNull(_h.Reports[0].ResolvedAt);
        Assert.Equal((ModerationItemStatus.Rejected, "RemovedByModerator", 1), (item.Status, item.ClosedReason, item.RowVersion));
        Assert.Equal((1, 1), (result.RatingId, result.ClosedReportCount));
        var sent = Assert.Single(_h.Sent);
        Assert.Equal((ParentId, NotificationType.StoryRatingModerated), (sent.Recipient, sent.Type));
        Assert.Contains("\"decision\":\"Removed\"", sent.Payload);
    }

    [Fact]
    public async Task Remove_PublishedRatingWithoutReports_SoftDeletes()
    {
        _h.AddRating(1, ParentId, 1, StoryRatingStatus.Published, "Chán");

        var result = await _h.ModerationService().RemoveAsync(ModeratorId, 1, new RemoveStoryRatingRequestDto { Reason = "Spam" });

        Assert.True(_h.Ratings[0].IsDeleted);
        Assert.Equal(0, result.ClosedReportCount);
        Assert.Empty(_h.Items);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Remove_WithoutReason_IsBadRequest(string reason)
    {
        _h.AddRating(1, ParentId, 1, StoryRatingStatus.Published, "Chán");

        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            _h.ModerationService().RemoveAsync(ModeratorId, 1, new RemoveStoryRatingRequestDto { Reason = reason }));

        Assert.Equal("Lý do xóa đánh giá là bắt buộc.", error.Message);
        Assert.False(_h.Ratings[0].IsDeleted);
    }

    [Fact]
    public async Task Remove_ReasonOver1000Chars_IsBadRequest()
    {
        _h.AddRating(1, ParentId, 1, StoryRatingStatus.Published, "Chán");

        await Assert.ThrowsAsync<BadRequestException>(() =>
            _h.ModerationService().RemoveAsync(ModeratorId, 1, new RemoveStoryRatingRequestDto { Reason = new string('a', 1001) }));
    }

    [Fact]
    public async Task Remove_MissingOrDeletedRating_IsNotFound()
    {
        _h.AddRating(1, ParentId, 1, StoryRatingStatus.Published, "Chán").IsDeleted = true;

        await Assert.ThrowsAsync<NotFoundException>(() =>
            _h.ModerationService().RemoveAsync(ModeratorId, 1, new RemoveStoryRatingRequestDto { Reason = "Spam" }));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            _h.ModerationService().RemoveAsync(ModeratorId, 99, new RemoveStoryRatingRequestDto { Reason = "Spam" }));
    }

    [Fact]
    public async Task Remove_Administrator_IsForbidden()
    {
        _h.AddRating(1, ParentId, 1, StoryRatingStatus.Published, "Chán");

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            _h.ModerationService().RemoveAsync(AdminId, 1, new RemoveStoryRatingRequestDto { Reason = "Spam" }));
        Assert.False(_h.Ratings[0].IsDeleted);
    }
```

- [ ] **Step 2: Chạy test để thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~StoryRatingModerationServiceTests"`
Expected: build FAIL (`RemoveStoryRatingRequestDto`, `RemoveAsync` chưa có).

- [ ] **Step 3: Thêm DTO**

Cuối `StoryRatingModerationDtos.cs`:

```csharp
public class RemoveStoryRatingRequestDto
{
    /// <summary>Bắt buộc, tối đa 1000 ký tự; người viết đánh giá đọc được lý do này.</summary>
    public string Reason { get; set; } = string.Empty;
}

public class StoryRatingRemovalResultDto
{
    public int RatingId { get; set; }
    public DateTime RemovedAt { get; set; }

    /// <summary>Số báo cáo đang mở được đóng cùng lúc.</summary>
    public int ClosedReportCount { get; set; }
}
```

- [ ] **Step 4: Thêm vào interface**

`IStoryRatingModerationService.cs`:

```csharp
    Task<StoryRatingRemovalResultDto> RemoveAsync(
        int actorUserId, int ratingId, RemoveStoryRatingRequestDto request, CancellationToken cancellationToken = default);
```

- [ ] **Step 5: Cài đặt trong service**

`StoryRatingModerationService.cs`, thêm hằng cạnh `DecisionHidden`:

```csharp
    public const string DecisionRemoved = "Removed";
    public const string RemovedClosedReason = "RemovedByModerator";
```

Thêm method sau `ListPublishedAsync`:

```csharp
    public async Task<StoryRatingRemovalResultDto> RemoveAsync(
        int actorUserId, int ratingId, RemoveStoryRatingRequestDto request, CancellationToken cancellationToken = default)
    {
        var actor = await RequireModeratorAsync(actorUserId, cancellationToken);
        var reason = request?.Reason?.Trim();
        if (string.IsNullOrEmpty(reason))
        {
            throw new BadRequestException("Lý do xóa đánh giá là bắt buộc.");
        }

        if (reason.Length > StoryRatingRules.MaxHiddenReasonLength)
        {
            throw new BadRequestException("Lý do xóa đánh giá tối đa 1000 ký tự.");
        }

        var rating = await _unitOfWork.Repository<StoryRating>().GetByIdAsync(ratingId, cancellationToken);
        if (rating == null || rating.IsDeleted)
        {
            throw new NotFoundException("Đánh giá", ratingId);
        }

        var now = DateTime.UtcNow;
        var before = rating.Status;
        ModerationItem? item = null;
        IReadOnlyList<StoryRatingReport> openReports = Array.Empty<StoryRatingReport>();
        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            rating.IsDeleted = true;
            rating.HiddenReason = reason;
            rating.ModeratedByUserId = actor.Id;
            rating.ModeratedAt = now;
            _unitOfWork.Repository<StoryRating>().Update(rating);

            var reports = _unitOfWork.Repository<StoryRatingReport>();
            openReports = await reports.FindAsync(
                report => report.StoryRatingId == rating.Id && report.Status == StoryRatingReportStatus.Open && !report.IsDeleted,
                cancellationToken: cancellationToken);
            foreach (var report in openReports)
            {
                report.Status = StoryRatingReportStatus.Hidden;
                report.ResolvedAt = now;
                reports.Update(report);
            }

            // FirstOrDefaultAsync đọc không theo dõi; lấy lại bằng GetByIdAsync để RowVersion so đúng giá trị gốc.
            var items = _unitOfWork.Repository<ModerationItem>();
            var open = await items.FirstOrDefaultAsync(
                candidate => candidate.ItemType == ModerationItemType.StoryRating
                             && candidate.StoryRatingId == rating.Id
                             && !candidate.IsDeleted
                             && (candidate.Status == ModerationItemStatus.Pending || candidate.Status == ModerationItemStatus.Claimed),
                cancellationToken: cancellationToken);
            item = open == null ? null : await items.GetByIdAsync(open.Id, cancellationToken);
            if (item != null)
            {
                item.Status = ModerationItemStatus.Rejected;
                item.DecidedByUserId = actor.Id;
                item.DecidedAt = now;
                item.DecisionReason = reason;
                item.ClosedReason = RemovedClosedReason;
                item.RowVersion += 1;
                items.Update(item);
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            await _notifications.CreateAsync(
                rating.ReviewerUserId,
                NotificationType.StoryRatingModerated,
                JsonSerializer.Serialize(new { storyId = rating.StoryId, ratingId = rating.Id, decision = DecisionRemoved, reason }),
                cancellationToken);
            await _audit.LogAsync(
                actor.Id, "StoryRatingRemovedByModerator", nameof(StoryRating), rating.Id,
                beforeState: new { status = before.ToString() },
                afterState: new { deleted = true, reason, closedItemId = item?.Id, reports = openReports.Count },
                cancellationToken: cancellationToken);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }

        if (_activityPublisher != null)
        {
            if (item != null)
            {
                await _activityPublisher.PublishToRolesAsync(
                    StaffRoles,
                    new RealtimeActivityEvent(RealtimeTopics.ModerationQueue, "closed", item.Id, rating.StoryId,
                        nameof(ModerationItemType.StoryRating), actor.Id),
                    cancellationToken);
            }

            if (before == StoryRatingStatus.Published)
            {
                await _activityPublisher.PublishToAuthenticatedAsync(
                    new RealtimeActivityEvent(RealtimeTopics.CommunityLibrary, "rating_deleted", rating.Id, rating.StoryId, null, actor.Id),
                    cancellationToken);
            }
        }

        return new StoryRatingRemovalResultDto { RatingId = rating.Id, RemovedAt = now, ClosedReportCount = openReports.Count };
    }
```

- [ ] **Step 6: Thêm action vào controller**

`StoryRatingModerationController.cs`, thêm sau `ListPublished`:

```csharp
    /// <summary>Xóa (mềm) một đánh giá; lý do bắt buộc và được gửi cho người viết. Báo cáo / mục kiểm duyệt đang mở được đóng.</summary>
    [HttpDelete("/api/v1/moderation/story-ratings/{ratingId:int}")]
    public async Task<ActionResult<ApiResponse<StoryRatingRemovalResultDto>>> Remove(
        int ratingId, [FromBody] RemoveStoryRatingRequestDto request, CancellationToken cancellationToken)
    {
        var result = await _moderationService.RemoveAsync(GetCurrentUserId(), ratingId, request, cancellationToken);
        return HandleResult(result, "Đã xóa đánh giá.");
    }
```

- [ ] **Step 7: Chạy test để thấy pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~StoryRatings"`
Expected: PASS.

---

### Task 4: Kiểm tra toàn bộ và cập nhật tài liệu API

**Việc này làm gì (nói dễ hiểu):**
Chạy build và toàn bộ test để chắc thay đổi không làm hỏng chỗ khác, rồi cập nhật tài liệu API cho Frontend biết: đánh giá không còn trạng thái chờ duyệt khi gửi, có câu lỗi 400 mới, và có 2 API mới cho Moderator.

**Cần thêm / còn thiếu:**
- Đã có: `docs/API_FRONTEND_ACTOR_FLOWS.md` (mục đánh giá truyện, dòng ~7896 nhắc `LOW_RATING_WITH_TEXT`).
- Cần thêm: ghi chú hành vi mới của `PUT /api/v1/StoryRating/story/{storyId}/me`; mô tả `GET /api/v1/moderation/story-ratings` và `DELETE /api/v1/moderation/story-ratings/{ratingId}`.
- Còn thiếu / ngoài phạm vi:
  - Trang HTML hướng dẫn test API (`docs/api/*.html`, CLAUDE.md mục 13) — chỉ làm nếu người dùng yêu cầu.
  - Cập nhật spec gốc `2026-11-12-danh-gia-truyen-creator-design.md` — hỏi người dùng.

**Files:**
- Modify: `docs/API_FRONTEND_ACTOR_FLOWS.md`

**Interfaces:**
- Consumes: các endpoint và DTO từ Task 1–3.
- Produces: không.

- [ ] **Step 1: Build**

Run: `dotnet build`
Expected: Build succeeded, 0 error.

- [ ] **Step 2: Chạy toàn bộ unit test**

Run: `dotnet test tests/StoryPlatform.UnitTests`
Expected: PASS. Nếu có test ngoài `StoryRatings` fail, kiểm tra có liên quan tới thay đổi không (tìm `NeedsModeration`, `LowRatingWithText`, `Screen(` trong repo) trước khi sửa.

- [ ] **Step 3: Cập nhật `docs/API_FRONTEND_ACTOR_FLOWS.md`**

Ở mục đánh giá truyện của phụ huynh, thêm đoạn:

```markdown
> **Từ 2026-12-11 (story-rating-rules-v2):** đánh giá gửi lên luôn ở trạng thái `Published` (kể cả 1–2 sao có nhận xét), không tạo mục kiểm duyệt. Nhận xét có link hoặc từ cấm bị từ chối: `400` — "Nhận xét có đường link hoặc từ ngữ không phù hợp. Bạn sửa lại giúp nhé.". Số điện thoại / email vẫn bị che. `LOW_RATING_WITH_TEXT` chỉ còn xuất hiện ở các mục kiểm duyệt cũ.
```

Ở dòng ~7896 (bảng `screeningReasonCode`), đổi mô tả thành: `LINK`, `BLOCKED_TERM` (và `LOW_RATING_WITH_TEXT` ở mục cũ trước rules-v2) khi `holdSource = Screening`.

Ở mục Moderator, thêm:

```markdown
#### Moderator xem đánh giá đang hiện
`GET /api/v1/moderation/story-ratings?storyId&rating&pageIndex=1&pageSize=20` — quyền `moderation.rating.moderate` (Moderator).
- `200`: `PagedResult<ModeratorStoryRatingDto>` — `ratingId, storyId, storyTitle, reviewerName ("Phụ huynh H***"), rating, comment, createdAt, updatedAt, openReportCount`; chỉ đánh giá `Published` chưa xóa, mới nhất trước; `pageSize` tối đa 50.
- `400` "Số sao phải từ 1 đến 5." khi `rating` ngoài 1–5. `403` khi không phải Moderator đang hoạt động.

#### Moderator xóa đánh giá
`DELETE /api/v1/moderation/story-ratings/{ratingId}` body `{ "reason": "..." }` — quyền `moderation.rating.moderate`.
- `200`: `{ ratingId, removedAt, closedReportCount }`. Đánh giá bị xóa mềm, báo cáo đang mở → `Hidden`, mục kiểm duyệt đang mở → `Rejected` (`closedReason = RemovedByModerator`); người viết nhận thông báo `StoryRatingModerated` với `decision = "Removed"` và `reason`.
- `400` "Lý do xóa đánh giá là bắt buộc." / "Lý do xóa đánh giá tối đa 1000 ký tự.". `404` không tìm thấy hoặc đã xóa. `403` không phải Moderator đang hoạt động.
```

- [ ] **Step 4: Kiểm tra diff cuối**

Run: `git status --short` và `git diff --stat`
Expected: chỉ các file trong plan này thay đổi thêm (ngoài các thay đổi badge management đã có sẵn trước đó).
