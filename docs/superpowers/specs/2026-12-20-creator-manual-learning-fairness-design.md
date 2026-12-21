# Học liệu của truyện tự viết: thiếu trò không làm được, hoàn lượt và giữ học liệu khi sửa truyện

- **Ngày:** 2026-12-20
- **Trạng thái:** Đã duyệt và đã code ngày 2026-12-20 (Claude code theo phép của người dùng), chưa deploy
- **Phạm vi:** Backend (Core API) và Frontend. Không đổi AI API, Mobile, không có migration.
- **Code gốc để đối chiếu:** Backend `origin/main` = `dad08250`, Frontend `origin/main` = `6ca82736`.

## 1. Lý do

Kiểm thử trên prod ngày 2026-12-20 với truyện tự viết #149 của nhà sáng tạo cho thấy ba điểm chưa hợp lý:

| # | Đã thấy | Nguyên nhân trong code |
|---|---|---|
| 1 | Truyện 7 đoạn chỉ thiếu "Đọc luân phiên". Màn hình ghi "Nếu không thêm thì bộ sẽ không có tương tác này", nhưng server trả 409 `LISTENING_PLAN_INFEASIBLE` cho **cả bộ** và không cho chốt. Từ vựng và câu hỏi lúc đó đã tốn AI. | `CreatorManualLearningService` và `CreatorManualListeningService` đòi `Plan.Items.Count >= SetSize` (5). Frontend cũng khóa nút khi có `shortfallReason`. |
| 2 | Lượt 6 → 5 khi tạo học liệu, về lại 6 khi bỏ nháp vào thùng rác. Lặp lại được để dùng AI miễn phí. | `AbandonOutcomeAsync` trả lượt khi truyện không có job dàn ý/nội dung. Truyện tự viết không bao giờ có các job này. |
| 3 | Lưu bản mới làm mất toàn bộ học liệu. Mọi phần thành "còn thiếu", tạo lại không tính vào giới hạn 3 lần. | `ManualAuthoringService.AddVersionAsync` không chép học liệu sang bản mới. |

Khi đọc code còn thấy một lỗi liên quan: `CreatorAuthoringController` không có `[StoryAiUsage]`, nên token của học liệu truyện tự viết được ghi với `StoryId = null`. Thống kê chi phí theo truyện vì vậy bị thiếu, và không có dấu vết để làm điểm 2. Spec này sửa luôn.

## 2. Mục tiêu

- Truyện đủ đoạn nhưng không làm được một vài trò vẫn tạo được các trò còn lại và chốt được, đúng như lời nhắn.
- Bỏ truyện tự viết sau khi AI đã tạo học liệu thì lượt bị trừ, và người dùng được báo trước khi bỏ.
- Sửa truyện chỉ mất phần học liệu không còn khớp. Phần còn khớp giữ nguyên, và sinh lại phần đó vẫn bị đếm.

### Không làm

- Không đổi giới hạn sinh lại, số lượt mỗi truyện hay ngân sách token.
- Không đổi truyện AI và truyện của phụ huynh.
- Không chép học liệu cho truyện `ReadingMediaOnly` cũ (lý do ở 4.3).
- Không chặn việc cố ý xóa bớt từ vựng/câu hỏi rồi tạo lại phần thiếu miễn phí. Chặn chỗ này có thể làm truyện bị kẹt. Từ khi điểm 2 được sửa, việc này luôn nằm trong một lượt đã trả.
- Không tính lại các lượt đã hoàn trước khi deploy.

### Phản mục tiêu

- Nhà sáng tạo không lưu được chữ vì bước chép học liệu lỗi.
- Truyện kẹt: thiếu phần bắt buộc mà không có cách tạo.
- Trừ lượt khi lần tạo AI đầu tiên lỗi.
- Câu hỏi có câu trích đã biến mất khỏi truyện vẫn được coi là dùng được.
- Đi vòng qua kiểm tra an toàn, bước chốt của nhà sáng tạo hoặc kiểm duyệt.

## 3. Phương án

