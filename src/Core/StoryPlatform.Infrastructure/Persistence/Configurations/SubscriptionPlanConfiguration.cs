using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class SubscriptionPlanConfiguration : IEntityTypeConfiguration<SubscriptionPlan>
{
    // Fixed value (not DateTime.UtcNow) so the generated migration is reproducible across builds.
    private static readonly DateTime SeedCreatedAt = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public void Configure(EntityTypeBuilder<SubscriptionPlan> builder)
    {
        builder.ToTable("subscription_plans");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Name)
            .IsRequired()
            .HasMaxLength(150);

        builder.Property(x => x.PlanType)
            .HasConversion<string>()
            .HasMaxLength(20)
            .HasDefaultValue(PlanType.Legacy)
            .IsRequired();

        builder.Property(x => x.Audience)
            .HasConversion<string>()
            .HasMaxLength(20)
            .HasDefaultValue(PlanAudience.User)
            .IsRequired();

        // Phan cong them cua Goi bo sung; goi khac giu 0.
        builder.Property(x => x.AddOnChildProfiles).HasDefaultValue(0);
        builder.Property(x => x.AddOnLibraryStories).HasDefaultValue(0);
        builder.Property(x => x.AddOnWritingAssistPerDay).HasDefaultValue(0);

        builder.Property(x => x.MaxQuantity).HasDefaultValue(1);
        builder.Property(x => x.QuantityDiscounts).HasColumnType("jsonb");

        builder.HasQueryFilter(x => !x.IsDeleted);

        // Luong 2 — goi Personal cu (49.000d/+50 luot) da xoa mem cung cac giao dich cua no; luot da cap van giu.
        // Mo hinh moi: Goi Doc, Goi Sang tao theo chu ky thang, Add-on va Goi Creator.
        builder.HasData(
            new SubscriptionPlan
            {
                Id = 1,
                Name = "Personal",
                PlanType = PlanType.Legacy,
                PriceVnd = 49000,
                AiCredits = 50,
                IsActive = false,
                CreatedAt = SeedCreatedAt,
                IsDeleted = true
            },
            new SubscriptionPlan
            {
                Id = 2,
                Name = "Gói Đọc",
                PlanType = PlanType.Reading,
                PriceVnd = 49000,
                AiCredits = 0,
                IsActive = true,
                MaxChildProfiles = 4,
                CanCopyRoadmapTemplates = true,
                ReadAloudPerMonth = 60,
                WritingAssistPerDay = 5,
                CreatedAt = SeedCreatedAt,
                IsDeleted = false
            },
            new SubscriptionPlan
            {
                Id = 3,
                Name = "Gói Sáng tạo",
                PlanType = PlanType.Creative,
                PriceVnd = 99000,
                AiCredits = 4,
                IsActive = true,
                MaxChildProfiles = 4,
                CanCopyRoadmapTemplates = true,
                ReadAloudPerMonth = 60,
                WritingAssistPerDay = 20,
                CreatedAt = SeedCreatedAt,
                IsDeleted = false
            },
            new SubscriptionPlan
            {
                Id = 4,
                Name = "Gói bổ sung",
                PlanType = PlanType.AddOn,
                PriceVnd = 29000,
                AiCredits = 2,
                IsActive = true,
                CreatedAt = SeedCreatedAt,
                IsDeleted = false
            },
            // Goi Creator (Luong 2, 2f): chi Content Creator thay va mua duoc.
            new SubscriptionPlan
            {
                Id = 5,
                Name = "Gói Creator",
                PlanType = PlanType.CreatorPack,
                Audience = PlanAudience.Creator,
                PriceVnd = 99000,
                AiCredits = 6,
                SubmitCredits = 20,
                IsActive = true,
                CreatedAt = SeedCreatedAt,
                IsDeleted = false
            });
    }
}
