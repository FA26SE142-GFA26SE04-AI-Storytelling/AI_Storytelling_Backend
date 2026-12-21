# So sánh phiên bản có tô sáng mục lỗi (Phần D) — Kế hoạch triển khai

> **Thực thi:** người dùng yêu cầu làm trực tiếp trong phiên, **không dùng subagent**. Làm tuần tự từng Task theo các bước đánh dấu `- [ ]`.

**Goal:** Màn so sánh phiên bản cho thấy từng mục lỗi đã được xử lý hay chưa tại đúng vị trí, cho kiểm duyệt viên (duyệt lại) và người sáng tác (trước khi gửi duyệt lại), kèm cảnh báo mềm khi trả lời "Đã sửa" mà chỗ đó chưa đổi.

**Architecture:** Một lớp thuần `FindingChangeMarker` ghép mục lỗi với kết quả `PublicVersionComparer` sẵn có và đưa vào `PublicVersionComparisonDto.FindingMarks`. Hai service so sánh (`PublicStoryReviewService.CompareAsync`, `StoryHistoryService.CompareAsync`) gọi lớp này; không thêm endpoint, không đổi schema. Frontend thêm khối mục lỗi vào `VersionComparison`, chip trạng thái ở `FindingVerdictsSection`, và nút xem thay đổi cho người sáng tác.

**Tech Stack:** .NET 10 (xUnit + Moq, `PublicStoryReviewHarness`), Next.js + vitest.

**Spec:** `docs/superpowers/specs/2026-12-21-moderation-finding-compare-design.md`.

## Global Constraints (từ spec)

- Không đổi schema, không thêm endpoint, không đổi quyền. Thay đổi API chỉ là **thêm**: `PublicVersionComparisonDto.FindingMarks` và `ModerationFindingDto.StoryVersionId`.
- `FindingChangeMarkDto`: `FindingId, PartType, PartId?, SceneIndex?, Quote?, Key?, Severity (chuỗi enum), Note, CreatorResponse? ("Fixed"|"Explained"), Status ("Changed"|"Unchanged"|"Removed"|"NotComparable"), FixedButUnchanged, Before?, After?` (đoạn `Before/After` ≤ 300 ký tự). `Key` = khóa học liệu (câu hỏi, từ, `ListeningKey`) dùng để tô sáng; null với loại khác.
- Quy tắc ghép: `scene_text` (cảnh theo `SceneIndex`; cảnh mất → `Removed`; có `Quote`: `Changed` khi câu trích chuẩn hóa khoảng trắng **không còn** trong chữ cảnh mới, không có `Quote`: theo chữ cảnh có đổi), `scene_image`/`scene_audio` (theo `ImageChanged`/`AudioChanged`, cảnh `removed` → `Removed`), `quiz`/`vocabulary`/`listening` (tìm ở bản gốc theo `PartId` → khóa; tra `artifactChanges` cùng khóa không phân biệt hoa thường: `modified`→`Changed`, `removed`→`Removed`, không có→`Unchanged`; không tìm thấy ở bản gốc→`NotComparable`), `metadata` (`Changed` nếu `title` hoặc `lesson` ∈ `changedFields`), `cover` → `NotComparable`.
- `FixedButUnchanged = CreatorResponse == Fixed && Status == Unchanged`. Cảnh báo **chỉ nhắc**, không chặn gửi duyệt hay quyết định.
- Chỉ gắn dấu cho mục lỗi có `StoryVersionId == comparison.BaseVersionId`. Moderator: chỉ khi `against = previous`, lấy mục lỗi của `PreviousItemId`. Creator: lấy `ListLatestRoundAsync`, lọc theo `from`; phạm vi Parent → rỗng.
- Frontend tuân `src/AGENTS.md` (token, `.btn`, `Dialog`, tiếng Việt có dấu, component ≤ ~250 dòng, không mock trong `app/`, import `@/app/...`).
- Không commit/push. Không đụng `models.json`.
- **Build/test Backend** kèm `--artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts` (Visual Studio khóa `bin`). Nhóm test tìm `StoryPlatform.sln` (`SeedDataAlignmentTests`, `AuthoringGuideManagementDocsTests`, `JwtAuthenticationConfigurationTests`, `EndpointAuthorizationMatrixTests.Matrix_matches_snapshot`, `ModerationRubricTests.SeedDraftDefinitionHashMatchesRuntimeCanonicalization`) chỉ hỏng vì đường dẫn đó (24 lỗi môi trường đã biết); chạy lại với thư mục `tmp-verify-artifacts` trong repo rồi xóa.
- **Frontend** chạy trong `E:\Capstone\AI_Storytelling_Frontend\src`: `npx tsc --noEmit`, `npx eslint app`, `npx vitest run`.

---

## File Structure

| Hành động | Đường dẫn | Task |
|---|---|---|
| Create | `src/Core/StoryPlatform.Application/Features/Moderation/FindingChangeMarker.cs` | 1 |
| Modify | `src/Core/StoryPlatform.Application/Features/Moderation/DTOs/PublicStoryReviewDtos.cs` | 1 |
| Create | `tests/StoryPlatform.UnitTests/Features/Moderation/FindingChangeMarkerTests.cs` | 1 |
| Modify | `…/Moderation/Services/PublicStoryReviewService.Resubmission.cs`, `…/StoryReview/Services/StoryHistoryService.cs`, `…/Moderation/DTOs/ModerationFindingDtos.cs`, `…/Moderation/ModerationFindingService.cs` (mapper) | 2 |
| Modify | `tests/StoryPlatform.UnitTests/Features/Moderation/PublicStoryReviewServiceTests.cs`, `StoryHistoryTests.cs` | 2 |
| Modify (FE) | `src/app/types/backendContracts.ts` | 3 |
| Create (FE) | `src/app/features/staff/FindingMarkChip.tsx`, `FindingMarksSection.tsx`, `src/tests/unit/staff/findingMarks.test.tsx` | 3 |
| Modify (FE) | `src/app/features/staff/VersionComparison.tsx` | 3 |
| Modify (FE) | `src/app/features/staff/FindingVerdictsSection.tsx`, `PublicStoryReviewPanel.tsx` | 4 |
| Create (FE) | `src/app/features/staff/FindingChangesDialog.tsx`, `src/tests/unit/staff/findingChangesDialog.test.tsx` | 5 |
| Modify (FE) | `src/app/services/creatorPublicationService.ts`, `src/app/features/staff/CreatorFindingsPanel.tsx`, `src/docs/core-api-coverage.json` | 5 |
| Modify | `docs/api/moderation-findings-api-test-guide.html` (chỉ phần dữ liệu; file bị gitignore) | 6 |

