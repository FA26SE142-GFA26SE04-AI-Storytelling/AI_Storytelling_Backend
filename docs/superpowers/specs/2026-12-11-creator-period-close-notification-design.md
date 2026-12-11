# Thông báo real-time khi chốt kỳ thu nhập Creator — Thiết kế

Ngày: 2026-12-11 · Phạm vi: Backend (`AI_Storytelling_Backend`) + Frontend (`AI_Storytelling_Frontend`) · Luồng 5, 5h

## 1. Lý do

Chốt kỳ (`CreatorPayoutService.ClosePeriodAsync`) cộng thu nhập của kỳ vào số dư từng Creator. Kỳ được chốt theo hai cách: Admin bấm **Chốt kỳ ngay** (`POST /api/v1/admin/creator-payouts/periods/close-now`) hoặc worker `SubscriptionCycleWorker` tự chốt vào ngày chốt kỳ (`PlanSettings.CreatorPeriodCloseDay`). Hiện chốt kỳ **không gửi thông báo nào**, nên:

- Creator không biết số dư đã thay đổi. Trước khi chốt, tab Thu nhập chỉ hiện số ước tính và tab Nhận tiền vẫn ghi "Số dư 0 đ".
- Admin không biết có kỳ vừa chốt và có Creator đang chờ chi, nhất là khi worker tự chốt lúc không ai bấm.

Hạ tầng đã có sẵn: bảng `Notification`, `INotificationService` (`CreateAsync` / `CreateStoredAsync`), SignalR `NotificationHub` (`INotificationRealtimePublisher`), kênh tín hiệu theo chủ đề (`IRealtimeActivityPublisher` + `RealtimeTopics`). `CreatorPayoutService` đã gửi `CreatorPayoutPaid` và `CreatorPayoutCancelled`.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Mỗi lần chốt kỳ thành công (bấm tay hoặc tự động):
  - Mỗi Creator **được cộng tiền** nhận một thông báo: kỳ, số tiền cộng, số dư mới và tình trạng nhận tiền.
  - Admin nhận một thông báo tổng hợp: kỳ, tổng tiền đã chia, số Creator được cộng, số Creator chờ chi và tổng tiền chờ chi, ai chốt. **Luôn gửi**, kể cả khi không ai chờ chi (người dùng chốt).
- Thông báo hiện ngay trên chuông (real-time), không cần tải lại trang.
- Trang đang mở tự tải lại số liệu: tab **Nhận tiền** của Creator, tab **Chi trả** của Admin, và số đếm việc cần làm của Admin.

**Không làm**
- Không gửi email hay push mobile.
- Không đổi cách tính tiền, cách chọn khoảng ngày hay API chốt kỳ.
- Không đổi nội dung thông báo `CreatorPayoutPaid` / `CreatorPayoutCancelled` (mục 9 chỉ đổi thời điểm đẩy và thêm tín hiệu tải lại).

**Phản mục tiêu** (có chạy được vẫn coi là hỏng)
- Thông báo được đẩy real-time cho một lần chốt mà sau đó bị rollback (thông báo "ma").
- Lỗi khi đẩy SignalR làm hỏng hoặc rollback lần chốt kỳ.
- Creator không được cộng tiền (thu nhập 0) vẫn nhận thông báo "0 đ".
- Bấm Chốt kỳ ngay hai lần, hoặc worker và Admin chốt cùng lúc, sinh ra thông báo trùng cho cùng một kỳ.

## 3. Phương án

