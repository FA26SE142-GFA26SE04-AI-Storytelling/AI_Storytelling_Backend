using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StoryPlatform.Infrastructure.Migrations
{
    /// <summary>
    /// Ngừng tính năng phụ huynh chia sẻ truyện: chỉ đổi dữ liệu, không đổi schema. Bản chia sẻ là truyện Scope Creator của tài
    /// khoản User. Chạy lại không đổi thêm gì.
    /// </summary>
    public partial class RemoveParentCommunitySharing : Migration
    {
        // Phiên bản trước, yêu cầu sau: câu đầu dựa vào trạng thái còn mở của yêu cầu.
        // UnpublishedAt là mốc để đếm lượt đọc trước khi gỡ, nên không ghi đè mốc của truyện đã rời thư viện từ trước.
        public const string TakeDownSql = """
            UPDATE story_version_moderation_states v SET "ReviewStatus" = 'None', "ReviewSubmittedAt" = NULL
            FROM moderation_items m
            JOIN stories s ON s."Id" = m."StoryId"
            JOIN user_accounts u ON u."Id" = s."AuthorUserId"
            WHERE v."StoryVersionId" = m."StoryVersionId" AND v."ReviewStatus" = 'Pending'
              AND m."ItemType" = 'PublicStoryReview' AND m."Status" IN ('Pending', 'Claimed')
              AND s."Scope" = 'Creator' AND u."Role" = 'User';

            UPDATE moderation_items m SET
                "WithdrawnAt" = CASE WHEN m."Status" = 'Pending' THEN NOW() ELSE m."WithdrawnAt" END,
                "DecidedAt" = CASE WHEN m."Status" = 'Claimed' THEN NOW() ELSE m."DecidedAt" END,
                "Status" = CASE WHEN m."Status" = 'Pending' THEN 'Withdrawn' ELSE 'Closed' END,
                "ClosedReason" = 'parent_community_removed',
                "RowVersion" = m."RowVersion" + 1,
                "UpdatedAt" = NOW()
            FROM stories s
            JOIN user_accounts u ON u."Id" = s."AuthorUserId"
            WHERE s."Id" = m."StoryId" AND m."ItemType" IN ('PublicStoryReview', 'PublicStoryRemoval')
              AND m."Status" IN ('Pending', 'Claimed') AND s."Scope" = 'Creator' AND u."Role" = 'User';

            UPDATE stories s SET
                "UnpublishedAt" = CASE WHEN s."IsPublished" THEN NOW() ELSE s."UnpublishedAt" END,
                "IsPublished" = FALSE,
                "ChildVisibleAt" = NULL,
                "UpdatedAt" = NOW()
            FROM user_accounts u
            WHERE u."Id" = s."AuthorUserId" AND s."Scope" = 'Creator' AND u."Role" = 'User'
              AND (s."IsPublished" OR s."ChildVisibleAt" IS NOT NULL);

            UPDATE subscription_plans SET "IsActive" = FALSE, "UpdatedAt" = NOW()
            WHERE "PlanType" = 'AddOn' AND "Audience" = 'User' AND "SubmitCredits" > 0 AND "IsActive";

            UPDATE parent_income_windows SET "EndsAt" = GREATEST(NOW(), "StartsAt"), "UpdatedAt" = NOW()
            WHERE "EndsAt" IS NULL OR ("EndsAt" > NOW() AND "EndsAt" > "StartsAt");

            UPDATE parent_income_applications SET "IsDeleted" = TRUE, "UpdatedAt" = NOW()
            WHERE "Status" = 'Pending' AND NOT "IsDeleted";
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(TakeDownSql);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Không tự đăng lại truyện đã gỡ: truyện phải qua duyệt của người trước khi tới trẻ.
        }
    }
}
