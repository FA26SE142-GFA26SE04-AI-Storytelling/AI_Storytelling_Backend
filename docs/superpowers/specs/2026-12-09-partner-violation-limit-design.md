# Admin chỉnh số truyện bị gỡ vì vi phạm tối đa của tiêu chí Creator đối tác — Thiết kế

Ngày: 2026-12-09
Phạm vi: `AI_Storytelling_Backend` và `AI_Storytelling_Frontend` (một spec chung vì API và dialog đi theo cặp).
Nối tiếp: `docs/superpowers/specs/2026-12-08-partner-criteria-settings-design.md`. Spec đó ghi "không cho chỉnh `no_violation_removals`".
Ngày 2026-12-09 người dùng đổi quyết định: Admin được chỉnh ngưỡng này.

## 1. Lý do

Hạng Creator đối tác xét theo 4 tiêu chí trong cửa sổ `PartnerWindowDays` ngày. Ba ngưỡng đầu Admin đã chỉnh được. Tiêu chí thứ tư,
`no_violation_removals`, đang cố định: số truyện bị gỡ vì vi phạm trong cửa sổ phải bằng 0
(`CreatorStatisticsService.GetPartnerProgressAsync`, `Target = 0`). Ngoài ra `CreatorTierService.HandleAsync` cho Creator đối tác mất hạng
ngay khi có **một** truyện bị gỡ vì vi phạm.

Người dùng muốn Admin tự đặt số truyện bị gỡ vì vi phạm tối đa, và chọn: **việc mất hạng ngay cũng theo ngưỡng này**.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Thêm cột `PartnerMaxViolationRemovals` vào `plan_settings`, Admin sửa qua `PUT /api/v1/Payment/admin/settings` và dialog "Cài đặt gói
  dịch vụ", tab "Nhà sáng tạo", mục "Tiêu chí lên nhà sáng tạo đối tác".
- Tiêu chí `no_violation_removals`: đạt khi số truyện bị gỡ vì vi phạm trong cửa sổ **≤** ngưỡng.
- Mất hạng ngay: Creator đối tác chỉ mất hạng ngay khi số truyện bị gỡ vì vi phạm trong cửa sổ, tính cả truyện vừa bị gỡ, **>** ngưỡng.
- Mặc định 0, nên sau migration hành vi giữ nguyên như hiện nay.

**Không làm**
- Không đổi cách xác định "bị gỡ vì vi phạm": `ArchivedAt` trong cửa sổ và `ArchivedReason` khác null và khác `SupervisorPreference`.
- Không đổi việc gỡ truyện, khóa truyện, hay bất kỳ bước kiểm duyệt nào. Truyện vi phạm vẫn bị gỡ khỏi trẻ như cũ; ngưỡng này chỉ ảnh
  hưởng hạng của Creator.
- Không đổi `CreatorTierService.Decide` (lên/xuống cấp hằng tháng).
- Không xét lại Creator đã có dòng `creator_tier_evaluations` cho tháng hiện tại.
- Không đổi `key` của tiêu chí (`no_violation_removals`) và kiểu `Current`/`Target`.

**Phản mục tiêu**
- Ngưỡng 0 mà hành vi khác hiện nay (đạt khi 0 truyện, mất hạng ngay khi bị gỡ 1 truyện).
- Client cũ không gửi trường mới làm ngưỡng bị đặt lại.
- Đếm thiếu truyện vừa bị gỡ khi xét mất hạng ngay (truyện có thể chưa được lưu xuống DB lúc handler chạy).

## 3. Phương án đã chọn

Thêm 1 cột vào `plan_settings`, theo đúng mẫu 4 cột `Partner*` của ngày 2026-12-08. Đã loại: để ngưỡng ở `appsettings` (Admin không tự chỉnh
được).

Về mất hạng ngay, người dùng chọn "theo ngưỡng" (2026-12-09). Phương án bị loại: luôn mất hạng ngay khi bị gỡ 1 truyện, ngưỡng chỉ dùng
khi xét lên hạng.

## 4. Quy tắc nghiệp vụ

### 4.1 Cột mới

| Cột (`PlanSettings`) | Kiểu | Mặc định | Khoảng hợp lệ |
|---|---|---|---|
| `PartnerMaxViolationRemovals` | int | 0 | 0–50 |

- Hằng `DefaultPartnerMaxViolationRemovals = 0` trong `PlanSettings`; hằng `MinPartnerMaxViolationRemovals = 0`,
  `MaxPartnerMaxViolationRemovals = 50` trong `PlanSettingsService`.
- `PlanSettingsConfiguration`: `HasDefaultValue(PlanSettings.DefaultPartnerMaxViolationRemovals)` (không cần `HasSentinel` vì mặc định là 0,
  trùng giá trị mặc định của `int`). Thêm điều kiện
  `"PartnerMaxViolationRemovals" BETWEEN 0 AND 50` vào check constraint `CK_plan_settings_partner_criteria` (dựng từ hằng của
  `PlanSettingsService`).
