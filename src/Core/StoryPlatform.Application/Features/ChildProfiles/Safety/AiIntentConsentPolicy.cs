using StoryPlatform.Domain.Entities;
using StoryPlatform.Application.Features.ReadingSessions;

namespace StoryPlatform.Application.Features.ChildProfiles.Safety;

public static class AiIntentConsentPolicy
{
    /// <summary>Tăng khi đổi nội dung xin phép (kèm AI_INTENT_CONSENT_VERSION ở Frontend); đồng ý bản cũ hết hiệu lực. Bản 3: Tale nhớ tạm tối đa 10 lượt, nêu rõ Google có thể giữ dữ liệu.</summary>
    public const int CurrentVersion = 3;

    public static bool HasEffectiveVoice(SafetyPolicy policy) =>
        policy.VoiceAnswersEnabled && policy.VoiceConsentAt.HasValue
        && policy.ConsentRecorded && !ConsentPolicy.IsOutdated(policy.ConsentPolicyVersion);

    /// <summary>
    /// Đồng ý AI hiểu ý chỉ có hiệu lực khi được ghi sau lần đồng ý điều khoản chung gần nhất:
    /// phụ huynh đồng ý lại điều khoản mới thì phải bật lại AI hiểu ý (đồng ý cũ không tự sống lại).
    /// </summary>
    public static bool IsGranted(SafetyPolicy? policy, int ownerUserId) =>
        policy is { AiIntentUnderstandingEnabled: true, AiIntentConsentAt: { } aiConsentAt }
        && StorytellingSettings.Parse(policy.StorytellingSettings).AiIntentConsentVersion == CurrentVersion
        && policy.AiIntentConsentByUserId == ownerUserId && HasEffectiveVoice(policy)
        && (policy.ConsentRecordedAt is not { } consentAt || aiConsentAt >= consentAt);
}
