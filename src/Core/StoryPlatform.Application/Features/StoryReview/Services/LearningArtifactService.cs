using StoryPlatform.Application.Common;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildProfiles.Learning.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Safety.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.ContentGeneration;
using StoryPlatform.Application.Features.ContentGeneration.Services;
using StoryPlatform.Application.Features.StoryReview.DTOs;
using StoryPlatform.Application.Features.StoryReview.Interfaces;
using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.StoryReview.Services;

/// <summary>
/// Triển khai dịch vụ sinh Learning Artifacts cho Phase 4:
/// - Vocabulary
/// - Quiz
/// Hỗ trợ sinh toàn bộ gói hoặc sinh độc lập từng artifact, đảm bảo liên kết chặt chẽ với StoryVersion hiện tại.
/// </summary>
public sealed class LearningArtifactService : ILearningArtifactService
{
    private const int MaxSkipListening = 50;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAIStoryGenerationClient _aiClient;
    private readonly IChildProfileAccessGuard _accessGuard;
    private readonly ISafetyPolicyService? _safetyPolicyService;
    private readonly ILearningProfileService? _learningProfileService;
    private readonly IReviewCompletionStore? _reviewCompletionStore;
    private readonly ListeningInteractionGenerator _listening;
    private readonly LearningItemGenerator _learningItems;
    private readonly ILearningRegenerationLedger? _regenerations;

    public LearningArtifactService(
        IUnitOfWork unitOfWork,
        IAIStoryGenerationClient aiClient,
        IChildProfileAccessGuard accessGuard,
        ISafetyPolicyService? safetyPolicyService = null,
        ILearningProfileService? learningProfileService = null,
        IReviewCompletionStore? reviewCompletionStore = null,
        ListeningInteractionGenerator? listeningGenerator = null,
        LearningItemGenerator? learningItems = null,
        ILearningRegenerationLedger? regenerations = null)
    {
        _regenerations = regenerations;
        _learningItems = learningItems ?? new LearningItemGenerator(aiClient, new LearningBatchOptions());
        _unitOfWork = unitOfWork;
        _aiClient = aiClient;
        _accessGuard = accessGuard;
        _safetyPolicyService = safetyPolicyService;
        _learningProfileService = learningProfileService;
        _reviewCompletionStore = reviewCompletionStore;
        _listening = listeningGenerator ?? new ListeningInteractionGenerator(unitOfWork, aiClient);
    }

    public async Task<ArtifactGenerationResultDto> GenerateArtifactsAsync(
        int userId,
        int storyId,
        GenerateArtifactsRequestDto? request = null,
        CancellationToken cancellationToken = default)
    {
        var skipListening = ParseSkipListening(request);
        var (story, version) = await ResolveAuthorizedStoryAndVersionAsync(userId, storyId, request?.StoryVersionId, cancellationToken);
        if (story.OutputMode != StoryOutputMode.Learning)
            throw new ConflictException("LEARNING_ARTIFACT_NOT_ENABLED");
        var shouldVocab = request?.IncludeVocabulary ?? true;
        var shouldQuiz = request?.IncludeQuiz ?? true;
        var shouldListening = (request?.IncludeListening ?? true) && story.Source == StorySource.Ai &&
            ListeningInteractionGenerator.HasPlan(version.Content, ListeningInteractionGenerator.ToAgeBand(story.AgeBand));

        // Chỉ tính phần đang có và dùng được; tạo phần thiếu hoặc lỗi luôn miễn phí để truyện không bị kẹt.
        var parts = await ReplacedPartsAsync(story, version, shouldVocab, shouldQuiz,
            shouldListening && request?.MissingListeningOnly != true, request?.TargetAge, cancellationToken);
        var reserved = _regenerations is null
            ? new Dictionary<LearningPart, int>()
            : await _regenerations.ReserveAsync(storyId, userId, parts, cancellationToken);
        var saved = new HashSet<LearningPart>();
        try
        {
            return await GenerateAsync(userId, story, version, request, shouldVocab, shouldQuiz, shouldListening, skipListening, saved, cancellationToken);
        }
        finally
        {
            if (_regenerations is not null)
            {
                await _regenerations.CompleteAsync(reserved.Where(x => saved.Contains(x.Key)).Select(x => x.Value).ToArray(), succeeded: true);
                await _regenerations.CompleteAsync(reserved.Where(x => !saved.Contains(x.Key)).Select(x => x.Value).ToArray(), succeeded: false);
            }
        }
    }

