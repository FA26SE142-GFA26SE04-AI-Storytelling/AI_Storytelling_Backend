# Bỏ giới hạn "số lượt mỗi gia đình / tháng" của lượt đọc hợp lệ — thiết kế

Ngày: 2026-11-30 · Trạng thái: đã triển khai (PR 243), **sau đó bị đảo ngược** bởi `2026-11-30-restore-family-monthly-valid-read-limit-design.md` (giới hạn gia đình được khôi phục, mặc định 200).

Nối tiếp:
- `2026-11-29-valid-read-repeat-and-admin-limits-design.md` (gọi tắt là "spec 11-29").
- `2026-11-28-family-valid-read-cap-design.md` (nơi đưa ra giới hạn gia đình).

## 1. Vì sao cần sửa

Người dùng muốn luật lượt đọc hợp lệ chỉ tính theo **từng bé**, để Creator dễ hiểu. Giới hạn "mỗi gia đình / tháng" (mặc định 60) bị xóa khỏi code, API, DB và màn hình Admin. Luật còn lại:

> Một lượt được tính khi bé **đọc hết truyện**, đọc **ít nhất {N} giây**, gia đình có gói trả phí. Mỗi bé được tính tối đa **{M} lượt cho một truyện mỗi ngày** và **{K} lượt mỗi ngày**.

**Rủi ro người dùng đã chấp nhận.** Giới hạn gia đình được thêm hôm 28/11 để chặn gian lận có lời. Bỏ nó đi thì:
- **Gói Đọc** (49.000 đ) vẫn bị chặn bởi hạn mức thư viện 60 lượt mở mỗi chu kỳ, nên rủi ro gần như không đổi.
- **Gói Sáng tạo** (99.000 đ, thư viện không giới hạn, tối đa 4 hồ sơ bé) có thể tạo tới 4 × 10 × 31 ≈ 1.240 lượt mỗi tháng. Ước tính kéo về 400.000–470.000 đ từ quỹ.

Chống gian lận cho Gói Sáng tạo nằm ngoài phạm vi lần này. Giới hạn "mỗi trẻ / ngày" (mặc định 10) trở thành giới hạn chống gian lận chính.

## 2. Mục tiêu, không làm, phản mục tiêu

**Mục tiêu**
- Bỏ bước giới hạn (gia đình, tháng) khỏi phép tính lượt hợp lệ.
- Xóa `ValidReadsPerFamilyPerMonth` khỏi entity, DTO, API, cột DB, seed và màn hình Admin.
- Câu giải thích ở tab Thu nhập chỉ còn các giới hạn theo bé.

**Không làm**
- Không đổi giới hạn mỗi truyện / trẻ / ngày, mỗi trẻ / ngày, luật "đọc hết", thời gian đọc tối thiểu, cách chia quỹ.
- Không tính lại kỳ đã chốt.
- Không thêm biện pháp chống gian lận mới.
- Không sửa nội dung spec cũ, chỉ thêm dòng trỏ sang spec này.

**Phản mục tiêu**
- Frontend đang chạy làm Admin không lưu được cấu hình, hoặc tab Thu nhập hiện "undefined", trong lúc deploy.
- Migration làm mất các cấu hình khác của `plan_settings`.
- Chốt kỳ giữa ngày (giờ Việt Nam) tính trùng một lượt vào hai kỳ.
- Dashboard Creator, thống kê Admin và số tiền khi chốt kỳ lệch nhau.

## 3. Phương án

| Phương án | Ưu | Nhược | Kết luận |
|---|---|---|---|
| A. Chỉ đặt cấu hình 3000 | Không sửa code | Ô vẫn hiện ở Admin, câu giải thích vẫn nhắc tới | Loại (người dùng muốn xóa khỏi code) |
| B. Giữ cột nhưng bỏ dùng | Không đụng DB | Cột chết, dễ nhầm | Loại |
| **C. Xóa cột bằng migration mới, `Down` tạo lại cột với mặc định 60** | Sạch | Cấu hình đang lưu của cột này mất | **Chọn** |

Migration `20261202080342_AddValidReadLimitsToPlanSettings` đã deploy nên **không sửa**. Phải tạo migration mới.

## 4. Quy tắc nghiệp vụ sau khi sửa

