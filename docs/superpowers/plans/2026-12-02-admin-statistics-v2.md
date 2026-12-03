# Thống kê Admin v2 (bản trình bày bảo vệ) — Kế hoạch triển khai Backend

> **For agentic workers:** Người triển khai là Codex (`codex exec`), mỗi lần một Task, theo `D:\University\Term9\SEP490\CLAUDE.md`. Claude review diff và tự chạy test sau mỗi Task. Steps dùng checkbox (`- [ ]`). Không commit. Không chạy script SQL hay lệnh DB nào (`AGENTS.md` mục "Database migrations").

**Goal:** Thay 5 API thống kê theo bảng dữ liệu bằng 5 API theo câu hỏi trình bày (`overview`, `learning`, `ai-safety`, `revenue`, `creators`), thêm `meta`, thêm chuỗi kỳ trước để vẽ chồng; viết hai script SQL nạp/gỡ dữ liệu demo 6 tháng.

**Architecture:**
- Giữ `AdminStatisticsController`, `StatBuckets`, `AdminStatisticsService` (partial, mỗi tab một file).
- File mới `AdminStatisticsService.Shared.cs`: dựng `Series`/`PreviousSeries` và các khái niệm dùng chung (lượt đọc hoàn thành, bé hoạt động, phụ huynh hoạt động…), để mọi tab ra cùng một số.
- Xoá tab `users`, `content`, `credits` sau khi đã chuyển phần dùng lại.
- Hai script PostgreSQL trong `Database/Demo/`.
- Không có migration.

**Tech Stack:** .NET 10 / ASP.NET Core, EF Core (`IGenericRepository<T>.Query()` / `FindAsync`), xUnit, `InMemoryUnitOfWork`, `ApiFactory`; PostgreSQL / psql.

**Spec:** `docs/superpowers/specs/2026-12-02-admin-statistics-v2-design.md` (dựa trên `2026-12-01-admin-statistics-design.md` cho phần chung).

## Global Constraints

