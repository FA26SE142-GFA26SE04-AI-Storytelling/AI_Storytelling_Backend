using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.Services;

/// <summary>
/// Tab "Chi phí AI". Hai tập dữ liệu lọc theo kỳ khác nhau: lần gọi AI theo thời điểm ghi, lượt tạo truyện AI có ngân sách
/// theo thời điểm chốt (trừ hoặc trả). Token đã dùng của một lượt là tổng mọi lần gọi gắn với lượt đó, không lọc theo kỳ;
/// phần trăm ngân sách bỏ qua token của bước lỗi không do người dùng, như khi chặn thử lại.
/// </summary>
public partial class AdminStatisticsService
{
    private static readonly (string Key, string Label)[] AiOperations =
    [
        ("outline", "Dàn ý"), ("content", "Nội dung"), ("vocabulary", "Từ vựng"), ("quiz", "Câu hỏi"),
        ("listening", "Tương tác nghe"), ("grayZone", "Kiểm duyệt vùng xám"), ("assistance", "Hỗ trợ viết"), ("other", "Khác")
    ];

    /// <summary>Các lần Core gọi thẳng Google khi làm media; chỉ có trong số tiền, không có trong số token.</summary>
    private static readonly (string Key, string Label)[] AiMediaCostOperations =
    [
        (AiMediaOperations.Image, "Tạo ảnh"), (AiMediaOperations.ImageReview, "Kiểm tra ảnh"), (AiMediaOperations.Speech, "Giọng đọc"),
        (AiMediaOperations.WordTiming, "Căn chữ theo giọng đọc"), (AiMediaOperations.MediaPlanning, "Chuẩn bị ảnh và giọng đọc"),
        (AiMediaOperations.Storytelling, "Soạn hỏi đáp cùng bé")
    ];

    private static readonly (string Key, string Label)[] BudgetUsageBands =
    [
        ("lt10", "Dưới 10%"), ("10to30", "10% đến dưới 30%"), ("30to50", "30% đến dưới 50%"),
        ("50to100", "50% đến dưới 100%"), ("exhausted", "Hết ngân sách")
    ];

    /// <summary>Nhóm việc của một endpoint AI API, theo đường dẫn khớp đúng hoặc là cha của đường dẫn.</summary>
    public static string AiOperationOf(string endpoint)
    {
        var path = endpoint.Trim('/').ToLowerInvariant();
        bool Under(string prefix) => path == prefix || path.StartsWith(prefix + "/", StringComparison.Ordinal);

        // Hỗ trợ viết ngoài job tạo truyện; xét trước để "outline-expansion" không lẫn với dàn ý.
        if (Under("api/ai/creator-assistance") || Under("api/ai/outline-expansion") || Under("api/ai/story-content/suggest-elements"))
            return "assistance";
        if (Under("api/ai/outline")) return "outline";
        if (Under("api/ai/story-content/content") || Under("api/ai/story") || Under("api/ai/refine") || Under("api/ai/evaluate"))
            return "content";
        if (Under("api/ai/story-content/vocabulary")) return "vocabulary";
        if (Under("api/ai/story-content/quiz")) return "quiz";
        if (Under("api/ai/story-content/listening")) return "listening";
        if (Under("api/ai/moderation/gray-zone")) return "grayZone";
        return "other";
    }

    public async Task<AiCostStatsTabDto> GetAiCostAsync(AiCostStatsQuery query, CancellationToken cancellationToken = default)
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

        var calls = await _unitOfWork.Repository<StoryAiTokenUsage>().FindAsync(
            row => row.CreatedAt >= span.From && row.CreatedAt < span.ToExclusive, cancellationToken: cancellationToken);
        var mediaCalls = await _unitOfWork.Repository<AiMediaUsage>().FindAsync(
            row => row.CreatedAt >= span.From && row.CreatedAt < span.ToExclusive, cancellationToken: cancellationToken);
        var settled = await _unitOfWork.Repository<CreditUsage>().FindAsync(
            usage => usage.Reason == CreditUsageReason.StoryRequest && usage.TokenBudget != null
                && ((usage.ConsumedAt >= span.From && usage.ConsumedAt < span.ToExclusive)
                    || (usage.RefundedAt >= span.From && usage.RefundedAt < span.ToExclusive)),
            cancellationToken: cancellationToken);

