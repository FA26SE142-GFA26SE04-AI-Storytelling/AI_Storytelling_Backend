# 3 — Chấm điểm kỹ năng, báo cáo và đề xuất lộ trình — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Phụ huynh xem hồ sơ kỹ năng theo tuổi hiện tại của bé, báo cáo trước / sau của từng lộ trình đã đăng ký và gợi ý lộ trình tiếp theo, tất cả tính từ các lần trả lời tương tác đã lưu.

**Architecture:** Không thêm bảng. Một máy chấm thuần (`ListeningScoreCalculator`) cho điểm từng tương tác từ phiên đầu tiên; một bộ nạp (`ChildSkillScores`) gom điểm và bản ghi giọng nói của bé; các bộ dựng thuần (`SkillProfileBuilder`, `EnrollmentReportBuilder`) tạo DTO; `ChildSkillReportService` nối với quyền chủ hồ sơ và đề xuất bộ mẫu. Ba API đọc nằm trong `ChildRoadmapController`.

**Tech Stack:** .NET, EF Core (chỉ đọc), xUnit + Moq.

**Spec:** `docs/superpowers/specs/2026-11-30-skill-scoring-and-reports-design.md`

## Global Constraints

- Điểm một đơn vị: lần thử đầu khớp **100**; khớp ở lần sau **50**; không khớp lần nào mà đã xong **0**; bỏ qua / dở dang / chỉ ghi nhận → không điểm (`null`), không bị coi là yếu.
- Chỉ phiên đầu tiên có thử tương tác đó được tính; tương tác `ParentStoryPackageId = null`, chưa xóa.
- Cửa sổ 30 ngày; cần ít nhất 5 lượt có điểm từ ít nhất 2 truyện; nhãn 80 / 60: `Good`, `Developing`, `NeedsPractice`, ngoài ra `InsufficientData`, `VoiceObservation`, `ParticipationOnly`.
- So sánh trước / sau: mỗi mốc ≥ 1 lượt; chênh reading level ≤ 1; `smallSample` khi một mốc dưới 5 lượt.
- Hồ sơ kỹ năng chỉ tính kỹ năng của tuổi hiện tại (`ChildProfile.Age`, 6–10).
- Chế độ B chấm như A; chế độ C không quy ra điểm; chế độ D chỉ đếm tham gia; C / D không bao giờ làm "kỹ năng yếu".
- Chỉ đọc: không ghi DB, không tự đổi lộ trình đang học.
- Quyền: `Parent.ChildProfileManage` + `EnsureOwnerAsync`; đăng ký không thuộc bé → 404 `"Đăng ký lộ trình"`.
- Không tạo file ngoài danh sách trong từng task. Không commit (người dùng tự commit). Không in nội dung `appsettings.*.json` / connection string.

## File Structure (tất cả file mới đều cần cho yêu cầu)

| File mới | Chứa gì / vì sao cần |
|---|---|
| `Services/ListeningScoring.cs` | `SkillReportPolicy` (hằng số) + `ListeningScoreCalculator` (máy chấm thuần) |
| `Services/ChildSkillScores.cs` | Nạp điểm và bản ghi giọng nói của một bé |
| `Services/SkillReportBuilders.cs` | `SkillLabels`, `SkillProfileBuilder`, `EnrollmentReportBuilder` (thuần, dễ test) |
| `DTOs/ChildSkillReportDtos.cs` | DTO của ba API |
| `Interfaces/IChildSkillReportService.cs`, `Services/ChildSkillReportService.cs` | Service đọc (quyền + nối dữ liệu + đề xuất) |
| 4 file test mới | `ListeningScoreCalculatorTests`, `ChildSkillScoresTests`, `SkillReportBuildersTests`, `ChildSkillReportServiceTests` |
| `docs/api/bao-cao-ky-nang-api-test-guide.html` | Hướng dẫn test API theo template (thư mục bị `.gitignore`) |

Thư mục gốc: `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/` (viết tắt `…/ChildRoadmaps/`); test: `tests/StoryPlatform.UnitTests/Features/ChildRoadmaps/`.

---

### Task 1: Máy chấm một tương tác

**Việc này làm gì (nói dễ hiểu):**
Biến các lần bé trả lời một tương tác thành một điểm duy nhất: đúng ngay lần đầu được 100, đúng sau khi thử lại được 50, thử đủ lần vẫn sai (hệ thống lộ đáp án) là 0. Bé bỏ qua hay làm dở thì không có điểm và không bị coi là yếu. Chỉ tính lần làm đầu tiên, đọc lại truyện không làm tăng số mẫu.

**Cần thêm / còn thiếu:**
- Đã có: `ListeningInteractionAttempt`, quy tắc "đã xong" `ChildListeningContent.IsAttempted`.
- Cần thêm: hằng số chính sách, `ListeningScoreCalculator.Score`.
- Còn thiếu / ngoài phạm vi: nạp dữ liệu từ DB (Task 2), điểm từng ô cho các loại xếp thẻ lớn.

**Files:**
- Create: `…/ChildRoadmaps/Services/ListeningScoring.cs`
- Test: `tests/…/ChildRoadmaps/ListeningScoreCalculatorTests.cs` (create)

**Interfaces:**
- Produces:
  - `static class SkillReportPolicy { const int WindowDays = 30; const int MinTurns = 5; const int MinStories = 2; const double GoodAt = 80; const double DevelopingAt = 60; const int MaxReadingLevelGap = 1; }`
  - `sealed record InteractionScore(int? ReadingSessionId, DateTime? At, double? Score, bool Participated)`
  - `static InteractionScore ListeningScoreCalculator.Score(ListeningInteraction interaction, IReadOnlyList<ListeningInteractionAttempt> attempts, IReadOnlyList<ListeningInteractionOption> options)` (`attempts` có thể gồm nhiều phiên và nhiều tương tác; hàm tự lọc theo `interaction.Id`).

- [ ] **Step 1: Write the failing test** — `ListeningScoreCalculatorTests.cs`:

```csharp
using StoryPlatform.Application.Features.ChildRoadmaps.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildRoadmaps;

public class ListeningScoreCalculatorTests
{
    private static ListeningInteraction Interaction(
        ListeningInteractionType type = ListeningInteractionType.InferenceQuestion, int age = 8) =>
        new() { Id = 1, Type = type, TargetAge = age, StoryVersionId = 1 };

    private static ListeningInteractionAttempt Attempt(
        int id, bool? match, int session = 1, int minutes = 0, int? option = null) =>
        new()
        {
            Id = id, ListeningInteractionId = 1, ReadingSessionId = session, ChildProfileId = 100,
            IsMatch = match, SelectedOptionId = option, AttemptedAt = new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc).AddMinutes(minutes)
        };

    private static ListeningInteractionOption Item(int id) =>
        new() { Id = id, ListeningInteractionId = 1, Role = ListeningOptionRole.Item };

    private static InteractionScore Score(ListeningInteraction interaction, params ListeningInteractionAttempt[] attempts) =>
        ListeningScoreCalculator.Score(interaction, attempts, []);

    [Fact]
    public void FirstAttemptCorrect_Scores100()
    {
        var result = Score(Interaction(), Attempt(1, true));

        Assert.Equal(100, result.Score);
        Assert.True(result.Participated);
        Assert.Equal(1, result.ReadingSessionId);
    }

    [Fact]
    public void CorrectAfterARetry_Scores50()
    {
        Assert.Equal(50, Score(Interaction(), Attempt(1, false), Attempt(2, true, minutes: 1)).Score);
    }

    [Fact]
    public void WrongUntilTheAnswerIsRevealed_Scores0()
    {
        Assert.Equal(0, Score(Interaction(), Attempt(1, false), Attempt(2, false, minutes: 1)).Score);
    }

    [Fact]
    public void UnfinishedInteraction_HasNoScoreButCountsAsParticipation()
    {
        var result = Score(Interaction(), Attempt(1, false));

        Assert.Null(result.Score);
        Assert.True(result.Participated);
    }

    [Fact]
    public void NoAttempts_IsNotParticipation()
    {
        var result = Score(Interaction());

        Assert.Null(result.Score);
        Assert.False(result.Participated);
        Assert.Null(result.ReadingSessionId);
    }

    [Fact]
    public void OnlyTheFirstSessionCounts_ARereadCannotRepairAWrongFirstTry()
    {
        var result = Score(Interaction(),
            Attempt(1, false, session: 1, minutes: 0), Attempt(2, false, session: 1, minutes: 1),
            Attempt(3, true, session: 2, minutes: 60));

        Assert.Equal(0, result.Score);
        Assert.Equal(1, result.ReadingSessionId);
    }

    [Fact]
    public void AttemptsWithoutAGrade_AreParticipationOnly()
    {
        var result = Score(Interaction(), Attempt(1, null));

        Assert.Null(result.Score);
        Assert.True(result.Participated);
    }

    [Fact]
    public void DeletedAttemptsAreIgnored()
    {
        var deleted = Attempt(1, true);
        deleted.IsDeleted = true;

        Assert.False(Score(Interaction(), deleted).Participated);
    }

    [Fact]
    public void CauseEffect_AveragesTheScoreOfEachEffectCard()
    {
        var interaction = Interaction(ListeningInteractionType.CauseEffect);
        ListeningInteractionOption[] options = [Item(1), Item(2), Item(3)];
        ListeningInteractionAttempt[] attempts =
        [
            Attempt(1, true, option: 1, minutes: 0),
            Attempt(2, false, option: 2, minutes: 1), Attempt(3, true, option: 2, minutes: 2),
            Attempt(4, false, option: 3, minutes: 3), Attempt(5, false, option: 3, minutes: 4)
        ];

        var result = ListeningScoreCalculator.Score(interaction, attempts, options);

        Assert.Equal(50, result.Score);
    }

    [Fact]
    public void TrueFalse_AveragesTheScoreOfEachStatement()
    {
        var interaction = Interaction(ListeningInteractionType.TrueFalse, 7);
        ListeningInteractionAttempt[] attempts =
        [
            Attempt(1, true, option: 1, minutes: 0),
            Attempt(2, false, option: 2, minutes: 1), Attempt(3, false, option: 2, minutes: 2)
        ];

        Assert.Equal(50, ListeningScoreCalculator.Score(interaction, attempts, []).Score);
    }

    [Theory]
    [InlineData(new[] { false, true }, 50.0)]
    [InlineData(new[] { true }, 100.0)]
    [InlineData(new[] { false, false }, 0.0)]
    public void EventOrdering_FollowsTheRevealRuleOfAge7(bool[] results, double expected)
    {
        var interaction = Interaction(ListeningInteractionType.EventOrdering, 7);
        var attempts = results.Select((match, index) => Attempt(index + 1, match, minutes: index)).ToArray();

        Assert.Equal(expected, Score(interaction, attempts).Score);
    }

    [Fact]
    public void EventOrdering_OneWrongOrderIsStillUnfinishedAtAge7()
    {
        Assert.Null(Score(Interaction(ListeningInteractionType.EventOrdering, 7), Attempt(1, false)).Score);
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ListeningScoreCalculatorTests"`
Expected: FAIL — build error, `ListeningScoreCalculator` không tồn tại.

- [ ] **Step 3: Write minimal implementation** — `ListeningScoring.cs`:

