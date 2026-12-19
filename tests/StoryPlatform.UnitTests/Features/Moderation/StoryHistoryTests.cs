using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.StoryReview.Services;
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
        v3.Content = "Mở đầu. Thay đổi. Kết thúc.";
        var list = await service.ListAsync(CreatorId, StoryId, StoryScope.Creator, default);
        Assert.Equal(new[] { 52, 51, VersionId }, list.Select(v => v.Id));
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
}
