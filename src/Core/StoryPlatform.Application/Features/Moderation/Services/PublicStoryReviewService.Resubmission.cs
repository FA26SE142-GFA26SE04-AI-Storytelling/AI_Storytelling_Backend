using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation.Services;

public partial class PublicStoryReviewService
{
    private const int MaxHistoryEntries = 50;

    private async Task<List<PublicReviewHistoryEntryDto>> LoadReviewHistoryAsync(
        ModerationItem item, CancellationToken cancellationToken)
    {
        var history = new List<PublicReviewHistoryEntryDto>();
        var visited = new HashSet<int> { item.Id };
        var previousId = item.PreviousItemId;

        while (previousId.HasValue
               && visited.Add(previousId.Value)
               && history.Count < MaxHistoryEntries)
        {
            var previous = await _unitOfWork.Repository<ModerationItem>()
                .GetByIdAsync(previousId.Value, cancellationToken);
            if (previous == null)
            {
                break;
            }

            var decider = previous.DecidedByUserId.HasValue
                ? await _unitOfWork.Repository<UserAccount>()
                    .GetByIdAsync(previous.DecidedByUserId.Value, cancellationToken)
                : null;
            var version = previous.StoryVersionId.HasValue
                ? await _unitOfWork.Repository<StoryVersion>()
                    .GetByIdAsync(previous.StoryVersionId.Value, cancellationToken)
                : null;

            history.Add(new PublicReviewHistoryEntryDto
            {
                ItemId = previous.Id,
                StoryVersionId = previous.StoryVersionId,
                VersionNo = version is null ? null
                    : (await PublicVersionNumbers.LoadAsync(_unitOfWork, [version.StoryId], cancellationToken))
                        .GetValueOrDefault(version.Id, version.VersionNo),
                Decision = previous.Status.ToString(),
                DecidedByUserId = previous.DecidedByUserId,
                DecidedByName = decider == null
                    ? null
                    : string.IsNullOrWhiteSpace(decider.FullName)
                        ? decider.Username
                        : decider.FullName,
                DecidedAt = previous.DecidedAt,
                Reason = previous.DecisionReason,
                Feedback = previous.Feedback
            });

            previousId = previous.PreviousItemId;
        }

        return history;
    }

    public async Task<PublicVersionComparisonDto> CompareAsync(
        int actorUserId, int itemId, string? against, CancellationToken cancellationToken = default)
    {
        var context = await LoadClaimedContextAsync(actorUserId, itemId, cancellationToken);
        var baseVersion = await ResolveComparisonBaseAsync(context, against, cancellationToken);
        var current = await PublicVersionSnapshot.LoadAsync(_unitOfWork, context.Version, cancellationToken);
        var before = await PublicVersionSnapshot.LoadAsync(_unitOfWork, baseVersion, cancellationToken);
        var result = PublicVersionComparer.Compare(before, current);
        var numbers = await PublicVersionNumbers.LoadAsync(_unitOfWork, [current.Version.StoryId], cancellationToken);
        result.BaseVersionNo = numbers.GetValueOrDefault(before.Version.Id, before.Version.VersionNo);
        result.CurrentVersionNo = numbers.GetValueOrDefault(current.Version.Id, current.Version.VersionNo);
        result.Against = against!;
        if (against == PublicReviewRequirements.ComparePrevious && context.Item.PreviousItemId is int previousItemId)
        {
            await AddLabelChangeAsync(result, previousItemId, context.Item, cancellationToken);
            var previousFindings = await new ModerationFindingService(_unitOfWork).ListForItemAsync(previousItemId, cancellationToken);
            FindingChangeMarker.AddDescriptionChange(result, previousFindings, current);
            result.FindingMarks = FindingChangeMarker.Build(previousFindings, before, current, result);
        }

        await _auditLogWriter.LogAsync(
            context.Actor.Id,
            "PublicStoryReviewCompared",
            nameof(ModerationItem),
            context.Item.Id,
            beforeState: null,
            afterState: new { against, baseVersionId = baseVersion.Id, currentVersionId = context.Version.Id },
            cancellationToken: cancellationToken);
        return result;
    }

