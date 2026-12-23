# Thư viện cộng đồng: đếm trong DB và chỉ lấy cột cần dùng — Kế hoạch triển khai

> **Thực thi:** theo `D:\University\Term9\SEP490\CLAUDE.md`, Codex code từng Task, Claude review và tự chạy test sau mỗi Task. Codex hết hạn mức đến 23:09 ngày 06/01/2027; Claude chỉ code thay khi người dùng cho phép riêng cho plan này.

**Goal:** Thống kê thư viện cộng đồng lấy tối đa một dòng cho mỗi truyện ở mỗi truy vấn, và chuông thông báo không hỏi server khi tab ẩn.

**Architecture:** Một extension `ReadListAsync` ở tầng Application chạy truy vấn EF bất đồng bộ qua `IAsyncEnumerable<T>`, không cần tham chiếu EF Core. `StoryService` dùng nó cho năm truy vấn thống kê và cho `GetStorySummaryAsync`. Frontend chỉ sửa effect hỏi định kỳ của `NotificationBell`.

**Tech Stack:** .NET 10, EF Core (Npgsql), xUnit, Moq; Next.js 16, React 19, Vitest.

**Spec:** `docs/superpowers/specs/2026-12-23-community-library-query-design.md` (repo Backend). Đọc spec trước khi code.

Task 1–3 ở repo `AI_Storytelling_Backend`, Task 4 ở repo `AI_Storytelling_Frontend`. Đường dẫn tính từ gốc repo đó. Mục của spec: Task 1 = B1, B3; Task 2 = B2; Task 3 = test PostgreSQL; Task 4 = F1.

## Global Constraints

- Không đổi route, DTO, schema, index, quyền, thời gian cache hay thứ tự sắp xếp. Không migration, không thêm package, không thêm hàm vào `IGenericRepository`.
- Điều kiện chọn truyện (`predicate`) trong `StoryService` giữ nguyên từng chữ.
- Các truy vấn trên cùng `DbContext` chạy lần lượt, không `Task.WhenAll`.
- Không làm tròn điểm trong SQL.
- Không bỏ `content` khỏi `GET /Story/community`.
- Không đổi giá trị mong đợi của test cũ. Test cũ hỏng thì dừng và báo.
- Không commit, push, tạo branch hay worktree khi người dùng chưa yêu cầu.
- Không đọc hay in nội dung `appsettings.*.json`, `.env`, connection string.
- Nếu `bin` bị Visual Studio khóa, thêm `--artifacts-path <thư mục tạm ngoài repo>` vào lệnh build và test.

## Review Focus

Các trường hợp spec chưa nêu test riêng, đã gán vào Task:

1. Request bị hủy **giữa lúc** đang đọc các dòng, không chỉ trước khi bắt đầu: dừng ở dòng kế tiếp (Task 1).
2. Truyện nằm ngoài trang có rất nhiều lượt đọc: không được cộng vào truyện trong trang (Task 2).
3. Gợi ý cho bé dùng chung hàm thống kê: vẫn có đủ lượt đọc, điểm sao và cờ quiz (Task 2).
4. API đếm thông báo lỗi khi tab vừa hiện lại: giữ số cũ, không tải lại danh sách (Task 4).
5. Tab đang ẩn khi chuông vừa được dựng: vẫn tải số chưa đọc lần đầu (Task 4).

## File Structure

| Repo | Hành động | Đường dẫn | Task |
|---|---|---|---|
| Backend | Create | `src/Core/StoryPlatform.Application/Common/QueryableExtensions.cs` | 1 |
| Backend | Create | `tests/StoryPlatform.UnitTests/QueryableExtensionsTests.cs` | 1 |
| Backend | Modify | `src/Core/StoryPlatform.Application/Features/Stories/Services/StoryService.cs` | 1, 2 |
| Backend | Modify | `tests/StoryPlatform.UnitTests/ParentStoryReadAccessTests.cs` | 1 |
| Backend | Modify | `tests/StoryPlatform.UnitTests/StoryScopeBoundaryTests.cs` | 2 |
| Backend | Create | `tests/StoryPlatform.IntegrationTests/Postgres/CommunityLibraryPostgresTests.cs` | 3 |
| Frontend | Modify | `src/app/components/shell/NotificationBell.tsx` | 4 |
| Frontend | Modify | `src/tests/unit/components/notificationBell.test.tsx` | 4 |

