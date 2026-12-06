# Việt hoá gói Add-on thành "Gói bổ sung"

Ngày: 2026-12-06 · Phạm vi: Backend + Frontend (web). Mobile không có chuỗi Add-on.

## Lý do

Giao diện đã gọi loại gói `AddOn` là "Gói bổ sung" (nhãn loại gói ở admin, thống kê, bảng lượt). Nhưng tên gói trong DB vẫn là "Add-on" và còn 5 chuỗi hiển thị viết "Add-on". Người dùng thấy lẫn hai cách gọi.

## Mục tiêu / không làm

- Mục tiêu: mọi chuỗi người dùng nhìn thấy gọi gói này là **"Gói bổ sung"**.
- Không làm: không đổi enum `PlanType.AddOn`, `CreditSource.AddOn`, tên trường API (`addOnCredits`), DTO, route; không đổi comment, tài liệu cũ, demo SQL; không sửa `wt-community-library`.

## Thay đổi

### Backend (`AI_Storytelling_Backend`)

| File | Cũ | Mới |
|---|---|---|
| `src/Core/StoryPlatform.Application/Features/Payments/Services/PaymentService.cs` (`AddOnLockedReason`) | `Hãy đăng ký Gói Đọc hoặc Gói Sáng tạo trước khi mua Add-on.` | `Hãy đăng ký Gói Đọc hoặc Gói Sáng tạo trước khi mua Gói bổ sung.` |
| cùng file, nhánh `PlanType.AddOn` báo giao dịch Pending | `Bạn đang có một giao dịch Add-on chờ thanh toán. ...` | `Bạn đang có một giao dịch Gói bổ sung chờ thanh toán. ...` (phần sau giữ nguyên) |
| `src/Core/StoryPlatform.Application/Features/TokenQuota/Services/TokenQuotaService.cs` | `... hoặc mua Add-on để tạo thêm.` | `... hoặc mua Gói bổ sung để tạo thêm.` |
| `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/SubscriptionPlanConfiguration.cs` (HasData Id = 4) | `Name = "Add-on"` | `Name = "Gói bổ sung"` |
| `Database/Seed/37_subscription_plans.sql` dòng gói 4 | `'Add-on'` | `'Gói bổ sung'` (comment dòng 1 có thể giữ) |
| Migration mới `RenameAddOnPlanToVietnamese` | — | xem dưới |

**Migration:** tạo bằng `dotnet ef migrations add RenameAddOnPlanToVietnamese` (để Designer + ModelSnapshot cập nhật HasData). Sau đó thay `UpdateData` EF sinh ra bằng SQL có điều kiện, để không đè tên admin đã tự đổi:

- `Up`: `UPDATE subscription_plans SET "Name" = 'Gói bổ sung' WHERE "Id" = 4 AND "Name" = 'Add-on';`
- `Down`: `UPDATE subscription_plans SET "Name" = 'Add-on' WHERE "Id" = 4 AND "Name" = 'Gói bổ sung';`

Dùng đúng tên bảng/cột như các migration hiện có (kiểm trong `ApplicationDbContextModelSnapshot.cs`). Migration chỉ được chứa thay đổi này; nếu EF sinh thêm thay đổi khác thì dừng và báo.

### Frontend (`AI_Storytelling_Frontend`)

| File | Cũ | Mới |
|---|---|---|
| `src/app/features/staff/AdminSystem.tsx` (KPI) | `Gói tháng · Add-on` | `Gói tháng · Gói bổ sung` |
| `src/app/features/studio/BriefForm.tsx` (thông báo hết lượt) | `... hoặc mua Add-on để tạo thêm.` | `... hoặc mua Gói bổ sung để tạo thêm.` |

## Trường hợp biên

- Admin đã đổi tên gói 4 sang tên khác: migration không đụng.
- Lịch sử giao dịch hiện `PlanName` lấy từ gói → sau migration hiện "Gói bổ sung".
- Fixture test tự đặt `Name = "Add-on"` (RevenueStats, PaymentReconciliation...) là dữ liệu test độc lập, không cần sửa.

## Test

- `PaymentServiceTests`: hằng `AddOnLockedReason` (dòng ~28) đổi theo chuỗi mới; thêm/giữ assert message Pending của AddOn nếu đã có.
- `TokenQuotaServiceTests` dòng ~101: `Assert.Contains("Add-on", ...)` → `Assert.Contains("Gói bổ sung", ...)`.
- Đây là thay đổi kỳ vọng do spec yêu cầu, được phép.
- Frontend: nếu có test chụp chuỗi `Add-on` trong AdminSystem/BriefForm thì cập nhật; không có thì không thêm.

## Lệnh kiểm

- Backend: `dotnet build` và `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~PaymentServiceTests|FullyQualifiedName~TokenQuotaServiceTests"`.
- Frontend: `npm run build` và `npm test`.
