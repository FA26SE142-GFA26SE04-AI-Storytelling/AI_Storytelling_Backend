using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Moq;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.CreatorAssistance.Services;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Application.Features.Stories.DTOs;
using StoryPlatform.Application.Features.Stories.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.Moderation;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Moderation;

public sealed class Wave1StoryLockEnforcementTests
{
    [Fact]
    public async Task CreatorPublicationGuard_DistinguishesRemovedAndLocked_FromSelfRejectedDraft()
    {
        var h = new PublicStoryReviewHarness();
        h.Items.Clear();

        // Self-rejected AI draft (ArchivedAt == null, ArchivedReason == null, ModerationOutcome == None)
        h.Stories[0].Status = StoryStatus.Rejected;
        h.Stories[0].ArchivedAt = null;
        h.Stories[0].ArchivedReason = null;
        h.Stories[0].ModerationOutcome = StoryModerationOutcome.None;

        Assert.False(StoryModerationPolicy.IsRemovedAndLocked(h.Stories[0]));
        var selfRejectedEx = await Assert.ThrowsAsync<ConflictException>(() =>
            CreatorPublicationGuard.EnsureWritableAsync(h.UnitOfWork.Object, PublicStoryReviewHarness.StoryId, null, default));
        Assert.Equal("CREATOR_PUBLICATION_LOCKED", selfRejectedEx.Message);

        // Legacy archived story (ModerationOutcome == None, ArchivedAt != null)
        h.Stories[0].ArchivedAt = DateTime.UtcNow.AddDays(-1);
        Assert.True(StoryModerationPolicy.IsRemovedAndLocked(h.Stories[0]));
        var legacyEx = await Assert.ThrowsAsync<ConflictException>(() =>
            CreatorPublicationGuard.EnsureWritableAsync(h.UnitOfWork.Object, PublicStoryReviewHarness.StoryId, null, default));
        Assert.Equal("STORY_REMOVED_AND_LOCKED", legacyEx.ErrorCode);

        // Wave 1 RemoveAndLock story
        h.Stories[0].ArchivedAt = null;
        h.Stories[0].Status = StoryStatus.Ready;
        h.Stories[0].ModerationOutcome = StoryModerationOutcome.RemoveAndLock;
        Assert.True(StoryModerationPolicy.IsRemovedAndLocked(h.Stories[0]));
        var lockEx = await Assert.ThrowsAsync<ConflictException>(() =>
            CreatorPublicationGuard.EnsureWritableAsync(h.UnitOfWork.Object, PublicStoryReviewHarness.StoryId, null, default));
        Assert.Equal("STORY_REMOVED_AND_LOCKED", lockEx.ErrorCode);
    }

    [Fact]
    public async Task DirectApiCalls_OnRemovedAndLockedStory_Return409StoryRemovedAndLocked_AndSyncDraftSummary()
    {
        await using var host = await ParentManualApiFlowTests.ApiHost.StartAsync();
        var story = new Story
        {
            Id = 500,
            Scope = StoryScope.Creator,
            Source = StorySource.Manual,
            AuthorUserId = 13,
            AgeBand = "6-8",
            TargetAge = 7,
            Status = StoryStatus.Rejected,
            IsPublished = true,
            ArchivedAt = DateTime.UtcNow.AddMinutes(-30),
            ArchivedReason = ArchivedReason.Inappropriate,
            ModerationOutcome = StoryModerationOutcome.RemoveAndLock,
            ViolatedPartsJson = "[\"content\",\"cover\"]",
            ModerationTargetVersionId = 501,
            Title = "Truyện bị khóa",
            Content = "Nội dung cũ."
        };
        var version = new StoryVersion
        {
            Id = 501,
            StoryId = story.Id,
            VersionNo = 1,
            IsCurrent = true,
            Title = story.Title,
            Content = story.Content,
            Moderation = new StoryVersionModerationState { ReviewStatus = VersionReviewStatus.Rejected }
        };
        host.Store.Items<Story>().Add(story);
        host.Store.Items<StoryVersion>().Add(version);

        const string root = "/api/v1/creator/stories/500";

        // 1. Draft list & detail expose lock summary
        var list = await host.SendAsync(HttpMethod.Get, "/api/v1/creator/stories?pageIndex=1&pageSize=20", null, host.Creator, HttpStatusCode.OK);
        var item = list.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("storyId").GetInt32() == 500);
        Assert.True(item.GetProperty("isLocked").GetBoolean());
        Assert.False(item.GetProperty("isPublished").GetBoolean());
        Assert.Equal("RemoveAndLock", item.GetProperty("moderationOutcome").GetString());
        Assert.Equal(["content", "cover"], item.GetProperty("violatedParts").EnumerateArray().Select(e => e.GetString()!).ToArray());

