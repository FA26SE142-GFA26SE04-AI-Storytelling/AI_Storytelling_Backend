using Xunit;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.UnitTests.Features.Moderation;

public sealed class ModerationFindingServiceTests
{
    private readonly PublicStoryReviewHarness _h = new();
    private ModerationFindingService Sut => new(_h.UnitOfWork.Object);
    private Story Story => _h.Stories[0];
    private StoryVersion Version => _h.Versions[0];

    private static ChangeRequestPartDto Part(string type, int? id = null, string note = "Cần sửa", string? quote = null) =>
        new() { PartType = type, PartId = id, Note = note, Quote = quote };

    [Fact]
    public void FromChangeParts_MapsCoverToCoverPart()
    {
        var parts = StoryModerationParts.FromChangeParts(
        [
            new ChangeRequestPartDto { PartType = PublicReviewRequirements.CoverPart, Note = "Bìa tối" },
            new ChangeRequestPartDto { PartType = PublicReviewRequirements.SceneTextPart, PartId = 1, Note = "Sửa", Quote = "câu" }
        ]);

        Assert.Equal([StoryModerationParts.Content, StoryModerationParts.Cover], parts.OrderBy(StoryModerationParts.All.ToList().IndexOf).ToList());
    }

    [Fact]
    public async Task PrepareAsync_SceneTextWithQuote_SnapshotsSceneAndDerivesContent()
    {
        _h.AddScene(1, 3);
        _h.Scenes[0].SceneText = "Cá heo gọi  các bạn đến giúp.";

        var set = await Sut.PrepareAsync(Story, Version, [Part("scene_text", 1, quote: "gọi các bạn")], required: true);

        var finding = Assert.Single(set.Findings);
        Assert.Equal(3, finding.SceneIndex);
        Assert.Equal("gọi các bạn", finding.Quote);
        Assert.Contains("Cá heo gọi", finding.TargetSnapshotJson);
        Assert.Equal([StoryModerationParts.Content], set.ViolatedParts);
    }

    [Fact]
    public async Task PrepareAsync_QuoteNotInScene_Throws()
    {
        _h.AddScene(1, 1);
        var ex = await Assert.ThrowsAsync<BadRequestException>(() =>
            Sut.PrepareAsync(Story, Version, [Part("scene_text", 1, quote: "không có")], required: true));
        Assert.Equal("FINDING_QUOTE_NOT_FOUND", ex.Message);
    }

    [Fact]
    public async Task PrepareAsync_SceneOfAnotherVersion_Throws()
    {
        _h.AddScene(1, 1);
        _h.Scenes[0].StoryVersionId = 999;
        await Assert.ThrowsAsync<BadRequestException>(() =>
            Sut.PrepareAsync(Story, Version, [Part("scene_image", 1)], required: true));
    }

