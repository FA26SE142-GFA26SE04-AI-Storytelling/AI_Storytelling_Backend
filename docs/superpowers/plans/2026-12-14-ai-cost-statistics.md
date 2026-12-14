# Thống kê token và chi phí AI cho Admin — Implementation Plan

> **Cách thực thi:** theo `D:\University\Term9\SEP490\CLAUDE.md`: Codex làm từng Task, Claude review diff và tự chạy test sau mỗi Task. Các bước dùng checkbox (`- [ ]`). Không có bước commit, người dùng tự commit.

**Goal:** Admin nhập đơn giá VND cho token AI. Mỗi lần gọi AI được chụp chi phí theo giá lúc đó. Tab thống kê mới `ai-cost` cho thấy token, chi phí và số liệu để chỉnh ngân sách token mỗi lượt.

**Architecture:**
- `PlanSettings` có thêm 2 đơn giá.
- `StoryAiTokenRecorder` tính `CostVnd` và lưu vào từng dòng `story_ai_token_usages`.
- `TokenQuotaService` gán `CreditUsage.Settlement` ở mỗi chỗ chốt lượt.
- `AdminStatisticsService` có thêm partial `AiCost`, theo đúng mẫu tab Overview: `StatWindow`/`StatBuckets`, `ToPeriod`, `PaidInWindow`.

**Tech Stack:** .NET, EF Core (PostgreSQL; test dùng SQLite và `InMemoryUnitOfWork`), xUnit.

**Spec:** `docs/superpowers/specs/2026-12-14-ai-cost-statistics-design.md`. Đọc spec trước. Plan này chỉ chốt tên, chữ ký và test của từng Task.

## Global Constraints

- **Đơn giá:**
  - `PlanSettings.AiInputPricePerMillionTokensVnd` và `AiOutputPricePerMillionTokensVnd`: `decimal`, cột `decimal(18,2)`, mặc định `0`, khoảng hợp lệ `0`–`10000000`.
  - Check constraint `CK_plan_settings_ai_token_price`.
  - Lỗi khi ngoài khoảng: `400 "Đơn giá token AI phải từ 0 đến 10.000.000 đồng cho mỗi 1 triệu token."`
- **Chi phí của một dòng token:**
  - `StoryAiTokenUsage.CostVnd`: `decimal?`, cột `decimal(18,4)`.
  - Cả hai giá bằng 0 thì `null`.
  - Ngược lại: `Math.Round(in × giáVào / 1_000_000m + out × giáRa / 1_000_000m, 4, MidpointRounding.AwayFromZero)`.
- **Cách chốt lượt:**
  - `CreditUsage.Settlement` có kiểu `CreditSettlement?`, lưu dạng chuỗi.
  - Enum `CreditSettlement { Completed, ToppedUp, AbandonedCharged, Refunded }`.
  - Chỉ gán cho lượt có `Reason = StoryRequest`.
- **Gọi lỗi:** `HttpStatus` ngoài khoảng `200..299`.
- **Phân vị:** dùng nearest-rank, lấy phần tử thứ `ceil(p × n)` (đếm từ 1) sau khi sắp tăng dần. Trung vị dùng `p = 0.5`, p90 dùng `p = 0.9`.
- **Quyền:** tab dùng `Permissions.Admin.BusinessReportView`.
- **Test cũ:** chỉ được **thêm case** vào test cũ, cụ thể là thêm tab `ai-cost` vào `AdminStatisticsSharedTests.MissingDateCases`. Không được đổi kỳ vọng nào sẵn có. Test cũ hỏng thì dừng và báo.
- **Ngoài lề:** không đọc, in hay chép `appsettings.*.json`, `.env` hay connection string. Không commit, push hay tạo branch.

## Review Focus

