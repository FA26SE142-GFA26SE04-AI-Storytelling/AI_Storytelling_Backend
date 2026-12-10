namespace StoryPlatform.Application.Features.MediaGeneration.Interfaces;

public sealed record StorytellingFactSegmentBrief(
    int SegmentId,
    int SceneIndex,
    int SegmentOrder,
    string Text);

public sealed record StorytellingFactExtractionBrief(
    string Title,
    string? Lesson,
    IReadOnlyList<StorytellingFactSegmentBrief> Segments);

public sealed record AuthoredStorytellingFact(
    string Category,
    string Title,
    string Statement,
    IReadOnlyList<string> Keywords,
    IReadOnlyList<int> EvidenceSegmentIds);

/// <summary>
/// Đề xuất bộ dữ kiện căn cứ (nhân vật, sự kiện, nguyên nhân, kết quả, bài học) gắn mã đoạn truyện để Creator duyệt.
/// </summary>
public interface IStorytellingFactAuthor
{
    Task<IReadOnlyList<AuthoredStorytellingFact>> SuggestAsync(
        StorytellingFactExtractionBrief brief, CancellationToken ct = default);
}
