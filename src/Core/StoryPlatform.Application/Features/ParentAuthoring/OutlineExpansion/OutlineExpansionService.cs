using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Time;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.CreatorAssistance;
using StoryPlatform.Application.Features.CreatorAssistance.Services;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Contracts.AI.CreatorAssistance;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.OutlineExpansion;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ParentAuthoring.OutlineExpansion;

public sealed class OutlineExpansionService(IUnitOfWork uow, IOutlineExpansionAiClient ai,
    CreatorAssistanceOptions options, TimeProvider clock, IChildProfileAccessGuard guard,
    AssistanceCancellationRegistry cancellations, IAccountAiActivityService aiActivity,
    IPlanBenefitService planBenefits, IPlanUsageService planUsage) : IOutlineExpansionService
{
    private readonly ParentAssistanceAccessPolicy _access = new(uow, guard);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);
    private static T Read<T>(string value) => JsonSerializer.Deserialize<T>(value, Json) ?? throw new JsonException();
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static AssistanceException Fail(string code, int status = 409) => new(code, status);
    private static void Key(string? key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 100) throw Fail("INVALID_OPERATION_ID", 400);
    }

    private async Task<T> Locked<T>(int user, int storyId, Func<Story, Task<T>> action, CancellationToken ct, bool completing = false)
    {
        if (user <= 0 || storyId <= 0) throw Fail("INVALID_ID", 400);
        await uow.BeginTransactionAsync(ct);
        try
        {
            await uow.AcquireAccountAiActivityLockAsync(user, ct);
            await uow.AcquireTransactionLockAsync(-user, ct);
            await uow.AcquireTransactionLockAsync(storyId, ct);
            if (!completing && !await uow.Repository<UserAccount>().ExistsAsync(x => x.Id == user && !x.IsDeleted &&
                x.Status == AccountStatus.Active && (!x.LockedUntil.HasValue || x.LockedUntil <= Now), ct))
                throw new ForbiddenException();
            var story = await uow.Repository<Story>().FirstOrDefaultAsync(x => x.Id == storyId && !x.IsDeleted &&
                x.Scope == StoryScope.Parent && x.AuthorUserId == user, cancellationToken: ct)
                ?? throw new NotFoundException("Story", storyId);
            if (!completing) await _access.AuthorizeAsync(user, story, ct);
            var result = await action(story);
            await uow.CommitTransactionAsync(ct);
            return result;
        }
        catch { await uow.RollbackTransactionAsync(CancellationToken.None); throw; }
    }

    private async Task<ParentOutlineExpansion> Row(int user, int story, int expansionId, CancellationToken ct) =>
        await uow.Repository<ParentOutlineExpansion>().FirstOrDefaultAsync(x => x.Id == expansionId &&
            x.OwnerUserId == user && x.StoryId == story && !x.IsDeleted, cancellationToken: ct)
        ?? throw new NotFoundException("OutlineExpansion", expansionId);

    private OutlineExpansionDto Detail(ParentOutlineExpansion row) => new(row.Id, row.SectionKey, row.Status,
        row.TaskRevision, row.Status == "Running", row.ResultJson is null ? null : Read<OutlineExpansionAiResult>(row.ResultJson),
        row.ErrorCode, row.Status == "Running" ? $"/api/v1/parent/stories/{row.StoryId}/outline-expansions/{row.Id}" : null);

    private async Task Recover(ParentOutlineExpansion row, CancellationToken ct)
    {
        if (row.Status != "Running" || row.LeaseExpiresAt > Now) return;
        row.Status = "Failed"; row.ErrorCode = "AI_OPERATION_INTERRUPTED";
        row.ActiveOperationId = null; row.LeaseExpiresAt = null; row.TaskRevision++;
        uow.Repository<ParentOutlineExpansion>().Update(row);
        await uow.SaveChangesAsync(ct);
        await aiActivity.ReconcileStoryAiActivityAsync(row.OwnerUserId, row.StoryId, ct);
    }

    private async Task<bool> SourceStale(ParentOutlineExpansion row, Story story, CancellationToken ct)
    {
        if (row.SourceRevisionToken != story.AuthoringRevisionToken) return true;
        if (story.Source != StorySource.Ai) return false;
        var current = await uow.Repository<StoryVersion>().FirstOrDefaultAsync(x => x.StoryId == story.Id &&
            x.IsCurrent && !x.IsDeleted, cancellationToken: ct);
        return current?.Id != row.SourceVersionId;
    }

    public Task<OutlineExpansionDto> CreateAsync(int userId, int storyId, CreateOutlineExpansionRequest request, CancellationToken ct = default) =>
        Locked(userId, storyId, async story =>
        {
            Key(request.OperationId);
            var requestHash = Hash(Serialize(request));
            var prior = await uow.Repository<ParentOutlineExpansion>().FirstOrDefaultAsync(x => x.StoryId == storyId &&
                x.OwnerUserId == userId && x.CreateOperationId == request.OperationId, cancellationToken: ct);
            if (prior is not null)
            {
                if (prior.CreateRequestHash != requestHash) throw Fail("OPERATION_PAYLOAD_CONFLICT");
                return prior.CreateResponseJson is null ? Detail(prior) : Read<OutlineExpansionDto>(prior.CreateResponseJson);
            }
            await _access.EnsureWritableAsync(story, ct);
            var serverContext = await _access.CaptureContextAsync(story, ct, request.TargetChildProfileId);
            var current = await uow.Repository<StoryVersion>().FirstOrDefaultAsync(x => x.StoryId == storyId &&
                x.IsCurrent && !x.IsDeleted, cancellationToken: ct);
            if (request.RevisionToken != story.AuthoringRevisionToken || request.BaseVersionId != current?.Id)
                throw Fail("STORY_REVISION_CONFLICT");
            if (request.Outline?.Sections is null) throw Fail("OUTLINE_INVALID", 400);
            var matching = request.Outline.Sections.Where(x => x?.SupportGroup == request.SectionKey).Take(2).ToArray();
            if (matching.Length > 1) throw Fail("OUTLINE_INVALID", 400);
            var rawSection = matching.SingleOrDefault();
            if (rawSection is null) throw Fail("OUTLINE_SECTION_NOT_FOUND", 404);
            if (rawSection.Lines is null || rawSection.Lines.All(x => x is null || string.IsNullOrWhiteSpace(x.Value)))
                throw Fail("OUTLINE_SECTION_EMPTY", 400);
            OutlineInput outline;
            try { outline = OutlineExpansionValidation.Outline(request.Outline); }
            catch (ArgumentException) { throw Fail("OUTLINE_INVALID", 400); }
            if (request.EditorSnapshot is null || request.EditorSnapshot.Title is null || request.EditorSnapshot.Content is null ||
                request.EditorSnapshot.Title.Length + request.EditorSnapshot.Content.Length > options.MaximumSnapshotCharacters ||
                request.CursorIndex < 0 || request.CursorIndex > request.EditorSnapshot.Content.Length ||
                request.Goal?.Length > 2000)
                throw Fail("CONTEXT_LIMIT_EXCEEDED", 400);
            try { AssistanceValidation.ValidateConstraints(request.Constraints ?? new([], [])); }
            catch (ArgumentException) { throw Fail("INVALID_CONTEXT", 400); }
            var since = Now.AddMinutes(-1);
            if (await uow.Repository<ParentOutlineExpansion>().CountAsync(x => x.OwnerUserId == userId &&
                x.CreatedAt >= since, ct) >= options.MaximumRequestsPerMinute)
                throw Fail("ASSISTANCE_RATE_LIMIT", 429);
            var outlineJson = Serialize(outline);
            var outlineHash = Hash(outlineJson);
            var dayStart = VietnamTime.StartOfDayUtc(Now);
            if (!await uow.Repository<ParentOutlineExpansion>().ExistsAsync(x => x.StoryId == storyId &&
                x.OwnerUserId == userId && x.OutlineHash == outlineHash && x.CreatedAt >= dayStart, ct) &&
                await planUsage.CountWritingAssistsTodayAsync(userId, Now, ct) >=
                (await planBenefits.GetForUserAsync(userId, ct)).WritingAssistPerDay)
                throw Fail("ASSISTANCE_DAILY_LIMIT", 429);
            var row = new ParentOutlineExpansion
            {
                StoryId = storyId, OwnerUserId = userId, CreateOperationId = request.OperationId,
                CreateRequestHash = requestHash, SectionKey = request.SectionKey, OutlineJson = outlineJson,
                OutlineHash = outlineHash, SourceVersionId = request.BaseVersionId,
                SourceRevisionToken = request.RevisionToken, SnapshotHash = Hash(Serialize(request.EditorSnapshot)),
                AudienceRevision = story.AudienceRevision, Language = story.Language,
                AgeBand = _access.AgeBandForContext(story, serverContext), Purpose = story.WritingPurpose ?? "free",
                ContextJson = Serialize(new StoredContext(request, serverContext))
            };
            await uow.Repository<ParentOutlineExpansion>().AddAsync(row, ct);
            await uow.SaveChangesAsync(ct);
            var dto = Detail(row);
            row.CreateResponseJson = Serialize(dto);
            uow.Repository<ParentOutlineExpansion>().Update(row);
            return dto;
        }, ct);

    public Task<OutlineExpansionDto> GetAsync(int userId, int storyId, int expansionId, CancellationToken ct = default) =>
        Locked(userId, storyId, async _ =>
        {
            var row = await Row(userId, storyId, expansionId, ct);
            await Recover(row, ct);
            return Detail(row);
        }, ct);

    public async Task<OutlineExpansionDto> DraftAsync(int userId, int storyId, int expansionId, OutlineExpansionCommand request, CancellationToken ct = default)
    {
        OutlineExpansionAiRequest? input = null;
        var started = await Locked(userId, storyId, async story =>
        {
            Key(request.OperationId);
            var row = await Row(userId, storyId, expansionId, ct);
            await Recover(row, ct);
            if ((row.ActiveOperationId == request.OperationId && row.Status == "Running") ||
                (row.LastOperationId == request.OperationId && row.Status == "Ready")) return Detail(row);
            if (row.LastOperationId == request.OperationId && row.Status == "Failed")
                throw Fail(row.ErrorCode ?? "AI_OPERATION_INTERRUPTED", row.ErrorCode == "AI_TIMEOUT" ? 504 : 502);
            if (request.ExpectedTaskRevision != row.TaskRevision) throw Fail("TASK_REVISION_CONFLICT");
            if (row.Status == "Closed") throw Fail("TASK_CLOSED");
            if (row.Status == "Running") throw Fail("TASK_BUSY");
            if (row.Status == "Ready") throw Fail("INVALID_TASK_STATE");
            await _access.EnsureWritableAsync(story, ct);
            await _access.ValidateContextAsync(story, AssistanceContextStorage.ServerContext(row.ContextJson), ct);
            if (await SourceStale(row, story, ct) || row.AudienceRevision != story.AudienceRevision)
                throw Fail("EDITOR_CONTEXT_STALE");
            var stored = Read<StoredContext>(row.ContextJson);
            var dayStart = VietnamTime.StartOfDayUtc(Now);
            var attempts = await uow.Repository<ParentOutlineExpansion>().FindAsync(x => x.StoryId == storyId &&
                x.OwnerUserId == userId && x.OutlineHash == row.OutlineHash && x.SectionKey == row.SectionKey &&
                x.LastDraftAt >= dayStart, cancellationToken: ct);
            if (attempts.Sum(x => x.DraftCount) >= 3) throw Fail("OUTLINE_SECTION_DRAFT_LIMIT", 429);
            var policy = AssistanceContextStorage.ChildPolicy(row.ContextJson);
            var remaining = (policy?.MaxStoryWords ?? int.MaxValue) - StoryWordCounter.Count(stored.Request.EditorSnapshot.Content);
            if (remaining <= 0) throw Fail("STORY_LENGTH_LIMIT_REACHED");
            var outline = Read<OutlineInput>(row.OutlineJson);
            input = new(row.Language, row.AgeBand, story.TargetAge, row.Purpose,
                stored.Request.EditorSnapshot, stored.Request.CursorIndex, outline, row.SectionKey,
                stored.Request.Goal, stored.Request.Constraints ?? new([], []), policy,
                options.MaximumSectionCharacters, remaining);
            await aiActivity.AdmitStoryAsync(userId, story, AiActivityMode.TaskOnly, ct);
            row.Status = "Running"; row.ErrorCode = null; row.ResultJson = null;
            row.DraftCount = row.LastDraftAt >= dayStart ? row.DraftCount + 1 : 1;
            row.LastDraftAt = Now;
            row.LastOperationId = request.OperationId;
            row.ActiveOperationId = request.OperationId; row.LeaseExpiresAt = Now.AddSeconds(options.LeaseSeconds);
            row.TaskRevision++;
            uow.Repository<ParentOutlineExpansion>().Update(row);
            return Detail(row);
        }, ct);
        if (input is null) return started;

        OutlineExpansionAiResult? output = null;
        string? error = null;
        var local = cancellations.Register(-expansionId, request.OperationId);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(options.TimeoutSeconds));
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, local.Token, deadline.Token);
            output = await ai.GenerateAsync(input, linked.Token).WaitAsync(linked.Token);
            var section = input.Outline.Sections.Single(x => x.SupportGroup == input.SectionKey);
            OutlineExpansionValidation.Result(output, section, options.MaximumSectionCharacters);
        }
        catch (OperationCanceledException)
        {
            error = deadline.IsCancellationRequested ? "AI_TIMEOUT" :
                ct.IsCancellationRequested || local.IsCancellationRequested ? "AI_OPERATION_CANCELLED" : "AI_SERVICE_UNAVAILABLE";
        }
        catch (Exception ex)
        {
            error = ex is AssistanceException a ? a.Code : ex is TimeoutException ? "AI_TIMEOUT" :
                ex is ArgumentException or JsonException ? "AI_OUTPUT_INVALID" : "AI_SERVICE_UNAVAILABLE";
        }
        finally { cancellations.Release(-expansionId, request.OperationId); }

        using var completion = new CancellationTokenSource(TimeSpan.FromSeconds(CreatorAssistanceOptions.CompletionTimeoutSeconds));
        var finished = await Locked(userId, storyId, async story =>
        {
            var row = await Row(userId, storyId, expansionId, completion.Token);
            if (row.Status != "Running" || row.ActiveOperationId != request.OperationId) return Detail(row);
            if (await SourceStale(row, story, completion.Token) || row.AudienceRevision != story.AudienceRevision)
                error = "EDITOR_CONTEXT_STALE";
            if (error is null)
            {
                try
                {
                    await _access.EnsureWritableAsync(story, completion.Token);
                    await _access.ValidateContextAsync(story, AssistanceContextStorage.ServerContext(row.ContextJson), completion.Token);
                }
                catch (Exception ex) when (ex is AssistanceException or ConflictException or ForbiddenException or NotFoundException)
                { error = "ASSISTANCE_CONTEXT_UNAVAILABLE"; }
            }
            row.Status = error is null ? "Ready" : "Failed";
            row.ErrorCode = error;
            row.ResultJson = error is null ? Serialize(output) : null;
            row.Provider = error is null ? output!.Provider : null;
            row.Model = error is null ? output!.Model : null;
            row.PromptVersion = error is null ? output!.PromptVersion : null;
            row.ActiveOperationId = null; row.LeaseExpiresAt = null; row.TaskRevision++;
            uow.Repository<ParentOutlineExpansion>().Update(row);
            await uow.SaveChangesAsync(completion.Token);
            await aiActivity.ReconcileStoryAiActivityAsync(userId, storyId, completion.Token);
            return Detail(row);
        }, completion.Token, completing: true);
        if (finished.Status == "Failed") throw Fail(finished.ErrorCode!, finished.ErrorCode switch
        {
            "AI_TIMEOUT" => 504,
            "AI_OPERATION_CANCELLED" or "EDITOR_CONTEXT_STALE" => 409,
            _ => 502
        });
        return finished;
    }

    public Task<OutlineExpansionDto> CancelAsync(int userId, int storyId, int expansionId, OutlineExpansionCommand request, CancellationToken ct = default) =>
        Locked(userId, storyId, async _ =>
        {
            Key(request.OperationId);
            var row = await Row(userId, storyId, expansionId, ct);
            await Recover(row, ct);
            if (row.Status != "Running") return Detail(row);
            if (request.ExpectedTaskRevision != row.TaskRevision) throw Fail("TASK_REVISION_CONFLICT");
            if (row.ActiveOperationId != request.OperationId) throw Fail("OPERATION_PAYLOAD_CONFLICT");
            var active = row.ActiveOperationId!;
            row.Status = "Open"; row.ErrorCode = "AI_OPERATION_CANCELLED";
            row.ActiveOperationId = null; row.LeaseExpiresAt = null; row.TaskRevision++;
            uow.Repository<ParentOutlineExpansion>().Update(row);
            await uow.SaveChangesAsync(ct);
            await aiActivity.ReconcileStoryAiActivityAsync(userId, storyId, ct);
            cancellations.Cancel(-expansionId, active);
            return Detail(row);
        }, ct);

    public Task<OutlineExpansionDto> CloseAsync(int userId, int storyId, int expansionId, OutlineExpansionCommand request, CancellationToken ct = default) =>
        Locked(userId, storyId, async _ =>
        {
            Key(request.OperationId);
            var row = await Row(userId, storyId, expansionId, ct);
            if (row.Status == "Closed") return Detail(row);
            if (request.ExpectedTaskRevision != row.TaskRevision) throw Fail("TASK_REVISION_CONFLICT");
            var active = row.ActiveOperationId;
            row.Status = "Closed"; row.ActiveOperationId = null; row.LeaseExpiresAt = null; row.TaskRevision++;
            uow.Repository<ParentOutlineExpansion>().Update(row);
            await uow.SaveChangesAsync(ct);
            await aiActivity.ReconcileStoryAiActivityAsync(userId, storyId, ct);
            if (active is not null) cancellations.Cancel(-expansionId, active);
            return Detail(row);
        }, ct);

    private sealed record StoredContext(CreateOutlineExpansionRequest Request, string? ServerContext);
}
