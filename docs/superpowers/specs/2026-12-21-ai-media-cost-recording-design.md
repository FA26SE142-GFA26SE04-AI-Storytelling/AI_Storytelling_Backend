# Thiết kế: ghi chi phí ảnh, giọng đọc và các bước AI làm media

Ngày: 2026-12-21. Phạm vi: Backend (`AI_Storytelling_Backend`) và Frontend (`AI_Storytelling_Frontend/src`).

Trạng thái: đã duyệt ngày 2026-12-21, đã code (Claude, theo cho phép của người dùng).

## 1. Lý do

Admin cần biết một truyện AI tốn bao nhiêu tiền để quyết định giá Gói Sáng tạo, Gói bổ sung và Gói Creator. Tab **Báo cáo & thống kê → Chi phí AI** hiện chỉ cộng bảng `story_ai_token_usages`, tức các lần gọi AI API (dàn ý, nội dung, học liệu, kiểm duyệt, hỗ trợ viết).

Khi làm media, Core gọi thẳng Google mà không qua AI API. Các lần gọi này không được ghi ở đâu:

| Khoản | Nơi gọi | Google tính theo |
|---|---|---|
| Tạo ảnh | `GeminiImageGenerationProvider` | token ảnh đầu ra |
| Giọng đọc | `GeminiTtsProvider` | token âm thanh đầu ra |
| Nghe lại giọng đọc để lấy mốc từng chữ | `GoogleSpeechWordAligner` (prod bật `AI:TTS:AlignWordTimingsWithStt`) | giây âm thanh |
| Kiểm tra ảnh | `GeminiMediaAlignmentEvaluator`, `GeminiMediaSafetyEvaluator`, `GeminiPictureObjectLocator` | token |
| Chuẩn bị media | `GeminiMediaContextExtractor`, `GeminiSemanticSceneSegmentationProvider`, `GeminiIllustrationBeatPlanner`, `GeminiNarrationDirector` | token |
| Soạn hỏi đáp cùng bé | `GeminiStorytellingResponseAuthor`, `GeminiStorytellingFactAuthor` | token |

Ước tính thủ công cho thấy phần thiếu này lớn hơn phần đã ghi. Vì vậy số trên trang hiện không dùng được để định giá.

## 2. Mục tiêu

1. Mỗi phản hồi của Google thuộc bảng ở mục 1 có số dùng lớn hơn 0 thành một dòng, có chi phí VND chụp theo giá lúc gọi.
2. Dòng gắn đúng truyện khi lời gọi phục vụ một truyện.
3. Admin thấy chi phí trọn vẹn của một truyện hoàn thành, tách theo văn bản, ảnh và giọng đọc.
4. Admin nhập được giá ảnh, giá giọng đọc và giá nghe lại.

## 3. Không làm

- Không ghi bù truyện cũ: Google không trả lại số token của lần gọi đã qua.
- Không ghi `GoogleCloudTtsProvider` (gRPC, tính theo ký tự). Prod dùng giọng Gemini để đọc truyện.
- Không ghi các lời gọi lúc bé trò chuyện trực tiếp qua client riêng: `GeminiStorytellingIntentClassifier`, `GeminiStorytellingGroundedAnswerComposer`, `GeminiStorytellingClaimVerifier`, `GoogleSpeechToTextRecognizer`. Chúng không thuộc chi phí tạo truyện.
- Không ghi chi phí máy chủ, lưu trữ, thanh toán.
- Không lấy giá tự động từ Google. Không hỗ trợ giá riêng cho từng model hay giá Priority PayGo.
- Không đổi giá gói, số lượt, ngân sách token hay luật trả lượt.

## 4. Phản mục tiêu

Bị coi là hỏng nếu xảy ra một trong các điều sau:

- Ghi chi phí làm hỏng, làm chậm rõ rệt hoặc làm đổi kết quả của lần tạo ảnh hay giọng đọc.
- Token media bị trừ vào ngân sách của lượt, hoặc làm đổi quyết định trừ/trả lượt. Với truyện phụ huynh, lượt **vẫn đang giữ** trong lúc làm media (`ConsumeStoryCreditAsync` chạy khi media xong), nên rủi ro này là thật.
- Trang hiện chi phí thấp hơn thực tế mà không cảnh báo.
- Prompt, nội dung truyện hoặc dữ liệu của trẻ bị lưu vào bảng hay log.

## 5. Các phương án

| Phương án | Đánh giá |
|---|---|
| A. Ghi chung vào `story_ai_token_usages` | Ít code hơn, nhưng bảng này là sổ ngân sách của lượt. Phải sửa mọi nơi đọc nó để loại dòng media, và "Token / truyện" bị lẫn token ảnh |
| **B. Bảng riêng `ai_media_usages`, ghi tại tầng HTTP** | **Chọn.** Không đụng code ngân sách và lượt. Mỗi lần thử lại được ghi. Một chỗ gắn cho mọi client |
| C. Đếm ảnh và thời lượng audio từ `media_assets` lúc xem thống kê | Không cần ghi thêm, nhưng bỏ sót ảnh bị loại, lần thử lại và các bước kiểm tra, là phần dễ đội chi phí nhất |

## 6. Thiết kế Backend

### 6.1 Entity `AiMediaUsage` (bảng `ai_media_usages`)

`AiMediaUsage : BaseEntity`, trong `src/Core/StoryPlatform.Domain/Entities/AiMediaUsage.cs`:

| Cột | Kiểu | Ghi chú |
|---|---|---|
| `StoryId` | int? | FK `SetNull`; null khi không gắn truyện hoặc truyện đã xóa hẳn |
| `GenerationJobId` | int? | FK `SetNull` |
| `Operation` | string(30) | một khóa ở bảng 6.3 |
| `Model` | string(100) | model lấy từ URL; `speech-to-text` cho nghe lại |
| `HttpStatus` | int | |
| `InputTokens` | int | |
| `TextOutputTokens` | int | văn bản và phần suy nghĩ |
| `MediaOutputTokens` | int | token ảnh hoặc âm thanh |
| `BilledSeconds` | int | chỉ dùng cho nghe lại |
| `CostVnd` | decimal(18,4)? | null khi thiếu một giá cần dùng |

Index: `(StoryId, CreatedAt)` và `CreatedAt`. Có query filter `!IsDeleted` như các bảng khác. **Không có `CreditUsageId`**: bảng này không tham gia luật của lượt.

### 6.2 Giá

Thêm 3 trường `decimal` vào `PlanSettings`, mặc định 0 nghĩa là chưa nhập, độ chính xác (18,2), kiểm tra từ 0 đến `MaxAiTokenPricePerMillionVnd` ở cả service và check constraint:

- `AiImageOutputPricePerMillionTokensVnd`
- `AiSpeechOutputPricePerMillionTokensVnd`
- `AiSpeechToTextPricePerMinuteVnd`

DTO đọc có 3 trường kiểu `decimal`. DTO cập nhật có 3 trường kiểu `decimal?`; bỏ trống thì giữ giá trị hiện tại, như hai giá đang có. Audit `PlanSettingsUpdated` ghi cả 3 trường. Sai giới hạn trả 400 với câu "Đơn giá ảnh, giọng đọc và nghe lại phải từ 0 đến 10.000.000 đồng."

Công thức, làm tròn 4 chữ số (`AwayFromZero`):

```
Tiền văn bản = InputTokens × giá vào / 1.000.000 + TextOutputTokens × giá ra / 1.000.000
Tiền media   = MediaOutputTokens × giá ảnh hoặc giá giọng đọc / 1.000.000
Tiền nghe lại = BilledSeconds × giá mỗi phút / 60
CostVnd      = tổng các phần
```

