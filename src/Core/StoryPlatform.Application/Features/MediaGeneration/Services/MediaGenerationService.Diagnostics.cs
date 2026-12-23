using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

public sealed partial class MediaGenerationService
{
    private async Task<IReadOnlyList<ListeningMediaIssue>> GetListeningMediaIssuesAsync(
        StoryGenerationJob parent, int revision, CancellationToken ct)
    {
        var interactions = await LoadListeningInteractionsAsync(parent.StoryVersionId!.Value, ct);
        if (interactions.Count == 0) return [];
        var interactionIds = interactions.Select(x => x.Id).ToList();
        var assets = await _unitOfWork.Repository<MediaAsset>().FindAsync(x =>
            x.ParentStoryPackageId == null && x.StoryVersionId == parent.StoryVersionId &&
            x.ListeningInteractionId != null && interactionIds.Contains(x.ListeningInteractionId.Value) &&
            (x.Type == MediaType.ListeningAudio || x.Type == MediaType.ListeningImage) && x.IsCurrent && !x.IsDeleted &&
            (x.RequestedPackageRevision == null || x.RequestedPackageRevision == revision) &&
            (x.Status == MediaStatus.Failed || x.Status == MediaStatus.ManualReview), cancellationToken: ct);
        if (assets.Count == 0) return [];
        var scenes = await _unitOfWork.Repository<StoryScene>().FindAsync(x =>
            x.StoryVersionId == parent.StoryVersionId && !x.IsDeleted, cancellationToken: ct);
        var branches = await _unitOfWork.Repository<StoryGenerationJob>().FindAsync(x =>
            x.ParentJobId == parent.Id && x.Operation == GenerationJobOperation.GenerateTts &&
            x.MediaPackageRevision == revision && !x.IsDeleted, cancellationToken: ct);
        var branch = branches.OrderByDescending(x => x.Id).FirstOrDefault();
        var imageIds = assets.Where(x => x.Type == MediaType.ListeningImage).Select(x => x.Id).ToList();
        var imageTasks = imageIds.Count == 0 ? [] : await _unitOfWork.Repository<MediaAssetGenerationTask>().FindAsync(x =>
            imageIds.Contains(x.MediaAssetId) && x.PackageRevision == revision && !x.IsDeleted, cancellationToken: ct);
        var optionIds = assets.Where(x => x.Type == MediaType.ListeningImage && x.ListeningInteractionOptionId != null)
            .Select(x => x.ListeningInteractionOptionId!.Value).ToList();
        var options = optionIds.Count == 0 ? [] : await _unitOfWork.Repository<ListeningInteractionOption>().FindAsync(x =>
            optionIds.Contains(x.Id) && !x.IsDeleted, cancellationToken: ct);
        var issues = new List<ListeningMediaIssue>();
        var story = await FreshAsync<Story>(parent.StoryId, ct);
        foreach (var asset in assets)
        {
            var interaction = interactions.First(x => x.Id == asset.ListeningInteractionId);
            var canSkip = CanSkipInteraction(story, interaction, interactions);
            var label = ListeningInteractionLabel(interaction.Type);
            var sceneIndex = scenes.FirstOrDefault(x => x.Id == interaction.StorySceneId)?.SceneIndex;
            if (asset.Type == MediaType.ListeningImage)
            {
                // Còn chờ tự thử lại thì chưa phải lỗi cần người dùng xử lý.
                var task = imageTasks.OrderByDescending(x => x.Id).FirstOrDefault(x => x.MediaAssetId == asset.Id);
                if (task?.Status != GenerationJobStatus.Failed) continue;
                var name = options.FirstOrDefault(x => x.Id == asset.ListeningInteractionOptionId)?.Text;
                var picture = string.IsNullOrWhiteSpace(name) ? "một tranh" : $"tranh “{name}”";
                var place = sceneIndex is int at ? $" ở cảnh {at + 1}" : string.Empty;
                issues.Add(new(interaction.Id, interaction.Type.ToString(), sceneIndex, asset.Id, asset.ListeningInteractionOptionId, null,
                    asset.Status.ToString(), SafeIssueCode(task.ErrorCode, "IMAGE_GENERATION_FAILED"),
                    $"Chưa vẽ được {picture} cho tương tác “{label}”{place}.") { CanSkip = canSkip });
                continue;
            }
            var code = SafeIssueCode(asset.LastValidationReason ?? branch?.ErrorCode, "LISTENING_AUDIO_FAILED");
            var location = sceneIndex is int index ? $" ở cảnh {index}" : string.Empty;
            var partLabel = ListeningAudioPartLabel(asset.AudioPartKey);
            var message = $"Không thể tạo âm thanh cho tương tác “{label}”{location} (ID {interaction.Id}, phần {partLabel}). Vui lòng thử lại.";
            issues.Add(new(interaction.Id, interaction.Type.ToString(), sceneIndex, asset.Id,
                asset.ListeningInteractionOptionId, asset.AudioPartKey, asset.Status.ToString(), code, message) { CanSkip = canSkip });
        }
        return issues.OrderBy(x => x.SceneIndex).ThenBy(x => x.InteractionId).ThenBy(x => x.AudioPartKey).ToArray();
    }

