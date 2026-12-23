using System.Text.Json;
using Moq;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Services;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed partial class ParentStoryPackageTests
{
    [Fact]
    public void OldComponentsJson_ReadsConversationFalse()
    {
        var components = JsonSerializer.Deserialize<ParentPackageComponents>("{\"vocabulary\":true,\"narration\":true}", ParentPackageContext.Json)!;
        Assert.False(components.Conversation);
        Assert.True(components.Narration);
    }

    [Fact]
    public async Task Create_ConversationWithoutNarration_Returns400()
    {
        var f = new Fixture(); await f.Initialize();
        var request = f.Create("conversation-no-voice", 3) with
        { Recipients = [new ParentPackageRecipient(3, new(Conversation: true, Narration: false))] };
        var error = await Assert.ThrowsAsync<BadRequestException>(() => f.Packages.CreateAsync(1, f.StoryId, request, default));
        Assert.Contains("PACKAGE_CONVERSATION_REQUIRES_NARRATION", error.Message);
        Assert.Empty(f.Store.Items<ParentStoryPackage>());
    }

    [Fact]
    public async Task Revise_ConversationWithoutNarration_Returns400()
    {
        var f = new Fixture(); await f.Initialize();
        var created = await f.Packages.CreateAsync(1, f.StoryId, f.Create("conversation-revise", 3), default);
        var error = await Assert.ThrowsAsync<BadRequestException>(() => f.Packages.ReviseAsync(1, f.StoryId, created[0].PackageId,
            new() { OperationId = "revise-conversation", PackageToken = created[0].PackageToken, Components = new(Conversation: true) }, default));
        Assert.Contains("PACKAGE_CONVERSATION_REQUIRES_NARRATION", error.Message);
    }

    [Fact]
    public async Task Create_ConversationWithNarration_StoresComponent()
    {
        var f = new Fixture(); await f.Initialize();
        var request = f.Create("conversation-voice", 3) with
        { Recipients = [new ParentPackageRecipient(3, new(Narration: true, Conversation: true))] };
        var created = await f.Packages.CreateAsync(1, f.StoryId, request, default);
        Assert.True(created[0].Components.Conversation);
        Assert.Contains("\"conversation\":true", f.Store.Items<ParentStoryPackage>().Single().ComponentsJson);
    }
}

public sealed partial class ParentStoryPackageTests
{
    private static StorytellingPackageState Approved(int storyId, int versionId, int revision) =>
        new(1, storyId, versionId, revision, true, 1, DateTime.UtcNow, []);

    /// <summary>Gói đã qua kiểm tra (Review) có hội thoại; bỏ qua sinh học liệu để chỉ kiểm bước chốt.</summary>
    private static async Task<ParentPackageDto> ReviewWithConversation(Fixture f, string key)
    {
        var created = await f.Packages.CreateAsync(1, f.StoryId, f.Create(key, 3), default);
        Assert.True(await f.Worker.ProcessNextAsync(default));
        var row = f.Store.Items<ParentStoryPackage>().Single(x => x.Id == created[0].PackageId);
        row.ComponentsJson = JsonSerializer.Serialize(new ParentPackageComponents(Conversation: true), ParentPackageContext.Json);
        var current = await f.Packages.GetAsync(1, f.StoryId, created[0].PackageId, default);
        Assert.Equal("Review", current.Status);
        return current;
    }

    [Fact]
    public async Task Confirm_WithConversation_NoApprovedPackage_DoesNotBlockTheParent()
    {
        var f = new Fixture(); await f.Initialize();
        var p = await ReviewWithConversation(f, "conversation-missing");
        var confirmed = await f.Packages.ConfirmAsync(1, f.StoryId, p.PackageId,
            new() { OperationId = "confirm-conversation-missing", PackageToken = p.PackageToken }, default);
        Assert.Equal("Confirmed", confirmed.Status);
        var manifest = JsonSerializer.Deserialize<ParentPackageManifest>(f.Store.Items<ParentStoryPackage>().Single().ManifestJson, ParentPackageContext.Json)!;
        Assert.Null(manifest.StorytellingRevision);
    }

