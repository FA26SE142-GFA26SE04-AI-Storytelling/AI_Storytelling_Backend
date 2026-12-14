# Hội thoại cho gói truyện gia đình — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Bé đọc gói truyện gia đình được nói chuyện với người kể, chỉ bằng gói hội thoại phụ huynh đã xác nhận, và chỉ khi gói của bé có thành phần "Hội thoại với người kể".

**Architecture:** Dùng lại gói hội thoại theo phiên bản truyện (`StorytellingPackageService`). Gói của bé thêm cờ `Conversation` (ComponentsJson) và ghi `StorytellingRevision` vào manifest lúc xác nhận. Core so revision này với gói hội thoại đã xác nhận trước khi bật hội thoại.

**Tech Stack:** .NET 8 / EF Core (backend), Next.js + React + Vitest (frontend).

**Spec:** `AI_Storytelling_Backend/docs/superpowers/specs/2026-12-09-family-package-conversation-design.md`

## Global Constraints
- Không migration: trường mới nằm trong `ComponentsJson` và `ManifestJson` (JSON có sẵn). JSON cũ thiếu trường phải đọc ra `Conversation = false`, `StorytellingRevision = null`.
- Bé chỉ nghe câu đã được phụ huynh xác nhận. EP-07 (`ConversationEnabled`, `BedtimeMode`, `VoiceInputMode`) vẫn áp dụng như truyện Creator.
- Không thêm route, không đổi quyền (route storytelling đã mở cho `User`).
- Mã lỗi mới: `PACKAGE_CONVERSATION_REQUIRES_NARRATION` (400) "Cần chọn Giọng đọc trước khi bật Hội thoại với người kể."; `PACKAGE_CONVERSATION_NOT_READY` (409) "Hãy xác nhận gói hội thoại của truyện trước khi chốt gói có hội thoại."
- Frontend: chữ tiếng Việt, `@/app/...`, chỉ màu token, component mới < ~250 dòng, không mock trong `app/`.
- Không bước commit trong kế hoạch.

## Review Focus
1. Gói gia đình cũ (manifest không có `StorytellingRevision`) → hội thoại tắt, đọc truyện vẫn bình thường (không 500 khi parse). Test ở Task 3.
2. Truyện tự viết sửa chữ → phiên bản mới, gói hội thoại cũ không còn là bản đã xác nhận của phiên bản mới → bé không có hội thoại. Test ở Task 3 (revision khác/không có approved).
3. Phụ huynh tắt "Giọng đọc" khi "Hội thoại" đang bật → frontend tắt luôn Hội thoại, backend vẫn chặn 400. Test ở Task 1 và Task 4.
4. Gói có `Conversation` nhưng gói hội thoại chưa xác nhận → trạng thái `conversation = Pending`, nút "Chốt gói" không hiện; gọi thẳng API vẫn 409. Test ở Task 2 và Task 4.
5. Bé gửi lượt `STORYTELLER` khi gói gia đình đúng revision nhưng phụ huynh bật trước giờ ngủ → vẫn `STORYTELLING_CUE_UNAVAILABLE` (EP-07). Test ở Task 3.

---

### Task 1: Thành phần `Conversation` và quy tắc cần Giọng đọc

**Việc này làm gì (nói dễ hiểu):**
Gói truyện của mỗi bé có thêm một lựa chọn "Hội thoại với người kể". Hội thoại chỉ chạy khi có giọng kể, nên nếu phụ huynh bật hội thoại mà tắt giọng đọc thì hệ thống từ chối và giải thích lý do. Gói cũ không có lựa chọn này, được coi là không có hội thoại.

