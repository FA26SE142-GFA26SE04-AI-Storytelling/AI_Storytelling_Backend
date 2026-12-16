# Trả, giữ, trừ lượt AI theo nguồn lỗi

- Ngày: 15/12/2026
- Phạm vi: Backend và Frontend web
- Trạng thái: quy tắc đã được người dùng đồng ý; **mục 1–11 đã duyệt và code xong ngày 15/12/2026 (chưa commit); mục 12 đã duyệt và code xong ngày 16/12/2026 (chưa commit); mục 13 đã duyệt và code xong ngày 16/12/2026 (chưa commit)**
- Thay thế: quy tắc Q3 (trả lượt khi dùng dưới X% ngân sách) trong `2026-12-13-story-ai-token-budget-design.md`. Phần ngân sách token và "dùng thêm 1 lượt" của spec đó vẫn giữ.

## 1. Lý do

Hiện tại, khi người dùng bỏ truyện, lượt được trả nếu đã dùng dưới 30% ngân sách (75.000 / 250.000 token). Quy tắc này có ba vấn đề:

1. **Dễ bị lạm dụng.** Một dàn ý thường tốn ít hơn ngưỡng nhiều, nên có thể tạo rồi từ chối dàn ý mãi mà không mất lượt.
2. **Phạt nhầm khi hệ thống lỗi.** Token của bước AI bị lỗi vẫn tính cho người dùng. Lỗi nhiều lần có thể làm họ mất lượt, hoặc bị yêu cầu dùng thêm lượt.
3. **Không biết lỗi do ai.** `MODERATION_HARD_BLOCK` chỉ nói kết quả AI viết ra không phù hợp, không nói do yêu cầu của người dùng hay do AI viết lệch.

Ngoài ra, web chưa gọi API `ai-budget`. Khi hết ngân sách, người dùng thấy câu "Hãy dùng thêm 1 lượt" nhưng không có nút để làm việc đó.

## 2. Mục tiêu

**Mục tiêu**
- AI đã tạo được kết quả thì không hoàn lượt.
- Lỗi hệ thống hoặc bên thứ ba không làm người dùng mất thêm lượt, và không mất lượt khi họ chưa nhận được truyện.
- Mỗi lần lỗi có nguồn rõ ràng: hệ thống, người dùng hoặc chưa rõ.
- Người dùng biết trước khi nào họ mất lượt.

**Không làm**
- Không đổi ngân sách 250.000 token và cách tính chi phí tiền.
- Không đổi quy tắc của truyện viết tay (ảnh, giọng đọc, phần học tập) và lượt gửi duyệt của nhà sáng tạo.
- Không gọi API thống kê của Google.

**Phản mục tiêu**
- Nới lỏng bộ lọc an toàn trẻ em. Nội dung bị chặn vẫn bị chặn, dù lỗi do ai.
- Trừ lượt của người dùng khi không chắc lỗi do họ.
- Cho thử lại vô hạn khi hệ thống lỗi liên tục.

## 3. Phương án

| Phương án | Ưu | Nhược | Kết quả |
|---|---|---|---|
| A. Đặt ngưỡng 30% xuống 1% | Không sửa code | Vẫn phạt nhầm khi hệ thống lỗi | Loại |
| B. Giữ 30%, giới hạn 3 lần trả mỗi tháng | Mềm với người mới | Nhiều quy tắc, khó giải thích | Loại |
| **C. Quyết định theo nguồn lỗi** | Công bằng, dễ giải thích, khó lạm dụng | Cần lưu nguồn lỗi và thêm một bước kiểm tra khi bị chặn | **Chọn** |

## 4. Quy tắc nghiệp vụ

### 4.1 Nguồn lỗi

Enum mới `GenerationFailureSource`: `System`, `User`, `Unknown`.

| Mã lỗi | Nguồn |
|---|---|
| `MODERATION_HARD_BLOCK`, `OUTLINE_BLOCKED_CONTENT`, `OUTLINE_RESTRICTED_CONTENT`, `OUTLINE_CONTAINS_PII`, `OUTLINE_PROMPT_LEAKAGE`, `OUTLINE_GRAY_ZONE_UNRESOLVED`, `CONTENT_SAFETY_BLOCKED` và các mã an toàn khác của bước nội dung | Xác định theo mục 4.2 |
| Mọi mã còn lại, kể cả mã lạ. Riêng trường hợp hết lần sửa mà vẫn không an toàn: xem mục 12 | `System` |

`Unknown` và job cũ chưa có nguồn lỗi (`null`) được xử lý **giống `System`**.

### 4.2 Xác định nguồn khi nội dung bị chặn

