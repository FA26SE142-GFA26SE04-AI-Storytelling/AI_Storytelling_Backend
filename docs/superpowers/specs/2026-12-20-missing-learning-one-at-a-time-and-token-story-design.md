# Thiết kế: tạo học liệu còn thiếu từng phần, và gắn token của bước duyệt vào truyện

Ngày: 2026-12-20. Phạm vi: Backend (`AI_Storytelling_Backend`, chỉ Core API) và Frontend (`AI_Storytelling_Frontend/src`).

Trạng thái: đã duyệt và đã code ngày 2026-12-20 (Claude code theo yêu cầu của người dùng); chưa commit, chưa deploy.

Ghi chú triển khai: Frontend được làm trên nhánh local mới `fix/missing-learning-one-at-a-time` tạo từ `origin/main`, vì `main` đã đổi `useStoryReview.ts` và `ReviewGate.tsx` so với nhánh cũ.

## 1. Lý do

Hai lỗi tìm thấy khi test trên prod ngày 2026-12-20 với truyện #148 (phụ huynh, tuổi 8, 5 loại tương tác nghe).

### Lỗi A: nút "Tạo học liệu còn thiếu" bị ngắt giữa chừng

- Bấm nút, sau khoảng 2 phút trang báo "Chưa hoàn tất tạo học liệu. Không thể kết nối máy chủ…". Log cloudflared cùng lúc: `Incoming request ended abruptly: context canceled`.
- Tải lại trang thì thấy 4/5 loại đã lưu. Bấm lại thì làm lại từ loại đầu tiên, tốn thêm token và lại có thể bị ngắt ở cùng chỗ.
- Nguyên nhân trong code: `LearningArtifactService.GenerateListeningInternalAsync` sinh lại **mọi** loại của mọi tuổi trong kế hoạch, nối tiếp nhau, trong **một** request. Frontend chỉ gửi được `includeListening: true`, không nói được loại nào đang thiếu.
- Suy luận, chưa xác nhận: kết nối bị cắt do giới hạn thời gian của proxy phía trước. Cách sửa không phụ thuộc điều này: mỗi request chỉ làm một phần nên ngắn hơn nhiều.

### Lỗi B: token tạo lại học liệu không gắn vào truyện

- `AiTokenUsageHandler` lấy mã truyện từ `AiUsageContext`. Ngữ cảnh này chỉ được mở ở các tác vụ nền (`ContentGenerationService`, `OutlineService`, `BlockedContentAttributor`). Lời gọi AI trong request của `ReviewController` không mở ngữ cảnh nên được ghi với `StoryId = null`.
- Số đo trên prod, ngày 2026-12-20: tổng token tăng từ 139.187 lên 228.236, nhưng "Token / truyện" của truyện hoàn thành duy nhất trong ngày vẫn là 139.187. Thiếu 89.049 token, tức 39% chi phí thật của truyện.
- Hệ quả: "Token / truyện", "Chi phí / truyện hoàn thành", "Chi phí theo phạm vi" và bộ lọc phụ huynh / nhà sáng tạo đều thấp hơn thực tế. Tổng token, "Token theo việc" và lượt của người dùng vẫn đúng.

## 2. Mục tiêu

1. Bấm "Tạo học liệu còn thiếu" chỉ tạo phần thiếu hoặc lỗi; phần đang tốt giữ nguyên, không gọi AI lại.
2. Mỗi request chỉ tạo một phần: từ vựng, hoặc câu hỏi, hoặc **một** loại tương tác nghe của một tuổi.
3. Nếu bị ngắt, bấm lại thì làm tiếp từ phần chưa xong.
4. Người dùng thấy đang tạo phần nào và còn bao nhiêu tương tác nghe.
5. Mọi token AI API phát sinh từ các API bước duyệt (`ReviewController`, `StoryPackageConfirmationController`) được ghi với đúng `StoryId`, và không trừ vào ngân sách lượt.

## 3. Không làm

- Không chuyển việc này sang tác vụ nền (xem mục 5).
- Không đổi quy tắc kế hoạch tương tác nghe, số loại, luật kiểm tra hay prompt.
- Không sửa dữ liệu cũ: các dòng token đã ghi với `StoryId = null` không có thông tin để suy ra truyện.
- Không gắn truyện cho khung "Hỗ trợ viết" (`StoryAssistanceService`, `CreatorAssistanceService`, `ParentAssistanceService`) và mở rộng dàn ý. Chúng không đi qua `ReviewController` và giữ nguyên quyết định của spec `2026-12-18-record-all-ai-api-tokens-design.md`.
- Không tự tạo lại tương tác của tuổi phụ (tuổi có sẵn bộ nhưng ngoài tuổi bắt buộc). Hành vi này giữ như hiện nay.
- Không thêm migration, bảng hay cột.

