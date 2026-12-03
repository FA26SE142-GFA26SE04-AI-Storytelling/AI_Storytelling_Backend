-- Load six months of synthetic activity for the admin statistics dashboard.
-- Run after the baseline seed: psql -v ON_ERROR_STOP=1 -f Database/Demo/demo-statistics-load.sql
-- Run on production only after explicit agreement for that run.
-- Tables written (first write order):
-- user_accounts, child_profiles, child_access_credentials, stories, story_versions,
-- story_version_authoring_metadata, story_version_media_states,
-- story_version_moderation_states, story_scenes, story_segments, quiz_items,
-- story_vocabulary, moderation_items, story_generation_requests, content_reports,
-- payment_transactions, user_subscriptions, credit_lots, credit_usages,
-- reading_sessions, quiz_attempts, vocabulary_notebook_entries, reading_progress,
-- creator_applications.

BEGIN;
SET LOCAL client_encoding = 'UTF8';
SET LOCAL TIME ZONE 'UTC';
SELECT setseed(0.42);

DO $demo$
DECLARE
    as_of constant timestamptz := now();
    first_day constant timestamptz := date_trunc('day', as_of) - interval '181 days';
    parent_ids integer[] := '{}';
    creator_ids integer[] := '{}';
    child_ids integer[] := '{}';
    creator_story_ids integer[] := '{}';
    source_version_ids integer[];
    reviewer_id integer;
    source_story stories%ROWTYPE;
    source_version story_versions%ROWTYPE;
    source_scene story_scenes%ROWTYPE;
    plan subscription_plans%ROWTYPE;
    reading_plan_id integer;
    creative_plan_id integer;
    addon_plan_id integer;
    account_id integer;
    child_id integer;
    story_id integer;
    version_id integer;
    scene_id integer;
    payment_id integer;
    lot_id integer;
    session_id integer;
    created_at timestamptz;
    decided_at timestamptz;
    sla_due_at timestamptz;
    paid_at timestamptz;
    purchase_window_start timestamptz;
    cycle_end timestamptz;
    lot_expiry timestamptz;
    started_at timestamptz;
    activity_day timestamptz;
    story_status text;
    review_status text;
    session_status text;
    payment_status text;
    payment_code text;
    feeling text;
    feeling_roll double precision;
    is_creator boolean;
    is_ai boolean;
    is_blocked boolean;
    is_right boolean;
    seconds_read integer;
    pages_completed integer;
    used_credits integer;
    day_no integer;
    session_count integer := 0;
    quiz_session_count integer := 0;
    quiz_item_count integer;
    source_index integer;
    child_pick record;
    quiz record;
    charge record;