```csharp
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ChildRoadmaps.Services;

/// <summary>Hằng số của chấm điểm và báo cáo kỹ năng (Plan lộ trình Tớ Kể Chuyện mục 6 và 7). Mặc định đề xuất cho MVP.</summary>
public static class SkillReportPolicy
{
    public const int WindowDays = 30;
    public const int MinTurns = 5;
    public const int MinStories = 2;
    public const double GoodAt = 80;
    public const double DevelopingAt = 60;
    public const int MaxReadingLevelGap = 1;
}

/// <param name="ReadingSessionId">Phiên đầu tiên có thử tương tác; null khi chưa thử lần nào.</param>
/// <param name="At">Thời điểm lần thử đầu tiên.</param>
/// <param name="Score">100 / 50 / 0 (trung bình theo thẻ với CauseEffect, TrueFalse); null khi bỏ qua, dở dang hoặc chỉ ghi nhận.</param>
/// <param name="Participated">Đã có ít nhất một lần thử.</param>
public sealed record InteractionScore(int? ReadingSessionId, DateTime? At, double? Score, bool Participated);

/// <summary>
/// Điểm một tương tác từ các lần thử của một bé. Chỉ phiên đầu tiên có thử tương tác đó được tính; đúng ngay lần đầu 100,
/// đúng sau khi thử lại 50, đã xong mà vẫn không khớp (hệ thống lộ đáp án) 0; bỏ qua / dở dang / chỉ ghi nhận thì không điểm.
/// </summary>
public static class ListeningScoreCalculator
{
    private const double FullScore = 100;
    private const double RetryScore = 50;
    private const double RevealedScore = 0;

    public static InteractionScore Score(
        ListeningInteraction interaction,
        IReadOnlyList<ListeningInteractionAttempt> attempts,
        IReadOnlyList<ListeningInteractionOption> options)
    {
        var mine = attempts
            .Where(attempt => attempt.ListeningInteractionId == interaction.Id && !attempt.IsDeleted)
            .OrderBy(attempt => attempt.AttemptedAt).ThenBy(attempt => attempt.Id).ToList();
        if (mine.Count == 0)
        {
            return new InteractionScore(null, null, null, false);
        }

        var first = mine[0];
        var session = mine.Where(attempt => attempt.ReadingSessionId == first.ReadingSessionId).ToList();
        var participated = new InteractionScore(first.ReadingSessionId, first.AttemptedAt, null, true);
        if (session.All(attempt => attempt.IsMatch == null)
            || !ChildListeningContent.IsAttempted(interaction, session, options))
        {
            return participated;
        }

        var units = interaction.Type is ListeningInteractionType.CauseEffect or ListeningInteractionType.TrueFalse
            ? session.Where(attempt => attempt.SelectedOptionId != null)
                .GroupBy(attempt => attempt.SelectedOptionId).Select(group => group.ToList()).ToList()
            : new List<List<ListeningInteractionAttempt>> { session };
        if (units.Count == 0)
        {
            return participated;
        }

        return new InteractionScore(first.ReadingSessionId, first.AttemptedAt, units.Average(UnitScore), true);
    }

    private static double UnitScore(List<ListeningInteractionAttempt> unit)
    {
        var index = unit.FindIndex(attempt => attempt.IsMatch == true);
        return index == 0 ? FullScore : index > 0 ? RetryScore : RevealedScore;
    }
}
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ListeningScoreCalculatorTests"`
Expected: PASS. Nếu ca `EventOrdering` báo sai, kiểm `ChildListeningContent.RevealAfterWrongOrdersFor(7) = 2` (tuổi 7 lộ đáp án sau 2 lần sai).

---

### Task 2: Nạp điểm và giọng nói của một bé

**Việc này làm gì (nói dễ hiểu):**
Gom từ cơ sở dữ liệu mọi tương tác bé đã thử, kèm truyện, mức đọc và điểm của từng tương tác; và gom các bản ghi đọc to có gắn tương tác. Hai danh sách này là nguyên liệu cho hồ sơ kỹ năng và báo cáo.

**Cần thêm / còn thiếu:**
- Đã có: `ListeningInteractionAttempt`, `ListeningInteraction`, `ListeningInteractionOption`, `StoryVersion`, `Story.ReadingLevel`, `ReadAloudRecording`.
- Cần thêm: `ChildSkillScores.LoadAsync` / `LoadVoiceAsync`; harness có dữ liệu tương tác.
- Còn thiếu / ngoài phạm vi: lọc theo cửa sổ 30 ngày và theo kỹ năng (Task 3).

**Files:**
- Create: `…/ChildRoadmaps/Services/ChildSkillScores.cs`
- Modify: `tests/…/ChildRoadmaps/ChildRoadmapHarness.cs`
- Test: `tests/…/ChildRoadmaps/ChildSkillScoresTests.cs` (create)

**Interfaces:**
- Consumes: Task 1.
- Produces:
  - `sealed record ScoredInteraction(int InteractionId, ListeningInteractionType Type, int? TargetAge, int StoryId, int? ReadingLevel, DateTime At, double? Score, bool Participated)`
  - `sealed record VoiceRecord(ListeningInteractionType Type, int? TargetAge, int StoryId, DateTime At, int Good, int Retry, int Skipped, int Total)`
  - `static Task<List<ScoredInteraction>> ChildSkillScores.LoadAsync(IUnitOfWork, int childProfileId, CancellationToken)`; `static Task<List<VoiceRecord>> ChildSkillScores.LoadVoiceAsync(IUnitOfWork, int childProfileId, CancellationToken)`
  - Harness: `List<ListeningInteraction> Interactions`, `List<ListeningInteractionOption> InteractionOptions`, `List<ListeningInteractionAttempt> Attempts`, `List<StoryVersion> Versions`, `List<ReadAloudRecording> Recordings`; `ListeningInteraction AddInteraction(int id, int storyId, ListeningInteractionType type, int targetAge)`; `ListeningInteractionAttempt AddAttempt(int id, int childId, int interactionId, bool? match, int sessionId = 1, int minutes = 0, int? optionId = null)`; `ReadAloudRecording AddRecording(int id, int childId, int interactionId, int good, int retry, int skipped, DateTime? recordedAt = null)`.

- [ ] **Step 1: Extend the harness** — trong `ChildRoadmapHarness`:

```csharp
    public readonly List<ListeningInteraction> Interactions = new();
    public readonly List<ListeningInteractionOption> InteractionOptions = new();
    public readonly List<ListeningInteractionAttempt> Attempts = new();
    public readonly List<StoryVersion> Versions = new();
    public readonly List<ReadAloudRecording> Recordings = new();
```
thêm `Back(Interactions); Back(InteractionOptions); Back(Attempts); Back(Versions); Back(Recordings);` sau `Back(Enrollments);`, và các hàm:
```csharp
    public ListeningInteraction AddInteraction(int id, int storyId, ListeningInteractionType type, int targetAge)
    {
        if (Versions.All(version => version.Id != storyId))
        {
            Versions.Add(new StoryVersion { Id = storyId, StoryId = storyId, IsCurrent = true });
        }

        var interaction = new ListeningInteraction
        {
            Id = id, StoryVersionId = storyId, Type = type, TargetAge = targetAge, StorySceneId = 1
        };
        Interactions.Add(interaction);
        return interaction;
    }

    public ListeningInteractionAttempt AddAttempt(
        int id, int childId, int interactionId, bool? match, int sessionId = 1, int minutes = 0, int? optionId = null)
    {
        var attempt = new ListeningInteractionAttempt
        {
            Id = id, ChildProfileId = childId, ListeningInteractionId = interactionId, ReadingSessionId = sessionId,
            IsMatch = match, SelectedOptionId = optionId,
            AttemptedAt = DateTime.UtcNow.AddDays(-1).AddMinutes(minutes)
        };
        Attempts.Add(attempt);
        return attempt;
    }

    public ReadAloudRecording AddRecording(
        int id, int childId, int interactionId, int good, int retry, int skipped, DateTime? recordedAt = null)
    {
        var recording = new ReadAloudRecording
        {
            Id = id, ChildProfileId = childId, ListeningInteractionId = interactionId, ReadingSessionId = 1,
            GoodCount = good, RetryCount = retry, SkippedCount = skipped, TotalCount = good + retry + skipped,
            RecordedAt = recordedAt ?? DateTime.UtcNow.AddDays(-1)
        };
        Recordings.Add(recording);
        return recording;
    }
```

- [ ] **Step 2: Write the failing test** — `ChildSkillScoresTests.cs`:

```csharp
using StoryPlatform.Application.Features.ChildRoadmaps.Services;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildRoadmaps;

public class ChildSkillScoresTests
{
    private readonly ChildRoadmapHarness _h = new();

    private const int Child = ChildRoadmapHarness.Child;
    private const int OtherChild = ChildRoadmapHarness.OtherChild;

    [Fact]
    public async Task LoadAsync_ScoresEachInteractionFromItsFirstSession_WithStoryAndReadingLevel()
    {
        _h.Stories.Single(story => story.Id == 10).ReadingLevel = 2;
        _h.AddInteraction(1, 10, ListeningInteractionType.InferenceQuestion, 8);
        _h.AddAttempt(1, Child, 1, false, sessionId: 1, minutes: 0);
        _h.AddAttempt(2, Child, 1, true, sessionId: 1, minutes: 1);
        _h.AddAttempt(3, Child, 1, true, sessionId: 2, minutes: 90);

        var scored = Assert.Single(await ChildSkillScores.LoadAsync(_h.UnitOfWork.Object, Child, default));

        Assert.Equal((1, 10, 2, 8), (scored.InteractionId, scored.StoryId, scored.ReadingLevel, scored.TargetAge));
        Assert.Equal(ListeningInteractionType.InferenceQuestion, scored.Type);
        Assert.Equal(50, scored.Score);
        Assert.True(scored.Participated);
    }

    [Fact]
    public async Task LoadAsync_IgnoresOtherChildrenParentPackagesAndDeletedInteractions()
    {
        _h.AddInteraction(1, 10, ListeningInteractionType.InferenceQuestion, 8);
        _h.AddInteraction(2, 11, ListeningInteractionType.CauseEffect, 8).ParentStoryPackageId = 5;
        _h.AddInteraction(3, 12, ListeningInteractionType.SceneTitle, 8).IsDeleted = true;
        _h.AddAttempt(1, OtherChild, 1, true);
        _h.AddAttempt(2, Child, 2, true);
        _h.AddAttempt(3, Child, 3, true);

        Assert.Empty(await ChildSkillScores.LoadAsync(_h.UnitOfWork.Object, Child, default));
        Assert.Single(await ChildSkillScores.LoadAsync(_h.UnitOfWork.Object, OtherChild, default));
    }

    [Fact]
    public async Task LoadAsync_KeepsUnscoredParticipation()
    {
        _h.AddInteraction(1, 10, ListeningInteractionType.InferenceQuestion, 8);
        _h.AddAttempt(1, Child, 1, false);

        var scored = Assert.Single(await ChildSkillScores.LoadAsync(_h.UnitOfWork.Object, Child, default));

        Assert.Null(scored.Score);
        Assert.True(scored.Participated);
    }

    [Fact]
    public async Task LoadVoiceAsync_ReturnsOnlyThisChildsInteractionRecordingsWithWords()
    {
        _h.AddInteraction(1, 10, ListeningInteractionType.AlternateReading, 8);
        _h.AddRecording(1, Child, 1, good: 8, retry: 1, skipped: 1);
        _h.AddRecording(2, OtherChild, 1, good: 5, retry: 0, skipped: 0);
        _h.AddRecording(3, Child, 1, good: 0, retry: 0, skipped: 0);

        var voice = Assert.Single(await ChildSkillScores.LoadVoiceAsync(_h.UnitOfWork.Object, Child, default));

        Assert.Equal((ListeningInteractionType.AlternateReading, 8, 10), (voice.Type, voice.TargetAge, voice.StoryId));
        Assert.Equal((8, 1, 1, 10), (voice.Good, voice.Retry, voice.Skipped, voice.Total));
    }
}
```

- [ ] **Step 3: Run test to verify it fails**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ChildSkillScoresTests"`
Expected: FAIL — build error, `ChildSkillScores` không tồn tại.

- [ ] **Step 4: Write minimal implementation** — `ChildSkillScores.cs`:

