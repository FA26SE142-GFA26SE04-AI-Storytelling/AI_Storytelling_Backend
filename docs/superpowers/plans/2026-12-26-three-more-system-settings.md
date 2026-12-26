# Three More System Settings Implementation Plan

> **For agentic workers:** Mỗi lần làm một Task, review diff và chạy test trước khi làm Task kế tiếp. Các bước dùng checkbox (`- [ ]`) để theo dõi.

**Goal:** Admin đổi được thời gian giữ truyện trong thùng rác, số truyện AI làm cùng lúc và số ngày nhắc gia hạn; mọi màn hình nói đúng số đang áp dụng.

**Architecture:** Thêm 3 định nghĩa vào `SystemSettingCatalog`; seeder có sẵn tự thêm dòng vào DB. Ba service đọc giá trị qua `ISystemSettingsProvider`. Frontend bỏ các số cố định và lấy hạn, giới hạn, câu báo từ dữ liệu Backend đã trả sẵn.

**Tech Stack:** Backend .NET 10, EF Core, xUnit, Moq. Frontend Next.js, TypeScript, Vitest.

**Spec:** `docs/superpowers/specs/2026-12-26-three-more-system-settings-design.md` (đã duyệt). Đọc spec trước khi code.

## Global Constraints

- Đúng 3 khóa mới, mặc định và khoảng như sau. Tổng danh mục là 21.
  - `Story_TrashRetentionDays`: 15, từ 7 đến 90
  - `Story_MaxConcurrentAiStories`: 2, từ 1 đến 5
  - `Subscription_RenewalReminderDaysBefore`: 3, từ 0 đến 14
- Với giá trị mặc định, thời hạn và giới hạn giữ nguyên như hiện nay.
- Không thêm bảng, cột, migration, endpoint, trường DTO hay package.
- Hạn đã lưu trong `Story.RestoreDeadlineAt` không bị sửa khi cấu hình đổi.
- Không sửa `MAX_UNFINISHED = 2` của phụ huynh tự soạn; chỉ sửa chú thích.
- Không đụng kiểm duyệt, guardrail hay bước người lớn duyệt nội dung cho trẻ.
- Chỉ sửa kỳ vọng của test cũ được nêu đích danh trong Task. Test khác hỏng thì dừng và báo.
- Câu cho người dùng viết tiếng Việt có dấu, chép đúng từng chữ trong plan.
- Không commit, push, tạo branch hay worktree. Không đọc hay in `appsettings.*.json`, `.env`, connection string.
- Viết tắt: `APP` = `src/Core/StoryPlatform.Application`, `UT` = `tests/StoryPlatform.UnitTests`, `IT` = `tests/StoryPlatform.IntegrationTests`, `FE` = `AI_Storytelling_Frontend/src`. Số dòng theo code ngày 2026-12-26; tìm theo đoạn code nếu đã lệch.

## Review Focus

1. Admin giảm giới hạn AI khi tài khoản đang làm nhiều hơn số mới: truyện đang làm vẫn tiếp tục, chỉ truyện mới bị chặn (Task 3).
2. DB production đã có 18 khóa, có khóa Admin đã sửa: chỉ thêm 3 khóa, giữ nguyên số đã sửa (Task 1).
3. Nhắc gia hạn đặt 0: không nhắc nhưng gói hết hạn vẫn được xử lý (Task 4).
4. Truyện cũ ở thùng rác thiếu hạn: hạn hiển thị vẫn là 15 ngày, không chạy theo cấu hình (Task 2).
5. Phản hồi thiếu `restoreDeadlineAt` hoặc 409 không có `message`: màn hình vẫn hiện câu đủ nghĩa, không có "—" hay ô trống (Task 5, 6).

## Thứ tự và file

| Task | Repo | Nội dung | Phụ thuộc |
|---|---|---|---|
| 1 | Backend | Danh mục 21 cấu hình | không |
| 2 | Backend | Thùng rác | 1 |
| 3 | Backend | Số truyện AI cùng lúc | 1 |
| 4 | Backend | Nhắc gia hạn | 1 |
| 5 | Frontend | Trang cấu hình và câu chữ thùng rác | không |
| 6 | Frontend | Câu báo giới hạn AI | 5 (chung `backendMessages.ts`, `CreatorGeneration` và test) |
| 7 | Cả hai | Tài liệu và kiểm tra cuối | 1–6 |

Task 2 và 3 cùng sửa `UserFacingMessages.cs` nên không chạy song song. Không tạo file code mới; tất cả là sửa file có sẵn.

---

### Task 1: Thêm 3 cấu hình vào danh mục

**Việc này làm gì (nói dễ hiểu):** Khai báo ba con số mới để chúng xuất hiện trên trang Cấu hình hệ thống, có mô tả và khoảng cho phép. Khi khởi động, hệ thống tự thêm chúng với số đang dùng hiện nay. Những số Admin đã sửa trước đó không bị thay đổi.

**Cần thêm / còn thiếu:**
- Đã có: danh mục 18 cấu hình, seeder tự thêm khóa thiếu, API xem, sửa và lịch sử.
- Cần thêm: 3 khóa, 2 nhóm "Truyện" và "Gói dịch vụ".
- Còn thiếu / ngoài phạm vi: đổi số chưa có tác dụng cho tới khi xong Task 2–4.

