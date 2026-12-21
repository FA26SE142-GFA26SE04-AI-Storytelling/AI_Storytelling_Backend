using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.ReadingSessions;

public sealed record StorytellingAudioSpec(
    string PartKey,
    string Kind,
    string Intent,
    string? CueId,
    string Text,
    double? TriggerRatio,
    int? TimeoutMs,
    IReadOnlyList<string>? MatchPhrases = null,
    string Origin = StorytellingAudioCatalog.OriginTemplate);

/// <summary>
/// Danh mục lời mời chủ động và phản hồi kể chuyện bám sát nội dung chuẩn của từng cảnh.
/// </summary>
public static partial class StorytellingAudioCatalog
{
    /// <summary>Mở đầu câu "giải thích" dự phòng, chỉ chép lại đoạn truyện.</summary>
    public const string CopiedExplainPrefix = "Ở cảnh này:";

    public const int SchemaVersion = 1;
    public const double DefaultTriggerRatio = 0.55;
    public const int DefaultTimeoutMs = 7000;
    public const int MinSceneLengthForProactiveCue = 60;

    public const string Invite = "st:invite";
    public const string Agree = "st:agree";
    public const string Decline = "st:decline";
    public const string Afraid = "st:afraid";
    public const string Recap = "st:recap";
    public const string Explain = "st:explain";
    public const string Fallback = "st:fallback";
    public const string FallbackNoAnswer = "st:fallback-no-answer";
    public const string FallbackFuture = "st:fallback-future";
    /// <summary>Người kể đáp khi bé chỉ gọi "Tale ơi" (rảnh tay); một mục cho cả truyện, nằm ở cảnh đầu.</summary>
    public const string Wake = "st:wake";
    public const string WakeText = "Tale nghe đây, em hỏi đi!";
    /// <summary>Hỏi–đáp do AI soạn hoặc người tạo tự viết: st:qa1, st:qa2…</summary>
    public const string QuestionPrefix = "st:qa";
    /// <summary>Giới thiệu nhân vật do AI soạn: st:char1..st:char3.</summary>
    public const string CharacterPrefix = "st:char";
    public const string OriginAi = "ai";
    public const string OriginTemplate = "template";
    /// <summary>Câu hỏi–đáp người tạo tự viết.</summary>
    public const string OriginManual = "manual";

    public const string KindInvitation = "Invitation";
    public const string KindResponse = "Response";

    public static readonly IReadOnlyList<string> DefaultProactiveAcceptedIntents =
    [
        StorytellingIntents.Agree,
        StorytellingIntents.Afraid,
        StorytellingIntents.Decline,
        StorytellingIntents.SlowDown,
        StorytellingIntents.Repeat,
        StorytellingIntents.Skip
    ];

    [GeneratedRegex(@"(?<=[.!?…])\s+", RegexOptions.CultureInvariant)]
    private static partial Regex SentenceSplitRegex();

    /// <summary>
    /// Phần cảnh trẻ đã nghe lúc lời mời phát (tại <see cref="DefaultTriggerRatio"/> độ dài): chỉ gồm các câu trọn vẹn
    /// kết thúc trước điểm đó. Không có câu nào trọn vẹn thì trả chuỗi rỗng.
    /// </summary>
    public static string TextBeforeInvite(string? sceneText)
    {
        var text = (sceneText ?? string.Empty).ReplaceLineEndings(" ").Trim();
        if (text.Length == 0) return string.Empty;
        var limit = text.Length * DefaultTriggerRatio;
        var kept = new List<string>();
        var consumed = 0;
        foreach (var sentence in SentenceSplitRegex().Split(text))
        {
            var start = text.IndexOf(sentence, consumed, StringComparison.Ordinal);
            var end = start + sentence.Length;
            if (end > limit || !".!?…".Contains(sentence[^1])) break;
            kept.Add(sentence);
            consumed = end;
        }

        return string.Join(' ', kept);
    }

