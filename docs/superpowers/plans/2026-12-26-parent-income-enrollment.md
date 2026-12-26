# Duyệt phụ huynh trước khi nhận thu nhập Implementation Plan

> **For agentic workers:** Triển khai từng task theo `SEP490/CLAUDE.md`: Codex code, Claude review và tự chạy test. Claude chỉ code thay khi người dùng cho phép riêng cho plan này. Các bước dùng checkbox (`- [ ]`) để theo dõi. Không có bước commit.

**Goal:** Phụ huynh vẫn chia sẻ truyện tự do, nhưng lượt đọc chỉ được chia tiền từ quỹ tác giả sau khi Admin duyệt tài khoản.

**Architecture:** Đơn đăng ký và các khoảng thời gian được tính tiền nằm ở hai bảng mới. `CreatorStatisticsService.GetValidReadsAsync` là nơi duy nhất quyết định lượt đọc có tính tiền không, nên chốt kỳ, ước tính và thống kê Admin tự theo cùng một luật. Bút danh nằm trên `UserAccount`.

**Tech Stack:** .NET 10, EF Core, PostgreSQL, xUnit; Next.js, React, TypeScript, Vitest.

**Spec:** `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-26-parent-income-enrollment-design.md`

## Global Constraints

- Điều kiện bắt đầu: Backend PR 394 và Frontend PR 266 đã vào `main`, hoặc người dùng đồng ý làm nối tiếp trên nhánh đó. Migration mới phải đứng sau `20261226065246_SellParentSubmitCreditsSingly`.
- Thứ tự: Backend 1 → 2 → 3 → 4 → 5 → 6, Frontend 7 → 8, rồi 9. Deploy Backend và migration trước, Frontend ngay sau. Không chạy migration lên production khi chưa được yêu cầu.
- Khoảng tính tiền: `StartsAt <= CompletedAt < EndsAt`; `EndsAt` trống là chưa kết thúc. Khoảng chỉ mở và đóng tại thời điểm hiện tại, không sửa quá khứ. Chỉ migration được ghi khoảng bắt đầu trong quá khứ.
- Chuyển tiếp: đủ 30 ngày, hết lúc 00:00 giờ Việt Nam của ngày chạy migration + 31.
- Bút danh 2–40 ký tự; giới thiệu 20–1.000; lý do từ chối và tạm dừng 1–500. Điều khoản phiên bản `2026-12`, chép đúng 5 ý ở mục 5.3 của spec.
- Đơn phải do Admin duyệt; không có đường tự duyệt. Mua gói không ảnh hưởng tới đơn.
- Không sửa kiểm tra an toàn, hàng đợi moderator, `IsPublished`, công thức chia quỹ và quy trình chi trả.
- Không trả tên thật của phụ huynh ở API công khai. Câu báo lỗi, audit log và log không chứa biệt danh của bé.
- Câu tiếng Việt trong plan phải chép đúng từng chữ. CSS chỉ dùng lớp, biến màu và cỡ chữ có sẵn.
- Test cũ chỉ được sửa khi có tên trong task. Test khác hỏng thì dừng và báo.
- Bổ sung khi triển khai: Task 2 được sửa phần chuẩn bị dữ liệu `CreatorsStatsTabTests.SeedParentAuthor` (lý do ở spec mục 13); kỳ vọng giữ nguyên.
- Bổ sung khi triển khai: thêm `ParentIncomeState.cs` (phần hai service dùng chung), `useIncomeEnrollment.ts` (phần hai tab dùng chung), cập nhật `endpoint-authorization.snapshot.json` (spec mục 13) và `src/docs/core-api-coverage.json` của Frontend (sinh bằng `audit-core-api.mjs --write`). Route Admin viết thẳng trong attribute để công cụ này đọc được.
- Không đọc, in hoặc chép `appsettings.*.json`, `.env`, connection string. Không commit, push, mở PR hay tạo worktree. Không tạo file ngoài mục `Files`.

## Review Focus

1. Tạm dừng sau khi kỳ đã chốt → số lượt và số tiền của kỳ đó không đổi khi mở lại báo cáo (Task 2).
2. Bé đọc nhiều truyện của phụ huynh chưa duyệt trong ngày → lượt đọc truyện Creator cùng ngày vẫn được tính (Task 2).
3. Bút danh gõ bằng Unicode tách dấu (`Mẹ Sóc` dạng NFD) → vẫn hợp lệ và vẫn bị coi là trùng với dạng thường (Task 3).
4. Phụ huynh chưa được duyệt xóa tài khoản → lượt đọc cũ của họ vẫn không vào phép chia (Task 2), và Admin không còn thấy đơn đang chờ (Task 6).
5. API đăng ký lỗi mạng → phần Nhận tiền vẫn hiện, phụ huynh không tưởng mất số dư (Task 7).

---

### Task 1: Bảng dữ liệu và chuyển tiếp

**Việc này làm gì (nói dễ hiểu):** Tạo chỗ lưu đơn đăng ký và chỗ ghi "từ lúc nào tới lúc nào phụ huynh được tính tiền". Phụ huynh đang có truyện trong thư viện được ghi sẵn một khoảng 30 ngày và nhận thông báo nhắc đăng ký. Sau task này chưa có gì thay đổi về tiền.

**Cần thêm / còn thiếu:**
- Đã có: bảng `creator_applications` làm mẫu, unique index một đơn chờ, bảng `notifications`.
- Cần thêm: hai bảng, cột bút danh, năm loại thông báo, dữ liệu chuyển tiếp.
- Còn thiếu / ngoài phạm vi: luật tính tiền ở Task 2; API ở Task 5.