**Cần thêm / còn thiếu:**
- Đã có: `ParentPackageComponents` lưu trong `ComponentsJson`; `CreateAsync`/`ReviseAsync`; `UserFacingMessages`.
- Cần thêm: trường `Conversation`; kiểm `Conversation && !Narration` → 400 ở tạo và chọn lại thành phần; câu thông báo tiếng Việt.
- Còn thiếu / ngoài phạm vi: kiểm gói hội thoại đã xác nhận để ở lúc chốt gói (Task 2).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ParentAuthoring/ParentStoryPackageDtos.cs:8-9`
- Modify: `src/Core/StoryPlatform.Application/Features/ParentAuthoring/ParentStoryPackageService.cs` (`CreateAsync`, `ReviseAsync`)
- Modify: `src/Core/StoryPlatform.Application/Common/Exceptions/UserFacingMessages.cs` (cạnh `PACKAGE_COMPONENT_INVALID`)
- Test: `tests/StoryPlatform.UnitTests/ParentStoryPackageTests.Media.cs` (hoặc file test gói gia đình đang có cùng fixture)

**Interfaces:**
- Produces: `ParentPackageComponents(bool Vocabulary=false, bool Quiz=false, bool Listening=false, bool Images=false, bool Narration=false, bool Conversation=false)`; `private static void EnsureConversationNeedsNarration(ParentPackageComponents c)` trong `ParentStoryPackageService`.

- [ ] **Step 1: Viết test lỗi**
  - `OldComponentsJson_ReadsConversationFalse`: deserialize `{"vocabulary":true,"narration":true}` bằng `ParentPackageContext.Json` → `Conversation == false`.
  - `Create_ConversationWithoutNarration_Returns400`: `CreateAsync` với `Components = new(Conversation: true, Narration: false)` → `BadRequestException` có code `PACKAGE_CONVERSATION_REQUIRES_NARRATION`, không thêm `ParentStoryPackage`.
  - `Revise_ConversationWithoutNarration_Returns400`: tương tự với `ReviseAsync`.
  - `Create_ConversationWithNarration_StoresComponent`: `ComponentsJson` của gói tạo ra có `"conversation":true`.
- [ ] **Step 2: Chạy** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Conversation"` → FAIL (thiếu tham số `Conversation`).
- [ ] **Step 3: Cài đặt** thêm trường, `EnsureConversationNeedsNarration` gọi trước `AddPackage` trong cả hai lệnh (với `CreateAsync`: kiểm mọi recipient trước khi thêm gói nào), thêm câu thông báo vào `UserFacingMessages`.
- [ ] **Step 4: Chạy lại** cùng lệnh → PASS.

---

### Task 2: Chốt gói ghi bản hội thoại đã xác nhận; trạng thái `conversation`

**Việc này làm gì (nói dễ hiểu):**
Khi phụ huynh chốt gói có hội thoại, hệ thống ghi lại đúng bản hội thoại phụ huynh đã nghe và xác nhận cho truyện. Chưa xác nhận bản nào thì không cho chốt. Màn hình gói hiện thêm dòng trạng thái "Hội thoại". Với truyện tự viết chưa chia cảnh, hệ thống tự chia cảnh trước khi tạo gói hội thoại.

**Cần thêm / còn thiếu:**
- Đã có: `ConfirmAsync`, `BuildManifestAsync`, `GetAsync` (ComponentStatus), `IStorytellingPackageService.LoadApprovedForVersionAsync`, `ParentStoryPackageLayout.EnsureAsync`.
- Cần thêm: `ParentPackageManifest.StorytellingRevision`; phụ thuộc tuỳ chọn `IStorytellingPackageService?` trong `ParentStoryPackageService`; 409 `PACKAGE_CONVERSATION_NOT_READY`; khoá `conversation` trong ComponentStatus; tự chia cảnh cho truyện tự viết trong `StorytellingPackageService.GenerateAsync`.
- Còn thiếu / ngoài phạm vi: kiểm lại revision trong `ParentStoryPackageReader.ValidateManifestAsync` — **bỏ** (quyết định khi lập kế hoạch: hàm này là static chỉ có `IUnitOfWork`; Core ở Task 3 đã so revision với bản xác nhận mỗi lần đọc/nói, và gói hội thoại đã xác nhận không sửa được).

**Files:**
- Modify: `.../ParentAuthoring/ParentStoryPackageDtos.cs:73-77` (manifest)
- Modify: `.../ParentAuthoring/ParentStoryPackageService.cs` (ctor, `GetAsync`)
- Modify: `.../ParentAuthoring/ParentStoryPackageService.Delivery.cs` (`ConfirmAsync`)
- Modify: `.../MediaGeneration/Services/StorytellingPackageService.cs` (ctor, `GenerateAsync` dòng 86-90)
- Modify: `UserFacingMessages.cs`
- Test: file test gói gia đình như Task 1; `tests/StoryPlatform.UnitTests/**/StorytellingPackageServiceTests*.cs`

