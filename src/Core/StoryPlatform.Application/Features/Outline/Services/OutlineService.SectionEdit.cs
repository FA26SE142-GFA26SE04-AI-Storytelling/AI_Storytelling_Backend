using System.Text.Json;
using System.Text.Json.Nodes;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AIStoryInput.Guardrails;
using StoryPlatform.Application.Features.AIStoryInput.Models;
using StoryPlatform.Application.Features.CreatorAssistance;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Outline.DTOs;
using StoryPlatform.Application.Features.PlanBenefits.DTOs;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Contracts.AI.Responses;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Outline.Services;

/// <summary>Nhờ AI sửa từng phần dàn ý và lời dặn khi viết lại.</summary>
public sealed partial class OutlineService
{
    private const string RevisionInstructionKey = "revisionInstruction";
    private const string KeepTitleKey = "keepTitle";
    private const string CheckedPartsKey = "checkedParts";
    private const int MaxEarlierOutlines = 3;
    /// <summary>Lỗi kèm danh sách điểm AI chưa làm được, nên câu lỗi có thể trích truyện: chỉ hiện cho người dùng, không ghi vào log.</summary>
    public const string RequestNotMetCode = "OUTLINE_REQUEST_NOT_MET";

    public async Task<OutlineSectionProposalDto> EditSectionWithAiAsync(int userId, int storyId, int versionNo,
        EditOutlineSectionRequestDto input, CancellationToken cancellationToken = default)
    {
        ValidateObject(input);
        var instruction = await CheckInstructionAsync(input.Instruction, cancellationToken)
            ?? throw new BadRequestException("Hãy viết điều bạn muốn AI sửa.");
        var key = input.OperationKey.Trim();
        var story = await LoadAuthorizedStoryAsync(userId, storyId, cancellationToken);
        var current = await EnsureSectionEditableAsync(story, versionNo, cancellationToken);
        if (await FindSectionEditAsync(userId, storyId, key, cancellationToken) is { } saved)
            return ReadProposal(saved, await SectionEditUsageAsync(storyId, cancellationToken));
        EnsureSectionEditAvailable(await SectionEditUsageAsync(storyId, cancellationToken));
        // Chữ chưa lưu chưa qua bộ lọc của bước lưu: không gửi thông tin liên lạc cho AI. Chủ đề khác vẫn cho qua để người dùng nhờ AI bỏ đi.
        if (_guardrail.Validate(input.Title, input.Opening, input.Development, input.Ending, [], [], input.Lesson).ReasonCode == "OUTLINE_CONTAINS_PII")
            throw new BadRequestException("Dàn ý đang có email hoặc số điện thoại. Hãy xóa đi rồi nhờ AI sửa lại.", "OUTLINE_CONTAINS_PII");

        var accepted = JsonSerializer.Deserialize<AcceptedAIStoryInputSnapshot>(
                (await LoadAcceptedRequestAsync(storyId, cancellationToken)).AcceptedInputJson ?? string.Empty, JsonOptions)
            ?? throw new ConflictException("Story không có Accepted Input Snapshot hợp lệ.");
        var context = await LoadAcceptedContextAsync(storyId, cancellationToken);
        var blocked = PolicyTerms(context.BlockedCategoryTerms, context.BlockedCategoryCodes);
        var restricted = PolicyTerms(context.RestrictedCategoryTerms, context.RestrictedCategoryCodes);

        // Gọi AI ngoài transaction để không giữ khoá của truyện trong lúc chờ.
        EditOutlineSectionResponse result;
        try
        {
            // Tính bằng lượt riêng nên không trừ thêm ngân sách của lượt tạo truyện; chi phí vẫn được ghi.
            using (AiUsageContext.Begin(storyId, null, excludedFromBudget: true))
            {
                result = await _aiClient.EditOutlineSectionAsync(new EditOutlineSectionRequest
                {
                    RequestId = $"outline-section-{storyId}-{key}",
                    AgeBand = context.AgeBand,
                    ReadingLevel = context.ReadingLevel.ToString(),
                    VocabularyLevel = context.VocabularyLevel,
                    Language = context.Language,
                    Title = input.Title.Trim(),
                    Lesson = input.Lesson?.Trim() ?? current.Lesson,
                    Outline = new StoryOutlineDto(input.Opening.Trim(), input.Development.Trim(), input.Ending.Trim()),
                    Section = input.Section,
                    Instruction = instruction,
                    Characters = accepted.Characters ?? [],
                    Setting = accepted.Setting,
                    AvoidTopics = blocked.Concat(restricted).Distinct().ToArray()
                }, cancellationToken);
                if (!result.Fulfilled)
                    throw new ConflictException(NotMetMessage(result.Unmet), RequestNotMetCode);
                // Chỉ kiểm phần AI vừa viết; phần khác do người dùng viết sẽ được kiểm khi họ lưu.
                if (!_guardrail.Validate(result.Text, result.Text, result.Text, result.Text, blocked, restricted).IsAllowed ||
                    !await IsSafeForChildrenAsync(result.Text, input.Section, context, blocked, cancellationToken))
                    throw new AssistanceException("OUTLINE_AI_EDIT_UNSAFE");
            }
        }
        catch (Exception exception) when (IsAiUnavailable(exception, cancellationToken))
        {
            throw new AssistanceException("OUTLINE_AI_EDIT_UNAVAILABLE", 503);
        }

        return await InStoryTransactionAsync(storyId, async () =>
        {
            if (await FindSectionEditAsync(userId, storyId, key, cancellationToken) is { } raced)
                return ReadProposal(raced, await SectionEditUsageAsync(storyId, cancellationToken));
            // Đếm lại trong khoá: hai yêu cầu cùng lúc không vượt giới hạn.
            var usage = await SectionEditUsageAsync(storyId, cancellationToken);
            EnsureSectionEditAvailable(usage);
            var now = DateTime.UtcNow;
            var job = new StoryGenerationJob
            {
                StoryId = storyId,
                RequestedByUserId = userId,
                OperationKey = key,
                Operation = GenerationJobOperation.EditOutlineSection,
                Stage = JobStage.OutlineGenerated,
                Status = GenerationJobStatus.Completed,
                BaseStoryVersionId = current.Id,
                AttemptNo = 1,
                MaxAttempts = 1,
                StartedAt = now,
                CompletedAt = now,
                GenerationMetadataJson = JsonSerializer.Serialize(
                    new SectionEditRecord(input.Section, instruction, result.Text, result.Explanation, result.Notes), JsonOptions)
            };
            await _unitOfWork.Repository<StoryGenerationJob>().AddAsync(job, cancellationToken);
            return ReadProposal(job, usage with { Used = usage.Used + 1 });
        }, cancellationToken);
    }

