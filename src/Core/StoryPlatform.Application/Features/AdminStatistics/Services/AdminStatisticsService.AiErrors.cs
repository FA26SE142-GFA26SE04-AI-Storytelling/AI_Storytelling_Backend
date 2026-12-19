using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.Services;

/// <summary>
/// Tab "Lỗi AI". Đọc các bản ghi đang ở trạng thái lỗi, nên lỗi đã bị ghi đè khi thử lại thì không còn để đếm.
/// Không đọc tác vụ tranh, lô học liệu và gói truyện: khi chúng lỗi hẳn, mã lỗi đã được chép lên StoryGenerationJob.
/// </summary>
public partial class AdminStatisticsService
{
    private const int MaxAiErrorRows = 50;
    private const int MaxAiErrorCodes = 5;

    private static readonly (AiErrorStep Step, string Key, string Label)[] AiErrorSteps =
    [
        (AiErrorStep.Idea, "idea", "Ý tưởng"), (AiErrorStep.Outline, "outline", "Dàn ý"),
        (AiErrorStep.Content, "content", "Viết truyện"), (AiErrorStep.Learning, "learning", "Học liệu"),
        (AiErrorStep.Media, "media", "Tranh và giọng đọc"), (AiErrorStep.Assistance, "assistance", "Hỗ trợ viết"),
        (AiErrorStep.SafetyCheck, "safetyCheck", "Kiểm tra an toàn")
    ];

    private static readonly (GenerationFailureSource Source, string Key, string Label)[] AiErrorSources =
    [
        (GenerationFailureSource.System, "system", "Hệ thống"), (GenerationFailureSource.User, "user", "Người dùng"),
        (GenerationFailureSource.Unknown, "unknown", "Chưa rõ")
    ];

    private sealed record AiError(
        AiErrorStep Step, string Category, GenerationFailureSource Source, string Code, int StoryId, int? UserId, DateTime At);

    public async Task<AiErrorStatsTabDto> GetAiErrorsAsync(AiErrorStatsQuery query, CancellationToken cancellationToken = default)
    {
        if (query.From == default || query.To == default)
        {
            throw new BadRequestException("Vui lòng cung cấp ngày bắt đầu và ngày kết thúc.");
        }

        var window = StatBuckets.Resolve(query.From, query.To);
        var groupBy = StatBuckets.ResolveGroupBy(window, query.GroupBy);
        var previous = query.Compare ? StatBuckets.Previous(window) : null;
        var span = new StatWindow(previous?.From ?? window.From, window.ToExclusive);
        StatBuckets.Split(window, groupBy);

        var errors = (await LoadAiErrorsAsync(span, query.Scopes, cancellationToken))
            .Where(error => (query.Steps.Count == 0 || query.Steps.Contains(error.Step))
                && (query.Sources.Count == 0 || query.Sources.Contains(error.Source)))
            .ToList();

        var current = ValuesFor(window);
        var prior = previous is null ? null : ValuesFor(previous);
        var (series, previousSeries) = StatSeries.Build(window, previous, groupBy, bucket =>
        {
            var rows = InWindow(bucket);
            return new Dictionary<string, decimal> { ["totalErrors"] = rows.Count, ["affectedUsers"] = Users(rows) };
        });
        var windowErrors = InWindow(window);

        return new AiErrorStatsTabDto
        {
            Period = ToPeriod(window),
            PreviousPeriod = previous is null ? null : ToPeriod(previous),
            GroupBy = StatBuckets.ToApiString(groupBy),
            Summary = current.ToDictionary(metric => metric.Key, metric => StatBuckets.Metric(metric.Value, prior?[metric.Key])),
            Series = series,
            PreviousSeries = previousSeries,
            BySource = Rows(AiErrorSources.Select(source =>
                (source.Key, source.Label, (decimal)windowErrors.Count(error => error.Source == source.Source))).ToList()),
            ByStep = Rows(AiErrorSteps.Select(step =>
                (step.Key, step.Label, (decimal)windowErrors.Count(error => error.Step == step.Step))).ToList()),
            Rows = AiErrorRows(windowErrors)
        };

        List<AiError> InWindow(StatWindow period) => errors.Where(error => period.Contains(error.At)).ToList();

        Dictionary<string, decimal> ValuesFor(StatWindow period)
        {
            var rows = InWindow(period);
            return new Dictionary<string, decimal>
            {
                ["totalErrors"] = rows.Count,
                ["affectedUsers"] = Users(rows),
                ["affectedStories"] = Stories(rows),
                ["systemErrors"] = rows.Count(error => error.Source == GenerationFailureSource.System)
            };
        }
    }

