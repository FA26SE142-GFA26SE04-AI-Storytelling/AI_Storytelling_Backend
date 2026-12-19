using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class StoryAiTokenUsageConfiguration : IEntityTypeConfiguration<StoryAiTokenUsage>
{
    public void Configure(EntityTypeBuilder<StoryAiTokenUsage> builder)
    {
        builder.ToTable("story_ai_token_usages");

        builder.HasKey(x => x.Id);
        builder.HasQueryFilter(x => !x.IsDeleted);

        builder.Property(x => x.Endpoint)
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(x => x.CostVnd)
            .HasPrecision(18, 4);

        builder.Property(x => x.ExcludedFromBudget)
            .HasDefaultValue(false);

        // Sổ token chỉ phục vụ ngân sách và thống kê: không được chặn việc xoá hẳn truyện, job hay lượt.
        // Xoá hẳn truyện giữ lại dòng token (StoryId = null) để tổng chi phí AI trong quá khứ không giảm.
        builder.HasOne(x => x.Story)
            .WithMany()
            .HasForeignKey(x => x.StoryId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(x => x.GenerationJob)
            .WithMany()
            .HasForeignKey(x => x.GenerationJobId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(x => x.CreditUsage)
            .WithMany()
            .HasForeignKey(x => x.CreditUsageId)
            .OnDelete(DeleteBehavior.SetNull);

        // Tổng token đã dùng của một lượt.
        builder.HasIndex(x => x.CreditUsageId);
        builder.HasIndex(x => new { x.StoryId, x.CreatedAt });
    }
}
