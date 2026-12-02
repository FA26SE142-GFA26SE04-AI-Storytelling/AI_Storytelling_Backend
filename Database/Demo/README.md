# Dữ liệu demo cho trang Thống kê Admin

Hai script trong thư mục này nạp và gỡ khoảng 6 tháng hoạt động giả lập, để trang Thống kê (`/api/v1/AdminStatistics/*`) có biểu đồ đầy và xu hướng rõ khi trình bày. Thiết kế: `docs/superpowers/specs/2026-12-02-admin-statistics-v2-design.md`, mục 6.

| File | Việc |
|---|---|
| `demo-statistics-load.sql` | Nạp dữ liệu demo. Chạy lại khi đã có demo thì chỉ báo NOTICE, không nạp lần hai. |
| `demo-statistics-remove.sql` | Gỡ toàn bộ dữ liệu demo và mọi dòng phụ thuộc vào nó. Chạy lại khi không còn demo thì báo 0 dòng. |

## Dữ liệu được tạo

- 60 phụ huynh, 85 bé, 8 nhà sáng tạo (2 đối tác). Tài khoản: `demo_stats_1` … `demo_stats_68`, email `@demo.taletale.vn`, cùng mật khẩu với `parent_demo1`.
- ~2.170 lượt đọc (~75% đọc xong), ~6.100 câu quiz đã chấm, 1.200 từ vựng.
- 188 truyện: 140 truyện của phụ huynh (riêng từng gia đình), 48 truyện nhà sáng tạo đã xuất bản.
- 155 yêu cầu tạo truyện (9 bị chặn), 143 mục duyệt, 25 báo cáo nội dung, 2 đơn đăng ký nhà sáng tạo.
- 140 giao dịch đã thanh toán kèm gói và lượt AI như luồng thật, cùng vài giao dịch chờ / hết hạn / sai tiền.
- Mốc thời gian tính lùi từ lúc nạp, trải 182 ngày, tăng dần theo thời gian. Nạp càng gần ngày trình bày thì biểu đồ càng "mới".

## An toàn trẻ em

- Bé chỉ thấy được truyện có nội dung chép từ một phiên bản **đã được người duyệt và đã xuất bản**. Không có phiên bản như vậy thì script nạp dừng và báo lỗi.
- Truyện của phụ huynh demo không vào thư viện chung (thư viện chỉ lấy truyện phạm vi nhà sáng tạo).
- Truyện nhà sáng tạo demo **có** trong thư viện chung, nên tài khoản thật có thể thấy, đọc, yêu thích chúng. Khi gỡ, mọi dòng trỏ tới truyện demo bị xoá kể cả của tài khoản thật; script in NOTICE số dòng loại này trước khi xoá.
- Các mục duyệt demo đã quá hạn được đánh dấu "đã cảnh báo", nên job quét SLA không gửi thông báo cho moderator thật.

## Cách chạy

Cần `psql` và quyền ghi vào DB đích. Không ghi connection string vào lệnh hay file; dùng biến môi trường `PGHOST`, `PGPORT`, `PGDATABASE`, `PGUSER`, `PGPASSWORD` của phiên terminal.

```powershell
psql -X -v ON_ERROR_STOP=1 -f Database/Demo/demo-statistics-load.sql
```

```powershell
psql -X -v ON_ERROR_STOP=1 -f Database/Demo/demo-statistics-remove.sql
```

Mỗi script chạy trong một transaction: lỗi ở bất kỳ bước nào thì rollback toàn bộ.

## Kiểm sau khi chạy

Sau khi nạp:

```sql
SELECT count(*) FROM user_accounts WHERE "Email" LIKE '%@demo.taletale.vn';   -- 68
```

Đăng nhập admin, mở trang Thống kê, chọn "Toàn thời gian": mọi số chính > 0, biểu đồ đi lên.

Sau khi gỡ:

```sql
SELECT count(*) FROM user_accounts WHERE "Email" LIKE '%@demo.taletale.vn';   -- 0
```

Script gỡ tự đếm lại và rollback nếu còn sót dòng demo.

## Lưu ý khi dùng trên prod

- Chỉ chạy trên prod khi cả nhóm đã thống nhất cho lần chạy đó. Prod hiện chỉ có dữ liệu của nhóm.
- Nên sao lưu DB (snapshot) trước khi chạy.
- Script gỡ khoá các bảng liên quan trong lúc chạy (chặn ghi vài giây).
- Gỡ demo sau buổi bảo vệ để số liệu thật không bị lẫn.
