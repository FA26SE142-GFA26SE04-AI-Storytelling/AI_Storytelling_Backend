using System.Text.RegularExpressions;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.StoryReview.DTOs;
using StoryPlatform.Application.Features.StoryReview.Interfaces;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.StoryReview.Services;

/// <summary>Nghĩa tham khảo khi thêm hoặc sửa từ vựng. Chỉ đọc: người soạn chọn, sửa rồi tự lưu như cũ.</summary>
public sealed partial class StoryReviewService
{
    private const int MaxTermLength = 150;
    private const int MaxPastMeanings = 3;
    /// <summary>Lấy dư vì nhiều truyện dùng cùng một nghĩa, gộp lại mới còn vài nghĩa khác nhau.</summary>
    private const int PastMeaningsToScan = 30;

    public async Task<VocabularySuggestionsDto> GetVocabularySuggestionsAsync(int userId, int storyId, string? term, CancellationToken cancellationToken = default)
    {
        await AuthorizeCreatorOperationAsync(userId, storyId, cancellationToken);
        await EnsureLearningModeAsync(userId, storyId, cancellationToken);
        var key = Regex.Replace((term ?? string.Empty).Normalize().Trim(), @"\s+", " ").ToLowerInvariant();
        if (key.Length is 0 or > MaxTermLength) throw new BadRequestException("Hãy chọn một từ hoặc cụm từ ngắn để xem nghĩa gợi ý.");

        var stories = PastMeanings(_vocabRepo.Query(), key, storyId, userId).AsEnumerable()
            .DistinctBy(x => LearningArtifactGrounding.Key(x.Definition)).Take(MaxPastMeanings).ToList();
        var entry = _dictionary is null ? DictionaryEntry.Unavailable : await _dictionary.LookupAsync(key, cancellationToken);

        return new VocabularySuggestionsDto
        {
            DictionaryAvailable = entry.Available,
            Dictionary = entry.Definitions,
            DictionaryUrl = entry.Url,
            Stories = stories
        };
    }

    /// <summary>
    /// Nghĩa của từ ở các truyện khác, mới nhất trước: truyện của chính người này đã qua duyệt nội dung, và bản đã duyệt của
    /// truyện đang công khai. Truyện riêng và gói riêng từng bé của gia đình khác không bao giờ được dùng.
    /// </summary>
    public static IQueryable<PastMeaningDto> PastMeanings(IQueryable<StoryVocabulary> vocabulary, string key, int storyId, int userId) =>
        vocabulary
            .Where(v => v.Term.ToLower() == key && !v.IsDeleted
                && v.StoryVersion!.IsCurrent && v.StoryVersion.StoryId != storyId && !v.StoryVersion.Story!.IsDeleted
                && ((v.StoryVersion.Story.AuthorUserId == userId
                        && (v.StoryVersion.Story.Status == StoryStatus.Approved || v.StoryVersion.Story.Status == StoryStatus.MediaProcessing
                            || v.StoryVersion.Story.Status == StoryStatus.MediaReview || v.StoryVersion.Story.Status == StoryStatus.Ready))
                    || (v.StoryVersion.Story.IsPublished && v.StoryVersion.Story.Status == StoryStatus.Ready
                        && v.ParentStoryPackageId == null && v.StoryVersion.Moderation.ReviewStatus == VersionReviewStatus.Approved)))
            .OrderByDescending(v => v.Id)
            .Take(PastMeaningsToScan)
            .Select(v => new PastMeaningDto(v.Definition, v.StoryVersion!.Title));
}
