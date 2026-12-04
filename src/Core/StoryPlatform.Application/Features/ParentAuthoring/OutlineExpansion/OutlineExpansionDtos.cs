using StoryPlatform.Contracts.AI.CreatorAssistance;
using StoryPlatform.Contracts.AI.OutlineExpansion;

namespace StoryPlatform.Application.Features.ParentAuthoring.OutlineExpansion;

public sealed record CreateOutlineExpansionRequest(string OperationId, string RevisionToken, int? BaseVersionId,
    OutlineInput Outline, string SectionKey, EditorSnapshot EditorSnapshot, int CursorIndex, string? Goal,
    AssistanceConstraints? Constraints, int? TargetChildProfileId);

public sealed record OutlineExpansionCommand(string OperationId, int ExpectedTaskRevision);

public sealed record OutlineExpansionDto(int ExpansionId, string SectionKey, string Status, int TaskRevision,
    bool IsRunning, OutlineExpansionAiResult? Result, string? ErrorCode, string? PollUrl = null);
