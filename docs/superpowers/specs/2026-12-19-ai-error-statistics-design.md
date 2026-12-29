# Thống kê chi tiết lỗi AI người dùng hay gặp

Ngày: 2026-12-19. Trạng thái: đã duyệt và đã làm (2026-12-19, Claude code theo yêu cầu người dùng). Ảnh hưởng: Backend và Frontend (Admin).

Cập nhật 26/12/2026: không còn tính yêu cầu bị chặn ở bước nhập là lỗi, và bỏ khối "Theo bước", thẻ "Truyện bị ảnh hưởng". Xem `2026-12-26-admin-stats-misleading-and-redundant-design.md`.

Cập nhật 29/12/2026 (chỉ giao diện, không đổi cách đếm): nhãn "Lần lỗi" thành "Lỗi đã ghi nhận"; ghi chú giới hạn chuyển lên đầu tab và nói rõ đây không phải tổng số lỗi hay tỉ lệ lỗi; mã gốc nằm trong mục "Chi tiết kỹ thuật", mặc định đóng. Cùng ngày, người dùng yêu cầu **ẩn tab "Lỗi AI"** khỏi trang Thống kê; component Frontend và API `ai-errors` vẫn giữ để có thể bật lại.

## 1. Lý do

Admin muốn biết người dùng hay gặp lỗi AI nào. Tab "Chi phí AI" hiện chỉ có biểu đồ "Lỗi theo nguồn" với 3 dòng (Hệ thống, Người dùng, Chưa rõ) và:

- chỉ đếm job dàn ý và viết truyện; bỏ qua kiểm tra ý tưởng, hỗ trợ viết, mở rộng dàn ý, học liệu, tranh và giọng đọc;
- không cho biết lỗi gì, bao nhiêu người và bao nhiêu truyện bị ảnh hưởng.

Mã lỗi đã được lưu trong database, chỉ chưa được tổng hợp.

## 2. Mục tiêu, không làm, phản mục tiêu

**Mục tiêu**
- Admin mở tab "Lỗi AI" và thấy ngay lỗi nào nhiều nhất, ở bước nào, do ai, bao nhiêu người và truyện bị ảnh hưởng.
- Xem được dữ liệu đã có từ trước khi deploy.

**Không làm**
- Lỗi ngoài AI (đăng nhập, 404, 500). Đây là phương án B, có thể làm sau.
- Bảng mới, migration, cảnh báo tự động, xuất file.
- Lỗi giọng đọc từng mục trong gói kể chuyện (`StorytellingPackageItemState`): nằm trong JSON, không phải một lần chạy riêng.
- Sửa nguyên nhân của các lỗi đang có.

**Phản mục tiêu**
- Không trả hoặc hiển thị nội dung bị chặn, ý tưởng, tên bé, tên người dùng, id người dùng hay id truyện.
- Không đếm một sự cố hai lần.
- Không làm số liệu trông chính xác hơn thực tế: giao diện phải ghi rõ giới hạn ở mục 5.4.

## 3. Phương án

| Phương án | Ưu | Nhược |
|---|---|---|
| **A. Đọc các bảng có sẵn (đã chọn)** | Không migration, có dữ liệu cũ | Đếm thiếu lỗi đã bị ghi đè khi thử lại |
| B. Bảng ghi mọi lỗi trả về | Đầy đủ | Cần migration và quy định lưu trữ; chỉ có số từ ngày deploy |

Người dùng chọn A ngày 2026-12-19 ("Chỉ lỗi AI").

Vị trí: **tab riêng "Lỗi AI"** với endpoint riêng, không nhét vào "Chi phí AI". Câu hỏi của hai tab khác nhau, và tab chi phí đã nhiều khối.

## 4. Giao diện

Thêm tab `aiErrors`, nhãn "Lỗi AI", đứng ngay sau "Chi phí AI".

