using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddParentSubmitAddOn : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Gói mua thêm lượt gửi duyệt cho phụ huynh (spec 2026-12-26-parent-submit-addon). Chỉ thêm dữ liệu.
            migrationBuilder.Sql("""
                INSERT INTO subscription_plans ("Name", "PlanType", "Audience", "PriceVnd", "AiCredits", "SubmitCredits", "IsActive",
                    "MaxChildProfiles", "WeeklyNewLibraryStories", "CanCopyRoadmapTemplates", "ReadAloudPerMonth", "WritingAssistPerDay",
                    "AddOnChildProfiles", "AddOnLibraryStories", "AddOnWritingAssistPerDay", "MaxQuantity", "QuantityDiscounts", "CreatedAt", "IsDeleted")
                SELECT 'Thêm lượt gửi duyệt truyện', 'AddOn', 'User', 19000, 0, 5, TRUE, 0, NULL, FALSE, NULL, 0, 0, 0, 0,
                    5, '[{"minQuantity":3,"discountPercent":5},{"minQuantity":5,"discountPercent":10}]'::jsonb, NOW(), FALSE
                WHERE NOT EXISTS (
                    SELECT 1 FROM subscription_plans p WHERE NOT p."IsDeleted" AND LOWER(p."Name") = LOWER('Thêm lượt gửi duyệt truyện'));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Chưa bán lần nào thì xóa; đã bán thì ngừng bán để giữ lịch sử.
            migrationBuilder.Sql("""
                DELETE FROM subscription_plans p
                WHERE p."Name" = 'Thêm lượt gửi duyệt truyện' AND p."PlanType" = 'AddOn' AND p."Audience" = 'User'
                  AND NOT EXISTS (SELECT 1 FROM payment_transactions t WHERE t."PlanId" = p."Id");
                """);
            migrationBuilder.Sql("""
                UPDATE subscription_plans SET "IsActive" = FALSE, "UpdatedAt" = NOW()
                WHERE "Name" = 'Thêm lượt gửi duyệt truyện' AND "PlanType" = 'AddOn' AND "Audience" = 'User';
                """);
        }
    }
}
