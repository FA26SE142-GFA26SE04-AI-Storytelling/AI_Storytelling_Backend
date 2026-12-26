using StoryPlatform.Domain.Enums;
using System.ComponentModel.DataAnnotations;

namespace StoryPlatform.Application.Features.CreatorPayouts.DTOs;

/// <summary>Số dư, thông tin nhận tiền và lịch sử của một Creator (Luồng 5, 5h).</summary>
public class CreatorPayoutOverviewDto
{
    public int CreatorUserId { get; set; }
    public string Username { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    /// <summary>Số dư hiện tại (VND, trước thuế) = tổng các bút toán.</summary>
    public long BalanceVnd { get; set; }
    /// <summary>Số dư tối thiểu để được chi, do Admin đặt; 0 = không có mức tối thiểu. Dưới mức này cộng dồn sang kỳ sau.</summary>
    public long MinimumPayoutVnd { get; set; }
    /// <summary>Ngày trong tháng (giờ Việt Nam) chốt kỳ tháng trước và cộng thu nhập vào số dư, do Admin đặt.</summary>
    public int PeriodCloseDay { get; set; }
    public int AccountChangeHoldDays { get; set; }
    public bool HasPayoutAccount { get; set; }
    /// <summary>Lời nhắc nhập thông tin nhận tiền khi Creator chưa nhập; null khi đã có.</summary>
    public string? Reminder { get; set; }
    public CreatorPayoutAccountDto? PayoutAccount { get; set; }
    /// <summary>Các lần chi, mới nhất trước.</summary>
    public List<CreatorPayoutDto> Payouts { get; set; } = [];
    /// <summary>Thu nhập các kỳ đã chốt, mới nhất trước.</summary>
    public List<CreatorPeriodEarningEntryDto> Earnings { get; set; } = [];
}

public class CreatorPayoutAccountDto
{
    public string BankName { get; set; } = string.Empty;
    public string AccountNumber { get; set; } = string.Empty;
    public string AccountHolderName { get; set; } = string.Empty;
    public DateTime UpdatedAt { get; set; }
    public DateTime? HoldUntil { get; set; }
}

public class CreatorPayoutDto
{
    public int PayoutId { get; set; }
    public int CreatorUserId { get; set; }
    /// <summary>Số tiền đã chi (số dương).</summary>
    public long AmountVnd { get; set; }
    public string BankTransactionCode { get; set; } = string.Empty;
    public DateTime TransferredOn { get; set; }
    public string BankName { get; set; } = string.Empty;
    public string AccountNumber { get; set; } = string.Empty;
    public string AccountHolderName { get; set; } = string.Empty;
    public DateTime RecordedAt { get; set; }
    /// <summary>Paid hoặc Cancelled.</summary>
    public string Status { get; set; } = string.Empty;
    public DateTime? CancelledAt { get; set; }
    public string? CancelReason { get; set; }
}

public class CreatorPeriodEarningEntryDto
{
    public DateTime PeriodMonth { get; set; }
    public DateTime PeriodStart { get; set; }
    /// <summary>Ngày cuối kỳ (tính cả ngày này).</summary>
    public DateTime PeriodEnd { get; set; }
    public int ValidReads { get; set; }
    public long AmountVnd { get; set; }
    public DateTime CreditedAt { get; set; }
}

/// <summary>Kết quả Admin bấm Chốt kỳ ngay.</summary>
public class CreatorEarningPeriodDto
{
    public int Id { get; set; }
    public DateTime PeriodStart { get; set; }
    /// <summary>Ngày cuối kỳ (tính cả ngày này).</summary>
    public DateTime PeriodEnd { get; set; }
    public long CreatorFundVnd { get; set; }
    public int TotalValidReads { get; set; }
    public long DistributedVnd { get; set; }
    /// <summary>Số Creator được cộng thu nhập trong kỳ.</summary>
    public int CreditedCreators { get; set; }
    public DateTime ClosedAt { get; set; }
}

/// <summary>Một dòng trong danh sách chi của Admin.</summary>
public class CreatorPayoutDueDto
{
    public int CreatorUserId { get; set; }
    public string Username { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    /// <summary>"ContentCreator" hoặc "User" (phụ huynh từng chia sẻ truyện).</summary>
    public string AccountRole { get; set; } = nameof(UserRole.ContentCreator);
    public long BalanceVnd { get; set; }
    /// <summary>False: Creator chưa nhập thông tin nhận tiền; vẫn liệt kê để Admin theo dõi nhưng chưa chi được.</summary>
    public bool HasPayoutAccount { get; set; }
    public string? BankName { get; set; }
    public string? AccountNumber { get; set; }
    public string? AccountHolderName { get; set; }
    public DateTime? HoldUntil { get; set; }
}

public class UpdateCreatorPayoutAccountRequestDto
{
    [Required(ErrorMessage = "Cần nhập tên ngân hàng.")]
    [StringLength(100, MinimumLength = 2, ErrorMessage = "Tên ngân hàng từ 2 đến 100 ký tự.")]
    public string BankName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Cần nhập số tài khoản.")]
    [RegularExpression(@"^\s*\d[\d ]{4,28}\d\s*$", ErrorMessage = "Số tài khoản chỉ gồm chữ số (6 đến 20 số).")]
    public string AccountNumber { get; set; } = string.Empty;