- Phần văn bản dùng hai giá token chung đang có. Token vào của model ảnh và giọng đọc có giá hơi khác model văn bản, nhưng phần này rất nhỏ so với giá đầu ra. Chấp nhận sai số để Admin không phải nhập thêm ô.
- `CostVnd` là null khi: có token vào hoặc token ra văn bản mà cả hai giá chung bằng 0; có token media mà giá media tương ứng bằng 0; có giây nghe lại mà giá mỗi phút bằng 0. Không ghi số tiền tính thiếu một phần.
- Đổi giá không làm đổi dòng đã ghi.

### 6.3 Bắt số dùng: `AiMediaUsageHandler`

`DelegatingHandler` mới trong `src/Core/StoryPlatform.Infrastructure/AI/`, nhận khóa `operation` lúc đăng ký.

Vị trí: **trong cùng**, sau `MediaRateLimitDelegatingHandler`, để mỗi lần thử lại của tầng resilience đều đi qua.

| `Operation` | Client | Nhãn trên trang |
|---|---|---|
| `image` | `GeminiImageGenerationProvider` | Tạo ảnh |
| `speech` | `GeminiTtsProvider`, client tên `StorytellingReplyTts` | Giọng đọc |
| `wordTiming` | `GoogleSpeechWordAligner` | Căn chữ theo giọng đọc |
| `imageReview` | `GeminiMediaAlignmentEvaluator`, `GeminiMediaSafetyEvaluator`, `GeminiPictureObjectLocator` | Kiểm tra ảnh |
| `mediaPlanning` | `GeminiMediaContextExtractor`, `GeminiSemanticSceneSegmentationProvider`, `GeminiIllustrationBeatPlanner`, `GeminiNarrationDirector` | Chuẩn bị ảnh và giọng đọc |
| `storytelling` | `GeminiStorytellingResponseAuthor`, `GeminiStorytellingFactAuthor` | Soạn hỏi đáp cùng bé |

`ConfigureMediaHttpClient` nhận thêm tham số `operation` bắt buộc, để client thêm sau này không thể quên khai báo.

Cách đọc:

1. Gọi `base.SendAsync`. Lỗi mạng hoặc hủy thì để nguyên ngoại lệ, không ghi.
2. Đọc thân phản hồi bằng `LoadIntoBufferAsync` rồi `ReadAsByteArrayAsync`. **Không dùng `ReadAsStreamAsync`**: `HttpContent` giữ lại cùng một stream, provider đọc sau sẽ nhận stream đã ở cuối. Lỗi mạng khi tải thân phản hồi được để nguyên như hiện nay.
3. Với Gemini, đọc `usageMetadata`:
   - `InputTokens` = `promptTokenCount`.
   - `MediaOutputTokens` = tổng `tokenCount` trong `candidatesTokensDetails` có `modality` là `IMAGE` hoặc `AUDIO`.
   - `TextOutputTokens` = phần còn lại của `candidatesTokenCount`, cộng `thoughtsTokenCount`.
   - Thiếu `candidatesTokensDetails`: với `image` và `speech`, toàn bộ `candidatesTokenCount` là token media; các việc khác là token văn bản.
4. Với nghe lại, đọc `metadata.totalBilledDuration` (dạng `"12.500s"`) và làm tròn lên giây. Không có trường này thì ghi cảnh báo `AI_MEDIA_USAGE_MISSING` và không ghi dòng.
5. Tổng số dùng bằng 0 thì không ghi. Phản hồi không phải 2xx vẫn được ghi nếu có số dùng.
6. Phản hồi 200 nhưng Google từ chối vẽ, hoặc ảnh sau đó bị loại, vẫn được ghi vì đã bị tính tiền.
7. JSON hỏng thì bỏ qua việc ghi, trả nguyên phản hồi.