## 4. Phản mục tiêu (sửa xong mà xảy ra là sai)

- Lượt hoặc ngân sách token của người dùng bị trừ khi tạo lại học liệu hay sửa bằng AI ở bước duyệt.
- Học liệu mới được coi là đã duyệt: mọi lần nội dung tương tác nghe thay đổi vẫn phải xóa xác nhận cũ để người duyệt xác nhận lại.
- Trang lặp gọi AI không dừng khi một loại không thể hoàn thành.
- Client cũ gọi `artifacts/generate` không có trường mới mà kết quả khác hiện nay.

## 5. Phương án

### Lỗi A

| Phương án | Đánh đổi |
|---|---|
| **A1. Server chọn phần thiếu đầu tiên, tạo một loại mỗi request, trả số phần còn lại; trang gọi lặp (chọn)** | Thay đổi nhỏ, dùng lại luật `InspectAsync` sẵn có ở server, bị ngắt thì chỉ mất một phần. Người dùng phải mở trang trong lúc tạo, như hiện nay. |
| A2. Trang tự tính loại thiếu rồi gửi từng (tuổi, loại) | Trang phải chép luật của server (lỗi thời, sai vùng, ngoài kế hoạch), dễ lệch. Loại. |
| A3. Tác vụ nền cho cả gói | Đóng trang vẫn chạy, nhưng cần loại tác vụ mới, trạng thái, API theo dõi, xử lý tranh chấp với sửa bản thảo. Quá lớn so với lỗi. Loại. |

### Lỗi B

| Phương án | Đánh đổi |
|---|---|
| **B1. Một filter trên các controller bước duyệt mở `AiUsageContext` theo `storyId` của route (chọn)** | Một chỗ, phủ mọi lời gọi AI của bước duyệt, kể cả API thêm sau này. |
| B2. Mở ngữ cảnh trong từng method service | Khoảng 7 chỗ ở 2 service, dễ quên khi thêm method mới, đúng như lỗi hiện nay. Loại. |

## 6. Quy tắc và thay đổi

### 6.1 Backend: DTO (`ReviewDtos.cs`)

- `GenerateArtifactsRequestDto` thêm `public bool MissingListeningOnly { get; init; }`, mặc định `false`. Chú thích: "Chỉ tạo một loại tương tác nghe còn thiếu hoặc lỗi; gọi lại tới khi `ListeningRemaining` = 0."
- `ArtifactGenerationResultDto` thêm `public int? ListeningRemaining { get; init; }`: số cặp (tuổi, loại) còn thiếu hoặc lỗi sau request này. `null` khi `MissingListeningOnly = false`.

### 6.2 Backend: `LearningArtifactService`

Khi `MissingListeningOnly = false`: giữ nguyên hoàn toàn hành vi hiện nay.

Khi `MissingListeningOnly = true` (và các điều kiện chạy phần nghe hiện có đều đúng), thêm method riêng `GenerateNextMissingListeningAsync` trả `(int Count, int Remaining)`:

1. Danh sách tuổi và kiểm `TargetAge` hợp lệ: dùng đúng quy tắc hiện có của `GenerateListeningInternalAsync`. Tách phần chung thành một hàm nhỏ, không chép.
2. Với mỗi tuổi: `LoadScopeAsync`, rồi `InspectAsync`.
3. Loại đã lưu có issue `LISTENING_NOT_IN_PLAN`: xóa bằng `ReplaceListeningAsync(..., [], ...)`, không gọi AI.
4. Một cặp (tuổi, loại) là **còn thiếu** khi loại thuộc `Plan.ItemsWithSaved(các loại đã lưu)` và `InspectAsync` có ít nhất một issue của loại đó (thiếu, lỗi thời hoặc sai luật). Thứ tự: theo thứ tự tuổi, rồi theo thứ tự trong kế hoạch.
5. Nếu có cặp còn thiếu: tạo **đúng một** cặp đầu tiên bằng `_listening.GenerateAsync`, rồi lưu bằng `ReplaceListeningAsync`. Quy tắc đổi lỗi `_VALIDATION_FAILED` thành `ConflictException` giữ như hiện nay; tách phần "sinh và lưu một loại" thành hàm dùng chung cho cả hai chế độ.
6. Sau khi lưu, kiểm lại tất cả các tuổi bằng `InspectAsync` để tính `Remaining`. Phải kiểm lại, không trừ 1, vì neo mới có thể làm đổi kết quả của loại khác.
7. Khi `Remaining = 0` và `TargetAge` null: chạy bước dọn dòng cũ không có tuổi của nhà sáng tạo, với đúng điều kiện hiện có, trừ điều kiện `count > 0` (đủ bộ theo tuổi đã là bằng chứng an toàn để dọn). Tách bước này thành hàm dùng chung.
8. `ClearListeningReviewed` chỉ gọi khi request thật sự sắp xóa hoặc tạo một loại, và gọi **trước** thay đổi đầu tiên. Không có gì để làm thì giữ nguyên xác nhận.

