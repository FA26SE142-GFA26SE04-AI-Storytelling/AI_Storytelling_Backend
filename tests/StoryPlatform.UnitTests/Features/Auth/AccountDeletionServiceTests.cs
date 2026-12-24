using System.Linq.Expressions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StoryPlatform.Application.Abstractions.Communication;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Abstractions.Security;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Auth.DTOs;
using StoryPlatform.Application.Features.Auth.Services;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Sessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Auth;

public class AccountDeletionServiceTests
{
    [Fact]
    public async Task DeleteAccountAsync_ReflectionPurgeFailure_DoesNotFailDeletion()
    {
        SetupUser();
        SetupOwnedProfiles(new ChildProfile { Id = 5, OwnerUserId = 1, Nickname = "Bin", Status = ChildProfileStatus.Active });
        _storyReflections.Setup(s => s.PurgeChildAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("storage down"));

        await _sut.DeleteAccountAsync(1, new DeleteAccountRequestDto { CurrentPassword = "Pass@123", DeleteChildProfiles = true });

        _storySummaries.Verify(s => s.PurgeChildAsync(5, It.IsAny<CancellationToken>()), Times.Once);
        _unitOfWork.Verify(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
    }
    private readonly Mock<IGenericRepository<UserAccount>> _userRepo = new();
    private readonly Mock<IGenericRepository<ChildProfile>> _profileRepo = new();
    private readonly Mock<IGenericRepository<PaymentTransaction>> _paymentRepo = new();
    private readonly Mock<IGenericRepository<RefreshToken>> _refreshRepo = new();
    private readonly Mock<IGenericRepository<UserSubscription>> _subscriptionRepo = new();
    private readonly Mock<IGenericRepository<CreditLot>> _creditLotRepo = new();
    private readonly List<UserSubscription> _subscriptions = [];
    private readonly List<CreditLot> _creditLots = [];
    private readonly Mock<IUnitOfWork> _unitOfWork = new();
    private readonly Mock<IPasswordHasher> _passwordHasher = new();
    private readonly Mock<IChildProfileEraser> _eraser = new();
    private readonly Mock<IChildSessionRevoker> _childSessionRevoker = new();
    private readonly Mock<IEmailSender> _emailSender = new();
    private readonly Mock<IAuditLogWriter> _auditLogWriter = new();
    private readonly Mock<IParentStorySummaryService> _storySummaries = new();
    private readonly Mock<IParentReadAloudRecordingService> _readAloudRecordings = new();
    private readonly Mock<IParentStoryReflectionService> _storyReflections = new();
    private readonly Mock<StoryPlatform.Application.Features.ParentCommunity.IParentCommunityAccountCleanup> _communityShares = new();
    private readonly AccountDeletionService _sut;

    public AccountDeletionServiceTests()
    {
        _unitOfWork.Setup(u => u.Repository<UserAccount>()).Returns(_userRepo.Object);
        _unitOfWork.Setup(u => u.Repository<ChildProfile>()).Returns(_profileRepo.Object);
        _unitOfWork.Setup(u => u.Repository<PaymentTransaction>()).Returns(_paymentRepo.Object);
        _unitOfWork.Setup(u => u.Repository<RefreshToken>()).Returns(_refreshRepo.Object);
        SetupOwnedProfiles();
        _communityShares.Setup(s => s.GetSummaryAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(new StoryPlatform.Application.Features.ParentCommunity.ParentCommunityAccountSummary(0, 0));
        _communityShares.Setup(s => s.CleanUpAsync(It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<long?>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _paymentRepo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<PaymentTransaction, bool>>>(), null,
            It.IsAny<CancellationToken>())).ReturnsAsync(new List<PaymentTransaction>());
        _refreshRepo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<RefreshToken, bool>>>(), null,
            It.IsAny<CancellationToken>())).ReturnsAsync(new List<RefreshToken>());
        _unitOfWork.Setup(u => u.Repository<UserSubscription>()).Returns(_subscriptionRepo.Object);
        _unitOfWork.Setup(u => u.Repository<CreditLot>()).Returns(_creditLotRepo.Object);
        _subscriptionRepo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<UserSubscription, bool>>>(), null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Expression<Func<UserSubscription, bool>> predicate, string? _, CancellationToken _) =>
                _subscriptions.Where(predicate.Compile()).ToList());
        _creditLotRepo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<CreditLot, bool>>>(), null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Expression<Func<CreditLot, bool>> predicate, string? _, CancellationToken _) =>
                _creditLots.Where(predicate.Compile()).ToList());
        _passwordHasher.Setup(p => p.VerifyPassword("Pass@123", "stored-hash")).Returns(true);
        _passwordHasher.Setup(p => p.HashPassword(It.IsAny<string>())).Returns("random-hash");
        _sut = new AccountDeletionService(_unitOfWork.Object, _passwordHasher.Object, _eraser.Object,
            _childSessionRevoker.Object, _emailSender.Object, _auditLogWriter.Object, _storySummaries.Object, _readAloudRecordings.Object, _storyReflections.Object,
            _communityShares.Object, NullLogger<AccountDeletionService>.Instance);
    }

    [Fact]
    public async Task DeleteAccountAsync_Confirmed_PurgesStorySummaryAudioOfEveryErasedChild()
    {
        SetupUser();
        SetupOwnedProfiles(
            new ChildProfile { Id = 5, OwnerUserId = 1, Nickname = "Bin", Status = ChildProfileStatus.Active },
            new ChildProfile { Id = 6, OwnerUserId = 1, Nickname = "Na", Status = ChildProfileStatus.Archived });

        await _sut.DeleteAccountAsync(1,
            new DeleteAccountRequestDto { CurrentPassword = "Pass@123", DeleteChildProfiles = true });

        _storySummaries.Verify(s => s.PurgeChildAsync(5, It.IsAny<CancellationToken>()), Times.Once);
        _storySummaries.Verify(s => s.PurgeChildAsync(6, It.IsAny<CancellationToken>()), Times.Once);
        _readAloudRecordings.Verify(s => s.PurgeChildAsync(5, It.IsAny<CancellationToken>()), Times.Once);
        _readAloudRecordings.Verify(s => s.PurgeChildAsync(6, It.IsAny<CancellationToken>()), Times.Once);
        _storyReflections.Verify(s => s.PurgeChildAsync(5, It.IsAny<CancellationToken>()), Times.Once);
        _storyReflections.Verify(s => s.PurgeChildAsync(6, It.IsAny<CancellationToken>()), Times.Once);

        _unitOfWork.Verify(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>Hồ sơ bé tạo ngay trước khi lấy khóa: đã xóa thì cũng phải dọn ghi âm và ghi nhật ký.</summary>
    [Fact]
    public async Task DeleteAccountAsync_PurgesProfileThatAppearedBeforeTheLock()
    {
        SetupUser();
        var first = new ChildProfile { Id = 5, OwnerUserId = 1, Nickname = "Bin", Status = ChildProfileStatus.Active };
        SetupOwnedProfiles(first);
        _communityShares.Setup(s => s.LockAsync(1, It.IsAny<CancellationToken>()))
            .Callback(() => SetupOwnedProfiles(first, new ChildProfile { Id = 6, OwnerUserId = 1, Nickname = "Na", Status = ChildProfileStatus.Draft }))
            .Returns(Task.CompletedTask);

        await _sut.DeleteAccountAsync(1, new DeleteAccountRequestDto { CurrentPassword = "Pass@123", DeleteChildProfiles = true });

        _storySummaries.Verify(s => s.PurgeChildAsync(6, It.IsAny<CancellationToken>()), Times.Once);
        _auditLogWriter.Verify(a => a.LogAsync(1, "DELETE_CHILD_PROFILE_WITH_ACCOUNT", nameof(ChildProfile), 6,
            It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>Phụ huynh chưa đồng ý xóa hồ sơ bé nào thì hồ sơ vừa xuất hiện không được xóa theo.</summary>
    [Fact]
    public async Task DeleteAccountAsync_NewProfileWithoutConsent_IsRejected()
    {
        var user = SetupUser();
        _communityShares.Setup(s => s.LockAsync(1, It.IsAny<CancellationToken>()))
            .Callback(() => SetupOwnedProfiles(new ChildProfile { Id = 6, OwnerUserId = 1, Nickname = "Na", Status = ChildProfileStatus.Active }))
            .Returns(Task.CompletedTask);

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.DeleteAccountAsync(1, new DeleteAccountRequestDto { CurrentPassword = "Pass@123" }));

        Assert.False(user.IsDeleted);
    }

    [Fact]
    public async Task DeleteAccountAsync_StillSucceeds_WhenStorySummaryPurgeFails()
    {
        var user = SetupUser();
        SetupOwnedProfiles(new ChildProfile { Id = 5, OwnerUserId = 1, Nickname = "Bin", Status = ChildProfileStatus.Active });
        _storySummaries.Setup(s => s.PurgeChildAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("storage down"));

        await _sut.DeleteAccountAsync(1,
            new DeleteAccountRequestDto { CurrentPassword = "Pass@123", DeleteChildProfiles = true });

        Assert.True(user.IsDeleted);
        _unitOfWork.Verify(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DeleteAccountAsync_WrongPassword_DoesNotPurgeStorySummaries()
    {
        SetupUser();
        SetupOwnedProfiles(new ChildProfile { Id = 5, OwnerUserId = 1, Nickname = "Bin", Status = ChildProfileStatus.Active });

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.DeleteAccountAsync(1,
            new DeleteAccountRequestDto { CurrentPassword = "wrong", DeleteChildProfiles = true }));

        _storySummaries.Verify(s => s.PurgeChildAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DeleteAccountAsync_WrongPassword_ThrowsBeforeTransaction()
    {
        var user = SetupUser();
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.DeleteAccountAsync(1,
            new DeleteAccountRequestDto { CurrentPassword = "wrong" }));
        Assert.False(user.IsDeleted);
        _unitOfWork.Verify(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DeleteAccountAsync_ActiveChildWithoutConfirmation_ThrowsBadRequest()
    {
        SetupUser();
        SetupOwnedProfiles(new ChildProfile { Id = 5, OwnerUserId = 1, Nickname = "Bin", Status = ChildProfileStatus.Active });
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.DeleteAccountAsync(1,
            new DeleteAccountRequestDto { CurrentPassword = "Pass@123", DeleteChildProfiles = false }));
        _eraser.Verify(e => e.EraseAsync(It.IsAny<ChildProfile>(), It.IsAny<int>(), It.IsAny<DateTime>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DeleteAccountAsync_Confirmed_ErasesEveryChildAndKeepsStories()
    {
        var user = SetupUser();
        var active = new ChildProfile { Id = 5, OwnerUserId = 1, Nickname = "Bin", Status = ChildProfileStatus.Active };
        var archived = new ChildProfile { Id = 6, OwnerUserId = 1, Nickname = "Na", Status = ChildProfileStatus.Archived };
        SetupOwnedProfiles(active, archived);
        await _sut.DeleteAccountAsync(1,
            new DeleteAccountRequestDto { CurrentPassword = "Pass@123", DeleteChildProfiles = true });
        _eraser.Verify(e => e.EraseAsync(active, 1, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Once);
        _eraser.Verify(e => e.EraseAsync(archived, 1, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Once);
        _unitOfWork.Verify(u => u.Repository<Story>(), Times.Never);
        _unitOfWork.Verify(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
        Assert.True(user.IsDeleted);
    }

    [Fact]
    public async Task GetPreviewAsync_ListsAllOwnedProfiles()
    {
        SetupUser();
        SetupOwnedProfiles(new ChildProfile { Id = 5, OwnerUserId = 1, Status = ChildProfileStatus.Active },
            new ChildProfile { Id = 6, OwnerUserId = 1, Status = ChildProfileStatus.Draft });
        Assert.Equal(new[] { 5, 6 }, (await _sut.GetPreviewAsync(1)).ChildProfiles.Select(p => p.Id));
    }

    [Fact]
    public async Task DeleteAccountAsync_NonUser_ThrowsForbidden()
    {
        SetupUser(UserRole.Administrator);
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.DeleteAccountAsync(1,
            new DeleteAccountRequestDto { CurrentPassword = "Pass@123" }));
        _unitOfWork.Verify(u => u.BeginTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DeleteAccountAsync_Valid_AnonymizesAndRevokesInOneTransaction()
    {
        var user = SetupUser();
        var pending = new PaymentTransaction { Id = 70, PayerUserId = 1, Status = PaymentStatus.Pending };
        _paymentRepo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<PaymentTransaction, bool>>>(), null,
            It.IsAny<CancellationToken>())).ReturnsAsync(new List<PaymentTransaction> { pending });
        var token = new RefreshToken { Id = 1, UserAccountId = 1 };
        _refreshRepo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<RefreshToken, bool>>>(), null,
            It.IsAny<CancellationToken>())).ReturnsAsync(new List<RefreshToken> { token });

        await _sut.DeleteAccountAsync(1, new DeleteAccountRequestDto { CurrentPassword = "Pass@123" });

        Assert.Equal(PaymentStatus.Expired, pending.Status);
        Assert.NotNull(token.RevokedAt);
        _childSessionRevoker.Verify(r => r.RevokeBySupervisorAsync(1, null, It.IsAny<CancellationToken>()), Times.Once);
        Assert.True(user.IsDeleted);
        Assert.StartsWith("deleted-", user.Email);
        Assert.StartsWith("deleted-", user.Username);
        Assert.Null(user.AvatarUrl);
        Assert.Equal("random-hash", user.PasswordHash);
        _unitOfWork.Verify(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
        _emailSender.Verify(e => e.SendAccountSecurityChangedEmailAsync("parent@example.com", "Nguyen Van A",
            AccountSecurityChange.AccountDeleted, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DeleteAccountAsync_CancelsSubscriptionsAndCreditLots()
    {
        SetupUser();
        var now = DateTime.UtcNow;
        UserSubscription Subscription(int id, int userId, SubscriptionStatus status) => new()
        {
            Id = id, UserId = userId, PlanId = 3, Status = status, StartAt = now.AddDays(-5), EndAt = now.AddDays(25), PaymentId = id
        };
        var active = Subscription(1, 1, SubscriptionStatus.Active);
        var scheduled = Subscription(2, 1, SubscriptionStatus.Scheduled);
        var oldExpired = Subscription(3, 1, SubscriptionStatus.Expired);
        var otherUsers = Subscription(4, 2, SubscriptionStatus.Active);
        _subscriptions.AddRange([active, scheduled, oldExpired, otherUsers]);
        var cycleLot = new CreditLot { Id = 1, UserId = 1, Source = CreditSource.Cycle, Total = 4, Remaining = 3 };
        var trialLot = new CreditLot { Id = 2, UserId = 1, Source = CreditSource.Trial, Total = 1, Remaining = 0 };
        var otherUsersLot = new CreditLot { Id = 3, UserId = 2, Source = CreditSource.Legacy, Total = 5, Remaining = 5 };
        _creditLots.AddRange([cycleLot, trialLot, otherUsersLot]);

        await _sut.DeleteAccountAsync(1, new DeleteAccountRequestDto { CurrentPassword = "Pass@123" });

        Assert.All(new[] { active, scheduled }, item =>
        {
            Assert.Equal(SubscriptionStatus.Expired, item.Status);
            Assert.True(item.IsDeleted);
            Assert.NotNull(item.UpdatedAt);
        });
        Assert.False(oldExpired.IsDeleted);
        Assert.Null(oldExpired.UpdatedAt);
        Assert.Equal((SubscriptionStatus.Active, false), (otherUsers.Status, otherUsers.IsDeleted));
        Assert.True(cycleLot.IsDeleted);
        Assert.True(trialLot.IsDeleted);
        Assert.False(otherUsersLot.IsDeleted);
    }

    [Fact]
    public async Task DeleteAccountAsync_SaveFails_RollsBackWithoutEmail()
    {
        SetupUser();
        _unitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("db down"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _sut.DeleteAccountAsync(1,
            new DeleteAccountRequestDto { CurrentPassword = "Pass@123" }));

        _unitOfWork.Verify(u => u.RollbackTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
        _unitOfWork.Verify(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
        _emailSender.Verify(e => e.SendAccountSecurityChangedEmailAsync(It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<AccountSecurityChange>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private UserAccount SetupUser(UserRole role = UserRole.User)
    {
        var user = new UserAccount { Id = 1, Username = "parent_a", Email = "parent@example.com",
            FullName = "Nguyen Van A", PasswordHash = "stored-hash", Role = role,
            Status = AccountStatus.Active, AvatarUrl = "https://cdn.example.com/a.png" };
        _userRepo.Setup(r => r.GetByIdAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        return user;
    }

    private void SetupOwnedProfiles(params ChildProfile[] profiles) =>
        _profileRepo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<ChildProfile, bool>>>(), null,
            It.IsAny<CancellationToken>())).ReturnsAsync(profiles.ToList());
    [Fact]
    public async Task DeleteAccountAsync_ReadAloudPurgeFailure_DoesNotFailDeletion()
    {
        SetupUser();
        SetupOwnedProfiles(new ChildProfile { Id = 5, OwnerUserId = 1, Nickname = "Bin", Status = ChildProfileStatus.Active });
        _readAloudRecordings.Setup(s => s.PurgeChildAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("storage down"));

        await _sut.DeleteAccountAsync(1, new DeleteAccountRequestDto { CurrentPassword = "Pass@123", DeleteChildProfiles = true });

        _storySummaries.Verify(s => s.PurgeChildAsync(5, It.IsAny<CancellationToken>()), Times.Once);
        _unitOfWork.Verify(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
    }
}
