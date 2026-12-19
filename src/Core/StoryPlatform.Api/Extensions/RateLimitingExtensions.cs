using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using StoryPlatform.Application.Common.Models;

namespace StoryPlatform.Api.Extensions;

public static class RateLimitPolicies
{
    /// <summary>Đăng nhập, quên/đặt lại mật khẩu, xác thực và gửi lại OTP/lời mời: giới hạn theo IP và theo endpoint.</summary>
    public const string Auth = "auth";

    /// <summary>Endpoint kích hoạt gọi AI: giới hạn theo tài khoản (chưa xác thực thì theo IP).</summary>
    public const string Ai = "ai";

    /// <summary>Nghe tên gọi khi rảnh tay: màn đọc hỏi từng đoạn một nên bình thường không chạm; chặn gọi dồn vì mỗi lần đều tốn phí nhận giọng.</summary>
    public const string WakeCheck = "wake-check";
}

public static class RateLimitingExtensions
{
    public const string RejectedMessage = "Bạn thao tác quá nhanh. Vui lòng thử lại sau ít phút.";

    /// <summary>Rate limiter của ASP.NET Core cho DF06; hạn mức đọc từ "RateLimiting:Auth|Ai|WakeCheck:PermitLimit|WindowSeconds".</summary>
    public static IServiceCollection AddApiRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var auth = ReadWindow(configuration, "RateLimiting:Auth", defaultPermitLimit: 10, defaultWindowSeconds: 60);
        var ai = ReadWindow(configuration, "RateLimiting:Ai", defaultPermitLimit: 20, defaultWindowSeconds: 60);

        var wakeCheck = ReadWindow(configuration, "RateLimiting:WakeCheck", defaultPermitLimit: 30, defaultWindowSeconds: 60);

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                await context.HttpContext.Response.WriteAsJsonAsync(
                    ApiResponse<object>.Fail(RejectedMessage), cancellationToken);
            };
            options.AddPolicy(RateLimitPolicies.Auth, http => RateLimitPartition.GetFixedWindowLimiter(
                $"{ClientIp(http)}|{http.Request.Path.Value?.ToLowerInvariant()}", _ => auth));
            options.AddPolicy(RateLimitPolicies.Ai, http => RateLimitPartition.GetFixedWindowLimiter(AccountOrIp(http), _ => ai));
            options.AddPolicy(RateLimitPolicies.WakeCheck, http =>
                RateLimitPartition.GetFixedWindowLimiter(AccountOrIp(http), _ => wakeCheck));
        });

        return services;
    }

    private static string AccountOrIp(HttpContext http) =>
        http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value is { } userId ? $"user:{userId}" : $"ip:{ClientIp(http)}";

    private static string ClientIp(HttpContext http) => http.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static FixedWindowRateLimiterOptions ReadWindow(
        IConfiguration configuration, string section, int defaultPermitLimit, int defaultWindowSeconds)
    {
        var permitLimit = configuration.GetValue($"{section}:PermitLimit", defaultPermitLimit);
        var windowSeconds = configuration.GetValue($"{section}:WindowSeconds", defaultWindowSeconds);
        if (permitLimit <= 0 || windowSeconds <= 0)
        {
            throw new InvalidOperationException($"'{section}:PermitLimit' và '{section}:WindowSeconds' phải là số nguyên dương.");
        }

        return new FixedWindowRateLimiterOptions
        {
            PermitLimit = permitLimit,
            Window = TimeSpan.FromSeconds(windowSeconds),
            QueueLimit = 0,
            AutoReplenishment = true
        };
    }
}

/// <summary>Tên chính sách output cache (ASP.NET Core Output Caching, cache trong RAM của process).</summary>
public static class OutputCachePolicies
{
    /// <summary>
    /// Showcase truyện cộng đồng cho khách chưa đăng nhập: 60 giây, phân biệt theo pageSize và Origin (header CORS
    /// nằm trong bản cache). Request có Authorization không được cache (chính sách mặc định).
    /// </summary>
    public const string CommunityShowcase = "community-showcase";
}