| Phương án | Mô tả | Được | Mất |
|---|---|---|---|
| **A (đã chọn)** | Trong `ClosePeriodAsync`: lưu thông báo bằng `CreateStoredAsync` **trong** transaction chốt kỳ, gom vào danh sách; sau `CommitTransactionAsync` mới đẩy real-time và phát tín hiệu chủ đề. | Thông báo và tiền cộng cùng một transaction: chốt thành công thì chắc chắn có thông báo, rollback thì không có. Bấm tay và worker đều đi qua đây. Giống mẫu `PublicStorySubmissionService`. | `ClosePeriodAsync` dài hơn một chút. |
| B | Lớp riêng `CreatorPeriodClosedNotifier`, gọi sau commit. | Service gọn hơn. | Thông báo tạo ngoài transaction: server sập ngay sau commit thì tiền đã cộng mà không ai được báo. Thêm file và DI. |
| C | Outbox / domain event. | Bền nhất. | Quá nặng cho sự kiện khoảng một lần mỗi tháng; dự án chưa có hạ tầng này. |

Người dùng chọn **A**.

## 4. Quy tắc nghiệp vụ

### 4.1 Loại thông báo mới (`NotificationType`)

| Giá trị | Tên | Người nhận | Nhóm (`NotificationGroups`) |
|---|---|---|---|
| 53 | `CreatorPeriodEarningCredited` | Creator được cộng tiền | `account` (mặc định, giống `CreatorPayoutPaid`) |
| 54 | `CreatorEarningPeriodClosed` | Admin | `account` (mặc định) |

Cột `Notification.Type` lưu dạng chuỗi, tối đa 40 ký tự (`NotificationConfiguration`). Hai tên trên dưới 40 ký tự nên **không cần migration**.

### 4.2 Thông báo cho Creator — `CreatorPeriodEarningCredited`

- **Người nhận:** đúng các Creator có dòng `PeriodEarning` vừa được ghi trong lần chốt này (thu nhập > 0, tức `credited` trong `ClosePeriodAsync`). Creator đang bị vô hiệu hoá vẫn nhận, vì họ vẫn được cộng tiền và sẽ đọc được khi tài khoản được kích hoạt lại.
- **Payload (JSON, camelCase):**
  ```json
  {
    "periodId": 12,
    "periodStart": "2026-12-01",
    "periodEnd": "2026-12-11",
    "amountVnd": 763,
    "balanceVnd": 763,
    "minimumPayoutVnd": 0,
    "payoutStatus": "Due"
  }
  ```
  - `periodStart` / `periodEnd`: ngày (`yyyy-MM-dd`) của kỳ vừa chốt.
  - `balanceVnd`: số dư **sau khi** cộng (tổng mọi `CreatorBalanceEntry` của Creator, gồm dòng vừa ghi).
  - `payoutStatus`, xét theo thứ tự:
    1. `MissingPayoutAccount`: Creator chưa có `CreatorPayoutAccount`.
    2. `BelowMinimum`: `balanceVnd < minimumPayoutVnd`.
    3. `Due`: còn lại (số dư > 0 và đạt mức tối thiểu). Thông tin nhận tiền đang trong thời gian tạm giữ sau khi đổi vẫn tính là `Due`, giống `GetDueAsync` (vẫn liệt kê, kèm `HoldUntil`). *(Quyết định của Claude.)*

### 4.3 Thông báo cho Admin — `CreatorEarningPeriodClosed`

