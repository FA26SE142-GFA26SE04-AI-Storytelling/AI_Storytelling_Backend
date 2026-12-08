# Gói Sáng tạo: 100 lượt đọc thư viện mỗi chu kỳ và quỹ Creator 20%

Ngày: 2026-12-08. Trạng thái: đã duyệt (người dùng chốt 100 lượt, 20%, và chọn "migration có điều kiện").

## 1. Lý do
Gói Sáng tạo đang không giới hạn lượt đọc thư viện và chỉ trích 10% vào quỹ Creator. Một gia đình Gói Sáng tạo góp 9.900 đ nhưng lấy được nhiều lượt hợp lệ hơn gia đình Gói Đọc (góp 14.700 đ cho tối đa 60 lượt). Hệ quả: giá trị mỗi lượt đọc của mọi Creator bị kéo xuống, và gia đình đọc nhiều không có lý do mua thêm. Người dùng chốt:
- Gói Sáng tạo: **100 lượt đọc thư viện mỗi chu kỳ**.
- `CreativeFundPercent`: **20**.

Lý do chọn hai con số đã ghi ở `D:\University\Term9\SEP490\docs\report5\package_design.md` (mục 2.3, 6.2, 6.5).

## 2. Mục tiêu / Không làm / Phản mục tiêu
**Mục tiêu**
- Database đang chạy (local, prod) và database dựng mới đều có Gói Sáng tạo 100 lượt/chu kỳ và quỹ Sáng tạo 20% sau khi chạy migration.
- File seed SQL khớp với hai mức mới.

**Không làm**
- Không đổi giá trị mặc định trong entity (`PlanSettings.CreativeFundPercent = 10`, `HasData` của `SubscriptionPlanConfiguration`), không đổi model snapshot. Đây đúng tiền lệ khi đổi Gói Đọc 24 → 60 (`20261202080340_AddLibraryLimitRuleToPaymentTransactions`): `HasData` giữ nguyên, migration dùng SQL có điều kiện. Giữ nguyên tránh làm đổi hàng loạt test dùng `new PlanSettings()` (quỹ tính theo 10%) và tránh EF sinh `UpdateData` ghi đè vô điều kiện.
- Không đổi logic tính quỹ, đếm lượt, kích hoạt chu kỳ sớm, API hay DTO.
- Không xét lại giao dịch cũ: hạn mức đã chốt trên giao dịch (`PaymentTransaction.NewLibraryStoriesLimit`) giữ nguyên.

**Phản mục tiêu**
- Ghi đè giá trị Admin đã tự chỉnh trên prod. Migration chỉ đổi khi giá trị còn là mặc định cũ.

## 3. Phương án đã chọn
Một migration chỉ có SQL, không đổi model:

Up:
```sql
UPDATE subscription_plans
SET "WeeklyNewLibraryStories" = 100
WHERE "PlanType" = 'Creative' AND "WeeklyNewLibraryStories" IS NULL;

UPDATE plan_settings
SET "CreativeFundPercent" = 20
WHERE "Id" = 1 AND "CreativeFundPercent" = 10;
```
Down (đảo ngược có điều kiện):
```sql
UPDATE subscription_plans
SET "WeeklyNewLibraryStories" = NULL
WHERE "PlanType" = 'Creative' AND "WeeklyNewLibraryStories" = 100;

UPDATE plan_settings
SET "CreativeFundPercent" = 10
WHERE "Id" = 1 AND "CreativeFundPercent" = 20;
```
- Tên migration: `ApplyCreativePlanLibraryLimitAndFund`. Tạo bằng `dotnet ef migrations add` để có file `.Designer.cs` đúng chuẩn, rồi thay thân `Up`/`Down` bằng SQL trên. `ApplicationDbContextModelSnapshot.cs` không được đổi; nếu `migrations add` sinh thay đổi model thì dừng và báo.
- Seed SQL:
  - `Database/Seed/37_subscription_plans.sql`: dòng Id 3 (Gói Sáng tạo) cột `WeeklyNewLibraryStories` từ `NULL` thành `100`. Comment đầu file đổi theo.
  - `Database/Seed/68_plan_settings.sql`: `CreativeFundPercent` từ `10` thành `20`.

