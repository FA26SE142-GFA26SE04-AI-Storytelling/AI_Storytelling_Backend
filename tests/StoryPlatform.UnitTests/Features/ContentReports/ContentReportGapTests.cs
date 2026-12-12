using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ContentReports.DTOs;
using StoryPlatform.Application.Features.ContentReports.Interfaces;
using StoryPlatform.Application.Features.ContentReports.Services;
using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ContentReports;

// Guard cases of report creation / report handling / queue open (Report 5 sheets REPORT-*, REPORTREVIEW-*, MODQUEUE-OPEN).
public sealed class ContentReportGapTests
{
    public enum Decision { Dismiss, Archive, Detail }

    private readonly ContentReportHarness _h = new();
    private const int Moderator = ContentReportHarness.ModeratorId;

    private ContentReportService ReportService() => new(_h.UnitOfWork.Object, new ReportableStoryResolver(_h.UnitOfWork.Object),
        new ModerationQueueService(_h.UnitOfWork.Object, _h.Audit.Object), _h.Audit.Object, _h.Notifications.Object);

    private ContentReportReviewService ReviewService() => new(_h.UnitOfWork.Object, _h.Audit.Object, _h.Notifications.Object,
        new Mock<IStoryArchiveConsequences>().Object);

    private Task CreateReview(CreateReviewItemRequestDto request) => ReportService().CreateReviewItemAsync(Moderator, request);

    private static CreateReviewItemRequestDto Review(ContentReportReason reason = ContentReportReason.Inappropriate,
        int storyId = ContentReportHarness.PublicStoryId, int? roadmapId = null, string? description = null, string? url = null) =>
        new() { StoryId = storyId, Reason = reason, ReadingRoadmapId = roadmapId, Description = description, AttachmentUrl = url };

    private Task Decide(Decision decision, int itemId, int actorId = Moderator, string reason = "Không vi phạm") => decision switch
    {
        Decision.Dismiss => ReviewService().DismissAsync(actorId, itemId, new DismissReportRequestDto { Reason = reason }),
        Decision.Archive => ReviewService().ArchiveAsync(actorId, itemId, new ArchiveReportRequestDto
            { ArchiveReason = ArchivedReason.SafetyConcern, Reason = reason }),
        _ => ReviewService().GetDetailAsync(actorId, itemId)
    };

    private static async Task Throws<T>(Func<Task> call, string? message = null) where T : Exception
    {
        var error = await Assert.ThrowsAsync<T>(call);
        if (message is not null) Assert.Equal(message, error.Message);
    }

    // ---------- REPORT-CREATE-REVIEW-ITEM ----------

    [Fact]
    public async Task CreateReviewItem_UndefinedReason_ThrowsBadRequest() =>
        await Throws<BadRequestException>(() => CreateReview(Review(reason: (ContentReportReason)99)), "Lý do báo cáo không hợp lệ.");

    [Fact]
    public async Task CreateReviewItem_UnknownStory_ThrowsNotFound() =>
        await Throws<NotFoundException>(() => CreateReview(Review(storyId: 999)));

    [Fact]
    public async Task CreateReviewItem_UnknownRoadmap_ThrowsNotFound() =>
        await Throws<NotFoundException>(() => CreateReview(Review(roadmapId: 999)));

    [Fact]
    public async Task CreateReviewItem_RoadmapNoLongerPublished_ThrowsBadRequest()
    {
        _h.ContentCategories.Add(new ContentCategory { Id = 5, Code = "friendship", DisplayName = "Tình bạn" });
        _h.AddRoadmap(1, AgeBand.Age_6_8, 5, DateTime.UtcNow, ContentReportHarness.PublicStoryId).Status = RoadmapTemplateStatus.Draft;
        await Throws<BadRequestException>(() => CreateReview(Review(roadmapId: 1)), "Bộ truyện mẫu không còn công khai.");
        Assert.Empty(_h.Reports);
    }

    [Fact]
    public async Task CreateReviewItem_StoryNotInRoadmap_ThrowsBadRequest()
    {
        _h.ContentCategories.Add(new ContentCategory { Id = 5, Code = "friendship", DisplayName = "Tình bạn" });
        _h.AddRoadmap(1, AgeBand.Age_6_8, 5, DateTime.UtcNow);
        await Throws<BadRequestException>(() => CreateReview(Review(roadmapId: 1)), "Truyện không thuộc bộ truyện mẫu này.");
    }

    [Fact]
    public async Task CreateReviewItem_DescriptionOver2000_ThrowsBadRequest() =>
        await Throws<BadRequestException>(() => CreateReview(Review(description: new string('a', 2001))), "Mô tả tối đa 2000 ký tự.");

    [Fact]
    public async Task CreateReviewItem_AttachmentOver500_ThrowsBadRequest() =>
        await Throws<BadRequestException>(() => CreateReview(Review(url: "https://example.com/" + new string('a', 482))),
            "Nguồn đính kèm tối đa 500 ký tự.");