1. **Đổi đơn giá làm đổi chi phí cũ.** Tab phải cộng `CostVnd` đã lưu, không nhân lại theo giá hiện tại. Test ở Task 4: hai dòng ghi với hai giá khác nhau cho tổng đúng bằng tổng hai `CostVnd`.
2. **Dòng chưa có giá bị coi là 0 đồng mà không báo.** Test ở Task 4: có dòng `CostVnd = null` thì `uncostedTokenShare > 0`, và truyện chứa dòng đó bị loại khỏi `costPerCompletedStoryVnd`.
3. **Truyện dùng thêm lượt bị đếm 2 lần hoặc thiếu token của lượt cũ.** Test ở Task 4: truyện có một lượt `ToppedUp` và một lượt `Completed` cho `completedStories = 1`, và token của truyện bằng tổng cả hai lượt.
4. **Chia cho 0 khi kỳ rỗng hoặc doanh thu bằng 0.** Test ở Task 4: kỳ rỗng thì mọi khoá bằng 0, không ném lỗi.
5. **Nhánh chốt lượt bị bỏ sót.** Mỗi nơi đặt `ConsumedAt`/`RefundedAt` cho lượt `StoryRequest` phải gán `Settlement`. Test ở Task 3, mỗi nhánh một test.

## Thứ tự và song song

- **Task 1** làm trước.
- **Task 2** (recorder) và **Task 3** (TokenQuotaService) chạy song song được, vì không đụng chung file.
- **Task 4** chạy sau Task 1. Task 4 chỉ đọc các cột mới, nên chạy song song với Task 2 và Task 3 được. Claude review Task 4 sau khi cả ba xong.
- **Task 5:** Claude cập nhật tài liệu sau khi code được duyệt.

---

### Task 1: Dữ liệu đơn giá, chi phí, cách chốt lượt

**Việc này làm gì (nói dễ hiểu):**
Thêm chỗ để Admin nhập giá tiền của token AI (tính bằng đồng cho mỗi 1 triệu token). Thêm cột lưu số tiền của từng lần gọi AI, và cột ghi mỗi lượt kết thúc theo cách nào. Seed có giá demo để màn hình thống kê có số ngay.

**Cần thêm / còn thiếu:**
- **Đã có:**
  - `PlanSettings` cùng DTO và service cấu hình Admin (`GET/PUT /api/v1/Payment/admin/settings`). Mẫu thêm trường mới chính là 2 trường ngân sách token vừa làm.
  - Bảng `story_ai_token_usages` và `credit_usages`.
- **Cần thêm:**
  - 2 cột đơn giá, kèm check constraint và validation.
  - Cột `CostVnd` và cột `Settlement`, cùng enum `CreditSettlement`.
  - Một migration.
  - Cập nhật seed 68 và 102.
- **Còn thiếu / ngoài phạm vi:**
  - Tính `CostVnd` lúc ghi thuộc Task 2.
  - Gán `Settlement` thuộc Task 3.
  - Màn hình nhập giá thuộc spec frontend.

**Files:**
- Create: `src/Core/StoryPlatform.Domain/Enums/CreditSettlement.cs`
- Create: migration `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AddAiCostStatistics.cs` (kèm `.Designer.cs`), và cập nhật `ApplicationDbContextModelSnapshot.cs`
- Modify:
  - `src/Core/StoryPlatform.Domain/Entities/PlanSettings.cs`, `StoryAiTokenUsage.cs`, `CreditUsage.cs`
  - `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/PlanSettingsConfiguration.cs`, `StoryAiTokenUsageConfiguration.cs`, `CreditUsageConfiguration.cs`
  - `src/Core/StoryPlatform.Application/Features/PlanBenefits/DTOs/PlanSettingsDtos.cs`, `Services/PlanSettingsService.cs`
  - `Database/Seed/68_plan_settings.sql`, `Database/Seed/102_story_ai_token_usages.sql`
- Test: `tests/StoryPlatform.IntegrationTests/Api/PlanBenefitsApiTests.cs`

