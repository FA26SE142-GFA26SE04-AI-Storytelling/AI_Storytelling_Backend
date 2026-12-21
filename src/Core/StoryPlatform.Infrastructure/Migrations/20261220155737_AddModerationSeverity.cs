using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddModerationSeverity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "RevisionDueAt",
                table: "moderation_items",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RevisionReminderSentAt",
                table: "moderation_items",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SafetyReasonsJson",
                table: "moderation_findings",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Severity",
                table: "moderation_findings",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Minor");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RevisionDueAt",
                table: "moderation_items");

            migrationBuilder.DropColumn(
                name: "RevisionReminderSentAt",
                table: "moderation_items");

            migrationBuilder.DropColumn(
                name: "SafetyReasonsJson",
                table: "moderation_findings");

            migrationBuilder.DropColumn(
                name: "Severity",
                table: "moderation_findings");
        }
    }
}
