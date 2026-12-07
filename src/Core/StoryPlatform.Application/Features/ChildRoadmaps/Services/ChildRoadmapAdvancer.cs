using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ChildRoadmaps.Services;

/// <summary>
/// Mở truyện kế (UC-L4A-05): kiểm hồ sơ hoạt động và tính hợp lệ của truyện
/// (BR-L4A-07) bằng IChildRoadmapEligibility.
/// </summary>
public class ChildRoadmapAdvancer : IChildRoadmapAdvancer
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IChildRoadmapEligibility _eligibility;

    public ChildRoadmapAdvancer(IUnitOfWork unitOfWork, IChildRoadmapEligibility eligibility)
    {
        _unitOfWork = unitOfWork;
        _eligibility = eligibility;
    }

    public async Task<ChildRoadmapItem?> AdvanceAsync(int childProfileId, CancellationToken cancellationToken = default)
    {
        var opened = await AdvanceCoreAsync(childProfileId, cancellationToken);
        await ChildRoadmapEnrollments.RecomputeAsync(_unitOfWork, childProfileId, cancellationToken);
        return opened;
    }

    private async Task<ChildRoadmapItem?> AdvanceCoreAsync(int childProfileId, CancellationToken cancellationToken)
    {
        var child = await _unitOfWork.Repository<ChildProfile>().GetByIdAsync(childProfileId, cancellationToken);
        if (child == null || child.IsDeleted || child.Status != ChildProfileStatus.Active)
        {
            return null;
        }

        var itemRepository = _unitOfWork.Repository<ChildRoadmapItem>();
        var steps = await itemRepository.FindAsync(
            item => item.ChildProfileId == childProfileId
                    && (item.Status == ChildRoadmapItemStatus.Waiting || item.Status == ChildRoadmapItemStatus.Open
                        || item.Status == ChildRoadmapItemStatus.Completed),
            cancellationToken: cancellationToken);

        var open = steps.Where(step => step.Status == ChildRoadmapItemStatus.Open).OrderBy(step => step.Id).FirstOrDefault();
        if (open != null)
        {
            return open;
        }

        var stageNumber = steps.Where(step => step.Status == ChildRoadmapItemStatus.Completed)
            .Select(step => step.Position).DefaultIfEmpty(0).Max() + 1;
        var now = DateTime.UtcNow;
        var changed = false;
        ChildRoadmapItem? opened = null;
        foreach (var stage in RoadmapStages.WaitingStages(steps))
        {
            foreach (var candidate in stage)
            {
                // FindAsync trả bản không theo dõi: lấy bản đang theo dõi trước khi sửa.
                var step = await itemRepository.GetByIdAsync(candidate.Id, cancellationToken);
                if (step == null || step.IsDeleted || step.Status != ChildRoadmapItemStatus.Waiting)
                {
                    continue;
                }

                var story = await _unitOfWork.Repository<Story>().GetByIdAsync(step.StoryId, cancellationToken);
                // Truyện tự viết đã ghim xác nhận gia đình: dùng quy tắc chọn tay và đòi xác nhận còn hiệu lực.
                var unavailable = step.FamilyConfirmationId is int pinned
                    ? await EvaluatePinnedAsync(child, story, pinned, cancellationToken)
                    : await _eligibility.EvaluateAsync(child, story, cancellationToken);
                changed = true;
                if (unavailable.HasValue)
                {
                    step.Status = ChildRoadmapItemStatus.Skipped;
                    step.SkipReason = unavailable.Value;
                    step.SkippedAt = now;
                    itemRepository.Update(step);
                    continue;
                }

                step.Status = ChildRoadmapItemStatus.Open;
                step.Position = stageNumber;
                step.OpenedAt = now;
                step.ExpectedCompletionAt = step.ExpectedDays.HasValue ? now.AddDays(step.ExpectedDays.Value) : null;
                itemRepository.Update(step);
                opened ??= step;
            }

            if (opened != null)
            {
                break;
            }
        }

        if (changed)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            await RoadmapStages.RenumberWaitingAsync(_unitOfWork, childProfileId, cancellationToken);
        }

        return opened;
    }

    /// <summary>Truyện tự viết ghim xác nhận gia đình: bị thu hồi thì không còn đọc được, ngoài ra theo quy tắc phụ huynh chọn tay.</summary>
    private async Task<ChildRoadmapSkipReason?> EvaluatePinnedAsync(
        ChildProfile child, Story? story, int confirmationId, CancellationToken cancellationToken)
    {
        var childId = child.Id;
        var active = await _unitOfWork.Repository<ParentStoryOperation>().ExistsAsync(
            grant => grant.Id == confirmationId && grant.Kind == "FamilyConfirmation" && grant.ChildProfileId == childId
                     && grant.RevokedAt == null && !grant.IsDeleted,
            cancellationToken);
        return active
            ? await _eligibility.EvaluateForParentSelectionAsync(child, story, cancellationToken)
            : ChildRoadmapSkipReason.StoryUnavailable;
    }
}
