# Bé nói chuyện với người kể khi đọc truyện phụ huynh tự viết — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans (đã chọn chạy trực tiếp, review cuối) to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Bé đọc truyện phụ huynh tự viết (truyện gia đình có gói, và truyện viết cho một bé) trong màn đọc có người kể, dùng đúng gói hội thoại phụ huynh đã xác nhận và tuân theo cài đặt EP-07.

**Architecture:** Không đổi cơ sở dữ liệu, không migration. Truyện gia đình mở phiên đọc bằng `familyConfirmationId` (backend đã hỗ trợ). Truyện viết cho một bé mở phiên đọc bằng `storyId`, có kiểm quyền đọc (`FamilyConfirmation` còn hiệu lực) lúc mở và ở mỗi lần gọi trong phiên. Truyện chỉ có chữ (không có cảnh) trả `409 FAMILY_STORY_TEXT_ONLY` để màn của bé quay về bài đọc tĩnh như hiện nay.

**Tech Stack:** ASP.NET Core / EF Core (xUnit + Moq), Next.js / React / TypeScript (vitest, SSR markup tests), smoke Edge (`tests/smoke/core-flows.mjs`).

**Spec:** `docs/superpowers/specs/2026-12-09-family-package-conversation-design.md` (phần phụ huynh và Core cho gói gia đình) cộng các quyết định của người dùng trong hội thoại ngày 2026-12-09, chép ở Global Constraints. Không có spec riêng cho phần bé; quyết định dưới đây là căn cứ.

## Cách thực hiện: theo từng đợt

- Làm lần lượt Đợt 1 → 2 → 3 → 4. Mỗi đợt kết thúc với test xanh và một báo cáo ngắn; **dừng chờ người dùng đồng ý rồi mới sang đợt sau.**
- Đợt 1 độc lập. Đợt 3 cần Đợt 2 (frontend gọi API mà Đợt 2 mở). Đợt 4 chỉ kiểm tra toàn bộ.
- Trong một đợt, các task làm theo thứ tự; mỗi task theo TDD (test đỏ → code → test xanh).

## Global Constraints

- Không tạo/chạy/sửa migration; giữ nguyên `CK_reading_sessions_parent_package_source`.
- Bé chỉ nghe câu hội thoại phụ huynh đã xác nhận (`LoadApprovedForVersionAsync`); không bỏ qua cài đặt EP-07 (tắt hội thoại, trước giờ ngủ, cách dùng micro).
- Truyện phụ huynh tự viết (`Scope == Parent`) bé đọc **không giới hạn**: không tính vào `WeeklyNewLibraryStories` hay `PlanUsageService` (quyết định người dùng 2026-12-09).
- Truyện phụ huynh viết vẫn **không** hiện ở kệ/tìm kiếm truyện của bé (`ChildRoadmapEligibility`, `ChildStoryBrowseService` giữ nguyên).
- Phụ huynh thu hồi quyền đọc thì phiên đọc đang mở bị từ chối ở lần gọi tiếp theo.
- Tạo file mới chỉ khi task ghi rõ; chuỗi hiển thị tiếng Việt; code tiếng Anh; frontend dùng alias `@/app/...`, không mock trong `app/`.
- Không commit, push, deploy.

## Review Focus

1. Truyện một bé có nhiều phiên bản: quyền đọc trỏ `v1`, phụ huynh đang sửa nháp `v2` (`IsCurrent` = `v2`) → bé vẫn mở được đúng `v1`, không bao giờ thấy `v2` chưa xác nhận.
2. Thu hồi quyền khi bé đang đọc và đang nói chuyện với người kể → `GetContent`, `GetSignal`, `SaveProgress`, `Complete`, `Interact` đều bị từ chối.
3. Phiên đọc truyện một bé không làm tăng số truyện thư viện mới trong tuần, kể cả khi gia đình đã hết lượt.
4. Truyện gia đình/một bé chỉ có chữ → bé vẫn đọc được bằng bài đọc tĩnh, không thấy lỗi hay toast.
6. Truyện bị HardBlock (GrayZone), bỏ vào thùng rác, media chưa xác nhận hoặc phụ huynh đổi consent/context → bé không mở được phiên đọc.
5. Cờ `EnableStorytellingAudio` tắt → phụ huynh không thấy thẻ hội thoại; bé không có lời mời người kể.