**Files:**
- Create: `src/Core/StoryPlatform.Domain/Entities/ParentIncomeApplication.cs`, `src/Core/StoryPlatform.Domain/Entities/ParentIncomeWindow.cs`
- Create: `src/Core/StoryPlatform.Domain/Enums/ParentIncomeApplicationStatus.cs`, `src/Core/StoryPlatform.Domain/Enums/ParentIncomeWindowKind.cs`
- Create: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ParentIncomeApplicationConfiguration.cs`, `.../ParentIncomeWindowConfiguration.cs`
- Create: `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AddParentIncomeEnrollment.cs` và Designer (sinh bằng `dotnet ef`)
- Modify: `UserAccount.cs`, `UserAccountConfiguration.cs`, `NotificationType.cs`, `ApplicationDbContext.cs`, `ApplicationDbContextModelSnapshot.cs` (tự sinh), `Database/ai_storytelling_platform.dbml`
- Test: `tests/StoryPlatform.IntegrationTests/Postgres/ParentIncomePostgresTests.cs` (tạo mới)

**Interfaces:**
- Produces:
  - `enum ParentIncomeApplicationStatus { Pending = 1, Approved = 2, Rejected = 3 }`, `enum ParentIncomeWindowKind { Transition = 1, Approved = 2 }`
  - `ParentIncomeApplication : BaseEntity` — `int ApplicantUserId`, `UserAccount? Applicant`, `string PenName`, `string Introduction`, `string TermsVersion`, `DateTime TermsAcceptedAt`, `ParentIncomeApplicationStatus Status`, `int? ReviewedByUserId`, `UserAccount? ReviewedBy`, `DateTime? ReviewedAt`, `string? RejectionReason`
  - `ParentIncomeWindow : BaseEntity` — `int UserId`, `ParentIncomeWindowKind Kind`, `DateTime StartsAt`, `DateTime? EndsAt`, `string? EndReason`, `int? OpenedByUserId`, `int? ClosedByUserId`, và `bool Covers(DateTime at)`
  - `UserAccount.CommunityPenName : string?`
  - `NotificationType`: `ParentIncomeEnrollmentRequired = 59`, `ParentIncomeApproved = 60`, `ParentIncomeRejected = 61`, `ParentIncomeSuspended = 62`, `ParentIncomeResumed = 63`. Nếu `main` đã dùng số 59 thì lấy năm số trống kế tiếp và ghi lại vào spec.

- [ ] **Step 1: Viết test migration (fail)**, theo mẫu `Migration_SingleSubmitCredit_ConvertsDefaultPlanAndDownRestoresIt`, dùng `AuthoringGuidePostgresFixture`:
  - `Migration_GivesPublishedParentsThirtyFullDays`: gieo trước migration (a) phụ huynh có hai bản chia sẻ, đăng ngày 1 và ngày 3; (b) phụ huynh chỉ có bản nháp; (c) Creator có truyện đăng; (d) phụ huynh đã xóa có truyện từng đăng. Sau migration chỉ (a) có một khoảng: `Kind = Transition`, `StartsAt` = ngày 1, `EndsAt` = `VietnamTime.DayStartUtc(VietnamTime.LocalDate(<giờ chạy>).AddDays(31))`; và đúng một thông báo `ParentIncomeEnrollmentRequired` có `transitionEndsAt` trong payload.
  - `Migration_DownThenUp_DoesNotDuplicate`: hạ rồi nâng lại, vẫn một khoảng và một thông báo.
  - `Index_AllowsOnlyOnePendingApplicationAndOneOpenWindowPerParent`: dòng thứ hai của mỗi loại ném `DbUpdateException`.
  - `Index_RejectsPenNameDifferingOnlyByCase`: `Mẹ Sóc` và `mẹ sóc` ở hai tài khoản ném `DbUpdateException`.

- [ ] **Step 2: Chạy để thấy fail**

Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~ParentIncomePostgresTests"` với PostgreSQL tạm trên localhost
Expected: FAIL vì chưa có kiểu `ParentIncomeWindow`

- [ ] **Step 3: Tạo entity và cấu hình EF.** Tên bảng `parent_income_applications`, `parent_income_windows`. Enum lưu chuỗi, tối đa 20. FK `Restrict`. Query filter `!IsDeleted`. Tên index: `UX_parent_income_applications_pending_per_applicant`, `UX_parent_income_windows_open_per_user` (điều kiện `"EndsAt" IS NULL AND NOT "IsDeleted"`). Check `CK_parent_income_windows_range`: `"EndsAt" IS NULL OR "EndsAt" >= "StartsAt"`.

- [ ] **Step 4: Sinh migration và thêm SQL sau khi tạo bảng.** `Down` xóa thông báo thuộc năm loại mới trước khi xóa bảng, vì bản cũ không đọc được tên loại lạ.

```sql
CREATE UNIQUE INDEX "UX_user_accounts_community_pen_name"
    ON user_accounts (lower("CommunityPenName")) WHERE "CommunityPenName" IS NOT NULL;

INSERT INTO parent_income_windows ("UserId", "Kind", "StartsAt", "EndsAt", "CreatedAt", "IsDeleted")
SELECT s."AuthorUserId", 'Transition', MIN(s."PublishedAt"),
       (date_trunc('day', NOW() AT TIME ZONE 'Asia/Ho_Chi_Minh') + INTERVAL '31 days') AT TIME ZONE 'Asia/Ho_Chi_Minh',
       NOW(), FALSE
FROM stories s JOIN user_accounts u ON u."Id" = s."AuthorUserId"
WHERE s."Scope" = 'Creator' AND s."PublishedAt" IS NOT NULL AND u."Role" = 'User' AND NOT u."IsDeleted"
  AND NOT EXISTS (SELECT 1 FROM parent_income_windows w WHERE w."UserId" = u."Id")
GROUP BY s."AuthorUserId";

INSERT INTO notifications ("RecipientUserId", "Type", "Payload", "Status", "CreatedAt", "IsDeleted")
SELECT w."UserId", 'ParentIncomeEnrollmentRequired', jsonb_build_object('transitionEndsAt', w."EndsAt"), 'Unread', NOW(), FALSE
FROM parent_income_windows w
WHERE w."Kind" = 'Transition'
  AND NOT EXISTS (SELECT 1 FROM notifications n WHERE n."RecipientUserId" = w."UserId" AND n."Type" = 'ParentIncomeEnrollmentRequired');
```

