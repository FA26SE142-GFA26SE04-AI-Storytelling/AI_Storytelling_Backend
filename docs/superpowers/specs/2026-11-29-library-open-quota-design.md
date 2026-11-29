# Mỗi lần bắt đầu đọc một truyện thư viện tính 1 lượt — thiết kế

Ngày: 2026-11-29 · Trạng thái: đã duyệt định nghĩa, chờ duyệt spec

Thay quy tắc "lượt đọc theo ngày" (`Reads`) của spec `2026-11-29-library-read-quota-design.md` bằng quy tắc mới `Opens` cho **giao dịch tạo sau khi triển khai** và cho **mức Miễn phí / Creator**. Mọi phần khác của spec đó (khung tuần/chu kỳ, chốt hạn mức trên giao dịch, API quota, trang phụ huynh và Admin) giữ nguyên.

## 1. Vì sao

Khi thử trên production (tài khoản thử Gói Đọc 24 lượt), chủ dự án hiểu "24 lượt/chu kỳ" là **đọc 24 lần thì hết**. Quy tắc `Reads` lại tính mỗi truyện một lượt mỗi ngày cho cả nhà, nên đọc lại trong ngày hay anh em cùng đọc không tốn thêm lượt. Ngày 2026-11-29 chủ dự án chọn phương án **A: mỗi lần mở là một lượt**, kèm ngoại lệ **đọc tiếp truyện đang dở thì không tính**.

## 2. Hiện trạng liên quan

- `ChildReadingService.StartAsync`:
  - Nếu đã có phiên **đang mở** (`Started`/`Reading`/`Activity`, chưa xóa, không bị buộc thoát) của cùng trẻ + truyện + phiên bản + `FamilyConfirmationId`, thì **tiếp tục phiên đó**.
  - Nếu không có, tạo `ReadingSession` mới với `StartedAt`.
- Không có API đóng hay bỏ dở phiên: bé thoát ra thì phiên vẫn mở. Phiên chỉ kết thúc khi đọc xong (`CompleteAsync`) hoặc phụ huynh buộc thoát (`ForceExitRequestedAt`).
- Kiểm tra hạn mức (`EnsureWeeklyLibraryAllowanceAsync`) chạy **trước** bước tìm phiên đang mở, trong khóa giao dịch theo tài khoản.
- `PaymentTransaction.LibraryLimitRule` (`NewStories = 0`, `Reads = 1`) đã được chốt trên giao dịch. `PlanBenefitsDto.LibraryLimitRule` là chuỗi.

## 3. Quy tắc

1. **Một lượt** = một **phiên đọc mới** (`ReadingSession` mới) của truyện thư viện cộng đồng (`Story.Scope == Creator`), của bất kỳ hồ sơ trẻ nào trong gia đình.
2. **Không tính:**
   - **Tiếp tục một phiên đang mở** (đọc tiếp truyện đang dở), kể cả sang ngày khác.
   - Phiên đọc qua gói truyện gia đình (`FamilyConfirmationId != null`).
   - Phiên có waiver của truyện sự kiện được miễn.
   - Truyện không phải thư viện cộng đồng.
3. **Có tính:**
   - Đọc lại một truyện **đã đọc xong** (vì tạo phiên mới), kể cả trong cùng ngày.
   - Hai bé cùng đọc một truyện: mỗi bé một phiên, tính 2 lượt.
   - Phiên bản truyện mới (tạo phiên mới).
4. **Kiểm tra khi mở truyện thư viện**, giữ khóa giao dịch theo tài khoản:
   1. Hạn mức `null` → cho mở.
   2. Trẻ này **có phiên đang mở** của đúng truyện + phiên bản đó (không qua gói gia đình) → cho mở (tiếp tục), không tính lượt, **kể cả khi đã hết lượt**.
   3. Truyện sự kiện được miễn → cho mở, gắn waiver.
   4. Số lượt đã dùng trong kỳ ≥ hạn mức → 403.
   5. Ngược lại → cho mở; phiên mới thành 1 lượt.
5. **Kỳ và hạn mức:** giữ như spec `library-read-quota`. Miễn phí 7 lượt/tuần, Gói Đọc 60 lượt/chu kỳ (giá trị hiện có trong cấu hình), Gói Sáng tạo không giới hạn. Override vẫn là `max`.
6. **Loại quy tắc:**
   - Thêm `LibraryLimitRule.Opens = 2`.
   - Giao dịch Reading/Creative tạo sau khi triển khai được chốt `Opens`.
   - Giao dịch cũ giữ `NewStories` / `Reads`, chạy đúng cách đếm cũ tới hết chu kỳ, kể cả tài khoản thử.
   - Mức Miễn phí và Creator dùng `Opens` ngay sau khi triển khai.
