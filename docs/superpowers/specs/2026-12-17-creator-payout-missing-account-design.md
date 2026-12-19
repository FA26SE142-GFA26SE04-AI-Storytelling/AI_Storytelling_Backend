# Chi trả Creator: hiện cả Creator chưa có thông tin nhận tiền và nhắc họ bổ sung khi chốt kỳ — Thiết kế

Ngày: 2026-12-17 · Phạm vi: Backend (`AI_Storytelling_Backend`) + Frontend (`AI_Storytelling_Frontend/src`)

## 1. Lý do

Admin bấm **Chốt kỳ ngay**, Creator được cộng tiền (ví dụ số dư 7.169 đ), nhưng tab **Chi trả** của Admin không hiện Creator đó. Nguyên nhân: `CreatorPayoutService.ListDueAsync` dựng danh sách từ bảng `CreatorPayoutAccount`, nên Creator chưa nhập ngân hàng / số tài khoản / chủ tài khoản bị loại hẳn. Admin không biết còn ai đang có tiền chờ chi.

Phía Creator, thông báo chốt kỳ `CreatorPeriodEarningCredited` chỉ nối thêm một câu "Bạn chưa có thông tin nhận tiền…" ở cuối, dễ bị bỏ qua. Creator có số dư tồn từ kỳ trước nhưng kỳ này không được cộng thì không nhận gì.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
1. Tab Chi trả của Admin hiện **mọi** Creator đủ điều kiện chi (theo số dư và mức tối thiểu), kể cả Creator chưa có thông tin nhận tiền. Những dòng này được đánh dấu rõ và không thể bấm "Đã chi".
2. Mỗi lần chốt kỳ (Admin bấm tay hoặc worker tự chốt), Creator có số dư > 0 mà chưa có thông tin nhận tiền nhận **một thông báo riêng** yêu cầu bổ sung. Bấm vào thông báo mở tab Nhận tiền.
3. Khi Creator vừa nhập thông tin nhận tiền, tab Chi trả của Admin tự tải lại.

**Không làm**
- Không thêm nút "Nhắc bổ sung" cho Admin (người dùng đã chọn phương án A).
- Không nhắc định kỳ ngoài lần chốt kỳ (không job nhắc riêng, không gửi email).
- Không đổi quy tắc Đã chi: `MarkPaidAsync` vẫn trả 409 "Nhà sáng tạo chưa nhập thông tin nhận tiền." khi thiếu tài khoản.
- Không đổi thông báo `CreatorPeriodEarningCredited` hiện có (payload và chữ giữ nguyên).
- Không migration.

**Phản mục tiêu** (làm vậy là hỏng dù code chạy)
- Số "Creator đến hạn chi trả" trên menu / Tổng quan admin tăng lên vì tính cả người chưa có tài khoản. Con số đó là việc Admin **làm được ngay**, nên chỉ đếm dòng có tài khoản.
- Gộp tổng tiền của người chưa có tài khoản vào "tổng cần chi" khiến Admin chuẩn bị chuyển số tiền không chuyển được.
- Creator nhận nhiều thông báo nhắc trong một lần chốt.

## 3. Phương án

| | Cách | Được | Mất |
|---|---|---|---|
| **A (đã chọn)** | Thông báo riêng mỗi lần chốt kỳ, gửi cho mọi Creator có số dư > 0 và chưa có tài khoản. | Đơn giản, không cần API mới, không dồn dập (mỗi kỳ một lần). | Admin không chủ động nhắc lại được giữa hai kỳ. |
| B | Như A, thêm nút "Nhắc bổ sung" trên dòng ở tab Chi trả. | Admin chủ động. | Cần API mới, phải giới hạn số lần nhắc để tránh spam. |

Người dùng chọn **A**.

## 4. Quy tắc nghiệp vụ

### 4.1 Danh sách chi (`GET /api/v1/admin/creator-payouts/due`)

