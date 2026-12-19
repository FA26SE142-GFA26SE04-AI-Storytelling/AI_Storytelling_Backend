-- 9. learning_profiles (10 - unique theo ChildProfileId)
INSERT INTO learning_profiles (
    "Id", "ChildProfileId", "ReadingLevel", "ComprehensionGoal", "CreatedAt", "IsDeleted", "ReadingMode"
)
VALUES
    (1, 1, 2, 'Rèn kỹ năng: Hiểu chi tiết', NOW() - INTERVAL '40 days', false, 'ListenFirst'),
    (2, 2, 3, 'Rèn kỹ năng: Chọn lọc ý chính', NOW() - INTERVAL '39 days', false, 'ReadFirst'),
    (3, 3, 1, 'Rèn kỹ năng: Hiểu chi tiết, Ghi nhớ lời thoại', NOW() - INTERVAL '38 days', false, 'ListenFirst'),
    (4, 4, 4, 'Rèn kỹ năng: Logic, Nhân quả nhiều bước', NOW() - INTERVAL '37 days', false, 'ReadFirst'),
    (5, 5, 2, 'Rèn kỹ năng: Phát âm', NOW() - INTERVAL '36 days', false, 'ListenFirst'),
    (6, 6, 3, 'Rèn kỹ năng: Lập luận, suy luận giả định', NOW() - INTERVAL '35 days', false, 'ReadFirst'),
    (7, 7, 1, 'Rèn kỹ năng: Nhận diện chữ', NOW() - INTERVAL '34 days', false, 'ListenFirst'),
    (8, 8, 5, 'Rèn kỹ năng: Hiểu quan hệ có hướng', NOW() - INTERVAL '33 days', false, 'ReadFirst'),
    (9, 9, 2, 'Rèn kỹ năng: Hiểu chi tiết, Dự đoán', NOW() - INTERVAL '32 days', false, 'ListenFirst'),
    (10, 10, 3, 'Rèn kỹ năng: Phát hiện bất nhất, Chọn lọc ý chính', NOW() - INTERVAL '18 days', false, 'ReadFirst')
ON CONFLICT ("Id") DO NOTHING;
