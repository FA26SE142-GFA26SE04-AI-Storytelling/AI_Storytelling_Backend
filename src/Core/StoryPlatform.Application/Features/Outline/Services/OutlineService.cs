using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Common;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AiActivity.Services;
using StoryPlatform.Application.Features.AIStoryInput.Guardrails;
using StoryPlatform.Application.Features.AIStoryInput.Models;
using StoryPlatform.Application.Features.GenerationFailures;
using System.Text.Json.Nodes;
using StoryPlatform.Application.Features.Outline.DTOs;
using StoryPlatform.Application.Features.Outline.Guardrails;
using StoryPlatform.Application.Features.Outline.Interfaces;
using StoryPlatform.Application.Features.PlanBenefits.DTOs;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;
using StoryPlatform.Application.Features.TokenQuota.Services;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Contracts.AI.Responses;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Outline.Services;

public sealed partial class OutlineService : IOutlineService, IOutlineJobProcessor
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan JobLease = TimeSpan.FromMinutes(4);
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAIStoryGenerationClient _aiClient;
    private readonly IOutlineReviewGuardrail _guardrail;
    private readonly IOutlineJobFailureFinalizer _failureFinalizer;
    private readonly IGrayZoneEvaluator? _moderation;
    private readonly IAccountAiActivityService _aiActivity;
    private readonly ITokenQuotaService? _tokenQuota;

    private readonly IPlanSettingsProvider? _planSettings;
    private readonly IBlockedContentAttributor? _attributor;
    private readonly IInputGuardrail? _inputGuardrail;
    private readonly ISystemSettingsProvider? _systemSettings;

    public OutlineService(
        IUnitOfWork unitOfWork,
        IAIStoryGenerationClient aiClient,
        IOutlineReviewGuardrail guardrail,
        IOutlineJobFailureFinalizer failureFinalizer, IGrayZoneEvaluator? moderation = null,
        ITokenQuotaService? tokenQuota = null, IPlanSettingsProvider? planSettings = null,
        IAccountAiActivityService? aiActivity = null, IBlockedContentAttributor? attributor = null, IInputGuardrail? inputGuardrail = null,
        ISystemSettingsProvider? systemSettings = null)
    {
        _attributor = attributor;
        _inputGuardrail = inputGuardrail;
        _systemSettings = systemSettings;
        _tokenQuota = tokenQuota;
        _planSettings = planSettings;
        _unitOfWork = unitOfWork;
        _aiClient = aiClient;
        _guardrail = guardrail;
        _failureFinalizer = failureFinalizer;
        _moderation = moderation;
        _aiActivity = aiActivity ?? new AccountAiActivityService(unitOfWork);
    }

    public async Task<OutlineProgressDto> GetCurrentAsync(int userId, int storyId, CancellationToken cancellationToken = default)
    {
        var story = await LoadAuthorizedStoryForReviewAsync(userId, storyId, cancellationToken);
        var versions = await VersionsAsync(storyId, cancellationToken);
        var jobs = await JobsAsync(storyId, cancellationToken);
        var usage = await StoryRegenerationLimits.GetUsageAsync(_unitOfWork, _planSettings, storyId, cancellationToken);
        var current = versions.FirstOrDefault(item => item.IsCurrent);
        var request = await _unitOfWork.Repository<StoryGenerationRequest>().FirstOrDefaultAsync(
            item => item.StoryId == storyId && item.Status == GenerationInputStatus.InputAccepted, cancellationToken: cancellationToken);
        return ToProgress(story, current, jobs, usage.Outline, ReadStoryElements(request?.AcceptedInputJson, current, story),
            await SectionEditUsageAsync(storyId, cancellationToken));
    }

    public async Task<OutlineProgressDto> UpdateStoryElementsAsync(
        int userId,
        int storyId,
        UpdateStoryElementsRequestDto input,
        CancellationToken cancellationToken = default)
    {
        ValidateObject(input);
        var characters = (input.Characters ?? []).Select(NormalizeText).Where(item => item.Length > 0).ToArray();
        var setting = string.IsNullOrWhiteSpace(input.Setting) ? null : NormalizeText(input.Setting);
        if (characters.Length > 10 || characters.Any(item => item.Length > 500))
            throw new BadRequestException("Tối đa 10 nhân vật, mỗi nhân vật tối đa 500 ký tự.");
        // An toàn trẻ em: không lưu nội dung chưa qua bộ lọc đầu vào.
        if (_inputGuardrail is null) throw new ConflictException("INPUT_GUARDRAIL_UNAVAILABLE");

        await InStoryTransactionAsync(storyId, async () =>
        {
            var story = await LoadAuthorizedStoryAsync(userId, storyId, cancellationToken);
            StoryPlatform.Application.Common.CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
            EnsureReviewState(story);
            var current = await LoadCurrentVersionAsync(storyId, input.VersionNo, cancellationToken);
            EnsureOutlineNotApproved(current);
            await EnsureNoActiveOutlineJobAsync(storyId, cancellationToken);
            if (story.OutputMode == StoryOutputMode.Learning && characters.Length is > 0 and < LearningMinimumCharacters)
                throw new BadRequestException($"Truyện học tập cần ít nhất {LearningMinimumCharacters} nhân vật để có lời thoại cho tương tác lúc nghe.");

            var request = await LoadAcceptedRequestAsync(storyId, cancellationToken);
            var context = await LoadAcceptedContextAsync(storyId, cancellationToken);
            var accepted = JsonSerializer.Deserialize<AcceptedAIStoryInputSnapshot>(request.AcceptedInputJson ?? string.Empty, JsonOptions)
                           ?? throw new ConflictException("Story không có Accepted Input Snapshot hợp lệ.");
            var check = await _inputGuardrail.CheckAsync(new InputGuardrailRequest(accepted.Topic, characters, setting, accepted.Lesson,
                PolicyTerms(context.BlockedCategoryTerms, context.BlockedCategoryCodes),
                PolicyTerms(context.RestrictedCategoryTerms, context.RestrictedCategoryCodes)), cancellationToken);
            if (check.Decision != InputGuardrailDecision.Allow)
                throw new BadRequestException(string.IsNullOrWhiteSpace(check.FallbackMessage)
                    ? "Nhân vật hoặc bối cảnh chưa phù hợp. Hãy chỉnh lại nội dung." : check.FallbackMessage);

            request.AcceptedInputJson = WithStoryElements(request.AcceptedInputJson!, accepted, characters, setting, userId, current.Id);
            _unitOfWork.Repository<StoryGenerationRequest>().Update(request);
            return true;
        }, cancellationToken);
        return await GetCurrentAsync(userId, storyId, cancellationToken);
    }

    public async Task<IReadOnlyList<OutlineVersionDto>> GetVersionsAsync(int userId, int storyId, CancellationToken cancellationToken = default)
    {
        await LoadAuthorizedStoryForReviewAsync(userId, storyId, cancellationToken);
        return (await VersionsAsync(storyId, cancellationToken)).Select(ToDto).ToArray();
    }

    public async Task<OutlineVersionDto> GetVersionAsync(
        int userId,
        int storyId,
        int versionNo,
        CancellationToken cancellationToken = default)
    {
        await LoadAuthorizedStoryForReviewAsync(userId, storyId, cancellationToken);
        return ToDto(await LoadVersionAsync(storyId, versionNo, cancellationToken));
    }

    public async Task<OutlineVersionDto> EditAsync(
        int userId,
        int storyId,
        int versionNo,
        EditOutlineRequestDto input,
        CancellationToken cancellationToken = default)
    {
        ValidateObject(input);
        var created = await InStoryTransactionAsync(storyId, async () =>
        {
            var story = await LoadAuthorizedStoryAsync(userId, storyId, cancellationToken);
            StoryPlatform.Application.Common.CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
            EnsureReviewState(story);
            var current = await LoadCurrentVersionAsync(storyId, versionNo, cancellationToken);
            if (await CanReopenApprovedOutlineAsync(storyId, current, cancellationToken))
            {
                if (IsSameOutline(current, input))
                    throw new ConflictException(
                        "Dàn ý chưa có thay đổi nào. Hãy sửa phần chưa phù hợp rồi lưu lại.", "OUTLINE_NOT_CHANGED");
            }
            else
            {
                EnsureOutlineNotApproved(current);
            }
            await EnsureNoActiveOutlineJobAsync(storyId, cancellationToken);
            var context = await LoadAcceptedContextAsync(storyId, cancellationToken);
            if (input.Lesson is not null && string.IsNullOrWhiteSpace(input.Lesson))
                throw new BadRequestException("Bài học không được để trống.");
            var lesson = input.Lesson ?? current.Lesson;
            var safety = _guardrail.Validate(
                input.Title.Trim(), input.Opening.Trim(), input.Development.Trim(), input.Ending.Trim(),
                PolicyTerms(context.BlockedCategoryTerms, context.BlockedCategoryCodes),
                PolicyTerms(context.RestrictedCategoryTerms, context.RestrictedCategoryCodes), lesson);
            if (!safety.IsAllowed)
            {
                throw new BadRequestException($"{safety.ReasonCode}: {safety.FallbackMessage}");
            }

            var next = NewVersion(storyId, await NextVersionNoAsync(storyId, cancellationToken), VersionEditType.HumanEdited,
                userId, input.Title, input.Opening, input.Development, input.Ending, lesson);
            await SwitchCurrentVersionAsync(story, current, next, cancellationToken);
            return next;
        }, cancellationToken);
        return ToDto(created);
    }

    public async Task<OutlineProgressDto> RegenerateAsync(
        int userId,
        int storyId,
        int versionNo,
        RegenerateOutlineRequestDto input,
        CancellationToken cancellationToken = default)
    {
        ValidateObject(input);
        var instruction = await CheckInstructionAsync(input.Instruction, cancellationToken);
        await InAccountAndStoryTransactionAsync(userId, storyId, async () =>
        {
            var story = await LoadAuthorizedStoryAsync(userId, storyId, cancellationToken);
            StoryPlatform.Application.Common.CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
            EnsureReviewState(story);
            var current = await LoadCurrentVersionAsync(storyId, versionNo, cancellationToken);
            EnsureOutlineNotApproved(current);
            var key = input.OperationKey.Trim();
            var existing = await _unitOfWork.Repository<StoryGenerationJob>().FirstOrDefaultAsync(
                item => item.RequestedByUserId == userId &&
                        item.Operation == GenerationJobOperation.RegenerateOutline &&
                        item.OperationKey == key,
                cancellationToken: cancellationToken);
            if (existing is null)
            {
                await EnsureNoActiveOutlineJobAsync(storyId, cancellationToken);
                await EnsureLatestOutlineNotHardBlockedAsync(storyId, cancellationToken);
                // Trong transaction có khoá theo truyện nên hai yêu cầu cùng lúc không vượt giới hạn.
                var usage = await StoryRegenerationLimits.GetUsageAsync(_unitOfWork, _planSettings, storyId, cancellationToken);
                StoryRegenerationLimits.EnsureAvailable(usage.Outline, "dàn ý");
                // Lượt của truyện bỏ dở có thể đã được trả (job dọn lượt): làm tiếp phải giữ lại (409 nếu hết).
                if (_tokenQuota is not null)
                    await _tokenQuota.HoldStoryCreditForRetryAsync(storyId, cancellationToken);
                await _aiActivity.AdmitStoryAsync(userId, story, AiActivityMode.FullCreation, cancellationToken);
                var generationRequest = await LoadAcceptedRequestAsync(storyId, cancellationToken);
                if (input.KeepTitle) EnsureTitleCanBeKept(current.Title, generationRequest);
                var job = new StoryGenerationJob
                {
                    StoryId = storyId,
                    GenerationRequestId = generationRequest.Id,
                    RequestedByUserId = userId,
                    OperationKey = key,
                    Operation = GenerationJobOperation.RegenerateOutline,
                    Stage = JobStage.OutlinePending,
                    Status = GenerationJobStatus.Pending,
                    BaseStoryVersionId = current.Id,
                    GenerationMetadataJson = WithRewriteOptions(null, new(instruction, input.KeepTitle)),
                    AttemptNo = 0,
                    MaxAttempts = 3,
                    StartedAt = DateTime.UtcNow
                };
                await _unitOfWork.Repository<StoryGenerationJob>().AddAsync(job, cancellationToken);
            }
            else if (existing.StoryId != storyId || existing.BaseStoryVersionId != current.Id)
            {
                throw new ConflictException("Operation key đã được sử dụng cho Story hoặc base version khác.");
            }

            return true;
        }, cancellationToken);

        return await GetCurrentAsync(userId, storyId, cancellationToken);
    }

    public async Task<OutlineProgressDto> RetryInitialAsync(
        int userId,
        int storyId,
        RetryOutlineRequestDto input,
        CancellationToken cancellationToken = default)
    {
        ValidateObject(input);
        await InAccountAndStoryTransactionAsync(userId, storyId, async () =>
        {
            var story = await LoadAuthorizedStoryAsync(userId, storyId, cancellationToken);
            StoryPlatform.Application.Common.CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
            if (story.Source != StorySource.Ai || story.Status != StoryStatus.Draft ||
                await _unitOfWork.Repository<StoryVersion>().ExistsAsync(item => item.StoryId == storyId, cancellationToken))
            {
                throw new ConflictException("Chỉ Story draft chưa có outline mới có thể retry initial generation.");
            }

            var key = input.OperationKey.Trim();
            var existing = await _unitOfWork.Repository<StoryGenerationJob>().FirstOrDefaultAsync(
                item => item.RequestedByUserId == userId &&
                        item.Operation == GenerationJobOperation.GenerateOutline &&
                        item.OperationKey == key,
                cancellationToken: cancellationToken);
            if (existing is not null)
            {
                if (existing.StoryId != storyId)
                {
                    throw new ConflictException("Operation key đã được sử dụng cho Story khác.");
                }
                return true;
            }

            await EnsureNoActiveOutlineJobAsync(storyId, cancellationToken);
            var failedInitial = await _unitOfWork.Repository<StoryGenerationJob>().FirstOrDefaultAsync(
                item => item.StoryId == storyId &&
                        item.Operation == GenerationJobOperation.GenerateOutline &&
                        item.Status == GenerationJobStatus.Failed,
                cancellationToken: cancellationToken);
            if (failedInitial is null)
            {
                throw new ConflictException("Story không có initial outline generation thất bại để retry.");
            }

            await EnsureLatestOutlineNotHardBlockedAsync(storyId, cancellationToken);

            await _aiActivity.AdmitStoryAsync(userId, story, AiActivityMode.FullCreation, cancellationToken);

            var request = await LoadAcceptedRequestAsync(storyId, cancellationToken);
            // Lần sinh dàn ý lỗi trước đã trả lượt: thử lại phải giữ lại 1 lượt (409 nếu hết), cùng transaction với job mới.
            if (_tokenQuota is not null)
                await _tokenQuota.HoldStoryCreditForRetryAsync(storyId, cancellationToken);
            await _unitOfWork.Repository<StoryGenerationJob>().AddAsync(new StoryGenerationJob
            {
                StoryId = storyId,
                GenerationRequestId = request.Id,
                RequestedByUserId = userId,
                OperationKey = key,
                Operation = GenerationJobOperation.GenerateOutline,
                Stage = JobStage.OutlinePending,
                Status = GenerationJobStatus.Pending,
                AttemptNo = 0,
                MaxAttempts = 3,
                StartedAt = DateTime.UtcNow
            }, cancellationToken);
            return true;
        }, cancellationToken);

        return await GetCurrentAsync(userId, storyId, cancellationToken);
    }

    private async Task<bool> WasPreviousOutlineBlockedAsync(StoryGenerationJob job, CancellationToken cancellationToken)
    {
        var previous = (await _unitOfWork.Repository<StoryGenerationJob>().FindAsync(
                item => item.StoryId == job.StoryId && item.Id < job.Id &&
                        (item.Operation == GenerationJobOperation.GenerateOutline ||
                         item.Operation == GenerationJobOperation.RegenerateOutline),
                cancellationToken: cancellationToken))
            .OrderByDescending(item => item.Id)
            .FirstOrDefault();
        return previous?.Status == GenerationJobStatus.Failed && GenerationFailureClassifier.NeedsAttribution(previous.ErrorCode);
    }

    /// <summary>
    /// Job dàn ý gần nhất bị chặn vì chính yêu cầu của người dùng không phù hợp với trẻ: thử lại với yêu cầu cũ sẽ lại bị chặn và
    /// tốn token, nên buộc sửa yêu cầu. AI tự viết lệch thì được thử lại.
    /// </summary>
    private async Task EnsureLatestOutlineNotHardBlockedAsync(int storyId, CancellationToken cancellationToken)
    {
        var latest = (await _unitOfWork.Repository<StoryGenerationJob>().FindAsync(
                item => item.StoryId == storyId &&
                        (item.Operation == GenerationJobOperation.GenerateOutline ||
                         item.Operation == GenerationJobOperation.RegenerateOutline),
                cancellationToken: cancellationToken))
            .OrderByDescending(item => item.Id)
            .FirstOrDefault();
        if (latest is { Status: GenerationJobStatus.Failed, ErrorCode: "MODERATION_HARD_BLOCK", FailureSource: GenerationFailureSource.User })
        {
            throw new ConflictException(
                "Nội dung dàn ý bị chặn vì không phù hợp với trẻ. Hãy sửa yêu cầu (chủ đề, nhân vật, bối cảnh) và tạo yêu cầu mới.",
                "OUTLINE_INPUT_CHANGE_REQUIRED");
        }
    }

    public async Task<OutlineProgressDto> ApproveAsync(
        int userId,
        int storyId,
        int versionNo,
        ApproveOutlineRequestDto input,
        CancellationToken cancellationToken = default)
    {
        ValidateObject(input);
        return await InAccountAndStoryTransactionAsync(userId, storyId, async () =>
        {
            var story = await LoadAuthorizedStoryForApprovalAsync(userId, storyId, cancellationToken);
            StoryPlatform.Application.Common.CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
            EnsureReviewState(story);
            var version = await LoadCurrentVersionAsync(storyId, versionNo, cancellationToken);
            if (version.Content is not null)
            {
                throw new ConflictException("Chỉ outline chưa có content mới được approve trong Phase 2.");
            }
            // Dàn ý viết trước khi đổi nhân vật/bối cảnh thì không khớp truyện sẽ viết: phải làm mới dàn ý trước.
            var acceptedRequest = await LoadAcceptedRequestAsync(storyId, cancellationToken);
            if (ReadStoryElements(acceptedRequest.AcceptedInputJson, version, story)?.NeedsOutlineRefresh == true)
                throw new ConflictException("OUTLINE_REFRESH_REQUIRED: Bạn vừa đổi nhân vật hoặc bối cảnh. Hãy viết lại dàn ý (hoặc sửa dàn ý) trước khi duyệt.");

            await EnsureNoActiveOutlineJobAsync(storyId, cancellationToken);
            await _aiActivity.AdmitStoryAsync(story.AuthorUserId, story, AiActivityMode.FullCreation, cancellationToken);
            // Lượt của truyện bỏ dở có thể đã được trả (job dọn lượt): duyệt dàn ý để sinh nội dung phải giữ lại lượt.
            if (_tokenQuota is not null)
                await _tokenQuota.HoldStoryCreditForRetryAsync(storyId, cancellationToken);
            var key = input.ApprovalKey.Trim();
            var existing = await _unitOfWork.Repository<StoryGenerationJob>().FirstOrDefaultAsync(
                item => item.RequestedByUserId == userId &&
                        item.Operation == GenerationJobOperation.GenerateContent &&
                        item.OperationKey == key,
                cancellationToken: cancellationToken);
            if (existing is not null)
            {
                if (existing.StoryId != storyId || (existing.BaseStoryVersionId ?? existing.StoryVersionId) != version.Id)
                {
                    throw new ConflictException("Approval key đã được sử dụng cho StoryVersion khác.");
                }
                return ToProgress(story, version, await JobsAsync(storyId, cancellationToken));
            }

            if (version.OutlineApprovedAt.HasValue || await _unitOfWork.Repository<StoryGenerationJob>().ExistsAsync(
                    item => item.Operation == GenerationJobOperation.GenerateContent &&
                            (item.BaseStoryVersionId == version.Id || item.StoryVersionId == version.Id),
                    cancellationToken))
            {
                throw new ConflictException("StoryVersion này đã được approve bằng một approval key khác.");
            }

            var generationRequest = await LoadAcceptedRequestAsync(storyId, cancellationToken);
            var handoff = new StoryGenerationJob
            {
                StoryId = storyId,
                GenerationRequestId = generationRequest.Id,
                BaseStoryVersionId = version.Id,
                RequestedByUserId = userId,
                OperationKey = key,
                Operation = GenerationJobOperation.GenerateContent,
                Stage = JobStage.ContentPending,
                Status = GenerationJobStatus.Pending,
                AttemptNo = 0,
                MaxAttempts = 3,
                StartedAt = DateTime.UtcNow
            };
            version.OutlineApprovedByUserId = userId;
            version.OutlineApprovedAt = DateTime.UtcNow;

            var sourceJob = await _unitOfWork.Repository<StoryGenerationJob>().FirstOrDefaultAsync(
                item => item.StoryVersionId == version.Id &&
                        (item.Operation == GenerationJobOperation.GenerateOutline ||
                         item.Operation == GenerationJobOperation.RegenerateOutline),
                cancellationToken: cancellationToken);
            _unitOfWork.Repository<StoryVersion>().Update(version);
            if (sourceJob is not null)
            {
                sourceJob.Stage = JobStage.OutlineApproved;
                _unitOfWork.Repository<StoryGenerationJob>().Update(sourceJob);
                RotateToken(sourceJob);
            }

            await _unitOfWork.Repository<StoryGenerationJob>().AddAsync(handoff, cancellationToken);
            return ToProgress(story, version, (await JobsAsync(storyId, cancellationToken)).Append(handoff).ToArray());
        }, cancellationToken);
    }

    public async Task<OutlineProgressDto> RejectAsync(
        int userId,
        int storyId,
        int versionNo,
        RejectOutlineRequestDto input,
        CancellationToken cancellationToken = default)
    {
        ValidateObject(input);
        return await InAccountAndStoryTransactionAsync(userId, storyId, async () =>
        {
            var story = await LoadAuthorizedStoryAsync(userId, storyId, cancellationToken);
            StoryPlatform.Application.Common.CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
            EnsureReviewState(story);
            var version = await LoadCurrentVersionAsync(storyId, versionNo, cancellationToken);
            await EnsureNoActiveOutlineJobAsync(storyId, cancellationToken);
            EnsureOutlineNotApproved(version);
            var job = await _unitOfWork.Repository<StoryGenerationJob>().FirstOrDefaultAsync(
                item => item.StoryVersionId == version.Id &&
                        (item.Operation == GenerationJobOperation.GenerateOutline ||
                         item.Operation == GenerationJobOperation.RegenerateOutline),
                cancellationToken: cancellationToken);
            story.Status = StoryStatus.Rejected;
            // AI đã tạo được dàn ý nên từ chối thì bị trừ lượt; chỉ trả khi lần sinh lại gần nhất lỗi do hệ thống.
            await TokenQuotaService.SettleStoryCreditAsync(_unitOfWork, storyId, cancellationToken);
            if (job is not null)
            {
                job.Stage = JobStage.OutlineRejected;
                job.FallbackMessage = input.Reason.Trim();
            }

            _unitOfWork.Repository<Story>().Update(story);
            if (job is not null)
            {
                _unitOfWork.Repository<StoryGenerationJob>().Update(job);
                RotateToken(job);
            }
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            await _aiActivity.ReconcileStoryAiActivityAsync(story.AuthorUserId, storyId, cancellationToken);
            return ToProgress(story, version, await JobsAsync(storyId, cancellationToken));
        }, cancellationToken);
    }

    public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var job = await _unitOfWork.Repository<StoryGenerationJob>().FirstOrDefaultAsync(
            item => ((item.Status == GenerationJobStatus.Pending && item.Stage == JobStage.OutlinePending) ||
                     (item.Status == GenerationJobStatus.Processing && item.Stage == JobStage.OutlineGenerating &&
                      item.LeaseExpiresAt < now)) &&
                    (item.Operation == GenerationJobOperation.GenerateOutline ||
                     item.Operation == GenerationJobOperation.RegenerateOutline),
            cancellationToken: cancellationToken);
        if (job is null)
        {
            return false;
        }

        job.Status = GenerationJobStatus.Processing;
        job.Stage = JobStage.OutlineGenerating;
        job.StartedAt = DateTime.UtcNow;
        job.LeaseExpiresAt = DateTime.UtcNow.Add(JobLease);
        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            _unitOfWork.Repository<StoryGenerationJob>().Update(job);
            RotateToken(job);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(cancellationToken);
            return false;
        }

        var claimedToken = job.ConcurrencyToken;
        try
        {
            // Token của mọi lần gọi AI API trong job này được ghi vào truyện (ngân sách token mỗi lượt).
            using (AiUsageContext.Begin(job.StoryId, job.Id))
            {
                await GenerateAndPersistAsync(job, cancellationToken);
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            var errorCode = PublicErrorCode(exception);
            Console.Error.WriteLine($"[OutlineJob {job.Id} Error] {errorCode} {DescribeForLog(exception)}");
            if (_attributor is not null && GenerationFailureClassifier.NeedsAttribution(errorCode))
            {
                var failure = await _attributor.AttributeAsync(
                    job, errorCode, GenerationFailure.CategoriesOf(exception), cancellationToken);
                await _failureFinalizer.MarkFailedAsync(job.Id, claimedToken, failure, CancellationToken.None);
            }
            else
            {
                await _failureFinalizer.MarkFailedAsync(job.Id, claimedToken, errorCode, CancellationToken.None);
            }
        }

        return true;
    }

    private async Task GenerateAndPersistAsync(StoryGenerationJob job, CancellationToken cancellationToken)
    {
        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(job.StoryId, cancellationToken)
                    ?? throw new InvalidOperationException("STORY_NOT_FOUND");
        var request = job.GenerationRequestId.HasValue
            ? await _unitOfWork.Repository<StoryGenerationRequest>().GetByIdAsync(job.GenerationRequestId.Value, cancellationToken)
            : await _unitOfWork.Repository<StoryGenerationRequest>().FirstOrDefaultAsync(
                item => item.HandoffJobId == job.Id, cancellationToken: cancellationToken);
        if (story.Source != StorySource.Ai || story.Status == StoryStatus.Ready ||
            (story.Status == StoryStatus.Rejected && job.Operation != GenerationJobOperation.RegenerateOutline) ||
            request is null || request.Status != GenerationInputStatus.InputAccepted ||
            string.IsNullOrWhiteSpace(request.AcceptedInputJson))
        {
            throw new InvalidOperationException("INVALID_PHASE1_HANDOFF");
        }

        var input = JsonSerializer.Deserialize<AcceptedAIStoryInputSnapshot>(request.AcceptedInputJson, JsonOptions)
                    ?? throw new InvalidOperationException("ACCEPTED_INPUT_MISSING");
        var context = JsonSerializer.Deserialize<AIStoryInputContextSnapshot>(request.ContextSnapshotJson, JsonOptions)
                      ?? throw new InvalidOperationException("CONTEXT_SNAPSHOT_MISSING");
        GenerationStoryAccess.ValidateSnapshot(story, context);
        StoryVersion? baseVersion = null;
        if (job.Operation == GenerationJobOperation.RegenerateOutline)
        {
            baseVersion = job.BaseStoryVersionId.HasValue
                ? await _unitOfWork.Repository<StoryVersion>().FirstOrDefaultAsync(item => item.Id == job.BaseStoryVersionId.Value, cancellationToken: cancellationToken)
                : null;
            if (story.Status != StoryStatus.OutlineReview || baseVersion is null || !baseVersion.IsCurrent)
            {
                throw new InvalidOperationException("STALE_BASE_VERSION");
            }
        }
        else if (story.Status != StoryStatus.Draft)
        {
            throw new InvalidOperationException("STORY_STATE_CHANGED");
        }

        var rewrite = baseVersion is null ? new(null, false) : RewriteOptionsOf(job);
        IReadOnlyList<StoryVersion> written = baseVersion is null ? [] : await VersionsAsync(story.Id, cancellationToken);
        var lesson = EditedLessonOf(written) ?? input.Lesson;
        var aiRequest = new GenerateOutlineRequest
        {
            RevisionInstruction = rewrite.Instruction,
            KeepTitle = rewrite.KeepTitle,
            PreviousTitle = baseVersion?.Title,
            PreviousOutline = baseVersion is null ? null : OutlineOf(baseVersion),
            // Có lời dặn thì AI sửa từ bản đang có, không cần tránh các bản trước.
            EarlierOutlines = baseVersion is null || rewrite.Instruction is not null ? null : EarlierOutlinesOf(written, baseVersion),
            RequestId = $"outline-job-{job.Id}",
            AgeBand = context.AgeBand,
            ReadingLevel = context.ReadingLevel.ToString(),
            VocabularyLevel = context.VocabularyLevel,
            Language = context.Language,
            Source = "ai",
            // Lần trước bị chặn vì an toàn: yêu cầu AI viết thận trọng ngay từ lần gọi đầu.
            StrongSafetyGuidance = await WasPreviousOutlineBlockedAsync(job, cancellationToken),
            Interests = context.Interests,
            ComprehensionGoal = context.ComprehensionGoal,
            StoryParameters = input.ToStoryParameters() with { Lesson = lesson },
            Constraints = new GenerationConstraintsDto
            {
                Readability = ContentReadabilityLimits.ForLevel(context.ReadingLevel, context.ReadabilityScoreThreshold),
                MaximumWords = context.MaximumLength,
                RequiresDialogue = story.OutputMode == StoryOutputMode.Learning,
                AllowedTopics = context.AllowedCategoryCodes,
                RestrictedTopics = PolicyTerms(context.RestrictedCategoryTerms, context.RestrictedCategoryCodes),
                BlockedTopics = PolicyTerms(context.BlockedCategoryTerms, context.BlockedCategoryCodes)
            }
        };
        var result = await _aiClient.GenerateOutlineAsync(aiRequest, cancellationToken);
        var safety = _guardrail.Validate(result.Title, result.Outline.Opening, result.Outline.Development,
            result.Outline.Ending,
            PolicyTerms(context.BlockedCategoryTerms, context.BlockedCategoryCodes),
            PolicyTerms(context.RestrictedCategoryTerms, context.RestrictedCategoryCodes), result.Lesson);
        if (!safety.IsAllowed)
        {
            throw new InvalidOperationException(safety.ReasonCode);
        }

        if (_moderation?.IsConfigured == true)
        {
            for (var safetyAttempt = 0; ; safetyAttempt++)
            {
                var assessment = await _moderation.EvaluateAsync(new GrayZoneScan("phase2", context.AgeBand, context.Language,
                    [new("section", "title", result.Title), new("section", "opening", result.Outline.Opening),
                     new("section", "development", result.Outline.Development), new("section", "ending", result.Outline.Ending),
                     .. string.IsNullOrWhiteSpace(result.Lesson) ? Array.Empty<ModerationText>() : [new("section", "lesson", result.Lesson)]],
                    PolicyTerms(context.BlockedCategoryTerms, context.BlockedCategoryCodes).ToArray())
                { ReadingLevel = context.ReadingLevel }, cancellationToken);
                if (assessment.Zone == ModerationZone.Safe) break;
                if (assessment.Zone == ModerationZone.HardBlock)
                    throw GenerationFailure.WithCategories(new InvalidOperationException("MODERATION_HARD_BLOCK"), assessment.Findings.Select(x => x.Category));
                if (safetyAttempt == 1)
                    throw GenerationFailure.WithCategories(new InvalidOperationException("OUTLINE_GRAY_ZONE_UNRESOLVED"), assessment.Findings.Select(x => x.Category));
                var saferRequest = aiRequest with
                {
                    RequestId = $"outline-job-{job.Id}-safety-retry",
                    StrongSafetyGuidance = true,
                    Constraints = aiRequest.Constraints with
                    {
                        RestrictedTopics = aiRequest.Constraints.RestrictedTopics.Concat(assessment.Findings.Select(x => x.Category)).Distinct().ToArray()
                    }
                };
                result = await _aiClient.GenerateOutlineAsync(saferRequest, cancellationToken);
                var retrySafety = _guardrail.Validate(result.Title, result.Outline.Opening, result.Outline.Development, result.Outline.Ending,
                    PolicyTerms(context.BlockedCategoryTerms, context.BlockedCategoryCodes),
                    PolicyTerms(context.RestrictedCategoryTerms, context.RestrictedCategoryCodes), result.Lesson);
                if (!retrySafety.IsAllowed) throw new InvalidOperationException(retrySafety.ReasonCode);
            }
        }

        if (job.Operation == GenerationJobOperation.RegenerateOutline)
        {
            var stillCurrent = await _unitOfWork.Repository<StoryVersion>().ExistsAsync(
                item => item.Id == job.BaseStoryVersionId && item.StoryId == story.Id && item.IsCurrent,
                cancellationToken);
            if (!stillCurrent)
            {
                throw new InvalidOperationException("STALE_BASE_VERSION");
            }
        }

        var versions = await VersionsAsync(story.Id, cancellationToken);
        var current = versions.FirstOrDefault(item => item.IsCurrent);
        var created = NewVersion(story.Id, versions.Select(item => item.VersionNo).DefaultIfEmpty().Max() + 1,
            job.Operation == GenerationJobOperation.GenerateOutline ? VersionEditType.Initial : VersionEditType.AiRegenerated,
            null, rewrite.KeepTitle ? baseVersion!.Title : result.Title, result.Outline.Opening, result.Outline.Development, result.Outline.Ending,
            string.IsNullOrWhiteSpace(result.Lesson) ? lesson : result.Lesson);
        var metadataJson = WithCheckedParts(WithRewriteOptions(JsonSerializer.Serialize(result.Metadata, JsonOptions), rewrite), result.CheckedParts);

        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            if (current is not null)
            {
                current.IsCurrent = false;
                _unitOfWork.Repository<StoryVersion>().Update(current);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }
            story.Title = created.Title;
            story.Status = StoryStatus.OutlineReview;
            job.StoryVersion = created;
            job.Stage = JobStage.OutlineGenerated;
            job.Status = GenerationJobStatus.Completed;
            job.CompletedAt = DateTime.UtcNow;
            job.LeaseExpiresAt = null;
            job.AttemptNo = result.Metadata.AttemptCount;
            job.ErrorCode = null;
            job.FallbackMessage = null;
            job.GenerationMetadataJson = metadataJson;
            await _unitOfWork.Repository<StoryVersion>().AddAsync(created, cancellationToken);
            _unitOfWork.Repository<Story>().Update(story);
            _unitOfWork.Repository<StoryGenerationJob>().Update(job);
            RotateToken(job);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            _unitOfWork.DiscardTrackedChanges();
            throw;
        }
    }

    private async Task SwitchCurrentVersionAsync(
        Story story,
        StoryVersion current,
        StoryVersion next,
        CancellationToken cancellationToken)
    {
        current.IsCurrent = false;
        story.Title = next.Title;
        _unitOfWork.Repository<StoryVersion>().Update(current);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        await _unitOfWork.Repository<StoryVersion>().AddAsync(next, cancellationToken);
        _unitOfWork.Repository<Story>().Update(story);
    }

    private async Task<Story> LoadAuthorizedStoryForApprovalAsync(
        int userId,
        int storyId,
        CancellationToken cancellationToken)
    {
        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(storyId, cancellationToken)
                    ?? throw new NotFoundException("Story", storyId);
        if (StoryPlatform.Application.Common.ParentStoryContext.IsEditorStory(story)) throw new ConflictException("PARENT_MANUAL_USE_AUTHORING_API");
        GenerationStoryAccess.EnsureSupported(story);
        if (await GenerationStoryAccess.AuthorizeCreatorAsync(_unitOfWork, story, userId, cancellationToken)) return story;
        if (ParentStoryContext.IsFamilyAiStory(story))
        {
            await GenerationStoryAccess.AuthorizeFamilyAsync(_unitOfWork, story, userId, cancellationToken);
            return story;
        }
        var user = await _unitOfWork.Repository<UserAccount>().GetByIdAsync(userId, cancellationToken)
                   ?? throw new ForbiddenException();
        if (user.Status == AccountStatus.Suspended || user.Role != UserRole.User)
        {
            throw new ForbiddenException();
        }
        if (!await StoryPlatform.Application.Common.ChildOwnership.IsOwnerAsync(_unitOfWork, story.ChildProfileId, userId, cancellationToken))
        {
            throw new ForbiddenException();
        }
        return story;
    }

    private async Task<Story> LoadAuthorizedStoryAsync(
        int userId,
        int storyId,
        CancellationToken cancellationToken)
    {
        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(storyId, cancellationToken)
                    ?? throw new NotFoundException("Story", storyId);
        if (StoryPlatform.Application.Common.ParentStoryContext.IsEditorStory(story)) throw new ConflictException("PARENT_MANUAL_USE_AUTHORING_API");
        GenerationStoryAccess.EnsureSupported(story);
        if (await GenerationStoryAccess.AuthorizeCreatorAsync(_unitOfWork, story, userId, cancellationToken)) return story;
        if (ParentStoryContext.IsFamilyAiStory(story))
        {
            await GenerationStoryAccess.AuthorizeFamilyAsync(_unitOfWork, story, userId, cancellationToken);
            return story;
        }
        var user = await _unitOfWork.Repository<UserAccount>().GetByIdAsync(userId, cancellationToken)
                   ?? throw new ForbiddenException();
        if (user.Status == AccountStatus.Suspended || user.Role != UserRole.User)
        {
            throw new ForbiddenException();
        }
        if (!await StoryPlatform.Application.Common.ChildOwnership.IsOwnerAsync(_unitOfWork, story.ChildProfileId, userId, cancellationToken))
        {
            throw new ForbiddenException();
        }
        return story;
    }

    private async Task<Story> LoadAuthorizedStoryForReviewAsync(
        int userId,
        int storyId,
        CancellationToken cancellationToken)
    {
        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(storyId, cancellationToken)
                    ?? throw new NotFoundException("Story", storyId);
        if (StoryPlatform.Application.Common.ParentStoryContext.IsEditorStory(story)) throw new ConflictException("PARENT_MANUAL_USE_AUTHORING_API");
        GenerationStoryAccess.EnsureSupported(story);
        if (await GenerationStoryAccess.AuthorizeCreatorAsync(_unitOfWork, story, userId, cancellationToken)) return story;
        if (ParentStoryContext.IsFamilyAiStory(story))
        {
            await GenerationStoryAccess.AuthorizeFamilyAsync(_unitOfWork, story, userId, cancellationToken);
            return story;
        }
        var user = await _unitOfWork.Repository<UserAccount>().GetByIdAsync(userId, cancellationToken)
                   ?? throw new ForbiddenException();
        if (user.Status == AccountStatus.Suspended || user.Role != UserRole.User)
        {
            throw new ForbiddenException();
        }
        if (!await StoryPlatform.Application.Common.ChildOwnership.IsOwnerAsync(_unitOfWork, story.ChildProfileId, userId, cancellationToken))
        {
            throw new ForbiddenException();
        }
        return story;
    }

    private async Task<StoryGenerationRequest> LoadAcceptedRequestAsync(int storyId, CancellationToken cancellationToken) =>
        await _unitOfWork.Repository<StoryGenerationRequest>().FirstOrDefaultAsync(
            item => item.StoryId == storyId && item.Status == GenerationInputStatus.InputAccepted,
            cancellationToken: cancellationToken)
        ?? throw new ConflictException("Story không có Accepted Input Snapshot hợp lệ.");

    private async Task<AIStoryInputContextSnapshot> LoadAcceptedContextAsync(int storyId, CancellationToken cancellationToken)
    {
        var request = await LoadAcceptedRequestAsync(storyId, cancellationToken);
        var context = JsonSerializer.Deserialize<AIStoryInputContextSnapshot>(request.ContextSnapshotJson, JsonOptions)
                      ?? throw new ConflictException("Context Snapshot không hợp lệ.");
        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(storyId, cancellationToken) ?? throw new NotFoundException("Story", storyId);
        GenerationStoryAccess.ValidateSnapshot(story, context);
        return context;
    }

    private async Task<StoryVersion> LoadCurrentVersionAsync(int storyId, int versionNo, CancellationToken cancellationToken)
    {
        var version = await LoadVersionAsync(storyId, versionNo, cancellationToken);
        if (!version.IsCurrent)
        {
            throw new ConflictException("StoryVersion không còn là current version.");
        }
        return version;
    }

    private async Task<StoryVersion> LoadVersionAsync(int storyId, int versionNo, CancellationToken cancellationToken) =>
        await _unitOfWork.Repository<StoryVersion>().FirstOrDefaultAsync(
            item => item.StoryId == storyId && item.VersionNo == versionNo,
            cancellationToken: cancellationToken)
        ?? throw new NotFoundException("StoryVersion", versionNo);

    private Task<IReadOnlyList<StoryVersion>> VersionsAsync(int storyId, CancellationToken cancellationToken) =>
        _unitOfWork.Repository<StoryVersion>().FindAsync(item => item.StoryId == storyId, cancellationToken: cancellationToken);

    private Task<IReadOnlyList<StoryGenerationJob>> JobsAsync(int storyId, CancellationToken cancellationToken) =>
        _unitOfWork.Repository<StoryGenerationJob>().FindAsync(item => item.StoryId == storyId, cancellationToken: cancellationToken);

    private async Task<int> NextVersionNoAsync(int storyId, CancellationToken cancellationToken) =>
        (await VersionsAsync(storyId, cancellationToken)).Select(item => item.VersionNo).DefaultIfEmpty().Max() + 1;

    private async Task EnsureNoActiveOutlineJobAsync(int storyId, CancellationToken cancellationToken)
    {
        if (await _unitOfWork.Repository<StoryGenerationJob>().ExistsAsync(
                item => item.StoryId == storyId &&
                        (item.Operation == GenerationJobOperation.GenerateOutline ||
                         item.Operation == GenerationJobOperation.RegenerateOutline) &&
                        (item.Status == GenerationJobStatus.Pending || item.Status == GenerationJobStatus.Processing),
                cancellationToken))
        {
            throw new ConflictException("Đang có một thao tác outline khác hoạt động cho Story này.");
        }
    }

    private const int LearningMinimumCharacters = 2;
    private const string StoryElementEditsKey = "storyElementEdits";

    private static string NormalizeText(string value) =>
        string.Join(' ', value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Ghi nhân vật/bối cảnh mới vào snapshot đã duyệt, giữ lại giá trị cũ, người sửa và thời điểm sửa.</summary>
    private static string WithStoryElements(string json, AcceptedAIStoryInputSnapshot accepted,
        IReadOnlyList<string> characters, string? setting, int userId, int baseVersionId)
    {
        var node = JsonNode.Parse(json)?.AsObject() ?? throw new ConflictException("Story không có Accepted Input Snapshot hợp lệ.");
        var edits = node[StoryElementEditsKey] as JsonArray ?? new JsonArray();
        edits.Add(new JsonObject
        {
            ["previousCharacters"] = new JsonArray(accepted.Characters.Select(item => (JsonNode?)JsonValue.Create(item)).ToArray()),
            ["previousSetting"] = accepted.Setting,
            ["characters"] = new JsonArray(characters.Select(item => (JsonNode?)JsonValue.Create(item)).ToArray()),
            ["setting"] = setting,
            ["editedByUserId"] = userId,
            ["editedAt"] = DateTime.UtcNow,
            ["baseVersionId"] = baseVersionId
        });
        node[StoryElementEditsKey] = edits;
        node["characterMode"] = characters.Count > 0 ? "specified" : "ai_suggested";
        node["characters"] = new JsonArray(characters.Select(item => (JsonNode?)JsonValue.Create(item)).ToArray());
        node["settingMode"] = setting is null ? "ai_suggested" : "specified";
        node["setting"] = setting;
        return node.ToJsonString(JsonOptions);
    }

    private static StoryElementsDto? ReadStoryElements(string? json, StoryVersion? current, Story story)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var accepted = JsonSerializer.Deserialize<AcceptedAIStoryInputSnapshot>(json, JsonOptions);
            if (accepted is null) return null;
            var lastEdit = (JsonNode.Parse(json)?[StoryElementEditsKey] as JsonArray)?.LastOrDefault();
            var baseVersionId = lastEdit?["baseVersionId"]?.GetValue<int>();
            return new StoryElementsDto
            {
                Topic = accepted.Topic,
                Lesson = accepted.Lesson,
                Characters = accepted.Characters ?? [],
                Setting = accepted.Setting,
                Edited = lastEdit is not null,
                // Phiên bản mới (viết lại hoặc sửa tay) sau lần đổi thì đã khớp; còn là bản cũ thì phải làm mới.
                NeedsOutlineRefresh = baseVersionId is not null && current is not null && current.Id == baseVersionId,
                MinimumCharacters = story.OutputMode == StoryOutputMode.Learning ? LearningMinimumCharacters : 0
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void EnsureOutlineNotApproved(StoryVersion version)
    {
        if (version.OutlineApprovedAt.HasValue || version.Content is not null)
            throw new ConflictException("Outline đã duyệt và bàn giao; không thể chỉnh sửa trong Phase 2.");
    }

    /// <summary>
    /// Dàn ý đã duyệt được mở lại để sửa khi nội dung viết từ chính nó bị chặn vì phần người dùng đã sửa; thử lại y nguyên sẽ
    /// lại bị chặn. Lỗi khác thì không mở lại vì thử lại là đủ.
    /// </summary>
    private async Task<bool> CanReopenApprovedOutlineAsync(int storyId, StoryVersion version, CancellationToken cancellationToken)
    {
        if (!version.OutlineApprovedAt.HasValue || version.Content is not null) return false;
        var jobs = await JobsAsync(storyId, cancellationToken);
        if (jobs.Any(job => job.Status is GenerationJobStatus.Pending or GenerationJobStatus.Processing or
                GenerationJobStatus.WaitingForModeration)) return false;
        return jobs.Where(job => job.Operation == GenerationJobOperation.GenerateContent && job.BaseStoryVersionId == version.Id)
            .OrderByDescending(job => job.Id).FirstOrDefault() is
            { Status: GenerationJobStatus.Failed, FailureSource: GenerationFailureSource.User };
    }

    private static bool IsSameOutline(StoryVersion version, EditOutlineRequestDto input)
    {
        static bool Same(string? saved, string? sent) => string.Equals(saved?.Trim(), sent?.Trim(), StringComparison.Ordinal);
        return Same(version.Title, input.Title) && Same(version.OutlineOpening, input.Opening) &&
               Same(version.OutlineDevelopment, input.Development) && Same(version.OutlineEnding, input.Ending) &&
               (input.Lesson is null || Same(version.Lesson, input.Lesson));
    }

    private static void EnsureReviewState(Story story)
    {
        if (story.Source != StorySource.Ai || story.Status != StoryStatus.OutlineReview)
        {
            throw new ConflictException("Story không ở trạng thái outline_review.");
        }
    }

    private static StoryVersion NewVersion(
        int storyId, int versionNo, VersionEditType editType, int? editorUserId,
        string title, string opening, string development, string ending, string? lesson) => new()
        {
            StoryId = storyId,
            VersionNo = versionNo,
            EditType = editType,
            EditorUserId = editorUserId,
            Title = title.Trim(),
            OutlineOpening = opening.Trim(),
            OutlineDevelopment = development.Trim(),
            OutlineEnding = ending.Trim(),
            Content = null,
            Lesson = lesson?.Trim(),
            IsCurrent = true
        };

    private static OutlineVersionDto ToDto(StoryVersion version) => new()
    {
        Id = version.Id,
        VersionNo = version.VersionNo,
        EditType = version.EditType.ToString(),
        Title = version.Title,
        Opening = version.OutlineOpening ?? string.Empty,
        Development = version.OutlineDevelopment ?? string.Empty,
        Ending = version.OutlineEnding ?? string.Empty,
        Lesson = version.Lesson,
        IsCurrent = version.IsCurrent,
        EditorUserId = version.EditorUserId,
        OutlineApprovedByUserId = version.OutlineApprovedByUserId,
        OutlineApprovedAt = version.OutlineApprovedAt,
        CreatedAt = version.CreatedAt
    };

    private static OutlineProgressDto ToProgress(
        Story story,
        StoryVersion? current,
        IReadOnlyList<StoryGenerationJob> jobs,
        RegenerationCounter? regeneration = null,
        StoryElementsDto? storyElements = null,
        RegenerationCounter? sectionEdit = null)
    {
        var outlineJobs = jobs.Where(item => !item.IsDeleted && item.Operation is
            GenerationJobOperation.GenerateOutline or GenerationJobOperation.RegenerateOutline).ToArray();
        var active = outlineJobs.Where(item => item.Status is GenerationJobStatus.Pending or GenerationJobStatus.Processing)
            .OrderByDescending(item => item.Id).FirstOrDefault();
        var latest = outlineJobs.OrderByDescending(item => item.Id).FirstOrDefault();
        var handedOff = current?.OutlineApprovedAt.HasValue == true || current?.Content is not null ||
            story.Status is not (StoryStatus.Draft or StoryStatus.OutlineReview);
        // A failed earlier attempt is history once retry is queued or the outline was handed off.
        var lastErrorCode = !handedOff && active is null && latest?.Status == GenerationJobStatus.Failed
            ? latest.ErrorCode : null;

        return new OutlineProgressDto
        {
            StoryId = story.Id,
            ChildProfileId = story.ChildProfileId,
            FamilyChildProfileIds = ParentStoryContext.IsFamilyAiStory(story) ? ParentStoryContext.FamilyAudienceChildIds(story) : null,
            StoryStatus = ToSnake(story.Status.ToString()),
            CurrentVersion = current is null ? null : ToDto(current),
            CheckedParts = current is null || storyElements?.NeedsOutlineRefresh == true ? null
                : CheckedPartsOf(outlineJobs.FirstOrDefault(item => item.StoryVersionId == current.Id)),
            ActiveOperation = active is null ? null : ToSnake(active.Operation.ToString()),
            ActiveJobStatus = active is null ? null : ToSnake(active.Status.ToString()),
            LastErrorCode = lastErrorCode,
            LastErrorSource = GenerationFailure.ApiSource(lastErrorCode, latest?.FailureSource),
            Regeneration = regeneration is null ? null : RegenerationCounterDto.From(regeneration),
            SectionEdit = sectionEdit is null ? null : RegenerationCounterDto.From(sectionEdit),
            StoryElements = storyElements
        };
    }

    /// <summary>Câu lỗi AI API trả về có thể trích truyện hoặc lời dặn của người dùng nên không ghi vào log, chỉ ghi loại lỗi và mã.</summary>
    private static string DescribeForLog(Exception exception)
    {
        var chain = new List<Exception>();
        for (var current = exception; current is not null; current = current.InnerException) chain.Add(current);
        return !chain.OfType<AIServiceRequestException>().Any() ? exception.ToString() : string.Join(" <- ", chain.Select(item =>
            item is AIServiceRequestException ai ? $"{item.GetType().Name} {ai.StatusCode} {ai.ErrorCode}" : item.GetType().Name)) +
            Environment.NewLine + exception.StackTrace;
    }

    private static string PublicErrorCode(Exception exception) => exception.Message switch
    {
        "STALE_BASE_VERSION" => "STALE_BASE_VERSION",
        "INVALID_PHASE1_HANDOFF" => "INVALID_PHASE1_HANDOFF",
        "ACCEPTED_INPUT_MISSING" => "ACCEPTED_INPUT_MISSING",
        "CONTEXT_SNAPSHOT_MISSING" => "CONTEXT_SNAPSHOT_MISSING",
        "STORY_STATE_CHANGED" => "STORY_STATE_CHANGED",
        "OUTLINE_BLOCKED_CONTENT" => "OUTLINE_BLOCKED_CONTENT",
        "OUTLINE_RESTRICTED_CONTENT" => "OUTLINE_RESTRICTED_CONTENT",
        "OUTLINE_SCHEMA_INVALID" => "OUTLINE_SCHEMA_INVALID",
        "MODERATION_HARD_BLOCK" => "MODERATION_HARD_BLOCK",
        "OUTLINE_GRAY_ZONE_UNRESOLVED" => "OUTLINE_GRAY_ZONE_UNRESOLVED",
        "MODERATION_NOT_CONFIGURED" => "MODERATION_NOT_CONFIGURED",
        "MODERATION_PROVIDER_NOT_REGISTERED" => "MODERATION_PROVIDER_NOT_REGISTERED",
        "MODERATION_RESPONSE_INVALID" => "MODERATION_RESPONSE_INVALID",
        "OUTLINE_CONTAINS_PII" => "OUTLINE_CONTAINS_PII",
        "OUTLINE_PROMPT_LEAKAGE" => "OUTLINE_PROMPT_LEAKAGE",
        _ when exception is AppException && exception.Message.StartsWith("GRAY_ZONE_", StringComparison.Ordinal) => exception.Message,
        _ when exception is AIServiceRequestException aiServiceException => aiServiceException.ErrorCode,
        _ => "OUTLINE_GENERATION_FAILED"
    };

    private static void RotateToken(StoryGenerationJob job) => job.ConcurrencyToken = Guid.NewGuid().ToString("N");

    internal static IReadOnlyList<string> PolicyTerms(
        IReadOnlyList<string>? terms,
        IReadOnlyList<string> fallbackCodes) => terms is { Count: > 0 } ? terms : fallbackCodes;

    private static string ToSnake(string value) => string.Concat(value.Select((character, index) =>
        char.IsUpper(character) && index > 0 ? $"_{char.ToLowerInvariant(character)}" : char.ToLowerInvariant(character).ToString()));

    private async Task<T> InAccountAndStoryTransactionAsync<T>(
        int accountUserId,
        int storyId,
        Func<Task<T>> action,
        CancellationToken cancellationToken)
    {
        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireAccountAiActivityLockAsync(accountUserId, cancellationToken);
            await _unitOfWork.AcquireTransactionLockAsync(storyId, cancellationToken);
            var result = await action();
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
            return result;
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(cancellationToken);
            throw;
        }
    }

    private async Task<T> InStoryTransactionAsync<T>(
        int storyId,
        Func<Task<T>> action,
        CancellationToken cancellationToken)
    {
        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync(storyId, cancellationToken);
            var result = await action();
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
            return result;
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(cancellationToken);
            throw;
        }
    }

    private static void ValidateObject(object value)
    {
        var results = new List<ValidationResult>();
        if (!Validator.TryValidateObject(value, new ValidationContext(value), results, true))
        {
            throw new BadRequestException(string.Join(" ", results.Select(item => item.ErrorMessage)));
        }
    }
}