        // Truyện hoàn thành: token tính trên mọi dòng của truyện (mọi lượt, kể cả học liệu sinh sau khi chốt lượt
        // và lần gọi lỗi), vì đó là chi phí thật của truyện. Ngân sách lượt vẫn chỉ tính dòng gắn lượt (callsByUsage).
        // Truyện đã xóa hẳn: lượt và dòng token còn lại với StoryId = null. Lượt đó chỉ được đếm theo cách chốt,
        // không đưa vào các số liệu theo truyện; dòng token vẫn tính vào tổng token và chi phí.
        var completedStoryIds = settled.Where(usage => usage.Settlement == CreditSettlement.Completed && usage.StoryId != null)
            .Select(usage => usage.StoryId!.Value).Distinct().ToList();
        var storyCalls = completedStoryIds.Count == 0
            ? []
            : await _unitOfWork.Repository<StoryAiTokenUsage>().FindAsync(
                row => row.StoryId != null && completedStoryIds.Contains(row.StoryId.Value),
                cancellationToken: cancellationToken);
        var callsByStory = storyCalls.GroupBy(row => row.StoryId!.Value).ToDictionary(group => group.Key, group => group.ToList());
        var storyMedia = completedStoryIds.Count == 0
            ? []
            : await _unitOfWork.Repository<AiMediaUsage>().FindAsync(
                row => row.StoryId != null && completedStoryIds.Contains(row.StoryId.Value),
                cancellationToken: cancellationToken);
        var mediaByStory = storyMedia.GroupBy(row => row.StoryId!.Value).ToDictionary(group => group.Key, group => group.ToList());
        var usageIds = settled.Select(usage => usage.Id).ToList();
        var usageCalls = usageIds.Count == 0
            ? []
            : await _unitOfWork.Repository<StoryAiTokenUsage>().FindAsync(
                row => row.CreditUsageId != null && usageIds.Contains(row.CreditUsageId.Value),
                cancellationToken: cancellationToken);
        var callsByUsage = usageCalls.GroupBy(row => row.CreditUsageId!.Value).ToDictionary(group => group.Key, group => group.ToList());

        var failedJobs = await _unitOfWork.Repository<StoryGenerationJob>().FindAsync(
            job => job.Status == GenerationJobStatus.Failed
                && (job.Operation == GenerationJobOperation.GenerateOutline
                    || job.Operation == GenerationJobOperation.RegenerateOutline
                    || job.Operation == GenerationJobOperation.GenerateContent)
                && job.CompletedAt >= window.From && job.CompletedAt < window.ToExclusive,
            cancellationToken: cancellationToken);

        var storyIds = calls.Where(row => row.StoryId != null).Select(row => row.StoryId!.Value).Concat(settled.Where(usage => usage.StoryId != null).Select(usage => usage.StoryId!.Value))
            .Concat(failedJobs.Select(job => job.StoryId))
            .Concat(mediaCalls.Where(row => row.StoryId != null).Select(row => row.StoryId!.Value)).Distinct().ToList();
        var stories = storyIds.Count == 0
            ? []
            : await _unitOfWork.Repository<Story>().FindAsync(story => storyIds.Contains(story.Id), cancellationToken: cancellationToken);
        var scopeByStory = stories.ToDictionary(story => story.Id, story => story.Scope);
        var scopes = query.Scopes;
        // Dòng/lượt không gắn truyện (lời gọi ngoài truyện, truyện đã xoá) không biết phạm vi: chỉ tính khi không lọc phạm vi.
        bool InScope(int? storyId) => scopes.Count == 0
            || (storyId is { } id && scopeByStory.TryGetValue(id, out var scope) && scopes.Contains(scope));

        var scopedCalls = calls.Where(row => InScope(row.StoryId)).ToList();
        var scopedMedia = mediaCalls.Where(row => InScope(row.StoryId)).ToList();
        var scopedSettled = settled.Where(usage => InScope(usage.StoryId)).ToList();
        var payments = await _unitOfWork.Repository<PaymentTransaction>().FindAsync(
            payment => payment.Status == PaymentStatus.Paid && payment.PaidAt >= span.From && payment.PaidAt < span.ToExclusive,
            cancellationToken: cancellationToken);