| Điểm | Phương án | Được / mất | Chọn |
|---|---|---|---|
| 1 | A. Cho thiếu trò mà truyện không làm được, vẫn cần ít nhất 6 đoạn | Khớp lời nhắn và gần với truyện AI; truyện ngắn vẫn phải viết thêm | ✔ |
| 1 | B. Giữ luật đủ 5 trò, sửa lời nhắn thành "bắt buộc" | Ít sửa; nhà sáng tạo phải viết thêm nhân vật hoặc thoại trái ý truyện | |
| 1 | C. Bỏ cả yêu cầu 6 đoạn | Thoải mái nhất; bộ có thể chỉ còn 1 trò | |
| 2 | A. Trừ khi có lời gọi AI học liệu thành công gắn với lượt đang giữ | Không cần cột mới, đúng với việc AI đã chạy; phải gắn token vào truyện | ✔ |
| 2 | B. Trừ ngay khi tạo xong phần đầu | Đơn giản; phải đổi cả luồng media đang dùng chung lượt | |
| 2 | C. Trừ khi truyện có dòng học liệu | Từ vựng và câu hỏi tự nhập tay cũng thành bị trừ | |
| 3 | A. Chép phần còn khớp, bỏ phần không khớp | Không có trò hỏng nằm lại chiếm chỗ; mục không khớp phải tạo hoặc viết lại | ✔ |
| 3 | B. Chép hết và đánh dấu "cần xem lại" như truyện phụ huynh | Giữ được mọi chữ; trò hỏng có thể chiếm vị trí của trò khác, và một từ hỏng làm cả danh sách thành "lỗi" nên lại được tạo miễn phí | |
| 3 | C. Không chép, đếm cả lần tạo lại sau khi sửa | Ít sửa; người sửa truyện thật bị phạt và có thể kẹt khi hết lần | |

Điểm 1 thay quyết định ở mục 4.2 của `2026-12-20-listening-dead-end-and-foreign-script-design.md` ("đòi đủ 5 trò").

## 4. Quy tắc

### 4.1. Thiếu trò mà truyện không làm được

Thêm vào `ListeningInteractionPlanner`:

```csharp
/// <summary>Truyện tự viết tạo được bộ nghe khi đủ đoạn cho bộ đầy đủ; trò truyện không làm được thì bỏ qua.</summary>
public static bool HasRoomForFullSet(IReadOnlyList<StoryTextBlock> blocks, ListeningInteractionPlan plan) =>
    blocks.Count >= FullSetBlockCount && plan.Items.Count > 0;
```

Dùng số đoạn, không dùng `Items + Optional`, vì trò thiếu điều kiện có thể không được xếp vào kế hoạch ngay từ đầu nên không nằm trong `Optional`.

1. **Tạo** (cả hai service): chỉ ném `LISTENING_PLAN_INFEASIBLE` khi `HasRoomForFullSet` sai. Kiểm tra `LISTENING_TYPE_NOT_IN_PLAN` giữ nguyên, nên trò không làm được vẫn bị từ chối.
2. **Đủ bộ** (`Complete`): thay điều kiện đủ 5 trò bằng `HasRoomForFullSet(...) || planItems.Count >= SetSize`. Các điều kiện còn lại giữ nguyên (mọi trò trong kế hoạch đã có và hợp lệ). Vế sau để bộ đã đủ từ trước không thành thiếu.
3. **DTO**: thêm thuộc tính `bool CanGenerate { get; init; }` vào `ManualListeningStateDto` và `ManualListeningStatusDto`, bằng `HasRoomForFullSet`. Truyện dưới 2 đoạn (`Required = false`) trả `false`.
4. **`BlockingIssues`**: khi bộ chưa đủ, dùng `ShortfallReason` nếu `CanGenerate` sai, ngược lại dùng "Cần sinh đủ bộ tương tác khi nghe.".
5. `ShortfallReason` vẫn được trả khi thiếu trò, với vai trò gợi ý.

Kết quả với truyện tự viết:

| Truyện | Tạo được | Chốt được |
|---|---|---|
| Từ 6 đoạn, thiếu một hoặc vài trò | Các trò trong kế hoạch | Khi các trò đó đã đủ |
| 2–5 đoạn | Không, 409 như hiện nay | Không |
| Dưới 2 đoạn | Không cần bộ nghe | Như hiện nay |

### 4.2. Hoàn lượt