- [ ] **Step 5: Chạy lại test ở Step 2, `Luong1SchemaAlignmentModelTests`, `NotificationGroupsTests`, rồi `dotnet ef migrations has-pending-model-changes`**
Expected: PASS; không còn thay đổi model chưa có migration. Năm loại mới rơi vào nhóm `account` mặc định, không cần sửa `NotificationGroups`.

---

### Task 2: Chỉ tính tiền lượt đọc trong khoảng được duyệt

**Việc này làm gì (nói dễ hiểu):** Đây là phần quyết định tiền. Khi chia quỹ, hệ thống bỏ qua lượt đọc truyện của phụ huynh chưa được duyệt, nên phần của các tác giả khác không bị giảm. Kỳ đã chốt tính lại vẫn ra đúng số cũ.

**Cần thêm / còn thiếu:**
- Đã có: `GetValidReadsAsync` dùng chung cho chốt kỳ, thu nhập, thống kê Admin.
- Cần thêm: điều kiện theo khoảng thời gian, áp **trước** các giới hạn mỗi ngày và mỗi tháng.
- Còn thiếu / ngoài phạm vi: không đổi luật lượt hợp lệ khác, không đổi công thức chia.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`

**Interfaces:**
- Consumes: `ParentIncomeWindow.Covers(DateTime)` (Task 1).
- Produces: `GetValidReadsAsync` giữ nguyên chữ ký; mọi nơi gọi không đổi.

- [ ] **Step 1: Viết test (fail).** Thêm helper `IncomeWindow(int userId, DateTime startsAt, DateTime? endsAt = null)`. Test dùng quỹ và lượt đọc gieo sẵn như các test cạnh bên:
  - `UnenrolledParent_DoesNotDiluteTheFund`: Creator 1 lượt, phụ huynh chưa duyệt 1 lượt → `TotalValidReads == 1`, chỉ Creator có dòng, `EarningsVnd == CreatorFundVnd`.
  - `EnrolledMidPeriod_CountsOnlyLaterReads`: hai lượt ở hai ngày, khoảng mở giữa hai lượt → phụ huynh có đúng 1 lượt.
  - `IncomeWindow_IncludesStartAndExcludesEnd`: lượt đúng `StartsAt` được tính, lượt đúng `EndsAt` không.
  - `SuspendedGap_IsNotPaid_AfterResume`: hai khoảng, lượt ở giữa không được tính.
  - `AdjacentWindows_NeitherLoseNorDoubleCount`: khoảng chuyển tiếp nối liền khoảng đã duyệt, lượt đúng điểm nối đếm 1 lần.
  - `UnpaidParentReads_DoNotUseUpDailyOrMonthlyLimits`: đặt `ValidReadsPerChildPerDay = 1`; bé đọc truyện phụ huynh chưa duyệt trước, truyện Creator sau cùng ngày → lượt của Creator được tính. Lặp lại với `ValidReadsPerFamilyPerMonth = 1`.
  - `ClosedPeriod_KeepsReadsAndMoney_AfterSuspension`: kỳ đã chốt có số dư; đóng khoảng sau kỳ → `MyValidReads` và `ClosedEarningsVnd` của phụ huynh, cùng dòng Admin, không đổi.
  - `DeletedUnenrolledParent_StillDoesNotDiluteTheFund`: như test đầu nhưng phụ huynh đã xóa tài khoản sau lượt đọc → kết quả giống hệt.
  - `Reading_ShowsViewsButNoValidReads_ForUnenrolledParent`: `Views` và `CompletedReadings` đủ, `ValidReads == 0`.

- [ ] **Step 2: Sửa phần chuẩn bị** của `ParentShare_EarnsFromOtherFamilies_ButNotFromOwnChild`: thêm `IncomeWindow(PaidParentId, BeforePeriod)` và `IncomeWindow(FreeParentId, BeforePeriod)`. Giữ nguyên mọi `Assert`.

- [ ] **Step 3: Chạy để thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorStatisticsServiceTests"`
Expected: các test mới FAIL vì lượt của phụ huynh chưa duyệt vẫn được đếm

- [ ] **Step 4: Sửa `GetValidReadsAsync`.** Đọc tập id tác giả có `Role == UserRole.User` và các `ParentIncomeWindow` của họ, mỗi loại một truy vấn. Tập tác giả phải gồm cả tài khoản đã xóa: dùng `GetPagedIncludingDeletedAsync(1, Math.Max(1, authorIds.Count), ...)`, vì `FindAsync` ẩn tài khoản đã xóa và lượt đọc của họ sẽ bị coi như của Creator. Thêm điều kiện vào khối `continue` hiện có, trước khi tạo `eligible`: tác giả là phụ huynh và không khoảng nào `Covers(completedAt)` thì bỏ. Cập nhật doc comment của hàm.

- [ ] **Step 5: Chạy test thống kê, chi trả và Admin**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorStatistics|FullyQualifiedName~CreatorPayouts|FullyQualifiedName~AdminStatistics|FullyQualifiedName~CreatorTiers"`
Expected: PASS. `CreatorPayoutServiceTests` và `AdminOverview_SeparatesParentAuthors_AndTotalsMatchDistributedMoney` không được sửa.

---

### Task 3: Phụ huynh nộp đơn

**Việc này làm gì (nói dễ hiểu):** Phụ huynh có truyện đã đăng nộp được đơn, chọn bút danh, đồng ý điều khoản và xem đơn đang ở đâu. Bút danh không được làm lộ tên bé hay số điện thoại.

