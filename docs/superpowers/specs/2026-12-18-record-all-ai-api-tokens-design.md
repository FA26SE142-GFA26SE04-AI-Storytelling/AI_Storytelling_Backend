# Thiết kế: ghi đủ token của mọi lời gọi AI API

Ngày: 2026-12-18. Phạm vi: chỉ Backend (`AI_Storytelling_Backend`). Người dùng chọn phạm vi "Chỉ AI API" ngày 2026-12-18.

Trạng thái: đã duyệt 2026-12-18, đã triển khai trên nhánh `fix/record-all-ai-api-tokens`.

Ghi chú triển khai:
- Ngoài `SkipsRecording_WithoutContext`, dòng dữ liệu `("api/ai/outline-expansion", "other")` của test `AiOperationOf_Map` cũng đổi thành `"assistance"`, theo đúng mục 6.4.
- `Down` của migration do EF sinh ra đặt mặc định 0 cho dòng null (vi phạm FK); đã đổi thành xoá các dòng `StoryId IS NULL` trước, theo mục 6.1.
- Không có tài liệu nào trong `docs/` mô tả tab Chi phí AI, nên không cập nhật tài liệu (mục 10).

## 1. Lý do

Tab **Báo cáo & thống kê → Chi phí AI** cộng các dòng của bảng `story_ai_token_usages`. Bảng này được ghi theo đường sau:

1. AI API đọc `usageMetadata` của Gemini sau mỗi lần gọi mô hình, cộng vào bộ đếm của request (`LlmTokenUsage`), rồi trả tổng về Core qua header `X-AI-Input-Tokens` / `X-AI-Output-Tokens`.
2. Ở Core, `AiTokenUsageHandler` đọc header và gọi `StoryAiTokenRecorder` để ghi một dòng.

Hiện có bốn chỗ token đã bị Google tính tiền mà không được ghi:

| # | Chỗ thiếu | Nguyên nhân |
|---|---|---|
| 1 | `api/ai/creator-assistance` (`CreatorAssistanceAiClient`) và `api/ai/outline-expansion` (`OutlineExpansionAiClient`) | Hai client này không gắn `AiTokenUsageHandler` (`DependencyInjection.cs` khoảng dòng 138–139) |
| 2 | `api/ai/story-content/suggest-elements`, kiểm duyệt vùng xám ngoài job, và mọi lời gọi AI API không nằm trong `AiUsageContext` | `AiTokenUsageHandler` bỏ qua khi `AiUsageContext.Current` là null, vì bảng bắt buộc có `StoryId` |
| 3 | Truyện bị xóa hẳn | FK `StoryId` của bảng token là `OnDelete(Cascade)`, nên lịch sử token và chi phí của truyện bị xóa theo; tổng chi phí trong quá khứ giảm đi |
| 4 | Core thôi chờ (timeout) hoặc hủy request trước khi AI API trả lời | Header không bao giờ về tới Core. AI API vẫn biết tổng token nhưng không ghi lại ở đâu |

## 2. Mục tiêu

1. Mọi phản hồi của AI API có token > 0 mà Core nhận được đều thành một dòng trong `story_ai_token_usages`, kể cả khi không có truyện.
2. Xóa hẳn truyện không làm mất dòng token: dòng giữ nguyên, chỉ `StoryId` thành null.
3. Khi Core không nhận được phản hồi, AI API ghi log có cấu trúc kèm tổng token để còn đối soát được.
4. Tab Chi phí AI tính các dòng mới vào tổng token, tổng chi phí và "Token theo việc", với nhóm việc mới "Hỗ trợ viết".

## 3. Không làm

- Không ghi token của các lời gọi Gemini mà Core tự gọi thẳng (media, kể chuyện với bé). Đó là phạm vi "Cả Gemini gọi thẳng", để làm sau nếu cần.
- Không đổi ngân sách token của lượt: dòng mới không có lượt nên không trừ vào ngân sách của ai.
- Không thêm cột mới (người dùng, nhóm việc). Nhóm việc suy ra từ `Endpoint` như hiện nay.
- Không đổi frontend. Tab đã hiển thị nhãn do backend trả về.
- Không cố lấy lại số token khi Core timeout (không có kênh nào gửi về). Chỉ ghi log ở AI API.

