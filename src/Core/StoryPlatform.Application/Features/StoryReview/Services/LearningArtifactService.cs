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
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAIStoryGenerationClient _aiClient;
    private readonly IChildProfileAccessGuard _accessGuard;
    private readonly ISafetyPolicyService? _safetyPolicyService;
    private readonly ILearningProfileService? _learningProfileService;
    private readonly IReviewCompletionStore? _reviewCompletionStore;
    private readonly ListeningInteractionGenerator _listening;

    public LearningArtifactService(
        IUnitOfWork unitOfWork,
        IAIStoryGenerationClient aiClient,
        IChildProfileAccessGuard accessGuard,
        ISafetyPolicyService? safetyPolicyService = null,
        ILearningProfileService? learningProfileService = null,
        IReviewCompletionStore? reviewCompletionStore = null,
        ListeningInteractionGenerator? listeningGenerator = null)
    {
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
        var (story, version) = await ResolveAuthorizedStoryAndVersionAsync(userId, storyId, request?.StoryVersionId, cancellationToken);
        if (story.OutputMode != StoryOutputMode.Learning)
            throw new ConflictException("LEARNING_ARTIFACT_NOT_ENABLED");
        var shouldVocab = request?.IncludeVocabulary ?? true;
        var shouldQuiz = request?.IncludeQuiz ?? true;

        var vocabCount = 0;
        var quizCount = 0;

        if (shouldVocab)
        {
            vocabCount = await GenerateVocabularyInternalAsync(userId, story, version, cancellationToken);
        }

        if (shouldQuiz)
        {
            quizCount = await GenerateQuizInternalAsync(userId, story, version, cancellationToken);
        }

        var listeningCount = 0;
        if ((request?.IncludeListening ?? true) && story.Source == StorySource.Ai && ListeningInteractionGenerator.HasPlan(version.Content, ListeningInteractionGenerator.ToAgeBand(story.AgeBand)))
            listeningCount = await GenerateListeningInternalAsync(story, version, cancellationToken, request?.TargetAge);

        return new ArtifactGenerationResultDto
        {
            StoryId = story.Id,
            StoryVersionId = version.Id,
            VocabularyCount = vocabCount,
            QuizCount = quizCount,
            ListeningCount = listeningCount,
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

    private async Task<int> GenerateVocabularyInternalAsync(
        int userId, Story story, StoryVersion version, CancellationToken cancellationToken)
    {
        var child = story.Scope == StoryScope.Creator ? null : await _unitOfWork.Repository<ChildProfile>().GetByIdAsync(ParentStoryContext.RequireChildId(story), cancellationToken);
        var learning = story.Scope == StoryScope.Creator ? null : await TryGetLearningProfileAsync(ParentStoryContext.RequireChildId(story), userId, cancellationToken);
        var ageBand = story.Scope == StoryScope.Creator ? story.AgeBand : child?.AgeBand.ToString() ?? "Age_6_8";

        var request = new GenerateVocabularyRequest
        {
            RequestId = $"p4-vocab-{story.Id}-{version.Id}-{Guid.NewGuid():N}",
            Story = new StoryContentDto
            {
                Title = version.Title,
                Lesson = version.Lesson ?? string.Empty,
                StorySections = [new StorySectionDto(1, string.Empty, version.Content ?? string.Empty)]
            },
            AgeBand = ageBand,
            ReadingLevel = (learning?.ReadingLevel ?? story.ReadingLevel ?? 2).ToString(),
            VocabularyLevel = (learning?.ReadingLevel ?? story.ReadingLevel ?? 2).ToString(),
            Language = story.Language
        };

        var response = await _aiClient.GenerateVocabularyAsync(request, cancellationToken);
        var items = response.Items
            .Where(i => !string.IsNullOrWhiteSpace(i.Term) && !string.IsNullOrWhiteSpace(i.Definition))
            .DistinctBy(i => i.Term.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToList();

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
                await vocabRepo.AddAsync(new StoryVocabulary
                {
                    StoryVersionId = version.Id,
                    Term = item.Term.Trim(),
                    Definition = item.Definition.Trim()
                }, cancellationToken);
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
        var child = story.Scope == StoryScope.Creator ? null : await _unitOfWork.Repository<ChildProfile>().GetByIdAsync(ParentStoryContext.RequireChildId(story), cancellationToken);
        var learning = story.Scope == StoryScope.Creator ? null : await TryGetLearningProfileAsync(ParentStoryContext.RequireChildId(story), userId, cancellationToken);
        var safety = story.Scope == StoryScope.Creator ? null : await TryGetSafetyPolicyAsync(ParentStoryContext.RequireChildId(story), userId, cancellationToken);
        var ageBand = story.Scope == StoryScope.Creator ? story.AgeBand : child?.AgeBand.ToString() ?? "Age_6_8";

        var vocabRepo = _unitOfWork.Repository<StoryVocabulary>();
        var currentVocab = await vocabRepo.FindAsync(v => v.StoryVersionId == version.Id, cancellationToken: cancellationToken);
        var vocabDtos = currentVocab.Select(v => new GeneratedVocabularyItemDto(v.Term, v.Definition)).ToList();

        var request = new GenerateQuizRequest
        {
            RequestId = $"p4-quiz-{story.Id}-{version.Id}-{Guid.NewGuid():N}",
            Story = new StoryContentDto
            {
                Title = version.Title,
                Lesson = version.Lesson ?? string.Empty,
                StorySections = [new StorySectionDto(1, string.Empty, version.Content ?? string.Empty)]
            },
            Vocabulary = vocabDtos,
            AgeBand = ageBand,
            Language = story.Language,
            ComprehensionGoal = learning?.ComprehensionGoal
        };

        var response = await _aiClient.GenerateQuizAsync(request, cancellationToken);
        var items = response.Items.ToList();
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
                var type = item.Type?.ToLowerInvariant() switch
                {
                    "multiple_choice" or "multiplechoice" => QuizType.MultipleChoice,
                    "true_false" or "truefalse" => QuizType.TrueFalse,
                    "short_answer" or "shortanswer" => QuizType.ShortAnswer,
                    _ => QuizType.MultipleChoice
                };
                var choicesJson = item.Options != null ? JsonSerializer.Serialize(item.Options) : null;

                await quizRepo.AddAsync(new QuizItem
                {
                    StoryVersionId = version.Id,
                    Type = type,
                    Question = item.Question.Trim(),
                    CorrectAnswer = item.CorrectAnswer.Trim(),
                    Choices = choicesJson
                }, cancellationToken);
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

    private async Task<SafetyPolicy?> TryGetSafetyPolicyAsync(int childProfileId, int userId, CancellationToken cancellationToken)
    {
        return await _unitOfWork.Repository<SafetyPolicy>().FirstOrDefaultAsync(
            sp => sp.ChildProfileId == childProfileId, cancellationToken: cancellationToken);
    }
    /// <summary>Sinh lại cả gói theo kế hoạch, từng loại một; loại nào xong thì thay luôn. Loại ngoài kế hoạch bị dọn.</summary>
    private async Task<int> GenerateListeningInternalAsync(Story story, StoryVersion version, CancellationToken cancellationToken, int? targetAge = null)
    {
        // Gói sắp đổi: bỏ xác nhận cũ ngay từ đầu, kể cả khi giữa chừng có loại hỏng.
        _reviewCompletionStore?.ClearListeningReviewed(story.Id, version.Id);
        var band = ListeningInteractionGenerator.ToAgeBand(story.AgeBand);
        if (targetAge is { } requested && !ListeningAgeSets.TargetAgesFor(band).Contains(requested))
            throw new ConflictException("LISTENING_TARGET_AGE_INVALID");
        var ages = targetAge is int ageRequested ? new[] { ageRequested }
            : ListeningAgeSets.RequiredAgesFor(band, story.ListeningTargetAge);
        var count = 0;
        foreach (var age in ages.Where(a => targetAge is null || a == targetAge))
        {
        var scope = await _listening.LoadScopeAsync(story, version, cancellationToken, age);
        foreach (var item in scope.Plan.Items)
        {
            IReadOnlyList<ListeningInteractionDraft> drafts;
            try
            {
                drafts = (await _listening.GenerateAsync(scope, item.Type,
                    $"listening-artifacts-{story.Id}-{version.Id}-{Guid.NewGuid():N}", cancellationToken)).Drafts;
            }
            catch (InvalidOperationException ex) when (ex.Message.EndsWith("_VALIDATION_FAILED", StringComparison.Ordinal))
            {
                throw new ConflictException(ex.Message);
            }
            count += await ReplaceListeningAsync(story.Id, version.Id, item.Type, drafts, cancellationToken, age);
        }
        var outsidePlan = (await _listening.LoadSavedAsync(version.Id, cancellationToken, targetAge: age))
            .Select(x => x.Type).Distinct().Where(t => scope.Plan.Items.All(p => p.Type != t)).ToArray();
        foreach (var type in outsidePlan)
            await ReplaceListeningAsync(story.Id, version.Id, type, [], cancellationToken, age);
        }
        if (targetAge is null && count > 0 && story.Scope == StoryScope.Creator &&
            story.ModerationOutcome == StoryModerationOutcome.RequestEditAndResubmit &&
            version.EditType == VersionEditType.HumanEdited && version.BaseVersionId.HasValue)
        {
            // Earlier revisions copied untagged rows. Retire them after rebuilding all required age sets
            // so the media worker only processes the replacement interactions.
            var legacy = await _listening.LoadSavedAsync(version.Id, cancellationToken);
            foreach (var type in legacy.Select(x => x.Type).Distinct())
                await ReplaceListeningAsync(story.Id, version.Id, type, [], cancellationToken, targetAge: null);
        }
        return count;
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