---

### Task 1: `ReadListAsync` và `GetStorySummaryAsync`

**Interfaces — Produces:** `public static Task<List<T>> StoryPlatform.Application.Common.QueryableExtensions.ReadListAsync<T>(this IQueryable<T> query, CancellationToken cancellationToken)`

- [ ] **Step 1: Viết test cho extension** trong `QueryableExtensionsTests.cs`. Tạo lớp test `AsyncOnlyQuery<T> : IQueryable<T>, IAsyncEnumerable<T>`: `GetEnumerator()` ném `InvalidOperationException`; `GetAsyncEnumerator(token)` trả lần lượt từng phần tử, gọi `token.ThrowIfCancellationRequested()` trước mỗi phần tử, và gọi `Action<int>? onRead` sau mỗi phần tử.

```csharp
[Fact] public async Task In_memory_query_keeps_rows_and_order() =>
    Assert.Equal([3, 1, 2], await new[] { 3, 1, 2 }.AsQueryable().ReadListAsync(default));

[Fact] public async Task Async_source_is_read_without_the_sync_enumerator() =>
    Assert.Equal([1, 2], await new AsyncOnlyQuery<int>([1, 2]).ReadListAsync(default));

[Fact] // cả hai loại nguồn
public async Task Cancelled_token_stops_before_reading()
{
    var token = new CancellationToken(canceled: true);
    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new[] { 1 }.AsQueryable().ReadListAsync(token));
    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new AsyncOnlyQuery<int>([1]).ReadListAsync(token));
}

[Fact]
public async Task Cancelling_midway_stops_at_the_next_row()
{
    using var source = new CancellationTokenSource();
    var read = 0;
    var query = new AsyncOnlyQuery<int>([1, 2, 3], _ => { read++; source.Cancel(); });
    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => query.ReadListAsync(source.Token));
    Assert.Equal(1, read);
}
```

- [ ] **Step 2: Viết test cho summary** trong `ParentStoryReadAccessTests.cs`: `Summary_StopsWhenTheRequestIsCancelled`, gọi `GetStorySummaryAsync(Me, new CancellationToken(canceled: true))` và mong `OperationCanceledException`. Test này pass sẵn vì code cũ cũng kiểm tra token; nó giữ hành vi khi đổi code.
- [ ] **Step 3: Chạy, xác nhận chưa build được** vì chưa có `ReadListAsync`.
- [ ] **Step 4: Viết extension** theo spec B1. Hàm phải là `async` để lỗi hủy nằm trong `Task`.
- [ ] **Step 5: Sửa `GetStorySummaryAsync`** thành `async`, thay `ToList()` bằng `await ...ReadListAsync(cancellationToken)`, bỏ `ThrowIfCancellationRequested()` thừa và `Task.FromResult`.
- [ ] **Step 6: Chạy test**

```powershell
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~QueryableExtensionsTests|FullyQualifiedName~ParentStoryReadAccessTests"
```

Mong đợi: tất cả pass, gồm hai test `Summary_*` cũ.

---

### Task 2: Thống kê thư viện cộng đồng

**Interfaces — Consumes:** `ReadListAsync` của Task 1.

- [ ] **Step 1: Viết test** trong `StoryScopeBoundaryTests.cs`. Các test dùng `ReadOnlyRepo`, `PagedStoryRepo` và `Service` đang có; test cần `Verify` thì tự dựng `Mock<IUnitOfWork>` để giữ được các mock repository.

