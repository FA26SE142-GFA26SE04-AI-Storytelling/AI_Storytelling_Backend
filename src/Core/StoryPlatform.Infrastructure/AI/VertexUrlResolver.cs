using System;

namespace StoryPlatform.Infrastructure.AI;

/// <summary>
/// Resolves the Vertex AI or Gemini REST endpoint URL for a given model.
/// When Location is "global", Google Cloud uses domain aiplatform.googleapis.com (without global- subdomain).
/// The multi-regions "us" and "eu" use aiplatform.{location}.rep.googleapis.com.
/// For regional locations (e.g. "us-central1"), it uses {location}-aiplatform.googleapis.com.
/// </summary>
public static class VertexUrlResolver
{
    public static string Resolve(VertexOptions vertex, GeminiOptions gemini, string model)
    {
        if (!vertex.UseVertex)
        {
            return $"{gemini.Endpoint.TrimEnd('/')}/{model}:generateContent";
        }

        var host = ResolveHost(vertex);

        return $"https://{host}/v1/projects/{vertex.ProjectId}/locations/{vertex.Location}/publishers/google/models/{model}:generateContent";
    }

    public static string ResolveHost(VertexOptions vertex) =>
        vertex.Location.ToLowerInvariant() switch
        {
            "global" => "aiplatform.googleapis.com",
            "us" or "eu" => $"aiplatform.{vertex.Location.ToLowerInvariant()}.rep.googleapis.com",
            _ => $"{vertex.Location}-aiplatform.googleapis.com"
        };
}
