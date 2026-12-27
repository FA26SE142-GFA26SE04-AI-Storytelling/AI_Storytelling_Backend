using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Time;
using StoryPlatform.Application.Features.AuditLogs.Services;
using StoryPlatform.Application.Features.BusinessReports.DTOs;
using StoryPlatform.Application.Features.BusinessReports.Services;
using StoryPlatform.Application.Features.CreatorPayouts.Services;
using StoryPlatform.Application.Features.CreatorStatistics.Services;
using StoryPlatform.Application.Features.Notifications.DTOs;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.Payments.Services;
using StoryPlatform.Application.Features.TokenQuota.DTOs;
using StoryPlatform.Application.Features.TokenQuota.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.Persistence;
using StoryPlatform.Infrastructure.Persistence.Repositories;
using Xunit;

namespace StoryPlatform.IntegrationTests.Postgres;

// Opt-in only (STORYPLATFORM_TEST_PG). Chạy trên database tạm: migration AddSubscriptionCyclesAndCreditLots và
// khoá advisory theo tài khoản là hai thứ SQLite không kiểm được.
public sealed class SubscriptionPostgresTests(AuthoringGuidePostgresFixture fixture) : IClassFixture<AuthoringGuidePostgresFixture>
{
    private const string Migration = "AddSubscriptionCyclesAndCreditLots";
    private const int CreativePlanId = 3;

    [PostgresFact]
    public async Task Migration_ConvertsLeftoverPersonalQuotaToLegacyLots_AndSeedsNewPlans()
    {
        var admin = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(PostgresFactAttribute.EnvironmentVariable))
        {
            Pooling = false
        };
        var name = "storyplatform_it_sub_" + Guid.NewGuid().ToString("N")[..12];
        await ExecuteAsync(admin.ConnectionString, $"CREATE DATABASE \"{name}\"");
        try
        {
            var options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(new NpgsqlConnectionStringBuilder(admin.ConnectionString) { Database = name }.ConnectionString)
                .Options;
            int withLeftover, usedUp;
            await using (var before = new ApplicationDbContext(options))
            {
                var migrations = before.Database.GetMigrations().ToList();
                var previous = migrations[migrations.FindIndex(id => id.EndsWith("_" + Migration)) - 1];
                await before.GetService<IMigrator>().MigrateAsync(previous);

                // SQL thuần: model hiện tại có cột mới hơn schema của migration cũ này.
                async Task<int> InsertParentAsync(string username) => (await before.Database.SqlQuery<int>($"""
                    INSERT INTO user_accounts ("Username", "Email", "PasswordHash", "FullName", "Role", "Status", "FailedLoginAttempts", "TokenVersion", "CreatedAt", "IsDeleted")
                    VALUES ({username}, {username + "@example.test"}, 'not-a-real-hash', {username}, 'User', 'Active', 0, 0, NOW(), FALSE)
                    RETURNING "Id" AS "Value"
                    """).ToListAsync()).Single();
                (withLeftover, usedUp) = (await InsertParentAsync("legacy_a"), await InsertParentAsync("legacy_b"));
                await before.Database.ExecuteSqlAsync($"""
                    INSERT INTO token_quota_configs ("Scope", "UserId", "QuotaLimit", "QuotaUsed", "PeriodStart", "PeriodEnd", "CreatedAt", "IsDeleted")
                    VALUES ('System', NULL, 1000, 10, CURRENT_DATE, CURRENT_DATE + 30, NOW(), FALSE),
                           ('Personal', {withLeftover}, 50, 18, CURRENT_DATE, CURRENT_DATE + 30, NOW(), FALSE),
                           ('Personal', {usedUp}, 50, 50, CURRENT_DATE, CURRENT_DATE + 30, NOW(), FALSE)
                    """);
            }

            await using var db = new ApplicationDbContext(options);
            await db.Database.MigrateAsync();

            var lot = await db.CreditLots.SingleAsync();
            Assert.Equal(
                (withLeftover, CreditType.AI, CreditSource.Legacy, 32, 32, (DateTime?)null, (int?)null),
                (lot.UserId, lot.CreditType, lot.Source, lot.Total, lot.Remaining, lot.ExpiresAt, lot.PaymentId));
            Assert.Equal(3, await db.TokenQuotaConfigs.CountAsync()); // bảng cũ giữ nguyên dữ liệu
            Assert.Equal(
                ["2:Reading:User:49000:0:0:True", "3:Creative:User:129000:3:0:True",
                    "4:AddOn:User:45000:1:0:True", "5:CreatorPack:Creator:99000:6:20:False",
                    "6:Reading:User:89000:0:0:True", "7:CreatorMonthly:Creator:129000:3:10:True",
                    "8:CreatorMonthly:Creator:49000:0:20:True", "9:AddOn:User:19000:0:0:True",
                    "10:AddOn:Creator:39000:1:0:True", "11:AddOn:Creator:19000:0:5:True",
                    "12:AddOn:User:4000:0:1:False"],
                (await db.SubscriptionPlans.OrderBy(plan => plan.Id).ToListAsync())
                    .Select(plan => $"{plan.Id}:{plan.PlanType}:{plan.Audience}:{plan.PriceVnd}:{plan.AiCredits}:{plan.SubmitCredits}:{plan.IsActive}"));

            // Sequence đã được đẩy qua các Id chèn cố định: gói tạo sau này không trùng khoá.
            var added = new SubscriptionPlan { Name = "Gói thử", PlanType = PlanType.Reading, PriceVnd = 1000 };
            db.SubscriptionPlans.Add(added);
            await db.SaveChangesAsync();
            Assert.Equal(13, added.Id);
        }
        finally
        {
            await ExecuteAsync(admin.ConnectionString, $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
        }
    }

    [PostgresFact]
    public async Task Migration_SoftDeletesThePersonalPlanAndItsTransactions_KeepsCredits_AndDownRestores()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        var migrator = db.GetService<IMigrator>();
        var migrations = db.Database.GetMigrations().ToList();
        var previous = migrations[migrations.FindIndex(id => id.EndsWith("_SoftDeleteLegacyPlan")) - 1];
        await migrator.MigrateAsync(previous);

        // Chèn theo schema AddChildProfileAge trong lúc DB đang ở migration trước SoftDeleteLegacyPlan.
        async Task<int> InsertPaidTransactionAsync(int planId, string transactionCode, int amount) =>
            (await db.Database.SqlQuery<int>($"""
                INSERT INTO payment_transactions
                    ("PlanId", "PayerUserId", "TransactionCode", "Amount", "Status", "PaidAt", "ExpiresAt", "CreatedAt", "IsDeleted")
                VALUES ({planId}, {database.ParentUserId}, {transactionCode}, {amount}, 'Paid', NOW(), NOW(), NOW(), FALSE)
                RETURNING "Id" AS "Value"
                """).ToListAsync()).Single();

