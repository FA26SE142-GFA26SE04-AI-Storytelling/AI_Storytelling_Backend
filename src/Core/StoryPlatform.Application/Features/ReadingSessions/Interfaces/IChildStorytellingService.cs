namespace StoryPlatform.Application.Features.ReadingSessions.Interfaces;

public interface IChildStorytellingService
{
    Task<StorytellingInteractResponseDto> InteractAsync(
        int childProfileId, int sessionId, StorytellingInteractRequestDto request, CancellationToken ct = default);

    Task<StorytellingInteractResponseDto> InteractVoiceAsync(
        int childProfileId, int sessionId, StorytellingVoiceInteractRequest request, CancellationToken ct = default);

    /// <summary>Chế độ rảnh tay: đoạn bé (hoặc người trong phòng) vừa nói có gọi "Tale ơi" không.</summary>
    Task<StorytellingWakeCheckDto> CheckWakeWordAsync(
        int childProfileId, int sessionId, byte[] audio, CancellationToken ct = default);

    Task<StorytellingPreferencesDto> UpdatePreferencesAsync(
        int childProfileId, int sessionId, UpdateStorytellingPreferencesRequestDto request, CancellationToken ct = default);
}