**File mới (CLAUDE.md §3):** (1) `FindingChangeMarker.cs` — lớp thuần ghép mục lỗi với kết quả so sánh, cùng chỗ với `PublicVersionComparer`; (2) `FindingChangeMarkerTests.cs` — test của lớp đó; (3) FE `FindingMarkChip.tsx` — chip trạng thái + cảnh báo dùng ở hai nơi, tách riêng để `FindingVerdictsSection` và `FindingMarksSection` không import vòng; (4) FE `FindingMarksSection.tsx` — khối "Mục lỗi và thay đổi tương ứng" + hàm tô sáng, tách khỏi `VersionComparison` (39 dòng) để file gọn; (5) FE `FindingChangesDialog.tsx` — nút + hộp thoại của người sáng tác, tách khỏi `CreatorFindingsPanel.tsx` (265 dòng, đã quá ~250); (6)(7) hai file test FE tương ứng.

---

### Task 1: Lớp ghép mục lỗi với thay đổi (`FindingChangeMarker`)

**Việc này làm gì (nói dễ hiểu):** Tạo "bộ đối chiếu" trả lời câu hỏi: với mỗi mục lỗi kiểm duyệt viên từng nêu, chỗ đó trong bản mới đã đổi hay chưa. Bộ đối chiếu dùng kết quả so sánh phiên bản đã có (đổi chữ, đổi tranh, đổi học liệu…) nên không cần đọc thêm dữ liệu. Nó cũng đánh dấu trường hợp người sáng tác bảo "Đã sửa" mà chỗ đó vẫn nguyên.

**Cần thêm / còn thiếu:**
- Đã có: `PublicVersionComparer.Compare` và `PublicVersionComparisonDto` (`sceneChanges`, `artifactChanges`, `changedFields`, `fieldChanges`); `PublicVersionSnapshot` (cảnh, câu đố, từ vựng, tương tác nghe, `ListeningKey`); hằng số loại phần trong `PublicReviewRequirements`.
- Cần thêm: `FindingChangeMarkDto`, trường `FindingMarks` trong DTO so sánh, `FindingChangeMarker.Build` và test cho từng loại phần.
- Còn thiếu / ngoài phạm vi: nối vào hai service so sánh (Task 2); giao diện (Task 3–5).

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/Moderation/FindingChangeMarker.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/DTOs/PublicStoryReviewDtos.cs` (cạnh `PublicVersionComparisonDto`, ~L350)
- Test: `tests/StoryPlatform.UnitTests/Features/Moderation/FindingChangeMarkerTests.cs`

**Interfaces:**
- Produces:
  - `public class FindingChangeMarkDto { int FindingId; string PartType; int? PartId; int? SceneIndex; string? Quote; string? Key; FindingSeverity Severity; string Note; FindingCreatorResponse? CreatorResponse; string Status; bool FixedButUnchanged; string? Before; string? After; }` (`Severity`, `CreatorResponse` có `[JsonConverter(typeof(JsonStringEnumConverter))]` như `ModerationFindingDto`).
  - `PublicVersionComparisonDto.FindingMarks` : `List<FindingChangeMarkDto>` (mặc định rỗng).
  - `public static List<FindingChangeMarkDto> FindingChangeMarker.Build(IEnumerable<ModerationReviewFinding> findings, PublicVersionSnapshot before, PublicVersionSnapshot current, PublicVersionComparisonDto comparison)` và hằng `FindingChangeMarker.Changed/Unchanged/Removed/NotComparable` (chuỗi).

- [ ] **Step 1: Viết test thất bại** — tạo `FindingChangeMarkerTests.cs`:

```csharp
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
}
```

(Nếu tên enum `ListeningInteractionType`/`QuizType` hoặc thuộc tính `AnchorOffset`/`Type` khác code thật, sửa theo `PublicVersionSnapshot.ListeningKey` và `PublicVersionComparerTests`; ghi vào báo cáo.)

- [ ] **Step 2: Chạy test, thấy lỗi biên dịch**

Run: `dotnet test tests/StoryPlatform.UnitTests --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts --filter "FullyQualifiedName~FindingChangeMarkerTests"`
Expected: lỗi biên dịch (`FindingChangeMarker`, `FindingMarks` chưa có).

- [ ] **Step 3: Cài đặt**

`PublicStoryReviewDtos.cs` — trong `PublicVersionComparisonDto` thêm `public List<FindingChangeMarkDto> FindingMarks { get; set; } = new();` và thêm lớp (đặt ngay dưới `PublicVersionComparisonDto`, kèm `using System.Text.Json.Serialization;`, `using StoryPlatform.Domain.Enums;` nếu thiếu):

```csharp
/// <summary>Một mục lỗi và trạng thái thay đổi tại đúng vị trí đó giữa hai phiên bản.</summary>
public class FindingChangeMarkDto
{
    public int FindingId { get; set; }
    public string PartType { get; set; } = string.Empty;
    public int? PartId { get; set; }
    public int? SceneIndex { get; set; }
    public string? Quote { get; set; }
    /// <summary>Khóa học liệu (câu hỏi, từ, khóa tương tác nghe) để giao diện tô sáng đúng mục.</summary>
    public string? Key { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FindingSeverity Severity { get; set; } = FindingSeverity.Minor;
    public string Note { get; set; } = string.Empty;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FindingCreatorResponse? CreatorResponse { get; set; }
    /// <summary>Changed | Unchanged | Removed | NotComparable.</summary>
    public string Status { get; set; } = string.Empty;
    public bool FixedButUnchanged { get; set; }
    public string? Before { get; set; }
    public string? After { get; set; }
}
```

`FindingChangeMarker.cs`:

```csharp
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
        findings.Where(f => f.StoryVersionId == before.Version.Id).OrderBy(f => f.Id).Select(f =>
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
        var fields = comparison.FieldChanges.Where(x => x.Type is "title" or "lesson").ToList();
        if (fields.Count == 0) return new Outcome(Unchanged);
        string Join(Func<TextDiffEntryDto, string?> pick) =>
            string.Join("\n", fields.Select(x => $"{(x.Type == "title" ? "Tiêu đề" : "Bài học")} · {pick(x)}"));
        return new Outcome(Changed, Excerpt(Join(x => x.Before)), Excerpt(Join(x => x.After)));
    }

