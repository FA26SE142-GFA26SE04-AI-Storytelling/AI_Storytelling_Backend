# Giảm truy vấn DB ở luồng đọc và danh sách truyện của bé — Kế hoạch triển khai

> **Thực thi:** theo `D:\University\Term9\SEP490\CLAUDE.md`, Codex code từng Task, Claude review và tự chạy test sau mỗi Task. Làm tuần tự; đánh dấu các bước `- [ ]`.

**Goal:** Số truy vấn khi bé đọc truyện gia đình và xem danh sách truyện không còn tăng theo số media hoặc số truyện, không nới kiểm tra an toàn nào.

**Architecture:** `ParentStoryPackageReader` nạp media một lần và có thêm đường kiểm tra cho một file. `ChildReadingService` dùng lại gói đã kiểm tra. `ChildRoadmapEligibility` có thêm hàm xét nhiều truyện, dùng chung quy tắc với hàm xét một truyện.

**Tech Stack:** .NET 10, EF Core (Npgsql), xUnit, Moq.

**Spec:** `docs/superpowers/specs/2026-12-23-child-reading-query-reduction-design.md` (R1–R4). Đọc spec trước khi code.

## Global Constraints

- Không đổi route, DTO, schema, index, mã lỗi hay frontend. Không migration, không biến môi trường, không thêm package.
- Không cache kết quả kiểm tra quyền, chính sách an toàn hay trạng thái gói.
- Điều kiện `Contains` trong truy vấn EF dùng `List<int>`, không dùng `int[]`.
- Đọc dữ liệu để kiểm tra quyền bằng `FindAsync` / `FirstOrDefaultAsync` (không tracking), không dùng `GetByIdAsync` cho file media.
- Trong test cũ chỉ được đổi setup mock hoặc lớp giả để có hàm mới. Không đổi giá trị mong đợi. Test cũ hỏng vì lý do khác thì dừng và báo.
- Không commit, push, tạo branch hay worktree. Người dùng tạo branch riêng trước Task 1; không làm trên `fix/creator-vietnam-day`.
- Không đọc hay in nội dung `appsettings.*.json`, `.env`, connection string.
- Nếu `bin` bị Visual Studio khóa, thêm `--artifacts-path <thư mục tạm ngoài repo>` vào lệnh build và test.

## Review Focus

Các trường hợp spec chưa nêu test riêng, đã gán vào Task tương ứng:

1. Gói chuyển sang `Stale` trong lúc đọc file từ storage: không trả file (Task 2).
2. Manifest thiếu danh sách media hoặc không phải JSON hợp lệ khi tải file: `PACKAGE_MANIFEST_INVALID`, không đọc storage (Task 2).
3. Gói không có media: kiểm tra gói vẫn qua và không truy vấn `MediaAsset` (Task 1).
4. Bé có nhiều lựa chọn của phụ huynh nhưng thuộc bé khác: không làm truyện hợp lệ với bé này (Task 4).
5. Mọi truyện trong trang đều không hợp lệ: danh sách rỗng, `TotalCount` giữ nguyên (Task 4).

## File Structure

| Hành động | Đường dẫn | Task |
|---|---|---|
| Modify | `src/Core/StoryPlatform.Application/Features/ParentAuthoring/ParentStoryPackageReader.cs` | 1, 2 |
| Modify | `src/Core/StoryPlatform.Api/Controllers/ChildPackageAssetsController.cs` | 2 |
| Modify | `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildReadingService.cs` | 3 |
| Modify | `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/Interfaces/IChildRoadmapEligibility.cs` | 4 |
| Modify | `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/Services/ChildRoadmapEligibility.cs` | 4 |
| Modify | `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/Services/ParentStorySelection.cs` | 4 |
| Modify | `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildStoryBrowseService.cs` | 4 |
| Test | `tests/StoryPlatform.UnitTests/ParentStoryPackageTests.Boundary.cs` | 1, 2, 3 |
| Test | `tests/StoryPlatform.UnitTests/Features/ChildRoadmaps/ChildRoadmapEligibilityTests.cs` | 4 |
| Test | `tests/StoryPlatform.UnitTests/Features/ReadingSessions/ChildStoryBrowseServiceTests.cs` | 4 |
| Test | `tests/StoryPlatform.IntegrationTests/Postgres/PlanBenefitsPostgresTests.cs` (chỉ lớp giả `AllowAll`) | 4 |
| Docs (Claude) | `docs/PARENT_MULTI_CHILD_PACKAGES_API_GUIDE.md`, chỉ khi có câu sai so với R2 | 5 |

