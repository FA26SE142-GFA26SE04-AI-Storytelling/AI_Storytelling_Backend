# Thông báo real-time khi chốt kỳ thu nhập Creator — Implementation Plan

> **For agentic workers:** Theo `D:\University\Term9\SEP490\CLAUDE.md`: Codex code từng Task, Claude review diff và tự chạy test. Steps dùng checkbox (`- [ ]`). Không commit.

**Goal:** Mỗi lần chốt kỳ thành công (Admin bấm Chốt kỳ ngay hoặc worker tự chốt), Creator được cộng tiền và Admin nhận thông báo real-time, đồng thời các tab Nhận tiền / Chi trả đang mở tự tải lại.

**Architecture:** Trong `CreatorPayoutService.ClosePeriodAsync`, thông báo được lưu bằng `CreateStoredAsync` trong transaction chốt kỳ, gom vào danh sách và chỉ đẩy qua `INotificationRealtimePublisher` / `IRealtimeActivityPublisher` sau khi commit. Frontend thêm chữ hiển thị, đích điều hướng và nghe chủ đề `creator_payouts` để tải lại.

**Tech Stack:** .NET 8 / EF Core / SignalR, xUnit + Moq + `InMemoryUnitOfWork`; Next.js + TypeScript + Vitest.

**Spec:** `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-11-creator-period-close-notification-design.md`

## Global Constraints

- `NotificationType.CreatorPeriodEarningCredited = 53`, `NotificationType.CreatorEarningPeriodClosed = 54`. Không migration (cột `Type` là chuỗi tối đa 40 ký tự).
- `RealtimeTopics.CreatorPayouts = "creator_payouts"`. Action `"period_closed"` cho chủ đề này, `"creator_period_closed"` cho `RealtimeTopics.AdminTodo`.
- `payoutStatus` chỉ có `"MissingPayoutAccount"` | `"BelowMinimum"` | `"Due"`, xét theo đúng thứ tự đó.
- `closedBy` chỉ có `"Auto"` (worker, `adminUserId == null`) | `"Admin"`.
- Payload JSON camelCase. `periodStart` / `periodEnd` dạng `"yyyy-MM-dd"`.
- Không đổi API, DTO, schema, cách tính tiền, khoá chốt kỳ.
- Đẩy real-time chỉ sau `CommitTransactionAsync`. Lỗi khi đẩy chỉ `LogWarning`, không ném ra ngoài.
- Không sửa `MarkPaidAsync` / `CancelPayoutAsync` (spec mục 9).
- Frontend: chỉ sửa frontend, không `fetch` trực tiếp, chữ tiếng Việt.

## Review Focus

1. Admin bấm Chốt kỳ ngay lần hai trong ngày (409) → không được có thông báo nào. Test: Task 2, `CloseNow_Conflict_SendsNothing`.
2. Kỳ không ai được cộng tiền → Admin vẫn nhận, `creditedCreators = 0`; không Creator nào nhận. Test: Task 2, `CloseNow_NoCreditedCreators_StillNotifiesAdmins`.
3. Creator còn số dư tồn từ kỳ trước → `balanceVnd` = tồn + phần mới. Test: Task 2, `CloseNow_CreatorPayload_BalanceIncludesCarryOver`.
4. SignalR ném lỗi → chốt kỳ vẫn thành công và tiền đã cộng. Test: Task 2, `CloseNow_PublisherThrows_CloseStillSucceeds`.
5. Payload Admin thiếu `closedByName` (worker) → frontend vẫn hiện "tự động", không hiện "null". Test: Task 3, `creator_earning_period_closed auto`.

---

### Task 1: Loại thông báo và chủ đề real-time mới

**Việc này làm gì (nói dễ hiểu):**
Khai báo hai "loại thông báo" mới để hệ thống phân biệt thông báo "thu nhập đã vào số dư" (cho Creator) với "đã chốt kỳ" (cho Admin), và một "kênh" real-time riêng cho chi trả để màn hình đang mở biết phải tải lại. Chỉ là khai báo, chưa ai gửi gì.

