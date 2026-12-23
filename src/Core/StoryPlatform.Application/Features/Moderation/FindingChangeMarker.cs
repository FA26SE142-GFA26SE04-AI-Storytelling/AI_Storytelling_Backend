using System.Text.RegularExpressions;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation;

/// <summary>
/// Ghép mục lỗi với kết quả so sánh hai phiên bản: tại vị trí bị đánh dấu có đổi hay chưa.
/// "Changed" chỉ nghĩa là chỗ đó có đổi, không phải sửa đúng; quyết định đúng/sai là của kiểm duyệt viên.
/// </summary>
public static class FindingChangeMarker
{
    public const string Changed = "Changed";
    public const string Unchanged = "Unchanged";
    public const string Removed = "Removed";
    public const string NotComparable = "NotComparable";

    private const int ExcerptLength = 300;
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    private readonly record struct Outcome(string Status, string? Before = null, string? After = null, string? Key = null);

    public static List<FindingChangeMarkDto> Build(
        IEnumerable<ModerationReviewFinding> findings, PublicVersionSnapshot before,
        PublicVersionSnapshot current, PublicVersionComparisonDto comparison) =>
        findings.Where(f => f.StoryVersionId == comparison.BaseVersionId && f.StoryVersionId == before.Version.Id).OrderBy(f => f.Id).Select(f =>
        {
            var outcome = Evaluate(f, before, current, comparison);
            return new FindingChangeMarkDto
            {
                FindingId = f.Id, PartType = f.PartType, PartId = f.PartId, SceneIndex = f.SceneIndex, Quote = f.Quote,
                Key = outcome.Key, Severity = f.Severity, Note = f.Note, CreatorResponse = f.CreatorResponse,
                Status = outcome.Status, Before = outcome.Before, After = outcome.After,
                FixedButUnchanged = f.CreatorResponse == FindingCreatorResponse.Fixed && outcome.Status == Unchanged
            };
        }).ToList();

    private static Outcome Evaluate(ModerationReviewFinding f, PublicVersionSnapshot before,
        PublicVersionSnapshot current, PublicVersionComparisonDto comparison) => f.PartType switch
    {
        PublicReviewRequirements.SceneTextPart => SceneText(f, before, current),
        PublicReviewRequirements.SceneImagePart => SceneMedia(f, comparison, change => change.ImageChanged),
        PublicReviewRequirements.SceneAudioPart => SceneMedia(f, comparison, change => change.AudioChanged),
        PublicReviewRequirements.QuizPart => Artifact("quiz",
            before.Quizzes.FirstOrDefault(x => x.Id == f.PartId)?.Question, comparison),
        PublicReviewRequirements.VocabularyPart => Artifact("vocabulary",
            before.Vocabulary.FirstOrDefault(x => x.Id == f.PartId)?.Term, comparison),
        PublicReviewRequirements.ListeningPart => Artifact("listening",
            before.Listening.FirstOrDefault(x => x.Id == f.PartId) is { } interaction
                ? PublicVersionSnapshot.ListeningKey(interaction) : null, comparison),
        PublicReviewRequirements.MetadataPart => Metadata(comparison),
        _ => new Outcome(NotComparable)
    };

    private static Outcome SceneText(ModerationReviewFinding f, PublicVersionSnapshot before, PublicVersionSnapshot current)
    {
        var oldScene = before.Scenes.FirstOrDefault(s => s.SceneIndex == f.SceneIndex);
        if (f.SceneIndex is null || oldScene is null) return new Outcome(NotComparable);
        var newScene = current.Scenes.FirstOrDefault(s => s.SceneIndex == f.SceneIndex);
        if (newScene is null) return new Outcome(Removed, Excerpt(oldScene.SceneText));
        var changed = string.IsNullOrWhiteSpace(f.Quote)
            ? !string.Equals(oldScene.SceneText, newScene.SceneText, StringComparison.Ordinal)
            : !Normalize(newScene.SceneText).Contains(Normalize(f.Quote), StringComparison.Ordinal);
        return new Outcome(changed ? Changed : Unchanged, Excerpt(oldScene.SceneText), Excerpt(newScene.SceneText));
    }

    private static Outcome SceneMedia(ModerationReviewFinding f, PublicVersionComparisonDto comparison, Func<SceneChangeDto, bool> flag)
    {
        if (f.SceneIndex is null) return new Outcome(NotComparable);
        var change = comparison.SceneChanges.FirstOrDefault(c => c.SceneIndex == f.SceneIndex);
        if (change is null) return new Outcome(Unchanged);
        if (change.Change == "removed") return new Outcome(Removed);
        return new Outcome(flag(change) ? Changed : Unchanged);
    }

    private static Outcome Artifact(string kind, string? key, PublicVersionComparisonDto comparison)
    {
        if (string.IsNullOrWhiteSpace(key)) return new Outcome(NotComparable);
        var change = comparison.ArtifactChanges.FirstOrDefault(a =>
            a.Kind == kind && string.Equals(a.Key.Trim(), key.Trim(), StringComparison.OrdinalIgnoreCase));
        var status = change?.Change switch { "modified" => Changed, "removed" => Removed, _ => Unchanged };
        return new Outcome(status, Excerpt(change?.Before), Excerpt(change?.After), key.Trim());
    }

    private static Outcome Metadata(PublicVersionComparisonDto comparison)
    {
        var fields = comparison.FieldChanges.Where(x => x.Type is "title" or "lesson" or "lessonMessage").ToList();
        if (fields.Count == 0) return new Outcome(Unchanged);
        string Join(Func<TextDiffEntryDto, string?> pick) =>
            string.Join("\n", fields.Select(x => $"{x.Type switch { "title" => "Tiêu đề", "lesson" => "Bài học", _ => "Lời nhắn cho bé" }} · {pick(x)}"));
        return new Outcome(Changed, Excerpt(Join(x => x.Before)), Excerpt(Join(x => x.After)));
    }

    private static string Normalize(string? text) => Spaces.Replace(text ?? string.Empty, " ").Trim();

    private static string? Excerpt(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var value = text.Trim();
        if (value.Length <= ExcerptLength) return value;
        var end = ExcerptLength - 1;
        if (char.IsHighSurrogate(value[end - 1])) end--;
        return value[..end] + "…";
    }
}
