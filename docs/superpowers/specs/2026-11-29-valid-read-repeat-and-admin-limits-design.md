# Đọc lặp được tính lượt hợp lệ và giới hạn do Admin cấu hình — thiết kế

Ngày: 2026-11-29 · Trạng thái: đã triển khai (Codex), Claude đã review và chạy test; chờ chủ repo commit

> Cập nhật 2026-11-30: cấu hình `ValidReadsPerFamilyPerMonth` và điều 8 đã bị bỏ. Xem `2026-11-30-remove-family-monthly-valid-read-limit-design.md`.

Liên quan: `2026-11-28-family-valid-read-cap-design.md` (giới hạn 60 lượt/gia đình/tháng, thời gian đọc theo server).

## 1. Vì sao cần sửa

Trẻ thích đọc đi đọc lại truyện yêu thích. Hiện tại mỗi trẻ chỉ được tính **1 lượt hợp lệ cho một truyện mỗi ngày**, nên các lần đọc lại thật không đem lại thu nhập cho Creator. Truyện được trẻ yêu thích nhất lại bị thiệt.

Đồng thời, điều kiện "đọc xong" hiện chỉ là app gọi `POST .../complete`. Backend không kiểm tra trẻ đã xem hết các trang (`ChildReadingService.CompleteAsync`). Muốn nới giới hạn đọc lặp thì phải siết điều kiện này, kẻo mở rồi bấm "xong" liên tục cũng thành lượt hợp lệ.

Các con số giới hạn (1 lượt/truyện/ngày, 10 lượt/trẻ/ngày, 60 lượt/gia đình/tháng) đang cố định trong code. Admin cần chỉnh được chúng mà không phải sửa code.

## 2. Mục tiêu, không làm, phản mục tiêu

**Mục tiêu**

- Mỗi lần trẻ **đọc hết** một truyện đều có thể thành lượt hợp lệ, kể cả đọc lại trong ngày, tối đa N lượt/truyện/trẻ/ngày.
- Admin cấu hình được ba giới hạn trong hộp thoại "Cài đặt gói dịch vụ": N lượt mỗi truyện / trẻ / ngày, số lượt mỗi trẻ / ngày, số lượt mỗi gia đình / tháng.
- "Đọc hết" được backend kiểm tra từ dữ liệu đã ghi, không tin vào lời app.
- Tab Thu nhập của Creator hiển thị đúng các con số Admin đang cài.

**Không làm**

- Không có nút bật/tắt điều kiện "đọc hết". Đây là luật cố định.
- Không tính lượt lặp theo trọng số (ví dụ nửa lượt).
- Không đổi cách chia quỹ, không đổi kỳ chốt, không tính lại kỳ đã chốt.
- Không đổi app Mobile (app trẻ đọc truyện là web Frontend).

**Phản mục tiêu** (code chạy được nhưng vẫn là thất bại):

- Trẻ mở truyện, nhảy thẳng tới trang cuối rồi bấm xong mà vẫn được tính lượt.
- Mở lại một truyện đã đọc xong khiến trẻ rơi vào trang cuối và không thể có lượt hợp lệ nếu không tự lùi về đầu.
- Số liệu ở dashboard Creator, thống kê Admin và số tiền khi chốt kỳ lệch nhau.
- Admin lưu được giá trị làm hỏng phép tính (0, số âm, số rất lớn).
- Client cũ không gửi trường mới làm giá trị đang lưu bị đặt về 0.

## 3. Các phương án đã cân nhắc

**Định nghĩa "đọc hết"**

| Phương án | Ưu | Nhược | Kết luận |
|---|---|---|---|
| a. Phiên đã tới trang cuối (`PagesCompleted`) | Đơn giản | API lưu tiến độ cho nhảy tới bất kỳ trang nào, nhảy thẳng tới trang cuối vẫn qua | Loại |
| **b. Phiên đã xem đủ mọi trang, dựa trên telemetry `PageViewed`** | Chặt, dùng dữ liệu sẵn có, không thêm cột | Phải đọc thêm telemetry khi tính | **Chọn** |

**Giới hạn đọc lặp**