**Interfaces:**
- Consumes: `ParentPackageComponents.Conversation` (Task 1).
- Produces: `ParentPackageManifest(..., int[] MediaAssetIds, int? StorytellingRevision = null)` với `public bool AllowsConversation(int? approvedRevision) => StorytellingRevision is int r && r == approvedRevision;`. Ctor `ParentStoryPackageService(..., IAccountAiActivityService? aiActivity = null, IStorytellingPackageService? storytelling = null)`. Ctor `StorytellingPackageService(..., IStorytellingResponseAuthor? responseAuthor = null, IStorySegmentService? segments = null)`.

- [ ] **Step 1: Viết test lỗi**
  - `Confirm_WithConversation_NoApprovedPackage_Returns409`: stub `IStorytellingPackageService.LoadApprovedForVersionAsync` trả `null` → `ConflictException` `PACKAGE_CONVERSATION_NOT_READY`, gói vẫn `Review`.
  - `Confirm_WithConversation_PinsApprovedRevision`: stub trả state `PackageRevision = 3` → `ManifestJson` deserialize ra `StorytellingRevision == 3`, status `Confirmed`.
  - `Confirm_WithoutConversation_LeavesRevisionNull`.
  - `Get_ConversationStatus`: không chọn → `"NotRequested"`; chọn + approved null → `"Pending"`; chọn + approved → `"Completed"`.
  - `Manifest_AllowsConversation`: `(null, 3) → false`, `(3, 3) → true`, `(3, 4) → false`, `(3, null) → false`.
  - `Generate_ParentEditorStoryWithoutScenes_CreatesScenes` (StorytellingPackageService): truyện tự viết (`Scope Parent`, `Source Manual`, có `CreateOperationId`), trạng thái `Ready`, chưa có `StoryScene` → sau `GenerateAsync` có cảnh và gói có mục; truyện Creator chưa có cảnh vẫn 409 `STORYTELLING_SCENES_NOT_READY`.
- [ ] **Step 2: Chạy** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Conversation|FullyQualifiedName~StorytellingPackage"` → FAIL.
- [ ] **Step 3: Cài đặt**
  - `ConfirmAsync`: sau `BuildManifestAsync`, nếu `Components(p).Conversation` thì `approved = await _storytelling?.LoadApprovedForVersionAsync(p.StoryId, p.StoryVersionId, ct)`; null → 409; ngược lại `manifest = manifest with { StorytellingRevision = approved.PackageRevision }`.
  - `GetAsync`: khoá `["conversation"]` như trên (chỉ gọi loader khi `c.Conversation`).
  - `StorytellingPackageService.GenerateAsync`: khi `scenes.Length == 0` và `ParentStoryContext.IsEditorStory(story)` và `_segments is not null` → `scenes = (await ParentStoryPackageLayout.EnsureAsync(_unitOfWork, version, _segments, ct)).OrderBy(x => x.SceneIndex).ToArray()`; vẫn rỗng thì 409 như cũ.
  - Kiểm DI: `ParentStoryPackageService` và `StorytellingPackageService` đăng ký sao cho tham số mới được resolve (xem file đăng ký DI của Application/Api); nếu đăng ký bằng factory thì truyền thêm.
- [ ] **Step 4: Chạy lại** → PASS.

---

### Task 3: Core bật hội thoại cho gói gia đình đúng bản

**Việc này làm gì (nói dễ hiểu):**
Khi bé mở truyện gia đình, hệ thống chỉ bật hội thoại nếu gói của bé có thành phần hội thoại và bản ghi trong gói đúng với bản phụ huynh đã xác nhận. Khi bé nói hay bấm hỏi, hệ thống kiểm lại đúng điều kiện đó. Mọi cài đặt EP-07 vẫn áp dụng.

**Cần thêm / còn thiếu:**
- Đã có: `ChildReadingService.GetContentAsync` (dòng ~450) và `ChildStorytellingService.ProcessAsync` (dòng ~190) đang chặn mọi gói gia đình; `ChildListeningCatalog.ManifestOf`.
- Cần thêm: thay chặn cứng bằng `manifest.AllowsConversation(approved?.PackageRevision)`.
- Còn thiếu / ngoài phạm vi: giao diện bé không đổi (đã đọc cờ hội thoại từ nội dung).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildReadingService.cs:450-454`
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildStorytellingService.cs:190-203`
- Test: `tests/StoryPlatform.UnitTests/**/ChildReadingServiceTests*.cs`, `**/ChildStorytellingServiceTests*.cs`