    /// <summary>Các phần yêu cầu này sẽ thay trong khi bản đang có vẫn dùng được.</summary>
    private async Task<IReadOnlyCollection<LearningPart>> ReplacedPartsAsync(Story story, StoryVersion version,
        bool vocabulary, bool quiz, bool listening, int? targetAge, CancellationToken cancellationToken)
    {
        var parts = new List<LearningPart>();
        if (_regenerations is null) return parts;
        if (vocabulary && await _unitOfWork.Repository<StoryVocabulary>().ExistsAsync(x => x.StoryVersionId == version.Id, cancellationToken))
            parts.Add(LearningPart.Vocabulary);
        if (quiz && await _unitOfWork.Repository<QuizItem>().ExistsAsync(x => x.StoryVersionId == version.Id, cancellationToken))
            parts.Add(LearningPart.Quiz);
        if (listening)
        {
            var scopes = new List<(int Age, ListeningScope Scope)>();
            foreach (var age in ListeningAges(story, targetAge))
                scopes.Add((age, await _listening.LoadScopeAsync(story, version, cancellationToken, age)));
            var (missing, _) = await InspectMissingAsync(scopes, cancellationToken);
            var skipped = (await ListeningSkips.LoadReviewAsync(_unitOfWork, version.Id, cancellationToken)).Select(x => (x.Age, x.Type));
            parts.AddRange(scopes.SelectMany(x => x.Scope.Plan.Items.Select(item => (x.Age, item.Type)))
                .Except(missing).Except(skipped).Select(x => LearningPart.Listening(x.Type, x.Age)));
        }
        return parts;
    }

    private async Task<ArtifactGenerationResultDto> GenerateAsync(
        int userId, Story story, StoryVersion version, GenerateArtifactsRequestDto? request,
        bool shouldVocab, bool shouldQuiz, bool shouldListening,
        IReadOnlySet<(int Age, ListeningInteractionType Type)>? skipListening, HashSet<LearningPart> saved, CancellationToken cancellationToken)
    {
        var vocabCount = 0;
        var quizCount = 0;

        if (shouldVocab)
        {
            vocabCount = await GenerateVocabularyInternalAsync(userId, story, version, cancellationToken);
            saved.Add(LearningPart.Vocabulary);
        }

        if (shouldQuiz)
        {
            quizCount = await GenerateQuizInternalAsync(userId, story, version, cancellationToken);
            saved.Add(LearningPart.Quiz);
        }

        var listeningCount = 0;
        int? listeningRemaining = request?.MissingListeningOnly == true ? 0 : null;
        ListeningFailedTypeDto? listeningFailed = null;
        if (shouldListening)
        {
            if (request?.MissingListeningOnly == true)
                (listeningCount, listeningRemaining, listeningFailed) = await GenerateNextMissingListeningAsync(
                    story, version, cancellationToken, request.TargetAge, skipListening);
            else
                listeningCount = await GenerateListeningInternalAsync(story, version, saved, cancellationToken, request?.TargetAge);
        }

        return new ArtifactGenerationResultDto
        {
            StoryId = story.Id,
            StoryVersionId = version.Id,
            VocabularyCount = vocabCount,
            QuizCount = quizCount,
            ListeningCount = listeningCount,
            ListeningRemaining = listeningRemaining,
            ListeningFailed = listeningFailed,
            Success = true,
            Message = "Đã sinh thành công các learning artifacts cho Phase 4."
        };
    }

