using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class ParentIncomeApplicationConfiguration : IEntityTypeConfiguration<ParentIncomeApplication>
{
    public void Configure(EntityTypeBuilder<ParentIncomeApplication> builder)
    {
        builder.ToTable("parent_income_applications");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.PenName).IsRequired().HasMaxLength(40);
        builder.Property(x => x.Introduction).IsRequired().HasMaxLength(1000);
        builder.Property(x => x.TermsVersion).IsRequired().HasMaxLength(20);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.RejectionReason).HasMaxLength(500);

        builder.HasOne(x => x.Applicant).WithMany().HasForeignKey(x => x.ApplicantUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.ReviewedBy).WithMany().HasForeignKey(x => x.ReviewedByUserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.ApplicantUserId, "IX_parent_income_applications_ApplicantUserId");
        builder.HasIndex(x => new { x.Status, x.CreatedAt });
        // Mỗi tài khoản chỉ có một đơn đang chờ, kể cả khi bấm gửi hai lần cùng lúc.
        builder.HasIndex(x => x.ApplicantUserId, "UX_parent_income_applications_pending_per_applicant")
            .IsUnique()
            .HasFilter($"\"Status\" = '{nameof(ParentIncomeApplicationStatus.Pending)}' AND NOT \"IsDeleted\"");

        builder.HasQueryFilter(x => !x.IsDeleted);
    }
}
