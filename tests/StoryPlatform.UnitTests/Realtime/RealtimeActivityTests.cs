using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StoryPlatform.Api.Extensions;
using StoryPlatform.Api.Hubs;
using StoryPlatform.Api.Realtime;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.Moderation;
using Xunit;

namespace StoryPlatform.UnitTests.Realtime;

public class RealtimeActivityTests
{
    private sealed class TestableNotificationHub : NotificationHub
    {
        public void SetContext(HubCallerContext context, IGroupManager groups)
        {
            Context = context;
            Groups = groups;
        }
    }

    private sealed class RecordingActivityPublisher : IRealtimeActivityPublisher
    {
        public List<(IReadOnlyList<string> Roles, RealtimeActivityEvent Event)> RoleEvents { get; } = [];
        public List<RealtimeActivityEvent> AuthenticatedEvents { get; } = [];
        public List<(int UserId, RealtimeActivityEvent Event)> UserEvents { get; } = [];

        public Task PublishToRolesAsync(
            IEnumerable<string> roles,
            RealtimeActivityEvent activity,
            CancellationToken cancellationToken = default)
        {
            RoleEvents.Add((roles.ToArray(), activity));
            return Task.CompletedTask;
        }

        public Task PublishToAuthenticatedAsync(
            RealtimeActivityEvent activity,
            CancellationToken cancellationToken = default)
        {
            AuthenticatedEvents.Add(activity);
            return Task.CompletedTask;
        }

        public Task PublishToUserAsync(
            int userId,
            RealtimeActivityEvent activity,
            CancellationToken cancellationToken = default)
        {
            UserEvents.Add((userId, activity));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task NotificationHub_OnConnected_AddsAdultsAndRoles_AndPutsChildTokensOnlyInTheirOwnGroup()
    {
        var addedGroups = new List<(string ConnId, string GroupName)>();
        var groups = new Mock<IGroupManager>();
        groups.Setup(g => g.AddToGroupAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, CancellationToken>((conn, grp, _) => addedGroups.Add((conn, grp)))
            .Returns(Task.CompletedTask);

        var adultContext = new Mock<HubCallerContext>();
        adultContext.SetupGet(c => c.ConnectionId).Returns("conn-adult");
        adultContext.SetupGet(c => c.User).Returns(new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "42"),
            new Claim(ClaimTypes.Role, "Moderator"),
            new Claim("role", "moderator")
        ], "Bearer")));

        var adultHub = new TestableNotificationHub();
        adultHub.SetContext(adultContext.Object, groups.Object);
        await adultHub.OnConnectedAsync();

        Assert.Contains(addedGroups, x => x.ConnId == "conn-adult" && x.GroupName == NotificationHub.AdultsGroup);
        Assert.Single(addedGroups, x => x.ConnId == "conn-adult" && x.GroupName.StartsWith("role:", StringComparison.Ordinal));
        Assert.Contains(addedGroups, x => x.ConnId == "conn-adult" && x.GroupName == "role:Moderator");

