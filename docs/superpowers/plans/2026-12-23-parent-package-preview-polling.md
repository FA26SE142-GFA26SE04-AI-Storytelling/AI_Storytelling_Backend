# Giảm tải màn chờ tạo gói truyện của phụ huynh — Kế hoạch triển khai

> **Thực thi:** theo `D:\University\Term9\SEP490\CLAUDE.md`, Codex code từng Task, Claude review và tự chạy test sau mỗi Task. Làm tuần tự; đánh dấu các bước `- [ ]`.

**Goal:** Màn gói gia đình chỉ còn một vòng làm mới, chỉ tải bản xem trước khi nội dung gói đổi, và tự hồi phục khi mất mạng.

**Architecture:** Backend gộp truy vấn của danh sách gói và trả thêm `mediaRevision`, một dấu đổi theo tranh và giọng đọc. Frontend có hai hook: `usePackageList` giữ vòng danh sách, `usePackagePreview` tải bản xem trước theo khóa nội dung của gói.

**Tech Stack:** .NET 10, EF Core (Npgsql), xUnit, Moq; Next.js 16, React, Vitest.

**Spec:** `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-23-parent-package-preview-polling-design.md`. Đọc spec trước khi code.

Task 1–2 ở repo `AI_Storytelling_Backend`, Task 3–4 ở repo `AI_Storytelling_Frontend`. Đường dẫn trong mỗi Task tính từ gốc repo đó.

## Global Constraints

- Không đổi route, schema, index, worker, mã lỗi, hay quy tắc kiểm tra, chốt và giao gói. DTO chỉ thêm `mediaRevision`.
- Không migration, không thêm package, không thêm hàm vào `IGenericRepository`.
- `mediaRevision` không chứa đường dẫn hay dữ liệu của bé.
- Điều kiện `Contains` trong truy vấn EF dùng `List<int>`, không dùng `int[]`.
- Nhịp danh sách 3 giây sau khi lượt trước xong; lỗi thì 3, 6, 12, 24, tối đa 30 giây. Hai lần tải bản xem trước của một gói cách nhau ít nhất 5 giây.
- Chữ hiển thị mới, đúng nguyên văn: `Chưa cập nhật được tiến độ. Đang thử lại…`
- Frontend import bằng `@/app/...`, không dùng `../`; chỉ gọi API qua `services/`.
- Không đổi giá trị mong đợi của test cũ. Test cũ hỏng thì dừng và báo.
- Không commit, push, tạo branch hay worktree. Người dùng tạo branch riêng ở từng repo trước Task 1 và Task 3.
- Không đọc hay in nội dung `appsettings.*.json`, `.env`, connection string.
- Nếu `bin` bị Visual Studio khóa, thêm `--artifacts-path <thư mục tạm ngoài repo>` vào lệnh build và test.

## Review Focus

Các trường hợp spec chưa nêu test riêng, đã gán vào Task tương ứng:

1. Ẩn rồi hiện tab trong lúc request danh sách đang chạy: không gửi request thứ hai (Task 3).
2. Mở màn khi tab đang ẩn: vẫn tải lần đầu, nhưng không lặp cho đến khi tab hiện (Task 3).
3. Tab ẩn trong lúc bản xem trước đang chờ thử lại: không gửi request cho đến khi tab hiện (Task 4).
4. Asset có `Status` là `Ready` nhưng chưa có `Url`, sau đó có `Url`: `mediaRevision` đổi, để tranh hiện ra (Task 1).
5. Truyện chưa có gói nào: danh sách rỗng, không chạy truy vấn job, học liệu, asset (Task 2).

## File Structure