**Files:**
- Modify: `APP/Features/SystemSettings/SystemSettingCatalog.cs`
- Test: `UT/Features/SystemSettings/SystemSettingCatalogTests.cs`, `SystemSettingSeederTests.cs`, `SystemSettingAdminServiceTests.cs`, `IT/Api/AdminSystemSettingsApiTests.cs`

**Interfaces:**
- Consumes: `SystemSettingDefinition`, `AffectedRole` có sẵn.
- Produces: `SystemSettingKeys.StoryTrashRetentionDays`, `SystemSettingKeys.StoryMaxConcurrentAiStories`, `SystemSettingKeys.SubscriptionRenewalReminderDaysBefore`; `SystemSettingCatalog.StoryGroup = "Story"`, `SubscriptionGroup = "Subscription"`.

- [ ] **Step 1: Sửa và thêm test**

  - Đổi 18 thành 21 ở: `SystemSettingCatalogTests` (đổi tên test thành `Catalog_HasTwentyOneUniqueKeys_MatchingTheConstants`), hai chỗ trong `SystemSettingSeederTests`, dòng `InlineData(" ", " ", " ", 18)` của `SystemSettingAdminServiceTests`, và `Admin_ListsUpdatesAndReadsHistory`.
  - Thêm vào `Definition_MatchesTheApprovedSpec`:

```csharp
[InlineData(SystemSettingKeys.StoryTrashRetentionDays, 15, 7, 90)]
[InlineData(SystemSettingKeys.StoryMaxConcurrentAiStories, 2, 1, 5)]
[InlineData(SystemSettingKeys.SubscriptionRenewalReminderDaysBefore, 3, 0, 14)]
```

  - Thêm vào `SystemSettingSeederTests`:

```csharp
[Fact]
public async Task Upgrade_AddsOnlyTheMissingKeys_AndKeepsAdminValues()
{
    string[] added = [SystemSettingKeys.StoryTrashRetentionDays, SystemSettingKeys.StoryMaxConcurrentAiStories,
        SystemSettingKeys.SubscriptionRenewalReminderDaysBefore];
    foreach (var definition in SystemSettingCatalog.All.Where(x => !added.Contains(x.Key)))
        _store.Seed(new SystemSetting { Key = definition.Key, Value = definition.Default });
    _store.Items<SystemSetting>().Single(x => x.Key == SystemSettingKeys.RoadmapMaxCategories).Value = 8;

    Assert.Equal(3, await SeedAsync());

    Assert.Equal((15, 2, 3, 8), (Value(added[0]), Value(added[1]), Value(added[2]), Value(SystemSettingKeys.RoadmapMaxCategories)));
    Assert.Equal(3, _store.Items<SystemSettingHistory>().Count);
    Assert.Equal(0, await SeedAsync());
}
```

  - Thêm vào `AdminSystemSettingsApiTests` (không dùng `Story_MaxConcurrentAiStories` ở đây; khóa đó dành cho Task 3 vì các test dùng chung một DB):

```csharp
[Theory]
[InlineData("Story_TrashRetentionDays", 6, 91, 30)]
[InlineData("Subscription_RenewalReminderDaysBefore", -1, 15, 0)]
public async Task Admin_NewSettings_RejectOutOfRange_ThenSave(string key, int tooLow, int tooHigh, int valid)
{
    var client = await factory.ClientForNewUserAsync(UserRole.Administrator);
    Task<HttpResponseMessage> Put(int value) => client.PutAsJsonAsync($"{Url}/{key}", new { value, version = 1, reason = "Thử" });

    Assert.Equal(HttpStatusCode.BadRequest, (await Put(tooLow)).StatusCode);
    Assert.Equal(HttpStatusCode.BadRequest, (await Put(tooHigh)).StatusCode);
    Assert.Equal(HttpStatusCode.OK, (await Put(valid)).StatusCode);
}
```

- [ ] **Step 2: Chạy cho thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~SystemSettings"`
Expected: không build được vì chưa có 3 hằng khóa.

- [ ] **Step 3: Thêm định nghĩa vào `SystemSettingCatalog.cs`**

  - Nhãn nhóm: `Story` là `"Truyện"`, `Subscription` là `"Gói dịch vụ"`. Sửa chú thích "18 cấu hình" thành "21 cấu hình".
  - Thêm cuối `All`, đúng thứ tự này. Vai trò của cả ba: `[Parent, Creator]`.

| Trường | `Story_TrashRetentionDays` | `Story_MaxConcurrentAiStories` | `Subscription_RenewalReminderDaysBefore` |
|---|---|---|---|
| Name | Thời gian giữ truyện trong thùng rác | Số truyện AI làm cùng lúc | Nhắc gia hạn trước khi hết gói |
| Unit | ngày | truyện | ngày |
| Description | Truyện chuyển vào thùng rác được khôi phục trong thời gian này. Quá hạn thì không khôi phục được nữa, bản nháp của nhà sáng tạo bị xóa vĩnh viễn. | Số truyện AI một tài khoản được làm cùng lúc, tính cả truyện đang chờ người dùng duyệt. Tăng số này làm tăng chi phí AI cùng thời điểm. | Gửi thông báo cho người dùng trước khi gói tháng hết hạn. Mỗi chu kỳ chỉ nhắc một lần. Đặt 0 để không nhắc. |
| UsedFor | Khôi phục truyện đã chuyển vào thùng rác | Bắt đầu tạo truyện bằng AI | Nhắc gia hạn gói tháng |
| Example | Hiện tại: giữ {0} ngày, tính cho truyện chuyển vào từ lúc này. Truyện đang ở thùng rác giữ hạn cũ. | Hiện tại: tối đa {0} truyện. Giảm số này không dừng truyện đang làm. | Hiện tại: nhắc khi gói còn {0} ngày. |
| ZeroExample | không có | không có | Hiện tại: đang tắt, không gửi thông báo nhắc. |

