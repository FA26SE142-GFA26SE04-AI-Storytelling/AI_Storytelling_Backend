using System.Text.RegularExpressions;
using StoryPlatform.Application.Features.ContentGeneration.Quality;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Contracts.AI.Models;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ContentGeneration;

public sealed class StoryParagraphSplitterTests
{
    [Theory]
    [InlineData(4, 6)]
    [InlineData(6, 6)]
    [InlineData(9, 9)]
    public void SplitsOnlyWhenNeededAndPreservesText(int paragraphs, int expected)
    {
        var story = Story(string.Join("\n\n", Enumerable.Repeat("Lan đi chơi. Minh đi cùng. Hai bạn thấy hoa. Họ cùng tưới cây.", paragraphs)));
        var originalContent = story.StorySections[0].Content;
        var result = StoryParagraphSplitter.EnsureMinimum(story, 6, 8);
        Assert.Equal(expected, Count(result));
        Assert.Equal(Regex.Replace(CanonicalStoryContent.Render(story), @"\s", ""),
            Regex.Replace(CanonicalStoryContent.Render(result), @"\s", ""));
        Assert.Equal(Regex.Matches(story.StorySections[0].Content, @"\S+").Count,
            Regex.Matches(result.StorySections[0].Content, @"\S+").Count);
        Assert.Equal(result, StoryParagraphSplitter.EnsureMinimum(result, 6, 8));
        Assert.Equal(originalContent, story.StorySections[0].Content);
        if (paragraphs >= 6) Assert.Same(story, result);
    }

    [Theory]
    [InlineData("\"", "\"")]
    [InlineData("“", "”")]
    [InlineData("«", "»")]
    public void KeepsHeadingAndQuotedDialogueTogether(string opening, string closing)
    {
        var dialogue = $"Lan nói: {opening}Chào bạn! Bạn khỏe không?{closing}";
        var story = Story($"{dialogue} Minh cười. Hai bạn đi chơi. Họ về nhà.") with
        { StorySections = [new(1, "Buổi sáng", $"{dialogue} Minh cười. Hai bạn đi chơi. Họ về nhà.")] };
        var result = StoryParagraphSplitter.EnsureMinimum(story, 6, 8);
        Assert.Equal(4, Count(result));
        Assert.StartsWith("Buổi sáng\n" + dialogue, CanonicalStoryContent.Render(result));
        Assert.Contains(dialogue, result.StorySections[0].Content);
    }

    [Theory]
    [InlineData("Một câu thôi.", 1)]
    [InlineData("Một câu. Hai câu. Ba câu.", 3)]
    [InlineData("", 0)]
    public void TooFewSentencesReturnsBestPossibleResult(string text, int expected)
    {
        Assert.Equal(expected, Count(StoryParagraphSplitter.EnsureMinimum(Story(text), 6, 8)));
    }

    [Fact]
    public void MaximumCapsSplittingAndSectionsKeepTheirOrderAndMetadata()
    {
        var story = new StoryContentDto { Title = "Title", Lesson = "Lesson", Description = "Description",
            StorySections = [new(2, "Second", "A. B. C. D."), new(1, "First", "E. F. G. H.")] };
        var result = StoryParagraphSplitter.EnsureMinimum(story, 6, 3);
        Assert.Equal(3, Count(result));
        Assert.Equal(story.Title, result.Title);
        Assert.Equal(story.Lesson, result.Lesson);
        Assert.Equal(story.Description, result.Description);
        Assert.Equal(new[] { 2, 1 }, result.StorySections.Select(x => x.Order));
        Assert.Equal(story.StorySections[0], result.StorySections[0]);
    }

    [Fact]
    public void WithoutHeadingsRendersContinuousNarrationAndKeepsOrderAndMetadata()
    {
        var story = new StoryContentDto { Title = "Title", Lesson = "Lesson", Description = "Description",
            StorySections = [new(2, "Second", "B."), new(1, "First", "A.")] };
        var result = CanonicalStoryContent.WithoutHeadings(story);
        Assert.Equal("A.\n\nB.", CanonicalStoryContent.Render(result));
        Assert.All(result.StorySections, x => Assert.Equal(string.Empty, x.Heading));
        Assert.Equal(new[] { 2, 1 }, result.StorySections.Select(x => x.Order));
        Assert.Equal(story.Title, result.Title);
        Assert.Equal(story.Lesson, result.Lesson);
        Assert.Equal(story.Description, result.Description);
    }

    private static StoryContentDto Story(string text) => new() { StorySections = [new(1, "", text)] };
    private static int Count(StoryContentDto story)
    {
        var text = CanonicalStoryContent.Render(story);
        return text.Length == 0 ? 0 : new StoryBlockParser().Parse(text).Count;
    }
}