    [Fact]
    public async Task CreateReviewItem_AttachmentNotHttp_ThrowsBadRequest() =>
        await Throws<BadRequestException>(() => CreateReview(Review(url: "ftp://example.com/file.png")),
            "Nguồn đính kèm phải là đường dẫn http hoặc https hợp lệ.");

    // ---------- REPORTREVIEW-DISMISS / REPORTREVIEW-ARCHIVE / REPORTREVIEW-GET-DETAIL ----------

    [Theory]
    [InlineData(Decision.Dismiss)]
    [InlineData(Decision.Archive)]
    public async Task UnknownActor_ThrowsForbidden(Decision decision)
    {
        var item = _h.AddReportItem();
        await Throws<ForbiddenException>(() => Decide(decision, item.Id, actorId: 999));
    }

    [Theory]
    [InlineData(Decision.Dismiss)]
    [InlineData(Decision.Archive)]
    public async Task UnknownItem_ThrowsNotFound(Decision decision)
    {
        _h.AddReportItem();
        await Throws<NotFoundException>(() => Decide(decision, 999));
    }

    [Theory]
    [InlineData(Decision.Dismiss)]
    [InlineData(Decision.Archive)]
    public async Task ItemIsNotAReport_ThrowsBadRequest(Decision decision)
    {
        var item = _h.AddReportItem();
        item.ItemType = ModerationItemType.PublicStoryReview;
        await Throws<BadRequestException>(() => Decide(decision, item.Id), "Mục này không phải mục xử lý báo cáo.");
    }

    [Theory]
    [InlineData(Decision.Dismiss)]
    [InlineData(Decision.Archive)]
    public async Task ClaimOlderThanTwoHours_ThrowsConflict(Decision decision)
    {
        var item = _h.AddReportItem();
        item.ClaimedAt = DateTime.UtcNow.AddHours(-3);
        await Throws<ConflictException>(() => Decide(decision, item.Id),
            "Mục đã quá 2 giờ kể từ lúc nhận và sẽ được trả về hàng đợi. Vui lòng nhận lại.");
    }

    [Theory]
    [InlineData(Decision.Dismiss)]
    [InlineData(Decision.Archive)]
    public async Task ItemWithoutReport_ThrowsBadRequest(Decision decision)
    {
        var item = _h.AddReportItem();
        item.ContentReportId = null;
        await Throws<BadRequestException>(() => Decide(decision, item.Id), "Mục chưa gắn báo cáo để xử lý.");
    }

    [Theory]
    [InlineData(Decision.Dismiss)]
    [InlineData(Decision.Archive)]
    public async Task ReportMissing_ThrowsNotFound(Decision decision)
    {
        var item = _h.AddReportItem();
        item.ContentReportId = 999;
        await Throws<NotFoundException>(() => Decide(decision, item.Id));
    }

    [Theory]
    [InlineData(Decision.Dismiss)]
    [InlineData(Decision.Archive)]
    public async Task ReportAlreadyHandled_ThrowsConflict(Decision decision)
    {
        var item = _h.AddReportItem();
        _h.Reports.Single().Status = ContentReportStatus.ReviewedDismissed;
        await Throws<ConflictException>(() => Decide(decision, item.Id), "Report này đã được xử lý.");
    }

    [Theory]
    [InlineData(Decision.Dismiss)]
    [InlineData(Decision.Archive)]
    [InlineData(Decision.Detail)]
    public async Task ReportedStoryMissing_ThrowsNotFound(Decision decision)
    {
        var item = _h.AddReportItem();
        _h.Reports.Single().StoryId = 999;
        await Throws<NotFoundException>(() => Decide(decision, item.Id));
    }

    [Theory]
    [InlineData(Decision.Dismiss)]
    [InlineData(Decision.Archive)]
    public async Task ReasonOver1000_ThrowsBadRequest(Decision decision)
    {
        var item = _h.AddReportItem();
        await Throws<BadRequestException>(() => Decide(decision, item.Id, reason: new string('a', 1001)), "Lý do tối đa 1000 ký tự.");
        Assert.Equal(ContentReportStatus.Pending, _h.Reports.Single().Status);
    }

    // ---------- MODQUEUE-OPEN ----------

    [Fact]
    public async Task OpenQueueItem_UnknownItem_ThrowsNotFound() =>
        await Throws<NotFoundException>(() => new ModerationQueueService(_h.UnitOfWork.Object, _h.Audit.Object).OpenAsync(Moderator, 999));

    [Fact]
    public async Task OpenQueueItem_UnknownActor_ThrowsForbidden()
    {
        var item = _h.AddReportItem();
        await Throws<ForbiddenException>(() => new ModerationQueueService(_h.UnitOfWork.Object, _h.Audit.Object).OpenAsync(999, item.Id));
    }
}
