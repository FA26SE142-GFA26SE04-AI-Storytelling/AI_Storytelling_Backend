using System.Text.Json;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

public sealed partial class MediaGenerationService
{
    private Task<int> CountFindingRegenerationsAsync(int findingId, CancellationToken ct) =>
        _unitOfWork.Repository<MediaAsset>().CountAsync(x => x.ModerationFindingId == findingId && x.Status != MediaStatus.Failed && !x.IsDeleted, ct);

    public async Task<FindingImageOptionsDto> GetFindingImageOptionsAsync(int userId, int storyId, int findingId, CancellationToken ct = default)
    {
        var story = await LoadAuthorizedStoryAsync(userId, storyId, ct);
        EnsureFindingAuthor(story);
        var finding = await LoadImageFindingAsync(storyId, findingId, ct);
        var used = await CountFindingRegenerationsAsync(finding.Id, ct);
        var max = await _settings.GetIntAsync(SystemSettingKeys.AiFixMaxImageRegenerationsPerFinding, ct);
        var draft = await _unitOfWork.Repository<StoryVersion>().FirstOrDefaultAsync(
            x => x.StoryId == storyId && x.IsCurrent && !x.IsDeleted, cancellationToken: ct);

        FindingImageOptionsDto Blocked(string code) =>
            new(false, code, used, max, draft?.Id, draft?.MediaState.MediaPackageRevision,
                draft is null ? null : MediaPackageConfirmation.IsConfirmed(draft), []);

        if (story.IsPublished || draft is null || !IsOpenDraft(draft, finding)) return Blocked(AiFixErrors.RevisionRequired);
        if (story.Status is not (StoryStatus.MediaReview or StoryStatus.Ready)) return Blocked(AiFixErrors.MediaNotReady);
        var scene = await MapDraftSceneAsync(finding, draft, ct);
        if (scene is null) return Blocked(AiFixErrors.TargetChanged);
        if (used >= max) return Blocked(AiFixErrors.AttemptsExhausted);

        var beats = (await _unitOfWork.Repository<IllustrationBeat>().FindAsync(
            x => x.StorySceneId == scene.Id && !x.IsDeleted, cancellationToken: ct)).OrderBy(x => x.BeatOrder).ToList();
        var assets = await _unitOfWork.Repository<MediaAsset>().FindAsync(
            x => x.StoryVersionId == draft.Id && !x.IsDeleted && x.IsCurrent && x.Type == MediaType.Illustration && x.ParentStoryPackageId == null
                 && x.IllustrationBeatId != null, cancellationToken: ct);
        var items = beats
            .Select(b => (Beat: b, Asset: assets.FirstOrDefault(a => a.IllustrationBeatId == b.Id)))
            .Where(x => x.Asset is not null && x.Asset.Status == MediaStatus.Ready)
            .Select(x => new FindingImageOptionItem(x.Beat.Id, x.Beat.BeatOrder, x.Beat.VisualFocus, x.Asset!.Id))
            .ToList();
        if (items.Count == 0) return Blocked(AiFixErrors.MediaNotReady);
        return new(true, null, used, max, draft.Id, draft.MediaState.MediaPackageRevision, MediaPackageConfirmation.IsConfirmed(draft), items);
    }

    public Task RegenerateIllustrationForFindingAsync(int userId, int storyId, int findingId,
        FindingImageRegenerationRequest input, CancellationToken ct = default) =>
        RegenerateAsync(userId, storyId, input.BeatId, MediaType.Illustration,
            new RegenerateMediaRequest(input.StoryVersionId, input.PackageRevision, input.ExpectedConfirmed, input.OperationId),
            ct, findingId);

    // LoadAuthorizedStoryAsync đã kiểm tra tài khoản và chủ truyện. Quyền media dùng chung còn có phụ huynh.
    private static void EnsureFindingAuthor(Story story)
    {
        if (story.Scope != StoryScope.Creator) throw new ForbiddenException();
        CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
    }

