using System.Text.Json;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.ContentGeneration.Quality;
using StoryPlatform.Application.Features.ContentGeneration.Services;
using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.StoryReview.Services;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.Moderation.Services;

/// <summary>Điểm đến của một gợi ý trong bản nháp, sau khi đã xác nhận bản nháp vẫn giữ nguyên phần gốc.</summary>
public sealed class FragmentTarget
{
    public string PartType { get; init; } = string.Empty;
    public StoryVersion Draft { get; init; } = null!;
    /// <summary>scene_text: đoạn chữ gốc, đúng một lần trong <c>Draft.Content</c> tại <see cref="Start"/>.</summary>
    public string FragmentText { get; init; } = string.Empty;
    public int Start { get; init; }
    public StoryVocabulary? Vocabulary { get; init; }
    public QuizItem? Quiz { get; init; }
    public ListeningInteraction? Listening { get; init; }
    public IReadOnlyList<ListeningInteractionOption> Options { get; init; } = [];
}

/// <summary>
/// Phần chạm DB của AI gợi ý sửa: đọc phần gốc từ phiên bản Moderator đã xem, tìm đúng chỗ đó trong bản nháp (ánh xạ vị trí),
/// và ghi phần đã kiểm tra vào bản nháp. Bản nháp chưa có StoryScene, nên cảnh được coi là một đoạn chữ của Content.
/// </summary>
public sealed class FindingFragmentApplier(IUnitOfWork uow, IAIStoryGenerationClient ai)
{
    // ---- Đọc phần gốc (từ phiên bản Moderator đã xem: finding.StoryVersionId) ----

    public async Task<string> ReadOriginalAsync(Story story, ModerationReviewFinding finding, CancellationToken ct)
    {
        switch (finding.PartType)
        {
            case PublicReviewRequirements.SceneTextPart:
            {
                var scene = finding.PartId is int sceneId
                    ? await uow.Repository<StoryScene>().FirstOrDefaultAsync(
                        x => x.Id == sceneId && x.StoryVersionId == finding.StoryVersionId && !x.IsDeleted, cancellationToken: ct)
                    : null;
                if (scene is null) throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                var text = scene.SceneText ?? string.Empty;
                // Có câu trích: chỉ viết lại câu đó; không thì viết lại cả cảnh.
                if (!string.IsNullOrWhiteSpace(finding.Quote))
                    text = FindingFragments.SpanForQuote(text, finding.Quote) ?? throw AiFixErrors.Conflict(AiFixErrors.QuoteNotFound);
                return FindingFragments.Serialize(new SceneTextFragment(text));
            }
            case PublicReviewRequirements.MetadataPart:
            {
                var version = await uow.Repository<StoryVersion>().FirstOrDefaultAsync(x => x.Id == finding.StoryVersionId, cancellationToken: ct)
                    ?? throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                return FindingFragments.Serialize(FindingFragments.MetadataOf(version, story));
            }
            case PublicReviewRequirements.VocabularyPart:
            {
                var row = (await VocabularyRowsAsync(finding.StoryVersionId, ct)).FirstOrDefault(x => x.Id == finding.PartId)
                    ?? throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                return FindingFragments.Serialize(CanonVocabulary(row));
            }
            case PublicReviewRequirements.QuizPart:
            {
                var row = (await QuizRowsAsync(finding.StoryVersionId, ct)).FirstOrDefault(x => x.Id == finding.PartId)
                    ?? throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                return FindingFragments.Serialize(CanonQuiz(row));
            }
            case PublicReviewRequirements.ListeningPart:
            {
                var row = (await ListeningRowsAsync(finding.StoryVersionId, ct)).FirstOrDefault(x => x.Id == finding.PartId)
                    ?? throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                return FindingFragments.Serialize(CanonListening(row, await OptionsAsync(row.Id, ct)));
            }
            default:
                throw new StoryPlatform.Application.Common.Exceptions.BadRequestException(AiFixErrors.PartNotSupported, AiFixErrors.PartNotSupported);
        }
    }

