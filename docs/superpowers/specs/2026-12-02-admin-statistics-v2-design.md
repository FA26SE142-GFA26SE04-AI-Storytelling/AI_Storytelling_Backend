# Thống kê Admin v2 (bản trình bày bảo vệ) — thiết kế Backend

Ngày: 02/12/2026. Thay thế phần API theo tab của `2026-12-01-admin-statistics-design.md`. Phần hạ tầng chung của spec cũ (kỳ, gộp điểm, kỳ trước, giới hạn) **giữ nguyên** và được nhắc lại ở mục 4.

Spec giao diện đi kèm: `AI_Storytelling_Frontend/src/docs/superpowers/specs/2026-12-02-admin-statistics-v2-ui-design.md`.

## 1. Lý do

Trang Thống kê v1 đã lên prod nhưng chưa trình bày được. Có hai vấn đề:

1. **Giao diện không có thứ bậc.** Tab Doanh thu có 10 thẻ to bằng nhau, số vận hành (giao dịch sai tiền, giao dịch hết hạn) đứng ngang hàng với doanh thu, và so sánh kỳ trước mặc định tắt.
2. **Chia tab theo bảng dữ liệu, không theo câu hỏi.** Năm tab hiện có là Doanh thu, Người dùng, Nội dung, Nhà sáng tạo và Lượt AI. Không tab nào cho thấy bé học được gì hay AI có được người kiểm soát không, dù DB đã có đủ dữ liệu: `ReadingSession`, `QuizAttempt`, `VocabularyNotebookEntry`, `StoryGenerationRequest`, `ModerationItem`, `ContentReport`.

Trang này dùng để **trình bày khi bảo vệ đồ án, trên prod**. Prod hiện chỉ có dữ liệu do nhóm tự tạo, nên biểu đồ gần như trống.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**

- Năm tab mới trả lời năm câu hội đồng hay hỏi:

  | Tab | Câu hỏi |
  |---|---|
  | Toàn cảnh | Nền tảng đang hoạt động thế nào? |
  | Bé học tập | Bé có tiến bộ không? |
  | AI & an toàn | AI có được người kiểm soát không? |
  | Doanh thu | Có mô hình kinh doanh không? |
  | Nhà sáng tạo | Hệ sinh thái nội dung có lớn lên không? |

- Mỗi tab có 3–5 số chính, kèm so sánh kỳ trước và dãy số cho sparkline. Biểu đồ chính có thêm chuỗi kỳ trước để vẽ chồng lên kỳ này.
- Có hai script SQL: một script nạp dữ liệu demo khoảng 6 tháng, một script gỡ sạch dữ liệu đó, để biểu đồ trên prod có xu hướng rõ khi trình bày.

**Không làm**

- Không thêm bảng, cột hay migration. Mọi số đều tính từ dữ liệu đang có.
- Không đổi trang Báo cáo đã lưu (`BusinessReport`) và các API `admin/revenue`, `admin/accounts`, `admin/creators` cũ.
- Không thêm công tắc "bao gồm dữ liệu demo". Prod chỉ có dữ liệu của nhóm, nên công tắc này không cần.
- Không có job tổng hợp chạy nền hay bộ nhớ đệm.

**Phản mục tiêu** (có xảy ra là thất bại, dù code chạy đúng)

- Dữ liệu demo làm một bé thật thấy truyện **chưa được người duyệt**.
- Script gỡ để sót dòng demo, hoặc xoá nhầm dòng không phụ thuộc dữ liệu demo (mục 6.4 định nghĩa dòng phụ thuộc).
- Script nạp đụng vào `Id` cố định và trùng với dữ liệu đang có trên prod.
- Một số trên trang mâu thuẫn với một số khác cho cùng một khái niệm. Ví dụ: "lượt đọc hoàn thành" ở tab Toàn cảnh khác với tab Bé học tập cho cùng kỳ.

## 3. Phương án đã chọn

| Phương án | Đánh đổi | Kết quả |
|---|---|---|
| **A. Làm lại API theo 5 tab mới, biểu đồ tự vẽ bằng SVG** | Dùng lại `StatBuckets` và khung DTO đã có test. Không thêm thư viện. | **Chọn** |
| B. Như A nhưng frontend dùng Recharts | Thêm thư viện, khó theo token màu và theme tối | Bỏ |
| C. Một API metric chung theo khoá | Linh hoạt nhưng quá sức với một trang trình bày, khó test | Bỏ |

