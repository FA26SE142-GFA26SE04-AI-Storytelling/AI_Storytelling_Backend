using System.Linq.Expressions;
using System.Text.Json;
using Moq;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Safety;
using StoryPlatform.Application.Features.ChildProfiles.Safety.DTOs;
using StoryPlatform.Application.Features.ChildProfiles.Safety.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Safety.Services;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.ContentGeneration;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildProfiles.Safety;

public class SafetyPolicyServiceTests
{
    private readonly Mock<IGenericRepository<SafetyPolicy>> _policyRepo = new();
    private readonly Mock<IGenericRepository<SafetyPolicyCategory>> _categoryRepo = new();
    private readonly Mock<IGenericRepository<ChildProfile>> _profileRepo = new();
    private readonly Mock<IGenericRepository<LearningProfile>> _learningRepo = new();
    private readonly Mock<IGenericRepository<ContentCategory>> _contentCategoryRepo = new();
    private readonly Mock<IUnitOfWork> _unitOfWork = new();
    private readonly Mock<IChildProfileAccessGuard> _guard = new();
    private readonly Mock<IAuditLogWriter> _auditLogWriter = new();
    private readonly List<(int? Actor, string Action, string EntityType, int EntityId, string? Before, string? After)> _audits = new();
    private readonly SafetyPolicyService _sut;

    public SafetyPolicyServiceTests()
    {
        _unitOfWork.Setup(u => u.Repository<SafetyPolicy>()).Returns(_policyRepo.Object);
        _unitOfWork.Setup(u => u.Repository<SafetyPolicyCategory>()).Returns(_categoryRepo.Object);
        _unitOfWork.Setup(u => u.Repository<ChildProfile>()).Returns(_profileRepo.Object);
        SeedChild(AgeBand.Age_6_8, 2);
        _unitOfWork.Setup(u => u.Repository<ContentCategory>()).Returns(_contentCategoryRepo.Object);
        _auditLogWriter.Setup(w => w.LogAsync(
                It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(),
                It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()))
            .Callback<int?, string, string, int, object?, object?, CancellationToken>(
                (actor, action, entityType, entityId, before, after, _) => _audits.Add((
                    actor, action, entityType, entityId,
                    before == null ? null : JsonSerializer.Serialize(before),
                    after == null ? null : JsonSerializer.Serialize(after))))
            .Returns(Task.CompletedTask);
        _sut = new SafetyPolicyService(_unitOfWork.Object, _guard.Object, _auditLogWriter.Object);
    }

    [Fact]
    public void AiIntentConsent_OldGrantWithoutDisclosureVersionIsIneffective()
    {
        var now = DateTime.UtcNow;
        var policy = new SafetyPolicy
        {
            ConsentRecorded = true, ConsentPolicyVersion = ConsentPolicy.CurrentVersion,
            VoiceAnswersEnabled = true, VoiceConsentAt = now, AiIntentUnderstandingEnabled = true,
            AiIntentConsentAt = now, AiIntentConsentByUserId = 2
        };

        Assert.False(AiIntentConsentPolicy.IsGranted(policy, 2));
    }

    /// <summary>Bản 2 ghi Tale nhớ tối đa 2 lượt hỏi–đáp, bản 3 ghi tối đa 10 lượt: ai đồng ý bản 2 phải đồng ý lại.</summary>
    [Fact]
    public async Task AiIntentConsent_GivenOnTheTwoTurnText_NeedsTheParentToAcceptAgain()
    {
        AllowPermission();
        var now = DateTime.UtcNow;
        var policy = new SafetyPolicy
        {
            Id = 5, ChildProfileId = 1, ConsentRecorded = true, ConsentPolicyVersion = ConsentPolicy.CurrentVersion,
            VoiceAnswersEnabled = true, VoiceConsentAt = now, AiIntentUnderstandingEnabled = true,
            AiIntentConsentAt = now, AiIntentConsentByUserId = 2, StorytellingSettings = "{\"aiIntentConsentVersion\":2}"
        };
        SetupExistingPolicy(policy);
        Assert.False(AiIntentConsentPolicy.IsGranted(policy, 2));

        // Lưu cài đặt khác không được tự coi là đã đồng ý bản mới; lựa chọn cũ vẫn giữ để trang phụ huynh nhắc.
        var request = ValidRequest();
        request.VoiceAnswersEnabled = true;
        var saved = await _sut.SetSafetyPolicyAsync(1, 2, request);
        Assert.Equal((true, false), (saved.AiIntentUnderstandingEnabled, saved.EffectiveAiIntentUnderstandingEnabled));

        // Trang cũ còn mở gửi bản 2 thì bị từ chối.
        request.AiIntentUnderstandingEnabled = true;
        request.AiIntentConsentAccepted = true;
        request.AiIntentConsentVersion = 2;
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.SetSafetyPolicyAsync(1, 2, request));