7. **Thông báo 403** của `Opens`: dùng lại hai chuỗi của `Reads`:
   - `"Đã dùng hết {0} lượt đọc thư viện trong tuần. Lượt đọc mới có lại vào thứ Hai."`
   - `"Đã dùng hết {0} lượt đọc thư viện trong chu kỳ. Lượt đọc mới có lại từ ngày {1:dd/MM/yyyy} nếu gia hạn gói."`

## 4. Mục tiêu, không làm, phản mục tiêu

**Mục tiêu:** đọc 60 lần (Gói Đọc) hoặc 7 lần mỗi tuần (Miễn phí) là hết lượt. Đọc tiếp truyện đang dở không bị trừ, không bị chặn. Chu kỳ đã mua giữ cách đếm cũ.

**Không làm:**
- Đổi con số hạn mức.
- Thêm API đóng phiên.
- Đổi lượt đọc hợp lệ của Creator.
- Đổi tên cột hay trường API.
- Migration: không cần, vì enum lưu số nguyên và thêm giá trị không đổi schema.

**Phản mục tiêu:**
- Bé thoát ra rồi vào đọc tiếp bị trừ lượt hoặc bị chặn.
- Chu kỳ `Reads` hoặc `NewStories` đã mua bị đổi sang cách đếm mới.
- Hai request đồng thời vượt hạn mức.
- Truyện sự kiện được miễn, gói gia đình, truyện AI hay truyện tự viết bị tính.

## 5. Thiết kế Backend

1. `LibraryLimitRule`: thêm `Opens = 2` (comment XML).
2. `PaymentService`: giao dịch Reading/Creative chốt `Opens`; các gói khác giữ `NewStories`.
3. `PlanBenefitsDto`: thêm hằng `OpensRule = "Opens"`. `PlanBenefitService`: Free và Creator trả `Opens`; gói chu kỳ trả quy tắc của giao dịch (`NewStories` / `Reads` / `Opens`).
4. `IPlanUsageService` / `PlanUsageService`:
   - `Task<int> CountLibraryOpensInPeriodAsync(int ownerUserId, DateTime periodStart, DateTime periodEnd, CancellationToken ct = default)`: đếm phiên (mỗi phiên = 1) có `StartedAt` trong `[periodStart, periodEnd)`, áp quy tắc 2.
   - `Task<bool> HasOpenLibrarySessionAsync(int childProfileId, int storyId, int storyVersionId, CancellationToken ct = default)`: dùng đúng điều kiện "phiên đang mở" mà `StartAsync` đang dùng, với `FamilyConfirmationId == null`.
5. `ChildReadingService`: `EnsureWeeklyLibraryAllowanceAsync` nhận thêm `childProfileId` và `storyVersionId` (đã có trong `StartAsync`), rồi rẽ nhánh `Opens` theo quy tắc 4. Các nhánh `NewStories` và `Reads` giữ nguyên.
6. `TokenQuotaService.BuildQuotaAsync` và `ParentAccountService`: số đã dùng đếm theo `Opens` khi quy tắc là `Opens`.
7. `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`: quy tắc `Opens`, giá trị `"Opens"` của `libraryLimitRule`.

## 6. Thiết kế Frontend

1. Type `libraryLimitRule` thêm `'Opens'`. Mọi chỗ đang hiểu `'Reads'` là "lượt đọc" thì hiểu `'Opens'` giống vậy.
2. `PaymentSection.tsx`:
   - Thẻ mua gói: `{n} lượt đọc thư viện mỗi chu kỳ (mỗi lần bắt đầu đọc một truyện tính 1 lượt)`.
   - Lời nhắc khi hết lượt với quy tắc `Opens`: `Đã dùng hết lượt đọc thư viện. Mỗi lần bắt đầu đọc một truyện tính 1 lượt; đọc tiếp truyện đang dở không tính.`
   - Quy tắc `Reads` giữ lời nhắc hiện tại.
3. Ghi chú dưới ô hạn mức ở form tạo gói, form sửa gói và cấu hình Miễn phí: `Mỗi lần bắt đầu đọc một truyện tính 1 lượt; đọc tiếp truyện đang dở không tính.` (thay câu "Đọc lại cũng tính; mỗi truyện một lượt mỗi ngày.").
4. `AdminParents.tsx`: `Opens` hiển thị giống `Reads` (`60 lượt đọc`).

## 7. Test

**Backend** (file test sẵn có):

