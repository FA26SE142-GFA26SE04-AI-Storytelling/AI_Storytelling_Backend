using System.Text.Json;
using System.Text.RegularExpressions;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

public partial class ParentReadingFeedbackService : IParentReadingFeedbackService
{
    private const int MaxPageSize = 50;

    private readonly IUnitOfWork _unitOfWork;
    private readonly IChildProfileAccessGuard _guard;

    public ParentReadingFeedbackService(IUnitOfWork unitOfWork, IChildProfileAccessGuard guard)
    {
        _unitOfWork = unitOfWork;
        _guard = guard;
    }

    public async Task<PagedResult<ParentReadingFeedbackItemDto>> ListAsync(
        int parentUserId, int childProfileId, ParentReadingFeedbackQueryDto query, CancellationToken ct = default)
    {
        await _guard.EnsureOwnerAsync(childProfileId, parentUserId, ct);
        var unfinished = ParentReadingFeedbackFilter.IsUnfinished(query.Status);
        ParentReadingFeedbackFilter.EnsureRange(query.From, query.To);

        var pageIndex = Math.Max(query.PageIndex, 1);
        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);
        Func<IQueryable<ReadingSession>, IOrderedQueryable<ReadingSession>> orderBy = unfinished
            ? rows => rows.OrderByDescending(session => session.StartedAt).ThenByDescending(session => session.Id)
            : rows => rows.OrderByDescending(session => session.CompletedAt).ThenByDescending(session => session.Id);
        var laterCompleted = unfinished ? await LoadLaterCompletedIdsAsync(childProfileId, query, ct) : [];
        var (sessions, total) = await _unitOfWork.Repository<ReadingSession>().GetPagedAsync(
            pageIndex,
            pageSize,
            ParentReadingFeedbackFilter.Sessions(childProfileId, unfinished, query.From, query.To, query.StoryId, laterCompleted),
            orderBy: orderBy,
            cancellationToken: ct);

        var versionIds = sessions.Where(session => session.StoryVersionId.HasValue)
            .Select(session => session.StoryVersionId!.Value).Distinct().ToList();
        var versions = (await _unitOfWork.Repository<StoryVersion>().FindAsync(
            version => versionIds.Contains(version.Id), cancellationToken: ct)).ToDictionary(version => version.Id);
        var pageCounts = (await _unitOfWork.Repository<StoryScene>().FindAsync(
                scene => versionIds.Contains(scene.StoryVersionId) && !scene.IsDeleted, cancellationToken: ct))
            .GroupBy(scene => scene.StoryVersionId)
            .ToDictionary(group => group.Key, group => group.Count());

        var storyIds = sessions.Select(session => session.StoryId).Distinct().ToList();
        var storySessions = (await _unitOfWork.Repository<ReadingSession>().FindAsync(
                session => session.ChildProfileId == childProfileId
                           && storyIds.Contains(session.StoryId)
                           && !session.IsDeleted,
                cancellationToken: ct)).ToList();
        var childSessionIds = storySessions.Select(session => session.Id).ToList();
        var completedByStory = storySessions
            .Where(session => session.Status == SessionStatus.Completed)
            .GroupBy(session => session.StoryId)
            .ToDictionary(group => group.Key, group => group
                .OrderBy(session => session.CompletedAt).ThenBy(session => session.Id).ToList());
        var quiz = await LoadQuizAsync(versionIds, childSessionIds, ct);

        var sessionIds = sessions.Select(session => session.Id).ToList();
        var conversation = await LoadConversationAnswersAsync(sessionIds, ct);
        var listeningFeedback = await LoadListeningFeedbackAsync(sessionIds, ct);
        var shownListening = await LoadShownListeningAsync(childProfileId, sessions, ct);
        var activity = await LoadActivityLogsAsync(sessionIds, ct);
        var terms = await LoadTermsAsync(activity.Values
            .SelectMany(logs => ReadingActivityTelemetry.CollectedVocabularyIds(logs))
            .Distinct().ToList(), ct);
        var retells = await LoadRetellsAsync(sessionIds, ct);
        var reflections = await LoadReflectionsAsync(sessionIds, ct);
        var favoriteSceneIds = reflections.Values.Where(row => row.FavoriteSceneId.HasValue)
            .Select(row => row.FavoriteSceneId!.Value).Distinct().ToList();
        var favoriteScenes = favoriteSceneIds.Count == 0 ? new Dictionary<int, StoryScene>()
            : (await _unitOfWork.Repository<StoryScene>().FindAsync(
                scene => favoriteSceneIds.Contains(scene.Id), cancellationToken: ct)).ToDictionary(scene => scene.Id);