        long Tokens(StoryAiTokenUsage row) => (long)row.InputTokens + row.OutputTokens;
        long UsedTokens(int usageId) => callsByUsage.TryGetValue(usageId, out var rows)
            ? rows.Where(row => !row.ExcludedFromBudget).Sum(Tokens) : 0;
        bool Failed(StoryAiTokenUsage row) => row.HttpStatus is < 200 or > 299;
        DateTime SettledAt(CreditUsage usage) => usage.ConsumedAt ?? usage.RefundedAt!.Value;

        decimal CostIn(StatWindow period) =>
            scopedCalls.Where(row => period.Contains(row.CreatedAt)).Sum(row => row.CostVnd ?? 0m)
            + scopedMedia.Where(row => period.Contains(row.CreatedAt)).Sum(row => row.CostVnd ?? 0m);

        Dictionary<string, decimal> SeriesFor(StatWindow period)
        {
            var rows = scopedCalls.Where(row => period.Contains(row.CreatedAt)).ToList();
            return new()
            {
                ["tokens"] = rows.Sum(Tokens),
                ["failedTokens"] = rows.Where(Failed).Sum(Tokens),
                ["costVnd"] = Money(CostIn(period))
            };
        }

        Dictionary<string, decimal> ValuesFor(StatWindow period)
        {
            var rows = scopedCalls.Where(row => period.Contains(row.CreatedAt)).ToList();
            var total = rows.Sum(Tokens);
            var cost = CostIn(period);
            var usages = scopedSettled.Where(usage => period.Contains(SettledAt(usage))).ToList();
            var measurable = usages.Where(usage => usage.StoryId != null).ToList();
            var completed = measurable.Where(usage => usage.Settlement == CreditSettlement.Completed)
                .Select(usage => usage.StoryId!.Value).Distinct()
                .Select(storyId => callsByStory.TryGetValue(storyId, out var list) ? list : [])
                .ToList();
            var storyTokens = completed.Select(list => list.Sum(Tokens)).OrderBy(tokens => tokens).ToList();
            var costedStories = completed.Where(list => list.All(row => row.CostVnd != null)).ToList();
            var revenue = TotalAmount(PaidInWindow(payments, period));

            return new()
            {
                ["totalTokens"] = total,
                ["failedTokenShare"] = Share(rows.Where(Failed).Sum(Tokens), total),
                ["totalCostVnd"] = Money(cost),
                ["uncostedTokenShare"] = Share(rows.Where(row => row.CostVnd == null).Sum(Tokens), total),
                ["costToRevenueRate"] = revenue == 0 ? 0m : Math.Round(cost / revenue, 4, MidpointRounding.AwayFromZero),
                ["completedStories"] = completed.Count,
                ["costPerCompletedStoryVnd"] = costedStories.Count == 0
                    ? 0m
                    : Money(costedStories.Sum(list => list.Sum(row => row.CostVnd!.Value)) / costedStories.Count),
                ["medianTokensPerStory"] = NearestRank(storyTokens, 0.5m),
                ["p90TokensPerStory"] = NearestRank(storyTokens, 0.9m),
                ["budgetExhausted"] = measurable.Count(usage => UsedTokens(usage.Id) >= usage.TokenBudget!.Value),
                ["toppedUp"] = usages.Count(usage => usage.Settlement == CreditSettlement.ToppedUp),
                ["abandonedCharged"] = usages.Count(usage => usage.Settlement == CreditSettlement.AbandonedCharged),
                ["abandonedRefunded"] = usages.Count(usage => usage.Settlement == CreditSettlement.Refunded)
            };
        }