Không tạo file code mới. Các Task phải chạy tuần tự vì Task 1–3 dùng chung file test.

---

### Task 1: Nạp media của gói bằng một truy vấn (R1)

**Việc này làm gì (nói dễ hiểu):** Trước khi cho bé đọc truyện gia đình, hệ thống kiểm tra mọi tranh và giọng đọc còn dùng được. Hiện nay nó hỏi database từng file một. Task này đổi thành hỏi một lần cho tất cả, kết quả kiểm tra không đổi.

**Cần thêm / còn thiếu:**
- Đã có: `ValidateManifestAsync` với đủ điều kiện và mã lỗi; fixture test `DeliveredSession` tạo gói đã giao cho bé 3.
- Cần thêm: một truy vấn cho mọi media; hàm điều kiện dùng chung cho một media.
- Còn thiếu / ngoài phạm vi: tải từng file (Task 2); gộp truy vấn giữa các gói trong thư viện của bé (spec không làm).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ParentAuthoring/ParentStoryPackageReader.cs` (`ValidateManifestAsync`)
- Test: `tests/StoryPlatform.UnitTests/ParentStoryPackageTests.Boundary.cs`

**Interfaces:**
- Consumes: `DeliveredSession(Fixture f, int? pinned)` trong `ParentStoryPackageTests.Conversation.cs`.
- Produces:
  - `private static void EnsureAssetUsable(ParentStoryPackage p, MediaAsset? asset)` trong reader.
  - Helper test `DeliveredAssets(Fixture f, int count)`, dùng ở Task 2 và 3.

- [ ] **Step 1: Viết helper và test**

```csharp
/// <summary>Gói đã giao cho bé 3, manifest có <paramref name="count"/> tranh hợp lệ.</summary>
private static async Task<(ParentStoryPackage Package, ParentStoryOperation Grant, MediaAsset[] Assets)> DeliveredAssets(Fixture f, int count)
{
    await DeliveredSession(f, pinned: null);
    var p = f.Store.Items<ParentStoryPackage>().Single();
    var assets = new List<MediaAsset>();
    for (var i = 0; i < count; i++)
        assets.Add(await f.Store.Uow.Object.Repository<MediaAsset>().AddAsync(new()
        {
            StoryVersionId = p.StoryVersionId, ParentStoryPackageId = p.Id, Type = MediaType.Illustration,
            Status = MediaStatus.Ready, ValidationStatus = ValidationStatus.Passed, Url = "asset-" + i
        }));
    SetMedia(p, assets.Select(x => x.Id).ToArray());
    var grant = f.Store.Items<ParentStoryOperation>().Single(x => x.Kind == "FamilyConfirmation");
    return (p, grant, assets.ToArray());
}

private static void SetMedia(ParentStoryPackage p, int[] ids) => p.ManifestJson = JsonSerializer.Serialize(
    JsonSerializer.Deserialize<ParentPackageManifest>(p.ManifestJson, ParentPackageContext.Json)! with { MediaAssetIds = ids },
    ParentPackageContext.Json);

private static ParentStoryPackageReader Reader(Fixture f) => new(f.Store.Uow.Object, new ChildProfileAccessGuard(f.Store.Uow.Object));

private static int Calls<T>(Fixture f, string method) where T : BaseEntity =>
    Mock.Get(f.Store.Uow.Object.Repository<T>()).Invocations.Count(x => x.Method.Name == method);
