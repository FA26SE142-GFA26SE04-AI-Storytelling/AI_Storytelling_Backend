using System.Text.Json;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.StoryReview.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ParentAuthoring;

public sealed partial class ParentStoryPackageService
{
    public Task<ParentPackageDto> ConfirmAsync(int actor, int storyId, int id, ParentPackageConfirmRequest request, CancellationToken ct) =>
        Command(actor, storyId, "parent-package-confirm", request, async _ =>
        {
            var p = await Package(actor, storyId, id, ct); Expect(p, request); Writable(p);
            var check = Check(p);
            if (p.Status != "Review" || !IsPackageCheckEligible(p, check) || await ActivePackageJob(p.Id, ct)) throw new ConflictException("PACKAGE_NOT_READY");
            await EnsureNoPackageModerationHoldAsync(p.Id, ct);
            var (_, version, _) = await ParentPackageContext.ValidateAsync(uow, guard, p, ct);
            await GrayZoneGate.EnsureCanContinueAsync(uow, await Owner(actor, storyId, ct), version, ct);
            if (RequiresAcknowledgement(check))
            {
                if (!request.AcknowledgeAssessmentWarnings) throw new ConflictException("PACKAGE_ASSESSMENT_ACKNOWLEDGEMENT_REQUIRED");
                var acknowledgement = new ParentPackageAssessmentAcknowledgement(
                    p.Id, p.Revision, actor, DateTime.UtcNow, p.SourceFingerprint, p.ContextFingerprint, check!.Warnings);
                p.CheckResultJson = JsonSerializer.Serialize(check with { Acknowledgement = acknowledgement }, Json);
            }
            var manifest = await BuildManifestAsync(p, ct);
            // Phụ huynh không còn bước soạn hội thoại: có gói đã xác nhận từ trước thì ghi lại đúng bản đó, chưa có cũng không chặn giao truyện.
            if (Components(p).Conversation)
                manifest = manifest with { StorytellingRevision = await ApprovedStorytellingRevisionAsync(p, ct) };
            p.ManifestJson = JsonSerializer.Serialize(manifest, Json);
            await ParentStoryPackageReader.ValidateManifestAsync(uow, p, ct);
            p.Status = "Confirmed";
            p.ConfirmedAt = DateTime.UtcNow; p.ConfirmedByUserId = actor; Rotate(p);
            uow.Repository<ParentStoryPackage>().Update(p);
            await LearningArtifactDetails.ApproveHintsAsync(uow, p.StoryVersionId, p.Id, ct);
            await uow.SaveChangesAsync(ct);
            await _aiActivity.ReconcileStoryAiActivityAsync(actor, storyId, ct);
            return Dto(p);
        }, ct, id);