    /// <summary>
    /// Loại và vai trò từng lựa chọn của một tương tác nghe, để Creator biết đâu là đáp án, đâu là nơi cần đặt vào.
    /// Lấy theo bản hiện hành (Creator có thể đã sửa tay đáp án); null với mọi loại phần khác.
    /// </summary>
    public async Task<FindingInteractionDto?> InteractionAsync(ModerationReviewFinding finding, CancellationToken ct)
    {
        if (finding.PartType != PublicReviewRequirements.ListeningPart || finding.PartId is not int id) return null;
        var reviewed = await ListeningRowsAsync(finding.StoryVersionId, ct);
        var index = reviewed.FindIndex(x => x.Id == id);
        if (index < 0) return null;
        var current = await uow.Repository<StoryVersion>().FirstOrDefaultAsync(
            x => x.StoryId == finding.StoryId && x.IsCurrent && !x.IsDeleted, cancellationToken: ct);
        var rows = current is null || current.Id == finding.StoryVersionId ? reviewed : await ListeningRowsAsync(current.Id, ct);
        var row = index < rows.Count && rows[index].Type == reviewed[index].Type ? rows[index] : reviewed[index];
        return new FindingInteractionDto
        {
            Type = row.Type.ToString(),
            Options = (await OptionsAsync(row.Id, ct)).Select(x => new FindingInteractionOptionDto
            {
                SortOrder = x.SortOrder, IsMatch = x.IsMatch, Role = x.Role.ToString()
            }).ToList()
        };
    }

    // ---- Tìm đúng chỗ trong bản nháp và xác nhận nó chưa bị sửa ----

    public async Task<FragmentTarget> ResolveAsync(Story story, StoryVersion draft, ModerationReviewFinding finding, string originalJson, CancellationToken ct)
    {
        var original = FindingFragments.Canonical(finding.PartType, originalJson);
        switch (finding.PartType)
        {
            case PublicReviewRequirements.SceneTextPart:
            {
                var fragment = FindingFragments.Read<SceneTextFragment>(original).Text;
                // Đã chuẩn bị media (có StoryScene): sửa chữ tại chỗ sẽ làm lệch cảnh, bắt Creator sửa tay.
                if (await uow.Repository<StoryScene>().ExistsAsync(x => x.StoryVersionId == draft.Id && !x.IsDeleted, ct))
                    throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                var count = FindingFragments.CountExact(draft.Content ?? string.Empty, fragment, out var start);
                if (count == 0) throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                if (count > 1) throw AiFixErrors.Conflict(AiFixErrors.QuoteNotFound); // đoạn lặp lại: không biết chỗ nào
                return new FragmentTarget { PartType = finding.PartType, Draft = draft, FragmentText = fragment, Start = start };
            }
            case PublicReviewRequirements.MetadataPart:
            {
                var was = FindingFragments.Read<MetadataFragment>(original);
                var now = FindingFragments.MetadataOf(draft, story);
                // Phần gốc không có (gợi ý tạo trước khi có mô tả / bài học cho bé): không so, và áp dụng sẽ giữ nguyên nó.
                if (was.Description is null) now = now with { Description = null };
                if (was.LessonMessage is null) now = now with { LessonMessage = null, Lesson = was.Lesson is null ? null : FindingFragments.Opt(draft.Lesson) };
                if (now != was) throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                return new FragmentTarget { PartType = finding.PartType, Draft = draft };
            }
            case PublicReviewRequirements.VocabularyPart:
            {
                var index = (await VocabularyRowsAsync(finding.StoryVersionId, ct)).FindIndex(x => x.Id == finding.PartId);
                var rows = await VocabularyRowsAsync(draft.Id, ct);
                if (index < 0 || index >= rows.Count || FindingFragments.Serialize(CanonVocabulary(rows[index])) != original)
                    throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                return new FragmentTarget { PartType = finding.PartType, Draft = draft, Vocabulary = rows[index] };
            }
            case PublicReviewRequirements.QuizPart:
            {
                var index = (await QuizRowsAsync(finding.StoryVersionId, ct)).FindIndex(x => x.Id == finding.PartId);
                var rows = await QuizRowsAsync(draft.Id, ct);
                if (index < 0 || index >= rows.Count || FindingFragments.Serialize(CanonQuiz(rows[index])) != original)
                    throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                return new FragmentTarget { PartType = finding.PartType, Draft = draft, Quiz = rows[index] };
            }
            case PublicReviewRequirements.ListeningPart:
            {
                var index = (await ListeningRowsAsync(finding.StoryVersionId, ct)).FindIndex(x => x.Id == finding.PartId);
                var rows = await ListeningRowsAsync(draft.Id, ct);
                if (index < 0 || index >= rows.Count) throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                var options = await OptionsAsync(rows[index].Id, ct);
                var current = CanonListening(rows[index], options);
                // Gợi ý tạo trước khi có evidenceLabel: so sánh không kèm trường này, và áp dụng sẽ giữ nguyên nó.
                if (FindingFragments.Read<ListeningFragment>(original).Options.All(x => x.EvidenceLabel is null))
                    current = current with { Options = current.Options.Select(x => x with { EvidenceLabel = null }).ToList() };
                if (FindingFragments.Serialize(current) != original)
                    throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                return new FragmentTarget { PartType = finding.PartType, Draft = draft, Listening = rows[index], Options = options };
            }
            default:
                throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
        }
    }