```
[Phạm vi ▾] [Bước ▾] [Nguồn lỗi ▾]

Lần lỗi      Người gặp lỗi   Truyện bị ảnh hưởng   Lỗi hệ thống
Biểu đồ theo thời gian: Lần lỗi | Người gặp lỗi    |  Theo nguồn

Lỗi hay gặp
Lỗi                       Bước           Nguồn       Lần  Người  Truyện  Gần nhất
Dịch vụ AI quá tải        Tranh, giọng   Hệ thống     12      4       6  19/12/2026
  GEMINI_IMAGE_HTTP_429 (10) · GEMINI_TTS_HTTP_429 (2)
Nội dung không phù hợp    Ý tưởng        Người dùng    5      3       5  18/12/2026
  BLOCKED_TERM (5)

Theo bước
```

(Số trong hình chỉ để minh hoạ.)

- Dùng `StatsTabResults` như các tab khác: `keys = ['totalErrors','affectedUsers','affectedStories','systemErrors']`, `metrics = ['totalErrors','affectedUsers']`.
- `side`: `RankedBars` "Lỗi theo nguồn" từ `bySource`, `sort={false}`.
- Bảng `AiErrorTable` dùng `st-table stack-table`, mỗi ô có `data-label` để xếp dọc trên điện thoại. Mã gốc nằm dưới tên lỗi bằng `<small className="sub">`, dạng `MÃ (số lần)`, nối bằng ` · `.
- Dưới bảng là `RankedBars` "Lỗi theo bước" từ `byStep`.
- Ghi chú dưới tiêu đề bảng: "Chỉ tính lỗi còn được lưu. Lỗi đã bị ghi đè khi thử lại có thể không có ở đây."
- Kỳ không có lỗi: cả 4 KPI bằng 0 nên `StatsTabResults` tự hiện `StatsEmpty`; không viết thêm trạng thái trống riêng cho bảng.
- `totalErrors`, `affectedUsers`, `affectedStories`, `systemErrors` thêm vào `INVERT_KEYS` (tăng là xấu) và `SUMMARY_LABEL`.
- Nhãn bước, nhóm lỗi, nguồn lấy từ `statLabels.ts`; khoá lạ thì dùng `label` do API trả.
- Trong "Chi phí AI", **bỏ khối "Lỗi theo nguồn"** vì số đó chỉ gồm dàn ý và nội dung, sẽ khác tab mới và gây nhầm. Field `failuresBySource` của API `ai-cost` giữ nguyên để không phá client cũ.

## 5. Quy tắc nghiệp vụ

### 5.1 Nguồn dữ liệu

Một "lần lỗi" là một bản ghi sau, có thời điểm lỗi nằm trong kỳ:

| Bảng | Điều kiện | Bước | Thời điểm lỗi | Người dùng |
|---|---|---|---|---|
| `StoryGenerationRequest` | `Status` là `InputBlocked` hoặc `InputCheckFailed` | `idea` | `GuardrailCheckedAt ?? UpdatedAt ?? CreatedAt` | `SubmittedByUserId` |
| `StoryGenerationJob` | `Status == Failed` | theo `Operation`, bảng dưới | xem dưới | `RequestedByUserId ?? Story.AuthorUserId` |
| `StoryAssistanceStep` | `Status` là `Failed` hoặc `Interrupted` | `assistance` | `CompletedAt ?? UpdatedAt ?? CreatedAt` | `StoryAssistanceTask.OwnerUserId` |
| `ParentOutlineExpansion` | `Status == "Failed"` | `assistance` | `UpdatedAt ?? CreatedAt` | `OwnerUserId` |

**Thời điểm lỗi của job:** job có `ParentStoryPackageId` dùng `UpdatedAt ?? CreatedAt`, vì các nhánh xử lý gói (`ParentStoryPackageProcessor.FailAsync`, `MediaGenerationService.ParentPackages`) không ghi `CompletedAt`. Job khác dùng `CompletedAt ?? UpdatedAt ?? CreatedAt`.