        // Chi phí trọn vẹn của truyện hoàn thành trong kỳ, cộng mọi lần gọi của truyện. Chỉ tính truyện đủ số liệu: có cả ảnh lẫn
        // giọng đọc được ghi và mọi dòng đều có giá; nếu không, truyện tạo trước khi ghi chi phí media sẽ kéo trung bình xuống.
        Dictionary<string, decimal> StoryCostFor(StatWindow period)
        {
            var stories = scopedSettled
                .Where(usage => usage.StoryId != null && usage.Settlement == CreditSettlement.Completed && period.Contains(SettledAt(usage)))
                .Select(usage => usage.StoryId!.Value).Distinct()
                .Select(storyId => (Text: callsByStory.GetValueOrDefault(storyId) ?? [], Media: mediaByStory.GetValueOrDefault(storyId) ?? []))
                .Where(story => story.Media.Any(row => row.Operation == AiMediaOperations.Image)
                    && story.Media.Any(row => row.Operation == AiMediaOperations.Speech)
                    && story.Text.All(row => row.CostVnd != null) && story.Media.All(row => row.CostVnd != null))
                .Select(story =>
                {
                    decimal MediaCost(params string[] operations) =>
                        story.Media.Where(row => operations.Contains(row.Operation)).Sum(row => row.CostVnd!.Value);
                    return (Text: story.Text.Sum(row => row.CostVnd!.Value),
                        Image: MediaCost(AiMediaOperations.Image, AiMediaOperations.ImageReview),
                        Speech: MediaCost(AiMediaOperations.Speech, AiMediaOperations.WordTiming),
                        Other: MediaCost(AiMediaOperations.MediaPlanning, AiMediaOperations.Storytelling));
                }).ToList();
            decimal Average(Func<(decimal Text, decimal Image, decimal Speech, decimal Other), decimal> part) =>
                stories.Count == 0 ? 0m : Money(stories.Sum(part) / stories.Count);

            return new()
            {
                ["costedStories"] = stories.Count,
                ["fullCostPerStoryVnd"] = Average(story => story.Text + story.Image + story.Speech + story.Other),
                ["textCostPerStoryVnd"] = Average(story => story.Text),
                ["imageCostPerStoryVnd"] = Average(story => story.Image),
                ["speechCostPerStoryVnd"] = Average(story => story.Speech),
                ["otherMediaCostPerStoryVnd"] = Average(story => story.Other),
                ["maxCostPerStoryVnd"] = stories.Count == 0 ? 0m : Money(stories.Max(story => story.Text + story.Image + story.Speech + story.Other)),
                ["uncostedMediaCalls"] = scopedMedia.Count(row => period.Contains(row.CreatedAt) && row.CostVnd == null)
            };
        }

        Dictionary<string, StatMetricDto> Metrics(Func<StatWindow, Dictionary<string, decimal>> values)
        {
            var current = values(window);
            var prior = previous is null ? null : values(previous);
            return current.ToDictionary(metric => metric.Key, metric => StatBuckets.Metric(metric.Value, prior?[metric.Key]));
        }

        var (series, previousSeries) = StatSeries.Build(window, previous, groupBy, SeriesFor);
        var windowCalls = scopedCalls.Where(row => window.Contains(row.CreatedAt)).ToList();
        var windowMedia = scopedMedia.Where(row => window.Contains(row.CreatedAt)).ToList();
        var windowUsages = scopedSettled.Where(usage => window.Contains(SettledAt(usage))).ToList();
        var settings = _planSettings is null ? new PlanSettings() : await _planSettings.GetAsync(cancellationToken);

