using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.Moderation.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AccessControl.Services;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;
using StoryPlatform.Application.Features.SystemSettings.Services;

namespace StoryPlatform.Application.Features.Moderation.Services;

public class ModerationReviewViewService : IModerationReviewViewService
{
    public const string PublishedContentTab = "published_content";
    public const string RoadmapTemplatesTab = "roadmap_templates";

    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditLogWriter _auditLogWriter;
    private readonly IAccessPolicy _accessPolicy;
    private readonly ISystemSettingsProvider _settings;

    public ModerationReviewViewService(IUnitOfWork unitOfWork, IAuditLogWriter auditLogWriter, IAccessPolicy? accessPolicy = null,
        ISystemSettingsProvider? settings = null)
    {
        _accessPolicy = accessPolicy ?? AccessPolicy.Default(unitOfWork);
        _unitOfWork = unitOfWork;
        _auditLogWriter = auditLogWriter;
        _settings = settings ?? new SystemSettingsProvider(unitOfWork);
    }

    public async Task<ModerationReviewViewDto> GrantAsync(
        int actorUserId, GrantReviewViewRequestDto request, CancellationToken cancellationToken = default)
    {
        await _accessPolicy.EnsureAsync(
            actorUserId, ViewPermission(request.ReadingRoadmapId.HasValue), mode: AccessMode.Read,
            deniedMessage: "Chỉ kiểm duyệt viên hoặc quản trị viên đang hoạt động mới được xem để rà soát.",
            cancellationToken: cancellationToken);

        await ValidateTargetAsync(request, cancellationToken);

        var now = DateTime.UtcNow;
        var repository = _unitOfWork.Repository<ModerationReviewView>();
        var storyId = request.StoryId;
        var storyVersionId = request.StoryVersionId;
        var roadmapId = request.ReadingRoadmapId;
        var tab = request.SourceTab;

        // Quyền đang còn hạn thì dùng lại, không gia hạn: thời hạn tính từ lần bấm đầu; hết hạn phải bấm lại.
        var view = await repository.FirstOrDefaultAsync(
            existing => existing.ModeratorUserId == actorUserId
                        && existing.SourceTab == tab
                        && existing.StoryId == storyId
                        && existing.StoryVersionId == storyVersionId
                        && existing.ReadingRoadmapId == roadmapId
                        && existing.ExpiresAt > now,
            cancellationToken: cancellationToken);

        if (view == null)
        {
            view = new ModerationReviewView
            {
                ModeratorUserId = actorUserId,
                StoryId = request.StoryId,
                StoryVersionId = request.StoryVersionId,
                ReadingRoadmapId = request.ReadingRoadmapId,
                SourceTab = request.SourceTab,
                GrantedAt = now,
                ExpiresAt = now.AddHours(await _settings.GetIntAsync(SystemSettingKeys.ModerationReviewViewHours, cancellationToken))
            };
            await repository.AddAsync(view, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        // Mỗi lần bấm "Xem để rà soát" đều ghi audit, kể cả khi dùng lại quyền còn hạn.
        await _auditLogWriter.LogAsync(
            actorUserId, "ModerationReviewViewGranted", nameof(ModerationReviewView), view.Id,
            beforeState: null,
            afterState: new
            {
                sourceTab = view.SourceTab, storyId = view.StoryId, storyVersionId = view.StoryVersionId,
                readingRoadmapId = view.ReadingRoadmapId, expiresAt = view.ExpiresAt
            },
            cancellationToken: cancellationToken);

        return new ModerationReviewViewDto
        {
            Id = view.Id,
            SourceTab = view.SourceTab,
            StoryId = view.StoryId,
            StoryVersionId = view.StoryVersionId,
            ReadingRoadmapId = view.ReadingRoadmapId,
            GrantedAt = view.GrantedAt,
            ExpiresAt = view.ExpiresAt
        };
    }

    /// <summary>Xem để rà soát bộ truyện mẫu cần quyền xem lộ trình mẫu; truyện đang công khai cần quyền xem nội dung công khai.</summary>
    private static string ViewPermission(bool roadmap) =>
        roadmap ? Permissions.Review.RoadmapTemplateView : Permissions.Moderation.PublishedView;

    public async Task<bool> HasActiveViewAsync(
        int actorUserId, int? storyId, int? readingRoadmapId, CancellationToken cancellationToken = default)
    {
        // Quyền cũ không được dùng sau khi tài khoản bị vô hiệu hóa hoặc đổi vai trò.
        if (storyId.HasValue == readingRoadmapId.HasValue)
        {
            return false;
        }

        try
        {
            await _accessPolicy.EnsureAsync(
                actorUserId, ViewPermission(readingRoadmapId.HasValue), mode: AccessMode.Read,
                cancellationToken: cancellationToken);
        }
        catch (ForbiddenException)
        {
            return false;
        }

        var now = DateTime.UtcNow;
        return await _unitOfWork.Repository<ModerationReviewView>().ExistsAsync(
            view => view.ModeratorUserId == actorUserId
                    && view.StoryId == storyId
                    && view.ReadingRoadmapId == readingRoadmapId
                    && view.ExpiresAt > now,
            cancellationToken);
    }

    private async Task ValidateTargetAsync(GrantReviewViewRequestDto request, CancellationToken cancellationToken)
    {
        switch (request.SourceTab)
        {
            case PublishedContentTab:
                if (request.StoryId == null || request.ReadingRoadmapId != null)
                {
                    throw new BadRequestException("Tab nội dung đã công khai cần StoryId và không có ReadingRoadmapId.");
                }

                var story = await _unitOfWork.Repository<Story>().GetByIdAsync(request.StoryId.Value, cancellationToken)
                            ?? throw new NotFoundException("Truyện", request.StoryId.Value);
                if (!story.IsPublished)
                {
                    throw new BadRequestException("Chỉ xem để rà soát được nội dung đã công khai.");
                }

                if (request.StoryVersionId != null)
                {
                    var version = await _unitOfWork.Repository<StoryVersion>()
                        .GetByIdAsync(request.StoryVersionId.Value, cancellationToken);
                    if (version == null || version.StoryId != story.Id)
                    {
                        throw new BadRequestException("Phiên bản không thuộc truyện này.");
                    }
                }

                break;

            case RoadmapTemplatesTab:
                if (request.ReadingRoadmapId == null || request.StoryId != null || request.StoryVersionId != null)
                {
                    throw new BadRequestException("Tab bộ truyện mẫu chỉ cần ReadingRoadmapId.");
                }

                var roadmap = await _unitOfWork.Repository<ReadingRoadmap>()
                                  .GetByIdAsync(request.ReadingRoadmapId.Value, cancellationToken)
                              ?? throw new NotFoundException("Bộ truyện mẫu", request.ReadingRoadmapId.Value);
                if (roadmap.Status != RoadmapTemplateStatus.Published)
                {
                    throw new BadRequestException("Chỉ xem để rà soát được bộ truyện mẫu đang công khai.");
                }

                break;

            default:
                throw new BadRequestException("SourceTab phải là published_content hoặc roadmap_templates.");
        }
    }
}
