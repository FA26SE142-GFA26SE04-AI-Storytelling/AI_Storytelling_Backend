# Giá các gói có lượt AI từ 2027

Ngày: 2026-12-27. Phạm vi: cấu hình trên trang quản trị (prod) và dữ liệu seed. Không sửa code ứng dụng, không migration.

Trạng thái: người dùng đã chốt giá 4 gói, gói Thêm hồ sơ bé và tỷ lệ quỹ 15% ngày 2026-12-27. **Bước 1 (giá 4 gói và gói Thêm hồ sơ bé) và bước 3 (quỹ 15%) đã áp dụng trên prod ngày 2026-12-27.** Còn lại: báo cho tác giả và bước 2 (đơn giá AI, ngày 01/01/2027).

## 1. Lý do

- Từ **01/01/2027** Google tăng gấp đôi giá văn bản (Gemini 3.8 Flash: 0,75 / 3,75 lên 1,50 / 7,50 USD mỗi 1 triệu token vào / ra) và giá giọng đọc (Gemini 3.8 Flash TTS: 9 lên 18 USD mỗi 1 triệu token). Đã đối chiếu với [trang giá của Google](https://cloud.google.com/model-garden/pricing?hl=en) ngày 2026-12-27. Trang này không ghi thay đổi giá ảnh.
- Truyện gia đình duy nhất đủ số liệu trên prod tốn 46.065 đ theo giá 2026, ước tính 56.000–60.000 đ theo giá 2027. Spec ngày 2026-12-25 ước tính 38.000 đ, thấp hơn thực tế.
- Với giá cũ, cả 4 gói dưới đây đều lỗ khi khách dùng hết lượt AI.

## 2. Giá đã chốt

| Gói | Đối tượng | Hiện nay | Giá mới |
|---|---|---|---|
| Gói Sáng tạo | Phụ huynh | 129.000 đ, 3 lượt AI | **149.000 đ, 2 lượt AI** |
| Thêm truyện AI | Phụ huynh | 45.000 đ, 1 lượt; giảm 5 / 8 / 10% | **69.000 đ**, 1 lượt; giảm **3 / 5 / 8%** khi mua từ 3 / 5 / 10 |
| Gói Creator | Nhà sáng tạo | 129.000 đ, 3 lượt AI | 129.000 đ, **2 lượt AI** |
| Thêm lượt AI | Nhà sáng tạo | 39.000 đ, 1 lượt | **69.000 đ**, 1 lượt |

Quyền lợi khác của các gói giữ nguyên.

Cùng đợt này:

- **Gói mới "Thêm hồ sơ bé":** Gói bổ sung cho phụ huynh, +1 hồ sơ, 19.000 đ, số lượng tối đa 1, không giảm giá.
- **Quỹ tác giả trên Gói Sáng tạo:** 20% xuống **15%**, chỉ áp cho gói mua sau khi đổi. Gói đã bán giữ 20% đến hết chu kỳ. Quỹ trên Gói Đọc giữ 30%.
- **Không đổi:** Gói Đọc, Gói Đọc Gia đình (89.000 đ), Thêm lượt đọc, Gói Gửi duyệt, Thêm lượt gửi duyệt.

### Tiền còn lại khi khách dùng hết lượt AI

Tính theo 60.000 đ mỗi truyện, chưa trừ máy chủ, kiểm duyệt, trợ lý viết và Tale trò chuyện.

| Gói | Thu | Vào quỹ | Chi phí truyện AI | Còn lại |
|---|---:|---:|---:|---:|
| Gói Sáng tạo, quỹ 15% | 149.000 | 22.350 | 120.000 | 6.650 |
| Gói Sáng tạo, bán trước khi đổi quỹ (20%) | 149.000 | 29.800 | 120.000 | −800 |
| Gói Creator | 129.000 | 0 | 120.000 | 9.000 |
| Thêm lượt AI | 69.000 | 0 | 60.000 | 9.000 |
| Thêm truyện AI, mua 1 | 69.000 | 0 | 60.000 | 9.000 |
| Thêm truyện AI, mua 3 (3%) | 200.000 | 0 | 180.000 | 20.000 |
| Thêm truyện AI, mua 5 (5%) | 327.000 | 0 | 300.000 | 27.000 |
| Thêm truyện AI, mua 10 (8%) | 634.000 | 0 | 600.000 | 34.000 |

Hệ thống làm tròn tổng tiền có giảm giá xuống nghìn đồng (`PlanRules.TotalPrice`).

## 3. Không làm / Phản mục tiêu

**Không làm:** không đổi model AI, không đổi quy trình duyệt nội dung, không đổi lượt miễn phí, không bán gói Thêm lượt trợ lý viết.

**Bị coi là làm hỏng nếu:**

- Giao dịch đã tạo, hoặc gói khách đã mua, bị đổi giá hay giảm lượt.
- Phần quỹ của Gói Sáng tạo đã bán bị tính lại theo 15%.
- Trang Chi phí AI vẫn dùng đơn giá cũ sau 01/01/2027.

## 4. Quy tắc hệ thống cần biết

- **Giá và lượt:** chỉ áp cho giao dịch tạo sau khi lưu. Giao dịch đang chờ giữ giá và số lượt cũ.
- **Gia hạn sớm:** khách đang dùng gói vẫn mua nối tiếp được theo giá cũ cho đến lúc Admin lưu giá mới.
- **Tỷ lệ quỹ của gói tháng được chốt lúc mua** từ khi deploy [tính năng chốt tỷ lệ](2026-12-27-monthly-plan-fund-rate-snapshot-design.md) ngày 2026-12-27. Trước đó, đổi % sẽ tính lại mọi kỳ chưa chốt, kể cả gói đã bán; vì vậy bước 3 chỉ làm sau khi deploy.
- **Kỳ thu nhập:** prod đặt ngày chốt là ngày 2 (đổi từ ngày 1 hôm 2026-12-27), nên hệ thống tự chốt tháng 12 vào ngày 02/01/2027, giờ Việt Nam.
- **Chi phí AI** được tính theo đơn giá lúc gọi. Nhập đơn giá mới quá sớm hoặc quá muộn đều làm số liệu sai.

## 5. Các bước cho Admin

### Bước 1. Trước 01/01/2027: đổi giá

Vào **Tài chính → Gói dịch vụ**. Ghi lại giá trị cũ, sửa rồi bấm Lưu từng gói.

| Gói | Ô cần sửa |
|---|---|
| Gói Sáng tạo | Giá `149000`; Lượt AI mỗi chu kỳ `2` |
| Gói Creator | Lượt AI mỗi chu kỳ `2` |
| Thêm lượt AI | Giá `69000` |
| Thêm truyện AI | Giá `69000`; bậc giảm: từ 3 là `3`%, từ 5 là `5`%, từ 10 là `8`% |

Tạo gói **Thêm hồ sơ bé**: loại Gói bổ sung, đối tượng Phụ huynh, giá `19000`, Hồ sơ trẻ cộng thêm `1`, mọi quyền lợi và lượt khác bằng `0`, Đang bán.

Báo trước cho tác giả rằng quỹ trên Gói Sáng tạo sẽ giảm từ 20% xuống 15% cho các gói mua từ ngày đổi. Chỉ ghi ngày cụ thể khi đã có lịch deploy.

### Bước 2. Ngày 01/01/2027: cập nhật đơn giá AI

Vào **Hệ thống → Cấu hình hệ thống → Chi phí AI**. Đơn giá dùng 26.000 đ/USD như cấu hình hiện tại.

| Ô | Hiện nay | Giá mới |
|---|---:|---:|
| Giá token vào | 19.500 | `39000` |
| Giá token ra | 97.500 | `195000` |
| Giá giọng đọc tạo ra | 234.000 | `468000` |

Giá ảnh tạo ra (1.560.000) và giá nghe lại giọng đọc (416 đ/phút) giữ nguyên.

### Bước 3. Sau khi deploy tính năng chốt tỷ lệ: đổi quỹ

**Đã áp dụng trên prod ngày 2026-12-27**, sau khi deploy Backend PR 408. Không có giao dịch nào tạo trong lúc deploy; quỹ của gói đã bán không đổi sau khi lưu.

1. Chắc chắn Backend mới đã chạy trên prod và câu kiểm tra ở mục 8 của [spec chốt tỷ lệ](2026-12-27-monthly-plan-fund-rate-snapshot-design.md) trả về 0. **Chưa đạt thì chưa đổi.** Không cần chờ chốt kỳ.
2. Vào **Cấu hình hệ thống → Thu nhập tác giả**, đổi Quỹ trên Gói Sáng tạo từ `20` thành `15`. Không sửa ô khác.

## 6. Kiểm tra sau khi đổi

- Trang gói của phụ huynh: Gói Sáng tạo ghi 149.000 đ và 2 lượt AI. Thêm truyện AI tính 200.000 đ, 327.000 đ, 634.000 đ khi mua 3, 5, 10.
- Phụ huynh đang có gói tháng thấy gói Thêm hồ sơ bé; người chưa có gói thì không.
- Trang gói của nhà sáng tạo: Gói Creator ghi 2 lượt AI, Thêm lượt AI ghi 69.000 đ.
- Khách đã mua gói trước đó vẫn đủ số lượt cũ.
- Quỹ ước tính của các ngày chưa chốt không đổi ngay sau bước 3; giao dịch Gói Sáng tạo mới lưu tỷ lệ 15%.

**Hoàn tác:** nhập lại giá trị cũ. Giao dịch đã tạo trong lúc đó giữ giá của lúc tạo.

## 7. Rủi ro và việc tiếp theo

- **Mẫu rất nhỏ:** chỉ 4 truyện đủ số liệu, trong đó 1 truyện gia đình. Tính lại giá khi có khoảng 20 truyện.
- **Làn ưu tiên khi vẽ ảnh:** prod đặt `AI__ImageGeneration__PriorityMode=Always`. Nếu mọi ảnh vào làn này, truyện đã đo tốn khoảng 75.000 đ và giá 69.000 đ sẽ lỗ. Nên đổi sang `OnThrottle` hoặc `Off`; đây là thay đổi CDK, cần spec và lần deploy riêng.
- **Dữ liệu seed** (`37_subscription_plans.sql`, `68_plan_settings.sql`) đã theo giá mới, gói Thêm hồ sơ bé và quỹ 15% từ 2026-12-27; `StartupSeedPostgresTests` kiểm các giá trị này. Database đã có dữ liệu không tự đổi, cần dựng lại hoặc sửa trên trang Admin. Migration cũ và test của chúng giữ giá lịch sử.
- **Tài liệu** `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md` đã theo giá mới từ 2026-12-27.