BEGIN
    -- Serialize two invocations before checking for an earlier load.
    PERFORM pg_advisory_xact_lock(734021, 7);
    IF EXISTS (SELECT 1 FROM user_accounts WHERE "Email" LIKE '%@demo.taletale.vn') THEN
        RAISE NOTICE 'Admin statistics demo accounts already exist. Skipping load.';
        RETURN;
    END IF;

    -- Use the exact version approved for publication. A newer draft may be current
    -- while a different version of the same creator story remains public.
    SELECT array_agg(v."Id" ORDER BY v."Id")
      INTO source_version_ids
      FROM stories s
      JOIN story_versions v ON v."StoryId" = s."Id"
      JOIN story_version_moderation_states m ON m."StoryVersionId" = v."Id"
     WHERE s."Status" = 'Ready' AND s."IsPublished" AND NOT s."IsDeleted"
       AND s."Scope" = 'Creator' AND s."ArchivedAt" IS NULL
       AND s."ExperienceMode" = 'reading' AND s."PublishedAt" <= as_of
       AND v."AudienceRevision" = s."AudienceRevision" AND NOT v."IsDeleted"
       AND nullif(btrim(v."Content"), '') IS NOT NULL
       AND m."ReviewStatus" = 'Approved'
       AND v."Id" = (
           SELECT CASE WHEN r."ItemType" = 'PublicStoryReview' THEN r."StoryVersionId" END
             FROM moderation_items r
            WHERE r."StoryId" = s."Id" AND r."ItemType" IN ('PublicStoryReview', 'PublicStoryRemoval')
              AND r."Status" = 'Approved' AND r."DecidedByUserId" IS NOT NULL
              AND r."DecidedAt" <= as_of AND NOT r."IsDeleted"
            ORDER BY r."DecidedAt" DESC, r."Id" DESC LIMIT 1
       )
       AND EXISTS (
           SELECT 1 FROM story_scenes sc
            WHERE sc."StoryVersionId" = v."Id" AND NOT sc."IsDeleted"
       );
    IF source_version_ids IS NULL THEN
        RAISE EXCEPTION 'Demo load requires a published, human-approved reading version with at least one scene.';
    END IF;

    SELECT a."Id" INTO reviewer_id FROM user_accounts a
     WHERE a."Role" IN ('Moderator', 'Administrator') AND a."Status" = 'Active' AND NOT a."IsDeleted"
     ORDER BY (a."Role" = 'Moderator') DESC, a."Id" LIMIT 1;
    SELECT p."Id" INTO reading_plan_id FROM subscription_plans p
     WHERE p."PlanType" = 'Reading' AND p."Audience" = 'User' AND p."IsActive"
       AND NOT p."IsDeleted" AND p."PriceVnd" > 0 ORDER BY p."Id" LIMIT 1;
    SELECT p."Id" INTO creative_plan_id FROM subscription_plans p
     WHERE p."PlanType" = 'Creative' AND p."Audience" = 'User' AND p."IsActive"
       AND NOT p."IsDeleted" AND p."AiCredits" > 0 AND p."PriceVnd" > 0 ORDER BY p."Id" LIMIT 1;
    SELECT p."Id" INTO addon_plan_id FROM subscription_plans p
     WHERE p."PlanType" = 'AddOn' AND p."Audience" = 'User' AND p."IsActive"
       AND NOT p."IsDeleted" AND p."AiCredits" > 0 AND p."PriceVnd" > 0 ORDER BY p."Id" LIMIT 1;
    IF reviewer_id IS NULL OR reading_plan_id IS NULL OR creative_plan_id IS NULL OR addon_plan_id IS NULL THEN
        RAISE EXCEPTION 'Demo load requires an active reviewer and active Reading, Creative and AddOn user plans.';
    END IF;

    FOR i IN 1..68 LOOP
        is_creator := i > 60;
        created_at := CASE WHEN is_creator THEN first_day
                           WHEN i <= 15 THEN first_day + (i - 1) * interval '1 day'
                           ELSE least(as_of - interval '1 hour',
                                      first_day + (181 * sqrt((i - 15) / 46.0)) * interval '1 day')
                      END;
        INSERT INTO user_accounts (
            "Username", "Email", "PasswordHash", "FullName", "Role", "Status", "CreatorTier",
            "PartnerSince", "CommitmentAcceptedAt", "EmailVerifiedAt", "LastLoginAt",
            "FailedLoginAttempts", "TokenVersion", "EmailVerificationFailedAttempts",
            "PendingEmailOtpFailedAttempts", "CreatedAt", "IsDeleted"
        )
        VALUES (
            'demo_stats_' || i, 'demo_stats_' || i || '@demo.taletale.vn',
            coalesce((SELECT a."PasswordHash" FROM user_accounts a WHERE a."Username" = 'parent_demo1'),
                     '!demo-login-disabled!'),
            CASE WHEN is_creator THEN 'Demo Creator ' || (i - 60) ELSE 'Demo Parent ' || i END,
            CASE WHEN is_creator THEN 'ContentCreator' ELSE 'User' END, 'Active',
            CASE WHEN i IN (61, 62) THEN 'Partner' ELSE 'Standard' END,
            CASE WHEN i IN (61, 62) THEN created_at END,
            CASE WHEN is_creator THEN created_at END, created_at,
            greatest(created_at, as_of - (random() * 40) * interval '1 day'),
            0, 0, 0, 0, created_at, false
        )
        RETURNING "Id" INTO account_id;
        IF is_creator THEN
            creator_ids := array_append(creator_ids, account_id);
        ELSE
            parent_ids := array_append(parent_ids, account_id);
        END IF;
    END LOOP;

    -- 51 parents have children. The first 34 have a second child.
    FOR i IN 1..85 LOOP
        account_id := parent_ids[CASE WHEN i <= 51 THEN i ELSE i - 51 END];
        SELECT a."CreatedAt" INTO created_at FROM user_accounts a WHERE a."Id" = account_id;
        INSERT INTO child_profiles ("OwnerUserId", "Nickname", "AgeBand", "Language", "Status",
                                    "AvatarId", "CreatedAt", "IsDeleted")
        VALUES (account_id, 'Demo Child ' || i,
                CASE WHEN i % 3 = 0 THEN 'Age_9_10' ELSE 'Age_6_8' END,
                'vi', 'Active', 'avatar-default', created_at, false)
        RETURNING "Id" INTO child_id;
        child_ids := array_append(child_ids, child_id);
        INSERT INTO child_access_credentials ("ChildProfileId", "AvatarId", "CreatedByUserId",
                                              "CreatedAt", "IsDeleted")
        VALUES (child_id, 'avatar-default', account_id, created_at, false);
    END LOOP;

    -- Build the public creator catalog first, then the private parent stories.
    FOR i IN 1..188 LOOP
        is_creator := i <= 48;
        is_ai := NOT is_creator OR i * 15 / 48 > (i - 1) * 15 / 48;
        is_blocked := NOT is_creator AND (i - 49) % 16 = 0;
        IF is_creator THEN
            account_id := creator_ids[1 + (i - 1) % 8];
            child_id := NULL;
            created_at := least(as_of - interval '24 hours',
                                first_day + (175 * ((i - 1) / 47.0)) * interval '1 day');
            story_status := 'Ready';
        ELSE
            child_id := child_ids[1 + (i - 49) % 85];
            SELECT c."OwnerUserId", greatest(c."CreatedAt", as_of -
                       (1 + 179 * (1 - sqrt(random()))) * interval '1 day')
              INTO account_id, created_at FROM child_profiles c WHERE c."Id" = child_id;
            IF is_blocked THEN
                created_at := greatest(created_at, as_of - (178 - (i - 49) / 16 * 22) * interval '1 day');
            END IF;
            story_status := CASE WHEN is_blocked THEN 'Draft' ELSE
                (ARRAY['Ready', 'Approved', 'Draft', 'OutlineReview', 'ContentReview',
                       'MediaReview', 'MediaProcessing', 'Rejected'])[1 + i % 8] END;
        END IF;
        source_index := 1 + (i - 1) % cardinality(source_version_ids);
        SELECT * INTO STRICT source_version FROM story_versions v WHERE v."Id" = source_version_ids[source_index];
        SELECT * INTO STRICT source_story FROM stories s WHERE s."Id" = source_version."StoryId";
        decided_at := least(as_of, created_at + (4 + i % 17) * interval '1 hour');
        review_status := CASE
            WHEN story_status IN ('Ready', 'Approved', 'MediaProcessing') THEN 'Approved'
            WHEN story_status = 'Rejected' THEN 'Rejected'
            WHEN story_status IN ('ContentReview', 'MediaReview') THEN 'Pending'
            ELSE 'None' END;

        INSERT INTO stories (
            "Title", "Description", "Content", "CoverImageUrl", "Genre", "MoralLesson", "Language",
            "AgeBand", "ReadingLevel", "VocabularyLevel", "Status", "Source", "Scope", "OutputMode",
            "ExperienceMode", "AuthorUserId", "ChildProfileId", "IsPublished", "ChildVisibleAt",
            "PublishedAt", "AudienceRevision", "AuthoringLastVersionNo", "AuthoringRevisionToken",
            "CreatedAt", "IsDeleted"
        )
        VALUES (
            source_version."Title", NULL, source_version."Content", NULL, source_story."Genre",
            source_version."Lesson", source_story."Language",
            CASE WHEN story_status NOT IN ('Ready', 'Approved') AND i % 2 = 0 THEN '9-10'
                 ELSE source_story."AgeBand" END,
            source_story."ReadingLevel", source_story."VocabularyLevel", story_status,
            CASE WHEN is_ai THEN 'Ai' ELSE 'Manual' END,
            CASE WHEN is_creator THEN 'Creator' ELSE 'Parent' END, source_story."OutputMode",
            'reading', account_id, child_id, story_status = 'Ready',
            CASE WHEN story_status = 'Ready' THEN decided_at END,
            CASE WHEN story_status = 'Ready' THEN decided_at END,
            1, 1, md5('demo-stats-story-' || i), created_at, false
        )
        RETURNING "Id" INTO story_id;
        IF is_creator THEN
            creator_story_ids := array_append(creator_story_ids, story_id);
        END IF;

        INSERT INTO story_versions (
            "StoryId", "VersionNo", "Title", "Content", "OutlineOpening", "OutlineDevelopment",
            "OutlineEnding", "Lesson", "ReadabilityFkgl", "ReadabilityFre", "SafetyScore",
            "EditType", "EditorUserId", "IsCurrent", "AudienceRevision", "CreatedAt", "IsDeleted"
        )
        VALUES (
            story_id, 1, source_version."Title", source_version."Content", source_version."OutlineOpening",
            source_version."OutlineDevelopment", source_version."OutlineEnding", source_version."Lesson",
            source_version."ReadabilityFkgl", source_version."ReadabilityFre", source_version."SafetyScore",
            'Initial', account_id, true, 1, created_at, false
        )
        RETURNING "Id" INTO version_id;

        -- EF requires all three owned rows for every version, including drafts.
        -- The clone has no import receipt or source assistance references.
        INSERT INTO story_version_authoring_metadata (
            "StoryVersionId", "StoryId", "AuthoringOrigin", "SourceDeclaration", "RightsDeclaration"
        )
        SELECT version_id, story_id, a."AuthoringOrigin",
               coalesce(a."SourceDeclaration", 'Dữ liệu demo thống kê'),
               coalesce(a."RightsDeclaration", 'Dữ liệu demo thống kê')
          FROM (VALUES (source_version."Id")) AS src(source_id)
          LEFT JOIN story_version_authoring_metadata a ON a."StoryVersionId" = src.source_id;

        -- Preserve the revision number. Confirmation belongs to the source
        -- media package and does not carry over to the demo version.
        INSERT INTO story_version_media_states ("StoryVersionId", "MediaPackageRevision")
        SELECT version_id, coalesce(m."MediaPackageRevision", 0)
          FROM (VALUES (source_version."Id")) AS src(source_id)
          LEFT JOIN story_version_media_states m ON m."StoryVersionId" = src.source_id;

        INSERT INTO story_version_moderation_states (
            "StoryVersionId", "ReviewStatus", "ReviewSubmittedAt", "ReviewedByUserId", "ReviewedAt"
        )
        VALUES (version_id, review_status, CASE WHEN review_status <> 'None' THEN created_at END,
                CASE WHEN review_status IN ('Approved', 'Rejected') THEN reviewer_id END,
                CASE WHEN review_status IN ('Approved', 'Rejected') THEN decided_at END);

        IF story_status IN ('Ready', 'Approved') THEN
            FOR source_scene IN
                SELECT sc.* FROM story_scenes sc
                 WHERE sc."StoryVersionId" = source_version."Id" AND NOT sc."IsDeleted"
                 ORDER BY sc."SceneIndex"
            LOOP
                INSERT INTO story_scenes (
                    "StoryVersionId", "SceneIndex", "TextRangeStart", "TextRangeEnd",
                    "SceneText", "VisualDescription", "CreatedAt", "IsDeleted"
                )
                VALUES (version_id, source_scene."SceneIndex", source_scene."TextRangeStart",
                        source_scene."TextRangeEnd", source_scene."SceneText",
                        source_scene."VisualDescription", created_at, false)
                RETURNING "Id" INTO scene_id;
                INSERT INTO story_segments (
                    "StorySceneId", "SegmentOrder", "StartOffset", "EndOffset", "TextContent",
                    "CreatedAt", "IsDeleted"
                )
                SELECT scene_id, sg."SegmentOrder", sg."StartOffset", sg."EndOffset",
                       sg."TextContent", created_at, false
                  FROM story_segments sg WHERE sg."StorySceneId" = source_scene."Id" AND NOT sg."IsDeleted";
            END LOOP;
            INSERT INTO quiz_items (
                "StoryVersionId", "Type", "Question", "Choices", "CorrectAnswer", "Explanation",
                "Hint", "LearningGoal", "OptionFeedbackJson", "SourceStart", "SourceEnd",
                "SourceQuote", "CreatedAt", "IsDeleted"
            )
            SELECT version_id, q."Type", q."Question", q."Choices", q."CorrectAnswer", q."Explanation",
                   q."Hint", q."LearningGoal", q."OptionFeedbackJson", q."SourceStart", q."SourceEnd",
                   q."SourceQuote", created_at, false
              FROM quiz_items q WHERE q."StoryVersionId" = source_version."Id"
               AND q."ParentStoryPackageId" IS NULL AND NOT q."IsDeleted";
            INSERT INTO story_vocabulary (
                "StoryVersionId", "Term", "Definition", "Example", "SourceStart", "SourceEnd",
                "SourceQuote", "CreatedAt", "IsDeleted"
            )
            SELECT version_id, w."Term", w."Definition", w."Example", w."SourceStart", w."SourceEnd",
                   w."SourceQuote", created_at, false
              FROM story_vocabulary w WHERE w."StoryVersionId" = source_version."Id"
               AND w."ParentStoryPackageId" IS NULL AND NOT w."IsDeleted";
        END IF;

        IF review_status <> 'None' THEN
            sla_due_at := created_at + interval '24 hours';
            INSERT INTO moderation_items (
                "ItemType", "Status", "Priority", "StoryId", "StoryVersionId", "CreatedByUserId",
                "SourceChildProfileId", "SlaDueAt", "SlaWarnedAt", "DecidedByUserId", "DecidedAt",
                "RowVersion", "IsResubmission", "CreatedAt", "IsDeleted"
            )
            VALUES (CASE WHEN is_creator THEN 'PublicStoryReview' ELSE 'GrayZoneStory' END,
                    CASE WHEN NOT is_creator AND review_status = 'Approved' THEN 'Cleared'
                         WHEN NOT is_creator AND review_status = 'Rejected' THEN 'Blocked'
                         ELSE review_status END,
                    'Medium', story_id, version_id, account_id, child_id,
                    sla_due_at, CASE WHEN sla_due_at < as_of THEN sla_due_at END,
                    CASE WHEN review_status <> 'Pending' THEN reviewer_id END,
                    CASE WHEN review_status <> 'Pending' THEN decided_at END, 1, false, created_at, false);
        END IF;
        IF is_ai THEN
            INSERT INTO story_generation_requests (
                "StoryId", "SubmittedByUserId", "IdempotencyKey", "InputFingerprint", "ContextFingerprint",
                "ContextSnapshotJson", "AcceptedInputJson", "Status", "AttemptCount", "MaxAttempts",
                "ConcurrencyToken", "GuardrailDecision", "GuardrailCheckVersion", "GuardrailCheckedAt",
                "CanRetry", "CreatedAt", "IsDeleted"
            )
            VALUES (story_id, account_id, 'demo-stats-request-' || i, md5('input:' || i),
                    md5('context:' || i),
                    jsonb_build_object('childProfileId', child_id, 'ageBand', source_story."AgeBand",
                                       'language', source_story."Language"),
                    CASE WHEN NOT is_blocked THEN jsonb_build_object('topic', source_version."Title",
                                                                      'language', source_story."Language") END,
                    CASE WHEN is_blocked THEN 'InputBlocked' ELSE 'InputAccepted' END,
                    1, 3, md5('request:' || i), CASE WHEN is_blocked THEN 'Block' ELSE 'Allow' END,
                    'demo-statistics-v2', created_at, false, created_at, false);
        END IF;
    END LOOP;

    FOR i IN 1..25 LOOP
        SELECT s."Id", v."Id", greatest(s."PublishedAt", as_of - (1 + 179 * (1 - sqrt(random()))) * interval '1 day')
          INTO story_id, version_id, created_at
          FROM stories s JOIN story_versions v ON v."StoryId" = s."Id" AND v."IsCurrent"
         WHERE s."Id" = creator_story_ids[i];
        created_at := greatest(created_at, (SELECT a."CreatedAt" FROM user_accounts a
                                             WHERE a."Id" = parent_ids[i]));
        decided_at := least(as_of, created_at + interval '6 hours');
        INSERT INTO content_reports (
            "StoryId", "StoryVersionId", "ReporterUserId", "Reason", "Description", "Status",
            "IsReviewItem", "ReviewedByUserId", "ReviewedAt", "ResolvedAt", "CreatedAt", "IsDeleted"
        )
        VALUES (
            story_id, version_id, parent_ids[i],
            (ARRAY['SafetyConcern', 'Inappropriate', 'WrongAgeBand', 'Other', 'Copyright', 'Cultural'])[1 + i % 6],
            'Synthetic report for the admin statistics demo.',
            CASE WHEN i % 3 = 0 THEN 'Pending' ELSE 'ReviewedDismissed' END, false,
            CASE WHEN i % 3 <> 0 THEN reviewer_id END, CASE WHEN i % 3 <> 0 THEN decided_at END,
            CASE WHEN i % 3 <> 0 THEN decided_at END, created_at, false
        );
    END LOOP;

    -- 37 one-time buyers and 15 repeat buyers. Repeat buyers take five Creative
    -- cycles 35 days apart, plus 28 AddOns across those accounts (140 Paid total).
    -- Start repeat cycles late enough to put three cycles in the second half.
    -- One-time purchases are weighted toward the end of that half.
    FOR charge IN
        SELECT p AS parent_no, n AS cycle_no, 'Paid' AS status,
               CASE WHEN p <= 15 OR p % 3 <> 0 THEN creative_plan_id ELSE reading_plan_id END AS plan_id,
               0 AS addon_order
          FROM generate_series(1, 52) p
         CROSS JOIN LATERAL generate_series(1, CASE WHEN p <= 15 THEN 5 ELSE 1 END) n
        UNION ALL
        SELECT p, n, 'Paid', addon_plan_id, 1 FROM generate_series(1, 15) p
         CROSS JOIN LATERAL generate_series(1, CASE WHEN p <= 13 THEN 2 ELSE 1 END) n
        UNION ALL
        SELECT p, 0, (ARRAY['Pending', 'Expired', 'MismatchAmount'])[1 + (p - 1) % 3], creative_plan_id, 0
          FROM generate_series(1, 9) p
         ORDER BY 1, 2, 5
    LOOP
        account_id := parent_ids[charge.parent_no];
        SELECT * INTO STRICT plan FROM subscription_plans p WHERE p."Id" = charge.plan_id;
        SELECT a."CreatedAt" INTO created_at FROM user_accounts a WHERE a."Id" = account_id;
        payment_status := charge.status;
        IF payment_status = 'Pending' THEN
            created_at := as_of - interval '5 minutes';
        ELSIF payment_status <> 'Paid' THEN
            created_at := as_of - (2 + charge.parent_no) * interval '1 day';
        ELSIF charge.parent_no <= 15 THEN
            created_at := created_at + (26 + (charge.cycle_no - 1) * 35) * interval '1 day'
                          + CASE WHEN plan."PlanType" = 'AddOn' THEN interval '10 days' ELSE interval '0' END;
        ELSE
            purchase_window_start := greatest(created_at, first_day + interval '91 days');
            created_at := purchase_window_start
                          + (as_of - interval '25 minutes' - purchase_window_start) * sqrt(random());
        END IF;
        paid_at := CASE WHEN payment_status = 'Paid' THEN created_at + interval '3 minutes' END;
        payment_code := 'DEMO_STATS_V2_' || charge.parent_no || '_' || charge.cycle_no || '_' || plan."PlanType";
        INSERT INTO payment_transactions (
            "PlanId", "PayerUserId", "TransactionCode", "Amount", "Status", "SepayTransactionId",
            "CreatedAt", "ExpiresAt", "PaidAt", "IsDeleted", "LibraryLimitRule",
            "NewLibraryStoriesLimit", "AiCredits", "SubmitCredits"
        )
        VALUES (
            plan."Id", account_id, payment_code,
            plan."PriceVnd", payment_status,
            CASE WHEN payment_status IN ('Paid', 'MismatchAmount') THEN payment_code END,
            created_at, created_at + interval '15 minutes', paid_at, false,
            CASE WHEN plan."PlanType" IN ('Reading', 'Creative') THEN 2 ELSE 0 END,
            plan."WeeklyNewLibraryStories", plan."AiCredits", plan."SubmitCredits"
        )
        RETURNING "Id" INTO payment_id;

        IF payment_status = 'Paid' THEN
            cycle_end := paid_at + interval '1 month';
            IF plan."PlanType" IN ('Reading', 'Creative') THEN
                INSERT INTO user_subscriptions ("UserId", "PlanId", "StartAt", "EndAt", "Status",
                                                "PaymentId", "CreatedAt", "IsDeleted")
                VALUES (account_id, plan."Id", paid_at, cycle_end,
                        CASE WHEN cycle_end <= as_of THEN 'Expired' ELSE 'Active' END,
                        payment_id, paid_at, false);
            END IF;
            IF plan."AiCredits" > 0 THEN
                lot_expiry := cycle_end;
                IF plan."PlanType" = 'AddOn' THEN
                    SELECT coalesce(max(s."EndAt"), cycle_end) INTO lot_expiry FROM user_subscriptions s
                     WHERE s."UserId" = account_id AND paid_at >= s."StartAt" AND paid_at < s."EndAt";
                END IF;
                used_credits := CASE WHEN paid_at + interval '1 hour' <= as_of
                                     THEN least(plan."AiCredits", 1 + charge.parent_no % 2) ELSE 0 END;
                INSERT INTO credit_lots (
                    "UserId", "CreditType", "Source", "Total", "Remaining", "ExpiresAt",
                    "PaymentId", "CreatedAt", "IsDeleted"
                )
                VALUES (account_id, 'AI', CASE WHEN plan."PlanType" = 'AddOn' THEN 'AddOn' ELSE 'Cycle' END,
                        plan."AiCredits", plan."AiCredits" - used_credits, lot_expiry, payment_id, paid_at, false)
                RETURNING "Id" INTO lot_id;
                IF used_credits > 0 THEN
                    INSERT INTO credit_usages ("UserId", "LotId", "Amount", "Reason", "ConsumedAt",
                                               "CreatedAt", "IsDeleted")
                    VALUES (account_id, lot_id, used_credits, 'StoryRequest', paid_at + interval '1 hour',
                            paid_at + interval '1 hour', false);
                END IF;
            END IF;
        END IF;
    END LOOP;

    FOR day_no IN SELECT generate_series(0, 181) LOOP
        activity_day := first_day + day_no * interval '1 day';
        -- About 2,200 sessions, growing from 5 to 17 per weekday.
        FOR n IN 1..(5 + day_no * 12 / 181 +
                     CASE WHEN extract(isodow FROM activity_day) >= 6 THEN 5 ELSE 0 END) LOOP
            session_count := session_count + 1;
            seconds_read := 180 + floor(random() * 421)::integer;
            started_at := least(activity_day + (8 + random() * 14) * interval '1 hour',
                                as_of - (seconds_read + 60) * interval '1 second');
            -- On a run just after midnight UTC, the newest activities fall on yesterday.
            is_creator := random() < 0.35;
            SELECT c."Id" AS child_id, k."Id" AS credential_id INTO STRICT child_pick
              FROM child_profiles c JOIN child_access_credentials k ON k."ChildProfileId" = c."Id"
             WHERE c."Id" = ANY(child_ids) AND k."CreatedAt" <= started_at
             ORDER BY random() * CASE WHEN is_creator AND EXISTS (
                  SELECT 1 FROM user_subscriptions s WHERE s."UserId" = c."OwnerUserId"
                   AND s."StartAt" <= started_at AND s."EndAt" > started_at + seconds_read * interval '1 second'
             ) THEN 0.25 ELSE 1 END, c."Id" LIMIT 1;

            IF is_creator THEN
                SELECT s."Id", v."Id" INTO story_id, version_id
                  FROM stories s JOIN story_versions v ON v."StoryId" = s."Id" AND v."IsCurrent"
                 WHERE s."Id" = ANY(creator_story_ids) AND s."PublishedAt" <= started_at
                   AND s."Status" = 'Ready' AND s."IsPublished"
                 ORDER BY random(), s."Id" LIMIT 1;
            ELSE
                -- Backfill activity against the verified version that is public
                -- at load time. Baseline seed publication dates are much newer
                -- than the synthetic reporting window.
                version_id := source_version_ids[1 + floor(random() * cardinality(source_version_ids))::integer];
                SELECT v."StoryId" INTO STRICT story_id FROM story_versions v WHERE v."Id" = version_id;
            END IF;
            session_status := CASE WHEN session_count % 4 <> 0 THEN 'Completed'
                                   ELSE (ARRAY['Abandoned', 'Reading', 'Started'])[1 + session_count % 3] END;
            feeling := NULL;
            pages_completed := 0;
            IF session_status = 'Completed' THEN
                SELECT count(*) INTO pages_completed FROM story_scenes sc
                 WHERE sc."StoryVersionId" = version_id AND NOT sc."IsDeleted";
                feeling_roll := random();
                feeling := CASE
                    WHEN feeling_roll < 0.38 THEN 'VeryLike'
                    WHEN feeling_roll < 0.68 THEN 'Like'
                    WHEN feeling_roll < 0.82 THEN 'Neutral'
                    WHEN feeling_roll < 0.88 THEN 'Dislike'
                END;
            END IF;
            INSERT INTO reading_sessions (
                "ChildProfileId", "StoryId", "StoryVersionId", "ChildAccessCredentialId", "StartedAt",
                "CompletedAt", "Status", "PagesCompleted", "TimeSpentSeconds", "Feeling", "CreatedAt", "IsDeleted"
            )
            VALUES (
                child_pick.child_id, story_id, version_id, child_pick.credential_id, started_at,
                CASE WHEN session_status = 'Completed' THEN started_at + seconds_read * interval '1 second' END,
                session_status, pages_completed,
                CASE WHEN session_status = 'Started' THEN 0 ELSE seconds_read END,
                feeling, started_at, false
            )
            RETURNING "Id" INTO session_id;

            IF session_status <> 'Completed' THEN
                CONTINUE;
            END IF;
            SELECT count(*) INTO quiz_item_count FROM quiz_items q
             WHERE q."StoryVersionId" = version_id AND q."ParentStoryPackageId" IS NULL
               AND NOT q."IsDeleted" AND q."CorrectAnswer" IS NOT NULL;
            IF quiz_item_count = 0 THEN
                CONTINUE;
            END IF;
            quiz_session_count := quiz_session_count + 1;
            -- The baseline may have one quiz item per story. Model repeated answers
            -- when there are fewer items than attempts. Weight the mix toward
            -- four attempts so optional quiz content still yields enough answers.
            FOR attempt_no IN 1..((ARRAY[3, 4, 5, 4, 4, 4, 4, 4, 4, 3])[1 + (quiz_session_count - 1) % 10]) LOOP
                SELECT q."Id" AS item_id, q."CorrectAnswer" AS correct_answer INTO STRICT quiz
                  FROM quiz_items q WHERE q."StoryVersionId" = version_id AND q."ParentStoryPackageId" IS NULL
                   AND NOT q."IsDeleted" AND q."CorrectAnswer" IS NOT NULL
                 ORDER BY q."Id" OFFSET (attempt_no - 1) % quiz_item_count LIMIT 1;
                is_right := random() < 0.62 + 0.18 * day_no / 181;
                created_at := started_at + (seconds_read + attempt_no * 10) * interval '1 second';
                INSERT INTO quiz_attempts ("QuizItemId", "ReadingSessionId", "AnswerGiven", "IsCorrect",
                                           "AnsweredAt", "CreatedAt", "IsDeleted")
                VALUES (quiz.item_id, session_id, CASE WHEN is_right THEN quiz.correct_answer
                                                      ELSE '[demo incorrect answer]' END,
                        is_right, created_at, created_at, false);
            END LOOP;
        END LOOP;
    END LOOP;

    -- Vocabulary can be saved from the public story independently of a reading
    -- session. Sample unique child/word pairs and respect publication and signup.
    WITH candidates AS (
        SELECT c."Id" AS child_id, w."Id" AS word_id,
               greatest(c."CreatedAt", s."PublishedAt", w."CreatedAt",
                        as_of - (181 * (1 - sqrt(random()))) * interval '1 day') AS collected_at
          FROM child_profiles c
         CROSS JOIN story_vocabulary w
          JOIN story_versions v ON v."Id" = w."StoryVersionId"
          JOIN stories s ON s."Id" = v."StoryId"
         WHERE c."Id" = ANY(child_ids) AND NOT w."IsDeleted" AND w."ParentStoryPackageId" IS NULL
           AND s."Status" = 'Ready' AND s."IsPublished"
           AND ((s."Id" = ANY(creator_story_ids) AND v."IsCurrent") OR v."Id" = ANY(source_version_ids))
         ORDER BY random(), c."Id", w."Id" LIMIT 1200
    )
    INSERT INTO vocabulary_notebook_entries (
        "ChildProfileId", "StoryVocabularyId", "CollectedAt", "CreatedAt", "IsDeleted"
    )
    SELECT c.child_id, c.word_id, c.collected_at, c.collected_at, false FROM candidates c;

    INSERT INTO reading_progress (
        "ChildProfileId", "StoryId", "LastPageRead", "IsBookmarked", "IsFavorited",
        "ListenOnly", "CreatedAt", "IsDeleted"
    )
    SELECT r."ChildProfileId", r."StoryId", max(r."PagesCompleted"), true, true, false,
           max(r."CompletedAt"), false
      FROM reading_sessions r
     WHERE r."ChildProfileId" = ANY(child_ids) AND r."StoryId" = ANY(creator_story_ids)
       AND r."Status" = 'Completed'
     GROUP BY r."ChildProfileId", r."StoryId"
     ORDER BY max(r."CompletedAt") DESC, r."ChildProfileId", r."StoryId" LIMIT 45;

    INSERT INTO creator_applications ("ApplicantUserId", "Introduction", "Status", "CreatedAt", "IsDeleted")
    SELECT a."Id", 'Synthetic creator application for the admin statistics demo.', 'Pending',
           greatest(a."CreatedAt", as_of - interval '2 days'), false
      FROM user_accounts a WHERE a."Id" IN (parent_ids[59], parent_ids[60]);

    RAISE NOTICE 'Admin statistics demo loaded with % reading sessions.', session_count;
END;
$demo$;

COMMIT;
