using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class ReadingRoadmapCategoryConfiguration : IEntityTypeConfiguration<ReadingRoadmapCategory>
{
    public void Configure(EntityTypeBuilder<ReadingRoadmapCategory> builder)
    {
        builder.ToTable("reading_roadmap_categories");
        builder.HasKey(x => x.Id);
        builder.HasOne(x => x.ContentCategory).WithMany()
            .HasForeignKey(x => x.ContentCategoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ReadingRoadmapId, x.ContentCategoryId }).IsUnique();
        builder.HasIndex(x => x.ContentCategoryId);
        builder.HasQueryFilter(x => !x.IsDeleted);
    }
}
