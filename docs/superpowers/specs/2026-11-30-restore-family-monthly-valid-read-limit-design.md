# Khôi phục giới hạn "số lượt mỗi gia đình / tháng" do Admin cấu hình — thiết kế

Ngày: 2026-11-30 · Trạng thái: đã triển khai (Codex), Claude đã review và chạy test; chờ chủ repo commit

Liên quan:
- `2026-11-30-remove-family-monthly-valid-read-limit-design.md` — đã triển khai ở PR 243 (Backend, commit `909ee96e`) và PR 107 (Frontend, commit `bd4c07d`), đã merge và deploy. Spec này đảo ngược phần code của hai thay đổi đó.
- `2026-11-29-valid-read-repeat-and-admin-limits-design.md` (gọi tắt là "spec 11-29") — định nghĩa lượt hợp lệ gốc.

## 1. Vì sao cần sửa

Người dùng muốn mọi ngưỡng số dùng để xác định lượt đọc hợp lệ đều do Admin chỉnh, không viết cứng và không bị xóa khỏi hệ thống. Giới hạn gia đình là cách chặn gian lận với Gói Sáng tạo. Giữ nó như một ô cấu hình cho phép Admin nới ra (khi muốn luật đơn giản) hoặc siết lại (khi thấy gian lận) mà không phải sửa code.

Phân tích nghiệp vụ dẫn tới mặc định mới **200**:
- Gia đình 4 bé đọc thật, mỗi bé 1–2 truyện mỗi ngày, có khoảng 120–240 lượt mỗi tháng. Mức 60 cũ làm các gia đình này mất lượt từ giữa tháng.
- Mỗi lượt ước tính đáng khoảng 380 đ. Gói Sáng tạo giá 99.000 đ hòa vốn ở khoảng 260 lượt. Mức 200 vẫn làm gian lận lỗ.

## 2. Mục tiêu, không làm, phản mục tiêu

**Mục tiêu**
- Thêm lại cấu hình `ValidReadsPerFamilyPerMonth`: mặc định **200**, khoảng **1–3000**.
- Phép tính lượt hợp lệ áp lại giới hạn gia đình **đúng như trước PR 243**.
- Admin thấy lại ô thứ 4. Câu giải thích ở tab Thu nhập có lại vế về gia đình.

**Không làm**
- Không thêm nút bật/tắt cho các quy tắc cố định: đọc hết, gói trả phí, không tính con của Creator, truyện vi phạm, truyện đang xuất bản.
- Không đổi các ngưỡng xét Creator đối tác (600 lượt, 90 ngày, 10 truyện, 60%).
- Không sửa hay xóa migration đã có. Không tính lại kỳ đã chốt.

**Phản mục tiêu**
- Xóa hoặc sửa migration `20261202110000_RemoveFamilyMonthlyValidReadLimit` đã chạy trên production.
- Frontend mới đọc thiếu trường, hiện "undefined" hoặc chặn Admin lưu cấu hình, trong lúc deploy.
- Chốt kỳ giữa tháng tính hạn mức gia đình hai lần.
- Dashboard Creator, thống kê Admin và số tiền khi chốt kỳ lệch nhau.

## 3. Phương án

| Phương án | Ưu | Nhược | Kết luận |
|---|---|---|---|
| A. `git revert` PR 243 | Nhanh | Xóa file migration đã chạy trên production, làm lệch lịch sử migration | Loại |
| **B. Đảo ngược phần code bằng tay và thêm migration mới để thêm lại cột** | Lịch sử migration nhất quán | Thêm một migration | **Chọn** |

## 4. Quy tắc nghiệp vụ sau khi sửa

Định nghĩa lượt hợp lệ trở lại đúng spec 11-29 mục 4.1, gồm cả điều 8:

8. Sau hai giới hạn theo trẻ, mỗi tài khoản phụ huynh (`ChildProfile.OwnerUserId`) được tính tối đa `ValidReadsPerFamilyPerMonth` lượt mỗi tháng dương lịch theo giờ Việt Nam, gộp mọi hồ sơ trẻ và mọi truyện.
   - Giữ các lượt sớm nhất, xếp theo `CompletedAt`, rồi `StoryId`, rồi `ChildProfileId`.
   - Khi chốt giữa tháng, các lượt từ đầu tháng vẫn trừ vào hạn mức.

**Cách hiện thực.** Khôi phục đúng code của `GetValidReadsAsync` trước commit `909ee96e`. Có thể xem bằng `git show 909ee96e^:src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs`. Cụ thể:
- Cửa sổ đọc dữ liệu trở lại `VietnamTime.StartOfMonthUtc(from)`. Dùng cửa sổ này cả trong `WasPublishedAt`.
- Record `ValidRead` có lại `OwnerUserId`.
- Thêm lại bước `GroupBy((OwnerUserId, Month))` với `Take(settings.ValidReadsPerFamilyPerMonth)`, đặt sau bước (trẻ, ngày).
- Comment XML và comment trong code trở lại nội dung có giới hạn gia đình.

Giữ nguyên mọi phần khác đã có trên `main`: luật đọc hết, sửa `ToList` cho EF, giới hạn theo trẻ.

## 5. File cần sửa

### Backend (`AI_Storytelling_Backend`)

Trừ migration, phần còn lại đảo ngược đúng commit `909ee96e`, chỉ khác giá trị mặc định là **200** thay vì 60.

| File | Thay đổi |
|---|---|
| `src/Core/StoryPlatform.Domain/Entities/PlanSettings.cs` | Thêm lại `DefaultValidReadsPerFamilyPerMonth = 200` và thuộc tính `ValidReadsPerFamilyPerMonth` |
| `src/Core/StoryPlatform.Application/Features/PlanBenefits/DTOs/PlanSettingsDtos.cs` | Thêm lại `int` ở DTO đọc và `int?` ở request (null thì giữ giá trị cũ) |
| `src/Core/StoryPlatform.Application/Features/PlanBenefits/Services/PlanSettingsService.cs` | Thêm lại gán `?? settings.X`, validate với thông báo `"Số lượt mỗi gia đình mỗi tháng phải từ 1 đến 3000."`, map, `MaxValidReadsPerFamilyPerMonth = 3000`, `DefaultValidReadsPerFamilyPerMonth` |
| `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/PlanSettingsConfiguration.cs` | Thêm lại `HasDefaultValue`. Check constraint `CK_plan_settings_valid_read_limits` có lại vế `"ValidReadsPerFamilyPerMonth" BETWEEN 1 AND 3000` |
| `src/Core/StoryPlatform.Infrastructure/Migrations/20261202120000_AddFamilyMonthlyValidReadLimit.cs` (+ `.Designer.cs`, snapshot) | **Mới.** Timestamp lớn hơn `20261202110000` (migration mới nhất trên `main`). `Up`: drop constraint → add cột `integer NOT NULL DEFAULT 200` → add constraint có ba vế. `Down`: drop constraint → drop cột → add constraint hai vế. Bỏ `UpdateData` thừa nếu EF sinh. |
| `Database/Seed/72_plan_settings.sql` | Thêm lại cột với giá trị `200` |
| `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs` | Như mục 4; `GetRevenueAsync` trả lại trường này |
| `src/Core/StoryPlatform.Application/Features/CreatorStatistics/DTOs/CreatorStatisticsDtos.cs` | Thêm lại `ValidReadsPerFamilyPerMonth` vào `CreatorRevenueStatisticsDto` |

### Frontend (`AI_Storytelling_Frontend/src`)

Đảo ngược đúng commit `bd4c07d`. Xem bằng `git show bd4c07d`.