| Phương án | Ưu | Nhược | Kết luận |
|---|---|---|---|
| A. Bỏ hẳn giới hạn mỗi truyện | Đơn giản | Một trẻ dồn được cả 10 lượt/ngày vào một truyện, lấy phần quỹ của Creator khác | Loại |
| **B. Tối đa N lượt/truyện/trẻ/ngày, N do Admin cấu hình** | Ghi nhận truyện yêu thích, vẫn chặn thổi số | Thêm cột cấu hình | **Chọn** (người dùng yêu cầu cho Admin cấu hình) |
| C. Lượt lặp tính nửa lượt | Công bằng hơn | Lượt thành số lẻ, phải đổi DTO, chia quỹ, bảng chi trả | Loại |

Người dùng duyệt b + B và yêu cầu đưa cả ba giới hạn vào cấu hình của Admin.

## 4. Quy tắc nghiệp vụ

### 4.1 Định nghĩa lượt đọc hợp lệ sau khi sửa

Một phiên đọc là lượt hợp lệ khi thỏa tất cả các điều sau. Đánh số khớp mục 7.3 của `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`.

1. Phiên `Completed`, `CompletedAt` nằm trong kỳ. *(giữ nguyên)*
2. Truyện là truyện Creator và đang Published lúc đọc. *(giữ nguyên)*
3. Gia đình của trẻ có gói trả phí hiệu lực lúc đọc xong. *(giữ nguyên)*
4. Thời gian đọc đạt `MinimumReadSeconds`, lấy `min(TimeSpentSeconds, floor(CompletedAt − StartedAt))`. *(giữ nguyên)*
5. Trẻ không phải con của chính Creator. *(giữ nguyên)*
6. **(sửa)** Mỗi trẻ tối đa `ValidReadsPerStoryPerChildPerDay` lượt cho một truyện mỗi ngày, và tối đa `ValidReadsPerChildPerDay` lượt mỗi ngày trên mọi truyện. Ngày tính theo giờ Việt Nam.
7. Truyện bị gỡ vì vi phạm trong kỳ mất toàn bộ lượt của kỳ. *(giữ nguyên)*
8. **(sửa)** Sau các giới hạn theo trẻ, mỗi tài khoản phụ huynh tối đa `ValidReadsPerFamilyPerMonth` lượt mỗi tháng dương lịch giờ Việt Nam. Cách giữ lượt sớm nhất và cách xử lý chốt giữa tháng giữ nguyên.
9. **(mới) Đọc hết truyện.** Xem mục 4.2.

Thứ tự áp giới hạn giữ nguyên: (truyện, trẻ, ngày) → (trẻ, ngày) → (gia đình, tháng). Ở mỗi bước giữ các lượt sớm nhất theo `CompletedAt`. Khi hòa: bước 1 xếp tiếp theo `Id` của phiên; bước 2 theo `StoryId`; bước 3 theo `StoryId` rồi `ChildProfileId` như hiện tại.

### 4.2 Điều kiện "đọc hết" (quy tắc 9)

- Trang của phiên là các `StoryScene` chưa xóa (`!IsDeleted`) thuộc `ReadingSession.StoryVersionId`. Trang số = `SceneIndex + 1`.
- Trang đã xem trong phiên là tập giá trị `page` trong các `TelemetryLog` có `ReadingSessionId` = phiên và `EventType = PageViewed`. Payload có dạng `{"page": n}`, do `ChildReadingService.SaveProgressAsync` ghi.
- **Phiên đọc hết** khi mọi trang **trừ trang nhỏ nhất** đều nằm trong tập trang đã xem.
  - Lý do bỏ trang nhỏ nhất: trang mở đầu hiện ra ngay khi mở truyện mà app không gọi lưu tiến độ, nên không có `PageViewed`. App chỉ gọi lưu khi lật trang (`useChildReader.save`). Lật từ trang 1 sang 2 ghi trang 2, …, bấm "Đọc xong" ở trang cuối ghi lại trang cuối.
  - Truyện chỉ có 1 trang: đọc hết khi phiên `Completed`.
- Phiên **không** được tính là đọc hết khi:
  - `StoryVersionId` là null;
  - phiên bản không có trang nào;
  - payload không đọc được, thiếu `page`, hoặc `page` không phải số nguyên. Bỏ qua bản ghi đó; nếu vì vậy mà thiếu trang thì phiên không đạt.
- Trang trong telemetry không thuộc phiên bản (do dữ liệu lạ) bị bỏ qua, không gây lỗi.

### 4.3 Mở lại truyện đã đọc xong thì bắt đầu từ trang đầu

