using System.Data;
using System.Data.Common;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Features.AccessControl.Services;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Application.Features.SystemSettings.Services;

namespace StoryPlatform.Api.Extensions;

public static partial class DatabaseSeedExtensions
{
    /// <summary>
    /// Runs the SQL files under the "Seed" directory (next to the app binaries) once,
    /// mirroring Database/Seed-Database.ps1, when SeedData:RunOnStartup is true. No-op
    /// otherwise, and skipped once the database has any user, so this is safe to leave wired in permanently.
    /// </summary>
    public static void SeedDataIfRequested<TContext>(this IHost host, IConfiguration configuration)
        where TContext : DbContext
    {
        if (!configuration.GetValue<bool>("SeedData:RunOnStartup"))
        {
            return;
        }

        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<TContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DatabaseSeed");

        var seedDirectory = Path.Combine(AppContext.BaseDirectory, "Seed");
        try
        {
            ApplySeed(context.Database.GetDbConnection(), seedDirectory, logger);
        }
        catch (Exception ex)
        {
            // A seed failure must not take down the whole app (unlike a failed migration) -
            // seeding is a one-time bootstrap step, not something the running app depends on.
            logger.LogError(ex, "Failed to apply seed data from '{SeedDirectory}'.", seedDirectory);
        }
    }

    /// <summary>
    /// Nạp mọi file seed trong một transaction, chỉ khi database chưa có người dùng nào. Trả về false khi bỏ qua; lỗi thì
    /// rollback toàn bộ và ném ra ngoài.
    /// </summary>
    public static bool ApplySeed(DbConnection connection, string seedDirectory, ILogger logger)
    {
        if (!Directory.Exists(seedDirectory))
        {
            logger.LogWarning("SeedData:RunOnStartup is true but seed directory '{SeedDirectory}' was not found.", seedDirectory);
            return false;
        }

        var seedFiles = OrderSeedFiles(Directory.GetFiles(seedDirectory, "*.sql"));
        if (seedFiles.Count == 0)
        {
            logger.LogWarning("SeedData:RunOnStartup is true but no .sql files were found in '{SeedDirectory}'.", seedDirectory);
            return false;
        }

        if (connection.State != ConnectionState.Open)
        {
            connection.Open();
        }

        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 300;

        // Khoá trước khi kiểm: hai instance khởi động cùng lúc không cùng nạp seed.
        command.CommandText = "LOCK TABLE user_accounts IN SHARE ROW EXCLUSIVE MODE";
        command.ExecuteNonQuery();
        // SQL thuần nên đếm cả tài khoản đã xoá mềm: có dữ liệu thật thì không được đụng tới.
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM user_accounts)";
        if (command.ExecuteScalar() is true)
        {
            transaction.Rollback();
            logger.LogWarning("SeedData:RunOnStartup is true but the database already has users; seed skipped.");
            return false;
        }

        // Migration tạo sẵn dữ liệu mặc định ở vài bảng, làm ON CONFLICT DO NOTHING bỏ qua dòng seed. Xoá bảng con trước bảng cha.
        var script = new StringBuilder();
        foreach (var file in seedFiles.Reverse())
        {
            script.AppendLine($"DELETE FROM \"{SeedFileName().Match(Path.GetFileName(file)).Groups["table"].Value}\";");
        }
        foreach (var file in seedFiles)
        {
            script.AppendLine(File.ReadAllText(file));
            script.AppendLine();
        }
        script.Append(ResetSequencesSql);

        command.CommandText = script.ToString();
        command.ExecuteNonQuery();
        transaction.Commit();

