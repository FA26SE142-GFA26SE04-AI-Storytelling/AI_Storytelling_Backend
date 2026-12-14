using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Application.Features.RoadmapTemplates;
using System.Text.Json;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ChildRoadmaps.Services;

public partial class ChildRoadmapService : IChildRoadmapService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IChildProfileAccessGuard _guard;
    private readonly IChildRoadmapEligibility _eligibility;
    private readonly IChildRoadmapInserter _inserter;
    private readonly IChildRoadmapAdvancer _advancer;
    private readonly IChildRoadmapNotifier _notifier;
    private readonly IAuditLogWriter _auditLogWriter;

    public ChildRoadmapService(
        IUnitOfWork unitOfWork,
        IChildProfileAccessGuard guard,
        IChildRoadmapEligibility eligibility,
        IChildRoadmapInserter inserter,
        IChildRoadmapAdvancer advancer,
        IChildRoadmapNotifier notifier,
        IAuditLogWriter auditLogWriter)
    {
        _unitOfWork = unitOfWork;
        _guard = guard;
        _eligibility = eligibility;
        _inserter = inserter;
        _advancer = advancer;
        _notifier = notifier;
        _auditLogWriter = auditLogWriter;
    }

    public async Task<AddRoadmapStoryResultDto> AddStoryAsync(
        int actorUserId, AddRoadmapStoryRequestDto request, CancellationToken cancellationToken = default)
    {
        var childIds = request.ChildProfileIds?.Distinct().ToList() ?? new List<int>();
        if (childIds.Count == 0 || childIds.Count > ChildRoadmapPolicy.MaxChildrenPerRequest)
        {
            throw new BadRequestException($"Phải chọn từ 1 đến {ChildRoadmapPolicy.MaxChildrenPerRequest} con.");
        }

        if (!Enum.IsDefined(request.Position))
        {
            throw new BadRequestException(
                "Vị trí phải là NextUp (đọc tiếp theo), End (thêm vào cuối) hoặc Stage (chọn chặng).");
        }

        if (request.Position == RoadmapInsertPosition.Stage)
        {
            if (childIds.Count != 1)
            {
                throw new BadRequestException("Chỉ chọn được chặng khi thêm truyện cho một bé.");
            }

            if (!request.StageNumber.HasValue)
            {
                throw new BadRequestException("Phải chọn chặng muốn thêm vào.");
            }
        }

        var days = ValidateExpectedDays(request.ExpectedDays);
        var note = ValidateNote(request.Note);
        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(request.StoryId, cancellationToken);
        if (story == null || story.IsDeleted)
        {
            throw new NotFoundException("Truyện", request.StoryId);
        }

        var result = new AddRoadmapStoryResultDto();
        foreach (var childId in childIds)
        {
            result.Results.Add(await AddForChildAsync(
                actorUserId, childId, story, request.Position, request.StageNumber, days, note, cancellationToken));
        }

        return result;
    }

    public async Task<ChildRoadmapDto> GetAsync(
        int actorUserId, int childProfileId, CancellationToken cancellationToken = default)
    {
        await _guard.EnsureOwnerAsync(childProfileId, actorUserId, cancellationToken);
        return await BuildRoadmapAsync(childProfileId, cancellationToken);
    }

    private async Task<ChildAddResultDto> AddForChildAsync(
        int actorUserId, int childId, Story story, RoadmapInsertPosition position, int? stageNumber, int? days,
        string? note, CancellationToken cancellationToken)
    {
        var child = await _unitOfWork.Repository<ChildProfile>().GetByIdAsync(childId, cancellationToken);
        if (child == null || child.IsDeleted || !await CanAssignAsync(childId, actorUserId, cancellationToken))
        {
            return Skipped(childId, ChildRoadmapSkipCodes.NoPermission);
        }

        if (child.Status != ChildProfileStatus.Active)
        {
            return Skipped(childId, ChildRoadmapSkipCodes.ProfileInactive);
        }

        if (!await CanUseStoryAsync(actorUserId, child, story, cancellationToken))
        {
            return Skipped(childId, story.Scope == StoryScope.Parent && !story.ChildProfileId.HasValue
                ? ChildRoadmapSkipCodes.StoryUnavailable
                : ChildRoadmapSkipCodes.NoAccessToStory);
        }

        var unsuitable = await _eligibility.EvaluateForParentSelectionAsync(child, story, cancellationToken);
        if (unsuitable.HasValue)
        {
            var skipped = Skipped(childId, SkipCodeFor(unsuitable.Value));
            if (unsuitable == ChildRoadmapSkipReason.BlockedTopic)
                skipped.Message = await _eligibility.DescribeBlockedTopicAsync(child, story, cancellationToken) ?? skipped.Message;
            return skipped;
        }

        // Truyện tự viết: chỉ vào lộ trình khi có gói đã xác nhận cho đúng bé và gói có tương tác hợp kỹ năng của chặng.
        FamilyPin? familyPin = null;
        if (StoryPlatform.Application.Common.ParentStoryContext.IsEditorStory(story))
        {
            var checkedFamily = await CheckFamilyStoryAsync(child, story, position, stageNumber, cancellationToken);
            if (checkedFamily.SkipCode != null)
            {
                return Skipped(childId, checkedFamily.SkipCode);
            }

            familyPin = checkedFamily.Pin;
        }

        var warnings = await BuildWarningsAsync(child, story, cancellationToken);

        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync(-childId, cancellationToken);
            var inserted = (await _inserter.InsertAsync(new InsertRequest(
                childId, actorUserId, new[] { new NewRoadmapStep(story.Id, days, note, null, familyPin?.Focus, familyPin?.ConfirmationId) }, position,
                ChildRoadmapItemSource.Manual, null, MoveExisting: true, StageNumber: stageNumber),
                cancellationToken)).Single();

            if (!inserted.Created && !inserted.Moved)
            {
                await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
                return Skipped(childId, ChildRoadmapSkipCodes.AlreadyInRoadmap, inserted.ItemId);
            }

            await _advancer.AdvanceAsync(childId, cancellationToken);
            await _auditLogWriter.LogAsync(
                actorUserId, inserted.Moved ? "ChildRoadmapStoryMoved" : "ChildRoadmapStoryAdded",
                nameof(ChildRoadmapItem), inserted.ItemId,
                beforeState: null,
                afterState: new { childProfileId = childId, storyId = story.Id, position = position.ToString(), stageNumber },
                cancellationToken: cancellationToken);
            await _notifier.NotifyOtherSupervisorsAsync(
                childId, actorUserId, NotificationType.RoadmapStoryAdded,
                new { childProfileId = childId, storyId = story.Id, position = position.ToString(), stageNumber },
                cancellationToken);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);

            return new ChildAddResultDto
            {
                ChildProfileId = childId,
                Outcome = !inserted.Moved ? "Added"
                    : position == RoadmapInsertPosition.NextUp ? "MovedToNext" : "Moved",
                ItemId = inserted.ItemId,
                Warnings = warnings
            };
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }
    }

    private sealed record FamilyPin(int ConfirmationId, ListeningInteractionType Focus);

    /// <summary>
    /// Truyện tự viết vào lộ trình: cần xác nhận gia đình còn hiệu lực cho đúng bé, gói hợp lệ, và có ít nhất một
    /// tương tác đúng tuổi bé thuộc kỹ năng của chặng (không xác định được kỹ năng thì chỉ cần có tương tác đúng tuổi).
    /// </summary>
    private async Task<(FamilyPin? Pin, string? SkipCode)> CheckFamilyStoryAsync(
        ChildProfile child, Story story, RoadmapInsertPosition position, int? stageNumber, CancellationToken cancellationToken)
    {
        var childId = child.Id;
        var storyId = story.Id;
        var grants = await _unitOfWork.Repository<ParentStoryOperation>().FindAsync(
            grant => grant.Kind == "FamilyConfirmation" && grant.ChildProfileId == childId
                     && grant.StoryId == storyId && grant.RevokedAt == null && !grant.IsDeleted,
            cancellationToken: cancellationToken);
        var failure = ChildRoadmapSkipCodes.FamilyConfirmationRequired;
        if (grants.Count == 0)
        {
            return (null, failure);
        }

        var codes = await StageSkillCodesAsync(childId, position, stageNumber, cancellationToken);
        var reader = new ParentStoryPackageReader(_unitOfWork, _guard);
        foreach (var grant in grants.OrderByDescending(grant => grant.Id))
        {
            ParentStoryPackage package;
            try
            {
                package = (await reader.AuthorizeAsync(childId, grant.Id, cancellationToken)).Package;
            }
            catch (AppException)
            {
                continue;
            }

            var manifest = JsonSerializer.Deserialize<ParentPackageManifest>(package.ManifestJson, ParentPackageContext.Json);
            var listeningIds = (manifest?.ListeningIds ?? []).ToList();
            var age = child.Age;
            var interactions = listeningIds.Count == 0 || age == null ? [] : await _unitOfWork.Repository<ListeningInteraction>().FindAsync(
                x => listeningIds.Contains(x.Id) && x.TargetAge == age && x.StorySceneId != null
                     && x.Type != ListeningInteractionType.ReadAloud && !x.IsDeleted,
                cancellationToken: cancellationToken);
            var types = interactions.Select(x => x.Type).Distinct().OrderBy(type => (int)type).ToList();
            if (types.Count == 0)
            {
                failure = ChildRoadmapSkipCodes.FamilyStoryNoInteraction;
                continue;
            }

            if (codes.Count > 0)
            {
                var allowed = RoadmapSkillCatalog.TypesFor(codes);
                types = types.Where(allowed.Contains).ToList();
                if (types.Count == 0)
                {
                    failure = ChildRoadmapSkipCodes.FamilyStorySkillMismatch;
                    continue;
                }
            }

            return (new FamilyPin(grant.Id, types[0]), null);
        }

        return (null, failure);
    }

    /// <summary>Mã kỹ năng của chặng đang thêm vào (theo bộ mẫu của các truyện cùng chặng); chặng mới thì theo các bộ bé đang học.</summary>
    private async Task<List<string>> StageSkillCodesAsync(
        int childId, RoadmapInsertPosition position, int? stageNumber, CancellationToken cancellationToken)
    {
        var roadmapIds = new List<int>();
        if (position == RoadmapInsertPosition.Stage && stageNumber is int stage)
        {
            var items = await _unitOfWork.Repository<ChildRoadmapItem>().FindAsync(
                item => item.ChildProfileId == childId && item.Position == stage && item.EnrollmentId != null
                        && (item.Status == ChildRoadmapItemStatus.Waiting || item.Status == ChildRoadmapItemStatus.Open
                            || item.Status == ChildRoadmapItemStatus.Completed),
                cancellationToken: cancellationToken);
            var enrollmentIds = items.Select(item => item.EnrollmentId!.Value).Distinct().ToList();
            if (enrollmentIds.Count > 0)
            {
                roadmapIds = (await _unitOfWork.Repository<ChildRoadmapEnrollment>().FindAsync(
                    enrollment => enrollmentIds.Contains(enrollment.Id), cancellationToken: cancellationToken))
                    .Select(enrollment => enrollment.ReadingRoadmapId).Distinct().ToList();
            }
        }

        if (roadmapIds.Count == 0)
        {
            roadmapIds = (await _unitOfWork.Repository<ChildRoadmapEnrollment>().FindAsync(
                enrollment => enrollment.ChildProfileId == childId
                              && (enrollment.Status == ChildRoadmapEnrollmentStatus.NotStarted
                                  || enrollment.Status == ChildRoadmapEnrollmentStatus.InProgress),
                cancellationToken: cancellationToken))
                .Select(enrollment => enrollment.ReadingRoadmapId).Distinct().ToList();
        }

        if (roadmapIds.Count == 0)
        {
            return [];
        }

        return (await _unitOfWork.Repository<ReadingRoadmapSkill>().FindAsync(
                skill => roadmapIds.Contains(skill.ReadingRoadmapId) && !skill.IsDeleted,
                cancellationToken: cancellationToken))
            .Select(skill => skill.SkillCode).Distinct().ToList();
    }

    private Task<bool> CanAssignAsync(int childId, int actorUserId, CancellationToken cancellationToken) =>
        _guard.IsOwnerAsync(childId, actorUserId, cancellationToken);

    private async Task<bool> CanUseStoryAsync(
        int actorUserId, ChildProfile target, Story story, CancellationToken cancellationToken)
    {
        if (story.Scope != StoryScope.Parent)
        {
            return true;
        }

        if (!story.ChildProfileId.HasValue)
        {
            return false;
        }

        if (story.ChildProfileId.Value == target.Id)
        {
            return true;
        }

        return await _guard.IsOwnerAsync(story.ChildProfileId.Value, actorUserId, cancellationToken)
               && await _guard.IsOwnerAsync(target.Id, actorUserId, cancellationToken);
    }

    private async Task<List<string>> BuildWarningsAsync(
        ChildProfile target, Story story, CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        if (!StoryPlatform.Application.Features.RoadmapTemplates.RoadmapAge.Matches(story, target))
        {
            var storyAge = story.TargetAge.HasValue && target.Age.HasValue ? $"{story.TargetAge} tuổi" : $"nhóm {story.AgeBand} tuổi";
            warnings.Add($"Truyện dành cho {storyAge}, khác độ tuổi của bé. Đã giao theo lựa chọn của phụ huynh.");
        }
        if (story.Scope == StoryScope.Parent
            && story.ChildProfileId.HasValue
            && story.ChildProfileId.Value != target.Id
            && story.ReadingLevel.HasValue)
        {
            var targetId = target.Id;
            var learning = await _unitOfWork.Repository<LearningProfile>().FirstOrDefaultAsync(
                profile => profile.ChildProfileId == targetId && !profile.IsDeleted,
                cancellationToken: cancellationToken);
            if (learning != null && learning.ReadingLevel != story.ReadingLevel.Value)
            {
                warnings.Add("reading_level_differs");
            }
        }

        return warnings;
    }

    private async Task<ChildRoadmapDto> BuildRoadmapAsync(int childProfileId, CancellationToken cancellationToken)
    {
        var items = await _unitOfWork.Repository<ChildRoadmapItem>().FindAsync(
            item => item.ChildProfileId == childProfileId, cancellationToken: cancellationToken);
        var storyIds = items.Select(item => item.StoryId).Distinct().ToList();
        var stories = await _unitOfWork.Repository<Story>().FindAsync(
            story => storyIds.Contains(story.Id), cancellationToken: cancellationToken);
        var byId = stories.ToDictionary(story => story.Id);

        ChildRoadmapItemDto Map(ChildRoadmapItem item)
        {
            byId.TryGetValue(item.StoryId, out var story);
            return new ChildRoadmapItemDto
            {
                Id = item.Id,
                StoryId = item.StoryId,
                Title = story?.Title,
                Position = item.Position,
                Status = item.Status.ToString(),
                Source = item.Source.ToString(),
                SkipReason = item.SkipReason?.ToString(),
                Note = item.Note,
                ExpectedDays = item.ExpectedDays,
                ExpectedCompletionAt = item.ExpectedCompletionAt,
                OpenedAt = item.OpenedAt,
                CompletedAt = item.CompletedAt,
                AddedByUserId = item.AddedByUserId,
                IsStoryAvailable = story != null && !story.IsDeleted
                                   && story.Status != StoryStatus.Rejected && story.ArchivedAt == null
            };
        }

        DateTime EndedAt(ChildRoadmapItem item) =>
            item.CompletedAt ?? item.SkippedAt ?? item.RemovedAt ?? item.UpdatedAt ?? item.CreatedAt;

        var completed = items.Count(item => item.Status == ChildRoadmapItemStatus.Completed);
        var open = items.Where(item => item.Status == ChildRoadmapItemStatus.Open)
            .OrderBy(item => item.Id).ToList();
        var waiting = items.Where(item => item.Status == ChildRoadmapItemStatus.Waiting)
            .OrderBy(item => item.Position).ThenBy(item => item.Id).ToList();

        return new ChildRoadmapDto
        {
            ChildProfileId = childProfileId,
            OpenItems = open.Select(Map).ToList(),
            CurrentStage = open.Count > 0 ? open[0].Position : null,
            Waiting = waiting.Select(Map).ToList(),
            History = items
                .Where(item => item.Status is ChildRoadmapItemStatus.Completed or ChildRoadmapItemStatus.Skipped
                    or ChildRoadmapItemStatus.Removed)
                .OrderByDescending(EndedAt).ThenByDescending(item => item.Id)
                .Take(ChildRoadmapPolicy.HistoryLimit).Select(Map).ToList(),
            CompletedCount = completed,
            TotalCount = completed + waiting.Count + open.Count
        };
    }

    private static ChildAddResultDto Skipped(int childId, string code, int? itemId = null) => new()
    {
        ChildProfileId = childId,
        Outcome = "Skipped",
        SkipCode = code,
        Message = MessageFor(code),
        ItemId = itemId
    };

    private static string SkipCodeFor(ChildRoadmapSkipReason reason) => reason switch
    {
        ChildRoadmapSkipReason.BlockedTopic => ChildRoadmapSkipCodes.BlockedTopic,
        ChildRoadmapSkipReason.WrongAge => ChildRoadmapSkipCodes.WrongAge,
        ChildRoadmapSkipReason.TooLong => ChildRoadmapSkipCodes.TooLong,
        _ => ChildRoadmapSkipCodes.StoryUnavailable
    };

    private static string MessageFor(string code) => code switch
    {
        ChildRoadmapSkipCodes.NoPermission => "Bạn không có quyền giao truyện cho bé này.",
        ChildRoadmapSkipCodes.ProfileInactive => "Hồ sơ của bé đang không hoạt động.",
        ChildRoadmapSkipCodes.NoAccessToStory => "Bạn cần quyền duyệt truyện với cả hai bé để dùng truyện riêng của bé khác.",
        ChildRoadmapSkipCodes.BlockedTopic => "Truyện thuộc chủ đề đã bị chặn với bé này.",
        ChildRoadmapSkipCodes.WrongAge => "Truyện không đúng độ tuổi của bé này.",
        ChildRoadmapSkipCodes.TooLong => "Truyện dài hơn mức cho phép của bé này.",
        ChildRoadmapSkipCodes.StoryUnavailable => "Truyện hiện không còn đọc được.",
        ChildRoadmapSkipCodes.AlreadyInRoadmap => "Truyện đã có trong lộ trình của con.",
        ChildRoadmapSkipCodes.FamilyConfirmationRequired => "Truyện tự viết cần được xác nhận gia đình cho đúng bé này trước (bước Chuẩn bị và giao).",
        ChildRoadmapSkipCodes.FamilyStoryNoInteraction => "Truyện tự viết chưa có tương tác nào đúng tuổi của bé nên chưa thêm vào lộ trình.",
        ChildRoadmapSkipCodes.FamilyStorySkillMismatch => "Truyện tự viết không có tương tác thuộc kỹ năng của chặng này.",
        _ => "Không thêm được truyện cho bé này."
    };

    private static int? ValidateExpectedDays(int? days)
    {
        if (days.HasValue
            && (days.Value < ChildRoadmapPolicy.MinExpectedDays || days.Value > ChildRoadmapPolicy.MaxExpectedDays))
        {
            throw new BadRequestException(
                $"Số ngày mong đọc xong từ {ChildRoadmapPolicy.MinExpectedDays} đến {ChildRoadmapPolicy.MaxExpectedDays}.");
        }

        return days;
    }

    private static string? ValidateNote(string? note)
    {
        var trimmed = note?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        if (trimmed.Length > ChildRoadmapPolicy.MaxNoteLength)
        {
            throw new BadRequestException($"Lời nhắn tối đa {ChildRoadmapPolicy.MaxNoteLength} ký tự.");
        }

        return trimmed;
    }
}
