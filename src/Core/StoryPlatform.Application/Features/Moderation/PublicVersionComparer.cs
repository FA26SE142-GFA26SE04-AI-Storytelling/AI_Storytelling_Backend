using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.Moderation;

/// <summary>Builds a deterministic, non-AI comparison report for two public story versions.</summary>
public static class PublicVersionComparer
{
    public static PublicVersionComparisonDto Compare(PublicVersionSnapshot before, PublicVersionSnapshot current)
    {
        var result = new PublicVersionComparisonDto
        {
            BaseVersionId = before.Version.Id,
            BaseVersionNo = before.Version.VersionNo,
            CurrentVersionId = current.Version.Id,
            CurrentVersionNo = current.Version.VersionNo,
            IsIdentical = before.Fingerprint() == current.Fingerprint(),
            TextDiff = TextDiff.Compare(before.Version.Content, current.Version.Content)
                .Select(entry => new TextDiffEntryDto { Type = entry.Type, Before = entry.Before, After = entry.After })
                .ToList(),
            BaseMetrics = BuildMetrics(before.Version),
            CurrentMetrics = BuildMetrics(current.Version)
        };

        AddChangedField(result, "title", before.Version.Title, current.Version.Title);
        AddChangedField(result, "lesson", before.Version.Lesson, current.Version.Lesson);
        AddChangedField(result, "outlineOpening", before.Version.OutlineOpening, current.Version.OutlineOpening);
        AddChangedField(result, "outlineDevelopment", before.Version.OutlineDevelopment, current.Version.OutlineDevelopment);
        AddChangedField(result, "outlineEnding", before.Version.OutlineEnding, current.Version.OutlineEnding);

        CompareScenes(result, before, current);
        DiffKeyed(result.ArtifactChanges, "quiz", before.Quizzes, current.Quizzes,
            quiz => quiz.Question.Trim(), quiz => $"{quiz.Type}|{quiz.CorrectAnswer}|{quiz.Choices}|{quiz.SourceQuote}|{quiz.Explanation}|{quiz.Hint}|{quiz.LearningGoal}|{quiz.OptionFeedbackJson}");
        DiffKeyed(result.ArtifactChanges, "vocabulary", before.Vocabulary, current.Vocabulary,
            word => word.Term.Trim(), word => $"{word.Definition}|{word.SourceQuote}|{word.Example}");
        DiffKeyed(result.ArtifactChanges, "listening", before.Listening, current.Listening,
            PublicVersionSnapshot.ListeningKey,
            interaction => ListeningValue(interaction.StoryVersionId == before.Version.Id ? before : current, interaction));

        foreach (var change in result.ArtifactChanges)
        {
            change.Before = Describe(before, change);
            change.After = Describe(current, change);
        }
        return result;
    }

    private static string Describe(PublicVersionSnapshot snapshot, ArtifactChangeDto item)
    {
        bool Matches(string key) => string.Equals(key.Trim(), item.Key, StringComparison.OrdinalIgnoreCase);
        static string Lines(params (string Name, string? Value)[] fields) =>
            string.Join("\n", fields.Where(f => !string.IsNullOrWhiteSpace(f.Value)).Select(f => $"{f.Name} · {f.Value}"));
        IEnumerable<string> details = item.Kind switch
        {
            "quiz" => snapshot.Quizzes.Where(q => Matches(q.Question)).Select(q =>
                Lines(("Lựa chọn", q.Choices), ("Đáp án", q.CorrectAnswer), ("Giải thích", q.Explanation),
                    ("Gợi ý", q.Hint), ("Căn cứ", q.SourceQuote), ("Mục tiêu", q.LearningGoal))),
            "vocabulary" => snapshot.Vocabulary.Where(w => Matches(w.Term)).Select(w =>
                Lines(("Nghĩa", w.Definition), ("Ví dụ", w.Example), ("Căn cứ", w.SourceQuote))),
            _ => snapshot.Listening.Where(i => Matches(PublicVersionSnapshot.ListeningKey(i))).Select(i =>
                Lines(("Câu hỏi", i.Prompt), ("Gợi ý", i.Hint), ("Giải thích", i.Explanation),
                    ("Căn cứ", i.SourceQuote), ("Lựa chọn", string.Join("\n", snapshot.OptionsOf(i.Id)
                        .Select(o => $"{o.Text} {(o.IsMatch == true ? "✓" : "")} {o.Feedback}".Trim())))))
        };
        return string.Join("\n", details);
    }