    public async Task<int> GenerateVocabularyAsync(
        int userId, int storyId, int? storyVersionId = null, CancellationToken cancellationToken = default)
    {
        var (story, version) = await ResolveAuthorizedStoryAndVersionAsync(userId, storyId, storyVersionId, cancellationToken);
        return await GenerateVocabularyInternalAsync(userId, story, version, cancellationToken);
    }

    public async Task<int> GenerateQuizAsync(
        int userId, int storyId, int? storyVersionId = null, CancellationToken cancellationToken = default)
    {
        var (story, version) = await ResolveAuthorizedStoryAndVersionAsync(userId, storyId, storyVersionId, cancellationToken);
        return await GenerateQuizInternalAsync(userId, story, version, cancellationToken);
    }


    private async Task<(Story Story, StoryVersion Version)> ResolveAuthorizedStoryAndVersionAsync(
        int userId, int storyId, int? storyVersionId, CancellationToken cancellationToken)
    {
        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(storyId, cancellationToken)
                    ?? throw new NotFoundException("Story", storyId);
        if (!await GenerationStoryAccess.AuthorizeCreatorAsync(_unitOfWork, story, userId, cancellationToken))
            await _accessGuard.EnsureOwnerAsync(ParentStoryContext.RequireChildId(story), userId, cancellationToken);

        var versionRepo = _unitOfWork.Repository<StoryVersion>();
        StoryVersion? version;
        if (storyVersionId.HasValue)
        {
            version = await versionRepo.GetByIdAsync(storyVersionId.Value, cancellationToken);
            if (version is null || version.StoryId != storyId)
                throw new BadRequestException("Phiên bản này không thuộc truyện đang mở.");
        }
        else
        {
            version = await versionRepo.FirstOrDefaultAsync(
                v => v.StoryId == storyId && v.IsCurrent, cancellationToken: cancellationToken);
        }

        if (version is null)
            throw new NotFoundException("StoryVersion hiện tại không tồn tại.");
        if (string.IsNullOrWhiteSpace(version.Content))
            throw new BadRequestException("Phiên bản truyện chưa có nội dung để tạo học liệu.");

        await CreatorPublicationGuard.EnsureWritableAsync(_unitOfWork, storyId, version.Id, cancellationToken, contentMutation: true);
        return (story, version);
    }

    private async Task<LearningItemSource> LearningSourceAsync(int userId, Story story, StoryVersion version, CancellationToken cancellationToken)
    {
        var child = story.Scope == StoryScope.Creator ? null : await _unitOfWork.Repository<ChildProfile>().GetByIdAsync(ParentStoryContext.RequireChildId(story), cancellationToken);
        var learning = story.Scope == StoryScope.Creator ? null : await TryGetLearningProfileAsync(ParentStoryContext.RequireChildId(story), userId, cancellationToken);
        var ageBand = story.Scope == StoryScope.Creator ? story.AgeBand : child?.AgeBand.ToString() ?? "Age_6_8";
        return new(version.Title, version.Lesson, version.Content ?? string.Empty, ageBand, learning?.ReadingLevel ?? story.ReadingLevel ?? 2,
            story.Language, learning?.ComprehensionGoal, await LearningSafetyText.BlockedTermsAsync(_unitOfWork, story, cancellationToken));
    }