**Bước của job:**

| Khoá | Nhãn | `Operation` |
|---|---|---|
| `idea` | Ý tưởng | (bảng request) |
| `outline` | Dàn ý | `GenerateOutline`, `RegenerateOutline` |
| `content` | Viết truyện | `GenerateContent` |
| `learning` | Học liệu | `GenerateVocabulary`, `GenerateQuiz`, `GenerateListeningInteraction`, `GenerateDiscussion`, `BuildParentPackage` |
| `media` | Tranh và giọng đọc | `GenerateMediaPackage`, `BuildMediaContext`, `SegmentStory`, `GenerateIllustration`, `GenerateTts`, `ValidateIllustration`, `FinalizeMedia` |
| `assistance` | Hỗ trợ viết | (hai bảng hỗ trợ) |
| `safetyCheck` | Kiểm tra an toàn | `CheckParentPackage`, `GrayZoneCheck` |

`byStep` luôn trả đủ 7 dòng theo thứ tự trên.

### 5.2 Không đếm trùng

- **Không đọc** `MediaAssetGenerationTask`, `LearningArtifactGenerationBatch` và `ParentStoryPackage.LastErrorCode`. Khi các phần này lỗi hẳn, mã lỗi được chép lên `StoryGenerationJob` (`AggregateImageBranchAsync`, `LearningBatchProcessor` ném mã ra job gốc, `FailAsync`).
- **Bỏ job cha** nếu có ít nhất một job con (`ParentJobId == job.Id`) đang `Failed`; chỉ tính job con. Xét job con bất kể thời điểm và **trước** khi áp các bộ lọc, để lọc không làm job cha hiện lại.
- Nhiều tranh hỏng trong cùng một nhánh là một lần lỗi.
- **Job đang chờ tự thử lại** (`Pending` nhưng có `ErrorCode`) không tính.

### 5.3 Không tính là lỗi

Bỏ qua các mã người dùng chủ động huỷ hoặc phiên bản đã bị thay thế:
`AI_OPERATION_CANCELLED`, `INPUT_CHECK_CANCELLED`, `MANUAL_VERSION_SUPERSEDED`, `STORY_ARCHIVED`, và mọi mã bắt đầu bằng `STALE_`.

Bước hỗ trợ `Cancelled` và mở rộng dàn ý bị huỷ (trạng thái `Open`) đã bị loại bởi điều kiện trạng thái.

Job con chỉ có mã thuộc danh sách này không làm job cha bị bỏ; nếu không, sự cố thật ở job cha sẽ mất.

### 5.4 Giới hạn phải ghi rõ

- Ý tưởng kiểm tra lại trên cùng request, mở rộng dàn ý viết lại, và job được xếp lại sẽ **xoá mã lỗi cũ**, nên lỗi đã thử lại thành công có thể không còn.
- Yêu cầu bị từ chối trước khi tạo bản ghi (ví dụ đang tạo đủ 2 truyện, hết lượt) không có ở đây.
- Truyện bị xoá hẳn thì bản ghi có thể mất theo.

### 5.5 Nhóm lỗi

Hàm thuần `AiErrorCategory.Of(string? code)`, so khớp có phân biệt hoa thường. Xét **từ trên xuống, dừng ở dòng khớp đầu tiên**:

| Khoá | Nhãn | Mã |
|---|---|---|
| `blockedContent` | Nội dung không phù hợp | `GenerationFailureClassifier.NeedsAttribution(code)`; bắt đầu bằng `BLOCKED_`; kết thúc bằng `_BLOCKED`; `AI_OUTPUT_REJECTED`, `MEDIA_PROVIDER_PRIVACY_REVIEW_REQUIRED` |
| `providerBusy` | Dịch vụ AI quá tải | kết thúc bằng `_429` hoặc `_RATE_LIMITED`; `MEDIA_CIRCUIT_OPEN`, `MEDIA_PROVIDER_COOLDOWN`, `AI_RETRY_COOLDOWN` |
| `timeout` | AI phản hồi quá lâu | chứa `TIMEOUT`; kết thúc bằng `_HTTP_408`, `_HTTP_499` hoặc `_HTTP_504` |
| `interrupted` | Bị ngắt giữa chừng | `AI_OPERATION_INTERRUPTED`, `INPUT_CHECK_LEASE_EXPIRED`, `CONTENT_ARTIFACT_HANDOFF_FAILED` |
| `contextChanged` | Truyện hoặc hồ sơ bé đã thay đổi | kết thúc bằng `_CHANGED` hoặc `_STALE`; `ASSISTANCE_CONTEXT_UNAVAILABLE`, `ASSISTANCE_ACCESS_REVOKED`, `PARENT_STORY_FINALIZED` |
| `qualityNotMet` | Kết quả AI chưa đạt yêu cầu | chứa `QUALITY`, kết thúc bằng `_NOT_MET`, `_VALIDATION_FAILED` hoặc `_RETRY_EXHAUSTED`; bắt đầu bằng `ILLUSTRATION_` |
| `invalidOutput` | AI trả kết quả sai định dạng | `AI_OUTPUT_TRUNCATED`; kết thúc bằng `_INVALID`, `_EMPTY_DATA`, `_NO_CANDIDATES` hoặc `_NO_INLINE_DATA` |
| `providerUnavailable` | Dịch vụ AI gặp sự cố | chứa `_HTTP_`; kết thúc bằng `_UNAVAILABLE`, `_PROVIDER_FAILED`, `_PROVIDER_ERROR`, `_REQUEST_FAILED`, `_NOT_CONFIGURED`, `_ACCESS_DENIED` hoặc `_SERVICE_FAILED` |
| `other` | Lỗi khác | mã còn lại |

- Mã `null` hoặc rỗng: nhóm `other`, hiện mã `UNKNOWN`.
- Mã không chỉ gồm `A-Z`, `0-9`, `_`, hoặc dài hơn 100 ký tự: hiện `UNKNOWN`, **không trả chuỗi gốc**, vì có thể là thông báo chứa nội dung.
- Request có `Status == InputBlocked` luôn thuộc `blockedContent`, dù mã là gì.

### 5.6 Nguồn lỗi

1. Request: `InputBlocked` → `user`; `InputCheckFailed` → `system`.
2. Job có `FailureSource` → dùng giá trị đó.
3. Job `outline`/`content` không có `FailureSource` (job cũ) → `unknown`, giống tab chi phí.
4. Còn lại theo nhóm: `blockedContent` → `unknown`; `contextChanged` → `user`; nhóm khác → `system`.

### 5.7 Tổng hợp

- Một dòng của `rows` là một bộ (bước, nhóm lỗi, nguồn). Sắp xếp: `count` giảm dần, rồi `users` giảm dần, rồi thứ tự bước, nhóm, nguồn trong spec. Trả tối đa 50 dòng.
- `codes`: tối đa 5 mã nhiều nhất của dòng, bằng nhau thì theo chữ cái.
- `users` và `stories` đếm khác nhau. Không xác định được người dùng thì không tính vào số người, vẫn tính số lần.
- Tổng số người ở KPI là số khác nhau trên toàn kỳ, **không** phải tổng các dòng.
- Bộ lọc áp cho mọi số liệu. Lọc `scopes` thì bỏ bản ghi không tìm thấy truyện, giống `ai-cost`.
- Kỳ, múi giờ, nhóm theo ngày/tuần/tháng, so sánh kỳ trước dùng `StatBuckets` và `StatSeries` sẵn có.

## 6. API

`GET /api/v1/AdminStatistics/ai-errors`, quyền `Permissions.Admin.BusinessReportView` như `ai-cost`.