Dữ liệu demo: **seed lên prod, mọi dòng gắn với tài khoản demo nhận biết qua email, có script gỡ.** Hai cách còn lại là "nhóm tự dùng thật" (quá ít số liệu) và "chỉ làm giao diện chịu dữ liệu thưa" (số quá nhỏ). Phần chịu dữ liệu thưa vẫn làm ở frontend.

## 4. Hợp đồng API chung

Giữ controller `AdminStatisticsController` (route `api/v1/AdminStatistics`) và quyền `[HasPermission(Permissions.Admin.BusinessReportView)]` cho mọi action.

| Method | Route | Ghi chú |
|---|---|---|
| GET | `/overview` | **mới** |
| GET | `/learning` | **mới** |
| GET | `/ai-safety` | **mới** |
| GET | `/revenue` | làm lại (mục 5.4) |
| GET | `/creators` | làm lại, gộp phần Lượt AI (mục 5.5) |
| GET | `/meta` | **mới**, không có tham số kỳ (mục 5.6) |
| ~~GET~~ | ~~`/users`, `/content`, `/credits`~~ | **xoá** cùng DTO, service partial và test của chúng |

### 4.1 Giữ nguyên từ v1

Các phần sau giữ nguyên, không đổi code của `StatBuckets.cs`:

- tham số `from`, `to`, `groupBy`, `compare`;
- tự chọn `groupBy` theo ngưỡng 31 / 182 ngày;
- giới hạn 731 ngày và 120 điểm, cùng các message 400;
- kỳ trước là đoạn liền trước có cùng độ dài;
- gộp điểm theo ngày, tuần (bắt đầu thứ Hai) hoặc tháng, có cắt hai đầu và trả đủ điểm kể cả điểm 0;
- `ChangePercent` làm tròn 1 chữ số và null khi `Previous = 0`;
- ngày tính theo UTC.

### 4.2 Thay đổi khung phản hồi chung

```csharp
public abstract class AdminStatisticsBaseDto
{
    StatPeriodDto Period; StatPeriodDto? PreviousPeriod; string GroupBy;
    Dictionary<string, StatMetricDto> Summary;
    List<StatSeriesPointDto> Series;
    List<StatSeriesPointDto>? PreviousSeries;   // MỚI
}
```

**`PreviousSeries`**

- Chỉ có khi `compare=true`. Ngược lại là null.
- Tính bằng cách chia `PreviousPeriod` với **cùng `groupBy`** của kỳ đang xem.
- Có cùng tập khoá với `Series`.
- Số điểm có thể lệch 1 so với `Series` khi dùng tuần hoặc tháng, vì hai đầu kỳ bị cắt khác nhau. Frontend ghép theo **thứ tự điểm** và bỏ điểm thừa.

**`Series` chứa đúng các khoá liệt kê ở dòng "Series" của từng tab (mục 5).** Frontend chỉ vẽ sparkline cho thẻ có khoá trong `Series`. Khoá chỉ tính được cho cả kỳ (`creatorFund`, `estimatedEarnings`, `publishedStories`, `favorites`) hoặc chụp tại thời điểm xem (`totalCreators`, `activeCreators`, `partnerCreators`) **không** có trong `Series`. Quy tắc tính theo điểm:

- Khoá cộng dồn (đếm, tổng tiền) có giá trị bằng số của riêng từng điểm.
- Khoá tỉ lệ (`*Rate`, `*Accuracy`, `average*`, `avg*`) được tính lại trên dữ liệu của riêng từng điểm. Điểm không có mẫu số thì bằng 0.
- Khoá đếm "khác nhau" (`activeChildren`, `activeParents`, `buyingParents`) được đếm khác nhau **trong từng điểm**. Vì vậy tổng các điểm có thể lớn hơn số của Summary. Đây là điều có chủ đích.

`StatBreakdownRowDto` và `StatOptionDto` giữ nguyên.

### 4.3 Định nghĩa dùng chung giữa các tab

Mỗi khái niệm chỉ có **một hàm tính** dùng chung (private trong `AdminStatisticsService`), để hai tab không bao giờ ra hai số khác nhau.

