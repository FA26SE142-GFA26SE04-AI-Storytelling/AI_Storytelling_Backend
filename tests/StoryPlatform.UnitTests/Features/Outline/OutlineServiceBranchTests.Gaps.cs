using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.Outline.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;
using Store = StoryPlatform.UnitTests.OutlineServiceTests.FakeUnitOfWork;

namespace StoryPlatform.UnitTests.Features.Outline;

/// <summary>Report 5 v1.4: the remaining guard branches of OutlineService that had no named test.</summary>
public sealed partial class OutlineServiceBranchTests
{
    private const string StoryNotFound = "Không tìm thấy truyện. Có thể dữ liệu đã bị xoá hoặc bạn không có quyền truy cập.";
    private const string VersionNotFound = "Không tìm thấy phiên bản truyện. Có thể dữ liệu đã bị xoá hoặc bạn không có quyền truy cập.";
    private const string NotCurrentMessage = "StoryVersion không còn là current version.";
    private const string NoSnapshotMessage = "Story không có Accepted Input Snapshot hợp lệ.";
    private const string ApprovedMessage = "Outline đã duyệt và bàn giao; không thể chỉnh sửa trong Phase 2.";

    // ---- shared guards, one test per method ----

    public enum Op { Versions, Version, Edit, Regenerate, Approve, Reject }

    private static Task Call(OutlineService service, Op op, int userId = 1, int storyId = 1, int versionNo = 1) => op switch
    {
        Op.Versions => service.GetVersionsAsync(userId, storyId),
        Op.Version => service.GetVersionAsync(userId, storyId, versionNo),
        Op.Edit => service.EditAsync(userId, storyId, versionNo, Edit("Tiêu đề mới")),
        Op.Regenerate => service.RegenerateAsync(userId, storyId, versionNo, Regenerate("regen-key-0001")),
        Op.Approve => service.ApproveAsync(userId, storyId, versionNo, Approve("approve-key-0001")),
        _ => service.RejectAsync(userId, storyId, versionNo, new() { Reason = "Muốn làm lại" })
    };

    private static async Task UnknownStory(Op op)
    {
        var (_, service, _, _) = await ReadyAsync();
        var error = await Assert.ThrowsAsync<NotFoundException>(() => Call(service, op, storyId: 999));
        Assert.Equal(StoryNotFound, error.Message);
    }

    private static async Task EditorStory(Op op)
    {
        var (store, service, _, _) = await ReadyAsync();
        var story = store.Items<Story>().Single();
        story.Source = StorySource.Manual;
        story.CreateOperationId = "manual-create-1";
        var error = await Assert.ThrowsAsync<ConflictException>(() => Call(service, op));
        Assert.Equal("PARENT_MANUAL_USE_AUTHORING_API", error.Message);
    }

    private static async Task UnknownUser(Op op)
    {
        var (_, service, _, _) = await ReadyAsync();
        var error = await Assert.ThrowsAsync<ForbiddenException>(() => Call(service, op, userId: 77));
        Assert.Equal(ForbiddenMessage, error.Message);
    }

    private static async Task Suspended(Op op)
    {
        var (store, service, _, _) = await ReadyAsync();
        store.Items<UserAccount>().Single().Status = AccountStatus.Suspended;
        var error = await Assert.ThrowsAsync<ForbiddenException>(() => Call(service, op));
        Assert.Equal(ForbiddenMessage, error.Message);
    }

    private static async Task NotOwner(Op op)
    {
        var (store, service, _, _) = await ReadyAsync();
        store.Seed(new UserAccount { Id = 2, Role = UserRole.User, Status = AccountStatus.Active });
        var error = await Assert.ThrowsAsync<ForbiddenException>(() => Call(service, op, userId: 2));
        Assert.Equal(ForbiddenMessage, error.Message);
    }

    private static async Task ChildDeleted(Op op)
    {
        var (store, service, _, _) = await ReadyAsync();
        store.Items<ChildProfile>().Single().Status = ChildProfileStatus.Deleted;
        var error = await Assert.ThrowsAsync<ForbiddenException>(() => Call(service, op));
        Assert.Equal(ForbiddenMessage, error.Message);
    }

