using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Moderation;

public class FindingChangeMarkerTests
{
    private const int OldVersion = 10, NewVersion = 11;

    private static PublicVersionSnapshot Snapshot(int versionId, string title = "Tên", string lesson = "Bài học",
        IEnumerable<StoryScene>? scenes = null, IEnumerable<QuizItem>? quizzes = null,
        IEnumerable<StoryVocabulary>? vocabulary = null, IEnumerable<ListeningInteraction>? listening = null) =>
        new(new StoryVersion { Id = versionId, VersionNo = versionId, Title = title, Lesson = lesson, Content = "Một. Hai." },
            (scenes ?? []).ToList(), [], [], [], (quizzes ?? []).ToList(), (vocabulary ?? []).ToList(), (listening ?? []).ToList(), []);

    private static StoryScene Scene(int versionId, int index, string text) =>
        new() { Id = versionId * 100 + index, StoryVersionId = versionId, SceneIndex = index, SceneText = text };

    private static ModerationReviewFinding Finding(string part, int? partId = null, int? scene = null, string? quote = null,
        FindingCreatorResponse? response = null, int id = 1, int version = OldVersion) =>
        new() { Id = id, StoryVersionId = version, PartType = part, PartId = partId, SceneIndex = scene, Quote = quote,
                Note = "ghi chú", Severity = FindingSeverity.Minor, CreatorResponse = response };

    private static FindingChangeMarkDto Mark(ModerationReviewFinding finding, PublicVersionSnapshot before, PublicVersionSnapshot current)
    {
        var comparison = PublicVersionComparer.Compare(before, current);
        return Assert.Single(FindingChangeMarker.Build([finding], before, current, comparison));
    }

    [Fact]
    public void Metadata_IsChanged_WhenOnlyTheLessonMessageChanges()
    {
        var before = Snapshot(OldVersion);
        var current = Snapshot(NewVersion);
        current.Version.LessonMessage = "Rùa đã đi thật đều.";

        var mark = Mark(Finding("metadata"), before, current);

        Assert.Equal(FindingChangeMarker.Changed, mark.Status);
        Assert.Contains("Bài học cho bé · Rùa đã đi thật đều.", mark.After);
    }

    [Fact]
    public void SceneText_QuoteStillPresent_IsUnchanged_EvenWhenOtherTextChanged()
    {
        var before = Snapshot(OldVersion, scenes: [Scene(OldVersion, 1, "Con rùa chạy thật nhanh rồi nghỉ.")]);
        var current = Snapshot(NewVersion, scenes: [Scene(NewVersion, 1, "Con rùa chạy thật nhanh rồi ngủ khò.")]);

        var mark = Mark(Finding("scene_text", scene: 1, quote: "chạy thật   nhanh"), before, current);

        Assert.Equal(FindingChangeMarker.Unchanged, mark.Status);
    }

    [Fact]
    public void SceneText_QuoteGone_IsChanged_AndCarriesBeforeAfter()
    {
        var before = Snapshot(OldVersion, scenes: [Scene(OldVersion, 1, "Cậu bé leo lên mái nhà.")]);
        var current = Snapshot(NewVersion, scenes: [Scene(NewVersion, 1, "Cậu bé ngồi trước hiên nhà.")]);

        var mark = Mark(Finding("scene_text", scene: 1, quote: "leo lên mái nhà"), before, current);

        Assert.Equal(FindingChangeMarker.Changed, mark.Status);
        Assert.Contains("mái nhà", mark.Before);
        Assert.Contains("hiên nhà", mark.After);
    }

    [Fact]
    public void SceneText_WithoutQuote_UsesWholeSceneText_AndRemovedSceneIsRemoved()
    {
        var before = Snapshot(OldVersion, scenes: [Scene(OldVersion, 1, "A"), Scene(OldVersion, 2, "B")]);
        var current = Snapshot(NewVersion, scenes: [Scene(NewVersion, 1, "A")]);

        Assert.Equal(FindingChangeMarker.Unchanged, Mark(Finding("scene_text", scene: 1), before, current).Status);
        Assert.Equal(FindingChangeMarker.Removed, Mark(Finding("scene_text", scene: 2), before, current).Status);
    }