    public Task<ParentFamilyConfirmationDto[]> DeliverAsync(int actor, int storyId, ParentPackageBatchGrantRequest request, CancellationToken ct) =>
        Command(actor, storyId, "parent-package-deliver", request, async story =>
        {
            if (request.Packages.Length is < 1 or > 100 || request.Packages.Select(x => x.PackageId).Distinct().Count() != request.Packages.Length)
                throw new BadRequestException("PACKAGE_RECIPIENTS_INVALID");
            var packages = new List<ParentStoryPackage>(); var errors = new List<string>();
            foreach (var target in request.Packages)
            {
                var p = await Package(actor, storyId, target.PackageId, ct);
                if (p.ConcurrencyToken != target.PackageToken || p.Status != "Confirmed")
                    errors.Add($"child:{p.ChildProfileId}:PACKAGE_NOT_CONFIRMED");
                else
                {
                    try
                    {
                        await ParentPackageContext.ValidateAsync(uow, guard, p, ct);
                        await EnsureNoPackageModerationHoldAsync(p.Id, ct);
                        var check = Check(p);
                        if (!IsPackageCheckEligible(p, check)) throw new ConflictException("PACKAGE_NOT_READY");
                        ValidateDeliveryAcknowledgement(actor, p, check);
                        await ParentStoryPackageReader.ValidateManifestAsync(uow, p, ct);
                        var version = await uow.Repository<StoryVersion>().GetByIdAsync(p.StoryVersionId, ct) ?? throw new ConflictException("PARENT_PACKAGE_SOURCE_CHANGED");
                        await GrayZoneGate.EnsureCanContinueAsync(uow, story, version, ct);
                        if (await uow.Repository<ParentStoryOperation>().ExistsAsync(x => x.StoryId == storyId && x.ChildProfileId == p.ChildProfileId &&
                            x.Kind == "FamilyConfirmation" && !x.IsDeleted && x.RevokedAt == null, ct)) throw new ConflictException("CHILD_ALREADY_HAS_GRANT");
                    }
                    catch (AppException ex) { errors.Add($"child:{p.ChildProfileId}:{ex.Message}"); }
                }
                packages.Add(p);
            }
            if (packages.Select(x => x.ChildProfileId).Distinct().Count() != packages.Count) errors.Add("DUPLICATE_CHILD_RECIPIENT");
            if (packages.Select(x => x.StoryVersionId).Distinct().Count() != 1) errors.Add("PACKAGE_VERSIONS_DIFFER");
            if (errors.Count > 0) throw new ConflictException("PARENT_BATCH_NOT_READY: " + string.Join("; ", errors));
            var result = new List<ParentFamilyConfirmationDto>();
            foreach (var p in packages)
            {
                var preparation = new ParentStoryOperation { StoryId = storyId, StoryVersionId = p.StoryVersionId, ChildProfileId = p.ChildProfileId,
                    ParentStoryPackageId = p.Id, ActorUserId = actor, Kind = "Preparation", ContextFingerprint = p.ContextFingerprint,
                    OperationId = ParentPackageContext.Hash(new { request.OperationId, p.Id, kind = "prepare" }), RequestHash = p.SourceFingerprint };
                await uow.Repository<ParentStoryOperation>().AddAsync(preparation, ct); await uow.SaveChangesAsync(ct);
                var version = (await uow.Repository<StoryVersion>().GetByIdAsync(p.StoryVersionId, ct))!;
                preparation.ResultJson = JsonSerializer.Serialize(await ParentStoryPackageReader.PreparationAsync(uow, p, preparation.Id, version, ct), Json);
                uow.Repository<ParentStoryOperation>().Update(preparation);
                var grant = new ParentStoryOperation { StoryId = storyId, StoryVersionId = p.StoryVersionId, ChildProfileId = p.ChildProfileId,
                    ParentStoryPackageId = p.Id, ActorUserId = actor, Kind = "FamilyConfirmation", ContextFingerprint = p.ContextFingerprint,
                    OperationId = ParentPackageContext.Hash(new { request.OperationId, p.Id, kind = "grant" }), RequestHash = p.SourceFingerprint };
                await uow.Repository<ParentStoryOperation>().AddAsync(grant, ct); await uow.SaveChangesAsync(ct);
                var dto = new ParentFamilyConfirmationDto(grant.Id, storyId, p.StoryVersionId, p.ChildProfileId, preparation.Id, DateTime.UtcNow)
                    { ParentStoryPackageId = p.Id };
                grant.ResultJson = JsonSerializer.Serialize(dto, Json); uow.Repository<ParentStoryOperation>().Update(grant); result.Add(dto);
            }
            return result.ToArray();
        }, ct);

