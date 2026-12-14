# Thống kê token và chi phí AI cho Admin — thiết kế

Ngày: 2026-12-14. Tiếp nối `2026-12-13-story-ai-token-budget-design.md` (ngân sách token mỗi lượt).

## 1. Lý do

Từ đợt ngân sách token, mỗi lần Core gọi AI API cho truyện đều ghi một dòng vào `story_ai_token_usages` (truyện, job, lượt đang giữ, endpoint, mã HTTP, token vào, token ra). Chưa có API hay màn hình nào đọc bảng này.

Admin cần số liệu này cho hai việc:

1. **Chỉnh ngân sách token mỗi lượt** (`AiTokenBudgetPerCredit`, mặc định 250000) và **ngưỡng trả lượt** (`AiCreditRefundMaxUsedPercent`, mặc định 30). Cần biết một truyện hoàn chỉnh thường tốn bao nhiêu token, và bao nhiêu lượt chạm ngân sách hoặc bị trừ khi bỏ dở.
2. **Xem chi phí AI** bằng VND, so với doanh thu.

Hệ thống hiện chỉ có số token, chưa có đơn giá.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**

- Admin nhập đơn giá VND cho 1 triệu token vào và 1 triệu token ra.
- Mỗi lần ghi token, Core tính chi phí theo đơn giá lúc đó và lưu vào dòng (chụp giá).
- Thêm tab thống kê "Chi phí AI": `GET /api/v1/AdminStatistics/ai-cost`, dùng khung chung của các tab hiện có (kỳ, nhóm ngày/tuần/tháng, so kỳ trước, ô tổng, chuỗi thời gian, bảng chia nhóm).
- Tab có số liệu để chỉnh ngân sách: token mỗi truyện hoàn thành (mức giữa, mức 90%), phân bố lượt theo % ngân sách đã dùng, số lượt dùng thêm, số lượt bị trừ khi bỏ dở.
- Ghi lại cách mỗi lượt được chốt (hoàn thành, dùng thêm, bỏ dở bị trừ, trả lại) để đếm được chính xác.

**Không làm**

- Màn hình frontend (spec riêng, xem mục 9).
- Bảng giá theo model. Mỗi lúc AI API chỉ chạy một model (đặt bằng cấu hình), nên một cặp đơn giá là đủ.
- Tính lại chi phí cho dòng đã ghi khi đổi đơn giá.
- Chi phí ảnh và giọng đọc (không được ghi token).
- Ghi token cho lời gọi AI ngoài worker của Luồng 2 (trợ lý viết của Creator, mở rộng dàn ý của phụ huynh). Các lời gọi này không có `AiUsageContext`, nên hiện không được ghi và vẫn không được ghi.
- Xuất CSV, cảnh báo vượt chi phí, xếp hạng người dùng theo chi phí.

**Phản mục tiêu** (có chạy được vẫn coi là hỏng)

- Đổi đơn giá làm đổi chi phí của các tháng đã qua.
- Ghi chi phí làm chậm hoặc làm hỏng job AI. Lỗi ở bước ghi phải bị nuốt như hiện nay (`AI_TOKEN_RECORD_FAILED`).
- Thống kê lộ nội dung truyện, tên trẻ hay dữ liệu cá nhân. Tab chỉ trả số tổng hợp.
- Dòng chưa có giá bị tính như chi phí 0 đồng mà không báo. Phải tách riêng và báo tỷ lệ token chưa có giá.

## 3. Quyết định đã chốt với người dùng

| # | Câu hỏi | Chốt |
|---|---|---|
| 1 | Mục đích | Chỉnh ngân sách token và xem chi phí AI. |
| 2 | Lấy giá thế nào | Cách B: Admin nhập đơn giá; Core chụp chi phí vào từng dòng lúc ghi. |
| 3 | Đơn vị tiền | VND, để so trực tiếp với doanh thu. Admin tự quy đổi từ giá USD của Google. |
| 4 | Đặt thống kê ở đâu | Cách 1: tab mới "Chi phí AI" trong thống kê Admin. |
| 5 | Phạm vi | Lần này chỉ làm API Backend; frontend viết spec riêng. |

## 4. Phương án

**Lấy giá (đã chọn B)**

- A. Đơn giá trong cấu hình, tính chi phí lúc xem. Đơn giản nhất, nhưng đổi giá làm sai số lịch sử.
- **B. Đơn giá trong cấu hình, chụp chi phí vào từng dòng lúc ghi.** Lịch sử đúng. Dòng ghi trước tính năng này không có chi phí.
- C. Ghi model của từng lần gọi, có bảng giá theo model. Chính xác nhất khi chạy nhiều model, nhưng hiện chỉ có một model.

