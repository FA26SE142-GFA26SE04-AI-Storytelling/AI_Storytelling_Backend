using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ListeningInteractions.Services;

/// <summary>Plans independent listening interaction sets for each exact age.</summary>
public static class ListeningInteractionPlanner
{
    public const int FullSetBlockCount = 6;
    public const int MaxBlockCount = 8;

    public static ListeningInteractionPlan Create(int targetAge, IReadOnlyList<StoryTextBlock> blocks)
    {
        var plan = targetAge switch
        {
            6 => CreateAge6(blocks) with { TargetAge = 6 },
            7 => CreateAge7(blocks) with { TargetAge = 7 },
            8 => CreateAge8(blocks) with { TargetAge = 8 },
            9 => CreateAge9(blocks) with { TargetAge = 9 },
            10 => CreateAge10(blocks) with { TargetAge = 10 },
            _ => ListeningInteractionPlan.Empty with { TargetAge = targetAge }
        };
        if (!ListeningAgeSets.HasOwnSet(targetAge) || plan.Items.Sum(x => x.Count) >= 5) return plan;
        var reasons = new List<string>();
        if (targetAge == 10 && !HasTwoJourneys(blocks))
            reasons.Add("Truyện chưa có hai nhân vật cùng xuất hiện trong ít nhất 3 đoạn nên chưa có tương tác ghép tuyến truyện.");
        if (blocks.Count < 6)
            reasons.Add($"Truyện có {blocks.Count} đoạn nên chỉ đủ chỗ cho {Math.Max(0, blocks.Count - 1)} tương tác. Cần ít nhất 6 đoạn để đủ 5.");
        if (targetAge is 6 or 8 && FindDialogueBlockIds(blocks).Count == 0)
            reasons.Add("Truyện thiếu lời thoại để tạo tương tác cần hội thoại.");
        if (!HasNamedCharacter(blocks) && targetAge is 6 or 7 or 8 or 9)
            reasons.Add("Truyện thiếu nhân vật có tên để tạo tương tác về nhân vật.");
        return plan with { ShortfallReason = string.Join(" ", reasons) };
    }

    // Dấu hiệu tên viết hoa trong văn bản tiếng Việt; bỏ các từ mở câu thông dụng.
    private static bool HasNamedCharacter(IReadOnlyList<StoryTextBlock> blocks) => CharacterNames(blocks).Any();

