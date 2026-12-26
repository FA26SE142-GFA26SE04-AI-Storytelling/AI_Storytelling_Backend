using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AccessControl.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ParentIncome;

public sealed class ParentIncomeService(
    IUnitOfWork uow, IAccessPolicy? accessPolicy = null, IRealtimeActivityPublisher? activityPublisher = null,
    TimeProvider? clock = null) : IParentIncomeService
{
    /// <summary>Đổi nội dung điều khoản thì đổi mã này; phụ huynh phải đọc lại trước khi nộp.</summary>
    public const string CurrentTermsVersion = "2026-12";

    private const string PublishedStoryRequired = "published_story_required";
    private static readonly string[] AdminRoles = [nameof(UserRole.Administrator)];
    private readonly IAccessPolicy _access = accessPolicy ?? AccessPolicy.Default(uow);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<ParentIncomeEnrollmentDto> GetMineAsync(int userId, CancellationToken cancellationToken = default) =>
        await BuildAsync(await RequireParentAsync(userId, cancellationToken), cancellationToken);

    public async Task<ParentIncomeEnrollmentDto> SubmitAsync(
        int userId, SubmitParentIncomeRequest request, CancellationToken cancellationToken = default)
    {
        await RequireParentAsync(userId, cancellationToken);
        var introduction = request.Introduction?.Trim() ?? string.Empty;
        if (introduction.Length is < 20 or > 1000)
            throw new BadRequestException("Giới thiệu bản thân từ 20 đến 1000 ký tự.");
        if (!request.RightsConfirmed)
            throw new BadRequestException("Bạn cần xác nhận có quyền chia sẻ truyện, tranh và giọng đọc.");
        if (!request.TermsAccepted)
            throw new BadRequestException("Bạn cần đồng ý điều khoản nhận thu nhập.");
        if (request.TermsVersion != CurrentTermsVersion)
            throw new BadRequestException("Điều khoản vừa thay đổi. Hãy tải lại trang và đọc bản mới.");
        var penName = PenNameRules.Normalize(request.PenName);

        ParentIncomeApplication application;
        ParentIncomeEnrollmentDto result;
        await uow.BeginTransactionAsync(cancellationToken);
        try
        {
            // Bấm gửi hai lần cùng lúc: chỉ một đơn chờ (unique index chặn thêm ở database).
            await uow.AcquireTransactionLockAsync(userId, cancellationToken);
            uow.DiscardTrackedChanges();
            var parent = await RequireParentAsync(userId, cancellationToken);
            var current = await BuildAsync(parent, cancellationToken);
            if (current.Status is not (ParentIncomeState.None or ParentIncomeState.Rejected))
                throw new ConflictException("Bạn chưa thể nộp đơn lúc này.", "INCOME_APPLICATION_NOT_ALLOWED");
            if (!current.CanApply)
                throw new ConflictException("Bạn cần có ít nhất 1 truyện đang ở thư viện cộng đồng.", "INCOME_PUBLISHED_STORY_REQUIRED");
            await ParentIncomeState.EnsurePenNameAsync(uow, userId, penName, cancellationToken);

            var now = _clock.GetUtcNow().UtcDateTime;
            application = new ParentIncomeApplication
            {
                ApplicantUserId = userId, PenName = penName, Introduction = introduction,
                TermsVersion = CurrentTermsVersion, TermsAcceptedAt = now, CreatedAt = now
            };
            await uow.Repository<ParentIncomeApplication>().AddAsync(application, cancellationToken);
            await uow.SaveChangesAsync(cancellationToken);
            result = await BuildAsync(parent, cancellationToken);
            await uow.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await uow.RollbackTransactionAsync(CancellationToken.None);
            uow.DiscardTrackedChanges();
            throw;
        }

        if (activityPublisher != null)
            await activityPublisher.PublishToRolesAsync(
                AdminRoles,
                new RealtimeActivityEvent(RealtimeTopics.AdminTodo, "parent_income_application_submitted", application.Id, null, null, userId),
                cancellationToken);
        return result;
    }

    private async Task<UserAccount> RequireParentAsync(int userId, CancellationToken cancellationToken)
    {
        const string denied = "Chỉ tài khoản phụ huynh đang hoạt động mới đăng ký nhận thu nhập được.";
        var user = await _access.EnsureAsync(
            userId, Permissions.Parent.CommunityPublish, deniedMessage: denied, cancellationToken: cancellationToken);
        return user.Role == UserRole.User ? user : throw new ForbiddenException(denied);
    }

    private async Task<ParentIncomeEnrollmentDto> BuildAsync(UserAccount parent, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var latest = (await uow.Repository<ParentIncomeApplication>().FindAsync(
                x => x.ApplicantUserId == parent.Id, cancellationToken: cancellationToken))
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).FirstOrDefault();
        var windows = await uow.Repository<ParentIncomeWindow>().FindAsync(x => x.UserId == parent.Id, cancellationToken: cancellationToken);
        var income = ParentIncomeState.Of(windows, now);
        var status = latest?.Status switch
        {
            null => ParentIncomeState.None,
            ParentIncomeApplicationStatus.Approved => income.Status == ParentIncomeState.Active
                ? ParentIncomeState.Approved : ParentIncomeState.Suspended,
            _ => latest.Status.ToString()
        };
        var mayApply = status is ParentIncomeState.None or ParentIncomeState.Rejected;
        var hasStory = mayApply && await uow.Repository<Story>().ExistsAsync(ParentIncomeState.PublishedBy(parent.Id), cancellationToken);
        return new ParentIncomeEnrollmentDto(
            status, mayApply && hasStory, mayApply && !hasStory ? PublishedStoryRequired : null, parent.CommunityPenName,
            windows.Where(x => x.Kind == ParentIncomeWindowKind.Transition && x.Covers(now)).Max(x => x.EndsAt),
            status == ParentIncomeState.Approved ? income.Since : null,
            status == ParentIncomeState.Suspended ? income.SuspendedReason : null,
            CurrentTermsVersion,
            windows.Count > 0 || await HasMoneyRecordsAsync(parent.Id, cancellationToken),
            latest == null ? null : new ParentIncomeLatestApplicationDto(latest.Id, latest.PenName, latest.Introduction,
                latest.Status.ToString(), latest.CreatedAt, latest.ReviewedAt, latest.RejectionReason));
    }

    private async Task<bool> HasMoneyRecordsAsync(int userId, CancellationToken cancellationToken) =>
        await uow.Repository<CreatorPayoutAccount>().ExistsAsync(x => x.CreatorUserId == userId, cancellationToken)
        || (await uow.Repository<CreatorBalanceEntry>().FindAsync(x => x.CreatorUserId == userId, cancellationToken: cancellationToken))
            .Sum(x => x.AmountVnd) != 0;
}
