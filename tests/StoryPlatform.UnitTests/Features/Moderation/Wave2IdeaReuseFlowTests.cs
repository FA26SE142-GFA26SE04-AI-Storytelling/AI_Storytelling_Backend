using System.Net;
using System.Text.Json;
using Moq;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AIStoryInput.DTOs;
using StoryPlatform.Application.Features.AIStoryInput.Guardrails;
using StoryPlatform.Application.Features.AIStoryInput.Services;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.CreatorAuthoring.DTOs;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Moderation;

public sealed class Wave2IdeaReuseFlowTests
{
    private const int CreatorId = PublicStoryReviewHarness.CreatorId;
    private const int StoryId = PublicStoryReviewHarness.StoryId;
    private const int VersionId = PublicStoryReviewHarness.VersionId;

    [Theory]
    [InlineData(false, false, false, false)] // missing saved input
    [InlineData(true, true, false, false)]   // locked without permission
    [InlineData(true, true, true, true)]     // locked with permission
    [InlineData(true, false, false, false)] // published AI story with saved input
    [InlineData(true, false, true, false)]  // a stale approval does not grant reuse to an unlocked story
    public async Task PublicationStatus_ExposesHasSavedInputAndCanReuseIdea(
        bool hasSavedInput, bool locked, bool ideaReuseAllowed, bool expectedCanReuse)
    {
        var h = new PublicStoryReviewHarness();
        h.Items.Clear();
        h.Stories[0].Source = StorySource.Ai;
        h.Stories[0].IdeaReuseAllowed = ideaReuseAllowed;
        h.Stories[0].IsPublished = !locked;
        if (locked)
        {
            h.Stories[0].Status = StoryStatus.Rejected;
            h.Stories[0].ArchivedAt = DateTime.UtcNow.AddDays(-1);
            h.Stories[0].ArchivedReason = ArchivedReason.Inappropriate;
            h.Stories[0].ModerationOutcome = StoryModerationOutcome.RemoveAndLock;
        }
        if (hasSavedInput)
        {
            var reqRepo = h.UnitOfWork.Object.Repository<StoryGenerationRequest>();
            await reqRepo.AddAsync(new StoryGenerationRequest
            {
                Id = 700,
                StoryId = StoryId,
                SubmittedByUserId = CreatorId,
                Status = GenerationInputStatus.InputAccepted,
                AcceptedInputJson = "{\"topic\":\"Chú rùa nhỏ\",\"lesson\":\"Kiên nhẫn\"}"
            });
        }

        var pub = new CreatorPublicationService(
            h.UnitOfWork.Object,
            new ModerationQueueService(h.UnitOfWork.Object, h.Audit.Object),
            h.Audit.Object);

        var status = await pub.GetStatusAsync(CreatorId, StoryId);

        Assert.Equal(hasSavedInput, status.AllowedActions.HasSavedInput);
        Assert.Equal(expectedCanReuse, status.AllowedActions.CanReuseIdea);
        if (hasSavedInput && !locked)
        {
            await Assert.ThrowsAsync<ForbiddenException>(() =>
                StoryIdeaReusePolicy.ValidateSourceStoryAsync(h.UnitOfWork.Object, CreatorId, StoryId, default));
        }
    }

    [Fact]
    public async Task SavedInput_And_AiSubmission_VerifyOwnership_Permission_And_DoNotCopyContentOrReviewState()
    {
        await using var host = await ParentManualApiFlowTests.ApiHost.StartAsync();
        var source = new Story
        {
            Id = 600,
            Scope = StoryScope.Creator,
            Source = StorySource.Ai,
            AuthorUserId = 13,
            Title = "Truyện bị khóa có bìa sai",
            Content = "Nội dung cũ tuyệt đối không được sao chép.",
            CoverImageUrl = "old-cover.png",
            EverGrayZone = true,
            Status = StoryStatus.Rejected,
            IsPublished = false,
            ArchivedAt = DateTime.UtcNow.AddDays(-1),
            ArchivedReason = ArchivedReason.Inappropriate,
            ModerationOutcome = StoryModerationOutcome.RemoveAndLock,
            IdeaReuseAllowed = false
        };
        var sourceVersion = new StoryVersion
        {
            Id = 601,
            StoryId = 600,
            VersionNo = 1,
            IsCurrent = true,
            Title = source.Title,
            Content = source.Content,
            Moderation = new StoryVersionModerationState { ReviewStatus = VersionReviewStatus.Rejected }
        };
        var req = new StoryGenerationRequest
        {
            Id = 602,
            StoryId = 600,
            SubmittedByUserId = 13,
            Status = GenerationInputStatus.InputAccepted,
            AcceptedInputJson = "{\"topic\":\"Hành trình chú rùa\",\"genre\":\"fable\",\"characterMode\":\"specified\",\"characters\":[\"Rùa\",\"Sóc\"],\"settingMode\":\"specified\",\"setting\":\"Rừng xanh\",\"lesson\":\"Kiên trì\",\"vocabularyLevel\":\"level_2\",\"language\":\"vi\",\"targetLength\":300}"
        };
        host.Store.Items<Story>().Add(source);
        host.Store.Items<StoryVersion>().Add(sourceVersion);
        host.Store.Items<StoryGenerationRequest>().Add(req);

        // 1. Locked without permission -> 403 IDEA_REUSE_NOT_PERMITTED on GET saved-input & POST requests
        await host.SendAsync(HttpMethod.Get, "/api/v1/creator/ai-story-input/stories/600/saved-input", null, host.Creator, HttpStatusCode.Forbidden);
        await host.SendAsync(HttpMethod.Post, "/api/v1/creator/ai-story-input/requests", new
        {
            ageBand = "6-8",
            readingLevel = 2,
            outputMode = "reading_media_only",
            topic = "Hành trình chú rùa",
            genre = "fable",
            characterMode = "specified",
            characters = new[] { "Rùa", "Sóc" },
            settingMode = "specified",
            setting = "Rừng xanh",
            lesson = "Kiên trì",
            vocabularyLevel = "level_2",
            language = "vi",
            sourceStoryId = 600,
            idempotencyKey = "reuse-blocked-1"
        }, host.Creator, HttpStatusCode.Forbidden);

        // 2. Non-owner -> 404
        await host.SendAsync(HttpMethod.Get, "/api/v1/creator/ai-story-input/stories/600/saved-input", null, host.Parent, HttpStatusCode.Forbidden);

        // 3. Moderator grants permission -> GET saved-input & GET /creator/stories & POST AI submit succeed
        var review = new StoryIdeaReuseReview
        {
            Id = 603,
            StoryId = 600,
            StoryGenerationRequestId = 602,
            NoCopyrightInfringement = true,
            NoBlockedSensitiveContent = true,
            IsAllowed = true,
            ReviewerUserId = 11,
            ReviewedAt = DateTime.UtcNow,
            Reason = "Ý tưởng sạch"
        };
        host.Store.Items<StoryIdeaReuseReview>().Add(review);
        var currentSource = host.Store.Items<Story>().Single(s => s.Id == 600);
        currentSource.IdeaReuseAllowed = true;
        currentSource.LatestIdeaReuseReviewId = 603;

        var list = await host.SendAsync(HttpMethod.Get, "/api/v1/creator/stories?pageIndex=1&pageSize=20", null, host.Creator, HttpStatusCode.OK);
        var draftSummary = list.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("storyId").GetInt32() == 600);
        Assert.True(draftSummary.GetProperty("hasSavedInput").GetBoolean());
        Assert.True(draftSummary.GetProperty("canReuseIdea").GetBoolean());

