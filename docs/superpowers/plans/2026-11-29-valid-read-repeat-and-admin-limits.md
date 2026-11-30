# Đọc lặp được tính lượt hợp lệ và giới hạn do Admin cấu hình (Backend) — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Trẻ đọc hết truyện nhiều lần trong ngày thì Creator được tính tối đa N lượt hợp lệ. N, giới hạn mỗi trẻ mỗi ngày và giới hạn mỗi gia đình mỗi tháng do Admin cấu hình. Backend tự kiểm tra "đọc hết" từ telemetry.

**Architecture:** Thêm 3 cột vào `PlanSettings` (dòng cấu hình duy nhất), đi qua `PlanSettingsService` như các cấu hình hiện có. `CreatorStatisticsService.GetValidReadsAsync`, nơi duy nhất tính lượt hợp lệ, đọc cấu hình và thêm bước lọc "đọc hết" dựa trên `StoryScene` và `TelemetryLog(PageViewed)`. `ChildReadingService.StartAsync` mở lại truyện đã đọc xong từ trang 1.

**Tech Stack:** .NET 10, EF Core (PostgreSQL), xUnit.

**Spec:** `docs/superpowers/specs/2026-11-29-valid-read-repeat-and-admin-limits-design.md`. Plan Frontend đi kèm: `AI_Storytelling_Frontend/src/docs/superpowers/plans/2026-11-29-valid-read-limits-settings.md`.

## Global Constraints

- Mặc định 3 / 10 / 60. Khoảng hợp lệ 1–10 / 1–100 / 1–3000. Thông báo lỗi đúng chữ như spec mục 4.4.
- Request thiếu trường mới (null) thì giữ giá trị đang lưu.
- Mọi số liệu (dashboard Creator, Admin, chốt kỳ, tiến độ đối tác) vẫn chỉ đi qua `GetValidReadsAsync`.
- Không truy vấn DB trong vòng lặp từng phiên.
- Không sửa kỳ vọng của test cũ. Được sửa **helper dựng dữ liệu** của `CreatorStatisticsServiceTests` theo spec mục 7.1. Test cũ hỏng vì luật mới thì dừng và báo.
- Không commit, push, tạo branch hay worktree. Không đọc `appsettings.*.json`, `.env`.
- Không áp migration lên DB thật.

## File Structure

- `src/Core/StoryPlatform.Domain/Entities/PlanSettings.cs` — 3 thuộc tính mới.
- `src/Core/StoryPlatform.Application/Features/PlanBenefits/DTOs/PlanSettingsDtos.cs`, `.../Services/PlanSettingsService.cs` — DTO, gán, validate, map.
- `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/PlanSettingsConfiguration.cs` — check constraint.
- `src/Core/StoryPlatform.Infrastructure/Migrations/20261202080342_AddValidReadLimitsToPlanSettings.cs` (+ `.Designer.cs`, snapshot) — migration.
- `Database/Seed/72_plan_settings.sql` — seed.
- `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs`, `.../DTOs/CreatorStatisticsDtos.cs` — luật lượt hợp lệ.
- `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildReadingService.cs` — mở lại từ trang 1.
- Test: `tests/StoryPlatform.UnitTests/Features/PlanBenefits/PlanSettingsServiceTests.cs`, `.../CreatorStatistics/CreatorStatisticsServiceTests.cs`, `.../ReadingSessions/<file test StartAsync phù hợp>`.

Thứ tự: Task 1 → Task 2 → Task 3, chạy tuần tự (cùng repo, cùng thư mục build). Task 4 do Claude làm.

---

### Task 1: Ba cấu hình giới hạn lượt hợp lệ trong `PlanSettings`

**Việc này làm gì (nói dễ hiểu):**
Admin có thêm ba ô số trong cấu hình chung: một trẻ được tính tối đa mấy lượt cho một truyện mỗi ngày, mấy lượt mỗi ngày, và một gia đình mấy lượt mỗi tháng. Hệ thống lưu ba số này, chặn giá trị vô lý, và ghi nhật ký mỗi lần đổi. Task này chỉ lưu và trả về; việc dùng ba số để tính tiền ở Task 2.

