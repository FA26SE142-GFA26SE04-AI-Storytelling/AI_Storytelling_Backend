using System.Text.Json;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

/// <summary>
/// Chuẩn hóa và lưu tùy chọn chế độ giọng kể (<c>standard</c> hoặc <c>directed</c>)
/// trong <see cref="StoryGenerationJob.GenerationMetadataJson"/> mà không cần đổi schema DB.
/// </summary>
public static class NarrationModeSelection
{
    public const string Standard = "standard";
    public const string Directed = "directed";

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Standard;
        var trimmed = value.Trim();
        if (string.Equals(trimmed, Standard, StringComparison.OrdinalIgnoreCase)) return Standard;
        if (string.Equals(trimmed, Directed, StringComparison.OrdinalIgnoreCase)) return Directed;
        throw new BadRequestException("Chế độ giọng kể không hợp lệ.");
    }

    public static string Read(StoryGenerationJob? job)
    {
        if (string.IsNullOrWhiteSpace(job?.GenerationMetadataJson)) return Standard;
        try
        {
            using var doc = JsonDocument.Parse(job.GenerationMetadataJson);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("narrationMode", out var mode) &&
                mode.ValueKind == JsonValueKind.String &&
                string.Equals(mode.GetString(), Directed, StringComparison.OrdinalIgnoreCase))
            {
                return Directed;
            }
            return Standard;
        }
        catch (JsonException)
        {
            return Standard;
        }
    }

    public static string? WriteMetadata(string? mediaMode, string? narrationMode)
    {
        var normalizedNarration = Normalize(narrationMode);
        if (!string.IsNullOrWhiteSpace(mediaMode))
        {
            return normalizedNarration == Directed
                ? JsonSerializer.Serialize(new { mediaMode, narrationMode = Directed })
                : JsonSerializer.Serialize(new { mediaMode });
        }

        return normalizedNarration == Directed
            ? JsonSerializer.Serialize(new { narrationMode = Directed })
            : null;
    }
}
