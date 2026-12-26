using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SellParentSubmitCreditsSingly : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Bán từng lượt; 5, 15, 25 lượt thành bậc giảm giá. Chỉ đổi gói còn nguyên giá trị mặc định cũ, giữ mức Admin đã chỉnh.
            migrationBuilder.Sql("""
                UPDATE subscription_plans SET "PriceVnd" = 4000, "SubmitCredits" = 1, "MaxQuantity" = 25, "UpdatedAt" = NOW(),
                    "QuantityDiscounts" = '[{"minQuantity":5,"discountPercent":5},{"minQuantity":15,"discountPercent":10},{"minQuantity":25,"discountPercent":14}]'::jsonb
                WHERE "Name" = 'Thêm lượt gửi duyệt truyện' AND "PlanType" = 'AddOn' AND "Audience" = 'User'
                  AND "PriceVnd" = 19000 AND "SubmitCredits" = 5 AND "MaxQuantity" = 5 AND "AiCredits" = 0
                  AND "QuantityDiscounts" = '[{"minQuantity":3,"discountPercent":5},{"minQuantity":5,"discountPercent":10}]'::jsonb
                  AND "AddOnChildProfiles" = 0 AND "AddOnLibraryStories" = 0 AND "AddOnWritingAssistPerDay" = 0;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Giao dịch đã tạo giữ số lượt đã chốt nên chỉ cần trả cấu hình gói về như trước.
            migrationBuilder.Sql("""
                UPDATE subscription_plans SET "PriceVnd" = 19000, "SubmitCredits" = 5, "MaxQuantity" = 5, "UpdatedAt" = NOW(),
                    "QuantityDiscounts" = '[{"minQuantity":3,"discountPercent":5},{"minQuantity":5,"discountPercent":10}]'::jsonb
                WHERE "Name" = 'Thêm lượt gửi duyệt truyện' AND "PlanType" = 'AddOn' AND "Audience" = 'User'
                  AND "PriceVnd" = 4000 AND "SubmitCredits" = 1 AND "MaxQuantity" = 25 AND "AiCredits" = 0
                  AND "QuantityDiscounts" = '[{"minQuantity":5,"discountPercent":5},{"minQuantity":15,"discountPercent":10},{"minQuantity":25,"discountPercent":14}]'::jsonb
                  AND "AddOnChildProfiles" = 0 AND "AddOnLibraryStories" = 0 AND "AddOnWritingAssistPerDay" = 0;
                """);
        }
    }
}
