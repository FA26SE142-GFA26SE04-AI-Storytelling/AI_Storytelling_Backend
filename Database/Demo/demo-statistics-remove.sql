-- Remove synthetic Admin Statistics demo data and its dependent rows.
-- Run: psql -v ON_ERROR_STOP=1 -f Database/Demo/demo-statistics-remove.sql
-- Run on production only after explicit agreement for that run.
-- A demo account has "Email" LIKE '%@demo.taletale.vn'. A demo story is
-- authored by one of those accounts. Delete dependent rows, including activity
-- on demo stories by other accounts and demo activity on existing stories.
-- Preserve existing stories and their content. Clear nullable attribution or
-- provenance references where the referencing row must survive.

BEGIN;

DO $demo$
DECLARE
    target_schema text;
    lock_list text;
    tbl record;
    edge record;
    unexpected_fk text;
    affected bigint;
    added bigint;
    remaining bigint;
    removed bigint := 0;
BEGIN
    -- Use the same transaction lock as the demo loader.
    PERFORM pg_advisory_xact_lock(734021, 7);
    IF NOT EXISTS (SELECT 1 FROM user_accounts WHERE "Email" LIKE '%@demo.taletale.vn') THEN
        RAISE NOTICE 'Demo rows removed: 0';
        RETURN;
    END IF;

    SELECT n.nspname INTO STRICT target_schema
      FROM pg_catalog.pg_class c
      JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
     WHERE c.oid = 'user_accounts'::regclass;
    PERFORM pg_catalog.set_config('search_path', format('pg_catalog, %I, pg_temp', target_schema), true);

    CREATE TEMP TABLE demo_remove_tables (
        delete_order integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
        table_name text UNIQUE NOT NULL,
        id_column text NOT NULL,
        owner_expression text
    ) ON COMMIT DROP;

    -- Child-first delete order after unlinking the explicitly marked cycles.
    -- Owner expressions count activity by its actor or owner before deletion.
    INSERT INTO pg_temp.demo_remove_tables (table_name, id_column, owner_expression)
    VALUES
        ('achievements', 'Id', NULL),
        ('audit_logs', 'Id', NULL),
        ('badges', 'Id', NULL),
        ('child_profile_version_history', 'Id', NULL),
        ('child_sessions', 'Id', NULL),
        ('creator_applications', 'Id', NULL),
        ('creator_balance_entries', 'Id', NULL),
        ('creator_payout_accounts', 'Id', NULL),
        ('creator_tier_evaluations', 'Id', NULL),
        ('credit_adjustments', 'Id', NULL),
        ('credit_usages', 'Id', 'item."UserId"'),
        ('event_appeals', 'Id', 'item."AppellantUserId"'),
        ('event_evaluations', 'Id', 'item."EvaluatorUserId"'),
        ('event_moderator_assignments', 'Id', NULL),
        ('event_stories', 'Id', '(SELECT owner_1."AuthorUserId" FROM stories owner_1 WHERE owner_1."Id" = item."StoryId")'),
        ('event_task_progress', 'Id', '(SELECT owner_1."UserId" FROM event_participations owner_1 WHERE owner_1."Id" = item."ParticipationId")'),
        ('event_votes', 'Id', 'item."ParentUserId"'),
        ('knowledge_trees', 'Id', NULL),
        ('learning_artifact_generation_batches', 'Id', 'item."RequestedByUserId"'),
        ('learning_profile_topics', 'Id', NULL),
        ('listening_interaction_attempts', 'Id', '(SELECT owner_1."OwnerUserId" FROM child_profiles owner_1 WHERE owner_1."Id" = item."ChildProfileId")'),
        ('media_asset_generation_tasks', 'Id', '(SELECT owner_1."RequestedByUserId" FROM story_generation_jobs owner_1 WHERE owner_1."Id" = item."BranchJobId")'),
        ('moderation_review_views', 'Id', 'item."ModeratorUserId"'),
        ('moderation_rubric_audit_logs', 'Id', NULL),
        ('notifications', 'Id', NULL),
        ('payment_reconciliation_exceptions', 'Id', NULL),
        ('quiz_attempts', 'Id', '(SELECT owner_2."OwnerUserId" FROM reading_sessions owner_1 JOIN child_profiles owner_2 ON owner_2."Id" = owner_1."ChildProfileId" WHERE owner_1."Id" = item."ReadingSessionId")'),
        ('read_aloud_recordings', 'Id', '(SELECT owner_2."OwnerUserId" FROM reading_sessions owner_1 JOIN child_profiles owner_2 ON owner_2."Id" = owner_1."ChildProfileId" WHERE owner_1."Id" = item."ReadingSessionId")'),
        ('reading_progress', 'Id', '(SELECT owner_1."OwnerUserId" FROM child_profiles owner_1 WHERE owner_1."Id" = item."ChildProfileId")'),
        ('reading_roadmap_items', 'Id', '(SELECT owner_1."CreatedByUserId" FROM reading_roadmaps owner_1 WHERE owner_1."Id" = item."ReadingRoadmapId")'),
        ('reading_roadmap_categories', 'Id', NULL),
        ('reading_roadmap_skills', 'Id', NULL),
        ('reading_schedule_windows', 'Id', NULL),
        ('reward_fulfillments', 'Id', NULL),
        ('safety_policy_categories', 'Id', NULL),
        ('story_assistance_steps', 'Id', '(SELECT owner_1."OwnerUserId" FROM story_assistance_tasks owner_1 WHERE owner_1."Id" = item."TaskId")'),
        ('story_authoring_operations', 'Id', 'item."ActorUserId"'),
        ('story_categories', 'Id', NULL),
        ('story_rating_reports', 'Id', 'item."ReporterUserId"'),
        ('story_reflections', 'Id', '(SELECT owner_1."OwnerUserId" FROM child_profiles owner_1 WHERE owner_1."Id" = item."ChildProfileId")'),
        ('story_summary_flags', 'Id', '(SELECT owner_2."OwnerUserId" FROM story_summaries owner_1 JOIN child_profiles owner_2 ON owner_2."Id" = owner_1."ChildProfileId" WHERE owner_1."Id" = item."StorySummaryId")'),
        ('story_version_authoring_metadata', 'StoryVersionId', NULL),
        ('story_version_media_states', 'StoryVersionId', NULL),
        ('story_version_moderation_states', 'StoryVersionId', NULL),
        ('story_wish_card_matches', 'Id', 'item."CreatedByUserId"'),
        ('story_wish_suggestions', 'Id', '(SELECT owner_2."OwnerUserId" FROM story_wishes owner_1 JOIN child_profiles owner_2 ON owner_2."Id" = owner_1."ChildProfileId" WHERE owner_1."Id" = item."StoryWishId")'),
        ('telemetry_logs', 'Id', '(SELECT owner_2."OwnerUserId" FROM reading_sessions owner_1 JOIN child_profiles owner_2 ON owner_2."Id" = owner_1."ChildProfileId" WHERE owner_1."Id" = item."ReadingSessionId")'),
        ('token_quota_configs', 'Id', NULL),
        ('user_subscriptions', 'Id', NULL),
        ('vocabulary_notebook_entries', 'Id', '(SELECT owner_1."OwnerUserId" FROM child_profiles owner_1 WHERE owner_1."Id" = item."ChildProfileId")'),
        ('credit_lots', 'Id', NULL),
        ('event_awards', 'Id', NULL),
        ('event_submissions', 'Id', 'item."CreatorUserId"'),
        ('event_task_definitions', 'Id', NULL),
        ('learning_profiles', 'Id', NULL),
        ('media_assets', 'Id', NULL),
        ('moderation_items', 'Id', 'item."CreatedByUserId"'),
        ('moderation_rubric_versions', 'Id', NULL),
        ('quiz_items', 'Id', NULL),
        ('reading_schedules', 'Id', NULL),
        ('safety_policies', 'Id', NULL),
        ('story_assistance_tasks', 'Id', 'item."OwnerUserId"'),
        ('story_generation_jobs', 'Id', 'item."RequestedByUserId"'),
        ('story_summaries', 'Id', '(SELECT owner_1."OwnerUserId" FROM child_profiles owner_1 WHERE owner_1."Id" = item."ChildProfileId")'),
        ('story_wishes', 'Id', '(SELECT owner_1."OwnerUserId" FROM child_profiles owner_1 WHERE owner_1."Id" = item."ChildProfileId")'),
        ('content_reports', 'Id', 'item."ReporterUserId"'),
        ('event_participations', 'Id', 'item."UserId"'),
        ('event_rule_versions', 'Id', NULL),
        ('illustration_beats', 'Id', NULL),
        ('listening_interaction_options', 'Id', NULL),
        ('media_contexts', 'Id', NULL),
        ('payment_transactions', 'Id', NULL),
        ('prompt_catalog_versions', 'Id', NULL),
        ('reading_sessions', 'Id', '(SELECT owner_1."OwnerUserId" FROM child_profiles owner_1 WHERE owner_1."Id" = item."ChildProfileId")'),
        ('story_generation_requests', 'Id', 'item."SubmittedByUserId"'),
        ('story_ratings', 'Id', 'item."ReviewerUserId"'),
        ('story_segments', 'Id', NULL),
        ('story_vocabulary', 'Id', NULL),
        ('wish_cards', 'Id', NULL),
        ('child_access_credentials', 'Id', NULL),
        ('child_roadmap_items', 'Id', '(SELECT owner_1."OwnerUserId" FROM child_profiles owner_1 WHERE owner_1."Id" = item."ChildProfileId")'),
        ('event_activities', 'Id', NULL),
        ('event_tracks', 'Id', NULL),
        ('listening_interactions', 'Id', NULL),
        ('parent_story_operations', 'Id', 'item."ActorUserId"'),
        ('refresh_tokens', 'Id', NULL),
        ('child_roadmap_enrollments', 'Id', NULL),
        ('events', 'Id', NULL),
        ('parent_story_packages', 'Id', 'item."CreatedByUserId"'),
        ('story_scenes', 'Id', NULL),
        ('reading_roadmaps', 'Id', NULL),
        ('story_versions', 'Id', NULL),
        ('content_categories', 'Id', NULL),
        ('stories', 'Id', NULL),
        ('child_profiles', 'Id', NULL),
        ('user_accounts', 'Id', NULL);

    CREATE TEMP TABLE demo_remove_edges (
        child_table text NOT NULL,
        child_column text NOT NULL,
        parent_table text NOT NULL,
        delete_action text NOT NULL,
        mode text NOT NULL,
        PRIMARY KEY (child_table, child_column, parent_table)
    ) ON COMMIT DROP;

    -- Reverse dependencies from ApplicationDbContextModelSnapshot and
    -- SplitStoryVersionState. "Logical" identifies app links without an FK.
    -- The composite authoring-operation FK is matched by its first column
    -- because the referenced version ID is unique on its own.
    -- "story" starts story scope from authorship. "follow" and "cycle"
    -- expand the deletion scope. "detach" only clears a nullable reference.
    -- "protect" keeps the FK in the delete order without selecting its child.
    INSERT INTO pg_temp.demo_remove_edges (child_table, child_column, parent_table, delete_action, mode)
    VALUES
        ('achievements', 'ChildProfileId', 'child_profiles', 'Restrict', 'follow'),
        ('audit_logs', 'ActorUserId', 'user_accounts', 'Restrict', 'follow'),
        ('badges', 'ChildProfileId', 'child_profiles', 'Restrict', 'follow'),
        ('child_access_credentials', 'ChildProfileId', 'child_profiles', 'Restrict', 'follow'),
        ('child_access_credentials', 'CreatedByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('child_profile_version_history', 'AppliedByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('child_profile_version_history', 'ChildProfileId', 'child_profiles', 'Restrict', 'follow'),
        ('child_profiles', 'OwnerUserId', 'user_accounts', 'Restrict', 'follow'),
        ('child_roadmap_enrollments', 'CancelledByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('child_roadmap_enrollments', 'ChildProfileId', 'child_profiles', 'Restrict', 'follow'),
        ('child_roadmap_enrollments', 'EnrolledByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('child_roadmap_enrollments', 'ReadingRoadmapId', 'reading_roadmaps', 'Restrict', 'follow'),
        ('child_roadmap_items', 'AddedByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('child_roadmap_items', 'ChildProfileId', 'child_profiles', 'Restrict', 'follow'),
        ('child_roadmap_items', 'EnrollmentId', 'child_roadmap_enrollments', 'Restrict', 'follow'),
        ('child_roadmap_items', 'RemovedByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('child_roadmap_items', 'SourceReadingRoadmapId', 'reading_roadmaps', 'Restrict', 'follow'),
        ('child_roadmap_items', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('child_sessions', 'ChildAccessCredentialId', 'child_access_credentials', 'Restrict', 'follow'),
        ('child_sessions', 'ChildProfileId', 'child_profiles', 'Restrict', 'follow'),
        ('child_sessions', 'SupervisorSessionId', 'refresh_tokens', 'Restrict', 'follow'),
        ('content_categories', 'CreatedByModeratorId', 'user_accounts', 'Restrict', 'follow'),
        ('content_reports', 'ReadingRoadmapId', 'reading_roadmaps', 'Restrict', 'follow'),
        ('content_reports', 'ReporterUserId', 'user_accounts', 'Restrict', 'follow'),
        ('content_reports', 'ReviewedByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('content_reports', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('content_reports', 'StoryVersionId', 'story_versions', 'Restrict', 'follow'),
        ('creator_applications', 'ApplicantUserId', 'user_accounts', 'Restrict', 'follow'),
        ('creator_applications', 'ReviewedByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('creator_balance_entries', 'CreatorUserId', 'user_accounts', 'Restrict', 'follow'),
        ('creator_balance_entries', 'ReversedEntryId', 'creator_balance_entries', 'Restrict', 'cycle'),
        ('creator_payout_accounts', 'CreatorUserId', 'user_accounts', 'Restrict', 'follow'),
        ('creator_tier_evaluations', 'CreatorUserId', 'user_accounts', 'Restrict', 'follow'),
        ('credit_adjustments', 'AdminId', 'user_accounts', 'Restrict', 'follow'),
        ('credit_adjustments', 'UserId', 'user_accounts', 'Restrict', 'follow'),
        ('credit_lots', 'PaymentId', 'payment_transactions', 'Restrict', 'follow'),
        ('credit_lots', 'UserId', 'user_accounts', 'Restrict', 'follow'),
        ('credit_usages', 'LotId', 'credit_lots', 'Restrict', 'follow'),
        ('credit_usages', 'ModerationItemId', 'moderation_items', 'Restrict', 'follow'),
        ('credit_usages', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('credit_usages', 'UserId', 'user_accounts', 'Restrict', 'follow'),
        ('event_activities', 'EventId', 'events', 'Restrict', 'follow'),
        ('event_appeals', 'ParticipationId', 'event_participations', 'Restrict', 'follow'),
        ('event_awards', 'EventActivityId', 'event_activities', 'Restrict', 'follow'),
        ('event_awards', 'EventId', 'events', 'Restrict', 'follow'),
        ('event_evaluations', 'EventSubmissionId', 'event_submissions', 'Restrict', 'follow'),
        ('event_moderator_assignments', 'EventId', 'events', 'Cascade', 'follow'),
        ('event_moderator_assignments', 'ModeratorId', 'user_accounts', 'Restrict', 'follow'),
        ('event_participations', 'EventActivityId', 'event_activities', 'Restrict', 'follow'),
        ('event_participations', 'EventId', 'events', 'Restrict', 'follow'),
        ('event_participations', 'TrackId', 'event_tracks', 'Restrict', 'follow'),
        ('event_participations', 'UserId', 'user_accounts', 'Logical', 'follow'),
        ('event_rule_versions', 'EventId', 'events', 'Restrict', 'follow'),
        ('event_stories', 'EventId', 'events', 'Restrict', 'follow'),
        ('event_stories', 'EventSubmissionId', 'event_submissions', 'Logical', 'follow'),
        ('event_stories', 'StoryId', 'stories', 'Logical', 'follow'),
        ('event_stories', 'StoryVersionId', 'story_versions', 'Logical', 'follow'),
        ('event_submissions', 'CreatorUserId', 'user_accounts', 'Logical', 'follow'),
        ('event_submissions', 'CurrentStoryVersionId', 'story_versions', 'Logical', 'follow'),
        ('event_submissions', 'EventActivityId', 'event_activities', 'Restrict', 'follow'),
        ('event_submissions', 'EventId', 'events', 'Restrict', 'follow'),
        ('event_submissions', 'LatestModerationItemId', 'moderation_items', 'Logical', 'follow'),
        ('event_submissions', 'LockedStoryVersionId', 'story_versions', 'Logical', 'follow'),
        ('event_submissions', 'ParticipationId', 'event_participations', 'Restrict', 'follow'),
        ('event_submissions', 'SimilarityReferenceStoryId', 'stories', 'Logical', 'follow'),
        ('event_submissions', 'StoryId', 'stories', 'Logical', 'follow'),
        ('event_task_definitions', 'EventRuleVersionId', 'event_rule_versions', 'Restrict', 'follow'),
        ('event_task_progress', 'ChildProfileId', 'child_profiles', 'Logical', 'follow'),
        ('event_task_progress', 'ParticipationId', 'event_participations', 'Restrict', 'follow'),
        ('event_task_progress', 'ReadingSessionId', 'reading_sessions', 'Logical', 'follow'),
        ('event_task_progress', 'StoryId', 'stories', 'Logical', 'follow'),
        ('event_task_progress', 'TaskDefinitionId', 'event_task_definitions', 'Restrict', 'follow'),
        ('event_tracks', 'EventId', 'events', 'Restrict', 'follow'),
        ('event_votes', 'ChildProfileId', 'child_profiles', 'Logical', 'follow'),
        ('event_votes', 'EventId', 'events', 'Restrict', 'follow'),
        ('event_votes', 'EventSubmissionId', 'event_submissions', 'Restrict', 'follow'),
        ('event_votes', 'ParentUserId', 'user_accounts', 'Logical', 'follow'),
        ('event_votes', 'ParticipationId', 'event_participations', 'Restrict', 'follow'),
        ('event_votes', 'ReadingSessionId', 'reading_sessions', 'Logical', 'follow'),
        ('event_votes', 'StoryId', 'stories', 'Logical', 'follow'),
        ('event_votes', 'StoryVersionId', 'story_versions', 'Logical', 'follow'),
        ('events', 'MainCategoryId', 'content_categories', 'Restrict', 'follow'),
        ('illustration_beats', 'StorySceneId', 'story_scenes', 'Restrict', 'follow'),
        ('knowledge_trees', 'ChildProfileId', 'child_profiles', 'Restrict', 'follow'),
        ('learning_artifact_generation_batches', 'ParentStoryPackageId', 'parent_story_packages', 'Restrict', 'follow'),
        ('learning_artifact_generation_batches', 'RequestedByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('learning_artifact_generation_batches', 'RootJobId', 'story_generation_jobs', 'Restrict', 'follow'),
        ('learning_artifact_generation_batches', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('learning_artifact_generation_batches', 'StoryVersionId', 'story_versions', 'Restrict', 'follow'),
        ('learning_profile_topics', 'LearningProfileId', 'learning_profiles', 'Restrict', 'follow'),
        ('learning_profiles', 'ChildProfileId', 'child_profiles', 'Restrict', 'follow'),
        ('listening_interaction_attempts', 'ChildProfileId', 'child_profiles', 'Restrict', 'follow'),
        ('listening_interaction_attempts', 'ListeningInteractionId', 'listening_interactions', 'Restrict', 'follow'),
        ('listening_interaction_attempts', 'ReadingSessionId', 'reading_sessions', 'Restrict', 'follow'),
        ('listening_interaction_attempts', 'SelectedOptionId', 'listening_interaction_options', 'Restrict', 'follow'),
        ('listening_interaction_options', 'ListeningInteractionId', 'listening_interactions', 'Restrict', 'follow'),
        ('listening_interactions', 'ParentStoryPackageId', 'parent_story_packages', 'Restrict', 'follow'),
        ('listening_interactions', 'StorySceneId', 'story_scenes', 'Restrict', 'follow'),
        ('listening_interactions', 'StoryVersionId', 'story_versions', 'Restrict', 'follow'),
        ('media_asset_generation_tasks', 'BranchJobId', 'story_generation_jobs', 'Restrict', 'follow'),
        ('media_asset_generation_tasks', 'IllustrationBeatId', 'illustration_beats', 'Restrict', 'follow'),
        ('media_asset_generation_tasks', 'MediaAssetId', 'media_assets', 'Restrict', 'follow'),
        ('media_asset_generation_tasks', 'MediaContextId', 'media_contexts', 'Restrict', 'follow'),
        ('media_asset_generation_tasks', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('media_asset_generation_tasks', 'StoryVersionId', 'story_versions', 'Restrict', 'follow'),
        ('media_assets', 'IllustrationBeatId', 'illustration_beats', 'Restrict', 'follow'),
        ('media_assets', 'ListeningInteractionId', 'listening_interactions', 'Restrict', 'follow'),
        ('media_assets', 'ListeningInteractionOptionId', 'listening_interaction_options', 'Restrict', 'follow'),
        ('media_assets', 'ParentStoryPackageId', 'parent_story_packages', 'Restrict', 'follow'),
        ('media_assets', 'ReplacesMediaAssetId', 'media_assets', 'Restrict', 'cycle'),
        ('media_assets', 'StorySceneId', 'story_scenes', 'Restrict', 'follow'),
        ('media_assets', 'StorySegmentId', 'story_segments', 'Restrict', 'follow'),
        ('media_assets', 'StoryVersionId', 'story_versions', 'Restrict', 'follow'),
        ('media_assets', 'StoryVocabularyId', 'story_vocabulary', 'Restrict', 'follow'),
        ('media_contexts', 'ParentStoryPackageId', 'parent_story_packages', 'Restrict', 'follow'),
        ('media_contexts', 'StoryVersionId', 'story_versions', 'Restrict', 'follow'),
        ('moderation_items', 'ClaimedByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('moderation_items', 'ContentReportId', 'content_reports', 'Restrict', 'follow'),
        ('moderation_items', 'CreatedByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('moderation_items', 'DecidedByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('moderation_items', 'ParentStoryPackageId', 'parent_story_packages', 'Restrict', 'follow'),
        ('moderation_items', 'PreviousItemId', 'moderation_items', 'Restrict', 'cycle'),
        ('moderation_items', 'ReadingRoadmapId', 'reading_roadmaps', 'Restrict', 'follow'),
        ('moderation_items', 'SourceChildProfileId', 'child_profiles', 'Restrict', 'follow'),
        ('moderation_items', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('moderation_items', 'StoryRatingId', 'story_ratings', 'Restrict', 'follow'),
        ('moderation_items', 'StoryVersionId', 'story_versions', 'Restrict', 'follow'),
        ('moderation_review_views', 'ModeratorUserId', 'user_accounts', 'Restrict', 'follow'),
        ('moderation_review_views', 'ReadingRoadmapId', 'reading_roadmaps', 'Restrict', 'follow'),
        ('moderation_review_views', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('moderation_review_views', 'StoryVersionId', 'story_versions', 'Restrict', 'follow'),
        ('moderation_rubric_audit_logs', 'ActorUserId', 'user_accounts', 'Restrict', 'follow'),
        ('moderation_rubric_audit_logs', 'RubricVersionId', 'moderation_rubric_versions', 'Restrict', 'follow'),
        ('moderation_rubric_versions', 'ActivatedByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('moderation_rubric_versions', 'CreatedByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('notifications', 'ChildProfileId', 'child_profiles', 'Restrict', 'follow'),
        ('notifications', 'RecipientUserId', 'user_accounts', 'Restrict', 'follow'),
        ('parent_story_operations', 'ActorUserId', 'user_accounts', 'Restrict', 'follow'),
        ('parent_story_operations', 'ChildProfileId', 'child_profiles', 'Restrict', 'follow'),
        ('parent_story_operations', 'ParentStoryPackageId', 'parent_story_packages', 'Restrict', 'follow'),
        ('parent_story_operations', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('parent_story_operations', 'StoryVersionId', 'story_versions', 'Restrict', 'follow'),
        ('parent_story_packages', 'ChildProfileId', 'child_profiles', 'Restrict', 'follow'),
        ('parent_story_packages', 'ConfirmedByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('parent_story_packages', 'CreatedByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('parent_story_packages', 'PreviousPackageId', 'parent_story_packages', 'Restrict', 'cycle'),
        ('parent_story_packages', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('parent_story_packages', 'StoryVersionId', 'story_versions', 'Restrict', 'follow'),
        ('payment_reconciliation_exceptions', 'PaymentId', 'payment_transactions', 'Restrict', 'follow'),
        ('payment_reconciliation_exceptions', 'ResolvedBy', 'user_accounts', 'Restrict', 'follow'),
        ('payment_transactions', 'PayerUserId', 'user_accounts', 'Restrict', 'follow'),
        ('prompt_catalog_versions', 'CreatedByAdminId', 'user_accounts', 'Restrict', 'follow'),
        ('quiz_attempts', 'QuizItemId', 'quiz_items', 'Restrict', 'follow'),
        ('quiz_attempts', 'ReadingSessionId', 'reading_sessions', 'Restrict', 'follow'),
        ('quiz_items', 'ParentStoryPackageId', 'parent_story_packages', 'Restrict', 'follow'),
        ('quiz_items', 'StoryVersionId', 'story_versions', 'Restrict', 'follow'),
        ('read_aloud_recordings', 'ChildProfileId', 'child_profiles', 'Logical', 'follow'),
        ('read_aloud_recordings', 'ListeningInteractionId', 'listening_interactions', 'Restrict', 'follow'),
        ('read_aloud_recordings', 'ReadingSessionId', 'reading_sessions', 'Restrict', 'follow'),
        ('read_aloud_recordings', 'StorySegmentId', 'story_segments', 'Restrict', 'follow'),
        ('reading_progress', 'ChildProfileId', 'child_profiles', 'Restrict', 'follow'),
        ('reading_progress', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('reading_roadmap_items', 'ReadingRoadmapId', 'reading_roadmaps', 'Restrict', 'follow'),
        ('reading_roadmap_items', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('reading_roadmap_categories', 'ContentCategoryId', 'content_categories', 'Restrict', 'follow'),
        ('reading_roadmap_categories', 'ReadingRoadmapId', 'reading_roadmaps', 'Cascade', 'follow'),
        ('reading_roadmap_skills', 'ReadingRoadmapId', 'reading_roadmaps', 'Cascade', 'follow'),
        ('reading_roadmaps', 'ArchivedByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('reading_roadmaps', 'ClonedFromId', 'reading_roadmaps', 'Restrict', 'cycle'),
        ('reading_roadmaps', 'CreatedByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('reading_roadmaps', 'PublishedByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('reading_schedule_windows', 'ReadingScheduleId', 'reading_schedules', 'Cascade', 'follow'),
        ('reading_schedules', 'ChildProfileId', 'child_profiles', 'Restrict', 'follow'),
        ('reading_sessions', 'ChildAccessCredentialId', 'child_access_credentials', 'Restrict', 'follow'),
        ('reading_sessions', 'ChildProfileId', 'child_profiles', 'Restrict', 'follow'),
        ('reading_sessions', 'ChildRoadmapItemId', 'child_roadmap_items', 'Restrict', 'follow'),
        ('reading_sessions', 'FamilyConfirmationId', 'parent_story_operations', 'Restrict', 'follow'),
        ('reading_sessions', 'ParentStoryPackageId', 'parent_story_packages', 'Restrict', 'follow'),
        ('reading_sessions', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('reading_sessions', 'StoryVersionId', 'story_versions', 'Restrict', 'follow'),
        ('reading_sessions', 'SupervisorSessionId', 'refresh_tokens', 'Restrict', 'follow'),
        ('refresh_tokens', 'UserAccountId', 'user_accounts', 'Restrict', 'follow'),
        ('reward_fulfillments', 'EventAwardId', 'event_awards', 'Restrict', 'follow'),
        ('safety_policies', 'ChildProfileId', 'child_profiles', 'Restrict', 'follow'),
        ('safety_policies', 'ConsentedByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('safety_policy_categories', 'ContentCategoryId', 'content_categories', 'Restrict', 'follow'),
        ('safety_policy_categories', 'SafetyPolicyId', 'safety_policies', 'Restrict', 'follow'),
        ('stories', 'AuthorUserId', 'user_accounts', 'Restrict', 'story'),
        ('stories', 'ChildProfileId', 'child_profiles', 'Restrict', 'protect'),
        ('story_assistance_steps', 'DirectionStepId', 'story_assistance_steps', 'Restrict', 'cycle'),
        ('story_assistance_steps', 'TaskId', 'story_assistance_tasks', 'Restrict', 'follow'),
        ('story_assistance_tasks', 'OwnerUserId', 'user_accounts', 'Restrict', 'follow'),
        ('story_assistance_tasks', 'ParentTaskId', 'story_assistance_tasks', 'Restrict', 'cycle'),
        ('story_assistance_tasks', 'SourceReviewStepId', 'story_assistance_steps', 'Restrict', 'cycle'),
        ('story_assistance_tasks', 'SourceVersionId', 'story_versions', 'Restrict', 'follow'),
        ('story_assistance_tasks', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('story_authoring_operations', 'ActorUserId', 'user_accounts', 'Restrict', 'follow'),
        ('story_authoring_operations', 'StoryVersionId', 'story_versions', 'Restrict', 'follow'),
        ('story_categories', 'ContentCategoryId', 'content_categories', 'Restrict', 'follow'),
        ('story_categories', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('story_generation_jobs', 'BaseStoryVersionId', 'story_versions', 'Restrict', 'follow'),
        ('story_generation_jobs', 'GenerationRequestId', 'story_generation_requests', 'Restrict', 'follow'),
        ('story_generation_jobs', 'MediaContextId', 'media_contexts', 'Restrict', 'follow'),
        ('story_generation_jobs', 'ParentJobId', 'story_generation_jobs', 'Restrict', 'cycle'),
        ('story_generation_jobs', 'ParentStoryPackageId', 'parent_story_packages', 'Restrict', 'follow'),
        ('story_generation_jobs', 'PromptCatalogVersionId', 'prompt_catalog_versions', 'Restrict', 'follow'),
        ('story_generation_jobs', 'RequestedByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('story_generation_jobs', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('story_generation_jobs', 'StoryVersionId', 'story_versions', 'Restrict', 'follow'),
        ('story_generation_requests', 'HandoffJobId', 'story_generation_jobs', 'Restrict', 'cycle'),
        ('story_generation_requests', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('story_generation_requests', 'SubmittedByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('story_rating_reports', 'ModerationItemId', 'moderation_items', 'Restrict', 'follow'),
        ('story_rating_reports', 'ReporterUserId', 'user_accounts', 'Restrict', 'follow'),
        ('story_rating_reports', 'StoryRatingId', 'story_ratings', 'Restrict', 'follow'),
        ('story_ratings', 'ModeratedByUserId', 'user_accounts', 'Restrict', 'follow'),
        ('story_ratings', 'ReviewerUserId', 'user_accounts', 'Restrict', 'follow'),
        ('story_ratings', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('story_reflections', 'ChildProfileId', 'child_profiles', 'Logical', 'follow'),
        ('story_reflections', 'FavoriteMediaAssetId', 'media_assets', 'SetNull', 'follow'),
        ('story_reflections', 'FavoriteSceneId', 'story_scenes', 'Restrict', 'follow'),
        ('story_reflections', 'ReadingSessionId', 'reading_sessions', 'Restrict', 'follow'),
        ('story_reflections', 'StoryId', 'stories', 'Logical', 'follow'),
        ('story_reflections', 'StoryVersionId', 'story_versions', 'Logical', 'follow'),
        ('story_scenes', 'StoryVersionId', 'story_versions', 'Restrict', 'follow'),
        ('story_segments', 'StorySceneId', 'story_scenes', 'Restrict', 'follow'),
        ('story_summaries', 'ChildProfileId', 'child_profiles', 'Restrict', 'follow'),
        ('story_summaries', 'ReadingSessionId', 'reading_sessions', 'Restrict', 'follow'),
        ('story_summaries', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('story_summaries', 'StoryVersionId', 'story_versions', 'Logical', 'follow'),
        ('story_summary_flags', 'IllustrationBeatId', 'illustration_beats', 'Restrict', 'follow'),
        ('story_summary_flags', 'MediaAssetId', 'media_assets', 'SetNull', 'follow'),
        ('story_summary_flags', 'StorySceneId', 'story_scenes', 'Restrict', 'follow'),
        ('story_summary_flags', 'StorySummaryId', 'story_summaries', 'Cascade', 'follow'),
        ('story_version_authoring_metadata', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('story_version_authoring_metadata', 'StoryVersionId', 'story_versions', 'Cascade', 'follow'),
        ('story_version_media_states', 'MediaConfirmedByUserId', 'user_accounts', 'Restrict', 'detach'),
        ('story_version_media_states', 'StoryVersionId', 'story_versions', 'Cascade', 'follow'),
        ('story_version_moderation_states', 'GrayZoneClearedByUserId', 'user_accounts', 'Restrict', 'detach'),
        ('story_version_moderation_states', 'ReviewedByUserId', 'user_accounts', 'Restrict', 'detach'),
        ('story_version_moderation_states', 'StoryVersionId', 'story_versions', 'Cascade', 'follow'),
        ('story_versions', 'BaseVersionId', 'story_versions', 'Restrict', 'detach'),
        ('story_versions', 'EditorUserId', 'user_accounts', 'Restrict', 'detach'),
        ('story_versions', 'OutlineApprovedByUserId', 'user_accounts', 'Restrict', 'detach'),
        ('story_versions', 'RestoredFromVersionId', 'story_versions', 'Restrict', 'detach'),
        ('story_versions', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('story_vocabulary', 'ParentStoryPackageId', 'parent_story_packages', 'Restrict', 'follow'),
        ('story_vocabulary', 'StoryVersionId', 'story_versions', 'Restrict', 'follow'),
        ('story_wish_card_matches', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('story_wish_card_matches', 'WishCardId', 'wish_cards', 'Restrict', 'follow'),
        ('story_wish_suggestions', 'StoryId', 'stories', 'Restrict', 'follow'),
        ('story_wish_suggestions', 'StoryWishId', 'story_wishes', 'Restrict', 'follow'),
        ('story_wishes', 'ChallengeCardId', 'wish_cards', 'Restrict', 'follow'),
        ('story_wishes', 'CharacterCardId', 'wish_cards', 'Restrict', 'follow'),
        ('story_wishes', 'ChildProfileId', 'child_profiles', 'Restrict', 'follow'),
        ('story_wishes', 'FulfilledStoryId', 'stories', 'Restrict', 'follow'),
        ('story_wishes', 'GeneratedStoryId', 'stories', 'Restrict', 'follow'),
        ('story_wishes', 'GenerationRequestId', 'story_generation_requests', 'Logical', 'follow'),
        ('story_wishes', 'LessonCardId', 'wish_cards', 'Restrict', 'follow'),
        ('story_wishes', 'PlaceCardId', 'wish_cards', 'Restrict', 'follow'),
        ('telemetry_logs', 'ReadingSessionId', 'reading_sessions', 'Restrict', 'follow'),
        ('token_quota_configs', 'UserId', 'user_accounts', 'Restrict', 'follow'),
        ('user_subscriptions', 'PaymentId', 'payment_transactions', 'Restrict', 'follow'),
        ('user_subscriptions', 'UserId', 'user_accounts', 'Restrict', 'follow'),
        ('vocabulary_notebook_entries', 'ChildProfileId', 'child_profiles', 'Restrict', 'follow'),
        ('vocabulary_notebook_entries', 'StoryVocabularyId', 'story_vocabulary', 'Restrict', 'follow'),
        ('wish_cards', 'ContentCategoryId', 'content_categories', 'Restrict', 'follow');

    SELECT string_agg(format('%I.%I', target_schema, table_name), ', ' ORDER BY table_name)
      INTO lock_list
      FROM pg_temp.demo_remove_tables;
    -- Re-read the root after taking the locks. Use read committed isolation
    -- (the psql default) so selection sees writes committed before lock acquisition.
    -- Freeze writes to the affected tables through verification.
    EXECUTE 'LOCK TABLE ' || lock_list || ' IN SHARE ROW EXCLUSIVE MODE';

    -- A new FK into a handled table could silently cascade or null unrelated
    -- data. Reject schema drift before any application data is changed.
    SELECT format('%s on %s', fk.conname, fk.conrelid::regclass)
      INTO unexpected_fk
      FROM pg_catalog.pg_constraint fk
      JOIN pg_temp.demo_remove_tables parent
        ON fk.confrelid = to_regclass(format('%I.%I', target_schema, parent.table_name))
      JOIN pg_catalog.pg_attribute child_col
        ON child_col.attrelid = fk.conrelid AND child_col.attnum = fk.conkey[1]
     WHERE fk.contype = 'f'
       AND NOT EXISTS (
            SELECT 1
              FROM pg_temp.demo_remove_edges rule
             WHERE rule.parent_table = parent.table_name
               AND fk.conrelid = to_regclass(format('%I.%I', target_schema, rule.child_table))
               AND rule.child_column = child_col.attname
               AND cardinality(fk.conkey) = CASE
                     WHEN rule.child_table = 'story_authoring_operations'
                      AND rule.child_column = 'StoryVersionId' THEN 2 ELSE 1 END
               AND fk.confdeltype::text = CASE rule.delete_action
                     WHEN 'Restrict' THEN 'r' WHEN 'Cascade' THEN 'c' WHEN 'SetNull' THEN 'n' END
       )
     ORDER BY fk.conname, fk.conrelid
     LIMIT 1;
    IF unexpected_fk IS NOT NULL THEN
        RAISE EXCEPTION 'Unexpected foreign key in demo removal scope: %', unexpected_fk;
    END IF;

    CREATE TEMP TABLE demo_remove_targets (
        table_name text NOT NULL,
        row_id integer NOT NULL,
        through_story boolean NOT NULL,
        PRIMARY KEY (table_name, row_id, through_story)
    ) ON COMMIT DROP;

    INSERT INTO pg_temp.demo_remove_targets
    SELECT 'user_accounts', "Id", false
      FROM user_accounts
     WHERE "Email" LIKE '%@demo.taletale.vn';

    -- Keep the account and story paths separately. A real child's demo-story
    -- session can have both paths (for example, through a demo credential).
    LOOP
        added := 0;
        FOR edge IN
            SELECT rule.*, child.id_column
              FROM pg_temp.demo_remove_edges rule
              JOIN pg_temp.demo_remove_tables child ON child.table_name = rule.child_table
             WHERE rule.mode IN ('follow', 'story', 'cycle')
             ORDER BY child.delete_order DESC, rule.child_column
        LOOP
            EXECUTE format(
                'INSERT INTO pg_temp.demo_remove_targets
                 SELECT $1, item.%1$I, parent.through_story OR $3
                   FROM %2$I.%3$I AS item
                   JOIN pg_temp.demo_remove_targets AS parent
                     ON parent.table_name = $2 AND parent.row_id = item.%4$I
                 ON CONFLICT DO NOTHING',
                edge.id_column, target_schema, edge.child_table, edge.child_column
            ) USING edge.child_table, edge.parent_table, edge.mode = 'story';
            GET DIAGNOSTICS affected = ROW_COUNT;
            added := added + affected;
        END LOOP;
        EXIT WHEN added = 0;
    END LOOP;

    -- These three notification types use itemId for a moderation_items ID.
    -- The payload is jsonb. Only top-level objects can carry this reference.
    CREATE FUNCTION pg_temp.demo_remove_moderation_item_id(payload jsonb)
    RETURNS integer
    LANGUAGE plpgsql
    IMMUTABLE STRICT
    AS $payload$
    DECLARE
        item_id text;
    BEGIN
        IF jsonb_typeof(payload) = 'object' THEN
            item_id := payload ->> 'itemId';
            IF item_id ~ '^[+-]?[0-9]+$' THEN
                RETURN item_id::integer;
            END IF;
        END IF;
        RETURN NULL;
    EXCEPTION
        WHEN numeric_value_out_of_range THEN
            RETURN NULL;
    END;
    $payload$;

    -- Reuse the same live query after deletion to catch surviving links.
    CREATE TEMP VIEW demo_remove_moderation_notifications AS
    SELECT n."Id", n."RecipientUserId", target.through_story
      FROM notifications n
      JOIN pg_temp.demo_remove_targets target
        ON target.table_name = 'moderation_items'
       AND target.row_id = CASE
             WHEN n."Type" IN ('ModerationSlaWarning', 'ContentModerationResult',
                               'RoadmapTemplateReviewRequested')
             THEN pg_temp.demo_remove_moderation_item_id(n."Payload")
           END;

    -- Notifications have no dependents to add to the selection.
    INSERT INTO pg_temp.demo_remove_targets
    SELECT 'notifications', n."Id", n.through_story
      FROM pg_temp.demo_remove_moderation_notifications n
    ON CONFLICT DO NOTHING;

    SELECT count(DISTINCT n."Id") INTO affected
      FROM pg_temp.demo_remove_moderation_notifications n
      JOIN user_accounts recipient ON recipient."Id" = n."RecipientUserId"
     WHERE NOT EXISTS (SELECT 1 FROM pg_temp.demo_remove_targets account
                        WHERE account.table_name = 'user_accounts'
                          AND account.row_id = recipient."Id");
    RAISE NOTICE 'notifications for non-demo recipients linked to moderation items selected for removal: %',
        affected;

    -- A cross-story content link is inconsistent with the normal app model.
    -- Roll back if it would cause deletion of an existing story's content.
    FOR tbl IN
        SELECT * FROM (VALUES
            ('story_versions', 'item."StoryId"'),
            ('story_scenes', '(SELECT v."StoryId" FROM story_versions v WHERE v."Id" = item."StoryVersionId")'),
            ('story_segments', '(SELECT v."StoryId" FROM story_scenes s JOIN story_versions v ON v."Id" = s."StoryVersionId" WHERE s."Id" = item."StorySceneId")'),
            ('quiz_items', '(SELECT v."StoryId" FROM story_versions v WHERE v."Id" = item."StoryVersionId")'),
            ('story_vocabulary', '(SELECT v."StoryId" FROM story_versions v WHERE v."Id" = item."StoryVersionId")'),
            ('listening_interactions', '(SELECT v."StoryId" FROM story_versions v WHERE v."Id" = item."StoryVersionId")'),
            ('listening_interaction_options', '(SELECT v."StoryId" FROM listening_interactions i JOIN story_versions v ON v."Id" = i."StoryVersionId" WHERE i."Id" = item."ListeningInteractionId")'),
            ('illustration_beats', '(SELECT v."StoryId" FROM story_scenes s JOIN story_versions v ON v."Id" = s."StoryVersionId" WHERE s."Id" = item."StorySceneId")'),
            ('media_assets', '(SELECT v."StoryId" FROM story_versions v WHERE v."Id" = item."StoryVersionId")'),
            ('media_contexts', '(SELECT v."StoryId" FROM story_versions v WHERE v."Id" = item."StoryVersionId")'),
            ('story_version_authoring_metadata', '(SELECT v."StoryId" FROM story_versions v WHERE v."Id" = item."StoryVersionId")')
        ) AS protected(table_name, story_expression)
        JOIN pg_temp.demo_remove_tables USING (table_name)
    LOOP
        EXECUTE format(
            'SELECT count(*) FROM %1$I.%2$I AS item
              WHERE EXISTS (SELECT 1 FROM pg_temp.demo_remove_targets t
                             WHERE t.table_name = $1 AND t.row_id = item.%3$I)
                AND NOT EXISTS (SELECT 1 FROM pg_temp.demo_remove_targets story
                                 WHERE story.table_name = ''stories'' AND story.row_id = %4$s)',
            target_schema, tbl.table_name, tbl.id_column, tbl.story_expression
        ) INTO affected USING tbl.table_name;
        IF affected > 0 THEN
            RAISE EXCEPTION 'Demo removal would delete % existing story content rows in %', affected, tbl.table_name;
        END IF;
    END LOOP;

    FOR tbl IN
        SELECT * FROM pg_temp.demo_remove_tables
         WHERE owner_expression IS NOT NULL ORDER BY delete_order
    LOOP
        EXECUTE format(
            'SELECT count(*)
               FROM %1$I.%2$I AS item
               JOIN pg_temp.demo_remove_targets t
                 ON t.table_name = $1 AND t.row_id = item.%3$I AND t.through_story
               JOIN %1$I.user_accounts owner ON owner."Id" = %4$s
              WHERE NOT EXISTS (SELECT 1 FROM pg_temp.demo_remove_targets account
                                 WHERE account.table_name = ''user_accounts''
                                   AND account.row_id = owner."Id")',
            target_schema, tbl.table_name, tbl.id_column, tbl.owner_expression
        ) INTO affected USING tbl.table_name;
        RAISE NOTICE '% rows owned by non-demo accounts and dependent on demo stories: %',
            tbl.table_name, affected;
    END LOOP;

    -- Break cycles only among selected rows. For preserved rows, detach only
    -- the explicitly listed nullable attribution or provenance columns.
    FOR edge IN
        SELECT rule.*, child.id_column
          FROM pg_temp.demo_remove_edges rule
          JOIN pg_temp.demo_remove_tables child ON child.table_name = rule.child_table
         WHERE rule.mode IN ('cycle', 'detach')
         ORDER BY rule.child_table, rule.child_column
    LOOP
        EXECUTE format(
            'UPDATE %1$I.%2$I AS item SET %3$I = NULL
              WHERE EXISTS (SELECT 1 FROM pg_temp.demo_remove_targets parent
                             WHERE parent.table_name = $1 AND parent.row_id = item.%3$I)
                AND ($2 OR EXISTS (SELECT 1 FROM pg_temp.demo_remove_targets child
                                    WHERE child.table_name = $3 AND child.row_id = item.%4$I))',
            target_schema, edge.child_table, edge.child_column, edge.id_column
        ) USING edge.parent_table, edge.mode = 'detach', edge.child_table;
    END LOOP;

    FOR tbl IN SELECT * FROM pg_temp.demo_remove_tables ORDER BY delete_order
    LOOP
        EXECUTE format(
            'DELETE FROM %1$I.%2$I AS item
              WHERE EXISTS (SELECT 1 FROM pg_temp.demo_remove_targets t
                             WHERE t.table_name = $1 AND t.row_id = item.%3$I)',
            target_schema, tbl.table_name, tbl.id_column
        ) USING tbl.table_name;
        GET DIAGNOSTICS affected = ROW_COUNT;
        removed := removed + affected;
    END LOOP;

    -- Recount original target IDs, then scan current rows against the captured
    -- parent IDs as well so the check still works after parent rows are gone.
    FOR tbl IN SELECT * FROM pg_temp.demo_remove_tables ORDER BY delete_order
    LOOP
        EXECUTE format(
            'SELECT count(*) FROM %1$I.%2$I AS item
              WHERE EXISTS (SELECT 1 FROM pg_temp.demo_remove_targets t
                             WHERE t.table_name = $1 AND t.row_id = item.%3$I)',
            target_schema, tbl.table_name, tbl.id_column
        ) INTO remaining USING tbl.table_name;
        IF remaining > 0 THEN
            RAISE EXCEPTION 'Demo removal left % selected rows in %', remaining, tbl.table_name;
        END IF;
    END LOOP;

    FOR edge IN SELECT * FROM pg_temp.demo_remove_edges ORDER BY child_table, child_column
    LOOP
        EXECUTE format(
            'SELECT count(*) FROM %1$I.%2$I AS item
              WHERE EXISTS (SELECT 1 FROM pg_temp.demo_remove_targets t
                             WHERE t.table_name = $1 AND t.row_id = item.%3$I)',
            target_schema, edge.child_table, edge.child_column
        ) INTO remaining USING edge.parent_table;
        IF remaining > 0 THEN
            RAISE EXCEPTION 'Demo removal left % references in %.%', remaining, edge.child_table, edge.child_column;
        END IF;
    END LOOP;

    SELECT count(DISTINCT "Id") INTO remaining
      FROM pg_temp.demo_remove_moderation_notifications;
    IF remaining > 0 THEN
        RAISE EXCEPTION 'Demo removal left % notifications linked to removed moderation items', remaining;
    END IF;
    DROP VIEW pg_temp.demo_remove_moderation_notifications;
    DROP FUNCTION pg_temp.demo_remove_moderation_item_id(jsonb);

    SELECT count(*) INTO remaining
      FROM user_accounts
     WHERE "Email" LIKE '%@demo.taletale.vn';
    IF remaining > 0 THEN
        RAISE EXCEPTION 'Demo removal left % demo accounts', remaining;
    END IF;

    RAISE NOTICE 'Demo rows removed: %', removed;
END;
$demo$;

COMMIT;
