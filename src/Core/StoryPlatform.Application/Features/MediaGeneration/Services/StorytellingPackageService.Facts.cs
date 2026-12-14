using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Services;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

public sealed partial class StorytellingPackageService
{
    private static readonly TimeSpan FactAuthorBudget = TimeSpan.FromSeconds(45);

    public async Task<StorytellingPackageDto> SuggestFactsAsync(int userId, int storyId, CancellationToken ct = default)
    {
        var (story, version) = await LoadAuthorizedStoryAndVersionAsync(userId, storyId, forMutation: true, ct);
        await EnsureEditableStatusAsync(story, ct);
        await AdmitParentAiAsync(userId, story, ct);
        if (_factAuthor is null)
            throw new ConflictException("STORYTELLING_FACT_SUGGESTION_UNAVAILABLE");

        var scenes = (await _unitOfWork.Repository<StoryScene>().FindAsync(
                x => x.StoryVersionId == version.Id && !x.IsDeleted, cancellationToken: ct))
            .OrderBy(x => x.SceneIndex).ToArray();
        if (scenes.Length == 0 && IsFamilyStory(story) && _segments is not null)
            scenes = (await ParentStoryPackageLayout.EnsureAsync(_unitOfWork, version, _segments, ct))
                .OrderBy(x => x.SceneIndex).ToArray();
        if (scenes.Length == 0)
            throw new ConflictException("STORYTELLING_SCENES_NOT_READY");

        var segments = await LoadSegmentsForScenesAsync(scenes, ct);
        if (segments.Count == 0)
            throw new ConflictException("STORYTELLING_SCENES_NOT_READY");

        var op = await FindOperationAsync(story.Id, version.Id, ct);
        var existing = TryDeserialize(op?.OperationResponseJson);
        EnsureDraft(existing, scenes, segments);

        var sceneIndexById = scenes.ToDictionary(s => s.Id, s => s.SceneIndex);
        var orderedSegments = segments
            .Where(s => sceneIndexById.ContainsKey(s.StorySceneId))
            .OrderBy(s => sceneIndexById[s.StorySceneId])
            .ThenBy(s => s.SegmentOrder)
            .ToArray();
        var segmentsById = orderedSegments.ToDictionary(s => s.Id);

        IReadOnlyList<AuthoredStorytellingFact> raw;
        using (var budget = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            budget.CancelAfter(FactAuthorBudget);
            raw = await _factAuthor.SuggestAsync(
                new StorytellingFactExtractionBrief(
                    version.Title,
                    version.Lesson,
                    orderedSegments.Select(s => new StorytellingFactSegmentBrief(
                        s.Id, sceneIndexById[s.StorySceneId], s.SegmentOrder, s.TextContent)).ToArray()),
                budget.Token);
        }

        var sanitized = StorytellingFactValidator.SanitizeSuggestions(raw, segmentsById);
        // Giữ dữ kiện Creator đã tự tạo hoặc đã duyệt; thay các đề xuất AI chưa duyệt để tránh trùng lặp.
        var kept = (existing?.Facts ?? [])
            .Where(fact => fact.IsApproved || !string.Equals(fact.Origin, StorytellingAudioCatalog.OriginAi, StringComparison.Ordinal))
            .ToList();
        var existingKeys = kept
            .Select(f => $"{f.Category}|{StorytellingIntentResolver.NormalizeText(f.Title)}|{StorytellingIntentResolver.NormalizeText(f.Statement)}")
            .ToHashSet(StringComparer.Ordinal);

        var nextIdNumber = NextFactNumber(kept);
        foreach (var suggestion in sanitized)
        {
            if (kept.Count >= StorytellingFactValidator.MaxFactsPerPackage) break;
            var key = $"{suggestion.Category}|{StorytellingIntentResolver.NormalizeText(suggestion.Title)}|{StorytellingIntentResolver.NormalizeText(suggestion.Statement)}";
            if (!existingKeys.Add(key)) continue;

            kept.Add(new StorytellingFactState(
                $"f{nextIdNumber++}",
                suggestion.Category,
                suggestion.Title,
                suggestion.Statement,
                suggestion.Keywords,
                suggestion.EvidenceSegmentIds,
                BuildEvidenceHashes(suggestion.EvidenceSegmentIds, segmentsById),
                IsApproved: false,
                ApprovedByUserId: null,
                ApprovedAt: null,
                Origin: StorytellingAudioCatalog.OriginAi));
        }

        var nextState = new StorytellingPackageState(
            StorytellingAudioCatalog.SchemaVersion,
            story.Id,
            version.Id,
            (existing?.PackageRevision ?? 0) + 1,
            IsConfirmed: false,
            ConfirmedByUserId: null,
            ConfirmedAt: null,
            existing?.Items ?? [],
            kept,
            existing?.Approved);

        await SaveStateAsync(userId, story.Id, version.Id, op, nextState, ct);
        return await ToDtoAsync(nextState, scenes, ct, orderedSegments);
    }

