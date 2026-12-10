# Retry riêng nhánh ảnh lỗi — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Cho phép bấm "Thử lại" ngay khi nhánh vẽ ảnh đã hết lượt tự thử lại và `Failed`, không phải chờ job tổng chuyển `Failed`.

**Architecture:** Mở rộng `MediaGenerationService.RetryAsync` (endpoint `POST retry` giữ nguyên). Khi job tổng còn `Processing` nhưng nhánh `GenerateIllustration` của cùng `MediaPackageRevision` đã `Failed`, chỉ đưa các task/asset ảnh lỗi về `Pending`/`Queued` và đưa nhánh ảnh về `Processing`, đồng thời xoay `ConcurrencyToken` của job tổng để sweeper `TryFinalizeNextAsync` đang đọc dữ liệu cũ không đánh dấu `Failed` nhầm. Frontend mở nút khi `images.status === 'Failed'` và không còn task đang chạy/chờ.

**Tech Stack:** .NET (xUnit, `FakeUnitOfWork`), Next.js/React + Vitest.

**Spec:** Thiết kế đã được duyệt trong chat (không có file spec riêng, theo CLAUDE.md không tạo file thừa).

## Global Constraints

- Mọi nội dung hiển thị cho trẻ vẫn phải qua duyệt của người lớn; không đụng `ConfirmAsync`, quiz, safety gate, `GrayZoneGate`, quota (CLAUDE.md §1).
- Không đổi hợp đồng API (`POST retry` giữ nguyên request/response); không đổi schema DB, không thêm migration.
- Không tạo file mới ngoài tệp kế hoạch này; test thêm vào file test đã có.
- Không in connection string / `appsettings.*` ra chat.
- Không commit/push tự động (CLAUDE.md §3).
- Thông báo người dùng bằng tiếng Việt, mã định danh/code bằng tiếng Anh.

---

### Task 1: Backend — retry riêng nhánh ảnh khi job tổng còn Processing

**Việc này làm gì (nói dễ hiểu):**
Hiện tại khi một tranh vẽ hỏng nhiều lần, người dùng phải chờ cả gói media "chốt thất bại" rồi mới bấm thử lại được. Task này cho phép hệ thống nhận yêu cầu "vẽ lại" ngay khi riêng phần vẽ ảnh đã hết lượt, mà không động tới phần giọng đọc đã làm xong hay các tranh đã đạt. Mọi kiểm tra quyền, trạng thái truyện và quota vẫn giữ như cũ.

