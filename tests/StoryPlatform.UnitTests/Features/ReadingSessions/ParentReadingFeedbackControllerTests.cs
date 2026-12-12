using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using StoryPlatform.Api.Controllers;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

public class ParentReadingFeedbackControllerTests
{
    [Fact]
    public async Task Reflection_ForwardsParentChildAndSession()
    {
        using var cts = new CancellationTokenSource();
        var expected = new ParentStoryReflectionDto { SessionId = 5 };
        _reflections.Setup(s => s.GetAsync(7, 100, 5, cts.Token)).ReturnsAsync(expected);

        var result = await Controller(new Claim(ClaimTypes.NameIdentifier, "7")).Reflection(100, 5, cts.Token);

        var response = Assert.IsType<ApiResponse<ParentStoryReflectionDto>>(
            Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Same(expected, response.Data);
        _reflections.VerifyAll();
    }

    [Fact]
    public async Task DeleteReflectionNote_ForwardsIds()
    {
        using var cts = new CancellationTokenSource();
        _reflections.Setup(s => s.DeleteNoteAsync(7, 100, 5, cts.Token)).Returns(Task.CompletedTask);

        var result = await Controller(new Claim(ClaimTypes.NameIdentifier, "7")).DeleteReflectionNote(100, 5, cts.Token);

        Assert.IsType<OkObjectResult>(result.Result);
        _reflections.VerifyAll();
    }
    private readonly Mock<IParentReadAloudRecordingService> _readAloud = new(MockBehavior.Strict);
    private readonly Mock<IParentStoryReflectionService> _reflections = new(MockBehavior.Strict);
    private readonly Mock<IParentReadingFeedbackService> _service = new(MockBehavior.Strict);
    private readonly Mock<IChildRewardService> _rewards = new(MockBehavior.Strict);

    private ParentReadingFeedbackController Controller(params Claim[] claims) => new(_service.Object, _readAloud.Object, _reflections.Object, _rewards.Object)
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")) }
        }
    };

    [Fact]
    public async Task Badges_PassesTheCallerAsOwner()
    {
        var badges = new List<ChildBadgeDto> { new() { Code = "BOOKWORM", Name = "Mọt sách", Earned = true } };
        _rewards.Setup(r => r.GetBadgesForOwnerAsync(5, 9, It.IsAny<CancellationToken>())).ReturnsAsync(badges);

        var result = await Controller(new Claim(ClaimTypes.NameIdentifier, "5")).Badges(9, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Same(badges, Assert.IsType<ApiResponse<IReadOnlyList<ChildBadgeDto>>>(ok.Value).Data);
    }

    [Fact]
    public void Controller_IsOnlyForParents_AndExposesListQuizAndOverview()
    {
        var type = typeof(ParentReadingFeedbackController);
        var authorize = type.GetCustomAttribute<AuthorizeAttribute>();
        var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(method => method.Name).OrderBy(name => name).ToArray();

        Assert.NotNull(authorize);
        Assert.Equal("User", authorize!.GrantedRoles());
        Assert.Equal(new[] { "Badges", "DeleteReadAloudRecording", "DeleteReflectionNote", "List", "Overview", "Quiz", "ReadAloudRecordings", "Reflection" }, methods);
        Assert.Equal("{childProfileId:int}/badges", type.GetMethod("Badges")!.GetCustomAttribute<HttpGetAttribute>()!.Template);
        Assert.Equal("{childProfileId:int}/sessions/{sessionId:int}/reflection",
            type.GetMethod("Reflection")!.GetCustomAttribute<HttpGetAttribute>()!.Template);
        Assert.Equal("{childProfileId:int}/sessions/{sessionId:int}/reflection/note",
            type.GetMethod("DeleteReflectionNote")!.GetCustomAttribute<HttpDeleteAttribute>()!.Template);
        Assert.Equal("{childProfileId:int}/sessions/{sessionId:int}/read-aloud",
            type.GetMethod("ReadAloudRecordings")!.GetCustomAttribute<HttpGetAttribute>()!.Template);
        Assert.Equal("{childProfileId:int}/sessions/{sessionId:int}/read-aloud/{recordingId:int}",
            type.GetMethod("DeleteReadAloudRecording")!.GetCustomAttribute<HttpDeleteAttribute>()!.Template);
        Assert.Equal("{childProfileId:int}", type.GetMethod("List")!.GetCustomAttribute<HttpGetAttribute>()!.Template);
        Assert.Equal("{childProfileId:int}/sessions/{sessionId:int}/quiz",
            type.GetMethod("Quiz")!.GetCustomAttribute<HttpGetAttribute>()!.Template);
        Assert.Equal("{childProfileId:int}/overview",
            type.GetMethod("Overview")!.GetCustomAttribute<HttpGetAttribute>()!.Template);
    }

    [Fact]
    public async Task Overview_ForwardsParentChildAndQuery()
    {
        using var cts = new CancellationTokenSource();
        var query = new ParentReadingOverviewQueryDto { From = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc) };
        var expected = new ParentReadingOverviewDto { CompletedSessions = 3 };
        _service.Setup(s => s.GetOverviewAsync(7, 100, query, cts.Token)).ReturnsAsync(expected);

        var result = await Controller(new Claim(ClaimTypes.NameIdentifier, "7")).Overview(100, query, cts.Token);

        var response = Assert.IsType<ApiResponse<ParentReadingOverviewDto>>(
            Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Same(expected, response.Data);
        _service.VerifyAll();
    }

    [Fact]
    public async Task List_ForwardsParentChildAndQuery()
    {
        using var cts = new CancellationTokenSource();
        var query = new ParentReadingFeedbackQueryDto { PageIndex = 2, PageSize = 10 };
        var expected = new PagedResult<ParentReadingFeedbackItemDto>(
            new List<ParentReadingFeedbackItemDto>(), 0, 2, 10);
        _service.Setup(s => s.ListAsync(7, 100, query, cts.Token)).ReturnsAsync(expected);

        var result = await Controller(new Claim(ClaimTypes.NameIdentifier, "7")).List(100, query, cts.Token);

        var response = Assert.IsType<ApiResponse<PagedResult<ParentReadingFeedbackItemDto>>>(
            Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Same(expected, response.Data);
        _service.VerifyAll();
    }

    [Fact]
    public async Task List_MissingIdentity_DoesNotCallService()
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Controller().List(100, new ParentReadingFeedbackQueryDto(), CancellationToken.None));

        _service.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Quiz_ForwardsParentChildAndSession()
    {
        using var cts = new CancellationTokenSource();
        var expected = new ParentQuizDetailDto { SessionId = 5 };
        _service.Setup(s => s.GetQuizAsync(7, 100, 5, cts.Token)).ReturnsAsync(expected);

        var result = await Controller(new Claim(ClaimTypes.NameIdentifier, "7")).Quiz(100, 5, cts.Token);

        var response = Assert.IsType<ApiResponse<ParentQuizDetailDto>>(
            Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Same(expected, response.Data);
        _service.VerifyAll();
    }
    [Fact]
    public async Task ReadAloudRecordings_ForwardsParentChildAndSession()
    {
        using var cts = new CancellationTokenSource();
        var expected = new ParentReadAloudRecordingsDto { SessionId = 5 };
        _readAloud.Setup(s => s.ListAsync(7, 100, 5, cts.Token)).ReturnsAsync(expected);

        var result = await Controller(new Claim(ClaimTypes.NameIdentifier, "7")).ReadAloudRecordings(100, 5, cts.Token);

        var response = Assert.IsType<ApiResponse<ParentReadAloudRecordingsDto>>(
            Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Same(expected, response.Data);
        _readAloud.VerifyAll();
    }

    [Fact]
    public async Task DeleteReadAloudRecording_ForwardsIds()
    {
        using var cts = new CancellationTokenSource();
        _readAloud.Setup(s => s.DeleteAsync(7, 100, 5, 9, cts.Token)).Returns(Task.CompletedTask);

        var result = await Controller(new Claim(ClaimTypes.NameIdentifier, "7")).DeleteReadAloudRecording(100, 5, 9, cts.Token);

        Assert.IsType<OkObjectResult>(result.Result);
        _readAloud.VerifyAll();
    }
}
