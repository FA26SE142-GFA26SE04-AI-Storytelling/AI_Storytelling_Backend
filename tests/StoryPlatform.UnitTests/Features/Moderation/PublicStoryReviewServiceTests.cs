using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Moq;
using StoryPlatform.Api.Controllers;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Moderation;

public class PublicStoryReviewServiceTests
{
    private readonly PublicStoryReviewHarness _h = new();

    private StoryPlatform.Application.Features.Moderation.Services.PublicStoryReviewService SutWithStorage(
        Mock<StoryPlatform.Application.Features.MediaStorage.Interfaces.IMediaStorage> storage) =>
        new(_h.UnitOfWork.Object, _h.Audit.Object, _h.Notifications.Object, storage.Object, _h.Quota);

    /// <summary>Đưa media về đường dẫn trong kho (không phải https) để gói duyệt phải ký URL.</summary>
    private void UseStoragePaths()
    {
        foreach (var asset in _h.Assets.Where(x => x.Url != null))
            asset.Url = asset.Type == MediaType.Illustration ? $"82/missing-{asset.Id}.png" : $"89/ok-{asset.Id}.mp3";
    }

    [Fact]
    public async Task GetPackageAsync_KeepsThePackage_WhenOneMediaFileCannotBeSigned()
    {
        _h.MakeApprovable();
        UseStoragePaths();
        var storage = new Mock<StoryPlatform.Application.Features.MediaStorage.Interfaces.IMediaStorage>();
        storage.Setup(x => x.GetSignedUrlAsync(It.Is<string>(p => p.StartsWith("82/")), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Object not found"));
        storage.Setup(x => x.GetSignedUrlAsync(It.Is<string>(p => p.StartsWith("89/")), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string p, TimeSpan _, CancellationToken _) => $"https://signed.test/{p}");

        var package = await SutWithStorage(storage).GetPackageAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);

        var images = package.Scenes.SelectMany(s => s.Illustrations).ToList();
        var audio = package.Scenes.SelectMany(s => s.Segments).Where(s => s.AudioUrl != null).ToList();
        Assert.NotEmpty(images);
        Assert.All(images, i => Assert.Null(i.Url));
        Assert.NotEmpty(audio);
        Assert.All(audio, s => Assert.StartsWith("https://signed.test/89/", s.AudioUrl));
        Assert.Equal(images.Count, package.UnavailableMediaCount);
        Assert.False(package.CanApprove);
        Assert.Contains(package.ApproveBlockers, b => b.Code == ApproveBlockerCodes.MediaUnavailable);
    }

    [Fact]
    public async Task GetPackageAsync_StillCancels_WhenTheRequestIsCancelled()
    {
        _h.MakeApprovable();
        UseStoragePaths();
        using var cts = new CancellationTokenSource();
        var storage = new Mock<StoryPlatform.Application.Features.MediaStorage.Interfaces.IMediaStorage>();
        storage.Setup(x => x.GetSignedUrlAsync(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .Returns((string _, TimeSpan _, CancellationToken _) => { cts.Cancel(); throw new OperationCanceledException(cts.Token); });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SutWithStorage(storage).GetPackageAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId, cts.Token));
    }

    [Fact]
    public async Task Uploaded_audio_requires_every_segment_heard_even_with_word_timings()
    {
        var first=_h.MakeApprovable();
        var second=_h.AddScene(2,2,withWordTimings:true);
        _h.Assets.Single(x=>x.StorySegmentId==second && x.Type==MediaType.TtsAudio).Source=MediaAssetSource.UserUpload;
        _h.Items[0].ReviewProgress=$"{{\"viewed\":{{\"scene\":[1,2],\"audio\":[{first}]}}}}";
        var package=await _h.Sut.GetPackageAsync(PublicStoryReviewHarness.ModeratorId,PublicStoryReviewHarness.ItemId);
        Assert.False(package.CanApprove); Assert.Contains(second,package.Progress.MissingWarningSegmentIds);
        Assert.True(package.Scenes.Single(x=>x.SceneId==2).Segments.Single().RequiresFullAudioReview);
        await _h.Sut.MarkViewedAsync(PublicStoryReviewHarness.ModeratorId,PublicStoryReviewHarness.ItemId,
            new MarkPartViewedRequestDto {PartType="audio",PartId=second});
        package=await _h.Sut.GetPackageAsync(PublicStoryReviewHarness.ModeratorId,PublicStoryReviewHarness.ItemId);
        Assert.True(package.CanApprove);
    }

    [Fact]
    public async Task GetPackageAsync_ShowsListeningInteractionsWithOptionsAndMedia()
    {
        _h.AddScene(1, 1);
        var checkpoint = _h.AddListening(1, PublicStoryReviewHarness.VersionId, ListeningInteractionType.Checkpoint, 10, "Thỏ thấy gì?", "Sợ", "Vui");
        checkpoint.StorySceneId = 1;
        _h.AddListening(2, PublicStoryReviewHarness.VersionId, ListeningInteractionType.EventOrdering, 30, null, "Thỏ lạc", "Gấu giúp");
        _h.AddListening(3, PublicStoryReviewHarness.VersionId, ListeningInteractionType.RolePlay, 20, null).IsDeleted = true;
        _h.Assets.Add(new MediaAsset
        {
            Id = 900, StoryVersionId = PublicStoryReviewHarness.VersionId, ListeningInteractionId = 1,
            Type = MediaType.ListeningAudio, AudioPartKey = "prompt", Status = MediaStatus.Ready,
            Url = "https://cdn.test/listen1.mp3", IsCurrent = true
        });
        _h.Assets.Add(new MediaAsset
        {
            Id = 901, StoryVersionId = PublicStoryReviewHarness.VersionId, ListeningInteractionOptionId = 11,
            Type = MediaType.ListeningImage, Status = MediaStatus.Ready, Url = "https://cdn.test/opt11.png", IsCurrent = true
        });

        var package = await _h.Sut.GetPackageAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);
        Assert.Equal(new[] { 1, 2 }, package.ListeningInteractions.Select(x => x.Id));
        var first = package.ListeningInteractions[0];
        Assert.Equal("Checkpoint", first.Type);
        Assert.Equal(1, first.StorySceneId);
        Assert.Equal("Thỏ thấy gì?", first.Prompt);
        Assert.Equal(new[] { "Sợ", "Vui" }, first.Options.Select(x => x.Text));
        Assert.True(first.Options[0].IsMatch);
        Assert.Equal("https://cdn.test/opt11.png", first.Options[0].ImageUrl);
        Assert.Equal("https://cdn.test/listen1.mp3", first.Audio.Single().Url);
        Assert.Equal(new int?[] { 1, 2 }, package.ListeningInteractions[1].Options.Select(x => x.CorrectOrder));
    }

    [Fact]
    public async Task GetPackageAsync_ListeningAudioCarriesOptionIdInOptionOrder()
    {
        _h.AddScene(1, 1);
        _h.AddListening(1, PublicStoryReviewHarness.VersionId, ListeningInteractionType.Checkpoint, 10, "Thỏ thấy gì?", "Sợ", "Vui");
        _h.ListeningOptions.Add(new ListeningInteractionOption { Id = 13, ListeningInteractionId = 1, SortOrder = 3, Text = "Xoá", IsDeleted = true });
        void Audio(int id, int? optionId, string key) => _h.Assets.Add(new MediaAsset
        {
            Id = id, StoryVersionId = PublicStoryReviewHarness.VersionId, ListeningInteractionId = 1,
            ListeningInteractionOptionId = optionId, Type = MediaType.ListeningAudio, AudioPartKey = key,
            Status = MediaStatus.Ready, Url = $"https://cdn.test/{id}.mp3", IsCurrent = true
        });
        Audio(910, 12, "text");
        Audio(911, 11, "text");
        Audio(912, null, "prompt");
        Audio(913, 11, "feedback");
        Audio(914, 13, "text");

        var package = await _h.Sut.GetPackageAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);

