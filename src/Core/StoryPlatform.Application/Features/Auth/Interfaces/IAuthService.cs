using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StoryPlatform.Application.Features.Auth.DTOs;

namespace StoryPlatform.Application.Features.Auth.Interfaces;

public interface IAuthService
{
    Task<AuthResponseDto> LoginAsync(LoginRequestDto request, CancellationToken cancellationToken = default);
    Task RegisterAsync(RegisterRequestDto request, CancellationToken cancellationToken = default);

    /// <summary>Content Creator tự đăng ký: tạo tài khoản và đơn Pending, gửi mã xác thực email (Luồng 5, M5).</summary>
    Task RegisterCreatorAsync(RegisterCreatorRequestDto request, CancellationToken cancellationToken = default);
    Task VerifyEmailAsync(VerifyEmailRequestDto request, CancellationToken cancellationToken = default);
    Task ResendVerificationEmailAsync(ResendVerificationEmailRequestDto request, CancellationToken cancellationToken = default);
    Task<AuthResponseDto> RefreshTokenAsync(RefreshTokenRequestDto request, CancellationToken cancellationToken = default);
    Task<UserProfileDto> GetCurrentUserProfileAsync(int userId, CancellationToken cancellationToken = default);
    Task<UserProfileDto> UpdateProfileAsync(int userId, UpdateProfileRequestDto request, CancellationToken cancellationToken = default);
    /// <summary>Đổi ảnh đại diện bằng ảnh tải lên (JPG, PNG, WebP, tối đa 2 MB).</summary>
    Task<UserProfileDto> UploadAvatarAsync(int userId, byte[] content, string? contentType, CancellationToken cancellationToken = default);
    Task<UserProfileDto> RemoveAvatarAsync(int userId, CancellationToken cancellationToken = default);
    Task LogoutAsync(int userId, LogoutRequestDto request, CancellationToken cancellationToken = default);
    Task LogoutAllDevicesAsync(int userId, CancellationToken cancellationToken = default);
    Task ForgotPasswordAsync(ForgotPasswordRequestDto request, CancellationToken cancellationToken = default);
    Task ResetPasswordAsync(ResetPasswordRequestDto request, CancellationToken cancellationToken = default);
    Task ChangePasswordAsync(int userId, ChangePasswordRequestDto request, CancellationToken cancellationToken = default);
    Task RequestEmailChangeAsync(int userId, RequestEmailChangeRequestDto request, CancellationToken cancellationToken = default);
    Task ConfirmEmailChangeAsync(int userId, ConfirmEmailChangeRequestDto request, CancellationToken cancellationToken = default);
    Task<List<SessionDto>> ListSessionsAsync(int userId, CancellationToken cancellationToken = default);
    Task RevokeSessionAsync(int userId, int sessionId, CancellationToken cancellationToken = default);
}