```

Xóa lịch sử gọi bằng `Mock.Get(f.Store.Uow.Object.Repository<MediaAsset>()).Invocations.Clear()` sau khi chuẩn bị dữ liệu, trước khi gọi hàm cần đo.

| Test | Chuẩn bị | Khẳng định |
|---|---|---|
| `Manifest_check_loads_media_in_one_query(bool listening)` (Theory) | 5 media. `listening`: thêm một `ListeningInteraction` cùng `StoryVersionId` và `ParentStoryPackageId`, `TargetAge = null`, đưa id vào `ListeningIds` | `AuthorizeAsync(3, grant.Id)` qua; `Calls<MediaAsset>(f, "FindAsync") == 1`; `Calls<MediaAsset>(f, "FirstOrDefaultAsync") == 0` |
| `Manifest_check_without_media_does_not_query_media` | `SetMedia(p, [])` | Qua; cả hai số lần gọi bằng 0 |
| `Manifest_check_rejects_unusable_media(string problem)` (Theory: `missing`, `deleted`, `not-ready`, `not-passed`, `no-url`) | Làm hỏng media cuối theo `problem` | `ConflictException`, `Message == "PACKAGE_MEDIA_UNAVAILABLE"` |
| `Manifest_check_rejects_foreign_learning_media` | Media cuối có `ParentStoryPackageId = 999`, `Type = MediaType.VocabularyAudio` | `ConflictException`, `Message == "PACKAGE_MANIFEST_INVALID"` |
| `Manifest_check_accepts_repeated_ids` | `SetMedia` với một id lặp hai lần | Không ném lỗi |

- [ ] **Step 2: Chạy, xác nhận test đếm truy vấn fail**

```powershell
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ParentStoryPackageTests.Manifest_check"
```

Mong đợi: `loads_media_in_one_query` fail vì đang gọi `FirstOrDefaultAsync` 5 lần. Các test còn lại pass vì chúng giữ hành vi hiện có.

- [ ] **Step 3: Sửa `ValidateManifestAsync`**

- `EnsureAssetUsable` chứa nguyên hai điều kiện trong thân vòng lặp hiện tại, đúng thứ tự và mã lỗi. `asset` null là `PACKAGE_MEDIA_UNAVAILABLE`.
- Nạp media một lần thành danh sách, dựng dictionary theo id, rồi duyệt `manifest.MediaAssetIds` theo thứ tự cũ và gọi `EnsureAssetUsable`. Manifest không có media thì dùng danh sách rỗng, không truy vấn.
- Phần bài nghe dựng `ProxyAsset(x, 0)` từ danh sách đã nạp, giữ thứ tự dòng. Xóa truy vấn `MediaAsset` thứ hai.

- [ ] **Step 4: Chạy lại, cả nhóm gói gia đình**

```powershell
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ParentStoryPackageTests"
```

Mong đợi: tất cả pass.

---

### Task 2: Tải một file chỉ kiểm tra file đó (R2)

**Việc này làm gì (nói dễ hiểu):** Mỗi khi bé tải một tranh hoặc đoạn đọc, hệ thống đang kiểm tra lại toàn bộ gói hai lần. Task này chỉ kiểm tra quyền của bé và đúng file cần tải. Hệ thống vẫn kiểm tra lại sau khi đọc file, để phụ huynh thu hồi giữa chừng thì file không được trả ra.

**Cần thêm / còn thiếu:**
- Đã có: `AuthorizeAsync`, `EnsureAssetUsable` (Task 1), API tải file với `NoStore`.
- Cần thêm: `AuthorizeAssetAsync`; controller gọi hàm này trước và sau khi đọc storage.
- Còn thiếu / ngoài phạm vi: API tải file phía phụ huynh (`ParentPackageAssetsController`).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ParentAuthoring/ParentStoryPackageReader.cs`
- Modify: `src/Core/StoryPlatform.Api/Controllers/ChildPackageAssetsController.cs`
- Test: `tests/StoryPlatform.UnitTests/ParentStoryPackageTests.Boundary.cs`

**Interfaces:**
- Consumes: `EnsureAssetUsable`, helper `DeliveredAssets`, `SetMedia`, `Reader`, `Calls` (Task 1).
- Produces:
  - `public Task<MediaAsset> AuthorizeAssetAsync(int childId, int grantId, int assetId, CancellationToken ct)`
  - `private Task<(ParentStoryPackage Package, ParentStoryOperation Grant, Story Story, StoryVersion Version)> AuthorizePackageAsync(int childId, int grantId, CancellationToken ct)`
  - `ChildPackageAssetsController(ParentStoryPackageReader reader, IMediaStorage storage)`

