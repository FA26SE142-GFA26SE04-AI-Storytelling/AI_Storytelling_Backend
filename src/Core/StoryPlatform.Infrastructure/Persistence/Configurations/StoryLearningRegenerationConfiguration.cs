using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class StoryLearningRegenerationConfiguration : IEntityTypeConfiguration<StoryLearningRegeneration>
{
    public void Configure(EntityTypeBuilder<StoryLearningRegeneration> builder)
    {
        builder.ToTable("story_learning_regenerations");
        builder.HasKey(x => x.Id);
        builder.HasQueryFilter(x => !x.IsDeleted);

        builder.Property(x => x.Part).HasMaxLength(64).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();

        builder.HasOne(x => x.Story).WithMany().HasForeignKey(x => x.StoryId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.StoryId, x.Part, x.TargetAge });
    }
}