    private static int Users(IEnumerable<AiError> errors) =>
        errors.Where(error => error.UserId != null).Select(error => error.UserId).Distinct().Count();

    private static int Stories(IEnumerable<AiError> errors) => errors.Select(error => error.StoryId).Distinct().Count();

    private static List<AiErrorRowDto> AiErrorRows(IEnumerable<AiError> errors) => errors
        .GroupBy(error => (error.Step, error.Category, error.Source))
        .Select(group => (group.Key, Errors: group.ToList(), Users: Users(group)))
        .OrderByDescending(group => group.Errors.Count)
        .ThenByDescending(group => group.Users)
        .ThenBy(group => Array.FindIndex(AiErrorSteps, step => step.Step == group.Key.Step))
        .ThenBy(group => Array.FindIndex(AiErrorCategory.All, category => category.Key == group.Key.Category))
        .ThenBy(group => Array.FindIndex(AiErrorSources, source => source.Source == group.Key.Source))
        .Take(MaxAiErrorRows)
        .Select(group =>
        {
            var step = AiErrorSteps.First(item => item.Step == group.Key.Step);
            return new AiErrorRowDto
            {
                Step = step.Key,
                StepLabel = step.Label,
                Category = group.Key.Category,
                CategoryLabel = AiErrorCategory.All.First(item => item.Key == group.Key.Category).Label,
                Source = AiErrorSources.First(item => item.Source == group.Key.Source).Key,
                Count = group.Errors.Count,
                Users = group.Users,
                Stories = Stories(group.Errors),
                LastAt = group.Errors.Max(error => error.At),
                Codes = group.Errors.GroupBy(error => error.Code)
                    .Select(codes => new AiErrorCodeDto { Code = codes.Key, Count = codes.Count() })
                    .OrderByDescending(code => code.Count).ThenBy(code => code.Code, StringComparer.Ordinal)
                    .Take(MaxAiErrorCodes).ToList()
            };
        }).ToList();

