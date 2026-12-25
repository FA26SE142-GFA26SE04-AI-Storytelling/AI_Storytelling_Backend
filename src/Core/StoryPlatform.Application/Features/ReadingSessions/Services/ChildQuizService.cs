using StoryPlatform.Application.Features.ParentAuthoring;
using System.Text.Json;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

public class ChildQuizService : IChildQuizService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IChildRewardService _rewards;
    private readonly IChildMediaUrlSigner? _mediaUrls;

    public ChildQuizService(IUnitOfWork unitOfWork, IChildRewardService rewards, IChildMediaUrlSigner? mediaUrls = null)
    {
        _unitOfWork = unitOfWork;
        _rewards = rewards;
        _mediaUrls = mediaUrls;
    }

    public async Task<QuizDto> GetQuizAsync(int childProfileId, int sessionId, CancellationToken ct = default)
    {
        var context = await LoadAsync(childProfileId, sessionId, ct);
        var runs = QuizRunCalculator.Split(context.Attempts);
        var audio = await LoadAudioAsync(context.Items, ct);
        // Lời khen, động viên và gợi ý được ký khi bé trả lời.
        var link = await SignAsync(audio
            .Where(pair => pair.Key.Key is not (QuizAudioParts.Correct or QuizAudioParts.NotMatched or QuizAudioParts.Hint))
            .Select(pair => pair.Value).ToList(), ct);
        return new QuizDto
        {
            SessionId = context.Session.Id,
            TotalQuestions = context.Items.Count,
            BestPercent = QuizRunCalculator.BestPercent(runs, context.Items.Count),
            Questions = context.Items.Select(item =>
            {
                var choices = QuizRules.ParseChoices(item.Type, item.Choices).ToList();
                audio.TryGetValue((item.Id, QuizAudioParts.Question), out var question);
                return new QuizQuestionDto
                {
                    QuizItemId = item.Id,
                    Type = item.Type.ToString(),
                    Question = item.Question,
                    Choices = choices,
                    QuestionAudioUrl = link(question?.Url),
                    QuestionWordTimings = WordTimingsOf(question),
                    ChoiceAudios = Enumerable.Range(0, choices.Count)
                        .Where(index => audio.ContainsKey((item.Id, QuizAudioParts.ChoiceKey(index))))
                        .Select(index => new QuizChoiceAudioDto
                        {
                            Index = index,
                            AudioUrl = link(audio[(item.Id, QuizAudioParts.ChoiceKey(index))].Url) ?? string.Empty,
                            WordTimings = WordTimingsOf(audio[(item.Id, QuizAudioParts.ChoiceKey(index))])
                        })
                        .Where(choice => choice.AudioUrl.Length > 0).ToList()
                };
            }).ToList()
        };
    }

    public async Task<QuizAnswerResultDto> SubmitAnswerAsync(
        int childProfileId, int sessionId, SubmitQuizAnswerRequestDto request, CancellationToken ct = default)
    {
        var answer = request.Answer?.Trim();
        if (string.IsNullOrEmpty(answer) || answer.Length > ChildQuizPolicy.MaxAnswerLength)
        {
            throw new BadRequestException(ChildQuizPolicy.BlankAnswerMessage);
        }

        var preview = await LoadAsync(childProfileId, sessionId, ct);
        if (!preview.Items.Any(value => value.Id == request.QuizItemId))
        {
            throw new NotFoundException("Câu hỏi", request.QuizItemId);
        }

        QuizAnswerResultDto result;
        List<MediaAsset> spoken;
        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            // Cùng khóa theo truyện với ChildReadingService để hai thiết bị không làm hỏng lịch sử.
            await _unitOfWork.AcquireTransactionLockAsync(preview.Session.StoryId, ct);
            var context = await LoadAsync(childProfileId, sessionId, ct);
            var item = context.Items.FirstOrDefault(value => value.Id == request.QuizItemId)
                       ?? throw new NotFoundException("Câu hỏi", request.QuizItemId);
            var isCorrect = QuizRules.IsCorrect(item.Type, item.CorrectAnswer, answer);

            var last = context.Attempts.LastOrDefault();
            var isDoubleTap = last != null
                              && last.ReadingSessionId == context.Session.Id
                              && last.QuizItemId == item.Id
                              && string.Equals(last.AnswerGiven, answer, StringComparison.Ordinal)
                              && DateTime.UtcNow - last.AnsweredAt < ChildQuizPolicy.DoubleTapWindow;
            // Thử lại sau gợi ý không lưu gì: phần trăm, EXP và lịch sử chỉ theo câu trả lời đầu tiên của lần làm này.
            // Câu chưa trả lời trong lần làm này thì vẫn là câu trả lời đầu, dù máy khách gửi IsRetry.
            var isRetry = request.IsRetry && QuizRunCalculator.AnsweredInCurrentRun(context.Attempts, item.Id);
            IReadOnlyList<QuizAttempt> attempts = context.Attempts;
            var reward = RewardOutcome.None;
            if (!isDoubleTap && !isRetry)
            {
                // Câu này đã từng được trả lời đúng ở bất kỳ lần nào trước đó chưa (chống "cày" EXP).
                var firstTimeCorrect = isCorrect
                                       && !context.Attempts.Any(past => past.QuizItemId == item.Id && past.IsCorrect == true);
                var attempt = await _unitOfWork.Repository<QuizAttempt>().AddAsync(new QuizAttempt
                {
                    ReadingSessionId = context.Session.Id,
                    QuizItemId = item.Id,
                    AnswerGiven = answer,
                    IsCorrect = isCorrect,
                    AnsweredAt = DateTime.UtcNow
                }, ct);
                attempts = context.Attempts.Append(attempt).ToList();
                await AddTelemetryAsync(context.Session.Id, TelemetryEventType.QuizAnswered,
                    new { quizItemId = item.Id, isCorrect }, ct);

                var afterRuns = QuizRunCalculator.Split(attempts);
                var perfectRunJustCompleted = false;
                if (afterRuns.Count > 0 && afterRuns[^1].Answered == context.Items.Count)
                {
                    var finished = afterRuns[^1];
                    perfectRunJustCompleted = finished.Correct == context.Items.Count;
                    await AddTelemetryAsync(context.Session.Id, TelemetryEventType.QuizCompleted,
                        new
                        {
                            correct = finished.Correct,
                            total = context.Items.Count,
                            percent = QuizRunCalculator.Percent(finished.Correct, context.Items.Count)
                        }, ct);
                }

                reward = await _rewards.OnQuizAnsweredAsync(
                    context.Session, firstTimeCorrect, perfectRunJustCompleted, ct);
                await _unitOfWork.SaveChangesAsync(ct);
            }

            await _unitOfWork.CommitTransactionAsync(ct);
            await _rewards.PublishBadgeNoticesAsync(ct);

            var runs = QuizRunCalculator.Split(attempts);
            var current = runs.Count == 0 ? new QuizRun(0, 0) : runs[^1];
            var shownCorrect = isDoubleTap && !isRetry ? last!.IsCorrect == true : isCorrect;
            var feedbackKey = shownCorrect ? QuizAudioParts.Correct : QuizAudioParts.NotMatched;
            var audio = await LoadAudioAsync([item], ct);
            audio.TryGetValue((item.Id, feedbackKey), out var feedbackAudio);
            var hint = shownCorrect ? null : QuizAudioParts.ApprovedHint(item);
            spoken = audio.Values.ToList();
            result = new QuizAnswerResultDto
            {
                QuizItemId = item.Id,
                IsCorrect = shownCorrect,
                Feedback = shownCorrect ? ChildQuizPolicy.CorrectFeedback : ChildQuizPolicy.NotMatchedFeedback,
                Hint = hint,
                HintAudioUrl = hint is null ? null : audio.GetValueOrDefault((item.Id, QuizAudioParts.Hint))?.Url,
                FeedbackAudioUrl = feedbackAudio?.Url,
                FeedbackWordTimings = WordTimingsOf(feedbackAudio),
                RunCompleted = context.Items.Count > 0 && current.Answered == context.Items.Count,
                CurrentPercent = QuizRunCalculator.Percent(current.Correct, context.Items.Count),
                BestPercent = QuizRunCalculator.BestPercent(runs, context.Items.Count),
                ExpGained = reward.ExpGained,
                NewBadges = reward.NewBadgeCodes.ToList()
            };
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }

        // Câu trả lời đã lưu: không ký được link thì chỉ thiếu tiếng, không báo lỗi cho bé.
        try
        {
            var link = await SignAsync(spoken, ct);
            (result.FeedbackAudioUrl, result.HintAudioUrl) = (link(result.FeedbackAudioUrl), link(result.HintAudioUrl));
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            (result.FeedbackAudioUrl, result.HintAudioUrl) = (null, null);
        }
        return result;
    }

    public async Task<QuizResultDto> GetResultAsync(int childProfileId, int sessionId, CancellationToken ct = default)
    {
        var context = await LoadAsync(childProfileId, sessionId, ct);
        var runs = QuizRunCalculator.Split(context.Attempts);
        var current = runs.Count == 0 ? new QuizRun(0, 0) : runs[^1];
        var total = context.Items.Count;
        return new QuizResultDto
        {
            SessionId = context.Session.Id,
            TotalQuestions = total,
            Answered = current.Answered,
            Correct = current.Correct,
            CurrentPercent = QuizRunCalculator.Percent(current.Correct, total),
            BestPercent = QuizRunCalculator.BestPercent(runs, total),
            RunCompleted = total > 0 && current.Answered == total
        };
    }

    /// <summary>Hàm đổi đường dẫn trong kho sang link nghe được, ưu tiên bản nhẹ.</summary>
    private async Task<Func<string?, string?>> SignAsync(IReadOnlyList<MediaAsset> assets, CancellationToken ct)
    {
        if (_mediaUrls is null) return path => path;
        var display = MediaStorage.MediaPreview.DisplayPaths(assets);
        var signed = await _mediaUrls.SignAsync(assets.Select(asset => display(asset.Url)), ct);
        return path => path is null ? null : signed(display(path));
    }

    private static string? WordTimingsOf(MediaAsset? asset) =>
        string.IsNullOrWhiteSpace(asset?.WordTimings) ? null : asset.WordTimings;

    /// <summary>Audio dùng được của các câu đố, theo (câu, đoạn). Bỏ audio cũ hơn lần sửa cuối của câu đố.</summary>
    private async Task<Dictionary<(int ItemId, string Key), MediaAsset>> LoadAudioAsync(
        IReadOnlyList<QuizItem> items, CancellationToken ct)
    {
        var ids = items.Where(item => item.ParentStoryPackageId == null).Select(item => item.Id).ToList();
        var result = new Dictionary<(int, string), MediaAsset>();
        if (ids.Count == 0) return result;

        var itemsById = items.ToDictionary(item => item.Id);
        var assets = await _unitOfWork.Repository<MediaAsset>().FindAsync(
            asset => asset.QuizItemId != null && ids.Contains(asset.QuizItemId.Value) && asset.Type == MediaType.QuizAudio
                     && asset.ParentStoryPackageId == null && asset.IsCurrent && !asset.IsDeleted
                     && asset.Status == MediaStatus.Ready && asset.ValidationStatus == ValidationStatus.Passed,
            cancellationToken: ct);
        foreach (var asset in assets
                     .Where(asset => !string.IsNullOrWhiteSpace(asset.Url) && asset.AudioPartKey != null
                                     && QuizAudioParts.IsFresh(asset, itemsById[asset.QuizItemId!.Value]))
                     .OrderBy(asset => asset.CompletedAt ?? asset.CreatedAt).ThenBy(asset => asset.Id))
        {
            result[(asset.QuizItemId!.Value, asset.AudioPartKey!)] = asset;
        }

        return result;
    }

    private sealed record QuizContext(ReadingSession Session, IReadOnlyList<QuizItem> Items, IReadOnlyList<QuizAttempt> Attempts);

    /// <summary>Kiểm tra phiên rồi nạp câu hỏi và toàn bộ lịch sử trả lời của trẻ cho đúng phiên bản truyện.</summary>
    private async Task<QuizContext> LoadAsync(int childProfileId, int sessionId, CancellationToken ct)
    {
        // Read without tracking so revalidation after the workflow lock sees committed interruptions.
        var session = await _unitOfWork.Repository<ReadingSession>().FirstOrDefaultAsync(
            value => value.Id == sessionId, cancellationToken: ct);
        if (session == null || session.IsDeleted || session.ChildProfileId != childProfileId)
        {
            throw new NotFoundException("Phiên đọc", sessionId);
        }

        if (session.ForceExitRequestedAt != null || session.Status == SessionStatus.ForceExited)
        {
            throw new ForbiddenException(ReadingSessionInterruptPolicy.ChildMessage);
        }

        if (session.Status != SessionStatus.Completed)
        {
            throw new ConflictException(ChildQuizPolicy.ReadFirstMessage);
        }

        var parentPackage = await ParentStoryPackageReader.ForSessionAsync(_unitOfWork, session, ct);
        var versionId = session.StoryVersionId ?? throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);
        var manifestIds = parentPackage is null ? new List<int>() : System.Text.Json.JsonSerializer.Deserialize<ParentPackageManifest>(parentPackage.ManifestJson, ParentPackageContext.Json)!.QuizIds.ToList();
        var items = (await _unitOfWork.Repository<QuizItem>().FindAsync(
                item => item.StoryVersionId == versionId && item.ParentStoryPackageId == session.ParentStoryPackageId && (parentPackage == null || manifestIds.Contains(item.Id)) && !item.IsDeleted, cancellationToken: ct))
            .OrderBy(item => item.Id).ToList();

        var storyId = session.StoryId;
        var sessionIds = (await _unitOfWork.Repository<ReadingSession>().FindAsync(
                other => other.ChildProfileId == childProfileId && other.StoryId == storyId && !other.IsDeleted,
                cancellationToken: ct))
            .Select(other => other.Id).ToList();
        var itemIds = items.Select(item => item.Id).ToList();
        var attempts = (await _unitOfWork.Repository<QuizAttempt>().FindAsync(
                attempt => sessionIds.Contains(attempt.ReadingSessionId)
                           && itemIds.Contains(attempt.QuizItemId)
                           && !attempt.IsDeleted,
                cancellationToken: ct))
            .OrderBy(attempt => attempt.Id).ToList();

        return new QuizContext(session, items, attempts);
    }

    private Task AddTelemetryAsync(int sessionId, TelemetryEventType type, object payload, CancellationToken ct) =>
        _unitOfWork.Repository<TelemetryLog>().AddAsync(new TelemetryLog
        {
            ReadingSessionId = sessionId,
            EventType = type,
            EventPayload = JsonSerializer.Serialize(payload),
            OccurredAt = DateTime.UtcNow
        }, ct);
}
