using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public sealed class ParentOutlineExpansionConfiguration : IEntityTypeConfiguration<ParentOutlineExpansion>
{
    public void Configure(EntityTypeBuilder<ParentOutlineExpansion> b)
    {
        b.ToTable("parent_outline_expansions");
        b.HasKey(x => x.Id);
        b.Property(x => x.CreateOperationId).HasMaxLength(100).IsRequired();
        b.Property(x => x.CreateRequestHash).HasMaxLength(64).IsRequired();
        b.Property(x => x.SectionKey).HasMaxLength(32).IsRequired();
        b.Property(x => x.OutlineJson).HasColumnType("jsonb").IsRequired();
        b.Property(x => x.OutlineHash).HasMaxLength(64).IsRequired();
        b.Property(x => x.SourceRevisionToken).HasMaxLength(32).IsRequired();
        b.Property(x => x.SnapshotHash).HasMaxLength(64).IsRequired();
        b.Property(x => x.Language).HasMaxLength(10).IsRequired();
        b.Property(x => x.AgeBand).HasMaxLength(20).IsRequired();
        b.Property(x => x.Purpose).HasMaxLength(30).IsRequired();
        b.Property(x => x.ContextJson).HasColumnType("jsonb").IsRequired();
        b.Property(x => x.Status).HasMaxLength(20).IsRequired();
        b.Property(x => x.ActiveOperationId).HasMaxLength(100);
        b.Property(x => x.LastOperationId).HasMaxLength(100);
        b.Property(x => x.ResultJson).HasColumnType("jsonb");
        b.Property(x => x.CreateResponseJson).HasColumnType("jsonb");
        b.Property(x => x.Provider).HasMaxLength(100);
        b.Property(x => x.Model).HasMaxLength(200);
        b.Property(x => x.PromptVersion).HasMaxLength(100);
        b.Property(x => x.ErrorCode).HasMaxLength(100);
        b.HasIndex(x => new { x.StoryId, x.OwnerUserId, x.CreateOperationId }).IsUnique();
        b.HasIndex(x => new { x.StoryId, x.OwnerUserId, x.CreatedAt });
        b.HasOne<Story>().WithMany().HasForeignKey(x => x.StoryId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.OwnerUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<StoryVersion>().WithMany().HasForeignKey(x => x.SourceVersionId).OnDelete(DeleteBehavior.Restrict);
        b.HasQueryFilter(x => !x.IsDeleted);
    }
}
