namespace StoryPlatform.Domain.Entities;

/// <summary>
/// Cấu hình chung của gói và hạn mức (Luồng 5, 5a), một dòng duy nhất Id = 1.
/// Giá trị khởi tạo là cấu hình mặc định: <c>new PlanSettings()</c> dùng khi DB chưa có dòng.
/// </summary>
public class PlanSettings : BaseEntity
{
    public const int SingletonId = 1;
    public const int DefaultValidReadsPerStoryPerChildPerDay = 3;
    public const int DefaultValidReadsPerChildPerDay = 10;
    public const int DefaultValidReadsPerFamilyPerMonth = 200;
    public const int DefaultPartnerWindowDays = 90;
    public const int DefaultPartnerMinPublishedStories = 10;
    public const int DefaultPartnerMinCompletionPercent = 60;
    public const int DefaultPartnerMinValidReads = 600;
    public const int DefaultPartnerMaxViolationRemovals = 0;

    public int ReadingFundPercent { get; set; } = 30;
    public int CreativeFundPercent { get; set; } = 10;
    /// <summary>Tỷ lệ quỹ Creator (%) của gói bổ sung phụ huynh có lượt đọc; độc lập với hai tỷ lệ gói tháng.</summary>
    public int AddOnFundPercent { get; set; } = 30;
    /// <summary>Số dư tối thiểu để Creator được chi (VND); 0 = không có mức tối thiểu, mọi số dư lớn hơn 0 đều được chi.</summary>
    public long MinimumPayoutVnd { get; set; } = 200_000;
    /// <summary>Ngày trong tháng (giờ Việt Nam, 1-28) chốt kỳ thu nhập Creator của tháng trước và cộng vào số dư.</summary>
    public int CreatorPeriodCloseDay { get; set; } = 8;

    /// <summary>Số ngày tạm giữ chi trả sau khi đổi thông tin nhận tiền. Giá trị 0 tắt tạm giữ.</summary>
    public int PayoutAccountChangeHoldDays { get; set; } = 3;

    public int CreatorMonthlyAiCredits { get; set; } = 2;
    public int CreatorMonthlySubmitCredits { get; set; } = 5;
    /// <summary>Hạn mức hằng tháng của Creator đối tác.</summary>
    public int PartnerMonthlyAiCredits { get; set; } = 6;
    public int PartnerMonthlySubmitCredits { get; set; } = 10;
    public const int DefaultParentMonthlySubmitCredits = 2;
    /// <summary>Không còn dùng từ khi bỏ tính năng phụ huynh chia sẻ truyện; giữ cột để phiên bản cũ còn chạy được lúc triển khai.</summary>
    public int ParentMonthlySubmitCredits { get; set; } = DefaultParentMonthlySubmitCredits;

    public int PartnerWindowDays { get; set; } = DefaultPartnerWindowDays;
    public int PartnerMinPublishedStories { get; set; } = DefaultPartnerMinPublishedStories;
    public int PartnerMinCompletionPercent { get; set; } = DefaultPartnerMinCompletionPercent;
    public int PartnerMinValidReads { get; set; } = DefaultPartnerMinValidReads;
    public int PartnerMaxViolationRemovals { get; set; } = DefaultPartnerMaxViolationRemovals;

    public int MinimumReadSeconds { get; set; } = 60;
    public int ValidReadsPerStoryPerChildPerDay { get; set; } = DefaultValidReadsPerStoryPerChildPerDay;
    public int ValidReadsPerChildPerDay { get; set; } = DefaultValidReadsPerChildPerDay;
    public int ValidReadsPerFamilyPerMonth { get; set; } = DefaultValidReadsPerFamilyPerMonth;
    public int TrialAiCredits { get; set; } = 1;

    public int FreeMaxChildProfiles { get; set; } = 1;
    /// <summary>Số truyện thư viện công khai mới mỗi tuần; null = không giới hạn.</summary>
    public int? FreeWeeklyNewLibraryStories { get; set; } = 7;
    public bool FreeCanCopyRoadmapTemplates { get; set; }
    /// <summary>Chỉ lưu, chưa chặn (để sau Defense 1.1).</summary>
    public int? FreeReadAloudPerMonth { get; set; } = 5;
    public int FreeWritingAssistPerDay { get; set; } = 5;

    public int CreatorWritingAssistPerDay { get; set; } = 20;
    public int PartnerWritingAssistPerDay { get; set; } = 40;

    // Số lần sinh lại miễn phí trong một truyện (không trừ thêm lượt).
    public int OutlineRegenerationLimit { get; set; } = 3;
    /// <summary>Chỉ lưu: chưa có chức năng sinh lại toàn bộ nội dung.</summary>
    public int ContentRegenerationLimit { get; set; } = 2;
    public int ImageRegenerationLimit { get; set; } = 3;
    public int AudioRegenerationLimit { get; set; } = 2;
    public const int DefaultLearningRegenerationLimit = 3;
    /// <summary>Số lần sinh lại mỗi phần học liệu (từ vựng, câu hỏi, từng loại tương tác nghe theo tuổi).</summary>
    public int LearningRegenerationLimit { get; set; } = DefaultLearningRegenerationLimit;

    public const int DefaultAiTokenBudgetPerCredit = 250_000;
    public const int DefaultAiCreditRefundMaxUsedPercent = 30;

    /// <summary>
    /// Ngân sách token (input + output) của một lượt tạo truyện AI. Mọi lần gọi LLM của truyện, kể cả lần lỗi, trừ vào đây;
    /// hết ngân sách thì không được thử lại miễn phí. Ghi vào lượt lúc giữ lượt nên đổi giá trị không ảnh hưởng lượt đang giữ.
    /// </summary>
    public int AiTokenBudgetPerCredit { get; set; } = DefaultAiTokenBudgetPerCredit;

    /// <summary>
    /// Không còn dùng: việc trả lượt khi bỏ truyện nay theo nguồn lỗi của bước AI gần nhất. Giữ cột để không xoá dữ liệu.
    /// </summary>
    public int AiCreditRefundMaxUsedPercent { get; set; } = DefaultAiCreditRefundMaxUsedPercent;

    /// <summary>
    /// Đơn giá (VND) cho 1 triệu token vào của mô hình AI. 0 là chưa nhập giá. Chi phí được chụp vào từng lần gọi AI lúc ghi,
    /// nên đổi giá không làm đổi chi phí đã ghi.
    /// </summary>
    public decimal AiInputPricePerMillionTokensVnd { get; set; }

    /// <summary>Đơn giá (VND) cho 1 triệu token ra của mô hình AI. 0 là chưa nhập giá.</summary>
    public decimal AiOutputPricePerMillionTokensVnd { get; set; }

    /// <summary>Đơn giá (VND) cho 1 triệu token ảnh do mô hình vẽ ra. 0 là chưa nhập giá.</summary>
    public decimal AiImageOutputPricePerMillionTokensVnd { get; set; }

    /// <summary>Đơn giá (VND) cho 1 triệu token âm thanh do mô hình đọc ra. 0 là chưa nhập giá.</summary>
    public decimal AiSpeechOutputPricePerMillionTokensVnd { get; set; }

    /// <summary>Đơn giá (VND) cho 1 phút nghe lại giọng đọc để lấy mốc từng chữ. 0 là chưa nhập giá.</summary>
    public decimal AiSpeechToTextPricePerMinuteVnd { get; set; }
}