    private static async Task NotInReview(Op op)
    {
        var (store, service, _, _) = await ReadyAsync();
        store.Items<Story>().Single().Status = StoryStatus.Ready;
        var error = await Assert.ThrowsAsync<ConflictException>(() => Call(service, op));
        Assert.Equal(NotReviewMessage, error.Message);
    }

    private static async Task NotCurrent(Op op)
    {
        var (_, service, _, _) = await ReadyAsync();
        await service.EditAsync(1, 1, 1, Edit("Bản hai"));
        var error = await Assert.ThrowsAsync<ConflictException>(() => Call(service, op, versionNo: 1));
        Assert.Equal(NotCurrentMessage, error.Message);
    }

    private static async Task UnknownVersion(Op op)
    {
        var (_, service, _, _) = await ReadyAsync();
        var error = await Assert.ThrowsAsync<NotFoundException>(() => Call(service, op, versionNo: 9));
        Assert.Equal(VersionNotFound, error.Message);
    }

    private static async Task ActiveJob(Op op)
    {
        var (store, service, _, _) = await ReadyAsync();
        store.Seed(PendingJob(50, GenerationJobOperation.RegenerateOutline));
        var error = await Assert.ThrowsAsync<ConflictException>(() => Call(service, op));
        Assert.Equal(ActiveJobMessage, error.Message);
    }

    private static async Task AlreadyApproved(Op op)
    {
        var (store, service, _, _) = await ReadyAsync();
        store.Items<StoryVersion>().Single().OutlineApprovedAt = DateTime.UtcNow;
        var error = await Assert.ThrowsAsync<ConflictException>(() => Call(service, op));
        Assert.Equal(ApprovedMessage, error.Message);
    }

    private static async Task NoSnapshot(Op op)
    {
        var (store, service, _, _) = await ReadyAsync();
        store.Items<StoryGenerationRequest>().Single().Status = GenerationInputStatus.InputBlocked;
        var error = await Assert.ThrowsAsync<ConflictException>(() => Call(service, op));
        Assert.Equal(NoSnapshotMessage, error.Message);
    }

    // GetVersions
    [Fact] public Task GetVersionsAsync_UnknownStory_ThrowsNotFound() => UnknownStory(Op.Versions);
    [Fact] public Task GetVersionsAsync_ParentManualEditorStory_ThrowsConflict() => EditorStory(Op.Versions);
    [Fact] public Task GetVersionsAsync_UnknownUser_ThrowsForbidden() => UnknownUser(Op.Versions);
    [Fact] public Task GetVersionsAsync_SuspendedParent_ThrowsForbidden() => Suspended(Op.Versions);
    [Fact] public Task GetVersionsAsync_UserNotChildOwner_ThrowsForbidden() => NotOwner(Op.Versions);
    [Fact] public Task GetVersionsAsync_ChildProfileDeleted_ThrowsForbidden() => ChildDeleted(Op.Versions);

    // GetVersion
    [Fact] public Task GetVersionAsync_UnknownStory_ThrowsNotFound() => UnknownStory(Op.Version);
    [Fact] public Task GetVersionAsync_ParentManualEditorStory_ThrowsConflict() => EditorStory(Op.Version);
    [Fact] public Task GetVersionAsync_UnknownUser_ThrowsForbidden() => UnknownUser(Op.Version);
    [Fact] public Task GetVersionAsync_SuspendedParent_ThrowsForbidden() => Suspended(Op.Version);
    [Fact] public Task GetVersionAsync_UserNotChildOwner_ThrowsForbidden() => NotOwner(Op.Version);
    [Fact] public Task GetVersionAsync_ChildProfileDeleted_ThrowsForbidden() => ChildDeleted(Op.Version);

