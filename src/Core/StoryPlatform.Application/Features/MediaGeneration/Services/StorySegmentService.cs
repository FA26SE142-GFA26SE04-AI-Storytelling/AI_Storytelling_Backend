using System.Collections.Generic;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

/// <summary>
/// Creates StorySegments from a StoryScene using paragraph-based splitting.
/// Offset convention: [StartOffset, EndOffset) — StartOffset inclusive, EndOffset exclusive.
/// TextContent == SceneText.Substring(StartOffset, EndOffset - StartOffset).
///
/// Separator detection: the method scans for either "\n\n" or "\r\n\r\n" between paragraphs and
/// uses the actual matched length so offsets stay correct for CRLF text. The captured separator
/// is stripped from TextContent so the audio pipeline never sees stray CR/LF.
/// </summary>
public sealed class StorySegmentService : IStorySegmentService
{
    /// <summary>
    /// Số tiếng tối đa của một đoạn đọc sau khi gộp. Bé cũng đọc to theo từng đoạn này, nên mức gộp là phần bé ở tuổi đó
    /// (ước chừng) đọc kịp trong một lần ghi âm khoảng 55 giây (<see cref="ReadingSessions.ReadAloudPolicy.MaxAudioBytes"/>).
    /// Truyện không ghi tuổi cụ thể thì tính theo tuổi nhỏ nhất của nhóm tuổi.
    /// </summary>
    public static int MaxWordsFor(Story story) =>
        (story.TargetAge ?? story.ListeningTargetAge ?? (story.AgeBand is "9-10" or "Age_9_10" ? 9 : 6)) switch
        {
            <= 6 => 35,
            7 => 45,
            8 => 55,
            9 => 65,
            _ => 75
        };

    public IReadOnlyList<StorySegment> CreateSegmentsForScene(StoryScene scene, int maxWords = 0, IReadOnlySet<string>? keepTexts = null)
    {
        var paragraphs = SplitParagraphs(scene);
        if (maxWords <= 0 || paragraphs.Count < 2) return paragraphs;

        // Đoạn đọc cũ dài nhất bắt đầu từ đoạn văn này: trả vị trí đoạn văn cuối, hoặc -1 nếu không có.
        int KeptEnd(int first)
        {
            if (keepTexts is null || keepTexts.Count == 0) return -1;
            for (var last = paragraphs.Count - 1; last >= first; last--)
                if (keepTexts.Contains(scene.SceneText[paragraphs[first].StartOffset..paragraphs[last].EndOffset])) return last;
            return -1;
        }

        var merged = new List<StorySegment>();
        for (var first = 0; first < paragraphs.Count;)
        {
            var last = KeptEnd(first);
            if (last < 0)
            {
                last = first;
                var words = CountWords(paragraphs[first].TextContent);
                while (last + 1 < paragraphs.Count && KeptEnd(last + 1) < 0
                       && words + CountWords(paragraphs[last + 1].TextContent) <= maxWords)
                    words += CountWords(paragraphs[++last].TextContent);
            }

            var segment = paragraphs[first];
            segment.SegmentOrder = merged.Count + 1;
            segment.EndOffset = paragraphs[last].EndOffset;
            segment.TextContent = scene.SceneText[segment.StartOffset..segment.EndOffset];
            merged.Add(segment);
            first = last + 1;
        }
        return merged;
    }

    private static int CountWords(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    private static IReadOnlyList<StorySegment> SplitParagraphs(StoryScene scene)
    {
        if (string.IsNullOrEmpty(scene.SceneText))
            return System.Array.Empty<StorySegment>();

        var segments = new List<StorySegment>();
        var cursor = 0;
        var length = scene.SceneText.Length;
        while (cursor < length)
        {
            var paragraphStart = cursor;
            var paragraphEnd = FindNextParagraphEnd(scene.SceneText, cursor);
            var paragraphLength = paragraphEnd - paragraphStart;

            // Skip whitespace-only paragraphs (no audio would be produced).
            if (!IsAllWhitespace(scene.SceneText, paragraphStart, paragraphLength))
            {
                var text = scene.SceneText.Substring(paragraphStart, paragraphLength);
                segments.Add(new StorySegment
                {
                    StorySceneId = scene.Id,
                    SegmentOrder = segments.Count + 1,
                    StartOffset = paragraphStart,
                    EndOffset = paragraphEnd,
                    TextContent = text,
                    CreatedAt = System.DateTime.UtcNow
                });
            }

            cursor = SkipParagraphSeparators(scene.SceneText, paragraphEnd);
            if (cursor == paragraphEnd)
            {
                // No separator consumed: end of string. Guard against infinite loop.
                break;
            }
        }
        return segments;
    }

    /// <summary>
    /// Returns the index of the first character that begins a paragraph separator, or the end of
    /// the string when no separator remains. Detects "\n\n" and "\r\n\r\n" exactly.
    /// </summary>
    private static int FindNextParagraphEnd(string text, int from)
    {
        var length = text.Length;
        var i = from;
        while (i < length)
        {
            var ch = text[i];
            if (ch != '\n' && ch != '\r') { i++; continue; }
            // We hit the start of a separator block. Probe the next non-separator boundary.
            if (TryMatchCrlfCrlf(text, i, length) || TryMatchLfLf(text, i, length))
            {
                return i;
            }
            // Single newline / CR without matching pair → not a paragraph boundary, keep scanning.
            i++;
        }
        return length;
    }

    private static bool TryMatchLfLf(string text, int i, int length) =>
        i + 1 < length && text[i] == '\n' && text[i + 1] == '\n';

    private static bool TryMatchCrlfCrlf(string text, int i, int length) =>
        i + 3 < length && text[i] == '\r' && text[i + 1] == '\n' &&
        text[i + 2] == '\r' && text[i + 3] == '\n';

    /// <summary>
    /// Advances past one full paragraph separator (either "\n\n" or "\r\n\r\n") and returns the new
    /// cursor. Returns the original index when no separator is present (caller guards loop).
    /// </summary>
    private static int SkipParagraphSeparators(string text, int from)
    {
        var length = text.Length;
        if (from >= length) return from;
        if (TryMatchCrlfCrlf(text, from, length)) return from + 4;
        if (TryMatchLfLf(text, from, length)) return from + 2;
        return from;
    }

    private static bool IsAllWhitespace(string text, int start, int length)
    {
        for (var k = 0; k < length; k++)
        {
            if (!char.IsWhiteSpace(text[start + k])) return false;
        }
        return true;
    }
}