**Cần thêm / còn thiếu:**
- Đã có: enum `NotificationType` (tới 52), `RealtimeTopics`, `NotificationGroups` (loại mới tự rơi vào nhóm `account`).
- Cần thêm: `CreatorPeriodEarningCredited = 53`, `CreatorEarningPeriodClosed = 54`, `RealtimeTopics.CreatorPayouts`; cập nhật enum trong `.dbml`.
- Còn thiếu / ngoài phạm vi: việc gửi thông báo nằm ở Task 2.

**Files:**
- Modify: `src/Core/StoryPlatform.Domain/Enums/NotificationType.cs` (thêm sau `BadgeApprovalDecided = 52`, kèm `<summary>` tiếng Việt)
- Modify: `src/Core/StoryPlatform.Application/Abstractions/Realtime/RealtimeTopics.cs`
- Modify: `Database/ai_storytelling_platform.dbml` (enum `NotificationType`, thêm 2 giá trị sau `CreatorPayoutCancelled`)

**Interfaces:**
- Produces: `NotificationType.CreatorPeriodEarningCredited`, `NotificationType.CreatorEarningPeriodClosed`, `RealtimeTopics.CreatorPayouts` (`const string = "creator_payouts"`).

- [ ] **Step 1: Thêm hai giá trị enum, hằng `CreatorPayouts`, cập nhật `.dbml`**
- [ ] **Step 2: Build**
  Run: `dotnet build` (thư mục `AI_Storytelling_Backend`). Expected: Build succeeded, 0 error.

---

### Task 2: Gửi thông báo khi chốt kỳ (`CreatorPayoutService`)

**Việc này làm gì (nói dễ hiểu):**
Khi một kỳ thu nhập được chốt, mỗi Creator được cộng tiền nhận thông báo "thu nhập kỳ này đã vào số dư" (kèm số dư mới và việc có được chi tiền hay chưa), còn Admin nhận một thông báo tổng hợp (chia bao nhiêu, bao nhiêu người chờ chi, ai chốt). Thông báo chỉ hiện ra khi việc chốt đã lưu chắc chắn, nên không bao giờ báo nhầm cho một lần chốt bị huỷ. Màn hình đang mở cũng được ra hiệu để tải lại.