## 4. Quy tắc nghiệp vụ
- Chỉ đổi khi giá trị đang là mặc định cũ (Creative `NULL`, quỹ `10`). Giá trị khác (Admin đã chỉnh) giữ nguyên.
- Áp cho mọi gói `PlanType = 'Creative'`, kể cả gói đã xóa mềm, giống tiền lệ Gói Đọc.
- Hiệu lực sau deploy, theo code hiện có:
  - Hạn mức 100 lượt: giao dịch Gói Sáng tạo tạo sau khi migration chạy. Chu kỳ đang dùng giữ hạn mức đã chốt trên giao dịch.
  - Quỹ 20%: ngay, cho mọi kỳ chưa chốt (kể cả ngày trước deploy). Kỳ đã chốt giữ số cũ.

## 5. File cần sửa
- CREATE `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_ApplyCreativePlanLibraryLimitAndFund.cs`
- CREATE `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_ApplyCreativePlanLibraryLimitAndFund.Designer.cs`
- MODIFY `Database/Seed/37_subscription_plans.sql`
- MODIFY `Database/Seed/68_plan_settings.sql`
- MODIFY `tests/StoryPlatform.IntegrationTests/Postgres/SubscriptionPostgresTests.cs` (test migration)

## 6. Trường hợp biên
- Admin đã đặt Gói Sáng tạo một số khác `NULL` (ví dụ 80): giữ 80.
- Admin đã đặt quỹ khác 10 (ví dụ 15): giữ 15.
- Chạy migration hai lần không xảy ra (EF ghi lịch sử); chạy lại SQL cũng không đổi gì thêm.
- Down sau khi Admin tự đặt đúng 100 / 20: Down đưa về `NULL` / 10 (chấp nhận, giống tiền lệ).
- Test API dùng SQLite `EnsureCreated` (không chạy migration) nên vẫn thấy Creative không giới hạn và 10%; các test đó không đổi.

## 7. Test cần viết
Trong `SubscriptionPostgresTests.cs`, theo mẫu `Migration_ConvertsReadsToOpens_PreservesLibraryLimits` (`[PostgresFact]`, migrate tới migration ngay trước, chỉnh dữ liệu, migrate tới migration mới):
- `Migration_CreativePlanLimitAndFund_UpdatesOnlyOldDefaults`:
  - Migrate tới migration ngay trước migration mới. Lúc này Gói Sáng tạo (Id 3) có `WeeklyNewLibraryStories = NULL`, `plan_settings.CreativeFundPercent = 10`.
  - Migrate tới `ApplyCreativePlanLibraryLimitAndFund` → khẳng định Id 3 = `100`, `CreativeFundPercent = 20`, Gói Đọc (Id 2) vẫn `60`, `ReadingFundPercent` vẫn `30`.
- `Migration_CreativePlanLimitAndFund_KeepsAdminValues`:
  - Migrate tới migration ngay trước; SQL đặt Id 3 `WeeklyNewLibraryStories = 80`, `CreativeFundPercent = 15`.
  - Migrate tới migration mới → khẳng định vẫn `80` và `15`.
- Test Postgres chỉ chạy khi có `STORYPLATFORM_TEST_PG`; trên máy local bị skip, CI sẽ chạy.
- Nếu test Postgres cũ nào giả định Gói Sáng tạo không giới hạn sau khi migrate đầy đủ mà bị hỏng, dừng và báo, không tự sửa kỳ vọng.

## 8. Tài liệu cần cập nhật (Claude viết)
- `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`: phần seed quyền lợi gói và bảng mặc định `creativeFundPercent` ghi đúng giá trị sau migration.
- `D:\University\Term9\SEP490\docs\report5\package_design.md` mục 6.5: thay ghi chú "seed vẫn là không giới hạn và 10%" bằng việc migration tự áp khi deploy.

## 9. Ràng buộc
- Không đọc, in hoặc chép `appsettings.*.json`, `.env`, connection string.
- Không chạy migration lên database thật. Không commit, push.
- `dotnet ef migrations add` cần build được; nếu lệnh `ef` không chạy được thì tự viết file `.Designer.cs` theo mẫu migration gần nhất (attribute `[DbContext]`, `[Migration("<id>")]`, `BuildTargetModel` copy từ snapshot hiện tại).
