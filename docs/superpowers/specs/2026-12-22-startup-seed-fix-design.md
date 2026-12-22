# Nạp seed lúc khởi động: đúng thứ tự và đúng dữ liệu

Ngày: 22/12/2026. Trạng thái: đã duyệt và triển khai 22/12/2026. Phát hiện khi chạy Core API với `SeedData:RunOnStartup=true` trên một DB PostgreSQL trống.

## 1. Lý do

Có hai cách nạp seed từ `Database/Seed/*.sql`:
- `Database/Seed-Database.ps1`: chạy tay, dùng cho local. Cách này đúng.
- `DatabaseSeedExtensions.SeedDataIfRequested`: chạy khi app khởi động nếu `SeedData:RunOnStartup=true`. CDK bật cờ này bằng `--context seedDatabaseOnStart=true` cho lần deploy đầu tiên. Cách này có hai lỗi.

### Lỗi 1: sai thứ tự file, toàn bộ seed bị huỷ

Code xếp file theo chữ (`StringComparer.OrdinalIgnoreCase`). Ký tự `1` đứng trước `_`, nên các file `100_`–`106_` chạy trước `10_`. File `101_user_add_ons.sql` vì vậy chạy trước `39_payment_transactions.sql`:

```
23503: insert or update on table "user_add_ons" violates foreign key constraint "FK_user_add_ons_payment_transactions_PaymentId"
```

Cả script nằm trong một transaction nên không có dòng nào được nạp. App vẫn khởi động, chỉ ghi `LogError`. Kết quả là không đăng nhập được bằng tài khoản demo nào. `Seed-Database.ps1` xếp theo số nên không bị.

### Lỗi 2: dữ liệu migration tạo sẵn làm seed bị bỏ qua

Migration tạo sẵn dữ liệu ở 3 bảng cũng có file seed. File seed dùng `ON CONFLICT DO NOTHING` nên giữ dòng cũ. `Seed-Database.ps1` không bị vì nó `TRUNCATE` trước.

Đã đo trên DB tạm, cùng bộ seed theo thứ tự số, có và không có bước xoá trước:

| Bảng | Số dòng migration tạo | Khác biệt khi không xoá trước |
|---|---|---|
| `plan_settings` | 1 | Cả 5 đơn giá AI bằng 0, thay vì 7500 / 62500 / 1500000 / 225000 / 400 |
| `subscription_plans` | 5 | Gói id 2 có `WeeklyNewLibraryStories` null thay vì 60; dư gói id 1 mà seed không có |
| `badge_definitions` | 7 | Cả 7 id trỏ sang huy hiệu khác. Ví dụ id 1 là `BOOKWORM` thay vì `FIRST_STORY_COMPLETED`, nên dữ liệu seed tham chiếu huy hiệu theo id sẽ sai |

Các bảng seed khác giống nhau (phép so sánh bỏ qua giá trị ngày giờ).

**Ảnh hưởng:** chỉ môi trường mới dựng bằng cờ này. DB đã có dữ liệu và các DB nạp bằng `Seed-Database.ps1` không bị.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Trên DB vừa áp migration, nạp seed lúc khởi động thành công và cho dữ liệu giống `Seed-Database.ps1`.
- Thêm file seed `107_` trở đi không làm hỏng thứ tự.
- Có test trên PostgreSQL thật chạy toàn bộ seed qua đúng code khởi động.

**Không làm**
- Không sửa file `.sql` trong `Database/Seed`, `Seed-Database.ps1`, migration, `HasData` hay CDK.
- Không đổi việc lỗi seed chỉ ghi log mà không làm sập app.
- Không sửa DB của môi trường đang chạy.

**Phản mục tiêu**
- **Không được xoá hay ghi đè dữ liệu của DB đã có người dùng**, kể cả khi ai đó để quên cờ ở prod. Cấu hình gói và đơn giá Admin đã nhập phải còn nguyên.
- Không được để DB ở trạng thái đã xoá dữ liệu mặc định nhưng seed chưa nạp xong.

