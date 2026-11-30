using System;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Text.Json;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildProfiles.Learning;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.DTOs;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Safety;
using StoryPlatform.Application.Features.ChildProfiles.Sessions.Interfaces;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ChildProfiles.Profiles.Services;

public class ChildProfileService : IChildProfileService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IChildProfileAccessGuard _accessGuard;
    private readonly IChildSessionRevoker _childSessionRevoker;
    private readonly IPlanBenefitService? _planBenefits;

    /// <param name="planBenefits">Số hồ sơ trẻ tối đa theo gói (Luồng 2, 2h); null thì không giới hạn.</param>
    public ChildProfileService(
        IUnitOfWork unitOfWork,
        IChildProfileAccessGuard accessGuard,
        IChildSessionRevoker childSessionRevoker,
        IPlanBenefitService? planBenefits = null)
    {
        _unitOfWork = unitOfWork;
        _accessGuard = accessGuard;
        _childSessionRevoker = childSessionRevoker;
        _planBenefits = planBenefits;
    }

    /// <summary>
    /// Hồ sơ chưa lưu trữ / xoá (Draft, Active, Suspended) chiếm chỗ trong số hồ sơ tối đa của gói.
    /// Hồ sơ có sẵn vượt số sau khi về Miễn phí không bị chặn ở đây mà chuyển sang chỉ xem.
    /// </summary>
    private async Task EnsureProfileSlotAvailableAsync(int ownerUserId, CancellationToken cancellationToken)
    {
        if (_planBenefits == null)
        {
            return;
        }

        var benefits = await _planBenefits.GetForUserAsync(ownerUserId, cancellationToken);
        var occupied = await _unitOfWork.Repository<ChildProfile>().CountAsync(
            profile => profile.OwnerUserId == ownerUserId && !profile.IsDeleted
                       && (profile.Status == ChildProfileStatus.Draft || profile.Status == ChildProfileStatus.Active
                           || profile.Status == ChildProfileStatus.Suspended),
            cancellationToken);
        if (occupied >= benefits.MaxChildProfiles)
        {
            throw new ConflictException(
                $"Gói hiện tại cho phép tối đa {benefits.MaxChildProfiles} hồ sơ trẻ. Nâng cấp gói để thêm hồ sơ.");
        }
    }

    public async Task<ChildProfileDto> CreateChildProfileAsync(
        int ownerUserId,
        CreateChildProfileRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var owner = await _unitOfWork.Repository<UserAccount>()
            .GetByIdAsync(ownerUserId, cancellationToken);
        if (owner == null)
        {
            throw new NotFoundException("Tài khoản", ownerUserId);
        }

        ValidateRequest(request);
        await EnsureProfileSlotAvailableAsync(ownerUserId, cancellationToken);

        var childProfile = new ChildProfile
        {
            OwnerUserId = ownerUserId,
            Nickname = request.Nickname.Trim(),
            AgeBand = request.AgeBand,
            Age = request.Age,
            BirthMonth = request.BirthMonth,
            BirthYear = request.BirthYear,
            Language = NormalizeLanguage(request.Language),
            Status = ChildProfileStatus.Draft
        };
        if (!string.IsNullOrWhiteSpace(request.AvatarId))
        {
            childProfile.AvatarId = request.AvatarId.Trim();
        }

        await _unitOfWork.Repository<ChildProfile>().AddAsync(childProfile, cancellationToken);

        // Lưu profile trước để EF cấp ChildProfile.Id.
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        // AuditLog dùng EntityId thường, không có navigation tới ChildProfile, nên cần lưu riêng sau khi có Id.
        await WriteChildProfileAuditAsync(
            ownerUserId, "CREATE_CHILD_PROFILE", childProfile.Id, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToChildProfileDto(childProfile);
    }

    public async Task<ChildProfileDto> ActivateChildProfileAsync(
        int childProfileId, int currentUserId,
        CancellationToken cancellationToken = default)
    {
        var profileRepo = _unitOfWork.Repository<ChildProfile>();
        var profile = await profileRepo.GetByIdAsync(childProfileId, cancellationToken);
        if (profile == null)
        {
            throw new NotFoundException("Hồ sơ trẻ", childProfileId);
        }

        await _accessGuard.EnsureOwnerAsync(
            childProfileId, currentUserId, cancellationToken);

        if (profile.Status is ChildProfileStatus.Suspended or ChildProfileStatus.Archived)
        {
            throw new BadRequestException(
                "Không thể kích hoạt hồ sơ trẻ đang bị đình chỉ hoặc đã lưu trữ.");
        }

        var hasLearningProfile = await _unitOfWork.Repository<LearningProfile>()
            .ExistsAsync(value => value.ChildProfileId == childProfileId, cancellationToken);
        if (!hasLearningProfile)
        {
            throw new BadRequestException(
                "Hồ sơ trẻ chưa có Learning Profile không thể kích hoạt.");
        }

        var safetyPolicy = await _unitOfWork.Repository<SafetyPolicy>()
            .FirstOrDefaultAsync(
                value => value.ChildProfileId == childProfileId,
                cancellationToken: cancellationToken);
        if (safetyPolicy == null)
        {
            throw new BadRequestException(
                "Hồ sơ trẻ chưa có Safety Policy — không thể kích hoạt.");
        }

        if (!safetyPolicy.ConsentRecorded)
        {
            throw new BadRequestException(
                "Safety Policy chưa có consent hợp lệ theo phiên bản hiện tại — không thể kích hoạt.");
        }

        if (safetyPolicy.ConsentPolicyVersion < ConsentPolicy.CurrentVersion)
        {
            throw new BadRequestException(
                "Điều khoản đồng thuận đã thay đổi — Owner cần đồng ý bản mới trước khi kích hoạt.");
        }

        profile.Status = ChildProfileStatus.Active;
        profile.UpdatedAt = DateTime.UtcNow;
        profileRepo.Update(profile);
        await WriteChildProfileAuditAsync(
            currentUserId, "ACTIVATE_CHILD_PROFILE", childProfileId, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return MapToChildProfileDto(profile);
    }

    public async Task<List<ChildProfileDto>> ListMyChildProfilesAsync(
        int currentUserId, CancellationToken cancellationToken = default)
    {
        var profiles = await _unitOfWork.Repository<ChildProfile>().FindAsync(
            value => value.OwnerUserId == currentUserId
                     && !value.IsDeleted
                     && value.Status != ChildProfileStatus.Archived
                     && value.Status != ChildProfileStatus.Deleted,
            cancellationToken: cancellationToken);

        return profiles
            .Select(MapToChildProfileDto)
            .ToList();
    }

    public async Task<ChildProfileDto> GetChildProfileByIdAsync(
        int childProfileId, int currentUserId, CancellationToken cancellationToken = default)
    {
        var profile = await _unitOfWork.Repository<ChildProfile>().GetByIdAsync(childProfileId, cancellationToken);
        if (profile == null)
        {
            throw new NotFoundException("Hồ sơ trẻ", childProfileId);
        }

        await _accessGuard.EnsureOwnerAsync(childProfileId, currentUserId, cancellationToken);

        return MapToChildProfileDto(profile);
    }

    public async Task<ChildProfileDto> UpdateChildProfileAsync(
        int childProfileId, int currentUserId, UpdateChildProfileRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var profileRepo = _unitOfWork.Repository<ChildProfile>();
        var profile = await profileRepo.GetByIdAsync(childProfileId, cancellationToken);
        if (profile == null)
        {
            throw new NotFoundException("Hồ sơ trẻ", childProfileId);
        }

        await _accessGuard.EnsureOwnerAsync(childProfileId, currentUserId, cancellationToken);

        if (string.IsNullOrWhiteSpace(request.Nickname))
        {
            throw new BadRequestException("Biệt danh của trẻ không được để trống.");
        }

        if (!Enum.IsDefined(request.AgeBand))
        {
            throw new BadRequestException("Nhóm tuổi nhận thức không hợp lệ.");
        }

        ValidateAge(request.Age, request.AgeBand);
        ValidateBirth(request.BirthMonth, request.BirthYear, request.Age);
        var language = NormalizeLanguage(request.Language);
        var previousAgeBand = profile.AgeBand;
        var ageBandChanged = previousAgeBand != request.AgeBand;

        profile.Nickname = request.Nickname.Trim();
        profile.AgeBand = request.AgeBand;
        // Không gửi tuổi: giữ tuổi đang lưu nếu còn khớp nhóm tuổi mới, không thì xoá để không lệch nhóm tuổi.
        profile.Age = request.Age ?? (profile.Age is { } saved && AgeBandOf(saved) == request.AgeBand ? saved : null);
        profile.BirthMonth = request.BirthMonth;
        profile.BirthYear = request.BirthYear;
        profile.Language = language;
        if (!string.IsNullOrWhiteSpace(request.AvatarId))
        {
            profile.AvatarId = request.AvatarId.Trim();
        }

        profile.UpdatedAt = DateTime.UtcNow;
        profileRepo.Update(profile);

        if (ageBandChanged)
        {
            await _unitOfWork.Repository<ChildProfileVersionHistory>().AddAsync(
                new ChildProfileVersionHistory
                {
                    ChildProfileId = childProfileId,
                    Source = VersionHistorySource.Manual,
                    PreviousConfig = JsonSerializer.Serialize(new { ageBand = previousAgeBand.ToString() }),
                    NewConfig = JsonSerializer.Serialize(new { ageBand = profile.AgeBand.ToString() }),
                    AppliedByUserId = currentUserId,
                    VersionStatus = VersionHistoryStatus.ActiveVersion,
                    AppliedAt = DateTime.UtcNow
                }, cancellationToken);
        }

        await WriteChildProfileAuditAsync(
            currentUserId, "UPDATE_CHILD_PROFILE", childProfileId, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var dto = MapToChildProfileDto(profile);
        if (ageBandChanged)
        {
            dto.ShouldReapplyBlockedPreset = true;
            dto.SuggestedReadingMode = ReadingModeDefaults.ForAgeBand(profile.AgeBand).ToString();
        }

        return dto;
    }

    public async Task ArchiveChildProfileAsync(
        int childProfileId, int currentUserId, CancellationToken cancellationToken = default)
    {
        var profile = await LoadOwnedProfileAsync(childProfileId, currentUserId, cancellationToken);
        if (profile.Status == ChildProfileStatus.Archived)
        {
            return;
        }

        // Bước 1.8b: lưu trữ từ Active / Suspended; thu hồi Child Session và Easy Login.
        if (profile.Status is not (ChildProfileStatus.Active or ChildProfileStatus.Suspended))
        {
            throw new BadRequestException("Chỉ có thể lưu trữ hồ sơ đang Active hoặc đã tạm dừng.");
        }

        await ChangeStatusAndRevokeAccessAsync(
            profile, ChildProfileStatus.Archived, "ARCHIVE_CHILD_PROFILE", currentUserId, cancellationToken);
    }

    public async Task<ChildProfileDto> SuspendChildProfileAsync(
        int childProfileId, int currentUserId, CancellationToken cancellationToken = default)
    {
        var profile = await LoadOwnedProfileAsync(childProfileId, currentUserId, cancellationToken);
        if (profile.Status == ChildProfileStatus.Suspended)
        {
            return MapToChildProfileDto(profile);
        }

        if (profile.Status != ChildProfileStatus.Active)
        {
            throw new BadRequestException("Chỉ có thể tạm dừng hồ sơ đang Active.");
        }

        await ChangeStatusAndRevokeAccessAsync(
            profile, ChildProfileStatus.Suspended, "SUSPEND_CHILD_PROFILE", currentUserId, cancellationToken);
        return MapToChildProfileDto(profile);
    }

    public Task<ChildProfileDto> ResumeChildProfileAsync(
        int childProfileId, int currentUserId, ResumeChildProfileRequestDto request,
        CancellationToken cancellationToken = default) =>
        ReactivateAsync(
            childProfileId, currentUserId, request, ChildProfileStatus.Suspended,
            "Chỉ có thể kích hoạt lại hồ sơ đang tạm dừng.", "RESUME_CHILD_PROFILE", cancellationToken);

    public Task<ChildProfileDto> RestoreChildProfileAsync(
        int childProfileId, int currentUserId, ResumeChildProfileRequestDto request,
        CancellationToken cancellationToken = default) =>
        ReactivateAsync(
            childProfileId, currentUserId, request, ChildProfileStatus.Archived,
            "Chỉ có thể khôi phục hồ sơ đã lưu trữ.", "RESTORE_CHILD_PROFILE", cancellationToken);

    private async Task<ChildProfileDto> ReactivateAsync(
        int childProfileId, int currentUserId, ResumeChildProfileRequestDto request,
        ChildProfileStatus requiredStatus, string wrongStatusMessage, string auditAction,
        CancellationToken cancellationToken)
    {
        var profile = await LoadOwnedProfileAsync(childProfileId, currentUserId, cancellationToken);
        if (profile.Status != requiredStatus)
        {
            throw new BadRequestException(wrongStatusMessage);
        }

        if (requiredStatus == ChildProfileStatus.Archived)
        {
            await EnsureProfileSlotAvailableAsync(profile.OwnerUserId, cancellationToken);
        }

        // Easy Login đã bị thu hồi hẳn khi tạm dừng / lưu trữ — Owner phải tạo QR mới (Bước 1.10).
        await EnsureConsentCurrentAsync(
            profile.Id, currentUserId, request?.AcceptCurrentConsent ?? false, cancellationToken);

        profile.Status = ChildProfileStatus.Active;
        profile.UpdatedAt = DateTime.UtcNow;
        _unitOfWork.Repository<ChildProfile>().Update(profile);
        await WriteChildProfileAuditAsync(currentUserId, auditAction, profile.Id, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return MapToChildProfileDto(profile);
    }

    private async Task<ChildProfile> LoadOwnedProfileAsync(
        int childProfileId, int currentUserId, CancellationToken cancellationToken)
    {
        var profile = await _unitOfWork.Repository<ChildProfile>()
            .GetByIdAsync(childProfileId, cancellationToken);
        if (profile == null || profile.Status == ChildProfileStatus.Deleted)
        {
            throw new NotFoundException("Hồ sơ trẻ", childProfileId);
        }

        // Chỉ Owner được tạm dừng / kích hoạt lại / lưu trữ / khôi phục hồ sơ (Bước 1.8b).
        await _accessGuard.EnsureOwnerAsync(childProfileId, currentUserId, cancellationToken);
        return profile;
    }

    private async Task ChangeStatusAndRevokeAccessAsync(
        ChildProfile profile, ChildProfileStatus newStatus, string auditAction, int currentUserId,
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        profile.Status = newStatus;
        profile.UpdatedAt = now;
        _unitOfWork.Repository<ChildProfile>().Update(profile);

        await _childSessionRevoker.RevokeByChildProfileAsync(profile.Id, cancellationToken);

        // Thu hồi bằng RevokedAt và giữ dòng cho audit; kích hoạt lại thì tạo QR mới.
        var credentialRepo = _unitOfWork.Repository<ChildAccessCredential>();
        var credential = await credentialRepo.FirstOrDefaultAsync(
            value => value.ChildProfileId == profile.Id && value.RevokedAt == null,
            cancellationToken: cancellationToken);
        if (credential != null)
        {
            credential.RevokedAt = now;
            credential.EasyLoginSecretHash = null;
            credential.UpdatedAt = now;
            credentialRepo.Update(credential);
        }

        await WriteChildProfileAuditAsync(currentUserId, auditAction, profile.Id, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    private async Task EnsureConsentCurrentAsync(
        int childProfileId, int currentUserId, bool acceptCurrentConsent,
        CancellationToken cancellationToken)
    {
        var policyRepo = _unitOfWork.Repository<SafetyPolicy>();
        var policy = await policyRepo.FirstOrDefaultAsync(
            value => value.ChildProfileId == childProfileId, cancellationToken: cancellationToken);
        if (policy == null || !policy.ConsentRecorded)
        {
            throw new BadRequestException("Hồ sơ trẻ chưa có consent hợp lệ — không thể kích hoạt lại.");
        }

        if (policy.ConsentPolicyVersion >= ConsentPolicy.CurrentVersion)
        {
            return;
        }

        if (!acceptCurrentConsent)
        {
            throw new BadRequestException(
                "Điều khoản đồng thuận đã thay đổi — Owner cần đồng ý bản mới để tiếp tục.");
        }

        policy.ConsentPolicyVersion = ConsentPolicy.CurrentVersion;
        policy.ConsentRecordedAt = DateTime.UtcNow;
        policy.ConsentedByUserId = currentUserId;
        policy.UpdatedAt = DateTime.UtcNow;
        policyRepo.Update(policy);
    }

    private async Task WriteChildProfileAuditAsync(
        int actorUserId, string action, int childProfileId, CancellationToken cancellationToken)
    {
        await _unitOfWork.Repository<AuditLog>().AddAsync(new AuditLog
        {
            ActorUserId = actorUserId,
            Action = action,
            EntityType = nameof(ChildProfile),
            EntityId = childProfileId,
            OccurredAt = DateTime.UtcNow
        }, cancellationToken);
    }

    private static void ValidateRequest(CreateChildProfileRequestDto request)
    {
        if (string.IsNullOrWhiteSpace(request.Nickname))
        {
            throw new BadRequestException("Biệt danh của trẻ không được để trống.");
        }

        if (!Enum.IsDefined(request.AgeBand))
        {
            throw new BadRequestException("Nhóm tuổi nhận thức không hợp lệ.");
        }

        var language = request.Language?.Trim();
        if (language is { Length: > 10 })
        {
            throw new BadRequestException("Mã ngôn ngữ tối đa 10 ký tự.");
        }

        ValidateAge(request.Age, request.AgeBand);
        ValidateBirth(request.BirthMonth, request.BirthYear, request.Age);
    }

    /// <summary>
    /// Tháng/năm sinh không bắt buộc. Có tháng thì phải có năm; năm phải nằm trong khoảng của bé 6–10 tuổi
    /// (chưa biết ngày nên cho lệch tối đa 1 tuổi); nếu đã chọn tuổi thì tuổi tính từ tháng/năm sinh không được lệch quá 1.
    /// </summary>
    private static void ValidateBirth(int? month, int? year, int? age)
    {
        if (month is { } m && m is < 1 or > 12)
        {
            throw new BadRequestException("Tháng sinh phải từ 1 đến 12.");
        }

        if (year is not { } y)
        {
            if (month is not null)
            {
                throw new BadRequestException("Hãy chọn năm sinh khi đã chọn tháng sinh.");
            }

            return;
        }

        var now = DateTime.UtcNow;
        if (y < now.Year - (MaxAge + 1) || y > now.Year - (MinAge - 1))
        {
            throw new BadRequestException("Năm sinh của bé không hợp lệ.");
        }

        if (age is { } a)
        {
            var computed = now.Year - y - (month is { } mm && now.Month < mm ? 1 : 0);
            if (Math.Abs(computed - a) > 1)
            {
                throw new BadRequestException("Tháng/năm sinh không khớp với tuổi của bé.");
            }
        }
    }

    private const int MinAge = 6;
    private const int MaxAge = 10;

    private static AgeBand AgeBandOf(int age) => age <= 8 ? AgeBand.Age_6_8 : AgeBand.Age_9_10;

    /// <summary>Tuổi không bắt buộc; có thì phải 6–10 và khớp nhóm tuổi.</summary>
    private static void ValidateAge(int? age, AgeBand ageBand)
    {
        if (age is not { } value)
        {
            return;
        }

        if (value is < MinAge or > MaxAge)
        {
            throw new BadRequestException($"Tuổi của bé phải từ {MinAge} đến {MaxAge}.");
        }

        if (AgeBandOf(value) != ageBand)
        {
            throw new BadRequestException("Tuổi của bé không khớp nhóm tuổi đã chọn.");
        }
    }

    private const string SupportedLanguage = "vi";

    private static string NormalizeLanguage(string? language)
    {
        var value = string.IsNullOrWhiteSpace(language)
            ? SupportedLanguage
            : language.Trim().ToLowerInvariant();
        if (value != SupportedLanguage)
        {
            throw new BadRequestException("Nền tảng hiện chỉ hỗ trợ tiếng Việt.");
        }

        return value;
    }

    private static ChildProfileDto MapToChildProfileDto(ChildProfile childProfile)
    {
        return new ChildProfileDto
        {
            Id = childProfile.Id,
            OwnerUserId = childProfile.OwnerUserId,
            Nickname = childProfile.Nickname,
            AvatarId = childProfile.AvatarId,
            AgeBand = childProfile.AgeBand.ToString(),
            Age = childProfile.Age,
            BirthMonth = childProfile.BirthMonth,
            BirthYear = childProfile.BirthYear,
            Language = childProfile.Language,
            Status = childProfile.Status.ToString(),
            CreatedAt = childProfile.CreatedAt
        };
    }
}