## 4. Phản mục tiêu (sửa xong mà xảy ra là sai)

- Ngân sách token của lượt thay đổi: một dòng mới bị tính vào lượt đang giữ của một truyện mà nó không thuộc về.
- Lời gọi AI bị lỗi hoặc chậm hơn vì việc ghi token. Ghi token lỗi chỉ log cảnh báo, như hiện nay.
- Các số liệu "truyện hoàn thành", "token mỗi truyện", "phân bố ngân sách" thay đổi giá trị với dữ liệu cũ.
- Log chứa nội dung prompt, nội dung truyện hay thông tin cá nhân.

## 5. Phương án

**A. Cho phép dòng token không gắn truyện, trong bảng sẵn có (đã chọn).** `StoryId` thành nullable, FK đổi sang `SetNull`, handler ghi cả khi không có ngữ cảnh truyện. Ít thay đổi nhất, thống kê hiện có dùng lại được.

**B. Bảng riêng cho lời gọi không gắn truyện.** Loại: thống kê phải gộp hai bảng, lặp logic chi phí.

**C. Để AI API tự ghi vào DB.** Loại: AI API hiện không có DB, thêm DB là đổi kiến trúc.

## 6. Quy tắc và thay đổi

### 6.1 Entity và schema

- `StoryAiTokenUsage.StoryId`: `int` → `int?`. Sửa chú thích: null khi lời gọi không gắn truyện, hoặc truyện đã bị xóa hẳn.
- `StoryAiTokenUsageConfiguration`: FK `Story` đổi `OnDelete(DeleteBehavior.Cascade)` → `OnDelete(DeleteBehavior.SetNull)`. Sửa chú thích tương ứng.
- Migration mới `AllowStorylessAiTokenUsage`:
  - `Up`: cho cột `StoryId` nhận null; tạo lại FK với `ON DELETE SET NULL`.
  - `Down`: xóa các dòng có `StoryId IS NULL` (bắt buộc để cột quay lại NOT NULL), rồi khôi phục NOT NULL và `ON DELETE CASCADE`. Ghi chú trong migration rằng rollback làm mất các dòng không gắn truyện.
  - Không động vào dữ liệu hiện có khi chạy `Up`.

### 6.2 Ghi token

- `IStoryAiTokenRecorder.RecordAsync(int? storyId, int? generationJobId, ...)`: `storyId` thành nullable.
- `StoryAiTokenRecorder.RecordAsync`: khi `storyId` null thì không tìm lượt đang giữ (`CreditUsageId = null`) và `ExcludedFromBudget = false`. Chi phí VND vẫn tính theo đơn giá hiện tại.
- `AiTokenUsageHandler.SendAsync`: không còn `return` khi `AiUsageContext.Current` null. Khi null thì ghi với `storyId = null`, `generationJobId = null`. Mọi quy tắc khác giữ nguyên: bỏ qua khi tổng token ≤ 0, cắt `Endpoint` 100 ký tự, lỗi ghi chỉ log.
- `DependencyInjection.cs`: thêm `.AddHttpMessageHandler<AiTokenUsageHandler>()` cho `ICreatorAssistanceAiClient` và `IOutlineExpansionAiClient`, đặt sau `AiServiceIdTokenHandler` như hai client đang có.

### 6.3 Log khi Core không nhận được phản hồi (AI API)

Trong `AIExceptionHandlingMiddleware`, sau khi pipeline chạy xong (kể cả nhánh `catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)`): nếu `context.RequestAborted.IsCancellationRequested` và tổng token của request > 0 thì ghi một log Warning:

```
AI_TOKENS_UNDELIVERED Path={Path} InputTokens={InputTokens} OutputTokens={OutputTokens} TraceId={TraceId}
```

Chỉ ghi path, số token và trace id. Không ghi body, query string hay header.

### 6.4 Thống kê Chi phí AI (`AdminStatisticsService.AiCost.cs`)