- **Ai được liệt kê** (không đổi, chỉ bỏ điều kiện có tài khoản): số dư > 0, số dư ≥ `MinimumPayoutVnd`, `Role == ContentCreator`, `Status == Active`, `!IsDeleted`.
- **DTO `CreatorPayoutDueDto`** thêm và đổi:
  - Thêm `bool HasPayoutAccount`.
  - `BankName`, `AccountNumber`, `AccountHolderName` đổi thành `string?`. Là `null` khi chưa có tài khoản. Khi có tài khoản thì giữ nguyên giá trị như hiện tại.
  - `HoldUntil` là `null` khi chưa có tài khoản.
- **Thứ tự:** dòng có tài khoản trước (`HasPayoutAccount` giảm dần), rồi số dư giảm dần, rồi `CreatorUserId` tăng dần.
- `ListDueAsync` vẫn là **một** hàm dùng chung. Thêm một hàm phụ (hoặc lọc tại chỗ gọi) lấy các dòng `HasPayoutAccount == true` cho những chỗ cần "chi được ngay".

### 4.2 Thông báo cho Admin `CreatorEarningPeriodClosed`

- `dueCreators` / `dueTotalVnd` **giữ nghĩa cũ**: chỉ tính dòng `HasPayoutAccount == true`.
- Thêm hai trường vào payload: `missingAccountCreators` (số dòng `HasPayoutAccount == false` trong danh sách chi) và `missingAccountTotalVnd` (tổng số dư của các dòng đó).

### 4.3 Thông báo mới cho Creator: `CreatorPayoutAccountRequired`

- `NotificationType.CreatorPayoutAccountRequired = 56`. Tên dài 28 ký tự, dưới giới hạn 40 của cột `Type` nên **không migration**. Nhóm `NotificationGroups` để mặc định `account`, giống 53/54.
- **Khi nào gửi:** trong `StorePeriodClosedNoticesAsync`, ngay sau phần thông báo Creator hiện có. Chạy trong cùng transaction chốt kỳ. Đẩy real-time sau commit qua `PublishPayoutsChangedAsync`, giống thông báo 53/54.
- **Người nhận:** mọi `UserAccount` có `Role == ContentCreator`, `Status == Active`, `!IsDeleted`, tổng `CreatorBalanceEntry.AmountVnd` > 0 (tính **sau** khi đã ghi các dòng cộng tiền của kỳ này) và **không** có `CreatorPayoutAccount`.
  - Không phụ thuộc mức chi tối thiểu: số dư dưới mức tối thiểu vẫn được nhắc, vì sớm muộn họ cũng cần tài khoản.
  - Không phụ thuộc việc kỳ này có được cộng tiền hay không: người chỉ có số dư tồn cũng được nhắc.
  - Mỗi Creator nhận **đúng một** thông báo loại này trong mỗi lần chốt.
- **Payload:**
  ```json
  { "periodId": 12, "periodStart": "2026-12-12", "periodEnd": "2026-12-17", "balanceVnd": 7169, "minimumPayoutVnd": 0 }
  ```
- Thông báo `CreatorPeriodEarningCredited` vẫn gửi như cũ, kể cả với `payoutStatus = "MissingPayoutAccount"`. Một Creator được cộng tiền mà chưa có tài khoản sẽ nhận cả hai thông báo. *(Quyết định của Claude: không đổi hành vi đã có test.)*
- Danh sách `creatorIds` truyền vào `PublishPayoutsChangedAsync` gồm cả người được nhắc, để tab Nhận tiền của họ tự tải lại.

### 4.4 Admin tự tải lại khi Creator nhập thông tin nhận tiền

Trong `UpdatePayoutAccountAsync`, sau khi lưu thành công (cả lần nhập đầu lẫn lần đổi), phát cho vai trò Administrator:
- `RealtimeTopics.CreatorPayouts`, action `"payout_account_updated"`, `EntityId = creator.Id`;
- `RealtimeTopics.AdminTodo`, action `"creator_payout_account_updated"`.

