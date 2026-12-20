using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.StoryReview.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ManualAuthoring.Services;

/// <summary>
/// Chép học liệu còn khớp sang bản mới của truyện tự viết, để sửa một chữ không làm mất cả bộ và không mở lại lượt sinh miễn phí.
/// Mục không còn khớp thì bỏ (bản cũ vẫn giữ). Không gọi AI.
/// </summary>
internal static class ManualLearningCarryOver
{
    /// <summary>
    /// Mỗi phần (từ vựng, câu hỏi, từng loại tương tác nghe) lấy từ nguồn đầu tiên còn mục dùng được. Nơi gọi đang mở transaction
    /// và bản <paramref name="to"/> đã có Id.
    /// </summary>
    public static async Task CopyAsync(IUnitOfWork uow, Story story, IReadOnlyList<StoryVersion?> sources, StoryVersion to, CancellationToken ct)
    {
        // Luồng nghe cũ (ReadingMediaOnly) không tạo lại được loại đã có dòng, nên chép sang có thể làm truyện kẹt.
        if (story is not { Scope: StoryScope.Creator, Source: StorySource.Manual, OutputMode: StoryOutputMode.Learning } ||
            string.IsNullOrWhiteSpace(to.Content)) return;
        var usable = sources.OfType<StoryVersion>().Where(x => !string.IsNullOrEmpty(x.Content)).DistinctBy(x => x.Id)
            .Select(x => new Source(x.Id, new ContentShift(x.Content!, to.Content))).ToArray();

        foreach (var source in usable)
            if (await CopyVocabularyAsync(uow, source, to, ct)) break;
        foreach (var source in usable)
            if (await CopyQuizAsync(uow, source, to, ct)) break;
        if (story.ListeningTargetAge is { } age) await CopyListeningAsync(uow, usable, to, age, ct);
        await uow.SaveChangesAsync(ct);
    }

    private sealed record Source(int VersionId, ContentShift Shift);

