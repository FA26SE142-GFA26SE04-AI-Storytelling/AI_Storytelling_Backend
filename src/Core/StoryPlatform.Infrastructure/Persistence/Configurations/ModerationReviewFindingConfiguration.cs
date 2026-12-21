using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class ModerationReviewFindingConfiguration : IEntityTypeConfiguration<ModerationReviewFinding>
{
    public void Configure(EntityTypeBuilder<ModerationReviewFinding> builder)
    {
        builder.ToTable("moderation_findings");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.PartType).HasMaxLength(32).IsRequired();
        builder.Property(x => x.Quote).HasMaxLength(500);
        builder.Property(x => x.TargetSnapshotJson).HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.Note).HasMaxLength(1000).IsRequired();
        builder.Property(x => x.Severity).HasConversion<string>().HasMaxLength(16).IsRequired()
            .HasDefaultValue(FindingSeverity.Minor);
        builder.Property(x => x.SafetyReasonsJson).HasColumnType("jsonb");
        builder.Property(x => x.CreatorResponse).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.CreatorResponseText).HasMaxLength(1000);
        builder.Property(x => x.Verdict).HasConversion<string>().HasMaxLength(16);

        builder.HasOne(x => x.ModerationItem).WithMany().HasForeignKey(x => x.ModerationItemId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.Story).WithMany().HasForeignKey(x => x.StoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.StoryVersion).WithMany().HasForeignKey(x => x.StoryVersionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.PreviousFinding).WithMany().HasForeignKey(x => x.PreviousFindingId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.CreatedByUser).WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.VerdictByUser).WithMany().HasForeignKey(x => x.VerdictByUserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.ModerationItemId);
        builder.HasIndex(x => x.StoryId);
        builder.HasIndex(x => x.PreviousFindingId);

        builder.HasQueryFilter(x => !x.IsDeleted);
    }
}
