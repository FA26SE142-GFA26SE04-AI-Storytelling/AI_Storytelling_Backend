-- 20. story_vocabulary (21: 16 + 5 của truyện 900 cho tương tác lúc nghe)
INSERT INTO story_vocabulary ("Id", "StoryVersionId", "Term", "Definition", "CreatedAt", "IsDeleted")
VALUES
    (1, 1, 'thông minh', 'Có khả năng suy nghĩ nhanh và chính xác', NOW() - INTERVAL '30 days', false),
    (2, 2, 'dũng cảm', 'Không sợ hãi trước khó khăn, nguy hiểm', NOW() - INTERVAL '28 days', false),
    (3, 3, 'kiên nhẫn', 'Chịu đựng, không nổi nóng khi gặp khó khăn', NOW() - INTERVAL '26 days', false),
    (4, 4, 'trung thực', 'Luôn nói thật, không gian dối', NOW() - INTERVAL '24 days', false),
    (5, 5, 'đoàn kết', 'Cùng nhau hợp sức để đạt mục tiêu chung', NOW() - INTERVAL '22 days', false),
    (6, 6, 'yêu thương', 'Tình cảm quan tâm, che chở người khác', NOW() - INTERVAL '20 days', false),
    (7, 7, 'sáng tạo', 'Có khả năng nghĩ ra ý tưởng mới', NOW() - INTERVAL '19 days', false),
    (8, 8, 'chăm chỉ', 'Chịu khó làm việc, không lười biếng', NOW() - INTERVAL '17 days', false),
    (9, 9, 'lễ phép', 'Cư xử đúng mực, tôn trọng người khác', NOW() - INTERVAL '15 days', false),
    (10, 10, 'tự tin', 'Tin tưởng vào khả năng của bản thân', NOW() - INTERVAL '13 days', false),
    (11, 14, 'chăm chỉ', 'Kiên trì làm một việc tốt mỗi ngày', NOW() - INTERVAL '7 days', false),
    (12, 15, 'xin phép', 'Hỏi ý kiến trước khi sử dụng đồ của người khác', NOW() - INTERVAL '2 days', false),
    (13, 16, 'sẻ chia', 'Cùng trao cho nhau niềm vui và điều tốt đẹp', NOW() - INTERVAL '2 hours', false),
    (14, 17, 'dẫn đường', 'Giúp người khác nhận ra lối đi', NOW() - INTERVAL '8 days', false),
    (15, 18, 'an toàn', 'Tránh những điều có thể gây nguy hiểm', NOW() - INTERVAL '1 day', false),
    (16, 19, 'dịu', 'Nhẹ nhàng, không gây chói hoặc khó chịu', NOW() - INTERVAL '1 hour', false)
ON CONFLICT ("Id") DO NOTHING;

-- Truyện 900 (tương tác lúc nghe): 5 từ đều xuất hiện trong nội dung truyện.
INSERT INTO story_vocabulary ("Id", "StoryVersionId", "Term", "Definition", "CreatedAt", "IsDeleted")
VALUES
    (900, 900, 'Thỏ', 'Con vật nhỏ, tai dài, chạy nhảy rất nhanh', NOW() - INTERVAL '1 day', false),
    (901, 900, 'rừng', 'Nơi có rất nhiều cây cối mọc thành một vùng rộng', NOW() - INTERVAL '1 day', false),
    (902, 900, 'bác Gấu', 'Chú gấu lớn tuổi, to khỏe và tốt bụng trong truyện', NOW() - INTERVAL '1 day', false),
    (903, 900, 'cửa hang', 'Chỗ mở ra để đi vào bên trong hang', NOW() - INTERVAL '1 day', false),
    (904, 900, 'người lớn', 'Những người đã trưởng thành như bố mẹ, ông bà, thầy cô', NOW() - INTERVAL '1 day', false)
ON CONFLICT ("Id") DO NOTHING;

-- Truyện mẫu 902: các từ đều có trong nội dung sáu đoạn.
INSERT INTO story_vocabulary ("Id", "StoryVersionId", "Term", "Definition", "CreatedAt", "IsDeleted")
VALUES
    (910, 902, 'luống hoa', 'Dải đất trồng nhiều cây hoa', NOW() - INTERVAL '1 day', false),
    (911, 902, 'hạt giống', 'Hạt có thể nảy mầm thành cây mới', NOW() - INTERVAL '1 day', false),
    (912, 902, 'tin tưởng', 'Tin rằng người khác sẽ làm tốt việc được nhờ', NOW() - INTERVAL '1 day', false),
    (913, 902, 'che nắng', 'Giúp tránh ánh nắng chiếu trực tiếp', NOW() - INTERVAL '1 day', false),
    (914, 902, 'khô ráo', 'Không bị ướt', NOW() - INTERVAL '1 day', false)
ON CONFLICT ("Id") DO NOTHING;

-- Bộ nghe tuổi 10: truyện 903, chờ người lớn duyệt và worker tạo media.
INSERT INTO story_vocabulary (
    "Id", "StoryVersionId", "Term", "Definition", "CreatedAt", "IsDeleted"
)
VALUES
    (915, 903, 'bến', 'Nơi dừng lại cạnh dòng nước', NOW() - INTERVAL '1 day', false),
    (916, 903, 'giỏ tre', 'Đồ đựng đan từ tre', NOW() - INTERVAL '1 day', false),
    (917, 903, 'cuộn dây', 'Dây được quấn gọn lại', NOW() - INTERVAL '1 day', false),
    (918, 903, 'chắc chắn', 'Vững, khó bị đứt hoặc gãy', NOW() - INTERVAL '1 day', false),
    (919, 903, 'giữ giỏ khô', 'Làm cho giỏ không bị ướt', NOW() - INTERVAL '1 day', false)
ON CONFLICT ("Id") DO NOTHING;
