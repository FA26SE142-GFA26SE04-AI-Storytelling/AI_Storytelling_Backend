using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class MediaAssetConfiguration : IEntityTypeConfiguration<MediaAsset>
{
    public void Configure(EntityTypeBuilder<MediaAsset> builder)
    {
        builder.ToTable("media_assets", table =>
        {
            table.HasCheckConstraint("CK_media_assets_attempt_count", "\"AttemptCount\" >= 0");
            table.HasCheckConstraint(
                "CK_media_assets_segment_required_for_audio",
                "\"Type\" <> 'TtsAudio' OR \"StorySegmentId\" IS NOT NULL");
            table.HasCheckConstraint(
                "CK_media_assets_segment_must_be_null_for_illustration",
                "\"Type\" <> 'Illustration' OR \"StorySegmentId\" IS NULL");
            table.HasCheckConstraint(
                "CK_media_assets_beat_required_for_illustration",
                "\"Type\" <> 'Illustration' OR \"StorySceneId\" IS NULL OR \"IllustrationBeatId\" IS NOT NULL");
            table.HasCheckConstraint(
                "CK_media_assets_beat_must_be_null_for_audio",
                "\"Type\" <> 'TtsAudio' OR \"IllustrationBeatId\" IS NULL");
            table.HasCheckConstraint(
                "CK_media_assets_vocabulary_required_for_vocabulary_audio",
                "\"Type\" <> 'VocabularyAudio' OR \"StoryVocabularyId\" IS NOT NULL");
            table.HasCheckConstraint(
                "CK_media_assets_interaction_required_for_listening_audio",
                "\"Type\" <> 'ListeningAudio' OR \"ListeningInteractionId\" IS NOT NULL");
            table.HasCheckConstraint(
                "CK_media_assets_option_required_for_listening_image",
                "\"Type\" <> 'ListeningImage' OR \"ListeningInteractionOptionId\" IS NOT NULL");
            table.HasCheckConstraint(
                "CK_media_assets_quiz_item_required_for_quiz_audio",
                "\"Type\" <> 'QuizAudio' OR \"QuizItemId\" IS NOT NULL");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Source).HasConversion<string>().HasMaxLength(20).HasDefaultValue(StoryPlatform.Domain.Enums.MediaAssetSource.AiGenerated);
        builder.Property(x => x.IsCurrent).HasDefaultValue(true);
        builder.HasOne<MediaAsset>().WithMany().HasForeignKey(x => x.ReplacesMediaAssetId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.StoryVersionId, x.RequestedPackageRevision });

        builder.Property(x => x.Type)
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(x => x.ValidationStatus)
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(x => x.Url).HasMaxLength(500);
        builder.Property(x => x.PreviewUrl).HasMaxLength(520);
        builder.Property(x => x.MimeType).HasMaxLength(100);
        builder.Property(x => x.Provider).HasMaxLength(50);
        builder.Property(x => x.Model).HasMaxLength(120);
        builder.Property(x => x.ProviderRequestId).HasMaxLength(120);
        builder.Property(x => x.ProviderAssetId).HasMaxLength(200);
        builder.Property(x => x.WordTimings).HasColumnType("text");
        builder.Property(x => x.WordTimingUnavailable).HasDefaultValue(false);
        builder.Property(x => x.ValidationResultJson).HasColumnType("text");
        builder.Property(x => x.LastValidationReason).HasMaxLength(500);

        builder.HasOne(x => x.StoryVersion)
            .WithMany()
            .HasForeignKey(x => x.StoryVersionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.StoryScene)
            .WithMany()
            .HasForeignKey(x => x.StorySceneId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.StorySegment)
            .WithMany()
            .HasForeignKey(x => x.StorySegmentId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.IllustrationBeat)
            .WithMany()
            .HasForeignKey(x => x.IllustrationBeatId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.StoryVocabulary)
            .WithMany()
            .HasForeignKey(x => x.StoryVocabularyId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.ListeningInteraction)
            .WithMany()
            .HasForeignKey(x => x.ListeningInteractionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.ListeningInteractionOption)
            .WithMany()
            .HasForeignKey(x => x.ListeningInteractionOptionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.QuizItem)
            .WithMany()
            .HasForeignKey(x => x.QuizItemId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.QuizItemId)
            .HasFilter("\"QuizItemId\" IS NOT NULL");

        builder.Property(x => x.AudioPartKey).HasMaxLength(30);
        builder.HasIndex(x => x.ListeningInteractionId)
            .HasFilter("\"ListeningInteractionId\" IS NOT NULL");

        builder.HasIndex(x => new { x.IllustrationBeatId, x.Type })
            .IsUnique()
            .HasFilter("\"IllustrationBeatId\" IS NOT NULL AND \"IsDeleted\" = false AND \"IsCurrent\" = true AND \"ParentStoryPackageId\" IS NULL");

        builder.HasIndex(x => new { x.StorySegmentId, x.Type })
            .IsUnique()
            .HasFilter("\"StorySegmentId\" IS NOT NULL AND \"IsDeleted\" = false AND \"IsCurrent\" = true AND \"ParentStoryPackageId\" IS NULL");
        builder.HasIndex(x => new { x.StoryVocabularyId, x.Type })
            .IsUnique()
            .HasFilter("\"StoryVocabularyId\" IS NOT NULL AND \"IsDeleted\" = false AND \"IsCurrent\" = true AND \"ParentStoryPackageId\" IS NULL");
        builder.HasIndex(x => new { x.ParentStoryPackageId, x.IllustrationBeatId, x.Type }).IsUnique()
            .HasFilter("\"ParentStoryPackageId\" IS NOT NULL AND \"IllustrationBeatId\" IS NOT NULL AND \"IsDeleted\" = false AND \"IsCurrent\" = true");
        builder.HasIndex(x => new { x.ParentStoryPackageId, x.StorySegmentId, x.Type }).IsUnique()
            .HasFilter("\"ParentStoryPackageId\" IS NOT NULL AND \"StorySegmentId\" IS NOT NULL AND \"IsDeleted\" = false AND \"IsCurrent\" = true");
        builder.Property(x => x.RegenerationFeedback).HasMaxLength(1000);
        builder.HasIndex(x => x.ModerationFindingId).HasFilter("\"ModerationFindingId\" IS NOT NULL");
        builder.HasIndex(x => x.ReplacesMediaAssetId).IsUnique()
            .HasFilter("\"ReplacesMediaAssetId\" IS NOT NULL AND \"ReplacementResolvedAt\" IS NULL AND \"IsDeleted\" = false");

        builder.HasQueryFilter(x => !x.IsDeleted);
    }
}