**Cần thêm / còn thiếu:**
- Đã có: `PlanSettings` (dòng `Id = 1`), `PlanSettingsService` (gán, `Validate`, `Map`, ghi audit `PlanSettingsUpdated`), mẫu trường tùy chọn `MinimumPayoutVnd` (`long?`, null giữ cũ), check constraint trong `PlanSettingsConfiguration`, seed `72_plan_settings.sql`.
- Cần thêm: 3 thuộc tính entity (mặc định 3/10/60), 3 trường `int` trong `PlanSettingsDto`, 3 trường `int?` trong `UpdatePlanSettingsRequestDto`, 3 hằng số trần `public const` trong `PlanSettingsService`, validate với 3 thông báo, check constraint `CK_plan_settings_valid_read_limits`, migration, seed.
- Còn thiếu / ngoài phạm vi: áp vào phép tính lượt hợp lệ (Task 2); giao diện Admin (plan Frontend).

**Files:**
- Modify: `src/Core/StoryPlatform.Domain/Entities/PlanSettings.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/PlanBenefits/DTOs/PlanSettingsDtos.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/PlanBenefits/Services/PlanSettingsService.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/PlanSettingsConfiguration.cs`
- Create: `src/Core/StoryPlatform.Infrastructure/Migrations/20261202080342_AddValidReadLimitsToPlanSettings.cs` + `.Designer.cs`; Modify `ApplicationDbContextModelSnapshot.cs`. Sinh bằng `dotnet ef migrations add AddValidReadLimitsToPlanSettings --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api`, rồi **đổi timestamp** trong tên file và attribute `[Migration("...")]` thành `20261202080342`, vì migration mới nhất là `20261202080341_ConvertReadsLibraryRuleToOpens`.
- Modify: `Database/Seed/72_plan_settings.sql` (thêm 3 cột vào danh sách cột và `VALUES`: 3, 10, 60; cập nhật comment đầu file)
- Test: `tests/StoryPlatform.UnitTests/Features/PlanBenefits/PlanSettingsServiceTests.cs`

**Interfaces:**
- Produces: `PlanSettings.ValidReadsPerStoryPerChildPerDay`, `.ValidReadsPerChildPerDay`, `.ValidReadsPerFamilyPerMonth`; `PlanSettingsService.MaxValidReadsPerStoryPerChildPerDay = 10`, `MaxValidReadsPerChildPerDay = 100`, `MaxValidReadsPerFamilyPerMonth = 3000`.

- [ ] **Step 1: Test fail.** Trong `PlanSettingsServiceTests` thêm:
  - `Update_ValidReadLimits_AreSavedAndReturned` (gửi 4/7/50, đọc lại bằng `GetAsync` ra 4/7/50).
  - `Update_ValidReadLimitsOmitted_KeepsStoredValues` (đang lưu 4/7/50, gửi null cả ba, vẫn 4/7/50).
  - `[Theory]` `Update_ValidReadLimitOutOfRange_Throws` cho từng trường với giá trị 0 và trần + 1, kiểm đúng thông báo spec mục 4.4.
  - `[Theory]` `Update_ValidReadLimitAtBoundary_Saves` với 1 và trần.
  - Trong test `Get_ReturnsDefaults` hiện có: **thêm** assert 3/10/60. Không sửa assert cũ.
- [ ] **Step 2: Chạy** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~PlanSettings"`, phải FAIL.
- [ ] **Step 3: Implement** entity, DTO, gán `request.X ?? settings.X`, `Validate`, `Map`, hằng số, check constraint (dùng hằng số trần trong chuỗi SQL hoặc ghi số trực tiếp khớp hằng số).
- [ ] **Step 4: Migration** như mục Files. `Up`: thêm 3 cột `integer NOT NULL` với `defaultValue` 3, 10, 60 và check constraint. `Down` đối xứng. Kiểm bằng `dotnet ef migrations script 20261202080341_ConvertReadsLibraryRuleToOpens 20261202080342_AddValidReadLimitsToPlanSettings --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api --no-build`: có 3 lệnh `ADD` kèm `DEFAULT` và một `ADD CONSTRAINT`. Không chạy lên DB.
- [ ] **Step 5: Seed** `72_plan_settings.sql`.
- [ ] **Step 6: Chạy lại** filter ở Step 2, phải PASS. `dotnet build` phải 0 lỗi.