**Interfaces:**
- Produces:
  - `PlanSettings.AiInputPricePerMillionTokensVnd` và `AiOutputPricePerMillionTokensVnd`, kiểu `decimal`.
  - `PlanSettingsDto`: thêm cùng 2 tên, kiểu `decimal`.
  - `UpdatePlanSettingsRequestDto`: thêm cùng 2 tên, kiểu `decimal?`. `null` giữ giá trị cũ.
  - `public const decimal MaxAiTokenPricePerMillionVnd = 10000000m;` trong `PlanSettingsService`.
  - `StoryAiTokenUsage.CostVnd` kiểu `decimal?`.
  - `CreditUsage.Settlement` kiểu `CreditSettlement?`.
- Lưu trữ:
  - Cột `Settlement`: `HasConversion<string>().HasMaxLength(32)`, nullable.
  - Seed 68: `7500` và `62500`, comment ghi "giá demo: gemini-2.5-flash $0.30/$2.50 × 25.000".
  - Seed 102: dòng 1 `CostVnd = 68.8750`, dòng 2 `CostVnd = 74.2500`.

- [ ] **Step 1: Viết test fail.** Thêm `PlanBenefitsApiTests.AdminConfiguresAiTokenPrices_DefaultUpdateOmitAndRange`, theo mẫu `AdminConfiguresAiTokenBudget_DefaultsUpdateLegacyOmitAndRange`:
  - GET trên DB test: 2 giá bằng `0`.
  - PUT `{ aiInputPricePerMillionTokensVnd: 7500, aiOutputPricePerMillionTokensVnd: 62500 }` → 200; GET thấy đúng 2 giá đó.
  - PUT bỏ trống 2 trường → 2 giá giữ nguyên.
  - PUT `0` và `10000000` → 200.
  - PUT `10000000.01` → 400 đúng message.
  - PUT `-1` → 400 đúng message.
- [ ] **Step 2: Chạy và thấy fail.** Lệnh: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~AdminConfiguresAiTokenPrices"`. Kỳ vọng: lỗi biên dịch hoặc FAIL.
- [ ] **Step 3: Cài đặt.**
  - Entity, configuration, DTO, validation như phần Interfaces.
  - Tạo migration: `dotnet ef migrations add AddAiCostStatistics --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api`.
  - Mở file migration và kiểm: chỉ có 4 cột mới (2 đơn giá, `CostVnd`, `Settlement`) và check constraint mới. Không có thay đổi nào khác.
  - Sửa seed 68 và 102.
- [ ] **Step 4: Chạy lại.**
  - Test ở Step 2.
  - `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~SeedDataAlignment"`.
  - `dotnet build StoryPlatform.sln`.
  - Kỳ vọng: PASS và 0 lỗi build.

---

### Task 2: Chụp chi phí khi ghi token

**Việc này làm gì (nói dễ hiểu):**
Mỗi lần Backend ghi số token của một lần gọi AI, nó tính luôn số tiền theo giá Admin đang đặt và lưu cùng dòng đó. Sau này Admin đổi giá thì chỉ các lần gọi sau mới theo giá mới; số tiền đã ghi không đổi. Chưa nhập giá thì để trống, không ghi 0 đồng.

**Cần thêm / còn thiếu:**
- **Đã có:** `StoryAiTokenRecorder.RecordAsync` ghi dòng trong scope riêng và nuốt mọi lỗi (`AI_TOKEN_RECORD_FAILED`). `IPlanSettingsProvider` đã có cache.
- **Cần thêm:**
  - Hàm tính chi phí thuần.
  - Recorder đọc giá từ `IPlanSettingsProvider` trong scope riêng, rồi gán `CostVnd`.
- **Còn thiếu / ngoài phạm vi:** dòng đã ghi trước tính năng này giữ `CostVnd = null` (không backfill).

**Files:**
- Modify: `src/Core/StoryPlatform.Infrastructure/AI/StoryAiTokenRecorder.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/TokenQuota/StoryAiTokenRecorderTests.cs`