    private static string Normalize(string? text) => Spaces.Replace(text ?? string.Empty, " ").Trim();

    private static string? Excerpt(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var value = text.Trim();
        return value.Length <= ExcerptLength ? value : value[..ExcerptLength] + "…";
    }
}
```

- [ ] **Step 4: Chạy test, thấy đạt**

Run: cùng lệnh Step 2, rồi `--filter "FullyQualifiedName~PublicVersionComparerTests|FullyQualifiedName~FindingChangeMarkerTests"`.
Expected: PASS.

---

### Task 2: Nối vào hai service so sánh và thêm `StoryVersionId` cho mục lỗi

**Việc này làm gì (nói dễ hiểu):** Khi kiểm duyệt viên mở so sánh với bản trước, hoặc người sáng tác so sánh bản bị yêu cầu sửa với bản nháp, kết quả trả về giờ có thêm danh sách "mục lỗi và trạng thái thay đổi". Mỗi mục lỗi gửi cho giao diện cũng cho biết nó thuộc phiên bản nào, để người sáng tác biết cần so sánh từ phiên bản nào.

**Cần thêm / còn thiếu:**
- Đã có: `PublicStoryReviewService.CompareAsync` (`ResolveComparisonBaseAsync`, nhật ký `PublicStoryReviewCompared`); `StoryHistoryService.CompareAsync` (kiểm tra quyền đúng tác giả); `ModerationFindingService.ListForItemAsync` / `ListLatestRoundAsync`; `PublicStoryReviewHarness`.
- Cần thêm: gọi `FindingChangeMarker.Build` ở hai nơi theo nguồn mục lỗi đã chốt; trường `StoryVersionId` trong `ModerationFindingDto` và bộ ánh xạ; test.
- Còn thiếu / ngoài phạm vi: duyệt báo cáo nội dung (không có endpoint so sánh); phạm vi Parent.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/Services/PublicStoryReviewService.Resubmission.cs` (`CompareAsync` ~L62)
- Modify: `src/Core/StoryPlatform.Application/Features/StoryReview/Services/StoryHistoryService.cs` (`CompareAsync` ~L63)
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/DTOs/ModerationFindingDtos.cs`, `src/Core/StoryPlatform.Application/Features/Moderation/ModerationFindingService.cs` (mapper ~L280)
- Test: `tests/StoryPlatform.UnitTests/Features/Moderation/PublicStoryReviewServiceTests.cs`, `StoryHistoryTests.cs`

**Interfaces:**
- Consumes: `FindingChangeMarker.Build`, `FindingMarks` (Task 1).
- Produces: `ModerationFindingDto.StoryVersionId` (`int`); `PublicVersionComparisonDto.FindingMarks` được điền.

- [ ] **Step 1: Viết test thất bại**

`PublicStoryReviewServiceTests.cs`, cạnh `CompareAsync_Previous_ReturnsDiffAndWritesAudit` (dùng cách dựng `previousVersion`/`previous` giống test đó; thêm `previousVersion.Title = "Tên cũ";` để tiêu đề đổi so với bản hiện tại):

```csharp
    [Fact]
    public async Task CompareAsync_Previous_AddsMarksForThePreviousRoundFindings()
    {
        var previousVersion = _h.CloneVersion(PublicStoryReviewHarness.VersionId, 49);
        previousVersion.Title = "Tên cũ";
        _h.Items.Add(new ModerationItem
        {
            Id = 90, ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.ChangesRequested,
            StoryId = PublicStoryReviewHarness.StoryId, StoryVersionId = previousVersion.Id,
            CreatedByUserId = PublicStoryReviewHarness.CreatorId, DecidedByUserId = PublicStoryReviewHarness.ModeratorId,
            DecidedAt = DateTime.UtcNow.AddHours(-2)
        });
        _h.Items[0].IsResubmission = true;
        _h.Items[0].PreviousItemId = 90;
        _h.Findings.Add(new ModerationReviewFinding
        {
            Id = 501, ModerationItemId = 90, StoryId = PublicStoryReviewHarness.StoryId, StoryVersionId = previousVersion.Id,
            PartType = "metadata", Note = "Đổi tên", CreatorResponse = FindingCreatorResponse.Fixed
        });
        _h.Findings.Add(new ModerationReviewFinding
        {
            Id = 502, ModerationItemId = 90, StoryId = PublicStoryReviewHarness.StoryId, StoryVersionId = 12345,
            PartType = "metadata", Note = "Bản khác"
        });

        var previous = await _h.Sut.CompareAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId, "previous");
        var publicOnly = await _h.Sut.CompareAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId, "public");

        var mark = Assert.Single(previous.FindingMarks);
        Assert.Equal((501, "Changed"), (mark.FindingId, mark.Status));
        Assert.Empty(publicOnly.FindingMarks);
    }