- [ ] **Step 4: Chạy lại**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~SystemSettings"` và `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~AdminSystemSettings"`
Expected: PASS toàn bộ.

---

### Task 2: Thùng rác dùng số ngày do Admin đặt

**Việc này làm gì (nói dễ hiểu):** Khi phụ huynh hoặc nhà sáng tạo bỏ truyện vào thùng rác, hạn khôi phục được tính theo số ngày Admin đang đặt. Hạn được ghi ngay vào truyện, nên sau này Admin đổi số cũng không làm truyện đó bị xóa sớm hay muộn hơn.

**Cần thêm / còn thiếu:**
- Đã có: cột `RestoreDeadlineAt`, khôi phục và job dọn đều đọc cột này.
- Cần thêm: đọc cấu hình ở hai chỗ chuyển vào thùng rác; bỏ "15 ngày" trong câu lỗi và chú thích.
- Còn thiếu / ngoài phạm vi: câu chữ trên giao diện (Task 5).

**Files:**
- Modify: `APP/Features/CreatorAuthoring/Services/CreatorStoryTrashService.cs:89,130`, `APP/Features/ParentAuthoring/ParentStoryTrashService.cs:79`, `APP/Common/Exceptions/UserFacingMessages.cs:162`
- Modify, chỉ chú thích: `ICreatorStoryTrashService.cs:17`, `IStoryTrashExpirationService.cs:8`, `CreatorStoryTrashPolicy.cs:14`, `StoryTrashExpirationService.cs:56`, `src/Core/StoryPlatform.Domain/Enums/StoryTrashKind.cs:3`, `src/Core/StoryPlatform.Infrastructure/BackgroundServices/StoryTrashExpirationWorker.cs:17`
- Test: `UT/Features/CreatorAuthoring/Wave3StoryTrashTests.cs`, `UT/ParentManualApiFlowTests.cs`

**Interfaces:**
- Consumes: `SystemSettingKeys.StoryTrashRetentionDays`; `StubSystemSettings(params (string Key, int Value)[])` có sẵn trong `UT`.
- Produces: cả hai constructor có thêm tham số **cuối cùng** `ISystemSettingsProvider? settings = null`.

- [ ] **Step 1: Viết test**

Trong `Wave3StoryTrashTests`:

```csharp
[Fact]
public async Task MoveToTrash_UsesTheConfiguredDays_AndLaterChangesKeepTheOldDeadline()
{
    var h = new TrashTestHarness();
    h.SeedStory(160);
    h.SeedStory(161);
    var thirty = new CreatorStoryTrashService(h.Uow, h.Audit.Object, clock: h.Clock,
        settings: new StubSystemSettings((SystemSettingKeys.StoryTrashRetentionDays, 30)));
    var seven = new CreatorStoryTrashService(h.Uow, h.Audit.Object, clock: h.Clock,
        settings: new StubSystemSettings((SystemSettingKeys.StoryTrashRetentionDays, 7)));

    Assert.Equal(h.Clock.UtcNowValue.AddDays(30), (await thirty.MoveToTrashAsync(CreatorId, 160)).RestoreDeadlineAt);
    Assert.Equal(h.Clock.UtcNowValue.AddDays(7), (await seven.MoveToTrashAsync(CreatorId, 161)).RestoreDeadlineAt);

    var items = (await seven.ListTrashAsync(CreatorId)).Items;
    Assert.Equal(h.Clock.UtcNowValue.AddDays(30), items.Single(x => x.StoryId == 160).RestoreDeadlineAt);
}

[Fact]
public async Task ListTrash_LegacyRowWithoutDeadline_ShowsTheDefault_NotTheSetting()
{
    var h = new TrashTestHarness();
    h.SeedStory(162).TrashedAt = h.Clock.UtcNowValue;
    var service = new CreatorStoryTrashService(h.Uow, h.Audit.Object, clock: h.Clock,
        settings: new StubSystemSettings((SystemSettingKeys.StoryTrashRetentionDays, 30)));

    var item = Assert.Single((await service.ListTrashAsync(CreatorId)).Items);
    Assert.Equal(h.Clock.UtcNowValue.AddDays(15), item.RestoreDeadlineAt);
}
```

Trong `ParentManualApiFlowTests`, thêm `ParentTrash_UsesTheConfiguredDays`: dựng `ParentStoryTrashService` như test ở dòng 423 (truyện AI `Id = 93`, `AuthorUserId = 1`), truyền `settings: new StubSystemSettings((SystemSettingKeys.StoryTrashRetentionDays, 30))`, gọi `MoveAsync(1, 93, CancellationToken.None, confirm: true)`, rồi:

```csharp
Assert.Equal(result.TrashedAt.AddDays(30), result.RestoreDeadlineAt);
```

- [ ] **Step 2: Chạy cho thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~StoryTrash|FullyQualifiedName~ParentTrash"`
Expected: không build được vì constructor chưa có `settings`.

