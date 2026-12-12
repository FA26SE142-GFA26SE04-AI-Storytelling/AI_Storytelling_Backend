using System.Text.Json;
using StoryPlatform.Application.Abstractions.Caching;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.BusinessReports.DTOs;
using StoryPlatform.Application.Features.BusinessReports.Interfaces;
using StoryPlatform.Application.Features.CreatorStatistics.DTOs;
using StoryPlatform.Application.Features.CreatorStatistics.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AccessControl.Services;

namespace StoryPlatform.Application.Features.BusinessReports.Services;

public class BusinessReportService : IBusinessReportService
{
    private static readonly StoryStatus[] ApprovedOrPastStatuses =
        [StoryStatus.Approved, StoryStatus.MediaProcessing, StoryStatus.Ready];

    private static readonly JsonSerializerOptions SnapshotJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditLogWriter _auditLogWriter;
    private readonly IRevenueStatisticsService _revenueStatisticsService;
    private readonly IUserAccountStatisticsService _userAccountStatisticsService;
    private readonly ICreatorStatisticsService? _creatorStatisticsService;
    private readonly IAppCache? _cache;

    public const string LatestPublishedCacheKey = "business-reports:latest-published";

    // Report chỉ đổi khi Admin publish (lúc đó cache bị xoá ngay); TTL là giới hạn trên nếu xoá cache lỗi.
    private static readonly TimeSpan LatestPublishedCacheTtl = TimeSpan.FromHours(1);

    private readonly IAccessPolicy _accessPolicy;

    public BusinessReportService(
        IUnitOfWork unitOfWork, IAuditLogWriter auditLogWriter, IRevenueStatisticsService revenueStatisticsService,
        IUserAccountStatisticsService userAccountStatisticsService,
        ICreatorStatisticsService? creatorStatisticsService = null,
        IAppCache? cache = null,
        IAccessPolicy? accessPolicy = null)
    {
        _accessPolicy = accessPolicy ?? AccessPolicy.Default(unitOfWork);
        _cache = cache;
        _creatorStatisticsService = creatorStatisticsService;
        _unitOfWork = unitOfWork;
        _auditLogWriter = auditLogWriter;
        _revenueStatisticsService = revenueStatisticsService;
        _userAccountStatisticsService = userAccountStatisticsService;
    }

