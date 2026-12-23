# Giảm truy vấn ở thư viện gia đình, sổ từ vựng và tín hiệu đọc của bé — Kế hoạch triển khai

> **Thực thi:** theo `D:\University\Term9\SEP490\CLAUDE.md`, Codex code từng Task, Claude review và tự chạy test sau mỗi Task. Codex hết hạn mức đến 23:09 ngày 06/01/2027; Claude chỉ code thay khi người dùng cho phép riêng cho plan này. Làm tuần tự; đánh dấu các bước `- [ ]`.

**Goal:** Số truy vấn của thư viện gia đình và sổ từ vựng không tăng theo số truyện, số từ hay số gói; tín hiệu 8 giây chỉ kiểm tra những gì buộc bé dừng đọc.

**Architecture:** `ParentStoryPackageReader` tách nạp dữ liệu khỏi xét điều kiện, và có thêm `AuthorizeManyAsync` xét nhiều xác nhận bằng một lượt nạp. Thư viện và sổ từ vựng dùng hàm này; tín hiệu dùng một đường kiểm tra nhẹ hơn từ cùng các hàm xét. Frontend ngừng hỏi tín hiệu khi tab ẩn mà không phát tiếng, và chỉ tải sổ khi mở khu Sổ tay.

**Tech Stack:** .NET 10, EF Core (Npgsql), xUnit, Moq; Next.js 16, React 19, Vitest.

**Spec:** `docs/superpowers/specs/2026-12-23-child-family-library-notebook-signal-design.md` (repo Backend). Đọc spec trước khi code.

Task 1–4 ở repo `AI_Storytelling_Backend`, Task 5–6 ở repo `AI_Storytelling_Frontend`. Đường dẫn tính từ gốc repo đó.

Quy tắc của spec: Task 1 = R1, R2; Task 2 = R3; Task 3 = R4; Task 4 = R5; Task 5 = R6; Task 6 = R7.

## Global Constraints

- Không đổi route, DTO, schema, index, mã lỗi. Không migration, không thêm package, không thêm hàm vào `IGenericRepository`.
- Không cache kết quả kiểm tra quyền, chính sách an toàn hay trạng thái gói giữa các request.
- Thiếu dữ liệu, thiếu kết quả hoặc không chắc chắn đều là **không được phép**.
- Một bản quy tắc duy nhất: đường xét một gói và nhiều gói gọi cùng các hàm thuần.
- Điều kiện `Contains` trong truy vấn EF dùng `List<int>`, không dùng `int[]`. Danh sách id rỗng thì không truy vấn.
- Chu kỳ tín hiệu khi tab hiện giữ nguyên 8 giây.
- Frontend import bằng `@/app/...`; chỉ gọi API qua `services/`.
- Không đổi giá trị mong đợi của test cũ. Test cũ hỏng thì dừng và báo.
- Không commit, push, tạo branch hay worktree khi người dùng chưa yêu cầu.
- Không đọc hay in nội dung `appsettings.*.json`, `.env`, connection string.
- Nếu `bin` bị Visual Studio khóa, thêm `--artifacts-path <thư mục tạm ngoài repo>` vào lệnh build và test.

## Review Focus

Các trường hợp spec chưa nêu test riêng, đã gán vào Task tương ứng:

1. Gọi `AuthorizeManyAsync` với id xác nhận của bé khác hoặc id không tồn tại: vẫn có kết quả cho id đó và là không được phép (Task 1).
2. Hai gói do hai phụ huynh khác nhau tạo, một người bị khóa: chỉ gói của người bị khóa bị loại (Task 1).
3. Sổ có toàn từ của truyện thường: không chạy truy vấn nào về gói (Task 3).
4. Tab ẩn rồi hiện nhiều lần liên tiếp trong lúc một tín hiệu đang chạy: không có hai request cùng lúc (Task 5).
5. Mở Sổ tay, rời đi rồi quay lại khi request cũ chưa xong: phản hồi cũ không đè dữ liệu mới (Task 6).

## File Structure

