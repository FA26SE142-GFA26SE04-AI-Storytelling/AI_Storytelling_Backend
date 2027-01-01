using System.Text.Json;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.StoryReview.DTOs;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Domain.Entities;
using QuizItemDto = StoryPlatform.Application.Features.StoryReview.DTOs.QuizItemDto;
using VocabularyItemDto = StoryPlatform.Application.Features.StoryReview.DTOs.VocabularyItemDto;

namespace StoryPlatform.Application.Features.StoryReview.Services;

internal static class LearningArtifactDetails
{
    /// <summary>
    /// Từ vựng do AI sinh, lưu kèm câu trích và ví dụ. Truyện đã đổi nên câu trích không còn khớp thì vẫn giữ câu đó
    /// nhưng không có vị trí, để bước kiểm tra đánh dấu cần xem lại.
    /// </summary>
    public static StoryVocabulary NewVocabulary(int versionId, VocabularyItemDto item, string content)
    {
        var (quote, start, end) = GeneratedQuote(content, item.SourceQuote);
        return new StoryVocabulary
        {
            StoryVersionId = versionId, Term = item.Term.Trim(), Definition = item.Definition.Trim(),
            SourceQuote = quote, SourceStart = start, SourceEnd = end, Example = GeneratedQuote(content, item.Example).Quote
        };
    }

    /// <summary>Câu hỏi do AI sinh, lưu kèm câu trích, giải thích, gợi ý và phản hồi từng lựa chọn.</summary>
    public static QuizItem NewQuiz(int versionId, StoryPlatform.Domain.Enums.QuizType type, QuizItemDto item, string content)
    {
        var (quote, start, end) = GeneratedQuote(content, item.SourceQuote);
        return new QuizItem
        {
            StoryVersionId = versionId, Type = type, Question = item.Question.Trim(), CorrectAnswer = item.CorrectAnswer?.Trim(),
            Choices = item.Choices is { } choices ? JsonSerializer.Serialize(choices) : null,
            SourceQuote = quote, SourceStart = start, SourceEnd = end,
            Explanation = item.Explanation, Hint = item.Hint, LearningGoal = item.LearningGoal,
            OptionFeedbackJson = item.OptionFeedback is { Count: > 0 } feedback && feedback.Count == item.Choices?.Count
                ? JsonSerializer.Serialize(feedback) : null
        };
    }

    /// <summary>Từ vựng đã lưu, gửi kèm khi sinh câu đố.</summary>
    public static GeneratedVocabularyItemDto ToGenerated(StoryVocabulary item) =>
        new(item.Term, item.Definition) { SourceQuote = item.SourceQuote ?? string.Empty, Example = item.Example ?? string.Empty };

    private static (string? Quote, int? Start, int? End) GeneratedQuote(string content, string? quote) =>
        string.IsNullOrWhiteSpace(quote) ? (null, null, null)
        : LearningArtifactGrounding.TryAnchor(content, quote, out var range) ? (content[range.Start..range.End], range.Start, range.End)
        : (quote, null, null);

