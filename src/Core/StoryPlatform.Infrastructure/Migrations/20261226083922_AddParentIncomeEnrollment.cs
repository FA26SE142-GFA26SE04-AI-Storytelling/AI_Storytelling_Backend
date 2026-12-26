using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddParentIncomeEnrollment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CommunityPenName",
                table: "user_accounts",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "parent_income_applications",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ApplicantUserId = table.Column<int>(type: "integer", nullable: false),
                    PenName = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Introduction = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    TermsVersion = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    TermsAcceptedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ReviewedByUserId = table.Column<int>(type: "integer", nullable: true),
                    ReviewedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RejectionReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_parent_income_applications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_parent_income_applications_user_accounts_ApplicantUserId",
                        column: x => x.ApplicantUserId,
                        principalTable: "user_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_parent_income_applications_user_accounts_ReviewedByUserId",
                        column: x => x.ReviewedByUserId,
                        principalTable: "user_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "parent_income_windows",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    StartsAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndsAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EndReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    OpenedByUserId = table.Column<int>(type: "integer", nullable: true),
                    ClosedByUserId = table.Column<int>(type: "integer", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_parent_income_windows", x => x.Id);
                    table.CheckConstraint("CK_parent_income_windows_range", "\"EndsAt\" IS NULL OR \"EndsAt\" >= \"StartsAt\"");
                    table.ForeignKey(
                        name: "FK_parent_income_windows_user_accounts_ClosedByUserId",
                        column: x => x.ClosedByUserId,
                        principalTable: "user_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_parent_income_windows_user_accounts_OpenedByUserId",
                        column: x => x.OpenedByUserId,
                        principalTable: "user_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_parent_income_windows_user_accounts_UserId",
                        column: x => x.UserId,
                        principalTable: "user_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_parent_income_applications_ApplicantUserId",
                table: "parent_income_applications",
                column: "ApplicantUserId");

            migrationBuilder.CreateIndex(
                name: "IX_parent_income_applications_ReviewedByUserId",
                table: "parent_income_applications",
                column: "ReviewedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_parent_income_applications_Status_CreatedAt",
                table: "parent_income_applications",
                columns: new[] { "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "UX_parent_income_applications_pending_per_applicant",
                table: "parent_income_applications",
                column: "ApplicantUserId",
                unique: true,
                filter: "\"Status\" = 'Pending' AND NOT \"IsDeleted\"");

            migrationBuilder.CreateIndex(
                name: "IX_parent_income_windows_ClosedByUserId",
                table: "parent_income_windows",
                column: "ClosedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_parent_income_windows_OpenedByUserId",
                table: "parent_income_windows",
                column: "OpenedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_parent_income_windows_UserId",
                table: "parent_income_windows",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "UX_parent_income_windows_open_per_user",
                table: "parent_income_windows",
                column: "UserId",
                unique: true,
                filter: "\"EndsAt\" IS NULL AND NOT \"IsDeleted\"");

            // Bút danh không trùng nhau dù khác hoa thường.
            migrationBuilder.Sql("""
                CREATE UNIQUE INDEX "UX_user_accounts_community_pen_name"
                    ON user_accounts (lower("CommunityPenName")) WHERE "CommunityPenName" IS NOT NULL;
                """);

            // Phụ huynh đã có truyện trong thư viện giữ thu nhập đủ 30 ngày; khoảng bắt đầu từ lần đăng đầu để kỳ đã chốt không đổi.
            migrationBuilder.Sql("""
                INSERT INTO parent_income_windows ("UserId", "Kind", "StartsAt", "EndsAt", "CreatedAt", "IsDeleted")
                SELECT s."AuthorUserId", 'Transition', MIN(s."PublishedAt"),
                       (date_trunc('day', NOW() AT TIME ZONE 'Asia/Ho_Chi_Minh') + INTERVAL '31 days') AT TIME ZONE 'Asia/Ho_Chi_Minh',
                       NOW(), FALSE
                FROM stories s JOIN user_accounts u ON u."Id" = s."AuthorUserId"
                WHERE s."Scope" = 'Creator' AND s."PublishedAt" IS NOT NULL AND u."Role" = 'User' AND NOT u."IsDeleted"
                  AND NOT EXISTS (SELECT 1 FROM parent_income_windows w WHERE w."UserId" = u."Id")
                GROUP BY s."AuthorUserId";
                """);

            migrationBuilder.Sql("""
                INSERT INTO notifications ("RecipientUserId", "Type", "Payload", "Status", "CreatedAt", "IsDeleted")
                SELECT w."UserId", 'ParentIncomeEnrollmentRequired', jsonb_build_object('transitionEndsAt', w."EndsAt"), 'Unread', NOW(), FALSE
                FROM parent_income_windows w
                WHERE w."Kind" = 'Transition'
                  AND NOT EXISTS (SELECT 1 FROM notifications n
                                  WHERE n."RecipientUserId" = w."UserId" AND n."Type" = 'ParentIncomeEnrollmentRequired');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Bản cũ không đọc được tên loại thông báo mới.
            migrationBuilder.Sql("""
                DELETE FROM notifications WHERE "Type" IN ('ParentIncomeEnrollmentRequired', 'ParentIncomeApproved',
                    'ParentIncomeRejected', 'ParentIncomeSuspended', 'ParentIncomeResumed');
                """);

            migrationBuilder.DropTable(
                name: "parent_income_applications");

            migrationBuilder.DropTable(
                name: "parent_income_windows");

            migrationBuilder.DropColumn(
                name: "CommunityPenName",
                table: "user_accounts");
        }
    }
}