    /// <summary>Cùng điều kiện với tự sửa dàn ý: đang chờ duyệt, đúng bản hiện tại, không có lượt AI nào đang viết lại.</summary>
    private async Task<StoryVersion> EnsureSectionEditableAsync(Story story, int versionNo, CancellationToken cancellationToken)
    {
        CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
        EnsureReviewState(story);
        var current = await LoadCurrentVersionAsync(story.Id, versionNo, cancellationToken);
        if (!await CanReopenApprovedOutlineAsync(story.Id, current, cancellationToken)) EnsureOutlineNotApproved(current);
        await EnsureNoActiveOutlineJobAsync(story.Id, cancellationToken);
        return current;
    }

    private async Task<RegenerationCounter> SectionEditUsageAsync(int storyId, CancellationToken cancellationToken) => new(
        await _unitOfWork.Repository<StoryGenerationJob>().CountAsync(
            job => job.StoryId == storyId && job.Operation == GenerationJobOperation.EditOutlineSection, cancellationToken),
        _systemSettings is null
            ? SystemSettingCatalog.Get(SystemSettingKeys.StoryOutlineSectionEditLimit).Default
            : await _systemSettings.GetIntAsync(SystemSettingKeys.StoryOutlineSectionEditLimit, cancellationToken));

    private static void EnsureSectionEditAvailable(RegenerationCounter usage)
    {
        if (usage.Remaining <= 0)
            throw new ConflictException($"{StoryRegenerationLimits.LimitReachedCode}: đã dùng hết {usage.Limit} lần nhờ AI sửa của truyện này. Bạn vẫn tự sửa được, không tốn lượt.");
    }