1. **Gắn token vào truyện.** Đặt `[StoryAiUsage]` trên `CreatorAuthoringController`. Recorder sẽ ghi `StoryId` và `CreditUsageId` của lượt đang giữ, với `ExcludedFromBudget = true`. Lượt được giữ và commit trước khi gọi AI nên luôn tìm thấy.
2. **Cách chốt.** Trong `AbandonOutcomeAsync`, khi truyện không có job dàn ý/nội dung:
   - Truyện `Scope = Creator`, `Source = Manual`, và lượt đang giữ có ít nhất một dòng `StoryAiTokenUsage` với `HttpStatus` 200–299 và `Endpoint` là `api/ai/story-content/vocabulary`, `.../quiz` hoặc `.../listening` (so bằng đúng cả chuỗi) → `Charge`.
   - Còn lại → `Refund` như hiện nay.

   Hàm nhận thêm danh sách id lượt đang giữ. `SettleHeldAsync` và `RefundPreviewAsync` phải cùng dùng hàm này để câu báo trước không lệch với kết quả. Ba đường dẫn khai báo thành hằng ở một chỗ.
3. Lượt của truyện tự viết luôn có `TokenBudget = null` (`HoldOneCreditAsync` không cấp ngân sách cho truyện `Manual`). Vì vậy quy tắc 2 áp dụng **bất kể** `TokenBudget`. Với các truyện khác, lượt có `TokenBudget = null` vẫn luôn được trả.
   `ai-budget` của truyện tự viết trả `HasBudget = true` khi đang giữ lượt, để hộp thoại báo được; các số token là 0 và `Exhausted = false`.

   > **Sửa ngày 2026-12-21:** bản đầu của mục này ghi "`TokenBudget = null` vẫn luôn được trả" cho mọi truyện. Thử trên prod với truyện #150 cho thấy quy tắc 2 vì thế không bao giờ chạy: lượt vẫn được trả và hộp thoại không báo gì. Test khi đó tự dựng lượt có ngân sách nên không phát hiện; nay test giữ lượt bằng `HoldStoryCreditOnceAsync`.
4. Lần tạo đầu lỗi: `ReleaseAsync` trả lượt ngay như hiện nay. Dòng token của lần đó gắn với lượt đã trả nên không ảnh hưởng lượt giữ sau.
5. Khôi phục từ thùng rác rồi làm tiếp: không mất thêm lượt, vì `HoldStoryCreditOnceAsync` coi lượt đã trừ là đã trả cho truyện.
6. Job dọn lượt giữ quá hạn dùng chung quy tắc: bản nháp bỏ lâu đã dùng AI sẽ bị trừ, làm tiếp sau đó không mất thêm lượt.
7. Kiểm tra an toàn, hỗ trợ viết và media không nằm trong ba đường dẫn trên nên không làm lượt bị trừ theo quy tắc này.

**Báo trước cho người dùng.** `GET /api/v1/stories/{storyId}/ai-budget` hiện trả 404 với truyện tự viết. Cho phép **riêng thao tác đọc** với truyện `Creator` + `Manual`, kiểm quyền bằng `MediaStoryAccess.AuthorizeCreatorAsync`. Thao tác dùng thêm lượt (`TopUpStoryAiBudgetForUserAsync`) vẫn từ chối truyện tự viết. Cập nhật chú thích của lớp `TokenQuotaService` (phần ngân sách) và của `CreatorStoryTrashService` theo quy tắc mới.

### 4.3. Giữ học liệu khi có bản mới

Thêm lớp `ManualLearningCarryOver` (internal, static) và gọi trong `AddVersionAsync`, sau khi bản mới đã có Id, trong cùng transaction. Áp dụng khi truyện là `Creator` + `Manual` + `OutputMode = Learning` và nội dung bản mới không rỗng. Như vậy phủ cả lưu, khôi phục bản cũ và nhập file.

`ReadingMediaOnly` cũ không áp dụng vì `CreatorManualListeningService.GenerateAsync` bỏ qua trò đã có dòng dữ liệu. Nếu trò chép sang bị lỗi thì sẽ không có cách tạo lại. Luồng này cũng không có giới hạn sinh lại để lách.

