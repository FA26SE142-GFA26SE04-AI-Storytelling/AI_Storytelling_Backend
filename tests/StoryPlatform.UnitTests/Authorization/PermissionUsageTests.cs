using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Api.Controllers;
using StoryPlatform.Application.Features.AccessControl;
using Xunit;

namespace StoryPlatform.UnitTests.Authorization;

public class PermissionUsageTests
{
    private static IEnumerable<AuthorizeAttribute> AllAuthorizeAttributes() =>
        typeof(BaseApiController).Assembly.GetTypes()
            .Where(type => typeof(ControllerBase).IsAssignableFrom(type) && !type.IsAbstract)
            .SelectMany(type => type.GetCustomAttributes<AuthorizeAttribute>(false)
                .Concat(type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
                    .SelectMany(method => method.GetCustomAttributes<AuthorizeAttribute>(false))));

    private static HashSet<string> UsedPermissions() =>
        AllAuthorizeAttributes().OfType<HasPermissionAttribute>().Select(a => a.Permission)
            .Concat(AllAuthorizeAttributes().OfType<HasAnyPermissionAttribute>().SelectMany(a => a.Permissions))
            .ToHashSet();

    /// <summary>API chỉ cần đăng nhập và lý do. API mới phải gắn permission, hoặc ghi lý do ở đây.</summary>
    private static readonly Dictionary<string, string> LoginOnly = new()
    {
        ["AuthController.ChangePassword"] = "Tài khoản của chính người gọi",
        ["AuthController.GetMyAccess"] = "Tài khoản của chính người gọi",
        ["AuthController.GetMyAuditLog"] = "Tài khoản của chính người gọi",
        ["AuthController.GetProfile"] = "Tài khoản của chính người gọi",
        ["AuthController.ListSessions"] = "Tài khoản của chính người gọi",
        ["AuthController.Logout"] = "Tài khoản của chính người gọi",
        ["AuthController.LogoutAllDevices"] = "Tài khoản của chính người gọi",
        ["AuthController.RemoveAvatar"] = "Tài khoản của chính người gọi",
        ["AuthController.RevokeSession"] = "Tài khoản của chính người gọi",
        ["AuthController.UpdateProfile"] = "Tài khoản của chính người gọi",
        ["AuthController.UploadAvatar"] = "Tài khoản của chính người gọi",
        ["BusinessReportController.GetLatestPublished"] = "Báo cáo đã công bố",
        ["ContentCategoryController.GetContentCategory"] = "Danh mục dùng chung",
        ["ContentCategoryController.ListContentCategories"] = "Danh mục dùng chung",
        ["EventsController.Detail"] = "Dữ liệu sự kiện dùng chung",
        ["EventsController.Leaderboard"] = "Dữ liệu sự kiện dùng chung",
        ["EventsController.List"] = "Dữ liệu sự kiện dùng chung",
        ["NotificationController.DeleteNotification"] = "Thông báo của chính người gọi",
        ["NotificationController.GetUnreadCount"] = "Thông báo của chính người gọi",
        ["NotificationController.ListNotifications"] = "Thông báo của chính người gọi",
        ["NotificationController.ListNotificationsPaged"] = "Thông báo của chính người gọi",
        ["NotificationController.MarkAllAsRead"] = "Thông báo của chính người gọi",
        ["NotificationController.MarkAsRead"] = "Thông báo của chính người gọi",
        ["PaymentController.CreateTransaction"] = "Service tự kiểm; chưa có quyền riêng",
        ["PaymentController.ListActivePlans"] = "Service tự kiểm; chưa có quyền riêng",
        ["PaymentController.ListMyTransactions"] = "Service tự kiểm; chưa có quyền riêng",
        ["TokenQuotaController.GetChildStatus"] = "Service kiểm chủ hồ sơ trẻ",
    };

    [Fact]
    public void Endpoints_without_a_permission_are_listed_with_a_reason() =>
        Assert.Equal(LoginOnly.Keys.Order(StringComparer.Ordinal), AuthorizationMatrix.ActionsWithoutPolicy());

    [Fact]
    public void No_controller_uses_role_lists()
    {
        Assert.DoesNotContain(AllAuthorizeAttributes(), attribute => attribute.Roles is not null);
    }

    [Fact]
    public void Every_used_permission_is_in_catalog()
    {
        Assert.All(UsedPermissions(), code => Assert.NotNull(PermissionCatalog.Find(code)));
    }

    [Fact]
    public void Every_catalog_permission_is_used()
    {
        var used = UsedPermissions();
        Assert.All(PermissionCatalog.All, p => Assert.Contains(p.Code, used));
    }
}
