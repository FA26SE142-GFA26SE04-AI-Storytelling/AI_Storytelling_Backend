using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.AiActivity.Services;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AIStoryInput.DTOs;
using StoryPlatform.Application.Features.AIStoryInput.Guardrails;
using StoryPlatform.Application.Features.AIStoryInput.Interfaces;
using StoryPlatform.Application.Features.AIStoryInput.Models;
using StoryPlatform.Application.Features.ChildProfiles.Safety;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;
using StoryPlatform.Application.Features.TokenQuota.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AIStoryInput.Services;

public sealed partial class AIStoryInputService : IAIStoryInputService
{
    private const int MaxAttempts = 3;
    private static readonly TimeSpan GuardrailTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan StaleCheckingThreshold = TimeSpan.FromMinutes(2);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly IReadOnlyList<string> VocabularyLevels =
        ["level_1", "level_2", "level_3", "level_4", "level_5"];

    private readonly IUnitOfWork _unitOfWork;
    private readonly IInputGuardrail _inputGuardrail;
    private readonly ITokenQuotaService _tokenQuotaService;
    private readonly StoryPlatform.Application.Features.CreatorAuthoring.CreatorAuthoringOptions _creatorOptions;
    private readonly StoryPlatform.Application.Features.ContentGeneration.LearningBatchOptions _learningOptions;
    private readonly IAccountAiActivityService _aiActivity;
    private readonly IAIStoryGenerationClient? _aiClient;

    public AIStoryInputService(IUnitOfWork unitOfWork, IInputGuardrail inputGuardrail, ITokenQuotaService tokenQuotaService,
        StoryPlatform.Application.Features.CreatorAuthoring.CreatorAuthoringOptions? creatorOptions = null,
        StoryPlatform.Application.Features.ContentGeneration.LearningBatchOptions? learningOptions = null,
        IAccountAiActivityService? aiActivity = null,
        IAIStoryGenerationClient? aiClient = null)
    {
        _aiClient = aiClient;
        _unitOfWork = unitOfWork;
        _inputGuardrail = inputGuardrail;
        _tokenQuotaService = tokenQuotaService;
        _creatorOptions = creatorOptions ?? new();
        _learningOptions = learningOptions ?? new();
        _aiActivity = aiActivity ?? new AccountAiActivityService(unitOfWork);
    }

    public async Task<AIStoryInputContextDto> GetContextAsync(
        int userId,
        int childProfileId,
        CancellationToken cancellationToken = default)
    {
        var context = await ResolveContextAsync(userId, childProfileId, null, null, cancellationToken);
        return ToContextDto(context);
    }

    public async Task<CreatorAIStoryInputContextDto> GetCreatorContextAsync(int userId, string ageBand,
        int readingLevel = 2, string language = "vi", CancellationToken cancellationToken = default)
    {
        var context = await ResolveCreatorContextAsync(userId, new(ageBand, readingLevel), null, language, cancellationToken);
        return new CreatorAIStoryInputContextDto(context.AgeBand, context.ReadingLevel, context.Language, ["vi", "en"], VocabularyLevels,
            context.MaximumLength, "always_manual", context.Snapshot.SafetyScoreThreshold!.Value,
            context.Snapshot.BlockedCategoryCodes, ["reading_media_only", "learning"])
        { RecommendedTargetLength = _learningOptions.Profile(context.AgeBand, readingLevel: context.ReadingLevel).TargetWords };
    }

    public IReadOnlyList<AIStoryInputWarningDto> GetInputWarnings(AIStoryInputWarningsRequestDto request)
    {
        // Mỗi ô một vai trò: Ý tưởng chỉ là sự việc chính, nhân vật nằm ở ô Nhân vật, lời thoại do AI viết.
        // Các cảnh báo dưới đây trùng với quy tắc chặn khi gửi để form báo sớm trong lúc nhập.
        var warnings = new List<AIStoryInputWarningDto>();
        if (TopicContainsDialogue(request.Topic))
            warnings.Add(new("TOPIC_HAS_DIALOGUE",
                "Ô Ý tưởng không chứa lời thoại trong dấu ngoặc kép. Lời thoại sẽ do AI viết từ các nhân vật trong ô Nhân vật."));
        var learning = !string.Equals(request.OutputMode, "reading_media_only", StringComparison.OrdinalIgnoreCase);
        var characters = request.Characters?.Count(x => !string.IsNullOrWhiteSpace(x)) ?? 0;
        if (learning && request.CharacterMode == "specified" && characters is > 0 and < LearningMinimumCharacters)
            warnings.Add(new("NOT_ENOUGH_CHARACTERS",
                $"Truyện học tập cần ít nhất {LearningMinimumCharacters} nhân vật để có lời thoại cho tương tác lúc nghe. Hãy thêm nhân vật hoặc dùng nút Gợi ý."));
        return warnings;
    }

