-- Danh mục huy hiệu mặc định; chạy an toàn khi migration đã seed sẵn.
INSERT INTO badge_definitions ("Id", "Code", "Name", "Description", "HowToEarn", "CriteriaType", "Threshold", "DisplayOrder", "Status", "CreatedAt", "IsDeleted")
VALUES
    (1, 'FIRST_STORY_COMPLETED', 'Truyện đầu tiên', 'Bé đã đọc xong truyện đầu tiên!', 'Đọc xong 1 truyện nhé!', 'StoriesCompleted', 1, 1, 'Active', NOW(), false),
    (2, 'BOOKWORM', 'Mọt sách', 'Bé đã đọc xong 5 truyện khác nhau!', 'Đọc xong 5 truyện khác nhau nhé!', 'StoriesCompleted', 5, 2, 'Active', NOW(), false),
    (3, 'STREAK_3_DAYS', 'Đọc 3 ngày liền', 'Bé đã đọc truyện 3 ngày liên tiếp!', 'Đọc truyện 3 ngày liên tiếp nhé!', 'StreakDays', 3, 3, 'Active', NOW(), false),
    (4, 'STREAK_7_DAYS', 'Đọc 7 ngày liền', 'Bé đã đọc truyện 7 ngày liên tiếp!', 'Đọc truyện 7 ngày liên tiếp nhé!', 'StreakDays', 7, 4, 'Active', NOW(), false),
    (5, 'QUIZ_CHAMPION', 'Nhà vô địch câu hỏi', 'Bé trả lời khớp hết các câu hỏi của một truyện!', 'Trả lời đúng hết câu hỏi của một truyện nhé!', 'QuizPerfectRun', 1, 5, 'Active', NOW(), false),
    (6, 'WORD_COLLECTOR_50', 'Nhà sưu tầm từ', 'Bé đã lưu 50 từ vào Sổ tay!', 'Lưu 50 từ vào Sổ tay nhé!', 'WordsCollected', 50, 6, 'Active', NOW(), false),
    (7, 'ROADMAP_FINISHER', 'Về đích lộ trình', 'Bé đã đọc hết các truyện bố mẹ chọn!', 'Đọc hết các truyện bố mẹ chọn nhé!', 'RoadmapFinished', 1, 7, 'Active', NOW(), false)
ON CONFLICT DO NOTHING;