**Cần thêm / còn thiếu:**
- Đã có: `PersonalInfoScanner`, luồng nộp đơn Creator làm mẫu về khóa và một đơn chờ.
- Cần thêm: luật bút danh, điều kiện nộp, cách suy ra trạng thái.
- Còn thiếu / ngoài phạm vi: Admin xử lý ở Task 4; API ở Task 5.

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/ParentIncome/IParentIncomeService.cs`, `ParentIncomeDtos.cs`, `ParentIncomeService.cs`, `PenNameRules.cs`
- Modify: `src/Core/StoryPlatform.Application/DependencyInjection.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ParentIncome/PenNameRulesTests.cs`, `ParentIncomeServiceTests.cs` (tạo mới)

**Interfaces:**
- Consumes: entity ở Task 1; `IAccessPolicy.EnsureAsync`, `INotificationService.CreateAsync`, `IAuditLogWriter.LogAsync`, `IRealtimeActivityPublisher` như `CreatorApplicationService`; `TimeProvider`.
- Produces:
  - `static class PenNameRules { const string NotAllowedCode = "PEN_NAME_NOT_ALLOWED"; const string TakenCode = "PEN_NAME_TAKEN"; static string Normalize(string? raw); static void EnsureAllowed(string penName, IEnumerable<string> childNicknames); }`. `Normalize` cắt và gộp khoảng trắng rồi đưa về Unicode dạng C.
  - `IParentIncomeService.GetMineAsync(int userId, CancellationToken)` và `SubmitAsync(int userId, SubmitParentIncomeRequest request, CancellationToken)`, cùng trả `ParentIncomeEnrollmentDto`
  - `record SubmitParentIncomeRequest(string? PenName, string? Introduction, bool RightsConfirmed, string? TermsVersion, bool TermsAccepted)`
  - `record ParentIncomeEnrollmentDto(string Status, bool CanApply, string? BlockedReason, string? PenName, DateTime? TransitionEndsAt, DateTime? EarningSince, string? SuspendedReason, string TermsVersion, bool ShowPayouts, ParentIncomeLatestApplicationDto? LatestApplication)`
  - `record ParentIncomeLatestApplicationDto(int Id, string PenName, string Introduction, string Status, DateTime CreatedAt, DateTime? ReviewedAt, string? RejectionReason)`
  - `ParentIncomeService.CurrentTermsVersion = "2026-12"`
  - `Status`: `None`, `Pending`, `Rejected`, `Approved`, `Suspended`. `BlockedReason`: `published_story_required` hoặc `null`.

- [ ] **Step 1: Viết test bút danh (fail).** `[Theory]` hợp lệ: `Mẹ Sóc`, `Ba Khoai 88`, `Nhà O'Lala`, `Cô Ba - Kể chuyện`, và `Mẹ Sóc` dạng NFD (kết quả `Normalize` bằng dạng NFC). Bị chặn với mã `PEN_NAME_NOT_ALLOWED`: `me@soc.vn`, `Mẹ Sóc 0901234567`, `Mẹ bé Khoai` khi bé có biệt danh `khoai`, `Đội TaleTale`, `ADMIN Sóc`, `Ban kiểm duyệt`, `Quản trị viên`, `phụ huynh`. Sai độ dài hoặc ký tự (`A`, chuỗi 41 ký tự, `Mẹ <b>`) trả 400 "Bút danh từ 2 đến 40 ký tự, chỉ gồm chữ, số, khoảng trắng, dấu chấm, gạch nối và nháy đơn."
  Câu báo của mã `PEN_NAME_NOT_ALLOWED` là "Bút danh này không dùng được. Hãy chọn tên khác, không có thông tin liên hệ, tên của bé hoặc tên dễ nhầm với TaleTale." và test khẳng định câu này không chứa biệt danh.

- [ ] **Step 2: Viết test nộp đơn (fail).**
  - Đủ điều kiện → một đơn `Pending`, `TermsVersion = "2026-12"`, `TermsAcceptedAt` theo đồng hồ giả, `Status == "Pending"`, có sự kiện `parent_income_application_submitted` trên `RealtimeTopics.AdminTodo`.
  - Thiếu truyện đang đăng → 409 `INCOME_PUBLISHED_STORY_REQUIRED`, "Bạn cần có ít nhất 1 truyện đang ở thư viện cộng đồng." Truyện bị gỡ, `Rejected` hoặc chỉ là nháp không được tính.
  - Đang chờ, đã duyệt hoặc bị tạm dừng → 409 `INCOME_APPLICATION_NOT_ALLOWED`, "Bạn chưa thể nộp đơn lúc này."
  - Bị từ chối → nộp lại tạo đơn mới, giữ đơn cũ.
  - `RightsConfirmed = false` → 400 "Bạn cần xác nhận có quyền chia sẻ truyện, tranh và giọng đọc."; `TermsAccepted = false` → 400 "Bạn cần đồng ý điều khoản nhận thu nhập."; `TermsVersion` khác hiện tại → 400 "Điều khoản vừa thay đổi. Hãy tải lại trang và đọc bản mới."
  - Giới thiệu ngắn hơn 20 hoặc dài hơn 1.000 → 400 "Giới thiệu bản thân từ 20 đến 1000 ký tự."
  - Bút danh trùng tài khoản khác, khác hoa thường hoặc khác dạng Unicode → 409 `PEN_NAME_TAKEN`, "Bút danh này đã có người dùng."
  - `ShowPayouts`: đúng khi từng có khoảng, có số dư khác 0, hoặc có tài khoản ngân hàng; sai khi không có cả ba.
  - `TransitionEndsAt` chỉ có khi khoảng chuyển tiếp chưa hết.
  - Creator, Moderator → 403.

- [ ] **Step 3: Chạy để thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ParentIncome"`
Expected: FAIL vì chưa có `PenNameRules`

