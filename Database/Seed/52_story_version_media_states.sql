-- 52. story_version_media_states: one row per seeded content version.
INSERT INTO story_version_media_states (
    "StoryVersionId", "MediaPackageRevision", "ConfirmedMediaPackageRevision", "MediaConfirmedByUserId", "MediaConfirmedAt"
)
VALUES
    (1, 0, NULL, NULL, NULL),
    (2, 0, NULL, NULL, NULL),
    (3, 0, NULL, NULL, NULL),
    (4, 0, NULL, NULL, NULL),
    (5, 0, NULL, NULL, NULL),
    (6, 0, NULL, NULL, NULL),
    (7, 0, NULL, NULL, NULL),
    (8, 0, NULL, NULL, NULL),
    (9, 0, NULL, NULL, NULL),
    (10, 0, NULL, NULL, NULL),
    (11, 0, NULL, NULL, NULL),
    (12, 0, NULL, NULL, NULL),
    (13, 0, NULL, NULL, NULL),
    (14, 0, NULL, NULL, NULL),
    (15, 0, NULL, NULL, NULL),
    (16, 0, NULL, NULL, NULL),
    (17, 0, NULL, NULL, NULL),
    (18, 0, NULL, NULL, NULL),
    (19, 0, NULL, NULL, NULL),
    (20, 0, NULL, NULL, NULL),
    (21, 0, NULL, NULL, NULL),
    (22, 0, NULL, NULL, NULL),
    (23, 0, NULL, NULL, NULL),
    (24, 0, NULL, NULL, NULL),
    (900, 0, NULL, NULL, NULL),
    (901, 0, NULL, NULL, NULL),
    (902, 0, NULL, NULL, NULL)
ON CONFLICT ("StoryVersionId") DO NOTHING;

INSERT INTO story_version_media_states (
    "StoryVersionId", "MediaPackageRevision", "ConfirmedMediaPackageRevision", "MediaConfirmedByUserId", "MediaConfirmedAt"
)
VALUES
    (25, 0, NULL, NULL, NULL),
    (26, 0, NULL, NULL, NULL)
ON CONFLICT ("StoryVersionId") DO NOTHING;

-- Bộ nghe tuổi 10: truyện 903, chờ người lớn duyệt và worker tạo media.
INSERT INTO story_version_media_states (
    "StoryVersionId", "MediaPackageRevision", "ConfirmedMediaPackageRevision", "MediaConfirmedByUserId", "MediaConfirmedAt"
)
VALUES
    (903, 0, NULL, NULL, NULL)
ON CONFLICT ("StoryVersionId") DO NOTHING;

-- Truyện mẫu lộ trình 2000–2005 (bản sao của 902/903 trong 13_story_versions.sql): mỗi phiên bản cần một dòng trạng thái.
INSERT INTO story_version_media_states (
    "StoryVersionId", "MediaPackageRevision", "ConfirmedMediaPackageRevision", "MediaConfirmedByUserId", "MediaConfirmedAt"
)
VALUES
    (2000, 0, NULL, NULL, NULL),
    (2001, 0, NULL, NULL, NULL),
    (2002, 0, NULL, NULL, NULL),
    (2003, 0, NULL, NULL, NULL),
    (2004, 0, NULL, NULL, NULL),
    (2005, 0, NULL, NULL, NULL)
ON CONFLICT ("StoryVersionId") DO NOTHING;