    /// <summary>Giữ từ còn trong truyện; câu trích hoặc ví dụ không còn đúng thì bỏ riêng phần đó.</summary>
    private static async Task<bool> CopyVocabularyAsync(IUnitOfWork uow, Source source, StoryVersion to, CancellationToken ct)
    {
        var repo = uow.Repository<StoryVocabulary>();
        var copied = false;
        foreach (var word in (await repo.FindAsync(x => x.StoryVersionId == source.VersionId && x.ParentStoryPackageId == null, cancellationToken: ct)).OrderBy(x => x.Id))
        {
            if (!to.Content!.Contains(word.Term.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            var (start, end) = source.Shift.Rebind(word.SourceQuote, word.SourceStart, word.SourceEnd);
            var quoted = LearningArtifactDetails.SourceCurrent(to.Content, word.SourceQuote, start, end);
            await repo.AddAsync(new StoryVocabulary
            {
                StoryVersionId = to.Id, Term = word.Term, Definition = word.Definition,
                Example = string.IsNullOrEmpty(word.Example) || to.Content.Contains(word.Example, StringComparison.Ordinal) ? word.Example : null,
                SourceQuote = quoted ? word.SourceQuote : null, SourceStart = quoted ? start : null, SourceEnd = quoted ? end : null
            }, ct);
            copied = true;
        }
        return copied;
    }

    /// <summary>Bỏ câu hỏi mà câu trích đã bị sửa, vì đáp án có thể không còn đúng với truyện.</summary>
    private static async Task<bool> CopyQuizAsync(IUnitOfWork uow, Source source, StoryVersion to, CancellationToken ct)
    {
        var repo = uow.Repository<QuizItem>();
        var copied = false;
        foreach (var item in (await repo.FindAsync(x => x.StoryVersionId == source.VersionId && x.ParentStoryPackageId == null, cancellationToken: ct)).OrderBy(x => x.Id))
        {
            var (start, end) = source.Shift.Rebind(item.SourceQuote, item.SourceStart, item.SourceEnd);
            if (!LearningArtifactDetails.SourceCurrent(to.Content!, item.SourceQuote, start, end)) continue;
            await repo.AddAsync(new QuizItem
            {
                StoryVersionId = to.Id, Type = item.Type, Question = item.Question, CorrectAnswer = item.CorrectAnswer, Choices = item.Choices,
                LearningGoal = item.LearningGoal, Explanation = item.Explanation, Hint = item.Hint, OptionFeedbackJson = item.OptionFeedbackJson,
                SourceQuote = item.SourceQuote, SourceStart = start, SourceEnd = end
            }, ct);
            copied = true;
        }
        return copied;
    }

    /// <summary>
    /// Giữ nguyên một loại hoặc bỏ cả loại: mọi mục phải còn đúng câu trích và nằm đúng vùng của kế hoạch mới. Loại hỏng không được để
    /// lại vì nó chiếm vị trí của loại khác; trùng vị trí còn làm hỏng việc lưu truyện (index duy nhất theo bản, tuổi, vị trí).
    /// </summary>
    private static async Task CopyListeningAsync(IUnitOfWork uow, IReadOnlyList<Source> sources, StoryVersion to, int age, CancellationToken ct)
    {
        var blocks = new StoryBlockParser().Parse(to.Content!);
        if (blocks.Count < 2) return;
        var plan = ListeningInteractionPlanner.Create(age, blocks);
        var interactions = uow.Repository<ListeningInteraction>();
        var optionRepo = uow.Repository<ListeningInteractionOption>();
        var done = new HashSet<ListeningInteractionType>();
        var taken = new HashSet<int>();
        foreach (var source in sources)
        {
            var rows = await interactions.FindAsync(x => x.StoryVersionId == source.VersionId && x.ParentStoryPackageId == null &&
                x.TargetAge == age && !x.IsDeleted, cancellationToken: ct);
            var ids = rows.Select(x => x.Id).ToList();
            var options = (await optionRepo.FindAsync(x => ids.Contains(x.ListeningInteractionId) && !x.IsDeleted, cancellationToken: ct))
                .ToLookup(x => x.ListeningInteractionId);
            // Thứ tự lưu = thứ tự vùng, nên sắp theo Id.
            foreach (var group in rows.OrderBy(x => x.Id).GroupBy(x => x.Type))
            {
                if (done.Contains(group.Key) || plan.Find(group.Key) is not { } planned) continue;
                var copies = group.Select(x => Copy(x, options[x.Id], source.Shift, to.Id)).ToArray();
                if (copies.Length != planned.Count) continue;
                var drafts = copies.Select(x => ListeningInteractionMapper.ToDraft(x.Item, x.Options, blocks)).ToArray();
                if (drafts.Where((draft, i) => ListeningInteractionRules.CheckStale(draft, i, to.Content!, blocks).Count > 0 ||
                        (i < planned.Zones.Count && !planned.Zones[i].Contains(draft.AnchorBlockId))).Any()) continue;
                // Luyện đọc to được đứng chung vị trí cuối truyện.
                var anchors = group.Key == ListeningInteractionType.ReadAloud ? [] : copies.Select(x => x.Item.AnchorOffset).ToArray();
                if (anchors.Distinct().Count() != anchors.Length || anchors.Any(taken.Contains)) continue;

                taken.UnionWith(anchors);
                done.Add(group.Key);
                foreach (var (item, itemOptions) in copies)
                {
                    await interactions.AddAsync(item, ct);
                    await uow.SaveChangesAsync(ct); // option cần Id của bản chép
                    foreach (var option in itemOptions)
                    {
                        option.ListeningInteractionId = item.Id;
                        await optionRepo.AddAsync(option, ct);
                    }
                }
            }
        }
    }

    // Không chép cảnh và vùng ảnh: chúng thuộc media của bản cũ.
    private static (ListeningInteraction Item, ListeningInteractionOption[] Options) Copy(
        ListeningInteraction x, IEnumerable<ListeningInteractionOption> options, ContentShift shift, int versionId)
    {
        var (start, end) = shift.Rebind(x.SourceQuote, x.SourceStart, x.SourceEnd);
        var item = new ListeningInteraction
        {
            StoryVersionId = versionId, Type = x.Type, TargetAge = x.TargetAge, BlankIndex = x.BlankIndex, TargetLabel = x.TargetLabel,
            AcceptedOrdersJson = x.AcceptedOrdersJson, RelationsJson = x.RelationsJson, LayoutJson = x.LayoutJson,
            AnchorOffset = shift.MapAnchor(x.AnchorOffset), Kind = x.Kind, Prompt = x.Prompt,
            SourceQuote = x.SourceQuote, SourceStart = start, SourceEnd = end, CharacterName = x.CharacterName, HiddenWord = x.HiddenWord, Hint = x.Hint,
            RevealOffset = x.RevealOffset is { } reveal ? shift.MapAnchor(reveal) : null, Explanation = x.Explanation,
            MatchFeedback = x.MatchFeedback, NoMatchFeedback = x.NoMatchFeedback, WaitFeedback = x.WaitFeedback
        };
        return (item, options.OrderBy(o => o.SortOrder).Select(o =>
        {
            var (optionStart, optionEnd) = shift.Rebind(o.SourceQuote, o.SourceStart, o.SourceEnd);
            return new ListeningInteractionOption
            {
                SortOrder = o.SortOrder, Role = o.Role, Text = o.Text, Feedback = o.Feedback, Counterpoint = o.Counterpoint, IsMatch = o.IsMatch,
                CorrectOrder = o.CorrectOrder, SourceQuote = o.SourceQuote, SourceStart = optionStart, SourceEnd = optionEnd,
                ImageDescription = o.ImageDescription, Speaker = o.Speaker, Emotion = o.Emotion
            };
        }).ToArray());
    }
}