    // Edit
    [Fact] public Task EditAsync_UnknownStory_ThrowsNotFound() => UnknownStory(Op.Edit);
    [Fact] public Task EditAsync_ParentManualEditorStory_ThrowsConflict() => EditorStory(Op.Edit);
    [Fact] public Task EditAsync_UnknownUser_ThrowsForbidden() => UnknownUser(Op.Edit);
    [Fact] public Task EditAsync_SuspendedParent_ThrowsForbidden() => Suspended(Op.Edit);
    [Fact] public Task EditAsync_StoryNotInOutlineReview_ThrowsConflict() => NotInReview(Op.Edit);
    [Fact] public Task EditAsync_VersionNoLongerCurrent_ThrowsConflict() => NotCurrent(Op.Edit);
    [Fact] public Task EditAsync_UnknownVersionNo_ThrowsNotFound() => UnknownVersion(Op.Edit);
    [Fact] public Task EditAsync_OutlineAlreadyApproved_ThrowsConflict() => AlreadyApproved(Op.Edit);
    [Fact] public Task EditAsync_NoAcceptedInputSnapshot_ThrowsConflict() => NoSnapshot(Op.Edit);

    [Fact]
    public async Task EditAsync_OutlineFailsSafetyGuardrail_ThrowsBadRequest()
    {
        var (store, service, _, _) = await ReadyAsync();
        var request = new StoryPlatform.Application.Features.Outline.DTOs.EditOutlineRequestDto
        {
            Title = "Tiêu đề mới", Opening = "Liên hệ bé qua email be.an@example.com nhé", Development = "Phát triển", Ending = "Kết thúc"
        };

        await Assert.ThrowsAsync<BadRequestException>(() => service.EditAsync(1, 1, 1, request));
        Assert.Single(store.Items<StoryVersion>());
    }

    // Regenerate
    [Fact] public Task RegenerateAsync_UnknownStory_ThrowsNotFound() => UnknownStory(Op.Regenerate);
    [Fact] public Task RegenerateAsync_ParentManualEditorStory_ThrowsConflict() => EditorStory(Op.Regenerate);
    [Fact] public Task RegenerateAsync_UnknownUser_ThrowsForbidden() => UnknownUser(Op.Regenerate);
    [Fact] public Task RegenerateAsync_SuspendedParent_ThrowsForbidden() => Suspended(Op.Regenerate);
    [Fact] public Task RegenerateAsync_UserNotChildOwner_ThrowsForbidden() => NotOwner(Op.Regenerate);
    [Fact] public Task RegenerateAsync_UnknownVersionNo_ThrowsNotFound() => UnknownVersion(Op.Regenerate);
    [Fact] public Task RegenerateAsync_OutlineAlreadyApproved_ThrowsConflict() => AlreadyApproved(Op.Regenerate);

    // Approve
    [Fact] public Task ApproveAsync_UnknownStory_ThrowsNotFound() => UnknownStory(Op.Approve);
    [Fact] public Task ApproveAsync_ParentManualEditorStory_ThrowsConflict() => EditorStory(Op.Approve);
    [Fact] public Task ApproveAsync_UserNotChildOwner_ThrowsForbidden() => NotOwner(Op.Approve);
    [Fact] public Task ApproveAsync_StoryNotInOutlineReview_ThrowsConflict() => NotInReview(Op.Approve);
    [Fact] public Task ApproveAsync_VersionNoLongerCurrent_ThrowsConflict() => NotCurrent(Op.Approve);
    [Fact] public Task ApproveAsync_UnknownVersionNo_ThrowsNotFound() => UnknownVersion(Op.Approve);
    [Fact] public Task ApproveAsync_ActiveOutlineJob_ThrowsConflict() => ActiveJob(Op.Approve);
    [Fact] public Task ApproveAsync_NoAcceptedInputSnapshot_ThrowsConflict() => NoSnapshot(Op.Approve);

    // Reject
    [Fact] public Task RejectAsync_UnknownStory_ThrowsNotFound() => UnknownStory(Op.Reject);
    [Fact] public Task RejectAsync_ParentManualEditorStory_ThrowsConflict() => EditorStory(Op.Reject);
    [Fact] public Task RejectAsync_UnknownUser_ThrowsForbidden() => UnknownUser(Op.Reject);
    [Fact] public Task RejectAsync_SuspendedParent_ThrowsForbidden() => Suspended(Op.Reject);
    [Fact] public Task RejectAsync_StoryNotInOutlineReview_ThrowsConflict() => NotInReview(Op.Reject);
    [Fact] public Task RejectAsync_VersionNoLongerCurrent_ThrowsConflict() => NotCurrent(Op.Reject);
    [Fact] public Task RejectAsync_UnknownVersionNo_ThrowsNotFound() => UnknownVersion(Op.Reject);
    [Fact] public Task RejectAsync_ActiveOutlineJob_ThrowsConflict() => ActiveJob(Op.Reject);

