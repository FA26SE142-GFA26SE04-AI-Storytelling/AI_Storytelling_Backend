using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Domain.Entities;
using Xunit;

namespace StoryPlatform.UnitTests;

/// <summary>
/// Phase 5 tests for StorySegmentService. Validates [start,end) offset convention
/// and round-trip preservation of paragraph text.
/// </summary>
public sealed class StorySegmentServiceTests
{
    [Fact]
    public void CreateSegmentsForScene_SingleParagraph_ReturnsOneSegment()
    {
        var service = new StorySegmentService();
        var scene = new StoryScene { Id = 1, SceneText = "Hello world." };

        var segments = service.CreateSegmentsForScene(scene);

        Assert.Single(segments);
        Assert.Equal(1, segments[0].SegmentOrder);
        Assert.Equal(0, segments[0].StartOffset);
        Assert.Equal("Hello world.".Length, segments[0].EndOffset);
        Assert.Equal("Hello world.", segments[0].TextContent);
    }

    [Fact]
    public void CreateSegmentsForScene_TwoParagraphs_ReturnsTwoSegments()
    {
        var service = new StorySegmentService();
        var text = "Ngày xưa.\n\nCó một con thỏ.";
        var scene = new StoryScene { Id = 1, SceneText = text };

        var segments = service.CreateSegmentsForScene(scene);

        Assert.Equal(2, segments.Count);
        Assert.Equal(1, segments[0].SegmentOrder);
        Assert.Equal(2, segments[1].SegmentOrder);
        Assert.Equal("Ngày xưa.", segments[0].TextContent);
        Assert.Equal("Có một con thỏ.", segments[1].TextContent);
        // [start, end) — second segment starts after separator.
        Assert.Equal(segments[0].EndOffset + 2, segments[1].StartOffset);
    }

    [Fact]
    public void CreateSegmentsForScene_EmptyText_ReturnsEmpty()
    {
        var service = new StorySegmentService();
        var scene = new StoryScene { Id = 1, SceneText = "" };

        var segments = service.CreateSegmentsForScene(scene);

        Assert.Empty(segments);
    }

    [Fact]
    public void CreateSegmentsForScene_SegmentTextRoundtripsFromScene()
    {
        var service = new StorySegmentService();
        const string text = "A\n\nB\n\nC";
        var scene = new StoryScene { Id = 1, SceneText = text };

        var segments = service.CreateSegmentsForScene(scene);

        foreach (var segment in segments)
        {
            var slice = text[segment.StartOffset..segment.EndOffset];
            Assert.Equal(slice, segment.TextContent);
        }
    }

    [Fact]
    public void CreateSegmentsForScene_CrlfSeparator_OffsetsAreAccurate()
    {
        var service = new StorySegmentService();
        var text = "Ngày xưa.\r\n\r\nCó một con thỏ.";
        var scene = new StoryScene { Id = 1, SceneText = text };

        var segments = service.CreateSegmentsForScene(scene);

        Assert.Equal(2, segments.Count);
        Assert.Equal("Ngày xưa.", segments[0].TextContent);
        Assert.Equal("Có một con thỏ.", segments[1].TextContent);
        // Second segment starts after the CRLFCRLF separator (4 chars), not 2.
        Assert.Equal(segments[0].EndOffset + 4, segments[1].StartOffset);
    }

    [Fact]
    public void CreateSegmentsForScene_CrlfSeparator_TextContentHasNoTrailingCarriageReturn()
    {
        var service = new StorySegmentService();
        var text = "A\r\n\r\nB";
        var scene = new StoryScene { Id = 1, SceneText = text };

        var segments = service.CreateSegmentsForScene(scene);

        Assert.Equal("A", segments[0].TextContent);
        Assert.Equal("B", segments[1].TextContent);
        Assert.DoesNotContain("\r", segments[0].TextContent);
        Assert.DoesNotContain("\r", segments[1].TextContent);
    }

    [Fact]
    public void CreateSegmentsForScene_WhitespaceOnlyParagraphs_AreSkipped()
    {
        var service = new StorySegmentService();
        // Three separators and a stray whitespace-only "paragraph" between two real ones.
        var text = "A\n\n   \n\nB";
        var scene = new StoryScene { Id = 1, SceneText = text };

        var segments = service.CreateSegmentsForScene(scene);

        Assert.Equal(2, segments.Count);
        Assert.Equal("A", segments[0].TextContent);
        Assert.Equal("B", segments[1].TextContent);
    }

    private static string Words(string word, int count) => string.Join(' ', Enumerable.Repeat(word, count));

    [Fact]
    public void Merging_JoinsShortNeighbours_LeavesLongOnesAlone_AndKeepsOffsets()
    {
        string a = Words("a", 80), b = Words("b", 12), c = Words("c", 12), d = Words("d", 60);
        var text = $"{a}\n\n{b}\r\n\r\n{c}\n\n{d}\n\n";
        var scene = new StoryScene { Id = 1, SceneText = text };

        var segments = new StorySegmentService().CreateSegmentsForScene(scene, 75);

        Assert.Equal([a, $"{b}\r\n\r\n{c}", d], segments.Select(x => x.TextContent));
        Assert.Equal([1, 2, 3], segments.Select(x => x.SegmentOrder));
        Assert.All(segments, x => Assert.Equal(text[x.StartOffset..x.EndOffset], x.TextContent));
    }

    [Theory]
    [InlineData(35, 40, 1)] // vừa đúng 75 tiếng
    [InlineData(35, 41, 2)]
    public void Merging_StopsAtTheWordLimit(int first, int second, int expected)
    {
        var scene = new StoryScene { Id = 1, SceneText = $"{Words("a", first)}\n\n{Words("b", second)}" };

        Assert.Equal(expected, new StorySegmentService().CreateSegmentsForScene(scene, 75).Count);
    }

    [Fact]
    public void Merging_KeepsTheBoundariesOfAlreadyVoicedText()
    {
        var service = new StorySegmentService();
        var scene = new StoryScene { Id = 1, SceneText = "X\n\nA\n\nB\n\nC\n\nD" };

        Assert.Equal(["X", "A", "B\n\nC", "D"], service.CreateSegmentsForScene(scene, 75, new HashSet<string> { "A", "B\n\nC" })
            .Select(x => x.TextContent));
        Assert.Single(service.CreateSegmentsForScene(scene, 75, new HashSet<string>()));
    }

    [Theory]
    [InlineData(10, null, "9-10", 75)]
    [InlineData(6, 10, "9-10", 35)]
    [InlineData(null, 8, "6-8", 55)]
    [InlineData(null, null, "9-10", 65)]
    [InlineData(null, null, "6-8", 35)]
    public void MaxWords_FollowsTheAgeTheStoryIsWrittenFor(int? target, int? listening, string band, int expected) =>
        Assert.Equal(expected, StorySegmentService.MaxWordsFor(new Story { TargetAge = target, ListeningTargetAge = listening, AgeBand = band }));
}
