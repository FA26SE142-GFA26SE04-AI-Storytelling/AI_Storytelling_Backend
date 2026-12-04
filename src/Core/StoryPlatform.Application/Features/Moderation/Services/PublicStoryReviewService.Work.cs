using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation.Services;

public partial class PublicStoryReviewService
{
    private const int MaxFlagReasonLength = 1000;

    public async Task<PublicReviewProgressDto> MarkViewedAsync(
        int actorUserId, int itemId, MarkPartViewedRequestDto request, CancellationToken cancellationToken = default)
    {
        var context = await LoadClaimedContextAsync(actorUserId, itemId, cancellationToken);
        var content = await LoadContentAsync(context.Version.Id, cancellationToken);

        switch (request.PartType)
        {
            case PublicReviewRequirements.ScenePart:
                if (!content.Scenes.Any(scene => scene.Id == request.PartId))
                {
                    throw new BadRequestException("Scene không thuộc phiên bản đang duyệt.");
                }
                break;

            case PublicReviewRequirements.AudioPart:
                var segment = content.Segments.FirstOrDefault(x => x.Id == request.PartId);
                if (segment == null || FindAudio(content, segment.Id) == null)
                {
                    throw new BadRequestException(
                        "Đoạn audio không tồn tại hoặc chưa có file trong phiên bản đang duyệt.");
                }
                break;

            default:
                throw new BadRequestException("PartType phải là scene hoặc audio.");
        }

        var item = context.Item;
        item.ReviewProgress = PublicReviewState.AddViewed(item.ReviewProgress, request.PartType, request.PartId);
        await SaveItemAsync(item, cancellationToken);
        return BuildProgress(item, content);
    }

    public async Task<PublicReviewFlagsResultDto> ResolveFlagAsync(
        int actorUserId, int itemId, ResolveFlagRequestDto request, CancellationToken cancellationToken = default)
    {
        var context = await LoadClaimedContextAsync(actorUserId, itemId, cancellationToken);
        var reason = request.Reason?.Trim() ?? string.Empty;
        if (reason.Length == 0)
        {
            throw new BadRequestException("Phải ghi lý do khi đánh dấu \"Đã xem — an toàn\".");
        }
        if (reason.Length > MaxFlagReasonLength)
        {
            throw new BadRequestException($"Lý do tối đa {MaxFlagReasonLength} ký tự.");
        }

        var item = context.Item;
        var version = context.Version;
        var flags = PublicReviewState.ParseVersionFlags(version.Moderation.GrayZoneFlags);
        if (!flags.Any(flag => flag.Id == request.FlagId))
        {
            throw new BadRequestException("Không có cờ này trong phiên bản đang duyệt.");
        }

        var alreadyResolved = PublicReviewState.GetResolvedFlags(item.Flags)
            .Any(x => x.FlagId == request.FlagId);
        if (!alreadyResolved)
        {
            var now = DateTime.UtcNow;
            item.Flags = PublicReviewState.AddResolvedFlag(
                item.Flags, new ResolvedFlag(request.FlagId, reason, context.Actor.Id, now));

            var remaining = BuildFlags(version, item).Any(flag => !flag.Resolved);
            if (!remaining && !version.Moderation.GrayZoneCleared)
            {
                version.Moderation.GrayZoneCleared = true;
                version.Moderation.GrayZoneClearedByUserId = context.Actor.Id;
                version.Moderation.GrayZoneClearedAt = now;
                _unitOfWork.Repository<StoryVersion>().Update(version);
            }

            await SaveItemAsync(item, cancellationToken);
            await _auditLogWriter.LogAsync(
                context.Actor.Id, "PublicStoryReviewFlagResolved", nameof(ModerationItem), item.Id,
                beforeState: null,
                afterState: new { flagId = request.FlagId, reason, storyVersionId = version.Id },
                cancellationToken: cancellationToken);
        }

        var result = BuildFlags(version, item);
        return new PublicReviewFlagsResultDto
        {
            Flags = result,
            AllFlagsResolved = result.All(flag => flag.Resolved),
            VersionCleared = version.Moderation.GrayZoneCleared
        };
    }

    public async Task<PublicReviewChecklistDto> SaveChecklistAsync(
        int actorUserId, int itemId, PublicReviewChecklistDto input, CancellationToken cancellationToken = default)
    {
        var context = await LoadClaimedContextAsync(actorUserId, itemId, cancellationToken);
        var changes = new Dictionary<string, bool>();

        void Collect(string key, bool? value)
        {
            if (value.HasValue)
            {
                changes[key] = value.Value;
            }
        }

        Collect(PublicReviewRequirements.Safety, input.Safety);
        Collect(PublicReviewRequirements.AgeFit, input.AgeFit);
        Collect(PublicReviewRequirements.Education, input.Education);
        Collect(PublicReviewRequirements.Language, input.Language);
        Collect(PublicReviewRequirements.Copyright, input.Copyright);
        Collect(PublicReviewRequirements.Image, input.Image);
        Collect(PublicReviewRequirements.Audio, input.Audio);
        var readingMediaOnly = StoryModerationPolicy.IsReadingMediaOnly(context.Story);
        if (readingMediaOnly)
        {
            if (input.Interaction.HasValue && changes.Count == 0)
            {
                throw new BadRequestException("READING_MEDIA_ONLY_LEARNING_NOT_APPLICABLE");
            }
        }
        else
        {
            Collect(PublicReviewRequirements.Interaction, input.Interaction);
        }

        if (changes.Count == 0)
        {
            throw new BadRequestException("Phải chấm ít nhất một tiêu chí.");
        }

        var item = context.Item;
        var before = BuildChecklist(item, readingMediaOnly);
        item.Checklist = PublicReviewState.MergeChecklist(item.Checklist, changes);
        await SaveItemAsync(item, cancellationToken);

        var after = BuildChecklist(item, readingMediaOnly);
        await _auditLogWriter.LogAsync(
            context.Actor.Id, "PublicStoryReviewChecklistSaved", nameof(ModerationItem), item.Id,
            beforeState: before, afterState: after, cancellationToken: cancellationToken);
        return after;
    }

    private async Task SaveItemAsync(ModerationItem item, CancellationToken cancellationToken)
    {
        item.RowVersion += 1;
        _unitOfWork.Repository<ModerationItem>().Update(item);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }
}
