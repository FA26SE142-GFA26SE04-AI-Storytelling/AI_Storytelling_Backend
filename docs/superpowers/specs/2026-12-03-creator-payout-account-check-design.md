# Đã chi: kiểm tra tài khoản nhận tiền Admin đã thấy — Thiết kế

Ngày: 2026-12-03 · Phạm vi: Backend (Luồng 5, 5h) · Spec frontend đi kèm: `AI_Storytelling_Frontend/src/docs/superpowers/specs/2026-12-03-creator-payout-history-and-account-check-ui-design.md`

## 1. Lý do

Hệ thống không chuyển tiền. Admin xem tài khoản nhận tiền của Creator trong hộp thoại "Đã chi", tự chuyển khoản bằng ứng dụng ngân hàng, rồi bấm "Xác nhận Đã chi". Khi ghi nhận, `CreatorPayoutService.MarkPaidAsync` đọc tài khoản **hiện tại** trong DB (dòng 240) và lưu nó vào bút toán Payout.

Nếu Creator sửa thông tin nhận tiền (`PUT /api/v1/creator-payouts/me/account`) trong lúc Admin đang chuyển khoản, lần chi sẽ lưu tài khoản mới, còn tiền đã vào tài khoản cũ. Lịch sử chi, audit log và thông báo cho Creator đều ghi sai tài khoản, và không có lỗi nào báo cho Admin. Request hiện tại không chứa gì để backend phát hiện chuyện này.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Request Đã chi mang theo tài khoản nhận tiền mà Admin đã thấy. Backend so với tài khoản hiện tại, khác thì từ chối (409) và không ghi gì.
- Khi ghi nhận thành công, tài khoản lưu trong lần chi chính là tài khoản Admin đã thấy.

**Không làm**
- Không đổi cách tính số dư, mức chi tối thiểu, khoá theo Creator, chốt kỳ, huỷ lần chi.
- Không lưu lịch sử các lần Creator sửa tài khoản (audit log `CreatorPayoutAccountUpdated` đã có).
- Không xử lý trường hợp Admin *đã* chuyển vào tài khoản cũ rồi mới bị 409: Admin liên hệ Creator ngoài hệ thống. Ghi ở mục 8.

**Phản mục tiêu**
- Không cho request tự quyết định tài khoản được lưu khi khác DB (không "ghi theo tài khoản Admin gửi lên").
- Không khoá việc Creator sửa tài khoản khi có số dư.

## 3. Phương án đã chọn

Thêm ba trường bắt buộc vào `MarkCreatorPayoutPaidRequestDto`:

| Trường | Kiểu | Ý nghĩa |
|---|---|---|
| `ExpectedBankName` | string | Tên ngân hàng Admin đã thấy |
| `ExpectedAccountNumber` | string | Số tài khoản Admin đã thấy |
| `ExpectedAccountHolderName` | string | Tên chủ tài khoản Admin đã thấy |

Frontend lấy ba giá trị này từ dòng `CreatorPayoutDueDto` đang hiện trong hộp thoại.

Phương án đã loại:
- *So `UpdatedAt` của tài khoản:* một trường gọn hơn nhưng phải giữ đúng độ chính xác thời gian khi đi qua JSON và Postgres, dễ báo lệch sai. `CreatorPayoutDueDto` cũng chưa có trường này.
- *Chỉ so số tài khoản:* bỏ sót trường hợp Creator đổi ngân hàng mà giữ nguyên số, hoặc sửa tên chủ tài khoản.

## 4. Quy tắc nghiệp vụ

1. **Kiểm đầu vào** (trước khi lấy khoá, cùng chỗ kiểm mã giao dịch và ngày chuyển). Thiếu hoặc rỗng (sau khi trim) bất kỳ trường nào trong ba trường → `BadRequestException("Cần gửi thông tin nhận tiền đã dùng để chuyển khoản.")`.
2. **Chuẩn hoá** giống `UpdatePayoutAccountAsync`: `ExpectedBankName` và `ExpectedAccountHolderName` trim; `ExpectedAccountNumber` bỏ mọi ký tự khoảng trắng. So sánh `StringComparison.Ordinal`, vì giá trị trong DB đã được chuẩn hoá đúng như vậy lúc lưu.
3. **Thứ tự kiểm trong khoá** (sau khi đọc lại creator và kiểm creator Active):
   1. Chưa có tài khoản → 409 như hiện tại ("Nhà sáng tạo chưa nhập thông tin nhận tiền.").
   2. **Mới:** một trong ba trường khác tài khoản hiện tại → `ConflictException("Thông tin nhận tiền của nhà sáng tạo vừa thay đổi. Tải lại danh sách chi và kiểm tra tài khoản trước khi ghi nhận.")`.
   3. Số dư ≤ 0, dưới mức tối thiểu, số tiền khác số dư → giữ nguyên như hiện tại.

   Kiểm tài khoản trước số dư để Admin biết ngay tiền có thể đã đi sai chỗ.
4. Khi bị từ chối: transaction rollback như mọi lỗi khác. Không có bút toán, không audit, không thông báo.
5. Khi thành công: hành vi giữ nguyên. Bút toán Payout lưu `BankName`, `AccountNumber`, `AccountHolderName` của tài khoản (lúc này bằng giá trị Admin gửi). Audit vẫn che số tài khoản bằng `Mask`.
6. Data annotation trên DTO: thêm `[Required]` và `[StringLength(100)]` cho tên ngân hàng và tên chủ tài khoản. Số tài khoản dùng `[Required]` và `[StringLength(30)]` (còn chỗ cho khoảng trắng). Message tiếng Việt cùng kiểu các trường hiện có. Service vẫn tự kiểm theo quy tắc 1, vì unit test gọi service trực tiếp.

