using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddGenerationFailureSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FailureCategories",
                table: "story_generation_jobs",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FailureSource",
                table: "story_generation_jobs",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ExcludedFromBudget",
                table: "story_ai_token_usages",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FailureCategories",
                table: "story_generation_jobs");

            migrationBuilder.DropColumn(
                name: "FailureSource",
                table: "story_generation_jobs");

            migrationBuilder.DropColumn(
                name: "ExcludedFromBudget",
                table: "story_ai_token_usages");
        }
    }
}
