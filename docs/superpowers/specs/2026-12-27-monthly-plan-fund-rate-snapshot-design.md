# Chốt tỷ lệ quỹ tác giả lúc mua gói tháng

Ngày: 2026-12-27 · Trạng thái: **đã duyệt và đã code ngày 2026-12-27 (Claude code, vì Codex hết hạn mức); chưa deploy** · Repo: Backend và Frontend. Mobile không dùng các tỷ lệ này.

## 1. Lý do

- Gói tháng của phụ huynh (Gói Đọc, Gói Đọc Gia đình, Gói Sáng tạo) không lưu tỷ lệ quỹ trên giao dịch. `CreatorFundCalculator.Share` đọc tỷ lệ đang cấu hình trong `PlanSettings` mỗi lần tính.
- Vì vậy khi Admin đổi tỷ lệ, mọi ngày chưa chốt bị tính lại, kể cả của gói đã bán. Tác giả thấy thu nhập ước tính đổi ngược về trước.
- Gói bổ sung có lượt đọc đã chốt tỷ lệ lúc tạo giao dịch (`AddOnFundPercent`). Hai loại gói đang theo hai quy tắc khác nhau.
- Quỹ Gói Sáng tạo sắp giảm từ 20% xuống 15% ([spec giá 2027](2026-12-27-ai-plan-pricing-2027-design.md)). Với cách tính hiện nay, việc đổi sẽ làm giảm cả phần quỹ của những gói phụ huynh đã mua.

Spec này thay quy ước ở mục 4.2 của [2026-12-08-creator-fund-by-cycle-days-design.md](2026-12-08-creator-fund-by-cycle-days-design.md): "kỳ chưa chốt luôn dùng tỷ lệ đang cấu hình".

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**

- Mỗi giao dịch gói tháng của phụ huynh giữ tỷ lệ quỹ lúc tạo giao dịch, cho đến hết chu kỳ của gói đó.
- Admin đổi tỷ lệ lúc nào cũng được. Tỷ lệ mới chỉ áp cho giao dịch tạo sau khi lưu.
- Lúc triển khai, không số tiền nào thay đổi.

**Không làm**

- Không đổi cách chia theo ngày dùng, cách chia quỹ theo lượt đọc hợp lệ, hay cách chốt kỳ.
- Không đổi quy tắc của Gói bổ sung và cột `AddOnFundPercent`.
- Không cho gói của nhà sáng tạo, Thêm truyện AI hay Thêm hồ sơ bé góp quỹ.
- Không tự đổi tỷ lệ 20% thành 15%. Việc này Admin làm trên trang quản trị.
- Không thêm API, không đổi DTO, không hiện tỷ lệ của từng giao dịch cho phụ huynh hay tác giả.

**Phản mục tiêu.** Bị coi là thất bại dù code chạy được, nếu:

- Quỹ của một kỳ bất kỳ khác đi ngay sau khi deploy, khi Admin chưa đổi gì.
- Số đã lưu của kỳ đã chốt bị sửa.
- Tỷ lệ 0% đã chốt bị hiểu là "chưa chốt" và lấy tỷ lệ hiện tại.

## 3. Phương án

| | Phương án | Kết luận |
|---|---|---|
| A | Thêm cột `CycleFundPercent` trên `payment_transactions`, chốt lúc tạo giao dịch | **Chọn.** Cùng cách với quyền lợi gói và `AddOnFundPercent`; bản cũ đang chạy trong lúc deploy không bị hỏng |
| B | Dùng lại `AddOnFundPercent` cho cả gói tháng | Loại. Tên cột sai nghĩa, và `null` sẽ có hai nghĩa: "không góp quỹ" với Gói bổ sung, "chưa chốt" với gói tháng |
| C | Đổi tên `AddOnFundPercent` thành tên chung | Loại. Khi deploy, bản cũ và bản mới chạy cùng lúc vài phút; bản cũ sẽ lỗi vì không thấy cột cũ |
| D | Lưu lịch sử tỷ lệ theo ngày hiệu lực | Loại. Thêm bảng và màn quản lý, trong khi chỉ cần một số trên giao dịch |

**Vì sao chốt lúc tạo giao dịch, không phải lúc trả tiền:** giá, số lượt, quyền lợi và `AddOnFundPercent` đều chốt lúc tạo giao dịch. Giao dịch chờ chỉ sống trong thời hạn mã QR, nên chênh lệch rất nhỏ.