| Test | Kiểm tra |
|---|---|
| `CommunityList_Statistics_AreNotLoadedAsRows` | Một truyện có lượt đọc, lượt thích, đánh giá, quiz và audio. `FindAsync` trên `ReadingSession`, `ReadingProgress`, `StoryRating`, `StoryVersion`: `Times.Never` |
| `CommunityList_EmptyPage_SkipsStatistics` | `PageIndex = 5` với một truyện: `Items` rỗng, `TotalCount = 1`; `Query()` và `FindAsync` trên `StoryVersion`, `QuizItem`, `MediaAsset`: `Times.Never`; `FindAsync` trên `ReadingSession`, `ReadingProgress`, `StoryRating`: `Times.Never` |
| `CommunityList_RoundsAverageRatingAwayFromZero` | Điểm 4, 4, 4, 5 cho `AverageRating = 4.3`, `RatingCount = 4` |
| `CommunityList_IgnoresActivityOfStoriesOutsideThePage` | `PageSize = 1`; truyện ngoài trang có 5 lượt đọc; truyện trong trang vẫn `ViewCount = 1` |
| `Recommended_IncludesStatistics` | Truyện được gợi ý có `ViewCount = 2`, `AverageRating = 5`, `HasQuiz = true` |

`Query()` trên ba repository đầu không kiểm tra `Times.Never` ở trang rỗng, vì `CommunityOrder` cũng gọi nó để dựng thứ tự sắp xếp.

Test cuối cần truyền lượt đọc, đánh giá, phiên bản và quiz vào hàm dựng `RecommendationService` đang có: thêm tham số tùy chọn, mặc định rỗng.

- [ ] **Step 2: Chạy, xác nhận hai test đầu fail** vì `FindAsync` đang được gọi. Ba test sau có thể pass sẵn; chúng giữ hành vi.
- [ ] **Step 3: Sửa `BuildCommunityDtosAsync`** theo spec B2:
  - Đầu hàm: `if (items.Count == 0) return [];`
  - Lượt đọc và lượt thích: `Query().Where(...).GroupBy(x => x.StoryId).Select(g => new { StoryId = g.Key, Count = g.Count() })`, rồi `ReadListAsync`, rồi `ToDictionary`.
  - Đánh giá: giữ điều kiện hiện có, lấy thêm `Sum = g.Sum(x => x.Rating)`; làm tròn ở C# đúng công thức trong spec.
  - `withQuiz`, `withHighlight`: đổi `FindAsync(predicate)` thành `Query().Where(predicate).Select(version => version.StoryId)`, rồi `ReadListAsync`, rồi `ToHashSet`.
- [ ] **Step 4: Chạy test**

```powershell
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~StoryScopeBoundaryTests"
```

Mong đợi: tất cả pass, không sửa kết quả mong đợi của test cũ.

- [ ] **Step 5: In SQL (Claude làm khi review).** Dùng `ToQueryString()` với provider Npgsql trong project tạm ngoài repo. Ba truy vấn đếm có `GROUP BY`; hai truy vấn phiên bản chỉ chọn `StoryId`.

---

### Task 3: Test trên PostgreSQL thật

- [ ] **Step 1: Viết `CommunityLibraryPostgresTests.cs`** theo mẫu `ManualLearningCarryOverPostgresTests` (`AuthoringGuidePostgresFixture`, `[PostgresFact]`, `UnitOfWork` thật).

Dữ liệu của truyện A: 3 lượt đọc; 1 lượt thích; đánh giá 4, 4, 5 đang hiện và 1 đánh giá 1 sao đã ẩn, từ bốn người khác nhau (`ParentUserId`, `ModeratorId`, `SecondModeratorId`, `AdministratorId`); 1 quiz chung; 1 audio `TtsAudio` Ready có `WordTimings`. Truyện B không có gì. Cả hai là truyện Creator đã công khai, có phiên bản hiện hành.

Ràng buộc DB khi tạo dữ liệu:
- `ReadingSession` cần đúng một trong hai: `ChildAccessCredentialId` hoặc `SupervisorSessionId`. Mẫu: `StorytellingAiDispatchLimiterPostgresTests.cs`.
- `TtsAudio` bắt buộc có `StorySegmentId`.
- Mỗi người chỉ đánh giá một truyện một lần.