Hiện tại, mở lại một truyện đã đọc xong sẽ mở ở trang cuối, vì `ReadingProgress.LastPageRead` giữ trang cuối và app mở tại `started.lastPage`. Muốn đọc lặp có lượt hợp lệ thì trẻ phải lật lại từ đầu.

Quy tắc mới trong `ChildReadingService.StartAsync`: khi **tạo phiên mới** (không phải tiếp tục phiên đang mở) và phiên gần nhất trước đó của cùng trẻ cùng truyện (theo `StartedAt`, mọi phiên bản) có `Status == Completed`, thì đặt `progress.LastPageRead = 1` trước khi trả về. Khi đó `LastPage` trong response bằng 1.

- Phiên gần nhất bị bỏ dở (`Abandoned`, `ForceExited`) hoặc chưa từng có phiên: giữ nguyên `LastPageRead` như hiện tại, để trẻ đọc tiếp chỗ đang dở.
- Tiếp tục phiên đang mở (`resumed == true`): không đổi.
- Mở từ sự kiện có `sceneIndex` cụ thể: Frontend đã truyền `targetPage` riêng, không bị ảnh hưởng.

Hệ quả đã chấp nhận: nếu trẻ đọc dở rồi phiên bị đóng do qua ngày (stale → `Abandoned`), phiên mới mở ở trang đang dở. Phiên mới thiếu `PageViewed` của các trang trước đó nên **không** được tính lượt hợp lệ. Đọc hết phải nằm trong một phiên.

### 4.4 Cấu hình của Admin

Thêm ba cột vào `PlanSettings` (bảng `plan_settings`, dòng duy nhất `Id = 1`):