- [ ] **Step 1: Viết test**

Helper `AssetController(Fixture f, IMediaStorage storage, int childId = 3)` dựng controller với `ControllerContext` có claim `ClaimTypes.NameIdentifier = childId`. `storage` là `Mock<IMediaStorage>`, `ReadAsync` trả `new GeneratedMedia([1, 2, 3], "image/png")`. "Không đọc storage" nghĩa là `Verify(ReadAsync, Times.Never)`.

| Test | Chuẩn bị | Khẳng định |
|---|---|---|
| `Asset_download_returns_the_file` | 3 media, tải media đầu | `FileContentResult` có đúng bytes, `ContentType == "image/png"`, `EnableRangeProcessing == true`; `storage.ReadAsync` nhận đúng `Url` |
| `Asset_download_does_not_load_the_rest_of_the_package` | 5 media, xóa lịch sử gọi | `Calls<MediaAsset>`: `FindAsync == 0`, `FirstOrDefaultAsync == 2` |
| `Asset_download_survives_another_broken_asset` | Media thứ hai `Status = Failed` | Tải media đầu thành công; `Reader(f).AuthorizeAsync(3, grant.Id)` ném `PACKAGE_MEDIA_UNAVAILABLE` |
| `Asset_download_rejects_an_unusable_file` (Theory: `deleted`, `not-ready`, `not-passed`, `no-url`) | Làm hỏng chính file cần tải | `PACKAGE_MEDIA_UNAVAILABLE`; không đọc storage |
| `Asset_download_hides_files_outside_the_grant` (Theory: `outside-manifest`, `other-child`, `revoked`) | Id ngoài manifest; controller với `childId = 4`; `grant.RevokedAt` có giá trị | `NotFoundException`; không đọc storage |
| `Asset_download_rejects_an_invalid_manifest` (Theory: `null-media`, `broken-json`) | `SetMedia(p, null!)`; `ManifestJson = "{"` | `PACKAGE_MANIFEST_INVALID`; không đọc storage |
| `Asset_download_rejects_a_moderator_block` | Thêm `ModerationItem { StoryId, StoryVersionId, ItemType = GrayZoneStory, Status = Blocked }` | `ConflictException` `SAFETY_MODERATION_REQUIRED`; không đọc storage |
| `Asset_download_rechecks_after_reading_storage` (Theory: `revoked`, `policy`, `stale`) | Trong callback của `ReadAsync`: đặt `grant.RevokedAt`; đặt `MaxStoryLength = 10` cho chính sách của bé 3; đặt `p.Status = "Stale"` | Lần lượt `NotFoundException`; `ConflictException` `CHILD_CONTEXT_CHANGED`; `NotFoundException`. `ReadAsync` được gọi đúng một lần |

- [ ] **Step 2: Chạy, xác nhận fail**

```powershell
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ParentStoryPackageTests.Asset_download"
```

Mong đợi: không biên dịch được vì constructor controller chưa đổi.

- [ ] **Step 3: Sửa `ParentStoryPackageReader`**

- `AuthorizePackageAsync` là thân `AuthorizeAsync` hiện tại, trừ dòng gọi `ValidateManifestAsync`.
- `AuthorizeAsync` gọi `AuthorizePackageAsync` rồi `ValidateManifestAsync`; chữ ký và kết quả không đổi.
- `AuthorizeAssetAsync` chạy đúng thứ tự 5 bước ở R2 của spec. `JsonException`, manifest null hoặc `MediaAssetIds` null thành `ConflictException("PACKAGE_MANIFEST_INVALID")`. Đọc file bằng `FirstOrDefaultAsync(x => x.Id == assetId && !x.IsDeleted)`, rồi gọi `EnsureAssetUsable`.

- [ ] **Step 4: Sửa controller**

Gọi `AuthorizeAssetAsync`, `storage.ReadAsync(asset.Url!)`, gọi lại `AuthorizeAssetAsync`, rồi trả file. Giữ route, policy, `ResponseCache`, `enableRangeProcessing` và comment giải thích lần kiểm tra thứ hai. Bỏ `IUnitOfWork` và các `using` thừa.