| Repo | Hành động | Đường dẫn | Task |
|---|---|---|---|
| Backend | Modify | `src/Core/StoryPlatform.Application/Features/ParentAuthoring/ParentPackageContext.cs` | 1 |
| Backend | Modify | `src/Core/StoryPlatform.Application/Features/ParentAuthoring/ParentStoryPackageReader.cs` | 1, 4 |
| Backend | Modify | `src/Core/StoryPlatform.Application/Features/Moderation/GrayZoneGate.cs` | 1 |
| Backend | Modify | `src/Core/StoryPlatform.Application/Features/ParentAuthoring/ParentAuthoringService.cs` | 2 |
| Backend | Modify | `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildNotebookService.cs` | 3 |
| Backend | Modify | `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildReadingService.cs` | 4 |
| Backend | Modify | `tests/StoryPlatform.UnitTests/ParentStoryPackageTests.Boundary.cs` | 1–4 |
| Frontend | Modify | `src/app/features/kid/useChildReader.ts` | 5 |
| Frontend | Modify | `src/tests/unit/features/kid/childReaderConnection.test.tsx` | 5 |
| Frontend | Create | `src/app/features/kid/useNotebookEntries.ts` | 6 |
| Frontend | Create | `src/tests/unit/features/kid/useNotebookEntries.test.tsx` | 6 |
| Frontend | Modify | `src/app/features/kid/ChildReadingLibrary.tsx` | 6 |

Hai file mới ở Frontend: hook tách khỏi component để test được mà không phải dựng cả khu của bé, và file test của hook đó.

---

### Task 1: Kiểm tra nhiều gói một lần

**Việc này làm gì (nói dễ hiểu):** Trước khi cho bé thấy một truyện gia đình, hệ thống kiểm tra quyền, chính sách an toàn, kiểm duyệt và media của gói. Hiện mỗi gói tự đọc lại mọi thứ, kể cả hồ sơ của cùng một bé. Task này cho phép đọc dữ liệu một lần rồi xét từng gói, với đúng quy tắc cũ.

**Cần thêm / còn thiếu:**
- Đã có: `AuthorizeAsync`, `AuthorizeAssetAsync`, `ValidateManifestAsync`, `ParentPackageContext.CaptureAsync` / `ValidateAsync`, `GrayZoneGate`.
- Cần thêm: tách phần nạp khỏi phần xét, `AuthorizeManyAsync`, hàm lấy truyện bị chặn cho nhiều truyện.
- Còn thiếu / ngoài phạm vi: chưa nơi nào dùng hàm mới; Task 2 và 3 xử lý. Xác nhận kiểu cũ không có gói giữ đường hiện tại.

**Files:**
- Modify: `ParentPackageContext.cs`, `ParentStoryPackageReader.cs`, `GrayZoneGate.cs`
- Test: `tests/StoryPlatform.UnitTests/ParentStoryPackageTests.Boundary.cs`

**Interfaces:**
- Consumes: không.
- Produces, trong `ParentStoryPackageReader.cs`:

```csharp
public sealed record PackageAccess(
    ParentStoryPackage? Package, StoryVersion? Version, IReadOnlyList<MediaAsset> Media, Exception? Failure)
{
    public bool Allowed => Failure is null;
}

public Task<IReadOnlyDictionary<int, PackageAccess>> AuthorizeManyAsync(
    int childId, IReadOnlyCollection<int> grantIds, CancellationToken ct)
```

- Produces, trong `GrayZoneGate`: `internal static Task<IReadOnlySet<(int StoryId, int VersionId)>> FindModeratorBlockedAsync(IUnitOfWork uow, IReadOnlyCollection<int> storyIds, CancellationToken ct)`
- Giữ nguyên chữ ký: `AuthorizeAsync`, `AuthorizeAssetAsync`, `ValidateManifestAsync`, `ForSessionAsync`, `CaptureAsync`, `ValidateAsync`.