## 5. File cần sửa

| File | Thay đổi |
|---|---|
| `src/Core/StoryPlatform.Application/Features/CreatorPayouts/DTOs/CreatorPayoutDtos.cs` | Thêm ba trường vào `MarkCreatorPayoutPaidRequestDto` kèm summary và annotation |
| `src/Core/StoryPlatform.Application/Features/CreatorPayouts/Services/CreatorPayoutService.cs` | `MarkPaidAsync`: kiểm đầu vào, chuẩn hoá, so với tài khoản trong khoá (quy tắc 1–3) |
| `src/Core/StoryPlatform.Api/Controllers/CreatorPayoutController.cs` | Chỉ sửa summary của `MarkPaid`: nêu việc kiểm tài khoản |
| `tests/StoryPlatform.UnitTests/Features/CreatorPayouts/CreatorPayoutServiceTests.cs` | Helper `Paid(...)` gửi kèm tài khoản đã seed trong test; thêm test mục 7 |
| `tests/StoryPlatform.IntegrationTests/Api/CreatorPayoutApiTests.cs` | Body mark-paid gửi kèm ba trường; thêm bước 409 khi Creator đổi tài khoản |

Không có migration: không đổi schema. Không đổi response DTO.

## 6. Trường hợp biên

- Admin gửi số tài khoản có khoảng trắng (`"0011 0000 12345"`), DB lưu `"0011000012345"` → khớp sau chuẩn hoá, ghi nhận bình thường.
- Khác chữ hoa/thường ở tên chủ tài khoản → coi là khác, trả 409. Creator đã lưu đúng cách viết đó, và frontend gửi lại nguyên giá trị nhận từ API.
- Creator sửa tài khoản rồi sửa lại đúng như cũ → khớp, ghi nhận bình thường.
- Creator sửa tài khoản **sau** khi lần chi đã ghi → không ảnh hưởng: lần chi đã lưu tài khoản cũ.
- Hai Admin bấm cùng lúc: khoá theo Creator giữ nguyên. Lần sau nhận 409 số dư như hiện tại.
- Request thiếu trường: qua API → 400 từ model validation; gọi service trực tiếp → `BadRequestException` theo quy tắc 1.
- Creator bị vô hiệu hoá: vẫn 409 "đang bị vô hiệu hoá" như cũ, kiểm trước tài khoản.

## 7. Test cần viết

Unit (`CreatorPayoutServiceTests`), viết trước và cho thấy fail:
1. `MarkPaid_AccountChangedAfterAdminSawIt_IsConflict_AndRecordsNothing`: seed số dư và tài khoản A; request mang tài khoản B (khác số tài khoản) → `ConflictException` với đúng message ở quy tắc 3.2; số dư không đổi; không có bút toán Payout, audit hay thông báo mới.
2. Như test 1 nhưng chỉ khác `ExpectedBankName`; và một case chỉ khác `ExpectedAccountHolderName` (có thể gộp thành `[Theory]`).
3. `MarkPaid_ExpectedAccountNumberWithSpaces_MatchesAndRecords`: gửi số có khoảng trắng → ghi nhận thành công, bút toán lưu số không có khoảng trắng.
4. `MarkPaid_WithoutExpectedAccount_IsBadRequest`: `[Theory]` thiếu hoặc rỗng từng trường → `BadRequestException`.
5. Test có sẵn `MarkPaid_RecordsPayoutZeroesBalanceNotifiesAndAudits` vẫn pass khi helper `Paid` gửi đúng tài khoản đã seed.

Integration (`CreatorPayoutApiTests`):
6. Sau khi Admin lấy danh sách chi, Creator `PUT` tài khoản mới; Admin mark-paid với tài khoản cũ → 409. Mark-paid lại với tài khoản mới → 200.

**Được phép sửa test cũ:** chỉ thêm ba trường vào request (helper `Paid` và các body `new { ... }` của mark-paid). Không đổi kỳ vọng nào của test cũ. Request 403 của moderator không cần ba trường vì bị chặn ở tầng quyền; giữ nguyên.

Lệnh chạy:
```
dotnet build
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorPayout"
dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~CreatorPayout"
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Authorization"
```

## 8. Ràng buộc và tài liệu

- **Thứ tự triển khai:** frontend gửi ba trường phải lên trước hoặc cùng lúc với backend. Backend cũ bỏ qua trường thừa nên frontend mới chạy được với backend cũ; ngược lại thì backend mới sẽ trả 400 cho frontend cũ.
- **Ngoài phạm vi:** khi Admin đã chuyển vào tài khoản cũ rồi mới nhận 409, hệ thống không có cách ghi lần chi vào tài khoản cũ. Admin liên hệ Creator ngoài hệ thống; nếu cần, làm một tính năng riêng sau.
- Tài liệu: cập nhật summary controller (mục 5). Hiện chưa có trang hướng dẫn test API cho 5h trong `docs/api/`, nên không cần sửa.
- Không gửi dữ liệu thật vào test; dùng tài khoản giả như test hiện có.
