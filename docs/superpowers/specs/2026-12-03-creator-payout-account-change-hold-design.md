# Tạm giữ chi trả sau khi Creator đổi thông tin nhận tiền — Thiết kế

Ngày: 2026-12-03 · Phạm vi: Backend (Luồng 5, 5h) · Spec frontend đi kèm: `AI_Storytelling_Frontend/src/docs/superpowers/specs/2026-12-03-creator-payout-account-change-hold-ui-design.md` · Làm sau spec `2026-12-03-creator-payout-account-check-design.md` (đã xong).

## 1. Lý do

Spec trước chặn được trường hợp Admin ghi nhận lần chi đúng lúc Creator đang đổi tài khoản. Nó **không** chặn trường hợp chiếm tài khoản: kẻ gian đăng nhập được vào tài khoản Creator, đổi số tài khoản nhận tiền sang số của họ, rồi chờ Admin chuyển khoản. Hiện Creator không nhận được thông báo nào khi tài khoản nhận tiền bị đổi, và Admin có thể chi ngay.

Các nền tảng khác xử lý bằng cách tạm giữ chi trả một thời gian sau khi đổi tài khoản ngân hàng, đồng thời báo cho chủ tài khoản: Kajabi giữ 7 ngày, StyleSeat giữ 48 giờ, Patreon khoảng 5 ngày (theo nguồn thứ cấp).

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Khi Creator **đổi** thông tin nhận tiền đã có, hệ thống tạm giữ chi trả trong N ngày (Admin đặt, mặc định 3) và báo cho Creator qua thông báo trong ứng dụng và email.
- Admin thấy Creator đang bị tạm giữ trong danh sách chi, kèm thời điểm hết giữ. Backend chặn Đã chi trong thời gian giữ.

**Không làm**
- Không tạm giữ khi Creator nhập thông tin nhận tiền **lần đầu**: chưa có tài khoản cũ hợp lệ để bảo vệ, và nếu giữ thì mọi Creator mới đều phải chờ.
- Không thêm nút "Bỏ giữ sớm" cho từng Creator. Admin muốn bỏ giữ thì đặt số ngày giữ về 0 trong Cài đặt gói (áp dụng cho tất cả).
- Không xác minh chủ tài khoản qua ngân hàng (cần API ngân hàng).
- Không tạm giữ việc cộng thu nhập kỳ vào số dư; chỉ giữ việc chi.

**Phản mục tiêu**
- Không chặn Creator sửa thông tin nhận tiền.
- Không ẩn Creator đang bị giữ khỏi danh sách chi: Admin phải thấy để biết vì sao chưa chi.

## 3. Phương án đã chọn

- `PlanSettings` thêm `PayoutAccountChangeHoldDays` (int, mặc định 3, từ 0 đến 30; 0 = không giữ). Admin sửa trong Cài đặt gói giống `MinimumPayoutVnd`.
- `CreatorPayoutAccount` thêm `LastChangedAt` (DateTime?, UTC): thời điểm gần nhất thông tin nhận tiền **thật sự đổi** so với giá trị cũ. Null khi chưa đổi lần nào kể từ lần nhập đầu.
- Thời điểm hết giữ **không lưu**, được tính khi đọc: `holdUntil = LastChangedAt + PayoutAccountChangeHoldDays ngày`. Đang giữ khi `LastChangedAt != null` và `now < holdUntil`.
- Báo cho Creator bằng cơ chế cảnh báo bảo mật có sẵn: `NotificationType.AccountSecurityChanged` và `IEmailSender.SendAccountSecurityChangedEmailAsync`, thêm giá trị `AccountSecurityChange.PayoutAccountChanged = 4`.

Phương án đã loại:
- *Lưu cột `HoldUntil`:* khi Admin đổi số ngày giữ, các lần giữ đang chạy không đổi theo, nên đặt về 0 không bỏ giữ được. Tính lúc đọc thì đơn giản hơn.
- *Số ngày cố định trong code:* lúc demo phải chờ thật nhiều ngày, không tắt được.
- *Thêm `NotificationType` mới:* không cần, vì `AccountSecurityChanged` đã có payload `change` và đã có nhãn hiển thị ở frontend.

## 4. Quy tắc nghiệp vụ