        var recordingCounts = await LoadReadAloudRecordingCountsAsync(sessionIds, ct);
        var rows = sessions.Select(session =>
        {
            var versionId = session.StoryVersionId;
            var quizCount = quiz.ItemsOf(versionId).Count;
            var runs = quiz.RunsOf(versionId);
            var completedOfStory = completedByStory.GetValueOrDefault(session.StoryId) ?? new List<ReadingSession>();
            var ordinal = completedOfStory.FindIndex(done => done.Id == session.Id);
            var logs = activity.GetValueOrDefault(session.Id) ?? new List<TelemetryLog>();
            return new ParentReadingFeedbackItemDto
            {
                SessionId = session.Id,
                StoryId = session.StoryId,
                Title = versionId.HasValue && versions.TryGetValue(versionId.Value, out var version)
                    ? version.Title
                    : string.Empty,
                CompletedAt = session.CompletedAt,
                Status = session.Status.ToString(),
                StartedAt = session.StartedAt,
                TimeSpentSeconds = session.TimeSpentSeconds,
                PagesCompleted = session.PagesCompleted,
                TotalPages = versionId.HasValue ? pageCounts.GetValueOrDefault(versionId.Value) : 0,
                ReadCount = completedOfStory.Count,
                ReadOrdinal = ordinal < 0 ? null : ordinal + 1,
                LaterCompleted = session.Status != SessionStatus.Completed
                                 && completedOfStory.Any(done => done.CompletedAt > session.StartedAt),
                ReadingMode = session.ReadingMode?.ToString(),
                Feeling = session.Feeling?.ToString(),
                FeelingLabel = session.Feeling.HasValue ? StoryFeelingLabels.Label(session.Feeling.Value) : null,
                Emotions = ChildStoryReflectionService.ToEmotionDtos(reflections.GetValueOrDefault(session.Id)?.Emotions),
                Reflection = reflections.GetValueOrDefault(session.Id) is { FavoriteSceneId: int favoriteId } reflection
                    ? new ParentReflectionBriefDto
                    {
                        FavoriteSceneId = favoriteId,
                        FavoriteSceneIndex = favoriteScenes.TryGetValue(favoriteId, out var favorite) ? favorite.SceneIndex : null,
                        HasNoteText = reflection.NoteText != null,
                        HasNoteRecording = reflection.NoteAudioStoragePath != null
                    }
                    : null,

                QuizTotalQuestions = quizCount,
                QuizBestPercent = quizCount == 0 ? null : QuizRunCalculator.BestPercent(runs, quizCount),
                QuizRunCount = quizCount == 0 ? 0 : runs.Count,
                QuizLatestPercent = quizCount == 0 || runs.Count == 0
                    ? null
                    : QuizRunCalculator.Percent(runs[^1].Correct, quizCount),
                ConversationAnswers = conversation.GetValueOrDefault(session.Id) ?? new(),
                ListeningInteractions = listeningFeedback.GetValueOrDefault(session.Id) ?? [],
                SkippedListeningInteractions = SkippedListening(shownListening.GetValueOrDefault(session.Id),
                    listeningFeedback.GetValueOrDefault(session.Id)),
                ReadAloud = ReadingActivityTelemetry.ReadAloud(logs),
                ReadAloudPractice = ReadingActivityTelemetry.ReadAloudPractice(logs),
                ReadAloudRecordingCount = recordingCounts.GetValueOrDefault(session.Id),
                ExpEarned = ReadingActivityTelemetry.Exp(logs),
                WordsCollected = ReadingActivityTelemetry.CollectedVocabularyIds(logs)
                    .Where(terms.ContainsKey)
                    .Select(id => new ParentCollectedWordDto { VocabularyId = id, Term = terms[id] })
                    .ToList(),
                Retell = retells.GetValueOrDefault(session.Id)
            };
        }).ToList();

