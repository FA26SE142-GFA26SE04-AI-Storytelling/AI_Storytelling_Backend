-- 4. child_profiles (12)
INSERT INTO child_profiles (
    "Id", "OwnerUserId", "Nickname", "AgeBand", "Language", "Status", "CreatedAt", "IsDeleted", "AvatarId"
)
VALUES
    (1, 2, 'Bé An', 'Age_6_8', 'vi', 'Active', NOW() - INTERVAL '40 days', false, 'avatar-rabbit'),
    (2, 2, 'Bé Bình', 'Age_9_10', 'vi', 'Active', NOW() - INTERVAL '39 days', false, 'avatar-tiger'),
    (3, 3, 'Bé Chi', 'Age_6_8', 'vi', 'Active', NOW() - INTERVAL '38 days', false, 'avatar-bear'),
    (4, 3, 'Bé Đạt', 'Age_9_10', 'vi', 'Active', NOW() - INTERVAL '37 days', false, 'avatar-dolphin'),
    (5, 4, 'Bé Em', 'Age_6_8', 'vi', 'Draft', NOW() - INTERVAL '36 days', false, 'avatar-cat'),
    (6, 4, 'Bé Phúc', 'Age_9_10', 'vi', 'Active', NOW() - INTERVAL '35 days', false, 'avatar-whale'),
    (7, 5, 'Bé Giang', 'Age_6_8', 'vi', 'Active', NOW() - INTERVAL '34 days', false, 'avatar-fox'),
    (8, 5, 'Bé Hạnh', 'Age_9_10', 'vi', 'Active', NOW() - INTERVAL '33 days', false, 'avatar-lion'),
    (9, 6, 'Bé Ý', 'Age_6_8', 'vi', 'Draft', NOW() - INTERVAL '32 days', false, 'avatar-owl'),
    (10, 6, 'Bé Khang', 'Age_9_10', 'vi', 'Draft', NOW() - INTERVAL '18 days', false, 'avatar-eagle'),
    (11, 3, 'Bé Lâm', 'Age_6_8', 'vi', 'Active', NOW() - INTERVAL '16 days', false, 'avatar-panda'),
    (12, 8, 'Bé Minh', 'Age_9_10', 'vi', 'Active', NOW() - INTERVAL '15 days', false, 'avatar-koala')
ON CONFLICT ("Id") DO NOTHING;

-- Bé Bình là hồ sơ tuổi 9 dùng thử bộ nghe của truyện 902; giữ tuổi đã nhập nếu khác.
UPDATE child_profiles SET "Age" = 9 WHERE "Id" = 2 AND "Age" IS NULL;

-- Bé Đạt (chủ hồ sơ parent_demo2) dùng bộ tuổi 10 của truyện 903.
UPDATE child_profiles SET "Age" = 10 WHERE "Id" = 4 AND "Age" IS NULL;

-- Bé chỉ nhận tương tác nghe theo tuổi thật trong hồ sơ (không đoán từ nhóm tuổi): hồ sơ mẫu chưa có tuổi
-- được đặt tuổi nhỏ nhất của nhóm; giữ tuổi đã nhập nếu có.
UPDATE child_profiles SET "Age" = CASE "AgeBand" WHEN 'Age_6_8' THEN 6 ELSE 9 END
WHERE "Id" BETWEEN 1 AND 12 AND "Age" IS NULL;
