-- 60. listening_interactions (21: bộ cũ 900-905, bộ tuổi 6 920-924, bộ tuổi 7 930-934, bộ tuổi 8 935-939)
-- Tương tác lúc nghe chỉ neo được vào cuối một đoạn văn không phải đoạn cuối; truyện 900 có 6 đoạn nên đủ chỗ.
-- Bộ này giống gói Phase 4 sinh ra cho nội dung của 11_stories.sql (Id 900): vị trí neo và câu trích đã được
-- ListeningInteractionRules kiểm đạt (offset tính theo đúng chuỗi nội dung, không đổi chữ khi sửa seed).
-- Đoạn kết thúc tại offset: P1=44, P2=148, P3=197, P4=231, P5=256, P6=296.
-- Các tương tác chưa gắn scene (StorySceneId NULL): Phase 5 gắn sau khi truyện được duyệt.
-- Id 900 giữ nguyên để khớp docs/api/api-test-tuong-tac-luc-nghe-p1-p4.html.
INSERT INTO listening_interactions (
    "Id", "StoryVersionId", "Type", "AnchorOffset", "Kind", "Prompt", "SourceQuote", "SourceStart", "SourceEnd", "CharacterName", "HiddenWord", "Hint", "RevealOffset", "Explanation", "MatchFeedback", "NoMatchFeedback", "WaitFeedback", "CreatedAt", "IsDeleted"
)
VALUES
    (900, 900, 'Checkpoint', 44, 'Emotion', 'Trong rừng tối, con nghĩ gì về Thỏ?', 'Trời bắt đầu tối.', 25, 42, NULL, NULL, NULL, NULL, 'Trời tối nên Thỏ thấy sợ.', NULL, 'Con nghĩ thú vị quá! Cùng nghe tiếp nhé.', NULL, NOW() - INTERVAL '1 day', false),
    (901, 900, 'Checkpoint', 197, 'Prediction', 'Tiếng sột soạt đó là của ai?', 'Hóa ra đó là bác Gấu đến giúp Thỏ tìm đường về.', 148, 195, NULL, NULL, NULL, NULL, 'Đoạn này cho biết đó là bác Gấu.', NULL, 'Con nghĩ thú vị quá! Cùng nghe tiếp nhé.', NULL, NOW() - INTERVAL '1 day', false),
    (902, 900, 'RolePlay', 148, NULL, NULL, 'Có ai ở đó không?', 91, 108, 'Thỏ', NULL, NULL, NULL, NULL, 'Con đã thử nói giống Thỏ rồi, giỏi lắm!', NULL, NULL, NOW() - INTERVAL '1 day', false),
    (903, 900, 'PicturePrediction', 231, NULL, 'Ai đang chờ Thỏ ở cửa hang?', 'Bác Gấu dẫn Thỏ về tới cửa hang.', 197, 229, NULL, NULL, NULL, 256, NULL, NULL, NULL, 'Con chọn rồi! Mình cùng nghe tiếp xem nhé.', NOW() - INTERVAL '1 day', false),
    (904, 900, 'EventOrdering', 296, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, 'Con nhớ giỏi quá, đúng thứ tự rồi!', 'Mình cùng nghe lại mấy đoạn này rồi xếp lại nhé.', NULL, NOW() - INTERVAL '1 day', false)
ON CONFLICT ("Id") DO NOTHING;