    private static IEnumerable<string> CharacterNames(IReadOnlyList<StoryTextBlock> blocks)
    {
        string[] sentenceWords = ["Một", "Ngày", "Hôm", "Sáng", "Chiều", "Tối", "Sau", "Khi", "Rồi", "Và", "Nhưng",
            "Cuối", "Trong", "Ngoài", "Bỗng", "Đó", "Đoạn", "Ai", "Con", "Các", "Có", "Không", "Cả", "Mọi", "Chúng", "Nó",
            "Bên", "Dưới", "Trên", "Chú", "Bạn", "Cậu", "Cô", "Bác", "Đến", "Bé", "Thế", "Từ", "Mỗi", "Vì", "Vừa", "Thật", "Cùng", "Tất", "Những",
            "The", "An", "It", "They", "He", "She", "We", "Then", "Once", "One", "In", "At", "On", "There", "But", "That", "This"];
        return blocks.SelectMany(b => System.Text.RegularExpressions.Regex.Matches(b.Text, @"\b\p{Lu}\p{Ll}+\b")
                .Select(m => m.Value))
            .Where(word => !sentenceWords.Contains(word, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal);
    }

    public static bool HasTwoJourneys(IReadOnlyList<StoryTextBlock> blocks)
    {
        var names = CharacterNames(blocks).ToArray();
        return names.Any(a => names.Any(b => a != b && blocks.Count(block =>
            LearningArtifactGrounding.ContainsTerm(block.Text, a) && LearningArtifactGrounding.ContainsTerm(block.Text, b)) >= 3));
    }

    private static ListeningInteractionPlan CreateAge10(IReadOnlyList<StoryTextBlock> blocks)
    {
        var slots = Math.Max(0, blocks.Count - 1);
        if (slots == 0) return ListeningInteractionPlan.Empty;
        ListeningInteractionType[] priority = [ListeningInteractionType.LogicPuzzle, ListeningInteractionType.ConsequenceChain,
            ListeningInteractionType.CompareTable, ListeningInteractionType.ProblemPlan, ListeningInteractionType.ParallelTracks];
        var items = priority.Where(type => type != ListeningInteractionType.ParallelTracks || HasTwoJourneys(blocks))
            .Take(slots).Select(type => new ListeningPlanItem(type, 1)).ToArray();
        var dialogue = FindDialogueBlockIds(blocks);
        return new(slots, AssignZones(items, blocks, dialogue, 10), dialogue);
    }

    private static ListeningInteractionPlan CreateAge6(IReadOnlyList<StoryTextBlock> blocks)
    {
        var slots = Math.Max(0, blocks.Count - 1);
        if (slots == 0) return ListeningInteractionPlan.Empty;
        var dialogue = FindDialogueBlockIds(blocks);
        var hasDialogue = dialogue.Count > 0;
        var order = new List<ListeningInteractionType> { ListeningInteractionType.Checkpoint };
        var hasCharacter = HasNamedCharacter(blocks);
        if (hasDialogue && hasCharacter) order.Add(ListeningInteractionType.RolePlay);
        if (hasCharacter) order.Add(ListeningInteractionType.CharacterLetter);
        order.Add(ListeningInteractionType.PicturePrediction);
        if (hasDialogue && hasCharacter) order.Add(ListeningInteractionType.WhoSaidIt);
        var chosen = order.Take(slots).ToList();
        var literals = 1 + (!hasDialogue && slots > chosen.Count ? 1 : 0);
        var items = chosen.Select(type => type == ListeningInteractionType.Checkpoint
            ? new ListeningPlanItem(type, literals) { Kind = CheckpointKind.Literal }
            : new ListeningPlanItem(type, 1)).ToArray();
        return new(slots, AssignZones(items, blocks, dialogue, 6), dialogue);
    }

    private static ListeningInteractionPlan CreateAge7(IReadOnlyList<StoryTextBlock> blocks)
    {
        var slots = Math.Max(0, blocks.Count - 1);
        if (slots == 0) return ListeningInteractionPlan.Empty;
        ListeningInteractionType[] priority = [ListeningInteractionType.PictureSearch, ListeningInteractionType.TrueFalse,
            ListeningInteractionType.SentenceBuilder, ListeningInteractionType.FollowAction, ListeningInteractionType.EventOrdering];
        var items = priority.Where(type => type != ListeningInteractionType.FollowAction || HasNamedCharacter(blocks))
            .Take(slots).Select(type => new ListeningPlanItem(type, 1)).ToArray();
        var dialogue = FindDialogueBlockIds(blocks);
        return new(slots, AssignZones(items, blocks, dialogue, 7), dialogue);
    }

    private static ListeningInteractionPlan CreateAge8(IReadOnlyList<StoryTextBlock> blocks)
    {
        var slots = Math.Max(0, blocks.Count - 1);
        if (slots == 0) return ListeningInteractionPlan.Empty;
        var dialogue = FindDialogueBlockIds(blocks);
        // Không có thoại thì không đọc luân phiên được: thay bằng câu suy luận thứ hai.
        var order = new List<ListeningPlanItem>();
        if (dialogue.Count > 0) order.Add(new(ListeningInteractionType.AlternateReading, 1));
        order.Add(new(ListeningInteractionType.InferenceQuestion, dialogue.Count > 0 ? 1 : Math.Min(2, slots)));
        order.Add(new(ListeningInteractionType.SceneTitle, 1));
        if (HasNamedCharacter(blocks)) order.Add(new(ListeningInteractionType.ThoughtBubble, 1));
        order.Add(new(ListeningInteractionType.CauseEffect, 1));
        var items = new List<ListeningPlanItem>();
        var used = 0;
        foreach (var item in order)
        {
            if (used == slots) break;
            var chosen = item with { Count = Math.Min(item.Count, slots - used) };
            items.Add(chosen);
            used += chosen.Count;
        }
        return new(slots, AssignZones(items, blocks, dialogue, 8), dialogue);
    }

    private static ListeningInteractionPlan CreateAge9(IReadOnlyList<StoryTextBlock> blocks)
    {
        var slots = Math.Max(0, blocks.Count - 1);
        if (slots == 0) return ListeningInteractionPlan.Empty;
        ListeningInteractionType[] priority = [ListeningInteractionType.FindWrongDetail,
            ListeningInteractionType.RelationshipMap, ListeningInteractionType.StoryEditor,
            ListeningInteractionType.CharacterTrial, ListeningInteractionType.WhatIf];
        var items = priority.Where(type => HasNamedCharacter(blocks) ||
                type is not (ListeningInteractionType.RelationshipMap or ListeningInteractionType.CharacterTrial))
            .Take(slots).Select(type => new ListeningPlanItem(type, 1)).ToArray();
        var dialogue = FindDialogueBlockIds(blocks);
        return new(slots, AssignZones(items, blocks, dialogue, 9), dialogue);
    }

    /// <summary>
    /// Chia P1..P(S) (S = số chỗ trống) thành M vùng liền nhau gần bằng nhau, M = số tương tác giữa truyện:
    /// vùng k = đoạn thứ ⌊k·S/M⌋+1 tới ⌊(k+1)·S/M⌋. Loại kén chỗ chọn trước, ưu tiên vùng gần giữa truyện:
    /// RolePlay lấy vùng có thoại, FillBlank lấy vùng có câu đủ ngắn. Checkpoint lấy các vùng còn lại từ đầu truyện,
    /// PicturePrediction lấy vùng muộn nhất để đáp án gần cuối truyện.
    /// </summary>
    private static IReadOnlyList<ListeningPlanItem> AssignZones(
        IReadOnlyList<ListeningPlanItem> items, IReadOnlyList<StoryTextBlock> blocks, IReadOnlyList<string> dialogue, int targetAge)
    {
        var slots = blocks.Count - 1;
        var middle = items.Where(x => !ListeningInteractionRules.IsEndOfStory(x.Type, targetAge)).Sum(x => x.Count);
        var zones = Enumerable.Range(0, middle).Select(k => blocks
            .Skip(k * slots / middle).Take((k + 1) * slots / middle - k * slots / middle).ToArray()).ToArray();
        var free = Enumerable.Range(0, middle).ToList();
        var center = (middle - 1) / 2.0;

        IReadOnlyList<string> Claim(int zone)
        {
            free.Remove(zone);
            return zones[zone].Select(b => b.BlockId).ToArray();
        }
        // Không vùng nào hợp thì vẫn lấy vùng gần giữa nhất; rules sẽ báo lỗi nội dung như trước.
        IReadOnlyList<string> TakeFitting(Func<StoryTextBlock, bool> fits) => Claim(free
            .OrderBy(z => zones[z].Any(fits) ? 0 : 1).ThenBy(z => Math.Abs(z - center)).ThenBy(z => z).First());
        IReadOnlyList<string> TakeEarliest() => Claim(free[0]);
        IReadOnlyList<string> TakeLatest() => Claim(free[^1]);

        var assigned = new Dictionary<ListeningInteractionType, IReadOnlyList<IReadOnlyList<string>>>();
        foreach (var item in items.Where(x => x.Type == ListeningInteractionType.ParallelTracks))
            assigned[item.Type] = [TakeLatest()];
        foreach (var item in items.Where(x => x.Type == ListeningInteractionType.ConsequenceChain))
            assigned[item.Type] = [TakeLatest()];
        foreach (var item in items.Where(x => x.Type == ListeningInteractionType.LogicPuzzle))
            assigned[item.Type] = [TakeFitting(b => System.Text.RegularExpressions.Regex.Matches(b.Text,
                @"(?i)trước|sau|đầu tiên|tiếp theo|cuối cùng|sáng|trưa|chiều|\d+ giờ").Count >= 3)];
        foreach (var item in items.Where(x => x.Type == ListeningInteractionType.CompareTable))
            assigned[item.Type] = [TakeFitting(b => CharacterNames(blocks.Where(block => block.EndOffset <= b.EndOffset).ToArray()).Take(2).Count() >= 2)];
        foreach (var item in items.Where(x => x.Type == ListeningInteractionType.ProblemPlan))
            assigned[item.Type] = [TakeFitting(b => System.Text.RegularExpressions.Regex.IsMatch(b.Text, @"(?i)cần|phải|khó|chỉ|không thể|mục tiêu"))];
        foreach (var item in items.Where(x => x.Type == ListeningInteractionType.RolePlay))
            assigned[item.Type] = [TakeFitting(b => dialogue.Contains(b.BlockId))];
        foreach (var item in items.Where(x => x.Type == ListeningInteractionType.WhoSaidIt))
            assigned[item.Type] = [TakeFitting(b => blocks.Any(d => dialogue.Contains(d.BlockId) && d.EndOffset <= b.EndOffset))];
        foreach (var item in items.Where(x => x.Type == ListeningInteractionType.FillBlank))
            assigned[item.Type] = [TakeFitting(HasShortSentence)];
        foreach (var item in items.Where(x => x.Type == ListeningInteractionType.SentenceBuilder))
            assigned[item.Type] = [TakeFitting(HasShortSentence)];
        foreach (var item in items.Where(x => x.Type == ListeningInteractionType.EventOrdering && targetAge == 7))
            assigned[item.Type] = [TakeLatest()];
        foreach (var item in items.Where(x => x.Type is ListeningInteractionType.Checkpoint or ListeningInteractionType.CharacterLetter))
            assigned[item.Type] = Enumerable.Range(0, item.Count).Select(_ => TakeEarliest()).ToArray();
        foreach (var item in items.Where(x => x.Type == ListeningInteractionType.PicturePrediction))
            assigned[item.Type] = [TakeEarliest()];
        foreach (var item in items.Where(x => x.Type is ListeningInteractionType.PictureSearch or ListeningInteractionType.TrueFalse or ListeningInteractionType.FollowAction))
            assigned[item.Type] = [TakeEarliest()];
        // Tuổi 8: đọc luân phiên cần vùng có thoại; bong bóng suy nghĩ lấy vùng muộn nhất (cao trào cảm xúc); còn lại từ đầu truyện.
        foreach (var item in items.Where(x => x.Type == ListeningInteractionType.AlternateReading))
            assigned[item.Type] = [TakeFitting(b => dialogue.Contains(b.BlockId))];
        foreach (var item in items.Where(x => x.Type == ListeningInteractionType.ThoughtBubble))
            assigned[item.Type] = [TakeLatest()];
        foreach (var item in items.Where(x => x.Type is ListeningInteractionType.InferenceQuestion or ListeningInteractionType.CauseEffect
            or ListeningInteractionType.SceneTitle))
            assigned[item.Type] = Enumerable.Range(0, item.Count).Select(_ => TakeEarliest()).ToArray();

        // Reserve the late decision scenes, then fit the long editing passage and character map.
        foreach (var item in items.Where(x => x.Type == ListeningInteractionType.WhatIf))
            assigned[item.Type] = [TakeLatest()];
        foreach (var item in items.Where(x => x.Type == ListeningInteractionType.CharacterTrial))
            assigned[item.Type] = [TakeLatest()];
        foreach (var item in items.Where(x => x.Type == ListeningInteractionType.StoryEditor))
            assigned[item.Type] = [Claim(free.OrderByDescending(z => zones[z].Max(b => SentenceSplitter.Split(b.Text).Count)).First())];
        foreach (var item in items.Where(x => x.Type == ListeningInteractionType.RelationshipMap))
            assigned[item.Type] = [Claim(free.OrderByDescending(z => zones[z].Max(b =>
                b.Text.Split([' ', '\n', '\r', '.', ',', ':', '!', '?'], StringSplitOptions.RemoveEmptyEntries)
                    .Count(word => char.IsUpper(word[0])))).First())];
        foreach (var item in items.Where(x => x.Type == ListeningInteractionType.FindWrongDetail))
            assigned[item.Type] = [TakeEarliest()];

        return items.Select(x => assigned.TryGetValue(x.Type, out var z) ? x with { Zones = z } : x).ToArray();
    }

    private static bool HasShortSentence(StoryTextBlock block) =>
        block.Text.Split(['.', '!', '?', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(ListeningInteractionRules.CountWords)
            .Any(words => words is > 0 and <= ListeningInteractionRules.FillBlankMaxWords);

    /// <summary>Đoạn có câu thoại (ngoặc kép hoặc dòng mở đầu bằng gạch ngang), trừ đoạn cuối vì không được neo.</summary>
    public static IReadOnlyList<string> FindDialogueBlockIds(IReadOnlyList<StoryTextBlock> blocks) =>
        blocks.Take(Math.Max(0, blocks.Count - 1)).Where(b => HasDialogue(b.Text)).Select(b => b.BlockId).ToArray();

    private static bool HasDialogue(string text) =>
        text.IndexOfAny(['"', '“', '”']) >= 0 ||
        text.Split('\n').Select(line => line.TrimStart()).Any(line => line.Length > 0 && line[0] is '-' or '–' or '—');
}