## 4. Quy tắc nghiệp vụ

1. **Khi tạo giao dịch:**
   - Gói `Reading`: `CycleFundPercent = PlanSettings.ReadingFundPercent`.
   - Gói `Creative`: `CycleFundPercent = PlanSettings.CreativeFundPercent`.
   - Mọi loại khác, gồm `CreatorMonthly` và `AddOn`: `null`.
2. **Khi tính quỹ gói tháng:** dùng `CycleFundPercent`. Chỉ khi cột là `null` mới dùng tỷ lệ đang cấu hình như hiện nay. `0` là tỷ lệ hợp lệ và cho phần quỹ bằng 0.
3. **Gia hạn, nâng cấp, chuyển gói** đều tạo giao dịch mới, nên dùng tỷ lệ lúc tạo giao dịch mới. Gói cũ giữ tỷ lệ của nó.
4. **Giao dịch đang chờ** khi Admin đổi tỷ lệ: giữ tỷ lệ lúc tạo, kể cả khi trả tiền sau đó hoặc Admin đánh dấu đã trả thủ công.
5. **Kỳ đã chốt** vẫn lấy `CreatorFundVnd` đã lưu.
6. **Dữ liệu cũ:** migration ghi tỷ lệ đang cấu hình tại lúc chạy cho mọi giao dịch `Reading`/`Creative` chưa có tỷ lệ, ở mọi trạng thái. Đây đúng là tỷ lệ hệ thống đang dùng để tính các ngày chưa chốt, nên con số không đổi. Không cố khôi phục tỷ lệ lúc mua thật (ví dụ 10% trước ngày 08/12/2026), vì làm vậy sẽ đổi số đang hiện.

### Ví dụ

Gói Sáng tạo 149.000 đ. Admin đổi 20% thành 15% ngày 10/01/2027.

| Giao dịch | Tỷ lệ | Tổng vào quỹ | Kỳ tháng 12 | Kỳ tháng 1 |
|---|---:|---:|---:|---:|
| Mua 20/12, dùng đến 20/01 (31 ngày) | 20% | 29.800 đ | ≈ 11.535 đ | ≈ 18.265 đ |
| Mua 11/01, sau khi đổi | 15% | 22.350 đ | 0 đ | Theo số ngày dùng trong tháng 1 |

Theo cách hiện nay, phần tháng 1 của gói mua 20/12 sẽ tụt xuống còn khoảng 13.698 đ ngay khi Admin bấm lưu.

## 5. Thay đổi kỹ thuật

### Backend

| File | Thay đổi |
|---|---|
| `src/Core/StoryPlatform.Domain/Entities/PaymentTransaction.cs` | Thêm `public int? CycleFundPercent { get; set; }` cạnh `AddOnFundPercent`, kèm chú thích: tỷ lệ góp quỹ của gói tháng phụ huynh, chốt lúc tạo giao dịch; `null` là giao dịch chưa chốt, dùng tỷ lệ đang cấu hình |
| `src/Core/StoryPlatform.Application/Features/Payments/Services/PaymentService.cs` | Trong hàm tạo giao dịch, gán `CycleFundPercent` theo mục 4. Đọc `PlanSettings` một lần cho cả nhánh gói tháng và nhánh Gói bổ sung |
| `src/Core/StoryPlatform.Application/Features/BusinessReports/Services/CreatorFundCalculator.cs` | Trong `Share`: `payment.CycleFundPercent ?? (tỷ lệ theo loại gói từ settings)` |
| `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AddCycleFundPercentToPaymentTransactions.cs` (mới, kèm Designer) và `ApplicationDbContextModelSnapshot.cs` | Thêm cột `integer` nullable và câu cập nhật bên dưới. `Down` xóa cột |
| `src/Core/StoryPlatform.Application/Features/BusinessReports/DTOs/BusinessReportDtos.cs` | Chỉ sửa chú thích của `CreatorFundVnd`: phần trích dùng tỷ lệ đã chốt trên giao dịch |

Câu cập nhật dữ liệu cũ, chạy lại nhiều lần vẫn an toàn:

```sql
UPDATE payment_transactions t
SET "CycleFundPercent" = CASE p."PlanType"
        WHEN 'Reading' THEN s."ReadingFundPercent"
        ELSE s."CreativeFundPercent" END
FROM subscription_plans p, plan_settings s
WHERE t."PlanId" = p."Id" AND s."Id" = 1
  AND p."PlanType" IN ('Reading', 'Creative')
  AND t."CycleFundPercent" IS NULL;
```

`CreatorFundCalculator` là chỗ duy nhất tính quỹ. Thống kê doanh thu, thống kê Admin, thu nhập tác giả và chốt kỳ đều đi qua đó, nên không cần sửa thêm.

`readingFundRate` và `creativeFundRate` trong các API thống kê giữ nguyên nghĩa: **tỷ lệ đang cấu hình**. Từ nay không được lấy hai số này nhân với doanh thu để suy ra quỹ của kỳ.

### Frontend

| File | Thay đổi |
|---|---|
| `src/app/features/staff/plan-settings/PlanCreatorFundSection.tsx` | Thay câu cuối của ghi chú, từ "Đổi tỷ lệ chỉ áp dụng cho giao dịch gói bổ sung tạo sau đó." thành "Đổi tỷ lệ chỉ áp dụng cho giao dịch tạo sau khi lưu; gói đã mua giữ tỷ lệ cũ đến hết chu kỳ." |
| `src/app/features/staff/CreatorIncomeTab.tsx` | Thay câu về quỹ thành: "Quỹ nhà sáng tạo trích từ tiền Gói Đọc (hiện nay {x}) và Gói Sáng tạo (hiện nay {y}) theo tỷ lệ lúc mua gói, chia đều theo những ngày gói còn hạn trong kỳ." |

Frontend chỉ được phát hành **sau** Backend, để ghi chú không hứa điều hệ thống chưa làm.

## 6. Trường hợp biên

| Tình huống | Kết quả |
|---|---|
| `CycleFundPercent = 0` | Phần quỹ bằng 0, không lấy tỷ lệ cấu hình |
| Giao dịch Paid chưa có dòng `UserSubscription` | Vẫn dùng chu kỳ tạm từ ngày trả, với tỷ lệ đã chốt |
| Kỳ chốt theo cách cũ (`FundBasis = PaidAt`) | Vẫn tính trọn ở ngày trả, với tỷ lệ đã chốt |
| Admin lọc thống kê theo gói trên kỳ đã chốt | Vẫn là số ước tính như hiện nay, nhưng không còn đổi theo cấu hình |
| Bản cũ tạo giao dịch trong lúc deploy, sau khi migration đã chạy | Cột là `null`, tạm dùng tỷ lệ cấu hình. Xử lý ở mục 8 |
| Môi trường mới dựng từ `Database/Seed/39_payment_transactions.sql` | Cột là `null`, dùng tỷ lệ cấu hình như hiện nay; không cần sửa seed |

## 7. Test

Viết test trước, thấy fail rồi mới sửa code.

**`PaymentServiceTests`**

1. Tạo giao dịch Gói Đọc và Gói Sáng tạo với cấu hình 30/20: lưu `CycleFundPercent` lần lượt là 30 và 20, còn `AddOnFundPercent` là `null`.
2. Gói tháng của nhà sáng tạo, Gói bổ sung có và không có lượt đọc: `CycleFundPercent` là `null`; `AddOnFundPercent` như cũ.
3. Đổi cấu hình rồi tạo giao dịch gia hạn: giao dịch mới có tỷ lệ mới, giao dịch cũ giữ tỷ lệ cũ.

**`RevenueStatisticsServiceTests`**

4. Giao dịch Gói Sáng tạo 100.000 đ đã chốt 20%, cấu hình hiện tại 15%: quỹ trọn chu kỳ là 20.000 đ.
5. Như trên với Gói Đọc: chốt 30%, cấu hình 25%, quỹ là 30.000 đ.
6. Chu kỳ vắt qua hai tháng: tổng hai kỳ không đổi sau khi đổi cấu hình.
7. Đã chốt 0%: quỹ bằng 0.
8. `null`: dùng cấu hình hiện tại. Test cũ `CreatorFund_UsesConfiguredRates` phải giữ nguyên và vẫn pass.
9. Hai giao dịch cùng gói, chốt 20% và 15%: `CalculateByPlanAsync` cộng đúng từng tỷ lệ.

**`CreatorStatisticsServiceTests`**

