using System.Collections.Generic;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.MediaGeneration.Interfaces;

/// <summary>
/// Splits a story scene into audio segments (StorySegments) with character offsets.
/// Used to create sub-scene TTS units with word-level timing marks.
/// </summary>
public interface IStorySegmentService
{
    /// <param name="maxWords">Gộp các đoạn văn liền nhau thành một đoạn đọc khi tổng số tiếng không vượt mức này;
    /// 0 thì mỗi đoạn văn là một đoạn đọc.</param>
    /// <param name="keepTexts">Lời của các đoạn đọc đã có giọng: giữ đúng ranh giới cũ để dùng lại được giọng đó.</param>
    IReadOnlyList<StorySegment> CreateSegmentsForScene(StoryScene scene, int maxWords = 0, IReadOnlySet<string>? keepTexts = null);
}