```csharp
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ChildRoadmaps.Services;

public sealed record ScoredInteraction(
    int InteractionId, ListeningInteractionType Type, int? TargetAge, int StoryId, int? ReadingLevel,
    DateTime At, double? Score, bool Participated);

public sealed record VoiceRecord(
    ListeningInteractionType Type, int? TargetAge, int StoryId, DateTime At, int Good, int Retry, int Skipped, int Total);

/// <summary>Nạp điểm tương tác và bản ghi đọc to của một bé để dựng hồ sơ kỹ năng và báo cáo (chỉ đọc).</summary>
public static class ChildSkillScores
{
    public static async Task<List<ScoredInteraction>> LoadAsync(
        IUnitOfWork unitOfWork, int childProfileId, CancellationToken cancellationToken)
    {
        var attempts = await unitOfWork.Repository<ListeningInteractionAttempt>().FindAsync(
            attempt => attempt.ChildProfileId == childProfileId && !attempt.IsDeleted,
            cancellationToken: cancellationToken);
        if (attempts.Count == 0)
        {
            return [];
        }

        var interactionIds = attempts.Select(attempt => attempt.ListeningInteractionId).Distinct().ToList();
        var interactions = await unitOfWork.Repository<ListeningInteraction>().FindAsync(
            interaction => interactionIds.Contains(interaction.Id) && !interaction.IsDeleted
                           && interaction.ParentStoryPackageId == null,
            cancellationToken: cancellationToken);
        if (interactions.Count == 0)
        {
            return [];
        }

        var knownIds = interactions.Select(interaction => interaction.Id).ToList();
        var options = await unitOfWork.Repository<ListeningInteractionOption>().FindAsync(
            option => knownIds.Contains(option.ListeningInteractionId) && !option.IsDeleted,
            cancellationToken: cancellationToken);
        var stories = await StoryByVersionAsync(
            unitOfWork, interactions.Select(interaction => interaction.StoryVersionId), cancellationToken);

        var result = new List<ScoredInteraction>();
        foreach (var interaction in interactions)
        {
            var score = ListeningScoreCalculator.Score(
                interaction, attempts, options.Where(option => option.ListeningInteractionId == interaction.Id).ToList());
            if (!score.Participated || !stories.TryGetValue(interaction.StoryVersionId, out var story))
            {
                continue;
            }

            result.Add(new ScoredInteraction(
                interaction.Id, interaction.Type, interaction.TargetAge, story.StoryId, story.ReadingLevel,
                score.At!.Value, score.Score, true));
        }

        return result;
    }

    public static async Task<List<VoiceRecord>> LoadVoiceAsync(
        IUnitOfWork unitOfWork, int childProfileId, CancellationToken cancellationToken)
    {
        var recordings = await unitOfWork.Repository<ReadAloudRecording>().FindAsync(
            recording => recording.ChildProfileId == childProfileId && recording.ListeningInteractionId != null
                         && recording.TotalCount > 0 && !recording.IsDeleted,
            cancellationToken: cancellationToken);
        if (recordings.Count == 0)
        {
            return [];
        }

        var interactionIds = recordings.Select(recording => recording.ListeningInteractionId!.Value).Distinct().ToList();
        var interactions = (await unitOfWork.Repository<ListeningInteraction>().FindAsync(
                interaction => interactionIds.Contains(interaction.Id) && !interaction.IsDeleted
                               && interaction.ParentStoryPackageId == null,
                cancellationToken: cancellationToken))
            .ToDictionary(interaction => interaction.Id);
        var stories = await StoryByVersionAsync(
            unitOfWork, interactions.Values.Select(interaction => interaction.StoryVersionId), cancellationToken);

        var result = new List<VoiceRecord>();
        foreach (var recording in recordings)
        {
            if (!interactions.TryGetValue(recording.ListeningInteractionId!.Value, out var interaction)
                || !stories.TryGetValue(interaction.StoryVersionId, out var story))
            {
                continue;
            }

            result.Add(new VoiceRecord(
                interaction.Type, interaction.TargetAge, story.StoryId, recording.RecordedAt,
                recording.GoodCount, recording.RetryCount, recording.SkippedCount, recording.TotalCount));
        }

        return result;
    }

    private static async Task<Dictionary<int, (int StoryId, int? ReadingLevel)>> StoryByVersionAsync(
        IUnitOfWork unitOfWork, IEnumerable<int> versionIds, CancellationToken cancellationToken)
    {
        var ids = versionIds.Distinct().ToList();
        var versions = await unitOfWork.Repository<StoryVersion>().FindAsync(
            version => ids.Contains(version.Id), cancellationToken: cancellationToken);
        var storyIds = versions.Select(version => version.StoryId).Distinct().ToList();
        var stories = (await unitOfWork.Repository<Story>().FindAsync(
                story => storyIds.Contains(story.Id), cancellationToken: cancellationToken))
            .ToDictionary(story => story.Id);
        return versions.ToDictionary(
            version => version.Id,
            version => (version.StoryId, stories.GetValueOrDefault(version.StoryId)?.ReadingLevel));
    }
}
```

- [ ] **Step 5: Run test to verify it passes**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ChildSkillScoresTests|FullyQualifiedName~ChildRoadmap"`
Expected: PASS (các test lộ trình cũ vẫn đạt vì harness chỉ thêm danh sách).

---

### Task 3: Hồ sơ kỹ năng của bé (`GET …/skills`)

**Việc này làm gì (nói dễ hiểu):**
Phụ huynh xem con đang ở đâu trong từng kỹ năng của **tuổi hiện tại**: điểm trung bình 30 ngày gần nhất, số lượt, số truyện và nhãn (Thực hiện tốt, Đang phát triển, Cần ưu tiên rèn luyện, hoặc "Chưa đủ dữ liệu"). Kỹ năng đọc to chỉ hiện thống kê từ nhận rõ / cần đọc lại / bỏ qua, kỹ năng chỉ ghi nhận hiện số lần tham gia; hai loại này không có điểm.

**Cần thêm / còn thiếu:**
- Đã có: `RoadmapSkillCatalog`, `IChildProfileAccessGuard`, `ChildRoadmapController`, `ChildRoadmapEnrollmentService` (2B).
- Cần thêm: DTO, `SkillLabels`, `SkillProfileBuilder`, service + interface, action `GetSkills`, DI, snapshot, test controller.
- Còn thiếu / ngoài phạm vi: báo cáo đăng ký (Task 4) và đề xuất (Task 5).

**Files:**
- Create: `…/ChildRoadmaps/DTOs/ChildSkillReportDtos.cs`
- Create: `…/ChildRoadmaps/Services/SkillReportBuilders.cs`
- Create: `…/ChildRoadmaps/Interfaces/IChildSkillReportService.cs`
- Create: `…/ChildRoadmaps/Services/ChildSkillReportService.cs`
- Modify: `src/Core/StoryPlatform.Application/DependencyInjection.cs`
- Modify: `src/Core/StoryPlatform.Api/Controllers/ChildRoadmapController.cs`
- Modify: `tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json`
- Modify: `tests/…/ChildRoadmaps/ChildRoadmapControllerTests.cs`
- Test: `tests/…/ChildRoadmaps/SkillReportBuildersTests.cs` (create), `tests/…/ChildRoadmaps/ChildSkillReportServiceTests.cs` (create)

**Interfaces:**
- Consumes: Task 1–2; `RoadmapSkill`, `RoadmapSkillCatalog` (2A).
- Produces:
  - `static class SkillLabels { const string Good = "Good", Developing = "Developing", NeedsPractice = "NeedsPractice", InsufficientData = "InsufficientData", VoiceObservation = "VoiceObservation", ParticipationOnly = "ParticipationOnly"; static string Text(string label); }`
  - `static List<ChildSkillResultDto> SkillProfileBuilder.Build(IEnumerable<RoadmapSkill> skills, IReadOnlyList<ScoredInteraction> scored, IReadOnlyList<VoiceRecord> voice, DateTime now)`; `static bool SkillProfileBuilder.Matches(RoadmapSkill skill, ListeningInteractionType type, int? targetAge)`; `static ChildSkillVoiceDto? SkillProfileBuilder.VoiceStats(RoadmapSkill skill, IEnumerable<VoiceRecord> voice)`
  - DTO: `ChildSkillVoiceDto { Recordings, GoodWords, RetryWords, SkippedWords, TotalWords }`; `ChildSkillResultDto { Code, Name, Domain, DomainName, ScoringMode, Label, LabelText, Score?, ObservedScore?, ValidTurns, StoryCount, ParticipatedCount, Voice?, Note? }`; `ChildSkillProfileDto { ChildProfileId, Age?, WindowDays, Skills, Message? }`
  - `IChildSkillReportService.GetSkillProfileAsync(int actorUserId, int childProfileId, CancellationToken ct = default) : Task<ChildSkillProfileDto>`; `ChildSkillReportService(IUnitOfWork, IChildProfileAccessGuard, IChildRoadmapEnrollmentService)`

- [ ] **Step 1: Write the failing tests**

`SkillReportBuildersTests.cs` (phần hồ sơ; thêm phần báo cáo ở Task 4):
```csharp
using StoryPlatform.Application.Features.ChildRoadmaps.Services;
using StoryPlatform.Application.Features.RoadmapTemplates;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildRoadmaps;

public class SkillReportBuildersTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc);

    private static RoadmapSkill Skill(string code) => RoadmapSkillCatalog.Find(code)!;

    private static ScoredInteraction Scored(
        int id, ListeningInteractionType type, int age, int story, double? score, int daysAgo = 1, int? level = 2,
        bool participated = true) =>
        new(id, type, age, story, level, Now.AddDays(-daysAgo), score, participated);

    private static ScoredInteraction[] Inference(double[] scores, int storyCount = 3, int age = 8, int daysAgo = 1) =>
        scores.Select((score, index) => Scored(
            index + 1, ListeningInteractionType.InferenceQuestion, age, 10 + index % storyCount, score, daysAgo)).ToArray();

    private static ChildSkillResultDto Profile(string code, ScoredInteraction[] scored, VoiceRecord[]? voice = null) =>
        Assert.Single(SkillProfileBuilder.Build([Skill(code)], scored, voice ?? [], Now));

    [Theory]
    [InlineData(new[] { 100.0, 100, 100, 50, 50 }, 80.0, "Good")]
    [InlineData(new[] { 100.0, 100, 50, 50, 0 }, 60.0, "Developing")]
    [InlineData(new[] { 100.0, 100, 100, 50, 0 }, 70.0, "Developing")]
    [InlineData(new[] { 100.0, 50, 50, 50, 0 }, 50.0, "NeedsPractice")]
    public void AEnoughTurns_GetsAScoreAndALabelFromTheThresholds(double[] scores, double expected, string label)
    {
        var result = Profile("Inference", Inference(scores));

        Assert.Equal(expected, result.Score);
        Assert.Equal(label, result.Label);
        Assert.Equal(SkillLabels.Text(label), result.LabelText);
        Assert.Equal((5, 3), (result.ValidTurns, result.StoryCount));
        Assert.Equal("A", result.ScoringMode);
        Assert.Equal("Thinking", result.Domain);
    }

    [Fact]
    public void FewerThanFiveTurns_IsInsufficientButStillShowsTheObservedScore()
    {
        var result = Profile("Inference", Inference([100, 100, 50, 50]));

        Assert.Equal(SkillLabels.InsufficientData, result.Label);
        Assert.Null(result.Score);
        Assert.Equal(75, result.ObservedScore);
        Assert.Equal(4, result.ValidTurns);
    }

    [Fact]
    public void FiveTurnsFromOneStory_IsInsufficient()
    {
        var result = Profile("Inference", Inference([100, 100, 100, 100, 100], storyCount: 1));

        Assert.Equal(SkillLabels.InsufficientData, result.Label);
        Assert.Equal(1, result.StoryCount);
    }

    [Fact]
    public void TurnsWithoutAScoreAreNotCountedAsTurnsOrAsWeakness()
    {
        var scored = Inference([100, 100, 100, 100, 100]).Append(
            Scored(9, ListeningInteractionType.InferenceQuestion, 8, 12, null)).ToArray();

        var result = Profile("Inference", scored);

        Assert.Equal((5, 100.0, SkillLabels.Good), (result.ValidTurns, result.Score, result.Label));
        Assert.Equal(6, result.ParticipatedCount);
    }

    [Fact]
    public void OnlyTheLast30DaysAndTheSkillsOwnAgeCount()
    {
        var scored = Inference([100, 100, 100, 100, 100], daysAgo: 31)
            .Concat(Inference([0, 0, 0, 0, 0], age: 7)).ToArray();

        var result = Profile("Inference", scored);

        Assert.Equal((0, SkillLabels.InsufficientData), (result.ValidTurns, result.Label));
    }

    [Fact]
    public void ModeC_ShowsVoiceStatsWithoutAScoreOrWeaknessLabel()
    {
        VoiceRecord[] voice =
        [
            new(ListeningInteractionType.AlternateReading, 8, 10, Now.AddDays(-1), 8, 1, 1, 10),
            new(ListeningInteractionType.AlternateReading, 8, 11, Now.AddDays(-2), 5, 0, 0, 5),
            new(ListeningInteractionType.AlternateReading, 8, 11, Now.AddDays(-40), 9, 0, 0, 9)
        ];

        var result = Profile("OralReading", [], voice);

        Assert.Equal(SkillLabels.VoiceObservation, result.Label);
        Assert.Null(result.Score);
        Assert.Equal((2, 13, 1, 1, 15), (result.Voice!.Recordings, result.Voice.GoodWords, result.Voice.RetryWords,
            result.Voice.SkippedWords, result.Voice.TotalWords));
        Assert.Equal("C", result.ScoringMode);
    }

    [Fact]
    public void ModeC_WithoutRecordings_IsInsufficient()
    {
        Assert.Equal(SkillLabels.InsufficientData, Profile("OralReading", []).Label);
    }

    [Fact]
    public void ModeD_OnlyCountsParticipation()
    {
        ScoredInteraction[] scored =
        [
            Scored(1, ListeningInteractionType.CharacterTrial, 9, 10, null),
            Scored(2, ListeningInteractionType.WhatIf, 9, 11, null),
            Scored(3, ListeningInteractionType.WhatIf, 9, 12, null, daysAgo: 45)
        ];

        var result = Profile("Reasoning", scored);

        Assert.Equal(SkillLabels.ParticipationOnly, result.Label);
        Assert.Null(result.Score);
        Assert.Equal(2, result.ParticipatedCount);
        Assert.Equal("D", result.ScoringMode);
    }

    [Fact]
    public void ModeB_IsScoredLikeA()
    {
        ScoredInteraction[] scored = Enumerable.Range(1, 5).Select(index => Scored(
            index, ListeningInteractionType.ThoughtBubble, 8, 10 + index % 2, 100)).ToArray();

        var result = Profile("CharacterThought", scored);

        Assert.Equal((100.0, SkillLabels.Good, "B"), (result.Score, result.Label, result.ScoringMode));
    }
}
```

