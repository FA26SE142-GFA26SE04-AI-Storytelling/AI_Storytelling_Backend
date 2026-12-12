using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddBusinessReportFinalizedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "FinalizedAt",
                table: "business_reports",
                type: "timestamp with time zone",
                nullable: true);

            // Báo cáo tạo sau khi kỳ đã hết: số liệu đã đủ kỳ, coi là đã chốt từ lúc tạo.
            migrationBuilder.Sql(
                "UPDATE business_reports SET \"FinalizedAt\" = \"CreatedAt\" WHERE \"CreatedAt\" >= \"PeriodEnd\" + INTERVAL '1 day';");

            // Báo cáo đã công bố khi kỳ chưa hết: gỡ công bố, trở về tạm tính (chỉ kỳ đã hết mới công bố được).
            migrationBuilder.Sql(
                "UPDATE business_reports SET \"Status\" = 'Compiling', \"PublishedAt\" = NULL " +
                "WHERE \"FinalizedAt\" IS NULL AND \"Status\" = 'Published' AND \"PeriodEnd\" + INTERVAL '1 day' > NOW();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FinalizedAt",
                table: "business_reports");
        }
    }
}
