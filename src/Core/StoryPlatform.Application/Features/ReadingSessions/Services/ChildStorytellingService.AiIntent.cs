using System.Diagnostics;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

public sealed partial class ChildStorytellingService
{
    private static readonly TimeSpan TurnBudget = TimeSpan.FromSeconds(4.5);
    private static readonly TimeSpan ResponseReserve = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan AiCallLimit = TimeSpan.FromMilliseconds(2000);

    private sealed class IntentTrace
    {
        public string Source { get; set; } = "keyword";
        public long? AiLatencyMs { get; set; }
        public long? VerifyLatencyMs { get; set; }
        public long? TtsLatencyMs { get; set; }
        public string? VerificationOutcome { get; set; }
        public IReadOnlyList<string>? SelectedFactIds { get; set; }
        public IReadOnlyList<string>? CitedFactIds { get; set; }
        /// <summary>Câu truyện mà AI dẫn trong bản soạn, kể cả khi bản đó không được dùng.</summary>
        public IReadOnlyList<string>? DraftedFromIds { get; set; }
        public bool AiReserved { get; set; }
        /// <summary>Loại câu hỏi chưa có lời đáp; chỉ là nhãn, không có lời bé.</summary>
        public string? UnansweredKind { get; set; }
        public string? SanitizedUtteranceForMemory { get; set; }
        /// <summary>Phần truyện bé đã nghe tới lượt này, đã chuẩn hoá.</summary>
        public string NormalizedHeard { get; set; } = string.Empty;
        /// <summary>Bé đã nghe hết truyện, tính cả những lần đọc trước: truyện không còn phần nào chưa kể.</summary>
        public bool HeardItAll { get; set; }
        /// <summary>Lần đọc này vừa nghe xong đoạn cuối.</summary>
        public bool FinishedNow { get; set; }
        /// <summary>Lời nói của lượt này; null khi bấm nút.</summary>
        public HeardTurn? Heard { get; set; }
        /// <summary>Lệnh phát nói kèm câu hỏi: trả lời xong thì làm.</summary>
        public StorytellingInteractResponseDto? AlsoDo { get; set; }
        /// <summary>Có đoạn bé hỏi mà chưa kể tới, lời đáp phải nói rõ là còn thiếu.</summary>
        public bool LeftOutSection { get; set; }
        /// <summary>AI hiểu là bé xin tới trang này, không phải hỏi.</summary>
        public int? GoToPage { get; set; }
        /// <summary>Số ý AI ghi nhận trong câu hỏi và số ý trả lời được; chỉ là số đếm.</summary>
        public int? AskedParts { get; set; }
        public int? AnsweredParts { get; set; }
    }