**Cần thêm / còn thiếu:**
- Đã có: endpoint `POST retry` → `MediaGenerationService.RetryAsync`; `UpsertImageTaskAsync` (reset một task ảnh); `RotateToken`; `MediaAssetGenerationTask`, nhánh `GenerateIllustration`; `BranchProgressAsync` đã trả `images.status/queuedCount/runningCount/failedCount`.
- Cần thêm: nhánh xử lý "retry riêng ảnh" trong `RetryAsync`; hàm `FindFailedImageBranchAsync` và `RequeueFailedImageBranchAsync`; xoay token job tổng để chặn đua với sweeper; 4 test.
- Còn thiếu / ngoài phạm vi: retry riêng nhánh giọng đọc (chưa yêu cầu); chế độ `choose` của creator (`CreatorMediaSelection.Mode == "choose"`) giữ nguyên đường cũ; rút ngắn chu kỳ sweeper.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/MediaGeneration/Services/MediaGenerationService.cs:312-402` (`RetryAsync`)
- Modify: `src/Core/StoryPlatform.Application/Features/MediaGeneration/Services/MediaGenerationService.ImageTasks.cs` (thêm hai hàm private sau `UpsertImageTaskAsync`, dòng ~73)
- Test: `tests/StoryPlatform.UnitTests/MediaImageResilienceTests.cs` (partial class `MediaGenerationServiceTests`)

**Interfaces:**
- Consumes: `UpsertImageTaskAsync(StoryGenerationJob branch, int versionId, int assetId, int beatId, CancellationToken ct)`, `RotateToken(StoryGenerationJob)`, `FreshAsync<T>(int id, CancellationToken ct)`, `CreatorMediaSelection.Mode(StoryGenerationJob)`.
- Produces: `private async Task<StoryGenerationJob?> FindFailedImageBranchAsync(StoryGenerationJob parent, CancellationToken ct)`; `private async Task RequeueFailedImageBranchAsync(StoryGenerationJob parent, StoryGenerationJob branch, CancellationToken ct)`. Hành vi `RetryAsync`: job tổng `Processing` + nhánh ảnh `Failed` → re-queue ảnh, trả progress; ngược lại giữ hành vi cũ (`MEDIA_JOB_NOT_FAILED` nếu job không `Failed`).

- [ ] **Step 1: Đọc `ValidateOrRefreshParentContextAsync` và `ListeningMediaRecovery.QueueAsync`**

Chạy: dùng Grep tìm `ValidateOrRefreshParentContextAsync` trong `src/Core/StoryPlatform.Application/Features/MediaGeneration`. Xác nhận hàm này có thể đổi `MediaContextId`/`MediaPackageRevision` của job. Nếu có, đường retry riêng ảnh **bỏ qua** hai hàm này (job tổng đang chạy, không được đổi context của nó); chỉ giữ `version.IsCurrent`, `Content` không rỗng và `GrayZoneGate.EnsureCanContinueAsync`. Nếu hàm này chỉ đọc, vẫn bỏ qua cho đơn giản (đường này không đổi context).

- [ ] **Step 2: Viết test thất bại**

Thêm vào `tests/StoryPlatform.UnitTests/MediaImageResilienceTests.cs`, trong partial class `MediaGenerationServiceTests` (cần `using StoryPlatform.Application.Common.Exceptions;` nếu chưa có):

```csharp
private sealed class AlwaysFailingImage : IImageGenerationProvider
{
    public Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default) =>
        throw new PermanentMediaGenerationException("IMAGE_PROVIDER_TEST_FAILURE");
}

private static async Task DrainImageBranchAsync(MediaGenerationService service)
{
    while ((await service.ProcessBranchNextAsync(MediaType.Illustration)).JobFound) { }
}

[Fact]
public async Task Retry_requeues_failed_images_while_parent_job_is_still_processing()
{
    var store = Seed();
    var service = Create(store, image: new AlwaysFailingImage());
    await service.ProcessNextAsync();
    await DrainImageBranchAsync(service);
    var parent = store.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateMediaPackage);
    var branch = store.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateIllustration);
    Assert.Equal(GenerationJobStatus.Processing, parent.Status);
    Assert.Equal(GenerationJobStatus.Failed, branch.Status);
    var parentToken = parent.ConcurrencyToken;

    var progress = await service.RetryAsync(1, 1);

    Assert.Equal(GenerationJobStatus.Processing, parent.Status);
    Assert.NotEqual(parentToken, parent.ConcurrencyToken);
    Assert.Equal(GenerationJobStatus.Processing, branch.Status);
    Assert.Null(branch.ErrorCode);
    Assert.All(store.Items<MediaAssetGenerationTask>(), t =>
    {
        Assert.Equal(GenerationJobStatus.Pending, t.Status);
        Assert.Equal(0, t.AttemptNo);
        Assert.Null(t.ErrorCode);
    });
    Assert.All(store.Items<MediaAsset>().Where(x => x.Type == MediaType.Illustration), a =>
    {
        Assert.Equal(MediaStatus.Queued, a.Status);
        Assert.Equal(0, a.AttemptCount);
    });
    Assert.Equal(StoryStatus.MediaProcessing, store.Items<Story>().Single().Status);
    Assert.Equal(2, progress.Images.QueuedCount);
}