**Nguồn chép.** Khi lưu hoặc nhập file: bản hiện tại. Khi khôi phục: bản được khôi phục trước; phần nào bản đó không còn mục nào dùng được thì lấy từ bản hiện tại. "Phần" là từ vựng, câu hỏi và từng trò nghe. Mỗi nguồn dùng một `ContentShift(nội dung nguồn, nội dung mới)`.

**Giữ hay bỏ.**

| Phần | Giữ khi | Không đạt thì |
|---|---|---|
| Từ vựng | Từ còn trong truyện mới (không phân biệt hoa thường) | Bỏ từ đó |
| Câu trích, ví dụ của từ | `SourceCurrent` sau khi dời vị trí; ví dụ còn nguyên trong truyện | Xóa câu trích hoặc ví dụ, vẫn giữ từ và nghĩa |
| Câu hỏi | Không có câu trích, hoặc câu trích vẫn khớp sau khi dời | Bỏ câu hỏi đó |
| Trò nghe | Cả trò đạt mọi điều kiện bên dưới | Bỏ cả trò |

Trò nghe được giữ khi:
1. Còn trong kế hoạch của nội dung mới (`Plan.Find`), đúng `TargetAge`, và số mục bằng `Count`.
2. Mọi mục qua `ListeningInteractionRules.CheckStale` sau khi dời vị trí.
3. Trò có vùng (`Zones`): mục thứ i neo vào cuối một đoạn thuộc vùng thứ i của kế hoạch mới.
4. Vị trí neo không trùng với trò đã chép trước đó, trừ `ReadAloud` (theo index duy nhất trong database). Điều kiện này bắt buộc để bước chép không làm hỏng việc lưu truyện.

Các luật còn lại (từ ngữ, chính sách) vẫn do `InspectAsync` kiểm khi mở gói và khi chốt. Không chép cảnh và vùng ảnh (`StorySceneId`, `HotspotJson`) vì chúng thuộc media của bản cũ.

**Đếm lần sinh lại.** Không đổi quy tắc: thay phần đang dùng được thì tính, tạo phần thiếu hoặc lỗi thì miễn phí. Vì phần còn khớp đã được giữ, sửa một chữ không còn mở lại toàn bộ lượt miễn phí. Số lần đã dùng vẫn theo truyện.

**Không gọi AI** khi chép. Bản cũ giữ nguyên học liệu. Bản mới vẫn ở trạng thái nháp, vẫn phải kiểm tra an toàn và chốt lại.

### 4.4. Frontend

1. `ManualListeningState` thêm `canGenerate?: boolean`. Dùng một hàm chung: `canGenerate ?? !shortfallReason`, để chạy đúng cả khi Backend chưa deploy.
2. `CreatorManualLearningPanel`: hai nút sinh trò nghe khóa theo hàm trên thay cho `!!shortfallReason`. Khung `shortfallReason` vẫn hiện.
3. `generateManualLearningSequence`: nếu bộ nghe bắt buộc mà không tạo được thì vẫn tạo từ vựng và câu hỏi, không gọi tạo trò nghe, và trả `shortfallReason` làm thông báo. Không có lý do thì dùng lời của `LISTENING_PLAN_INFEASIBLE`.
4. Đổi lời `LISTENING_PLAN_INFEASIBLE` ở hai file thành: "Truyện cần ít nhất 6 đoạn để tạo tương tác lúc nghe. Hãy quay lại bước 1 viết thêm rồi lưu bản mới."
5. Khi truyện còn là nháp và đã có từ vựng hoặc câu hỏi, hiện dòng phụ: "Khi bạn sửa truyện, học liệu còn khớp được giữ lại. Hãy đọc lại từ vựng và câu hỏi trước khi chốt." Dòng này cần có vì câu trích còn khớp chưa chắc đáp án vẫn đúng.
6. `CreatorMyStories.moveToTrash`: lấy `ai-budget` cho mọi truyện, bỏ điều kiện `isAi`. `creditNote` dùng lại nguyên vẹn. Riêng truyện tự viết mà gọi lỗi thì không hiện câu dự phòng, vì phần lớn truyện tự viết không giữ lượt nào và Backend cũ trả 404.

## 5. File cần sửa

**Backend**

