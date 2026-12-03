using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddUserAccountRoleId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "RoleId",
                table: "user_accounts",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_user_accounts_RoleId",
                table: "user_accounts",
                column: "RoleId");

            migrationBuilder.AddForeignKey(
                name: "FK_user_accounts_roles_RoleId",
                table: "user_accounts",
                column: "RoleId",
                principalTable: "roles",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Nối tài khoản hiện có với role theo tên enum Role (roles.Code); DB chưa seed roles thì để null, seeder điền sau.
            migrationBuilder.Sql(
                "UPDATE user_accounts u SET \"RoleId\" = r.\"Id\" FROM roles r WHERE r.\"Code\" = u.\"Role\" AND NOT r.\"IsDeleted\";");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_user_accounts_roles_RoleId",
                table: "user_accounts");

            migrationBuilder.DropIndex(
                name: "IX_user_accounts_RoleId",
                table: "user_accounts");

            migrationBuilder.DropColumn(
                name: "RoleId",
                table: "user_accounts");
        }
    }
}
