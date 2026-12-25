using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.Stories.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation;

public enum FindingVerdictMode { Approve, RequestChanges, Reject }

/// <summary>Kết quả kiểm hợp lệ kết luận (chưa ghi gì): các mục lỗi vòng trước, kết luận đã chọn và mục kế thừa chưa lưu.</summary>
public sealed record FindingVerdictPlan(
    IReadOnlyList<ModerationReviewFinding> Previous,
    IReadOnlyDictionary<int, FindingVerdictDto> Verdicts,
    List<ModerationReviewFinding> Carried)
{
    public static FindingVerdictPlan Empty { get; } = new([], new Dictionary<int, FindingVerdictDto>(), []);
}

/// <summary>Mục lỗi theo vị trí: kiểm vị trí, chụp snapshot, lưu, kết luận khi duyệt lại và phản hồi của creator.</summary>
public sealed partial class ModerationFindingService(IUnitOfWork uow)
{
    public const string FindingsRequired = "FINDINGS_REQUIRED";
    public const string QuoteNotFound = "FINDING_QUOTE_NOT_FOUND";
    public const string VerdictsIncomplete = "FINDING_VERDICTS_INCOMPLETE";
    public const string ResponseTextRequired = "FINDING_RESPONSE_TEXT_REQUIRED";
    public const string MediaNotReady = "FINDING_MEDIA_NOT_READY";
    public const string NotEditable = "FINDING_NOT_EDITABLE";
    public const string Unanswered = "FINDINGS_UNANSWERED";
    private const string SafetyReasonRequired = "FINDING_SAFETY_REASON_REQUIRED";
    private const string SafetyReasonInvalid = "FINDING_SAFETY_REASON_INVALID";
    public const int MaxResponseTextLength = 1000;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        // Giữ nguyên tiếng Việt có dấu trong snapshot lưu DB (không escape \uXXXX).
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private sealed record VersionTargets(
        IReadOnlyList<StoryScene> Scenes,
        IReadOnlyList<MediaAsset> Assets,
        IReadOnlyList<QuizItem> Quizzes,
        IReadOnlyList<StoryVocabulary> Vocabulary,
        IReadOnlyList<ListeningInteraction> Listening,
        IReadOnlyList<ListeningInteractionOption> ListeningOptions);

    public async Task<FindingDraftSet> PrepareAsync(
        Story story, StoryVersion version, IReadOnlyList<ChangeRequestPartDto>? parts, bool required, CancellationToken ct = default)
    {
        var requested = parts ?? [];
        if (requested.Count == 0)
        {
            if (required) throw new BadRequestException(FindingsRequired, FindingsRequired);
            return new FindingDraftSet([], [], []);
        }
        if (requested.Count > PublicReviewRequirements.MaxChangeParts)
            throw new BadRequestException($"Tối đa {PublicReviewRequirements.MaxChangeParts} phần cần sửa trong một lần.");

        var targets = await LoadTargetsAsync(version.Id, ct);
        var normalized = new List<ChangeRequestPartDto>();
        var findings = new List<ModerationReviewFinding>();
        foreach (var raw in requested)
        {
            var part = Normalize(raw, targets);
            normalized.Add(part);
            findings.Add(new ModerationReviewFinding
            {
                StoryId = story.Id,
                StoryVersionId = version.Id,
                PartType = part.PartType,
                PartId = part.PartId,
                SceneIndex = ResolveSceneIndex(part, targets),
                Quote = part.Quote,
                Severity = Enum.Parse<FindingSeverity>(part.Severity!),
                SafetyReasonsJson = part.SafetyReasons is { Count: > 0 } ? JsonSerializer.Serialize(part.SafetyReasons) : null,
                Note = part.Note,
                TargetSnapshotJson = Snapshot(part, story, version, targets)
            });
        }

        return new FindingDraftSet(normalized, findings, StoryModerationParts.FromChangeParts(normalized));
    }

    public async Task SaveAsync(ModerationItem item, int actorUserId, IEnumerable<ModerationReviewFinding> findings, CancellationToken ct = default)
    {
        var repository = uow.Repository<ModerationReviewFinding>();
        foreach (var finding in findings)
        {
            finding.ModerationItemId = item.Id;
            finding.CreatedByUserId = actorUserId;
            await repository.AddAsync(finding, ct);
        }
    }

