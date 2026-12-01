# Creator tự viết: chọn tuổi và sinh tương tác lúc nghe — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Truyện Creator tự viết ở kiểu trải nghiệm "nghe" hoặc "kết hợp" có chọn tuổi cụ thể (6–10) và có bộ tương tác lúc nghe của đúng tuổi đó, đi qua cùng luồng media và duyệt như truyện AI.

**Architecture:** Gắn tuổi vào `Story.ListeningTargetAge` lúc tạo bản nháp. Thêm một service riêng (`CreatorManualListeningService`) gọi lại `ListeningInteractionGenerator` có sẵn, mỗi lần sinh một loại tương tác (một request HTTP ngắn, không thêm worker mới). Bước "xác nhận nội dung" chỉ cho đi tiếp khi bộ tương tác của version hiện tại đã đủ và hợp lệ; job media hiện có sẽ tự dựng audio/ảnh cho tương tác vì nó đã đọc mọi `ListeningInteraction` của version.

**Tech Stack:** .NET (Clean Architecture: `StoryPlatform.Api/Application/Domain/Infrastructure`), xUnit + Moq + `FakeUnitOfWork`, Next.js/React + vitest.

**Spec:** `docs/superpowers/specs/2026-10-31-tuong-tac-luc-nghe-design.md` (nền chung của tương tác lúc nghe) và `docs/superpowers/plans/2026-11-28-listening-by-child-age.md` (bộ tương tác theo tuổi). Chưa có spec riêng; phạm vi lấy từ yêu cầu của người dùng trong phiên làm việc.

## Global Constraints

- Mọi nội dung đến tay bé phải qua người duyệt; không được bỏ qua guardrail an toàn. Tương tác của truyện tự viết vẫn đi qua duyệt công khai như hiện nay.
- Không đổi schema DB: dùng cột `Story.ListeningTargetAge` (đã có, migration `AddStoryListeningTargetAge`).
- Không thêm package mới. Không tạo worker/background job mới.
- Tuổi chỉ nhận 6–10 và phải nằm trong `AgeBand` của truyện (6-8 → 6/7/8; 9-10 → 9/10), cùng quy tắc với luồng Creator AI.
- Truyện kiểu `reading` (chỉ đọc) và bản nháp cũ chưa có tuổi: giữ nguyên hành vi, không đòi tương tác.
- Lỗi trả theo kiểu hiện có: `BadRequestException`/`ConflictException` với mã chữ in hoa (ví dụ `CREATOR_AUDIENCE_INVALID`).
- Không commit trong plan này; người dùng tự quyết định commit.

## File Structure

| File | Việc |
|---|---|
| `src/Core/StoryPlatform.Application/Features/CreatorAuthoring/DTOs/CreatorAuthoringDtos.cs` | Thêm `Age` vào request tạo nháp và `CreatorDraftDto`; thêm DTO trạng thái tương tác |
| `src/Core/StoryPlatform.Application/Features/ManualAuthoring/Services/ManualAuthoringService.cs` | Kiểm tra và lưu tuổi khi tạo nháp; trả `Age` trong DTO |
| `src/Core/StoryPlatform.Application/Features/AIStoryInput/Interfaces/IAIStoryInputService.cs` + `Services/AIStoryInputService.cs` | Mở một hàm dựng snapshot Creator (đã có logic, chỉ cần public) |
| `src/Core/StoryPlatform.Application/Features/CreatorAuthoring/Services/CreatorManualListeningService.cs` (**tạo mới**) | Xem trạng thái và sinh từng loại tương tác cho truyện tự viết |
| `src/Core/StoryPlatform.Application/Features/CreatorAuthoring/Services/CreatorManualMediaService.cs` | Chặn xác nhận khi bộ tương tác chưa đủ |
| `src/Core/StoryPlatform.Application/Features/MediaGeneration/Services/MediaReadinessService.cs` | Đòi media tương tác cả với truyện Creator tự viết có tuổi |
| `src/Core/StoryPlatform.Api/Controllers/CreatorAuthoringController.cs` | 2 endpoint mới |
| `src/Core/StoryPlatform.Application/DependencyInjection.cs` | Đăng ký service mới |
| `tests/StoryPlatform.UnitTests/...` | Test cho từng task |
| Frontend `src/app/types/creator.ts`, `types/backendContracts.ts`, `services/creatorService.ts` | Kiểu và gọi API |
| Frontend `src/app/features/staff/CreatorStories.tsx` | Ô chọn tuổi khi tạo truyện tự viết |
| Frontend `src/app/features/staff/CreatorEditor.tsx` (+ component nhỏ nếu file quá dài) | Khối "Tương tác lúc nghe" trước nút xác nhận |
| `docs/CREATOR_AI_GENERATION_API_GUIDE.md` hoặc trang test API dựng từ `docs/api/_template-api-test-guide.html` | Tài liệu API mới |