    /// <summary>
    /// Creator bị trả về vì nhãn gửi lại đúng phiên bản cũ với bộ nhãn khác, nên phải so nhãn giữa hai lần gửi.
    /// Bỏ qua khi một trong hai lần không lưu nhãn (ví dụ mục báo cáo nội dung).
    /// </summary>
    private async Task AddLabelChangeAsync(
        PublicVersionComparisonDto result, int previousItemId, ModerationItem currentItem, CancellationToken cancellationToken)
    {
        var previousItem = await _unitOfWork.Repository<ModerationItem>().GetByIdAsync(previousItemId, cancellationToken);
        var before = PublicStoryLabels.Parse(previousItem?.ProposedContentCategoryIds);
        var after = PublicStoryLabels.Parse(currentItem.ProposedContentCategoryIds);
        if (before.Count == 0 || after.Count == 0 || before.SequenceEqual(after)) return;

        var names = (await _unitOfWork.Repository<ContentCategory>().FindAsync(
                category => before.Contains(category.Id) || after.Contains(category.Id), cancellationToken: cancellationToken))
            .ToDictionary(category => category.Id, category => category.DisplayName);
        string Names(List<int> ids) => string.Join(", ", ids.Select(id => names.GetValueOrDefault(id, $"#{id}")));

        result.IsIdentical = false;
        result.ChangedFields.Add(FindingChangeMarker.LabelsField);
        result.FieldChanges.Add(new TextDiffEntryDto
        {
            Type = FindingChangeMarker.LabelsField, Before = Names(before), After = Names(after)
        });
    }

    private async Task<StoryVersion> ResolveComparisonBaseAsync(
        ReviewContext context, string? against, CancellationToken cancellationToken)
    {
        switch (against)
        {
            case PublicReviewRequirements.ComparePrevious:
                if (context.Item.PreviousItemId == null)
                {
                    throw new BadRequestException(
                        "Mục này không phải bản gửi lại nên chưa có bản đã gửi trước để so sánh.");
                }

                var previousItem = await _unitOfWork.Repository<ModerationItem>()
                                       .GetByIdAsync(context.Item.PreviousItemId.Value, cancellationToken)
                                   ?? throw new NotFoundException("Mục kiểm duyệt", context.Item.PreviousItemId.Value);
                // Báo cáo nội dung gắn mục lỗi với TargetVersionId; StoryVersionId của mục báo cáo chỉ là phiên bản đang hiển thị.
                var previousVersionId = previousItem.TargetVersionId ?? previousItem.StoryVersionId;
                if (previousItem.StoryId != context.Story.Id || previousVersionId == null)
                {
                    throw new BadRequestException("Mục trước không cùng truyện hoặc không có phiên bản để so sánh.");
                }

                return await _unitOfWork.Repository<StoryVersion>()
                           .GetByIdAsync(previousVersionId.Value, cancellationToken)
                       ?? throw new NotFoundException("Phiên bản truyện", previousVersionId.Value);

            case PublicReviewRequirements.ComparePublic:
                var approved = await _unitOfWork.Repository<StoryVersion>().FindAsync(
                    version => version.StoryId == context.Story.Id && !version.IsDeleted
                               && version.Moderation.ReviewStatus == VersionReviewStatus.Approved
                               && version.Id != context.Version.Id,
                    cancellationToken: cancellationToken);
                return approved.OrderByDescending(version => version.Moderation.ReviewedAt)
                           .ThenByDescending(version => version.VersionNo)
                           .FirstOrDefault()
                       ?? throw new BadRequestException("Truyện chưa có bản công khai để so sánh.");

            default:
                throw new BadRequestException("against phải là previous hoặc public.");
        }
    }
}
