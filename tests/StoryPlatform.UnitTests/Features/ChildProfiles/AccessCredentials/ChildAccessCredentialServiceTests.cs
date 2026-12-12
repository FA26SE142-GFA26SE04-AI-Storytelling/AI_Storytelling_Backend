using System.Buffers.Text;
using System.Linq.Expressions;
using System.Text.Json;
using Moq;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Abstractions.Security;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Security;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.AccessCredentials.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.AccessCredentials.Services;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime;
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.DTOs;
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Interfaces;
using StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildProfiles.AccessCredentials;

public partial class ChildAccessCredentialServiceTests
{
    private const string ClientKey = "203.0.113.7";

    private readonly Mock<IGenericRepository<ChildAccessCredential>> _credentialRepo = new();
    private readonly Mock<IGenericRepository<ChildSession>> _sessionRepo = new();
    private readonly Mock<IGenericRepository<ChildProfile>> _profileRepo = new();
    private readonly Mock<IGenericRepository<UserAccount>> _ownerRepo = new();
    private readonly UserAccount _owner = new() { Id = 2, Status = AccountStatus.Active };
    private readonly Mock<IGenericRepository<RefreshToken>> _refreshTokenRepo = new();
    private readonly Mock<IGenericRepository<Story>> _storyRepo = new();
    private readonly Mock<IGenericRepository<StoryVersion>> _versionRepo = new();
    private readonly Mock<IGenericRepository<ChildRoadmapItem>> _roadmapItemRepo = new();
    private readonly Mock<IChildRoadmapEligibility> _eligibility = new();
    private readonly Mock<IUnitOfWork> _unitOfWork = new();
    private readonly Mock<IChildProfileAccessGuard> _guard = new();
    private readonly Mock<IJwtTokenGenerator> _jwtTokenGenerator = new();
    private readonly Mock<IClientAttemptLimiter> _limiter = new();
    private readonly Mock<IAuditLogWriter> _auditLogWriter = new();
    private readonly List<(int? Actor, string Action, string EntityType, int EntityId, string? Before, string? After)> _audits = new();
    private readonly ChildAccessCredentialService _sut;

