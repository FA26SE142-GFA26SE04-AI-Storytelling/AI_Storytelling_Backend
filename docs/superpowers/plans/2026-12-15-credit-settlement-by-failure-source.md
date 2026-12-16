# Trả, giữ, trừ lượt AI theo nguồn lỗi (Backend) — Implementation Plan

> **Cách thực thi:** theo `D:\University\Term9\SEP490\CLAUDE.md`, Codex làm từng Task, Claude review diff và tự chạy test sau mỗi Task. Steps dùng checkbox (`- [ ]`). Không có bước commit: người dùng tự commit.

**Goal:** Lượt AI được trả, giữ hay trừ theo nguồn lỗi (hệ thống, người dùng, chưa rõ) thay cho ngưỡng 30% token.

**Architecture:** Khi job AI lỗi, service phân loại mã lỗi. Nếu nội dung bị chặn, service quét riêng phần người dùng nhập để biết lỗi do ai. Finalizer lưu nguồn lỗi và loại token của job ra khỏi ngân sách. `TokenQuotaService` chốt lượt dựa trên job gần nhất.

**Tech Stack:** .NET 8, EF Core (PostgreSQL; test dùng SQLite), xUnit, Moq.

**Spec:** `docs/superpowers/specs/2026-12-15-credit-settlement-by-failure-source-design.md`. Đọc spec trước; plan chỉ ghi phần spec chưa chốt tới mức tên và chữ ký.

## Global Constraints

- "Job AI" trong plan này là job có `Operation` thuộc `GenerateOutline`, `RegenerateOutline`, `GenerateContent`.
- `FailureSource` là `null` hoặc `Unknown` thì xử lý như `System`.
- Khoá thử lại: 5 job lỗi liên tiếp, 60 phút, là hằng số trong code.
- Lượt có `TokenBudget == null` giữ đúng hành vi cũ ở mọi nơi, kể cả không bị khoá thử lại.
- Không nới lỏng, bỏ qua hay đổi thứ tự guardrail, kiểm duyệt hoặc bước người duyệt.
- Chỉ lưu loại vi phạm. Không lưu hay log nguyên văn nội dung, trích dẫn.
- Migration chỉ thêm cột. Không xoá cột `AiCreditRefundMaxUsedPercent`, không sửa seed.
- Chỉ được đổi kỳ vọng của test cũ thuộc danh sách ở spec mục 7, và phải liệt kê từng test kèm lý do. Test cũ khác hỏng thì dừng và báo.
- Không đọc, in hay chép `appsettings.*.json`, `.env` hay connection string. Không commit, push hay tạo branch.

## Review Focus

1. **Bước xác định nguồn lỗi bị treo hoặc ném lỗi:** job vẫn phải được đánh dấu thất bại, nguồn là `Unknown`. Test ở Task 1.
2. **Truyện lỗi do AI bị trừ lượt nhầm:** quét phần người dùng nhập ra `Safe` hoặc `GrayZone` thì không bao giờ trừ ngay. Test ở Task 1 và Task 2.
3. **Job lỗi cũ chưa có nguồn lỗi:** người dùng bỏ truyện thì được trả lượt. Test ở Task 2.
4. **Phụ huynh xoá truyện đã viết xong:** lượt đã trừ rồi, không trả và không trừ lần nữa. Test ở Task 2.
5. **Client cũ còn gửi `aiCreditRefundMaxUsedPercent`:** vẫn lưu được cài đặt, trường đó bị bỏ qua. Test ở Task 3.

## Thứ tự

Task 1 → Task 2 → Task 3, làm tuần tự vì cùng sửa `OutlineService.cs` và `TokenQuotaService`. Sau Task 3 mới làm plan web.

---

### Task 1: Biết lỗi do ai

**Việc này làm gì (nói dễ hiểu):**
Mỗi khi AI làm hỏng một bước, hệ thống ghi lại lỗi do hệ thống, do yêu cầu của người dùng, hay chưa rõ. Với truyện bị chặn vì không hợp với trẻ, hệ thống kiểm tra riêng phần người dùng đã nhập để không đổ lỗi nhầm. Token của bước lỗi không do người dùng sẽ không tính vào ngân sách của họ.

