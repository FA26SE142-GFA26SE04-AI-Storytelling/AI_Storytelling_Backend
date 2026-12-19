using System.Text.Json;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

public sealed class MediaContextBuilder : IMediaContextBuilder
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public string Build(MediaContextBuildRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Content)) throw new InvalidOperationException("EMPTY_CANONICAL_CONTENT");
        return JsonSerializer.Serialize(new
        {
            schemaVersion = 2,
            sourceStoryVersionId = request.StoryVersionId,
            storyFacts = new
            {
                request.Title,
                request.Lesson,
                approvedOutline = new { request.OutlineOpening, request.OutlineDevelopment, request.OutlineEnding },
                canonicalContent = request.Content,
                acceptedInput = ParseJson(request.AcceptedInputJson),
                acceptedContext = ParseJson(request.ContextSnapshotJson)
            },
            visualDesign = new
            {
                style = string.IsNullOrWhiteSpace(request.StyleGuide)
                    ? ProviderVisualDesign.DefaultStyle
                    : $"{ProviderVisualDesign.DefaultStyle}. {request.StyleGuide.Trim()}",
                characters = CharacterSheet(request),
                setting = string.IsNullOrWhiteSpace(request.AuthorSetting) ? null : request.AuthorSetting.Trim(),
                continuityRule = "Keep character identity, clothing, important objects, locations and timeline consistent.",
                prohibitedChanges = new[] { "plot", "lesson", "character identity", "canonical scene text" }
            }
        }, JsonOptions);
    }

    // Bảng nhân vật cho tranh: ưu tiên bảng thiết kế đã trích; không có thì dùng ô Nhân vật tác giả nhập.
    private static string? CharacterSheet(MediaContextBuildRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.CharacterGuide)) return request.CharacterGuide.Trim();
        var authored = request.AuthorCharacters?.Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToArray();
        return authored is { Length: > 0 } ? string.Join("\n", authored) : null;
    }

    private static JsonElement? ParseJson(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try { return JsonSerializer.Deserialize<JsonElement>(value); }
        catch (JsonException) { throw new InvalidOperationException("INVALID_MEDIA_CONTEXT_SOURCE"); }
    }
}
