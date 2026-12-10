using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RoadmapMultiCategories : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "reading_roadmap_categories",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ReadingRoadmapId = table.Column<int>(type: "integer", nullable: false),
                    ContentCategoryId = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_reading_roadmap_categories", x => x.Id);
                    table.ForeignKey(
                        name: "FK_reading_roadmap_categories_content_categories_ContentCatego~",
                        column: x => x.ContentCategoryId,
                        principalTable: "content_categories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_reading_roadmap_categories_reading_roadmaps_ReadingRoadmapId",
                        column: x => x.ReadingRoadmapId,
                        principalTable: "reading_roadmaps",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_reading_roadmap_categories_ContentCategoryId",
                table: "reading_roadmap_categories",
                column: "ContentCategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_reading_roadmap_categories_ReadingRoadmapId_ContentCategory~",
                table: "reading_roadmap_categories",
                columns: new[] { "ReadingRoadmapId", "ContentCategoryId" },
                unique: true);

            // Giữ chủ đề cũ: mỗi bộ có một dòng nối trỏ tới MainCategoryId trước khi bỏ cột.
            migrationBuilder.Sql(@"
                INSERT INTO reading_roadmap_categories (""ReadingRoadmapId"", ""ContentCategoryId"", ""CreatedAt"", ""IsDeleted"")
                SELECT ""Id"", ""MainCategoryId"", now(), FALSE FROM reading_roadmaps;");

            migrationBuilder.DropForeignKey(
                name: "FK_reading_roadmaps_content_categories_MainCategoryId",
                table: "reading_roadmaps");

            migrationBuilder.DropIndex(
                name: "IX_reading_roadmaps_MainCategoryId",
                table: "reading_roadmaps");

            migrationBuilder.DropColumn(
                name: "MainCategoryId",
                table: "reading_roadmaps");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MainCategoryId",
                table: "reading_roadmaps",
                type: "integer",
                nullable: true);

            // Khôi phục chủ đề đầu tiên của mỗi bộ; các chủ đề còn lại bị bỏ khi quay lại thiết kế cũ.
            migrationBuilder.Sql(@"
                UPDATE reading_roadmaps r SET ""MainCategoryId"" = (
                    SELECT c.""ContentCategoryId"" FROM reading_roadmap_categories c
                    WHERE c.""ReadingRoadmapId"" = r.""Id"" ORDER BY c.""Id"" LIMIT 1);");

            migrationBuilder.DropTable(
                name: "reading_roadmap_categories");

            migrationBuilder.AlterColumn<int>(
                name: "MainCategoryId",
                table: "reading_roadmaps",
                type: "integer",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_reading_roadmaps_MainCategoryId",
                table: "reading_roadmaps",
                column: "MainCategoryId");

            migrationBuilder.AddForeignKey(
                name: "FK_reading_roadmaps_content_categories_MainCategoryId",
                table: "reading_roadmaps",
                column: "MainCategoryId",
                principalTable: "content_categories",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
