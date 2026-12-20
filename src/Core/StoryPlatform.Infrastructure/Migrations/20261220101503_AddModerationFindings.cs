using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddModerationFindings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "moderation_findings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ModerationItemId = table.Column<int>(type: "integer", nullable: false),
                    StoryId = table.Column<int>(type: "integer", nullable: false),
                    StoryVersionId = table.Column<int>(type: "integer", nullable: false),
                    PreviousFindingId = table.Column<int>(type: "integer", nullable: true),
                    PartType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    PartId = table.Column<int>(type: "integer", nullable: true),
                    SceneIndex = table.Column<int>(type: "integer", nullable: true),
                    Quote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    TargetSnapshotJson = table.Column<string>(type: "jsonb", nullable: false),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    CreatedByUserId = table.Column<int>(type: "integer", nullable: false),
                    CreatorResponse = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    CreatorResponseText = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    RespondedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Verdict = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    VerdictByUserId = table.Column<int>(type: "integer", nullable: true),
                    VerdictAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_moderation_findings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_moderation_findings_moderation_findings_PreviousFindingId",
                        column: x => x.PreviousFindingId,
                        principalTable: "moderation_findings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_moderation_findings_moderation_items_ModerationItemId",
                        column: x => x.ModerationItemId,
                        principalTable: "moderation_items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_moderation_findings_stories_StoryId",
                        column: x => x.StoryId,
                        principalTable: "stories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_moderation_findings_story_versions_StoryVersionId",
                        column: x => x.StoryVersionId,
                        principalTable: "story_versions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_moderation_findings_user_accounts_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "user_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_moderation_findings_user_accounts_VerdictByUserId",
                        column: x => x.VerdictByUserId,
                        principalTable: "user_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_moderation_findings_CreatedByUserId",
                table: "moderation_findings",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_moderation_findings_ModerationItemId",
                table: "moderation_findings",
                column: "ModerationItemId");

            migrationBuilder.CreateIndex(
                name: "IX_moderation_findings_PreviousFindingId",
                table: "moderation_findings",
                column: "PreviousFindingId");

            migrationBuilder.CreateIndex(
                name: "IX_moderation_findings_StoryId",
                table: "moderation_findings",
                column: "StoryId");

            migrationBuilder.CreateIndex(
                name: "IX_moderation_findings_StoryVersionId",
                table: "moderation_findings",
                column: "StoryVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_moderation_findings_VerdictByUserId",
                table: "moderation_findings",
                column: "VerdictByUserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "moderation_findings");
        }
    }
}