    // Chạy sau khi lấy khóa truyện, cùng giao dịch với việc ghi ảnh ứng viên.
    private async Task<ModerationReviewFinding> ValidateImageFindingAsync(Story story, StoryVersion draft,
        int findingId, int beatId, CancellationToken ct)
    {
        var finding = await LoadImageFindingAsync(story.Id, findingId, ct);
        if (story.IsPublished || !IsOpenDraft(draft, finding)) throw AiFixErrors.Conflict(AiFixErrors.RevisionRequired);
        if (story.Status is not (StoryStatus.MediaReview or StoryStatus.Ready)) throw AiFixErrors.Conflict(AiFixErrors.MediaNotReady);
        var scene = await MapDraftSceneAsync(finding, draft, ct) ?? throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
        if (!await _unitOfWork.Repository<IllustrationBeat>().ExistsAsync(
                x => x.Id == beatId && x.StorySceneId == scene.Id && !x.IsDeleted, ct))
            throw new NotFoundException("Illustration beat", beatId);
        if (await CountFindingRegenerationsAsync(findingId, ct)
            >= await _settings.GetIntAsync(SystemSettingKeys.AiFixMaxImageRegenerationsPerFinding, ct))
            throw AiFixErrors.Conflict(AiFixErrors.AttemptsExhausted);
        return finding;
    }

    /// <summary>Mục lỗi ảnh còn hiệu lực: thuộc truyện, đúng loại, và nằm trong vòng yêu cầu sửa mới nhất.</summary>
    private async Task<ModerationReviewFinding> LoadImageFindingAsync(int storyId, int findingId, CancellationToken ct)
    {
        var finding = await _unitOfWork.Repository<ModerationReviewFinding>().FirstOrDefaultAsync(
            x => x.Id == findingId && x.StoryId == storyId && !x.IsDeleted, cancellationToken: ct)
            ?? throw new NotFoundException("Finding", findingId);
        if (finding.PartType != PublicReviewRequirements.SceneImagePart)
            throw new BadRequestException(AiFixErrors.PartNotSupported, AiFixErrors.PartNotSupported);
        var latest = await new ModerationFindingService(_unitOfWork).ListLatestRoundAsync(storyId, ct);
        if (latest.All(x => x.Id != finding.Id))
            throw new ConflictException(ModerationFindingService.NotEditable, ModerationFindingService.NotEditable);
        return finding;
    }

    private static bool IsOpenDraft(StoryVersion draft, ModerationReviewFinding finding) =>
        draft.Id != finding.StoryVersionId && draft.Moderation.ReviewStatus == VersionReviewStatus.None
        && draft.Moderation.ReviewSubmittedAt == null;

    /// <summary>Cảnh của bản nháp cùng SceneIndex với cảnh bị đánh dấu, chỉ khi hai bản có cùng số cảnh.</summary>
    private async Task<StoryScene?> MapDraftSceneAsync(ModerationReviewFinding finding, StoryVersion draft, CancellationToken ct)
    {
        var reviewedScenes = await _unitOfWork.Repository<StoryScene>().FindAsync(
            x => x.StoryVersionId == finding.StoryVersionId && !x.IsDeleted, cancellationToken: ct);
        var draftScenes = await _unitOfWork.Repository<StoryScene>().FindAsync(
            x => x.StoryVersionId == draft.Id && !x.IsDeleted, cancellationToken: ct);
        var flagged = reviewedScenes.FirstOrDefault(x => x.Id == finding.PartId);
        if (flagged is null || draftScenes.Count == 0 || reviewedScenes.Count != draftScenes.Count) return null;
        return draftScenes.FirstOrDefault(x => x.SceneIndex == flagged.SceneIndex);
    }

    // ───── Bản sửa theo yêu cầu của Moderator: giữ lại tranh và giọng đọc không phải sửa ─────

    private sealed record CarrySource(StoryVersion Version, StoryScene[] Scenes);

