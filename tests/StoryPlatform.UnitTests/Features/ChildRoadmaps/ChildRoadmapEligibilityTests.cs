using StoryPlatform.Application.Features.ChildRoadmaps.Services;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildRoadmaps;

public class ChildRoadmapEligibilityTests
{
    private readonly ChildRoadmapHarness _h = new();
    private readonly ChildRoadmapEligibility _sut;

    public ChildRoadmapEligibilityTests()
    {
        _sut = new ChildRoadmapEligibility(_h.UnitOfWork.Object);
    }

    private StoryPlatform.Domain.Entities.ChildProfile Child =>
        _h.Children.Single(child => child.Id == ChildRoadmapHarness.Child);

    private StoryPlatform.Domain.Entities.Story Story => _h.Stories.Single(story => story.Id == 10);

    [Fact]
    public async Task ReadyStoryOfTheRightAge_IsEligible() =>
        Assert.Null(await _sut.EvaluateAsync(Child, Story));

    [Fact]
    public async Task NullOrDeletedStory_IsSourceDeleted()
    {
        Assert.Equal(ChildRoadmapSkipReason.SourceDeleted, await _sut.EvaluateAsync(Child, null));
        Story.IsDeleted = true;
        Assert.Equal(ChildRoadmapSkipReason.SourceDeleted, await _sut.EvaluateAsync(Child, Story));
    }

    [Theory]
    [InlineData("archived")]
    [InlineData("not-ready")]
    [InlineData("unpublished")]
    public async Task UnreadableStory_IsUnavailable(string problem)
    {
        if (problem == "archived") Story.ArchivedAt = DateTime.UtcNow;
        if (problem == "not-ready") Story.Status = StoryStatus.MediaProcessing;
        if (problem == "unpublished")
        {
            Story.Scope = StoryScope.Creator;
            Story.IsPublished = false;
        }

        Assert.Equal(ChildRoadmapSkipReason.StoryUnavailable, await _sut.EvaluateAsync(Child, Story));
    }

    [Fact]
    public async Task ParentStory_StaysReadableWhenNotPublished()
    {
        Story.Scope = StoryScope.Parent;
        Story.IsPublished = false;

        Assert.Null(await _sut.EvaluateAsync(Child, Story));
    }

    [Fact]
    public async Task WrongAge_IsRejected()
    {
        MakeLibraryStory();
        Story.AgeBand = "9-10";
        Assert.Equal(ChildRoadmapSkipReason.WrongAge, await _sut.EvaluateAsync(Child, Story));
    }

    // Truyện thư viện (Creator), không phải truyện riêng của bé: mới bị lọc theo tuổi.
    private void MakeLibraryStory()
    {
        Story.Scope = StoryScope.Creator;
        Story.ChildProfileId = null;
    }

    [Theory]
    [InlineData(7, 7, true)]
    [InlineData(7, 8, false)]
    [InlineData(8, 7, false)]
    [InlineData(null, 7, true)]
    [InlineData(7, null, true)]
    public async Task LibraryStory_MatchesBySpecificAge_WhenBothAgesKnown(int? storyAge, int? childAge, bool eligible)
    {
        MakeLibraryStory();
        Story.TargetAge = storyAge;
        Child.Age = childAge;
        var result = await _sut.EvaluateAsync(Child, Story);
        Assert.Equal(eligible ? null : ChildRoadmapSkipReason.WrongAge, result);
    }

    [Fact]
    public async Task LibraryStory_WithoutSpecificAge_FallsBackToAgeBand()
    {
        MakeLibraryStory();
        Story.TargetAge = null;
        Child.Age = 7;
        Story.AgeBand = "9-10";
        Assert.Equal(ChildRoadmapSkipReason.WrongAge, await _sut.EvaluateAsync(Child, Story));
    }

    [Fact]
    public async Task OwnStory_StaysReadableAfterTheChildTurnsOlder()
    {
        Story.TargetAge = 7;
        Child.Age = 8;
        Assert.Null(await _sut.EvaluateAsync(Child, Story));
    }

    [Fact]
    public async Task BlockedTopic_IsRejected()
    {
        _h.Block(Child.Id, 5);
        _h.Tag(Story.Id, 5);
        Assert.Equal(ChildRoadmapSkipReason.BlockedTopic, await _sut.EvaluateAsync(Child, Story));
    }

    [Fact]
    public async Task TopicOutsideTheAllowedList_NamesTheMissingTopic()
    {
        _h.Allow(Child.Id, 5);
        _h.Tag(Story.Id, 5); _h.Tag(Story.Id, 6);

        Assert.Equal(ChildRoadmapSkipReason.BlockedTopic, await _sut.EvaluateAsync(Child, Story));
        Assert.Equal("Chủ đề Động vật chưa được cho phép với bé này. Bật “Cho phép” cho chủ đề này ở tab An toàn để bé đọc được.",
            await _sut.DescribeBlockedTopicAsync(Child, Story));
    }