1. **Thế nào là "đổi"** (trong `UpdatePayoutAccountAsync`): tài khoản đã tồn tại, và sau khi chuẩn hoá như hiện tại (trim; số tài khoản bỏ khoảng trắng), ít nhất một trong `BankName`, `AccountNumber`, `AccountHolderName` khác giá trị đang lưu (so `StringComparison.Ordinal`).
   - Đổi → đặt `LastChangedAt = now`, rồi báo cho Creator (quy tắc 3).
   - Lưu lại đúng giá trị cũ → không đổi `LastChangedAt`, không báo. `UpdatedAt` vẫn cập nhật như hiện tại. Audit vẫn ghi như hiện tại.
   - Nhập lần đầu → `LastChangedAt = null`, không báo.
   - Đổi rồi đổi lại đúng như cũ: lần đổi lại vẫn khác giá trị đang lưu, nên vẫn tính là đổi và giữ tiếp. Chấp nhận để quy tắc đơn giản và an toàn.
2. **Đang giữ**: `IsOnHold(account, settings, now)` = `account.LastChangedAt != null && settings.PayoutAccountChangeHoldDays > 0 && now < account.LastChangedAt.Value.AddDays(settings.PayoutAccountChangeHoldDays)`. Viết thành một hàm private dùng chung, trả `DateTime? HoldUntil` (null khi không giữ).
3. **Báo cho Creator** sau khi `SaveChangesAsync` thành công:
   - Thông báo trong ứng dụng: `NotificationType.AccountSecurityChanged`, payload JSON `{ change = "PayoutAccountChanged", bankName, accountNumber = Mask(số mới), holdUntil }`. `holdUntil` là null khi số ngày giữ là 0.
   - Email: `SendAccountSecurityChangedEmailAsync(creator.Email, creator.FullName, AccountSecurityChange.PayoutAccountChanged)`. `ResendEmailSender` thêm mô tả: "thông tin nhận tiền (tài khoản ngân hàng) của tài khoản vừa được thay đổi".
   - Email gửi lỗi (`ResendEmailSender` ném `InvalidOperationException`) **không** được làm request lỗi, vì thông tin đã lưu. Bắt lỗi và ghi log cảnh báo. `CreatorPayoutService` thêm tham số constructor tuỳ chọn `ILogger<CreatorPayoutService>? logger = null` và `IEmailSender? emailSender = null`, cùng kiểu với `accessPolicy`, để test cũ không phải sửa constructor. Email sender null thì bỏ qua email.
4. **Danh sách chi (`GetDueAsync`)**: vẫn liệt kê Creator đủ điều kiện như hiện tại; mỗi dòng thêm `HoldUntil` (DateTime?, UTC). Thứ tự giữ nguyên.
5. **Đã chi (`MarkPaidAsync`)**: trong khoá, ngay sau bước đối chiếu tài khoản Admin đã thấy (spec trước) và trước khi kiểm số dư: đang giữ → `ConflictException($"Thông tin nhận tiền vừa được đổi; tạm giữ chi trả đến {giờ Việt Nam:HH:mm dd/MM/yyyy}.")`. Giờ hiển thị theo giờ Việt Nam (UTC+7), dùng helper trong `VietnamTime` nếu có, không thì cộng 7 giờ.
6. **Tổng quan (`GetOverviewAsync`, cho cả Creator và Admin)**: `CreatorPayoutAccountDto` thêm `HoldUntil` (DateTime?). `CreatorPayoutOverviewDto` thêm `AccountChangeHoldDays` (int) để frontend báo trước cho Creator khi sửa.
7. **Cài đặt gói**: `PlanSettingsService` kiểm `PayoutAccountChangeHoldDays` từ 0 đến 30. Ngoài khoảng thì `BadRequestException("Số ngày tạm giữ chi trả sau khi đổi thông tin nhận tiền phải từ 0 đến 30.")`. Thêm hằng `MaxPayoutAccountChangeHoldDays = 30` cạnh `MaxCreatorPeriodCloseDay`. Cập nhật một phần: null thì giữ giá trị cũ, như các trường khác.
8. Đổi số ngày giữ có hiệu lực ngay với mọi lần đổi tài khoản trước đó, vì hết giữ được tính lúc đọc. Đặt về 0 là bỏ mọi lần giữ.

## 5. File cần sửa