- [ ] **Step 3: Sửa hai service**

  - Dùng `settings ?? new SystemSettingsProvider(uow)`.
  - `MoveToTrashAsync` và `MoveAsync`: hạn = thời điểm chuyển + `GetIntAsync(StoryTrashRetentionDays, ct)` ngày.
  - Nhánh dự phòng trong `ListTrashAsync`: `SystemSettingCatalog.Get(SystemSettingKeys.StoryTrashRetentionDays).Default`.
  - `TRASH_RESTORE_EXPIRED`: `"Truyện đã hết hạn lưu trong thùng rác hoặc đang được dọn dẹp vĩnh viễn nên không thể khôi phục."`
  - Trong 6 file chú thích, thay "15 ngày" bằng "thời hạn lưu" cho đúng câu. Không sửa logic.

- [ ] **Step 4: Chạy lại và rà số cứng**

Run: lệnh ở Step 2. Expected: PASS, gồm hai test cũ chờ đúng 15 ngày.
Run: `git grep -nE "AddDays\(15\)|15 ngày" -- src ':!*Migrations*'`
Expected: không có kết quả.

---

### Task 3: Số truyện AI cùng lúc do Admin đặt

**Việc này làm gì (nói dễ hiểu):** Mỗi tài khoản được làm bao nhiêu truyện AI cùng lúc sẽ theo số Admin đặt. Nếu Admin giảm số, truyện đang làm vẫn chạy tiếp; người dùng chỉ không bắt đầu thêm truyện mới được. Câu báo nêu đúng giới hạn.

**Cần thêm / còn thiếu:**
- Đã có: cách đếm truyện đang làm, API capacity trả `Limit`, mã lỗi 409.
- Cần thêm: đọc giới hạn từ cấu hình; câu báo có số thật.
- Còn thiếu / ngoài phạm vi: Frontend đang thay câu này bằng câu cố định (Task 6).

**Files:**
- Modify: `APP/Abstractions/AI/IAccountAiActivityService.cs:6-11`, `APP/Features/AiActivity/Services/AccountAiActivityService.cs`, `APP/Common/Exceptions/UserFacingMessages.cs:349`
- Test: `UT/Features/AiActivity/AccountAiActivityServiceTests.cs`, `IT/Api/AdminSystemSettingsApiTests.cs`

**Interfaces:**
- Consumes: `SystemSettingKeys.StoryMaxConcurrentAiStories`, `StubSystemSettings`.
- Produces:
  - `AiStoryConcurrencyLimits.ErrorMessage(int limit) : string`; xóa hằng `MaxConcurrentStories` và hằng `ErrorMessage`; giữ `ErrorCode`.
  - `AccountAiActivityService(IUnitOfWork unitOfWork, TimeProvider? clock = null, ISystemSettingsProvider? settings = null)`

- [ ] **Step 1: Sửa và thêm test**

Ba chỗ dùng `AiStoryConcurrencyLimits.ErrorMessage` trong `AccountAiActivityServiceTests` đổi thành `ErrorMessage(2)`. Thêm:

```csharp
private static Story ActiveStory(int id) => new()
    { Id = id, AuthorUserId = 10, Status = StoryStatus.ContentReview, AiActivityMode = AiActivityMode.FullCreation, AiActivityStartedAt = DateTime.UtcNow };

private static AccountAiActivityService WithLimit(TestUnitOfWork uow, int limit) =>
    new(uow, settings: new StubSystemSettings((SystemSettingKeys.StoryMaxConcurrentAiStories, limit)));

[Fact]
public async Task RaisedLimit_AdmitsTheThirdStory_AndRejectsTheFourth()
{
    var uow = new TestUnitOfWork();
    uow.Seed(ActiveStory(1), ActiveStory(2));
    await WithLimit(uow, 3).EnsureCanAdmitNewStoryAsync(10);

    uow.Seed(ActiveStory(3));
    var ex = await Assert.ThrowsAsync<ConflictException>(() => WithLimit(uow, 3).EnsureCanAdmitNewStoryAsync(10));
    Assert.Equal(AiStoryConcurrencyLimits.ErrorCode, ex.ErrorCode);
    Assert.Equal("Mỗi tài khoản được làm tối đa 3 truyện AI cùng lúc. Hãy hoàn tất hoặc bỏ bớt truyện đang làm rồi bắt đầu truyện mới.", ex.Message);
}

[Fact]
public async Task LoweredLimit_KeepsRunningStories_AndBlocksOnlyNewOnes()
{
    var uow = new TestUnitOfWork();
    uow.Seed(ActiveStory(1), ActiveStory(2), new Story { Id = 3, AuthorUserId = 10, Status = StoryStatus.Draft });
    var svc = WithLimit(uow, 1);

    var capacity = await svc.GetCapacityAsync(10);
    Assert.Equal((1, 2, false), (capacity.Limit, capacity.ActiveCount, capacity.CanStartNewStory));
    await svc.AdmitStoryAsync(10, 1, AiActivityMode.FullCreation);
    Assert.Equal(AiActivityMode.FullCreation, uow.Items<Story>().Single(x => x.Id == 1).AiActivityMode);
    await Assert.ThrowsAsync<ConflictException>(() => svc.AdmitStoryAsync(10, 3, AiActivityMode.FullCreation));
}
```

Trong `AdminSystemSettingsApiTests`:

