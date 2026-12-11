using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>Dữ liệu mặc định của 7 huy hiệu, khớp seed trong migration AddBadgeDefinitions.</summary>
public sealed record BadgeDefault(
    string Code, string Name, string Description, string HowToEarn,
    BadgeCriteriaType CriteriaType, int Threshold, int DisplayOrder);

/// <summary>Mã của các huy hiệu có sẵn. Danh mục thật nằm ở bảng badge_definitions do Moderator quản lý.</summary>
public static class BadgeCatalog
{
    public const string FirstStory = "FIRST_STORY_COMPLETED";
    public const string Bookworm = "BOOKWORM";
    public const string Streak3 = "STREAK_3_DAYS";
    public const string Streak7 = "STREAK_7_DAYS";
    public const string QuizChampion = "QUIZ_CHAMPION";
    public const string WordCollector50 = "WORD_COLLECTOR_50";
    public const string RoadmapFinisher = "ROADMAP_FINISHER";

    public static readonly IReadOnlyList<BadgeDefault> Defaults = new List<BadgeDefault>
    {
        new(FirstStory, "Truyện đầu tiên", "Bé đã đọc xong truyện đầu tiên!", "Đọc xong 1 truyện nhé!", BadgeCriteriaType.StoriesCompleted, 1, 1),
        new(Bookworm, "Mọt sách", "Bé đã đọc xong 5 truyện khác nhau!", "Đọc xong 5 truyện khác nhau nhé!", BadgeCriteriaType.StoriesCompleted, 5, 2),
        new(Streak3, "Đọc 3 ngày liền", "Bé đã đọc truyện 3 ngày liên tiếp!", "Đọc truyện 3 ngày liên tiếp nhé!", BadgeCriteriaType.StreakDays, 3, 3),
        new(Streak7, "Đọc 7 ngày liền", "Bé đã đọc truyện 7 ngày liên tiếp!", "Đọc truyện 7 ngày liên tiếp nhé!", BadgeCriteriaType.StreakDays, 7, 4),
        new(QuizChampion, "Nhà vô địch câu hỏi", "Bé trả lời khớp hết các câu hỏi của một truyện!", "Trả lời đúng hết câu hỏi của một truyện nhé!", BadgeCriteriaType.QuizPerfectRun, 1, 5),
        new(WordCollector50, "Nhà sưu tầm từ", "Bé đã lưu 50 từ vào Sổ tay!", "Lưu 50 từ vào Sổ tay nhé!", BadgeCriteriaType.WordsCollected, 50, 6),
        new(RoadmapFinisher, "Về đích lộ trình", "Bé đã đọc hết các truyện bố mẹ chọn!", "Đọc hết các truyện bố mẹ chọn nhé!", BadgeCriteriaType.RoadmapFinished, 1, 7)
    };
}