**Interfaces:**
- Consumes: từ Task 1, `PlanSettings` có 2 giá và `StoryAiTokenUsage.CostVnd`.
- Produces: `public static decimal? ComputeCostVnd(int inputTokens, int outputTokens, decimal inputPricePerMillionVnd, decimal outputPricePerMillionVnd)` trên `StoryAiTokenRecorder`.

- [ ] **Step 1: Viết test fail.**
  - `ComputeCostVnd_TableCases` (Theory):
    - `(2100, 850, 7500, 62500)` → `68.8750`
    - `(2400, 900, 7500, 62500)` → `74.2500`
    - `(1, 1, 0, 0)` → `null`
    - `(1000, 1000, 0, 62500)` → `62.5000`
    - `(1, 0, 0.01, 0)` → `0.0000` (làm tròn 4 chữ số)
  - `Record_WithPrices_StoresCost`: provider trả `7500` / `62500`, ghi `(2100, 850)` → dòng có `CostVnd = 68.8750m`.
  - `Record_WithoutPrices_StoresNullCost`: provider trả giá mặc định → `CostVnd == null`.
  - Đăng ký `IPlanSettingsProvider` giả vào `ServiceCollection` mà các test recorder sẵn có đang dùng.
- [ ] **Step 2: Chạy và thấy fail.** Lệnh: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~StoryAiTokenRecorderTests"`.
- [ ] **Step 3: Cài đặt.**
  - Trong scope riêng: `scope.ServiceProvider.GetService<IPlanSettingsProvider>()`. Không có provider thì dùng `new PlanSettings()`, tức chi phí `null`.
  - Đọc cấu hình đặt bên trong khối `try` sẵn có.
- [ ] **Step 4: Chạy lại test ở Step 2, sau đó chạy** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~TokenQuota|FullyQualifiedName~AiTokenUsage"`. Kỳ vọng: PASS.

---

### Task 3: Ghi cách chốt lượt

**Việc này làm gì (nói dễ hiểu):**
Khi một lượt tạo truyện AI kết thúc, hệ thống ghi lại lượt đó kết thúc theo cách nào:
- AI làm xong truyện;
- người dùng dùng thêm lượt vì hết ngân sách;
- bỏ dở và bị trừ;
- được trả lại.

Nhờ vậy thống kê đếm được chính xác từng loại.

**Cần thêm / còn thiếu:**
- **Đã có:** 4 chỗ chốt lượt truyện trong `TokenQuotaService`:
  - `ConsumeStoryCreditAsync`;
  - nhánh trừ lượt cũ trong `TopUpStoryAiBudgetAsync`;
  - nhánh trừ trong `SettleStoryCreditAsync`;
  - `RefundUsagesAsync`.
- **Cần thêm:** gán `Settlement` ở đúng 4 chỗ đó, theo bảng trong spec mục 5.3.
- **Còn thiếu / ngoài phạm vi:**
  - Lượt lý do khác (`PublicSubmission`, `AdminDeduction`) để `null`. Lần hoàn lượt gửi duyệt trong `TokenQuotaService.Creator.cs` cũng không gán.
  - Không backfill dữ liệu cũ.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/TokenQuota/Services/TokenQuotaService.cs`, `TokenQuotaService.AiBudget.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/TokenQuota/TokenQuotaServiceTests.cs`

**Interfaces:**
- Consumes: từ Task 1, `CreditUsage.Settlement` và `CreditSettlement`.
- Produces: dữ liệu `Settlement` cho Task 4. Không có chữ ký mới.

- [ ] **Step 1: Viết test fail.** Thêm 5 test, dùng các helper sẵn có `HeldUsage`, `SpendTokens`, `BudgetSut`:
  - `Consume_SetsSettlementCompleted`
  - `TopUp_OldUsageSettlementToppedUp_NewUsageNull`
  - `Settle_OverThreshold_SetsAbandonedCharged`
  - `Settle_BelowThreshold_SetsRefunded`
  - `Release_LegacyHold_SetsRefunded` (qua `ReleaseStoryCreditAsync`)
- [ ] **Step 2: Chạy và thấy fail.** Lệnh: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Settlement"`.
- [ ] **Step 3: Cài đặt.** Gán `usage.Settlement` ngay cạnh dòng đặt `ConsumedAt` hoặc `RefundedAt` ở 4 chỗ trên. `RefundUsagesAsync` chỉ nhận lượt truyện nên gán `Refunded` cho mọi lượt nó nhận.
- [ ] **Step 4: Chạy lại test ở Step 2, sau đó chạy** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~TokenQuota|FullyQualifiedName~Outline|FullyQualifiedName~Trash|FullyQualifiedName~FailureFinalizer"`. Kỳ vọng: PASS, test cũ không đổi.

