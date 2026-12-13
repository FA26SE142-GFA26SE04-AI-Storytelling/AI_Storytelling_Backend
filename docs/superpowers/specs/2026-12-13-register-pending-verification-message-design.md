# Thông báo sau khi đăng ký: chờ xác thực email

Ngày: 2026-12-13 · Phạm vi: Backend + Frontend (chỉ đổi chữ)

## Lý do

`POST /api/v1/auth/register` tạo tài khoản ở trạng thái `Registered`, gửi OTP qua email; tài khoản chưa đăng nhập được cho tới khi `verify-email` thành công. Nhưng cả backend lẫn frontend đều báo "Đăng ký thành công…", người dùng hiểu là đã xong dù chưa xác thực.

## Mục tiêu

- Câu thông báo sau khi gọi register nói rõ: tài khoản đã được tạo, **cần nhập mã xác thực để hoàn tất đăng ký**.
- Không dùng cụm "Đăng ký thành công" trước khi xác thực.

## Không làm

- Không đổi logic đăng ký, trạng thái tài khoản, OTP, mã HTTP, cấu trúc response.
- Không đổi thông báo của luồng đăng ký Creator (đã đúng: "Đã nộp đơn. Nhập mã xác thực…").
- Không đổi thông báo sau `verify-email`.

## Thay đổi

| File | Cũ | Mới |
|---|---|---|
| `AI_Storytelling_Backend/src/Core/StoryPlatform.Api/Controllers/AuthController.cs` (action `Register`) | `Đăng ký thành công. Vui lòng kiểm tra email để lấy mã xác thực trước khi đăng nhập.` | `Đã tạo tài khoản. Vui lòng nhập mã xác thực đã gửi tới email để hoàn tất đăng ký.` |
| `AI_Storytelling_Frontend/src/app/components/shell/LoginScreen.tsx` (nhánh `mode === "register"`) | `` `Đăng ký thành công. Nhập mã xác thực đã gửi tới ${email}.` `` | `` `Đã tạo tài khoản. Nhập mã xác thực đã gửi tới ${email} để hoàn tất đăng ký.` `` |

Frontend tự hiển thị câu của mình (không dùng `r.message` khi thành công), nên phải sửa cả hai.

## Test

- Backend: nếu có test kiểm message của `Register`, cập nhật theo câu mới (hiện không tìm thấy test nào chứa câu cũ). Không cần test mới cho thay đổi chữ.
- Frontend: không có test chứa câu cũ. Chạy `npm run build` (hoặc typecheck) và `npm test` để chắc không hỏng.

## Tài liệu

Không có tài liệu nào chứa câu cũ (đã grep toàn workspace, trừ worktree `wt-community-library` — không sửa).