```csharp
[Fact]
public async Task MaxConcurrentAiStories_ChangesTheCapacityApiImmediately()
{
    const string key = "Story_MaxConcurrentAiStories";
    const string capacityUrl = "/api/v1/ai-generation/capacity";
    var admin = await factory.ClientForNewUserAsync(UserRole.Administrator);
    var creator = await factory.ClientForNewUserAsync(UserRole.ContentCreator);
    Assert.Equal(2, (await AdminApi.GetDataAsync(creator, capacityUrl)).GetProperty("limit").GetInt32());

    foreach (var value in new[] { 0, 6 })
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"{Url}/{key}", new { value, version = 1, reason = "Thử" })).StatusCode);
    Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"{Url}/{key}", new { value = 4, version = 1, reason = "Thử" })).StatusCode);

    Assert.Equal(4, (await AdminApi.GetDataAsync(creator, capacityUrl)).GetProperty("limit").GetInt32());
}
```

- [ ] **Step 2: Chạy cho thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~AiActivity"`
Expected: không build được vì chưa có `ErrorMessage(int)` và tham số `settings`.

- [ ] **Step 3: Sửa code**

  - `ErrorMessage(limit)` trả đúng câu trong test với số `limit`.
  - `GetCapacityAsync` và `EnsureCanAdmitNewStoryAsync` đọc giới hạn một lần mỗi lượt gọi và dùng cùng giá trị cho phép so sánh và câu báo.
  - Giữ nguyên thứ tự trong `AdmitStoryAsync`: truyện đang có `AiActivityMode` khác `None` trả về trước khi kiểm giới hạn.
  - Mục `AI_STORY_CONCURRENCY_LIMIT` trong `UserFacingMessages`: `"Bạn đã đạt số truyện AI được làm cùng lúc. Hãy hoàn tất hoặc bỏ bớt truyện đang làm rồi bắt đầu truyện mới."`

- [ ] **Step 4: Chạy lại**

Run: lệnh ở Step 2, rồi `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~AdminSystemSettings"`
Expected: PASS toàn bộ.
Run: `git grep -nE "MaxConcurrentStories|Bạn đang tạo 2" -- src tests`
Expected: không có kết quả.

---

### Task 4: Nhắc gia hạn theo số ngày Admin đặt

**Việc này làm gì (nói dễ hiểu):** Người dùng được nhắc trước khi gói tháng hết hạn đúng số ngày Admin chọn. Đặt 0 thì không gửi nhắc, nhưng gói vẫn hết hạn và chuyển chu kỳ bình thường. Mỗi chu kỳ vẫn chỉ nhắc một lần.

**Cần thêm / còn thiếu:**
- Đã có: job quét định kỳ, `RenewalReminderSentAt` chống nhắc lặp, bỏ qua người đã gia hạn.
- Cần thêm: đọc số ngày từ cấu hình; tắt khi bằng 0.
- Còn thiếu / ngoài phạm vi: nội dung thông báo và tần suất job giữ nguyên.

**Files:**
- Modify: `APP/Features/Payments/Services/SubscriptionService.cs:17,26-41,436-444`
- Test: `UT/Features/Payments/SubscriptionServiceTests.cs`

**Interfaces:**
- Consumes: `SystemSettingKeys.SubscriptionRenewalReminderDaysBefore`, `StubSystemSettings`.
- Produces: constructor `SubscriptionService` có thêm tham số cuối `ISystemSettingsProvider? settings = null`.

- [ ] **Step 1: Viết test**

Cho `CreateSut` nhận thêm `ISystemSettingsProvider? settings = null` và truyền vào constructor. Thêm:

```csharp
private SubscriptionService WithReminderDays(int days) => CreateSut(new TokenQuotaService(_store),
    new StubSystemSettings((SystemSettingKeys.SubscriptionRenewalReminderDaysBefore, days)));

private void VerifyReminders(Times times) => _notifications.Verify(service => service.CreateAsync(
    UserId, NotificationType.SubscriptionExpiring, It.IsAny<string?>(), It.IsAny<CancellationToken>()), times);

[Theory]
[InlineData(7, 7, true)]
[InlineData(7, 8, false)]
[InlineData(0, 1, false)]
public async Task Sweep_RemindsWithinTheConfiguredDays(int days, int daysLeft, bool reminded)
{
    var endAt = Now.AddDays(daysLeft);
    var active = SeedSubscription(CreativePlanId, SubscriptionStatus.Active, endAt.AddMonths(-1), endAt);

    await WithReminderDays(days).SweepAsync(Now);

    VerifyReminders(reminded ? Times.Once() : Times.Never());
    Assert.Equal(reminded ? Now : null, active.RenewalReminderSentAt);
}

[Fact]
public async Task Sweep_RemindersOff_StillExpiresEndedPlans()
{
    var ended = SeedSubscription(ReadingPlanId, SubscriptionStatus.Active, Now.AddMonths(-1), Now.AddMinutes(-1));

    Assert.Equal(1, await WithReminderDays(0).SweepAsync(Now));

    Assert.Equal(SubscriptionStatus.Expired, ended.Status);
}

[Fact]
public async Task Sweep_RaisingTheDaysAfterReminding_DoesNotRemindAgain()
{
    var endAt = Now.AddDays(3);
    SeedSubscription(CreativePlanId, SubscriptionStatus.Active, endAt.AddMonths(-1), endAt);

    await WithReminderDays(3).SweepAsync(Now);
    await WithReminderDays(14).SweepAsync(Now.AddMinutes(15));

    VerifyReminders(Times.Once());
}
```

