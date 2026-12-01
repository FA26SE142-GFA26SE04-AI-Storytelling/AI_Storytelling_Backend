using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddStoryTargetAge : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "TargetAge",
                table: "stories",
                type: "integer",
                nullable: true);

            // Truyện đã có tuổi nghe cụ thể thì dùng luôn làm tuổi đích; các truyện còn lại để null và so theo nhóm tuổi.
            migrationBuilder.Sql("UPDATE stories SET \"TargetAge\" = \"ListeningTargetAge\" WHERE \"ListeningTargetAge\" IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TargetAge",
                table: "stories");
        }
    }
}