- [ ] **Step 5: Chạy lại**

```powershell
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ParentStoryPackageTests|FullyQualifiedName~ChildFeatureTests|FullyQualifiedName~Authorization"
```

Mong đợi: tất cả pass; `endpoint-authorization.snapshot.json` không đổi.

---

### Task 3: Lấy nội dung truyện không kiểm tra gói hai lần (R3)

**Việc này làm gì (nói dễ hiểu):** Khi mở nội dung truyện, hệ thống kiểm tra gói rồi ngay sau đó kiểm tra lại y hệt. Task này bỏ lần thứ hai. Truyện đã bị thu hồi vẫn bị chặn như trước.

**Cần thêm / còn thiếu:**
- Đã có: `RequireSessionAsync` đã kiểm tra gói nhưng bỏ kết quả.
- Cần thêm: hàm trả cả phiên và gói đã kiểm tra.
- Còn thiếu / ngoài phạm vi: tín hiệu 8 giây không đổi logic, chỉ nhanh hơn nhờ Task 1; các service khác của bé.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildReadingService.cs` (`RequireSessionAsync`, `GetContentAsync`)
- Test: `tests/StoryPlatform.UnitTests/ParentStoryPackageTests.Boundary.cs`

**Interfaces:**
- Consumes: helper của Task 1. `DeliveredSession` tạo phiên id `100` của bé `3`.
- Produces: `private Task<(ReadingSession Session, ParentStoryPackage? Package)> RequireSessionWithPackageAsync(int childProfileId, int sessionId, CancellationToken ct)`

- [ ] **Step 1: Viết test**

Dựng service: `new ChildReadingService(f.Store.Uow.Object, Mock.Of<IChildRoadmapEligibility>(), Mock.Of<IChildRoadmapProgressRecorder>(), Mock.Of<IChildRewardService>())`.

| Test | Khẳng định |
|---|---|
| `Family_content_checks_the_package_once` | Sau khi xóa lịch sử gọi của `ParentStoryPackage`, `GetContentAsync(3, 100)` trả `SessionId == 100`, `StoryId == f.StoryId`, số `Scenes` bằng số `StoryScene` của phiên bản; `Calls<ParentStoryPackage>(f, "FirstOrDefaultAsync") == 1` |
| `Revoked_family_story_stops_content_and_signal` | Đặt `grant.RevokedAt`; `GetContentAsync(3, 100)` và `GetSignalAsync(3, 100)` đều ném `NotFoundException` |

- [ ] **Step 2: Chạy, xác nhận fail**

```powershell
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Family_content_checks|FullyQualifiedName~Revoked_family_story_stops"
```

Mong đợi: test đầu fail vì đọc gói 2 lần; test sau pass.

- [ ] **Step 3: Sửa service**

- Chuyển thân `RequireSessionAsync` sang `RequireSessionWithPackageAsync`, giữ thứ tự: đọc phiên, `ForSessionAsync`, `EnsureParentStoryGrantAsync`. `RequireSessionAsync` gọi hàm này và trả `Session`.
- `GetContentAsync` lấy `(session, parentPackage)` từ hàm mới và bỏ lần gọi `ForSessionAsync` riêng. Các kiểm tra khác giữ nguyên thứ tự.

- [ ] **Step 4: Chạy lại**

```powershell
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ParentStoryPackageTests|FullyQualifiedName~ReadingSessions"
```

Mong đợi: tất cả pass.

---

### Task 4: Xét điều kiện cả trang truyện một lần (R4)

**Việc này làm gì (nói dễ hiểu):** Danh sách truyện của bé phải lọc theo tuổi, chủ đề bị chặn và độ dài. Hiện nay hệ thống đọc lại chính sách của bé cho từng truyện. Task này đọc một lần cho cả trang, dùng đúng bộ quy tắc cũ. Truyện không được xác nhận hợp lệ thì bị ẩn.

**Cần thêm / còn thiếu:**
- Đã có: `EvaluateAsync` với đủ quy tắc; `ParentStorySelection.ExistsAsync`; harness test có sẵn chính sách, chủ đề, lựa chọn của phụ huynh.
- Cần thêm: `FindEligibleIdsAsync`; hàm tìm lựa chọn của phụ huynh cho nhiều truyện; danh sách truyện dùng hàm mới.
- Còn thiếu / ngoài phạm vi: các vòng lặp xét điều kiện trong lộ trình và màn giao truyện cho nhiều bé.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/Interfaces/IChildRoadmapEligibility.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/Services/ChildRoadmapEligibility.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/Services/ParentStorySelection.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildStoryBrowseService.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ChildRoadmaps/ChildRoadmapEligibilityTests.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ReadingSessions/ChildStoryBrowseServiceTests.cs`
- Test: `tests/StoryPlatform.IntegrationTests/Postgres/PlanBenefitsPostgresTests.cs`