    public async Task<List<ModerationReviewFinding>> ListForItemAsync(int moderationItemId, CancellationToken ct = default) =>
        (await uow.Repository<ModerationReviewFinding>().FindAsync(x => x.ModerationItemId == moderationItemId && !x.IsDeleted, cancellationToken: ct))
            .OrderBy(x => x.Id).ToList();

    /// <summary>Quyết định mới nhất của truyện (duyệt công khai hoặc báo cáo nội dung) nếu nó là yêu cầu chỉnh sửa.</summary>
    public async Task<ModerationItem?> FindLatestChangesRequestedAsync(int storyId, CancellationToken ct = default)
    {
        var decided = await uow.Repository<ModerationItem>().FindAsync(
            x => x.StoryId == storyId && x.DecidedAt != null && !x.IsDeleted
                 && (x.ItemType == ModerationItemType.PublicStoryReview || x.ItemType == ModerationItemType.ContentReport),
            cancellationToken: ct);
        var latest = decided.Where(IsReviewDecision).OrderByDescending(x => x.DecidedAt).ThenByDescending(x => x.Id).FirstOrDefault();
        return latest?.Status == ModerationItemStatus.ChangesRequested ? latest : null;
    }

    /// <summary>
    /// Quyết định được tính là "lần trả về gần nhất" của truyện: duyệt công khai đã Approved/ChangesRequested/Rejected,
    /// hoặc báo cáo nội dung ChangesRequested. Báo cáo bị bỏ qua/gỡ và yêu cầu đã rút không được tính.
    /// Dùng chung với <c>PublicStorySubmissionService.FindReturnedItemAsync</c> để hai nơi không lệch nhau.
    /// </summary>
    public static bool IsReviewDecision(ModerationItem item) => item.ItemType switch
    {
        ModerationItemType.PublicStoryReview => item.Status is ModerationItemStatus.Approved
            or ModerationItemStatus.ChangesRequested or ModerationItemStatus.Rejected,
        ModerationItemType.ContentReport => item.Status == ModerationItemStatus.ChangesRequested,
        _ => false
    };

    public async Task<List<ModerationReviewFinding>> ListLatestRoundAsync(int storyId, CancellationToken ct = default) =>
        await FindLatestChangesRequestedAsync(storyId, ct) is { } latest ? await ListForItemAsync(latest.Id, ct) : [];

    public async Task EnsureLatestRoundAnsweredAsync(int storyId, CancellationToken ct = default)
    {
        if ((await ListLatestRoundAsync(storyId, ct)).Any(x => x.CreatorResponse == null))
            throw new ConflictException(Unanswered, Unanswered);
    }

    /// <summary>Kiểm hợp lệ và tính mục kế thừa; không thay đổi dữ liệu nào.</summary>
    public async Task<FindingVerdictPlan> PlanVerdictsAsync(
        ModerationItem current, StoryVersion currentVersion,
        IReadOnlyList<FindingVerdictDto>? verdicts, FindingVerdictMode mode, CancellationToken ct = default)
    {
        var previous = current.PreviousItemId is int previousId ? await ListForItemAsync(previousId, ct) : [];
        var given = verdicts ?? [];
        if (previous.Count == 0)
        {
            if (given.Count > 0) throw new BadRequestException(VerdictsIncomplete, VerdictsIncomplete);
            return FindingVerdictPlan.Empty;
        }

        var byId = given.GroupBy(x => x.FindingId).ToDictionary(g => g.Key, g => g.Last());
        if (byId.Count != given.Count || byId.Count != previous.Count || previous.Any(f => !byId.ContainsKey(f.Id)))
            throw new BadRequestException(VerdictsIncomplete, VerdictsIncomplete);
        if (byId.Values.Any(v => !Enum.IsDefined(v.Verdict)))
            throw new BadRequestException(VerdictsIncomplete, VerdictsIncomplete);
        if (mode == FindingVerdictMode.Approve && byId.Values.Any(v => v.Verdict != FindingVerdict.Passed))
            throw new BadRequestException(VerdictsIncomplete, VerdictsIncomplete);

        var carried = new List<ModerationReviewFinding>();
        if (mode == FindingVerdictMode.RequestChanges)
        {
            foreach (var finding in previous)
            {
                var verdict = byId[finding.Id];
                if (verdict.Verdict != FindingVerdict.NotPassed) continue;
                var note = string.IsNullOrWhiteSpace(verdict.NoteOverride) ? finding.Note : verdict.NoteOverride.Trim();
                if (note.Length > PublicReviewRequirements.MaxPartNoteLength)
                    throw new BadRequestException(
                        $"Mỗi phần cần sửa phải có ghi chú (tối đa {PublicReviewRequirements.MaxPartNoteLength} ký tự).");
                carried.Add(new ModerationReviewFinding
                {
                    StoryId = finding.StoryId,
                    StoryVersionId = currentVersion.Id,
                    PreviousFindingId = finding.Id,
                    PartType = finding.PartType,
                    PartId = null,
                    SceneIndex = finding.SceneIndex,
                    Quote = finding.Quote,
                    Severity = finding.Severity,
                    SafetyReasonsJson = finding.SafetyReasonsJson,
                    TargetSnapshotJson = finding.TargetSnapshotJson,
                    Note = note
                });
            }
        }
        return new FindingVerdictPlan(previous, byId, carried);
    }