    private static PublicVersionMetricsDto BuildMetrics(StoryVersion version)
    {
        var words = (version.Content ?? string.Empty)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        var sentences = TextDiff.SplitUnits(version.Content).Count;
        return new PublicVersionMetricsDto
        {
            WordCount = words,
            SafetyScore = version.SafetyScore,
            SentenceCount = sentences,
            AverageSentenceLength = sentences == 0 ? 0 : Math.Round((double)words / sentences, 2),
            ReadabilityFkgl = version.ReadabilityFkgl,
            ReadabilityFre = version.ReadabilityFre
        };
    }

    private static void AddChangedField(PublicVersionComparisonDto result, string name, string? before, string? after)
    {
        if (!string.Equals(before ?? string.Empty, after ?? string.Empty, StringComparison.Ordinal))
        {
            result.ChangedFields.Add(name);
            result.FieldChanges.Add(new TextDiffEntryDto { Type = name, Before = before, After = after });
        }
    }

    private static void CompareScenes(
        PublicVersionComparisonDto result, PublicVersionSnapshot before, PublicVersionSnapshot current)
    {
        var beforeScenes = before.Scenes.GroupBy(scene => scene.SceneIndex)
            .ToDictionary(group => group.Key, group => group.First());
        var currentScenes = current.Scenes.GroupBy(scene => scene.SceneIndex)
            .ToDictionary(group => group.Key, group => group.First());

        foreach (var index in beforeScenes.Keys.Union(currentScenes.Keys).OrderBy(index => index))
        {
            var inBefore = beforeScenes.TryGetValue(index, out var oldScene);
            var inCurrent = currentScenes.TryGetValue(index, out var newScene);
            if (!inBefore)
            {
                result.SceneChanges.Add(new SceneChangeDto
                {
                    SceneIndex = index, Change = "added", TextChanged = true, ImageChanged = true, AudioChanged = true
                });
            }
            else if (!inCurrent)
            {
                result.SceneChanges.Add(new SceneChangeDto
                {
                    SceneIndex = index, Change = "removed", TextChanged = true, ImageChanged = true, AudioChanged = true
                });
            }
            else
            {
                var textChanged = oldScene!.SceneText != newScene!.SceneText;
                var imageChanged = before.ImageKey(oldScene.Id) != current.ImageKey(newScene.Id);
                var audioChanged = before.AudioKey(oldScene.Id) != current.AudioKey(newScene.Id);
                if (textChanged || imageChanged || audioChanged)
                {
                    result.SceneChanges.Add(new SceneChangeDto
                    {
                        SceneIndex = index,
                        Change = "modified",
                        TextChanged = textChanged,
                        ImageChanged = imageChanged,
                        AudioChanged = audioChanged
                    });
                }
            }
        }
    }

    private static void DiffKeyed<T>(
        List<ArtifactChangeDto> changes,
        string kind,
        IEnumerable<T> before,
        IEnumerable<T> after,
        Func<T, string> key,
        Func<T, string> value)
    {
        var oldItems = before.GroupBy(key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => value(group.First()), StringComparer.OrdinalIgnoreCase);
        var newItems = after.GroupBy(key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => value(group.First()), StringComparer.OrdinalIgnoreCase);

        foreach (var removedKey in oldItems.Keys.Where(itemKey => !newItems.ContainsKey(itemKey)))
        {
            changes.Add(new ArtifactChangeDto { Kind = kind, Change = "removed", Key = removedKey });
        }

        foreach (var addedKey in newItems.Keys.Where(itemKey => !oldItems.ContainsKey(itemKey)))
        {
            changes.Add(new ArtifactChangeDto { Kind = kind, Change = "added", Key = addedKey });
        }

        foreach (var sharedKey in newItems.Keys.Where(itemKey =>
                     oldItems.ContainsKey(itemKey) && oldItems[itemKey] != newItems[itemKey]))
        {
            changes.Add(new ArtifactChangeDto { Kind = kind, Change = "modified", Key = sharedKey });
        }
    }

    // Option và media phải lấy từ snapshot chứa tương tác tương ứng.
    private static string ListeningValue(PublicVersionSnapshot snapshot, ListeningInteraction interaction) =>
        $"{snapshot.ListeningValues(interaction)}#{snapshot.ListeningMediaKey(interaction)}";
}