| File | Thay đổi |
|---|---|
| `app/types/planSettings.ts`, `app/types/backendContracts.ts` | Thêm lại `validReadsPerFamilyPerMonth` |
| `app/features/staff/plan-settings/PlanValidReadSection.tsx` | Thêm lại ô "Số lượt mỗi gia đình / tháng", tối đa 3000 |
| `app/features/staff/PlanSettingsDialog.tsx` | Thêm lại vào `DraftState`, `SETTINGS_KEYS`, `toDraft`, body |
| `app/features/staff/CreatorIncomeTab.tsx` | Câu giải thích: "… Mỗi trẻ tối đa {M} lượt mỗi truyện mỗi ngày và {K} lượt mỗi ngày, mỗi gia đình tối đa {F} lượt mỗi tháng. Quỹ nhà sáng tạo …" |

Giao diện sau khi sửa:

```
┌ Lượt đọc hợp lệ cho nhà sáng tạo ─────────────────────────┐
│ Thời gian đọc tối thiểu (giây) * (1–3600)       [  60 ] giây │
│ Số lượt mỗi truyện / trẻ / ngày * (1–10)         [   3 ] lượt │
│ Số lượt mỗi trẻ / ngày * (1–100)                 [  10 ] lượt │
│ Số lượt mỗi gia đình / tháng * (1–3000)          [ 200 ] lượt │
│ Chỉ tính lượt đọc hết truyện. Đổi số áp dụng cho kỳ chưa chốt. │
└─────────────────────────────────────────────────────────────────┘
```

## 6. Tương thích khi deploy

- **Deploy Backend trước, Frontend sau.**
- Frontend đang chạy (bản PR 107) không gửi trường này. Backend mới nhận null thì giữ giá trị đang lưu. Không lỗi.
- Frontend mới cần đọc trường này từ API. Nếu Frontend lên trước, ô sẽ trống và Admin không lưu được.
- Ngay khi migration chạy, dòng cấu hình trên production nhận giá trị **200**. Kỳ đang mở được tính lại theo giới hạn này. Kỳ đã chốt không đổi.

## 7. Test

Viết hoặc khôi phục test trước, chạy cho thấy fail (hoặc không biên dịch được), rồi mới sửa code.

### Backend unit — `CreatorStatisticsServiceTests.cs`

| Test | Xử lý |
|---|---|
| `ValidRead_NoFamilyMonthlyLimit_AcrossChildrenAndStories` (thêm ở PR 243) | Xóa. Khôi phục lại `ValidRead_AtMostSixtyPerFamilyPerMonth_AcrossChildrenAndStories` từ `909ee96e^`. |
| Các test đã xóa ở PR 243: `ValidRead_PerFamilyMonthlyLimit_FollowsAdminSetting`, `ValidRead_FamilyCap_IsPerFamily`, `ValidRead_FamilyCap_ResetsEachVietnamMonth`, `ValidRead_FamilyCap_UtcWindowAndVietnamMonthBoundary`, `ValidRead_FamilyCap_HoldsWhenTheMonthIsClosedInTwoPeriods`, `ValidRead_FamilyCap_DoesNotDiluteOtherCreators` | Khôi phục nguyên văn từ `909ee96e^`. Vì mặc định nay là 200, các test kỳ vọng con số 60 phải **dựng service với cấu hình `ValidReadsPerFamilyPerMonth = 60`** (qua helper `WithValidReadLimits(perFamily: 60)` hoặc `PlanSettingsProvider`). Giữ nguyên kỳ vọng gốc. |
| Các test thêm ở PR 243: `ValidRead_PerChildDailyLimit_UtcWindowAndVietnamDayBoundary`, `ValidRead_MonthClosedInTwoPeriods_CountsEachReadOnce`, `ValidRead_FourChildren_EachCappedAtPerChildDailyLimit` | Giữ nguyên. Các test này dưới mức 200 nên kỳ vọng không đổi. |
| `Revenue_ExposesValidReadLimits` và helper `WithValidReadLimits` | Khôi phục tham số `perFamily` và assert JSON có `validReadsPerFamilyPerMonth` (ví dụ 50). Bỏ assert "không có trường". |
| Mới: `ValidRead_DefaultFamilyLimitIs200` | Gia đình trả phí có 4 bé, mỗi bé đọc hết 2 truyện khác nhau mỗi ngày từ 1/11 tới 30/11 (240 lượt, dưới giới hạn theo trẻ), cấu hình mặc định. Kỳ vọng **200**. |