**Cần thêm / còn thiếu:**
- Đã có: `ClosePeriodAsync` (khoá, transaction, ghi `PeriodEarning`, audit), `GetDueAsync` (quy tắc "chờ chi"), `INotificationService.CreateStoredAsync`, `INotificationRealtimePublisher`, `IRealtimeActivityPublisher`, `IAccessPolicy.RoleHoldsAsync`, mẫu `PublicStorySubmissionService.PublishNoticesAsync`.
- Cần thêm: hai tham số constructor tuỳ chọn; tách quy tắc "chờ chi" thành hàm dùng chung; lưu thông báo Creator/Admin trong transaction; đẩy thông báo + tín hiệu `creator_payouts` và `admin_todo` sau commit.
- Còn thiếu / ngoài phạm vi: chữ hiển thị và tải lại phía web (Task 3); sửa `MarkPaidAsync` / `CancelPayoutAsync` (task riêng sau).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorPayouts/Services/CreatorPayoutService.cs` (constructor dòng 43–57; `GetDueAsync` dòng 199–242; `ClosePeriodAsync` dòng 487–561)
- Test: `tests/StoryPlatform.UnitTests/Features/CreatorPayouts/CreatorPayoutServiceTests.cs`
- Test: `tests/StoryPlatform.IntegrationTests/Api/CreatorPayoutApiTests.cs`

**Interfaces:**
- Consumes: Task 1.
- Constructor mới (thêm vào **cuối**, giữ nguyên thứ tự cũ để test và DI cũ không vỡ):
  ```csharp
  public CreatorPayoutService(
      IUnitOfWork unitOfWork, ICreatorStatisticsService statistics, IAuditLogWriter auditLogWriter,
      INotificationService notificationService,
      IAccessPolicy? accessPolicy = null,
      ILogger<CreatorPayoutService>? logger = null,
      IEmailSender? emailSender = null,
      INotificationRealtimePublisher? notificationPublisher = null,
      IRealtimeActivityPublisher? activityPublisher = null)
  ```
- Hàm private dùng chung (Codex tự đặt chi tiết bên trong):
  `private async Task<IReadOnlyList<CreatorPayoutDueDto>> ListDueAsync(CancellationToken ct)` — đúng logic hiện tại của `GetDueAsync`; `GetDueAsync` chỉ gọi lại hàm này. Kết quả của `GetDueAsync` không đổi.
- `ClosePeriodAsync` vẫn trả `(CreatorEarningPeriod Period, int CreditedCreators)?`. Danh sách thông báo cần đẩy được đẩy ngay trong `ClosePeriodAsync` sau commit (không đổi chữ ký public nào).

**Quy tắc cài đặt (lấy từ spec 4.2–4.4):**
- Sau vòng `AddAsync` các dòng `PeriodEarning`: `SaveChangesAsync`, rồi:
  - Mỗi `row` trong `credited`: `balanceVnd` = tổng `CreatorBalanceEntry.AmountVnd` của Creator; `payoutStatus` theo thứ tự Global Constraints, `minimumPayoutVnd = settings.MinimumPayoutVnd`; `CreateStoredAsync(row.CreatorUserId, CreatorPeriodEarningCredited, payload)`.
  - Admin: chỉ khi `await _accessPolicy.RoleHoldsAsync(RoleCodes.Administrator, Permissions.Admin.CreatorPayoutManage, ct)`. Người nhận = `Role == Administrator && Status == Active && !IsDeleted && (LockedUntil == null || LockedUntil <= now) && Id != adminUserId`. `due = await ListDueAsync(ct)`; `dueCreators = due.Count`, `dueTotalVnd = due.Sum(BalanceVnd)`. `closedByName` = `FullName` không rỗng, nếu rỗng thì `Username`; `null` khi worker.
  - Gom `(int RecipientId, NotificationDto Notice)` vào một `List`.
- Sau `CommitTransactionAsync`: với từng mục `PublishAsync`; rồi `PublishToUserAsync(creatorId, new RealtimeActivityEvent(RealtimeTopics.CreatorPayouts, "period_closed", period.Id, null, null, adminUserId))` cho từng Creator được cộng; `PublishToRolesAsync([RoleCodes.Administrator], …CreatorPayouts, "period_closed"…)` và `PublishToRolesAsync([RoleCodes.Administrator], …AdminTodo, "creator_period_closed"…)`. Mỗi lời gọi bọc `try/catch (Exception ex)` → `_logger?.LogWarning(ex, ...)`. Dùng đúng chuỗi vai trò mà `PublishToRolesAsync` ở các service khác đang dùng.
- Rollback (nhánh `periodStart > periodEnd` hoặc `catch`) → không đẩy gì.

- [ ] **Step 1: Viết test (unit) — tất cả dùng `_store`, `SeedCreator`, `SetupEarnings`, `SetMinimumPayout`, `SeedPeriod`, `Day` sẵn có**

  Thêm vào lớp test: `Mock<INotificationRealtimePublisher> _realtime`, `Mock<IRealtimeActivityPublisher> _activity`, và helper `CreatorPayoutService WithPublishers()` dựng service với hai mock này (đặt tham số có tên). `_notifications.Setup(CreateStoredAsync…)` trả `new NotificationDto { Id = … }` để danh sách không null. Đọc payload bằng `Callback` ghi lại `(recipient, type, payload)` rồi `JsonDocument.Parse`.

  1. `CloseNow_NotifiesOnlyCreditedCreators_WithAmountAndBalance` — Creator A thu nhập 69_000, Creator B thu nhập 0 (`SetupEarnings((CreatorA, 28, 69_000), (CreatorB, 1, 0))`). Assert: `CreateStoredAsync(CreatorA, CreatorPeriodEarningCredited, …)` đúng 1 lần, không lần nào cho `CreatorB`; payload A: `amountVnd = 69000`, `balanceVnd = 69000`, `periodStart = "2026-11-01"`, `periodEnd = "2026-11-26"` (dùng mốc của test `CloseNow_AfterPreviousMonthClosed_…`).
  2. `CloseNow_CreatorPayload_BalanceIncludesCarryOver` — `SeedCreator(CreatorA, 5_000)`, thu nhập 10_000 → `balanceVnd = 15000`, `amountVnd = 10000`.
  3. `CloseNow_CreatorPayoutStatus` (Theory hoặc 3 Fact):
     - chưa có tài khoản (`withAccount: false`), mức tối thiểu 0 → `"MissingPayoutAccount"`;
     - mức tối thiểu 100_000, số dư sau cộng 69_000 → `"BelowMinimum"`, `minimumPayoutVnd = 100000`;
     - mức tối thiểu 0, có tài khoản → `"Due"`.
  4. `CloseNow_NotifiesOtherActiveAdmins_NotTheActor` — seed Admin 6 (`FullName = "Admin Six"`, Active) làm người bấm, Admin 8 (`LockedUntil = now + 1 ngày`), Admin 9 (`Status = Disabled`); gọi `CloseNowAsync(6, now)`. Assert: `CreatorEarningPeriodClosed` gửi cho `AdminId` (1) đúng 1 lần; không cho 6, 8, 9. Payload: `closedBy = "Admin"`, `closedByUserId = 6`, `closedByName = "Admin Six"`, `creditedCreators = 1`, `distributedVnd = 69000`.
  5. `CloseDue_Worker_NotifiesAllActiveAdmins_ClosedByAuto` — `PlanSettings.CreatorPeriodCloseDay = 1`, `CloseDuePeriodAsync(2026-12-01 03:00Z)`. Assert: `AdminId` nhận; payload `closedBy = "Auto"`, `closedByUserId` là JSON null, `closedByName` là JSON null.
  6. `CloseNow_NoCreditedCreators_StillNotifiesAdmins` — `SetupEarnings()` rỗng, seed Admin 7 (Active). Assert: Admin 7 nhận, `creditedCreators = 0`; không có `CreatorPeriodEarningCredited` nào.
  7. `CloseNow_AdminDueCounts_MatchGetDue` — A (thu nhập 69_000, có tài khoản), C (`SeedCreator(CreatorC, 20_000, withAccount: false)`), mức tối thiểu 0. Assert: `dueCreators == (await _sut.GetDueAsync()).Count` (= 1) và `dueTotalVnd == 69000`.
  8. `CloseNow_PublishesOnlyAfterCommit` — `_realtime.Setup(PublishAsync…).Callback(() => order.Add("publish:" + _store.Calls.Contains("commit")))`. Assert: mọi phần tử là `"publish:True"`, có ít nhất 1. `_activity` nhận `PublishToUserAsync(CreatorA, It.Is<RealtimeActivityEvent>(e => e.Topic == "creator_payouts" && e.Action == "period_closed"), …)` 1 lần và `PublishToRolesAsync(…, It.Is<RealtimeActivityEvent>(e => e.Topic == "admin_todo" && e.Action == "creator_period_closed"), …)` 1 lần.
  9. `CloseNow_PublisherThrows_CloseStillSucceeds` — `_realtime.Setup(PublishAsync…).ThrowsAsync(new InvalidOperationException())`, `_activity` cũng ném. Assert: `CloseNowAsync` trả kết quả, `BalanceOf(CreatorA) == 69000`, `_store.Calls` chứa `"commit"`.
  10. `CloseNow_Conflict_SendsNothing` — chốt lần 1, `_notifications.Invocations.Clear()`, `_realtime.Invocations.Clear()`; lần 2 ném `ConflictException`. Assert: `CreateStoredAsync` `Times.Never`, `PublishAsync` `Times.Never`.
  11. `CloseNow_AdminRoleLacksPayoutPermission_NoAdminNotice` — `Mock<IAccessPolicy>`: `EnsureAsync` trả admin, `RoleHoldsAsync(RoleCodes.Administrator, Permissions.Admin.CreatorPayoutManage, …)` trả `false`. Assert: không có `CreatorEarningPeriodClosed`; Creator A vẫn nhận `CreatorPeriodEarningCredited`.
  12. `CloseNow_WithoutPublishers_StillStoresNotices` — dùng `_sut` (không publisher). Assert: `CreateStoredAsync(CreatorA, CreatorPeriodEarningCredited, …)` 1 lần, không ném.

- [ ] **Step 2: Chạy để thấy fail**
  Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorPayoutServiceTests"`
  Expected: các test mới FAIL (chưa có `CreateStoredAsync` / tham số constructor), test cũ PASS.

