using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class ChildRoadmapEnrollmentConfiguration : IEntityTypeConfiguration<ChildRoadmapEnrollment>
{
    public void Configure(EntityTypeBuilder<ChildRoadmapEnrollment> builder)
    {
        builder.ToTable("child_roadmap_enrollments");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(30).IsRequired()
            .HasDefaultValue(ChildRoadmapEnrollmentStatus.NotStarted)
            .HasSentinel(ChildRoadmapEnrollmentStatus.NotStarted);

        builder.HasOne(x => x.ChildProfile).WithMany().HasForeignKey(x => x.ChildProfileId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.ReadingRoadmap).WithMany().HasForeignKey(x => x.ReadingRoadmapId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.EnrolledByUser).WithMany().HasForeignKey(x => x.EnrolledByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.CancelledByUser).WithMany().HasForeignKey(x => x.CancelledByUserId).OnDelete(DeleteBehavior.Restrict);

        // Mỗi bé chỉ một đăng ký đang mở cho mỗi bộ mẫu; đã xong hoặc đã hủy thì đăng ký lại được.
        builder.HasIndex(x => new { x.ChildProfileId, x.ReadingRoadmapId })
            .IsUnique()
            .HasFilter("\"Status\" IN ('NotStarted', 'InProgress') AND NOT \"IsDeleted\"");

        builder.HasIndex(x => new { x.ChildProfileId, x.Status });

        builder.HasQueryFilter(x => !x.IsDeleted);
    }
}
