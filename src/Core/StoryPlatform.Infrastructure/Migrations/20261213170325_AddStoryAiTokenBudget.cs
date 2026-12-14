using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddStoryAiTokenBudget : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AiCreditRefundMaxUsedPercent",
                table: "plan_settings",
                type: "integer",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<int>(
                name: "AiTokenBudgetPerCredit",
                table: "plan_settings",
                type: "integer",
                nullable: false,
                defaultValue: 250000);

            migrationBuilder.AddColumn<int>(
                name: "TokenBudget",
                table: "credit_usages",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "story_ai_token_usages",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    StoryId = table.Column<int>(type: "integer", nullable: false),
                    GenerationJobId = table.Column<int>(type: "integer", nullable: true),
                    CreditUsageId = table.Column<int>(type: "integer", nullable: true),
                    Endpoint = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    HttpStatus = table.Column<int>(type: "integer", nullable: false),
                    InputTokens = table.Column<int>(type: "integer", nullable: false),
                    OutputTokens = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_story_ai_token_usages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_story_ai_token_usages_credit_usages_CreditUsageId",
                        column: x => x.CreditUsageId,
                        principalTable: "credit_usages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_story_ai_token_usages_stories_StoryId",
                        column: x => x.StoryId,
                        principalTable: "stories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_story_ai_token_usages_story_generation_jobs_GenerationJobId",
                        column: x => x.GenerationJobId,
                        principalTable: "story_generation_jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.UpdateData(
                table: "plan_settings",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "AiCreditRefundMaxUsedPercent", "AiTokenBudgetPerCredit" },
                values: new object[] { 30, 250000 });

            migrationBuilder.AddCheckConstraint(
                name: "CK_plan_settings_ai_token_budget",
                table: "plan_settings",
                sql: "\"AiTokenBudgetPerCredit\" BETWEEN 10000 AND 5000000 AND \"AiCreditRefundMaxUsedPercent\" BETWEEN 0 AND 100");

            migrationBuilder.CreateIndex(
                name: "IX_story_ai_token_usages_CreditUsageId",
                table: "story_ai_token_usages",
                column: "CreditUsageId");

            migrationBuilder.CreateIndex(
                name: "IX_story_ai_token_usages_GenerationJobId",
                table: "story_ai_token_usages",
                column: "GenerationJobId");

            migrationBuilder.CreateIndex(
                name: "IX_story_ai_token_usages_StoryId_CreatedAt",
                table: "story_ai_token_usages",
                columns: new[] { "StoryId", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "story_ai_token_usages");

            migrationBuilder.DropCheckConstraint(
                name: "CK_plan_settings_ai_token_budget",
                table: "plan_settings");

            migrationBuilder.DropColumn(
                name: "AiCreditRefundMaxUsedPercent",
                table: "plan_settings");

            migrationBuilder.DropColumn(
                name: "AiTokenBudgetPerCredit",
                table: "plan_settings");

            migrationBuilder.DropColumn(
                name: "TokenBudget",
                table: "credit_usages");
        }
    }
}