---

### Task 4: Tab thống kê `ai-cost`

**Việc này làm gì (nói dễ hiểu):**
Thêm một tab "Chi phí AI" vào thống kê của Admin. Tab có:
- Tổng token, tổng tiền, phần bị tốn vào lần gọi lỗi, chi phí so với doanh thu.
- Một truyện hoàn chỉnh thường tốn bao nhiêu token, đặt cạnh ngân sách hiện tại, để Admin chỉnh ngân sách.
- Bảng chia theo loại việc (dàn ý, nội dung…).
- Phân bố các lượt theo phần trăm ngân sách đã dùng.

Tab dùng cùng bộ lọc kỳ, cách nhóm và so sánh với kỳ trước như các tab khác.

**Cần thêm / còn thiếu:**
- **Đã có:**
  - Khung chung `AdminStatisticsBaseDto`, `StatWindow`/`StatBuckets`, `ToPeriod`, `PaidInWindow`/`TotalAmount`, `StatSeries`.
  - Quyền `BusinessReportView`.
  - Partial mẫu `AdminStatisticsService.Overview.cs` và `AiSafety.cs` (có lọc `Scopes`).
- **Cần thêm:**
  - DTO và query mới.
  - Partial `AiCost`.
  - Method trong interface.
  - Action `ai-cost` trong controller.
  - Hàm map endpoint sang nhóm việc.
