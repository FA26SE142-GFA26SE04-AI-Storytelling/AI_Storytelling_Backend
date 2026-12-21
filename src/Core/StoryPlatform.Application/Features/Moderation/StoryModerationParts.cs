using System.Text.Json;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.CreatorAuthoring.Services;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation;

/// <summary>
/// Chuẩn hóa và kiểm tra danh sách phần nội dung vi phạm hoặc cần chỉnh sửa do Moderator chỉ định.
/// </summary>
public static class StoryModerationParts
{
    public const string Input = "input";
    public const string Content = "content";
    public const string Cover = "cover";
    public const string Illustration = "illustration";
    public const string Audio = "audio";

    public static readonly IReadOnlyList<string> All =
    [
        Input,
        Content,
        Cover,
        Illustration,
        Audio
    ];

    private static readonly HashSet<string> ValidSet = new(All, StringComparer.Ordinal);

    public static List<string> NormalizeAndValidate(IEnumerable<string>? parts, bool required = true)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (parts != null)
        {
            foreach (var raw in parts)
            {
                var normalized = raw?.Trim().ToLowerInvariant() ?? string.Empty;
                if (normalized.Length == 0 || !ValidSet.Contains(normalized))
                {
                    throw new BadRequestException("MODERATION_DECISION_INVALID");
                }
                if (seen.Add(normalized))
                {
                    result.Add(normalized);
                }
            }
        }

        if (required && result.Count == 0)
        {
            throw new BadRequestException("MODERATION_DECISION_INVALID");
        }

        return result;
    }

    public static List<string> FromChangeParts(IEnumerable<ChangeRequestPartDto>? parts)
    {
        if (parts == null) return [];
        var mapped = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in parts)
        {
            var partType = part.PartType?.Trim().ToLowerInvariant() ?? string.Empty;
            var mappedPart = partType switch
            {
                PublicReviewRequirements.SceneImagePart => Illustration,
                PublicReviewRequirements.SceneAudioPart => Audio,
                PublicReviewRequirements.SceneTextPart
                    or PublicReviewRequirements.QuizPart
                    or PublicReviewRequirements.VocabularyPart
                    or PublicReviewRequirements.ListeningPart
                    or PublicReviewRequirements.MetadataPart => Content,
                PublicReviewRequirements.CoverPart => Cover,
                _ => null
            };
            if (mappedPart != null && seen.Add(mappedPart))
            {
                mapped.Add(mappedPart);
            }
        }
        return mapped;
    }

    public static string? Serialize(IEnumerable<string>? parts)
    {
        var normalized = NormalizeAndValidate(parts, required: false);
        return normalized.Count == 0 ? null : JsonSerializer.Serialize(normalized);
    }

    public static List<string> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            var items = JsonSerializer.Deserialize<List<string>>(json);
            if (items == null) return [];
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var raw in items)
            {
                var normalized = raw?.Trim().ToLowerInvariant() ?? string.Empty;
                if (ValidSet.Contains(normalized) && seen.Add(normalized))
                {
                    result.Add(normalized);
                }
            }
            return result;
        }
        catch (JsonException)
        {
            return [];
        }
    }
}

public static class StoryModerationPolicy
{
    public static bool IsReadingMediaOnly(Story story) =>
        story is { Scope: StoryScope.Creator, OutputMode: StoryOutputMode.ReadingMediaOnly }
        && !CreatorManualListeningService.UsesLegacyListening(story);

    public static void VerifyReadingMediaOnlyDecision(Story story, bool verified, IEnumerable<ChangeRequestPartDto>? parts = null)
    {
        if (!IsReadingMediaOnly(story)) return;
        if (parts?.Any(part => part.PartType?.Trim().ToLowerInvariant() is
            PublicReviewRequirements.QuizPart or PublicReviewRequirements.VocabularyPart or PublicReviewRequirements.ListeningPart) == true)
            throw new BadRequestException("READING_MEDIA_ONLY_LEARNING_NOT_APPLICABLE");
        if (!verified)
            throw new BadRequestException("READING_MEDIA_ONLY_DECISION_VERIFICATION_REQUIRED");
    }