`ChildSkillReportServiceTests.cs` (phần hồ sơ; thêm phần báo cáo / đề xuất ở Task 4–5):
```csharp
using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Services;
using StoryPlatform.Application.Features.ChildRoadmaps.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildRoadmaps;

public class ChildSkillReportServiceTests
{
    private readonly ChildRoadmapHarness _h = new();
    private readonly ChildSkillReportService _sut;

    private const int Child = ChildRoadmapHarness.Child;
    private const int Owner = ChildRoadmapHarness.ParentId;
    private const int Stranger = ChildRoadmapHarness.StrangerId;

    public ChildSkillReportServiceTests()
    {
        var guard = new ChildProfileAccessGuard(_h.UnitOfWork.Object);
        var eligibility = new ChildRoadmapEligibility(_h.UnitOfWork.Object);
        var enrollments = new ChildRoadmapEnrollmentService(
            _h.UnitOfWork.Object, guard,
            new ChildRoadmapAdvancer(_h.UnitOfWork.Object, eligibility),
            new ChildRoadmapNotifier(_h.UnitOfWork.Object, _h.Notifications.Object),
            _h.Audit.Object);
        _sut = new ChildSkillReportService(_h.UnitOfWork.Object, guard, enrollments);
    }

    private void SetAge(int? age) => _h.Children.Single(child => child.Id == Child).Age = age;

    /// <summary>Thêm n tương tác Suy luận tuổi 8 trên 2 truyện, mỗi cái trả lời đúng ngay lần đầu.</summary>
    private void AddInferenceTurns(int count)
    {
        for (var index = 1; index <= count; index++)
        {
            var storyId = index % 2 == 0 ? 10 : 11;
            _h.AddInteraction(index, storyId, ListeningInteractionType.InferenceQuestion, 8);
            _h.AddAttempt(index, Child, index, true);
        }
    }

    [Fact]
    public async Task GetSkillProfile_UsesOnlyTheChildsCurrentAge()
    {
        SetAge(8);
        AddInferenceTurns(5);

        var profile = await _sut.GetSkillProfileAsync(Owner, Child);

        Assert.Equal((Child, 8, 30), (profile.ChildProfileId, profile.Age, profile.WindowDays));
        Assert.Equal(["OralReading", "Inference", "CauseEffect", "MainIdea", "CharacterThought"],
            profile.Skills.Select(skill => skill.Code));
        var inference = profile.Skills.Single(skill => skill.Code == "Inference");
        Assert.Equal(("Good", 100.0, 5, 2), (inference.Label, inference.Score, inference.ValidTurns, inference.StoryCount));
        Assert.Equal("InsufficientData", profile.Skills.Single(skill => skill.Code == "CauseEffect").Label);
        Assert.Null(profile.Message);
    }

    [Fact]
    public async Task GetSkillProfile_AChildWithoutAnAgeGetsNoSkillsAndAMessage()
    {
        SetAge(null);

        var profile = await _sut.GetSkillProfileAsync(Owner, Child);

        Assert.Null(profile.Age);
        Assert.Empty(profile.Skills);
        Assert.Equal("Hồ sơ chưa có tuổi cụ thể nên chưa có hồ sơ kỹ năng.", profile.Message);
    }

    [Fact]
    public async Task GetSkillProfile_OnlyTheProfileOwnerCanRead()
    {
        SetAge(8);

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.GetSkillProfileAsync(Stranger, Child));
    }

    [Fact]
    public async Task GetSkillProfile_ShowsVoiceStatsForVoiceSkills()
    {
        SetAge(8);
        _h.AddInteraction(1, 10, ListeningInteractionType.AlternateReading, 8);
        _h.AddRecording(1, Child, 1, good: 8, retry: 1, skipped: 1);

        var oral = (await _sut.GetSkillProfileAsync(Owner, Child)).Skills.Single(skill => skill.Code == "OralReading");

        Assert.Equal("VoiceObservation", oral.Label);
        Assert.Equal(10, oral.Voice!.TotalWords);
    }
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~SkillReportBuildersTests|FullyQualifiedName~ChildSkillReportServiceTests"`
Expected: FAIL — build error, `SkillProfileBuilder` / `ChildSkillReportService` không tồn tại.

- [ ] **Step 3: Write minimal implementation**

`ChildSkillReportDtos.cs`:
```csharp
using StoryPlatform.Application.Features.RoadmapTemplates.DTOs;

namespace StoryPlatform.Application.Features.ChildRoadmaps;

public class ChildSkillVoiceDto
{
    public int Recordings { get; set; }
    public int GoodWords { get; set; }
    public int RetryWords { get; set; }
    public int SkippedWords { get; set; }
    public int TotalWords { get; set; }
}

public class ChildSkillResultDto
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Domain { get; set; } = string.Empty;
    public string DomainName { get; set; } = string.Empty;
    public string ScoringMode { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string LabelText { get; set; } = string.Empty;

    /// <summary>Chỉ có khi đủ dữ liệu (chế độ A / B).</summary>
    public double? Score { get; set; }

    /// <summary>Trung bình các lượt đã có điểm, kể cả khi chưa đủ dữ liệu; chỉ để xem.</summary>
    public double? ObservedScore { get; set; }
    public int ValidTurns { get; set; }
    public int StoryCount { get; set; }
    public int ParticipatedCount { get; set; }
    public ChildSkillVoiceDto? Voice { get; set; }
    public string? Note { get; set; }
}

public class ChildSkillProfileDto
{
    public int ChildProfileId { get; set; }
    public int? Age { get; set; }
    public int WindowDays { get; set; }
    public List<ChildSkillResultDto> Skills { get; set; } = new();
    public string? Message { get; set; }
}
```

`SkillReportBuilders.cs` (phần hồ sơ; Task 4 thêm `EnrollmentReportBuilder` vào cùng file):
```csharp
using StoryPlatform.Application.Features.RoadmapTemplates;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ChildRoadmaps.Services;

public static class SkillLabels
{
    public const string Good = "Good";
    public const string Developing = "Developing";
    public const string NeedsPractice = "NeedsPractice";
    public const string InsufficientData = "InsufficientData";
    public const string VoiceObservation = "VoiceObservation";
    public const string ParticipationOnly = "ParticipationOnly";

    public static string Text(string label) => label switch
    {
        Good => "Thực hiện tốt",
        Developing => "Đang phát triển",
        NeedsPractice => "Cần ưu tiên rèn luyện",
        VoiceObservation => "Quan sát riêng",
        ParticipationOnly => "Chỉ ghi nhận",
        _ => "Chưa đủ dữ liệu"
    };
}

/// <summary>Hồ sơ kỹ năng của bé theo cửa sổ 30 ngày (spec 2026-11-30 mục 5). Thuần, không truy cập DB.</summary>
public static class SkillProfileBuilder
{
    public static bool Matches(RoadmapSkill skill, ListeningInteractionType type, int? targetAge) =>
        targetAge == skill.Age && skill.InteractionTypes.Contains(type);

    public static List<ChildSkillResultDto> Build(
        IEnumerable<RoadmapSkill> skills, IReadOnlyList<ScoredInteraction> scored,
        IReadOnlyList<VoiceRecord> voice, DateTime now)
    {
        var since = now.AddDays(-SkillReportPolicy.WindowDays);
        return skills.Select(skill => BuildOne(
            skill,
            scored.Where(item => item.At >= since && Matches(skill, item.Type, item.TargetAge)).ToList(),
            voice.Where(item => item.At >= since && Matches(skill, item.Type, item.TargetAge)).ToList())).ToList();
    }

    public static ChildSkillVoiceDto? VoiceStats(RoadmapSkill skill, IEnumerable<VoiceRecord> voice)
    {
        var records = voice.Where(item => Matches(skill, item.Type, item.TargetAge)).ToList();
        return records.Count == 0
            ? null
            : new ChildSkillVoiceDto
            {
                Recordings = records.Count,
                GoodWords = records.Sum(item => item.Good),
                RetryWords = records.Sum(item => item.Retry),
                SkippedWords = records.Sum(item => item.Skipped),
                TotalWords = records.Sum(item => item.Total)
            };
    }

    private static ChildSkillResultDto BuildOne(
        RoadmapSkill skill, IReadOnlyList<ScoredInteraction> scored, IReadOnlyList<VoiceRecord> voice)
    {
        var valid = scored.Where(item => item.Score != null).ToList();
        var dto = new ChildSkillResultDto
        {
            Code = skill.Code,
            Name = skill.Name,
            Domain = skill.Domain.ToString(),
            DomainName = RoadmapSkillCatalog.DomainName(skill.Domain),
            ScoringMode = skill.Mode.ToString(),
            ValidTurns = valid.Count,
            StoryCount = valid.Select(item => item.StoryId).Distinct().Count(),
            ParticipatedCount = scored.Count(item => item.Participated)
        };

        switch (skill.Mode)
        {
            case SkillScoringMode.C:
                dto.Voice = VoiceStats(skill, voice);
                dto.Label = dto.Voice == null ? SkillLabels.InsufficientData : SkillLabels.VoiceObservation;
                dto.Note = "Chỉ quan sát, không dùng để xếp hạng hay kết luận.";
                break;
            case SkillScoringMode.D:
                dto.Label = SkillLabels.ParticipationOnly;
                dto.Note = "Chỉ ghi nhận việc tham gia, không tính điểm.";
                break;
            default:
                if (valid.Count > 0)
                {
                    dto.ObservedScore = Math.Round(valid.Average(item => item.Score!.Value), 1);
                }

                if (valid.Count >= SkillReportPolicy.MinTurns && dto.StoryCount >= SkillReportPolicy.MinStories)
                {
                    dto.Score = dto.ObservedScore;
                    dto.Label = dto.Score >= SkillReportPolicy.GoodAt ? SkillLabels.Good
                        : dto.Score >= SkillReportPolicy.DevelopingAt ? SkillLabels.Developing
                        : SkillLabels.NeedsPractice;
                }
                else
                {
                    dto.Label = SkillLabels.InsufficientData;
                    dto.Note = $"Cần ít nhất {SkillReportPolicy.MinTurns} lượt từ {SkillReportPolicy.MinStories} truyện trong {SkillReportPolicy.WindowDays} ngày.";
                }

                break;
        }

        dto.LabelText = SkillLabels.Text(dto.Label);
        return dto;
    }
}
```

`IChildSkillReportService.cs`:
```csharp
namespace StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;

public interface IChildSkillReportService
{
    Task<ChildSkillProfileDto> GetSkillProfileAsync(
        int actorUserId, int childProfileId, CancellationToken cancellationToken = default);
}
```

`ChildSkillReportService.cs`:
```csharp
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;
using StoryPlatform.Application.Features.RoadmapTemplates;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.ChildRoadmaps.Services;

/// <summary>Hồ sơ kỹ năng, báo cáo đăng ký và đề xuất lộ trình cho phụ huynh (chỉ đọc).</summary>
public partial class ChildSkillReportService : IChildSkillReportService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IChildProfileAccessGuard _guard;
    private readonly IChildRoadmapEnrollmentService _enrollments;

    public ChildSkillReportService(
        IUnitOfWork unitOfWork, IChildProfileAccessGuard guard, IChildRoadmapEnrollmentService enrollments)
    {
        _unitOfWork = unitOfWork;
        _guard = guard;
        _enrollments = enrollments;
    }

    public async Task<ChildSkillProfileDto> GetSkillProfileAsync(
        int actorUserId, int childProfileId, CancellationToken cancellationToken = default)
    {
        await _guard.EnsureOwnerAsync(childProfileId, actorUserId, cancellationToken);
        var profile = new ChildSkillProfileDto
        {
            ChildProfileId = childProfileId,
            WindowDays = SkillReportPolicy.WindowDays
        };
        var age = await LoadAgeAsync(childProfileId, cancellationToken);
        if (age == null)
        {
            profile.Message = "Hồ sơ chưa có tuổi cụ thể nên chưa có hồ sơ kỹ năng.";
            return profile;
        }

        profile.Age = age;
        profile.Skills = await BuildProfileAsync(childProfileId, age.Value, cancellationToken);
        return profile;
    }

    private async Task<int?> LoadAgeAsync(int childProfileId, CancellationToken cancellationToken)
    {
        var child = await _unitOfWork.Repository<ChildProfile>().GetByIdAsync(childProfileId, cancellationToken);
        return child?.Age is >= RoadmapSkillCatalog.MinAge and <= RoadmapSkillCatalog.MaxAge ? child.Age : null;
    }

    private async Task<List<ChildSkillResultDto>> BuildProfileAsync(
        int childProfileId, int age, CancellationToken cancellationToken)
    {
        var scored = await ChildSkillScores.LoadAsync(_unitOfWork, childProfileId, cancellationToken);
        var voice = await ChildSkillScores.LoadVoiceAsync(_unitOfWork, childProfileId, cancellationToken);
        return SkillProfileBuilder.Build(RoadmapSkillCatalog.ForAge(age), scored, voice, DateTime.UtcNow);
    }
}
```

