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
        if (!ListeningAgeSets.HasOwnSet(targetAge)) return plan;
        // Bỏ loại truyện không làm được (thiếu nhân vật, thiếu lượt thoại, thiếu câu ngắn) sau khi đã chia vùng: các loại còn lại giữ nguyên vùng nên truyện đã tạo dở hoặc đã xong không lệch chỗ.
        var characters = StoryCharacterNames.Find(blocks);
        var feasible = plan.Items.ToLookup(item => IsFeasible(item, characters, blocks));
        plan = plan with { Items = feasible[true].ToArray(), Optional = feasible[false].ToArray() };
        // Truyện quá ngắn chỉ có chỗ cho "Đọc luân phiên": hỏi một câu suy luận thay vào, vì kế hoạch rỗng làm job nghe dừng hẳn.
        if (plan.Items.Count == 0 && plan.Optional.FirstOrDefault(x => x.Type == ListeningInteractionType.AlternateReading) is { } only)
            plan = plan with { Items = [only with { Type = ListeningInteractionType.InferenceQuestion }] };
        var advice = Advice(targetAge, plan, blocks, characters);
        return advice is null ? plan : plan with { ShortfallReason = advice };
    }

    /// <summary>Loại đã đủ điều kiện ở bước chọn có thật sự làm được với nhân vật và vùng được giao không.</summary>
    private static bool IsFeasible(ListeningPlanItem item, IReadOnlyList<IReadOnlyList<string>> characters, IReadOnlyList<StoryTextBlock> blocks) =>
        item.Type switch
        {
            ListeningInteractionType.RelationshipMap => CanMapRelationships(characters,
                blocks.TakeWhile(block => block.BlockId != item.Zones[^1][^1]).Append(blocks.First(block => block.BlockId == item.Zones[^1][^1])).ToArray()),
            ListeningInteractionType.ParallelTracks => HasTwoJourneys(characters, blocks),
            ListeningInteractionType.WhoSaidIt => !HasOneSpeakerOnly(characters, blocks),
            // AI chỉ được lấy các lượt thoại trong một đoạn của vùng; thiếu lượt hoặc lượt nào cũng quá dài thì lần thử nào cũng bị loại.
            ListeningInteractionType.AlternateReading => !HasOneSpeakerOnly(characters, blocks) && item.Zones.SelectMany(zone => zone)
                .Any(id => ReadableLineCount(blocks.First(block => block.BlockId == id).Text) >= ListeningInteractionRules.AlternateMinLines),
            // Truyện không có câu đủ ngắn trước điểm dừng thì AI phải tự cắt câu dài và dễ bị loại mãi, làm truyện kẹt ở bước học liệu.
            ListeningInteractionType.SentenceBuilder => ListeningInteractionAiMapper.SentenceCandidates(blocks, item.Zones).Count > 0,
            _ => true
        };

    // Sơ đồ có 3 đường nối khác nhau nên cần ít nhất 3 nhân vật đã xuất hiện và 2 cặp từng ở cùng một đoạn (một cặp chỉ cho 2 chiều).
    private static bool CanMapRelationships(IReadOnlyList<IReadOnlyList<string>> characters, IReadOnlyList<StoryTextBlock> heard)
    {
        var met = characters.Where(x => heard.Any(block => StoryCharacterNames.AppearsIn(x, block.Text))).ToArray();
        return met.Length >= 3 && StoryCharacterNames.PairsTogether(met, heard) >= 2;
    }

    // Người nói có thể không có tên riêng ("mẹ", "cô giáo") nên chỉ kết luận khi truyện có đúng một tên và không có vai nào như vậy.
    private static bool HasOneSpeakerOnly(IReadOnlyList<IReadOnlyList<string>> characters, IReadOnlyList<StoryTextBlock> blocks) =>
        characters.Count == 1 && !blocks.Any(block => UnnamedSpeaker.IsMatch(block.Text));

    private static readonly System.Text.RegularExpressions.Regex UnnamedSpeaker = new(
        @"(?<![\p{L}])(mẹ|má|bố|cha|ông|bà|thầy|cô giáo|anh trai|chị gái|em trai|em gái|ba (?:nói|hỏi|đáp|bảo|ơi))(?![\p{L}])",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // Năm loại của từng tuổi theo thứ tự ưu tiên; dùng để báo loại nào chưa có và cần thêm gì vào truyện.
    private static readonly IReadOnlyDictionary<int, ListeningInteractionType[]> SetTypes = new Dictionary<int, ListeningInteractionType[]>
    {
        [6] = [ListeningInteractionType.Checkpoint, ListeningInteractionType.RolePlay, ListeningInteractionType.CharacterLetter,
            ListeningInteractionType.PicturePrediction, ListeningInteractionType.WhoSaidIt],
        [7] = [ListeningInteractionType.PictureSearch, ListeningInteractionType.TrueFalse, ListeningInteractionType.SentenceBuilder,
            ListeningInteractionType.FollowAction, ListeningInteractionType.EventOrdering],
        [8] = [ListeningInteractionType.AlternateReading, ListeningInteractionType.InferenceQuestion, ListeningInteractionType.SceneTitle,
            ListeningInteractionType.ThoughtBubble, ListeningInteractionType.CauseEffect],
        [9] = [ListeningInteractionType.FindWrongDetail, ListeningInteractionType.RelationshipMap, ListeningInteractionType.StoryEditor,
            ListeningInteractionType.CharacterTrial, ListeningInteractionType.WhatIf],
        [10] = [ListeningInteractionType.LogicPuzzle, ListeningInteractionType.ConsequenceChain, ListeningInteractionType.CompareTable,
            ListeningInteractionType.ProblemPlan, ListeningInteractionType.ParallelTracks]
    };

    /// <summary>Số loại tương tác của bộ đầy đủ cho một tuổi (0 nếu tuổi chưa có bộ riêng).</summary>
    public static int SetSize(int targetAge) => SetTypes.TryGetValue(targetAge, out var types) ? types.Length : 0;

    /// <summary>
    /// Truyện tự viết tạo được bộ nghe khi đủ đoạn cho bộ đầy đủ. Đếm theo đoạn vì loại thiếu điều kiện có thể không được xếp vào
    /// kế hoạch ngay từ đầu; loại truyện không làm được thì bỏ qua.
    /// </summary>
    public static bool HasRoomForFullSet(IReadOnlyList<StoryTextBlock> blocks, ListeningInteractionPlan plan) =>
        blocks.Count >= FullSetBlockCount && plan.Items.Count > 0;

    /// <summary>Loại này có thuộc bộ của tuổi không, kể cả khi truyện hiện không đủ điều kiện để có nó.</summary>
    public static bool BelongsToSet(int targetAge, ListeningInteractionType type) =>
        SetTypes.TryGetValue(targetAge, out var types) && types.Contains(type);

    private static readonly IReadOnlyDictionary<ListeningInteractionType, string> TypeLabels = new Dictionary<ListeningInteractionType, string>
    {
        [ListeningInteractionType.RolePlay] = "Nhập vai", [ListeningInteractionType.WhoSaidIt] = "Ai đã nói câu này",
        [ListeningInteractionType.CharacterLetter] = "Chữ cái trong tên nhân vật", [ListeningInteractionType.FollowAction] = "Làm theo lời kể",
        [ListeningInteractionType.SentenceBuilder] = "Ghép từ thành câu",
        [ListeningInteractionType.AlternateReading] = "Đọc luân phiên", [ListeningInteractionType.ThoughtBubble] = "Bong bóng suy nghĩ",
        [ListeningInteractionType.RelationshipMap] = "Sơ đồ quan hệ nhân vật", [ListeningInteractionType.CharacterTrial] = "Phiên tòa nhân vật",
        [ListeningInteractionType.ParallelTracks] = "Ghép các tuyến truyện"
    };

    /// <summary>
    /// Lời nhắn cho người tạo truyện: truyện ít đoạn thì nói cần mấy đoạn; loại nào chưa có vì truyện thiếu thoại hoặc nhân vật thì nói
    /// cần thêm gì để có loại đó, và nếu không thêm thì bộ sẽ không có loại đó. Null khi bộ đủ và không thiếu loại nào.
    /// </summary>
    private static string? Advice(int targetAge, ListeningInteractionPlan plan, IReadOnlyList<StoryTextBlock> blocks,
        IReadOnlyList<IReadOnlyList<string>> characters)
    {
        var parts = new List<string>();
        if (blocks.Count < FullSetBlockCount)
            parts.Add($"Truyện có {blocks.Count} đoạn nên chỉ đủ chỗ cho {Math.Max(0, blocks.Count - 1)} tương tác. Muốn đủ 5 tương tác, hãy viết ít nhất {FullSetBlockCount} đoạn.");
        var present = plan.Items.Select(x => x.Type).ToHashSet();
        var unmet = SetTypes[targetAge].Where(type => !present.Contains(type))
            .Select(type => (Type: type, Need: UnmetRequirement(type, plan, blocks, characters)))
            .Where(x => x.Need is not null)
            .GroupBy(x => x.Need!, x => TypeLabels.GetValueOrDefault(x.Type, x.Type.ToString()));
        foreach (var group in unmet)
        {
            var labels = group.ToArray();
            parts.Add($"Muốn có {(labels.Length > 1 ? "các tương tác" : "tương tác")} {string.Join(" và ", labels.Select(x => $"“{x}”"))}: {group.Key}. " +
                $"Nếu không thêm thì bộ sẽ không có {(labels.Length > 1 ? "các tương tác này" : "tương tác này")}.");
        }
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    // Điều truyện còn thiếu để loại này được đưa vào kế hoạch; null khi truyện đã đủ điều kiện của loại đó.
    private static string? UnmetRequirement(ListeningInteractionType type, ListeningInteractionPlan plan, IReadOnlyList<StoryTextBlock> blocks,
        IReadOnlyList<IReadOnlyList<string>> characters)
    {
        var dialogue = FindDialogueBlockIds(blocks).Count > 0;
        var named = CharacterNames(blocks).Count();
        return type switch
        {
            ListeningInteractionType.RolePlay or ListeningInteractionType.WhoSaidIt =>
                !dialogue ? "hãy thêm lời thoại trong dấu ngoặc kép (nằm ở đoạn không phải đoạn cuối)" :
                named == 0 ? "hãy thêm nhân vật có tên (viết hoa) vào truyện" :
                type == ListeningInteractionType.WhoSaidIt && HasOneSpeakerOnly(characters, blocks) ? SecondSpeakerNeed : null,
            ListeningInteractionType.AlternateReading =>
                !dialogue ? "hãy thêm lời thoại trong dấu ngoặc kép giữa hai nhân vật (nằm ở đoạn không phải đoạn cuối)" :
                HasOneSpeakerOnly(characters, blocks) ? SecondSpeakerNeed : MoreLinesNeed(plan, blocks),
            ListeningInteractionType.SentenceBuilder => plan.Optional.Any(x => x.Type == type)
                ? $"hãy thêm vào nửa đầu truyện một câu kể ngắn từ 3 đến {ListeningInteractionRules.SentenceMaxWords} chữ" : null,
            ListeningInteractionType.CharacterLetter or ListeningInteractionType.FollowAction or ListeningInteractionType.ThoughtBubble
                or ListeningInteractionType.CharacterTrial => named == 0 ? "hãy thêm nhân vật có tên (viết hoa) vào truyện" : null,
            ListeningInteractionType.RelationshipMap => characters.Count < 3 ? "truyện cần ít nhất 3 nhân vật có tên (viết hoa)" :
                CanMapRelationships(characters, blocks.Take(Math.Max(1, blocks.Count / 2)).ToArray()) ? null
                    : "hãy để ít nhất 3 nhân vật có tên gặp nhau ngay từ nửa đầu truyện",
            ListeningInteractionType.ParallelTracks => HasTwoJourneys(characters, blocks) ? null : "hãy để hai nhân vật có tên cùng xuất hiện trong ít nhất 3 đoạn, mỗi người có hành trình riêng",
            _ => null
        };
    }

    private static string? MoreLinesNeed(ListeningInteractionPlan plan, IReadOnlyList<StoryTextBlock> blocks)
    {
        if (plan.Optional.FirstOrDefault(x => x.Type == ListeningInteractionType.AlternateReading) is not { } dropped) return null;
        var zone = dropped.Zones.SelectMany(x => x).ToArray();
        var target = zone.FirstOrDefault(plan.DialogueBlockIds.Contains) ?? zone[0];
        var number = blocks.TakeWhile(block => block.BlockId != target).Count() + 1;
        return $"hãy thêm vào đoạn {number} ít nhất hai câu thoại ngắn (không quá {ListeningInteractionRules.AlternateLineMaxWords} chữ) trong dấu ngoặc kép của hai nhân vật";
    }

    private const string SecondSpeakerNeed = "hãy thêm nhân vật thứ hai có lời thoại vào truyện";

    // Dấu hiệu tên viết hoa trong văn bản tiếng Việt; bỏ các từ mở câu thông dụng.
    private static bool HasNamedCharacter(IReadOnlyList<StoryTextBlock> blocks) => CharacterNames(blocks).Any();

    public static IEnumerable<string> CharacterNames(IReadOnlyList<StoryTextBlock> blocks)
    {
        return blocks.SelectMany(b => System.Text.RegularExpressions.Regex.Matches(b.Text, @"\b\p{Lu}\p{Ll}+\b")
                .Select(m => m.Value))
            .Where(word => !StoryCharacterNames.SentenceWords.Contains(word, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal);
    }

    public static bool HasTwoJourneys(IReadOnlyList<StoryTextBlock> blocks) => HasTwoJourneys(StoryCharacterNames.Find(blocks), blocks);

    private static bool HasTwoJourneys(IReadOnlyList<IReadOnlyList<string>> characters, IReadOnlyList<StoryTextBlock> blocks) =>
        StoryCharacterNames.PairsTogether(characters, blocks, minimumBlocks: 3) > 0;

    // Điều kiện chọn rộng của bước chia vùng; loại thiếu nhân vật thật bị bỏ sau đó mà không làm lệch vùng của loại khác.
    private static bool MayHaveTwoJourneys(IReadOnlyList<StoryTextBlock> blocks)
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
        var items = priority.Where(type => type != ListeningInteractionType.ParallelTracks || MayHaveTwoJourneys(blocks))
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
        // Sơ đồ quan hệ cần 3–4 nhân vật; Phiên tòa nhân vật cần ít nhất một nhân vật có tên.
        var names = CharacterNames(blocks).Count();
        var items = priority.Where(type => type switch
            {
                ListeningInteractionType.RelationshipMap => names >= 3,
                ListeningInteractionType.CharacterTrial => names >= 1,
                _ => true
            })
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
        // Đọc luân phiên muốn đủ 4 lượt thoại: ưu tiên vùng có đoạn thoại từ 4 câu trở lên, rồi vùng có thoại, rồi vùng gần giữa nhất.
        IReadOnlyList<string> TakeBestDialogue() => Claim(free
            .OrderBy(z => zones[z].Any(b => dialogue.Contains(b.BlockId) && DialogueLineCount(b.Text) >= AlternateWantedLines) ? 0
                : zones[z].Any(b => dialogue.Contains(b.BlockId)) ? 1 : 2)
            .ThenBy(z => Math.Abs(z - center)).ThenBy(z => z).First());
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
            assigned[item.Type] = [TakeBestDialogue()];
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

    private const int AlternateWantedLines = 4;

    /// <summary>Số lượt thoại trong một đoạn: mỗi cặp ngoặc kép và mỗi dòng mở đầu bằng gạch ngang tính một lượt.</summary>
    public static int DialogueLineCount(string text) => DialogueLines(text).Count();

    // Lượt thoại bé đọc được: cả lượt hoặc ít nhất một câu trong đó không quá số chữ của một dòng đọc luân phiên.
    private static int ReadableLineCount(string text) => DialogueLines(text).Count(line =>
        line.Split(['.', '!', '?', '…'], StringSplitOptions.RemoveEmptyEntries).Select(ListeningInteractionRules.CountWords)
            .Any(words => words is > 0 and <= ListeningInteractionRules.AlternateLineMaxWords));

    private static IEnumerable<string> DialogueLines(string text) =>
        System.Text.RegularExpressions.Regex.Matches(text, "[“\"]([^”\"\n]+)[”\"]").Select(match => match.Groups[1].Value)
            .Concat(text.Split('\n').Select(line => line.TrimStart()).Where(line => line.Length > 0 && (line[0] is '-' or '–' or '—')).Select(line => line[1..]));

    public static bool HasDialogue(string text) =>
        text.IndexOfAny(['"', '“', '”']) >= 0 ||
        text.Split('\n').Select(line => line.TrimStart()).Any(line => line.Length > 0 && line[0] is '-' or '–' or '—');
}
