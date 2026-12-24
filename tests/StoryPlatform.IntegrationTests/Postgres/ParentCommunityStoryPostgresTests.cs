using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Services;
using StoryPlatform.Application.Features.CreatorAuthoring;
using StoryPlatform.Application.Features.CreatorPayouts.DTOs;
using StoryPlatform.Application.Features.CreatorPayouts.Services;
using StoryPlatform.Application.Features.Notifications.Services;
using StoryPlatform.Application.Features.ParentCommunity;
using StoryPlatform.Application.Features.TokenQuota.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.Persistence;
using StoryPlatform.Infrastructure.Persistence.Repositories;
using Xunit;

namespace StoryPlatform.IntegrationTests.Postgres;

/// <summary>Khóa advisory chỉ có trên PostgreSQL thật: hai lệnh song song chỉ được tạo một bản chia sẻ.</summary>
public sealed class ParentCommunityStoryPostgresTests(AuthoringGuidePostgresFixture fixture) : IClassFixture<AuthoringGuidePostgresFixture>
{
    [PostgresFact]
    public async Task Concurrent_creates_make_one_share()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        int sourceId;
        await using (var db = new ApplicationDbContext(database.Options))
        {
            var story = new Story
            {
                AuthorUserId = database.ParentUserId, Scope = StoryScope.Parent, Source = StorySource.Manual,
                CreateOperationId = "source", Title = "Chú ếch", Language = "vi", AuthoringLastVersionNo = 1
            };
            db.Stories.Add(story);
            await db.SaveChangesAsync();
            var version = new StoryVersion { StoryId = story.Id, VersionNo = 1, IsCurrent = true, Title = "Chú ếch", Content = "Ếch con." };
            version.AuthoringMetadata.StoryId = story.Id;
            db.StoryVersions.Add(version);
            await db.SaveChangesAsync();
            sourceId = story.Id;
        }

        var results = await Task.WhenAll(Enumerable.Range(1, 2).Select(n => CreateAsync("op-" + n)));

        Assert.Single(results, x => x is null);
        Assert.Single(results, x => x == "COMMUNITY_SHARE_EXISTS");
        await using var check = new ApplicationDbContext(database.Options);
        Assert.Equal(1, await check.Stories.CountAsync(x => x.SourceStoryId == sourceId));

        async Task<string?> CreateAsync(string operationId)
        {
            await using var context = new ApplicationDbContext(database.Options);
            await using var uow = new UnitOfWork(context);
            var service = new ParentCommunityStoryService(uow, new CreatorAuthoringOptions(), new AuditLogWriter(uow),
                submissions: null!);
            try
            {
                await service.CreateAsync(database.ParentUserId, new(sourceId, operationId, "Mô tả", "Tự viết", "Của tôi"));
                return null;
            }
            catch (ConflictException ex) { return ex.ErrorCode; }
        }
    }

    /// <summary>Admin ghi nhận chi và phụ huynh xóa tài khoản cùng lúc: khóa tài khoản buộc hai lệnh chạy lần lượt.</summary>
    [PostgresFact]
    public async Task Payout_and_deletion_are_serialized()
    {
        await using var database = await fixture.CreateDatabaseAsync();
        int adminId;
        var parentId = database.ParentUserId;
        await using (var db = new ApplicationDbContext(database.Options))
        {
            var admin = new UserAccount
            {
                Username = "admin_x", Email = "admin_x@example.test", FullName = "Admin", PasswordHash = "x",
                Role = UserRole.Administrator, Status = AccountStatus.Active
            };
            db.Add(admin);
            db.Add(new CreatorBalanceEntry { CreatorUserId = parentId, Type = CreatorBalanceEntryType.PeriodEarning, AmountVnd = 300_000 });
            db.Add(new CreatorPayoutAccount { CreatorUserId = parentId, BankName = "VCB", AccountNumber = "123456789", AccountHolderName = "PH" });
            db.Add(new Story { AuthorUserId = parentId, Scope = StoryScope.Creator, Title = "Bản chia sẻ", Language = "vi", Status = StoryStatus.Ready, IsPublished = true });
            await db.SaveChangesAsync();
            adminId = admin.Id;
        }

        var outcomes = await Task.WhenAll(PayAsync(), CleanUpAsync());

        await using var check = new ApplicationDbContext(database.Options);
        var balance = await check.Set<CreatorBalanceEntry>().Where(x => x.CreatorUserId == parentId).SumAsync(x => x.AmountVnd);
        Assert.Equal(outcomes[0] ? 0 : 300_000, balance);
        Assert.False(await check.Set<CreatorPayoutAccount>().IgnoreQueryFilters().AnyAsync(x => x.CreatorUserId == parentId));
        Assert.False(await check.Stories.AnyAsync(x => x.AuthorUserId == parentId && x.IsPublished));

        async Task<bool> PayAsync()
        {
            await using var context = new ApplicationDbContext(database.Options);
            await using var uow = new UnitOfWork(context);
            var service = new CreatorPayoutService(uow, null!, new AuditLogWriter(uow), new NotificationService(uow, publisher: null!));
            try
            {
                await service.MarkPaidAsync(adminId, parentId, new MarkCreatorPayoutPaidRequestDto
                {
                    AmountVnd = 300_000, BankTransactionCode = "FT1", TransferredOn = DateTime.UtcNow.Date.AddDays(-1),
                    ExpectedBankName = "VCB", ExpectedAccountNumber = "123456789", ExpectedAccountHolderName = "PH"
                });
                return true;
            }
            catch (ConflictException) { return false; }
        }

        async Task<bool> CleanUpAsync()
        {
            await using var context = new ApplicationDbContext(database.Options);
            await using var uow = new UnitOfWork(context);
            var cleanup = new ParentCommunityAccountCleanup(uow, new TokenQuotaService(uow), new AuditLogWriter(uow),
                NullLogger<ParentCommunityAccountCleanup>.Instance);
            await uow.BeginTransactionAsync();
            await cleanup.LockAsync(parentId);
            await cleanup.CleanUpAsync(parentId, forfeitBalance: true, DateTime.UtcNow);
            await uow.CommitTransactionAsync();
            return true;
        }
    }
}
