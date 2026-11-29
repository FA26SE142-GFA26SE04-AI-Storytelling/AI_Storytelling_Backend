-- 40. reading_roadmaps (7): published, open clone, pending review, archived and draft examples.
-- Schema-only fixtures: current Story rows are child-owned until Public Library fields are added.
-- TargetAge / Domain / OutcomeGoal: lộ trình theo kỹ năng (kỹ năng ở 99_reading_roadmap_skills.sql).
-- Bộ 7 cố ý chưa có tương tác tuổi 8 trên truyện 13/14/16: gửi duyệt trượt kiểm focus_ready (ca test lỗi).
INSERT INTO reading_roadmaps (
    "Id", "Name", "Description", "AgeBand", "MainCategoryId", "ReadingLevelMin",
    "ReadingLevelMax", "DefaultDaysPerStory", "Status", "CreatedByUserId", "SubmittedAt",
    "PublishedByUserId", "PublishedAt", "ClonedFromId", "ArchivedReason",
    "ArchivedByUserId", "ArchiveNote", "ArchivedAt", "CreatedAt", "IsDeleted",
    "TargetAge", "Domain", "OutcomeGoal"
)
VALUES
    (1, 'Khám phá động vật 6-8', 'Bộ truyện mẫu đã xuất bản', 'Age_6_8', 1, 1,
     3, 2, 'Published', 11, NOW() - INTERVAL '12 days',
     12, NOW() - INTERVAL '11 days', NULL, NULL,
     NULL, NULL, NULL, NOW() - INTERVAL '14 days', false,
     7, 'Thinking', 'Bé kể lại câu chuyện theo đúng trình tự'),
    (2, 'Khám phá động vật 6-8 - bản sửa', 'Bản sao để chỉnh sửa', 'Age_6_8', 1, 1,
     3, 3, 'Draft', 11, NULL,
     NULL, NULL, 1, NULL,
     NULL, NULL, NULL, NOW() - INTERVAL '2 days', false,
     7, 'Thinking', 'Bé kể lại câu chuyện theo đúng trình tự'),
    (3, 'Khoa học quanh em 9-10', 'Chờ Moderator khác duyệt', 'Age_9_10', 4, 3,
     5, 2, 'PendingReview', 12, NOW() - INTERVAL '1 day',
     NULL, NULL, 5, NULL,
     NULL, NULL, NULL, NOW() - INTERVAL '2 days', false,
     9, 'Thinking', 'Bé phát hiện chi tiết vô lý trong truyện'),
    (4, 'Khám phá động vật 6-8 - bản cũ', 'Bản sao trước đã lưu trữ', 'Age_6_8', 1, 1,
     3, 2, 'Archived', 11, NULL,
     NULL, NULL, 1, 'ReplacedByClone',
     12, 'Thay bằng bản sao mới', NOW() - INTERVAL '3 days', NOW() - INTERVAL '5 days', false,
     7, 'Thinking', 'Bé kể lại câu chuyện theo đúng trình tự'),
    (5, 'Khoa học quanh em 9-10 - bản đã xuất bản', 'Bộ khoa học gồm hai truyện đã duyệt', 'Age_9_10', 4, 3,
     5, 2, 'Published', 11, NOW() - INTERVAL '10 days',
     12, NOW() - INTERVAL '9 days', NULL, NULL,
     NULL, NULL, NULL, NOW() - INTERVAL '11 days', false,
     9, 'Thinking', 'Bé phát hiện chi tiết vô lý trong truyện'),
    (6, 'Cổ tích cho bé 6-8', 'Bản nháp đang sắp xếp bài đọc', 'Age_6_8', 3, 1,
     3, 2, 'Draft', 12, NULL,
     NULL, NULL, NULL, NULL,
     NULL, NULL, NULL, NOW() - INTERVAL '1 day', false,
     7, 'Cognition', 'Bé quan sát tranh và kiểm chứng chi tiết'),
    (7, 'Thám tử nhí tìm manh mối', 'Lộ trình suy luận và nhân quả cho bé 8 tuổi', 'Age_6_8', 1, 1,
     3, 2, 'Draft', 11, NULL,
     NULL, NULL, NULL, NULL,
     NULL, NULL, NULL, NOW() - INTERVAL '1 day', false,
     8, 'Thinking', 'Bé suy luận từ chi tiết và nối nguyên nhân với kết quả')
ON CONFLICT ("Id") DO NOTHING;

-- Report nay nham vao mot truyen trong bo mau; roadmap phai duoc tao truoc khi gan FK.
UPDATE content_reports
SET "ReadingRoadmapId" = 3
WHERE "Id" = 7 AND "ReadingRoadmapId" IS NULL;