    private async Task<StoryGenerationJob?> FindSectionEditAsync(int userId, int storyId, string key, CancellationToken cancellationToken)
    {
        var job = await _unitOfWork.Repository<StoryGenerationJob>().FirstOrDefaultAsync(
            item => item.RequestedByUserId == userId && item.Operation == GenerationJobOperation.EditOutlineSection && item.OperationKey == key,
            cancellationToken: cancellationToken);
        return job is null || job.StoryId == storyId ? job : throw new ConflictException("Operation key đã được sử dụng cho Story khác.");
    }

    private static OutlineSectionProposalDto ReadProposal(StoryGenerationJob job, RegenerationCounter usage)
    {
        var saved = JsonSerializer.Deserialize<SectionEditRecord>(job.GenerationMetadataJson!, JsonOptions)!;
        return new()
        {
            Section = saved.Section, Text = saved.Text, Explanation = saved.Explanation, Notes = saved.Notes ?? [], Usage = RegenerationCounterDto.From(usage)
        };
    }

    /// <summary>
    /// Chỉ chặn thông tin liên lạc và yêu cầu bỏ quy tắc. Không so với chủ đề bị chặn, vì lời dặn hợp lệ có thể nhắc tới chúng
    /// ("bỏ cảnh đánh nhau"); chữ AI viết ra mới là thứ phải sạch.
    /// </summary>
    private async Task<string?> CheckInstructionAsync(string? value, CancellationToken cancellationToken)
    {
        var instruction = value?.Trim();
        if (string.IsNullOrEmpty(instruction)) return null;
        // An toàn trẻ em: không gửi lời dặn chưa qua bộ lọc đầu vào.
        if (_inputGuardrail is null) throw new ConflictException("INPUT_GUARDRAIL_UNAVAILABLE");
        var check = await _inputGuardrail.CheckAsync(new InputGuardrailRequest(instruction, [], null, string.Empty, [], []), cancellationToken);
        return check.Decision == InputGuardrailDecision.Allow ? instruction : throw new BadRequestException(
            "Lời dặn không được chứa email, số điện thoại hoặc yêu cầu bỏ qua quy tắc. Hãy chỉ mô tả bạn muốn đổi gì trong dàn ý.");
    }

    private async Task<bool> IsSafeForChildrenAsync(string text, string section, AIStoryInputContextSnapshot context,
        IReadOnlyList<string> blocked, CancellationToken cancellationToken)
    {
        if (_moderation?.IsConfigured != true) return true;
        var assessment = await _moderation.EvaluateAsync(new GrayZoneScan("phase2", context.AgeBand, context.Language,
            [new("section", section, text)], blocked.ToArray()) { ReadingLevel = context.ReadingLevel }, cancellationToken);
        return assessment.Zone == ModerationZone.Safe;
    }

    private static bool IsAiUnavailable(Exception exception, CancellationToken caller) =>
        exception is AIServiceRequestException or HttpRequestException or TimeoutException or NotSupportedException or JsonException or InvalidOperationException
        || exception is OperationCanceledException && !caller.IsCancellationRequested
        || exception is AppException && exception.Message.StartsWith("GRAY_ZONE_", StringComparison.Ordinal);

    private static string NotMetMessage(IReadOnlyList<string> unmet) =>
        "AI chưa làm đúng hết lời dặn nên dàn ý được giữ nguyên và không tính lượt." +
        (unmet.Count == 0 ? string.Empty : $" Chưa làm được: {string.Join("; ", unmet.Select(item => item.Trim().TrimEnd('.')))}.") +
        " Hãy viết lời dặn ngắn và rõ hơn, hoặc tự sửa trong ô.";

    /// <summary>Lựa chọn viết lại nằm trong metadata của job đang chờ, không cần thêm cột; giữ lại sau khi xong để xem lịch sử.</summary>
    private static string? WithRewriteOptions(string? metadataJson, RewriteOptions options)
    {
        if (options is { Instruction: null, KeepTitle: false }) return metadataJson;
        var node = metadataJson is null ? new JsonObject() : JsonNode.Parse(metadataJson)!.AsObject();
        if (options.Instruction is not null) node[RevisionInstructionKey] = options.Instruction;
        if (options.KeepTitle) node[KeepTitleKey] = true;
        return node.ToJsonString(JsonOptions);
    }

