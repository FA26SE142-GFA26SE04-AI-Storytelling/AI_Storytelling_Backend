using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.DTOs;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.UnitTests.Features.SystemSettings;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

/// <summary>Tale hiện với bé = cấu hình deploy mở và Admin đang bật và phụ huynh cho phép.</summary>
public sealed class TaleAvailabilityTests
{
    private readonly ReadingHarness _h = new();

    private static TaleAvailability Tale(bool deployed, int adminSwitch) =>
        new(new StorytellingConversationOptions { Enabled = deployed }, new StubSystemSettings((SystemSettingKeys.TaleEnabled, adminSwitch)));

    [Theory]
    [InlineData(true, 1, true)]
    [InlineData(true, 0, false)]
    [InlineData(false, 1, false)]
    [InlineData(false, 0, false)]
    public async Task IsOpen_OnlyWhenDeployedAndAdminLeavesItOn(bool deployed, int adminSwitch, bool expected) =>
        Assert.Equal(expected, await Tale(deployed, adminSwitch).IsOpenAsync());

    [Fact]
    public async Task IsOpen_DefaultsToOn_SoDeployingChangesNothing() =>
        Assert.True(await new TaleAvailability(new StorytellingConversationOptions { Enabled = true }, new StubSystemSettings()).IsOpenAsync());

    [Fact]
    public async Task IsOpen_TreatsAnUnreadableSwitchAsOff()
    {
        var settings = new Mock<ISystemSettingsProvider>();
        settings.Setup(x => x.GetIntAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("db"));

        Assert.False(await new TaleAvailability(new StorytellingConversationOptions { Enabled = true }, settings.Object).IsOpenAsync());
    }

    [Theory]
    [InlineData(true, 1, true, true)]
    [InlineData(true, 1, false, false)]
    [InlineData(true, 0, true, false)]
    [InlineData(true, 0, false, false)]
    [InlineData(false, 1, true, false)]
    [InlineData(false, 0, true, false)]
    public async Task Content_ShowsTaleOnlyWhenAllThreeAllowIt_AndTheStoryAlwaysOpens(bool deployed, int adminSwitch, bool parentAllows, bool expected)
    {
        var session = _h.AddSession();
        _h.AddSegment(_h.AddScene(0, "Thỏ con ra vườn."), 1, "Thỏ con ra vườn.");
        _h.Policies.Add(new SafetyPolicy
        {
            ChildProfileId = ReadingHarness.Child, StorytellingSettings = $"{{\"conversationEnabled\":{(parentAllows ? "true" : "false")}}}"
        });
        var options = new StorytellingConversationOptions { Enabled = deployed, AiFirst = true };
        var service = new ChildReadingService(_h.UnitOfWork.Object, new Mock<IChildRoadmapEligibility>().Object,
            new Mock<IChildRoadmapProgressRecorder>().Object, new Mock<IChildRewardService>().Object,
            storytellingConversation: options, storytellingPackages: new Mock<IStorytellingPackageService>().Object,
            taleAvailability: new TaleAvailability(options, new StubSystemSettings((SystemSettingKeys.TaleEnabled, adminSwitch))));

        var content = await service.GetContentAsync(ReadingHarness.Child, session.Id);

        Assert.Equal(expected, content.StorytellingConversationEnabled);
        Assert.Single(content.Scenes);
    }

    [Fact]
    public async Task AdminTurnsTaleOffWhileReading_EveryWayToReachTaleStopsBeforeAnyAudioOrAi_ThenWorksAgain()
    {
        var scene = _h.AddScene(0, "Thỏ con ra vườn.");
        var segment = _h.AddSegment(scene, 0, "Thỏ con ra vườn.");
        var session = _h.AddSession();
        var open = true;
        var availability = new Mock<ITaleAvailability>();
        availability.Setup(x => x.IsOpenAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => open);
        // Strict: gọi nhận giọng, soạn câu trả lời hay kiểm tra câu trả lời lúc đang tắt là test hỏng.
        var service = new ChildStorytellingService(_h.UnitOfWork.Object, new Mock<ISpeechRecognizer>(MockBehavior.Strict).Object, new StorytellingTurnGuard(),
            options: new StorytellingConversationOptions { Enabled = true, AiFirst = true },
            groundedAnswerComposer: new Mock<IStorytellingGroundedAnswerComposer>(MockBehavior.Strict).Object,
            claimVerifier: new Mock<IStorytellingClaimVerifier>(MockBehavior.Strict).Object,
            wakePhraseRecognizer: new Mock<IWakePhraseRecognizer>(MockBehavior.Strict).Object,
            availability: availability.Object);
        StorytellingInteractRequestDto Button(string id) => new()
        {
            ClientEventId = id, TurnId = id, Initiator = StorytellingInitiators.Child, Intent = StorytellingIntents.Repeat,
            PackageRevision = 0, SceneId = scene.Id, SegmentId = segment.Id
        };

        Assert.Equal(StorytellingActions.ReplaySegment, (await service.InteractAsync(ReadingHarness.Child, session.Id, Button("before"))).Action);

        open = false;
        Func<Task>[] calls =
        [
            () => service.InteractAsync(ReadingHarness.Child, session.Id, Button("while-off")),
            () => service.InteractVoiceAsync(ReadingHarness.Child, session.Id, new StorytellingVoiceInteractRequest
            {
                Audio = [1], ContentType = "audio/wav", ClientEventId = "voice", TurnId = "voice", Initiator = StorytellingInitiators.Child,
                SceneId = scene.Id, SegmentId = segment.Id
            }),
            () => service.CheckWakeWordAsync(ReadingHarness.Child, session.Id, [1]),
            () => service.HearRetellAsync(ReadingHarness.Child, session.Id, new StorytellingRetellRequest { Audio = [1], ContentType = "audio/wav" })
        ];
        foreach (var call in calls)
        {
            var error = await Assert.ThrowsAsync<ForbiddenException>(call);
            Assert.Equal(StorytellingConversationOptions.DisabledCode, error.ErrorCode);
        }

        open = true;
        Assert.Equal(StorytellingActions.ReplaySegment, (await service.InteractAsync(ReadingHarness.Child, session.Id, Button("after"))).Action);
    }
}
