using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAddOnFundPercentToPlanSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AddOnFundPercent",
                table: "plan_settings",
                type: "integer",
                nullable: false,
                defaultValue: 30);

            // Gói bổ sung có lượt đọc trước đây theo tỷ lệ Gói Đọc, nên lấy đúng số đó để quỹ không đổi khi triển khai.
            migrationBuilder.Sql("""UPDATE plan_settings SET "AddOnFundPercent" = "ReadingFundPercent";""");

            migrationBuilder.AddCheckConstraint(
                name: "CK_plan_settings_add_on_fund_percent",
                table: "plan_settings",
                sql: "\"AddOnFundPercent\" BETWEEN 0 AND 100");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_plan_settings_add_on_fund_percent",
                table: "plan_settings");

            migrationBuilder.DropColumn(
                name: "AddOnFundPercent",
                table: "plan_settings");
        }
    }
}
