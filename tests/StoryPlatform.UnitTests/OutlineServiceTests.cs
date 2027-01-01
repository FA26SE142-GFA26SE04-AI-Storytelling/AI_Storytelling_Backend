using System.Linq.Expressions;
using System.Text.Json;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AIStoryInput.Guardrails;
using StoryPlatform.Application.Features.AIStoryInput.Models;
using System.Text.Json.Nodes;
using StoryPlatform.Application.Features.Outline.DTOs;
using StoryPlatform.Application.Features.Outline.Guardrails;
using StoryPlatform.Application.Features.Outline.Interfaces;
using StoryPlatform.Application.Features.Outline.Services;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Contracts.AI.Responses;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Moq;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed class OutlineServiceTests
{
    [Theory]
    [InlineData(GenerationJobStatus.Pending)]
    [InlineData(GenerationJobStatus.Processing)]
    [InlineData(GenerationJobStatus.Completed)]
    public async Task Progress_does_not_expose_a_previous_failure_after_retry(GenerationJobStatus status)
    {
        var store=Seed();var first=store.Items<StoryGenerationJob>().Single();
        first.Status=GenerationJobStatus.Failed;first.ErrorCode="OUTLINE_GENERATION_FAILED";first.CompletedAt=DateTime.UtcNow.AddMinutes(5);
        store.Seed(new StoryGenerationJob {Id=first.Id+1,StoryId=1,Operation=GenerationJobOperation.GenerateOutline,Status=status});
        var progress=await Service(store).GetCurrentAsync(1,1);
        Assert.Null(progress.LastErrorCode);
        Assert.Equal(status==GenerationJobStatus.Completed?null:status.ToString().ToLowerInvariant(),progress.ActiveJobStatus);
    }

    [Fact]
    public async Task Outline_progress_excludes_content_jobs_and_old_outline_errors_after_handoff()
    {
        var store=Seed();var service=Service(store);await service.ProcessNextAsync();
        await service.ApproveAsync(1,1,1,new ApproveOutlineRequestDto {ApprovalKey="status-handoff-1"});
        store.Seed(new StoryGenerationJob {Id=100,StoryId=1,Operation=GenerationJobOperation.RegenerateOutline,Status=GenerationJobStatus.Failed,ErrorCode="OUTLINE_GENERATION_FAILED"});
        var progress=await service.GetCurrentAsync(1,1);
        Assert.Null(progress.ActiveOperation);Assert.Null(progress.ActiveJobStatus);Assert.Null(progress.LastErrorCode);
    }

    [Fact]
    public async Task Outline_progress_reports_a_real_terminal_failure()
    {
        var store=Seed();var job=store.Items<StoryGenerationJob>().Single();job.Status=GenerationJobStatus.Failed;job.ErrorCode="OUTLINE_GENERATION_FAILED";
        Assert.Equal(job.ErrorCode,(await Service(store).GetCurrentAsync(1,1)).LastErrorCode);
    }
    [Fact]
    public async Task Creator_CanGenerateEditAndApproveOutlineWithoutAChild()
    {
        var store = Seed();
        store.Items<UserAccount>().Single().Role = UserRole.ContentCreator;
        CreatorGenerationTestContext.Configure(store.Items<Story>().Single(), store.Items<StoryGenerationRequest>().Single());
        var service = Service(store);
        Assert.True(await service.ProcessNextAsync());
        Assert.Equal(StoryStatus.OutlineReview, store.Items<Story>().Single().Status);
        await Assert.ThrowsAsync<NotFoundException>(() => service.GetCurrentAsync(99, 1));
        var outline = store.Items<StoryVersion>().Single();
        await service.ApproveAsync(1, 1, outline.VersionNo, new ApproveOutlineRequestDto { ApprovalKey = "creator-approve-001" });
        Assert.Contains(store.Items<StoryGenerationJob>(), job => job.Operation == GenerationJobOperation.GenerateContent);
        Assert.Null(store.Items<Story>().Single().ChildProfileId);
    }

    [Fact]
    public async Task Approved_outline_cannot_be_edited_or_regenerated_after_content_handoff()
    {
        var db = Seed();
        var service = Service(db);
        await service.ProcessNextAsync();
        await service.ApproveAsync(1, 1, 1, new ApproveOutlineRequestDto { ApprovalKey = "approval-pinned-1" });
        await Assert.ThrowsAsync<ConflictException>(() => service.EditAsync(1, 1, 1,
            new EditOutlineRequestDto { Title = "Changed", Opening = "Opening", Development = "Development", Ending = "Ending" }));
        await Assert.ThrowsAsync<ConflictException>(() => service.RegenerateAsync(1, 1, 1,
            new RegenerateOutlineRequestDto { OperationKey = "regenerate-pinned-1" }));
        Assert.Single(db.Items<StoryVersion>());
    }

    private static void SeedRegenerations(FakeUnitOfWork store, params GenerationJobStatus[] statuses)
    {
        var id = 500;
        foreach (var status in statuses)
            store.Seed(new StoryGenerationJob { Id = id++, StoryId = 1, Operation = GenerationJobOperation.RegenerateOutline, Status = status });
    }

    [Fact]
    public async Task Regenerate_after_three_counted_regenerations_is_rejected_and_progress_shows_the_limit()
    {
        var store = Seed();
        var service = Service(store);
        await service.ProcessNextAsync();
        // Lần bị lỗi kỹ thuật hoặc bị huỷ không tính vào giới hạn.
        SeedRegenerations(store, GenerationJobStatus.Completed, GenerationJobStatus.Failed, GenerationJobStatus.Cancelled,
            GenerationJobStatus.Completed, GenerationJobStatus.Completed);

        var progress = await service.GetCurrentAsync(1, 1);
        Assert.Equal((3, 3, 0), (progress.Regeneration!.Used, progress.Regeneration.Limit, progress.Regeneration.Remaining));

        var error = await Assert.ThrowsAsync<ConflictException>(() => service.RegenerateAsync(1, 1, 1,
            new RegenerateOutlineRequestDto { OperationKey = "regenerate-over-limit" }));
        Assert.StartsWith("REGENERATION_LIMIT_REACHED", error.Message);
        Assert.DoesNotContain(store.Items<StoryGenerationJob>(), job => job.OperationKey == "regenerate-over-limit");
    }

    [Fact]
    public async Task Regenerate_uses_the_limit_configured_by_the_administrator()
    {
        var store = Seed();
        var settings = new Moq.Mock<StoryPlatform.Application.Features.PlanBenefits.Interfaces.IPlanSettingsProvider>();
        settings.Setup(provider => provider.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PlanSettings { OutlineRegenerationLimit = 4 });
        var service = new OutlineService(store, new FakeAIClient(), new RuleBasedOutlineReviewGuardrail(),
            new FakeFailureFinalizer(store), planSettings: settings.Object);
        await service.ProcessNextAsync();
        SeedRegenerations(store, GenerationJobStatus.Completed, GenerationJobStatus.Completed, GenerationJobStatus.Completed);

        var progress = await service.RegenerateAsync(1, 1, 1, new RegenerateOutlineRequestDto { OperationKey = "regenerate-fourth" });

        Assert.Contains(store.Items<StoryGenerationJob>(), job => job.OperationKey == "regenerate-fourth");
        Assert.Equal((4, 4, 0), (progress.Regeneration!.Used, progress.Regeneration.Limit, progress.Regeneration.Remaining));
    }

    [Fact]
    public async Task ProcessNext_OpensAiUsageContextForJob()
    {
        var unitOfWork = Seed();
        var job = unitOfWork.Items<StoryGenerationJob>().Single();
        var ai = new ContextCapturingAIClient();

        Assert.True(await Service(unitOfWork, ai).ProcessNextAsync());

        Assert.Equal((job.StoryId, (int?)job.Id), ai.Captured);
        Assert.Null(AiUsageContext.Current);
    }

    [Fact]
    public async Task Worker_creates_only_one_current_outline_version()
    {
        var unitOfWork = Seed();
        var service = Service(unitOfWork);

        Assert.True(await service.ProcessNextAsync());

        var version = Assert.Single(unitOfWork.Items<StoryVersion>());
        Assert.Equal(VersionEditType.Initial, version.EditType);
        Assert.True(version.IsCurrent);
        Assert.Null(version.Content);
        Assert.Equal(StoryStatus.OutlineReview, unitOfWork.Items<Story>().Single().Status);
        var job = unitOfWork.Items<StoryGenerationJob>().Single();
        Assert.Equal(GenerationJobStatus.Completed, job.Status);
        Assert.Equal(JobStage.OutlineGenerated, job.Stage);
        Assert.Equal(version.Id, job.StoryVersionId);
    }

    [Fact]
    public async Task Human_edit_preserves_v1_and_creates_current_v2()
    {
        var unitOfWork = Seed();
        var service = Service(unitOfWork);
        await service.ProcessNextAsync();

        var edited = await service.EditAsync(1, 1, 1, new EditOutlineRequestDto
        {
            Title = "Tiêu đề mới",
            Opening = "Mở đầu mới",
            Development = "Phát triển mới",
            Ending = "Kết thúc mới"
        });

        Assert.Equal(2, edited.VersionNo);
        Assert.Equal(VersionEditType.HumanEdited.ToString(), edited.EditType);
        var versions = unitOfWork.Items<StoryVersion>().OrderBy(item => item.VersionNo).ToArray();
        Assert.False(versions[0].IsCurrent);
        Assert.True(versions[1].IsCurrent);
        Assert.Null(versions[1].Content);
    }

    // ---------- Bài học ở bước dàn ý ----------

    [Theory]
    [InlineData("  Bạn bè biết chia sẻ thì cùng vui.  ", "Bạn bè biết chia sẻ thì cùng vui.")]
    [InlineData("", "Biết chia sẻ")] // AI không trả bài học: giữ bài học người dùng đã nhập
    public async Task Generated_outline_saves_the_lesson(string fromAi, string expected)
    {
        var store = Seed();
        await Service(store, new FakeAIClient(fromAi)).ProcessNextAsync();

        Assert.Equal(expected, store.Items<StoryVersion>().Single().Lesson);
        Assert.Equal(expected, (await Service(store).GetVersionAsync(1, 1, 1)).Lesson);
    }

    [Theory]
    [InlineData(null, "Bài học của AI")] // client cũ không gửi bài học
    [InlineData("  Chia sẻ làm cả hai cùng vui. ", "Chia sẻ làm cả hai cùng vui.")]
    public async Task Outline_edit_changes_the_lesson_only_when_it_is_sent(string? sent, string expected)
    {
        var store = Seed();
        var service = Service(store, new FakeAIClient("Bài học của AI"));
        await service.ProcessNextAsync();

        var edited = await service.EditAsync(1, 1, 1, LessonEdit(sent));

        Assert.Equal(expected, edited.Lesson);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("Gọi cho bạn ở child@example.com")]
    public async Task Outline_edit_rejects_an_empty_or_unsafe_lesson(string lesson)
    {
        var store = Seed();
        var service = Service(store);
        await service.ProcessNextAsync();

        await Assert.ThrowsAsync<BadRequestException>(() => service.EditAsync(1, 1, 1, LessonEdit(lesson)));

        Assert.Single(store.Items<StoryVersion>());
    }

    private static EditOutlineRequestDto LessonEdit(string? lesson) => new()
    {
        Title = "Tiêu đề mới", Opening = "Mở đầu mới", Development = "Phát triển mới", Ending = "Kết thúc mới", Lesson = lesson
    };

    // ---------- Mở lại dàn ý đã duyệt khi phần người dùng sửa làm nội dung bị chặn (mục 13.1) ----------

    private static EditOutlineRequestDto OutlineEdit(string opening = "Mở đầu mới") => new()
    {
        Title = "Tiêu đề mới", Opening = opening, Development = "Phát triển mới", Ending = "Kết thúc mới"
    };

    /// <summary>Dàn ý người dùng sửa (phiên bản 2) đã duyệt, job nội dung của nó đã kết thúc theo tham số.</summary>
    private static async Task<(FakeUnitOfWork Store, OutlineService Service)> ApprovedEditAsync(
        GenerationJobStatus status = GenerationJobStatus.Failed, GenerationFailureSource? source = GenerationFailureSource.User)
    {
        var unitOfWork = Seed();
        var service = Service(unitOfWork);
        await service.ProcessNextAsync();
        await service.EditAsync(1, 1, 1, OutlineEdit());
        await service.ApproveAsync(1, 1, 2, new ApproveOutlineRequestDto { ApprovalKey = "approve-0001" });
        var job = unitOfWork.Items<StoryGenerationJob>().Single(item => item.Operation == GenerationJobOperation.GenerateContent);
        job.Status = status;
        job.FailureSource = source;
        job.ErrorCode = status == GenerationJobStatus.Failed ? "MODERATION_HARD_BLOCK" : null;
        return (unitOfWork, service);
    }

    [Fact]
    public async Task Edit_ApprovedOutlineBlockedByUserEdit_ReopensAndCanBeApprovedAgain()
    {
        var (store, service) = await ApprovedEditAsync();

        var reopened = await service.EditAsync(1, 1, 2, OutlineEdit("Mở đầu đã sửa"));

        Assert.Equal((3, "HumanEdited", (DateTime?)null), (reopened.VersionNo, reopened.EditType, reopened.OutlineApprovedAt));
        Assert.Equal(3, Assert.Single(store.Items<StoryVersion>(), item => item.IsCurrent).VersionNo);

        var progress = await service.ApproveAsync(1, 1, 3, new ApproveOutlineRequestDto { ApprovalKey = "approve-0002" });

        Assert.NotNull(progress.CurrentVersion!.OutlineApprovedAt);
        Assert.Equal(2, store.Items<StoryGenerationJob>().Count(item => item.Operation == GenerationJobOperation.GenerateContent));
    }

    [Fact]
    public async Task Edit_ReopenWithoutAnyChange_Throws409()
    {
        var (store, service) = await ApprovedEditAsync();

        var error = await Assert.ThrowsAsync<ConflictException>(() => service.EditAsync(1, 1, 2, OutlineEdit(" Mở đầu mới ")));

        Assert.Equal("OUTLINE_NOT_CHANGED", error.ErrorCode);
        Assert.Equal(2, store.Items<StoryVersion>().Count);
    }

    [Theory]
    [InlineData(GenerationJobStatus.Failed, GenerationFailureSource.System)]
    [InlineData(GenerationJobStatus.Failed, GenerationFailureSource.Unknown)]
    [InlineData(GenerationJobStatus.Failed, null)]
    [InlineData(GenerationJobStatus.Processing, null)]
    [InlineData(GenerationJobStatus.WaitingForModeration, null)]
    public async Task Edit_ApprovedOutlineNotBlockedByUser_StaysLocked(GenerationJobStatus status, GenerationFailureSource? source)
    {
        var (store, service) = await ApprovedEditAsync(status, source);

        await Assert.ThrowsAsync<ConflictException>(() => service.EditAsync(1, 1, 2, OutlineEdit("Mở đầu đã sửa")));

        Assert.Equal(2, store.Items<StoryVersion>().Count);
    }

    [Fact]
    public async Task Edit_RetryAlreadyRunningAfterUserFailure_StaysLocked()
    {
        var (store, service) = await ApprovedEditAsync();
        store.Seed(new StoryGenerationJob
        {
            Id = 900, StoryId = 1, Operation = GenerationJobOperation.GenerateContent, Status = GenerationJobStatus.Pending,
            BaseStoryVersionId = store.Items<StoryVersion>().Single(item => item.IsCurrent).Id
        });

        await Assert.ThrowsAsync<ConflictException>(() => service.EditAsync(1, 1, 2, OutlineEdit("Mở đầu đã sửa")));
    }

    [Fact]
    public async Task Edit_OutlineThatAlreadyHasContent_StaysLocked()
    {
        var (store, service) = await ApprovedEditAsync();
        store.Items<StoryVersion>().Single(item => item.IsCurrent).Content = "{}";

        await Assert.ThrowsAsync<ConflictException>(() => service.EditAsync(1, 1, 2, OutlineEdit("Mở đầu đã sửa")));
    }

    [Fact]
    public async Task Approval_without_supervision_relationship_throws_forbidden()
    {
        var unitOfWork = Seed(includeApprovePermission: false);
        var service = Service(unitOfWork);
        await service.ProcessNextAsync();

        // User 99 không có quan hệ giám sát với hồ sơ trẻ của story
        await Assert.ThrowsAsync<ForbiddenException>(() => service.ApproveAsync(
            99, 1, 1, new ApproveOutlineRequestDto { ApprovalKey = "approve-0001" }));

        Assert.DoesNotContain(unitOfWork.Items<StoryGenerationJob>(),
            item => item.Operation == GenerationJobOperation.GenerateContent);
    }

    [Fact]
    public async Task Approval_succeeds_for_supervisor_even_without_explicit_approve_permission()
    {
        var unitOfWork = Seed(includeApprovePermission: false);
        var service = Service(unitOfWork);
        await service.ProcessNextAsync();

        // User 1 có quan hệ giám sát nhưng không có permission ApproveStory riêng -> vẫn duyệt thành công
        var result = await service.ApproveAsync(
            1, 1, 1, new ApproveOutlineRequestDto { ApprovalKey = "approve-0001" });

        Assert.NotNull(result);
        Assert.Contains(unitOfWork.Items<StoryGenerationJob>(),
            item => item.Operation == GenerationJobOperation.GenerateContent);
    }

    [Fact]
    public async Task Approval_marks_exact_version_and_creates_content_handoff()
    {
        var unitOfWork = Seed();
        var service = Service(unitOfWork);
        await service.ProcessNextAsync();

        await service.ApproveAsync(1, 1, 1, new ApproveOutlineRequestDto { ApprovalKey = "approve-0001" });

        var version = unitOfWork.Items<StoryVersion>().Single();
        Assert.Equal(1, version.OutlineApprovedByUserId);
        Assert.NotNull(version.OutlineApprovedAt);
        var handoff = Assert.Single(unitOfWork.Items<StoryGenerationJob>(),
            item => item.Operation == GenerationJobOperation.GenerateContent);
        Assert.Equal(version.Id, handoff.BaseStoryVersionId);
        Assert.Null(handoff.StoryVersionId);
        Assert.Equal(JobStage.ContentPending, handoff.Stage);
        Assert.Equal(GenerationJobStatus.Pending, handoff.Status);
        Assert.True(unitOfWork.LockCount > 0);
    }

    [Fact]
    public async Task Worker_reclaims_processing_job_after_lease_expired()
    {
        var unitOfWork = Seed();
        var job = unitOfWork.Items<StoryGenerationJob>().Single();
        job.Status = GenerationJobStatus.Processing;
        job.Stage = JobStage.OutlineGenerating;
        job.LeaseExpiresAt = DateTime.UtcNow.AddMinutes(-1);

        Assert.True(await Service(unitOfWork).ProcessNextAsync());

        Assert.Equal(GenerationJobStatus.Completed, job.Status);
        Assert.Null(job.LeaseExpiresAt);
        Assert.Single(unitOfWork.Items<StoryVersion>());
    }

    [Fact]
    public async Task Regenerate_passes_previous_outline_to_ai_and_creates_ai_regenerated_v2()
    {
        var store = Seed();
        var aiClient = new SequencedOutlineAIClient();
        var service = Service(store, aiClient);

        Assert.True(await service.ProcessNextAsync());
        Assert.Null(aiClient.Requests[0].PreviousTitle);
        Assert.Null(aiClient.Requests[0].PreviousOutline);

        var queued = await service.RegenerateAsync(1, 1, 1, new RegenerateOutlineRequestDto { OperationKey = "regen-outline-001" });
        Assert.Equal("regenerate_outline", queued.ActiveOperation);
        Assert.Equal("pending", queued.ActiveJobStatus);
        Assert.Equal((1, 3, 2), (queued.Regeneration!.Used, queued.Regeneration.Limit, queued.Regeneration.Remaining));

        Assert.True(await service.ProcessNextAsync());

        Assert.Equal(2, aiClient.Requests.Count);
        Assert.Equal("Cáo nhỏ tốt bụng", aiClient.Requests[1].PreviousTitle);
        Assert.Equal(new StoryOutlineDto("Mở đầu", "Phát triển", "Kết thúc"), aiClient.Requests[1].PreviousOutline);

        var versions = store.Items<StoryVersion>().OrderBy(v => v.VersionNo).ToArray();
        Assert.Equal(2, versions.Length);
        Assert.False(versions[0].IsCurrent);
        Assert.True(versions[1].IsCurrent);
        Assert.Equal(VersionEditType.AiRegenerated, versions[1].EditType);
        Assert.Equal("Thỏ trắng dũng cảm", versions[1].Title);
    }

    private static async Task RewriteAsync(OutlineService service, int versionNo, bool keepTitle = true, string? wish = null)
    {
        await service.RegenerateAsync(1, 1, versionNo, new RegenerateOutlineRequestDto
        { OperationKey = $"regen-keep-{versionNo}", KeepTitle = keepTitle, Instruction = wish });
        Assert.True(await service.ProcessNextAsync());
    }

    [Fact]
    public async Task Rewrite_that_keeps_the_title_saves_new_events_under_the_same_title()
    {
        var store = Seed();
        var ai = new SequencedOutlineAIClient();
        var service = Service(store, ai);
        await service.ProcessNextAsync();
        Assert.False(ai.Requests[0].KeepTitle);

        await RewriteAsync(service, 1);

        Assert.True(ai.Requests[1].KeepTitle);
        var current = store.Items<StoryVersion>().Single(v => v.IsCurrent);
        // AI trả tên khác thì máy chủ vẫn giữ đúng tên cũ, ở cả dàn ý lẫn truyện.
        Assert.Equal(("Cáo nhỏ tốt bụng", "Phát triển mới"), (current.Title, current.OutlineDevelopment));
        Assert.Equal("Cáo nhỏ tốt bụng", store.Items<Story>().Single().Title);

        await RewriteAsync(service, 2, keepTitle: false);
        Assert.Equal("Thỏ trắng dũng cảm", store.Items<Story>().Single().Title);
    }

    [Fact]
    public async Task Checked_parts_are_shown_only_while_they_still_describe_the_current_outline()
    {
        var store = Seed();
        var service = Service(store, new SequencedOutlineAIClient { CheckedParts = ["topic", "characters", "lesson", "title"] });
        await service.ProcessNextAsync();
        Assert.Null((await service.GetCurrentAsync(1, 1)).CheckedParts);

        await RewriteAsync(service, 1);
        Assert.Equal(["topic", "characters", "lesson", "title"], (await service.GetCurrentAsync(1, 1)).CheckedParts);

        // Người dùng tự sửa: bản mới chưa ai soát.
        await service.EditAsync(1, 1, 2, LessonEdit("Biết nói lời xin lỗi"));
        Assert.Null((await service.GetCurrentAsync(1, 1)).CheckedParts);

        await RewriteAsync(service, 3);
        Assert.NotNull((await service.GetCurrentAsync(1, 1)).CheckedParts);
        // Đổi nhân vật sau khi soát: kết quả cũ không còn đúng.
        await service.UpdateStoryElementsAsync(1, 1, new UpdateStoryElementsRequestDto { VersionNo = 4, Characters = ["Mít", "Na"] });
        Assert.Null((await service.GetCurrentAsync(1, 1)).CheckedParts);
    }

    [Fact]
    public async Task Idea_and_lesson_the_user_entered_come_with_the_outline_for_comparison()
    {
        var service = Service(Seed());
        await service.ProcessNextAsync();
        await service.EditAsync(1, 1, 1, LessonEdit("Biết nói lời xin lỗi"));
        var elements = (await service.GetCurrentAsync(1, 1)).StoryElements!;
        // Vẫn là chữ người dùng nhập ở bước ý tưởng, không phải bài học đã sửa trong dàn ý.
        Assert.Equal("Biết chia sẻ", elements.Lesson);
        Assert.False(string.IsNullOrWhiteSpace(elements.Topic));
    }

    [Fact]
    public async Task Rewrite_from_an_ai_service_that_does_not_check_shows_nothing()
    {
        var store = Seed();
        var service = Service(store, new SequencedOutlineAIClient());
        await service.ProcessNextAsync();
        await RewriteAsync(service, 1);
        Assert.Null((await service.GetCurrentAsync(1, 1)).CheckedParts);
    }

    [Fact]
    public async Task Rewrite_sends_the_lesson_the_user_edited_not_the_one_from_the_idea()
    {
        var store = Seed();
        var ai = new SequencedOutlineAIClient();
        var service = Service(store, ai);
        await service.ProcessNextAsync();
        await RewriteAsync(service, 1);
        // Chưa ai sửa: vẫn là bài học ở bước ý tưởng, không phải câu AI diễn giải.
        Assert.Equal("Biết chia sẻ", ai.Requests.Last().StoryParameters.Lesson);

        await service.EditAsync(1, 1, 2, LessonEdit("Biết nói lời xin lỗi"));
        await RewriteAsync(service, 3);
        Assert.Equal("Biết nói lời xin lỗi", ai.Requests.Last().StoryParameters.Lesson);
        // Lần viết lại sau vẫn nhớ bài học người dùng đã sửa.
        await RewriteAsync(service, 4);
        Assert.Equal("Biết nói lời xin lỗi", ai.Requests.Last().StoryParameters.Lesson);
    }

    [Fact]
    public async Task Rewrite_sends_earlier_ai_outlines_so_events_do_not_come_back()
    {
        var store = Seed();
        var ai = new SequencedOutlineAIClient();
        var service = Service(store, ai);
        await service.ProcessNextAsync();
        await RewriteAsync(service, 1);
        Assert.Null(ai.Requests.Last().EarlierOutlines);

        await RewriteAsync(service, 2);
        Assert.Equal([new StoryOutlineDto("Mở đầu", "Phát triển", "Kết thúc")], ai.Requests.Last().EarlierOutlines);
    }

    [Fact]
    public async Task Rewrite_with_a_wish_edits_the_current_outline_and_sends_no_earlier_ones()
    {
        var store = Seed();
        var ai = new SequencedOutlineAIClient();
        var service = Service(store, ai);
        await service.ProcessNextAsync();
        await RewriteAsync(service, 1);
        await RewriteAsync(service, 2, wish: "Kết thúc vui hơn");

        Assert.Null(ai.Requests.Last().EarlierOutlines);
        Assert.Equal((true, "Kết thúc vui hơn"), (ai.Requests.Last().KeepTitle, ai.Requests.Last().RevisionInstruction));
    }

    [Fact]
    public async Task Title_naming_a_removed_character_cannot_be_kept_and_costs_nothing()
    {
        var store = Seed();
        var service = Service(store);
        await service.ProcessNextAsync();
        await service.UpdateStoryElementsAsync(1, 1, Elements("Cáo Nhỏ – tinh nghịch", "Na"));
        await service.UpdateStoryElementsAsync(1, 1, Elements("Mít", "Na"));

        var error = await Assert.ThrowsAsync<ConflictException>(() => service.RegenerateAsync(1, 1, 1,
            new RegenerateOutlineRequestDto { OperationKey = "regen-0001", KeepTitle = true }));

        Assert.Contains("Cáo Nhỏ", error.Message);
        Assert.DoesNotContain(store.Items<StoryGenerationJob>(), x => x.Operation == GenerationJobOperation.RegenerateOutline);
        // Không giữ tên thì viết lại bình thường.
        await RewriteAsync(service, 1, keepTitle: false);
    }

    [Theory]
    [InlineData("OUTLINE_TITLE_NOT_FIT", "tên truyện")]
    [InlineData("OUTLINE_RELATION_NOT_MET", "bài học")]
    public void Drift_reasons_are_explained_in_vietnamese(string code, string expected)
    {
        Assert.Contains(expected, UserFacingMessages.Translate(code));
        Assert.Contains("không tính lượt", UserFacingMessages.Translate(code));
    }

    [Fact]
    public async Task Failed_initial_outline_can_be_retried_idempotently()
    {
        var unitOfWork = Seed();
        var failed = unitOfWork.Items<StoryGenerationJob>().Single();
        failed.Status = GenerationJobStatus.Failed;
        failed.Stage = JobStage.OutlineFailed;

        var service = Service(unitOfWork);
        var request = new RetryOutlineRequestDto { OperationKey = "retry-initial-0001" };
        await service.RetryInitialAsync(1, 1, request);
        await service.RetryInitialAsync(1, 1, request);

        var retry = Assert.Single(unitOfWork.Items<StoryGenerationJob>(),
            item => item.OperationKey == request.OperationKey);
        Assert.Equal(GenerationJobStatus.Pending, retry.Status);
        Assert.Equal(JobStage.OutlinePending, retry.Stage);
    }

    [Fact]
    public async Task Vietnamese_policy_match_term_blocks_human_edit()
    {
        var unitOfWork = Seed();
        await Service(unitOfWork).ProcessNextAsync();
        var context = new AIStoryInputContextSnapshot(
            1, "6-8", 2, "level_2", "vi", 700, "always_manual", [], [], [], ["violence"],
            BlockedCategoryTerms: ["bạo lực"], ConsentRecordedAt: DateTime.UtcNow);
        unitOfWork.Items<StoryGenerationRequest>().Single().ContextSnapshotJson =
            JsonSerializer.Serialize(context, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        await Assert.ThrowsAsync<BadRequestException>(() => Service(unitOfWork).EditAsync(1, 1, 1,
            new EditOutlineRequestDto
            {
                Title = "Một cuộc phiêu lưu bạo lực",
                Opening = "Mở đầu",
                Development = "Phát triển",
                Ending = "Kết thúc"
            }));
    }

    [Fact]
    public async Task Generation_failure_is_finalized_by_separate_finalizer()
    {
        var unitOfWork = Seed();

        Assert.True(await Service(unitOfWork, new ThrowingAIClient()).ProcessNextAsync());

        var job = unitOfWork.Items<StoryGenerationJob>().Single();
        Assert.Equal(GenerationJobStatus.Failed, job.Status);
        Assert.Equal("OUTLINE_GENERATION_FAILED", job.ErrorCode);
        Assert.Null(job.LeaseExpiresAt);
    }

    [Fact]
    public async Task Persistence_failure_finalizes_using_last_committed_claim_token()
    {
        var unitOfWork = Seed();
        unitOfWork.FailCommitNumber = 2;
        var finalizer = new RecordingFailureFinalizer();
        var service = Service(unitOfWork, failureFinalizer: finalizer);

        Assert.True(await service.ProcessNextAsync());

        Assert.Equal(unitOfWork.CommittedJobTokens.Single(), finalizer.ExpectedConcurrencyToken);
        Assert.NotEqual(unitOfWork.Items<StoryGenerationJob>().Single().ConcurrencyToken,
            finalizer.ExpectedConcurrencyToken);
    }

    [Fact]
    public async Task Unsafe_human_edit_does_not_create_version()
    {
        var unitOfWork = Seed();
        var service = Service(unitOfWork);
        await service.ProcessNextAsync();

        await Assert.ThrowsAsync<BadRequestException>(() => service.EditAsync(1, 1, 1, new EditOutlineRequestDto
        {
            Title = "Liên hệ child@example.com",
            Opening = "A",
            Development = "B",
            Ending = "C"
        }));

        Assert.Single(unitOfWork.Items<StoryVersion>());
    }

    private static OutlineService Service(
        FakeUnitOfWork unitOfWork,
        IAIStoryGenerationClient? aiClient = null,
        IOutlineJobFailureFinalizer? failureFinalizer = null,
        bool withInputGuardrail = true) =>
        new(unitOfWork, aiClient ?? new FakeAIClient(), new RuleBasedOutlineReviewGuardrail(),
            failureFinalizer ?? new FakeFailureFinalizer(unitOfWork),
            inputGuardrail: withInputGuardrail ? new RuleBasedInputGuardrail() : null);

    private static UpdateStoryElementsRequestDto Elements(params string[] characters) =>
        new() { VersionNo = 1, Characters = characters, Setting = "  Sân   trường  " };

    [Fact]
    public async Task Story_elements_edit_keeps_history_and_blocks_approval_until_outline_is_refreshed()
    {
        var unitOfWork = Seed();
        var service = Service(unitOfWork);
        await service.ProcessNextAsync();

        var progress = await service.UpdateStoryElementsAsync(1, 1, Elements(" Mít – cậu bé tò mò ", "Na – cô bé chăm chỉ"));

        Assert.Equal(["Mít – cậu bé tò mò", "Na – cô bé chăm chỉ"], progress.StoryElements!.Characters);
        Assert.Equal("Sân trường", progress.StoryElements.Setting);
        Assert.True(progress.StoryElements.Edited);
        Assert.True(progress.StoryElements.NeedsOutlineRefresh);
        var json = JsonNode.Parse(unitOfWork.Items<StoryGenerationRequest>().Single().AcceptedInputJson!)!;
        Assert.Equal("specified", json["characterMode"]!.GetValue<string>());
        Assert.Equal("specified", json["settingMode"]!.GetValue<string>());
        // Bản gốc vẫn giữ trong lịch sử sửa, kèm người sửa và phiên bản dàn ý lúc sửa.
        var edit = json["storyElementEdits"]!.AsArray().Single()!;
        Assert.Empty(edit["previousCharacters"]!.AsArray());
        Assert.Null(edit["previousSetting"]);
        Assert.Equal(1, edit["editedByUserId"]!.GetValue<int>());
        Assert.Equal(unitOfWork.Items<StoryVersion>().Single().Id, edit["baseVersionId"]!.GetValue<int>());

        var blocked = await Assert.ThrowsAsync<ConflictException>(() =>
            service.ApproveAsync(1, 1, 1, new ApproveOutlineRequestDto { ApprovalKey = "approve-0001" }));
        Assert.StartsWith("OUTLINE_REFRESH_REQUIRED", blocked.Message);
        Assert.DoesNotContain(unitOfWork.Items<StoryGenerationJob>(), item => item.Operation == GenerationJobOperation.GenerateContent);

        await service.EditAsync(1, 1, 1, new EditOutlineRequestDto { Title = "Mít và Na", Opening = "Mở đầu", Development = "Phát triển", Ending = "Kết thúc" });
        Assert.False((await service.GetCurrentAsync(1, 1)).StoryElements!.NeedsOutlineRefresh);
        await service.ApproveAsync(1, 1, 2, new ApproveOutlineRequestDto { ApprovalKey = "approve-0001" });
        Assert.Contains(unitOfWork.Items<StoryGenerationJob>(), item => item.Operation == GenerationJobOperation.GenerateContent);
    }

    [Fact]
    public async Task Regenerated_outline_uses_the_edited_story_elements()
    {
        var unitOfWork = Seed();
        var ai = new SequencedOutlineAIClient();
        var service = Service(unitOfWork, ai);
        await service.ProcessNextAsync();
        await service.UpdateStoryElementsAsync(1, 1, Elements("Mít – cậu bé tò mò", "Na – cô bé chăm chỉ"));

        await service.RegenerateAsync(1, 1, 1, new RegenerateOutlineRequestDto { OperationKey = "regen-0001" });
        await service.ProcessNextAsync();

        var parameters = ai.Requests.Last().StoryParameters!;
        Assert.Equal(["Mít – cậu bé tò mò", "Na – cô bé chăm chỉ"], parameters.Characters);
        Assert.Equal("specified", parameters.CharacterMode);
        Assert.Equal("Sân trường", parameters.Setting);
        Assert.False((await service.GetCurrentAsync(1, 1)).StoryElements!.NeedsOutlineRefresh);
    }

    [Fact]
    public async Task Characters_removed_at_outline_are_sent_to_ai_as_excluded_until_added_back()
    {
        var unitOfWork = Seed();
        var ai = new SequencedOutlineAIClient();
        var service = Service(unitOfWork, ai);
        await service.ProcessNextAsync();
        Assert.Empty(ai.Requests.Last().StoryParameters!.ExcludedCharacters);
        await service.UpdateStoryElementsAsync(1, 1, Elements("Mít – cậu bé tò mò", "Na", "Cáo Nhỏ – tinh nghịch", "Thỏ"));
        // Bỏ "Cáo Nhỏ"; "Thỏ" chỉ đổi tên thành "Thỏ Bông" nên không bị coi là đã bỏ.
        await service.UpdateStoryElementsAsync(1, 1, Elements("Mít – cậu bé ham học", "Na", "Thỏ Bông"));
        await service.RegenerateAsync(1, 1, 1, new RegenerateOutlineRequestDto { OperationKey = "regen-0001" });
        await service.ProcessNextAsync();

        Assert.Equal(["Cáo Nhỏ"], ai.Requests.Last().StoryParameters!.ExcludedCharacters);

        // Thêm lại thì không còn bị loại.
        await service.UpdateStoryElementsAsync(1, 1, new() { VersionNo = 2, Characters = ["Mít", "Cáo Nhỏ"], Setting = "Sân trường" });
        var accepted = JsonSerializer.Deserialize<AcceptedAIStoryInputSnapshot>(
            unitOfWork.Items<StoryGenerationRequest>().Single().AcceptedInputJson!, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(["Na", "Thỏ", "Thỏ Bông"], accepted.ToStoryParameters().ExcludedCharacters.Order(StringComparer.Ordinal));

        // Ô để trống: dàn ý quyết định nhân vật, không cấm các tên cũ mà dàn ý có thể vẫn dùng.
        Assert.Empty((accepted with { Characters = [] }).ToStoryParameters().ExcludedCharacters);
    }

    [Fact]
    public async Task Story_elements_edit_rejects_unsafe_or_incomplete_input_without_saving()
    {
        var unitOfWork = Seed();
        var service = Service(unitOfWork);
        await service.ProcessNextAsync();
        var before = unitOfWork.Items<StoryGenerationRequest>().Single().AcceptedInputJson;

        // Truyện học tập cần ít nhất 2 nhân vật để có lời thoại.
        await Assert.ThrowsAsync<BadRequestException>(() => service.UpdateStoryElementsAsync(1, 1, Elements("Mít")));
        // Bộ lọc đầu vào chặn dữ liệu cá nhân như lúc gửi ý tưởng.
        await Assert.ThrowsAsync<BadRequestException>(() =>
            service.UpdateStoryElementsAsync(1, 1, Elements("Mít, số 0912345678", "Na")));
        // Không có bộ lọc thì không lưu (an toàn trẻ em).
        await Assert.ThrowsAsync<ConflictException>(() =>
            Service(unitOfWork, withInputGuardrail: false).UpdateStoryElementsAsync(1, 1, Elements("Mít", "Na")));

        Assert.Equal(before, unitOfWork.Items<StoryGenerationRequest>().Single().AcceptedInputJson);
    }

    internal static FakeUnitOfWork Seed(bool includeApprovePermission = true)
    {
        var unitOfWork = new FakeUnitOfWork();
        unitOfWork.Seed(new UserAccount { Id = 1, Role = UserRole.User, Status = AccountStatus.Active });
        unitOfWork.Seed(new ChildProfile { Id = 1, OwnerUserId = 1, Status = ChildProfileStatus.Active });
        unitOfWork.Seed(new Story
        {
            Id = 1, ChildProfileId = 1, AuthorUserId = 1, Source = StorySource.Ai, Status = StoryStatus.Draft
        });

        var input = new AcceptedAIStoryInputSnapshot(
            "Tình bạn", null, "ai_suggested", [], "ai_suggested", null,
            "Biết chia sẻ", "level_2", "vi", 500);
        var context = new AIStoryInputContextSnapshot(
            1, "6-8", 2, "level_2", "vi", 700, "always_manual", [], [], [], [],
            ConsentRecordedAt: DateTime.UtcNow);
        unitOfWork.Seed(new StoryGenerationRequest
        {
            Id = 1,
            StoryId = 1,
            SubmittedByUserId = 1,
            IdempotencyKey = "input-0001",
            InputFingerprint = new string('a', 64),
            ContextFingerprint = new string('b', 64),
            ContextSnapshotJson = JsonSerializer.Serialize(context, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            AcceptedInputJson = JsonSerializer.Serialize(input, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            Status = GenerationInputStatus.InputAccepted
        });
        unitOfWork.Seed(new StoryGenerationJob
        {
            Id = 1,
            StoryId = 1,
            GenerationRequestId = 1,
            RequestedByUserId = 1,
            Operation = GenerationJobOperation.GenerateOutline,
            Stage = JobStage.OutlinePending,
            Status = GenerationJobStatus.Pending,
            MaxAttempts = 3,
            StartedAt = DateTime.UtcNow
        });
        return unitOfWork;
    }

    private sealed class SequencedOutlineAIClient : IAIStoryGenerationClient
    {
        public List<GenerateOutlineRequest> Requests { get; } = [];
        public IReadOnlyList<string>? CheckedParts { get; init; }

        public Task<GenerateOutlineResponse> GenerateOutlineAsync(GenerateOutlineRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            var isRegen = request.PreviousOutline is not null;
            return Task.FromResult(new GenerateOutlineResponse
            {
                RequestId = request.RequestId,
                GenerationId = isRegen ? "generation-2" : "generation-1",
                CheckedParts = isRegen ? CheckedParts : null,
                Title = isRegen ? "Thỏ trắng dũng cảm" : "Cáo nhỏ tốt bụng",
                Outline = isRegen
                    ? new StoryOutlineDto("Mở đầu mới", "Phát triển mới", "Kết thúc mới")
                    : new StoryOutlineDto("Mở đầu", "Phát triển", "Kết thúc"),
                Metadata = new GenerationMetadataDto { ModelProvider = "test", Model = "test", AttemptCount = 1 }
            });
        }

        public Task<GenerateStoryResponse> GenerateStoryAsync(GenerateStoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<RefineStoryResponse> RefineStoryAsync(RefineStoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<EvaluateStoryResponse> EvaluateStoryAsync(EvaluateStoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class FakeAIClient(string lesson = "") : IAIStoryGenerationClient
    {
        public Task<GenerateOutlineResponse> GenerateOutlineAsync(GenerateOutlineRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GenerateOutlineResponse
            {
                RequestId = request.RequestId,
                GenerationId = "generation-1",
                Title = "Cáo nhỏ tốt bụng",
                Lesson = lesson,
                Outline = new StoryOutlineDto("Mở đầu", "Phát triển", "Kết thúc"),
                Metadata = new GenerationMetadataDto { ModelProvider = "test", Model = "test" }
            });

        public Task<GenerateStoryResponse> GenerateStoryAsync(GenerateStoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<RefineStoryResponse> RefineStoryAsync(RefineStoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<EvaluateStoryResponse> EvaluateStoryAsync(EvaluateStoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class ContextCapturingAIClient : IAIStoryGenerationClient
    {
        private readonly FakeAIClient _inner = new();
        public (int StoryId, int? GenerationJobId)? Captured { get; private set; }

        public Task<GenerateOutlineResponse> GenerateOutlineAsync(GenerateOutlineRequest request, CancellationToken cancellationToken = default)
        {
            Captured = AiUsageContext.Current;
            return _inner.GenerateOutlineAsync(request, cancellationToken);
        }

        public Task<GenerateStoryResponse> GenerateStoryAsync(GenerateStoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<RefineStoryResponse> RefineStoryAsync(RefineStoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<EvaluateStoryResponse> EvaluateStoryAsync(EvaluateStoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class ThrowingAIClient : IAIStoryGenerationClient
    {
        public Task<GenerateOutlineResponse> GenerateOutlineAsync(GenerateOutlineRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("provider failed");
        public Task<GenerateStoryResponse> GenerateStoryAsync(GenerateStoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<RefineStoryResponse> RefineStoryAsync(RefineStoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<EvaluateStoryResponse> EvaluateStoryAsync(EvaluateStoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    internal sealed class FakeUnitOfWork : IUnitOfWork
    {
        private readonly Dictionary<Type, object> _repositories = [];
        public int LockCount { get; private set; }
        public int? FailCommitNumber { get; set; }
        public int CommitCount { get; private set; }
        public List<string> CommittedJobTokens { get; } = [];
        public IGenericRepository<T> Repository<T>() where T : class =>
            (IGenericRepository<T>)(_repositories.TryGetValue(typeof(T), out var repository)
                ? repository
                : _repositories[typeof(T)] = new FakeRepository<T>());

        public void Seed<T>(T item) where T : class => ((FakeRepository<T>)Repository<T>()).Items.Add(item);
        public IReadOnlyList<T> Items<T>() where T : class => ((FakeRepository<T>)Repository<T>()).Items;
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
        public Task BeginTransactionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AcquireTransactionLockAsync(int resourceId, CancellationToken cancellationToken = default)
        {
            LockCount++;
            return Task.CompletedTask;
        }
        public Task RollbackTransactionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CommitTransactionAsync(CancellationToken cancellationToken = default)
        {
            CommitCount++;
            if (FailCommitNumber == CommitCount)
            {
                throw new InvalidOperationException("simulated commit failure");
            }
            foreach (var job in Items<StoryGenerationJob>().Where(item => item.StoryVersion is not null))
            {
                job.StoryVersionId = job.StoryVersion!.Id;
            }
            var currentJob = Items<StoryGenerationJob>().FirstOrDefault(item => item.Status == GenerationJobStatus.Processing);
            if (currentJob is not null)
            {
                CommittedJobTokens.Add(currentJob.ConcurrencyToken);
            }
            return Task.CompletedTask;
        }
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeFailureFinalizer(FakeUnitOfWork unitOfWork) : IOutlineJobFailureFinalizer
    {
        public Task MarkFailedAsync(
            int jobId,
            string expectedConcurrencyToken,
            string errorCode,
            CancellationToken cancellationToken = default)
        {
            var job = unitOfWork.Items<StoryGenerationJob>().Single(item => item.Id == jobId);
            if (job.Status == GenerationJobStatus.Processing && job.ConcurrencyToken == expectedConcurrencyToken)
            {
                job.Status = GenerationJobStatus.Failed;
                job.Stage = JobStage.OutlineFailed;
                job.ErrorCode = errorCode;
                job.LeaseExpiresAt = null;
            }
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingFailureFinalizer : IOutlineJobFailureFinalizer
    {
        public string? ExpectedConcurrencyToken { get; private set; }

        public Task MarkFailedAsync(
            int jobId,
            string expectedConcurrencyToken,
            string errorCode,
            CancellationToken cancellationToken = default)
        {
            ExpectedConcurrencyToken = expectedConcurrencyToken;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeRepository<T> : IGenericRepository<T> where T : class
    {
        public List<T> Items { get; } = [];
        public Task<T?> GetByIdAsync(object id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Items.FirstOrDefault(item => item is BaseEntity entity && entity.Id == Convert.ToInt32(id)));
        public Task<IReadOnlyList<T>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<T>>(Items);
        public Task<IReadOnlyList<T>> FindAsync(Expression<Func<T, bool>> predicate, string? includeProperties = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<T>>(Items.Where(predicate.Compile()).ToArray());
        public Task<T?> FirstOrDefaultAsync(Expression<Func<T, bool>> predicate, string? includeProperties = null, CancellationToken cancellationToken = default) => Task.FromResult(Items.FirstOrDefault(predicate.Compile()));
        public Task<(IReadOnlyList<T> Items, int TotalCount)> GetPagedAsync(int pageIndex, int pageSize, Expression<Func<T, bool>>? filter = null, Func<IQueryable<T>, IOrderedQueryable<T>>? orderBy = null, string? includeProperties = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<T> AddAsync(T entity, CancellationToken cancellationToken = default)
        {
            if (entity is BaseEntity baseEntity && baseEntity.Id == 0)
            {
                baseEntity.Id = Items.OfType<BaseEntity>().Select(item => item.Id).DefaultIfEmpty().Max() + 1;
            }
            Items.Add(entity);
            return Task.FromResult(entity);
        }
        public async Task AddRangeAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default) { foreach (var entity in entities) await AddAsync(entity, cancellationToken); }
        public void Update(T entity) { }
        public void Delete(T entity) => Items.Remove(entity);
        public void DeleteRange(IEnumerable<T> entities) { foreach (var entity in entities.ToArray()) Items.Remove(entity); }
        public Task<int> CountAsync(Expression<Func<T, bool>>? predicate = null, CancellationToken cancellationToken = default) => Task.FromResult(predicate is null ? Items.Count : Items.Count(predicate.Compile()));
        public Task<bool> ExistsAsync(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) => Task.FromResult(Items.Any(predicate.Compile()));
        public IQueryable<T> Query() => Items.AsQueryable();
    }
}
