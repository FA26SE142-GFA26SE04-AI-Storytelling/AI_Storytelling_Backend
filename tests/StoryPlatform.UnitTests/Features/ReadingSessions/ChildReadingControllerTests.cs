using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using StoryPlatform.Api.Controllers;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Domain.Entities;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

public class ChildReadingControllerTests
{
    [Fact]
    public void SegmentReadAloudResult_PreservesTheExistingJsonFields()
    {
        var result = new ReadAloudResultDto { SessionId = 5, SegmentId = 6 };
        var json = System.Text.Json.JsonSerializer.SerializeToElement(result,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        Assert.Equal(6, json.GetProperty("segmentId").GetInt32());
        Assert.False(json.TryGetProperty("interactionId", out _));

        result.SegmentId = null;
        result.InteractionId = 70;
        var practice = System.Text.Json.JsonSerializer.SerializeToElement(result,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        Assert.Equal(70, practice.GetProperty("interactionId").GetInt32());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, practice.GetProperty("segmentId").ValueKind);
    }

    private readonly Mock<IChildStoryBrowseService> _browse = new(MockBehavior.Strict);
    private readonly Mock<IChildReadingService> _reading = new(MockBehavior.Strict);
    private readonly Mock<IChildNotebookService> _notebook = new(MockBehavior.Strict);
    private readonly Mock<IChildReadAloudService> _readAloud = new(MockBehavior.Strict);
    private readonly Mock<IChildListeningService> _listening = new(MockBehavior.Strict);
    private readonly Mock<IChildFreeAnswerService> _freeAnswer = new(MockBehavior.Strict);
    private readonly Mock<IChildStorytellingService> _storytelling = new(MockBehavior.Strict);

    private ChildReadingController Controller(params Claim[] claims) =>
        new(_browse.Object, _reading.Object, _notebook.Object, _readAloud.Object, _listening.Object, _freeAnswer.Object, _storytelling.Object)
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")) }
        }
    };

    [Fact]
    public void Controller_IsOnlyForChildSessions()
    {
        var authorize = typeof(ChildReadingController).GetCustomAttribute<AuthorizeAttribute>();

        Assert.NotNull(authorize);
        Assert.Equal("ChildSession", authorize!.Policy);
        Assert.Null(authorize.Roles);
    }

    [Fact]
    public void ReadingController_ExposesTheDocumentedActions()
    {
        var methods = typeof(ChildReadingController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(method => method.Name).OrderBy(name => name).ToArray();

        Assert.Equal(new[] { "CheckStorytellingWakeWord", "Complete", "EnsureVocabularyAudio", "GetContent", "GetDefinition", "GetSignal", "InteractStorytelling", "InteractStorytellingVoice", "LogEvent", "ReadAloud", "ReadAloudPractice", "ReplayListening", "RetellStory", "SaveFreeAnswer", "SaveListeningSteps", "SaveProgress", "SearchStories", "SetBookmark", "SetFavorite", "SetFeeling", "SetListenOnly", "Start", "SubmitListeningAttempt", "UpdateStorytellingPreferences" }, methods);
    }

    [Fact]
    public async Task EnsureVocabularyAudio_ForwardsSessionAndVocabularyId()
    {
        Assert.Equal("sessions/{sessionId:int}/vocabulary/{vocabularyId:int}/audio",
            typeof(ChildReadingController).GetMethod("EnsureVocabularyAudio")!.GetCustomAttribute<HttpPostAttribute>()!.Template);
        var expected = new VocabularyAudioDto { VocabularyId = 9, AudioUrl = "https://cdn.test/vocab-9.mp3" };
        _notebook.Setup(n => n.EnsureVocabularyAudioAsync(100, 22, 9, It.IsAny<CancellationToken>())).ReturnsAsync(expected);
        var result = await Controller(new Claim(ClaimTypes.NameIdentifier, "100"))
            .EnsureVocabularyAudio(22, 9, default);
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Same(expected, Assert.IsType<ApiResponse<VocabularyAudioDto>>(ok.Value).Data);
    }

    [Fact]
    public async Task UpdateStorytellingPreferences_ForwardsSessionAndIdentity()
    {
        Assert.Equal("sessions/{sessionId:int}/storytelling/preferences",
            typeof(ChildReadingController).GetMethod("UpdateStorytellingPreferences")!.GetCustomAttribute<HttpPatchAttribute>()!.Template);
        var request = new UpdateStorytellingPreferencesRequestDto { PlaybackRate = 0.9 };
        var expected = new StorytellingPreferencesDto(0.9, false);
        _storytelling.Setup(s => s.UpdatePreferencesAsync(100, 22, request, It.IsAny<CancellationToken>())).ReturnsAsync(expected);
        var result = await Controller(new Claim(ClaimTypes.NameIdentifier, "100"))
            .UpdateStorytellingPreferences(22, request, default);
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Same(expected, Assert.IsType<ApiResponse<StorytellingPreferencesDto>>(ok.Value).Data);
    }

    [Fact]
    public async Task SetListenOnly_ForwardsValue()
    {
        Assert.Equal("sessions/{sessionId:int}/listen-only",
            typeof(ChildReadingController).GetMethod("SetListenOnly")!.GetCustomAttribute<HttpPutAttribute>()!.Template);
        var expected = new ReadingFlagsDto { ListenOnly = true };
        _reading.Setup(r => r.SetListenOnlyAsync(100, 22, true, It.IsAny<CancellationToken>())).ReturnsAsync(expected);
        var result = await Controller(new Claim(ClaimTypes.NameIdentifier, "100"))
            .SetListenOnly(22, new SetFlagRequestDto { Value = true }, default);
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Same(expected, Assert.IsType<ApiResponse<ReadingFlagsDto>>(ok.Value).Data);
    }

    [Fact]
    public async Task SubmitListeningAttempt_ForwardsSessionAndIdentity()
    {
        Assert.Equal("sessions/{sessionId:int}/interactions/{interactionId:int}/attempts",
            typeof(ChildReadingController).GetMethod("SubmitListeningAttempt")!.GetCustomAttribute<HttpPostAttribute>()!.Template);
        var request = new SubmitListeningAttemptRequestDto { OptionId = 10 };
        var expected = new ListeningAttemptResultDto { InteractionId = 7 };
        _listening.Setup(l => l.SubmitAttemptAsync(100, 22, 7, request, It.IsAny<CancellationToken>())).ReturnsAsync(expected);
        var result = await Controller(new Claim(ClaimTypes.NameIdentifier, "100"))
            .SubmitListeningAttempt(22, 7, request, default);
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Same(expected, Assert.IsType<ApiResponse<ListeningAttemptResultDto>>(ok.Value).Data);
    }

    [Fact]
    public async Task ReplayListening_ForwardsSessionAndChildIdentity()
    {
        Assert.Equal("sessions/{sessionId:int}/listening/{interactionId:int}/replay",
            typeof(ChildReadingController).GetMethod("ReplayListening")!.GetCustomAttribute<HttpPostAttribute>()!.Template);
        _listening.Setup(l => l.ReplayAsync(100, 22, 7, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var result = await Controller(new Claim(ClaimTypes.NameIdentifier, "100")).ReplayListening(22, 7, default);
        Assert.IsType<NoContentResult>(result);
        _listening.Verify(l => l.ReplayAsync(100, 22, 7, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SaveListeningSteps_ForwardsSessionAndChildIdentity()
    {
        Assert.Equal("sessions/{sessionId:int}/listening/{interactionId:int}/steps",
            typeof(ChildReadingController).GetMethod("SaveListeningSteps")!.GetCustomAttribute<HttpPatchAttribute>()!.Template);
        using var cts = new CancellationTokenSource();
        var request = new ListeningStepsRequestDto { Sound = "tried", Trace = "skipped" };
        _listening.Setup(service => service.SaveStepsAsync(100, 22, 7, request, cts.Token)).Returns(Task.CompletedTask);
        var result = await Controller(new Claim(ClaimTypes.NameIdentifier, "100"))
            .SaveListeningSteps(22, 7, request, cts.Token);
        Assert.IsType<OkObjectResult>(result);
        _listening.VerifyAll();
    }

    [Fact]
    public void SetFeeling_UsesDocumentedRoute()
    {
        Assert.Equal("sessions/{sessionId:int}/feeling",
            typeof(ChildReadingController).GetMethod("SetFeeling")!.GetCustomAttribute<HttpPutAttribute>()!.Template);
    }

    [Fact]
    public async Task SetFeeling_ForwardsTokenIdentitySessionAndRequest()
    {
        using var cts = new CancellationTokenSource();
        var request = new SetFeelingRequestDto { Feeling = "Like" };
        var expected = new ReadingFeelingDto { SessionId = 22, Feeling = "Like", Label = "Thích" };
        _reading.Setup(r => r.SetFeelingAsync(100, 22, request, cts.Token)).ReturnsAsync(expected);
        var controller = Controller(new Claim(ClaimTypes.NameIdentifier, "100"));

        var result = await controller.SetFeeling(22, request, cts.Token);

        var response = Assert.IsType<ApiResponse<ReadingFeelingDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Same(expected, response.Data);
        _reading.VerifyAll();
    }

    [Fact]
    public async Task SetFeeling_MissingIdentity_DoesNotCallService()
    {
        var controller = Controller();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            controller.SetFeeling(22, new SetFeelingRequestDto { Feeling = "Like" }, CancellationToken.None));

        _reading.VerifyNoOtherCalls();
    }

    [Fact]
    public void Controller_UsesDocumentedRoutes()
    {
        var type = typeof(ChildReadingController);
        Assert.Equal("api/v1/child/reading", type.GetCustomAttribute<RouteAttribute>()!.Template);
        Assert.Equal("stories", type.GetMethod("SearchStories")!.GetCustomAttribute<HttpGetAttribute>()!.Template);
        Assert.Equal("sessions", type.GetMethod("Start")!.GetCustomAttribute<HttpPostAttribute>()!.Template);
        Assert.Equal("sessions/{sessionId:int}/content", type.GetMethod("GetContent")!.GetCustomAttribute<HttpGetAttribute>()!.Template);
        Assert.Equal("sessions/{sessionId:int}/progress", type.GetMethod("SaveProgress")!.GetCustomAttribute<HttpPutAttribute>()!.Template);
    }

    [Theory]
    [InlineData(ClaimTypes.NameIdentifier)]
    [InlineData("sub")]
    public async Task Start_UsesChildIdentityAndSessionKeyFromClaims(string claimType)
    {
        using var cts = new CancellationTokenSource();
        var request = new StartReadingRequestDto { StoryId = 10 };
        var expected = new ReadingSessionStartedDto { SessionId = 22, StoryId = 10 };
        _reading.Setup(r => r.StartAsync(100, "key", request, cts.Token)).ReturnsAsync(expected);
        var controller = Controller(new Claim(claimType, "100"), new Claim(ChildSession.SessionClaimType, "key"));

        var result = await controller.Start(request, cts.Token);

        var response = Assert.IsType<ApiResponse<ReadingSessionStartedDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.True(response.Success);
        Assert.Same(expected, response.Data);
        _reading.VerifyAll();
    }

    [Fact]
    public async Task SearchStories_UsesChildIdentityAndQuery()
    {
        using var cts = new CancellationTokenSource();
        var query = new ChildStoryQueryDto { Search = "thỏ", Source = "mine" };
        var expected = new ChildStoryPageDto();
        _browse.Setup(b => b.SearchAsync(100, query, cts.Token)).ReturnsAsync(expected);
        var controller = Controller(new Claim(ClaimTypes.NameIdentifier, "100"));

        var result = await controller.SearchStories(query, cts.Token);

        var response = Assert.IsType<ApiResponse<ChildStoryPageDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Same(expected, response.Data);
        _browse.VerifyAll();
    }

    [Fact]
    public async Task Start_MissingSessionClaim_DoesNotCallService()
    {
        var controller = Controller(new Claim(ClaimTypes.NameIdentifier, "100"));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            controller.Start(new StartReadingRequestDto { StoryId = 10 }, CancellationToken.None));
        _reading.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("invalid")]
    public async Task SearchStories_InvalidIdentity_DoesNotCallService(string? identifier)
    {
        var controller = identifier == null ? Controller() : Controller(new Claim(ClaimTypes.NameIdentifier, identifier));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            controller.SearchStories(new ChildStoryQueryDto(), CancellationToken.None));
        _browse.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetContent_ForwardsTokenIdentitySessionAndCancellation()
    {
        using var cts = new CancellationTokenSource();
        var expected = new ReadingContentDto { SessionId = 22, StoryId = 10 };
        _reading.Setup(r => r.GetContentAsync(100, 22, cts.Token)).ReturnsAsync(expected);
        var controller = Controller(new Claim(ClaimTypes.NameIdentifier, "100"));

        var result = await controller.GetContent(22, cts.Token);

        var response = Assert.IsType<ApiResponse<ReadingContentDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.True(response.Success);
        Assert.Same(expected, response.Data);
        _reading.VerifyAll();
    }

    [Fact]
    public async Task SaveProgress_ForwardsTokenIdentitySessionRequestAndCancellation()
    {
        using var cts = new CancellationTokenSource();
        var request = new SaveProgressRequestDto { Page = 3, ReadingMode = "ReadFirst", AddedSeconds = 30 };
        var expected = new ReadingProgressDto { SessionId = 22, Page = 3, ReadingMode = "ReadFirst", TimeSpentSeconds = 30 };
        _reading.Setup(r => r.SaveProgressAsync(100, 22, request, cts.Token)).ReturnsAsync(expected);
        var controller = Controller(new Claim(ClaimTypes.NameIdentifier, "100"));

        var result = await controller.SaveProgress(22, request, cts.Token);

        var response = Assert.IsType<ApiResponse<ReadingProgressDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.True(response.Success);
        Assert.Same(expected, response.Data);
        _reading.VerifyAll();
    }

    [Fact]
    public void CompletionAndFlagActions_UseDocumentedRoutes()
    {
        var type = typeof(ChildReadingController);
        Assert.Equal("sessions/{sessionId:int}/complete", type.GetMethod("Complete")!.GetCustomAttribute<HttpPostAttribute>()!.Template);
        Assert.Equal("sessions/{sessionId:int}/bookmark", type.GetMethod("SetBookmark")!.GetCustomAttribute<HttpPutAttribute>()!.Template);
        Assert.Equal("sessions/{sessionId:int}/favorite", type.GetMethod("SetFavorite")!.GetCustomAttribute<HttpPutAttribute>()!.Template);
    }

    [Fact]
    public async Task Complete_ForwardsTokenIdentitySessionAndCancellation()
    {
        using var cts = new CancellationTokenSource();
        var expected = new ReadingCompletedDto { SessionId = 22, StoryId = 10, RoadmapStepCompleted = true };
        _reading.Setup(r => r.CompleteAsync(100, 22, cts.Token)).ReturnsAsync(expected);
        var controller = Controller(new Claim(ClaimTypes.NameIdentifier, "100"));

        var result = await controller.Complete(22, cts.Token);

        var response = Assert.IsType<ApiResponse<ReadingCompletedDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.True(response.Success);
        Assert.Same(expected, response.Data);
        _reading.VerifyAll();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SetBookmark_ForwardsValue(bool value)
    {
        using var cts = new CancellationTokenSource();
        var expected = new ReadingFlagsDto { IsBookmarked = value };
        _reading.Setup(r => r.SetBookmarkAsync(100, 22, value, cts.Token)).ReturnsAsync(expected);
        var controller = Controller(new Claim(ClaimTypes.NameIdentifier, "100"));

        var result = await controller.SetBookmark(22, new SetFlagRequestDto { Value = value }, cts.Token);

        var response = Assert.IsType<ApiResponse<ReadingFlagsDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Same(expected, response.Data);
        _reading.VerifyAll();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SetFavorite_ForwardsValue(bool value)
    {
        using var cts = new CancellationTokenSource();
        var expected = new ReadingFlagsDto { IsFavorited = value };
        _reading.Setup(r => r.SetFavoriteAsync(100, 22, value, cts.Token)).ReturnsAsync(expected);
        var controller = Controller(new Claim(ClaimTypes.NameIdentifier, "100"));

        var result = await controller.SetFavorite(22, new SetFlagRequestDto { Value = value }, cts.Token);

        var response = Assert.IsType<ApiResponse<ReadingFlagsDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Same(expected, response.Data);
        _reading.VerifyAll();
    }

    [Fact]
    public async Task CompletionAndFlags_MissingIdentity_DoNotCallService()
    {
        var controller = Controller();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => controller.Complete(22, CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            controller.SetBookmark(22, new SetFlagRequestDto { Value = true }, CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            controller.SetFavorite(22, new SetFlagRequestDto { Value = true }, CancellationToken.None));

        _reading.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ContentAndProgress_MissingIdentity_DoNotCallService()
    {
        var controller = Controller();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => controller.GetContent(22, CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            controller.SaveProgress(22, new SaveProgressRequestDto { Page = 1 }, CancellationToken.None));

        _reading.VerifyNoOtherCalls();
    }

    [Fact]
    public void NotebookController_IsOnlyForChildSessions_AndExposesCollectListRemove()
    {
        var type = typeof(ChildNotebookController);
        var authorize = type.GetCustomAttribute<AuthorizeAttribute>();
        var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(method => method.Name).OrderBy(name => name).ToArray();

        Assert.NotNull(authorize);
        Assert.Equal("ChildSession", authorize!.Policy);
        Assert.Equal(new[] { "Collect", "List", "Remove" }, methods);
    }

    private static IFormFile AudioFile(byte[] bytes, string contentType) =>
        new FormFile(new MemoryStream(bytes), 0, bytes.Length, "audio", "reading.webm")
        {
            Headers = new HeaderDictionary(), ContentType = contentType
        };

    [Fact]
    public void ReadAloud_UsesDocumentedRoute_AndKeepsAcceptedAudioInMemory()
    {
        var method = typeof(ChildReadingController).GetMethod(nameof(ChildReadingController.ReadAloud))!;
        var limits = method.GetCustomAttribute<RequestFormLimitsAttribute>();

        Assert.Equal("sessions/{sessionId:int}/segments/{segmentId:int}/read-aloud",
            method.GetCustomAttribute<HttpPostAttribute>()!.Template);
        Assert.NotNull(limits);
        Assert.True(limits.MemoryBufferThreshold >= ReadAloudPolicy.MaxAudioBytes + 100_000);
        Assert.True(limits.MultipartBodyLengthLimit >= ReadAloudPolicy.MaxAudioBytes);
    }

    [Fact]
    public async Task ReadAloud_PassesAudioBytesAndContentTypeToTheService()
    {
        ReadAloudRequest? captured = null;
        _readAloud.Setup(s => s.CheckAsync(100, 5, 6, It.IsAny<ReadAloudRequest>(), It.IsAny<CancellationToken>()))
            .Callback((int _, int _, int _, ReadAloudRequest request, CancellationToken _) => captured = request)
            .ReturnsAsync(new ReadAloudResultDto { SessionId = 5, SegmentId = 6, Message = "Bé đọc hay quá!" });

        var result = await Controller(new Claim(ClaimTypes.NameIdentifier, "100"))
            .ReadAloud(5, 6, new ReadAloudForm { Audio = AudioFile([1, 2, 3], "audio/webm") }, default);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(6, Assert.IsType<ApiResponse<ReadAloudResultDto>>(ok.Value).Data!.SegmentId);
        Assert.Equal(new byte[] { 1, 2, 3 }, captured!.Audio);
        Assert.Equal("audio/webm", captured.ContentType);
    }

    [Fact]
    public async Task ReadAloud_TooLargeFile_IsRejectedBeforeReading()
    {
        var huge = AudioFile(new byte[ReadAloudPolicy.MaxAudioBytes + 1], "audio/webm");

        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            Controller(new Claim(ClaimTypes.NameIdentifier, "100")).ReadAloud(5, 6, new ReadAloudForm { Audio = huge }, default));

        Assert.Equal(ReadAloudPolicy.AudioTooLargeMessage, error.Message);
        _readAloud.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ReadAloud_MissingFile_SendsEmptyAudio()
    {
        _readAloud.Setup(s => s.CheckAsync(100, 5, 6, It.Is<ReadAloudRequest>(r => r.Audio.Length == 0),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BadRequestException(ReadAloudPolicy.EmptyAudioMessage));

        await Assert.ThrowsAsync<BadRequestException>(() =>
            Controller(new Claim(ClaimTypes.NameIdentifier, "100")).ReadAloud(5, 6, new ReadAloudForm(), default));
    }
    [Fact]
    public async Task ReadAloudPractice_UsesDocumentedRoute_AndPassesAudioToTheService()
    {
        var method = typeof(ChildReadingController).GetMethod(nameof(ChildReadingController.ReadAloudPractice))!;
        Assert.Equal("sessions/{sessionId:int}/read-aloud-practice/{interactionId:int}",
            method.GetCustomAttribute<HttpPostAttribute>()!.Template);
        Assert.True(method.GetCustomAttribute<RequestFormLimitsAttribute>()!.MemoryBufferThreshold >= ReadAloudPolicy.MaxAudioBytes + 100_000);

        ReadAloudRequest? captured = null;
        _readAloud.Setup(s => s.CheckPracticeAsync(100, 5, 70, It.IsAny<ReadAloudRequest>(), It.IsAny<CancellationToken>()))
            .Callback((int _, int _, int _, ReadAloudRequest request, CancellationToken _) => captured = request)
            .ReturnsAsync(new ReadAloudResultDto { SessionId = 5, InteractionId = 70, Message = "Bé đọc hay quá!" });

        var result = await Controller(new Claim(ClaimTypes.NameIdentifier, "100"))
            .ReadAloudPractice(5, 70, new ReadAloudForm { Audio = AudioFile([1, 2, 3], "audio/webm") }, default);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(70, Assert.IsType<ApiResponse<ReadAloudResultDto>>(ok.Value).Data!.InteractionId);
        Assert.Equal(new byte[] { 1, 2, 3 }, captured!.Audio);
        Assert.Equal("audio/webm", captured.ContentType);
    }
}