- [ ] **Step 1: Thêm helper test vào `ParentStoryPackageTests.Boundary.cs`**

  - `private static async Task<ParentStoryOperation[]> DeliverCopies(Fixture f, int count)`: gọi `DeliveredAssets(f, 2)`, rồi tạo thêm `count - 1` bộ truyện, phiên bản, gói, xác nhận và 2 media cho bé 3. Mỗi bản sao có id riêng; `SourceFingerprint` tính lại bằng `ParentPackageContext.Source`; `ContextFingerprint` và `ContextSnapshotJson` chép từ gói gốc; `ResultJson` trỏ đúng truyện, phiên bản và xác nhận mới. Trả xác nhận theo thứ tự tạo. Cuối helper, gọi `Reader(f).AuthorizeAsync(3, grant.Id, default)` cho từng xác nhận để chắc dữ liệu hợp lệ.
  - `private static int PackageReads(Fixture f)`: tổng số lần gọi `FindAsync`, `FirstOrDefaultAsync`, `GetByIdAsync`, `CountAsync`, `ExistsAsync` trên repository của `ParentStoryOperation`, `ParentStoryPackage`, `Story`, `StoryVersion`, `UserAccount`, `ChildProfile`, `SafetyPolicy`, `LearningProfile`, `SafetyPolicyCategory`, `ContentCategory`, `ModerationItem`, `StoryVocabulary`, `QuizItem`, `ListeningInteraction`, `ListeningInteractionOption`, `MediaAsset`, `StoryScene`, `StorySegment`.
  - `private static void ClearPackageReads(Fixture f)`: xóa lịch sử gọi của các repository trên.

- [ ] **Step 2: Viết test cho fail**

  - `Many_packages_match_the_single_check(string problem)`, `[Theory]` với: `none`, `revoked`, `other-child`, `not-confirmed`, `source-changed`, `context-changed`, `moderator-block`, `hard-block`, `media-broken`, `vocabulary-missing`, `listening-incomplete`, `manifest-json`. Dựng 3 gói, làm hỏng gói thứ hai. Với mỗi xác nhận, gọi `AuthorizeAsync` và ghi lại lỗi, rồi so với `AuthorizeManyAsync`: `Assert.Equal(expected?.GetType(), access.Failure?.GetType())` và `Assert.Equal(expected?.Message, access.Failure?.Message)`. Riêng `context-changed` đổi chính sách của bé nên cả 3 gói đều bị loại; các trường hợp còn lại chỉ gói thứ hai bị loại. Với `other-child`, đổi `ChildProfileId` của xác nhận thứ hai sang 4.
  - `Many_packages_use_a_fixed_number_of_reads`: `PackageReads` với 1 gói bằng với 10 gói, và mỗi repository được gọi tối đa một lần, trừ `ChildProfile` tối đa hai lần.
  - `Many_packages_with_no_ids_read_nothing`: kết quả rỗng, `Assert.Equal(0, PackageReads(f))`.
  - `Many_packages_report_unknown_grants`: id `999999` có trong kết quả, `Allowed` là `false`, `Failure` là `NotFoundException`.
  - `Many_packages_isolate_a_locked_parent`: một gói có `CreatedByUserId`, `Story.AuthorUserId` và `grant.ActorUserId` là một phụ huynh khác đang bị khóa. Gói đó bị loại, các gói còn lại vẫn được phép.
  - `Many_packages_do_not_swallow_cancellation`: `FindAsync` của `ParentStoryPackage` ném `OperationCanceledException`; hàm ném lại đúng lỗi này.

- [ ] **Step 3: Chạy test, xác nhận fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ParentStoryPackageTests"`
Expected: lỗi biên dịch vì chưa có `AuthorizeManyAsync`.

- [ ] **Step 4: Tách `ParentPackageContext`**

  - `CaptureAsync` = nạp dữ liệu vào một record private/internal, rồi một hàm thuần dựng `ParentPackageAudience` từ record đó, `generationProfile` và `learningOptions`.
  - Lỗi của tài khoản, quyền sở hữu, hồ sơ hoặc chính sách phải ném theo đúng thứ tự cũ khi gọi `CaptureAsync`.
  - Phần so sánh của `ValidateAsync` thành hàm thuần nhận truyện, phiên bản, gói và cách lấy audience. Truyện sai nguồn phải báo `PARENT_PACKAGE_SOURCE_CHANGED` **trước** mọi lỗi về tài khoản hay hồ sơ bé.