`DependencyInjection.cs` — sau dòng `IChildRoadmapEnrollmentService`:
```csharp
        services.AddScoped<IChildSkillReportService, ChildSkillReportService>();
```

`ChildRoadmapController.cs` — đổi constructor thành ba tham số và thêm action:
```csharp
    private readonly IChildSkillReportService _skillReportService;

    public ChildRoadmapController(
        IChildRoadmapService roadmapService, IChildRoadmapEnrollmentService enrollmentService,
        IChildSkillReportService skillReportService)
    {
        _roadmapService = roadmapService;
        _enrollmentService = enrollmentService;
        _skillReportService = skillReportService;
    }

    [HttpGet("{childProfileId:int}/skills")]
    public async Task<ActionResult<ApiResponse<ChildSkillProfileDto>>> GetSkills(
        int childProfileId, CancellationToken cancellationToken)
    {
        var result = await _skillReportService.GetSkillProfileAsync(GetCurrentUserId(), childProfileId, cancellationToken);
        return HandleResult(result, "Lấy hồ sơ kỹ năng của con thành công.");
    }
```
`endpoint-authorization.snapshot.json` — thêm (đặt trước `ChildRoadmapController.ListEnrollments#…`):
```json
  "ChildRoadmapController.GetSkills#GET {childProfileId:int}/skills": [
    "User"
  ],
```
`ChildRoadmapControllerTests` — danh sách action mong đợi thêm `"GetSkills"` (sau `"GetEnrollment"`, trước `"ListEnrollments"`) và đổi tên test cho đúng số action.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet build StoryPlatform.sln` rồi `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~SkillReportBuildersTests|FullyQualifiedName~ChildSkillReportServiceTests|FullyQualifiedName~ChildRoadmapControllerTests|FullyQualifiedName~Authorization"`
Expected: PASS. Nếu `Matrix_matches_snapshot` báo khác khóa thì chép đúng khóa từ thông báo "Actual".

---

### Task 4: Báo cáo một đăng ký (`GET …/enrollments/{id}/report`)

**Việc này làm gì (nói dễ hiểu):**
Phụ huynh mở một lộ trình của con và thấy: đã đọc bao nhiêu truyện, bao nhiêu lần con phải thử lại, và với từng kỹ năng của lộ trình thì điểm ở giai đoạn đầu (Làm quen) so với giai đoạn cuối (Vận dụng). Chỉ khi hai mốc đều có kết quả và độ khó tương đương mới ghi "tăng / giảm bao nhiêu điểm"; nếu mẫu còn ít thì ghi rõ "mẫu nhỏ, chỉ tham khảo"; thiếu dữ liệu thì chỉ hiện kết quả quan sát, không kết luận tiến bộ.

**Cần thêm / còn thiếu:**
- Đã có: `ChildRoadmapEnrollmentService.GetAsync` (2B, đã kiểm quyền và 404), `RoadmapSkillCatalog`, `reading_roadmap_skills`.
- Cần thêm: DTO báo cáo, `EnrollmentReportBuilder`, `GetEnrollmentReportAsync`, action `GetEnrollmentReport`.
- Còn thiếu / ngoài phạm vi: biểu đồ, thông báo.

**Files:**
- Modify: `…/ChildRoadmaps/DTOs/ChildSkillReportDtos.cs`
- Modify: `…/ChildRoadmaps/Services/SkillReportBuilders.cs`
- Modify: `…/ChildRoadmaps/Interfaces/IChildSkillReportService.cs`
- Create/Modify: `…/ChildRoadmaps/Services/ChildSkillReportService.cs` (thêm phương thức)
- Modify: `src/Core/StoryPlatform.Api/Controllers/ChildRoadmapController.cs`
- Modify: `tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json`, `tests/…/ChildRoadmaps/ChildRoadmapControllerTests.cs`
- Test: `tests/…/ChildRoadmaps/SkillReportBuildersTests.cs`, `tests/…/ChildRoadmaps/ChildSkillReportServiceTests.cs`

**Interfaces:**
- Consumes: Task 1–3; `ChildRoadmapEnrollmentDetailDto` (2B).
- Produces:
  - DTO: `ChildSkillComparisonDto { Status, Reason?, BeforeScore?, AfterScore?, BeforeTurns, AfterTurns, Delta?, SmallSample, Note? }`; `ChildEnrollmentSkillReportDto { Code, Name, ScoringMode, OverallScore?, OverallTurns, ParticipatedCount, Voice?, Comparison }`; `ChildEnrollmentReportDto { Enrollment (ChildRoadmapEnrollmentDetailDto), ValidInteractionCount, NeededRetryCount, Skills }`
  - `static ChildEnrollmentSkillReportDto EnrollmentReportBuilder.Build(RoadmapSkill skill, IReadOnlyList<ChildRoadmapItem> items, IReadOnlyList<ScoredInteraction> scored, IReadOnlyList<VoiceRecord> voice)`
  - `IChildSkillReportService.GetEnrollmentReportAsync(int actorUserId, int childProfileId, int enrollmentId, CancellationToken ct = default) : Task<ChildEnrollmentReportDto>`

- [ ] **Step 1: Write the failing tests**

Thêm vào `SkillReportBuildersTests`:
```csharp
    private static ChildRoadmapItem Step(int storyId, RoadmapPhase? phase) =>
        new() { StoryId = storyId, Phase = phase, Status = ChildRoadmapItemStatus.Completed };

    private static ChildEnrollmentSkillReportDto Report(
        string code, ChildRoadmapItem[] items, ScoredInteraction[] scored, VoiceRecord[]? voice = null) =>
        EnrollmentReportBuilder.Build(Skill(code), items, scored, voice ?? []);

    private static readonly ChildRoadmapItem[] ThreePhases =
    [
        new() { StoryId = 10, Phase = RoadmapPhase.Familiarize },
        new() { StoryId = 11, Phase = RoadmapPhase.Practice },
        new() { StoryId = 12, Phase = RoadmapPhase.Apply }
    ];

    [Fact]
    public void Comparison_BeforeAndAfterWithSimilarDifficulty_ReportsTheDeltaAsASmallSample()
    {
        ScoredInteraction[] scored =
        [
            Scored(1, ListeningInteractionType.InferenceQuestion, 8, 10, 50, level: 2),
            Scored(2, ListeningInteractionType.InferenceQuestion, 8, 11, 100, level: 3),
            Scored(3, ListeningInteractionType.InferenceQuestion, 8, 12, 100, level: 3)
        ];

        var report = Report("Inference", ThreePhases, scored);

        var comparison = report.Comparison;
        Assert.Equal(("Compared", null), (comparison.Status, comparison.Reason));
        Assert.Equal((50.0, 100.0, 50.0), (comparison.BeforeScore, comparison.AfterScore, comparison.Delta));
        Assert.Equal((1, 1, true), (comparison.BeforeTurns, comparison.AfterTurns, comparison.SmallSample));
        Assert.Equal("Mẫu nhỏ, chỉ tham khảo.", comparison.Note);
        Assert.Equal((83.3, 3), (report.OverallScore, report.OverallTurns));
    }

    [Fact]
    public void Comparison_WithFiveTurnsOnEachSide_IsNotASmallSample()
    {
        var items = new[]
        {
            Step(10, RoadmapPhase.Familiarize), Step(11, RoadmapPhase.Familiarize), Step(12, RoadmapPhase.Apply),
            Step(13, RoadmapPhase.Apply)
        };
        var scored = Enumerable.Range(1, 5).Select(index => Scored(
                index, ListeningInteractionType.InferenceQuestion, 8, index % 2 == 0 ? 10 : 11, 50))
            .Concat(Enumerable.Range(6, 5).Select(index => Scored(
                index, ListeningInteractionType.InferenceQuestion, 8, index % 2 == 0 ? 12 : 13, 100))).ToArray();

        var comparison = Report("Inference", items, scored).Comparison;

        Assert.Equal(("Compared", 50.0, false), (comparison.Status, comparison.Delta, comparison.SmallSample));
        Assert.Null(comparison.Note);
    }

    [Fact]
    public void Comparison_WithoutAResultInAPhase_IsNotComparableAndDrawsNoConclusion()
    {
        ScoredInteraction[] onlyAfter = [Scored(1, ListeningInteractionType.InferenceQuestion, 8, 12, 100)];
        ScoredInteraction[] onlyBefore = [Scored(1, ListeningInteractionType.InferenceQuestion, 8, 10, 100)];

        var noBefore = Report("Inference", ThreePhases, onlyAfter);
        var noAfter = Report("Inference", ThreePhases, onlyBefore);

        Assert.Equal(("NotComparable", "no_before", null), (noBefore.Comparison.Status, noBefore.Comparison.Reason, noBefore.Comparison.Delta));
        Assert.Equal(("NotComparable", "no_after"), (noAfter.Comparison.Status, noAfter.Comparison.Reason));
        Assert.Equal(100, noBefore.OverallScore);
    }

    [Fact]
    public void Comparison_WhenTheReadingLevelsDifferTooMuch_OrAreUnknown_IsNotComparable()
    {
        ScoredInteraction[] far =
        [
            Scored(1, ListeningInteractionType.InferenceQuestion, 8, 10, 50, level: 1),
            Scored(2, ListeningInteractionType.InferenceQuestion, 8, 12, 100, level: 4)
        ];
        ScoredInteraction[] unknown =
        [
            Scored(1, ListeningInteractionType.InferenceQuestion, 8, 10, 50, level: null),
            Scored(2, ListeningInteractionType.InferenceQuestion, 8, 12, 100, level: 2)
        ];

        Assert.Equal("difficulty_gap", Report("Inference", ThreePhases, far).Comparison.Reason);
        Assert.Equal("difficulty_unknown", Report("Inference", ThreePhases, unknown).Comparison.Reason);
    }

    [Fact]
    public void Comparison_ForVoiceAndParticipationSkills_IsNeverScored()
    {
        VoiceRecord[] voice = [new(ListeningInteractionType.AlternateReading, 8, 10, Now, 8, 1, 1, 10)];
        ScoredInteraction[] trial = [Scored(1, ListeningInteractionType.CharacterTrial, 9, 10, null)];

        var oral = Report("OralReading", ThreePhases, [], voice);
        var reasoning = Report("Reasoning", ThreePhases, trial);

        Assert.Equal(("NotComparable", "mode_not_scored"), (oral.Comparison.Status, oral.Comparison.Reason));
        Assert.Equal(10, oral.Voice!.TotalWords);
        Assert.Equal("mode_not_scored", reasoning.Comparison.Reason);
        Assert.Equal(1, reasoning.ParticipatedCount);
    }

    [Fact]
    public void Report_OnlyCountsTurnsOnTheEnrollmentsStories()
    {
        ScoredInteraction[] scored =
        [
            Scored(1, ListeningInteractionType.InferenceQuestion, 8, 10, 100),
            Scored(2, ListeningInteractionType.InferenceQuestion, 8, 99, 0)
        ];

        var report = Report("Inference", ThreePhases, scored);

        Assert.Equal((1, 100.0), (report.OverallTurns, report.OverallScore));
    }
```
(thêm `using StoryPlatform.Domain.Entities;` vào đầu file.)