[Fact]
public async Task Retry_leaves_ready_images_and_audio_branch_untouched()
{
    var store = Seed();
    var service = Create(store, image: new FailSecondImageProvider());
    await service.ProcessNextAsync();
    await DrainImageBranchAsync(service);
    var ready = store.Items<MediaAsset>().Single(x => x.Type == MediaType.Illustration && x.Status == MediaStatus.Ready);
    var readyUrl = ready.Url;
    var audioBranch = store.Items<StoryGenerationJob>().Single(x => x.Operation != GenerationJobOperation.GenerateMediaPackage
        && x.Operation != GenerationJobOperation.GenerateIllustration && x.ParentJobId != null);
    var audioStatus = audioBranch.Status;

    await service.RetryAsync(1, 1);

    Assert.Equal(MediaStatus.Ready, ready.Status);
    Assert.Equal(readyUrl, ready.Url);
    Assert.Equal(audioStatus, audioBranch.Status);
    Assert.Single(store.Items<MediaAssetGenerationTask>(), t => t.Status == GenerationJobStatus.Pending);
}

[Fact]
public async Task Retry_is_rejected_while_image_branch_is_still_running()
{
    var store = Seed();
    var service = Create(store);
    await service.ProcessNextAsync();
    await Assert.ThrowsAsync<ConflictException>(() => service.RetryAsync(1, 1));
}

[Fact]
public async Task Retry_uses_the_full_path_when_parent_job_already_failed()
{
    var store = Seed();
    var service = Create(store, image: new AlwaysFailingImage());
    await service.ProcessNextAsync();
    await DrainImageBranchAsync(service);
    var parent = store.Items<StoryGenerationJob>().Single(x => x.Operation == GenerationJobOperation.GenerateMediaPackage);
    parent.Status = GenerationJobStatus.Failed;

    await service.RetryAsync(1, 1);

    Assert.Equal(GenerationJobStatus.Pending, parent.Status);
    Assert.Equal(JobStage.MediaPending, parent.Stage);
}
```

Lưu ý: nếu tên enum/field của job nhánh giọng đọc khác (`GenerateTts`), chỉnh biểu thức `Single` của `audioBranch` cho khớp `GenerationJobOperation` thật (đã thấy `GenerationJobOperation.GenerateTts` ở `MediaGenerationService.Diagnostics.cs:25`).

- [ ] **Step 3: Chạy test, xác nhận thất bại**

Chạy: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Retry_requeues_failed_images|FullyQualifiedName~Retry_leaves_ready|FullyQualifiedName~Retry_is_rejected_while_image|FullyQualifiedName~Retry_uses_the_full_path"`
Kỳ vọng: test 1 và 2 FAIL với `ConflictException` (`MEDIA_JOB_NOT_FAILED`); test 3 và 4 đã PASS (hành vi cũ). Nếu test 1 không đạt tiền điều kiện (`parent` không `Processing` hoặc `branch` không `Failed`), sửa cách dựng trạng thái (ví dụ gọi thêm `ProcessBranchNextAsync(MediaType.TtsAudio)`) rồi mới tiếp tục.

- [ ] **Step 4: Thêm hai hàm vào `MediaGenerationService.ImageTasks.cs` (sau `UpsertImageTaskAsync`)**