| Repo | Hành động | Đường dẫn | Task |
|---|---|---|---|
| Backend | Modify | `src/Core/StoryPlatform.Application/Features/ParentAuthoring/ParentStoryPackageDtos.cs` | 1 |
| Backend | Modify | `src/Core/StoryPlatform.Application/Features/ParentAuthoring/ParentStoryPackageService.cs` | 1, 2 |
| Backend | Modify | `src/Core/StoryPlatform.Application/Features/ParentAuthoring/ParentStoryPackageService.Delivery.cs` | 1 |
| Backend | Modify | `tests/StoryPlatform.UnitTests/ParentStoryPackageTests.Media.cs` | 1, 2 |
| Backend | Modify (Claude) | `docs/PARENT_MULTI_CHILD_PACKAGES_API_GUIDE.md` | 5 |
| Frontend | Create | `src/app/features/authoring/useFamilyPackages.ts` | 3, 4 |
| Frontend | Create | `src/tests/unit/features/authoring/useFamilyPackages.test.tsx` | 3, 4 |
| Frontend | Modify | `src/app/features/authoring/FamilyPackages.tsx` | 3, 4 |
| Frontend | Modify | `src/app/services/parentPackageService.ts` | 4 |
| Frontend | Modify (tạo bằng script) | `src/docs/core-api-coverage.json` | 5 |

---

### Task 1: `mediaRevision` cho gói

**Việc này làm gì (nói dễ hiểu):** Mỗi gói có thêm một "dấu" ngắn. Khi một tranh hoặc giọng đọc xong, lỗi hay được làm lại, dấu này đổi. Nhờ đó màn hình của phụ huynh biết lúc nào cần tải lại bản xem trước, thay vì cứ 5 giây lại tải.

**Cần thêm / còn thiếu:**
- Đã có: `ParentPackageDto`, `GetAsync`, và điều kiện "tranh dùng được" nằm trong `DetailedPreviewAsync`.
- Cần thêm: trường `MediaRevision`, hàm tính dấu, một định nghĩa "dùng được" dùng chung.
- Còn thiếu / ngoài phạm vi: danh sách gói vẫn truy vấn theo từng gói; Task 2 xử lý.

**Files:**
- Modify: `ParentStoryPackageDtos.cs`, `ParentStoryPackageService.cs` (`GetAsync`), `ParentStoryPackageService.Delivery.cs` (`DetailedPreviewAsync`)
- Test: `tests/StoryPlatform.UnitTests/ParentStoryPackageTests.Media.cs`

**Interfaces:**
- Produces: `ParentPackageDto.MediaRevision` (`string`, `init`, mặc định `""`)
- Produces, trong `ParentStoryPackageService`:
  - `internal static bool IsUsableMedia(MediaStatus status, ValidationStatus validation, string? url)`
  - `private sealed record PackageMediaState(int PackageId, int Id, MediaStatus Status, bool Usable)`
  - `private static string MediaRevisionOf(IEnumerable<PackageMediaState> assets)`

- [ ] **Step 1: Viết test**, dùng `Fixture` và `QueueMedia` có sẵn. Asset thêm bằng `f.Store.Items<MediaAsset>().Add(...)` với `ParentStoryPackageId = p.Id`, `StoryVersionId = p.StoryVersionId`. `Revision()` là `(await f.Packages.GetAsync(1, f.StoryId, p.Id, default)).MediaRevision`.

| Test | Khẳng định |
|---|---|
| `Media_revision_is_empty_without_assets` | `""` |
| `Media_revision_changes_when_media_is_added_or_changes_state` | Dấu khác nhau sau từng bước: thêm asset `Queued`; đổi `Processing`; đổi `Ready` + `Passed` + `Url = null`; gán `Url`; đổi `Failed`. Dấu dài 16 ký tự |
| `Media_revision_ignores_attempts_timestamps_and_read_order` | Bằng nhau sau khi đổi `AttemptCount`, `UpdatedAt` và đảo thứ tự hai asset trong store |
| `Media_revision_ignores_deleted_replaced_and_other_package_media` | Bằng nhau sau khi thêm asset `IsDeleted = true`, asset `IsCurrent = false`, và asset của gói khác |
| `Preview_and_package_return_the_same_media_revision` | `PreviewAsync(...).Package.MediaRevision` bằng `Revision()` và khác `""` khi có asset |

- [ ] **Step 2: Chạy, phải fail** vì chưa có `MediaRevision`

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ParentStoryPackageTests"`

- [ ] **Step 3: Code**
  - `IsUsableMedia`: `Ready`, `Passed` và `Url` không trống. `DetailedPreviewAsync` thay điều kiện viết tại chỗ bằng hàm này.
  - `MediaRevisionOf`: sắp theo `Id`, nối `"{Id}:{(int)Status}:{(Usable ? 1 : 0)};"`, lấy SHA-256 của chuỗi UTF-8, trả 16 ký tự hex đầu viết thường. Không có asset thì trả `""`.
  - `GetAsync` đọc asset (`ParentStoryPackageId == p.Id && IsCurrent && !IsDeleted`) bằng `Query()` và `Select` chỉ các cột `ParentStoryPackageId`, `Id`, `Status`, `ValidationStatus`, `Url`. Gọi `IsUsableMedia` sau khi đã `ToList()`, vì EF không dịch được hàm này.