**Cần thêm / còn thiếu:**
- Đã có: mã lỗi trên job; token gắn với từng job; bộ lọc `IGrayZoneEvaluator`; hai finalizer đánh dấu job thất bại.
- Cần thêm: cột nguồn lỗi và loại vi phạm; cờ loại token khỏi ngân sách; bộ phân loại mã lỗi; bộ xác định nguồn khi bị chặn; thử lại an toàn hơn khi AI tự viết lệch.
- Còn thiếu / ngoài phạm vi: đổi cách trả lượt khi bỏ truyện và khoá thử lại (Task 2); trả nguồn lỗi ra API (Task 3).

**Files:**
- Create: `src/Core/StoryPlatform.Domain/Enums/GenerationFailureSource.cs`
- Create: `src/Core/StoryPlatform.Application/Features/GenerationFailures/GenerationFailure.cs`, `GenerationFailureClassifier.cs`, `BlockedContentAttributor.cs`
- Create: migration `AddGenerationFailureSource`
- Modify: `StoryGenerationJob.cs`, `StoryAiTokenUsage.cs` (Domain/Entities) và hai file configuration tương ứng
- Modify: `IOutlineService.cs`, `IContentGenerationService.cs` (interface finalizer), `OutlineJobFailureFinalizer.cs`, `ContentGenerationJobFailureFinalizer.cs`
- Modify: `OutlineService.cs`, `ContentGenerationService.cs`, `StoryPlatform.Application/DependencyInjection.cs`
- Modify: `TokenQuotaService.AiBudget.cs` (chỉ `GetUsedTokensAsync`)
- Test: tạo `tests/StoryPlatform.UnitTests/Features/GenerationFailures/GenerationFailureClassifierTests.cs`, `BlockedContentAttributorTests.cs`; sửa `StoryAiBudgetFinalizerTests.cs`, `OutlineServiceBranchTests.TokenBudget.cs`, `TokenQuotaServiceTests.cs`

**Interfaces:**
- Produces:
  - `public enum GenerationFailureSource { System, User, Unknown }`
  - `StoryGenerationJob.FailureSource : GenerationFailureSource?` (lưu dạng chuỗi, tối đa 20), `StoryGenerationJob.FailureCategories : string?` (tối đa 200, các loại cách nhau bằng dấu phẩy, dài quá thì cắt ở ranh giới loại)
  - `StoryAiTokenUsage.ExcludedFromBudget : bool` (mặc định `false`)
  - `public sealed record GenerationFailure(string ErrorCode, GenerationFailureSource Source, IReadOnlyList<string> Categories)` với `static GenerationFailure FromCode(string errorCode)`
  - `public static class GenerationFailureClassifier { static bool NeedsAttribution(string errorCode); static GenerationFailureSource SourceOf(string errorCode); }`. `SourceOf` trả `Unknown` cho mã cần xác định, còn lại `System`.
  - `public interface IBlockedContentAttributor { Task<GenerationFailure> AttributeAsync(StoryGenerationJob job, string errorCode, IReadOnlyList<string> blockedCategories, CancellationToken ct); }`
  - Cả hai interface finalizer thêm overload `Task MarkFailedAsync(int jobId, string expectedConcurrencyToken, GenerationFailure failure, CancellationToken cancellationToken = default)`, có **default implementation** gọi overload cũ bằng `failure.ErrorCode`, để các fake trong test cũ vẫn biên dịch.

