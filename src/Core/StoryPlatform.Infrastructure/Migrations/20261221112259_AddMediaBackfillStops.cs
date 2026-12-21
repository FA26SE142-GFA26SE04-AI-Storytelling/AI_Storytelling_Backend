using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddMediaBackfillStops : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "WordTimingUnavailable",
                table: "media_assets",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "HotspotMissAssetId",
                table: "listening_interactions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "HotspotMisses",
                table: "listening_interactions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "HotspotMissAssetId",
                table: "listening_interaction_options",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "HotspotMisses",
                table: "listening_interaction_options",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddCheckConstraint(
                name: "CK_listening_interactions_hotspot_misses",
                table: "listening_interactions",
                sql: "\"HotspotMisses\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_listening_interaction_options_hotspot_misses",
                table: "listening_interaction_options",
                sql: "\"HotspotMisses\" >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_listening_interactions_hotspot_misses",
                table: "listening_interactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_listening_interaction_options_hotspot_misses",
                table: "listening_interaction_options");

            migrationBuilder.DropColumn(
                name: "WordTimingUnavailable",
                table: "media_assets");

            migrationBuilder.DropColumn(
                name: "HotspotMissAssetId",
                table: "listening_interactions");

            migrationBuilder.DropColumn(
                name: "HotspotMisses",
                table: "listening_interactions");

            migrationBuilder.DropColumn(
                name: "HotspotMissAssetId",
                table: "listening_interaction_options");

            migrationBuilder.DropColumn(
                name: "HotspotMisses",
                table: "listening_interaction_options");
        }
    }
}
