using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAiCostStatistics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "CostVnd",
                table: "story_ai_token_usages",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "AiInputPricePerMillionTokensVnd",
                table: "plan_settings",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "AiOutputPricePerMillionTokensVnd",
                table: "plan_settings",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "Settlement",
                table: "credit_usages",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.UpdateData(
                table: "plan_settings",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "AiInputPricePerMillionTokensVnd", "AiOutputPricePerMillionTokensVnd" },
                values: new object[] { 0m, 0m });

            migrationBuilder.AddCheckConstraint(
                name: "CK_plan_settings_ai_token_price",
                table: "plan_settings",
                sql: "CAST(\"AiInputPricePerMillionTokensVnd\" AS DOUBLE PRECISION) BETWEEN 0 AND 10000000 AND CAST(\"AiOutputPricePerMillionTokensVnd\" AS DOUBLE PRECISION) BETWEEN 0 AND 10000000");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_plan_settings_ai_token_price",
                table: "plan_settings");

            migrationBuilder.DropColumn(
                name: "CostVnd",
                table: "story_ai_token_usages");

            migrationBuilder.DropColumn(
                name: "AiInputPricePerMillionTokensVnd",
                table: "plan_settings");

            migrationBuilder.DropColumn(
                name: "AiOutputPricePerMillionTokensVnd",
                table: "plan_settings");

            migrationBuilder.DropColumn(
                name: "Settlement",
                table: "credit_usages");
        }
    }
}