    public async Task<ParentPackagePreviewDto> PreviewAsync(int actor, int storyId, int id, CancellationToken ct)
    {
        var p = await Package(actor, storyId, id, ct);
        var (_, version, _) = await ParentPackageContext.ValidateAsync(uow, guard, p, ct);
        try
        {
            return await DetailedPreviewAsync(actor, storyId, id, p, version, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !ct.IsCancellationRequested)
        {
            // Scene/media metadata is optional for viewing. Keep confirmed story and assets accessible if enrichment fails.
            _logger.LogWarning(ex, "Parent package preview metadata failed for Story={StoryId} Package={PackageId}", storyId, id);
            return await BasicPreviewAsync(actor, storyId, id, p, version, ct);
        }
    }

    private async Task<ParentPackagePreviewDto> DetailedPreviewAsync(int actor, int storyId, int id,
        ParentStoryPackage p, StoryVersion version, CancellationToken ct)
    {
        // Preview is also available while media is running or failed. Only validated, stored assets can be fetched.
        var completedManifest = p.ManifestJson == "{}" ? null : JsonSerializer.Deserialize<ParentPackageManifest>(p.ManifestJson, Json);
        var ownAssets = await uow.Repository<MediaAsset>().FindAsync(x => x.ParentStoryPackageId == p.Id && x.IsCurrent && !x.IsDeleted,
            cancellationToken: ct);
        // List rather than arrays: EF Core 8 cannot evaluate array.Contains in a query on .NET 10.
        var selectedIds = completedManifest?.MediaAssetIds?.ToList() ?? [];
        var selectedAssets = selectedIds.Count == 0 ? [] : await uow.Repository<MediaAsset>().FindAsync(x => selectedIds.Contains(x.Id) && !x.IsDeleted,
            cancellationToken: ct);
        var assets = completedManifest is null ? ownAssets : selectedAssets;
        var ready = assets.Where(x => IsUsableMedia(x.Status, x.ValidationStatus, x.Url)).ToArray();
        var manifest = completedManifest ?? ParentPackageManifest.Empty with { MediaAssetIds = ready.Select(x => x.Id).ToArray() };
        var words = await uow.Repository<StoryVocabulary>().FindAsync(x => x.ParentStoryPackageId == p.Id && !x.IsDeleted, cancellationToken: ct);
        var quiz = await uow.Repository<QuizItem>().FindAsync(x => x.ParentStoryPackageId == p.Id && !x.IsDeleted, cancellationToken: ct);
        var listening = await uow.Repository<ListeningInteraction>().FindAsync(x => x.ParentStoryPackageId == p.Id && !x.IsDeleted, cancellationToken: ct);
        var listeningIds = listening.Select(x => x.Id).ToList();
        var options = await uow.Repository<ListeningInteractionOption>().FindAsync(x => listeningIds.Contains(x.ListeningInteractionId) && !x.IsDeleted, cancellationToken: ct);
        var scenes = await uow.Repository<StoryScene>().FindAsync(x => x.StoryVersionId == p.StoryVersionId && !x.IsDeleted, cancellationToken: ct);
        var sceneIds = scenes.Select(x => x.Id).ToList();
        var beats = await uow.Repository<IllustrationBeat>().FindAsync(x => sceneIds.Contains(x.StorySceneId) && !x.IsDeleted, cancellationToken: ct);
        var segments = await uow.Repository<StorySegment>().FindAsync(x => sceneIds.Contains(x.StorySceneId) && !x.IsDeleted, cancellationToken: ct);
        var sceneById = scenes.ToDictionary(x => x.Id);
        var beatById = beats.ToDictionary(x => x.Id);
        var segmentById = segments.ToDictionary(x => x.Id);
        // Parent preview includes answers; child APIs use separate projections that hide them.
        var wordView = words.Select(x => new { x.Id, x.Term, x.Definition, x.SourceQuote, x.SourceStart, x.SourceEnd, x.Example }).ToArray();
        var quizView = quiz.Select(x => new { x.Id, Type = x.Type.ToString(), x.Question, x.CorrectAnswer, x.Choices, x.Explanation, x.Hint,
            x.LearningGoal, x.SourceQuote, x.SourceStart, x.SourceEnd }).ToArray();
        var listeningView = listening.Select(x => new { x.Id, Type = x.Type.ToString(), x.AnchorOffset, x.StorySceneId, x.Prompt,
            x.SourceQuote, x.SourceStart, x.SourceEnd, x.CharacterName, x.HiddenWord, x.Hint, x.RevealOffset, x.Explanation,
            x.MatchFeedback, x.NoMatchFeedback, x.WaitFeedback, Options = options.Where(o => o.ListeningInteractionId == x.Id)
                .OrderBy(o => o.SortOrder).Select(o => new { o.Id, o.SortOrder, o.Text, o.Feedback, o.IsMatch, o.CorrectOrder, o.ImageDescription }).ToArray() }).ToArray();
        // URLs are issued through the separately authorized asset endpoint; stored paths never leave this boundary.
        var mediaView = assets.Select(asset =>
        {
            var isReady = ready.Any(x => x.Id == asset.Id);
            var scene = asset.StorySceneId is int sceneId && sceneById.TryGetValue(sceneId, out var found) ? found : null;
            var beat = asset.IllustrationBeatId is int beatId && beatById.TryGetValue(beatId, out var visual) ? visual : null;
            var segment = asset.StorySegmentId is int segmentId && segmentById.TryGetValue(segmentId, out var spoken) ? spoken : null;
            var excerpt = beat is not null && scene is not null && beat.StartOffset >= 0 && beat.EndOffset <= scene.SceneText.Length && beat.EndOffset > beat.StartOffset
                ? scene.SceneText[beat.StartOffset..beat.EndOffset] : segment?.TextContent;
            return new ParentPackagePreviewMediaDto(asset.Id, asset.Type.ToString(), isReady ? "Ready" : asset.Status.ToString(),
                scene?.SceneIndex, beat?.BeatOrder ?? segment?.SegmentOrder, excerpt,
                isReady ? $"/api/v1/parent/stories/{storyId}/packages/{id}/assets/{asset.Id}" : null,
                asset.StoryVocabularyId, asset.ListeningInteractionId, asset.ListeningInteractionOptionId, asset.AudioPartKey);
        }).OrderBy(x => x.SceneIndex ?? int.MaxValue).ThenBy(x => x.Order ?? int.MaxValue).ThenBy(x => x.AssetId).ToArray();
        return new(await GetAsync(actor, storyId, id, ct), version.Title, version.Content!, manifest, wordView, quizView, listeningView, mediaView)
        {
            Scenes = scenes.OrderBy(x => x.SceneIndex).Select(x => new ParentPackagePreviewSceneDto(x.SceneIndex, x.SceneText)).ToArray()
        };
    }

    private async Task<ParentPackagePreviewDto> BasicPreviewAsync(int actor, int storyId, int id,
        ParentStoryPackage p, StoryVersion version, CancellationToken ct)
    {
        var manifest = p.ManifestJson == "{}" ? ParentPackageManifest.Empty :
            JsonSerializer.Deserialize<ParentPackageManifest>(p.ManifestJson, Json) ?? ParentPackageManifest.Empty;
        var words = await uow.Repository<StoryVocabulary>().FindAsync(x => x.ParentStoryPackageId == p.Id && !x.IsDeleted, cancellationToken: ct);
        var quiz = await uow.Repository<QuizItem>().FindAsync(x => x.ParentStoryPackageId == p.Id && !x.IsDeleted, cancellationToken: ct);
        var listening = await uow.Repository<ListeningInteraction>().FindAsync(x => x.ParentStoryPackageId == p.Id && !x.IsDeleted, cancellationToken: ct);
        var listeningIds = listening.Select(x => x.Id).ToList();
        var options = await uow.Repository<ListeningInteractionOption>().FindAsync(x => listeningIds.Contains(x.ListeningInteractionId) && !x.IsDeleted, cancellationToken: ct);
        var wordView = words.Select(x => new { x.Id, x.Term, x.Definition, x.SourceQuote, x.SourceStart, x.SourceEnd, x.Example }).ToArray();
        var quizView = quiz.Select(x => new { x.Id, Type = x.Type.ToString(), x.Question, x.CorrectAnswer, x.Choices, x.Explanation, x.Hint,
            x.LearningGoal, x.SourceQuote, x.SourceStart, x.SourceEnd }).ToArray();
        var listeningView = listening.Select(x => new { x.Id, Type = x.Type.ToString(), x.AnchorOffset, x.StorySceneId, x.Prompt,
            x.SourceQuote, x.SourceStart, x.SourceEnd, x.CharacterName, x.HiddenWord, x.Hint, x.RevealOffset, x.Explanation,
            x.MatchFeedback, x.NoMatchFeedback, x.WaitFeedback, Options = options.Where(o => o.ListeningInteractionId == x.Id)
                .OrderBy(o => o.SortOrder).Select(o => new { o.Id, o.SortOrder, o.Text, o.Feedback, o.IsMatch, o.CorrectOrder, o.ImageDescription }).ToArray() }).ToArray();
        var media = new List<ParentPackagePreviewMediaDto>();
        foreach (var assetId in manifest.MediaAssetIds ?? [])
        {
            var asset = await uow.Repository<MediaAsset>().GetByIdAsync(assetId, ct);
            media.Add(new ParentPackagePreviewMediaDto(assetId, asset?.Type.ToString() ?? "Unknown", "Ready", null,
                null, null, $"/api/v1/parent/stories/{storyId}/packages/{id}/assets/{assetId}",
                asset?.StoryVocabularyId, asset?.ListeningInteractionId, asset?.ListeningInteractionOptionId, asset?.AudioPartKey));
        }
        return new(await GetAsync(actor, storyId, id, ct), version.Title, version.Content!, manifest, wordView, quizView, listeningView, media.ToArray());
    }

    private async Task<ParentPackageManifest> BuildManifestAsync(ParentStoryPackage p, CancellationToken ct)
    {
        var c = Components(p);
        var roots = await uow.Repository<StoryGenerationJob>().FindAsync(x => x.ParentStoryPackageId == p.Id && x.ParentJobId == null, cancellationToken: ct);
        var needsGeneration = c.Vocabulary || c.Quiz || c.Listening || c.Images || c.Narration;
        if (needsGeneration && !roots.Any(x => x.Operation == GenerationJobOperation.BuildParentPackage && x.Status == GenerationJobStatus.Completed))
            throw new ConflictException("PACKAGE_LEARNING_INCOMPLETE");
        if ((c.Images || c.Narration || c.Listening) && !roots.Any(x => x.Operation == GenerationJobOperation.GenerateMediaPackage && x.Status == GenerationJobStatus.Completed))
            throw new ConflictException("MEDIA_PACKAGE_INCOMPLETE");
        var words = await uow.Repository<StoryVocabulary>().FindAsync(x => x.ParentStoryPackageId == p.Id && !x.IsDeleted, cancellationToken: ct);
        var quiz = await uow.Repository<QuizItem>().FindAsync(x => x.ParentStoryPackageId == p.Id && !x.IsDeleted, cancellationToken: ct);
        var listening = await uow.Repository<ListeningInteraction>().FindAsync(x => x.ParentStoryPackageId == p.Id && !x.IsDeleted, cancellationToken: ct);
        var scenes = await uow.Repository<StoryScene>().FindAsync(x => x.StoryVersionId == p.StoryVersionId && !x.IsDeleted, cancellationToken: ct);
        var sceneIds = scenes.Select(x => x.Id).ToList();
        var segments = await uow.Repository<StorySegment>().FindAsync(x => sceneIds.Contains(x.StorySceneId) && !x.IsDeleted, cancellationToken: ct);
        var media = p.ManifestJson == "{}" ? ParentPackageManifest.Empty : JsonSerializer.Deserialize<ParentPackageManifest>(p.ManifestJson, Json)!;
        return new(c.Vocabulary ? words.Select(x => x.Id).ToArray() : [], c.Quiz ? quiz.Select(x => x.Id).ToArray() : [], c.Listening ? listening.Select(x => x.Id).ToArray() : [],
            sceneIds.ToArray(), segments.Select(x => x.Id).ToArray(), media.MediaAssetIds);
    }

    private static void ValidateDeliveryAcknowledgement(int actor, ParentStoryPackage p, ParentPackageCheck? check)
    {
        if (check is null) throw new ConflictException("PACKAGE_NOT_READY");
        if (!RequiresAcknowledgement(check)) return;
        var ack = check.Acknowledgement;
        if (ack is null || ack.PackageId != p.Id || ack.PackageRevision != p.Revision ||
            ack.AcknowledgedByUserId != actor || ack.AcknowledgedByUserId != p.ConfirmedByUserId ||
            ack.AcknowledgedAtUtc == default ||
            ack.SourceFingerprint != p.SourceFingerprint ||
            ack.ContextFingerprint != p.ContextFingerprint ||
            !WarningsMatch(check.Warnings, ack.Warnings))
            throw new ConflictException("PACKAGE_ASSESSMENT_ACKNOWLEDGEMENT_REQUIRED");
    }

    private static bool WarningsMatch(ParentPackageAssessmentWarning[] expected, ParentPackageAssessmentWarning[]? actual)
    {
        if (actual is null || expected.Length != actual.Length) return false;
        for (var i = 0; i < expected.Length; i++)
        {
            var e = expected[i];
            var a = actual[i];
            if (e.Source != a.Source || e.Code != a.Code || e.Reason != a.Reason ||
                e.OccurredAtUtc != a.OccurredAtUtc ||
                !(e.Evidence ?? []).SequenceEqual(a.Evidence ?? []))
                return false;
        }
        return true;
    }
}