    public async Task<StorytellingPackageDto> AddFactAsync(
        int userId, int storyId, UpsertStorytellingFactRequest request, CancellationToken ct = default)
    {
        var (story, version) = await LoadAuthorizedStoryAndVersionAsync(userId, storyId, forMutation: true, ct);
        await EnsureEditableStatusAsync(story, ct);

        var scenes = (await _unitOfWork.Repository<StoryScene>().FindAsync(
                x => x.StoryVersionId == version.Id && !x.IsDeleted, cancellationToken: ct))
            .OrderBy(x => x.SceneIndex).ToArray();
        if (scenes.Length == 0 && IsFamilyStory(story) && _segments is not null)
            scenes = (await ParentStoryPackageLayout.EnsureAsync(_unitOfWork, version, _segments, ct))
                .OrderBy(x => x.SceneIndex).ToArray();
        var segments = await LoadSegmentsForScenesAsync(scenes, ct);
        if (scenes.Length == 0 || segments.Count == 0)
            throw new ConflictException("STORYTELLING_SCENES_NOT_READY");

        var segmentsById = segments.ToDictionary(s => s.Id);
        var parsed = ValidateFactRequest(request, segmentsById);

        var op = await FindOperationAsync(story.Id, version.Id, ct);
        var existing = TryDeserialize(op?.OperationResponseJson);
        EnsureDraft(existing, scenes, segments);

        var facts = new List<StorytellingFactState>(existing?.Facts ?? []);
        if (facts.Count >= StorytellingFactValidator.MaxFactsPerPackage)
            throw new BadRequestException($"Mỗi gói hội thoại có tối đa {StorytellingFactValidator.MaxFactsPerPackage} dữ kiện.");

        var factId = $"f{NextFactNumber(facts)}";
        facts.Add(new StorytellingFactState(
            factId,
            parsed.Category,
            parsed.Title,
            parsed.Statement,
            parsed.Keywords,
            parsed.EvidenceSegmentIds,
            BuildEvidenceHashes(parsed.EvidenceSegmentIds, segmentsById),
            IsApproved: false,
            ApprovedByUserId: null,
            ApprovedAt: null,
            Origin: "manual"));

        var nextState = new StorytellingPackageState(
            StorytellingAudioCatalog.SchemaVersion,
            story.Id,
            version.Id,
            (existing?.PackageRevision ?? 0) + 1,
            IsConfirmed: false,
            ConfirmedByUserId: null,
            ConfirmedAt: null,
            existing?.Items ?? [],
            facts,
            existing?.Approved);

        await SaveStateAsync(userId, story.Id, version.Id, op, nextState, ct);
        return await ToDtoAsync(nextState, scenes, ct, segments);
    }