    /// <summary>Ghi kết luận vào các mục lỗi vòng trước (chỉ gọi trong transaction của quyết định; không SaveChanges).</summary>
    public void ApplyVerdictPlan(FindingVerdictPlan plan, int actorUserId)
    {
        if (plan.Previous.Count == 0) return;
        var now = DateTime.UtcNow;
        var repository = uow.Repository<ModerationReviewFinding>();
        foreach (var finding in plan.Previous)
        {
            finding.Verdict = plan.Verdicts[finding.Id].Verdict;
            finding.VerdictByUserId = actorUserId;
            finding.VerdictAt = now;
            repository.Update(finding);
        }
    }

    /// <summary>
    /// Creator chọn "Đã sửa" hoặc "Giải trình" cho một mục lỗi của lần yêu cầu sửa mới nhất; sửa lại được tới khi gửi duyệt lại.
    /// Giải trình bắt buộc có nội dung. Không SaveChanges (gọi trong transaction của creator).
    /// </summary>
    public async Task<ModerationReviewFinding> RespondAsync(int storyId, int findingId, FindingResponseRequest request, CancellationToken ct = default)
    {
        var latest = await FindLatestChangesRequestedAsync(storyId, ct);
        var finding = latest == null ? null : (await ListForItemAsync(latest.Id, ct)).FirstOrDefault(x => x.Id == findingId);
        if (latest == null || finding == null
            || await uow.Repository<ModerationItem>().ExistsAsync(x => x.PreviousItemId == latest.Id && !x.IsDeleted && x.Status != ModerationItemStatus.Withdrawn, ct))
            throw new ConflictException(NotEditable, NotEditable);

        if (!Enum.IsDefined(request.Response))
            throw new BadRequestException("MODERATION_DECISION_INVALID");
        var text = request.Text?.Trim();
        if (string.IsNullOrEmpty(text)) text = null;
        if (request.Response == FindingCreatorResponse.Explained && text == null)
            throw new BadRequestException(ResponseTextRequired, ResponseTextRequired);
        if (text?.Length > MaxResponseTextLength)
            throw new BadRequestException($"Phản hồi tối đa {MaxResponseTextLength} ký tự.");

        // Tranh và giọng đọc chỉ sửa được ở bước media của bản sửa; chưa tới đó thì chỉ giải trình được.
        if (request.Response == FindingCreatorResponse.Fixed
            && finding.PartType is PublicReviewRequirements.SceneImagePart or PublicReviewRequirements.SceneAudioPart
            && !await RevisionAtMediaStepAsync(storyId, finding, ct))
            throw new BadRequestException(MediaNotReady, MediaNotReady);

        finding.CreatorResponse = request.Response;
        finding.CreatorResponseText = text;
        finding.RespondedAt = DateTime.UtcNow;
        uow.Repository<ModerationReviewFinding>().Update(finding);
        return finding;
    }

