using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StoryPlatform.Api.Extensions;
using StoryPlatform.Api.Hubs;
using StoryPlatform.Api.Middleware;
using StoryPlatform.Api.Realtime;
using StoryPlatform.Application;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Infrastructure;
using StoryPlatform.Infrastructure.AI;
using Microsoft.Extensions.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);

if (builder.Environment.IsDevelopment() && OperatingSystem.IsWindows())
{
    // Local development must not depend on permission to write Windows Event Log.
    builder.Logging.ClearProviders();
    builder.Logging.AddConsole();
    builder.Logging.AddDebug();
}

// Production đặt mức log mặc định là Warning; riêng log thời gian xử lý API vẫn phải hiện.
builder.Logging.AddFilter(RequestTimingMiddleware.Category, LogLevel.Information);

// 1. Cấu hình Controllers và JSON options
builder.Services.AddControllers();
builder.Services.AddHealthChecks();
builder.Services.Configure<Microsoft.AspNetCore.Mvc.ApiBehaviorOptions>(options =>
{
    options.InvalidModelStateResponseFactory = context =>
    {
        var errors = context.ModelState.Values
            .SelectMany(value => value.Errors)
            // Câu mặc định của ASP.NET (tiếng Anh, ví dụ "The X field is required.") đổi sang tiếng Việt dễ hiểu.
            .Select(error => string.IsNullOrWhiteSpace(error.ErrorMessage) ? "Dữ liệu đầu vào không hợp lệ."
                : StoryPlatform.Application.Common.Exceptions.UserFacingMessages.TranslateValidation(error.ErrorMessage))
            .Distinct()
            .ToList();
        return new Microsoft.AspNetCore.Mvc.BadRequestObjectResult(
            ApiResponse<object>.Fail("Dữ liệu đầu vào không hợp lệ.", errors));
    };
});

// 2. Cấu hình Swagger với JWT Bearer
builder.Services.AddSwaggerWithJwt();

// 3. Cấu hình CORS (origin đọc từ Cors:AllowedOrigins) và rate limiter (DF06)
builder.Services.AddCorsPolicy(builder.Configuration, builder.Environment.IsDevelopment());
builder.Services.AddApiRateLimiting(builder.Configuration);

// 4. Cấu hình Authentication & JWT Token
builder.Services.AddJwtAuthentication(builder.Configuration);
builder.Services.AddLoadBalancerForwardedHeaders(builder.Configuration);
builder.Services.AddAppAuthorization();

// 5. Đăng ký Application use cases và Infrastructure adapters
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
// Cache kết quả trong RAM cho endpoint công khai không phụ thuộc người gọi (giảm CPU khi tải cao).
builder.Services.AddOutputCache(options =>
{
    options.SizeLimit = 8 * 1024 * 1024; // pageSize và Origin do người gọi tự đặt: chặn trên dung lượng cache
    options.AddPolicy(OutputCachePolicies.CommunityShowcase, policy => policy
        .Expire(TimeSpan.FromSeconds(60))
        .SetVaryByQuery("pageSize")
        .SetVaryByHeader("Origin")
        .Tag(OutputCachePolicies.CommunityShowcase));
});
builder.Services.AddHealthChecks()
    .AddCheck<MediaServicesHealthCheck>("media_services", failureStatus: HealthStatus.Degraded, tags: ["ready"]);

// 6. SignalR cho thông báo real-time
builder.Services.AddSignalR();
builder.Services.AddScoped<INotificationRealtimePublisher, SignalRNotificationPublisher>();
builder.Services.AddScoped<IRealtimeActivityPublisher, SignalRActivityPublisher>();

var app = builder.Build();

if (builder.Configuration.GetValue("Database:RunMigrationsOnStartup", true))
{
    app.RunMigrationsUnderLock(builder.Configuration, () =>
    {
        app.FixMigrationHistoryIfRequested<StoryPlatform.Infrastructure.Persistence.ApplicationDbContext>(builder.Configuration);
        app.ApplyPendingMigrations<StoryPlatform.Infrastructure.Persistence.ApplicationDbContext>();
    });
}
else
{
    app.Logger.LogInformation("Automatic database migrations are disabled for this startup.");
}
app.SeedDataIfRequested<StoryPlatform.Infrastructure.Persistence.ApplicationDbContext>(builder.Configuration);
if (builder.Configuration.GetValue("AuthoringGuides:SeedOnStartup", true))
    await app.SeedAuthoringGuidesAsync();
if (builder.Configuration.GetValue("Permissions:SeedOnStartup", true))
    await app.SeedPermissionsAsync();
if (builder.Configuration.GetValue("SystemSettings:SeedOnStartup", true))
    await app.SeedSystemSettingsAsync();

// Pipeline xử lý HTTP Request
// Phải chạy sớm để mọi middleware phía sau thấy IP client thật (không phải IP của ALB).
app.UseForwardedHeaders();

// Đặt ngoài cùng để tính cả xác thực, cache, xử lý lỗi và ghi đúng mã trạng thái cuối cùng.
if (builder.Configuration.GetValue("RequestTiming:Enabled", true))
    app.UseMiddleware<RequestTimingMiddleware>();

// Security headers cho mọi response, kể cả response lỗi (DF06).
app.UseMiddleware<SecurityHeadersMiddleware>();

// Bắt ngoại lệ tập trung toàn ứng dụng
app.UseMiddleware<ExceptionHandlingMiddleware>();

// Swagger UI
if (app.Environment.IsDevelopment() || builder.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "StoryPlatform API v1");
        c.RoutePrefix = string.Empty; // Hiển thị Swagger ngay tại trang gốc "/"
    });
}

app.UseCors(ServiceExtensions.CorsPolicyName);

app.UseAuthentication();
app.UseAuthorization();
// Sau authentication để giới hạn endpoint AI theo tài khoản.
app.UseRateLimiter();
// Sau CORS (header CORS nằm trong bản cache, nên policy vary theo Origin) và sau rate limiter.
app.UseOutputCache();

app.MapControllers();
// Liveness: không chạy check nào (không gọi ra mạng). Kiểm kết nối Google/Vertex ở /healthz.
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/healthz", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("ready"),
    ResultStatusCodes =
    {
        [HealthStatus.Healthy] = StatusCodes.Status200OK,
        [HealthStatus.Degraded] = StatusCodes.Status503ServiceUnavailable,
        [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable
    }
});
app.MapHub<NotificationHub>("/hubs/notifications");

app.Run();
