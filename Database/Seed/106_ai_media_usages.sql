-- 106. ai_media_usages (3) - chi phi cua tung lan Core goi thang Google khi lam media cho truyen AI (truyen 2): ve mot anh, doc mot doan, nghe lai doan do;
-- chi phi tinh theo don gia demo trong 68_plan_settings.sql. Chi phuc vu thong ke, khong tru vao ngan sach cua luot.
INSERT INTO ai_media_usages ("Id", "StoryId", "GenerationJobId", "Operation", "Model", "HttpStatus", "InputTokens", "TextOutputTokens", "MediaOutputTokens", "BilledSeconds", "CostVnd", "CreatedAt", "IsDeleted")
VALUES
    (1, 2, NULL, 'image', 'gemini-3.1-flash-image', 200, 600, 0, 1120, 0, 1684.5000, NOW() - INTERVAL '28 days', false),
    (2, 2, NULL, 'speech', 'gemini-3.8-flash-tts', 200, 200, 0, 2000, 0, 451.5000, NOW() - INTERVAL '28 days', false),
    (3, 2, NULL, 'wordTiming', 'speech-to-text', 200, 0, 0, 0, 80, 533.3333, NOW() - INTERVAL '28 days', false)
ON CONFLICT ("Id") DO NOTHING;
