using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddMediaAssetFindingRegeneration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ModerationFindingId",
                table: "media_assets",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RegenerationFeedback",
                table: "media_assets",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_media_assets_ModerationFindingId",
                table: "media_assets",
                column: "ModerationFindingId",
                filter: "\"ModerationFindingId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_media_assets_ModerationFindingId",
                table: "media_assets");

            migrationBuilder.DropColumn(
                name: "ModerationFindingId",
                table: "media_assets");

            migrationBuilder.DropColumn(
                name: "RegenerationFeedback",
                table: "media_assets");
        }
    }
}
