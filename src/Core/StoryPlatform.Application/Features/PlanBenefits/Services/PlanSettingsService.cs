using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.PlanBenefits.DTOs;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AccessControl.Services;

namespace StoryPlatform.Application.Features.PlanBenefits.Services;

/// <summary>
/// Admin xem và sửa cấu hình chung (Luồng 5, 5a). Các dịch vụ khác chỉ đọc qua <see cref="IPlanSettingsProvider"/>.
/// </summary>
public class PlanSettingsService(IUnitOfWork unitOfWork, IPlanSettingsProvider provider, IAuditLogWriter auditLogWriter,
    IAccessPolicy? accessPolicy = null)
    : IPlanSettingsService
{
    public async Task<PlanSettingsDto> GetAsync(CancellationToken cancellationToken = default) =>
        Map(await provider.GetAsync(cancellationToken));

    public async Task<PlanSettingsDto> UpdateAsync(
        int adminUserId, UpdatePlanSettingsRequestDto request, CancellationToken cancellationToken = default)
    {
        await (accessPolicy ?? AccessPolicy.Default(unitOfWork)).EnsureAsync(
            adminUserId, Permissions.Admin.PaymentManage, deniedMessage: "Chỉ quản trị viên đang hoạt động mới thực hiện được thao tác này.", cancellationToken: cancellationToken);
        Validate(request);

        var repository = unitOfWork.Repository<PlanSettings>();
        var settings = await repository.FirstOrDefaultAsync(
            item => item.Id == PlanSettings.SingletonId, cancellationToken: cancellationToken);
        var isNew = settings == null;
        settings ??= new PlanSettings { Id = PlanSettings.SingletonId };
        var before = Map(settings);

        settings.ReadingFundPercent = request.ReadingFundPercent;
        settings.CreativeFundPercent = request.CreativeFundPercent;
        settings.MinimumPayoutVnd = request.MinimumPayoutVnd ?? settings.MinimumPayoutVnd;
        settings.CreatorPeriodCloseDay = request.CreatorPeriodCloseDay ?? settings.CreatorPeriodCloseDay;
        settings.PayoutAccountChangeHoldDays = request.PayoutAccountChangeHoldDays ?? settings.PayoutAccountChangeHoldDays;
        settings.CreatorMonthlyAiCredits = request.CreatorMonthlyAiCredits;
        settings.CreatorMonthlySubmitCredits = request.CreatorMonthlySubmitCredits;
        settings.PartnerMonthlyAiCredits = request.PartnerMonthlyAiCredits;
        settings.PartnerMonthlySubmitCredits = request.PartnerMonthlySubmitCredits;
        settings.ParentMonthlySubmitCredits = request.ParentMonthlySubmitCredits ?? settings.ParentMonthlySubmitCredits;
        settings.PartnerWindowDays = request.PartnerWindowDays ?? settings.PartnerWindowDays;
        settings.PartnerMinPublishedStories = request.PartnerMinPublishedStories ?? settings.PartnerMinPublishedStories;
        settings.PartnerMinCompletionPercent = request.PartnerMinCompletionPercent ?? settings.PartnerMinCompletionPercent;
        settings.PartnerMinValidReads = request.PartnerMinValidReads ?? settings.PartnerMinValidReads;
        settings.PartnerMaxViolationRemovals = request.PartnerMaxViolationRemovals ?? settings.PartnerMaxViolationRemovals;
        settings.MinimumReadSeconds = request.MinimumReadSeconds;
        settings.ValidReadsPerStoryPerChildPerDay = request.ValidReadsPerStoryPerChildPerDay ?? settings.ValidReadsPerStoryPerChildPerDay;
        settings.ValidReadsPerChildPerDay = request.ValidReadsPerChildPerDay ?? settings.ValidReadsPerChildPerDay;
        settings.ValidReadsPerFamilyPerMonth = request.ValidReadsPerFamilyPerMonth ?? settings.ValidReadsPerFamilyPerMonth;
        settings.TrialAiCredits = request.TrialAiCredits;
        settings.FreeMaxChildProfiles = request.FreeMaxChildProfiles;
        settings.FreeWeeklyNewLibraryStories = request.FreeWeeklyNewLibraryStories;
        settings.FreeCanCopyRoadmapTemplates = request.FreeCanCopyRoadmapTemplates;
        settings.FreeReadAloudPerMonth = request.FreeReadAloudPerMonth;
        settings.FreeWritingAssistPerDay = request.FreeWritingAssistPerDay;
        settings.CreatorWritingAssistPerDay = request.CreatorWritingAssistPerDay;
        settings.PartnerWritingAssistPerDay = request.PartnerWritingAssistPerDay;
        settings.OutlineRegenerationLimit = request.OutlineRegenerationLimit;
        settings.ContentRegenerationLimit = request.ContentRegenerationLimit;
        settings.ImageRegenerationLimit = request.ImageRegenerationLimit;
        settings.AudioRegenerationLimit = request.AudioRegenerationLimit;
        settings.LearningRegenerationLimit = request.LearningRegenerationLimit ?? settings.LearningRegenerationLimit;
        settings.AiTokenBudgetPerCredit = request.AiTokenBudgetPerCredit ?? settings.AiTokenBudgetPerCredit;
        settings.AiInputPricePerMillionTokensVnd = request.AiInputPricePerMillionTokensVnd ?? settings.AiInputPricePerMillionTokensVnd;
        settings.AiOutputPricePerMillionTokensVnd = request.AiOutputPricePerMillionTokensVnd ?? settings.AiOutputPricePerMillionTokensVnd;
        settings.AiImageOutputPricePerMillionTokensVnd = request.AiImageOutputPricePerMillionTokensVnd ?? settings.AiImageOutputPricePerMillionTokensVnd;
        settings.AiSpeechOutputPricePerMillionTokensVnd = request.AiSpeechOutputPricePerMillionTokensVnd ?? settings.AiSpeechOutputPricePerMillionTokensVnd;
        settings.AiSpeechToTextPricePerMinuteVnd = request.AiSpeechToTextPricePerMinuteVnd ?? settings.AiSpeechToTextPricePerMinuteVnd;
        settings.UpdatedAt = DateTime.UtcNow;

        if (isNew) await repository.AddAsync(settings, cancellationToken);
        else repository.Update(settings);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        var after = Map(settings);
        await auditLogWriter.LogAsync(
            adminUserId, "PlanSettingsUpdated", nameof(PlanSettings), settings.Id, before, after, cancellationToken);
        return after;
    }

    /// <summary>Ngày chốt kỳ muộn nhất: tháng nào cũng có ngày 28.</summary>
    public const int MaxCreatorPeriodCloseDay = 28;
    public const int MaxPayoutAccountChangeHoldDays = 30;

    /// <summary>Trần của mức chi tối thiểu cho Creator (VND).</summary>
    public const long MaxMinimumPayoutVnd = 1_000_000_000;

    /// <summary>Trần của giới hạn sinh lại: mỗi lần sinh lại tốn chi phí AI mà không trừ lượt.</summary>
    public const int MaxRegenerationLimit = 20;

    public const int MaxValidReadsPerStoryPerChildPerDay = 10;
    public const int MaxValidReadsPerChildPerDay = 100;
    public const int MinAiTokenBudgetPerCredit = 10_000;
    public const int MaxAiTokenBudgetPerCredit = 5_000_000;
    /// <summary>Đơn giá tối đa (VND) cho 1 triệu token, chặn nhập nhầm thêm số 0.</summary>
    public const decimal MaxAiTokenPricePerMillionVnd = 10_000_000m;
    public const int MaxValidReadsPerFamilyPerMonth = 3000;
    public const int MinPartnerWindowDays = 30;
    public const int MaxPartnerWindowDays = 365;
    public const int MinPartnerMinPublishedStories = 1;
    public const int MaxPartnerMinPublishedStories = 1000;
    public const int MinPartnerMinCompletionPercent = 0;
    public const int MaxPartnerMinCompletionPercent = 100;
    public const int MinPartnerMinValidReads = 0;
    public const int MaxPartnerMinValidReads = 1_000_000;
    public const int MinPartnerMaxViolationRemovals = 0;
    public const int MaxPartnerMaxViolationRemovals = 50;

    public const int DefaultValidReadsPerStoryPerChildPerDay = PlanSettings.DefaultValidReadsPerStoryPerChildPerDay;
    public const int DefaultValidReadsPerChildPerDay = PlanSettings.DefaultValidReadsPerChildPerDay;
    public const int DefaultValidReadsPerFamilyPerMonth = PlanSettings.DefaultValidReadsPerFamilyPerMonth;

    private static void Validate(UpdatePlanSettingsRequestDto request)
    {
        if (request.ReadingFundPercent is < 0 or > 100 || request.CreativeFundPercent is < 0 or > 100)
        {
            throw new BadRequestException("Tỷ lệ quỹ nhà sáng tạo phải từ 0 đến 100%.");
        }

        if (request.MinimumPayoutVnd is < 0 or > MaxMinimumPayoutVnd)
        {
            throw new BadRequestException($"Mức chi tối thiểu cho nhà sáng tạo phải từ 0 đến {MaxMinimumPayoutVnd:N0} đ.");
        }

        if (request.CreatorPeriodCloseDay is < 1 or > MaxCreatorPeriodCloseDay)
        {
            throw new BadRequestException($"Ngày chốt kỳ thu nhập nhà sáng tạo phải từ 1 đến {MaxCreatorPeriodCloseDay}.");
        }

        if (request.PayoutAccountChangeHoldDays is < 0 or > MaxPayoutAccountChangeHoldDays)
        {
            throw new BadRequestException("Số ngày tạm giữ chi trả sau khi đổi thông tin nhận tiền phải từ 0 đến 30.");
        }

        if (request.MinimumReadSeconds is < 1 or > 3600)
        {
            throw new BadRequestException("Thời gian đọc tối thiểu phải từ 1 đến 3600 giây.");
        }

        if (request.ValidReadsPerStoryPerChildPerDay is < 1 or > MaxValidReadsPerStoryPerChildPerDay)
        {
            throw new BadRequestException($"Số lượt mỗi truyện của một trẻ mỗi ngày phải từ 1 đến {MaxValidReadsPerStoryPerChildPerDay}.");
        }

        if (request.ValidReadsPerChildPerDay is < 1 or > MaxValidReadsPerChildPerDay)
        {
            throw new BadRequestException($"Số lượt mỗi trẻ mỗi ngày phải từ 1 đến {MaxValidReadsPerChildPerDay}.");
        }

        if (request.ValidReadsPerFamilyPerMonth is < 1 or > MaxValidReadsPerFamilyPerMonth)
        {
            throw new BadRequestException($"Số lượt mỗi gia đình mỗi tháng phải từ 1 đến {MaxValidReadsPerFamilyPerMonth}.");
        }

        if (request.PartnerWindowDays is < MinPartnerWindowDays or > MaxPartnerWindowDays)
        {
            throw new BadRequestException("Số ngày tính tiêu chí đối tác phải từ 30 đến 365.");
        }

        if (request.PartnerMinPublishedStories is < MinPartnerMinPublishedStories or > MaxPartnerMinPublishedStories)
        {
            throw new BadRequestException("Số truyện công khai tối thiểu để lên đối tác phải từ 1 đến 1000.");
        }

        if (request.PartnerMinCompletionPercent is < MinPartnerMinCompletionPercent or > MaxPartnerMinCompletionPercent)
        {
            throw new BadRequestException("Tỷ lệ đọc hết tối thiểu để lên đối tác phải từ 0 đến 100%.");
        }

        if (request.PartnerMinValidReads is < MinPartnerMinValidReads or > MaxPartnerMinValidReads)
        {
            throw new BadRequestException("Số lượt đọc hợp lệ tối thiểu để lên đối tác phải từ 0 đến 1.000.000.");
        }

        if (request.PartnerMaxViolationRemovals is < MinPartnerMaxViolationRemovals or > MaxPartnerMaxViolationRemovals)
        {
            throw new BadRequestException("Số truyện bị gỡ vì vi phạm tối đa để lên đối tác phải từ 0 đến 50.");
        }

        if (request.FreeMaxChildProfiles < 1)
        {
            throw new BadRequestException("Mức Miễn phí phải cho phép ít nhất 1 hồ sơ trẻ.");
        }

        int?[] counts =
        [
            request.CreatorMonthlyAiCredits, request.CreatorMonthlySubmitCredits, request.PartnerMonthlyAiCredits,
            request.PartnerMonthlySubmitCredits, request.ParentMonthlySubmitCredits, request.TrialAiCredits, request.FreeWeeklyNewLibraryStories,
            request.FreeReadAloudPerMonth, request.FreeWritingAssistPerDay, request.CreatorWritingAssistPerDay,
            request.PartnerWritingAssistPerDay
        ];
        if (counts.Any(value => value < 0))
        {
            throw new BadRequestException("Số lượt và số lần không được âm.");
        }

        int?[] regenerationLimits =
        [
            request.OutlineRegenerationLimit, request.ContentRegenerationLimit, request.ImageRegenerationLimit,
            request.AudioRegenerationLimit, request.LearningRegenerationLimit
        ];
        if (regenerationLimits.Any(value => value is < 0 or > MaxRegenerationLimit))
        {
            throw new BadRequestException($"Giới hạn sinh lại phải từ 0 đến {MaxRegenerationLimit} lần.");
        }

        if (request.AiTokenBudgetPerCredit is < MinAiTokenBudgetPerCredit or > MaxAiTokenBudgetPerCredit)
        {
            throw new BadRequestException(
                $"Ngân sách token mỗi lượt tạo truyện AI phải từ {MinAiTokenBudgetPerCredit:N0} đến {MaxAiTokenBudgetPerCredit:N0}.");
        }

        if (request.AiInputPricePerMillionTokensVnd is < 0 or > MaxAiTokenPricePerMillionVnd ||
            request.AiOutputPricePerMillionTokensVnd is < 0 or > MaxAiTokenPricePerMillionVnd)
        {
            throw new BadRequestException("Đơn giá token AI phải từ 0 đến 10.000.000 đồng cho mỗi 1 triệu token.");
        }
        if (request.AiImageOutputPricePerMillionTokensVnd is < 0 or > MaxAiTokenPricePerMillionVnd ||
            request.AiSpeechOutputPricePerMillionTokensVnd is < 0 or > MaxAiTokenPricePerMillionVnd ||
            request.AiSpeechToTextPricePerMinuteVnd is < 0 or > MaxAiTokenPricePerMillionVnd)
        {
            throw new BadRequestException("Đơn giá ảnh, giọng đọc và nghe lại phải từ 0 đến 10.000.000 đồng.");
        }
    }

    private static PlanSettingsDto Map(PlanSettings settings) => new()
    {
        ReadingFundPercent = settings.ReadingFundPercent,
        CreativeFundPercent = settings.CreativeFundPercent,
        MinimumPayoutVnd = settings.MinimumPayoutVnd,
        CreatorPeriodCloseDay = settings.CreatorPeriodCloseDay,
        PayoutAccountChangeHoldDays = settings.PayoutAccountChangeHoldDays,
        CreatorMonthlyAiCredits = settings.CreatorMonthlyAiCredits,
        CreatorMonthlySubmitCredits = settings.CreatorMonthlySubmitCredits,
        PartnerMonthlyAiCredits = settings.PartnerMonthlyAiCredits,
        PartnerMonthlySubmitCredits = settings.PartnerMonthlySubmitCredits,
        ParentMonthlySubmitCredits = settings.ParentMonthlySubmitCredits,
        PartnerWindowDays = settings.PartnerWindowDays,
        PartnerMinPublishedStories = settings.PartnerMinPublishedStories,
        PartnerMinCompletionPercent = settings.PartnerMinCompletionPercent,
        PartnerMinValidReads = settings.PartnerMinValidReads,
        PartnerMaxViolationRemovals = settings.PartnerMaxViolationRemovals,
        MinimumReadSeconds = settings.MinimumReadSeconds,
        ValidReadsPerStoryPerChildPerDay = settings.ValidReadsPerStoryPerChildPerDay,
        ValidReadsPerChildPerDay = settings.ValidReadsPerChildPerDay,
        ValidReadsPerFamilyPerMonth = settings.ValidReadsPerFamilyPerMonth,
        TrialAiCredits = settings.TrialAiCredits,
        FreeMaxChildProfiles = settings.FreeMaxChildProfiles,
        FreeWeeklyNewLibraryStories = settings.FreeWeeklyNewLibraryStories,
        FreeCanCopyRoadmapTemplates = settings.FreeCanCopyRoadmapTemplates,
        FreeReadAloudPerMonth = settings.FreeReadAloudPerMonth,
        FreeWritingAssistPerDay = settings.FreeWritingAssistPerDay,
        CreatorWritingAssistPerDay = settings.CreatorWritingAssistPerDay,
        PartnerWritingAssistPerDay = settings.PartnerWritingAssistPerDay,
        OutlineRegenerationLimit = settings.OutlineRegenerationLimit,
        ContentRegenerationLimit = settings.ContentRegenerationLimit,
        ImageRegenerationLimit = settings.ImageRegenerationLimit,
        AudioRegenerationLimit = settings.AudioRegenerationLimit,
        LearningRegenerationLimit = settings.LearningRegenerationLimit,
        AiTokenBudgetPerCredit = settings.AiTokenBudgetPerCredit,
        AiInputPricePerMillionTokensVnd = settings.AiInputPricePerMillionTokensVnd,
        AiOutputPricePerMillionTokensVnd = settings.AiOutputPricePerMillionTokensVnd,
        AiImageOutputPricePerMillionTokensVnd = settings.AiImageOutputPricePerMillionTokensVnd,
        AiSpeechOutputPricePerMillionTokensVnd = settings.AiSpeechOutputPricePerMillionTokensVnd,
        AiSpeechToTextPricePerMinuteVnd = settings.AiSpeechToTextPricePerMinuteVnd,
        UpdatedAt = settings.UpdatedAt
    };
}