- **Còn thiếu / ngoài phạm vi:**
  - Frontend.
  - Tối ưu truy vấn cho dữ liệu lớn (spec mục 10).

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/AdminStatistics/DTOs/AiCostStatsTabDtos.cs`
- Create: `src/Core/StoryPlatform.Application/Features/AdminStatistics/Services/AdminStatisticsService.AiCost.cs`
- Modify: `Features/AdminStatistics/Interfaces/IAdminStatisticsService.cs`, `src/Core/StoryPlatform.Api/Controllers/AdminStatisticsController.cs`
- Test:
  - Tạo `tests/StoryPlatform.UnitTests/Features/AdminStatistics/AiCostStatsTabTests.cs`.
  - Sửa `AdminStatisticsSharedTests.cs`: chỉ thêm case `ai-cost` vào `MissingDateCases` và thêm 1 nhánh trong `switch`.
  - Sửa `tests/StoryPlatform.IntegrationTests/Api/AdminStatisticsApiTests.cs`.
  - Cập nhật `tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json`.

**Interfaces:**
- Consumes: từ Task 1, `StoryAiTokenUsage.CostVnd`, `CreditUsage.Settlement`, 2 đơn giá trong `PlanSettings`.
- Produces:
  - Query và DTO:
    - `public class AiCostStatsQuery : AdminStatisticsQueryDto { public List<StoryScope> Scopes { get; set; } = []; }`
    - `public class AiCostStatsTabDto : AdminStatisticsBaseDto`. Ngoài các trường kế thừa, có 5 list `List<StatBreakdownRowDto>`: `ByOperationTokens`, `ByOperationCost`, `ByOutcome`, `ByScope`, `BudgetUsage`. Thêm trường `public AiCostBudgetSettingsDto CurrentBudget`.
    - `public class AiCostBudgetSettingsDto { int TokenBudgetPerCredit; int RefundMaxUsedPercent; decimal InputPricePerMillionVnd; decimal OutputPricePerMillionVnd; }`
  - `Task<AiCostStatsTabDto> GetAiCostAsync(AiCostStatsQuery query, CancellationToken cancellationToken = default)` trong `IAdminStatisticsService`.
  - `public static string AiOperationOf(string endpoint)` trên `AdminStatisticsService`. Trả về một trong các khoá `outline`, `content`, `vocabulary`, `quiz`, `listening`, `grayZone`, `other`, theo bảng ở spec mục 5.4.
  - Controller: `[HttpGet("ai-cost")]`, `[HasPermission(Permissions.Admin.BusinessReportView)]`, message `"Lấy thống kê chi phí AI thành công."`.
- Khoá dữ liệu:
  - Khoá Summary và Series đúng như spec mục 5.4.
  - Khoá `BudgetUsage` có đủ 5 dòng theo thứ tự `lt10`, `10to30`, `30to50`, `50to100`, `exhausted`, kể cả dòng có giá trị 0.
  - Khoá `ByOutcome`: `success`, `failed`.
  - Khoá `ByScope`: `Parent`, `Creator`.
  - `ByOperation*` chỉ chứa nhóm có giá trị khác 0.
- Chuỗi thời gian: `PreviousSeries` chỉ có khi `compare=true`, giống các tab khác.

- [ ] **Step 1: Viết test fail.** Trong `AiCostStatsTabTests`, dựng dữ liệu bằng `InMemoryUnitOfWork`, theo mẫu `AiSafetyStatsTabTests`:
  - `EmptyPeriod_AllZero_NoException`: mọi khoá Summary bằng 0; `BudgetUsage` đủ 5 dòng, giá trị 0.
  - `Totals_FailedShare_Cost_Uncosted`:
    - 3 dòng: `(1000+0, 200, cost 10)`, `(500+500, 502, cost 20)`, `(1000+0, 200, cost null)`.
    - Kỳ vọng: `totalTokens = 3000`, `failedTokenShare = 0.3333`, `totalCostVnd = 30`, `uncostedTokenShare = 0.3333`.
  - `CostKeepsRecordedPrice`: hai dòng ghi sẵn `CostVnd` 7.5 và 15 (giá khác nhau), cấu hình hiện tại có giá khác. Kỳ vọng `totalCostVnd = 23` (làm tròn 0 chữ số từ 22.5, `AwayFromZero`).
  - `CostToRevenueRate`: payment `Paid` 100000 trong kỳ, chi phí 2500 → `0.025`. Không có doanh thu thì `0`.
  - `CompletedStories_MedianP90_CostPerStory`:
    - 10 truyện có lượt `Completed`, token lần lượt `1000, 2000, …, 10000`.
    - Kỳ vọng `completedStories = 10`, `medianTokensPerStory = 5000`, `p90TokensPerStory = 9000`.
    - Thêm `SingleStory_MedianEqualsP90`: n = 1 thì cả hai bằng token của truyện đó.
  - `CostPerStory_ExcludesStoriesWithUncostedRows`: 2 truyện `Completed`. Truyện A có chi phí 100. Truyện B có một dòng `CostVnd = null`. Kỳ vọng `costPerCompletedStoryVnd = 100`, `completedStories = 2`, và token của B vẫn được tính vào trung vị.
  - `ToppedUpStory_CountedOnce_TokensSummed`: truyện có lượt `ToppedUp` (10000 token) và lượt `Completed` (3000 token). Kỳ vọng `completedStories = 1`, `toppedUp = 1`, token của truyện = 13000.
  - `BudgetUsage_Boundaries`: 8 lượt có ngân sách 100000, đều đã chốt trong kỳ (`RefundedAt` hoặc `ConsumedAt` trong kỳ). Số token đã dùng lần lượt là `9999, 10000, 29999, 30000, 49999, 50000, 99999, 100000`. Kỳ vọng `lt10 = 1`, `10to30 = 2`, `30to50 = 2`, `50to100 = 2`, `exhausted = 1`. Đồng thời `budgetExhausted = 1`.
  - `Abandoned_Counts`: một lượt `AbandonedCharged`, một lượt có ngân sách bị `Refunded`, một lượt legacy bị `Refunded` (không ngân sách). Kỳ vọng `abandonedCharged = 1`, `abandonedRefunded = 1`.
  - `AiOperationOf_Map` (Theory): mỗi endpoint trong bảng spec mục 5.4 ra đúng khoá; `api/ai/unknown` ra `other`.
  - `ScopesFilter_Creator_OnlyCreatorRows`.
  - `Compare_ReturnsPreviousValues`.
  - `CurrentBudget_FromSettings`.
  - Thêm `ai-cost` vào `AdminStatisticsSharedTests.MissingDateCases`.
  - Integration `AdminStatisticsApiTests.AiCost_AdminOk_OthersForbidden`:
    - Admin → 200, Summary có đủ khoá.
    - Moderator → 403. User → 403.
    - Không token → 401.
- [ ] **Step 2: Chạy và thấy fail.** Lệnh: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~AiCostStatsTab|FullyQualifiedName~AdminStatisticsShared"`.
- [ ] **Step 3: Cài đặt.**
  - Viết theo cấu trúc của `AdminStatisticsService.Overview.cs`: một `span` bao cả kỳ trước, tải dữ liệu một lần, rồi một hàm `ValuesFor(StatWindow)` tính Summary cho mỗi kỳ.
  - Lọc `Scopes` qua `Story.Scope` như tab `AiSafety`.
  - Tỷ lệ làm tròn 4 chữ số; tiền làm tròn 0 chữ số; cả hai dùng `MidpointRounding.AwayFromZero`.
  - `CurrentBudget` lấy từ `_planSettings?.GetAsync()`, không có thì dùng `new PlanSettings()`.
