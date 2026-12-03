using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using StoryPlatform.Api.Extensions;

namespace StoryPlatform.Api.Hubs;

/// <summary>
/// Hub đẩy thông báo và tín hiệu cập nhật hoạt động theo thời gian thực tới người dùng đã xác thực.
/// </summary>
[Authorize]
public class NotificationHub : Hub
{
    public const string AdultsGroup = "adults";

    public static string RoleGroup(string role) => $"role:{role}";

    /// <summary>Nhóm riêng của một bé; tách khỏi nhóm người lớn để mã hồ sơ bé không lẫn với mã tài khoản.</summary>
    public static string ChildGroup(int childProfileId) => $"child:{childProfileId}";

    public override async Task OnConnectedAsync()
    {
        var tokenType = Context.User?.FindFirst("token_type")?.Value;
        if (string.Equals(tokenType, ServiceExtensions.ChildTokenType, StringComparison.OrdinalIgnoreCase))
        {
            // Với token của bé, NameIdentifier chính là mã hồ sơ bé (xem JwtBearer trong ServiceExtensions).
            if (int.TryParse(Context.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var childProfileId) && childProfileId > 0)
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, ChildGroup(childProfileId));
            }
        }
        else
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, AdultsGroup);

            var roles = (Context.User?.Claims ?? [])
                .Where(c => c.Type == ClaimTypes.Role || string.Equals(c.Type, "role", StringComparison.OrdinalIgnoreCase))
                .Select(c => c.Value?.Trim())
                .Where(v => !string.IsNullOrEmpty(v))
                .Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var role in roles)
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, RoleGroup(role!));
            }
        }

        await base.OnConnectedAsync();
    }
}
