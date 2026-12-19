# Thiết kế: chỉ số "Token / truyện" tính đủ token của truyện

Ngày: 2026-12-18. Phạm vi: Backend (`AI_Storytelling_Backend`) và một dòng chữ ở Frontend (`AI_Storytelling_Frontend`).

Trạng thái: đã duyệt 2026-12-18, đã triển khai trên nhánh `fix/ai-cost-tokens-per-story` ở cả Backend và Frontend.

Ghi chú triển khai: test Frontend `p90 vượt ngân sách thì thẻ p90 báo xấu` kiểm đúng hành vi mục 6.2 bỏ đi, nên được đổi thành `token / truyện gồm cả học liệu nên không so với ngân sách lượt`.

## 1. Lý do

Tab **Báo cáo & thống kê → Chi phí AI** có 3 chỉ số theo truyện hoàn thành trong kỳ: `medianTokensPerStory`, `p90TokensPerStory` và `costPerCompletedStoryVnd`. Hiện chúng chỉ cộng các dòng `story_ai_token_usages` **gắn với lượt** (`CreditUsageId`) của truyện.

Lượt được chốt ngay khi AI viết xong nội dung (`ContentGenerationService.cs`, gọi `TokenQuotaService.ConsumeStoryCreditAsync`). Việc chốt lượt lúc này là thiết kế có chủ ý: học liệu sinh sau đó không trừ thêm ngân sách. Hệ quả là các dòng token của từ vựng, câu hỏi và tương tác nghe được ghi với `CreditUsageId = null`, nên các chỉ số theo truyện bỏ sót chúng.

Kiểm trên prod ngày 2026-12-18 với truyện #139:
- Tổng token của truyện: khoảng 172.810 (dàn ý, nội dung, vùng xám, học liệu).
- Chỉ số "Token / truyện" báo: 59.245.
- Phần bị bỏ sót: 113.565 token học liệu, khoảng 66%.

Người xem tab cần biết một truyện hoàn thành thực sự tốn bao nhiêu token và tiền. Con số hiện tại thấp hơn thực tế gần 3 lần.

## 2. Mục tiêu

1. `medianTokensPerStory`, `p90TokensPerStory` và `costPerCompletedStoryVnd` tính **mọi dòng token có `StoryId` của truyện**, không phụ thuộc lượt.
2. Phần "ngân sách lượt" giữ nguyên: phân bố ngân sách (`BudgetUsage`) và `budgetExhausted` vẫn chỉ tính token gắn lượt, không tính dòng `ExcludedFromBudget`.
3. Thẻ trên Frontend không còn so chỉ số này với ngân sách lượt, vì hai con số giờ đo hai thứ khác nhau.

## 3. Không làm

- Không đổi thời điểm chốt lượt, và không đưa token học liệu vào ngân sách của lượt.
- Không đổi schema, API hay tên khóa trong DTO (`medianTokensPerStory`, `p90TokensPerStory`, `costPerCompletedStoryVnd` giữ tên).
- Không gắn các dòng không có truyện (nhóm "Hỗ trợ viết", truyện đã xóa hẳn) vào truyện nào.
- Không đổi cách chọn "truyện hoàn thành trong kỳ": vẫn là truyện có lượt chốt `Completed` trong kỳ.

## 4. Phản mục tiêu

- `BudgetUsage` hoặc `budgetExhausted` thay đổi giá trị.
- Một truyện bị đếm hai lần, hoặc dòng của truyện khác lọt vào.
- Tổng token, tổng chi phí hay "Token theo việc" thay đổi (chúng đã đúng).

## 5. Phương án

**A. Đổi nghĩa 3 chỉ số sang "toàn bộ token của truyện" (đã chọn).** Ít thay đổi nhất. Góc nhìn theo ngân sách lượt đã có sẵn ở biểu đồ "Lượt AI dùng bao nhiêu ngân sách".

**B. Giữ 3 chỉ số cũ, thêm chỉ số mới "token thực tế / truyện".** Loại: thêm khóa DTO và thẻ mới. Chỉ số cũ chỉ lặp lại thông tin của biểu đồ ngân sách, mà dễ bị hiểu nhầm là chi phí thật.

## 6. Quy tắc

### 6.1 Backend (`AdminStatisticsService.AiCost.cs`)