- [ ] **Step 2: Chạy cho thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~SubscriptionServiceTests"`
Expected: không build được vì constructor chưa có `settings`.

- [ ] **Step 3: Sửa `SubscriptionService`**

Xóa `RenewalReminderWindow`. `SendRenewalRemindersAsync` đọc số ngày một lần ở đầu hàm và thoát ngay khi bằng 0. Điều kiện khoảng `EndAt > now && EndAt <= now + số ngày` giữ nguyên.

- [ ] **Step 4: Chạy lại**

Run: lệnh ở Step 2. Expected: PASS, gồm các test cũ về 3 ngày, 4 ngày và đã gia hạn.

---

### Task 5: Frontend, trang cấu hình và câu chữ thùng rác

**Việc này làm gì (nói dễ hiểu):** Trang Cấu hình hệ thống hiện hai nhóm mới có biểu tượng riêng. Các câu về thùng rác không còn hứa "15 ngày". Sau khi bỏ truyện, người dùng thấy đúng ngày giờ cuối cùng còn khôi phục được.

**Cần thêm / còn thiếu:**
- Đã có: trang cấu hình tự hiện theo dữ liệu Backend; API chuyển vào thùng rác trả `restoreDeadlineAt`; `formatTrashTime` định dạng giờ Việt Nam.
- Cần thêm: 2 biểu tượng nhóm; câu báo có hạn thật; bỏ mọi "15 ngày" về thùng rác.
- Còn thiếu / ngoài phạm vi: hộp xác nhận không ghi số ngày, theo phương án A của spec.

**Files (từ `FE/`):**
- Modify: `app/features/staff/AdminSystemSettings.tsx`, `app/features/staff/creatorTrash.ts`, `app/features/trash/trashActions.ts:12,20`, `app/features/trash/StoryTrashView.tsx:32`, `app/features/staff/CreatorMyStories.tsx:566,578`, `app/features/authoring/ParentAuthoringWorkspace.tsx:83,284,287`, `app/features/staff/CreatorTrashView.tsx:61`, `app/features/staff/creatorPublicationState.ts:85`, `app/lib/backendMessages.ts:111`
- Test: `tests/unit/staff/creatorTrash.test.tsx`, `tests/unit/staff/adminSystemSettings.test.tsx`, `tests/unit/services/storyTrash.test.ts`

**Interfaces:**
- Produces: `restoreUntilNote(restoreDeadlineAt: string | null | undefined): string` trong `creatorTrash.ts`. Có hạn hợp lệ thì trả `" Khôi phục được đến {formatTrashTime(...)}."` (có dấu cách đầu); thiếu hoặc sai thì trả `""`.

- [ ] **Step 1: Sửa và thêm test**

  - `creatorTrash.test.tsx`: thay `toContain('15 ngày')` bằng `toContain('trước hạn ghi ở từng truyện')`. Thêm:

```ts
it('restoreUntilNote names the real deadline in Vietnam time, or says nothing', () => {
  const iso = '2026-12-16T18:30:00Z';
  expect(restoreUntilNote(iso)).toBe(` Khôi phục được đến ${formatTrashTime(iso)}.`);
  expect(formatTrashTime(iso)).toContain('17/12/2026');
  for (const missing of [null, undefined, '', 'abc']) expect(restoreUntilNote(missing)).toBe('');
});
```

  - `storyTrash.test.ts`: thêm test cho `moveStoryToTrash` với `confirmDialog` trả `true` và `showToast` được mock. Kết quả có `restoreDeadlineAt` thì toast là `Đã chuyển truyện vào thùng rác. Khôi phục được đến {hạn}.`; `data` là `true` thì toast là `Đã chuyển truyện vào thùng rác.` Câu hỏi truyền vào `confirmDialog` không chứa `15 ngày`.
  - `adminSystemSettings.test.tsx`: render `SettingGroupNav` với hai nhóm `Story` và `Subscription`, kiểm markup chứa `lucide-book-open` và `lucide-package`, không chứa `lucide-sliders-horizontal`. Trong test "screens no longer promise numbers…", kiểm 7 file sau không chứa `15 ngày`: `trashActions.ts`, `StoryTrashView.tsx`, `CreatorMyStories.tsx`, `ParentAuthoringWorkspace.tsx`, `CreatorTrashView.tsx`, `creatorPublicationState.ts`, `backendMessages.ts`.

- [ ] **Step 2: Chạy cho thấy fail**

Run (trong `FE/`): `npx vitest run tests/unit/staff/creatorTrash.test.tsx tests/unit/staff/adminSystemSettings.test.tsx tests/unit/services/storyTrash.test.ts`
Expected: FAIL ở các test vừa thêm.

- [ ] **Step 3: Sửa code, chép đúng câu**