File mới duy nhất: `CreatorManualListeningService.cs` (cần vì logic này không thuộc `ManualAuthoringService` hay `CreatorManualMediaService`, hai file đó đã dài và có trách nhiệm khác).

---

### Task 1: Chọn tuổi khi tạo bản nháp tự viết (backend)

**Việc này làm gì (nói dễ hiểu):**
Khi Creator bắt đầu một truyện tự viết theo kiểu nghe hoặc kết hợp, hệ thống phải biết truyện dành cho bé đúng mấy tuổi để sau này chọn bộ tương tác phù hợp. Task này cho phép gửi thêm tuổi lúc tạo bản nháp, kiểm tra tuổi có nằm trong nhóm tuổi đã chọn không, rồi lưu lại cùng truyện và trả về khi đọc bản nháp.

**Cần thêm / còn thiếu:**
- Đã có: `Story.ListeningTargetAge`, `SupportedAgeBands`, `CreateDraftWithContextAsync`, `ToDraftAsync`.
- Cần thêm: trường `Age` (tuỳ chọn) ở `CreateCreatorDraftRequest`; kiểm tra tuổi thuộc nhóm; bắt buộc có tuổi khi `ExperienceMode` khác `reading`; `Age` trong `CreatorDraftDto`.
- Còn thiếu / ngoài phạm vi: sửa tuổi sau khi đã tạo nháp (Task này chỉ cho chọn lúc tạo; nếu cần đổi thì tạo nháp mới); nhóm tuổi bản nháp cũ không đổi.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorAuthoring/DTOs/CreatorAuthoringDtos.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ManualAuthoring/Services/ManualAuthoringService.cs` (tạo nháp ~dòng 42–74, `ToDraftAsync/ToDraftsAsync` ~dòng 386)
- Test: `tests/StoryPlatform.UnitTests/` (tìm file test của `ManualAuthoringService`/`CreatorAuthoringService` bằng `Grep "CreateDraftAsync" tests`; thêm vào đó)

**Interfaces:**
- Consumes: `ListeningAgeSets.HasOwnSet(int?)` trong `StoryPlatform.Application.Features.ListeningInteractions.Services`.
- Produces: `CreateCreatorDraftRequest.Age : int?`; `CreatorDraftDto.Age : int?` (property `init`, ngoài constructor, giống `OpenItemId`); mã lỗi `CREATOR_AUDIENCE_INVALID` (tuổi ngoài nhóm), `MANUAL_AGE_REQUIRED` (nghe/kết hợp mà thiếu tuổi).

- [ ] **Step 1: Viết test lỗi**

```csharp
[Theory]
[InlineData("6-8", 7, "listening", 7)]
[InlineData("9-10", 10, "combined", 10)]
[InlineData("6-8", null, "reading", null)]
public async Task CreateDraft_PinsAgeForListeningModes(string band, int? age, string mode, int? expected)
{
    // dựng service như các test tạo nháp hiện có trong file này
    var draft = await service.CreateDraftAsync(13, new CreateCreatorDraftRequest
    { OperationId = Guid.NewGuid().ToString(), AgeBand = band, Age = age, ExperienceMode = mode, Title = "T" });
    Assert.Equal(expected, draft.Age);
    Assert.Equal(expected, Assert.Single(store.Items<Story>()).ListeningTargetAge);
}

[Theory]
[InlineData("6-8", 9, "listening", "CREATOR_AUDIENCE_INVALID")]
[InlineData("9-10", 8, "combined", "CREATOR_AUDIENCE_INVALID")]
[InlineData("6-8", null, "listening", "MANUAL_AGE_REQUIRED")]
public async Task CreateDraft_RejectsBadAge(string band, int? age, string mode, string code)
{
    var error = await Assert.ThrowsAsync<BadRequestException>(() => service.CreateDraftAsync(13,
        new CreateCreatorDraftRequest { OperationId = Guid.NewGuid().ToString(), AgeBand = band, Age = age, ExperienceMode = mode, Title = "T" }));
    Assert.Equal(code, error.Message);
    Assert.Empty(store.Items<Story>());
}
```

- [ ] **Step 2: Chạy test, thấy lỗi biên dịch/không đạt**

Run: `dotnet test tests/StoryPlatform.UnitTests --configuration Release --filter "FullyQualifiedName~CreateDraft_"`
Expected: FAIL (chưa có `Age`).

- [ ] **Step 3: Thêm DTO**

Trong `CreateCreatorDraftRequest` thêm `[Range(6, 10)] public int? Age { get; init; }`. Trong `CreatorDraftDto` thêm `public int? Age { get; init; }` cạnh `OpenItemId`.

- [ ] **Step 4: Kiểm tra và lưu trong `CreateDraftWithContextAsync`**

Ngay sau kiểm tra `ExperienceMode`:

```csharp
var wantsListening = request.ExperienceMode != "reading";
if (request.Age is int age && (ageBand == "6-8" ? age is < 6 or > 8 : age is < 9 or > 10))
    throw new BadRequestException("CREATOR_AUDIENCE_INVALID");