| Khái niệm | Định nghĩa |
|---|---|
| **Lượt đọc hoàn thành** (`completedReadings`) | `ReadingSession` có `Status = Completed`, tính theo `CompletedAt` trong kỳ. Bé (`ChildProfile`) không bị xoá mềm. |
| **Bé hoạt động** (`activeChildren`) | Số `ChildProfileId` khác nhau có ít nhất một `ReadingSession` với `StartedAt` trong kỳ (mọi trạng thái). |
| **Phụ huynh hoạt động** (`activeParents`) | Giữ đúng định nghĩa `activeAccounts` của tab Người dùng v1 với bộ lọc `Purchase = All` (gồm `RefreshToken.IssuedAt`, `UserAccount.LastLoginAt` và phiên của bé). Tách phần tính đó thành hàm dùng chung trước khi xoá file `.Users.cs`; kết quả phải giữ nguyên. Hạn chế đã biết và chấp nhận: `LastLoginAt` chỉ giữ lần đăng nhập cuối nên số kỳ trước có thể thấp hơn thực tế. |
| **Phụ huynh mới** (`newParents`) | `UserAccount` có `Role = User` và `CreatedAt` trong kỳ. |
| **Doanh thu** (`revenue`) | `PaymentTransaction` có `Status = Paid`, tính theo `PaidAt`, như v1. |
| **Nhóm trạng thái truyện** | Giữ như v1: `draft`, `inReview` (`OutlineReview`, `ContentReview`, `MediaReview`), `approved` (`Approved`, `MediaProcessing`, `Ready`), `rejected`. |

## 5. Từng tab

### 5.1 Toàn cảnh — `GET /overview`

Không có bộ lọc riêng.

**Summary**

| Khoá | Định nghĩa |
|---|---|
| `activeParents` | mục 4.3 |
| `activeChildren` | mục 4.3 |
| `completedReadings` | mục 4.3 |
| `revenue` | mục 4.3 |
| `newParents` | mục 4.3 |

**Series:** đủ 5 khoá trên.

**`funnel`** (`List<StatFunnelStepDto { Key, Label, Value }>`) — phễu theo nhóm phụ huynh **đăng ký trong kỳ** (`newParents`). Mỗi bước đếm số phụ huynh trong nhóm đó:

1. `registered` "Đăng ký": cả nhóm.
2. `childCreated` "Tạo hồ sơ bé": có ít nhất một `ChildProfile` (không xoá mềm, mọi trạng thái).
3. `childRead` "Bé đọc xong truyện": có ít nhất một bé có lượt đọc hoàn thành, **ở bất kỳ thời điểm nào**, không giới hạn trong kỳ.
4. `paid` "Trả phí": có ít nhất một giao dịch `Paid`, ở bất kỳ thời điểm nào.

Bước sau không nhất thiết là tập con của bước trước; một phụ huynh có thể trả phí mà chưa tạo hồ sơ bé. Frontend tính tỉ lệ chuyển đổi bằng `bước / registered`. Phễu không có số kỳ trước.

**Không có khối `attention` ở backend.** Khối "Cần xử lý" của tab Toàn cảnh dùng lại đúng `adminTodo` mà trang Tổng quan và menu đang dùng (frontend, spec UI mục 4), để cả trang chỉ có một định nghĩa cho mỗi việc cần xử lý.

### 5.2 Bé học tập — `GET /learning`

**Bộ lọc riêng**

- `ageBands`: `AgeBand[]`, lọc theo `ChildProfile.AgeBand`.
- `storySources`: `Ai|Manual[]`, lọc theo `Story.Source` của truyện trong phiên đọc.

Cả hai áp cho mọi số của tab. Với `wordsCollected`, `storySources` lần qua `VocabularyNotebookEntry.StoryVocabularyId → StoryVocabulary.StoryVersionId → StoryVersion.StoryId → Story.Source`.

**Summary**

| Khoá | Định nghĩa |
|---|---|
| `completedReadings` | mục 4.3 |
| `activeChildren` | mục 4.3 |
| `avgMinutesPerChild` | tổng `TimeSpentSeconds` của các phiên có `StartedAt` trong kỳ ÷ `activeChildren` ÷ 60, làm tròn 1 chữ số. 0 khi `activeChildren = 0`. |
| `quizAccuracy` | `QuizAttempt` có `AnsweredAt` trong kỳ và `IsCorrect != null`: số câu đúng ÷ số câu đã chấm × 100, làm tròn 1 chữ số. 0 khi không có câu nào. |
| `wordsCollected` | `VocabularyNotebookEntry` có `CollectedAt` trong kỳ và `RemovedAt == null` |

**Series:** đủ 5 khoá.

**Bảng phân tách**

