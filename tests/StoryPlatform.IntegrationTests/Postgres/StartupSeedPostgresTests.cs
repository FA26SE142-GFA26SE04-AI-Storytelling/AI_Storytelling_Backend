using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using StoryPlatform.Api.Extensions;
using StoryPlatform.Infrastructure.Persistence;
using Xunit;

namespace StoryPlatform.IntegrationTests.Postgres;

// Opt-in only (STORYPLATFORM_TEST_PG). Chạy đúng code nạp seed lúc khởi động trên database tạm chỉ mới áp migration
// (không dùng AuthoringGuidePostgresFixture vì database của nó đã có người dùng).
public sealed class StartupSeedPostgresTests : IAsyncLifetime
{
    private const string InsertUserSql = """
        INSERT INTO user_accounts ("Username", "Email", "PasswordHash", "FullName", "Role", "Status", "FailedLoginAttempts", "TokenVersion", "CreatedAt", "IsDeleted")
        VALUES ('real_user', 'real_user@example.test', 'not-a-real-hash', 'Real', 'User', 'Active', 0, 0, NOW(), TRUE)
        """;

    private readonly string _name = "storyplatform_it_seed_" + Guid.NewGuid().ToString("N")[..12];
    private string? _adminConnection;
    private NpgsqlConnection _connection = null!;