    private async Task<StorytellingInteractResponseDto> TryResolveAiIntentAsync(
        ReadingSession session, StorytellingPackageState package, BankContext bank,
        IReadOnlyList<StoryVocabulary> heardVocab, ParentStoryPackage? parentPackage,
        IReadOnlyList<MediaAsset> packageAssets, int? summarySceneId, string transcript,
        StorytellingInteractResponseDto fallback, IntentTrace trace, TimeSpan turnBudget, long startedAt, CancellationToken ct)
    {
        if (!_aiIntentEnabled || _intentClassifier is null || _aiDispatchLimiter is null || _aiConsent is null)
            return fallback;

        var remaining = turnBudget - ResponseReserve - Stopwatch.GetElapsedTime(startedAt);
        if (remaining <= TimeSpan.Zero) return fallback;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(remaining);
        var budget = deadline.Token;
        try
        {
            var child = await _unitOfWork.Repository<ChildProfile>().FirstOrDefaultAsync(
                value => value.Id == session.ChildProfileId && !value.IsDeleted, cancellationToken: budget);
            if (child is null || StorytellingUtterancePrivacy.Sanitize(transcript, child.Nickname) is not { } utterance
                || !await _aiConsent.IsGrantedAsync(child.Id, child.OwnerUserId, budget))
                return fallback;

            var vocabUrls = parentPackage is null
                ? await VocabularyAudioLookup.FindUrlsAsync(_unitOfWork, heardVocab.Select(word => word.Id).ToArray(), budget)
                : heardVocab.Select(word => (word.Id, Url: FindPackageVocabularyAudio(packageAssets, word.Id)))
                    .Where(entry => !string.IsNullOrWhiteSpace(entry.Url)).ToDictionary(entry => entry.Id, entry => entry.Url!);
            var candidates = StorytellingIntentCandidates.Build(package.Items, bank,
                heardVocab.Where(word => !string.IsNullOrWhiteSpace(vocabUrls.GetValueOrDefault(word.Id))).ToArray(),
                summarySceneId, label => StorytellingUtterancePrivacy.Sanitize(label, child.Nickname));
            var request = new IntentClassificationRequest(utterance, candidates.Select(item => item.Wire).ToArray());
            if (candidates.Count == 0 || !_intentClassifier.CanDispatch(request)) return fallback;

            // Bước dữ kiện của cùng lượt đã giữ chỗ thì dùng lại; giữ lần nữa sẽ bị coi là lượt trùng.
            var reservation = trace.AiReserved ? StorytellingAiReservation.Reserved
                : await _aiDispatchLimiter.TryReserveAsync(session.Id, fallback.TurnId, budget);
            trace.AiReserved = reservation == StorytellingAiReservation.Reserved;
            if (reservation == StorytellingAiReservation.Capped) trace.Source = "ai_capped";
            if (reservation == StorytellingAiReservation.Unavailable) trace.Source = "ai_error";
            if (reservation != StorytellingAiReservation.Reserved
                || !await _aiConsent.IsGrantedAsync(child.Id, child.OwnerUserId, budget))
                return fallback;

            remaining = turnBudget - ResponseReserve - Stopwatch.GetElapsedTime(startedAt);
            if (remaining <= TimeSpan.Zero) return fallback;
            using var aiDeadline = CancellationTokenSource.CreateLinkedTokenSource(budget);
            aiDeadline.CancelAfter(remaining < AiCallLimit ? remaining : AiCallLimit);
            trace.Source = "ai_error";
            IntentClassification? classification;
            var aiStartedAt = Stopwatch.GetTimestamp();
            try
            {
                classification = await _intentClassifier.ClassifyAsync(request, aiDeadline.Token).WaitAsync(aiDeadline.Token);
                aiDeadline.Token.ThrowIfCancellationRequested();
            }
            finally
            {
                trace.AiLatencyMs = (long)Stopwatch.GetElapsedTime(aiStartedAt).TotalMilliseconds;
            }
            if (classification is null) return fallback;

            trace.Source = "ai_none";
            var pick = StorytellingIntentCandidates.Resolve(classification, candidates);
            if (pick is null) return fallback;
            var currentPackage = await LoadConversationPackageAsync(session, package.StoryVersionId, budget);
            if (currentPackage?.PackageRevision != package.PackageRevision) return fallback;

            StorytellingInteractResponseDto selected;
            if (pick.Item is { } item)
            {
                selected = ApprovedResponse(fallback.TurnId, classification.Intent, fallback.Resume,
                    await SignItemAsync(item, budget));
            }
            else if (pick.Vocabulary is { } word)
            {
                var url = await SignResponseAudioAsync(vocabUrls[word.Id], budget);
                selected = new StorytellingInteractResponseDto(fallback.TurnId, classification.Intent,
                    StorytellingActions.PlayApprovedResponse, $"{word.Term}: {word.Definition}", url,
                    null, false, false, fallback.Resume, IsApprovedResponse: true);
            }
            else return fallback;

            if (string.IsNullOrWhiteSpace(selected.ResponseAudioUrl)
                || !await _aiConsent.IsGrantedAsync(child.Id, child.OwnerUserId, budget))
                return fallback;
            budget.ThrowIfCancellationRequested();
            trace.Source = "ai";
            return selected;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Hết hạn, lỗi DB, lỗi ký URL… trong nhánh AI: bé vẫn nghe câu dự phòng đã duyệt; chỉ hủy từ phía gọi mới ném ra.
            trace.Source = "ai_error";
            return fallback;
        }
    }
}