```csharp
    // Caller owns the story lock and transaction. Only a Failed image branch of the live package revision qualifies;
    // "choose" mode (creator picks/uploads media) keeps the existing full retry.
    private async Task<StoryGenerationJob?> FindFailedImageBranchAsync(StoryGenerationJob parent, CancellationToken ct)
    {
        if (parent.Status != GenerationJobStatus.Processing || parent.MediaContextId is null ||
            parent.MediaPackageRevision is null || CreatorMediaSelection.Mode(parent) == "choose") return null;
        var branch = (await _unitOfWork.Repository<StoryGenerationJob>().FindAsync(x => x.ParentJobId == parent.Id &&
                x.Operation == GenerationJobOperation.GenerateIllustration &&
                x.MediaPackageRevision == parent.MediaPackageRevision && !x.IsDeleted, cancellationToken: ct))
            .OrderByDescending(x => x.Id).FirstOrDefault();
        if (branch is null || branch.Status != GenerationJobStatus.Failed || branch.MediaContextId != parent.MediaContextId) return null;
        var hasFailedTask = await _unitOfWork.Repository<MediaAssetGenerationTask>().ExistsAsync(x =>
            x.BranchJobId == branch.Id && x.PackageRevision == branch.MediaPackageRevision && x.Status == GenerationJobStatus.Failed, ct);
        return hasFailedTask ? branch : null;
    }

    // Re-queues only the failed image tasks/assets. The parent stays Processing; its token is rotated so a sweeper
    // that read the old Failed branch cannot mark the parent Failed (MarkFailedAsync compares the token).
    private async Task RequeueFailedImageBranchAsync(StoryGenerationJob parent, StoryGenerationJob branch, CancellationToken ct)
    {
        var versionId = branch.StoryVersionId ?? throw new ConflictException("INVALID_MEDIA_HANDOFF");
        var failed = (await _unitOfWork.Repository<MediaAssetGenerationTask>().FindAsync(x =>
            x.BranchJobId == branch.Id && x.PackageRevision == branch.MediaPackageRevision &&
            x.Status == GenerationJobStatus.Failed, cancellationToken: ct)).ToList();
        foreach (var task in failed)
        {
            var asset = await FreshAsync<MediaAsset>(task.MediaAssetId, ct);
            if (asset is null || task.IllustrationBeatId is not int beatId) throw new ConflictException("INVALID_MEDIA_HANDOFF");
            asset.Status = MediaStatus.Queued;
            asset.ValidationStatus = ValidationStatus.Pending;
            asset.AttemptCount = 0;
            asset.LastValidationReason = null;
            if (asset.Source != MediaAssetSource.UserUpload) asset.ValidationResultJson = null;
            asset.CompletedAt = null;
            _unitOfWork.Repository<MediaAsset>().Update(asset);
            await UpsertImageTaskAsync(branch, versionId, asset.Id, beatId, ct);
        }
        branch.Status = GenerationJobStatus.Processing;
        branch.Stage = JobStage.MediaGenerating;
        branch.ErrorCode = null;
        branch.CompletedAt = null;
        branch.LeaseExpiresAt = null;
        _unitOfWork.Repository<StoryGenerationJob>().Update(branch);
        RotateToken(branch);
        _unitOfWork.Repository<StoryGenerationJob>().Update(parent);
        RotateToken(parent);
    }
```

Nếu `Repository<T>().ExistsAsync` không nhận predicate `(Expression, CancellationToken)` như dòng `MediaGenerationService.Jobs.cs:308`, dùng cùng chữ ký đó (`ExistsAsync(x => ..., ct)`) — đã được dùng ở `BranchProgressAsync`.

- [ ] **Step 5: Sửa `RetryAsync` trong `MediaGenerationService.cs`**

Thay đoạn từ `if (job.Status != GenerationJobStatus.Failed)` đến hết khối `ListeningMediaRecovery.QueueAsync` (dòng 337-352) bằng:

```csharp
            var failedImageBranch = job.Status == GenerationJobStatus.Processing
                ? await FindFailedImageBranchAsync(job, cancellationToken) : null;
            if (job.Status != GenerationJobStatus.Failed && failedImageBranch is null)
                throw new ConflictException("MEDIA_JOB_NOT_FAILED");
            if (job.StoryVersionId is not int versionId)
                throw new ConflictException("INVALID_MEDIA_HANDOFF");

            var version = await FreshAsync<StoryVersion>(versionId, cancellationToken);
            if (version is null || version.StoryId != storyId || !version.IsCurrent || string.IsNullOrWhiteSpace(version.Content))
                throw new ConflictException("INVALID_MEDIA_HANDOFF");
            await GrayZoneGate.EnsureCanContinueAsync(_unitOfWork, story, version, cancellationToken);
            if (failedImageBranch is not null)
            {
                await RequeueFailedImageBranchAsync(job, failedImageBranch, cancellationToken);
                await _unitOfWork.CommitTransactionAsync(cancellationToken);
                _logger.LogInformation("Media image retry queued Story={StoryId} Version={VersionId} Job={JobId} Branch={BranchId}",
                    storyId, versionId, job.Id, failedImageBranch.Id);
                return await GetProgressAsync(userId, storyId, cancellationToken);
            }
            await ValidateOrRefreshParentContextAsync(story, versionId, cancellationToken);
            if (await ListeningMediaRecovery.QueueAsync(_unitOfWork, story, version, job, userId,
                _clock.GetUtcNow().UtcDateTime, cancellationToken))
            {
                await _unitOfWork.CommitTransactionAsync(cancellationToken);
                return await GetProgressAsync(userId, storyId, cancellationToken);
            }
```

