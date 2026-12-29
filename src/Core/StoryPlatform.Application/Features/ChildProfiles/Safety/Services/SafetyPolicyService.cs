using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Safety;
using StoryPlatform.Application.Features.ChildProfiles.Safety.DTOs;
using StoryPlatform.Application.Features.ChildProfiles.Safety.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.ContentGeneration;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Services;

namespace StoryPlatform.Application.Features.ChildProfiles.Safety.Services;

public class SafetyPolicyService : ISafetyPolicyService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IChildProfileAccessGuard _accessGuard;
    private readonly IAuditLogWriter _auditLogWriter;
    private readonly LearningBatchOptions _learningOptions;
    private readonly StorytellingSessionMemory? _sessionMemory;
    private readonly ITaleAvailability? _taleAvailability;

    public SafetyPolicyService(
        IUnitOfWork unitOfWork,
        IChildProfileAccessGuard accessGuard,
        IAuditLogWriter auditLogWriter,
        LearningBatchOptions? learningOptions = null,
        StorytellingSessionMemory? sessionMemory = null,
        ITaleAvailability? taleAvailability = null)
    {
        _unitOfWork = unitOfWork;
        _accessGuard = accessGuard;
        _auditLogWriter = auditLogWriter;
        _learningOptions = learningOptions ?? new LearningBatchOptions();
        _sessionMemory = sessionMemory;
        _taleAvailability = taleAvailability;
    }

    public async Task<SafetyPolicyDto> SetSafetyPolicyAsync(
        int childProfileId, int currentUserId, SetSafetyPolicyRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var child = await _accessGuard.EnsureOwnerAsync(
            childProfileId, currentUserId, cancellationToken);
        var isOwner = true;
        ValidateRequest(request);
        await EnsureStoryLengthWithinDefaultAsync(childProfileId, request.StoryLengthTarget, cancellationToken);

        var policyRepo = _unitOfWork.Repository<SafetyPolicy>();
        var policy = await policyRepo.FirstOrDefaultAsync(
            value => value.ChildProfileId == childProfileId,
            cancellationToken: cancellationToken);

        var needsConsent = policy == null || !policy.ConsentRecorded;
        if (needsConsent)
        {
            if (!request.ConsentRecorded)
            {
                throw new BadRequestException(
                    "Phải xác nhận đồng thuận (consent) trước khi lưu quy tắc an toàn.");
            }
        }

        var categoryRepo = _unitOfWork.Repository<SafetyPolicyCategory>();
        object? beforeState = null;
        if (policy == null)
        {
            // Hồ sơ mới mặc định nhận danh sách Blocked theo age_band, trừ khi phụ huynh tắt preset.
            var applyPreset = request.ApplyAgePreset ?? request.Categories.Count == 0;
            if (applyPreset)
            {
                var profile = await _unitOfWork.Repository<ChildProfile>()
                    .GetByIdAsync(childProfileId, cancellationToken)
                    ?? throw new NotFoundException("Hồ sơ trẻ", childProfileId);
                var presetIds = await GetBlockedPresetIdsAsync(profile.AgeBand, cancellationToken);
                foreach (var presetId in presetIds
                             .Where(id => request.Categories.All(category => category.ContentCategoryId != id)))
                {
                    request.Categories.Add(new SetSafetyPolicyCategoryRequestDto
                    {
                        ContentCategoryId = presetId,
                        Rule = PolicyRule.Blocked
                    });
                }
            }

            policy = new SafetyPolicy { ChildProfileId = childProfileId };
            ApplyRequest(policy, request, isOwner);
            await policyRepo.AddAsync(policy, cancellationToken);
        }
        else
        {
            var existingCategories = await categoryRepo.FindAsync(
                value => value.SafetyPolicyId == policy.Id,
                cancellationToken: cancellationToken);

            beforeState = Snapshot(policy, existingCategories.Select(ToCategoryDto));

            // Attach the original timestamp before changing it so a concurrent consent revocation wins.
            policyRepo.Update(policy);
            ApplyRequest(policy, request, isOwner);
            policy.UpdatedAt = DateTime.UtcNow;

            if (existingCategories.Count > 0)
            {
                categoryRepo.DeleteRange(existingCategories);
            }
        }

        if (needsConsent)
        {
            RecordConsent(policy, currentUserId);
        }
        ApplyAiIntentSetting(policy, request, currentUserId);
        ApplyStorytellingSettings(policy, request);
        if (request.ResetChildStorytellingPreferences && child.StorytellingPreferences is not null)
        {
            child.StorytellingPreferences = null;
            _unitOfWork.Repository<ChildProfile>().Update(child);
        }

        foreach (var category in request.Categories)
        {
            await categoryRepo.AddAsync(new SafetyPolicyCategory
            {
                SafetyPolicy = policy,
                ContentCategoryId = category.ContentCategoryId,
                Rule = category.Rule
            }, cancellationToken);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        if (!policy.VoiceAnswersEnabled
            || !policy.AiIntentUnderstandingEnabled
            || !StorytellingSettings.Parse(policy.StorytellingSettings).ConversationEnabled)
        {
            _sessionMemory?.ClearChild(childProfileId);
        }

        var categoryDtos = request.Categories.Select(value => new SafetyPolicyCategoryDto
        {
            ContentCategoryId = value.ContentCategoryId,
            Rule = value.Rule.ToString()
        }).ToList();

        await _auditLogWriter.LogAsync(
            currentUserId, "SET_SAFETY_POLICY", nameof(SafetyPolicy), policy.Id,
            beforeState, Snapshot(policy, categoryDtos), cancellationToken);
        if (needsConsent)
        {
            await _auditLogWriter.LogAsync(
                currentUserId, "RECORD_SAFETY_CONSENT", nameof(SafetyPolicy), policy.Id,
                null,
                new { policy.ChildProfileId, policy.ConsentPolicyVersion, policy.ConsentedByUserId },
                cancellationToken);
        }

        return await MapToDtoAsync(policy, categoryDtos, currentUserId, child, cancellationToken);
    }

    public async Task<SafetyPolicyDto> GetSafetyPolicyAsync(
        int childProfileId, int currentUserId, CancellationToken cancellationToken = default)
    {
        var child = await _accessGuard.EnsureOwnerAsync(childProfileId, currentUserId, cancellationToken);

        var policy = await _unitOfWork.Repository<SafetyPolicy>().FirstOrDefaultAsync(
            value => value.ChildProfileId == childProfileId, cancellationToken: cancellationToken);
        if (policy == null)
        {
            throw new NotFoundException("Safety Policy của hồ sơ trẻ", childProfileId);
        }

        var categories = await _unitOfWork.Repository<SafetyPolicyCategory>().FindAsync(
            value => value.SafetyPolicyId == policy.Id, cancellationToken: cancellationToken);

        return await MapToDtoAsync(policy, categories.Select(ToCategoryDto).ToList(), currentUserId, child, cancellationToken);
    }

    public async Task<SafetyPolicyDto> ReconsentAsync(
        int childProfileId, int currentUserId, CancellationToken cancellationToken = default)
    {
        var child = await _accessGuard.EnsureOwnerAsync(childProfileId, currentUserId, cancellationToken);

        var policyRepo = _unitOfWork.Repository<SafetyPolicy>();
        var policy = await policyRepo.FirstOrDefaultAsync(
            value => value.ChildProfileId == childProfileId, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("Safety Policy của hồ sơ trẻ", childProfileId);
        if (!policy.ConsentRecorded)
        {
            throw new BadRequestException(
                "Hồ sơ chưa có consent ban đầu — hãy lưu Safety Policy kèm xác nhận đồng thuận.");
        }

        var categories = await _unitOfWork.Repository<SafetyPolicyCategory>().FindAsync(
            value => value.SafetyPolicyId == policy.Id, cancellationToken: cancellationToken);
        var categoryDtos = categories.Select(ToCategoryDto).ToList();
        if (!ConsentPolicy.IsOutdated(policy.ConsentPolicyVersion))
        {
            return await MapToDtoAsync(policy, categoryDtos, currentUserId, child, cancellationToken);
        }

        var previousVersion = policy.ConsentPolicyVersion;
        policyRepo.Update(policy);
        RecordConsent(policy, currentUserId);
        policy.UpdatedAt = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        await _auditLogWriter.LogAsync(
            currentUserId, "RECONSENT_SAFETY_POLICY", nameof(SafetyPolicy), policy.Id,
            new { consentPolicyVersion = previousVersion },
            new { consentPolicyVersion = policy.ConsentPolicyVersion },
            cancellationToken);

        return await MapToDtoAsync(policy, categoryDtos, currentUserId, child, cancellationToken);
    }

    public async Task<AgePresetDto> GetAgePresetAsync(
        int childProfileId, int currentUserId, CancellationToken cancellationToken = default)
    {
        await _accessGuard.EnsureOwnerAsync(childProfileId, currentUserId, cancellationToken);
        var child = await _unitOfWork.Repository<ChildProfile>()
            .GetByIdAsync(childProfileId, cancellationToken)
            ?? throw new NotFoundException("Hồ sơ trẻ", childProfileId);

        return new AgePresetDto
        {
            AgeBand = child.AgeBand.ToString(),
            BlockedCategoryIds = await GetBlockedPresetIdsAsync(child.AgeBand, cancellationToken)
        };
    }

    public async Task<SafetyPolicyDto> ApplyAgePresetAsync(
        int childProfileId, int currentUserId, CancellationToken cancellationToken = default)
    {
        await _accessGuard.EnsureOwnerAsync(
            childProfileId, currentUserId, cancellationToken);
        var child = await _unitOfWork.Repository<ChildProfile>()
            .GetByIdAsync(childProfileId, cancellationToken)
            ?? throw new NotFoundException("Hồ sơ trẻ", childProfileId);
        var policyRepo = _unitOfWork.Repository<SafetyPolicy>();
        var policy = await policyRepo.FirstOrDefaultAsync(
            value => value.ChildProfileId == childProfileId, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("Safety Policy của hồ sơ trẻ", childProfileId);

        var presetIds = await GetBlockedPresetIdsAsync(child.AgeBand, cancellationToken);
        var categoryRepo = _unitOfWork.Repository<SafetyPolicyCategory>();
        var existing = await categoryRepo.FindAsync(
            value => value.SafetyPolicyId == policy.Id, cancellationToken: cancellationToken);
        var before = Snapshot(policy, existing.Select(ToCategoryDto));

        // Thay toàn bộ Blocked bằng preset; giữ Allowed trừ danh mục nay bị Blocked.
        var toRemove = existing
            .Where(category => category.Rule == PolicyRule.Blocked
                               || presetIds.Contains(category.ContentCategoryId))
            .ToList();
        if (toRemove.Count > 0)
        {
            categoryRepo.DeleteRange(toRemove);
        }

        foreach (var presetId in presetIds)
        {
            await categoryRepo.AddAsync(new SafetyPolicyCategory
            {
                SafetyPolicyId = policy.Id,
                ContentCategoryId = presetId,
                Rule = PolicyRule.Blocked
            }, cancellationToken);
        }

        policyRepo.Update(policy);
        policy.UpdatedAt = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var resultCategories = existing.Except(toRemove).Select(ToCategoryDto)
            .Concat(presetIds.Select(id => new SafetyPolicyCategoryDto
            {
                ContentCategoryId = id,
                Rule = PolicyRule.Blocked.ToString()
            })).ToList();
        await _auditLogWriter.LogAsync(
            currentUserId, "APPLY_AGE_PRESET", nameof(SafetyPolicy), policy.Id,
            before, Snapshot(policy, resultCategories), cancellationToken);

        return await MapToDtoAsync(policy, resultCategories, currentUserId, child, cancellationToken);
    }

    public async Task DeleteSafetyPolicyAsync(
        int childProfileId, int currentUserId, CancellationToken cancellationToken = default)
    {
        await _accessGuard.EnsureOwnerAsync(childProfileId, currentUserId, cancellationToken);

        var profile = await _unitOfWork.Repository<ChildProfile>().GetByIdAsync(childProfileId, cancellationToken)
                      ?? throw new NotFoundException("Hồ sơ trẻ", childProfileId);
        if (profile.Status == ChildProfileStatus.Active)
        {
            throw new BadRequestException(
                "Không thể xóa Safety Policy của hồ sơ đang Active — trẻ đang dùng quy tắc này.");
        }

        var policyRepo = _unitOfWork.Repository<SafetyPolicy>();
        var policy = await policyRepo.FirstOrDefaultAsync(
            value => value.ChildProfileId == childProfileId, cancellationToken: cancellationToken);
        if (policy == null)
        {
            throw new NotFoundException("Safety Policy của hồ sơ trẻ", childProfileId);
        }

        var categoryRepo = _unitOfWork.Repository<SafetyPolicyCategory>();
        var categories = await categoryRepo.FindAsync(
            value => value.SafetyPolicyId == policy.Id, cancellationToken: cancellationToken);
        if (categories.Count > 0)
        {
            categoryRepo.DeleteRange(categories);
        }

        policyRepo.Delete(policy);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        if (!policy.VoiceAnswersEnabled
            || !policy.AiIntentUnderstandingEnabled
            || !StorytellingSettings.Parse(policy.StorytellingSettings).ConversationEnabled)
        {
            _sessionMemory?.ClearChild(childProfileId);
        }

        await _auditLogWriter.LogAsync(
            currentUserId, "DELETE_SAFETY_POLICY", nameof(SafetyPolicy), policy.Id,
            Snapshot(policy, categories.Select(ToCategoryDto)), null, cancellationToken);
    }

    private static void RecordConsent(SafetyPolicy policy, int consentedByUserId)
    {
        policy.ConsentRecorded = true;
        policy.ConsentRecordedAt = DateTime.UtcNow;
        policy.ConsentPolicyVersion = ConsentPolicy.CurrentVersion;
        policy.ConsentedByUserId = consentedByUserId;
    }

    private static void ApplyRequest(
        SafetyPolicy policy, SetSafetyPolicyRequestDto request, bool isOwner)
    {
        policy.StoryLengthTarget = request.StoryLengthTarget;
        policy.MaxStoryLength = StoryLengthRules.CapFor(request.StoryLengthTarget, request.MaxStoryLength);
        policy.RequiredApprovalMode = request.RequiredApprovalMode;
        policy.ParentalGateEnabled = request.ParentalGateEnabled;
        policy.ReadabilityScoreThreshold = request.ReadabilityScoreThreshold;
        policy.SafetyScoreThreshold = request.SafetyScoreThreshold;
        policy.AllowInteractiveStories = request.AllowInteractiveStories;
        policy.ChildCreationEnabled = request.ChildCreationEnabled;
        policy.ChildCreationMode = request.ChildCreationMode;
        if (request.QuizEnabled is bool quiz) policy.QuizEnabled = quiz;
        if (request.NotebookEnabled is bool notebook) policy.NotebookEnabled = notebook;
        if (request.LibraryBrowseEnabled is bool browse) policy.LibraryBrowseEnabled = browse;
        if (request.ReflectionEnabled is bool reflection) policy.ReflectionEnabled = reflection;
        if (request.RewardsEnabled is bool rewards) policy.RewardsEnabled = rewards;
        ApplyVoiceSetting(policy, request, isOwner);
    }

    private static void ApplyVoiceSetting(
        SafetyPolicy policy, SetSafetyPolicyRequestDto request, bool isOwner)
    {
        if (!request.VoiceAnswersEnabled)
        {
            policy.VoiceAnswersEnabled = false;
            policy.VoiceEnableRequestedAt = null;
            return;
        }

        if (policy.VoiceConsentAt.HasValue)
        {
            policy.VoiceAnswersEnabled = true;
            policy.VoiceEnableRequestedAt = null;
            return;
        }

        if (isOwner)
        {
            if (!request.VoiceConsentAccepted)
            {
                throw new BadRequestException(
                    "Owner cần đồng ý mục (e) về nhận dạng giọng nói trước khi bật.");
            }

            policy.VoiceConsentAt = DateTime.UtcNow;
            policy.VoiceAnswersEnabled = true;
            policy.VoiceEnableRequestedAt = null;
            return;
        }

        policy.VoiceAnswersEnabled = false;
        policy.VoiceEnableRequestedAt = DateTime.UtcNow;
    }

    private static SafetyPolicyCategoryDto ToCategoryDto(SafetyPolicyCategory category) => new()
    {
        ContentCategoryId = category.ContentCategoryId,
        Rule = category.Rule.ToString()
    };

    // SetSafetyPolicyAsync verifies Owner access before reaching this method.
    private static void ApplyAiIntentSetting(SafetyPolicy policy, SetSafetyPolicyRequestDto request, int ownerUserId)
    {
        if (request.AiIntentUnderstandingEnabled == true)
        {
            if (!AiIntentConsentPolicy.HasEffectiveVoice(policy) || !request.AiIntentConsentAccepted
                || request.AiIntentConsentVersion != AiIntentConsentPolicy.CurrentVersion)
                throw new BadRequestException("Cần bật giọng nói và xác nhận đồng ý gửi câu hỏi đến Google Vertex AI.");

            policy.AiIntentUnderstandingEnabled = true;
            policy.AiIntentConsentAt = DateTime.UtcNow;
            policy.AiIntentConsentByUserId = ownerUserId;
        }
        else if (request.AiIntentUnderstandingEnabled == false || !AiIntentConsentPolicy.HasEffectiveVoice(policy))
        {
            policy.AiIntentUnderstandingEnabled = false;
            policy.AiIntentConsentAt = null;
            policy.AiIntentConsentByUserId = null;
        }
    }

    private static object Snapshot(SafetyPolicy policy, IEnumerable<SafetyPolicyCategoryDto> categories) => new
    {
        policy.MaxStoryLength,
        policy.StoryLengthTarget,
        RequiredApprovalMode = policy.RequiredApprovalMode.ToString(),
        policy.ParentalGateEnabled,
        policy.SafetyScoreThreshold,
        policy.ReadabilityScoreThreshold,
        policy.AllowInteractiveStories,
        policy.ChildCreationEnabled,
        ChildCreationMode = policy.ChildCreationMode.ToString(),
        policy.QuizEnabled,
        policy.NotebookEnabled,
        policy.LibraryBrowseEnabled,
        policy.ReflectionEnabled,
        policy.RewardsEnabled,
        policy.VoiceAnswersEnabled,
        policy.VoiceConsentAt,
        policy.AiIntentUnderstandingEnabled,
        policy.AiIntentConsentAt,
        policy.AiIntentConsentByUserId,
        policy.StorytellingSettings,
        Categories = categories.Select(c => new { c.ContentCategoryId, c.Rule }).ToList()
    };

    private async Task<SafetyPolicyDto> MapToDtoAsync(
        SafetyPolicy policy, List<SafetyPolicyCategoryDto> categories, int ownerUserId, ChildProfile? child, CancellationToken cancellationToken)
    {
        var dto = MapToDto(policy, categories, ownerUserId, child);
        if (_taleAvailability is not null) dto.StorytellingAvailable = await _taleAvailability.IsOpenAsync(cancellationToken);
        return dto;
    }

    private static SafetyPolicyDto MapToDto(
        SafetyPolicy policy, List<SafetyPolicyCategoryDto> categories, int ownerUserId, ChildProfile? child)
    {
        var storytelling = StorytellingSettings.Parse(policy.StorytellingSettings);
        var preferences = StorytellingPreferences.Parse(child?.StorytellingPreferences);
        return new SafetyPolicyDto
        {
            StorytellingConversationEnabled = storytelling.ConversationEnabled,
            StorytellingVoiceInputMode = storytelling.VoiceInputMode.ToString(),
            StorytellingBedtimeMode = storytelling.BedtimeMode,
            ChildStorytellingPlaybackRate = preferences.PlaybackRate,
            ChildStorytellingConversationMuted = preferences.ConversationMuted,
            Id = policy.Id,
            ChildProfileId = policy.ChildProfileId,
            MaxStoryLength = policy.MaxStoryLength,
            StoryLengthTarget = policy.StoryLengthTarget,
            RequiredApprovalMode = policy.RequiredApprovalMode.ToString(),
            ParentalGateEnabled = policy.ParentalGateEnabled,
            ConsentRecorded = policy.ConsentRecorded,
            ConsentRecordedAt = policy.ConsentRecordedAt,
            ConsentPolicyVersion = policy.ConsentPolicyVersion,
            ConsentedByUserId = policy.ConsentedByUserId,
            SafetyScoreThreshold = policy.SafetyScoreThreshold,
            ReadabilityScoreThreshold = policy.ReadabilityScoreThreshold,
            AllowInteractiveStories = policy.AllowInteractiveStories,
            ChildCreationEnabled = policy.ChildCreationEnabled,
            ChildCreationMode = policy.ChildCreationMode.ToString(),
            VoiceAnswersEnabled = policy.VoiceAnswersEnabled,
            VoiceConsentAt = policy.VoiceConsentAt,
            VoiceConsentRequired = policy.VoiceEnableRequestedAt.HasValue,
            ConsentOutdated = ConsentPolicy.IsOutdated(policy.ConsentPolicyVersion),
            EffectiveVoiceAnswersEnabled = policy.VoiceAnswersEnabled
                                           && !ConsentPolicy.IsOutdated(policy.ConsentPolicyVersion),
            AiIntentUnderstandingEnabled = policy.AiIntentUnderstandingEnabled,
            AiIntentConsentAt = policy.AiIntentConsentAt,
            EffectiveAiIntentUnderstandingEnabled = AiIntentConsentPolicy.IsGranted(policy, ownerUserId),
            QuizEnabled = policy.QuizEnabled,
            NotebookEnabled = policy.NotebookEnabled,
            LibraryBrowseEnabled = policy.LibraryBrowseEnabled,
            ReflectionEnabled = policy.ReflectionEnabled,
            RewardsEnabled = policy.RewardsEnabled,
            Categories = categories
        };
    }

    private static void ApplyStorytellingSettings(SafetyPolicy policy, SetSafetyPolicyRequestDto request)
    {
        var current = StorytellingSettings.Parse(policy.StorytellingSettings);
        policy.StorytellingSettings = (current with
        {
            AiIntentConsentVersion = !policy.AiIntentUnderstandingEnabled ? null
                : request.AiIntentUnderstandingEnabled == true ? AiIntentConsentPolicy.CurrentVersion : current.AiIntentConsentVersion,
            ConversationEnabled = request.StorytellingConversationEnabled ?? current.ConversationEnabled,
            VoiceInputMode = request.StorytellingVoiceInputMode is { } mode && Enum.IsDefined(mode) ? mode : current.VoiceInputMode,
            BedtimeMode = request.StorytellingBedtimeMode ?? current.BedtimeMode
        }).ToJson();
    }

    private async Task<List<int>> GetBlockedPresetIdsAsync(
        AgeBand ageBand, CancellationToken cancellationToken)
    {
        var bandName = ageBand.ToString();
        var categories = await _unitOfWork.Repository<ContentCategory>().FindAsync(
            value => value.IsActive, cancellationToken: cancellationToken);
        return categories
            .Where(value => value.DefaultBlockedAgeBands.Contains(bandName))
            .Select(value => value.Id)
            .ToList();
    }

    /// <summary>Phụ huynh chỉ được hạ độ dài truyện so với mặc định theo tuổi và mức đọc của bé.</summary>
    private async Task EnsureStoryLengthWithinDefaultAsync(
        int childProfileId, int? storyLengthTarget, CancellationToken cancellationToken)
    {
        if (storyLengthTarget is not > 0) return;

        var child = await _unitOfWork.Repository<ChildProfile>().GetByIdAsync(childProfileId, cancellationToken)
                    ?? throw new NotFoundException("Hồ sơ trẻ", childProfileId);
        var learning = await _unitOfWork.Repository<LearningProfile>().FirstOrDefaultAsync(
            value => value.ChildProfileId == childProfileId, cancellationToken: cancellationToken);
        var ageBand = child.AgeBand == AgeBand.Age_9_10 ? "9-10" : "6-8";
        var levelDefault = _learningOptions.Profile(ageBand, readingLevel: learning?.ReadingLevel).TargetWords;
        if (storyLengthTarget > levelDefault)
        {
            throw new BadRequestException(
                $"Độ dài truyện chỉ được từ {StoryLengthRules.MinimumTarget} đến {levelDefault} từ (mặc định theo tuổi và mức đọc của bé).");
        }
    }

    private static void ValidateRequest(SetSafetyPolicyRequestDto request)
    {
        if (request.MaxStoryLength is < 100 or > 20000)
        {
            throw new BadRequestException(
                "Độ dài truyện tối đa phải từ 100 đến 20000 ký tự.");
        }

        if (request.StoryLengthTarget is < StoryLengthRules.MinimumTarget)
        {
            throw new BadRequestException(
                $"Độ dài truyện phải từ {StoryLengthRules.MinimumTarget} từ trở lên.");
        }

        if (!Enum.IsDefined(request.RequiredApprovalMode))
        {
            throw new BadRequestException("Chế độ phê duyệt không hợp lệ.");
        }

        if (!Enum.IsDefined(request.ChildCreationMode))
        {
            throw new BadRequestException("Chế độ duyệt truyện bé sáng tác không hợp lệ.");
        }

        if (request.ReadabilityScoreThreshold is < 0m or > 100m)
        {
            throw new BadRequestException("Ngưỡng readability phải nằm trong khoảng 0 đến 100.");
        }

        if (request.SafetyScoreThreshold is < 0m or > 100m)
        {
            throw new BadRequestException("Ngưỡng safety phải nằm trong khoảng 0 đến 100.");
        }

        request.Categories ??= new List<SetSafetyPolicyCategoryRequestDto>();
        if (request.Categories.Any(value => value.ContentCategoryId <= 0
                                            || !Enum.IsDefined(value.Rule)))
        {
            throw new BadRequestException("Quy tắc danh mục nội dung không hợp lệ.");
        }

        if (request.Categories.Any(value => value.Rule == PolicyRule.Restricted))
        {
            throw new BadRequestException(
                "Quy tắc danh mục chỉ gồm Allowed hoặc Blocked (không có mức Restricted).");
        }

        if (request.Categories.GroupBy(value => value.ContentCategoryId).Any(group => group.Count() > 1))
        {
            throw new BadRequestException("Mỗi Content Category chỉ được khai báo một lần.");
        }
    }
}