| Bảng | Nội dung |
|---|---|
| `byAgeBand` | Lượt đọc hoàn thành theo `ChildProfile.AgeBand`. `Key` là tên enum (`Age_6_8`, `Age_9_10`…), `Label` là dạng chuỗi của truyện (`"6-8"`, `"9-10"`) để hai tab dùng chung một kiểu nhãn. |
| `byFeeling` | Lượt đọc hoàn thành theo `Feeling`: `VeryLike`, `Like`, `Neutral`, `Dislike` và `None` (khi null). Luôn đủ 5 dòng. |
| `quizScoreBands` | Các phiên đọc có ít nhất một câu quiz đã chấm trong kỳ, chia theo tỉ lệ đúng của phiên. Bốn nhóm: `0-49`, `50-69`, `70-89`, `90-100`, luôn đủ 4 dòng. Tỉ lệ ×100 làm tròn xuống (floor) rồi mới so mốc: 49,9% thuộc `0-49`, 50% thuộc `50-69`. |
| `topStories` | 10 truyện có nhiều lượt đọc hoàn thành nhất, dùng lại `TopStoryDto`. Sắp theo lượt đọc giảm dần; bằng nhau thì `storyId` tăng dần. |

### 5.3 AI & an toàn — `GET /ai-safety`

**Bộ lọc riêng:** `scopes` (`Parent|Creator[]`, theo `Story.Scope`). Áp cho truyện, yêu cầu tạo truyện (qua `StoryId`), mục duyệt (qua `StoryId`, mục không gắn truyện bỏ qua bộ lọc) và báo cáo nội dung (qua `StoryId`).

**Summary**

| Khoá | Định nghĩa |
|---|---|
| `aiStoriesCreated` | `Story` có `Source = Ai` và `CreatedAt` trong kỳ |
| `humanApproved` | trong số truyện trên, truyện có trạng thái hiện tại thuộc nhóm `approved` |
| `approvalRate` | `humanApproved` ÷ (`humanApproved` + số truyện thuộc nhóm `rejected`) × 100, làm tròn 1 chữ số. 0 khi mẫu số bằng 0. |
| `guardrailBlocked` | `StoryGenerationRequest` có `CreatedAt` trong kỳ và `GuardrailDecision = "Block"`, truyện của yêu cầu có `Source = Ai` (bỏ yêu cầu của truyện nhập thủ công) và thoả `scopes`. |
| `avgReviewHours` | `ModerationItem` có `ItemType` thuộc `PublicStoryReview` hoặc `GrayZoneStory`, `DecidedAt` trong kỳ: trung bình (`DecidedAt` − `CreatedAt`) tính bằng giờ, làm tròn 1 chữ số. 0 khi không có mục nào. Mục không gắn `StoryId` thì bỏ qua bộ lọc `scopes`. |
| `contentReports` | `ContentReport` có `CreatedAt` trong kỳ |

**Series:** đủ 6 khoá.

**`pipeline`** (`List<StatFunnelStepDto>`) — phễu của các `StoryGenerationRequest` có `CreatedAt` trong kỳ, truyện có `Source = Ai` và thoả `scopes`. Mỗi bước đếm số yêu cầu:

1. `requested` "Yêu cầu tạo truyện": mọi yêu cầu.
2. `guardrailPassed` "Qua kiểm tra an toàn tự động": `GuardrailDecision = "Allow"`.
3. `reachedHumanReview` "Đến bước người duyệt": truyện của yêu cầu có trạng thái hiện tại thuộc `ContentReview`, `MediaReview`, nhóm `approved` hoặc `Rejected`.
4. `humanApproved` "Được người duyệt": trạng thái hiện tại thuộc nhóm `approved`.
5. `ready` "Sẵn sàng cho bé": trạng thái hiện tại là `Ready`.

Trạng thái là trạng thái **hiện tại**. Phễu này không ghi lại lịch sử, và spec chấp nhận điều đó.

**Bảng phân tách**

| Bảng | Nội dung |
|---|---|
| `byReportReason` | `ContentReport` trong kỳ theo `Reason`. Luôn đủ 6 lý do. |
| `byReviewOutcome` | `ModerationItem` có `DecidedAt` trong kỳ (mọi loại), theo `Status`. Chỉ liệt kê trạng thái có số > 0. |
| `byAgeBand` | `aiStoriesCreated` theo `Story.AgeBand` (chuỗi). `Key` và `Label` đều là chuỗi đó (`"6-8"`…); chuỗi rỗng thành `Key = "unknown"`. |

### 5.4 Doanh thu — `GET /revenue` (làm lại)

**Bộ lọc riêng:** chỉ giữ `planIds` và `planTypes` với quy tắc như v1. **Bỏ** `statuses` và `confirmation` (quyết định ở mục 11).

**Summary**

