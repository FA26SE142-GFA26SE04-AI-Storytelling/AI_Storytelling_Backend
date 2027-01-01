using System.Text.Json;
using System.Text.Json.Serialization;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.StoryReview.DTOs;
using StoryPlatform.Application.Features.StoryReview.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.StoryReview.Services;

/// <summary>Duyệt tương tác lúc nghe (spec mục 6.1). Gói phải được người duyệt bấm xác nhận thì truyện mới được duyệt.</summary>
public sealed partial class StoryReviewService
{
    /// <summary>Required = truyện AI ở chế độ Learning có từ 2 đoạn. Thiếu ngữ cảnh sinh thì Error có mã và gói coi như không đạt.</summary>
    private sealed record ListeningReviewState(bool Required, ListeningScope? Scope, ListeningInspection? Inspection, string? Error)
    {
        public bool Valid => !Required || Inspection is { Valid: true };
        public IReadOnlyList<ListeningScope> Scopes { get; init; } = [];
    }

    public async Task<ListeningReviewDto> GetListeningForReviewAsync(int userId, int storyId, CancellationToken cancellationToken = default)
    {
        var (story, version) = await LoadListeningTargetAsync(userId, storyId, cancellationToken);
        var dto = await ForReviewerAsync(await BuildListeningReviewAsync(story, version, cancellationToken), cancellationToken);
        var packageReviewed = await _unitOfWork.Repository<StoryAuthoringOperation>().ExistsAsync(
            x => x.StoryId == storyId && x.StoryVersionId == version.Id && x.Kind == "package-confirm", cancellationToken);
        return dto with { Reviewed = dto.Reviewed || packageReviewed };
    }

    public Task<ListeningReviewDto> UpdateListeningInteractionAsync(
        int userId, int storyId, int interactionId, UpdateListeningInteractionRequestDto input, CancellationToken cancellationToken = default) =>
        CreatorPublicationGuard.WriteAsync(_unitOfWork, storyId, input.VersionId,
            () => UpdateListeningInteractionCoreAsync(userId, storyId, interactionId, input, cancellationToken), cancellationToken);

    public async Task<bool> CompleteListeningReviewAsync(int userId, int storyId, CancellationToken cancellationToken = default)
    {
        var (story, version) = await LoadListeningTargetAsync(userId, storyId, cancellationToken);
        var state = await InspectListeningAsync(story, version, cancellationToken);
        if (!state.Required) return true;
        if (!state.Valid) throw new ConflictException("LISTENING_PACKAGE_INVALID");
        _reviewCompletionStore?.MarkListeningReviewed(storyId, version.Id, userId);
        return true;
    }