-- Bộ tuổi 9 của truyện 902: năm tương tác neo P1..P5, chờ người duyệt và media.
INSERT INTO listening_interactions (
    "Id", "StoryVersionId", "Type", "TargetAge", "AnchorOffset", "Prompt", "SourceQuote",
    "SourceStart", "SourceEnd", "HiddenWord", "RelationsJson", "Explanation", "MatchFeedback", "CreatedAt", "IsDeleted"
)
VALUES
    (940, 902, 'FindWrongDetail', 9, 98,
     'Mai, Nam và An cùng chăm sóc khu vườn. Mai đặt chiếc ô cạnh luống hoa. Nam mang hạt giống tới.',
     'Mai, Nam và An cùng chăm sóc khu vườn. Mai đặt bình nước cạnh luống hoa. Nam mang hạt giống tới.',
     0, 96, 'chiếc ô', NULL, 'Trong truyện, Mai đặt bình nước cạnh luống hoa.', 'Con đã tìm ra chi tiết trong truyện!', NOW() - INTERVAL '1 day', false),
    (941, 902, 'RelationshipMap', 9, 201, NULL, NULL, NULL, NULL, NULL,
     '{"edges":[{"from":1,"to":0,"accepted":[0],"evidence":"Nam giúp Mai gieo hạt.","explanation":"Nam giúp Mai gieo hạt trong vườn."},{"from":2,"to":1,"accepted":[1],"evidence":"An che nắng cho Nam bằng chiếc ô.","explanation":"An dùng ô để bảo vệ Nam khỏi nắng."},{"from":0,"to":2,"accepted":[2],"evidence":"Mai tin tưởng An và nhờ bạn trông luống hoa.","explanation":"Mai tin tưởng An trông luống hoa."}]}',
     NULL, 'Con nhìn ra các mối quan hệ rồi!', NOW() - INTERVAL '1 day', false),
    (942, 902, 'StoryEditor', 9, 341, NULL,
     'Buổi sáng, ba bạn ra vườn. Mai tưới luống hoa. Nam nhặt lá khô. An đặt ô dưới gốc cây. Một con bướm bay qua. Cả ba cùng chăm sóc khu vườn.',
     201, 339, NULL, NULL, NULL, 'Con đã giữ được ý chính!', NOW() - INTERVAL '1 day', false),
    (943, 902, 'CharacterTrial', 9, 442,
     'Trời đổ mưa, Mai muốn bảo vệ luống hoa. Mai quyết định ở lại che luống hoa.',
     'Mai quyết định ở lại che luống hoa.', 387, 422, NULL, NULL, NULL,
     'Cảm ơn con đã suy nghĩ về quyết định của Mai.', NOW() - INTERVAL '1 day', false),
    (944, 902, 'WhatIf', 9, 529,
     'Nếu Mai không quay lại lấy hạt giống thì điều gì có thể xảy ra?',
     'Mai quyết định quay lại lấy giúp bạn.', 474, 511, NULL, NULL, NULL,
     'Cảm ơn con đã nghĩ về một khả năng khác.', NOW() - INTERVAL '1 day', false)
ON CONFLICT ("Id") DO NOTHING;

-- Bộ tuổi 7 của truyện 900. HotspotJson được định vị từ tranh thật sau khi media sẵn sàng.
INSERT INTO listening_interactions (
    "Id", "StoryVersionId", "Type", "TargetAge", "AnchorOffset", "Prompt", "TargetLabel",
    "HotspotJson", "AcceptedOrdersJson", "SourceQuote", "SourceStart", "SourceEnd", "CharacterName",
    "MatchFeedback", "NoMatchFeedback", "CreatedAt", "IsDeleted"
)
VALUES
    (930, 900, 'PictureSearch', 7, 44, 'Tìm Thỏ con trong tranh', 'Thỏ con', NULL, NULL,
        'Thỏ con đi lạc vào rừng.', 0, 24, NULL, 'Con tìm giỏi quá!', 'Nhìn kỹ lại nhé.', NOW() - INTERVAL '1 day', false),
    (931, 900, 'TrueFalse', 7, 148, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
        'Con nghe kỹ quá!', 'Mình nghe lại nhé.', NOW() - INTERVAL '1 day', false),
    (932, 900, 'SentenceBuilder', 7, 197, NULL, NULL, NULL, '[[1,2,3,4]]',
        'Thỏ con đi lạc vào rừng.', 0, 24, NULL, 'Con ghép giỏi quá!', 'Nghe lạ quá, mình thử lại nhé.', NOW() - INTERVAL '1 day', false),
    (933, 900, 'FollowAction', 7, 231, 'Bé giúp Thỏ nhé: dắt bác Gấu về cửa hang', NULL, NULL, NULL,
        NULL, NULL, NULL, 'Thỏ', 'Con kéo đúng chỗ rồi!', 'Bé thử lại nhé.', NOW() - INTERVAL '1 day', false),
    (934, 900, 'EventOrdering', 7, 256, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
        'Con xếp giỏi quá!', 'Mình nghe lại rồi xếp nhé.', NOW() - INTERVAL '1 day', false)
