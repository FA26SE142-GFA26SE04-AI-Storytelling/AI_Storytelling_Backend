# Admin chỉnh tiêu chí Creator đối tác — Thiết kế

Ngày: 2026-12-08
Phạm vi: `AI_Storytelling_Backend` và `AI_Storytelling_Frontend` (một spec chung vì thay đổi đi theo cặp API ↔ dialog).
Luồng nghiệp vụ: Luồng 5, 5a (cấu hình chung) và 5g (Creator đối tác).

## 1. Lý do

Hạng Creator đối tác được xét tự động mỗi tháng theo 4 tiêu chí, tính trên cửa sổ trượt 90 ngày. Các ngưỡng đang là hằng số trong code
(`CreatorStatisticsService.cs:29-33`):

| Hằng số | Giá trị | Nghĩa |
|---|---|---|
| `PartnerWindowDays` | 90 | Số ngày của cửa sổ tính |
| `PartnerMinPublishedStories` | 10 | Số truyện đang Published tối thiểu |
| `PartnerMinCompletionRate` | 0.6m | Tỷ lệ phiên đọc hoàn thành tối thiểu |
| `PartnerMinValidReads` | 600 | Số lượt đọc hợp lệ tối thiểu |

Tiêu chí thứ tư (`no_violation_removals` = 0) là quy tắc an toàn, không phải ngưỡng kinh doanh.

Muốn đổi ngưỡng thì phải sửa code và deploy. Admin cần tự chỉnh trong dialog "Cài đặt gói dịch vụ", giống các cấu hình khác
(lượt đọc hợp lệ, hạn mức đối tác...).

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- 4 ngưỡng trên lưu trong `plan_settings` và Admin sửa được qua `PUT admin/settings` (PaymentController) cùng dialog cài đặt gói.
- Thống kê tiến độ đối tác (`GetPartnerProgressAsync`) và việc xét cấp hằng tháng đọc ngưỡng từ cấu hình.
- Giá trị mặc định giữ đúng như hiện tại (90 / 10 / 60% / 600), nên sau migration hành vi không đổi.
- Mỗi lần đổi đều có audit `PlanSettingsUpdated` với trạng thái trước/sau, có sẵn qua `PlanSettingsService`.
- Frontend không còn ghi cứng chữ "90 ngày".

**Không làm**
- Không cho chỉnh tiêu chí `no_violation_removals`. Tiêu chí này luôn bắt buộc bằng 0.
- Không đổi quy tắc lên/xuống cấp (`CreatorTierService.Decide`): đạt cả 4 thì lên; đối tác trượt 2 tháng liền thì xuống; bị gỡ vì vi phạm
  thì mất cấp ngay.
- Không xét lại Creator đã được xét trong tháng hiện tại khi Admin đổi ngưỡng.
- Không lưu ngưỡng vào từng dòng `creator_tier_evaluations`. Lịch sử ngưỡng xem qua audit log.
- Không có bảng/phiên bản tiêu chí riêng (hướng 2 đã bị loại).

**Phản mục tiêu** (làm vậy là hỏng, dù chạy được)
- Đổi ngưỡng làm đổi cấp của Creator ngay lập tức, ngoài lần xét tháng.
- Sau migration, giá trị trong DB khác mặc định hiện tại.
- Client cũ (không gửi trường mới) lưu cài đặt làm ngưỡng bị reset về 0 hoặc mặc định.
- Đổi tên `key` tiêu chí hoặc đổi kiểu `Target` của `completion_rate` (vẫn là tỷ lệ 0–1), làm Frontend/Mobile đang dùng bị vỡ.

## 3. Phương án đã chọn

Đã cân nhắc 3 hướng:
1. **Thêm 4 cột vào `plan_settings` (đã chọn).** Đúng mẫu đã dùng cho `ValidReadsPer*`: migration, DTO, validate, audit và ô nhập trong tab
   "Nhà sáng tạo".
2. Bảng riêng lưu phiên bản tiêu chí theo tháng. Bị loại: thêm entity, endpoint và màn hình riêng, trong khi `creator_tier_evaluations` đã
   lưu số liệu thật từng tháng và audit đã giữ lịch sử ngưỡng.
3. Đưa vào `appsettings`. Bị loại: Admin không tự chỉnh được.