- **Người nhận:** mọi `UserAccount` có `Role == Administrator`, `Status == Active`, `!IsDeleted`, không bị khoá (`LockedUntil == null || LockedUntil <= now`), **trừ admin vừa bấm Chốt kỳ ngay** (họ đã thấy kết quả trên màn hình). Khi worker tự chốt thì gửi tất cả.
- Chỉ gửi khi vai trò Administrator đang giữ quyền `Permissions.Admin.CreatorPayoutManage`, kiểm bằng `IAccessPolicy.RoleHoldsAsync(RoleCodes.Administrator, ...)`, giống cách `PublicStorySubmissionService` kiểm quyền trước khi báo Moderator.
- **Luôn gửi** mỗi lần chốt thành công, kể cả khi `creditedCreators == 0` hoặc `dueCreators == 0`.
- **Payload:**
  ```json
  {
    "periodId": 12,
    "periodStart": "2026-12-01",
    "periodEnd": "2026-12-11",
    "distributedVnd": 1127,
    "creditedCreators": 2,
    "dueCreators": 1,
    "dueTotalVnd": 763,
    "closedBy": "Admin",
    "closedByUserId": 5,
    "closedByName": "Nguyễn Văn A"
  }
  ```
  - `closedBy`: `"Auto"` khi worker chốt (`adminUserId == null`), lúc đó `closedByUserId` và `closedByName` là `null`. `"Admin"` khi bấm tay, `closedByName` lấy `FullName` (rỗng thì lấy `Username`) của admin.
  - `dueCreators` / `dueTotalVnd`: tính **sau khi** ghi các dòng cộng tiền, theo **đúng quy tắc của `GetDueAsync`**: số dư > 0, số dư ≥ `MinimumPayoutVnd`, Creator `ContentCreator` + `Active` + chưa xoá, có `CreatorPayoutAccount`. Không viết lại quy tắc ở chỗ khác. Tách phần lọc trong `GetDueAsync` thành một hàm private dùng chung, để con số trong thông báo khớp với "Danh sách chi".

### 4.4 Thời điểm lưu và đẩy

Trong `ClosePeriodAsync`, sau khi `AddAsync` các dòng `PeriodEarning`:
1. Gọi `SaveChangesAsync` để các dòng mới được tính vào số dư.
2. Tính số dư từng Creator được cộng, tình trạng nhận tiền, `dueCreators` và `dueTotalVnd`.
3. Lưu thông báo bằng `_notificationService.CreateStoredAsync(...)` (chỉ lưu, không đẩy), gom `(recipientId, NotificationDto)` vào danh sách.
4. Ghi audit (như hiện tại), rồi `CommitTransactionAsync`.
5. **Sau commit:**
   - Với từng mục trong danh sách: `INotificationRealtimePublisher.PublishAsync(recipientId, dto)`.
   - Phát tín hiệu chủ đề mới `RealtimeTopics.CreatorPayouts = "creator_payouts"`, action `"period_closed"`, `EntityId = period.Id`, `ActorUserId = adminUserId`:
     - `PublishToUserAsync` cho từng Creator được cộng tiền.
     - `PublishToRolesAsync(["Administrator"], ...)`.
   - Phát thêm `RealtimeTopics.AdminTodo`, action `"creator_period_closed"`, tới vai trò Administrator, để số đếm "chờ chi" trên menu admin (`adminTodo.ts`, `payoutsDue`) tự cập nhật.
   - Mỗi lần đẩy bọc `try/catch`: lỗi chỉ `LogWarning`, không ném ra ngoài (giống `PublishNoticesAsync`). Lần chốt đã commit vẫn thành công; REST vẫn là nguồn đúng khi client tải lại.
6. Nếu transaction rollback (lỗi bất kỳ hoặc nhánh `periodStart > periodEnd` trong khoá), danh sách bị bỏ, không đẩy gì.

Khoá `PeriodCloseLockId` và kiểm tra `NextPeriodStartAsync` hiện có đã bảo đảm mỗi khoảng ngày chỉ chốt một lần. Thông báo nằm trong cùng transaction nên cũng không bị trùng.

### 4.5 Phụ thuộc mới của `CreatorPayoutService`

Thêm hai tham số constructor **tuỳ chọn** (mặc định `null`), giống `PublicStorySubmissionService`:
- `INotificationRealtimePublisher? notificationPublisher = null`
- `IRealtimeActivityPublisher? activityPublisher = null`

Khi `null` (test cũ, môi trường không có SignalR) thì bỏ qua bước đẩy. Thông báo vẫn được lưu.

## 5. Frontend

### 5.1 Chữ hiển thị (`src/app/lib/notifications.ts`)

- `TEXT` (câu dự phòng khi payload lỗi):
  - `creator_period_earning_credited`: "Thu nhập kỳ vừa chốt đã được cộng vào số dư"
  - `creator_earning_period_closed`: "Một kỳ thu nhập nhà sáng tạo vừa được chốt"