```

(Nếu `against = public` ném lỗi trong harness vì chưa có bản công khai, bỏ vế `publicOnly` và thay bằng test riêng "không phải bản gửi lại → `FindingMarks` rỗng" dựa trên test `CompareAsync_Previous_ContentReportItem_UsesTargetVersion`; ghi vào báo cáo.)

`StoryHistoryTests.cs` (theo `OwnerCanCompareNonAdjacentSavedVersions`; helper dùng chung trong lớp test):

```csharp
    private StoryHistoryService SeedRequestedRound(out StoryVersion draft)
    {
        var service = new StoryHistoryService(_h.UnitOfWork.Object);
        _h.Stories.Single().Source = StorySource.Manual;
        draft = _h.CloneVersion(VersionId, 51);
        draft.Title = "Tên mới";
        _h.Items.Add(new ModerationItem
        {
            Id = 70, ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.ChangesRequested,
            StoryId = StoryId, StoryVersionId = VersionId, DecidedAt = DateTime.UtcNow.AddHours(-1)
        });
        _h.Findings.Add(new ModerationReviewFinding
        {
            Id = 601, ModerationItemId = 70, StoryId = StoryId, StoryVersionId = VersionId, PartType = "metadata",
            Note = "Đổi tên", CreatorResponse = FindingCreatorResponse.Fixed
        });
        return service;
    }

    [Fact]
    public async Task CompareAsync_Creator_AddsMarksWhenFromIsTheRequestedVersion()
    {
        var service = SeedRequestedRound(out var draft);

        var result = await service.CompareAsync(CreatorId, StoryId, StoryScope.Creator, VersionId, draft.Id, default);

        var mark = Assert.Single(result.FindingMarks);
        Assert.Equal((601, "Changed", false), (mark.FindingId, mark.Status, mark.FixedButUnchanged));
    }

    [Fact]
    public async Task CompareAsync_Creator_HasNoMarksWhenFromIsAnotherVersion()
    {
        var service = SeedRequestedRound(out var draft);
        var later = _h.CloneVersion(draft.Id, 52);

        var result = await service.CompareAsync(CreatorId, StoryId, StoryScope.Creator, draft.Id, later.Id, default);

        Assert.Empty(result.FindingMarks);
    }
```

Hai ca còn lại ghi vào báo cáo thay vì viết test mới: người lạ vẫn `NotFoundException` (đã có test `RejectsWrongOwnerScopeForeignAndDeletedVersions`) và phạm vi Parent không có dấu (Parent không có mục lỗi; nếu harness dựng được truyện Parent như các test Parent sẵn có trong file thì thêm một test `Assert.Empty(result.FindingMarks)`).

- [ ] **Step 2: Chạy test, thấy thất bại**

Run: `dotnet test tests/StoryPlatform.UnitTests --artifacts-path <như trên> --filter "FullyQualifiedName~AddsMarks"`
Expected: FAIL (`FindingMarks` rỗng).

- [ ] **Step 3: Cài đặt**

`PublicStoryReviewService.Resubmission.cs` — trong `CompareAsync`, sau `var result = PublicVersionComparer.Compare(before, current); result.Against = against!;`:

```csharp
        if (against == PublicReviewRequirements.ComparePrevious && context.Item.PreviousItemId is int previousItemId)
        {
            var previousFindings = await new ModerationFindingService(_unitOfWork).ListForItemAsync(previousItemId, cancellationToken);
            result.FindingMarks = FindingChangeMarker.Build(previousFindings, before, current, result);
        }
```

`StoryHistoryService.cs` — đổi phần cuối `CompareAsync` để giữ snapshot:

```csharp
        var olderSnapshot = await Read(older);
        var newerSnapshot = await Read(newer);
        var result = PublicVersionComparer.Compare(olderSnapshot, newerSnapshot);
        result.Against = "saved";
        if (scope == StoryScope.Creator)
        {
            var latestRound = await new ModerationFindingService(db).ListLatestRoundAsync(storyId, ct);
            result.FindingMarks = FindingChangeMarker.Build(latestRound, olderSnapshot, newerSnapshot, result);
        }
        return result;
```

(thêm `using StoryPlatform.Application.Features.Moderation;` nếu thiếu).

`ModerationFindingDtos.cs` — thêm `public int StoryVersionId { get; init; }` sau `Id`; `ModerationFindingService.cs` mapper — thêm `StoryVersionId = finding.StoryVersionId,` sau `Id = finding.Id,`.

- [ ] **Step 4: Chạy test, thấy đạt**

Run: `dotnet test tests/StoryPlatform.UnitTests --artifacts-path <như trên> --filter "FullyQualifiedName~PublicStoryReviewServiceTests|FullyQualifiedName~StoryHistoryTests|FullyQualifiedName~FindingChangeMarkerTests|FullyQualifiedName~ModerationFinding"`, rồi `dotnet build StoryPlatform.sln --artifacts-path <như trên>`.
Expected: PASS, 0 lỗi build. Nếu test snapshot DTO/contract nào so khớp JSON của `ModerationFindingDto` thì cập nhật tối thiểu và ghi vào báo cáo.

---

### Task 3: Frontend — kiểu dữ liệu, chip, khối mục lỗi, tô sáng trong `VersionComparison`

**Việc này làm gì (nói dễ hiểu):** Trong màn so sánh phiên bản, thêm một khối ở đầu liệt kê từng mục lỗi với nhãn "Đã thay đổi / Chưa đổi gì / Đã bỏ / Không so sánh tự động được", ghi chú, phản hồi của người sáng tác và cảnh báo khi họ chọn "Đã sửa" mà chỗ đó chưa đổi. Các dòng liên quan trong phần đổi theo cảnh, đổi văn bản và đổi học liệu được gắn nhãn "Mục lỗi #n" để nhìn thấy ngay chỗ nào ứng với mục lỗi nào.

**Cần thêm / còn thiếu:**
- Đã có: `VersionComparison.tsx` (39 dòng, hiển thị số liệu, đổi văn bản, đổi theo cảnh, đổi học liệu); `SeverityBadge`; `findingLocationLabel`, `FindingPreview`.
- Cần thêm: kiểu `FindingChangeMarkDto`; `FindingMarkChip`; `FindingMarksSection` và các hàm tìm dấu theo cảnh/câu trích/học liệu; `VersionComparison` nhận thêm `viewer` và hiển thị khối + nhãn tô sáng; test.
- Còn thiếu / ngoài phạm vi: dùng chip trong ô Đạt/Chưa đạt (Task 4); nút của người sáng tác (Task 5).

**Files (repo `E:\Capstone\AI_Storytelling_Frontend`, gốc `src`):**
- Modify: `src/app/types/backendContracts.ts`
- Create: `src/app/features/staff/FindingMarkChip.tsx`, `src/app/features/staff/FindingMarksSection.tsx`
- Modify: `src/app/features/staff/VersionComparison.tsx`
- Test: `src/tests/unit/staff/findingMarks.test.tsx`

**Interfaces:**
- Produces:
  - `B.FindingChangeStatus = 'Changed' | 'Unchanged' | 'Removed' | 'NotComparable'`; `B.FindingChangeMarkDto` (các trường như spec, `severity: 'Minor' | 'Safety'`, `creatorResponse: FindingCreatorResponse | null`); `PublicVersionComparisonDto.findingMarks: FindingChangeMarkDto[]`; `ModerationFindingDto.storyVersionId: number`.
  - `MarkViewer = 'creator' | 'moderator'`; `FindingMarkChip({ mark, viewer })` (mặc định export); `MARK_STATUS_LABEL`, `markWarning(viewer)`.
  - `FindingMarksSection({ marks, viewer })` (mặc định export); `marksForScene(marks, sceneIndex)`, `marksForQuote(marks, text)`, `marksForArtifact(marks, kind, key)`, `markTag(marks, mark)` → `"Mục lỗi #n"`.

- [ ] **Step 1: Viết test thất bại** (`findingMarks.test.tsx`, theo kiểu `moderationFindings.test.tsx`, dùng `renderToStaticMarkup`):
  1. `MARK_STATUS_LABEL` đúng 4 nhãn tiếng Việt; `markWarning('creator')` bắt đầu bằng `Bạn chọn` và `markWarning('moderator')` bằng `Người sáng tác chọn`.
  2. `FindingMarkChip` với `status: 'Unchanged'`, `fixedButUnchanged: true` hiện chip "Chưa đổi gì" và cảnh báo đúng chữ theo `viewer`; với `fixedButUnchanged: false` không có cảnh báo; `mark` undefined → render rỗng.
  3. `marksForScene` chỉ trả mục có `sceneIndex` trùng và `partType` bắt đầu `scene_`; `marksForQuote` khớp khi `quote` nằm trong văn bản (đã chuẩn hóa khoảng trắng) và bỏ qua mục không có quote; `marksForArtifact` khớp `partType` + `key` không phân biệt hoa thường; `markTag` trả `Mục lỗi #2` cho mục thứ hai trong danh sách.
  4. `VersionComparison` với `findingMarks` có 1 mục: markup chứa khối "Mục lỗi và thay đổi tương ứng", chứa ghi chú, và nhãn "Mục lỗi #1" ở dòng cảnh tương ứng; với `findingMarks: []` markup **không** chứa "Mục lỗi và thay đổi tương ứng".