## 3. Phương án đã chọn

Trong một transaction, code khởi động làm lần lượt:

1. Khoá `user_accounts` bằng `LOCK TABLE user_accounts IN SHARE ROW EXCLUSIVE MODE`, để hai instance khởi động cùng lúc không cùng nạp.
2. Nếu `user_accounts` đã có dòng nào (kể cả `IsDeleted`): rollback, ghi `LogWarning` là bỏ qua vì DB đã có dữ liệu, rồi kết thúc.
3. `DELETE` mọi bảng có file seed, theo thứ tự ngược với thứ tự nạp. Trên DB chưa có người dùng, bước này chỉ xoá dữ liệu mặc định của migration.
4. Chạy các file theo **số ở đầu tên file**, rồi chạy `ResetSequencesSql` như hiện nay.
5. Commit. Có lỗi ở bất kỳ bước nào thì rollback toàn bộ và ghi `LogError`.

**Thay đổi hành vi cần duyệt:** hiện nay, bật cờ trên DB đã có dữ liệu sẽ chèn thêm các dòng demo còn thiếu. Sau khi sửa, seed bị bỏ qua hoàn toàn. Điều này khớp với chú thích "one-time bootstrap" trong CDK và tránh trộn dữ liệu demo vào dữ liệu thật.

**Phương án đã loại**
- *Đổi tên file thành 3 chữ số (`001_`…):* sửa hơn 100 file, đụng test và tài liệu, không sửa được lỗi 2.
- *Đổi 3 file seed sang `ON CONFLICT DO UPDATE`:* có thể ghi đè cấu hình Admin khi cờ bị để quên; `badge_definitions` còn vướng khoá duy nhất `Code`.
- *Ghi cứng danh sách 3 bảng cần xoá:* sẽ lạc hậu khi có migration mới tạo sẵn dữ liệu.
- *`TRUNCATE … CASCADE` như script:* cascade sang cả bảng không có seed, quá rộng cho code chạy lúc khởi động.

## 4. Quy tắc

1. Tên file phải khớp `^(\d{2,3})_([a-z][a-z0-9_]*)\.sql$`, giống `Seed-Database.ps1`. Có file không khớp thì ghi lỗi nêu tên file và không chạm DB.
2. Thứ tự nạp: theo số tăng dần, so sánh bằng `int`.
3. Tên bảng lấy từ tên file đã qua kiểm ở quy tắc 1, và đặt trong dấu nháy kép khi ghép vào SQL.
4. Không ghi nội dung SQL, chuỗi kết nối hay dữ liệu tài khoản ra log.

## 5. File cần sửa

- `src/Core/StoryPlatform.Api/Extensions/DatabaseSeedExtensions.cs`
  - Tách phần chạy seed thành hàm public nhận `DbConnection`, thư mục seed và `ILogger`, để test gọi được với `Database/Seed` của repo. Hàm này để exception đi ra; `SeedDataIfRequested` bắt và ghi log như hiện nay.
  - Tách hàm thuần sắp xếp và kiểm tên file, để unit test không cần DB.
  - Dùng `DbTransaction`, thay cho `BEGIN;` / `COMMIT;` ghép trong chuỗi.
  - Giữ `CommandTimeout = 300`.
- `tests/StoryPlatform.UnitTests/Extensions/DatabaseSeedOrderTests.cs` (mới).
- `tests/StoryPlatform.IntegrationTests/Postgres/StartupSeedPostgresTests.cs` (mới).

Không sửa file nào khác.

## 6. Trường hợp biên