- [ ] **Step 3: Cài đặt trong `CreatorPayoutService.cs` theo "Quy tắc cài đặt" ở trên**

- [ ] **Step 4: Chạy lại unit test**
  Run: lệnh Step 2. Expected: tất cả PASS, kể cả test cũ (không sửa kỳ vọng test cũ).

- [ ] **Step 5: Integration test** trong `CreatorPayoutApiTests.cs`: `CloseNow_CreatesPeriodNotifications` — theo cách các test hiện có trong file dựng dữ liệu đọc hợp lệ và gọi `POST /api/v1/admin/creator-payouts/periods/close-now`; sau đó đăng nhập Creator được cộng, `GET /api/v1/notifications` có phần tử `type == "CreatorPeriodEarningCredited"`. Nếu file không có sẵn cách tạo lượt đọc hợp lệ cho Creator, **dừng và báo** thay vì tự dựng hạ tầng mới.
  Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~CreatorPayoutApiTests"`. Expected: PASS.

- [ ] **Step 6: Build toàn bộ**
  Run: `dotnet build`. Expected: 0 error, không thêm warning mới.

---

### Task 3: Frontend — chữ thông báo, điều hướng, tự tải lại

Repo: `D:\University\Term9\SEP490\AI_Storytelling_Frontend`

**Việc này làm gì (nói dễ hiểu):**
Cho trang web hiện câu thông báo dễ hiểu ("Thu nhập kỳ 01/12–11/12/2026 đã vào số dư: +763 đ…"), bấm vào thì mở đúng tab Nhận tiền (Creator) hoặc Chi trả (Admin), và nếu người dùng đang mở sẵn các tab đó thì số liệu tự cập nhật không cần F5.