Chạy `IGrayZoneEvaluator` trên **riêng phần người dùng nhập**: chủ đề, bài học, bối cảnh, nhân vật. Nếu phiên bản dàn ý gốc của job do người dùng sửa tay (`VersionEditType.HumanEdited`) thì thêm tên truyện và ba phần dàn ý đó. Dùng cùng nhóm tuổi, ngôn ngữ và từ cấm với lần quét gốc.

| Kết quả quét | Nguồn |
|---|---|
| `HardBlock`, và có ít nhất một loại vi phạm trùng với lần chặn gốc | `User` |
| `HardBlock`, lần chặn gốc không có loại vi phạm (bộ lọc theo luật) | `User` |
| `Safe` | `System` |
| `GrayZone`, loại vi phạm không trùng, bộ lọc chưa cấu hình, quá thời gian hoặc lỗi | `Unknown` |

- Chạy **trước** khi gọi finalizer, ngoài transaction và ngoài `AiUsageContext`, để không giữ khoá lâu và không tính token vào ngân sách.
- Giới hạn 20 giây. Lỗi ở bước này không được làm hỏng việc đánh dấu job thất bại.
- Lưu loại vi phạm, không lưu nguyên văn nội dung hay trích dẫn.

### 4.3 Khi một bước AI lỗi

| Nguồn | Lượt | Token của job lỗi |
|---|---|---|
| `System`, `Unknown` | Giữ, thử lại không mất thêm | **Không** tính vào ngân sách |
| `User`, dàn ý đầu tiên bị `MODERATION_HARD_BLOCK` | **Trừ** ngay (`AbandonedCharged`), vì không thử lại được với yêu cầu cũ | Có tính |
| `User`, các trường hợp khác (bước nội dung: xem thêm mục 13.1) | Giữ, cho sửa hoặc thử lại | Có tính |

Thống kê chi phí vẫn tính mọi token, kể cả token không tính vào ngân sách.

`EnsureLatestOutlineNotHardBlockedAsync` chỉ chặn thử lại khi nguồn là `User`. Với `System` hoặc `Unknown`, cho thử lại và đặt `StrongSafetyGuidance = true` ngay từ lần gọi đầu, để AI khó lặp lại lỗi.

### 4.4 Khi người dùng bỏ truyện

Áp dụng cho từ chối dàn ý, nhà sáng tạo hoặc phụ huynh đưa bản nháp vào thùng rác, và để dở quá thời hạn giữ lượt (mặc định 7 ngày). Xét **job dàn ý hoặc nội dung gần nhất** của truyện:

| Job gần nhất | Xử lý |
|---|---|
| Chưa có job nào (AI chưa tạo gì) | Trả lượt |
| Thất bại, nguồn `System`, `Unknown` hoặc `null` | Trả lượt |
| Các trường hợp còn lại | Trừ lượt (`AbandonedCharged`) |

Lượt cũ không có ngân sách (`TokenBudget == null`) vẫn luôn được trả.

### 4.5 Khi hết ngân sách

Không đổi: chặn thử lại và hỏi dùng thêm 1 lượt, không bao giờ tự trừ. Token đã dùng chỉ gồm các dòng có tính vào ngân sách, nên lỗi hệ thống không thể làm hết ngân sách.

### 4.6 Tạm khoá thử lại

Để chi phí không tăng vô hạn: khi truyện có **từ 5 job dàn ý hoặc nội dung liên tiếp thất bại** do `System` hoặc `Unknown`, và job cuối kết thúc chưa đủ **60 phút**, thử lại trả `409 AI_RETRY_COOLDOWN` kèm thời điểm được thử lại. Lượt vẫn được giữ. Hết 60 phút thì được thử lại; nếu lỗi nữa thì khoá tiếp 60 phút. Một job hoàn thành hoặc lỗi do `User` sẽ ngắt chuỗi lỗi. Hai số này là hằng số trong code.

### 4.7 Không đổi

- AI viết xong nội dung: trừ lượt. Từ vựng, quiz, phần nghe, ảnh, giọng đọc lỗi sau đó thì không trả và không trừ thêm.
- Bị chặn ở bước kiểm tra đầu vào, hoặc bước này lỗi và hết lần thử: trả lượt.
- **Kiểm duyệt viên chặn ở vùng xám: vẫn trả lượt.** Truyện không đi tiếp được và thường không chắc lỗi do người dùng.

## 5. Thay đổi kỹ thuật

### 5.1 Dữ liệu (một migration, chỉ thêm cột)

| Bảng | Cột |
|---|---|
| `story_generation_jobs` | `FailureSource` (chuỗi, null), `FailureCategories` (varchar 200, null) |
| `story_ai_token_usages` | `ExcludedFromBudget` (bool, mặc định `false`) |

Giữ cột `plan_settings."AiCreditRefundMaxUsedPercent"` trong database nhưng không dùng nữa, để không xoá dữ liệu. Ghi chú rõ trong entity.