    /// <summary>Phiên bản gần nhất (theo chuỗi bản gốc) đã có tranh, giọng đọc; null = tạo media mới toàn bộ.</summary>
    private async Task<CarrySource?> FindCarrySourceAsync(Story story, StoryVersion draft, CancellationToken ct)
    {
        if (story.Scope != StoryScope.Creator || story.ModerationOutcome != StoryModerationOutcome.RequestEditAndResubmit) return null;
        var baseId = draft.BaseVersionId;
        for (var hop = 0; hop < 20 && baseId is int id; hop++)
        {
            var version = await FreshAsync<StoryVersion>(id, ct);
            if (version is null || version.StoryId != draft.StoryId) return null;
            var scenes = await _unitOfWork.Repository<StoryScene>().FindAsync(x => x.StoryVersionId == id && !x.IsDeleted, cancellationToken: ct);
            if (scenes.Count > 0 && await _unitOfWork.Repository<MediaAsset>().ExistsAsync(x => x.StoryVersionId == id &&
                    x.ParentStoryPackageId == null && x.IsCurrent && !x.IsDeleted && x.Status == MediaStatus.Ready, ct))
                return new(version, scenes.OrderBy(x => x.SceneIndex).ToArray());
            baseId = version.BaseVersionId;
        }
        return null;
    }

    /// <summary>
    /// Chia cảnh bản sửa theo ranh giới cũ. Đoạn văn thêm/bớt thì ranh giới ngoài vùng đã sửa được giữ, ranh giới trong vùng đó bỏ.
    /// Sửa gần như toàn bộ (không còn đoạn đầu/cuối nào giống) thì trả null để chia lại từ đầu.
    /// </summary>
    private IReadOnlyList<SceneSelection>? CarriedSceneSelections(CarrySource source, IReadOnlyList<StoryTextBlock> blocks)
    {
        if (string.IsNullOrWhiteSpace(source.Version.Content) || blocks.Count == 0) return null;
        var old = _blockParser.Parse(source.Version.Content);
        static bool Same(StoryTextBlock a, StoryTextBlock b) => a.Text.Trim() == b.Text.Trim();
        var shortest = Math.Min(old.Count, blocks.Count);
        var prefix = 0;
        while (prefix < shortest && Same(old[prefix], blocks[prefix])) prefix++;
        var suffix = 0;
        while (suffix < shortest - prefix && Same(old[old.Count - 1 - suffix], blocks[blocks.Count - 1 - suffix])) suffix++;
        var sameCount = old.Count == blocks.Count;
        if (!sameCount && prefix + suffix == 0) return null;

        var starts = new List<(int Block, string? Focus)> { (0, source.Scenes[0].VisualDescription) };
        for (var i = 0; i < source.Scenes.Length - 1; i++)
        {
            var end = old.Count(x => x.EndOffset <= source.Scenes[i].TextRangeEnd);
            int? cut = sameCount || end <= prefix ? end : end >= old.Count - suffix ? end + blocks.Count - old.Count : null;
            if (cut is int at && at > starts[^1].Block && at < blocks.Count) starts.Add((at, source.Scenes[i + 1].VisualDescription));
        }
        return starts.Select((start, index) => new SceneSelection(index,
            blocks.Skip(start.Block).Take((index + 1 < starts.Count ? starts[index + 1].Block : blocks.Count) - start.Block)
                .Select(x => x.BlockId).ToArray(), start.Focus)).ToArray();
    }

    /// <summary>Cảnh cũ ứng với cảnh mới: trùng chữ, hoặc cùng vị trí khi số cảnh không đổi.</summary>
    private static StoryScene? SourceSceneOf(CarrySource source, StoryScene scene, int position, int sceneCount)
    {
        var sameText = source.Scenes.Where(x => x.SceneText.Trim() == scene.SceneText.Trim()).ToArray();
        if (sameText.Length == 1) return sameText[0];
        return source.Scenes.Length == sceneCount ? source.Scenes[position] : null;
    }

    private async Task<ExtractedMediaContext?> CarriedVisualGuideAsync(int sourceVersionId, CancellationToken ct)
    {
        var context = (await _unitOfWork.Repository<MediaContext>().FindAsync(x => x.StoryVersionId == sourceVersionId, cancellationToken: ct))
            .OrderByDescending(x => x.Revision).FirstOrDefault();
        if (context is null) return null;
        using var document = JsonDocument.Parse(context.ContextJson);
        if (!document.RootElement.TryGetProperty("visualDesign", out var design)) return null;
        string? Read(string name) => design.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        var prefix = ProviderVisualDesign.DefaultStyle + ". ";
        var style = Read("style");
        return new ExtractedMediaContext(context.ContextJson, Read("characters"),
            style?.StartsWith(prefix, StringComparison.Ordinal) == true ? style[prefix.Length..] : null, null);
    }

