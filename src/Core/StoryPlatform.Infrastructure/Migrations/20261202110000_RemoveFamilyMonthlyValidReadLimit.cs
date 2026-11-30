using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RemoveFamilyMonthlyValidReadLimit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_plan_settings_valid_read_limits",
                table: "plan_settings");

            migrationBuilder.DropColumn(
                name: "ValidReadsPerFamilyPerMonth",
                table: "plan_settings");

            migrationBuilder.AddCheckConstraint(
                name: "CK_plan_settings_valid_read_limits",
                table: "plan_settings",
                sql: "\"ValidReadsPerStoryPerChildPerDay\" BETWEEN 1 AND 10 AND \"ValidReadsPerChildPerDay\" BETWEEN 1 AND 100");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_plan_settings_valid_read_limits",
                table: "plan_settings");

            migrationBuilder.AddColumn<int>(
                name: "ValidReadsPerFamilyPerMonth",
                table: "plan_settings",
                type: "integer",
                nullable: false,
                defaultValue: 60);

            migrationBuilder.AddCheckConstraint(
                name: "CK_plan_settings_valid_read_limits",
                table: "plan_settings",
                sql: "\"ValidReadsPerStoryPerChildPerDay\" BETWEEN 1 AND 10 AND \"ValidReadsPerChildPerDay\" BETWEEN 1 AND 100 AND \"ValidReadsPerFamilyPerMonth\" BETWEEN 1 AND 3000");
        }
    }
}