    public async Task<AdminBusinessReportDto> GenerateAsync(
        int adminUserId, GenerateBusinessReportRequestDto request, CancellationToken cancellationToken = default)
    {
        await _accessPolicy.EnsureAsync(adminUserId, Permissions.Admin.BusinessReportView, deniedMessage: "Chỉ quản trị viên đang hoạt động mới thực hiện được thao tác này.", cancellationToken: cancellationToken);
        // Kỳ tính trọn ngày, gồm cả ngày PeriodEnd, nên hai kỳ liền nhau là kỳ sau bắt đầu vào ngày kế tiếp.
        var (from, toExclusive) = ReportPeriod.Resolve(request.PeriodStart, request.PeriodEnd);
        var lastDay = toExclusive.AddDays(-1);

        var overlapping = await _unitOfWork.Repository<BusinessReport>().ExistsAsync(
            item => item.PeriodStart < toExclusive && item.PeriodEnd >= from,
            cancellationToken);
        if (overlapping)
        {
            throw new ConflictException("Kỳ báo cáo này trùng hoặc chồng lên một Business Report đã có.");
        }

        // Kỳ đã kết thúc thì chốt ngay; kỳ còn chạy là tạm tính: số liệu lưu lúc này chỉ để tham khảo,
        // mỗi lần đọc sẽ tính lại cho tới khi kỳ kết thúc và báo cáo được chốt.
        var figures = await ComputeAsync(from, lastDay, cancellationToken);
        var now = DateTime.UtcNow;
        var finalized = now >= toExclusive;

        var report = new BusinessReport
        {
            PeriodStart = from,
            PeriodEnd = lastDay,
            Status = ReportStatus.Compiling,
            FinalizedAt = finalized ? now : null
        };
        Apply(report, figures);

        await _unitOfWork.Repository<BusinessReport>().AddAsync(report, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        await _auditLogWriter.LogAsync(
            adminUserId, "BusinessReportGenerated", nameof(BusinessReport), report.Id,
            null,
            new
            {
                periodStart = from, periodEnd = lastDay,
                figures.Revenue.TotalRevenueVnd, figures.Revenue.PaidTransactionCount, finalized
            },
            cancellationToken);

        return ToAdminDto(report, figures, now);
    }

    public async Task<AdminBusinessReportDto> PublishAsync(
        int adminUserId, int reportId, CancellationToken cancellationToken = default)
    {
        await _accessPolicy.EnsureAsync(adminUserId, Permissions.Admin.BusinessReportView, deniedMessage: "Chỉ quản trị viên đang hoạt động mới thực hiện được thao tác này.", cancellationToken: cancellationToken);
        var report = await _unitOfWork.Repository<BusinessReport>().GetByIdAsync(reportId, cancellationToken)
                     ?? throw new NotFoundException("Business Report", reportId);

        if (report.Status == ReportStatus.Published)
        {
            throw new ConflictException("Business Report đã được publish trước đó.");
        }

        // Báo cáo công bố hiện cho phụ huynh nên phải là số liệu đủ kỳ.
        if (!PeriodEnded(report, DateTime.UtcNow))
        {
            throw new ConflictException("Kỳ báo cáo chưa kết thúc, chưa công bố được. Báo cáo đang ở dạng tạm tính.");
        }

        ReportFigures? figures = null;
        if (report.FinalizedAt == null)
        {
            figures = await FinalizeAsync(report, adminUserId, "publish", cancellationToken);
        }

        var beforeState = new { status = report.Status.ToString() };
        report.Status = ReportStatus.Published;
        report.PublishedAt = DateTime.UtcNow;
        _unitOfWork.Repository<BusinessReport>().Update(report);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        await _auditLogWriter.LogAsync(
            adminUserId, "BusinessReportPublished", nameof(BusinessReport), report.Id,
            beforeState, new { status = report.Status.ToString() }, cancellationToken);
        await _cache.RemoveIfConfiguredAsync(LatestPublishedCacheKey, cancellationToken);

        return ToAdminDto(report, figures, report.FinalizedAt!.Value);
    }

    public Task<BusinessReportDto> GetLatestPublishedAsync(CancellationToken cancellationToken = default) =>
        _cache.GetOrSetOrLoadAsync(LatestPublishedCacheKey, async ct =>
        {
            var published = await _unitOfWork.Repository<BusinessReport>().FindAsync(
                item => item.Status == ReportStatus.Published, cancellationToken: ct);

            var latest = published.OrderByDescending(item => item.PublishedAt).FirstOrDefault()
                         ?? throw new NotFoundException("Chưa có Business Report nào được publish.");

            // Endpoint này mở cho mọi tài khoản đã đăng nhập: không trả số liệu doanh thu.
            return MapToDto(latest, new BusinessReportDto());
        }, LatestPublishedCacheTtl, cancellationToken);

    public async Task<PagedResult<AdminBusinessReportDto>> ListAsync(
        int pageIndex, int pageSize, CancellationToken cancellationToken = default)
    {
        pageIndex = Math.Max(pageIndex, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var (items, totalCount) = await _unitOfWork.Repository<BusinessReport>().GetPagedAsync(
            pageIndex, pageSize,
            orderBy: source => source.OrderByDescending(item => item.PeriodStart).ThenByDescending(item => item.Id),
            cancellationToken: cancellationToken);

        // Tuần tự: các báo cáo tạm tính tính lại trên cùng IUnitOfWork, không chạy song song.
        var dtos = new List<AdminBusinessReportDto>(items.Count);
        foreach (var report in items)
        {
            dtos.Add(await ResolveAsync(report, cancellationToken));
        }

        return new PagedResult<AdminBusinessReportDto>(dtos, totalCount, pageIndex, pageSize);
    }

    public async Task<AdminBusinessReportDto> GetByIdAsync(int reportId, CancellationToken cancellationToken = default)
    {
        var report = await _unitOfWork.Repository<BusinessReport>().FirstOrDefaultAsync(
                         item => item.Id == reportId, cancellationToken: cancellationToken)
                     ?? throw new NotFoundException("Business Report", reportId);
        return await ResolveAsync(report, cancellationToken);
    }

    /// <summary>
    /// Số liệu của một báo cáo khi đọc: đã chốt thì trả số đã lưu; chưa chốt mà kỳ đã kết thúc thì chốt rồi trả;
    /// kỳ còn chạy thì tính trực tiếp, không ghi DB.
    /// </summary>
    private async Task<AdminBusinessReportDto> ResolveAsync(BusinessReport report, CancellationToken cancellationToken)
    {
        if (report.FinalizedAt is { } finalizedAt)
        {
            return ToAdminDto(report, null, finalizedAt);
        }

        if (PeriodEnded(report, DateTime.UtcNow))
        {
            var figures = await FinalizeAsync(report, null, "read", cancellationToken);
            return ToAdminDto(report, figures, report.FinalizedAt!.Value);
        }

        var asOf = DateTime.UtcNow;
        var (from, toExclusive) = ReportPeriod.Resolve(report.PeriodStart, report.PeriodEnd);
        var live = await ComputeAsync(from, toExclusive.AddDays(-1), cancellationToken);
        return ToAdminDto(report, live, asOf);
    }

    /// <summary>Tính lần cuối, lưu cố định và đánh dấu đã chốt. Báo cáo đang công bố thì xoá cache của phụ huynh.</summary>
    private async Task<ReportFigures> FinalizeAsync(
        BusinessReport report, int? actorUserId, string trigger, CancellationToken cancellationToken)
    {
        var (from, toExclusive) = ReportPeriod.Resolve(report.PeriodStart, report.PeriodEnd);
        var figures = await ComputeAsync(from, toExclusive.AddDays(-1), cancellationToken);
        Apply(report, figures);
        report.FinalizedAt = DateTime.UtcNow;
        _unitOfWork.Repository<BusinessReport>().Update(report);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        await _auditLogWriter.LogAsync(
            actorUserId, "BusinessReportFinalized", nameof(BusinessReport), report.Id,
            null,
            new
            {
                periodStart = report.PeriodStart, periodEnd = report.PeriodEnd,
                figures.Revenue.TotalRevenueVnd, figures.Revenue.PaidTransactionCount, trigger
            },
            cancellationToken);

        if (report.Status == ReportStatus.Published)
        {
            await _cache.RemoveIfConfiguredAsync(LatestPublishedCacheKey, cancellationToken);
        }

        return figures;
    }

    private static bool PeriodEnded(BusinessReport report, DateTime utcNow) =>
        utcNow >= ReportPeriod.Resolve(report.PeriodStart, report.PeriodEnd).ToExclusive;

    private sealed record ReportFigures(
        int StoriesGenerated, int StoriesApproved, int StoriesRejected, int ReadingSessionsCompleted,
        RevenueStatisticsDto Revenue, UserAccountStatisticsDto Accounts, AdminCreatorStatisticsDto? Creators);

    /// <summary>Số liệu của kỳ [from, lastDay], tính từ dữ liệu hiện tại.</summary>
    private async Task<ReportFigures> ComputeAsync(DateTime from, DateTime lastDay, CancellationToken cancellationToken)
    {
        var toExclusive = lastDay.AddDays(1);
        var storiesInPeriod = await _unitOfWork.Repository<Story>().FindAsync(
            item => item.Source == StorySource.Ai
                    && item.CreatedAt >= from
                    && item.CreatedAt < toExclusive,
            cancellationToken: cancellationToken);

        var completedSessions = await _unitOfWork.Repository<ReadingSession>().FindAsync(
            item => item.Status == SessionStatus.Completed
                    && item.CompletedAt != null
                    && item.CompletedAt >= from
                    && item.CompletedAt < toExclusive,
            cancellationToken: cancellationToken);

        var revenue = await _revenueStatisticsService.GetAsync(from, lastDay, cancellationToken);
        var accounts = await _userAccountStatisticsService.GetAsync(from, lastDay, cancellationToken);
        var creators = _creatorStatisticsService == null
            ? null
            : await _creatorStatisticsService.GetAdminOverviewAsync(from, lastDay, cancellationToken);

        return new ReportFigures(
            storiesInPeriod.Count,
            storiesInPeriod.Count(item => ApprovedOrPastStatuses.Contains(item.Status)),
            storiesInPeriod.Count(item => item.Status == StoryStatus.Rejected),
            completedSessions.Count,
            revenue, accounts, creators);
    }

    private static void Apply(BusinessReport report, ReportFigures figures)
    {
        report.StoriesGenerated = figures.StoriesGenerated;
        report.StoriesApproved = figures.StoriesApproved;
        report.StoriesRejected = figures.StoriesRejected;
        report.ReadingSessionsCompleted = figures.ReadingSessionsCompleted;
        report.RevenueSnapshotJson = JsonSerializer.Serialize(figures.Revenue, SnapshotJsonOptions);
        report.AccountSnapshotJson = JsonSerializer.Serialize(figures.Accounts, SnapshotJsonOptions);
        report.CreatorSnapshotJson = figures.Creators == null
            ? null
            : JsonSerializer.Serialize(figures.Creators, SnapshotJsonOptions);
    }

    /// <summary>
    /// DTO admin. <paramref name="figures"/> khác null thì dùng số vừa tính (tạm tính, hoặc vừa chốt);
    /// null thì đọc số đã lưu trên báo cáo.
    /// </summary>
    private static AdminBusinessReportDto ToAdminDto(BusinessReport report, ReportFigures? figures, DateTime dataAsOf)
    {
        var dto = figures == null ? MapStoredToAdminDto(report) : MapToDto(report, new AdminBusinessReportDto());
        if (figures != null)
        {
            dto.StoriesGenerated = figures.StoriesGenerated;
            dto.StoriesApproved = figures.StoriesApproved;
            dto.StoriesRejected = figures.StoriesRejected;
            dto.ReadingSessionsCompleted = figures.ReadingSessionsCompleted;
            dto.Revenue = figures.Revenue;
            dto.Accounts = figures.Accounts;
            dto.Creators = figures.Creators;
        }

        dto.IsFinalized = report.FinalizedAt != null;
        dto.FinalizedAt = report.FinalizedAt;
        dto.DataAsOf = dataAsOf;
        return dto;
    }

    private static AdminBusinessReportDto MapStoredToAdminDto(BusinessReport report)
    {
        var dto = MapToDto(report, new AdminBusinessReportDto());
        dto.Revenue = string.IsNullOrWhiteSpace(report.RevenueSnapshotJson)
            ? null
            : JsonSerializer.Deserialize<RevenueStatisticsDto>(report.RevenueSnapshotJson, SnapshotJsonOptions);
        dto.Accounts = string.IsNullOrWhiteSpace(report.AccountSnapshotJson)
            ? null
            : JsonSerializer.Deserialize<UserAccountStatisticsDto>(report.AccountSnapshotJson, SnapshotJsonOptions);
        dto.Creators = string.IsNullOrWhiteSpace(report.CreatorSnapshotJson)
            ? null
            : JsonSerializer.Deserialize<AdminCreatorStatisticsDto>(report.CreatorSnapshotJson, SnapshotJsonOptions);
        return dto;
    }

    private static T MapToDto<T>(BusinessReport report, T dto) where T : BusinessReportDto
    {
        dto.Id = report.Id;
        dto.PeriodStart = report.PeriodStart;
        dto.PeriodEnd = report.PeriodEnd;
        dto.StoriesGenerated = report.StoriesGenerated;
        dto.StoriesApproved = report.StoriesApproved;
        dto.StoriesRejected = report.StoriesRejected;
        dto.ReadingSessionsCompleted = report.ReadingSessionsCompleted;
        dto.Status = report.Status.ToString();
        dto.PublishedAt = report.PublishedAt;
        return dto;
    }
}
