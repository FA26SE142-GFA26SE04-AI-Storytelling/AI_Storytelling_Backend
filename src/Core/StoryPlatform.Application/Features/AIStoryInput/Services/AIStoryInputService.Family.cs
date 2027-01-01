using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AIStoryInput.DTOs;
using StoryPlatform.Application.Features.AIStoryInput.Models;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AIStoryInput.Services;

public sealed partial class AIStoryInputService
{
    private async Task<Story> LoadFamilyDraftAsync(int userId, int storyId, IReadOnlyList<int> childProfileIds, CancellationToken ct)
    {
        var story = await _unitOfWork.Repository<Story>().GetByIdAsync(storyId, ct);
        if (story is null || !ParentStoryContext.IsFamilyAiStory(story)) throw new NotFoundException("Story", storyId);
        await GenerationStoryAccess.AuthorizeFamilyAsync(_unitOfWork, story, userId, ct);
        if (story.Status != StoryStatus.Draft || !ParentStoryContext.FamilyAudienceChildIds(story).SequenceEqual(childProfileIds))
            throw new ConflictException("FAMILY_DRAFT_AUDIENCE_CHANGED");
        return story;
    }

    private async Task EnsureFamilyListeningAudienceAsync(IReadOnlyList<int> childProfileIds, CancellationToken ct)
    {
        var children = await _unitOfWork.Repository<ChildProfile>().FindAsync(child => childProfileIds.Contains(child.Id), cancellationToken: ct);
        var policies = await _unitOfWork.Repository<SafetyPolicy>().FindAsync(
            policy => childProfileIds.Contains(policy.ChildProfileId) && !policy.IsDeleted, cancellationToken: ct);
        if (children.Any(child => !ListeningAgeSets.HasOwnSet(child.Age)) || policies.Any(policy => !policy.AllowInteractiveStories))
            throw new BadRequestException("Để bắt buộc tương tác nghe, tất cả bé cần có tuổi được hỗ trợ và bật truyện tương tác.", "FAMILY_LISTENING_UNAVAILABLE");
    }

    public async Task<AIStoryInputContextDto> GetFamilyContextAsync(int userId, IReadOnlyList<int> childProfileIds,
        CancellationToken cancellationToken = default) =>
        ToContextDto(await ResolveFamilyContextAsync(userId, childProfileIds, null, null, cancellationToken));

    private async Task<EffectiveContext> ResolveFamilyStoryContextAsync(int userId, Story story, string? vocabulary,
        string? language, CancellationToken ct)
    {
        if (story.AuthorUserId != userId) throw new NotFoundException("Story", story.Id);
        return await ResolveFamilyContextAsync(userId, ParentStoryContext.FamilyAudienceChildIds(story), vocabulary, language, ct);
    }

    private async Task<EffectiveContext> ResolveFamilyContextAsync(int userId, IReadOnlyList<int>? childProfileIds,
        string? vocabulary, string? language, CancellationToken ct)
    {
        if (childProfileIds is null || childProfileIds.Count is < 2 or > 20 || childProfileIds.Any(id => id <= 0) ||
            childProfileIds.Distinct().Count() != childProfileIds.Count)
            throw new BadRequestException("Chọn từ 2 đến 20 bé khác nhau.", "FAMILY_AUDIENCE_INVALID");

        var ids = childProfileIds.Order().ToArray();
        var children = new List<EffectiveContext>(ids.Length);
        foreach (var id in ids)
        {
            if (!await ChildOwnership.IsOwnerAsync(_unitOfWork, id, userId, ct)) throw new ForbiddenException();
            children.Add(await ResolveContextAsync(userId, id, null, null, ct));
        }

        var commonLanguage = children[0].Language;
        if (children.Any(child => child.Language != commonLanguage) ||
            (!string.IsNullOrWhiteSpace(language) && NormalizeToken(language) != commonLanguage))
            throw new BadRequestException("Các bé cần cùng ngôn ngữ để dùng chung lời truyện.", "FAMILY_LANGUAGE_MISMATCH");

        var level = children.Min(child => child.ReadingLevel);
        var permittedVocabulary = VocabularyLevels.Take(level).ToArray();
        var selectedVocabulary = string.IsNullOrWhiteSpace(vocabulary) ? $"level_{level}" : NormalizeToken(vocabulary);
        if (!permittedVocabulary.Contains(selectedVocabulary, StringComparer.Ordinal))
            throw new BadRequestException("Mức từ vựng vượt mức đọc chung của nhóm.", "FAMILY_VOCABULARY_LEVEL_INVALID");

        var band = children.Any(child => child.AgeBand == "6-8") ? "6-8" : "9-10";
        var cap = children.Min(child => child.MaximumLength);
        var defaultLength = Math.Min(cap, children.Min(child => child.DefaultTargetLength ?? cap));
        string[] Union(IEnumerable<IReadOnlyList<string>?> values) => values.SelectMany(value => value ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var blockedTerms = Union(children.Select(child => child.Snapshot.BlockedCategoryTerms));
        var blockedCodes = Union(children.Select(child => child.Snapshot.BlockedCategoryCodes));
        var restrictedTerms = Union(children.Select(child => child.Snapshot.RestrictedCategoryTerms))
            .Except(blockedTerms, StringComparer.OrdinalIgnoreCase).ToArray();
        var restrictedCodes = Union(children.Select(child => child.Snapshot.RestrictedCategoryCodes))
            .Except(blockedCodes, StringComparer.OrdinalIgnoreCase).ToArray();

        var snapshot = new AIStoryInputContextSnapshot(null, band, level, selectedVocabulary, commonLanguage, cap,
            "always_manual", [], [], restrictedCodes, blockedCodes, [], restrictedTerms, blockedTerms,
            children.Max(child => child.Snapshot.ReadabilityScoreThreshold), ParentalGateEnabled: true,
            SafetyScoreThreshold: children.Max(child => child.Snapshot.SafetyScoreThreshold),
            ConsentPolicyVersion: children.Min(child => child.Snapshot.ConsentPolicyVersion),
            ConsentRecordedAt: children.Min(child => child.Snapshot.ConsentRecordedAt), AudienceScope: "ParentFamily")
        {
            FamilyChildProfileIds = ids,
            FamilyProfileFingerprints = children.Select(child => Fingerprint(new { child.Fingerprint, child.ChildAge })).ToArray()
        };
        return new("Các bé đã chọn", band, level, selectedVocabulary, commonLanguage, cap, ApprovalMode.AlwaysManual,
            snapshot, Fingerprint(snapshot), blockedTerms, restrictedTerms, defaultLength);
    }
}
