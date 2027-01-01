using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.StoryReview.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;
using static StoryPlatform.UnitTests.Features.Moderation.PublicStoryReviewHarness;

namespace StoryPlatform.UnitTests.Features.Moderation;

public class StoryHistoryTests
{
    private readonly PublicStoryReviewHarness _h = new();

    [Fact]
    public async Task OwnerCanCompareNonAdjacentSavedVersions()
    {
        var service = new StoryHistoryService(_h.UnitOfWork.Object);
        _h.Stories.Single().Source = StorySource.Manual;
        var v2 = _h.CloneVersion(VersionId, 51);
        var v3 = _h.CloneVersion(v2.Id, 52);
        v3.Lesson = "Lắng nghe";
        v3.LessonMessage = "Bé nhớ lắng nghe bạn nhé.";
        v3.Content = "Mở đầu. Thay đổi. Kết thúc.";
        var list = await service.ListAsync(CreatorId, StoryId, StoryScope.Creator, default);
        Assert.Equal(new[] { 52, 51, VersionId }, list.Select(v => v.Id));
        Assert.Equal(v3.LessonMessage, list[0].LessonMessage);
        var diff = await service.CompareAsync(CreatorId, StoryId, StoryScope.Creator, VersionId, 52, default);
        Assert.Contains(diff.FieldChanges, f => f.Type == "lesson" && f.After == v3.Lesson);
        Assert.Contains(diff.TextDiff, d => d.Type == "modified");
        await Assert.ThrowsAsync<BadRequestException>(() =>
            service.CompareAsync(CreatorId, StoryId, StoryScope.Creator, 52, VersionId, default));
    }

    [Fact]
    public async Task ParentManualHistoryIsReadOnlyAndScoped()
    {
        var service = new StoryHistoryService(_h.UnitOfWork.Object);
        var story = _h.Stories.Single();
        story.Scope = StoryScope.Parent;
        story.Source = StorySource.Manual;
        story.CreateOperationId = "parent-write";
        var list = await service.ListAsync(CreatorId, StoryId, StoryScope.Parent, default);
        Assert.Equal(VersionId, Assert.Single(list).Id);
        await Assert.ThrowsAsync<NotFoundException>(() => service.ListAsync(ModeratorId, StoryId, StoryScope.Parent, default));
        story.Source = StorySource.Ai;
        story.ChildProfileId = null;
        await Assert.ThrowsAsync<NotFoundException>(() => service.ListAsync(CreatorId, StoryId, StoryScope.Parent, default));

        // Truyện AI viết chung cho nhóm bé: chủ sở hữu xem và so sánh được lịch sử phiên bản, người khác nhận 404.
        story.FamilyAudienceChildIdsJson = "[11,12]";
        var v2 = _h.CloneVersion(VersionId, 53);
        v2.Content = "Mở đầu mới. Kết thúc vui.";
        var familyHistory = await service.ListAsync(CreatorId, StoryId, StoryScope.Parent, default);
        Assert.Equal(new[] { 53, VersionId }, familyHistory.Select(v => v.Id));
        var familyDiff = await service.CompareAsync(CreatorId, StoryId, StoryScope.Parent, VersionId, 53, default);
        Assert.Contains(familyDiff.TextDiff, d => d.Type == "modified");
        await Assert.ThrowsAsync<NotFoundException>(() => service.ListAsync(ModeratorId, StoryId, StoryScope.Parent, default));
    }

    [Fact]
    public async Task RejectsWrongOwnerScopeForeignAndDeletedVersions()
    {
        var service = new StoryHistoryService(_h.UnitOfWork.Object);
        _h.Stories.Single().Source = StorySource.Manual;
        await Assert.ThrowsAsync<NotFoundException>(() => service.ListAsync(ModeratorId, StoryId, StoryScope.Creator, default));
        await Assert.ThrowsAsync<NotFoundException>(() => service.ListAsync(CreatorId, StoryId, StoryScope.Parent, default));
        var other = _h.CloneVersion(VersionId, 51);
        other.StoryId++;
        await Assert.ThrowsAsync<NotFoundException>(() => service.CompareAsync(CreatorId, StoryId, StoryScope.Creator, VersionId, 51, default));
        other.StoryId = StoryId;
        other.IsDeleted = true;
        await Assert.ThrowsAsync<NotFoundException>(() => service.CompareAsync(CreatorId, StoryId, StoryScope.Creator, VersionId, 51, default));
    }

    [Theory]
    [InlineData(null, null, null, false)]
    [InlineData(GenerationJobOperation.GenerateContent, GenerationJobStatus.Failed, JobStage.ContentFailed, false)]
    [InlineData(GenerationJobOperation.GenerateContent, GenerationJobStatus.WaitingForModeration, JobStage.ContentGenerating, false)]
    [InlineData(GenerationJobOperation.GenerateContent, GenerationJobStatus.Processing, JobStage.ContentStable, true)]
    [InlineData(GenerationJobOperation.GenerateVocabulary, GenerationJobStatus.Failed, JobStage.ContentFailed, true)]
    public async Task UnusedAiDraftIsHidden_AndReplacedAiStoryStaysVisible(
        GenerationJobOperation? operation, GenerationJobStatus? status, JobStage? stage, bool visible)
    {
        var service = new StoryHistoryService(_h.UnitOfWork.Object);
        _h.Stories.Single().Source = StorySource.Manual;
        var draft = _h.CloneVersion(VersionId, 51);
        draft.EditType = VersionEditType.Initial;
        draft.BaseVersionId = VersionId;
        _h.CloneVersion(51, 52);
        if (operation is not null)
            _h.Jobs.Add(new StoryPlatform.Domain.Entities.StoryGenerationJob
            { Id = 900, StoryId = StoryId, StoryVersionId = 51, Operation = operation.Value, Status = status!.Value, Stage = stage!.Value });

        var list = await service.ListAsync(CreatorId, StoryId, StoryScope.Creator, default);

        Assert.Equal(visible, list.Any(v => v.Id == 51));
        Assert.Contains(list, v => v.Id == 52);
        if (visible) await service.CompareAsync(CreatorId, StoryId, StoryScope.Creator, 51, 52, default);
        else await Assert.ThrowsAsync<NotFoundException>(() => service.CompareAsync(CreatorId, StoryId, StoryScope.Creator, 51, 52, default));
    }