Bọc `try/catch` và chỉ `LogWarning` như `TryPublishAsync`. Khi `_activityPublisher == null` thì bỏ qua. *(Quyết định của Claude: để Admin thấy dòng chuyển từ "chưa có tài khoản" sang "chi được" mà không cần tải lại trang.)*

## 5. Frontend (`AI_Storytelling_Frontend/src`)

### 5.1 Kiểu dữ liệu (`app/types/creatorAdmin.ts`)
`CreatorPayoutDue`: thêm `hasPayoutAccount: boolean`; `bankName`, `accountNumber`, `accountHolderName` đổi thành `string | null`.

### 5.2 Tab Chi trả (`app/features/staff/AdminCreatorPayouts.tsx`)
- Dòng `hasPayoutAccount === false`:
  - Cột Số dư: dưới số tiền thêm pill `"Chưa có thông tin nhận tiền"` (class `pill wait`, như pill tạm giữ).
  - Ba cột ngân hàng hiện `—`.
  - Nút "Đã chi" bị khoá, `title` = `"Nhà sáng tạo chưa nhập thông tin nhận tiền; hệ thống đã nhắc họ bổ sung khi chốt kỳ."`
  - Nút "Lịch sử" vẫn bấm được.
- Dòng tiêu đề (thay chữ `{n} nhà sáng tạo · tổng X`):
  - `"{p} nhà sáng tạo có thể chi · tổng {X}"`, với p và X chỉ tính dòng có tài khoản.
  - Nếu có dòng thiếu tài khoản, thêm `" · {m} chờ bổ sung thông tin nhận tiền ({Y})"`.
  - Phần nào bằng 0 thì không hiện phần đó. Không có dòng nào thì không hiện cả dòng tiêu đề, như hiện tại.
- Đoạn mô tả `<p className="sub">`: thêm câu `"Nhà sáng tạo chưa nhập thông tin nhận tiền vẫn được liệt kê để theo dõi nhưng chưa chi được; hệ thống nhắc họ bổ sung mỗi lần chốt kỳ."`
- Comment JSDoc đầu component: bỏ ý "và đã nhập thông tin nhận tiền".
- Hộp thoại Đã chi chỉ mở được từ dòng có tài khoản. Trong luồng tải lại sau lỗi (`useAction`), nếu dòng đang chi trở thành `hasPayoutAccount === false` thì đóng hộp thoại, giống nhánh `holdUntil`.

### 5.3 Số đếm việc cần làm (`app/features/staff/adminTodo.ts`)
`payoutsDue` = số dòng `hasPayoutAccount === true` (thay cho `d.length`).

### 5.4 Thông báo (`app/lib/notifications.ts`)
- `TEXT.creator_payout_account_required`: `"Hãy bổ sung thông tin nhận tiền để được chi trả"`.
- `detailedText`, `creator_payout_account_required`: `` `Kỳ ${start}–${end} đã chốt. Bạn đang có ${vnd(balanceVnd)} chờ chi nhưng chưa có thông tin nhận tiền. Hãy nhập ngân hàng, số tài khoản và tên chủ tài khoản ngay để được chi trả.` `` Thiếu `balanceVnd`, `periodStart` hoặc `periodEnd` thì trả `null`, để dùng câu trong `TEXT`.
- `creator_earning_period_closed`: khi `missingAccountCreators > 0`, nối thêm `` ` ${missingAccountCreators} nhà sáng tạo chưa có thông tin nhận tiền (${vnd(missingAccountTotalVnd)}).` `` Thiếu trường này (thông báo cũ) thì giữ nguyên câu như hiện tại.
- Điều hướng: key mới bắt đầu bằng `creator_payout_`, nên nhánh có sẵn trong `staffNotificationAction` đã đưa ContentCreator tới `{ page: "stats", query: { tab: "payouts" } }`. **Không sửa**, chỉ thêm test khẳng định.

## 6. File cần sửa

