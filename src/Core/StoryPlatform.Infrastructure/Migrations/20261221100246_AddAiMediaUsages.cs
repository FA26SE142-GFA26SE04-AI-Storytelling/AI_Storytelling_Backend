using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAiMediaUsages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "AiImageOutputPricePerMillionTokensVnd",
                table: "plan_settings",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "AiSpeechOutputPricePerMillionTokensVnd",
                table: "plan_settings",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "AiSpeechToTextPricePerMinuteVnd",
                table: "plan_settings",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "ai_media_usages",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    StoryId = table.Column<int>(type: "integer", nullable: true),
                    GenerationJobId = table.Column<int>(type: "integer", nullable: true),
                    Operation = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Model = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    HttpStatus = table.Column<int>(type: "integer", nullable: false),
                    InputTokens = table.Column<int>(type: "integer", nullable: false),
                    TextOutputTokens = table.Column<int>(type: "integer", nullable: false),
                    MediaOutputTokens = table.Column<int>(type: "integer", nullable: false),
                    BilledSeconds = table.Column<int>(type: "integer", nullable: false),
                    CostVnd = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_media_usages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ai_media_usages_stories_StoryId",
                        column: x => x.StoryId,
                        principalTable: "stories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ai_media_usages_story_generation_jobs_GenerationJobId",
                        column: x => x.GenerationJobId,
                        principalTable: "story_generation_jobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.UpdateData(
                table: "plan_settings",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "AiImageOutputPricePerMillionTokensVnd", "AiSpeechOutputPricePerMillionTokensVnd", "AiSpeechToTextPricePerMinuteVnd" },
                values: new object[] { 0m, 0m, 0m });

            migrationBuilder.AddCheckConstraint(
                name: "CK_plan_settings_ai_media_price",
                table: "plan_settings",
                sql: "CAST(\"AiImageOutputPricePerMillionTokensVnd\" AS DOUBLE PRECISION) BETWEEN 0 AND 10000000 AND CAST(\"AiSpeechOutputPricePerMillionTokensVnd\" AS DOUBLE PRECISION) BETWEEN 0 AND 10000000 AND CAST(\"AiSpeechToTextPricePerMinuteVnd\" AS DOUBLE PRECISION) BETWEEN 0 AND 10000000");

            migrationBuilder.CreateIndex(
                name: "IX_ai_media_usages_CreatedAt",
                table: "ai_media_usages",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_ai_media_usages_GenerationJobId",
                table: "ai_media_usages",
                column: "GenerationJobId");

            migrationBuilder.CreateIndex(
                name: "IX_ai_media_usages_StoryId_CreatedAt",
                table: "ai_media_usages",
                columns: new[] { "StoryId", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_media_usages");

            migrationBuilder.DropCheckConstraint(
                name: "CK_plan_settings_ai_media_price",
                table: "plan_settings");

            migrationBuilder.DropColumn(
                name: "AiImageOutputPricePerMillionTokensVnd",
                table: "plan_settings");

            migrationBuilder.DropColumn(
                name: "AiSpeechOutputPricePerMillionTokensVnd",
                table: "plan_settings");

            migrationBuilder.DropColumn(
                name: "AiSpeechToTextPricePerMinuteVnd",
                table: "plan_settings");
        }
    }
}
