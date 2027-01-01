using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class StoryConfiguration : IEntityTypeConfiguration<Story>
{
    public void Configure(EntityTypeBuilder<Story> builder)
    {
        builder.ToTable("stories", t => t.HasCheckConstraint("CK_Story_ScopeChild",
            "(\"Scope\" = 'Parent' AND \"Source\" = 'Ai' AND \"ChildProfileId\" IS NULL AND \"FamilyAudienceChildIdsJson\" IS NOT NULL) OR (\"FamilyAudienceChildIdsJson\" IS NULL AND ((\"Scope\" = 'Parent' AND ((\"ChildProfileId\" IS NOT NULL AND \"ChildProfileId\" > 0) OR (\"Source\" = 'Manual' AND \"ChildProfileId\" IS NULL AND \"CreateOperationId\" IS NOT NULL AND \"CreateOperationId\" <> ''))) OR (\"Scope\" = 'Creator' AND \"ChildProfileId\" IS NULL)))"));

        builder.HasKey(s => s.Id);
        builder.Property(s => s.ListeningTargetAge).IsRequired(false);

        builder.Property(s => s.Scope)
            .HasConversion<string>()
            .HasMaxLength(30)
            .HasDefaultValue(StoryPlatform.Domain.Enums.StoryScope.Parent)
            .HasSentinel(StoryPlatform.Domain.Enums.StoryScope.Parent)
            .IsRequired();
        builder.Property(s => s.AuthoringRevisionToken).HasMaxLength(32).IsRequired().IsConcurrencyToken();
        builder.Property(s => s.ExperienceMode).HasMaxLength(20).IsRequired();
        builder.Property(s => s.WritingPurpose).HasMaxLength(30);
        builder.Property(s => s.CreateOperationId).HasMaxLength(100);
        builder.Property(s => s.CreateRequestHash).HasMaxLength(64);
        builder.Property(s => s.CreateResponseJson).HasColumnType("text");
        builder.HasIndex(s => new { s.AuthorUserId, s.CreateOperationId }).IsUnique()
            .HasFilter("\"CreateOperationId\" IS NOT NULL");

        builder.Property(s => s.Title)
            .HasMaxLength(200);

        builder.Property(s => s.Description)
            .HasMaxLength(1000);

        builder.Property(s => s.AgeBand)
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(s => s.VocabularyLevel)
            .HasMaxLength(20);

        builder.Property(s => s.Genre)
            .HasMaxLength(50);

        builder.Property(s => s.MoralLesson)
            .HasMaxLength(500);

        builder.Property(s => s.Language)
            .HasMaxLength(10)
            .IsRequired();

        builder.Property(s => s.CoverImageUrl)
            .HasMaxLength(500);

        builder.Property(s => s.Source)
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(s => s.OutputMode)
            .HasConversion<string>()
            .HasMaxLength(30)
            .HasDefaultValue(StoryPlatform.Domain.Enums.StoryOutputMode.Learning)
            .HasSentinel(StoryPlatform.Domain.Enums.StoryOutputMode.Learning)
            .IsRequired();

        builder.Property(s => s.Status)
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(s => s.ArchivedReason)
            .HasConversion<string>()
            .HasMaxLength(30);

        builder.Property(s => s.ModerationOutcome)
            .HasConversion<string>()
            .HasMaxLength(40)
            .HasDefaultValue(StoryPlatform.Domain.Enums.StoryModerationOutcome.None)
            .HasSentinel(StoryPlatform.Domain.Enums.StoryModerationOutcome.None)
            .IsRequired();

        builder.Property(s => s.ViolatedPartsJson)
            .HasColumnType("jsonb");

        builder.HasOne(s => s.ModerationTargetVersion)
            .WithMany()
            .HasForeignKey(s => s.ModerationTargetVersionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Property(s => s.IdeaReuseAllowed)
            .HasDefaultValue(false);

        builder.HasOne(s => s.LatestIdeaReuseReview)
            .WithMany()
            .HasForeignKey(s => s.LatestIdeaReuseReviewId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(s => s.SourceStory)
            .WithMany()
            .HasForeignKey(s => s.SourceStoryId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(s => s.SourceStoryId);

        builder.Property(s => s.TrashedAt);
        builder.Property(s => s.RestoreDeadlineAt);
        builder.Property(s => s.TrashKind)
            .HasConversion<string>()
            .HasMaxLength(30);
        builder.Property(s => s.TrashPurgeStartedAt);
        builder.Property(s => s.WorkspaceRemovedAt);

        builder.HasIndex(s => new { s.AuthorUserId, s.TrashedAt, s.WorkspaceRemovedAt });
        builder.HasIndex(s => new { s.TrashedAt, s.RestoreDeadlineAt })
            .HasFilter("\"TrashedAt\" IS NOT NULL AND \"WorkspaceRemovedAt\" IS NULL");

        builder.Property(s => s.EverGrayZone).HasDefaultValue(false);

        builder.Property(s => s.AiActivityMode)
            .HasConversion<string>()
            .HasMaxLength(30)
            .HasDefaultValue(StoryPlatform.Domain.Enums.AiActivityMode.None)
            .HasSentinel(StoryPlatform.Domain.Enums.AiActivityMode.None)
            .IsRequired();

        builder.Property(s => s.AiActivityStartedAt);

        // Foreign key to UserAccount (Author)
        builder.HasOne(s => s.Author)
            .WithMany(u => u.Stories)
            .HasForeignKey(s => s.AuthorUserId)
            .OnDelete(DeleteBehavior.Restrict);

        // Foreign key to ChildProfile (owner of the story)
        builder.HasOne(s => s.ChildProfile)
            .WithMany()
            .HasForeignKey(s => s.ChildProfileId)
            .OnDelete(DeleteBehavior.Restrict);

        // Soft delete global filter
        builder.HasQueryFilter(s => !s.IsDeleted);
    }
}