**Backend**
- `src/Core/StoryPlatform.Domain/Enums/NotificationType.cs`: thêm `CreatorPayoutAccountRequired = 56` kèm `<summary>`.
- `src/Core/StoryPlatform.Application/Features/CreatorPayouts/DTOs/CreatorPayoutDtos.cs`: `CreatorPayoutDueDto`.
- `src/Core/StoryPlatform.Application/Features/CreatorPayouts/Services/CreatorPayoutService.cs`: `ListDueAsync`, `StorePeriodClosedNoticesAsync`, `ClosePeriodAsync` (truyền thêm creatorIds được nhắc), `UpdatePayoutAccountAsync`.
- `Database/ai_storytelling_platform.dbml`: thêm giá trị enum (tài liệu).
- Test: `tests/StoryPlatform.UnitTests/Features/CreatorPayouts/CreatorPayoutServiceTests.cs`, `tests/StoryPlatform.IntegrationTests/Api/CreatorPayoutApiTests.cs`.

**Frontend**
- `app/types/creatorAdmin.ts`, `app/features/staff/AdminCreatorPayouts.tsx`, `app/features/staff/adminTodo.ts`, `app/lib/notifications.ts`.
- Test: `tests/unit/staff/adminCreatorPayouts.test.tsx`, `tests/unit/staff/adminTodo.test.ts`, `tests/unit/guardian/notifications.test.ts`.

## 7. Trường hợp biên

| Tình huống | Kỳ vọng |
|---|---|
| Creator số dư ≥ mức tối thiểu, chưa có tài khoản | Có trong danh sách chi với `hasPayoutAccount=false`; không tính vào `dueCreators` / `payoutsDue`; nhận `CreatorPayoutAccountRequired` khi chốt. |
| Creator số dư > 0 nhưng < mức tối thiểu, chưa có tài khoản | Không có trong danh sách chi; vẫn nhận `CreatorPayoutAccountRequired`. |
| Creator chỉ có số dư tồn, kỳ này không được cộng, chưa có tài khoản | Nhận `CreatorPayoutAccountRequired`; không nhận `CreatorPeriodEarningCredited`. |
| Creator bị vô hiệu hoá / đã xoá, chưa có tài khoản | Không nhận nhắc; không có trong danh sách chi (như cũ). |
| Creator đã có tài khoản (kể cả đang tạm giữ) | Không nhận nhắc; danh sách chi như cũ, `hasPayoutAccount=true`. |
| Số dư ≤ 0 | Không nhắc, không liệt kê. |
| Chốt kỳ bị 409 (đã chốt hết hôm nay) hoặc rollback | Không có thông báo nhắc nào. |
| Admin gọi Đã chi cho dòng chưa có tài khoản (gọi API trực tiếp) | 409 "Nhà sáng tạo chưa nhập thông tin nhận tiền." như hiện tại. |
| Publisher real-time lỗi / null | Chốt kỳ và lưu tài khoản vẫn thành công; thông báo đã lưu. |
| Vai trò Administrator không giữ quyền `creator.payout.manage` | Không gửi thông báo Admin (như cũ); thông báo nhắc Creator vẫn gửi. |

## 8. Test cần viết / cập nhật

**Test cũ đổi kỳ vọng theo thiết kế này (được phép sửa, không phải "sửa cho pass"):**
- `GetDue_DefaultMinimum_ListsOnlyActiveCreatorsWithBalanceFrom200kAndPayoutAccount`: `CreatorB` (300.000 đ, chưa có tài khoản) **có** trong danh sách với `HasPayoutAccount=false`, các trường ngân hàng `null`, đứng sau các dòng có tài khoản. Đổi tên test cho đúng nghĩa mới.
- `CloseNow_AdminDueCounts_MatchGetDue`: `dueCreators` / `dueTotalVnd` khớp các dòng `HasPayoutAccount=true` của `GetDueAsync`; `missingAccountCreators` / `missingAccountTotalVnd` khớp các dòng còn lại.
- Integration `Creator_EntersPayoutAccount_AdminMarksPaidThenCancels`: bước "chưa nhập thông tin nhận tiền" trước đây khẳng định Creator **không** có trong danh sách chi. Theo thiết kế này, Creator có mặt với `hasPayoutAccount=false`, `bankName`/`accountNumber` là `null`. Sau khi nhập thì `hasPayoutAccount=true`. *(Quyết định của Claude khi triển khai, 2026-12-17: thay cho test integration mới riêng.)*
- Test nào khác hỏng vì đổi DTO hoặc thứ tự thì **dừng và báo**, không tự sửa kỳ vọng.

