using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ContentGeneration.Services;
using StoryPlatform.Application.Features.CreatorAssistance;
using StoryPlatform.Application.Features.StoryReview.DTOs;
using StoryPlatform.Contracts.AI.CreatorAssistance;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.StoryReview.Services;

/// <summary>Sửa một đoạn bằng AI và dữ liệu đầu vào để sinh lại học liệu.</summary>
public sealed partial class StoryReviewService
{
    private const int MaxInstructionLength = 2000;
    private const int MaxTrialCharacters = 10_000;

    /// <summary>AI đọc cả truyện làm ngữ cảnh nhưng chỉ trả phần thay cho đoạn được chọn.</summary>
    private async Task<string> RewriteSelectionAsync(Story story, StoryVersion version, PartialEditRequestDto input, string selectedText,
        CancellationToken ct)
    {
        var instruction = input.Instruction.Trim();
        if (instruction.Length > MaxInstructionLength)
            throw new BadRequestException("Yêu cầu sửa dài quá 2.000 ký tự. Bạn viết ngắn lại nhé.");
        var content = version.Content ?? string.Empty;
        if (selectedText.Trim().Length == content.Trim().Length)
            throw new BadRequestException("Bạn chọn một đoạn thôi nhé, không chọn cả truyện.");
        if (selectedText.Length > MaxTrialCharacters) throw new BadRequestException("Đoạn chọn quá dài. Bạn chọn đoạn ngắn hơn nhé.");
        if (string.IsNullOrWhiteSpace(selectedText)) throw new BadRequestException("A valid text selection and edit instruction are required.");

        var snapshot = new EditorSnapshot(version.Title, content);
        var target = new AssistanceTarget("selection", input.Selection.Start, selectedText.Length);
        try { AssistanceValidation.ValidateTarget("SupportSelection", snapshot, target); }
        catch (ArgumentException)
        {
            throw new BadRequestException("Đoạn bạn chọn không còn khớp với nội dung truyện hiện tại. Bạn tải lại trang rồi chọn lại nhé.");
        }
        if (_assistance is null) throw new ConflictException("AI_EDIT_NOT_CONFIGURED");

        var parameters = await AcceptedStoryParametersAsync(story.Id, ct);
        var request = new AssistanceAiRequest
        {
            Mode = "Trial", EntryPoint = "SupportSelection", Snapshot = snapshot, Target = target, Goal = instruction, ConfirmedDirection = instruction,
            Language = story.Language, AgeBand = LearningItemGenerator.IsOlderBand(story.AgeBand) ? "9-10" : "6-8",
            // Đoạn sửa vẫn dùng đúng tên nhân vật/bối cảnh đã duyệt; truyện không qua ô nhập thì để rỗng.
            Constraints = new(Limited([.. parameters?.Characters ?? [], parameters?.Setting]), Limited(parameters?.ExcludedCharacters ?? [])),
            ChildPolicy = story.Scope == StoryScope.Creator ? null : await ChildPolicyAsync(story, ct),
            MaximumTrialCharacters = Math.Clamp(selectedText.Length * 3, 600, MaxTrialCharacters)
        };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(PartialEditTimeout);
        string text;
        try
        {
            var result = await _assistance.GenerateAsync(request, timeout.Token).WaitAsync(timeout.Token);
            text = AssistanceValidation.ValidateResult(request, result).Patch?.Text.Trim() ?? string.Empty;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new AssistanceException("AI_TIMEOUT", 504); }
        catch (Exception ex) when (ex is ArgumentException or System.Text.Json.JsonException) { throw new AssistanceException("AI_OUTPUT_INVALID", 502); }
        // Đề xuất rỗng mà áp dụng thì sẽ xoá mất đoạn được chọn.
        if (text.Length == 0) throw new AssistanceException("AI_OUTPUT_INVALID", 502);

        // Giữ khoảng trắng và xuống dòng ở hai đầu đoạn gốc để không dính vào đoạn bên cạnh.
        var body = selectedText.Trim();
        var start = selectedText.IndexOf(body, StringComparison.Ordinal);
        return selectedText[..start] + text + selectedText[(start + body.Length)..];
    }

    private static string[] Limited(IEnumerable<string?> values) => values.Where(x => !string.IsNullOrWhiteSpace(x))
        .Select(x => x!.Trim()).Select(x => x.Length > 500 ? x[..500] : x).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToArray();

    private async Task<AssistanceChildPolicy?> ChildPolicyAsync(Story story, CancellationToken ct)
    {
        // Truyện chung lấy mức chặt nhất của cả nhóm, giống lúc tạo truyện; truyện một bé chỉ có một chính sách.
        var policies = await AudiencePoliciesAsync(story, ct);
        if (policies.Count == 0) return null;
        var readingLevels = new List<int?>();
        foreach (var childId in StoryPlatform.Application.Common.ParentStoryContext.AudienceChildIds(story))
            readingLevels.Add((await _unitOfWork.Repository<LearningProfile>().FirstOrDefaultAsync(
                x => x.ChildProfileId == childId && !x.IsDeleted, cancellationToken: ct))?.ReadingLevel);
        var policyIds = policies.Select(policy => policy.Id).ToList();
        var rules = await _unitOfWork.Repository<SafetyPolicyCategory>().FindAsync(
            x => policyIds.Contains(x.SafetyPolicyId) && !x.IsDeleted, cancellationToken: ct);
        var categories = await _unitOfWork.Repository<ContentCategory>().FindAsync(x => x.IsActive && !x.IsDeleted, cancellationToken: ct);
        string[] Terms(PolicyRule rule) => categories.Where(c => rules.Any(r => r.ContentCategoryId == c.Id && r.Rule == rule))
            .OrderBy(c => c.Id).Select(c => c.Code + ": " + c.DisplayName).ToArray();
        return new(policies.Min(policy => policy.MaxStoryLength), readingLevels.Min(), Terms(PolicyRule.Blocked), Terms(PolicyRule.Restricted),
            policies.Max(policy => policy.ReadabilityScoreThreshold), policies.Max(policy => policy.SafetyScoreThreshold));
    }

    private async Task<LearningItemSource> LearningSourceAsync(Story story, StoryVersion version, CancellationToken ct)
    {
        var learning = story.Scope == StoryScope.Creator ? null : await _unitOfWork.Repository<LearningProfile>().FirstOrDefaultAsync(
            x => x.ChildProfileId == story.ChildProfileId && !x.IsDeleted, cancellationToken: ct);
        return new(version.Title, version.Lesson, version.Content ?? string.Empty, story.AgeBand, learning?.ReadingLevel ?? story.ReadingLevel,
            story.Language, learning?.ComprehensionGoal, await LearningSafetyText.BlockedTermsAsync(_unitOfWork, story, ct));
    }
}
