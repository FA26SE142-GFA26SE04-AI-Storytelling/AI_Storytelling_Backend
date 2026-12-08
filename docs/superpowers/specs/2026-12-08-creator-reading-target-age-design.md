# Thống kê lượt đọc của Creator hiện tuổi cụ thể của truyện — Thiết kế (ngắn)

Ngày: 2026-12-08
Phạm vi: `AI_Storytelling_Backend` + `AI_Storytelling_Frontend`. Một spec chung, hai task nhỏ nên không viết plan riêng.

## Lý do

`Story` có hai trường tuổi:
- `AgeBand` (`"6-8"`, `"9-10"`): luôn có.
- `TargetAge` (6–10, null với truyện tạo trước 03/12/2026).

Trình soạn truyện, thư viện và màn kiểm duyệt hiện "7 tuổi" khi có `TargetAge`. Riêng tab **Lượt đọc** trong thống kê của Creator luôn hiện nhóm tuổi ("6–8 tuổi"), vì hai lý do:
- `CreatorStoryReadingDto` chỉ có `AgeBand` (`CreatorStatisticsDtos.cs:24`, gán ở `CreatorStatisticsService.cs:193`).
- Bảng gọi `ageBandLabel(story.ageBand)` (`CreatorReadingTable.tsx:75`).

Creator vì vậy thấy cùng một truyện hiện hai tuổi khác nhau.

## Mục tiêu / Không làm / Phản mục tiêu

- **Mục tiêu:** cột "Độ tuổi" của tab Lượt đọc hiện `"{TargetAge} tuổi"` khi truyện có `TargetAge`, còn không thì hiện nhóm tuổi như hiện nay.
- **Không làm:**
  - Không đổi biểu đồ của Admin. Tab AI & an toàn gom theo nhóm tuổi của truyện; tab Học tập gom theo nhóm tuổi của trẻ. Cả hai là số liệu tổng hợp theo nhóm, đúng ý đồ.
  - Không đổi `AgeBand`, không backfill `TargetAge` cho truyện cũ.
  - Không đổi bộ lọc sang lọc theo tuổi cụ thể.
- **Phản mục tiêu:**
  - Truyện cũ (không có `TargetAge`) bị hiện trống hoặc "null tuổi".
  - Bộ lọc độ tuổi không còn lọc được truyện cũ.
  - Đổi tên hay bỏ trường `ageBand` trong response, làm client đang dùng bị vỡ.

## Phương án

Đã cân nhắc hai hướng:
1. **(Chọn)** Backend thêm `TargetAge` (`int?`) vào `CreatorStoryReadingDto`. Frontend chọn nhãn theo quy tắc chung "có tuổi cụ thể thì hiện tuổi, không thì hiện nhóm".
2. Backend trả sẵn một chuỗi nhãn tuổi. Bị loại vì Backend không trả chữ hiển thị cho các màn khác, Frontend tự dựng nhãn.

Người dùng đồng ý sửa phần thống kê Creator, còn Admin giữ nguyên (2026-12-08).

## Quy tắc

- `CreatorStoryReadingDto.TargetAge = story.TargetAge`, JSON `targetAge`, `null` khi truyện không có. Giữ nguyên `AgeBand`.
- Nhãn cột "Độ tuổi": `targetAge` có giá trị thì `"{targetAge} tuổi"` (ví dụ `"7 tuổi"`), không thì `ageBandLabel(ageBand)` (`"6–8 tuổi"`).
- Bộ lọc độ tuổi vẫn lọc theo `ageBand`. Các lựa chọn trong dropdown đổi nhãn thành `"Nhóm 6–8 tuổi"` / `"Nhóm 9–10 tuổi"`, để người dùng không nhầm với tuổi cụ thể trong bảng. Nhãn lựa chọn "tất cả" giữ nguyên. (Đây là quyết định của Claude, chỉ đổi chữ hiển thị.)
- Truyện 7 tuổi (nhóm 6–8) vẫn hiện khi lọc "Nhóm 6–8 tuổi".