    public static void Apply(StoryVocabulary entity, VocabularyItemDto input, string content)
    {
        var changed = !string.Equals(entity.Term, input.Term.Trim(), StringComparison.OrdinalIgnoreCase);
        var reviewed = input.Reviewed || changed || entity.Definition != input.Definition.Trim();
        input = input with
        {
            SourceQuote = QuoteToSave(entity.SourceQuote, input.SourceQuote, content, reviewed,
                SourceCurrent(content, entity.SourceQuote, entity.SourceStart, entity.SourceEnd), out var dropQuote),
            Example = QuoteToSave(entity.Example, input.Example, content, reviewed,
                SourceCurrent(content, entity.Example, null, null), out var dropExample)
        };
        if (dropQuote) { entity.SourceQuote = null; entity.SourceStart = entity.SourceEnd = null; }
        if (dropExample) entity.Example = null;
        if (input.SourceQuote is not null)
        {
            var (quote, anchor) = Anchor(content, input.SourceQuote);
            if (!LearningArtifactGrounding.ContainsTerm(quote, input.Term)) throw new BadRequestException("VOCABULARY_EVIDENCE_MISMATCH");
            entity.SourceQuote = quote; entity.SourceStart = anchor.Start; entity.SourceEnd = anchor.End;
        }
        else if (changed) { entity.SourceQuote = null; entity.SourceStart = entity.SourceEnd = null; }
        if (input.Example is not null) { entity.Example = Anchor(content, input.Example).Quote; }
        else if (changed) entity.Example = null;
    }
    /// <summary>
    /// Người lớn vừa duyệt bản truyện (hoặc gói gia đình) có hiện các gợi ý này. Không gọi khi truyện được duyệt tự động.
    /// Chỉ ghi câu chưa duyệt: sửa câu đố làm giọng đọc của câu bị coi là cũ và phải tạo lại.
    /// </summary>
    public static async Task ApproveHintsAsync(IUnitOfWork uow, int versionId, int? packageId, CancellationToken ct)
    {
        var quiz = uow.Repository<QuizItem>();
        foreach (var item in await quiz.FindAsync(x => x.StoryVersionId == versionId && x.ParentStoryPackageId == packageId
            && !x.IsDeleted && !x.HintApproved && x.Hint != null && x.Hint != "", cancellationToken: ct))
        {
            item.HintApproved = true;
            quiz.Update(item);
        }
    }

    public static void Apply(QuizItem entity, QuizItemDto input, string content)
    {
        var changed = !string.Equals(entity.Type.ToString(), input.Type, StringComparison.OrdinalIgnoreCase) ||
            entity.Question != input.Question.Trim() || entity.CorrectAnswer != input.CorrectAnswer?.Trim() ||
            !SameChoices(entity.Choices, input.Choices);
        input = input with
        {
            SourceQuote = QuoteToSave(entity.SourceQuote, input.SourceQuote, content, input.Reviewed || changed,
                SourceCurrent(content, entity.SourceQuote, entity.SourceStart, entity.SourceEnd), out var dropQuote)
        };
        if (dropQuote) { entity.SourceQuote = null; entity.SourceStart = entity.SourceEnd = null; }
        if (input.SourceQuote is not null)
        {
            var (quote, anchor) = Anchor(content, input.SourceQuote);
            entity.SourceQuote = quote; entity.SourceStart = anchor.Start; entity.SourceEnd = anchor.End;
        }
        else if (changed) { entity.SourceQuote = null; entity.SourceStart = entity.SourceEnd = null; }
        entity.Explanation = input.Explanation ?? (changed ? null : entity.Explanation);
        var hint = input.Hint ?? (changed ? null : entity.Hint);
        if (changed || hint != entity.Hint) entity.HintApproved = false;
        entity.Hint = hint;
        entity.LearningGoal = input.LearningGoal ?? (changed ? null : entity.LearningGoal);
        entity.OptionFeedbackJson = input.OptionFeedback is not null ? JsonSerializer.Serialize(input.OptionFeedback) : changed ? null : entity.OptionFeedbackJson;
        if (input.OptionFeedback is not null && (input.Choices?.Count ?? 0) != input.OptionFeedback.Count)
            throw new BadRequestException("QUIZ_OPTION_FEEDBACK_INVALID");
    }
    /// <summary>
    /// Câu trích cần neo lại khi lưu (null: không đổi câu đang lưu). Form gửi cả danh sách, nên mục "cần xem lại" chỉ được
    /// bỏ câu trích cũ khi chính mục đó đã sửa hoặc được xác nhận; mục chưa xem giữ câu trích cũ và vẫn bị đánh dấu.
    /// Câu trích mới (người duyệt tự nhập) vẫn phải có trong truyện.
    /// </summary>
    private static string? QuoteToSave(string? saved, string? input, string content, bool reviewed, bool current, out bool drop)
    {
        drop = false;
        if (saved is null || current || (input is not null && input != saved)) return input;
        if (!reviewed) return null;
        if (input is not null && content.Contains(input, StringComparison.Ordinal)) return input;
        drop = true;
        return null;
    }