ON CONFLICT ("Id") DO NOTHING;

-- Điền từ (FillBlank) của truyện 901 (bé 6 Phúc, 9-10 tuổi): neo cuối đoạn 2 (offset 142), đã gắn scene 902
-- và có đủ audio text / hint / match / noMatch nên GET content của bé trả tương tác này.
-- Đoạn kết thúc tại offset: P1=50, P2=142, P3=270, P4=333. Câu trích [50, 93) nằm trong đoạn 2.
-- Đáp án chấp nhận ở 61_listening_interaction_options.sql (911 "khủng long", 912 "con khủng long").
INSERT INTO listening_interactions (
    "Id", "StoryVersionId", "Type", "AnchorOffset", "StorySceneId", "Kind", "Prompt", "SourceQuote", "SourceStart", "SourceEnd", "CharacterName", "HiddenWord", "Hint", "RevealOffset", "Explanation", "MatchFeedback", "NoMatchFeedback", "WaitFeedback", "CreatedAt", "IsDeleted"
)
VALUES
    (905, 901, 'FillBlank', 142, 902, NULL, NULL, 'Phúc đứng ngắm bộ xương khủng long rất lớn.', 50, 93, NULL, 'khủng long', 'Một loài vật rất to sống từ thời xa xưa.', NULL, NULL, 'Con nghe kỹ quá, đúng là khủng long rồi!', 'Mình cùng nghe lại nhé: Phúc ngắm bộ xương khủng long.', NULL, NOW() - INTERVAL '2 days', false)
ON CONFLICT ("Id") DO NOTHING;

-- Audio của tương tác 905: 19_media_assets.sql chèn sẵn 909-912 ở dạng giữ chỗ (đã xóa mềm) vì media_assets
-- nạp trước listening_interactions; khi tương tác đã có thì gắn vào 905 và bật lên (cùng cách 73_story_ratings.sql
-- gắn moderation_items). Mỗi phần chữ bé nghe một file: text (đọc nguyên câu ngắn), hint, match, noMatch.
UPDATE media_assets AS m
SET "Type" = 'ListeningAudio', "ListeningInteractionId" = 905, "AudioPartKey" = v.part,
    "Status" = 'Ready', "ValidationStatus" = 'Passed', "IsDeleted" = false
FROM (VALUES (909, 'hint'), (910, 'match'), (911, 'noMatch'), (912, 'text')) AS v(id, part)
WHERE m."Id" = v.id AND m."StoryVersionId" = 901 AND m."ListeningInteractionId" IS NULL;