    // RetryInitial (valid start: Draft story whose initial job failed)
    private static Store FailedInitial()
    {
        var store = OutlineServiceTests.Seed();
        store.Items<StoryGenerationJob>().Single().Status = GenerationJobStatus.Failed;
        return store;
    }

    [Fact]
    public async Task RetryInitialAsync_OperationKeyShorterThanEight_ThrowsBadRequest()
    {
        var error = await Assert.ThrowsAsync<BadRequestException>(() => Service(FailedInitial()).RetryInitialAsync(1, 1, Retry("short")));
        Assert.Contains("OperationKey", error.Message);
    }

    [Fact]
    public async Task RetryInitialAsync_UnknownStory_ThrowsNotFound()
    {
        var error = await Assert.ThrowsAsync<NotFoundException>(() => Service(FailedInitial()).RetryInitialAsync(1, 999, Retry("retry-key-0001")));
        Assert.Equal(StoryNotFound, error.Message);
    }

    [Fact]
    public async Task RetryInitialAsync_ParentManualEditorStory_ThrowsConflict()
    {
        var store = FailedInitial();
        var story = store.Items<Story>().Single();
        story.Source = StorySource.Manual;
        story.CreateOperationId = "manual-create-1";
        var error = await Assert.ThrowsAsync<ConflictException>(() => Service(store).RetryInitialAsync(1, 1, Retry("retry-key-0001")));
        Assert.Equal("PARENT_MANUAL_USE_AUTHORING_API", error.Message);
    }

    [Fact]
    public async Task RetryInitialAsync_UnknownUser_ThrowsForbidden()
    {
        var error = await Assert.ThrowsAsync<ForbiddenException>(() => Service(FailedInitial()).RetryInitialAsync(77, 1, Retry("retry-key-0001")));
        Assert.Equal(ForbiddenMessage, error.Message);
    }

    [Fact]
    public async Task RetryInitialAsync_SuspendedParent_ThrowsForbidden()
    {
        var store = FailedInitial();
        store.Items<UserAccount>().Single().Status = AccountStatus.Suspended;
        var error = await Assert.ThrowsAsync<ForbiddenException>(() => Service(store).RetryInitialAsync(1, 1, Retry("retry-key-0001")));
        Assert.Equal(ForbiddenMessage, error.Message);
    }

    [Fact]
    public async Task RetryInitialAsync_UserNotChildOwner_ThrowsForbidden()
    {
        var store = FailedInitial();
        store.Seed(new UserAccount { Id = 2, Role = UserRole.User, Status = AccountStatus.Active });
        var error = await Assert.ThrowsAsync<ForbiddenException>(() => Service(store).RetryInitialAsync(2, 1, Retry("retry-key-0001")));
        Assert.Equal(ForbiddenMessage, error.Message);
    }

    [Fact]
    public async Task RetryInitialAsync_NoAcceptedInputSnapshot_ThrowsConflict()
    {
        var store = FailedInitial();
        store.Items<StoryGenerationRequest>().Single().Status = GenerationInputStatus.InputBlocked;
        var error = await Assert.ThrowsAsync<ConflictException>(() => Service(store).RetryInitialAsync(1, 1, Retry("retry-key-0001")));
        Assert.Equal(NoSnapshotMessage, error.Message);
    }

    // ProcessNext: the job's story disappeared before generation. The internal
    // InvalidOperationException("STORY_NOT_FOUND") is not an app exception, so the job
    // fails with the masked public code.
    [Fact]
    public async Task ProcessNextAsync_StoryMissing_FailsTheJobWithMaskedCode()
    {
        var store = OutlineServiceTests.Seed();
        store.Items<StoryGenerationJob>().Single().StoryId = 999;
        var finalizer = new CapturingFinalizer(store);

        Assert.True(await Service(store, new ScriptedAIClient(), finalizer).ProcessNextAsync());

        Assert.Equal("OUTLINE_GENERATION_FAILED", finalizer.ErrorCode);
        Assert.Equal(GenerationJobStatus.Failed, store.Items<StoryGenerationJob>().Single().Status);
    }
}