- [ ] **Step 4: Chạy lại.**
  - Test ở Step 2.
  - `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~AdminStatisticsApiTests"`.
  - Cập nhật snapshot quyền bằng `UPDATE_AUTHZ_SNAPSHOT=1`. Diff chỉ được thêm `AdminStatisticsController.AiCost`.
  - Cuối cùng chạy toàn bộ `dotnet test tests/StoryPlatform.UnitTests`.
  - Kỳ vọng: PASS.

---

### Task 5 (Claude): Tài liệu

**Việc này làm gì (nói dễ hiểu):**
Cập nhật hướng dẫn để người đọc biết Admin nhập giá token ở đâu và xem chi phí AI ở đâu, kèm các test case để kiểm tay.

**Cần thêm / còn thiếu:**
- **Đã có:**
  - Mục 2.6 trong `docs/HUONG_DAN_SU_DUNG_API_LUONG_2.md`.
  - Trang `docs/api/story-ai-budget-api-test-guide.html` dựng từ template.
- **Cần thêm:**
  - Hai đơn giá trong đoạn cấu hình Admin, và một câu dẫn sang tab `ai-cost`.
  - Một nhóm mới trong trang test: API `ai-cost` và trường hợp đơn giá. Kết quả mong đợi tính từ seed 102 với giá demo: tổng `6250` token, `uncostedTokenShare = 0`, `totalCostVnd = 143`, `failedTokenShare = 0.472`.
- **Còn thiếu / ngoài phạm vi:** spec frontend (spec mục 9).

**Files:**
- Modify: `docs/HUONG_DAN_SU_DUNG_API_LUONG_2.md`, `docs/api/story-ai-budget-api-test-guide.html`

- [ ] **Step 1:** Viết hai phần trên.
- [ ] **Step 2:** Mở trang test trong trình duyệt và kiểm:
  - Không có lỗi console.
  - Số API và số test case đúng với dữ liệu đã viết.
  - Request dựng ra dùng `admin_demo` và URL `/api/v1/AdminStatistics/ai-cost?...`.

## Sau khi Codex làm xong (Claude)

