# Thống kê Admin: sửa 3 chỗ gây hiểu sai và bỏ khối dư

- Ngày: 26/12/2026 · Trạng thái: đã duyệt ngày 26/12/2026
- Repo: `AI_Storytelling_Backend` (B) và `AI_Storytelling_Frontend` (F, đường dẫn tính từ `src/`)
- Nối tiếp: `2026-12-26-admin-stats-fix-and-declutter-design.md` (đã merge)
- Sửa một phần: `2026-12-19-ai-error-statistics-design.md` (cách đếm lỗi, bố cục tab Lỗi AI)

## 1. Lý do

Rà lại 7 tab ngày 26/12/2026 (DB local, tài khoản admin):

| # | Chỗ gây hiểu sai | Bằng chứng | Nguyên nhân |
|---|---|---|---|
| 1 | Yêu cầu bị chặn đúng quy định bị tính là lỗi AI | Toàn thời gian: 9/10 "Lần lỗi" là ý tưởng bị bộ lọc chặn; tab AI & an toàn cũng ghi 9 yêu cầu bị chặn | `LoadAiErrorsAsync` lấy cả `InputBlocked` |
| 2 | "Truyện đã xuất bản" luôn thay đổi 0,0% | 58 ở mọi kỳ | `PublishedStories` đếm truyện đang công khai lúc xem, nên kỳ trước ra đúng cùng một số |
| 3 | Nhãn "Mới" sai chỗ | Toàn thời gian: mọi thẻ có số ghi "Mới, so với kỳ liền trước (10/11–03/06)". "Lỗi hệ thống: 1" có nhãn "Mới" màu xanh | Luôn gửi `compare: true`; kiểu `--new` không xét chỉ số càng tăng càng xấu |

Ngoài ra còn các khối lặp số đã có ở chỗ khác (mục 5).

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Tab Lỗi AI chỉ đếm sự cố thật.
- Chỉ hiện so sánh khi hai kỳ so được với nhau.
- Bỏ khối lặp ở tab Tác giả, Doanh thu, Lỗi AI, Chi phí AI.

**Không làm**
- Chỉ số mới: gói đang hoạt động, lợi nhuận sau chi phí AI, việc đang chờ duyệt, tỉ lệ đọc hết truyện, số dư từng tác giả, tỉ lệ lỗi AI.
- Câu chữ trạng thái trống của tab Chi phí AI.
- Xoá field khỏi API. `byPlan`, `byPlanType`, `byTier`, `creditsUsedBySource`, `byStep`, `byOutcome`, `failuresBySource`, `affectedStories` vẫn được trả.
- Migration, đổi endpoint, báo cáo đã lưu, thống kê phía creator và phụ huynh.

**Phản mục tiêu**
- Một yêu cầu bị chặn vì an toàn không xuất hiện ở tab nào.
- Mất cách xem token theo việc khi Admin chưa nhập đơn giá.
- Đổi màu hoặc nhãn của `KpiCard` ở các màn khác.

## 3. Phương án

**Đếm yêu cầu bị chặn**

| Phương án | Đánh giá |
|---|---|
| A. Giữ cách đếm, thêm ghi chú | Loại: thẻ lớn nhất vẫn sai |
| B. Bỏ mọi lỗi nhóm "Nội dung không phù hợp" | Loại: mất cả lần AI từ chối vẽ hoặc truyện AI viết ra không đạt an toàn. Đó là truyện của người dùng bị hỏng thật |
| **C. Chỉ bỏ ý tưởng, nội dung nhập vào bị chặn (`InputBlocked`) (chọn)** | Đúng với "hệ thống chạy đúng"; các lỗi khác giữ nguyên |

**Phạm vi:** người dùng chọn "Sửa sai và bỏ dư" ngày 26/12/2026, chưa thêm chỉ số.

## 4. Sửa 3 chỗ gây hiểu sai

### 4.1 Yêu cầu bị chặn không phải lỗi AI

