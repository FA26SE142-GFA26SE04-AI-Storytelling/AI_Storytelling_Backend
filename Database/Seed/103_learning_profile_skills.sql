-- 103. learning_profile_skills (14) - kỹ năng mục tiêu đọc hiểu, mã thuộc RoadmapSkillCatalog đúng tuổi của bé
-- (bé 1, 3, 5, 7, 9: 6 tuổi; bé 2, 6, 8, 10: 9 tuổi; bé 4: 10 tuổi), tối đa 3 kỹ năng mỗi hồ sơ.
-- ComprehensionGoal ở 09_learning_profiles.sql là chuỗi dựng từ tên các kỹ năng này.
INSERT INTO learning_profile_skills ("Id", "LearningProfileId", "SkillCode", "CreatedAt", "IsDeleted")
VALUES
    (1, 1, 'DetailRecall', NOW() - INTERVAL '40 days', false),
    (2, 2, 'MainIdeaSelection', NOW() - INTERVAL '39 days', false),
    (3, 3, 'DetailRecall', NOW() - INTERVAL '38 days', false),
    (4, 3, 'DialogueMemory', NOW() - INTERVAL '38 days', false),
    (5, 4, 'Logic', NOW() - INTERVAL '37 days', false),
    (6, 4, 'MultiStepCause', NOW() - INTERVAL '37 days', false),
    (7, 5, 'Pronunciation', NOW() - INTERVAL '36 days', false),
    (8, 6, 'Reasoning', NOW() - INTERVAL '35 days', false),
    (9, 7, 'LetterRecognition', NOW() - INTERVAL '34 days', false),
    (10, 8, 'Relationships', NOW() - INTERVAL '33 days', false),
    (11, 9, 'DetailRecall', NOW() - INTERVAL '32 days', false),
    (12, 9, 'Prediction', NOW() - INTERVAL '32 days', false),
    (13, 10, 'MainIdeaSelection', NOW() - INTERVAL '18 days', false),
    (14, 10, 'Inconsistency', NOW() - INTERVAL '18 days', false)
ON CONFLICT ("Id") DO NOTHING;