    private async Task<int> GenerateVocabularyInternalAsync(
        int userId, Story story, StoryVersion version, CancellationToken cancellationToken)
    {
        var items = await _learningItems.VocabularyAsync(await LearningSourceAsync(userId, story, version, cancellationToken), cancellationToken);
        if (items.Count == 0)
        {
            throw new InvalidOperationException("Không thể trích xuất từ vựng phù hợp từ câu chuyện.");
        }

        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync(story.Id, cancellationToken);
            await CreatorPublicationGuard.EnsureWritableAsync(_unitOfWork, story.Id, version.Id, cancellationToken, contentMutation: true);
            var vocabRepo = _unitOfWork.Repository<StoryVocabulary>();
            var existing = await vocabRepo.FindAsync(v => v.StoryVersionId == version.Id, cancellationToken: cancellationToken);
            foreach (var e in existing)
            {
                vocabRepo.Delete(e);
            }

            foreach (var item in items)
            {
                await vocabRepo.AddAsync(LearningArtifactDetails.NewVocabulary(version.Id, item, version.Content ?? string.Empty), cancellationToken);
            }

            await _unitOfWork.CommitTransactionAsync(cancellationToken);
            return items.Count;
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(cancellationToken);
            throw;
        }
    }

    private async Task<int> GenerateQuizInternalAsync(
        int userId, Story story, StoryVersion version, CancellationToken cancellationToken)
    {
        var currentVocab = await _unitOfWork.Repository<StoryVocabulary>().FindAsync(v => v.StoryVersionId == version.Id, cancellationToken: cancellationToken);
        var items = await _learningItems.QuizAsync(await LearningSourceAsync(userId, story, version, cancellationToken),
            currentVocab.Select(LearningArtifactDetails.ToGenerated).ToList(), cancellationToken);
        if (items.Count == 0)
        {
            throw new InvalidOperationException("Không thể tạo câu hỏi trắc nghiệm từ câu chuyện.");
        }

        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync(story.Id, cancellationToken);
            await CreatorPublicationGuard.EnsureWritableAsync(_unitOfWork, story.Id, version.Id, cancellationToken, contentMutation: true);
            var quizRepo = _unitOfWork.Repository<QuizItem>();
            var existing = await quizRepo.FindAsync(q => q.StoryVersionId == version.Id, cancellationToken: cancellationToken);
            foreach (var e in existing)
            {
                quizRepo.Delete(e);
            }

            foreach (var item in items)
            {
                await quizRepo.AddAsync(LearningArtifactDetails.NewQuiz(version.Id, Enum.Parse<QuizType>(item.Type), item, version.Content ?? string.Empty), cancellationToken);
            }

            await _unitOfWork.CommitTransactionAsync(cancellationToken);
            return items.Count;
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(cancellationToken);
            throw;
        }
    }


    private async Task<LearningProfile?> TryGetLearningProfileAsync(int childProfileId, int userId, CancellationToken cancellationToken)
    {
        return await _unitOfWork.Repository<LearningProfile>().FirstOrDefaultAsync(
            lp => lp.ChildProfileId == childProfileId, cancellationToken: cancellationToken);
    }

    /// <summary>Sinh lại cả gói theo kế hoạch, từng loại một; loại nào xong thì thay luôn. Loại ngoài kế hoạch bị dọn.</summary>
    private async Task<int> GenerateListeningInternalAsync(
        Story story, StoryVersion version, HashSet<LearningPart> saved, CancellationToken cancellationToken, int? targetAge = null)
    {
        // Gói sắp đổi: bỏ xác nhận cũ ngay từ đầu, kể cả khi giữa chừng có loại hỏng.
        _reviewCompletionStore?.ClearListeningReviewed(story.Id, version.Id);
        var count = 0;
        var skipped = await ListeningSkips.LoadReviewAsync(_unitOfWork, version.Id, cancellationToken);
        foreach (var age in ListeningAges(story, targetAge))
        {
            var scope = await _listening.LoadScopeAsync(story, version, cancellationToken, age);
            foreach (var item in scope.Plan.Items.Where(x => skipped.All(s => s.Age != age || s.Type != x.Type)))
            {
                count += await GenerateListeningTypeAsync(story, version, scope, item.Type, age, cancellationToken);
                saved.Add(LearningPart.Listening(item.Type, age));
            }
            var outsidePlan = (await _listening.LoadSavedAsync(version.Id, cancellationToken, targetAge: age))
                .Select(x => x.Type).Distinct().Where(t => scope.Plan.Items.All(p => p.Type != t)).ToArray();
            foreach (var type in outsidePlan)
                await ReplaceListeningAsync(story.Id, version.Id, type, [], cancellationToken, age);
        }
        if (targetAge is null && count > 0)
            await RetireUntaggedListeningAsync(story, version, cancellationToken);
        return count;
    }

    /// <summary>
    /// Chỉ tạo loại đầu tiên còn thiếu hoặc lỗi để mỗi request ngắn và bị ngắt thì không mất phần đã xong.
    /// Trả số tương tác vừa tạo và số loại (theo từng tuổi) còn phải tạo.
    /// Có <paramref name="skip"/>: bỏ qua các loại đó, và loại AI làm không đạt được trả về thay vì ném lỗi; số còn lại không tính cả hai.
    /// </summary>
    private async Task<(int Count, int Remaining, ListeningFailedTypeDto? Failed)> GenerateNextMissingListeningAsync(
        Story story, StoryVersion version, CancellationToken cancellationToken, int? targetAge,
        IReadOnlySet<(int Age, ListeningInteractionType Type)>? skip)
    {
        var scopes = new List<(int Age, ListeningScope Scope)>();
        foreach (var age in ListeningAges(story, targetAge))
            scopes.Add((age, await _listening.LoadScopeAsync(story, version, cancellationToken, age)));

        var (missing, outsidePlan) = await InspectMissingAsync(scopes, cancellationToken);
        if (missing.Count > 0 || outsidePlan.Count > 0)
            _reviewCompletionStore?.ClearListeningReviewed(story.Id, version.Id);
        foreach (var (age, type) in outsidePlan)
            await ReplaceListeningAsync(story.Id, version.Id, type, [], cancellationToken, age);

        var count = 0;
        ListeningFailedTypeDto? failed = null;
        var pending = Pending(missing);
        if (pending.Count > 0)
        {
            var next = pending[0];
            try
            {
                count = await GenerateListeningTypeAsync(
                    story, version, scopes.Single(x => x.Age == next.Age).Scope, next.Type, next.Age, cancellationToken);
                // Neo mới có thể làm đổi kết quả kiểm của loại khác nên phải kiểm lại, không trừ 1.
                (missing, _) = await InspectMissingAsync(scopes, cancellationToken);
                pending = Pending(missing);
            }
            catch (ConflictException ex) when (skip is not null && ex.Message.EndsWith("_VALIDATION_FAILED", StringComparison.Ordinal))
            {
                failed = new() { Type = next.Type.ToString(), TargetAge = next.Age, Message = UserFacingMessages.Translate(ex.Message) };
                pending.RemoveAt(0);
            }
        }
        // Loại bị bỏ qua hoặc vừa hỏng vẫn là thiếu: chưa được dọn bộ cũ.
        if (targetAge is null && missing.Count == 0)
            await RetireUntaggedListeningAsync(story, version, cancellationToken);
        return (count, pending.Count, failed);

        List<(int Age, ListeningInteractionType Type)> Pending(List<(int Age, ListeningInteractionType Type)> all) =>
            all.Where(x => skip?.Contains(x) != true).ToList();
    }

    private static IReadOnlySet<(int Age, ListeningInteractionType Type)>? ParseSkipListening(GenerateArtifactsRequestDto? request)
    {
        if (request is not { MissingListeningOnly: true, SkipListening: { } items }) return null;
        if (items.Count > MaxSkipListening) throw new BadRequestException("Danh sách tương tác nghe cần bỏ qua quá dài.");
        var result = new HashSet<(int, ListeningInteractionType)>();
        foreach (var item in items)
        {
            // So đúng tên: Enum.TryParse còn nhận cả số.
            if (item is null || !Enum.GetNames<ListeningInteractionType>().Contains(item.Type, StringComparer.Ordinal))
                throw new BadRequestException("Loại tương tác nghe cần bỏ qua không hợp lệ.");
            result.Add((item.TargetAge, Enum.Parse<ListeningInteractionType>(item.Type)));
        }
        return result;
    }

    /// <summary>Các loại phải tạo (thiếu, lỗi thời hoặc sai luật) theo thứ tự kế hoạch, và các loại đã lưu nằm ngoài kế hoạch.</summary>
    private async Task<(List<(int Age, ListeningInteractionType Type)> Missing, List<(int Age, ListeningInteractionType Type)> OutsidePlan)>
        InspectMissingAsync(IReadOnlyList<(int Age, ListeningScope Scope)> scopes, CancellationToken cancellationToken)
    {
        List<(int, ListeningInteractionType)> missing = [], outsidePlan = [];
        foreach (var (age, scope) in scopes)
        {
            var saved = (await _listening.LoadSavedAsync(scope.Version.Id, cancellationToken, targetAge: age)).Select(x => x.Type).ToHashSet();
            var planned = scope.Plan.ItemsWithSaved(saved).Select(x => x.Type).ToArray();
            var invalid = (await _listening.InspectAsync(scope, cancellationToken)).Issues.Select(x => x.Type).ToHashSet();
            missing.AddRange(planned.Where(type => invalid.Contains(type)).Select(type => (age, type)));
            outsidePlan.AddRange(saved.Except(planned).Select(type => (age, type)));
        }
        return (missing, outsidePlan);
    }

    private static IReadOnlyList<int> ListeningAges(Story story, int? targetAge)
    {
        var band = ListeningInteractionGenerator.ToAgeBand(story.AgeBand);
        if (targetAge is not { } requested) return ListeningAgeSets.RequiredAgesFor(band, story.ListeningTargetAge);
        return ListeningAgeSets.TargetAgesFor(band).Contains(requested)
            ? [requested]
            : throw new ConflictException("LISTENING_TARGET_AGE_INVALID");
    }

    private async Task<int> GenerateListeningTypeAsync(
        Story story, StoryVersion version, ListeningScope scope, ListeningInteractionType type, int age, CancellationToken cancellationToken)
    {
        IReadOnlyList<ListeningInteractionDraft> drafts;
        try
        {
            drafts = (await _listening.GenerateAsync(scope, type,
                $"listening-artifacts-{story.Id}-{version.Id}-{Guid.NewGuid():N}", cancellationToken)).Drafts;
        }
        catch (InvalidOperationException ex) when (ex.Message.EndsWith("_VALIDATION_FAILED", StringComparison.Ordinal))
        {
            throw new ConflictException(ex.Message);
        }
        return await ReplaceListeningAsync(story.Id, version.Id, type, drafts, cancellationToken, age);
    }

    private async Task RetireUntaggedListeningAsync(Story story, StoryVersion version, CancellationToken cancellationToken)
    {
        if (story.Scope != StoryScope.Creator || story.ModerationOutcome != StoryModerationOutcome.RequestEditAndResubmit ||
            version.EditType != VersionEditType.HumanEdited || !version.BaseVersionId.HasValue)
            return;
        // Earlier revisions copied untagged rows. Retire them after rebuilding all required age sets
        // so the media worker only processes the replacement interactions.
        var legacy = await _listening.LoadSavedAsync(version.Id, cancellationToken);
        foreach (var type in legacy.Select(x => x.Type).Distinct())
            await ReplaceListeningAsync(story.Id, version.Id, type, [], cancellationToken, targetAge: null);
    }

    private async Task<int> ReplaceListeningAsync(
        int storyId, int versionId, ListeningInteractionType type, IReadOnlyList<ListeningInteractionDraft> drafts, CancellationToken cancellationToken, int? targetAge)
    {
        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync(storyId, cancellationToken);
            await CreatorPublicationGuard.EnsureWritableAsync(_unitOfWork, storyId, versionId, cancellationToken, contentMutation: true);
            var count = await _listening.ReplaceAsync(versionId, type, drafts, cancellationToken, targetAge: targetAge);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
            return count;
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(cancellationToken);
            throw;
        }
    }
}