- [ ] **Step 5: Tách `ParentStoryPackageReader` và thêm `AuthorizeManyAsync`**

  - Điều kiện xác nhận và gói thành hàm thuần dùng cho cả hai đường.
  - Dữ liệu manifest (từ vựng, quiz, bài nghe, lựa chọn, cảnh, đoạn, media) nạp cho danh sách gói; một hàm thuần xét từng gói. `ValidateManifestAsync` gọi hai phần này cho một gói. Chỉ nạp lựa chọn, cảnh, đoạn khi có gói chứa bài nghe.
  - Đếm trong RAM phải tính theo **dòng** khớp điều kiện, không theo id trong manifest, để id lặp ở từ vựng, quiz, bài nghe vẫn cho kết quả như `CountAsync` cũ.
  - `AuthorizeManyAsync` tự nạp xác nhận theo id. Dữ liệu phụ huynh và bé nạp một lần cho mỗi `CreatedByUserId`; lỗi khi nạp cho một người được giữ lại và chỉ ném khi xét gói của người đó.
  - Mỗi gói xét trong `try`; chỉ bắt `AppException` và `JsonException`.
  - `PackageAccess.Media` là các media có trong manifest của gói đó.

- [ ] **Step 6: Thêm `GrayZoneGate.FindModeratorBlockedAsync`**

  Cùng điều kiện với `HasModeratorBlockAsync` (`ParentStoryPackageId == null`, chưa xóa, `GrayZoneStory`, `Blocked`). `HardBlock` xét trên phiên bản, không cần truy vấn. Truyện có `Scope` khác `Parent` không bị xét moderator, như hiện nay.

- [ ] **Step 7: Chạy test, xác nhận pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ParentStoryPackageTests"`
Expected: tất cả PASS, gồm mọi test cũ.

---

### Task 2: Thư viện gia đình

**Việc này làm gì (nói dễ hiểu):** Khi bé vào sảnh, danh sách truyện gia đình hiện ra sau một lượt kiểm tra chung, thay vì kiểm tra lại từ đầu cho từng truyện. Truyện bị thu hồi hoặc không còn phù hợp vẫn bị ẩn như trước.

**Cần thêm / còn thiếu:**
- Đã có: `ChildLibraryAsync`, `ReadChildPackageAsync`, log cảnh báo khi bỏ qua truyện.
- Cần thêm: dùng `AuthorizeManyAsync` cho xác nhận có gói.
- Còn thiếu / ngoài phạm vi: xác nhận kiểu cũ vẫn kiểm tra từng truyện. `ReadChildPackageAsync` khi mở truyện không đổi.

**Files:**
- Modify: `ParentAuthoringService.cs` (`ChildLibraryAsync`)
- Test: `tests/StoryPlatform.UnitTests/ParentStoryPackageTests.Boundary.cs`

**Interfaces:**
- Consumes: `AuthorizeManyAsync`, `PackageAccess` (Task 1); helper `DeliverCopies`, `PackageReads`, `ClearPackageReads`.
- Produces: không đổi chữ ký.

- [ ] **Step 1: Viết test cho fail**

  - `Family_library_uses_a_fixed_number_of_reads`: `PackageReads` khi gọi `f.Store.Service.ChildLibraryAsync(3, default)` với 1 và 10 truyện bằng nhau; kết quả có đúng 1 và 10 truyện.
  - `Family_library_hides_only_the_broken_story(string problem)`, `[Theory]` với `media-broken`, `moderator-block`, `manifest-json`: 3 truyện, còn lại 2 truyện, không có truyện hỏng.
  - `Family_library_falls_back_to_an_older_grant`: một truyện có hai xác nhận còn hiệu lực trỏ tới hai gói; gói của xác nhận mới bị hỏng media. Kết quả có một dòng với `ConfirmationId` cũ.
  - `Family_library_mixes_legacy_and_package_grants`: một xác nhận kiểu cũ và hai xác nhận có gói. Kết quả đúng 3 dòng, `ConfirmationId` giảm dần, `Title` bằng `StoryVersion.Title`.

