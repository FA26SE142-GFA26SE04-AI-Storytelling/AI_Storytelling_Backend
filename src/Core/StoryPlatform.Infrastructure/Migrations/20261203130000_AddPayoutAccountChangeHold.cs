using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPayoutAccountChangeHold : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PayoutAccountChangeHoldDays",
                table: "plan_settings",
                type: "integer",
                nullable: false,
                defaultValue: 3);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastChangedAt",
                table: "creator_payout_accounts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_plan_settings_payout_account_change_hold_days",
                table: "plan_settings",
                sql: "\"PayoutAccountChangeHoldDays\" BETWEEN 0 AND 30");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_plan_settings_payout_account_change_hold_days",
                table: "plan_settings");

            migrationBuilder.DropColumn(
                name: "PayoutAccountChangeHoldDays",
                table: "plan_settings");

            migrationBuilder.DropColumn(
                name: "LastChangedAt",
                table: "creator_payout_accounts");
        }
    }
}
