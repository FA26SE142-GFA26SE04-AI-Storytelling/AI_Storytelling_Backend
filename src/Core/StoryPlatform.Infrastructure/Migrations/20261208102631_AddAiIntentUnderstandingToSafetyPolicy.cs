using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAiIntentUnderstandingToSafetyPolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "AiIntentConsentAt",
                table: "safety_policies",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AiIntentConsentByUserId",
                table: "safety_policies",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AiIntentUnderstandingEnabled",
                table: "safety_policies",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AiIntentConsentAt",
                table: "safety_policies");

            migrationBuilder.DropColumn(
                name: "AiIntentConsentByUserId",
                table: "safety_policies");

            migrationBuilder.DropColumn(
                name: "AiIntentUnderstandingEnabled",
                table: "safety_policies");
        }
    }
}