Thêm vào `ChildSkillReportServiceTests`:
```csharp
    private ChildRoadmapEnrollment SeedEnrollment()
    {
        var roadmap = _h.AddTemplate(1, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Published, 10, 11, 12);
        roadmap.TargetAge = 8;
        roadmap.Domain = SkillDomain.Thinking;
        _h.RoadmapSkills.Add(new ReadingRoadmapSkill { Id = 1, ReadingRoadmapId = 1, SkillCode = "Inference" });
        foreach (var id in new[] { 10, 11, 12 }) _h.Stories.Single(story => story.Id == id).ReadingLevel = 2;
        var enrollment = _h.AddEnrollment(1, Child, 1, ChildRoadmapEnrollmentStatus.InProgress, DateTime.UtcNow.AddDays(-5));
        RoadmapPhase[] phases = [RoadmapPhase.Familiarize, RoadmapPhase.Practice, RoadmapPhase.Apply];
        for (var index = 0; index < 3; index++)
        {
            var item = _h.AddItem(index + 1, Child, 10 + index, ChildRoadmapItemStatus.Completed);
            item.EnrollmentId = 1;
            item.Phase = phases[index];
        }

        return enrollment;
    }

    [Fact]
    public async Task GetEnrollmentReport_ComparesTheFamiliarizeAndApplyPhases()
    {
        SeedEnrollment();
        _h.AddInteraction(1, 10, ListeningInteractionType.InferenceQuestion, 8);
        _h.AddInteraction(2, 12, ListeningInteractionType.InferenceQuestion, 8);
        _h.AddAttempt(1, Child, 1, false, minutes: 0);
        _h.AddAttempt(2, Child, 1, true, minutes: 1);
        _h.AddAttempt(3, Child, 2, true, sessionId: 2);

        var report = await _sut.GetEnrollmentReportAsync(Owner, Child, 1);

        Assert.Equal("InProgress", report.Enrollment.Status);
        Assert.Equal((3, 3), (report.Enrollment.TotalCount, report.Enrollment.CompletedCount));
        Assert.Equal((2, 1), (report.ValidInteractionCount, report.NeededRetryCount));
        var skill = Assert.Single(report.Skills);
        Assert.Equal(("Inference", "A"), (skill.Code, skill.ScoringMode));
        Assert.Equal(("Compared", 50.0, 100.0, 50.0, true),
            (skill.Comparison.Status, skill.Comparison.BeforeScore, skill.Comparison.AfterScore, skill.Comparison.Delta, skill.Comparison.SmallSample));
    }

    [Fact]
    public async Task GetEnrollmentReport_WithoutAnyTurns_DrawsNoConclusion()
    {
        SeedEnrollment();

        var report = await _sut.GetEnrollmentReportAsync(Owner, Child, 1);

        Assert.Equal((0, 0), (report.ValidInteractionCount, report.NeededRetryCount));
        Assert.Equal(("NotComparable", "no_before"), (report.Skills[0].Comparison.Status, report.Skills[0].Comparison.Reason));
    }

    [Fact]
    public async Task GetEnrollmentReport_RejectsOtherOwnersAndOtherChildrensEnrollments()
    {
        SeedEnrollment();
        _h.AddEnrollment(9, ChildRoadmapHarness.OtherChild, 1);

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.GetEnrollmentReportAsync(Stranger, Child, 1));
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetEnrollmentReportAsync(Owner, Child, 9));
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetEnrollmentReportAsync(Owner, Child, 999));
    }
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~SkillReportBuildersTests|FullyQualifiedName~ChildSkillReportServiceTests"`
Expected: FAIL — build error, `EnrollmentReportBuilder` / `GetEnrollmentReportAsync` không tồn tại.

- [ ] **Step 3: Write minimal implementation**

`ChildSkillReportDtos.cs` — thêm:
```csharp
public class ChildSkillComparisonDto
{
    /// <summary>"Compared" hoặc "NotComparable".</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>no_before, no_after, difficulty_gap, difficulty_unknown, mode_not_scored.</summary>
    public string? Reason { get; set; }
    public double? BeforeScore { get; set; }
    public double? AfterScore { get; set; }
    public int BeforeTurns { get; set; }
    public int AfterTurns { get; set; }
    public double? Delta { get; set; }

    /// <summary>Một mốc dưới 5 lượt: chỉ tham khảo.</summary>
    public bool SmallSample { get; set; }
    public string? Note { get; set; }
}

public class ChildEnrollmentSkillReportDto
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ScoringMode { get; set; } = string.Empty;
    public double? OverallScore { get; set; }
    public int OverallTurns { get; set; }
    public int ParticipatedCount { get; set; }
    public ChildSkillVoiceDto? Voice { get; set; }
    public ChildSkillComparisonDto Comparison { get; set; } = new();
}

public class ChildEnrollmentReportDto
{
    public ChildRoadmapEnrollmentDetailDto Enrollment { get; set; } = new();

    /// <summary>Số lượt có điểm trên các truyện của đăng ký (đúng tuổi của bộ).</summary>
    public int ValidInteractionCount { get; set; }

    /// <summary>Số lượt có điểm dưới 100 (phải thử lại hoặc lộ đáp án).</summary>
    public int NeededRetryCount { get; set; }
    public List<ChildEnrollmentSkillReportDto> Skills { get; set; } = new();
}
```

`SkillReportBuilders.cs` — thêm (và `using StoryPlatform.Domain.Entities;`):
```csharp
/// <summary>Báo cáo một kỹ năng của một đăng ký lộ trình: tổng quan và so sánh trước / sau (spec 2026-11-30 mục 6).</summary>
public static class EnrollmentReportBuilder
{
    public static ChildEnrollmentSkillReportDto Build(
        RoadmapSkill skill, IReadOnlyList<ChildRoadmapItem> items,
        IReadOnlyList<ScoredInteraction> scored, IReadOnlyList<VoiceRecord> voice)
    {
        var storyIds = items.Select(item => item.StoryId).ToHashSet();
        var mine = scored.Where(item => storyIds.Contains(item.StoryId)
                                        && SkillProfileBuilder.Matches(skill, item.Type, item.TargetAge)).ToList();
        var valid = mine.Where(item => item.Score != null).ToList();
        var dto = new ChildEnrollmentSkillReportDto
        {
            Code = skill.Code,
            Name = skill.Name,
            ScoringMode = skill.Mode.ToString(),
            ParticipatedCount = mine.Count(item => item.Participated)
        };

        if (skill.Mode is SkillScoringMode.C or SkillScoringMode.D)
        {
            dto.Voice = skill.Mode == SkillScoringMode.C
                ? SkillProfileBuilder.VoiceStats(skill, voice.Where(item => storyIds.Contains(item.StoryId)))
                : null;
            dto.Comparison = NotComparable("mode_not_scored", "Kỹ năng này không chấm điểm nên không so sánh trước và sau.");
            return dto;
        }

        dto.OverallTurns = valid.Count;
        dto.OverallScore = valid.Count == 0 ? null : Math.Round(valid.Average(item => item.Score!.Value), 1);
        dto.Comparison = Compare(
            valid.Where(item => StoriesOf(items, RoadmapPhase.Familiarize).Contains(item.StoryId)).ToList(),
            valid.Where(item => StoriesOf(items, RoadmapPhase.Apply).Contains(item.StoryId)).ToList());
        return dto;
    }

    private static HashSet<int> StoriesOf(IReadOnlyList<ChildRoadmapItem> items, RoadmapPhase phase) =>
        items.Where(item => item.Phase == phase).Select(item => item.StoryId).ToHashSet();

    private static ChildSkillComparisonDto Compare(List<ScoredInteraction> before, List<ScoredInteraction> after)
    {
        if (before.Count == 0)
        {
            return NotComparable("no_before", "Chưa có kết quả ở giai đoạn Làm quen.", before.Count, after.Count);
        }

        if (after.Count == 0)
        {
            return NotComparable("no_after", "Chưa có kết quả ở giai đoạn Vận dụng.", before.Count, after.Count);
        }

        if (before.Concat(after).Any(item => item.ReadingLevel == null))
        {
            return NotComparable(
                "difficulty_unknown", "Thiếu mức độ khó của truyện nên không so sánh.", before.Count, after.Count);
        }

        var gap = Math.Abs(before.Average(item => item.ReadingLevel!.Value) - after.Average(item => item.ReadingLevel!.Value));
        if (gap > SkillReportPolicy.MaxReadingLevelGap)
        {
            return NotComparable(
                "difficulty_gap", "Độ khó hai giai đoạn chênh nhau nhiều nên không so sánh.", before.Count, after.Count);
        }

        var beforeScore = Math.Round(before.Average(item => item.Score!.Value), 1);
        var afterScore = Math.Round(after.Average(item => item.Score!.Value), 1);
        var small = before.Count < SkillReportPolicy.MinTurns || after.Count < SkillReportPolicy.MinTurns;
        return new ChildSkillComparisonDto
        {
            Status = "Compared",
            BeforeScore = beforeScore,
            AfterScore = afterScore,
            BeforeTurns = before.Count,
            AfterTurns = after.Count,
            Delta = Math.Round(afterScore - beforeScore, 1),
            SmallSample = small,
            Note = small ? "Mẫu nhỏ, chỉ tham khảo." : null
        };
    }

    private static ChildSkillComparisonDto NotComparable(string reason, string note, int before = 0, int after = 0) => new()
    {
        Status = "NotComparable", Reason = reason, Note = note, BeforeTurns = before, AfterTurns = after
    };
}
```

`IChildSkillReportService.cs` — thêm:
```csharp
    Task<ChildEnrollmentReportDto> GetEnrollmentReportAsync(
        int actorUserId, int childProfileId, int enrollmentId, CancellationToken cancellationToken = default);
```

`ChildSkillReportService.cs` — thêm (và `using StoryPlatform.Application.Features.RoadmapTemplates;`, `StoryPlatform.Domain.Enums;`):
```csharp
    public async Task<ChildEnrollmentReportDto> GetEnrollmentReportAsync(
        int actorUserId, int childProfileId, int enrollmentId, CancellationToken cancellationToken = default)
    {
        // GetAsync kiểm quyền chủ hồ sơ và trả 404 khi đăng ký không thuộc bé.
        var detail = await _enrollments.GetAsync(actorUserId, childProfileId, enrollmentId, cancellationToken);
        var report = new ChildEnrollmentReportDto { Enrollment = detail };

        var roadmap = await _unitOfWork.Repository<ReadingRoadmap>().GetByIdAsync(detail.RoadmapId, cancellationToken);
        if (roadmap?.TargetAge == null)
        {
            return report;
        }

        var items = (await _unitOfWork.Repository<ChildRoadmapItem>().FindAsync(
            item => item.EnrollmentId == enrollmentId && !item.IsDeleted, cancellationToken: cancellationToken)).ToList();
        var codes = (await _unitOfWork.Repository<ReadingRoadmapSkill>().FindAsync(
                skill => skill.ReadingRoadmapId == detail.RoadmapId && !skill.IsDeleted, cancellationToken: cancellationToken))
            .Select(skill => skill.SkillCode).ToHashSet();
        // Theo thứ tự danh mục; mã không còn trong danh mục hoặc khác tuổi của bộ bị bỏ.
        var skills = RoadmapSkillCatalog.All
            .Where(skill => codes.Contains(skill.Code) && skill.Age == roadmap.TargetAge).ToList();

        var scored = await ChildSkillScores.LoadAsync(_unitOfWork, childProfileId, cancellationToken);
        var voice = await ChildSkillScores.LoadVoiceAsync(_unitOfWork, childProfileId, cancellationToken);
        report.Skills = skills.Select(skill => EnrollmentReportBuilder.Build(skill, items, scored, voice)).ToList();

        var storyIds = items.Select(item => item.StoryId).ToHashSet();
        var counted = scored.Where(item => item.Score != null && item.TargetAge == roadmap.TargetAge
                                           && storyIds.Contains(item.StoryId)).ToList();
        report.ValidInteractionCount = counted.Count;
        report.NeededRetryCount = counted.Count(item => item.Score < 100);
        return report;
    }
```

`ChildRoadmapController.cs` — thêm:
```csharp
    [HttpGet("{childProfileId:int}/enrollments/{enrollmentId:int}/report")]
    public async Task<ActionResult<ApiResponse<ChildEnrollmentReportDto>>> GetEnrollmentReport(
        int childProfileId, int enrollmentId, CancellationToken cancellationToken)
    {
        var result = await _skillReportService.GetEnrollmentReportAsync(
            GetCurrentUserId(), childProfileId, enrollmentId, cancellationToken);
        return HandleResult(result, "Lấy báo cáo lộ trình của con thành công.");
    }
```
`endpoint-authorization.snapshot.json` — thêm sau khóa `ChildRoadmapController.GetEnrollment#…`:
```json
  "ChildRoadmapController.GetEnrollmentReport#GET {childProfileId:int}/enrollments/{enrollmentId:int}/report": [
    "User"
  ],
```
`ChildRoadmapControllerTests` — thêm `"GetEnrollmentReport"` vào danh sách (sau `"GetEnrollment"`).

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet build StoryPlatform.sln` rồi `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~SkillReportBuildersTests|FullyQualifiedName~ChildSkillReportServiceTests|FullyQualifiedName~ChildRoadmapControllerTests|FullyQualifiedName~Authorization"`
Expected: PASS. Ca `GetEnrollmentReport_ComparesTheFamiliarizeAndApplyPhases` mong `ValidInteractionCount = 2`, `NeededRetryCount = 1` (tương tác 1 được 50, tương tác 2 được 100); `OverallScore` của kỹ năng là 75.

---

### Task 5: Đề xuất lộ trình (`GET …/recommendations`)

**Việc này làm gì (nói dễ hiểu):**
Gợi ý cho phụ huynh nên cho con học lộ trình mẫu nào tiếp theo. Nếu con có kỹ năng "cần ưu tiên rèn luyện" (dưới 60 điểm, đủ dữ liệu) thì ưu tiên các lộ trình đúng tuổi rèn đúng kỹ năng đó; nếu chưa đủ dữ liệu hoặc không có lộ trình khớp thì chỉ liệt kê lộ trình theo tuổi để phụ huynh tự chọn và không kết luận con yếu ở đâu. Hệ thống chỉ gợi ý, không tự đổi lộ trình đang học.