    public async Task<StorytellingPackageDto> UpdateFactAsync(
        int userId, int storyId, string factId, UpsertStorytellingFactRequest request, CancellationToken ct = default)
    {
        var (story, version) = await LoadAuthorizedStoryAndVersionAsync(userId, storyId, forMutation: true, ct);
        await EnsureEditableStatusAsync(story, ct);

        var op = await FindOperationAsync(story.Id, version.Id, ct)
                 ?? throw new NotFoundException("Gói hội thoại", storyId);
        var state = TryDeserialize(op.OperationResponseJson)
                    ?? throw new NotFoundException("Gói hội thoại", storyId);

        var scenes = (await _unitOfWork.Repository<StoryScene>().FindAsync(
                x => x.StoryVersionId == version.Id && !x.IsDeleted, cancellationToken: ct))
            .OrderBy(x => x.SceneIndex).ToArray();
        var segments = await LoadSegmentsForScenesAsync(scenes, ct);
        EnsureDraft(state, scenes, segments);
        var segmentsById = segments.ToDictionary(s => s.Id);
        var parsed = ValidateFactRequest(request, segmentsById);

        var facts = new List<StorytellingFactState>(state.Facts ?? []);
        var idx = facts.FindIndex(f => string.Equals(f.FactId, factId, StringComparison.Ordinal));
        if (idx < 0) throw new NotFoundException("Dữ kiện hội thoại", factId);

        var current = facts[idx];
        facts[idx] = current with
        {
            Category = parsed.Category,
            Title = parsed.Title,
            Statement = parsed.Statement,
            Keywords = parsed.Keywords,
            EvidenceSegmentIds = parsed.EvidenceSegmentIds,
            EvidenceSegmentHashes = BuildEvidenceHashes(parsed.EvidenceSegmentIds, segmentsById),
            IsApproved = false,
            ApprovedByUserId = null,
            ApprovedAt = null
        };

        var nextState = state with
        {
            PackageRevision = state.PackageRevision + 1,
            IsConfirmed = false,
            ConfirmedByUserId = null,
            ConfirmedAt = null,
            Facts = facts
        };

        await SaveStateAsync(userId, story.Id, version.Id, op, nextState, ct);
        return await ToDtoAsync(nextState, scenes, ct, segments);
    }

    public async Task<StorytellingPackageDto> SetFactApprovalAsync(
        int userId, int storyId, string factId, ApproveStorytellingFactRequest request, CancellationToken ct = default)
    {
        var (story, version) = await LoadAuthorizedStoryAndVersionAsync(userId, storyId, forMutation: true, ct);
        await EnsureEditableStatusAsync(story, ct);

        var op = await FindOperationAsync(story.Id, version.Id, ct)
                 ?? throw new NotFoundException("Gói hội thoại", storyId);
        var state = TryDeserialize(op.OperationResponseJson)
                    ?? throw new NotFoundException("Gói hội thoại", storyId);

        var scenes = (await _unitOfWork.Repository<StoryScene>().FindAsync(
                x => x.StoryVersionId == version.Id && !x.IsDeleted, cancellationToken: ct))
            .OrderBy(x => x.SceneIndex).ToArray();
        var segments = await LoadSegmentsForScenesAsync(scenes, ct);
        EnsureDraft(state, scenes, segments);

        var facts = new List<StorytellingFactState>(state.Facts ?? []);
        var idx = facts.FindIndex(f => string.Equals(f.FactId, factId, StringComparison.Ordinal));
        if (idx < 0) throw new NotFoundException("Dữ kiện hội thoại", factId);

        var hashBySegmentId = segments.ToDictionary(s => s.Id, s => StorytellingAudioCatalog.ComputeSourceTextHash(s.TextContent));

        var current = facts[idx];
        if (request.Approved && !FactSourceMatches(current, hashBySegmentId))
            throw new ConflictException("STALE_STORYTELLING_SOURCE");

        facts[idx] = current with
        {
            IsApproved = request.Approved,
            ApprovedByUserId = request.Approved ? userId : null,
            ApprovedAt = request.Approved ? _clock.GetUtcNow().UtcDateTime : null
        };

        var nextState = state with
        {
            PackageRevision = state.PackageRevision + 1,
            IsConfirmed = false,
            ConfirmedByUserId = null,
            ConfirmedAt = null,
            Facts = facts
        };

        await SaveStateAsync(userId, story.Id, version.Id, op, nextState, ct);
        return await ToDtoAsync(nextState, scenes, ct, segments);
    }