    private async Task<List<AiError>> LoadAiErrorsAsync(StatWindow span, List<StoryScope> scopes, CancellationToken ct)
    {
        var (from, to) = (span.From, span.ToExclusive);
        var requests = await _unitOfWork.Repository<StoryGenerationRequest>().FindAsync(
            request => (request.Status == GenerationInputStatus.InputBlocked || request.Status == GenerationInputStatus.InputCheckFailed)
                && (request.GuardrailCheckedAt ?? request.UpdatedAt ?? request.CreatedAt) >= from
                && (request.GuardrailCheckedAt ?? request.UpdatedAt ?? request.CreatedAt) < to,
            cancellationToken: ct);
        // Job của gói truyện không ghi CompletedAt khi lỗi nên phải lấy theo UpdatedAt.
        var jobs = await _unitOfWork.Repository<StoryGenerationJob>().FindAsync(
            job => job.Status == GenerationJobStatus.Failed
                && ((job.ParentStoryPackageId == null
                        && (job.CompletedAt ?? job.UpdatedAt ?? job.CreatedAt) >= from
                        && (job.CompletedAt ?? job.UpdatedAt ?? job.CreatedAt) < to)
                    || (job.ParentStoryPackageId != null
                        && (job.UpdatedAt ?? job.CreatedAt) >= from && (job.UpdatedAt ?? job.CreatedAt) < to)),
            cancellationToken: ct);
        var steps = await _unitOfWork.Repository<StoryAssistanceStep>().FindAsync(
            step => (step.Status == "Failed" || step.Status == "Interrupted")
                && (step.CompletedAt ?? step.UpdatedAt ?? step.CreatedAt) >= from
                && (step.CompletedAt ?? step.UpdatedAt ?? step.CreatedAt) < to,
            cancellationToken: ct);
        var expansions = await _unitOfWork.Repository<ParentOutlineExpansion>().FindAsync(
            row => row.Status == "Failed" && (row.UpdatedAt ?? row.CreatedAt) >= from && (row.UpdatedAt ?? row.CreatedAt) < to,
            cancellationToken: ct);

        var jobIds = jobs.Select(job => job.Id).ToList();
        var failedChildren = jobIds.Count == 0
            ? []
            : await _unitOfWork.Repository<StoryGenerationJob>().FindAsync(
                job => job.Status == GenerationJobStatus.Failed && job.ParentJobId != null && jobIds.Contains(job.ParentJobId.Value),
                cancellationToken: ct);
        // Job con đã lỗi thì chính nó là sự cố; tính thêm job cha là đếm hai lần.
        var explainedParents = failedChildren.Where(job => !AiErrorCategory.IsIgnored(job.ErrorCode))
            .Select(job => job.ParentJobId!.Value).ToHashSet();

        var taskIds = steps.Select(step => step.TaskId).Distinct().ToList();
        var tasks = taskIds.Count == 0
            ? new Dictionary<int, StoryAssistanceTask>()
            : (await _unitOfWork.Repository<StoryAssistanceTask>().FindAsync(task => taskIds.Contains(task.Id), cancellationToken: ct))
                .ToDictionary(task => task.Id);

        var storyIds = requests.Select(request => request.StoryId).Concat(jobs.Select(job => job.StoryId))
            .Concat(tasks.Values.Select(task => task.StoryId)).Concat(expansions.Select(row => row.StoryId)).Distinct().ToList();
        var stories = storyIds.Count == 0
            ? new Dictionary<int, Story>()
            : (await _unitOfWork.Repository<Story>().FindAsync(story => storyIds.Contains(story.Id), cancellationToken: ct))
                .ToDictionary(story => story.Id);

        var errors = new List<AiError>();
        foreach (var request in requests.Where(request => !AiErrorCategory.IsIgnored(request.ReasonCode)))
        {
            var blocked = request.Status == GenerationInputStatus.InputBlocked;
            errors.Add(new AiError(AiErrorStep.Idea,
                blocked ? AiErrorCategory.BlockedContent : AiErrorCategory.Of(request.ReasonCode),
                blocked ? GenerationFailureSource.User : GenerationFailureSource.System,
                AiErrorCategory.SafeCode(request.ReasonCode), request.StoryId, request.SubmittedByUserId,
                request.GuardrailCheckedAt ?? request.UpdatedAt ?? request.CreatedAt));
        }

        foreach (var job in jobs.Where(job => !AiErrorCategory.IsIgnored(job.ErrorCode) && !explainedParents.Contains(job.Id)))
        {
            var step = AiErrorStepOf(job.Operation);
            var category = AiErrorCategory.Of(job.ErrorCode);
            var source = job.FailureSource
                ?? (step is AiErrorStep.Outline or AiErrorStep.Content ? GenerationFailureSource.Unknown : AiErrorSourceOf(category));
            var at = job.ParentStoryPackageId == null ? job.CompletedAt ?? job.UpdatedAt ?? job.CreatedAt : job.UpdatedAt ?? job.CreatedAt;
            errors.Add(new AiError(step, category, source, AiErrorCategory.SafeCode(job.ErrorCode), job.StoryId,
                job.RequestedByUserId ?? stories.GetValueOrDefault(job.StoryId)?.AuthorUserId, at));
        }

        foreach (var step in steps)
        {
            if (tasks.TryGetValue(step.TaskId, out var task))
                AddAssistance(step.ErrorCode, task.StoryId, task.OwnerUserId, step.CompletedAt ?? step.UpdatedAt ?? step.CreatedAt);
        }

        foreach (var row in expansions)
            AddAssistance(row.ErrorCode, row.StoryId, row.OwnerUserId, row.UpdatedAt ?? row.CreatedAt);

        // Truyện không còn thì không biết phạm vi: chỉ tính khi không lọc phạm vi.
        return scopes.Count == 0
            ? errors
            : errors.Where(error => stories.TryGetValue(error.StoryId, out var story) && scopes.Contains(story.Scope)).ToList();

        void AddAssistance(string? code, int storyId, int userId, DateTime at)
        {
            if (AiErrorCategory.IsIgnored(code)) return;
            var category = AiErrorCategory.Of(code);
            errors.Add(new AiError(AiErrorStep.Assistance, category, AiErrorSourceOf(category), AiErrorCategory.SafeCode(code),
                storyId, userId, at));
        }
    }

    private static GenerationFailureSource AiErrorSourceOf(string category) => category switch
    {
        AiErrorCategory.BlockedContent => GenerationFailureSource.Unknown,
        AiErrorCategory.ContextChanged => GenerationFailureSource.User,
        _ => GenerationFailureSource.System
    };

    private static AiErrorStep AiErrorStepOf(GenerationJobOperation operation) => operation switch
    {
        GenerationJobOperation.GenerateOutline or GenerationJobOperation.RegenerateOutline => AiErrorStep.Outline,
        GenerationJobOperation.GenerateContent => AiErrorStep.Content,
        GenerationJobOperation.GenerateVocabulary or GenerationJobOperation.GenerateQuiz
            or GenerationJobOperation.GenerateListeningInteraction or GenerationJobOperation.GenerateDiscussion
            or GenerationJobOperation.BuildParentPackage => AiErrorStep.Learning,
        GenerationJobOperation.CheckParentPackage or GenerationJobOperation.GrayZoneCheck => AiErrorStep.SafetyCheck,
        _ => AiErrorStep.Media
    };
}
