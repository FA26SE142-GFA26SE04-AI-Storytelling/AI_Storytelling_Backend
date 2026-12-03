using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class StoryIdeaReuseReviewConfiguration : IEntityTypeConfiguration<StoryIdeaReuseReview>
{
    public void Configure(EntityTypeBuilder<StoryIdeaReuseReview> builder)
    {
        builder.ToTable("story_idea_reuse_reviews");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.ReviewedInputSnapshotJson)
            .HasColumnType("jsonb")
            .IsRequired();

        builder.Property(x => x.IsAllowed)
            .HasDefaultValue(false);

        builder.Property(x => x.Reason)
            .HasMaxLength(1000)
            .IsRequired();

        builder.HasOne(x => x.Story)
            .WithMany()
            .HasForeignKey(x => x.StoryId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.StoryGenerationRequest)
            .WithMany()
            .HasForeignKey(x => x.StoryGenerationRequestId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.ReviewerUser)
            .WithMany()
            .HasForeignKey(x => x.ReviewerUserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.StoryId, x.ReviewedAt })
            .IsDescending(false, true);

        builder.HasQueryFilter(x => !x.IsDeleted);
    }
}