    public async Task<StoryElementSuggestionDto> SuggestElementsAsync(int userId, SuggestStoryElementsRequestDto request, bool creator,
        CancellationToken cancellationToken = default)
    {
        ValidateDataAnnotations(request);
        var fields = request.Fields.Select(NormalizeToken).Distinct().ToArray();
        if (fields.Length == 0 || fields.Any(f => f is not ("characters" or "setting")))
            throw new BadRequestException("Chỉ gợi ý được cho ô Nhân vật và ô Bối cảnh.");
        if (TopicContainsDialogue(request.Topic))
            throw new BadRequestException("Ô Ý tưởng không chứa lời thoại trong dấu ngoặc kép. Lời thoại sẽ do AI viết từ các nhân vật trong ô Nhân vật.");
        var existing = request.ExistingCharacters.Select(NormalizeText).Where(x => x.Length > 0).ToArray();
        if (existing.Length > 10) throw new BadRequestException("Tối đa 10 nhân vật, mỗi nhân vật tối đa 500 ký tự.");
        var outputMode = StoryOutputModeContract.Parse(request.OutputMode);

        EffectiveContext context;
        if (creator)
        {
            if (request.AgeBand is not ("6-8" or "9-10")) throw new BadRequestException("AGE_BAND_INVALID");
            context = await ResolveCreatorContextAsync(userId, new(request.AgeBand, request.ReadingLevel), null, null, cancellationToken);
        }
        else if (request.ChildProfileIds is not null)
        {
            if (request.ChildProfileId != 0) throw new BadRequestException("FAMILY_AUDIENCE_INVALID");
            context = await ResolveFamilyContextAsync(userId, request.ChildProfileIds, null, null, cancellationToken);
        }
        else
        {
            if (request.ChildProfileId <= 0) throw new BadRequestException("CHILD_REQUIRED");
            context = await ResolveContextAsync(userId, request.ChildProfileId, null, null, cancellationToken);
        }

        var topic = NormalizeText(request.Topic);
        var lesson = NormalizeText(request.Lesson);
        // Cùng bộ lọc như lúc gửi: không gửi chỉ dẫn lạ, dữ liệu cá nhân hay chủ đề bị chặn sang AI.
        var genre = NormalizeGenre(request.Genre);
        var customGenre = await ResolveCustomGenreAsync(genre, context.Snapshot, cancellationToken);
        var check = await _inputGuardrail.CheckAsync(new InputGuardrailRequest(topic, existing, null, lesson,
            context.BlockedTerms, context.RestrictedTerms, customGenre), cancellationToken);
        if (check.Decision != InputGuardrailDecision.Allow)
            throw new BadRequestException(string.IsNullOrWhiteSpace(check.FallbackMessage)
                ? "Ý tưởng chưa thể dùng để gợi ý. Hãy chỉnh lại nội dung." : check.FallbackMessage);
        if (_aiClient is null) throw new ConflictException("AI_SUGGESTION_UNAVAILABLE");

        var minimum = outputMode == StoryOutputMode.Learning ? LearningMinimumCharacters : 1;
        // Có yêu cầu gợi ý nhân vật thì ít nhất thêm một người, tối đa 10 người cả danh sách.
        var wanted = fields.Contains("characters") ? Math.Max(minimum, existing.Length + 1) : Math.Max(1, existing.Length);
        if (wanted > 10) throw new BadRequestException("Tối đa 10 nhân vật, mỗi nhân vật tối đa 500 ký tự.");
        var suggestionRequest = new StoryPlatform.Contracts.AI.Requests.SuggestStoryElementsRequest
        {
            RequestId = $"suggest-{userId}-{Guid.NewGuid():N}",
            AgeBand = context.AgeBand,
            Language = context.Language,
            Topic = topic,
            Lesson = lesson,
            Genre = genre,
            Fields = fields,
            ExistingCharacters = existing,
            MinimumCharacters = wanted,
            MaximumCharacters = fields.Contains("characters") ? 10 : wanted,
            BlockedTopics = context.BlockedTerms
        };
        StoryPlatform.Contracts.AI.Responses.SuggestStoryElementsResponse response;
        try
        {
            response = await _aiClient.SuggestStoryElementsAsync(suggestionRequest, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is
            (AIServiceRequestException { StatusCode: 504 } or TimeoutException or OperationCanceledException { InnerException: TimeoutException }))
        {
            throw new StoryElementSuggestionTimeoutException();
        }

        var characters = response.Characters
            .Select(c => new SuggestedStoryCharacterDto(c.Name, c.Description,
                string.IsNullOrWhiteSpace(c.Description) ? c.Name : $"{c.Name} – {c.Description}"))
            .ToArray();
        if (fields.Contains("characters") && existing.Length + characters.Length < minimum)
            throw new ConflictException("AI_SUGGESTION_INCOMPLETE", "Chưa gợi ý được đủ nhân vật. Bạn thử lại hoặc tự nhập nhé.");
        return new StoryElementSuggestionDto(characters, fields.Contains("setting") ? response.Setting : null);
    }

    private sealed class StoryElementSuggestionTimeoutException()
        : AppException("AI phản hồi quá lâu. Hãy bấm Gợi ý để thử lại hoặc tự nhập.", 504, "AI_TIMEOUT")
    {
    }

    public async Task<AIStoryInputContextSnapshot> ResolveCreatorSnapshotAsync(int userId, string ageBand,
        int readingLevel, string? language, CancellationToken cancellationToken = default) =>
        (await ResolveCreatorContextAsync(userId, new(ageBand, readingLevel), null, language, cancellationToken)).Snapshot;

    public Task<AIStoryInputProgressDto> SubmitCreatorAsync(int userId, SubmitCreatorAIStoryInputRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ValidateDataAnnotations(request);
        return SubmitAsync(userId, new SubmitAIStoryInputRequestDto
        {
            CreatorAudience = new(request.AgeBand, request.ReadingLevel, request.Age),
            EventId = request.EventId,
            ExistingStoryId = request.ExistingStoryId,
            SourceStoryId = request.SourceStoryId,
            IdempotencyKey = request.IdempotencyKey,
            OutputMode = request.OutputMode, Topic = request.Topic, Genre = request.Genre,
            GenerationMode = request.GenerationMode, QuizQuestionCount = request.QuizQuestionCount,
            CharacterMode = request.CharacterMode, Characters = request.Characters,
            SettingMode = request.SettingMode, Setting = request.Setting, Lesson = request.Lesson,
            VocabularyLevel = request.VocabularyLevel, Language = request.Language, TargetLength = request.TargetLength
        }, cancellationToken);
    }

    public async Task<AIStoryInputProgressDto> SubmitAsync(
        int userId,
        SubmitAIStoryInputRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (request.CreatorAudience is null) ValidateDataAnnotations(request);
        var outputMode = StoryOutputModeContract.Parse(request.OutputMode);
        if (request.GenerationMode is not ("standard" or "quick"))
            throw new BadRequestException("GENERATION_MODE_INVALID");
        var quick = request.GenerationMode == "quick";
        if (request.QuizQuestionCount is int count &&
            (!quick || outputMode != StoryOutputMode.Learning || count is < 3 or > 6))
            throw new BadRequestException("QUIZ_QUESTION_COUNT_INVALID");
        var normalized = Normalize(request);
        ValidateCreativeInput(normalized, outputMode);
        var creator = request.CreatorAudience is not null;
        var family = request.ChildProfileIds is not null;
        if (family && (creator || request.ChildProfileId != 0 || request.EventId.HasValue || quick))
            throw new BadRequestException("FAMILY_AUDIENCE_INVALID");
        if (request.SourceStoryId.HasValue && (!creator || request.ExistingStoryId.HasValue))
            throw new BadRequestException("SOURCE_STORY_INVALID");
        if (!creator && !family && request.ChildProfileId <= 0) throw new BadRequestException("CHILD_REQUIRED");
        var context = creator
            ? await ResolveCreatorContextAsync(userId, request.CreatorAudience!, normalized.VocabularyLevel, normalized.Language, cancellationToken)
            : family ? await ResolveFamilyContextAsync(userId, request.ChildProfileIds, normalized.VocabularyLevel, normalized.Language, cancellationToken)
            : await ResolveContextAsync(
            userId,
            request.ChildProfileId,
            normalized.VocabularyLevel,
            normalized.Language,
            cancellationToken);
        if (family && outputMode == StoryOutputMode.Learning)
            await EnsureFamilyListeningAudienceAsync(context.Snapshot.FamilyChildProfileIds!, cancellationToken);
        if (!creator && !family && outputMode == StoryOutputMode.Learning && context.ChildAge is null)
            throw new ConflictException("CHILD_AGE_REQUIRED", "CHILD_AGE_REQUIRED");
        var targetAge = creator ? request.CreatorAudience!.Age : context.ChildAge;
        var listeningTargetAge = outputMode == StoryOutputMode.Learning &&
            StoryPlatform.Application.Features.ListeningInteractions.Services.ListeningAgeSets.HasOwnSet(targetAge)
                ? targetAge : null;
        var profile = _learningOptions.Profile(context.AgeBand,
            normalized.TargetLength > 0 ? normalized.TargetLength : context.DefaultTargetLength ?? 0, context.ReadingLevel);
        if (quick && outputMode == StoryOutputMode.Learning)
            profile = profile with { QuizTarget = request.QuizQuestionCount ?? 3 };
        normalized = normalized with { VocabularyLevel = context.VocabularyLevel, Language = context.Language, TargetLength = profile.TargetWords };
        var pinnedContext = context.Snapshot with { LearningProfile = profile, QuickGeneration = quick, EventId = request.EventId };
        context = context with { Snapshot = pinnedContext, Fingerprint = Fingerprint(pinnedContext) };
        ValidateAgainstContext(normalized, context);
        await ResolveCustomGenreAsync(normalized.Genre, context.Snapshot, cancellationToken);

        var inputFingerprint = creator
            ? (request.SourceStoryId.HasValue
                ? Fingerprint(new { input = normalized, outputMode, context = context.Fingerprint, age = listeningTargetAge, sourceStoryId = request.SourceStoryId })
                : Fingerprint(new { input = normalized, outputMode, context = context.Fingerprint, age = listeningTargetAge }))
            : InputFingerprint(normalized, outputMode, pinnedContext);
        var requestRepository = _unitOfWork.Repository<StoryGenerationRequest>();
        var existing = await requestRepository.FirstOrDefaultAsync(
            item => item.SubmittedByUserId == userId && item.IdempotencyKey == request.IdempotencyKey.Trim(),
            includeProperties: "Story",
            cancellationToken: cancellationToken);

        if (existing is not null)
        {
            if (existing.Story is null || existing.Story.Scope != (creator ? StoryScope.Creator : StoryScope.Parent))
                throw new ConflictException("Idempotency key thuộc luồng tạo truyện khác.");
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(existing.InputFingerprint),
                    Encoding.ASCII.GetBytes(inputFingerprint)))
            {
                throw new ConflictException("Idempotency key đã được sử dụng cho một nội dung khác.");
            }

            if (creator)
                GenerationStoryAccess.EnsureCreatorWritable(existing.Story);
            return await RecoverIfStaleAsync(existing, cancellationToken);
        }