-- Bộ tương tác riêng của bé 6 tuổi (TargetAge = 6) cho truyện 900 / phiên bản 900: 920-924, mỗi loại một tương tác.
-- Các dòng 900-905 ở trên là bộ cũ chưa gắn tuổi (TargetAge NULL): không còn tới trẻ, không tính vào duyệt / readiness.
-- Neo theo kế hoạch ListeningInteractionPlanner.Create(6, ...) với 6 đoạn có thoại ở đoạn 2:
--   P1 (44) Điểm dừng nghĩa đen · P2 (111) Nói theo nhân vật · P3 (160) Chạm vào nhân vật nói câu đó
--   P4 (194) Tên nhân vật và chữ cái · P5 (219) Đoán tiếp bằng tranh.
-- Chưa gắn scene (StorySceneId NULL): Phase 5 gắn sau khi truyện được duyệt.
INSERT INTO listening_interactions (
    "Id", "StoryVersionId", "Type", "TargetAge", "BlankIndex", "AnchorOffset", "Kind", "Prompt", "SourceQuote", "SourceStart", "SourceEnd", "CharacterName", "HiddenWord", "Hint", "RevealOffset", "Explanation", "MatchFeedback", "NoMatchFeedback", "WaitFeedback", "CreatedAt", "IsDeleted"
)
VALUES
    (920, 900, 'Checkpoint', 6, NULL, 44, 'Literal', 'Ai đi lạc vào rừng?', 'Thỏ con đi lạc vào rừng.', 0, 24, NULL, NULL, NULL, NULL, 'Câu đầu truyện nói Thỏ con đi lạc.', NULL, 'Bé nhìn lại tranh nhé.', NULL, NOW() - INTERVAL '1 day', false),
    (921, 900, 'RolePlay', 6, NULL, 148, NULL, NULL, 'Có ai ở đó không?', 91, 108, 'Thỏ', NULL, NULL, NULL, NULL, 'Con đã thử nói giống Thỏ rồi, giỏi lắm!', NULL, NULL, NOW() - INTERVAL '1 day', false),
    (922, 900, 'WhoSaidIt', 6, NULL, 197, NULL, NULL, 'Có ai ở đó không?', 91, 108, NULL, NULL, NULL, NULL, NULL, 'Đúng là bạn Thỏ đã hỏi rồi!', 'Mình nghe lại nhé, ai đã hỏi câu này nào?', NULL, NOW() - INTERVAL '1 day', false),
    (923, 900, 'CharacterLetter', 6, 0, 231, NULL, NULL, NULL, NULL, NULL, 'Thỏ', NULL, NULL, NULL, NULL, 'Con chọn chữ giỏi quá!', NULL, NULL, NOW() - INTERVAL '1 day', false),
    (924, 900, 'PicturePrediction', 6, NULL, 256, NULL, 'Trong rừng, theo bé, Thỏ sẽ làm gì tiếp?', 'Bác Gấu dẫn Thỏ về tới cửa hang.', 197, 229, NULL, NULL, NULL, NULL, NULL, NULL, NULL, 'Con chọn rồi! Mình cùng nghe tiếp nhé.', NOW() - INTERVAL '1 day', false)
ON CONFLICT ("Id") DO NOTHING;

-- Bộ tuổi 8 của truyện 900 (935-939): suy luận (P1), đọc luân phiên (P2), đặt tên cảnh (P3), nối nguyên nhân (P4), bong bóng suy nghĩ (P5).
-- Đúng vùng của ListeningInteractionPlanner cho truyện 6 đoạn có thoại; đã qua ListeningInteractionRules tuổi 8 (SeedDataAlignmentTests).
-- Offset: P1=44, P2=148, P3=197, P4=231, P5=256, P6=296; chưa gắn scene, Phase 5 gắn sau khi truyện được duyệt.
INSERT INTO listening_interactions (
    "Id", "StoryVersionId", "Type", "TargetAge", "AnchorOffset", "Prompt", "SourceQuote", "SourceStart", "SourceEnd",
    "CharacterName", "Explanation", "MatchFeedback", "CreatedAt", "IsDeleted"
)
VALUES
    (935, 900, 'InferenceQuestion', 8, 44, 'Vì sao Thỏ con thấy lo trong rừng?', 'Thỏ con đi lạc vào rừng. Trời bắt đầu tối.', 0, 42,
        NULL, 'Thỏ đi lạc và trời bắt đầu tối nên Thỏ lo.', 'Con suy luận giỏi quá!', NOW() - INTERVAL '1 day', false),
    (936, 900, 'AlternateReading', 8, 148, NULL, NULL, NULL, NULL,
        NULL, NULL, 'Con đọc cùng bạn hay quá!', NOW() - INTERVAL '1 day', false),
    (937, 900, 'SceneTitle', 8, 197, NULL, NULL, NULL, NULL,
        NULL, 'Cả cảnh kể bác Gấu giúp Thỏ tìm đường về.', 'Con chọn hay quá!', NOW() - INTERVAL '1 day', false),
    (938, 900, 'ThoughtBubble', 8, 256, 'Thỏ đang nghĩ gì?', 'Mẹ Thỏ ôm Thỏ vào lòng.', 231, 254,
        'Thỏ', NULL, 'Con đoán đúng rồi!', NOW() - INTERVAL '1 day', false),
    (939, 900, 'CauseEffect', 8, 231, NULL, NULL, NULL, NULL,
        NULL, NULL, 'Con nối giỏi quá!', NOW() - INTERVAL '1 day', false)