    private async Task<bool> RevisionAtMediaStepAsync(int storyId, ModerationReviewFinding finding, CancellationToken ct) =>
        await uow.Repository<Story>().ExistsAsync(
            x => x.Id == storyId && (x.Status == StoryStatus.MediaReview || x.Status == StoryStatus.Ready), ct)
        && await uow.Repository<StoryVersion>().ExistsAsync(
            x => x.StoryId == storyId && x.IsCurrent && !x.IsDeleted && x.Id != finding.StoryVersionId, ct);

    /// <summary>Đường dẫn media trong snapshot của mục lỗi scene_image / scene_audio (null với loại khác hoặc khi không có).</summary>
    public static string? MediaPathOf(ModerationReviewFinding finding)
    {
        if (finding.PartType is not (PublicReviewRequirements.SceneImagePart or PublicReviewRequirements.SceneAudioPart)
            || string.IsNullOrWhiteSpace(finding.TargetSnapshotJson)) return null;
        try
        {
            using var snapshot = JsonDocument.Parse(finding.TargetSnapshotJson);
            return snapshot.RootElement.ValueKind == JsonValueKind.Object
                   && snapshot.RootElement.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String
                ? url.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Tham chiếu ảnh bìa (scene:N#crop=...) trong snapshot của mục lỗi cover (null với loại khác hoặc khi không có).</summary>
    public static string? CoverRefOf(ModerationReviewFinding finding)
    {
        if (finding.PartType != PublicReviewRequirements.CoverPart || string.IsNullOrWhiteSpace(finding.TargetSnapshotJson)) return null;
        try
        {
            using var snapshot = JsonDocument.Parse(finding.TargetSnapshotJson);
            return snapshot.RootElement.ValueKind == JsonValueKind.Object
                   && snapshot.RootElement.TryGetProperty("coverImageUrl", out var url) && url.ValueKind == JsonValueKind.String
                ? url.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// <paramref name="mapMediaUrl"/> đổi đường dẫn media trong snapshot (scene_image / scene_audio) và <paramref name="mapCoverUrl"/>
    /// đổi tham chiếu bìa (cover) thành link xem được; bỏ trống thì giữ nguyên snapshot đã lưu.
    /// </summary>
    public static ModerationFindingDto ToDto(
        ModerationReviewFinding finding, Func<string?, string?>? mapMediaUrl = null, Func<string?, string?>? mapCoverUrl = null)
    {
        var json = string.IsNullOrWhiteSpace(finding.TargetSnapshotJson) ? "{}" : finding.TargetSnapshotJson;
        if (mapMediaUrl != null && MediaPathOf(finding) is { } path
            && System.Text.Json.Nodes.JsonNode.Parse(json) is System.Text.Json.Nodes.JsonObject node)
        {
            node["url"] = mapMediaUrl(path);
            json = node.ToJsonString(JsonOptions);
        }
        else if (mapCoverUrl != null && CoverRefOf(finding) is { } cover
            && System.Text.Json.Nodes.JsonNode.Parse(json) is System.Text.Json.Nodes.JsonObject coverNode)
        {
            coverNode["coverImageUrl"] = mapCoverUrl(cover);
            json = coverNode.ToJsonString(JsonOptions);
        }
        using var snapshot = JsonDocument.Parse(json);
        return new ModerationFindingDto
        {
            Id = finding.Id,
            StoryVersionId = finding.StoryVersionId,
            PartType = finding.PartType,
            PartId = finding.PartId,
            SceneIndex = finding.SceneIndex,
            Quote = finding.Quote,
            Severity = finding.Severity,
            SafetyReasons = ReadSafetyReasons(finding.SafetyReasonsJson),
            Snapshot = snapshot.RootElement.Clone(),
            Note = finding.Note,
            CreatorResponse = finding.CreatorResponse,
            CreatorResponseText = finding.CreatorResponseText,
            RespondedAt = finding.RespondedAt,
            Verdict = finding.Verdict,
            VerdictAt = finding.VerdictAt,
            PreviousFindingId = finding.PreviousFindingId
        };
    }

    /// <summary>
    /// Snapshot lưu đường dẫn kho media thô của ảnh/âm thanh và tham chiếu bìa <c>scene:N#crop=...</c>; người xem (creator,
    /// moderator) cần link xem được. Ảnh/âm thanh ký bằng kho media với thời hạn <paramref name="mediaLifetime"/>; link https
    /// ngoài kho (dữ liệu cũ) giữ nguyên, không ký được thì link là null. Bìa đổi bằng <paramref name="covers"/>.
    /// Thiếu kho media hoặc bộ giải mã bìa thì giữ nguyên snapshot đã lưu. Bản lưu trong DB không đổi.
    /// </summary>
    public static async Task<List<ModerationFindingDto>> ToViewerDtosAsync(
        IReadOnlyCollection<ModerationReviewFinding> findings, IMediaStorage? mediaStorage, TimeSpan mediaLifetime,
        ILogger? logger, IStoryCoverResolver? covers, CancellationToken ct = default)
    {
        Func<string?, string?>? mapMedia = null;
        if (mediaStorage is not null)
        {
            var paths = findings.Select(MediaPathOf).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            var signed = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var path in paths)
            {
                signed[path] = Uri.TryCreate(path, UriKind.Absolute, out var uri)
                    ? (uri.Scheme == Uri.UriSchemeHttps ? path : null)
                    : await mediaStorage.TryGetSignedUrlAsync(path, mediaLifetime, logger, ct);
            }
            mapMedia = path => path != null && signed.TryGetValue(path, out var url) ? url : null;
        }

        Func<string?, string?>? mapCover = null;
        if (covers is not null)
        {
            var refs = findings.Select(CoverRefOf).ToList();
            if (refs.Count > 0) mapCover = await covers.ResolveOriginalAsync(refs, ct);
        }

        return findings.Select(finding => ToDto(finding, mapMedia, mapCover)).ToList();
    }

    /// <summary>
    /// Mục tương tác nghe chụp trước khi snapshot có câu hỏi và lựa chọn: đọc bù từ phiên bản đã bị yêu cầu sửa
    /// (bản đó không đổi nữa). Chỉ bù vào dữ liệu trả về, không ghi lại DB.
    /// </summary>
    public async Task FillListeningContentAsync(IReadOnlyCollection<ModerationFindingDto> findings, CancellationToken ct = default)
    {
        var missing = findings.Where(x => x.PartType == PublicReviewRequirements.ListeningPart && x.PartId.HasValue
            && x.Snapshot.ValueKind == JsonValueKind.Object && !x.Snapshot.TryGetProperty("options", out _)).ToList();
        if (missing.Count == 0) return;
        var ids = missing.Select(x => x.PartId!.Value).Distinct().ToList();
        var rows = await uow.Repository<ListeningInteraction>().FindAsync(x => ids.Contains(x.Id), cancellationToken: ct);
        var options = await ListeningOptionsAsync(rows, ct);
        foreach (var finding in missing)
            if (rows.FirstOrDefault(x => x.Id == finding.PartId && x.StoryVersionId == finding.StoryVersionId) is { } row)
                finding.Snapshot = JsonSerializer.SerializeToElement(ListeningSnapshot(row, options, finding.SceneIndex), JsonOptions);
    }

    private async Task<IReadOnlyList<ListeningInteractionOption>> ListeningOptionsAsync(IReadOnlyList<ListeningInteraction> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var ids = rows.Select(x => x.Id).ToList();
        return await uow.Repository<ListeningInteractionOption>().FindAsync(
            x => ids.Contains(x.ListeningInteractionId) && !x.IsDeleted, cancellationToken: ct);
    }

    private async Task<VersionTargets> LoadTargetsAsync(int versionId, CancellationToken ct)
    {
        var scenes = await uow.Repository<StoryScene>().FindAsync(x => x.StoryVersionId == versionId, cancellationToken: ct);
        var assets = await uow.Repository<MediaAsset>().FindAsync(
            x => x.StoryVersionId == versionId && x.ParentStoryPackageId == null && x.IsCurrent && !x.IsDeleted && x.Status == MediaStatus.Ready,
            cancellationToken: ct);
        var quizzes = await uow.Repository<QuizItem>().FindAsync(x => x.StoryVersionId == versionId && !x.IsDeleted, cancellationToken: ct);
        var vocabulary = await uow.Repository<StoryVocabulary>().FindAsync(x => x.StoryVersionId == versionId && !x.IsDeleted, cancellationToken: ct);
        var listening = await uow.Repository<ListeningInteraction>().FindAsync(x => x.StoryVersionId == versionId && !x.IsDeleted, cancellationToken: ct);
        return new VersionTargets(scenes, assets, quizzes, vocabulary, listening, await ListeningOptionsAsync(listening, ct));
    }

    private static ChangeRequestPartDto Normalize(ChangeRequestPartDto part, VersionTargets targets)
    {
        var type = part.PartType?.Trim().ToLowerInvariant() ?? string.Empty;
        var note = part.Note?.Trim() ?? string.Empty;
        if (PublicReviewRequirements.UnsupportedChangeParts.Contains(type))
            throw new BadRequestException($"Loại phần \"{type}\" chưa được hỗ trợ.");
        if (note.Length == 0 || note.Length > PublicReviewRequirements.MaxPartNoteLength)
            throw new BadRequestException(
                $"Mỗi phần cần sửa phải có ghi chú (tối đa {PublicReviewRequirements.MaxPartNoteLength} ký tự).");

        var id = part.PartId;
        var positionIsValid = type switch
        {
            PublicReviewRequirements.SceneTextPart or PublicReviewRequirements.SceneImagePart or PublicReviewRequirements.SceneAudioPart =>
                id.HasValue && targets.Scenes.Any(scene => scene.Id == id.Value),
            PublicReviewRequirements.QuizPart => id.HasValue && targets.Quizzes.Any(quiz => quiz.Id == id.Value),
            PublicReviewRequirements.VocabularyPart => id.HasValue && targets.Vocabulary.Any(word => word.Id == id.Value),
            PublicReviewRequirements.ListeningPart => id.HasValue && targets.Listening.Any(x => x.Id == id.Value),
            PublicReviewRequirements.MetadataPart or PublicReviewRequirements.CoverPart => !id.HasValue,
            _ => throw new BadRequestException($"PartType \"{type}\" không hợp lệ.")
        };
        if (!positionIsValid)
            throw new BadRequestException($"Vị trí cần sửa không hợp lệ cho loại phần \"{type}\".");

        string? quote = null;
        if (type == PublicReviewRequirements.SceneTextPart && !string.IsNullOrWhiteSpace(part.Quote))
        {
            quote = CollapseWhitespace(part.Quote);
            if (quote.Length > PublicReviewRequirements.MaxQuoteLength)
                throw new BadRequestException($"Câu trích tối đa {PublicReviewRequirements.MaxQuoteLength} ký tự.");
            var sceneText = CollapseWhitespace(targets.Scenes.Single(scene => scene.Id == id!.Value).SceneText);
            if (!sceneText.Contains(quote, StringComparison.Ordinal))
                throw new BadRequestException(QuoteNotFound, QuoteNotFound);
        }

        var (severity, reasons) = NormalizeSeverity(part);
        return new ChangeRequestPartDto
        {
            PartType = type, PartId = id, Note = note, Quote = quote,
            Severity = severity.ToString(), SafetyReasons = reasons
        };
    }

    private static int? ResolveSceneIndex(ChangeRequestPartDto part, VersionTargets targets) => part.PartType switch
    {
        PublicReviewRequirements.SceneTextPart or PublicReviewRequirements.SceneImagePart or PublicReviewRequirements.SceneAudioPart =>
            targets.Scenes.Single(scene => scene.Id == part.PartId!.Value).SceneIndex,
        PublicReviewRequirements.ListeningPart =>
            targets.Listening.Single(x => x.Id == part.PartId!.Value).StorySceneId is int sceneId
                ? targets.Scenes.FirstOrDefault(scene => scene.Id == sceneId)?.SceneIndex
                : null,
        _ => null
    };

    private static string Snapshot(ChangeRequestPartDto part, Story story, StoryVersion version, VersionTargets targets)
    {
        object payload = part.PartType switch
        {
            PublicReviewRequirements.SceneTextPart => SceneSnapshot(part, targets, includeText: true),
            PublicReviewRequirements.SceneImagePart => MediaSnapshot(part, targets, MediaType.Illustration),
            PublicReviewRequirements.SceneAudioPart => MediaSnapshot(part, targets, MediaType.TtsAudio),
            PublicReviewRequirements.CoverPart => new { coverImageUrl = story.CoverImageUrl },
            PublicReviewRequirements.QuizPart => QuizSnapshot(targets.Quizzes.Single(x => x.Id == part.PartId!.Value)),
            PublicReviewRequirements.VocabularyPart => VocabularySnapshot(targets.Vocabulary.Single(x => x.Id == part.PartId!.Value)),
            PublicReviewRequirements.ListeningPart => ListeningSnapshot(
                targets.Listening.Single(x => x.Id == part.PartId!.Value), targets.ListeningOptions, ResolveSceneIndex(part, targets)),
            _ => new { title = version.Title, description = story.Description, lesson = version.Lesson, lessonMessage = version.LessonMessage }
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    private static object QuizSnapshot(QuizItem quiz) =>
        new { type = quiz.Type.ToString(), question = quiz.Question, choices = quiz.Choices, correctAnswer = quiz.CorrectAnswer };

    private static object VocabularySnapshot(StoryVocabulary word) =>
        new { term = word.Term, definition = word.Definition, sourceQuote = word.SourceQuote };

    private static object ListeningSnapshot(
        ListeningInteraction interaction, IReadOnlyList<ListeningInteractionOption> options, int? sceneIndex) => new
    {
        type = interaction.Type.ToString(), targetLabel = interaction.TargetLabel, sceneIndex,
        characterName = interaction.CharacterName, prompt = interaction.Prompt, sourceQuote = interaction.SourceQuote,
        hiddenWord = interaction.HiddenWord,
        options = options.Where(x => x.ListeningInteractionId == interaction.Id).OrderBy(x => x.SortOrder)
            .Select(x => new { text = x.Text, isMatch = x.IsMatch, role = x.Role.ToString(), correctOrder = x.CorrectOrder }).ToList()
    };

    private static object SceneSnapshot(ChangeRequestPartDto part, VersionTargets targets, bool includeText)
    {
        var scene = targets.Scenes.Single(x => x.Id == part.PartId!.Value);
        return new { sceneIndex = scene.SceneIndex, sceneText = includeText ? scene.SceneText : null, quote = part.Quote };
    }

    private static object MediaSnapshot(ChangeRequestPartDto part, VersionTargets targets, MediaType type)
    {
        var scene = targets.Scenes.Single(x => x.Id == part.PartId!.Value);
        var asset = targets.Assets.FirstOrDefault(x => x.StorySceneId == scene.Id && x.Type == type);
        return new { sceneIndex = scene.SceneIndex, mediaAssetId = asset?.Id, url = asset?.Url };
    }

    private static string CollapseWhitespace(string value) => WhitespaceRegex().Replace(value, " ").Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    private static (FindingSeverity Severity, List<string> Reasons) NormalizeSeverity(ChangeRequestPartDto part)
    {
        var raw = part.Severity?.Trim();
        var severity = FindingSeverity.Minor;
        if (!string.IsNullOrEmpty(raw)
            && (!Enum.TryParse(raw, ignoreCase: true, out severity) || !string.Equals(raw, severity.ToString(), StringComparison.OrdinalIgnoreCase)))
            throw new BadRequestException("MODERATION_DECISION_INVALID", "MODERATION_DECISION_INVALID");

        var reasons = (part.SafetyReasons ?? [])
            .Select(x => x?.Trim().ToLowerInvariant() ?? string.Empty)
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (severity == FindingSeverity.Safety)
        {
            if (reasons.Count == 0) throw new BadRequestException(SafetyReasonRequired, SafetyReasonRequired);
            if (reasons.Any(x => !StoryRejectionReasons.FindingSafetyCodes.Contains(x)))
                throw new BadRequestException(SafetyReasonInvalid, SafetyReasonInvalid);
        }
        else if (reasons.Count > 0)
        {
            throw new BadRequestException(SafetyReasonInvalid, SafetyReasonInvalid);
        }
        return (severity, reasons);
    }

    /// <summary>Đọc mảng mã lý do từ <c>SafetyReasonsJson</c>; null/rỗng/JSON hỏng → danh sách rỗng.</summary>
    public static IReadOnlyList<string> ReadSafetyReasons(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<string>>(json) ?? []; }
        catch (JsonException) { return []; }
    }
}
