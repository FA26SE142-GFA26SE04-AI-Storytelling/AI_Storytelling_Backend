namespace StoryPlatform.Application.Features.ReadingSessions.DTOs;

public static class TaleStates
{
    public const string Running = "Running";
    public const string PausedByAdmin = "PausedByAdmin";
    /// <summary>Cấu hình deploy chưa mở; Admin không bật được.</summary>
    public const string NotDeployed = "NotDeployed";
}

/// <summary>Nhóm lý do cố định. Không trả lý do gốc của AI kiểm tra vì trong đó có thể có câu của truyện.</summary>
public static class TaleUnansweredReasons
{
    public const string NotReachedYet = "NotReachedYet";
    public const string NotInStory = "NotInStory";
    public const string AiFailed = "AiFailed";
    public const string Rejected = "Rejected";
    public const string Other = "Other";

    public static readonly IReadOnlyList<string> All = [NotReachedYet, NotInStory, AiFailed, Rejected, Other];
}

/// <param name="Enabled">Công tắc của Admin, chưa tính cấu hình deploy.</param>
/// <param name="Version">Phiên bản đang dùng, gửi lại khi đổi công tắc.</param>
/// <param name="LastChange">Lần đổi gần nhất; null khi chưa ai đổi.</param>
/// <param name="MedianReplyMs">Trung vị thời gian đáp của các lượt nói; null khi chưa có lượt nào.</param>
/// <param name="Unanswered">Số lượt chưa đáp được theo <see cref="TaleUnansweredReasons"/>, chỉ gồm nhóm có lượt.</param>
public sealed record TaleOperationsDto(
    string State, bool Enabled, int Version, TaleSwitchChangeDto? LastChange,
    string Period, int Turns, int Answered, int? MedianReplyMs, IReadOnlyList<TaleUnansweredDto> Unanswered);

public sealed record TaleSwitchChangeDto(string? ChangedByName, DateTime ChangedAt, string? Reason);

public sealed record TaleUnansweredDto(string Reason, int Count);