    // ---- Luật phụ thuộc ngữ cảnh truyện ----

    /// <summary>
    /// Luật chữ và luật riêng từng loại của tương tác nghe (cùng <c>ListeningInteractionRules</c> mà luồng sửa tay dùng) và từ vựng còn nằm trong truyện.
    /// Ném <see cref="FragmentInvalidException"/> khi vi phạm.
    /// </summary>
    public void CheckInContext(Story story, FragmentTarget target, string normalizedJson, IReadOnlyList<string> blockedTerms)
    {
        var content = target.Draft.Content ?? string.Empty;
        if (target.PartType == PublicReviewRequirements.VocabularyPart)
        {
            var (term, _, example) = FindingFragments.Read<VocabularyFragment>(normalizedJson);
            if (!content.Contains(term, StringComparison.OrdinalIgnoreCase)) throw new FragmentInvalidException("Từ vựng phải còn xuất hiện trong nội dung truyện.");
            // Ví dụ là câu trích từ truyện: đổi sang câu ngoài truyện thì bước Duyệt báo mục này "cần xem lại".
            if (example is not null && example != FindingFragments.Opt(target.Vocabulary?.Example) && !content.Contains(example, StringComparison.Ordinal))
                throw new FragmentInvalidException("Câu ví dụ phải lấy nguyên văn từ truyện, hoặc giữ nguyên câu ví dụ cũ.");
        }
        if (target.PartType != PublicReviewRequirements.ListeningPart || target.Listening is null) return;

        var fragment = FindingFragments.Read<ListeningFragment>(normalizedJson);
        var blocks = new StoryBlockParser().Parse(content);
        var before = ListeningInteractionMapper.ToDraft(target.Listening, target.Options.OrderBy(x => x.SortOrder).ToArray(), blocks);
        // Làm theo lời kể: nơi cần đặt và cảnh kết quả đã có tranh riêng, đổi chữ là lệch tranh và lệch đáp án.
        if (before.Type == ListeningInteractionType.FollowAction)
            for (var i = 0; i < before.Options.Count; i++)
                if (before.Options[i].Role is ListeningOptionRole.Target or ListeningOptionRole.Result &&
                    !string.Equals(fragment.Options[i].Text, FindingFragments.Clean(before.Options[i].Text), StringComparison.Ordinal))
                    throw new FragmentInvalidException($"Phải giữ nguyên chữ của {(before.Options[i].Role == ListeningOptionRole.Target ? "nơi cần đặt vào" : "cảnh sau khi đặt đúng")}: \"{FindingFragments.Clean(before.Options[i].Text)}\".");
        var draft = before;
        draft = draft with
        {
            Prompt = fragment.Prompt ?? draft.Prompt, Hint = fragment.Hint ?? draft.Hint, Explanation = fragment.Explanation ?? draft.Explanation,
            TargetLabel = fragment.TargetLabel ?? draft.TargetLabel, MatchFeedback = fragment.MatchFeedback ?? draft.MatchFeedback,
            NoMatchFeedback = fragment.NoMatchFeedback ?? draft.NoMatchFeedback, WaitFeedback = fragment.WaitFeedback ?? draft.WaitFeedback,
            Options = draft.Options.Select((option, i) => option with
            {
                Text = fragment.Options[i].Text, Feedback = fragment.Options[i].Feedback ?? option.Feedback,
                Counterpoint = fragment.Options[i].Counterpoint ?? option.Counterpoint,
                ImageDescription = fragment.Options[i].EvidenceLabel ?? option.ImageDescription
            }).ToArray()
        };
        var context = new ListeningRuleContext
        {
            Type = draft.Type, Count = 1, AgeBand = ListeningInteractionGenerator.ToAgeBand(story.AgeBand), TargetAge = draft.TargetAge ?? 0,
            Content = content, Blocks = blocks, GroundingSource = $"{content} {target.Draft.Lesson}",
            IsSafe = text => LearningSafetyText.IsAllowed(text, blockedTerms), GradingWords = ListeningInteractionRules.DefaultGradingWords
        };
        // Luật riêng của từng loại: chỉ tính lỗi mới do bản viết lại gây ra. Lỗi có sẵn (neo, câu trích…) không sửa được ở đây.
        var known = ListeningInteractionRules.Validate([before], context);
        var errors = ListeningInteractionRules.ValidateText(draft, 0, context)
            .Concat(ListeningInteractionRules.Validate([draft], context).Except(known)).Distinct().ToArray();
        if (errors.Length > 0)
            throw new FragmentInvalidException("Nội dung tương tác nghe chưa đúng quy tắc: " + string.Join("; ", errors.Select(x => Describe(x, draft.Type)).Distinct()) + ".");
    }

