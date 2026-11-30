using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRoadmapSkills : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_reading_roadmaps_AgeBand_MainCategoryId",
                table: "reading_roadmaps");

            migrationBuilder.AddColumn<string>(
                name: "Domain",
                table: "reading_roadmaps",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OutcomeGoal",
                table: "reading_roadmaps",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TargetAge",
                table: "reading_roadmaps",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FocusInteractionType",
                table: "reading_roadmap_items",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Phase",
                table: "reading_roadmap_items",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "reading_roadmap_skills",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ReadingRoadmapId = table.Column<int>(type: "integer", nullable: false),
                    SkillCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_reading_roadmap_skills", x => x.Id);
                    table.ForeignKey(
                        name: "FK_reading_roadmap_skills_reading_roadmaps_ReadingRoadmapId",
                        column: x => x.ReadingRoadmapId,
                        principalTable: "reading_roadmaps",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_reading_roadmap_skills_ReadingRoadmapId_SkillCode",
                table: "reading_roadmap_skills",
                columns: new[] { "ReadingRoadmapId", "SkillCode" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "reading_roadmap_skills");

            migrationBuilder.DropColumn(
                name: "Domain",
                table: "reading_roadmaps");

            migrationBuilder.DropColumn(
                name: "OutcomeGoal",
                table: "reading_roadmaps");

            migrationBuilder.DropColumn(
                name: "TargetAge",
                table: "reading_roadmaps");

            migrationBuilder.DropColumn(
                name: "FocusInteractionType",
                table: "reading_roadmap_items");

            migrationBuilder.DropColumn(
                name: "Phase",
                table: "reading_roadmap_items");

            // Tạo lại unique (AgeBand, MainCategoryId) sẽ thất bại nếu đã có hai bộ Published cùng cặp.
            migrationBuilder.CreateIndex(
                name: "IX_reading_roadmaps_AgeBand_MainCategoryId",
                table: "reading_roadmaps",
                columns: new[] { "AgeBand", "MainCategoryId" },
                unique: true,
                filter: "\"Status\" = 'Published' AND NOT \"IsDeleted\"");
        }
    }
}
