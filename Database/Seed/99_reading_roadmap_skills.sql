-- 99. reading_roadmap_skills (16): kỹ năng mục tiêu của bộ mẫu; mã lấy từ RoadmapSkillCatalog (đúng tuổi + lĩnh vực của bộ).
INSERT INTO reading_roadmap_skills (
    "Id", "ReadingRoadmapId", "SkillCode", "CreatedAt", "IsDeleted"
)
VALUES
    (1, 1, 'Sequencing', NOW() - INTERVAL '14 days', false),
    (2, 2, 'Sequencing', NOW() - INTERVAL '2 days', false),
    (3, 3, 'Inconsistency', NOW() - INTERVAL '2 days', false),
    (4, 4, 'Sequencing', NOW() - INTERVAL '5 days', false),
    (5, 5, 'Inconsistency', NOW() - INTERVAL '11 days', false),
    (6, 6, 'Observation', NOW() - INTERVAL '1 day', false),
    (7, 7, 'Inference', NOW() - INTERVAL '1 day', false),
    (8, 7, 'CauseEffect', NOW() - INTERVAL '1 day', false),
    (9, 7, 'MainIdea', NOW() - INTERVAL '1 day', false)
ON CONFLICT ("Id") DO NOTHING;

-- One catalog skill per complete fixture, matching age/domain/focus above.
INSERT INTO reading_roadmap_skills (
    "Id", "ReadingRoadmapId", "SkillCode", "CreatedAt", "IsDeleted"
)
VALUES
    (10, 8, 'DetailRecall', NOW() - INTERVAL '4 days', false),
    (11, 9, 'Observation', NOW() - INTERVAL '4 days', false),
    (12, 10, 'Inference', NOW() - INTERVAL '4 days', false),
    (13, 11, 'MainIdeaSelection', NOW() - INTERVAL '4 days', false),
    (14, 12, 'Logic', NOW() - INTERVAL '4 days', false),
    (15, 13, 'Verification', NOW() - INTERVAL '4 days', false),
    (16, 14, 'Comparison', NOW() - INTERVAL '4 days', false)
ON CONFLICT ("Id") DO NOTHING;