    public ChildAccessCredentialServiceTests()
    {
        _unitOfWork.Setup(u => u.Repository<ChildAccessCredential>()).Returns(_credentialRepo.Object);
        _unitOfWork.Setup(u => u.Repository<ChildSession>()).Returns(_sessionRepo.Object);
        _unitOfWork.Setup(u => u.Repository<ChildProfile>()).Returns(_profileRepo.Object);
        _unitOfWork.Setup(u => u.Repository<UserAccount>()).Returns(_ownerRepo.Object);
        _ownerRepo.Setup(r => r.GetByIdAsync((object)2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(_owner);
        _unitOfWork.Setup(u => u.Repository<RefreshToken>()).Returns(_refreshTokenRepo.Object);
        _unitOfWork.Setup(u => u.Repository<Story>()).Returns(_storyRepo.Object);
        _unitOfWork.Setup(u => u.Repository<StoryVersion>()).Returns(_versionRepo.Object);
        _unitOfWork.Setup(u => u.Repository<ChildRoadmapItem>()).Returns(_roadmapItemRepo.Object);
        _profileRepo.Setup(r => r.GetByIdAsync(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildProfile { Id = 1, OwnerUserId = 2, Status = ChildProfileStatus.Active });
        _jwtTokenGenerator.Setup(generator => generator.ChildTokenExpiresInSeconds).Returns(14400);
        _auditLogWriter.Setup(w => w.LogAsync(
                It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(),
                It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()))
            .Callback<int?, string, string, int, object?, object?, CancellationToken>(
                (actor, action, entityType, entityId, before, after, _) => _audits.Add((
                    actor, action, entityType, entityId,
                    before == null ? null : JsonSerializer.Serialize(before),
                    after == null ? null : JsonSerializer.Serialize(after))))
            .Returns(Task.CompletedTask);
        _sut = new ChildAccessCredentialService(
            _unitOfWork.Object, _guard.Object, _jwtTokenGenerator.Object, _limiter.Object,
            _auditLogWriter.Object, _eligibility.Object, _protector);
    }

    private readonly FakeSecretProtector _protector = new();

    [Fact]
    public async Task GetMySessionProfileAsync_ListsDisabledChildFeatures()
    {
        var features = new Mock<StoryPlatform.Application.Features.ChildProfiles.Safety.Interfaces.IChildFeatureService>();
        features.Setup(f => f.GetDisabledAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(["child.quiz", "child.rewards"]);
        var sut = new ChildAccessCredentialService(
            _unitOfWork.Object, _guard.Object, _jwtTokenGenerator.Object, _limiter.Object,
            _auditLogWriter.Object, _eligibility.Object, _protector, childFeatures: features.Object);

        var profile = await sut.GetMySessionProfileAsync(1);

        Assert.Equal(["child.quiz", "child.rewards"], profile.DisabledFeatures);
    }

    [Fact]
    public async Task GetMySessionProfileAsync_WithoutFeatureService_DisablesNothing()
    {
        var profile = await _sut.GetMySessionProfileAsync(1);
        Assert.Empty(profile.DisabledFeatures);
    }

    /// <summary>Mã hóa giả, đảo ngược được, để kiểm service lưu / trả đúng bản mã hóa.</summary>
    private sealed class FakeSecretProtector : IEasyLoginSecretProtector
    {
        public bool Broken { get; set; }
        public string Protect(string secret) => "enc:" + secret;
        public string? TryUnprotect(string protectedSecret) =>
            !Broken && protectedSecret.StartsWith("enc:") ? protectedSecret[4..] : null;
    }

    // ---------- CreateOrRegenerateEasyLoginAsync ----------

    [Fact]
    public async Task CreateOrRegenerateEasyLoginAsync_WithoutManageSafetyPermission_StopsBeforeWrite()
    {
        _guard.Setup(g => g.EnsureOwnerAsync(
                1, 3, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ForbiddenException("Không có quyền."));

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.CreateOrRegenerateEasyLoginAsync(1, 3));

        _credentialRepo.Verify(r => r.AddAsync(
            It.IsAny<ChildAccessCredential>(), It.IsAny<CancellationToken>()), Times.Never);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
        Assert.Empty(_audits);
    }

    [Fact]
    public async Task CreateOrRegenerateEasyLoginAsync_NoCredential_CreatesCredentialAndStoresOnlyHash()
    {
        AllowManageSafety();
        SetupCredentials();
        ChildAccessCredential? added = null;
        _credentialRepo.Setup(r => r.AddAsync(
                It.IsAny<ChildAccessCredential>(), It.IsAny<CancellationToken>()))
            .Callback<ChildAccessCredential, CancellationToken>((value, _) => added = value)
            .ReturnsAsync((ChildAccessCredential value, CancellationToken _) => value);

        var result = await _sut.CreateOrRegenerateEasyLoginAsync(1, 2);

        Assert.NotNull(added);
        Assert.Equal(1, added!.ChildProfileId);
        Assert.Equal(2, added.CreatedByUserId);
        Assert.Equal(ChildAccessCredentialService.DefaultAvatarId, added.AvatarId);
        Assert.Equal(TokenHasher.Hash(result.Secret), added.EasyLoginSecretHash);
        Assert.NotEqual(result.Secret, added.EasyLoginSecretHash);
        Assert.NotNull(added.EasyLoginCreatedAt);
        Assert.Equal(added.EasyLoginCreatedAt, result.CreatedAt);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);

        var createAudit = Assert.Single(_audits);
        Assert.Equal(2, createAudit.Actor);
        Assert.Equal("CREATE_EASY_LOGIN", createAudit.Action);
        Assert.Equal(nameof(ChildAccessCredential), createAudit.EntityType);
        Assert.Contains("\"childProfileId\":1", createAudit.After);
        Assert.DoesNotContain(result.Secret, createAudit.After);
        Assert.DoesNotContain(added.EasyLoginSecretHash!, createAudit.After);
    }

    [Fact]
    public async Task CreateOrRegenerateEasyLoginAsync_StoresProtectedSecretForParentToViewAgain()
    {
        AllowManageSafety();
        SetupCredentials();
        ChildAccessCredential? added = null;
        _credentialRepo.Setup(r => r.AddAsync(
                It.IsAny<ChildAccessCredential>(), It.IsAny<CancellationToken>()))
            .Callback<ChildAccessCredential, CancellationToken>((value, _) => added = value)
            .ReturnsAsync((ChildAccessCredential value, CancellationToken _) => value);

        var result = await _sut.CreateOrRegenerateEasyLoginAsync(1, 2);

        Assert.Equal("enc:" + result.Secret, added!.EasyLoginSecretProtected);
        Assert.DoesNotContain(added.EasyLoginSecretProtected!, Assert.Single(_audits).After);
    }

    [Fact]
    public async Task CreateOrRegenerateEasyLoginAsync_SecretIsAtLeast128BitAndDiffersEachCall()
    {
        AllowManageSafety();
        SetupCredentials();

        var first = await _sut.CreateOrRegenerateEasyLoginAsync(1, 2);
        var second = await _sut.CreateOrRegenerateEasyLoginAsync(1, 2);

        Assert.True(Base64Url.DecodeFromChars(first.Secret).Length >= 16);
        Assert.NotEqual(first.Secret, second.Secret);
    }

    [Fact]
    public async Task CreateOrRegenerateEasyLoginAsync_ExistingCredential_ReplacesSecretAndEndsItsSessions()
    {
        AllowManageSafety();
        var credential = Credential("old-secret");
        var oldHash = credential.EasyLoginSecretHash;
        SetupCredentials(credential);
        var session = new ChildSession { Id = 9, ChildProfileId = 1, ChildAccessCredentialId = 1 };
        _sessionRepo.Setup(r => r.FindAsync(
                It.IsAny<Expression<Func<ChildSession, bool>>>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ChildSession> { session });
        ChildAccessCredential? addedCredential = null;
        _credentialRepo.Setup(r => r.AddAsync(
                It.IsAny<ChildAccessCredential>(), It.IsAny<CancellationToken>()))
            .Callback<ChildAccessCredential, CancellationToken>(
                (value, _) =>
                {
                    value.Id = 2;
                    addedCredential = value;
                })
            .ReturnsAsync((ChildAccessCredential value, CancellationToken _) => value);

        var result = await _sut.CreateOrRegenerateEasyLoginAsync(1, 2);

        Assert.NotNull(credential.RevokedAt);
        Assert.Null(credential.EasyLoginSecretHash);
        Assert.Null(credential.EasyLoginSecretProtected);
        Assert.False(credential.IsDeleted);
        Assert.NotNull(addedCredential);
        Assert.Equal("enc:" + result.Secret, addedCredential!.EasyLoginSecretProtected);
        Assert.NotSame(credential, addedCredential);
        Assert.NotEqual(oldHash, addedCredential!.EasyLoginSecretHash);
        Assert.Equal(TokenHasher.Hash(result.Secret), addedCredential.EasyLoginSecretHash);
        Assert.Equal(credential.AvatarId, addedCredential.AvatarId);
        Assert.True(session.IsDeleted);
        _credentialRepo.Verify(r => r.Update(credential), Times.Once);
        _credentialRepo.Verify(r => r.AddAsync(
            It.IsAny<ChildAccessCredential>(), It.IsAny<CancellationToken>()), Times.Once);
        _sessionRepo.Verify(r => r.Update(session), Times.Once);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
        _unitOfWork.Verify(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);

        var regenerateAudit = Assert.Single(_audits);
        Assert.Equal("REGENERATE_EASY_LOGIN", regenerateAudit.Action);
        Assert.Equal(2, regenerateAudit.EntityId);
        Assert.Contains("\"endedChildSessions\":1", regenerateAudit.After);
        Assert.DoesNotContain(result.Secret, regenerateAudit.After);
    }

    // ---------- RevokeCredentialAsync ----------

    [Fact]
    public async Task RevokeCredentialAsync_WithoutManageSafetyPermission_StopsBeforeWrite()
    {
        _guard.Setup(g => g.EnsureOwnerAsync(
                1, 3, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ForbiddenException("Không có quyền."));

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.RevokeCredentialAsync(1, 3));

        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
        Assert.Empty(_audits);
    }

    [Fact]
    public async Task RevokeCredentialAsync_Existing_MarksRevokedClearsSecretAndEndsSessions()
    {
        AllowManageSafety();
        var credential = Credential("qr-secret");
        SetupCredentials(credential);
        var session = new ChildSession { Id = 9, ChildProfileId = 1, ChildAccessCredentialId = 1 };
        _sessionRepo.Setup(r => r.FindAsync(
                It.IsAny<Expression<Func<ChildSession, bool>>>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ChildSession> { session });

        await _sut.RevokeCredentialAsync(1, 2);

        Assert.NotNull(credential.RevokedAt);
        Assert.False(credential.IsDeleted);
        Assert.Null(credential.EasyLoginSecretHash);
        Assert.Null(credential.EasyLoginSecretProtected);
        Assert.True(session.IsDeleted);
        _credentialRepo.Verify(r => r.Delete(It.IsAny<ChildAccessCredential>()), Times.Never);
        _credentialRepo.Verify(r => r.Update(credential), Times.Once);
        _sessionRepo.Verify(r => r.Update(session), Times.Once);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);

        var revokeAudit = Assert.Single(_audits);
        Assert.Equal(2, revokeAudit.Actor);
        Assert.Equal("REVOKE_EASY_LOGIN", revokeAudit.Action);
        Assert.Equal(1, revokeAudit.EntityId);
        Assert.Contains("\"endedChildSessions\":1", revokeAudit.After);
    }

    [Fact]
    public async Task RevokeCredentialAsync_NoCredential_IsNoOp()
    {
        AllowManageSafety();
        SetupCredentials();

        await _sut.RevokeCredentialAsync(1, 2);

        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
        Assert.Empty(_audits);
    }

    // ---------- GetCredentialAsync ----------

    [Fact]
    public async Task GetCredentialAsync_NoCredential_ReturnsHasEasyLoginFalse()
    {
        AllowSupervision();
        SetupCredentials();

        var result = await _sut.GetCredentialAsync(1, 2);

        Assert.Equal(1, result.ChildProfileId);
        Assert.False(result.HasEasyLogin);
        Assert.Null(result.EasyLoginCreatedAt);
    }

    [Fact]
    public async Task GetCredentialAsync_WithSecret_ReturnsFlagAndCreatedAt()
    {
        AllowSupervision();
        var credential = Credential("qr-secret");
        SetupCredentials(credential);

        var result = await _sut.GetCredentialAsync(1, 2);

        Assert.True(result.HasEasyLogin);
        Assert.Equal(credential.EasyLoginCreatedAt, result.EasyLoginCreatedAt);
        Assert.Equal("qr-secret", result.Secret);
    }

    [Fact]
    public async Task GetCredentialAsync_CodeCreatedBeforeProtectedStorage_HasEasyLoginButNoSecret()
    {
        AllowSupervision();
        var credential = Credential("qr-secret");
        credential.EasyLoginSecretProtected = null;
        SetupCredentials(credential);

        var result = await _sut.GetCredentialAsync(1, 2);

        Assert.True(result.HasEasyLogin);
        Assert.Null(result.Secret);
    }

    [Fact]
    public async Task GetCredentialAsync_ProtectedSecretCannotBeDecrypted_HasEasyLoginButNoSecret()
    {
        AllowSupervision();
        SetupCredentials(Credential("qr-secret"));
        _protector.Broken = true;

        var result = await _sut.GetCredentialAsync(1, 2);

        Assert.True(result.HasEasyLogin);
        Assert.Null(result.Secret);
    }

    [Fact]
    public async Task GetCredentialAsync_NotOwner_StopsBeforeReadingSecret()
    {
        _guard.Setup(g => g.EnsureOwnerAsync(1, 3, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ForbiddenException("Không có quyền."));

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.GetCredentialAsync(1, 3));

        _credentialRepo.Verify(r => r.FirstOrDefaultAsync(
            It.IsAny<Expression<Func<ChildAccessCredential, bool>>>(), null,
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetCredentialAsync_PendingMigrationRowWithoutSecret_ReturnsHasEasyLoginFalse()
    {
        AllowSupervision();
        SetupCredentials(Credential(secret: null));

        var result = await _sut.GetCredentialAsync(1, 2);

        Assert.False(result.HasEasyLogin);
    }

    [Fact]
    public async Task GetCredentialAsync_QueriesOnlyActiveCredential()
    {
        AllowSupervision();
        Expression<Func<ChildAccessCredential, bool>>? captured = null;
        _credentialRepo.Setup(r => r.FirstOrDefaultAsync(
                It.IsAny<Expression<Func<ChildAccessCredential, bool>>>(), null,
                It.IsAny<CancellationToken>()))
            .Callback<Expression<Func<ChildAccessCredential, bool>>, string?, CancellationToken>(
                (predicate, _, _) => captured = predicate)
            .ReturnsAsync((ChildAccessCredential?)null);

        await _sut.GetCredentialAsync(1, 2);

        var matches = captured!.Compile();
        Assert.True(matches(new ChildAccessCredential { ChildProfileId = 1 }));
        Assert.False(matches(new ChildAccessCredential
            { ChildProfileId = 1, RevokedAt = DateTime.UtcNow }));
        Assert.False(matches(new ChildAccessCredential { ChildProfileId = 2 }));
    }

    [Fact]
    public void ChildEntryMethod_HasSpecValues() =>
        Assert.Equal(
            new[] { "EasyLogin", "ProfileSwitcher", "SupervisorPick" },
            Enum.GetNames<ChildEntryMethod>());

    // ---------- LoginWithEasyLoginAsync ----------

    [Fact]
    public async Task EasyLogin_ParentSuspended_IsBlockedWithGenericChildMessage()
    {
        _owner.Status = AccountStatus.Suspended;
        SetupCredentials(Credential("qr-secret"));

        var error = await Assert.ThrowsAsync<ForbiddenException>(
            () => _sut.LoginWithEasyLoginAsync("qr-secret", ClientKey));

        Assert.Equal(ChildAccessCredentialService.ChildEntryBlockedMessage, error.Message);
        _limiter.Verify(l => l.RegisterFailure(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task StartSupervisedSession_ParentSuspended_IsBlocked()
    {
        _owner.Status = AccountStatus.Suspended;
        AllowSupervision();
        SetupSupervisorSession(SupervisorSession());

        await Assert.ThrowsAsync<ForbiddenException>(
            () => _sut.StartSupervisedSessionAsync(1, 2, "supervisor-refresh"));
    }

    [Fact]
    public async Task StartStoryHandover_ParentSuspended_IsBlocked()
    {
        _owner.Status = AccountStatus.Suspended;
        AllowSupervision();
        SetupSupervisorSession(SupervisorSession());
        SetupStory(LibraryStory());

        await Assert.ThrowsAsync<ForbiddenException>(
            () => _sut.StartStoryHandoverAsync(1, 2, 42, "supervisor-refresh"));
    }

    [Fact]
    public async Task EasyLogin_AfterParentUnlocked_Succeeds()
    {
        _owner.Status = AccountStatus.Suspended;
        SetupCredentials(Credential("qr-secret"));

        await Assert.ThrowsAsync<ForbiddenException>(
            () => _sut.LoginWithEasyLoginAsync("qr-secret", ClientKey));
        _owner.Status = AccountStatus.Active;

        Assert.Equal(1, (await _sut.LoginWithEasyLoginAsync("qr-secret", ClientKey)).ChildProfileId);
    }

    [Fact]
    public async Task EasyLogin_ParentActive_Unchanged()
    {
        SetupCredentials(Credential("qr-secret"));
        var addedSession = CaptureAddedSession();

        var result = await _sut.LoginWithEasyLoginAsync("qr-secret", ClientKey);

        Assert.Equal(1, result.ChildProfileId);
        Assert.Equal(ChildEntryMethod.EasyLogin, addedSession()!.EntryMethod);
    }

    [Fact]
    public async Task LoginWithEasyLoginAsync_ValidSecret_CreatesSessionBoundToCredentialAndResetsFailures()
    {
        SetupCredentials(Credential("qr-secret"));
        _jwtTokenGenerator.Setup(g => g.GenerateChildAccessToken(1, It.IsAny<string>())).Returns("child-jwt");
        var addedSession = CaptureAddedSession();

        var result = await _sut.LoginWithEasyLoginAsync("  qr-secret  ", ClientKey);

        Assert.Equal(1, result.ChildProfileId);
        Assert.Equal("avatar-fox", result.AvatarId);
        Assert.Equal("child-jwt", result.AccessToken);
        Assert.Equal(14400, result.ExpiresInSeconds);
        Assert.Equal(1, addedSession()!.ChildAccessCredentialId);
        Assert.Null(addedSession()!.SupervisorSessionId);
        Assert.Equal(ChildEntryMethod.EasyLogin, addedSession()!.EntryMethod);
        _limiter.Verify(l => l.Reset(ClientKey), Times.Once);
        _limiter.Verify(l => l.RegisterFailure(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task LoginWithEasyLoginAsync_SecretIsReusable_EachScanStartsAnotherSession()
    {
        SetupCredentials(Credential("qr-secret"));
        var addedSessions = new List<ChildSession>();
        _sessionRepo.Setup(r => r.AddAsync(It.IsAny<ChildSession>(), It.IsAny<CancellationToken>()))
            .Callback<ChildSession, CancellationToken>((value, _) => addedSessions.Add(value))
            .ReturnsAsync((ChildSession value, CancellationToken _) => value);

        await _sut.LoginWithEasyLoginAsync("qr-secret", ClientKey);
        await _sut.LoginWithEasyLoginAsync("qr-secret", ClientKey);

        Assert.Equal(2, addedSessions.Count);
        Assert.NotEqual(addedSessions[0].SessionKey, addedSessions[1].SessionKey);
    }

    [Fact]
    public async Task LoginWithEasyLoginAsync_LooksUpByHashNotPlainText()
    {
        var credential = Credential("secret-A");
        SetupCredentials(credential);

        await _sut.LoginWithEasyLoginAsync("secret-A", ClientKey);
        await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.LoginWithEasyLoginAsync(credential.EasyLoginSecretHash!, ClientKey));
    }

    [Fact]
    public async Task LoginWithEasyLoginAsync_UnknownSecret_RegistersFailureAndCreatesNoSession()
    {
        SetupCredentials(Credential("secret-A"));

        await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.LoginWithEasyLoginAsync("secret-B", ClientKey));

        _limiter.Verify(l => l.RegisterFailure(ClientKey), Times.Once);
        _limiter.Verify(l => l.Reset(It.IsAny<string>()), Times.Never);
        _sessionRepo.Verify(r => r.AddAsync(
            It.IsAny<ChildSession>(), It.IsAny<CancellationToken>()), Times.Never);
        _jwtTokenGenerator.Verify(g => g.GenerateChildAccessToken(
            It.IsAny<int>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task LoginWithEasyLoginAsync_RevokedSecret_IsRejected()
    {
        var credential = Credential("qr-secret");
        SetupCredentials(credential);
        credential.EasyLoginSecretHash = null; // sau khi thu hồi

        await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.LoginWithEasyLoginAsync("qr-secret", ClientKey));

        _limiter.Verify(l => l.RegisterFailure(ClientKey), Times.Once);
    }

    [Fact]
    public async Task LoginWithEasyLoginAsync_BlockedClient_ThrowsForbiddenWithoutQueryingCredentials()
    {
        _limiter.Setup(l => l.IsBlocked(ClientKey)).Returns(true);
        SetupCredentials(Credential("qr-secret"));

        var ex = await Assert.ThrowsAsync<ForbiddenException>(() =>
            _sut.LoginWithEasyLoginAsync("qr-secret", ClientKey));

        Assert.Equal(ChildAccessCredentialService.TooManyFailedScansMessage, ex.Message);
        _credentialRepo.Verify(r => r.FirstOrDefaultAsync(
            It.IsAny<Expression<Func<ChildAccessCredential, bool>>>(), null,
            It.IsAny<CancellationToken>()), Times.Never);
        _limiter.Verify(l => l.RegisterFailure(It.IsAny<string>()), Times.Never);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task LoginWithEasyLoginAsync_BlankSecret_ThrowsBadRequestWithoutCountingFailure(string secret)
    {
        await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.LoginWithEasyLoginAsync(secret, ClientKey));

        _limiter.Verify(l => l.RegisterFailure(It.IsAny<string>()), Times.Never);
    }

    [Theory]
    [InlineData(ChildProfileStatus.Suspended)]
    [InlineData(ChildProfileStatus.Draft)]
    [InlineData(ChildProfileStatus.Archived)]
    public async Task LoginWithEasyLoginAsync_ProfileNotActive_BlocksWithFriendlyMessageAndNoFailureCount(
        ChildProfileStatus status)
    {
        SetupCredentials(Credential("qr-secret"));
        SetupProfileStatus(status);

        var ex = await Assert.ThrowsAsync<ForbiddenException>(() =>
            _sut.LoginWithEasyLoginAsync("qr-secret", ClientKey));

        Assert.Equal(ChildAccessCredentialService.ChildEntryBlockedMessage, ex.Message);
        _limiter.Verify(l => l.RegisterFailure(It.IsAny<string>()), Times.Never);
        _sessionRepo.Verify(r => r.AddAsync(
            It.IsAny<ChildSession>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------- GetMySessionProfileAsync ----------

    [Fact]
    public async Task GetMySessionProfileAsync_NotFound_ThrowsNotFound()
    {
        _profileRepo.Setup(repository => repository.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ChildProfile?)null);

        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetMySessionProfileAsync(1));
    }

    [Fact]
    public async Task GetMySessionProfileAsync_Exists_ReturnsNicknameAndAgeBand()
    {
        _profileRepo.Setup(repository => repository.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildProfile { Id = 1, Nickname = "Bé An", AgeBand = AgeBand.Age_6_8 });

        var result = await _sut.GetMySessionProfileAsync(1);

        Assert.Equal(1, result.ChildProfileId);
        Assert.Equal("Bé An", result.Nickname);
        Assert.Equal("Age_6_8", result.AgeBand);
    }

    // ---------- StartSupervisedSessionAsync ----------

    [Fact]
    public async Task StartSupervisedSessionAsync_Valid_RecordsSupervisorSessionAsEntrySource()
    {
        AllowSupervision();
        SetupSupervisorSession(SupervisorSession());
        SetupCredentials(Credential("qr-secret"));
        _jwtTokenGenerator.Setup(g => g.GenerateChildAccessToken(1, It.IsAny<string>()))
            .Returns("child-jwt");
        var addedSession = CaptureAddedSession();

        var result = await _sut.StartSupervisedSessionAsync(1, 2, "supervisor-refresh");

        Assert.Equal("child-jwt", result.AccessToken);
        Assert.Equal("avatar-fox", result.AvatarId);
        Assert.Equal(77, addedSession()!.SupervisorSessionId);
        Assert.Null(addedSession()!.ChildAccessCredentialId);
        Assert.Equal(ChildEntryMethod.ProfileSwitcher, addedSession()!.EntryMethod);
    }

    [Fact]
    public async Task StartSupervisedSessionAsync_ChildWithoutCredential_StillStartsSession()
    {
        AllowSupervision();
        SetupSupervisorSession(SupervisorSession());
        SetupCredentials();
        var addedSession = CaptureAddedSession();

        var result = await _sut.StartSupervisedSessionAsync(1, 2, "supervisor-refresh");

        Assert.Equal(string.Empty, result.AvatarId);
        Assert.Equal(77, addedSession()!.SupervisorSessionId);
    }

    [Fact]
    public async Task StartSupervisedSessionAsync_NotSupervising_ThrowsBeforeCheckingToken()
    {
        _guard.Setup(g => g.EnsureOwnerAsync(1, 2, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ForbiddenException("Không có quyền."));

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            _sut.StartSupervisedSessionAsync(1, 2, "supervisor-refresh"));

        _refreshTokenRepo.Verify(r => r.FirstOrDefaultAsync(
            It.IsAny<Expression<Func<RefreshToken, bool>>>(), null,
            It.IsAny<CancellationToken>()), Times.Never);
    }

    public static TheoryData<RefreshToken?> InvalidSupervisorSessions() => new()
    {
        null,
        new RefreshToken { Id = 77, UserAccountId = 2, SessionScope = SessionScope.Supervisor,
            ExpiresAt = DateTime.UtcNow.AddDays(1), RevokedAt = DateTime.UtcNow.AddMinutes(-1) },
        new RefreshToken { Id = 77, UserAccountId = 2, SessionScope = SessionScope.Supervisor,
            ExpiresAt = DateTime.UtcNow.AddMinutes(-1) },
        new RefreshToken { Id = 77, UserAccountId = 2, SessionScope = SessionScope.Admin,
            ExpiresAt = DateTime.UtcNow.AddDays(1) },
        new RefreshToken { Id = 77, UserAccountId = 99, SessionScope = SessionScope.Supervisor,
            ExpiresAt = DateTime.UtcNow.AddDays(1) },
        new RefreshToken { Id = 77, UserAccountId = 2, TokenHash = "wrong-hash",
            SessionScope = SessionScope.Supervisor, ExpiresAt = DateTime.UtcNow.AddDays(1) }
    };

    [Theory]
    [MemberData(nameof(InvalidSupervisorSessions))]
    public async Task StartSupervisedSessionAsync_InvalidSupervisorSession_ThrowsUnauthorized(
        RefreshToken? token)
    {
        AllowSupervision();
        SetupSupervisorSession(token);

        await Assert.ThrowsAsync<UnauthorizedException>(() =>
            _sut.StartSupervisedSessionAsync(1, 2, "supervisor-refresh"));

        _sessionRepo.Verify(r => r.AddAsync(
            It.IsAny<ChildSession>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(ChildProfileStatus.Suspended)]
    [InlineData(ChildProfileStatus.Draft)]
    [InlineData(ChildProfileStatus.Archived)]
    public async Task StartSupervisedSessionAsync_ProfileNotActive_BlocksWithFriendlyMessage(
        ChildProfileStatus status)
    {
        AllowSupervision();
        SetupSupervisorSession(SupervisorSession());
        SetupProfileStatus(status);

        var ex = await Assert.ThrowsAsync<ForbiddenException>(() =>
            _sut.StartSupervisedSessionAsync(1, 2, "supervisor-refresh"));

        Assert.Equal(ChildAccessCredentialService.ChildEntryBlockedMessage, ex.Message);
    }

    // ---------- StartStoryHandoverAsync ----------

    [Fact]
    public async Task StartStoryHandoverAsync_EligibleStory_StartsSupervisorPickSession()
    {
        AllowSupervision();
        SetupSupervisorSession(SupervisorSession());
        SetupCredentials(Credential("qr-secret"));
        SetupStory(LibraryStory());
        _jwtTokenGenerator.Setup(g => g.GenerateChildAccessToken(1, It.IsAny<string>()))
            .Returns("child-jwt");
        var addedSession = CaptureAddedSession();

        var result = await _sut.StartStoryHandoverAsync(1, 2, 42, "supervisor-refresh");

        Assert.Equal(42, result.StoryId);
        Assert.Equal(1, result.ChildProfileId);
        Assert.Equal("child-jwt", result.AccessToken);
        Assert.Equal("avatar-fox", result.AvatarId);
        Assert.Equal(14400, result.ExpiresInSeconds);
        Assert.Equal(ChildEntryMethod.SupervisorPick, addedSession()!.EntryMethod);
        Assert.Equal(77, addedSession()!.SupervisorSessionId);
        Assert.Null(addedSession()!.ChildAccessCredentialId);
    }

    [Theory]
    [InlineData(ChildRoadmapSkipReason.WrongAge, "Truyện không đúng độ tuổi của bé này.")]
    [InlineData(ChildRoadmapSkipReason.BlockedTopic, "Truyện thuộc chủ đề đã bị chặn với bé này.")]
    [InlineData(ChildRoadmapSkipReason.TooLong, "Truyện dài hơn mức cho phép của bé này.")]
    [InlineData(ChildRoadmapSkipReason.StoryUnavailable, "Truyện hiện không còn đọc được.")]
    public async Task StartStoryHandoverAsync_IneligibleStory_IsForbiddenWithParentMessage(
        ChildRoadmapSkipReason reason, string message)
    {
        AllowSupervision();
        SetupSupervisorSession(SupervisorSession());
        SetupStory(LibraryStory());
        SetupEligibility(1, reason);

        var ex = await Assert.ThrowsAsync<ForbiddenException>(() =>
            _sut.StartStoryHandoverAsync(1, 2, 42, "supervisor-refresh"));

        Assert.Equal(message, ex.Message);
        _sessionRepo.Verify(r => r.AddAsync(
            It.IsAny<ChildSession>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task StartStoryHandoverAsync_TopicNotAllowed_SaysWhichTopic()
    {
        AllowSupervision();
        SetupSupervisorSession(SupervisorSession());
        SetupStory(LibraryStory());
        SetupEligibility(1, ChildRoadmapSkipReason.BlockedTopic);
        const string named = "Chủ đề Gia đình chưa được cho phép với bé này. Bật “Cho phép” cho chủ đề này ở tab An toàn để bé đọc được.";
        _eligibility.Setup(e => e.DescribeBlockedTopicAsync(It.IsAny<ChildProfile>(), It.IsAny<Story>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(named);

        var ex = await Assert.ThrowsAsync<ForbiddenException>(() => _sut.StartStoryHandoverAsync(1, 2, 42, "supervisor-refresh"));

        Assert.Equal(named, ex.Message);
    }

    [Fact]
    public async Task StartStoryHandoverAsync_MissingStory_IsForbiddenAsUnavailable()
    {
        AllowSupervision();
        SetupSupervisorSession(SupervisorSession());

        var ex = await Assert.ThrowsAsync<ForbiddenException>(() =>
            _sut.StartStoryHandoverAsync(1, 2, 42, "supervisor-refresh"));

        Assert.Equal("Truyện hiện không còn đọc được.", ex.Message);
        _sessionRepo.Verify(r => r.AddAsync(
            It.IsAny<ChildSession>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task StartStoryHandoverAsync_AnotherChildsPrivateStory_IsForbiddenWithoutEligibilityCheck()
    {
        AllowSupervision();
        SetupSupervisorSession(SupervisorSession());
        SetupStory(PrivateStory(9));

        var ex = await Assert.ThrowsAsync<ForbiddenException>(() =>
            _sut.StartStoryHandoverAsync(1, 2, 42, "supervisor-refresh"));

        Assert.Equal("Truyện hiện không còn đọc được.", ex.Message);
        _eligibility.Verify(e => e.EvaluateAsync(
            It.IsAny<ChildProfile>(), It.IsAny<Story?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task StartStoryHandoverAsync_SiblingStoryInManualRoadmap_Starts()
    {
        AllowSupervision();
        SetupSupervisorSession(SupervisorSession());
        SetupCredentials();
        SetupStory(PrivateStory(9));
        _roadmapItemRepo.Setup(r => r.ExistsAsync(
                It.IsAny<Expression<Func<ChildRoadmapItem, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        var addedSession = CaptureAddedSession();

        var result = await _sut.StartStoryHandoverAsync(1, 2, 42, "supervisor-refresh");

        Assert.Equal(42, result.StoryId);
        Assert.Equal(ChildEntryMethod.SupervisorPick, addedSession()!.EntryMethod);
    }

    [Fact]
    public async Task StartStoryHandoverAsync_StartsWithoutAdditionalAccessChecks()
    {
        AllowSupervision();
        SetupSupervisorSession(SupervisorSession());
        SetupCredentials();
        SetupStory(LibraryStory());
        CaptureAddedSession();

        await _sut.StartStoryHandoverAsync(1, 2, 42, "supervisor-refresh");

    }

    [Fact]
    public async Task StartStoryHandoverAsync_NotOwner_ThrowsBeforeCheckingTokenOrStory()
    {
        _guard.Setup(g => g.EnsureOwnerAsync(1, 2, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ForbiddenException("Không có quyền."));

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            _sut.StartStoryHandoverAsync(1, 2, 42, "supervisor-refresh"));

        _refreshTokenRepo.Verify(r => r.FirstOrDefaultAsync(
            It.IsAny<Expression<Func<RefreshToken, bool>>>(), null,
            It.IsAny<CancellationToken>()), Times.Never);
        _storyRepo.Verify(r => r.GetByIdAsync(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [MemberData(nameof(InvalidSupervisorSessions))]
    public async Task StartStoryHandoverAsync_InvalidSupervisorSession_ThrowsUnauthorized(RefreshToken? token)
    {
        AllowSupervision();
        SetupSupervisorSession(token);

        await Assert.ThrowsAsync<UnauthorizedException>(() =>
            _sut.StartStoryHandoverAsync(1, 2, 42, "supervisor-refresh"));

        _storyRepo.Verify(r => r.GetByIdAsync(It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
        _sessionRepo.Verify(r => r.AddAsync(
            It.IsAny<ChildSession>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(ChildProfileStatus.Suspended)]
    [InlineData(ChildProfileStatus.Draft)]
    public async Task StartStoryHandoverAsync_ProfileNotActive_BlocksWithFriendlyMessage(ChildProfileStatus status)
    {
        AllowSupervision();
        SetupSupervisorSession(SupervisorSession());
        SetupProfileStatus(status);

        var ex = await Assert.ThrowsAsync<ForbiddenException>(() =>
            _sut.StartStoryHandoverAsync(1, 2, 42, "supervisor-refresh"));

        Assert.Equal(ChildAccessCredentialService.ChildEntryBlockedMessage, ex.Message);
        _sessionRepo.Verify(r => r.AddAsync(
            It.IsAny<ChildSession>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------- GetStoryHandoverOptionsAsync ----------

    [Fact]
    public async Task GetStoryHandoverOptionsAsync_ListsOnlyOwnNonArchivedChildren()
    {
        SetupChildren(
            Child(1),
            Child(2, status: ChildProfileStatus.Suspended),
            Child(3, status: ChildProfileStatus.Archived),
            Child(4, ownerUserId: 99),
            Child(5, isDeleted: true));
        SetupStory(LibraryStory());

        var result = await _sut.GetStoryHandoverOptionsAsync(42, 2);

        Assert.Equal(42, result.StoryId);
        Assert.Equal(new[] { 1, 2 }, result.Children.Select(c => c.ChildProfileId).ToArray());
        var readable = result.Children[0];
        Assert.True(readable.CanRead);
        Assert.Null(readable.SkipCode);
        Assert.Null(readable.Message);
        Assert.Equal("Bé 1", readable.Nickname);
        var suspended = result.Children[1];
        Assert.False(suspended.CanRead);
        Assert.Equal("profile_inactive", suspended.SkipCode);
        Assert.Equal("Hồ sơ của bé đang không hoạt động.", suspended.Message);
        Assert.Equal(1, result.SuggestedChildProfileId);
    }

    [Fact]
    public async Task GetStoryHandoverOptionsAsync_PrivateStory_SuggestsOwningChild()
    {
        SetupChildren(Child(1), Child(7));
        SetupStory(PrivateStory(7));

        var result = await _sut.GetStoryHandoverOptionsAsync(42, 2);

        var sibling = result.Children.Single(c => c.ChildProfileId == 1);
        Assert.False(sibling.CanRead);
        Assert.Equal("story_unavailable", sibling.SkipCode);
        Assert.True(result.Children.Single(c => c.ChildProfileId == 7).CanRead);
        Assert.Equal(7, result.SuggestedChildProfileId);
    }

    [Fact]
    public async Task GetStoryHandoverOptionsAsync_PrivateStoryInSiblingRoadmap_StillSuggestsOwner()
    {
        SetupChildren(Child(1), Child(7));
        SetupStory(PrivateStory(7));
        _roadmapItemRepo.Setup(r => r.ExistsAsync(
                It.IsAny<Expression<Func<ChildRoadmapItem, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var result = await _sut.GetStoryHandoverOptionsAsync(42, 2);

        Assert.All(result.Children, c => Assert.True(c.CanRead));
        Assert.Equal(7, result.SuggestedChildProfileId);
    }

    [Fact]
    public async Task GetStoryHandoverOptionsAsync_TwoReadableChildren_HasNoSuggestion()
    {
        SetupChildren(Child(1), Child(7));
        SetupStory(LibraryStory());

        var result = await _sut.GetStoryHandoverOptionsAsync(42, 2);

        Assert.All(result.Children, c => Assert.True(c.CanRead));
        Assert.Null(result.SuggestedChildProfileId);
    }

    [Fact]
    public async Task GetStoryHandoverOptionsAsync_OneReadableChild_SuggestsIt()
    {
        SetupChildren(Child(1), Child(7));
        SetupStory(LibraryStory());
        SetupEligibility(1, ChildRoadmapSkipReason.WrongAge);

        var result = await _sut.GetStoryHandoverOptionsAsync(42, 2);

        var tooYoung = result.Children.Single(c => c.ChildProfileId == 1);
        Assert.False(tooYoung.CanRead);
        Assert.Equal("wrong_age", tooYoung.SkipCode);
        Assert.Equal("Truyện không đúng độ tuổi của bé này.", tooYoung.Message);
        Assert.Equal(7, result.SuggestedChildProfileId);
    }

    [Fact]
    public async Task GetStoryHandoverOptionsAsync_MissingStory_EveryChildUnavailable()
    {
        SetupChildren(Child(1), Child(7));

        var result = await _sut.GetStoryHandoverOptionsAsync(42, 2);

        Assert.All(result.Children, c =>
        {
            Assert.False(c.CanRead);
            Assert.Equal("story_unavailable", c.SkipCode);
            Assert.Equal("Truyện hiện không còn đọc được.", c.Message);
        });
        Assert.Null(result.SuggestedChildProfileId);
    }

    // ---------- helpers ----------

    private void SetupStory(Story story)
    {
        _storyRepo.Setup(r => r.GetByIdAsync(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(story);
        _versionRepo.Setup(r => r.FirstOrDefaultAsync(
                It.IsAny<Expression<Func<StoryVersion, bool>>>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StoryVersion { Id = 420, StoryId = story.Id, IsCurrent = true });
    }

    private void SetupEligibility(int childProfileId, ChildRoadmapSkipReason? reason) => _eligibility
        .Setup(e => e.EvaluateAsync(
            It.Is<ChildProfile>(child => child.Id == childProfileId), It.IsAny<Story?>(),
            It.IsAny<CancellationToken>()))
        .ReturnsAsync(reason);

    private static Story LibraryStory() => new()
    {
        Id = 42, Scope = StoryScope.Creator, Status = StoryStatus.Ready, IsPublished = true, AgeBand = "6-8"
    };

    private static Story PrivateStory(int childProfileId) => new()
    {
        Id = 42, Scope = StoryScope.Parent, ChildProfileId = childProfileId, Status = StoryStatus.Ready,
        AgeBand = "6-8"
    };

    private void SetupChildren(params ChildProfile[] children) => _profileRepo
        .Setup(r => r.FindAsync(
            It.IsAny<Expression<Func<ChildProfile, bool>>>(), null, It.IsAny<CancellationToken>()))
        .ReturnsAsync((Expression<Func<ChildProfile, bool>> predicate, string? _, CancellationToken _) =>
            (IReadOnlyList<ChildProfile>)children.Where(predicate.Compile()).ToList());

    private static ChildProfile Child(int id, int ownerUserId = 2,
        ChildProfileStatus status = ChildProfileStatus.Active, bool isDeleted = false) => new()
    {
        Id = id, OwnerUserId = ownerUserId, Nickname = $"Bé {id}", Status = status, IsDeleted = isDeleted
    };

    private void AllowSupervision() => _guard
        .Setup(g => g.EnsureOwnerAsync(1, 2, It.IsAny<CancellationToken>()))
        .ReturnsAsync(new ChildProfile { Id = 1, OwnerUserId = 2 });

    private void AllowManageSafety() => _guard
        .Setup(g => g.EnsureOwnerAsync(
            1, 2, It.IsAny<CancellationToken>()))
        .ReturnsAsync(new ChildProfile { Id = 1, OwnerUserId = 2 });

    private void SetupCredentials(params ChildAccessCredential[] credentials) => _credentialRepo
        .Setup(r => r.FirstOrDefaultAsync(
            It.IsAny<Expression<Func<ChildAccessCredential, bool>>>(), null,
            It.IsAny<CancellationToken>()))
        .ReturnsAsync((Expression<Func<ChildAccessCredential, bool>> predicate, string? _, CancellationToken _) =>
            credentials.FirstOrDefault(predicate.Compile()));

    private void SetupProfileStatus(ChildProfileStatus status) => _profileRepo
        .Setup(r => r.GetByIdAsync(It.IsAny<object>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync(new ChildProfile { Id = 1, Status = status });

    private void SetupSupervisorSession(RefreshToken? token) => _refreshTokenRepo
        .Setup(r => r.FirstOrDefaultAsync(
            It.IsAny<Expression<Func<RefreshToken, bool>>>(), null, It.IsAny<CancellationToken>()))
        .ReturnsAsync(token);

    private static RefreshToken SupervisorSession() => new()
    {
        Id = 77,
        UserAccountId = 2,
        TokenHash = TokenHasher.Hash("supervisor-refresh"),
        SessionScope = SessionScope.Supervisor,
        ExpiresAt = DateTime.UtcNow.AddDays(1)
    };

    private Func<ChildSession?> CaptureAddedSession()
    {
        ChildSession? added = null;
        _sessionRepo.Setup(r => r.AddAsync(It.IsAny<ChildSession>(), It.IsAny<CancellationToken>()))
            .Callback<ChildSession, CancellationToken>((value, _) => added = value)
            .ReturnsAsync((ChildSession value, CancellationToken _) => value);
        return () => added;
    }

    private static ChildAccessCredential Credential(string? secret = null) => new()
    {
        Id = 1,
        ChildProfileId = 1,
        AvatarId = "avatar-fox",
        EasyLoginSecretHash = secret == null ? null : TokenHasher.Hash(secret),
        EasyLoginSecretProtected = secret == null ? null : "enc:" + secret,
        EasyLoginCreatedAt = secret == null ? null : new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc)
    };

    // ---------- Thời gian & thói quen ----------

    private readonly Mock<IReadingTimeGate> _readingTime = new();

    private ChildAccessCredentialService SutWithReadingTime() => new(
        _unitOfWork.Object, _guard.Object, _jwtTokenGenerator.Object, _limiter.Object,
        _auditLogWriter.Object, _eligibility.Object, _protector, readingTime: _readingTime.Object);

    [Theory]
    [InlineData(ReadingSchedulePolicy.OutsideErrorCode)]
    [InlineData(ReadingSchedulePolicy.BedtimeErrorCode)]
    [InlineData(ReadingSchedulePolicy.ScreenLimitErrorCode)]
    [InlineData(ReadingSchedulePolicy.BreakErrorCode)]
    public async Task LoginWithEasyLoginAsync_BlockedByReadingTime_IsNotCountedAsFailure(string code)
    {
        SetupCredentials(Credential("qr-secret"));
        _readingTime.Setup(gate => gate.EnsureCanStartAsync(1, true, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ForbiddenException("chặn", code));

        var error = await Assert.ThrowsAsync<ForbiddenException>(() =>
            SutWithReadingTime().LoginWithEasyLoginAsync("qr-secret", ClientKey));

        Assert.Equal(code, error.ErrorCode);
        _sessionRepo.Verify(r => r.AddAsync(It.IsAny<ChildSession>(), It.IsAny<CancellationToken>()), Times.Never);
        _limiter.Verify(l => l.RegisterFailure(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task LoginWithEasyLoginAsync_Allowed_ChecksGateAsChildFacing()
    {
        SetupCredentials(Credential("qr-secret"));
        _jwtTokenGenerator.Setup(g => g.GenerateChildAccessToken(1, It.IsAny<string>())).Returns("child-jwt");
        var addedSession = CaptureAddedSession();

        await SutWithReadingTime().LoginWithEasyLoginAsync("qr-secret", ClientKey);

        Assert.NotNull(addedSession());
        _readingTime.Verify(gate => gate.EnsureCanStartAsync(1, true, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task StartSupervisedSessionAsync_ChecksGateAsParentFacing()
    {
        AllowSupervision();
        SetupSupervisorSession(SupervisorSession());
        SetupCredentials(Credential("qr-secret"));
        _jwtTokenGenerator.Setup(g => g.GenerateChildAccessToken(1, It.IsAny<string>())).Returns("child-jwt");
        var addedSession = CaptureAddedSession();

        await SutWithReadingTime().StartSupervisedSessionAsync(1, 2, "supervisor-refresh");

        Assert.NotNull(addedSession());
        _readingTime.Verify(gate => gate.EnsureCanStartAsync(1, false, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetMySessionProfileAsync_WithGate_ReturnsReadingTime()
    {
        _profileRepo.Setup(repository => repository.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildProfile { Id = 1, Nickname = "Bé An", AgeBand = AgeBand.Age_6_8 });
        _readingTime.Setup(gate => gate.GetStatusAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ReadingTimeStatusDto { State = "EndingSoon", EndReason = "ScreenLimit", ScreenMinutesUsed = 41, ScreenMinutesLimit = 45 });

        var result = await SutWithReadingTime().GetMySessionProfileAsync(1);

        Assert.Equal("EndingSoon", result.ReadingTime!.State);
        Assert.Equal(45, result.ReadingTime.ScreenMinutesLimit);
    }

    [Fact]
    public async Task GetMySessionProfileAsync_WithoutGate_HasNoReadingTime()
    {
        _profileRepo.Setup(repository => repository.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildProfile { Id = 1, Nickname = "Bé An", AgeBand = AgeBand.Age_6_8 });

        Assert.Null((await _sut.GetMySessionProfileAsync(1)).ReadingTime);
    }

    // ---------- Thói quen đọc (đợt 2) ----------

    private readonly Mock<IReadingHabitService> _readingHabit = new();

    private ChildAccessCredentialService SutWithHabit() => new(
        _unitOfWork.Object, _guard.Object, _jwtTokenGenerator.Object, _limiter.Object,
        _auditLogWriter.Object, _eligibility.Object, _protector, readingHabit: _readingHabit.Object);

    [Fact]
    public async Task GetMySessionProfileAsync_WithHabitService_ReturnsHabit()
    {
        _profileRepo.Setup(repository => repository.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildProfile { Id = 1, Nickname = "Bé An", AgeBand = AgeBand.Age_6_8 });
        _readingHabit.Setup(service => service.GetChildHabitAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildHabitDto { Enabled = true, StreakDays = 2, DaysReadThisWeek = 1, WeeklyGoalDays = 3 });

        var result = await SutWithHabit().GetMySessionProfileAsync(1);

        Assert.True(result.Habit!.Enabled);
        Assert.Equal(2, result.Habit.StreakDays);
        Assert.Equal(3, result.Habit.WeeklyGoalDays);
    }

    [Fact]
    public async Task GetMySessionProfileAsync_WithoutHabitService_HasNoHabit()
    {
        _profileRepo.Setup(repository => repository.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildProfile { Id = 1, Nickname = "Bé An", AgeBand = AgeBand.Age_6_8 });

        Assert.Null((await _sut.GetMySessionProfileAsync(1)).Habit);
    }
}