Ghi qua interface mới `IAiMediaUsageRecorder` (Application, cạnh `IStoryAiTokenRecorder`), triển khai `AiMediaUsageRecorder`: singleton, scope và `DbContext` riêng, `CancellationToken.None`. Lỗi ghi chỉ log `AI_MEDIA_USAGE_RECORD_FAILED` với `StoryId`, `JobId` và loại ngoại lệ. Không log nội dung hay URL.

Handler chỉ đọc số đếm. Không lưu prompt, chữ nghe được, ảnh hay âm thanh.

### 6.4 Gắn đúng truyện

Handler lấy truyện và job từ `AiUsageContext.Current`. Luồng media hiện chưa mở ngữ cảnh này, nên phải mở `AiUsageContext.Begin(storyId, jobId, excludedFromBudget: true)` tại:

| Nơi | Vị trí |
|---|---|
| `MediaGenerationService.ProcessNextAsync` | bao `ProcessParentPackageMediaAsync` và `ProcessClaimedAsync` |
| `ProcessBranchNextAsync` | sau khi nhận nhánh giọng đọc, trước khi lập kế hoạch đọc trước |
| `ProcessImageTaskNextAsync`, `ProcessCreatorChoiceTaskAsync` | sau khi nhận việc |
| 4 hàm tạo bù: `BackfillListeningInstructionAudioAsync`, `BackfillQuizAudioAsync`, `BackfillListeningHotspotsAsync`, `BackfillWordTimingsAsync` | sau khi biết truyện; `jobId` null |
| `MediaGenerationController`, `CreatorMediaUploadsController` | thêm `[StoryAiUsage]`; `MediaGenerationController` gồm cả phần soạn hỏi đáp cùng bé (`StorytellingPackageService`) |

`excludedFromBudget: true` là bắt buộc: nếu luồng media có gọi AI API thì token đó cũng không được trừ vào ngân sách của lượt đang giữ.

Lời gọi ngoài các nơi trên (ví dụ đọc một từ trong sổ tay của bé) được ghi với `StoryId` null: tính vào tổng chi phí, không tính vào truyện nào.

### 6.5 Thống kê (`AdminStatisticsService.AiCost.cs`)

Các số tiền dưới đây cộng **thêm** `ai_media_usages`, lọc theo `CreatedAt` và phạm vi như dòng token: `totalCostVnd`, `costToRevenueRate`, `costVnd` trong chuỗi thời gian, `ByOperationCost` (thêm 6 nhóm ở 6.3), `ByScope`.

Giữ nguyên ý nghĩa, chỉ tính AI API: mọi số token, `uncostedTokenShare`, `ByOperationTokens`, `ByOutcome`, `BudgetUsage`, `costPerCompletedStoryVnd`.

Thêm vào `AiCostStatsTabDto` trường `StoryCost`: bộ khóa kiểu metric như `Summary` (có giá trị kỳ trước). Tách khỏi `Summary` vì test hiện có chốt danh sách khóa của `Summary`.

| Khóa | Ý nghĩa |
|---|---|
| `costedStories` | số truyện đủ số liệu |
| `fullCostPerStoryVnd` | trung bình tổng chi phí của các truyện đó |
| `textCostPerStoryVnd` | phần AI API |
| `imageCostPerStoryVnd` | `image` + `imageReview` |
| `speechCostPerStoryVnd` | `speech` + `wordTiming` |
| `otherMediaCostPerStoryVnd` | `mediaPlanning` + `storytelling` |
| `maxCostPerStoryVnd` | truyện tốn nhất |
| `uncostedMediaCalls` | số dòng media trong kỳ chưa có chi phí |

**Truyện đủ số liệu** là truyện hoàn thành trong kỳ (cách xác định như hiện nay), có ít nhất một dòng `image` và một dòng `speech`, và mọi dòng token lẫn media của truyện đều có `CostVnd`. Cộng mọi dòng của truyện, không lọc theo kỳ. Nhờ vậy truyện tạo trước khi có tính năng này không kéo trung bình xuống.

