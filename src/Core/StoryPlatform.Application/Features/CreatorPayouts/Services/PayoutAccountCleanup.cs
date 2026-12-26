using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.CreatorPayouts.Services;

/// <summary>Số dư và thông tin nhận tiền khi chủ tài khoản xóa tài khoản.</summary>
public interface IPayoutAccountCleanup
{
    Task<long> GetUnpaidBalanceAsync(int userId, CancellationToken ct = default);

    /// <summary>
    /// Khóa chốt kỳ rồi khóa tài khoản, và bỏ dữ liệu đã đọc trước khóa. Nơi gọi phải đang mở transaction và phải đọc lại dữ
    /// liệu của mình sau lệnh này.
    /// </summary>
    Task LockAsync(int userId, CancellationToken ct = default);

    /// <summary>Xóa thông tin ngân hàng và hồ sơ nhận thu nhập; sổ số dư giữ nguyên để đối soát.</summary>
    /// <param name="expectedForfeitVnd">Số dư chủ tài khoản đã thấy khi đồng ý bỏ; phải đúng bằng số dư hiện tại.</param>
    Task CleanUpAsync(int userId, bool forfeitBalance, long? expectedForfeitVnd, CancellationToken ct = default);
}

public sealed class PayoutAccountCleanup(IUnitOfWork uow, IAuditLogWriter audit) : IPayoutAccountCleanup
{
    public const string BalanceChangedCode = "FORFEIT_BALANCE_CHANGED";

    public async Task<long> GetUnpaidBalanceAsync(int userId, CancellationToken ct = default) =>
        (await uow.Repository<CreatorBalanceEntry>().FindAsync(x => x.CreatorUserId == userId, cancellationToken: ct)).Sum(x => x.AmountVnd);

    public async Task LockAsync(int userId, CancellationToken ct = default)
    {
        // Chốt kỳ cộng tiền mà không khóa từng tài khoản; nó không lấy thêm khóa nào nên đứng đầu là an toàn.
        await uow.AcquireTransactionLockAsync(CreatorPayoutService.PeriodCloseLockId, ct);
        await uow.AcquireTransactionLockAsync(userId, ct);
        uow.DiscardTrackedChanges();
    }

    public async Task CleanUpAsync(int userId, bool forfeitBalance, long? expectedForfeitVnd, CancellationToken ct = default)
    {
        var balance = await GetUnpaidBalanceAsync(userId, ct);
        if (balance > 0 && !forfeitBalance)
            throw new BadRequestException("Bạn còn số dư thu nhập chưa nhận. Hãy xác nhận bỏ số dư này để tiếp tục.");
        if (balance > 0 && expectedForfeitVnd != balance)
            throw new ConflictException("Số dư thu nhập của bạn vừa thay đổi. Hãy xem lại số dư rồi xác nhận.", BalanceChangedCode);

        foreach (var account in await uow.Repository<CreatorPayoutAccount>().FindAsync(x => x.CreatorUserId == userId, cancellationToken: ct))
            uow.Repository<CreatorPayoutAccount>().Delete(account);
        await ClearIncomeProfileAsync(userId, DateTime.UtcNow, ct);
        await uow.SaveChangesAsync(ct);
        if (balance > 0)
            await audit.LogAsync(userId, "PayoutBalanceForfeited", nameof(UserAccount), userId, null, new { forfeitedVnd = balance }, ct);
    }

    /// <summary>Xóa bút danh và lời giới thiệu từ thời phụ huynh chia sẻ truyện; giữ mốc được tính tiền để đếm lại kỳ cũ cho đúng.</summary>
    private async Task ClearIncomeProfileAsync(int userId, DateTime now, CancellationToken ct)
    {
        foreach (var window in await uow.Repository<ParentIncomeWindow>().FindAsync(
                     x => x.UserId == userId && (x.EndsAt == null || x.EndsAt > now), cancellationToken: ct))
        {
            window.EndsAt = now;
            window.UpdatedAt = now;
            uow.Repository<ParentIncomeWindow>().Update(window);
        }

        foreach (var application in await uow.Repository<ParentIncomeApplication>().FindAsync(x => x.ApplicantUserId == userId, cancellationToken: ct))
        {
            application.PenName = string.Empty;
            application.Introduction = string.Empty;
            application.IsDeleted |= application.Status == ParentIncomeApplicationStatus.Pending;
            application.UpdatedAt = now;
            uow.Repository<ParentIncomeApplication>().Update(application);
        }

        if (await uow.Repository<UserAccount>().GetByIdAsync(userId, ct) is { CommunityPenName: not null } parent)
        {
            parent.CommunityPenName = null;
            uow.Repository<UserAccount>().Update(parent);
        }
    }
}