### 5.2 Backend

- `GenerationFailureClassifier` (mới): chuyển mã lỗi thành nguồn lỗi hoặc "cần xác định".
- `IBlockedContentAttributor` (mới): làm mục 4.2.
- `OutlineService`, `ContentGenerationService`: gọi hai thành phần trên khi job lỗi, rồi truyền nguồn và loại vi phạm vào finalizer. Giữ lại loại vi phạm của lần chặn gốc, hiện đang bị bỏ khi ném lỗi.
- `OutlineJobFailureFinalizer`, `ContentGenerationJobFailureFinalizer`: lưu nguồn lỗi. Nếu nguồn không phải `User` thì đặt `ExcludedFromBudget = true` cho các dòng token của job, trong cùng transaction.
- `TokenQuotaService.AiBudget`: `GetUsedTokensAsync` bỏ các dòng `ExcludedFromBudget`; `SettleStoryCreditAsync` theo mục 4.4 và bỏ tham số phần trăm; thêm kiểm tra mục 4.6 vào `HoldStoryCreditForRetryAsync`.
- Nơi gọi cần cập nhật: `OutlineService.RejectAsync`, `CreatorStoryTrashService`, `ReleaseStaleHoldsAsync`. Thêm nơi gọi mới: `ParentStoryTrashService.MoveAsync` (hiện chưa chốt lượt, nên phụ huynh phải chờ 7 ngày). Xoá `RefundMaxUsedPercentAsync`.

### 5.3 API

| API | Thay đổi |
|---|---|
| `GET /stories/{id}/ai-budget` | `refundOnAbandon` giữ tên, tính theo mục 4.4. Thêm `retryAvailableAt` (null nếu không bị khoá) |
| Tiến độ dàn ý và nội dung | Thêm `lastErrorSource`: `system`, `user`, `unknown` hoặc null |
| Thử lại, sinh lại, duyệt dàn ý | Thêm `409 AI_RETRY_COOLDOWN` |
| `GET/PUT` cài đặt gói | Bỏ `aiCreditRefundMaxUsedPercent`. Client cũ còn gửi thì bỏ qua |
| `GET /AdminStatistics/ai-cost` | Bỏ `currentBudget.refundMaxUsedPercent`. Thêm `failuresBySource`: số job lỗi theo nguồn trong kỳ |

Trong thống kê, phân bố "lượt dùng bao nhiêu ngân sách" và số "hết ngân sách" bỏ token không tính vào ngân sách. Tổng token và chi phí không đổi.

### 5.4 Frontend

1. **Trước khi tạo truyện** (`BriefForm`): "Khi AI đã tạo dàn ý, lượt sẽ không được hoàn lại. Nếu hệ thống lỗi, bạn được thử lại miễn phí."
2. **Trước khi từ chối dàn ý hoặc xoá nháp:** gọi `ai-budget`, ghi trong hộp xác nhận "Bạn sẽ được trả lại 1 lượt" hoặc "Lượt này sẽ không được hoàn lại". Gọi lỗi thì vẫn cho tiếp tục, với câu "Lượt này có thể không được hoàn lại".
3. **Khi lỗi**, thêm một câu theo `lastErrorSource`:
   - `system`, `unknown`: "Đây là sự cố của hệ thống. Lượt của bạn vẫn được giữ, thử lại không mất thêm lượt."
   - `user`: "Yêu cầu có nội dung chưa phù hợp với trẻ. Hãy sửa chủ đề, nhân vật hoặc bối cảnh."
   - Câu hiện có của các mã bị chặn đang luôn bảo "sửa ý tưởng"; với `system` và `unknown` đổi thành mời thử lại.
4. **Bị tạm khoá:** tắt nút Thử lại, hiện "Hệ thống đang gặp sự cố. Bạn có thể thử lại lúc HH:mm."
5. **Hết ngân sách:** thêm nút "Dùng thêm 1 lượt", có hộp xác nhận, gọi `POST ai-budget/top-up` hiện có.
6. **Huỷ truyện khi AI lỗi (phụ huynh):** nút Huỷ đang gọi API lưu trữ và bị từ chối 409 ở các bước này. Đổi sang đưa vào thùng rác, để huỷ được và nhận lại lượt ngay.
7. **Admin:** bỏ ô "Trả lượt khi bỏ truyện mà dùng dưới"; dòng "Trả lượt" ở tab Chi phí AI đổi thành "chỉ khi hệ thống lỗi hoặc AI chưa tạo gì"; thêm khối "Lỗi theo nguồn".

## 6. Trường hợp biên

