using Microsoft.Extensions.DependencyInjection.Extensions;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Features.Moderation;
using Microsoft.Extensions.DependencyInjection;
using StoryPlatform.Application.Features.CreatorAuthoring.Interfaces;
using StoryPlatform.Application.Features.CreatorAuthoring.Services;
using StoryPlatform.Application.Features.Auth.Interfaces;
using StoryPlatform.Application.Features.Moderation.Interfaces;
using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Application.Features.RoadmapTemplates.Interfaces;
using StoryPlatform.Application.Features.RoadmapTemplates.Services;
using StoryPlatform.Application.Features.ContentReports.Interfaces;
using StoryPlatform.Application.Features.ContentReports.Services;
using StoryPlatform.Application.Features.StoryRatings.Interfaces;
using StoryPlatform.Application.Features.StoryRatings.Services;
using StoryPlatform.Application.Features.Auth.Services;
using StoryPlatform.Application.Features.AIStoryInput.Guardrails;
using StoryPlatform.Application.Features.AIStoryInput.Interfaces;
using StoryPlatform.Application.Features.AIStoryInput.Services;
using StoryPlatform.Application.Features.ExistingStories.Interfaces;
using StoryPlatform.Application.Features.ExistingStories.Services;
using StoryPlatform.Application.Features.Stories.Interfaces;
using StoryPlatform.Application.Features.Stories.Services;
using StoryPlatform.Application.Features.StoryReview.Interfaces;
using StoryPlatform.Application.Features.StoryReview.Services;
using StoryPlatform.Application.Features.Outline.Guardrails;
using StoryPlatform.Application.Features.Outline.Interfaces;
using StoryPlatform.Application.Features.Outline.Services;
using StoryPlatform.Application.Features.ContentGeneration.Interfaces;
using StoryPlatform.Application.Features.ContentGeneration.Quality;
using StoryPlatform.Application.Features.ContentGeneration.Services;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.ChildProfiles.AccessCredentials.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.AccessCredentials.Services;
using StoryPlatform.Application.Features.ChildProfiles.ParentalGate.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.ParentalGate.Services;
using StoryPlatform.Application.Features.ChildProfiles.Learning.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Learning.Services;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Services;
using StoryPlatform.Application.Features.ChildProfiles.Safety.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Safety.Services;
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Services;
using StoryPlatform.Application.Features.ChildProfiles.Sessions.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Sessions.Services;
using StoryPlatform.Application.Features.ContentCategories.Interfaces;
using StoryPlatform.Application.Features.Badges.Interfaces;
using StoryPlatform.Application.Features.Badges.Services;
using StoryPlatform.Application.Features.ContentCategories.Services;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.Notifications.Services;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.AuditLogs.Services;
using StoryPlatform.Application.Features.Administration.Interfaces;
using StoryPlatform.Application.Features.Administration.Services;
using StoryPlatform.Application.Features.BusinessReports.Interfaces;
using StoryPlatform.Application.Features.BusinessReports.Services;
using StoryPlatform.Application.Features.Payments.Interfaces;
using StoryPlatform.Application.Features.Payments.Services;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Application.Features.PlanBenefits.Services;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;
using StoryPlatform.Application.Features.TokenQuota.Services;
using StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;
using StoryPlatform.Application.Features.ChildRoadmaps.Services;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;

