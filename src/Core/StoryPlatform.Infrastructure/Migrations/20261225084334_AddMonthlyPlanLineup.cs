using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddMonthlyPlanLineup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AddOnFundPercent",
                table: "payment_transactions",
                type: "integer",
                nullable: true);

            // Chỉ đổi giá trị mặc định cũ; mức Admin đã tự chỉnh được giữ nguyên.
            migrationBuilder.Sql("""
                UPDATE subscription_plans SET "PriceVnd" = 129000, "AiCredits" = 3, "UpdatedAt" = NOW()
                WHERE "Id" = 3 AND "PlanType" = 'Creative' AND "PriceVnd" = 99000 AND "AiCredits" = 4;
                """);
            migrationBuilder.Sql("""
                UPDATE subscription_plans SET "PriceVnd" = 39000, "AiCredits" = 1, "UpdatedAt" = NOW()
                WHERE "Id" = 4 AND "PlanType" = 'AddOn' AND "PriceVnd" = 29000 AND "AiCredits" = 2;
                """);
            migrationBuilder.Sql("""
                UPDATE subscription_plans SET "Name" = 'Thêm truyện AI', "UpdatedAt" = NOW()
                WHERE "Id" = 4 AND "PlanType" = 'AddOn' AND "Name" = 'Gói bổ sung'
                  AND NOT EXISTS (SELECT 1 FROM subscription_plans WHERE NOT "IsDeleted" AND LOWER("Name") = LOWER('Thêm truyện AI'));
                """);

            // Gói Creator mua một lần ngừng bán. Đổi tên trước khi chèn gói tháng cùng tên.
            migrationBuilder.Sql("""
                UPDATE subscription_plans SET "Name" = 'Gói Creator (mua một lần)', "UpdatedAt" = NOW()
                WHERE "Id" = 5 AND "PlanType" = 'CreatorPack' AND "Name" = 'Gói Creator';
                """);
            migrationBuilder.Sql("""
                UPDATE subscription_plans SET "IsActive" = FALSE, "UpdatedAt" = NOW()
                WHERE "PlanType" = 'CreatorPack' AND "IsActive";
                """);

            // Id lấy từ sequence vì Admin có thể đã tạo gói; bỏ qua tên đã có.
            migrationBuilder.Sql("""
                SELECT setval(pg_get_serial_sequence('subscription_plans', 'Id'), (SELECT MAX("Id") FROM subscription_plans));
                """);
            migrationBuilder.Sql("""
                INSERT INTO subscription_plans ("Name", "PlanType", "Audience", "PriceVnd", "AiCredits", "SubmitCredits", "IsActive",
                    "MaxChildProfiles", "WeeklyNewLibraryStories", "CanCopyRoadmapTemplates", "ReadAloudPerMonth", "WritingAssistPerDay",
                    "AddOnChildProfiles", "AddOnLibraryStories", "AddOnWritingAssistPerDay", "CreatedAt", "IsDeleted")
                SELECT v.name, v.type, v.audience, v.price, v.ai, v.submit, TRUE,
                    v.profiles, v.library, v.copy_roadmap, v.read_aloud, v.assist, 0, v.add_library, 0, NOW(), FALSE
                FROM (VALUES
                    (1, 'Gói Đọc Gia đình', 'Reading', 'User', 89000, 0, 0, 6, 120, TRUE, 60, 5, 0),
                    (2, 'Gói Creator', 'CreatorMonthly', 'Creator', 129000, 3, 10, 0, NULL, FALSE, NULL, 0, 0),
                    (3, 'Gói Gửi duyệt', 'CreatorMonthly', 'Creator', 49000, 0, 20, 0, NULL, FALSE, NULL, 0, 0),
                    (4, 'Thêm lượt đọc', 'AddOn', 'User', 19000, 0, 0, 0, NULL, FALSE, NULL, 0, 20),
                    (5, 'Thêm lượt AI', 'AddOn', 'Creator', 39000, 1, 0, 0, NULL, FALSE, NULL, 0, 0),
                    (6, 'Thêm lượt gửi duyệt', 'AddOn', 'Creator', 19000, 0, 5, 0, NULL, FALSE, NULL, 0, 0)
                ) AS v(ord, name, type, audience, price, ai, submit, profiles, library, copy_roadmap, read_aloud, assist, add_library)
                WHERE NOT EXISTS (SELECT 1 FROM subscription_plans p WHERE NOT p."IsDeleted" AND LOWER(p."Name") = LOWER(v.name))
                ORDER BY v.ord;
                """);

            // Mức miễn phí hằng tháng của Creator.
            migrationBuilder.Sql("""
                UPDATE plan_settings SET "CreatorMonthlyAiCredits" = 1 WHERE "Id" = 1 AND "CreatorMonthlyAiCredits" = 2;
                """);
            migrationBuilder.Sql("""
                UPDATE plan_settings SET "PartnerMonthlyAiCredits" = 3 WHERE "Id" = 1 AND "PartnerMonthlyAiCredits" = 6;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Gói mới chưa bán lần nào thì xóa; đã bán thì ngừng bán để giữ lịch sử.
            migrationBuilder.Sql("""
                DELETE FROM subscription_plans p USING (VALUES
                    ('Gói Đọc Gia đình', 'Reading', 'User', 89000),
                    ('Gói Creator', 'CreatorMonthly', 'Creator', 129000),
                    ('Gói Gửi duyệt', 'CreatorMonthly', 'Creator', 49000),
                    ('Thêm lượt đọc', 'AddOn', 'User', 19000),
                    ('Thêm lượt AI', 'AddOn', 'Creator', 39000),
                    ('Thêm lượt gửi duyệt', 'AddOn', 'Creator', 19000)
                ) AS v(name, type, audience, price)
                WHERE p."Name" = v.name AND p."PlanType" = v.type AND p."Audience" = v.audience AND p."PriceVnd" = v.price
                  AND NOT EXISTS (SELECT 1 FROM payment_transactions t WHERE t."PlanId" = p."Id")
                  AND NOT EXISTS (SELECT 1 FROM user_subscriptions s WHERE s."PlanId" = p."Id");
                """);
            migrationBuilder.Sql("""
                UPDATE subscription_plans p SET "IsActive" = FALSE, "UpdatedAt" = NOW() FROM (VALUES
                    ('Gói Đọc Gia đình', 'Reading', 'User', 89000),
                    ('Gói Creator', 'CreatorMonthly', 'Creator', 129000),
                    ('Gói Gửi duyệt', 'CreatorMonthly', 'Creator', 49000),
                    ('Thêm lượt đọc', 'AddOn', 'User', 19000),
                    ('Thêm lượt AI', 'AddOn', 'Creator', 39000),
                    ('Thêm lượt gửi duyệt', 'AddOn', 'Creator', 19000)
                ) AS v(name, type, audience, price)
                WHERE p."Name" = v.name AND p."PlanType" = v.type AND p."Audience" = v.audience;
                """);
            migrationBuilder.Sql("""
                UPDATE subscription_plans SET "IsActive" = FALSE, "UpdatedAt" = NOW()
                WHERE "PlanType" = 'AddOn' AND "Audience" = 'Creator' AND "IsActive";
                """);

            // Bản cũ không đọc được loại CreatorMonthly nên mọi gói loại này chuyển về CreatorPack đã ngừng bán.
            migrationBuilder.Sql("""
                UPDATE subscription_plans SET "Name" = LEFT("Name", 80) || ' (gói tháng)', "PlanType" = 'CreatorPack', "IsActive" = FALSE, "UpdatedAt" = NOW()
                WHERE "PlanType" = 'CreatorMonthly';
                """);

            migrationBuilder.Sql("""
                UPDATE subscription_plans SET "Name" = 'Gói Creator', "IsActive" = TRUE, "UpdatedAt" = NOW()
                WHERE "Id" = 5 AND "PlanType" = 'CreatorPack' AND "Name" = 'Gói Creator (mua một lần)';
                """);
            migrationBuilder.Sql("""
                UPDATE subscription_plans SET "Name" = 'Gói bổ sung', "UpdatedAt" = NOW()
                WHERE "Id" = 4 AND "PlanType" = 'AddOn' AND "Name" = 'Thêm truyện AI';
                """);
            migrationBuilder.Sql("""
                UPDATE subscription_plans SET "PriceVnd" = 29000, "AiCredits" = 2, "UpdatedAt" = NOW()
                WHERE "Id" = 4 AND "PlanType" = 'AddOn' AND "PriceVnd" = 39000 AND "AiCredits" = 1;
                """);
            migrationBuilder.Sql("""
                UPDATE subscription_plans SET "PriceVnd" = 99000, "AiCredits" = 4, "UpdatedAt" = NOW()
                WHERE "Id" = 3 AND "PlanType" = 'Creative' AND "PriceVnd" = 129000 AND "AiCredits" = 3;
                """);
            migrationBuilder.Sql("""
                UPDATE plan_settings SET "CreatorMonthlyAiCredits" = 2 WHERE "Id" = 1 AND "CreatorMonthlyAiCredits" = 1;
                """);
            migrationBuilder.Sql("""
                UPDATE plan_settings SET "PartnerMonthlyAiCredits" = 6 WHERE "Id" = 1 AND "PartnerMonthlyAiCredits" = 3;
                """);

            migrationBuilder.DropColumn(
                name: "AddOnFundPercent",
                table: "payment_transactions");
        }
    }
}