- **Lượt đang giữ lúc triển khai:** áp dụng quy tắc mới ngay. Job lỗi cũ có nguồn `null` nên người dùng được trả lượt.
- **Tạo được dàn ý, sinh lại bị lỗi hệ thống rồi từ chối:** job gần nhất lỗi hệ thống nên được trả lượt. Chấp nhận, vì người dùng không tự gây ra lỗi này được.
- **Viết nội dung quá thời gian rồi tự chạy lại:** job chưa thất bại nên chưa loại token. Nếu cuối cùng thất bại thì loại token của cả job; nếu thành công thì tính hết.
- **Hai thao tác cùng lúc** (bỏ truyện khi job vừa lỗi): khoá theo truyện hiện có đảm bảo chỉ chốt một lần.
- **Đã dùng thêm lượt:** chỉ xét lượt đang giữ; lượt cũ đã trừ không đổi.
- **Bản nháp viết tay có lượt đang giữ:** không có job dàn ý hay nội dung nên được trả, như hiện tại.

## 7. Test

**Backend (unit)**
- Phân loại: mỗi nhóm mã cho đúng nguồn; mã lạ cho `System`.
- Xác định nguồn: đủ các dòng của bảng 4.2, kể cả quá thời gian và lỗi; có thêm dàn ý khi người dùng sửa tay, không thêm khi AI viết.
- Finalizer: `System` và `Unknown` giữ lượt, loại token; `User` ở dàn ý đầu trừ lượt; `User` ở nội dung giữ lượt, vẫn tính token.
- Chốt lượt: đủ các dòng của bảng 4.4 cho cả ba cách bỏ truyện; lượt cũ không ngân sách vẫn được trả.
- Ngân sách: job lỗi hệ thống dùng 300.000 token không làm hết ngân sách.
- Tạm khoá: 4 lỗi thì không khoá; 5 lỗi thì khoá; đúng 60 phút thì mở; lỗi `User` không tính; job thành công xoá chuỗi.
- Thử lại sau khi bị chặn: `User` thì 409; `System` thì cho thử lại với `StrongSafetyGuidance = true`.
- An toàn: nội dung bị chặn với nguồn `System` vẫn không được lưu thành phiên bản hiện hành.

**Backend (integration):** migration chạy được trên dữ liệu có sẵn; các API ở mục 5.3 trả đúng trường.

**Frontend:** hộp xác nhận theo `refundOnAbandon` và khi API lỗi; câu thông báo theo từng nguồn; nút bị khoá và mở lại; nút "Dùng thêm 1 lượt"; màn cài đặt không còn ô phần trăm và không gửi trường này; khối "Lỗi theo nguồn".

**Test cũ phải đổi kỳ vọng** (do quy tắc đổi, được phép sửa): các ca về ngưỡng 30% và bị chặn hẳn trong `TokenQuotaServiceTests`, `StoryAiBudgetFinalizerTests`, `OutlineServiceBranchTests*`, `AiCostStatsTabTests`, `PlanBenefitsApiTests`; phía web là `planSettingsDraft`, `planSettingsTabs`, `creatorSettingsDialog`, `adminPlansLibraryLimit`, `aiCostStatsTab`. Test khác hỏng thì dừng và báo.

## 8. Thứ tự triển khai

1. Backend: cột mới, phân loại và xác định nguồn lỗi.
2. Backend: chốt lượt, ngân sách, tạm khoá.
3. Backend: API, cài đặt và thống kê.
4. Frontend: luồng tạo truyện.
5. Frontend: màn Admin.

Triển khai backend cùng lúc hoặc trước frontend. Web hiện tại đã có giá trị mặc định khi cài đặt gói thiếu trường phần trăm, nhưng tab Chi phí AI chưa có, nên hai bản nên lên gần nhau.

## 9. Tài liệu

- `docs/HUONG_DAN_SU_DUNG_API_LUONG_2.md`: thay mục quy tắc 30% và các trường API.
- Hướng dẫn test API trong `docs/api/` theo template.
- Ghi chú ở đầu `2026-12-13-story-ai-token-budget-design.md` rằng quy tắc Q3 đã được thay.

## 10. Ràng buộc

- Claude thiết kế và review; Codex viết code, trừ khi người dùng cho phép khác trong tin nhắn đó.
- Không commit, không push.
- Không đọc, in hay chép `appsettings.*.json`, `.env` hay connection string.

## 11. Bổ sung khi viết plan (15/12/2026)

Đọc code để viết plan phát hiện hai chỗ thiếu, đã thêm vào mục 4.4, 5.2 và 5.4:

- Phụ huynh đưa truyện vào thùng rác nhưng lượt không được chốt, phải chờ 7 ngày.
- Nút Huỷ của phụ huynh không dùng được khi AI lỗi ở bước dàn ý hoặc viết truyện.

Plan: `docs/superpowers/plans/2026-12-15-credit-settlement-by-failure-source.md` (backend) và `AI_Storytelling_Frontend/src/docs/superpowers/plans/2026-12-15-credit-settlement-ui.md` (web).

