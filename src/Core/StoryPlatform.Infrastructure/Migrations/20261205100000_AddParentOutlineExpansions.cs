using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddParentOutlineExpansions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "parent_outline_expansions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    StoryId = table.Column<int>(type: "integer", nullable: false),
                    OwnerUserId = table.Column<int>(type: "integer", nullable: false),
                    CreateOperationId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CreateRequestHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SectionKey = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    OutlineJson = table.Column<string>(type: "jsonb", nullable: false),
                    OutlineHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SourceVersionId = table.Column<int>(type: "integer", nullable: true),
                    SourceRevisionToken = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    SnapshotHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    AudienceRevision = table.Column<int>(type: "integer", nullable: false),
                    Language = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    AgeBand = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Purpose = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ContextJson = table.Column<string>(type: "jsonb", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ActiveOperationId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    LastOperationId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    DraftCount = table.Column<int>(type: "integer", nullable: false),
                    LastDraftAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LeaseExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    TaskRevision = table.Column<int>(type: "integer", nullable: false),
                    ResultJson = table.Column<string>(type: "jsonb", nullable: true),
                    Provider = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Model = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    PromptVersion = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ErrorCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CreateResponseJson = table.Column<string>(type: "jsonb", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_parent_outline_expansions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_parent_outline_expansions_stories_StoryId",
                        column: x => x.StoryId,
                        principalTable: "stories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_parent_outline_expansions_story_versions_SourceVersionId",
                        column: x => x.SourceVersionId,
                        principalTable: "story_versions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_parent_outline_expansions_user_accounts_OwnerUserId",
                        column: x => x.OwnerUserId,
                        principalTable: "user_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_parent_outline_expansions_OwnerUserId",
                table: "parent_outline_expansions",
                column: "OwnerUserId");

            migrationBuilder.CreateIndex(
                name: "IX_parent_outline_expansions_SourceVersionId",
                table: "parent_outline_expansions",
                column: "SourceVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_parent_outline_expansions_StoryId_OwnerUserId_CreatedAt",
                table: "parent_outline_expansions",
                columns: new[] { "StoryId", "OwnerUserId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_parent_outline_expansions_StoryId_OwnerUserId_CreateOperati~",
                table: "parent_outline_expansions",
                columns: new[] { "StoryId", "OwnerUserId", "CreateOperationId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "parent_outline_expansions");
        }
    }
}