    // So theo giá trị: chuỗi JSON đã lưu có thể khác khoảng trắng hoặc cách mã hoá dấu tiếng Việt.
    private static bool SameChoices(string? saved, List<string>? input) =>
        (string.IsNullOrEmpty(saved) ? [] : JsonSerializer.Deserialize<List<string>>(saved) ?? []).SequenceEqual(input ?? []);

    /// <summary>
    /// Học liệu vẫn khớp với nội dung truyện: câu trích còn đúng ở vị trí đã lưu (hoặc vẫn có trong truyện khi chưa lưu vị trí).
    /// Sai thì người duyệt phải xem lại mục đó.
    /// </summary>
    public static bool SourceCurrent(string content, string? quote, int? start, int? end)
    {
        if (string.IsNullOrEmpty(quote)) return true;
        if (start is not { } s || end is not { } e) return content.Contains(quote, StringComparison.Ordinal);
        return s >= 0 && e <= content.Length && s < e && string.CompareOrdinal(content, s, quote, 0, quote.Length) == 0 && e - s == quote.Length;
    }

    public static bool NeedsReview(StoryVocabulary item, string content) =>
        !SourceCurrent(content, item.SourceQuote, item.SourceStart, item.SourceEnd) ||
        !content.Contains(item.Term.Trim(), StringComparison.OrdinalIgnoreCase) ||
        (!string.IsNullOrEmpty(item.Example) && !content.Contains(item.Example, StringComparison.Ordinal));

    public static bool NeedsReview(QuizItem item, string content) =>
        !SourceCurrent(content, item.SourceQuote, item.SourceStart, item.SourceEnd);

    private static (string Quote, (int Start, int End) Anchor) Anchor(string content, string quote)
    {
        try
        {
            var range = LearningArtifactGrounding.Anchor(content, quote);
            return (content[range.Start..range.End], range);
        }
        catch (JsonException) { throw new BadRequestException("LEARNING_EVIDENCE_NOT_IN_STORY"); }
    }
}

/// <summary>
/// Đổi vị trí ký tự của bản truyện cũ sang bản mới sau khi người duyệt sửa chữ: phần đầu và phần cuối không đổi
/// giữ nguyên/dời theo độ lệch; vị trí nằm trong vùng bị sửa thì không đổi được (mục đó sẽ bị đánh dấu cần xem lại).
/// </summary>
internal sealed class ContentShift
{
    private readonly string _content, _old;
    private readonly int _prefix, _oldSuffixStart, _delta;

    public ContentShift(string oldContent, string newContent)
    {
        _content = newContent;
        _old = oldContent;
        var max = Math.Min(oldContent.Length, newContent.Length);
        while (_prefix < max && oldContent[_prefix] == newContent[_prefix]) _prefix++;
        var suffix = 0;
        while (suffix < max - _prefix && oldContent[^(suffix + 1)] == newContent[^(suffix + 1)]) suffix++;
        _oldSuffixStart = oldContent.Length - suffix;
        _delta = newContent.Length - oldContent.Length;
    }

    /// <summary>Vị trí mới, hoặc null khi vị trí nằm trong vùng bị sửa.</summary>
    public int? Map(int? position) => position switch
    {
        null => null,
        <= 0 => position,
        { } p when p <= _prefix => p,
        { } p when p >= _oldSuffixStart => p + _delta,
        _ => null
    };

    /// <summary>
    /// Câu trích sau khi sửa: dời theo độ lệch nếu vẫn khớp; nếu không, dùng chỗ duy nhất câu đó còn xuất hiện.
    /// Không tìm được thì giữ vị trí cũ để bước kiểm tra đánh dấu mục cần xem lại.
    /// </summary>
    public (int? Start, int? End) Rebind(string? quote, int? start, int? end)
    {
        if (string.IsNullOrEmpty(quote) || start is null || end is null) return (start, end);
        if (Map(start) is { } s && Map(end) is { } e && LearningArtifactDetails.SourceCurrent(_content, quote, s, e)) return (s, e);
        var first = _content.IndexOf(quote, StringComparison.Ordinal);
        if (first >= 0 && _content.IndexOf(quote, first + 1, StringComparison.Ordinal) < 0) return (first, first + quote.Length);
        return (start, end);
    }