- [ ] **Step 2: Chạy test, thấy lỗi** — `npx vitest run tests/unit/staff/findingMarks.test.tsx` → FAIL (module chưa có).

- [ ] **Step 3: Cài đặt** — đọc `src/AGENTS.md`, `findingSeverity.tsx`, `VersionComparison.tsx` trước; tái dùng lớp CSS đang có (`pill`, `chip`, `notice warn`, `st-diff-tag`…); nếu cần lớp mới thì thêm vào đúng tệp CSS đang chứa `.st-diff-tag` (chỉ dùng token, không màu cứng).

`backendContracts.ts` — thêm:

```ts
export type FindingChangeStatus = 'Changed' | 'Unchanged' | 'Removed' | 'NotComparable';

/** Một mục lỗi và trạng thái thay đổi tại đúng vị trí đó giữa hai phiên bản (không có nghĩa là sửa đúng). */
export interface FindingChangeMarkDto {
  'findingId': number;
  'partType': ModerationFindingPartType | string;
  'partId': number | null;
  'sceneIndex': number | null;
  'quote': string | null;
  'key': string | null;
  'severity': 'Minor' | 'Safety';
  'note': string;
  'creatorResponse': FindingCreatorResponse | null;
  'status': FindingChangeStatus;
  'fixedButUnchanged': boolean;
  'before': string | null;
  'after': string | null;
}
```

thêm `'findingMarks': (FindingChangeMarkDto)[];` vào `PublicVersionComparisonDto` và `'storyVersionId': number;` vào `ModerationFindingDto` (sửa các fixture test bị `tsc` báo thiếu trường).

`FindingMarkChip.tsx`:

```tsx
import type * as B from '@/app/types/backendContracts';

export type MarkViewer = 'creator' | 'moderator';

export const MARK_STATUS_LABEL: Record<B.FindingChangeStatus, string> = {
  Changed: 'Đã thay đổi',
  Unchanged: 'Chưa đổi gì',
  Removed: 'Đã bỏ',
  NotComparable: 'Không so sánh tự động được',
};

export const markWarning = (viewer: MarkViewer): string =>
  viewer === 'creator'
    ? 'Bạn chọn "Đã sửa" nhưng chỗ này chưa thay đổi.'
    : 'Người sáng tác chọn "Đã sửa" nhưng chỗ này chưa thay đổi.';

/** Chip trạng thái thay đổi của một mục lỗi, kèm cảnh báo mềm khi "Đã sửa" mà chưa đổi gì. */
export default function FindingMarkChip({ mark, viewer }: { mark?: B.FindingChangeMarkDto; viewer: MarkViewer }) {
  if (!mark) return null;
  return (
    <>
      <span className={`pill ${mark.status === 'Unchanged' ? 'flag' : ''}`.trim()} data-status={mark.status}>
        {MARK_STATUS_LABEL[mark.status]}
      </span>
      {mark.fixedButUnchanged && <p className="notice warn" role="status" data-inline-notice>{markWarning(viewer)}</p>}
    </>
  );
}
```

`FindingMarksSection.tsx`:

```tsx
import type * as B from '@/app/types/backendContracts';
import { SeverityBadge } from './findingSeverity';
import { findingLocationLabel, FindingResponseSummary } from './FindingVerdictsSection';
import FindingMarkChip, { type MarkViewer } from './FindingMarkChip';

type Marks = readonly B.FindingChangeMarkDto[];
const squash = (text: string) => text.replace(/\s+/g, ' ').trim();

export const markTag = (marks: Marks, mark: B.FindingChangeMarkDto): string => `Mục lỗi #${marks.indexOf(mark) + 1}`;

export const marksForScene = (marks: Marks, sceneIndex: number) =>
  marks.filter(m => m.partType.startsWith('scene_') && m.sceneIndex === sceneIndex);

export const marksForQuote = (marks: Marks, text: string | null | undefined) =>
  text ? marks.filter(m => m.quote && squash(text).includes(squash(m.quote))) : [];

