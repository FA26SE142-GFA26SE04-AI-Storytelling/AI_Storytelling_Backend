using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddParentMonthlySubmitCredits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ParentMonthlySubmitCredits",
                table: "plan_settings",
                type: "integer",
                nullable: false,
                defaultValue: 2);

            migrationBuilder.UpdateData(
                table: "plan_settings",
                keyColumn: "Id",
                keyValue: 1,
                column: "ParentMonthlySubmitCredits",
                value: 2);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ParentMonthlySubmitCredits",
                table: "plan_settings");
        }
    }
}