- [ ] **Step 4: Viết service.** Kiểm dữ liệu trước, rồi mở transaction, khóa tài khoản, `DiscardTrackedChanges`, đọc lại rồi mới kiểm điều kiện nộp. So bút danh trùng trong bộ nhớ sau `Normalize`, `OrdinalIgnoreCase`, vì SQLite dùng trong test API không hạ chữ hoa tiếng Việt. Đăng ký DI cạnh `ICreatorApplicationService`.

- [ ] **Step 5: Chạy lại lệnh ở Step 3**
Expected: PASS

---

### Task 4: Admin duyệt, từ chối, tạm dừng, mở lại

**Việc này làm gì (nói dễ hiểu):** Admin xem đơn cùng truyện của phụ huynh rồi quyết định. Duyệt thì bắt đầu tính tiền từ lúc đó. Tạm dừng thì ngừng tính tiền mới, truyện và số dư vẫn còn. Phụ huynh luôn nhận được thông báo kèm lý do.

**Cần thêm / còn thiếu:**
- Đã có: quyền `creator.application.review`, khóa chốt kỳ `CreatorPayoutService.PeriodCloseLockId`.
- Cần thêm: bốn hành động, danh sách và chi tiết đơn, audit log, thông báo.
- Còn thiếu / ngoài phạm vi: giữ lại số dư khi tạm dừng (Admin khóa tài khoản để làm việc này); email kết quả.

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/ParentIncome/IParentIncomeAdminService.cs`, `ParentIncomeAdminService.cs`
- Modify: `ParentIncomeDtos.cs`, `DependencyInjection.cs`, `PermissionCatalog.cs` (chỉ nhãn của `CreatorApplicationReview`: "Duyệt đơn nhà sáng tạo và đơn nhận thu nhập của phụ huynh")
- Test: `tests/StoryPlatform.UnitTests/Features/ParentIncome/ParentIncomeAdminServiceTests.cs` (tạo mới), `tests/StoryPlatform.IntegrationTests/Postgres/ParentIncomePostgresTests.cs`

**Interfaces:**
- Consumes: `PenNameRules`, entity ở Task 1.
- Produces: `IParentIncomeAdminService`
  - `ListAsync(ParentIncomeApplicationStatus? status, int pageIndex, int pageSize, CancellationToken)` → `PagedResult<AdminParentIncomeApplicationDto>`
  - `GetAsync(int id, CancellationToken)`, `ApproveAsync(int adminId, int id, CancellationToken)`, `RejectAsync(int adminId, int id, string? reason, CancellationToken)`, `SuspendAsync(int adminId, int userId, string? reason, CancellationToken)`, `ResumeAsync(int adminId, int userId, CancellationToken)` → `AdminParentIncomeApplicationDto`
  - `AdminParentIncomeApplicationDto`: `Id`, `ApplicantUserId`, `ApplicantUsername`, `ApplicantFullName`, `ApplicantEmail`, `ApplicantStatus`, `PenName`, `Introduction`, `Status`, `CreatedAt`, `ReviewedAt`, `ReviewedByName`, `RejectionReason`, `IncomeStatus` (`None`/`Transition`/`Active`/`Suspended`), `IncomeSince`, `SuspendedReason`, `PublishedStories` (danh sách `StoryId`, `Title`, chỉ có ở chi tiết), `RemovedForViolationCount`

- [ ] **Step 1: Viết test đơn vị (fail).**
  - Duyệt: đơn `Approved`, `CommunityPenName` được ghi, khoảng `Approved` mở từ giờ hiện tại, khoảng chuyển tiếp còn hạn bị đóng **đúng cùng thời điểm**, thông báo `ParentIncomeApproved`, audit `ParentIncomeApproved` không chứa nội dung giới thiệu.
  - Duyệt khi bút danh vừa bị người khác dùng → 409 `PEN_NAME_TAKEN`, đơn vẫn `Pending`.
  - Duyệt khi biệt danh bé mới tạo nằm trong bút danh → 400 `PEN_NAME_NOT_ALLOWED`, đơn vẫn `Pending`.
  - Duyệt khi tài khoản bị khóa hoặc đã xóa → 409 "Tài khoản phụ huynh không còn hoạt động."
  - Từ chối: cần lý do ("Cần ghi lý do từ chối."), tối đa 500; khoảng chuyển tiếp không đổi; thông báo có `reason`.
  - Tạm dừng: đóng khoảng tại giờ hiện tại, ghi `EndReason` và `ClosedByUserId`; truyện vẫn `IsPublished`, bút danh và số dư giữ nguyên. Không có khoảng mở → 409 "Tài khoản này hiện không nhận thu nhập." Thiếu lý do → 400 "Cần ghi lý do tạm dừng."
  - Mở lại: khoảng mới từ giờ hiện tại, khoảng cũ không đổi. Chưa bị tạm dừng → 409 "Tài khoản này không bị tạm dừng nhận thu nhập."
  - Đơn đã xử lý → 409 "Đơn này đã được xử lý."
  - Danh sách `Pending` xếp cũ nhất trước. Người thiếu quyền → 403.
  - `Approve_DoesNotPublishAnything`: truyện nháp và truyện chờ duyệt của phụ huynh giữ nguyên trạng thái.

- [ ] **Step 2: Viết test PostgreSQL (fail).** `TwoAdmins_ApprovingAtOnce_OnlyOneSucceeds`; `ApproveTwoParentsWithTheSamePenName_OnlyOneSucceeds`; `TwoSubmissionsAtOnce_CreateOneApplication`. Mỗi test dùng hai `ApplicationDbContext` riêng.

- [ ] **Step 3: Chạy để thấy fail**

Run: hai lệnh song song — `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ParentIncomeAdmin"` và `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~ParentIncomePostgresTests"`
Expected: FAIL vì chưa có `ParentIncomeAdminService`

- [ ] **Step 4: Viết service.** Duyệt, tạm dừng, mở lại khóa theo thứ tự `PeriodCloseLockId` → tài khoản; từ chối chỉ khóa tài khoản. Sau khóa phải `DiscardTrackedChanges` và đọc lại. Lấy `now` một lần **sau khi có khóa** và dùng cho mọi mốc. Audit, thông báo và sự kiện `AdminTodo` (`parent_income_application_approved`, `parent_income_application_rejected`) gửi sau khi commit, giống `CreatorApplicationService`.

- [ ] **Step 5: Chạy lại hai lệnh ở Step 3 và `FullyQualifiedName~AccessControl`**
Expected: PASS

---

### Task 5: API và tên tác giả

**Việc này làm gì (nói dễ hiểu):** Mở các đường dẫn để màn phụ huynh và màn Admin gọi vào. Trong thư viện, truyện của phụ huynh đã được duyệt hiện bút danh thay cho chữ "Phụ huynh".

**Cần thêm / còn thiếu:**
- Đã có: `HasPermission`, `ApiResponse`, chỗ gán `AuthorName` trong `StoryService`.
- Cần thêm: hai API phụ huynh, sáu API Admin, bút danh.
- Còn thiếu / ngoài phạm vi: DTO của `/CreatorStatistics/*` và `/creator-payouts/*` không đổi.

**Files:**
- Create: `src/Core/StoryPlatform.Api/Controllers/ParentIncomeController.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/Stories/Services/StoryService.cs:550`
- Test: `tests/StoryPlatform.IntegrationTests/Api/ParentIncomeApiTests.cs` (tạo mới)

**Interfaces:**
- Consumes: hai service ở Task 3 và 4.
- Produces: tám route đúng như mục 8 của spec. Body của `reject` và `suspend`: `{ "reason": string }`.

- [ ] **Step 1: Viết test API (fail).**
  - Luồng đủ: phụ huynh `POST /api/v1/parent/income-enrollment` → 201; Admin thấy trong danh sách `Pending`; duyệt → `GET` của phụ huynh trả `Approved` và bút danh; tạm dừng → `Suspended` kèm lý do; mở lại → `Approved`.
  - `GET` của phụ huynh không có tên Admin ở bất kỳ trường nào.
  - Chi tiết truyện cộng đồng và danh sách thư viện: trước khi duyệt `authorName == "Phụ huynh"`, sau khi duyệt bằng bút danh; body không chứa `FullName` và `Username` của phụ huynh.
  - Token trẻ, Creator, Moderator và người chưa đăng nhập bị chặn ở API phụ huynh (403, 403, 403, 401). Phụ huynh bị 403 ở mọi API Admin.
  - `reject` thiếu lý do → 400; đơn không tồn tại → 404; `status` lạ → 400.

- [ ] **Step 2: Chạy để thấy fail**

Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~ParentIncomeApiTests"`
Expected: FAIL với 404

- [ ] **Step 3: Viết controller và sửa tên tác giả** thành `story.Author.CommunityPenName ?? CommunityParentAuthorName` trong nhánh `Scope = Creator`, `Role = User`. API riêng của moderator vẫn trả tên thật như cũ.

- [ ] **Step 4: Chạy test mới, `ParentCommunity`, `CrossOwnerAccessApiTests`, `MyAccessApiTests` và `PermissionUsageTests`**
Expected: PASS, không sửa test cũ

---

### Task 6: Xóa tài khoản

**Việc này làm gì (nói dễ hiểu):** Khi phụ huynh xóa tài khoản, đơn, bút danh và lời giới thiệu cũng được xóa. Hệ thống chỉ giữ mốc thời gian để số liệu các kỳ cũ không bị sai.

**Cần thêm / còn thiếu:**
- Đã có: `ParentCommunityAccountCleanup` khóa đúng thứ tự, gỡ truyện, xóa thông tin ngân hàng.
- Cần thêm: đóng khoảng, bỏ đơn đang chờ, xóa trắng dữ liệu cá nhân của đơn.
- Còn thiếu / ngoài phạm vi: không đổi cách xác nhận bỏ số dư.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ParentCommunity/ParentCommunityAccountCleanup.cs`
- Test: `tests/StoryPlatform.IntegrationTests/Api/ParentCommunityEarningsApiTests.cs` (chỉ thêm test)

- [ ] **Step 1: Viết test (fail).** `Deleting_account_removes_income_application_and_pen_name`: phụ huynh có một đơn cũ bị từ chối và một đơn đang chờ, còn khoảng chuyển tiếp. Sau khi xóa: không còn đơn chờ trong danh sách Admin, duyệt đơn đó trả 404, `CommunityPenName` là null, mọi đơn (kể cả đã xóa mềm) có `PenName` và `Introduction` rỗng, khoảng có `EndsAt` không muộn hơn giờ xóa và `StartsAt` không đổi. Test thứ hai với phụ huynh đã duyệt: khoảng mở bị đóng.
- [ ] **Step 2: Chạy** `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~ParentCommunityEarningsApiTests"`
Expected: hai test mới FAIL
- [ ] **Step 3: Sửa `CleanUpAsync`.** Khoảng có `StartsAt > now` không tồn tại theo thiết kế, nên chỉ cần đặt `EndsAt = now` cho khoảng trống hạn hoặc `EndsAt > now`.
- [ ] **Step 4: Chạy lại lệnh ở Step 2 và `FullyQualifiedName~AccountDeletion`**
Expected: PASS

---

### Task 7: Màn phụ huynh

**Việc này làm gì (nói dễ hiểu):** Tab Thu nhập cho phụ huynh biết mình đã được tính tiền chưa, cần làm gì tiếp, và mở được đơn đăng ký. Người chưa cần nhận tiền không bị hỏi thông tin ngân hàng.

**Cần thêm / còn thiếu:**
- Đã có: `ShareIncomeTab`, `ShareReadingTab`, `CreatorPayoutsTab`, `Dialog`, đường dẫn thông báo tới tab Thu nhập.
- Đã có trên `main` từ Frontend PR 265: `ShareIncomeTab` đặt phần "Nhận tiền" (`CreatorPayoutsTab audience="parent"`, `PayoutSummary`) lên trước phần "Thu nhập từ truyện chia sẻ". Giữ thứ tự này, thẻ đăng ký đứng trên cùng; `showPayouts = false` ẩn cả tiêu đề và nội dung phần "Nhận tiền".
- Cần thêm: thẻ trạng thái, hộp thoại đơn, giải thích ở tab Lượt đọc, năm thông báo, câu nhắc ở gói mua thêm.
- Còn thiếu / ngoài phạm vi: Mobile; đổi bút danh sau khi duyệt.

**Files:** (gốc `AI_Storytelling_Frontend/src`)
- Create: `app/types/parentIncome.ts`, `app/services/parentIncomeService.ts`, `app/features/community-share/IncomeEnrollmentCard.tsx`, `app/features/community-share/IncomeEnrollmentDialog.tsx`
- Modify: `ShareIncomeTab.tsx`, `ShareReadingTab.tsx`, `app/lib/notifications.ts`, `app/features/account/AddOnCard.tsx`
- Test: `tests/unit/features/community-share/incomeEnrollment.test.tsx` (tạo mới); `shareIncomeTab.test.tsx`, `shareReadingTab.test.tsx` (chỉ thêm mock và test mới); `tests/unit/lib/parentCommunityNotifications.test.ts` (chỉ thêm)

**Interfaces:**
- Consumes: hai API phụ huynh ở Task 5.
- Produces: `parentIncomeService.enrollment()`, `.submit(input: ParentIncomeInput)`; `type ParentIncomeEnrollment` khớp `ParentIncomeEnrollmentDto` dạng camelCase; `INCOME_TERMS: { version: '2026-12'; items: string[] }`.

- [ ] **Step 1: Viết test (fail).** Câu hiển thị theo trạng thái:

| Trạng thái | Câu phải có | Nút |
|---|---|---|
| `None`, đủ điều kiện | "Nhận thu nhập từ truyện của bạn", "Truyện vẫn ở thư viện dù bạn không đăng ký." | "Đăng ký nhận thu nhập" |
| `None`, chưa có truyện đăng | "Bạn cần ít nhất 1 truyện đang ở thư viện cộng đồng." | không có |
| `Pending` | "Đơn đang chờ quản trị viên duyệt. Lượt đọc chưa được tính tiền." | không có |
| `Pending`, còn chuyển tiếp | "Đơn đang chờ quản trị viên duyệt. Bạn vẫn được tính tiền đến hết 25/01/2027." | không có |
| `Rejected` | lý do | "Sửa và gửi lại" |
| `Approved` | "Bút danh: Mẹ Sóc", "Được tính tiền từ" + ngày | không có |
| `Suspended` | lý do, "Số dư đã có vẫn được chi trả." | không có |
| còn chuyển tiếp, chưa nộp | "Bạn vẫn được tính tiền đến hết 25/01/2027. Hãy đăng ký trước ngày này." | "Đăng ký nhận thu nhập" |

  `transitionEndsAt` là 00:00 ngày kế tiếp nên ngày hiển thị phải là ngày liền trước theo giờ Việt Nam: `2027-01-25T17:00:00Z` → `25/01/2027`.
  - Hộp thoại: nút gửi khóa khi thiếu bút danh, giới thiệu dưới 20 ký tự hoặc chưa chọn hai ô; có dòng xem trước "Tác giả: …" và nhắc "Bút danh hiện công khai trong thư viện."; đủ 5 ý điều khoản; gửi lại điền sẵn đơn cũ; lỗi API hiện trong hộp thoại và giữ nội dung đã nhập.
  - `showPayouts = false` → không có phần "Nhận tiền". API lỗi → có câu lỗi, nút "Thử lại" và phần "Nhận tiền" vẫn hiện.
  - Tab Lượt đọc khi không được tính tiền: "Lượt đọc hợp lệ chỉ được đếm khi bạn đã được duyệt nhận thu nhập."
  - Năm thông báo mới có câu tiếng Việt và mở `community-share` với `{ tab: 'income' }`.
  - `AddOnCard` loại `submits` có câu "Mua thêm lượt không giúp truyện hoặc đơn nhận thu nhập được duyệt."

- [ ] **Step 2: Thêm mock** `parentIncomeService` (`status: 'Approved'`, `showPayouts: true`) vào `shareIncomeTab.test.tsx` và `shareReadingTab.test.tsx`. Giữ nguyên các `expect` cũ, gồm cả luật không có chữ "Creator", "Đối tác", "nhà sáng tạo".

- [ ] **Step 3: Chạy để thấy fail**

Run (trong `src`): `npx vitest run tests/unit/features/community-share tests/unit/lib/parentCommunityNotifications.test.ts`
Expected: FAIL vì chưa có component

- [ ] **Step 4: Viết component, service và thông báo.** Câu thông báo: `parent_income_enrollment_required` "Hãy đăng ký để tiếp tục nhận thu nhập từ truyện chia sẻ", `parent_income_approved` "Bạn đã được duyệt nhận thu nhập", `parent_income_rejected` "Đơn nhận thu nhập chưa được duyệt", `parent_income_suspended` "Thu nhập từ truyện chia sẻ đang tạm dừng", `parent_income_resumed` "Bạn được tính thu nhập trở lại".

- [ ] **Step 5: Chạy lại lệnh ở Step 3 cùng `tests/unit/features/account`**
Expected: PASS

---

### Task 8: Màn Admin

**Việc này làm gì (nói dễ hiểu):** Admin thấy đơn của phụ huynh ngay cạnh đơn Creator, mở ra xem truyện và lịch sử vi phạm rồi duyệt, từ chối, tạm dừng hoặc mở lại.

**Cần thêm / còn thiếu:**
- Đã có: `AdminCreators`, `CreatorApplicationsTab`, `CreatorApplicationDialog`, `ReasonField`, `adminTodo`.
- Cần thêm: lựa chọn Nhà sáng tạo / Phụ huynh nhận thu nhập, hộp thoại đơn phụ huynh, số việc chờ, nhãn audit.
- Còn thiếu / ngoài phạm vi: không gộp hai loại đơn thành một danh sách.

**Files:** (gốc `AI_Storytelling_Frontend/src`)
- Create: `app/features/staff/ParentIncomeApplicationsTab.tsx`, `app/features/staff/ParentIncomeApplicationDialog.tsx`
- Modify: `app/services/parentIncomeService.ts`, `app/types/parentIncome.ts`, `AdminCreators.tsx`, `adminTodo.ts`, `AdminOverview.tsx`, `app/components/stats/AttentionList.tsx`, `app/lib/auditLabels.ts`
- Test: `tests/unit/staff/parentIncomeApplications.test.tsx` (tạo mới); `adminTodo.test.ts`, `adminTodoLinks.test.tsx`, `adminOverview.test.tsx`, `attentionList.test.tsx`, `overviewStatsTab.test.tsx`, `settingsEntryPoints.test.tsx` (chỉ thêm mock hoặc khóa mới)

**Interfaces:**
- Consumes: sáu API Admin ở Task 5.
- Produces: `parentIncomeAdminService` với `applications`, `application`, `approve`, `reject`, `suspend`, `resume`; `AdminTodo.pendingParentIncome: number | null`, quyền `creator.application.review`, đích `creators` với `{ kind: 'parents' }`.

- [ ] **Step 1: Viết test (fail).**
  - `?kind=parents` mở danh sách đơn phụ huynh; mặc định vẫn là đơn Creator và URL không có `kind`. Mỗi lựa chọn hiện số đơn chờ của nó.
  - Hộp thoại đơn chờ: bút danh, giới thiệu, truyện đang đăng, "Truyện từng bị gỡ vì vi phạm: 1"; duyệt có xác nhận "Duyệt đơn của Lan? Lượt đọc từ lúc này được tính tiền từ quỹ tác giả."; từ chối bắt buộc lý do.
  - Đơn đã duyệt, đang nhận tiền: nút "Tạm dừng" bắt buộc lý do. Đang tạm dừng: nút "Mở lại" và lý do cũ.
  - Lỗi 409 hiện câu của backend, danh sách tải lại.
  - `loadAdminTodo` thiếu quyền thì không gọi API đơn phụ huynh. Số trên menu `creators` cộng thêm `pendingParentIncome`. Dòng việc cần làm: "Đơn nhận thu nhập của phụ huynh chờ duyệt".

- [ ] **Step 2: Chạy để thấy fail**

Run (trong `src`): `npx vitest run tests/unit/staff/parentIncomeApplications.test.tsx tests/unit/staff/adminTodo.test.ts`
Expected: FAIL

- [ ] **Step 3: Viết giao diện.** Nhãn audit: `ParentIncomeApproved` "Duyệt phụ huynh nhận thu nhập", `ParentIncomeRejected` "Từ chối đơn nhận thu nhập", `ParentIncomeSuspended` "Tạm dừng thu nhập của phụ huynh", `ParentIncomeResumed` "Mở lại thu nhập của phụ huynh". Sau mỗi thao tác phát `ADMIN_TODO_CHANGED`.

- [ ] **Step 4: Chạy** `npx vitest run tests/unit/staff tests/unit/components`
Expected: PASS

---

### Task 9: Tài liệu và kiểm chứng toàn bộ

**Việc này làm gì (nói dễ hiểu):** Viết hướng dẫn API, thử cả luồng trên máy và xác nhận không làm hỏng phần khác.

**Cần thêm / còn thiếu:**
- Đã có: template trang hướng dẫn test, hướng dẫn chia sẻ cộng đồng.
- Cần thêm: hướng dẫn mới, sửa mục Thu nhập cũ.
- Còn thiếu / ngoài phạm vi: đưa lên production.

**Files:** (Claude viết)
- Create: `docs/PARENT_INCOME_ENROLLMENT_API_GUIDE.md`, `docs/api/parent-income-enrollment-api-test-guide.html` (từ `_template-api-test-guide.html`)
- Modify: `docs/PARENT_COMMUNITY_PUBLISHING_API_GUIDE.md` mục 1 và 5, `docs/superpowers/specs/2026-12-24-parent-community-publishing-design.md` mục 9 (một dòng trỏ sang spec mới)

- [ ] **Step 1: Viết tài liệu.** Mở trang hướng dẫn trong trình duyệt: không lỗi console, số API và test case đúng.
- [ ] **Step 2: Kiểm chứng Backend.** `dotnet build`, rồi chạy song song unit test, test API và test PostgreSQL. Expected: 0 fail. `dotnet ef migrations has-pending-model-changes` báo không có thay đổi.
- [ ] **Step 3: Kiểm chứng Frontend** (trong `src`): `npm test`, `npm run lint`, `npm run build`, `npm run audit:api`. Expected: 0 lỗi mới.
- [ ] **Step 4: Thử trên máy** với PostgreSQL tạm, bằng tài khoản seed: phụ huynh có truyện đăng → nộp đơn → Admin duyệt → thư viện hiện bút danh → tạm dừng → tab Thu nhập hiện lý do. Kiểm cả màn hẹp 375 px.
- [ ] **Step 5: Đối chiếu diff** với spec: chỉ có file trong plan; không đổi luồng duyệt nội dung, công thức chia quỹ và quy trình chi trả. Tắt server và database tạm do mình bật.
