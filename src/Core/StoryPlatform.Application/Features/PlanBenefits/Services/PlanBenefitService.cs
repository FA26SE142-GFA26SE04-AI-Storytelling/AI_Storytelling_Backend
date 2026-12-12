using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Time;
using StoryPlatform.Application.Features.PlanBenefits.DTOs;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.PlanBenefits.Services;

/// <summary>
/// Quyền lợi lấy từ gói đang hiệu lực và hạn mức truyện thư viện mới lấy từ giao dịch của chu kỳ đó.
/// Không có chu kỳ hiệu lực → mức Miễn phí trong cấu hình.
/// </summary>
public class PlanBenefitService(IUnitOfWork unitOfWork, IPlanSettingsProvider settingsProvider, TimeProvider? clock = null)
    : IPlanBenefitService
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<PlanBenefitsDto> GetForUserAsync(int userId, CancellationToken cancellationToken = default)
    {
        var settings = await settingsProvider.GetAsync(cancellationToken);
        var user = await unitOfWork.Repository<UserAccount>().GetByIdAsync(userId, cancellationToken);
        var now = _clock.GetUtcNow().UtcDateTime;
        if (user?.Role == UserRole.ContentCreator)
        {
            // Creator không mua gói phụ huynh: phần đọc giữ mức Miễn phí, chỉ trợ lý viết theo hạn mức Creator.
            var creator = FreeBenefits(settings, now);
            // Creator đối tác (Luồng 5, 5g): trợ lý viết 40 lần mỗi ngày thay vì 20.
            var partner = user.CreatorTier == CreatorTier.Partner;
            creator.Tier = partner ? PlanBenefitsDto.PartnerCreatorTier : PlanBenefitsDto.CreatorTier;
            creator.WritingAssistPerDay = partner ? settings.PartnerWritingAssistPerDay : settings.CreatorWritingAssistPerDay;
            return creator;
        }

        var cycles = await unitOfWork.Repository<UserSubscription>().FindAsync(
            item => item.UserId == userId && item.Status == SubscriptionStatus.Active
                    && item.StartAt <= now && item.EndAt > now,
            includeProperties: "Plan", cancellationToken: cancellationToken);
        var cycle = cycles.FirstOrDefault(item => item.Plan is { PlanType: PlanType.Reading or PlanType.Creative });
        PlanBenefitsDto benefits;
        if (cycle?.Plan is { } plan)
        {
            var payment = await unitOfWork.Repository<PaymentTransaction>().GetByIdAsync(cycle.PaymentId, cancellationToken);
            // Giao dịch mới chốt quyền lợi lúc mua; giao dịch cũ (chưa chốt) đọc từ gói như trước.
            var snapshot = payment is { BenefitsSnapshotted: true };
            benefits = new PlanBenefitsDto
            {
                Tier = plan.Name,
                PlanId = plan.Id,
                MaxChildProfiles = snapshot ? payment!.MaxChildProfiles ?? plan.MaxChildProfiles : plan.MaxChildProfiles,
                WeeklyNewLibraryStories = payment?.NewLibraryStoriesLimit,
                LibraryLimitRule = PlanBenefitsDto.GetLibraryLimitRuleName(payment?.LibraryLimitRule),
                NewLibraryStoriesPeriod = PlanBenefitsDto.CyclePeriod,
                NewLibraryStoriesPeriodStart = cycle.StartAt,
                NewLibraryStoriesResetsAt = cycle.EndAt,
                CanCopyRoadmapTemplates = snapshot ? payment!.CanCopyRoadmapTemplates ?? plan.CanCopyRoadmapTemplates : plan.CanCopyRoadmapTemplates,
                // Đã chốt thì null nghĩa là không giới hạn, không quay về đọc từ gói.
                ReadAloudPerMonth = snapshot ? payment!.ReadAloudPerMonth : plan.ReadAloudPerMonth,
                WritingAssistPerDay = snapshot ? payment!.WritingAssistPerDay ?? plan.WritingAssistPerDay : plan.WritingAssistPerDay
            };
        }
        else
        {
            benefits = FreeBenefits(settings, now);
        }

        await AddActiveAddOnsAsync(benefits, userId, cycle?.Plan != null ? cycle.Id : null, now, cancellationToken);

        if (user is { Role: UserRole.User, WeeklyNewLibraryStoriesOverride: >= 0 }
            && benefits.WeeklyNewLibraryStories.HasValue)
        {
            benefits.WeeklyNewLibraryStories = Math.Max(
                benefits.WeeklyNewLibraryStories.Value, user.WeeklyNewLibraryStoriesOverride.Value);
        }

        return benefits;
    }

    /// <summary>
    /// Cộng phần Gói bổ sung còn hiệu lực (StartAt &lt;= now &lt; ExpiresAt). Lượt đọc cộng thêm chỉ tính cho chu kỳ mà
    /// Add-on gắn vào và chỉ khi hạn mức đang có giới hạn.
    /// </summary>
    private async Task AddActiveAddOnsAsync(
        PlanBenefitsDto benefits, int userId, int? cycleId, DateTime now, CancellationToken cancellationToken)
    {
        var addOns = await unitOfWork.Repository<UserAddOn>().FindAsync(
            item => item.UserId == userId && item.StartAt <= now && item.ExpiresAt > now,
            cancellationToken: cancellationToken);
        if (addOns.Count == 0)
        {
            return;
        }

        benefits.AddOnChildProfiles = addOns.Sum(item => item.ChildProfiles);
        benefits.AddOnWritingAssistPerDay = addOns.Sum(item => item.WritingAssistPerDay);
        benefits.MaxChildProfiles += benefits.AddOnChildProfiles;
        benefits.WritingAssistPerDay += benefits.AddOnWritingAssistPerDay;

        if (cycleId.HasValue && benefits.WeeklyNewLibraryStories is int limit)
        {
            benefits.AddOnLibraryStories = addOns.Where(item => item.SubscriptionId == cycleId).Sum(item => item.LibraryStories);
            benefits.WeeklyNewLibraryStories = limit + benefits.AddOnLibraryStories;
        }
    }

    private static PlanBenefitsDto FreeBenefits(PlanSettings settings, DateTime now) => new()
    {
        Tier = PlanBenefitsDto.FreeTier,
        MaxChildProfiles = settings.FreeMaxChildProfiles,
        WeeklyNewLibraryStories = settings.FreeWeeklyNewLibraryStories,
        LibraryLimitRule = PlanBenefitsDto.OpensRule,
        NewLibraryStoriesPeriodStart = VietnamTime.StartOfWeekUtc(now),
        NewLibraryStoriesResetsAt = VietnamTime.StartOfNextWeekUtc(now),
        CanCopyRoadmapTemplates = settings.FreeCanCopyRoadmapTemplates,
        ReadAloudPerMonth = settings.FreeReadAloudPerMonth,
        WritingAssistPerDay = settings.FreeWritingAssistPerDay
    };
}