Định nghĩa lượt hợp lệ giữ nguyên spec 11-29 mục 4.1, trừ:
- **Điều 8 bị xóa.** Không còn giới hạn theo tài khoản phụ huynh.
- Thứ tự áp giới hạn còn hai bước: (trẻ, truyện, ngày) → (trẻ, ngày). Cách xếp giữ nguyên:
  - Bước 1: `CompletedAt`, rồi `Id` phiên.
  - Bước 2: `CompletedAt`, rồi `StoryId`.

**Cửa sổ đọc dữ liệu.** `GetValidReadsAsync` hiện đọc phiên từ `budgetStart = VietnamTime.StartOfMonthUtc(from)` để trừ hạn mức gia đình. Sau khi bỏ hạn mức gia đình, cửa sổ này **vẫn phải** lùi về đầu ngày giờ Việt Nam chứa `from`. Lý do: kỳ tính theo ngày UTC (`ReportPeriod.Resolve`), nên một ngày giờ Việt Nam có thể nằm vắt qua hai kỳ, và các lượt ở phần ngày trước `from` phải được trừ vào hạn mức ngày của bé.
- Quyết định: đổi thành `windowStart = VietnamTime.StartOfDayUtc(from)`. Nếu hàm không tồn tại thì dùng hàm tương đương có sẵn trong `VietnamTime`, không tự viết phép tính giờ mới.
- Dùng `windowStart` ở mọi chỗ trước đây dùng `budgetStart`: truy vấn phiên và `WasPublishedAt`.
- Bước cuối vẫn chỉ trả các lượt có `CompletedAt >= from`.
- Đổi tên biến và sửa comment cho đúng ý mới.

## 5. File cần sửa

### Backend (`AI_Storytelling_Backend`)

| File | Thay đổi |
|---|---|
| `src/Core/StoryPlatform.Domain/Entities/PlanSettings.cs` | Xóa `ValidReadsPerFamilyPerMonth`, `DefaultValidReadsPerFamilyPerMonth` |
| `src/Core/StoryPlatform.Application/Features/PlanBenefits/DTOs/PlanSettingsDtos.cs` | Xóa trường ở DTO đọc và request |
| `src/Core/StoryPlatform.Application/Features/PlanBenefits/Services/PlanSettingsService.cs` | Xóa gán, validate, map, `MaxValidReadsPerFamilyPerMonth`, `DefaultValidReadsPerFamilyPerMonth` |
| `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/PlanSettingsConfiguration.cs` | Bỏ `HasDefaultValue` của cột. Check constraint `CK_plan_settings_valid_read_limits` còn: `"ValidReadsPerStoryPerChildPerDay" BETWEEN 1 AND 10 AND "ValidReadsPerChildPerDay" BETWEEN 1 AND 100` |
| `src/Core/StoryPlatform.Infrastructure/Migrations/20261202110000_RemoveFamilyMonthlyValidReadLimit.cs` (+ `.Designer.cs`, snapshot) | **Mới.** Timestamp lớn hơn migration mới nhất `20261202100000_AddChildRoadmapEnrollments`. `Up`: drop constraint → drop cột `ValidReadsPerFamilyPerMonth` → add constraint mới. `Down`: drop constraint → add cột `integer NOT NULL DEFAULT 60` → add constraint cũ (có điều kiện `BETWEEN 1 AND 3000`). |
| `Database/Seed/72_plan_settings.sql` | Bỏ cột và giá trị `60` tương ứng, sửa comment |
| `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs` | Xóa bước `GroupBy((OwnerUserId, Month))`; cửa sổ đọc theo mục 4; bỏ `OwnerUserId` khỏi record `ValidRead` nếu không còn dùng (vẫn cần `ownerUserId` để kiểm gói trả phí và "con của Creator"); sửa comment XML; `GetRevenueAsync` thôi trả trường này |
| `src/Core/StoryPlatform.Application/Features/CreatorStatistics/DTOs/CreatorStatisticsDtos.cs` | Xóa `ValidReadsPerFamilyPerMonth` khỏi `CreatorRevenueStatisticsDto` |

### Frontend (`AI_Storytelling_Frontend/src`)

| File | Thay đổi |
|---|---|
| `app/types/planSettings.ts`, `app/types/backendContracts.ts` | Xóa `validReadsPerFamilyPerMonth` |
| `app/features/staff/plan-settings/PlanValidReadSection.tsx` | Xóa dòng cấu hình ô này; mục còn 3 ô |
| `app/features/staff/PlanSettingsDialog.tsx` | Xóa khỏi `DraftState`, `SETTINGS_KEYS`, `toDraft`, body |
| `app/features/staff/CreatorIncomeTab.tsx` | Câu giải thích: "Chỉ lượt đọc hết truyện và đọc ít nhất {N} giây được tính. Mỗi trẻ tối đa {M} lượt mỗi truyện mỗi ngày và {K} lượt mỗi ngày. Quỹ nhà sáng tạo chia theo tỉ lệ: Đọc …, Sáng tạo …." |

