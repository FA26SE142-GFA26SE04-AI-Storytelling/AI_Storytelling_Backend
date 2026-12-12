-- 101. user_add_ons (1) - phu huynh 2: Goi bo sung tu giao dich 9 (+1 ho so tre), gan chu ky user_subscriptions 1, het han cung chu ky.
INSERT INTO user_add_ons ("Id", "UserId", "PaymentId", "SubscriptionId", "ChildProfiles", "LibraryStories", "WritingAssistPerDay", "StartAt", "ExpiresAt", "CreatedAt", "IsDeleted")
VALUES
    (1, 2, 9, 1, 1, 0, 0, NOW() - INTERVAL '1 day' + INTERVAL '2 minutes', NOW() - INTERVAL '9 days' + INTERVAL '1 month', NOW() - INTERVAL '1 day' + INTERVAL '2 minutes', false)
ON CONFLICT ("Id") DO NOTHING;