| Thuộc tính (C#) | JSON | Mặc định | Khoảng hợp lệ | Ý nghĩa |
|---|---|---|---|---|
| `ValidReadsPerStoryPerChildPerDay` | `validReadsPerStoryPerChildPerDay` | 3 | 1–10 | Số lượt hợp lệ tối đa của một trẻ cho một truyện trong một ngày |
| `ValidReadsPerChildPerDay` | `validReadsPerChildPerDay` | 10 | 1–100 | Số lượt hợp lệ tối đa của một trẻ trong một ngày, mọi truyện |
| `ValidReadsPerFamilyPerMonth` | `validReadsPerFamilyPerMonth` | 60 | 1–3000 | Số lượt hợp lệ tối đa của một tài khoản phụ huynh trong một tháng |

- `PlanSettingsDto` thêm ba trường `int`.
- `UpdatePlanSettingsRequestDto` thêm ba trường `int?`. Null thì giữ giá trị đang lưu, giống `MinimumPayoutVnd` (client cũ chưa gửi).
- Validate trong `PlanSettingsService.Validate`, mỗi trường một thông báo (đúng chữ):
  - `"Số lượt mỗi truyện của một trẻ mỗi ngày phải từ 1 đến 10."`
  - `"Số lượt mỗi trẻ mỗi ngày phải từ 1 đến 100."`
  - `"Số lượt mỗi gia đình mỗi tháng phải từ 1 đến 3000."`
- Không bắt buộc quan hệ giữa các giới hạn. Ví dụ đặt 5 lượt/truyện nhưng 3 lượt/trẻ/ngày vẫn hợp lệ; giới hạn nhỏ hơn sẽ quyết định.
- Đổi cấu hình được ghi nhật ký `PlanSettingsUpdated` như hiện tại (đã có sẵn nhờ `Map`).
- Hằng số trần và mặc định đặt thành `public const` trong `PlanSettingsService` (giống `MaxRegenerationLimit`) để test và check constraint dùng chung con số.
- Check constraint DB `CK_plan_settings_valid_read_limits`:
  `"ValidReadsPerStoryPerChildPerDay" BETWEEN 1 AND 10 AND "ValidReadsPerChildPerDay" BETWEEN 1 AND 100 AND "ValidReadsPerFamilyPerMonth" BETWEEN 1 AND 3000`.

### 4.5 Phạm vi ảnh hưởng của cấu hình

- `CreatorStatisticsService.GetValidReadsAsync` đọc `PlanSettings` **một lần mỗi lần gọi** (qua `IPlanSettingsProvider`; null thì `new PlanSettings()`, giống `MinimumReadSecondsAsync`). Mọi nơi dùng lượt hợp lệ đều đi qua hàm này: dashboard Creator (`GetReadingAsync`, `GetRevenueAsync`), thống kê Admin, chốt kỳ (`GetPeriodEarningsAsync`), tiến độ Creator đối tác. Vì vậy các nơi luôn khớp nhau.
- Kỳ đã chốt nằm trong `CreatorEarningPeriod` nên không thay đổi. Kỳ đang mở và các con số ước tính được tính lại theo cấu hình hiện tại cho **toàn bộ kỳ**, kể cả các ngày trước lúc Admin đổi. Đây là hành vi chấp nhận được và cần ghi trong tài liệu.
- Ngay khi deploy, migration đặt dòng hiện có thành 3/10/60. Lượt của tháng đang mở được tính lại theo luật mới: đọc lặp được tính nhiều hơn, còn phiên không đọc hết bị loại.

### 4.6 Hiển thị cho Creator

`CreatorRevenueStatisticsDto` (`GET /CreatorStatistics/revenue`) thêm ba trường `int`, lấy từ cấu hình hiện tại:
`ValidReadsPerStoryPerChildPerDay`, `ValidReadsPerChildPerDay`, `ValidReadsPerFamilyPerMonth`.

Frontend tab Thu nhập (`CreatorIncomeTab.tsx`) bỏ câu viết cứng "Mỗi trẻ tối đa 1 lượt mỗi truyện mỗi ngày, mỗi gia đình tối đa 60 lượt mỗi tháng." và thay bằng:

> Chỉ lượt đọc hết truyện và đọc ít nhất {minimumReadSeconds} giây được tính. Mỗi trẻ tối đa {perStory} lượt mỗi truyện mỗi ngày và {perChild} lượt mỗi ngày, mỗi gia đình tối đa {perFamily} lượt mỗi tháng. Quỹ nhà sáng tạo chia theo tỉ lệ: Đọc …, Sáng tạo ….

## 5. File cần sửa

### Backend (`AI_Storytelling_Backend`)

| File | Thay đổi |
|---|---|
| `src/Core/StoryPlatform.Domain/Entities/PlanSettings.cs` | Thêm 3 thuộc tính, mặc định 3/10/60 |
| `src/Core/StoryPlatform.Application/Features/PlanBenefits/DTOs/PlanSettingsDtos.cs` | DTO đọc thêm 3 `int`; request thêm 3 `int?` |
| `src/Core/StoryPlatform.Application/Features/PlanBenefits/Services/PlanSettingsService.cs` | Gán (null giữ cũ), validate, map, hằng số trần |
| `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/PlanSettingsConfiguration.cs` | Check constraint mới |
| `src/Core/StoryPlatform.Infrastructure/Migrations/<ts>_AddValidReadLimitsToPlanSettings.cs` (+ `.Designer.cs`, snapshot) | Thêm 3 cột `integer NOT NULL` có default 3/10/60 và check constraint. Timestamp phải **lớn hơn** `20261202080341` (migration mới nhất), ví dụ `20261202080342`. |
| `Database/Seed/72_plan_settings.sql` | Thêm 3 cột vào INSERT với giá trị 3, 10, 60 |
| `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs` | Bỏ `MaxValidReadsPerChildPerDay` và `MaxValidReadsPerFamilyPerMonth`; đọc cấu hình; thêm bước lọc "đọc hết"; đổi bước (truyện, trẻ, ngày) sang `Take(perStory)`; sửa comment XML; `GetRevenueAsync` trả 3 trường mới |
| `src/Core/StoryPlatform.Application/Features/CreatorStatistics/DTOs/CreatorStatisticsDtos.cs` | `CreatorRevenueStatisticsDto` thêm 3 trường |
| `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildReadingService.cs` | Quy tắc 4.3 trong `StartAsync` |

**Gợi ý hiện thực bước "đọc hết"** (builder được chọn cách khác nếu đúng quy tắc):

1. Sau vòng lọc điều kiện 1–5 và 7, gom `Id` các phiên còn lại cùng `StoryVersionId` của chúng.
2. Đọc `StoryScene` (`!IsDeleted`) của các `StoryVersionId` đó bằng một truy vấn, nhóm theo phiên bản thành tập số trang.
3. Đọc `TelemetryLog` có `EventType == PageViewed` và `ReadingSessionId` thuộc danh sách phiên bằng một truy vấn. Parse payload bằng `System.Text.Json`, nhóm theo phiên thành tập trang.
4. Giữ phiên khi `required = pages − {min(pages)}` là tập con của tập trang đã xem.

Không truy vấn trong vòng lặp từng phiên.

### Frontend (`AI_Storytelling_Frontend/src`)

| File | Thay đổi |
|---|---|
| `app/types/planSettings.ts` | `PlanSettings` thêm 3 trường (request tự có vì là `Omit<PlanSettings,'updatedAt'>`) |
| `app/types/backendContracts.ts` | `CreatorRevenueStatisticsDto` thêm 3 trường |
| `app/features/staff/plan-settings/PlanValidReadSection.tsx` (**mới**) | Mục "Lượt đọc hợp lệ cho nhà sáng tạo": chuyển ô "Thời gian đọc tối thiểu" từ `PlanFreeSections` sang đây, thêm 3 ô mới bằng `PlanNumberField`. Cần file mới vì `PlanSettingsDialog.tsx` đã 347 dòng, vượt mức ~250 của quy ước. |
| `app/features/staff/plan-settings/PlanFreeSections.tsx` | Bỏ ô "Thời gian đọc tối thiểu" khỏi mục "Đọc và dùng thử"; đổi tên mục thành "Dùng thử" |
| `app/features/staff/PlanSettingsDialog.tsx` | Draft, `SETTINGS_KEYS`, `toDraft`, validate (1–10, 1–100, 1–3000), body gửi đi; render `PlanValidReadSection` |
| `app/features/staff/CreatorIncomeTab.tsx` | Câu giải thích theo mục 4.6 |

Giao diện của mục mới:

```
┌ Lượt đọc hợp lệ cho nhà sáng tạo ─────────────────────────┐
│ Thời gian đọc tối thiểu (giây) * (1–3600)        [ 60 ] giây │
│ Số lượt mỗi truyện / trẻ / ngày * (1–10)          [  3 ] lượt │
│ Số lượt mỗi trẻ / ngày * (1–100)                  [ 10 ] lượt │
│ Số lượt mỗi gia đình / tháng * (1–3000)           [ 60 ] lượt │
│ Chỉ tính lượt đọc hết truyện. Đổi số áp dụng cho kỳ chưa chốt. │
└────────────────────────────────────────────────────────────────┘
```

## 6. Trường hợp biên

| Tình huống | Kết quả |
|---|---|
| Truyện 5 trang, phiên có `PageViewed` trang 2,3,4,5 | Đọc hết |
| Truyện 5 trang, mở ở trang 1, nhảy thẳng sang 5 rồi xong (`PageViewed` chỉ có 5) | Không đọc hết |
| Truyện 5 trang, `PageViewed` 1,2,3,4 (thiếu 5) | Không đọc hết |
| Truyện 1 trang, không có `PageViewed` | Đọc hết |
| `StoryVersionId == null` | Không đọc hết |
| Payload `PageViewed` hỏng hoặc thiếu `page` | Bỏ bản ghi đó |
| Cùng trẻ đọc hết cùng truyện 5 lần trong ngày, N = 3 | 3 lượt (3 lần sớm nhất) |
| Cùng trẻ, N = 3, nhưng `ValidReadsPerChildPerDay = 2` | 2 lượt |
| Lượt lặp lúc 23:30 và 00:30 giờ Việt Nam | Thuộc hai ngày khác nhau, mỗi ngày có hạn mức riêng |
| Admin gửi request không có 3 trường mới | Giữ giá trị đang lưu |
| Admin gửi 0 hoặc 11 cho `validReadsPerStoryPerChildPerDay` | 400 kèm thông báo mục 4.4 |
| Mở lại truyện sau phiên `Completed` | Phiên mới, `LastPage = 1` |
| Mở lại truyện sau phiên `Abandoned` ở trang 4 | `LastPage = 4` (giữ nguyên) |
| Mở lại khi phiên đang mở còn hiệu lực | Tiếp tục phiên, `LastPage` không đổi |

## 7. Test cần viết

Viết test trước, chạy cho thấy fail, rồi mới sửa code.

### 7.1 `tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`

**Sửa helper (được phép, đây là dữ liệu, không phải kỳ vọng).** Helper `Completed(...)` phải tạo ra một phiên **đọc hết** theo mặc định, để mọi test cũ vẫn giữ nguyên nghĩa:

- Mỗi truyện tạo bằng `PublishedStory` có một `StoryVersion` với 3 `StoryScene` (`SceneIndex` 0, 1, 2).
- `Completed` đặt `StoryVersionId` của phiên là phiên bản đó, và seed `TelemetryLog` `PageViewed` cho trang 2 và 3.
- Thêm tham số tùy chọn (ví dụ `int[]? viewedPages = null`) để test tự chọn trang đã xem.

**Test mới**

| Test | Dữ liệu | Kỳ vọng |
|---|---|---|
| `ValidRead_RepeatReadsOfSameStorySameDay_CountUpToDefaultThree` | Một trẻ trả phí đọc hết cùng truyện 5 lần trong một ngày | 3 |
| `ValidRead_RepeatLimitPerStory_FollowsAdminSetting` | `PlanSettings.ValidReadsPerStoryPerChildPerDay = 5`, 5 lần | 5 |
| `ValidRead_PerChildDailyLimit_FollowsAdminSetting` | `ValidReadsPerChildPerDay = 2`, đọc hết 3 truyện khác nhau trong ngày | 2 |
| `ValidRead_PerFamilyMonthlyLimit_FollowsAdminSetting` | `ValidReadsPerFamilyPerMonth = 5`, 8 lượt hợp lệ ở 8 ngày khác nhau | 5 |
| `ValidRead_SkippingPages_DoesNotCount` | `viewedPages = [3]` | 0 |
| `ValidRead_MissingLastPage_DoesNotCount` | `viewedPages = [2]` | 0 |
| `ValidRead_SinglePageStory_CountsWithoutPageViews` | Phiên bản 1 trang, không có telemetry | 1 |
| `ValidRead_WithoutStoryVersion_DoesNotCount` | `StoryVersionId = null` | 0 |
| `ValidRead_MalformedPageViewedPayload_IsIgnored` | Trang 2 có payload hỏng, trang 3 hợp lệ | 0 |
| `Revenue_ExposesValidReadLimits` | Cấu hình 4/7/50 | `GetRevenueAsync` trả 4, 7, 50 |

**Test cũ.** Một số test cũ được viết với ý "đọc lại trong ngày chỉ được 1 lượt" (ví dụ quanh quy tắc 1 lượt/truyện/ngày). Nếu test như vậy hỏng vì mặc định mới là 3, **không tự sửa kỳ vọng**. Dừng lại và báo tên test. Claude sẽ quyết định và ghi vào spec này trước khi cho sửa.

**Quyết định sau lần chạy đầu (2026-11-29).** Hai test cũ hỏng vì mặc định mới là 3:
`ValidRead_SameChildSameStorySameDay_CountsOnce_ButAgainTheNextDay` (3 → 4) và `ValidRead_DayIsTheVietnamDay_NotTheUtcDay` (1 → 2).
Hai test này kiểm cách **gom theo ngày** (ngày Việt Nam, ngày hôm sau có hạn mức mới), không kiểm con số 1. Cách sửa: giữ nguyên tên test và assert, chỉ đổi **dữ liệu**. Hai test dựng service với `PlanSettings { Id = PlanSettings.SingletonId, ValidReadsPerStoryPerChildPerDay = 1 }` qua `PlanSettingsProvider`, giống test `MinimumReadSeconds`, và thêm comment "cấu hình 1 lượt/truyện/ngày để kiểm ranh giới ngày". Hành vi mặc định 3 lượt đã có test riêng `ValidRead_RepeatReadsOfSameStorySameDay_CountUpToDefaultThree`.

**Quyết định sau CI (2026-11-30).** Integration test `tests/StoryPlatform.IntegrationTests/Api/CreatorStatisticsApiTests.cs` → `Creator_SeesOwnReadingAndEstimatedEarnings_ButNotAnotherCreators` hỏng (`validReads` 1 → 0). Có hai nguyên nhân, cả hai đều do luật mới chứ không phải lỗi code:

1. Phiên đọc trong dữ liệu không có `StoryVersionId` và không có `PageViewed`, nên quy tắc 9 (đọc hết) loại hết. Cách sửa (chỉ đổi **dữ liệu**): mỗi truyện có một `StoryVersion` với 2 `StoryScene` (`SceneIndex` 0, 1). Mỗi phiên `Completed` gán `StoryVersionId` của truyện đó và có một `TelemetryLog` `PageViewed` với payload `{"page":2}`.
2. Dữ liệu cố ý tạo 2 phiên trùng (cùng trẻ, cùng truyện, cùng ngày) để kiểm luật cũ "1 lượt/truyện/ngày". Luật mới cho tối đa 3, nên trùng lặp này nay được tính. Integration test này là test luồng HTTP, không phải test giới hạn (giới hạn đã có unit test). Vì vậy đổi **kỳ vọng** theo luật mới và sửa comment: truyện của Creator kia có 3 lượt; tổng 4 lượt; quỹ 10.000 đ nên phần của Creator đang xem là 1/4 = 2.500 đ, của Creator kia là 3/4 = 7.500 đ. Dòng `reading` của Creator đang xem giữ nguyên `(storyId, 2, 1, 1, 1, 0.5)`.

Bài học: lần sau phải chạy `tests/StoryPlatform.IntegrationTests` cục bộ trước khi báo xong (bộ này chạy được không cần DB thật, CI dùng nó).

### 7.2 `tests/StoryPlatform.UnitTests/Features/PlanBenefits/PlanSettingsServiceTests.cs`

- Lưu và đọc lại 3 trường mới.
- Request thiếu 3 trường (null) thì giữ giá trị cũ.
- Mỗi trường có một test biên: dưới mức (0) và trên mức (11 / 101 / 3001) trả `BadRequestException` với đúng thông báo; đúng biên (1 và 10 / 100 / 3000) thì lưu được.

### 7.3 Test cho `ChildReadingService.StartAsync`

Đặt cạnh test hiện có của `ChildReadingService` (tìm bằng `grep -rl "ChildReadingService" tests/StoryPlatform.UnitTests`):

- Phiên trước `Completed`, `LastPageRead = 5`: mở lại thì `LastPage == 1` và `ReadingProgress.LastPageRead == 1`.
- Phiên trước `Abandoned`, `LastPageRead = 4`: `LastPage == 4`.
- Tiếp tục phiên đang mở: `LastPage` không đổi.

### 7.4 Frontend (`src/tests/unit/...`)

- `staff/adminPlansLibraryLimit.test.tsx` hoặc test mới cạnh nó: hộp thoại hiện mục "Lượt đọc hợp lệ cho nhà sáng tạo" với 4 ô; nhập 0 hoặc 11 vào ô lượt mỗi truyện thì không lưu được; body gửi đi có 3 trường mới.
- `services/planSettingsContracts.test.ts`: fixture có 3 trường mới.
- `staff/creatorStatistics.test.tsx`: câu giải thích ở tab Thu nhập hiện đúng các con số từ API (ví dụ 4, 7, 50).

### 7.5 Lệnh chạy

```
# Backend
dotnet build
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorStatistics|FullyQualifiedName~CreatorPayout|FullyQualifiedName~CreatorTier|FullyQualifiedName~BusinessReport|FullyQualifiedName~PlanSettings|FullyQualifiedName~ChildReading"
dotnet test tests/StoryPlatform.UnitTests

# Frontend (thư mục AI_Storytelling_Frontend/src)
npm test
npm run build
```

Nếu môi trường có DB test, chạy thêm `tests/StoryPlatform.IntegrationTests` với filter `CreatorStatisticsApiTests|CreatorPayoutApiTests|PlanSettings`.

## 8. Tài liệu cần cập nhật (Claude viết sau khi code xong)

- `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`
  - Mục 7.3: sửa điều 6 và 8 theo cấu hình, thêm điều 9 "đọc hết".
  - Bảng response `revenue`: thêm 3 trường mới.
  - Mục 10.2 (bảng cấu hình): thêm 3 dòng.
  - Ghi chú: mở lại truyện đã đọc xong bắt đầu từ trang 1.
- `../docs/report5/package_design.md` (repo tài liệu cha), mục 5.2: cập nhật danh sách điều kiện lượt hợp lệ.
- Spec `2026-11-28-family-valid-read-cap-design.md`: thêm một dòng trỏ sang spec này, ghi rằng con số 60 nay do Admin cấu hình.

## 9. Ràng buộc khi triển khai

- Không commit, push, tạo branch hay worktree. Chủ repo tự commit.
- Chỉ sửa các file ở mục 5 và test ở mục 7. Không refactor ngoài phạm vi.
- Không đổi API nào ngoài các trường mới ghi ở mục 4.4 và 4.6.
- Không đọc, in hay chép `appsettings.*.json`, `.env`, connection string.
- Cuối việc báo theo mẫu Created / Modified / Deleted / Tests / Notes.