Giao diện mục cấu hình sau khi sửa:

```
┌ Lượt đọc hợp lệ cho nhà sáng tạo ─────────────────────────┐
│ Thời gian đọc tối thiểu (giây) * (1–3600)       [ 60 ] giây │
│ Số lượt mỗi truyện / trẻ / ngày * (1–10)         [  3 ] lượt │
│ Số lượt mỗi trẻ / ngày * (1–100)                 [ 10 ] lượt │
│ Chỉ tính lượt đọc hết truyện. Đổi số áp dụng cho kỳ chưa chốt. │
└────────────────────────────────────────────────────────────────┘
```

## 6. Tương thích khi deploy

- Backend mới bỏ qua trường thừa `validReadsPerFamilyPerMonth` mà Frontend cũ gửi lên. Xác nhận bằng integration test ở mục 7.
- Frontend cũ đọc trường này từ API. Nếu Backend lên trước, Admin không lưu được cấu hình và tab Thu nhập hiện "undefined".
- **Deploy Frontend trước, Backend sau.**
- Ngay khi Backend lên, kỳ đang mở được tính lại: gia đình đọc nhiều sẽ có thêm lượt. Kỳ đã chốt không đổi.

## 7. Test

Viết hoặc sửa test trước, chạy cho thấy fail (hoặc không biên dịch được), rồi mới sửa code.

### Backend unit — `tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`

Các test dưới đây kiểm đúng luật bị bỏ. Theo spec này, được **xóa hoặc thay**:

| Test hiện có | Xử lý |
|---|---|
| `ValidRead_PerFamilyMonthlyLimit_FollowsAdminSetting` | Xóa |
| `ValidRead_AtMostSixtyPerFamilyPerMonth_AcrossChildrenAndStories` | Thay bằng `ValidRead_NoFamilyMonthlyLimit_AcrossChildrenAndStories`, dùng cùng dữ liệu (4 bé, mỗi ngày mỗi bé 1 truyện khác nhau từ 1/11 tới 30/11). Kỳ vọng **120**. |
| `ValidRead_FamilyCap_IsPerFamily` | Xóa |
| `ValidRead_FamilyCap_ResetsEachVietnamMonth` | Xóa |
| `ValidRead_FamilyCap_UtcWindowAndVietnamMonthBoundary` | Thay bằng `ValidRead_PerChildDailyLimit_UtcWindowAndVietnamDayBoundary`: một bé đọc hết 11 truyện **khác nhau** trong ngày 1/12 giờ Việt Nam: 3 lượt rơi vào 17:00–24:00 UTC ngày 30/11 (thuộc kỳ UTC tháng 11), 8 lượt rơi vào ngày 1/12 UTC. Giới hạn 10 lượt/ngày giữ 10 lượt sớm nhất. Kỳ tháng 11 (`2026-11-01..2026-11-30`) tính 3; kỳ tháng 12 (`2026-12-01..2026-12-31`) tính 7. Tổng 10, không tính trùng. |
| `ValidRead_FamilyCap_HoldsWhenTheMonthIsClosedInTwoPeriods` | Thay bằng `ValidRead_MonthClosedInTwoPeriods_CountsEachReadOnce`: 40 lượt ngày 1–15 và 40 lượt ngày 16–30, mỗi ngày dưới giới hạn theo bé. `GetPeriodEarningsAsync(1/11, 15/11) == 40`, `(16/11, 30/11) == 40`. |
| `ValidRead_FamilyCap_DoesNotDiluteOtherCreators` | Xóa (luật chống pha loãng này không còn) |
| `Revenue_ExposesValidReadLimits` (assert JSON khoảng dòng 239–246) và helper `WithValidReadLimits` | Bỏ tham số và assert `perFamily`. Thêm assert JSON **không** có `validReadsPerFamilyPerMonth`. |

Test mới: `ValidRead_FourChildren_EachCappedAtPerChildDailyLimit`. Gia đình trả phí có 4 bé, mỗi bé đọc hết 12 truyện khác nhau trong một ngày. Kỳ vọng **40**.