- Nhóm việc mới `("assistance", "Hỗ trợ viết")`, đặt trước `("other", "Khác")` trong `AiOperations`. `AiOperationOf` trả `"assistance"` cho `api/ai/creator-assistance`, `api/ai/outline-expansion` và `api/ai/story-content/suggest-elements` (kiểm tra trước nhánh `content` hiện có, vì nhánh này không bắt các đường dẫn trên, nhưng giữ thứ tự rõ ràng).
- Dòng có `StoryId` null:
  - Tính vào: tổng token, token gọi lỗi, tổng chi phí, tỉ lệ chưa có giá, chi phí trên doanh thu, biểu đồ theo thời gian, "Token theo việc", "Chi phí theo việc", "Thành công/Lỗi".
  - Không tính vào "Chi phí theo phạm vi" (Phụ huynh/Creator), vì không biết phạm vi.
  - Khi lọc theo phạm vi (`Scopes` khác rỗng): bỏ qua, giống lượt của truyện đã xóa (PR #330).
- Các số liệu dựa trên lượt (`CreditUsageId`) không đổi: dòng mới có `CreditUsageId` null nên không ảnh hưởng.
- `storyIds` dùng để tải truyện chỉ lấy các `StoryId` khác null.

## 7. Trường hợp biên

| Tình huống | Kết quả |
|---|---|
| Lời gọi trong job tạo truyện (có `AiUsageContext`) | Như hiện nay: có `StoryId`, `GenerationJobId`, lượt đang giữ |
| `suggest-elements` lúc chưa có truyện | Dòng có `StoryId`, `GenerationJobId`, `CreditUsageId` đều null; nhóm "Hỗ trợ viết" |
| `creator-assistance` / `outline-expansion` | Dòng không gắn truyện; nhóm "Hỗ trợ viết" |
| Kiểm duyệt vùng xám ngoài job | Dòng không gắn truyện; nhóm "Kiểm duyệt vùng xám" |
| Phản hồi lỗi có token > 0 | Ghi, `HttpStatus` là mã lỗi; tính vào "token gọi lỗi" |
| Phản hồi không có header hoặc tổng 0 | Không ghi (như hiện nay) |
| Truyện bị xóa hẳn | Dòng còn, `StoryId` null; vẫn tính vào tổng token và chi phí |
| Core timeout / hủy | Không có dòng; AI API log `AI_TOKENS_UNDELIVERED` nếu token > 0 |
| Lọc theo phạm vi Phụ huynh/Creator | Dòng không gắn truyện bị bỏ qua |

## 8. File cần sửa

- `src/Core/StoryPlatform.Domain/Entities/StoryAiTokenUsage.cs`
- `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/StoryAiTokenUsageConfiguration.cs`
- `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AllowStorylessAiTokenUsage.cs` (+ `.Designer.cs`, `ApplicationDbContextModelSnapshot.cs`), tạo bằng `dotnet ef migrations add`
- `src/Core/StoryPlatform.Application/Abstractions/AI/IStoryAiTokenRecorder.cs`
- `src/Core/StoryPlatform.Infrastructure/AI/StoryAiTokenRecorder.cs`
- `src/Core/StoryPlatform.Infrastructure/AI/AiTokenUsageHandler.cs`
- `src/Core/StoryPlatform.Infrastructure/DependencyInjection.cs`
- `src/Core/StoryPlatform.Application/Features/AdminStatistics/Services/AdminStatisticsService.AiCost.cs`
- `src/AI/StoryPlatform.AI.Api/Middleware/AIExceptionHandlingMiddleware.cs`
- Test: `AiTokenUsageHandlerTests.cs`, `StoryAiTokenRecorderTests.cs`, `AiCostStatsTabTests.cs`, `AIExceptionHandlingMiddlewareTests.cs` (thêm vào file sẵn có, không tạo file mới)

Chỗ khác dùng `StoryAiTokenUsage.StoryId` mà không biên dịch được sau khi đổi kiểu thì sửa tối thiểu cho đúng kiểu, không đổi hành vi.

## 9. Test cần viết (viết trước, chạy thấy fail rồi mới sửa code)

`AiTokenUsageHandlerTests`:
1. `NoUsageContext_RecordsStorylessRow`: không mở `AiUsageContext`, phản hồi có header 100/50 → recorder được gọi với `storyId = null`, `generationJobId = null`, 100, 50.
2. Test cũ `SkipsRecording_WithoutContext` kiểm đúng hành vi mà spec này thay đổi (không có ngữ cảnh thì không ghi). Đổi nó thành test 1 ở trên (đổi tên và kỳ vọng), ghi rõ trong báo cáo; không sửa kỳ vọng của test nào khác.

`StoryAiTokenRecorderTests`:
3. `StorylessCall_IsRecordedWithoutCreditUsageAndWithCost`: `storyId = null`, có đơn giá → dòng có `StoryId`, `CreditUsageId` null, `ExcludedFromBudget = false`, `CostVnd` đúng công thức.
4. `StorylessCall_NeverAttachesToAnotherStorysHeldCredit`: có lượt đang giữ của truyện khác → dòng mới vẫn `CreditUsageId = null`.

`AiCostStatsTabTests`:
5. `StorylessRows_CountInTotalsAndByOperation_NotInScopeCost`: một dòng có truyện Parent và một dòng không gắn truyện (`api/ai/creator-assistance`) → tổng token gồm cả hai; "Token theo việc" có nhóm `assistance`; "Chi phí theo phạm vi" chỉ có phần của truyện Parent.
6. `StorylessRows_AreLeftOutWhenFilteringByScope`.
7. `AiOperationOf_MapsAssistanceEndpoints`: ba endpoint của mục 6.4 → `"assistance"`; `api/ai/story-content/content` vẫn → `"content"`.

`AIExceptionHandlingMiddlewareTests`:
8. `AbortedRequestWithTokens_LogsUndeliveredTotals`: request bị hủy sau khi đã cộng token → có log Warning chứa `AI_TOKENS_UNDELIVERED` và đúng số token, không chứa body.
9. `AbortedRequestWithoutTokens_DoesNotLog`.

Integration (Postgres, nếu môi trường test có): xóa hẳn truyện có dòng token → dòng còn, `StoryId` null. Nếu bộ test Postgres bị bỏ qua ở máy thì ghi rõ trong báo cáo.

Test cũ khác phải pass nguyên vẹn, nhất là `TokenQuotaServiceTests`, `StoryAiBudget*`, `OutlineServiceBranchTests.TokenBudget`, `AiCostStatsTabTests` hiện có.

Lệnh kiểm chứng:

```
dotnet build StoryPlatform.slnx
dotnet test StoryPlatform.slnx --filter "FullyQualifiedName~Token|FullyQualifiedName~AiBudget|FullyQualifiedName~AiCost|FullyQualifiedName~ExceptionHandlingMiddleware"
dotnet test StoryPlatform.slnx
```

## 10. Triển khai và tài liệu

- Migration chạy tự động khi container Core khởi động. Thay đổi chỉ nới ràng buộc, không đổi dữ liệu cũ.
- Phải deploy Core trước hoặc cùng lúc với AI API: phần AI API (mục 6.3) độc lập, deploy thứ tự nào cũng được.
- Sau khi deploy: mở tab Chi phí AI, bấm "Gợi ý" một lần ở màn tạo truyện AI, kiểm nhóm "Hỗ trợ viết" xuất hiện.
- Cập nhật `docs/API_FRONTEND_ACTOR_FLOWS.md` nếu có mô tả tab Chi phí AI: ghi nhóm việc "Hỗ trợ viết" và việc token của truyện đã xóa vẫn được giữ.

## 11. Ràng buộc

- Không đổi API, DTO hay hợp đồng giữa Core và AI API (header giữ nguyên).
- Không log nội dung prompt, nội dung truyện, token đăng nhập hay thông tin cá nhân.
- Không đọc, in hay chép `appsettings.*.json`, `.env` hay connection string.
- Ràng buộc an toàn trẻ em giữ nguyên: thay đổi chỉ là ghi sổ, không đổi luồng duyệt hay guardrail.