- [ ] **Step 2: Chạy test, xác nhận fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ParentStoryPackageTests.Family_library"`
Expected: `uses_a_fixed_number_of_reads` và trường hợp `manifest-json` FAIL. Các test còn lại có thể đã pass vì chúng giữ hành vi cũ.

- [ ] **Step 3: Sửa `ChildLibraryAsync` theo R3 của spec**

  Đọc `ResultJson` cũng nằm trong phần được bắt lỗi từng truyện. Log cảnh báo giữ nguyên mẫu câu và tham số. Xác nhận có gói không được gọi `ReadChildPackageAsync`.

- [ ] **Step 4: Chạy test, xác nhận pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ParentStoryPackageTests|FullyQualifiedName~ParentAuthoringTests|FullyQualifiedName~ParentAssistanceTests"`
Expected: tất cả PASS.

---

### Task 3: Sổ từ vựng

**Việc này làm gì (nói dễ hiểu):** Sổ từ vựng của bé kiểm tra quyền theo gói truyện một lần, thay vì lặp lại cho từng từ. Từ của truyện đã bị thu hồi vẫn bị ẩn.

**Cần thêm / còn thiếu:**
- Đã có: `BuildAsync`, `PackageWordAccessAsync`.
- Cần thêm: một hàm xét quyền cho nhiều từ, dùng chung cho danh sách và cho một từ.
- Còn thiếu / ngoài phạm vi: cách ký URL và audio của truyện thường không đổi.

**Files:**
- Modify: `ChildNotebookService.cs`
- Test: `tests/StoryPlatform.UnitTests/ParentStoryPackageTests.Boundary.cs`

**Interfaces:**
- Consumes: `AuthorizeManyAsync` (Task 1).
- Produces, private trong `ChildNotebookService`: `Task<IReadOnlyDictionary<int, (bool Allowed, string? AudioUrl)>> PackageWordsAccessAsync(IReadOnlyCollection<StoryVocabulary> words, int childId, CancellationToken ct)`, khóa là id của từ. `PackageWordAccessAsync` gọi hàm này với một từ.

- [ ] **Step 1: Viết test cho fail**

  Thêm helper `private static async Task<StoryVocabulary> AddPackageWord(Fixture f, ParentStoryPackage p, bool audio)`: thêm từ vào gói, vào `VocabularyIds` của manifest, vào sổ của bé 3; khi `audio` là `true` thì thêm media `VocabularyAudio` hợp lệ vào `MediaAssetIds`.

  - `Notebook_uses_a_fixed_number_of_package_reads`: 1 từ, 30 từ cùng gói, và 30 từ thuộc 3 gói có cùng `PackageReads`. Sổ trả đủ số từ.
  - `Notebook_hides_only_words_of_a_revoked_package`: 2 gói và 1 từ của truyện thường; thu hồi gói thứ nhất, còn từ của gói thứ hai và từ thường.
  - `Notebook_hides_a_word_missing_from_the_manifest`.
  - `Notebook_keeps_a_word_without_audio`: có dòng, `AudioUrl` là `null`. Từ có audio trả `/api/v1/child/manual-stories/{grantId}/assets/{assetId}`.
  - `Notebook_ignores_another_childs_grant`: gói chỉ có xác nhận của bé 4, từ nằm trong sổ của bé 3: không hiện.
  - `Notebook_without_package_words_does_not_check_packages`: chỉ có từ của truyện thường; repository `ParentStoryOperation` và `ParentStoryPackage` không được gọi.

- [ ] **Step 2: Chạy test, xác nhận fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ParentStoryPackageTests.Notebook"`
Expected: `uses_a_fixed_number_of_package_reads` FAIL; các test giữ hành vi cũ có thể đã pass.

- [ ] **Step 3: Thêm `PackageWordsAccessAsync` và dùng trong `BuildAsync`, `PackageWordAccessAsync`**

  Xác nhận nạp bằng một `FindAsync` theo các gói và đúng `childId`, chưa thu hồi, chưa xóa, `Kind == "FamilyConfirmation"`; mỗi gói lấy id lớn nhất. Audio chọn từ `PackageAccess.Media` theo `StoryVocabularyId` và `VocabularyAudio`, id nhỏ nhất, qua `ParentStoryPackageReader.ProxyAsset`. Từ không có trong kết quả được coi là không được phép.