**Chỗ đặt (đã chọn 1)**

- **1. Tab mới `ai-cost`.** Tái dùng khung và helper chung; frontend chỉ thêm một tab.
- 2. Gộp vào tab `ai-safety`. Tab đó lọc theo phạm vi truyện và nói về an toàn nội dung, trộn chi phí vào sẽ rối.
- 3. Xuất CSV. Hợp để đối soát hoá đơn, nhưng không có chuỗi thời gian hay so kỳ trước.

**Đếm cách chốt lượt (Claude quyết, người dùng kiểm lại)**

Thêm cột `CreditUsage.Settlement`, nullable. Lý do: hiện không phân biệt được lượt bị trừ vì AI làm xong, vì dùng thêm lượt, hay vì bỏ dở. Audit log chỉ có ở top-up và ở bước dọn lượt treo; từ chối dàn ý và thùng rác không ghi audit. Một cột gán đúng chỗ đặt `ConsumedAt` / `RefundedAt` thì đơn giản và chính xác hơn suy ra từ audit.

## 5. Quy tắc nghiệp vụ

### 5.1 Đơn giá

- `PlanSettings.AiInputPricePerMillionTokensVnd` và `AiOutputPricePerMillionTokensVnd`: kiểu `decimal(18,2)`, mặc định `0`, khoảng hợp lệ `0`–`10000000`.
- `0` nghĩa là chưa nhập giá.
- Check constraint `CK_plan_settings_ai_token_price`: cả hai trong `[0, 10000000]`.
- `UpdatePlanSettingsRequestDto`: hai trường `decimal?`. `null` giữ giá trị cũ (giống hai trường ngân sách).
- Lỗi khi ngoài khoảng: `400 "Đơn giá token AI phải từ 0 đến 10.000.000 đồng cho mỗi 1 triệu token."`
- Đổi đơn giá ghi audit như các trường cấu hình khác. Cơ chế audit trước/sau của `PlanSettingsService` đã có sẵn.

### 5.2 Chụp chi phí

- Thêm cột `StoryAiTokenUsage.CostVnd decimal(18,4)?`.
- `StoryAiTokenRecorder` đọc `IPlanSettingsProvider` trong scope riêng của nó:
  - Cả hai giá bằng 0 → `CostVnd = null` (chưa có giá).
  - Ngược lại → `CostVnd = round(InputTokens × giáVào / 1.000.000 + OutputTokens × giáRa / 1.000.000, 4)`. Một giá bằng 0 thì phần đó tính 0.
- Lỗi khi đọc cấu hình rơi vào `catch` sẵn có: không ghi dòng và log `AI_TOKEN_RECORD_FAILED`.
  - Claude cân nhắc phương án vẫn ghi dòng với chi phí null nhưng bỏ, vì provider đã cache và lỗi đọc cấu hình đồng nghĩa DB lỗi, nên bước lưu cũng sẽ lỗi.

### 5.3 Cách chốt lượt

Enum `CreditSettlement` gồm `Completed`, `ToppedUp`, `AbandonedCharged`, `Refunded`. Chỉ gán cho lượt `Reason = StoryRequest`, đúng lúc đặt `ConsumedAt` hoặc `RefundedAt`:

| Chỗ trong code | Giá trị |
|---|---|
| `TokenQuotaService.ConsumeStoryCreditAsync` (AI làm xong nội dung) | `Completed` |
| `TokenQuotaService.TopUpStoryAiBudgetAsync`, lượt cũ bị trừ | `ToppedUp` |
| `TokenQuotaService.SettleStoryCreditAsync`, nhánh trừ (từ chối, thùng rác, hard block, dọn lượt treo) | `AbandonedCharged` |
| `TokenQuotaService.RefundUsagesAsync` (mọi nhánh trả lượt truyện) | `Refunded` |

- Lượt của lý do khác (`PublicSubmission`, `AdminDeduction`…) để `null`.
- Dữ liệu cũ để `null` và không backfill.

### 5.4 Tab `ai-cost`

**Query:** `AiCostStatsQuery : AdminStatisticsQueryDto`, thêm `List<StoryScope> Scopes`. Rỗng nghĩa là cả `Parent` và `Creator`. Lọc theo `Story.Scope` của truyện gắn với dòng token hoặc với lượt.

**Quyền:** `[HasPermission(Permissions.Admin.BusinessReportView)]`, giống các tab khác.

