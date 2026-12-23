using System.Text.Json;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

/// <summary>Bé đang ở đâu trong truyện và được chuyển tới những trang nào.</summary>
public sealed partial class ChildStorytellingService
{
    /// <summary>
    /// Bé này đã nghe hết đúng bản truyện này: đã đọc xong một lần, hoặc đã nghe tới hết đoạn cuối (gộp cả các lần nghe dở). Khi đó
    /// không còn phần nào phải giữ kín, bé nghe lại từ đoạn nào cũng được.
    /// </summary>
    private async Task<bool> HasHeardWholeStoryAsync(
        ReadingSession session, int versionId, ChildListeningCatalog.Loaded catalog, IReadOnlyList<TelemetryLog> telemetry,
        StorytellingHeardContext heardThisTime, CancellationToken ct)
    {
        if (heardThisTime.HasReachedTheEnd(catalog.Scenes, catalog.Segments)) return true;

        var before = await _unitOfWork.Repository<ReadingSession>().FindAsync(
            other => other.ChildProfileId == session.ChildProfileId && other.StoryId == session.StoryId
                     && other.StoryVersionId == versionId && other.Id != session.Id && !other.IsDeleted,
            cancellationToken: ct);
        if (before.Any(other => other.Status == SessionStatus.Completed)) return true;
        if (before.Count == 0) return false;

        var ids = before.Select(other => other.Id).ToList();
        var earlier = await _unitOfWork.Repository<TelemetryLog>().FindAsync(
            log => ids.Contains(log.ReadingSessionId) && !log.IsDeleted
                   && (log.EventType == TelemetryEventType.PageViewed || log.EventType == TelemetryEventType.PageCompleted
                       || log.EventType == TelemetryEventType.TtsStarted || log.EventType == TelemetryEventType.TtsCompleted),
            cancellationToken: ct);
        return StorytellingHeardContextResolver.Build([.. earlier, .. telemetry]).HasReachedTheEnd(catalog.Scenes, catalog.Segments);
    }

    private static StorytellingPagePosition PositionOf(
        ReadingSession session, ChildListeningCatalog.Loaded catalog, StoryScene currentScene, StorySegment currentSegment, double? heardTextRatio,
        StorytellingHeardContext heard, StorytellingHeardContext heardThisTime, IReadOnlyList<TelemetryLog> telemetry,
        IReadOnlyList<int>? pagesPerScene, int? currentPage, int? lastPageOfCurrentScene, bool currentSceneAccessible)
    {
        var sceneOfPage = SceneOfPages(catalog.Scenes, pagesPerScene);
        var page = currentPage is > 0 ? currentPage.Value : Math.Max(1, sceneOfPage.IndexOf(currentScene.SceneIndex) + 1);
        // "Vừa nghe" là của lần nghe này, kể cả khi truyện đã nghe hết ở lần trước.
        var justNow = session.Status == SessionStatus.Completed ? heard : heardThisTime;
        var heardThisPage = justNow.FilterHeardSegments(catalog.Scenes, catalog.Segments, currentScene)
                                .Any(segment => segment.StorySceneId == currentScene.Id)
                            || currentSceneAccessible && StorytellingPartialScene.Split(currentSegment.TextContent, heardTextRatio).Heard.Length > 0;
        var next = page < sceneOfPage.Count
                   && IsReached(page + 1, sceneOfPage, currentScene, lastPageOfCurrentScene, currentSceneAccessible, heard) ? page + 1 : 0;
        return new StorytellingPagePosition(page, heardThisPage ? page : Math.Max(1, page - 1), sceneOfPage.Count, next,
            LeftOffPage(telemetry, catalog.Scenes, sceneOfPage, page));
    }

    /// <summary>
    /// Trang truyện đang kể dở lúc bé xin quay lại. Quay lại nhiều lần liền (4 về 2, rồi về 1) thì vẫn là trang xa nhất đã rời đi.
    /// </summary>
    private static int LeftOffPage(
        IReadOnlyList<TelemetryLog> telemetry, IReadOnlyCollection<StoryScene> scenes, List<int> sceneOfPage, int page)
    {
        var sceneIndexes = scenes.ToDictionary(scene => scene.Id, scene => scene.SceneIndex);
        return telemetry.Where(log => log.EventType == TelemetryEventType.StorytellingTurn)
            .Select(log => ReplayedFrom(log.EventPayload) is { } sceneId && sceneIndexes.TryGetValue(sceneId, out var index)
                ? sceneOfPage.IndexOf(index) + 1 : 0)
            .Where(from => from > page).DefaultIfEmpty(0).Max();
    }

    private static int? ReplayedFrom(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload)) return null;
        try
        {
            using var document = JsonDocument.Parse(payload);
            var turn = document.RootElement;
            return turn.ValueKind == JsonValueKind.Object
                   && turn.TryGetProperty("action", out var action) && action.ValueEquals(StorytellingActions.ReplaySegment)
                   && turn.TryGetProperty("sceneId", out var scene) && scene.TryGetInt32(out var id) ? id : null;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Cảnh có nhiều tranh: trang sau của chính cảnh đang kể vẫn là phần chưa nghe.</summary>
    private static bool IsReached(
        int page, List<int> sceneOfPage, StoryScene currentScene, int? lastPageOfCurrentScene, bool currentSceneAccessible, StorytellingHeardContext heard)
    {
        var scene = sceneOfPage[page - 1];
        return (heard.IsSceneAccessible(scene) || currentSceneAccessible && scene <= currentScene.SceneIndex)
               && (scene != currentScene.SceneIndex || page <= (lastPageOfCurrentScene ?? int.MaxValue));
    }
}
