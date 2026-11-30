-- 12. story_categories (29)
INSERT INTO story_categories ("Id", "StoryId", "ContentCategoryId", "Source", "CreatedAt", "IsDeleted")
VALUES
    (1, 1, 1, 'Ai', NOW() - INTERVAL '30 days', false),
    (2, 2, 2, 'Ai', NOW() - INTERVAL '28 days', false),
    (3, 3, 3, 'Ai', NOW() - INTERVAL '26 days', false),
    (4, 4, 4, 'Moderator', NOW() - INTERVAL '24 days', false),
    (5, 5, 5, 'Parent', NOW() - INTERVAL '22 days', false),
    (6, 6, 6, 'Ai', NOW() - INTERVAL '20 days', false),
    (7, 7, 1, 'Ai', NOW() - INTERVAL '19 days', false),
    (8, 8, 2, 'Ai', NOW() - INTERVAL '17 days', false),
    (9, 9, 3, 'Ai', NOW() - INTERVAL '15 days', false),
    (10, 10, 4, 'Ai', NOW() - INTERVAL '13 days', false),
    (11, 6, 4, 'Moderator', NOW() - INTERVAL '12 days', false),
    (12, 11, 1, 'Moderator', NOW() - INTERVAL '1 day', false),
    (13, 13, 1, 'Moderator', NOW() - INTERVAL '6 days', false),
    (14, 14, 1, 'Moderator', NOW() - INTERVAL '7 days', false),
    (15, 19, 1, 'Ai', NOW() - INTERVAL '12 days', false),
    (16, 901, 6, 'Ai', NOW() - INTERVAL '3 days', false),
    (17, 902, 1, 'Ai', NOW() - INTERVAL '1 day', false)
ON CONFLICT ("Id") DO NOTHING;

-- Bộ nghe tuổi 10: truyện 903, chờ người lớn duyệt và worker tạo media.
INSERT INTO story_categories (
    "Id", "StoryId", "ContentCategoryId", "Source", "CreatedAt", "IsDeleted"
)
VALUES
    (18, 903, 1, 'Ai', NOW() - INTERVAL '1 day', false)
ON CONFLICT ("Id") DO NOTHING;

-- Roadmap fixture categories used by the candidate story filter.
INSERT INTO story_categories (
    "Id", "StoryId", "ContentCategoryId", "Source", "CreatedAt", "IsDeleted"
)
SELECT 19 + ROW_NUMBER() OVER (ORDER BY fixture.story_id),
       fixture.story_id, fixture.category_id, 'Moderator',
       NOW() - INTERVAL '4 days', false
FROM (VALUES
    (13, 5), (14, 5), (16, 5),
    (2000, 12), (2001, 12), (2002, 12),
    (2003, 12), (2004, 12), (2005, 12)
) AS fixture(story_id, category_id)
ON CONFLICT ("Id") DO NOTHING;

INSERT INTO story_categories (
    "Id", "StoryId", "ContentCategoryId", "Source", "CreatedAt", "IsDeleted"
)
VALUES
    (29, 20, 5, 'Moderator', NOW() - INTERVAL '4 days', false),
    (30, 21, 5, 'Moderator', NOW() - INTERVAL '4 days', false)
ON CONFLICT ("Id") DO NOTHING;