| Nơi | Câu |
|---|---|
| `trashActions.ts`, hỏi | `Chuyển truyện "${name(title)}" vào thùng rác? Bạn có thể khôi phục trước khi hết hạn lưu.` |
| `trashActions.ts`, báo xong | `Đã chuyển truyện vào thùng rác.` + `restoreUntilNote(...)` |
| `CreatorMyStories.tsx`, hỏi | `Chuyển truyện này vào thùng rác? Bạn có thể khôi phục trước khi hết hạn lưu.` + phần `credit` như cũ |
| `CreatorMyStories.tsx`, báo xong | `Đã chuyển truyện vào thùng rác.` + `restoreUntilNote(...)` |
| `ParentAuthoringWorkspace.tsx`, hỏi | `Bỏ truyện này? Truyện sẽ chuyển vào thùng rác và khôi phục được trước khi hết hạn lưu.` |
| `ParentAuthoringWorkspace.tsx`, báo xong | `Đã bỏ truyện.` + `restoreUntilNote(...)` |
| `CreatorTrashView.tsx` | `Bạn có thể khôi phục truyện trước hạn ghi ở từng truyện.` + câu "Hết hạn…/Quá hạn…" giữ nguyên |
| `creatorPublicationState.ts` | `Truyện đang nằm trong thùng rác. Hãy khôi phục nếu muốn tiếp tục thao tác.` |
| `backendMessages.ts` | `Truyện đã hết hạn khôi phục trong thùng rác.` |

  - `GROUP_ICON`: `Story` dùng `BookOpen`, `Subscription` dùng `Package`. Chú thích "18 cấu hình vận hành" bỏ con số.
  - Chú thích của `MAX_UNFINISHED`: `/** Số truyện tự soạn dở dang tối đa cùng lúc; giới hạn riêng của màn này, không theo cấu hình số truyện AI. */`
  - Chú thích `StoryTrashView.tsx`: thay "giữ 15 ngày" bằng "giữ đến hạn của từng truyện".

- [ ] **Step 4: Chạy lại**

Run: lệnh ở Step 2, thêm `tests/unit/authoring tests/unit/staff/creatorStoryShelves.test.tsx tests/unit/staff/myStoriesLoadErrors.test.tsx`
Expected: PASS toàn bộ.

---

### Task 6: Frontend, câu báo đủ số truyện AI

**Việc này làm gì (nói dễ hiểu):** Khi hết chỗ tạo truyện AI, màn hình nêu đúng giới hạn Admin đang đặt, thay vì luôn nói "2 truyện". Nếu máy chủ không gửi câu báo, người dùng vẫn thấy một câu đủ nghĩa.

**Cần thêm / còn thiếu:**
- Đã có: `capacity.limit` từ API; nhận biết lỗi theo mã `AI_STORY_CONCURRENCY_LIMIT`.
- Cần thêm: câu báo theo `limit`; hiện câu của Backend khi bị 409.
- Còn thiếu / ngoài phạm vi: cách đếm và cách khóa nút giữ nguyên.

**Files (từ `FE/`):**
- Modify: `app/lib/backendMessages.ts`, `app/services/aiStoryCreationService.ts:23,77-83`, `app/services/apiClient.ts:19-20,47-58`, `app/features/studio/AiCapacityBanner.tsx`, `app/features/staff/CreatorBrief.tsx`, `app/features/staff/CreatorGeneration.tsx:272,328`
- Test: `tests/unit/aiStoryConcurrencyLimit.test.ts`, `tests/unit/staff/creatorBriefValidation.test.tsx`, `tests/unit/studio/providerFailureUi.test.tsx`

**Interfaces:**
- Produces:
  - `aiStoryConcurrencyMessage(limit?: number): string` đặt trong `lib/backendMessages.ts`, vì cả hai service đều đã import file này; `aiStoryCreationService.ts` export lại. Xóa cả hai hằng `AI_STORY_CONCURRENCY_LIMIT_MESSAGE`.
  - `CreatorBrief` có thêm prop `limit?: number`.

- [ ] **Step 1: Sửa và thêm test**

  - `aiStoryConcurrencyLimit.test.ts`: hai test 409 hiện có chờ đúng câu Backend gửi (`'raw backend message'` và `'raw'`). Thêm cho mỗi service một ca `message: ''` chờ `aiStoryConcurrencyMessage()`. Thêm:

```ts
it('names the limit when it is known', () => {
  expect(aiStoryConcurrencyMessage(3)).toBe('Mỗi tài khoản được làm tối đa 3 truyện AI cùng lúc. Hãy hoàn tất hoặc bỏ bớt truyện đang làm rồi bắt đầu truyện mới.');
  expect(aiStoryConcurrencyMessage()).toBe('Bạn đã đạt số truyện AI được làm cùng lúc. Hãy hoàn tất hoặc bỏ bớt truyện đang làm rồi bắt đầu truyện mới.');
});
```

  - `creatorBriefValidation.test.tsx`: test "đủ 2 truyện đang tạo" đổi tên thành "đủ số truyện đang tạo…", render với `{ atLimit: true, limit: 3 }` và chờ `tối đa 3 truyện AI cùng lúc`.
  - `providerFailureUi.test.tsx`: thêm test render `AiCapacityBanner`:
    - `limit: 3, activeCount: 1, canStartNewStory: true` thì có `1/3 truyện AI`.
    - `limit: 1, activeCount: 2, canStartNewStory: false` kèm hai truyện thì có `tối đa 1 truyện AI cùng lúc` và cả hai tên truyện.
    - `capacity: null, limitRejected: true` thì có câu không số.

- [ ] **Step 2: Chạy cho thấy fail**

Run (trong `FE/`): `npx vitest run tests/unit/aiStoryConcurrencyLimit.test.ts tests/unit/staff/creatorBriefValidation.test.tsx tests/unit/studio/providerFailureUi.test.tsx`
Expected: FAIL ở các test vừa sửa.