        // 2. Hard locks across Creator endpoints (all return 409 STORY_REMOVED_AND_LOCKED)
        await AssertLockedResponse(host, HttpMethod.Post, root + "/revisions", new { sourceVersionId = 501 });
        await AssertLockedResponse(host, HttpMethod.Post, root + "/removal-requests", new { reason = "Gỡ" });
        await AssertLockedResponse(host, HttpMethod.Post, root + "/manual/versions", new
        {
            operationId = "blocked-edit",
            revisionToken = story.AuthoringRevisionToken,
            baseVersionId = 501,
            title = "Sửa",
            content = "Sửa nội dung"
        });
        await AssertLockedResponse(host, HttpMethod.Put, root + "/target-age", new { age = 8 });
        await AssertLockedResponse(host, HttpMethod.Post, root + "/content/restore", new
        {
            operationId = "blocked-restore",
            revisionToken = story.AuthoringRevisionToken,
            baseVersionId = 501,
            sourceVersionId = 501
        });
    }

    [Fact]
    public async Task LockedStory_HardBlocks_Submission_Cover_GrayZone_And_Assistance()
    {
        var h = new PublicStoryReviewHarness();
        h.Items.Clear();
        h.Stories[0].Status = StoryStatus.Rejected;
        h.Stories[0].ArchivedAt = DateTime.UtcNow.AddDays(-1);
        h.Stories[0].ArchivedReason = ArchivedReason.Copyright;
        h.Stories[0].ModerationOutcome = StoryModerationOutcome.RemoveAndLock;

        // PublicStorySubmissionService
        var readiness = new Mock<IMediaReadinessService>();
        readiness.Setup(x => x.CheckAsync(It.IsAny<int>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaReadinessResult(true, 1, 1, 1, 1, [], [], [], []));
        var submission = new PublicStorySubmissionService(
            h.UnitOfWork.Object, new ModerationQueueService(h.UnitOfWork.Object, h.Audit.Object), readiness.Object, h.Audit.Object);
        var subEx = await Assert.ThrowsAsync<ConflictException>(() =>
            submission.SubmitAsync(PublicStoryReviewHarness.CreatorId, new SubmitPublicStoryRequestDto
            {
                StoryId = PublicStoryReviewHarness.StoryId,
                StoryVersionId = PublicStoryReviewHarness.VersionId,
                ContentCategoryIds = [5]
            }));
        Assert.Equal("STORY_REMOVED_AND_LOCKED", subEx.ErrorCode);

        // StoryCoverService
        var coverService = new StoryCoverService(h.UnitOfWork.Object);
        var coverEx = await Assert.ThrowsAsync<ConflictException>(() =>
            coverService.SetCoverAsync(PublicStoryReviewHarness.CreatorId, PublicStoryReviewHarness.StoryId, new SetStoryCoverRequestDto(null)));
        Assert.Equal("STORY_REMOVED_AND_LOCKED", coverEx.ErrorCode);

        // GrayZoneContentCheckService
        var evaluator = new Mock<IGrayZoneEvaluator>();
        evaluator.SetupGet(x => x.IsConfigured).Returns(true);
        var checkService = new GrayZoneContentCheckService(
            h.UnitOfWork.Object,
            evaluator.Object,
            new GrayZoneWorkflowService(h.UnitOfWork.Object, h.Audit.Object),
            new Mock<IChildProfileAccessGuard>().Object);
        var gzEx = await Assert.ThrowsAsync<ConflictException>(() =>
            checkService.CheckAsync(PublicStoryReviewHarness.CreatorId, PublicStoryReviewHarness.StoryId, PublicStoryReviewHarness.VersionId, default));
        Assert.Equal("STORY_REMOVED_AND_LOCKED", gzEx.ErrorCode);

        // CreatorAssistanceAccessPolicy
        var assistancePolicy = new CreatorAssistanceAccessPolicy(h.UnitOfWork.Object);
        var assistEx = await Assert.ThrowsAsync<ConflictException>(() =>
            assistancePolicy.EnsureWritableAsync(h.Stories[0], default));
        Assert.Equal("STORY_REMOVED_AND_LOCKED", assistEx.ErrorCode);
    }

    private static async Task AssertLockedResponse(ParentManualApiFlowTests.ApiHost host, HttpMethod method, string path, object payload)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(payload) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.Creator);
        using var response = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var errors = doc.RootElement.GetProperty("errors").EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.Contains("STORY_REMOVED_AND_LOCKED", errors);
    }
}