    /// <summary>
    /// Vị trí neo (cuối một đoạn văn). Sửa nhiều chỗ thì tìm lại chính đoạn văn đó trong bản mới: còn nguyên và chỉ có một chỗ
    /// thì neo theo cuối đoạn; đoạn đã bị sửa thì giữ vị trí cũ để bước kiểm tra báo lệch (cần xem lại).
    /// </summary>
    public int MapAnchor(int anchor)
    {
        if (Map(anchor) is { } mapped)
        {
            // Viết thêm ngay sau đoạn được neo (đoạn cuối truyện): neo theo cuối đoạn mới, không để nằm giữa đoạn.
            return anchor > 0 && anchor == _prefix && anchor == _oldSuffixStart
                ? new StoryBlockParser().Parse(_content).FirstOrDefault(b => b.StartOffset < mapped && mapped < b.EndOffset)?.EndOffset ?? mapped
                : mapped;
        }
        if (anchor <= 0 || anchor > _old.Length) return anchor;
        var start = _old.LastIndexOf('\n', anchor - 1) + 1;
        var paragraph = _old[start..anchor];
        if (paragraph.Trim().Length == 0) return anchor;
        var first = _content.IndexOf(paragraph, StringComparison.Ordinal);
        return first >= 0 && _content.IndexOf(paragraph, first + 1, StringComparison.Ordinal) < 0 ? first + paragraph.Length : anchor;
    }

    /// <summary>Sửa chữ ngay trên bản hiện tại (áp dụng đề xuất của phụ huynh): dời vị trí câu trích của học liệu theo chỗ sửa.</summary>
    public async Task RebindInPlaceAsync(IUnitOfWork unitOfWork, int versionId, CancellationToken cancellationToken)
    {
        var vocabulary = unitOfWork.Repository<StoryVocabulary>();
        foreach (var v in await vocabulary.FindAsync(x => x.StoryVersionId == versionId, cancellationToken: cancellationToken))
        {
            (v.SourceStart, v.SourceEnd) = Rebind(v.SourceQuote, v.SourceStart, v.SourceEnd);
            vocabulary.Update(v);
        }
        var quiz = unitOfWork.Repository<QuizItem>();
        foreach (var q in await quiz.FindAsync(x => x.StoryVersionId == versionId, cancellationToken: cancellationToken))
        {
            (q.SourceStart, q.SourceEnd) = Rebind(q.SourceQuote, q.SourceStart, q.SourceEnd);
            quiz.Update(q);
        }
        var interactions = unitOfWork.Repository<ListeningInteraction>();
        var options = unitOfWork.Repository<ListeningInteractionOption>();
        var items = await interactions.FindAsync(x => x.StoryVersionId == versionId && !x.IsDeleted, cancellationToken: cancellationToken);
        var ids = items.Select(x => x.Id).ToList();
        // Hoạt động đang Bỏ cũng dời theo, để lúc Khôi phục vẫn nằm đúng chỗ.
        var hidden = await ListeningSkips.LoadHiddenAsync(unitOfWork,
            await ListeningSkips.LoadReviewAsync(unitOfWork, versionId, cancellationToken), cancellationToken);
        foreach (var item in items.Concat(hidden.Rows))
        {
            (item.SourceStart, item.SourceEnd) = Rebind(item.SourceQuote, item.SourceStart, item.SourceEnd);
            item.AnchorOffset = MapAnchor(item.AnchorOffset);
            if (item.RevealOffset is { } reveal) item.RevealOffset = MapAnchor(reveal);
            interactions.Update(item);
        }
        var shown = await options.FindAsync(x => ids.Contains(x.ListeningInteractionId) && !x.IsDeleted, cancellationToken: cancellationToken);
        foreach (var o in shown.Concat(hidden.Options))
        {
            (o.SourceStart, o.SourceEnd) = Rebind(o.SourceQuote, o.SourceStart, o.SourceEnd);
            options.Update(o);
        }
    }
}