    // Mã khác dạng này có thể là lời của nhà cung cấp hoặc nội dung truyện nên không được lộ ra.
    private static string SafeIssueCode(string? code, string fallback) =>
        code is null || code.Length > 100 || code.Any(c => !(c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')) ? fallback : code;

    private static string ListeningAudioPartLabel(string? key)
    {
        if (key is null) return "chưa xác định";
        if (key.StartsWith("relation:", StringComparison.Ordinal) &&
            int.TryParse(key["relation:".Length..], out var relationIndex))
            return $"giải thích mối quan hệ {relationIndex + 1}";
        if (key.StartsWith("sentence:", StringComparison.Ordinal)) return "câu cần ghép";
        if (key.StartsWith("track:", StringComparison.Ordinal)) return "tuyến truyện";
        return key switch
        {
            "instruction" => "hướng dẫn",
            "prompt" => "câu hỏi",
            "text" => "nội dung",
            "match" => "phản hồi đúng",
            "noMatch" => "phản hồi chưa đúng",
            "explanation" => "giải thích",
            "feedback" => "phản hồi",
            _ => key
        };
    }

    private static string ListeningInteractionLabel(ListeningInteractionType type) => type switch
    {
        ListeningInteractionType.Checkpoint => "Câu hỏi kiểm tra",
        ListeningInteractionType.RolePlay => "Nhập vai",
        ListeningInteractionType.FillBlank => "Điền từ còn thiếu",
        ListeningInteractionType.EventOrdering => "Sắp xếp sự kiện",
        ListeningInteractionType.PicturePrediction => "Đoán tranh",
        ListeningInteractionType.ReadAloud => "Đọc to",
        ListeningInteractionType.CharacterLetter => "Chữ cái trong tên nhân vật",
        ListeningInteractionType.WhoSaidIt => "Ai đã nói câu này",
        ListeningInteractionType.PictureSearch => "Tìm trong tranh",
        ListeningInteractionType.TrueFalse => "Đúng hay sai",
        ListeningInteractionType.FollowAction => "Làm theo lời kể",
        ListeningInteractionType.SentenceBuilder => "Ghép câu",
        ListeningInteractionType.AlternateReading => "Đọc luân phiên",
        ListeningInteractionType.InferenceQuestion => "Câu hỏi suy luận",
        ListeningInteractionType.CauseEffect => "Nguyên nhân và kết quả",
        ListeningInteractionType.SceneTitle => "Đặt tên cảnh",
        ListeningInteractionType.ThoughtBubble => "Bong bóng suy nghĩ",
        ListeningInteractionType.CharacterTrial => "Phiên tòa nhân vật",
        ListeningInteractionType.FindWrongDetail => "Tìm chi tiết sai",
        ListeningInteractionType.RelationshipMap => "Sơ đồ quan hệ nhân vật",
        ListeningInteractionType.StoryEditor => "Biên tập truyện",
        ListeningInteractionType.WhatIf => "Nếu như",
        ListeningInteractionType.LogicPuzzle => "Câu đố logic",
        ListeningInteractionType.CompareTable => "Bảng so sánh",
        ListeningInteractionType.ProblemPlan => "Lập kế hoạch",
        ListeningInteractionType.ConsequenceChain => "Chuỗi hệ quả",
        ListeningInteractionType.ParallelTracks => "Ghép các tuyến truyện",
        _ => "lúc nghe"
    };

    private async Task<IReadOnlyList<MediaGenerationIssue>> GetMediaIssuesAsync(StoryGenerationJob parent, int revision, CancellationToken ct)
    {
        var scenes = await _unitOfWork.Repository<StoryScene>().FindAsync(x => x.StoryVersionId == parent.StoryVersionId && !x.IsDeleted, cancellationToken: ct);
        var sceneIds = scenes.Select(x => x.Id).ToList();
        var beats = await _unitOfWork.Repository<IllustrationBeat>().FindAsync(x => sceneIds.Contains(x.StorySceneId) && !x.IsDeleted, cancellationToken: ct);
        var segments = await _unitOfWork.Repository<StorySegment>().FindAsync(x => sceneIds.Contains(x.StorySceneId) && !x.IsDeleted, cancellationToken: ct);
        var assets = await _unitOfWork.Repository<MediaAsset>().FindAsync(x => x.ParentStoryPackageId == null && x.StoryVersionId == parent.StoryVersionId && !x.IsDeleted &&
            (x.IsCurrent || x.ReplacesMediaAssetId != null && x.ReplacementResolvedAt == null) &&
            (x.RequestedPackageRevision == null || x.RequestedPackageRevision == revision) && x.Status != MediaStatus.Ready, cancellationToken: ct);
        var branches = await _unitOfWork.Repository<StoryGenerationJob>().FindAsync(x => x.ParentJobId == parent.Id &&
            x.MediaPackageRevision == revision && !x.IsDeleted, cancellationToken: ct);
        var branchIds = branches.Select(x => x.Id).ToList();
        var tasks = await _unitOfWork.Repository<MediaAssetGenerationTask>().FindAsync(x => branchIds.Contains(x.BranchJobId) &&
            x.PackageRevision == revision && !x.IsDeleted, cancellationToken: ct);
        var issues = new List<MediaGenerationIssue>();
        foreach (var asset in assets)
        {
            var scene = scenes.FirstOrDefault(x => x.Id == asset.StorySceneId);
            if (scene is null) continue; // Do not guess a scene for a preparation failure.
            var image = asset.Type == MediaType.Illustration;
            if (!image && asset.Type != MediaType.TtsAudio) continue;
            var task = image ? tasks.FirstOrDefault(x => x.MediaAssetId == asset.Id) : null;
            if (task?.Status is GenerationJobStatus.Completed or GenerationJobStatus.Cancelled) continue;
            var branch = branches.FirstOrDefault(x => x.Operation == (image ? GenerationJobOperation.GenerateIllustration : GenerationJobOperation.GenerateTts));
            if (branch?.Status == GenerationJobStatus.Cancelled) continue;
            var hasFailure = asset.Status is MediaStatus.Failed or MediaStatus.ManualReview || task?.ErrorCode != null;
            if (!hasFailure) continue;
            var target = image ? asset.IllustrationBeatId : asset.StorySegmentId;
            if (target is null) continue;
            var orderedIds = image
                ? beats.Where(x => x.StorySceneId == scene.Id).OrderBy(x => x.BeatOrder).Select(x => x.Id).ToList()
                : segments.Where(x => x.StorySceneId == scene.Id).OrderBy(x => x.SegmentOrder).Select(x => x.Id).ToList();
            var index = orderedIds.IndexOf(target.Value);
            if (index < 0) continue;
            var needsManualReview = asset.Status == MediaStatus.ManualReview;
            var code = task?.ErrorCode ?? branch?.ErrorCode ?? (needsManualReview ?
                "MEDIA_MANUAL_REVIEW_REQUIRED" : image ? "IMAGE_GENERATION_FAILED" : "TTS_GENERATION_FAILED");
            var status = task?.Status.ToString() ??
                (needsManualReview ? "ManualReview" :
                branch?.Status is GenerationJobStatus.Pending or GenerationJobStatus.Processing ? branch.Status.ToString() : "Failed");
            // Codes originate from worker PublicErrorCode. Never expose LastValidationReason or exception text.
            if (code.Length > 100 || code.Any(c => !(c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')))
                code = "MEDIA_GENERATION_FAILED";
            issues.Add(new(scene.Id, scene.SceneIndex, asset.Id, asset.Type.ToString(), target.Value, index + 1,
                status, code, asset.AttemptCount, task?.NextAttemptAt ?? (!image ? branch?.NextAttemptAt : null)));
        }
        return issues.OrderBy(x => x.SceneIndex).ThenBy(x => x.Type).ThenBy(x => x.ItemNumber).ToArray();
    }
}
