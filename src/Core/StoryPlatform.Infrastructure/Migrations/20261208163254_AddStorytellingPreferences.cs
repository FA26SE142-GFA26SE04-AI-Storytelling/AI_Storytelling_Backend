using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddStorytellingPreferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "StorytellingSettings",
                table: "safety_policies",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StorytellingPreferences",
                table: "child_profiles",
                type: "jsonb",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "StorytellingSettings",
                table: "safety_policies");

            migrationBuilder.DropColumn(
                name: "StorytellingPreferences",
                table: "child_profiles");
        }
    }
}