**Quyết định:**
- Mã cần xác định: `MODERATION_HARD_BLOCK`, `OUTLINE_BLOCKED_CONTENT`, `OUTLINE_RESTRICTED_CONTENT`, `OUTLINE_CONTAINS_PII`, `OUTLINE_PROMPT_LEAKAGE`, `OUTLINE_GRAY_ZONE_UNRESOLVED`, `CONTENT_SAFETY_BLOCKED`, `CONTENT_SAFETY_SCORE_NOT_MET`. `CONTENT_SAFETY_SCORE_UNAVAILABLE` là `System`.
- Service chỉ gọi overload mới khi `NeedsAttribution` đúng **và** là job AI. Trường hợp khác gọi overload cũ như hiện nay. Trong finalizer thật, overload cũ chuyển tiếp sang overload mới bằng `GenerationFailure.FromCode`.
- Loại vi phạm của lần chặn gốc đi theo exception qua `exception.Data["BlockedCategories"]` (`string[]`), cùng kiểu với `Data["ValidationCode"]` đang có.
- Attributor quét với `Phase = "phase2"`. Các phần: `topic`, `lesson`, `setting`, `character:{i}`; bỏ phần trống. Nếu phiên bản gốc (`BaseStoryVersionId`) có `EditType == HumanEdited` thì thêm `title`, `opening`, `development`, `ending`. Từ cấm lấy từ snapshot, cùng cách với `OutlineService.PolicyTerms` (đổi hàm này thành `internal static` để dùng chung).
- Attributor giới hạn 20 giây bằng `CancellationTokenSource`. Mọi exception của nó đều cho `Unknown` và chỉ log mã cùng id.
- `EnsureLatestOutlineNotHardBlockedAsync` chỉ ném 409 khi `FailureSource == User`.
- Job dàn ý mới đặt `StrongSafetyGuidance = true` ở lần gọi đầu khi job dàn ý liền trước của truyện thất bại với mã cần xác định.

- [ ] **Step 1: Viết test fail**
  - `SourceOf_KnownCodes`: 8 mã ở trên cho `Unknown`; `AI_TIMEOUT`, `CONTENT_QUALITY_NOT_MET`, `CONTENT_SAFETY_SCORE_UNAVAILABLE`, `ABC_XYZ` cho `System`.
  - `Attribute_*`: `HardBlock` trùng loại cho `User`; `HardBlock` khác loại cho `Unknown`; `HardBlock` khi danh sách gốc rỗng cho `User`; `Safe` cho `System`; `GrayZone`, evaluator ném lỗi, evaluator treo quá giới hạn (cho phép truyền thời hạn ngắn qua constructor), thiếu `AcceptedInputJson` cho `Unknown`.
  - `Attribute_IncludesHumanEditedOutlineOnly`: có phần `opening` khi `HumanEdited`, không có khi `AiRefined`.
  - `MarkFailed_SystemFailure_KeepsHoldAndExcludesTokens`: lượt không có `ConsumedAt`/`RefundedAt`, mọi dòng token của job có `ExcludedFromBudget == true`, dòng của job khác giữ `false`.
  - `MarkFailed_UserHardBlockOnInitialOutline_ChargesNow`: `Settlement == AbandonedCharged`, lô không được cộng, dù chỉ dùng 1 token.
  - `MarkFailed_UnknownHardBlockOnInitialOutline_KeepsHold`.
  - `MarkFailed_UserBlockOnContent_KeepsHoldAndCountsTokens`.
  - `Retry_AfterSystemHardBlock_IsAllowedWithStrongGuidance` và `Retry_AfterUserHardBlock_Throws` (`OUTLINE_INPUT_CHANGE_REQUIRED`).
  - `ProcessNext_AttributorThrows_StillMarksFailed`.
  - `ProcessNext_HardBlock_DoesNotPersistOutline`: nguồn `System` vẫn không tạo `StoryVersion`.
  - `GetUsedTokens_IgnoresExcludedRows`: dòng 300000 bị loại và dòng 1000 thì trả `1000`.
- [ ] **Step 2: Chạy để thấy fail**

  Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~GenerationFailures|FullyQualifiedName~StoryAiBudgetFinalizer|FullyQualifiedName~OutlineServiceBranch"`
  Expected: FAIL (lỗi biên dịch vì chưa có kiểu mới, rồi fail theo hành vi).