**Hai tập dữ liệu, lọc theo kỳ khác nhau:**

- *Dòng token*: `story_ai_token_usages` có `CreatedAt` trong kỳ.
- *Lượt đã chốt*: `credit_usages` có `Reason = StoryRequest`, `TokenBudget != null`, và `ConsumedAt` hoặc `RefundedAt` trong kỳ. "Token đã dùng" của một lượt là tổng `InputTokens + OutputTokens` của các dòng có `CreditUsageId` bằng lượt đó, không lọc theo kỳ.

**Gọi lỗi:** `HttpStatus` ngoài khoảng 200–299.

**Summary** (`Dictionary<string, StatMetricDto>`, có `Previous` / `ChangePercent` khi `compare=true`):

| Khoá | Tính |
|---|---|
| `totalTokens` | Tổng token vào + ra của dòng token. |
| `failedTokenShare` | Token của lời gọi lỗi chia tổng token, làm tròn 4 chữ số; 0 khi tổng bằng 0. |
| `totalCostVnd` | Tổng `CostVnd` khác null, làm tròn 0 chữ số. |
| `uncostedTokenShare` | Token của dòng có `CostVnd = null` chia tổng token, làm tròn 4 chữ số. |
| `costToRevenueRate` | Tổng `CostVnd` **chưa làm tròn** chia doanh thu của kỳ, làm tròn 4 chữ số. Doanh thu tính đúng như khoá `revenue` của tab overview (giao dịch `Paid` trong kỳ), không lọc theo phạm vi. Doanh thu bằng 0 thì trả 0. (Quyết định khi triển khai, 14/12/2026: dùng chi phí chưa làm tròn để tỷ lệ không lệch khi chi phí nhỏ; với seed, 143,125 / 157.000 = 0.0009.) |
| `completedStories` | Số truyện có lượt `Completed` trong kỳ. Một truyện tính một lần. |
| `costPerCompletedStoryVnd` | Trung bình, trên các truyện hoàn thành, của tổng `CostVnd` mọi lượt `StoryRequest` có ngân sách của truyện (kể cả lượt cũ bị `ToppedUp`). Bỏ qua truyện có dòng chưa có giá. Làm tròn 0 chữ số. |
| `medianTokensPerStory` | Trung vị token của truyện hoàn thành (cách tính token như dòng trên). |
| `p90TokensPerStory` | Phân vị 90 theo nearest-rank: phần tử thứ `ceil(0.9 × n)` sau khi sắp tăng dần. Trung vị cũng dùng nearest-rank với 0.5. |
| `budgetExhausted` | Số lượt đã chốt có token đã dùng ≥ `TokenBudget`. |
| `toppedUp` | Số lượt `ToppedUp`. |
| `abandonedCharged` | Số lượt `AbandonedCharged`. |
| `abandonedRefunded` | Số lượt có ngân sách bị `Refunded`. |

**Thêm vào DTO, ngoài Summary:** `CurrentBudget` gồm `tokenBudgetPerCredit`, `refundMaxUsedPercent`, `inputPricePerMillionVnd`, `outputPricePerMillionVnd`, lấy từ cấu hình hiện tại. Admin so `p90TokensPerStory` với `tokenBudgetPerCredit` ngay trên một màn hình.

**Series** (theo `GroupBy`): mỗi điểm có `tokens`, `failedTokens`, `costVnd`, tính trên dòng token.

**Bảng chia nhóm** (`StatBreakdownRowDto`, `Share` là tỷ lệ trên tổng của bảng):

- `ByOperationTokens` và `ByOperationCost`: nhóm `Endpoint` theo tiền tố, khoá tiếng Anh, nhãn tiếng Việt:

  | Khoá | Nhãn | Endpoint |
  |---|---|---|
  | `outline` | Dàn ý | `api/ai/outline` |
  | `content` | Nội dung | `api/ai/story-content/content` (cả `/refine`, `/safety`), `api/ai/story`, `api/ai/refine`, `api/ai/evaluate` |
  | `vocabulary` | Từ vựng | `api/ai/story-content/vocabulary` |
  | `quiz` | Câu hỏi | `api/ai/story-content/quiz` |
  | `listening` | Tương tác nghe | `api/ai/story-content/listening` (cả `/snapshot`) |
  | `grayZone` | Kiểm duyệt vùng xám | `api/ai/moderation/gray-zone/evaluate` |
  | `other` | Khác | còn lại |

  Đặt quy tắc trong một hàm map riêng để dễ test.
