using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class ParentIncomeWindowConfiguration : IEntityTypeConfiguration<ParentIncomeWindow>
{
    public void Configure(EntityTypeBuilder<ParentIncomeWindow> builder)
    {
        builder.ToTable("parent_income_windows", t => t.HasCheckConstraint(
            "CK_parent_income_windows_range", "\"EndsAt\" IS NULL OR \"EndsAt\" >= \"StartsAt\""));
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.EndReason).HasMaxLength(500);

        builder.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.OpenedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ClosedByUserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.UserId, "IX_parent_income_windows_UserId");
        builder.HasIndex(x => x.UserId, "UX_parent_income_windows_open_per_user")
            .IsUnique()
            .HasFilter("\"EndsAt\" IS NULL AND NOT \"IsDeleted\"");

        builder.HasQueryFilter(x => !x.IsDeleted);
    }
}