- [ ] **Step 3: Thêm entity, configuration và migration `AddGenerationFailureSource`.** Ba `AddColumn`, không có lệnh khác.
- [ ] **Step 4: Viết classifier, attributor, đăng ký DI (`Scoped`).**
- [ ] **Step 5: Sửa finalizer.** Trong cùng transaction: lưu nguồn và loại vi phạm; nguồn khác `User` thì đặt `ExcludedFromBudget` cho các dòng có `GenerationJobId == jobId`. `GenerateOutline` + `MODERATION_HARD_BLOCK` + `User` thì trừ các lượt đang giữ có ngân sách. Lượt không ngân sách vẫn trả như cũ.
- [ ] **Step 6: Sửa `OutlineService`, `ContentGenerationService`, `GetUsedTokensAsync`.** Gọi attributor trong khối `catch`, sau khi `AiUsageContext` đã đóng.
- [ ] **Step 7: Chạy lại lệnh Step 2.** Expected: PASS.
- [ ] **Step 8: Chạy `dotnet build` và `dotnet test tests/StoryPlatform.UnitTests`.** Expected: 0 lỗi, tất cả pass.

---

### Task 2: Chốt lượt và khoá thử lại

**Việc này làm gì (nói dễ hiểu):**
Khi người dùng bỏ truyện, hệ thống nhìn bước AI gần nhất: nếu AI chưa tạo gì hoặc hệ thống bị lỗi thì trả lượt, còn lại thì trừ. Phụ huynh đưa truyện vào thùng rác cũng được xử lý ngay thay vì chờ 7 ngày. Nếu hệ thống lỗi 5 lần liên tiếp, nút thử lại tạm khoá 60 phút để không tốn tiền AI vô ích.

**Cần thêm / còn thiếu:**
- Đã có: `SettleStoryCreditAsync` và các nơi gọi khi từ chối dàn ý, nhà sáng tạo xoá nháp, dọn lượt quá hạn; `HoldStoryCreditForRetryAsync` là cửa chung của mọi lần thử lại.
- Cần thêm: quy tắc chốt theo job gần nhất; chốt lượt khi phụ huynh đưa truyện vào thùng rác; khoá thử lại; `RetryAvailableAt`.
- Còn thiếu / ngoài phạm vi: bỏ trường phần trăm khỏi cài đặt (Task 3). Kiểm duyệt viên chặn vẫn trả lượt như cũ, không sửa.

**Files:**
- Modify: `TokenQuotaService.AiBudget.cs`, `TokenQuotaService.cs`, `StoryAiBudgetDto.cs`
- Modify: `OutlineService.cs` (`RejectAsync`), `CreatorStoryTrashService.cs`, `ParentStoryTrashService.cs`
- Test: `TokenQuotaServiceTests.cs`, `OutlineServiceBranchTests.TokenBudget.cs`, `Wave3StoryTrashTests.cs`, `ParentManualApiFlowTests.cs`, `tests/StoryPlatform.IntegrationTests/Api/StoryAiBudgetApiTests.cs`

**Interfaces:**
- Consumes: `StoryGenerationJob.FailureSource`, `GetUsedTokensAsync` (đã bỏ dòng bị loại) từ Task 1.
- Produces:
  - `public static Task<StoryCreditSettlement> SettleStoryCreditAsync(IUnitOfWork unitOfWork, int storyId, CancellationToken ct)` (bỏ tham số phần trăm; bản instance giữ chữ ký)
  - `public static Task<bool> IsRefundableOnAbandonAsync(IUnitOfWork unitOfWork, int storyId, CancellationToken ct)`
  - `public static Task<DateTime?> RetryAvailableAtAsync(IUnitOfWork unitOfWork, int storyId, DateTime now, CancellationToken ct)`; trả `null` nếu không bị khoá
  - `public const string RetryCooldownCode = "AI_RETRY_COOLDOWN"; public const int MaxConsecutiveSystemFailures = 5; public static readonly TimeSpan RetryCooldown = TimeSpan.FromMinutes(60);`
  - `StoryAiBudgetDto.RetryAvailableAt : DateTime?`
- Xoá: `RefundMaxUsedPercentAsync`, `IsRefundable`.