    /// <summary>
    /// Tranh, giọng đọc của cảnh phải làm lại theo các lỗi đang mở: id asset cũ → ghi chú. Lỗi ghi theo cảnh nên áp cho cả cảnh.
    /// </summary>
    private static Dictionary<int, string> FlaggedMedia(IReadOnlyList<ModerationReviewFinding> findings, CarrySource source,
        IReadOnlyList<MediaAsset> assets)
    {
        var flagged = new Dictionary<int, string>();
        foreach (var finding in findings)
        {
            MediaType? type = finding.PartType == PublicReviewRequirements.SceneImagePart ? MediaType.Illustration
                : finding.PartType == PublicReviewRequirements.SceneAudioPart ? MediaType.TtsAudio : null;
            if (type is null) continue;
            var scene = source.Scenes.FirstOrDefault(x => x.Id == finding.PartId)
                ?? source.Scenes.FirstOrDefault(x => x.SceneIndex == finding.SceneIndex);
            if (scene is null) continue;
            var targets = assets.Where(x => x.Type == type && x.StorySceneId == scene.Id).ToArray();
            // Cảnh không còn tệp lúc bị đánh dấu nghĩa là đã được làm lại ở bản trước.
            var url = SnapshotUrl(finding.TargetSnapshotJson);
            if (url is not null && targets.All(x => x.Url != url)) continue;
            foreach (var asset in targets) flagged[asset.Id] = finding.Note;
        }
        return flagged;
    }

