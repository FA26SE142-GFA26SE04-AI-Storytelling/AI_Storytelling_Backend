using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.ContentReports.DTOs;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ContentReports;

/// <summary>Nguồn dùng chung để dựng nội dung truyện trả cho nhân sự kiểm duyệt.</summary>
internal static class ReportedContentBuilder
{
    public static ReportedStoryDto BuildStory(
        Story story, List<ReportedLabelDto> labels, Func<string?, string?> mask) => new()
        {
            StoryId = story.Id,
            Title = mask(story.Title),
            Description = mask(story.Description),
            Genre = story.Genre,
            AgeBand = story.AgeBand,
            ReadingLevel = story.ReadingLevel,
            Language = story.Language,
            Scope = story.Scope.ToString(),
            IsPublished = story.IsPublished,
            IsArchived = story.ArchivedAt != null,
            Labels = labels
        };

    public static ReportedVersionDto BuildVersion(StoryVersion version, Func<string?, string?> mask, IReadOnlyDictionary<int, int> numbers) => new()
    {
        VersionId = version.Id,
        VersionNo = numbers.GetValueOrDefault(version.Id, version.VersionNo),
        Title = mask(version.Title) ?? string.Empty,
        Content = mask(version.Content),
        Lesson = mask(version.Lesson),
        LessonMessage = mask(version.LessonMessage)
    };

    public static List<ReportedSceneDto> BuildScenes(
        PublicVersionSnapshot snapshot, Func<string?, string?> mask) =>
        snapshot.Scenes.Select(scene => new ReportedSceneDto
        {
            SceneId = scene.Id,
            SceneIndex = scene.SceneIndex,
            Text = mask(scene.SceneText) ?? string.Empty,
            ImageUrls = snapshot.ImageUrls(scene.Id).ToList(),
            AudioUrls = snapshot.AudioUrls(scene.Id).ToList()
        }).ToList();

    public static List<ReportedVocabularyDto> BuildVocabulary(
        PublicVersionSnapshot snapshot, Func<string?, string?> mask) =>
        snapshot.Vocabulary.Select(word => new ReportedVocabularyDto
        {
            Id = word.Id,
            Term = mask(word.Term) ?? string.Empty,
            Definition = mask(word.Definition) ?? string.Empty
        }).ToList();

    public static List<ReportedQuizDto> BuildQuizzes(
        PublicVersionSnapshot snapshot, Func<string?, string?> mask) =>
        snapshot.Quizzes.Select(quiz => new ReportedQuizDto
        {
            Id = quiz.Id,
            Type = quiz.Type.ToString(),
            Question = mask(quiz.Question) ?? string.Empty,
            CorrectAnswer = mask(quiz.CorrectAnswer),
            Choices = mask(quiz.Choices)
        }).ToList();

    public static List<ReportedListeningDto> BuildListening(
        PublicVersionSnapshot snapshot, Func<string?, string?> mask) =>
        snapshot.Listening.Select(interaction => new ReportedListeningDto
        {
            Id = interaction.Id,
            Type = interaction.Type.ToString(),
            Kind = interaction.Kind?.ToString(),
            Prompt = mask(interaction.Prompt),
            CharacterName = mask(interaction.CharacterName),
            SourceQuote = mask(interaction.SourceQuote),
            HiddenWord = mask(interaction.HiddenWord),
            Hint = mask(interaction.Hint),
            Explanation = mask(interaction.Explanation),
            MatchFeedback = mask(interaction.MatchFeedback),
            NoMatchFeedback = mask(interaction.NoMatchFeedback),
            WaitFeedback = mask(interaction.WaitFeedback),
            Options = snapshot.OptionsOf(interaction.Id).Select(option => new ReportedListeningOptionDto
            {
                Text = mask(option.Text) ?? string.Empty,
                Feedback = mask(option.Feedback),
                IsMatch = option.IsMatch,
                Role = option.Role.ToString(),
                CorrectOrder = option.CorrectOrder,
                ImageDescription = mask(option.ImageDescription),
                ImageUrl = snapshot.ListeningImageUrl(option.Id)
            }).ToList()
        }).ToList();