**Cần thêm / còn thiếu:**
- Đã có: `notifications.ts` (`TEXT`, `detailedText`, `vnd()`, `staffNotificationAction`), `notificationRealtime.ts` (`RealtimeTopic`), hook `useRealtimeActivity`, `adminTodo.ts` đã nghe `admin_todo`.
- Cần thêm: 2 câu `TEXT`, 2 nhánh `detailedText`, 2 nhánh `staffNotificationAction`, topic `'creator_payouts'`, đăng ký tải lại ở 2 tab.
- Còn thiếu / ngoài phạm vi: app mobile; khu phụ huynh (không nhận hai loại này).

**Files:**
- Modify: `src/app/lib/notifications.ts`
- Modify: `src/app/services/notificationRealtime.ts` (union `RealtimeTopic`, dòng ~8–12)
- Modify: `src/app/features/staff/CreatorPayoutsTab.tsx` (sau `useEffect` dòng 30)
- Modify: `src/app/features/staff/AdminCreatorPayouts.tsx` (sau `useEffect` dòng 36)
- Test: `src/tests/unit/guardian/notifications.test.ts`

**Interfaces:**
- Consumes: payload Task 2 (spec 4.2, 4.3), topic `"creator_payouts"`.

**Chữ cố định (copy đúng):**
- `TEXT.creator_period_earning_credited = "Thu nhập kỳ vừa chốt đã được cộng vào số dư"`
- `TEXT.creator_earning_period_closed = "Một kỳ thu nhập nhà sáng tạo vừa được chốt"`
- Ngày `"2026-12-01"` → `"01/12/2026"` (tách chuỗi, không qua `new Date` để tránh lệch múi giờ).
- `creator_period_earning_credited` (cần `amountVnd`, `periodStart`, `periodEnd`, thiếu → `null`):
  `Thu nhập kỳ ${start}–${end} đã vào số dư: +${vnd(amountVnd)}. Số dư hiện tại ${vnd(balanceVnd)}.` + hậu tố:
  - `Due`: `" Quản trị viên sẽ chuyển khoản cho bạn."`
  - `BelowMinimum`: `` ` Chưa đủ mức chi tối thiểu ${vnd(minimumPayoutVnd)}, số dư được cộng dồn sang kỳ sau.` ``
  - `MissingPayoutAccount`: `" Bạn chưa có thông tin nhận tiền, hãy cập nhật để được chi trả."`
  - khác: không hậu tố.