10. Thu nhập ước tính của phần chưa chốt không đổi khi Admin đổi tỷ lệ sau khi gói đã bán.

**`SubscriptionPostgresTests`** (cần PostgreSQL)

11. Đưa database tới ngay trước migration, đặt cấu hình 25/15, thêm giao dịch cho Gói Đọc, Gói Sáng tạo, Gói bổ sung và gói tháng của nhà sáng tạo, gồm cả `Paid` và `Pending`. Sau migration, cột lần lượt là 25, 15, `null`, `null`.
12. `Down` chạy được và chỉ xóa cột mới.

**Frontend:** cập nhật chuỗi `NOTE` trong `systemSettingsPage.test.tsx`. Bổ sung kiểm câu mới trong `creatorStatistics.test.tsx`; phần "chia đều theo những ngày gói còn hạn trong kỳ" vẫn còn nên kiểm tra cũ không hỏng. Đây là thay đổi chữ theo spec, nên được phép sửa kỳ vọng của `NOTE`.

**Lệnh kiểm:** `dotnet build`; `dotnet test tests/StoryPlatform.UnitTests`; test Postgres của `SubscriptionPostgresTests`; ở Frontend chạy `npm test` và `npm run build`.

## 8. Triển khai và quan hệ với mức 15%

1. Deploy Backend. Prod chạy migration lúc khởi động. Trong vài phút, bản cũ và bản mới chạy song song.
2. Khi bản cũ đã dừng hẳn, người có quyền truy cập database kiểm tra:

   ```sql
   SELECT COUNT(*) FROM payment_transactions t
   JOIN subscription_plans p ON p."Id" = t."PlanId"
   WHERE p."PlanType" IN ('Reading', 'Creative') AND t."CycleFundPercent" IS NULL;
   ```

   Khác 0 thì chạy lại câu cập nhật ở mục 5. **Phải bằng 0 rồi mới được đổi tỷ lệ.**
3. Deploy Frontend.
4. Admin đổi tỷ lệ Gói Sáng tạo thành 15% bất kỳ lúc nào sau đó, không cần chờ chốt kỳ.

**Đổi tỷ lệ trước hay sau khi có tính năng này cho kết quả khác nhau:**

| | Đổi 15% trước khi deploy, sau khi kỳ tháng 12 đã chốt | Đổi 15% sau khi deploy |
|---|---|---|
| Gói Sáng tạo bán trước lúc đổi | Phần còn lại từ tháng 1 tính 15% | Giữ 20% đến hết chu kỳ |
| Tác giả | Thu nhập trên gói đã bán giảm ngay | Giảm dần khi phụ huynh mua hoặc gia hạn |
| Nền tảng | Tiết kiệm sớm hơn | Mỗi Gói Sáng tạo 149.000 đ bán trước lúc đổi góp quỹ thêm 7.450 đ |

**Đã chốt ngày 2026-12-27: đổi 15% sau khi deploy.** Gói đã bán giữ 20% đến hết chu kỳ. Trước lúc đó không ai đổi tỷ lệ trên trang quản trị. Bước 3 của spec giá 2027 đã sửa theo quyết định này.

**Hoàn tác:** triển khai lại bản cũ là đủ; bản cũ bỏ qua cột mới. Lưu ý bản cũ sẽ lại tính các ngày chưa chốt theo tỷ lệ đang cấu hình.

## 9. Tài liệu cần cập nhật

`docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`, do Claude sửa sau khi code xong:

- Bảng `creatorFundVnd` (khoảng dòng 325) và công thức (khoảng dòng 429): dùng tỷ lệ đã chốt trên giao dịch.
- Dòng `readingFundPercent`, `creativeFundPercent` (khoảng dòng 662): thay "Lưu là áp ngay cho mọi kỳ chưa chốt" bằng "Chỉ áp cho giao dịch tạo sau khi lưu".

## 10. Ràng buộc

- Không sửa số của kỳ đã chốt, số dư tác giả hay báo cáo đã lưu.
- Không xóa hay ghi đè tỷ lệ đã chốt trên giao dịch.
- Không đọc hoặc in `appsettings.*.json`, `.env`, connection string.
- Codex sửa source code sau khi spec được duyệt; không commit hay push. Codex hết hạn mức đến 23:09 ngày 06/01/2027.