| Test | Kết quả mong đợi |
|---|---|
| `Community_list_counts_match_the_database` | A: `(3, 1, 4.3, 3, true, true)`; B: `(0, 0, null, 0, false, false)` theo thứ tự `ViewCount, FavoriteCount, AverageRating, RatingCount, HasQuiz, HasWordHighlight` |
| `Story_summary_counts_by_group` | Hai truyện AI `Ready` và một truyện AI `Draft` của phụ huynh: hai nhóm, số lượng 2 và 1 |

- [ ] **Step 2: Chạy**

```powershell
dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~CommunityLibraryPostgresTests"
```

Mong đợi: pass khi có `STORYPLATFORM_TEST_PG`; nếu không có thì bị bỏ qua, và báo cáo phải ghi rõ là **chưa kiểm chứng trên PostgreSQL thật**.

---

### Task 4: Chuông thông báo khi tab ẩn

- [ ] **Step 1: Viết test** trong `notificationBell.test.tsx`, nhóm `NotificationBell khi ẩn tab`. Mở rộng `document` giả: có `visibilityState`, và lưu listener theo tên sự kiện để test gọi được. Dùng `vi.useFakeTimers({ toFake: ["setInterval", "clearInterval"] })` để `flush` vẫn chạy bằng `setTimeout` thật; trả lại timer thật trong `afterEach`.

| Test | Kiểm tra |
|---|---|
| Tab ẩn thì không hỏi định kỳ | Sau khi dựng, ẩn tab, tiến 180 giây: số lần gọi `unreadNotificationCount` không tăng |
| Tab hiện thì vẫn hỏi mỗi phút | Tiến 60 giây: tăng đúng 1 |
| Mở lại tab thì hỏi ngay, số tăng thì tải lại | Số chưa đọc 37 → 38, phát `visibilitychange`: gọi đếm 1 lần và `notificationsPage` thêm 1 lần |
| Mở lại tab, số không đổi | Gọi đếm 1 lần, `notificationsPage` không gọi thêm |
| Mở lại tab, API đếm lỗi (`null`) | Chuông vẫn ghi 37 chưa đọc, `notificationsPage` không gọi thêm |
| Dựng khi tab đang ẩn | Vẫn gọi đếm lần đầu |
| Gỡ chuông | Listener `visibilitychange` được gỡ; tiến 60 giây không gọi thêm |

- [ ] **Step 2: Chạy, xác nhận fail** ở test ẩn tab và mở lại tab.
- [ ] **Step 3: Sửa effect hỏi định kỳ** (`NotificationBell.tsx`, effect có `setInterval`): bỏ qua lượt khi `document.visibilityState === "hidden"`; thêm listener `visibilitychange` gọi `poll()` khi tab không ẩn; cleanup gỡ cả hai. So sánh với `"hidden"`, không so với `"visible"`, để môi trường không có thuộc tính này vẫn hỏi như cũ. Sửa câu chú thích đầu component cho khớp.
- [ ] **Step 4: Chạy test**, trong thư mục `src`:

```powershell
npx vitest run tests/unit/components/notificationBell.test.tsx
```

Mong đợi: tất cả pass, gồm bốn test phân trang cũ.

---

### Task 5: Kiểm chứng cuối (Claude)

- [ ] Backend: `dotnet build StoryPlatform.sln`, rồi `dotnet test` cho cả ba project `StoryPlatform.UnitTests`, `StoryPlatform.IntegrationTests`, `StoryPlatform.AI.UnitTests`. Không có test fail.
- [ ] Frontend, trong `src`: `npm test`, `npm run lint`, `npm run typecheck:strict`, `npm run build`.
- [ ] `git status` và `git diff` ở hai repo: chỉ có file trong bảng File Structure, spec và plan.
- [ ] Đối chiếu từng dòng mục 5 và mục 6 của spec.
- [ ] Báo cáo theo mẫu Created / Modified / Deleted / Tests / Notes, ghi rõ phần nào chưa kiểm chứng.

## Triển khai

Hai PR độc lập, thứ tự nào cũng được. Backend merge vào `main` là tự deploy, nên chạy test PostgreSQL trước khi merge.