        return new PagedResult<ParentReadingFeedbackItemDto>(rows, total, pageIndex, pageSize);
    }

    private async Task<List<int>> LoadLaterCompletedIdsAsync(int childProfileId, ParentReadingFeedbackQueryDto query, CancellationToken ct)
    {
        var repository = _unitOfWork.Repository<ReadingSession>();
        var open = await repository.FindAsync(
            ParentReadingFeedbackFilter.Sessions(childProfileId, true, query.From, query.To, query.StoryId), cancellationToken: ct);
        if (open.Count == 0) return [];
        var storyIds = open.Select(session => session.StoryId).Distinct().ToList();
        var done = await repository.FindAsync(
            session => session.ChildProfileId == childProfileId && storyIds.Contains(session.StoryId)
                       && session.Status == SessionStatus.Completed && !session.IsDeleted, cancellationToken: ct);
        return ParentReadingFeedbackFilter.LaterCompletedIds(open, done);
    }

    private static IReadOnlyList<ParentSkippedListeningDto> SkippedListening(
        IReadOnlyList<ParentSkippedListeningDto>? shown, IReadOnlyList<ParentListeningFeedbackDto>? done) =>
        shown is null ? [] : shown.Where(item => done is null || done.All(x => x.InteractionId != item.InteractionId)).ToList();

    /// <summary>Tương tác bé được hỏi trong từng phiên, dựng bằng đúng bộ nạp + lọc của màn đọc của bé. Nạp một lần cho mỗi (bản truyện, gói phụ huynh).</summary>
    private async Task<Dictionary<int, IReadOnlyList<ParentSkippedListeningDto>>> LoadShownListeningAsync(
        int childProfileId, IReadOnlyList<ReadingSession> sessions, CancellationToken ct)
    {
        var result = new Dictionary<int, IReadOnlyList<ParentSkippedListeningDto>>();
        var profile = await _unitOfWork.Repository<ChildProfile>().GetByIdAsync(childProfileId, ct);
        if (profile is null || profile.IsDeleted) return result;
        // shortcut: dùng tuổi hiện tại của bé (như màn đọc), không phải tuổi lúc đọc phiên đó.
        var childAge = ListeningAgeSets.AgeFor(profile.Age);
        var cache = new Dictionary<(int Version, int? Package), IReadOnlyList<ParentSkippedListeningDto>>();
        foreach (var session in sessions.Where(session => session.StoryVersionId.HasValue))
        {
            var key = (session.StoryVersionId!.Value, session.ParentStoryPackageId);
            if (!cache.TryGetValue(key, out var shown))
                cache[key] = shown = await ShownListeningAsync(session, childAge, ct);
            result[session.Id] = shown;
        }
        return result;
    }

    private async Task<IReadOnlyList<ParentSkippedListeningDto>> ShownListeningAsync(ReadingSession session, int childAge, CancellationToken ct)
    {
        ParentStoryPackage? package;
        // Gói phụ huynh đã thu hồi/không còn hợp lệ thì không dựng được danh sách; không làm hỏng cả trang báo cáo.
        try { package = await ParentStoryPackageReader.ForSessionAsync(_unitOfWork, session, ct); }
        catch (AppException) { return []; }
        var loaded = await ChildListeningCatalog.LoadAsync(_unitOfWork, session, session.StoryVersionId!.Value,
            ChildListeningCatalog.ManifestOf(package), ct);
        var shown = ChildListeningContent.Build(session.Id, childAge, loaded.Scenes, loaded.Segments, loaded.Interactions,
            loaded.Options, loaded.Assets, [], loaded.Beats);
        return shown.Select(pair => (SceneIndex: loaded.Scenes.First(scene => scene.Id == pair.Key).SceneIndex, pair.Value.Interaction))
            .OrderBy(x => x.SceneIndex)
            .Select(x => new ParentSkippedListeningDto(x.Interaction.Id, x.Interaction.Type, x.Interaction.Prompt ?? x.Interaction.Instruction,
                x.Interaction.Graded, (int)x.SceneIndex)).ToList();
    }

    private async Task<Dictionary<int, IReadOnlyList<ParentListeningFeedbackDto>>> LoadListeningFeedbackAsync(List<int> sessionIds, CancellationToken ct)
    {
        if (sessionIds.Count == 0) return new();
        var attempts = await _unitOfWork.Repository<ListeningInteractionAttempt>().FindAsync(
            x => sessionIds.Contains(x.ReadingSessionId) && !x.IsDeleted && !x.IsRedo, cancellationToken: ct);
        var recordings = await _unitOfWork.Repository<ReadAloudRecording>().FindAsync(
            x => sessionIds.Contains(x.ReadingSessionId) && x.ListeningInteractionId != null && !x.IsDeleted, cancellationToken: ct);
        var ids = attempts.Select(x => x.ListeningInteractionId).Concat(recordings.Select(x => x.ListeningInteractionId!.Value)).Distinct().ToList();
        if (ids.Count == 0) return new();
        var interactions = (await _unitOfWork.Repository<ListeningInteraction>().FindAsync(
            x => ids.Contains(x.Id) && x.TargetAge != null, cancellationToken: ct)).ToDictionary(x => x.Id);
        var optionIds = attempts.Where(x => x.SelectedOptionId.HasValue).Select(x => x.SelectedOptionId!.Value)
            .Concat(recordings.Where(x => x.ListeningInteractionOptionId.HasValue).Select(x => x.ListeningInteractionOptionId!.Value)).Distinct().ToList();
        var options = (await _unitOfWork.Repository<ListeningInteractionOption>().FindAsync(
            x => optionIds.Contains(x.Id) || ids.Contains(x.ListeningInteractionId), cancellationToken: ct)).ToDictionary(x => x.Id);
        var result = new Dictionary<int, IReadOnlyList<ParentListeningFeedbackDto>>();
        foreach (var sessionId in sessionIds)
        {
            var sessionAttempts = attempts.Where(x => x.ReadingSessionId == sessionId).ToArray();
            var sessionRecordings = recordings.Where(x => x.ReadingSessionId == sessionId).ToArray();
            var sessionInteractionIds = sessionAttempts.Select(x => x.ListeningInteractionId)
                .Concat(sessionRecordings.Select(x => x.ListeningInteractionId!.Value)).Distinct();
            var feedback = new List<ParentListeningFeedbackDto>();
            foreach (var interactionId in sessionInteractionIds)
            {
                if (!interactions.TryGetValue(interactionId, out var interaction)) continue;
                var choices = sessionAttempts.Where(x => x.ListeningInteractionId == interactionId).OrderBy(x => x.AttemptedAt).ThenBy(x => x.Id).ToArray();
                var recording = sessionRecordings.Where(x => x.ListeningInteractionId == interactionId && x.ListeningInteractionOptionId == null)
                    .OrderByDescending(x => x.RecordedAt).FirstOrDefault();
                var lineRecordings = sessionRecordings.Where(x => x.ListeningInteractionId == interactionId && x.ListeningInteractionOptionId != null)
                    .OrderBy(x => options.TryGetValue(x.ListeningInteractionOptionId!.Value, out var line) ? line.SortOrder : int.MaxValue).ToArray();
                var statuses = ReadJson<string[]>(recording?.WordStatusesJson) ?? [];
                var words = Regex.Matches((interaction.SourceQuote ?? string.Empty).Normalize(), @"[\p{L}\p{N}]+")
                    .Select(match => match.Value).ToArray();
                feedback.Add(new ParentListeningFeedbackDto
                {
                    InteractionId = interactionId, TargetAge = interaction.TargetAge, Type = interaction.Type.ToString(), Prompt = interaction.Prompt,
                    ChoiceCount = choices.Length, Graded = choices.Any(x => x.IsMatch.HasValue),
                    Verdict = ReadFreeField(choices.LastOrDefault()?.AnswerText, "verdict"),
                    ReasonText = choices.LastOrDefault()?.SelectedOptionId is int reasonId && options.TryGetValue(reasonId, out var reason)
                        ? reason.Text : null,
                    FreeText = ReadFreeField(choices.LastOrDefault()?.AnswerText, "freeText"),
                    HasFreeVoice = recording is { TotalCount: 0 } && interaction.Type is
                        ListeningInteractionType.CharacterTrial or ListeningInteractionType.WhatIf,
                    Placements = interaction.Type == ListeningInteractionType.RelationshipMap
                        ? ParentPlacements(interaction, choices.LastOrDefault(), options)
                        : ChildListeningContent.IsAge10Type(interaction.Type) ? ParentAge10Placements(interaction, choices.LastOrDefault(), options) : [],
                    KeptSentences = interaction.Type == ListeningInteractionType.StoryEditor
                        ? (ReadJson<int[]>(choices.LastOrDefault()?.OrderedOptionIdsJson) ?? [])
                            .Where(options.ContainsKey).Select(id => options[id].Text).ToArray() : [],
                    Choices = choices.Select(x => new ParentListeningChoiceDto(x.SelectedOptionId,
                        x.SelectedOptionId is int optionId && options.TryGetValue(optionId, out var option) ? option.Text : x.AnswerText,
                        x.IsMatch, x.AttemptedAt)
                    {
                        Placements = ChildListeningContent.IsAge10Type(interaction.Type) ? ParentAge10Placements(interaction, x, options) : [],
                        Truth = interaction.Type == ListeningInteractionType.TrueFalse && bool.TryParse(x.AnswerText, out var truth) ? truth : null,
                        ActionTargetOptionId = interaction.Type is ListeningInteractionType.FollowAction or ListeningInteractionType.CauseEffect
                            ? ReadJson<Dictionary<string, int>>(x.AnswerText)?.GetValueOrDefault("target") : null,
                        TargetText = interaction.Type is ListeningInteractionType.FollowAction or ListeningInteractionType.CauseEffect &&
                            ReadJson<Dictionary<string, int>>(x.AnswerText)?.GetValueOrDefault("target") is int targetId &&
                            options.TryGetValue(targetId, out var targetOption) ? targetOption.Text : null,
                        OrderedOptionIds = interaction.Type is ListeningInteractionType.EventOrdering or ListeningInteractionType.SentenceBuilder or
                            ListeningInteractionType.ProblemPlan or ListeningInteractionType.ConsequenceChain
                            ? ReadJson<int[]>(x.OrderedOptionIdsJson) : null
                    }).ToArray(),
                    Taps = interaction.Type == ListeningInteractionType.PictureSearch
                        ? choices.Select(x => (Attempt: x, Coordinates: ReadJson<Dictionary<string, double>>(x.AnswerText)))
                            .Where(x => x.Coordinates is not null && x.Coordinates.ContainsKey("x") && x.Coordinates.ContainsKey("y"))
                            .Select(x => new ParentListeningTapDto(x.Coordinates!["x"], x.Coordinates["y"], x.Attempt.IsMatch, x.Attempt.AttemptedAt)).ToArray()
                        : [],
                    Steps = ReadJson<Dictionary<string, string>>(choices.LastOrDefault()?.StepResultsJson) ?? new(),
                    WordStatuses = statuses,
                    UnclearWords = words.Where((_, i) => i < statuses.Length && statuses[i] == "Retry").ToArray(),
                    Speaker = interaction.Type == ListeningInteractionType.AlternateReading ? choices.FirstOrDefault()?.AnswerText : null,
                    Lines = lineRecordings.Where(x => options.ContainsKey(x.ListeningInteractionOptionId!.Value)).Select(x =>
                    {
                        var text = options[x.ListeningInteractionOptionId!.Value].Text;
                        var lineStatuses = ReadJson<string[]>(x.WordStatusesJson) ?? [];
                        var lineWords = Regex.Matches(text.Normalize(), @"[\p{L}\p{N}]+").Select(match => match.Value).ToArray();
                        return new ParentListeningLineDto(x.ListeningInteractionOptionId!.Value, text, lineStatuses,
                            lineWords.Where((_, i) => i < lineStatuses.Length && lineStatuses[i] == "Retry").ToArray(), x.RecordedAt);
                    }).ToArray()
                });
            }
            result[sessionId] = feedback;
        }
        return result;
    }

    private static string? ReadFreeField(string? json, string field)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    private static IReadOnlyList<ParentListeningPlacementDto> ParentPlacements(ListeningInteraction interaction,
        ListeningInteractionAttempt? attempt, IReadOnlyDictionary<int, ListeningInteractionOption> options)
    {
        var map = RelationMap.TryParse(interaction.RelationsJson);
        var placements = ReadJson<List<PlacementDto>>(attempt?.AnswerText);
        if (map is null || placements is null) return [];
        var cards = options.Values.Where(option => option.ListeningInteractionId == interaction.Id &&
            option.Role == ListeningOptionRole.Card).OrderBy(option => option.SortOrder).ToArray();
        var nodes = options.Values.Where(option => option.ListeningInteractionId == interaction.Id &&
            option.Role == ListeningOptionRole.Node).OrderBy(option => option.SortOrder).ToArray();
        string? NodeName(int index) => index >= 0 && index < nodes.Length ? nodes[index].Text : null;
        return placements.Where(value => value.EdgeIndex >= 0 && value.EdgeIndex < map.Edges.Count)
            .Select(value =>
            {
                var cardIndex = Array.FindIndex(cards, card => card.Id == value.CardOptionId);
                return new ParentListeningPlacementDto(value.EdgeIndex, value.CardOptionId,
                    options.TryGetValue(value.CardOptionId, out var card) ? card.Text : null,
                    cardIndex >= 0 && map.Edges[value.EdgeIndex].Accepted.Contains(cardIndex))
                {
                    FromName = NodeName(map.Edges[value.EdgeIndex].From),
                    ToName = NodeName(map.Edges[value.EdgeIndex].To)
                };
            }).ToArray();
    }

    private static IReadOnlyList<ParentListeningPlacementDto> ParentAge10Placements(ListeningInteraction interaction,
        ListeningInteractionAttempt? attempt, IReadOnlyDictionary<int, ListeningInteractionOption> options)
    {
        if (attempt is null || interaction.Type == ListeningInteractionType.LogicPuzzle) return [];
        var placements = ReadJson<List<PlacementDto>>(attempt.AnswerText);
        if (placements is null || placements.Any(p => p is null || string.IsNullOrWhiteSpace(p.SlotKey))) return [];
        var cards = options.Values.Where(o => o.ListeningInteractionId == interaction.Id && o.Role == ListeningOptionRole.Card)
            .OrderBy(o => o.SortOrder).ToArray();
        int Position(string key) => int.TryParse(key.AsSpan(key.LastIndexOf(':') + 1), out var value) ? value : 0;
        var chosen = placements.OrderBy(p => Position(p.SlotKey!)).Select(p => Array.FindIndex(cards, c => c.Id == p.CardOptionId) + 1).ToArray();
        var orders = SentenceOrders.Parse(interaction.AcceptedOrdersJson);
        var planGrade = interaction.Type == ListeningInteractionType.ProblemPlan && orders is not null
            ? PlanGrader.Grade(orders, cards.Select((c, i) => (c, i)).Where(x => x.c.IsMatch).Select(x => x.i + 1).ToHashSet(), chosen) : null;
        var tracks = ParallelTracksDefinition.TryParse(interaction.LayoutJson);
        return placements.Where(p => cards.Any(c => c.Id == p.CardOptionId)).Select(p =>
        {
            var cardIndex = Array.FindIndex(cards, c => c.Id == p.CardOptionId);
            var card = cards[cardIndex];
            var position = Position(p.SlotKey!);
            bool? matched = interaction.Type switch
            {
                ListeningInteractionType.CompareTable => card.CorrectOrder == position,
                ListeningInteractionType.ConsequenceChain => card.IsMatch && card.CorrectOrder == position,
                ListeningInteractionType.ProblemPlan => card.IsMatch && planGrade is not null &&
                    (planGrade.FirstDivergence is null || position - 1 < planGrade.FirstDivergence.Value),
                ListeningInteractionType.ParallelTracks => tracks?.IsValid(2, cards.Length) == true &&
                    tracks.CorrectCards.TryGetValue(p.SlotKey!, out var expected) && expected == cardIndex + 1,
                _ => null
            };
            return new ParentListeningPlacementDto(p.EdgeIndex, card.Id, card.Text, matched)
            {
                SlotKey = p.SlotKey,
                Positive = interaction.Type == ListeningInteractionType.ProblemPlan ? card.Feedback : null,
                Limitation = interaction.Type == ListeningInteractionType.ProblemPlan ? card.Counterpoint : null
            };
        }).ToArray();
    }

    private static T? ReadJson<T>(string? json) where T : class
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<T>(json); }
        catch (JsonException) { return null; }
    }

    // Giữ phần hội thoại cảm xúc/cảm nhận cho các bộ tuổi dùng lại loại này.
    private async Task<Dictionary<int, List<ConversationAnswerDto>>> LoadConversationAnswersAsync(
        List<int> sessionIds, CancellationToken ct)
    {
        if (sessionIds.Count == 0) return new();
        var attempts = await _unitOfWork.Repository<ListeningInteractionAttempt>().FindAsync(
            attempt => sessionIds.Contains(attempt.ReadingSessionId) && attempt.SelectedOptionId != null && !attempt.IsDeleted && !attempt.IsRedo,
            cancellationToken: ct);
        if (attempts.Count == 0) return new();

        var interactionIds = attempts.Select(attempt => attempt.ListeningInteractionId).Distinct().ToList();
        var interactions = (await _unitOfWork.Repository<ListeningInteraction>().FindAsync(
                interaction => interactionIds.Contains(interaction.Id) && !interaction.IsDeleted
                               && interaction.Type == ListeningInteractionType.Checkpoint
                               && (interaction.Kind == CheckpointKind.Emotion || interaction.Kind == CheckpointKind.Opinion),
                cancellationToken: ct))
            .ToDictionary(interaction => interaction.Id);
        var optionIds = attempts.Select(attempt => attempt.SelectedOptionId!.Value).Distinct().ToList();
        var options = (await _unitOfWork.Repository<ListeningInteractionOption>().FindAsync(
                option => optionIds.Contains(option.Id), cancellationToken: ct))
            .ToDictionary(option => option.Id);
        var sceneIds = interactions.Values.Where(interaction => interaction.StorySceneId.HasValue)
            .Select(interaction => interaction.StorySceneId!.Value).Distinct().ToList();
        var scenes = (await _unitOfWork.Repository<StoryScene>().FindAsync(
                scene => sceneIds.Contains(scene.Id), cancellationToken: ct))
            .ToDictionary(scene => scene.Id);

        return attempts
            .Where(attempt => interactions.ContainsKey(attempt.ListeningInteractionId)
                              && options.ContainsKey(attempt.SelectedOptionId!.Value))
            .OrderBy(attempt => attempt.AttemptedAt).ThenBy(attempt => attempt.Id)
            .GroupBy(attempt => attempt.ReadingSessionId)
            .ToDictionary(group => group.Key, group => group.Select(attempt =>
            {
                var interaction = interactions[attempt.ListeningInteractionId];
                return new ConversationAnswerDto
                {
                    Question = interaction.Prompt ?? string.Empty,
                    Kind = interaction.Kind!.Value.ToString(),
                    AnswerText = options[attempt.SelectedOptionId!.Value].Text,
                    SceneIndex = interaction.StorySceneId is int sceneId && scenes.TryGetValue(sceneId, out var scene)
                        ? scene.SceneIndex : null,
                    AnsweredAt = attempt.AttemptedAt
                };
            }).ToList());
    }
}