    [Theory]
    [InlineData("scene_image", true, false, "Changed")]
    [InlineData("scene_image", false, true, "Unchanged")]
    [InlineData("scene_audio", false, true, "Changed")]
    [InlineData("scene_audio", true, false, "Unchanged")]
    public void SceneMedia_FollowsTheMatchingFlag(string part, bool image, bool audio, string expected)
    {
        var comparison = new PublicVersionComparisonDto { BaseVersionId = OldVersion };
        comparison.SceneChanges.Add(new SceneChangeDto { SceneIndex = 2, Change = "modified", ImageChanged = image, AudioChanged = audio });
        var snapshot = Snapshot(OldVersion);

        var mark = Assert.Single(FindingChangeMarker.Build([Finding(part, scene: 2)], snapshot, Snapshot(NewVersion), comparison));

        Assert.Equal(expected, mark.Status);
    }

    [Fact]
    public void SceneMedia_RemovedScene_IsRemoved_AndSceneWithoutChangeIsUnchanged()
    {
        var comparison = new PublicVersionComparisonDto { BaseVersionId = OldVersion };
        comparison.SceneChanges.Add(new SceneChangeDto { SceneIndex = 3, Change = "removed", ImageChanged = true });
        var findings = new[] { Finding("scene_image", scene: 3, id: 1), Finding("scene_image", scene: 4, id: 2) };

        var marks = FindingChangeMarker.Build(findings, Snapshot(OldVersion), Snapshot(NewVersion), comparison);

        Assert.Equal(new[] { "Removed", "Unchanged" }, marks.Select(m => m.Status));
    }

    // Bản chỉnh sửa vừa tạo chỉ có chữ; cảnh, tranh và giọng đọc được chuẩn bị ở bước sau.
    [Theory]
    [InlineData("scene_image")]
    [InlineData("scene_audio")]
    public void SceneMedia_NewVersionHasNoScenesYet_IsNotPrepared_NotRemoved(string part)
    {
        var before = Snapshot(OldVersion, scenes: [Scene(OldVersion, 1, "Một."), Scene(OldVersion, 2, "Hai.")]);

        var mark = Mark(Finding(part, scene: 2, response: FindingCreatorResponse.Fixed), before, Snapshot(NewVersion));

        Assert.Equal("NotPrepared", mark.Status);
        Assert.False(mark.FixedButUnchanged);
    }

    [Theory]
    [InlineData("Hai.", null, "Unchanged")]
    [InlineData("Đoạn đã sửa.", null, "Changed")]
    [InlineData("Con rùa đi chậm.", "rùa   đi", "Unchanged")]
    [InlineData("Con thỏ đi chậm.", "rùa đi", "Changed")]
    public void SceneText_NewVersionHasNoScenesYet_ComparesWithTheStoryText(string newText, string? quote, string expected)
    {
        var before = Snapshot(OldVersion, scenes: [Scene(OldVersion, 1, "Một."), Scene(OldVersion, 2, quote is null ? "Hai." : "Con rùa đi chậm.")]);
        var current = Snapshot(NewVersion);
        current.Version.Content = "Một.\n\n" + newText;

        Assert.Equal(expected, Mark(Finding("scene_text", scene: 2, quote: quote), before, current).Status);
    }

    [Fact]
    public void Quiz_MatchesByQuestionKey()
    {
        var quiz = new QuizItem { Id = 5, StoryVersionId = OldVersion, Type = QuizType.TrueFalse, Question = "Rùa thắng?", CorrectAnswer = "Đúng" };
        var changed = new QuizItem { Id = 6, StoryVersionId = NewVersion, Type = QuizType.TrueFalse, Question = "Rùa thắng?", CorrectAnswer = "Sai" };
        var before = Snapshot(OldVersion, quizzes: [quiz]);

        var mark = Mark(Finding("quiz", partId: 5), before, Snapshot(NewVersion, quizzes: [changed]));
        var removed = Mark(Finding("quiz", partId: 5), before, Snapshot(NewVersion));
        var same = Mark(Finding("quiz", partId: 5), before, Snapshot(NewVersion, quizzes: [new QuizItem
            { Id = 7, StoryVersionId = NewVersion, Type = QuizType.TrueFalse, Question = "Rùa thắng?", CorrectAnswer = "Đúng" }]));

        Assert.Equal((FindingChangeMarker.Changed, "Rùa thắng?"), (mark.Status, mark.Key));
        Assert.Equal(FindingChangeMarker.Removed, removed.Status);
        Assert.Equal(FindingChangeMarker.Unchanged, same.Status);
    }