    public async Task InitializeAsync()
    {
        var configured = Environment.GetEnvironmentVariable(PostgresFactAttribute.EnvironmentVariable);
        if (string.IsNullOrWhiteSpace(configured)) return; // mọi test sẽ bị bỏ qua
        _adminConnection = new NpgsqlConnectionStringBuilder(configured) { Pooling = false }.ConnectionString;
        await ExecuteAdminAsync($"CREATE DATABASE \"{_name}\"");
        try
        {
            var connectionString = new NpgsqlConnectionStringBuilder(_adminConnection) { Database = _name }.ConnectionString;
            await using (var context = new ApplicationDbContext(
                new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connectionString).Options))
                await context.Database.MigrateAsync();
            _connection = new NpgsqlConnection(connectionString);
            await _connection.OpenAsync();
        }
        catch
        {
            await DisposeAsync(); // dọn database ngay cả khi migrate thất bại
            throw;
        }
    }

    public async Task DisposeAsync()
    {
        if (_adminConnection is null) return;
        if (_connection is not null) await _connection.DisposeAsync();
        await ExecuteAdminAsync($"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)");
    }

    [PostgresFact]
    public async Task FreshDatabase_LoadsEverySeedFile_AndReplacesMigrationDefaults()
    {
        Assert.True(Apply(SeedDirectory));

        Assert.Equal(1L, await ScalarAsync("""SELECT COUNT(*) FROM user_accounts WHERE "Username" = 'admin_demo'"""));
        Assert.Equal("7500|62500|1500000|225000|400", await ScalarAsync("""
            SELECT CONCAT_WS('|', "AiInputPricePerMillionTokensVnd"::int, "AiOutputPricePerMillionTokensVnd"::int,
                "AiImageOutputPricePerMillionTokensVnd"::int, "AiSpeechOutputPricePerMillionTokensVnd"::int,
                "AiSpeechToTextPricePerMinuteVnd"::int) FROM plan_settings
            """));
        Assert.Equal(60, await ScalarAsync("""SELECT "WeeklyNewLibraryStories" FROM subscription_plans WHERE "Id" = 2"""));
        Assert.Equal(0L, await ScalarAsync("""SELECT COUNT(*) FROM subscription_plans WHERE "Id" = 1"""));
        // Giá 2027: 2026-12-27-ai-plan-pricing-2027-design.md.
        Assert.Equal("3:149000:2 4:69000:1 7:129000:2 10:69000:1 13:19000:0", await ScalarAsync("""
            SELECT STRING_AGG(CONCAT_WS(':', "Id", "PriceVnd", "AiCredits"), ' ' ORDER BY "Id")
            FROM subscription_plans WHERE "Id" IN (3, 4, 7, 10, 13)
            """));
        Assert.Equal("3:3 5:5 10:8", await ScalarAsync("""
            SELECT STRING_AGG(CONCAT_WS(':', tier ->> 'minQuantity', tier ->> 'discountPercent'), ' ' ORDER BY (tier ->> 'minQuantity')::int)
            FROM subscription_plans, jsonb_array_elements("QuantityDiscounts"::jsonb) tier WHERE "Id" = 4
            """));
        Assert.Equal("Thêm hồ sơ bé|AddOn|User|1|1|t", await ScalarAsync("""
            SELECT CONCAT_WS('|', "Name", "PlanType", "Audience", "AddOnChildProfiles", "MaxQuantity", "IsActive")
            FROM subscription_plans WHERE "Id" = 13
            """));
        Assert.Equal("30|15|30", await ScalarAsync("""SELECT CONCAT_WS('|', "ReadingFundPercent", "CreativeFundPercent", "AddOnFundPercent") FROM plan_settings"""));
        Assert.Equal("FIRST_STORY_COMPLETED", await ScalarAsync("""SELECT "Code" FROM badge_definitions WHERE "Id" = 1"""));

        // Sequence đã được đặt lại: dòng ứng dụng thêm sau seed không trùng khoá.
        var maxId = (int)(await ScalarAsync("""SELECT MAX("Id") FROM notifications"""))!;
        Assert.Equal(maxId + 1, await ScalarAsync("""
            INSERT INTO notifications ("RecipientUserId", "Type", "Status", "CreatedAt", "IsDeleted")
            SELECT "RecipientUserId", "Type", "Status", NOW(), FALSE FROM notifications ORDER BY "Id" LIMIT 1
            RETURNING "Id"
            """));
    }

    [PostgresFact]
    public async Task SecondRun_IsSkipped_AndKeepsAdminChanges()
    {
        const string counts = "SELECT (SELECT COUNT(*) FROM user_accounts) || '|' || (SELECT COUNT(*) FROM stories)";
        Assert.True(Apply(SeedDirectory));
        await ScalarAsync("""UPDATE plan_settings SET "AiInputPricePerMillionTokensVnd" = 1234""");
        var before = await ScalarAsync(counts);

        Assert.False(Apply(SeedDirectory));

        Assert.Equal(1234m, await ScalarAsync("""SELECT "AiInputPricePerMillionTokensVnd" FROM plan_settings"""));
        Assert.Equal(before, await ScalarAsync(counts));
    }

    [PostgresFact]
    public async Task DatabaseWithAnyUser_EvenSoftDeleted_IsLeftUntouched()
    {
        await ScalarAsync(InsertUserSql);

        Assert.False(Apply(SeedDirectory));

        Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM user_accounts"));
        Assert.Equal(0L, await ScalarAsync("SELECT COUNT(*) FROM stories"));
        await AssertMigrationDefaultsAsync();
    }

    [PostgresFact]
    public async Task FailingSeedFile_RollsBack_AndKeepsMigrationDefaults()
    {
        var directory = Directory.CreateTempSubdirectory("startup-seed-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "01_user_accounts.sql"), InsertUserSql + ";");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "02_subscription_plans.sql"), "SELECT 1;");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "03_badge_definitions.sql"), "INSERT INTO no_such_table VALUES (1);");

            Assert.Throws<PostgresException>(() => { Apply(directory.FullName); });
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        Assert.Equal(0L, await ScalarAsync("SELECT COUNT(*) FROM user_accounts"));
        await AssertMigrationDefaultsAsync();
    }

    private static string SeedDirectory
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "StoryPlatform.slnx"))) root = root.Parent;
            return Path.Combine(root!.FullName, "Database", "Seed");
        }
    }

    private bool Apply(string directory) => DatabaseSeedExtensions.ApplySeed(_connection, directory, NullLogger.Instance);

    private async Task AssertMigrationDefaultsAsync() =>
        Assert.Equal("12|7|1", await ScalarAsync("""
            SELECT (SELECT COUNT(*) FROM subscription_plans) || '|' || (SELECT COUNT(*) FROM badge_definitions)
                || '|' || (SELECT COUNT(*) FROM plan_settings)
            """));

    private async Task<object?> ScalarAsync(string sql)
    {
        await using var command = new NpgsqlCommand(sql, _connection);
        return await command.ExecuteScalarAsync();
    }

    private async Task ExecuteAdminAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_adminConnection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