**Interfaces:**
- Consumes: `ParentPackageManifest.AllowsConversation(int?)` (Task 2).

- [ ] **Step 1: Viết test lỗi** (dùng fixture gói gia đình đã có trong các file test này, nếu chưa có thì dựng `ParentStoryPackage` Confirmed + grant như `ParentStoryPackageReader.AuthorizeAsync` cần)
  - `Content_FamilyPackage_PinnedRevisionMatches_ConversationOn`: manifest `StorytellingRevision = approved.PackageRevision` → nội dung có hội thoại bật và cue như truyện Creator.
  - `Content_FamilyPackage_OldManifest_ConversationOff`: manifest JSON không có `storytellingRevision` → hội thoại tắt, không ném lỗi.
  - `Content_FamilyPackage_RevisionMismatch_ConversationOff`.
  - `Interact_FamilyPackage_PinnedRevision_Processes`: lượt CHILD với `packageRevision` khớp → trả phản hồi.
  - `Interact_FamilyPackage_NoConversation_Forbidden` và `Interact_FamilyPackage_RevisionMismatch_Forbidden` → `ForbiddenException(StorytellingConversationOptions.DisabledMessage)`.
  - `Interact_FamilyPackage_Bedtime_StorytellerCueUnavailable` → 409 `STORYTELLING_CUE_UNAVAILABLE`.
- [ ] **Step 2: Chạy** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~FamilyPackage"` → FAIL.
- [ ] **Step 3: Cài đặt**
  - `ChildReadingService`: `conversationOn = enabled && settings.ConversationEnabled`; nạp `approved`; nếu `parentPackage is not null && !manifest!.AllowsConversation(approved?.PackageRevision)` thì `conversationOn = false; approved = null`.
  - `ChildStorytellingService.ProcessAsync`: bỏ dòng 191; sau khi nạp `approvedPackage`, nếu `parentPackage is not null && !manifest!.AllowsConversation(approvedPackage?.PackageRevision)` → `ForbiddenException(DisabledMessage)` (đặt trước kiểm `STALE_STORYTELLING_PACKAGE`).
- [ ] **Step 4: Chạy lại** → PASS; rồi chạy cả `dotnet test tests/StoryPlatform.UnitTests` → toàn bộ PASS (kể cả snapshot quyền, không đổi).

---

### Task 4: Giao diện phụ huynh

**Việc này làm gì (nói dễ hiểu):**
Trong màn gói gia đình, phụ huynh thấy mục "Hội thoại với người kể" để tạo, sửa, nghe thử và xác nhận câu hội thoại cho truyện. Khi chọn thành phần cho bé có thêm ô "Hội thoại với người kể", chỉ bật được khi có "Giọng đọc", và tự bật sẵn nếu truyện đã có gói hội thoại được xác nhận. Gói nào đang chờ gói hội thoại thì hiện dòng "Hội thoại: đang chờ" và chưa chốt được.

**Cần thêm / còn thiếu:**
- Đã có: `StorytellingMediaReview` (Studio/Creator), `PartPicker`, `DEFAULT_PACKAGE_PARTS`, `componentsEqual`, `STATUS_GROUP`.
- Cần thêm: `conversation` trong `PackageComponents`; hàm `togglePart`; prop `onConfirmedChange` cho `StorytellingMediaReview`; component `FamilyConversationSection`; nhóm trạng thái `conversation`.
- Còn thiếu / ngoài phạm vi: smoke Edge cho màn gói gia đình chưa có sẵn trong `core-flows.mjs`; dùng test component (Vitest) thay vì dựng mới cả luồng gói gia đình trong smoke. Màn đọc của bé không đổi.

**Files:**
- Modify: `AI_Storytelling_Frontend/src/app/services/parentPackageService.ts:8`
- Modify: `AI_Storytelling_Frontend/src/app/features/authoring/packageReselect.ts`
- Modify: `AI_Storytelling_Frontend/src/app/features/authoring/PackageReselectForm.tsx` (`PARTS`, `PartPicker`)
- Modify: `AI_Storytelling_Frontend/src/app/features/studio/StorytellingMediaReview.tsx` (prop tuỳ chọn)
- Modify: `AI_Storytelling_Frontend/src/app/features/authoring/FamilyPackages.tsx` (STATUS_GROUP, gắn section, mặc định khi chọn bé)
- Create: `AI_Storytelling_Frontend/src/app/features/authoring/FamilyConversationSection.tsx` — vỏ ngoài: tiêu đề `.sec-h` "Hội thoại với người kể", một dòng giải thích "Câu người kể hỏi và trả lời bé. Bạn nghe thử và xác nhận một lần cho truyện này.", rồi `StorytellingMediaReview`.
- Test: `src/tests/unit/features/authoring/packageReselect.test.ts`, `src/tests/unit/features/authoring/FamilyConversation.test.tsx` (mới)

