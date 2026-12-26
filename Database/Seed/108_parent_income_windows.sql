-- 108. parent_income_windows (1) - khoang chuyen tiep da het cua parent_demo7 (tai khoan 8); tai khoan nay khong co truyen chia se nen khong phat sinh tien.
INSERT INTO parent_income_windows ("Id", "UserId", "Kind", "StartsAt", "EndsAt", "EndReason", "OpenedByUserId", "ClosedByUserId", "CreatedAt", "UpdatedAt", "IsDeleted")
VALUES
    (1, 8, 'Transition', NOW() - INTERVAL '40 days', NOW() - INTERVAL '10 days', NULL, NULL, NULL, NOW() - INTERVAL '40 days', NULL, false)
ON CONFLICT ("Id") DO NOTHING;