export const marksForArtifact = (marks: Marks, kind: string, key: string) =>
  marks.filter(m => m.partType === kind && m.key && m.key.trim().toLowerCase() === key.trim().toLowerCase());

/** Nhãn nhỏ "Mục lỗi #n" gắn cạnh chỗ thay đổi tương ứng. */
export const MarkTags = ({ marks, found }: { marks: Marks; found: B.FindingChangeMarkDto[] }) =>
  <>{found.map(m => <span key={m.findingId} className="chip">{markTag(marks, m)}</span>)}</>;

export default function FindingMarksSection({ marks, viewer }: { marks: Marks; viewer: MarkViewer }) {
  if (marks.length === 0) return null;
  return (
    <div className="st-compare-sec">
      <b>Mục lỗi và thay đổi tương ứng</b>
      {marks.map(mark => (
        <div className="st-finding" key={mark.findingId}>
          <span className="pill flag">{markTag(marks, mark)} · {findingLocationLabel(mark)}</span>
          <SeverityBadge severity={mark.severity} />
          <FindingMarkChip mark={mark} viewer={viewer} />
          <p className="mod-pre"><b>Ghi chú:</b> {mark.note}</p>
          {mark.before && <p className="st-diff-before">− {mark.before}</p>}
          {mark.after && <p className="st-diff-after">+ {mark.after}</p>}
          {mark.creatorResponse && <p className="sub">Phản hồi: {mark.creatorResponse === 'Fixed' ? 'Đã sửa' : 'Giải trình'}</p>}
        </div>
      ))}
    </div>
  );
}
```

(`SeverityBadge` có thể yêu cầu `reasons` hoặc kiểu khác; đọc `findingSeverity.tsx` và điều chỉnh. `FindingResponseSummary` import ở trên có thể bỏ nếu không dùng.)

`VersionComparison.tsx` — thêm prop `viewer?: MarkViewer` (mặc định `'moderator'`), `const marks = data.findingMarks ?? [];`, render `<FindingMarksSection marks={marks} viewer={viewer} />` ngay sau đoạn `isIdentical`/trước số liệu (chỉ khi `!data.isIdentical || marks.length > 0`; hai bản giống hệt vẫn hiện khối nếu có dấu), và gắn `<MarkTags>` cho: mỗi dòng `Cảnh N` (`marksForScene(marks, s.sceneIndex)`), mỗi mục `textDiff` (`marksForQuote(marks, d.before)`), mỗi mục `artifactChanges` (`marksForArtifact(marks, a.kind, a.key)`).

- [ ] **Step 4: Chạy kiểm tra** — `npx vitest run tests/unit/staff/findingMarks.test.tsx tests/unit/staff/moderationFindings.test.tsx`, rồi `npx tsc --noEmit` và `npx eslint app`. Expected: PASS / sạch.

---

### Task 4: Frontend — chip và cảnh báo cạnh ô Đạt / Chưa đạt (màn duyệt lại)

**Việc này làm gì (nói dễ hiểu):** Khi kiểm duyệt viên duyệt lại một bản gửi lại, hệ thống tự so sánh với bản trước ngay khi mở màn, rồi hiện trạng thái thay đổi và cảnh báo ngay cạnh từng mục lỗi vòng trước để họ chọn Đạt hoặc Chưa đạt có căn cứ. Cảnh báo chỉ nhắc, không khóa nút quyết định.

**Cần thêm / còn thiếu:**
- Đã có: `PublicStoryReviewPanel` (state `compare`, nút so sánh, `previousFindings`, `FindingVerdictsSection`); `moderationService.compare`.
- Cần thêm: tự gọi `compare(id, 'previous')` một lần khi có `previousFindings`; prop `marks` cho `FindingVerdictsSection` hiển thị `FindingMarkChip`; khi tải lỗi thì bỏ qua êm.
- Còn thiếu / ngoài phạm vi: duyệt báo cáo nội dung (không thuộc phạm vi).

**Files:**
- Modify: `src/app/features/staff/FindingVerdictsSection.tsx`, `src/app/features/staff/PublicStoryReviewPanel.tsx`
- Test: `src/tests/unit/staff/findingMarks.test.tsx` (thêm), `src/tests/unit/staff/moderationFindings.test.tsx` (nếu có test `FindingVerdictsSection` cần cập nhật)

**Interfaces:**
- Consumes: `FindingMarkChip`, `B.FindingChangeMarkDto` (Task 3).
- Produces: `FindingVerdictsSection` nhận prop tùy chọn `marks?: B.FindingChangeMarkDto[]`.

- [ ] **Step 1: Viết test thất bại** — trong `findingMarks.test.tsx` thêm: (1) `FindingVerdictsSection` với `marks=[{ findingId: <id mục lỗi>, status: 'Unchanged', fixedButUnchanged: true, … }]` có chip "Chưa đổi gì" và chữ "Người sáng tác chọn" trong markup; (2) không truyền `marks` → markup không có chip và không lỗi; (3) mục lỗi không có dấu tương ứng → không chip.

- [ ] **Step 2: Chạy test, thấy lỗi** — `npx vitest run tests/unit/staff/findingMarks.test.tsx` → FAIL ở các ca mới.

- [ ] **Step 3: Cài đặt**

`FindingVerdictsSection.tsx`: thêm `marks?: B.FindingChangeMarkDto[]` vào props; trong vòng lặp từng mục lỗi, ngay dưới `<FindingResponseSummary finding={finding} />` thêm `<FindingMarkChip mark={marks?.find(m => m.findingId === finding.id)} viewer="moderator" />` (import từ `./FindingMarkChip`; không import `FindingMarksSection` để tránh vòng).

`PublicStoryReviewPanel.tsx`: thêm `const [previousMarks, setPreviousMarks] = useState<B.FindingChangeMarkDto[]>([]);` và effect (đặt cạnh các `useEffect` hiện có, chỉ chạy khi `hasPrevious` và `d.isResubmission`):

```tsx
  useEffect(() => {
    if (!hasPrevious || !d.isResubmission) return;
    let cancelled = false;
    void moderationService.compare(id, 'previous').then(r => {
      if (!cancelled && r.success && r.data) setPreviousMarks(r.data.findingMarks ?? []);
    });
    return () => { cancelled = true; };
  }, [id, hasPrevious, d.isResubmission]);