`CurrentBudget` trả thêm `ImageOutputPricePerMillionVnd`, `SpeechOutputPricePerMillionVnd`, `SpeechToTextPricePerMinuteVnd`.

### 6.6 Migration và seed

- Migration `AddAiMediaUsages`: tạo bảng, thêm 3 cột giá và constraint. Chỉ thêm, không đổi dữ liệu cũ.
- `Database/Seed/68_plan_settings.sql`: thêm 3 cột giá demo, ghi rõ là giá demo trong chú thích.
- `Database/Seed/106_ai_media_usages.sql`: 3 dòng mẫu cho truyện 2 (`image`, `speech`, `wordTiming`). Lúc code phải kiểm lại số 106 chưa bị nhánh khác dùng.

## 7. Thiết kế Frontend

- **Cài đặt tạo truyện AI → Ngân sách & chi phí** (`PlanAiBudgetSection.tsx`, `planSettingsDraft.ts`, `StoryAiSettingsDialog.tsx`, `types/planSettings.ts`): thêm "Giá ảnh tạo ra" và "Giá giọng đọc tạo ra" (đ / 1 triệu token), "Giá nghe lại giọng đọc" (đ / phút). Quy tắc nhập như hai ô giá hiện có.
- **Tab Chi phí AI** (`AiCostStatsTab.tsx`, `AiCostBudgetPanel.tsx`, `statLabels.ts`, `types/adminStatistics.ts`):
  - Thẻ "Chi phí / truyện hoàn thành" hiện `fullCostPerStoryVnd`, dòng phụ "trên N truyện hoàn thành đủ số liệu". Khi `costedStories` bằng 0, thẻ vẫn hiện `costPerCompletedStoryVnd` với dòng phụ "chỉ phần văn bản, chưa có truyện đủ số liệu".
  - Khối mới "Chi phí trung bình một truyện": văn bản, ảnh, giọng đọc, khác và truyện tốn nhất. `costedStories` bằng 0 thì hiện "Chưa có truyện đủ số liệu", không hiện 0 đ.
  - `uncostedMediaCalls` lớn hơn 0: cảnh báo "N lần tạo ảnh, giọng đọc chưa có giá nên chi phí đang thấp hơn thực tế", kèm nút mở cài đặt như cảnh báo token.
  - "Cấu hình hiện tại" hiện thêm 3 giá; bằng 0 thì hiện "Chưa nhập giá".
  - Thêm nhãn cho 6 nhóm việc mới.
- Backend cũ chưa trả `storyCost` hoặc 3 giá: trang giữ cách hiển thị hiện nay, không lỗi; 3 ô giá không hiện và không được gửi đi.

## 8. Trường hợp biên

| Trường hợp | Kết quả |
|---|---|
| Ảnh bị loại rồi vẽ lại 2 lần | 3 dòng `image` |
| Google trả 429 rồi thành công | 1 dòng (lần 429 không có số dùng) |
| Core hết thời gian chờ nhưng Google vẫn làm xong | Không thấy số dùng, không ghi. Giới hạn đã biết |
| Giọng đọc được dùng lại từ truyện khác | Không gọi Google, không có dòng |
| Audio dài được cắt lát để nghe lại | Mỗi lát một dòng |
| Hai ảnh của hai truyện tạo song song | Mỗi dòng đúng truyện của nó |
| Truyện dùng hết ảnh tự tải lên | Không có dòng `image`, không nằm trong `costedStories` |
| Truyện tạo dở lúc deploy | Có thể thiếu vài dòng. Admin chọn kỳ bắt đầu sau ngày deploy |
| Xóa hẳn truyện (ứng dụng chỉ chuyển vào thùng rác; database không cho xóa hẳn truyện đã có lượt credit) | Dòng còn lại với `StoryId` null, tổng chi phí cũ không giảm |

## 9. Test cần viết