ON CONFLICT ("Id") DO NOTHING;

-- Bộ nghe tuổi 10: truyện 903, chờ người lớn duyệt và worker tạo media.
INSERT INTO listening_interactions (
    "Id", "StoryVersionId", "Type", "TargetAge", "AnchorOffset", "Prompt", "SourceQuote", "SourceStart", "SourceEnd", "Explanation", "LayoutJson", "AcceptedOrdersJson", "MatchFeedback", "NoMatchFeedback", "CreatedAt", "IsDeleted"
)
VALUES
    (945, 903, 'LogicPuzzle', 10, 187, 'Ai đến bến trước Minh?', NULL, NULL, NULL, 'Lan đến trước, sau Lan mới tới Minh nên Lan đến đầu tiên.', '{"usedFacts": [1, 2]}', NULL, 'Con suy nghĩ rất cẩn thận!', 'Con xem lại chi tiết truyện nhé.', NOW() - INTERVAL '1 day', false),
    (946, 903, 'CompareTable', 10, 468, 'Lan và Minh có đặc điểm nào?', NULL, NULL, NULL, NULL, NULL, NULL, 'Con suy nghĩ rất cẩn thận!', 'Con xem lại chi tiết truyện nhé.', NOW() - INTERVAL '1 day', false),
    (947, 903, 'ProblemPlan', 10, 331, 'Lan cần đưa giỏ qua suối và giữ giỏ khô. Chỉ có ba tấm ván và một cuộn dây. Con giúp Lan lập kế hoạch nhé.', NULL, NULL, NULL, NULL, NULL, '[[1,2,3,4],[1,3,2,4]]', 'Con suy nghĩ rất cẩn thận!', 'Con xem lại chi tiết truyện nhé.', NOW() - INTERVAL '1 day', false),
    (948, 903, 'ConsequenceChain', 10, 606, 'Sau khi Minh kéo dây, chuyện gì nối tiếp?', 'Lan đặt tấm ván xuống nước.', 468, 495, NULL, NULL, NULL, 'Con suy nghĩ rất cẩn thận!', 'Con xem lại chi tiết truyện nhé.', NOW() - INTERVAL '1 day', false),
    (949, 903, 'ParallelTracks', 10, 730, 'Lan và Minh đã cùng đưa giỏ về nhà thế nào?', NULL, NULL, NULL, NULL, '{"tracks": [{"nodeIndex": 1, "events": [{"position": 1, "sourceQuote": "Lan mặc áo đỏ.", "cardIndex": null}, {"position": 2, "sourceQuote": "", "cardIndex": 1}, {"position": 3, "sourceQuote": "Lan nhờ bác thợ kiểm tra dây.", "cardIndex": null}, {"position": 4, "sourceQuote": "", "cardIndex": 2}, {"position": 5, "sourceQuote": "Lan cảm ơn bác thợ.", "cardIndex": null}]}, {"nodeIndex": 2, "events": [{"position": 1, "sourceQuote": "Minh mặc áo xanh.", "cardIndex": null}, {"position": 2, "sourceQuote": "", "cardIndex": 3}, {"position": 3, "sourceQuote": "Minh nhờ bác thợ kiểm tra ván.", "cardIndex": null}, {"position": 4, "sourceQuote": "", "cardIndex": 4}, {"position": 5, "sourceQuote": "Minh cất dây gọn gàng.", "cardIndex": null}]}], "meetingCardIndex": 5, "crossExplanation": "Vì Lan kéo giỏ nên Minh đỡ được giỏ, hai bạn cùng mang về nhà.", "crossLinks": [{"fromRow": 1, "toRow": 2}]}', NULL, 'Con suy nghĩ rất cẩn thận!', 'Con xem lại chi tiết truyện nhé.', NOW() - INTERVAL '1 day', false)