| File | Việc |
|---|---|
| `Features/ListeningInteractions/Services/ListeningInteractionPlanner.cs` | `HasRoomForFullSet` |
| `Features/CreatorAuthoring/Services/CreatorManualLearningService.cs` | Điều kiện tạo, đủ bộ, `CanGenerate`, `BlockingIssues` |
| `Features/CreatorAuthoring/Services/CreatorManualListeningService.cs` | Điều kiện tạo, đủ bộ, `CanGenerate` |
| `Features/CreatorAuthoring/DTOs/CreatorManualLearningDtos.cs`, `CreatorAuthoringDtos.cs` | Thuộc tính `CanGenerate` |
| `Features/ManualAuthoring/Services/ManualLearningCarryOver.cs` (**tạo mới**) | Chép học liệu còn khớp; tách file vì có quy tắc riêng và cần test riêng |
| `Features/ManualAuthoring/Services/ManualAuthoringService.cs` | Gọi bước chép trong `AddVersionAsync` |
| `Features/TokenQuota/Services/TokenQuotaService.AiBudget.cs` | Quy tắc chốt, quyền đọc `ai-budget` |
| `Features/CreatorAuthoring/Services/CreatorStoryTrashService.cs` | Chỉ sửa chú thích |
| `StoryPlatform.Api/Controllers/CreatorAuthoringController.cs` | `[StoryAiUsage]` |

**Frontend** (`src/`): `app/features/staff/CreatorManualLearningPanel.tsx`, `app/features/staff/CreatorContentCheck.tsx`, `app/features/staff/CreatorMyStories.tsx`, `app/types/creator.ts`, `app/types/backendContracts.ts`.

## 6. Trường hợp biên

| Tình huống | Kết quả mong đợi |
|---|---|
| Chỉ đổi tên truyện | Giữ toàn bộ học liệu |
| Sửa một chữ ở đoạn không có học liệu nào dựa vào | Giữ toàn bộ, vị trí câu trích dời đúng |
| Sửa đoạn chứa câu trích của một câu hỏi | Chỉ bỏ câu đó; còn từ 3 câu thì phần câu hỏi vẫn hợp lệ và sinh lại vẫn bị đếm |
| Bỏ từ làm còn dưới 5 từ | Phần từ vựng chưa đạt; thêm tay hoặc tạo lại miễn phí |
| Thêm hoặc bớt đoạn làm vùng của kế hoạch đổi | Trò lệch vùng bị bỏ, trò còn đúng vùng được giữ |
| Sửa xuống dưới 6 đoạn | Trò còn hợp kế hoạch mới được chép; chốt bị chặn cho đến khi đủ 6 đoạn |
| Hai trò dời về cùng một vị trí | Giữ trò chép trước, bỏ trò sau; lưu truyện vẫn thành công |
| Lưu bản rỗng rồi dán lại truyện | Bản rỗng không có học liệu nên phải tạo lại; nằm trong lượt đã trả |
| Gửi lại cùng `OperationId` | Trả kết quả cũ, không chép lần hai |
| Truyện phụ huynh tự viết | Không chép; học liệu vẫn nằm trong gói như hiện nay |
| Chưa dùng AI, chỉ nhập học liệu bằng tay rồi bỏ truyện | Không có lượt nào để chốt |
| AI trả 2xx nhưng kết quả không dùng được ở lần đầu | Lượt được trả ngay như hiện nay |
| Máy chủ dừng giữa lúc AI đã trả 2xx và lúc lưu | Lượt còn giữ, bỏ truyện sẽ bị trừ. Chấp nhận vì hiếm, và làm tiếp truyện không mất thêm lượt |
| Recorder không ghi được token | Lượt được trả. Sai theo hướng có lợi cho người dùng |
| Lượt đang giữ từ trước khi deploy | Không có dòng token gắn với lượt nên được trả, trừ khi dùng AI tiếp sau deploy |

## 7. Test

Viết test trước, chạy cho thấy fail, rồi mới sửa code.

