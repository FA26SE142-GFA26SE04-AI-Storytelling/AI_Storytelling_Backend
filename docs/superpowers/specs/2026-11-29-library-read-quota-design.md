# Tính lượt đọc thư viện (kể cả đọc lại) — thiết kế

Ngày: 2026-11-29 · Trạng thái: chờ duyệt

Thay quy tắc "truyện thư viện mới" của spec `2026-11-28-reading-plan-cycle-library-limit-design.md` cho các giao dịch tạo sau khi triển khai và cho mức Miễn phí. Những gì spec đó đã làm (chốt hạn mức trên giao dịch, khung tuần/chu kỳ, API quota, trang phụ huynh và Admin) được giữ lại và mở rộng.

## 1. Vì sao

Chủ dự án muốn **Gói Đọc khác Gói Sáng tạo rõ hơn**. Hiện Gói Đọc giới hạn 24 truyện *mới* mỗi chu kỳ, còn đọc lại thì không giới hạn, nên với gia đình hay đọc lại truyện quen, hai gói gần như giống nhau. Quyết định ngày 2026-11-29 (người dùng chọn phương án B, rồi X):

- Hạn mức tính theo **lượt đọc**, kể cả đọc lại.
- Gói Đọc **60 lượt mỗi chu kỳ**, Miễn phí **7 lượt mỗi tuần**, Gói Sáng tạo không giới hạn.
- Lưu bằng các cột cũ kèm một **cờ loại quy tắc** trên giao dịch.

Đã cân nhắc nhưng **không chọn**:
- A: giữ đọc lại miễn phí, làm khác biệt bằng hạn mức đọc to.
- C: chỉ tính đọc lại sau khi đã hết số truyện mới.
- Y: thêm cột riêng cho lượt đọc.

## 2. Quy tắc

1. **Một lượt đọc** = một **truyện thư viện cộng đồng** (`Story.Scope == Creator`) được mở trong **một ngày theo giờ Việt Nam**, tính chung cho cả gia đình (mọi hồ sơ trẻ của `OwnerUserId`). Mở cùng truyện nhiều lần trong ngày, hoặc nhiều bé cùng mở trong ngày, chỉ tính 1 lượt. Sang ngày khác mở lại thì tính thêm 1 lượt.
2. **Thời điểm tính:** khi tạo **phiên đọc mới** (`ReadingSession` mới, `StartedAt`). Tiếp tục một phiên còn mở thì không tạo lượt mới.
3. **Không tính:**
   - Phiên đọc qua gói truyện gia đình (`FamilyConfirmationId != null`).
   - Phiên có waiver của truyện sự kiện được miễn.
   - Truyện không phải thư viện cộng đồng (truyện AI, truyện phụ huynh tự viết).
4. **Kiểm tra khi mở truyện thư viện** theo thứ tự (giữ khóa giao dịch theo tài khoản như hiện tại):
   1. Hạn mức `null` → cho mở.
   2. Gia đình **đã có lượt đọc tính phí của chính truyện này trong hôm nay** → cho mở, không tốn thêm.
   3. Truyện sự kiện được miễn → cho mở, gắn waiver.
   4. Số lượt đã dùng trong kỳ ≥ hạn mức → chặn 403. Ngược lại → cho mở, phiên mới thành 1 lượt.

   Khi hết lượt, **mọi** truyện thư viện chưa đọc trong hôm nay đều bị chặn, kể cả truyện đã đọc ở ngày trước. Tiếp tục phiên còn mở cũng đi qua bước kiểm tra này, nên hết lượt thì bị chặn trừ khi truyện đó đã được tính trong hôm nay.
5. **Kỳ:** Miễn phí và Creator theo tuần giờ Việt Nam. Gói chu kỳ theo `[cycle.StartAt, cycle.EndAt)`. Giữ nguyên như spec 2026-11-28.
6. **Hạn mức:**
   - Mức Miễn phí: `PlanSettings.FreeWeeklyNewLibraryStories`, từ nay hiểu là **lượt đọc mỗi tuần**.
   - Gói chu kỳ: `SubscriptionPlan.WeeklyNewLibraryStories`, từ nay hiểu là **lượt đọc mỗi chu kỳ** cho giao dịch mới.
   - Override `UserAccount.WeeklyNewLibraryStoriesOverride` vẫn là `max(hạn mức, override)` theo quy tắc của kỳ đang áp dụng.