- `creator_earning_period_closed` (cần `periodStart`, `periodEnd`, `distributedVnd`, thiếu → `null`):
  `Đã chốt kỳ ${start}–${end} (${who}): chia ${vnd(distributedVnd)} cho ${creditedCreators} nhà sáng tạo. ` + (`dueCreators > 0` ? `${dueCreators} nhà sáng tạo chờ chi, tổng ${vnd(dueTotalVnd)}.` : `"Không có nhà sáng tạo nào cần chi."`)
  `who` = `"tự động"` khi `closedBy === "Auto"` hoặc `closedByName` không phải chuỗi khác rỗng; ngược lại `closedByName`.
- `staffNotificationAction`: role `ContentCreator` + `creator_period_earning_credited` → `{ page: "stats", query: { tab: "payouts" } }`; role `Administrator` + `creator_earning_period_closed` → `{ page: "creators", query: { tab: "payouts" } }`.
- Hai tab: `useEffect(() => subscribeActivity(["creator_payouts"], () => { void load(); }), [load]);` (không dùng `useRealtimeActivity`: test của hai component giả lập `react` không có `useRef`). `load` không đụng form / dialog đang mở nên không cần thêm cờ.

- [ ] **Step 1: Viết test trong `notifications.test.ts`** (dùng helper `n(type)` sẵn có, thêm `payload`):
  - Creator `Due`: payload `{ periodStart: "2026-12-01", periodEnd: "2026-12-11", amountVnd: 763, balanceVnd: 763, minimumPayoutVnd: 0, payoutStatus: "Due" }` → `"Thu nhập kỳ 01/12/2026–11/12/2026 đã vào số dư: +763 đ. Số dư hiện tại 763 đ. Quản trị viên sẽ chuyển khoản cho bạn."`
  - Creator `BelowMinimum` (`minimumPayoutVnd: 100000`) → chứa `"Chưa đủ mức chi tối thiểu 100.000 đ"`.
  - Creator `MissingPayoutAccount` → kết thúc bằng `"hãy cập nhật để được chi trả."`
  - Creator payload thiếu `amountVnd` → `"Thu nhập kỳ vừa chốt đã được cộng vào số dư"`.
  - Admin auto: `{ periodStart: "2026-12-01", periodEnd: "2026-12-11", distributedVnd: 1127, creditedCreators: 2, dueCreators: 1, dueTotalVnd: 763, closedBy: "Auto", closedByUserId: null, closedByName: null }` → `"Đã chốt kỳ 01/12/2026–11/12/2026 (tự động): chia 1.127 đ cho 2 nhà sáng tạo. 1 nhà sáng tạo chờ chi, tổng 763 đ."`
  - Admin bấm tay, `dueCreators: 0`, `closedByName: "Nguyễn Văn A"` → chứa `"(Nguyễn Văn A)"` và kết thúc `"Không có nhà sáng tạo nào cần chi."`
  - `staffNotificationAction(n('CreatorPeriodEarningCredited'), 'ContentCreator')` → `{ page: 'stats', query: { tab: 'payouts' } }`; `staffNotificationAction(n('CreatorEarningPeriodClosed'), 'Administrator')` → `{ page: 'creators', query: { tab: 'payouts' } }`.
- [ ] **Step 2: Chạy thấy fail**
  Run: `npm test -- notifications`. Expected: các test mới FAIL.
- [ ] **Step 3: Cài đặt theo "Chữ cố định" ở trên** trong 4 file.
- [ ] **Step 4: Chạy test và build**
  Run: `npm test -- notifications` → PASS; `npm run build` → thành công, không lỗi type.

---

## Kiểm chứng cuối (Claude)

- `git status` / `git diff` ở cả hai repo: chỉ có file trong các mục Files.
- `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorPayout"`, `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~CreatorPayout"`, `npm test -- notifications`, `npm run build`.
- Đối chiếu diff với spec mục 4, 7 và các phản mục tiêu ở mục 2.
