using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class LearningProfileSkillConfiguration : IEntityTypeConfiguration<LearningProfileSkill>
{
    public void Configure(EntityTypeBuilder<LearningProfileSkill> builder)
    {
        builder.ToTable("learning_profile_skills");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.SkillCode)
            .IsRequired()
            .HasMaxLength(50);

        builder.HasOne(x => x.LearningProfile)
            .WithMany()
            .HasForeignKey(x => x.LearningProfileId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.LearningProfileId, x.SkillCode });

        builder.HasQueryFilter(x => !x.IsDeleted);
    }
}