---

### Task 2: Tính lượt hợp lệ theo cấu hình, cho đọc lặp và bắt buộc đọc hết

**Việc này làm gì (nói dễ hiểu):**
Đây là phần đổi cách tính tiền. Một lần đọc chỉ được tính khi trẻ đã lật qua đủ các trang của truyện, không được nhảy cóc. Đổi lại, trẻ đọc lại truyện yêu thích trong cùng ngày thì được tính tối đa N lần thay vì 1, với N do Admin đặt. Giới hạn mỗi trẻ mỗi ngày và mỗi gia đình mỗi tháng cũng lấy theo cấu hình. Trang Thu nhập của Creator nhận thêm ba con số này để hiển thị.

**Cần thêm / còn thiếu:**
- Đã có: `GetValidReadsAsync` với các điều kiện 1–5, 7 và ba bước giới hạn (hằng số 1 / `MaxValidReadsPerChildPerDay` / `MaxValidReadsPerFamilyPerMonth`); `MinimumReadSecondsAsync` đọc `IPlanSettingsProvider`; `TelemetryLog(PageViewed, {"page": n})` do `ChildReadingService.SaveProgressAsync` ghi; `StoryScene(StoryVersionId, SceneIndex)`.
- Cần thêm:
  - Đọc `PlanSettings` một lần mỗi lần gọi `GetValidReadsAsync`. Gộp với chỗ đọc `MinimumReadSeconds` để chỉ đọc một lần.
  - Bước lọc "đọc hết" theo spec mục 4.2: hai truy vấn gom (scene theo version, telemetry theo phiên), parse JSON an toàn.
  - Bước (truyện, trẻ, ngày) giữ `ValidReadsPerStoryPerChildPerDay` lượt sớm nhất, hòa xếp theo `Id` phiên. Thêm `SessionId` vào record `ValidRead` nếu cần.
  - Hai bước sau dùng cấu hình thay hằng số. Xóa `MaxValidReadsPerChildPerDay` và `MaxValidReadsPerFamilyPerMonth` (chỉ dùng trong file này).
  - Sửa comment XML của `GetValidReadsAsync` và comment hằng số ở đầu class cho đúng luật mới.
  - `CreatorRevenueStatisticsDto` thêm 3 trường; `GetRevenueAsync` điền từ cấu hình.
- Còn thiếu / ngoài phạm vi: mở lại từ trang 1 (Task 3); tài liệu (Task 4); hiển thị Frontend.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorStatistics/DTOs/CreatorStatisticsDtos.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`

**Interfaces:**
- Consumes: `PlanSettings.ValidReadsPerStoryPerChildPerDay`, `.ValidReadsPerChildPerDay`, `.ValidReadsPerFamilyPerMonth` (Task 1).
- Produces: `CreatorRevenueStatisticsDto.ValidReadsPerStoryPerChildPerDay`, `.ValidReadsPerChildPerDay`, `.ValidReadsPerFamilyPerMonth` (JSON camelCase).

- [ ] **Step 1: Sửa helper dữ liệu** theo spec mục 7.1: `PublishedStory` tạo `StoryVersion` + 3 `StoryScene` (`SceneIndex` 0–2); `Completed(...)` gán `StoryVersionId` và seed `TelemetryLog` `PageViewed` cho trang 2, 3; thêm tham số tùy chọn `viewedPages`. Các phiên tạo trực tiếp bằng `_store.Seed(new ReadingSession {...})` trong test cũ mà kỳ vọng được tính lượt: bổ sung version và telemetry giống helper. Chỉ đổi dữ liệu, không đổi assert. Chạy toàn bộ `CreatorStatisticsServiceTests` để xác nhận vẫn PASS với code cũ.
- [ ] **Step 2: Test fail.** Thêm 10 test ở spec mục 7.1. Dựng cấu hình bằng `_store.Seed(new PlanSettings { Id = PlanSettings.SingletonId, ... })` và `new PlanSettingsProvider(_store)`, giống test `MinimumReadSeconds` hiện có (khoảng dòng 534).
- [ ] **Step 3: Chạy** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorStatistics"`, các test mới phải FAIL.
- [ ] **Step 4: Implement** theo mục "Cần thêm".
- [ ] **Step 5: Chạy** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorStatistics|FullyQualifiedName~CreatorPayout|FullyQualifiedName~CreatorTier|FullyQualifiedName~BusinessReport"`, phải PASS. Nếu một test cũ hỏng vì mặc định mới cho phép 3 lượt/truyện/ngày, hoặc vì dữ liệu dựng ở test khác (`CreatorPayout`, `CreatorTier`) chưa có telemetry: **dừng và báo** tên test cùng lý do, không sửa kỳ vọng.
- [ ] **Step 6:** `dotnet build` phải 0 lỗi.