- `ByOutcome`: `success` / `failed`, giá trị là token.
- `ByScope`: `Parent` / `Creator`, giá trị là chi phí VND.
- `BudgetUsage`: số lượt đã chốt theo % ngân sách đã dùng: `lt10` (< 10%), `10to30`, `30to50`, `50to100` (50% đến dưới 100%), `exhausted` (≥ 100%). Dùng phép so nguyên `used × 100` với `budget × ngưỡng` để không lệch do làm tròn, giống quy tắc trả lượt.

**Kỳ và nhóm:** làm theo đúng mẫu của `AdminStatisticsService.Overview.cs`: `StatWindow` / `StatBuckets` (`Features/AdminStatistics/StatBuckets.cs`) cho kỳ, kỳ trước và các điểm chuỗi; `ToPeriod` cho `Period`; doanh thu bằng `TotalAmount(PaidInWindow(payments, period))`. Không viết lại logic kỳ.

## 6. File cần sửa

**Domain / Persistence**

- `src/Core/StoryPlatform.Domain/Entities/PlanSettings.cs`: thêm 2 đơn giá.
- `src/Core/StoryPlatform.Domain/Entities/StoryAiTokenUsage.cs`: thêm `CostVnd`.
- `src/Core/StoryPlatform.Domain/Entities/CreditUsage.cs`: thêm `Settlement`.
- `src/Core/StoryPlatform.Domain/Enums/CreditSettlement.cs` (mới).
- `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/`:
  - `PlanSettingsConfiguration.cs`: precision và check constraint.
  - `StoryAiTokenUsageConfiguration.cs`: precision `(18,4)`.
  - `CreditUsageConfiguration.cs`: enum lưu dạng chuỗi, độ dài tối đa 32, giống các enum khác.
- Migration mới `AddAiCostStatistics`. Chỉ thêm cột và constraint, không đổi dữ liệu cũ.

**Application / Infrastructure**

- `Features/PlanBenefits/DTOs/PlanSettingsDtos.cs`, `Services/PlanSettingsService.cs`: đơn giá và validation.
- `src/Core/StoryPlatform.Infrastructure/AI/StoryAiTokenRecorder.cs`: chụp chi phí.
- `Features/TokenQuota/Services/TokenQuotaService.cs` và `TokenQuotaService.AiBudget.cs`: gán `Settlement` ở 4 chỗ trong mục 5.3.
- `Features/AdminStatistics/DTOs/AiCostStatsTabDtos.cs` (mới).
- `Features/AdminStatistics/Services/AdminStatisticsService.AiCost.cs` (mới, partial).
- `Features/AdminStatistics/Interfaces/IAdminStatisticsService.cs`: thêm `GetAiCostAsync`.
- `src/Core/StoryPlatform.Api/Controllers/AdminStatisticsController.cs`: action `ai-cost`.

**Seed**

- `Database/Seed/68_plan_settings.sql`: thêm 2 cột với giá demo `7500` và `62500`. Đây là quy đổi giá gemini-2.5-flash $0.30 / $2.50 với tỷ giá 25.000; comment ghi rõ "giá demo".
- `Database/Seed/102_story_ai_token_usages.sql`: thêm `CostVnd` theo giá demo: dòng 1 là `68.8750`, dòng 2 là `74.2500`.
- `Database/Seed/67_credit_usages.sql`: không đổi. Lượt seed là lượt cũ, `Settlement` để null.

**Test:** xem mục 8.

## 7. Trường hợp biên

- Kỳ không có dòng token: mọi số bằng 0, tỷ lệ bằng 0, bảng rỗng, không chia cho 0.
- Toàn bộ dòng chưa có giá: `totalCostVnd = 0`, `uncostedTokenShare = 1`, `costPerCompletedStoryVnd = 0`.
- Truyện hoàn thành có một phần dòng chưa có giá: bị loại khỏi `costPerCompletedStoryVnd`, vẫn tính vào trung vị và p90 token.
- Truyện dùng thêm lượt: token và chi phí cộng cả lượt cũ (`ToppedUp`) lẫn lượt mới. Truyện vẫn chỉ tính 1 trong `completedStories`.
- Lượt `ToppedUp` trong kỳ mà lượt mới chưa chốt: tính vào `toppedUp` và `BudgetUsage` (thường là `exhausted`). Truyện chưa vào `completedStories`.
- Dòng token có `CreditUsageId = null` (gọi AI sau khi lượt đã trừ, ví dụ sinh lại nội dung): vẫn tính vào tổng token, chi phí và bảng chia nhóm, nhưng không thuộc lượt nào.
- Dòng token của truyện đã xoá: Story FK là Cascade nên dòng bị xoá theo, chấp nhận. Truyện xoá mềm (`IsDeleted`) vẫn tính.
- Đơn giá đổi giữa kỳ: chi phí đúng theo giá lúc ghi từng dòng.
- Lọc `Scopes = [Creator]`: chỉ dòng và lượt của truyện Creator. Doanh thu trong `costToRevenueRate` **không** lọc theo phạm vi, vì doanh thu không gắn với truyện. Ghi chú này phải nằm trong comment của DTO.
- `From > To` hoặc khoảng ngoài giới hạn của helper chung: trả lỗi đúng như các tab khác.