- [ ] **Step 4: Chạy lại lệnh ở Step 2.** Toàn bộ `ParentStoryPackageTests` phải pass.

---

### Task 2: Danh sách gói không truy vấn theo từng gói

**Việc này làm gì (nói dễ hiểu):** Màn hình hỏi danh sách gói 3 giây một lần. Hiện nay truyện có càng nhiều bé hoặc càng nhiều bản gói cũ thì mỗi lần hỏi càng nặng. Task này lấy dữ liệu của mọi gói trong cùng một đợt truy vấn, kết quả trả về không đổi.

**Cần thêm / còn thiếu:**
- Đã có: `ListAsync` gọi `GetAsync` từng gói; quy tắc tính `componentStatus`.
- Cần thêm: một hàm dựng DTO cho nhiều gói, dùng chung cho danh sách và một gói.
- Còn thiếu / ngoài phạm vi: truy vấn bên trong bản xem trước vẫn giữ nguyên; danh sách vẫn trả cả bản gói cũ.

**Files:**
- Modify: `ParentStoryPackageService.cs` (`ListAsync`, `GetAsync`)
- Test: `tests/StoryPlatform.UnitTests/ParentStoryPackageTests.Media.cs`

**Interfaces:**
- Consumes: `PackageMediaState`, `MediaRevisionOf`, `IsUsableMedia` từ Task 1
- Produces: `private async Task<ParentPackageDto[]> DescribeAsync(IReadOnlyList<ParentStoryPackage> packages, CancellationToken ct)`, trả theo đúng thứ tự đầu vào

- [ ] **Step 1: Viết test.** Đếm lần đọc bằng tổng `Mock.Get(f.Store.Uow.Object.Repository<T>()).Invocations.Count` của `Story`, `UserAccount`, `ParentStoryPackage`, `StoryGenerationJob`, `StoryVocabulary`, `QuizItem`, `ListeningInteraction`, `MediaAsset`, lấy hiệu trước và sau khi gọi. Thêm gói trực tiếp vào store.

| Test | Khẳng định |
|---|---|
| `Listing_packages_reads_the_same_number_of_times_for_one_and_five` | Hiệu với 1 gói bằng hiệu với 5 gói, và bằng 8 |
| `Listed_packages_match_single_reads` | Ba gói có job, học liệu, asset khác nhau. JSON của từng phần tử `ListAsync` bằng JSON của `GetAsync` cùng ID; ID giảm dần; số đếm và `componentStatus` đúng với dữ liệu riêng của từng gói |
| `Listing_without_packages_skips_progress_reads` | Mảng rỗng; không có lần gọi nào vào repository của job, từ vựng, câu đố, tương tác, asset |
| `Listing_loads_approved_conversation_once_per_story_version` | Hai gói cùng phiên bản có `Conversation` và `Narration`, một gói không chọn: `LoadApprovedForVersionAsync` gọi đúng 1 lần; gói không chọn có `NotRequested`. Không gói nào chọn: 0 lần |
| `Listing_rejects_other_parents_and_foreign_packages` | Phụ huynh khác đang hoạt động (`Id = 2`, `Role = User`) gọi: `NotFoundException`. Tài khoản quản trị (`Id = 9`) gọi: `ForbiddenException`. Danh sách có gói với `CreatedByUserId` khác người gọi: `NotFoundException` |

- [ ] **Step 2: Chạy, phải fail** ở test số lần đọc, test danh sách và test hội thoại

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ParentStoryPackageTests"`

