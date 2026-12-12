using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddPlanAddOnBenefits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AddOnChildProfiles",
                table: "subscription_plans",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "AddOnLibraryStories",
                table: "subscription_plans",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "AddOnWritingAssistPerDay",
                table: "subscription_plans",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "AddOnChildProfiles",
                table: "payment_transactions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AddOnLibraryStories",
                table: "payment_transactions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AddOnWritingAssistPerDay",
                table: "payment_transactions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "BenefitsSnapshotted",
                table: "payment_transactions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "CanCopyRoadmapTemplates",
                table: "payment_transactions",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaxChildProfiles",
                table: "payment_transactions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReadAloudPerMonth",
                table: "payment_transactions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "WritingAssistPerDay",
                table: "payment_transactions",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "user_add_ons",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    PaymentId = table.Column<int>(type: "integer", nullable: false),
                    SubscriptionId = table.Column<int>(type: "integer", nullable: true),
                    ChildProfiles = table.Column<int>(type: "integer", nullable: false),
                    LibraryStories = table.Column<int>(type: "integer", nullable: false),
                    WritingAssistPerDay = table.Column<int>(type: "integer", nullable: false),
                    StartAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_user_add_ons", x => x.Id);
                    table.ForeignKey(
                        name: "FK_user_add_ons_payment_transactions_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "payment_transactions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_user_add_ons_user_accounts_UserId",
                        column: x => x.UserId,
                        principalTable: "user_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_user_add_ons_user_subscriptions_SubscriptionId",
                        column: x => x.SubscriptionId,
                        principalTable: "user_subscriptions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            // EF sinh 5 lenh UpdateData rong cho dong seed subscription_plans (cot moi co HasDefaultValue = gia tri seed);
            // lenh rong tao "UPDATE ... SET" sai cu phap nen da bo. ADD COLUMN ... DEFAULT 0 da dat dung gia tri.

            migrationBuilder.CreateIndex(
                name: "IX_user_add_ons_PaymentId",
                table: "user_add_ons",
                column: "PaymentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_user_add_ons_SubscriptionId",
                table: "user_add_ons",
                column: "SubscriptionId");

            migrationBuilder.CreateIndex(
                name: "IX_user_add_ons_UserId_ExpiresAt",
                table: "user_add_ons",
                columns: new[] { "UserId", "ExpiresAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "user_add_ons");

            migrationBuilder.DropColumn(
                name: "AddOnChildProfiles",
                table: "subscription_plans");

            migrationBuilder.DropColumn(
                name: "AddOnLibraryStories",
                table: "subscription_plans");

            migrationBuilder.DropColumn(
                name: "AddOnWritingAssistPerDay",
                table: "subscription_plans");

            migrationBuilder.DropColumn(
                name: "AddOnChildProfiles",
                table: "payment_transactions");

            migrationBuilder.DropColumn(
                name: "AddOnLibraryStories",
                table: "payment_transactions");

            migrationBuilder.DropColumn(
                name: "AddOnWritingAssistPerDay",
                table: "payment_transactions");

            migrationBuilder.DropColumn(
                name: "BenefitsSnapshotted",
                table: "payment_transactions");

            migrationBuilder.DropColumn(
                name: "CanCopyRoadmapTemplates",
                table: "payment_transactions");

            migrationBuilder.DropColumn(
                name: "MaxChildProfiles",
                table: "payment_transactions");

            migrationBuilder.DropColumn(
                name: "ReadAloudPerMonth",
                table: "payment_transactions");

            migrationBuilder.DropColumn(
                name: "WritingAssistPerDay",
                table: "payment_transactions");
        }
    }
}
