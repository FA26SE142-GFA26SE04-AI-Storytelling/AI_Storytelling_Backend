using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddCreatorModerationReuseAndTrash : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IdeaReuseAllowed",
                table: "stories",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "LatestIdeaReuseReviewId",
                table: "stories",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ModerationOutcome",
                table: "stories",
                type: "character varying(40)",
                maxLength: 40,
                nullable: false,
                defaultValue: "None");

            migrationBuilder.AddColumn<int>(
                name: "ModerationTargetVersionId",
                table: "stories",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RestoreDeadlineAt",
                table: "stories",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SourceStoryId",
                table: "stories",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TrashKind",
                table: "stories",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "TrashPurgeStartedAt",
                table: "stories",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "TrashedAt",
                table: "stories",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ViolatedPartsJson",
                table: "stories",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "WorkspaceRemovedAt",
                table: "stories",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DecisionOutcome",
                table: "moderation_items",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TargetVersionId",
                table: "moderation_items",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ViolatedPartsJson",
                table: "moderation_items",
                type: "jsonb",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "story_idea_reuse_reviews",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    StoryId = table.Column<int>(type: "integer", nullable: false),
                    StoryGenerationRequestId = table.Column<int>(type: "integer", nullable: false),
                    ReviewedInputSnapshotJson = table.Column<string>(type: "jsonb", nullable: false),
                    NoCopyrightInfringement = table.Column<bool>(type: "boolean", nullable: false),
                    NoBlockedSensitiveContent = table.Column<bool>(type: "boolean", nullable: false),
                    IsAllowed = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    ReviewerUserId = table.Column<int>(type: "integer", nullable: false),
                    ReviewedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_story_idea_reuse_reviews", x => x.Id);
                    table.ForeignKey(
                        name: "FK_story_idea_reuse_reviews_stories_StoryId",
                        column: x => x.StoryId,
                        principalTable: "stories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_story_idea_reuse_reviews_story_generation_requests_StoryGen~",
                        column: x => x.StoryGenerationRequestId,
                        principalTable: "story_generation_requests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_story_idea_reuse_reviews_user_accounts_ReviewerUserId",
                        column: x => x.ReviewerUserId,
                        principalTable: "user_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_stories_AuthorUserId_TrashedAt_WorkspaceRemovedAt",
                table: "stories",
                columns: new[] { "AuthorUserId", "TrashedAt", "WorkspaceRemovedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_stories_LatestIdeaReuseReviewId",
                table: "stories",
                column: "LatestIdeaReuseReviewId");

            migrationBuilder.CreateIndex(
                name: "IX_stories_ModerationTargetVersionId",
                table: "stories",
                column: "ModerationTargetVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_stories_SourceStoryId",
                table: "stories",
                column: "SourceStoryId");

            migrationBuilder.CreateIndex(
                name: "IX_stories_TrashedAt_RestoreDeadlineAt",
                table: "stories",
                columns: new[] { "TrashedAt", "RestoreDeadlineAt" },
                filter: "\"TrashedAt\" IS NOT NULL AND \"WorkspaceRemovedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_moderation_items_TargetVersionId",
                table: "moderation_items",
                column: "TargetVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_story_idea_reuse_reviews_ReviewerUserId",
                table: "story_idea_reuse_reviews",
                column: "ReviewerUserId");

            migrationBuilder.CreateIndex(
                name: "IX_story_idea_reuse_reviews_StoryGenerationRequestId",
                table: "story_idea_reuse_reviews",
                column: "StoryGenerationRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_story_idea_reuse_reviews_StoryId_ReviewedAt",
                table: "story_idea_reuse_reviews",
                columns: new[] { "StoryId", "ReviewedAt" },
                descending: new[] { false, true });

            migrationBuilder.AddForeignKey(
                name: "FK_moderation_items_story_versions_TargetVersionId",
                table: "moderation_items",
                column: "TargetVersionId",
                principalTable: "story_versions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_stories_stories_SourceStoryId",
                table: "stories",
                column: "SourceStoryId",
                principalTable: "stories",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_stories_story_idea_reuse_reviews_LatestIdeaReuseReviewId",
                table: "stories",
                column: "LatestIdeaReuseReviewId",
                principalTable: "story_idea_reuse_reviews",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_stories_story_versions_ModerationTargetVersionId",
                table: "stories",
                column: "ModerationTargetVersionId",
                principalTable: "story_versions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_moderation_items_story_versions_TargetVersionId",
                table: "moderation_items");

            migrationBuilder.DropForeignKey(
                name: "FK_stories_stories_SourceStoryId",
                table: "stories");

            migrationBuilder.DropForeignKey(
                name: "FK_stories_story_idea_reuse_reviews_LatestIdeaReuseReviewId",
                table: "stories");

            migrationBuilder.DropForeignKey(
                name: "FK_stories_story_versions_ModerationTargetVersionId",
                table: "stories");

            migrationBuilder.DropTable(
                name: "story_idea_reuse_reviews");

            migrationBuilder.DropIndex(
                name: "IX_stories_AuthorUserId_TrashedAt_WorkspaceRemovedAt",
                table: "stories");

            migrationBuilder.DropIndex(
                name: "IX_stories_LatestIdeaReuseReviewId",
                table: "stories");

            migrationBuilder.DropIndex(
                name: "IX_stories_ModerationTargetVersionId",
                table: "stories");

            migrationBuilder.DropIndex(
                name: "IX_stories_SourceStoryId",
                table: "stories");

            migrationBuilder.DropIndex(
                name: "IX_stories_TrashedAt_RestoreDeadlineAt",
                table: "stories");

            migrationBuilder.DropIndex(
                name: "IX_moderation_items_TargetVersionId",
                table: "moderation_items");

            migrationBuilder.DropColumn(
                name: "IdeaReuseAllowed",
                table: "stories");

            migrationBuilder.DropColumn(
                name: "LatestIdeaReuseReviewId",
                table: "stories");

            migrationBuilder.DropColumn(
                name: "ModerationOutcome",
                table: "stories");

            migrationBuilder.DropColumn(
                name: "ModerationTargetVersionId",
                table: "stories");

            migrationBuilder.DropColumn(
                name: "RestoreDeadlineAt",
                table: "stories");

            migrationBuilder.DropColumn(
                name: "SourceStoryId",
                table: "stories");

            migrationBuilder.DropColumn(
                name: "TrashKind",
                table: "stories");

            migrationBuilder.DropColumn(
                name: "TrashPurgeStartedAt",
                table: "stories");

            migrationBuilder.DropColumn(
                name: "TrashedAt",
                table: "stories");

            migrationBuilder.DropColumn(
                name: "ViolatedPartsJson",
                table: "stories");

            migrationBuilder.DropColumn(
                name: "WorkspaceRemovedAt",
                table: "stories");

            migrationBuilder.DropColumn(
                name: "DecisionOutcome",
                table: "moderation_items");

            migrationBuilder.DropColumn(
                name: "TargetVersionId",
                table: "moderation_items");

            migrationBuilder.DropColumn(
                name: "ViolatedPartsJson",
                table: "moderation_items");
        }
    }
}