Query: `from`, `to` (bắt buộc), `groupBy`, `compare`, `scopes` (`Parent`, `Creator`), `steps` (`Idea`, `Outline`, `Content`, `Learning`, `Media`, `Assistance`, `SafetyCheck`), `sources` (`System`, `User`, `Unknown`). Ba tham số sau lặp lại được, bỏ trống là tất cả. Thiếu ngày hoặc giá trị sai trả 400.

```csharp
public enum AiErrorStep { Idea, Outline, Content, Learning, Media, Assistance, SafetyCheck }

public class AiErrorStatsQuery : AdminStatisticsQueryDto
{
    public List<StoryScope> Scopes { get; set; } = [];
    public List<AiErrorStep> Steps { get; set; } = [];
    public List<GenerationFailureSource> Sources { get; set; } = [];
}

public class AiErrorStatsTabDto : AdminStatisticsBaseDto   // summary: totalErrors, affectedUsers, affectedStories, systemErrors
{                                                          // series: totalErrors, affectedUsers
    public List<StatBreakdownRowDto> BySource { get; set; } = [];  // luôn đủ system, user, unknown
    public List<StatBreakdownRowDto> ByStep { get; set; } = [];    // luôn đủ 7 bước
    public List<AiErrorRowDto> Rows { get; set; } = [];
}

public class AiErrorRowDto
{
    public string Step { get; set; } = "";          // khoá camelCase ở 5.1
    public string StepLabel { get; set; } = "";
    public string Category { get; set; } = "";      // khoá ở 5.5
    public string CategoryLabel { get; set; } = "";
    public string Source { get; set; } = "";        // system | user | unknown
    public int Count { get; set; }
    public int Users { get; set; }
    public int Stories { get; set; }
    public DateTime LastAt { get; set; }
    public List<AiErrorCodeDto> Codes { get; set; } = [];
}

public class AiErrorCodeDto { public string Code { get; set; } = ""; public int Count { get; set; } }
```

## 7. File cần sửa

**Backend**
- Tạo `Features/AdminStatistics/DTOs/AiErrorStatsTabDtos.cs`
- Tạo `Features/AdminStatistics/Services/AiErrorCategory.cs` (hàm thuần: nhóm, nhãn, mã an toàn để hiển thị, mã bị bỏ qua)
- Tạo `Features/AdminStatistics/Services/AdminStatisticsService.AiErrors.cs`
- Sửa `Features/AdminStatistics/Interfaces/IAdminStatisticsService.cs` và `StoryPlatform.Api/Controllers/AdminStatisticsController.cs`
- Tài liệu (Claude viết): `docs/HUONG_DAN_SU_DUNG_API_LUONG_2.md`, cạnh mục `ai-cost`

**Frontend** (`src/`)
- Tạo `app/features/staff/admin-statistics/AiErrorsStatsTab.tsx` (tab và bộ lọc) và `AiErrorTable.tsx`
- Sửa `AdminStatistics.tsx`, `AiCostStatsTab.tsx` (bỏ khối lỗi), `statLabels.ts`
- Sửa `app/types/adminStatistics.ts`, `app/services/adminStatisticsService.ts`
- CSS chỉ thêm vào `app/styles/features/staff/admin-statistics/AdminStatistics.css` nếu thật cần, dùng biến trong `tokens.css`

Không đổi entity, migration, seed hay luồng ghi lỗi.

## 8. Trường hợp biên

- Nhánh tranh và nhánh giọng đọc cùng lỗi: hai lần lỗi, một truyện, một người; job cha không tính.
- Job cha lỗi mà không có con lỗi: tính job cha.
- Không có lỗi nào trong kỳ: KPI bằng 0, tab hiện trạng thái trống chung `StatsEmpty`.
- Mã lỗi mới chưa có trong bảng: vào "Lỗi khác", mã vẫn hiện để Admin nhận ra.
- Frontend lên trước backend: API trả 404, tab hiện "Không tải được số liệu", các tab khác vẫn chạy. Nên deploy backend trước.

## 9. Test