    private StoryHistoryService SeedRequestedRound(out StoryVersion draft)
    {
        var service = new StoryHistoryService(_h.UnitOfWork.Object);
        _h.Stories.Single().Source = StorySource.Manual;
        draft = _h.CloneVersion(VersionId, 51);
        draft.Title = "Tên mới";
        _h.Items.Add(new ModerationItem
        {
            Id = 70, ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.ChangesRequested,
            StoryId = StoryId, StoryVersionId = VersionId, DecidedAt = DateTime.UtcNow.AddHours(-1)
        });
        _h.Findings.Add(new ModerationReviewFinding
        {
            Id = 601, ModerationItemId = 70, StoryId = StoryId, StoryVersionId = VersionId, PartType = "metadata",
            Note = "Đổi tên", CreatorResponse = FindingCreatorResponse.Fixed
        });
        return service;
    }

    [Fact]
    public async Task CompareAsync_Creator_AddsMarksWhenFromIsTheRequestedVersion()
    {
        var service = SeedRequestedRound(out var draft);

        var result = await service.CompareAsync(CreatorId, StoryId, StoryScope.Creator, VersionId, draft.Id, default);

        var mark = Assert.Single(result.FindingMarks);
        Assert.Equal((601, "Changed", false), (mark.FindingId, mark.Status, mark.FixedButUnchanged));
    }

    [Theory]
    [InlineData("Mô tả mới.", "Changed")]
    [InlineData("Mô tả cũ.", "Unchanged")]
    public async Task CompareAsync_Creator_MarksADescriptionOnlyChange(string current, string status)
    {
        var service = SeedRequestedRound(out var draft);
        draft.Title = _h.Versions.Single(v => v.Id == VersionId).Title;
        _h.Findings.Single().TargetSnapshotJson = "{\"description\":\"Mô tả cũ.\"}";
        _h.Stories.Single().Description = current;

        var result = await service.CompareAsync(CreatorId, StoryId, StoryScope.Creator, VersionId, draft.Id, default);

        Assert.Equal(status, Assert.Single(result.FindingMarks).Status);
        Assert.Equal(status == "Changed", result.FieldChanges.Any(f => f is { Type: "description", Before: "Mô tả cũ.", After: "Mô tả mới." }));
        Assert.Equal(status != "Changed", result.IsIdentical);
    }

    [Fact]
    public async Task CompareAsync_Creator_IgnoresTheLiveDescriptionWhenToIsAnOldVersion()
    {
        var service = SeedRequestedRound(out var draft);
        draft.Title = _h.Versions.Single(v => v.Id == VersionId).Title;
        draft.IsCurrent = false;
        _h.Findings.Single().TargetSnapshotJson = "{\"description\":\"Mô tả cũ.\"}";
        _h.Stories.Single().Description = "Mô tả mới.";

        var result = await service.CompareAsync(CreatorId, StoryId, StoryScope.Creator, VersionId, draft.Id, default);

        Assert.Equal("Unchanged", Assert.Single(result.FindingMarks).Status);
    }

    [Fact]
    public async Task CompareAsync_Creator_HasNoMarksWhenFromIsAnotherVersion()
    {
        var service = SeedRequestedRound(out var draft);
        var later = _h.CloneVersion(draft.Id, 52);

        var result = await service.CompareAsync(CreatorId, StoryId, StoryScope.Creator, draft.Id, later.Id, default);

        Assert.Empty(result.FindingMarks);
    }
}

public class PublicVersionNumbersTests
{
    private readonly PublicStoryReviewHarness _h = new();

    [Fact]
    public async Task VersionNumberOnlyGoesUpAfterPublicApproval()
    {
        _h.Stories.Single().Source = StorySource.Manual;
        var fixedAfterRequest = _h.CloneVersion(PublicStoryReviewHarness.VersionId, 51);
        var afterPublish = _h.CloneVersion(51, 52);
        var service = new StoryHistoryService(_h.UnitOfWork.Object);
        var first = _h.Versions.Single(v => v.Id == PublicStoryReviewHarness.VersionId);
        first.Moderation.ReviewStatus = VersionReviewStatus.ChangesRequested;
        fixedAfterRequest.Moderation.ReviewStatus = VersionReviewStatus.Approved;
        afterPublish.Moderation.ReviewStatus = VersionReviewStatus.None;

        var list = await service.ListAsync(PublicStoryReviewHarness.CreatorId, PublicStoryReviewHarness.StoryId, StoryScope.Creator, default);

        Assert.Equal(new[] { (52, 2), (51, 1), (PublicStoryReviewHarness.VersionId, 1) }, list.Select(v => (v.Id, v.VersionNo)));
        Assert.Equal(new[] { 52, 51 }, list.Where(v => v.ShowInList).Select(v => v.Id));
    }
}