`IncludeVocabulary` và `IncludeQuiz` không đổi nghĩa.

### 6.3 Backend: gắn token vào truyện

- File mới `src/Core/StoryPlatform.Api/Extensions/StoryAiUsageAttribute.cs`: attribute kiêm `IAsyncActionFilter`. Trong `OnActionExecutionAsync`:
  - Route có `storyId` đọc được thành số nguyên dương: `using (AiUsageContext.Begin(storyId, null, excludedFromBudget: true)) await next();`
  - Không có: chỉ `await next()`.
- Gắn `[StoryAiUsage]` lên lớp `ReviewController` và `StoryPackageConfirmationController` (nút duyệt gói, cũng có `storyId` trong route).
- `excludedFromBudget: true` là bắt buộc. `StoryAiTokenRecorder` tự gắn dòng vào lượt đang giữ của truyện nếu có; cờ này bảo đảm dòng đó không trừ ngân sách.
- Quyền truy cập không đổi: service vẫn kiểm quyền trước khi gọi AI, nên không có dòng token nào được ghi cho truyện mà người dùng không có quyền.
- Cập nhật chú thích của `AiUsageContext` và `AiTokenUsageHandler`: ngữ cảnh được mở ở tác vụ nền và ở các controller bước duyệt.

**Điểm khác với spec ngày 2026-12-18:** "Sửa một đoạn bằng AI" ở bước duyệt (`story/ai/partial-edit`) gọi `api/ai/creator-assistance`. Từ nay các dòng này có `StoryId`, vì lời gọi thuộc về một truyện cụ thể. Nhóm việc vẫn là "Hỗ trợ viết".

Không sửa `AdminStatisticsService.AiCost.cs`: công thức hiện tại đã cộng mọi dòng có `StoryId` của truyện. Phân bố "Lượt AI dùng bao nhiêu ngân sách" không đổi vì đã loại dòng `ExcludedFromBudget`.

### 6.4 Frontend

`app/types/aiStory.ts`:
- `GenerateArtifactsRequestDto` thêm `missingListeningOnly?: boolean`.
- `ArtifactGenerationResultDto` thêm `listeningRemaining?: number | null`.

`app/features/story-workflow/useStoryReview.ts`, hàm `generateMissingLearning`:
1. Lấy `missingLearning(bundle)` như hiện nay (hàm này không đổi).
2. Gửi lần lượt, mỗi request chỉ bật một cờ `include…`:
   - thiếu từ vựng: thông báo "Đang tạo từ vựng…";
   - thiếu câu hỏi: "Đang tạo câu hỏi…" (sau từ vựng, vì câu hỏi dùng từ vựng hiện có);
   - thiếu tương tác nghe: gửi kèm `missingListeningOnly: true`, thông báo "Đang tạo tương tác khi nghe…"; từ lần thứ hai: "Đang tạo tương tác khi nghe, còn {n} phần…".
3. Lặp phần nghe khi `listeningRemaining > 0`. Dừng khi một trong các điều sau xảy ra: `listeningRemaining` bằng 0, null hoặc không có (Backend cũ); số còn lại không giảm so với lần trước; đã gọi 12 lần.
4. Kiểm `success`, `storyId`, `storyVersionId` sau **mỗi** request, như hiện nay.
5. Xong tất cả: tải lại một lần và báo kết quả như hiện nay.
6. Lỗi giữa chừng:
   - chưa phần nào xong: giữ nguyên thông báo hiện nay;
   - đã có phần xong: tải lại để hiện phần đã lưu, rồi báo lỗi "Chưa hoàn tất tạo học liệu. {chi tiết} Các phần đã tạo xong vẫn được giữ; bấm lại để làm tiếp." Tải lại cũng lỗi thì vẫn báo câu này.
