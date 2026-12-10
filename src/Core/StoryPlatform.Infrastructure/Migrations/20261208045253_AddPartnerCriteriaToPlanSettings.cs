using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPartnerCriteriaToPlanSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PartnerMinCompletionPercent",
                table: "plan_settings",
                type: "integer",
                nullable: false,
                defaultValue: 60);

            migrationBuilder.AddColumn<int>(
                name: "PartnerMinPublishedStories",
                table: "plan_settings",
                type: "integer",
                nullable: false,
                defaultValue: 10);

            migrationBuilder.AddColumn<int>(
                name: "PartnerMinValidReads",
                table: "plan_settings",
                type: "integer",
                nullable: false,
                defaultValue: 600);

            migrationBuilder.AddColumn<int>(
                name: "PartnerWindowDays",
                table: "plan_settings",
                type: "integer",
                nullable: false,
                defaultValue: 90);

            migrationBuilder.UpdateData(
                table: "plan_settings",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "PartnerMinCompletionPercent", "PartnerMinPublishedStories", "PartnerMinValidReads", "PartnerWindowDays" },
                values: new object[] { 60, 10, 600, 90 });

            migrationBuilder.AddCheckConstraint(
                name: "CK_plan_settings_partner_criteria",
                table: "plan_settings",
                sql: "\"PartnerWindowDays\" BETWEEN 30 AND 365 AND \"PartnerMinPublishedStories\" BETWEEN 1 AND 1000 AND \"PartnerMinCompletionPercent\" BETWEEN 0 AND 100 AND \"PartnerMinValidReads\" BETWEEN 0 AND 1000000");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_plan_settings_partner_criteria",
                table: "plan_settings");

            migrationBuilder.DropColumn(
                name: "PartnerMinCompletionPercent",
                table: "plan_settings");

            migrationBuilder.DropColumn(
                name: "PartnerMinPublishedStories",
                table: "plan_settings");

            migrationBuilder.DropColumn(
                name: "PartnerMinValidReads",
                table: "plan_settings");

            migrationBuilder.DropColumn(
                name: "PartnerWindowDays",
                table: "plan_settings");
        }
    }
}