Người dùng chọn hướng 1 (2026-12-08).

## 4. Quy tắc nghiệp vụ

### 4.1 Cột mới trong `plan_settings`

| Cột (entity `PlanSettings`) | Kiểu | Mặc định | Khoảng hợp lệ | Ghi chú |
|---|---|---|---|---|
| `PartnerWindowDays` | int | 90 | 30–365 | Số ngày cửa sổ trượt |
| `PartnerMinPublishedStories` | int | 10 | 1–1000 | |
| `PartnerMinCompletionPercent` | int | 60 | 0–100 | Lưu dạng % số nguyên; khi so sánh dùng `percent / 100m` |
| `PartnerMinValidReads` | int | 600 | 0–1 000 000 | |

- Khai báo hằng `Default*` trong `PlanSettings` (giống `DefaultValidReadsPerChildPerDay`) và hằng `Min*/Max*` trong `PlanSettingsService`.
- `PlanSettingsConfiguration`: `HasDefaultValue(...)` cho 4 cột và một check constraint `CK_plan_settings_partner_criteria` gom 4 khoảng
  trên, dựng từ các hằng của `PlanSettingsService` giống `CK_plan_settings_valid_read_limits`.
- Migration EF mới, tên gợi ý `AddPartnerCriteriaToPlanSettings`. `AddColumn` với `defaultValue` đúng bảng trên để dòng Id = 1 đang có nhận
  giá trị hiện tại. Thêm check constraint. `Down` gỡ constraint và cột.

### 4.2 API cấu hình (`PlanSettingsService`, `PlanSettingsDtos`)

- `PlanSettingsDto` thêm 4 trường cùng tên, kiểu `int` (camelCase trên JSON: `partnerWindowDays`, `partnerMinPublishedStories`,
  `partnerMinCompletionPercent`, `partnerMinValidReads`).
- `UpdatePlanSettingsRequestDto` thêm 4 trường **`int?`**. `null` hoặc bỏ trống thì giữ giá trị đang lưu (giống `ValidReadsPer*`).
- `Validate` kiểm từng trường khi có giá trị và ném `BadRequestException` với đúng các message sau:
  - `PartnerWindowDays`: `"Số ngày tính tiêu chí đối tác phải từ 30 đến 365."`
  - `PartnerMinPublishedStories`: `"Số truyện công khai tối thiểu để lên đối tác phải từ 1 đến 1000."`
  - `PartnerMinCompletionPercent`: `"Tỷ lệ đọc hết tối thiểu để lên đối tác phải từ 0 đến 100%."`
  - `PartnerMinValidReads`: `"Số lượt đọc hợp lệ tối thiểu để lên đối tác phải từ 0 đến 1.000.000."`
- `Map` thêm 4 trường. Audit trước/sau tự có vì dùng `Map`.
- Quyền giữ nguyên `Permissions.Admin.PaymentManage`.

### 4.3 Tính tiến độ (`CreatorStatisticsService`)

- Bỏ 4 hằng `Partner*`. Trong `GetPartnerProgressAsync` (bản private), đọc cấu hình **một lần mỗi lần gọi** qua `GetPlanSettingsAsync`
  (đã có, dòng ~400; trả `new PlanSettings()` khi không có provider nên các test cũ không truyền provider vẫn chạy với mặc định).
- `windowStart = today.AddDays(-settings.PartnerWindowDays)`. `windowEnd` giữ như cũ.
- Tiêu chí:
  - `published_stories`: `Target = PartnerMinPublishedStories`, `Met = current >= target`.
  - `completion_rate`: `Target = PartnerMinCompletionPercent / 100m` (vẫn là tỷ lệ 0–1), `Met = rate >= target`.
  - `valid_reads`: `Target = PartnerMinValidReads`, `Met = current >= target`.
  - `no_violation_removals`: không đổi (`Target = 0`).
- `PartnerProgressDto` thêm `public int WindowDays { get; set; }` = số ngày đã dùng để tính. Đây là trường bổ sung, không đổi trường cũ.
  Sửa comment của DTO, bỏ chữ "90 ngày" ghi cứng.

### 4.4 Thời điểm áp dụng

