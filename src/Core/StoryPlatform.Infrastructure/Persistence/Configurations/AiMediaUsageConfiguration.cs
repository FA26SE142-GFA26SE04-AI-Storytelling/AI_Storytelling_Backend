using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class AiMediaUsageConfiguration : IEntityTypeConfiguration<AiMediaUsage>
{
    public void Configure(EntityTypeBuilder<AiMediaUsage> builder)
    {
        builder.ToTable("ai_media_usages");

        builder.HasKey(x => x.Id);
        builder.HasQueryFilter(x => !x.IsDeleted);

        builder.Property(x => x.Operation).HasMaxLength(30).IsRequired();
        builder.Property(x => x.Model).HasMaxLength(100).IsRequired();
        builder.Property(x => x.CostVnd).HasPrecision(18, 4);

        // Xóa hẳn truyện hay job giữ lại dòng chi phí để tổng chi phí AI trong quá khứ không giảm.
        builder.HasOne(x => x.Story)
            .WithMany()
            .HasForeignKey(x => x.StoryId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(x => x.GenerationJob)
            .WithMany()
            .HasForeignKey(x => x.GenerationJobId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => new { x.StoryId, x.CreatedAt });
        builder.HasIndex(x => x.CreatedAt);
    }
}
