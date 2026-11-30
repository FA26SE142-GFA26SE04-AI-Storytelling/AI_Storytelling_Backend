using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class ReadingRoadmapSkillConfiguration : IEntityTypeConfiguration<ReadingRoadmapSkill>
{
    public void Configure(EntityTypeBuilder<ReadingRoadmapSkill> builder)
    {
        builder.ToTable("reading_roadmap_skills");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.SkillCode).HasMaxLength(50).IsRequired();
        builder.HasIndex(x => new { x.ReadingRoadmapId, x.SkillCode }).IsUnique();
        builder.HasQueryFilter(x => !x.IsDeleted);
    }
}
