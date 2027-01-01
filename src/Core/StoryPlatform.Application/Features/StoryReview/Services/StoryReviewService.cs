using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Application.Features.Moderation;
using System.Text.Json;
using System.Linq;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ContentGeneration.Quality;
using StoryPlatform.Application.Features.ExistingStories.DTOs;
using StoryPlatform.Application.Features.ExistingStories.Interfaces;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.ContentGeneration.Services;
using StoryPlatform.Application.Features.ContentGeneration;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Application.Features.PlanBenefits.DTOs;
using StoryPlatform.Application.Features.StoryReview.DTOs;
using StoryPlatform.Application.Features.StoryReview.Interfaces;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.StoryReview.Services;

public sealed partial class StoryReviewService : IStoryReviewService
{
    private static readonly JsonSerializerOptions ProposalJsonOptions = new(JsonSerializerDefaults.Web);

    private async Task<StoryParametersDto?> AcceptedStoryParametersAsync(int storyId, CancellationToken cancellationToken)
    {
        var accepted = (await _unitOfWork.Repository<StoryGenerationRequest>().FindAsync(
            x => x.StoryId == storyId && x.Status == GenerationInputStatus.InputAccepted, cancellationToken: cancellationToken))
            .OrderByDescending(x => x.Id).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(accepted?.AcceptedInputJson)) return null;
        try
        {
            var input = JsonSerializer.Deserialize<StoryPlatform.Application.Features.AIStoryInput.Models.AcceptedAIStoryInputSnapshot>(
                accepted.AcceptedInputJson, ProposalJsonOptions);
            // Truyện nhập sẵn chỉ lưu tiêu đề và độ dài, không có các ô nhập.
            return string.IsNullOrWhiteSpace(input?.Topic) ? null : input.ToStoryParameters();
        }
        catch (JsonException)
        {
            return null;
        }
    }
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAIStoryGenerationClient _aiClient;
    private readonly IProposalCache _proposalCache;
    private readonly GrayZoneContentCheckService? _moderation;
    private readonly IReviewCompletionStore? _reviewCompletionStore;
    private readonly IExistingStoryEvaluationCache? _evaluationCache;
    private readonly IGenericRepository<Story> _storyRepo;
    private readonly IGenericRepository<StoryVersion> _versionRepo;
    private readonly IGenericRepository<StoryVocabulary> _vocabRepo;
    private readonly IGenericRepository<QuizItem> _quizRepo;
    private readonly ListeningInteractionGenerator _listening;
    private readonly IAccountAiActivityService _aiActivity;
    private readonly StoryPlatform.Application.Features.CreatorAssistance.Interfaces.ICreatorAssistanceAiClient? _assistance;
    private readonly LearningItemGenerator _learningItems;

    /// <summary>HTTP client hỗ trợ viết không tự đặt hạn chờ, nên nơi gọi phải giới hạn.</summary>
    public TimeSpan PartialEditTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Media của truyện có sẵn / viết tay tốn 1 lượt cho cả truyện (Luồng 2); null thì không trừ lượt.</summary>
    private readonly StoryPlatform.Application.Features.TokenQuota.Interfaces.ITokenQuotaService? _tokenQuota;

    private readonly ILearningRegenerationLedger? _regenerations;

    /// <summary>null khi chưa gắn từ điển: gợi ý chỉ còn nghĩa từ truyện cũ.</summary>
    private readonly IDictionaryLookup? _dictionary;

    public StoryReviewService(
        IUnitOfWork unitOfWork,
        IAIStoryGenerationClient aiClient,
        IProposalCache proposalCache,
        IReviewCompletionStore? reviewCompletionStore = null,
        IExistingStoryEvaluationCache? evaluationCache = null, GrayZoneContentCheckService? moderation = null,
        ListeningInteractionGenerator? listeningGenerator = null,
        StoryPlatform.Application.Features.TokenQuota.Interfaces.ITokenQuotaService? tokenQuota = null,
        IAccountAiActivityService? aiActivity = null,
        StoryPlatform.Application.Features.CreatorAssistance.Interfaces.ICreatorAssistanceAiClient? assistance = null,
        LearningItemGenerator? learningItems = null,
        ILearningRegenerationLedger? regenerations = null,
        IDictionaryLookup? dictionary = null)
    {
        _regenerations = regenerations;
        _dictionary = dictionary;
        _assistance = assistance;
        _learningItems = learningItems ?? new LearningItemGenerator(aiClient, new LearningBatchOptions());
        _tokenQuota = tokenQuota;
        _unitOfWork = unitOfWork;
        _aiActivity = aiActivity ?? new StoryPlatform.Application.Features.AiActivity.Services.AccountAiActivityService(unitOfWork);
        _aiClient = aiClient;
        _proposalCache = proposalCache;
        _reviewCompletionStore = reviewCompletionStore;
        _evaluationCache = evaluationCache; _moderation = moderation;
        _storyRepo = unitOfWork.Repository<Story>();
        _versionRepo = unitOfWork.Repository<StoryVersion>();
        _vocabRepo = unitOfWork.Repository<StoryVocabulary>();
        _quizRepo = unitOfWork.Repository<QuizItem>();
        _listening = listeningGenerator ?? new ListeningInteractionGenerator(unitOfWork, aiClient);
    }

    #region Package

    public async Task<ReviewPackageDto> GetReviewPackageAsync(int userId, int storyId, CancellationToken cancellationToken = default)
    {
        await AuthorizeCreatorOperationAsync(userId, storyId, cancellationToken);
        var story = await _storyRepo.FirstOrDefaultAsync(s => s.Id == storyId, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("Story");
        if (StoryPlatform.Application.Common.ParentStoryContext.IsEditorStory(story)) throw new ConflictException("PARENT_MANUAL_USE_AUTHORING_API");
        GenerationStoryAccess.EnsureSupported(story);
        await EnsureReviewPermissionAsync(story, userId, cancellationToken);

        var version = await _versionRepo.FirstOrDefaultAsync(v => v.StoryId == storyId && v.IsCurrent, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("StoryVersion");

        var vocabCount = await _vocabRepo.CountAsync(v => v.StoryVersionId == version.Id, cancellationToken);
        var quizCount = await _quizRepo.CountAsync(q => q.StoryVersionId == version.Id, cancellationToken);

        var readability = ReadabilityCalculator.Calculate(version.Content, story.Language);
        var readingMediaOnly = story.OutputMode == StoryOutputMode.ReadingMediaOnly;

        var listening = await InspectListeningAsync(story, version, cancellationToken);

        return new ReviewPackageDto
        {
            AssistanceRevisionToken = story.Source == StorySource.Ai && story.Status == StoryStatus.ContentReview && story.AuthorUserId == userId
                ? story.AuthoringRevisionToken : null,
            StoryId = storyId,
            OutputMode = StoryOutputModeContract.Format(story.OutputMode),
            StoryVersionId = version.Id,
            StoryStatus = story.Status.ToString(),
            Title = version.Title,
            Content = version.Content ?? string.Empty,
            Lesson = version.Lesson ?? string.Empty,
            LessonMessage = version.LessonMessage,
            ReadabilityAlgorithm = readability.Algorithm,
            ReadabilityFkgl = version.ReadabilityFkgl ?? readability.Fkgl,
            ReadabilityFre = version.ReadabilityFre ?? readability.Fre,
            Vocabulary = new ArtifactStatusDto { State = readingMediaOnly ? "skipped" : vocabCount > 0 ? "completed" : "pending", ItemCount = vocabCount },
            Quiz = new ArtifactStatusDto { State = readingMediaOnly ? "skipped" : quizCount > 0 ? "completed" : "pending", ItemCount = quizCount },
            Listening = new ArtifactStatusDto
            {
                State = !listening.Required ? "skipped" : listening.Valid ? "completed" : "pending",
                ItemCount = listening.Inspection?.Items.Count ?? 0
            },
            CanEdit = story.Status == StoryStatus.ContentReview,
            CanApprove = story.Scope != StoryScope.Creator && story.Status == StoryStatus.ContentReview,
            CanConfirmContent = story.Scope == StoryScope.Creator && story.Status == StoryStatus.ContentReview,
            CanReject = story.Status == StoryStatus.ContentReview
        };
    }

    #endregion

    #region Story Review

    public async Task<StoryReviewDto> GetStoryForReviewAsync(int userId, int storyId, CancellationToken cancellationToken = default)
    {
        await AuthorizeCreatorOperationAsync(userId, storyId, cancellationToken);
        var story = await _storyRepo.GetByIdAsync(storyId, cancellationToken)
                    ?? throw new NotFoundException("Story");
        if (StoryPlatform.Application.Common.ParentStoryContext.IsEditorStory(story)) throw new ConflictException("PARENT_MANUAL_USE_AUTHORING_API");
        GenerationStoryAccess.EnsureSupported(story);
        await EnsureContentPermissionAsync(story, userId, cancellationToken);
        var version = await _versionRepo.FirstOrDefaultAsync(v => v.StoryId == storyId && v.IsCurrent, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("StoryVersion");
        var readability = ReadabilityCalculator.Calculate(version.Content, story.Language);

        return new StoryReviewDto
        {
            StoryId = storyId,
            OutputMode = StoryOutputModeContract.Format(story.OutputMode),
            VersionId = version.Id,
            Title = version.Title,
            Description = story.Description,
            Content = version.Content ?? string.Empty,
            Lesson = version.Lesson ?? string.Empty,
            LessonMessage = version.LessonMessage,
            ReadabilityAlgorithm = readability.Algorithm,
            ReadabilityFkgl = version.ReadabilityFkgl ?? readability.Fkgl,
            ReadabilityFre = version.ReadabilityFre ?? readability.Fre,
            SafetyWarnings = ReadSafetyWarnings(story, version)
        };
    }

    private static IReadOnlyList<StorySafetyWarningDto> ReadSafetyWarnings(Story story, StoryVersion version)
    {
        if (story.Scope != StoryScope.Parent)
            return [];

        var assessment = GrayZoneWorkflowService.ReadAssessment(version);
        if (assessment is null || assessment.Zone != ModerationZone.GrayZone)
            return [];

        var zone = version.Moderation.ModerationZone ?? assessment.Zone;
        if (zone != ModerationZone.GrayZone)
            return [];

        return (assessment.Findings ?? [])
            .Where(f => f is not null)
            .Select(f => new StorySafetyWarningDto
            {
                Category = f.Category ?? string.Empty,
                Reason = GrayZoneEvaluator.Redact(f.Reason ?? string.Empty),
                Kind = f.Kind ?? string.Empty,
                Name = f.Name ?? string.Empty,
                StartOffset = f.StartOffset,
                EndOffset = f.EndOffset
            })
            .ToArray();
    }

    public async Task<StoryReviewDto> UpdateStoryAsync(int userId, int storyId, UpdateStoryRequestDto input, CancellationToken cancellationToken = default)
    {
        await AuthorizeCreatorOperationAsync(userId, storyId, cancellationToken);
        if (string.IsNullOrWhiteSpace(input.Title) || string.IsNullOrWhiteSpace(input.Content) || string.IsNullOrWhiteSpace(input.Lesson))
        {
            throw new BadRequestException("Bạn cần nhập đủ tiêu đề, nội dung và bài học.");
        }
        if (input.Title.Trim().Length > StoryVersion.TitleMaxLength)
            throw new BadRequestException($"Tiêu đề truyện tối đa {StoryVersion.TitleMaxLength} ký tự.");

        // Phase 4 hardening: KHÔNG ghi đè current version.
        // Mọi chỉnh sửa phải tạo StoryVersion mới (EditType = HumanEdited) để bảo toàn audit trail.
        var story = await _storyRepo.GetByIdAsync(storyId, cancellationToken)
                    ?? throw new NotFoundException("Story");
        if (StoryPlatform.Application.Common.ParentStoryContext.IsEditorStory(story)) throw new ConflictException("PARENT_MANUAL_USE_AUTHORING_API");
        GenerationStoryAccess.EnsureSupported(story);
        await EnsureContentPermissionAsync(story, userId, cancellationToken);
        EnsureContentEditable(story);
        await EnsureFamilyTextOpenAsync(story, cancellationToken);
        // Chốt lời nhắn và mô tả trước khi chấm an toàn: đoạn được chấm phải đúng là đoạn được lưu và bé sẽ gặp.
        var descriptionSent = input.Description is not null;
        input = input with
        {
            LessonMessage = await ResolveLessonMessageAsync(storyId, input, cancellationToken),
            Description = ResolveDescription(story.Description, input.Description)
        };

        decimal? creatorSafetyScore = null;
        if (story.Scope == StoryScope.Creator)
        {
            await RequireEditableCreatorVersionAsync(story, userId, input.VersionId, cancellationToken);
            var context = await LoadCreatorContextAsync(story, cancellationToken);
            var safety = await _aiClient.EvaluateContentSafetyAsync(new EvaluateContentSafetyRequest
            {
                RequestId = $"creator-edit-{storyId}-{input.VersionId}-{Guid.NewGuid():N}",
                AgeBand = context.AgeBand,
                Language = context.Language,
                BlockedTopics = context.BlockedCategoryTerms ?? context.BlockedCategoryCodes,
                RestrictedTopics = context.RestrictedCategoryTerms ?? context.RestrictedCategoryCodes,
                Story = new StoryContentDto
                {
                    Title = input.Title,
                    Description = input.Description,
                    Lesson = input.Lesson,
                    LessonMessage = input.LessonMessage,
                    StorySections = [new StorySectionDto(1, string.Empty, input.Content)]
                }
            }, cancellationToken);
            creatorSafetyScore = (decimal)(safety.SafetyScore ?? (safety.IsAllowed ? 100d : 0d));
            if (!safety.IsAllowed || creatorSafetyScore < context.SafetyScoreThreshold)
                throw new BadRequestException("CONTENT_SAFETY_SCORE_NOT_MET");
        }
        else
        {
            // Bản sửa tay mới của Parent cần điểm an toàn riêng; để null thì bước duyệt coi là 0 và chặn mãi.
            creatorSafetyScore = await EvaluateParentEditSafetyAsync(story, input, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync(storyId, cancellationToken);
            // GetById uses EF Find: discard its tracked pre-provider copy before reading fresh rows.
            story = await _storyRepo.FirstOrDefaultAsync(x => x.Id == storyId, cancellationToken: cancellationToken)
                ?? throw new NotFoundException("Story");
            await EnsureContentPermissionAsync(story, userId, cancellationToken);
            EnsureContentEditable(story);
            await EnsureFamilyTextOpenAsync(story, cancellationToken);
            var currentVersion = story.Scope == StoryScope.Creator
                ? await RequireEditableCreatorVersionAsync(story, userId, input.VersionId, cancellationToken)
                : await _versionRepo.FirstOrDefaultAsync(
                    v => v.Id == input.VersionId && v.StoryId == storyId && v.IsCurrent,
                    cancellationToken: cancellationToken) ?? throw new NotFoundException("StoryVersion");
            await CreatorPublicationGuard.EnsureWritableAsync(_unitOfWork, storyId, input.VersionId, cancellationToken, contentMutation: true);

            // Tạo version mới với EditType = HumanEdited, version_no = current + 1.
            var assistanceProvenance = await ValidateReviewAssistanceAsync(userId, story, currentVersion.Id, input.AssistanceReferences, cancellationToken);
            var versions = await _versionRepo.FindAsync(
                v => v.StoryId == storyId, cancellationToken: cancellationToken);
            var nextVersionNo = versions.Select(v => v.VersionNo).DefaultIfEmpty().Max() + 1;

            currentVersion.IsCurrent = false;
            _versionRepo.Update(currentVersion);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            var readability = ReadabilityCalculator.Calculate(input.Content, story.Language);

            var newVersion = new StoryVersion
            {
                StoryId = storyId,
                VersionNo = nextVersionNo,
                BaseVersionId = currentVersion.Id,
                EditType = VersionEditType.HumanEdited,
                EditorUserId = userId,
                Title = input.Title.Trim(),
                Content = input.Content.Trim(),
                Lesson = input.Lesson.Trim(),
                LessonMessage = input.LessonMessage,
                OutlineOpening = currentVersion.OutlineOpening,
                OutlineDevelopment = currentVersion.OutlineDevelopment,
                OutlineEnding = currentVersion.OutlineEnding,
                ReadabilityFkgl = readability.Fkgl,
                ReadabilityFre = readability.Fre,
                SafetyScore = creatorSafetyScore,
                IsCurrent = true,
                OutlineApprovedAt = currentVersion.OutlineApprovedAt,
                OutlineApprovedByUserId = currentVersion.OutlineApprovedByUserId
            };
            newVersion.AuthoringMetadata.AssistanceProvenanceJson = assistanceProvenance;
            await _versionRepo.AddAsync(newVersion, cancellationToken);
            story.AuthoringRevisionToken = Guid.NewGuid().ToString("N");

            // Đồng bộ Story header cho khớp với current version.
            story.Title = newVersion.Title;
            story.Content = newVersion.Content;
            story.MoralLesson = newVersion.Lesson;
            if (descriptionSent) story.Description = input.Description;
            _storyRepo.Update(story);

            // Học liệu (từ vựng, câu hỏi, tương tác lúc nghe) được chép sang bản mới, câu trích dời theo chỗ sửa.
            // Mục nào dính tới đoạn vừa sửa sẽ không còn khớp và bị đánh dấu cần xem lại ở bước kiểm tra trước khi duyệt.
            // Bản cũ giữ nguyên học liệu của nó để còn audit trail.
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            await CarryLearningArtifactsAsync(currentVersion, newVersion, userId, cancellationToken);

            await _unitOfWork.CommitTransactionAsync(cancellationToken);

            return new StoryReviewDto
            {
                StoryId = storyId,
                OutputMode = StoryOutputModeContract.Format(story.OutputMode),
                VersionId = newVersion.Id,
                Title = newVersion.Title,
                Description = story.Description,
                Content = newVersion.Content,
                Lesson = newVersion.Lesson,
                LessonMessage = newVersion.LessonMessage,
                ReadabilityAlgorithm = readability.Algorithm,
                ReadabilityFkgl = newVersion.ReadabilityFkgl,
                ReadabilityFre = newVersion.ReadabilityFre
            };
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>null = client không gửi: giữ lời nhắn đang có. Truyện vốn không có lời nhắn thì gửi trống vẫn là không có.</summary>
    private async Task<string?> ResolveLessonMessageAsync(int storyId, UpdateStoryRequestDto input, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(input.LessonMessage))
        {
            var message = input.LessonMessage.Trim();
            return LessonMessageIssue(message) is { } issue ? throw new BadRequestException(issue) : message;
        }
        var saved = (await _versionRepo.FirstOrDefaultAsync(
            v => v.Id == input.VersionId && v.StoryId == storyId, cancellationToken: ct))?.LessonMessage;
        if (input.LessonMessage is not null && saved is not null)
            throw new BadRequestException(LessonMessageIssue(string.Empty)!);
        return saved;
    }

    /// <summary>null = client không gửi: giữ mô tả đang có. Gộp khoảng trắng thành một dòng như mô tả do AI viết.</summary>
    private static string? ResolveDescription(string? saved, string? sent)
    {
        if (sent is null) return saved;
        var description = string.Join(' ', sent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (description.Length == 0)
            return string.IsNullOrWhiteSpace(saved) ? saved : throw new BadRequestException("Mô tả truyện đang trống. Hãy viết vài câu giới thiệu truyện.");
        return description.Length <= Story.DescriptionMaxLength ? description
            : throw new BadRequestException($"Mô tả truyện tối đa {Story.DescriptionMaxLength} ký tự.");
    }

    private static string? LessonMessageIssue(string message) =>
        string.IsNullOrWhiteSpace(message) ? "Bài học cho bé đang trống. Hãy viết vài câu bé sẽ nghe sau khi đọc xong."
        : message.Length > StoryVersion.LessonMessageMaxLength ? $"Bài học cho bé tối đa {StoryVersion.LessonMessageMaxLength} ký tự."
        : null;

    public async Task<CreateProposalResponseDto> CreateProposalAsync(int userId, int storyId, PartialEditRequestDto input, CancellationToken cancellationToken = default)
    {
        await AuthorizeCreatorOperationAsync(userId, storyId, cancellationToken);
        var sourceStory = await _storyRepo.GetByIdAsync(storyId, cancellationToken) ?? throw new NotFoundException("Story");
        await EnsureContentPermissionAsync(sourceStory, userId, cancellationToken);
        EnsureContentEditable(sourceStory);
        await EnsureFamilyTextOpenAsync(sourceStory, cancellationToken);
        var version = await _versionRepo.FirstOrDefaultAsync(v => v.Id == input.VersionId && v.StoryId == storyId, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("StoryVersion");
        if (!version.IsCurrent) throw new ConflictException("STALE_STORY_VERSION");

        var currentContent = version.Content ?? string.Empty;
        if (string.IsNullOrWhiteSpace(input.Instruction) ||
            input.Selection.Start < 0 ||
            input.Selection.EndExclusive <= input.Selection.Start ||
            input.Selection.EndExclusive > currentContent.Length)
        {
            throw new BadRequestException("A valid text selection and edit instruction are required.");
        }

        var selectedText = currentContent[input.Selection.Start..input.Selection.EndExclusive];
        if (!string.IsNullOrEmpty(input.Selection.Text) &&
            !string.Equals(input.Selection.Text, selectedText, StringComparison.Ordinal))
        {
            throw new BadRequestException("Đoạn bạn chọn không còn khớp với nội dung truyện hiện tại. Bạn tải lại trang rồi chọn lại nhé.");
        }

        var replacement = await RewriteSelectionAsync(sourceStory, version, input, selectedText, cancellationToken);

        var proposal = new AIProposalDto
        {
            RequestedByUserId = userId,
            StoryId = storyId,
            StoryVersionId = version.Id,
            ArtifactType = "story",
            OperationType = "partial_edit",
            OriginalContent = JsonSerializer.SerializeToElement(new
            {
                content = currentContent,
                start = input.Selection.Start,
                endExclusive = input.Selection.EndExclusive,
                selectedText
            }),
            SuggestedContent = JsonSerializer.SerializeToElement(new { content = replacement }),
            Status = "pending",
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddHours(1)
        };

        var proposalId = await _proposalCache.CreateAsync(proposal);
        return new CreateProposalResponseDto { ProposalId = proposalId, Message = "AI đã đề xuất bản sửa. Bạn xem trước rồi quyết định nhé." };
    }

    #endregion

    #region Vocabulary Review

    public async Task<VocabularyReviewDto> GetVocabularyForReviewAsync(int userId, int storyId, CancellationToken cancellationToken = default)
    {
        await AuthorizeCreatorOperationAsync(userId, storyId, cancellationToken);
        await EnsureLearningModeAsync(userId, storyId, cancellationToken);
        var version = await _versionRepo.FirstOrDefaultAsync(v => v.StoryId == storyId && v.IsCurrent, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("StoryVersion");

        var allItems = await _vocabRepo.FindAsync(v => v.StoryVersionId == version.Id, cancellationToken: cancellationToken);
        var items = allItems.Select(v => new DTOs.VocabularyItemDto { Id = v.Id, Term = v.Term, Definition = v.Definition,
            SourceQuote = v.SourceQuote, SourceStart = v.SourceStart, SourceEnd = v.SourceEnd, Example = v.Example,
            NeedsReview = LearningArtifactDetails.NeedsReview(v, version.Content ?? string.Empty) }).ToList();

        return new VocabularyReviewDto
        {
            StoryId = storyId,
            VersionId = version.Id,
            Items = items,
            Regeneration = await RegenerationAsync(storyId, LearningPart.Vocabulary, cancellationToken)
        };
    }

    /// <summary>null khi chưa gắn sổ đếm.</summary>
    private async Task<RegenerationCounterDto?> RegenerationAsync(int storyId, LearningPart part, CancellationToken cancellationToken) =>
        _regenerations is null ? null : RegenerationCounterDto.From((await _regenerations.GetUsageAsync(storyId, cancellationToken)).For(part));

    public Task<VocabularyReviewDto> UpdateVocabularyAsync(int userId, int storyId, UpdateVocabularyRequestDto input, CancellationToken cancellationToken = default) =>
        CreatorPublicationGuard.WriteAsync(_unitOfWork, storyId, input.VersionId,
            () => UpdateVocabularyCoreAsync(userId, storyId, input, cancellationToken), cancellationToken);

    private async Task<VocabularyReviewDto> UpdateVocabularyCoreAsync(int userId, int storyId, UpdateVocabularyRequestDto input, CancellationToken cancellationToken)
    {
        await AuthorizeCreatorOperationAsync(userId, storyId, cancellationToken);
        await EnsureLearningModeAsync(userId, storyId, cancellationToken, contentEdit: true);
        var version = await _versionRepo.FirstOrDefaultAsync(v => v.Id == input.VersionId && v.StoryId == storyId, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("StoryVersion");

        var normalizedTerms = input.Items.Select(item => item.Term.Trim()).ToArray();
        if (input.Items.Any(item => string.IsNullOrWhiteSpace(item.Term) || string.IsNullOrWhiteSpace(item.Definition)) ||
            normalizedTerms.Distinct(StringComparer.OrdinalIgnoreCase).Count() != normalizedTerms.Length)
        {
            throw new BadRequestException("Mỗi từ vựng cần có từ và giải nghĩa, và các từ không được trùng nhau.");
        }

        var storyContent = version.Content ?? string.Empty;
        if (normalizedTerms.Any(term => !storyContent.Contains(term, StringComparison.OrdinalIgnoreCase)))
        {
            throw new BadRequestException("Mỗi từ vựng phải xuất hiện trong nội dung truyện.");
        }

        var existingItems = await _vocabRepo.FindAsync(v => v.StoryVersionId == input.VersionId, cancellationToken: cancellationToken);
        var existingIds = existingItems.Select(v => v.Id).ToHashSet();

        var inputIds = input.Items.Where(i => i.Id.HasValue).Select(i => i.Id!.Value).ToHashSet();

        // Delete removed items
        var toDelete = existingIds.Except(inputIds);
        foreach (var id in toDelete)
        {
            var item = existingItems.FirstOrDefault(v => v.Id == id);
            if (item != null) _vocabRepo.Delete(item);
        }

        // Update existing and add new
        foreach (var item in input.Items)
        {
            if (item.Id.HasValue)
            {
                var existing = existingItems.FirstOrDefault(v => v.Id == item.Id);
                if (existing != null)
                {
                    LearningArtifactDetails.Apply(existing, item, storyContent);
                    existing.Term = item.Term.Trim();
                    existing.Definition = item.Definition.Trim();
                    _vocabRepo.Update(existing);
                }
            }
            else
            {
                var created = new StoryVocabulary
                {
                    StoryVersionId = input.VersionId,
                    Term = item.Term.Trim(),
                    Definition = item.Definition.Trim()
                };
                LearningArtifactDetails.Apply(created, item, storyContent);
                await _vocabRepo.AddAsync(created, cancellationToken);
            }
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return await GetVocabularyForReviewAsync(userId, storyId, cancellationToken);
    }

    public async Task<CreateProposalResponseDto> CreateVocabularyProposalAsync(int userId, int storyId, CancellationToken cancellationToken = default)
    {
        await AuthorizeCreatorOperationAsync(userId, storyId, cancellationToken);
        await EnsureLearningModeAsync(userId, storyId, cancellationToken, contentEdit: true);
        var version = await _versionRepo.FirstOrDefaultAsync(v => v.StoryId == storyId && v.IsCurrent, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("StoryVersion");

        var current = (await GetVocabularyForReviewAsync(userId, storyId, cancellationToken)).Items;
        var audience = await _storyRepo.GetByIdAsync(storyId, cancellationToken) ?? throw new NotFoundException("Story", storyId);
        var source = await LearningSourceAsync(audience, version, cancellationToken);
        return await _regenerations.CountAsync(storyId, userId, LearningPart.Vocabulary, async () =>
        {
            var items = await _learningItems.VocabularyAsync(source, cancellationToken);
            if (items.Count == 0) throw new InvalidOperationException("Không thể trích xuất từ vựng phù hợp từ câu chuyện.");

            var proposal = new AIProposalDto
            {
                RequestedByUserId = userId,
                StoryId = storyId,
                StoryVersionId = version.Id,
                ArtifactType = "vocabulary",
                OperationType = "regenerate",
                OriginalContent = JsonSerializer.SerializeToElement(new { items = current }, ProposalJsonOptions),
                SuggestedContent = JsonSerializer.SerializeToElement(new { items }, ProposalJsonOptions),
                Status = "pending",
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddHours(1)
            };

            var proposalId = await _proposalCache.CreateAsync(proposal);
            return new CreateProposalResponseDto { ProposalId = proposalId, Message = "AI đã đề xuất từ vựng. Bạn xem trước rồi quyết định nhé." };
        }, cancellationToken);
    }

    #endregion

    #region Quiz Review

    public async Task<QuizReviewDto> GetQuizForReviewAsync(int userId, int storyId, CancellationToken cancellationToken = default)
    {
        await AuthorizeCreatorOperationAsync(userId, storyId, cancellationToken);
        await EnsureLearningModeAsync(userId, storyId, cancellationToken);
        var version = await _versionRepo.FirstOrDefaultAsync(v => v.StoryId == storyId && v.IsCurrent, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("StoryVersion");
        return await BuildQuizReviewAsync(storyId, version, cancellationToken) with
        {
            Regeneration = await RegenerationAsync(storyId, LearningPart.Quiz, cancellationToken)
        };
    }

    /// <summary>Truyện Creator đã công khai (Ready, chưa lưu trữ): tương tác + câu đố của bản hiện hành cho mọi tài khoản xem thư viện.</summary>
    public async Task<CommunityLearningPreviewDto> GetPublishedLearningPreviewAsync(int storyId, CancellationToken cancellationToken = default)
    {
        var story = await _storyRepo.GetByIdAsync(storyId, cancellationToken);
        if (story is null || story.IsDeleted || story.Scope != StoryScope.Creator || !story.IsPublished
            || story.Status != StoryStatus.Ready || story.ArchivedAt != null)
            throw new NotFoundException("Story", storyId);
        var version = await _versionRepo.FirstOrDefaultAsync(v => v.StoryId == storyId && v.IsCurrent, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("StoryVersion");
        if (story.OutputMode != StoryOutputMode.Learning)
            return new CommunityLearningPreviewDto { StoryId = storyId, VersionId = version.Id };
        var listening = await BuildListeningReviewAsync(story, version, cancellationToken);
        var quiz = await BuildQuizReviewAsync(storyId, version, cancellationToken);
        return new CommunityLearningPreviewDto
        {
            StoryId = storyId,
            VersionId = version.Id,
            Listening = listening.Required && listening.Items.Count > 0 ? listening : null,
            Quiz = quiz.Items.Count > 0 ? quiz : null
        };
    }

    private async Task<QuizReviewDto> BuildQuizReviewAsync(int storyId, StoryVersion version, CancellationToken cancellationToken)
    {
        var allItems = await _quizRepo.FindAsync(q => q.StoryVersionId == version.Id, cancellationToken: cancellationToken);
        var items = allItems.Select(q => new DTOs.QuizItemDto
        {
            Id = q.Id,
            Type = q.Type.ToString(),
            Question = q.Question,
            CorrectAnswer = q.CorrectAnswer,
            SourceQuote = q.SourceQuote, SourceStart = q.SourceStart, SourceEnd = q.SourceEnd,
            NeedsReview = LearningArtifactDetails.NeedsReview(q, version.Content ?? string.Empty),
            Explanation = q.Explanation, Hint = q.Hint, LearningGoal = q.LearningGoal,
            OptionFeedback = string.IsNullOrEmpty(q.OptionFeedbackJson) ? null : JsonSerializer.Deserialize<List<string>>(q.OptionFeedbackJson),
            Choices = string.IsNullOrEmpty(q.Choices) ? null : JsonSerializer.Deserialize<List<string>>(q.Choices)
        }).ToList();

        return new QuizReviewDto
        {
            StoryId = storyId,
            VersionId = version.Id,
            Items = items
        };
    }

    public Task<QuizReviewDto> UpdateQuizAsync(int userId, int storyId, UpdateQuizRequestDto input, CancellationToken cancellationToken = default) =>
        CreatorPublicationGuard.WriteAsync(_unitOfWork, storyId, input.VersionId,
            () => UpdateQuizCoreAsync(userId, storyId, input, cancellationToken), cancellationToken);

    private async Task<QuizReviewDto> UpdateQuizCoreAsync(int userId, int storyId, UpdateQuizRequestDto input, CancellationToken cancellationToken)
    {
        await AuthorizeCreatorOperationAsync(userId, storyId, cancellationToken);
        await EnsureLearningModeAsync(userId, storyId, cancellationToken, contentEdit: true);
        var version = await _versionRepo.FirstOrDefaultAsync(v => v.Id == input.VersionId && v.StoryId == storyId, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("StoryVersion");

        foreach (var item in input.Items)
        {
            if (!Enum.TryParse<QuizType>(item.Type, true, out var type) || string.IsNullOrWhiteSpace(item.Question))
            {
                throw new BadRequestException("Mỗi câu hỏi cần có dạng câu hỏi và nội dung câu hỏi hợp lệ.");
            }

            if (type == QuizType.MultipleChoice &&
                (item.Choices is null || item.Choices.Count < 2 || string.IsNullOrWhiteSpace(item.CorrectAnswer) ||
                 !item.Choices.Contains(item.CorrectAnswer, StringComparer.OrdinalIgnoreCase)))
            {
                throw new BadRequestException("Câu hỏi trắc nghiệm cần ít nhất hai lựa chọn và một đáp án đúng nằm trong các lựa chọn.");
            }

            if (type == QuizType.TrueFalse && !bool.TryParse(item.CorrectAnswer, out _))
            {
                throw new BadRequestException("Câu hỏi đúng/sai cần chọn đáp án Đúng hoặc Sai.");
            }

            if (type == QuizType.ShortAnswer && string.IsNullOrWhiteSpace(item.CorrectAnswer))
            {
                throw new BadRequestException("Câu hỏi trả lời ngắn cần có đáp án đúng.");
            }
        }

        var existingItems = await _quizRepo.FindAsync(q => q.StoryVersionId == input.VersionId, cancellationToken: cancellationToken);
        var existingIds = existingItems.Select(q => q.Id).ToHashSet();

        var inputIds = input.Items.Where(i => i.Id.HasValue).Select(i => i.Id!.Value).ToHashSet();

        // Delete removed items
        var toDelete = existingIds.Except(inputIds);
        foreach (var id in toDelete)
        {
            var item = existingItems.FirstOrDefault(q => q.Id == id);
            if (item != null) _quizRepo.Delete(item);
        }

        // Update existing and add new
        foreach (var item in input.Items)
        {
            if (item.Id.HasValue)
            {
                var existing = existingItems.FirstOrDefault(q => q.Id == item.Id);
                if (existing != null)
                {
                    LearningArtifactDetails.Apply(existing, item, version.Content ?? "");
                    existing.Type = Enum.Parse<QuizType>(item.Type, true);
                    existing.Question = item.Question.Trim();
                    existing.CorrectAnswer = item.CorrectAnswer?.Trim();
                    existing.Choices = item.Choices != null ? JsonSerializer.Serialize(item.Choices) : null;
                    _quizRepo.Update(existing);
                }
            }
            else
            {
                var created = new QuizItem
                {
                    StoryVersionId = input.VersionId,
                    Type = Enum.Parse<QuizType>(item.Type, true),
                    Question = item.Question.Trim(),
                    CorrectAnswer = item.CorrectAnswer?.Trim(),
                    Choices = item.Choices != null ? JsonSerializer.Serialize(item.Choices) : null
                };
                LearningArtifactDetails.Apply(created, item, version.Content ?? "");
                await _quizRepo.AddAsync(created, cancellationToken);
            }
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return await GetQuizForReviewAsync(userId, storyId, cancellationToken);
    }

    public async Task<CreateProposalResponseDto> CreateQuizProposalAsync(int userId, int storyId, CancellationToken cancellationToken = default)
    {
        await AuthorizeCreatorOperationAsync(userId, storyId, cancellationToken);
        await EnsureLearningModeAsync(userId, storyId, cancellationToken, contentEdit: true);
        var version = await _versionRepo.FirstOrDefaultAsync(v => v.StoryId == storyId && v.IsCurrent, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("StoryVersion");

        var current = (await BuildQuizReviewAsync(storyId, version, cancellationToken)).Items;
        var vocabItems = await _vocabRepo.FindAsync(v => v.StoryVersionId == version.Id, cancellationToken: cancellationToken);
        var vocabulary = vocabItems.Select(LearningArtifactDetails.ToGenerated).ToList();
        var audience = await _storyRepo.GetByIdAsync(storyId, cancellationToken) ?? throw new NotFoundException("Story", storyId);
        var source = await LearningSourceAsync(audience, version, cancellationToken);
        return await _regenerations.CountAsync(storyId, userId, LearningPart.Quiz, async () =>
        {
            var items = await _learningItems.QuizAsync(source, vocabulary, cancellationToken);
            if (items.Count == 0) throw new InvalidOperationException("Không thể tạo câu hỏi đọc hiểu từ câu chuyện.");

            var proposal = new AIProposalDto
            {
                RequestedByUserId = userId,
                StoryId = storyId,
                StoryVersionId = version.Id,
                ArtifactType = "quiz",
                OperationType = "regenerate",
                OriginalContent = JsonSerializer.SerializeToElement(new { items = current }, ProposalJsonOptions),
                SuggestedContent = JsonSerializer.SerializeToElement(new { items }, ProposalJsonOptions),
                Status = "pending",
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddHours(1)
            };

            var proposalId = await _proposalCache.CreateAsync(proposal);
            return new CreateProposalResponseDto { ProposalId = proposalId, Message = "AI đã đề xuất câu hỏi. Bạn xem trước rồi quyết định nhé." };
        }, cancellationToken);
    }

    #endregion

    #region Validation & Approval

    public async Task<bool> CompleteStoryReviewAsync(int userId, int storyId, CancellationToken cancellationToken = default)
    {
        await AuthorizeCreatorOperationAsync(userId, storyId, cancellationToken);
        var story = await _storyRepo.GetByIdAsync(storyId, cancellationToken)
                    ?? throw new NotFoundException("Story", storyId);
        if (StoryPlatform.Application.Common.ParentStoryContext.IsEditorStory(story)) throw new ConflictException("PARENT_MANUAL_USE_AUTHORING_API");
        GenerationStoryAccess.EnsureSupported(story);
        await EnsureReviewPermissionAsync(story, userId, cancellationToken);
        if (story.OutputMode == StoryOutputMode.ReadingMediaOnly && story.Status != StoryStatus.ContentReview)
            throw new ConflictException("STORY_NOT_READY_FOR_REVIEW");
        var version = await _versionRepo.FirstOrDefaultAsync(v => v.StoryId == storyId && v.IsCurrent, cancellationToken: cancellationToken)
                      ?? throw new NotFoundException("StoryVersion");
        _reviewCompletionStore?.MarkStoryReviewed(storyId, version.Id, userId);
        return true;
    }

    public async Task<bool> CompleteVocabularyReviewAsync(int userId, int storyId, CancellationToken cancellationToken = default)
    {
        await AuthorizeCreatorOperationAsync(userId, storyId, cancellationToken);
        await EnsureLearningModeAsync(userId, storyId, cancellationToken);
        var story = await _storyRepo.GetByIdAsync(storyId, cancellationToken)
                    ?? throw new NotFoundException("Story", storyId);
        if (StoryPlatform.Application.Common.ParentStoryContext.IsEditorStory(story)) throw new ConflictException("PARENT_MANUAL_USE_AUTHORING_API");
        GenerationStoryAccess.EnsureSupported(story);
        await EnsureReviewPermissionAsync(story, userId, cancellationToken);
        var version = await _versionRepo.FirstOrDefaultAsync(v => v.StoryId == storyId && v.IsCurrent, cancellationToken: cancellationToken)
                      ?? throw new NotFoundException("StoryVersion");
        _reviewCompletionStore?.MarkVocabularyReviewed(storyId, version.Id, userId);
        return true;
    }

    public async Task<bool> CompleteQuizReviewAsync(int userId, int storyId, CancellationToken cancellationToken = default)
    {
        await AuthorizeCreatorOperationAsync(userId, storyId, cancellationToken);
        await EnsureLearningModeAsync(userId, storyId, cancellationToken);
        var story = await _storyRepo.GetByIdAsync(storyId, cancellationToken)
                    ?? throw new NotFoundException("Story", storyId);
        if (StoryPlatform.Application.Common.ParentStoryContext.IsEditorStory(story)) throw new ConflictException("PARENT_MANUAL_USE_AUTHORING_API");
        GenerationStoryAccess.EnsureSupported(story);
        await EnsureReviewPermissionAsync(story, userId, cancellationToken);
        var version = await _versionRepo.FirstOrDefaultAsync(v => v.StoryId == storyId && v.IsCurrent, cancellationToken: cancellationToken)
                      ?? throw new NotFoundException("StoryVersion");
        _reviewCompletionStore?.MarkQuizReviewed(storyId, version.Id, userId);
        return true;
    }


    public Task<ValidationResultDto> ValidateAsync(int userId, int storyId, CancellationToken cancellationToken = default) =>
        ValidateCoreAsync(userId, storyId, false, cancellationToken);

    private async Task<ValidationResultDto> ValidateCoreAsync(int userId, int storyId, bool packageConfirmation, CancellationToken cancellationToken)
    {
        await AuthorizeCreatorOperationAsync(userId, storyId, cancellationToken);
        var checks = new List<ValidationCheckDto>();
        var issues = new List<string>();

        var story = await _storyRepo.FirstOrDefaultAsync(s => s.Id == storyId, cancellationToken: cancellationToken);
        if (story == null)
        {
            checks.Add(new ValidationCheckDto { Name = "story_exists", Passed = false, Message = "Không tìm thấy truyện." });
            return new ValidationResultDto { CanApprove = false, Checks = checks, Issues = ["Không tìm thấy truyện."] };
        }

        if (StoryPlatform.Application.Common.ParentStoryContext.IsEditorStory(story)) throw new ConflictException("PARENT_MANUAL_USE_AUTHORING_API");
        await EnsureReviewPermissionAsync(story, userId, cancellationToken);
        var readingMediaOnly = story.OutputMode == StoryOutputMode.ReadingMediaOnly;

        var version = await _versionRepo.FirstOrDefaultAsync(v => v.StoryId == storyId && v.IsCurrent, cancellationToken: cancellationToken);
        if (version == null)
        {
            checks.Add(new ValidationCheckDto { Name = "story_complete", Passed = false, Message = "Truyện chưa có phiên bản nào." });
            issues.Add("Truyện chưa có phiên bản nào.");
            return new ValidationResultDto { CanApprove = false, Checks = checks, Issues = issues };
        }

        // 1. Check story completeness
        var storyValid = !string.IsNullOrWhiteSpace(version.Title) &&
                         !string.IsNullOrWhiteSpace(version.Content) &&
                         !string.IsNullOrWhiteSpace(version.Lesson);
        checks.Add(new ValidationCheckDto { Name = "story_complete", Passed = storyValid, Message = storyValid ? null : "Tiêu đề, nội dung hoặc bài học đang trống." });
        if (!storyValid) issues.Add("Truyện chưa đủ tiêu đề, nội dung và bài học.");

        var messageIssue = version.LessonMessage is null ? null : LessonMessageIssue(version.LessonMessage);
        if (version.LessonMessage is not null)
        {
            checks.Add(new ValidationCheckDto { Name = "lesson_message", Passed = messageIssue is null, Message = messageIssue });
            if (messageIssue is not null) issues.Add(messageIssue);
        }

        // Bé nghe lời nhắn và thấy mô tả ở thư viện, nên từ bị chặn được tìm trong cả ba.
        var childText = string.Join('\n', version.Content, version.LessonMessage, story.Description);
        var safetyPolicy = await _unitOfWork.Repository<SafetyPolicy>().FirstOrDefaultAsync(
            policy => policy.ChildProfileId == story.ChildProfileId,
            cancellationToken: cancellationToken);
        if (story.Scope == StoryScope.Creator)
        {
            var context = await LoadCreatorContextAsync(story, cancellationToken);
            safetyPolicy = new SafetyPolicy
            {
                SafetyScoreThreshold = context.SafetyScoreThreshold,
                ReadabilityScoreThreshold = context.ReadabilityScoreThreshold,
                ParentalGateEnabled = true,
                RequiredApprovalMode = ApprovalMode.AlwaysManual
            };
            var prohibited = (context.BlockedCategoryTerms ?? context.BlockedCategoryCodes)
                .Where(term => !string.IsNullOrWhiteSpace(term))
                .Any(term => System.Text.RegularExpressions.Regex.IsMatch(childText,
                    $@"(?<![\p{{L}}\p{{N}}]){System.Text.RegularExpressions.Regex.Escape(term)}(?![\p{{L}}\p{{N}}])",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant));
            if (prohibited)
            {
                checks.Add(new ValidationCheckDto { Name = "creator_audience_policy", Passed = false, Message = "Nội dung thuộc nhóm bị chặn." });
                issues.Add("Nội dung thuộc nhóm bị chặn cho đối tượng độc giả.");
            }
        }

        // 2. Check Readability
        var readabilityContextCurrent = true;
        if (story.Scope == StoryScope.Parent && story.Source == StorySource.Ai)
        {
            var accepted = (await _unitOfWork.Repository<StoryGenerationRequest>().FindAsync(
                x => x.StoryId == storyId && x.Status == GenerationInputStatus.InputAccepted, cancellationToken: cancellationToken))
                .OrderByDescending(x => x.Id).FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(accepted?.ContextSnapshotJson))
            {
                var pinned = JsonSerializer.Deserialize<StoryPlatform.Application.Features.AIStoryInput.Models.AIStoryInputContextSnapshot>(accepted.ContextSnapshotJson, ProposalJsonOptions);
                readabilityContextCurrent = pinned is not null && pinned.ReadingLevel == (story.ReadingLevel ?? 2) &&
                    ContentReadabilityLimits.ForLevel(pinned.ReadingLevel, pinned.ReadabilityScoreThreshold) ==
                    ContentReadabilityLimits.ForLevel(story.ReadingLevel ?? 2, safetyPolicy?.ReadabilityScoreThreshold);
            }
            checks.Add(new ValidationCheckDto { Name = "readability_context_current", Passed = readabilityContextCurrent,
                Message = readabilityContextCurrent ? "Tiêu chí độ dễ đọc khớp với thiết lập hiện tại." : "READABILITY_POLICY_CHANGED" });
            if (!readabilityContextCurrent) issues.Add("READABILITY_POLICY_CHANGED");
        }
        var readability = ReadabilityCalculator.EvaluateForProfile(
            version.Content,
            story.Language,
            story.ReadingLevel ?? 2,
            safetyPolicy?.ReadabilityScoreThreshold);
        checks.Add(new ValidationCheckDto
        {
            Name = "readability_valid",
            Passed = readability.Passed,
            Message = $"{readability.Metrics.Algorithm}: grade={readability.Metrics.Fkgl:F2}, ease={readability.Metrics.Fre:F2}"
        });
        if (!readability.Passed)
        {
            issues.Add($"Truyện chưa đủ dễ đọc cho trình độ đọc {story.ReadingLevel ?? 2}: câu đang dài trung bình " +
                       $"{readability.Metrics.AverageWordsPerSentence:F1} từ (tối đa {readability.MaximumAverageWordsPerSentence:F1}). " +
                       "Bạn hãy rút ngắn câu và dùng từ đơn giản hơn.");
        }

        // 3. Check Safety
        var safetyPassed = !await GrayZoneGate.IsBlockedAsync(_unitOfWork, story, version, cancellationToken);
        if (!safetyPassed) issues.Add("SAFETY_MODERATION_REQUIRED");
        if (version.SafetyScore.HasValue && version.SafetyScore.Value <= 0)
        {
            safetyPassed = false;
            issues.Add("Truyện có nội dung không an toàn cho trẻ nên bị chặn.");
        }
        else if (safetyPolicy?.SafetyScoreThreshold.HasValue == true)
        {
            var threshold = safetyPolicy.SafetyScoreThreshold.Value;
            var currentScore = version.SafetyScore ?? 0m;
            if (currentScore < threshold)
            {
                safetyPassed = false;
                issues.Add($"Điểm an toàn ({currentScore:F2}) thấp hơn ngưỡng ({threshold:F2}).");
            }
        }

        if (safetyPolicy != null)
        {
            var policyCategories = await _unitOfWork.Repository<SafetyPolicyCategory>().FindAsync(
                spc => spc.SafetyPolicyId == safetyPolicy.Id && spc.Rule == PolicyRule.Blocked,
                cancellationToken: cancellationToken);
            if (policyCategories.Count > 0)
            {
                var catIds = policyCategories.Select(pc => pc.ContentCategoryId).ToList();
                var cats = await _unitOfWork.Repository<ContentCategory>().FindAsync(
                    c => catIds.Contains(c.Id) && c.IsActive, cancellationToken: cancellationToken);
                var terms = cats.SelectMany(c => new[] { c.DisplayName, c.Code })
                    .Where(t => !string.IsNullOrWhiteSpace(t))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var hit = terms.FirstOrDefault(t => childText.Contains(t, StringComparison.OrdinalIgnoreCase));
                if (hit != null)
                {
                    safetyPassed = false;
                    issues.Add($"Truyện chứa từ hoặc chủ đề bị chặn: \"{hit}\".");
                }
            }
        }
        checks.Add(new ValidationCheckDto
        {
            Name = "safety_passed",
            Passed = safetyPassed,
            Message = safetyPassed ? "Đã qua kiểm tra an toàn." : "Chưa đạt yêu cầu an toàn."
        });

        // 4. Check Profile Decision Resolution
        var profilePassed = true;
        if (story.Source == StorySource.Manual)
        {
            var cachedEval = _evaluationCache?.Get(storyId, version.Id);
            if (cachedEval != null)
            {
                if (cachedEval.Decision == ExistingStoryDecision.Blocked || !cachedEval.CanKeepOriginal)
                {
                    profilePassed = false;
                    issues.Add("Truyện có vấn đề an toàn cần xử lý trước khi duyệt.");
                }
                else if (cachedEval.Decision == ExistingStoryDecision.AdaptRecommended && version.EditType == VersionEditType.Initial)
                {
                    profilePassed = false;
                    issues.Add("Truyện nên được chỉnh cho phù hợp với bé (bằng AI hoặc tự sửa) trước khi duyệt.");
                }
            }
        }
        checks.Add(new ValidationCheckDto
        {
            Name = "profile_decision_resolved",
            Passed = profilePassed,
            Message = profilePassed ? "Đã phù hợp với hồ sơ của bé." : "Chưa phù hợp với hồ sơ của bé."
        });

        // 5. Check vocabulary
        var vocabularyItems = await _vocabRepo.FindAsync(v => v.StoryVersionId == version.Id, cancellationToken: cancellationToken);
        var vocabularyTerms = vocabularyItems.Select(item => item.Term.Trim()).ToArray();
        var vocabValid = vocabularyItems.Count >= 5 &&
                         vocabularyItems.All(item => !string.IsNullOrWhiteSpace(item.Term) && !string.IsNullOrWhiteSpace(item.Definition)) &&
                         vocabularyTerms.Distinct(StringComparer.OrdinalIgnoreCase).Count() == vocabularyTerms.Length &&
                         vocabularyTerms.All(term => (version.Content ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase));
        checks.Add(new ValidationCheckDto { Name = "vocabulary_valid", Passed = readingMediaOnly || vocabValid, Message = readingMediaOnly ? "Không áp dụng" : $"{vocabularyItems.Count} từ" });
        if (!readingMediaOnly && !vocabValid) issues.Add($"Từ vựng cần ít nhất 5 từ không trùng, có giải nghĩa và đều xuất hiện trong truyện (hiện có {vocabularyItems.Count}).");

        // 6. Check quiz
        var quizItems = await _quizRepo.FindAsync(q => q.StoryVersionId == version.Id, cancellationToken: cancellationToken);
        var quizValid = quizItems.Count >= 3 && quizItems.All(IsValidQuizItem);
        var hasAllTypes = Enum.GetValues<QuizType>().All(t => quizItems.Any(q => q.Type == t));
        var quizPassed = quizValid && hasAllTypes;
        // Học liệu chép từ bản trước khi sửa chữ: mục dính tới đoạn vừa sửa phải được xem lại.
        var outdated = vocabularyItems.Count(v => LearningArtifactDetails.NeedsReview(v, version.Content ?? string.Empty)) +
                       quizItems.Count(q => LearningArtifactDetails.NeedsReview(q, version.Content ?? string.Empty));
        checks.Add(new ValidationCheckDto { Name = "learning_sources_current", Passed = readingMediaOnly || outdated == 0,
            Message = readingMediaOnly ? "Không áp dụng" : outdated == 0 ? "Học liệu khớp với nội dung truyện." : $"{outdated} mục học liệu cần xem lại." });
        if (!readingMediaOnly && outdated > 0)
            issues.Add($"{outdated} mục từ vựng/câu hỏi cần xem lại vì đoạn truyện liên quan đã được sửa. Hãy sửa hoặc tạo lại các mục có nhãn \"Cần xem lại\".");
        checks.Add(new ValidationCheckDto { Name = "quiz_valid", Passed = readingMediaOnly || quizPassed, Message = readingMediaOnly ? "Không áp dụng" : quizPassed ? $"{quizItems.Count} câu, đủ các dạng" : "Còn thiếu dạng câu hỏi" });
        if (!readingMediaOnly && !quizPassed) issues.Add("Câu hỏi đọc hiểu cần ít nhất 3 câu hợp lệ, có đủ các dạng câu hỏi và đáp án đúng.");

        // 7. Check Artifact Bindings
        var bindingsPassed = vocabularyItems.All(v => v.StoryVersionId == version.Id) &&
                             quizItems.All(q => q.StoryVersionId == version.Id);
        checks.Add(new ValidationCheckDto
        {
            Name = "artifact_bindings_valid",
            Passed = readingMediaOnly || bindingsPassed,
            Message = readingMediaOnly ? "Không áp dụng" : bindingsPassed ? "Học liệu khớp với bản truyện hiện tại." : "Học liệu chưa khớp với bản truyện hiện tại."
        });
        if (!readingMediaOnly && !bindingsPassed) issues.Add("Học liệu chưa gắn với bản truyện hiện tại. Bạn hãy tạo lại học liệu.");

        // Tương tác lúc nghe phải khớp kế hoạch và được người duyệt xác nhận.
        var listening = await InspectListeningAsync(story, version, cancellationToken);
        var packageReviewed = packageConfirmation || await _unitOfWork.Repository<StoryAuthoringOperation>().ExistsAsync(
            x => x.StoryId == storyId && x.StoryVersionId == version.Id && x.Kind == "package-confirm", cancellationToken);
        var listeningReviewed = packageReviewed || !listening.Required || (_reviewCompletionStore?.IsListeningReviewed(storyId, version.Id) ?? false);
        checks.Add(new ValidationCheckDto
        {
            Name = "listening_valid",
            Passed = listening.Valid,
            Message = !listening.Required ? "Không áp dụng"
                : listening.Valid ? $"{listening.Inspection!.Items.Count} tương tác"
                : string.Join(", ", ListeningIssues(listening).Select(i => i.Code).Distinct())
        });
        if (!listening.Valid) issues.Add(ListeningIssueText(listening));
        checks.Add(new ValidationCheckDto
        {
            Name = "listening_reviewed",
            Passed = listeningReviewed,
            Message = !listening.Required ? "Không áp dụng" : listeningReviewed ? "Đã xác nhận" : "Chờ người duyệt xác nhận"
        });
        if (!listeningReviewed) issues.Add("Bạn cần xác nhận các tương tác khi nghe.");

        // 8. Check Review Complete
        var isMarkedComplete = _reviewCompletionStore?.IsReviewCompleted(storyId, version.Id) ?? false;
        var structurallyComplete = storyValid && vocabValid && quizPassed;
        var autoApproval = !story.EverGrayZone && safetyPolicy is { ParentalGateEnabled: false, RequiredApprovalMode: ApprovalMode.AutoPublishOnThreshold };
        var reviewComplete = packageReviewed || (readingMediaOnly
            ? (_reviewCompletionStore?.IsStoryReviewed(storyId, version.Id) ?? false) || autoApproval
            : isMarkedComplete || structurallyComplete);
        checks.Add(new ValidationCheckDto
        {
            Name = "review_complete",
            Passed = reviewComplete,
            Message = reviewComplete ? "Đã duyệt xong." : "Chưa duyệt xong."
        });
        if (!reviewComplete) issues.Add("Bạn chưa hoàn tất các bước duyệt bắt buộc.");

        var canApprove = !checks.Any(check => check.Name == "creator_audience_policy" && !check.Passed) && storyValid && messageIssue is null &&
                         readability.Passed && readabilityContextCurrent &&
                         safetyPassed &&
                         profilePassed &&
                         (readingMediaOnly || vocabValid && quizPassed && bindingsPassed && outdated == 0) &&
                         listening.Valid && listeningReviewed &&
                         reviewComplete;

        return new ValidationResultDto
        {
            CanApprove = canApprove && story.Scope != StoryScope.Creator,
            CanConfirmContent = canApprove && story.Scope == StoryScope.Creator && story.Status == StoryStatus.ContentReview,
            Checks = checks,
            Issues = issues
        };
    }

    /// <summary>Nêu tên từng loại chưa đạt và lý do, để người duyệt biết sửa chỗ nào.</summary>
    private static string ListeningIssueText(ListeningReviewState state)
    {
        var types = ListeningIssues(state).Where(x => x.Type is not null).GroupBy(x => x.Type!)
            .Select(g => $"{UserFacingMessages.ListeningTypeName(g.Key)} ({string.Join("; ", g.Select(x => x.Message).Distinct())})").ToList();
        return types.Count == 0
            ? "Các tương tác khi nghe chưa khớp kế hoạch. Bạn hãy tạo lại các loại bị lỗi thời."
            : $"Các tương tác khi nghe chưa đạt: {string.Join(", ", types)}. Bạn mở tab Khi nghe để chỉnh sửa hoặc sinh lại.";
    }

    public Task<ApproveResponseDto> ApproveAsync(int userId, int storyId, CancellationToken cancellationToken = default) =>
        ApproveCoreAsync(userId, storyId, true, cancellationToken);

    private async Task<ApproveResponseDto> ApproveCoreAsync(int userId, int storyId, bool humanReviewed, CancellationToken cancellationToken)
    {
        await QueueReviewedMediaAsync(userId, storyId, false, null, cancellationToken, humanReviewed: humanReviewed);
        return new ApproveResponseDto
        {
            Success = true,
            StoryId = storyId,
            Status = "Approved",
            ApprovedAt = DateTime.UtcNow
        };
    }

    public async Task<ConfirmCreatorContentResponseDto> ConfirmCreatorContentAsync(
        int userId, int storyId, ConfirmCreatorContentRequestDto input, CancellationToken cancellationToken = default)
    {
        if (input.VersionId <= 0) throw new BadRequestException("VersionId phải lớn hơn 0.");
        var narrationMode = StoryPlatform.Application.Features.MediaGeneration.Services.NarrationModeSelection.Normalize(input.NarrationMode);
        var versionId = await QueueReviewedMediaAsync(userId, storyId, true, input.VersionId, cancellationToken, narrationMode: narrationMode);
        return new ConfirmCreatorContentResponseDto
        {
            StoryId = storyId,
            VersionId = versionId,
            Status = "MediaProcessing",
            ConfirmedAt = DateTime.UtcNow
        };
    }

    // Content confirmation queues media only; public review remains owned by Moderator.
    private async Task<int> QueueReviewedMediaAsync(int userId, int storyId, bool creatorConfirmation,
        int? expectedVersionId, CancellationToken cancellationToken, ConfirmStoryPackageRequestDto? package = null, string? narrationMode = null,
        bool humanReviewed = true)
    {
        await AuthorizeCreatorOperationAsync(userId, storyId, cancellationToken);
        var storyForAuthorization = await _storyRepo.FirstOrDefaultAsync(
            s => s.Id == storyId, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("Story");
        await EnsureReviewPermissionAsync(storyForAuthorization, userId, cancellationToken);
        if (creatorConfirmation != (storyForAuthorization.Scope == StoryScope.Creator))
            throw new ForbiddenException("Nhà sáng tạo phải xác nhận nội dung ở bước xác nhận nội dung; duyệt công khai thuộc kiểm duyệt viên.");
        if (package is not null && await FindPackageReceiptAsync(userId, storyId, package, cancellationToken) is { } replay)
            return replay.StoryVersionId;
        if (storyForAuthorization.Status != StoryStatus.ContentReview)
            throw new ConflictException("INVALID_STORY_STATUS");

        int? evaluatedVersionId = null;
        if (_moderation?.IsConfigured == true)
        {
            var source = await _versionRepo.FirstOrDefaultAsync(x => x.StoryId == storyId && x.IsCurrent, cancellationToken: cancellationToken)
                ?? throw new ConflictException("SAVED_VERSION_REQUIRED");
            if (expectedVersionId.HasValue && source.Id != expectedVersionId.Value) throw new ConflictException("STALE_STORY_VERSION");
            await _moderation.CheckAsync(userId, storyId, source.Id, cancellationToken);
            evaluatedVersionId = source.Id;
        }
        // Preserve Parent preflight behavior; Creator validation must follow the locked version check.
        if (!creatorConfirmation && package is null)
        {
            var validation = await ValidateAsync(userId, storyId, cancellationToken);
            if (!validation.CanApprove)
                throw new BadRequestException($"Truyện chưa sẵn sàng để tạo hình ảnh và giọng đọc: {string.Join("; ", validation.Issues.Select(UserFacingMessages.Translate))}");
        }

        int versionId = 0;
        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireAccountAiActivityLockAsync(storyForAuthorization.AuthorUserId, cancellationToken);
            await _unitOfWork.AcquireTransactionLockAsync(storyId, cancellationToken);
            var story = await _storyRepo.FirstOrDefaultAsync(s => s.Id == storyId, cancellationToken: cancellationToken)
                ?? throw new NotFoundException("Story");
            if (StoryPlatform.Application.Common.ParentStoryContext.IsEditorStory(story)) throw new ConflictException("PARENT_MANUAL_USE_AUTHORING_API");
            GenerationStoryAccess.EnsureSupported(story);
            await EnsureReviewPermissionAsync(story, userId, cancellationToken);
            CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
            if (package is not null && await FindPackageReceiptAsync(userId, storyId, package, cancellationToken) is { } lockedReplay)
            {
                await _unitOfWork.CommitTransactionAsync(cancellationToken);
                return lockedReplay.StoryVersionId;
            }
            if (story.Status != StoryStatus.ContentReview)
                throw new ConflictException("INVALID_STORY_STATUS");
            var approvedVersion = await _versionRepo.FirstOrDefaultAsync(
                v => v.StoryId == storyId && v.IsCurrent && v.Content != null,
                cancellationToken: cancellationToken)
                ?? throw new BadRequestException("Truyện chưa có phiên bản hiện tại nên chưa tạo được hình ảnh và giọng đọc.");

            if (expectedVersionId.HasValue && approvedVersion.Id != expectedVersionId.Value
                || evaluatedVersionId.HasValue && approvedVersion.Id != evaluatedVersionId.Value)
                throw new ConflictException("STALE_STORY_VERSION");
            if (creatorConfirmation) await RequireActiveCreatorAsync(story, userId, cancellationToken);
            await CreatorPublicationGuard.EnsureWritableAsync(_unitOfWork, storyId, expectedVersionId, cancellationToken);
            var lockedValidation = await ValidateCoreAsync(userId, storyId, package is not null, cancellationToken);
            if (lockedValidation.Checks.Any(x => x.Name == "readability_context_current" && !x.Passed))
                throw new ConflictException("READABILITY_POLICY_CHANGED");
            if (package is not null && lockedValidation.Checks.Any(x => x.Name == "readability_valid" && !x.Passed))
                throw new ConflictException("CONTENT_READABILITY_REPAIR_REQUIRED");
            if (!(creatorConfirmation ? lockedValidation.CanConfirmContent : lockedValidation.CanApprove))
                throw new BadRequestException($"Truyện chưa sẵn sàng để tạo hình ảnh và giọng đọc: {string.Join("; ", lockedValidation.Issues.Select(UserFacingMessages.Translate))}");
            versionId = approvedVersion.Id;
            var jobs = _unitOfWork.Repository<StoryGenerationJob>();
            if (await jobs.ExistsAsync(j =>
                    j.StoryId == storyId && j.StoryVersionId == approvedVersion.Id &&
                    j.Operation == GenerationJobOperation.GenerateMediaPackage,
                    cancellationToken))
                throw new ConflictException("MEDIA_JOB_ALREADY_EXISTS");
            await _aiActivity.AdmitStoryAsync(story.AuthorUserId, story, AiActivityMode.FullCreation, cancellationToken);
            // Truyện có sẵn / viết tay (không qua sinh nội dung AI) tốn 1 lượt cho cả truyện khi sinh media (Luồng 2);
            // truyện AI đã trừ lượt lúc sinh nội dung.
            if (story.Source == StorySource.Manual && _tokenQuota != null)
                await _tokenQuota.HoldStoryCreditOnceAsync(storyId, cancellationToken);

            var sourceJob = (await jobs.FindAsync(j =>
                    j.StoryId == storyId && j.StoryVersionId == approvedVersion.Id &&
                    j.GenerationRequestId != null,
                    cancellationToken: cancellationToken))
                .OrderByDescending(j => j.Id)
                .FirstOrDefault();
            var acceptedRequest = sourceJob?.GenerationRequestId is null
                ? (await _unitOfWork.Repository<StoryGenerationRequest>().FindAsync(
                        request => request.StoryId == storyId &&
                                   request.Status == GenerationInputStatus.InputAccepted,
                        cancellationToken: cancellationToken))
                    .OrderByDescending(request => request.Id).FirstOrDefault()
                : null;
            StoryPlatform.Application.Features.MediaGeneration.Services.MediaPackageConfirmation.Invalidate(approvedVersion);
            _versionRepo.Update(approvedVersion);
            if (humanReviewed)
                await LearningArtifactDetails.ApproveHintsAsync(_unitOfWork, approvedVersion.Id, null, cancellationToken);
            var resolvedNarrationMode = StoryPlatform.Application.Features.MediaGeneration.Services.NarrationModeSelection.Normalize(narrationMode ?? package?.NarrationMode);
            await jobs.AddAsync(new StoryGenerationJob
            {
                StoryId = storyId,
                GenerationRequestId = sourceJob?.GenerationRequestId ?? acceptedRequest?.Id,
                StoryVersionId = approvedVersion.Id,
                BaseStoryVersionId = approvedVersion.Id,
                RequestedByUserId = userId,
                OperationKey = $"p5:{storyId}:{approvedVersion.Id}",
                Operation = GenerationJobOperation.GenerateMediaPackage,
                GenerationMetadataJson = StoryPlatform.Application.Features.MediaGeneration.Services.NarrationModeSelection.WriteMetadata(null, resolvedNarrationMode),
                Stage = JobStage.MediaPending,
                Status = GenerationJobStatus.Pending,
                AttemptNo = 0,
                MaxAttempts = 3,
                StartedAt = DateTime.UtcNow
            }, cancellationToken);

            story.Status = creatorConfirmation ? StoryStatus.MediaProcessing : StoryStatus.Approved;
            _storyRepo.Update(story);
            if (package is not null)
                await _unitOfWork.Repository<StoryAuthoringOperation>().AddAsync(new()
                {
                    StoryId = storyId, StoryVersionId = versionId, ActorUserId = userId,
                    OperationId = package.OperationId.Trim(), Kind = "package-confirm", RequestHash = PackageHash(storyId, versionId, resolvedNarrationMode),
                    OperationResponseJson = JsonSerializer.Serialize(new ConfirmStoryPackageResponseDto(storyId, versionId,
                        story.Status.ToString(), DateTime.UtcNow), ProposalJsonOptions)
                }, cancellationToken);

            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }

        return versionId;
    }

    public async Task<ApproveResponseDto?> EvaluateAndApplyAutoPublishAsync(
        int storyId, CancellationToken cancellationToken = default)
    {
        var story = await _storyRepo.FirstOrDefaultAsync(s => s.Id == storyId, cancellationToken: cancellationToken);
        if (story is null || story.Scope != StoryScope.Parent || story.EverGrayZone || StoryPlatform.Application.Common.ParentStoryContext.IsEditorStory(story) || story.Status != StoryStatus.ContentReview)
            return null;

        var safetyPolicy = await _unitOfWork.Repository<SafetyPolicy>().FirstOrDefaultAsync(
            policy => policy.ChildProfileId == story.ChildProfileId,
            cancellationToken: cancellationToken);

        // Nếu ParentalGateEnabled = true hoặc RequiredApprovalMode != AutoPublishOnThreshold -> fallback manual review
        if (safetyPolicy is null ||
            safetyPolicy.ParentalGateEnabled ||
            safetyPolicy.RequiredApprovalMode != ApprovalMode.AutoPublishOnThreshold)
        {
            return null;
        }

        var validation = await ValidateAsync(story.AuthorUserId, storyId, cancellationToken);
        if (!validation.CanApprove)
        {
            // Fallback manual review: giữ ContentReview
            return null;
        }

        // Tự động phê duyệt và chuyển Phase 5 Media; chưa ai đọc gợi ý câu đố nên không đánh dấu gợi ý đã duyệt.
        return await ApproveCoreAsync(story.AuthorUserId, storyId, false, cancellationToken);
    }

    public async Task<ApproveResponseDto?> EvaluateAndApplyAutoPublishForUserAsync(
        int userId, int storyId, CancellationToken cancellationToken = default)
    {
        var story = await _storyRepo.FirstOrDefaultAsync(s => s.Id == storyId, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("Story");
        await EnsureReviewPermissionAsync(story, userId, cancellationToken);
        return await EvaluateAndApplyAutoPublishAsync(storyId, cancellationToken);
    }

    public async Task<RejectStoryResponseDto> RejectAsync(int userId, int storyId, RejectStoryRequestDto input, CancellationToken cancellationToken = default)
    {
        await AuthorizeCreatorOperationAsync(userId, storyId, cancellationToken);
        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireAccountAiActivityLockAsync(userId, cancellationToken);
            await _unitOfWork.AcquireTransactionLockAsync(storyId, cancellationToken);
            var story = await _storyRepo.FirstOrDefaultAsync(
                s => s.Id == storyId, cancellationToken: cancellationToken)
                ?? throw new NotFoundException("Story");
            if (StoryPlatform.Application.Common.ParentStoryContext.IsEditorStory(story)) throw new ConflictException("PARENT_MANUAL_USE_AUTHORING_API");
            GenerationStoryAccess.EnsureSupported(story);
            await EnsureContentPermissionAsync(story, userId, cancellationToken);
            CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
            if (story.Status != StoryStatus.ContentReview)
                throw new ConflictException("INVALID_STORY_STATUS");
            if (ParentStoryContext.IsFamilyAiStory(story))
            {
                // Bé đang có quyền đọc thì phụ huynh phải thu hồi trước, để truyện không biến mất khỏi thư viện của bé ngoài ý muốn.
                if (await ParentStoryPackageService.HasActiveGrantAsync(_unitOfWork, storyId, cancellationToken))
                    throw new ConflictException("FAMILY_STORY_DELIVERED", "FAMILY_STORY_DELIVERED");
                await ParentStoryPackageService.InvalidatePackagesAsync(_unitOfWork, storyId, cancellationToken);
            }
            story.Status = StoryStatus.Rejected;
            _storyRepo.Update(story);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            await _aiActivity.ReconcileStoryAiActivityAsync(story.AuthorUserId, storyId, cancellationToken);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(cancellationToken);
            throw;
        }

        return new RejectStoryResponseDto
        {
            Success = true,
            StoryId = storyId,
            Status = "Rejected"
        };
    }

    private async Task EnsureLearningModeAsync(int userId, int storyId, CancellationToken cancellationToken, bool contentEdit = false)
    {
        var story = await _storyRepo.GetByIdAsync(storyId, cancellationToken)
                    ?? throw new NotFoundException("Story", storyId);
        if (StoryPlatform.Application.Common.ParentStoryContext.IsEditorStory(story)) throw new ConflictException("PARENT_MANUAL_USE_AUTHORING_API");
        GenerationStoryAccess.EnsureSupported(story);
        await EnsureReviewPermissionAsync(story, userId, cancellationToken);
        if (story.OutputMode != StoryOutputMode.Learning)
            throw new ConflictException("LEARNING_ARTIFACT_NOT_ENABLED");
        if (contentEdit) EnsureContentEditable(story);
    }

    /// <summary>
    /// Chỉ sửa nội dung (chữ truyện, học liệu, tương tác lúc nghe) khi truyện đang chờ duyệt nội dung. Truyện đã duyệt
    /// (đang làm media hoặc bé đã đọc) mà sửa thì bản của bé đổi ngay, không được duyệt lại và lệch ảnh/giọng đọc.
    /// Truyện của creator còn có CreatorPublicationGuard; điều kiện này áp dụng chung để phụ huynh cũng bị chặn.
    /// </summary>
    private static void EnsureContentEditable(Story story)
    {
        if (story.Status != StoryStatus.ContentReview) throw new ConflictException("INVALID_STORY_STATUS");
    }

    public async Task<decimal?> EvaluateParentSafetyAsync(int storyId, UpdateStoryRequestDto input, CancellationToken cancellationToken = default)
    {
        var story = await _storyRepo.FirstOrDefaultAsync(x => x.Id == storyId && !x.IsDeleted, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("Story", storyId);
        return await EvaluateParentEditSafetyAsync(story, input, cancellationToken);
    }

    private async Task<decimal?> EvaluateParentEditSafetyAsync(Story story, UpdateStoryRequestDto input, CancellationToken ct)
    {
        var policies = await AudiencePoliciesAsync(story, ct);
        if (policies.All(policy => policy.SafetyScoreThreshold is null)) return null;
        var policyIds = policies.Select(policy => policy.Id).ToList();
        var rules = await _unitOfWork.Repository<SafetyPolicyCategory>().FindAsync(
            x => policyIds.Contains(x.SafetyPolicyId) && !x.IsDeleted, cancellationToken: ct);
        var categoryIds = rules.Select(x => x.ContentCategoryId).ToList();
        var categories = await _unitOfWork.Repository<ContentCategory>().FindAsync(
            x => categoryIds.Contains(x.Id) && x.IsActive && !x.IsDeleted, cancellationToken: ct);
        List<string> Terms(PolicyRule rule) => categories
            .Where(c => rules.Any(r => r.ContentCategoryId == c.Id && r.Rule == rule))
            .SelectMany(c => new[] { c.Code, c.DisplayName })
            .Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.OrdinalIgnoreCase).ToList()!;
        var safety = await _aiClient.EvaluateContentSafetyAsync(new EvaluateContentSafetyRequest
        {
            RequestId = $"parent-edit-{story.Id}-{input.VersionId}-{Guid.NewGuid():N}",
            AgeBand = story.AgeBand,
            Language = story.Language,
            BlockedTopics = Terms(PolicyRule.Blocked),
            RestrictedTopics = Terms(PolicyRule.Restricted),
            Story = new StoryContentDto
            {
                Title = input.Title,
                Description = input.Description,
                Lesson = input.Lesson,
                LessonMessage = input.LessonMessage,
                StorySections = [new StorySectionDto(1, string.Empty, input.Content)]
            }
        }, ct);
        // Không chặn lưu: điểm được lưu lại để bước kiểm tra trước khi duyệt báo rõ cho phụ huynh.
        return (decimal)(safety.SafetyScore ?? (safety.IsAllowed ? 100d : 0d));
    }

    private async Task<StoryPlatform.Application.Features.AIStoryInput.Models.AIStoryInputContextSnapshot> LoadCreatorContextAsync(Story story, CancellationToken ct)
    {
        var request = (await _unitOfWork.Repository<StoryGenerationRequest>().FindAsync(
            x => x.StoryId == story.Id && x.Status == GenerationInputStatus.InputAccepted,
            cancellationToken: ct)).OrderByDescending(x => x.Id).FirstOrDefault()
            ?? throw new ConflictException("CREATOR_CONTEXT_MISSING");
        var context = JsonSerializer.Deserialize<StoryPlatform.Application.Features.AIStoryInput.Models.AIStoryInputContextSnapshot>(
            request.ContextSnapshotJson, ProposalJsonOptions) ?? throw new ConflictException("CREATOR_CONTEXT_MISSING");
        GenerationStoryAccess.ValidateSnapshot(story, context);
        return context;
    }

    private async Task RequireActiveCreatorAsync(Story story, int userId, CancellationToken ct)
    {
        GenerationStoryAccess.EnsureSupported(story);
        if (story.AuthorUserId != userId) throw new NotFoundException("Story", story.Id);
        // Do not reuse a tracked account loaded before the provider call.
        var user = await _unitOfWork.Repository<UserAccount>().FirstOrDefaultAsync(x => x.Id == userId, cancellationToken: ct);
        if (user is null || user.IsDeleted || user.Role != UserRole.ContentCreator || user.Status != AccountStatus.Active ||
            user.LockedUntil > DateTime.UtcNow) throw new ForbiddenException();
    }

    private async Task<StoryVersion> RequireEditableCreatorVersionAsync(Story story, int userId, int versionId, CancellationToken ct)
    {
        await RequireActiveCreatorAsync(story, userId, ct);
        CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
        if (story.Status != StoryStatus.ContentReview) throw new ConflictException("INVALID_STORY_STATUS");
        var current = await _versionRepo.FirstOrDefaultAsync(v => v.StoryId == story.Id && v.IsCurrent && !v.IsDeleted,
            cancellationToken: ct);
        if (current is null || current.Id != versionId) throw new ConflictException("STALE_STORY_VERSION");
        await CreatorPublicationGuard.EnsureWritableAsync(_unitOfWork, story.Id, versionId, ct);
        if (await _unitOfWork.Repository<StoryGenerationJob>().ExistsAsync(j => j.StoryId == story.Id &&
            j.StoryVersionId == versionId && j.Operation == GenerationJobOperation.GenerateMediaPackage &&
            (j.Status == GenerationJobStatus.Pending || j.Status == GenerationJobStatus.Processing), ct))
            throw new ConflictException("MEDIA_JOB_ACTIVE");
        return current;
    }

    private async Task AuthorizeCreatorOperationAsync(int userId, int storyId, CancellationToken ct)
    {
        var story = await _storyRepo.GetByIdAsync(storyId, ct);
        if (story?.Scope == StoryScope.Creator)
            await GenerationStoryAccess.AuthorizeCreatorAsync(_unitOfWork, story, userId, ct);
    }

    /// <summary>
    /// Quyền xem, sửa bản truyện và huỷ ở bước duyệt. Truyện AI chung không thuộc riêng bé nào nên xét theo người tạo;
    /// các bước duyệt và học liệu của truyện một bé vẫn dùng <see cref="EnsureReviewPermissionAsync"/> và không mở cho truyện chung.
    /// </summary>
    private Task EnsureContentPermissionAsync(Story story, int userId, CancellationToken cancellationToken) =>
        ParentStoryContext.IsFamilyAiStory(story)
            ? GenerationStoryAccess.AuthorizeFamilyAsync(_unitOfWork, story, userId, cancellationToken)
            : EnsureReviewPermissionAsync(story, userId, cancellationToken);

    /// <summary>Bản chung đã chốt thì gói của các bé dựa vào nó: phải mở lại trước khi sửa.</summary>
    private async Task EnsureFamilyTextOpenAsync(Story story, CancellationToken cancellationToken)
    {
        if (ParentStoryContext.IsFamilyAiStory(story) &&
            await ParentStoryPackageService.IsContentFinalizedAsync(_unitOfWork, story.Id, cancellationToken))
            throw new ConflictException("FAMILY_AI_CONTENT_FINALIZED");
    }

    private async Task<List<SafetyPolicy>> AudiencePoliciesAsync(Story story, CancellationToken ct)
    {
        var policies = new List<SafetyPolicy>();
        foreach (var childId in ParentStoryContext.AudienceChildIds(story))
            if (await _unitOfWork.Repository<SafetyPolicy>().FirstOrDefaultAsync(
                    x => x.ChildProfileId == childId && !x.IsDeleted, cancellationToken: ct) is { } policy) policies.Add(policy);
        return policies;
    }

    private async Task EnsureReviewPermissionAsync(
        Story story, int userId, CancellationToken cancellationToken)
    {
        if (StoryPlatform.Application.Common.ParentStoryContext.IsEditorStory(story)) throw new ConflictException("PARENT_MANUAL_USE_AUTHORING_API");
        GenerationStoryAccess.EnsureSupported(story);
        if (await GenerationStoryAccess.AuthorizeCreatorAsync(_unitOfWork, story, userId, cancellationToken)) return;
        if (!await ChildOwnership.IsOwnerAsync(_unitOfWork, story.ChildProfileId, userId, cancellationToken))
            throw new ForbiddenException("Bạn không có quyền duyệt hoặc lưu trữ Story này.");
    }

    /// <summary>Chép học liệu của bản cũ sang bản mới sau khi sửa chữ; không gọi AI, không tạo lại.</summary>
    private async Task CarryLearningArtifactsAsync(StoryVersion from, StoryVersion to, int userId, CancellationToken cancellationToken)
    {
        var shift = new ContentShift(from.Content ?? string.Empty, to.Content ?? string.Empty);
        foreach (var v in await _vocabRepo.FindAsync(x => x.StoryVersionId == from.Id && x.ParentStoryPackageId == null, cancellationToken: cancellationToken))
        {
            var (start, end) = shift.Rebind(v.SourceQuote, v.SourceStart, v.SourceEnd);
            await _vocabRepo.AddAsync(new StoryVocabulary
            {
                StoryVersionId = to.Id, Term = v.Term, Definition = v.Definition, Example = v.Example,
                SourceQuote = v.SourceQuote, SourceStart = start, SourceEnd = end
            }, cancellationToken);
        }
        foreach (var q in await _quizRepo.FindAsync(x => x.StoryVersionId == from.Id && x.ParentStoryPackageId == null, cancellationToken: cancellationToken))
        {
            var (start, end) = shift.Rebind(q.SourceQuote, q.SourceStart, q.SourceEnd);
            await _quizRepo.AddAsync(new QuizItem
            {
                StoryVersionId = to.Id, Type = q.Type, Question = q.Question, CorrectAnswer = q.CorrectAnswer, Choices = q.Choices,
                LearningGoal = q.LearningGoal, Explanation = q.Explanation, Hint = q.Hint, OptionFeedbackJson = q.OptionFeedbackJson,
                SourceQuote = q.SourceQuote, SourceStart = start, SourceEnd = end
            }, cancellationToken);
        }

        var interactions = _unitOfWork.Repository<ListeningInteraction>();
        var optionRepo = _unitOfWork.Repository<ListeningInteractionOption>();
        // Loại đang bỏ cũng được chép (vẫn ẩn) để bản mới khôi phục được.
        var skips = await ListeningSkips.LoadReviewAsync(_unitOfWork, from.Id, cancellationToken);
        var hidden = await ListeningSkips.LoadHiddenAsync(_unitOfWork, skips, cancellationToken);
        var newIds = new Dictionary<int, int>();
        foreach (var item in (await interactions.FindAsync(x => x.StoryVersionId == from.Id && x.ParentStoryPackageId == null && !x.IsDeleted,
                     cancellationToken: cancellationToken)).Concat(hidden.Rows).OrderBy(x => x.Id))
        {
            var (start, end) = shift.Rebind(item.SourceQuote, item.SourceStart, item.SourceEnd);
            var copy = new ListeningInteraction
            {
                StoryVersionId = to.Id, Type = item.Type, TargetAge = item.TargetAge, BlankIndex = item.BlankIndex,
                TargetLabel = item.TargetLabel, HotspotJson = item.HotspotJson, AcceptedOrdersJson = item.AcceptedOrdersJson,
                RelationsJson = item.RelationsJson, LayoutJson = item.LayoutJson, AnchorOffset = shift.MapAnchor(item.AnchorOffset),
                // Cảnh minh hoạ thuộc bản cũ; bước media gắn lại cho bản mới.
                StorySceneId = null, Kind = item.Kind, Prompt = item.Prompt, SourceQuote = item.SourceQuote, SourceStart = start, SourceEnd = end,
                CharacterName = item.CharacterName, HiddenWord = item.HiddenWord, Hint = item.Hint,
                RevealOffset = item.RevealOffset is { } reveal ? shift.MapAnchor(reveal) : null,
                Explanation = item.Explanation, MatchFeedback = item.MatchFeedback, NoMatchFeedback = item.NoMatchFeedback, WaitFeedback = item.WaitFeedback,
                IsDeleted = item.IsDeleted
            };
            await interactions.AddAsync(copy, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            newIds[item.Id] = copy.Id;
            var itemOptions = item.IsDeleted
                ? hidden.Options.Where(x => x.ListeningInteractionId == item.Id).ToArray()
                : await optionRepo.FindAsync(x => x.ListeningInteractionId == item.Id && !x.IsDeleted, cancellationToken: cancellationToken);
            foreach (var o in itemOptions)
            {
                var (os, oe) = shift.Rebind(o.SourceQuote, o.SourceStart, o.SourceEnd);
                await optionRepo.AddAsync(new ListeningInteractionOption
                {
                    ListeningInteractionId = copy.Id, SortOrder = o.SortOrder, Role = o.Role, HotspotJson = o.HotspotJson, Text = o.Text,
                    Feedback = o.Feedback, Counterpoint = o.Counterpoint, IsMatch = o.IsMatch, CorrectOrder = o.CorrectOrder,
                    SourceQuote = o.SourceQuote, SourceStart = os, SourceEnd = oe, ImageDescription = o.ImageDescription,
                    Speaker = o.Speaker, Emotion = o.Emotion, IsDeleted = o.IsDeleted
                }, cancellationToken);
            }
        }
        await ListeningSkips.CopyReviewAsync(_unitOfWork, skips, to.StoryId, to.Id, userId, newIds, cancellationToken);
    }

    private static bool IsValidQuizItem(QuizItem item)
    {
        if (string.IsNullOrWhiteSpace(item.Question))
        {
            return false;
        }

        return item.Type switch
        {
            QuizType.MultipleChoice => HasValidMultipleChoiceAnswer(item),
            QuizType.TrueFalse => bool.TryParse(item.CorrectAnswer, out _),
            QuizType.ShortAnswer => !string.IsNullOrWhiteSpace(item.CorrectAnswer),
            _ => false
        };
    }

    private static bool HasValidMultipleChoiceAnswer(QuizItem item)
    {
        if (string.IsNullOrWhiteSpace(item.Choices) || string.IsNullOrWhiteSpace(item.CorrectAnswer))
        {
            return false;
        }

        try
        {
            var choices = JsonSerializer.Deserialize<List<string>>(item.Choices) ?? [];
            return choices.Count >= 2 && choices.Contains(item.CorrectAnswer, StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    #endregion
}