- **Dòng tính cho một truyện hoàn thành:** mọi `StoryAiTokenUsage` có `StoryId` bằng id truyện, ở bất kỳ thời điểm nào và bất kỳ lượt nào (kể cả lượt cũ đã dùng thêm hay được trả). Gồm cả dòng lỗi và dòng `ExcludedFromBudget`, vì đó là chi phí thật.
- **Cách tải:** thay vì tải dòng theo `usageIds` để tính theo truyện, tải các dòng có `StoryId` thuộc `completedStoryIds`, rồi nhóm theo `StoryId`.
- **Giữ nguyên:** `callsByUsage`/`UsedTokens` dùng cho `BudgetUsage` và `budgetExhausted`.
- **Lọc phạm vi:** như hiện nay, áp lên lượt (`InScope(usage.StoryId)`).
- **`costPerCompletedStoryVnd`:** giữ quy tắc chỉ tính truyện mà mọi dòng đều có giá, nhưng xét trên tập dòng mới.
- Nếu `usagesByStory` không còn được dùng thì xóa.

### 6.2 Frontend (`app/features/staff/admin-statistics/AiCostStatsTab.tsx`)

- Dòng phụ của thẻ `p90TokensPerStory`: đổi `trung vị X · ngân sách Y / lượt` thành `trung vị X · gồm cả học liệu`.
- Bỏ quy tắc tô đỏ (`kpi-card--negative`) khi `p90TokensPerStory` lớn hơn ngân sách lượt. Việc vượt ngân sách đã có ở chỉ số "Hết ngân sách" và biểu đồ ngân sách.

## 7. Trường hợp biên

| Tình huống | Kết quả |
|---|---|
| Học liệu sinh sau khi chốt lượt | Được tính vào token/truyện |
| Học liệu đang sinh dở lúc xem thống kê | Chỉ số tăng dần tới khi học liệu xong; chấp nhận |
| Truyện dùng thêm lượt (ToppedUp) | Cộng token của mọi lượt, đếm 1 truyện (như hiện nay) |
| Lần thử lỗi trước đó của truyện, lượt được trả | Token vẫn tính vào truyện |
| Dòng `ExcludedFromBudget` | Tính vào token/truyện, không tính vào ngân sách |
| Dòng không gắn truyện / truyện đã xóa hẳn | Không thuộc truyện nào |
| Truyện có dòng chưa có giá | Vẫn tính token; bị bỏ khỏi chi phí / truyện (như hiện nay) |

## 8. File cần sửa

- `src/Core/StoryPlatform.Application/Features/AdminStatistics/Services/AdminStatisticsService.AiCost.cs`
- `tests/StoryPlatform.UnitTests/Features/AdminStatistics/AiCostStatsTabTests.cs`
- Frontend: `app/features/staff/admin-statistics/AiCostStatsTab.tsx`; test tương ứng trong `tests/unit/` nếu đang kiểm dòng phụ hoặc màu thẻ.

## 9. Test (viết trước, chạy thấy fail rồi mới sửa)

Backend, `AiCostStatsTabTests`:
1. `TokensPerStory_IncludesRowsRecordedAfterSettlement`: truyện có lượt `Completed`, một dòng 4.000 token gắn lượt và một dòng 6.000 token cùng `StoryId`, `CreditUsageId = null` (học liệu) → median = p90 = 10.000. Phân bố ngân sách vẫn tính 4.000 (nhóm `lt10` với ngân sách 250.000).
2. `CostPerStory_IncludesRowsRecordedAfterSettlement`: hai dòng như trên với giá 4 đ và 6 đ → `costPerCompletedStoryVnd` = 10.
3. `CostPerStory_SkipsStoryWhoseLateRowIsUncosted`: dòng học liệu không có giá → truyện bị bỏ khỏi chi phí / truyện, vẫn có token.
4. `TokensPerStory_IgnoresOtherStoriesAndStorylessRows`: dòng của truyện khác (chưa hoàn thành) và dòng `StoryId = null` không làm đổi chỉ số.

Các test cũ của tab phải pass nguyên vẹn, không sửa kỳ vọng. Đã đối chiếu: mọi dòng trong test cũ đều có `StoryId` đúng truyện, nên kết quả không đổi.

Frontend: nếu có test kiểm dòng phụ "ngân sách … / lượt" hoặc màu đỏ của thẻ p90 thì cập nhật theo mục 6.2, ghi rõ trong báo cáo.

Lệnh kiểm chứng:

```
dotnet build StoryPlatform.slnx
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~AiCostStatsTabTests"
dotnet test StoryPlatform.slnx
```

Frontend: `npm run build`, `npm test`.

## 10. Kiểm trên prod sau khi deploy

Truyện #139 hoàn thành ngày 2026-12-18. Khi xem tab với khoảng ngày 2026-12-18, chỉ số token/truyện của #139 phải khoảng 172.810, thay vì 59.245. Phân bố ngân sách của lượt đó vẫn ở nhóm 10–30%.

## 11. Ràng buộc

- Không đổi API, DTO hay schema.
- Không đọc, in hay chép `appsettings.*.json`, `.env` hay connection string.
- Thay đổi chỉ là thống kê, không đụng luồng tạo hay duyệt truyện.
