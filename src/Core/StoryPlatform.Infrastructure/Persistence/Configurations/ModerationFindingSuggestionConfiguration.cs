using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public sealed class ModerationFindingSuggestionConfiguration : IEntityTypeConfiguration<ModerationFindingSuggestion>
{
    public void Configure(EntityTypeBuilder<ModerationFindingSuggestion> builder)
    {
        builder.ToTable("moderation_finding_suggestions");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.PartType).IsRequired().HasMaxLength(32);
        builder.Property(x => x.OriginalJson).IsRequired().HasColumnType("jsonb");
        builder.Property(x => x.SuggestedJson).HasColumnType("jsonb");
        builder.Property(x => x.Explanation).HasMaxLength(500);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();

        builder.HasOne(x => x.Finding).WithMany().HasForeignKey(x => x.FindingId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.RequestedByUser).WithMany().HasForeignKey(x => x.RequestedByUserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.FindingId, x.CreatedAt });
        builder.HasQueryFilter(x => !x.IsDeleted);
    }
}
