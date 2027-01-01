using System;
using Microsoft.Extensions.Configuration;

namespace StoryPlatform.Infrastructure;

/// <summary>
/// Lớp hỗ trợ đọc và thiết lập chuỗi kết nối cơ sở dữ liệu linh hoạt (từ Configuration hoặc Environment Variables).
/// </summary>
public static class ConnectionStringHelper
{
    public const string DefaultConnectionName = "DefaultConnection";

    // Khi deploy, bản API cũ và mới cùng chạy một lúc. Mặc định của Npgsql (100 mỗi bản) làm db.t4g.micro hết chỗ kết nối.
    // Lệnh vượt mức chờ kết nối rảnh thay vì lỗi. Chuỗi kết nối tự ghi Maximum Pool Size thì giá trị đó được dùng.
    private const string DefaultPoolLimit = "Maximum Pool Size=30;";

    public static string GetConnectionString(IConfiguration? configuration, string connectionName = DefaultConnectionName)
    {
        // 1. Đọc từ IConfiguration (appsettings.json hoặc secrets)
        var connectionString = configuration?.GetConnectionString(connectionName);

        // 2. Nếu không có, tìm trong biến môi trường hệ thống
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = Environment.GetEnvironmentVariable("DEFAULT_CONNECTION")
                               ?? Environment.GetEnvironmentVariable("DATABASE_URL");
        }

        // 3. Fallback mặc định cho môi trường phát triển local PostgreSQL
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = "Host=localhost;Port=5432;Database=ai_storytelling_db;Username=postgres;Password=postgres";
        }

        // Đặt ở đầu vì khoá ghi sau sẽ thắng khoá ghi trước.
        return DefaultPoolLimit + connectionString;
    }
}