namespace StoryPlatform.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<ICreatorAuthoringService, CreatorAuthoringService>();
        services.AddScoped<StoryPlatform.Application.Features.ParentAuthoring.ParentAuthoringService>();
        services.AddScoped<StoryPlatform.Application.Features.ParentAuthoring.IParentManualReadingAuthority>(sp =>
            sp.GetRequiredService<StoryPlatform.Application.Features.ParentAuthoring.ParentAuthoringService>());
        services.AddScoped<StoryPlatform.Application.Features.ParentAuthoring.ParentStoryPackageService>();
        services.AddScoped<StoryPlatform.Application.Features.ParentAuthoring.ParentStoryTrashService>();
        services.AddScoped<StoryPlatform.Application.Features.ParentAuthoring.ParentStoryPackageProcessor>();
        services.AddScoped<StoryPlatform.Application.Features.ParentAuthoring.ParentStoryPackageReader>();
        services.AddScoped<Features.CreatorAuthoring.Services.CreatorManualMediaService>();
        services.AddScoped<Features.CreatorAuthoring.Services.CreatorManualLearningService>();
        services.AddScoped<Features.CreatorAuthoring.Services.CreatorManualListeningService>();
        services.AddScoped<StoryPlatform.Application.Features.ParentAuthoring.ParentAssistanceService>();
        services.AddScoped<StoryPlatform.Application.Features.ParentAuthoring.OutlineExpansion.IOutlineExpansionService,
            StoryPlatform.Application.Features.ParentAuthoring.OutlineExpansion.OutlineExpansionService>();
        services.AddScoped<StoryPlatform.Application.Features.ParentAuthoring.AuthoringGuideService>();
        services.AddSingleton<StoryPlatform.Application.Features.ParentAuthoring.StoryOutlineTemplateService>();
        services.AddScoped<StoryPlatform.Application.Features.AuthoringGuideManagement.Interfaces.IAuthoringGuideManagementService,
            StoryPlatform.Application.Features.AuthoringGuideManagement.Services.AuthoringGuideManagementService>();
        services.AddScoped<StoryPlatform.Application.Features.ParentAuthoring.AuthoringGuideCatalogSeeder>();
        services.AddScoped<Features.AccessControl.Services.PermissionCatalogSeeder>();
        services.AddScoped<Features.ChildProfiles.Safety.Interfaces.IChildFeatureService, Features.ChildProfiles.Safety.Services.ChildFeatureService>();
        // Thay bản tĩnh do AddAppAuthorization đăng ký trước: runtime đọc quyền từ DB (đăng ký sau thắng khi resolve).
        services.AddSingleton<Features.AccessControl.Services.RolePermissionMemoryCache>();
        services.AddScoped<Features.AccessControl.Interfaces.IPermissionService, Features.AccessControl.Services.PermissionService>();
        services.AddScoped<Features.AccessControl.Interfaces.IRolePermissionAdminService, Features.AccessControl.Services.RolePermissionAdminService>();
        services.AddScoped<Features.AccessControl.Interfaces.IAccessPolicy, Features.AccessControl.Services.AccessPolicy>();
        services.AddScoped<Features.CreatorAssistance.Interfaces.ICreatorAssistanceService, Features.CreatorAssistance.Services.CreatorAssistanceService>();
        services.AddSingleton<Features.CreatorAssistance.Services.AssistanceCancellationRegistry>();
        services.AddScoped<IUserProvisioningService, UserProvisioningService>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IStaffActivationService, StaffActivationService>();
        services.AddScoped<IAccountDeletionService, AccountDeletionService>();
        services.AddScoped<IStoryService, StoryService>();
        services.AddScoped<IAIStoryInputService, AIStoryInputService>();
        services.AddScoped<StoryPlatform.Application.Abstractions.AI.IAccountAiActivityService,
            StoryPlatform.Application.Features.AiActivity.Services.AccountAiActivityService>();
        services.AddScoped<IChildProfileService, ChildProfileService>();
        services.AddScoped<IChildAgeRefreshService, ChildAgeRefreshService>();
        services.AddScoped<IChildProfileAccessGuard, ChildProfileAccessGuard>();
        services.AddScoped<IChildProfileEraser, ChildProfileEraser>();
        services.AddScoped<ILearningProfileService, LearningProfileService>();
        services.AddScoped<ISafetyPolicyService, SafetyPolicyService>();
        services.AddScoped<ReadingScheduleService>();
        services.AddScoped<IReadingScheduleService>(provider => provider.GetRequiredService<ReadingScheduleService>());
        services.AddScoped<IReadingTimeGate>(provider => provider.GetRequiredService<ReadingScheduleService>());
        services.AddScoped<IScreenTimeRecorder>(provider => provider.GetRequiredService<ReadingScheduleService>());
        services.AddScoped<IReadingHabitService, ReadingHabitService>();
        services.AddScoped<IChildAccessCredentialService, ChildAccessCredentialService>();
        services.AddScoped<IChildSessionRevoker, ChildSessionRevoker>();
        services.AddScoped<IParentalGateService, ParentalGateService>();
        services.AddScoped<IContentCategoryService, ContentCategoryService>();
        services.AddScoped<IBadgeDefinitionService, BadgeDefinitionService>();
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<INotificationRetentionService, NotificationRetentionService>();
        services.AddScoped<IAuditLogQueryService, AuditLogQueryService>();
        services.AddScoped<IAuditLogWriter, AuditLogWriter>();
        services.TryAddSingleton(new GrayZoneOptions());
        services.AddScoped<IGrayZoneEvaluator, GrayZoneEvaluator>();
        services.AddScoped<Features.Moderation.Rubrics.ModerationRubricService>();
        services.AddScoped<Features.Moderation.Rubrics.IModerationRubricSource>(sp => sp.GetRequiredService<Features.Moderation.Rubrics.ModerationRubricService>());
        services.AddScoped<GrayZoneWorkflowService>();
        services.AddScoped<GrayZoneContentCheckService>();
        services.AddScoped<GrayZoneCheckRecoveryService>();
        services.AddScoped<IModerationQueueService, ModerationQueueService>();
        services.AddScoped<IStoryUsageImpactReader, StoryUsageImpactReader>();
        services.AddScoped<IModerationStatisticsService, ModerationStatisticsService>();
        services.AddScoped<IModerationReviewViewService, ModerationReviewViewService>();
        services.AddScoped<IModerationSweepService, ModerationSweepService>();
        services.AddScoped<IPublicStoryReviewService, PublicStoryReviewService>();
        services.AddScoped<IPublicStorySubmissionService, PublicStorySubmissionService>();
        services.AddScoped<ICreatorPublicationService, CreatorPublicationService>();
        services.AddScoped<IStoryIdeaReuseService, StoryIdeaReuseService>();
        services.AddScoped<IReportableStoryResolver, ReportableStoryResolver>();
        services.AddScoped<IContentReportService, ContentReportService>();
        services.AddScoped<IContentReportReviewService, ContentReportReviewService>();
        services.AddScoped<IStoryRatingService, StoryRatingService>();
        services.AddScoped<IStoryRatingModerationService, StoryRatingModerationService>();
        // Hệ quả của Archive: thứ tự đăng ký = thứ tự chạy.
        services.AddScoped<IStoryArchiveHandler, PendingSubmissionArchiveHandler>();
        services.AddScoped<IStoryArchiveHandler, ReadingSessionArchiveHandler>();
        services.AddScoped<IStoryArchiveHandler, ChildRoadmapArchiveHandler>();
        // Cấp Creator đối tác (Luồng 5, 5g): cùng một instance xét cấp và xử lý mất cấp khi truyện bị gỡ vì vi phạm.
        services.AddScoped<Features.CreatorPayouts.Interfaces.ICreatorPayoutService, Features.CreatorPayouts.Services.CreatorPayoutService>();
        services.AddScoped<Features.CreatorTiers.Services.CreatorTierService>();
        services.AddScoped<Features.CreatorTiers.Interfaces.ICreatorTierService>(
            provider => provider.GetRequiredService<Features.CreatorTiers.Services.CreatorTierService>());
        services.AddScoped<IStoryArchiveHandler>(
            provider => provider.GetRequiredService<Features.CreatorTiers.Services.CreatorTierService>());
        services.AddScoped<IStoryArchiveConsequences, StoryArchiveConsequences>();
        services.AddScoped<IReadingSessionInterruptService, ReadingSessionInterruptService>();
        services.AddScoped<IChildRoadmapAdvancer, ChildRoadmapAdvancer>();
        services.AddScoped<IChildRoadmapEligibility, ChildRoadmapEligibility>();
        services.AddScoped<IChildRoadmapInserter, ChildRoadmapInserter>();
        services.AddScoped<IChildRoadmapNotifier, ChildRoadmapNotifier>();
        services.AddScoped<IChildRoadmapProgressRecorder, ChildRoadmapProgressRecorder>();
        services.AddScoped<IChildRoadmapService, ChildRoadmapService>();
        services.AddScoped<IChildRoadmapEnrollmentService, ChildRoadmapEnrollmentService>();
        services.AddScoped<IChildSkillReportService, ChildSkillReportService>();
        services.AddScoped<IMyRoadmapService, MyRoadmapService>();
        services.AddScoped<IChildStoryBrowseService, ChildStoryBrowseService>();
        services.AddScoped<IChildMediaUrlSigner, ChildMediaUrlSigner>();
        services.AddScoped<StoryPlatform.Application.Features.Stories.Interfaces.IStoryCoverResolver, StoryPlatform.Application.Features.Stories.Services.StoryCoverResolver>();
        services.AddScoped<StoryPlatform.Application.Features.Stories.Interfaces.IStoryCoverService, StoryPlatform.Application.Features.Stories.Services.StoryCoverService>();
        services.AddScoped<IChildReadingService, ChildReadingService>();
        services.AddSingleton<StorytellingTurnGuard>();
        services.AddSingleton<StorytellingSessionMemory>();
        services.AddScoped<IChildStorytellingService, ChildStorytellingService>();
        services.AddScoped<IStorytellingAiConsent, StorytellingAiConsent>();
        services.AddScoped<IChildRewardService, ChildRewardService>();
        services.AddScoped<IParentReadingFeedbackService, ParentReadingFeedbackService>();
        services.AddScoped<IChildStoryProgressReader, ParentReadingFeedbackService>();
        services.AddScoped<IParentStorySummaryService, ParentStorySummaryService>();
        services.AddScoped<IParentReadAloudRecordingService, ParentReadAloudRecordingService>();
        services.AddScoped<IChildStoryReflectionService, ChildStoryReflectionService>();
        services.AddScoped<IParentStoryReflectionService, ParentStoryReflectionService>();
        services.AddScoped<IChildQuizService, ChildQuizService>();
        services.AddScoped<IChildListeningService, ChildListeningService>();
        services.AddScoped<IChildFreeAnswerService, ChildFreeAnswerService>();
        services.AddScoped<IChildNotebookService, ChildNotebookService>();
        services.AddScoped<IChildReadAloudService, ChildReadAloudService>();
        services.AddScoped<IChildStorySummaryService, ChildStorySummaryService>();
        services.AddScoped<IRoadmapLibraryService, RoadmapLibraryService>();
        services.AddScoped<IPublishedContentReviewService, PublishedContentReviewService>();
        services.AddScoped<IRoadmapSubmissionChecker, RoadmapSubmissionChecker>();
        services.AddScoped<IRoadmapTemplateService, RoadmapTemplateService>();
        services.AddScoped<IRoadmapReviewService, RoadmapReviewService>();
        services.AddScoped<IStaffAccountService, StaffAccountService>();
        services.AddScoped<ICreatorAccountService, CreatorAccountService>();
        services.AddScoped<IParentAccountService, ParentAccountService>();
        services.AddScoped<
            Features.CreatorApplications.Interfaces.ICreatorApplicationService,
            Features.CreatorApplications.Services.CreatorApplicationService>();
        services.AddScoped<IBusinessReportService, BusinessReportService>();
        services.AddScoped<IRevenueStatisticsService, RevenueStatisticsService>();
        services.AddScoped<Features.AdminStatistics.Interfaces.IAdminStatisticsService, Features.AdminStatistics.Services.AdminStatisticsService>();
        services.AddScoped<IUserAccountStatisticsService, UserAccountStatisticsService>();
        services.AddScoped<StoryPlatform.Application.Features.CreatorStatistics.Interfaces.ICreatorStatisticsService, StoryPlatform.Application.Features.CreatorStatistics.Services.CreatorStatisticsService>();
        services.AddScoped<IPaymentService, PaymentService>();
        services.AddScoped<ITokenQuotaService, TokenQuotaService>();
        services.AddScoped<IPlanSettingsProvider, PlanSettingsProvider>();
        services.AddScoped<IPlanBenefitService, PlanBenefitService>();
        services.AddScoped<IPlanSettingsService, PlanSettingsService>();
        services.AddScoped<IPlanUsageService, PlanUsageService>();
        services.AddScoped<StoryPlatform.Application.Features.ChildProfiles.ReadingSlots.IReadingSlotService, StoryPlatform.Application.Features.ChildProfiles.ReadingSlots.ReadingSlotService>();
        services.AddScoped<IPaymentExpirySweepService, PaymentExpirySweepService>();
        services.AddScoped<ISubscriptionService, SubscriptionService>();
        services.AddScoped<IPaymentReconciliationService, PaymentReconciliationService>();
        services.AddSingleton<IInputGuardrail, RuleBasedInputGuardrail>();
        services.AddScoped<StoryPlatform.Application.Features.GenerationFailures.IBlockedContentAttributor, StoryPlatform.Application.Features.GenerationFailures.BlockedContentAttributor>();
        services.AddScoped<OutlineService>();
        services.AddScoped<IOutlineService>(provider => provider.GetRequiredService<OutlineService>());
        services.AddScoped<IOutlineJobProcessor>(provider => provider.GetRequiredService<OutlineService>());
        services.AddSingleton<IOutlineReviewGuardrail, RuleBasedOutlineReviewGuardrail>();
        services.AddScoped<ListeningInteractionGenerator>();
        services.AddScoped<ContentGenerationService>();
        services.AddScoped<IContentGenerationService>(provider => provider.GetRequiredService<ContentGenerationService>());
        services.AddScoped<IContentGenerationJobProcessor>(provider => provider.GetRequiredService<ContentGenerationService>());
        services.AddSingleton<IContentQualityEvaluator, RuleBasedContentQualityEvaluator>();
        services.AddSingleton<IStoryBlockParser, StoryBlockParser>();
        services.AddSingleton<ISceneCoverageValidator, SceneCoverageValidator>();
        services.AddSingleton<IMediaContextBuilder, MediaContextBuilder>();
        services.AddSingleton<IProviderMediaContextProjector, ProviderMediaContextProjector>();
        services.AddSingleton<IMediaOutboundPrivacyGuard, DeterministicMediaOutboundPrivacyGuard>();
        services.AddSingleton<IStorySegmentService, StorySegmentService>();
        services.AddSingleton<SemanticSceneSegmentationService>(); // Orchestrator: primary (LLM) + fallback (paragraph)
        services.AddSingleton<ISceneSegmentationProvider>(sp => sp.GetRequiredService<SemanticSceneSegmentationService>());
        services.AddSingleton<ISceneSpecificationBuilder, SceneSpecificationBuilder>();
        services.AddScoped<IMediaReadinessService, MediaReadinessService>();
        services.AddScoped<MediaGenerationService>();
        services.AddScoped<IMediaGenerationService>(provider => provider.GetRequiredService<MediaGenerationService>());
        services.AddScoped<IMediaGenerationJobProcessor>(provider => provider.GetRequiredService<MediaGenerationService>());
        services.AddScoped<IStorytellingPackageService, StorytellingPackageService>();

        // Story Review
        services.AddSingleton<IProposalCache, InMemoryProposalCache>();
        services.AddSingleton<IReviewCompletionStore, InMemoryReviewCompletionStore>();
        services.AddScoped<Features.ContentGeneration.Services.LearningItemGenerator>();
        services.AddScoped<ILearningArtifactService, LearningArtifactService>();
        services.AddScoped<IStoryReviewService, StoryReviewService>();
        services.AddScoped<IProposalService, ProposalService>();

        // Existing Story (Luồng 2)
        services.AddScoped<IStableVersionArtifactHandoffService, StableVersionArtifactHandoffService>();
        services.AddSingleton<IExistingStoryEvaluationCache, InMemoryExistingStoryEvaluationCache>();
        services.AddScoped<IExistingStoryEvaluationService, ExistingStoryEvaluationService>();
        services.AddScoped<IExistingStoryService, ExistingStoryService>();

        // Storytelling Events & Reward Campaigns
        services.AddScoped<Features.Events.Interfaces.IEventManagementService, Features.Events.Services.EventManagementService>();
        services.AddScoped<Features.Events.Interfaces.IEventParticipationService, Features.Events.Services.EventParticipationService>();
        services.AddScoped<Features.Events.Interfaces.IEventRewardService, Features.Events.Services.EventRewardService>();
        services.AddScoped<Features.Events.Interfaces.IEventResultsQueryService, Features.Events.Services.EventResultsQueryService>();
        services.AddScoped<Features.Events.Interfaces.IEventResultSweepService, Features.Events.Services.EventResultSweepService>();
        services.AddScoped<Features.Events.Interfaces.IEventIntegrationHooks, Features.Events.Services.EventIntegrationHooks>();
        services.AddScoped<Features.CreatorAuthoring.Interfaces.ICreatorStoryTrashService, Features.CreatorAuthoring.Services.CreatorStoryTrashService>();
        services.AddScoped<Features.CreatorAuthoring.Interfaces.IStoryTrashExpirationService, Features.CreatorAuthoring.Services.StoryTrashExpirationService>();
        services.TryAddScoped<IRealtimeActivityPublisher, NoOpRealtimeActivityPublisher>();

        return services;
    }
}