**Backend, unit**
1. Planner: từ 6 đoạn thiếu một trò → `HasRoomForFullSet` đúng; 5 đoạn → sai.
2. Truyện học tập 7 đoạn thiếu một trò: tạo được trò trong kế hoạch; trò thiếu trả `LISTENING_TYPE_NOT_IN_PLAN`; tạo đủ thì `Complete`, `CanGenerate` đúng và `EnsureReadyForMediaAsync` qua.
3. Truyện 5 đoạn: 409 `LISTENING_PLAN_INFEASIBLE`, không gọi AI, không giữ lượt; `BlockingIssues` chứa câu về số đoạn.
4. Lặp test 2 và 3 cho `CreatorManualListeningService`.
5. Chốt lượt: có dòng 2xx của từng đường dẫn → trừ; chỉ có dòng lỗi, chỉ có dòng kiểm tra an toàn, hoặc dòng thuộc lượt khác → trả. Lượt phải được giữ bằng `HoldStoryCreditOnceAsync`, không tự dựng.
6. Truyện AI, phụ huynh tự viết: kết quả chốt không đổi.
7. Bỏ vào thùng rác → trừ → khôi phục → tạo tiếp: không giữ lượt mới.
8. `ai-budget`: chủ truyện tự viết đọc được và `RefundOnAbandon` khớp với kết quả chốt thật; người khác nhận 404; dùng thêm lượt vẫn bị từ chối.
9. `ManualLearningCarryOver`: mỗi dòng của bảng giữ/bỏ, và các dòng biên về tên, sửa một chữ, thêm đoạn, trùng vị trí, khôi phục, nhập file.
10. Sau khi sửa một chữ, sinh lại phần còn khớp có tăng số đã dùng; hết lần thì 409 và AI không được gọi.
11. `CreatorAuthoringController` có `[StoryAiUsage]` (thêm vào test danh sách controller đang có).

**Backend, Postgres:** lưu bản mới của truyện có đủ 5 trò; xác nhận index duy nhất không chặn việc lưu, kể cả khi hai trò dời về cùng vị trí.

**Frontend:** nút sinh mở khi `canGenerate = true` dù có `shortfallReason`; khóa khi `false`; thiếu trường thì theo cách cũ; chuỗi tạo không gọi trò nghe khi không tạo được; hộp thoại bỏ truyện tự viết hiện đúng câu về lượt và không hiện câu dự phòng khi lỗi.

**Test cũ:** không sửa kỳ vọng để cho pass. Theo rà soát, chưa thấy test nào khẳng định luật đủ 5 trò cho truyện tự viết hoặc việc mất học liệu khi lưu. Nếu có test hỏng thì dừng lại và báo.

**Lệnh:** `dotnet build`, `dotnet test`; Frontend trong `src/`: `npm test`, `npm run build`.

**Trên prod sau deploy** (hỏi trước khi dùng lượt): lặp lại kịch bản của #149: truyện 7 đoạn thiếu một trò tạo đủ và chốt được; sửa một chữ vẫn còn học liệu và số lần; hộp thoại báo không hoàn lượt; số lượt không tăng sau khi bỏ.

Quyết định khi code:

- Test Frontend cũ `creatorManualListening.test.ts` ("stops on first failure") kiểm cụm "chưa đủ đoạn" của lời nhắn `LISTENING_PLAN_INFEASIBLE`. Mục 4.4 đổi lời nhắn này nên kỳ vọng đổi theo thành "ít nhất 6 đoạn"; phần còn lại của test giữ nguyên.
- Kho dữ liệu giả trong `CreatorAssistanceServiceTests` cần đăng ký thêm từ vựng, câu hỏi và tương tác nghe vì lưu truyện giờ có đọc chúng; không đổi kỳ vọng nào.

## 8. Tài liệu cần cập nhật

- `docs/API_FRONTEND_ACTOR_FLOWS.md`: mục giới hạn sinh lại (học liệu được giữ khi sửa truyện tự viết), `canGenerate`, quy tắc hoàn lượt, `ai-budget` cho truyện tự viết.
- `docs/superpowers/specs/2026-12-20-listening-dead-end-and-foreign-script-design.md`: ghi chú quyết định "đòi đủ 5 trò" đã được thay.
- Frontend `src/docs/backend-error-messages.md`: dòng `LISTENING_PLAN_INFEASIBLE`.

## 9. Ràng buộc và thứ tự deploy

- Không có migration, không thêm thư viện. API chỉ thêm trường và mở quyền đọc.
- Deploy Backend hoặc Frontend trước đều được. Frontend cũ với Backend mới vẫn khóa nút khi thiếu trò như hiện nay.
- Không đọc hay in cấu hình bí mật. Không ghi nội dung truyện vào log.