        return new AiCostStatsTabDto
        {
            Period = ToPeriod(window),
            PreviousPeriod = previous is null ? null : ToPeriod(previous),
            GroupBy = StatBuckets.ToApiString(groupBy),
            Summary = Metrics(ValuesFor),
            StoryCost = Metrics(StoryCostFor),
            Series = series,
            PreviousSeries = previousSeries,
            ByOperationTokens = Rows(ByOperation(windowCalls, rows => rows.Sum(Tokens))),
            ByOperationCost = Rows(
            [
                .. ByOperation(windowCalls, rows => Money(rows.Sum(row => row.CostVnd ?? 0m))),
                .. AiMediaCostOperations
                    .Select(operation => (operation.Key, operation.Label,
                        Value: Money(windowMedia.Where(row => row.Operation == operation.Key).Sum(row => row.CostVnd ?? 0m))))
                    .Where(operation => operation.Value != 0m)
            ]),
            ByOutcome = Rows(
            [
                ("success", "Thành công", windowCalls.Where(row => !Failed(row)).Sum(Tokens)),
                ("failed", "Lỗi", windowCalls.Where(Failed).Sum(Tokens))
            ]),
            ByScope = Rows(
            [
                ("Parent", "Truyện gia đình", ScopeCost(StoryScope.Parent)),
                ("Creator", "Truyện cộng đồng", ScopeCost(StoryScope.Creator))
            ]),
            BudgetUsage = Rows(BudgetUsageBands.Select(band => (band.Key, band.Label,
                (decimal)windowUsages.Count(usage => usage.StoryId != null && BudgetBand(UsedTokens(usage.Id), usage.TokenBudget!.Value) == band.Key))).ToList()),
            FailuresBySource = Rows(
            [
                ("system", "Hệ thống", FailedJobs(GenerationFailureSource.System)),
                ("user", "Người dùng", FailedJobs(GenerationFailureSource.User)),
                ("unknown", "Chưa rõ", FailedJobs(GenerationFailureSource.Unknown))
            ]),
            RevenueVnd = TotalAmount(PaidInWindow(payments, window)),
            CurrentBudget = new AiCostBudgetSettingsDto
            {
                TokenBudgetPerCredit = settings.AiTokenBudgetPerCredit,
                InputPricePerMillionVnd = settings.AiInputPricePerMillionTokensVnd,
                OutputPricePerMillionVnd = settings.AiOutputPricePerMillionTokensVnd,
                ImageOutputPricePerMillionVnd = settings.AiImageOutputPricePerMillionTokensVnd,
                SpeechOutputPricePerMillionVnd = settings.AiSpeechOutputPricePerMillionTokensVnd,
                SpeechToTextPricePerMinuteVnd = settings.AiSpeechToTextPricePerMinuteVnd
            }
        };

        decimal FailedJobs(GenerationFailureSource source) => failedJobs.Count(job =>
            InScope(job.StoryId) && (job.FailureSource ?? GenerationFailureSource.Unknown) == source);

        decimal ScopeCost(StoryScope scope) => Money(windowCalls.Select(row => (row.StoryId, row.CostVnd))
            .Concat(windowMedia.Select(row => (row.StoryId, row.CostVnd)))
            .Where(row => row.StoryId is { } id && scopeByStory.TryGetValue(id, out var storyScope) && storyScope == scope)
            .Sum(row => row.CostVnd ?? 0m));
    }

    private static List<(string Key, string Label, decimal Value)> ByOperation(
        IReadOnlyCollection<StoryAiTokenUsage> rows, Func<IEnumerable<StoryAiTokenUsage>, decimal> measure) =>
        AiOperations
            .Select(operation => (operation.Key, operation.Label,
                Value: measure(rows.Where(row => AiOperationOf(row.Endpoint) == operation.Key))))
            .Where(operation => operation.Value != 0m)
            .ToList();

    private static List<StatBreakdownRowDto> Rows(IReadOnlyCollection<(string Key, string Label, decimal Value)> values)
    {
        var total = values.Sum(value => value.Value);
        return values.Select(value => Breakdown(value.Key, value.Label, value.Value, total)).ToList();
    }

    /// <summary>Nhóm phần trăm ngân sách đã dùng; so bằng số nguyên để không lệch do làm tròn, như quy tắc trả lượt.</summary>
    private static string BudgetBand(long used, int budget)
    {
        if (used >= budget) return "exhausted";
        var scaled = used * 100;
        if (scaled < (long)budget * 10) return "lt10";
        if (scaled < (long)budget * 30) return "10to30";
        if (scaled < (long)budget * 50) return "30to50";
        return "50to100";
    }

    /// <summary>Phân vị nearest-rank: phần tử thứ ceil(p × n) (đếm từ 1) của dãy đã sắp tăng dần; dãy rỗng trả 0.</summary>
    private static decimal NearestRank(IReadOnlyList<long> sorted, decimal percentile) =>
        sorted.Count == 0 ? 0m : sorted[(int)Math.Ceiling(percentile * sorted.Count) - 1];

    private static decimal Share(long part, long total) =>
        total == 0 ? 0m : Math.Round((decimal)part / total, 4, MidpointRounding.AwayFromZero);

    private static decimal Money(decimal value) => Math.Round(value, 0, MidpointRounding.AwayFromZero);
}
