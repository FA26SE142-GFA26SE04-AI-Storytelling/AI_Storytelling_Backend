namespace StoryPlatform.Application.Features.ReadingSessions.Interfaces;

public interface IChildStorytellingService
{
    Task<StorytellingInteractResponseDto> InteractAsync(
        int childProfileId, int sessionId, StorytellingInteractRequestDto request, CancellationToken ct = default);

    Task<StorytellingInteractResponseDto> InteractVoiceAsync(
        int childProfileId, int sessionId, StorytellingVoiceInteractRequest request, CancellationToken ct = default);

    /// <summary>Chế độ rảnh tay: đoạn bé (hoặc người trong phòng) vừa nói có gọi "Tale ơi" không. <paramref name="afterReplay"/>: Tale vừa
    /// kể lại một đoạn theo lời bé, nên yêu cầu rõ ràng cho người kể được nhận dù không nghe ra tên.</summary>
    Task<StorytellingWakeCheckDto> CheckWakeWordAsync(
        int childProfileId, int sessionId, byte[] audio, bool afterReplay = false, CancellationToken ct = default);

    /// <summary>Bé kể lại truyện vừa đọc xong: trả mức nhớ truyện, lời khen và gợi ý đoạn còn thiếu. Không lưu âm thanh hay lời kể.</summary>
    Task<StorytellingRetellDto> HearRetellAsync(
        int childProfileId, int sessionId, StorytellingRetellRequest request, CancellationToken ct = default);

    Task<StorytellingPreferencesDto> UpdatePreferencesAsync(
        int childProfileId, int sessionId, UpdateStorytellingPreferencesRequestDto request, CancellationToken ct = default);
}