7. **Loại quy tắc và việc giữ quyền lợi đã mua:**
   - Thêm `enum LibraryLimitRule { NewStories = 0, Reads = 1 }`.
   - `PaymentTransaction.LibraryLimitRule` được chốt lúc tạo giao dịch: `Reads` cho gói Reading/Creative, `NewStories` cho các gói khác. Mọi giao dịch đã có từ trước nhận mặc định `NewStories`.
   - Chu kỳ dùng **quy tắc và hạn mức chốt trên giao dịch của nó**. Chu kỳ `NewStories` tiếp tục chạy đúng như hiện tại (24 truyện mới, hoặc không giới hạn), kể cả chu kỳ đã trả trước.
   - Mức Miễn phí và Creator luôn dùng `Reads` ngay sau khi triển khai, vì không có giao dịch.
8. **Thông báo khi hết lượt** (403, `ForbiddenException`), dùng cho quy tắc `Reads`:
   - Tuần: `"Đã dùng hết {0} lượt đọc thư viện trong tuần. Lượt đọc mới có lại vào thứ Hai."`
   - Chu kỳ: `"Đã dùng hết {0} lượt đọc thư viện trong chu kỳ. Lượt đọc mới có lại từ ngày {1:dd/MM/yyyy} nếu gia hạn gói."`, với `{1}` = `VietnamTime.LocalDate(cycle.EndAt)`.
   - Quy tắc `NewStories` giữ hai thông báo cũ.
9. **Đổi số trên dữ liệu thật** (cùng migration, chủ dự án yêu cầu rõ):
   - Gói Reading đang có `WeeklyNewLibraryStories = 24` → `60`.
   - `plan_settings.FreeWeeklyNewLibraryStories = 3` → `7`.
   - Chỉ đổi khi đúng giá trị cũ, để không ghi đè giá trị Admin đã tự đổi. `Down` trả về như cũ theo cùng điều kiện ngược.

## 3. Mục tiêu, không làm, phản mục tiêu

**Mục tiêu:** đọc lại cũng tốn lượt; Gói Đọc 60 lượt/chu kỳ; Miễn phí 7 lượt/tuần; phụ huynh và Admin thấy đúng quy tắc và số lượt; chu kỳ đã mua giữ quy tắc cũ.

**Không làm:**
- Add-on mua thêm lượt đọc.
- Đổi lượt đọc hợp lệ của Creator (thu nhập không đổi).
- Đổi hạn mức đọc to hay trợ lý viết.
- Đổi tên cột hay trường API hiện có.

**Phản mục tiêu:**
- Chu kỳ đã mua theo quy tắc cũ bị chuyển sang tính lượt đọc.
- Hai bé cùng đọc một truyện trong ngày bị tính 2 lượt.
- Đọc lại trong cùng ngày bị tính thêm lượt.
- Truyện sự kiện được miễn, gói truyện gia đình, truyện AI hay truyện tự viết bị tính hoặc bị chặn.
- Hai request đồng thời vượt hạn mức.
- Migration ghi đè giá trị Admin đã tự đổi khác 24 / 3.

## 4. Thiết kế Backend (repo `AI_Storytelling_Backend`)

1. **Domain:**
   - `src/Core/StoryPlatform.Domain/Enums/LibraryLimitRule.cs` (mới).
   - `PaymentTransaction.LibraryLimitRule` (mặc định `NewStories`, comment XML).
   - Lưu enum theo cách bảng `payment_transactions` / repo đang lưu enum.
2. **Migration** `AddLibraryLimitRuleToPaymentTransactions`: thêm cột (giá trị mặc định cho dòng cũ là `NewStories`) và hai câu cập nhật dữ liệu ở quy tắc 9 (`migrationBuilder.Sql`, tên bảng/cột đúng như snapshot). `Down` gỡ cột và trả dữ liệu.
   - **Đây là migration được yêu cầu rõ** (theo mục Database migrations của `AGENTS.md`).
3. **Chốt quy tắc** trong `PaymentService` (chỗ đang gán `NewLibraryStoriesLimit`): gán `LibraryLimitRule = Reads` cho Reading/Creative, `NewStories` cho các gói khác.
4. **`PlanBenefitsDto`:** thêm `LibraryLimitRule` (`string`: `"NewStories"` / `"Reads"`, hằng trong DTO). `PlanBenefitService` lấy từ giao dịch của chu kỳ; Free/Creator = `"Reads"`.
5. **`IPlanUsageService` / `PlanUsageService`:**
   - Thêm `Task<int> CountLibraryReadsInPeriodAsync(int ownerUserId, DateTime periodStart, DateTime periodEnd, CancellationToken ct = default)`: số cặp khác nhau `(StoryId, ngày VN của StartedAt)` trong khung, áp quy tắc 3.
   - Thêm `Task<bool> HasCountedLibraryReadTodayAsync(int ownerUserId, int storyId, DateTime utcNow, CancellationToken ct = default)`.
   - Giữ nguyên các hàm đếm truyện mới.
