using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.SystemSettings;

public static class SystemSettingKeys
{
    public const string ModerationClaimTimeoutHours = "Moderation_ClaimTimeoutHours";
    public const string ModerationReviewViewHours = "Moderation_ReviewViewHours";
    public const string ModerationResubmissionPriorityHours = "Moderation_ResubmissionPriorityHours";
    public const string ModerationSlaGrayZoneHours = "Moderation_SlaGrayZoneHours";
    public const string ModerationSlaContentReportHours = "Moderation_SlaContentReportHours";
    public const string ModerationSlaDefaultHours = "Moderation_SlaDefaultHours";
    public const string MinorRevisionDeadlineDays = "MinorRevision_DeadlineDays";
    public const string MinorRevisionReminderDaysBefore = "MinorRevision_ReminderDaysBefore";
    public const string AiFixMaxAttemptsPerFinding = "AiFix_MaxAttemptsPerFinding";
    public const string AiFixMaxImageRegenerationsPerFinding = "AiFix_MaxImageRegenerationsPerFinding";
    public const string AiFixExecutionBudgetSeconds = "AiFix_ExecutionBudgetSeconds";
    public const string EventAppealWindowHours = "Event_AppealWindowHours";
    public const string RoadmapMinStoriesPerSkill = "Roadmap_MinStoriesPerSkill";
    public const string RoadmapMaxCategories = "Roadmap_MaxCategories";
    public const string AiRetryMaxConsecutiveSystemFailures = "AiRetry_MaxConsecutiveSystemFailures";
    public const string AiRetryCooldownMinutes = "AiRetry_CooldownMinutes";
    public const string AiRetryMaxArtifactRetries = "AiRetry_MaxArtifactRetries";
    public const string AiRetryRefundGraceDays = "AiRetry_RefundGraceDays";
    public const string StoryTrashRetentionDays = "Story_TrashRetentionDays";
    public const string StoryMaxConcurrentAiStories = "Story_MaxConcurrentAiStories";
    public const string StoryOutlineSectionEditLimit = "Story_OutlineSectionEditLimit";
    public const string SubscriptionRenewalReminderDaysBefore = "Subscription_RenewalReminderDaysBefore";
    public const string TaleEnabled = "Tale_Enabled";
    public const string TaleMemoryTurns = "Tale_MemoryTurns";
}

/// <param name="Code">Mã role trong <see cref="RoleCodes"/>.</param>
/// <param name="Name">Tên hiển thị, nói rõ nhóm người trong role đó.</param>
public sealed record AffectedRole(string Code, string Name);

/// <param name="Example">Câu ví dụ, "{0}" được thay bằng giá trị đang áp dụng.</param>
/// <param name="ZeroExample">Câu dùng thay Example khi giá trị là 0 (0 = tắt).</param>
/// <param name="HasOwnPage">Có API và phần hiển thị riêng (như Trợ lý kể chuyện) nên không trả trong danh sách cấu hình chung.</param>
public sealed record SystemSettingDefinition(
    string Key, string Group, string Name, string Unit, string Description, string UsedFor, string Example,
    IReadOnlyList<AffectedRole> AffectedRoles, int Default, int Min, int Max, string? ZeroExample = null,
    bool HasOwnPage = false)
{
    public string DescribeWith(int value) =>
        $"{Description} {(value == 0 && ZeroExample is not null ? ZeroExample : string.Format(Example, value))}";
}

/// <summary>24 cấu hình vận hành Admin sửa được. Thêm khóa ở đây thì SystemSettingSeeder tự thêm vào DB lúc khởi động.</summary>
public static class SystemSettingCatalog
{
    public const string ModerationGroup = "Moderation";
    public const string MinorRevisionGroup = "MinorRevision";
    public const string AiFixGroup = "AiFix";
    public const string EventGroup = "Event";
    public const string RoadmapGroup = "Roadmap";
    public const string AiRetryGroup = "AiRetry";
    public const string StoryGroup = "Story";
    public const string SubscriptionGroup = "Subscription";
    public const string TaleGroup = "Tale";

