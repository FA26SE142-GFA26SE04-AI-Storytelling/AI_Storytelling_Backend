using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ApplyCreativePlanLibraryLimitAndFund : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE subscription_plans
                SET "WeeklyNewLibraryStories" = 100
                WHERE "PlanType" = 'Creative' AND "WeeklyNewLibraryStories" IS NULL;
                """);
            migrationBuilder.Sql("""
                UPDATE plan_settings
                SET "CreativeFundPercent" = 20
                WHERE "Id" = 1 AND "CreativeFundPercent" = 10;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE subscription_plans
                SET "WeeklyNewLibraryStories" = NULL
                WHERE "PlanType" = 'Creative' AND "WeeklyNewLibraryStories" = 100;
                """);
            migrationBuilder.Sql("""
                UPDATE plan_settings
                SET "CreativeFundPercent" = 10
                WHERE "Id" = 1 AND "CreativeFundPercent" = 20;
                """);
        }
    }
}