- [ ] **Step 3: Code**
  - `DescribeAsync`: gói rỗng thì trả `[]` ngay. Còn lại chạy một truy vấn cho mỗi loại, lọc theo `List<int>` các ID gói:
    - job: `Select` mã gói, `Operation`, `Status`;
    - từ vựng, câu đố, tương tác: `GroupBy` mã gói rồi đếm;
    - asset: như Task 1.
  - Hội thoại: gọi `ApprovedStorytellingRevisionAsync` cho một gói đại diện của mỗi `StoryVersionId`, chỉ trong các gói có `Conversation`.
  - Giữ nguyên các biểu thức tính `ComponentStatus` đang có trong `GetAsync`.
  - `ListAsync`: `Owner`, đọc các gói một lần, sắp `Id` giảm dần, ném `NotFoundException("ParentStoryPackage", id)` nếu có gói với `CreatedByUserId != actor`, rồi gọi `DescribeAsync`.
  - `GetAsync`: `Package(...)` rồi `DescribeAsync([p], ct)`.

- [ ] **Step 4: Chạy lại lệnh ở Step 2**, rồi `dotnet build StoryPlatform.sln`. Tất cả pass, 0 lỗi.

---

### Task 3: Vòng danh sách biết dừng khi ẩn tab và tự hồi phục

**Việc này làm gì (nói dễ hiểu):** Khi phụ huynh chuyển sang tab khác, màn hình thôi hỏi server; quay lại thì cập nhật ngay. Nếu mạng chập chờn, màn hình tự thử lại, thay vì đứng yên và khóa nút như lỗi hiện nay.

**Cần thêm / còn thiếu:**
- Đã có: hàm `load` và vòng `setTimeout` 3 giây trong `FamilyPackages.tsx`; `runningBannerText`.
- Cần thêm: hook `usePackageList` với giãn nhịp khi lỗi, dừng khi ẩn tab, và dòng báo đang thử lại.
- Còn thiếu / ngoài phạm vi: bản xem trước vẫn tự lặp đến khi xong Task 4. Lần gọi danh sách ở `ParentAuthoringWorkspace` giữ nguyên.

**Files:**
- Create: `src/app/features/authoring/useFamilyPackages.ts`
- Create: `src/tests/unit/features/authoring/useFamilyPackages.test.tsx`
- Modify: `src/app/features/authoring/FamilyPackages.tsx`

**Interfaces:**
- Produces: `latestByChild(list: ParentPackage[]): ParentPackage[]`, chuyển từ `FamilyPackages.tsx` sang file hook và import ngược lại
- Produces: `usePackageList(storyId: number): { list: ParentPackage[] | null; retrying: boolean; reload: () => Promise<void> }`

- [ ] **Step 1: Viết test.** Dựng hook bằng `createRoot` với `TestNode`, `testDocument` và đồng hồ giả như `tests/unit/features/kid/childReaderConnection.test.tsx`. Mock `parentPackageService` và `showToast`. Đổi tab bằng cách gán `testDocument.visibilityState` rồi `dispatchEvent(new Event('visibilitychange'))`.

| Test | Khẳng định |
|---|---|
| gói đang chạy | Lượt 2 chỉ bắt đầu 3.000 ms sau khi lượt 1 trả về; request treo 20 giây thì vẫn chỉ có 1 lần gọi |
| không còn gói chạy, hoặc unmount | Tua 60 giây, không có thêm lần gọi |
| tab ẩn rồi hiện | Ẩn và tua 60 giây: 0 lần gọi mới. Hiện: đúng 1 lần gọi ngay |
| ẩn rồi hiện khi request đang chạy | Không có request thứ hai |
| mở màn khi tab ẩn | Có lần tải đầu, không lặp |
| lỗi 503, 503, rồi thành công | Các lần thử cách 3 rồi 6 giây; `list` cũ được giữ; `retrying` là `true` rồi `false`; lượt kế tiếp lại cách 3 giây; `showToast` không được gọi cho lượt định kỳ |
| lỗi liên tục | Khoảng cách 3, 6, 12, 24, 30, 30 giây |
| lỗi 403 ở lượt định kỳ | `showToast` gọi 1 lần, vòng dừng. `reload()` thành công thì vòng chạy tiếp |
| `reload()` lỗi | `showToast(message, 'err')`; `list` đang `null` thành `[]` |
| hai lượt chồng nhau | `reload()` bắt đầu sau nhưng trả về trước: kết quả của lượt cũ bị bỏ |
| đổi `storyId` | Kết quả của truyện cũ đến muộn bị bỏ |

- [ ] **Step 2: Chạy trong `src/`, phải fail** vì chưa có file hook