**B, `AdminStatisticsService.AiErrors.cs`**
- `LoadAiErrorsAsync` chỉ lấy request có `Status == InputCheckFailed`. Bỏ nhánh `blocked`.
- Request đó luôn có nguồn `System`, nhóm `AiErrorCategory.Of(ReasonCode)`.
- Áp dụng cho mọi số của tab: thẻ, biểu đồ, kỳ trước, nguồn, bước, bảng.
- Job, bước hỗ trợ và mở rộng dàn ý giữ nguyên, kể cả nhóm `blockedContent`.

**B, `AdminStatisticsService.AiSafety.cs`**
- `guardrailBlocked` hiện chỉ đếm request của truyện `Source == Ai`. Truyện phụ huynh tải lên là `Manual` và cũng có thể bị chặn. Sau khi bỏ khỏi Lỗi AI, các lần này sẽ không còn ở đâu, nên phải đếm tại đây.
- Đếm mọi request có `GuardrailDecision == Block` và `CreatedAt` trong kỳ.
- Khi lọc phạm vi, chỉ lấy request có truyện thuộc phạm vi. Khi không lọc, đếm cả request mà truyện không còn (cùng quy tắc với báo cáo nội dung).
- `pipeline`, `aiStoriesCreated`, `humanApproved` giữ nguyên, chỉ tính truyện AI.

**F**
- Thẻ "Yêu cầu bị chặn tự động" có dòng phụ: `Gồm cả truyện phụ huynh tải lên`.
- Ghi chú dưới "Lỗi hay gặp" thành: `Chỉ tính lỗi còn được lưu. Lỗi đã bị ghi đè khi thử lại có thể không có ở đây. Yêu cầu bị chặn vì nội dung không phù hợp nằm ở tab AI & an toàn.`

### 4.2 Truyện đang công khai là số hiện tại

- **B, `AdminStatisticsService.Creators.cs`:** `publishedStories` luôn có `previous = null`, `changePercent = null`, cùng nhóm với `activeCreators` và `favorites`.
- **F:** nhãn `publishedStories` trong `SUMMARY_LABEL` thành `Truyện đang công khai`, trùng tên cột trong bảng. Dòng phụ: `Tính tại thời điểm xem`.

### 4.3 Chỉ so sánh khi có kỳ trước

- **F, `useAdminStats.ts`:** `toCommonQuery` gửi `compare: range.preset !== 'all'`. Kỳ tự chọn trùng với toàn thời gian vẫn so sánh như thường.
- **F, `adminStatisticsService.ts` và `moderationStatisticsService.ts`:** đang ghi đè `compare: true` ở mọi lời gọi; bỏ phần ghi đè, gửi đúng giá trị nơi gọi truyền vào (phát hiện khi thử trên app).
- **F, `StatsTabResults`:** truyền `showChange={metric.previous !== null}` cho `KpiCard`. API trả `previous = null` cho mọi chỉ số khi `compare = false`, nên không cần xét thêm `previousPeriod`. Khi sai thì thẻ không có nhãn thay đổi và không có dòng "so với…". Quy tắc này dùng chung cho 4.2.
- Biểu đồ đã tự bỏ đường và chú thích kỳ trước khi `previousSeries` là null, không sửa.
- **F, `KpiCard`:** nhãn "Mới" của chỉ số có `invert` thêm class `is-bad`. Chỉ số thường giữ màu hiện tại. Trong CSS cần `.kpi-card-change--new.is-bad { color: var(--danger); }`, vì `--new` đứng sau và đang đè `is-bad`.
- `changeState` không đổi.

## 5. Bỏ khối dư (F)