        Assert.Equal(new (int?, string?)[] { (null, "prompt"), (11, "feedback"), (11, "text"), (12, "text") },
            package.ListeningInteractions.Single().Audio.Select(x => (x.OptionId, x.PartKey)));
    }

    [Fact]
    public async Task RequestChangesAsync_AcceptsListeningPartOfThisVersionOnly()
    {
        _h.AddScene(1, 1);
        _h.AddListening(1, PublicStoryReviewHarness.VersionId, ListeningInteractionType.Checkpoint, 10, "Thỏ thấy gì?", "Sợ", "Vui");
        _h.AddListening(2, PublicStoryReviewHarness.VersionId, ListeningInteractionType.RolePlay, 20, null).IsDeleted = true;
        RequestChangesDto Request(int id) => new()
        {
            GeneralNote = "Sửa câu hỏi tương tác.",
            Parts = new List<ChangeRequestPartDto> { new() { PartType = "listening", PartId = id, Note = "Câu hỏi khó hiểu." } }
        };

        _h.MarkAllViewed();
        await Assert.ThrowsAsync<BadRequestException>(() => RequestChangesDecisionAsync(Request(2)));
        await Assert.ThrowsAsync<BadRequestException>(() => RequestChangesDecisionAsync(Request(999)));
        var result = await RequestChangesDecisionAsync(Request(1));
        Assert.Equal("ChangesRequested", result.Decision);
        using var feedback = JsonDocument.Parse(_h.Versions[0].Moderation.ReviewFeedback!);
        var part = feedback.RootElement.GetProperty("parts")[0];
        Assert.Equal("listening", part.GetProperty("partType").GetString());
        Assert.Equal(1, part.GetProperty("partId").GetInt32());
    }

    [Fact]
    public async Task GetPackageAsync_ClaimedByActor_ReturnsFullSubmittedVersion()
    {
        _h.AddScene(1, 1);
        _h.Quizzes.Add(new QuizItem
        {
            Id = 1,
            StoryVersionId = PublicStoryReviewHarness.VersionId,
            Type = QuizType.MultipleChoice,
            Question = "Ai thắng?",
            CorrectAnswer = "Rùa",
            Choices = "[\"Rùa\",\"Thỏ\"]"
        });
        _h.Vocabulary.Add(new StoryVocabulary
        {
            Id = 1,
            StoryVersionId = PublicStoryReviewHarness.VersionId,
            Term = "kiên nhẫn",
            Definition = "bền bỉ chờ đợi"
        });
        _h.StoryCategories.Add(new StoryCategory
        {
            Id = 1,
            StoryId = PublicStoryReviewHarness.StoryId,
            ContentCategoryId = 5,
            Source = TagSource.Ai
        });

        var package = await _h.Sut.GetPackageAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);

        Assert.Equal(PublicStoryReviewHarness.VersionId, package.StoryVersionId);
        Assert.Equal("Cậu bé và chú rùa", package.Story.Title);
        Assert.Equal("Kiên nhẫn sẽ thắng", package.Version.Lesson);
        Assert.Equal("https://cdn.test/img1.png", package.Scenes.Single().Illustrations.Single().Url);
        Assert.Equal("https://cdn.test/audio1.mp3", package.Scenes.Single().Segments.Single().AudioUrl);
        Assert.Equal("Rùa", package.Quizzes.Single().CorrectAnswer);
        Assert.Equal("kiên nhẫn", package.Vocabulary.Single().Term);
        Assert.Equal("friendship", package.Story.Labels.Single().Code);
        Assert.Equal("LifeValue", package.Story.Labels.Single().Group);
    }

    [Theory]
    [InlineData(7, 7)]
    [InlineData(null, null)]
    public async Task GetPackageAsync_ReportsThePinnedAgeAlongsideTheAgeBand(int? pinned, int? expected)
    {
        _h.Stories.Single(x => x.Id == PublicStoryReviewHarness.StoryId).ListeningTargetAge = pinned;

        var package = await _h.Sut.GetPackageAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);

        Assert.Equal(expected, package.Story.Age);
        Assert.Equal("6-8", package.Story.AgeBand);
    }

    [Fact]
    public async Task GetPackageAsync_IncludesSubmitterIdentityWithoutEmail_SubmittedAt_AndSubmittedVersionTitle()
    {
        var creator = _h.Users.Single(x => x.Id == PublicStoryReviewHarness.CreatorId);
        creator.FullName = "Nguyễn Văn A";
        creator.Email = "creator.private@test.local";
        var submittedAt = new DateTime(2026, 11, 10, 7, 15, 0, DateTimeKind.Utc);
        _h.Items[0].CreatedByUserId = PublicStoryReviewHarness.CreatorId;
        _h.Items[0].CreatedAt = submittedAt;
        _h.Stories[0].Title = "Tên truyện mới sau đó";
        _h.Versions[0].Title = "Mái Nhà Ấm Áp Sau Cơn Mưa";

        var package = await _h.Sut.GetPackageAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);

        Assert.Equal(PublicStoryReviewHarness.CreatorId, package.CreatedByUserId);
        Assert.Equal("Nguyễn Văn A", package.CreatedByName);
        Assert.DoesNotContain("@", package.CreatedByName ?? string.Empty);
        Assert.Equal(submittedAt, package.SubmittedAt);
        Assert.Equal("Mái Nhà Ấm Áp Sau Cơn Mưa", package.Version.Title);
    }

    [Fact]
    public async Task GetPackageAsync_SubmitterFallsBackToUsername_AndHandlesMissingSubmitter()
    {
        var creator = _h.Users.Single(x => x.Id == PublicStoryReviewHarness.CreatorId);
        creator.FullName = "  ";
        creator.Username = "creator_handle";

        var package = await _h.Sut.GetPackageAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);
        Assert.Equal(PublicStoryReviewHarness.CreatorId, package.CreatedByUserId);
        Assert.Equal("creator_handle", package.CreatedByName);

        _h.Items[0].CreatedByUserId = 99999;
        var missingPackage = await _h.Sut.GetPackageAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);
        Assert.Equal(99999, missingPackage.CreatedByUserId);
        Assert.Null(missingPackage.CreatedByName);
    }

    [Fact]
    public async Task GetPackageAsync_Opened_WritesAudit()
    {
        await _h.Sut.GetPackageAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);

        _h.Audit.Verify(a => a.LogAsync(
            PublicStoryReviewHarness.ModeratorId, "PublicStoryReviewPackageOpened", nameof(ModerationItem),
            PublicStoryReviewHarness.ItemId, null, It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetPackageAsync_ItemClaimedByOtherModerator_IsForbidden()
    {
        await Assert.ThrowsAsync<ForbiddenException>(() => _h.Sut.GetPackageAsync(
            PublicStoryReviewHarness.OtherModeratorId, PublicStoryReviewHarness.ItemId));
    }

    [Fact]
    public async Task GetPackageAsync_ItemNotClaimed_IsForbidden()
    {
        _h.Items[0].Status = ModerationItemStatus.Pending;
        _h.Items[0].ClaimedByUserId = null;

        await Assert.ThrowsAsync<ForbiddenException>(() => _h.Sut.GetPackageAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId));
    }

    [Fact]
    public async Task GetPackageAsync_ExpiredClaim_IsConflict()
    {
        _h.Items[0].ClaimedAt = DateTime.UtcNow.AddHours(-2).AddMinutes(-1);

        var exception = await Assert.ThrowsAsync<ConflictException>(() => _h.Sut.GetPackageAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId));

        Assert.Equal(409, exception.StatusCode);
    }

    [Fact]
    public async Task GetPackageAsync_WrongItemType_IsBadRequest()
    {
        _h.Items[0].ItemType = ModerationItemType.ContentReport;

        await Assert.ThrowsAsync<BadRequestException>(() => _h.Sut.GetPackageAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId));
    }

    [Fact]
    public async Task GetPackageAsync_NonStaffActor_IsForbidden()
    {
        await Assert.ThrowsAsync<ForbiddenException>(() => _h.Sut.GetPackageAsync(
            PublicStoryReviewHarness.CreatorId, PublicStoryReviewHarness.ItemId));
    }

    [Fact]
    public async Task GetPackageAsync_VersionFromAnotherStory_IsBadRequest()
    {
        _h.Versions[0].StoryId = 999;

        await Assert.ThrowsAsync<BadRequestException>(() => _h.Sut.GetPackageAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId));
    }

    [Fact]
    public async Task GetPackageAsync_ReportsMissingViewsWarningsAndFlags()
    {
        _h.AddScene(1, 1);
        var warningSegment = _h.AddScene(2, 2, withWordTimings: false);
        _h.Versions[0].Moderation.GrayZoneFlags =
            "{\"sections\":[\"development\"],\"artifacts\":[\"quiz\"],\"reason\":\"age_band_review\"}";

        var package = await _h.Sut.GetPackageAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);

        Assert.Equal(new[] { 1, 2 }, package.Progress.MissingSceneIds);
        Assert.Equal(new[] { warningSegment }, package.Progress.MissingWarningSegmentIds);
        Assert.True(package.Progress.NeedsAtLeastOneAudio);
        Assert.False(package.Progress.RequiredViewsComplete);
        Assert.Equal(new[] { "section:development", "artifact:quiz" },
            package.Flags.Select(x => x.FlagId));
        Assert.All(package.Flags, flag => Assert.False(flag.Resolved));
        Assert.False(package.AllFlagsResolved);
        Assert.Equal("GrayZone", package.SafetyScan.Status);
    }

    [Fact]
    public async Task GetPackageAsync_SafeAssessment_ExposesSafetyScanStatusAndLowRiskAdvisoryFindingsWithoutBlockingApprove()
    {
        _h.MakeApprovable();
        _h.Versions[0].Content = "Mở đầu. Cậu mang cháo lên bàn và thắp sáng ngọn đèn dầu nhỏ. Kết thúc.";
        _h.Versions[0].Moderation.ModerationZone = ModerationZone.Safe;
        _h.Versions[0].Moderation.GrayZoneFlags = """
            {
              "flags": [],
              "assessment": {
                "zone": 1,
                "phase": "phase3",
                "provider": "Vertex",
                "model": "gemini-3.8-flash",
                "riskScore": 25,
                "findings": [
                  {
                    "kind": "paragraph",
                    "name": "paragraph:5",
                    "category": "GZ02",
                    "reason": "Nhân vật tự thắp đèn dầu trong nhà.",
                    "evidenceQuote": "Cậu mang cháo lên bàn và thắp sáng ngọn đèn dầu nhỏ.",
                    "contextNote": "Bà nội đang ngồi ngay gần đó.",
                    "startOffset": 8,
                    "endOffset": 61
                  }
                ]
              }
            }
            """;

        var package = await _h.Sut.GetPackageAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);

        Assert.Empty(package.Flags);
        Assert.True(package.AllFlagsResolved);
        Assert.True(package.CanApprove);
        Assert.Equal("Safe", package.SafetyScan.Status);
        Assert.Equal("Safe", package.SafetyScan.Zone);
        Assert.Equal(25m, package.SafetyScan.RiskScore);
        Assert.Equal("phase3", package.SafetyScan.Phase);
        Assert.Equal("Vertex", package.SafetyScan.Provider);
        Assert.Equal("gemini-3.8-flash", package.SafetyScan.Model);
        var advisory = Assert.Single(package.SafetyScan.AdvisoryFindings);
        Assert.Equal("GZ02", advisory.CriterionCode);
        Assert.Equal("Cậu mang cháo lên bàn và thắp sáng ngọn đèn dầu nhỏ.", advisory.EvidenceQuote);
        Assert.Equal("Bà nội đang ngồi ngay gần đó.", advisory.ContextNote);
        Assert.Equal(8, advisory.StartOffset);
        Assert.Equal(61, advisory.EndOffset);
        Assert.True(advisory.Resolved);
    }

    [Fact]
    public async Task GetPackageAsync_WithoutAiAssessment_ReportsNotChecked_AndGrayZoneDoesNotDuplicateAdvisoryFindings()
    {
        _h.Versions[0].Moderation.ModerationZone = null;
        _h.Versions[0].Moderation.GrayZoneFlags = null;

        var uncheckedPackage = await _h.Sut.GetPackageAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);

        Assert.Equal("NotChecked", uncheckedPackage.SafetyScan.Status);
        Assert.Null(uncheckedPackage.SafetyScan.Zone);
        Assert.Null(uncheckedPackage.SafetyScan.RiskScore);
        Assert.Empty(uncheckedPackage.SafetyScan.AdvisoryFindings);

        _h.Versions[0].Moderation.ModerationZone = ModerationZone.GrayZone;
        _h.Versions[0].Moderation.GrayZoneFlags = """
            {
              "flags": [
                {
                  "id": "abc:0",
                  "kind": "paragraph",
                  "name": "paragraph:1",
                  "reason": "Cần kiểm tra ngữ cảnh",
                  "category": "GZ02",
                  "evidenceQuote": "Đoạn A",
                  "contextNote": "Ngữ cảnh A",
                  "startOffset": 0,
                  "endOffset": 6
                }
              ],
              "assessment": {
                "zone": 2,
                "phase": "phase3",
                "provider": "Vertex",
                "model": "gemini-3.8-flash",
                "riskScore": 55,
                "findings": [
                  {
                    "kind": "paragraph",
                    "name": "paragraph:1",
                    "category": "GZ02",
                    "reason": "Cần kiểm tra ngữ cảnh",
                    "evidenceQuote": "Đoạn A",
                    "contextNote": "Ngữ cảnh A",
                    "startOffset": 0,
                    "endOffset": 6
                  }
                ]
              }
            }
            """;

        var grayPackage = await _h.Sut.GetPackageAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);

        Assert.Equal("GrayZone", grayPackage.SafetyScan.Status);
        Assert.Equal(55m, grayPackage.SafetyScan.RiskScore);
        Assert.Single(grayPackage.Flags);
        Assert.Empty(grayPackage.SafetyScan.AdvisoryFindings);
    }

    [Fact]
    public async Task GetPackageAsync_ReflectsSavedProgressAndChecklist()
    {
        var segmentId = _h.AddScene(1, 1);
        _h.Items[0].ReviewProgress = $"{{\"viewed\":{{\"scene\":[1],\"audio\":[{segmentId}]}}}}";
        _h.Items[0].Checklist = "{\"safety\":true,\"image\":false}";

        var package = await _h.Sut.GetPackageAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);

        Assert.True(package.Progress.RequiredViewsComplete);
        Assert.True(package.Scenes[0].Viewed);
        Assert.True(package.Scenes[0].Segments[0].Heard);
        Assert.True(package.Checklist.Safety);
        Assert.False(package.Checklist.Image);
        Assert.Null(package.Checklist.Language);
    }

    [Fact]
    public async Task MarkViewedAsync_Scene_StoresOnceAndIncreasesRowVersion()
    {
        _h.AddScene(1, 1);
        _h.AddScene(2, 2);
        var before = _h.Items[0].RowVersion;
        var request = new MarkPartViewedRequestDto { PartType = "scene", PartId = 1 };

        var progress = await _h.Sut.MarkViewedAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId, request);
        await _h.Sut.MarkViewedAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId, request);

        Assert.Equal(new[] { 2 }, progress.MissingSceneIds);
        Assert.Equal(new HashSet<int> { 1 }, PublicReviewState.GetViewed(
            _h.Items[0].ReviewProgress, PublicReviewRequirements.ScenePart));
        Assert.Equal(before + 2, _h.Items[0].RowVersion);
    }

    [Fact]
    public async Task MarkViewedAsync_AllScenesAndWarningAudio_CompletesRequirements()
    {
        _h.AddScene(1, 1);
        var warningSegment = _h.AddScene(2, 2, withWordTimings: false);
        var id = PublicStoryReviewHarness.ItemId;
        var actor = PublicStoryReviewHarness.ModeratorId;

        await _h.Sut.MarkViewedAsync(actor, id, new MarkPartViewedRequestDto { PartType = "scene", PartId = 1 });
        await _h.Sut.MarkViewedAsync(actor, id, new MarkPartViewedRequestDto { PartType = "scene", PartId = 2 });
        var result = await _h.Sut.MarkViewedAsync(actor, id,
            new MarkPartViewedRequestDto { PartType = "audio", PartId = warningSegment });

        Assert.True(result.RequiredViewsComplete);
        Assert.False(result.NeedsAtLeastOneAudio);
        Assert.Empty(result.MissingWarningSegmentIds);
    }

    [Fact]
    public async Task MarkViewedAsync_OtherAudio_DoesNotSatisfyWarningRequirement()
    {
        var plainSegment = _h.AddScene(1, 1);
        _h.AddScene(2, 2, withWordTimings: false);
        var actor = PublicStoryReviewHarness.ModeratorId;
        var id = PublicStoryReviewHarness.ItemId;
        await _h.Sut.MarkViewedAsync(actor, id, new MarkPartViewedRequestDto { PartType = "scene", PartId = 1 });
        await _h.Sut.MarkViewedAsync(actor, id, new MarkPartViewedRequestDto { PartType = "scene", PartId = 2 });

        var result = await _h.Sut.MarkViewedAsync(actor, id,
            new MarkPartViewedRequestDto { PartType = "audio", PartId = plainSegment });

        Assert.False(result.NeedsAtLeastOneAudio);
        Assert.Single(result.MissingWarningSegmentIds);
        Assert.False(result.RequiredViewsComplete);
    }

    [Theory]
    [InlineData("scene", 99)]
    [InlineData("ending", 1)]
    public async Task MarkViewedAsync_InvalidPart_IsBadRequest(string partType, int partId)
    {
        _h.AddScene(1, 1);

        await Assert.ThrowsAsync<BadRequestException>(() => _h.Sut.MarkViewedAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new MarkPartViewedRequestDto { PartType = partType, PartId = partId }));
    }

    [Fact]
    public async Task MarkViewedAsync_AudioWithoutFile_IsBadRequest()
    {
        var segmentId = _h.AddScene(1, 1, withAudio: false);

        await Assert.ThrowsAsync<BadRequestException>(() => _h.Sut.MarkViewedAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new MarkPartViewedRequestDto { PartType = "audio", PartId = segmentId }));
    }

    [Fact]
    public async Task ResolveFlagAsync_LastFlag_ClearsVersionAndWritesAudit()
    {
        GivenTwoFlags();
        var actor = PublicStoryReviewHarness.ModeratorId;
        var id = PublicStoryReviewHarness.ItemId;
        await _h.Sut.ResolveFlagAsync(actor, id,
            new ResolveFlagRequestDto { FlagId = "section:development", Reason = "ổn" });

        var result = await _h.Sut.ResolveFlagAsync(actor, id,
            new ResolveFlagRequestDto { FlagId = "section:ending", Reason = "ổn" });

        Assert.True(result.AllFlagsResolved);
        Assert.True(result.VersionCleared);
        Assert.Equal(actor, _h.Versions[0].Moderation.GrayZoneClearedByUserId);
        Assert.NotNull(_h.Versions[0].Moderation.GrayZoneClearedAt);
        _h.Audit.Verify(a => a.LogAsync(actor, "PublicStoryReviewFlagResolved", nameof(ModerationItem), id,
            It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task ResolveFlagAsync_SameFlagTwice_IsIdempotent()
    {
        GivenTwoFlags();
        var request = new ResolveFlagRequestDto { FlagId = "section:development", Reason = "ổn" };

        await _h.Sut.ResolveFlagAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId, request);
        await _h.Sut.ResolveFlagAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId, request);

        Assert.Single(PublicReviewState.GetResolvedFlags(_h.Items[0].Flags));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ResolveFlagAsync_EmptyReason_IsBadRequest(string reason)
    {
        GivenTwoFlags();

        await Assert.ThrowsAsync<BadRequestException>(() => _h.Sut.ResolveFlagAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new ResolveFlagRequestDto { FlagId = "section:development", Reason = reason }));
    }

    [Fact]
    public async Task ResolveFlagAsync_TooLongOrUnknown_IsBadRequest()
    {
        GivenTwoFlags();

        await Assert.ThrowsAsync<BadRequestException>(() => _h.Sut.ResolveFlagAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new ResolveFlagRequestDto { FlagId = "section:development", Reason = new string('a', 1001) }));
        await Assert.ThrowsAsync<BadRequestException>(() => _h.Sut.ResolveFlagAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new ResolveFlagRequestDto { FlagId = "section:opening", Reason = "ổn" }));
    }

    [Fact]
    public async Task SaveChecklistAsync_PartialThenMerge_CanCompleteAllEight()
    {
        var actor = PublicStoryReviewHarness.ModeratorId;
        var id = PublicStoryReviewHarness.ItemId;
        var first = await _h.Sut.SaveChecklistAsync(actor, id,
            new PublicReviewChecklistDto { Safety = true, Image = false });

        var second = await _h.Sut.SaveChecklistAsync(actor, id, new PublicReviewChecklistDto
        {
            AgeFit = true,
            Education = true,
            Language = true,
            Copyright = true,
            Image = true,
            Audio = true,
            Interaction = true
        });

        Assert.True(first.Safety);
        Assert.False(first.Image);
        Assert.Null(first.Language);
        Assert.True(second.AllPassed);
        Assert.Equal(8, PublicReviewState.GetChecklist(_h.Items[0].Checklist).Count);
        _h.Audit.Verify(a => a.LogAsync(actor, "PublicStoryReviewChecklistSaved", nameof(ModerationItem), id,
            It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task SaveChecklistAsync_NoCriterion_IsBadRequest()
    {
        await Assert.ThrowsAsync<BadRequestException>(() => _h.Sut.SaveChecklistAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new PublicReviewChecklistDto()));
    }

    [Fact]
    public void Controller_IsRestrictedAndExposesEightEndpoints()
    {
        var authorize = typeof(PublicStoryReviewController).GetCustomAttribute<AuthorizeAttribute>();
        var methods = typeof(PublicStoryReviewController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(method => method.Name).OrderBy(name => name).ToArray();

        Assert.NotNull(authorize);
        Assert.Equal("Moderator,Administrator", authorize!.GrantedRoles());
        Assert.Equal(
            new[]
            {
                "Approve", "Compare", "GetPackage", "MarkViewed", "Reject", "RequestChanges", "ResolveFlag",
                "SaveChecklist"
            },
            methods);
    }

    [Fact]
    public async Task GetPackageAsync_EverythingDone_CanApprove()
    {
        _h.MakeApprovable();

        var package = await _h.Sut.GetPackageAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);

        Assert.True(package.CanApprove);
        Assert.Empty(package.ApproveBlockers);
    }

    [Fact]
    public async Task GetPackageAsync_IncompleteWork_ListsStableApproveBlockers()
    {
        _h.AddScene(1, 1);
        _h.Versions[0].Moderation.GrayZoneFlags = "{\"sections\":[\"development\"]}";

        var package = await _h.Sut.GetPackageAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);

        Assert.False(package.CanApprove);
        Assert.Equal(
            new[] { "views_incomplete", "flags_unresolved", "checklist_incomplete" },
            package.ApproveBlockers.Select(blocker => blocker.Code));
        Assert.Contains("An toàn", package.ApproveBlockers.Single(
            blocker => blocker.Code == ApproveBlockerCodes.ChecklistIncomplete).Message);
    }

    [Theory]
    [InlineData(StoryStatus.Rejected, "story_archived")]
    [InlineData(StoryStatus.MediaProcessing, "story_not_ready")]
    public async Task GetPackageAsync_InvalidStoryState_BlocksApprove(
        StoryStatus status, string expectedCode)
    {
        _h.MakeApprovable();
        _h.Stories[0].Status = status;

        var package = await _h.Sut.GetPackageAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);

        Assert.Equal(new[] { expectedCode }, package.ApproveBlockers.Select(blocker => blocker.Code));
    }

    [Fact]
    public async Task GetPackageAsync_OwnContent_BlocksApprove()
    {
        _h.MakeApprovable();
        _h.Items[0].CreatedByUserId = PublicStoryReviewHarness.ModeratorId;

        var package = await _h.Sut.GetPackageAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);

        Assert.Equal(new[] { "own_content" }, package.ApproveBlockers.Select(blocker => blocker.Code));
    }

    [Fact]
    public async Task ApproveAsync_MarksTheReviewedQuizHintsAsApproved()
    {
        _h.MakeApprovable();
        var quiz = new QuizItem
        {
            Id = 901, StoryVersionId = PublicStoryReviewHarness.VersionId, Type = QuizType.TrueFalse, Question = "Rùa thắng.",
            CorrectAnswer = "true", Hint = "Bé nhớ ai về đích trước nhé."
        };
        _h.Quizzes.Add(quiz);

        await ApproveDecisionAsync();

        Assert.True(_h.Quizzes.Single(x => x.Id == 901).HintApproved);
    }

    [Fact]
    public async Task ApproveAsync_AllConditionsMet_PublishesAndRecordsDecision()
    {
        _h.MakeApprovable();
        var before = DateTime.UtcNow;

        var result = await ApproveDecisionAsync();

        Assert.Equal("Approved", result.Decision);
        Assert.True(result.StoryPublished);
        Assert.Equal(ModerationItemStatus.Approved, _h.Items[0].Status);
        Assert.Equal(PublicStoryReviewHarness.ModeratorId, _h.Items[0].DecidedByUserId);
        Assert.Equal(VersionReviewStatus.Approved, _h.Versions[0].Moderation.ReviewStatus);
        Assert.True(_h.Stories[0].IsPublished);
        Assert.True(_h.Stories[0].PublishedAt >= before);
        Assert.True(_h.Stories[0].ChildVisibleAt >= before);
        Assert.Equal(StoryStatus.Ready, _h.Stories[0].Status);
        Assert.Equal(TagSource.Creator, Assert.Single(_h.StoryCategories).Source);
        Assert.Equal(1, _h.Items[0].RowVersion);
        _h.UnitOfWork.Verify(unit => unit.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
        _h.UnitOfWork.Verify(unit => unit.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ApproveAsync_ReadingMediaOnly_DoesNotRequireInteraction()
    {
        _h.MakeApprovable();
        _h.Stories[0].Scope = StoryScope.Creator;
        _h.Stories[0].Source = StorySource.Ai;
        _h.Stories[0].OutputMode = StoryOutputMode.ReadingMediaOnly;
        _h.Items[0].Checklist = PublicReviewState.MergeChecklist(_h.Items[0].Checklist,
            new Dictionary<string, bool> { [PublicReviewRequirements.Interaction] = false });

        var package = await _h.Sut.GetPackageAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);
        Assert.True(package.ReadingMediaOnly);
        Assert.Null(package.Checklist.Interaction);
        Assert.True(package.Checklist.AllPassed);
        Assert.True((await ApproveDecisionAsync()).StoryPublished);
    }

    [Fact]
    public async Task ApproveAsync_ManualReadingMediaOnly_DoesNotRequireInteraction()
    {
        _h.MakeApprovable();
        _h.Stories[0].Scope = StoryScope.Creator;
        _h.Stories[0].Source = StorySource.Manual;
        _h.Stories[0].OutputMode = StoryOutputMode.ReadingMediaOnly;
        _h.Items[0].Checklist = PublicReviewState.MergeChecklist(_h.Items[0].Checklist,
            new Dictionary<string, bool> { [PublicReviewRequirements.Interaction] = false });

        var package = await _h.Sut.GetPackageAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);
        Assert.True(package.ReadingMediaOnly);
        Assert.Null(package.Checklist.Interaction);
        Assert.True(package.Checklist.AllPassed);
        Assert.True((await ApproveDecisionAsync()).StoryPublished);
    }

    [Fact]
    public async Task LegacyManualListening_RequiresInteractionChecklistAndCanApproveAfterPassing()
    {
        _h.MakeApprovable();
        _h.Stories[0].Scope = StoryScope.Creator;
        _h.Stories[0].Source = StorySource.Manual;
        _h.Stories[0].OutputMode = StoryOutputMode.ReadingMediaOnly;
        _h.Stories[0].ReadingLevel = null;
        _h.Stories[0].ListeningTargetAge = 6;
        _h.Stories[0].ExperienceMode = "listening";
        var interaction = _h.AddListening(1, PublicStoryReviewHarness.VersionId, ListeningInteractionType.Checkpoint, 10, "Thỏ thấy gì?", "Sợ", "Vui");
        interaction.TargetAge = 6;
        _h.Items[0].Checklist = PublicReviewState.MergeChecklist(_h.Items[0].Checklist,
            new Dictionary<string, bool> { [PublicReviewRequirements.Interaction] = false });

        var package = await _h.Sut.GetPackageAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);
        Assert.False(package.ReadingMediaOnly);
        Assert.False(package.Checklist.Interaction);
        Assert.False(package.Checklist.AllPassed);
        Assert.False(package.CanApprove);
        Assert.Contains(package.ApproveBlockers, b => b.Code == ApproveBlockerCodes.ChecklistIncomplete);
        await Assert.ThrowsAsync<BadRequestException>(ApproveDecisionAsync);

        var updatedChecklist = await _h.Sut.SaveChecklistAsync(
            PublicStoryReviewHarness.ModeratorId,
            PublicStoryReviewHarness.ItemId,
            new PublicReviewChecklistDto { Interaction = true });
        Assert.True(updatedChecklist.Interaction);
        Assert.True(updatedChecklist.AllPassed);
        Assert.True((await ApproveDecisionAsync()).StoryPublished);
    }

    [Fact]
    public async Task LegacyManualListening_AllowsRequestChangesOnListeningWithoutReadingMediaOnlyVerification()
    {
        _h.AddScene(1, 1);
        _h.Stories[0].Scope = StoryScope.Creator;
        _h.Stories[0].Source = StorySource.Manual;
        _h.Stories[0].OutputMode = StoryOutputMode.ReadingMediaOnly;
        _h.Stories[0].ReadingLevel = null;
        _h.Stories[0].ListeningTargetAge = 6;
        _h.Stories[0].ExperienceMode = "listening";
        var interaction = _h.AddListening(1, PublicStoryReviewHarness.VersionId, ListeningInteractionType.Checkpoint, 10, "Thỏ thấy gì?", "Sợ", "Vui");
        interaction.TargetAge = 6;

        var request = new RequestChangesDto
        {
            GeneralNote = "Sửa câu hỏi tương tác nghe.",
            ReadingMediaOnlyVerified = false,
            Parts = [new ChangeRequestPartDto { PartType = "listening", PartId = 1, Note = "Câu hỏi chưa rõ." }]
        };

        _h.MarkAllViewed();
        var result = await RequestChangesDecisionAsync(request);

        Assert.Equal("ChangesRequested", result.Decision);
        using var feedback = JsonDocument.Parse(_h.Versions[0].Moderation.ReviewFeedback!);
        Assert.False(feedback.RootElement.GetProperty("readingMediaOnlyVerified").GetBoolean());
        Assert.Equal("listening", feedback.RootElement.GetProperty("parts")[0].GetProperty("partType").GetString());
    }

    [Fact]
    public async Task LegacyManualListening_CombinedMode_RequiresInteractionAndAllowsRejectWithoutVerification()
    {
        _h.MakeApprovable();
        _h.Stories[0].Scope = StoryScope.Creator;
        _h.Stories[0].Source = StorySource.Manual;
        _h.Stories[0].OutputMode = StoryOutputMode.ReadingMediaOnly;
        _h.Stories[0].ReadingLevel = null;
        _h.Stories[0].ListeningTargetAge = 6;
        _h.Stories[0].ExperienceMode = "combined";
        _h.Items[0].Checklist =
            "{\"safety\":true,\"ageFit\":true,\"education\":true,\"language\":true,"
            + "\"copyright\":true,\"image\":true,\"audio\":true}";
        var targetInteraction = _h.AddListening(1, PublicStoryReviewHarness.VersionId, ListeningInteractionType.Checkpoint, 10, "Bé nghe được gì?", "Mưa", "Nắng");
        targetInteraction.TargetAge = 6;
        var otherAgeInteraction = _h.AddListening(2, PublicStoryReviewHarness.VersionId, ListeningInteractionType.Checkpoint, 20, "Câu tuổi 7", "A", "B");
        otherAgeInteraction.TargetAge = 7;

        var package = await _h.Sut.GetPackageAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);
        Assert.False(package.ReadingMediaOnly);
        Assert.Null(package.Checklist.Interaction);
        Assert.False(package.Checklist.AllPassed);
        Assert.Contains(package.ApproveBlockers, b => b.Code == ApproveBlockerCodes.ChecklistIncomplete);
        Assert.Single(package.ListeningInteractions);
        Assert.Equal(1, package.ListeningInteractions[0].Id);

        var rejected = await _h.Sut.RejectAsync(
            PublicStoryReviewHarness.ModeratorId,
            PublicStoryReviewHarness.ItemId,
            new RejectRequestDto
            {
                Reason = "Tương tác nghe chưa phù hợp.",
                ViolatedParts = ["content"],
                RejectionReasons = ["self_harm"],
                ReadingMediaOnlyVerified = false
            });

        Assert.Equal("RemoveAndLock", rejected.ModerationOutcome);
        using var feedback = JsonDocument.Parse(_h.Versions[0].Moderation.ReviewFeedback!);
        Assert.False(feedback.RootElement.GetProperty("readingMediaOnlyVerified").GetBoolean());
    }

    [Fact]
    public async Task ManualReadingMediaOnlyWithReadingLevel_RemainsReadingMediaOnlyEvenIfExperienceModeIsListening()
    {
        _h.MakeApprovable();
        _h.Stories[0].Scope = StoryScope.Creator;
        _h.Stories[0].Source = StorySource.Manual;
        _h.Stories[0].OutputMode = StoryOutputMode.ReadingMediaOnly;
        _h.Stories[0].ReadingLevel = 2;
        _h.Stories[0].ListeningTargetAge = 6;
        _h.Stories[0].ExperienceMode = "listening";
        _h.Items[0].Checklist = PublicReviewState.MergeChecklist(_h.Items[0].Checklist,
            new Dictionary<string, bool> { [PublicReviewRequirements.Interaction] = false });

        var package = await _h.Sut.GetPackageAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);

        Assert.True(package.ReadingMediaOnly);
        Assert.Null(package.Checklist.Interaction);
        Assert.True(package.Checklist.AllPassed);
    }

    [Fact]
    public async Task ManualReadingModeWithNullReadingLevel_RemainsReadingMediaOnly()
    {
        _h.MakeApprovable();
        _h.Stories[0].Scope = StoryScope.Creator;
        _h.Stories[0].Source = StorySource.Manual;
        _h.Stories[0].OutputMode = StoryOutputMode.ReadingMediaOnly;
        _h.Stories[0].ReadingLevel = null;
        _h.Stories[0].ListeningTargetAge = 6;
        _h.Stories[0].ExperienceMode = "reading";
        _h.Items[0].Checklist = PublicReviewState.MergeChecklist(_h.Items[0].Checklist,
            new Dictionary<string, bool> { [PublicReviewRequirements.Interaction] = false });

        var package = await _h.Sut.GetPackageAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);

        Assert.True(package.ReadingMediaOnly);
        Assert.Null(package.Checklist.Interaction);
        Assert.True(package.Checklist.AllPassed);
    }

    [Fact]
    public async Task SaveChecklistAsync_ReadingMediaOnlyWithOnlyInteraction_ThrowsLearningNotApplicable()
    {
        _h.Stories[0].Scope = StoryScope.Creator;
        _h.Stories[0].Source = StorySource.Manual;
        _h.Stories[0].OutputMode = StoryOutputMode.ReadingMediaOnly;

        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            _h.Sut.SaveChecklistAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
                new PublicReviewChecklistDto { Interaction = true }));

        Assert.Equal("READING_MEDIA_ONLY_LEARNING_NOT_APPLICABLE", error.Message);
    }

    [Theory]
    [InlineData("quiz")]
    [InlineData("vocabulary")]
    [InlineData("listening")]
    public async Task RequestChangesAsync_ReadingMediaOnly_RejectsLearningTargets(string partType)
    {
        _h.Stories[0].Scope = StoryScope.Creator;
        _h.Stories[0].Source = StorySource.Ai;
        _h.Stories[0].OutputMode = StoryOutputMode.ReadingMediaOnly;
        var request = ValidChanges(readingMediaOnlyVerified: true);
        request.Parts[0].PartType = partType;

        var error = await Assert.ThrowsAsync<BadRequestException>(() => RequestChangesDecisionAsync(request));

        Assert.Equal("READING_MEDIA_ONLY_LEARNING_NOT_APPLICABLE", error.Message);
    }

    [Fact]
    public async Task RejectAsync_ReadingMediaOnly_RequiresVerificationAndKeepsReason()
    {
        _h.Stories[0].Scope = StoryScope.Creator;
        _h.Stories[0].Source = StorySource.Ai;
        _h.Stories[0].OutputMode = StoryOutputMode.ReadingMediaOnly;
        const string reason = "Illustration violates copyright";
        RejectRequestDto Request(bool verified) => new()
        {
            Reason = reason,
            ViolatedParts = ["illustration"],
            RejectionReasons = ["idea_deviation"],
            ReadingMediaOnlyVerified = verified
        };

        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            _h.Sut.RejectAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId, Request(false)));
        Assert.Equal("READING_MEDIA_ONLY_DECISION_VERIFICATION_REQUIRED", error.Message);

        var result = await _h.Sut.RejectAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId, Request(true));
        Assert.Equal("RemoveAndLock", result.ModerationOutcome);
        using var feedback = JsonDocument.Parse(_h.Versions[0].Moderation.ReviewFeedback!);
        Assert.Equal(reason, feedback.RootElement.GetProperty("reason").GetString());
        Assert.True(feedback.RootElement.GetProperty("readingMediaOnlyVerified").GetBoolean());
    }

    [Fact]
    public async Task GetPackageAsync_MissingOrInactiveProposedLabels_BlocksApproval()
    {
        _h.MakeApprovable();
        _h.Items[0].ProposedContentCategoryIds = null;
        var missing = await _h.Sut.GetPackageAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);
        Assert.Contains(missing.ApproveBlockers, x => x.Code == "no_labels");
        await Assert.ThrowsAsync<BadRequestException>(ApproveDecisionAsync);

        _h.Items[0].ProposedContentCategoryIds = "[5]";
        _h.ContentCategories[0].IsActive = false;
        var inactive = await _h.Sut.GetPackageAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);
        Assert.Contains(inactive.ApproveBlockers, x => x.Code == "labels_inactive");
    }

    [Fact]
    public async Task ApproveAsync_ReplacesLabelsButKeepsMatchingLink()
    {
        _h.MakeApprovable();
        var kept = new StoryCategory { Id = 1, StoryId = PublicStoryReviewHarness.StoryId, ContentCategoryId = 5, Source = TagSource.Ai };
        _h.StoryCategories.Add(kept);
        _h.StoryCategories.Add(new StoryCategory { Id = 2, StoryId = PublicStoryReviewHarness.StoryId, ContentCategoryId = 7, Source = TagSource.Moderator });
        _h.ContentCategories.Add(new ContentCategory { Id = 6, Code = "animals", IsActive = true });
        _h.Items[0].ProposedContentCategoryIds = "[5,6]";

        await ApproveDecisionAsync();

        Assert.Contains(kept, _h.StoryCategories);
        Assert.DoesNotContain(_h.StoryCategories, x => x.ContentCategoryId == 7);
        Assert.Equal(TagSource.Creator, _h.StoryCategories.Single(x => x.ContentCategoryId == 6).Source);
    }

    [Fact]
    public async Task ApproveAsync_AlreadyPublished_KeepsOriginalDates()
    {
        _h.MakeApprovable();
        var original = DateTime.UtcNow.AddDays(-30);
        _h.Stories[0].IsPublished = true;
        _h.Stories[0].PublishedAt = original;
        _h.Stories[0].ChildVisibleAt = original;

        await ApproveDecisionAsync();

        Assert.Equal(original, _h.Stories[0].PublishedAt);
        Assert.Equal(original, _h.Stories[0].ChildVisibleAt);
    }

    [Fact]
    public async Task ApproveAsync_RepublishingAfterEdit_ClearsUnpublishedAt()
    {
        _h.MakeApprovable();
        _h.Stories[0].IsPublished = false;
        _h.Stories[0].UnpublishedAt = DateTime.UtcNow.AddDays(-1);

        await ApproveDecisionAsync();

        Assert.Null(_h.Stories[0].UnpublishedAt);
    }

    [Fact]
    public async Task ApproveAsync_IncompleteViews_IsBadRequestBeforeTransaction()
    {
        _h.MakeApprovable();
        _h.Items[0].ReviewProgress = null;

        var exception = await Assert.ThrowsAsync<BadRequestException>(ApproveDecisionAsync);

        Assert.Contains("Chưa xem đủ phần bắt buộc", exception.Message);
        Assert.Equal(ModerationItemStatus.Claimed, _h.Items[0].Status);
        _h.UnitOfWork.Verify(unit => unit.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ApproveAsync_OwnContent_IsForbidden()
    {
        _h.MakeApprovable();
        _h.Stories[0].AuthorUserId = PublicStoryReviewHarness.ModeratorId;

        await Assert.ThrowsAsync<ForbiddenException>(ApproveDecisionAsync);
    }

    [Fact]
    public async Task ApproveAsync_NotifiesSubmitterAndWritesAudit()
    {
        _h.MakeApprovable();

        await ApproveDecisionAsync();

        _h.Notifications.Verify(notification => notification.CreateAsync(
            PublicStoryReviewHarness.CreatorId,
            NotificationType.ContentModerationResult,
            It.Is<string?>(payload => payload != null && payload.Contains("\"decision\":\"approved\"")),
            It.IsAny<CancellationToken>()), Times.Once);
        _h.Audit.Verify(audit => audit.LogAsync(
            PublicStoryReviewHarness.ModeratorId,
            "PublicStoryReviewApproved",
            nameof(ModerationItem),
            PublicStoryReviewHarness.ItemId,
            It.IsAny<object?>(),
            It.IsAny<object?>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ApproveAsync_InactiveSubmitter_ApprovesWithoutNotification()
    {
        _h.MakeApprovable();
        _h.Users.Single(user => user.Id == PublicStoryReviewHarness.CreatorId).Status = AccountStatus.Suspended;

        await ApproveDecisionAsync();

        Assert.Equal(ModerationItemStatus.Approved, _h.Items[0].Status);
        _h.Notifications.Verify(notification => notification.CreateAsync(
            It.IsAny<int>(), It.IsAny<NotificationType>(), It.IsAny<string?>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ApproveAsync_NotificationFailure_RollsBack()
    {
        _h.MakeApprovable();
        _h.Notifications.Setup(notification => notification.CreateAsync(
                It.IsAny<int>(), It.IsAny<NotificationType>(), It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));

        await Assert.ThrowsAsync<InvalidOperationException>(ApproveDecisionAsync);

        _h.UnitOfWork.Verify(unit => unit.RollbackTransactionAsync(CancellationToken.None), Times.Once);
        _h.UnitOfWork.Verify(unit => unit.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RequestChangesAsync_ValidStructuredFeedback_RecordsDecision()
    {
        _h.AddScene(1, 1);

        _h.MarkAllViewed();
        var result = await RequestChangesDecisionAsync(ValidChanges());

        Assert.Equal("ChangesRequested", result.Decision);
        Assert.False(result.StoryPublished);
        Assert.Equal(ModerationItemStatus.ChangesRequested, _h.Items[0].Status);
        Assert.Equal(VersionReviewStatus.ChangesRequested, _h.Versions[0].Moderation.ReviewStatus);
        using var feedback = JsonDocument.Parse(_h.Versions[0].Moderation.ReviewFeedback!);
        Assert.Equal("Cần sửa phần mở đầu.", feedback.RootElement.GetProperty("generalNote").GetString());
        Assert.Equal("scene_text", feedback.RootElement.GetProperty("parts")[0]
            .GetProperty("partType").GetString());
    }

    [Fact]
    public async Task RequestChangesAsync_OnlyViolatedParts_IsFindingsRequired()
    {
        _h.AddScene(1, 1);
        _h.MarkAllViewed();
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _h.Sut.RequestChangesAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new RequestChangesDto { GeneralNote = "Sửa", ViolatedParts = ["content"] }));
        Assert.Equal("FINDINGS_REQUIRED", ex.Message);
        Assert.Empty(_h.Findings);
    }

    [Fact]
    public async Task RequestChangesAsync_WithParts_SavesFindingsAndQuoteInFeedback()
    {
        _h.AddScene(1, 1);
        _h.Scenes[0].SceneText = "Mọi người cùng gỡ lưới.";
        _h.MarkAllViewed();
        string? payload = null;
        _h.Notifications.Setup(x => x.CreateAsync(
                It.IsAny<int>(), NotificationType.ContentModerationResult, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<int, NotificationType, string?, CancellationToken>((_, _, p, _) => payload = p);

        await _h.Sut.RequestChangesAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new RequestChangesDto
            {
                GeneralNote = "Sửa",
                Parts = [new ChangeRequestPartDto { PartType = "scene_text", PartId = 1, Quote = "cùng gỡ lưới", Note = "Thêm người lớn" }]
            });

        var finding = Assert.Single(_h.Findings);
        Assert.Equal(PublicStoryReviewHarness.ItemId, finding.ModerationItemId);
        Assert.Equal("cùng gỡ lưới", finding.Quote);
        using var feedback = JsonDocument.Parse(_h.Items[0].Feedback!);
        Assert.Equal("cùng gỡ lưới", feedback.RootElement.GetProperty("parts")[0].GetProperty("quote").GetString());
        Assert.Equal("[\"content\"]", _h.Items[0].ViolatedPartsJson);
        Assert.NotNull(payload);
        Assert.Equal(1, JsonDocument.Parse(payload!).RootElement.GetProperty("findingCount").GetInt32());
    }

    [Fact]
    public async Task RequestChangesAsync_WithSafetyFinding_StaysInformational_AndStoresSeverityInFeedback()
    {
        _h.AddScene(1, 1);
        _h.Scenes[0].SceneText = "Mọi người cùng gỡ lưới.";
        _h.Stories[0].IsPublished = true;
        _h.MarkAllViewed();

        await _h.Sut.RequestChangesAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new RequestChangesDto
            {
                GeneralNote = "Sửa",
                Parts = [new ChangeRequestPartDto
                {
                    PartType = "scene_text", PartId = 1, Quote = "cùng gỡ lưới", Note = "Nguy hiểm",
                    Severity = "Safety", SafetyReasons = ["dangerous_behavior"]
                }]
            });

        Assert.True(_h.Stories[0].IsPublished); // PublicStoryReview chỉ lưu mức độ, không gỡ truyện
        Assert.Null(_h.Items[0].RevisionDueAt);
        Assert.Equal(ModerationItemStatus.ChangesRequested, _h.Items[0].Status);
        var finding = Assert.Single(_h.Findings);
        Assert.Equal(FindingSeverity.Safety, finding.Severity);
        foreach (var json in new[] { _h.Items[0].Feedback!, _h.Versions[0].Moderation.ReviewFeedback! })
        {
            using var feedback = JsonDocument.Parse(json);
            var part = feedback.RootElement.GetProperty("parts")[0];
            Assert.Equal("Safety", part.GetProperty("severity").GetString());
            Assert.Equal("dangerous_behavior", part.GetProperty("safetyReasons")[0].GetString());
        }
    }

    [Fact]
    public async Task RejectAsync_WithParts_SavesFindings()
    {
        _h.AddScene(1, 1);
        _h.MarkAllViewed();
        await _h.Sut.RejectAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new RejectRequestDto
            {
                Reason = "Bạo lực", RejectionReasons = ["severe_violence"],
                Parts = [new ChangeRequestPartDto { PartType = "scene_image", PartId = 1, Note = "Tranh bạo lực" }]
            });
        Assert.Single(_h.Findings);
    }

    [Fact]
    public async Task RequestChangesAsync_IncompleteViews_IsBadRequestAndLeavesItemClaimed()
    {
        _h.AddScene(1, 1);
        _h.Items[0].ReviewProgress = null;

        var exception = await Assert.ThrowsAsync<BadRequestException>(
            () => RequestChangesDecisionAsync(ValidChanges()));

        Assert.Contains("Chưa xem đủ phần bắt buộc", exception.Message);
        Assert.Equal(ModerationItemStatus.Claimed, _h.Items[0].Status);
    }

    [Fact]
    public async Task RejectAsync_IncompleteViews_IsBadRequestAndLeavesStoryInReview()
    {
        _h.AddScene(1, 1);
        _h.Items[0].ReviewProgress = null;
        var originalStatus = _h.Stories[0].Status;

        var exception = await Assert.ThrowsAsync<BadRequestException>(() => _h.Sut.RejectAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new RejectRequestDto
            {
                Reason = "Moderation reason",
                ViolatedParts = ["content"],
                RejectionReasons = ["severe_violence"]
            }));

        Assert.Contains("Chưa xem đủ phần bắt buộc", exception.Message);
        Assert.Equal(originalStatus, _h.Stories[0].Status);
        Assert.Equal(ModerationItemStatus.Claimed, _h.Items[0].Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RequestChangesAsync_WithoutGeneralNote_IsBadRequest(string note)
    {
        _h.AddScene(1, 1);
        var request = ValidChanges();
        request.GeneralNote = note;

        await Assert.ThrowsAsync<BadRequestException>(() => RequestChangesDecisionAsync(request));
    }

    [Fact]
    public async Task RequestChangesAsync_NoPartsOrTooManyParts_IsBadRequest()
    {
        _h.AddScene(1, 1);
        var noParts = ValidChanges();
        noParts.Parts.Clear();
        var tooMany = ValidChanges();
        tooMany.Parts = Enumerable.Range(0, 51)
            .Select(_ => new ChangeRequestPartDto { PartType = "metadata", Note = "x" }).ToList();

        await Assert.ThrowsAsync<BadRequestException>(() => RequestChangesDecisionAsync(noParts));
        await Assert.ThrowsAsync<BadRequestException>(() => RequestChangesDecisionAsync(tooMany));
    }

    [Theory]
    [InlineData("stop_point", 1)]
    [InlineData("character_card", 1)]
    [InlineData("summary", 1)]
    [InlineData("banana", 1)]
    [InlineData("scene_text", 999)]
    [InlineData("metadata", 5)]
    public async Task RequestChangesAsync_UnsupportedTypeOrInvalidPosition_IsBadRequest(
        string partType, int? partId)
    {
        _h.AddScene(1, 1);
        var request = ValidChanges();
        request.Parts[0] = new ChangeRequestPartDto
        { PartType = partType, PartId = partId, Note = "x" };

        await Assert.ThrowsAsync<BadRequestException>(() => RequestChangesDecisionAsync(request));
    }

    [Fact]
    public async Task RequestChangesAsync_AcceptsAllSupportedPositionTypes()
    {
        _h.AddScene(1, 1);
        _h.Quizzes.Add(new QuizItem
        { Id = 3, StoryVersionId = PublicStoryReviewHarness.VersionId, Question = "?" });
        _h.Vocabulary.Add(new StoryVocabulary
        {
            Id = 4,
            StoryVersionId = PublicStoryReviewHarness.VersionId,
            Term = "a",
            Definition = "b"
        });
        var request = new RequestChangesDto
        {
            GeneralNote = "Sửa nhiều phần.",
            Parts = new List<ChangeRequestPartDto>
            {
                new() { PartType = "scene_image", PartId = 1, Note = "ảnh" },
                new() { PartType = "scene_audio", PartId = 1, Note = "audio" },
                new() { PartType = "quiz", PartId = 3, Note = "quiz" },
                new() { PartType = "vocabulary", PartId = 4, Note = "từ" },
                new() { PartType = "metadata", Note = "metadata" }
            }
        };

        _h.MarkAllViewed();
        var result = await RequestChangesDecisionAsync(request);

        Assert.Equal("ChangesRequested", result.Decision);
    }

    [Fact]
    public async Task RejectAsync_RefundsTheCreatorsSubmissionCredit()
    {
        _h.AddScene(1, 1);
        var lot = _h.GivenSubmissionCreditPaidBy(PublicStoryReviewHarness.ItemId);

        _h.MarkAllViewed();
        await RejectDecisionAsync("Nội dung chưa phù hợp với độ tuổi.");

        Assert.Equal(5, lot.Remaining);
        Assert.NotNull(Assert.Single(_h.CreditUsages).RefundedAt);
    }

    [Fact]
    public async Task RequestChangesAsync_KeepsTheSubmissionCreditSpent()
    {
        _h.AddScene(1, 1);
        var lot = _h.GivenSubmissionCreditPaidBy(PublicStoryReviewHarness.ItemId);

        _h.MarkAllViewed();
        await RequestChangesDecisionAsync(ValidChanges());

        Assert.Equal(4, lot.Remaining);
        Assert.Null(Assert.Single(_h.CreditUsages).RefundedAt);
    }

    [Fact]
    public async Task RejectAsync_WithReason_RemovesAndLocksStory()
    {
        _h.AddScene(1, 1);
        var unpublishedAt = DateTime.UtcNow.AddDays(-10);
        _h.Stories[0].UnpublishedAt = unpublishedAt;
        _h.Stories[0].IsPublished = true;
        _h.Stories[0].PublishedAt = DateTime.UtcNow.AddDays(-5);
        _h.Stories[0].ChildVisibleAt = DateTime.UtcNow.AddDays(-5);

        _h.MarkAllViewed();
        var result = await RejectDecisionAsync("Bản mới vi phạm bản quyền.");

        Assert.Equal("Rejected", result.Decision);
        Assert.False(result.StoryPublished);
        Assert.Equal("RemoveAndLock", result.ModerationOutcome);
        Assert.False(_h.Stories[0].IsPublished);
        Assert.Null(_h.Stories[0].ChildVisibleAt);
        Assert.NotNull(_h.Stories[0].ArchivedAt);
        Assert.Equal(unpublishedAt, _h.Stories[0].UnpublishedAt);
        Assert.Equal(ArchivedReason.Inappropriate, _h.Stories[0].ArchivedReason);
        Assert.Equal(StoryModerationOutcome.RemoveAndLock, _h.Stories[0].ModerationOutcome);
        Assert.Equal(PublicStoryReviewHarness.VersionId, _h.Stories[0].ModerationTargetVersionId);
        Assert.Equal(ModerationItemStatus.Rejected, _h.Items[0].Status);
        Assert.Equal("RemoveAndLock", _h.Items[0].DecisionOutcome);
        Assert.Equal(VersionReviewStatus.Rejected, _h.Versions[0].Moderation.ReviewStatus);
        Assert.Equal(StoryStatus.Rejected, _h.Stories[0].Status);
        using var feedback = JsonDocument.Parse(_h.Versions[0].Moderation.ReviewFeedback!);
        Assert.Equal("Bản mới vi phạm bản quyền.", feedback.RootElement.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task RejectAsync_WithViolatedPartsAndArchiveReason_StoresDecisionAndClosesOtherOpenReviews()
    {
        _h.AddScene(1, 1);
        _h.Items.Add(new ModerationItem
        {
            Id = 101,
            ItemType = ModerationItemType.PublicStoryReview,
            Status = ModerationItemStatus.Pending,
            StoryId = PublicStoryReviewHarness.StoryId,
            StoryVersionId = PublicStoryReviewHarness.VersionId
        });

        _h.MarkAllViewed();
        var result = await _h.Sut.RejectAsync(
            PublicStoryReviewHarness.ModeratorId,
            PublicStoryReviewHarness.ItemId,
            new RejectRequestDto
            {
                Reason = "Sao chép nội dung",
                ViolatedParts = ["content", "cover", "content"],
                RejectionReasons = ["social_vices", "social_vices", "misinformation"],
                TargetVersionId = PublicStoryReviewHarness.VersionId,
                ArchiveReason = ArchivedReason.Copyright
            });

        Assert.Equal(ArchivedReason.Copyright, _h.Stories[0].ArchivedReason);
        Assert.Equal(["content", "cover"], result.ViolatedParts);
        Assert.Equal(["content", "cover"], StoryModerationParts.Parse(_h.Stories[0].ViolatedPartsJson));
        Assert.Equal(ModerationItemStatus.Withdrawn, _h.Items.Single(x => x.Id == 101).Status);
        using var feedback = JsonDocument.Parse(_h.Items[0].Feedback!);
        Assert.Equal(new string?[] { "social_vices", "misinformation" }, feedback.RootElement.GetProperty("rejectionReasons")
            .EnumerateArray().Select(x => x.GetString()).ToArray());
    }

    [Fact]
    public async Task RejectAsync_WithRejectionReasonsOnly_RemovesAndLocksWithoutViolatedParts()
    {
        _h.AddScene(1, 1);
        _h.MarkAllViewed();

        await _h.Sut.RejectAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new RejectRequestDto { Reason = "Nội dung lệch ý tưởng", RejectionReasons = ["idea_deviation"] });

        Assert.Equal(ModerationItemStatus.Rejected, _h.Items[0].Status);
        Assert.Empty(StoryModerationParts.Parse(_h.Stories[0].ViolatedPartsJson));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not_a_reason")]
    public async Task RejectAsync_MissingOrUnknownRejectionReason_LeavesStoryInReview(string? code)
    {
        _h.AddScene(1, 1);
        _h.MarkAllViewed();
        var originalStatus = _h.Stories[0].Status;

        await Assert.ThrowsAsync<BadRequestException>(() => _h.Sut.RejectAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new RejectRequestDto
            {
                Reason = "Moderation reason",
                ViolatedParts = ["content"],
                RejectionReasons = code == null ? null : [code]
            }));

        Assert.Equal(originalStatus, _h.Stories[0].Status);
        Assert.Equal(ModerationItemStatus.Claimed, _h.Items[0].Status);
    }

    [Fact]
    public async Task RequestChangesAsync_WithPartsAndExplicitTargetVersion_RecordsOutcomeAndVersion()
    {
        _h.AddScene(1, 1);
        var v2 = _h.CloneVersion(PublicStoryReviewHarness.VersionId, 51);

        _h.MarkAllViewed();
        var result = await RequestChangesDecisionAsync(new RequestChangesDto
        {
            GeneralNote = "Cần sửa ảnh bìa và audio.",
            Parts =
            [
                new ChangeRequestPartDto { PartType = "cover", Note = "Ảnh bìa" },
                new ChangeRequestPartDto { PartType = "scene_audio", PartId = 1, Note = "Audio" }
            ],
            TargetVersionId = v2.Id
        });

        Assert.Equal("RequestEditAndResubmit", result.ModerationOutcome);
        Assert.Equal(["cover", "audio"], result.ViolatedParts);
        Assert.Equal(v2.Id, result.TargetVersionId);
        Assert.Equal(StoryModerationOutcome.RequestEditAndResubmit, _h.Stories[0].ModerationOutcome);
        Assert.Equal(v2.Id, _h.Stories[0].ModerationTargetVersionId);
        Assert.Equal(VersionReviewStatus.ChangesRequested, v2.Moderation.ReviewStatus);
        Assert.Equal(VersionReviewStatus.ChangesRequested, _h.Versions[0].Moderation.ReviewStatus);
    }

    [Fact]
    public async Task RequestChangesAsync_InvalidViolatedPartOrForeignTargetVersion_IsBadRequest()
    {
        _h.AddScene(1, 1);
        await Assert.ThrowsAsync<BadRequestException>(() => RequestChangesDecisionAsync(new RequestChangesDto
        {
            GeneralNote = "Cần sửa.",
            Parts = [new ChangeRequestPartDto { PartType = "invalid_part", Note = "x" }]
        }));
        await Assert.ThrowsAsync<BadRequestException>(() => RequestChangesDecisionAsync(new RequestChangesDto
        {
            GeneralNote = "Cần sửa.",
            Parts = [new ChangeRequestPartDto { PartType = "metadata", Note = "Sửa" }],
            TargetVersionId = 9999
        }));
    }

    [Fact]
    public async Task ApproveAsync_ClearsViolatedPartsAndSetsApprovedOutcome()
    {
        _h.MakeApprovable();
        _h.Stories[0].ModerationOutcome = StoryModerationOutcome.RequestEditAndResubmit;
        _h.Stories[0].ViolatedPartsJson = "[\"content\"]";

        var result = await ApproveDecisionAsync();

        Assert.Equal("Approved", result.ModerationOutcome);
        Assert.Equal(StoryModerationOutcome.Approved, _h.Stories[0].ModerationOutcome);
        Assert.Null(_h.Stories[0].ViolatedPartsJson);
        Assert.Equal(PublicStoryReviewHarness.VersionId, _h.Stories[0].ModerationTargetVersionId);
        Assert.Equal("Approved", _h.Items[0].DecisionOutcome);
    }

    [Fact]
    public async Task ApproveAsync_RemovedAndLockedStory_Throws409StoryRemovedAndLocked()
    {
        _h.MakeApprovable();
        _h.Stories[0].ModerationOutcome = StoryModerationOutcome.RemoveAndLock;
        _h.Stories[0].ArchivedAt = DateTime.UtcNow.AddMinutes(-5);
        _h.Stories[0].Status = StoryStatus.Rejected;

        var ex = await Assert.ThrowsAsync<ConflictException>(ApproveDecisionAsync);
        Assert.Equal("STORY_REMOVED_AND_LOCKED", ex.ErrorCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RejectAsync_WithoutReason_IsBadRequest(string reason)
    {
        _h.AddScene(1, 1);

        await Assert.ThrowsAsync<BadRequestException>(() => RejectDecisionAsync(reason));
        Assert.Equal(ModerationItemStatus.Claimed, _h.Items[0].Status);
    }

    [Fact]
    public async Task RejectAsync_TooLongReason_IsBadRequest()
    {
        _h.AddScene(1, 1);

        await Assert.ThrowsAsync<BadRequestException>(() => RejectDecisionAsync(new string('a', 1001)));
    }

    private void GivenPreviousRoundFinding(int findingId = 900)
    {
        _h.Items.Add(new ModerationItem
        {
            Id = 90, ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.ChangesRequested,
            StoryId = PublicStoryReviewHarness.StoryId, StoryVersionId = PublicStoryReviewHarness.VersionId, DecidedAt = DateTime.UtcNow.AddDays(-1)
        });
        _h.Items[0].IsResubmission = true;
        _h.Items[0].PreviousItemId = 90;
        _h.Findings.Add(new ModerationReviewFinding
        {
            Id = findingId, ModerationItemId = 90, StoryId = PublicStoryReviewHarness.StoryId, StoryVersionId = PublicStoryReviewHarness.VersionId,
            PartType = "metadata", Note = "Đổi tiêu đề", TargetSnapshotJson = "{}", CreatedByUserId = PublicStoryReviewHarness.ModeratorId,
            CreatorResponse = FindingCreatorResponse.Fixed
        });
    }

    [Fact]
    public async Task GetPackageAsync_Resubmission_IncludesPreviousFindingsWithCreatorResponse()
    {
        _h.AddScene(1, 1);
        GivenPreviousRoundFinding();
        var package = await _h.Sut.GetPackageAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);
        var previous = Assert.Single(package.PreviousFindings);
        Assert.Equal(FindingCreatorResponse.Fixed, previous.CreatorResponse);
        Assert.Empty(package.Findings);
    }

    [Fact]
    public async Task GetPackageAsync_FirstSubmission_HasNoFindings()
    {
        _h.AddScene(1, 1);
        var package = await _h.Sut.GetPackageAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);
        Assert.Empty(package.Findings);
        Assert.Empty(package.PreviousFindings);
    }

    [Fact]
    public async Task GetPackageAsync_DecidedItem_ExposesOwnFindings()
    {
        _h.AddScene(1, 1);
        _h.Findings.Add(new ModerationReviewFinding
        {
            Id = 901, ModerationItemId = PublicStoryReviewHarness.ItemId, StoryId = PublicStoryReviewHarness.StoryId,
            StoryVersionId = PublicStoryReviewHarness.VersionId, PartType = "metadata", Note = "Đổi tiêu đề",
            TargetSnapshotJson = "{}", CreatedByUserId = PublicStoryReviewHarness.ModeratorId
        });
        var package = await _h.Sut.GetPackageAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);
        Assert.Equal(901, Assert.Single(package.Findings).Id);
        Assert.Empty(package.PreviousFindings);
    }

    [Fact]
    public async Task GetPackageAsync_PreviousFindings_SignMediaAndResolveCoverForModerator()
    {
        _h.AddScene(1, 1);
        UseStoragePaths();
        GivenPreviousRoundFinding();
        var image = _h.Findings.Single();
        image.PartType = "scene_image";
        image.TargetSnapshotJson = "{\"sceneIndex\":1,\"mediaAssetId\":7,\"url\":\"stories/10/scene-1.png\"}";
        _h.Findings.Add(new ModerationReviewFinding
        {
            Id = 901, ModerationItemId = 90, StoryId = PublicStoryReviewHarness.StoryId, StoryVersionId = PublicStoryReviewHarness.VersionId,
            PartType = "cover", Note = "Bìa tối", CreatedByUserId = PublicStoryReviewHarness.ModeratorId,
            TargetSnapshotJson = "{\"coverImageUrl\":\"scene:7#crop=1\"}"
        });
        var storage = new Mock<StoryPlatform.Application.Features.MediaStorage.Interfaces.IMediaStorage>();
        storage.Setup(x => x.GetSignedUrlAsync(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string p, TimeSpan _, CancellationToken _) => $"https://signed.test/{p}");
        var covers = new Mock<StoryPlatform.Application.Features.Stories.Interfaces.IStoryCoverResolver>();
        covers.Setup(x => x.ResolveOriginalAsync(It.IsAny<IEnumerable<string?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Func<string?, string?>)(value => value == "scene:7#crop=1" ? "https://cover.test/7?crop=1" : value));
        var sut = new StoryPlatform.Application.Features.Moderation.Services.PublicStoryReviewService(
            _h.UnitOfWork.Object, _h.Audit.Object, _h.Notifications.Object, storage.Object, _h.Quota, coverResolver: covers.Object);

        var package = await sut.GetPackageAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);

        Assert.Equal(2, package.PreviousFindings.Count);
        Assert.Equal("https://signed.test/stories/10/scene-1.png",
            package.PreviousFindings.Single(x => x.PartType == "scene_image").Snapshot.GetProperty("url").GetString());
        Assert.Equal("https://cover.test/7?crop=1",
            package.PreviousFindings.Single(x => x.PartType == "cover").Snapshot.GetProperty("coverImageUrl").GetString());
        Assert.Contains("stories/10/scene-1.png", image.TargetSnapshotJson); // bản lưu trong DB giữ nguyên
    }

    [Fact]
    public async Task ApproveAsync_PreviousFindingsWithoutVerdicts_IsBadRequest()
    {
        _h.MakeApprovable();
        GivenPreviousRoundFinding();
        var ex = await Assert.ThrowsAsync<BadRequestException>(() =>
            _h.Sut.ApproveAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId));
        Assert.Equal("FINDING_VERDICTS_INCOMPLETE", ex.Message);
    }

    [Fact]
    public async Task ApproveAsync_AllPassed_RecordsVerdicts()
    {
        _h.MakeApprovable();
        GivenPreviousRoundFinding();
        await _h.Sut.ApproveAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new ApproveRequestDto { FindingVerdicts = [new FindingVerdictDto { FindingId = 900, Verdict = FindingVerdict.Passed }] });
        Assert.Equal(FindingVerdict.Passed, _h.Findings.Single().Verdict);
    }

    [Fact]
    public async Task RequestChangesAsync_NotPassedOnly_CarriesFindingWithoutNewParts()
    {
        _h.AddScene(1, 1);
        _h.MarkAllViewed();
        GivenPreviousRoundFinding();
        await _h.Sut.RequestChangesAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new RequestChangesDto
            {
                GeneralNote = "Chưa sửa xong",
                FindingVerdicts = [new FindingVerdictDto { FindingId = 900, Verdict = FindingVerdict.NotPassed }]
            });
        var carried = _h.Findings.Single(f => f.ModerationItemId == PublicStoryReviewHarness.ItemId);
        Assert.Equal(900, carried.PreviousFindingId);
        Assert.Equal("[\"content\"]", _h.Items[0].ViolatedPartsJson);
    }

    [Fact]
    public async Task RejectAsync_PreviousFindings_RecordsVerdictsAndCreatesNoNewFindings()
    {
        _h.AddScene(1, 1);
        _h.MarkAllViewed();
        GivenPreviousRoundFinding();
        await _h.Sut.RejectAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new RejectRequestDto
            {
                Reason = "Vi phạm nghiêm trọng",
                RejectionReasons = ["severe_violence"],
                FindingVerdicts = [new FindingVerdictDto { FindingId = 900, Verdict = FindingVerdict.NotPassed }]
            });
        var finding = Assert.Single(_h.Findings);
        Assert.Equal(FindingVerdict.NotPassed, finding.Verdict);
        Assert.Equal(PublicStoryReviewHarness.ModeratorId, finding.VerdictByUserId);
    }

    [Fact]
    public async Task RequestChangesAsync_AllPassedAndNoNewParts_IsFindingsRequiredAndVerdictsNotSaved()
    {
        _h.AddScene(1, 1);
        _h.MarkAllViewed();
        GivenPreviousRoundFinding();
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _h.Sut.RequestChangesAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new RequestChangesDto
            {
                GeneralNote = "Đã ổn",
                FindingVerdicts = [new FindingVerdictDto { FindingId = 900, Verdict = FindingVerdict.Passed }]
            }));
        Assert.Equal("FINDINGS_REQUIRED", ex.Message);
        Assert.Null(_h.Findings.Single().Verdict);
    }

    [Fact]
    public async Task ApproveAsync_BlockedByOtherCondition_DoesNotRecordVerdicts()
    {
        GivenPreviousRoundFinding();
        await Assert.ThrowsAsync<BadRequestException>(() => _h.Sut.ApproveAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new ApproveRequestDto { FindingVerdicts = [new FindingVerdictDto { FindingId = 900, Verdict = FindingVerdict.Passed }] }));
        Assert.Null(_h.Findings.Single().Verdict);
    }

    private Task<PublicReviewDecisionResultDto> ApproveDecisionAsync() =>
        _h.Sut.ApproveAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);

    private Task<PublicReviewDecisionResultDto> RequestChangesDecisionAsync(RequestChangesDto request) =>
        _h.Sut.RequestChangesAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId, request);

    private Task<PublicReviewDecisionResultDto> RejectDecisionAsync(string reason) =>
        _h.Sut.RejectAsync(
            PublicStoryReviewHarness.ModeratorId,
            PublicStoryReviewHarness.ItemId,
            new RejectRequestDto { Reason = reason, ViolatedParts = ["content"], RejectionReasons = ["severe_violence"] });

    private static RequestChangesDto ValidChanges(bool readingMediaOnlyVerified = false) => new()
    {
        ReadingMediaOnlyVerified = readingMediaOnlyVerified,
        GeneralNote = "Cần sửa phần mở đầu.",
        Parts = new List<ChangeRequestPartDto>
        {
            new() { PartType = "scene_text", PartId = 1, Note = "Viết rõ hơn." }
        }
    };

    [Fact]
    public void StateUpdates_PreserveUnknownJsonProperties()
    {
        var progress = PublicReviewState.AddViewed("{\"future\":1}", "scene", 2);
        var flags = PublicReviewState.AddResolvedFlag("{\"future\":1}",
            new ResolvedFlag("section:x", "ổn", 11, DateTime.UtcNow));
        var checklist = PublicReviewState.MergeChecklist("{\"future\":1}",
            new Dictionary<string, bool> { ["safety"] = true });

        Assert.Contains("\"future\":1", progress);
        Assert.Contains("\"future\":1", flags);
        Assert.Contains("\"future\":1", checklist);
    }

    [Fact]
    public async Task GetPackageAsync_Resubmission_ReturnsPreviousModeratorAndReviewHistory()
    {
        var previousVersion = _h.CloneVersion(PublicStoryReviewHarness.VersionId, 49);
        var previous = new ModerationItem
        {
            Id = 90,
            ItemType = ModerationItemType.PublicStoryReview,
            Status = ModerationItemStatus.ChangesRequested,
            StoryId = PublicStoryReviewHarness.StoryId,
            StoryVersionId = previousVersion.Id,
            CreatedByUserId = PublicStoryReviewHarness.CreatorId,
            DecidedByUserId = PublicStoryReviewHarness.ModeratorId,
            DecidedAt = DateTime.UtcNow.AddDays(-1),
            DecisionReason = "Cần sửa phần kết.",
            Feedback = "{\"parts\":[]}"
        };
        _h.Items.Add(previous);
        _h.Items[0].IsResubmission = true;
        _h.Items[0].PreviousItemId = previous.Id;

        var package = await _h.Sut.GetPackageAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);

        Assert.Equal("Nguyen Thi Lan", package.PreviousModeratorName);
        var history = Assert.Single(package.ReviewHistory);
        Assert.Equal(previous.Id, history.ItemId);
        Assert.Equal("ChangesRequested", history.Decision);
        Assert.Equal("Nguyen Thi Lan", history.DecidedByName);
        Assert.Equal("Cần sửa phần kết.", history.Reason);
    }

    [Fact]
    public async Task CompareAsync_Previous_ReturnsDiffAndWritesAudit()
    {
        var previousVersion = _h.CloneVersion(PublicStoryReviewHarness.VersionId, 49);
        previousVersion.Content = "Mở đầu cũ. Kết thúc.";
        var previous = new ModerationItem
        {
            Id = 90,
            ItemType = ModerationItemType.PublicStoryReview,
            Status = ModerationItemStatus.Rejected,
            StoryId = PublicStoryReviewHarness.StoryId,
            StoryVersionId = previousVersion.Id,
            CreatedByUserId = PublicStoryReviewHarness.CreatorId,
            DecidedByUserId = PublicStoryReviewHarness.ModeratorId,
            DecidedAt = DateTime.UtcNow.AddHours(-2)
        };
        _h.Items.Add(previous);
        _h.Items[0].IsResubmission = true;
        _h.Items[0].PreviousItemId = previous.Id;

        var result = await _h.Sut.CompareAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId, "previous");

        Assert.Equal("previous", result.Against);
        Assert.Equal(previousVersion.Id, result.BaseVersionId);
        Assert.False(result.IsIdentical);
        _h.Audit.Verify(audit => audit.LogAsync(
            PublicStoryReviewHarness.ModeratorId, "PublicStoryReviewCompared", nameof(ModerationItem),
            PublicStoryReviewHarness.ItemId, null, It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CompareAsync_Previous_LabelsOnlyResubmission_MarksMetadataFindingChanged()
    {
        // Bị trả về vì nhãn thì Creator gửi lại đúng phiên bản cũ, chỉ khác bộ nhãn đề xuất.
        GivenPreviousRoundFinding();
        _h.ContentCategories.Add(new ContentCategory
            { Id = 6, Code = "kindness", DisplayName = "Lòng tốt", Group = ContentCategoryGroup.LifeValue, IsActive = true });
        _h.Items.Single(item => item.Id == 90).ProposedContentCategoryIds = "[5]";
        _h.Items[0].ProposedContentCategoryIds = "[5,6]";

        var result = await _h.Sut.CompareAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId, "previous");

        var mark = Assert.Single(result.FindingMarks);
        Assert.Equal(FindingChangeMarker.Changed, mark.Status);
        Assert.False(mark.FixedButUnchanged);
        Assert.Equal("Nhãn nội dung · Tình bạn", mark.Before);
        Assert.Equal("Nhãn nội dung · Tình bạn, Lòng tốt", mark.After);
        Assert.Contains("labels", result.ChangedFields);
        Assert.False(result.IsIdentical);
    }

    [Fact]
    public async Task CompareAsync_Previous_DescriptionOnlyChange_MarksMetadataFindingChanged()
    {
        GivenPreviousRoundFinding();
        _h.Findings.Single().TargetSnapshotJson = "{\"description\":\"Mô tả cũ.\"}";
        _h.Stories.Single().Description = "Mô tả mới.";

        var result = await _h.Sut.CompareAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId, "previous");

        var mark = Assert.Single(result.FindingMarks);
        Assert.Equal((FindingChangeMarker.Changed, false), (mark.Status, mark.FixedButUnchanged));
        Assert.Equal("Mô tả truyện · Mô tả cũ.", mark.Before);
        Assert.Equal("Mô tả truyện · Mô tả mới.", mark.After);
        Assert.False(result.IsIdentical);
    }

    [Theory]
    [InlineData("[5]")]
    [InlineData(null)] // Yêu cầu cũ chưa lưu nhãn: không có gì để so, không được báo là đã đổi.
    public async Task CompareAsync_Previous_LabelsNotChanged_StillWarnsFixedButUnchanged(string? previousLabels)
    {
        GivenPreviousRoundFinding();
        _h.Items.Single(item => item.Id == 90).ProposedContentCategoryIds = previousLabels;

        var result = await _h.Sut.CompareAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId, "previous");

        var mark = Assert.Single(result.FindingMarks);
        Assert.Equal(FindingChangeMarker.Unchanged, mark.Status);
        Assert.True(mark.FixedButUnchanged);
        Assert.True(result.IsIdentical);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(48)]
    public async Task CompareAsync_Previous_ContentReportItem_UsesTargetVersion(int? displayedVersionId)
    {
        // Mục báo cáo nội dung: bản được so sánh là TargetVersionId, không phải bản đang hiển thị (StoryVersionId).
        var target = _h.CloneVersion(PublicStoryReviewHarness.VersionId, 49);
        target.Content = "Mở đầu cũ. Kết thúc.";
        var displayed = displayedVersionId is int id ? _h.CloneVersion(PublicStoryReviewHarness.VersionId, id) : null;
        var previous = new ModerationItem
        {
            Id = 90,
            ItemType = ModerationItemType.ContentReport,
            Status = ModerationItemStatus.ChangesRequested,
            StoryId = PublicStoryReviewHarness.StoryId,
            StoryVersionId = displayed?.Id,
            TargetVersionId = target.Id,
            DecidedByUserId = PublicStoryReviewHarness.ModeratorId,
            DecidedAt = DateTime.UtcNow.AddHours(-2)
        };
        _h.Items.Add(previous);
        _h.Items[0].IsResubmission = true;
        _h.Items[0].PreviousItemId = previous.Id;

        var result = await _h.Sut.CompareAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId, "previous");

        Assert.Equal(target.Id, result.BaseVersionId);
    }

    [Fact]
    public async Task CompareAsync_Public_UsesLatestApprovedVersion()
    {
        var older = _h.CloneVersion(PublicStoryReviewHarness.VersionId, 48);
        older.Moderation.ReviewStatus = VersionReviewStatus.Approved;
        older.Moderation.ReviewedAt = DateTime.UtcNow.AddDays(-2);
        var latest = _h.CloneVersion(PublicStoryReviewHarness.VersionId, 49);
        latest.Moderation.ReviewStatus = VersionReviewStatus.Approved;
        latest.Moderation.ReviewedAt = DateTime.UtcNow.AddDays(-1);

        var result = await _h.Sut.CompareAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId, "public");

        Assert.Equal(latest.Id, result.BaseVersionId);
        Assert.Equal("public", result.Against);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("other")]
    public async Task CompareAsync_InvalidTarget_IsBadRequest(string? against)
    {
        await Assert.ThrowsAsync<BadRequestException>(() => _h.Sut.CompareAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId, against));
    }

    [Fact]
    public async Task CompareAsync_PreviousWithoutPreviousItem_IsBadRequest()
    {
        await Assert.ThrowsAsync<BadRequestException>(() => _h.Sut.CompareAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId, "previous"));
    }

    [Fact]
    public async Task Decide_RowVersionChanged_ThrowsConflict()
    {
        _h.MakeApprovable();
        _h.Items[0].RowVersion = 1;

        var eventRepo = new Mock<StoryPlatform.Application.Abstractions.Persistence.IGenericRepository<Event>>();
        eventRepo.Setup(r => r.FindAsync(
                It.IsAny<System.Linq.Expressions.Expression<Func<Event, bool>>>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<Event>());
        var subRepo = new Mock<StoryPlatform.Application.Abstractions.Persistence.IGenericRepository<EventSubmission>>();
        subRepo.Setup(r => r.FindAsync(
                It.IsAny<System.Linq.Expressions.Expression<Func<EventSubmission, bool>>>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<EventSubmission>());
        _h.UnitOfWork.Setup(u => u.Repository<Event>()).Returns(eventRepo.Object);
        _h.UnitOfWork.Setup(u => u.Repository<EventSubmission>()).Returns(subRepo.Object);

        var inTx = false;
        _h.UnitOfWork.Setup(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()))
            .Callback(() => inTx = true)
            .Returns(Task.CompletedTask);
        var itemRepo = Mock.Get(_h.UnitOfWork.Object.Repository<ModerationItem>());
        itemRepo.Setup(r => r.FirstOrDefaultAsync(
                It.IsAny<System.Linq.Expressions.Expression<Func<ModerationItem, bool>>>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => inTx
                ? new ModerationItem
                {
                    Id = PublicStoryReviewHarness.ItemId,
                    Status = ModerationItemStatus.Claimed,
                    ClaimedByUserId = PublicStoryReviewHarness.ModeratorId,
                    ClaimedAt = DateTime.UtcNow,
                    RowVersion = 2
                }
                : _h.Items[0]);

        await Assert.ThrowsAsync<ConflictException>(() => ApproveDecisionAsync());
    }

    private void GivenTwoFlags()
    {
        _h.Versions[0].Moderation.GrayZoneFlags =
            "{\"sections\":[\"development\",\"ending\"],\"reason\":\"safety_review\"}";
    }

    private void GivenCategories()
    {
        _h.ContentCategories.Clear();
        _h.ContentCategories.Add(new ContentCategory
        { Id = 5, Code = "friendship", DisplayName = "Tình bạn", IsActive = true });
        _h.ContentCategories.Add(new ContentCategory
        { Id = 6, Code = "animals", DisplayName = "Động vật", IsActive = true });
        _h.ContentCategories.Add(new ContentCategory
        { Id = 7, Code = "old", DisplayName = "Cũ", IsActive = false });
        _h.StoryCategories.Add(new StoryCategory
        {
            Id = 1,
            StoryId = PublicStoryReviewHarness.StoryId,
            ContentCategoryId = 5,
            Source = TagSource.Ai
        });
    }

    [Fact]
    public async Task CompareAsync_Previous_AddsMarksForThePreviousRoundFindings()
    {
        var previousVersion = _h.CloneVersion(PublicStoryReviewHarness.VersionId, 49);
        previousVersion.Title = "Tên cũ";
        previousVersion.Moderation.ReviewStatus = VersionReviewStatus.Approved;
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
}
