-- 41. reading_roadmap_items (11): position and story are unique within each roadmap.
-- Phase / FocusInteractionType: giai đoạn và tương tác trọng tâm của bộ theo kỹ năng; bộ cũ để NULL.
INSERT INTO reading_roadmap_items (
    "Id", "ReadingRoadmapId", "StoryId", "Position", "Days", "CreatedAt", "IsDeleted",
    "Phase", "FocusInteractionType"
)
VALUES
    (1, 1, 1, 1, 2, NOW() - INTERVAL '14 days', false, NULL, NULL),
    (2, 2, 1, 1, 3, NOW() - INTERVAL '2 days', false, NULL, NULL),
    (3, 3, 6, 1, 2, NOW() - INTERVAL '2 days', false, NULL, NULL),
    (4, 3, 10, 2, 3, NOW() - INTERVAL '2 days', false, NULL, NULL),
    (5, 4, 1, 1, 2, NOW() - INTERVAL '5 days', false, NULL, NULL),
    (6, 5, 6, 1, 2, NOW() - INTERVAL '11 days', false, NULL, NULL),
    (7, 5, 10, 2, 3, NOW() - INTERVAL '11 days', false, NULL, NULL),
    (8, 6, 3, 1, 2, NOW() - INTERVAL '1 day', false, NULL, NULL),
    (9, 7, 13, 1, 2, NOW() - INTERVAL '1 day', false, 'Familiarize', 'InferenceQuestion'),
    (10, 7, 14, 2, 2, NOW() - INTERVAL '1 day', false, 'Practice', 'CauseEffect'),
    (11, 7, 16, 3, 2, NOW() - INTERVAL '1 day', false, 'Apply', 'SceneTitle')
ON CONFLICT ("Id") DO NOTHING;
