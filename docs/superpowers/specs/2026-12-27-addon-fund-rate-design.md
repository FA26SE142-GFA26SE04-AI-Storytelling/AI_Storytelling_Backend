# Thiết kế: tỷ lệ quỹ riêng cho gói bổ sung

- **Ngày:** 2026-12-27
- **Trạng thái:** Đã duyệt và code ngày 2026-12-27. Chưa deploy.
- **Phạm vi:** Backend (cấu hình, tạo giao dịch, migration, seed) và Frontend (trang Cấu hình hệ thống → Thu nhập tác giả, câu giải thích ở thống kê nhà sáng tạo).
- **Không đụng:** Mobile, AI API, cách chốt kỳ, cách chia quỹ cho tác giả.

## 1. Lý do

Gói bổ sung có lượt đọc đang góp quỹ tác giả bằng tỷ lệ của gói tháng: theo ô Quỹ trên Gói Đọc, hoặc theo ô Quỹ trên Gói Sáng tạo nếu gói có thêm lượt AI. Vì vậy:

- Admin không thấy phần trăm của gói bổ sung, phải đọc ghi chú mới biết.
- Không đổi được tỷ lệ của gói bổ sung mà giữ nguyên Gói Đọc.

Hiện chỉ có một gói bổ sung góp quỹ là Thêm lượt đọc (19.000 đ). Thay đổi này giúp màn hình dễ hiểu và dễ giải thích; nó không làm số tiền thay đổi cho đến khi Admin sửa ô mới.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**

- Trang Thu nhập tác giả có ô thứ ba: **Quỹ trên Gói bổ sung có lượt đọc (%)**, từ 0 đến 100.
- Ô này độc lập với hai ô gói tháng.

**Không làm**

- Không có tỷ lệ riêng cho từng gói bổ sung.
- Không cho gói bổ sung không có lượt đọc (Thêm truyện AI, Thêm hồ sơ bé) góp quỹ.
- Không cho gói của nhà sáng tạo góp quỹ.
- Không đổi thời điểm góp: phần góp vẫn tính trọn vào ngày thanh toán.

**Phản mục tiêu** (sai dù chạy được)

- Quỹ hiện tại hoặc giao dịch cũ đổi số ngay sau khi deploy.
- Đổi ô Gói Đọc hoặc Gói Sáng tạo mà gói bổ sung vẫn đổi theo.
- Admin hiểu nhầm là mọi gói bổ sung đều góp quỹ.

## 3. Quy tắc nghiệp vụ

| Gói phụ huynh mua | Tỷ lệ hiện nay | Tỷ lệ sau thay đổi |
|---|---|---|
| Gói Đọc, Gói Đọc Gia đình | Ô Gói Đọc | Không đổi |
| Gói Sáng tạo | Ô Gói Sáng tạo | Không đổi |
| Gói bổ sung có lượt đọc, không có lượt AI | Ô Gói Đọc | **Ô Gói bổ sung** |
| Gói bổ sung có lượt đọc và lượt AI (hiện chưa bán) | Ô Gói Sáng tạo | **Ô Gói bổ sung** |
| Gói bổ sung không có lượt đọc | Không góp | Không đổi |

1. **Chốt lúc tạo đơn.** Tỷ lệ được lưu vào `payment_transactions.AddOnFundPercent` như hiện nay. Đổi cấu hình chỉ áp dụng cho đơn tạo sau khi lưu; đơn đang chờ thanh toán giữ tỷ lệ cũ.
2. **0% là hợp lệ:** gói bổ sung không góp quỹ.
3. **Giá trị ban đầu** bằng ô Gói Đọc tại lúc chạy migration (prod là 30%). Nhờ vậy số tiền không đổi khi deploy.
4. **Công thức giữ nguyên:** số tiền thực trả sau giảm giá × tỷ lệ ÷ 100.

Ví dụ khi Admin đổi ô mới từ 30% xuống 20%, ô Gói Đọc vẫn là 30%:

| Đơn tạo sau khi lưu | Thực trả | Vào quỹ |
|---|---:|---:|
| Thêm lượt đọc, mua 1 | 19.000 đ | 3.800 đ (trước là 5.700 đ) |
| Thêm lượt đọc, mua 3 (giảm 5%) | 54.000 đ | 10.800 đ (trước là 16.200 đ) |
| Gói Đọc | 49.000 đ | 14.700 đ (không đổi) |

**Khác hành vi cũ, cần duyệt:** gói bổ sung vừa có lượt đọc vừa có lượt AI chuyển từ tỷ lệ Gói Sáng tạo sang ô mới. Hiện không có gói nào như vậy đang bán. Nếu Admin tạo gói đó với giá bù chi phí AI, tỷ lệ 30% có thể làm gói lỗ. Chọn một ô chung vì quy tắc nói được trong một câu: "gói bổ sung có lượt đọc thì dùng ô Gói bổ sung".