- [ ] **Step 4: Chạy test, xác nhận pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ParentStoryPackageTests|FullyQualifiedName~ChildNotebookServiceTests"`
Expected: tất cả PASS.

---

### Task 4: Tín hiệu đọc nhẹ hơn

**Việc này làm gì (nói dễ hiểu):** Khi bé đang đọc, app hỏi server mỗi 8 giây xem bé còn được đọc không. Server vẫn kiểm tra quyền, an toàn, kiểm duyệt, giờ đọc và tranh/audio, nhưng không đếm lại từ vựng, quiz và bài nghe ở mỗi lần hỏi.

**Cần thêm / còn thiếu:**
- Đã có: `GetSignalAsync`, `RequireSessionWithPackageAsync`, `ForSessionAsync`.
- Cần thêm: đường kiểm tra riêng cho tín hiệu.
- Còn thiếu / ngoài phạm vi: mở truyện, lấy nội dung, quiz, bài nghe và hỏi chuyện vẫn kiểm tra đầy đủ. Phiên đọc truyện cộng đồng không đổi.

**Files:**
- Modify: `ParentStoryPackageReader.cs`, `ChildReadingService.cs`
- Test: `tests/StoryPlatform.UnitTests/ParentStoryPackageTests.Boundary.cs`

**Interfaces:**
- Consumes: các hàm thuần của Task 1.
- Produces, trong `ParentStoryPackageReader`: `public static Task EnsureSessionStillAllowedAsync(IUnitOfWork uow, ReadingSession session, CancellationToken ct)`. Phiên không có gói thì trả về ngay.

- [ ] **Step 1: Viết test cho fail**

  - `Signal_stops_reading(string problem)`, `[Theory]` với `revoked`, `context-changed`, `moderator-block`, `hard-block`, `not-confirmed`, `media-broken`, `parent-locked`, `session-version`: `FamilyReading(f).GetSignalAsync(3, 100)` ném cùng loại lỗi và thông điệp như `GetContentAsync(3, 100)`. `session-version` đổi `StoryVersionId` của phiên và mong đợi `ForbiddenException`.
  - `Signal_does_not_load_learning_content`: `GetSignalAsync` không gọi repository của `StoryVocabulary`, `QuizItem`, `ListeningInteraction`, `ListeningInteractionOption`, `StoryScene`, `StorySegment`; `MediaAsset` được gọi đúng một lần.
  - `Signal_keeps_reading_when_a_word_is_missing`: xóa một từ có trong manifest. `GetSignalAsync` trả `ShouldExit == false`; `GetContentAsync` ném `ConflictException` với `PACKAGE_MANIFEST_INVALID`.

- [ ] **Step 2: Chạy test, xác nhận fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ParentStoryPackageTests.Signal"`
Expected: hai test cuối FAIL; `Signal_stops_reading` có thể đã pass và phải tiếp tục pass sau Step 3.

- [ ] **Step 3: Thêm `EnsureSessionStillAllowedAsync` và dùng trong `GetSignalAsync`**

  - Gồm: `AuthorizePackageAsync`, một `FindAsync` media theo manifest rồi `EnsureAssetUsable` cho từng id, và các điều kiện khớp phiên của `ForSessionAsync` (đưa vào một hàm dùng chung).
  - `GetSignalAsync` nạp và kiểm tra phiên đúng bé như `RequireSessionWithPackageAsync`, gọi hàm mới, rồi vẫn gọi `ParentManualGrantReader.EnsureParentStoryGrantAsync`. Phần nạp phiên tách thành hàm dùng chung, không chép.
  - Phần còn lại của `GetSignalAsync` không đổi.

- [ ] **Step 4: Chạy test, xác nhận pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ParentStoryPackageTests|FullyQualifiedName~ReadingSessions"`
Expected: tất cả PASS.

---

### Task 5: Không hỏi tín hiệu khi tab ẩn