---

## Đợt 1 — Phụ huynh: hoàn thiện thẻ hội thoại cho truyện một bé

### Task 1: Backend — hạn mức AI và cờ hội thoại trong tiến độ media

**Việc này làm gì (nói dễ hiểu):** Khi phụ huynh nhờ AI tạo câu hội thoại cho truyện viết cho một bé, hệ thống phải trừ/kiểm lượt AI như khi tạo tranh và giọng đọc. Đồng thời API tiến độ media báo cho màn hình biết có được làm hội thoại hay không (máy chủ đang bật tính năng, truyện đã có cảnh, media đã xong), để màn hình không hiện nút bấm vào là lỗi.

**Cần thêm / còn thiếu:**
- Đã có: `AdmitParentAiAsync` (chỉ cho truyện gia đình); tạo media truyện một bé đã qua `AdmitStoryAsync(... FullCreation ...)` (`ParentAuthoringService.cs:212`); `MediaGenerationProgress`; cờ `EnableStorytellingAudio`.
- Cần thêm: kiểm lượt AI cho mọi truyện phụ huynh viết; trường `StorytellingAvailable` trong tiến độ media.
- Còn thiếu / ngoài phạm vi: không đổi trường `CanPrepareStorytelling` của gói media (nghĩa khác: chỉ `MediaReview` và chưa xác nhận).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/MediaGeneration/Services/StorytellingPackageService.cs` (`AdmitParentAiAsync`)
- Modify: `src/Core/StoryPlatform.Application/Features/MediaGeneration/Models/MediaGenerationModels.cs` (`MediaGenerationProgress`)
- Modify: `src/Core/StoryPlatform.Application/Features/MediaGeneration/Services/MediaGenerationService.cs` (nơi dựng `MediaGenerationProgress`)
- Test: `tests/StoryPlatform.UnitTests/ParentStoryPackageTests.Conversation.cs`, `tests/StoryPlatform.UnitTests/MediaGenerationServiceTests.cs`

**Interfaces:**
- Produces: `MediaGenerationProgress(..., bool StorytellingAvailable = false)` — thêm cuối record, mặc định false để các chỗ dựng cũ không vỡ. JSON: `storytellingAvailable`.

- [ ] **Step 1: Viết test đỏ**
  - `StorytellingGenerate_SingleChildManualStory_GoesThroughAiAdmission`: truyện một bé `Ready` (dùng helper `SingleChildReadyStory`), gọi `GenerateAsync` → `aiActivity.Verify(x => x.AdmitStoryAsync(userId, It.Is<Story>(s => s.Id == story.Id), AiActivityMode.FullCreation, It.IsAny<CancellationToken>()), Times.Once)`.
  - `MediaProgress_StorytellingAvailable_FollowsFlagStatusAndScenes` (theory): (flag on, `Ready`, có cảnh) → true; (flag on, `MediaReview`, có cảnh) → true; (flag off, `Ready`, có cảnh) → false; (flag on, `Ready`, không cảnh) → false; (flag on, `MediaProcessing`, có cảnh) → false.
- [ ] **Step 2: Chạy** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~SingleChildManualStory_GoesThroughAiAdmission|FullyQualifiedName~StorytellingAvailable"` — Expected: FAIL (admission không được gọi; trường chưa có → lỗi biên dịch).
- [ ] **Step 3: Code**: `AdmitParentAiAsync` dùng `ParentStoryContext.IsEditorStory(story)`; trong `GetProgressAsync` dựng `StorytellingAvailable = _options.EnableStorytellingAudio && story.Status is StoryStatus.MediaReview or StoryStatus.Ready && readiness.SceneCount > 0` (hàm này không có biến `scenes`; dùng `readiness.SceneCount` đã có).
- [ ] **Step 4: Chạy lại lệnh Step 2** — Expected: PASS. Sau đó chạy `--filter "FullyQualifiedName~ParentStoryPackage|FullyQualifiedName~MediaGeneration|FullyQualifiedName~Storytelling"` — Expected: PASS.