    public static async Task<List<ReportedLabelDto>> LoadLabelsAsync(
        IUnitOfWork unitOfWork, int storyId, CancellationToken cancellationToken)
    {
        var links = await unitOfWork.Repository<StoryCategory>().FindAsync(
            link => link.StoryId == storyId, cancellationToken: cancellationToken);
        var categoryIds = links.Select(link => link.ContentCategoryId).ToList();
        var categories = await unitOfWork.Repository<ContentCategory>().FindAsync(
            category => categoryIds.Contains(category.Id), cancellationToken: cancellationToken);

        return categories.OrderBy(category => category.Id)
            .Select(category => new ReportedLabelDto
            {
                Code = category.Code,
                DisplayName = category.DisplayName,
                Group = category.Group.ToString()
            })
            .ToList();
    }

    /// <summary>Truyện riêng dùng bản IsCurrent; Public Library dùng bản Approved mới nhất.</summary>
    public static async Task<StoryVersion?> FindDisplayedVersionAsync(
        IUnitOfWork unitOfWork, Story story, CancellationToken cancellationToken)
    {
        var versions = await unitOfWork.Repository<StoryVersion>().FindAsync(
            version => version.StoryId == story.Id, cancellationToken: cancellationToken);

        if (story.Scope == StoryScope.Parent)
        {
            return versions.FirstOrDefault(version => version.IsCurrent);
        }

        return versions
            .Where(version => version.Moderation.ReviewStatus == VersionReviewStatus.Approved)
            .OrderByDescending(version => version.Moderation.ReviewedAt)
            .ThenByDescending(version => version.VersionNo)
            .FirstOrDefault();
    }

    public static async Task SignMediaUrlsAsync(
        IMediaStorage? mediaStorage,
        ILogger? logger,
        List<ReportedSceneDto> scenes,
        List<ReportedListeningDto> listening,
        TimeSpan lifetime,
        CancellationToken cancellationToken)
    {
        if (mediaStorage is null) return;

        var distinctPaths = scenes
            .SelectMany(scene => scene.ImageUrls.Concat(scene.AudioUrls))
            .Concat(listening.SelectMany(item => item.Options).Select(option => option.ImageUrl))
            .Where(url => !string.IsNullOrWhiteSpace(url))
            .Select(url => url!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (distinctPaths.Count == 0) return;

        using var gate = new SemaphoreSlim(8);
        var pairs = await Task.WhenAll(distinctPaths.Select(async path =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                if (Uri.TryCreate(path, UriKind.Absolute, out var uri))
                    return (Path: path, Url: uri.Scheme == Uri.UriSchemeHttps ? path : null);
                var signed = await mediaStorage.TryGetSignedUrlAsync(path, lifetime, logger, cancellationToken);
                return (Path: path, Url: signed);
            }
            finally
            {
                gate.Release();
            }
        }));
        var map = pairs.ToDictionary(x => x.Path, x => x.Url, StringComparer.Ordinal);

        foreach (var scene in scenes)
        {
            for (var i = 0; i < scene.ImageUrls.Count; i++)
                scene.ImageUrls[i] = map.GetValueOrDefault(scene.ImageUrls[i]) ?? string.Empty;
            for (var i = 0; i < scene.AudioUrls.Count; i++)
                scene.AudioUrls[i] = map.GetValueOrDefault(scene.AudioUrls[i]) ?? string.Empty;
            scene.ImageUrls.RemoveAll(string.IsNullOrWhiteSpace);
            scene.AudioUrls.RemoveAll(string.IsNullOrWhiteSpace);
        }

        foreach (var interaction in listening)
        {
            foreach (var option in interaction.Options)
            {
                if (!string.IsNullOrWhiteSpace(option.ImageUrl))
                    option.ImageUrl = map.GetValueOrDefault(option.ImageUrl);
            }
        }
    }
}