    /// <summary>Câu tiếng Việt cho Creator, kèm mã và tên trường để AI biết sửa chỗ nào.</summary>
    private static string Describe(ListeningValidationError error, ListeningInteractionType type) =>
        $"{ListeningInteractionRules.Reason(error.Code, error.Field, type)} ({error.Code}{(error.Field is null ? "" : $", {error.Field}")})";

    // ---- Dạng chuẩn của từng dòng DB (dùng cho cả gốc lẫn bản nháp nên so sánh được bằng chuỗi) ----

    private static VocabularyFragment CanonVocabulary(StoryVocabulary v) =>
        new(v.Term ?? string.Empty, FindingFragments.Clean(v.Definition), FindingFragments.Opt(v.Example));

    private static QuizFragment CanonQuiz(QuizItem q) =>
        new(q.Type.ToString(), FindingFragments.Clean(q.Question), ParseChoices(q.Choices), FindingFragments.Clean(q.CorrectAnswer),
            FindingFragments.Opt(q.Hint), FindingFragments.Opt(q.Explanation));

    private static ListeningFragment CanonListening(ListeningInteraction i, IEnumerable<ListeningInteractionOption> options) =>
        new(FindingFragments.Opt(i.Prompt), FindingFragments.Opt(i.Hint), FindingFragments.Opt(i.Explanation), FindingFragments.Opt(i.TargetLabel),
            FindingFragments.Opt(i.MatchFeedback), FindingFragments.Opt(i.NoMatchFeedback), FindingFragments.Opt(i.WaitFeedback),
            options.OrderBy(o => o.SortOrder).ThenBy(o => o.Id)
                .Select(o => new ListeningOptionFragment(o.SortOrder, FindingFragments.Clean(o.Text), FindingFragments.Opt(o.Feedback), FindingFragments.Opt(o.Counterpoint),
                    // Loại khác dùng cột này làm mô tả để vẽ tranh, không phải chữ Creator cần sửa.
                    i.Type == ListeningInteractionType.TrueFalse ? FindingFragments.Opt(o.ImageDescription) : null)).ToList());