---

### Task 3: Mở lại truyện đã đọc xong thì bắt đầu từ trang 1

**Việc này làm gì (nói dễ hiểu):**
Hiện tại trẻ mở lại một truyện đã đọc xong sẽ thấy ngay trang cuối, nên muốn đọc lại phải tự lùi về đầu. Sau task này, nếu lần đọc trước đã xong, truyện mở lại từ trang 1, nhờ vậy lần đọc lại tự nhiên được tính là đọc hết. Nếu lần trước đang đọc dở thì vẫn mở ở trang đang dở như cũ.

**Cần thêm / còn thiếu:**
- Đã có: `StartAsync` tìm phiên đang mở (`open`), tạo phiên mới khi `open == null`, `GetOrCreateProgressAsync`, response `LastPage = progress.LastPageRead`.
- Cần thêm: khi `open == null`, **trước khi** thêm phiên mới, tìm phiên gần nhất (theo `StartedAt` giảm dần, `!IsDeleted`) của cùng `ChildProfileId` và `StoryId`. Phiên cũ còn mở từ hôm trước vừa bị chuyển sang `Abandoned` ở đầu hàm vẫn được tính là phiên gần nhất, và vì không phải `Completed` nên giữ trang đang dở; đúng ý spec mục 4.3. Nếu phiên gần nhất là `Completed` thì đặt `progress.LastPageRead = 1`, cập nhật `UpdatedAt`, và gọi `Update` khi progress đã tồn tại (progress mới tạo đã là trang 1).
- Còn thiếu / ngoài phạm vi: Frontend không cần đổi vì đã mở tại `started.lastPage`.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildReadingService.cs`
- Test: file test có sẵn dựng `ChildReadingService` và gọi `StartAsync` trong `tests/StoryPlatform.UnitTests/Features/ReadingSessions/` (ví dụ `ChildReadingLibraryLimitTests.cs` hoặc file test StartAsync khác; tìm bằng `grep -rln "StartAsync" tests/StoryPlatform.UnitTests/Features/ReadingSessions`). Nếu không có file phù hợp, tạo `ChildReadingRestartPageTests.cs` trong cùng thư mục, dựng service giống file có sẵn.

- [ ] **Step 1: Test fail.** 3 test ở spec mục 7.3: sau `Completed` thì `LastPage == 1`; sau `Abandoned` ở trang 4 thì `LastPage == 4`; resume phiên đang mở thì `LastPage` không đổi.
- [ ] **Step 2: Chạy** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ReadingSessions"`, test mới phải FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Chạy lại** filter Step 2 phải PASS; sau đó `dotnet test tests/StoryPlatform.UnitTests` toàn bộ phải PASS; `dotnet build` phải 0 lỗi.

---

### Task 4 (Claude): Review và tài liệu

**Việc này làm gì (nói dễ hiểu):**
Claude tự kiểm lại code Codex viết, chạy lại test, rồi cập nhật tài liệu để người đọc API và Admin biết luật mới.

**Cần thêm / còn thiếu:**
- Đã có: `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md` mục 7.3, bảng `revenue`, mục 10.2.
- Cần thêm: các thay đổi tài liệu ở spec mục 8.
- Còn thiếu / ngoài phạm vi: commit (người dùng tự làm).

- [ ] **Step 1:** `git status`, `git diff`; đối chiếu với spec; chạy lại các lệnh test ở spec mục 7.5.
- [ ] **Step 2:** Cập nhật tài liệu theo spec mục 8.