    public static string ComputeSourceTextHash(string? sceneText)
    {
        var normalized = (sceneText ?? string.Empty).ReplaceLineEndings("\n").Trim();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    public static string? PartKeyForIntent(string intent) => intent switch
    {
        StorytellingIntents.Agree => Agree,
        StorytellingIntents.Decline => Decline,
        StorytellingIntents.Afraid => Afraid,
        StorytellingIntents.Recap => Recap,
        StorytellingIntents.Explain => Explain,
        StorytellingIntents.Unknown => Fallback,
        StorytellingIntents.FutureSpoiler => FallbackFuture,
        _ => null
    };

    public static string FallbackText(string partKey) => partKey switch
    {
        FallbackNoAnswer => "Mình chưa có lời đáp cho câu này. Em có thể hỏi về một chi tiết vừa nghe, hoặc mình nghe tiếp nhé.",
        FallbackFuture => "Chi tiết này chưa được kể tới. Mình nghe tiếp để cùng khám phá nhé.",
        _ => "Mình chưa nghe rõ lời em nói. Em có thể thử nói lại hoặc mình nghe tiếp nhé."
    };

    public static string BuildItemId(int sceneIndex, string partKey) =>
        $"s{sceneIndex}-{partKey.Replace("st:", string.Empty, StringComparison.Ordinal)}";

    /// <summary>Chỉ mục hỏi–đáp và nhân vật (do AI soạn) được người tạo xoá; các mục còn lại là bắt buộc.</summary>
    public static bool IsDeletablePart(string partKey) =>
        IsNumberedPart(partKey, QuestionPrefix) || IsNumberedPart(partKey, CharacterPrefix);

    public static bool IsQuestionPart(string partKey) => IsNumberedPart(partKey, QuestionPrefix);
    public static bool IsCharacterPart(string partKey) => IsNumberedPart(partKey, CharacterPrefix);

    private static bool IsNumberedPart(string partKey, string prefix) =>
        partKey.Length > prefix.Length
        && partKey.StartsWith(prefix, StringComparison.Ordinal)
        && partKey[prefix.Length..].All(char.IsAsciiDigit);

    public static IReadOnlyList<StorytellingAudioSpec> BuildPartsForScene(
        StoryScene scene, IReadOnlyList<StorySegment> sceneSegments, bool hasLearningInteraction) =>
        BuildPartsForScene(scene, sceneSegments, hasLearningInteraction, null);

    /// <summary>
    /// Dựng các mục của một cảnh. Có nội dung AI (đã qua <see cref="StorytellingResponseValidator"/>) thì dùng cho
    /// lời mời / tóm tắt / giải thích và thêm hỏi–đáp, nhân vật; trường nào trống thì dùng câu mẫu.
    /// </summary>
    public static IReadOnlyList<StorytellingAudioSpec> BuildPartsForScene(
        StoryScene scene, IReadOnlyList<StorySegment> sceneSegments, bool hasLearningInteraction,
        AuthoredSceneResponses? authored)
    {
        var orderedText = sceneSegments.Count > 0
            ? string.Join(' ', sceneSegments.OrderBy(s => s.SegmentOrder).Select(s => s.TextContent.Trim()))
            : scene.SceneText.Trim();
        var recapExcerpt = BuildExcerpt(orderedText, 180);
        var explainExcerpt = BuildLeadExcerpt(orderedText, 180);
        var cueId = $"scene-{scene.SceneIndex}-cue";

        var list = new List<StorytellingAudioSpec>();
        if (!hasLearningInteraction && scene.SceneText.Trim().Length >= MinSceneLengthForProactiveCue)
        {
            list.Add(new StorytellingAudioSpec(
                Invite,
                KindInvitation,
                "INVITE",
                cueId,
                authored?.Invite ?? "Đoạn này thú vị không em? Em muốn nghe tiếp hay có điều gì muốn hỏi người kể không?",
                DefaultTriggerRatio,
                DefaultTimeoutMs,
                Origin: authored?.Invite is null ? OriginTemplate : OriginAi));
            list.Add(new StorytellingAudioSpec(
                Agree,
                KindResponse,
                StorytellingIntents.Agree,
                cueId,
                "Tuyệt quá! Mình cùng nghe tiếp xem chuyện gì xảy ra nhé.",
                null,
                null));
            list.Add(new StorytellingAudioSpec(
                Decline,
                KindResponse,
                StorytellingIntents.Decline,
                cueId,
                "Không sao đâu, mình cứ nhẹ nhàng nghe tiếp câu chuyện nhé.",
                null,
                null));
            list.Add(new StorytellingAudioSpec(
                Afraid,
                KindResponse,
                StorytellingIntents.Afraid,
                cueId,
                "Đừng lo nhé, có người kể ở bên em rồi. Mình nghe tiếp thật êm ái nha.",
                null,
                null));
        }

        if (authored?.Recap is { } aiRecap)
        {
            list.Add(new StorytellingAudioSpec(Recap, KindResponse, StorytellingIntents.Recap, null, aiRecap, null, null,
                Origin: OriginAi));
        }
        else if (!string.IsNullOrWhiteSpace(recapExcerpt))
        {
            list.Add(new StorytellingAudioSpec(
                Recap,
                KindResponse,
                StorytellingIntents.Recap,
                null,
                $"Trong đoạn em vừa nghe: {recapExcerpt}",
                null,
                null));
        }

        if (authored?.Explain is { } aiExplain)
        {
            list.Add(new StorytellingAudioSpec(Explain, KindResponse, StorytellingIntents.Explain, null, aiExplain, null, null,
                Origin: OriginAi));
        }
        else if (!string.IsNullOrWhiteSpace(explainExcerpt))
        {
            list.Add(new StorytellingAudioSpec(
                Explain,
                KindResponse,
                StorytellingIntents.Explain,
                null,
                $"{CopiedExplainPrefix} {explainExcerpt}",
                null,
                null));
        }

        if (authored is not null)
        {
            for (var i = 0; i < authored.Questions.Count; i++)
            {
                var question = authored.Questions[i];
                list.Add(new StorytellingAudioSpec($"{QuestionPrefix}{i + 1}", KindResponse, StorytellingIntents.Explain,
                    null, question.Answer, null, null, question.Phrasings.ToArray(), OriginAi));
            }

            for (var i = 0; i < authored.NewCharacters.Count; i++)
            {
                var character = authored.NewCharacters[i];
                list.Add(new StorytellingAudioSpec($"{CharacterPrefix}{i + 1}", KindResponse, StorytellingIntents.CharacterInfo,
                    null, character.Intro, null, null, new[] { character.Name }.Concat(character.Aliases).ToArray(), OriginAi));
            }
        }

        if (scene.SceneIndex == 0)
            list.Add(new StorytellingAudioSpec(Wake, KindResponse, StorytellingIntents.Listen, null, WakeText, null, null));
        list.Add(new StorytellingAudioSpec(FallbackNoAnswer, KindResponse, StorytellingIntents.Unknown,
            null, FallbackText(FallbackNoAnswer), null, null));
        list.Add(new StorytellingAudioSpec(FallbackFuture, KindResponse, StorytellingIntents.FutureSpoiler,
            null, FallbackText(FallbackFuture), null, null));
        list.Add(new StorytellingAudioSpec(
            Fallback,
            KindResponse,
            StorytellingIntents.Unknown,
            null,
            FallbackText(Fallback),
            null,
            null));

        return list;
    }

    private static string BuildExcerpt(string text, int maxLength)
    {
        var sentences = SplitSentences(text);
        if (sentences.Length == 0) return string.Empty;
        var tail = sentences.Length <= 2 ? string.Join(' ', sentences) : string.Join(' ', sentences[^2..]);
        return Truncate(tail, maxLength);
    }

    private static string BuildLeadExcerpt(string text, int maxLength)
    {
        var sentences = SplitSentences(text);
        if (sentences.Length == 0) return string.Empty;
        var head = sentences.Length <= 2 ? string.Join(' ', sentences) : string.Join(' ', sentences[..2]);
        return Truncate(head, maxLength);
    }

    private static string[] SplitSentences(string text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : SentenceSplitRegex().Split(text.ReplaceLineEndings(" ").Trim())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .ToArray();

    private static string Truncate(string text, int maxLength)
    {
        if (text.Length <= maxLength) return text;
        var cut = text.LastIndexOf(' ', maxLength - 1);
        return (cut > maxLength / 2 ? text[..cut] : text[..(maxLength - 1)]).TrimEnd() + "…";
    }
}