    private static List<string>? ParseChoices(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<List<string>>(json, FindingFragments.Json); }
        catch (JsonException) { return null; }
    }

    // ---- Truy vấn: thứ tự theo Id; bản nháp là bản sao nên cùng thứ tự với phiên bản gốc ----

    private async Task<List<StoryVocabulary>> VocabularyRowsAsync(int versionId, CancellationToken ct) =>
        (await uow.Repository<StoryVocabulary>().FindAsync(x => x.StoryVersionId == versionId && !x.IsDeleted, cancellationToken: ct)).OrderBy(x => x.Id).ToList();

    private async Task<List<QuizItem>> QuizRowsAsync(int versionId, CancellationToken ct) =>
        (await uow.Repository<QuizItem>().FindAsync(x => x.StoryVersionId == versionId && !x.IsDeleted, cancellationToken: ct)).OrderBy(x => x.Id).ToList();

    private async Task<List<ListeningInteraction>> ListeningRowsAsync(int versionId, CancellationToken ct) =>
        (await uow.Repository<ListeningInteraction>().FindAsync(x => x.StoryVersionId == versionId && !x.IsDeleted, cancellationToken: ct)).OrderBy(x => x.Id).ToList();

    private async Task<List<ListeningInteractionOption>> OptionsAsync(int interactionId, CancellationToken ct) =>
        (await uow.Repository<ListeningInteractionOption>().FindAsync(x => x.ListeningInteractionId == interactionId && !x.IsDeleted, cancellationToken: ct))
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToList();

    /// <summary>Ghi phần đã kiểm tra vào bản nháp. Người gọi giữ khóa theo truyện, đã kiểm EnsureWritable và đã gọi ResolveAsync ngay trong khóa.</summary>
    public async Task ApplyAsync(FragmentTarget target, Story story, string normalizedJson, int userId, CancellationToken ct)
    {
        var draft = target.Draft;
        switch (target.PartType)
        {
            case PublicReviewRequirements.SceneTextPart:
            {
                var replacement = FindingFragments.Read<SceneTextFragment>(normalizedJson).Text;
                var previous = draft.Content ?? string.Empty;
                var next = FindingFragments.Splice(previous, target.Start, target.FragmentText.Length, target.FragmentText, replacement);
                // Học liệu giữ lại, câu trích dời theo chỗ sửa (cùng tiền lệ ProposalService.ApplyStoryProposalAsync).
                await new ContentShift(previous, next).RebindInPlaceAsync(uow, draft.Id, ct);
                draft.Content = next;
                draft.EditorUserId = userId;
                draft.EditType = VersionEditType.AiRefined;
                var readability = ReadabilityCalculator.Calculate(next, story.Language);
                draft.ReadabilityFkgl = readability.Fkgl;
                draft.ReadabilityFre = readability.Fre;
                uow.Repository<StoryVersion>().Update(draft);
                story.Content = next;
                break;
            }
            case PublicReviewRequirements.MetadataPart:
            {
                var metadata = FindingFragments.Read<MetadataFragment>(normalizedJson);
                draft.Title = metadata.Title;
                draft.Lesson = metadata.Lesson ?? draft.Lesson;
                draft.LessonMessage = metadata.LessonMessage ?? draft.LessonMessage;
                draft.EditorUserId = userId;
                draft.EditType = VersionEditType.AiRefined;
                uow.Repository<StoryVersion>().Update(draft);
                story.Title = draft.Title;
                story.Description = metadata.Description ?? story.Description;
                story.MoralLesson = draft.Lesson;
                break;
            }
            case PublicReviewRequirements.VocabularyPart:
            {
                var vocabulary = FindingFragments.Read<VocabularyFragment>(normalizedJson);
                var row = target.Vocabulary!;
                row.Definition = vocabulary.Definition;
                row.Example = vocabulary.Example;
                uow.Repository<StoryVocabulary>().Update(row);
                break;
            }
            case PublicReviewRequirements.QuizPart:
            {
                var quiz = FindingFragments.Read<QuizFragment>(normalizedJson);
                var row = target.Quiz!;
                row.Question = quiz.Question;
                row.Choices = quiz.Choices is null ? null : FindingFragments.Serialize(quiz.Choices);
                row.CorrectAnswer = quiz.CorrectAnswer;
                if (row.Hint != quiz.Hint) row.HintApproved = false;
                row.Hint = quiz.Hint;
                row.Explanation = quiz.Explanation;   // OptionFeedbackJson giữ nguyên: số lựa chọn không đổi
                uow.Repository<QuizItem>().Update(row);
                break;
            }
            case PublicReviewRequirements.ListeningPart:
            {
                var fragment = FindingFragments.Read<ListeningFragment>(normalizedJson);
                var row = target.Listening!;
                row.Prompt = fragment.Prompt ?? row.Prompt;
                row.Hint = fragment.Hint ?? row.Hint;
                row.Explanation = fragment.Explanation ?? row.Explanation;
                if (fragment.TargetLabel is not null && !string.Equals(fragment.TargetLabel, row.TargetLabel, StringComparison.Ordinal))
                {
                    // Đồ vật khác thì khung cũ và số lần trượt cũ không còn đúng.
                    row.TargetLabel = fragment.TargetLabel;
                    row.HotspotJson = null;
                    row.ResetHotspotMisses();
                }
                row.MatchFeedback = fragment.MatchFeedback ?? row.MatchFeedback;
                row.NoMatchFeedback = fragment.NoMatchFeedback ?? row.NoMatchFeedback;
                row.WaitFeedback = fragment.WaitFeedback ?? row.WaitFeedback;
                uow.Repository<ListeningInteraction>().Update(row);
                var optionRepo = uow.Repository<ListeningInteractionOption>();
                var options = target.Options.OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToList();
                for (var i = 0; i < options.Count; i++)
                {
                    options[i].Text = fragment.Options[i].Text;
                    options[i].Feedback = fragment.Options[i].Feedback ?? options[i].Feedback;
                    options[i].Counterpoint = fragment.Options[i].Counterpoint ?? options[i].Counterpoint;
                    if (fragment.Options[i].EvidenceLabel is { } evidence && !string.Equals(evidence, options[i].ImageDescription, StringComparison.Ordinal))
                    {
                        options[i].ImageDescription = evidence;
                        options[i].HotspotJson = null;
                        options[i].ResetHotspotMisses();
                    }
                    optionRepo.Update(options[i]);
                }
                // Chữ đổi thì media đã sinh cho tương tác này không còn khớp: tắt để bước media sinh lại (cùng luồng sửa tay).
                await new ListeningInteractionGenerator(uow, ai).RetireMediaAsync([row.Id], options.Select(x => x.Id).ToArray(), ct);
                break;
            }
            default:
                throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
        }
    }
}
