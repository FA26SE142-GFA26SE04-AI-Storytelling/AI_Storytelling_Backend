using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Domain.Entities;

/// <summary>
/// Một tương tác lúc nghe gắn vào cuối một đoạn văn của version đã chốt.
/// Cột không thuộc Type phải để null; ListeningInteractionRules kiểm tra khi ghi.
/// </summary>
public class ListeningInteraction : BaseEntity
{
    public int? ParentStoryPackageId { get; set; }

    public int StoryVersionId { get; set; }
    public virtual StoryVersion? StoryVersion { get; set; }

    public ListeningInteractionType Type { get; set; }
    /// <summary>Exact target age. Legacy untagged rows are never served to children.</summary>
    public int? TargetAge { get; set; }
    /// <summary>Missing Vietnamese letter unit in CharacterName, indexed from zero.</summary>
    public int? BlankIndex { get; set; }
    public string? TargetLabel { get; set; }
    public string? HotspotJson { get; set; }
    /// <summary>Số lần Google trả lời mà không có khung dùng được trên tranh <see cref="HotspotMissAssetId"/>.</summary>
    public int HotspotMisses { get; set; }
    public int? HotspotMissAssetId { get; set; }
    /// <summary>Đồ vật hoặc tranh đã đổi (hoặc đã tìm thấy): đếm lại từ đầu.</summary>
    public void ResetHotspotMisses() => (HotspotMisses, HotspotMissAssetId) = (0, null);
    public string? AcceptedOrdersJson { get; set; }
    public string? RelationsJson { get; set; }
    public string? LayoutJson { get; set; }
    /// <summary>Vị trí ký tự kết thúc của đoạn neo trong StoryVersion.Content.</summary>
    public int AnchorOffset { get; set; }
    /// <summary>Null tới khi Phase 5 gắn scene.</summary>
    public int? StorySceneId { get; set; }
    public virtual StoryScene? StoryScene { get; set; }

    public CheckpointKind? Kind { get; set; }
    public string? Prompt { get; set; }
    public string? SourceQuote { get; set; }
    public int? SourceStart { get; set; }
    public int? SourceEnd { get; set; }
    public string? CharacterName { get; set; }
    public string? HiddenWord { get; set; }
    public string? Hint { get; set; }
    /// <summary>PicturePrediction: vị trí kết thúc của đoạn có đáp án.</summary>
    public int? RevealOffset { get; set; }
    public string? Explanation { get; set; }
    public string? MatchFeedback { get; set; }
    public string? NoMatchFeedback { get; set; }
    public string? WaitFeedback { get; set; }
}