        logger.LogInformation(
            "Seed data applied successfully from {FileCount} file(s) in '{SeedDirectory}'.",
            seedFiles.Count,
            seedDirectory);
        return true;
    }

    /// <summary>
    /// Xếp file seed theo số ở đầu tên (100 đứng sau 99, không phải trước 10); tên sai mẫu của Seed-Database.ps1 thì ném lỗi.
    /// </summary>
    public static IReadOnlyList<string> OrderSeedFiles(IEnumerable<string> paths) =>
        paths
            .Select(path =>
            {
                var match = SeedFileName().Match(Path.GetFileName(path));
                return match.Success
                    ? (Path: path, Order: int.Parse(match.Groups["order"].ValueSpan))
                    : throw new InvalidOperationException(
                        $"Seed file '{Path.GetFileName(path)}' does not match '<2-3 digits>_<table_name>.sql'.");
            })
            .OrderBy(file => file.Order)
            .ThenBy(file => file.Path, StringComparer.Ordinal)
            .Select(file => file.Path)
            .ToArray();

    [GeneratedRegex(@"\A(?<order>[0-9]{2,3})_(?<table>[a-z][a-z0-9_]*)\.sql\z")]
    private static partial Regex SeedFileName();

    /// <summary>
    /// Nạp bộ hướng dẫn sáng tác mặc định vào database nếu chưa có. Idempotent; lỗi chỉ ghi log để không làm sập ứng dụng.
    /// </summary>
    public static async Task SeedAuthoringGuidesAsync(this IHost host)
    {
        using var scope = host.Services.CreateScope();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("AuthoringGuideSeed");
        try
        {
            var seeded = await scope.ServiceProvider.GetRequiredService<AuthoringGuideCatalogSeeder>().SeedAsync(CancellationToken.None);
            logger.LogInformation(seeded
                ? "Authoring guide catalog seeded (parent-vi-1)."
                : "Authoring guide catalog already present; seed skipped.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to seed authoring guide catalog.");
        }
    }

    /// <summary>
    /// Đồng bộ danh mục role/permission vào DB (bảng roles, permissions, role_permissions). Idempotent, không ghi đè
    /// quyền đã chỉnh; lỗi chỉ ghi log vì PermissionService tự dùng bản gán mặc định khi bảng còn trống.
    /// </summary>
    public static async Task SeedPermissionsAsync(this IHost host)
    {
        using var scope = host.Services.CreateScope();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("PermissionSeed");
        try
        {
            var changes = await scope.ServiceProvider.GetRequiredService<PermissionCatalogSeeder>().SeedAsync(CancellationToken.None);
            logger.LogInformation("Permission catalog synchronized ({Changes} change(s)).", changes);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to synchronize permission catalog.");
        }
    }

    /// <summary>
    /// Thêm các cấu hình hệ thống chưa có trong DB. Idempotent, không ghi đè giá trị Admin đã sửa; lỗi chỉ ghi log vì
    /// SystemSettingsProvider tự dùng giá trị mặc định khi thiếu dòng.
    /// </summary>
    public static async Task SeedSystemSettingsAsync(this IHost host)
    {
        using var scope = host.Services.CreateScope();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("SystemSettingSeed");
        try
        {
            var added = await scope.ServiceProvider.GetRequiredService<SystemSettingSeeder>().SeedAsync(CancellationToken.None);
            logger.LogInformation("System settings synchronized ({Added} added).", added);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to synchronize system settings.");
        }
    }

    // Resets every "Id" sequence to the current max value so app-generated inserts made
    // after seeding never collide with the fixed Ids baked into the seed .sql files.
    // Walks pg_class instead of a hardcoded table list so it can't drift from Database/Seed/.
    private const string ResetSequencesSql = """

        DO $$
        DECLARE
            rec record;
            seq text;
        BEGIN
            FOR rec IN
                -- Restrict to tables that actually have an "Id" column: pg_get_serial_sequence
                -- raises a hard error (not NULL) for a nonexistent column, which every table
                -- lacking one would hit - e.g. EF's own "__EFMigrationsHistory".
                SELECT c.relname AS table_name
                FROM pg_class c
                JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE c.relkind = 'r' AND n.nspname = 'public'
                  AND EXISTS (
                      SELECT 1 FROM pg_attribute a
                      WHERE a.attrelid = c.oid AND a.attname = 'Id' AND NOT a.attisdropped
                  )
            LOOP
                -- quote_ident: pg_get_serial_sequence lowercase-folds an unquoted table name,
                -- which fails for mixed-case tables like EF's own "__EFMigrationsHistory".
                seq := pg_get_serial_sequence(quote_ident(rec.table_name), 'Id');
                IF seq IS NOT NULL THEN
                    EXECUTE format('SELECT setval(%L, COALESCE((SELECT MAX("Id") FROM %I), 1))', seq, rec.table_name);
                END IF;
            END LOOP;
        END $$;

        """;
}