    private static string? SnapshotUrl(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("url", out var value)
                && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Chép bố cục tranh, tranh và giọng đọc của phần không phải sửa sang bản mới (dùng chung tệp đã lưu).
    /// Tranh bị đánh dấu được xếp vẽ lại kèm ghi chú của Moderator; giọng đọc bị đánh dấu hoặc đoạn đã đổi chữ thì đọc lại.
    /// Chạy lại không tạo trùng.
    /// </summary>
    private async Task CarryOverRevisionMediaAsync(MediaState state, CarrySource source, MediaContext context, string token,
        IReadOnlyList<StoryScene> scenes, CancellationToken ct)
    {
        await _unitOfWork.BeginTransactionAsync(ct);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync(state.Story.Id, ct);
            await AssertFreshAsync(state.Job.Id, token, state.Version.Id, context.Id, ct);
            var oldSceneIds = source.Scenes.Select(x => x.Id).ToList();
            var oldBeats = await _unitOfWork.Repository<IllustrationBeat>().FindAsync(x => oldSceneIds.Contains(x.StorySceneId) && !x.IsDeleted, cancellationToken: ct);
            var oldSegments = await _unitOfWork.Repository<StorySegment>().FindAsync(x => oldSceneIds.Contains(x.StorySceneId) && !x.IsDeleted, cancellationToken: ct);
            var oldAssets = await _unitOfWork.Repository<MediaAsset>().FindAsync(x => x.StoryVersionId == source.Version.Id &&
                x.ParentStoryPackageId == null && x.IsCurrent && !x.IsDeleted && x.Status == MediaStatus.Ready &&
                x.ValidationStatus == ValidationStatus.Passed && (x.Type == MediaType.Illustration || x.Type == MediaType.TtsAudio), cancellationToken: ct);
            // Lỗi Creator đã chọn giải thích thì giữ nguyên, không làm lại.
            var findings = (await new ModerationFindingService(_unitOfWork).ListLatestRoundAsync(state.Story.Id, ct))
                .Where(x => x.CreatorResponse != FindingCreatorResponse.Explained).ToArray();
            var flagged = FlaggedMedia(findings, source, oldAssets);
            var pictures = new Dictionary<int, MediaAsset>(); // id tranh cũ → bản chép, để chuyển khung đồ vật theo
            var spoken = oldSegments
                .Select(segment => (segment.TextContent, Asset: oldAssets.FirstOrDefault(x => x.Type == MediaType.TtsAudio && x.StorySegmentId == segment.Id)))
                .Where(x => x.Asset is not null).ToArray();
            // Đoạn chữ bị đánh dấu đọc sai thì không lấy lại giọng đọc nào của đúng đoạn chữ đó.
            var reread = spoken.Where(x => flagged.ContainsKey(x.Asset!.Id)).Select(x => x.TextContent).ToHashSet();
            var narration = spoken.Where(x => !reread.Contains(x.TextContent))
                .GroupBy(x => x.TextContent).ToDictionary(x => x.Key, x => x.First().Asset!);

            // Giữ ranh giới đoạn đọc của bản cũ, để đoạn không đổi chữ vẫn khớp với giọng đã có.
            var keepTexts = oldSegments.Select(x => x.TextContent).ToHashSet();
            var ordered = scenes.OrderBy(x => x.SceneIndex).ToArray();
            for (var position = 0; position < ordered.Length; position++)
            {
                var scene = ordered[position];
                await PrepareSegmentsAsync(state.Story, scene, keepTexts, ct);
                foreach (var segment in await _unitOfWork.Repository<StorySegment>().FindAsync(x => x.StorySceneId == scene.Id, cancellationToken: ct))
                {
                    if (narration.TryGetValue(segment.TextContent, out var audio) &&
                        !await _unitOfWork.Repository<MediaAsset>().ExistsAsync(x => x.StorySegmentId == segment.Id && x.Type == MediaType.TtsAudio, ct))
                        await _unitOfWork.Repository<MediaAsset>().AddAsync(CarriedCopy(audio, state.Version, scene, null, segment.Id), ct);
                }

                var old = SourceSceneOf(source, scene, position, ordered.Length);
                if (old is null || await _unitOfWork.Repository<IllustrationBeat>().ExistsAsync(x => x.StorySceneId == scene.Id, ct)) continue;
                var sourceBeats = oldBeats.Where(x => x.StorySceneId == old.Id).OrderBy(x => x.BeatOrder).ToArray();
                var layout = sourceBeats.Select(beat => CarriedBeat(beat, old.SceneText, scene.SceneText, sourceBeats.Length)).ToArray();
                if (layout.Length == 0 || !AreValidBeats(scene, layout)) continue; // Không dùng lại được bố cục: lên tranh mới cho cảnh này.
                var beats = layout.Select(x => new IllustrationBeat
                {
                    StorySceneId = scene.Id, BeatOrder = x.BeatOrder, StartOffset = x.StartOffset, EndOffset = x.EndOffset, VisualFocus = x.VisualFocus
                }).ToArray();
                await _unitOfWork.Repository<IllustrationBeat>().AddRangeAsync(beats, ct);
                await _unitOfWork.SaveChangesAsync(ct);
                for (var i = 0; i < beats.Length; i++)
                {
                    var image = oldAssets.FirstOrDefault(x => x.Type == MediaType.Illustration && x.IllustrationBeatId == sourceBeats[i].Id);
                    if (image is null) continue;
                    var copy = CarriedCopy(image, state.Version, scene, beats[i].Id, null);
                    if (flagged.TryGetValue(image.Id, out var note)) copy = RedoWithNote(copy, note);
                    else pictures[image.Id] = copy;
                    await _unitOfWork.Repository<MediaAsset>().AddAsync(copy, ct);
                }
            }
            await _unitOfWork.SaveChangesAsync(ct); // khung đồ vật cần Id của tranh vừa chép
            await CarryOverInteractionMediaAsync(source.Version.Id, state.Version, findings, pictures, ct);
            await CarryOverVocabularyAudioAsync(source.Version.Id, state.Version, findings, ct);
            await CarryOverQuizAudioAsync(source.Version.Id, state.Version, findings, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            await _unitOfWork.CommitTransactionAsync(ct);
        }
        catch { await RollbackMediaAsync(CancellationToken.None); throw; }
    }

    /// <summary>
    /// Giữ giọng đọc của câu không đổi chữ, tranh đáp án có mô tả không đổi và khung đồ vật trên tranh cảnh vừa chép.
    /// Tương tác bị đánh dấu thì vẽ lại kèm ghi chú và không chép giọng đọc.
    /// </summary>
    private async Task CarryOverInteractionMediaAsync(int sourceVersionId, StoryVersion version,
        IReadOnlyList<ModerationReviewFinding> findings, IReadOnlyDictionary<int, MediaAsset> pictures, CancellationToken ct)
    {
        var interactions = await LoadListeningInteractionsAsync(version.Id, ct);
        var oldInteractions = await LoadListeningInteractionsAsync(sourceVersionId, ct);
        if (interactions.Count == 0 || oldInteractions.Count == 0) return;
        var options = await LoadListeningOptionsAsync(interactions, ct);
        var oldOptions = await LoadListeningOptionsAsync(oldInteractions, ct);
        var oldImages = await _unitOfWork.Repository<MediaAsset>().FindAsync(x => x.StoryVersionId == sourceVersionId &&
            x.ParentStoryPackageId == null && x.Type == MediaType.ListeningImage && x.IsCurrent && !x.IsDeleted, cancellationToken: ct);
        var oldAudio = await _unitOfWork.Repository<MediaAsset>().FindAsync(x => x.StoryVersionId == sourceVersionId &&
            x.ParentStoryPackageId == null && x.Type == MediaType.ListeningAudio && x.IsCurrent && !x.IsDeleted, cancellationToken: ct);
        var notes = findings.Where(x => x.PartType == PublicReviewRequirements.ListeningPart && x.PartId != null)
            .GroupBy(x => x.PartId!.Value).ToDictionary(x => x.Key, x => x.First().Note);

        string? MovedBox(string? json) => HotspotBox.TryParse(json) is { } box && pictures.TryGetValue(box.AssetId, out var picture)
            ? (box with { AssetId = picture.Id }).ToJson() : null;

        foreach (var interaction in interactions)
        {
            // Cùng câu hỏi được ưu tiên khi nhiều tương tác cũ có đáp án giống nhau.
            var candidates = oldInteractions.Where(x => x.Type == interaction.Type)
                .OrderByDescending(x => x.Prompt == interaction.Prompt).ThenBy(x => x.Id).ToArray();
            if (interaction.HotspotJson is null && interaction.TargetLabel is not null)
            {
                var box = candidates.Where(x => x.TargetLabel == interaction.TargetLabel && !notes.ContainsKey(x.Id))
                    .Select(x => MovedBox(x.HotspotJson)).FirstOrDefault(x => x is not null);
                if (box is not null)
                {
                    interaction.HotspotJson = box;
                    _unitOfWork.Repository<ListeningInteraction>().Update(interaction);
                }
            }

            var spoken = candidates.Where(x => !notes.ContainsKey(x.Id)).SelectMany(old => ListeningAudioParts.For(old, oldOptions)
                .Select(part => (part.PartKey, part.Text, IsOption: part.OptionId != null,
                    Asset: ListeningMediaRequirements.FindAudio(oldAudio, old.Id, part.OptionId, part.PartKey)))).ToArray();
            foreach (var part in ListeningAudioParts.For(interaction, options))
            {
                var audio = spoken.FirstOrDefault(x => x.PartKey == part.PartKey && x.Text == part.Text &&
                    x.IsOption == (part.OptionId != null) && x.Asset is not null && SpeaksText(x.Asset, part.Text)).Asset;
                if (audio is null || await _unitOfWork.Repository<MediaAsset>().ExistsAsync(x => x.ListeningInteractionId == interaction.Id &&
                        x.ListeningInteractionOptionId == part.OptionId && x.AudioPartKey == part.PartKey && x.Type == MediaType.ListeningAudio, ct)) continue;
                var copy = CarriedCopy(audio, version, null, null, null);
                copy.ListeningInteractionId = interaction.Id;
                copy.ListeningInteractionOptionId = part.OptionId;
                copy.AudioPartKey = part.PartKey;
                await _unitOfWork.Repository<MediaAsset>().AddAsync(copy, ct);
            }

            var drawn = ListeningMediaRequirements.ImageOptions(interaction, options).Select(x => x.Id).ToHashSet();
            foreach (var option in options.Where(x => x.ListeningInteractionId == interaction.Id && !string.IsNullOrWhiteSpace(x.ImageDescription)))
            {
                var matches = candidates.SelectMany(old => oldOptions.Where(x => x.ListeningInteractionId == old.Id &&
                    x.Role == option.Role && x.Text == option.Text && x.ImageDescription == option.ImageDescription)).ToArray();
                if (option.HotspotJson is null && matches.Where(x => !notes.ContainsKey(x.ListeningInteractionId))
                        .Select(x => MovedBox(x.HotspotJson)).FirstOrDefault(x => x is not null) is { } evidence)
                {
                    option.HotspotJson = evidence;
                    _unitOfWork.Repository<ListeningInteractionOption>().Update(option);
                }

                if (!drawn.Contains(option.Id)) continue;
                var image = matches.Select(x => ListeningMediaRequirements.FindImage(oldImages, x.Id)).FirstOrDefault(x => x is not null);
                if (image is null || await _unitOfWork.Repository<MediaAsset>().ExistsAsync(
                        x => x.ListeningInteractionOptionId == option.Id && x.Type == MediaType.ListeningImage, ct)) continue;
                var copy = CarriedCopy(image, version, null, null, null);
                copy.ListeningInteractionId = interaction.Id;
                copy.ListeningInteractionOptionId = option.Id;
                if (notes.TryGetValue(image.ListeningInteractionId ?? 0, out var note)) copy = RedoWithNote(copy, note);
                await _unitOfWork.Repository<MediaAsset>().AddAsync(copy, ct);
            }
        }
    }

    private async Task CarryOverVocabularyAudioAsync(int sourceVersionId, StoryVersion version,
        IReadOnlyList<ModerationReviewFinding> findings, CancellationToken ct)
    {
        var flagged = findings.Where(x => x.PartType == PublicReviewRequirements.VocabularyPart).Select(x => x.PartId).ToHashSet();
        var oldWords = (await _unitOfWork.Repository<StoryVocabulary>().FindAsync(x => x.StoryVersionId == sourceVersionId && x.ParentStoryPackageId == null && !x.IsDeleted,
            cancellationToken: ct)).Where(x => !flagged.Contains(x.Id)).ToArray();
        var oldAudio = (await _unitOfWork.Repository<MediaAsset>().FindAsync(x => x.StoryVersionId == sourceVersionId &&
            x.ParentStoryPackageId == null && x.Type == MediaType.VocabularyAudio && x.IsCurrent && !x.IsDeleted, cancellationToken: ct))
            .Where(ListeningMediaRequirements.IsUsable).ToArray();
        foreach (var word in await _unitOfWork.Repository<StoryVocabulary>().FindAsync(
                     x => x.StoryVersionId == version.Id && x.ParentStoryPackageId == null && !x.IsDeleted, cancellationToken: ct))
        {
            var ids = oldWords.Where(x => x.Term == word.Term).Select(x => (int?)x.Id).ToHashSet();
            var audio = oldAudio.FirstOrDefault(x => ids.Contains(x.StoryVocabularyId) && SpeaksText(x, word.Term));
            if (audio is null || await _unitOfWork.Repository<MediaAsset>().ExistsAsync(
                    x => x.StoryVocabularyId == word.Id && x.Type == MediaType.VocabularyAudio, ct)) continue;
            var copy = CarriedCopy(audio, version, null, null, null);
            copy.StoryVocabularyId = word.Id;
            await _unitOfWork.Repository<MediaAsset>().AddAsync(copy, ct);
        }
    }

    /// <summary>Tệp có ghi mã băm câu đã đọc thì mã phải khớp; tệp cũ không ghi thì tin theo vị trí.</summary>
    private static bool SpeaksText(MediaAsset audio, string text) =>
        audio.ValidationResultJson?.Contains("speechTextHash", StringComparison.Ordinal) != true ||
        audio.ValidationResultJson.Contains(SpeechTextHash(text), StringComparison.Ordinal);

    /// <summary>Giữ giọng đọc của câu đố không đổi câu hỏi và lựa chọn; câu bị đánh dấu thì để đọc lại.</summary>
    private async Task CarryOverQuizAudioAsync(int sourceVersionId, StoryVersion version,
        IReadOnlyList<ModerationReviewFinding> findings, CancellationToken ct)
    {
        var flagged = findings.Where(x => x.PartType == PublicReviewRequirements.QuizPart).Select(x => x.PartId).ToHashSet();
        var oldItems = (await _unitOfWork.Repository<QuizItem>().FindAsync(x => x.StoryVersionId == sourceVersionId &&
            x.ParentStoryPackageId == null && !x.IsDeleted, cancellationToken: ct)).Where(x => !flagged.Contains(x.Id)).ToArray();
        if (oldItems.Length == 0) return;
        var oldAudio = (await _unitOfWork.Repository<MediaAsset>().FindAsync(x => x.StoryVersionId == sourceVersionId &&
            x.ParentStoryPackageId == null && x.Type == MediaType.QuizAudio && x.IsCurrent && !x.IsDeleted, cancellationToken: ct))
            .Where(ListeningMediaRequirements.IsUsable).ToLookup(x => x.QuizItemId);
        foreach (var item in await _unitOfWork.Repository<QuizItem>().FindAsync(x => x.StoryVersionId == version.Id &&
                     x.ParentStoryPackageId == null && !x.IsDeleted, cancellationToken: ct))
        {
            var parts = QuizAudioParts.For(item);
            var old = oldItems.FirstOrDefault(x => QuizAudioParts.For(x).SequenceEqual(parts));
            if (old is null || await _unitOfWork.Repository<MediaAsset>().ExistsAsync(
                    x => x.QuizItemId == item.Id && x.Type == MediaType.QuizAudio, ct)) continue;
            // Audio cũ hơn lần sửa cuối của câu đố thì không còn khớp chữ.
            foreach (var audio in oldAudio[old.Id].Where(x => QuizAudioParts.IsFresh(x, old))
                         .GroupBy(x => x.AudioPartKey).Select(x => x.OrderByDescending(a => a.Id).First()))
            {
                var copy = CarriedCopy(audio, version, null, null, null);
                copy.QuizItemId = item.Id;
                copy.AudioPartKey = audio.AudioPartKey;
                await _unitOfWork.Repository<MediaAsset>().AddAsync(copy, ct);
            }
        }
    }

    /// <summary>Cùng vị trí với bản chép nhưng xếp hàng vẽ lại theo ghi chú của Moderator.</summary>
    private static MediaAsset RedoWithNote(MediaAsset copy, string note) => new()
    {
        StoryVersionId = copy.StoryVersionId, StorySceneId = copy.StorySceneId, SceneIndex = copy.SceneIndex,
        IllustrationBeatId = copy.IllustrationBeatId, ListeningInteractionId = copy.ListeningInteractionId,
        ListeningInteractionOptionId = copy.ListeningInteractionOptionId, Type = copy.Type, Status = MediaStatus.Queued,
        ValidationStatus = ValidationStatus.Pending, RequestedPackageRevision = copy.RequestedPackageRevision, RegenerationFeedback = note
    };

    private static IllustrationBeatSelection CarriedBeat(IllustrationBeat beat, string oldText, string newText, int count)
    {
        if (oldText == newText) return new(beat.BeatOrder, beat.StartOffset, beat.EndOffset, beat.VisualFocus);
        if (count == 1) return new(beat.BeatOrder, 0, newText.Length, beat.VisualFocus);
        int Scale(int offset) => Math.Clamp((int)Math.Round(offset * (double)newText.Length / Math.Max(1, oldText.Length)), 0, newText.Length);
        return new(beat.BeatOrder, Scale(beat.StartOffset), Scale(beat.EndOffset), beat.VisualFocus);
    }

    private static MediaAsset CarriedCopy(MediaAsset old, StoryVersion version, StoryScene? scene, int? beatId, int? segmentId) => new()
    {
        StoryVersionId = version.Id, StorySceneId = scene?.Id, SceneIndex = scene?.SceneIndex, IllustrationBeatId = beatId,
        StorySegmentId = segmentId, Type = old.Type, Source = old.Source, Status = old.Status, ValidationStatus = old.ValidationStatus,
        Url = old.Url, MimeType = old.MimeType, Provider = old.Provider, Model = old.Model, ValidationResultJson = old.ValidationResultJson,
        WordTimings = old.WordTimings, WordTimingUnavailable = old.WordTimingUnavailable, CompletedAt = old.CompletedAt,
        RequestedPackageRevision = version.MediaState.MediaPackageRevision
    };
}
