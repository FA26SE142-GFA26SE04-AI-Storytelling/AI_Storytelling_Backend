-- 101. story_idea_reuse_reviews (1): bản ghi mẫu rà soát Saved Input cho kiểm tra độ khớp schema seed.
INSERT INTO story_idea_reuse_reviews (
    "Id", "StoryId", "StoryGenerationRequestId", "ReviewedInputSnapshotJson",
    "NoCopyrightInfringement", "NoBlockedSensitiveContent", "IsAllowed",
    "ReviewerUserId", "ReviewedAt", "Reason", "CreatedAt", "IsDeleted"
)
VALUES
    (1, 2, 1, '{"topic":"Khám phá rừng xanh","genre":"Phiêu lưu","characterMode":"specified","characters":["Một bạn nhỏ dũng cảm"],"settingMode":"specified","setting":"Khu rừng xanh","lesson":"Trân trọng thiên nhiên","vocabularyLevel":"level_3","language":"vi","targetLength":900}'::jsonb,
     false, false, false, 11, NOW() - INTERVAL '1 day', 'Bản ghi mẫu khởi tạo dữ liệu seed.', NOW() - INTERVAL '1 day', false)
ON CONFLICT ("Id") DO NOTHING;