## 4. Giao diện

```
┌ Quỹ tác giả ──────────────────────────────────────────────┐
│ Quỹ trên        Quỹ trên          Quỹ trên Gói bổ sung    │
│ Gói Đọc         Gói Sáng tạo      có lượt đọc             │
│ [30] %          [15] %            [30] %                  │
│                                                           │
│ Mức chi         Ngày chốt kỳ      Số ngày tạm giữ         │
│ [0] đ           [2]               [0]                     │
│                                                           │
│ Gói bổ sung không có lượt đọc thì không góp quỹ. …        │
└───────────────────────────────────────────────────────────┘
```

Số ô trên mỗi hàng theo lưới `.ps-grid` đang có, không thêm CSS. Ô mới đứng ngay sau ô Gói Sáng tạo.

- **Nhãn ô:** `Quỹ trên Gói bổ sung có lượt đọc (%) * (0–100)`
- **Ghi chú, thay câu cũ:**

> Gói bổ sung không có lượt đọc (ví dụ gói chỉ thêm truyện AI hoặc hồ sơ bé) thì không góp quỹ. Đổi tỷ lệ chỉ áp dụng cho giao dịch tạo sau khi lưu; gói đã mua giữ tỷ lệ cũ.

- **Câu giải thích ở thống kê nhà sáng tạo** (`CreatorIncomeTab`), thay câu bắt đầu bằng "Quỹ nhà sáng tạo trích từ…":

> Quỹ nhà sáng tạo trích từ tiền Gói Đọc (hiện nay x%), Gói Sáng tạo (hiện nay y%) và Gói bổ sung có lượt đọc (hiện nay z%) theo tỷ lệ lúc mua. Phần của gói tháng chia đều theo những ngày gói còn hạn trong kỳ; phần của gói bổ sung tính trọn vào ngày thanh toán.

## 5. API và database

**Database:** thêm cột `plan_settings.AddOnFundPercent` (`integer`, bắt buộc) và ràng buộc `CK_plan_settings_add_on_fund_percent` (0–100). Cột cùng tên trên `payment_transactions` đã có, không đổi.

Migration `AddAddOnFundPercentToPlanSettings`:

- **Up:** thêm cột với mặc định 30, chép `ReadingFundPercent` sang cột mới, rồi thêm ràng buộc. Câu chép phải đứng sau mọi lệnh `UpdateData` mà EF tự sinh, nếu không giá trị sẽ bị ghi đè về 30.
- **Down:** xóa ràng buộc và cột. Giao dịch giữ nguyên.

**API** (chỉ thêm trường, không đổi trường cũ):

| Endpoint | Thay đổi |
|---|---|
| `GET /api/v1/Payment/admin/settings` | Trả thêm `addOnFundPercent` |
| `PUT /api/v1/Payment/admin/settings` | Nhận thêm `addOnFundPercent`, không bắt buộc. Bỏ trống thì giữ giá trị hiện tại |
| API thu nhập của nhà sáng tạo (`CreatorRevenueStatisticsDto`) | Trả thêm `addOnFundRate` dạng số thập phân, ví dụ `0.3` |

Giá trị ngoài 0–100 trả 400 với câu đang có: "Tỷ lệ quỹ nhà sáng tạo phải từ 0 đến 100%." Nhật ký `PlanSettingsUpdated` tự ghi giá trị trước và sau vì dùng cùng DTO.

## 6. File cần sửa

**Backend** (`AI_Storytelling_Backend`)

| File | Thay đổi |
|---|---|
| `Domain/Entities/PlanSettings.cs` | Thêm `AddOnFundPercent = 30` |
| `Infrastructure/Persistence/Configurations/PlanSettingsConfiguration.cs` | Thêm ràng buộc 0–100 |
| `Infrastructure/Migrations/` | **Tạo mới** migration ở mục 5; cập nhật snapshot |
| `Application/Features/PlanBenefits/DTOs/PlanSettingsDtos.cs` | Thêm trường vào DTO đọc (`int`) và DTO sửa (`int?`) |
| `Application/Features/PlanBenefits/Services/PlanSettingsService.cs` | Lưu, kiểm tra 0–100, trả ra |
| `Application/Features/Payments/Services/PaymentService.cs` | `AddOnFundPercent` lấy từ ô mới, bỏ nhánh theo `AiCredits` |
| `Application/Features/CreatorStatistics/` (DTO, `CreatorStatisticsService.cs`) | Thêm `AddOnFundRate` |
| `Database/Seed/68_plan_settings.sql`, `Database/ai_storytelling_platform.dbml` | Thêm cột, seed 30 |

`CreatorFundCalculator` không đổi, vì đã đọc tỷ lệ chốt trên giao dịch.

**Frontend** (`AI_Storytelling_Frontend/src`)