## 12. Bổ sung 16/12/2026: hết lần sửa mà nội dung vẫn không an toàn

### 12.1 Lý do

Ở bước viết nội dung, phần lớn vi phạm do AI kiểm duyệt phát hiện được xếp vào loại sửa được: AI tự viết lại tối đa `MaxContentRefinementAttempts` lần (0–2). Hết lần mà vẫn không an toàn, `ContentGenerationService` ném `CONTENT_QUALITY_NOT_MET`. Mã này là `System`, nên:

- Lỗi do yêu cầu của người dùng vẫn bị ghi là lỗi hệ thống; token không tính vào ngân sách và thống kê "Lỗi theo nguồn" bị sai.
- Người dùng thấy câu "chưa đạt chất lượng (độ dài, độ dễ đọc...)" trong khi lý do thật là an toàn.

### 12.2 Phương án

| Phương án | Ưu | Nhược | Kết quả |
|---|---|---|---|
| A. Giữ mã `CONTENT_QUALITY_NOT_MET`, gắn thêm cờ để quét phần người dùng nhập | Không đổi mã lỗi | Câu thông báo vẫn sai lý do; phân loại không còn chỉ dựa vào mã | Loại |
| **B. Ném đúng mã an toàn của lần kiểm tra cuối** | Dùng lại nguyên mục 4.2 và câu thông báo có sẵn, không sửa web | Một test cũ phải đổi kỳ vọng | **Chọn** |

### 12.3 Quy tắc

Khi không còn được sửa tiếp, xét **bản viết cuối cùng**:

| Bản cuối | Mã lỗi | Nguồn |
|---|---|---|
| Không đạt an toàn, kể cả khi đồng thời trượt tiêu chí khác | `MODERATION_HARD_BLOCK`, `CONTENT_SAFETY_SCORE_NOT_MET` hoặc `CONTENT_SAFETY_BLOCKED`, theo đúng cổng an toàn đã trượt | Xác định theo mục 4.2 |
| Đạt an toàn, chỉ trượt độ dài, độ dễ đọc, từ vựng hoặc bám dàn ý | `CONTENT_QUALITY_NOT_MET` (không đổi) | `System` |

- **Mã lý do lạ:** AI chấm an toàn có thể tự trả mã lý do không có trong mục 4.1. Khi đó dùng `CONTENT_SAFETY_BLOCKED`, để không bị rơi về `System`. Áp dụng cho cả vi phạm không sửa được.
- **Loại vi phạm:** gửi kèm khi bộ kiểm duyệt vùng xám là nơi chặn. Nếu bị chặn ở bước AI chấm an toàn thì không có loại vi phạm; theo mục 4.2, phần người dùng nhập phải bị `HardBlock` mới tính là `User`.

Khi nguồn là `User`, các quy tắc hiện có tự áp dụng: giữ lượt và cho thử lại, token của job tính vào ngân sách, bỏ truyện lúc này thì **trừ** lượt (trước bổ sung này là trả), và chuỗi lỗi để tạm khoá bị ngắt.

### 12.4 Không đổi

- Số lần AI tự sửa và mọi ngưỡng an toàn. Nội dung không an toàn vẫn không được thành phiên bản hiện hành.
- Kiểm duyệt viên chặn ở vùng xám: vẫn trả lượt (mục 4.7).
- API, database, web. `qualityFailure` trong tiến độ vẫn liệt kê đủ các tiêu chí trượt.

### 12.5 File cần sửa

- `src/Core/StoryPlatform.Application/Features/ContentGeneration/Services/ContentGenerationService.cs`: hai chỗ ném lỗi ở cuối vòng sửa nội dung (không sửa được, và hết lần sửa) dùng chung một cách tạo lỗi an toàn. Vẫn ghi log "Content quality not met" như hiện tại.
- `tests/StoryPlatform.UnitTests/ContentGenerationServiceTests.cs`.
- `docs/HUONG_DAN_SU_DUNG_API_LUONG_2.md`: thêm một câu ở phần nguồn lỗi.

### 12.6 Test

1. Hết lần sửa, vùng xám chặn loại `violence`: mã `MODERATION_HARD_BLOCK`; bộ xác định nguồn được gọi một lần với loại `violence`.
2. Hết lần sửa, điểm an toàn dưới ngưỡng và còn sửa được: mã `CONTENT_SAFETY_SCORE_NOT_MET`; có gọi bộ xác định nguồn.
3. AI trả mã lý do lạ: mã `CONTENT_SAFETY_BLOCKED`; có gọi bộ xác định nguồn. Kiểm cả loại sửa được và không sửa được.
4. Bản cuối trượt cả an toàn lẫn độ dễ đọc: ra mã an toàn.
5. Bản cuối chỉ trượt độ dễ đọc: vẫn `CONTENT_QUALITY_NOT_MET`, không gọi bộ xác định nguồn.
6. Bản đầu không an toàn nhưng bản sửa đạt: truyện đi tiếp, không gọi bộ xác định nguồn.