    private static string? WithCheckedParts(string? metadataJson, IReadOnlyList<string>? parts)
    {
        if (parts is not { Count: > 0 }) return metadataJson;
        var node = metadataJson is null ? new JsonObject() : JsonNode.Parse(metadataJson)!.AsObject();
        node[CheckedPartsKey] = new JsonArray(parts.Select(part => (JsonNode?)JsonValue.Create(part)).ToArray());
        return node.ToJsonString(JsonOptions);
    }

    /// <summary>Đọc từ job đã viết ra bản đang xem, nên bản người dùng sửa tay (không có job) tự nhiên không có kết quả soát.</summary>
    private static IReadOnlyList<string>? CheckedPartsOf(StoryGenerationJob? job)
    {
        if (string.IsNullOrWhiteSpace(job?.GenerationMetadataJson)) return null;
        try
        {
            return (JsonNode.Parse(job.GenerationMetadataJson) as JsonObject)?[CheckedPartsKey] is JsonArray { Count: > 0 } parts
                ? parts.Select(part => part!.GetValue<string>()).ToArray() : null;
        }
        catch (JsonException) { return null; }
    }

    private static RewriteOptions RewriteOptionsOf(StoryGenerationJob job)
    {
        var node = string.IsNullOrWhiteSpace(job.GenerationMetadataJson) ? null : JsonNode.Parse(job.GenerationMetadataJson) as JsonObject;
        return new(node?[RevisionInstructionKey]?.GetValue<string>(), node?[KeepTitleKey]?.GetValue<bool>() ?? false);
    }

    /// <summary>
    /// Bài học người dùng tự sửa gần nhất ở bước dàn ý; null khi chưa ai sửa. Không lấy câu AI diễn giải ở bản trước,
    /// vì câu đó gắn với tình tiết cũ.
    /// </summary>
    private static string? EditedLessonOf(IEnumerable<StoryVersion> versions)
    {
        string? edited = null, before = null;
        foreach (var version in versions.OrderBy(item => item.VersionNo))
        {
            var lesson = version.Lesson?.Trim();
            if (version.EditType == VersionEditType.HumanEdited && !string.IsNullOrEmpty(lesson) && lesson != before) edited = lesson;
            before = lesson;
        }
        return edited;
    }

    /// <summary>Các dàn ý AI đã viết trước bản đang có, mới nhất trước; bản người dùng sửa chỉ khác vài chữ nên không gửi.</summary>
    private static IReadOnlyList<StoryOutlineDto>? EarlierOutlinesOf(IEnumerable<StoryVersion> versions, StoryVersion current)
    {
        var earlier = versions.Where(item => item.VersionNo < current.VersionNo && item.EditType != VersionEditType.HumanEdited)
            .OrderByDescending(item => item.VersionNo).Take(MaxEarlierOutlines).Select(OutlineOf).ToArray();
        return earlier.Length == 0 ? null : earlier;
    }

    private static StoryOutlineDto OutlineOf(StoryVersion version) =>
        new(version.OutlineOpening ?? string.Empty, version.OutlineDevelopment ?? string.Empty, version.OutlineEnding ?? string.Empty);

    /// <summary>Tên còn nhắc nhân vật đã bỏ thì không dàn ý nào hợp được: báo ngay, không gọi AI.</summary>
    private static void EnsureTitleCanBeKept(string title, StoryGenerationRequest request)
    {
        var accepted = JsonSerializer.Deserialize<AcceptedAIStoryInputSnapshot>(request.AcceptedInputJson ?? string.Empty, JsonOptions);
        if (accepted?.ToStoryParameters().ExcludedCharacters.FirstOrDefault(name => AcceptedAIStoryInputSnapshot.ContainsName(title, name)) is { } removed)
            throw new ConflictException($"Tên truyện còn nhắc \"{removed}\", nhân vật bạn đã bỏ. Hãy đổi tên truyện hoặc bỏ chọn Giữ tên truyện rồi viết lại.");
    }

    private sealed record RewriteOptions(string? Instruction, bool KeepTitle);

    private sealed record SectionEditRecord(string Section, string Instruction, string Text, string Explanation, IReadOnlyList<string>? Notes);
}