    private async Task<ListeningReviewDto> UpdateListeningInteractionCoreAsync(
        int userId, int storyId, int interactionId, UpdateListeningInteractionRequestDto input, CancellationToken cancellationToken)
    {
        if (input.ExtensionData is { Count: > 0 } || input.Options?.Any(o => o.ExtensionData is { Count: > 0 }) == true)
            throw new BadRequestException("FIELD_NOT_EDITABLE");
        var (story, version) = await LoadListeningTargetAsync(userId, storyId, cancellationToken);
        EnsureContentEditable(story);
        if (version.Id != input.VersionId) throw new ConflictException("STALE_STORY_VERSION");
        var interactionRepo = _unitOfWork.Repository<ListeningInteraction>();
        var optionRepo = _unitOfWork.Repository<ListeningInteractionOption>();
        var interaction = await interactionRepo.FirstOrDefaultAsync(
                x => x.Id == interactionId && x.StoryVersionId == version.Id && x.ParentStoryPackageId == null && x.TargetAge != null && !x.IsDeleted, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("ListeningInteraction", interactionId);
        var options = (await optionRepo.FindAsync(
                x => x.ListeningInteractionId == interaction.Id && !x.IsDeleted, cancellationToken: cancellationToken))
            .OrderBy(x => x.SortOrder).ToList();
        var changes = input.Options ?? [];
        if (changes.Any(change => change.CorrectOrder.HasValue) &&
            (interaction.TargetAge != 10 || interaction.Type is not (ListeningInteractionType.CompareTable or ListeningInteractionType.ConsequenceChain)))
            throw new BadRequestException("FIELD_NOT_EDITABLE");
        if (changes.Select(x => x.Id).Distinct().Count() != changes.Count || changes.Any(c => options.All(o => o.Id != c.Id)))
            throw new BadRequestException("LISTENING_OPTION_NOT_FOUND");
        if (interaction.Type == ListeningInteractionType.RelationshipMap &&
            (changes.Any(change => change.Role.HasValue && change.Role != options.First(option => option.Id == change.Id).Role) ||
             input.Relations is not null && (RelationMap.TryParse(interaction.RelationsJson) is not { } existingMap ||
                 input.Relations.Count != existingMap.Edges.Count ||
                 input.Relations.Where((edge, index) => edge.From != existingMap.Edges[index].From ||
                     edge.To != existingMap.Edges[index].To).Any())))
            throw new BadRequestException("FIELD_NOT_EDITABLE");

        if (interaction.TargetAge == 10 && (changes.Any(change => change.Role.HasValue &&
                change.Role != options.First(option => option.Id == change.Id).Role) ||
            interaction.Type == ListeningInteractionType.ParallelTracks && input.Layout is { } layout &&
                !SameTrackStructure(interaction.LayoutJson, layout)))
            throw new BadRequestException("FIELD_NOT_EDITABLE");

        var scope = await _listening.LoadScopeAsync(story, version, cancellationToken, interaction.TargetAge!.Value);
        var planItem = scope.Plan.Find(interaction.Type)
            ?? throw new ConflictException("LISTENING_TYPE_NOT_IN_PLAN");
        var current = ListeningInteractionMapper.ToDraft(interaction, options, scope.Blocks);
        var byId = changes.ToDictionary(x => x.Id);
        // Áp lên draft để chạy luật trước; không đạt thì không ghi gì vào entity.
        var draft = current with
        {
            BlankIndex = input.BlankIndex ?? current.BlankIndex,
            CharacterName = Edited(input.CharacterName) ?? current.CharacterName,
            SourceQuote = Edited(input.SourceQuote) ?? current.SourceQuote,
            Prompt = Edited(input.Prompt) ?? current.Prompt,
            TargetLabel = Edited(input.TargetLabel) ?? current.TargetLabel,
            AcceptedOrdersJson = input.AcceptedOrders is null ? current.AcceptedOrdersJson : JsonSerializer.Serialize(input.AcceptedOrders),
            LayoutJson = input.Layout is null ? current.LayoutJson : input.Layout.Value.GetRawText(),
            RelationsJson = input.Relations is null ? current.RelationsJson : JsonSerializer.Serialize(new { edges = input.Relations }),
            HiddenWord = Edited(input.HiddenWord) ?? current.HiddenWord,
            Hint = Edited(input.Hint) ?? current.Hint,
            Explanation = Edited(input.Explanation) ?? current.Explanation,
            MatchFeedback = Edited(input.MatchFeedback) ?? current.MatchFeedback,
            NoMatchFeedback = Edited(input.NoMatchFeedback) ?? current.NoMatchFeedback,
            WaitFeedback = Edited(input.WaitFeedback) ?? current.WaitFeedback,
            Options = current.Options.Select((o, i) => byId.TryGetValue(options[i].Id, out var c)
                ? o with { Text = Edited(c.Text) ?? o.Text, Feedback = Edited(c.Feedback) ?? o.Feedback,
                    Counterpoint = Edited(c.Counterpoint) ?? o.Counterpoint,
                    ImageDescription = Edited(c.ImageDescription) ?? o.ImageDescription, IsMatch = c.IsMatch ?? o.IsMatch,
                    Role = c.Role ?? o.Role, CorrectOrder = c.CorrectOrder ?? o.CorrectOrder, Speaker = Edited(c.Speaker) ?? o.Speaker, Emotion = Edited(c.Emotion) ?? o.Emotion }
                : o).ToArray()
        };
        var errors = new List<ListeningValidationError>(EmptyEdits(input));
        var resolved = ListeningInteractionMapper.Resolve([draft], version.Content!, scope.Blocks);
        errors.AddRange(resolved.Errors);
        draft = resolved.Items[0];
        var context = _listening.RuleContext(scope, planItem, []) with { TargetAge = interaction.TargetAge!.Value, Count = 1, Zones = [] };
        errors.AddRange(ListeningInteractionRules.Validate([draft], context));
        if (errors.Count > 0)
            throw new BadRequestException("LISTENING_TEXT_INVALID:" +
                string.Join(';', errors.Distinct().Select(e => e.Field is null ? e.Code : $"{e.Code}@{e.Field}")));

        interaction.Prompt = draft.Prompt;
        var targetLabelChanged = !string.Equals(interaction.TargetLabel, draft.TargetLabel, StringComparison.Ordinal);
        var imageDescriptionChanged = options.Where((option, i) =>
            !string.Equals(option.ImageDescription, draft.Options[i].ImageDescription, StringComparison.Ordinal)).Any();
        // Đổi câu trích có thể đổi sang tranh khác của đoạn; khung cũ không còn đúng.
        var sourceChanged = interaction.SourceStart != draft.SourceStart;
        interaction.TargetLabel = draft.TargetLabel;
        interaction.AcceptedOrdersJson = draft.AcceptedOrdersJson;
        interaction.RelationsJson = draft.RelationsJson;
        interaction.LayoutJson = draft.LayoutJson;
        if (targetLabelChanged || imageDescriptionChanged || sourceChanged)
        {
            interaction.HotspotJson = null;
            interaction.ResetHotspotMisses();
        }
        interaction.BlankIndex = draft.BlankIndex;
        interaction.CharacterName = draft.CharacterName;
        interaction.SourceQuote = draft.SourceQuote;
        interaction.SourceStart = draft.SourceStart;
        interaction.SourceEnd = draft.SourceEnd;
        interaction.Hint = draft.Hint;
        interaction.HiddenWord = draft.HiddenWord;
        interaction.Explanation = draft.Explanation;
        interaction.MatchFeedback = draft.MatchFeedback;
        interaction.NoMatchFeedback = draft.NoMatchFeedback;
        interaction.WaitFeedback = draft.WaitFeedback;
        interactionRepo.Update(interaction);
        for (var i = 0; i < options.Count; i++)
        {
            options[i].Text = draft.Options[i].Text;
            options[i].Feedback = draft.Options[i].Feedback;
            options[i].Counterpoint = draft.Options[i].Counterpoint;
            // Đúng/sai: ImageDescription là tên chi tiết làm bằng chứng trong tranh; đổi tên thì định vị lại.
            if (!string.Equals(options[i].ImageDescription, draft.Options[i].ImageDescription, StringComparison.Ordinal))
            {
                options[i].HotspotJson = null;
                options[i].ResetHotspotMisses();
            }
            options[i].ImageDescription = draft.Options[i].ImageDescription;
            options[i].IsMatch = draft.Options[i].IsMatch;
            options[i].Role = draft.Options[i].Role;
            options[i].CorrectOrder = draft.Options[i].CorrectOrder;
            options[i].Speaker = draft.Options[i].Speaker;
            options[i].Emotion = draft.Options[i].Emotion;
            optionRepo.Update(options[i]);
        }
        await _listening.RetireMediaAsync([interaction.Id], options.Select(x => x.Id).ToArray(), cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        _reviewCompletionStore?.ClearListeningReviewed(storyId, version.Id);
        return await ForReviewerAsync(await BuildListeningReviewAsync(story, version, cancellationToken), cancellationToken);
    }

    /// <summary>Bỏ một loại tương tác khỏi bộ của một tuổi: bé không gặp, truyện vẫn duyệt được. Không gọi AI.</summary>
    public Task<ListeningReviewDto> SkipListeningTypeAsync(int userId, int storyId, ListeningInteractionType type,
        ListeningSkipRequestDto input, CancellationToken cancellationToken = default) =>
        ChangeListeningSkipAsync(userId, storyId, type, input, async version =>
        {
            // Mỗi tuổi phải còn ít nhất một tương tác, như khi bỏ ở bước media.
            if ((await _listening.LoadSavedAsync(version.Id, cancellationToken, targetAge: input.TargetAge)).All(x => x.Type == type))
                throw new ConflictException("LISTENING_INTERACTION_REQUIRED");
            await ListeningSkips.SkipAsync(_unitOfWork, _listening, storyId, version.Id, userId, input.TargetAge, type, cancellationToken);
        }, cancellationToken);

    /// <summary>Đưa loại đã bỏ trở lại với đúng nội dung cũ. Không gọi AI.</summary>
    public Task<ListeningReviewDto> RestoreListeningTypeAsync(int userId, int storyId, ListeningInteractionType type,
        ListeningSkipRequestDto input, CancellationToken cancellationToken = default) =>
        ChangeListeningSkipAsync(userId, storyId, type, input, version =>
            ListeningSkips.RestoreAsync(_unitOfWork, storyId, version.Id, userId, input.TargetAge, type, cancellationToken), cancellationToken);

    private Task<ListeningReviewDto> ChangeListeningSkipAsync(int userId, int storyId, ListeningInteractionType type,
        ListeningSkipRequestDto input, Func<StoryVersion, Task> change, CancellationToken cancellationToken) =>
        CreatorPublicationGuard.WriteAsync(_unitOfWork, storyId, input.VersionId, async () =>
        {
            var (story, version) = await LoadListeningTargetAsync(userId, storyId, cancellationToken);
            EnsureContentEditable(story);
            if (version.Id != input.VersionId) throw new ConflictException("STALE_STORY_VERSION");
            if (story.Source != StorySource.Ai) throw new ConflictException("LISTENING_NOT_SUPPORTED");
            var review = await ForReviewerAsync(await BuildListeningReviewAsync(story, version, cancellationToken), cancellationToken);
            if (review.Plan.All(x => x.TargetAge != input.TargetAge || x.Type != type.ToString()) &&
                review.Skipped.All(x => x.TargetAge != input.TargetAge || x.Type != type.ToString()))
                throw new ConflictException("LISTENING_TYPE_NOT_IN_PLAN");
            await change(version);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            _reviewCompletionStore?.ClearListeningReviewed(storyId, version.Id);
            return await ForReviewerAsync(await BuildListeningReviewAsync(story, version, cancellationToken), cancellationToken);
        }, cancellationToken);

    /// <summary>Gắn bộ đếm sinh lại và các loại đang bỏ cho người duyệt. Bản xem trước công khai không đi qua đây.</summary>
    private async Task<ListeningReviewDto> ForReviewerAsync(ListeningReviewDto dto, CancellationToken ct)
    {
        if (!dto.Required) return dto;
        var skipped = (await ListeningSkips.LoadReviewAsync(_unitOfWork, dto.VersionId, ct))
            .Where(x => dto.Items.All(i => i.TargetAge != x.Age || i.Type != x.Type.ToString()))
            .Select(x => new ListeningSkippedDto(x.Age, x.Type.ToString(), x.InteractionIds.Count > 0, x.BySystem)).ToList();
        dto = dto with { Skipped = skipped };
        return _regenerations is null ? dto : dto with { Regenerations = ToRegenerations(dto.Plan, await _regenerations.GetUsageAsync(dto.StoryId, ct)) };
    }

    internal static IReadOnlyList<ListeningRegenerationDto> ToRegenerations(
        IReadOnlyList<ListeningPlanItemDto> plan, LearningRegenerationUsage usage) =>
        plan.Where(x => x.TargetAge.HasValue).Select(x => (x.Type, Age: x.TargetAge!.Value)).Distinct().Select(x =>
        {
            var counter = usage.For(LearningPart.Listening(Enum.Parse<ListeningInteractionType>(x.Type), x.Age));
            return new ListeningRegenerationDto(x.Type, x.Age, counter.Used, counter.Limit, counter.Remaining);
        }).ToList();

    private async Task<ListeningReviewDto> BuildListeningReviewAsync(Story story, StoryVersion version, CancellationToken ct)
    {
        var state = await InspectListeningAsync(story, version, ct);
        // Một lần tra cảnh cho cả bản, tránh N+1 khi gắn SceneIndex vào từng tương tác.
        var sceneIndexes = (await _unitOfWork.Repository<StoryScene>().FindAsync(x => x.StoryVersionId == version.Id, cancellationToken: ct))
            .ToDictionary(x => x.Id, x => x.SceneIndex);
        return ToListeningReviewDto(story.Id, version.Id, state, sceneIndexes);
    }

    private static JsonElement? ReviewLayout(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { using var doc = JsonDocument.Parse(json); return doc.RootElement.Clone(); }
        catch (JsonException) { return null; }
    }

    private static bool SameTrackStructure(string? currentJson, JsonElement proposed)
    {
        var current = ParallelTracksDefinition.TryParse(currentJson);
        var next = ParallelTracksDefinition.TryParse(proposed.GetRawText());
        if (current?.Tracks is not { Count: 2 } || next?.Tracks is not { Count: 2 } ||
            current.Tracks.Any(track => track is null || track.Events is null || track.Events.Any(e => e is null)) ||
            next.Tracks.Any(track => track is null || track.Events is null || track.Events.Any(e => e is null))) return false;
        return current.Tracks.Zip(next.Tracks).All(pair => pair.First.NodeIndex == pair.Second.NodeIndex &&
            pair.First.Events is not null && pair.Second.Events is not null &&
            pair.First.Events.Select(e => (e.Position, e.CardIndex.HasValue)).SequenceEqual(
                pair.Second.Events.Where(e => e is not null).Select(e => (e.Position, e.CardIndex.HasValue))));
    }

    private static string? Edited(string? value) => value?.Trim();

    // Gửi chuỗi rỗng là xoá chữ; không cho, vì FE dùng null để giữ nguyên.
    private static IEnumerable<ListeningValidationError> EmptyEdits(UpdateListeningInteractionRequestDto input)
    {
        (string Field, string? Value)[] fields =
        [
            ("question", input.Prompt), ("targetLabel", input.TargetLabel), ("hint", input.Hint), ("explanation", input.Explanation),
            ("characterName", input.CharacterName), ("sourceQuote", input.SourceQuote), ("hiddenWord", input.HiddenWord),
            ("matchFeedback", input.MatchFeedback), ("noMatchFeedback", input.NoMatchFeedback), ("waitFeedback", input.WaitFeedback)
        ];
        foreach (var (field, value) in fields)
            if (value is not null && string.IsNullOrWhiteSpace(value)) yield return new("FIELD_EMPTY", null, field);
        foreach (var option in input.Options ?? [])
        {
            if (option.ImageDescription is not null && string.IsNullOrWhiteSpace(option.ImageDescription)) yield return new("FIELD_EMPTY", null, $"options[{option.Id}].imageDescription");
            if (option.Text is not null && string.IsNullOrWhiteSpace(option.Text)) yield return new("FIELD_EMPTY", null, $"options[{option.Id}].text");
            if (option.Feedback is not null && string.IsNullOrWhiteSpace(option.Feedback)) yield return new("FIELD_EMPTY", null, $"options[{option.Id}].feedback");
            if (option.Counterpoint is not null && string.IsNullOrWhiteSpace(option.Counterpoint)) yield return new("FIELD_EMPTY", null, $"options[{option.Id}].counterpoint");
            if (option.Speaker is not null && string.IsNullOrWhiteSpace(option.Speaker)) yield return new("FIELD_EMPTY", null, $"options[{option.Id}].speaker");
            if (option.Emotion is not null && string.IsNullOrWhiteSpace(option.Emotion)) yield return new("FIELD_EMPTY", null, $"options[{option.Id}].emotion");
        }
    }

    private async Task<(Story Story, StoryVersion Version)> LoadListeningTargetAsync(int userId, int storyId, CancellationToken ct)
    {
        await AuthorizeCreatorOperationAsync(userId, storyId, ct);
        await EnsureLearningModeAsync(userId, storyId, ct); // gồm kiểm quyền duyệt (chủ hồ sơ trẻ hoặc creator)
        var story = await _storyRepo.GetByIdAsync(storyId, ct) ?? throw new NotFoundException("Story", storyId);
        var version = await _versionRepo.FirstOrDefaultAsync(v => v.StoryId == storyId && v.IsCurrent, cancellationToken: ct)
            ?? throw new NotFoundException("StoryVersion");
        return (story, version);
    }

    private async Task<ListeningReviewState> InspectListeningAsync(Story story, StoryVersion version, CancellationToken ct)
    {
        // Truyện có sẵn (luồng 2) và ReadingMediaOnly không có tương tác; truyện 1 đoạn có kế hoạch rỗng.
        if (story.Source != StorySource.Ai || story.OutputMode != StoryOutputMode.Learning ||
            !ListeningInteractionGenerator.HasPlan(version.Content, ListeningInteractionGenerator.ToAgeBand(story.AgeBand)))
            return new(false, null, null, null);
        var ages = ListeningAgeSets.RequiredAgesFor(ListeningInteractionGenerator.ToAgeBand(story.AgeBand), story.ListeningTargetAge);
        var scopes = new List<ListeningScope>();
        var items = new List<ListeningSavedItem>();
        var issues = new List<ListeningIssue>();
        foreach (var age in ages)
        {
            ListeningScope scope;
            try { scope = await _listening.LoadScopeAsync(story, version, ct, age); }
            catch (ConflictException ex) { return new(true, null, null, ex.Message); }
            scopes.Add(scope);
            var inspection = await _listening.InspectAsync(scope, ct);
            items.AddRange(inspection.Items.Where(x => x.Interaction.TargetAge == age));
            issues.AddRange(inspection.Issues);
        }
        // Supplemental built sets still pass all validation before the reviewer can confirm them.
        var extraRows = await _unitOfWork.Repository<ListeningInteraction>().FindAsync(
            x => x.StoryVersionId == version.Id && x.ParentStoryPackageId == null && x.TargetAge != null && !x.IsDeleted, cancellationToken: ct);
        var supplementalAges = extraRows.Select(x => x.TargetAge!.Value).Distinct()
            .Where(age => !ages.Contains(age) && ListeningAgeSets.TargetAgesFor(ListeningInteractionGenerator.ToAgeBand(story.AgeBand)).Contains(age))
            .Order().ToArray();
        foreach (var age in supplementalAges)
        {
            ListeningScope scope;
            try { scope = await _listening.LoadScopeAsync(story, version, ct, age); }
            catch (ConflictException ex) { return new(true, null, null, ex.Message); }
            scopes.Add(scope);
            var inspection = await _listening.InspectAsync(scope, ct);
            items.AddRange(inspection.Items.Where(x => x.Interaction.TargetAge == age));
            issues.AddRange(inspection.Issues);
        }
        // Unbuilt future-age content remains visible without becoming a publication requirement.
        var extra = extraRows.Where(x => x.TargetAge.HasValue && !ages.Contains(x.TargetAge.Value) && !supplementalAges.Contains(x.TargetAge.Value)).ToArray();
        if (extra.Length > 0)
        {
            var extraIds = extra.Select(x => x.Id).ToList();
            var options = await _unitOfWork.Repository<ListeningInteractionOption>().FindAsync(
                x => extraIds.Contains(x.ListeningInteractionId) && !x.IsDeleted, cancellationToken: ct);
            foreach (var row in extra)
            {
                var rowOptions = options.Where(x => x.ListeningInteractionId == row.Id).OrderBy(x => x.SortOrder).ToArray();
                var draft = ListeningInteractionMapper.ToDraft(row, rowOptions, scopes[0].Blocks);
                items.Add(new(row, rowOptions, draft, ListeningInteractionRules.CheckStale(draft, 0, version.Content!, scopes[0].Blocks).Count > 0));
            }
        }
        return new(true, scopes.FirstOrDefault(), new(items, issues), null) { Scopes = scopes };
    }

    private ListeningReviewDto ToListeningReviewDto(
        int storyId, int versionId, ListeningReviewState state, IReadOnlyDictionary<int, int> sceneIndexes) => new()
    {
        StoryId = storyId,
        VersionId = versionId,
        Required = state.Required,
        ShortfallReason = state.Scopes.Any(s => s.Plan.ShortfallReason is not null)
            ? string.Join(" ", state.Scopes.Where(s => s.Plan.ShortfallReason is not null)
                .Select(s => $"Tuổi {s.TargetAge}: {s.Plan.ShortfallReason}")) : null,
        Reviewed = _reviewCompletionStore?.IsListeningReviewed(storyId, versionId) ?? false,
        Plan = state.Scopes.SelectMany(s => s.Plan.ItemsWithSaved(state.Inspection?.Items.Where(x => x.Interaction.TargetAge == s.TargetAge)
            .Select(x => x.Interaction.Type).ToHashSet() ?? []).Select(p => new ListeningPlanItemDto { TargetAge = s.TargetAge, Type = p.Type.ToString(), Count = p.Count, Zones = p.Zones })).ToList(),
        Items = state.Inspection?.Items.OrderBy(x => x.Interaction.TargetAge).Select(x => ToListeningItemDto(x, sceneIndexes)).ToList() ?? [],
        AgeSets = state.Inspection?.Items.Where(x => x.Interaction.TargetAge.HasValue).GroupBy(x => x.Interaction.TargetAge!.Value)
            .OrderBy(x => x.Key).Select(g => new ListeningAgeSetReviewDto(g.Key, g.Select(x => ToListeningItemDto(x, sceneIndexes)).ToList())).ToList() ?? [],
        Issues = ListeningIssues(state).ToList()
    };

    private static IEnumerable<ListeningIssueDto> ListeningIssues(ListeningReviewState state) =>
        state.Error is not null
            ? [new ListeningIssueDto { Code = state.Error }]
            : state.Inspection?.Issues.Select(i => new ListeningIssueDto
                { Code = i.Code, Type = i.Type?.ToString(), ItemIndex = i.ItemIndex, Field = i.Field, Message = ListeningInteractionRules.Reason(i.Code, i.Field, i.Type) }) ?? [];

    internal static ListeningInteractionReviewDto ToListeningItemDto(
        ListeningSavedItem item, IReadOnlyDictionary<int, int>? sceneIndexes = null) => new()
    {
        Id = item.Interaction.Id,
        SceneIndex = sceneIndexes is not null && item.Interaction.StorySceneId is { } sceneId
            && sceneIndexes.TryGetValue(sceneId, out var sceneIndex) ? sceneIndex : null,
        TargetAge = item.Interaction.TargetAge,
        BlankIndex = item.Interaction.BlankIndex,
        Type = item.Interaction.Type.ToString(),
        AnchorBlockId = item.Draft.AnchorBlockId,
        AnchorOffset = item.Interaction.AnchorOffset,
        Kind = item.Interaction.Kind?.ToString(),
        Prompt = item.Interaction.Prompt,
        TargetLabel = item.Interaction.TargetLabel,
        Hotspot = HotspotBox.TryParse(item.Interaction.HotspotJson),
        HasValidHotspot = HotspotBox.TryParse(item.Interaction.HotspotJson) is not null,
        AcceptedOrders = SentenceOrders.Parse(item.Interaction.AcceptedOrdersJson),
        Relations = RelationMap.TryParse(item.Interaction.RelationsJson)?.Edges,
        Layout = ReviewLayout(item.Interaction.LayoutJson),
        SourceQuote = item.Interaction.SourceQuote,
        CharacterName = item.Interaction.CharacterName,
        HiddenWord = item.Interaction.HiddenWord,
        Hint = item.Interaction.Hint,
        RevealBlockId = item.Draft.RevealBlockId,
        Explanation = item.Interaction.Explanation,
        MatchFeedback = item.Interaction.MatchFeedback,
        NoMatchFeedback = item.Interaction.NoMatchFeedback,
        WaitFeedback = item.Interaction.WaitFeedback,
        IsStale = item.IsStale,
        Options = item.Options.Select((o, i) => new ListeningOptionReviewDto
        {
            Id = o.Id,
            SortOrder = o.SortOrder,
            Text = o.Text,
            Feedback = o.Feedback,
            Counterpoint = o.Counterpoint,
            IsMatch = o.IsMatch,
            CorrectOrder = o.CorrectOrder,
            BlockId = item.Draft.Options[i].BlockId,
            SourceQuote = o.SourceQuote,
            ImageDescription = o.ImageDescription
            ,Role = o.Role,
            Speaker = item.Options[i].Speaker,
            Emotion = item.Options[i].Emotion
        }).ToList()
    };
    private const string ListeningArtifactPrefix = "listening:";
    // Enum ghi bằng tên để FE xem trước được; đọc lại cùng options này.
    private static readonly JsonSerializerOptions ListeningProposalJsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public async Task<CreateProposalResponseDto> CreateListeningProposalAsync(
        int userId, int storyId, ListeningInteractionType type, CancellationToken cancellationToken = default, int? targetAge = null)
    {
        var (story, version) = await LoadListeningTargetAsync(userId, storyId, cancellationToken);
        EnsureContentEditable(story);
        if (story.Source != StorySource.Ai) throw new ConflictException("LISTENING_NOT_SUPPORTED");
        var ages = ListeningAgeSets.RequiredAgesFor(ListeningInteractionGenerator.ToAgeBand(story.AgeBand), story.ListeningTargetAge);
        if (ages.Count == 0 || targetAge.HasValue && !ListeningAgeSets.TargetAgesFor(ListeningInteractionGenerator.ToAgeBand(story.AgeBand)).Contains(targetAge.Value)) throw new ConflictException("LISTENING_TYPE_NOT_IN_PLAN");
        var age = targetAge ?? ages[0];
        var scope = await _listening.LoadScopeAsync(story, version, cancellationToken, age);
        if (scope.Plan.Find(type) is null) throw new ConflictException("LISTENING_TYPE_NOT_IN_PLAN");
        if (await ListeningSkips.IsReviewSkippedAsync(_unitOfWork, version.Id, age, type, cancellationToken))
            throw new ConflictException("LISTENING_TYPE_SKIPPED");
        return await _regenerations.CountAsync(storyId, userId, LearningPart.Listening(type, age), async () =>
        {
            IReadOnlyList<ListeningInteractionDraft> drafts;
            try
            {
                drafts = (await _listening.GenerateAsync(scope, type, $"listening-review-{storyId}-{Guid.NewGuid():N}", cancellationToken)).Drafts;
            }
            catch (InvalidOperationException ex) when (ex.Message.EndsWith("_VALIDATION_FAILED", StringComparison.Ordinal))
            {
                throw new ConflictException(ex.Message);
            }

            var proposal = new AIProposalDto
            {
                RequestedByUserId = userId,
                StoryId = storyId,
                StoryVersionId = version.Id,
                ArtifactType = ListeningArtifactPrefix + type,
                OperationType = "regenerate",
                OriginalContent = JsonSerializer.SerializeToElement(new { }),
                SuggestedContent = JsonSerializer.SerializeToElement(new { items = drafts }, ListeningProposalJsonOptions),
                Status = "pending",
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddHours(1)
            };
            var proposalId = await _proposalCache.CreateAsync(proposal);
            return new CreateProposalResponseDto { ProposalId = proposalId, Message = "Đã tạo đề xuất tương tác lúc nghe để xem trước." };
        }, cancellationToken);
    }

    public Task ApplyListeningProposalAsync(int userId, AIProposalDto proposal, CancellationToken cancellationToken = default) =>
        CreatorPublicationGuard.WriteAsync(_unitOfWork, proposal.StoryId, proposal.StoryVersionId, async () =>
        {
            await ApplyListeningProposalCoreAsync(userId, proposal, cancellationToken);
            return true;
        }, cancellationToken);

    private async Task ApplyListeningProposalCoreAsync(int userId, AIProposalDto proposal, CancellationToken cancellationToken)
    {
        if (!proposal.ArtifactType.StartsWith(ListeningArtifactPrefix, StringComparison.Ordinal) ||
            !Enum.TryParse<ListeningInteractionType>(proposal.ArtifactType[ListeningArtifactPrefix.Length..], out var type))
            throw new BadRequestException("Loại đề xuất này chưa được hỗ trợ.");
        var (story, version) = await LoadListeningTargetAsync(userId, proposal.StoryId, cancellationToken);
        EnsureContentEditable(story);
        if (version.Id != proposal.StoryVersionId) throw new ConflictException("STALE_PROPOSAL_VERSION");
        var drafts = proposal.SuggestedContent is JsonElement element && element.TryGetProperty("items", out var items)
            ? items.Deserialize<ListeningInteractionDraft[]>(ListeningProposalJsonOptions) ?? []
            : [];
        var age = drafts.FirstOrDefault()?.TargetAge;
        if (age is null || drafts.Any(x => x.TargetAge != age) || !ListeningAgeSets.TargetAgesFor(ListeningInteractionGenerator.ToAgeBand(story.AgeBand)).Contains(age.Value))
            throw new ConflictException("LISTENING_PROPOSAL_INVALID");
        var scope = await _listening.LoadScopeAsync(story, version, cancellationToken, age.Value);
        var planItem = scope.Plan.Find(type) ?? throw new ConflictException("LISTENING_TYPE_NOT_IN_PLAN");
        if (await ListeningSkips.IsReviewSkippedAsync(_unitOfWork, version.Id, age.Value, type, cancellationToken))
            throw new ConflictException("LISTENING_TYPE_SKIPPED"); // bỏ sau khi đề xuất được tạo
        // Gói có thể đã đổi từ lúc tạo đề xuất (loại khác vừa được thay): kiểm lại với neo đang chiếm hiện tại.
        var occupied = (await _listening.LoadSavedAsync(version.Id, cancellationToken, targetAge: age))
            .Where(x => x.TargetAge == age && x.Type != type).Select(x => x.AnchorOffset).ToArray();
        var invalid = drafts.SelectMany((d, i) => ListeningInteractionRules.CheckStale(d, i, version.Content!, scope.Blocks)).Any() ||
                      ListeningInteractionRules.Validate(drafts, _listening.RuleContext(scope, planItem, occupied)).Count > 0;
        if (invalid) throw new ConflictException("LISTENING_PROPOSAL_INVALID");
        await _listening.ReplaceAsync(version.Id, type, drafts, cancellationToken, targetAge: age);
        _reviewCompletionStore?.ClearListeningReviewed(proposal.StoryId, version.Id);
    }
}
