-- A closed historical fixture keeps the new table covered by seed validation without
-- consuming today's writing quota or exposing generated prose to a child.
INSERT INTO parent_outline_expansions (
    "Id", "StoryId", "OwnerUserId", "CreateOperationId", "CreateRequestHash",
    "SectionKey", "OutlineJson", "OutlineHash", "SourceRevisionToken",
    "SnapshotHash", "AudienceRevision", "Language", "AgeBand", "Purpose",
    "ContextJson", "Status", "DraftCount", "TaskRevision", "CreatedAt", "IsDeleted"
)
VALUES (
    1001, 1, 2, 'seed-outline-1001',
    'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA',
    'events',
    '{"templateId":null,"catalogVersion":null,"sections":[{"supportGroup":"events","title":"Diễn biến","lines":[{"key":"event","label":"Sự kiện","value":"Thỏ tìm bóng"}]}]}'::jsonb,
    'BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB',
    '00000000000000000000000000000000',
    'CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC',
    1, 'vi', '6-8', 'free',
    '{"request":{},"serverContext":null}'::jsonb,
    'Closed', 0, 1, '2026-10-14T08:00:00Z', false
)
ON CONFLICT ("Id") DO NOTHING;
