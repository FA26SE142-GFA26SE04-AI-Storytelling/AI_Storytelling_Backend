using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ConvertReadsLibraryRuleToOpens : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE payment_transactions SET \"LibraryLimitRule\" = 2 WHERE \"LibraryLimitRule\" = 1;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Converted Reads rows cannot be distinguished from rows that already used Opens.
        }
    }
}
