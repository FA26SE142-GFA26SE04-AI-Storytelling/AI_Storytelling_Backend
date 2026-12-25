using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAddOnQuantityDiscounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MaxQuantity",
                table: "subscription_plans",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "QuantityDiscounts",
                table: "subscription_plans",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DiscountPercent",
                table: "payment_transactions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "Quantity",
                table: "payment_transactions",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            // Chỉ đổi gói còn nguyên giá trị mặc định cũ; mức Admin đã tự chỉnh được giữ nguyên.
            migrationBuilder.Sql("""
                UPDATE subscription_plans SET "PriceVnd" = 45000, "MaxQuantity" = 20, "UpdatedAt" = NOW(),
                    "QuantityDiscounts" = '[{"minQuantity":3,"discountPercent":5},{"minQuantity":5,"discountPercent":8},{"minQuantity":10,"discountPercent":10}]'
                WHERE "Id" = 4 AND "PlanType" = 'AddOn' AND "Audience" = 'User' AND "PriceVnd" = 39000 AND "AiCredits" = 1
                  AND "AddOnChildProfiles" = 0 AND "AddOnLibraryStories" = 0 AND "AddOnWritingAssistPerDay" = 0;
                """);
            // Id của gói này lấy từ sequence nên tìm theo tên.
            migrationBuilder.Sql("""
                UPDATE subscription_plans SET "MaxQuantity" = 10, "UpdatedAt" = NOW(),
                    "QuantityDiscounts" = '[{"minQuantity":3,"discountPercent":5},{"minQuantity":5,"discountPercent":10}]'
                WHERE "Name" = 'Thêm lượt đọc' AND "PlanType" = 'AddOn' AND "Audience" = 'User' AND "PriceVnd" = 19000 AND "AiCredits" = 0
                  AND "AddOnChildProfiles" = 0 AND "AddOnLibraryStories" = 20 AND "AddOnWritingAssistPerDay" = 0;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE subscription_plans SET "PriceVnd" = 39000, "UpdatedAt" = NOW()
                WHERE "Id" = 4 AND "PlanType" = 'AddOn' AND "PriceVnd" = 45000 AND "MaxQuantity" = 20;
                """);

            migrationBuilder.DropColumn(
                name: "MaxQuantity",
                table: "subscription_plans");

            migrationBuilder.DropColumn(
                name: "QuantityDiscounts",
                table: "subscription_plans");

            migrationBuilder.DropColumn(
                name: "DiscountPercent",
                table: "payment_transactions");

            migrationBuilder.DropColumn(
                name: "Quantity",
                table: "payment_transactions");
        }
    }
}
