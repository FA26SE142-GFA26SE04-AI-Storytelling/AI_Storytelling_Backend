using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.ReadingSessions.Services;

public sealed partial class ChildStorytellingService
{
    private static readonly StorytellingWakeCheckDto NotAddressed = new(false, false, null, null);

    /// <summary>
    /// Rảnh tay: cho biết đoạn vừa nghe có gọi "Tale ơi" không, truyện vẫn kể trong lúc chờ. Đoạn nói có thể là của người
    /// khác trong phòng nên không ghi nhật ký, không trả chữ nghe được về trình duyệt và không lưu gì.
    /// </summary>
    public async Task<StorytellingWakeCheckDto> CheckWakeWordAsync(
        int childProfileId, int sessionId, byte[] audio, CancellationToken ct = default)
    {
        EnsureEnabled();
        if (audio.Length > ReadAloudPolicy.MaxAudioBytes)
            throw new BadRequestException(ReadAloudPolicy.AudioTooLargeMessage);

        var session = await RequireActiveSessionAsync(childProfileId, sessionId, ct);
        await RequireHandsFreeAsync(childProfileId, session, ct);
        var versionId = session.StoryVersionId ?? throw new ForbiddenException(ChildReadingPolicy.StoryUnavailableMessage);
        var package = _storytellingPackages is null ? null
            : await _storytellingPackages.LoadApprovedForVersionAsync(session.StoryId, versionId, ct);
        if (package is null) throw new ForbiddenException(StorytellingConversationOptions.DisabledMessage);
        if (audio.Length == 0 || _wakePhraseRecognizer is null) return NotAddressed;

        string transcript;
        try
        {
            transcript = await _wakePhraseRecognizer.TranscribeAsync(audio, StorytellingWakeWord.PhraseHints, ct);
        }
        catch (SpeechRecognitionUnavailableException)
        {
            return NotAddressed;
        }

        // Phụ huynh có thể vừa tắt giọng nói hoặc phiên vừa bị dừng trong lúc chờ nhận dạng.
        session = await RequireActiveSessionAsync(childProfileId, sessionId, ct);
        await RequireHandsFreeAsync(childProfileId, session, ct);

        var match = StorytellingWakeWord.Match(transcript);
        if (!match.Addressed) return NotAddressed;
        if (match.HasQuestion) return new StorytellingWakeCheckDto(true, true, null, null);

        // Gói duyệt trước khi có tính năng này thì chưa có câu "Tale nghe đây": màn đọc dùng tiếng báo.
        var prompt = package.Items.FirstOrDefault(item => item.PartKey == StorytellingAudioCatalog.Wake
                                                          && !string.IsNullOrWhiteSpace(item.AudioStoragePath));
        if (prompt is null) return new StorytellingWakeCheckDto(true, false, null, null);
        var signed = await SignItemAsync(prompt, ct);
        return new StorytellingWakeCheckDto(true, false, signed.Text, signed.AudioUrl);
    }

    private async Task RequireHandsFreeAsync(int childProfileId, ReadingSession session, CancellationToken ct)
    {
        await RequireVoicePermissionAsync(childProfileId, StorytellingInitiators.Child, ct);
        var settings = await LoadStorytellingSettingsAsync(childProfileId, ct);
        if (!settings.ConversationEnabled) throw new ForbiddenException(StorytellingConversationOptions.DisabledMessage);
        if (settings.VoiceInputMode != StorytellingVoiceInputMode.HandsFree || settings.BedtimeMode
            || await IsListenOnlyAsync(session, ct))
            throw new ForbiddenException(ReadAloudPolicy.VoiceOffMessage);
    }
}
