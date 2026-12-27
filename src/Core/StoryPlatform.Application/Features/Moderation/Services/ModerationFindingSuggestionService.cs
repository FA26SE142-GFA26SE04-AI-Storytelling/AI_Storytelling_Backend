using System.Text.Json;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AIStoryInput.Guardrails;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.ContentGeneration.Services;
using StoryPlatform.Application.Features.CreatorAssistance;
using StoryPlatform.Application.Features.CreatorAuthoring;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.Moderation.Interfaces;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;
using StoryPlatform.Application.Features.SystemSettings.Services;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Contracts.AI.Responses;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation.Services;

/// <summary>
/// AI gợi ý sửa từng mục lỗi. Tạo gợi ý chỉ lưu một dòng; chỉ Apply (Creator bấm) mới ghi vào bản nháp.
/// Lượt chỉ được tính khi đã lưu dòng, và việc đếm + lưu nằm trong cùng transaction khóa theo truyện.
/// </summary>
public sealed class ModerationFindingSuggestionService(IUnitOfWork uow, IAIStoryGenerationClient ai, IAuditLogWriter audit,
    CreatorAuthoringOptions? authoring = null, TimeProvider? clock = null,
    ILogger<ModerationFindingSuggestionService>? logger = null, ISystemSettingsProvider? settings = null) : IModerationFindingSuggestionService
{
    private const int MaxExplanationLength = 500;
    /// <summary>Còn ít hơn chừng này thì không gọi AI viết lại lần hai.</summary>
    private const int MinRetryBudgetSeconds = 10;
    private const int MaxHeardTextLength = 3000;
    private const int MaxStoryTextLength = 12000;
    private readonly ISystemSettingsProvider _settings = settings ?? new SystemSettingsProvider(uow);
    private readonly CreatorAuthoringOptions _authoring = authoring ?? new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly RuleBasedInputGuardrail _noteGuardrail = new();
    private readonly FindingFragmentApplier _applier = new(uow, ai);

    public async Task<FindingSuggestionDto> CreateAsync(int userId, int storyId, int findingId, string? creatorNote = null, CancellationToken ct = default)
    {
        var story = await AuthorizeCreator(userId, storyId, ct);
        CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
        var finding = await LoadFindingAsync(storyId, findingId, ct);
        await EnsureInLatestRoundAsync(storyId, finding, ct);
        if (!FindingFragments.IsSupported(finding.PartType))
            throw new BadRequestException(AiFixErrors.PartNotSupported, AiFixErrors.PartNotSupported);
        var note = await CheckNoteAsync(creatorNote, ct);
        if (await CountAttemptsAsync(finding.Id, ct) >= await MaxAttemptsAsync(ct))
            throw AiFixErrors.Conflict(AiFixErrors.AttemptsExhausted);

        var draft = await RequireDraftAsync(storyId, finding, ct);
        if (story.IsPublished) throw AiFixErrors.Conflict(AiFixErrors.RevisionRequired);
        var originalJson = await _applier.ReadOriginalAsync(story, finding, ct);
        var target = await _applier.ResolveAsync(story, draft, finding, originalJson, ct);
        var rules = await RulesAsync(draft.Id, ct);
        var blocked = await LearningSafetyText.BlockedTermsAsync(uow, story, ct);

        // Hai lần gọi dùng chung một ngân sách thời gian nên Creator không phải chờ lâu hơn trước.
        var budget = await _settings.GetIntAsync(SystemSettingKeys.AiFixExecutionBudgetSeconds, ct);
        var started = _clock.GetTimestamp();
        var response = await RewriteAsync(story, draft, finding, originalJson, target, rules, note, budget, null, ct);
        if (!TryAccept(response, out var suggestedJson, out var rejection))
        {
            var remaining = budget - (int)_clock.GetElapsedTime(started).TotalSeconds;
            if (remaining >= MinRetryBudgetSeconds)
            {
                response = await RewriteAsync(story, draft, finding, originalJson, target, rules, note, remaining, rejection, ct);
                TryAccept(response, out suggestedJson, out _);
            }
        }
        // AI trả sai khuôn: lỗi phía AI, không lưu dòng nên không mất lượt.
        if (suggestedJson is null) throw new AssistanceException("AI_OUTPUT_INVALID", 502);

        bool TryAccept(RewriteFragmentResponse candidate, out string? accepted, out string? reason)
        {
            accepted = null;
            reason = null;
            try
            {
                var json = FindingFragments.Normalize(finding.PartType, originalJson, candidate.Replacement.GetRawText(), rules);
                if (LearningSafetyText.IsAllowed(FindingFragments.TextOf(json), blocked))
                    _applier.CheckInContext(story, target, json, blocked);
                accepted = json;
                return true;
            }
            catch (Exception ex) when (ex is FragmentInvalidException or InvalidOperationException)
            {
                reason = ex.Message;
                logger?.LogWarning("AI fix for finding {FindingId} ({PartType}) was rejected: {Reason}", finding.Id, finding.PartType, ex.Message);
                return false;
            }
        }

        var safe = await IsSafeAsync(story, draft, finding.PartType, suggestedJson, blocked, ct);
        var explanation = Truncate(response.Explanation);
        return await SaveAsync(userId, storyId, draft.Id, finding, originalJson,
            safe ? suggestedJson : null, safe ? explanation : null,
            safe ? FindingSuggestionStatus.Ready : FindingSuggestionStatus.SafetyRejected, ct);
    }

    public async Task<FindingSuggestionListDto> ListAsync(int userId, int storyId, int findingId, CancellationToken ct = default)
    {
        await AuthorizeCreator(userId, storyId, ct);
        var finding = await LoadFindingAsync(storyId, findingId, ct);
        var rows = await RowsAsync(finding.Id, ct);
        return new()
        {
            Items = rows.Select(ToDto).ToList(),
            AttemptsUsed = rows.Count,
            AttemptsMax = await MaxAttemptsAsync(ct),
            Interaction = await _applier.InteractionAsync(finding, ct)
        };
    }

    private Task<int> MaxAttemptsAsync(CancellationToken ct) =>
        _settings.GetIntAsync(SystemSettingKeys.AiFixMaxAttemptsPerFinding, ct);

    /// <summary>
    /// Ghi chú là chữ tự do gửi thẳng cho AI nên chặn thông tin liên hệ và câu đòi AI bỏ quy tắc. Không chặn theo từ cấm:
    /// Creator có thể viết "bỏ cảnh đánh nhau"; nội dung AI trả về vẫn qua kiểm tra an toàn như cũ.
    /// </summary>
    private async Task<string?> CheckNoteAsync(string? creatorNote, CancellationToken ct)
    {
        var note = creatorNote?.Trim();
        if (string.IsNullOrEmpty(note)) return null;
        if (note.Length > CreateFindingSuggestionRequest.MaxNoteLength)
            throw new BadRequestException($"Ghi chú cho AI tối đa {CreateFindingSuggestionRequest.MaxNoteLength} ký tự.");
        var check = await _noteGuardrail.CheckAsync(new(note, [], null, string.Empty, [], []), ct);
        return check.Decision == InputGuardrailDecision.Allow ? note
            : throw new BadRequestException("Ghi chú cho AI không được chứa email, số điện thoại hoặc yêu cầu bỏ qua quy tắc. Hãy chỉ mô tả bạn muốn sửa thế nào.");
    }

    // ---- AI ----

    private async Task<RewriteFragmentResponse> RewriteAsync(Story story, StoryVersion draft, ModerationReviewFinding finding,
        string originalJson, FragmentTarget target, FragmentRules rules, string? creatorNote, int budget, string? previousRejection, CancellationToken ct)
    {
        var (before, after) = target.PartType == PublicReviewRequirements.SceneTextPart
            ? FindingFragments.Surround(draft.Content ?? string.Empty, target.Start, target.FragmentText.Length)
            : (target.Listening is { } heard ? HeardText(draft.Content ?? string.Empty, heard.AnchorOffset) : string.Empty, string.Empty);
        using var original = JsonDocument.Parse(originalJson);
        var request = new RewriteFragmentRequest
        {
            RequestId = $"ai-fix-{finding.Id}-{Guid.NewGuid():N}",
            ExecutionBudgetSeconds = budget,
            PartType = finding.PartType,
            Original = original.RootElement.Clone(),
            Quote = finding.Quote,
            Instruction = finding.Note,
            CreatorNote = creatorNote,
            Severity = finding.Severity.ToString(),
            SafetyReasons = ModerationFindingService.ReadSafetyReasons(finding.SafetyReasonsJson),
            // Chỉ đoạn chữ của cảnh bị kiểm "phải giữ từ vựng" (FindingFragments.Scene).
            KeepTerms = target.PartType == PublicReviewRequirements.SceneTextPart
                ? rules.ProtectedTerms.Where(term => target.FragmentText.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray()
                : [],
            InteractionType = target.Listening?.Type.ToString(),
            InteractionOptions = target.Options.OrderBy(x => x.SortOrder)
                .Select(x => new RewriteFragmentOption(x.SortOrder, x.IsMatch, x.Role.ToString())).ToArray(),
            AvoidWords = target.Listening is null ? [] : ListeningInteractionRules.DefaultGradingWords,
            PreviousRejection = previousRejection,
            Context = new()
            {
                Title = draft.Title ?? string.Empty,
                Outline = string.Join("\n", new[] { draft.OutlineOpening, draft.OutlineDevelopment, draft.OutlineEnding }.Where(x => !string.IsNullOrWhiteSpace(x))),
                Before = before, After = after,
                // Mô tả và bài học phải đúng với truyện, nên AI cần đọc cả truyện.
                Story = finding.PartType == PublicReviewRequirements.MetadataPart ? Head(draft.Content ?? string.Empty, MaxStoryTextLength) : string.Empty
            },
            AgeBand = story.AgeBand, ReadingLevel = story.ReadingLevel?.ToString() ?? string.Empty,
            VocabularyLevel = story.VocabularyLevel ?? string.Empty, Language = story.Language
        };
        // Chờ lâu hơn ngân sách của AI một chút để AI tự báo hết giờ trước; quá nữa thì ta tự cắt.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(TimeSpan.FromSeconds(budget + 15));
        try { return await ai.RewriteFragmentAsync(request, linked.Token); }
        catch (Exception ex) when (IsAiFailure(ex, ct)) { throw new AssistanceException(AiFixErrors.Unavailable, 503); }
    }

    private static string Head(string text, int max) => text.Length <= max ? text : text[..max];

    /// <summary>Đoạn truyện trẻ đã nghe tới chỗ dừng (phần cuối nếu dài); không gửi phần sau để AI không lộ diễn biến.</summary>
    private static string HeardText(string content, int anchor)
    {
        var end = Math.Clamp(anchor, 0, content.Length);
        return content[Math.Max(0, end - MaxHeardTextLength)..end];
    }

    /// <summary>Kiểm tra an toàn riêng phần được viết lại: từ bị chặn của hệ thống rồi AI chấm điểm. AI không phản hồi → 503 (không mất lượt).</summary>
    private async Task<bool> IsSafeAsync(Story story, StoryVersion draft, string partType, string json, IReadOnlyList<string> blocked, CancellationToken ct)
    {
        var text = FindingFragments.TextOf(json);
        if (!LearningSafetyText.IsAllowed(text, blocked)) return false;
        var metadata = partType == PublicReviewRequirements.MetadataPart ? FindingFragments.Read<MetadataFragment>(json) : null;
        var title = metadata?.Title ?? draft.Title ?? story.Title ?? "Truyện";
        var lesson = metadata?.Lesson ?? draft.Lesson ?? string.Empty;
        try
        {
            var safety = await ai.EvaluateContentSafetyAsync(new EvaluateContentSafetyRequest
            {
                RequestId = $"ai-fix-safety-{story.Id}-{Guid.NewGuid():N}",
                AgeBand = story.AgeBand,
                Language = story.Language,
                BlockedTopics = blocked,
                RestrictedTopics = [],
                Story = new StoryContentDto { Title = title, Description = metadata?.Description, Lesson = lesson, LessonMessage = metadata?.LessonMessage, StorySections = [new StorySectionDto(1, string.Empty, text)] }
            }, ct);
            var score = (decimal)(safety.SafetyScore ?? (safety.IsAllowed ? 100d : 0d));
            return safety.IsAllowed && score >= _authoring.GenerationSafetyScoreThreshold;
        }
        catch (Exception ex) when (IsAiFailure(ex, ct)) { throw new AssistanceException(AiFixErrors.Unavailable, 503); }
    }

    private static bool IsAiFailure(Exception ex, CancellationToken caller) =>
        ex is AIServiceRequestException or HttpRequestException or TimeoutException or NotSupportedException or JsonException
        || ex is OperationCanceledException && !caller.IsCancellationRequested;

    // ---- Lưu ----

    private async Task<FindingSuggestionDto> SaveAsync(int userId, int storyId, int draftId, ModerationReviewFinding finding, string originalJson,
        string? suggestedJson, string? explanation, FindingSuggestionStatus status, CancellationToken ct)
    {
        var max = await MaxAttemptsAsync(ct);
        // Đếm lại trong khóa: hai lượt chạy song song không vượt quá số lượt tối đa (lượt thua bị bỏ, không lưu).
        var saved = await Locked<ModerationFindingSuggestion?>(storyId, async () =>
        {
            var story = await AuthorizeCreator(userId, storyId, ct);
            CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
            await EnsureInLatestRoundAsync(storyId, finding, ct);
            var current = await RequireDraftAsync(storyId, finding, ct);
            if (story.IsPublished || current.Id != draftId) throw AiFixErrors.Conflict(AiFixErrors.RevisionRequired);
            await _applier.ResolveAsync(story, current, finding, originalJson, ct);
            if (await CountAttemptsAsync(finding.Id, ct) >= max) return null;
            var row = new ModerationFindingSuggestion
            {
                FindingId = finding.Id, RequestedByUserId = userId, PartType = finding.PartType, PartId = finding.PartId,
                OriginalJson = originalJson, SuggestedJson = suggestedJson, Explanation = explanation, Status = status,
                CreatedAt = _clock.GetUtcNow().UtcDateTime
            };
            await uow.Repository<ModerationFindingSuggestion>().AddAsync(row, ct);
            if (status == FindingSuggestionStatus.Ready)
            {
                await uow.SaveChangesAsync(ct);
                await audit.LogAsync(userId, "ModerationFindingSuggestionCreated", nameof(ModerationFindingSuggestion), row.Id,
                    null, new { storyId, findingId = finding.Id, draftId, finding.PartType }, ct);
            }
            return row;
        }, ct);
        if (saved is null) throw AiFixErrors.Conflict(AiFixErrors.AttemptsExhausted);
        // Lượt bị chặn vì an toàn vẫn được lưu (và tính lượt) nhưng nội dung không bao giờ trả về.
        if (status == FindingSuggestionStatus.SafetyRejected) throw AiFixErrors.Conflict(AiFixErrors.SafetyRejected);
        return ToDto(saved);
    }

    // ---- Điều kiện ----

    /// <summary>Bản nháp = bản hiện hành, khác phiên bản Moderator đã xem, chưa gửi duyệt.</summary>
    private async Task<StoryVersion> RequireDraftAsync(int storyId, ModerationReviewFinding finding, CancellationToken ct)
    {
        var draft = await uow.Repository<StoryVersion>().FirstOrDefaultAsync(
            x => x.StoryId == storyId && x.IsCurrent && !x.IsDeleted, cancellationToken: ct);
        if (draft is null || draft.Id == finding.StoryVersionId
            || draft.Moderation.ReviewStatus != VersionReviewStatus.None || draft.Moderation.ReviewSubmittedAt != null
            || await uow.Repository<ModerationItem>().ExistsAsync(x => x.ItemType == ModerationItemType.PublicStoryReview
                && x.StoryVersionId == draft.Id && !x.IsDeleted, ct))
            throw AiFixErrors.Conflict(AiFixErrors.RevisionRequired);
        return draft;
    }

    private async Task<ModerationReviewFinding> LoadFindingAsync(int storyId, int findingId, CancellationToken ct) =>
        await uow.Repository<ModerationReviewFinding>().FirstOrDefaultAsync(
            x => x.Id == findingId && x.StoryId == storyId && !x.IsDeleted, cancellationToken: ct)
        ?? throw new NotFoundException("Finding", findingId);

    private async Task EnsureInLatestRoundAsync(int storyId, ModerationReviewFinding finding, CancellationToken ct)
    {
        var latest = await new ModerationFindingService(uow).ListLatestRoundAsync(storyId, ct);
        if (latest.All(x => x.Id != finding.Id))
            throw new ConflictException(ModerationFindingService.NotEditable, ModerationFindingService.NotEditable);
    }

    private Task<int> CountAttemptsAsync(int findingId, CancellationToken ct) =>
        uow.Repository<ModerationFindingSuggestion>().CountAsync(x => x.FindingId == findingId && !x.IsDeleted, ct);

    private async Task<List<ModerationFindingSuggestion>> RowsAsync(int findingId, CancellationToken ct) =>
        (await uow.Repository<ModerationFindingSuggestion>().FindAsync(x => x.FindingId == findingId && !x.IsDeleted, cancellationToken: ct))
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).ToList();

    private async Task<FragmentRules> RulesAsync(int draftId, CancellationToken ct) =>
        new((await uow.Repository<StoryVocabulary>().FindAsync(x => x.StoryVersionId == draftId && !x.IsDeleted, cancellationToken: ct))
            .Select(x => x.Term).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());

    private async Task<Story> AuthorizeCreator(int userId, int storyId, CancellationToken ct, bool tracked = false)
    {
        var user = await uow.Repository<UserAccount>().FirstOrDefaultAsync(x => x.Id == userId, cancellationToken: ct);
        if (user == null || user.IsDeleted || user.Role != UserRole.ContentCreator || user.Status != AccountStatus.Active || user.LockedUntil > DateTime.UtcNow)
            throw new ForbiddenException();
        // Tracked load: giữ AuthoringRevisionToken gốc làm giá trị concurrency khi Apply đổi token.
        var story = tracked
            ? await uow.Repository<Story>().GetByIdAsync(storyId, ct)
            : await uow.Repository<Story>().FirstOrDefaultAsync(x => x.Id == storyId, cancellationToken: ct);
        if (story == null || story.IsDeleted || story.WorkspaceRemovedAt != null || story.Scope != StoryScope.Creator || story.AuthorUserId != userId)
            throw new NotFoundException("Story", storyId);
        return story;
    }

    private async Task<T> Locked<T>(int storyId, Func<Task<T>> action, CancellationToken ct)
    {
        await uow.BeginTransactionAsync(ct);
        try
        {
            await uow.AcquireTransactionLockAsync(storyId, ct);
            var result = await action();
            await uow.SaveChangesAsync(ct);
            await uow.CommitTransactionAsync(ct);
            return result;
        }
        catch { await uow.RollbackTransactionAsync(CancellationToken.None); throw; }
    }

    private static string? Truncate(string? value)
    {
        var text = FindingFragments.Opt(value);
        return text is null || text.Length <= MaxExplanationLength ? text : text[..MaxExplanationLength];
    }

    private static FindingSuggestionDto ToDto(ModerationFindingSuggestion row) => new()
    {
        Id = row.Id, FindingId = row.FindingId, PartType = row.PartType, PartId = row.PartId, Status = row.Status,
        Original = ParseJson(row.OriginalJson),
        // Gợi ý bị chặn vì an toàn không bao giờ lộ nội dung, kể cả khi dữ liệu cũ còn lưu.
        Suggested = row.Status == FindingSuggestionStatus.SafetyRejected || row.SuggestedJson is null ? null : ParseJson(row.SuggestedJson),
        Explanation = row.Status == FindingSuggestionStatus.SafetyRejected ? null : row.Explanation, CreatedAt = row.CreatedAt, AppliedAt = row.AppliedAt
    };

    private static JsonElement ParseJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public async Task<FindingSuggestionDto> ApplyAsync(int userId, int storyId, int suggestionId, ApplyFindingSuggestionRequest? request, CancellationToken ct = default)
    {
        var story = await AuthorizeCreator(userId, storyId, ct);
        CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
        var (suggestion, finding) = await LoadSuggestionAsync(storyId, suggestionId, ct);
        if (suggestion.Status != FindingSuggestionStatus.Ready || suggestion.SuggestedJson is null)
            throw new ConflictException(ModerationFindingService.NotEditable, ModerationFindingService.NotEditable);
        await EnsureInLatestRoundAsync(storyId, finding, ct);

        var draft = await RequireDraftAsync(storyId, finding, ct);
        if (story.IsPublished) throw AiFixErrors.Conflict(AiFixErrors.RevisionRequired);
        var target = await _applier.ResolveAsync(story, draft, finding, suggestion.OriginalJson, ct);
        var rules = await RulesAsync(draft.Id, ct);
        var blocked = await LearningSafetyText.BlockedTermsAsync(uow, story, ct);

        var savedJson = FindingFragments.Canonical(finding.PartType, suggestion.SuggestedJson);
        var finalJson = savedJson;
        var edited = false;
        if (request?.EditedJson is { } editedJson && editedJson.ValueKind != JsonValueKind.Null)
        {
            if (editedJson.ValueKind != JsonValueKind.Object) throw new BadRequestException("Nội dung chỉnh sửa không hợp lệ.");
            try { finalJson = FindingFragments.Normalize(finding.PartType, suggestion.OriginalJson, editedJson.GetRawText(), rules); }
            catch (FragmentInvalidException ex) { throw new BadRequestException(ex.Message); }
            edited = finalJson != savedJson;
        }
        // Mọi lần ghi đều qua kiểm tra an toàn: từ bị chặn luôn chạy; AI chấm điểm lại khi Creator đã chỉnh tay
        // (bản AI gốc đã được chấm lúc tạo gợi ý).
        if (!LearningSafetyText.IsAllowed(FindingFragments.TextOf(finalJson), blocked))
            throw new BadRequestException("CONTENT_SAFETY_SCORE_NOT_MET");
        try { _applier.CheckInContext(story, target, finalJson, blocked); }
        catch (FragmentInvalidException ex) { throw new BadRequestException(ex.Message); }
        if (edited && !await IsSafeAsync(story, draft, finding.PartType, finalJson, blocked, ct))
            throw new BadRequestException("CONTENT_SAFETY_SCORE_NOT_MET");

        await Locked(storyId, async () =>
        {
            // Đọc lại mọi thứ trong khóa: bản nháp có thể đã đổi trong lúc chờ kiểm tra an toàn.
            story = await AuthorizeCreator(userId, storyId, ct, tracked: true);
            CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
            (suggestion, finding) = await LoadSuggestionAsync(storyId, suggestionId, ct);
            if (suggestion.Status != FindingSuggestionStatus.Ready || suggestion.SuggestedJson is null
                || FindingFragments.Canonical(finding.PartType, suggestion.SuggestedJson) != savedJson)
                throw new ConflictException(ModerationFindingService.NotEditable, ModerationFindingService.NotEditable);
            await EnsureInLatestRoundAsync(storyId, finding, ct);
            var lockedDraft = await RequireDraftAsync(storyId, finding, ct);
            if (lockedDraft.Id != draft.Id) throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
            await CreatorPublicationGuard.EnsureWritableAsync(uow, storyId, lockedDraft.Id, ct, contentMutation: true);
            var lockedTarget = await _applier.ResolveAsync(story, lockedDraft, finding, suggestion.OriginalJson, ct);
            var currentBlocked = await LearningSafetyText.BlockedTermsAsync(uow, story, ct);
            if (!LearningSafetyText.IsAllowed(FindingFragments.TextOf(finalJson), currentBlocked))
                throw new BadRequestException("CONTENT_SAFETY_SCORE_NOT_MET");
            try
            {
                var checkedJson = FindingFragments.Normalize(finding.PartType, suggestion.OriginalJson, finalJson, await RulesAsync(lockedDraft.Id, ct));
                if (checkedJson != finalJson) throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                _applier.CheckInContext(story, lockedTarget, finalJson, currentBlocked);
            }
            catch (FragmentInvalidException ex) { throw new BadRequestException(ex.Message); }
            await _applier.ApplyAsync(lockedTarget, story, finalJson, userId, ct);
            if (finding.PartType is PublicReviewRequirements.SceneTextPart or PublicReviewRequirements.MetadataPart)
            {
                // Đổi nội dung bản nháp: đổi token để các màn đang mở bản cũ phải tải lại (cùng cách CreateRevisionAsync).
                story.AuthoringRevisionToken = Guid.NewGuid().ToString("N");
                uow.Repository<Story>().Update(story);
            }
            suggestion.SuggestedJson = finalJson;
            suggestion.Status = FindingSuggestionStatus.Applied;
            suggestion.AppliedVersionId = lockedDraft.Id;
            suggestion.AppliedAt = _clock.GetUtcNow().UtcDateTime;
            uow.Repository<ModerationFindingSuggestion>().Update(suggestion);
            await audit.LogAsync(userId, "ModerationFindingSuggestionApplied", nameof(ModerationFindingSuggestion), suggestion.Id,
                null, new { storyId, findingId = finding.Id, appliedVersionId = lockedDraft.Id, edited }, ct);
            return true;
        }, ct);
        return ToDto(suggestion);
    }

    public async Task<FindingSuggestionDto> DiscardAsync(int userId, int storyId, int suggestionId, CancellationToken ct = default)
    {
        return await Locked(storyId, async () =>
        {
            var story = await AuthorizeCreator(userId, storyId, ct);
            CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
            var (suggestion, finding) = await LoadSuggestionAsync(storyId, suggestionId, ct);
            if (suggestion.Status == FindingSuggestionStatus.Discarded) return ToDto(suggestion);
            await EnsureInLatestRoundAsync(storyId, finding, ct);
            if (suggestion.Status != FindingSuggestionStatus.Ready)
                throw new ConflictException(ModerationFindingService.NotEditable, ModerationFindingService.NotEditable);
            suggestion.Status = FindingSuggestionStatus.Discarded;
            uow.Repository<ModerationFindingSuggestion>().Update(suggestion);
            return ToDto(suggestion);
        }, ct);
    }

    private async Task<(ModerationFindingSuggestion Suggestion, ModerationReviewFinding Finding)> LoadSuggestionAsync(int storyId, int suggestionId, CancellationToken ct)
    {
        var suggestion = await uow.Repository<ModerationFindingSuggestion>().FirstOrDefaultAsync(x => x.Id == suggestionId && !x.IsDeleted, cancellationToken: ct)
            ?? throw new NotFoundException("Finding", suggestionId);
        var finding = await LoadFindingAsync(storyId, suggestion.FindingId, ct); // NotFound khi mục lỗi thuộc truyện khác
        return (suggestion, finding);
    }
}