6. **`ChildReadingService.EnsureWeeklyLibraryAllowanceAsync`:**
   - Rẽ nhánh theo `benefits.LibraryLimitRule`.
   - `NewStories`: giữ nguyên code hiện tại.
   - `Reads`: theo quy tắc 4, cùng thứ tự khóa. Thêm hằng `WeeklyLibraryReadLimitMessageFormat` và `CycleLibraryReadLimitMessageFormat`.
7. **`TokenQuotaService.BuildQuotaAsync`:** `NewLibraryStoriesUsed` đếm theo quy tắc của kỳ (`Reads` → `CountLibraryReadsInPeriodAsync`). Giữ tên trường và `NewLibraryStoriesThisWeek` như cũ.
8. **Quản lý tài khoản phụ huynh:**
   - `ParentLibraryStoriesDto` thêm `Rule`.
   - `ParentCycleDto` thêm `LibraryLimitRule`, lấy từ giao dịch.
   - `ParentAccountService` dùng hàm đếm theo quy tắc.
9. **Seed:**
   - `Database/Seed/37_subscription_plans.sql`: Gói Đọc `24` → `60`.
   - `Database/Seed/72_plan_settings.sql`: Free `3` → `7`.
   - `PlanSettings.FreeWeeklyNewLibraryStories` mặc định `3` → `7`.
   - Comment seed ghi rõ là lượt đọc.
10. **Tài liệu API** (`docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`): quy tắc lượt đọc, trường mới, thông báo 403 mới, ghi chú Admin.

## 5. Thiết kế Frontend (repo `AI_Storytelling_Frontend`, code ở `src/`)

1. **Type:**
   - `MyQuotaDto.benefits` thêm `libraryLimitRule?: 'NewStories' | 'Reads'`.
   - Type chi tiết phụ huynh thêm `rule` và `libraryLimitRule`.
2. **`PaymentSection.tsx`**, dòng ở khối *Gói của bạn*:
   - `Reads`: `Lượt đọc thư viện: {used}/{limit} {trong chu kỳ | trong tuần} · làm mới ngày {dd/MM/yyyy}`.
   - `NewStories` hoặc không có trường: giữ dòng `Truyện thư viện mới: …` hiện tại.
   - Không giới hạn: `Lượt đọc thư viện: không giới hạn`.
   - Hết lượt (`Reads`): `Đã dùng hết lượt đọc thư viện. Đọc lại truyện cũ cũng tính lượt.`, giữ gợi ý nâng gói.
3. **Thẻ mua gói** (`cycleBenefits`):
   - Số `n` → `` `${n} lượt đọc thư viện mỗi chu kỳ (đọc lại cũng tính)` ``.
   - `null` → `'Đọc không giới hạn thư viện công khai'`.
   - Thẻ chỉ bán giao dịch mới, nên luôn là quy tắc `Reads`.
4. **Nhãn Admin:**
   - Form tạo gói (`CreatePlanBenefitsSection.tsx`) và form sửa gói (`AdminSystem.tsx`): `Lượt đọc thư viện mỗi chu kỳ`, ghi chú thêm `Đọc lại cũng tính; mỗi truyện một lượt mỗi ngày.`
   - Form cấu hình mức Miễn phí (`PlanSettingsDialog` / `PlanFreeSections.tsx`): nhãn ô hạn mức thư viện → `Lượt đọc thư viện mỗi tuần`.
5. **`AdminParents.tsx`:**
   - Dòng hạn mức theo `rule`, giống trang phụ huynh.
   - Cột *Hạn mức đã chốt* của chu kỳ hiện `60 lượt đọc` / `24 truyện mới` / `Không giới hạn` theo `libraryLimitRule`.

## 6. Test

**Backend:** viết trước, trong các file test sẵn có: `PlanUsageServiceTests`, `ChildReadingLibraryLimitTests`, `PlanBenefitServiceTests`, `PaymentServiceTests`, `TokenQuotaServiceTests`, `ParentAccountServiceTests`.