| Tình huống | Kỳ vọng |
|---|---|
| Giao dịch Reading/Creative mới | `LibraryLimitRule == Opens` |
| Free / Creator | `Benefits.LibraryLimitRule == "Opens"` |
| `Opens`: cùng truyện, mở → đọc xong → mở lại cùng ngày | 2 lượt |
| `Opens`: mở → (không đọc xong) mở lại sau 2 ngày | 1 lượt (tiếp tục phiên) |
| `Opens`: 2 bé cùng đọc 1 truyện | 2 lượt |
| `Opens`: gói gia đình / waiver / truyện không phải thư viện | 0 lượt |
| `Opens` hạn mức 60: phiên mới thứ 60 qua, thứ 61 | 403 thông báo chu kỳ |
| Đã hết 60, tiếp tục phiên đang mở | Cho mở, không tăng |
| Đã hết 60, mở lại truyện đã đọc xong hôm nay | 403 |
| Miễn phí 7: phiên mới thứ 8 | 403 thông báo tuần |
| Chu kỳ giao dịch `Reads` | Hành vi cũ giữ nguyên (test cũ không đổi) |
| Chu kỳ giao dịch `NewStories` | Hành vi cũ giữ nguyên |
| Quota / chi tiết phụ huynh với `Opens` | Số đã dùng = số phiên mới; quy tắc `"Opens"` |
| Postgres: hai bé đồng thời mở ở lượt cuối (Miễn phí 7) | Chỉ một qua |

Test cũ kỳ vọng Free / Creator là `"Reads"` hoặc đếm theo ngày với mức Miễn phí: **dừng và báo**, Claude quyết định.

**Quyết định khi triển khai (2026-11-29):**
- `PlanBenefitServiceTests.GetForUser_Free_RuleReads` và `GetForUser_Creator_RuleReads` đổi thành `GetForUser_Free_RuleOpens` và `GetForUser_Creator_RuleOpens`, kỳ vọng `"Opens"`.
- Các test khác **chỉ kiểm hành vi mức Miễn phí hoặc Creator** mà quy tắc mới thay đổi (giá trị quy tắc, cách đếm lượt của mức Miễn phí) được chuyển sang ngữ nghĩa `Opens`, giữ đúng mục đích test (ví dụ: lượt thứ 8 trong tuần bị chặn). Phải liệt kê từng test đã đổi.
- Test của chu kỳ giao dịch `Reads` / `NewStories` không được đổi.

**Frontend:** chuỗi mới ở thẻ gói, lời nhắc khi hết lượt `Opens`, ghi chú form, `Opens` hiển thị như `Reads`, `Reads` giữ lời nhắc cũ.

**Kiểm chứng:**
- Backend: build, toàn bộ unit test, **toàn bộ** integration test, và test Postgres với container tạm.
- Frontend: vitest, eslint, tsc.

## 8. Tài liệu (Claude sửa)

`package_design.md`:
- Thuật ngữ *Lượt đọc thư viện*: mỗi lần bắt đầu đọc một truyện.
- Bảng 2.2, mục 2.3 ví dụ.
- Lợi ích *"Đọc lại trong ngày không mất thêm lượt"* đổi thành *"Đọc tiếp truyện đang dở không mất lượt"*.
- Quy tắc ở mục 3.
- Phần so sánh với lượt đọc hợp lệ.

## 8b. Bổ sung: chuyển chu kỳ `Reads` sang `Opens` (2026-11-29, chủ dự án chọn hướng A)

Quy tắc `Reads` chỉ chạy trên production khoảng 3 giờ (deploy PR #233 lúc 12:52 → deploy PR #235 lúc 15:12, giờ Việt Nam, ngày 29/11/2026). Đơn tạo trong khoảng đó, kể cả đơn thử của chủ dự án, bị chốt `Reads` (đếm theo ngày), nên không thể hiện "bắt đầu đọc là tính lượt". Chủ dự án yêu cầu chuyển các chu kỳ này sang `Opens`.

- Migration mới `ConvertReadsLibraryRuleToOpens`, **được yêu cầu rõ**:
  - `Up`: `UPDATE payment_transactions SET "LibraryLimitRule" = 2 WHERE "LibraryLimitRule" = 1;`
  - Không đổi `NewLibraryStoriesLimit`; không đụng giao dịch `NewStories` (0).
  - `Down`: không đổi dữ liệu (không phân biệt được dòng nào vốn là `Reads`); ghi comment giải thích.
- Không đổi code nghiệp vụ. Nhánh `Reads` giữ lại trong code (dữ liệu cũ hoặc khôi phục), chỉ là không còn giao dịch nào dùng.
- Seed: không có giao dịch `Reads` (seed dùng 0), không cần sửa.
- Test: test Postgres cho migration: chèn 3 giao dịch rule 0/1/2 ở schema migration trước, migrate lên, kỳ vọng 0/2/2; giữ nguyên `NewLibraryStoriesLimit`.
- Sau khi deploy: chu kỳ của tài khoản thử dùng `Opens`, hạn mức 24. Số đã dùng được tính lại theo số phiên mới trong chu kỳ.

## 9. Ràng buộc

- Không commit/push/branch/worktree.
- Không migration.
- Không đổi tên cột hay trường.
- Không đọc `appsettings.*.json`, `.env`.
