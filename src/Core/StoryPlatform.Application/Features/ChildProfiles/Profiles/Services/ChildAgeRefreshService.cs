using System.Text.Json;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ChildProfiles.Profiles.Services;

/// <summary>
/// Tính lại <see cref="ChildProfile.Age"/> / <see cref="ChildProfile.AgeBand"/> từ tháng/năm sinh. Chỉ tăng tuổi, không
/// bao giờ hạ. Bé quá 10 tuổi giữ nguyên tuổi 10 (bộ nội dung 9–10) và phụ huynh được báo một lần. Không đụng tới chủ đề
/// chặn hay chế độ đọc: phụ huynh tự xem lại sau khi nhận thông báo.
/// </summary>
public class ChildAgeRefreshService : IChildAgeRefreshService
{
    private const int MinAge = 6;
    private const int MaxAge = 10;

    private readonly IUnitOfWork _unitOfWork;
    private readonly INotificationService _notifications;
    private readonly TimeProvider _clock;
    private readonly ILogger<ChildAgeRefreshService> _logger;

    public ChildAgeRefreshService(IUnitOfWork unitOfWork, INotificationService notifications, TimeProvider clock,
        ILogger<ChildAgeRefreshService> logger)
    {
        _unitOfWork = unitOfWork;
        _notifications = notifications;
        _clock = clock;
        _logger = logger;
    }

    public async Task<ChildAgeRefreshResult> RefreshAsync(CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var children = await _unitOfWork.Repository<ChildProfile>().FindAsync(
            c => !c.IsDeleted && c.BirthYear != null
                 && c.Status != ChildProfileStatus.Archived && c.Status != ChildProfileStatus.Deleted,
            cancellationToken: ct);

        int agedUp = 0, outgrown = 0;
        foreach (var child in children.OrderBy(c => c.Id))
        {
            try
            {
                var (up, out10) = await RefreshChildAsync(child, now, ct);
                agedUp += up;
                outgrown += out10;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _unitOfWork.DiscardTrackedChanges();
                _logger.LogError(ex, "Child age refresh failed. ChildProfileId={ChildProfileId}", child.Id);
            }
        }

        return new ChildAgeRefreshResult(agedUp, outgrown);
    }

    private async Task<(int AgedUp, int Outgrown)> RefreshChildAsync(ChildProfile child, DateTime now, CancellationToken ct)
    {
        var computed = now.Year - child.BirthYear!.Value - (child.BirthMonth is { } m && now.Month < m ? 1 : 0);
        var target = Math.Min(computed, MaxAge);
        var previousAge = child.Age;
        var previousBand = child.AgeBand;
        var owner = await _unitOfWork.Repository<UserAccount>().GetByIdAsync(child.OwnerUserId, ct);
        var canNotify = owner is { IsDeleted: false, Status: AccountStatus.Active };

        var agedUp = 0;
        if (target >= MinAge && (previousAge is null || target > previousAge))
        {
            child.Age = target;
            child.AgeBand = target <= 8 ? AgeBand.Age_6_8 : AgeBand.Age_9_10;
            child.UpdatedAt = DateTime.UtcNow;
            _unitOfWork.Repository<ChildProfile>().Update(child);
            await _unitOfWork.SaveChangesAsync(ct);

            // Tuổi chưa từng được nhập thì chỉ điền, không coi là "lên tuổi".
            if (previousAge is not null)
            {
                agedUp = 1;
                if (canNotify)
                {
                    await _notifications.CreateAsync(child.OwnerUserId, NotificationType.ChildAgedUp,
                        Payload(child, child.AgeBand != previousBand), ct);
                }
            }
        }

        var outgrownCount = 0;
        if (computed > MaxAge && canNotify && !await AlreadyNotifiedOutgrownAsync(child, ct))
        {
            await _notifications.CreateAsync(child.OwnerUserId, NotificationType.ChildAgeRangeExceeded,
                Payload(child, false), ct);
            outgrownCount = 1;
        }

        return (agedUp, outgrownCount);
    }

    private async Task<bool> AlreadyNotifiedOutgrownAsync(ChildProfile child, CancellationToken ct)
    {
        var owner = child.OwnerUserId;
        var childId = child.Id;
        var existing = await _unitOfWork.Repository<Notification>().FindAsync(
            n => n.RecipientUserId == owner && n.ChildProfileId == childId
                 && n.Type == NotificationType.ChildAgeRangeExceeded,
            cancellationToken: ct);
        return existing.Count > 0;
    }

    private static string Payload(ChildProfile child, bool ageBandChanged) => JsonSerializer.Serialize(new
    {
        childProfileId = child.Id,
        nickname = child.Nickname,
        age = child.Age,
        ageBand = child.AgeBand.ToString(),
        ageBandChanged
    });
}