| Trường hợp | Kết quả |
|---|---|
| Cờ tắt | Không làm gì, như hiện nay |
| Thiếu thư mục seed hoặc không có file `.sql` | `LogWarning`, như hiện nay |
| DB vừa áp migration | Nạp đủ, giống `Seed-Database.ps1` |
| DB đã có người dùng | Bỏ qua, không đổi dòng nào |
| Để quên cờ, app khởi động lại | Lần hai bỏ qua, app chạy bình thường |
| Một file seed lỗi giữa chừng | Rollback; dữ liệu mặc định của migration còn nguyên; app vẫn chạy |
| Hai instance khởi động cùng lúc | Instance sau chờ khoá, thấy đã có người dùng rồi bỏ qua |
| Bảng không có seed đang tham chiếu dòng cần xoá | `DELETE` lỗi khoá ngoại, rollback và ghi lỗi; không xoá lan |

## 7. Test cần viết (viết trước, chạy thấy fail rồi mới sửa)

**Unit** (`DatabaseSeedOrderTests`)
1. `10_a.sql`, `100_b.sql`, `39_c.sql`, `101_d.sql`, `02_e.sql` được xếp thành 02, 10, 39, 100, 101.
2. Tên sai mẫu (`abc.sql`, `1_x.sql`, `10_X.sql`) báo lỗi có nêu tên file.
3. Với thư mục `Database/Seed` thật: số thứ tự tăng dần và `payment_transactions` đứng trước `user_add_ons`.

**PostgreSQL** (`StartupSeedPostgresTests`, dùng `[PostgresFact]`). Tự tạo database tạm chỉ áp migration, theo cách của `SubscriptionPostgresTests`, và xoá khi xong. Không dùng `CreateDatabaseAsync()` của `AuthoringGuidePostgresFixture`, vì DB đó đã có người dùng.

4. Nạp toàn bộ seed trên DB vừa migration, rồi kiểm:
   - có tài khoản `admin_demo`;
   - `plan_settings` có 5 đơn giá 7500, 62500, 1500000, 225000, 400;
   - gói id 2 có `WeeklyNewLibraryStories = 60`, không có gói id 1;
   - `badge_definitions` id 1 là `FIRST_STORY_COMPLETED`;
   - thêm một `notifications` mới không bị trùng khoá chính (sequence đã được đặt lại).
5. Gọi lần hai sau khi đổi một đơn giá: đơn giá vừa đổi còn nguyên, số dòng của `user_accounts` và `stories` không đổi.
6. DB chỉ có một người dùng, chưa có seed: không thêm dòng nào, 5 gói và 7 huy hiệu của migration còn nguyên.
7. Thư mục seed tạm có file hợp lệ rồi tới file lỗi: hàm ném lỗi, dữ liệu mặc định của migration còn nguyên.

Test 3 và 4 phải fail trước khi sửa. Vì hàm mới chưa tồn tại, tách hàm trước mà giữ nguyên hành vi cũ, chạy cho thấy fail, rồi mới sửa hành vi.

**Lệnh chạy**
- `dotnet build StoryPlatform.slnx`
- `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Seed"`
- `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~StartupSeedPostgresTests"`: cần biến môi trường `STORYPLATFORM_TEST_PG`. Thiếu biến này thì test bị bỏ qua, và phải báo rõ là chưa chạy.
- Cuối cùng chạy toàn bộ `dotnet test tests/StoryPlatform.UnitTests`.

**Kiểm sau khi review (Claude làm):** chạy API trên DB trống với cờ bật, đăng nhập `admin_demo`, xem cấu hình gói có đủ 5 đơn giá, rồi khởi động lại để thấy seed bị bỏ qua.

## 8. Tài liệu cần cập nhật (Claude làm sau khi review)

`infra/aws-cdk/RUNBOOK.md`: ghi rằng `seedDatabaseOnStart=true` chỉ có tác dụng trên DB chưa có người dùng, và cách tìm log `DatabaseSeed` để biết seed đã nạp, bị bỏ qua hay lỗi.

## 9. Ràng buộc

- Không đổi API, DTO, schema; không thêm thư viện.
- Không commit, không push. Không đọc hoặc in `appsettings.*.json`, `.env` hay chuỗi kết nối.
- Test chỉ chạy trên database tạm do chính test tạo ra.
- Comment tiếng Việt ngắn theo quy ước hiện có.
