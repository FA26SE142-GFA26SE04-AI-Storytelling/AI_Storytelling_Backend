using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPartnerMaxViolationRemovalsToPlanSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_plan_settings_partner_criteria",
                table: "plan_settings");

            migrationBuilder.AddColumn<int>(
                name: "PartnerMaxViolationRemovals",
                table: "plan_settings",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddCheckConstraint(
                name: "CK_plan_settings_partner_criteria",
                table: "plan_settings",
                sql: "\"PartnerWindowDays\" BETWEEN 30 AND 365 AND \"PartnerMinPublishedStories\" BETWEEN 1 AND 1000 AND \"PartnerMinCompletionPercent\" BETWEEN 0 AND 100 AND \"PartnerMinValidReads\" BETWEEN 0 AND 1000000 AND \"PartnerMaxViolationRemovals\" BETWEEN 0 AND 50");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_plan_settings_partner_criteria",
                table: "plan_settings");

            migrationBuilder.DropColumn(
                name: "PartnerMaxViolationRemovals",
                table: "plan_settings");

            migrationBuilder.AddCheckConstraint(
                name: "CK_plan_settings_partner_criteria",
                table: "plan_settings",
                sql: "\"PartnerWindowDays\" BETWEEN 30 AND 365 AND \"PartnerMinPublishedStories\" BETWEEN 1 AND 1000 AND \"PartnerMinCompletionPercent\" BETWEEN 0 AND 100 AND \"PartnerMinValidReads\" BETWEEN 0 AND 1000000");
        }
    }
}