    [Fact]
    public async Task BlockedTopic_NamesTheBlockedTopicFirst()
    {
        _h.Allow(Child.Id, 5);
        _h.Block(Child.Id, 6);
        _h.Categories.Add(new StoryPlatform.Domain.Entities.ContentCategory { Id = 7, Code = "family", DisplayName = "Gia đình", IsActive = true });
        _h.Tag(Story.Id, 6); _h.Tag(Story.Id, 7);

        Assert.Equal("Truyện có chủ đề Động vật mà bạn đã chặn với bé này.", await _sut.DescribeBlockedTopicAsync(Child, Story));
    }

    [Fact]
    public async Task SeveralMissingTopics_AreAllNamed()
    {
        _h.Allow(Child.Id, 5);
        _h.Categories.Add(new StoryPlatform.Domain.Entities.ContentCategory { Id = 7, Code = "family", DisplayName = "Gia đình", IsActive = true });
        _h.Tag(Story.Id, 6); _h.Tag(Story.Id, 7);

        Assert.Equal("Các chủ đề Động vật, Gia đình chưa được cho phép với bé này. Bật “Cho phép” cho các chủ đề này ở tab An toàn để bé đọc được.",
            await _sut.DescribeBlockedTopicAsync(Child, Story));
    }

    [Fact]
    public async Task PermittedStory_HasNoTopicMessage()
    {
        _h.Allow(Child.Id, 5); _h.Tag(Story.Id, 5);
        Assert.Null(await _sut.DescribeBlockedTopicAsync(Child, Story));
    }

    [Fact]
    public async Task StoryOverLengthLimit_IsRejected()
    {
        _h.AddPolicy(Child.Id, 100);
        Story.Content = string.Join(' ', Enumerable.Repeat("bé", 101));
        Assert.Equal(ChildRoadmapSkipReason.TooLong, await _sut.EvaluateAsync(Child, Story));
    }

    [Fact]
    public async Task NoPolicy_DoesNotApplyTopicOrLengthRestrictions()
    {
        _h.Tag(Story.Id, 5);
        Story.Content = new string('a', 50000);
        Assert.Null(await _sut.EvaluateAsync(Child, Story));
    }

    [Fact]
    public async Task ParentSelection_AllowsAnotherAgeButStillChecksSafety()
    {
        Story.AgeBand = "9-10";
        Assert.Null(await _sut.EvaluateForParentSelectionAsync(Child, Story));
        _h.Block(Child.Id, 5); _h.Tag(Story.Id, 5);
        Assert.Equal(ChildRoadmapSkipReason.BlockedTopic, await _sut.EvaluateForParentSelectionAsync(Child, Story));
    }

    [Fact]
    public async Task ManualAssignment_AllowsAnotherAgeUntilRemoved()
    {
        MakeLibraryStory();
        Story.AgeBand = "9-10";
        var item = _h.AddItem(1, Child.Id, Story.Id, ChildRoadmapItemStatus.Waiting);
        Assert.Null(await _sut.EvaluateAsync(Child, Story));
        item.Status = ChildRoadmapItemStatus.Removed;
        Assert.Equal(ChildRoadmapSkipReason.WrongAge, await _sut.EvaluateAsync(Child, Story));
    }

    [Fact]
    public async Task LengthLimit_CountsLexicalUnitsInsteadOfCharacters()
    {
        _h.AddPolicy(Child.Id, 3);
        Story.Content = "Sóc giúp Thỏ";
        Assert.Null(await _sut.EvaluateForParentSelectionAsync(Child, Story));
        Story.Content += " Trắng";
        Assert.Equal(ChildRoadmapSkipReason.TooLong, await _sut.EvaluateForParentSelectionAsync(Child, Story));
    }

    [Fact]
    public async Task EditorStory_IsBlockedForEveryPathExceptParentSelection()
    {
        _h.AddEditorStory(20);
        var story = _h.Stories.Single(x => x.Id == 20);

        Assert.Equal(ChildRoadmapSkipReason.StoryUnavailable, await _sut.EvaluateAsync(Child, story));
        Assert.Null(await _sut.EvaluateForParentSelectionAsync(Child, story));
    }

    [Fact]
    public async Task EditorStory_StillChecksStatusOnParentSelection()
    {
        _h.AddEditorStory(20);
        var story = _h.Stories.Single(x => x.Id == 20);
        story.Status = StoryStatus.Draft;

        Assert.Equal(ChildRoadmapSkipReason.StoryUnavailable, await _sut.EvaluateForParentSelectionAsync(Child, story));
    }
}
