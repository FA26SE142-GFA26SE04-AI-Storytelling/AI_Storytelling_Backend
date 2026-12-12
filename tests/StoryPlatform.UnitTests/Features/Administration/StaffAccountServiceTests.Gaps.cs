using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Administration;

/// <summary>Report 5 gap cases for StaffAccountService: suspended actor on every management action and non-active targets.</summary>
public partial class StaffAccountServiceTests
{
    public enum StaffOp { ResendInvite, CancelInvite, Deactivate, Reactivate }

    [Theory]
    [InlineData(StaffOp.ResendInvite)]
    [InlineData(StaffOp.CancelInvite)]
    [InlineData(StaffOp.Deactivate)]
    [InlineData(StaffOp.Reactivate)]
    public async Task Gap_SuspendedActor_ThrowsForbidden(StaffOp op)
    {
        _admin.Status = AccountStatus.Suspended;
        var target = op is StaffOp.ResendInvite or StaffOp.CancelInvite ? PendingStaff(UserRole.Moderator) : ActiveStaff(UserRole.Moderator);
        if (op == StaffOp.Reactivate) target.Status = AccountStatus.Suspended;
        ReturnTarget(target);
        var before = target.Status;

        Task action = op switch
        {
            StaffOp.ResendInvite => _sut.ResendInviteAsync(_admin.Id, target.Id),
            StaffOp.CancelInvite => _sut.CancelInviteAsync(_admin.Id, target.Id),
            StaffOp.Deactivate => _sut.DeactivateAsync(_admin.Id, target.Id, "Vi phạm quy định"),
            _ => _sut.ReactivateAsync(_admin.Id, target.Id)
        };
        var error = await Assert.ThrowsAsync<ForbiddenException>(() => action);

        Assert.Equal("Chỉ quản trị viên đang hoạt động mới được quản lý tài khoản vận hành.", error.Message);
        Assert.Equal(before, target.Status);
        _emailSenderMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Gap_Deactivate_RegisteredTarget_ThrowsConflict()
    {
        var target = ActiveStaff(UserRole.Moderator);
        target.Status = AccountStatus.Registered;
        ReturnTarget(target);

        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.DeactivateAsync(_admin.Id, target.Id, "Vi phạm quy định"));

        Assert.Equal("Chỉ vô hiệu hóa được tài khoản đang hoạt động.", error.Message);
        Assert.Equal(AccountStatus.Registered, target.Status);
        _sweepServiceMock.VerifyNoOtherCalls();
    }
}