- **Quyền:** mọi action có `[HasPermission(Permissions.Admin.BusinessReportView)]`.
- **Giữ nguyên `StatBuckets.cs`:** kỳ UTC, `to` tính cả ngày, ngưỡng `groupBy` 31/182 ngày, giới hạn 731 ngày và 120 điểm với đúng message 400 v1, kỳ trước liền trước cùng độ dài, `ChangePercent` 1 chữ số và null khi `Previous = 0`.
- **`PreviousSeries`:** null khi `compare=false`; chia `PreviousPeriod` bằng cùng `groupBy`; cùng tập khoá với `Series`.
- **`Series`:** chứa đúng tập khoá ghi ở spec mục 5 cho từng tab. Khoá tỉ lệ tính lại theo từng điểm; điểm không có mẫu số → 0.
- **Một định nghĩa cho mỗi khái niệm** (spec mục 4.3), tính bằng hàm trong `AdminStatisticsService.Shared.cs`.
- **Tỉ lệ:** làm tròn 1 chữ số thập phân với `MidpointRounding.AwayFromZero`; mẫu số 0 → `Value = 0`.
- **EF:** không dùng `array.Contains(x)` trong biểu thức EF (C# 14 ràng vào `MemoryExtensions.Contains(ReadOnlySpan)` → 500). Dùng `List<T>`.
- **Không sửa:** `BusinessReportController`, các API `admin/revenue|accounts|creators`, `Database/Seed`, `Seed-Database.ps1`, migration.
- **An toàn trẻ em (script demo):** bé chỉ thấy được truyện có nội dung đã qua người duyệt (spec mục 6.3).
- Không đọc, in hay chép `appsettings.*.json`, `.env`, connection string.

## Review Focus

1. **Cùng một khái niệm, hai tab.** `completedReadings` và `activeChildren` của `overview` phải bằng của `learning` (không lọc) cho cùng kỳ. Test ở Task 3.
2. **Kỳ tuần bắt đầu giữa tuần.** `from = 2026-11-26`, `to = 2026-12-09`, `groupBy=week`: `Series` có 3 điểm, `PreviousSeries` (12/11–25/11) có 3 điểm với đầu/cuối cắt khác; tổng các điểm `PreviousSeries` của khoá cộng dồn bằng `Summary.Previous`. Test ở Task 1.
3. **Phiên có câu quiz chưa chấm.** Câu `IsCorrect = null` không vào mẫu số; phiên chỉ có câu chưa chấm không vào `quizScoreBands`. Test ở Task 3.
4. **Truyện nhập thủ công bị guardrail chặn.** `StoryGenerationRequest` của truyện `Source = Manual` với `GuardrailDecision = "Block"` không vào `guardrailBlocked` và `pipeline`. Test ở Task 4.
5. **Gỡ demo không đụng dữ liệu gốc.** Sau `load` rồi `remove`, số dòng mọi bảng bằng đúng trước khi `load`; truyện seed gốc còn nguyên. Kiểm ở Task 8 (Claude chạy).

---

### Task 1: Khung chung v2 — chuỗi kỳ trước và các khái niệm dùng chung

**Việc này làm gì (nói dễ hiểu):**
Chuẩn bị phần nền cho các tab mới. Mỗi biểu đồ sẽ có thêm đường của kỳ trước để vẽ chồng lên. Đồng thời gom các cách đếm dùng ở nhiều tab (lượt đọc xong, bé đang hoạt động, phụ huynh hoạt động, phụ huynh mới, doanh thu) vào một chỗ, để hai tab không bao giờ ra hai số khác nhau cho cùng một khái niệm.

**Cần thêm / còn thiếu:**
- Đã có: `StatBuckets` (Split, Previous, Metric), `AdminStatisticsBaseDto`, cách đếm `activeAccounts` trong `AdminStatisticsService.Users.cs`.
- Cần thêm: trường `PreviousSeries`; `StatFunnelStepDto`; hàm dựng chuỗi dùng chung; hàm đếm dùng chung; tách cách đếm phụ huynh hoạt động ra khỏi tab Người dùng.
- Còn thiếu / ngoài phạm vi: chưa có endpoint mới (Task 2–4); chưa xoá tab cũ (Task 6).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/AdminStatistics/DTOs/AdminStatisticsDtos.cs`
- Create: `src/Core/StoryPlatform.Application/Features/AdminStatistics/StatSeries.cs`
- Create: `src/Core/StoryPlatform.Application/Features/AdminStatistics/Services/AdminStatisticsService.Shared.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/AdminStatistics/Services/AdminStatisticsService.Users.cs` (gọi hàm dùng chung, kết quả không đổi)
- Test: `tests/StoryPlatform.UnitTests/Features/AdminStatistics/AdminStatisticsSharedTests.cs`

**Interfaces:**
- Produces:
  - `AdminStatisticsBaseDto.PreviousSeries : List<StatSeriesPointDto>?`
  - `public class StatFunnelStepDto { string Key; string Label; decimal Value; }`
  - Class thuần mới `public static class StatSeries` (file `Features/AdminStatistics/StatSeries.cs`, cạnh `StatBuckets.cs`; project không bật `InternalsVisibleTo` nên để `public` và test trực tiếp):
    - `(List<StatSeriesPointDto> Series, List<StatSeriesPointDto>? PreviousSeries) Build(StatWindow window, StatWindow? previous, StatGroupBy groupBy, Func<StatWindow, Dictionary<string, decimal>> valuesFor)`
    - `int CountCompletedReadings(IEnumerable<ReadingSession> sessions, StatWindow window)` — `Status = Completed`, `CompletedAt` trong `[From, ToExclusive)`
    - `int CountActiveChildren(IEnumerable<ReadingSession> sessions, StatWindow window)` — distinct `ChildProfileId`, `StartedAt` trong kỳ
    - `int CountNewParents(IEnumerable<UserAccount> users, StatWindow window)` — `Role = User`, `CreatedAt` trong kỳ
    - `decimal Rate(decimal numerator, decimal denominator)` — ×100, 1 chữ số, mẫu 0 → 0
  - Trong `AdminStatisticsService.Shared.cs` (private, test qua tab public):
    - `Task<IReadOnlyList<ReadingSession>> LoadReadingSessionsAsync(StatWindow span, CancellationToken ct)` — phiên có `StartedAt` **hoặc** `CompletedAt` trong `span`, bé không xoá mềm, kèm `Story` và `ChildProfile` để lọc
    - `Task<ActiveParentsResult> CountActiveParentsAsync(StatWindow window, IReadOnlyList<StatWindow> buckets, CancellationToken ct)`; `record ActiveParentsResult(int Total, IReadOnlyList<int> PerBucket)` — đúng cách đếm `activeAccounts` v1 với `Purchase = All`
  - `span` = hợp của kỳ trước (nếu có) và kỳ đang xem, để mỗi bảng chỉ truy vấn một lần.

- [ ] **Step 1: Viết test fail** trong `AdminStatisticsSharedTests` (gọi `StatSeries` trực tiếp; riêng ca phụ huynh hoạt động gọi qua `GetUsersAsync`):
  - `Build_CompareFalse_PreviousSeriesIsNull`
  - `Build_Week_MidWeekStart_PreviousSeriesHasOwnBuckets` — `from=2026-11-26`, `to=2026-12-09`, `week`: `Series` gồm `[26/11–29/11, 30/11–06/12, 07/12–09/12]`; `PreviousSeries` gồm `[12/11–15/11, 16/11–22/11, 23/11–25/11]`; mỗi điểm có cùng tập khoá.
  - `CountCompletedReadings_UsesCompletedAt_NotStartedAt` — phiên bắt đầu 30/11 23:50, xong 01/12 00:10 thuộc kỳ 01/12.
  - `CountActiveChildren_DistinctChildrenAnyStatus` — 3 phiên (Completed, Abandoned, Started) của 2 bé → 2.
  - `ActiveParents_UnchangedAfterExtraction` — dữ liệu có refresh token, `LastLoginAt` và phiên của bé trong/ngoài kỳ; `GetUsersAsync` (Purchase = All) trả `activeAccounts` bằng số tính tay ghi trong test, cả Summary lẫn từng điểm `Series`. Ca này viết và chạy pass **trước** khi tách hàm, để chứng minh kết quả không đổi.
  - `Rate_ZeroDenominator_ReturnsZero`, `Rate_RoundsAwayFromZero` — `Rate(1, 8) = 12.5m`, `Rate(1, 3) = 33.3m`.
- [ ] **Step 2: Chạy, thấy fail**
  `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~AdminStatistics"` → lỗi biên dịch / FAIL ở các test mới.
- [ ] **Step 3: Cài đặt** các hàm ở mục Interfaces. `StatSeries.Build` dùng `StatBuckets.Split` cho cả hai kỳ. `AdminStatisticsService.Users.cs` đổi sang gọi `CountActiveParentsAsync`.
- [ ] **Step 4: Chạy lại, tất cả pass**
  `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~AdminStatistics"` → PASS, kể cả toàn bộ test v1.

---

### Task 2: Tab Toàn cảnh — `GET /api/v1/AdminStatistics/overview`

**Việc này làm gì (nói dễ hiểu):**
Tab mở đầu buổi trình bày: cho biết trong kỳ có bao nhiêu phụ huynh và bé đang dùng, bao nhiêu lượt đọc xong, doanh thu bao nhiêu, và một phễu "phụ huynh mới đăng ký → tạo hồ sơ bé → bé đọc xong truyện → trả phí".

**Cần thêm / còn thiếu:**
- Đã có: các hàm dùng chung của Task 1; doanh thu `Paid` theo `PaidAt` trong `.Revenue.cs`.
- Cần thêm: DTO, service method, action controller, snapshot phân quyền, test unit + integration cho tab này.
- Còn thiếu / ngoài phạm vi: khối "Cần xử lý" là việc của frontend (dùng `adminTodo`), backend không trả.

**Files:**
- Create: `.../DTOs/OverviewStatsTabDtos.cs`, `.../Services/AdminStatisticsService.Overview.cs`
- Modify: `.../Interfaces/IAdminStatisticsService.cs`, `src/Core/StoryPlatform.Api/Controllers/AdminStatisticsController.cs`, `tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json`, `tests/StoryPlatform.IntegrationTests/Api/AdminStatisticsApiTests.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/AdminStatistics/OverviewStatsTabTests.cs`

**Interfaces:**
- Consumes: Task 1.
- Produces:
  - `public class OverviewStatsTabDto : AdminStatisticsBaseDto { List<StatFunnelStepDto> Funnel; }`
  - `Task<OverviewStatsTabDto> GetOverviewAsync(AdminStatisticsQueryDto query, CancellationToken cancellationToken = default)`
  - Summary/Series keys: `activeParents`, `activeChildren`, `completedReadings`, `revenue`, `newParents`.
  - Funnel keys theo thứ tự: `registered` "Đăng ký", `childCreated` "Tạo hồ sơ bé", `childRead` "Bé đọc xong truyện", `paid` "Trả phí".

- [ ] **Step 1: Viết test fail** (`OverviewStatsTabTests`):
  - `Summary_HasFiveKeys_AndSeriesHasSameKeys`
  - `Funnel_CountsParentsRegisteredInPeriod` — 3 phụ huynh đăng ký trong kỳ: P1 có bé đã đọc xong (trước kỳ cũng tính) và có Paid; P2 có bé chưa đọc; P3 không có bé nhưng có Paid; 1 phụ huynh đăng ký trước kỳ có đủ cả → funnel `[3, 2, 1, 2]`.
  - `Funnel_EmptyPeriod_AllStepsZero` — đủ 4 bước, mỗi bước 0.
  - `Revenue_EqualsRevenueTab` — cùng dữ liệu, `revenue` bằng `GetRevenueAsync` không lọc.
  - Integration (`AdminStatisticsApiTests`): `Overview_Admin_Returns200`, `Overview_Moderator_Returns403`, `Overview_NoToken_Returns401`, `Overview_ToBeforeFrom_Returns400` với message `"PeriodEnd không được trước PeriodStart."`.
- [ ] **Step 2: Chạy, thấy fail**
  `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~AdminStatistics|FullyQualifiedName~Authorization"` và `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~AdminStatisticsApiTests"`.
- [ ] **Step 3: Cài đặt** `GetOverviewAsync`, action `[HttpGet("overview")]` theo mẫu action `revenue` hiện có, thêm dòng snapshot `"AdminStatisticsController.Overview#GET overview"` theo đúng định dạng các dòng AdminStatistics hiện có.
- [ ] **Step 4: Chạy lại hai lệnh trên** → PASS.

---

### Task 3: Tab Bé học tập — `GET /api/v1/AdminStatistics/learning`

**Việc này làm gì (nói dễ hiểu):**
Trả lời câu "bé có tiến bộ không": số lượt đọc xong, thời gian đọc trung bình mỗi bé, tỉ lệ trả lời đúng quiz, số từ mới bé đã lưu; kèm phân bố điểm quiz, cảm nhận của bé sau khi đọc, độ tuổi và 10 truyện được đọc nhiều nhất. Lọc được theo độ tuổi và nguồn truyện (AI / thủ công).

**Cần thêm / còn thiếu:**
- Đã có: `ReadingSession`, `QuizAttempt`, `VocabularyNotebookEntry`; `TopStoryDto` trong `ContentStatsTabDtos.cs`; hàm dùng chung của Task 1.
- Cần thêm: query/DTO, service method, action, snapshot, test.
- Còn thiếu / ngoài phạm vi: `TopStoryDto` vẫn nằm ở `ContentStatsTabDtos.cs` tới Task 6.

**Files:**
- Create: `.../DTOs/LearningStatsTabDtos.cs`, `.../Services/AdminStatisticsService.Learning.cs`
- Modify: `IAdminStatisticsService.cs`, `AdminStatisticsController.cs`, snapshot, `AdminStatisticsApiTests.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/AdminStatistics/LearningStatsTabTests.cs`

**Interfaces:**
- Produces:
  - `public class LearningStatsQuery : AdminStatisticsQueryDto { List<AgeBand> AgeBands = []; List<StorySource> StorySources = []; }`
  - `public class LearningStatsTabDto : AdminStatisticsBaseDto { List<StatBreakdownRowDto> ByAgeBand, ByFeeling, QuizScoreBands; List<TopStoryDto> TopStories; }`
  - `Task<LearningStatsTabDto> GetLearningAsync(LearningStatsQuery query, CancellationToken cancellationToken = default)`
  - Summary/Series keys: `completedReadings`, `activeChildren`, `avgMinutesPerChild`, `quizAccuracy`, `wordsCollected`.
  - `ByAgeBand`: `Key` = tên enum `AgeBand`, `Label` = dạng chuỗi của truyện (`"6-8"`, `"9-10"`; lấy theo ánh xạ đang dùng trong code nếu có).
  - `ByFeeling` keys: `VeryLike`, `Like`, `Neutral`, `Dislike`, `None` (luôn 5 dòng). `QuizScoreBands` keys: `0-49`, `50-69`, `70-89`, `90-100` (luôn 4 dòng).
  - Từ vựng lọc `StorySources` qua `StoryVocabulary.StoryVersionId → StoryVersion.StoryId → Story.Source`.

- [ ] **Step 1: Viết test fail** (`LearningStatsTabTests`):
  - `CompletedReadingsAndActiveChildren_EqualOverview` — cùng dữ liệu, không lọc.
  - `AvgMinutesPerChild` — 2 bé, tổng 1.500 giây → `12.5`; không có bé → `0`.
  - `QuizAccuracy_IgnoresUngraded` — 3 đúng, 1 sai, 2 `IsCorrect = null` → `75.0`.
  - `QuizScoreBands_Boundaries` — phiên đúng 49% / 50% / 69% / 70% / 89% / 90% rơi đúng nhóm; phiên chỉ có câu chưa chấm không được đếm.
  - `ByFeeling_IncludesNone` — luôn 5 dòng, `Feeling = null` vào `None`.
  - `Filters_AgeBandsAndStorySources` — áp cho mọi số, kể cả `wordsCollected` qua `StoryVersion`.
  - `TopStories_TieBreakByStoryIdAsc_Max10`.
  - Integration: `Learning_Admin_Returns200`, `Learning_Moderator_Returns403`, `Learning_InvalidAgeBand_Returns400`.
- [ ] **Step 2: Chạy, thấy fail** (cùng hai lệnh Task 2).
- [ ] **Step 3: Cài đặt** method, action `[HttpGet("learning")]`, dòng snapshot.
- [ ] **Step 4: Chạy lại** → PASS.

---

### Task 4: Tab AI & an toàn — `GET /api/v1/AdminStatistics/ai-safety`

**Việc này làm gì (nói dễ hiểu):**
Cho hội đồng thấy truyện AI luôn qua người kiểm soát: bao nhiêu truyện AI được tạo, bao nhiêu được người duyệt, tỉ lệ duyệt, thời gian duyệt trung bình, bao nhiêu yêu cầu bị bộ lọc an toàn chặn tự động, cùng phễu "yêu cầu → qua kiểm tra tự động → đến người duyệt → được duyệt → sẵn sàng cho bé" và các báo cáo nội dung.

**Cần thêm / còn thiếu:**
- Đã có: `Story`, `StoryGenerationRequest.GuardrailDecision` (`Allow|Block|Inconclusive|Error`), `ModerationItem`, `ContentReport`; nhóm trạng thái truyện (`StatusGroup` trong `.Content.cs`).
- Cần thêm: query/DTO, service method, action, snapshot, test. Chuyển `StatusGroup` sang `Shared.cs` để dùng chung.
- Còn thiếu / ngoài phạm vi: phễu dùng trạng thái hiện tại, không dựng lịch sử (spec chấp nhận).

**Files:**
- Create: `.../DTOs/AiSafetyStatsTabDtos.cs`, `.../Services/AdminStatisticsService.AiSafety.cs`
- Modify: `IAdminStatisticsService.cs`, `AdminStatisticsController.cs`, `AdminStatisticsService.Content.cs` (bỏ `StatusGroup` đã chuyển), `AdminStatisticsService.Shared.cs`, snapshot, `AdminStatisticsApiTests.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/AdminStatistics/AiSafetyStatsTabTests.cs`

**Interfaces:**
- Produces:
  - `public class AiSafetyStatsQuery : AdminStatisticsQueryDto { List<StoryScope> Scopes = []; }`
  - `public class AiSafetyStatsTabDto : AdminStatisticsBaseDto { List<StatFunnelStepDto> Pipeline; List<StatBreakdownRowDto> ByReportReason, ByReviewOutcome, ByAgeBand; }`
  - `Task<AiSafetyStatsTabDto> GetAiSafetyAsync(AiSafetyStatsQuery query, CancellationToken cancellationToken = default)`
  - Summary/Series keys: `aiStoriesCreated`, `humanApproved`, `approvalRate`, `guardrailBlocked`, `avgReviewHours`, `contentReports`.
  - Pipeline keys: `requested`, `guardrailPassed`, `reachedHumanReview`, `humanApproved`, `ready`, nhãn đúng spec mục 5.3.

- [ ] **Step 1: Viết test fail** (`AiSafetyStatsTabTests`):
  - `ApprovalRate` — 6 approved-group, 2 rejected → `75.0`; không có → `0`.
  - `GuardrailBlocked_OnlyBlockOnAiStories` — `Block` trên truyện Manual không đếm; `Inconclusive`/`Error` không đếm.
  - `AvgReviewHours_SkipsInvalidRows` — 2 mục 4h và 10h → `7.0`; mục `CreatedAt > DecidedAt` bỏ qua; chỉ `PublicStoryReview`/`GrayZoneStory`.
  - `Pipeline_FiveSteps_CurrentStatus` — yêu cầu Allow + truyện `Ready` đếm ở mọi bước; yêu cầu Block chỉ ở `requested`; truyện `Rejected` dừng ở `reachedHumanReview`.
  - `ByReportReason_AlwaysSixRows`; `ByReviewOutcome_OnlyNonZero`.
  - `ByAgeBand_EmptyStringToUnknown`.
  - `ScopesFilter_AppliesToStoriesRequestsAndReviews`; mục duyệt không có `StoryId` bỏ qua bộ lọc.
  - Integration: `AiSafety_Admin_Returns200`, `AiSafety_Moderator_Returns403`.
- [ ] **Step 2: Chạy, thấy fail.**
- [ ] **Step 3: Cài đặt** method, action `[HttpGet("ai-safety")]`, dòng snapshot.
- [ ] **Step 4: Chạy lại** → PASS (kể cả test v1 của tab Nội dung).

---

### Task 5: Làm lại Doanh thu và Nhà sáng tạo, thêm `meta`

**Việc này làm gì (nói dễ hiểu):**
Gọn lại hai tab cũ cho trình bày. Doanh thu chỉ còn các số kinh doanh (doanh thu, phụ huynh trả phí, giá trị trung bình, tỉ lệ mua lại) — số vận hành như giao dịch lỗi đã nằm ở khối "Cần xử lý". Nhà sáng tạo nhận thêm số lượt AI được cấp và đã dùng (trước nằm ở tab Lượt AI riêng). Thêm API nhỏ `meta` cho biết dữ liệu bắt đầu từ ngày nào, để giao diện có nút "Toàn thời gian".

**Cần thêm / còn thiếu:**
- Đã có: `.Revenue.cs`, `.Creators.cs`, cách đếm lượt AI trong `.Credits.cs`.
- Cần thêm: `repeatRate`; bỏ khoá/bộ lọc/bảng theo spec 5.4; `aiCreditsGranted`, `aiCreditsUsed`, `creditsUsedBySource`; `PreviousSeries` cho cả hai tab; `GetMetaAsync`.
- Còn thiếu / ngoài phạm vi: tab `credits` vẫn còn tới Task 6 (hai bên dùng chung hàm đếm lượt AI chuyển vào `Shared.cs`).

**Files:**
- Modify: `.../DTOs/RevenueStatsTabDtos.cs`, `.../DTOs/CreatorsStatsTabDtos.cs`, `.../Services/AdminStatisticsService.Revenue.cs`, `.../Services/AdminStatisticsService.Creators.cs`, `.../Services/AdminStatisticsService.Credits.cs`, `.../Services/AdminStatisticsService.Shared.cs`, `IAdminStatisticsService.cs`, `AdminStatisticsController.cs`, snapshot, `AdminStatisticsApiTests.cs`
- Create: `.../DTOs/StatsMetaDto.cs`
- Test: `RevenueStatsTabTests.cs`, `CreatorsStatsTabTests.cs` (sửa), `StatsMetaTests.cs` (mới)

**Interfaces:**
- Produces:
  - `RevenueStatsQuery` chỉ còn `PlanIds`, `PlanTypes`.
  - `RevenueStatsTabDto`: bỏ `RevenueExcludedByStatusFilter`, `ByStatus`, `ByConfirmation`. Summary keys: `revenue`, `paidTransactions`, `averageOrderValue`, `buyingParents`, `repeatBuyingParents`, `repeatRate`, `creatorFund`. Series keys: `revenue`, `paidTransactions`, `averageOrderValue`, `buyingParents`, `repeatRate`.
  - `CreatorsStatsTabDto` thêm `List<StatBreakdownRowDto> CreditsUsedBySource`. Summary thêm `aiCreditsGranted`, `aiCreditsUsed` (không chịu `tiers`/`statuses`/`search`). Series keys: `storiesCreated`, `validReads`, `views`, `aiCreditsGranted`, `aiCreditsUsed`.
  - `public class StatsMetaDto { DateTime DataStartDate; DateTime Today; }`; `Task<StatsMetaDto> GetMetaAsync(CancellationToken cancellationToken = default)`; action `[HttpGet("meta")]` không có tham số.

- [ ] **Step 1: Sửa / viết test fail:**
  - Revenue: `RepeatRate` (4 người mua, 1 mua lại → `25.0`); `Summary_DoesNotContainOperationalKeys` (không có `pendingTransactions`, `expiredTransactions`, `mismatchTransactions`, `manualPaidRevenue`); `Series_HasExactKeys`; `PreviousSeries_WhenCompare`. Xoá test của bộ lọc `statuses`/`confirmation`. Test so khớp với `admin/revenue` v1 giữ nguyên.
  - Creators: `AiCredits_MatchV1CreditsTab` (bằng `granted`/`used` của `GetCreditsAsync` cùng kỳ); `AiCredits_UnaffectedByTierFilter`; `Series_HasExactKeys`. Test v1 còn lại giữ nguyên.
  - Meta: `DataStartDate_IsMinParentCreatedAtDate`; `NoParents_DataStartDateIsToday`.
  - Integration: `Revenue_OldStatusesParam_IsIgnored` — gửi `statuses=Pending` → 200, số giống không gửi (binder bỏ qua tham số không còn trong query); `Meta_Admin_Returns200`, `Meta_Moderator_Returns403`.
- [ ] **Step 2: Chạy, thấy fail.**
- [ ] **Step 3: Cài đặt.** Chuyển hàm đếm lượt AI (granted/used/usedBySource) từ `.Credits.cs` sang `Shared.cs`; `.Credits.cs` gọi lại hàm đó.
- [ ] **Step 4: Chạy lại** → PASS.

---

### Task 6: Xoá tab cũ và cập nhật kiểm thử HTTP

**Việc này làm gì (nói dễ hiểu):**
Xoá ba API thống kê không còn dùng (Người dùng, Nội dung, Lượt AI) cùng code và test của chúng, sau khi phần dùng lại đã được chuyển sang chỗ chung. Kiểm lại toàn bộ 6 API mới qua HTTP và phân quyền.

**Cần thêm / còn thiếu:**
- Đã có: các tab mới từ Task 2–5.
- Cần thêm: chuyển `TopStoryDto`, `StoryStatusGroup` (và mọi kiểu còn được dùng) sang `AdminStatisticsDtos.cs`; xoá file; cập nhật snapshot; integration test 404 cho route cũ.
- Còn thiếu / ngoài phạm vi: tài liệu `API_FRONTEND_ACTOR_FLOWS.md` và hướng dẫn test HTML do Claude viết sau Task này.

**Files:**
- Delete: `.../Services/AdminStatisticsService.Users.cs`, `.Content.cs`, `.Credits.cs`; `.../DTOs/UsersStatsTabDtos.cs`, `ContentStatsTabDtos.cs`, `CreditsStatsTabDtos.cs`; `tests/.../UsersStatsTabTests.cs`, `ContentStatsTabTests.cs`, `CreditsStatsTabTests.cs`
- Modify: `AdminStatisticsDtos.cs`, `IAdminStatisticsService.cs`, `AdminStatisticsController.cs`, `AdminStatisticsService.Shared.cs` (nếu cần giữ hàm từ file bị xoá), test Task 1/5 đang gọi `GetUsersAsync`/`GetCreditsAsync` (chuyển sang gọi `GetOverviewAsync` → `activeParents` và `GetCreatorsAsync` → `aiCreditsGranted`/`aiCreditsUsed`, giữ nguyên số kỳ vọng tính tay), snapshot, `AdminStatisticsApiTests.cs`

**Interfaces:**
- Produces: `IAdminStatisticsService` còn đúng `GetOverviewAsync`, `GetLearningAsync`, `GetAiSafetyAsync`, `GetRevenueAsync`, `GetCreatorsAsync`, `GetMetaAsync`.

- [ ] **Step 1: Viết test fail:** integration `OldRoutes_Return404` cho `users`, `content`, `credits`; `NewRoutes_Admin_Return200` cho cả 6 route.
- [ ] **Step 2: Chạy, thấy fail** (route cũ còn trả 200).
- [ ] **Step 3: Xoá và chuyển kiểu** như mục Files. Snapshot bỏ 3 dòng cũ.
- [ ] **Step 4: Chạy toàn bộ:**
  `dotnet build StoryPlatform.sln` → 0 lỗi;
  `dotnet test StoryPlatform.sln` → mọi project PASS (IntegrationTests có thể skip các test cần Postgres như trước, không thêm fail mới).

---

### Task 7: Script nạp dữ liệu demo

**Việc này làm gì (nói dễ hiểu):**
Viết một file SQL tạo khoảng 6 tháng hoạt động giả lập (60 phụ huynh, 85 bé, ~2.200 lượt đọc, quiz, từ vựng, truyện AI qua duyệt, báo cáo, thanh toán, nhà sáng tạo) để biểu đồ khi bảo vệ có xu hướng rõ. Mọi dữ liệu gắn với tài khoản email `@demo.taletale.vn` để gỡ sạch được. Bé không bao giờ thấy truyện chưa qua người duyệt.

**Cần thêm / còn thiếu:**
- Đã có: cấu trúc bảng (migration), `Database/Seed/*.sql` làm mẫu cột và ràng buộc (ví dụ `reading_sessions` cần đúng một trong `ChildAccessCredentialId` / `SupervisorSessionId`), code xử lý giao dịch Paid (tạo quyền lợi).
- Cần thêm: `Database/Demo/demo-statistics-load.sql`.
- Còn thiếu / ngoài phạm vi: Codex **không chạy** script. Claude chạy thử trên DB local ở Task 8. Chạy trên prod cần người dùng xác nhận riêng.

**Files:**
- Create: `Database/Demo/demo-statistics-load.sql`

**Interfaces:**
- Consumes: định nghĩa số liệu của Task 1–5 (để dữ liệu làm các số đó > 0).
- Produces: dữ liệu nhận diện theo spec mục 6.1 (email `@demo.taletale.vn`, username `demo_*`).

- [ ] **Step 1: Đọc** migration/snapshot model của mọi bảng sẽ ghi, `Database/Seed` tương ứng, và service xử lý giao dịch Paid (để biết dòng `UserSubscription`/`CreditLot` cần tạo). Ghi danh sách bảng theo thứ tự ghi vào đầu file dưới dạng comment.
- [ ] **Step 2: Viết script** theo spec mục 6.3:
  - `BEGIN; … COMMIT;`, `SELECT setseed(0.42);`, không ghi `"Id"`;
  - đầu script: nếu đã có user email `LIKE '%@demo.taletale.vn'` → `RAISE NOTICE` và kết thúc không ghi gì (dùng `DO $$ … $$` hoặc khối điều kiện);
  - mốc thời gian `NOW() - interval`, trải 182 ngày, tăng dần, cuối tuần đọc nhiều hơn; tỉ lệ đúng quiz tăng từ ~62% lên ~80%;
  - quy mô theo bảng spec 6.3 (±20%);
  - truyện: phiên đọc chỉ trỏ tới truyện `Ready` + `IsPublished` (có sẵn hoặc của nhà sáng tạo demo, ~35%); truyện demo `Ready`/`Approved` chép nội dung từ truyện `Ready` + đã xuất bản; truyện demo trạng thái khác `IsPublished = false`, `ChildVisibleAt = NULL`; truyện nhà sáng tạo demo xuất bản kèm `ModerationItem` `PublicStoryReview` `Approved`;
  - mỗi giao dịch Paid tạo quyền lợi như luồng thật; `CreditUsage` trừ vào các lot đó;
  - mật khẩu: `PasswordHash` của `parent_demo1` qua sub-select; không có thì một hash không đăng nhập được;
  - không tạo notification, audit log, telemetry.
- [ ] **Step 3: Tự rà** (không chạy DB): mọi cột NOT NULL có giá trị; mọi enum ghi đúng kiểu lưu (chuỗi hay số — theo cấu hình EF của cột); mọi khoá ngoại tra theo username/email demo hoặc `RETURNING`. Báo lại danh sách bảng đã ghi và số dòng dự kiến mỗi bảng.

---

### Task 8: Script gỡ dữ liệu demo và chạy thử local

**Việc này làm gì (nói dễ hiểu):**
Viết file SQL xoá sạch mọi thứ do script nạp tạo ra — và mọi dòng phụ thuộc vào truyện demo — mà không đụng dữ liệu gốc. Sau đó Claude chạy thử trên DB local: nạp, gọi API xem số, gỡ, so lại với trước khi nạp.

**Cần thêm / còn thiếu:**
- Đã có: script nạp (Task 7).
- Cần thêm: `Database/Demo/demo-statistics-remove.sql`; `Database/Demo/README.md` (Claude viết).
- Còn thiếu / ngoài phạm vi: chạy trên prod — chỉ khi người dùng xác nhận trong tin nhắn.

**Files:**
- Create: `Database/Demo/demo-statistics-remove.sql` (Codex), `Database/Demo/README.md` (Claude)

- [ ] **Step 1 (Codex): Viết script gỡ** theo spec mục 6.4:
  - `BEGIN; … COMMIT;`; xoá cứng từ bảng con lên bảng cha;
  - tập gốc: user email `LIKE '%@demo.taletale.vn'`; tập truyện demo: truyện có `AuthorUserId` thuộc tập gốc;
  - xoá mọi dòng trỏ tới truyện demo bất kể tài khoản; trước đó `RAISE NOTICE` số dòng loại này thuộc tài khoản không phải demo;
  - xoá `PaymentReconciliationException`, `UserSubscription`, `CreditLot`, `CreditUsage` gắn với giao dịch/tài khoản demo;
  - cuối script đếm dòng demo còn sót trong từng bảng đã xoá; > 0 → `RAISE EXCEPTION`;
  - chạy lại khi không còn demo: không lỗi.
- [ ] **Step 2 (Claude): Chạy thử trên DB local** (DB vừa seed gốc), không in connection string:
  1. Đếm số dòng mọi bảng liên quan → lưu vào scratchpad.
  2. `psql -v ON_ERROR_STOP=1 -f Database/Demo/demo-statistics-load.sql` → thành công.
  3. Chạy lại lệnh 2 → chỉ có NOTICE, số dòng không đổi.
  4. Gọi 5 API (kỳ 182 ngày, `compare=true`) bằng admin_demo: mọi số chính > 0; `Series` của `completedReadings` nửa sau lớn hơn nửa đầu.
  5. Đăng nhập một bé seed gốc (nếu có luồng) hoặc truy vấn: không có truyện demo nào `IsPublished = true` mà nội dung khác truyện nguồn đã duyệt.
  6. `psql -v ON_ERROR_STOP=1 -f Database/Demo/demo-statistics-remove.sql` → thành công.
  7. Đếm lại → bằng đúng bước 1. Chạy lại bước 6 → không lỗi.
  Sai ở bước nào thì gửi lỗi (bảng, ràng buộc, dòng) cho đúng phiên Codex để sửa.
- [ ] **Step 3 (Claude): Viết `Database/Demo/README.md`** — mục đích, cách chạy nạp/gỡ bằng psql (không ghi connection string), cách kiểm sau khi chạy, cảnh báo chỉ chạy trên prod khi đã thống nhất.

---

## Sau khi xong (Claude)

- Cập nhật `docs/API_FRONTEND_ACTOR_FLOWS.md` mục AD2 (route, tham số, khung phản hồi).
- Viết `docs/api/admin-statistics-api-test-guide.html` từ template theo `CLAUDE.md` mục 13.
- Báo cáo theo mẫu Created / Modified / Deleted / Tests / Notes.

## Quyết định khi triển khai

- **Task 1:** hàm tính thuần đặt ở `StatSeries.cs` (public) vì project Application không bật `InternalsVisibleTo`.
- **Task 2–5:** integration test không chạy được trong sandbox của Codex (sandbox không ghi được Windows Event Log khi khởi động test host); Claude chạy integration test ngoài sandbox sau mỗi Task.
- **Task 3:** nhóm điểm quiz dùng phần trăm làm tròn xuống (floor) rồi so mốc; khi lọc `storySources`, lượt đọc của truyện đã xoá mềm bị loại (đã ghi vào spec mục 5.2 và 8).
- **Task 5:** xoá 2 test v1 của bộ lọc đã bỏ (`ConfirmationManual_CountsOnlyMarkedPaid`, `StatusesWithoutPaid_ZeroRevenueAndFlag`). Test v1 `CreatorsStatsTabTests.DefaultFilters_SummaryMatchesAdminOverview` đổi phép đếm khoá từ 11 thành 13 (spec 5.5 thêm `aiCreditsGranted`, `aiCreditsUsed`), giữ nguyên phần so khớp 11 khoá v1.
- **Task 6:** test `ActiveParents_UnchangedAfterExtraction` gán navigation `ChildProfile` cho các `ReadingSession` trong fixture (EF thật luôn nối navigation; `InMemoryUnitOfWork` thì không). Kỳ vọng giữ nguyên.
- **Task 7–8 (chạy thử local):** job `ModerationSweepService.WarnOverdueSlaAsync` gửi `ModerationSlaWarning` cho Moderator thật về mục duyệt demo quá hạn → script nạp đặt `SlaWarnedAt = SlaDueAt` cho mục demo quá hạn; script gỡ xoá thêm thông báo có `Payload.itemId` trỏ tới mục duyệt demo (các Type `ModerationSlaWarning`, `ContentModerationResult`, `RoadmapTemplateReviewRequested`; `Payload` là `jsonb`). Dữ liệu demo chỉnh cho tự nhiên hơn: 3–5 câu quiz mỗi lượt đọc, cảm nhận theo trọng số, doanh thu dồn về nửa sau.