**Quyết định:**
- "Job gần nhất" là job AI có `Id` lớn nhất, bỏ qua `Cancelled`.
- Được trả khi không có job nào, hoặc job đó `Failed` và `FailureSource != User`.
- Chuỗi lỗi đếm từ job mới nhất ngược về; dừng ở job đầu tiên không phải `Failed`, hoặc `Failed` do `User`.
- Khoá khi `now < CompletedAt + 60 phút`; đúng 60 phút thì mở. `CompletedAt` null thì không khoá.
- Kiểm tra khoá nằm trong `HoldStoryCreditForRetryAsync`, sau khi lấy khoá tài khoản, chỉ khi truyện đang giữ lượt có ngân sách, và **trước** kiểm tra hết ngân sách. Message: `Hệ thống AI đang gặp sự cố. Lượt của bạn vẫn được giữ, hãy thử lại sau ít phút.`
- `ParentStoryTrashService` nhận thêm `ITokenQuotaService? tokenQuota = null` ở **cuối** constructor, gọi `SettleStoryCreditAsync` trong transaction hiện có, sau mọi kiểm tra chặn.

- [ ] **Step 1: Viết test fail**
  - `Settle_NoJob_Refunds`; `Settle_LatestFailed_{System,Unknown,null}_Refunds`; `Settle_LatestFailedByUser_Charges`; `Settle_LatestCompleted_Charges` với đúng 1 token đã dùng.
  - `Settle_CompletedThenSystemFailure_Refunds`; `Settle_LegacyHold_AlwaysRefunds`.
  - `RetryAvailableAt_*`: 4 lỗi cho `null`; 5 lỗi, lỗi cuối 59 phút trước cho `CompletedAt + 60 phút`; đúng 60 phút cho `null`; 5 lỗi có 1 lỗi `User` ở giữa cho `null`; job `Completed` nằm sau 5 lỗi cho `null`.
  - `HoldForRetry_InCooldown_Throws409` với `ErrorCode == "AI_RETRY_COOLDOWN"` và lượt vẫn đang giữ; `HoldForRetry_LegacyHold_NoCooldown`.
  - `Budget_SystemFailuresDoNotExhaust`: 300000 token bị loại trên ngân sách 250000 cho `Exhausted == false`.
  - `Reject_AfterOutlineCompleted_ChargesCredit`.
  - `CreatorTrash_AfterSystemFailure_Refunds`; `ParentTrash_AfterSystemFailure_Refunds`; `ParentTrash_AfterOutlineCompleted_Charges`; `ParentTrash_AlreadyConsumed_NoChange`; `ParentTrash_Blocked_DoesNotSettle`.
  - `ReleaseStaleHolds_UsesLatestJobRule`: một truyện trả và có thông báo, một truyện trừ và không có thông báo.
- [ ] **Step 2: Chạy để thấy fail**

  Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~TokenQuota|FullyQualifiedName~StoryTrash|FullyQualifiedName~OutlineServiceBranch|FullyQualifiedName~ParentManualApiFlow"`
  Expected: FAIL.
- [ ] **Step 3: Sửa `TokenQuotaService` theo Interfaces và Quyết định.** `BudgetOf` nhận `refundOnAbandon` và `retryAvailableAt` đã tính sẵn.
- [ ] **Step 4: Sửa ba nơi gọi và `ParentStoryTrashService`.**
- [ ] **Step 5: Chạy lại lệnh Step 2.** Expected: PASS.
- [ ] **Step 6: Chạy `dotnet build`, `dotnet test tests/StoryPlatform.UnitTests` và `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~StoryAiBudget|FullyQualifiedName~Outline"`.** Expected: tất cả pass.

---

### Task 3: API, cài đặt và thống kê

**Việc này làm gì (nói dễ hiểu):**
Đưa nguồn lỗi ra API để web báo đúng cho người dùng. Bỏ ô "dưới 30%" khỏi cài đặt vì không còn dùng. Admin xem được trong kỳ có bao nhiêu lỗi do hệ thống, do người dùng và chưa rõ.

**Cần thêm / còn thiếu:**
- Đã có: `LastErrorCode` ở tiến độ dàn ý và nội dung; `GET /AdminStatistics/ai-cost`; `GET/PUT /Payment/admin/settings`.
- Cần thêm: `LastErrorSource`; `FailuresBySource`; thống kê ngân sách bỏ token bị loại.
- Còn thiếu / ngoài phạm vi: giao diện (plan web); tài liệu API (Claude làm sau khi code xong).