**Backend, unit** (dự án test có `InternalsVisibleTo` phù hợp, theo mẫu `AiTokenUsageHandlerTests` và `StoryAiTokenRecorderTests`):

1. Đọc Gemini: tách token ảnh, token chữ và suy nghĩ; trường hợp thiếu `candidatesTokensDetails`.
2. Đọc nghe lại: `"12.500s"` thành 13 giây; thiếu trường thì không ghi.
3. **Provider ảnh và provider giọng đọc vẫn trả đúng nội dung khi chạy qua handler** (kiểm lỗi stream đã ở cuối).
4. Recorder lỗi hoặc JSON hỏng: phản hồi vẫn trả nguyên vẹn.
5. Thử lại: hai phản hồi có số dùng thành hai dòng.
6. Chi phí: đủ giá; thiếu từng giá cần dùng thì null; đổi giá không đổi dòng cũ.
7. **Ngân sách:** truyện phụ huynh đang giữ lượt, chạy media xong thì `GetUsedTokensAsync` và kết quả bỏ truyện không đổi.
8. Mỗi nơi ở mục 6.4 ghi đúng `StoryId`, gồm cả giọng đọc trước chạy song song.
9. DI: 13 client ở mục 6.3 đều có handler với đúng `operation`.
10. Thống kê: từng khóa của `StoryCost`; truyện không có dòng media và truyện có dòng chưa có giá đều bị loại khỏi trung bình; `totalCostVnd`, `ByOperationCost`, `ByScope`, bộ lọc phạm vi và kỳ trước có media; mọi số token không đổi khi thêm dòng media.
11. `PlanSettings`: lưu, giữ giá trị khi bỏ trống, ngoài giới hạn trả 400.

**Backend, PostgreSQL:** migration chạy lên và xuống; xóa hẳn truyện giữ lại dòng với `StoryId` null; seed chạy được.

**Frontend:** 3 ô giá (nhập, lỗi giới hạn, gửi đúng); thẻ và khối chi phí; trạng thái chưa đủ số liệu; cảnh báo chưa có giá; dữ liệu từ backend cũ.

Không sửa kỳ vọng của test cũ. Test cũ hỏng thì dừng và báo.

## 10. Tài liệu cần cập nhật

- `docs/HUONG_DAN_SU_DUNG_API_LUONG_2.md`: mục thống kê chi phí AI (`StoryCost`, phạm vi mới của tổng chi phí).
- `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`: mục 10.2, thêm 3 trường giá.
- `docs/api/story-ai-budget-api-test-guide.html`: kiểm 3 giá và `storyCost`.

## 11. Triển khai và cách kiểm

1. Deploy Backend trước, Frontend sau.
2. Admin nhập đủ 5 giá theo hóa đơn Google. **Dòng ghi trước khi nhập giá sẽ mãi không có chi phí**, nên nhập ngay sau deploy.
3. Tạo một truyện AI mới, có ảnh và giọng đọc. Việc này tốn 1 lượt, phải hỏi trước.
4. Kiểm: có dòng cho từng nhóm việc; số ảnh trong bảng ít nhất bằng số ảnh của truyện; số lượt và ngân sách của tài khoản chỉ đổi như trước.
5. So tổng một ngày với hóa đơn Google. Lệch quá 10% thì tìm nguyên nhân trước khi dùng số để định giá.
6. Giá giới thiệu của Google cho Gemini 3.8 Flash và giọng đọc hết hạn ngày 31/12/2026. Admin cập nhật giá vào ngày 01/01/2027.

## 12. Ràng buộc

- Không đổi luật trừ/trả lượt, ngân sách token, nội dung gửi Google, hay bước duyệt nội dung cho trẻ.
- Không đọc, in hoặc chép `appsettings.*.json`, `.env`, connection string.
- Code theo TDD: viết test, thấy fail, rồi mới sửa.
- Không commit, push hoặc mở PR khi người dùng chưa yêu cầu.