- Review diff từng Task so với spec.
- Kiểm migration chỉ có 4 cột và 1 constraint mới.
- Tự chạy:
  - `dotnet build StoryPlatform.sln`
  - `dotnet test tests/StoryPlatform.UnitTests`
  - `dotnet test tests/StoryPlatform.IntegrationTests`
- Ghi lệch so với plan vào mục "Ghi chú triển khai" ở cuối file này.

## Ghi chú triển khai Task 1 (2026-12-14)

Claude code thay Codex. Codex hết hạn mức tới 06/01/2027; người dùng cho phép bằng tin nhắn "Claude code Task 1". Lệch so với plan:

- **Check constraint ép kiểu số thực.** `CK_plan_settings_ai_token_price` dùng `CAST("…" AS DOUBLE PRECISION) BETWEEN 0 AND 10000000`.
  - Lý do: SQLite (DB của test API) lưu decimal dạng TEXT, nên so trực tiếp `"7500.0" BETWEEN 0 AND 10000000` thành so chuỗi và sai.
  - Trên PostgreSQL, `double precision` đủ chính xác để chặn `10000000.01`.
  - Validation ở service vẫn chặn ngoài khoảng trước khi xuống DB.
- **Migration `20261214045410_AddAiCostStatistics`.** Có 4 cột và 1 constraint như plan. Ngoài ra có `UpdateData` đặt 2 giá bằng 0 cho dòng `HasData` id 1 của `plan_settings`. EF sinh tự động và nó không đụng cột cũ.
- **Seed 68** có thêm comment ghi giá demo. Seed 102 có thêm comment về cách tính chi phí.

## Ghi chú triển khai Task 2–4 (2026-12-14)

Claude code thay Codex (Codex hết hạn mức tới 06/01/2027), người dùng cho phép trong tin nhắn "Claude code Task 2-4".

- **Task 2:** `StoryAiTokenRecorder.ComputeCostVnd` là hàm tĩnh. Recorder lấy `IPlanSettingsProvider` trong scope riêng của nó bằng `GetService`; provider đăng ký `Scoped` ở `Application/DependencyInjection.cs`, nên luôn lấy được khi chạy thật. Khi thiếu provider thì dùng `new PlanSettings()`, tức là giá 0, chi phí null. Lỗi đọc giá nằm trong cùng `try`, nên vẫn chỉ ghi log `AI_TOKEN_RECORD_FAILED`.
- **Task 3:** gán `Settlement` ở 4 chỗ đúng như plan. `RefundUsagesAsync` chỉ nhận lượt `StoryRequest`; cả hai nơi gọi đều lọc trước. Không đụng chỗ trả lượt của `TokenQuotaService.Creator.cs`.
- **Task 4:**
  - Số liệu lượt (budgetExhausted, toppedUp, abandoned*, BudgetUsage) lọc theo thời điểm chốt `ConsumedAt ?? RefundedAt`, chỉ tính lượt có `TokenBudget`.
  - Token đã dùng của một lượt là tổng mọi lần gọi gắn với lượt đó, không lọc theo kỳ.
  - Truyện hoàn thành tính token trên mọi lượt có ngân sách của truyện, kể cả lượt cũ đã dùng thêm (test `ToppedUpStory_CountedOnce_TokensSummed`).
  - `costToRevenueRate` dùng doanh thu toàn hệ thống trong kỳ, không lọc theo phạm vi.
  - `ByOperation*` bỏ nhóm có giá trị 0. `ByOutcome`, `ByScope` và `BudgetUsage` luôn đủ dòng.
  - Series chỉ có 3 khoá `tokens`, `failedTokens`, `costVnd`.
- **Kiểm chứng:**
  - Build: 0 lỗi.
  - Unit: 6944/6944 pass.
  - Integration: 330 pass, 27 skip, 0 fail.
  - Snapshot phân quyền chỉ thêm `AdminStatisticsController.AiCost#GET ai-cost` → Administrator.
