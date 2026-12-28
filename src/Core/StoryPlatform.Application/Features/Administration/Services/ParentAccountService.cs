using System.Text.Json;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AccessControl.Services;
using StoryPlatform.Application.Features.Administration.DTOs;
using StoryPlatform.Application.Features.Administration.Interfaces;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.PlanBenefits.DTOs;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Administration.Services;

public class ParentAccountService(
    IUnitOfWork unitOfWork,
    IAuditLogWriter auditLogWriter,
    IPlanBenefitService planBenefitService,
    IPlanUsageService planUsageService,
    ITokenQuotaService tokenQuotaService,
    IAccessPolicy? accessPolicy = null) : IParentAccountService
{
    private const string LockedAction = "ParentAccountLocked";
    private readonly IAccessPolicy _accessPolicy = accessPolicy ?? AccessPolicy.Default(unitOfWork);

    public async Task<PagedResult<ParentAccountDto>> ListAsync(
        int adminUserId, AccountStatus? status, string? plan, string? search,
        int pageIndex, int pageSize, bool? hasChildren = null, CancellationToken cancellationToken = default)
    {
        await EnsurePermissionAsync(adminUserId, cancellationToken);
        PlanType? planType = plan switch
        {
            null or PlanBenefitsDto.FreeTier => null,
            nameof(PlanType.Reading) => PlanType.Reading,
            nameof(PlanType.Creative) => PlanType.Creative,
            _ => throw new BadRequestException("Gói phải là Free, Reading hoặc Creative.")
        };

        pageIndex = Math.Max(pageIndex, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var term = search?.Trim().ToLowerInvariant() ?? string.Empty;
        var now = DateTime.UtcNow;
        var activeCycles = CurrentCycles(now);
        var children = unitOfWork.Repository<ChildProfile>().Query().Where(child => !child.IsDeleted);
        var (parents, totalCount) = await unitOfWork.Repository<UserAccount>().GetPagedAsync(
            pageIndex, pageSize,
            user => user.Role == UserRole.User && !user.IsDeleted
                && (status == null || user.Status == status)
                && (term == string.Empty || user.Username.ToLower().Contains(term)
                    || user.Email.ToLower().Contains(term) || user.FullName.ToLower().Contains(term))
                && (plan == null || activeCycles.Where(cycle => cycle.UserId == user.Id)
                    .OrderByDescending(cycle => cycle.StartAt).ThenByDescending(cycle => cycle.Id)
                    .Select(cycle => (PlanType?)cycle.Plan!.PlanType).FirstOrDefault() == planType)
                && (hasChildren == null || children.Any(child => child.OwnerUserId == user.Id) == hasChildren),
            // Đang xem phụ huynh có hồ sơ trẻ thì đưa tài khoản nhiều trẻ lên đầu.
            orderBy: query => hasChildren == true
                ? query.OrderByDescending(user => children.Count(child => child.OwnerUserId == user.Id))
                    .ThenByDescending(user => user.CreatedAt).ThenByDescending(user => user.Id)
                : query.OrderByDescending(user => user.CreatedAt).ThenByDescending(user => user.Id),
            cancellationToken: cancellationToken);

        var rows = await BuildRowsAsync(parents, now, cancellationToken);
        return new PagedResult<ParentAccountDto>(rows, totalCount, pageIndex, pageSize);
    }

    public async Task<ParentAccountDetailDto> GetAsync(
        int adminUserId, int parentUserId, CancellationToken cancellationToken = default)
    {
        await EnsurePermissionAsync(adminUserId, cancellationToken);
        var parent = await RequireParentAsync(parentUserId, cancellationToken);
        var now = DateTime.UtcNow;
        var subscriptions = await unitOfWork.Repository<UserSubscription>().FindAsync(
            cycle => cycle.UserId == parent.Id && !cycle.IsDeleted, "Plan,Payment", cancellationToken);
        var current = subscriptions.Where(cycle => cycle.Status == SubscriptionStatus.Active
                && cycle.StartAt <= now && cycle.EndAt > now
                && cycle.Plan?.PlanType is PlanType.Reading or PlanType.Creative)
            .OrderByDescending(cycle => cycle.StartAt).ThenByDescending(cycle => cycle.Id).FirstOrDefault();

        var children = await unitOfWork.Repository<ChildProfile>().FindAsync(
            child => child.OwnerUserId == parent.Id && !child.IsDeleted, cancellationToken: cancellationToken);

        var (payments, _) = await unitOfWork.Repository<PaymentTransaction>().GetPagedAsync(
            1, 10, payment => payment.PayerUserId == parent.Id && !payment.IsDeleted,
            query => query.OrderByDescending(payment => payment.CreatedAt).ThenByDescending(payment => payment.Id),
            "Plan", cancellationToken);

        var benefits = await planBenefitService.GetForUserAsync(parent.Id, cancellationToken);
        var used = benefits.LibraryLimitRule switch
        {
            PlanBenefitsDto.OpensRule => await planUsageService.CountLibraryOpensInPeriodAsync(
                parent.Id, benefits.NewLibraryStoriesPeriodStart, benefits.NewLibraryStoriesResetsAt, cancellationToken),
            PlanBenefitsDto.ReadsRule => await planUsageService.CountLibraryReadsInPeriodAsync(
                parent.Id, benefits.NewLibraryStoriesPeriodStart, benefits.NewLibraryStoriesResetsAt, cancellationToken),
            _ => await planUsageService.CountNewLibraryStoriesInPeriodAsync(
                parent.Id, benefits.NewLibraryStoriesPeriodStart, benefits.NewLibraryStoriesResetsAt, cancellationToken)
        };
        var quota = await tokenQuotaService.GetQuotaForUserAsync(parent.Id, cancellationToken);
        var (reason, lockedAt) = await GetLatestLockAsync(parent, cancellationToken);

        return new ParentAccountDetailDto
        {
            Id = parent.Id, Username = parent.Username, FullName = parent.FullName, Email = parent.Email,
            Status = parent.Status.ToString(), CreatedAt = parent.CreatedAt, LastLoginAt = parent.LastLoginAt,
            CurrentPlanType = current?.Plan?.PlanType.ToString() ?? PlanBenefitsDto.FreeTier,
            CurrentPlanName = current?.Plan?.Name ?? "Miễn phí",
            CurrentCycleEndAt = current?.EndAt,
            ChildProfileCount = children.Count,
            ActiveChildProfileCount = children.Count(child => child.Status == ChildProfileStatus.Active),
            ChildProfiles = children.OrderBy(child => child.CreatedAt).ThenBy(child => child.Id)
                .Select(child => new ParentChildProfileDto(child.Age, child.AgeBand.ToString(), child.Status.ToString())).ToList(),
            CurrentCycle = current == null ? null : MapCycle(current),
            UpcomingCycles = subscriptions.Where(cycle => cycle.Status == SubscriptionStatus.Scheduled)
                .OrderBy(cycle => cycle.StartAt).ThenBy(cycle => cycle.Id).Select(MapCycle).ToList(),
            CycleHistory = subscriptions.Where(cycle => cycle.Status is SubscriptionStatus.Superseded or SubscriptionStatus.Expired)
                .OrderByDescending(cycle => cycle.StartAt).ThenByDescending(cycle => cycle.Id).Take(12).Select(MapCycle).ToList(),
            LibraryStories = new ParentLibraryStoriesDto(benefits.WeeklyNewLibraryStories, used,
                benefits.NewLibraryStoriesPeriod, benefits.NewLibraryStoriesPeriodStart, benefits.NewLibraryStoriesResetsAt,
                benefits.LibraryLimitRule),
            AiCredits = quota,
            RecentPayments = payments.Select(payment => new ParentPaymentDto(payment.Id, payment.Plan?.Name,
                payment.Plan?.PlanType.ToString(), payment.Amount, payment.Status.ToString(), payment.CreatedAt, payment.PaidAt)).ToList(),
            LockReason = reason,
            LockedAt = lockedAt
        };
    }

    public async Task<ParentAccountDto> LockAsync(
        int adminUserId, int parentUserId, LockParentAccountRequestDto request, CancellationToken cancellationToken = default)
    {
        var reason = request.Reason?.Trim() ?? string.Empty;
        if (reason.Length == 0)
        {
            throw new BadRequestException("Cần ghi lý do khóa.");
        }

        if (reason.Length > 500)
        {
            throw new BadRequestException("Lý do khóa tối đa 500 ký tự.");
        }

        var admin = await EnsurePermissionAsync(adminUserId, cancellationToken);
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var parent = await RequireParentAsync(parentUserId, cancellationToken);
            if (parent.Status == AccountStatus.Suspended)
            {
                throw new ConflictException("Tài khoản phụ huynh này đã bị khóa.");
            }

            if (parent.Status != AccountStatus.Active)
            {
                throw new ConflictException("Chỉ khóa được tài khoản đang hoạt động.");
            }

            var now = DateTime.UtcNow;
            parent.Status = AccountStatus.Suspended;
            parent.TokenVersion += 1;
            parent.UpdatedAt = now;
            unitOfWork.Repository<UserAccount>().Update(parent);

            await RevokeRefreshTokensAsync(parent.Id, now, cancellationToken);
            var endedChildSessions = await EndChildSessionsAsync(parent.Id, now, cancellationToken);
            await auditLogWriter.LogAsync(admin.Id, LockedAction, nameof(UserAccount), parent.Id,
                beforeState: new { status = AccountStatus.Active.ToString() },
                afterState: new { status = AccountStatus.Suspended.ToString(), reason, endedChildSessions },
                cancellationToken: cancellationToken);
            var result = (await BuildRowsAsync([parent], now, cancellationToken)).Single();
            await unitOfWork.CommitTransactionAsync(cancellationToken);
            return result;
        }
        catch
        {
            await unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            unitOfWork.DiscardTrackedChanges();
            throw;
        }
    }

    public async Task<ParentAccountDto> UnlockAsync(
        int adminUserId, int parentUserId, CancellationToken cancellationToken = default)
    {
        var admin = await EnsurePermissionAsync(adminUserId, cancellationToken);
        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var parent = await RequireParentAsync(parentUserId, cancellationToken);
            if (parent.Status != AccountStatus.Suspended)
            {
                throw new ConflictException("Tài khoản phụ huynh này không bị khóa.");
            }

            var now = DateTime.UtcNow;
            parent.Status = AccountStatus.Active;
            parent.UpdatedAt = now;
            unitOfWork.Repository<UserAccount>().Update(parent);
            await auditLogWriter.LogAsync(admin.Id, "ParentAccountUnlocked", nameof(UserAccount), parent.Id,
                beforeState: new { status = AccountStatus.Suspended.ToString() },
                afterState: new { status = AccountStatus.Active.ToString() },
                cancellationToken: cancellationToken);
            var result = (await BuildRowsAsync([parent], now, cancellationToken)).Single();
            await unitOfWork.CommitTransactionAsync(cancellationToken);
            return result;
        }
        catch
        {
            await unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            unitOfWork.DiscardTrackedChanges();
            throw;
        }
    }

    private async Task RevokeRefreshTokensAsync(int userId, DateTime now, CancellationToken cancellationToken)
    {
        var repository = unitOfWork.Repository<RefreshToken>();
        var sessions = await repository.FindAsync(
            token => token.UserAccountId == userId && token.RevokedAt == null, cancellationToken: cancellationToken);
        foreach (var session in sessions)
        {
            session.RevokedAt = now;
            repository.Update(session);
        }
    }

    private async Task<int> EndChildSessionsAsync(int userId, DateTime now, CancellationToken cancellationToken)
    {
        var childIds = unitOfWork.Repository<ChildProfile>().Query()
            .Where(profile => profile.OwnerUserId == userId).Select(profile => profile.Id);
        var repository = unitOfWork.Repository<ChildSession>();
        var sessions = await repository.FindAsync(
            session => !session.IsDeleted && childIds.Contains(session.ChildProfileId), cancellationToken: cancellationToken);
        foreach (var session in sessions)
        {
            session.IsDeleted = true;
            session.UpdatedAt = now;
            repository.Update(session);
        }

        return sessions.Count;
    }


    private IQueryable<UserSubscription> CurrentCycles(DateTime now) =>
        unitOfWork.Repository<UserSubscription>().Query().Where(cycle =>
            !cycle.IsDeleted && cycle.Status == SubscriptionStatus.Active && cycle.StartAt <= now && cycle.EndAt > now
            && cycle.Plan != null && (cycle.Plan.PlanType == PlanType.Reading || cycle.Plan.PlanType == PlanType.Creative));

    private async Task<IReadOnlyList<ParentAccountDto>> BuildRowsAsync(
        IReadOnlyList<UserAccount> parents, DateTime now, CancellationToken cancellationToken)
    {
        if (parents.Count == 0)
        {
            return [];
        }

        var ids = parents.Select(parent => parent.Id).ToList();
        var subscriptions = await unitOfWork.Repository<UserSubscription>().FindAsync(
            cycle => ids.Contains(cycle.UserId) && !cycle.IsDeleted && cycle.Status == SubscriptionStatus.Active
                && cycle.StartAt <= now && cycle.EndAt > now && cycle.Plan != null
                && (cycle.Plan.PlanType == PlanType.Reading || cycle.Plan.PlanType == PlanType.Creative),
            "Plan", cancellationToken);
        var cycles = subscriptions.GroupBy(cycle => cycle.UserId).ToDictionary(group => group.Key,
            group => group.OrderByDescending(cycle => cycle.StartAt).ThenByDescending(cycle => cycle.Id).First());

        var children = await unitOfWork.Repository<ChildProfile>().FindAsync(
            child => ids.Contains(child.OwnerUserId) && !child.IsDeleted, cancellationToken: cancellationToken);
        var childCounts = children.GroupBy(child => child.OwnerUserId).ToDictionary(group => group.Key, group => group.Count());

        return parents.Select(parent =>
        {
            var cycle = cycles.GetValueOrDefault(parent.Id);
            return new ParentAccountDto
            {
                Id = parent.Id, Username = parent.Username, FullName = parent.FullName, Email = parent.Email,
                Status = parent.Status.ToString(), CreatedAt = parent.CreatedAt, LastLoginAt = parent.LastLoginAt,
                CurrentPlanType = cycle?.Plan?.PlanType.ToString() ?? PlanBenefitsDto.FreeTier,
                CurrentPlanName = cycle?.Plan?.Name ?? "Miễn phí",
                CurrentCycleEndAt = cycle?.EndAt,
                ChildProfileCount = childCounts.GetValueOrDefault(parent.Id)
            };
        }).ToList();
    }

    private Task<UserAccount> EnsurePermissionAsync(int adminUserId, CancellationToken cancellationToken) =>
        _accessPolicy.EnsureAsync(adminUserId, Permissions.Admin.ParentAccountManage, cancellationToken: cancellationToken);

    private async Task<UserAccount> RequireParentAsync(int parentUserId, CancellationToken cancellationToken)
    {
        var parent = await unitOfWork.Repository<UserAccount>().GetByIdAsync(parentUserId, cancellationToken);
        if (parent == null || parent.IsDeleted || parent.Role != UserRole.User)
        {
            throw new NotFoundException("Không tìm thấy tài khoản phụ huynh");
        }

        return parent;
    }

    private static ParentCycleDto MapCycle(UserSubscription cycle) =>
        new(cycle.Id, cycle.Plan?.Name, cycle.Plan?.PlanType.ToString(), cycle.Status.ToString(),
            cycle.StartAt, cycle.EndAt, cycle.PaymentId, cycle.Payment?.NewLibraryStoriesLimit,
            PlanBenefitsDto.GetLibraryLimitRuleName(cycle.Payment?.LibraryLimitRule));

    private async Task<(string? Reason, DateTime? LockedAt)> GetLatestLockAsync(
        UserAccount parent, CancellationToken cancellationToken)
    {
        if (parent.Status != AccountStatus.Suspended)
        {
            return (null, null);
        }

        var (logs, _) = await unitOfWork.Repository<AuditLog>().GetPagedAsync(1, 1,
            log => log.Action == LockedAction && log.EntityType == nameof(UserAccount)
                && log.EntityId == parent.Id && !log.IsDeleted,
            query => query.OrderByDescending(log => log.OccurredAt).ThenByDescending(log => log.Id),
            cancellationToken: cancellationToken);
        var latest = logs.FirstOrDefault();
        if (latest?.AfterState is not { } afterState)
        {
            return (null, latest?.OccurredAt);
        }

        using var json = JsonDocument.Parse(afterState);
        var reason = json.RootElement.TryGetProperty("reason", out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
        return (reason, latest.OccurredAt);
    }
}