if (wantsListening && request.Age is null) throw new BadRequestException("MANUAL_AGE_REQUIRED");
```

Trong `new Story { ... }` thêm `ListeningTargetAge = wantsListening ? request.Age : null,`. Ở nơi dựng `CreatorDraftDto` (mọi chỗ `new CreatorDraftDto(`, kiểm bằng Grep) thêm `Age = x.ListeningTargetAge`.

- [ ] **Step 5: Chạy test, thấy đạt**

Run: lệnh ở Step 2. Expected: PASS. Sau đó chạy cả lớp test của `ManualAuthoringService` để chắc không vỡ test cũ.

---

### Task 2: Dịch vụ sinh tương tác cho truyện tự viết (backend)

**Việc này làm gì (nói dễ hiểu):**
Sau khi Creator viết xong nội dung, hệ thống cần tạo ra các câu hỏi/hoạt động để bé tương tác khi nghe truyện, đúng với tuổi đã chọn. Task này thêm một dịch vụ cho phép xem "cần những loại tương tác nào, loại nào đã xong" và sinh từng loại một bằng AI, dùng lại bộ sinh và bộ kiểm tra đang dùng cho truyện AI để quy tắc an toàn và chất lượng y hệt.

**Cần thêm / còn thiếu:**
- Đã có: `ListeningInteractionGenerator` (`CreateScope`, `GenerateAsync`, `InsertAsync`, `InspectAsync`), `ListeningInteractionPlanner`, `MediaStoryAccess.AuthorizeCreatorAsync`, `ITokenQuotaService.HoldStoryCreditOnceAsync`.
- Cần thêm: hàm dựng snapshot Creator cho truyện tự viết (lấy từ `ResolveCreatorContextAsync`, hiện private); `CreatorManualListeningService` với `GetStatusAsync` và `GenerateAsync`; DTO trạng thái.
- Còn thiếu / ngoài phạm vi: sinh nền bằng worker (chọn gọi từng loại bằng HTTP để không thêm hạ tầng); từ vựng và câu hỏi quiz cho truyện tự viết (không làm ở plan này).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/AIStoryInput/Interfaces/IAIStoryInputService.cs`, `Services/AIStoryInputService.cs`
- Create: `src/Core/StoryPlatform.Application/Features/CreatorAuthoring/Services/CreatorManualListeningService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorAuthoring/DTOs/CreatorAuthoringDtos.cs`
- Modify: `src/Core/StoryPlatform.Application/DependencyInjection.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/CreatorAuthoring/CreatorManualListeningServiceTests.cs` (tạo mới, theo cách dựng AI giả trong `tests/StoryPlatform.UnitTests/Features/ListeningInteractions/ListeningInteractionGeneratorTests.cs`)

**Interfaces:**
- Consumes: `Story.ListeningTargetAge`, `Story.ExperienceMode`, `ListeningInteractionGenerator.CreateScope(StoryVersion, AIStoryInputContextSnapshot, int)`.
- Produces:
  - `IAIStoryInputService.ResolveCreatorSnapshotAsync(int userId, string ageBand, int readingLevel, string? language, CancellationToken ct) : Task<AIStoryInputContextSnapshot>`
  - `record ManualListeningTypeDto(string Type, bool Done)`
  - `record ManualListeningStatusDto(int StoryId, int VersionId, int Age, IReadOnlyList<ManualListeningTypeDto> Types, bool Complete)`
  - `CreatorManualListeningService.GetStatusAsync(int userId, int storyId, CancellationToken ct) : Task<ManualListeningStatusDto>`
  - `CreatorManualListeningService.GenerateAsync(int userId, int storyId, ListeningInteractionType type, CancellationToken ct) : Task<ManualListeningStatusDto>`
  - Mã lỗi: `MANUAL_LISTENING_NOT_ENABLED` (truyện chỉ đọc hoặc chưa có tuổi), `MANUAL_CONTENT_REQUIRED` (chưa có version hiện hành/nội dung), `LISTENING_PLAN_INFEASIBLE` (truyện quá ngắn, từ generator).

- [ ] **Step 1: Viết test lỗi** (ít nhất các ca sau, mỗi ca một `[Fact]`)

```csharp
[Fact] public async Task Status_ListsPlannedTypesForPinnedAge() { /* truyện nghe, tuổi 7, nội dung >= 2 đoạn → Types là 5 loại của tuổi 7, Complete=false */ }
[Fact] public async Task Generate_InsertsOneTypeAndMarksItDone() { /* AI giả trả bản nháp hợp lệ → Types[type].Done = true; ListeningInteraction có TargetAge=7, ParentStoryPackageId=null */ }
[Fact] public async Task Generate_IsIdempotentWhenTypeAlreadyExists() { /* gọi 2 lần → chỉ 1 bản ghi, AI chỉ bị gọi 1 lần */ }
[Fact] public async Task Status_RejectsReadingOnlyStory() { /* ExperienceMode=reading → ConflictException MANUAL_LISTENING_NOT_ENABLED */ }
[Fact] public async Task Generate_RejectsAnotherCreatorsStory() { /* NotFound/Forbidden theo MediaStoryAccess */ }
[Fact] public async Task Generate_RejectsTypeNotInPlan() { /* loại của tuổi khác → ConflictException LISTENING_TYPE_NOT_IN_PLAN */ }
```

- [ ] **Step 2: Chạy test, thấy lỗi biên dịch**

Run: `dotnet test tests/StoryPlatform.UnitTests --configuration Release --filter "FullyQualifiedName~CreatorManualListeningServiceTests"`
Expected: FAIL (service chưa có).

- [ ] **Step 3: Mở hàm dựng snapshot**

Trong `IAIStoryInputService` thêm khai báo; trong `AIStoryInputService`:

```csharp
public async Task<AIStoryInputContextSnapshot> ResolveCreatorSnapshotAsync(int userId, string ageBand, int readingLevel,
    string? language, CancellationToken ct) =>
    (await ResolveCreatorContextAsync(userId, new(ageBand, readingLevel), null, language, ct)).Snapshot;
```

(Hàm này giữ nguyên kiểm tra quyền Creator và chính sách an toàn đã có trong `ResolveCreatorContextAsync`.)

- [ ] **Step 4: Viết `CreatorManualListeningService`**

```csharp
public sealed class CreatorManualListeningService(IUnitOfWork uow, ListeningInteractionGenerator generator,
    IAIStoryInputService input, ITokenQuotaService? tokenQuota = null)
{
    public async Task<ManualListeningStatusDto> GetStatusAsync(int userId, int storyId, CancellationToken ct = default)
    {
        var (story, version, scope, age) = await LoadAsync(userId, storyId, ct);
        return await StatusAsync(story, version, scope, age, ct);
    }

    public async Task<ManualListeningStatusDto> GenerateAsync(int userId, int storyId, ListeningInteractionType type, CancellationToken ct = default)
    {
        var (story, version, scope, age) = await LoadAsync(userId, storyId, ct);
        if (scope.Plan.Items.All(x => x.Type != type)) throw new ConflictException("LISTENING_TYPE_NOT_IN_PLAN");
        if (!await HasTypeAsync(version.Id, type, age, ct))
        {
            if (tokenQuota is not null) await tokenQuota.HoldStoryCreditOnceAsync(storyId, ct);
            var result = await generator.GenerateAsync(scope, type, $"creator-manual-{storyId}-a{age}", ct);
            await generator.InsertAsync(version.Id, result.Drafts, ct, null, age);
            await uow.SaveChangesAsync(ct);
        }
        return await StatusAsync(story, version, scope, age, ct);
    }

    // LoadAsync: story Scope=Creator, Source=Manual; MediaStoryAccess.AuthorizeCreatorAsync;
    // ExperienceMode != "reading" và ListeningTargetAge có giá trị, nếu không MANUAL_LISTENING_NOT_ENABLED;
    // version = IsCurrent && !IsDeleted có Content, nếu không MANUAL_CONTENT_REQUIRED;
    // snapshot = await input.ResolveCreatorSnapshotAsync(userId, story.AgeBand, story.ReadingLevel ?? 2, story.Language, ct);
    // scope = ListeningInteractionGenerator.CreateScope(version, snapshot, age); Plan.Items rỗng → LISTENING_PLAN_INFEASIBLE.
    // StatusAsync: Types = scope.Plan.Items.Select(i => new ManualListeningTypeDto(i.Type.ToString(), await HasTypeAsync(...)));
    // Complete = tất cả Done && (await generator.InspectAsync(scope, ct)).Valid.
}
```

Viết đầy đủ `LoadAsync`, `StatusAsync`, `HasTypeAsync` (cùng điều kiện với `ContentGenerationService.HasListeningTypeAsync`: `ParentStoryPackageId == null && StoryVersionId == versionId && Type == type && TargetAge == age && !IsDeleted`). Đăng ký `services.AddScoped<CreatorManualListeningService>();` trong `Application/DependencyInjection.cs` cạnh `CreatorManualMediaService`.

- [ ] **Step 5: Chạy test, thấy đạt**

Run: lệnh ở Step 2. Expected: PASS.

---

### Task 3: Endpoint cho Creator (backend)

**Việc này làm gì (nói dễ hiểu):**
Để giao diện dùng được dịch vụ ở Task 2, cần hai đường API: một để xem trạng thái tương tác của truyện, một để bấm sinh từng loại. Cả hai chỉ dành cho Creator có quyền Studio và chỉ thao tác được trên truyện của chính mình.

**Cần thêm / còn thiếu:**
- Đã có: `CreatorAuthoringController` (route `api/v1/creator/stories`, `[HasPermission(Permissions.Creator.Studio)]`), `RateLimitPolicies.Ai`.
- Cần thêm: `GET {storyId}/manual/listening` và `POST {storyId}/manual/listening/{type}`.
- Còn thiếu / ngoài phạm vi: hủy/xoá bộ tương tác đã sinh (sinh lại khi nội dung đổi là việc của Task 4: tương tác gắn với version).

**Files:**
- Modify: `src/Core/StoryPlatform.Api/Controllers/CreatorAuthoringController.cs`
- Test: test controller/endpoint theo mẫu có sẵn (tìm `Grep "CreatorAuthoringController" tests`); nếu không có test controller thì kiểm bằng test tích hợp ở Task 7.

**Interfaces:**
- Consumes: `CreatorManualListeningService` (Task 2); cách lấy user id của controller hiện có.
- Produces: `GET /api/v1/creator/stories/{storyId}/manual/listening` → `ApiResponse<ManualListeningStatusDto>`; `POST /api/v1/creator/stories/{storyId}/manual/listening/{type}` → cùng kiểu, `[EnableRateLimiting(RateLimitPolicies.Ai)]`; `type` không hợp lệ → 400.

- [ ] **Step 1:** Thêm hai action, mẫu theo `confirm-content` ở cùng controller; parse `type` bằng `Enum.TryParse<ListeningInteractionType>(type, true, out var t)` và `Enum.IsDefined`, sai thì `BadRequestException("LISTENING_TYPE_INVALID")`.
- [ ] **Step 2:** `dotnet build --configuration Release` (Debug bị khóa DLL khi API đang chạy; dùng Release). Expected: build sạch.
- [ ] **Step 3:** Chạy test controller nếu có, nếu không thì ghi chú sẽ kiểm ở Task 7.

---

### Task 4: Chặn xác nhận nội dung khi thiếu tương tác, và đòi media tương tác (backend)

**Việc này làm gì (nói dễ hiểu):**
Không được để một truyện nghe/kết hợp đi tiếp tới bước tạo audio, ảnh và gửi duyệt khi bộ tương tác chưa đủ. Task này bắt buộc bộ tương tác của đúng phiên bản nội dung hiện tại phải đủ và hợp lệ trước khi xác nhận, và để kiểm tra "media đã sẵn sàng" tính cả tương tác của truyện tự viết như truyện AI.

**Cần thêm / còn thiếu:**
- Đã có: `CreatorManualMediaService.ConfirmAsync/Validate`, job media đã tự đọc mọi `ListeningInteraction` của version, `MediaReadinessService.MissingListeningMediaAsync`.
- Cần thêm: trong `Validate` (hoặc ngay trước giao dịch) kiểm bộ tương tác đủ; mở điều kiện ở `MediaReadinessService` cho `Source: Manual, Scope: Creator` có `ListeningTargetAge`.
- Còn thiếu / ngoài phạm vi: nếu Creator sửa nội dung sau khi sinh tương tác thì version mới chưa có tương tác (vì gắn theo `StoryVersionId`) → phải sinh lại; giao diện báo rõ (Task 6).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/CreatorAuthoring/Services/CreatorManualMediaService.cs` (~dòng 43, 139–149)
- Modify: `src/Core/StoryPlatform.Application/Features/MediaGeneration/Services/MediaReadinessService.cs:71`
- Test: `tests/StoryPlatform.UnitTests/CreatorManualMediaPersistenceTests.cs` hoặc file test của `CreatorManualMediaService` (tìm bằng Grep); test của `MediaReadinessService`.

**Interfaces:**
- Consumes: `CreatorManualListeningService.GetStatusAsync` (Task 2) hoặc kiểm trực tiếp bằng `ListeningInteractionGenerator.InspectAsync`.
- Produces: mã lỗi `MANUAL_LISTENING_REQUIRED` (409) khi truyện nghe/kết hợp có tuổi mà bộ tương tác của version hiện tại chưa đủ; truyện chỉ đọc hoặc không có tuổi giữ nguyên.

- [ ] **Step 1: Viết test lỗi**

```csharp
[Fact] public async Task Confirm_ListeningStoryWithoutInteractions_IsRejected() { /* ConflictException MANUAL_LISTENING_REQUIRED, không tạo job */ }
[Fact] public async Task Confirm_ReadingStory_StillWorksWithoutInteractions() { /* hành vi cũ */ }
[Fact] public async Task Confirm_ListeningStoryWithCompleteSet_CreatesMediaJob() { /* seed đủ 5 loại hợp lệ của tuổi 7 */ }
[Fact] public async Task Readiness_RequiresListeningMediaForCreatorManualStory() { /* thiếu audio/ảnh tương tác → MissingListeningMedia khác rỗng */ }
```

- [ ] **Step 2:** Chạy, thấy FAIL: `dotnet test tests/StoryPlatform.UnitTests --configuration Release --filter "FullyQualifiedName~Confirm_|FullyQualifiedName~Readiness_"`.
- [ ] **Step 3:** Trong `ConfirmAsync`, sau `Validate(story, version)` (cả lần đầu và lần trong giao dịch): nếu `story.ExperienceMode != "reading" && story.ListeningTargetAge.HasValue` thì gọi kiểm đủ bộ; nếu chưa đủ ném `new ConflictException("MANUAL_LISTENING_REQUIRED")`. Cần thêm `CreatorManualListeningService` (hoặc một hàm tĩnh dùng chung) vào constructor của `CreatorManualMediaService` và cập nhật chỗ khởi tạo trong DI/test.
- [ ] **Step 4:** Ở `MediaReadinessService.MissingListeningMediaAsync`, đổi điều kiện:

```csharp
var eligible = story is { Source: StorySource.Ai, OutputMode: StoryOutputMode.Learning } ||
               story is { Source: StorySource.Manual, Scope: StoryScope.Creator, ListeningTargetAge: not null };
var ages = eligible && ListeningInteractionGenerator.HasPlan(version?.Content, ListeningInteractionGenerator.ToAgeBand(story!.AgeBand))
    ? ListeningAgeSets.RequiredAgesFor(ListeningInteractionGenerator.ToAgeBand(story.AgeBand), story.ListeningTargetAge).ToList() : [];
```

- [ ] **Step 5:** Chạy lại test ở Step 2, rồi toàn bộ `dotnet test tests/StoryPlatform.UnitTests --configuration Release`. Lưu ý trước khi bắt đầu: test `CreatorManualMediaPersistenceTests.MediaApprovalPersistsAtomicallyOrRollsBackOnCommitFailure(failCommit: False)` đang lỗi `NullReferenceException` từ `MediaGenerationService.ListeningMedia.cs:13` (thay đổi chưa commit của người dùng, không thuộc plan này); ghi nhận trạng thái trước/sau để không nhầm là do task này.

---

### Task 5: Đường duyệt công khai thấy được tương tác (kiểm chứng)

**Việc này làm gì (nói dễ hiểu):**
Mọi tương tác phải được người duyệt xem trước khi tới bé. Truyện AI được duyệt ở màn "ContentReview"; truyện Creator tự viết thì đi qua duyệt công khai. Task này xác nhận chắc chắn rằng tương tác của truyện tự viết xuất hiện đủ trong duyệt công khai, nếu thiếu thì bổ sung.

**Cần thêm / còn thiếu:**
- Đã có: `PublicVersionSnapshot`, `PublicStoryReviewService`, `PublicReviewRequirements` đều có nhắc tới tương tác (đã thấy bằng Grep); `StoryReviewService.Listening` chỉ dùng cho truyện AI chế độ Learning.
- Cần thêm: một test đảm bảo snapshot/yêu cầu duyệt công khai của truyện Creator tự viết có tuổi liệt kê đủ tương tác của đúng tuổi; chỉnh code nếu test cho thấy thiếu (ví dụ điều kiện chỉ nhận `Source == Ai`).
- Còn thiếu / ngoài phạm vi: giao diện moderator mới (dùng lại `ListeningItemDetails` có sẵn).

**Files:**
- Read/Modify nếu cần: `src/Core/StoryPlatform.Application/Features/Moderation/PublicVersionSnapshot.cs`, `PublicReviewRequirements.cs`, `Services/PublicStoryReviewService.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/Moderation/PublicVersionSnapshotTests.cs`

**Interfaces:**
- Consumes: bộ tương tác sinh ở Task 2 (`ListeningInteraction` có `TargetAge` và `ParentStoryPackageId == null`).
- Produces: bảo đảm duyệt công khai thấy tương tác của truyện Creator tự viết.

- [ ] **Step 1:** Đọc các file trên, tìm mọi điều kiện lọc theo `Source`/`OutputMode`/`ListeningTargetAge` liên quan tương tác (`Grep "Listening" ` trong thư mục `Features/Moderation`).
- [ ] **Step 2:** Viết test: truyện Creator `Source=Manual`, `ListeningTargetAge=7` + 5 tương tác tuổi 7 → snapshot công khai chứa đủ 5; tương tác tuổi khác không lọt vào.
- [ ] **Step 3:** Chạy: `dotnet test tests/StoryPlatform.UnitTests --configuration Release --filter "FullyQualifiedName~PublicVersionSnapshot"`. Nếu FAIL, sửa điều kiện lọc tối thiểu (không đổi hành vi truyện AI) rồi chạy lại tới khi PASS.

---

### Task 6: Giao diện chọn tuổi khi tạo truyện tự viết (frontend)

**Việc này làm gì (nói dễ hiểu):**
Trên màn tạo truyện tự viết, Creator chọn thêm "Độ tuổi" cụ thể (6 đến 10) khi chọn kiểu trải nghiệm nghe hoặc kết hợp, giống ô tuổi vừa thêm ở phần tạo truyện bằng AI.

**Cần thêm / còn thiếu:**
- Đã có: form tạo nháp trong `CreatorStories.tsx` (`blank()`, `MODE_OPTIONS`, `CreateDraftInput`), ô tuổi của `CreatorBrief.tsx`.
- Cần thêm: trường `age` trong `CreateDraftInput`; ô chọn tuổi hiện khi kiểu trải nghiệm khác `reading`, danh sách tuổi theo nhóm 6-8 / 9-10; gửi `age` lên API; hiển thị tuổi ở `CreatorEditor`.
- Còn thiếu / ngoài phạm vi: đổi tuổi sau khi tạo (backend chưa hỗ trợ).

**Files:**
- Modify: `E:\Capstone\AI_Storytelling_Frontend\src\app\types\creator.ts` (`CreateDraftInput`, draft type), `src\app\types\backendContracts.ts`, `src\app\services\creatorService.ts` (hàm tạo nháp), `src\app\features\staff\CreatorStories.tsx`, `src\app\features\staff\CreatorEditor.tsx`
- Test: `src\tests\unit\staff\` (thêm file `creatorStoriesAge.test.tsx` hoặc test gần nhất đang có cho `CreatorStories`)

**Interfaces:**
- Consumes: API tạo nháp có `age` (Task 1).
- Produces: `CreateDraftInput.age?: number`; payload tạo nháp có `age` khi `experienceMode !== 'reading'`.

- [ ] **Step 1:** Viết test: render form với `experienceMode='listening'` → có ô "Độ tuổi" với các tuổi của nhóm đang chọn; với `reading` → không có ô tuổi; payload gửi đi có `age` đúng.
- [ ] **Step 2:** Chạy `npx vitest run tests/unit/staff` trong thư mục `Frontend\src`; Expected: FAIL.
- [ ] **Step 3:** Cài đặt; tuổi mặc định là tuổi đầu của nhóm, đổi nhóm tuổi thì reset về tuổi đầu của nhóm mới.
- [ ] **Step 4:** Chạy `npx tsc --noEmit` và `npx vitest run tests/unit/staff`; Expected: sạch và PASS.

---

### Task 7: Khối "Tương tác lúc nghe" trong trình soạn trước khi xác nhận (frontend)

**Việc này làm gì (nói dễ hiểu):**
Sau khi Creator viết xong nội dung và trước khi bấm xác nhận, giao diện hiện danh sách các loại tương tác cần có cho tuổi đã chọn, mỗi loại có trạng thái "chưa/đã sinh" và nút sinh; có nút "Sinh tất cả" chạy lần lượt từng loại và hiển thị tiến trình. Nút xác nhận nội dung bị khóa tới khi đủ bộ. Nếu Creator sửa nội dung thì báo cần sinh lại.

**Cần thêm / còn thiếu:**
- Đã có: nút xác nhận qua `creatorInputService`/`confirmManual`, hiển thị lỗi `message` của API.
- Cần thêm: hàm gọi hai endpoint mới; component hiển thị danh sách loại + tiến trình; khóa nút xác nhận khi `complete=false` với truyện nghe/kết hợp; thông báo tiếng Việt cho `MANUAL_LISTENING_REQUIRED`, `LISTENING_PLAN_INFEASIBLE` ("truyện quá ngắn để tạo tương tác").
- Còn thiếu / ngoài phạm vi: tự sinh lại khi nội dung đổi (người dùng bấm sinh lại).

**Files:**
- Modify: `E:\Capstone\AI_Storytelling_Frontend\src\app\services\creatorService.ts` (hoặc `creatorPublicationService.ts`, theo nơi đang chứa `confirmManual`), `src\app\types\backendContracts.ts`
- Modify: `src\app\features\staff\CreatorEditor.tsx` (có thể tách thành `CreatorListeningPanel.tsx` cùng thư mục nếu file vượt cỡ hợp lý; nếu tách phải nêu đường dẫn khi tạo)
- Test: `src\tests\unit\staff\`

**Interfaces:**
- Consumes: `GET/POST /creator/stories/{id}/manual/listening[/{type}]` (Task 3) → `{ storyId, versionId, age, types: [{type, done}], complete }`.
- Produces: `creatorService.listeningStatus(storyId)` và `creatorService.generateListening(storyId, type)`.

- [ ] **Step 1:** Viết test cho component: `complete=false` → nút xác nhận bị khóa và có lý do; `complete=true` → mở khóa; "Sinh tất cả" gọi lần lượt các loại chưa xong theo thứ tự và dừng ở lỗi đầu tiên.
- [ ] **Step 2:** Chạy `npx vitest run tests/unit/staff`; Expected: FAIL.
- [ ] **Step 3:** Cài đặt component và nối vào `CreatorEditor`; chỉ hiện với truyện `experienceMode !== 'reading'` và có `age`.
- [ ] **Step 4:** Chạy `npx tsc --noEmit` và toàn bộ `npx vitest run`; Expected: sạch; ghi lại test lỗi sẵn từ trước (`tests/unit/services/coreCompletion.test.ts`) để không nhầm.

---

### Task 8: Tài liệu API và kiểm tra tổng

**Việc này làm gì (nói dễ hiểu):**
Ghi lại cách dùng các API mới để người test và frontend biết gọi, rồi chạy toàn bộ test và thử một vòng thật trên trình duyệt để chắc chắn luồng "tạo truyện tự viết → sinh tương tác → xác nhận" chạy được.

**Cần thêm / còn thiếu:**
- Đã có: `docs/CREATOR_AI_GENERATION_API_GUIDE.md` (luồng AI), `docs/api/_template-api-test-guide.html` (mẫu trang test API bắt buộc theo CLAUDE.md mục 13).
- Cần thêm: mô tả `age` ở tạo nháp tự viết và hai endpoint mới. Nếu muốn trang test HTML riêng, dựng từ template (một file mới trong `docs/api/`, cần người dùng duyệt đường dẫn trước khi tạo).
- Còn thiếu / ngoài phạm vi: tài liệu tiếng Anh.

**Files:**
- Modify: tài liệu API tự viết của Creator (tìm bằng `Grep "manual/confirm-content" docs`); nếu chưa có, thêm một mục ngắn vào `docs/CREATOR_AI_GENERATION_API_GUIDE.md`.

- [ ] **Step 1:** Cập nhật tài liệu như trên.
- [ ] **Step 2:** `dotnet test tests/StoryPlatform.UnitTests --configuration Release` và `dotnet test tests/StoryPlatform.IntegrationTests --configuration Release --filter "FullyQualifiedName~Creator|FullyQualifiedName~Listening"` (nếu project test tích hợp đúng tên). Expected: chỉ còn các lỗi có sẵn từ trước đã ghi ở Task 4.
- [ ] **Step 3:** Mở app (backend mới + frontend), đăng nhập Creator, tạo truyện nghe tuổi 7, lưu nội dung đủ dài, sinh đủ tương tác, xác nhận; kiểm không lỗi console và media job có tương tác. Báo rõ nếu không chạy được thật vì thiếu khóa AI/TTS.
- [ ] **Step 4:** `git status` và `git diff` để rà đúng danh sách file đã nêu; báo cáo cuối theo mẫu Created/Modified/Deleted/Tests/Notes của CLAUDE.md.

---

## Self-Review

- **Phủ yêu cầu:** chọn tuổi cho Creator tự viết (Task 1, 6); sinh tương tác theo tuổi (Task 2, 3); chặn xác nhận khi thiếu và media tương tác (Task 4); human approval vẫn qua duyệt công khai (Task 5); giao diện sinh/khóa nút (Task 7); tài liệu/kiểm tra (Task 8).
- **Điểm chưa chắc, phải xử lý trong lúc làm (đã gắn vào task):** (1) Task 5 có thể phải sửa điều kiện lọc của duyệt công khai; (2) Task 4 thêm phụ thuộc vào constructor `CreatorManualMediaService` nên phải sửa chỗ khởi tạo trong DI và test; (3) tên file/lớp test hiện có cần tìm bằng Grep như đã ghi; (4) cách dựng AI giả cho test Task 2 lấy theo `ListeningInteractionGeneratorTests.cs`.
- **Nhất quán tên:** `Age`, `ListeningTargetAge`, `CreatorManualListeningService`, `ManualListeningStatusDto`, `MANUAL_AGE_REQUIRED`, `MANUAL_LISTENING_REQUIRED`, `MANUAL_LISTENING_NOT_ENABLED` dùng giống nhau ở mọi task.
- **Rủi ro đã nêu:** mỗi lần sinh tương tác dùng AI thật (tốn lượt AI Creator, dùng `HoldStoryCreditOnceAsync` nên chỉ giữ một lượt cho cả truyện); không có worker nên mỗi request chờ khoảng thời gian của một lần gọi AI; thay đổi nội dung làm mất bộ tương tác của version cũ.
