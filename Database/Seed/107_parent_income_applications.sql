-- 107. parent_income_applications (1) - don nhan thu nhap bi tu choi cua parent_demo7 (tai khoan 8): Admin xem duoc o bo loc Tu choi, phu huynh thay ly do.
-- parent_demo1 va parent_demo2 de trong de thu luong nop don tu dau.
INSERT INTO parent_income_applications ("Id", "ApplicantUserId", "PenName", "Introduction", "TermsVersion", "TermsAcceptedAt", "Status", "ReviewedByUserId", "ReviewedAt", "RejectionReason", "CreatedAt", "UpdatedAt", "IsDeleted")
VALUES
    (1, 8, 'Mẹ Giang', 'Mình kể chuyện cho con mỗi tối và muốn chia sẻ.', '2026-12', NOW() - INTERVAL '9 days', 'Rejected', 1, NOW() - INTERVAL '8 days', 'Phần giới thiệu chưa nói rõ tranh trong truyện do ai làm.', NOW() - INTERVAL '9 days', NOW() - INTERVAL '8 days', false)
ON CONFLICT ("Id") DO NOTHING;