| Khoá | Định nghĩa |
|---|---|
| `revenue` | mục 4.3 |
| `paidTransactions` | như v1 |
| `averageOrderValue` | như v1 |
| `buyingParents` | như v1 |
| `repeatBuyingParents` | như v1 |
| `repeatRate` | `repeatBuyingParents` ÷ `buyingParents` × 100, làm tròn 1 chữ số. 0 khi `buyingParents = 0`. |
| `creatorFund` | như v1 |

Bỏ các khoá `pendingTransactions`, `expiredTransactions`, `mismatchTransactions` và `manualPaidRevenue`. Số vận hành đã có ở khối "Cần xử lý" (`adminTodo`).

**Series:** `revenue`, `paidTransactions`, `averageOrderValue`, `buyingParents`, `repeatRate`. Không có `creatorFund` và `repeatBuyingParents`.

**Bảng:** `byPlan`, `byPlanType`, `planOptions` giữ như v1. Bỏ `byStatus`, `byConfirmation` và cờ `revenueExcludedByStatusFilter`.

### 5.5 Nhà sáng tạo — `GET /creators` (làm lại)

Giữ nguyên bộ lọc, phân trang, quy tắc chia quỹ, bảng `creators` và `byTier` của v1.

**Summary:** giữ mọi khoá của v1 và thêm hai khoá. Quy tắc của hai khoá mới lấy nguyên từ tab Lượt AI v1:

- `aiCreditsGranted`: giống `granted` của v1;
- `aiCreditsUsed`: giống `used` của v1.

Hai khoá này **không** chịu bộ lọc creator (`tiers`, `statuses`, `search`). Chúng là số của toàn hệ thống.

**Series:** `storiesCreated`, `validReads`, `views` (như v1), thêm `aiCreditsGranted` và `aiCreditsUsed`. Các khoá còn lại chỉ có trong Summary.

**Bảng mới:** `creditsUsedBySource` (lấy từ `usedBySource` của v1).

### 5.6 Mốc dữ liệu — `GET /meta`

```json
{ "dataStartDate": "2026-06-03", "today": "2026-12-02" }
```

- `dataStartDate`: ngày UTC nhỏ nhất trong `UserAccount.CreatedAt` của tài khoản `Role = User`. Không có tài khoản nào thì bằng `today`.
- `today`: ngày UTC hiện tại.
- Frontend dùng hai giá trị này cho kỳ "Toàn thời gian": `from = max(dataStartDate, today − 730 ngày)`, `to = today`.

## 6. Dữ liệu demo

### 6.1 Nhận diện

Mọi tài khoản demo có email kết thúc bằng **`@demo.taletale.vn`** và username bắt đầu bằng `demo_`. Mọi dòng demo khác gắn với các tài khoản này qua khoá ngoại:

- bé thuộc phụ huynh demo;
- phiên đọc thuộc bé demo;
- giao dịch có người trả là phụ huynh demo;
- truyện có tác giả là tài khoản demo;
- mục duyệt, báo cáo nội dung và lượt AI gắn với truyện hoặc tài khoản demo.

### 6.2 File

- `Database/Demo/demo-statistics-load.sql`: nạp dữ liệu.
- `Database/Demo/demo-statistics-remove.sql`: gỡ dữ liệu.
- `Database/Demo/README.md`: cách chạy và cách kiểm. Claude viết file này.

Hai file SQL dành cho PostgreSQL và chạy bằng `psql` trong một transaction (`BEGIN … COMMIT`). Không sửa `Database/Seed` và `Seed-Database.ps1`.

### 6.3 Quy tắc của script nạp

- **Không ghi `"Id"`.** Để sequence tự sinh. Khi cần nối các dòng với nhau, dùng `INSERT … RETURNING` hoặc tra lại theo username hoặc email demo.
- **Chạy lại được.** Nếu đã có tài khoản `@demo.taletale.vn` thì `RAISE NOTICE` và dừng, không nạp lần hai.
- **Mốc thời gian tương đối theo `NOW()`**, trải đều trong 182 ngày gần nhất, để biểu đồ luôn "mới" vào ngày trình bày. Phân bố tăng dần theo thời gian để thấy xu hướng lớn lên, có dao động theo tuần (cuối tuần đọc nhiều hơn). Tạo bằng `generate_series` và `random()` với `setseed(0.42)` để lần nào chạy cũng ra cùng một bộ số.
- **Quy mô mục tiêu**, có thể lệch ±20%:

  | Loại | Số lượng |
  |---|---|
  | Phụ huynh | 60 |
  | Bé | 85, tạo hồ sơ bé ở khoảng 85% phụ huynh |
  | Phiên đọc | ~2.200, ~75% Completed, còn lại Abandoned, Reading hoặc Started |
  | Câu quiz đã chấm | ~4.500, tỉ lệ đúng tăng dần từ ~62% lên ~80% theo thời gian |
  | Từ vựng thu thập | ~1.200 |
  | Truyện AI của phụ huynh demo | 140 |
  | Yêu cầu tạo truyện | 155, trong đó ~6% `Block` |
  | Nhà sáng tạo | 8, trong đó 2 `Partner` |
  | Mục duyệt | đủ để `avgReviewHours` nằm khoảng 4–20 giờ |
  | Báo cáo nội dung | 25, có trạng thái `Pending` lẫn đã xử lý |
  | Giao dịch Paid | ~140, có ~25% phụ huynh mua lại |
  | Giao dịch Pending, Expired, Mismatch | vài giao dịch mỗi loại |
  | Lượt AI | cấp và dùng tương ứng |
  | Đơn đăng ký nhà sáng tạo | 2, ở trạng thái `Pending` |

