using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using StoryPlatform.Api.Extensions;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.Administration.DTOs;
using StoryPlatform.Application.Features.Administration.Services;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.PlanBenefits.DTOs;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Application.Features.TokenQuota.DTOs;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Administration;

public class ParentAccountServiceTests
{
    private const int AdminId = 1;
    private const int ParentId = 2;
    private const int ModeratorId = 3;
    private readonly DateTime _now = DateTime.UtcNow;
    private readonly InMemoryUnitOfWork _store = new();
    private readonly Mock<IAuditLogWriter> _audit = new();
    private readonly Mock<IPlanBenefitService> _benefits = new();
    private readonly Mock<IPlanUsageService> _usage = new();
    private readonly MyQuotaDto _quota = new();
    private readonly ParentAccountService _sut;

    public ParentAccountServiceTests()
    {
        Account(AdminId, UserRole.Administrator);
        Account(ModeratorId, UserRole.Moderator);
        var quotaService = new Mock<ITokenQuotaService>();
        quotaService.Setup(service => service.GetQuotaForUserAsync(ParentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_quota);
        _benefits.Setup(service => service.GetForUserAsync(ParentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PlanBenefitsDto());
        _sut = new ParentAccountService(_store, _audit.Object, _benefits.Object, _usage.Object, quotaService.Object);
    }

    private UserAccount Account(int id = ParentId, UserRole role = UserRole.User, AccountStatus status = AccountStatus.Active) =>
        _store.Seed(new UserAccount
        {
            Id = id, Role = role, Status = status, CreatedAt = _now, TokenVersion = 1,
            Username = $"parent_{id}", Email = $"family{id}@example.test", FullName = $"Family Name {id}"
        });

    private UserSubscription Cycle(int userId, SubscriptionStatus status, int startOffset, int? limit = null)
    {
        var plan = _store.Seed(new SubscriptionPlan { Name = "Gói Đọc", PlanType = PlanType.Reading });
        var payment = _store.Seed(new PaymentTransaction
        {
            PayerUserId = userId, PlanId = plan.Id, Plan = plan, NewLibraryStoriesLimit = limit
        });
        return _store.Seed(new UserSubscription
        {
            UserId = userId, PlanId = plan.Id, Plan = plan, PaymentId = payment.Id, Payment = payment,
            Status = status, StartAt = _now.AddDays(startOffset), EndAt = _now.AddDays(startOffset + 30)
        });
    }

    private ChildProfile Child(int userId, ChildProfileStatus status = ChildProfileStatus.Active) =>
        _store.Seed(new ChildProfile { OwnerUserId = userId, Status = status });

    [Fact]
    public async Task List_ReturnsOnlyParents()
    {
        Account();
        Account(4);
        Account(5, UserRole.ContentCreator);
        Account(6).IsDeleted = true;

        var result = await _sut.ListAsync(AdminId, null, null, null, 1, 20);

        Assert.Equal(new[] { 4, ParentId }, result.Items.Select(item => item.Id));
    }

    [Theory]
    [InlineData("PARENT_2")]
    [InlineData("FAMILY2@EXAMPLE")]
    [InlineData("NAME 2")]
    public async Task List_SearchMatchesEmailUsernameFullName_CaseInsensitive(string search)
    {
        Account();
        Account(4);
        var result = await _sut.ListAsync(AdminId, null, null, search, 1, 20);
        Assert.Equal(ParentId, Assert.Single(result.Items).Id);
    }

    [Fact]
    public async Task List_FilterByStatusSuspended()
    {
        Account(status: AccountStatus.Suspended);
        Account(4);
        var result = await _sut.ListAsync(AdminId, AccountStatus.Suspended, null, null, 1, 20);
        Assert.Equal(ParentId, Assert.Single(result.Items).Id);
    }

    [Fact]
    public async Task List_FilterByPlanReading()
    {
        Account();
        Account(4);
        Cycle(ParentId, SubscriptionStatus.Active, -3);
        var result = await _sut.ListAsync(AdminId, null, "Reading", null, 1, 20);
        Assert.Equal(ParentId, Assert.Single(result.Items).Id);
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.ListAsync(AdminId, null, "Other", null, 1, 20));
    }

    [Fact]
    public async Task List_PlanFree_IncludesExpiredAndScheduledOnly()
    {
        Account();
        Account(4);
        Account(5);
        Cycle(ParentId, SubscriptionStatus.Expired, -40);
        Cycle(4, SubscriptionStatus.Scheduled, 3);
        Cycle(5, SubscriptionStatus.Active, -3);
        var result = await _sut.ListAsync(AdminId, null, "Free", null, 1, 20);
        Assert.Equal(new[] { 4, ParentId }, result.Items.Select(item => item.Id));
        Assert.All(result.Items, item => Assert.Equal("Free", item.CurrentPlanType));
    }

    [Fact]
    public async Task List_PageSizeCappedAt100()
    {
        for (var id = 10; id < 115; id++)
        {
            Account(id);
        }

        var result = await _sut.ListAsync(AdminId, null, null, null, 1, 500);
        Assert.Equal(100, result.Items.Count);
        Assert.Equal(105, result.TotalCount);
    }

    [Fact]
    public async Task List_SortedByCreatedAtDescThenIdDesc()
    {
        Account().CreatedAt = _now.AddDays(1);
        Account(4);
        Account(5);
        var result = await _sut.ListAsync(AdminId, null, null, null, 1, 20);
        Assert.Equal(new[] { ParentId, 5, 4 }, result.Items.Select(item => item.Id));
    }

    [Fact]
    public async Task List_RowHasCurrentPlanAndChildCount()
    {
        Account();
        var cycle = Cycle(ParentId, SubscriptionStatus.Active, -3);
        for (var index = 0; index < 3; index++)
        {
            Child(ParentId);
        }

        var row = Assert.Single((await _sut.ListAsync(AdminId, null, null, null, 1, 20)).Items);
        Assert.Equal(("Reading", cycle.EndAt, 3), (row.CurrentPlanType, row.CurrentCycleEndAt, row.ChildProfileCount));
    }

    [Theory]
    [InlineData(UserRole.ContentCreator)]
    [InlineData(UserRole.Moderator)]
    public async Task Get_NonParentId_Returns404(UserRole role)
    {
        Account(role: role);
        var error = await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetAsync(AdminId, ParentId));
        Assert.Equal("Không tìm thấy tài khoản phụ huynh", error.Message);
    }