**Files:**
- Modify: `OutlineDtos.cs`, `ContentGenerationDtos.cs`, `OutlineService.cs` (`ToProgress`), `ContentGenerationService.cs` (`GetProgressAsync`)
- Modify: `PlanSettingsDtos.cs`, `PlanSettingsService.cs`, `PlanSettings.cs` (chỉ ghi chú cột không còn dùng)
- Modify: `AiCostStatsTabDtos.cs`, `AdminStatisticsService.AiCost.cs`
- Test: `AiCostStatsTabTests.cs`, `OutlineServiceBranchTests.cs`, `ContentGenerationServiceTests.cs`, `PlanBenefitsApiTests.cs`, `AdminStatisticsApiTests.cs`

**Interfaces:**
- Consumes: `StoryGenerationJob.FailureSource`, `StoryAiTokenUsage.ExcludedFromBudget`.
- Produces (JSON):
  - `lastErrorSource : "system" | "user" | "unknown" | null` trên `OutlineProgressDto` và `ContentGenerationProgressDto`. Có giá trị đúng khi `lastErrorCode` có giá trị; job cũ chưa có nguồn thì trả `"unknown"`.
  - `failuresBySource` trên `AiCostStatsTabDto`, cùng kiểu `StatBreakdownRowDto` với `byOutcome`. Luôn đủ 3 dòng theo thứ tự `system` "Hệ thống", `user` "Người dùng", `unknown` "Chưa rõ".
- Xoá: `AiCreditRefundMaxUsedPercent` khỏi DTO đọc/ghi và validation của cài đặt; `CurrentBudget.RefundMaxUsedPercent`.

**Quyết định:**
- `failuresBySource` đếm job AI `Failed` có `CompletedAt` trong kỳ, theo bộ lọc phạm vi. `null` tính vào `unknown`.
- Chỉ `budgetExhausted` và `budgetUsage` bỏ dòng `ExcludedFromBudget`. Tổng token, chi phí, trung vị và p90 giữ nguyên cách tính.

- [ ] **Step 1: Viết test fail**
  - `GetProgress_FailedJob_ReturnsErrorSource` cho cả dàn ý và nội dung: `User` cho `"user"`, `null` cho `"unknown"`; không lỗi thì `null`.
  - `AiCost_FailuresBySource_CountsJobsInWindow`: 2 `System`, 1 `User`, 1 `null`, 1 ngoài kỳ và 1 job ảnh lỗi cho `2, 1, 1`.
  - `AiCost_FailuresBySource_RespectsScope`.
  - `AiCost_BudgetUsage_IgnoresExcludedTokens`: 260000 token bị loại và 10000 token thường trên ngân sách 250000 cho nhóm `lt10`; `totalTokens` vẫn là `270000`.
  - `PutSettings_IgnoresLegacyRefundPercent`: PUT có `aiCreditRefundMaxUsedPercent: 10` trả 200 và GET không có trường này.
- [ ] **Step 2: Chạy để thấy fail**

  Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~AiCostStats|FullyQualifiedName~OutlineServiceBranch|FullyQualifiedName~ContentGenerationService"`
  Expected: FAIL.
- [ ] **Step 3: Sửa DTO, service và thống kê theo Interfaces.**
- [ ] **Step 4: Tìm phần còn sót.** Run: `git grep -n "RefundMaxUsedPercent" -- src`. Expected: chỉ còn entity `PlanSettings`, configuration và migration.
- [ ] **Step 5: Chạy lại lệnh Step 2.** Expected: PASS.
- [ ] **Step 6: Chạy toàn bộ.** Run: `dotnet build` rồi `dotnet test`. Expected: 0 lỗi, tất cả pass.

---

## Sau khi code xong (Claude làm)

- Review diff, tự chạy lại toàn bộ test.
- Cập nhật `docs/HUONG_DAN_SU_DUNG_API_LUONG_2.md` và `docs/api/story-ai-budget-api-test-guide.html`.
- Ghi ở đầu `2026-12-13-story-ai-token-budget-design.md` rằng quy tắc Q3 đã được thay.
