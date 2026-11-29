using System.Text.RegularExpressions;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Contracts.AI.Models;

namespace StoryPlatform.Application.Features.ContentGeneration.Quality;

/// <summary>Adds paragraph breaks at sentence boundaries without changing story characters.</summary>
public static class StoryParagraphSplitter
{
    public static StoryContentDto EnsureMinimum(StoryContentDto story, int minimum, int maximum)
    {
        var parser = new StoryBlockParser();
        var rendered = CanonicalStoryContent.Render(story);
        if (rendered.Length == 0) return story;
        var count = parser.Parse(rendered).Count;
        var target = Math.Min(minimum, maximum);
        while (count < target)
        {
            var candidates = story.StorySections.Select((section, index) => (section, index))
                .OrderBy(x => x.section.Order)
                .Where(x => !string.IsNullOrEmpty(x.section.Content))
                .SelectMany(x => parser.Parse(x.section.Content).Select(block =>
                    (SectionIndex: x.index, Block: block, Sentences: SentenceSplitter.Split(NormalizeQuotes(block.Text)))))
                .Where(x => x.Sentences.Count >= 2)
                .OrderByDescending(x => x.Sentences.Count >= 4)
                .ThenByDescending(x => Regex.Matches(x.Block.Text, @"\S+").Count);
            var split = false;
            foreach (var candidate in candidates)
            {
                var text = candidate.Block.Text;
                var sentenceText = NormalizeQuotes(text);
                var sentences = candidate.Sentences;
                var starts = new int[sentences.Count];
                var ends = new int[sentences.Count];
                var offset = 0;
                for (var i = 0; i < sentences.Count; i++)
                {
                    starts[i] = sentenceText.IndexOf(sentences[i], offset, StringComparison.Ordinal);
                    ends[i] = starts[i] + sentences[i].Length;
                    offset = ends[i];
                }
                var minimumSide = sentences.Count >= 4 ? 2 : 1;
                var boundary = Enumerable.Range(minimumSide, sentences.Count - 2 * minimumSide + 1)
                    .Where(i => starts[i] > ends[i - 1] &&
                        text[ends[i - 1]..starts[i]].All(char.IsWhiteSpace))
                    .OrderBy(i => Math.Abs((double)ends[i - 1] - text.TrimEnd().Length / 2d))
                    .FirstOrDefault(-1);
                if (boundary < 0) continue;
                var section = story.StorySections[candidate.SectionIndex];
                var start = candidate.Block.StartOffset + ends[boundary - 1];
                var end = candidate.Block.StartOffset + starts[boundary];
                var sections = story.StorySections.ToArray();
                sections[candidate.SectionIndex] = section with
                { Content = section.Content[..start] + "\n\n" + section.Content[end..] };
                story = story with { StorySections = sections };
                count = parser.Parse(CanonicalStoryContent.Render(story)).Count;
                split = true;
                break;
            }
            if (!split) break;
        }
        return story;
    }

    // One-character replacements preserve offsets; only the original text is ever written back.
    private static string NormalizeQuotes(string text) => text.Replace('“', '"').Replace('”', '"')
        .Replace('«', '"').Replace('»', '"');
}