- `detailedText`. Ngày định dạng `dd/MM/yyyy`, tiền dùng `vnd()` có sẵn:
  - `creator_period_earning_credited`:
    `Thu nhập kỳ {start}–{end} đã vào số dư: +{amountVnd}. Số dư hiện tại {balanceVnd}.` cộng thêm theo `payoutStatus`:
    - `Due`: ` Quản trị viên sẽ chuyển khoản cho bạn.`
    - `BelowMinimum`: ` Chưa đủ mức chi tối thiểu {minimumPayoutVnd}, số dư được cộng dồn sang kỳ sau.`
    - `MissingPayoutAccount`: ` Bạn chưa có thông tin nhận tiền, hãy cập nhật để được chi trả.`
  - `creator_earning_period_closed`:
    `Đã chốt kỳ {start}–{end} ({closedBy === "Auto" ? "tự động" : closedByName}): chia {distributedVnd} cho {creditedCreators} nhà sáng tạo. {dueCreators > 0 ? `${dueCreators} nhà sáng tạo chờ chi, tổng ${dueTotalVnd}.` : "Không có nhà sáng tạo nào cần chi."}`
  - Thiếu trường bắt buộc (`amountVnd`, `periodStart`, `periodEnd`) thì trả `null` để dùng câu trong `TEXT`.
- `staffNotificationAction`: hai key mới không bắt đầu bằng `creator_payout_` nên nhánh hiện có không bắt được. **Thêm** nhánh:
  - Role `ContentCreator` + `creator_period_earning_credited` → `{ page: "stats", query: { tab: "payouts" } }`.
  - Role `Administrator` + `creator_earning_period_closed` → `{ page: "creators", query: { tab: "payouts" } }`.

### 5.2 Tự tải lại khi đang mở trang

- `src/app/services/notificationRealtime.ts`: thêm `'creator_payouts'` vào union `RealtimeTopic`.
- `src/app/features/staff/CreatorPayoutsTab.tsx` (tab Nhận tiền của Creator) và `src/app/features/staff/AdminCreatorPayouts.tsx` (tab Chi trả của Admin): `useEffect(() => subscribeActivity(["creator_payouts"], () => { void load(); }), [load])` để tải ngầm lại dữ liệu, không nháy và không reset form đang mở. Dùng `subscribeActivity` trực tiếp (như `StoryTrashView.tsx`), không dùng hook `useRealtimeActivity`: test hiện có của hai component giả lập `react` không có `useRef`. *(Quyết định khi triển khai.)*
- `adminTodo.ts` đã nghe `admin_todo`, không cần sửa.

## 6. File cần sửa

**Backend**
- `src/Core/StoryPlatform.Domain/Enums/NotificationType.cs`: thêm 53, 54 kèm `<summary>`.
- `src/Core/StoryPlatform.Application/Abstractions/Realtime/RealtimeTopics.cs`: thêm `CreatorPayouts = "creator_payouts"`.
- `src/Core/StoryPlatform.Application/Features/CreatorPayouts/Services/CreatorPayoutService.cs`: constructor, `ClosePeriodAsync`, tách hàm lọc "chờ chi" dùng chung với `GetDueAsync`, hàm đẩy sau commit.
- `NotificationGroups.cs`: **không sửa** (hai loại mới rơi vào `Account` mặc định).
- `Database/ai_storytelling_platform.dbml`: thêm hai giá trị enum (tài liệu).
- Test: `tests/StoryPlatform.UnitTests/Features/CreatorPayouts/CreatorPayoutServiceTests.cs`, `tests/StoryPlatform.IntegrationTests/Api/CreatorPayoutApiTests.cs`.

**Frontend**
- `src/app/lib/notifications.ts`
- `src/app/services/notificationRealtime.ts`
- `src/app/features/staff/CreatorPayoutsTab.tsx`
- `src/app/features/staff/AdminCreatorPayouts.tsx`
- Test: `src/tests/unit/guardian/notifications.test.ts`

