using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddChildRoadmapEnrollments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "EnrollmentId",
                table: "child_roadmap_items",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FocusInteractionType",
                table: "child_roadmap_items",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Phase",
                table: "child_roadmap_items",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "child_roadmap_enrollments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ChildProfileId = table.Column<int>(type: "integer", nullable: false),
                    ReadingRoadmapId = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "NotStarted"),
                    EnrolledByUserId = table.Column<int>(type: "integer", nullable: false),
                    EnrolledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CancelledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CancelledByUserId = table.Column<int>(type: "integer", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_child_roadmap_enrollments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_child_roadmap_enrollments_child_profiles_ChildProfileId",
                        column: x => x.ChildProfileId,
                        principalTable: "child_profiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_child_roadmap_enrollments_reading_roadmaps_ReadingRoadmapId",
                        column: x => x.ReadingRoadmapId,
                        principalTable: "reading_roadmaps",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_child_roadmap_enrollments_user_accounts_CancelledByUserId",
                        column: x => x.CancelledByUserId,
                        principalTable: "user_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_child_roadmap_enrollments_user_accounts_EnrolledByUserId",
                        column: x => x.EnrolledByUserId,
                        principalTable: "user_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_child_roadmap_items_EnrollmentId",
                table: "child_roadmap_items",
                column: "EnrollmentId");

            migrationBuilder.CreateIndex(
                name: "IX_child_roadmap_enrollments_CancelledByUserId",
                table: "child_roadmap_enrollments",
                column: "CancelledByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_child_roadmap_enrollments_ChildProfileId_ReadingRoadmapId",
                table: "child_roadmap_enrollments",
                columns: new[] { "ChildProfileId", "ReadingRoadmapId" },
                unique: true,
                filter: "\"Status\" IN ('NotStarted', 'InProgress') AND NOT \"IsDeleted\"");

            migrationBuilder.CreateIndex(
                name: "IX_child_roadmap_enrollments_ChildProfileId_Status",
                table: "child_roadmap_enrollments",
                columns: new[] { "ChildProfileId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_child_roadmap_enrollments_EnrolledByUserId",
                table: "child_roadmap_enrollments",
                column: "EnrolledByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_child_roadmap_enrollments_ReadingRoadmapId",
                table: "child_roadmap_enrollments",
                column: "ReadingRoadmapId");

            migrationBuilder.AddForeignKey(
                name: "FK_child_roadmap_items_child_roadmap_enrollments_EnrollmentId",
                table: "child_roadmap_items",
                column: "EnrollmentId",
                principalTable: "child_roadmap_enrollments",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Gom các truyện đã chép từ bộ mẫu thành một đăng ký cho mỗi cặp bé và bộ.
            migrationBuilder.Sql(@"
INSERT INTO child_roadmap_enrollments
    (""ChildProfileId"", ""ReadingRoadmapId"", ""Status"", ""EnrolledByUserId"", ""EnrolledAt"", ""StartedAt"",
     ""CompletedAt"", ""CancelledAt"", ""CreatedAt"", ""IsDeleted"")
SELECT g.""ChildProfileId"", g.""SourceReadingRoadmapId"",
       CASE
           WHEN g.live > 0 AND (g.opened > 0 OR g.done > 0) THEN 'InProgress'
           WHEN g.live > 0 THEN 'NotStarted'
           WHEN g.done > 0 THEN 'Completed'
           ELSE 'Cancelled'
       END,
       g.enrolled_by, g.enrolled_at,
       CASE WHEN g.opened > 0 OR g.done > 0 THEN COALESCE(g.started_at, g.enrolled_at) END,
       CASE WHEN g.live = 0 AND g.done > 0 THEN COALESCE(g.completed_at, g.enrolled_at) END,
       CASE WHEN g.live = 0 AND g.done = 0 THEN COALESCE(g.ended_at, g.enrolled_at) END,
       g.enrolled_at, false
FROM (
    SELECT i.""ChildProfileId"", i.""SourceReadingRoadmapId"",
           COUNT(*) FILTER (WHERE i.""Status"" IN ('Waiting', 'Open')) AS live,
           COUNT(*) FILTER (WHERE i.""Status"" = 'Open') AS opened,
           COUNT(*) FILTER (WHERE i.""Status"" = 'Completed') AS done,
           (ARRAY_AGG(i.""AddedByUserId"" ORDER BY i.""CreatedAt"", i.""Id""))[1] AS enrolled_by,
           MIN(i.""CreatedAt"") AS enrolled_at,
           MIN(i.""OpenedAt"") AS started_at,
           MAX(i.""CompletedAt"") AS completed_at,
           MAX(COALESCE(i.""RemovedAt"", i.""SkippedAt"")) AS ended_at
    FROM child_roadmap_items i
    WHERE i.""SourceReadingRoadmapId"" IS NOT NULL AND NOT i.""IsDeleted""
    GROUP BY i.""ChildProfileId"", i.""SourceReadingRoadmapId""
) g;

UPDATE child_roadmap_items i
SET ""EnrollmentId"" = e.""Id""
FROM child_roadmap_enrollments e
WHERE i.""SourceReadingRoadmapId"" = e.""ReadingRoadmapId""
  AND i.""ChildProfileId"" = e.""ChildProfileId""
  AND NOT i.""IsDeleted""
  AND i.""EnrollmentId"" IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_child_roadmap_items_child_roadmap_enrollments_EnrollmentId",
                table: "child_roadmap_items");

            migrationBuilder.DropTable(
                name: "child_roadmap_enrollments");

            migrationBuilder.DropIndex(
                name: "IX_child_roadmap_items_EnrollmentId",
                table: "child_roadmap_items");

            migrationBuilder.DropColumn(
                name: "EnrollmentId",
                table: "child_roadmap_items");

            migrationBuilder.DropColumn(
                name: "FocusInteractionType",
                table: "child_roadmap_items");

            migrationBuilder.DropColumn(
                name: "Phase",
                table: "child_roadmap_items");
        }
    }
}