| Tab | Bỏ | Số đó còn ở đâu |
|---|---|---|
| Tác giả | Thẻ, nút biểu đồ "Lượt AI đã dùng" và khối "Lượt AI đã dùng theo nguồn" | Tổng lượt đã dùng: tab Chi phí AI |
| Tác giả | Khối "Theo cấp" | Dòng phụ thẻ "Lượt đọc hợp lệ" ghi số nhà sáng tạo và số đối tác |
| Doanh thu | Khối "Theo loại gói" | Bảng "Chi tiết theo gói" có cột Loại gói và Doanh thu |
| Lỗi AI | Khối "Lỗi theo bước" | Cột Bước của bảng và bộ lọc Bước |
| Lỗi AI | Thẻ "Truyện bị ảnh hưởng" | Cột Truyện của bảng |
| Chi phí AI | Khối "Token theo việc" khi đã có chi phí | Gộp vào "Chi phí theo việc" |

**Mất hẳn, đã cân nhắc:** lượt AI đã dùng chia theo nguồn, và biểu đồ lượt AI đã dùng theo ngày. Tab Chi phí AI chỉ có tổng đã dùng và nguồn của lượt **đã cấp**.

**Chi phí theo việc**
- Có ít nhất một dòng `byOperationCost` khác 0: hiện một khối "Chi phí theo việc". Việc có token thì nhãn kèm token, ví dụ `Dàn ý · 6.250 token`. Việc chỉ có media thì không kèm.
- Mọi dòng chi phí bằng 0 (chưa nhập đơn giá): hiện khối "Token theo việc" như hiện nay, không hiện khối chi phí trống.
- Dòng gộp "Khác" của `RankedBars` không kèm token.

**Bố cục**
- Tab Tác giả và Lỗi AI còn 3 thẻ: dùng class chung `admin-stats-three-cards`, mỗi thẻ 4/12 cột. Dưới 768px, thẻ đầu chiếm trọn hàng, hai thẻ sau mỗi thẻ nửa hàng.
- Tab Doanh thu không còn `side`: `StatsTabResults` nhận `side` tuỳ chọn. Không có thì không vẽ khung trống và biểu đồ chiếm trọn hàng.
- Tab Chi phí AI: "Chi phí theo phạm vi" chiếm trọn hàng để không hở ô. Khi API không trả `storyCost` thì giữ nửa hàng.
- Thẻ của tab Lỗi AI: Lần lỗi, Người gặp lỗi, Lỗi hệ thống. Tab Tác giả: Lượt đọc hợp lệ, Truyện đang công khai, Quỹ tác giả.

Bỏ import và hằng không còn dùng. Kiểu dữ liệu trong `types/adminStatistics.ts` giữ nguyên vì API vẫn trả.

## 6. Trường hợp biên

- Kỳ chỉ có yêu cầu bị chặn: tab Lỗi AI hiện trạng thái trống; tab AI & an toàn hiện số bị chặn.
- Lọc Nguồn lỗi "Người dùng" vẫn có kết quả khi truyện hoặc hồ sơ bé thay đổi giữa chừng, hoặc job được xác định do người dùng.
- Kỳ trước bằng 0 ở các kỳ khác "Toàn thời gian": vẫn hiện "Mới".
- Kỳ không có doanh thu và mọi số khác bằng 0: trạng thái trống như cũ.
- Đang ở "Toàn thời gian" rồi đổi sang "30 ngày": phần so sánh hiện lại sau lần tải mới.
- Backend cũ, frontend mới: `publishedStories` có thể còn hiện 0,0% cho tới khi backend lên. Không cần xử lý riêng; merge Backend trước.

## 7. File

**B**
- Sửa: `AdminStatistics/Services/AdminStatisticsService.{AiErrors,AiSafety,Creators}.cs`
- Test: `AiErrorStatsTabTests.cs`, `CreatorsStatsTabTests.cs`, `AiSafetyStatsTabTests.cs`
- Tài liệu: `docs/API_FRONTEND_ACTOR_FLOWS.md` mục AD2 (thêm dòng tab Lỗi AI, `publishedStories` không có `previous`, phạm vi mới của `guardrailBlocked`); thêm một dòng "cập nhật 26/12/2026" vào spec 19/12