### Task 2: Frontend — thẻ hội thoại theo cờ và theo trạng thái media

**Việc này làm gì (nói dễ hiểu):** Thẻ "Hội thoại với người kể" ở màn tạo truyện một bé chỉ hiện khi máy chủ báo làm được, và tự ẩn lại nếu media không còn ở trạng thái đã xong (ví dụ phụ huynh tạo lại media).

**Cần thêm / còn thiếu:**
- Đã có: `ParentManualConversation`, `ParentManualMedia` (bước 2 trước), `MediaProgress` với `onReady` (chỉ báo khi xong).
- Cần thêm: `storytellingAvailable` trong kiểu `MediaProgressDto`; callback báo mọi thay đổi tiến độ; điều kiện hiện thẻ mới.
- Còn thiếu / ngoài phạm vi: không đổi Studio/Creator.

**Files:**
- Modify: `src/app/types/aiStory.ts` (`MediaProgressDto`)
- Modify: `src/app/features/studio/MediaProgress.tsx` (prop mới)
- Modify: `src/app/features/authoring/ParentManualMedia.tsx`
- Test: `src/tests/unit/features/authoring/FamilyConversation.test.tsx`

**Interfaces:**
- Consumes: `storytellingAvailable` (Task 1).
- Produces: `MediaProgress` prop `onProgress?: (progress: MediaProgressDto | null) => void` — gọi mỗi khi `current` đổi. Hàm thuần `export function manualConversationVisible(active: boolean, progress: MediaProgressDto | null): boolean` trong `ParentManualMedia.tsx` = `active && !!progress?.isReady && !!progress.storytellingAvailable`.

- [ ] **Step 1: Viết test đỏ** `manualConversationVisible`: (true, null) → false; (true, {isReady:true, storytellingAvailable:false}) → false; (true, {isReady:true, storytellingAvailable:true}) → true; (true, {isReady:false, storytellingAvailable:true}) → false; (false, {isReady:true, storytellingAvailable:true}) → false. Hàm thuần `nextManualProgress(prev, incoming)` trả `incoming ?? prev`.
- [ ] **Step 2: Chạy** `npx vitest run tests/unit/features/authoring/FamilyConversation.test.tsx` (trong `src`) — Expected: FAIL (hàm chưa có).
- [ ] **Step 3: Code**: thêm kiểu, prop `onProgress`, `ParentManualMedia` giữ `progress` từ `onProgress` (thay `ready` + `onReady`) và dùng `manualConversationVisible`. Khi `onProgress(null)` (đang tải lại, `current` tạm null) **giữ nguyên** giá trị cũ, chỉ cập nhật khi có tiến độ mới, để bấm "Tải lại" không gỡ `StorytellingMediaReview` và mất câu phụ huynh đang sửa dở. Thêm ca test: `nextManualProgress(prev, null) === prev`.
- [ ] **Step 4: Chạy** `npx vitest run tests`, `npx tsc --noEmit -p .`, `npx eslint` trên các file đã sửa — Expected: tất cả PASS / sạch.

---

## Đợt 2 — Backend: mở phiên đọc cho truyện phụ huynh viết

### Task 3: Kiểm quyền đọc truyện một bé dùng chung

**Việc này làm gì (nói dễ hiểu):** Gom một chỗ duy nhất trả lời câu hỏi "bé này còn được đọc truyện một bé này, đúng phiên bản này không?": quyền đọc phụ huynh cấp chưa bị thu hồi, phụ huynh cấp quyền còn hoạt động và còn quản lý bé. Chỗ đọc bài tĩnh hiện tại và phiên đọc mới cùng dùng nó.