| File | Thay đổi |
|---|---|
| `src/Core/StoryPlatform.Domain/Entities/PlanSettings.cs` | Thêm `PayoutAccountChangeHoldDays = 3` kèm summary |
| `src/Core/StoryPlatform.Domain/Entities/CreatorPayoutAccount.cs` | Thêm `DateTime? LastChangedAt` kèm summary |
| `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/PlanSettingsConfiguration.cs` | Check constraint `"PayoutAccountChangeHoldDays" BETWEEN 0 AND 30`, giống các ràng buộc hiện có |
| `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/CreatorPayoutAccountConfiguration.cs` | Chỉ sửa nếu cần cấu hình cột mới |
| `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AddPayoutAccountChangeHold.cs` (+ Designer, snapshot) | Tạo bằng `dotnet ef migrations add AddPayoutAccountChangeHold`. Hai cột mới: `LastChangedAt` cho phép null; `PayoutAccountChangeHoldDays` không null, mặc định 3 |
| `src/Core/StoryPlatform.Application/Abstractions/Communication/AccountSecurityChange.cs` | Thêm `PayoutAccountChanged = 4` |
| `src/Core/StoryPlatform.Infrastructure/Communication/ResendEmailSender.cs` | Thêm mô tả cho `PayoutAccountChanged` |
| `src/Core/StoryPlatform.Application/Features/PlanBenefits/DTOs/PlanSettingsDtos.cs` | DTO đọc thêm `int PayoutAccountChangeHoldDays`; DTO cập nhật thêm `int? PayoutAccountChangeHoldDays` |
| `src/Core/StoryPlatform.Application/Features/PlanBenefits/Services/PlanSettingsService.cs` | Đọc, kiểm, gán trường mới (quy tắc 7) |
| `src/Core/StoryPlatform.Application/Features/CreatorPayouts/DTOs/CreatorPayoutDtos.cs` | `HoldUntil` cho `CreatorPayoutDueDto` và `CreatorPayoutAccountDto`; `AccountChangeHoldDays` cho `CreatorPayoutOverviewDto` |
| `src/Core/StoryPlatform.Application/Features/CreatorPayouts/Services/CreatorPayoutService.cs` | Quy tắc 1–6 |
| `src/Core/StoryPlatform.Api/Controllers/CreatorPayoutController.cs` | Chỉ sửa summary của `UpdateMyAccount`, `GetDue`, `MarkPaid` |
| `Database/Seed/72_plan_settings.sql` | Chỉ sửa nếu script liệt kê cột mà thiếu cột mới làm seed lỗi; không thì để nguyên (cột có mặc định) |
| `tests/StoryPlatform.UnitTests/Features/CreatorPayouts/CreatorPayoutServiceTests.cs` | Test mục 7 |
| `tests/StoryPlatform.UnitTests/Features/PlanBenefits/PlanSettingsServiceTests.cs` | Test kiểm khoảng 0–30 |
| `tests/StoryPlatform.IntegrationTests/Api/CreatorPayoutApiTests.cs` | Test luồng qua HTTP (mục 7) |

## 6. Trường hợp biên

- Creator có số dư dưới mức tối thiểu đổi tài khoản: không có trong danh sách chi; `HoldUntil` vẫn hiện trong tổng quan của Creator.
- Hết thời gian giữ đúng vào thời điểm `now`: hết giữ, vì so sánh là `now < holdUntil`.
- Admin đổi số ngày giữ từ 3 lên 7 trong lúc đang giữ: thời điểm hết giữ dời theo. Đổi về 0: hết giữ ngay.
- Creator đổi tài khoản trong lúc Admin đang mở hộp thoại Đã chi: bị chặn ở bước đối chiếu tài khoản (409 của spec trước) trước khi tới bước kiểm giữ.
- Creator bị vô hiệu hoá: kiểm vô hiệu hoá trước, như hiện tại.
- Email chưa cấu hình (`ApiKey` trống) hoặc gửi lỗi: lưu vẫn thành công, có thông báo trong ứng dụng, log ghi cảnh báo.
- Huỷ lần chi (`CancelPayoutAsync`) không bị ảnh hưởng bởi việc giữ.
- Chốt kỳ vẫn cộng thu nhập vào số dư trong lúc giữ.
- Dữ liệu cũ sau migration: `LastChangedAt = null` nên không ai bị giữ.

## 7. Test cần viết

