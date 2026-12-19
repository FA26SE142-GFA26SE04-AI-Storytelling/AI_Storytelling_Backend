using System.Text.RegularExpressions;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ContentGeneration.Services;

/// <summary>Kiểm tra chữ của học liệu trước khi lưu: không chứa từ bị chặn, email hay số điện thoại.</summary>
public static partial class LearningSafetyText
{
    [GeneratedRegex(@"\b[\w.%+-]+@[\w.-]+\.[A-Za-z]{2,}\b")] private static partial Regex Email();
    [GeneratedRegex(@"(?<!\d)(?:\+?84|0)(?:[ .-]?\d){9,10}(?!\d)")] private static partial Regex Phone();

    public static bool IsAllowed(string text, IEnumerable<string> blockedTerms) =>
        !blockedTerms.Any(term => LearningArtifactGrounding.ContainsTerm(text, term)) && !Email().IsMatch(text) && !Phone().IsMatch(text);

    /// <summary>
    /// Từ bị chặn áp dụng cho truyện: truyện phụ huynh theo chính sách an toàn của bé (chặn và hạn chế),
    /// truyện nhà sáng tạo theo các chủ đề hệ thống chặn cho nhóm tuổi.
    /// </summary>
    public static async Task<IReadOnlyList<string>> BlockedTermsAsync(IUnitOfWork uow, Story story, CancellationToken ct)
    {
        var categories = await uow.Repository<ContentCategory>().FindAsync(x => x.IsActive && !x.IsDeleted, cancellationToken: ct);
        IEnumerable<ContentCategory> blocked;
        if (story.Scope == StoryScope.Creator)
        {
            var band = LearningItemGenerator.IsOlderBand(story.AgeBand) ? "Age_9_10" : "Age_6_8";
            blocked = categories.Where(x => x.DefaultBlockedAgeBands.Contains(band));
        }
        else
        {
            var policy = await uow.Repository<SafetyPolicy>().FirstOrDefaultAsync(
                x => x.ChildProfileId == story.ChildProfileId && !x.IsDeleted, cancellationToken: ct);
            if (policy is null) return [];
            var rules = await uow.Repository<SafetyPolicyCategory>().FindAsync(
                x => x.SafetyPolicyId == policy.Id && !x.IsDeleted && (x.Rule == PolicyRule.Blocked || x.Rule == PolicyRule.Restricted),
                cancellationToken: ct);
            var ids = rules.Select(x => x.ContentCategoryId).ToHashSet();
            blocked = categories.Where(x => ids.Contains(x.Id));
        }
        return blocked.SelectMany(x => new[] { x.Code, x.DisplayName }).Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