**Cần thêm / còn thiếu:**
- Đã có: chuỗi kiểm trong `ParentAuthoringService.ReadChildPackageAsync` (dòng 288–306): grant `FamilyConfirmation`, đúng bé, `_policy.AuthorizeAsync(grant.ActorUserId, story)`, `_guard.EnsureOwnerAsync`, issuer Active và không bị khoá.
- Cần thêm: tách chuỗi đó **cùng** `ValidatePreparationMediaAsync` (dòng 349–363: truyện `Ready`, `MediaPackageConfirmation.IsConfirmed`, khớp `MediaPackageRevision`, gói media đủ, `ParentAssistanceAccessPolicy.ValidateContextAsync`) thành lớp dùng chung; thêm `GrayZoneGate.EnsureCanContinueAsync(uow, story, version, ct)` (như `ParentStoryPackageReader`) và chặn truyện đã vào thùng rác (`story.ArchivedAt != null` hoặc cờ thùng rác đang dùng — kiểm trường thật trong `Story`). Tìm grant **mới nhất còn hiệu lực** theo (bé, truyện), rồi nạp đúng `StoryVersion` theo `grant.StoryVersionId`.
- Còn thiếu / ngoài phạm vi: grant có `ParentStoryPackageId` vẫn đi `ParentStoryPackageReader` như cũ.

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/ParentAuthoring/ParentManualGrantReader.cs` — lý do: `ChildReadingService` và `ChildStorytellingService` cần cùng chuỗi kiểm mà không phụ thuộc cả `ParentAuthoringService`; cùng kiểu với `ParentStoryPackageReader` đang có. Nội dung: một lớp `sealed` với các hàm bên dưới; `ValidatePreparationMediaAsync` chuyển từ `ParentAuthoringService` sang đây.
- Modify: `src/Core/StoryPlatform.Application/Features/ParentAuthoring/ParentAuthoringService.cs` (`ReadChildPackageAsync` gọi lớp mới, hành vi giữ nguyên)
- Test: `tests/StoryPlatform.UnitTests/ParentManualGrantReaderTests.cs` (file test mới)

**Interfaces:**
- Produces:
  - `Task<(ParentStoryOperation Grant, Story Story, StoryVersion Version, ParentPreparationDto Preparation)> AuthorizeAsync(int childId, ParentStoryOperation grant, CancellationToken ct)` — toàn bộ kiểm của `ReadChildPackageAsync` (grant, issuer, policy, owner, preparation, `ValidatePreparationMediaAsync`) + `GrayZoneGate` + thùng rác; version lấy theo `grant.StoryVersionId`. Lỗi giữ đúng mã cũ (`NotFoundException`, `GRANT_ISSUER_INACTIVE`, `MEDIA_PACKAGE_CONFIRMATION_REQUIRED`, …).
  - `Task<ParentStoryOperation?> FindLatestActiveAsync(int childId, int storyId, CancellationToken ct)` — grant `Kind == "FamilyConfirmation"`, `ParentStoryPackageId == null`, `RevokedAt == null`, `!IsDeleted`, đúng bé/truyện, `OrderByDescending(Id)`; null nếu không có.
- Khởi tạo: `new ParentManualGrantReader(IUnitOfWork uow, IChildProfileAccessGuard guard, ParentManualAuthoringPolicy policy, IMediaGenerationService? media)` (đúng các phụ thuộc `ValidatePreparationMediaAsync` đang dùng).

- [ ] **Step 1: Viết test đỏ**: còn hiệu lực → trả grant và đúng `grant.StoryVersionId` dù `IsCurrent` đã sang bản nháp mới; đã thu hồi → `FindLatestActiveAsync` null; hai grant → lấy grant mới nhất; grant có `ParentStoryPackageId` → null; issuer bị khoá → `GRANT_ISSUER_INACTIVE`; phụ huynh không còn quản lý bé → lỗi như `EnsureOwnerAsync`; media chưa xác nhận → `MEDIA_PACKAGE_CONFIRMATION_REQUIRED`; HardBlock → lỗi của `GrayZoneGate`; truyện trong thùng rác → bị chặn.
- [ ] **Step 2: Chạy** `dotnet test tests/StoryPlatform.UnitTests --filter FullyQualifiedName~ParentManualGrantReader` — Expected: FAIL (lớp chưa có).
- Lưu ý hành vi: thêm `GrayZoneGate` và chặn thùng rác cũng áp cho bài đọc tĩnh hiện tại (`ReadChildPackageAsync`) — chặt hơn trước, có chủ ý.
- [ ] **Step 3: Code** lớp mới; `ReadChildPackageAsync` và `ConfirmFamilyAsync` gọi `ValidatePreparationMediaAsync` mới; `ReadChildPackageAsync` dùng `AuthorizeAsync`.
- [ ] **Step 4: Chạy lại** + `--filter "FullyQualifiedName~ParentAuthoring"` — Expected: PASS (test cũ của `ReadChildPackageAsync` không đổi).

### Task 4: Mở phiên đọc truyện một bé bằng `storyId`, chặn truyện chỉ có chữ

**Việc này làm gì (nói dễ hiểu):** Bé bấm truyện phụ huynh viết riêng cho mình thì mở được màn đọc có người kể. Truyện không có cảnh (phụ huynh bỏ qua bước tranh/giọng đọc) thì báo mã riêng để màn của bé chuyển sang bài đọc tĩnh. Phiên này không bị tính vào lượt đọc của gói.

**Cần thêm / còn thiếu:**
- Đã có: `StartAsync`, `ResolveTargetAsync`, `ChildStoryLookup` (đã cho truyện Parent đúng bé), giới hạn tuần chỉ áp truyện Creator, `PlanUsageService` lọc `Scope == Creator`.
- Cần thêm: nhánh truyện phụ huynh viết trong `StartAsync`; mã `FAMILY_STORY_TEXT_ONLY` cho cả nhánh `storyId` và nhánh `familyConfirmationId`; câu tiếng Việt.
- Còn thiếu / ngoài phạm vi: kệ/tìm kiếm của bé giữ nguyên (không hiện truyện phụ huynh viết).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildReadingService.cs` (`StartAsync` quanh dòng 114–145, `ResolveTargetAsync`)
- Modify: `src/Core/StoryPlatform.Application/Common/Exceptions/UserFacingMessages.cs` — `FAMILY_STORY_TEXT_ONLY`: "Truyện này chỉ có chữ, bé đọc ở trang truyện gia đình nhé."
- Modify: nơi đăng ký DI/khởi tạo `ChildReadingService` nếu cần `ParentManualAuthoringPolicy`.
- Test: `tests/StoryPlatform.UnitTests/ChildReadingServiceTests.cs` (hoặc file partial `.ParentStories.cs` nếu file đã dài)

