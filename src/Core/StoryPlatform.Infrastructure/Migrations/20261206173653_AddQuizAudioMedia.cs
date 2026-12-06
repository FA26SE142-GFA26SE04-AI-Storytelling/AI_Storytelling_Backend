using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddQuizAudioMedia : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "QuizItemId",
                table: "media_assets",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_media_assets_QuizItemId",
                table: "media_assets",
                column: "QuizItemId",
                filter: "\"QuizItemId\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_media_assets_quiz_item_required_for_quiz_audio",
                table: "media_assets",
                sql: "\"Type\" <> 'QuizAudio' OR \"QuizItemId\" IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_media_assets_quiz_items_QuizItemId",
                table: "media_assets",
                column: "QuizItemId",
                principalTable: "quiz_items",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_media_assets_quiz_items_QuizItemId",
                table: "media_assets");

            migrationBuilder.DropIndex(
                name: "IX_media_assets_QuizItemId",
                table: "media_assets");

            migrationBuilder.DropCheckConstraint(
                name: "CK_media_assets_quiz_item_required_for_quiz_audio",
                table: "media_assets");

            migrationBuilder.DropColumn(
                name: "QuizItemId",
                table: "media_assets");
        }
    }
}