- Migration EF mới `AddPartnerMaxViolationRemovalsToPlanSettings`: `AddColumn` `defaultValue: 0`; gỡ rồi tạo lại
  `CK_plan_settings_partner_criteria` với điều kiện mới. `Down` đảo ngược.
- Seed `Database/Seed/68_plan_settings.sql`: thêm cột `"PartnerMaxViolationRemovals"` với giá trị 0. `Database/ai_storytelling_platform.dbml`:
  thêm cột.

### 4.2 API cấu hình

- `PlanSettingsDto`: `int PartnerMaxViolationRemovals` (JSON `partnerMaxViolationRemovals`).
- `UpdatePlanSettingsRequestDto`: `int? PartnerMaxViolationRemovals`; `null` thì giữ giá trị đang lưu.
- `Validate`: ngoài khoảng thì `BadRequestException("Số truyện bị gỡ vì vi phạm tối đa để lên đối tác phải từ 0 đến 50.")`.
- `Map` thêm trường; audit `PlanSettingsUpdated` tự có trước/sau.

### 4.3 Tiến độ (`CreatorStatisticsService.GetPartnerProgressAsync`)

- Cách đếm `violationRemovals` giữ nguyên.
- Tiêu chí: `Key = "no_violation_removals"`, `Current = violationRemovals`, `Target = settings.PartnerMaxViolationRemovals`,
  `Met = violationRemovals <= settings.PartnerMaxViolationRemovals`.

### 4.4 Mất hạng ngay (`CreatorTierService.HandleAsync`)

Giữ các điều kiện bỏ qua hiện có (truyện không phải `StoryScope.Creator`, lý do `SupervisorPreference`, tác giả không phải đối tác). Thêm:
1. Đọc cấu hình bằng cùng cách `CreatorStatisticsService` đọc (provider/`GetPlanSettingsAsync`; không có thì `new PlanSettings()`).
2. Cửa sổ giống tiến độ: `today = context.Now.Date (UTC)`, `windowStart = today.AddDays(-PartnerWindowDays)`, `windowEnd = today.AddDays(1)`.
3. Đếm từ DB các truyện của tác giả có `ArchivedAt` trong `[windowStart, windowEnd)` và `ArchivedReason` khác null, khác
   `SupervisorPreference`, **trừ** `context.Story.Id`; cộng thêm 1 cho truyện đang xử lý.
4. Chỉ gọi `DemoteAsync(..., "CreatorPartnerLostByViolation", ...)` khi tổng **> `PartnerMaxViolationRemovals`**. Nếu không vượt, không đổi
   hạng; ghi audit `CreatorPartnerViolationWithinLimit` (entity `UserAccount`, id tác giả) với `storyId`, `reason`, `violationRemovals`,
   `limit` để Admin truy vết.
5. Lý do và audit của nhánh mất hạng giữ nguyên.

Với ngưỡng 0: bước 3 luôn ≥ 1 > 0 nên luôn mất hạng, đúng hành vi cũ.

### 4.5 Thời điểm áp dụng

- Tiến độ trên màn Creator và dialog Admin thấy ngưỡng mới ở lần tải sau.
- Xét cấp hằng tháng: từ lần xét chưa diễn ra.
- Mất hạng ngay: từ lần gỡ truyện tiếp theo. Không xét lại những lần gỡ trước khi đổi ngưỡng.

## 5. Frontend (`AI_Storytelling_Frontend/src`)

### 5.1 Dialog cài đặt gói
- `app/types/planSettings.ts`: thêm `partnerMaxViolationRemovals: number`.
- `PlanPartnerCriteriaSection.tsx`: thêm vào `partnerCriteriaFields`
  `{ key: "partnerMaxViolationRemovals", label: "Số truyện bị gỡ vì vi phạm tối đa", min: 0, max: 50, suffix: "truyện" }`.
  Đổi dòng chú thích thành: "Nhà sáng tạo có số truyện bị gỡ vì vi phạm trong số ngày tính vượt mức tối đa sẽ không lên đối tác; nếu đang là
  đối tác thì mất hạng ngay khi vượt. Ngưỡng mới áp dụng từ lần xét cấp tháng sau; nhà sáng tạo đã được xét trong tháng này không bị xét
  lại."
- `PlanSettingsDialog.tsx`, `PlanSettingsTabs.tsx`: nối trường mới như 4 trường `partner*` (DraftState, SETTINGS_KEYS, toDraft, body,
  INTEGER_RANGES, keys của tab `creators`). API cũ chưa trả trường thì `toDraft` dùng 0.