7. Đổi truyện hoặc rời trang (`signal.aborted`): dừng ngay, không gửi request tiếp.

`app/features/review/ReviewGate.tsx`: trong lúc tạo, chữ trên nút là `learningFeedback.message` thay cho "Đang tạo học liệu…" cố định. Vùng `role="status"` giữ nguyên.

## 7. Trường hợp biên

| Tình huống | Kết quả |
|---|---|
| Thiếu 1/5 loại | 1 request phần nghe, 1 lần sinh; 4 loại cũ giữ nguyên Id và media |
| Thiếu cả 5 loại | 5 request, số còn lại 4 → 3 → 2 → 1 → 0 |
| Bị ngắt ở loại thứ 3 | 2 loại đã lưu còn nguyên; bấm lại bắt đầu từ loại thứ 3 |
| Không còn thiếu gì (tab khác vừa tạo xong) | Không gọi AI, `ListeningCount = 0`, `ListeningRemaining = 0`, xác nhận cũ giữ nguyên |
| Chỉ có loại ngoài kế hoạch | Xóa loại đó, không gọi AI, xóa xác nhận cũ |
| Loại lỗi thời sau khi sửa truyện | Được coi là còn thiếu và tạo lại |
| AI trả sai luật hết số lần thử | 409 như hiện nay; phần đã xong được giữ, trang dừng và báo lỗi. Loại đó vẫn đứng đầu nên bấm lại sẽ thử đúng loại đó; người duyệt vẫn có thể tạo riêng loại khác ở tab "Khi nghe" |
| Số còn lại không giảm | Trang dừng, báo "Bản thảo vẫn còn mục cần bổ sung hoặc sửa" |
| Truyện nhiều tuổi bắt buộc | Đi hết các loại thiếu của tuổi nhỏ trước |
| Truyện một đoạn, truyện tự viết, "Chỉ để đọc" | Như hiện nay; với `MissingListeningOnly = true` mà không chạy phần nghe thì `ListeningRemaining = 0` |
| Giới hạn tần suất AI (mặc định 20 request / 60 giây) | Các request nối tiếp và mỗi lần mất nhiều giây nên không chạm trong điều kiện thường; nếu 429 thì xử lý như lỗi giữa chừng |
| Frontend mới, Backend cũ | Trường mới bị bỏ qua: chạy như hiện nay, gọi một lần |
| Frontend cũ, Backend mới | Không gửi trường mới: chạy như hiện nay |

## 8. File cần sửa

Backend:
- MODIFY `src/Core/StoryPlatform.Application/Features/StoryReview/DTOs/ReviewDtos.cs`
- MODIFY `src/Core/StoryPlatform.Application/Features/StoryReview/Services/LearningArtifactService.cs`
- CREATE `src/Core/StoryPlatform.Api/Extensions/StoryAiUsageAttribute.cs`
- MODIFY `src/Core/StoryPlatform.Api/Controllers/ReviewController.cs`, `src/Core/StoryPlatform.Api/Controllers/StoryPackageConfirmationController.cs` (thêm attribute)
- MODIFY chú thích: `src/Core/StoryPlatform.Application/Abstractions/AI/AiUsageContext.cs`, `src/Core/StoryPlatform.Infrastructure/AI/AiTokenUsageHandler.cs`

Frontend (`AI_Storytelling_Frontend/src`):
- MODIFY `app/types/aiStory.ts`
- MODIFY `app/features/story-workflow/useStoryReview.ts`
- MODIFY `app/features/review/ReviewGate.tsx`

Test: xem mục 9. Tài liệu: xem mục 10.

## 9. Test

Viết trước, chạy cho thấy fail, rồi mới sửa code.

### Backend: `tests/StoryPlatform.UnitTests/StoryReviewListeningTests.cs`