Mọi test khác phải pass không đổi. Nếu test nào khác hỏng thì dừng và báo.

### Backend unit — `tests/StoryPlatform.UnitTests/Features/PlanBenefits/PlanSettingsServiceTests.cs`

- Bỏ tham số và case `perFamily` khỏi `Update_ValidReadLimitOutOfRange_Throws`, `Update_ValidReadLimitAtBoundary_Saves`, `ValidReadLimitsRequest`, `AssertValidReadLimits`. Giữ đủ case của hai giới hạn còn lại.
- Bỏ assert mặc định 60 trong `Get_ReturnsDefaults`.
- Thêm `Dto_DoesNotExposeFamilyMonthlyLimit`: `typeof(PlanSettingsDto).GetProperty("ValidReadsPerFamilyPerMonth") == null` và tương tự với request DTO.
- **Quyết định khi triển khai (2026-11-30).** Hai test `Update_ValidReadLimits_AreSavedAndReturned` và `Update_ValidReadLimitsOmitted_KeepsStoredValues` còn gửi và kiểm `ValidReadsPerFamilyPerMonth = 50` qua hai helper trên. Được bỏ phần gửi/kiểm giá trị gia đình trong hai test này. Giữ nguyên phần kiểm lưu, đọc lại và giữ giá trị cũ của hai giới hạn theo trẻ (4 và 7). Không đổi gì khác.

### Backend integration

- `CreatorStatisticsApiTests` phải pass không đổi.
- Thêm vào test API cấu hình gói hiện có (tìm bằng `grep -rln "admin/settings" tests/StoryPlatform.IntegrationTests`): `PUT /api/v1/Payment/admin/settings` kèm trường thừa `validReadsPerFamilyPerMonth: 5` vẫn trả 200, và response không có trường này.

### Frontend

- `tests/unit/staff/adminPlansLibraryLimit.test.tsx`: mục có đúng 3 ô; body gửi đi không có `validReadsPerFamilyPerMonth`. Bỏ fixture và assert cũ của trường này.
- `tests/unit/services/planSettingsContracts.test.ts`: bỏ trường khỏi fixture.
- `tests/unit/staff/creatorStatistics.test.tsx`: bỏ trường khỏi fixture. Assert cũ `'mỗi gia đình tối đa 60 lượt mỗi tháng'` và `'tối đa 50 lượt mỗi tháng'` đổi thành assert câu giải thích **không** chứa "gia đình". Giữ các assert về lượt mỗi truyện và lượt mỗi ngày.

### Lệnh chạy

```
# Backend
dotnet build StoryPlatform.sln
dotnet test tests/StoryPlatform.UnitTests
dotnet test tests/StoryPlatform.IntegrationTests
dotnet ef migrations script 20261202100000_AddChildRoadmapEnrollments 20261202110000_RemoveFamilyMonthlyValidReadLimit --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api --no-build

# Frontend (AI_Storytelling_Frontend/src)
npm test
npm run build
```

Script migration phải có đúng ba lệnh: một `DROP CONSTRAINT`, một `DROP COLUMN "ValidReadsPerFamilyPerMonth"`, một `ADD CONSTRAINT` với biểu thức mới. Không có lệnh nào khác chạm `plan_settings`.

## 8. Tài liệu cần cập nhật (Claude viết sau khi code xong)

- `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`:
  - mục 7.2: bỏ dòng `validReadsPerFamilyPerMonth`;
  - mục 7.3: xóa điều 8;
  - mục 10.2: bỏ dòng cấu hình.
- `../docs/report5/package_design.md`:
  - mục 5.2: xóa điều 8, sửa câu tổng kết cuối mục;
  - mục 7.3/7.4 (nếu có nhắc giới hạn gia đình): ghi rằng giới hạn đã bỏ ngày 30/11, kèm rủi ro Gói Sáng tạo.
- Spec 11-28 và spec 11-29: thêm một dòng đầu file trỏ sang spec này.

## 9. Ràng buộc khi triển khai

- Làm trên nhánh `feat/remove-family-monthly-limit`, đã tạo từ `main` mới nhất ở cả hai repo. Codex không tạo branch, không commit, không push.
- Chỉ sửa file ở mục 5 và test ở mục 7. Không sửa migration đã có. Không áp migration lên DB nào.
- Không đọc `appsettings.*.json`, `.env`, connection string.