    /// <summary>
    /// Phân biệt truyện bị Moderator gỡ &amp; khóa (gồm cả dữ liệu archive cũ) với bản nháp AI do Creator tự từ chối.
    /// </summary>
    public static bool IsRemovedAndLocked(Story story) =>
        story.ModerationOutcome == StoryModerationOutcome.RemoveAndLock
        || story.ArchivedAt != null
        || (story.Status == StoryStatus.Rejected && story.ArchivedReason != null);
}

/// <summary>
/// Danh mục lý do Moderator chọn khi Từ chối &amp; khóa truyện (tách biệt với phần cần sửa của Yêu cầu sửa).
/// </summary>
public static class StoryRejectionReasons
{
    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        ["idea_deviation"] = "Lệch lạc về ý tưởng",
        ["education_message"] = "Sai lệch thông điệp giáo dục",
        ["severe_violence"] = "Bạo lực nghiêm trọng",
        ["sexual_content"] = "Nội dung tình dục không phù hợp",
        ["dangerous_behavior"] = "Kích động hành vi nguy hiểm",
        ["self_harm"] = "Cổ súy tự làm hại bản thân",
        ["discrimination_hate"] = "Phân biệt đối xử và thù ghét",
        ["bullying_abuse"] = "Cổ súy bắt nạt và xâm hại",
        ["psychological_impact"] = "Nội dung gây ảnh hưởng tâm lý",
        ["misinformation"] = "Thông tin sai lệch nghiêm trọng",
        ["social_vices"] = "Cổ súy tệ nạn xã hội",
        ["privacy_child_exploitation"] = "Xâm phạm quyền riêng tư và lợi dụng trẻ em"
    };

    /// <summary>
    /// 10 mã lý do cho mục lỗi mức An toàn. Khác tập <c>SafetyCodes</c> (7 mã, dùng phân loại lý do gỡ-và-khóa):
    /// thêm psychological_impact, misinformation, social_vices. idea_deviation và education_message chỉ dành cho mức Nhẹ.
    /// </summary>
    public static readonly IReadOnlySet<string> FindingSafetyCodes = new HashSet<string>(StringComparer.Ordinal)
    {
        "severe_violence", "sexual_content", "dangerous_behavior", "self_harm", "discrimination_hate",
        "bullying_abuse", "psychological_impact", "misinformation", "social_vices", "privacy_child_exploitation"
    };

    /// <summary>Lý do gây hại trực tiếp cho trẻ: gỡ theo SafetyConcern (đóng phiên đọc, gỡ khỏi lộ trình).</summary>
    private static readonly HashSet<string> SafetyCodes =
    [
        "severe_violence", "sexual_content", "dangerous_behavior", "self_harm",
        "discrimination_hate", "bullying_abuse", "privacy_child_exploitation"
    ];

    /// <summary>Phân loại gỡ suy từ các lý do đã chọn: có lý do an toàn thì SafetyConcern, còn lại Inappropriate.</summary>
    public static ArchivedReason ArchiveReasonFor(IEnumerable<string> reasons) =>
        reasons.Any(SafetyCodes.Contains) ? ArchivedReason.SafetyConcern : ArchivedReason.Inappropriate;

    public static List<string> NormalizeAndValidate(IEnumerable<string>? reasons)
    {
        var result = new List<string>();
        foreach (var raw in reasons ?? [])
        {
            var code = raw?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!Labels.ContainsKey(code))
            {
                throw new BadRequestException("MODERATION_DECISION_INVALID");
            }
            if (!result.Contains(code))
            {
                result.Add(code);
            }
        }

        if (result.Count == 0)
        {
            throw new BadRequestException("Phải chọn ít nhất một lý do khi Từ chối.");
        }

        return result;
    }
}