**Interfaces:**
- Produces:
  - `Task<IReadOnlySet<int>> IChildRoadmapEligibility.FindEligibleIdsAsync(ChildProfile child, IReadOnlyCollection<Story> stories, CancellationToken cancellationToken = default)`, không có cài đặt mặc định trong interface.
  - `public static Task<HashSet<int>> ParentStorySelection.FindStoryIdsAsync(IUnitOfWork unitOfWork, int childId, IReadOnlyCollection<int> storyIds, CancellationToken ct)`

- [ ] **Step 1: Viết test cho `ChildRoadmapEligibility`**

| Test | Chuẩn bị | Khẳng định |
|---|---|---|
| `FindEligibleIds_MatchesEvaluatingEachStory` | Chính sách giới hạn 100 từ, chặn chủ đề 5. Các truyện: riêng hợp lệ; thư viện đúng tuổi; đã xóa; `Draft`; từ trình soạn; thư viện khác tuổi; thư viện khác tuổi đã chọn (`Source = Manual`, `Waiting`); thư viện khác tuổi được chọn cho **bé khác**; thư viện khác tuổi có lựa chọn `Removed`; gắn chủ đề 5; dài 101 từ | Tập trả về bằng tập id có `EvaluateAsync == null`, và bằng đúng 3 id: riêng hợp lệ, thư viện đúng tuổi, khác tuổi đã chọn |
| `FindEligibleIds_UsesTheSameQueriesForOneAndTwentyStories` | Có chính sách và luật; toàn truyện thư viện khác tuổi | Tổng số lần gọi `FindAsync`, `FirstOrDefaultAsync`, `ExistsAsync` trên `SafetyPolicy`, `SafetyPolicyCategory`, `StoryCategory`, `ChildRoadmapItem` với 1 truyện bằng với 20 truyện, và mỗi bảng tối đa 1 |
| `FindEligibleIds_EmptyList_DoesNotQuery` | Danh sách rỗng | Tập rỗng; tổng số lần gọi trên bằng 0 |
| `FindEligibleIds_NoPolicy_SkipsTopicAndLength` | Không có chính sách; truyện gắn chủ đề 5, dài 50.000 ký tự | Truyện có trong tập |

Truyện `Draft` có thể nằm trong danh sách truyền vào; hàm không được giả định nơi gọi đã lọc.

- [ ] **Step 2: Viết test cho `ChildStoryBrowseService`**

Trong constructor, thêm setup cho `FindEligibleIdsAsync`: với từng truyện, gọi `_eligibility.Object.EvaluateAsync(...)` và gom id có kết quả null. Như vậy test cũ giữ nguyên ý nghĩa.

| Test | Khẳng định |
|---|---|
| `SearchAsync_ChecksThePageOnce_AndHidesStoriesNotReturned` | Setup trả tập chỉ có một trong hai truyện: chỉ truyện đó hiện; `FindEligibleIdsAsync` gọi `Times.Once`; `EvaluateAsync` gọi `Times.Never` |
| `SearchAsync_NoEligibleStory_KeepsTotalCount` | Setup trả tập rỗng: `Items` rỗng, `TotalCount` bằng số truyện khớp bộ lọc |

- [ ] **Step 3: Chạy, xác nhận fail**

```powershell
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ChildRoadmapEligibilityTests|FullyQualifiedName~ChildStoryBrowseServiceTests"
```

Mong đợi: không biên dịch được vì chưa có `FindEligibleIdsAsync`.