### 5.2 Hiển thị tiêu chí
- `CreatorContentTab.tsx` (màn của Creator):
  - Nhãn: `target` bằng 0 → "Không bị gỡ vì vi phạm"; lớn hơn 0 → `Bị gỡ vì vi phạm tối đa ${target} truyện`.
  - Giá trị: `target` bằng 0 giữ như cũ ("Không có" / "`n` truyện"); lớn hơn 0 → `${current}/${target} truyện`.
  - Phần trăm thanh tiến độ giữ `met ? 100 : 0`.
- `CreatorPartnerTierDialog.tsx`: đã hiện `current / tối đa target`, không đổi.

## 6. File cần sửa

**Backend (Codex, Task 1)**
- `src/Core/StoryPlatform.Domain/Entities/PlanSettings.cs`
- `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/PlanSettingsConfiguration.cs`
- `src/Core/StoryPlatform.Infrastructure/Migrations/<ts>_AddPartnerMaxViolationRemovalsToPlanSettings.cs` + `.Designer.cs`, snapshot
- `src/Core/StoryPlatform.Application/Features/PlanBenefits/DTOs/PlanSettingsDtos.cs`
- `src/Core/StoryPlatform.Application/Features/PlanBenefits/Services/PlanSettingsService.cs`
- `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs`
- `src/Core/StoryPlatform.Application/Features/CreatorTiers/Services/CreatorTierService.cs`
- `Database/Seed/68_plan_settings.sql`, `Database/ai_storytelling_platform.dbml`
- Test: `PlanSettingsServiceTests.cs`, `CreatorStatisticsServiceTests.cs`, `CreatorTierServiceTests.cs`

**Frontend (Codex, Task 2)**
- `app/types/planSettings.ts`, `app/features/staff/plan-settings/PlanPartnerCriteriaSection.tsx`, `PlanSettingsDialog.tsx`,
  `PlanSettingsTabs.tsx`, `app/features/staff/CreatorContentTab.tsx`
- Test: file test dialog cài đặt gói và `tests/unit/staff/creatorStatistics.test.tsx` (hoặc file test của `CreatorContentTab`). Fixture
  `PlanSettings` cũ được thêm trường mới cho đủ kiểu; không sửa kỳ vọng.

**Tài liệu (Claude, Task 3)**
- `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md` (bảng `admin/settings`), `docs/API_FRONTEND_ACTOR_FLOWS.md` nếu có mô tả tiêu chí đối tác,
  `D:\University\Term9\SEP490\docs\report5\package_design.md` nếu có nhắc tiêu chí vi phạm.

## 7. Test cần viết

**Backend**
- `PlanSettingsServiceTests`:
  - Mặc định `PartnerMaxViolationRemovals = 0`.
  - Cập nhật 2 → lưu 2, audit có trước/sau.
  - Gửi null → giữ giá trị cũ.
  - Gửi -1 và 51 → `BadRequestException` với đúng message ở 4.2.
- `CreatorStatisticsServiceTests` (tiến độ đối tác):
  - Ngưỡng 0, 1 truyện bị gỡ vì vi phạm trong cửa sổ → `Met = false`, `Target = 0` (giữ hành vi cũ).
  - Ngưỡng 2, 2 truyện → `Current = 2`, `Target = 2`, `Met = true`.
  - Ngưỡng 2, 3 truyện → `Met = false`.
  - Truyện gỡ vì `SupervisorPreference` không tính.
- `CreatorTierServiceTests` (`HandleAsync`):
  - Ngưỡng 0, đối tác bị gỡ 1 truyện → mất hạng, audit `CreatorPartnerLostByViolation` (giữ hành vi cũ).
  - Ngưỡng 2, đối tác có 1 truyện đã gỡ trong cửa sổ, gỡ thêm truyện thứ 2 → vẫn là đối tác, có audit `CreatorPartnerViolationWithinLimit`.
  - Ngưỡng 2, đã có 2 truyện gỡ trong cửa sổ, gỡ thêm truyện thứ 3 → mất hạng.
  - Ngưỡng 1, truyện đã gỡ nằm ngoài cửa sổ (cũ hơn `PartnerWindowDays`) không tính: gỡ 1 truyện mới → vẫn là đối tác.
  - Truyện đang xử lý chưa được lưu xuống DB vẫn được tính đúng 1 lần.

**Frontend**
- Dialog: hiện ô "Số truyện bị gỡ vì vi phạm tối đa", gửi `partnerMaxViolationRemovals` trong body; nhập 51 thì báo lỗi khoảng và không
  lưu.
- `CreatorContentTab`: `target = 0` hiện "Không bị gỡ vì vi phạm"; `target = 2, current = 1` hiện "Bị gỡ vì vi phạm tối đa 2 truyện" và
  "1/2 truyện".

## 8. Ràng buộc
- Ràng buộc an toàn trẻ em giữ nguyên: ngưỡng chỉ ảnh hưởng hạng Creator, không làm truyện vi phạm còn hiển thị cho trẻ.
- Không đọc, in hoặc chép `appsettings.*.json`, `.env`, connection string. Không chạy migration lên database thật. Không commit, push.