Unit (`CreatorPayoutServiceTests`), viết trước và cho thấy fail. Dùng `now` có thể kiểm soát nếu service đã có; nếu không, đặt `LastChangedAt` trực tiếp trong store để mô phỏng thời gian.
1. `UpdatePayoutAccount_FirstEntry_DoesNotHoldOrNotify`: `LastChangedAt` null; không có thông báo `AccountSecurityChanged`; không gửi email.
2. `UpdatePayoutAccount_ChangedNumber_SetsLastChangedAt_NotifiesAndEmails`: payload có `change = "PayoutAccountChanged"`, số tài khoản đã che, `holdUntil`; email gọi với `PayoutAccountChanged`.
3. `UpdatePayoutAccount_SameValuesWithSpaces_IsNotAChange`: gửi lại cùng giá trị (số có khoảng trắng) → `LastChangedAt` giữ nguyên, không báo.
4. `UpdatePayoutAccount_EmailFails_StillSaves`: email sender ném lỗi → không ném ra ngoài, tài khoản đã lưu, đã có thông báo trong ứng dụng.
5. `GetDue_AccountOnHold_ListedWithHoldUntil`: Creator đổi tài khoản 1 ngày trước, giữ 3 ngày → có trong danh sách, `HoldUntil = LastChangedAt + 3 ngày`. Creator đổi 4 ngày trước → `HoldUntil` null.
6. `MarkPaid_DuringHold_IsConflict_AndRecordsNothing`: message đúng quy tắc 5, không có bút toán, không audit, không thông báo chi.
7. `MarkPaid_AfterHoldEnds_Records`, và `MarkPaid_HoldDaysZero_Records` (đổi tài khoản 1 phút trước, số ngày giữ 0).
8. `GetOverview_ReturnsHoldUntilAndHoldDays`.

`PlanSettingsServiceTests`:
9. `[Theory]` -1 và 31 → `BadRequestException` với đúng message; 0 và 30 lưu được; null giữ giá trị cũ.

Integration (`CreatorPayoutApiTests`):
10. Creator nhập tài khoản lần đầu → Admin mark-paid được (không giữ). Ở một creator khác: nhập rồi đổi tài khoản → `/due` có `holdUntil` khác null → mark-paid với đúng tài khoản mới trả 409 → Admin `PUT` cài đặt gói với `payoutAccountChangeHoldDays = 0` → mark-paid trả 200. Tìm endpoint cập nhật cài đặt gói trong controller hiện có, không thêm endpoint.

**Test cũ:** không đổi kỳ vọng. Test cũ có sửa tài khoản rồi chi ngay mà nay bị giữ thì dừng và báo, không tự sửa.

**Quyết định (2026-12-03, sau khi Codex dừng):** test integration `Creator_ChangesPayoutAccountAfterAdminReadDue_StaleRequestConflictsThenCurrentRequestSucceeds` (viết ở task trước, chưa commit) kỳ vọng 200 khi Admin chi bằng tài khoản mới ngay sau khi Creator đổi. Quy tắc giữ làm kỳ vọng đó sai có chủ đích. Được sửa test này như sau:
- Giữ bước tài khoản cũ → 409 (đối chiếu tài khoản).
- Bước gửi tài khoản mới đổi kỳ vọng thành 409, và message chứa "tạm giữ chi trả đến" (giữ 3 ngày mặc định). Đổi tên test cho đúng nội dung, ví dụ `..._StaleRequestConflicts_CurrentRequestHeld`.
- Không kiểm 200 trong test này; trường hợp thành công sau khi đặt số ngày giữ về 0 do test 10 kiểm.
- Test 10 đổi cài đặt gói (biến toàn cục của `ApiFactory` dùng chung trong lớp test), nên phải trả `payoutAccountChangeHoldDays` về 3 trong `finally` để thứ tự chạy test không ảnh hưởng kết quả.

Lệnh chạy:
```
dotnet build StoryPlatform.slnx
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorPayout|FullyQualifiedName~PlanSettings|FullyQualifiedName~Authorization"
dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~CreatorPayout|FullyQualifiedName~PlanSettings"
dotnet test tests/StoryPlatform.UnitTests
```

## 8. Ràng buộc và tài liệu

- Migration chỉ thêm cột, không xoá hay đổi dữ liệu. Không chạy migration lên DB thật; chỉ tạo file.
- Thứ tự triển khai: backend có thể lên trước, vì các trường mới trong response là trường thêm. Frontend cũ không hiện thời gian giữ, và khi bấm Đã chi trong thời gian giữ sẽ nhận 409 có message rõ ràng.
- AWS: cột mới có mặc định nên không cần đổi biến môi trường hay CDK.
- Tài liệu: cập nhật summary controller. Chưa có trang hướng dẫn test API cho 5h trong `docs/api/`.
- Không ghi dữ liệu thật (số tài khoản, email) vào test hay log; log chỉ ghi mã Creator.
