-- 18. quiz_items (20: 16 + 3 của truyện 900 cho tương tác lúc nghe + 1 câu thứ hai của phiên bản 1)
INSERT INTO quiz_items ("Id", "StoryVersionId", "Type", "Question", "Choices", "CorrectAnswer", "CreatedAt", "IsDeleted")
VALUES
    (1, 1, 'MultipleChoice', 'Nhân vật chính trong câu chuyện là ai?', '["Chú Thỏ","Chú Ruồi","Chú Rùa"]', 'Chú Thỏ', NOW() - INTERVAL '30 days', false),
    (2, 2, 'TrueFalse', 'Khu rừng xanh có nhiều điều kỳ diệu.', '["Dung","Sai"]', 'Dung', NOW() - INTERVAL '28 days', false),
    (3, 3, 'MultipleChoice', 'Vương quốc trong truyện có điều gì đặc biệt?', '["Phép thuật","Công nghệ","Chiến tranh"]', 'Phép thuật', NOW() - INTERVAL '26 days', false),
    (4, 4, 'ShortAnswer', 'Kể tên một hành tinh xuất hiện trong truyện.', NULL, 'Sao Hỏa', NOW() - INTERVAL '24 days', false),
    (5, 5, 'TrueFalse', 'Hai người bạn trong truyện luôn giúp đỡ nhau.', '["Dung","Sai"]', 'Dung', NOW() - INTERVAL '22 days', false),
    (6, 6, 'MultipleChoice', 'Bí mật dưới đáy đại dương là gì?', '["Rạn san hô kỳ diệu","Kho báu","Tau dam"]', 'Rạn san hô kỳ diệu', NOW() - INTERVAL '20 days', false),
    (7, 7, 'ShortAnswer', 'Gia đình trong truyện thường làm gì vào buổi tối?', NULL, 'Quây quần bên nhau', NOW() - INTERVAL '19 days', false),
    (8, 8, 'TrueFalse', 'Siêu nhân tí hon có sức mạnh đặc biệt.', '["Dung","Sai"]', 'Dung', NOW() - INTERVAL '17 days', false),
    (9, 9, 'MultipleChoice', 'Nhóm bạn trong truyện có bao nhiêu người?', '["Ba","Bon","Nam"]', 'Bon', NOW() - INTERVAL '15 days', false),
    (10, 10, 'ShortAnswer', 'Fair-play nghĩa là gì?', NULL, 'Chơi đẹp và trung thực', NOW() - INTERVAL '13 days', false),
    (11, 14, 'MultipleChoice', 'Ai chăm sóc khu vườn?', '["Mai","Nam","Cả hai"]', 'Mai', NOW() - INTERVAL '7 days', false),
    (12, 15, 'MultipleChoice', 'Ai chăm sóc khu vườn?', '["Mai","Nam","Cả hai"]', 'Mai', NOW() - INTERVAL '2 days', false),
    (13, 16, 'MultipleChoice', 'Ai chăm sóc khu vườn?', '["Mai","Nam","Cả hai"]', 'Cả hai', NOW() - INTERVAL '2 hours', false),
    (14, 17, 'TrueFalse', 'Ngọn đèn giúp các bạn tìm đường.', '["Đúng","Sai"]', 'Đúng', NOW() - INTERVAL '8 days', false),
    (15, 18, 'TrueFalse', 'Đặt đèn sát rèm cửa là an toàn.', '["Đúng","Sai"]', 'Sai', NOW() - INTERVAL '1 day', false),
    (16, 19, 'TrueFalse', 'An đặt ngọn đèn ở vị trí an toàn.', '["Đúng","Sai"]', 'Đúng', NOW() - INTERVAL '1 hour', false)
ON CONFLICT ("Id") DO NOTHING;

-- Truyện 900 (tương tác lúc nghe): đủ 3 loại câu hỏi để gói duyệt có quiz.
INSERT INTO quiz_items ("Id", "StoryVersionId", "Type", "Question", "Choices", "CorrectAnswer", "CreatedAt", "IsDeleted")
VALUES
    (900, 900, 'MultipleChoice', 'Ai giúp Thỏ tìm đường về?', '["Bác Gấu","Mẹ Thỏ"]', 'Bác Gấu', NOW() - INTERVAL '1 day', false),
    (901, 900, 'TrueFalse', 'Thỏ bị lạc trong rừng.', '["Đúng","Sai"]', 'Đúng', NOW() - INTERVAL '1 day', false),
    (902, 900, 'ShortAnswer', 'Khi bị lạc, Thỏ học được điều gì?', NULL, 'Nhờ người lớn', NOW() - INTERVAL '1 day', false)
ON CONFLICT ("Id") DO NOTHING;

-- Truyện mẫu 902: quiz đi kèm gói duyệt nội dung.
INSERT INTO quiz_items ("Id", "StoryVersionId", "Type", "Question", "Choices", "CorrectAnswer", "CreatedAt", "IsDeleted")
VALUES
    (910, 902, 'MultipleChoice', 'Ai mang hạt giống tới vườn?', '["Mai","Nam","An"]', 'Nam', NOW() - INTERVAL '1 day', false),
    (911, 902, 'TrueFalse', 'An che nắng cho Nam bằng chiếc ô.', '["Đúng","Sai"]', 'Đúng', NOW() - INTERVAL '1 day', false),
    (912, 902, 'ShortAnswer', 'Vì sao Mai quay lại?', NULL, 'Lấy hạt giống giúp Nam', NOW() - INTERVAL '1 day', false)
ON CONFLICT ("Id") DO NOTHING;

-- Câu thứ hai của phiên bản 1 (truyện 1) để kết quả đọc phía phụ huynh có nhiều lần làm quiz
-- (xem 24_reading_sessions.sql, phiên 101–104 của bé 1).
INSERT INTO quiz_items ("Id", "StoryVersionId", "Type", "Question", "Choices", "CorrectAnswer", "CreatedAt", "IsDeleted")
VALUES
    (101, 1, 'TrueFalse', 'Chú Thỏ sống trong khu rừng.', '["Dung","Sai"]', 'Dung', NOW(), false)
ON CONFLICT ("Id") DO NOTHING;

-- Bộ nghe tuổi 10: truyện 903, chờ người lớn duyệt và worker tạo media.
INSERT INTO quiz_items (
    "Id", "StoryVersionId", "Type", "Question", "Choices", "CorrectAnswer", "CreatedAt", "IsDeleted"
)
VALUES
    (913, 903, 'MultipleChoice', 'Ai đến bến trước Minh?', '["Lan","Minh","Bác thợ"]', 'Lan', NOW() - INTERVAL '1 day', false),
    (914, 903, 'TrueFalse', 'Lan và Minh đều đội mũ.', '["Đúng","Sai"]', 'Đúng', NOW() - INTERVAL '1 day', false),
    (915, 903, 'ShortAnswer', 'Hai bạn nhờ ai kiểm tra dây và ván?', NULL, 'Bác thợ', NOW() - INTERVAL '1 day', false)
ON CONFLICT ("Id") DO NOTHING;
