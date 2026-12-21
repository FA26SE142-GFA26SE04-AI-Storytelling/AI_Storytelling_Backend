-- 104. moderation_findings (2) - muc loi theo vi tri cua lan yeu cau sua o muc duyet 18 (truyen 13, phien ban 15):
-- ca hai do moderator_demo1 (11) ghi khi quyet dinh, creator_demo da phan hoan "Fixed" sau do (giai doan chua gui duyet lai,
-- nen gui phien ban 16 van duoc; muc gui lai khi duoc quyet dinh phai kem findingVerdicts cho ca hai muc loi nay).
-- Chua co ket luan (Verdict) vi chua co lan duyet lai nao. Id muc loi sinh sau seed bat dau tu 3.
INSERT INTO moderation_findings (
    "Id", "ModerationItemId", "StoryId", "StoryVersionId", "PartType", "PartId", "SceneIndex", "Quote",
    "TargetSnapshotJson", "Note", "CreatedByUserId", "CreatorResponse", "CreatorResponseText", "RespondedAt",
    "CreatedAt", "IsDeleted", "Severity"
)
VALUES
    (1, 18, 13, 15, 'scene_text', 15, 0, 'Nam hái tất cả những bông hoa đẹp nhất',
     '{"sceneIndex":0,"sceneText":"Mai trồng hoa. Nam hái tất cả những bông hoa đẹp nhất.","quote":"Nam hái tất cả những bông hoa đẹp nhất"}'::jsonb,
     'Làm rõ cách hai bạn sẻ chia', 11, 'Fixed', 'Đã thêm việc Nam xin phép và chia hoa cho lớp', NOW() - INTERVAL '4 hours',
     NOW() - INTERVAL '6 hours', false, 'Minor'),
    (2, 18, 13, 15, 'metadata', NULL, NULL, NULL,
     '{"title":"Khu vườn biết sẻ chia","description":"Mẫu Creator gửi lại sau yêu cầu sửa WF-L5A","lesson":"Cần làm rõ việc xin phép và sẻ chia"}'::jsonb,
     'Bài học cần nêu rõ việc xin phép và sẻ chia', 11, 'Fixed', NULL, NOW() - INTERVAL '3 hours',
     NOW() - INTERVAL '6 hours', false, 'Minor')
ON CONFLICT ("Id") DO NOTHING;