**Test cũ phải đổi kỳ vọng:** `HardBlock_ParentStillBlocksAndDoesNotPromote`, từ `CONTENT_QUALITY_NOT_MET` sang `MODERATION_HARD_BLOCK`. Các kiểm tra không cho nội dung đi tiếp trong test này giữ nguyên. Test khác hỏng thì dừng và báo.

## 13. Bổ sung 16/12/2026: bốn điểm từ lần soát thiết kế

### 13.0 Tóm tắt

| # | Vấn đề hiện tại | Quy tắc mới |
|---|---|---|
| 1 | Nội dung lỗi do `User` nhưng dàn ý đã duyệt bị khoá, yêu cầu gốc cũng không đổi được. Người dùng chỉ còn thử lại y nguyên hoặc bỏ truyện và mất lượt | Chỉ quy lỗi cho phần họ còn sửa được, và mở lại dàn ý để sửa |
| 2 | Lượt đã trừ thì bước sau không còn kiểm tra ngân sách và tạm khoá | Tiếp tục truyện thì dùng lại lượt đã trừ cùng ngân sách cũ; học liệu cũng có tạm khoá |
| 3 | Lượt trả về gói đã hết hạn thì không dùng được | Trả vì lỗi không do người dùng: dùng được thêm 7 ngày |
| 4 | Lần gọi AI để xác định nguồn lỗi không được ghi chi phí | Ghi chi phí, không tính vào ngân sách |

### 13.1 Điểm 1: lỗi do người dùng ở bước nội dung

**Phương án**

| Phương án | Nhược | Kết quả |
|---|---|---|
| A. Chỉ mở lại dàn ý, giữ cách xác định nguồn ở 4.2 | Bước nội dung vẫn dùng chủ đề, nhân vật, bối cảnh gốc. Nếu lỗi nằm ở đó thì sửa dàn ý không hết lỗi | Loại |
| B. Cho sửa cả yêu cầu gốc | Phải chạy lại kiểm tra đầu vào và dàn ý, gần như tạo truyện mới | Loại |
| **C. Chỉ quy lỗi cho phần dàn ý người dùng tự sửa, và mở lại dàn ý** | Nền tảng chịu chi phí khi yêu cầu gốc không tốt nhưng đã lọt qua kiểm tra đầu vào và kiểm duyệt dàn ý | **Chọn** |

**Xác định nguồn cho job `GenerateContent`** (thay mục 4.2 ở riêng bước này; bước dàn ý không đổi):
- Dàn ý gốc của job không phải `HumanEdited`: `Unknown`, không gọi AI để quét.
- Dàn ý là `HumanEdited`: chỉ quét các phần (tên truyện, mở đầu, diễn biến, kết thúc) **khác với phiên bản AI viết gần nhất trước đó**. Không tìm được phiên bản AI thì quét cả bốn phần. Không có phần nào khác: `Unknown`.
- Kết quả quét vẫn theo bảng ở 4.2.

**Hệ quả với mục 12:** vẫn báo đúng mã an toàn, nhưng `User` chỉ xảy ra khi người dùng đã tự sửa dàn ý. Lý do: yêu cầu gốc đã qua kiểm tra đầu vào, dàn ý AI viết đã qua kiểm duyệt; riêng dàn ý sửa tay mới chỉ qua bộ lọc theo luật.

**Mở lại dàn ý:** `OutlineService.EditAsync` cho sửa dàn ý đã duyệt khi đủ mọi điều kiện:
- truyện đang `OutlineReview`, phiên bản hiện hành chưa có nội dung, không có job đang chạy hay chờ kiểm duyệt;
- job `GenerateContent` gần nhất của đúng phiên bản đó là `Failed` với nguồn `User`;
- nội dung gửi lên có thay đổi, nếu không thì `409 OUTLINE_NOT_CHANGED`.

Lần sửa tạo phiên bản `HumanEdited` mới, chưa duyệt. Người dùng duyệt lại như bình thường, vẫn dùng lượt đang giữ. Bộ lọc theo luật khi sửa giữ nguyên. Nguồn `System` hoặc `Unknown` không mở lại, vì thử lại là đủ.

**Web:** khi bước nội dung lỗi với nguồn `user`:
- câu thông báo: "Phần dàn ý bạn đã sửa có nội dung chưa phù hợp với trẻ. Hãy sửa lại dàn ý rồi duyệt lại, lượt của bạn vẫn được giữ.";
- nút chính "Sửa dàn ý", mở lại màn dàn ý với nội dung hiện tại; không hiện "Thử lại". Áp dụng cho phụ huynh và nhà sáng tạo;
- khi sửa lại: không hiện "Viết lại" (backend không cho sinh lại dàn ý đã duyệt), và chưa đổi nội dung thì chưa duyệt lại được.