**Interfaces:**
- Consumes: `ParentManualGrantReader.FindLatestActiveAsync` + `AuthorizeAsync` (Task 3).
- Quy tắc nhánh `storyId` trong `ResolveTargetAsync`: đọc `Story` trước; nếu `ParentStoryContext.IsEditorStory(story)` thì **không dùng** `ChildStoryLookup` (nó luôn lấy `IsCurrent`). Thay vào đó: bắt buộc `story.ChildProfileId == childProfileId`, `FindLatestActiveAsync` → `AuthorizeAsync` → dùng version của grant. Không có grant → `ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage)`. Bỏ qua `_eligibility.EvaluateAsync` (dòng 117) chỉ cho trường hợp này; kiểm lại grant sau khoá giao dịch (như nhánh `familyConfirmationId` ở dòng 141).
- Không có `StoryScene` cho version đó → `throw new ConflictException("FAMILY_STORY_TEXT_ONLY", "FAMILY_STORY_TEXT_ONLY")` (cả hai nhánh, **bắt buộc truyền errorCode** — middleware chỉ đưa mã vào `errors` khi `ErrorCode != null`), kiểm trước khi tạo phiên.
- Hoàn thành (`CompleteAsync`): giữ nguyên, phiên truyện một bé đi đúng đường như phiên gói gia đình (EXP/huy hiệu qua `_rewards.OnStoryCompletedAsync`, `_recorder.RecordSessionCompletedAsync`, hoạt động sự kiện) — `CompleteAsync` hiện không phân biệt loại truyện.