        var saved = await host.SendAsync(HttpMethod.Get, "/api/v1/creator/ai-story-input/stories/600/saved-input", null, host.Creator, HttpStatusCode.OK);
        Assert.Equal("Hành trình chú rùa", saved.GetProperty("topic").GetString());

        var createdAi = await host.SendAsync(HttpMethod.Post, "/api/v1/creator/ai-story-input/requests", new
        {
            ageBand = "6-8",
            readingLevel = 2,
            outputMode = "reading_media_only",
            topic = "Hành trình chú rùa",
            genre = "fable",
            characterMode = "specified",
            characters = new[] { "Rùa", "Sóc" },
            settingMode = "specified",
            setting = "Rừng xanh",
            lesson = "Kiên trì",
            vocabularyLevel = "level_2",
            language = "vi",
            sourceStoryId = 600,
            idempotencyKey = "reuse-allowed-1"
        }, host.Creator, HttpStatusCode.Accepted);

        var newStoryId = createdAi.GetProperty("storyId").GetInt32();
        Assert.NotEqual(600, newStoryId);
        var newStory = host.Store.Items<Story>().Single(s => s.Id == newStoryId);
        Assert.Equal(600, newStory.SourceStoryId);
        Assert.Null(newStory.Content);
        Assert.Null(newStory.CoverImageUrl);
        Assert.False(newStory.EverGrayZone);
        Assert.Equal(StoryStatus.Draft, newStory.Status);
        Assert.DoesNotContain(host.Store.Items<StoryVersion>(), v => v.StoryId == newStoryId);

        // 4. Manual draft creation with SourceStoryId also links SourceStoryId without copying content
        var manual = await host.SendAsync(HttpMethod.Post, "/api/v1/creator/stories/manual", new
        {
            operationId = "manual-reuse-1",
            title = "Bản tự viết mới",
            description = "Lấy cảm hứng",
            language = "vi",
            ageBand = "6-8",
            genre = "fable",
            experienceMode = "reading",
            sourceStoryId = 600
        }, host.Creator, HttpStatusCode.Created);
        var manualStoryId = manual.GetProperty("storyId").GetInt32();
        var manualStory = host.Store.Items<Story>().Single(s => s.Id == manualStoryId);
        Assert.Equal(600, manualStory.SourceStoryId);
        Assert.Null(manualStory.Content);
        Assert.False(manualStory.EverGrayZone);

        // 5. Revoke permission between open & submit -> 403 IDEA_REUSE_NOT_PERMITTED
        host.Store.Items<Story>().Single(s => s.Id == 600).IdeaReuseAllowed = false;
        host.Store.Items<StoryIdeaReuseReview>().Single(r => r.Id == 603).IsAllowed = false;
        await host.SendAsync(HttpMethod.Post, "/api/v1/creator/ai-story-input/requests", new
        {
            ageBand = "6-8",
            readingLevel = 2,
            outputMode = "reading_media_only",
            topic = "Hành trình chú rùa",
            genre = "fable",
            characterMode = "specified",
            characters = new[] { "Rùa", "Sóc" },
            settingMode = "specified",
            setting = "Rừng xanh",
            lesson = "Kiên trì",
            vocabularyLevel = "level_2",
            language = "vi",
            sourceStoryId = 600,
            idempotencyKey = "reuse-revoked-2"
        }, host.Creator, HttpStatusCode.Forbidden);

        await host.SendAsync(HttpMethod.Post, "/api/v1/creator/stories/manual", new
        {
            operationId = "manual-reuse-revoked",
            title = "Bản tự viết mới",
            description = "Lấy cảm hứng",
            language = "vi",
            ageBand = "6-8",
            genre = "fable",
            experienceMode = "reading",
            sourceStoryId = 600
        }, host.Creator, HttpStatusCode.Forbidden);
    }
}