    [Fact]
    public async Task PrepareAsync_Required_EmptyParts_ThrowsFindingsRequired()
    {
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => Sut.PrepareAsync(Story, Version, [], required: true));
        Assert.Equal("FINDINGS_REQUIRED", ex.Message);
    }

    [Fact]
    public async Task PrepareAsync_NotRequired_EmptyParts_ReturnsEmpty()
    {
        var set = await Sut.PrepareAsync(Story, Version, null, required: false);
        Assert.Empty(set.Findings);
        Assert.Empty(set.ViolatedParts);
    }

    [Fact]
    public async Task PrepareAsync_Cover_SnapshotsCoverAndIgnoresQuote()
    {
        var set = await Sut.PrepareAsync(Story, Version, [Part("cover", quote: "x")], required: true);
        var finding = Assert.Single(set.Findings);
        Assert.Null(finding.Quote);
        Assert.Null(finding.PartId);
        Assert.Contains("scene:1", finding.TargetSnapshotJson);
        Assert.Equal([StoryModerationParts.Cover], set.ViolatedParts);
    }

    [Fact]
    public async Task PrepareAsync_Quiz_SnapshotsQuestion()
    {
        _h.Quizzes.Add(new QuizItem { Id = 41, StoryVersionId = PublicStoryReviewHarness.VersionId, Question = "Ai giúp rùa?", CorrectAnswer = "Cá heo", Choices = "[\"Cá heo\",\"Cua\"]" });
        var set = await Sut.PrepareAsync(Story, Version, [Part("quiz", 41)], required: true);
        Assert.Contains("Ai giúp rùa?", Assert.Single(set.Findings).TargetSnapshotJson);
    }

    [Fact]
    public async Task PrepareAsync_ListeningInteraction_TakesSceneIndexFromScene()
    {
        _h.AddScene(1, 2);
        var interaction = _h.AddListening(7, PublicStoryReviewHarness.VersionId, ListeningInteractionType.EventOrdering, 0, "Sắp xếp", "a", "b");
        interaction.StorySceneId = 1;
        var set = await Sut.PrepareAsync(Story, Version, [Part("listening", 7)], required: true);
        Assert.Equal(2, Assert.Single(set.Findings).SceneIndex);
    }

    [Fact]
    public async Task PrepareAsync_Listening_SnapshotsThePromptAndTheRoleOfEachOption()
    {
        AddFollowAction();

        var finding = Assert.Single((await Sut.PrepareAsync(Story, Version, [Part("listening", 91)], required: true)).Findings);

        AssertFollowAction(ModerationFindingService.ToDto(finding).Snapshot);
    }

    [Fact]
    public async Task FillListeningContent_CompletesAnOldSnapshot_ButOnlyFromItsOwnVersion()
    {
        AddFollowAction();
        ModerationFindingDto Old(int versionId) => ModerationFindingService.ToDto(new ModerationReviewFinding
        {
            PartType = "listening", PartId = 91, StoryVersionId = versionId, Note = "Khó hiểu", TargetSnapshotJson = "{\"type\":\"FollowAction\"}"
        });
        var (own, other) = (Old(Version.Id), Old(999));

        await Sut.FillListeningContentAsync([own, other]);

        AssertFollowAction(own.Snapshot);
        Assert.False(other.Snapshot.TryGetProperty("options", out _));
    }

    private void AddFollowAction()
    {
        _h.AddListening(91, Version.Id, ListeningInteractionType.FollowAction, 10, "Bé giúp Minh che ô nhé!", "Chiếc ô", "Bà");
        _h.ListeningOptions[1].Role = ListeningOptionRole.Target;
        _h.ListeningOptions[0].Role = ListeningOptionRole.Item;
    }

    private static void AssertFollowAction(System.Text.Json.JsonElement snapshot)
    {
        Assert.Equal("Bé giúp Minh che ô nhé!", snapshot.GetProperty("prompt").GetString());
        Assert.Equal([("Chiếc ô", true, "Item"), ("Bà", false, "Target")], snapshot.GetProperty("options").EnumerateArray()
            .Select(x => (x.GetProperty("text").GetString()!, x.GetProperty("isMatch").GetBoolean(), x.GetProperty("role").GetString()!)));
    }

    [Fact]
    public async Task PrepareAsync_TooManyParts_Throws()
    {
        var parts = Enumerable.Range(0, PublicReviewRequirements.MaxChangeParts + 1).Select(_ => Part("metadata")).ToList();
        await Assert.ThrowsAsync<BadRequestException>(() => Sut.PrepareAsync(Story, Version, parts, required: true));
    }

    [Fact]
    public async Task SaveAsync_SetsItemAndActorAndAdds()
    {
        var set = await Sut.PrepareAsync(Story, Version, [Part("metadata")], required: true);
        await Sut.SaveAsync(_h.Items[0], PublicStoryReviewHarness.ModeratorId, set.Findings);
        var saved = Assert.Single(_h.Findings);
        Assert.Equal(PublicStoryReviewHarness.ItemId, saved.ModerationItemId);
        Assert.Equal(PublicStoryReviewHarness.ModeratorId, saved.CreatedByUserId);
        Assert.Equal(PublicStoryReviewHarness.StoryId, saved.StoryId);
        Assert.Equal(PublicStoryReviewHarness.VersionId, saved.StoryVersionId);
    }

    private ModerationItem GivenResubmissionWithPreviousFindings(params int[] findingIds)
    {
        _h.Items[0].Status = ModerationItemStatus.ChangesRequested;
        _h.Items.Add(new ModerationItem
        {
            Id = 200, ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.Claimed,
            ClaimedByUserId = PublicStoryReviewHarness.ModeratorId, StoryId = PublicStoryReviewHarness.StoryId,
            StoryVersionId = PublicStoryReviewHarness.VersionId, IsResubmission = true, PreviousItemId = PublicStoryReviewHarness.ItemId
        });
        foreach (var id in findingIds)
            _h.Findings.Add(new ModerationReviewFinding
            {
                Id = id, ModerationItemId = PublicStoryReviewHarness.ItemId, StoryId = PublicStoryReviewHarness.StoryId,
                StoryVersionId = PublicStoryReviewHarness.VersionId, PartType = "quiz", PartId = 41, Note = "Đáp án sai",
                TargetSnapshotJson = "{\"question\":\"Ai?\"}", CreatedByUserId = PublicStoryReviewHarness.ModeratorId,
                CreatorResponse = FindingCreatorResponse.Fixed
            });
        return _h.Items[1];
    }

    private static FindingVerdictDto V(int id, FindingVerdict verdict, string? note = null) =>
        new() { FindingId = id, Verdict = verdict, NoteOverride = note };

    private Task<FindingVerdictPlan> Plan(ModerationItem current, IReadOnlyList<FindingVerdictDto>? verdicts, FindingVerdictMode mode) =>
        Sut.PlanVerdictsAsync(current, Version, verdicts, mode);

    [Fact]
    public async Task PlanVerdicts_Approve_MissingVerdict_Throws()
    {
        var current = GivenResubmissionWithPreviousFindings(1, 2);
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => Plan(current, [V(1, FindingVerdict.Passed)], FindingVerdictMode.Approve));
        Assert.Equal("FINDING_VERDICTS_INCOMPLETE", ex.Message);
    }

    [Fact]
    public async Task PlanVerdicts_Approve_WithNotPassed_Throws()
    {
        var current = GivenResubmissionWithPreviousFindings(1);
        await Assert.ThrowsAsync<BadRequestException>(() => Plan(current, [V(1, FindingVerdict.NotPassed)], FindingVerdictMode.Approve));
    }

    [Theory]
    [InlineData(FindingVerdictMode.RequestChanges)]
    [InlineData(FindingVerdictMode.Reject)]
    public async Task PlanVerdicts_UndefinedVerdict_ThrowsAndMutatesNothing(FindingVerdictMode mode)
    {
        var current = GivenResubmissionWithPreviousFindings(1, 2);
        var ex = await Assert.ThrowsAsync<BadRequestException>(() =>
            Plan(current, [V(1, FindingVerdict.Passed), V(2, 0)], mode));
        Assert.Equal("FINDING_VERDICTS_INCOMPLETE", ex.Message);
        Assert.Equal("FINDING_VERDICTS_INCOMPLETE", ex.ErrorCode);
        Assert.All(_h.Findings, f => Assert.Null(f.Verdict));
    }

    [Fact]
    public async Task PlanVerdicts_UnknownFindingId_Throws()
    {
        var current = GivenResubmissionWithPreviousFindings(1);
        await Assert.ThrowsAsync<BadRequestException>(() =>
            Plan(current, [V(1, FindingVerdict.Passed), V(99, FindingVerdict.Passed)], FindingVerdictMode.Approve));
    }

    [Fact]
    public async Task PlanVerdicts_DuplicateFindingId_Throws()
    {
        var current = GivenResubmissionWithPreviousFindings(1, 2);
        var ex = await Assert.ThrowsAsync<BadRequestException>(() =>
            Plan(current, [V(1, FindingVerdict.Passed), V(1, FindingVerdict.Passed)], FindingVerdictMode.Approve));
        Assert.Equal("FINDING_VERDICTS_INCOMPLETE", ex.Message);
    }

    [Fact]
    public async Task PlanVerdicts_VerdictsButNoPreviousFindings_Throws()
    {
        var ex = await Assert.ThrowsAsync<BadRequestException>(() =>
            Plan(_h.Items[0], [V(1, FindingVerdict.Passed)], FindingVerdictMode.Approve));
        Assert.Equal("FINDING_VERDICTS_INCOMPLETE", ex.Message);
    }

    [Fact]
    public async Task PlanVerdicts_NoPreviousFindings_IgnoresEmptyVerdicts()
    {
        var plan = await Plan(_h.Items[0], null, FindingVerdictMode.Approve);
        Assert.Empty(plan.Carried);
        Assert.Empty(plan.Previous);
    }

    [Fact]
    public async Task PlanVerdicts_RequestChanges_CarriesNotPassedWithoutPartId_AndMutatesNothing()
    {
        var current = GivenResubmissionWithPreviousFindings(1, 2);
        var previous = _h.Findings.Single(x => x.Id == 2);
        previous.Severity = FindingSeverity.Safety;
        previous.SafetyReasonsJson = "[\"self_harm\"]";
        var plan = await Plan(current, [V(1, FindingVerdict.Passed), V(2, FindingVerdict.NotPassed, "Vẫn sai")], FindingVerdictMode.RequestChanges);
        Assert.Equal(FindingSeverity.Safety, Assert.Single(plan.Carried).Severity);

        var next = Assert.Single(plan.Carried);
        Assert.Equal(previous.SafetyReasonsJson, next.SafetyReasonsJson);
        Assert.Equal(2, next.PreviousFindingId);
        Assert.Null(next.PartId);
        Assert.Equal("Vẫn sai", next.Note);
        Assert.Equal("quiz", next.PartType);
        Assert.Equal("{\"question\":\"Ai?\"}", next.TargetSnapshotJson);
        Assert.All(_h.Findings, f =>
        {
            Assert.Null(f.Verdict);
            Assert.Null(f.VerdictByUserId);
            Assert.Null(f.VerdictAt);
        });
    }

    [Fact]
    public async Task ApplyVerdictPlan_RecordsVerdictActorAndTime()
    {
        var current = GivenResubmissionWithPreviousFindings(1, 2);
        var plan = await Plan(current, [V(1, FindingVerdict.Passed), V(2, FindingVerdict.NotPassed)], FindingVerdictMode.RequestChanges);

        Sut.ApplyVerdictPlan(plan, PublicStoryReviewHarness.ModeratorId);

        Assert.Equal(FindingVerdict.Passed, _h.Findings.Single(f => f.Id == 1).Verdict);
        Assert.Equal(FindingVerdict.NotPassed, _h.Findings.Single(f => f.Id == 2).Verdict);
        Assert.Equal(PublicStoryReviewHarness.ModeratorId, _h.Findings.Single(f => f.Id == 2).VerdictByUserId);
        Assert.NotNull(_h.Findings.Single(f => f.Id == 2).VerdictAt);
    }

    [Fact]
    public async Task EnsureLatestRoundAnswered_UnansweredFinding_Throws()
    {
        GivenResubmissionWithPreviousFindings(1);
        _h.Items.RemoveAt(1);
        _h.Items[0].DecidedAt = DateTime.UtcNow;
        _h.Findings[0].CreatorResponse = null;
        var ex = await Assert.ThrowsAsync<ConflictException>(() => Sut.EnsureLatestRoundAnsweredAsync(PublicStoryReviewHarness.StoryId));
        Assert.Equal("FINDINGS_UNANSWERED", ex.Message);
    }

    [Fact]
    public async Task EnsureLatestRoundAnswered_AllAnswered_DoesNotThrow()
    {
        GivenResubmissionWithPreviousFindings(1);
        _h.Items.RemoveAt(1);
        _h.Items[0].DecidedAt = DateTime.UtcNow;
        await Sut.EnsureLatestRoundAnsweredAsync(PublicStoryReviewHarness.StoryId);
    }

    [Fact]
    public async Task FindLatestChangesRequested_ContentReportItem_IsReturned()
    {
        _h.Items[0].Status = ModerationItemStatus.Approved;
        _h.Items[0].DecidedAt = DateTime.UtcNow.AddDays(-2);
        _h.Items.Add(new ModerationItem
        {
            Id = 300, ItemType = ModerationItemType.ContentReport, Status = ModerationItemStatus.ChangesRequested,
            StoryId = PublicStoryReviewHarness.StoryId, DecidedAt = DateTime.UtcNow
        });
        Assert.Equal(300, (await Sut.FindLatestChangesRequestedAsync(PublicStoryReviewHarness.StoryId))?.Id);
    }

    [Fact]
    public async Task FindLatestChangesRequested_LaterDecisionIsNotChangesRequested_ReturnsNull()
    {
        _h.Items[0].Status = ModerationItemStatus.ChangesRequested;
        _h.Items[0].DecidedAt = DateTime.UtcNow.AddDays(-2);
        _h.Items.Add(new ModerationItem
        {
            Id = 301, ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.Approved,
            StoryId = PublicStoryReviewHarness.StoryId, DecidedAt = DateTime.UtcNow
        });
        Assert.Null(await Sut.FindLatestChangesRequestedAsync(PublicStoryReviewHarness.StoryId));
    }

    [Theory]
    [InlineData(ModerationItemType.ContentReport, ModerationItemStatus.Dismissed)]
    [InlineData(ModerationItemType.ContentReport, ModerationItemStatus.Archived)]
    [InlineData(ModerationItemType.PublicStoryReview, ModerationItemStatus.Withdrawn)]
    public async Task EnsureLatestRoundAnswered_LaterNonReturningDecision_StillThrows(ModerationItemType laterType, ModerationItemStatus laterStatus)
    {
        GivenResubmissionWithPreviousFindings(1);
        _h.Items.RemoveAt(1);
        _h.Items[0].DecidedAt = DateTime.UtcNow.AddDays(-1);
        _h.Findings[0].CreatorResponse = null;
        _h.Items.Add(new ModerationItem
        {
            Id = 302, ItemType = laterType, Status = laterStatus,
            StoryId = PublicStoryReviewHarness.StoryId, DecidedAt = DateTime.UtcNow
        });

        Assert.Equal(PublicStoryReviewHarness.ItemId, (await Sut.FindLatestChangesRequestedAsync(PublicStoryReviewHarness.StoryId))?.Id);
        var ex = await Assert.ThrowsAsync<ConflictException>(() => Sut.EnsureLatestRoundAnsweredAsync(PublicStoryReviewHarness.StoryId));
        Assert.Equal("FINDINGS_UNANSWERED", ex.Message);
    }

    [Fact]
    public async Task PlanVerdicts_Reject_NeverCarries()
    {
        var current = GivenResubmissionWithPreviousFindings(1);
        var plan = await Plan(current, [V(1, FindingVerdict.NotPassed)], FindingVerdictMode.Reject);
        Assert.Empty(plan.Carried);
    }

    private static ChangeRequestPartDto SeverityPart(string? severity = null, params string[] reasons) => new()
    {
        PartType = "metadata", Note = "Cần sửa", Severity = severity, SafetyReasons = reasons.Length == 0 ? null : reasons.ToList()
    };

    [Fact]
    public async Task PrepareAsync_MissingSeverity_DefaultsToMinorWithNoReasons()
    {
        var set = await Sut.PrepareAsync(Story, Version, [SeverityPart()], true);
        var finding = Assert.Single(set.Findings);
        Assert.Equal(FindingSeverity.Minor, finding.Severity);
        Assert.Null(finding.SafetyReasonsJson);
        Assert.Equal("Minor", Assert.Single(set.Parts).Severity);
    }

    [Fact]
    public async Task PrepareAsync_SafetyWithReasons_NormalizesTrimLowerDedupe()
    {
        var set = await Sut.PrepareAsync(Story, Version, [SeverityPart("safety", " Self_Harm ", "self_harm", "SEVERE_VIOLENCE")], true);
        var finding = Assert.Single(set.Findings);
        Assert.Equal(FindingSeverity.Safety, finding.Severity);
        Assert.Equal(["self_harm", "severe_violence"], ModerationFindingService.ReadSafetyReasons(finding.SafetyReasonsJson));
    }

    [Fact]
    public async Task PrepareAsync_SafetyWithoutReasons_IsSafetyReasonRequired()
    {
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => Sut.PrepareAsync(Story, Version, [SeverityPart("Safety")], true));
        Assert.Equal("FINDING_SAFETY_REASON_REQUIRED", ex.Message);
        Assert.Equal("FINDING_SAFETY_REASON_REQUIRED", ex.ErrorCode);
    }

    [Theory]
    [InlineData("idea_deviation")]
    [InlineData("education_message")]
    [InlineData("not_a_code")]
    public async Task PrepareAsync_SafetyWithCodeOutsideTen_IsSafetyReasonInvalid(string code)
    {
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => Sut.PrepareAsync(Story, Version, [SeverityPart("Safety", code)], true));
        Assert.Equal("FINDING_SAFETY_REASON_INVALID", ex.Message);
    }

    [Fact]
    public async Task PrepareAsync_MinorWithReasons_IsSafetyReasonInvalid()
    {
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => Sut.PrepareAsync(Story, Version, [SeverityPart("Minor", "self_harm")], true));
        Assert.Equal("FINDING_SAFETY_REASON_INVALID", ex.Message);
    }

    [Fact]
    public async Task PrepareAsync_UnknownSeverity_IsModerationDecisionInvalid()
    {
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => Sut.PrepareAsync(Story, Version, [SeverityPart("Critical")], true));
        Assert.Equal("MODERATION_DECISION_INVALID", ex.Message);
    }

    [Fact]
    public void FindingSafetyCodes_AreExactlyTenAndExcludeMinorOnlyCodes()
    {
        Assert.Equal(10, StoryRejectionReasons.FindingSafetyCodes.Count);
        Assert.DoesNotContain("idea_deviation", StoryRejectionReasons.FindingSafetyCodes);
        Assert.DoesNotContain("education_message", StoryRejectionReasons.FindingSafetyCodes);
        Assert.Contains("psychological_impact", StoryRejectionReasons.FindingSafetyCodes);
    }

    [Fact]
    public void ToDto_ExposesSeverityAndReasons()
    {
        var dto = ModerationFindingService.ToDto(new ModerationReviewFinding
        {
            PartType = "metadata", Note = "x", Severity = FindingSeverity.Safety, SafetyReasonsJson = "[\"self_harm\"]"
        });
        Assert.Equal(FindingSeverity.Safety, dto.Severity);
        Assert.Equal(["self_harm"], dto.SafetyReasons);
    }
}