**Cần thêm / còn thiếu:**
- Đã có: `ReadingRoadmap` (2A), `ChildRoadmapEnrollment` (2B), `LearningProfile.ReadingLevel`, hồ sơ kỹ năng (Task 3).
- Cần thêm: DTO đề xuất, `GetRecommendationsAsync`, action `GetRecommendations`.
- Còn thiếu / ngoài phạm vi: gợi ý truyện lẻ, thông báo, tự gán lộ trình, lời mời cho bé (giai đoạn 4).

**Files:**
- Modify: `…/ChildRoadmaps/DTOs/ChildSkillReportDtos.cs`
- Modify: `…/ChildRoadmaps/Interfaces/IChildSkillReportService.cs`
- Modify: `…/ChildRoadmaps/Services/ChildSkillReportService.cs`
- Modify: `src/Core/StoryPlatform.Api/Controllers/ChildRoadmapController.cs`
- Modify: `tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json`, `tests/…/ChildRoadmaps/ChildRoadmapControllerTests.cs`
- Test: `tests/…/ChildRoadmaps/ChildSkillReportServiceTests.cs`

**Interfaces:**
- Consumes: Task 3; `LearningProfile` (có `ChildProfileId`, `ReadingLevel`).
- Produces:
  - DTO: `RoadmapRecommendationDto { RoadmapId, Name, TargetAge?, Domain?, Skills, OutcomeGoal?, StoryCount, TotalDays, MatchedSkillCodes, CompletedBefore, Reason? }`; `ChildRoadmapRecommendationsDto { ChildProfileId, Age?, Mode, Message?, WeakSkills, Roadmaps }`; `mode` ∈ `NoAge`, `Targeted`, `NoMatch`, `NoWeakSkill`, `NoData`.
  - `IChildSkillReportService.GetRecommendationsAsync(int actorUserId, int childProfileId, CancellationToken ct = default) : Task<ChildRoadmapRecommendationsDto>`

- [ ] **Step 1: Write the failing tests** — thêm vào `ChildSkillReportServiceTests`:

```csharp
    /// <summary>Bộ Published cho tuổi 8: kỹ năng và (tùy chọn) khoảng reading level.</summary>
    private ReadingRoadmap Template(int id, int age, string[] skills, int levelMin = 1, int levelMax = 5, int daysAgo = 3)
    {
        var roadmap = _h.AddTemplate(id, age <= 8 ? AgeBand.Age_6_8 : AgeBand.Age_9_10, 5,
            RoadmapTemplateStatus.Published, 10, 11);
        roadmap.TargetAge = age;
        roadmap.Domain = SkillDomain.Thinking;
        roadmap.OutcomeGoal = $"Mục tiêu {id}";
        roadmap.ReadingLevelMin = levelMin;
        roadmap.ReadingLevelMax = levelMax;
        roadmap.PublishedAt = DateTime.UtcNow.AddDays(-daysAgo);
        foreach (var code in skills)
        {
            _h.RoadmapSkills.Add(new ReadingRoadmapSkill
                { Id = _h.RoadmapSkills.Count + 1, ReadingRoadmapId = id, SkillCode = code });
        }

        return roadmap;
    }

    /// <summary>Tuổi 8, kỹ năng Suy luận có đủ dữ liệu với điểm thấp (dưới 60).</summary>
    private void MakeInferenceWeak()
    {
        SetAge(8);
        for (var index = 1; index <= 5; index++)
        {
            _h.AddInteraction(index, index % 2 == 0 ? 10 : 11, ListeningInteractionType.InferenceQuestion, 8);
            _h.AddAttempt(index, Child, index, false, minutes: 0);
            _h.AddAttempt(100 + index, Child, index, false, minutes: 1);
        }
    }

    [Fact]
    public async Task Recommendations_WithAWeakSkill_RanksTemplatesByTheWeakSkillsTheyCover()
    {
        MakeInferenceWeak();
        _h.AddLearning(Child, readingLevel: 2);
        Template(1, 8, ["Inference"], daysAgo: 10);
        Template(2, 8, ["Inference", "CauseEffect"], daysAgo: 5);
        Template(3, 8, ["MainIdea"]);
        Template(4, 7, ["Inference"]);

        var result = await _sut.GetRecommendationsAsync(Owner, Child);

        Assert.Equal(("Targeted", 8), (result.Mode, result.Age));
        Assert.Equal(["Inference"], result.WeakSkills.Select(skill => skill.Code));
        Assert.Equal([2, 1], result.Roadmaps.Select(roadmap => roadmap.RoadmapId));
        Assert.Equal(["Inference"], result.Roadmaps[0].MatchedSkillCodes);
        Assert.Equal("Bao phủ kỹ năng cần ưu tiên: Suy luận", result.Roadmaps[0].Reason);
        Assert.Equal("Mục tiêu 2", result.Roadmaps[0].OutcomeGoal);
    }

    [Fact]
    public async Task Recommendations_PreferTheReadingLevelFitAndUnfinishedTemplates()
    {
        MakeInferenceWeak();
        _h.AddLearning(Child, readingLevel: 2);
        Template(1, 8, ["Inference"], levelMin: 4, levelMax: 5, daysAgo: 1);
        Template(2, 8, ["Inference"], levelMin: 1, levelMax: 3, daysAgo: 20);
        Template(3, 8, ["Inference"], levelMin: 1, levelMax: 3, daysAgo: 10);
        _h.AddEnrollment(1, Child, 3, ChildRoadmapEnrollmentStatus.Completed);

        var result = await _sut.GetRecommendationsAsync(Owner, Child);

        Assert.Equal([2, 3, 1], result.Roadmaps.Select(roadmap => roadmap.RoadmapId));
        Assert.True(result.Roadmaps.Single(roadmap => roadmap.RoadmapId == 3).CompletedBefore);
    }

    [Fact]
    public async Task Recommendations_NeverOfferATemplateTheChildIsAlreadyEnrolledIn()
    {
        MakeInferenceWeak();
        Template(1, 8, ["Inference"]);
        Template(2, 8, ["Inference"]);
        _h.AddEnrollment(1, Child, 1, ChildRoadmapEnrollmentStatus.InProgress);

        var result = await _sut.GetRecommendationsAsync(Owner, Child);

        Assert.Equal([2], result.Roadmaps.Select(roadmap => roadmap.RoadmapId));
    }

    [Fact]
    public async Task Recommendations_WhenNoTemplateCoversTheWeakSkill_ListsByAgeWithoutRanking()
    {
        MakeInferenceWeak();
        Template(1, 8, ["MainIdea"], daysAgo: 9);
        Template(2, 8, ["CauseEffect"], daysAgo: 2);

        var result = await _sut.GetRecommendationsAsync(Owner, Child);

        Assert.Equal("NoMatch", result.Mode);
        Assert.Equal([2, 1], result.Roadmaps.Select(roadmap => roadmap.RoadmapId));
        Assert.Empty(result.Roadmaps[0].MatchedSkillCodes);
        Assert.NotNull(result.Message);
    }

    [Fact]
    public async Task Recommendations_ForAChildWithoutEnoughData_JustListTemplatesByAge()
    {
        SetAge(8);
        Template(1, 8, ["Inference"]);
        Template(2, 9, ["Inconsistency"]);

        var result = await _sut.GetRecommendationsAsync(Owner, Child);

        Assert.Equal("NoData", result.Mode);
        Assert.Empty(result.WeakSkills);
        Assert.Equal([1], result.Roadmaps.Select(roadmap => roadmap.RoadmapId));
    }

    [Fact]
    public async Task Recommendations_WhenNoSkillIsWeak_ReportsNoWeakSkill()
    {
        SetAge(8);
        AddInferenceTurns(5);
        Template(1, 8, ["CauseEffect"]);

        var result = await _sut.GetRecommendationsAsync(Owner, Child);

        Assert.Equal("NoWeakSkill", result.Mode);
        Assert.Equal([1], result.Roadmaps.Select(roadmap => roadmap.RoadmapId));
    }

    [Fact]
    public async Task Recommendations_VoiceAndParticipationSkillsAreNeverTreatedAsWeak()
    {
        SetAge(9);
        _h.AddInteraction(1, 10, ListeningInteractionType.CharacterTrial, 9);
        _h.AddAttempt(1, Child, 1, null);
        Template(1, 9, ["Reasoning"]);

        var result = await _sut.GetRecommendationsAsync(Owner, Child);

        Assert.Equal("NoData", result.Mode);
        Assert.Empty(result.WeakSkills);
    }

    [Fact]
    public async Task Recommendations_AChildWithoutAnAge_GetsNothing_AndOnlyTheOwnerCanRead()
    {
        SetAge(null);

        var result = await _sut.GetRecommendationsAsync(Owner, Child);

        Assert.Equal("NoAge", result.Mode);
        Assert.Empty(result.Roadmaps);
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.GetRecommendationsAsync(Stranger, Child));
    }
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ChildSkillReportServiceTests"`
Expected: FAIL — build error, `GetRecommendationsAsync` không tồn tại.

- [ ] **Step 3: Write minimal implementation**

`ChildSkillReportDtos.cs` — thêm:
```csharp
public class RoadmapRecommendationDto
{
    public int RoadmapId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int? TargetAge { get; set; }
    public RoadmapDomainDto? Domain { get; set; }
    public List<RoadmapSkillDto> Skills { get; set; } = new();
    public string? OutcomeGoal { get; set; }
    public int StoryCount { get; set; }
    public int TotalDays { get; set; }

    /// <summary>Mã các kỹ năng cần ưu tiên mà bộ này rèn.</summary>
    public List<string> MatchedSkillCodes { get; set; } = new();
    public bool CompletedBefore { get; set; }
    public string? Reason { get; set; }
}

public class ChildRoadmapRecommendationsDto
{
    public int ChildProfileId { get; set; }
    public int? Age { get; set; }

    /// <summary>NoAge, Targeted, NoMatch, NoWeakSkill hoặc NoData.</summary>
    public string Mode { get; set; } = string.Empty;
    public string? Message { get; set; }
    public List<ChildSkillResultDto> WeakSkills { get; set; } = new();
    public List<RoadmapRecommendationDto> Roadmaps { get; set; } = new();
}
```

`IChildSkillReportService.cs` — thêm:
```csharp
    Task<ChildRoadmapRecommendationsDto> GetRecommendationsAsync(
        int actorUserId, int childProfileId, CancellationToken cancellationToken = default);
```