**Việc này làm gì (nói dễ hiểu):** Khi bé chuyển sang tab khác và truyện không phát tiếng, app ngừng hỏi server. Bé quay lại thì app hỏi ngay, nên truyện đã bị thu hồi hoặc hết giờ sẽ đóng lại.

**Cần thêm / còn thiếu:**
- Đã có: vòng 8 giây trong `useChildReader`, `isNarrating()` trong `kidActivity.ts`, mẫu xử lý tab ẩn trong `useChildStatus`.
- Cần thêm: bỏ nhịp khi ẩn và im lặng, hỏi ngay khi tab hiện.
- Còn thiếu / ngoài phạm vi: tín hiệu SignalR khi truyện vào thùng rác không đổi. Không đổi API.

**Files:**
- Modify: `src/app/features/kid/useChildReader.ts` (effect của tín hiệu)
- Test: `src/tests/unit/features/kid/childReaderConnection.test.tsx`

**Interfaces:**
- Consumes: `isNarrating(): boolean` từ `@/app/lib/kidActivity`.
- Produces: không đổi giá trị trả về của `useChildReader`.

- [ ] **Step 1: Viết test cho fail**

  Mock `@/app/lib/kidActivity` với `isNarrating` điều khiển được, mặc định `false`. Đổi `testDocument.visibilityState` và phát sự kiện `visibilitychange`; trả lại `"visible"` sau mỗi test. Nhóm `describe("tín hiệu khi tab bị ẩn")`:

  - `"ẩn và im lặng: không hỏi"`: ẩn, chạy 24 giây, số lần gọi `api.signal` không tăng.
  - `"ẩn nhưng đang phát giọng đọc: vẫn hỏi"`: `isNarrating` trả `true`, sau 8 giây tăng đúng một.
  - `"hiện lại: hỏi ngay"`: tăng đúng một mà không cần chạy đồng hồ.
  - `"hiện lại nhiều lần khi request đang chạy: chỉ một request"`: `api.signal` trả promise chưa xong, phát `visibilitychange` 3 lần, tăng đúng một.
  - `"hiện lại và nhận 403: đóng truyện"`: `reader.content` là `null`, `onLibrary` được gọi.

- [ ] **Step 2: Chạy test, xác nhận fail**

Run (trong `src`): `npx vitest run tests/unit/features/kid/childReaderConnection.test.tsx`
Expected: các test mới FAIL, trừ test vẫn hỏi khi đang phát giọng đọc.

- [ ] **Step 3: Sửa effect tín hiệu**

  Nhịp của `setInterval` bỏ qua khi `document.visibilityState !== "visible" && !isNarrating()`. Lần gọi đầu khi mở phiên không bị điều kiện này chặn. Thêm listener `visibilitychange`, gọi `check()` khi hiện; `running` có sẵn chặn request trùng. Cleanup gỡ cả timer và listener.

- [ ] **Step 4: Chạy test, xác nhận pass**

Run (trong `src`): `npx vitest run tests/unit/features/kid`
Expected: tất cả PASS.

---

### Task 6: Chỉ tải sổ từ vựng khi mở Sổ tay

**Việc này làm gì (nói dễ hiểu):** Hiện vào sảnh là app tải sổ từ vựng hai lần. Sau task này, sảnh chỉ tải một lần cho ô từ vựng; khu Sổ tay tải khi bé mở nó.

**Cần thêm / còn thiếu:**
- Đã có: phần tải sổ viết thẳng trong `ChildReadingLibrary`, và lần tải của `KidLobbySide`.
- Cần thêm: hook `useNotebookEntries` có điều kiện bật.
- Còn thiếu / ngoài phạm vi: không gộp dữ liệu giữa sảnh và khu Sổ tay; mở Sổ tay luôn lấy bản mới.

**Files:**
- Create: `src/app/features/kid/useNotebookEntries.ts`
- Modify: `src/app/features/kid/ChildReadingLibrary.tsx`
- Test: Create `src/tests/unit/features/kid/useNotebookEntries.test.tsx`