    public static readonly IReadOnlyDictionary<string, string> GroupLabels = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ModerationGroup] = "Hàng đợi kiểm duyệt",
        [MinorRevisionGroup] = "Sửa lỗi nhẹ",
        [AiFixGroup] = "AI gợi ý sửa",
        [EventGroup] = "Sự kiện",
        [RoadmapGroup] = "Lộ trình mẫu",
        [AiRetryGroup] = "Thử lại AI",
        [StoryGroup] = "Truyện",
        [SubscriptionGroup] = "Gói dịch vụ",
        [TaleGroup] = "Trợ lý kể chuyện",
    };

    private static readonly AffectedRole Moderator = new(RoleCodes.Moderator, "Kiểm duyệt viên");
    private static readonly AffectedRole Creator = new(RoleCodes.ContentCreator, "Nhà sáng tạo");
    private static readonly AffectedRole Parent = new(RoleCodes.User, "Phụ huynh");
    private static readonly AffectedRole SharingParent = new(RoleCodes.User, "Phụ huynh đăng truyện");
    private static readonly AffectedRole ReportingParent = new(RoleCodes.User, "Phụ huynh gửi báo cáo");

    public static readonly IReadOnlyList<SystemSettingDefinition> All =
    [
        new(SystemSettingKeys.ModerationClaimTimeoutHours, ModerationGroup, "Thời gian giữ mục đã nhận", "giờ",
            "Kiểm duyệt viên nhận một mục mà chưa quyết định trong thời gian này thì mục tự trả về hàng đợi.",
            "Nhận và xử lý mục trong hàng đợi kiểm duyệt",
            "Hiện tại: giữ được {0} giờ kể từ lúc nhận. Đổi số này áp dụng cả cho mục đang được giữ.",
            [Moderator], 2, 1, 24),
        new(SystemSettingKeys.ModerationReviewViewHours, ModerationGroup, "Quyền xem để rà soát", "giờ",
            "Thời gian được đọc nội dung đã công khai sau khi bấm \"Xem để rà soát\".",
            "Rà soát nội dung đã công khai",
            "Hiện tại: xem được {0} giờ, sau đó phải bấm lại.",
            [Moderator], 2, 1, 24),
        new(SystemSettingKeys.ModerationResubmissionPriorityHours, ModerationGroup, "Khung ưu tiên bài gửi lại", "giờ",
            "Truyện gửi lại được dành riêng cho kiểm duyệt viên đã yêu cầu sửa, quá thời gian này thì mọi người đều nhận được. Đặt 0 để tắt.",
            "Giao truyện gửi lại cho đúng người đã yêu cầu sửa",
            "Hiện tại: dành riêng {0} giờ kể từ lúc gửi lại.",
            [Moderator, Creator, SharingParent], 24, 0, 168, "Hiện tại: đang tắt, ai cũng nhận được truyện gửi lại."),
        new(SystemSettingKeys.ModerationSlaGrayZoneHours, ModerationGroup, "Hạn xử lý truyện vùng xám", "giờ",
            "Quá hạn này mà chưa xử lý thì kiểm duyệt viên nhận cảnh báo.",
            "Duyệt truyện vùng xám đúng hạn",
            "Hiện tại: {0} giờ, tính cho mục mới.",
            [Moderator, Creator, Parent], 24, 1, 720),
        new(SystemSettingKeys.ModerationSlaContentReportHours, ModerationGroup, "Hạn xử lý báo cáo nội dung", "giờ",
            "Quá hạn này mà chưa xử lý thì kiểm duyệt viên nhận cảnh báo.",
            "Xử lý báo cáo nội dung đúng hạn",
            "Hiện tại: {0} giờ, tính cho mục mới.",
            [Moderator, ReportingParent], 48, 1, 720),
        new(SystemSettingKeys.ModerationSlaDefaultHours, ModerationGroup, "Hạn xử lý các loại mục khác", "giờ",
            "Áp dụng cho truyện công khai, lộ trình, đánh giá và yêu cầu gỡ. Quá hạn thì kiểm duyệt viên nhận cảnh báo.",
            "Duyệt truyện công khai, lộ trình, đánh giá và yêu cầu gỡ đúng hạn",
            "Hiện tại: {0} giờ, tính cho mục mới.",
            [Moderator, Creator, SharingParent], 72, 1, 720),

        new(SystemSettingKeys.MinorRevisionDeadlineDays, MinorRevisionGroup, "Hạn sửa lỗi nhẹ", "ngày",
            "Thời gian tác giả được sửa truyện công khai bị báo cáo lỗi nhẹ. Quá hạn thì truyện bị gỡ khỏi thư viện.",
            "Sửa truyện công khai bị báo cáo lỗi nhẹ",
            "Hiện tại: có {0} ngày để sửa, tính cho quyết định mới.",
            [Creator, SharingParent], 14, 1, 90),
        new(SystemSettingKeys.MinorRevisionReminderDaysBefore, MinorRevisionGroup, "Nhắc trước hạn sửa", "ngày",
            "Gửi thông báo cho tác giả trước hạn sửa. Phải nhỏ hơn hạn sửa lỗi nhẹ. Đặt 0 để không nhắc.",
            "Nhắc tác giả sắp hết hạn sửa",
            "Hiện tại: nhắc khi còn {0} ngày.",
            [Creator, SharingParent], 3, 0, 89, "Hiện tại: đang tắt, không gửi thông báo nhắc."),

        new(SystemSettingKeys.AiFixMaxAttemptsPerFinding, AiFixGroup, "Số lượt AI gợi ý cho mỗi lỗi", "lượt",
            "Số lần nhà sáng tạo được xin AI gợi ý cách sửa một lỗi kiểm duyệt viên đã nêu.",
            "Dùng AI gợi ý cách sửa lỗi kiểm duyệt viên nêu",
            "Hiện tại: tối đa {0} lượt cho mỗi lỗi, tính cả lượt đã dùng.",
            [Creator], 3, 1, 10),
        new(SystemSettingKeys.AiFixMaxImageRegenerationsPerFinding, AiFixGroup, "Số lần tạo lại ảnh cho mỗi lỗi ảnh", "lần",
            "Số lần tác giả được tạo lại một ảnh bị kiểm duyệt viên nêu lỗi. Không trừ vào giới hạn tạo lại của gói.",
            "Tạo lại ảnh bị kiểm duyệt viên nêu lỗi",
            "Hiện tại: tối đa {0} lần cho mỗi lỗi ảnh, tính cả lần đã dùng.",
            [Creator, SharingParent], 2, 1, 5),
        new(SystemSettingKeys.AiFixExecutionBudgetSeconds, AiFixGroup, "Thời gian chờ AI gợi ý", "giây",
            "Quá thời gian này mà AI chưa trả lời thì báo AI chưa sẵn sàng và không tính lượt.",
            "Chờ AI trả gợi ý sửa",
            "Hiện tại: chờ tối đa {0} giây.",
            [Creator], 60, 10, 120),

        new(SystemSettingKeys.EventAppealWindowHours, EventGroup, "Hạn khiếu nại sự kiện", "giờ",
            "Thời gian được gửi khiếu nại sau khi có kết quả. Giải thưởng mở nhận sau thời gian này.",
            "Khiếu nại kết quả sự kiện",
            "Hiện tại: {0} giờ, tính cho sự kiện tạo hoặc nhân bản từ lúc này. Sự kiện đã có giữ hạn cũ.",
            [Parent, Creator, Moderator], Event.DefaultAppealWindowHours, 1, 168),

        new(SystemSettingKeys.RoadmapMinStoriesPerSkill, RoadmapGroup, "Số truyện tối thiểu cho mỗi kỹ năng", "truyện",
            "Kỹ năng có ít truyện hơn số này thì hiện cảnh báo dữ liệu đánh giá ít. Vẫn gửi duyệt được.",
            "Kiểm tra lộ trình trước khi gửi duyệt",
            "Hiện tại: cảnh báo khi dưới {0} truyện.",
            [Moderator], 5, 1, 20),
        new(SystemSettingKeys.RoadmapMaxCategories, RoadmapGroup, "Số chủ đề tối đa mỗi lộ trình", "chủ đề",
            "Số chủ đề được chọn cho một lộ trình mẫu.",
            "Chọn chủ đề khi soạn lộ trình",
            "Hiện tại: chọn tối đa {0} chủ đề. Lộ trình đã lưu chỉ bị kiểm lại khi lưu lần sau.",
            [Moderator], 5, 1, 10),

        new(SystemSettingKeys.AiRetryMaxConsecutiveSystemFailures, AiRetryGroup, "Số lỗi hệ thống liên tiếp để tạm khóa", "lần",
            "AI lỗi liên tiếp đủ số lần này, không do người dùng, thì tạm khóa nút thử lại của truyện.",
            "Thử lại khi AI tạo truyện bị lỗi",
            "Hiện tại: tạm khóa sau {0} lần lỗi liên tiếp.",
            [Parent, Creator], 5, 1, 20),
        new(SystemSettingKeys.AiRetryCooldownMinutes, AiRetryGroup, "Thời gian tạm khóa thử lại", "phút",
            "Thời gian phải chờ trước khi thử lại. Cũng là khoảng thời gian dùng để đếm số lần thử lại học liệu và sửa độ dễ đọc.",
            "Chờ hết tạm khóa để thử lại",
            "Hiện tại: chờ {0} phút.",
            [Parent, Creator], 60, 1, 1440),
        new(SystemSettingKeys.AiRetryMaxArtifactRetries, AiRetryGroup, "Số lần thử lại học liệu và sửa độ dễ đọc", "lần",
            "Số lần thử lại từ vựng, câu hỏi hoặc sửa độ dễ đọc của một truyện trong một khoảng tạm khóa.",
            "Thử lại phần học liệu hoặc sửa độ dễ đọc",
            "Hiện tại: tối đa {0} lần trong thời gian tạm khóa.",
            [Parent, Creator], 5, 1, 20),
        new(SystemSettingKeys.AiRetryRefundGraceDays, AiRetryGroup, "Thời gian dùng thêm của lượt trả lại", "ngày",
            "Lượt AI được trả lại vì lỗi không do người dùng mà lượt gốc đã hết hạn thì dùng thêm được thời gian này.",
            "Hoàn lượt AI khi lỗi không do người dùng",
            "Hiện tại: dùng thêm {0} ngày, tính cho lượt trả lại mới.",
            [Parent, Creator], 7, 1, 30),

        new(SystemSettingKeys.StoryTrashRetentionDays, StoryGroup, "Thời gian giữ truyện trong thùng rác", "ngày",
            "Truyện chuyển vào thùng rác được khôi phục trong thời gian này. Quá hạn thì không khôi phục được nữa, bản nháp của nhà sáng tạo bị xóa vĩnh viễn.",
            "Khôi phục truyện đã chuyển vào thùng rác",
            "Hiện tại: giữ {0} ngày, tính cho truyện chuyển vào từ lúc này. Truyện đang ở thùng rác giữ hạn cũ.",
            [Parent, Creator], 15, 7, 90),
        new(SystemSettingKeys.StoryMaxConcurrentAiStories, StoryGroup, "Số truyện AI làm cùng lúc", "truyện",
            "Số truyện AI một tài khoản được làm cùng lúc, tính cả truyện đang chờ người dùng duyệt. Tăng số này làm tăng chi phí AI cùng thời điểm.",
            "Bắt đầu tạo truyện bằng AI",
            "Hiện tại: tối đa {0} truyện. Giảm số này không dừng truyện đang làm.",
            [Parent, Creator], 2, 1, 5),
        new(SystemSettingKeys.StoryOutlineSectionEditLimit, StoryGroup, "Số lần nhờ AI sửa dàn ý", "lần",
            "Số lần mỗi truyện được nhờ AI sửa một phần dàn ý (Mở đầu, Diễn biến hoặc Kết thúc). Chỉ tính khi AI làm đúng lời dặn. Tăng số này làm tăng chi phí AI.",
            "Nhờ AI sửa từng phần dàn ý",
            "Hiện tại: tối đa {0} lần mỗi truyện, tách riêng với số lần viết lại cả dàn ý.",
            [Parent, Creator], 5, 1, 20),

        new(SystemSettingKeys.SubscriptionRenewalReminderDaysBefore, SubscriptionGroup, "Nhắc gia hạn trước khi hết gói", "ngày",
            "Gửi thông báo cho người dùng trước khi gói tháng hết hạn. Mỗi chu kỳ chỉ nhắc một lần. Đặt 0 để không nhắc.",
            "Nhắc gia hạn gói tháng",
            "Hiện tại: nhắc khi gói còn {0} ngày.",
            [Parent, Creator], 3, 0, 14, "Hiện tại: đang tắt, không gửi thông báo nhắc."),

        new(SystemSettingKeys.TaleEnabled, TaleGroup, "Trợ lý kể chuyện", "(1 = bật, 0 = tắt)",
            "Cho bé hỏi trợ lý kể chuyện trong lúc nghe truyện. Chỉ có tác dụng khi cấu hình deploy đã mở và phụ huynh cho phép.",
            "Bé hỏi trợ lý kể chuyện",
            "Hiện tại: đang bật ({0}).",
            [Parent], 1, 0, 1, "Hiện tại: đang tắt, bé vẫn nghe truyện bình thường.", HasOwnPage: true),
        // Max bằng StorytellingSessionMemory.MaxTurnsPerSession và con số ghi trong lời xin phép phụ huynh: tăng Max thì phải xin phép lại.
        new(SystemSettingKeys.TaleMemoryTurns, TaleGroup, "Số lượt Tale nhớ", "lượt",
            "Số lượt hỏi–đáp gần nhất Tale nhớ để hiểu câu hỏi nối tiếp như \"bạn ấy đi đâu?\". Không giới hạn số câu bé được hỏi. Nhớ nhiều hơn có thể làm Tale đáp chậm hơn một chút.",
            "Tale hiểu câu hỏi nối tiếp của bé",
            "Hiện tại: nhớ {0} lượt gần nhất. Đổi số này có tác dụng từ câu hỏi kế tiếp.",
            [Parent], 6, 1, 10),
    ];

    public static SystemSettingDefinition? Find(string key) => All.FirstOrDefault(x => x.Key == key);

    public static SystemSettingDefinition Get(string key) =>
        Find(key) ?? throw new KeyNotFoundException($"System setting '{key}' is not in the catalog.");
}