## 7. Trường hợp biên

| Tình huống | Kỳ vọng |
|---|---|
| Kỳ không có Creator nào được cộng (`credited` rỗng) | Không có thông báo Creator. Admin vẫn nhận, `creditedCreators = 0`, `dueCreators` theo số dư hiện có (có thể > 0 do kỳ trước còn tồn). |
| Creator đủ tiền nhưng chưa có thông tin nhận tiền | Creator: `MissingPayoutAccount`. Không tính vào `dueCreators`. |
| Mức chi tối thiểu = 0 / không đặt | Mọi số dư > 0 có tài khoản nhận tiền → `Due`. |
| Creator còn số dư tồn từ kỳ trước | `balanceVnd` = số dư tồn + `amountVnd`. |
| Admin bấm Chốt kỳ ngay khi đã chốt hết hôm nay | API trả 409 như hiện tại, **không** có thông báo nào. |
| Worker và Admin chốt cùng lúc | Chỉ một lần chốt ghi được (khoá). Chỉ lần đó có thông báo. |
| Chỉ có một Admin và chính họ bấm | Không ai nhận thông báo Admin (đúng quy tắc trừ người bấm). Màn hình của họ vẫn tự tải lại nhờ tín hiệu `creator_payouts` / `admin_todo` gửi theo vai trò. |
| Vai trò Administrator bị gỡ quyền `creator.payout.manage` | Không gửi thông báo Admin. Thông báo Creator vẫn gửi. |
| SignalR lỗi / không có publisher | Chốt kỳ vẫn thành công, thông báo đã lưu, client thấy khi tải lại hoặc kết nối lại. |
| Lỗi sau khi lưu thông báo nhưng trước commit | Rollback: không còn thông báo trong DB, không đẩy gì. |

## 8. Test cần viết

**Unit (`CreatorPayoutServiceTests`)**
1. `CloseNowAsync` với 2 Creator có thu nhập > 0 và 1 Creator thu nhập 0 → `CreateStoredAsync(CreatorPeriodEarningCredited)` đúng 2 lần, đúng người, payload có `amountVnd` / `balanceVnd` đúng. Creator thu nhập 0 không nhận.
2. `payoutStatus` cho 3 trường hợp: chưa có tài khoản nhận tiền → `MissingPayoutAccount`; số dư < mức tối thiểu → `BelowMinimum`; còn lại → `Due`.
3. Admin: 2 Admin hoạt động + 1 Admin bị khoá + admin bấm → chỉ Admin hoạt động khác người bấm nhận `CreatorEarningPeriodClosed`. Payload `closedBy = "Admin"`, `closedByName` đúng.
4. `CloseDuePeriodAsync` (worker) → mọi Admin hoạt động nhận, `closedBy = "Auto"`, `closedByUserId = null`.
5. Kỳ không ai được cộng → vẫn có thông báo Admin với `creditedCreators = 0`.
6. `dueCreators` / `dueTotalVnd` khớp với kết quả `GetDueAsync` gọi ngay sau khi chốt.
7. Đẩy real-time chỉ xảy ra **sau** commit: mock publisher ghi thứ tự gọi, khẳng định `CommitTransactionAsync` được gọi trước `PublishAsync`. Khi lỗi xảy ra trước commit thì `PublishAsync` không được gọi.
8. `PublishAsync` ném lỗi → `CloseNowAsync` vẫn trả kết quả thành công.
9. Chốt lần hai trong ngày (409) → không có `CreateStoredAsync` nào.
10. Vai trò Administrator không giữ quyền `CreatorPayoutManage` → không có thông báo Admin.

