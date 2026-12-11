using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class BadgeDefinitionConfiguration : IEntityTypeConfiguration<BadgeDefinition>
{
    public void Configure(EntityTypeBuilder<BadgeDefinition> builder)
    {
        builder.ToTable("badge_definitions");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Code).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Name).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Description).IsRequired().HasMaxLength(300);
        builder.Property(x => x.HowToEarn).IsRequired().HasMaxLength(300);
        builder.Property(x => x.IconUrl).HasMaxLength(500);
        builder.Property(x => x.RejectionReason).HasMaxLength(500);
        builder.Property(x => x.CriteriaType).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);

        // Bản nháp đã xóa mềm chưa từng được trao nên cho dùng lại mã.
        builder.HasIndex(x => x.Code).IsUnique().HasFilter("\"IsDeleted\" = false");
        builder.HasIndex(x => new { x.Status, x.CriteriaType });

        builder.HasQueryFilter(x => !x.IsDeleted);
    }
}