```

truyền `marks={previousMarks}` vào `<FindingVerdictsSection …>` (L468). Giữ nguyên nút so sánh thủ công; `VersionComparison` ở panel không truyền `viewer` (mặc định moderator). Nếu `hasPrevious`/`d` được khai báo sau chỗ đặt hook, đặt effect sau khai báo đó nhưng **trước** mọi `return` sớm (quy tắc hooks).

- [ ] **Step 4: Chạy kiểm tra** — `npx vitest run`, `npx tsc --noEmit`, `npx eslint app`. Expected: sạch / đạt hết.

---

### Task 5: Frontend — người sáng tác xem thay đổi so với bản bị yêu cầu sửa

**Việc này làm gì (nói dễ hiểu):** Trong bảng "Việc cần sửa" của người sáng tác thêm nút "Xem thay đổi so với bản bị yêu cầu sửa". Bấm vào sẽ mở màn so sánh bản nháp hiện tại với bản đã bị yêu cầu sửa, kèm trạng thái từng mục lỗi và cảnh báo nếu họ chọn "Đã sửa" mà chưa đổi gì, để tự kiểm tra trước khi gửi duyệt lại.

**Cần thêm / còn thiếu:**
- Đã có: API `GET /creator/stories/{id}/history` và `/history/compare` (chưa có chỗ nào ở Frontend gọi); `CreatorFindingsPanel` (đã có `storyId`, `hasDraft`, danh sách `findings` với `storyVersionId` sau Task 2); `Dialog`; `VersionComparison`.
- Cần thêm: hai hàm service; component `FindingChangesDialog`; gắn vào panel; cập nhật `core-api-coverage.json`; test.
- Còn thiếu / ngoài phạm vi: tự mở so sánh khi vào trang; so sánh với phiên bản bất kỳ.

**Files:**
- Create: `src/app/features/staff/FindingChangesDialog.tsx`, `src/tests/unit/staff/findingChangesDialog.test.tsx`
- Modify: `src/app/services/creatorPublicationService.ts`, `src/app/features/staff/CreatorFindingsPanel.tsx`, `src/docs/core-api-coverage.json`

**Interfaces:**
- Consumes: `VersionComparison` (prop `viewer`), `B.PublicVersionComparisonDto`, `B.ModerationFindingDto.storyVersionId`.
- Produces:
  - `creatorPublicationService.history(id, signal?)` → `B.SavedStoryVersionDto[]` (kiểu `{ id, versionNo, title, editType, createdAt, isCurrent, content, lesson }`; thêm vào `backendContracts.ts` nếu chưa có) và `creatorPublicationService.compareHistory(id, from, to, signal?)` → `B.PublicVersionComparisonDto`.
  - `pickCompareTargets(findings, versions)` → `{ from: number; to: number } | null` (thuần): `from` = `storyVersionId` của mục lỗi đầu tiên; `to` = bản `isCurrent`; `null` nếu thiếu hoặc `to === from`.
  - `FindingChangesDialog({ storyId, findings })` (mặc định export).

- [ ] **Step 1: Viết test thất bại** (`findingChangesDialog.test.tsx`): (1) `pickCompareTargets` trả `{from, to}` đúng; `null` khi không có bản hiện hành, khi hiện hành trùng bản bị yêu cầu sửa, và khi danh sách mục lỗi rỗng; (2) render ban đầu (nút đóng) có chữ "Xem thay đổi so với bản bị yêu cầu sửa"; (3) với service được mock bằng `vi.mock('@/app/services/creatorPublicationService')`: bấm nút (dùng `@testing-library/react` nếu repo đã có, nếu không thì kiểm hàm `load` đã export) gọi `history` rồi `compareHistory` đúng tham số và hiển thị `VersionComparison` với `viewer="creator"`; lỗi 404 hiện thông báo tiếng Việt và nút tải lại.

- [ ] **Step 2: Chạy test, thấy lỗi** — `npx vitest run tests/unit/staff/findingChangesDialog.test.tsx` → FAIL.

- [ ] **Step 3: Cài đặt** — đọc `FindingImageFix.tsx` (mẫu nút + Dialog + abort + toast) và bắt chước. Service:

```ts
  /** Các phiên bản đã lưu của truyện (kèm bản hiện hành); dùng để chọn hai bản so sánh. */
  history: (id: number, signal?: AbortSignal) => apiRequest<B.SavedStoryVersionDto[]>(`${root(id)}/history`, 'Không tải được lịch sử phiên bản.', { signal }),
  /** So sánh hai bản đã lưu (from cũ hơn to); khi from là bản bị yêu cầu sửa, kết quả có findingMarks. */
  compareHistory: (id: number, from: number, to: number, signal?: AbortSignal) =>
    apiRequest<B.PublicVersionComparisonDto>(`${root(id)}/history/compare${apiQuery({ from, to })}`, 'Không so sánh được phiên bản.', { signal }),
