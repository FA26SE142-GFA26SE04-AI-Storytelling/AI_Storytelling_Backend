using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddBadgeDefinitions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "badge_definitions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    HowToEarn = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    IconUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CriteriaType = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Threshold = table.Column<int>(type: "integer", nullable: false),
                    DisplayOrder = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    CreatedByUserId = table.Column<int>(type: "integer", nullable: true),
                    UpdatedByUserId = table.Column<int>(type: "integer", nullable: true),
                    SubmittedByUserId = table.Column<int>(type: "integer", nullable: true),
                    SubmittedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReviewedByUserId = table.Column<int>(type: "integer", nullable: true),
                    ReviewedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RejectionReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    RetiredAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_badge_definitions", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_badge_definitions_Code",
                table: "badge_definitions",
                column: "Code",
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_badge_definitions_Status_CriteriaType",
                table: "badge_definitions",
                columns: new[] { "Status", "CriteriaType" });

            migrationBuilder.Sql("""
                INSERT INTO badge_definitions ("Code", "Name", "Description", "HowToEarn", "CriteriaType", "Threshold", "DisplayOrder", "Status", "CreatedAt", "IsDeleted")
                SELECT v.code, v.name, v.description, v.how, v.criteria, v.threshold, v.display_order, 'Active', NOW(), false
                FROM (VALUES
                    ('FIRST_STORY_COMPLETED', 'Truyện đầu tiên', 'Bé đã đọc xong truyện đầu tiên!', 'Đọc xong 1 truyện nhé!', 'StoriesCompleted', 1, 1),
                    ('BOOKWORM', 'Mọt sách', 'Bé đã đọc xong 5 truyện khác nhau!', 'Đọc xong 5 truyện khác nhau nhé!', 'StoriesCompleted', 5, 2),
                    ('STREAK_3_DAYS', 'Đọc 3 ngày liền', 'Bé đã đọc truyện 3 ngày liên tiếp!', 'Đọc truyện 3 ngày liên tiếp nhé!', 'StreakDays', 3, 3),
                    ('STREAK_7_DAYS', 'Đọc 7 ngày liền', 'Bé đã đọc truyện 7 ngày liên tiếp!', 'Đọc truyện 7 ngày liên tiếp nhé!', 'StreakDays', 7, 4),
                    ('QUIZ_CHAMPION', 'Nhà vô địch câu hỏi', 'Bé trả lời khớp hết các câu hỏi của một truyện!', 'Trả lời đúng hết câu hỏi của một truyện nhé!', 'QuizPerfectRun', 1, 5),
                    ('WORD_COLLECTOR_50', 'Nhà sưu tầm từ', 'Bé đã lưu 50 từ vào Sổ tay!', 'Lưu 50 từ vào Sổ tay nhé!', 'WordsCollected', 50, 6),
                    ('ROADMAP_FINISHER', 'Về đích lộ trình', 'Bé đã đọc hết các truyện bố mẹ chọn!', 'Đọc hết các truyện bố mẹ chọn nhé!', 'RoadmapFinished', 1, 7)
                ) AS v(code, name, description, how, criteria, threshold, display_order)
                WHERE NOT EXISTS (SELECT 1 FROM badge_definitions d WHERE d."Code" = v.code AND d."IsDeleted" = false);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "badge_definitions");
        }
    }
}