    [Fact]
    public async Task Confirm_WithConversation_PinsApprovedRevision()
    {
        var f = new Fixture(); await f.Initialize();
        var p = await ReviewWithConversation(f, "conversation-pinned");
        f.Storytelling.Setup(x => x.LoadApprovedForVersionAsync(f.StoryId, p.StoryVersionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Approved(f.StoryId, p.StoryVersionId, 3));
        var confirmed = await f.Packages.ConfirmAsync(1, f.StoryId, p.PackageId,
            new() { OperationId = "confirm-conversation-pinned", PackageToken = p.PackageToken }, default);
        Assert.Equal("Confirmed", confirmed.Status);
        var manifest = JsonSerializer.Deserialize<ParentPackageManifest>(f.Store.Items<ParentStoryPackage>().Single().ManifestJson, ParentPackageContext.Json)!;
        Assert.Equal(3, manifest.StorytellingRevision);
    }

    [Fact]
    public async Task Confirm_WithoutConversation_LeavesRevisionNull()
    {
        var f = new Fixture(); await f.Initialize();
        var confirmed = await f.Ready(3);
        var manifest = JsonSerializer.Deserialize<ParentPackageManifest>(
            f.Store.Items<ParentStoryPackage>().Single(x => x.Id == confirmed[0].PackageId).ManifestJson, ParentPackageContext.Json)!;
        Assert.Null(manifest.StorytellingRevision);
        f.Storytelling.Verify(x => x.LoadApprovedForVersionAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Get_ConversationStatus_FollowsApprovedPackage()
    {
        var f = new Fixture(); await f.Initialize();
        var p = await ReviewWithConversation(f, "conversation-status");
        var plain = await f.Packages.CreateAsync(1, f.StoryId, f.Create("conversation-plain", 4), default);
        Assert.Equal("NotRequested", (await f.Packages.GetAsync(1, f.StoryId, plain[0].PackageId, default)).ComponentStatus!["conversation"]);
        Assert.Equal("Pending", p.ComponentStatus!["conversation"]);
        f.Storytelling.Setup(x => x.LoadApprovedForVersionAsync(f.StoryId, p.StoryVersionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Approved(f.StoryId, p.StoryVersionId, 1));
        Assert.Equal("Completed", (await f.Packages.GetAsync(1, f.StoryId, p.PackageId, default)).ComponentStatus!["conversation"]);
    }

    [Fact]
    public void OldManifestJson_HasNoConversation()
    {
        const string old = "{\"vocabularyIds\":[],\"quizIds\":[],\"listeningIds\":[],\"sceneIds\":[1],\"segmentIds\":[2],\"mediaAssetIds\":[]}";
        var manifest = JsonSerializer.Deserialize<ParentPackageManifest>(old, ParentPackageContext.Json)!;
        Assert.Null(manifest.StorytellingRevision);
        Assert.False(manifest.AllowsConversation(1));
    }

    [Theory]
    [InlineData(null, 3, false)]
    [InlineData(3, 3, true)]
    [InlineData(3, 4, false)]
    [InlineData(3, null, false)]
    public void Manifest_AllowsConversation_OnlyForThePinnedRevision(int? pinned, int? approved, bool expected) =>
        Assert.Equal(expected, (ParentPackageManifest.Empty with { StorytellingRevision = pinned }).AllowsConversation(approved));

    [Fact]
    public async Task StorytellingGenerate_ParentEditorStory_GoesThroughAiAdmission()
    {
        var f = new Fixture(); await f.Initialize();
        var activity = new Mock<IAccountAiActivityService>();
        activity.Setup(x => x.AdmitStoryAsync(1, It.Is<Story>(s => s.Id == f.StoryId), AiActivityMode.FullCreation, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ConflictException("AI_ACTIVITY_LIMIT"));
        var storytelling = MediaGenerationServiceTests.StorytellingService(f.Store.Uow.Object, new ChildProfileAccessGuard(f.Store.Uow.Object), activity.Object);
        var error = await Assert.ThrowsAsync<ConflictException>(() => storytelling.GenerateAsync(1, f.StoryId));
        Assert.Equal("AI_ACTIVITY_LIMIT", error.Message);
        Assert.DoesNotContain(f.Store.Items<StoryAuthoringOperation>(), x => x.OperationId.StartsWith("storytelling-pkg:"));
        await Assert.ThrowsAsync<ConflictException>(() => storytelling.RegenerateItemAsync(1, f.StoryId, "s0-invite"));
    }

    /// <summary>Truyện viết tay cho một bé: đi luồng media một bé tới Ready, không có bước chốt nội dung kiểu gia đình.</summary>
    private static async Task<Story> SingleChildReadyStory(Fixture f)
    {
        var story = f.Store.Items<Story>().Single();
        await ParentStoryPackageLayout.EnsureAsync(f.Store.Uow.Object, f.Store.Items<StoryVersion>().Single(), new StorySegmentService(), default);
        f.Store.Items<StoryAuthoringOperation>().RemoveAll(x => x.Kind == "parent-content-finalize");
        story.ChildProfileId = 3; story.Status = StoryStatus.Ready;
        return story;
    }

    [Fact]
    public async Task StorytellingGenerate_SingleChildManualStory_GoesThroughAiAdmission()
    {
        var f = new Fixture(); await f.Initialize();
        var story = await SingleChildReadyStory(f);
        var activity = new Mock<IAccountAiActivityService>();
        var storytelling = MediaGenerationServiceTests.StorytellingService(f.Store.Uow.Object, new ChildProfileAccessGuard(f.Store.Uow.Object), activity.Object);
        var package = await storytelling.GenerateAsync(1, f.StoryId);
        Assert.NotEmpty(package.Items);
        activity.Verify(x => x.AdmitStoryAsync(1, It.Is<Story>(s => s.Id == story.Id), AiActivityMode.FullCreation, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task StorytellingGenerate_SingleChildManualStoryNotReady_IsUnavailable()
    {
        var f = new Fixture(); await f.Initialize();
        var story = await SingleChildReadyStory(f);
        story.Status = StoryStatus.Draft;
        var storytelling = MediaGenerationServiceTests.StorytellingService(f.Store.Uow.Object, new ChildProfileAccessGuard(f.Store.Uow.Object));
        var error = await Assert.ThrowsAsync<ConflictException>(() => storytelling.GenerateAsync(1, f.StoryId));
        Assert.Equal("STORYTELLING_REVIEW_UNAVAILABLE", error.Message);
    }

    [Fact]
    public async Task StorytellingGenerate_ParentEditorStoryNotFinalized_IsUnavailable()
    {
        var f = new Fixture(); await f.Initialize();
        f.Store.Items<StoryAuthoringOperation>().RemoveAll(x => x.Kind == "parent-content-finalize");
        var storytelling = MediaGenerationServiceTests.StorytellingService(f.Store.Uow.Object, new ChildProfileAccessGuard(f.Store.Uow.Object));
        var error = await Assert.ThrowsAsync<ConflictException>(() => storytelling.GenerateAsync(1, f.StoryId));
        Assert.Equal("STORYTELLING_REVIEW_UNAVAILABLE", error.Message);
    }

    [Fact]
    public async Task StorytellingGenerate_ParentEditorStoryWithoutScenes_CreatesScenes()
    {
        var f = new Fixture(); await f.Initialize();
        Assert.DoesNotContain(f.Store.Items<Story>().Single().Status, new[] { StoryStatus.MediaReview, StoryStatus.Ready });
        Assert.Empty(f.Store.Items<StoryScene>());
        var storytelling = MediaGenerationServiceTests.StorytellingService(f.Store.Uow.Object, new ChildProfileAccessGuard(f.Store.Uow.Object));
        var package = await storytelling.GenerateAsync(1, f.StoryId);
        Assert.NotEmpty(f.Store.Items<StoryScene>());
        Assert.NotEmpty(package.Items);
    }
}

public sealed partial class ParentStoryPackageTests
{
    /// <summary>Gói của bé 3 đã chốt và giao, phiên đọc 100 đang mở. <paramref name="pinned"/> null = gói không có hội thoại.</summary>
    private static async Task<(StoryScene Scene, StorySegment Segment)> DeliveredSession(Fixture f, int? pinned)
    {
        var version = f.Store.Items<StoryVersion>().Single();
        await ParentStoryPackageLayout.EnsureAsync(f.Store.Uow.Object, version, new StorySegmentService(), default);
        ParentPackageDto confirmed;
        if (pinned is int revision)
        {
            var p = await ReviewWithConversation(f, "family-conversation");
            f.Storytelling.Setup(x => x.LoadApprovedForVersionAsync(f.StoryId, p.StoryVersionId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(Approved(f.StoryId, p.StoryVersionId, revision));
            confirmed = await f.Packages.ConfirmAsync(1, f.StoryId, p.PackageId, new() { OperationId = "confirm-family-conversation", PackageToken = p.PackageToken }, default);
        }
        else confirmed = (await f.Ready(3))[0];
        var grants = await f.Packages.DeliverAsync(1, f.StoryId, f.Grant("deliver-family-conversation", confirmed), default);
        if (pinned.HasValue)
        {
            // The confirmation fixture skips media generation. Model the delivered package's selected narration here.
            var package = f.Store.Items<ParentStoryPackage>().Single(x => x.Id == confirmed.PackageId);
            package.ComponentsJson = JsonSerializer.Serialize(
                new ParentPackageComponents(Narration: true, Conversation: true), ParentPackageContext.Json);
        }
        f.Store.Items<ReadingSession>().Add(new() { Id = 100, ChildProfileId = 3, StoryId = f.StoryId, StoryVersionId = version.Id,
            ParentStoryPackageId = confirmed.PackageId, FamilyConfirmationId = grants[0].ConfirmationId, Status = SessionStatus.Reading });
        var scene = f.Store.Items<StoryScene>().OrderBy(x => x.SceneIndex).First();
        return (scene, f.Store.Items<StorySegment>().First(x => x.StorySceneId == scene.Id));
    }

    private static ChildStorytellingService Conversation(Fixture f) => new(f.Store.Uow.Object, Mock.Of<ISpeechRecognizer>(), new StorytellingTurnGuard(),
        options: new StorytellingConversationOptions { Enabled = true }, storytellingPackages: f.Storytelling.Object);

    private static Task<StorytellingInteractResponseDto> AskRepeat(ChildStorytellingService sut, StoryScene scene, StorySegment segment, int? revision,
        string initiator = StorytellingInitiators.Child, string? cueId = null) =>
        sut.InteractAsync(3, 100, new StorytellingInteractRequestDto
        {
            ClientEventId = "evt-" + initiator, TurnId = "turn-" + initiator, Initiator = initiator, CueId = cueId,
            Intent = StorytellingIntents.Repeat, SceneId = scene.Id, SegmentId = segment.Id, PackageRevision = revision
        });

    [Fact]
    public async Task Interact_FamilyPackage_PinnedRevision_Processes()
    {
        var f = new Fixture(); await f.Initialize();
        var (scene, segment) = await DeliveredSession(f, pinned: 2);
        Assert.NotNull(await AskRepeat(Conversation(f), scene, segment, 2));
    }

    [Fact]
    public async Task Interact_FamilyPackage_NoConversation_Forbidden()
    {
        var f = new Fixture(); await f.Initialize();
        var (scene, segment) = await DeliveredSession(f, pinned: null);
        f.Storytelling.Setup(x => x.LoadApprovedForVersionAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int story, int version, CancellationToken _) => Approved(story, version, 2));
        var error = await Assert.ThrowsAsync<ForbiddenException>(() => AskRepeat(Conversation(f), scene, segment, 2));
        Assert.Equal(StorytellingConversationOptions.DisabledMessage, error.Message);
    }

    [Fact]
    public async Task Interact_FamilyPackage_RevisionMismatch_Forbidden()
    {
        var f = new Fixture(); await f.Initialize();
        var (scene, segment) = await DeliveredSession(f, pinned: 2);
        f.Storytelling.Setup(x => x.LoadApprovedForVersionAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int story, int version, CancellationToken _) => Approved(story, version, 5));
        await Assert.ThrowsAsync<ForbiddenException>(() => AskRepeat(Conversation(f), scene, segment, 5));
    }

    [Fact]
    public async Task Interact_FamilyPackage_Bedtime_StorytellerCueUnavailable()
    {
        var f = new Fixture(); await f.Initialize();
        var (scene, segment) = await DeliveredSession(f, pinned: 2);
        f.Store.Items<SafetyPolicy>().Single(x => x.ChildProfileId == 3).StorytellingSettings = new StorytellingSettings(BedtimeMode: true).ToJson();
        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            AskRepeat(Conversation(f), scene, segment, 2, StorytellingInitiators.Storyteller, "s0-invite"));
        Assert.Equal("STORYTELLING_CUE_UNAVAILABLE", error.Message);
    }
}