## 8. Test cần viết

**Unit**

- `StoryAiTokenRecorderTests`:
  - có giá → `CostVnd` đúng (gồm làm tròn 4 chữ số);
  - cả hai giá 0 → null;
  - chỉ có giá ra → chỉ tính phần ra.
- `PlanSettings` validation:
  - nhận biên 0 và 10000000;
  - 10000000.01 → 400 đúng message;
  - `null` giữ giá cũ.
- `TokenQuotaServiceTests`: mỗi nhánh trong mục 5.3 gán đúng `Settlement`; lượt lý do khác vẫn null.
- `AdminStatisticsService.AiCost`, dữ liệu dựng tay:
  - từng khoá Summary;
  - trung vị và p90 nearest-rank, gồm n = 1 và n = 10;
  - map endpoint sang nhóm, gồm `other`;
  - `BudgetUsage` ở các biên 10%, 30%, 50%, 100%;
  - truyện có lượt `ToppedUp`;
  - dòng chưa có giá;
  - lọc `Scopes`;
  - `compare=true` có `Previous`.

**Integration (HTTP)**

- `AdminStatisticsApiTests`:
  - Admin gọi `ai-cost` → 200, đủ các khoá Summary;
  - Moderator hoặc User → 403;
  - không token → 401.
- `PlanBenefitsApiTests`: Admin PUT đơn giá rồi GET thấy giá mới; giá âm → 400.
- `SeedDataAlignmentTests` vẫn pass với cột mới.
- Snapshot quyền `endpoint-authorization.snapshot.json`: cập nhật bằng `UPDATE_AUTHZ_SNAPSHOT=1`; diff chỉ được thêm `AdminStatisticsController.AiCost`.

Không đổi kỳ vọng của test cũ. Nếu test cũ hỏng thì dừng và báo.

## 9. Việc cho Frontend (spec riêng, không làm ở đây)

Spec frontend: `AI_Storytelling_Frontend/src/docs/superpowers/specs/2026-12-14-ai-cost-tab-design.md`. Người dùng chọn gộp luôn ô ngân sách và ngưỡng trả lượt của Feature A vào cùng tab cài đặt với 2 đơn giá (14/12/2026).

- Tab "Chi phí AI" trong `AI_Storytelling_Frontend/src/app/features/staff/admin-statistics/AdminStatistics.tsx`:
  - ô tổng;
  - đồ thị token và chi phí theo thời gian;
  - bảng theo loại việc;
  - biểu đồ cột `BudgetUsage` đặt cạnh ngân sách hiện tại.
- Ô nhập 2 đơn giá trong màn cấu hình gói của Admin.
- Khi `uncostedTokenShare > 0`, hiện ghi chú "x% token chưa có giá".

## 10. Ràng buộc

- Theo `CLAUDE.md` gốc: Codex viết code, Claude review. Không commit, không push.
- Không đọc, in hay chép `appsettings.*.json`, `.env` hay connection string.
- Ràng buộc an toàn trẻ em không bị ảnh hưởng. Thay đổi chỉ thêm ghi chép và thống kê; không đụng guardrail hay bước người duyệt.
- Truy vấn thống kê theo kỳ chạy trong bộ nhớ như các tab khác. Nếu dữ liệu lớn thì tối ưu ở spec sau, không làm lần này.

## 11. Tài liệu cần cập nhật

- `docs/HUONG_DAN_SU_DUNG_API_LUONG_2.md`, mục 2.6: thêm 2 đơn giá vào đoạn cấu hình Admin, và một câu dẫn sang tab `ai-cost`.
- Hướng dẫn test API cho `GET /api/v1/AdminStatistics/ai-cost` và 2 trường đơn giá. Bổ sung vào `docs/api/story-ai-budget-api-test-guide.html` thành nhóm mới, theo template.