## Task 1 — Backend (Codex)

**Files:**
- `src/Core/StoryPlatform.Application/Features/CreatorStatistics/DTOs/CreatorStatisticsDtos.cs`: thêm `public int? TargetAge { get; set; }` kèm comment "Tuổi cụ thể (6–10); null với truyện tạo trước khi có trường này".
- `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs` (~dòng 193): gán `TargetAge = story.TargetAge`.
- `tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`

**Test (viết trước):**
- Thêm assert vào `Reading_RowsIncludeAgeBandGenreAndPublishedFlag`: với `story.TargetAge = 9`, JSON có `targetAge == 9` và `ageBand == "9-10"`. Chỉ thêm assert, không sửa assert cũ.
- Test mới `Reading_TargetAgeIsNullForStoriesWithoutIt`: truyện có `TargetAge = null` thì JSON có `targetAge` là `null` (`JsonValueKind.Null`), còn `ageBand` giữ nguyên.

**Lệnh:** `dotnet build StoryPlatform.slnx`; `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorStatisticsServiceTests"`; `dotnet test tests/StoryPlatform.UnitTests`.

## Task 2 — Frontend (Codex, chạy song song được với Task 1)

**Files:**
- `src/app/types/backendContracts.ts` dòng 3351: thêm `'targetAge'?: number | null` vào `CreatorStoryReadingDto`. Để optional để Frontend vẫn chạy với Backend cũ.
- `src/app/features/staff/creator-reading/readingFilters.ts`:
  - Thêm `export function storyReadingAgeLabel(story: Pick<CreatorStoryReadingDto, 'ageBand' | 'targetAge'>): string`, trả `"{targetAge} tuổi"` hoặc `ageBandLabel(ageBand)`.
  - Thêm `export function ageBandOptionLabel(ageBand: string): string`, trả `"Nhóm " + ageBandLabel(ageBand)`.
- `src/app/features/staff/creator-reading/CreatorReadingTable.tsx:75`: dùng `storyReadingAgeLabel(story)`.
- `src/app/features/staff/creator-reading/CreatorReadingFilters.tsx:38`: nhãn lựa chọn dùng `ageBandOptionLabel(age)`.
- `src/tests/unit/staff/creatorReadingFilters.test.ts`, cùng test của bảng nếu có (`creatorStatistics.test.tsx`).

**Test (viết trước):**
- `storyReadingAgeLabel({ ageBand: '6-8', targetAge: 7 })` → `"7 tuổi"`.
- `storyReadingAgeLabel({ ageBand: '6-8', targetAge: null })` và trường hợp không có `targetAge` → `"6–8 tuổi"`.
- `ageBandOptionLabel('9-10')` → `"Nhóm 9–10 tuổi"`.
- `filterStories` với `ageBand: '6-8'` vẫn trả truyện `{ ageBand: '6-8', targetAge: 7 }`.
- Bảng hiện `"7 tuổi"` cho truyện có `targetAge: 7`.

**Lệnh** (trong `AI_Storytelling_Frontend/src`): `npx vitest run tests/unit/staff/creatorReadingFilters.test.ts tests/unit/staff/creatorStatistics.test.tsx`; `npx eslint <file đã sửa>`; Claude tự chạy `npm test`, `npm run lint`, `npm run build` sau review.

## Tài liệu (Claude)

Trong `docs/API_FRONTEND_ACTOR_FLOWS.md`, mục `GET /CreatorStatistics/reading`: thêm `targetAge` vào danh sách trường của `stories[]`, nếu mục này có liệt kê trường.

## Ràng buộc

- Không đổi route, quyền hay các trường khác.
- Không sửa kỳ vọng test cũ để cho pass.
- Không commit/push. Không đọc `appsettings.*.json` / `.env`.
- Frontend: chữ tiếng Việt, import `@/app/...`.
