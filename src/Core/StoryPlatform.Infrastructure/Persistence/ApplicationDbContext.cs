using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence;

public class ApplicationDbContext : DbContext, IDataProtectionKeyContext
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options)
    {
    }

    public DbSet<UserAccount> Users => Set<UserAccount>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<Story> Stories => Set<Story>();
    public DbSet<ParentStoryPackage> ParentStoryPackages => Set<ParentStoryPackage>();
    public DbSet<ParentStoryOperation> ParentStoryOperations => Set<ParentStoryOperation>();

    // Child profile & supervision
    public DbSet<ChildProfile> ChildProfiles => Set<ChildProfile>();
    public DbSet<LearningProfile> LearningProfiles => Set<LearningProfile>();
    public DbSet<LearningProfileTopic> LearningProfileTopics => Set<LearningProfileTopic>();
    public DbSet<LearningProfileSkill> LearningProfileSkills => Set<LearningProfileSkill>();
    public DbSet<ContentCategory> ContentCategories => Set<ContentCategory>();
    public DbSet<StorySummary> StorySummaries => Set<StorySummary>();
    public DbSet<StorySummaryFlag> StorySummaryFlags => Set<StorySummaryFlag>();
    public DbSet<ReadAloudRecording> ReadAloudRecordings => Set<ReadAloudRecording>();
    public DbSet<StoryReflection> StoryReflections => Set<StoryReflection>();

    public DbSet<SafetyPolicy> SafetyPolicies => Set<SafetyPolicy>();
    public DbSet<ReadingSchedule> ReadingSchedules => Set<ReadingSchedule>();
    public DbSet<ReadingScheduleWindow> ReadingScheduleWindows => Set<ReadingScheduleWindow>();
    public DbSet<SafetyPolicyCategory> SafetyPolicyCategories => Set<SafetyPolicyCategory>();
    public DbSet<ChildAccessCredential> ChildAccessCredentials => Set<ChildAccessCredential>();
    public DbSet<ChildSession> ChildSessions => Set<ChildSession>();

    // Story content & generation
    public DbSet<StoryCategory> StoryCategories => Set<StoryCategory>();
    public DbSet<StoryVersion> StoryVersions => Set<StoryVersion>();
    public DbSet<StoryAuthoringOperation> StoryAuthoringOperations => Set<StoryAuthoringOperation>();
    public DbSet<StoryAssistanceTask> StoryAssistanceTasks => Set<StoryAssistanceTask>();
    public DbSet<ParentOutlineExpansion> ParentOutlineExpansions => Set<ParentOutlineExpansion>();
    public DbSet<StoryAssistanceStep> StoryAssistanceSteps => Set<StoryAssistanceStep>();
    public DbSet<StoryGenerationJob> StoryGenerationJobs => Set<StoryGenerationJob>();
    public DbSet<StoryGenerationRequest> StoryGenerationRequests => Set<StoryGenerationRequest>();
    public DbSet<StoryVocabulary> StoryVocabularies => Set<StoryVocabulary>();
    public DbSet<QuizItem> QuizItems => Set<QuizItem>();
    public DbSet<ListeningInteraction> ListeningInteractions => Set<ListeningInteraction>();
    public DbSet<ListeningInteractionOption> ListeningInteractionOptions => Set<ListeningInteractionOption>();
    public DbSet<ListeningInteractionAttempt> ListeningInteractionAttempts => Set<ListeningInteractionAttempt>();
    public DbSet<MediaAsset> MediaAssets => Set<MediaAsset>();
    public DbSet<MediaAssetGenerationTask> MediaAssetGenerationTasks => Set<MediaAssetGenerationTask>();
    public DbSet<LearningArtifactGenerationBatch> LearningArtifactGenerationBatches => Set<LearningArtifactGenerationBatch>();
    public DbSet<StoryScene> StoryScenes => Set<StoryScene>();
    public DbSet<IllustrationBeat> IllustrationBeats => Set<IllustrationBeat>();
    public DbSet<StorySegment> StorySegments => Set<StorySegment>();
    public DbSet<MediaContext> MediaContexts => Set<MediaContext>();
    public DbSet<PromptCatalogVersion> PromptCatalogVersions => Set<PromptCatalogVersion>();
    public DbSet<AuthoringGuideCatalog> AuthoringGuideCatalogs => Set<AuthoringGuideCatalog>();
    public DbSet<AuthoringGuideCatalogVersion> AuthoringGuideCatalogVersions => Set<AuthoringGuideCatalogVersion>();
    public DbSet<AuthoringGuideItem> AuthoringGuideItems => Set<AuthoringGuideItem>();
    public DbSet<AuthoringGuidePlaceholder> AuthoringGuidePlaceholders => Set<AuthoringGuidePlaceholder>();
    public DbSet<ModerationRubricVersion> ModerationRubricVersions => Set<ModerationRubricVersion>();
    public DbSet<ModerationRubricAuditLog> ModerationRubricAuditLogs => Set<ModerationRubricAuditLog>();
    public DbSet<ContentReport> ContentReports => Set<ContentReport>();
    public DbSet<ModerationItem> ModerationItems => Set<ModerationItem>();
    public DbSet<ModerationReviewFinding> ModerationReviewFindings => Set<ModerationReviewFinding>();
    public DbSet<ModerationFindingSuggestion> ModerationFindingSuggestions => Set<ModerationFindingSuggestion>();
    public DbSet<StoryIdeaReuseReview> StoryIdeaReuseReviews => Set<StoryIdeaReuseReview>();
    public DbSet<StoryRating> StoryRatings => Set<StoryRating>();
    public DbSet<StoryRatingReport> StoryRatingReports => Set<StoryRatingReport>();
    public DbSet<ModerationReviewView> ModerationReviewViews => Set<ModerationReviewView>();
    public DbSet<ReadingRoadmap> ReadingRoadmaps => Set<ReadingRoadmap>();
    public DbSet<ReadingRoadmapItem> ReadingRoadmapItems => Set<ReadingRoadmapItem>();
    public DbSet<ReadingRoadmapSkill> ReadingRoadmapSkills => Set<ReadingRoadmapSkill>();
    public DbSet<ReadingRoadmapCategory> ReadingRoadmapCategories => Set<ReadingRoadmapCategory>();
    public DbSet<ChildRoadmapItem> ChildRoadmapItems => Set<ChildRoadmapItem>();
    public DbSet<ChildRoadmapEnrollment> ChildRoadmapEnrollments => Set<ChildRoadmapEnrollment>();

    // Reading & engagement
    public DbSet<ReadingSession> ReadingSessions => Set<ReadingSession>();
    public DbSet<ReadingProgress> ReadingProgresses => Set<ReadingProgress>();
    public DbSet<TelemetryLog> TelemetryLogs => Set<TelemetryLog>();
    public DbSet<QuizAttempt> QuizAttempts => Set<QuizAttempt>();
    public DbSet<Achievement> Achievements => Set<Achievement>();
    public DbSet<KnowledgeTree> KnowledgeTrees => Set<KnowledgeTree>();
    public DbSet<Badge> Badges => Set<Badge>();
    public DbSet<BadgeDefinition> BadgeDefinitions => Set<BadgeDefinition>();
    public DbSet<VocabularyNotebookEntry> VocabularyNotebookEntries => Set<VocabularyNotebookEntry>();

    // Learning intelligence & governance
    public DbSet<AiGovernanceMetric> AiGovernanceMetrics => Set<AiGovernanceMetric>();
    public DbSet<BusinessReport> BusinessReports => Set<BusinessReport>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<ChildProfileVersionHistory> ChildProfileVersionHistories => Set<ChildProfileVersionHistory>();
    public DbSet<TokenQuotaConfig> TokenQuotaConfigs => Set<TokenQuotaConfig>();
    public DbSet<SubscriptionPlan> SubscriptionPlans => Set<SubscriptionPlan>();
    public DbSet<PlanSettings> PlanSettings => Set<PlanSettings>();
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();
    public DbSet<SystemSettingHistory> SystemSettingHistories => Set<SystemSettingHistory>();
    public DbSet<PaymentTransaction> PaymentTransactions => Set<PaymentTransaction>();
    public DbSet<UserSubscription> UserSubscriptions => Set<UserSubscription>();
    public DbSet<CreditLot> CreditLots => Set<CreditLot>();
    public DbSet<UserAddOn> UserAddOns => Set<UserAddOn>();
    public DbSet<CreditAdjustment> CreditAdjustments => Set<CreditAdjustment>();
    public DbSet<CreatorApplication> CreatorApplications => Set<CreatorApplication>();
    public DbSet<ParentIncomeApplication> ParentIncomeApplications => Set<ParentIncomeApplication>();
    public DbSet<ParentIncomeWindow> ParentIncomeWindows => Set<ParentIncomeWindow>();
    public DbSet<CreatorTierEvaluation> CreatorTierEvaluations => Set<CreatorTierEvaluation>();
    public DbSet<CreatorPayoutAccount> CreatorPayoutAccounts => Set<CreatorPayoutAccount>();
    public DbSet<CreatorEarningPeriod> CreatorEarningPeriods => Set<CreatorEarningPeriod>();
    public DbSet<CreatorBalanceEntry> CreatorBalanceEntries => Set<CreatorBalanceEntry>();
    public DbSet<PaymentReconciliationException> PaymentReconciliationExceptions => Set<PaymentReconciliationException>();
    public DbSet<CreditUsage> CreditUsages => Set<CreditUsage>();
    public DbSet<StoryAiTokenUsage> StoryAiTokenUsages => Set<StoryAiTokenUsage>();
    public DbSet<AiMediaUsage> AiMediaUsages => Set<AiMediaUsage>();
    public DbSet<StoryLearningRegeneration> StoryLearningRegenerations => Set<StoryLearningRegeneration>();

    // Storytelling Events & Reward Campaigns
    public DbSet<Event> Events => Set<Event>();
    public DbSet<EventTrack> EventTracks => Set<EventTrack>();
    public DbSet<EventActivity> EventActivities => Set<EventActivity>();
    public DbSet<EventRuleVersion> EventRuleVersions => Set<EventRuleVersion>();
    public DbSet<EventTaskDefinition> EventTaskDefinitions => Set<EventTaskDefinition>();
    public DbSet<EventParticipation> EventParticipations => Set<EventParticipation>();
    public DbSet<EventSubmission> EventSubmissions => Set<EventSubmission>();
    public DbSet<EventStory> EventStories => Set<EventStory>();
    public DbSet<EventTaskProgress> EventTaskProgresses => Set<EventTaskProgress>();
    public DbSet<EventAppeal> EventAppeals => Set<EventAppeal>();
    public DbSet<EventEvaluation> EventEvaluations => Set<EventEvaluation>();
    public DbSet<EventAward> EventAwards => Set<EventAward>();
    public DbSet<EventVote> EventVotes => Set<EventVote>();
    public DbSet<RewardFulfillment> RewardFulfillments => Set<RewardFulfillment>();

    // Khóa ASP.NET Data Protection: lưu DB để mọi instance Cloud Run dùng chung và còn sau mỗi lần deploy.
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        // Tự động áp dụng tất cả các cấu hình IEntityTypeConfiguration trong assembly hiện tại
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);
        modelBuilder.Entity<DataProtectionKey>().ToTable("data_protection_keys");
    }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        await SyncUserRoleIdsAsync(cancellationToken);
        // Owned metadata shares the version lifetime; keep its denormalized story index key authoritative.
        foreach (var version in ChangeTracker.Entries<StoryVersion>())
            version.Entity.AuthoringMetadata.StoryId = version.Entity.StoryId;
        foreach (var entry in ChangeTracker.Entries<BaseEntity>())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    entry.Entity.CreatedAt = DateTime.UtcNow;
                    break;
                case EntityState.Modified:
                    entry.Entity.UpdatedAt = DateTime.UtcNow;
                    break;
            }
        }

        return await base.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Giữ <c>user_accounts.RoleId</c> khớp cột enum <c>Role</c> (roles.Code = tên enum): tài khoản mới, đổi Role, hoặc
    /// RoleId còn trống. Role chưa có dòng trong bảng roles thì để nguyên, seeder sẽ điền sau.
    /// </summary>
    private async Task SyncUserRoleIdsAsync(CancellationToken cancellationToken)
    {
        // Context rút gọn (vd. test chỉ dựng vài bảng) không có bảng roles thì không có gì để đồng bộ.
        if (Model.FindEntityType(typeof(Role)) is null) return;

        var users = ChangeTracker.Entries<UserAccount>()
            .Where(e => e.State == EntityState.Added
                        || (e.State == EntityState.Modified && (e.Property(u => u.Role).IsModified || e.Entity.RoleId is null)))
            .Select(e => e.Entity)
            .ToList();
        if (users.Count == 0) return;

        var codes = users.Select(u => u.Role.ToString()).Distinct().ToList();
        var roleIds = await Set<Role>().AsNoTracking()
            .Where(r => codes.Contains(r.Code) && !r.IsDeleted)
            .ToDictionaryAsync(r => r.Code, r => r.Id, cancellationToken);
        foreach (var user in users)
            if (roleIds.TryGetValue(user.Role.ToString(), out var id))
                user.RoleId = id;
    }
}
