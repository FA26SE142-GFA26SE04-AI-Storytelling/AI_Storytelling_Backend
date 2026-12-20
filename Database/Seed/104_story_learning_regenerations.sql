-- 104. story_learning_regenerations (2) - cac lan AI sinh lai hoc lieu cua truyen 2, dem theo LearningRegenerationLimit trong 68_plan_settings.sql:
-- mot lan tu vung thanh cong (duoc tinh) va mot lan cau hoi bi loi (khong tinh).
INSERT INTO story_learning_regenerations ("Id", "StoryId", "UserId", "Part", "TargetAge", "Status", "CreatedAt", "UpdatedAt", "IsDeleted")
VALUES
    (1, 2, (SELECT "AuthorUserId" FROM stories WHERE "Id" = 2), 'vocabulary', NULL, 'Succeeded', NOW() - INTERVAL '27 days', NOW() - INTERVAL '27 days', false),
    (2, 2, (SELECT "AuthorUserId" FROM stories WHERE "Id" = 2), 'quiz', NULL, 'Failed', NOW() - INTERVAL '27 days', NOW() - INTERVAL '27 days', false)
ON CONFLICT ("Id") DO NOTHING;