```

(`apiQuery` import từ `./apiClient` nếu service chưa dùng.) `FindingChangesDialog`: nút "Xem thay đổi so với bản bị yêu cầu sửa" (icon từ `lucide-react`, lớp `btn btn-s`); khi bấm → tải `history`, `pickCompareTargets`, nếu `null` hiện "Chưa có bản chỉnh sửa để so sánh. Hãy bấm Tạo bản chỉnh sửa trước." ngược lại `compareHistory(from, to)` và hiển thị `VersionComparison data viewer="creator"` trong `Dialog title="Thay đổi so với bản bị yêu cầu sửa"`; lỗi có nút "Tải lại"; hủy request khi đóng/unmount. `CreatorFindingsPanel.tsx`: thêm `{hasDraft && <FindingChangesDialog storyId={storyId} findings={findings} />}` ngay dưới dòng "Đã phản hồi …/…" (chỉ 1 dòng + import, tránh phình file). `core-api-coverage.json`: thêm hai dòng route theo đúng định dạng các dòng C2 đã thêm (`GET .../history`, `GET .../history/compare`), không sửa dòng khác.

- [ ] **Step 4: Chạy kiểm tra** — `npx vitest run`, `npx tsc --noEmit`, `npx eslint app`. Expected: sạch / đạt hết (kể cả test đối chiếu `core-api-coverage`).

---

### Task 6: Trang hướng dẫn test API + kiểm tra toàn bộ

**Việc này làm gì (nói dễ hiểu):** Thêm vào trang hướng dẫn test API các ca thử cho tính năng mới (so sánh có mục lỗi), rồi chạy toàn bộ build và test của cả hai repo để chắc chắn không hỏng gì cũ.

**Cần thêm / còn thiếu:**
- Đã có: `docs/api/moderation-findings-api-test-guide.html` (bị gitignore) với Task 4–12; khung/engine không được sửa (CLAUDE.md §13).
- Cần thêm: bước "Task 13 — So sánh phiên bản có mục lỗi" với hai API (`GET /PublicStoryReview/{id}/compare`, `GET /creator/stories/{id}/history/compare`) và trường mới `storyVersionId` của mục lỗi; các ca: có dấu `Changed`/`Unchanged`/`Removed`/`NotComparable`, `fixedButUnchanged`, `against=public` không dấu, `from` không phải bản bị yêu cầu sửa → rỗng, không token, sai vai trò, người lạ 404, `from >= to` 400.
- Còn thiếu / ngoài phạm vi: thử trên dữ liệu thật qua trình duyệt với Backend chạy.

**Files:**
- Modify: `docs/api/moderation-findings-api-test-guide.html` (chỉ `STEPS`/`OVERRIDES`/`SEEDAPI`/`TESTDATA` liên quan)

- [ ] **Step 1: Kiểm seed** — xem `Database/Seed` có truyện của `creator_demo` đã có vòng yêu cầu sửa kèm mục lỗi và bản nháp chưa; nếu chưa, ghi rõ ca cần dựng dữ liệu (bấm yêu cầu sửa → tạo bản chỉnh sửa) thay vì bịa mã.
- [ ] **Step 2: Viết bước mới** theo đúng cấu trúc Task 10–12 (id, `title: "Task 13 — …"`, desc, flow, apis có `detail`, `body`, `resp`; mỗi ca `[loại, tình huống, kết quả mong đợi, dữ liệu, body?]`, kết quả ghi mã HTTP + thông điệp đúng như code; mật khẩu chỉ ghi mật khẩu demo của seed).
- [ ] **Step 3: Mở trang trong trình duyệt** (`file:///E:/Capstone/AI_Storytelling_Backend/docs/api/moderation-findings-api-test-guide.html`): không lỗi console, có "Task 13", số API/test case đúng, vài request JSON dựng đúng tài khoản/URL.
- [ ] **Step 4: Kiểm tra toàn bộ Backend** — `dotnet build StoryPlatform.sln --artifacts-path <như trên>`; `dotnet test tests/StoryPlatform.UnitTests --artifacts-path <thư mục artifacts tạm trong repo>` (để nhóm test tìm `.sln` cũng đạt); `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~ModerationFindingModelTests"`; `dotnet test tests/StoryPlatform.AI.IntegrationTests` nếu có; xóa thư mục artifacts tạm. Expected: 0 lỗi build, test đạt hết.
- [ ] **Step 5: Kiểm tra toàn bộ Frontend** — trong `src`: `npx tsc --noEmit`, `npx eslint app`, `npx vitest run`. Expected: sạch / đạt hết.
- [ ] **Step 6: Kiểm tra cây làm việc** — `git status --short` ở cả hai repo chỉ có các file trong bảng File Structure (cộng spec/plan Phần D); `models.json` vẫn chưa theo dõi; không file thừa.

---

## Ánh xạ spec → Task (tự rà soát)

| Mục spec | Task |
|---|---|
| §3 DTO `FindingMarks`, quy tắc ghép, `FixedButUnchanged`, chỉ gắn dấu khi đúng phiên bản gốc | 1 |
| §4 Nguồn mục lỗi (duyệt lại `previous`, người sáng tác `from`, Parent rỗng) | 2 |
| §5 Frontend: khối mục lỗi, tô sáng, chip + cảnh báo | 3 |
| §5 Frontend: màn duyệt lại tự tải so sánh, chip cạnh Đạt/Chưa đạt | 4 |
| §5 Frontend: nút của người sáng tác | 5 |
| §6 Kiểm thử, trang hướng dẫn, `core-api-coverage.json` | 1–6 |
| §7 Ngoài phạm vi (báo cáo nội dung, so sánh điểm ảnh, chặn gửi duyệt…) | không làm |
| §8 Lưu ý nhật ký `PublicStoryReviewCompared` | Task 4 (chấp nhận) |

## Quyết định / sai lệch giữa spec và code (đã chọn)

- **Thêm `Key` vào `FindingChangeMarkDto`** (spec chưa liệt kê): cần để tô sáng đúng mục câu đố/từ vựng/tương tác nghe trong khối học liệu; lấy từ khóa so sánh sẵn có, không thêm dữ liệu mới.
- **Thêm `StoryVersionId` vào `ModerationFindingDto`**: spec nói "xác nhận trường nào đang chứa mã bản bị yêu cầu sửa; nếu chưa có thì thêm"; code xác nhận chưa có nên thêm (chỉ thêm trường, không đổi schema).
- **Bản nháp hiện hành của người sáng tác lấy qua `GET history`** (bản `isCurrent`), không thêm endpoint; `history` ẩn bản AI nháp chưa dùng nên nếu bản nháp không có trong danh sách thì nút báo "chưa có bản chỉnh sửa để so sánh".
- **Chip trạng thái tách `FindingMarkChip.tsx`** để `FindingVerdictsSection` ↔ `FindingMarksSection` không import vòng.
- **Chưa kiểm chứng trên dữ liệu thật**: test dùng harness giả; hành vi ghép với dữ liệu so sánh thật (đặc biệt khóa tương tác nghe và chữ cảnh có khoảng trắng lạ) cần thử tay.
- Các chữ ký/tên cần xác nhận khi thực thi (đã ghi cạnh từng bước): tên enum `QuizType`/`ListeningInteractionType`, props của `SeverityBadge`, cách `against=public` chạy trong harness, harness dựng truyện Parent, tệp CSS chứa `.st-diff-tag`, định dạng `core-api-coverage.json`.
