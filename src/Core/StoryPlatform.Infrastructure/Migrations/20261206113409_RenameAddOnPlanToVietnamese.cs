using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RenameAddOnPlanToVietnamese : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Chi doi ten khi goi van mang ten mac dinh, khong de ten admin da tu sua.
            migrationBuilder.Sql(
                """
                UPDATE subscription_plans SET "Name" = 'Gói bổ sung'
                WHERE "Id" = 4 AND "Name" = 'Add-on';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                UPDATE subscription_plans SET "Name" = 'Add-on'
                WHERE "Id" = 4 AND "Name" = 'Gói bổ sung';
                """);
        }
    }
}