- [ ] **Step 1: Viết test đỏ**:
  - `Start_SingleChildManualStory_WithGrant_OpensSession` (phiên có `FamilyConfirmationId == null`, `ParentStoryPackageId == null`).
  - `Start_SingleChildManualStory_WithoutGrant_IsUnavailable`; `_RevokedGrant_IsUnavailable`; `_OtherChild_IsUnavailable`.
  - `Start_SingleChildManualStory_WithNewDraft_OpensGrantedVersion` (`IsCurrent` = bản nháp mới; phiên có `StoryVersionId` = bản của grant).
  - `Start_TextOnly_ErrorHasCode`: ngoại lệ có `ErrorCode == "FAMILY_STORY_TEXT_ONLY"`.
  - `Complete_SingleChildManualStory_SameRewardPathAsFamilyPackage`: `_rewards.OnStoryCompletedAsync` và `_recorder.RecordSessionCompletedAsync` đều được gọi một lần.
  - `Start_SingleChildManualStory_TextOnly_ReturnsTextOnlyCode`; `Start_FamilyPackage_TextOnly_ReturnsTextOnlyCode`.
  - `Start_SingleChildManualStory_DoesNotUseWeeklyLibraryAllowance`: benefits `WeeklyNewLibraryStories = 0` → vẫn mở được; `CountNewLibraryStoriesInPeriodAsync` không đổi.
  - `GetContent_SingleChildManualStory_HasStorytellingCueFromApprovedPackage` và `_ConversationDisabledByParent_HasNoCue` (EP-07).
- [ ] **Step 2: Chạy** `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~SingleChildManualStory|FullyQualifiedName~TextOnly"` — Expected: FAIL (bị chặn bởi eligibility; mã chưa có).
- [ ] **Step 3: Code** theo Interfaces.
- [ ] **Step 4: Chạy lại** + `--filter "FullyQualifiedName~ChildReading|FullyQualifiedName~PlanUsage"` — Expected: PASS.

### Task 5: Thu hồi quyền chặn phiên đang mở

**Việc này làm gì (nói dễ hiểu):** Nếu phụ huynh thu hồi quyền đọc lúc bé đang đọc, lần gọi kế tiếp của màn đọc (lấy nội dung, lưu tiến độ, nói với người kể) bị từ chối và bé thoát khỏi truyện.

**Cần thêm / còn thiếu:**
- Đã có: `RequireSessionAsync` gọi `ParentStoryPackageReader.ForSessionAsync` (chỉ hiệu lực cho phiên gói gia đình); `ChildStorytellingService.InteractAsync` gọi `ForSessionAsync` (dòng ~190), `RequireActiveSessionAsync` không kiểm grant.
- Cần thêm: với phiên `FamilyConfirmationId == null` mà truyện là truyện phụ huynh viết → `FindLatestActiveAsync` + `AuthorizeAsync`, và version của grant phải bằng `session.StoryVersionId`; không đạt → `ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage)`.
- Còn thiếu / ngoài phạm vi: chu kỳ hỏi lại của màn đọc giữ nguyên (không hứa thời gian cụ thể).

