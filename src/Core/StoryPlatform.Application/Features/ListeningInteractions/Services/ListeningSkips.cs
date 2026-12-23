using System.Text.Json;
using System.Text.Json.Nodes;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ListeningInteractions.Services;

/// <summary>
/// Loại tương tác người tạo đã chủ động bỏ vì tranh hoặc âm thanh của nó không tạo được. Ghi ở job media của bản truyện, để bước
/// kiểm tra đủ bộ không đòi và bước tạo bù không tạo lại loại đó.
/// </summary>
internal static class ListeningSkips
{
    private const string Property = "skippedListening";

    internal static async Task<IReadOnlySet<(int Age, ListeningInteractionType Type)>> LoadAsync(IUnitOfWork uow, int versionId, CancellationToken ct) =>
        (await uow.Repository<StoryGenerationJob>().FindAsync(x => x.StoryVersionId == versionId && !x.IsDeleted &&
            x.Operation == GenerationJobOperation.GenerateMediaPackage && x.ParentStoryPackageId == null, cancellationToken: ct))
        .SelectMany(Read).ToHashSet();

    internal static void Add(StoryGenerationJob media, int age, ListeningInteractionType type)
    {
        var root = Parse(media.GenerationMetadataJson) ?? new JsonObject();
        if (root[Property] is not JsonArray skipped) root[Property] = skipped = new JsonArray();
        skipped.Add($"{age}:{type}");
        media.GenerationMetadataJson = root.ToJsonString();
    }

    private static IEnumerable<(int Age, ListeningInteractionType Type)> Read(StoryGenerationJob media)
    {
        if (Parse(media.GenerationMetadataJson)?[Property] is not JsonArray skipped) yield break;
        foreach (var item in skipped)
            if (item is JsonValue value && value.TryGetValue<string>(out var text) && text.Split(':') is [var age, var type] &&
                int.TryParse(age, out var targetAge) && Enum.TryParse<ListeningInteractionType>(type, out var skippedType))
                yield return (targetAge, skippedType);
    }

    private static JsonObject? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonNode.Parse(json) as JsonObject; }
        catch (JsonException) { return null; }
    }
}