- **Ràng buộc DB.** Thoả mọi CHECK và khoá ngoại hiện có. Ví dụ, `reading_sessions` cần đúng một trong `ChildAccessCredentialId` và `SupervisorSessionId`, nên phải tạo `child_access_credentials` cho bé demo. Lấy cột và ràng buộc từ migration và từ `Database/Seed` hiện có.
- **Giao dịch Paid đi kèm quyền lợi.** Mỗi giao dịch `Paid` demo tạo đủ các dòng mà luồng thanh toán thật tạo khi một giao dịch được xác nhận (ví dụ `UserSubscription`, `CreditLot`), lấy theo code xử lý giao dịch Paid hiện có. Nhờ vậy `PaymentReconciliationService` không mở `PaymentReconciliationException` cho dữ liệu demo. Lượt AI demo được dùng (`CreditUsage`) trừ vào các `CreditLot` này.
- **Truyện và an toàn trẻ em.** Đây là ràng buộc cứng.
  - Phiên đọc của bé demo chỉ trỏ tới truyện đã được người duyệt, đang `Ready` và `IsPublished = true`, cùng `StoryVersion` tương ứng. Đó có thể là **truyện có sẵn** hoặc **truyện của nhà sáng tạo demo** (dưới đây). Khoảng 35% phiên đọc trỏ tới truyện của nhà sáng tạo demo để tab Nhà sáng tạo có lượt đọc hợp lệ.
  - Truyện AI demo của phụ huynh có `Scope = Parent`, thuộc về phụ huynh demo, nên chỉ gia đình demo đó thấy. Truyện ở trạng thái `Ready` hoặc `Approved` chỉ được có **nội dung chép từ một truyện đã `Ready` và đã xuất bản**. Truyện ở các trạng thái khác (đang duyệt, bị từ chối, nháp) có `IsPublished = false` và `ChildVisibleAt = NULL`.
  - Truyện của nhà sáng tạo demo được xuất bản (`Scope = Creator`, `IsPublished = true`) cũng **chép nội dung từ truyện đã `Ready` và đã xuất bản**, kèm mục duyệt `PublicStoryReview` ở trạng thái `Approved`.
  - Script không được tạo truyện mà bé thấy được với nội dung chưa từng được người duyệt.
- **Mật khẩu.** Tài khoản demo dùng đúng `PasswordHash` của tài khoản seed `parent_demo1`, lấy bằng sub-select theo username. Nếu không có tài khoản đó thì đặt một hash không đăng nhập được. Không ghi mật khẩu dạng chữ vào script.
- **Không tạo:** thông báo (`notifications`), refresh token ngoài mức cần cho ràng buộc, audit log hay telemetry.

### 6.4 Quy tắc của script gỡ

- Xoá **cứng** theo thứ tự khoá ngoại, từ bảng con lên bảng cha. Chỉ xoá dòng nối được về tài khoản `@demo.taletale.vn` như mục 6.1.
- Bảng nào có dòng demo trỏ tới **truyện có sẵn** (ví dụ phiên đọc) thì chỉ xoá phần demo; không bao giờ xoá truyện có sẵn.
- Truyện của nhà sáng tạo demo được xuất bản nên tài khoản thật (của nhóm) có thể đọc, yêu thích hay đánh giá chúng. Những dòng trỏ tới **truyện demo** (phiên đọc, tiến độ đọc, yêu thích, đánh giá, báo cáo, mục duyệt, từ vựng…) bị xoá **bất kể của tài khoản nào**, vì chúng phụ thuộc vào dữ liệu demo. Script in ra số dòng loại này thuộc tài khoản không phải demo trước khi xoá.
- Xoá cả `PaymentReconciliationException`, `UserSubscription`, `CreditLot`, `CreditUsage` gắn với giao dịch hoặc tài khoản demo.
- Cuối script, đếm lại các dòng demo còn sót trong từng bảng. Còn dòng nào thì `RAISE EXCEPTION` để transaction rollback.
- Chạy lại khi đã gỡ hết: không lỗi, chỉ báo 0 dòng.