    [Fact]
    public async Task Get_ReturnsRuleForLibraryAndCycles()
    {
        Account();
        var current = Cycle(ParentId, SubscriptionStatus.Active, -3, 60);
        current.Payment!.LibraryLimitRule = LibraryLimitRule.Reads;
        var upcoming = Cycle(ParentId, SubscriptionStatus.Scheduled, 27, 60);
        upcoming.Payment!.LibraryLimitRule = LibraryLimitRule.Reads;
        Cycle(ParentId, SubscriptionStatus.Expired, -33, 24);
        _benefits.Setup(service => service.GetForUserAsync(ParentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PlanBenefitsDto
            {
                LibraryLimitRule = PlanBenefitsDto.ReadsRule, WeeklyNewLibraryStories = 60,
                NewLibraryStoriesPeriod = PlanBenefitsDto.CyclePeriod,
                NewLibraryStoriesPeriodStart = current.StartAt, NewLibraryStoriesResetsAt = current.EndAt
            });
        _usage.Setup(service => service.CountLibraryReadsInPeriodAsync(
            ParentId, current.StartAt, current.EndAt, It.IsAny<CancellationToken>())).ReturnsAsync(8);

        var detail = await _sut.GetAsync(AdminId, ParentId);

        Assert.Equal(("Reads", 8), (detail.LibraryStories.Rule, detail.LibraryStories.Used));
        Assert.Equal("Reads", detail.CurrentCycle!.LibraryLimitRule);
        Assert.Equal("Reads", Assert.Single(detail.UpcomingCycles).LibraryLimitRule);
        Assert.Equal("NewStories", Assert.Single(detail.CycleHistory).LibraryLimitRule);
    }

    [Fact]
    public async Task Get_OpensRuleCountsSessionsAndMapsCycles()
    {
        Account();
        var current = Cycle(ParentId, SubscriptionStatus.Active, -3, 60);
        current.Payment!.LibraryLimitRule = LibraryLimitRule.Opens;
        var upcoming = Cycle(ParentId, SubscriptionStatus.Scheduled, 27, 60);
        upcoming.Payment!.LibraryLimitRule = LibraryLimitRule.Opens;
        Cycle(ParentId, SubscriptionStatus.Expired, -33, 24);
        _benefits.Setup(service => service.GetForUserAsync(ParentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PlanBenefitsDto
            {
                LibraryLimitRule = PlanBenefitsDto.OpensRule, WeeklyNewLibraryStories = 60,
                NewLibraryStoriesPeriod = PlanBenefitsDto.CyclePeriod,
                NewLibraryStoriesPeriodStart = current.StartAt, NewLibraryStoriesResetsAt = current.EndAt
            });
        _usage.Setup(service => service.CountLibraryOpensInPeriodAsync(
            ParentId, current.StartAt, current.EndAt, It.IsAny<CancellationToken>())).ReturnsAsync(8);

        var detail = await _sut.GetAsync(AdminId, ParentId);

        Assert.Equal(("Opens", 8), (detail.LibraryStories.Rule, detail.LibraryStories.Used));
        Assert.Equal("Opens", detail.CurrentCycle!.LibraryLimitRule);
        Assert.Equal("Opens", Assert.Single(detail.UpcomingCycles).LibraryLimitRule);
        Assert.Equal("NewStories", Assert.Single(detail.CycleHistory).LibraryLimitRule);
    }

    [Fact]
    public async Task Get_ReturnsCyclesLibraryAndChildCounts()
    {
        Account();
        var cycle = Cycle(ParentId, SubscriptionStatus.Active, -3, 24);
        Cycle(ParentId, SubscriptionStatus.Scheduled, 27);
        Cycle(ParentId, SubscriptionStatus.Expired, -33);
        Cycle(ParentId, SubscriptionStatus.Expired, -63);
        Child(ParentId);
        Child(ParentId);
        Child(ParentId, ChildProfileStatus.Archived);
        SetupCycleBenefits(cycle, 24);

        var detail = await _sut.GetAsync(AdminId, ParentId);

        Assert.Equal(24, detail.CurrentCycle!.NewLibraryStoriesLimit);
        Assert.Single(detail.UpcomingCycles);
        Assert.Equal(2, detail.CycleHistory.Count);
        Assert.Equal((24, 5, "Cycle"), (detail.LibraryStories.Limit, detail.LibraryStories.Used, detail.LibraryStories.Period));
        Assert.Equal((3, 2), (detail.ChildProfileCount, detail.ActiveChildProfileCount));
        Assert.Same(_quota, detail.AiCredits);
    }

    [Fact]
    public async Task Get_LegacyCycle_LimitIsNull()
    {
        Account();
        SetupCycleBenefits(Cycle(ParentId, SubscriptionStatus.Active, -3), null);
        var detail = await _sut.GetAsync(AdminId, ParentId);
        Assert.Null(detail.CurrentCycle!.NewLibraryStoriesLimit);
        Assert.Null(detail.LibraryStories.Limit);
    }

    [Fact]
    public async Task Get_RecentPaymentsAtMost10_NewestFirst()
    {
        Account();
        var payments = Enumerable.Range(1, 12).Select(index => _store.Seed(new PaymentTransaction
        {
            PayerUserId = ParentId, CreatedAt = _now.AddDays(index)
        })).ToList();

        var detail = await _sut.GetAsync(AdminId, ParentId);
        Assert.Equal(payments.TakeLast(10).Reverse().Select(payment => payment.Id), detail.RecentPayments.Select(payment => payment.Id));
    }

    [Fact]
    public async Task Get_SuspendedShowsLatestLockReason()
    {
        Account(status: AccountStatus.Suspended);
        _store.Seed(new AuditLog
        {
            EntityId = ParentId, EntityType = nameof(UserAccount), Action = "ParentAccountLocked",
            OccurredAt = _now.AddDays(-1), AfterState = """{"reason":"Lý do cũ"}"""
        });
        _store.Seed(new AuditLog
        {
            EntityId = ParentId, EntityType = nameof(UserAccount), Action = "ParentAccountLocked",
            OccurredAt = _now, AfterState = """{"reason":"Lý do mới"}"""
        });

        var detail = await _sut.GetAsync(AdminId, ParentId);
        Assert.Equal(("Lý do mới", _now), (detail.LockReason, detail.LockedAt));
    }

    [Fact]
    public async Task List_FilterByChildren_MostChildrenFirst()
    {
        Account();
        Account(4);
        Account(5);
        Account(6);
        Child(ParentId);
        Child(ParentId);
        Child(4);
        Child(5).IsDeleted = true;

        var with = await _sut.ListAsync(AdminId, null, null, null, 1, 20, hasChildren: true);
        var without = await _sut.ListAsync(AdminId, null, null, null, 1, 20, hasChildren: false);

        Assert.Equal(new[] { ParentId, 4 }, with.Items.Select(item => item.Id));
        Assert.Equal(2, with.TotalCount);
        Assert.Equal(new[] { 6, 5 }, without.Items.Select(item => item.Id));
    }

    [Fact]
    public async Task Get_ListsEachChildOldestFirst()
    {
        Account();
        var second = Child(ParentId, ChildProfileStatus.Archived);
        (second.CreatedAt, second.AgeBand) = (_now, AgeBand.Age_9_10);
        var first = Child(ParentId);
        (first.CreatedAt, first.AgeBand, first.Age) = (_now.AddDays(-1), AgeBand.Age_6_8, 8);
        Child(ParentId).IsDeleted = true;
        Child(4);

        var detail = await _sut.GetAsync(AdminId, ParentId);

        Assert.Equal([new ParentChildProfileDto(8, "Age_6_8", "Active"), new ParentChildProfileDto(null, "Age_9_10", "Archived")],
            detail.ChildProfiles);
        Assert.Equal((2, 1), (detail.ChildProfileCount, detail.ActiveChildProfileCount));
    }

    [Fact]
    public void Dtos_ContainNoChildIdentityFields()
    {
        foreach (var type in new[] { typeof(ParentAccountDto), typeof(ParentAccountDetailDto), typeof(ParentCycleDto) })
        {
            Assert.DoesNotContain(type.GetProperties(), property =>
                property.Name.Contains("Child", StringComparison.OrdinalIgnoreCase)
                && property.Name is not ("ChildProfileCount" or "ActiveChildProfileCount" or "ChildProfiles"));
        }

        // Từng bé chỉ có tuổi và trạng thái: không tên, ảnh, ngày sinh hay ID để tra tiếp.
        Assert.Equal(["Age", "AgeBand", "Status"],
            typeof(ParentChildProfileDto).GetProperties().Select(property => property.Name).Order());
    }

    [Fact]
    public async Task List_CallerWithoutPermission_Denied()
    {
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.ListAsync(ModeratorId, null, null, null, 1, 20));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task Lock_EmptyOrTooLongReason_BadRequest(string? reason)
    {
        var parent = Account();
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.LockAsync(
            AdminId, ParentId, new LockParentAccountRequestDto { Reason = reason ?? new string('a', 501) }));
        Assert.Equal(AccountStatus.Active, parent.Status);
    }

    [Fact]
    public async Task Lock_Active_SuspendsBumpsTokenVersionRevokesRefreshToken()
    {
        var parent = Account();
        var token = _store.Seed(new RefreshToken { UserAccountId = ParentId });
        var otherToken = _store.Seed(new RefreshToken { UserAccountId = ModeratorId });

        var result = await _sut.LockAsync(AdminId, ParentId, LockRequest());

        Assert.Equal((AccountStatus.Suspended, 2), (parent.Status, parent.TokenVersion));
        Assert.Equal("Suspended", result.Status);
        Assert.NotNull(token.RevokedAt);
        Assert.Null(otherToken.RevokedAt);
    }

    [Fact]
    public async Task Lock_EndsEveryChildSessionOfTheFamily_AndNextChildRequestFails()
    {
        Account();
        Account(4);
        var first = Child(ParentId);
        var second = Child(ParentId);
        var otherChild = Child(4);
        var sessions = new[] { Session(first), Session(first), Session(second) };
        var otherSession = Session(otherChild);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IUnitOfWork>(_store);
        services.AddJwtAuthentication(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["JwtSettings:SecretKey"] = new string('x', 64),
            ["JwtSettings:Issuer"] = "test",
            ["JwtSettings:Audience"] = "test",
            ["JwtSettings:ExpiryMinutes"] = "10",
            ["JwtSettings:RefreshTokenExpiryDays"] = "1",
            ["JwtSettings:ChildTokenExpiryMinutes"] = "10"
        }).Build());
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get(JwtBearerDefaults.AuthenticationScheme);