        // Lượt AI: phụ huynh dùng lượt của tài khoản chủ hồ sơ trẻ, Creator dùng hạn mức tháng rồi lượt Gói Creator (Luồng 2, 2f).
        if (request.EventId.HasValue)
        {
            if (creator)
                await _tokenQuotaService.EnsureCreatorEventWithinQuotaAsync(userId, request.EventId.Value, cancellationToken);
            else
                await _tokenQuotaService.EnsureParentEventWithinQuotaAsync(userId, request.ChildProfileId, request.EventId.Value, cancellationToken);
        }
        else if (creator) await _tokenQuotaService.EnsureCreatorWithinQuotaAsync(userId, cancellationToken);
        else if (!family) await _tokenQuotaService.EnsureWithinQuotaAsync(request.ChildProfileId, cancellationToken);

        Story story;
        if (request.ExistingStoryId.HasValue)
        {
            story = creator
                ? await LoadCreatorDraftAsync(userId, request.ExistingStoryId.Value, cancellationToken)
                : family ? await LoadFamilyDraftAsync(userId, request.ExistingStoryId.Value, context.Snapshot.FamilyChildProfileIds!, cancellationToken)
                : await LoadReusableDraftAsync(userId, request.ChildProfileId, request.ExistingStoryId.Value, cancellationToken);
            var hasActiveRequest = await requestRepository.ExistsAsync(
                item => item.StoryId == story.Id &&
                        (item.Status == GenerationInputStatus.PendingInput ||
                         item.Status == GenerationInputStatus.CheckingInput ||
                         item.Status == GenerationInputStatus.InputAccepted),
                cancellationToken);
            if (hasActiveRequest)
            {
                throw new ConflictException("Story draft đang có một yêu cầu input hoạt động hoặc đang chờ Generate Outline.");
            }
            if (await _unitOfWork.Repository<StoryGenerationJob>().ExistsAsync(
                    item => item.StoryId == story.Id, cancellationToken))
                throw new ConflictException("OUTPUT_MODE_LOCKED: Story draft đã có generation job.");
            story.OutputMode = outputMode;
            story.ListeningTargetAge = listeningTargetAge;
            story.TargetAge = targetAge;
            story.AgeBand = context.AgeBand; story.ReadingLevel = context.ReadingLevel;
            story.Language = context.Language; story.VocabularyLevel = context.VocabularyLevel;
        }
        else
        {
            story = new Story
            {
                Title = null,
                AuthorUserId = userId,
                ChildProfileId = creator || family ? null : request.ChildProfileId,
                FamilyAudienceChildIdsJson = family ? JsonSerializer.Serialize(context.Snapshot.FamilyChildProfileIds, JsonOptions) : null,
                Scope = creator ? StoryScope.Creator : StoryScope.Parent,
                Source = StorySource.Ai,
                OutputMode = outputMode,
                ListeningTargetAge = listeningTargetAge,
                TargetAge = targetAge,
                Status = StoryStatus.Draft,
                IsPublished = false,
                AgeBand = context.AgeBand,
                ReadingLevel = context.ReadingLevel,
                VocabularyLevel = normalized.VocabularyLevel,
                Language = normalized.Language,
                SourceStoryId = request.SourceStoryId
            };
        }

        var generationRequest = new StoryGenerationRequest
        {
            Story = story,
            StoryId = request.ExistingStoryId.HasValue ? story.Id : 0,
            SubmittedByUserId = userId,
            IdempotencyKey = request.IdempotencyKey.Trim(),
            InputFingerprint = inputFingerprint,
            ContextFingerprint = context.Fingerprint,
            ContextSnapshotJson = JsonSerializer.Serialize(context.Snapshot, JsonOptions),
            Status = GenerationInputStatus.CheckingInput,
            AttemptCount = 1,
            MaxAttempts = MaxAttempts,
            AttemptStartedAt = DateTime.UtcNow,
            ConcurrencyToken = Guid.NewGuid().ToString("N")
        };

        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireAccountAiActivityLockAsync(userId, cancellationToken);
            if (request.SourceStoryId.HasValue)
            {
                await _unitOfWork.AcquireTransactionLockAsync(request.SourceStoryId.Value, cancellationToken);
                var sourceStory = await StoryIdeaReusePolicy.ValidateSourceStoryAsync(
                    _unitOfWork, userId, request.SourceStoryId.Value, cancellationToken);
                story.SourceStoryId = sourceStory.Id;
            }
            if (!request.ExistingStoryId.HasValue)
            {
                await _aiActivity.EnsureCanAdmitNewStoryAsync(userId, cancellationToken);
                story.AiActivityMode = AiActivityMode.FullCreation;
                story.AiActivityStartedAt = DateTime.UtcNow;
                await _unitOfWork.Repository<Story>().AddAsync(story, cancellationToken);
            }
            else
            {
                await _unitOfWork.AcquireTransactionLockAsync(story.Id, cancellationToken);
                if (creator)
                {
                    var freshStory = await _unitOfWork.Repository<Story>().FirstOrDefaultAsync(
                        item => item.Id == story.Id, cancellationToken: cancellationToken) ?? throw new NotFoundException("Story", story.Id);
                    GenerationStoryAccess.EnsureCreatorWritable(freshStory);
                }
                await _aiActivity.AdmitStoryAsync(userId, story, AiActivityMode.FullCreation, cancellationToken);
                _unitOfWork.Repository<Story>().Update(story);
            }

            generationRequest.StoryId = story.Id;
            await requestRepository.AddAsync(generationRequest, cancellationToken);
            // Giữ 1 lượt cho truyện; trừ chính thức khi AI sinh xong nội dung, trả khi lỗi hoặc bị chặn.
            if (request.EventId.HasValue)
            {
                if (creator)
                    await _tokenQuotaService.IncrementCreatorEventUsageAsync(userId, story, request.EventId.Value, cancellationToken);
                else
                    await _tokenQuotaService.IncrementParentEventUsageAsync(userId, request.ChildProfileId, story, request.EventId.Value, cancellationToken);
            }
            else if (creator) await _tokenQuotaService.IncrementCreatorUsageAsync(userId, story, cancellationToken);
            else if (family)
            {
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                await _tokenQuotaService.HoldStoryCreditOnceAsync(story.Id, cancellationToken);
            }
            else await _tokenQuotaService.IncrementUsageAsync(request.ChildProfileId, story, cancellationToken);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            _unitOfWork.DiscardTrackedChanges();
            cancellationToken.ThrowIfCancellationRequested();
            var winner = await requestRepository.FirstOrDefaultAsync(
                item => item.SubmittedByUserId == userId && item.IdempotencyKey == request.IdempotencyKey.Trim(),
                includeProperties: "Story",
                cancellationToken: cancellationToken);
            if (winner is not null)
            {
                if (!string.Equals(winner.InputFingerprint, inputFingerprint, StringComparison.Ordinal))
                {
                    throw new ConflictException("Idempotency key đã được sử dụng cho một nội dung khác.");
                }

                return ToProgressDto(winner);
            }

            if (request.ExistingStoryId.HasValue && await requestRepository.ExistsAsync(
                    item => item.StoryId == story.Id &&
                            (item.Status == GenerationInputStatus.PendingInput ||
                             item.Status == GenerationInputStatus.CheckingInput ||
                             item.Status == GenerationInputStatus.InputAccepted),
                    cancellationToken))
            {
                throw new ConflictException("Story draft đang có một yêu cầu input hoạt động hoặc đang chờ Generate Outline.");
            }

