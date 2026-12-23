using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.AIStoryInput.Models;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Outline.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.GenerationFailures;

public interface IBlockedContentAttributor
{
    /// <summary>
    /// Nội dung AI viết bị chặn: quét riêng phần người dùng đã nhập (bước nội dung: phần dàn ý họ tự sửa) để biết lỗi do yêu cầu của họ hay do AI. Không bao giờ ném lỗi;
    /// không xác định được thì trả <see cref="GenerationFailureSource.Unknown"/>.
    /// </summary>
    Task<GenerationFailure> AttributeAsync(
        StoryGenerationJob job, string errorCode, IReadOnlyList<string> blockedCategories, CancellationToken cancellationToken);
}

public sealed class BlockedContentAttributor(
    IUnitOfWork unitOfWork,
    IGrayZoneEvaluator evaluator,
    ILogger<BlockedContentAttributor>? logger = null,
    TimeSpan? timeout = null) : IBlockedContentAttributor
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);
    private readonly ILogger _logger = logger ?? NullLogger<BlockedContentAttributor>.Instance;

    public async Task<GenerationFailure> AttributeAsync(
        StoryGenerationJob job, string errorCode, IReadOnlyList<string> blockedCategories, CancellationToken cancellationToken)
    {
        try
        {
            // Lần quét này là việc của nền tảng: ghi chi phí nhưng không trừ vào ngân sách của người dùng.
            using var usage = AiUsageContext.Begin(job.StoryId, job.Id, excludedFromBudget: true);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout ?? DefaultTimeout);
            // WaitAsync: provider không tôn trọng token huỷ thì vẫn không giữ job lại.
            var source = await ScanUserInputAsync(job, blockedCategories, limit.Token).WaitAsync(limit.Token);
            return new GenerationFailure(errorCode, source, blockedCategories);
        }
        catch (Exception exception)
        {
            // Thông điệp lỗi của provider có thể chứa nội dung truyện: chỉ log loại lỗi và id.
            _logger.LogWarning("Blocked content attribution failed JobId={JobId} StoryId={StoryId} ErrorCode={ErrorCode} ExceptionType={ExceptionType}",
                job.Id, job.StoryId, errorCode, exception.GetType().Name);
            return new GenerationFailure(errorCode, GenerationFailureSource.Unknown, blockedCategories);
        }
    }

    private async Task<GenerationFailureSource> ScanUserInputAsync(
        StoryGenerationJob job, IReadOnlyList<string> blockedCategories, CancellationToken cancellationToken)
    {
        var requests = unitOfWork.Repository<StoryGenerationRequest>();
        var request = job.GenerationRequestId is int requestId
            ? await requests.GetByIdAsync(requestId, cancellationToken)
            : await requests.FirstOrDefaultAsync(item => item.HandoffJobId == job.Id, cancellationToken: cancellationToken);
        if (string.IsNullOrWhiteSpace(request?.AcceptedInputJson) || string.IsNullOrWhiteSpace(request.ContextSnapshotJson))
            return GenerationFailureSource.Unknown;
        var input = JsonSerializer.Deserialize<AcceptedAIStoryInputSnapshot>(request.AcceptedInputJson, JsonOptions);
        var context = JsonSerializer.Deserialize<AIStoryInputContextSnapshot>(request.ContextSnapshotJson, JsonOptions);
        if (input is null || context is null) return GenerationFailureSource.Unknown;

        var parts = new List<ModerationText>();
        void Add(string name, string? text)
        {
            if (!string.IsNullOrWhiteSpace(text)) parts.Add(new ModerationText("section", name, text));
        }

        // Dàn ý người dùng tự sửa cũng là phần họ nhập; dàn ý AI viết thì không.
        var edited = (job.BaseStoryVersionId ?? job.StoryVersionId) is int versionId &&
            await unitOfWork.Repository<StoryVersion>().GetByIdAsync(versionId, cancellationToken) is
                { EditType: VersionEditType.HumanEdited } version ? version : null;
        StoryVersion? written = null;
        if (job.Operation == GenerationJobOperation.GenerateContent)
        {
            // Bước nội dung: yêu cầu gốc đã qua kiểm tra đầu vào và không sửa được nữa, nên chỉ quy lỗi cho phần dàn ý
            // người dùng đã đổi so với bản AI viết gần nhất.
            if (edited is null) return GenerationFailureSource.Unknown;
            written = (await unitOfWork.Repository<StoryVersion>().FindAsync(
                    item => item.StoryId == job.StoryId && item.VersionNo < edited.VersionNo && item.Content == null &&
                            item.EditType != VersionEditType.HumanEdited, cancellationToken: cancellationToken))
                .OrderByDescending(item => item.VersionNo).FirstOrDefault();
        }
        else
        {
            Add("topic", input.Topic);
            Add("lesson", input.Lesson);
            Add("setting", input.Setting);
            for (var index = 0; index < (input.Characters?.Count ?? 0); index++) Add($"character:{index}", input.Characters![index]);
        }

        if (edited is not null)
        {
            void AddEdited(string name, string? text, string? original)
            {
                if (written is null || !string.Equals(text?.Trim(), original?.Trim(), StringComparison.Ordinal)) Add(name, text);
            }

            AddEdited("title", edited.Title, written?.Title);
            AddEdited("opening", edited.OutlineOpening, written?.OutlineOpening);
            AddEdited("development", edited.OutlineDevelopment, written?.OutlineDevelopment);
            AddEdited("ending", edited.OutlineEnding, written?.OutlineEnding);
            AddEdited("lesson", edited.Lesson, written?.Lesson);
        }

        if (parts.Count == 0) return GenerationFailureSource.Unknown;

        var assessment = await evaluator.EvaluateAsync(
            new GrayZoneScan("phase2", context.AgeBand, context.Language, parts,
                OutlineService.PolicyTerms(context.BlockedCategoryTerms, context.BlockedCategoryCodes).ToArray())
            { ReadingLevel = context.ReadingLevel }, cancellationToken);
        return assessment.Zone switch
        {
            ModerationZone.Safe => GenerationFailureSource.System,
            ModerationZone.HardBlock when blockedCategories.Count == 0 ||
                assessment.Findings.Any(finding => blockedCategories.Contains(finding.Category, StringComparer.OrdinalIgnoreCase)) =>
                GenerationFailureSource.User,
            _ => GenerationFailureSource.Unknown
        };
    }
}