### 6.5 Chạy trên prod

Codex chỉ viết script và **không chạy trên DB nào**, đúng mục "Database migrations" của `AGENTS.md`. Claude chạy thử trên DB local: seed gốc, rồi nạp demo, gỡ demo, nạp lại. Mỗi lần chạy trên prod phải được người dùng xác nhận riêng.

## 7. File cần sửa

**Tạo mới**

- `src/Core/StoryPlatform.Application/Features/AdminStatistics/DTOs/OverviewStatsTabDtos.cs`
- `.../DTOs/LearningStatsTabDtos.cs`
- `.../DTOs/AiSafetyStatsTabDtos.cs`
- `.../DTOs/StatsMetaDto.cs`. `StatFunnelStepDto` đặt trong `AdminStatisticsDtos.cs`.
- `.../Services/AdminStatisticsService.Overview.cs`
- `.../Services/AdminStatisticsService.Learning.cs`
- `.../Services/AdminStatisticsService.AiSafety.cs`
- `.../Services/AdminStatisticsService.Shared.cs`: các hàm dùng chung ở mục 4.3 cần truy vấn DB.
- `.../StatSeries.cs`: hàm thuần dựng `Series`/`PreviousSeries`, đếm lượt đọc, bé hoạt động, phụ huynh mới, tính tỉ lệ (public để test trực tiếp).
- Test tương ứng trong `tests/StoryPlatform.UnitTests/Features/AdminStatistics/`
- `Database/Demo/demo-statistics-load.sql`
- `Database/Demo/demo-statistics-remove.sql`

**Sửa**

- `AdminStatisticsController.cs`: thêm 4 action, bỏ 3 action.
- `IAdminStatisticsService.cs`
- `AdminStatisticsDtos.cs`: thêm `PreviousSeries`, `StatFunnelStepDto`.
- `AdminStatisticsService.Revenue.cs`, `AdminStatisticsService.Creators.cs`, `RevenueStatsTabDtos.cs`, `CreatorsStatsTabDtos.cs`
- Phần chung tính `Series` để sinh thêm `PreviousSeries`.
- `tests/StoryPlatform.IntegrationTests/Api/AdminStatisticsApiTests.cs`
- `tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json`

**Xoá**

- `AdminStatisticsService.Users.cs`, `AdminStatisticsService.Content.cs`, `AdminStatisticsService.Credits.cs`
- `UsersStatsTabDtos.cs`, `ContentStatsTabDtos.cs`, `CreditsStatsTabDtos.cs`. Trước khi xoá, chuyển `TopStoryDto` và `StoryStatusGroup` sang file DTO còn dùng.
- Test của ba tab đó. Test so khớp với API cũ chuyển sang tab mới khi vẫn còn khoá tương ứng.

## 8. Trường hợp biên

- Kỳ không có dữ liệu: mọi số bằng 0; `funnel` và `pipeline` đủ bước với giá trị 0.
- `compare=false`: `PreviousSeries = null`; `Previous` và `ChangePercent` null.
- Kỳ trước có số điểm khác kỳ đang xem (tuần hoặc tháng): xem mục 4.2.
- Bé hoặc tài khoản bị xoá mềm: query filter ẩn đi, không đếm.
- Phiên đọc trỏ tới truyện đã xoá mềm: vẫn tính vào `completedReadings` nếu bé còn. Riêng `topStories` bỏ truyện đó. Khi lọc `storySources`, phiên của truyện đã xoá mềm bị loại vì không xác định được nguồn (chấp nhận).
- `QuizAttempt` có `IsCorrect = null` (chưa chấm): không vào `quizAccuracy` và `quizScoreBands`.
- `ModerationItem` có `DecidedAt` nhưng `CreatedAt > DecidedAt` (dữ liệu lỗi): bỏ qua khi tính `avgReviewHours`.
- `GET /meta` khi chưa có phụ huynh nào: `dataStartDate = today`.
- Script nạp chạy lần hai: dừng có thông báo, không nhân đôi dữ liệu.
- Script gỡ chạy trên DB không có dữ liệu demo: không lỗi.

## 9. Test cần viết

**Unit** (in-memory, như test v1)

