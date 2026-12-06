-- 100. child_roadmap_enrollments (2): đăng ký lộ trình mẫu khớp các truyện chép từ bộ 5 ở 47_child_roadmap_items.sql.
-- Bé An (1) đang chờ; Bé Chi (3) đang đọc.
INSERT INTO child_roadmap_enrollments (
    "Id", "ChildProfileId", "ReadingRoadmapId", "Status", "EnrolledByUserId", "EnrolledAt", "StartedAt",
    "CompletedAt", "CancelledAt", "CancelledByUserId", "CreatedAt", "IsDeleted"
)
VALUES
    (1, 1, 5, 'NotStarted', 2, NOW() - INTERVAL '3 days', NULL, NULL, NULL, NULL, NOW() - INTERVAL '3 days', false),
    (2, 3, 5, 'InProgress', 3, NOW() - INTERVAL '4 days', NOW() - INTERVAL '1 day', NULL, NULL, NULL, NOW() - INTERVAL '4 days', false)
ON CONFLICT ("Id") DO NOTHING;

UPDATE child_roadmap_items SET "EnrollmentId" = 1 WHERE "Id" = 4 AND "EnrollmentId" IS NULL;
UPDATE child_roadmap_items SET "EnrollmentId" = 2 WHERE "Id" = 5 AND "EnrollmentId" IS NULL;
