using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class UserAddOnConfiguration : IEntityTypeConfiguration<UserAddOn>
{
    public void Configure(EntityTypeBuilder<UserAddOn> builder)
    {
        builder.ToTable("user_add_ons");

        builder.HasKey(x => x.Id);

        builder.HasOne(x => x.User)
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.Payment)
            .WithMany()
            .HasForeignKey(x => x.PaymentId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.Subscription)
            .WithMany()
            .HasForeignKey(x => x.SubscriptionId)
            .OnDelete(DeleteBehavior.SetNull);

        // Moi giao dich chi ap Add-on mot lan (webhook va mark-paid cung den).
        builder.HasIndex(x => x.PaymentId)
            .IsUnique();

        builder.HasIndex(x => new { x.UserId, x.ExpiresAt });

        builder.HasQueryFilter(x => !x.IsDeleted);
    }
}