    public async Task<StorytellingPackageDto> DeleteFactAsync(
        int userId, int storyId, string factId, CancellationToken ct = default)
    {
        var (story, version) = await LoadAuthorizedStoryAndVersionAsync(userId, storyId, forMutation: true, ct);
        await EnsureEditableStatusAsync(story, ct);

        var op = await FindOperationAsync(story.Id, version.Id, ct)
                 ?? throw new NotFoundException("Gói hội thoại", storyId);
        var state = TryDeserialize(op.OperationResponseJson)
                    ?? throw new NotFoundException("Gói hội thoại", storyId);
        var scenes = (await _unitOfWork.Repository<StoryScene>().FindAsync(
                x => x.StoryVersionId == version.Id && !x.IsDeleted, cancellationToken: ct))
            .OrderBy(x => x.SceneIndex).ToArray();
        var segments = await LoadSegmentsForScenesAsync(scenes, ct);
        EnsureDraft(state, scenes, segments);

        var facts = new List<StorytellingFactState>(state.Facts ?? []);
        var idx = facts.FindIndex(f => string.Equals(f.FactId, factId, StringComparison.Ordinal));
        if (idx < 0) throw new NotFoundException("Dữ kiện hội thoại", factId);

        facts.RemoveAt(idx);
        var nextState = state with
        {
            PackageRevision = state.PackageRevision + 1,
            IsConfirmed = false,
            ConfirmedByUserId = null,
            ConfirmedAt = null,
            Facts = facts
        };

        await SaveStateAsync(userId, story.Id, version.Id, op, nextState, ct);
        return await ToDtoAsync(nextState, scenes, ct, segments);
    }

    private async Task<IReadOnlyList<StorySegment>> LoadSegmentsForScenesAsync(
        IReadOnlyList<StoryScene> scenes, CancellationToken ct)
    {
        if (scenes.Count == 0) return [];
        var sceneIds = scenes.Select(s => s.Id).ToList();
        return await _unitOfWork.Repository<StorySegment>().FindAsync(
            x => sceneIds.Contains(x.StorySceneId) && !x.IsDeleted, cancellationToken: ct);
    }

    private static (string Category, string Title, string Statement, IReadOnlyList<string> Keywords, IReadOnlyList<int> EvidenceSegmentIds)
        ValidateFactRequest(UpsertStorytellingFactRequest request, IReadOnlyDictionary<int, StorySegment> segmentsById)
    {
        if (!StorytellingFactCategories.TryNormalize(request.Category, out var category))
            throw new BadRequestException("Loại dữ kiện phải là Character, Event, Cause, Effect hoặc Lesson.");

        EnsureSafeWords(request.Title, request.Statement);
        var title = StorytellingFactValidator.CleanText(request.Title, StorytellingFactValidator.MaxTitleLength)
                    ?? throw new BadRequestException("Tiêu đề dữ kiện không hợp lệ hoặc không phù hợp với trẻ.");
        var statement = StorytellingFactValidator.CleanText(request.Statement, StorytellingFactValidator.MaxStatementLength)
                        ?? throw new BadRequestException("Nội dung dữ kiện không hợp lệ hoặc không phù hợp với trẻ.");

        var evidenceIds = (request.EvidenceSegmentIds ?? []).Distinct().OrderBy(id => id).ToArray();
        if (evidenceIds.Length == 0 || evidenceIds.Any(id => !segmentsById.ContainsKey(id)))
            throw new BadRequestException("Dữ kiện phải gắn ít nhất một đoạn truyện hợp lệ thuộc phiên bản hiện tại.");

        var keywords = StorytellingFactValidator.CleanKeywords(request.Keywords);
        return (category, title, statement, keywords, evidenceIds);
    }

    private static IReadOnlyDictionary<int, string> BuildEvidenceHashes(
        IReadOnlyList<int> segmentIds, IReadOnlyDictionary<int, StorySegment> segmentsById) =>
        segmentIds.ToDictionary(
            id => id,
            id => StorytellingAudioCatalog.ComputeSourceTextHash(segmentsById[id].TextContent));

    internal static bool FactSourceMatches(
        StorytellingFactState fact, IReadOnlyDictionary<int, string> currentHashBySegmentId)
    {
        if (fact.EvidenceSegmentIds is not { Count: > 0 } || fact.EvidenceSegmentHashes is null)
            return false;

        foreach (var segId in fact.EvidenceSegmentIds)
        {
            if (!currentHashBySegmentId.TryGetValue(segId, out var currentHash))
                return false;
            if (!fact.EvidenceSegmentHashes.TryGetValue(segId, out var storedHash))
                return false;
            if (!string.Equals(storedHash, currentHash, StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    private static int NextFactNumber(IReadOnlyList<StorytellingFactState> facts)
    {
        var max = 0;
        foreach (var fact in facts)
        {
            if (fact.FactId.StartsWith('f') && int.TryParse(fact.FactId[1..], out var n) && n > max)
                max = n;
        }
        return max + 1;
    }
}
