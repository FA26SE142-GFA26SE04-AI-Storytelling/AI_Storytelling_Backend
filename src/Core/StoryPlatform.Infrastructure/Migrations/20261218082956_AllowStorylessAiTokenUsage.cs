using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AllowStorylessAiTokenUsage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_story_ai_token_usages_stories_StoryId",
                table: "story_ai_token_usages");

            migrationBuilder.AlterColumn<int>(
                name: "StoryId",
                table: "story_ai_token_usages",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AddForeignKey(
                name: "FK_story_ai_token_usages_stories_StoryId",
                table: "story_ai_token_usages",
                column: "StoryId",
                principalTable: "stories",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_story_ai_token_usages_stories_StoryId",
                table: "story_ai_token_usages");

            // Rollback làm mất các dòng token không gắn truyện: cột phải quay lại NOT NULL và không có truyện nào để gán.
            migrationBuilder.Sql("DELETE FROM story_ai_token_usages WHERE \"StoryId\" IS NULL;");

            migrationBuilder.AlterColumn<int>(
                name: "StoryId",
                table: "story_ai_token_usages",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);

            migrationBuilder.AddForeignKey(
                name: "FK_story_ai_token_usages_stories_StoryId",
                table: "story_ai_token_usages",
                column: "StoryId",
                principalTable: "stories",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