            throw;
        }

        return await RunGuardrailAsync(generationRequest, story, normalized, context, cancellationToken);
    }

    public async Task<CreatorSavedStoryInputDto?> GetCreatorSavedInputAsync(int userId, int storyId,
        CancellationToken cancellationToken = default)
    {
        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(storyId, cancellationToken);
        if (story is null || story.IsDeleted || story.TrashedAt != null || story.WorkspaceRemovedAt != null ||
            story is not { Scope: StoryScope.Creator, Source: StorySource.Ai } ||
            !await GenerationStoryAccess.AuthorizeCreatorAsync(_unitOfWork, story, userId, cancellationToken))
            throw new NotFoundException("Story", storyId);

        if (StoryModerationPolicy.IsRemovedAndLocked(story) &&
            !await StoryIdeaReusePolicy.IsIdeaReusePermittedAsync(_unitOfWork, story, cancellationToken))
        {
            throw new ForbiddenException("IDEA_REUSE_NOT_PERMITTED", "IDEA_REUSE_NOT_PERMITTED");
        }

        var requests = await _unitOfWork.Repository<StoryGenerationRequest>().FindAsync(
            x => x.StoryId == storyId && x.SubmittedByUserId == userId && !x.IsDeleted &&
                 x.Status == GenerationInputStatus.InputAccepted && x.AcceptedInputJson != null,
            cancellationToken: cancellationToken);
        var savedInput = requests.MaxBy(x => x.Id)?.AcceptedInputJson;
        return StoryIdeaReusePolicy.TryParseSavedInput(savedInput);
    }

    public async Task<AIStoryInputProgressDto> GetProgressAsync(
        int userId,
        int storyId,
        int requestId,
        CancellationToken cancellationToken = default)
    {
        var request = await LoadRequestAsync(storyId, requestId, cancellationToken);
        if (ParentStoryContext.IsFamilyAiStory(request.Story!))
            await GenerationStoryAccess.AuthorizeFamilyAsync(_unitOfWork, request.Story!, userId, cancellationToken);
        else if (!await GenerationStoryAccess.AuthorizeCreatorAsync(_unitOfWork, request.Story!, userId, cancellationToken))
            await EnsureGeneratePermissionAsync(userId, ParentStoryContext.RequireChildId(request.Story!), cancellationToken);
        return await RecoverIfStaleAsync(request, cancellationToken);
    }

    public async Task<AIStoryInputProgressDto> RetryAsync(
        int userId,
        int storyId,
        int requestId,
        RetryAIStoryInputRequestDto retry,
        CancellationToken cancellationToken = default)
    {
        ValidateDataAnnotations(retry);
        var request = await LoadRequestAsync(storyId, requestId, cancellationToken);
        var story = request.Story!;
        if (story.Scope == StoryScope.Creator)
        {
            await GenerationStoryAccess.AuthorizeCreatorAsync(_unitOfWork, story, userId, cancellationToken);
            CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
        }
        var normalized = Normalize(retry);
        ValidateCreativeInput(normalized, story.OutputMode);
        var context = await ResolveStoryContextAsync(userId, story, normalized.VocabularyLevel, normalized.Language, cancellationToken);
        var pinned = JsonSerializer.Deserialize<AIStoryInputContextSnapshot>(request.ContextSnapshotJson, JsonOptions);
        var pinnedProfile = pinned?.LearningProfile;
        context = WithPinnedGenerationSettings(context, pinned);
        if (normalized.TargetLength == 0 && pinnedProfile is not null) normalized = normalized with { TargetLength = pinnedProfile.TargetWords };
        normalized = normalized with { VocabularyLevel = context.VocabularyLevel, Language = context.Language };
        ValidateAgainstContext(normalized, context);
        await ResolveCustomGenreAsync(normalized.Genre, context.Snapshot, cancellationToken);

        if (request.LastRetryKey == retry.RetryKey.Trim())
        {
            return await RecoverIfStaleAsync(request, cancellationToken);
        }

        if (request.Status != GenerationInputStatus.InputCheckFailed || !request.CanRetry)
        {
            throw new ConflictException("Yêu cầu hiện tại không thể retry input guardrail.");
        }

        if (request.AttemptCount >= request.MaxAttempts)
        {
            throw new ConflictException("Yêu cầu đã sử dụng hết số lần kiểm tra input.");
        }

        var fingerprint = story.Scope == StoryScope.Creator
            ? Fingerprint(new { input = normalized, outputMode = story.OutputMode, context = context.Fingerprint, age = story.ListeningTargetAge })
            : InputFingerprint(normalized, story.OutputMode, context.Snapshot);
        if (!string.Equals(fingerprint, request.InputFingerprint, StringComparison.Ordinal))
        {
            throw new ConflictException("INPUT_CHANGED: hãy tạo request mới trên cùng Story draft.");
        }

        if (!string.Equals(context.Fingerprint, request.ContextFingerprint, StringComparison.Ordinal))
        {
            throw new ConflictException("INPUT_CONTEXT_CHANGED: hãy tạo request mới trên cùng Story draft.");
        }

        request.Status = GenerationInputStatus.CheckingInput;
        request.AttemptCount++;
        request.CanRetry = false;
        request.ReasonCode = null;
        request.FallbackMessage = null;
        request.LastRetryKey = retry.RetryKey.Trim();
        request.AttemptStartedAt = DateTime.UtcNow;

        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireAccountAiActivityLockAsync(userId, cancellationToken);
            await _unitOfWork.AcquireTransactionLockAsync(storyId, cancellationToken);
            var writableStory = await _unitOfWork.Repository<Story>().FirstOrDefaultAsync(
                item => item.Id == storyId, cancellationToken: cancellationToken) ?? throw new NotFoundException("Story", storyId);
            CreatorPublicationGuard.EnsureActiveAndUnlocked(writableStory);
            await _aiActivity.AdmitStoryAsync(userId, writableStory, AiActivityMode.FullCreation, cancellationToken);
            // Lượt của yêu cầu bỏ dở có thể đã được trả (job dọn lượt): thử lại phải giữ lại (409 nếu hết).
            await _tokenQuotaService.HoldStoryCreditForRetryAsync(storyId, cancellationToken, requestId);
            _unitOfWork.Repository<StoryGenerationRequest>().Update(request);
            RotateConcurrencyToken(request);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(cancellationToken);
            var current = await _unitOfWork.Repository<StoryGenerationRequest>().FirstOrDefaultAsync(
                item => item.Id == requestId && item.StoryId == storyId,
                includeProperties: "Story",
                cancellationToken: cancellationToken);
            if (current?.LastRetryKey == retry.RetryKey.Trim())
            {
                return ToProgressDto(current);
            }

            throw;
        }

        return await RunGuardrailAsync(request, story, normalized, context, cancellationToken);
    }

    private async Task<AIStoryInputProgressDto> RunGuardrailAsync(
        StoryGenerationRequest generationRequest,
        Story story,
        AcceptedAIStoryInputSnapshot input,
        EffectiveContext originalContext,
        CancellationToken cancellationToken)
    {
        var attemptToken = generationRequest.ConcurrencyToken;
        InputGuardrailResult result;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(GuardrailTimeout);
            var customGenre = await ResolveCustomGenreAsync(input.Genre, originalContext.Snapshot, timeout.Token);
            result = await _inputGuardrail.CheckAsync(new InputGuardrailRequest(
                input.Topic,
                input.Characters,
                input.Setting,
                input.Lesson,
                originalContext.BlockedTerms,
                originalContext.RestrictedTerms,
                customGenre), timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            result = TechnicalFailure("INPUT_CHECK_TIMEOUT", "Không thể hoàn tất kiểm tra nội dung lúc này. Vui lòng thử lại.");
        }
        catch (OperationCanceledException)
        {
            await FinalizeFailureAsync(generationRequest, attemptToken, "INPUT_CHECK_CANCELLED", true, CancellationToken.None);
            throw;
        }
        catch
        {
            result = TechnicalFailure("INPUT_CHECK_PROVIDER_ERROR", "Dịch vụ kiểm tra nội dung tạm thời chưa sẵn sàng. Vui lòng thử lại.");
        }

        if (!await IsCurrentAttemptAsync(generationRequest.Id, attemptToken, cancellationToken))
        {
            throw new ConflictException("Kết quả của attempt cũ đã bị loại bỏ.");
        }

        if (result.Decision == InputGuardrailDecision.Allow)
        {
            EffectiveContext currentContext;
            try
            {
                currentContext = await ResolveStoryContextAsync(generationRequest.SubmittedByUserId,
                    story, input.VocabularyLevel, input.Language, cancellationToken);
            }
            catch (AppException)
            {
                await FinalizeFailureAsync(generationRequest, attemptToken, "AUTHORIZATION_OR_CHILD_CHANGED", false, cancellationToken);
                return ToProgressDto(generationRequest);
            }

            var validStory = await _unitOfWork.Repository<Story>().ExistsAsync(
                item => item.Id == story.Id &&
                        item.AuthorUserId == generationRequest.SubmittedByUserId &&
                        item.Scope == story.Scope && item.ChildProfileId == story.ChildProfileId &&
                        item.Source == StorySource.Ai &&
                        item.Status == StoryStatus.Draft,
                cancellationToken);

            currentContext = WithPinnedGenerationSettings(currentContext, originalContext.Snapshot);
            if (!validStory || !string.Equals(currentContext.Fingerprint, originalContext.Fingerprint, StringComparison.Ordinal))
            {
                await FinalizeFailureAsync(generationRequest, attemptToken, "INPUT_CONTEXT_CHANGED", false, cancellationToken);
                return ToProgressDto(generationRequest);
            }

            await FinalizeAcceptedAsync(generationRequest, story, input, result, cancellationToken);
            return ToProgressDto(generationRequest);
        }

        generationRequest.Status = result.Decision == InputGuardrailDecision.Block
            ? GenerationInputStatus.InputBlocked
            : GenerationInputStatus.InputCheckFailed;
        generationRequest.GuardrailDecision = result.Decision.ToString();
        generationRequest.ReasonCode = result.ReasonCode;
        generationRequest.FallbackMessage = SanitizeFallback(result.FallbackMessage);
        generationRequest.CanRetry = result.Decision == InputGuardrailDecision.Error &&
                                     result.CanRetry &&
                                     generationRequest.AttemptCount < generationRequest.MaxAttempts;
        generationRequest.GuardrailCheckVersion = result.CheckVersion;
        generationRequest.GuardrailCheckedAt = DateTime.UtcNow;
        generationRequest.AttemptStartedAt = null;
        await SaveRequestUpdateAsync(generationRequest, cancellationToken);
        return ToProgressDto(generationRequest);
    }

    private async Task FinalizeAcceptedAsync(
        StoryGenerationRequest request,
        Story story,
        AcceptedAIStoryInputSnapshot input,
        InputGuardrailResult result,
        CancellationToken cancellationToken)
    {
        var handoff = new StoryGenerationJob
        {
            StoryId = story.Id,
            GenerationRequestId = request.Id,
            RequestedByUserId = request.SubmittedByUserId,
            OperationKey = request.IdempotencyKey,
            Operation = GenerationJobOperation.GenerateOutline,
            Stage = JobStage.OutlinePending,
            Status = GenerationJobStatus.Pending,
            AttemptNo = 0,
            MaxAttempts = 3,
            GuardrailResult = GuardrailResult.Passed,
            StartedAt = DateTime.UtcNow
        };

        request.Status = GenerationInputStatus.InputAccepted;
        request.AcceptedInputJson = JsonSerializer.Serialize(input, JsonOptions);
        request.GuardrailDecision = result.Decision.ToString();
        request.ReasonCode = result.ReasonCode;
        request.FallbackMessage = null;
        request.CanRetry = false;
        request.GuardrailCheckVersion = result.CheckVersion;
        request.GuardrailCheckedAt = DateTime.UtcNow;
        request.AttemptStartedAt = null;
        request.HandoffJob = handoff;
        request.HandoffCreatedAt = DateTime.UtcNow;
        story.Genre = input.Genre;

        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.Repository<StoryGenerationJob>().AddAsync(handoff, cancellationToken);
            _unitOfWork.Repository<Story>().Update(story);
            _unitOfWork.Repository<StoryGenerationRequest>().Update(request);
            RotateConcurrencyToken(request);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(cancellationToken);
            throw;
        }
    }

    private async Task FinalizeFailureAsync(
        StoryGenerationRequest request,
        string attemptToken,
        string reasonCode,
        bool canRetry,
        CancellationToken cancellationToken)
    {
        if (!await IsCurrentAttemptAsync(request.Id, attemptToken, cancellationToken))
        {
            return;
        }

        request.Status = GenerationInputStatus.InputCheckFailed;
        request.GuardrailDecision = InputGuardrailDecision.Error.ToString();
        request.ReasonCode = reasonCode;
        request.FallbackMessage = "Không thể hoàn tất kiểm tra nội dung. Vui lòng thử lại.";
        request.CanRetry = canRetry && request.AttemptCount < request.MaxAttempts;
        request.GuardrailCheckVersion = RuleBasedInputGuardrail.Version;
        request.GuardrailCheckedAt = DateTime.UtcNow;
        request.AttemptStartedAt = null;
        await SaveRequestUpdateAsync(request, cancellationToken);
    }

    private async Task<AIStoryInputProgressDto> RecoverIfStaleAsync(
        StoryGenerationRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Status == GenerationInputStatus.CheckingInput &&
            request.AttemptStartedAt.HasValue &&
            request.AttemptStartedAt.Value < DateTime.UtcNow.Subtract(StaleCheckingThreshold))
        {
            await FinalizeFailureAsync(request, request.ConcurrencyToken, "INPUT_CHECK_LEASE_EXPIRED", true, cancellationToken);
        }

        return ToProgressDto(request);
    }

    private async Task SaveRequestUpdateAsync(StoryGenerationRequest request, CancellationToken cancellationToken)
    {
        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireAccountAiActivityLockAsync(request.SubmittedByUserId, cancellationToken);
            await _unitOfWork.AcquireTransactionLockAsync(request.StoryId, cancellationToken);
            _unitOfWork.Repository<StoryGenerationRequest>().Update(request);
            RotateConcurrencyToken(request);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            if (request.Status is GenerationInputStatus.InputBlocked or GenerationInputStatus.InputCheckFailed)
            {
                await _aiActivity.ReconcileStoryAiActivityAsync(request.SubmittedByUserId, request.StoryId, cancellationToken);
            }
            // Input bị guardrail chặn hoặc kiểm tra lỗi không còn thử lại được: trả lượt đang giữ (Luồng 2, 2d).
            if (request.Status == GenerationInputStatus.InputBlocked
                || (request.Status == GenerationInputStatus.InputCheckFailed && !request.CanRetry))
            {
                await TokenQuotaService.ReleaseStoryCreditAsync(_unitOfWork, request.StoryId, cancellationToken,
                    extendExpired: request.Status == GenerationInputStatus.InputCheckFailed &&
                        request.ReasonCode is not ("AUTHORIZATION_OR_CHILD_CHANGED" or "INPUT_CONTEXT_CHANGED"));
            }

            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(cancellationToken);
            throw;
        }
    }

    private Task<bool> IsCurrentAttemptAsync(int requestId, string token, CancellationToken cancellationToken) =>
        _unitOfWork.Repository<StoryGenerationRequest>().ExistsAsync(
            item => item.Id == requestId &&
                    item.Status == GenerationInputStatus.CheckingInput &&
                    item.ConcurrencyToken == token,
            cancellationToken);

    private static void RotateConcurrencyToken(StoryGenerationRequest request) =>
        request.ConcurrencyToken = Guid.NewGuid().ToString("N");

    private async Task<StoryGenerationRequest> LoadRequestAsync(int storyId, int requestId, CancellationToken cancellationToken)
    {
        var request = await _unitOfWork.Repository<StoryGenerationRequest>().FirstOrDefaultAsync(
            item => item.Id == requestId && item.StoryId == storyId,
            includeProperties: "Story",
            cancellationToken: cancellationToken);
        return request ?? throw new NotFoundException("Yêu cầu sinh truyện", requestId);
    }

    private async Task<Story> LoadReusableDraftAsync(
        int userId,
        int childProfileId,
        int storyId,
        CancellationToken cancellationToken)
    {
        var story = await _unitOfWork.Repository<Story>().FirstOrDefaultAsync(
            item => item.Id == storyId &&
                    item.AuthorUserId == userId &&
                    item.Scope == StoryScope.Parent &&
                    item.ChildProfileId == childProfileId,
            cancellationToken: cancellationToken);
        if (story is null)
        {
            throw new NotFoundException("Story draft", storyId);
        }

        if (story.Source != StorySource.Ai || story.Status != StoryStatus.Draft)
        {
            throw new ConflictException("Chỉ có thể tiếp tục một AI Story đang ở trạng thái draft.");
        }

        return story;
    }

    private async Task<Story> LoadCreatorDraftAsync(int userId, int storyId, CancellationToken ct)
    {
        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(storyId, ct)
            ?? throw new NotFoundException("Story", storyId);
        if (!await GenerationStoryAccess.AuthorizeCreatorAsync(_unitOfWork, story, userId, ct))
            throw new NotFoundException("Story", storyId);
        CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
        if (story.Status != StoryStatus.Draft) throw new ConflictException("AI_STORY_DRAFT_REQUIRED");
        return story;
    }

    private Task<EffectiveContext> ResolveStoryContextAsync(int userId, Story story, string vocabulary,
        string language, CancellationToken ct) => story.Scope == StoryScope.Creator
        ? ResolveCreatorContextAsync(userId, new(story.AgeBand, story.ReadingLevel ?? 2), vocabulary, language, ct)
        : ParentStoryContext.IsFamilyAiStory(story) ? ResolveFamilyStoryContextAsync(userId, story, vocabulary, language, ct)
        : ResolveContextAsync(userId, ParentStoryContext.RequireChildId(story), vocabulary, language, ct);

    private static EffectiveContext WithPinnedGenerationSettings(EffectiveContext context, AIStoryInputContextSnapshot? original)
    {
        var snapshot = context.Snapshot with { LearningProfile = original?.LearningProfile, QuickGeneration = original?.QuickGeneration == true, EventId = original?.EventId };
        return context with { Snapshot = snapshot, Fingerprint = Fingerprint(snapshot) };
    }

    private async Task<EffectiveContext> ResolveCreatorContextAsync(int userId, CreatorGenerationAudience audience,
        string? vocabulary, string? language, CancellationToken ct)
    {
        var user = await _unitOfWork.Repository<UserAccount>().GetByIdAsync(userId, ct);
        if (user is null || user.IsDeleted || user.Role != UserRole.ContentCreator || user.Status != AccountStatus.Active ||
            user.LockedUntil > DateTime.UtcNow)
            throw new ForbiddenException();
        if (audience.AgeBand is not ("6-8" or "9-10") || audience.ReadingLevel is < 1 or > 5 ||
            (audience.Age is int age && (audience.AgeBand == "6-8" ? age is < 6 or > 8 : age is < 9 or > 10)))
            throw new BadRequestException("CREATOR_AUDIENCE_INVALID");
        if (_creatorOptions.GenerationMaximumLength is <= 0 or > 10000 ||
            _creatorOptions.GenerationSafetyScoreThreshold is < 0m or > 100m)
            throw new ConflictException("CREATOR_GENERATION_POLICY_INVALID");
        var selectedLanguage = string.IsNullOrWhiteSpace(language) ? "vi" : NormalizeToken(language);
        var selectedVocabulary = string.IsNullOrWhiteSpace(vocabulary) ? $"level_{audience.ReadingLevel}" : NormalizeToken(vocabulary);
        if (selectedLanguage is not ("vi" or "en") || !VocabularyLevels.Contains(selectedVocabulary))
            throw new BadRequestException("CREATOR_AUDIENCE_INVALID");
        var categories = await _unitOfWork.Repository<ContentCategory>().FindAsync(x => x.IsActive && !x.IsDeleted, cancellationToken: ct);
        var band = audience.AgeBand == "6-8" ? "Age_6_8" : "Age_9_10";
        var blocked = categories.Where(x => x.DefaultBlockedAgeBands.Contains(band)).OrderBy(x => x.Code, StringComparer.Ordinal).ToArray();
        var terms = blocked.SelectMany(x => new[] { x.Code, x.DisplayName }).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().Order().ToArray();
        // Platform audience policy, not a fabricated child consent or child quota.
        var snapshot = new AIStoryInputContextSnapshot(null, audience.AgeBand, audience.ReadingLevel,
            selectedVocabulary, selectedLanguage, _creatorOptions.GenerationMaximumLength, "always_manual", [], [], [],
            blocked.Select(x => x.Code).ToArray(), [], [], terms, SafetyScoreThreshold: _creatorOptions.GenerationSafetyScoreThreshold,
            AudienceScope: "Creator", CreatorUserId: userId);
        return new("", snapshot.AgeBand, snapshot.ReadingLevel, selectedVocabulary, selectedLanguage,
            snapshot.MaximumLength, ApprovalMode.AlwaysManual, snapshot, Fingerprint(snapshot), terms, []);
    }

    private async Task<EffectiveContext> ResolveContextAsync(
        int userId,
        int childProfileId,
        string? selectedVocabularyLevel,
        string? selectedLanguage,
        CancellationToken cancellationToken)
    {
        await EnsureGeneratePermissionAsync(userId, childProfileId, cancellationToken);
        var child = await _unitOfWork.Repository<ChildProfile>().GetByIdAsync(childProfileId, cancellationToken)
                    ?? throw new NotFoundException("Hồ sơ trẻ", childProfileId);
        if (child.Status != ChildProfileStatus.Active)
        {
            throw new ConflictException("Child Profile phải đang Active để tạo truyện.");
        }

        var learning = await _unitOfWork.Repository<LearningProfile>().FirstOrDefaultAsync(
            item => item.ChildProfileId == childProfileId,
            cancellationToken: cancellationToken)
            ?? throw new BadRequestException("Child Profile chưa có Learning Profile hợp lệ.");
        if (learning.ReadingLevel is < 1 or > 5)
        {
            throw new BadRequestException("Reading Level của Child Profile phải nằm trong thang 1-5.");
        }

        var safety = await _unitOfWork.Repository<SafetyPolicy>().FirstOrDefaultAsync(
            item => item.ChildProfileId == childProfileId,
            cancellationToken: cancellationToken)
            ?? throw new BadRequestException("Child Profile chưa có Safety Policy.");
        if (!safety.ConsentRecorded || !safety.ConsentRecordedAt.HasValue || safety.ConsentPolicyVersion <= 0)
        {
            throw new BadRequestException("CONSENT_REQUIRED: Child Profile chưa có consent hợp lệ để sử dụng AI.");
        }
        if (ConsentPolicy.IsOutdated(safety.ConsentPolicyVersion))
        {
            throw new BadRequestException(
                "CONSENT_OUTDATED: Điều khoản đồng thuận đã thay đổi — Owner cần đồng ý lại trước khi tạo truyện mới.");
        }
        if (safety.SafetyScoreThreshold is < 0m or > 100m)
        {
            throw new BadRequestException("Safety Score Threshold phải nằm trong khoảng 0 đến 100.");
        }

        var personalCategories = await _unitOfWork.Repository<SafetyPolicyCategory>().FindAsync(
            item => item.SafetyPolicyId == safety.Id,
            includeProperties: "ContentCategory",
            cancellationToken: cancellationToken);

        var maximumLength = safety.MaxStoryLength;
        if (maximumLength <= 0)
        {
            throw new BadRequestException("Safety Policy chưa có Maximum Story Length hợp lệ.");
        }

        var approvalMode = safety.ParentalGateEnabled ||
                           safety.RequiredApprovalMode == ApprovalMode.AlwaysManual
            ? ApprovalMode.AlwaysManual
            : ApprovalMode.AutoPublishOnThreshold;
        var profileLanguage = child.Language.Trim().ToLowerInvariant();
        var language = string.IsNullOrWhiteSpace(selectedLanguage) ? profileLanguage : selectedLanguage.Trim().ToLowerInvariant();
        if (!string.Equals(language, profileLanguage, StringComparison.Ordinal))
        {
            throw new BadRequestException("Ngôn ngữ đã chọn chưa được cấu hình cho Child Profile.");
        }

        var vocabularyLevel = string.IsNullOrWhiteSpace(selectedVocabularyLevel)
            ? $"level_{learning.ReadingLevel}"
            : selectedVocabularyLevel.Trim().ToLowerInvariant();
        if (!VocabularyLevels.Contains(vocabularyLevel, StringComparer.Ordinal))
        {
            throw new BadRequestException("Vocabulary Level không hợp lệ.");
        }

        var categoryRules = MergeCategoryRules(personalCategories);
        var categoryNames = personalCategories
            .Where(item => item.ContentCategory is { IsActive: true })
            .Select(item => (item.ContentCategory!.Code, item.ContentCategory.DisplayName))
            .GroupBy(item => item.Code, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().DisplayName, StringComparer.OrdinalIgnoreCase);
        var allowedTerms = Terms(categoryRules, categoryNames, PolicyRule.Allowed);
        var restrictedTerms = Terms(categoryRules, categoryNames, PolicyRule.Restricted);
        var blockedTerms = Terms(categoryRules, categoryNames, PolicyRule.Blocked);
        var topics = await _unitOfWork.Repository<LearningProfileTopic>().FindAsync(
            item => item.LearningProfileId == learning.Id && item.Relation == TopicRelation.FavoriteTopic,
            cancellationToken: cancellationToken);
        var excludedInterests = await TermsNotPermittedAsync(categoryRules, blockedTerms, cancellationToken);
        var interests = topics.Select(item => item.Topic.Trim())
            .Where(item => item.Length > 0 && !excludedInterests.Contains(item))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order().ToArray();
        var ageBand = child.AgeBand == AgeBand.Age_6_8 ? "6-8" : "9-10";
        var storyLength = StoryLengthRules.ForGeneration(
            safety.StoryLengthTarget,
            safety.MaxStoryLength,
            _learningOptions.Profile(ageBand, readingLevel: learning.ReadingLevel).TargetWords);
        var snapshot = new AIStoryInputContextSnapshot(
            child.Id,
            ageBand,
            learning.ReadingLevel,
            vocabularyLevel,
            language,
            storyLength.Cap,
            ToApprovalModeValue(approvalMode),
            interests,
            categoryRules.Where(item => item.Value == PolicyRule.Allowed).Select(item => item.Key).Order().ToArray(),
            categoryRules.Where(item => item.Value == PolicyRule.Restricted).Select(item => item.Key).Order().ToArray(),
            categoryRules.Where(item => item.Value == PolicyRule.Blocked).Select(item => item.Key).Order().ToArray(),
            allowedTerms,
            restrictedTerms,
            blockedTerms,
            safety.ReadabilityScoreThreshold,
            safety.ParentalGateEnabled,
            safety.SafetyScoreThreshold,
            learning.ComprehensionGoal,
            safety.ConsentPolicyVersion,
            safety.ConsentRecordedAt);

        return new EffectiveContext(
            child.Nickname,
            ageBand,
            learning.ReadingLevel,
            vocabularyLevel,
            language,
            storyLength.Cap,
            approvalMode,
            snapshot,
            Fingerprint(snapshot),
            blockedTerms,
            restrictedTerms,
            storyLength.Target, child.Age);
    }

    private async Task EnsureGeneratePermissionAsync(int userId, int childProfileId, CancellationToken cancellationToken)
    {
        var user = await _unitOfWork.Repository<UserAccount>().GetByIdAsync(userId, cancellationToken)
                   ?? throw new ForbiddenException();
        if (user.Status == AccountStatus.Suspended || user.Role != UserRole.User)
        {
            throw new ForbiddenException("Tài khoản không đủ điều kiện tạo truyện cho Child Profile.");
        }

        if (!await StoryPlatform.Application.Common.ChildOwnership.IsOwnerAsync(
                _unitOfWork, childProfileId, userId, cancellationToken))
        {
            throw new ForbiddenException("Bạn không phải người quản lý Child Profile này.");
        }
    }

    private static Dictionary<string, PolicyRule> MergeCategoryRules(
        IEnumerable<SafetyPolicyCategory> personal)
    {
        var merged = new Dictionary<string, PolicyRule>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in personal
                     .Where(item => item.ContentCategory is { IsActive: true })
                     .Select(item => (item.ContentCategory!.Code, item.Rule)))
        {
            if (!merged.TryGetValue(item.Code, out var current) || item.Rule > current)
            {
                merged[item.Code] = item.Rule;
            }
        }

        return merged;
    }

    /// <summary>
    /// Tên và mã các chủ đề bé không được đọc (cùng quy tắc SafetyPolicyEvaluator: có Allowed thì chủ đề ngoài Allowed cũng bị chặn),
    /// để không gửi chúng cho AI như sở thích của bé.
    /// </summary>
    private async Task<HashSet<string>> TermsNotPermittedAsync(
        IReadOnlyDictionary<string, PolicyRule> rules,
        IReadOnlyList<string> blockedTerms,
        CancellationToken cancellationToken)
    {
        var terms = blockedTerms.Select(term => term.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!rules.Values.Contains(PolicyRule.Allowed)) return terms;

        var categories = await _unitOfWork.Repository<ContentCategory>().FindAsync(
            category => category.IsActive, cancellationToken: cancellationToken);
        foreach (var category in categories)
        {
            if (rules.TryGetValue(category.Code, out var rule) && rule == PolicyRule.Allowed) continue;
            terms.Add(category.Code.Trim());
            terms.Add(category.DisplayName.Trim());
        }

        return terms;
    }

    /// <summary>
    /// Kiểm ô Thể loại: tên trùng danh mục phải là chủ đề bé được đọc (cùng quy tắc SafetyPolicyEvaluator) và không thuộc nhóm cảnh báo an toàn.
    /// Trả về phần người dùng tự nhập (không có trong danh mục) để bộ lọc đầu vào quét tiếp; null nếu không có.
    /// </summary>
    private async Task<string?> ResolveCustomGenreAsync(string? genre, AIStoryInputContextSnapshot context, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(genre)) return null;
        var categories = await _unitOfWork.Repository<ContentCategory>().FindAsync(
            category => category.IsActive && !category.IsDeleted, cancellationToken: cancellationToken);
        var custom = new List<string>();
        // Creator có thể chọn nhiều thể loại, ghép thành "A, B".
        foreach (var name in genre.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var match = categories.FirstOrDefault(category =>
                string.Equals(category.DisplayName.Trim().Normalize(), name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(category.Code.Trim(), name, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                custom.Add(name);
                continue;
            }

            if (match.Group == ContentCategoryGroup.SafetyWarning ||
                context.BlockedCategoryCodes.Contains(match.Code, StringComparer.OrdinalIgnoreCase))
                throw new BadRequestException($"Thể loại hoặc chủ đề \"{match.DisplayName}\" không phù hợp với cài đặt an toàn đang áp dụng. Hãy chọn chủ đề khác.");
            if (context.AllowedCategoryCodes.Count > 0 &&
                !context.AllowedCategoryCodes.Contains(match.Code, StringComparer.OrdinalIgnoreCase))
                throw new BadRequestException($"Thể loại hoặc chủ đề \"{match.DisplayName}\" chưa được Cho phép trong cài đặt an toàn của bé. Hãy chọn chủ đề khác.");
        }

        return custom.Count == 0 ? null : string.Join(", ", custom);
    }

    private static IReadOnlyList<string> Terms(
        IReadOnlyDictionary<string, PolicyRule> rules,
        IReadOnlyDictionary<string, string> displayNames,
        PolicyRule rule) => rules
        .Where(item => item.Value == rule)
        .SelectMany(item => displayNames.TryGetValue(item.Key, out var displayName)
            ? new[] { item.Key, displayName }
            : new[] { item.Key })
        .Where(item => !string.IsNullOrWhiteSpace(item))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private static void ValidateAgainstContext(AcceptedAIStoryInputSnapshot input, EffectiveContext context)
    {
        if (input.TargetLength > context.MaximumLength)
        {
            throw new BadRequestException($"Target Length không được vượt Maximum Length {context.MaximumLength} từ Safety Policy.");
        }
    }

    /// <summary>Số nhân vật tối thiểu của truyện học tập: lời thoại cho tương tác lúc nghe cần ít nhất hai người nói.</summary>
    public const int LearningMinimumCharacters = 2;

    /// <summary>Ô Ý tưởng chỉ nhận sự việc chính; lời thoại do AI viết từ ô Nhân vật nên không được đặt trong Ý tưởng.</summary>
    public static bool TopicContainsDialogue(string? topic) =>
        !string.IsNullOrEmpty(topic) && topic.IndexOfAny(['"', '“', '”', '«', '»']) >= 0;

    private static void ValidateCreativeInput(AcceptedAIStoryInputSnapshot input, StoryOutputMode outputMode)
    {
        if (TopicContainsDialogue(input.Topic))
            throw new BadRequestException("Ô Ý tưởng không chứa lời thoại trong dấu ngoặc kép. Lời thoại sẽ do AI viết từ các nhân vật trong ô Nhân vật.");

        if (input.TargetLength is < 0 or > 10000) throw new BadRequestException("Target Length phải từ 0 đến 10000; 0 dùng độ dài theo nhóm tuổi.");
        if (input.Topic.Length < 2 || input.Lesson.Length is < 2 or > 500)
        {
            throw new BadRequestException("Topic và Lesson là bắt buộc và phải nằm trong giới hạn cho phép.");
        }

        if (input.CharacterMode == "specified" && input.Characters.Count == 0)
        {
            throw new BadRequestException("Character mode 'specified' yêu cầu ít nhất một mô tả nhân vật.");
        }

        if (input.Characters.Count > 10 || input.Characters.Any(item => item.Length > 500))
        {
            throw new BadRequestException("Tối đa 10 nhân vật, mỗi nhân vật tối đa 500 ký tự.");
        }

        if (input.SettingMode == "specified" && string.IsNullOrWhiteSpace(input.Setting))
        {
            throw new BadRequestException("Setting mode 'specified' yêu cầu mô tả bối cảnh.");
        }

        if (outputMode == StoryOutputMode.Learning && input.CharacterMode == "specified" &&
            input.Characters.Count < LearningMinimumCharacters)
            throw new BadRequestException($"Truyện học tập cần ít nhất {LearningMinimumCharacters} nhân vật để có lời thoại cho tương tác lúc nghe. Hãy thêm nhân vật hoặc dùng nút Gợi ý.");
    }

    private static void ValidateDataAnnotations(object value)
    {
        var results = new List<ValidationResult>();
        if (!Validator.TryValidateObject(value, new ValidationContext(value), results, true))
        {
            throw new BadRequestException(string.Join(" ", results.Select(item => item.ErrorMessage)));
        }
    }

    private static AcceptedAIStoryInputSnapshot Normalize(AIStoryCreativeInputDto input)
    {
        var characterMode = NormalizeToken(input.CharacterMode);
        var settingMode = NormalizeToken(input.SettingMode);
        return new AcceptedAIStoryInputSnapshot(
            NormalizeText(input.Topic),
            NormalizeGenre(input.Genre),
            characterMode,
            characterMode == "ai_suggested"
                ? []
                : input.Characters.Select(NormalizeText).Where(item => item.Length > 0).ToArray(),
            settingMode,
            settingMode == "ai_suggested" || string.IsNullOrWhiteSpace(input.Setting) ? null : NormalizeText(input.Setting),
            NormalizeText(input.Lesson),
            NormalizeToken(input.VocabularyLevel),
            string.IsNullOrWhiteSpace(input.Language) ? string.Empty : NormalizeToken(input.Language),
            input.TargetLength);
    }

    /// <summary>Đưa về dạng Unicode dựng sẵn để so được với tên trong danh mục khi máy gõ dấu tổ hợp.</summary>
    private static string? NormalizeGenre(string? value) => string.IsNullOrWhiteSpace(value) ? null : NormalizeText(value).Normalize();
    private static string NormalizeText(string value) => string.Join(' ', value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    private static string NormalizeToken(string value) => NormalizeText(value).ToLowerInvariant();

    private static string ToApprovalModeValue(ApprovalMode mode) => mode == ApprovalMode.AlwaysManual
        ? "always_manual"
        : "auto_publish_on_threshold";

    private static string Fingerprint<T>(T value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static string InputFingerprint(AcceptedAIStoryInputSnapshot input, StoryOutputMode outputMode, AIStoryInputContextSnapshot context) =>
        context.FamilyChildProfileIds is not null
            ? Fingerprint(new { input, outputMode, childProfileIds = context.FamilyChildProfileIds })
            : context.QuickGeneration
            ? Fingerprint(new { input, outputMode, quick = true, quizQuestionCount = outputMode == StoryOutputMode.Learning ? context.LearningProfile?.QuizTarget : null })
            : outputMode == StoryOutputMode.Learning
            ? Fingerprint(input) // Giữ tương thích fingerprint của request cũ.
            : Fingerprint(new { input, outputMode = StoryOutputModeContract.Format(outputMode) });

    private static InputGuardrailResult TechnicalFailure(string code, string fallback) =>
        new(InputGuardrailDecision.Error, code, fallback, true, RuleBasedInputGuardrail.Version);

    private static string SanitizeFallback(string value) => value.Length <= 500 ? value : value[..500];

    private AIStoryInputContextDto ToContextDto(EffectiveContext context) => new()
    {
        ChildProfileId = context.Snapshot.ChildProfileId ?? 0,
        ChildProfileIds = context.Snapshot.FamilyChildProfileIds,
        ChildNickname = context.ChildNickname,
        AgeBand = context.AgeBand,
        Age = context.ChildAge,
        ReadingLevel = context.ReadingLevel,
        DefaultVocabularyLevel = context.VocabularyLevel,
        AvailableVocabularyLevels = context.Snapshot.FamilyChildProfileIds is null ? VocabularyLevels : VocabularyLevels.Take(context.ReadingLevel).ToArray(),
        DefaultLanguage = context.Language,
        AvailableLanguages = [context.Language],
        MaximumLength = context.MaximumLength,
        RecommendedTargetLength = _learningOptions.Profile(context.AgeBand, context.DefaultTargetLength ?? 0, context.ReadingLevel).TargetWords,
        RequiredApprovalMode = ToApprovalModeValue(context.ApprovalMode),
        ParentalGateEnabled = context.Snapshot.ParentalGateEnabled,
        SafetyScoreThreshold = context.Snapshot.SafetyScoreThreshold,
        ReadabilityScoreThreshold = context.Snapshot.ReadabilityScoreThreshold,
        ComprehensionGoal = context.Snapshot.ComprehensionGoal,
        Interests = context.Snapshot.Interests,
        AllowedCategoryCodes = context.Snapshot.AllowedCategoryCodes,
        RestrictedCategoryCodes = context.Snapshot.RestrictedCategoryCodes,
        BlockedCategoryCodes = context.Snapshot.BlockedCategoryCodes
    };

    private static AIStoryInputProgressDto ToProgressDto(StoryGenerationRequest request) => new()
    {
        StoryId = request.StoryId,
        OutputMode = StoryOutputModeContract.Format(request.Story?.OutputMode ?? StoryOutputMode.Learning),
        RequestId = request.Id,
        InputStatus = request.Status switch
        {
            GenerationInputStatus.PendingInput => "pending_input",
            GenerationInputStatus.CheckingInput => "checking_input",
            GenerationInputStatus.InputAccepted => "input_accepted",
            GenerationInputStatus.InputBlocked => "input_blocked",
            _ => "input_check_failed"
        },
        HandoffStatus = request.HandoffJobId.HasValue || request.HandoffJob is not null ? "pending_dispatch" : "none",
        HandoffJobId = request.HandoffJobId == 0 ? request.HandoffJob?.Id : request.HandoffJobId,
        AttemptCount = request.AttemptCount,
        MaxAttempts = request.MaxAttempts,
        ReasonCode = request.ReasonCode,
        FallbackMessage = request.FallbackMessage,
        CanRetry = request.CanRetry,
        CreatedAt = request.CreatedAt,
        UpdatedAt = request.UpdatedAt,
        GuardrailCheckedAt = request.GuardrailCheckedAt,
        HandoffCreatedAt = request.HandoffCreatedAt
    };

    private sealed record EffectiveContext(
        string ChildNickname,
        string AgeBand,
        int ReadingLevel,
        string VocabularyLevel,
        string Language,
        int MaximumLength,
        ApprovalMode ApprovalMode,
        AIStoryInputContextSnapshot Snapshot,
        string Fingerprint,
        IReadOnlyList<string> BlockedTerms,
        IReadOnlyList<string> RestrictedTerms,
        int? DefaultTargetLength = null,
        int? ChildAge = null);
}
