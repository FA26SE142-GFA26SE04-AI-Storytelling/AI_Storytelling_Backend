using System.Text.Json;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AccessControl.Services;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.CreatorPayouts.Services;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ParentIncome;

public sealed class ParentIncomeAdminService(
    IUnitOfWork uow, IAuditLogWriter audit, INotificationService notifications, IAccessPolicy? accessPolicy = null,
    IRealtimeActivityPublisher? activityPublisher = null, TimeProvider? clock = null) : IParentIncomeAdminService
{
    private const string ApplicationLabel = "Đơn nhận thu nhập của phụ huynh";
    private static readonly string[] AdminRoles = [nameof(UserRole.Administrator)];
    private readonly IAccessPolicy _access = accessPolicy ?? AccessPolicy.Default(uow);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    public async Task<PagedResult<AdminParentIncomeApplicationDto>> ListAsync(
        ParentIncomeApplicationStatus? status, int pageIndex, int pageSize, CancellationToken cancellationToken = default)
    {
        pageIndex = Math.Max(pageIndex, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);
        // Đơn chờ cũ nhất lên trước để xử lý theo thứ tự nộp; các trạng thái khác mới nhất trước.
        var (items, totalCount) = await uow.Repository<ParentIncomeApplication>().GetPagedAsync(
            pageIndex, pageSize,
            filter: x => status == null || x.Status == status,
            orderBy: status == ParentIncomeApplicationStatus.Pending
                ? source => source.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id)
                : source => source.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id),
            includeProperties: "Applicant,ReviewedBy",
            cancellationToken: cancellationToken);

        var userIds = items.Select(x => x.ApplicantUserId).Distinct().ToList();
        var windows = (await uow.Repository<ParentIncomeWindow>().FindAsync(
            x => userIds.Contains(x.UserId), cancellationToken: cancellationToken)).ToLookup(x => x.UserId);
        var now = Now;
        return new PagedResult<AdminParentIncomeApplicationDto>(
            items.Select(x => Map(x, x.Applicant, x.ReviewedBy, windows[x.ApplicantUserId], now, null, null)).ToList(),
            totalCount, pageIndex, pageSize);
    }

    public async Task<AdminParentIncomeApplicationDto> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        var application = await uow.Repository<ParentIncomeApplication>().FirstOrDefaultAsync(
            x => x.Id == id, "Applicant,ReviewedBy", cancellationToken) ?? throw new NotFoundException(ApplicationLabel, id);
        var userId = application.ApplicantUserId;
        var windows = await uow.Repository<ParentIncomeWindow>().FindAsync(x => x.UserId == userId, cancellationToken: cancellationToken);
        var published = (await uow.Repository<Story>().FindAsync(ParentIncomeState.PublishedBy(userId), cancellationToken: cancellationToken))
            .OrderByDescending(x => x.PublishedAt).ThenByDescending(x => x.Id)
            .Select(x => new ParentIncomeStoryDto(x.Id, x.Title ?? string.Empty)).ToList();
        var removed = await uow.Repository<Story>().CountAsync(
            x => x.AuthorUserId == userId && x.Scope == StoryScope.Creator && x.ArchivedAt != null
                 && x.ArchivedReason != ArchivedReason.SupervisorPreference, cancellationToken);
        return Map(application, application.Applicant, application.ReviewedBy, windows, Now, published, removed);
    }

    public async Task<AdminParentIncomeApplicationDto> ApproveAsync(int adminId, int id, CancellationToken cancellationToken = default)
    {
        await RequireAdminAsync(adminId, cancellationToken);
        var found = await FindAsync(id, cancellationToken);
        await InLockAsync(found.ApplicantUserId, lockPeriodClose: true, async now =>
        {
            var application = await RequirePendingAsync(id, cancellationToken);
            var parent = await uow.Repository<UserAccount>().GetByIdAsync(application.ApplicantUserId, cancellationToken);
            if (!CommunityAuthorAccess.IsActiveAuthor(parent, now) || parent.Role != UserRole.User)
                throw new ConflictException("Tài khoản phụ huynh không còn hoạt động.");
            await ParentIncomeState.EnsurePenNameAsync(uow, parent.Id, application.PenName, cancellationToken);

            Decide(application, ParentIncomeApplicationStatus.Approved, adminId, null, now);
            parent.CommunityPenName = application.PenName;
            parent.UpdatedAt = now;
            uow.Repository<UserAccount>().Update(parent);
            // Khoảng chuyển tiếp dừng đúng lúc khoảng mới bắt đầu nên không mất lượt và không tính hai lần.
            await CloseWindowsAsync(parent.Id, adminId, reason: null, now, cancellationToken);
            await OpenWindowAsync(parent.Id, adminId, now, cancellationToken);
        }, cancellationToken);

        await AfterDecisionAsync(adminId, found, "ParentIncomeApproved", ParentIncomeApplicationStatus.Approved,
            NotificationType.ParentIncomeApproved, "parent_income_application_approved", null, cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<AdminParentIncomeApplicationDto> RejectAsync(
        int adminId, int id, string? reason, CancellationToken cancellationToken = default)
    {
        await RequireAdminAsync(adminId, cancellationToken);
        var note = RequireReason(reason, "Cần ghi lý do từ chối.", "Lý do từ chối tối đa 500 ký tự.");
        var found = await FindAsync(id, cancellationToken);
        await InLockAsync(found.ApplicantUserId, lockPeriodClose: false, async now =>
            Decide(await RequirePendingAsync(id, cancellationToken), ParentIncomeApplicationStatus.Rejected, adminId, note, now), cancellationToken);

        await AfterDecisionAsync(adminId, found, "ParentIncomeRejected", ParentIncomeApplicationStatus.Rejected,
            NotificationType.ParentIncomeRejected, "parent_income_application_rejected", note, cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<AdminParentIncomeApplicationDto> SuspendAsync(
        int adminId, int userId, string? reason, CancellationToken cancellationToken = default)
    {
        await RequireAdminAsync(adminId, cancellationToken);
        var note = RequireReason(reason, "Cần ghi lý do tạm dừng.", "Lý do tạm dừng tối đa 500 ký tự.");
        var applicationId = await LatestApplicationIdAsync(userId, cancellationToken);
        await InLockAsync(userId, lockPeriodClose: true, async now =>
        {
            if (await CloseWindowsAsync(userId, adminId, note, now, cancellationToken) == 0)
                throw new ConflictException("Tài khoản này hiện không nhận thu nhập.");
        }, cancellationToken);

        await AfterIncomeChangeAsync(adminId, userId, "ParentIncomeSuspended", NotificationType.ParentIncomeSuspended, note, cancellationToken);
        return await GetAsync(applicationId, cancellationToken);
    }

    public async Task<AdminParentIncomeApplicationDto> ResumeAsync(int adminId, int userId, CancellationToken cancellationToken = default)
    {
        await RequireAdminAsync(adminId, cancellationToken);
        var applicationId = await LatestApplicationIdAsync(userId, cancellationToken);
        await InLockAsync(userId, lockPeriodClose: true, async now =>
        {
            var windows = await uow.Repository<ParentIncomeWindow>().FindAsync(x => x.UserId == userId, cancellationToken: cancellationToken);
            // Chỉ mở lại cho người đã từng được duyệt; người chưa duyệt phải qua đơn.
            if (ParentIncomeState.Of(windows, now).Status != ParentIncomeState.Suspended)
                throw new ConflictException("Tài khoản này không bị tạm dừng nhận thu nhập.");
            var parent = await uow.Repository<UserAccount>().GetByIdAsync(userId, cancellationToken);
            if (!CommunityAuthorAccess.IsActiveAuthor(parent, now) || parent.Role != UserRole.User)
                throw new ConflictException("Tài khoản phụ huynh không còn hoạt động.");
            await OpenWindowAsync(userId, adminId, now, cancellationToken);
        }, cancellationToken);

        await AfterIncomeChangeAsync(adminId, userId, "ParentIncomeResumed", NotificationType.ParentIncomeResumed, null, cancellationToken);
        return await GetAsync(applicationId, cancellationToken);
    }

    /// <summary>
    /// Khóa rồi mới đọc lại và lấy giờ, để hai Admin hoặc lúc chốt kỳ không dùng dữ liệu cũ. Khóa chốt kỳ luôn lấy trước khóa tài khoản,
    /// cùng thứ tự với xóa tài khoản; nó cũng giữ cho hai đơn cùng bút danh không được duyệt song song.
    /// </summary>
    private async Task InLockAsync(int userId, bool lockPeriodClose, Func<DateTime, Task> work, CancellationToken cancellationToken)
    {
        await uow.BeginTransactionAsync(cancellationToken);
        try
        {
            if (lockPeriodClose)
                await uow.AcquireTransactionLockAsync(CreatorPayoutService.PeriodCloseLockId, cancellationToken);
            await uow.AcquireTransactionLockAsync(userId, cancellationToken);
            uow.DiscardTrackedChanges();
            await work(Now);
            await uow.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await uow.RollbackTransactionAsync(CancellationToken.None);
            uow.DiscardTrackedChanges();
            throw;
        }
    }

    private Task<UserAccount> RequireAdminAsync(int adminId, CancellationToken cancellationToken) =>
        _access.EnsureAsync(adminId, Permissions.Admin.CreatorApplicationReview,
            deniedMessage: "Chỉ quản trị viên đang hoạt động mới xử lý được đơn nhận thu nhập.", cancellationToken: cancellationToken);

    private async Task<ParentIncomeApplication> FindAsync(int id, CancellationToken cancellationToken) =>
        await uow.Repository<ParentIncomeApplication>().GetByIdAsync(id, cancellationToken) ?? throw new NotFoundException(ApplicationLabel, id);

    private async Task<ParentIncomeApplication> RequirePendingAsync(int id, CancellationToken cancellationToken)
    {
        var application = await FindAsync(id, cancellationToken);
        return application.Status == ParentIncomeApplicationStatus.Pending
            ? application : throw new ConflictException("Đơn này đã được xử lý.");
    }

    private async Task<int> LatestApplicationIdAsync(int userId, CancellationToken cancellationToken) =>
        (await uow.Repository<ParentIncomeApplication>().FindAsync(x => x.ApplicantUserId == userId, cancellationToken: cancellationToken))
        .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).FirstOrDefault()?.Id
        ?? throw new NotFoundException("Tài khoản này chưa có đơn nhận thu nhập.");

    private void Decide(ParentIncomeApplication application, ParentIncomeApplicationStatus status, int adminId, string? reason, DateTime now)
    {
        application.Status = status;
        application.RejectionReason = reason;
        application.ReviewedByUserId = adminId;
        application.ReviewedAt = now;
        application.UpdatedAt = now;
        uow.Repository<ParentIncomeApplication>().Update(application);
    }

    private Task OpenWindowAsync(int userId, int adminId, DateTime now, CancellationToken cancellationToken) =>
        uow.Repository<ParentIncomeWindow>().AddAsync(new ParentIncomeWindow
        {
            UserId = userId, Kind = ParentIncomeWindowKind.Approved, StartsAt = now, OpenedByUserId = adminId, CreatedAt = now
        }, cancellationToken);

    /// <returns>Số khoảng đang tính tiền vừa được đóng.</returns>
    private async Task<int> CloseWindowsAsync(int userId, int adminId, string? reason, DateTime now, CancellationToken cancellationToken)
    {
        var open = (await uow.Repository<ParentIncomeWindow>().FindAsync(x => x.UserId == userId, cancellationToken: cancellationToken))
            .Where(x => x.Covers(now)).ToList();
        foreach (var window in open)
        {
            window.EndsAt = now;
            window.EndReason = reason;
            window.ClosedByUserId = adminId;
            window.UpdatedAt = now;
            uow.Repository<ParentIncomeWindow>().Update(window);
        }

        // Lưu trước khi mở khoảng mới: unique index chỉ cho một khoảng chưa có hạn.
        if (open.Count > 0) await uow.SaveChangesAsync(cancellationToken);
        return open.Count;
    }

    private static string RequireReason(string? reason, string missing, string tooLong)
    {
        var note = reason?.Trim() ?? string.Empty;
        if (note.Length == 0) throw new BadRequestException(missing);
        return note.Length <= 500 ? note : throw new BadRequestException(tooLong);
    }

    private async Task AfterDecisionAsync(
        int adminId, ParentIncomeApplication application, string action, ParentIncomeApplicationStatus status, NotificationType type,
        string activity, string? reason, CancellationToken cancellationToken)
    {
        await audit.LogAsync(adminId, action, nameof(ParentIncomeApplication), application.Id,
            new { status = nameof(ParentIncomeApplicationStatus.Pending) },
            new { status = status.ToString(), applicantUserId = application.ApplicantUserId, penName = application.PenName, reason },
            cancellationToken);
        await notifications.CreateAsync(application.ApplicantUserId, type,
            JsonSerializer.Serialize(new { applicationId = application.Id, reason }), cancellationToken);
        if (activityPublisher != null)
            await activityPublisher.PublishToRolesAsync(AdminRoles,
                new RealtimeActivityEvent(RealtimeTopics.AdminTodo, activity, application.Id, null, null, adminId), cancellationToken);
    }

    private async Task AfterIncomeChangeAsync(
        int adminId, int userId, string action, NotificationType type, string? reason, CancellationToken cancellationToken)
    {
        await audit.LogAsync(adminId, action, nameof(UserAccount), userId, null, new { reason }, cancellationToken);
        await notifications.CreateAsync(userId, type, JsonSerializer.Serialize(new { reason }), cancellationToken);
    }

    private static AdminParentIncomeApplicationDto Map(
        ParentIncomeApplication application, UserAccount? applicant, UserAccount? reviewer, IEnumerable<ParentIncomeWindow> windows,
        DateTime now, IReadOnlyList<ParentIncomeStoryDto>? publishedStories, int? removedForViolationCount)
    {
        var income = ParentIncomeState.Of(windows, now);
        return new AdminParentIncomeApplicationDto(
            application.Id, application.ApplicantUserId, applicant?.Username ?? string.Empty, applicant?.FullName ?? string.Empty,
            applicant?.Email ?? string.Empty, applicant?.Status.ToString() ?? string.Empty, application.PenName, application.Introduction,
            application.Status.ToString(), application.CreatedAt, application.ReviewedAt,
            reviewer == null ? null : string.IsNullOrWhiteSpace(reviewer.FullName) ? reviewer.Username : reviewer.FullName,
            application.RejectionReason, income.Status, income.Since, income.SuspendedReason, publishedStories, removedForViolationCount);
    }
}
