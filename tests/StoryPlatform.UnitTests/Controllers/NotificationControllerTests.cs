using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using StoryPlatform.Api.Controllers;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.Notifications.DTOs;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using Xunit;

namespace StoryPlatform.UnitTests.Controllers;

public class NotificationControllerTests
{
    private readonly Mock<INotificationService> _service = new();
    private readonly NotificationController _sut;

    public NotificationControllerTests()
    {
        _sut = new NotificationController(_service.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        new[] { new Claim(ClaimTypes.NameIdentifier, "7") }, "TestAuth"))
                }
            }
        };
    }

    [Fact]
    public async Task ListNotifications_DelegatesWithCurrentUser()
    {
        var expected = new List<NotificationDto> { new() { Id = 1 } };
        _service.Setup(service => service.ListAsync(
            7, null, It.IsAny<CancellationToken>())).ReturnsAsync(expected);

        var response = await _sut.ListNotifications(null, CancellationToken.None);

        var result = Assert.IsType<OkObjectResult>(response.Result);
        Assert.Same(expected, Assert.IsType<ApiResponse<List<NotificationDto>>>(result.Value).Data);
    }

    [Fact]
    public async Task ListNotificationsPaged_DelegatesWithCurrentUser()
    {
        var expected = new PagedResult<NotificationDto>([new() { Id = 1 }], 21, 2, 20);
        _service.Setup(service => service.ListPagedAsync(
            7, "stories", true, 2, 20, It.IsAny<CancellationToken>())).ReturnsAsync(expected);

        var response = await _sut.ListNotificationsPaged("stories", true, 2, 20, CancellationToken.None);

        var result = Assert.IsType<OkObjectResult>(response.Result);
        Assert.Same(expected, Assert.IsType<ApiResponse<PagedResult<NotificationDto>>>(result.Value).Data);
    }

    [Fact]
    public async Task GetUnreadCount_DelegatesWithCurrentUser()
    {
        _service.Setup(service => service.GetUnreadCountAsync(
            7, It.IsAny<CancellationToken>())).ReturnsAsync(4);

        var response = await _sut.GetUnreadCount(CancellationToken.None);

        var result = Assert.IsType<OkObjectResult>(response.Result);
        Assert.Equal(4, Assert.IsType<ApiResponse<int>>(result.Value).Data);
    }

    [Fact]
    public async Task MarkAsRead_DelegatesWithCurrentUser()
    {
        var response = await _sut.MarkAsRead(5, CancellationToken.None);

        Assert.IsType<OkObjectResult>(response.Result);
        _service.Verify(service => service.MarkAsReadAsync(
            5, 7, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DeleteNotification_DelegatesWithCurrentUser()
    {
        var response = await _sut.DeleteNotification(5, CancellationToken.None);

        Assert.IsType<OkObjectResult>(response.Result);
        _service.Verify(service => service.DeleteAsync(
            5, 7, It.IsAny<CancellationToken>()), Times.Once);
    }
}
