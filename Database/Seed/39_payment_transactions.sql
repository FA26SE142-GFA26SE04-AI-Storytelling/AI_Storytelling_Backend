-- 39. payment_transactions (5)
INSERT INTO payment_transactions ("Id", "PlanId", "PayerUserId", "TransactionCode", "Amount", "Status", "SepayTransactionId", "QrCodeUrl", "CreatedAt", "ExpiresAt", "PaidAt", "IsDeleted", "LibraryLimitRule")
VALUES
    (3, 2, 3, 'SEPAYDEMO000003', 49000, 'Pending', NULL, 'https://example.com/qr/3.png', NOW() - INTERVAL '10 minutes', NOW() + INTERVAL '5 minutes', NULL, false, 0),
    (5, 3, 4, 'SEPAYDEMO000005', 90000, 'MismatchAmount', 'SEPAY-TX-0005', 'https://example.com/qr/5.png', NOW() - INTERVAL '5 days', NOW() - INTERVAL '5 days' + INTERVAL '15 minutes', NULL, false, 0),
    (7, 3, 2, 'SEPAYDEMO000007', 99000, 'Paid', 'SEPAY-TX-0007', 'https://example.com/qr/7.png', NOW() - INTERVAL '9 days', NOW() - INTERVAL '9 days' + INTERVAL '15 minutes', NOW() - INTERVAL '9 days' + INTERVAL '3 minutes', false, 0),
    (8, 4, 2, 'SEPAYDEMO000008', 29000, 'Paid', 'SEPAY-TX-0008', 'https://example.com/qr/8.png', NOW() - INTERVAL '2 days', NOW() - INTERVAL '2 days' + INTERVAL '15 minutes', NOW() - INTERVAL '2 days' + INTERVAL '4 minutes', false, 0)
ON CONFLICT ("Id") DO NOTHING;

-- Giao dich 9: phu huynh 2 mua Goi bo sung khi goi con cong +1 ho so tre va 0 luot AI (quyen loi chot tren giao dich,
-- khac cau hinh goi hien tai); duoc ap thanh user_add_ons 1, khong co credit_lots.
INSERT INTO payment_transactions ("Id", "PlanId", "PayerUserId", "TransactionCode", "Amount", "AiCredits", "AddOnChildProfiles", "AddOnLibraryStories", "AddOnWritingAssistPerDay", "Status", "SepayTransactionId", "QrCodeUrl", "CreatedAt", "ExpiresAt", "PaidAt", "IsDeleted", "LibraryLimitRule")
VALUES
    (9, 4, 2, 'SEPAYDEMO000009', 29000, 0, 1, 0, 0, 'Paid', 'SEPAY-TX-0009', 'https://example.com/qr/9.png', NOW() - INTERVAL '1 day', NOW() - INTERVAL '1 day' + INTERVAL '15 minutes', NOW() - INTERVAL '1 day' + INTERVAL '2 minutes', false, 0)
ON CONFLICT ("Id") DO NOTHING;