        async Task<AuthenticateResult?> ValidateAsync(ChildSession session)
        {
            var context = new TokenValidatedContext(new DefaultHttpContext { RequestServices = provider },
                new AuthenticationScheme(JwtBearerDefaults.AuthenticationScheme, null, typeof(JwtBearerHandler)), options)
            {
                Principal = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, session.ChildProfileId.ToString()),
                    new Claim("token_type", ServiceExtensions.ChildTokenType),
                    new Claim(ChildSession.SessionClaimType, session.SessionKey)
                }, "Bearer"))
            };
            await options.Events.TokenValidated(context);
            return context.Result;
        }

        Assert.Null((await ValidateAsync(sessions[0]))?.Failure);
        await _sut.LockAsync(AdminId, ParentId, LockRequest());

        Assert.All(sessions, session => Assert.True(session.IsDeleted));
        Assert.False(otherSession.IsDeleted);
        foreach (var session in sessions)
        {
            Assert.NotNull((await ValidateAsync(session))?.Failure);
        }
        Assert.Null((await ValidateAsync(otherSession))?.Failure);
    }

    [Fact]
    public async Task Lock_KeepsEasyLoginCredentials()
    {
        Account();
        var child = Child(ParentId);
        var credential = _store.Seed(new ChildAccessCredential { ChildProfileId = child.Id, EasyLoginSecretHash = "stored-hash" });

        await _sut.LockAsync(AdminId, ParentId, LockRequest());

        Assert.Null(credential.RevokedAt);
        Assert.Equal("stored-hash", credential.EasyLoginSecretHash);
        Assert.Equal(ChildProfileStatus.Active, child.Status);
    }

    [Fact]
    public async Task Lock_DoesNotTouchPaymentsOrSubscriptions()
    {
        Account();
        var cycle = Cycle(ParentId, SubscriptionStatus.Active, -3);
        var pending = _store.Seed(new PaymentTransaction { PayerUserId = ParentId, Status = PaymentStatus.Pending });
        var interval = (cycle.StartAt, cycle.EndAt);

        await _sut.LockAsync(AdminId, ParentId, LockRequest());

        Assert.Equal(PaymentStatus.Pending, pending.Status);
        Assert.Equal(SubscriptionStatus.Active, cycle.Status);
        Assert.Equal(interval, (cycle.StartAt, cycle.EndAt));
    }

    [Fact]
    public async Task Lock_WritesAuditWithReasonAndEndedSessions()
    {
        Account();
        var child = Child(ParentId);
        Session(child);
        Session(child);
        Session(child);

        await _sut.LockAsync(AdminId, ParentId, new LockParentAccountRequestDto { Reason = "  Lý do khóa  " });

        var invocation = Assert.Single(_audit.Invocations);
        Assert.Equal(new object[] { AdminId, "ParentAccountLocked", nameof(UserAccount), ParentId }, invocation.Arguments.Take(4));
        var after = JsonSerializer.SerializeToElement(invocation.Arguments[5]);
        Assert.Equal("Lý do khóa", after.GetProperty("reason").GetString());
        Assert.Equal(3, after.GetProperty("endedChildSessions").GetInt32());
    }

    [Fact]
    public async Task Lock_AlreadySuspended_Conflict()
    {
        Account(status: AccountStatus.Suspended);
        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.LockAsync(AdminId, ParentId, LockRequest()));
        Assert.Equal("Tài khoản phụ huynh này đã bị khóa.", error.Message);
    }

    [Fact]
    public async Task Lock_Registered_Conflict()
    {
        Account(status: AccountStatus.Registered);
        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.LockAsync(AdminId, ParentId, LockRequest()));
        Assert.Equal("Chỉ khóa được tài khoản đang hoạt động.", error.Message);
    }

    [Theory]
    [InlineData(UserRole.ContentCreator)]
    [InlineData(UserRole.Moderator)]
    public async Task Lock_NonParentId_Returns404_AndLeavesAccountUntouched(UserRole role)
    {
        var account = Account(role: role);
        var error = await Assert.ThrowsAsync<NotFoundException>(() => _sut.LockAsync(AdminId, ParentId, LockRequest()));
        Assert.Equal("Không tìm thấy tài khoản phụ huynh", error.Message);
        Assert.Equal((AccountStatus.Active, 1), (account.Status, account.TokenVersion));
        Assert.Empty(_audit.Invocations);
    }

    [Fact]
    public async Task Lock_CallerWithoutPermission_Denied()
    {
        var parent = Account();
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.LockAsync(ModeratorId, ParentId, LockRequest()));
        Assert.Equal(AccountStatus.Active, parent.Status);
    }

    [Fact]
    public async Task Unlock_Suspended_ActivatesAndAudits()
    {
        var parent = Account(status: AccountStatus.Suspended);
        var session = Session(Child(ParentId));
        session.IsDeleted = true;

        var result = await _sut.UnlockAsync(AdminId, ParentId);

        Assert.Equal(AccountStatus.Active, parent.Status);
        Assert.Equal("Active", result.Status);
        Assert.True(session.IsDeleted);
        _audit.Verify(audit => audit.LogAsync(AdminId, "ParentAccountUnlocked", nameof(UserAccount), ParentId,
            It.IsAny<object>(), It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Unlock_Active_Conflict()
    {
        Account();
        var error = await Assert.ThrowsAsync<ConflictException>(() => _sut.UnlockAsync(AdminId, ParentId));
        Assert.Equal("Tài khoản phụ huynh này không bị khóa.", error.Message);
    }

    private static LockParentAccountRequestDto LockRequest() => new() { Reason = "Lý do khóa" };

    private ChildSession Session(ChildProfile child) => _store.Seed(new ChildSession
    {
        ChildProfileId = child.Id, SessionKey = Guid.NewGuid().ToString(), LastActivityAt = DateTime.UtcNow
    });


    private void SetupCycleBenefits(UserSubscription cycle, int? limit)
    {
        _benefits.Setup(service => service.GetForUserAsync(ParentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PlanBenefitsDto
            {
                WeeklyNewLibraryStories = limit, NewLibraryStoriesPeriod = PlanBenefitsDto.CyclePeriod,
                NewLibraryStoriesPeriodStart = cycle.StartAt, NewLibraryStoriesResetsAt = cycle.EndAt
            });
        _usage.Setup(service => service.CountNewLibraryStoriesInPeriodAsync(
            ParentId, cycle.StartAt, cycle.EndAt, It.IsAny<CancellationToken>())).ReturnsAsync(5);
    }
}