Phần còn lại của `RetryAsync` (hold quota cho truyện viết tay, reset toàn bộ asset, `job.Status = Pending`, …) giữ nguyên cho đường cũ. Đường mới không gọi `HoldStoryCreditOnceAsync` vì job tổng chưa từng `Failed` nên lượt giữ chưa bị trả (xác nhận bằng cách đọc `ReleaseStoryCreditIfIdleAsync` chỉ được gọi khi `invalidated` hoặc job tổng `Failed`, `MediaGenerationService.Jobs.cs:236-262`).

- [ ] **Step 6: Chạy test, xác nhận đạt**

Chạy: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Retry_requeues_failed_images|FullyQualifiedName~Retry_leaves_ready|FullyQualifiedName~Retry_is_rejected_while_image|FullyQualifiedName~Retry_uses_the_full_path"`
Kỳ vọng: 4 test PASS.

- [ ] **Step 7: Chạy nhóm test media để chắc không vỡ hành vi cũ**

Chạy: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~MediaGenerationService"`
Kỳ vọng: toàn bộ PASS (đặc biệt `ManualPhase5RetryUsesTheSameJobAndPinnedContext` và test ở `MediaGenerationServiceTests.cs:703`).

---

### Task 2: Frontend — mở nút "Thử lại" khi nhánh ảnh đã dừng vì lỗi

**Việc này làm gì (nói dễ hiểu):**
Trang tạo truyện hiện khoá nút "Vẽ lại tranh lỗi" và báo "chờ hệ thống tạo xong các mục còn lại" cho tới khi cả gói media chốt thất bại. Task này làm nút mở ngay khi phần vẽ ảnh đã dừng hẳn vì lỗi, và đổi lời nhắn ở ô tranh thành hướng dẫn bấm "Thử lại", để người dùng không phải đợi.

**Cần thêm / còn thiếu:**
- Đã có: `MediaProgressDto.images` (`status`, `queuedCount`, `runningCount`, `failedCount`, `mediaMode`); `mediaCanRetry`/`mediaIsGenerating` trong `mediaPackage.ts`; nút ở `StudioMedia.tsx`/`CreatorMedia.tsx` đều gọi `mediaCanRetry`.
- Cần thêm: hàm `mediaImagesStopped`; mở rộng `mediaCanRetry`; prop `imagesStopped` cho `StudioScenePreview` để đổi lời nhắn; test.
- Còn thiếu / ngoài phạm vi: retry riêng giọng đọc; thay đổi hợp đồng API; chỉnh sửa trang quản trị.

**Files:**
- Modify: `AI_Storytelling_Frontend/src/app/features/story-workflow/mediaPackage.ts:8-13`
- Modify: `AI_Storytelling_Frontend/src/app/features/studio/StudioScenePreview.tsx:13,38`
- Modify: `AI_Storytelling_Frontend/src/app/features/studio/StudioMedia.tsx:100`
- Test: `AI_Storytelling_Frontend/src/tests/unit/services/currentControllerContracts.test.ts:70-80`
- Test: `AI_Storytelling_Frontend/src/tests/unit/studio/StudioScenePreview.test.tsx`

**Interfaces:**
- Consumes: `MediaProgressDto` (`images?: MediaBranchProgress`, `mediaMode?: string`, `isReady`, `isAwaitingConfirmation`, `errorCode`, `jobStatus`).
- Produces: `mediaImagesStopped(p: MediaProgressDto): boolean`; `mediaCanRetry` trả `true` thêm khi `mediaImagesStopped(p)`; prop `imagesStopped?: boolean` của `StudioScenePreview`.