**Integration (`CreatorPayoutApiTests`)**
- `CloseNow_StoresPeriodClosedNoticeForOtherAdmins_NotForTheActor`: Admin A gọi `POST /api/v1/admin/creator-payouts/periods/close-now` → `GET /api/v1/Notification` của Admin B có `CreatorEarningPeriodClosed` (đúng `periodId`, `closedBy = "Admin"`, `closedByUserId = A`); Admin A không có. *(Khi triển khai: `CreatorPayoutApiTests` chưa có cách tạo lượt đọc hợp lệ nên phần thông báo Creator chỉ phủ bằng unit test, theo plan Task 2 Step 5.)*

**Frontend (`notifications.test.ts`)**
- `notificationText` cho ba `payoutStatus` và cho thông báo Admin (`Auto` / `Admin`, `dueCreators` 0 và > 0). Payload thiếu trường → câu trong `TEXT`.
- `staffNotificationAction`: Creator → `stats` / `tab=payouts`; Admin → `creators` / `tab=payouts`.

Lệnh kiểm chứng: `dotnet build`, `dotnet test tests/StoryPlatform.UnitTests --filter CreatorPayout`, `dotnet test tests/StoryPlatform.IntegrationTests --filter CreatorPayout`, frontend `npm test -- notifications` và `npm run build`.

## 9. Bổ sung (2026-12-11, người dùng duyệt): Đã chi / Huỷ chi cùng mẫu

**Vấn đề:** `MarkPaidAsync` và `CancelPayoutAsync` gọi `_notificationService.CreateAsync` (lưu **và đẩy ngay**) **bên trong** transaction. Nếu bước sau đó lỗi và rollback, Creator có thể đã nhận real-time một thông báo không còn trong DB. Ngoài ra tab Nhận tiền của Creator và tab Chi trả của Admin không tự tải lại sau khi chi / huỷ chi.

**Quy tắc:**
- Đổi sang `CreateStoredAsync` trong transaction (payload `CreatorPayoutPaid` / `CreatorPayoutCancelled` **giữ nguyên**). Sau `CommitTransactionAsync` mới đẩy, bằng cùng hàm đẩy sau commit với chốt kỳ (mục 4.4), lỗi chỉ ghi log:
  - `INotificationRealtimePublisher.PublishAsync(creatorId, notice)`.
  - `PublishToUserAsync(creatorId, RealtimeActivityEvent(CreatorPayouts, action, payoutId, …, adminUserId))`.
  - `PublishToRolesAsync([Administrator], …CreatorPayouts, action…)` (tab Chi trả của Admin khác) và `PublishToRolesAsync([Administrator], …AdminTodo, action…)` (số đếm chờ chi đổi).
  - `action`: `"payout_paid"` khi Đã chi, `"payout_cancelled"` khi Huỷ chi.
- Lỗi nghiệp vụ (409, 400) hoặc rollback → không đẩy gì.

**Test:**
- Đổi hai `Verify(CreateAsync…)` trong `MarkPaid_RecordsPayoutZeroesBalanceNotifiesAndAudits` và `CancelPayout_RestoresBalanceOnce_AndShowsCancelledInHistory` thành `Verify(CreateStoredAsync…)`, giữ nguyên người nhận, loại và điều kiện payload. Đây là đổi hàm theo thiết kế mới, không nới kỳ vọng. *(Quyết định của Claude.)*
- Mới: Đã chi và Huỷ chi chỉ đẩy sau commit, phát đủ ba tín hiệu với đúng `action`; publisher ném lỗi thì lần chi / huỷ vẫn thành công; Đã chi bị 409 (sai số tiền) thì không lưu và không đẩy gì.

## 10. Tài liệu cần cập nhật

- `Database/ai_storytelling_platform.dbml`: enum `NotificationType`.
- `docs/API_FRONTEND_ACTOR_FLOWS.md`: thêm hai loại thông báo vào phần Luồng 5 / chi trả, nếu tài liệu có liệt kê loại thông báo.

## 11. Ràng buộc

- Không đổi API, DTO, schema DB. Không cần migration.
- Không đổi cách tính tiền, khoá chốt kỳ hay khoảng ngày chốt.
- Code do Codex viết theo `CLAUDE.md` gốc. Claude review và tự chạy build/test.
