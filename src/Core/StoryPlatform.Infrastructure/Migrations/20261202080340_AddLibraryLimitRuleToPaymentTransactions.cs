using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddLibraryLimitRuleToPaymentTransactions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "LibraryLimitRule",
                table: "payment_transactions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.Sql("""
                UPDATE subscription_plans
                SET "WeeklyNewLibraryStories" = 60
                WHERE "PlanType" = 'Reading' AND "WeeklyNewLibraryStories" = 24;
                """);
            migrationBuilder.Sql("""
                UPDATE plan_settings
                SET "FreeWeeklyNewLibraryStories" = 7
                WHERE "Id" = 1 AND "FreeWeeklyNewLibraryStories" = 3;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LibraryLimitRule",
                table: "payment_transactions");

            migrationBuilder.Sql("""
                UPDATE subscription_plans
                SET "WeeklyNewLibraryStories" = 24
                WHERE "PlanType" = 'Reading' AND "WeeklyNewLibraryStories" = 60;
                """);
            migrationBuilder.Sql("""
                UPDATE plan_settings
                SET "FreeWeeklyNewLibraryStories" = 3
                WHERE "Id" = 1 AND "FreeWeeklyNewLibraryStories" = 7;
                """);
        }
    }
}