| File | Thay đổi |
|---|---|
| `app/types/planSettings.ts` | Thêm `addOnFundPercent?: number` |
| `app/features/staff/plan-settings/planSettingsDraft.ts` | Thêm vào nháp, `SETTINGS_KEYS`, khoảng 0–100, nội dung gửi |
| `app/features/staff/plan-settings/planSettingGroups.tsx` | Thêm nhãn để tìm kiếm cấu hình thấy ô mới |
| `app/features/staff/plan-settings/PlanCreatorFundSection.tsx` | Thêm ô và đổi ghi chú |
| `app/features/staff/CreatorIncomeTab.tsx`, `app/types/backendContracts.ts` | Đổi câu giải thích, thêm `addOnFundRate?` |

## 7. Trường hợp biên

| Tình huống | Kết quả mong đợi |
|---|---|
| Đơn tạo trước khi đổi, trả tiền sau khi đổi | Góp theo tỷ lệ cũ |
| Đổi ô Gói Đọc, không đổi ô mới | Đơn Thêm lượt đọc mới không đổi tỷ lệ |
| Ô mới bằng 0 | Đơn mới lưu 0, không góp quỹ |
| Giao dịch gói bổ sung cũ có `AddOnFundPercent` là `null` | Không góp quỹ, như hiện nay |
| Kỳ đã chốt | Không đổi |
| Frontend cũ lưu cấu hình, không gửi trường mới | Backend giữ giá trị ô mới |
| Frontend mới gặp Backend cũ (không trả trường mới) | Không hiện ô, không gửi trường này, các ô khác vẫn lưu được (cùng cách với các trường mới khác trong `planSettingsDraft.ts`) |
| `addOnFundRate` không có trong phản hồi | Câu giải thích bỏ phần "(hiện nay z%)" |

## 8. Test

Viết trước, thấy fail, rồi sửa code.

**Backend**

1. `PaymentServiceTests`: cấu hình 30 / 15 / 20. Gói bổ sung có lượt đọc lưu 20; có cả lượt đọc và lượt AI lưu 20; không có lượt đọc lưu `null`. Gói Đọc vẫn lưu 30, Gói Sáng tạo vẫn lưu 15.
2. `PaymentServiceTests`: tạo đơn, đổi cấu hình, đơn cũ giữ tỷ lệ.
3. `PlanSettingsServiceTests`: lưu và đọc lại; bỏ trống giữ giá trị cũ; -1 và 101 trả 400; 0 và 100 được nhận.
4. `CreatorStatisticsServiceTests`: trả đúng `AddOnFundRate`.
5. `SubscriptionPostgresTests`: đặt Gói Đọc 25 rồi chạy migration, ô mới bằng 25 và giao dịch không đổi; Down chỉ xóa cột cấu hình.
6. `StartupSeedPostgresTests`: seed cho kết quả 30 / 15 / 30.

**Frontend**

1. Nhóm Thu nhập tác giả hiện ô mới, đúng giá trị và ghi chú mới.
2. Sửa ô rồi lưu: gửi `addOnFundPercent`; 101 và để trống không lưu được.
3. Backend không trả trường mới: không hiện ô, không gửi lên, vẫn lưu được ô khác.
4. `CreatorIncomeTab` hiện đủ ba tỷ lệ; thiếu `addOnFundRate` vẫn hiển thị được.

**Test cũ phải đổi kỳ vọng vì quy tắc đổi:** `CreateTransaction_AddOnFundPercent_FollowsSettingsOnlyWhenSellingReads`, test ghi chú trong `systemSettingsPage.test.tsx`, test đếm số ô cấu hình (`planSettingGroups.test.tsx`), và test nào kiểm nguyên văn câu giải thích hoặc toàn bộ nội dung gửi. Các test còn lại phải pass mà không sửa kỳ vọng.

**Kiểm bằng mắt:** trang Thu nhập tác giả ở màn rộng, 375px, giao diện sáng và tối.

## 9. Triển khai

1. Merge và deploy Backend trước. Migration tự đặt ô mới bằng ô Gói Đọc.
2. Kiểm tra API cấu hình trả `addOnFundPercent` là 30.
3. Merge và deploy Frontend.
4. Admin đổi ô mới khi đã chốt con số. Nếu giảm, báo trước cho tác giả.

Trong lúc chuyển bản, đơn do Backend cũ tạo vẫn dùng tỷ lệ Gói Đọc, đúng bằng ô mới, nên không cần sửa dữ liệu.

**Hoàn tác:** đặt ô mới bằng ô Gói Đọc.

## 10. Tài liệu cần cập nhật khi code

- `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`: bảng cấu hình ở mục 10.2 và phần quỹ của gói bổ sung.
- `docs/report5/package_design.md` (ngoài git): mục 6.2.
- Ghi vào spec Frontend `2026-12-27-addon-fund-note-design.md` rằng câu ghi chú đã được thay bởi spec này.