- [ ] **Step 1: Xác nhận giá trị `mediaMode` của creator "choose"**

Chạy Grep `"choose"` trong `AI_Storytelling_Frontend/src/app` và trong `CreatorMediaSelection` ở backend để biết chuỗi chính xác `mediaMode` mà backend trả khi creator tự chọn media. Dùng đúng chuỗi đó ở Step 3 (backend giữ đường cũ cho chế độ này nên FE không được mở nút).

- [ ] **Step 2: Viết test thất bại**

Thêm vào `currentControllerContracts.test.ts` ngay sau dòng 78 (cạnh các `expect(mediaCanRetry(...))` hiện có), và import thêm `mediaImagesStopped` từ `@/app/features/story-workflow/mediaPackage`:

```ts
    const imagesFailed = { ...retrying, images: { status: 'Failed', requiredCount: 7, readyCount: 6, errorCode: 'ILLUSTRATION_RETRY_EXHAUSTED', nextRetryAt: null, queuedCount: 0, runningCount: 0, failedCount: 1 } } as MediaProgressDto;
    expect(mediaIsGenerating(imagesFailed)).toBe(true);
    expect(mediaImagesStopped(imagesFailed)).toBe(true);
    expect(mediaCanRetry(imagesFailed)).toBe(true);
    expect(mediaCanRetry({ ...imagesFailed, images: { ...imagesFailed.images!, queuedCount: 1 } })).toBe(false);
    expect(mediaCanRetry({ ...imagesFailed, images: { ...imagesFailed.images!, runningCount: 1 } })).toBe(false);
    expect(mediaCanRetry({ ...imagesFailed, isReady: true })).toBe(false);
    expect(mediaCanRetry({ ...imagesFailed, isAwaitingConfirmation: true })).toBe(false);
    expect(mediaCanRetry({ ...imagesFailed, mediaMode: 'choose' })).toBe(false);
```

(Thay `'choose'` bằng chuỗi xác nhận ở Step 1. `retrying` là biến đã có ở dòng ~73 của file, đang `Processing` có `errorCode`; nếu tên biến khác, dùng đúng biến "đang tạo" ở đó. Import kiểu `MediaProgressDto` nếu chưa có.)

Trong `StudioScenePreview.test.tsx`, thêm một test cạnh test ở dòng ~21 (đang kiểm lời nhắn "Có thể thử lại sau khi…"):

```tsx
  it('tells the user to press Thử lại once the image branch has stopped, even while audio is still generating', () => {
    const html = renderToStaticMarkup(<StudioScenePreview scene={failedImageScene} text="" loading={false} onReload={() => {}} generating imagesStopped />);
    expect(html).toContain('Bấm &quot;Thử lại&quot; để AI vẽ lại tranh này.');
    expect(html).not.toContain('Có thể thử lại sau khi hệ thống tạo xong các mục còn lại.');
  });
```

Dùng đúng biến cảnh (`scene` có ảnh `Failed`) mà test hiện có ở dòng ~21 đang dùng thay cho `failedImageScene`; mở file để lấy tên và cách `render` thật (có thể dùng `render`/`renderToStaticMarkup` tuỳ file).

- [ ] **Step 3: Chạy test, xác nhận thất bại**

Chạy (trong `E:\Capstone\AI_Storytelling_Frontend`): `npx vitest run src/tests/unit/services/currentControllerContracts.test.ts src/tests/unit/studio/StudioScenePreview.test.tsx`
Kỳ vọng: FAIL (chưa có `mediaImagesStopped`, `mediaCanRetry` chưa mở, prop chưa tồn tại).

- [ ] **Step 4: Sửa `mediaPackage.ts`**

Thay dòng 10-11:

```ts
/** Nhánh vẽ ảnh đã dừng hẳn vì lỗi (hết lượt tự thử lại), kể cả khi cả gói còn đang chạy (vd. giọng đọc). Chế độ creator tự chọn media giữ đường cũ. */
export const mediaImagesStopped = (p: MediaProgressDto) =>
  !p.isReady && !p.isAwaitingConfirmation && p.mediaMode !== 'choose' &&
  p.images?.status === 'Failed' && (p.images.queuedCount ?? 0) === 0 && (p.images.runningCount ?? 0) === 0;
/** Chỉ khi việc tạo media đã dừng vì lỗi mới cần người dùng bấm Thử lại; đang tự thử lại thì không. Nhánh ảnh đã dừng cũng đủ để thử lại riêng ảnh. */
export const mediaCanRetry = (p: MediaProgressDto) => (!!p.errorCode && !mediaIsGenerating(p)) || mediaImagesStopped(p);
```

(đổi `'choose'` theo Step 1 nếu khác)

- [ ] **Step 5: Sửa `StudioScenePreview.tsx`**

Dòng 13: thêm prop `imagesStopped=false` và kiểu `imagesStopped?:boolean`:

```tsx
export default function StudioScenePreview({scene,text,loading,onReload,actions,generating=false,imagesStopped=false}:{scene:Scene|undefined;text:string;loading:boolean;onReload:()=>void;actions?:SceneMediaActions;generating?:boolean;imagesStopped?:boolean}) {
```

Dòng 38: đổi biểu thức lời nhắn:

```tsx
{generating&&!imagesStopped?'Có thể thử lại sau khi hệ thống tạo xong các mục còn lại.':'Bấm "Thử lại" để AI vẽ lại tranh này.'}
```

- [ ] **Step 6: Sửa `StudioMedia.tsx` dòng 100**

Import `mediaImagesStopped` cùng dòng import `mediaCanRetry, mediaIsGenerating` (dòng 18), rồi truyền prop:

```tsx
generating={!!m && mediaIsGenerating(m)} imagesStopped={!!m && mediaImagesStopped(m)}/>
```

`CreatorMedia.tsx` dùng `mediaCanRetry` ở dòng 75/82/135 nên tự được mở nút theo hàm dùng chung; không sửa thêm trừ khi chạy test thấy lỗi.

- [ ] **Step 7: Chạy test, xác nhận đạt**

Chạy: `npx vitest run src/tests/unit/services/currentControllerContracts.test.ts src/tests/unit/studio/StudioScenePreview.test.tsx src/tests/unit/story-workflow/mediaIssues.test.tsx`
Kỳ vọng: PASS toàn bộ.

- [ ] **Step 8: Kiểm tra toàn bộ và git diff**

Chạy: `npx vitest run` và `npx tsc --noEmit` trong `AI_Storytelling_Frontend`; `dotnet build` rồi `dotnet test tests/StoryPlatform.UnitTests` trong `AI_Storytelling_Backend`. Sau đó `git status` và `git diff` ở cả hai repo để xác nhận chỉ các file trong danh sách trên bị đổi, và bốn file đang sửa dở từ trước (`PcmAudioConverter.cs`, `SttAlignedTtsProvider.cs`, `TtsServiceOptions.cs`, `SttAlignedTtsProviderTests.cs`) không bị đụng tới.
Kỳ vọng: build xanh, test xanh (nếu có test đỏ từ trước không liên quan, ghi rõ trong báo cáo cuối, không "sửa cho qua").

---

## Self-Review

- **Spec coverage:** retry khi chỉ cần nhánh ảnh `Failed` (Task 1); chặn đua với sweeper bằng xoay token (Task 1 Step 4, test Step 2); giữ nguyên kiểm tra quyền/trạng thái/gray-zone/quota (Task 1 Step 5); `images.status` làm điều kiện mở nút (Task 2); lời nhắn đúng (Task 2).
- **Placeholder scan:** các chỗ phụ thuộc xác nhận (`'choose'`, tên biến test, tên enum nhánh giọng đọc) đều có bước xác nhận cụ thể kèm file/dòng.
- **Type consistency:** `FindFailedImageBranchAsync` / `RequeueFailedImageBranchAsync` / `mediaImagesStopped` / `imagesStopped` dùng cùng tên ở mọi task.
