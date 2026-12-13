using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Domain.Entities;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildProfiles.AccessCredentials;

/// <summary>Report 5 gap case for ChildAccessCredentialService.StartSupervisedSessionAsync.</summary>
public partial class ChildAccessCredentialServiceTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Gap_StartSupervisedSession_BlankSupervisorToken_ThrowsUnauthorized(string token)
    {
        AllowSupervision();

        var error = await Assert.ThrowsAsync<UnauthorizedException>(() => _sut.StartSupervisedSessionAsync(1, 2, token));

        Assert.Equal("Phiên Supervisor không hợp lệ hoặc đã hết hạn. Vui lòng đăng nhập lại.", error.Message);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}