### 13.2 Điểm 2: giới hạn khi lượt đã bị trừ

**Truyện chưa có nội dung** (lượt bị trừ do bỏ vào thùng rác hoặc để quá 7 ngày, rồi quay lại làm tiếp):
- "Lượt hiện hành" là lượt đang giữ; nếu không có thì là lượt chưa trả mới nhất của truyện, khi lượt đó có `Settlement = AbandonedCharged` và có ngân sách. Truyện phải còn `Draft` hoặc `OutlineReview`, và job gần nhất không phải dàn ý đầu bị chặn với nguồn `User`. Áp dụng cho `GET ai-budget`, dùng thêm lượt và kiểm tra trước khi thử lại.
- Khi sinh lại, duyệt hoặc thử lại: kiểm tra tạm khoá và ngân sách trước. Đạt thì **đưa lượt đã trừ về trạng thái đang giữ** (`ConsumedAt` và `Settlement` về null) trong cùng transaction, ghi audit `StoryCreditHoldReopened`. Không trừ thêm lượt. Không đạt thì lượt vẫn ở trạng thái đã trừ.
- Từ đó mọi quy tắc của lượt đang giữ áp dụng lại, gồm cả trả lượt nếu bước sau lỗi hệ thống.
- Dùng thêm lượt khi lượt cũ đã trừ: chỉ giữ lượt mới, không đổi lượt cũ.
- Chỉ khôi phục truyện từ thùng rác thì lượt chưa đổi trạng thái; `refundOnAbandon` là `false`.
- Job dọn lượt treo tính 7 ngày từ lần đổi gần nhất của lượt (`UpdatedAt ?? CreatedAt`), để không chốt lại ngay lượt vừa mở.
- Dàn ý đầu bị chặn do người dùng vẫn không được thử lại (kiểm tra này chạy trước).

**Truyện đã có nội dung** (lượt `Completed`): không có ngân sách token. Thử lại học liệu và sửa độ dễ đọc bằng tay được tối đa **5 lần trong 60 phút** mỗi truyện, đếm theo `StoryAuthoringOperation` loại `learning-retry` và `content-repair`. Lần thứ 6 trả `409 AI_RETRY_COOLDOWN`. Gửi lại cùng khoá không tính thêm. `GET ai-budget` trả `retryAvailableAt` cả khi `hasBudget = false`, để web khoá nút với câu "Bạn đã thử lại nhiều lần" thay cho "Hệ thống đang gặp sự cố".

Ảnh và giọng đọc đã có giới hạn tạo lại riêng, không đổi.

### 13.3 Điểm 3: trả lượt khi gói đã hết hạn

Khi trả lượt mà lô gốc đã hết hạn:

| Lý do trả | Xử lý |
|---|---|
| Bước dàn ý hoặc nội dung gần nhất lỗi không do người dùng; kiểm tra đầu vào lỗi kỹ thuật hết lần thử (không gồm trường hợp quyền hoặc hồ sơ trẻ đã đổi); kiểm duyệt viên chặn truyện AI | Tạo lô mới `CreditSource.RefundGrace`, 1 lượt, hết hạn sau **7 ngày**. Lô gốc không cộng lại |
| AI chưa chạy bước nào, yêu cầu bị chặn ở kiểm tra đầu vào, truyện viết tay | Như hiện tại: cộng về lô gốc, không gia hạn |

- **Không gia hạn hai lần:** lượt lấy từ lô `RefundGrace` đã hết hạn thì không được gia hạn nữa, để không giữ lượt mãi.
- Lô `EventGrant` không được gia hạn, vì chỉ dùng trong sự kiện.
- Không sửa `ExpiresAt` của lô gốc, vì sẽ làm sống lại các lượt thừa khác trong lô.
- Lượt còn hạn thì trả về lô gốc như cũ.
- Thống kê "lượt được cấp" không tính lô `RefundGrace`, để không đếm hai lần. Áp dụng cho thống kê Admin, `RevenueStatisticsService` và báo cáo kinh doanh.
- Số lượt còn lại của phụ huynh và nhà sáng tạo đang cộng theo từng nguồn lô (`TokenQuotaService.cs`, `TokenQuotaService.Creator.cs`): phải cộng thêm `RefundGrace`, nếu không người dùng không thấy lượt được trả. Có test cho cả hai vai trò.