Run: `npx vitest run tests/unit/features/authoring/useFamilyPackages.test.tsx`

- [ ] **Step 3: Code hook**
  - Đánh số từng lượt tải; chỉ lượt mới nhất được ghi state.
  - Lỗi tạm thời là `status` 0, `undefined` hoặc từ 500 trở lên. 401, 403, 404 và lỗi 4xx khác thì dừng vòng và báo toast một lần.
  - Hẹn lượt kế tiếp phải dựa vào một bộ đếm lượt đã xong, không dựa vào `list` đổi tham chiếu. Đây chính là nguyên nhân của lỗi dừng vòng hiện nay.
  - Hook không tự tải lần đầu; component gọi `reload()`.

- [ ] **Step 4: Dùng hook trong `FamilyPackages.tsx`**
  - Bỏ state `list`, hàm `load` và effect `setTimeout` 3.000 ms. Mọi chỗ gọi `load()` đổi thành `reload()`. Effect tải lại theo `story.selectedVersionId` và `conversationReady` giữ nguyên.
  - Khi `retrying`, hiện `<p className="sub" role="status">Chưa cập nhật được tiến độ. Đang thử lại…</p>` ngay dưới `bannerText`.

- [ ] **Step 5: Chạy lại test ở Step 2**, rồi `npx vitest run tests/unit/features/authoring`. Tất cả pass.

---

### Task 4: Bản xem trước chỉ tải khi gói đổi

**Việc này làm gì (nói dễ hiểu):** Tranh và giọng đọc vẫn hiện dần khi AI làm xong, nhưng màn hình chỉ tải lại phần này khi thật sự có gì mới. Đây là phần giảm tải lớn nhất cho server.

**Cần thêm / còn thiếu:**
- Đã có: `useLivePreview` và vòng riêng trong `PreviewDialog`, cả hai lặp 5 giây.
- Cần thêm: một hook chung theo khóa nội dung, giới hạn 5 giây, tự thử lại khi lỗi.
- Còn thiếu / ngoài phạm vi: `CoverFrame` vẫn tự tải bản xem trước khi phụ huynh chọn ảnh bìa.

**Files:**
- Modify: `src/app/features/authoring/useFamilyPackages.ts`, `src/app/features/authoring/FamilyPackages.tsx`, `src/app/services/parentPackageService.ts`
- Test: `src/tests/unit/features/authoring/useFamilyPackages.test.tsx`

**Interfaces:**
- Consumes: `mediaRevision` từ Task 1; `list` từ `usePackageList` ở Task 3
- Produces: `ParentPackage.mediaRevision?: string`
- Produces: `packageContentKey(pkg: ParentPackage): string`
- Produces: `usePackagePreview(storyId: number, pkg: ParentPackage): { data: ParentPackagePreview | null; error: string; refresh: () => Promise<void> }`

- [ ] **Step 1: Viết test** trong cùng file

| Test | Khẳng định |
|---|---|
| `packageContentKey` | Bằng nhau khi `pkg` là object mới cùng nội dung hoặc `componentStatus` khác thứ tự khóa. Khác khi đổi riêng từng trường: `packageId`, `packageToken`, `status`, một giá trị `componentStatus`, `vocabularyCount`, `quizCount`, `listeningCount`, `mediaRevision` |
| khóa không đổi | 10 lần nhận `pkg` mới: `preview` gọi đúng 1 lần |
| khóa đổi sau hơn 5 giây | Tải ngay |
| khóa đổi ba lần trong 5 giây | Chỉ thêm 1 lần tải, đúng lúc đủ 5.000 ms từ lần tải trước bắt đầu |
| khóa đổi khi đang tải | Không bao giờ có 2 request cùng lúc; sau khi xong có đúng 1 lần tải nữa, kể cả khi `pkg` không còn cập nhật |
| lỗi rồi thành công | `data` cũ được giữ, `error` có nội dung; thử lại sau 5 giây; thành công thì `error` là `''` |
| lỗi liên tục | Đúng 3 lần thử lại rồi dừng. Khóa đổi hoặc nhận object `pkg` mới thì được thử lại |
| tab ẩn khi chờ thử lại | 0 lần gọi khi ẩn; hiện lại thì tải |
| `refresh()` | Tải ngay dù chưa đủ 5 giây; nếu đang có request thì tải thêm một lần ngay khi xong |
| unmount | Không có thêm lần gọi, không ghi state |

