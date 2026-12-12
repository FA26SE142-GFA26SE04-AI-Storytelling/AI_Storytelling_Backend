using System.Text.Json;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.Badges.Services;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.Notifications.DTOs;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

public class ChildRewardService : IChildRewardService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _clock;
    private readonly IMediaStorage? _mediaStorage;
    private readonly INotificationService? _notifications;
    private readonly INotificationRealtimePublisher? _publisher;
    private readonly IChildProfileAccessGuard? _guard;
    // Thông báo đã lưu trong giao dịch của người gọi, chờ đẩy realtime sau khi commit.
    private readonly List<(int RecipientId, NotificationDto Notice)> _pendingNotices = new();

    public ChildRewardService(IUnitOfWork unitOfWork, TimeProvider clock, IMediaStorage? mediaStorage = null,
        INotificationService? notifications = null, INotificationRealtimePublisher? publisher = null,
        IChildProfileAccessGuard? guard = null)
    {
        _unitOfWork = unitOfWork;
        _clock = clock;
        _mediaStorage = mediaStorage;
        _notifications = notifications;
        _publisher = publisher;
        _guard = guard;
    }

    public async Task PublishBadgeNoticesAsync(CancellationToken ct = default)
    {
        if (_publisher is null || _pendingNotices.Count == 0) return;
        var notices = _pendingNotices.ToList();
        _pendingNotices.Clear();
        foreach (var (recipientId, notice) in notices)
            await _publisher.PublishAsync(recipientId, notice, ct);
    }

    public async Task<IReadOnlyList<ChildBadgeDto>> GetBadgesForOwnerAsync(int ownerUserId, int childProfileId, CancellationToken ct = default)
    {
        if (_guard is null) throw new InvalidOperationException("Thiếu IChildProfileAccessGuard.");
        await _guard.EnsureOwnerAsync(childProfileId, ownerUserId, ct);
        return (await GetSummaryAsync(childProfileId, ct)).Badges;
    }

    public async Task<RewardOutcome> OnStoryCompletedAsync(
        ReadingSession session, bool isRetake, CancellationToken ct = default)
    {
        var childId = session.ChildProfileId;
        var (achievement, isNew) = await GetOrCreateAsync(childId, ct);

        var exp = isRetake ? 0 : RewardPolicy.StoryCompletedExp;
        achievement.ExpTotal += exp;
        ApplyStreak(achievement);

        var completedStories = await CountCompletedStoriesAsync(childId, session.StoryId, ct);
        var newBadges = await AwardEligibleAsync(childId, new Dictionary<BadgeCriteriaType, int>
        {
            [BadgeCriteriaType.StoriesCompleted] = completedStories,
            [BadgeCriteriaType.StreakDays] = achievement.StreakDays
        }, ct);
        await SaveAchievementAsync(achievement, isNew, ct);
        await LogAsync(session.Id, exp, "StoryCompleted", newBadges, ct);
        return new RewardOutcome(exp, newBadges);
    }

    public async Task<RewardOutcome> OnQuizAnsweredAsync(
        ReadingSession session, bool firstTimeCorrect, bool perfectRunJustCompleted, CancellationToken ct = default)
    {
        if (!firstTimeCorrect && !perfectRunJustCompleted)
        {
            return RewardOutcome.None;
        }

        var childId = session.ChildProfileId;
        var (achievement, isNew) = await GetOrCreateAsync(childId, ct);
        var exp = firstTimeCorrect ? RewardPolicy.QuizItemCorrectExp : 0;
        achievement.ExpTotal += exp;

        var newBadges = perfectRunJustCompleted
            ? await AwardEligibleAsync(childId, new Dictionary<BadgeCriteriaType, int> { [BadgeCriteriaType.QuizPerfectRun] = 1 }, ct)
            : new List<string>();
        await SaveAchievementAsync(achievement, isNew, ct);
        await LogAsync(session.Id, exp, "QuizAnswer", newBadges, ct);
        return new RewardOutcome(exp, newBadges);
    }

    public async Task<RewardOutcome> OnWordCollectedAsync(
        ReadingSession session, int wordsInNotebook, CancellationToken ct = default)
    {
        var childId = session.ChildProfileId;
        var (achievement, isNew) = await GetOrCreateAsync(childId, ct);
        achievement.ExpTotal += RewardPolicy.WordCollectedExp;

        var newBadges = await AwardEligibleAsync(childId,
            new Dictionary<BadgeCriteriaType, int> { [BadgeCriteriaType.WordsCollected] = wordsInNotebook }, ct);
        await SaveAchievementAsync(achievement, isNew, ct);
        await LogAsync(session.Id, RewardPolicy.WordCollectedExp, "WordCollected", newBadges, ct);
        return new RewardOutcome(RewardPolicy.WordCollectedExp, newBadges);
    }

    public async Task<RewardOutcome> OnRoadmapFinishedAsync(ReadingSession session, CancellationToken ct = default)
    {
        var newBadges = await AwardEligibleAsync(session.ChildProfileId,
            new Dictionary<BadgeCriteriaType, int> { [BadgeCriteriaType.RoadmapFinished] = 1 }, ct);
        await LogAsync(session.Id, 0, "RoadmapFinished", newBadges, ct);
        return new RewardOutcome(0, newBadges);
    }

    public async Task<ChildRewardsDto> GetSummaryAsync(int childProfileId, CancellationToken ct = default)
    {
        var achievement = await _unitOfWork.Repository<Achievement>().FirstOrDefaultAsync(
            row => row.ChildProfileId == childProfileId && !row.IsDeleted, cancellationToken: ct);
        var earned = (await _unitOfWork.Repository<Badge>().FindAsync(
                badge => badge.ChildProfileId == childProfileId && !badge.IsDeleted, cancellationToken: ct))
            .GroupBy(badge => badge.BadgeCode)
            .ToDictionary(group => group.Key, group => group.Min(badge => badge.EarnedAt));

        var definitions = (await _unitOfWork.Repository<BadgeDefinition>().FindAsync(
                d => !d.IsDeleted && (d.Status == BadgeDefinitionStatus.Active || d.Status == BadgeDefinitionStatus.Retired),
                cancellationToken: ct))
            .Where(d => d.Status == BadgeDefinitionStatus.Active || earned.ContainsKey(d.Code))
            .OrderBy(d => d.DisplayOrder).ThenBy(d => d.Id).ToList();

        var badges = new List<ChildBadgeDto>();
        foreach (var d in definitions)
        {
            badges.Add(new ChildBadgeDto
            {
                Code = d.Code,
                Name = d.Name,
                Description = d.Description,
                HowToEarn = d.HowToEarn,
                // Chỉ ảnh trong kho media (đã qua Admin duyệt cùng huy hiệu); link ngoài không bao giờ tới trẻ.
                IconUrl = await BadgeIcons.SignAsync(_mediaStorage, d.IconUrl, ct),
                Earned = earned.ContainsKey(d.Code),
                EarnedAt = earned.TryGetValue(d.Code, out var at) ? at : null
            });
        }

        var today = RewardPolicy.LocalToday(_clock);
        var tree = await FindTreeAsync(childProfileId, ct) ?? new KnowledgeTree { ChildProfileId = childProfileId };

        return new ChildRewardsDto
        {
            ExpTotal = achievement?.ExpTotal ?? 0,
            StreakDays = RewardPolicy.LiveStreakDays(achievement, today),
            KnowledgeTree = ToTreeDto(tree, achievement?.ExpTotal ?? 0),
            Badges = badges
        };
    }

    public async Task<WaterKnowledgeTreeResultDto> WaterKnowledgeTreeAsync(int childProfileId, CancellationToken ct = default)
    {
        var expTotal = (await _unitOfWork.Repository<Achievement>().FirstOrDefaultAsync(
            row => row.ChildProfileId == childProfileId && !row.IsDeleted, cancellationToken: ct))?.ExpTotal ?? 0;
        var existing = await FindTreeAsync(childProfileId, ct);
        var tree = existing ?? new KnowledgeTree { ChildProfileId = childProfileId };
        var previousStage = KnowledgeTreePolicy.StageOf(tree.CurrentTreeExp).Code;
        var available = Math.Max(0, expTotal - tree.ExpInvested);
        if (available == 0)
        {
            return new WaterKnowledgeTreeResultDto { PreviousStage = previousStage, Tree = ToTreeDto(tree, expTotal) };
        }

        // Cây đã ra hoa ở lại cho trẻ ngắm tới lần tưới này; giờ đưa vào vườn rồi trồng hạt mới.
        var newTreePlanted = false;
        if (tree.CurrentTreeExp >= KnowledgeTreePolicy.FlowerAt)
        {
            tree.FloweredTreeCount += 1;
            tree.CurrentTreeExp = 0;
            newTreePlanted = true;
        }

        // Ghi trên bảng riêng, không đụng dòng achievements đang được cộng EXP ở request khác.
        var poured = Math.Min(available, KnowledgeTreePolicy.FlowerAt - tree.CurrentTreeExp);
        tree.CurrentTreeExp += poured;
        tree.ExpInvested += poured;
        tree.LastWateredAt = DateTime.UtcNow;
        tree.UpdatedAt = tree.LastWateredAt;

        var repository = _unitOfWork.Repository<KnowledgeTree>();
        if (existing == null)
        {
            await repository.AddAsync(tree, ct);
        }
        else
        {
            repository.Update(tree);
        }

        await _unitOfWork.SaveChangesAsync(ct);
        return new WaterKnowledgeTreeResultDto
        {
            ExpPoured = poured,
            NewTreePlanted = newTreePlanted,
            PreviousStage = previousStage,
            Tree = ToTreeDto(tree, expTotal)
        };
    }

    private Task<KnowledgeTree?> FindTreeAsync(int childProfileId, CancellationToken ct) =>
        _unitOfWork.Repository<KnowledgeTree>().FirstOrDefaultAsync(
            row => row.ChildProfileId == childProfileId && !row.IsDeleted, cancellationToken: ct);

    private static KnowledgeTreeDto ToTreeDto(KnowledgeTree tree, int expTotal)
    {
        var stage = KnowledgeTreePolicy.StageOf(tree.CurrentTreeExp);
        return new KnowledgeTreeDto
        {
            Stage = stage.Code,
            StageName = stage.Name,
            CurrentTreeExp = tree.CurrentTreeExp,
            NextStageAt = stage.NextAt,
            FlowerAt = KnowledgeTreePolicy.FlowerAt,
            FloweredTreeCount = tree.FloweredTreeCount,
            ExpToWater = Math.Max(0, expTotal - tree.ExpInvested)
        };
    }

    private async Task<(Achievement Achievement, bool IsNew)> GetOrCreateAsync(int childId, CancellationToken ct)
    {
        var existing = await _unitOfWork.Repository<Achievement>().FirstOrDefaultAsync(
            row => row.ChildProfileId == childId && !row.IsDeleted, cancellationToken: ct);
        return existing != null
            ? (existing, false)
            : (new Achievement { ChildProfileId = childId }, true);
    }

    private async Task SaveAchievementAsync(Achievement achievement, bool isNew, CancellationToken ct)
    {
        achievement.UpdatedAt = DateTime.UtcNow;
        var repository = _unitOfWork.Repository<Achievement>();
        if (isNew)
        {
            await repository.AddAsync(achievement, ct);
        }
        else
        {
            repository.Update(achievement);
        }
    }

    private void ApplyStreak(Achievement achievement)
    {
        var today = RewardPolicy.LocalToday(_clock);
        if (achievement.LastStreakDate == today)
        {
            return;
        }

        achievement.StreakDays = achievement.LastStreakDate == today.AddDays(-1)
            ? achievement.StreakDays + 1
            : 1;
        achievement.LastStreakDate = today;
    }

    /// <summary>Số truyện khác nhau đã hoàn thành, tính cả phiên vừa hoàn thành (có thể chưa được lưu).</summary>
    private async Task<int> CountCompletedStoriesAsync(int childId, int currentStoryId, CancellationToken ct)
    {
        var sessions = await _unitOfWork.Repository<ReadingSession>().FindAsync(
            session => session.ChildProfileId == childId
                       && session.Status == SessionStatus.Completed
                       && !session.IsDeleted,
            cancellationToken: ct);
        return sessions.Select(session => session.StoryId).Append(currentStoryId).Distinct().Count();
    }

    private async Task<List<string>> AwardEligibleAsync(
        int childId, IReadOnlyDictionary<BadgeCriteriaType, int> progress, CancellationToken ct)
    {
        var types = progress.Keys.ToList();
        var eligible = (await _unitOfWork.Repository<BadgeDefinition>().FindAsync(
                d => d.Status == BadgeDefinitionStatus.Active && !d.IsDeleted && types.Contains(d.CriteriaType),
                cancellationToken: ct))
            .Where(d => progress[d.CriteriaType] >= d.Threshold)
            .OrderBy(d => d.CriteriaType).ThenBy(d => d.Threshold).ThenBy(d => d.Id)
            .ToList();
        if (eligible.Count == 0) return new List<string>();
        var added = await AwardBadgesAsync(childId, eligible.Select(d => d.Code), ct);
        if (added.Count > 0)
            await StoreEarnedNoticesAsync(childId, eligible.Where(d => added.Contains(d.Code)), ct);
        return added;
    }

    /// <summary>Lưu thông báo "bé vừa nhận huy hiệu" cho chủ hồ sơ trong cùng giao dịch; đẩy realtime ở PublishBadgeNoticesAsync.</summary>
    private async Task StoreEarnedNoticesAsync(int childId, IEnumerable<BadgeDefinition> earned, CancellationToken ct)
    {
        if (_notifications is null) return;
        var child = await _unitOfWork.Repository<ChildProfile>().FirstOrDefaultAsync(c => c.Id == childId && !c.IsDeleted, cancellationToken: ct);
        if (child is null) return;
        var ownerId = child.OwnerUserId;
        var owner = await _unitOfWork.Repository<UserAccount>().FirstOrDefaultAsync(
            u => u.Id == ownerId && !u.IsDeleted && u.Status == AccountStatus.Active, cancellationToken: ct);
        if (owner is null) return;

        foreach (var d in earned)
        {
            var payload = JsonSerializer.Serialize(new { childProfileId = child.Id, nickname = child.Nickname, badgeCode = d.Code, badgeName = d.Name });
            var notice = await _notifications.CreateStoredAsync(owner.Id, NotificationType.ChildBadgeEarned, payload, ct);
            _pendingNotices.Add((owner.Id, notice));
        }
    }

    private async Task<List<string>> AwardBadgesAsync(int childId, IEnumerable<string> wanted, CancellationToken ct)
    {
        var owned = (await _unitOfWork.Repository<Badge>().FindAsync(
                badge => badge.ChildProfileId == childId && !badge.IsDeleted, cancellationToken: ct))
            .Select(badge => badge.BadgeCode).ToHashSet(StringComparer.Ordinal);
        var added = new List<string>();
        foreach (var code in wanted)
        {
            if (!owned.Add(code))
            {
                continue;
            }

            await _unitOfWork.Repository<Badge>().AddAsync(new Badge
            {
                ChildProfileId = childId,
                BadgeCode = code,
                EarnedAt = DateTime.UtcNow
            }, ct);
            added.Add(code);
        }

        return added;
    }

    private async Task LogAsync(
        int sessionId, int exp, string reason, IReadOnlyList<string> newBadges, CancellationToken ct)
    {
        var logs = _unitOfWork.Repository<TelemetryLog>();
        if (exp > 0)
        {
            await logs.AddAsync(NewLog(sessionId, TelemetryEventType.RewardGranted, new { exp, reason }), ct);
        }

        foreach (var code in newBadges)
        {
            await logs.AddAsync(NewLog(sessionId, TelemetryEventType.BadgeUnlocked, new { badge = code }), ct);
        }
    }

    private static TelemetryLog NewLog(int sessionId, TelemetryEventType type, object payload) => new()
    {
        ReadingSessionId = sessionId,
        EventType = type,
        EventPayload = JsonSerializer.Serialize(payload),
        OccurredAt = DateTime.UtcNow
    };
}