`GET ai-budget`: `refundOnAbandon` chỉ là `true` khi lượt trả về **còn dùng được**. Thêm `refundUsableUntil`: hạn dùng của lượt sau khi trả; null khi không hết hạn hoặc không được trả. Web thêm vào hộp xác nhận: "Bạn sẽ được trả lại 1 lượt, dùng được đến HH:mm ngày dd/MM/yyyy." Ghi cả giờ vì hạn tính theo thời điểm, không phải hết ngày.

### 13.4 Điểm 4: chi phí của lần xác định nguồn lỗi

- `BlockedContentAttributor` mở `AiUsageContext` với cờ "không tính vào ngân sách"; `StoryAiTokenRecorder` ghi dòng token với `ExcludedFromBudget = true` và đủ chi phí.
- Điều này thay câu "ngoài `AiUsageContext`" ở mục 4.2. Vẫn chạy ngoài transaction.
- Giữ nguyên kiểu của `AiUsageContext.Current`; cờ là thuộc tính riêng.
- Quá 20 giây thì không có phản hồi nên không ghi được token. Chấp nhận.

### 13.5 Không làm

- Không ghi chi phí ảnh, giọng đọc và lần kiểm duyệt do nhà sáng tạo tự bấm.
- Không thêm kiểm duyệt AI ngay khi người dùng lưu dàn ý.
- Không đổi ngưỡng an toàn, 250.000 token, 5 lỗi và 60 phút.
- Không làm mobile. Không cần migration: `CreditSource` lưu dạng chuỗi, `RefundGrace` vừa độ dài cột.

### 13.6 File chính

**Backend:** `BlockedContentAttributor`, `OutlineService`, `TokenQuotaService` (`.cs`, `.AiBudget.cs`), `StoryAiBudgetDto`, `ContentGenerationService.LearningRetry.cs` và `.Repair.cs`, `AIStoryInputService`, `GrayZoneWorkflowService`, hai finalizer (truyền lý do trả lượt), `CreditSource`, `AiUsageContext`, `StoryAiTokenRecorder`, nơi thống kê hoặc hiển thị nguồn lượt.

**Web:** `useStoryAiBudget.ts`, `CreditFailureActions.tsx`, `generationSnapshot.ts`, `useStoryPipeline.ts`, `StudioWorkspace.tsx`, `StageProgress.tsx`, `OutlinePanel.tsx`, `CreatorGeneration.tsx`, `StudioControls.tsx`, `types/aiStory.ts`, nhãn nguồn lượt.

### 13.7 Test

**Điểm 1:** dàn ý AI viết thì `Unknown` và không gọi bộ kiểm duyệt; dàn ý sửa tay chỉ quét phần đã đổi; phần sửa vi phạm thì `User`; chủ đề vi phạm mà dàn ý không sửa thì `Unknown`. Mở lại: đủ điều kiện thì tạo phiên bản mới chưa duyệt và duyệt lại được với lượt cũ; nguồn `System`, `Unknown`, job đang chạy, đã có nội dung hoặc không đổi chữ nào thì 409.

**Điểm 2:** bỏ thùng rác, khôi phục rồi làm tiếp: không trừ thêm, lượt về đang giữ, token cũ vẫn tính; hết ngân sách thì 409 và dùng thêm lượt được; sau 5 lỗi hệ thống thì bị khoá; job dọn không chốt ngay lượt vừa mở. Học liệu: lần 5 được, lần 6 thì 409, đủ 60 phút thì mở, gửi lại cùng khoá không tính.

**Điểm 3:** đủ các dòng của bảng 13.3; lô còn hạn; lô `RefundGrace` đã hết hạn; lô sự kiện; lượt thừa trong lô cũ không sống lại; thống kê không đếm hai lần; `refundOnAbandon` và `refundUsableUntil`.

**Điểm 4:** lần xác định nguồn có dòng token, có chi phí và không làm tăng ngân sách đã dùng, kể cả khi kết quả là `User`.

**An toàn:** nội dung bị chặn vẫn không thành phiên bản hiện hành sau khi mở lại dàn ý.

**Web:** nút "Sửa dàn ý" chỉ hiện ở bước nội dung với nguồn `user`; lưu xong về màn dàn ý; nút thử lại học liệu bị khoá theo `retryAvailableAt`; câu hạn dùng trong hộp xác nhận.

**Test cũ được đổi kỳ vọng:** các ca trong `BlockedContentAttributorTests` dùng job nội dung với dàn ý không sửa tay. Test khác hỏng thì dừng và báo.

### 13.8 Thứ tự triển khai

1. Backend điểm 4 và phần xác định nguồn của điểm 1.
2. Backend mở lại dàn ý.
3. Backend điểm 2.
4. Backend điểm 3.
5. Web cho cả bốn điểm.
6. Tài liệu: hướng dẫn API Luồng 2 và `docs/api/story-ai-budget-api-test-guide.html`.