**Interfaces:**
- Produces: `PackageComponents { …; conversation: boolean }`; `export function togglePart(value: PackageComponents, key: keyof PackageComponents): PackageComponents`; `export function defaultPackageParts(conversationReady: boolean): PackageComponents`; `StorytellingMediaReview({ storyId, disabled, onConfirmedChange?: (confirmed: boolean) => void })`; `FamilyConversationSection({ storyId, disabled, onConfirmedChange })`.

- [ ] **Step 1: Viết test lỗi**
  - `togglePart`: tắt `narration` khi `conversation` bật → cả hai false; bật `conversation` khi `narration` false → không đổi.
  - `defaultPackageParts(true).conversation === true`, `defaultPackageParts(false).conversation === false`, các phần còn lại bằng `DEFAULT_PACKAGE_PARTS`.
  - `componentsEqual` phân biệt khác `conversation`.
  - `FamilyConversation.test.tsx`: render `PartPicker` với `narration: false` → nút "Hội thoại với người kể" `disabled`; render `FamilyConversationSection` với service `aiStoryCreationService.getStorytellingPackage` bị stub (chỉ trong test) trả `isConfirmed: true` → `onConfirmedChange(true)` được gọi.
- [ ] **Step 2: Chạy** `npx vitest run tests/unit/features/authoring` → FAIL.
- [ ] **Step 3: Cài đặt**
  - `PARTS` thêm `{ key: 'conversation', label: 'Hội thoại với người kể' }`; `PartPicker` dùng `togglePart`, nút conversation `disabled` khi `!value.narration`.
  - `StorytellingMediaReview`: gọi `onConfirmedChange?.(!!pack?.isConfirmed)` khi `pack` đổi.
  - `FamilyPackages`: state `conversationReady`; render `FamilyConversationSection` khi nội dung đã chốt (cùng điều kiện đang dùng cho phần tạo gói), trước danh sách gói; thay `{ ...DEFAULT_PACKAGE_PARTS }` (dòng ~351, ~369) bằng `defaultPackageParts(conversationReady)`; `STATUS_GROUP` thêm `{ key: 'conversation', label: 'Hội thoại' }`. Khi gói có `componentStatus.conversation === 'Pending'` hiện dòng "Hãy xác nhận gói hội thoại ở mục Hội thoại với người kể để chốt gói này."
- [ ] **Step 4: Chạy** `npx vitest run tests` → toàn bộ PASS; `npx tsc --noEmit -p .` sạch; `npx eslint app/features/authoring app/features/studio/StorytellingMediaReview.tsx app/services/parentPackageService.ts` sạch.

---

### Task 5: Kiểm tra cuối

**Việc này làm gì (nói dễ hiểu):**
Chạy toàn bộ kiểm thử hai repo và xem thử màn gói gia đình trên trình duyệt để chắc không hỏng chỗ khác.

**Cần thêm / còn thiếu:**
- Đã có: suite backend, Vitest, smoke Edge.
- Cần thêm: không.
- Còn thiếu / ngoài phạm vi: luồng thật bé đọc gói gia đình trên backend thật (cần gói đã duyệt và PIN bé) — báo lại cho người dùng nếu không làm được.

- [ ] **Step 1:** `dotnet test tests/StoryPlatform.UnitTests` → 0 lỗi.
- [ ] **Step 2:** `npx vitest run tests`, `npx tsc --noEmit -p .` → 0 lỗi.
- [ ] **Step 3:** `FRONTEND_SMOKE_URL=http://localhost:3000 node tests/smoke/core-flows.mjs` → tất cả PASS (không hồi quy).
- [ ] **Step 4:** Review toàn nhánh bằng reviewer mới (superpowers:requesting-code-review), xử lý Critical/Important.
