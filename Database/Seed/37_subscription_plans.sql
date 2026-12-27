-- 37. subscription_plans (12) - Goi thang phu huynh: Goi Doc, Goi Doc Gia dinh, Goi Sang tao; goi mua them phu huynh: Them truyen AI, Them luot doc, Them luot gui duyet truyen, Them ho so be; goi thang Creator: Goi Creator, Goi Gui duyet; goi mua them Creator: Them luot AI, Them luot gui duyet. Goi Creator (mua mot lan) da ngung ban, giu cho giao dich cu. Quyen loi: MaxChildProfiles, WeeklyNewLibraryStories (so luot doc thu vien moi chu ky), CanCopyRoadmapTemplates, ReadAloudPerMonth, WritingAssistPerDay; AddOnLibraryStories la so luot doc cong them. MaxQuantity va QuantityDiscounts: mua nhieu mot lan va bac giam gia, chi goi mua them cua phu huynh.
INSERT INTO subscription_plans ("Id", "Name", "PlanType", "Audience", "PriceVnd", "AiCredits", "SubmitCredits", "IsActive", "MaxChildProfiles", "WeeklyNewLibraryStories", "CanCopyRoadmapTemplates", "ReadAloudPerMonth", "WritingAssistPerDay", "AddOnChildProfiles", "AddOnLibraryStories", "AddOnWritingAssistPerDay", "MaxQuantity", "QuantityDiscounts", "CreatedAt", "IsDeleted")
VALUES
    (2, 'Gói Đọc', 'Reading', 'User', 49000, 0, 0, true, 4, 60, true, 60, 5, 0, 0, 0, 1, NULL, NOW() - INTERVAL '60 days', false),
    (3, 'Gói Sáng tạo', 'Creative', 'User', 149000, 2, 0, true, 4, 100, true, 60, 20, 0, 0, 0, 1, NULL, NOW() - INTERVAL '60 days', false),
    (4, 'Thêm truyện AI', 'AddOn', 'User', 69000, 1, 0, true, 0, NULL, false, NULL, 0, 0, 0, 0, 20, '[{"minQuantity":3,"discountPercent":3},{"minQuantity":5,"discountPercent":5},{"minQuantity":10,"discountPercent":8}]', NOW() - INTERVAL '60 days', false),
    (5, 'Gói Creator (mua một lần)', 'CreatorPack', 'Creator', 99000, 6, 20, false, 0, NULL, false, NULL, 0, 0, 0, 0, 1, NULL, NOW() - INTERVAL '60 days', false),
    (6, 'Gói Đọc Gia đình', 'Reading', 'User', 89000, 0, 0, true, 6, 120, true, 60, 5, 0, 0, 0, 1, NULL, NOW() - INTERVAL '60 days', false),
    (7, 'Gói Creator', 'CreatorMonthly', 'Creator', 129000, 2, 10, true, 0, NULL, false, NULL, 0, 0, 0, 0, 1, NULL, NOW() - INTERVAL '60 days', false),
    (8, 'Gói Gửi duyệt', 'CreatorMonthly', 'Creator', 49000, 0, 20, true, 0, NULL, false, NULL, 0, 0, 0, 0, 1, NULL, NOW() - INTERVAL '60 days', false),
    (9, 'Thêm lượt đọc', 'AddOn', 'User', 19000, 0, 0, true, 0, NULL, false, NULL, 0, 0, 20, 0, 10, '[{"minQuantity":3,"discountPercent":5},{"minQuantity":5,"discountPercent":10}]', NOW() - INTERVAL '60 days', false),
    (10, 'Thêm lượt AI', 'AddOn', 'Creator', 69000, 1, 0, true, 0, NULL, false, NULL, 0, 0, 0, 0, 1, NULL, NOW() - INTERVAL '60 days', false),
    (11, 'Thêm lượt gửi duyệt', 'AddOn', 'Creator', 19000, 0, 5, true, 0, NULL, false, NULL, 0, 0, 0, 0, 1, NULL, NOW() - INTERVAL '60 days', false),
    (12, 'Thêm lượt gửi duyệt truyện', 'AddOn', 'User', 4000, 0, 1, false, 0, NULL, false, NULL, 0, 0, 0, 0, 25, '[{"minQuantity":5,"discountPercent":5},{"minQuantity":15,"discountPercent":10},{"minQuantity":25,"discountPercent":14}]', NOW() - INTERVAL '60 days', false),
    (13, 'Thêm hồ sơ bé', 'AddOn', 'User', 19000, 0, 0, true, 0, NULL, false, NULL, 0, 1, 0, 0, 1, NULL, NOW() - INTERVAL '60 days', false)
ON CONFLICT ("Id") DO NOTHING;