**F**
- Sửa: `app/components/stats/KpiCard.tsx`, `app/styles/components/stats/KpiCard.css`, `app/styles/features/staff/admin-statistics/AdminStatistics.css`, và trong `app/features/staff/admin-statistics/`: `useAdminStats.ts`, `StatsSeriesSection.tsx`, `statLabels.ts`, `AiSafetyStatsTab.tsx`, `AiErrorsStatsTab.tsx`, `AiCostStatsTab.tsx`, `CreatorsStatsTab.tsx`, `RevenueStatsTab.tsx`
- Sửa thêm: `app/services/adminStatisticsService.ts`, `app/services/moderationStatisticsService.ts`
- Test: các file test tương ứng đang có trong `tests/unit/`

Không tạo và không xoá file code.

## 8. Test

Viết trước, chạy thấy thất bại rồi mới sửa.

**B**
- `InputBlocked` không có trong thẻ, bảng, biểu đồ và kỳ trước; `InputCheckFailed` vẫn có, nguồn `system`.
- Job `CONTENT_SAFETY_BLOCKED` và `GRAY_ZONE_BLOCKED` vẫn được đếm.
- `guardrailBlocked` đếm request bị chặn của truyện `Manual`; lọc phạm vi đúng; `pipeline` không đổi khi có truyện `Manual`.
- `publishedStories` có `previous` null khi `compare = true` (thêm vào `Compare_SnapshotMetricsHaveNoPrevious`); `views` vẫn có `previous`.

**F**
- "Toàn thời gian" gửi `compare: false`; các kỳ khác gửi `true`.
- `previous` null: thẻ không có nhãn thay đổi, không có "so với", và `aria-label` cũng không nhắc.
- "Mới" của chỉ số `invert` có `is-bad`; của chỉ số thường thì không.
- Tab Tác giả, Lỗi AI: đúng 3 thẻ, không còn khối đã bỏ.
- Tab Doanh thu: không còn "Theo loại gói", không có khung bên trống.
- Tab Chi phí AI: có chi phí thì một khối kèm token; chi phí bằng 0 thì hiện "Token theo việc".

**Kỳ vọng cũ phải đổi theo quy tắc mới** (chỉ các chỗ này):
- B: `EverySource_IsCountedWithItsStepUserAndTime`, `IdeaSource_BlockedIsUser_CheckFailedIsSystem`, `Filters_ApplyToEveryNumber`. Thay request bị chặn bằng nguồn lỗi khác, giữ nguyên ý kiểm.
- B: `GuardrailBlocked_OnlyBlockOnAiStories` đổi tên và kỳ vọng từ 1 thành 2 (tính thêm truyện `Manual`); `pipeline[0]` vẫn là 3. Đây là đổi quy tắc cũ có chủ ý, xem 4.1.
- F: `aiErrorsStatsTab` (bốn thẻ), `creatorsStatsTab` (bốn thẻ, "Theo cấp", nguồn lượt AI, nút "Lượt AI đã dùng"), `revenueStatsTab` ("Theo loại gói"), `aiCostStatsTab` (khối token), `adminStatistics` (lần gọi sau khi bấm "Xem toàn thời gian").
- F: `adminStatisticsService` ("luôn gửi compare=true" và URL doanh thu) đổi thành gửi đúng giá trị nơi gọi.
- Test khác hỏng thì dừng và báo, không sửa kỳ vọng.

**Chạy:** `dotnet build`, `dotnet test tests/StoryPlatform.UnitTests`; `vitest run tests`, `tsc --noEmit`, `eslint .`, `npm run build`. Sau đó xem cả 7 tab trên app ở 1280px và 375px, theme sáng và tối.

## 9. Ràng buộc

- Không trả hoặc hiện nội dung bị chặn, tên bé, tên phụ huynh.
- Không đổi luồng kiểm duyệt và bộ lọc an toàn; chỉ đổi cách thống kê.
- Merge Backend trước Frontend. Nhánh mới tạo từ `origin/main`.
- Không commit, push hay mở PR khi chưa được yêu cầu.