- `Shared`: `completedReadings` và `activeChildren` tính một lần nhưng tab Toàn cảnh và tab Bé học tập ra **cùng số** trên cùng dữ liệu.
- `PreviousSeries`: null khi `compare=false`; đúng số điểm và giá trị khi `compare=true`, cho `day`, `week`, `month`; trường hợp lệch 1 điểm.
- `Series` của mỗi tab có đúng tập khoá ghi ở mục 5. Khoá tỉ lệ được tính lại theo từng điểm, không cộng dồn.
- Toàn cảnh: phễu đếm đúng từng bước, kể cả phụ huynh trả phí mà không có hồ sơ bé.
- Bé học tập:
  - `avgMinutesPerChild` và `quizAccuracy` khi mẫu số bằng 0;
  - `byFeeling` có dòng `None`;
  - `quizScoreBands` chia đúng ở các mốc 49/50, 69/70 và 89/90;
  - bộ lọc `ageBands` và `storySources`;
  - `topStories` sắp đúng khi hoà.
- AI & an toàn:
  - `approvalRate`;
  - `guardrailBlocked` và `pipeline` chỉ đếm `Block` của truyện `Source = Ai`, bỏ truyện nhập thủ công;
  - `avgReviewHours` bỏ dữ liệu lỗi;
  - `pipeline` đủ 5 bước;
  - bộ lọc `scopes`.
- Doanh thu: `repeatRate`, và các khoá đã bỏ không còn trong `Summary`.
- Nhà sáng tạo: `aiCreditsGranted` và `aiCreditsUsed` khớp `granted` và `used` của v1, và không đổi khi lọc `tiers`.
- So khớp với API cũ, như mục 6 của spec v1, cho các khoá còn giữ: `revenue`, `paidTransactions`, `buyingParents`, `repeatBuyingParents`, `creatorFund`, summary của Nhà sáng tạo và `activeParents`.

**Integration** (`AdminStatisticsApiTests`)

- Admin gọi được `overview`, `learning`, `ai-safety`, `revenue`, `creators` và `meta` (200).
- `users`, `content` và `credits` trả 404.
- Moderator, Creator, phụ huynh và người không có token bị từ chối (403/401).
- Tham số sai trả 400 với đúng message v1.
- Snapshot phân quyền được cập nhật.

**Script demo** (Claude chạy thủ công trên DB local, không phải test tự động)

- Sau khi nạp, gọi 5 API cho kỳ 182 ngày: mọi số chính > 0, biểu đồ có xu hướng tăng.
- Gỡ xong, các số quay về đúng như trước khi nạp.
- Nạp hai lần thì lần hai dừng.

## 10. Tài liệu cần cập nhật

- `docs/API_FRONTEND_ACTOR_FLOWS.md`, mục AD2: thay danh sách route, tham số và khung phản hồi.
- `Database/Demo/README.md`: Claude viết.
- Hướng dẫn test API theo mục 13 của `CLAUDE.md` (`docs/api/admin-statistics-api-test-guide.html`): Claude viết sau khi code xong.

## 11. Quyết định của Claude (người dùng chưa duyệt riêng)

- Tab "Toàn cảnh" đặt tên khác trang "Tổng quan" có sẵn của staff để tránh nhầm.
- Bỏ bộ lọc `statuses` và `confirmation` của tab Doanh thu, vì số vận hành đã có ở "Cần xử lý". Mục tiêu bây giờ là trình bày, không phải đối soát.
- "Cần xử lý" dùng lại `adminTodo` của frontend thay vì một danh sách mới ở backend, để không có hai định nghĩa cho cùng một việc.
- Tab AI & an toàn chỉ tính truyện `Source = Ai`.
- Dữ liệu demo gồm cả quyền lợi của giao dịch Paid, và cho bé demo đọc truyện của nhà sáng tạo demo. Script gỡ xoá mọi dòng trỏ tới truyện demo, kể cả của tài khoản nhóm.
- Phễu Toàn cảnh tính theo nhóm phụ huynh đăng ký trong kỳ, các bước sau tính ở bất kỳ thời điểm nào.
- Phễu AI dùng trạng thái hiện tại của truyện, không dựng lại lịch sử.
- `aiCreditsGranted` và `aiCreditsUsed` là số toàn hệ thống, không chịu bộ lọc creator.
- Email demo dùng đuôi `@demo.taletale.vn`. Seed cố định `setseed(0.42)`. Dữ liệu trải 182 ngày tính lùi từ lúc nạp.
- Tài khoản demo dùng chung hash mật khẩu với `parent_demo1`, nên có thể đăng nhập để trình bày.