ON CONFLICT ("Id") DO NOTHING;

-- Roadmap authoring fixtures: age-specific focus on each published Creator story.
-- One scene anchor per type is sufficient for the roadmap readiness query.
-- These prompts exercise selection/review; the existing listening fixtures above cover detailed child playback.
WITH focus AS (
    SELECT v."Id" AS version_id, spec.age, spec.type,
           ROW_NUMBER() OVER (ORDER BY v."Id", spec.age, spec.type) AS fixture_no,
           ROW_NUMBER() OVER (PARTITION BY v."Id", spec.age ORDER BY spec.type) AS anchor_no
    FROM story_versions AS v
    CROSS JOIN (VALUES
        (6, 'Checkpoint'), (7, 'PictureSearch'), (7, 'TrueFalse'),
        (8, 'InferenceQuestion')
    ) AS spec(age, type)
    WHERE v."Id" IN (16, 19, 21)
    UNION ALL
    SELECT v."Id", 9, 'StoryEditor', 100 + ROW_NUMBER() OVER (ORDER BY v."Id"), 1
    FROM story_versions AS v WHERE v."Id" IN (2000, 2001, 2002)
    UNION ALL
    SELECT v."Id", 10, spec.type,
           200 + ROW_NUMBER() OVER (ORDER BY v."Id", spec.type),
           ROW_NUMBER() OVER (PARTITION BY v."Id" ORDER BY spec.type)
    FROM story_versions AS v
    CROSS JOIN (VALUES ('LogicPuzzle'), ('CompareTable')) AS spec(type)
    WHERE v."Id" IN (2003, 2004, 2005)
)
INSERT INTO listening_interactions (
    "Id", "StoryVersionId", "Type", "TargetAge", "AnchorOffset", "StorySceneId",
    "Prompt", "CreatedAt", "IsDeleted"
)
SELECT 3000 + fixture_no, version_id, type, age, 20 + anchor_no * 10,
       version_id, 'Câu hỏi mẫu cho kỹ năng ' || type || ' ở tuổi ' || age,
       NOW() - INTERVAL '4 days', false
FROM focus
ON CONFLICT ("Id") DO NOTHING;

-- Additional ready examples bring the public age-7 roadmap to five stories,
-- satisfying the evidence threshold instead of showing the sparse-data warning.
INSERT INTO listening_interactions (
    "Id", "StoryVersionId", "Type", "TargetAge", "AnchorOffset",
    "StorySceneId", "Prompt", "CreatedAt", "IsDeleted"
)
SELECT 3500 + ROW_NUMBER() OVER (ORDER BY v."Id"), v."Id",
       'TrueFalse', 7, 30, v."Id",
       'Điều vừa đọc là đúng hay sai?', NOW() - INTERVAL '4 days', false
FROM story_versions AS v
WHERE v."Id" IN (25, 26)
ON CONFLICT ("Id") DO NOTHING;