**Unit mới (`CreatorPayoutServiceTests`)**
1. `CloseNow_CreatorWithoutAccount_GetsAccountRequiredNotice`: Creator A được cộng tiền, chưa có tài khoản → đúng một `CreatorPayoutAccountRequired` cho A, payload `balanceVnd` và `periodStart` / `periodEnd` / `minimumPayoutVnd` đúng; vẫn có `CreatorPeriodEarningCredited` với `MissingPayoutAccount`.
2. `CloseNow_CarryOverBalanceWithoutAccount_GetsReminder_NotCredited`: Creator có số dư tồn, kỳ này thu nhập 0, chưa có tài khoản → nhận nhắc, không nhận `CreatorPeriodEarningCredited`.
3. `CloseNow_BelowMinimumWithoutAccount_StillReminded`.
4. `CloseNow_NoReminder_ForCreatorWithAccount_ZeroBalance_Suspended_Deleted`.
5. `CloseNow_Conflict_SendsNoReminder` (hoặc mở rộng `CloseNow_Conflict_SendsNothing`).
6. `UpdatePayoutAccount_PublishesCreatorPayoutsAndAdminTodoToAdmins`: có publisher giả → đúng hai sự kiện tới vai trò Administrator; publisher ném lỗi → vẫn lưu thành công.

**Integration (`CreatorPayoutApiTests`)**
- `GetDue_IncludesCreatorWithoutPayoutAccount_Flagged`: `GET /api/v1/admin/creator-payouts/due` trả dòng có `hasPayoutAccount=false` và `bankName=null`. Nếu file không có sẵn cách tạo số dư cho Creator chưa có tài khoản thì **dừng và báo**.

**Frontend (Vitest)**
- `adminCreatorPayouts.test.tsx`: dòng thiếu tài khoản có pill, nút "Đã chi" bị khoá, nút "Lịch sử" bật, ba cột hiện `—`; dòng tiêu đề tách đúng hai phần và đúng tổng.
- `adminTodo.test.ts`: `payoutsDue` chỉ đếm dòng `hasPayoutAccount=true`.
- `notifications.test.ts`: chữ chi tiết và chữ dự phòng của `creator_payout_account_required`; `staffNotificationAction` với role `ContentCreator` → `{ page: "stats", query: { tab: "payouts" } }`; `creator_earning_period_closed` có và không có `missingAccountCreators`.

## 9. Lệnh kiểm chứng

- Backend: `dotnet build`, `dotnet test tests/StoryPlatform.UnitTests --filter FullyQualifiedName~CreatorPayout`, `dotnet test tests/StoryPlatform.IntegrationTests --filter FullyQualifiedName~CreatorPayout`.
- Frontend (trong `AI_Storytelling_Frontend/src`): `npx vitest run tests/unit/staff tests/unit/guardian/notifications.test.ts`, `npx tsc --noEmit`, `npm run build`.

## 10. Tài liệu cần cập nhật

- `Database/ai_storytelling_platform.dbml` (enum).
- Nếu `docs/api/` có trang hướng dẫn test cho chi trả Creator: cập nhật response mẫu của `GET /admin/creator-payouts/due` (Claude làm sau khi code xong).

## 11. Ràng buộc

- Không migration, không đổi route.
- `ListDueAsync` vẫn là nguồn duy nhất của quy tắc "chờ chi"; không viết lại điều kiện lọc ở chỗ khác.
- Thông báo nhắc nằm trong transaction chốt kỳ; chỉ đẩy sau commit.
- Frontend: màu và cỡ chữ theo token; chữ hiển thị bằng tiếng Việt; không mock trong `app/`.
