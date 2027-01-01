using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddParentAiFamilyAudience : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Story_ScopeChild",
                table: "stories");

            migrationBuilder.AddColumn<string>(
                name: "FamilyAudienceChildIdsJson",
                table: "stories",
                type: "text",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Story_ScopeChild",
                table: "stories",
                sql: "(\"Scope\" = 'Parent' AND \"Source\" = 'Ai' AND \"ChildProfileId\" IS NULL AND \"FamilyAudienceChildIdsJson\" IS NOT NULL) OR (\"FamilyAudienceChildIdsJson\" IS NULL AND ((\"Scope\" = 'Parent' AND ((\"ChildProfileId\" IS NOT NULL AND \"ChildProfileId\" > 0) OR (\"Source\" = 'Manual' AND \"ChildProfileId\" IS NULL AND \"CreateOperationId\" IS NOT NULL AND \"CreateOperationId\" <> ''))) OR (\"Scope\" = 'Creator' AND \"ChildProfileId\" IS NULL)))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Story_ScopeChild",
                table: "stories");

            migrationBuilder.DropColumn(
                name: "FamilyAudienceChildIdsJson",
                table: "stories");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Story_ScopeChild",
                table: "stories",
                sql: "(\"Scope\" = 'Parent' AND ((\"ChildProfileId\" IS NOT NULL AND \"ChildProfileId\" > 0) OR (\"Source\" = 'Manual' AND \"ChildProfileId\" IS NULL AND \"CreateOperationId\" IS NOT NULL AND \"CreateOperationId\" <> ''))) OR (\"Scope\" = 'Creator' AND \"ChildProfileId\" IS NULL)");
        }
    }
}