- [ ] **Step 3: Sửa code**

  - Khi 409 có mã giới hạn: dùng `message` của phản hồi nếu không rỗng sau khi `trim()`, ngược lại dùng `aiStoryConcurrencyMessage()`. Trong `apiClient.ts`, nhánh phản hồi không có `success` dùng `detail` theo cùng quy tắc.
  - `AiCapacityBanner`: khi đủ giới hạn hiện `aiStoryConcurrencyMessage(capacity?.limit)`; dòng tiến độ dùng `capacity.limit`, bỏ `?? 2`.
  - `CreatorBrief`: lý do khóa nút là `aiStoryConcurrencyMessage(limit)`. `CreatorGeneration` truyền `limit={capacityState.capacity?.limit}`.
  - Chú thích ở `CreatorGeneration.tsx:272`: bỏ số 2, ghi "giới hạn số truyện AI cùng lúc".

- [ ] **Step 4: Chạy lại và rà số cứng**

Run: lệnh ở Step 2, thêm `tests/unit/staff/creatorGenerationBrief.test.tsx`. Expected: PASS toàn bộ.
Run (trong `FE/`): `git grep -nE "Bạn đang tạo 2|giới hạn 2 truyện|AI_STORY_CONCURRENCY_LIMIT_MESSAGE|15 ngày" -- app`
Expected: không có kết quả.

---

### Task 7: Tài liệu và kiểm tra cuối

**Việc này làm gì (nói dễ hiểu):** Cập nhật trang hướng dẫn test để người kiểm thử biết có 21 cấu hình và cách thử ba cấu hình mới. Sau đó chạy toàn bộ test của hai repo và rà lại thay đổi.

**Cần thêm / còn thiếu:**
- Đã có: trang `system-settings-api-test-guide.html` dựng từ template của dự án.
- Cần thêm: số lượng mới và test case cho 3 khóa; dòng dẫn trong spec cũ.
- Còn thiếu / ngoài phạm vi: không đổi `ai_storytelling_platform.dbml` vì schema không đổi. Triển khai và đổi số trên production do người dùng quyết định.

**Files:**
- Modify: `docs/api/system-settings-api-test-guide.html`, `docs/superpowers/specs/2026-12-25-system-settings-design.md`

**Loại việc:** tài liệu và kiểm chứng, không sửa source code.

- [ ] **Step 1: Cập nhật trang hướng dẫn test**

  - Đổi "18 cấu hình"/"18 mục" thành 21 ở các dòng 105, 181, 202, 300 và chỗ tương ứng trong dòng 128. "truyện 18" ở dòng 132 là dữ liệu seed, giữ nguyên.
  - Lọc theo `ContentCreator`: 13 thành 16 mục.
  - Thêm test case:

| Bước | Loại | Tình huống | Kết quả mong đợi |
|---|---|---|---|
| Task 1 | ok | `?group=Story` | 200; 2 mục: `Story_TrashRetentionDays`, `Story_MaxConcurrentAiStories` |
| Task 2 | neg | `Story_TrashRetentionDays` value 6, version 1 | 400 "Thời gian giữ truyện trong thùng rác: giá trị phải từ 7 đến 90." |
| Task 2 | neg | `Story_MaxConcurrentAiStories` value 6, version 1 | 400 "Số truyện AI làm cùng lúc: giá trị phải từ 1 đến 5." |
| Task 2 | edge | `Subscription_RenewalReminderDaysBefore` value 0, version 1 | 200; `version` 2; `description` có "đang tắt" |
| Task 4 | ok | Đổi thùng rác thành 30 rồi chuyển một truyện nháp vào | `restoreDeadlineAt` = `trashedAt` + 30 ngày; truyện đã ở thùng rác giữ hạn cũ |
| Task 4 | ok | Đổi số truyện AI thành 3, gọi `GET /api/v1/ai-generation/capacity` bằng `creator_demo` | `data.limit` là 3 |

  - Mở trang trong trình duyệt: không có lỗi console, số test case đúng, ba request mới dựng đúng tài khoản, URL và body.

- [ ] **Step 2: Dẫn từ spec cũ**

Thêm dưới dòng trạng thái của spec 2026-12-25: `Bổ sung: 3 cấu hình #19–#21 ở 2026-12-26-three-more-system-settings-design.md.`

- [ ] **Step 3: Chạy toàn bộ test**

Backend, build xong rồi chạy bốn project song song (Bash, thư mục gốc repo; `$LOG` là thư mục scratchpad):

```bash
dotnet build StoryPlatform.sln && {
for p in UnitTests IntegrationTests AI.UnitTests AI.IntegrationTests; do
  (dotnet test tests/StoryPlatform.$p --no-build --nologo > "$LOG/ss-$p.log" 2>&1; echo "$p exit=$?"; tail -n 3 "$LOG/ss-$p.log") &
done; wait; }
```

Frontend (trong `FE/`): `npm test`, `npm run typecheck:strict`, `npm run lint`, `npm run build`
Expected: tất cả thành công. Lỗi có sẵn từ trước phải được chứng minh bằng cách đối chiếu với code chưa sửa, không được bỏ qua.

- [ ] **Step 4: Rà phạm vi và báo cáo**

Run: `git status --short` và `git diff --stat` ở cả hai repo.
Expected: chỉ có file nêu trong plan, không có migration.

Báo theo mẫu Created / Modified / Deleted / Tests / Notes. Notes nêu thứ tự triển khai: Backend, rồi Frontend, sau đó Admin mới đổi số trên production.
