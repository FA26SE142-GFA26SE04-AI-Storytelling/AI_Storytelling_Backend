-- 41. reading_roadmap_items (34): position and story are unique within each roadmap.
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

-- Three ordered phases per new template. Days vary so the override control can be tested.
INSERT INTO reading_roadmap_items (
    "Id", "ReadingRoadmapId", "StoryId", "Position", "Days", "CreatedAt",
    "IsDeleted", "Phase", "FocusInteractionType"
)
SELECT 100 + (fixture.roadmap_id - 8) * 3 + fixture.position,
       fixture.roadmap_id, fixture.story_id, fixture.position,
       fixture.position + 1, NOW() - INTERVAL '4 days', false,
       CASE fixture.position WHEN 1 THEN 'Familiarize'
                             WHEN 2 THEN 'Practice'
                             ELSE 'Apply' END,
       fixture.focus
FROM (VALUES
    (8, 13, 1, 'Checkpoint'), (8, 14, 2, 'Checkpoint'), (8, 16, 3, 'Checkpoint'),
    (9, 13, 1, 'PictureSearch'), (9, 14, 2, 'PictureSearch'), (9, 16, 3, 'PictureSearch'),
    (10, 13, 1, 'InferenceQuestion'), (10, 14, 2, 'InferenceQuestion'), (10, 16, 3, 'InferenceQuestion'),
    (11, 2000, 1, 'StoryEditor'), (11, 2001, 2, 'StoryEditor'), (11, 2002, 3, 'StoryEditor'),
    (12, 2003, 1, 'LogicPuzzle'), (12, 2004, 2, 'LogicPuzzle'), (12, 2005, 3, 'LogicPuzzle'),
    (13, 13, 1, 'TrueFalse'), (13, 14, 2, 'TrueFalse'), (13, 16, 3, 'TrueFalse'),
    (14, 2003, 1, 'CompareTable'), (14, 2004, 2, 'CompareTable'), (14, 2005, 3, 'CompareTable')
) AS fixture(roadmap_id, story_id, position, focus)
ON CONFLICT ("Id") DO NOTHING;

-- Extra Apply stories for the public five-story age-7 example.
INSERT INTO reading_roadmap_items (
    "Id", "ReadingRoadmapId", "StoryId", "Position", "Days", "CreatedAt",
    "IsDeleted", "Phase", "FocusInteractionType"
)
VALUES
    (200, 13, 20, 4, 3, NOW() - INTERVAL '4 days', false, 'Apply', 'TrueFalse'),
    (201, 13, 21, 5, 4, NOW() - INTERVAL '4 days', false, 'Apply', 'TrueFalse')
ON CONFLICT ("Id") DO NOTHING;