- [ ] **Step 2: Chạy, phải fail.** Lệnh như Task 3 Step 2.

- [ ] **Step 3: Code hook**
  - Khóa là `JSON.stringify` của các trường trên, với `componentStatus` sắp theo tên khóa.
  - Mỗi hook có một hẹn giờ và một cờ đang tải. Khi tải xong, so khóa của lần tải với khóa mới nhất để quyết định tải tiếp.
  - `pkg` là object mới mà khóa không đổi chỉ gây tải khi lần tải gần nhất bị lỗi và đã hết 3 lần tự thử.

- [ ] **Step 4: Dùng hook trong `FamilyPackages.tsx`**
  - Xóa `useLivePreview`. `LiveMedia` và `LearningFolds` dùng `usePackagePreview`; `running` tính từ `pkg` như trước.
  - `LiveMedia`: chưa có `data` và có `error` thì trả `null` như trước.
  - `PreviewDialog`: dùng `data`, `error`, `refresh` từ hook, bỏ effect lặp. `running` lấy từ `pkg.status`. Hai nút "Làm mới" và "Thử tải lại" gọi `refresh`.
  - State `preview` đổi thành `previewId: number | null`. Gói truyền vào hộp thoại là `list?.find((p) => p.packageId === previewId)`, tìm trong toàn bộ danh sách chứ không phải `live`. Không tìm thấy thì không hiện hộp thoại và đặt `previewId` về `null`.
  - Đặt `key={packageId}` cho `PreviewDialog` để không giữ dữ liệu của gói khác.

- [ ] **Step 5: Kiểm tra trong `src/`**

Run: `npx vitest run tests/unit/features/authoring`, `npx eslint app/features/authoring app/services/parentPackageService.ts tests/unit/features/authoring`, và `git grep -n "setInterval" -- app/features/authoring`
Expected: test pass, eslint không lỗi, lệnh cuối không có kết quả.

---

### Task 5: Kiểm chứng và tài liệu (Claude làm)

**Việc này làm gì (nói dễ hiểu):** Kiểm tra lại toàn bộ thay đổi trước khi giao cho người dùng, và cập nhật tài liệu API để người làm client sau này dùng đúng cách.

**Cần thêm / còn thiếu:**
- Đã có: tài liệu API gói nhiều bé, phần 3 và 10 nói về polling.
- Cần thêm: mô tả `mediaRevision` và khi nào nên tải lại bản xem trước.
- Còn thiếu / ngoài phạm vi: test Postgres khi máy chưa có `STORYPLATFORM_TEST_PG`.

**Files:**
- Modify: Backend `docs/PARENT_MULTI_CHILD_PACKAGES_API_GUIDE.md`; Frontend `src/docs/core-api-coverage.json`

- [ ] **Step 1:** Cập nhật tài liệu API: `mediaRevision` ở phần theo dõi gói, mục 10.1 và 10.2; ghi rõ client chỉ so sánh bằng nhau và không tải bản xem trước theo nhịp cố định.
- [ ] **Step 2:** Trong `src/` của Frontend chạy `node scripts/audit-core-api.mjs`. Xem diff của `core-api-coverage.json`: nếu có thay đổi do Backend đang ở branch khác, không liên quan tới gói, thì bỏ các phần đó.
- [ ] **Step 3:** Backend: `dotnet build StoryPlatform.sln`, `dotnet test tests/StoryPlatform.UnitTests`, và integration test. Expected: 0 lỗi; ghi số test bị bỏ qua.
- [ ] **Step 4:** Frontend, trong `src/`: `npm test`, `npm run lint`, `npm run build`. Expected: pass.
- [ ] **Step 5:** Đối chiếu diff hai repo với spec mục 4, 5, 8 và danh sách file. Không có file ngoài phạm vi.
- [ ] **Step 6:** Kiểm tra tay theo spec mục 9 nếu chạy được hai server với dữ liệu test; nếu không, ghi rõ là chưa kiểm tra.
- [ ] **Step 7:** Báo cáo Created / Modified / Deleted / Tests / Notes. Nhắc merge và deploy Backend trước Frontend.