    [Required(ErrorMessage = "Cần nhập tên chủ tài khoản.")]
    [StringLength(100, MinimumLength = 2, ErrorMessage = "Tên chủ tài khoản từ 2 đến 100 ký tự.")]
    public string AccountHolderName { get; set; } = string.Empty;
}

public class MarkCreatorPayoutPaidRequestDto
{
    /// <summary>Số tiền Admin đã chuyển; phải bằng đúng số dư hiện tại của Creator.</summary>
    [Range(1, long.MaxValue, ErrorMessage = "Số tiền chi phải lớn hơn 0.")]
    public long AmountVnd { get; set; }

    [Required(ErrorMessage = "Cần nhập mã giao dịch ngân hàng.")]
    [StringLength(100, ErrorMessage = "Mã giao dịch tối đa 100 ký tự.")]
    public string BankTransactionCode { get; set; } = string.Empty;

    /// <summary>Ngày chuyển khoản (theo ngày Việt Nam); không được sau hôm nay.</summary>
    [Required(ErrorMessage = "Cần nhập ngày chuyển khoản.")]
    public DateTime? TransferredOn { get; set; }

    /// <summary>Tên ngân hàng Admin đã thấy khi chuyển khoản.</summary>
    [Required(ErrorMessage = "Cần gửi tên ngân hàng đã dùng để chuyển khoản.")]
    [StringLength(100, ErrorMessage = "Tên ngân hàng tối đa 100 ký tự.")]
    public string ExpectedBankName { get; set; } = string.Empty;

    /// <summary>Số tài khoản Admin đã thấy khi chuyển khoản.</summary>
    [Required(ErrorMessage = "Cần gửi số tài khoản đã dùng để chuyển khoản.")]
    [StringLength(30, ErrorMessage = "Số tài khoản tối đa 30 ký tự.")]
    public string ExpectedAccountNumber { get; set; } = string.Empty;

    /// <summary>Tên chủ tài khoản Admin đã thấy khi chuyển khoản.</summary>
    [Required(ErrorMessage = "Cần gửi tên chủ tài khoản đã dùng để chuyển khoản.")]
    [StringLength(100, ErrorMessage = "Tên chủ tài khoản tối đa 100 ký tự.")]
    public string ExpectedAccountHolderName { get; set; } = string.Empty;
}

public class CancelCreatorPayoutRequestDto
{
    [Required(ErrorMessage = "Cần ghi lý do huỷ lần chi.")]
    [StringLength(500, ErrorMessage = "Lý do huỷ tối đa 500 ký tự.")]
    public string Reason { get; set; } = string.Empty;
}
