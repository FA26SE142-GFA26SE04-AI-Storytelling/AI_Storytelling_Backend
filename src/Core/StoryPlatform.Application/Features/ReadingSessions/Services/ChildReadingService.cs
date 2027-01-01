using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Features.ChildProfiles.Learning;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Services;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.ParentAuthoring;
using System.Text.Json;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Application.Features.ChildProfiles.ReadingSlots;
using StoryPlatform.Application.Features.Events.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime;
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.DTOs;
using StoryPlatform.Application.Features.ChildProfiles.ReadingTime.Interfaces;
using StoryPlatform.Application.Common.Time;
using StoryPlatform.Application.Features.Payments.Interfaces;
using StoryPlatform.Application.Features.Payments.Services;
using StoryPlatform.Application.Features.PlanBenefits.DTOs;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Application.Features.PlanBenefits.Services;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

public class ChildReadingService : IChildReadingService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IChildRoadmapEligibility _eligibility;
    private readonly IChildRoadmapProgressRecorder _recorder;
    private readonly IChildMediaUrlSigner? _mediaUrls;
    private readonly IChildRewardService _rewards;
    private readonly IReadingSlotService? _readingSlots;
    private readonly IPlanBenefitService? _planBenefits;
    private readonly IPlanUsageService? _planUsage;
    private readonly IEventIntegrationHooks? _eventHooks;
    private readonly ILogger<ChildReadingService>? _logger;
    private readonly IReadingTimeGate? _readingTime;
    private readonly TimeProvider _clock;
    private readonly ISubscriptionService? _subscriptions;
    private readonly StorytellingConversationOptions _storytellingConversation;
    private readonly ITaleAvailability? _taleAvailability;
    private readonly string _storytellingWakePhrase;
    private readonly IStorytellingPackageService? _storytellingPackages;
    private readonly IParentManualReadingAuthority? _manualReading;
    private readonly StorytellingSessionMemory? _sessionMemory;

    /// <param name="readingSlots">Hồ sơ đang chỉ xem (vượt số hồ sơ của gói) không mở được phiên đọc; null thì không chặn.</param>
    public ChildReadingService(
        IUnitOfWork unitOfWork,
        IChildRoadmapEligibility eligibility,
        IChildRoadmapProgressRecorder recorder,
        IChildRewardService rewards,
        IChildMediaUrlSigner? mediaUrls = null,
        IReadingSlotService? readingSlots = null,
        IPlanBenefitService? planBenefits = null,
        IPlanUsageService? planUsage = null,
        IEventIntegrationHooks? eventHooks = null,
        ILogger<ChildReadingService>? logger = null,
        IReadingTimeGate? readingTime = null,
        TimeProvider? clock = null,
        ISubscriptionService? subscriptions = null,
        StorytellingConversationOptions? storytellingConversation = null,
        IStorytellingPackageService? storytellingPackages = null,
        IParentManualReadingAuthority? manualReading = null,
        StorytellingSessionMemory? sessionMemory = null,
        ITaleAvailability? taleAvailability = null)
    {
        _sessionMemory = sessionMemory;
        _manualReading = manualReading;
        _storytellingConversation = storytellingConversation ?? new StorytellingConversationOptions();
        _taleAvailability = taleAvailability;
        _storytellingWakePhrase = storytellingConversation?.WakePhrase ?? StorytellingWakeWord.NamePhrase;
        _storytellingPackages = storytellingPackages;
        _clock = clock ?? TimeProvider.System;
        _subscriptions = subscriptions;
        _readingTime = readingTime;
        _readingSlots = readingSlots;
        _planBenefits = planBenefits;
        _planUsage = planUsage;
        _eventHooks = eventHooks;
        _logger = logger;
        _mediaUrls = mediaUrls;
        _unitOfWork = unitOfWork;
        _eligibility = eligibility;
        _recorder = recorder;
        _rewards = rewards;
    }

    public async Task<ReadingSessionStartedDto> StartAsync(
        int childProfileId, string sessionKey, StartReadingRequestDto request, CancellationToken ct = default)
    {
        if ((request.StoryId.HasValue ? 1 : 0) + (request.FamilyConfirmationId.HasValue ? 1 : 0) != 1)
        {
            throw new BadRequestException("Hãy chọn đúng một truyện để đọc.");
        }

        var child = await _unitOfWork.Repository<ChildProfile>().GetByIdAsync(childProfileId, ct);
        if (child == null || child.IsDeleted || child.Status != ChildProfileStatus.Active)
        {
            throw new ForbiddenException(ChildReadingPolicy.ProfileUnavailableMessage);
        }

        // Hồ sơ chỉ xem: trẻ thấy thông điệp chung, không lộ lý do gói (Bước 3.0).
        if (_readingSlots != null
            && !(await _readingSlots.GetReadableProfileIdsAsync(child.OwnerUserId, ct)).Contains(child.Id))
        {
            throw new ForbiddenException(ChildReadingPolicy.ProfileUnavailableMessage);
        }

        if (_readingTime != null)
        {
            await _readingTime.EnsureCanStartAsync(childProfileId, childFacing: true, ct);
        }

        var childSession = await _unitOfWork.Repository<ChildSession>().FirstOrDefaultAsync(
            value => value.SessionKey == sessionKey && value.ChildProfileId == childProfileId, cancellationToken: ct);
        if (childSession == null || childSession.IsDeleted || childSession.IsIdleExpired(DateTime.UtcNow)
            || childSession.ChildAccessCredentialId.HasValue == childSession.SupervisorSessionId.HasValue)
        {
            throw new ForbiddenException(ChildReadingPolicy.ProfileUnavailableMessage);
        }

        var (story, version) = await ResolveTargetAsync(childProfileId, request, ct);
        var versionId = version.Id;
        var isParentManualStory = !request.FamilyConfirmationId.HasValue && ParentStoryContext.IsEditorStory(story);

        if (!request.FamilyConfirmationId.HasValue && !isParentManualStory && await _eligibility.EvaluateAsync(child, story, ct) != null)
        {
            throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);
        }

        var learning = await _unitOfWork.Repository<LearningProfile>().FirstOrDefaultAsync(
            value => value.ChildProfileId == childProfileId && !value.IsDeleted, cancellationToken: ct);
        var preferredReadingMode = learning?.ReadingMode ?? ReadingModeDefaults.ForAgeBand(child.AgeBand);

        var storyId = story.Id;
        await _unitOfWork.BeginTransactionAsync(ct);
        var committed = false;
        try
        {
            var eventWeeklyLimitWaived = false;
            var allowedToResume = false;
            var benefits = request.StoryId.HasValue && story.Scope == StoryScope.Creator
                && _planBenefits != null && _planUsage != null
                ? await _planBenefits.GetForUserAsync(child.OwnerUserId, ct)
                : null;
            if (benefits?.WeeklyNewLibraryStories != null)
            {
                // Khóa tài khoản trước khóa truyện để hai trẻ không dùng chung lượt cuối.
                await _unitOfWork.AcquireTransactionLockAsync(SubscriptionService.AccountLockKey(child.OwnerUserId), ct);
            }

            // Serialize starts before checking sessions and the unique progress row.
            await _unitOfWork.AcquireTransactionLockAsync(storyId, ct);
            if (request.FamilyConfirmationId is int lockedGrant)
            {
                var family = await new ParentStoryPackageReader(_unitOfWork, new ChildProfileAccessGuard(_unitOfWork)).AuthorizeAsync(childProfileId, lockedGrant, ct);
                await EnsureFamilyStoryHasScenesAsync(family.Version.Id, ChildListeningCatalog.ManifestOf(family.Package), ct);
            }
            else if (isParentManualStory)
            {
                var reader = CreateManualGrantReader();
                var activeGrant = await reader.FindActiveAsync(childProfileId, storyId, versionId, ct)
                                  ?? throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);
                await AuthorizeManualReadingAsync(childProfileId, activeGrant.Id, ct);
                await reader.AuthorizeForReadingAsync(childProfileId, activeGrant, story, version, ct);
            }

            var utcNow = _clock.GetUtcNow().UtcDateTime;
            var startOfToday = VietnamTime.StartOfDayUtc(utcNow);
            var sessions = _unitOfWork.Repository<ReadingSession>();
            var staleSessions = await sessions.FindAsync(
                PlanUsageService.StaleOpenSessionFilter(childProfileId, storyId, versionId, request.FamilyConfirmationId, startOfToday),
                cancellationToken: ct);
            foreach (var staleSession in staleSessions)
            {
                staleSession.Status = SessionStatus.Abandoned;
                staleSession.UpdatedAt = utcNow;
                sessions.Update(staleSession);
            }

            string? limitMessage = null;
            if (benefits?.WeeklyNewLibraryStories != null)
            {
                (eventWeeklyLimitWaived, allowedToResume, limitMessage, benefits) = await EnsureWeeklyLibraryAllowanceAsync(
                    child.OwnerUserId, childProfileId, storyId, versionId, benefits, utcNow, ct);
            }

            ReadingSession? open = null;
            if (limitMessage == null)
            {
                open = (await sessions.FindAsync(
                        PlanUsageService.OpenSessionFilter(childProfileId, storyId, versionId, request.FamilyConfirmationId, startOfToday),
                        cancellationToken: ct))
                    .OrderByDescending(session => session.StartedAt).FirstOrDefault();

                if (open == null && allowedToResume && benefits?.WeeklyNewLibraryStories != null)
                {
                    // Phiên có thể đã bị buộc thoát. Kiểm tra lượt mới trước khi tạo phiên thay thế.
                    (eventWeeklyLimitWaived, _, limitMessage, benefits) = await EnsureWeeklyLibraryAllowanceAsync(
                        child.OwnerUserId, childProfileId, storyId, versionId, benefits, utcNow, ct, allowResume: false);
                }
            }

            if (limitMessage != null)
            {
                if (staleSessions.Count > 0)
                {
                    // Hết lượt vẫn phải lưu trạng thái Abandoned của các phiên cũ.
                    await _unitOfWork.SaveChangesAsync(ct);
                    await _unitOfWork.CommitTransactionAsync(ct);
                    committed = true;
                }

                throw new ForbiddenException(limitMessage);
            }

            var (progress, progressExists) = await GetOrCreateProgressAsync(childProfileId, storyId, ct);
            var resumed = open != null;
            if (open == null)
            {
                var (previousSessions, _) = await sessions.GetPagedAsync(1, 1,
                    session => session.ChildProfileId == childProfileId && session.StoryId == storyId && !session.IsDeleted,
                    query => query.OrderByDescending(session => session.StartedAt).ThenByDescending(session => session.Id),
                    cancellationToken: ct);
                if (previousSessions.FirstOrDefault()?.Status == SessionStatus.Completed)
                {
                    progress.LastPageRead = 1;
                    progress.UpdatedAt = utcNow;
                    if (progressExists)
                    {
                        _unitOfWork.Repository<ReadingProgress>().Update(progress);
                    }
                }

                open = await sessions.AddAsync(new ReadingSession
                {
                    ChildProfileId = childProfileId,
                    StoryId = storyId,
                    StoryVersionId = versionId,
                    FamilyConfirmationId = request.FamilyConfirmationId,
                    ParentStoryPackageId = request.FamilyConfirmationId is int grantId ? (await _unitOfWork.Repository<ParentStoryOperation>().GetByIdAsync(grantId, ct))!.ParentStoryPackageId : null,
                    Status = SessionStatus.Started,
                    StartedAt = benefits is { NewLibraryStoriesPeriod: PlanBenefitsDto.CyclePeriod }
                        && benefits.NewLibraryStoriesPeriodStart > utcNow
                        ? benefits.NewLibraryStoriesPeriodStart
                        : utcNow,
                    ChildAccessCredentialId = childSession.ChildAccessCredentialId,
                    SupervisorSessionId = childSession.SupervisorSessionId
                }, ct);
                await _unitOfWork.SaveChangesAsync(ct);
                await AddTelemetryAsync(open.Id, TelemetryEventType.SessionStarted,
                    eventWeeklyLimitWaived ? new { eventWeeklyLimitWaived = true } : null, ct);
            }

            await _unitOfWork.SaveChangesAsync(ct);
            await _unitOfWork.CommitTransactionAsync(ct);
            return new ReadingSessionStartedDto
            {
                SessionId = open.Id,
                StoryId = storyId,
                Resumed = resumed,
                LastPage = progress.LastPageRead,
                LastReadingMode = progress.LastReadingMode,
                PreferredReadingMode = preferredReadingMode.ToString(),
                IsBookmarked = progress.IsBookmarked,
                IsFavorited = progress.IsFavorited
            };
        }
        catch when (!committed)
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }
    }

    public const string WeeklyLibraryLimitMessageFormat =
        "Đã mở đủ {0} truyện thư viện mới trong tuần. Truyện mới mở lại vào thứ Hai.";

    public const string CycleLibraryLimitMessageFormat =
        "Đã mở đủ {0} truyện thư viện mới trong chu kỳ. Truyện mới mở lại từ ngày {1:dd/MM/yyyy} nếu gia hạn gói.";

    public const string WeeklyLibraryReadLimitMessageFormat =
        "Đã dùng hết {0} lượt đọc thư viện trong tuần. Lượt đọc mới có lại vào thứ Hai.";

    public const string CycleLibraryReadLimitMessageFormat =
        "Đã dùng hết {0} lượt đọc thư viện trong chu kỳ. Lượt đọc mới có lại từ ngày {1:dd/MM/yyyy} nếu gia hạn gói.";

    private async Task<(bool Waived, bool AllowedToResume, string? LimitMessage, PlanBenefitsDto Benefits)>
        EnsureWeeklyLibraryAllowanceAsync(
            int ownerUserId, int childProfileId, int storyId, int storyVersionId,
            PlanBenefitsDto benefits, DateTime utcNow, CancellationToken ct,
            bool allowResume = true, bool allowActivation = true)
    {
        if (benefits.WeeklyNewLibraryStories is not int limit)
        {
            return (false, false, null, benefits);
        }

        var usage = _planUsage!;
        var usesOpens = benefits.LibraryLimitRule == PlanBenefitsDto.OpensRule;
        var usesReads = benefits.LibraryLimitRule == PlanBenefitsDto.ReadsRule;
        var alreadyCounted = benefits.LibraryLimitRule switch
        {
            PlanBenefitsDto.OpensRule => allowResume && await usage.HasOpenLibrarySessionAsync(childProfileId, storyId, storyVersionId, utcNow, ct),
            PlanBenefitsDto.ReadsRule => await usage.HasCountedLibraryReadTodayAsync(ownerUserId, storyId, utcNow, ct),
            _ => await usage.HasOpenedLibraryStoryAsync(ownerUserId, storyId, ct)
        };
        if (alreadyCounted)
        {
            return (false, usesOpens, null, benefits);
        }

        if (_eventHooks != null && await _eventHooks.IsStoryExemptFromWeeklyLimitAsync(ownerUserId, storyId, ct))
        {
            return (true, false, null, benefits);
        }

        var counted = benefits.LibraryLimitRule switch
        {
            PlanBenefitsDto.OpensRule => await usage.CountLibraryOpensInPeriodAsync(
                ownerUserId, benefits.NewLibraryStoriesPeriodStart, benefits.NewLibraryStoriesResetsAt, ct),
            PlanBenefitsDto.ReadsRule => await usage.CountLibraryReadsInPeriodAsync(
                ownerUserId, benefits.NewLibraryStoriesPeriodStart, benefits.NewLibraryStoriesResetsAt, ct),
            _ => await usage.CountNewLibraryStoriesInPeriodAsync(
                ownerUserId, benefits.NewLibraryStoriesPeriodStart, benefits.NewLibraryStoriesResetsAt, ct)
        };
        if (counted < limit)
        {
            return (false, false, null, benefits);
        }

        var isCycle = benefits.NewLibraryStoriesPeriod == PlanBenefitsDto.CyclePeriod;
        if (isCycle && allowActivation && _subscriptions != null)
        {
            var activated = await _subscriptions.ActivateNextCycleIfLibraryExhaustedAsync(ownerUserId, utcNow, ct);
            var refreshed = await _planBenefits!.GetForUserAsync(ownerUserId, ct);

            // A payment may have started another cycle while this request waited for the user lock.
            if (activated || refreshed.NewLibraryStoriesPeriod != benefits.NewLibraryStoriesPeriod
                || refreshed.NewLibraryStoriesPeriodStart != benefits.NewLibraryStoriesPeriodStart
                || refreshed.NewLibraryStoriesResetsAt != benefits.NewLibraryStoriesResetsAt)
            {
                return await EnsureWeeklyLibraryAllowanceAsync(
                    ownerUserId, childProfileId, storyId, storyVersionId, refreshed, utcNow, ct,
                    allowResume, allowActivation: false);
            }
        }

        var message = isCycle
            ? string.Format(usesOpens || usesReads ? CycleLibraryReadLimitMessageFormat : CycleLibraryLimitMessageFormat,
                limit, VietnamTime.LocalDate(benefits.NewLibraryStoriesResetsAt))
            : string.Format(usesOpens || usesReads ? WeeklyLibraryReadLimitMessageFormat : WeeklyLibraryLimitMessageFormat, limit);
        return (false, false, message, benefits);
    }

    /// <summary>Mở phiên truyện một bé phải qua đúng các kiểm của bài đọc tĩnh; thiếu cửa kiểm hoặc bị từ chối thì truyện không mở.</summary>
    private async Task AuthorizeManualReadingAsync(int childProfileId, int grantId, CancellationToken ct)
    {
        if (_manualReading is null) throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);
        try { await _manualReading.AuthorizeAsync(childProfileId, grantId, ct); }
        catch (AppException) { throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage); }
    }

    private ParentManualGrantReader CreateManualGrantReader()
    {
        var guard = new ChildProfileAccessGuard(_unitOfWork);
        return new ParentManualGrantReader(_unitOfWork, guard, new ParentManualAuthoringPolicy(_unitOfWork, guard));
    }

    private async Task EnsureFamilyStoryHasScenesAsync(int versionId, ParentPackageManifest? manifest, CancellationToken ct)
    {
        if (manifest is { SceneIds.Length: 0 })
            throw new ConflictException("FAMILY_STORY_TEXT_ONLY", "FAMILY_STORY_TEXT_ONLY");

        var hasScenes = await _unitOfWork.Repository<StoryScene>().ExistsAsync(
            x => x.StoryVersionId == versionId && !x.IsDeleted, ct);
        if (!hasScenes)
            throw new ConflictException("FAMILY_STORY_TEXT_ONLY", "FAMILY_STORY_TEXT_ONLY");
    }

    private async Task<(Story Story, StoryVersion Version)> ResolveTargetAsync(
        int childProfileId, StartReadingRequestDto request, CancellationToken ct)
    {
        Story? story;
        StoryVersion? version;
        if (request.FamilyConfirmationId is int familyId)
        {
            var family = await new ParentStoryPackageReader(_unitOfWork, new ChildProfileAccessGuard(_unitOfWork)).AuthorizeAsync(childProfileId, familyId, ct);
            await EnsureFamilyStoryHasScenesAsync(family.Version.Id, ChildListeningCatalog.ManifestOf(family.Package), ct);
            return (family.Story, family.Version);
        }

        var candidate = await _unitOfWork.Repository<Story>().GetByIdAsync(request.StoryId!.Value, ct);
        if (candidate != null && !candidate.IsDeleted && ParentStoryContext.IsEditorStory(candidate))
        {
            var reader = CreateManualGrantReader();
            var grant = await reader.FindLatestActiveForStoryAsync(childProfileId, candidate.Id, ct)
                        ?? throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);
            if (grant.StoryVersionId is not int grantedVersionId)
                throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);
            var grantVersion = await _unitOfWork.Repository<StoryVersion>().GetByIdAsync(grantedVersionId, ct)
                               ?? throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);
            await AuthorizeManualReadingAsync(childProfileId, grant.Id, ct);
            await reader.AuthorizeForReadingAsync(childProfileId, grant, candidate, grantVersion, ct);
            return (candidate, grantVersion);
        }

        var found = await ChildStoryLookup.FindAsync(_unitOfWork, childProfileId, request.StoryId!.Value, ct);
        story = found?.Story;
        version = found?.Version;

        if (story == null || story.IsDeleted || version == null || version.IsDeleted || version.StoryId != story.Id)
        {
            throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);
        }

        return (story, version);
    }

    private async Task<(ReadingProgress Progress, bool Exists)> GetOrCreateProgressAsync(
        int childProfileId, int storyId, CancellationToken ct)
    {
        var repository = _unitOfWork.Repository<ReadingProgress>();
        var progress = await repository.FirstOrDefaultAsync(
            value => value.ChildProfileId == childProfileId && value.StoryId == storyId, cancellationToken: ct);
        if (progress != null)
        {
            return (progress, true);
        }

        progress = await repository.AddAsync(
            new ReadingProgress { ChildProfileId = childProfileId, StoryId = storyId, LastPageRead = 1 }, ct);
        return (progress, false);
    }

    private Task AddTelemetryAsync(int sessionId, TelemetryEventType type, object? payload, CancellationToken ct) =>
        _unitOfWork.Repository<TelemetryLog>().AddAsync(new TelemetryLog
        {
            ReadingSessionId = sessionId,
            EventType = type,
            EventPayload = payload == null ? null : JsonSerializer.Serialize(payload),
            OccurredAt = DateTime.UtcNow
        }, ct);

    private async Task<ReadingSession> RequireSessionAsync(int childProfileId, int sessionId, CancellationToken ct) =>
        (await RequireSessionWithPackageAsync(childProfileId, sessionId, ct)).Session;

    /// <summary>Phiên đọc của bé kèm gói gia đình vừa được kiểm tra; Package là null khi phiên không đọc từ gói.</summary>
    private async Task<(ReadingSession Session, ParentStoryPackage? Package)> RequireSessionWithPackageAsync(
        int childProfileId, int sessionId, CancellationToken ct)
    {
        var session = await FindOwnSessionAsync(childProfileId, sessionId, ct);
        var package = await ParentStoryPackageReader.ForSessionAsync(_unitOfWork, session, ct);
        await ParentManualGrantReader.EnsureParentStoryGrantAsync(_unitOfWork, session, ct);
        return (session, package);
    }

    private async Task<ReadingSession> FindOwnSessionAsync(int childProfileId, int sessionId, CancellationToken ct)
    {
        // Read without tracking so a second read after the workflow lock sees the latest saved state.
        var session = await _unitOfWork.Repository<ReadingSession>().FirstOrDefaultAsync(
            value => value.Id == sessionId, cancellationToken: ct);
        if (session == null || session.IsDeleted || session.ChildProfileId != childProfileId)
        {
            throw new NotFoundException("Phiên đọc", sessionId);
        }

        return session;
    }

    /// <summary>
    /// Tranh của một scene theo thứ tự beat: mỗi beat lấy tranh đang dùng (IsCurrent) mới nhất.
    /// assets đã xếp mới nhất trước nên OrderByDescending(IsCurrent) (sắp xếp ổn định) vẫn giữ thứ tự mới nhất.
    /// </summary>
    private static List<ReadingIllustrationDto> SceneIllustrations(
        int sceneId, IEnumerable<IllustrationBeat> beats, IReadOnlyList<MediaAsset> assets) =>
        beats.Where(beat => beat.StorySceneId == sceneId)
            .OrderBy(beat => beat.BeatOrder)
            .Select(beat => new
            {
                Beat = beat,
                Asset = assets
                    .Where(asset => asset.Type == MediaType.Illustration && asset.IllustrationBeatId == beat.Id && asset.Url != null)
                    .OrderByDescending(asset => asset.IsCurrent)
                    .FirstOrDefault()
            })
            .Where(pair => pair.Asset is not null)
            .Select(pair => new ReadingIllustrationDto
            {
                BeatOrder = pair.Beat.BeatOrder,
                StartOffset = pair.Beat.StartOffset,
                EndOffset = pair.Beat.EndOffset,
                Url = pair.Asset!.Url
            }).ToList();

    public async Task<ReadingContentDto> GetContentAsync(int childProfileId, int sessionId, CancellationToken ct = default)
    {
        var (session, parentPackage) = await RequireSessionWithPackageAsync(childProfileId, sessionId, ct);
        if (session.Status == SessionStatus.ForceExited || session.ForceExitRequestedAt != null)
        {
            throw new ForbiddenException(ReadingSessionInterruptPolicy.ChildMessage);
        }

        var version = await RequireSessionVersionAsync(session, ct);
        var versionId = version.Id;
        var manifest = ChildListeningCatalog.ManifestOf(parentPackage);
        var allowedWords = manifest?.VocabularyIds.ToList() ?? [];
        var (scenes, segments, beats, assets, interactions, options) =
            await ChildListeningCatalog.LoadAsync(_unitOfWork, session, versionId, manifest, ct);
        var vocabulary = await _unitOfWork.Repository<StoryVocabulary>().FindAsync(
            word => word.StoryVersionId == versionId && word.ParentStoryPackageId == session.ParentStoryPackageId && (parentPackage == null || allowedWords.Contains(word.Id)) && !word.IsDeleted, cancellationToken: ct);
        var vocabularyAudio = parentPackage is not null ? assets.Where(x => x.Type == MediaType.VocabularyAudio && x.StoryVocabularyId.HasValue).ToDictionary(x => x.StoryVocabularyId!.Value, x => x.Url!) : await VocabularyAudioLookup.FindUrlsAsync(
            _unitOfWork, vocabulary.Select(word => word.Id).ToList(), ct);
        IReadOnlyList<ListeningInteractionAttempt> attempts = interactions.Count == 0 ? [] :
            await _unitOfWork.Repository<ListeningInteractionAttempt>().FindAsync(
                attempt => attempt.ReadingSessionId == sessionId && !attempt.IsDeleted && !attempt.IsSuperseded, cancellationToken: ct);
        var profile = await _unitOfWork.Repository<ChildProfile>().GetByIdAsync(childProfileId, ct);
        if (profile is null || profile.IsDeleted) throw new NotFoundException("Hồ sơ trẻ", childProfileId);
        var childAge = ListeningAgeSets.AgeFor(profile.Age);
        var listening = ChildListeningContent.Build(sessionId, childAge, scenes, segments, interactions, options, assets, attempts, beats);
        var progress = await _unitOfWork.Repository<ReadingProgress>().FirstOrDefaultAsync(
            row => row.ChildProfileId == childProfileId && row.StoryId == session.StoryId, cancellationToken: ct);
        var listenOnly = progress?.ListenOnly ?? false;
        var storytellingPolicy = await _unitOfWork.Repository<SafetyPolicy>().FirstOrDefaultAsync(
            policy => policy.ChildProfileId == childProfileId && !policy.IsDeleted, cancellationToken: ct);
        var storytellingSettings = StorytellingSettings.Parse(storytellingPolicy?.StorytellingSettings);
        var storytellingPreferences = StorytellingPreferences.Parse(profile.StorytellingPreferences);
        var conversationOn = storytellingSettings.ConversationEnabled
                             && (_taleAvailability is null ? _storytellingConversation.Enabled : await _taleAvailability.IsOpenAsync(ct));
        StorytellingPackageState? approvedStorytelling =
            conversationOn
                ? _storytellingConversation.PackageFor(
                    _storytellingPackages is null ? null : await _storytellingPackages.LoadApprovedForVersionAsync(session.StoryId, versionId, ct),
                    parentPackage, session.StoryId, versionId)
                : null;
        // AI trực tiếp không bật thì mọi câu người kể nói với bé phải nằm trong gói đã được người duyệt; chưa có gói thì không có hội thoại.
        if (approvedStorytelling is null) conversationOn = false;

        // Gói gia đình chỉ gồm các phần phụ huynh đã chọn và xác nhận, không có lời nhắn.
        var lessonMessage = parentPackage is null && !string.IsNullOrWhiteSpace(version.LessonMessage) ? version.LessonMessage : null;
        var lessonAudio = lessonMessage is null ? null : await MediaGeneration.Services.LessonAudioParts.FindAsync(_unitOfWork, versionId, lessonMessage, ct);

        var content = new ReadingContentDto
        {
            SessionId = session.Id,
            StoryId = session.StoryId,
            Title = version.Title,
            Lesson = version.Lesson,
            LessonMessage = lessonMessage,
            LessonAudioUrl = lessonAudio?.Url,
            LessonWordTimingsJson = lessonAudio?.WordTimings,
            ListenOnly = listenOnly,
            StorytellingConversationEnabled = conversationOn,
            StorytellingVoiceInputMode = storytellingSettings.VoiceInputMode.ToString(),
            StorytellingWakePhrase = _storytellingWakePhrase,
            StorytellingBedtimeMode = storytellingSettings.BedtimeMode,
            StorytellingPlaybackRate = storytellingPreferences.EffectiveRate(storytellingSettings.BedtimeMode),
            StorytellingConversationMuted = storytellingPreferences.ConversationMuted,
            StorytellingPackageRevision = approvedStorytelling?.PackageRevision,
            Scenes = scenes.Select(scene =>
            {
                var interaction = listening.GetValueOrDefault(scene.Id)?.Interaction;
                var sceneSegments = segments.Where(segment => segment.StorySceneId == scene.Id)
                    .OrderBy(segment => segment.SegmentOrder)
                    .Select(segment =>
                    {
                        var audio = assets.FirstOrDefault(asset =>
                            asset.Type == MediaType.TtsAudio && asset.StorySegmentId == segment.Id);
                        return new ReadingSegmentDto
                        {
                            SegmentId = segment.Id,
                            SegmentOrder = segment.SegmentOrder,
                            StartOffset = segment.StartOffset,
                            EndOffset = segment.EndOffset,
                            Text = segment.TextContent,
                            AudioUrl = audio?.Url,
                            WordTimingsJson = audio?.WordTimings
                        };
                    }).ToList();

                ReadingStorytellingCueDto? cue = null;
                // Bedtime: không có lời mời chủ động.
                if (interaction is null && approvedStorytelling is not null && !storytellingSettings.BedtimeMode)
                {
                    var inviteItem = approvedStorytelling.Items.FirstOrDefault(item =>
                        item.SceneId == scene.Id && string.Equals(item.PartKey, StorytellingAudioCatalog.Invite, StringComparison.Ordinal));
                    if (inviteItem is not null && !string.IsNullOrWhiteSpace(inviteItem.AudioStoragePath))
                    {
                        cue = new ReadingStorytellingCueDto
                        {
                            CueId = inviteItem.CueId ?? $"scene-{scene.SceneIndex}-cue",
                            SegmentId = inviteItem.SegmentId ?? sceneSegments.FirstOrDefault()?.SegmentId ?? 0,
                            Trigger = "AFTER_PROGRESS",
                            ProgressRatio = inviteItem.TriggerRatio ?? StorytellingAudioCatalog.DefaultTriggerRatio,
                            PromptText = inviteItem.Text,
                            PromptAudioUrl = inviteItem.AudioStoragePath,
                            AcceptedIntents = StorytellingAudioCatalog.DefaultProactiveAcceptedIntents,
                            TimeoutMs = inviteItem.TimeoutMs ?? StorytellingAudioCatalog.DefaultTimeoutMs,
                            Skippable = true
                        };
                    }
                }

                return new ReadingSceneDto
                {
                    SceneId = scene.Id,
                    SceneIndex = scene.SceneIndex,
                    Text = scene.SceneText,
                    IllustrationUrl = assets.FirstOrDefault(asset =>
                        asset.Type == MediaType.Illustration && asset.StorySceneId == scene.Id)?.Url,
                    Illustrations = SceneIllustrations(scene.Id, beats, assets),
                    Segments = sceneSegments,
                    Interaction = interaction,
                    StorytellingCue = cue,
                    AttemptedInSession = listening.GetValueOrDefault(scene.Id)?.AttemptedInSession ?? false
                };
            }).ToList(),
            ReadAloudPractice = ChildListeningContent.BuildReadAloud(childAge,
                interactions.Where(interaction => scenes.Any(scene => scene.Id == interaction.StorySceneId)).ToArray(), assets),
            Vocabulary = vocabulary.OrderBy(word => word.Id)
                .Select(word => new ReadingVocabularyDto
                {
                    Id = word.Id, Term = word.Term, AudioUrl = vocabularyAudio.GetValueOrDefault(word.Id),
                    SourceQuote = word.SourceQuote
                }).ToList()
        };
        // Media lưu bằng đường dẫn trong kho; ký link như gói media xem trước của phụ huynh để bé mở được tranh và giọng đọc.
        await _mediaUrls.SignAsync(content, ct, MediaStorage.MediaPreview.DisplayPaths(assets));
        return content;
    }

    public async Task<ReadingProgressDto> SaveProgressAsync(
        int childProfileId, int sessionId, SaveProgressRequestDto request, CancellationToken ct = default)
    {
        var session = await RequireSessionAsync(childProfileId, sessionId, ct);
        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            // Share StartAsync's lock to avoid duplicate progress rows and lost time updates.
            await _unitOfWork.AcquireTransactionLockAsync(session.StoryId, ct);
            session = await RequireSessionAsync(childProfileId, sessionId, ct);
            if (session.Status == SessionStatus.ForceExited || session.ForceExitRequestedAt != null)
            {
                throw new ForbiddenException(ReadingSessionInterruptPolicy.ChildMessage);
            }

            if (!ChildReadingPolicy.IsActive(session.Status))
            {
                throw new ConflictException("Phiên đọc này đã kết thúc.");
            }

            var version = await RequireSessionVersionAsync(session, ct);
            var versionId = version.Id;
            var sceneIndex = (long)request.Page - 1;
            if (request.Page < 1 || !await _unitOfWork.Repository<StoryScene>().ExistsAsync(
                    scene => scene.StoryVersionId == versionId && scene.SceneIndex == sceneIndex && !scene.IsDeleted, ct))
            {
                throw new BadRequestException("Trang này không có trong truyện.");
            }

            string? mode = null;
            if (!string.IsNullOrWhiteSpace(request.ReadingMode))
            {
                var requestedMode = request.ReadingMode.Trim();
                if (!Enum.TryParse<ReadingMode>(requestedMode, ignoreCase: true, out var parsed)
                    || !Enum.IsDefined(parsed)
                    || !string.Equals(requestedMode, parsed.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    throw new BadRequestException("Chế độ đọc không hợp lệ.");
                }

                mode = parsed.ToString();
                session.ReadingMode = parsed;
            }

            var storyId = session.StoryId;
            var repository = _unitOfWork.Repository<ReadingProgress>();
            var progress = await repository.FirstOrDefaultAsync(
                value => value.ChildProfileId == childProfileId && value.StoryId == storyId, cancellationToken: ct);
            var isNew = progress == null;
            progress ??= new ReadingProgress { ChildProfileId = childProfileId, StoryId = storyId };
            progress.LastPageRead = request.Page;
            if (mode != null)
            {
                progress.LastReadingMode = mode;
            }

            progress.UpdatedAt = DateTime.UtcNow;
            if (isNew)
            {
                // Keep new rows Added; Update would mark the generated-key entity as Modified in EF.
                await repository.AddAsync(progress, ct);
            }
            else
            {
                repository.Update(progress);
            }

            session.Status = SessionStatus.Reading;
            session.PagesCompleted = Math.Max(session.PagesCompleted, request.Page - 1);
            var addedSeconds = Math.Clamp(request.AddedSeconds, 0, ChildReadingPolicy.MaxAddedSecondsPerSave);
            session.TimeSpentSeconds = (int)Math.Min((long)session.TimeSpentSeconds + addedSeconds, int.MaxValue);
            session.UpdatedAt = DateTime.UtcNow;
            _unitOfWork.Repository<ReadingSession>().Update(session);

            await AddTelemetryAsync(session.Id, TelemetryEventType.PageViewed, new { page = request.Page }, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            await _unitOfWork.CommitTransactionAsync(ct);

            return new ReadingProgressDto
            {
                SessionId = session.Id,
                Page = progress.LastPageRead,
                ReadingMode = progress.LastReadingMode,
                TimeSpentSeconds = session.TimeSpentSeconds
            };
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task<ReadingCompletedDto> CompleteAsync(int childProfileId, int sessionId, CancellationToken ct = default)
    {
        var session = await RequireSessionAsync(childProfileId, sessionId, ct);
        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            // Use the same lock as start/save, then reread before deciding whether completion is new.
            await _unitOfWork.AcquireTransactionLockAsync(session.StoryId, ct);
            session = await RequireSessionAsync(childProfileId, sessionId, ct);
            if (session.ForceExitRequestedAt != null || session.Status == SessionStatus.ForceExited)
            {
                _sessionMemory?.ClearSession(session.Id);
                throw new ForbiddenException(ReadingSessionInterruptPolicy.ChildMessage);
            }

            if (session.Status == SessionStatus.Completed)
            {
                _sessionMemory?.ClearSession(session.Id);
                var completed = await GetCompletedResultAsync(session, ct);
                await _unitOfWork.CommitTransactionAsync(ct);
                await RecordEventActivitySafelyAsync(childProfileId, session.StoryId, session.Id, ct);
                return completed;
            }

            if (!ChildReadingPolicy.IsActive(session.Status))
            {
                throw new ForbiddenException(ReadingSessionInterruptPolicy.ChildMessage);
            }

            var storyId = session.StoryId;
            var thisSessionId = session.Id;
            var isRetake = await _unitOfWork.Repository<ReadingSession>().ExistsAsync(
                other => other.ChildProfileId == childProfileId
                         && other.StoryId == storyId
                         && other.Id != thisSessionId
                         && other.Status == SessionStatus.Completed
                         && !other.IsDeleted,
                ct);

            session.Status = SessionStatus.Completed;
            session.CompletedAt = DateTime.UtcNow;
            session.UpdatedAt = session.CompletedAt;
            _unitOfWork.Repository<ReadingSession>().Update(session);
            await AddTelemetryAsync(session.Id, TelemetryEventType.SessionCompleted, new { isRetake }, ct);
            // Queue rewards in the same transaction before the roadmap recorder can commit it.
            var reward = await _rewards.OnStoryCompletedAsync(session, isRetake, ct);
            await _unitOfWork.SaveChangesAsync(ct);

            // The recorder reuses this UOW transaction and may commit it. Queue all completion writes before it.
            var roadmap = await _recorder.RecordSessionCompletedAsync(session.Id, isRetake, ct);
            await _unitOfWork.CommitTransactionAsync(ct);
            _sessionMemory?.ClearSession(session.Id);
            await _rewards.PublishBadgeNoticesAsync(ct);
            await RecordEventActivitySafelyAsync(childProfileId, storyId, session.Id, ct);
            return new ReadingCompletedDto
            {
                SessionId = session.Id,
                StoryId = storyId,
                IsRetake = isRetake,
                RoadmapStepCompleted = roadmap != null,
                ExpGained = reward.ExpGained,
                NewBadges = reward.NewBadgeCodes
                    .Concat(roadmap?.NewBadgeCodes ?? Array.Empty<string>())
                    .Distinct(StringComparer.Ordinal)
                    .ToList()
            };
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }
    }

    private async Task RecordEventActivitySafelyAsync(int childProfileId, int storyId, int sessionId, CancellationToken ct)
    {
        if (_eventHooks == null)
        {
            return;
        }

        try
        {
            var child = await _unitOfWork.Repository<ChildProfile>().GetByIdAsync(childProfileId, ct);
            if (child != null)
            {
                await _eventHooks.RecordActivityForActiveEventsAsync(
                    child.OwnerUserId,
                    childProfileId,
                    storyId,
                    TaskVerifierType.ReadEventStories,
                    readingSessionId: sessionId,
                    ct: ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _unitOfWork.DiscardTrackedChanges();
            _logger?.LogWarning("Failed to record event reading activity for session {SessionId} ({ExceptionType}).",
                sessionId, ex.GetType().Name);
        }
    }

    private async Task<ReadingCompletedDto> GetCompletedResultAsync(ReadingSession session, CancellationToken ct)
    {
        var sessionId = session.Id;
        var completion = await _unitOfWork.Repository<TelemetryLog>().FirstOrDefaultAsync(
            log => log.ReadingSessionId == sessionId && log.EventType == TelemetryEventType.SessionCompleted
                   && !log.IsDeleted, cancellationToken: ct);
        var isRetake = false;
        if (completion?.EventPayload != null)
        {
            try
            {
                // Use the original decision: later completions must not turn an earlier first read into a retake.
                using var payload = JsonDocument.Parse(completion.EventPayload);
                isRetake = payload.RootElement.ValueKind == JsonValueKind.Object
                    && payload.RootElement.TryGetProperty("isRetake", out var value)
                    && value.ValueKind == JsonValueKind.True;
            }
            catch (JsonException)
            {
                // Legacy sessions may lack a usable receipt; never repeat their completion side effects.
            }
        }

        return new ReadingCompletedDto
        {
            SessionId = session.Id,
            StoryId = session.StoryId,
            IsRetake = isRetake,
            RoadmapStepCompleted = session.ChildRoadmapItemId.HasValue
        };
    }

    private enum ReadingFlag { Bookmark, Favorite, ListenOnly }

    public Task<ReadingFlagsDto> SetBookmarkAsync(int childProfileId, int sessionId, bool value, CancellationToken ct = default) =>
        SetFlagAsync(childProfileId, sessionId, value, ReadingFlag.Bookmark, ct);

    public Task<ReadingFlagsDto> SetFavoriteAsync(int childProfileId, int sessionId, bool value, CancellationToken ct = default) =>
        SetFlagAsync(childProfileId, sessionId, value, ReadingFlag.Favorite, ct);

    public Task<ReadingFlagsDto> SetListenOnlyAsync(int childProfileId, int sessionId, bool value, CancellationToken ct = default) =>
        SetFlagAsync(childProfileId, sessionId, value, ReadingFlag.ListenOnly, ct);

    private async Task<ReadingFlagsDto> SetFlagAsync(
        int childProfileId, int sessionId, bool value, ReadingFlag flag, CancellationToken ct)
    {
        var session = await RequireSessionAsync(childProfileId, sessionId, ct);
        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync(session.StoryId, ct);
            session = await RequireSessionAsync(childProfileId, sessionId, ct);
            if (session.ForceExitRequestedAt != null || session.Status == SessionStatus.ForceExited)
            {
                throw new ForbiddenException(ReadingSessionInterruptPolicy.ChildMessage);
            }

            var storyId = session.StoryId;
            var repository = _unitOfWork.Repository<ReadingProgress>();
            var progress = await repository.FirstOrDefaultAsync(
                row => row.ChildProfileId == childProfileId && row.StoryId == storyId, cancellationToken: ct);
            var isNew = progress == null;
            progress ??= new ReadingProgress { ChildProfileId = childProfileId, StoryId = storyId };
            switch (flag)
            {
                case ReadingFlag.Bookmark: progress.IsBookmarked = value; break;
                case ReadingFlag.Favorite: progress.IsFavorited = value; break;
                case ReadingFlag.ListenOnly: progress.ListenOnly = value; break;
            }

            progress.UpdatedAt = DateTime.UtcNow;
            if (isNew)
            {
                await repository.AddAsync(progress, ct);
            }
            else
            {
                repository.Update(progress);
            }

            if (flag != ReadingFlag.ListenOnly)
                await AddTelemetryAsync(session.Id,
                    flag == ReadingFlag.Bookmark ? TelemetryEventType.StoryBookmarked : TelemetryEventType.StoryFavorited,
                    new { value }, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            await _unitOfWork.CommitTransactionAsync(ct);
            return new ReadingFlagsDto { IsBookmarked = progress.IsBookmarked, IsFavorited = progress.IsFavorited,
                ListenOnly = progress.ListenOnly };
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task<ReadingFeelingDto> SetFeelingAsync(
        int childProfileId, int sessionId, SetFeelingRequestDto request, CancellationToken ct = default)
    {
        if (!StoryFeelingLabels.TryParse(request.Feeling, out var feeling))
        {
            throw new BadRequestException(ChildReadingPolicy.FeelingChoiceMessage);
        }

        var session = await RequireSessionAsync(childProfileId, sessionId, ct);
        if (session.ForceExitRequestedAt != null || session.Status == SessionStatus.ForceExited)
        {
            throw new ForbiddenException(ReadingSessionInterruptPolicy.ChildMessage);
        }

        if (session.Status != SessionStatus.Completed)
        {
            throw new ConflictException(ChildReadingPolicy.FeelingAfterReadingMessage);
        }

        session.Feeling = feeling;
        session.UpdatedAt = DateTime.UtcNow;
        _unitOfWork.Repository<ReadingSession>().Update(session);
        await _unitOfWork.SaveChangesAsync(ct);

        return new ReadingFeelingDto
        {
            SessionId = session.Id,
            Feeling = feeling.ToString(),
            Label = StoryFeelingLabels.Label(feeling)
        };
    }

    public async Task<ForceExitSignalDto> GetSignalAsync(int childProfileId, int sessionId, CancellationToken ct = default)
    {
        // Gọi mỗi 8 giây: chỉ kiểm tra những gì buộc bé dừng đọc, không đếm lại từ vựng, quiz và bài nghe của gói.
        var session = await FindOwnSessionAsync(childProfileId, sessionId, ct);
        await ParentStoryPackageReader.EnsureSessionStillAllowedAsync(_unitOfWork, session, ct);
        await ParentManualGrantReader.EnsureParentStoryGrantAsync(_unitOfWork, session, ct);
        var interrupted = session.ForceExitRequestedAt != null;
        // ReadingSessionInterruptService chỉ đặt ForceExited khi có ForceExitRequestedAt, nên ForceExited không kèm
        // ForceExitRequestedAt nghĩa là phiên đã thoát vì hết giờ ở lần signal trước.
        var timeUpEarlier = !interrupted && session.Status == SessionStatus.ForceExited;

        ReadingTimeStatusDto? readingTime = null;
        if (_readingTime != null && !interrupted)
        {
            // Phiên đang đọc: theo dõi (ghi LastReadingSeenAt). Phiên đã thoát vì hết giờ: chỉ đọc trạng thái hiện tại.
            readingTime = ChildReadingPolicy.IsActive(session.Status)
                ? await _readingTime.TrackReadingAsync(childProfileId, session.StartedAt, ct)
                : timeUpEarlier
                    ? await _readingTime.GetStatusAsync(childProfileId, ct)
                    : null;
        }

        var timeUpNow = readingTime != null && ReadingSchedulePolicy.EndsSession(readingTime.State);
        var shouldExit = interrupted || timeUpEarlier || timeUpNow;
        if (shouldExit && ChildReadingPolicy.IsActive(session.Status))
        {
            session.Status = SessionStatus.ForceExited;
            session.UpdatedAt = DateTime.UtcNow;
            _unitOfWork.Repository<ReadingSession>().Update(session);
            await _unitOfWork.SaveChangesAsync(ct);
        }

        return new ForceExitSignalDto
        {
            ShouldExit = shouldExit,
            ReturnTo = shouldExit ? ReadingSessionInterruptPolicy.ReturnToJourneyMap : null,
            Message = interrupted ? ReadingSessionInterruptPolicy.ChildMessage
                : timeUpNow ? readingTime!.Message
                : timeUpEarlier ? ReadingSchedulePolicy.ChildTimeUpMessage
                : null,
            SessionStatus = session.Status.ToString(),
            ReadingTime = readingTime
        };
    }

    public async Task LogEventAsync(
        int childProfileId, int sessionId, ReadingEventRequestDto request, CancellationToken ct = default)
    {
        var session = await RequireSessionAsync(childProfileId, sessionId, ct);
        if (!Enum.TryParse<TelemetryEventType>(request.EventType, ignoreCase: true, out var type)
            || !ChildReadingPolicy.ClientEvents.Contains(type))
        {
            throw new BadRequestException("Sự kiện này không được gửi từ ứng dụng của trẻ.");
        }

        if ((request.Payload?.Length ?? 0) > ChildReadingPolicy.MaxEventPayloadLength)
        {
            throw new BadRequestException("Nội dung sự kiện quá dài.");
        }

        await _unitOfWork.Repository<TelemetryLog>().AddAsync(new TelemetryLog
        {
            ReadingSessionId = session.Id,
            EventType = type,
            EventPayload = request.Payload,
            OccurredAt = DateTime.UtcNow
        }, ct);
        await _unitOfWork.SaveChangesAsync(ct);
    }

    private async Task<StoryVersion> RequireSessionVersionAsync(ReadingSession session, CancellationToken ct)
    {
        var versionId = session.StoryVersionId ?? throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);
        var version = await _unitOfWork.Repository<StoryVersion>().GetByIdAsync(versionId, ct);
        if (version == null || version.IsDeleted || version.StoryId != session.StoryId)
        {
            throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);
        }

        return version;
    }
}