        var legacyId = await InsertPaidTransactionAsync(1, "TOPUP-LEGACY-1", 49000);
        await InsertPaidTransactionAsync(CreativePlanId, "SEPAYKEEP1", 99000);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO credit_lots ("UserId", "CreditType", "Source", "Total", "Remaining", "PaymentId", "CreatedAt", "IsDeleted")
            VALUES ({database.ParentUserId}, 'AI', 'Legacy', 50, 50, {legacyId}, NOW(), FALSE)
            """);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO payment_reconciliation_exceptions ("PaymentId", "Status", "Reason", "CreatedAt", "IsDeleted")
            VALUES ({legacyId}, 'Open', 'NotApplied', NOW(), FALSE)
            """);

        await migrator.MigrateAsync();
        Assert.Equal("SEPAYKEEP1", (await db.PaymentTransactions.AsNoTracking().SingleAsync()).TransactionCode);
        Assert.False(await db.SubscriptionPlans.AnyAsync(plan => plan.Id == 1));
        Assert.False(await db.Set<PaymentReconciliationException>().AnyAsync());
        Assert.Equal(50, await db.CreditLots.SumAsync(lot => lot.Remaining));

        await migrator.MigrateAsync(previous);
        Assert.Equal(2, await db.PaymentTransactions.CountAsync());
        Assert.True(await db.SubscriptionPlans.AnyAsync(plan => plan.Id == 1));
        Assert.True(await db.Set<PaymentReconciliationException>().AnyAsync());
    }

    [PostgresFact]
    public async Task Migration_ConvertsReadsToOpens_PreservesLibraryLimits()
    {
        const string previous = "20261202080340_AddLibraryLimitRuleToPaymentTransactions";
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(previous);

        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO payment_transactions
                ("PlanId", "PayerUserId", "TransactionCode", "Amount", "Status", "PaidAt", "ExpiresAt",
                 "CreatedAt", "IsDeleted", "LibraryLimitRule", "NewLibraryStoriesLimit")
            VALUES ({CreativePlanId}, {database.ParentUserId}, 'LIBRULE0', 99000, 'Paid', NOW(), NOW(), NOW(), FALSE, 0, 12),
                   ({CreativePlanId}, {database.ParentUserId}, 'LIBRULE1', 99000, 'Paid', NOW(), NOW(), NOW(), FALSE, 1, 24),
                   ({CreativePlanId}, {database.ParentUserId}, 'LIBRULE2', 99000, 'Paid', NOW(), NOW(), NOW(), FALSE, 2, 36)
            """);

        await migrator.MigrateAsync("ConvertReadsLibraryRuleToOpens");

        // Đọc bằng SQL: model hiện tại có những cột mà migration này chưa tạo.
        var transactions = await db.Database.SqlQuery<LibraryLimitRow>($"""
            SELECT "TransactionCode", "LibraryLimitRule", "NewLibraryStoriesLimit"
            FROM payment_transactions WHERE "PayerUserId" = {database.ParentUserId}
            """).OrderBy(transaction => transaction.TransactionCode).ToListAsync();
        Assert.Equal(
            new[] { ("LIBRULE0", 0, (int?)12), ("LIBRULE1", 2, (int?)24), ("LIBRULE2", 2, (int?)36) },
            transactions.Select(transaction =>
                (transaction.TransactionCode, transaction.LibraryLimitRule, transaction.NewLibraryStoriesLimit)));
    }

    private sealed record LibraryLimitRow(string TransactionCode, int LibraryLimitRule, int? NewLibraryStoriesLimit);

    [PostgresFact]
    public async Task Migration_CreativePlanLimitAndFund_UpdatesOnlyOldDefaults()
    {
        const string previous = "20261202080340_AddLibraryLimitRuleToPaymentTransactions";
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(previous);
        // Hạn mức 60 của Gói Đọc đến từ Database/Seed, migration không tạo; đặt sẵn để kiểm migration không đụng tới.
        await db.Database.ExecuteSqlAsync($"""
            UPDATE subscription_plans SET "WeeklyNewLibraryStories" = 60 WHERE "Id" = 2;
            """);

        Assert.Null(await db.Database.SqlQuery<int?>($"""
            SELECT "WeeklyNewLibraryStories" AS "Value" FROM subscription_plans WHERE "Id" = {CreativePlanId}
            """).SingleAsync());
        Assert.Equal(10, await db.Database.SqlQuery<int>($"""
            SELECT "CreativeFundPercent" AS "Value" FROM plan_settings WHERE "Id" = 1
            """).SingleAsync());

        await migrator.MigrateAsync("ApplyCreativePlanLibraryLimitAndFund");

        Assert.Equal(100, await db.Database.SqlQuery<int>($"""
            SELECT "WeeklyNewLibraryStories" AS "Value" FROM subscription_plans WHERE "Id" = {CreativePlanId}
            """).SingleAsync());
        Assert.Equal(20, await db.Database.SqlQuery<int>($"""
            SELECT "CreativeFundPercent" AS "Value" FROM plan_settings WHERE "Id" = 1
            """).SingleAsync());
        Assert.Equal(60, await db.Database.SqlQuery<int>($"""
            SELECT "WeeklyNewLibraryStories" AS "Value" FROM subscription_plans WHERE "Id" = 2
            """).SingleAsync());
        Assert.Equal(30, await db.Database.SqlQuery<int>($"""
            SELECT "ReadingFundPercent" AS "Value" FROM plan_settings WHERE "Id" = 1
            """).SingleAsync());
    }

    [PostgresFact]
    public async Task Migration_CreativePlanLimitAndFund_KeepsAdminValues()
    {
        const string previous = "20261202080340_AddLibraryLimitRuleToPaymentTransactions";
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(previous);

        await db.Database.ExecuteSqlAsync($"""
            UPDATE subscription_plans SET "WeeklyNewLibraryStories" = 80 WHERE "Id" = {CreativePlanId};
            UPDATE plan_settings SET "CreativeFundPercent" = 15 WHERE "Id" = 1;
            """);
        await migrator.MigrateAsync("ApplyCreativePlanLibraryLimitAndFund");

        Assert.Equal(80, await db.Database.SqlQuery<int>($"""
            SELECT "WeeklyNewLibraryStories" AS "Value" FROM subscription_plans WHERE "Id" = {CreativePlanId}
            """).SingleAsync());
        Assert.Equal(15, await db.Database.SqlQuery<int>($"""
            SELECT "CreativeFundPercent" AS "Value" FROM plan_settings WHERE "Id" = 1
            """).SingleAsync());
    }

    private const string LineupMigration = "AddMonthlyPlanLineup";

    /// <summary>Đưa database tới ngay trước AddMonthlyPlanLineup.</summary>
    private static async Task<IMigrator> MigrateToBeforeLineupAsync(ApplicationDbContext db)
    {
        var migrations = db.Database.GetMigrations().ToList();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(migrations[migrations.FindIndex(id => id.EndsWith("_" + LineupMigration)) - 1]);
        return migrator;
    }

    // SQL thuần: chạy được cả khi schema đang ở bản trước migration.
    private static Task<List<string>> PlanRowsAsync(ApplicationDbContext db) => db.Database.SqlQueryRaw<string>("""
        SELECT CONCAT_WS('|', "Id", "Name", "PlanType", "Audience", "PriceVnd", "AiCredits", "SubmitCredits", "IsActive",
            "MaxChildProfiles", COALESCE("WeeklyNewLibraryStories"::text, '-'), "WritingAssistPerDay", "AddOnLibraryStories") AS "Value"
        FROM subscription_plans WHERE NOT "IsDeleted" ORDER BY "Id"
        """).ToListAsync();

    private static Task<string> FreeCreditsAsync(ApplicationDbContext db) => db.Database.SqlQueryRaw<string>("""
        SELECT CONCAT_WS('/', "CreatorMonthlyAiCredits", "CreatorMonthlySubmitCredits",
            "PartnerMonthlyAiCredits", "PartnerMonthlySubmitCredits") AS "Value"
        FROM plan_settings WHERE "Id" = 1
        """).SingleAsync();

    private static async Task<int> InsertPaymentAsync(
        ApplicationDbContext db, int planId, int payerId, string code, string status, int amount, int ai, int submit) =>
        (await db.Database.SqlQuery<int>($"""
            INSERT INTO payment_transactions ("PlanId", "PayerUserId", "TransactionCode", "Amount", "AiCredits", "SubmitCredits", "Status", "ExpiresAt", "CreatedAt", "IsDeleted")
            VALUES ({planId}, {payerId}, {code}, {amount}, {ai}, {submit}, {status}, NOW(), NOW(), FALSE)
            RETURNING "Id" AS "Value"
            """).ToListAsync()).Single();

    [PostgresFact]
    public async Task Migration_MonthlyLineup_UpdatesOldDefaultsAndAddsPlans()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        var migrator = await MigrateToBeforeLineupAsync(db);
        Assert.Equal("2/5/6/10", await FreeCreditsAsync(db));

        await migrator.MigrateAsync(LineupMigration);

        Assert.Equal(
            [
                "2|Gói Đọc|Reading|User|49000|0|0|t|4|-|5|0",
                "3|Gói Sáng tạo|Creative|User|129000|3|0|t|4|100|20|0",
                "4|Thêm truyện AI|AddOn|User|39000|1|0|t|0|-|0|0",
                "5|Gói Creator (mua một lần)|CreatorPack|Creator|99000|6|20|f|0|-|0|0",
                "6|Gói Đọc Gia đình|Reading|User|89000|0|0|t|6|120|5|0",
                "7|Gói Creator|CreatorMonthly|Creator|129000|3|10|t|0|-|0|0",
                "8|Gói Gửi duyệt|CreatorMonthly|Creator|49000|0|20|t|0|-|0|0",
                "9|Thêm lượt đọc|AddOn|User|19000|0|0|t|0|-|0|20",
                "10|Thêm lượt AI|AddOn|Creator|39000|1|0|t|0|-|0|0",
                "11|Thêm lượt gửi duyệt|AddOn|Creator|19000|0|5|t|0|-|0|0"
            ],
            await PlanRowsAsync(db));
        Assert.Equal("1/5/3/10", await FreeCreditsAsync(db));
        // SQL thuần: model hiện tại có cột mới hơn schema của migration này.
        Assert.Equal("t|60", await db.Database.SqlQueryRaw<string>("""
            SELECT CONCAT_WS('|', "CanCopyRoadmapTemplates", "ReadAloudPerMonth") AS "Value" FROM subscription_plans WHERE "Id" = 6
            """).SingleAsync());
    }

    [PostgresFact]
    public async Task Migration_MonthlyLineup_KeepsAdminValues()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        var migrator = await MigrateToBeforeLineupAsync(db);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE subscription_plans SET "PriceVnd" = 109000 WHERE "Id" = 3;
            UPDATE subscription_plans SET "Name" = 'Gói thêm lượt', "AiCredits" = 3 WHERE "Id" = 4;
            UPDATE subscription_plans SET "PriceVnd" = 150000 WHERE "Id" = 5;
            UPDATE plan_settings SET "CreatorMonthlyAiCredits" = 4 WHERE "Id" = 1;
            """);

        await migrator.MigrateAsync(LineupMigration);

        var rows = await PlanRowsAsync(db);
        Assert.Contains("3|Gói Sáng tạo|Creative|User|109000|4|0|t|4|100|20|0", rows);
        Assert.Contains("4|Gói thêm lượt|AddOn|User|29000|3|0|t|0|-|0|0", rows);
        Assert.Contains("5|Gói Creator (mua một lần)|CreatorPack|Creator|150000|6|20|f|0|-|0|0", rows);
        Assert.Equal("4/5/3/10", await FreeCreditsAsync(db));
    }

    [PostgresFact]
    public async Task Migration_MonthlyLineup_SkipsExistingNames()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        var migrator = await MigrateToBeforeLineupAsync(db);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO subscription_plans ("Id", "Name", "PlanType", "Audience", "PriceVnd", "AiCredits", "SubmitCredits", "IsActive",
                "MaxChildProfiles", "CanCopyRoadmapTemplates", "WritingAssistPerDay", "CreatedAt", "IsDeleted")
            VALUES (50, 'gói đọc gia đình', 'Reading', 'User', 79000, 0, 0, TRUE, 5, TRUE, 5, NOW(), FALSE);
            """);

        await migrator.MigrateAsync(LineupMigration);

        var rows = await PlanRowsAsync(db);
        Assert.Equal("50|gói đọc gia đình|Reading|User|79000|0|0|t|5|-|5|0",
            Assert.Single(rows, row => row.Contains("gia đình", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal([51, 52, 53, 54, 55], rows.Select(row => int.Parse(row.Split('|')[0])).Where(id => id > 50));
    }

    [PostgresFact]
    public async Task Migration_MonthlyLineup_KeepsTransactionsAndLots()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        var migrator = await MigrateToBeforeLineupAsync(db);
        var paymentId = await InsertPaymentAsync(db, 5, database.ParentUserId, "SEPAYOLDPACK001", "Pending", 99000, 6, 20);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO credit_lots ("UserId", "CreditType", "Source", "Total", "Remaining", "ExpiresAt", "CreatedAt", "IsDeleted")
            VALUES ({database.ParentUserId}, 'AI', 'CreatorPack', 6, 5, NULL, NOW(), FALSE)
            """);

        await migrator.MigrateAsync(LineupMigration);

        // SQL thuần: model hiện tại có cột mới hơn schema của migration này.
        Assert.Equal("5|99000|6|20|Pending|-", await db.Database.SqlQuery<string>($"""
            SELECT CONCAT_WS('|', "PlanId", "Amount", "AiCredits", "SubmitCredits", "Status", COALESCE("AddOnFundPercent"::text, '-')) AS "Value"
            FROM payment_transactions WHERE "Id" = {paymentId}
            """).SingleAsync());
        var lot = await db.CreditLots.SingleAsync();
        Assert.Equal((CreditSource.CreatorPack, 5, (DateTime?)null), (lot.Source, lot.Remaining, lot.ExpiresAt));
    }

    [PostgresFact]
    public async Task Migration_MonthlyLineup_DownWorksWithSoldPlans()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        var migrator = await MigrateToBeforeLineupAsync(db);
        var before = await PlanRowsAsync(db);
        await migrator.MigrateAsync(LineupMigration);
        await InsertPaymentAsync(db, 7, database.ParentUserId, "SEPAYSOLDPLAN01", "Paid", 129000, 3, 10);

        await MigrateToBeforeLineupAsync(db);

        Assert.Equal(
            [.. before, "7|Gói Creator (gói tháng)|CreatorPack|Creator|129000|3|10|f|0|-|0|0"],
            await PlanRowsAsync(db));
        Assert.Equal("2/5/6/10", await FreeCreditsAsync(db));
    }

    private const string QuantityMigration = "AddAddOnQuantityDiscounts";

    private static async Task<IMigrator> MigrateToBeforeQuantityAsync(ApplicationDbContext db)
    {
        var migrations = db.Database.GetMigrations().ToList();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(migrations[migrations.FindIndex(id => id.EndsWith("_" + QuantityMigration)) - 1]);
        return migrator;
    }

    private static Task<List<string>> QuantityRowsAsync(ApplicationDbContext db) => db.Database.SqlQueryRaw<string>("""
        SELECT CONCAT_WS('|', "Id", "PriceVnd", "MaxQuantity", COALESCE("QuantityDiscounts"::text, '-')) AS "Value"
        FROM subscription_plans WHERE NOT "IsDeleted" ORDER BY "Id"
        """).ToListAsync();

    [PostgresFact]
    public async Task Migration_AddOnQuantity_UpdatesDefaults()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        var migrator = await MigrateToBeforeQuantityAsync(db);
        await InsertPaymentAsync(db, 4, database.ParentUserId, "SEPAYOLDADDON01", "Pending", 39000, 1, 0);

        await migrator.MigrateAsync(QuantityMigration);

        Assert.Equal(
            [
                "2|49000|1|-", "3|129000|1|-",
                "4|45000|20|[{\"minQuantity\": 3, \"discountPercent\": 5}, {\"minQuantity\": 5, \"discountPercent\": 8}, {\"minQuantity\": 10, \"discountPercent\": 10}]",
                "5|99000|1|-", "6|89000|1|-", "7|129000|1|-", "8|49000|1|-",
                "9|19000|10|[{\"minQuantity\": 3, \"discountPercent\": 5}, {\"minQuantity\": 5, \"discountPercent\": 10}]",
                "10|39000|1|-", "11|19000|1|-"
            ],
            await QuantityRowsAsync(db));
        Assert.Equal("39000|1|0", await db.Database.SqlQueryRaw<string>("""
            SELECT CONCAT_WS('|', "Amount", "Quantity", "DiscountPercent") AS "Value" FROM payment_transactions
            """).SingleAsync());
    }

    [PostgresFact]
    public async Task Migration_AddOnQuantity_KeepsAdminValues()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        var migrator = await MigrateToBeforeQuantityAsync(db);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE subscription_plans SET "PriceVnd" = 42000 WHERE "Id" = 4;
            UPDATE subscription_plans SET "PriceVnd" = 25000 WHERE "Name" = 'Thêm lượt đọc';
            """);

        await migrator.MigrateAsync(QuantityMigration);

        var rows = await QuantityRowsAsync(db);
        Assert.Contains("4|42000|1|-", rows);
        Assert.Contains("9|25000|1|-", rows);
    }

    [PostgresFact]
    public async Task Migration_AddOnQuantity_Down_RestoresPrice()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        var migrator = await MigrateToBeforeQuantityAsync(db);
        var before = await PlanRowsAsync(db);
        await migrator.MigrateAsync(QuantityMigration);

        await MigrateToBeforeQuantityAsync(db);

        Assert.Equal(before, await PlanRowsAsync(db));
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*)::int AS "Value" FROM information_schema.columns
            WHERE table_name IN ('subscription_plans', 'payment_transactions')
              AND column_name IN ('MaxQuantity', 'QuantityDiscounts', 'Quantity', 'DiscountPercent')
            """).SingleAsync());
    }

    private const string ParentSubmitMigration = "AddParentSubmitAddOn";
    private const string ParentSubmitTiers = "[{\"minQuantity\": 3, \"discountPercent\": 5}, {\"minQuantity\": 5, \"discountPercent\": 10}]";

    private static async Task<IMigrator> MigrateToBeforeParentSubmitAsync(ApplicationDbContext db)
    {
        var migrations = db.Database.GetMigrations().ToList();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(migrations[migrations.FindIndex(id => id.EndsWith("_" + ParentSubmitMigration)) - 1]);
        return migrator;
    }

    [PostgresFact]
    public async Task Migration_ParentSubmitAddOn_AddsOnePlan()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        var migrator = await MigrateToBeforeParentSubmitAsync(db);
        var (plans, quantities) = (await PlanRowsAsync(db), await QuantityRowsAsync(db));

        await migrator.MigrateAsync(ParentSubmitMigration);

        // Hạ rồi nâng lại migration làm sequence nhảy số, nên không ghi cứng Id.
        var id = await db.Database.SqlQueryRaw<int>("""SELECT MAX("Id") AS "Value" FROM subscription_plans""").SingleAsync();
        Assert.Equal([.. plans, $"{id}|Thêm lượt gửi duyệt truyện|AddOn|User|19000|0|5|t|0|-|0|0"], await PlanRowsAsync(db));
        Assert.Equal([.. quantities, $"{id}|19000|5|{ParentSubmitTiers}"], await QuantityRowsAsync(db));
    }

    private const string SingleSubmitMigration = "SellParentSubmitCreditsSingly";

    [PostgresFact]
    public async Task Migration_SingleSubmitCredit_ConvertsDefaultPlanAndDownRestoresIt()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        await MigrateToBeforeParentSubmitAsync(db);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(ParentSubmitMigration);
        var (plans, quantities) = (await PlanRowsAsync(db), await QuantityRowsAsync(db));
        var id = await db.Database.SqlQueryRaw<int>("""SELECT MAX("Id") AS "Value" FROM subscription_plans""").SingleAsync();
        await InsertPaymentAsync(db, id, database.ParentUserId, "SEPAYOLDSUBMIT01", "Pending", 19000, 0, 5);

        await migrator.MigrateAsync(SingleSubmitMigration);

        Assert.Equal([.. plans[..^1], $"{id}|Thêm lượt gửi duyệt truyện|AddOn|User|4000|0|1|t|0|-|0|0"], await PlanRowsAsync(db));
        Assert.Equal(
            [.. quantities[..^1], $"{id}|4000|25|[{{\"minQuantity\": 5, \"discountPercent\": 5}}, {{\"minQuantity\": 15, \"discountPercent\": 10}}, {{\"minQuantity\": 25, \"discountPercent\": 14}}]"],
            await QuantityRowsAsync(db));
        // Giao dịch đang chờ giữ số tiền và số lượt đã chốt.
        Assert.Equal("19000|5", await db.Database.SqlQueryRaw<string>("""
            SELECT CONCAT_WS('|', "Amount", "SubmitCredits") AS "Value" FROM payment_transactions
            """).SingleAsync());

        await migrator.MigrateAsync(ParentSubmitMigration);
        Assert.Equal(plans, await PlanRowsAsync(db));
        Assert.Equal(quantities, await QuantityRowsAsync(db));
    }

    [PostgresFact]
    public async Task Migration_SingleSubmitCredit_KeepsAdminValues()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        await MigrateToBeforeParentSubmitAsync(db);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(ParentSubmitMigration);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE subscription_plans SET "PriceVnd" = 25000 WHERE "Name" = 'Thêm lượt gửi duyệt truyện'
            """);
        var (plans, quantities) = (await PlanRowsAsync(db), await QuantityRowsAsync(db));

        await migrator.MigrateAsync(SingleSubmitMigration);

        Assert.Equal(plans, await PlanRowsAsync(db));
        Assert.Equal(quantities, await QuantityRowsAsync(db));
    }

    [PostgresFact]
    public async Task Migration_ParentSubmitAddOn_SkipsExistingName()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        var migrator = await MigrateToBeforeParentSubmitAsync(db);
        db.SubscriptionPlans.Add(new SubscriptionPlan
        {
            Name = "thêm lượt gửi duyệt truyện", PlanType = PlanType.AddOn, PriceVnd = 25000, AiCredits = 1
        });
        await db.SaveChangesAsync();
        var before = await PlanRowsAsync(db);

        await migrator.MigrateAsync(ParentSubmitMigration);

        Assert.Equal(before, await PlanRowsAsync(db));
    }

    [PostgresFact]
    public async Task Migration_ParentSubmitAddOn_Down_RemovesUnsoldAndKeepsSold()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        var migrator = await MigrateToBeforeParentSubmitAsync(db);
        var before = await PlanRowsAsync(db);

        await migrator.MigrateAsync(ParentSubmitMigration);
        await MigrateToBeforeParentSubmitAsync(db);
        Assert.Equal(before, await PlanRowsAsync(db));

        await migrator.MigrateAsync(ParentSubmitMigration);
        var planId = await db.Database.SqlQueryRaw<int>(
            """SELECT MAX("Id") AS "Value" FROM subscription_plans""").SingleAsync();
        await InsertPaymentAsync(db, planId, database.ParentUserId, "SEPAYSOLDSUBMIT1", "Paid", 19000, 0, 5);
        await MigrateToBeforeParentSubmitAsync(db);

        Assert.Equal(
            [.. before, $"{planId}|Thêm lượt gửi duyệt truyện|AddOn|User|19000|0|5|f|0|-|0|0"], await PlanRowsAsync(db));
        Assert.Equal(1, await db.PaymentTransactions.CountAsync(item => item.PlanId == planId));
    }

    private const string CycleFundMigration = "AddCycleFundPercentToPaymentTransactions";

    private static async Task<IMigrator> MigrateToBeforeCycleFundAsync(ApplicationDbContext db)
    {
        var migrations = db.Database.GetMigrations().ToList();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(migrations[migrations.FindIndex(id => id.EndsWith("_" + CycleFundMigration)) - 1]);
        return migrator;
    }

    [PostgresFact]
    public async Task Migration_CycleFundPercent_BackfillsParentMonthlyPlansAtCurrentRates_AndDownDropsOnlyTheColumn()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        var migrator = await MigrateToBeforeCycleFundAsync(db);
        await db.Database.ExecuteSqlRawAsync(
            """UPDATE plan_settings SET "ReadingFundPercent" = 25, "CreativeFundPercent" = 15 WHERE "Id" = 1""");
        // 2 Gói Đọc, 3 Gói Sáng tạo, 4 Gói bổ sung, 7 Gói Creator (gói tháng).
        foreach (var planId in new[] { 2, 3, 4, 7 })
        foreach (var status in new[] { "Paid", "Pending" })
            await InsertPaymentAsync(db, planId, database.ParentUserId, $"SEPAYFUND{planId}{status}", status, 100000, 0, 0);
        Task<List<string>> RowsAsync() => db.Database.SqlQueryRaw<string>("""
            SELECT CONCAT_WS('|', "PlanId", "Status", "Amount") AS "Value" FROM payment_transactions ORDER BY "PlanId", "Status"
            """).ToListAsync();
        var before = await RowsAsync();

        await migrator.MigrateAsync(CycleFundMigration);

        Assert.Equal(
            ["2|Paid|25", "2|Pending|25", "3|Paid|15", "3|Pending|15", "4|Paid|-", "4|Pending|-", "7|Paid|-", "7|Pending|-"],
            await db.Database.SqlQueryRaw<string>("""
                SELECT CONCAT_WS('|', "PlanId", "Status", COALESCE("CycleFundPercent"::text, '-')) AS "Value"
                FROM payment_transactions ORDER BY "PlanId", "Status"
                """).ToListAsync());

        await MigrateToBeforeCycleFundAsync(db);

        Assert.Equal(before, await RowsAsync());
        Assert.Equal(["AddOnFundPercent"], await db.Database.SqlQueryRaw<string>("""
            SELECT column_name::text AS "Value" FROM information_schema.columns
            WHERE table_name = 'payment_transactions' AND column_name LIKE '%FundPercent'
            """).ToListAsync());
    }

    [PostgresFact]
    public async Task Migration_AddOnFundPercent_StartsAtTheReadingRate_KeepsTransactions_AndDownDropsOnlyTheSetting()
    {
        const string migration = "AddAddOnFundPercentToPlanSettings";
        await using var database = await fixture.CreateDatabaseAsync();
        await using var db = new ApplicationDbContext(database.Options);
        var migrations = db.Database.GetMigrations().ToList();
        var index = migrations.FindIndex(id => id.EndsWith("_" + migration));
        Assert.True(index > 0, "Thiếu migration " + migration);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(migrations[index - 1]);
        await db.Database.ExecuteSqlRawAsync("""UPDATE plan_settings SET "ReadingFundPercent" = 25 WHERE "Id" = 1""");
        await InsertPaymentAsync(db, 9, database.ParentUserId, "SEPAYADDONRATE01", "Paid", 19000, 0, 0);
        await db.Database.ExecuteSqlRawAsync("""UPDATE payment_transactions SET "AddOnFundPercent" = 30""");
        Task<string> PaymentAsync() => db.Database.SqlQueryRaw<string>("""
            SELECT CONCAT_WS('|', "Amount", "AddOnFundPercent") AS "Value" FROM payment_transactions
            """).SingleAsync();

        await migrator.MigrateAsync(migration);

        Assert.Equal(25, await db.Database.SqlQueryRaw<int>(
            """SELECT "AddOnFundPercent" AS "Value" FROM plan_settings WHERE "Id" = 1""").SingleAsync());
        Assert.Equal("19000|30", await PaymentAsync());
        var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(
            """UPDATE plan_settings SET "AddOnFundPercent" = 101 WHERE "Id" = 1"""));
        Assert.Equal("CK_plan_settings_add_on_fund_percent", error.ConstraintName);

        await migrator.MigrateAsync(migrations[index - 1]);

        Assert.Equal("19000|30", await PaymentAsync());
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*)::int AS "Value" FROM information_schema.columns
            WHERE table_name = 'plan_settings' AND column_name = 'AddOnFundPercent'
            """).SingleAsync());
    }

    [PostgresFact]
    public async Task WebhookAndMarkPaidRacingOnOneTransaction_ApplyThePlanOnce()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        PaymentTransaction transaction;
        await using (var seed = new ApplicationDbContext(database.Options))
        {
            transaction = new PaymentTransaction
            {
                PlanId = CreativePlanId, PayerUserId = database.ParentUserId, TransactionCode = "SEPAYRACE000001",
                Amount = 99000, Status = PaymentStatus.Paid, PaidAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddMinutes(15)
            };
            seed.PaymentTransactions.Add(transaction);
            await seed.SaveChangesAsync();
        }

        var now = DateTime.UtcNow;
        await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var context = new ApplicationDbContext(database.Options);
            await using var uow = new UnitOfWork(context);
            var plan = await context.SubscriptionPlans.SingleAsync(item => item.Id == CreativePlanId);
            await NewSubscriptionService(uow).ApplyPaidTransactionAsync(transaction, plan, now);
        }));

        await using var db = new ApplicationDbContext(database.Options);
        var subscription = await db.UserSubscriptions.SingleAsync();
        Assert.Equal((SubscriptionStatus.Active, transaction.Id), (subscription.Status, subscription.PaymentId));
        var lot = await db.CreditLots.SingleAsync();
        Assert.Equal((CreditSource.Cycle, 3, (int?)transaction.Id), (lot.Source, lot.Remaining, lot.PaymentId));
    }

    [PostgresFact]
    public async Task TwoStoryRequestsRacingForTheLastCredit_OnlyOneConsumesIt()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        int childId;
        await using (var seed = new ApplicationDbContext(database.Options))
        {
            var child = new ChildProfile
            {
                OwnerUserId = database.ParentUserId, Nickname = "Mây", AgeBand = AgeBand.Age_6_8, Language = "vi",
                Status = ChildProfileStatus.Active
            };
            seed.ChildProfiles.Add(child);
            seed.CreditLots.Add(new CreditLot
            {
                UserId = database.ParentUserId, Source = CreditSource.Trial, Total = 1, Remaining = 1
            });
            await seed.SaveChangesAsync();
            childId = child.Id;
        }

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var context = new ApplicationDbContext(database.Options);
            await using var uow = new UnitOfWork(context);
            await uow.BeginTransactionAsync();
            try
            {
                await new TokenQuotaService(uow).IncrementUsageAsync(childId, null);
                await uow.CommitTransactionAsync();
                return "consumed";
            }
            catch (ConflictException)
            {
                await uow.RollbackTransactionAsync();
                return "rejected";
            }
        }));

        Assert.Equal(1, outcomes.Count(outcome => outcome == "consumed"));
        Assert.Equal(3, outcomes.Count(outcome => outcome == "rejected"));
        await using var db = new ApplicationDbContext(database.Options);
        Assert.Equal(0, (await db.CreditLots.SingleAsync()).Remaining);
    }

    [PostgresFact]
    public async Task StoryCredit_HoldReleaseRetryConsume_RoundTripsAgainstPostgres()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        int childId;
        await using (var seed = new ApplicationDbContext(database.Options))
        {
            var child = new ChildProfile
            {
                OwnerUserId = database.ParentUserId, Nickname = "Mây", AgeBand = AgeBand.Age_6_8, Language = "vi",
                Status = ChildProfileStatus.Active
            };
            seed.ChildProfiles.Add(child);
            seed.CreditLots.Add(new CreditLot
            {
                UserId = database.ParentUserId, Source = CreditSource.Cycle, Total = 4, Remaining = 4,
                ExpiresAt = DateTime.UtcNow.AddDays(20)
            });
            await seed.SaveChangesAsync();
            childId = child.Id;
        }

        // Như AIStoryInputService.SubmitAsync: truyện mới (chưa có Id) và lượt giữ lưu trong cùng một transaction.
        int storyId;
        await using (var context = new ApplicationDbContext(database.Options))
        await using (var uow = new UnitOfWork(context))
        {
            await uow.BeginTransactionAsync();
            var story = new Story
            {
                AuthorUserId = database.ParentUserId, ChildProfileId = childId, Scope = StoryScope.Parent,
                Source = StorySource.Ai, Status = StoryStatus.Draft, Language = "vi", AgeBand = "6-8"
            };
            await uow.Repository<Story>().AddAsync(story);
            await new TokenQuotaService(uow).IncrementUsageAsync(childId, story);
            await uow.CommitTransactionAsync();
            storyId = story.Id;
        }

        async Task InTransactionAsync(Func<UnitOfWork, Task> action)
        {
            await using var context = new ApplicationDbContext(database.Options);
            await using var uow = new UnitOfWork(context);
            await uow.BeginTransactionAsync();
            await action(uow);
            await uow.CommitTransactionAsync();
        }

        async Task<(int Remaining, CreditUsage[] Usages)> ReadAsync()
        {
            await using var db = new ApplicationDbContext(database.Options);
            return ((await db.CreditLots.SingleAsync()).Remaining,
                await db.CreditUsages.Where(usage => usage.StoryId == storyId).OrderBy(usage => usage.Id).ToArrayAsync());
        }

        var held = await ReadAsync();
        Assert.Equal(3, held.Remaining);
        Assert.Single(held.Usages);

        // Job lỗi → trả lượt (khoá advisory trong transaction thật).
        await InTransactionAsync(uow => TokenQuotaService.ReleaseStoryCreditAsync(uow, storyId, default));
        var released = await ReadAsync();
        Assert.Equal(4, released.Remaining);
        Assert.NotNull(released.Usages.Single().RefundedAt);

        // Thử lại → giữ lại 1 lượt; gọi lần hai không giữ thêm.
        var reheld = false;
        await InTransactionAsync(async uow => reheld = await new TokenQuotaService(uow).HoldStoryCreditForRetryAsync(storyId));
        await InTransactionAsync(async uow => Assert.False(await new TokenQuotaService(uow).HoldStoryCreditForRetryAsync(storyId)));
        Assert.True(reheld);

        // AI sinh xong nội dung → trừ chính thức; trả lượt sau đó không hoàn gì.
        await InTransactionAsync(async uow =>
        {
            await TokenQuotaService.ConsumeStoryCreditAsync(uow, storyId, default);
            await uow.SaveChangesAsync();
        });
        await InTransactionAsync(uow => TokenQuotaService.ReleaseStoryCreditAsync(uow, storyId, default));

        var final = await ReadAsync();
        Assert.Equal(3, final.Remaining);
        Assert.Equal(2, final.Usages.Length);
        Assert.NotNull(final.Usages[1].ConsumedAt);
        Assert.Null(final.Usages[1].RefundedAt);
    }

    [PostgresFact]
    public async Task AdminDeductRacingWithStoryRequests_NeverGoesNegative()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        int childId;
        await using (var seed = new ApplicationDbContext(database.Options))
        {
            var child = new ChildProfile
            {
                OwnerUserId = database.ParentUserId, Nickname = "Mây", AgeBand = AgeBand.Age_6_8, Language = "vi",
                Status = ChildProfileStatus.Active
            };
            seed.ChildProfiles.Add(child);
            seed.CreditLots.Add(new CreditLot
            {
                UserId = database.ParentUserId, Source = CreditSource.Legacy, Total = 3, Remaining = 3
            });
            await seed.SaveChangesAsync();
            childId = child.Id;
        }

        // 3 lượt; Admin trừ 2 lượt hai lần và phụ huynh gửi 2 yêu cầu cùng lúc: tổng muốn lấy là 6.
        async Task<int> AdminDeductAsync()
        {
            await using var context = new ApplicationDbContext(database.Options);
            await using var uow = new UnitOfWork(context);
            try
            {
                await new TokenQuotaService(uow).AdjustAsync(database.AdministratorId, new AdjustCreditsRequestDto
                {
                    UserId = database.ParentUserId, Amount = -2, Reason = "Thu hồi lượt cấp nhầm"
                });
                return 2;
            }
            catch (BadRequestException)
            {
                return 0;
            }
        }

        async Task<int> StoryRequestAsync()
        {
            await using var context = new ApplicationDbContext(database.Options);
            await using var uow = new UnitOfWork(context);
            await uow.BeginTransactionAsync();
            try
            {
                await new TokenQuotaService(uow).IncrementUsageAsync(childId, null);
                await uow.CommitTransactionAsync();
                return 1;
            }
            catch (ConflictException)
            {
                await uow.RollbackTransactionAsync();
                return 0;
            }
        }

        var taken = await Task.WhenAll(AdminDeductAsync(), StoryRequestAsync(), AdminDeductAsync(), StoryRequestAsync());

        await using var db = new ApplicationDbContext(database.Options);
        var remaining = (await db.CreditLots.SingleAsync()).Remaining;
        Assert.InRange(remaining, 0, 3);
        Assert.Equal(3 - taken.Sum(), remaining);
        Assert.Equal(taken.Count(amount => amount == 2), await db.CreditAdjustments.CountAsync());
    }

    [PostgresFact]
    public async Task RevenueStatisticsAndPeriodReport_RunAgainstPostgres()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        var today = DateTime.UtcNow.Date;
        await using (var seed = new ApplicationDbContext(database.Options))
        {
            PaymentTransaction Paid(int planId, int amount, string code, DateTime paidAt) => new()
            {
                PlanId = planId, PayerUserId = database.ParentUserId, TransactionCode = code, Amount = amount,
                Status = PaymentStatus.Paid, PaidAt = paidAt, ExpiresAt = paidAt.AddMinutes(15)
            };
            seed.PaymentTransactions.AddRange(
                Paid(2, 49000, "SEPAYPGREV00001", today.AddHours(1)),
                Paid(CreativePlanId, 99000, "SEPAYPGREV00002", today.AddHours(23)),
                Paid(CreativePlanId, 99000, "SEPAYPGREV00003", today.AddDays(1)),   // ngày sau: ngoài kỳ
                new PaymentTransaction
                {
                    PlanId = CreativePlanId, PayerUserId = database.ParentUserId, TransactionCode = "SEPAYPGREV00004",
                    Amount = 99000, Status = PaymentStatus.MismatchAmount, ExpiresAt = DateTime.UtcNow.AddMinutes(15)
                });
            await seed.SaveChangesAsync();
            var readingPayment = await seed.PaymentTransactions.SingleAsync(payment => payment.TransactionCode == "SEPAYPGREV00001");
            var creativePayment = await seed.PaymentTransactions.SingleAsync(payment => payment.TransactionCode == "SEPAYPGREV00002");
            seed.UserSubscriptions.AddRange(
                new UserSubscription
                {
                    UserId = database.ParentUserId, PlanId = 2, PaymentId = readingPayment.Id,
                    Status = SubscriptionStatus.Active, StartAt = today, EndAt = today.AddDays(1)
                },
                new UserSubscription
                {
                    UserId = database.ParentUserId, PlanId = CreativePlanId, PaymentId = creativePayment.Id,
                    Status = SubscriptionStatus.Active, StartAt = today, EndAt = today.AddDays(1)
                });
            var lot = new CreditLot { UserId = database.ParentUserId, Source = CreditSource.Cycle, Total = 4, Remaining = 3 };
            seed.CreditLots.Add(lot);
            await seed.SaveChangesAsync();
            seed.CreditUsages.Add(new CreditUsage { UserId = database.ParentUserId, LotId = lot.Id, Amount = 1, Reason = CreditUsageReason.StoryRequest });
            await seed.SaveChangesAsync();
        }

        await using var context = new ApplicationDbContext(database.Options);
        await using var uow = new UnitOfWork(context);
        var revenueService = new RevenueStatisticsService(uow);

        var revenue = await revenueService.GetAsync(today, today);

        Assert.Equal((148000L, 2, 1, 1), (revenue.TotalRevenueVnd, revenue.PaidTransactionCount, revenue.BuyingParents, revenue.RepeatBuyingParents));
        Assert.Equal((1, 4, 1), (revenue.TransactionsByStatus.MismatchAmount, revenue.CreditsGranted, revenue.CreditsUsed));
        Assert.Equal(24600L, revenue.CreatorFundVnd);

        var reports = new BusinessReportService(uow, new AuditLogWriter(uow), revenueService, new UserAccountStatisticsService(uow));
        var generated = await reports.GenerateAsync(database.AdministratorId, new GenerateBusinessReportRequestDto { PeriodStart = today, PeriodEnd = today });
        Assert.Equal(148000L, generated.Revenue!.TotalRevenueVnd);
        await Assert.ThrowsAsync<ConflictException>(() => reports.GenerateAsync(
            database.AdministratorId, new GenerateBusinessReportRequestDto { PeriodStart = today.AddDays(-3), PeriodEnd = today }));
        await reports.GenerateAsync(
            database.AdministratorId, new GenerateBusinessReportRequestDto { PeriodStart = today.AddDays(1), PeriodEnd = today.AddDays(1) });
        Assert.Equal(148000L, (await reports.GetByIdAsync(generated.Id)).Revenue!.TotalRevenueVnd);
    }

    [PostgresFact]
    public async Task CreatorStatistics_RunAgainstPostgres()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        var now = DateTime.UtcNow;
        int creatorId, storyId;
        await using (var seed = new ApplicationDbContext(database.Options))
        {
            var creator = NewParent("pg_creator");
            creator.Role = UserRole.ContentCreator;
            seed.Users.Add(creator);
            var child = new ChildProfile
            {
                OwnerUserId = database.ParentUserId, Nickname = "Mây", AgeBand = AgeBand.Age_6_8, Language = "vi",
                Status = ChildProfileStatus.Active
            };
            var payment = new PaymentTransaction
            {
                PlanId = CreativePlanId, PayerUserId = database.ParentUserId, TransactionCode = "SEPAYPGCRS00001",
                Amount = 100000, Status = PaymentStatus.Paid, PaidAt = now.AddMinutes(-30), ExpiresAt = now
            };
            var handover = new RefreshToken
            {
                UserAccountId = database.ParentUserId, TokenHash = "pg-creator-stats", SessionScope = SessionScope.Supervisor,
                IssuedAt = now.AddHours(-1), ExpiresAt = now.AddDays(7)
            };
            seed.AddRange(child, payment, handover);
            await seed.SaveChangesAsync();
            var story = new Story
            {
                AuthorUserId = creator.Id, Title = "Chú ếch nhỏ", Scope = StoryScope.Creator, Source = StorySource.Manual,
                Status = StoryStatus.Ready, IsPublished = true, PublishedAt = now.AddDays(-30), Language = "vi", AgeBand = "6-8"
            };
            seed.AddRange(
                story,
                new UserSubscription
                {
                    UserId = database.ParentUserId, PlanId = CreativePlanId, Status = SubscriptionStatus.Active,
                    StartAt = now.Date.AddDays(-1), EndAt = now.Date.AddDays(1), PaymentId = payment.Id
                });
            await seed.SaveChangesAsync();
            // Lượt đọc hợp lệ phải gắn một phiên bản truyện có trang.
            var version = new StoryVersion { StoryId = story.Id, VersionNo = 1, Title = story.Title, IsCurrent = true };
            seed.Add(version);
            await seed.SaveChangesAsync();
            seed.Add(new StoryScene { StoryVersionId = version.Id, SceneIndex = 0, SceneText = "Trang 1", TextRangeEnd = 7 });
            seed.AddRange(
                new ReadingSession
                {
                    StoryId = story.Id, StoryVersionId = version.Id, ChildProfileId = child.Id, Status = SessionStatus.Completed, SupervisorSessionId = handover.Id,
                    StartedAt = now.AddMinutes(-20), CompletedAt = now.AddMinutes(-10), TimeSpentSeconds = 600
                },
                new ReadingProgress { StoryId = story.Id, ChildProfileId = child.Id, IsFavorited = true });
            await seed.SaveChangesAsync();
            (creatorId, storyId) = (creator.Id, story.Id);
        }

        await using var context = new ApplicationDbContext(database.Options);
        await using var uow = new UnitOfWork(context);
        var statistics = new CreatorStatisticsService(uow, new RevenueStatisticsService(uow));

        // Kỳ là nhãn ngày Việt Nam, đúng như web gửi.
        var today = VietnamTime.LocalDate(now);
        var reading = await statistics.GetReadingAsync(creatorId, today.AddDays(-1), today, null);
        var revenue = await statistics.GetRevenueAsync(creatorId, today.AddDays(-1), today, storyId);

        var row = Assert.Single(reading.Stories);
        Assert.Equal((1, 1, 1, 1, 1m), (row.Views, row.Favorites, row.CompletedReadings, row.ValidReads, row.CompletionRate));
        Assert.Equal((1, 10000L), (revenue.MyValidReads, revenue.EstimatedEarningsVnd));
    }

    /// <summary>Kỳ cũ (cột mốc null) rồi hai kỳ mới: lượt lúc rạng sáng được trả đúng một lần.</summary>
    [PostgresFact]
    public async Task CreatorPeriodClose_EarlyMorningReads_ArePaidExactlyOnce_AfterAnOldPeriod()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        static DateTime Day(int month, int day) => new(2026, month, day, 0, 0, 0, DateTimeKind.Utc);
        static DateTime Vn(int month, int day, int hour) => Day(month, day).AddHours(hour - 7);
        int creatorId;
        await using (var seed = new ApplicationDbContext(database.Options))
        {
            var creator = NewParent("pg_close_creator");
            creator.Role = UserRole.ContentCreator;
            var child = new ChildProfile
            {
                OwnerUserId = database.ParentUserId, Nickname = "Mây", AgeBand = AgeBand.Age_6_8, Language = "vi",
                Status = ChildProfileStatus.Active
            };
            var payment = new PaymentTransaction
            {
                PlanId = CreativePlanId, PayerUserId = database.ParentUserId, TransactionCode = "SEPAYPGCLOSE0001",
                Amount = 300000, Status = PaymentStatus.Paid, PaidAt = Vn(11, 1, 8), ExpiresAt = Vn(11, 1, 9)
            };
            var handover = new RefreshToken
            {
                UserAccountId = database.ParentUserId, TokenHash = "pg-close-stats", SessionScope = SessionScope.Supervisor,
                IssuedAt = Vn(11, 1, 8), ExpiresAt = Vn(12, 30, 8)
            };
            seed.AddRange(creator, child, payment, handover);
            await seed.SaveChangesAsync();
            creatorId = creator.Id;
            var story = new Story
            {
                AuthorUserId = creator.Id, Title = "Chú ếch nhỏ", Scope = StoryScope.Creator, Source = StorySource.Manual,
                Status = StoryStatus.Ready, IsPublished = true, PublishedAt = Vn(10, 1, 8), Language = "vi", AgeBand = "6-8"
            };
            seed.AddRange(story, new UserSubscription
            {
                UserId = database.ParentUserId, PlanId = CreativePlanId, Status = SubscriptionStatus.Active,
                StartAt = Day(11, 1), EndAt = Day(12, 1), PaymentId = payment.Id
            });
            await seed.SaveChangesAsync();
            var version = new StoryVersion { StoryId = story.Id, VersionNo = 1, Title = story.Title, IsCurrent = true };
            seed.Add(version);
            await seed.SaveChangesAsync();
            seed.Add(new StoryScene { StoryVersionId = version.Id, SceneIndex = 0, SceneText = "Trang 1", TextRangeEnd = 7 });
            // 03:00 ngày 11 kỳ cũ đã đếm (cắt lúc 07:00); 03:00 ngày 12, 22:00 ngày 12 và 03:00 ngày 13 là của hai kỳ mới.
            foreach (var completedAt in new[] { Vn(11, 11, 3), Vn(11, 12, 3), Vn(11, 12, 22), Vn(11, 13, 3) })
            {
                seed.Add(new ReadingSession
                {
                    StoryId = story.Id, StoryVersionId = version.Id, ChildProfileId = child.Id, Status = SessionStatus.Completed,
                    SupervisorSessionId = handover.Id, StartedAt = completedAt.AddMinutes(-10), CompletedAt = completedAt,
                    TimeSpentSeconds = 600
                });
            }
            seed.Add(new CreatorEarningPeriod
            {
                PeriodMonth = Day(11, 1), PeriodStart = Day(11, 1), PeriodEnd = Day(11, 10), ClosedAt = Vn(11, 11, 9)
            });
            await seed.SaveChangesAsync();
        }

        await using var context = new ApplicationDbContext(database.Options);
        await using var uow = new UnitOfWork(context);
        var payouts = new CreatorPayoutService(uow, new CreatorStatisticsService(uow, new RevenueStatisticsService(uow)),
            new AuditLogWriter(uow), new NoNotifications());

        var first = await payouts.CloseNowAsync(database.AdministratorId, Vn(11, 13, 2));
        var second = await payouts.CloseNowAsync(database.AdministratorId, Vn(11, 14, 2));

        Assert.Equal((Day(11, 11), Day(11, 12), 2), (first.PeriodStart, first.PeriodEnd, first.TotalValidReads));
        Assert.Equal((Day(11, 13), Day(11, 13), 1), (second.PeriodStart, second.PeriodEnd, second.TotalValidReads));
        var periods = await context.CreatorEarningPeriods.AsNoTracking().OrderBy(period => period.PeriodStart).ToListAsync();
        Assert.Equal([null, Vn(11, 13, 0), Vn(11, 14, 0)], periods.Select(period => period.ReadsCountedUntil));
        Assert.Equal(3, await context.CreatorBalanceEntries.Where(entry => entry.CreatorUserId == creatorId)
            .SumAsync(entry => entry.ValidReads));
    }

    [PostgresFact]
    public async Task CreatorPackRacingWebhookAndMarkPaid_GrantsOneAiAndOneSubmitLot()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        PaymentTransaction transaction;
        int creatorId;
        await using (var seed = new ApplicationDbContext(database.Options))
        {
            var creator = NewParent("pg_pack_creator");
            creator.Role = UserRole.ContentCreator;
            seed.Users.Add(creator);
            await seed.SaveChangesAsync();
            creatorId = creator.Id;
            transaction = new PaymentTransaction
            {
                PlanId = 5, PayerUserId = creatorId, TransactionCode = "SEPAYPACK000001", Amount = 99000,
                AiCredits = 6, SubmitCredits = 20, Status = PaymentStatus.Paid, PaidAt = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddMinutes(15)
            };
            seed.PaymentTransactions.Add(transaction);
            await seed.SaveChangesAsync();
        }

        await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            await using var context = new ApplicationDbContext(database.Options);
            await using var uow = new UnitOfWork(context);
            var plan = await context.SubscriptionPlans.SingleAsync(item => item.Id == 5);
            await NewSubscriptionService(uow).ApplyPaidTransactionAsync(transaction, plan, DateTime.UtcNow);
        }));

        await using var db = new ApplicationDbContext(database.Options);
        Assert.Equal(
            ["AI:CreatorPack:6", "Submit:CreatorPack:20"],
            (await db.CreditLots.Where(lot => lot.UserId == creatorId).OrderBy(lot => lot.CreditType).ToListAsync())
                .Select(lot => $"{lot.CreditType}:{lot.Source}:{lot.Remaining}"));
        await using var context2 = new ApplicationDbContext(database.Options);
        await using var uow2 = new UnitOfWork(context2);
        var quota = await new TokenQuotaService(uow2).GetCreatorQuotaAsync(creatorId);
        Assert.Equal((8, 25), (quota.AiCredits.TotalRemaining, quota.SubmitCredits.TotalRemaining));
    }

    [PostgresFact]
    public async Task CreatorMonthlyRacingWebhookAndMarkPaid_CreatesOneCycleAndTwoLots()
    {
        const int creatorMonthlyPlanId = 7;
        await using var database = await fixture.CreateDatabaseAsync();
        PaymentTransaction transaction;
        await using (var seed = new ApplicationDbContext(database.Options))
        {
            var creator = NewParent("pg_monthly_creator");
            creator.Role = UserRole.ContentCreator;
            seed.Users.Add(creator);
            await seed.SaveChangesAsync();
            transaction = new PaymentTransaction
            {
                PlanId = creatorMonthlyPlanId, PayerUserId = creator.Id, TransactionCode = "SEPAYMONTH00001", Amount = 129000,
                AiCredits = 3, SubmitCredits = 10, Status = PaymentStatus.Paid, PaidAt = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddMinutes(15)
            };
            seed.PaymentTransactions.Add(transaction);
            await seed.SaveChangesAsync();
        }

        await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            await using var context = new ApplicationDbContext(database.Options);
            await using var uow = new UnitOfWork(context);
            var plan = await context.SubscriptionPlans.SingleAsync(item => item.Id == creatorMonthlyPlanId);
            await NewSubscriptionService(uow).ApplyPaidTransactionAsync(transaction, plan, DateTime.UtcNow);
        }));

        await using var db = new ApplicationDbContext(database.Options);
        var cycle = await db.UserSubscriptions.SingleAsync();
        var lots = await db.CreditLots.OrderBy(lot => lot.CreditType).ToListAsync();
        Assert.Equal(["AI:Cycle:3", "Submit:Cycle:10"], lots.Select(lot => $"{lot.CreditType}:{lot.Source}:{lot.Remaining}"));
        Assert.All(lots, lot => Assert.Equal(cycle.EndAt, lot.ExpiresAt));
    }

    private static SubscriptionService NewSubscriptionService(UnitOfWork uow) =>
        new(uow, new TokenQuotaService(uow), new NoNotifications(), NullLogger<SubscriptionService>.Instance);

    private static UserAccount NewParent(string username) => new()
    {
        Username = username, Email = username + "@example.test", PasswordHash = "not-a-real-hash", FullName = username,
        Role = UserRole.User, Status = AccountStatus.Active
    };

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class NoNotifications : INotificationService
    {
        public Task<NotificationDto> CreateAsync(int recipientUserId, NotificationType type, string? payload, CancellationToken cancellationToken = default) =>
            Task.FromResult(new NotificationDto());
        public Task<NotificationDto> CreateStoredAsync(int recipientUserId, NotificationType type, string? payload, CancellationToken cancellationToken = default) =>
            Task.FromResult(new NotificationDto());
        public Task<List<NotificationDto>> ListAsync(int currentUserId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new List<NotificationDto>());
        public Task<List<NotificationDto>> ListAsync(int currentUserId, string? group, CancellationToken cancellationToken) =>
            Task.FromResult(new List<NotificationDto>());
        public Task<StoryPlatform.Application.Common.Models.PagedResult<NotificationDto>> ListPagedAsync(
            int currentUserId, string? group, bool unreadOnly, int pageIndex, int pageSize, CancellationToken cancellationToken = default) =>
            Task.FromResult(new StoryPlatform.Application.Common.Models.PagedResult<NotificationDto>([], 0, pageIndex, pageSize));
        public Task<int> GetUnreadCountAsync(int currentUserId, CancellationToken cancellationToken = default) => Task.FromResult(0);
        public Task MarkAsReadAsync(int notificationId, int currentUserId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task MarkAllAsReadAsync(int currentUserId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(int notificationId, int currentUserId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