- Màn hình tiến độ của Creator và dialog cấp đối tác của Admin thấy ngưỡng mới ngay ở lần tải sau (provider không cache).
- Việc xét cấp dùng ngưỡng mới từ **lần xét đầu tiên chưa diễn ra**. Creator đã có dòng `creator_tier_evaluations` cho tháng hiện tại thì
  không xét lại (code hiện tại đã đảm bảo; không đổi `CreatorTierService`).
- Vì vậy trong tháng có thể có trường hợp "màn hình báo Đủ điều kiện nhưng tháng này vẫn chưa lên đối tác". Ghi chú này phải hiện trong
  dialog (mục 5.1).

## 5. Frontend (`AI_Storytelling_Frontend/src`)

### 5.1 Dialog cài đặt gói

- Kiểu `PlanSettings` (`app/types/planSettings.ts`) thêm 4 trường `number`. `UpdatePlanSettingsRequest` tự có vì là `Omit`.
- File mới `app/features/staff/plan-settings/PlanPartnerCriteriaSection.tsx`, theo mẫu `PlanValidReadSection`: mảng
  `partnerCriteriaFields` gồm `key`, `label`, `min`, `max` và `suffix`, render `PlanNumberField`. Icon `Award` (lucide). Tiêu đề
  "Tiêu chí lên nhà sáng tạo đối tác".

  | key | label | min–max | suffix |
  |---|---|---|---|
  | `partnerWindowDays` | Số ngày tính | 30–365 | ngày |
  | `partnerMinPublishedStories` | Số truyện công khai tối thiểu | 1–1000 | truyện |
  | `partnerMinCompletionPercent` | Tỷ lệ đọc hết tối thiểu | 0–100 | % |
  | `partnerMinValidReads` | Lượt đọc hợp lệ tối thiểu | 0–1000000 | lượt |

  Dòng chú thích dưới lưới: "Không có truyện bị gỡ vì vi phạm là tiêu chí bắt buộc. Ngưỡng mới áp dụng từ lần xét cấp tháng sau; nhà sáng
  tạo đã được xét trong tháng này không bị xét lại."
- `PlanSettingsDialog.tsx`: thêm 4 key vào `DraftState`, `SETTINGS_KEYS`, `toDraft` và body gửi đi (`Math.floor(Number(...))`). Thêm
  `INTEGER_RANGES` lấy từ `partnerCriteriaFields`, giống cách `validReadLimitFields` đang làm. Render section mới trong tab `creators`,
  ngay sau `PlanQuotaSections`.
- Quyết định của Claude (2026-12-08, khi viết plan): nếu API chưa trả 4 trường (Backend cũ), `toDraft` dùng mặc định 90/10/60/600
  để dialog không bị khóa nút Lưu ở các trường khác. Backend cũ sẽ bỏ qua 4 trường đó khi nhận.
- `PlanSettingsTabs.tsx`: thêm 4 key vào `keys` của tab `creators` để tab được đánh dấu lỗi/đã sửa.
- `PlanQuotaSections.tsx`: bỏ nhãn `<span className="cp-gold-badge">Chưa áp dụng</span>` của mục "Hạn mức đối tác", vì hạng đối tác đã
  hoạt động.

### 5.2 Bỏ chữ "90 ngày" ghi cứng

- Thêm `windowDays?: number` vào `PartnerProgressDto` (`app/types/backendContracts.ts` ~dòng 3378) và `PartnerProgress`
  (`app/types/creatorAdmin.ts` dòng 13). Để optional để tương thích Backend cũ (xem dưới).
- Fixture trong test cũ (ví dụ `planSettingsTabs.test.tsx` dòng ~92) cần thêm 4 trường mới vào object `PlanSettings` mẫu. Đây là bổ sung
  dữ liệu đầu vào cho đủ kiểu, không phải sửa kỳ vọng.
- `CreatorContentTab.tsx:132`: InfoTip thành `Tính trong ${windowDays} ngày gần nhất. Đạt cả 4 tiêu chí để lên hạng đối tác.`
- `CreatorPartnerTierDialog.tsx:11-16`: nhãn tiêu chí lấy số ngày từ `tier.progress.windowDays` (ví dụ đổi `CRITERIA` thành hàm nhận
  `days`). Sửa comment JSDoc dòng 22.
- Nếu `windowDays` không có (Backend cũ), hiện nhãn không kèm số ngày. Không tự điền 90.