- [ ] **Step 4: Sửa `ParentStorySelection` và `ChildRoadmapEligibility`**

- `FindStoryIdsAsync` dùng một `FindAsync` với cùng điều kiện như `ExistsAsync`, thêm `storyIds.Contains(item.StoryId)` trên `List<int>`.
- Tách quy tắc thành hàm static thuần, để `EvaluateCoreAsync` và hàm mới cùng gọi:
  - `AvailabilityProblem(Story? story, bool parentSelected)`: đã xóa, truyện từ trình soạn, đọc được lúc này.
  - `PolicyProblem(SafetyPolicy policy, IReadOnlyList<SafetyPolicyCategory> rules, IEnumerable<int> categoryIds, Story story)`: chủ đề, rồi độ dài.
- `EvaluateCoreAsync` giữ thứ tự kiểm tra và thời điểm truy vấn như hiện nay.
- `FindEligibleIdsAsync`: lọc theo `AvailabilityProblem`; đọc lựa chọn của phụ huynh chỉ khi có truyện mà `RoadmapAge.Matches` sai; hết ứng viên thì trả sớm; đọc chính sách; không có chính sách thì trả các ứng viên; đọc luật và chủ đề mỗi thứ một lần; lọc theo `PolicyProblem`.
- Copy XML doc của hàm mới từ R4 trong spec.

- [ ] **Step 5: Sửa `ChildStoryBrowseService` và lớp giả**

- `SearchAsync` gọi `FindEligibleIdsAsync(child, rows, cancellationToken)` một lần trước vòng lặp; trong vòng lặp bỏ qua truyện không có trong tập.
- `AllowAll` trong `PlanBenefitsPostgresTests.cs` trả mọi id của `stories`.

- [ ] **Step 6: Chạy lại**

```powershell
dotnet build
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ChildRoadmaps|FullyQualifiedName~ReadingSessions|FullyQualifiedName~ChildAccessCredentialServiceTests"
```

Mong đợi: build không lỗi (gồm cả IntegrationTests), test pass.

---

### Task 5: Kiểm chứng toàn bộ và tài liệu (Claude làm)

**Việc này làm gì (nói dễ hiểu):** Kiểm tra lại toàn bộ thay đổi trước khi giao cho người dùng commit. Phần này xác nhận không có gì khác bị hỏng và không có kiểm tra an toàn nào bị mất.

**Cần thêm / còn thiếu:**
- Đã có: bộ unit test, integration test và nhóm test Postgres chạy khi có `STORYPLATFORM_TEST_PG`.
- Cần thêm: kết quả chạy thật, đối chiếu diff với spec.
- Còn thiếu / ngoài phạm vi: đo CPU và thời gian phản hồi sau deploy; người dùng quyết định thời điểm deploy.

**Files:**
- Modify nếu cần: `docs/PARENT_MULTI_CHILD_PACKAGES_API_GUIDE.md`

- [ ] **Step 1: Chạy toàn bộ**

```powershell
dotnet build
dotnet test tests/StoryPlatform.UnitTests
dotnet test tests/StoryPlatform.IntegrationTests
```

Mong đợi: không có test fail. Ghi số test bị skip. Nếu test Postgres bị skip, báo rõ rằng truy vấn mới chưa chạy trên Postgres thật.

- [ ] **Step 2: Đối chiếu diff**

`git status` và `git diff` chỉ có file trong bảng File Structure, cùng spec và plan. Kiểm riêng ba điểm an toàn:
- Controller vẫn gọi `AuthorizeAssetAsync` sau `ReadAsync`.
- `AuthorizeAsync` vẫn gọi `ValidateManifestAsync`.
- `ChildStoryBrowseService` ẩn truyện không có trong tập hợp lệ.

- [ ] **Step 3: Tài liệu**

Đọc phần tải file cho bé trong `PARENT_MULTI_CHILD_PACKAGES_API_GUIDE.md`. Chỉ sửa câu nói rằng tải một file sẽ kiểm tra mọi media trong gói; không có câu nào như vậy thì giữ nguyên.

- [ ] **Step 4: Báo cáo** theo mẫu Created / Modified / Deleted / Tests / Notes.
