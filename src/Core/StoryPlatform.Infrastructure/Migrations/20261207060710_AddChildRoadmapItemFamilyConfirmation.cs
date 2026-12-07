using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddChildRoadmapItemFamilyConfirmation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "FamilyConfirmationId",
                table: "child_roadmap_items",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_child_roadmap_items_FamilyConfirmationId",
                table: "child_roadmap_items",
                column: "FamilyConfirmationId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_child_roadmap_items_FamilyConfirmationId",
                table: "child_roadmap_items");

            migrationBuilder.DropColumn(
                name: "FamilyConfirmationId",
                table: "child_roadmap_items");
        }
    }
}