## 6. File cần sửa

**Backend** (Codex)
- `src/Core/StoryPlatform.Domain/Entities/PlanSettings.cs`: 4 property và hằng mặc định. Sửa comment "chỉ lưu, chưa có hạng đối tác"
  ở `PartnerMonthlyAiCredits` thành đúng thực tế.
- `src/Core/StoryPlatform.Application/Features/PlanBenefits/DTOs/PlanSettingsDtos.cs`: DTO và request. Sửa comment cũ "chỉ lưu, chưa có
  hạng đối tác".
- `src/Core/StoryPlatform.Application/Features/PlanBenefits/Services/PlanSettingsService.cs`: gán, validate, map, hằng Min/Max.
- `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs`
- `src/Core/StoryPlatform.Application/Features/CreatorStatistics/DTOs/CreatorStatisticsDtos.cs`: `WindowDays`.
- `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/PlanSettingsConfiguration.cs`
- `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AddPartnerCriteriaToPlanSettings.cs` (+ `.Designer.cs`,
  `ApplicationDbContextModelSnapshot.cs`), tạo bằng `dotnet ef migrations add`.
- `Database/Seed/68_plan_settings.sql`: thêm 4 cột với giá trị mặc định vào INSERT.
- `Database/ai_storytelling_platform.dbml`: thêm 4 cột và constraint vào `plan_settings`.
- Test: `tests/StoryPlatform.UnitTests/Features/PlanBenefits/PlanSettingsServiceTests.cs`,
  `tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`.

**Frontend** (Codex)
- `app/types/planSettings.ts`, `app/types/backendContracts.ts`, `app/types/creatorAdmin.ts`
- `app/features/staff/PlanSettingsDialog.tsx`
- `app/features/staff/plan-settings/PlanPartnerCriteriaSection.tsx` (mới)
- `app/features/staff/plan-settings/PlanSettingsTabs.tsx`
- `app/features/staff/plan-settings/PlanQuotaSections.tsx`
- `app/features/staff/CreatorContentTab.tsx`, `app/features/staff/CreatorPartnerTierDialog.tsx`
- Test: `tests/unit/staff/planSettingsTabs.test.tsx`, `tests/unit/staff/creatorStatistics.test.tsx`, và test của section mới nếu cần
  (`tests/unit/staff/planPartnerCriteriaSection.test.tsx`).

**Tài liệu** (Claude)
- `docs/API_FRONTEND_ACTOR_FLOWS.md` dòng ~2516: mô tả `partnerProgress` hiện đã sai (`valid_reads ≥200`, "tier hiện luôn Creator",
  "chưa nâng hạng"). Cập nhật theo cấu hình mới và thêm `windowDays`.
- Mô tả `GET/PUT admin/settings` nếu có mục tương ứng: thêm 4 trường.

## 7. Trường hợp biên

- DB chưa có dòng `plan_settings`: `PlanSettingsProvider` trả `new PlanSettings()`, nên dùng mặc định 90/10/60/600.
- Request không gửi 4 trường (client cũ): giữ giá trị đang lưu. Không về 0, không về mặc định.
- Biên: 30 và 365 ngày; 1 và 1000 truyện; 0% và 100%; 0 và 1 000 000 lượt đều lưu được. 29, 366, 0 truyện, 1001, -1%, 101%, -1 lượt,
  1 000 001 đều bị từ chối với đúng message.
- `PartnerMinCompletionPercent = 0`: Creator không có phiên đọc nào (`rate = 0`) vẫn đạt tiêu chí này (`0 >= 0`). Đây là kết quả chủ ý
  khi Admin tắt tiêu chí.
- `PartnerMinValidReads = 0`: tiêu chí luôn đạt.
- `PartnerMinCompletionPercent = 100`: chỉ đạt khi mọi phiên đọc đều Completed và có ít nhất 1 phiên.
- Rút cửa sổ từ 90 xuống 30 ngày: phiên đọc và lượt đọc hợp lệ cũ hơn 30 ngày không còn được tính. Truyện bị gỡ vì vi phạm 31–90 ngày trước
  cũng không còn chặn. Đây là hành vi đúng theo nghĩa "cửa sổ tính".