**Backend** (viết trước, chạy cho thấy fail)
- `AiErrorCategoryTests`: mỗi nhóm ít nhất hai mã. Kiểm thứ tự ưu tiên: `GEMINI_IMAGE_HTTP_429` → `providerBusy`, `GEMINI_TTS_HTTP_499` → `timeout`, `GEMINI_IMAGE_HTTP_500` → `providerUnavailable`, `CONTENT_SAFETY_SCORE_NOT_MET` → `blockedContent`, `CONTENT_QUALITY_NOT_MET` → `qualityNotMet`, mã lạ và `null` → `other`. Chuỗi có nội dung tự do → `UNKNOWN`.
- `AiErrorStatsTabTests`:
  - mỗi bảng ở 5.1 được đếm đúng bước, người dùng và thời điểm; job gói không có `CompletedAt` vẫn được đếm;
  - job cha bị bỏ khi con lỗi, kể cả khi con nằm ngoài bộ lọc; vẫn được tính khi con chỉ có mã bị bỏ qua;
  - bỏ qua các mã ở 5.3 và job `Pending` có `ErrorCode`;
  - nguồn lỗi theo từng quy tắc 5.6;
  - người và truyện đếm khác nhau, KPI không cộng dồn các dòng;
  - lọc `scopes`, `steps`, `sources`; so sánh kỳ trước; biên đầu và cuối kỳ;
  - sắp xếp, tối đa 50 dòng và 5 mã; thiếu ngày trả 400.
- `AdminStatisticsApiTests`: Admin 200, vai trò khác 403, `steps` sai 400.

**Frontend**
- `tests/unit/staff/aiErrorsStatsTab.test.tsx`: 4 KPI, nhãn tiếng Việt, mã gốc kèm số lần, ghi chú giới hạn, kỳ không có lỗi hiện `StatsEmpty`, khoá lạ dùng `label` từ API.
- `tests/unit/staff/aiCostStatsTab.test.tsx`: test cũ về "Lỗi theo nguồn" được đổi thành "không còn hiện khối này". Đây là thay đổi kỳ vọng **có chủ đích** theo mục 4; các kỳ vọng khác giữ nguyên.
- `tests/unit/staff/adminStatistics.test.tsx`: danh sách tên tab thêm "Lỗi AI" sau "Chi phí AI".

**Lệnh kiểm**
- Backend: `dotnet build`, `dotnet test` các project liên quan.
- Frontend (`src/`): `npx tsc --noEmit`, `npm run lint`, `npx vitest run`, `npm run build`.
- Kiểm bằng mắt tab mới ở local, cả giao diện sáng, tối và điện thoại.

## 10. Ràng buộc

- Tạo branch mới từ `main` mới nhất của từng repo; các branch đang checkout đã merge.
- Không đọc, in hoặc chép `appsettings.*.json`, `.env` hay connection string.
- Không commit, push hay mở PR khi người dùng chưa yêu cầu.
- Chỉ đọc dữ liệu; không thay đổi guardrail hoặc luồng duyệt nội dung cho trẻ.

## 11. Ghi chú khi làm

- Cập nhật thêm hai bản chụp mà repo bắt buộc khớp: `tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json` (endpoint mới, chỉ Administrator) và `src/docs/core-api-coverage.json` của Frontend. Bản sau tạo bằng `node scripts/audit-core-api.mjs --write`, nên có thêm `LearningProfile/target-skills` còn thiếu từ Backend PR #335.
- Cột "Gần nhất" hiện theo giờ của trình duyệt, còn biểu đồ nhóm theo ngày UTC như mọi tab thống kê khác. Lỗi xảy ra từ 0 đến 7 giờ sáng (giờ Việt Nam) vì thế lệch một ngày giữa hai chỗ.
- Dữ liệu seed không có mã lý do cho ý tưởng bị chặn nên local hiện `UNKNOWN`; code thật luôn ghi mã cố định.