| Tình huống | Kỳ vọng |
|---|---|
| Giao dịch Reading/Creative mới | `LibraryLimitRule == Reads`; AddOn/CreatorPack `NewStories` |
| Cùng truyện, cùng ngày VN, 2 bé, 3 phiên | 1 lượt |
| Cùng truyện, 2 ngày VN khác nhau | 2 lượt |
| 23:30 UTC ngày 14 và 01:00 UTC ngày 15 (cùng ngày VN 15) | 1 lượt |
| Phiên gói truyện gia đình / waiver sự kiện / truyện không phải thư viện | 0 lượt |
| Gói Đọc `Reads` hạn mức 60: lượt 60 qua, truyện thứ 61 (chưa đọc hôm nay) | 403 đúng thông báo chu kỳ, ngày `EndAt` theo giờ VN |
| Đã hết 60, mở lại truyện đã tính hôm nay | Cho mở |
| Đã hết 60, mở truyện đã đọc hôm qua | 403 |
| Đã hết 60, tiếp tục phiên còn mở của truyện chưa tính hôm nay | 403 |
| Miễn phí 7 lượt/tuần: lượt 8 | 403 thông báo tuần |
| Chu kỳ giao dịch cũ `NewStories` hạn mức 24 | Đọc lại không tốn lượt, thông báo cũ (test cũ giữ nguyên) |
| Chu kỳ `NewStories` hạn mức `null` | Không giới hạn |
| Gói Sáng tạo `Reads` hạn mức `null` | Không giới hạn |
| `GET /TokenQuota/me` với `Reads` | `NewLibraryStoriesUsed` = số lượt đọc; `Benefits.LibraryLimitRule == "Reads"` |
| Chi tiết phụ huynh | `LibraryStories.Rule` và `CurrentCycle.LibraryLimitRule` đúng |
| Hai request đồng thời ở lượt cuối | Chỉ một qua (giữ khóa theo tài khoản; test theo cách test khóa hiện có, nếu có) |

**Migration:** kiểm SQL bằng `dotnet ef migrations script` (không chạy lên DB). Câu `UPDATE` có điều kiện đúng giá trị cũ; `Down` đối xứng.

**Frontend:**
- `paymentSectionLibraryLimit.test.tsx`: dòng `Reads` trong chu kỳ và trong tuần, dòng `NewStories` giữ như cũ, nhắc hết lượt, thẻ gói `60 lượt đọc thư viện mỗi chu kỳ (đọc lại cũng tính)`.
- `adminPlansLibraryLimit.test.tsx`, `adminParents.test.tsx`: nhãn mới, cột hạn mức theo quy tắc.
- Test cấu hình Free (`planSettings…`): nhãn mới nếu có test kiểm nhãn.

**Lệnh:**
- Backend: `dotnet test tests/StoryPlatform.UnitTests`, `dotnet build StoryPlatform.sln`.
- Frontend: `npx vitest run tests`, `npx eslint`, `npx tsc --noEmit -p . --incremental false`.
- Test cũ không được sửa kỳ vọng. Riêng test cũ của mức Miễn phí đang dựa trên quy tắc "truyện mới" với giá trị 3 thì dừng và báo: Claude sẽ quyết định cập nhật theo quy tắc mới.

## 7. Tài liệu (Claude tự sửa sau khi code xong)

`SEP490/docs/report5/package_design.md`:
- Bảng 2.2: Miễn phí 7 lượt đọc/tuần; Gói Đọc 60 lượt đọc/chu kỳ.
- 2.3: ví dụ gia đình.
- 2.4: bỏ "Đọc lại không mất lượt", thay bằng quy tắc lượt đọc.
- 3: quy tắc lượt.
- 4: Add-on đọc đổi thành "thêm lượt đọc".
- 7.2 #6: cập nhật.

## 8. Bật trên production

Deploy Backend (migration đổi 24 → 60, 3 → 7 và thêm cột) rồi Frontend. Không cần Admin thao tác. Gia đình đang ở giữa chu kỳ cũ giữ quy tắc cũ tới hết chu kỳ. Mức Miễn phí đổi ngay sau khi deploy.

## 9. Ràng buộc

Không commit/push/branch/worktree; chủ repo tự commit. Không đổi tên cột/trường. Không đọc `appsettings.*.json`, `.env`. Giữ ràng buộc an toàn trẻ em: không lộ dữ liệu trẻ qua API.
