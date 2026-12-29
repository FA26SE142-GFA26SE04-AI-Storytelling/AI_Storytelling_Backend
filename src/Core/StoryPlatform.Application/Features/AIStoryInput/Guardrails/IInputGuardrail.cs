namespace StoryPlatform.Application.Features.AIStoryInput.Guardrails;

public interface IInputGuardrail
{
    Task<InputGuardrailResult> CheckAsync(InputGuardrailRequest request, CancellationToken cancellationToken = default);
}

public sealed record InputGuardrailRequest(
    string Topic,
    IReadOnlyList<string> Characters,
    string? Setting,
    string Lesson,
    IReadOnlyList<string> BlockedTerms,
    IReadOnlyList<string> RestrictedTerms,
    /// <summary>Chủ đề người dùng tự nhập ở ô Thể loại; tên có sẵn trong danh mục không cần gửi vào đây.</summary>
    string? CustomGenre = null);

public enum InputGuardrailDecision
{
    Allow,
    Block,
    Inconclusive,
    Error
}

public sealed record InputGuardrailResult(
    InputGuardrailDecision Decision,
    string ReasonCode,
    string FallbackMessage,
    bool CanRetry,
    string CheckVersion);