### Backend unit — `PlanSettingsServiceTests.cs`

- Khôi phục tham số và case `perFamily` của `Update_ValidReadLimitOutOfRange_Throws` (0 và 3001), `Update_ValidReadLimitAtBoundary_Saves` (1 và 3000), các helper, và phần gửi/kiểm giá trị 50 trong `Update_ValidReadLimits_AreSavedAndReturned`, `Update_ValidReadLimitsOmitted_KeepsStoredValues`.
- `Get_ReturnsDefaults`: assert mặc định **200**.
- Xóa `Dto_DoesNotExposeFamilyMonthlyLimit` (thêm ở PR 243).

### Backend integration — `tests/StoryPlatform.IntegrationTests/Api/PlanBenefitsApiTests.cs`

Phần thêm ở PR 243 trong `AdminChangesFundRate_RevenueReflectsIt` gửi `validReadsPerFamilyPerMonth: 5` và kiểm response không có trường này. Đổi thành: response trả `validReadsPerFamilyPerMonth == 5`. Thêm một request **không** có trường này và kiểm giá trị vẫn là 5, mô phỏng Frontend cũ.

### Frontend

Đảo ngược phần test của `bd4c07d`:
- `adminPlansLibraryLimit.test.tsx`: mục có lại 4 ô; body gửi đi có `validReadsPerFamilyPerMonth`.
- `planSettingsContracts.test.ts`: fixture có lại trường.
- `creatorStatistics.test.tsx`:
  - fixture mặc định có `validReadsPerFamilyPerMonth: 200`;
  - assert câu giải thích chứa `'mỗi gia đình tối đa 200 lượt mỗi tháng'`;
  - test 4/7/50 chứa `'tối đa 50 lượt mỗi tháng'`.

### Lệnh chạy

```
# Backend
dotnet build StoryPlatform.sln
dotnet test tests/StoryPlatform.UnitTests
dotnet test tests/StoryPlatform.IntegrationTests
dotnet ef migrations script 20261202110000_RemoveFamilyMonthlyValidReadLimit 20261202120000_AddFamilyMonthlyValidReadLimit --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api --no-build

# Frontend (AI_Storytelling_Frontend/src)
npm test
npm run build
```

Script migration phải có đúng ba lệnh trên `plan_settings`: `DROP CONSTRAINT`, `ADD "ValidReadsPerFamilyPerMonth" integer NOT NULL DEFAULT 200`, `ADD CONSTRAINT` ba vế.

`tests/unit/services/coreCompletion.test.ts` ở Frontend đang fail sẵn trên `main` (manifest thiếu 7 endpoint roadmap). Lỗi này ngoài phạm vi, không sửa.

## 8. Tài liệu cần cập nhật (Claude viết sau khi code xong)

- `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`:
  - mục 7.2: thêm lại dòng `validReadsPerFamilyPerMonth` (mặc định 200);
  - mục 7.3: điều 8 trở lại nội dung có giới hạn gia đình, mặc định 200;
  - mục 10.2: thêm lại dòng cấu hình.
- `../docs/report5/package_design.md` mục 5.2: điều 8 có lại giới hạn gia đình (mặc định 200, Admin cấu hình được) và câu tổng kết cuối mục.
- Spec "remove" ngày 11-30: thêm một dòng trạng thái ghi rằng đã bị đảo ngược bởi spec này.

## 9. Ràng buộc khi triển khai

- Nhánh `feat/restore-family-monthly-limit` đã tạo từ `main` mới nhất ở cả hai repo. Codex không tạo branch, không commit, không push.
- Chỉ sửa file ở mục 5 và test ở mục 7. Không sửa migration đã có. Không áp migration lên DB nào.
- Không đọc `appsettings.*.json`, `.env`, connection string.