        addedGroups.Clear();
        var childContext = new Mock<HubCallerContext>();
        childContext.SetupGet(c => c.ConnectionId).Returns("conn-child");
        childContext.SetupGet(c => c.User).Returns(new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "99"),
            new Claim("token_type", ServiceExtensions.ChildTokenType)
        ], "Bearer")));

        var childHub = new TestableNotificationHub();
        childHub.SetContext(childContext.Object, groups.Object);
        await childHub.OnConnectedAsync();

        // Token của bé không vào nhóm người lớn/vai trò; chỉ vào nhóm riêng child:{id} (mã hồ sơ bé).
        var only = Assert.Single(addedGroups);
        Assert.Equal(("conn-child", NotificationHub.ChildGroup(99)), only);
    }

    [Fact]
    public async Task SignalRActivityPublisher_RoutesTargets_PopulatesOccurredAt_AndSwallowsErrors()
    {
        var clientProxy = new Mock<IClientProxy>();
        var captured = new List<(string Method, object?[] Args)>();
        clientProxy
            .Setup(p => p.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
            .Callback<string, object?[], CancellationToken>((m, args, _) => captured.Add((m, args)))
            .Returns(Task.CompletedTask);

        var clients = new Mock<IHubClients>();
        IReadOnlyList<string>? sentRoleGroups = null;
        clients.Setup(c => c.Groups(It.IsAny<IReadOnlyList<string>>()))
            .Callback<IReadOnlyList<string>>(g => sentRoleGroups = g)
            .Returns(clientProxy.Object);
        clients.Setup(c => c.Group(NotificationHub.AdultsGroup)).Returns(clientProxy.Object);
        clients.Setup(c => c.User("20")).Returns(clientProxy.Object);

        var hubContext = new Mock<IHubContext<NotificationHub>>();
        hubContext.SetupGet(h => h.Clients).Returns(clients.Object);

        var sut = new SignalRActivityPublisher(hubContext.Object, NullLogger<SignalRActivityPublisher>.Instance);
        var evt = new RealtimeActivityEvent(RealtimeTopics.ModerationQueue, "submitted", EntityId: 100, StoryId: 10);

        await sut.PublishToRolesAsync(["Moderator", "moderator", "Administrator"], evt);
        await sut.PublishToAuthenticatedAsync(new RealtimeActivityEvent(RealtimeTopics.CommunityLibrary, "story_published", 10, 10));
        await sut.PublishToUserAsync(20, new RealtimeActivityEvent(RealtimeTopics.CreatorStories, "approved", 100, 10));

        Assert.NotNull(sentRoleGroups);
        Assert.Equal(["role:Moderator", "role:Administrator"], sentRoleGroups!);
        Assert.Equal(3, captured.Count);
        Assert.All(captured, call =>
        {
            Assert.Equal(SignalRActivityPublisher.ActivityEventMethod, call.Method);
            var payload = Assert.IsType<RealtimeActivityEvent>(Assert.Single(call.Args));
            Assert.NotNull(payload.OccurredAt);
        });

        clientProxy
            .Setup(p => p.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SignalR unavailable"));

        await sut.PublishToAuthenticatedAsync(new RealtimeActivityEvent(RealtimeTopics.Events, "published", 1));
    }

    [Fact]
    public async Task PublicStorySubmission_EmitsModerationQueueAndCreatorStories_AfterSubmit()
    {
        var harness = new PublicStoryReviewHarness();
        harness.Items.Clear();
        harness.AddScene(1, 1);
        var readiness = new Mock<IMediaReadinessService>();
        readiness.Setup(s => s.CheckAsync(It.IsAny<int>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaReadinessResult(true, 1, 1, 1, 1, [], [], [], []));

        var publisher = new RecordingActivityPublisher();
        var queue = new ModerationQueueService(harness.UnitOfWork.Object, harness.Audit.Object, activityPublisher: publisher);
        var sut = new PublicStorySubmissionService(
            harness.UnitOfWork.Object, queue, readiness.Object, harness.Audit.Object,
            tokenQuotaService: harness.Quota, activityPublisher: publisher);

        var result = await sut.SubmitAsync(
            PublicStoryReviewHarness.CreatorId,
            new SubmitPublicStoryRequestDto
            {
                StoryId = PublicStoryReviewHarness.StoryId,
                StoryVersionId = PublicStoryReviewHarness.VersionId,
                ContentCategoryIds = [5]
            });

        var roleEvt = Assert.Single(publisher.RoleEvents);
        Assert.Equal(["Moderator", "Administrator"], roleEvt.Roles);
        Assert.Equal(RealtimeTopics.ModerationQueue, roleEvt.Event.Topic);
        Assert.Equal("submitted", roleEvt.Event.Action);
        Assert.Equal(result.ItemId, roleEvt.Event.EntityId);
        Assert.Equal(PublicStoryReviewHarness.StoryId, roleEvt.Event.StoryId);
        Assert.Equal(nameof(ModerationItemType.PublicStoryReview), roleEvt.Event.ItemType);

        var userEvt = Assert.Single(publisher.UserEvents);
        Assert.Equal(PublicStoryReviewHarness.CreatorId, userEvt.UserId);
        Assert.Equal(RealtimeTopics.CreatorStories, userEvt.Event.Topic);
        Assert.Equal("submitted", userEvt.Event.Action);
        Assert.Empty(publisher.AuthenticatedEvents);
    }

    [Fact]
    public async Task PublicStoryReview_ApproveEmitsCommunityLibrary_RequestChangesDoesNot()
    {
        var harness = new PublicStoryReviewHarness();
        harness.MakeApprovable();
        var publisher = new RecordingActivityPublisher();
        var sut = new PublicStoryReviewService(
            harness.UnitOfWork.Object, harness.Audit.Object, harness.Notifications.Object,
            tokenQuotaService: harness.Quota, activityPublisher: publisher);

        await sut.ApproveAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);

        Assert.Contains(publisher.RoleEvents, e =>
            e.Event.Topic == RealtimeTopics.ModerationQueue && e.Event.Action == "approved");
        Assert.Contains(publisher.UserEvents, e =>
            e.UserId == PublicStoryReviewHarness.CreatorId
            && e.Event.Topic == RealtimeTopics.CreatorStories
            && e.Event.Action == "approved");
        var libEvt = Assert.Single(publisher.AuthenticatedEvents, e => e.Topic == RealtimeTopics.CommunityLibrary);
        Assert.Equal("story_published", libEvt.Action);
        Assert.Equal(PublicStoryReviewHarness.StoryId, libEvt.StoryId);

        var changesHarness = new PublicStoryReviewHarness();
        changesHarness.MakeApprovable();
        var changesPublisher = new RecordingActivityPublisher();
        var changesSut = new PublicStoryReviewService(
            changesHarness.UnitOfWork.Object, changesHarness.Audit.Object, changesHarness.Notifications.Object,
            tokenQuotaService: changesHarness.Quota, activityPublisher: changesPublisher);

        await changesSut.RequestChangesAsync(
            PublicStoryReviewHarness.ModeratorId,
            PublicStoryReviewHarness.ItemId,
            new RequestChangesDto
            {
                GeneralNote = "Cần chỉnh lại mô tả phân cảnh 1.",
                Parts = [new ChangeRequestPartDto { PartType = "scene_text", PartId = 1, Note = "Sửa câu thoại." }]
            });

        Assert.Contains(changesPublisher.RoleEvents, e =>
            e.Event.Topic == RealtimeTopics.ModerationQueue && e.Event.Action == "changes_requested");
        Assert.Contains(changesPublisher.UserEvents, e =>
            e.UserId == PublicStoryReviewHarness.CreatorId
            && e.Event.Topic == RealtimeTopics.CreatorStories
            && e.Event.Action == "changes_requested");
        Assert.DoesNotContain(changesPublisher.AuthenticatedEvents, e => e.Topic == RealtimeTopics.CommunityLibrary);
    }
}