**Interfaces:**
- Consumes: `childNotebookService.list(token, signal)`, `showToast`.
- Produces: `export function useNotebookEntries(token: string, enabled: boolean, revision: number): { entries: NotebookEntry[]; loading: boolean }`

- [ ] **Step 1: Viết test cho fail**

  Dùng cách dựng React bằng `TestNode` như `childReaderConnection.test.tsx`; mock `childNotebookService.list` và `showToast`.

  - `"chưa bật: không tải"`: `enabled = false`, đổi `revision`, `list` không được gọi.
  - `"bật: tải một lần, báo đang tải từ lần vẽ đầu"`: ngay lần render đầu có `enabled = true`, `loading` là `true`; xong thì có `entries` và `loading` là `false`.
  - `"đổi revision khi đang bật: tải lại"`.
  - `"tắt rồi bật lại khi request cũ chưa xong: bỏ phản hồi cũ"`: request cũ nhận tín hiệu hủy; phản hồi của nó không đổi `entries`.
  - `"lỗi: báo toast và hết trạng thái đang tải"`: `showToast(message, "err")` được gọi một lần.

- [ ] **Step 2: Chạy test, xác nhận fail**

Run (trong `src`): `npx vitest run tests/unit/features/kid/useNotebookEntries.test.tsx`
Expected: FAIL vì chưa có file hook.

- [ ] **Step 3: Viết hook và dùng trong `ChildReadingLibrary`**

  `loading` tính từ kết quả đã lưu có khớp lượt tải hiện tại hay không, không đặt bằng `setState` trong effect, để không nháy câu "Bé chưa lưu từ nào". `ChildReadingLibrary` gọi hook với `enabled = pane === 'notebook' && notebookOn`, và bỏ phần tải cũ. `remove` giữ khóa chống bấm hai lần; xóa xong gọi `refresh()`. Bé rời khu Sổ tay trước khi lệnh xóa trả lời thì không báo lỗi khóa hay lỗi render, và lần mở sau vẫn xóa được.

- [ ] **Step 4: Chạy test, xác nhận pass**

Run (trong `src`): `npx vitest run tests/unit/features/kid && npx tsc --noEmit && npm run lint`
Expected: tất cả PASS, không lỗi kiểu, không lỗi lint.

---

### Task 7: Kiểm chứng cuối (Claude làm)

**Việc này làm gì (nói dễ hiểu):** Chạy toàn bộ test của hai repo và đối chiếu thay đổi với spec, để chắc rằng các màn khác của bé và phụ huynh không bị ảnh hưởng.

**Cần thêm / còn thiếu:**
- Đã có: bộ test của hai repo.
- Cần thêm: kiểm tra truy vấn mới dịch được sang SQL Postgres, đối chiếu diff.
- Còn thiếu / ngoài phạm vi: test trên Postgres thật khi máy chưa có `STORYPLATFORM_TEST_PG`; ghi rõ trong báo cáo.

- [ ] **Step 1:** Backend: `dotnet build StoryPlatform.sln`, rồi `dotnet test` cho UnitTests và IntegrationTests. Expected: 0 lỗi, tất cả PASS.
- [ ] **Step 2:** Dịch các truy vấn mới sang SQL bằng `ToQueryString()` với provider Npgsql trong thư mục tạm ngoài repo. Expected: không lỗi dịch.
- [ ] **Step 3:** Frontend (trong `src`): `npm test`, `npm run lint`, `npm run build`. Expected: tất cả PASS.
- [ ] **Step 4:** Đọc `git diff` của hai repo: chỉ có file trong bảng File Structure; từng quy tắc R1–R7 đều có code và test; không còn hai bản quy tắc kiểm tra gói.
- [ ] **Step 5:** Tìm trong `docs/` các tài liệu API mô tả tín hiệu đọc, thư viện gia đình và sổ từ vựng; chỉ sửa câu không còn đúng.
- [ ] **Step 6:** Báo cáo theo mẫu Created / Modified / Deleted / Tests / Notes, kèm việc cần thử tay: vào sảnh có nhiều truyện gia đình, mở Sổ tay, thu hồi truyện khi bé đang ẩn tab rồi quay lại.
