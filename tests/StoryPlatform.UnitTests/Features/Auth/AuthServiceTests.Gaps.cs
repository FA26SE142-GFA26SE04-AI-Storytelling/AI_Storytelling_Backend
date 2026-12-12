using System;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Security;
using StoryPlatform.Application.Features.Auth.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Auth;

/// <summary>Report 5 gap cases for AuthService: guards of profile, email-change, register, login and verify-email.</summary>
public partial class AuthServiceTests
{
    private const string LockedMessage =
        "Tài khoản tạm thời bị khoá do nhập sai mật khẩu quá 5 lần. Vui lòng thử lại sau 15 phút.";
    private const string MissingAccountMessage = "Không tìm thấy Tài khoản với mã định danh [999].";
    private const string OperationalEmailMessage =
        "Tài khoản vận hành không tự đổi email — vui lòng liên hệ quản trị viên.";

    private UserAccount GivenUserById(UserAccount? user, int id = 1)
    {
        _userRepoMock.Setup(r => r.GetByIdAsync(id, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        return user!;
    }

    private void GivenEmailTaken(bool taken) =>
        _userRepoMock.Setup(r => r.ExistsAsync(It.IsAny<Expression<Func<UserAccount, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(taken);

    private static UserAccount WithPendingEmail(UserAccount user)
    {
        user.PendingEmail = "new@example.com";
        user.PendingEmailOtpHash = OtpHelper.Hash(OtpHelper.EmailChangePurpose, "new@example.com", "123456");
        user.PendingEmailOtpExpiresAt = DateTime.UtcNow.AddMinutes(5);
        return user;
    }

    private static RequestEmailChangeRequestDto EmailChange(string newEmail = "new@example.com") =>
        new() { CurrentPassword = "CurrentPass@123", NewEmail = newEmail };

    // ---- ChangePassword ----

    [Fact]
    public async Task Gap_ChangePassword_AccountTemporarilyLocked_ThrowsForbidden()
    {
        var user = GivenUserById(CreateUser());
        user.LockedUntil = DateTime.UtcNow.AddMinutes(10);

        var error = await Assert.ThrowsAsync<ForbiddenException>(() => _sut.ChangePasswordAsync(1, new ChangePasswordRequestDto
        {
            CurrentPassword = "CurrentPass@123", NewPassword = "NewPass@123", ConfirmPassword = "NewPass@123"
        }));

        Assert.Equal(LockedMessage, error.Message);
        _passwordHasherMock.Verify(p => p.VerifyPassword(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    // ---- ConfirmEmailChange ----

    [Fact]
    public async Task Gap_ConfirmEmailChange_UnknownUser_ThrowsNotFound()
    {
        GivenUserById(null, 999);

        var error = await Assert.ThrowsAsync<NotFoundException>(() =>
            _sut.ConfirmEmailChangeAsync(999, new ConfirmEmailChangeRequestDto { Otp = "123456" }));

        Assert.Equal(MissingAccountMessage, error.Message);
    }

    [Fact]
    public async Task Gap_ConfirmEmailChange_OperationalAccount_ThrowsForbidden()
    {
        var moderator = WithPendingEmail(CreateModeratorUser());
        GivenUserById(moderator, moderator.Id);

        var error = await Assert.ThrowsAsync<ForbiddenException>(() =>
            _sut.ConfirmEmailChangeAsync(moderator.Id, new ConfirmEmailChangeRequestDto { Otp = "123456" }));

        Assert.Equal(OperationalEmailMessage, error.Message);
    }

    [Fact]
    public async Task Gap_ConfirmEmailChange_NoPendingRequest_ThrowsBadRequest()
    {
        GivenUserById(CreateUser());

        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.ConfirmEmailChangeAsync(1, new ConfirmEmailChangeRequestDto { Otp = "123456" }));

        Assert.Equal("Không có yêu cầu đổi email nào đang chờ xác thực.", error.Message);
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(5, true)]
    public async Task Gap_ConfirmEmailChange_FailedAttemptsBoundary(int attempts, bool blocked)
    {
        var user = GivenUserById(WithPendingEmail(CreateUser()));
        user.PendingEmailOtpFailedAttempts = attempts;
        GivenEmailTaken(false);

        if (!blocked)
        {
            await _sut.ConfirmEmailChangeAsync(1, new ConfirmEmailChangeRequestDto { Otp = "123456" });
            Assert.Equal("new@example.com", user.Email);
            return;
        }

        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.ConfirmEmailChangeAsync(1, new ConfirmEmailChangeRequestDto { Otp = "123456" }));
        Assert.Equal("Bạn đã nhập sai quá nhiều lần. Vui lòng gửi lại yêu cầu đổi email.", error.Message);
        Assert.Equal("parent1@example.com", user.Email);
    }

    [Fact]
    public async Task Gap_ConfirmEmailChange_ExpiredCode_ThrowsBadRequest()
    {
        var user = GivenUserById(WithPendingEmail(CreateUser()));
        user.PendingEmailOtpExpiresAt = DateTime.UtcNow.AddMinutes(-1);

        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.ConfirmEmailChangeAsync(1, new ConfirmEmailChangeRequestDto { Otp = "123456" }));

        Assert.Equal("Mã xác thực đã hết hạn. Vui lòng gửi lại yêu cầu đổi email.", error.Message);
    }

    [Fact]
    public async Task Gap_ConfirmEmailChange_EmailTakenMeanwhile_ThrowsBadRequest()
    {
        var user = GivenUserById(WithPendingEmail(CreateUser()));
        GivenEmailTaken(true);

        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.ConfirmEmailChangeAsync(1, new ConfirmEmailChangeRequestDto { Otp = "123456" }));

        Assert.Equal("Email này đã được sử dụng bởi tài khoản khác.", error.Message);
        Assert.Equal("parent1@example.com", user.Email);
    }

    // ---- GetCurrentUserProfile ----

    [Fact]
    public async Task Gap_GetCurrentUserProfile_ExistingUser_ReturnsProfile()
    {
        GivenUserById(CreateUser());

        var profile = await _sut.GetCurrentUserProfileAsync(1);

        Assert.Equal((1, "parent_demo1", "parent1@example.com", "Tran Thi Hoa"),
            (profile.Id, profile.Username, profile.Email, profile.FullName));
        Assert.Equal(("User", "Active", false), (profile.Role, profile.Status, profile.IsPartner));
    }

    [Fact]
    public async Task Gap_GetCurrentUserProfile_UnknownUser_ThrowsNotFound()
    {
        GivenUserById(null, 999);

        var error = await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetCurrentUserProfileAsync(999));

        Assert.Equal(MissingAccountMessage, error.Message);
    }

    // ---- Login ----

    [Fact]
    public async Task Gap_Login_UnknownIdentifier_ThrowsBadRequest()
    {
        _userRepoMock
            .Setup(r => r.FirstOrDefaultAsync(It.IsAny<Expression<Func<UserAccount, bool>>>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserAccount?)null);

        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.LoginAsync(new LoginRequestDto { Identifier = "unknown01@example.com", Password = "Demo@123" }));

        Assert.Equal("Tên đăng nhập hoặc mật khẩu không chính xác.", error.Message);
    }

    // ---- Register ----

    private static RegisterRequestDto Registration() => new()
    {
        Username = "parent01", Email = "parent01@example.com", FullName = "Parent One",
        Password = "Password@123", ConfirmPassword = "Password@123"
    };

    [Fact]
    public async Task Gap_Register_EmailAlreadyUsed_ThrowsBadRequest()
    {
        GivenEmailTaken(true);

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.RegisterAsync(Registration()));

        Assert.Equal("Email 'parent01@example.com' đã được sử dụng trong hệ thống.", error.Message);
        _userRepoMock.Verify(r => r.AddAsync(It.IsAny<UserAccount>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Gap_Register_UsernameAlreadyUsed_ThrowsBadRequest()
    {
        _userRepoMock.SetupSequence(r => r.ExistsAsync(It.IsAny<Expression<Func<UserAccount, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false)
            .ReturnsAsync(true);

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.RegisterAsync(Registration()));

        Assert.Equal("Tên đăng nhập 'parent01' đã tồn tại.", error.Message);
        _userRepoMock.Verify(r => r.AddAsync(It.IsAny<UserAccount>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---- RequestEmailChange ----

    [Fact]
    public async Task Gap_RequestEmailChange_UnknownUser_ThrowsNotFound()
    {
        GivenUserById(null, 999);

        var error = await Assert.ThrowsAsync<NotFoundException>(() => _sut.RequestEmailChangeAsync(999, EmailChange()));

        Assert.Equal(MissingAccountMessage, error.Message);
    }

    [Fact]
    public async Task Gap_RequestEmailChange_AccountTemporarilyLocked_ThrowsForbidden()
    {
        var user = GivenUserById(CreateUser());
        user.LockedUntil = DateTime.UtcNow.AddMinutes(10);

        var error = await Assert.ThrowsAsync<ForbiddenException>(() => _sut.RequestEmailChangeAsync(1, EmailChange()));

        Assert.Equal(LockedMessage, error.Message);
    }

    [Fact]
    public async Task Gap_RequestEmailChange_WrongCurrentPassword_CountsFailureAndThrows()
    {
        var user = GivenUserById(CreateUser());
        _passwordHasherMock.Setup(p => p.VerifyPassword(It.IsAny<string>(), It.IsAny<string>())).Returns(false);

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.RequestEmailChangeAsync(1, EmailChange()));

        Assert.Equal("Mật khẩu hiện tại không chính xác.", error.Message);
        Assert.Equal(1, user.FailedLoginAttempts);
        Assert.Null(user.PendingEmail);
    }

    [Fact]
    public async Task Gap_RequestEmailChange_InvalidEmailFormat_ThrowsBadRequest()
    {
        GivenUserById(CreateUser());
        _passwordHasherMock.Setup(p => p.VerifyPassword(It.IsAny<string>(), It.IsAny<string>())).Returns(true);

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.RequestEmailChangeAsync(1, EmailChange("not-an-email")));

        Assert.Equal("Email không đúng định dạng.", error.Message);
    }

    [Fact]
    public async Task Gap_RequestEmailChange_SameAsCurrentEmail_ThrowsBadRequest()
    {
        GivenUserById(CreateUser());
        _passwordHasherMock.Setup(p => p.VerifyPassword(It.IsAny<string>(), It.IsAny<string>())).Returns(true);

        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.RequestEmailChangeAsync(1, EmailChange(" Parent1@Example.com ")));

        Assert.Equal("Email mới phải khác email hiện tại.", error.Message);
    }

    [Fact]
    public async Task Gap_RequestEmailChange_EmailUsedByAnotherAccount_ThrowsBadRequest()
    {
        GivenUserById(CreateUser());
        _passwordHasherMock.Setup(p => p.VerifyPassword(It.IsAny<string>(), It.IsAny<string>())).Returns(true);
        GivenEmailTaken(true);

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.RequestEmailChangeAsync(1, EmailChange()));

        Assert.Equal("Email này đã được sử dụng bởi tài khoản khác.", error.Message);
    }

    [Fact]
    public async Task Gap_RequestEmailChange_WithinResendCooldown_ThrowsBadRequest()
    {
        var user = GivenUserById(CreateUser());
        user.PendingEmailOtpExpiresAt = DateTime.UtcNow.Add(OtpHelper.Ttl);
        _passwordHasherMock.Setup(p => p.VerifyPassword(It.IsAny<string>(), It.IsAny<string>())).Returns(true);
        GivenEmailTaken(false);

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.RequestEmailChangeAsync(1, EmailChange()));

        Assert.Equal("Vui lòng đợi một chút trước khi yêu cầu gửi lại mã.", error.Message);
        _emailSenderMock.Verify(e => e.SendEmailChangeOtpEmailAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---- UpdateProfile ----

    [Fact]
    public async Task Gap_UpdateProfile_UnknownUser_ThrowsNotFound()
    {
        GivenUserById(null, 999);

        var error = await Assert.ThrowsAsync<NotFoundException>(() =>
            _sut.UpdateProfileAsync(999, new UpdateProfileRequestDto { FullName = "Nguyen Van A" }));

        Assert.Equal(MissingAccountMessage, error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Gap_UpdateProfile_BlankFullName_ThrowsBadRequest(string fullName)
    {
        var user = GivenUserById(CreateUser());

        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.UpdateProfileAsync(1, new UpdateProfileRequestDto { FullName = fullName }));

        Assert.Equal("Họ và tên không được để trống.", error.Message);
        Assert.Equal("Tran Thi Hoa", user.FullName);
    }

    // ---- VerifyEmail ----

    [Fact]
    public async Task Gap_VerifyEmail_UnknownEmail_ThrowsBadRequest()
    {
        _userRepoMock
            .Setup(r => r.FirstOrDefaultAsync(It.IsAny<Expression<Func<UserAccount, bool>>>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserAccount?)null);

        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.VerifyEmailAsync(new VerifyEmailRequestDto { Email = "unknown01@example.com", Otp = "123456" }));

        Assert.Equal("Mã xác thực email không hợp lệ.", error.Message);
    }
}
