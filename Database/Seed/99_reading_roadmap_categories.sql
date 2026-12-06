-- reading_roadmap_categories: chủ đề của từng bộ (nhiều chủ đề/bộ; ở đây mỗi bộ mẫu một chủ đề).
INSERT INTO reading_roadmap_categories (
    "Id", "ReadingRoadmapId", "ContentCategoryId", "CreatedAt", "IsDeleted"
)
VALUES
    (1, 1, 1, NOW() - INTERVAL '1 day', false),
    (2, 2, 1, NOW() - INTERVAL '1 day', false),
    (3, 3, 4, NOW() - INTERVAL '1 day', false),
    (4, 4, 1, NOW() - INTERVAL '1 day', false),
    (5, 5, 4, NOW() - INTERVAL '1 day', false),
    (6, 6, 3, NOW() - INTERVAL '1 day', false),
    (7, 7, 1, NOW() - INTERVAL '1 day', false),
    (8, 8, 5, NOW() - INTERVAL '1 day', false),
    (9, 9, 5, NOW() - INTERVAL '1 day', false),
    (10, 10, 5, NOW() - INTERVAL '1 day', false),
    (11, 11, 12, NOW() - INTERVAL '1 day', false),
    (12, 12, 12, NOW() - INTERVAL '1 day', false),
    (13, 13, 5, NOW() - INTERVAL '1 day', false),
    (14, 14, 12, NOW() - INTERVAL '1 day', false)
ON CONFLICT ("Id") DO NOTHING;