`ChildSkillReportService.cs` — thêm (và `using StoryPlatform.Application.Features.RoadmapTemplates.DTOs;`):
```csharp
    public async Task<ChildRoadmapRecommendationsDto> GetRecommendationsAsync(
        int actorUserId, int childProfileId, CancellationToken cancellationToken = default)
    {
        await _guard.EnsureOwnerAsync(childProfileId, actorUserId, cancellationToken);
        var result = new ChildRoadmapRecommendationsDto { ChildProfileId = childProfileId };
        var age = await LoadAgeAsync(childProfileId, cancellationToken);
        if (age == null)
        {
            result.Mode = "NoAge";
            result.Message = "Hồ sơ chưa có tuổi cụ thể nên chưa gợi ý được lộ trình.";
            return result;
        }

        result.Age = age;
        var profile = await BuildProfileAsync(childProfileId, age.Value, cancellationToken);
        var scoredSkills = profile.Where(skill => skill.ScoringMode is "A" or "B").ToList();
        result.WeakSkills = scoredSkills.Where(skill => skill.Label == SkillLabels.NeedsPractice).ToList();
        var anyData = scoredSkills.Any(skill => skill.Label != SkillLabels.InsufficientData);

        var enrollments = await _unitOfWork.Repository<ChildRoadmapEnrollment>().FindAsync(
            enrollment => enrollment.ChildProfileId == childProfileId && !enrollment.IsDeleted, cancellationToken: cancellationToken);
        var openIds = enrollments.Where(enrollment => enrollment.Status is ChildRoadmapEnrollmentStatus.NotStarted
            or ChildRoadmapEnrollmentStatus.InProgress).Select(enrollment => enrollment.ReadingRoadmapId).ToHashSet();
        var completedIds = enrollments.Where(enrollment => enrollment.Status == ChildRoadmapEnrollmentStatus.Completed)
            .Select(enrollment => enrollment.ReadingRoadmapId).ToHashSet();
        var candidates = await LoadCandidatesAsync(age.Value, openIds, completedIds, cancellationToken);

        if (result.WeakSkills.Count > 0)
        {
            var weakCodes = result.WeakSkills.Select(skill => skill.Code).ToHashSet();
            foreach (var candidate in candidates)
            {
                candidate.MatchedSkillCodes = candidate.Skills.Select(skill => skill.Code).Where(weakCodes.Contains).ToList();
                candidate.Reason = candidate.MatchedSkillCodes.Count == 0 ? null
                    : "Bao phủ kỹ năng cần ưu tiên: "
                      + string.Join(", ", result.WeakSkills.Where(skill => candidate.MatchedSkillCodes.Contains(skill.Code))
                          .Select(skill => skill.Name));
            }

            var childLevel = (await _unitOfWork.Repository<LearningProfile>().FirstOrDefaultAsync(
                learning => learning.ChildProfileId == childProfileId && !learning.IsDeleted,
                cancellationToken: cancellationToken))?.ReadingLevel;
            var targeted = candidates.Where(candidate => candidate.MatchedSkillCodes.Count > 0)
                .OrderByDescending(candidate => candidate.MatchedSkillCodes.Count)
                .ThenBy(candidate => LevelFits(candidate, childLevel) ? 0 : 1)
                .ThenBy(candidate => candidate.CompletedBefore ? 1 : 0)
                .ThenByDescending(candidate => candidate.PublishedAt)
                .ThenBy(candidate => candidate.RoadmapId).ToList();
            if (targeted.Count > 0)
            {
                result.Mode = "Targeted";
                result.Message = "Gợi ý theo kỹ năng cần ưu tiên rèn luyện.";
                result.Roadmaps = targeted.Select(candidate => candidate.ToDto()).ToList();
                return result;
            }

            result.Mode = "NoMatch";
            result.Message = "Chưa có lộ trình công khai phù hợp với kỹ năng cần ưu tiên; ba mẹ có thể chọn từ danh sách theo tuổi.";
        }
        else if (anyData)
        {
            result.Mode = "NoWeakSkill";
            result.Message = "Con chưa có kỹ năng nào cần ưu tiên; ba mẹ chọn lộ trình theo sở thích của con.";
        }
        else
        {
            result.Mode = "NoData";
            result.Message = "Chưa đủ dữ liệu để biết kỹ năng cần ưu tiên; ba mẹ chọn lộ trình theo tuổi của con.";
        }

        result.Roadmaps = candidates.OrderByDescending(candidate => candidate.PublishedAt)
            .ThenBy(candidate => candidate.RoadmapId).Select(candidate => candidate.ToDto()).ToList();
        return result;
    }

    private static bool LevelFits(Candidate candidate, int? childLevel) =>
        childLevel is int level && level >= candidate.LevelMin && level <= candidate.LevelMax;

    private sealed class Candidate : RoadmapRecommendationDto
    {
        public DateTime? PublishedAt { get; set; }
        public int LevelMin { get; set; }
        public int LevelMax { get; set; }

        public RoadmapRecommendationDto ToDto() => this;
    }

    private async Task<List<Candidate>> LoadCandidatesAsync(
        int age, HashSet<int> openIds, HashSet<int> completedIds, CancellationToken cancellationToken)
    {
        var roadmaps = (await _unitOfWork.Repository<ReadingRoadmap>().FindAsync(
                roadmap => !roadmap.IsDeleted && roadmap.Status == RoadmapTemplateStatus.Published
                           && roadmap.ArchivedAt == null && roadmap.TargetAge == age,
                cancellationToken: cancellationToken))
            .Where(roadmap => !openIds.Contains(roadmap.Id)).ToList();
        var ids = roadmaps.Select(roadmap => roadmap.Id).ToList();
        var skillRows = await _unitOfWork.Repository<ReadingRoadmapSkill>().FindAsync(
            skill => ids.Contains(skill.ReadingRoadmapId) && !skill.IsDeleted, cancellationToken: cancellationToken);
        var itemRows = await _unitOfWork.Repository<ReadingRoadmapItem>().FindAsync(
            item => ids.Contains(item.ReadingRoadmapId) && !item.IsDeleted, cancellationToken: cancellationToken);

        return roadmaps.Select(roadmap =>
        {
            var items = itemRows.Where(item => item.ReadingRoadmapId == roadmap.Id).ToList();
            return new Candidate
            {
                RoadmapId = roadmap.Id,
                Name = roadmap.Name,
                TargetAge = roadmap.TargetAge,
                Domain = RoadmapSkillDtos.DomainOrNull(roadmap.Domain),
                Skills = RoadmapSkillDtos.ForCodes(
                    skillRows.Where(skill => skill.ReadingRoadmapId == roadmap.Id).Select(skill => skill.SkillCode)),
                OutcomeGoal = roadmap.OutcomeGoal,
                StoryCount = items.Count,
                TotalDays = items.Sum(item => item.Days ?? roadmap.DefaultDaysPerStory),
                CompletedBefore = completedIds.Contains(roadmap.Id),
                PublishedAt = roadmap.PublishedAt,
                LevelMin = roadmap.ReadingLevelMin,
                LevelMax = roadmap.ReadingLevelMax
            };
        }).ToList();
    }
```
Lưu ý: `Candidate` kế thừa `RoadmapRecommendationDto` nên khi trả về JSON sẽ lộ thêm `PublishedAt`, `LevelMin`, `LevelMax` — tránh bằng cách trong `ToDto()` tạo bản sao thuần:
```csharp
        public RoadmapRecommendationDto ToDto() => new()
        {
            RoadmapId = RoadmapId, Name = Name, TargetAge = TargetAge, Domain = Domain, Skills = Skills,
            OutcomeGoal = OutcomeGoal, StoryCount = StoryCount, TotalDays = TotalDays,
            MatchedSkillCodes = MatchedSkillCodes, CompletedBefore = CompletedBefore, Reason = Reason
        };
```
(dùng khối này thay cho `ToDto() => this`.) Thêm `using StoryPlatform.Domain.Enums;` cho `RoadmapTemplateStatus`, `ChildRoadmapEnrollmentStatus`.

`ChildRoadmapController.cs` — thêm:
```csharp
    [HttpGet("{childProfileId:int}/recommendations")]
    public async Task<ActionResult<ApiResponse<ChildRoadmapRecommendationsDto>>> GetRecommendations(
        int childProfileId, CancellationToken cancellationToken)
    {
        var result = await _skillReportService.GetRecommendationsAsync(GetCurrentUserId(), childProfileId, cancellationToken);
        return HandleResult(result, "Lấy gợi ý lộ trình cho con thành công.");
    }
```
`endpoint-authorization.snapshot.json` — thêm sau khóa `…GetEnrollmentReport#…`:
```json
  "ChildRoadmapController.GetRecommendations#GET {childProfileId:int}/recommendations": [
    "User"
  ],
```
`ChildRoadmapControllerTests` — thêm `"GetRecommendations"` vào danh sách (sau `"GetEnrollmentReport"`, trước `"GetSkills"`).

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet build StoryPlatform.sln` rồi `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ChildSkillReportServiceTests|FullyQualifiedName~ChildRoadmapControllerTests|FullyQualifiedName~Authorization"`
Expected: PASS. Ca xếp hạng: trong `Recommendations_PreferTheReadingLevelFit…`, bộ 2 và 3 vừa reading level (2 nằm trong 1–3), bộ 1 không vừa; bộ 3 đã hoàn thành trước nên xếp sau bộ 2; thứ tự mong đợi `[2, 3, 1]`.

---

### Task 6: Tài liệu test API, build và test toàn bộ

**Việc này làm gì (nói dễ hiểu):**
Viết trang hướng dẫn test ba API mới theo template của dự án, kèm kịch bản SQL tạo sẵn vài lần trả lời mẫu (vì dữ liệu seed chưa có lần trả lời nào), rồi build và chạy toàn bộ test để chắc không làm hỏng chỗ khác.

**Cần thêm / còn thiếu:**
- Đã có: `docs/api/_template-api-test-guide.html`, tài khoản seed (`parent_demo1` Id 2 với Bé An Id 1 / Bé Bình Id 2; `parent_demo2` Id 3 với Bé Chi Id 3).
- Cần thêm: `docs/api/bao-cao-ky-nang-api-test-guide.html`.
- Còn thiếu / ngoài phạm vi: frontend.

**Files:**
- Create: `docs/api/bao-cao-ky-nang-api-test-guide.html` (copy từ template)

- [ ] **Step 1: Copy the template and rename storage keys**

Run (Bash): `cp docs/api/_template-api-test-guide.html docs/api/bao-cao-ky-nang-api-test-guide.html && sed -i 's/TEMPLATE-guide-vars/bao-cao-ky-nang-guide-vars/g; s/TEMPLATE-guide-checks/bao-cao-ky-nang-guide-checks/g' docs/api/bao-cao-ky-nang-api-test-guide.html`

- [ ] **Step 2: Fill the data section only** (CLAUDE.md mục 13; **mỗi bước `STEPS[]` phải có `id`, `title`, `desc`, `flow` (mảng), `apis`** — thiếu `flow` làm trang không hiển thị)

- `#chung`: tài khoản và id như bảng trên; cách đọc nhãn; **hai kịch bản SQL** nằm ở bước "Chuẩn bị dữ liệu" (dùng id lớn để không đụng seed):
  - Với Bé An (Id 1, đặt `Age = 8` bằng `UPDATE child_profiles SET "Age" = 8 WHERE "Id" = 1`), cần 5 tương tác tuổi 8 loại `InferenceQuestion` trên 2 truyện có phiên bản hiện tại; chèn `listening_interactions` (Id 9001–9005, `StoryVersionId` của hai truyện Creator đã công khai, `Type` `InferenceQuestion`, `TargetAge` 8, `StorySceneId` một cảnh có thật), `reading_sessions` tương ứng và `listening_interaction_attempts` (Id 9001–9007): ba tương tác đúng ngay lần đầu, hai tương tác sai rồi đúng, một tương tác sai hai lần. Ghi rõ điểm kỳ vọng: (100 + 100 + 100 + 50 + 50) / 5 = 80 → `Good`; thêm lượt sai hai lần (0) thì thành (100 + 100 + 100 + 50 + 50 + 0) / 6 ≈ 66,7 → `Developing`.
  - Câu lệnh dọn: `DELETE FROM listening_interaction_attempts WHERE "Id" BETWEEN 9001 AND 9099;` rồi tương tác và phiên mẫu.
  - Phải kiểm id phiên bản / cảnh / truyện thật trong DB vừa seed (ví dụ truyện Creator 13, 14 và `story_versions` / `story_scenes` của chúng) trước khi điền vào câu SQL; ghi rõ nếu thiếu cảnh thì tạo thêm `story_scenes` mẫu.
- Bước "Hồ sơ kỹ năng": `GET /api/v1/ChildRoadmap/{childId}/skills` — trước khi chèn dữ liệu: Bé An tuổi 6 theo seed → `skills` là 5 kỹ năng tuổi 6 đều `InsufficientData` (riêng `Pronunciation` mode C, `Prediction` mode D); sau SQL: `Inference` `Good` 80 (5 lượt, 2 truyện); Bé chưa có tuổi (đặt `Age = NULL`) → `skills = []`, `message` đúng nguyên văn; người lạ → 403; không token → 401.
- Bước "Báo cáo đăng ký": `GET …/enrollments/{id}/report` với đăng ký 2 của Bé Chi (parent_demo2): truyện bộ 5 không có tương tác nên `validInteractionCount 0`, `skills[0].comparison.status "NotComparable"`, `reason "no_before"` (hoặc `no_after`) — ghi theo kết quả thật khi chạy; đăng ký của bé khác trong URL → 404; người lạ → 403.
- Bước "Đề xuất": `GET …/recommendations` cho Bé An: trước SQL `mode "NoData"` (nếu bộ công khai tuổi 6 không có thì `roadmaps = []`); sau SQL làm kỹ năng yếu: `mode "Targeted"` hoặc `"NoMatch"` tùy bộ công khai đúng tuổi 8 (seed chỉ có bộ 1 và 5 Published, tuổi 7 và 9, nên với tuổi 8 mong đợi `"NoMatch"` và `roadmaps = []`) — ghi rõ lý do; bé chưa có tuổi → `mode "NoAge"`; người lạ → 403.
- Điền kết quả thật sau khi chạy API; đối chiếu lại các mã HTTP và thông báo với code.

- [ ] **Step 3: Verify in the browser**

Mở file trong Browser pane: **kiểm tra có đủ các section, API và test case** (không chỉ "không lỗi console"), vài request JSON dựng đúng tài khoản / URL.

- [ ] **Step 4: Full build and test**

Run: `dotnet build StoryPlatform.sln`
Expected: Build succeeded, 0 error.
Run: `dotnet test StoryPlatform.sln`
Expected: toàn bộ PASS (đặc biệt `EndpointAuthorizationMatrixTests`, `ChildRoadmapControllerTests`, các test migration).

- [ ] **Step 5: Verify the working tree**

Run: `git status` và `git diff --stat`
Expected: chỉ các file trong plan này thay đổi; không có migration hay file seed mới.