**Files:**
- Modify: `ChildReadingService.cs` (`RequireSessionAsync`)
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildStorytellingService.cs` (`RequireActiveSessionAsync`)
- Test: cùng file test Task 4 + `tests/StoryPlatform.UnitTests/ParentStoryPackageTests.Conversation.cs` (phần Interact)

**Interfaces:**
- Produces: `internal static Task EnsureParentStoryGrantAsync(IUnitOfWork uow, ReadingSession session, CancellationToken ct)` đặt trong `ParentManualGrantReader` (static, tự dựng guard/policy giống `ParentStoryPackageReader.ForSessionAsync`), để cả hai service gọi một dòng.

- [ ] **Step 1: Viết test đỏ**: sau khi thu hồi grant: `GetContentAsync`, `SaveProgressAsync`, `CompleteAsync`, `GetSignalAsync` (nếu đi qua `RequireSessionAsync`) và `ChildStorytellingService.ProcessAsync` đều ném `ForbiddenException`; grant còn hiệu lực → chạy bình thường; phiên truyện Creator không bị ảnh hưởng.
- [ ] **Step 2: Chạy** `--filter "FullyQualifiedName~Revoked"` — Expected: FAIL.
- [ ] **Step 3: Code.**
- [ ] **Step 4: Chạy** toàn bộ `dotnet test tests/StoryPlatform.UnitTests` (dừng core-api trước) — Expected: PASS hết.

---

## Đợt 3 — Frontend: màn của bé mở màn đọc có người kể

### Task 6: Hợp đồng mở phiên và màn đọc

**Việc này làm gì (nói dễ hiểu):** Màn đọc của bé biết mở truyện bằng mã quyền đọc gia đình, báo lại cho màn ngoài khi truyện chỉ có chữ, và không giữ lại đường dẫn tranh/giọng đọc của quyền đã bị thu hồi.

**Cần thêm / còn thiếu:**
- Đã có: `ReadingStart { storyId?, communitySubmissionId? }`, `useChildReader.open`, `MEDIA_CACHE` theo `sceneId`, `blockedStateOf(started.errors)`.
- Cần thêm: `familyConfirmationId` trong `ReadingStart`; `open` trả kết quả có mã lỗi; không cache URL proxy `/child/manual-stories/`.
- Còn thiếu / ngoài phạm vi: ứng dụng di động.

**Files:**
- Modify: `src/app/types/childReading.ts`, `src/app/types/backendContracts.ts` (`ParentFamilyConfirmationDto.parentStoryPackageId?: number | null`)
- Modify: `src/app/features/kid/useChildReader.ts`
- Test: `src/tests/unit/...` cạnh test hiện có của `useChildReader`/hợp đồng đọc (tìm file đang test `reuseMedia` hoặc `childReadingContracts`)

**Interfaces:**
- Produces: `open(target, targetPage?) => Promise<{ ok: boolean; code?: string }>`; mã lấy từ `started.errors` (backend đưa `ErrorCode` vào `errors`). Khi `code === 'FAMILY_STORY_TEXT_ONLY'`: **không gọi `setNote`** (nếu không, `ChildReadingLibrary` dòng 144–147 hiện toast), chỉ nhả khoá và trả `{ ok:false, code }`. Hàm thuần `textOnlyCode(errors?: string[] | null): boolean` để test. Hàm thuần `isProxyMediaUrl(url: string | null): boolean` (khớp `/child/manual-stories/`) — `reuseMedia` không lưu/không dùng lại URL như vậy.

- [ ] **Step 1: Test đỏ**: `isProxyMediaUrl` đúng/sai; `reuseMedia` không trả URL proxy cũ cho cùng `sceneId`; `textOnlyCode(['FAMILY_STORY_TEXT_ONLY'])` true, `textOnlyCode(null)` false; (nếu có sẵn cách test `open` qua mock `api`) `open` trả `{ ok:false, code:'FAMILY_STORY_TEXT_ONLY' }` và `note` vẫn rỗng.
- [ ] **Step 2: Chạy** vitest file đó — Expected: FAIL.
- [ ] **Step 3: Code.**
- [ ] **Step 4: Chạy** `npx vitest run tests`, `npx tsc --noEmit -p .` — Expected: PASS.

### Task 7: Nối trang chủ của bé

**Việc này làm gì (nói dễ hiểu):** Bé bấm một truyện phụ huynh viết ở "Truyện gia đình": truyện có gói mở màn đọc bằng mã quyền đọc, truyện một bé mở bằng mã truyện; nếu truyện chỉ có chữ thì tự chuyển sang bài đọc tĩnh như hiện nay, bé không thấy lỗi.

**Cần thêm / còn thiếu:**
- Đã có: `ConnectedKidHome.openManual` (bài đọc tĩnh), `startStory` + `ChildReadingLibrary` prop `story: { storyId } | null`.
- Cần thêm: `story` nhận `ReadingStart`; callback chuyển bài đọc tĩnh; `openManual` chọn đích theo `parentStoryPackageId`.
- Còn thiếu / ngoài phạm vi: thiết kế lại khu "Truyện gia đình".

**Files:**
- Modify: `src/app/features/kid/ChildReadingLibrary.tsx`, `src/app/features/kid/ConnectedKidHome.tsx`
- Test: `src/tests/unit/features/kid/` (file mới `manualReadingTarget.test.ts` nếu chưa có chỗ phù hợp)

**Interfaces:**
- Produces: hàm thuần `export function manualReadingTarget(c: ParentFamilyConfirmationDto): ReadingStart` = `c.parentStoryPackageId != null ? { familyConfirmationId: c.confirmationId } : { storyId: c.storyId }` (đặt trong `ConnectedKidHome.tsx` hoặc file nhỏ cạnh nó). `ChildReadingLibrary` prop `onStaticFallback?: (target: ReadingStart) => void`, gọi khi `open` trả `code === 'FAMILY_STORY_TEXT_ONLY'`. Effect mở truyện phụ thuộc `story?.storyId` và `story?.familyConfirmationId`.

- [ ] **Step 1: Test đỏ** `manualReadingTarget` cho hai loại grant (có/không `parentStoryPackageId`).
- [ ] **Step 2: Chạy** — Expected: FAIL.
- [ ] **Step 3: Code**: `openManual(c)` → `setPack(null)`, lưu `pendingManual.current = c`, rồi `setStartStory(manualReadingTarget(c))`; giữ hàm bài đọc tĩnh cũ làm `openStaticManual(c)`. `onStaticFallback` gọi `openStaticManual(pendingManual.current)` (không tra ngược từ `ReadingStart`, vì truyện một bé chỉ có `storyId`); xoá `pendingManual` khi mở thành công hoặc đã fallback.
- [ ] **Step 4: Chạy** `npx vitest run tests`, `npx tsc --noEmit -p .`, `npx eslint` các file đã sửa — Expected: PASS / sạch.

---

## Đợt 4 — Kiểm tra toàn bộ

### Task 8: Toàn bộ suite, smoke Edge, review cuối

**Việc này làm gì (nói dễ hiểu):** Chạy lại mọi test của cả hai repo và thử thật trên Edge: phụ huynh xác nhận gói hội thoại, bé mở truyện và nói chuyện với người kể; truyện chỉ có chữ vẫn đọc được; thu hồi quyền thì bé thoát.

**Cần thêm / còn thiếu:**
- Đã có: `tests/smoke/core-flows.mjs` (46 bước), quy trình Edge ở `.cursor/rules/taletale-event-edge.mdc`.
- Cần thêm: 2 kịch bản smoke `KidFamilyPackageStorytelling`, `KidSingleChildManualStorytelling` theo **đúng kiểu fixture** của `core-flows.mjs` (`/?kid=fixture` + route mock `/api/v1/*` ở dòng 324–325, như `KidStorytellingPreferences`): mock `child/manual-stories` (một grant có `parentStoryPackageId`, một không), mock `POST child/reading/sessions` kiểm body là `{ familyConfirmationId }` / `{ storyId }`, mock nội dung có `storytellingCue`; ca thứ ba mock `409` với `errors: ['FAMILY_STORY_TEXT_ONLY']` → thấy bài đọc tĩnh, không có toast. Không cần dữ liệu thật hay gọi AI.
- Kiểm thật với core-api (5259) chỉ làm tay sau khi bạn yêu cầu; khi đó dựng dữ liệu qua API local và báo trước nếu phải dùng AI thật.
- Còn thiếu / ngoài phạm vi: không sửa seed/migration.

**Files:**
- Modify: `src/tests/smoke/core-flows.mjs`

- [ ] **Step 1:** `dotnet test tests/StoryPlatform.UnitTests` — Expected: PASS hết.
- [ ] **Step 2:** `npx vitest run tests`, `npx tsc --noEmit -p .` — Expected: PASS / sạch.
- [ ] **Step 3:** Thêm 2 kịch bản smoke; chạy `FRONTEND_SMOKE_URL=http://localhost:3000 node tests/smoke/core-flows.mjs` — Expected: tất cả bước PASS.
- [ ] **Step 4:** Review cuối toàn nhánh bằng reviewer model mạnh nhất (superpowers:requesting-code-review); sửa Critical/Important theo TDD; Minor ghi lại để báo người dùng.