        request.AiIntentConsentVersion = 3;
        Assert.True((await _sut.SetSafetyPolicyAsync(1, 2, request)).EffectiveAiIntentUnderstandingEnabled);
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_WithoutPermission_StopsBeforeWrite()
    {
        _guard.Setup(g => g.EnsureOwnerAsync(
                1, 3, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ForbiddenException("Không có quyền."));

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            _sut.SetSafetyPolicyAsync(1, 3, ValidRequest()));

        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_RecordsAiConsentAndRevokesItWhenVoiceIsDisabled()
    {
        AllowPermission();
        var policy = new SafetyPolicy
        {
            Id = 5, ChildProfileId = 1, ConsentRecorded = true, ConsentPolicyVersion = ConsentPolicy.CurrentVersion,
            VoiceAnswersEnabled = true, VoiceConsentAt = DateTime.UtcNow
        };
        SetupExistingPolicy(policy);
        var request = ValidRequest();
        request.VoiceAnswersEnabled = true;
        request.AiIntentUnderstandingEnabled = true;
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.SetSafetyPolicyAsync(1, 2, request));
        Assert.False(policy.AiIntentUnderstandingEnabled);

        request.AiIntentConsentAccepted = true;
        request.AiIntentConsentVersion = AiIntentConsentPolicy.CurrentVersion;
        var enabled = await _sut.SetSafetyPolicyAsync(1, 2, request);
        Assert.True(enabled.EffectiveAiIntentUnderstandingEnabled);
        Assert.NotNull(enabled.AiIntentConsentAt);
        Assert.Equal(2, policy.AiIntentConsentByUserId);
        Assert.False(AiIntentConsentPolicy.IsGranted(policy, 3));
        Assert.Contains("\"AiIntentConsentByUserId\":2", _audits.Last().After);

        request.AiIntentUnderstandingEnabled = null;
        request.AiIntentConsentAccepted = false;
        request.VoiceAnswersEnabled = false;
        var disabled = await _sut.SetSafetyPolicyAsync(1, 2, request);
        Assert.False(disabled.EffectiveAiIntentUnderstandingEnabled);
        Assert.False(disabled.AiIntentUnderstandingEnabled);
        Assert.Null(policy.AiIntentConsentAt);
        Assert.Null(policy.AiIntentConsentByUserId);
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_WithoutConsent_ThrowsBadRequest()
    {
        AllowPermission();
        var request = ValidRequest();
        request.ConsentRecorded = false;

        await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.SetSafetyPolicyAsync(1, 2, request));
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_NewPolicy_CreatesCategoriesAndConsentTimestamp()
    {
        AllowPermission();
        _policyRepo.Setup(r => r.FirstOrDefaultAsync(
                It.IsAny<Expression<Func<SafetyPolicy, bool>>>(), null,
                It.IsAny<CancellationToken>())).ReturnsAsync((SafetyPolicy?)null);
        SafetyPolicy? added = null;
        _policyRepo.Setup(r => r.AddAsync(It.IsAny<SafetyPolicy>(), It.IsAny<CancellationToken>()))
            .Callback<SafetyPolicy, CancellationToken>((value, _) => added = value)
            .ReturnsAsync((SafetyPolicy value, CancellationToken _) => value);

        var result = await _sut.SetSafetyPolicyAsync(1, 2, ValidRequest());

        Assert.Equal(1500, added!.MaxStoryLength);
        Assert.Equal(60m, added.ReadabilityScoreThreshold);
        Assert.Equal(60m, result.ReadabilityScoreThreshold);
        Assert.True(added.ConsentRecorded);
        Assert.NotNull(added.ConsentRecordedAt);
        Assert.Equal(ConsentPolicy.CurrentVersion, added.ConsentPolicyVersion);
        Assert.Equal(2, added.ConsentedByUserId);
        Assert.Equal(2, result.ConsentedByUserId);
        Assert.Single(result.Categories);
        _categoryRepo.Verify(r => r.AddAsync(
            It.Is<SafetyPolicyCategory>(c => c.SafetyPolicy == added
                                              && c.ContentCategoryId == 1
                                              && c.Rule == PolicyRule.Blocked),
            It.IsAny<CancellationToken>()), Times.Once);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
        Assert.Single(_audits, audit => audit.Action == "SET_SAFETY_POLICY");
        Assert.Single(_audits, audit => audit.Action == "RECORD_SAFETY_CONSENT");
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_CustomStoryLength_SavesTargetAndRaisesCapToUpperBound()
    {
        AllowPermission();
        SeedChild(AgeBand.Age_6_8, 4);
        _policyRepo.Setup(r => r.FirstOrDefaultAsync(
                It.IsAny<Expression<Func<SafetyPolicy, bool>>>(), null,
                It.IsAny<CancellationToken>())).ReturnsAsync((SafetyPolicy?)null);
        SafetyPolicy? added = null;
        _policyRepo.Setup(r => r.AddAsync(It.IsAny<SafetyPolicy>(), It.IsAny<CancellationToken>()))
            .Callback<SafetyPolicy, CancellationToken>((value, _) => added = value)
            .ReturnsAsync((SafetyPolicy value, CancellationToken _) => value);
        var request = ValidRequest();
        request.MaxStoryLength = 900;
        request.StoryLengthTarget = 1200;

        var result = await _sut.SetSafetyPolicyAsync(1, 2, request);

        Assert.Equal(1200, added!.StoryLengthTarget);
        Assert.Equal(1320, added.MaxStoryLength);
        Assert.Equal(1200, result.StoryLengthTarget);
        Assert.Equal(1320, result.MaxStoryLength);
        Assert.Contains("\"StoryLengthTarget\":1200", _audits.Single(a => a.Action == "SET_SAFETY_POLICY").After);
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_NoStoryLength_StoresNullAndKeepsRequestedCap()
    {
        AllowPermission();
        _policyRepo.Setup(r => r.FirstOrDefaultAsync(
                It.IsAny<Expression<Func<SafetyPolicy, bool>>>(), null,
                It.IsAny<CancellationToken>())).ReturnsAsync((SafetyPolicy?)null);
        SafetyPolicy? added = null;
        _policyRepo.Setup(r => r.AddAsync(It.IsAny<SafetyPolicy>(), It.IsAny<CancellationToken>()))
            .Callback<SafetyPolicy, CancellationToken>((value, _) => added = value)
            .ReturnsAsync((SafetyPolicy value, CancellationToken _) => value);

        var result = await _sut.SetSafetyPolicyAsync(1, 2, ValidRequest());

        Assert.Null(added!.StoryLengthTarget);
        Assert.Equal(1500, added.MaxStoryLength);
        Assert.Null(result.StoryLengthTarget);
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_SwitchBackToLevel_ClearsTargetAndDoesNotLowerCap()
    {
        AllowPermission();
        var policy = new SafetyPolicy { Id = 5, ChildProfileId = 1, StoryLengthTarget = 1200, MaxStoryLength = 1320 };
        _policyRepo.Setup(r => r.FirstOrDefaultAsync(
                It.IsAny<Expression<Func<SafetyPolicy, bool>>>(), null,
                It.IsAny<CancellationToken>())).ReturnsAsync(policy);
        _categoryRepo.Setup(r => r.FindAsync(
                It.IsAny<Expression<Func<SafetyPolicyCategory, bool>>>(), null,
                It.IsAny<CancellationToken>())).ReturnsAsync(new List<SafetyPolicyCategory>());
        var request = ValidRequest();
        request.MaxStoryLength = 1320;
        request.StoryLengthTarget = null;

        var result = await _sut.SetSafetyPolicyAsync(1, 2, request);

        Assert.Null(policy.StoryLengthTarget);
        Assert.Equal(1320, policy.MaxStoryLength);
        Assert.Null(result.StoryLengthTarget);
    }

    [Theory]
    [InlineData(50)]
    [InlineData(9001)]
    public async Task SetSafetyPolicyAsync_StoryLengthOutOfRange_ThrowsBadRequest(int target)
    {
        AllowPermission();
        var request = ValidRequest();
        request.StoryLengthTarget = target;

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.SetSafetyPolicyAsync(1, 2, request));

        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_ExistingPolicy_ReplacesCategories()
    {
        AllowPermission();
        var policy = new SafetyPolicy { Id = 5, ChildProfileId = 1 };
        var oldCategories = new List<SafetyPolicyCategory>
        {
            new() { Id = 8, SafetyPolicyId = 5, ContentCategoryId = 2 }
        };
        _policyRepo.Setup(r => r.FirstOrDefaultAsync(
                It.IsAny<Expression<Func<SafetyPolicy, bool>>>(), null,
                It.IsAny<CancellationToken>())).ReturnsAsync(policy);
        _categoryRepo.Setup(r => r.FindAsync(
                It.IsAny<Expression<Func<SafetyPolicyCategory, bool>>>(), null,
                It.IsAny<CancellationToken>())).ReturnsAsync(oldCategories);

        await _sut.SetSafetyPolicyAsync(1, 2, ValidRequest());

        _policyRepo.Verify(r => r.Update(policy), Times.Once);
        _categoryRepo.Verify(r => r.DeleteRange(oldCategories), Times.Once);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_DuplicateCategory_ThrowsBadRequest()
    {
        AllowPermission();
        var request = ValidRequest();
        request.Categories.Add(new SetSafetyPolicyCategoryRequestDto
        {
            ContentCategoryId = 1,
            Rule = PolicyRule.Allowed
        });

        await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.SetSafetyPolicyAsync(1, 2, request));
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_ReadabilityThresholdOutsideRange_ThrowsBadRequest()
    {
        AllowPermission();
        var request = ValidRequest();
        request.ReadabilityScoreThreshold = 101m;

        await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.SetSafetyPolicyAsync(1, 2, request));
    }

    [Fact]
    public async Task GetSafetyPolicyAsync_NotYetSet_ThrowsNotFound()
    {
        _guard.Setup(g => g.EnsureOwnerAsync(1, 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildProfile { Id = 1, OwnerUserId = 2 });
        _policyRepo.Setup(r => r.FirstOrDefaultAsync(
                It.IsAny<Expression<Func<SafetyPolicy, bool>>>(), null,
                It.IsAny<CancellationToken>())).ReturnsAsync((SafetyPolicy?)null);

        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetSafetyPolicyAsync(1, 2));
    }

    [Fact]
    public async Task GetSafetyPolicyAsync_Exists_ReturnsDtoWithCategories()
    {
        _guard.Setup(g => g.EnsureOwnerAsync(1, 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildProfile { Id = 1, OwnerUserId = 2 });
        var policy = new SafetyPolicy
        {
            Id = 5, ChildProfileId = 1, MaxStoryLength = 1500, ConsentRecorded = true,
            ReadabilityScoreThreshold = 62m
        };
        _policyRepo.Setup(r => r.FirstOrDefaultAsync(
                It.IsAny<Expression<Func<SafetyPolicy, bool>>>(), null,
                It.IsAny<CancellationToken>())).ReturnsAsync(policy);
        _categoryRepo.Setup(r => r.FindAsync(
                It.IsAny<Expression<Func<SafetyPolicyCategory, bool>>>(), null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<SafetyPolicyCategory> { new() { SafetyPolicyId = 5, ContentCategoryId = 1, Rule = PolicyRule.Blocked } });

        var result = await _sut.GetSafetyPolicyAsync(1, 2);

        Assert.Equal(1500, result.MaxStoryLength);
        Assert.Equal(62m, result.ReadabilityScoreThreshold);
        Assert.Single(result.Categories);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetSafetyPolicyAsync_TellsWhetherTaleIsOpen_AndKeepsTheParentsChoice(bool open)
    {
        _guard.Setup(g => g.EnsureOwnerAsync(1, 2, It.IsAny<CancellationToken>())).ReturnsAsync(new ChildProfile { Id = 1, OwnerUserId = 2 });
        _policyRepo.Setup(r => r.FirstOrDefaultAsync(It.IsAny<Expression<Func<SafetyPolicy, bool>>>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SafetyPolicy { Id = 5, ChildProfileId = 1, StorytellingSettings = "{\"conversationEnabled\":true,\"voiceInputMode\":\"HandsFree\"}" });
        _categoryRepo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<SafetyPolicyCategory, bool>>>(), null, It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var tale = new Mock<ITaleAvailability>();
        tale.Setup(x => x.IsOpenAsync(It.IsAny<CancellationToken>())).ReturnsAsync(open);
        var service = new SafetyPolicyService(_unitOfWork.Object, _guard.Object, _auditLogWriter.Object, taleAvailability: tale.Object);

        var result = await service.GetSafetyPolicyAsync(1, 2);

        Assert.Equal((open, true, "HandsFree"), (result.StorytellingAvailable, result.StorytellingConversationEnabled, result.StorytellingVoiceInputMode));
    }

    [Fact]
    public async Task DeleteSafetyPolicyAsync_WithoutPermission_ThrowsForbidden()
    {
        _guard.Setup(g => g.EnsureOwnerAsync(1, 3, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ForbiddenException("Không có quyền."));

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.DeleteSafetyPolicyAsync(1, 3));
    }

    [Fact]
    public async Task DeleteSafetyPolicyAsync_Exists_DeletesPolicyAndCascadesCategories()
    {
        AllowPermission();
        _profileRepo.Setup(r => r.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildProfile { Id = 1, Status = ChildProfileStatus.Draft });
        var policy = new SafetyPolicy { Id = 5, ChildProfileId = 1 };
        _policyRepo.Setup(r => r.FirstOrDefaultAsync(
                It.IsAny<Expression<Func<SafetyPolicy, bool>>>(), null,
                It.IsAny<CancellationToken>())).ReturnsAsync(policy);
        var categories = new List<SafetyPolicyCategory> { new() { Id = 8, SafetyPolicyId = 5, ContentCategoryId = 1 } };
        _categoryRepo.Setup(r => r.FindAsync(
                It.IsAny<Expression<Func<SafetyPolicyCategory, bool>>>(), null,
                It.IsAny<CancellationToken>())).ReturnsAsync(categories);

        await _sut.DeleteSafetyPolicyAsync(1, 2);

        _categoryRepo.Verify(r => r.DeleteRange(categories), Times.Once);
        _policyRepo.Verify(r => r.Delete(policy), Times.Once);
        Assert.Single(_audits, audit => audit.Action == "DELETE_SAFETY_POLICY");
    }

    [Fact]
    public async Task DeleteSafetyPolicyAsync_ActiveProfile_ThrowsBadRequest()
    {
        AllowPermission();
        _profileRepo.Setup(r => r.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildProfile { Id = 1, Status = ChildProfileStatus.Active });

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.DeleteSafetyPolicyAsync(1, 2));

        _policyRepo.Verify(r => r.Delete(It.IsAny<SafetyPolicy>()), Times.Never);
        Assert.Empty(_audits);
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_NewPolicy_StoresInteractionFlagsAndDefaults()
    {
        AllowPermission();
        SetupNoPolicy();
        SafetyPolicy? added = null;
        _policyRepo.Setup(repository => repository.AddAsync(
                It.IsAny<SafetyPolicy>(), It.IsAny<CancellationToken>()))
            .Callback<SafetyPolicy, CancellationToken>((value, _) => added = value)
            .ReturnsAsync((SafetyPolicy value, CancellationToken _) => value);
        var request = ValidRequest();
        request.ChildCreationMode = ChildCreationMode.ListenNow;

        var result = await _sut.SetSafetyPolicyAsync(1, 2, request);

        Assert.True(added!.AllowInteractiveStories);
        Assert.True(added.ChildCreationEnabled);
        Assert.Equal(ChildCreationMode.ListenNow, added.ChildCreationMode);
        Assert.False(added.VoiceAnswersEnabled);
        Assert.Equal("ListenNow", result.ChildCreationMode);
        Assert.False(result.VoiceConsentRequired);
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_OwnerEnablesVoiceFirstTimeWithoutAcceptance_ThrowsBadRequest()
    {
        AllowPermission();
        SetupExistingPolicy(new SafetyPolicy
        {
            Id = 5, ChildProfileId = 1, ConsentRecorded = true,
            ConsentPolicyVersion = 1, ConsentedByUserId = 2
        });
        var request = ValidRequest();
        request.VoiceAnswersEnabled = true;

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.SetSafetyPolicyAsync(1, 2, request));
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_OwnerEnablesVoiceWithAcceptance_RecordsVoiceConsent()
    {
        AllowPermission();
        var policy = new SafetyPolicy
        {
            Id = 5, ChildProfileId = 1, ConsentRecorded = true,
            ConsentPolicyVersion = 1, ConsentedByUserId = 2
        };
        SetupExistingPolicy(policy);
        var request = ValidRequest();
        request.VoiceAnswersEnabled = true;
        request.VoiceConsentAccepted = true;

        var result = await _sut.SetSafetyPolicyAsync(1, 2, request);

        Assert.True(policy.VoiceAnswersEnabled);
        Assert.NotNull(policy.VoiceConsentAt);
        Assert.Null(policy.VoiceEnableRequestedAt);
        Assert.False(result.VoiceConsentRequired);
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_DisablingVoice_ClearsFlagAndPendingRequest()
    {
        AllowPermission(userId: 3);
        var policy = new SafetyPolicy
        {
            Id = 5, ChildProfileId = 1, ConsentRecorded = true,
            ConsentPolicyVersion = 1, ConsentedByUserId = 2,
            VoiceAnswersEnabled = true, VoiceConsentAt = DateTime.UtcNow,
            VoiceEnableRequestedAt = DateTime.UtcNow
        };
        SetupExistingPolicy(policy);
        var request = ValidRequest();
        request.VoiceAnswersEnabled = false;

        await _sut.SetSafetyPolicyAsync(1, 3, request);

        Assert.False(policy.VoiceAnswersEnabled);
        Assert.Null(policy.VoiceEnableRequestedAt);
        Assert.NotNull(policy.VoiceConsentAt);
    }

    [Fact]
    public void ConsentPolicy_IsOutdated_ComparesWithCurrentVersion()
    {
        Assert.True(ConsentPolicy.IsOutdated(ConsentPolicy.CurrentVersion - 1));
        Assert.False(ConsentPolicy.IsOutdated(ConsentPolicy.CurrentVersion));
    }

    [Fact]
    public async Task ReconsentAsync_CallerNotOwner_ThrowsForbidden()
    {
        _guard.Setup(guard => guard.EnsureOwnerAsync(1, 3, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ForbiddenException("Không phải Owner."));

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.ReconsentAsync(1, 3));

        _unitOfWork.Verify(unit => unit.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ReconsentAsync_OutdatedVersion_RecordsCurrentVersionAndAudits()
    {
        var policy = new SafetyPolicy
        {
            Id = 5, ChildProfileId = 1, ConsentRecorded = true,
            ConsentPolicyVersion = 0, ConsentedByUserId = 9
        };
        SetupExistingPolicy(policy);

        var result = await _sut.ReconsentAsync(1, 2);

        Assert.Equal(ConsentPolicy.CurrentVersion, policy.ConsentPolicyVersion);
        Assert.Equal(2, policy.ConsentedByUserId);
        Assert.NotNull(policy.ConsentRecordedAt);
        Assert.False(result.ConsentOutdated);
        Assert.Single(_audits, audit => audit.Action == "RECONSENT_SAFETY_POLICY");
    }

    [Fact]
    public async Task ReconsentAsync_OutdatedVersion_DoesNotRestoreEarlierAiIntentConsent()
    {
        var aiConsentAt = DateTime.UtcNow.AddDays(-3);
        var policy = new SafetyPolicy
        {
            Id = 5, ChildProfileId = 1, ConsentRecorded = true, ConsentPolicyVersion = 0,
            ConsentRecordedAt = aiConsentAt.AddDays(-1), ConsentedByUserId = 2,
            VoiceAnswersEnabled = true, VoiceConsentAt = aiConsentAt.AddDays(-1),
            AiIntentUnderstandingEnabled = true, AiIntentConsentAt = aiConsentAt, AiIntentConsentByUserId = 2
        };
        SetupExistingPolicy(policy);
        Assert.False(AiIntentConsentPolicy.IsGranted(policy, 2));

        var result = await _sut.ReconsentAsync(1, 2);

        Assert.False(result.ConsentOutdated);
        Assert.False(result.EffectiveAiIntentUnderstandingEnabled);
        Assert.False(AiIntentConsentPolicy.IsGranted(policy, 2));
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_AiConsentGivenAfterCurrentConsent_IsGranted()
    {
        AllowPermission();
        var policy = new SafetyPolicy
        {
            Id = 5, ChildProfileId = 1, ConsentRecorded = true, ConsentPolicyVersion = ConsentPolicy.CurrentVersion,
            ConsentRecordedAt = DateTime.UtcNow.AddDays(-1), VoiceAnswersEnabled = true, VoiceConsentAt = DateTime.UtcNow.AddDays(-1)
        };
        SetupExistingPolicy(policy);
        var request = ValidRequest();
        request.VoiceAnswersEnabled = true;
        request.AiIntentUnderstandingEnabled = true;
        request.AiIntentConsentAccepted = true;
        request.AiIntentConsentVersion = AiIntentConsentPolicy.CurrentVersion;

        var enabled = await _sut.SetSafetyPolicyAsync(1, 2, request);

        Assert.True(enabled.EffectiveAiIntentUnderstandingEnabled);
    }

    [Fact]
    public async Task ReconsentAsync_AlreadyCurrent_DoesNothing()
    {
        var policy = new SafetyPolicy
        {
            Id = 5, ChildProfileId = 1, ConsentRecorded = true,
            ConsentPolicyVersion = ConsentPolicy.CurrentVersion
        };
        SetupExistingPolicy(policy);

        await _sut.ReconsentAsync(1, 2);

        _policyRepo.Verify(repository => repository.Update(It.IsAny<SafetyPolicy>()), Times.Never);
        Assert.Empty(_audits);
    }

    [Fact]
    public async Task ReconsentAsync_NoPolicyOrNoInitialConsent_Throws()
    {
        SetupNoPolicy();
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.ReconsentAsync(1, 2));

        SetupExistingPolicy(new SafetyPolicy { Id = 5, ChildProfileId = 1, ConsentRecorded = false });
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.ReconsentAsync(1, 2));
    }

    [Fact]
    public async Task GetSafetyPolicyAsync_OutdatedConsent_ReportsOutdatedAndTurnsVoiceOffTemporarily()
    {
        AllowPermission();
        SetupExistingPolicy(new SafetyPolicy
        {
            Id = 5, ChildProfileId = 1, ConsentRecorded = true, ConsentPolicyVersion = 0,
            VoiceAnswersEnabled = true, VoiceConsentAt = DateTime.UtcNow
        });

        var result = await _sut.GetSafetyPolicyAsync(1, 2);

        Assert.True(result.ConsentOutdated);
        Assert.True(result.VoiceAnswersEnabled);
        Assert.False(result.EffectiveVoiceAnswersEnabled);
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_NewPolicyWithoutCategories_FillsBlockedPresetForAgeBand()
    {
        AllowPermission();
        SetupNoPolicy();
        SetupChildAndCategories(AgeBand.Age_6_8);
        var request = ValidRequest();
        request.Categories.Clear();

        var result = await _sut.SetSafetyPolicyAsync(1, 2, request);

        var category = Assert.Single(result.Categories);
        Assert.Equal(7, category.ContentCategoryId);
        Assert.Equal("Blocked", category.Rule);
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_NewPolicyOptOutOfPreset_StoresNoCategories()
    {
        AllowPermission();
        SetupNoPolicy();
        SetupChildAndCategories(AgeBand.Age_6_8);
        var request = ValidRequest();
        request.Categories.Clear();
        request.ApplyAgePreset = false;

        var result = await _sut.SetSafetyPolicyAsync(1, 2, request);

        Assert.Empty(result.Categories);
        _profileRepo.Verify(repository => repository.GetByIdAsync(
            It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_PresetDoesNotOverrideCategoryParentAlreadyDeclared()
    {
        AllowPermission();
        SetupNoPolicy();
        SetupChildAndCategories(AgeBand.Age_6_8);
        var request = ValidRequest();
        request.ApplyAgePreset = true;
        request.Categories = new List<SetSafetyPolicyCategoryRequestDto>
        {
            new() { ContentCategoryId = 7, Rule = PolicyRule.Allowed }
        };

        var result = await _sut.SetSafetyPolicyAsync(1, 2, request);

        var category = Assert.Single(result.Categories);
        Assert.Equal("Allowed", category.Rule);
    }

    [Fact]
    public async Task GetAgePresetAsync_ReturnsBlockedCategoryIdsOfChildAgeBand()
    {
        _guard.Setup(guard => guard.EnsureOwnerAsync(
                1, 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildProfile { Id = 1, OwnerUserId = 2 });
        SetupChildAndCategories(AgeBand.Age_9_10);

        var result = await _sut.GetAgePresetAsync(1, 2);

        Assert.Equal("Age_9_10", result.AgeBand);
        Assert.Equal(new[] { 8 }, result.BlockedCategoryIds);
    }

    [Fact]
    public async Task ApplyAgePresetAsync_ReplacesBlockedKeepsUnrelatedAllowedAndBlockedWins()
    {
        AllowPermission();
        var policy = new SafetyPolicy
        {
            Id = 5, ChildProfileId = 1, ConsentRecorded = true, ConsentPolicyVersion = 1
        };
        _policyRepo.Setup(repository => repository.FirstOrDefaultAsync(
                It.IsAny<Expression<Func<SafetyPolicy, bool>>>(), null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(policy);
        var existing = new List<SafetyPolicyCategory>
        {
            new() { Id = 1, SafetyPolicyId = 5, ContentCategoryId = 1, Rule = PolicyRule.Allowed },
            new() { Id = 2, SafetyPolicyId = 5, ContentCategoryId = 2, Rule = PolicyRule.Blocked },
            new() { Id = 3, SafetyPolicyId = 5, ContentCategoryId = 7, Rule = PolicyRule.Allowed }
        };
        _categoryRepo.Setup(repository => repository.FindAsync(
                It.IsAny<Expression<Func<SafetyPolicyCategory, bool>>>(), null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);
        SetupChildAndCategories(AgeBand.Age_6_8);

        var result = await _sut.ApplyAgePresetAsync(1, 2);

        _categoryRepo.Verify(repository => repository.DeleteRange(
            It.Is<IEnumerable<SafetyPolicyCategory>>(removed =>
                removed.Select(category => category.Id).OrderBy(id => id).SequenceEqual(new[] { 2, 3 }))),
            Times.Once);
        _categoryRepo.Verify(repository => repository.AddAsync(
            It.Is<SafetyPolicyCategory>(category =>
                category.ContentCategoryId == 7 && category.Rule == PolicyRule.Blocked),
            It.IsAny<CancellationToken>()), Times.Once);
        Assert.Contains(result.Categories,
            category => category.ContentCategoryId == 1 && category.Rule == "Allowed");
        Assert.Contains(result.Categories,
            category => category.ContentCategoryId == 7 && category.Rule == "Blocked");
        Assert.DoesNotContain(result.Categories, category => category.ContentCategoryId == 2);
        Assert.Single(_audits, audit => audit.Action == "APPLY_AGE_PRESET");
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_RestrictedRule_ThrowsBadRequest()
    {
        AllowPermission();
        var request = ValidRequest();
        request.Categories = new List<SetSafetyPolicyCategoryRequestDto>
        {
            new() { ContentCategoryId = 1, Rule = PolicyRule.Restricted }
        };

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.SetSafetyPolicyAsync(1, 2, request));
    }

    private void SetupExistingPolicy(SafetyPolicy policy)
    {
        _policyRepo.Setup(repository => repository.FirstOrDefaultAsync(
                It.IsAny<Expression<Func<SafetyPolicy, bool>>>(), null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(policy);
        _categoryRepo.Setup(repository => repository.FindAsync(
                It.IsAny<Expression<Func<SafetyPolicyCategory, bool>>>(), null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<SafetyPolicyCategory>());
    }

    private void SetupNoPolicy() => _policyRepo.Setup(repository => repository.FirstOrDefaultAsync(
            It.IsAny<Expression<Func<SafetyPolicy, bool>>>(), null,
            It.IsAny<CancellationToken>()))
        .ReturnsAsync((SafetyPolicy?)null);

    private void SetupChildAndCategories(AgeBand ageBand)
    {
        _profileRepo.Setup(repository => repository.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildProfile { Id = 1, AgeBand = ageBand });
        var category7 = new ContentCategory { Id = 7, Code = "HORROR", IsActive = true };
        category7.DefaultBlockedAgeBands.Add("Age_6_8");
        var category8 = new ContentCategory { Id = 8, Code = "VIOLENCE", IsActive = true };
        category8.DefaultBlockedAgeBands.Add("Age_9_10");
        var category9 = new ContentCategory { Id = 9, Code = "ANIMALS", IsActive = true };
        _contentCategoryRepo.Setup(repository => repository.FindAsync(
                It.IsAny<Expression<Func<ContentCategory, bool>>>(), null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ContentCategory> { category7, category8, category9 });
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_MissingChildFeatureFields_KeepCurrentValues()
    {
        AllowPermission();
        var policy = new SafetyPolicy { Id = 5, ChildProfileId = 1, QuizEnabled = false, RewardsEnabled = false };
        _policyRepo.Setup(r => r.FirstOrDefaultAsync(
                It.IsAny<Expression<Func<SafetyPolicy, bool>>>(), null,
                It.IsAny<CancellationToken>())).ReturnsAsync(policy);
        _categoryRepo.Setup(r => r.FindAsync(
                It.IsAny<Expression<Func<SafetyPolicyCategory, bool>>>(), null,
                It.IsAny<CancellationToken>())).ReturnsAsync(new List<SafetyPolicyCategory>());

        var result = await _sut.SetSafetyPolicyAsync(1, 2, ValidRequest());

        Assert.False(policy.QuizEnabled);
        Assert.False(policy.RewardsEnabled);
        Assert.True(policy.NotebookEnabled);
        Assert.False(result.QuizEnabled);
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_ChildFeatureFields_AreSaved()
    {
        AllowPermission();
        var policy = new SafetyPolicy { Id = 5, ChildProfileId = 1 };
        _policyRepo.Setup(r => r.FirstOrDefaultAsync(
                It.IsAny<Expression<Func<SafetyPolicy, bool>>>(), null,
                It.IsAny<CancellationToken>())).ReturnsAsync(policy);
        _categoryRepo.Setup(r => r.FindAsync(
                It.IsAny<Expression<Func<SafetyPolicyCategory, bool>>>(), null,
                It.IsAny<CancellationToken>())).ReturnsAsync(new List<SafetyPolicyCategory>());
        var request = ValidRequest();
        request.QuizEnabled = false;
        request.NotebookEnabled = false;
        request.LibraryBrowseEnabled = false;
        request.ReflectionEnabled = false;
        request.RewardsEnabled = false;

        var result = await _sut.SetSafetyPolicyAsync(1, 2, request);

        Assert.False(policy.QuizEnabled || policy.NotebookEnabled || policy.LibraryBrowseEnabled
                     || policy.ReflectionEnabled || policy.RewardsEnabled);
        Assert.False(result.QuizEnabled || result.NotebookEnabled || result.LibraryBrowseEnabled
                     || result.ReflectionEnabled || result.RewardsEnabled);
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_ChildFeatureFields_AreInAuditBeforeAndAfter()
    {
        AllowPermission();
        var policy = new SafetyPolicy { Id = 5, ChildProfileId = 1 };
        _policyRepo.Setup(r => r.FirstOrDefaultAsync(
                It.IsAny<Expression<Func<SafetyPolicy, bool>>>(), null,
                It.IsAny<CancellationToken>())).ReturnsAsync(policy);
        _categoryRepo.Setup(r => r.FindAsync(
                It.IsAny<Expression<Func<SafetyPolicyCategory, bool>>>(), null,
                It.IsAny<CancellationToken>())).ReturnsAsync(new List<SafetyPolicyCategory>());
        var request = ValidRequest();
        request.QuizEnabled = false;
        request.NotebookEnabled = false;
        request.LibraryBrowseEnabled = false;
        request.ReflectionEnabled = false;
        request.RewardsEnabled = false;

        await _sut.SetSafetyPolicyAsync(1, 2, request);

        var audit = _audits.Single(a => a.Action == "SET_SAFETY_POLICY");
        foreach (var field in new[]
                 {
                     "QuizEnabled", "NotebookEnabled", "LibraryBrowseEnabled", "ReflectionEnabled", "RewardsEnabled"
                 })
        {
            Assert.Contains($"\"{field}\":true", audit.Before);
            Assert.Contains($"\"{field}\":false", audit.After);
        }
    }

    [Fact]
    public void NewSafetyPolicy_EnablesEveryChildFeature()
    {
        var policy = new SafetyPolicy();
        Assert.True(policy.QuizEnabled && policy.NotebookEnabled && policy.LibraryBrowseEnabled
                    && policy.ReflectionEnabled && policy.RewardsEnabled);
    }

    private void SeedChild(AgeBand band, int? readingLevel)
    {
        _profileRepo.Setup(r => r.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildProfile { Id = 1, OwnerUserId = 2, AgeBand = band, Status = ChildProfileStatus.Active });
        _unitOfWork.Setup(u => u.Repository<LearningProfile>()).Returns(_learningRepo.Object);
        _learningRepo.Setup(r => r.FirstOrDefaultAsync(
                It.IsAny<Expression<Func<LearningProfile, bool>>>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(readingLevel is null ? null : new LearningProfile { ChildProfileId = 1, ReadingLevel = readingLevel.Value });
    }

    [Theory]
    [InlineData(AgeBand.Age_6_8, 2, 1200)]
    [InlineData(AgeBand.Age_9_10, 2, 1600)]
    [InlineData(AgeBand.Age_6_8, 2, 250)]
    public async Task SetSafetyPolicyAsync_StoryLengthOutsideLowerOnlyRange_IsRejected(AgeBand band, int level, int length)
    {
        AllowPermission();
        SeedChild(band, level);
        var request = ValidRequest();
        request.StoryLengthTarget = length;

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.SetSafetyPolicyAsync(1, 2, request));

        Assert.Contains("300", error.Message);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(AgeBand.Age_6_8, 2, 300)]
    [InlineData(AgeBand.Age_6_8, 2, 900)]
    [InlineData(AgeBand.Age_6_8, 4, 1500)]
    [InlineData(AgeBand.Age_9_10, 2, 1500)]
    [InlineData(AgeBand.Age_6_8, null, 900)]
    [InlineData(AgeBand.Age_9_10, null, 1500)]
    public async Task SetSafetyPolicyAsync_StoryLengthWithinRange_IsSaved(AgeBand band, int? level, int length)
    {
        AllowPermission();
        SeedChild(band, level);
        var policy = new SafetyPolicy { Id = 5, ChildProfileId = 1, ConsentRecorded = true };
        SetupExistingPolicy(policy);
        var request = ValidRequest();
        request.StoryLengthTarget = length;

        var result = await _sut.SetSafetyPolicyAsync(1, 2, request);

        Assert.Equal(length, result.StoryLengthTarget);
        Assert.Equal(length, policy.StoryLengthTarget);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_StoryLength_UsesConfiguredDefault()
    {
        AllowPermission();
        SeedChild(AgeBand.Age_6_8, 2);
        var sut = new SafetyPolicyService(_unitOfWork.Object, _guard.Object, _auditLogWriter.Object,
            new LearningBatchOptions { YoungerTargetWords = 800 });
        var request = ValidRequest();
        request.StoryLengthTarget = 850;

        var error = await Assert.ThrowsAsync<BadRequestException>(() => sut.SetSafetyPolicyAsync(1, 2, request));

        Assert.Contains("800", error.Message);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    private void AllowPermission(int userId = 2)
    {
        _guard.Setup(g => g.EnsureOwnerAsync(
                1, userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildProfile { Id = 1, OwnerUserId = userId });
        _guard.Setup(g => g.EnsureOwnerAsync(1, userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildProfile { Id = 1, OwnerUserId = userId });
    }

    private static SetSafetyPolicyRequestDto ValidRequest() => new()
    {
        MaxStoryLength = 1500,
        ConsentRecorded = true,
        ReadabilityScoreThreshold = 60m,
        Categories = new List<SetSafetyPolicyCategoryRequestDto>
        {
            new() { ContentCategoryId = 1, Rule = PolicyRule.Blocked }
        }
    };

    [Fact]
    public async Task SetSafetyPolicyAsync_SavesStorytellingSettingsAndShowsChildPreferences()
    {
        var child = new ChildProfile { Id = 1, OwnerUserId = 2, StorytellingPreferences = "{\"playbackRate\":0.85,\"conversationMuted\":true}" };
        _guard.Setup(g => g.EnsureOwnerAsync(1, 2, It.IsAny<CancellationToken>())).ReturnsAsync(child);
        var policy = new SafetyPolicy { Id = 5, ChildProfileId = 1, ConsentRecorded = true, ConsentPolicyVersion = ConsentPolicy.CurrentVersion };
        SetupExistingPolicy(policy);
        var request = ValidRequest();
        request.StorytellingConversationEnabled = false;
        request.StorytellingVoiceInputMode = StorytellingVoiceInputMode.PushToTalk;
        request.StorytellingBedtimeMode = true;

        var dto = await _sut.SetSafetyPolicyAsync(1, 2, request);

        Assert.False(dto.StorytellingConversationEnabled);
        Assert.Equal("PushToTalk", dto.StorytellingVoiceInputMode);
        Assert.True(dto.StorytellingBedtimeMode);
        Assert.Equal(0.85, dto.ChildStorytellingPlaybackRate);
        Assert.True(dto.ChildStorytellingConversationMuted);
        Assert.Equal(new StorytellingSettings(false, StorytellingVoiceInputMode.PushToTalk, true),
            StorytellingSettings.Parse(policy.StorytellingSettings));
        Assert.Contains("StorytellingSettings", _audits.Last().After);
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_WithoutStorytellingFields_KeepsStoredSettings()
    {
        AllowPermission();
        var stored = new StorytellingSettings(BedtimeMode: true).ToJson();
        var policy = new SafetyPolicy
        {
            Id = 5, ChildProfileId = 1, ConsentRecorded = true, ConsentPolicyVersion = ConsentPolicy.CurrentVersion,
            StorytellingSettings = stored
        };
        SetupExistingPolicy(policy);

        var dto = await _sut.SetSafetyPolicyAsync(1, 2, ValidRequest());

        Assert.Equal(stored, policy.StorytellingSettings);
        Assert.True(dto.StorytellingBedtimeMode);
        Assert.True(dto.StorytellingConversationEnabled);
        Assert.Equal("WindowAndPushToTalk", dto.StorytellingVoiceInputMode);
    }

    [Fact]
    public async Task SetSafetyPolicyAsync_ResetChildPreferences_ClearsThemOnTheProfile()
    {
        var child = new ChildProfile { Id = 1, OwnerUserId = 2, StorytellingPreferences = "{\"playbackRate\":1.2}" };
        _guard.Setup(g => g.EnsureOwnerAsync(1, 2, It.IsAny<CancellationToken>())).ReturnsAsync(child);
        SetupExistingPolicy(new SafetyPolicy { Id = 5, ChildProfileId = 1, ConsentRecorded = true, ConsentPolicyVersion = ConsentPolicy.CurrentVersion });
        var request = ValidRequest();
        request.ResetChildStorytellingPreferences = true;

        var dto = await _sut.SetSafetyPolicyAsync(1, 2, request);

        Assert.Null(child.StorytellingPreferences);
        Assert.Null(dto.ChildStorytellingPlaybackRate);
        Assert.False(dto.ChildStorytellingConversationMuted);
        _profileRepo.Verify(r => r.Update(child), Times.Once);
    }
}
