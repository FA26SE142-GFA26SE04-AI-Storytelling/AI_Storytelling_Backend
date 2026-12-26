using System.Linq.Expressions;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ParentIncome;

/// <summary>Trạng thái nhận tiền suy ra từ các khoảng thời gian, dùng chung cho phía phụ huynh và phía Admin.</summary>
internal static class ParentIncomeState
{
    public const string None = "None";
    public const string Pending = "Pending";
    public const string Rejected = "Rejected";
    public const string Approved = "Approved";
    public const string Suspended = "Suspended";
    public const string Active = "Active";
    public const string Transition = "Transition";

    /// <summary>
    /// Đang có khoảng được duyệt: Active. Từng được duyệt mà không còn khoảng nào: Suspended. Chưa từng được duyệt: Transition
    /// khi còn hạn chuyển tiếp, ngược lại None.
    /// </summary>
    public static (string Status, DateTime? Since, string? SuspendedReason) Of(IEnumerable<ParentIncomeWindow> windows, DateTime now)
    {
        var all = windows.ToList();
        var approved = all.Where(x => x.Kind == ParentIncomeWindowKind.Approved).OrderBy(x => x.StartsAt).ThenBy(x => x.Id).ToList();
        if (approved.LastOrDefault(x => x.Covers(now)) is { } open) return (Active, open.StartsAt, null);
        if (approved.Count > 0) return (Suspended, null, approved[^1].EndReason);
        var transition = all.FirstOrDefault(x => x.Covers(now));
        return transition == null ? (None, null, null) : (Transition, transition.StartsAt, null);
    }

    /// <summary>Bản chia sẻ đang ở thư viện, cùng định nghĩa với thống kê thu nhập.</summary>
    public static Expression<Func<Story, bool>> PublishedBy(int userId) =>
        x => x.AuthorUserId == userId && x.Scope == StoryScope.Creator && x.IsPublished && x.ArchivedAt == null
             && x.Status != StoryStatus.Rejected;

    /// <summary>Kiểm cả khi nộp lẫn khi duyệt: giữa hai lúc có thể có bé mới hoặc phụ huynh khác vừa nhận bút danh đó.</summary>
    public static async Task EnsurePenNameAsync(IUnitOfWork uow, int userId, string penName, CancellationToken cancellationToken)
    {
        var nicknames = (await uow.Repository<ChildProfile>().FindAsync(
            x => x.OwnerUserId == userId && !x.IsDeleted, cancellationToken: cancellationToken)).Select(x => x.Nickname).ToList();
        PenNameRules.EnsureAllowed(penName, nicknames);

        // So trong bộ nhớ: không phải database nào cũng hạ được chữ hoa có dấu tiếng Việt.
        var others = await uow.Repository<UserAccount>().FindAsync(
            x => x.CommunityPenName != null && x.Id != userId, cancellationToken: cancellationToken);
        if (others.Any(x => PenNameRules.SameName(x.CommunityPenName!, penName)))
            throw new ConflictException(PenNameRules.TakenMessage, PenNameRules.TakenCode);
    }
}