- Admin đổi ngưỡng giữa tháng: Creator đã xét tháng này giữ kết quả. Creator chưa xét (ví dụ tài khoản mới vào xét qua `EnsureEvaluatedAsync`)
  xét theo ngưỡng mới.
- Ghi audit: before/after có 4 trường mới, không cần thêm action mới.

## 8. Test cần viết (viết trước, chạy cho thấy fail)

**`PlanSettingsServiceTests`**
1. `Get_ReturnsDefaults` / `Get_NoRow_ReturnsDefaults`: thêm kiểm 90/10/60/600.
2. `Update_PartnerCriteria_AreSavedAuditedAndReturned`: gửi 30/3/50/100, nhận lại đúng; audit after có các giá trị đó.
3. `Update_PartnerCriteriaOmitted_KeepsStoredValues`: lưu 45/5/70/300, gửi lại request null cho 4 trường, giá trị giữ nguyên.
4. `Update_PartnerCriterionOutOfRange_Throws` (Theory): mỗi biên sai ở mục 7 ra đúng message.
5. `Update_PartnerCriterionAtBoundary_Saves` (Theory): các biên đúng.

**`CreatorStatisticsServiceTests`** (dùng `settings` provider như các test tại dòng ~262)
6. Mặc định không truyền provider: `Target` vẫn là 10 / 0.6 / 600 và `WindowDays = 90` (bảo vệ hành vi cũ).
7. Ngưỡng hạ thấp (ví dụ `PartnerMinPublishedStories = 1`, `PartnerMinValidReads = 1`, `PartnerMinCompletionPercent = 0`): Creator có
   1 truyện Published và 1 lượt đọc hợp lệ thì `IsEligible = true`, còn với mặc định thì `false`.
8. `PartnerMinCompletionPercent = 50`: `Target` của `completion_rate` = `0.5m`. Tỷ lệ 0.5 thì `Met = true`, 0.49 thì `false`.
9. `PartnerWindowDays = 30`: phiên đọc / lượt đọc hợp lệ 40 ngày trước không được tính, 20 ngày trước được tính. `WindowDays = 30`.
   `WindowStart = today - 30`.

**Frontend (Vitest)**
10. Tab Nhà sáng tạo hiện 4 ô mới với giá trị từ API. Nhập 29 vào "Số ngày tính" thì tab bị đánh dấu lỗi và ẩn nút Lưu. Nhập giá trị hợp lệ
    thì body PUT chứa 4 trường mới.
11. Mục "Hạn mức đối tác" không còn chữ "Chưa áp dụng".
12. `CreatorContentTab` với `windowDays = 30` hiện "Tính trong 30 ngày gần nhất".

Không sửa kỳ vọng test cũ để cho pass. Test cũ nào hỏng thì dừng và báo.

## 9. Lệnh kiểm chứng

Backend (`AI_Storytelling_Backend`):
```
dotnet build
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~PlanSettingsServiceTests|FullyQualifiedName~CreatorStatisticsServiceTests|FullyQualifiedName~CreatorTierServiceTests|FullyQualifiedName~AdminStatistics"
dotnet test tests/StoryPlatform.UnitTests
```
Frontend (`AI_Storytelling_Frontend/src`):
```
npm test
npm run lint
npm run build
```

## 10. Ràng buộc

- Không đổi `key` tiêu chí, kiểu `Target` hay quy tắc `Decide`.
- Không đổi quyền của endpoint cài đặt.
- Migration chỉ thêm cột và constraint, không đụng dữ liệu khác. Giá trị mặc định phải bằng hằng số cũ.
- Deploy Backend trước Frontend. Frontend gửi 4 trường mới tới Backend cũ thì Backend cũ bỏ qua (không lỗi). Backend mới nhận request từ
  Frontend cũ thì giữ giá trị (mục 4.2).
- Frontend: chỉ dùng biến màu trong `styles/tokens.css` và thang cỡ chữ `--fs-*`, toàn bộ chữ tiếng Việt, import qua alias `@/app/...`.
- Không commit/push. Không đọc hoặc in `appsettings.*.json` / `.env`.

## 11. Để lại cho người code

- Tên migration và timestamp.
- Cách tổ chức Theory/InlineData trong test, miễn phủ đủ mục 8.
- Trong `CreatorPartnerTierDialog`, cách đưa số ngày vào nhãn (hàm hay template string).
