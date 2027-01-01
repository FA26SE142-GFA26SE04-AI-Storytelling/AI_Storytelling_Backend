using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Application.Features.PlanBenefits.Services;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class PlanSettingsConfiguration : IEntityTypeConfiguration<PlanSettings>
{
    private static readonly DateTime SeedCreatedAt = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public void Configure(EntityTypeBuilder<PlanSettings> builder)
    {
        builder.ToTable("plan_settings", table =>
        {
            table.HasCheckConstraint("CK_plan_settings_fund_percent",
                "\"ReadingFundPercent\" BETWEEN 0 AND 100 AND \"CreativeFundPercent\" BETWEEN 0 AND 100");
            table.HasCheckConstraint("CK_plan_settings_add_on_fund_percent",
                "\"AddOnFundPercent\" BETWEEN 0 AND 100");
            table.HasCheckConstraint("CK_plan_settings_min_read_seconds",
                "\"MinimumReadSeconds\" BETWEEN 1 AND 3600");
            table.HasCheckConstraint("CK_plan_settings_min_payout",
                "\"MinimumPayoutVnd\" BETWEEN 0 AND 1000000000");
            table.HasCheckConstraint("CK_plan_settings_creator_period_close_day",
                "\"CreatorPeriodCloseDay\" BETWEEN 1 AND 28");
            table.HasCheckConstraint("CK_plan_settings_payout_account_change_hold_days",
                $"\"PayoutAccountChangeHoldDays\" BETWEEN 0 AND {PlanSettingsService.MaxPayoutAccountChangeHoldDays}");
            table.HasCheckConstraint("CK_plan_settings_valid_read_limits",
                $"\"ValidReadsPerStoryPerChildPerDay\" BETWEEN 1 AND {PlanSettingsService.MaxValidReadsPerStoryPerChildPerDay} AND " +
                $"\"ValidReadsPerChildPerDay\" BETWEEN 1 AND {PlanSettingsService.MaxValidReadsPerChildPerDay} AND " +
                $"\"ValidReadsPerFamilyPerMonth\" BETWEEN 1 AND {PlanSettingsService.MaxValidReadsPerFamilyPerMonth}");
            table.HasCheckConstraint("CK_plan_settings_partner_criteria",
                $"\"PartnerWindowDays\" BETWEEN {PlanSettingsService.MinPartnerWindowDays} AND {PlanSettingsService.MaxPartnerWindowDays} AND " +
                $"\"PartnerMinPublishedStories\" BETWEEN {PlanSettingsService.MinPartnerMinPublishedStories} AND {PlanSettingsService.MaxPartnerMinPublishedStories} AND " +
                $"\"PartnerMinCompletionPercent\" BETWEEN {PlanSettingsService.MinPartnerMinCompletionPercent} AND {PlanSettingsService.MaxPartnerMinCompletionPercent} AND " +
                $"\"PartnerMinValidReads\" BETWEEN {PlanSettingsService.MinPartnerMinValidReads} AND {PlanSettingsService.MaxPartnerMinValidReads} AND " +
                $"\"PartnerMaxViolationRemovals\" BETWEEN {PlanSettingsService.MinPartnerMaxViolationRemovals} AND {PlanSettingsService.MaxPartnerMaxViolationRemovals}");
            table.HasCheckConstraint("CK_plan_settings_ai_token_budget",
                $"\"AiTokenBudgetPerCredit\" BETWEEN {PlanSettingsService.MinAiTokenBudgetPerCredit} AND {PlanSettingsService.MaxAiTokenBudgetPerCredit} AND " +
                "\"AiCreditRefundMaxUsedPercent\" BETWEEN 0 AND 100");
            // Ép sang số thực: SQLite (test) lưu decimal dạng TEXT nên so trực tiếp với số sẽ thành so chuỗi.
            table.HasCheckConstraint("CK_plan_settings_ai_token_price",
                $"CAST(\"AiInputPricePerMillionTokensVnd\" AS DOUBLE PRECISION) BETWEEN 0 AND {PlanSettingsService.MaxAiTokenPricePerMillionVnd} AND " +
                $"CAST(\"AiOutputPricePerMillionTokensVnd\" AS DOUBLE PRECISION) BETWEEN 0 AND {PlanSettingsService.MaxAiTokenPricePerMillionVnd}");
            table.HasCheckConstraint("CK_plan_settings_ai_media_price",
                $"CAST(\"AiImageOutputPricePerMillionTokensVnd\" AS DOUBLE PRECISION) BETWEEN 0 AND {PlanSettingsService.MaxAiTokenPricePerMillionVnd} AND " +
                $"CAST(\"AiSpeechOutputPricePerMillionTokensVnd\" AS DOUBLE PRECISION) BETWEEN 0 AND {PlanSettingsService.MaxAiTokenPricePerMillionVnd} AND " +
                $"CAST(\"AiSpeechToTextPricePerMinuteVnd\" AS DOUBLE PRECISION) BETWEEN 0 AND {PlanSettingsService.MaxAiTokenPricePerMillionVnd}");
        });

        builder.HasKey(x => x.Id);
        builder.HasQueryFilter(x => !x.IsDeleted);

        builder.Property(x => x.PayoutAccountChangeHoldDays).HasDefaultValue(3).HasSentinel(3);

        builder.Property(x => x.ValidReadsPerStoryPerChildPerDay).HasDefaultValue(PlanSettingsService.DefaultValidReadsPerStoryPerChildPerDay);
        builder.Property(x => x.ValidReadsPerChildPerDay).HasDefaultValue(PlanSettingsService.DefaultValidReadsPerChildPerDay);
        builder.Property(x => x.ValidReadsPerFamilyPerMonth).HasDefaultValue(PlanSettingsService.DefaultValidReadsPerFamilyPerMonth);
        builder.Property(x => x.PartnerWindowDays).HasDefaultValue(PlanSettings.DefaultPartnerWindowDays)
            .HasSentinel(PlanSettings.DefaultPartnerWindowDays);
        builder.Property(x => x.PartnerMinPublishedStories).HasDefaultValue(PlanSettings.DefaultPartnerMinPublishedStories)
            .HasSentinel(PlanSettings.DefaultPartnerMinPublishedStories);
        builder.Property(x => x.PartnerMinCompletionPercent).HasDefaultValue(PlanSettings.DefaultPartnerMinCompletionPercent)
            .HasSentinel(PlanSettings.DefaultPartnerMinCompletionPercent);
        builder.Property(x => x.PartnerMinValidReads).HasDefaultValue(PlanSettings.DefaultPartnerMinValidReads)
            .HasSentinel(PlanSettings.DefaultPartnerMinValidReads);
        builder.Property(x => x.PartnerMaxViolationRemovals).HasDefaultValue(PlanSettings.DefaultPartnerMaxViolationRemovals);
        builder.Property(x => x.ParentMonthlySubmitCredits).HasDefaultValue(PlanSettings.DefaultParentMonthlySubmitCredits)
            .HasSentinel(PlanSettings.DefaultParentMonthlySubmitCredits);
        builder.Property(x => x.LearningRegenerationLimit).HasDefaultValue(PlanSettings.DefaultLearningRegenerationLimit)
            .HasSentinel(PlanSettings.DefaultLearningRegenerationLimit);
        builder.Property(x => x.AiTokenBudgetPerCredit).HasDefaultValue(PlanSettings.DefaultAiTokenBudgetPerCredit)
            .HasSentinel(PlanSettings.DefaultAiTokenBudgetPerCredit);
        builder.Property(x => x.AiCreditRefundMaxUsedPercent).HasDefaultValue(PlanSettings.DefaultAiCreditRefundMaxUsedPercent)
            .HasSentinel(PlanSettings.DefaultAiCreditRefundMaxUsedPercent);
        builder.Property(x => x.AiInputPricePerMillionTokensVnd).HasPrecision(18, 2);
        builder.Property(x => x.AiOutputPricePerMillionTokensVnd).HasPrecision(18, 2);
        builder.Property(x => x.AiImageOutputPricePerMillionTokensVnd).HasPrecision(18, 2);
        builder.Property(x => x.AiSpeechOutputPricePerMillionTokensVnd).HasPrecision(18, 2);
        builder.Property(x => x.AiSpeechToTextPricePerMinuteVnd).HasPrecision(18, 2);

        // Dòng cấu hình duy nhất, giá trị mặc định theo Luồng 5 (5a).
        builder.HasData(new PlanSettings { Id = PlanSettings.SingletonId, CreatedAt = SeedCreatedAt });
    }
}