    [Fact]
    public void Vocabulary_ChangedDefinition_IsChanged_AndMissingPartIsNotComparable()
    {
        var before = Snapshot(OldVersion, vocabulary: [new StoryVocabulary { Id = 3, StoryVersionId = OldVersion, Term = "kiên nhẫn", Definition = "bền bỉ" }]);
        var current = Snapshot(NewVersion, vocabulary: [new StoryVocabulary { Id = 4, StoryVersionId = NewVersion, Term = "Kiên Nhẫn", Definition = "chịu khó" }]);

        Assert.Equal(FindingChangeMarker.Changed, Mark(Finding("vocabulary", partId: 3), before, current).Status);
        Assert.Equal(FindingChangeMarker.NotComparable, Mark(Finding("vocabulary", partId: 99), before, current).Status);
    }

    [Fact]
    public void Listening_MatchesByTypeAndAnchor()
    {
        var old = new ListeningInteraction { Id = 8, StoryVersionId = OldVersion, Type = ListeningInteractionType.TrueFalse, AnchorOffset = 12, Prompt = "Cũ" };
        var next = new ListeningInteraction { Id = 9, StoryVersionId = NewVersion, Type = ListeningInteractionType.TrueFalse, AnchorOffset = 12, Prompt = "Mới" };

        var mark = Mark(Finding("listening", partId: 8), Snapshot(OldVersion, listening: [old]), Snapshot(NewVersion, listening: [next]));

        Assert.Equal(FindingChangeMarker.Changed, mark.Status);
        Assert.Equal(PublicVersionSnapshot.ListeningKey(old), mark.Key);
    }

    [Fact]
    public void Metadata_ChangesOnlyWhenTitleOrLessonChange_AndCoverIsNotComparable()
    {
        var before = Snapshot(OldVersion);

        Assert.Equal(FindingChangeMarker.Changed, Mark(Finding("metadata"), before, Snapshot(NewVersion, title: "Tên mới")).Status);
        Assert.Equal(FindingChangeMarker.Changed, Mark(Finding("metadata"), before, Snapshot(NewVersion, lesson: "Khác")).Status);
        Assert.Equal(FindingChangeMarker.Unchanged, Mark(Finding("metadata"), before, Snapshot(NewVersion)).Status);
        Assert.Equal(FindingChangeMarker.NotComparable, Mark(Finding("cover"), before, Snapshot(NewVersion, title: "Tên mới")).Status);
    }

    [Theory]
    [InlineData(FindingCreatorResponse.Fixed, true)]
    [InlineData(FindingCreatorResponse.Explained, false)]
    [InlineData(null, false)]
    public void FixedButUnchanged_OnlyWhenFixedAndUnchanged(FindingCreatorResponse? response, bool expected)
    {
        var mark = Mark(Finding("metadata", response: response), Snapshot(OldVersion), Snapshot(NewVersion));

        Assert.Equal(expected, mark.FixedButUnchanged);
    }

    [Fact]
    public void FixedAndChanged_IsNotFlagged_AndFindingsOfOtherVersionsAreIgnored()
    {
        var findings = new[]
        {
            Finding("metadata", response: FindingCreatorResponse.Fixed, id: 1),
            Finding("metadata", id: 2, version: 77)
        };
        var before = Snapshot(OldVersion);
        var current = Snapshot(NewVersion, title: "Tên mới");

        var marks = FindingChangeMarker.Build(findings, before, current, PublicVersionComparer.Compare(before, current));

        var only = Assert.Single(marks);
        Assert.False(only.FixedButUnchanged);
        Assert.Equal(1, only.FindingId);
    }

    [Fact]
    public void Excerpts_IncludeEllipsisInLimit_AndKeepSurrogatePairsIntact()
    {
        var text = new string('a', 298) + "🌿 lá";
        var mark = Mark(Finding("scene_text", scene: 1),
            Snapshot(OldVersion, scenes: [Scene(OldVersion, 1, text)]),
            Snapshot(NewVersion, scenes: [Scene(NewVersion, 1, new string('b', 320))]));
        Assert.Equal(new string('a', 298) + "…", mark.Before);
        Assert.Equal(300, mark.After!.Length);
    }
}
