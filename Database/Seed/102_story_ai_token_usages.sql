-- 102. story_ai_token_usages (2) - token cua tung lan Core goi AI API cho truyen AI (ngan sach token moi luot):
-- chi phi tinh theo don gia demo trong 68_plan_settings.sql (7500 / 62500 VND cho 1 trieu token vao / ra);
-- lan sinh dan y cua job 1 (truyen 2) gom mot lan bi loai va mot lan thanh cong. Luot seed khong gan truyen nen CreditUsageId de trong.
INSERT INTO story_ai_token_usages ("Id", "StoryId", "GenerationJobId", "CreditUsageId", "Endpoint", "HttpStatus", "InputTokens", "OutputTokens", "CostVnd", "CreatedAt", "IsDeleted")
VALUES
    (1, 2, 1, NULL, 'api/ai/outline', 422, 2100, 850, 68.8750, NOW() - INTERVAL '28 days', false),
    (2, 2, 1, NULL, 'api/ai/outline', 200, 2400, 900, 74.2500, NOW() - INTERVAL '28 days', false)
ON CONFLICT ("Id") DO NOTHING;
