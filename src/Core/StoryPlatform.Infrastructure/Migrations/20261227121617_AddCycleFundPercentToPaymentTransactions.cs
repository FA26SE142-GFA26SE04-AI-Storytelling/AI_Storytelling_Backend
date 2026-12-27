using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddCycleFundPercentToPaymentTransactions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CycleFundPercent",
                table: "payment_transactions",
                type: "integer",
                nullable: true);

            // Giao dịch cũ nhận tỷ lệ đang cấu hình, đúng bằng số hệ thống đang dùng nên quỹ không đổi khi triển khai.
            migrationBuilder.Sql("""
                UPDATE payment_transactions t
                SET "CycleFundPercent" = CASE p."PlanType"
                        WHEN 'Reading' THEN s."ReadingFundPercent"
                        ELSE s."CreativeFundPercent" END
                FROM subscription_plans p, plan_settings s
                WHERE t."PlanId" = p."Id" AND s."Id" = 1
                  AND p."PlanType" IN ('Reading', 'Creative')
                  AND t."CycleFundPercent" IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CycleFundPercent",
                table: "payment_transactions");
        }
    }
}