1. `GenerateMissing_OneTypeMissing_GeneratesOnlyThatType`: bộ đủ, xóa một loại. AI được gọi đúng 1 lần, đúng loại; các dòng khác giữ nguyên Id và không bị xóa; `ListeningRemaining = 0`.
2. `GenerateMissing_AllMissing_GeneratesOnePerCallUntilDone`: gọi lặp, mỗi lần đúng một loại mới, số còn lại giảm dần tới 0, sau cùng `InspectAsync` hợp lệ.
3. `GenerateMissing_NothingMissing_CallsNoAiAndKeepsReviewMark`.
4. `GenerateMissing_StaleType_IsRegenerated`: dòng có neo lệch được tạo lại, xác nhận cũ bị xóa.
5. `GenerateMissing_TypeOutsidePlan_IsRemovedWithoutAi`.
6. `GenerateMissing_FailureKeepsEarlierTypes`: lần thứ hai AI lỗi; loại của lần một còn nguyên, lần gọi sau bắt đầu từ loại bị lỗi.
7. `GenerateMissing_InvalidTargetAge_IsRejected`: `LISTENING_TARGET_AGE_INVALID`.
8. `GenerateMissing_CreatorRevision_RetiresUntaggedRowsOnlyWhenComplete`: dòng cũ không có tuổi còn nguyên khi `Remaining > 0`, được dọn khi `Remaining = 0`.
9. Các test `Generate_…` hiện có phải pass nguyên vẹn, không sửa kỳ vọng.

### Backend: filter

File mới `tests/StoryPlatform.UnitTests/Controllers/StoryAiUsageAttributeTests.cs`:
1. `Action_SeesStoryContextExcludedFromBudget`: trong action, `AiUsageContext.Current` là `(storyId, null)` và `ExcludedFromBudget` là true; sau action, ngữ cảnh trở về null.
2. `RouteWithoutStoryId_LeavesContextEmpty`.
3. `ActionThrows_ContextIsRestored`.
4. `ReviewControllers_HaveStoryAiUsage`: kiểm attribute trên cả hai lớp controller.

Việc dòng có cờ `ExcludedFromBudget` không trừ ngân sách đã có test `StoryAiTokenRecorderTests.ExcludedContext_StoresCostButFlagsRowAsOutsideBudget`; không viết lại.

### Frontend: `tests/unit/story-workflow/storyReviewLearningFeedback.test.ts`

1. Phần nghe lặp tới khi `listeningRemaining = 0`, chỉ tải lại một lần ở cuối.
2. Thiếu cả ba phần: thứ tự từ vựng, câu hỏi, tương tác nghe; mỗi request đúng một cờ `include…` là true.
3. Số còn lại không giảm thì dừng và báo `warn`.
4. Không có `listeningRemaining` (Backend cũ) thì chỉ gọi một lần.
5. Lỗi sau khi đã xong một phần: tải lại, báo `err` có câu "Các phần đã tạo xong vẫn được giữ".
6. Thông báo chờ có số phần còn lại.

**Một kỳ vọng cũ được phép đổi:** test `shows pending until the updated draft arrives and blocks duplicate requests` so khớp chính xác payload, nên thêm `missingListeningOnly: true` vào payload mong đợi. Đây là thay đổi có chủ ý của spec này. Mọi kỳ vọng cũ khác giữ nguyên; test cũ khác hỏng thì dừng và báo.

### Lệnh chạy

- Backend: `dotnet build StoryPlatform.slnx`; `dotnet test tests/StoryPlatform.UnitTests`; `dotnet test tests/StoryPlatform.IntegrationTests`.
- Frontend: `npm run typecheck:strict`; `npm test`; `npm run lint`; `npm run build`; `npm run audit:api`.

### Kiểm trên prod sau khi deploy

1. Tạo truyện mới, sửa một đoạn để nhiều loại tương tác nghe lỗi thời, bấm "Tạo học liệu còn thiếu": chạy hết, không bị ngắt, không tạo lại loại còn tốt.
2. Trang Chi phí AI: "Token / truyện" của truyện đó tăng đúng bằng số token vừa dùng.
3. Số lượt của tài khoản không đổi.

## 10. Tài liệu

- `docs/API_FRONTEND_ACTOR_FLOWS.md`: phần `artifacts/generate` thêm `missingListeningOnly` và `listeningRemaining`.

## 11. Ràng buộc

- Nội dung cho trẻ vẫn phải qua người duyệt: không đổi bước xác nhận học liệu, không đổi bước duyệt truyện.
- Không migration, không thêm thư viện, không đổi cấu hình.
- Không đọc, in hoặc chép nội dung `appsettings.*.json`, `.env` hay connection string.
- Không commit, push, tạo nhánh. Hai repo hiện đang ở nhánh cũ đã merge; khi người dùng yêu cầu commit thì tạo nhánh mới từ `main`.
- Thứ tự deploy Backend và Frontend không quan trọng (mục 7). Chỉ cần deploy Core API; AI API không đổi.
