using StoryPlatform.UnitTests.Infrastructure.Caching;
using System.Linq.Expressions;
using System.Text.Json;
using Moq;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.BusinessReports.DTOs;
using StoryPlatform.Application.Features.BusinessReports.Interfaces;
using StoryPlatform.Application.Features.BusinessReports.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.BusinessReports;

public class BusinessReportServiceTests
{
    private readonly Mock<IGenericRepository<BusinessReport>> _businessReportRepository = new();
    private readonly Mock<IGenericRepository<Story>> _storyRepository = new();
    private readonly Mock<IGenericRepository<ReadingSession>> _readingSessionRepository = new();
    private readonly Mock<IUnitOfWork> _unitOfWork = new();
    private readonly Mock<IAuditLogWriter> _auditLogWriter = new();
    private readonly Mock<IRevenueStatisticsService> _revenueStatistics = new();
    private readonly Mock<IUserAccountStatisticsService> _accountStatistics = new();
    private readonly BusinessReportService _sut;

    private static readonly DateTime PeriodStart = new(2026, 1, 1);
    private static readonly DateTime PeriodEnd = new(2026, 1, 31);

    public BusinessReportServiceTests()
    {
        _unitOfWork.Setup(work => work.Repository<BusinessReport>()).Returns(_businessReportRepository.Object);
        _unitOfWork.Setup(work => work.Repository<Story>()).Returns(_storyRepository.Object);
        _unitOfWork.Setup(work => work.Repository<ReadingSession>()).Returns(_readingSessionRepository.Object);

        _businessReportRepository.Setup(repo => repo.ExistsAsync(
                It.IsAny<Expression<Func<BusinessReport, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        _storyRepository.Setup(repo => repo.FindAsync(
                It.IsAny<Expression<Func<Story, bool>>>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Story>());
        _readingSessionRepository.Setup(repo => repo.FindAsync(
                It.IsAny<Expression<Func<ReadingSession, bool>>>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ReadingSession>());

        _revenueStatistics
            .Setup(service => service.GetAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RevenueStatisticsDto());
        _accountStatistics
            .Setup(service => service.GetAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserAccountStatisticsDto());

        _sut = new BusinessReportService(
            _unitOfWork.Object, _auditLogWriter.Object, _revenueStatistics.Object, _accountStatistics.Object, accessPolicy: Mock.Of<IAccessPolicy>());
    }

    private static Story MakeStory(int id, StorySource source, StoryStatus status, DateTime createdAt) => new()
    {
        Id = id,
        Source = source,
        Status = status,
        CreatedAt = createdAt,
        AuthorUserId = 1,
        ChildProfileId = 1
    };

    // ---------- GenerateAsync ----------

    [Fact]
    public async Task GenerateAsync_PeriodEndBeforeStart_ThrowsBadRequest()
    {
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.GenerateAsync(
            10, new GenerateBusinessReportRequestDto { PeriodStart = PeriodEnd, PeriodEnd = PeriodStart }));
    }

    [Fact]
    public async Task GenerateAsync_DuplicatePeriod_ThrowsConflict()
    {
        _businessReportRepository.Setup(repo => repo.ExistsAsync(
                It.IsAny<Expression<Func<BusinessReport, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        await Assert.ThrowsAsync<ConflictException>(() => _sut.GenerateAsync(
            10, new GenerateBusinessReportRequestDto { PeriodStart = PeriodStart, PeriodEnd = PeriodEnd }));
    }

    [Fact]
    public async Task GenerateAsync_ComputesMetricsFromStoriesAndReadingSessions()
    {
        var storiesInPeriod = new[]
        {
            MakeStory(1, StorySource.Ai, StoryStatus.Approved, new DateTime(2026, 1, 10)),
            MakeStory(2, StorySource.Ai, StoryStatus.Ready, new DateTime(2026, 1, 15)),
            MakeStory(3, StorySource.Ai, StoryStatus.Rejected, new DateTime(2026, 1, 20)),
            MakeStory(4, StorySource.Ai, StoryStatus.Draft, new DateTime(2026, 1, 5)),
            MakeStory(5, StorySource.Manual, StoryStatus.Approved, new DateTime(2026, 1, 10)),
            MakeStory(6, StorySource.Ai, StoryStatus.Approved, new DateTime(2026, 2, 1))
        };
        _storyRepository.Setup(repo => repo.FindAsync(
                It.IsAny<Expression<Func<Story, bool>>>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Expression<Func<Story, bool>> predicate, string? _, CancellationToken _) =>
                storiesInPeriod.Where(predicate.Compile()).ToList());

        var completedSessions = new[]
        {
            new ReadingSession
            {
                Id = 1, ChildProfileId = 1, StoryId = 1,
                Status = SessionStatus.Completed, StartedAt = new DateTime(2026, 1, 9),
                CompletedAt = new DateTime(2026, 1, 10)
            },
            new ReadingSession
            {
                Id = 2, ChildProfileId = 1, StoryId = 1,
                Status = SessionStatus.Completed, StartedAt = new DateTime(2026, 2, 1),
                CompletedAt = new DateTime(2026, 2, 2)
            },
            new ReadingSession
            {
                Id = 3, ChildProfileId = 1, StoryId = 1,
                Status = SessionStatus.Abandoned, StartedAt = new DateTime(2026, 1, 12),
                CompletedAt = null
            }
        };
        _readingSessionRepository.Setup(repo => repo.FindAsync(
                It.IsAny<Expression<Func<ReadingSession, bool>>>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Expression<Func<ReadingSession, bool>> predicate, string? _, CancellationToken _) =>
                completedSessions.Where(predicate.Compile()).ToList());

        BusinessReport? added = null;
        _businessReportRepository.Setup(repo => repo.AddAsync(It.IsAny<BusinessReport>(), It.IsAny<CancellationToken>()))
            .Callback<BusinessReport, CancellationToken>((entity, _) => added = entity)
            .ReturnsAsync((BusinessReport entity, CancellationToken _) => entity);

        var result = await _sut.GenerateAsync(
            10, new GenerateBusinessReportRequestDto { PeriodStart = PeriodStart, PeriodEnd = PeriodEnd });

        Assert.NotNull(added);
        Assert.Equal(4, added!.StoriesGenerated); // stories 1,2,3,4 (Ai, in period) — 5 is Manual, 6 is out of period
        Assert.Equal(2, added.StoriesApproved); // story 1 (Approved), story 2 (Ready)
        Assert.Equal(1, added.StoriesRejected); // story 3
        Assert.Equal(1, added.ReadingSessionsCompleted); // session 1 only
        Assert.Equal(ReportStatus.Compiling, added.Status);
        Assert.Equal("Compiling", result.Status);
        Assert.Equal(4, result.StoriesGenerated);
    }

    // ---------- PublishAsync ----------

    private static BusinessReport MakeReport(int id, ReportStatus status) => new()
    {
        Id = id,
        PeriodStart = PeriodStart,
        PeriodEnd = PeriodEnd,
        Status = status
    };

    [Fact]
    public async Task PublishAsync_NotFound_ThrowsNotFound()
    {
        _businessReportRepository.Setup(repo => repo.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync((BusinessReport?)null);

        await Assert.ThrowsAsync<NotFoundException>(() => _sut.PublishAsync(10, 1));
    }

    [Fact]
    public async Task PublishAsync_AlreadyPublished_ThrowsConflict()
    {
        var report = MakeReport(1, ReportStatus.Published);
        _businessReportRepository.Setup(repo => repo.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(report);

        await Assert.ThrowsAsync<ConflictException>(() => _sut.PublishAsync(10, 1));
    }

    [Fact]
    public async Task PublishAsync_Valid_SetsPublishedStatusAndAudits()
    {
        var report = MakeReport(1, ReportStatus.Compiling);
        _businessReportRepository.Setup(repo => repo.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(report);

        var result = await _sut.PublishAsync(10, 1);

        Assert.Equal(ReportStatus.Published, report.Status);
        Assert.NotNull(report.PublishedAt);
        Assert.Equal("Published", result.Status);
        _auditLogWriter.Verify(writer => writer.LogAsync(
            10, "BusinessReportPublished", nameof(BusinessReport), 1,
            It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---------- GetLatestPublishedAsync ----------

    [Fact]
    public async Task GetLatestPublishedAsync_NonePublished_ThrowsNotFound()
    {
        _businessReportRepository.Setup(repo => repo.FindAsync(
                It.IsAny<Expression<Func<BusinessReport, bool>>>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<BusinessReport>());

        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetLatestPublishedAsync());
    }

    [Fact]
    public async Task GetLatestPublishedAsync_ReturnsMostRecentlyPublished()
    {
        var older = MakeReport(1, ReportStatus.Published);
        older.PublishedAt = new DateTime(2026, 1, 1);
        var newer = MakeReport(2, ReportStatus.Published);
        newer.PublishedAt = new DateTime(2026, 2, 1);
        _businessReportRepository.Setup(repo => repo.FindAsync(
                It.IsAny<Expression<Func<BusinessReport, bool>>>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { older, newer });

        var result = await _sut.GetLatestPublishedAsync();

        Assert.Equal(2, result.Id);
    }

    // ---------- Cache ----------

    [Fact]
    public async Task GetLatestPublishedAsync_WithCache_SecondCallSkipsDatabase()
    {
        var cache = new InMemoryAppCache();
        var sut = new BusinessReportService(_unitOfWork.Object, _auditLogWriter.Object, _revenueStatistics.Object,
            _accountStatistics.Object, cache: cache, accessPolicy: Mock.Of<IAccessPolicy>());
        var report = MakeReport(3, ReportStatus.Published);
        report.PublishedAt = new DateTime(2026, 3, 1);
        _businessReportRepository.Setup(repo => repo.FindAsync(
                It.IsAny<Expression<Func<BusinessReport, bool>>>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { report });

        await sut.GetLatestPublishedAsync();
        var second = await sut.GetLatestPublishedAsync();

        Assert.Equal(3, second.Id);
        _businessReportRepository.Verify(repo => repo.FindAsync(
            It.IsAny<Expression<Func<BusinessReport, bool>>>(), null, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PublishAsync_InvalidatesLatestPublishedCache()
    {
        var cache = new InMemoryAppCache();
        var sut = new BusinessReportService(_unitOfWork.Object, _auditLogWriter.Object, _revenueStatistics.Object,
            _accountStatistics.Object, cache: cache, accessPolicy: Mock.Of<IAccessPolicy>());
        _businessReportRepository.Setup(repo => repo.GetByIdAsync(4, It.IsAny<CancellationToken>()))
            .ReturnsAsync(MakeReport(4, ReportStatus.Compiling));

        await sut.PublishAsync(10, 4);

        Assert.Contains(BusinessReportService.LatestPublishedCacheKey, cache.RemovedKeys);
    }

    // ---------- Tạm tính / chốt ----------

    private static readonly DateTime OpenPeriodStart = DateTime.UtcNow.Date.AddDays(-5);
    private static readonly DateTime OpenPeriodEnd = DateTime.UtcNow.Date.AddDays(10);

    private static string RevenueJson(long total) => JsonSerializer.Serialize(
        new RevenueStatisticsDto { TotalRevenueVnd = total }, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private void LiveRevenueIs(long total) => _revenueStatistics
        .Setup(service => service.GetAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync(new RevenueStatisticsDto { TotalRevenueVnd = total, PaidTransactionCount = 3 });

    private void ReportByIdIs(BusinessReport report) => _businessReportRepository
        .Setup(repo => repo.FirstOrDefaultAsync(
            It.IsAny<Expression<Func<BusinessReport, bool>>>(), null, It.IsAny<CancellationToken>()))
        .ReturnsAsync(report);

    private static BusinessReport OpenReport(int id, string? revenueJson = null) => new()
    {
        Id = id, PeriodStart = OpenPeriodStart, PeriodEnd = OpenPeriodEnd,
        Status = ReportStatus.Compiling, RevenueSnapshotJson = revenueJson
    };

    private static BusinessReport FinalizedReport(int id, string? revenueJson) => new()
    {
        Id = id, PeriodStart = PeriodStart, PeriodEnd = PeriodEnd,
        Status = ReportStatus.Compiling, FinalizedAt = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc),
        RevenueSnapshotJson = revenueJson
    };

    [Fact]
    public async Task GenerateAsync_PeriodEnded_SetsFinalizedAt()
    {
        BusinessReport? added = null;
        _businessReportRepository.Setup(repo => repo.AddAsync(It.IsAny<BusinessReport>(), It.IsAny<CancellationToken>()))
            .Callback<BusinessReport, CancellationToken>((entity, _) => added = entity)
            .ReturnsAsync((BusinessReport entity, CancellationToken _) => entity);

        var result = await _sut.GenerateAsync(
            10, new GenerateBusinessReportRequestDto { PeriodStart = PeriodStart, PeriodEnd = PeriodEnd });

        Assert.NotNull(added!.FinalizedAt);
        Assert.True(result.IsFinalized);
        Assert.Equal(added.FinalizedAt, result.DataAsOf);
    }

    [Fact]
    public async Task GenerateAsync_PeriodNotEnded_LeavesFinalizedAtNull_AndReturnsProvisional()
    {
        BusinessReport? added = null;
        _businessReportRepository.Setup(repo => repo.AddAsync(It.IsAny<BusinessReport>(), It.IsAny<CancellationToken>()))
            .Callback<BusinessReport, CancellationToken>((entity, _) => added = entity)
            .ReturnsAsync((BusinessReport entity, CancellationToken _) => entity);

        var result = await _sut.GenerateAsync(
            10, new GenerateBusinessReportRequestDto { PeriodStart = OpenPeriodStart, PeriodEnd = OpenPeriodEnd });

        Assert.Null(added!.FinalizedAt);
        Assert.False(result.IsFinalized);
        Assert.Null(result.FinalizedAt);
        Assert.True((DateTime.UtcNow - result.DataAsOf).Duration() < TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task GenerateAsync_PeriodEndsToday_IsProvisional()
    {
        BusinessReport? added = null;
        _businessReportRepository.Setup(repo => repo.AddAsync(It.IsAny<BusinessReport>(), It.IsAny<CancellationToken>()))
            .Callback<BusinessReport, CancellationToken>((entity, _) => added = entity)
            .ReturnsAsync((BusinessReport entity, CancellationToken _) => entity);

        await _sut.GenerateAsync(10, new GenerateBusinessReportRequestDto
        {
            PeriodStart = DateTime.UtcNow.Date.AddDays(-3), PeriodEnd = DateTime.UtcNow.Date
        });

        Assert.Null(added!.FinalizedAt);
    }

    [Fact]
    public async Task GetByIdAsync_Provisional_ComputesLive_DoesNotPersist()
    {
        ReportByIdIs(OpenReport(5, RevenueJson(99000)));
        LiveRevenueIs(500000);

        var result = await _sut.GetByIdAsync(5);

        Assert.Equal(500000, result.Revenue!.TotalRevenueVnd);
        Assert.False(result.IsFinalized);
        _businessReportRepository.Verify(repo => repo.Update(It.IsAny<BusinessReport>()), Times.Never);
        _unitOfWork.Verify(work => work.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetByIdAsync_FinalizedReport_ReturnsStoredSnapshot_IgnoresNewData()
    {
        var report = FinalizedReport(6, RevenueJson(99000));
        ReportByIdIs(report);
        LiveRevenueIs(500000);

        var result = await _sut.GetByIdAsync(6);

        Assert.Equal(99000, result.Revenue!.TotalRevenueVnd);
        Assert.True(result.IsFinalized);
        Assert.Equal(report.FinalizedAt, result.DataAsOf);
        _revenueStatistics.Verify(service => service.GetAsync(
            It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetByIdAsync_FinalizedLegacyWithoutSnapshot_ReturnsNullRevenue_NoRecompute()
    {
        ReportByIdIs(FinalizedReport(7, null));

        var result = await _sut.GetByIdAsync(7);

        Assert.Null(result.Revenue);
        Assert.Null(result.Accounts);
        Assert.Null(result.Creators);
        _revenueStatistics.Verify(service => service.GetAsync(
            It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        _accountStatistics.Verify(service => service.GetAsync(
            It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetByIdAsync_UnfinalizedAndPeriodEnded_FinalizesOnce_AndAudits()
    {
        var report = MakeReport(8, ReportStatus.Compiling);
        report.RevenueSnapshotJson = RevenueJson(99000);
        ReportByIdIs(report);
        LiveRevenueIs(500000);

        var result = await _sut.GetByIdAsync(8);

        Assert.NotNull(report.FinalizedAt);
        Assert.Contains("500000", report.RevenueSnapshotJson);
        Assert.Equal(500000, result.Revenue!.TotalRevenueVnd);
        Assert.True(result.IsFinalized);
        _unitOfWork.Verify(work => work.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
        _auditLogWriter.Verify(writer => writer.LogAsync(
            null, "BusinessReportFinalized", nameof(BusinessReport), 8,
            It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ListAsync_MixedReports_ProvisionalLive_FinalizedStored()
    {
        var reports = new List<BusinessReport> { OpenReport(11, RevenueJson(1000)), FinalizedReport(12, RevenueJson(99000)) };
        _businessReportRepository.Setup(repo => repo.GetPagedAsync(
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Expression<Func<BusinessReport, bool>>?>(),
                It.IsAny<Func<IQueryable<BusinessReport>, IOrderedQueryable<BusinessReport>>?>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((reports, reports.Count));
        LiveRevenueIs(500000);

        var result = await _sut.ListAsync(1, 10);

        Assert.Equal(500000, result.Items.Single(item => item.Id == 11).Revenue!.TotalRevenueVnd);
        Assert.False(result.Items.Single(item => item.Id == 11).IsFinalized);
        Assert.Equal(99000, result.Items.Single(item => item.Id == 12).Revenue!.TotalRevenueVnd);
        _businessReportRepository.Verify(repo => repo.Update(It.IsAny<BusinessReport>()), Times.Never);
        _unitOfWork.Verify(work => work.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task PublishAsync_PeriodNotEnded_ThrowsConflict_NoChanges()
    {
        var report = OpenReport(13);
        _businessReportRepository.Setup(repo => repo.GetByIdAsync(13, It.IsAny<CancellationToken>()))
            .ReturnsAsync(report);

        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.PublishAsync(10, 13));

        Assert.Equal("Kỳ báo cáo chưa kết thúc, chưa công bố được. Báo cáo đang ở dạng tạm tính.", error.Message);
        Assert.Equal(ReportStatus.Compiling, report.Status);
        Assert.Null(report.PublishedAt);
        Assert.Null(report.FinalizedAt);
        _unitOfWork.Verify(work => work.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
        _auditLogWriter.Verify(writer => writer.LogAsync(
            It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(),
            It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task PublishAsync_PeriodEndedNotFinalized_FinalizesThenPublishes()
    {
        var report = MakeReport(14, ReportStatus.Compiling);
        _businessReportRepository.Setup(repo => repo.GetByIdAsync(14, It.IsAny<CancellationToken>()))
            .ReturnsAsync(report);
        LiveRevenueIs(500000);

        var result = await _sut.PublishAsync(10, 14);

        Assert.NotNull(report.FinalizedAt);
        Assert.Equal(ReportStatus.Published, report.Status);
        Assert.True(result.IsFinalized);
        Assert.Equal(500000, result.Revenue!.TotalRevenueVnd);
        _auditLogWriter.Verify(writer => writer.LogAsync(
            10, "BusinessReportFinalized", nameof(BusinessReport), 14,
            It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
        _auditLogWriter.Verify(writer => writer.LogAsync(
            10, "BusinessReportPublished", nameof(BusinessReport), 14,
            It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetByIdAsync_FinalizesPublishedLegacyReport_InvalidatesLatestPublishedCache()
    {
        var cache = new InMemoryAppCache();
        var sut = new BusinessReportService(_unitOfWork.Object, _auditLogWriter.Object, _revenueStatistics.Object,
            _accountStatistics.Object, cache: cache, accessPolicy: Mock.Of<IAccessPolicy>());
        var report = MakeReport(15, ReportStatus.Published);
        report.PublishedAt = new DateTime(2026, 1, 15);
        ReportByIdIs(report);

        await sut.GetByIdAsync(15);

        Assert.NotNull(report.FinalizedAt);
        Assert.Contains(BusinessReportService.LatestPublishedCacheKey, cache.RemovedKeys);
    }
}
