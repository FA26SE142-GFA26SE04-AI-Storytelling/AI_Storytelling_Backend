using System.Linq.Expressions;
using Moq;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Badges.DTOs;
using StoryPlatform.Application.Features.Badges.Services;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Badges;

public class BadgeDefinitionServiceTests
{
    private const int ModeratorId = 7;
    private const int AdminId = 1;

    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly Mock<IAuditLogWriter> _audit = new();
    private readonly Mock<INotificationService> _notifications = new();
    private readonly Mock<IMediaStorage> _media = new();
    private readonly List<BadgeDefinition> _definitions = new();
    private readonly List<Badge> _badges = new();
    private readonly List<UserAccount> _users = new();
    private readonly BadgeDefinitionService _sut;

    public BadgeDefinitionServiceTests()
    {
        Wire(_definitions); Wire(_badges); Wire(_users);
        _users.Add(new UserAccount { Id = AdminId, Role = UserRole.Administrator, Status = AccountStatus.Active });
        _users.Add(new UserAccount { Id = 2, Role = UserRole.Administrator, Status = AccountStatus.Suspended });
        _users.Add(new UserAccount { Id = ModeratorId, Role = UserRole.Moderator, Status = AccountStatus.Active });
        _media.Setup(m => m.GetSignedUrlAsync(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string path, TimeSpan _, CancellationToken _) => $"https://signed.test/{path}");
        _media.Setup(m => m.UploadAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string path, Stream _, string _, CancellationToken _) => path);
        _sut = new BadgeDefinitionService(_uow.Object, _audit.Object, _notifications.Object, _media.Object);
    }

    private void Wire<T>(List<T> rows) where T : BaseEntity
    {
        var repo = new Mock<IGenericRepository<T>>();
        repo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<T, bool>>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Expression<Func<T, bool>> p, string? _, CancellationToken _) => (IReadOnlyList<T>)rows.Where(p.Compile()).ToList());
        repo.Setup(r => r.FirstOrDefaultAsync(It.IsAny<Expression<Func<T, bool>>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Expression<Func<T, bool>> p, string? _, CancellationToken _) => rows.FirstOrDefault(p.Compile()));
        repo.Setup(r => r.ExistsAsync(It.IsAny<Expression<Func<T, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Expression<Func<T, bool>> p, CancellationToken _) => rows.Any(p.Compile()));
        repo.Setup(r => r.AddAsync(It.IsAny<T>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((T e, CancellationToken _) => { e.Id = rows.Count == 0 ? 1 : rows.Max(x => x.Id) + 1; rows.Add(e); return e; });
        _uow.Setup(u => u.Repository<T>()).Returns(repo.Object);
    }

    private static BadgeDefinitionWriteRequest Request(string code = "READ_TEN", string criteria = "StoriesCompleted", int threshold = 10) => new()
    {
        Code = code, Name = "Đọc 10 truyện", Description = "Bé đã đọc 10 truyện!", HowToEarn = "Đọc xong 10 truyện nhé!",
        CriteriaType = criteria, Threshold = threshold, DisplayOrder = 8
    };

    private BadgeDefinition Seed(BadgeDefinitionStatus status, string code = "READ_TEN",
        BadgeCriteriaType type = BadgeCriteriaType.StoriesCompleted, int threshold = 10)
    {
        var row = new BadgeDefinition { Id = _definitions.Count + 1, Code = code, Name = "n", Description = "d",
            HowToEarn = "h", CriteriaType = type, Threshold = threshold, Status = status, SubmittedByUserId = ModeratorId };
        _definitions.Add(row);
        return row;
    }

    [Fact]
    public async Task Create_ValidRequest_SavesDraftNormalizesCodeAndAudits()
    {
        var dto = await _sut.CreateAsync(ModeratorId, Request(code: " read_ten "));

        Assert.Equal("READ_TEN", dto.Code);
        Assert.Equal("Draft", dto.Status);
        Assert.Equal(ModeratorId, _definitions.Single().CreatedByUserId);
        _uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
        _audit.Verify(a => a.LogAsync(ModeratorId, "BadgeCreated", "BadgeDefinition", dto.Id, null, It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Create_DuplicateCode_Conflict()
    {
        Seed(BadgeDefinitionStatus.Active);
        var ex = await Assert.ThrowsAsync<ConflictException>(() => _sut.CreateAsync(ModeratorId, Request()));
        Assert.Equal("Mã huy hiệu đã tồn tại.", ex.Message);
    }

    [Theory]
    [InlineData("AB", "Mã huy hiệu chỉ gồm chữ in hoa, số và dấu gạch dưới (3–100 ký tự).")]
    [InlineData("READ-TEN", "Mã huy hiệu chỉ gồm chữ in hoa, số và dấu gạch dưới (3–100 ký tự).")]
    public async Task Create_BadCode_BadRequest(string code, string message)
    {
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreateAsync(ModeratorId, Request(code: code)));
        Assert.Equal(message, ex.Message);
    }

    [Theory]
    [InlineData("Unknown", 1, "Loại điều kiện không hợp lệ.")]
    [InlineData("StoriesCompleted", 0, "Ngưỡng phải từ 1 đến 1000.")]
    [InlineData("StoriesCompleted", 1001, "Ngưỡng phải từ 1 đến 1000.")]
    [InlineData("StreakDays", 366, "Ngưỡng phải từ 1 đến 365.")]
    [InlineData("WordsCollected", 10001, "Ngưỡng phải từ 1 đến 10000.")]
    [InlineData("QuizPerfectRun", 2, "Loại điều kiện này chỉ nhận ngưỡng 1.")]
    [InlineData("RoadmapFinished", 3, "Loại điều kiện này chỉ nhận ngưỡng 1.")]
    public async Task Create_BadCriteria_BadRequest(string criteria, int threshold, string message)
    {
        var ex = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.CreateAsync(ModeratorId, Request(criteria: criteria, threshold: threshold)));
        Assert.Equal(message, ex.Message);
    }

    [Fact]
    public async Task Create_BlankName_BadRequest()
    {
        var blank = Request(); blank.Name = " ";
        Assert.Equal("Tên huy hiệu là bắt buộc và tối đa 100 ký tự.",
            (await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreateAsync(ModeratorId, blank))).Message);
    }

    // ---- Ảnh huy hiệu: chỉ nhận file tải lên kho media, trả link ký ----

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00];

    [Fact]
    public async Task UploadIcon_Draft_StoresStoragePath_ReturnsSignedUrl_DeletesPreviousIcon()
    {
        var row = Seed(BadgeDefinitionStatus.Draft);
        row.IconUrl = "badge-icons/1/old.png";

        var dto = await _sut.UploadIconAsync(ModeratorId, row.Id, Png);

        Assert.Matches(@"^badge-icons/1/[0-9a-f]{32}\.png$", row.IconUrl);
        Assert.Equal($"https://signed.test/{row.IconUrl}", dto.IconUrl);
        _media.Verify(m => m.UploadAsync(row.IconUrl!, It.IsAny<Stream>(), "image/png", It.IsAny<CancellationToken>()), Times.Once);
        _media.Verify(m => m.DeleteAsync("badge-icons/1/old.png", It.IsAny<CancellationToken>()), Times.Once);
        _audit.Verify(a => a.LogAsync(ModeratorId, "BadgeIconUploaded", "BadgeDefinition", row.Id, It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UploadIcon_NotAnImage_BadRequest_AndNothingUploaded()
    {
        var row = Seed(BadgeDefinitionStatus.Draft);

        var ex = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.UploadIconAsync(ModeratorId, row.Id, "<svg onload=x>"u8.ToArray()));

        Assert.Equal("Ảnh huy hiệu chỉ nhận JPG, PNG hoặc WebP.", ex.Message);
        _media.Verify(m => m.UploadAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task UploadIcon_Exactly10Mb_IsAccepted()
    {
        var row = Seed(BadgeDefinitionStatus.Draft);
        var content = new byte[10 * 1024 * 1024];
        Png.CopyTo(content, 0);

        await _sut.UploadIconAsync(ModeratorId, row.Id, content);

        _media.Verify(m => m.UploadAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10 * 1024 * 1024 + 1)]
    public async Task UploadIcon_EmptyOrOver10Mb_BadRequest(int size)
    {
        var row = Seed(BadgeDefinitionStatus.Draft);
        var content = new byte[size];
        if (size > 0) Png.CopyTo(content, 0);

        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _sut.UploadIconAsync(ModeratorId, row.Id, content));

        Assert.Equal("Ảnh huy hiệu phải nhỏ hơn 10 MB.", ex.Message);
    }

    [Theory]
    [InlineData(BadgeDefinitionStatus.PendingApproval)]
    [InlineData(BadgeDefinitionStatus.Active)]
    [InlineData(BadgeDefinitionStatus.Retired)]
    public async Task UploadIcon_NonDraft_Conflict(BadgeDefinitionStatus status)
    {
        var row = Seed(status);

        var ex = await Assert.ThrowsAsync<ConflictException>(() => _sut.UploadIconAsync(ModeratorId, row.Id, Png));

        Assert.Equal("Chỉ đổi ảnh được huy hiệu ở trạng thái nháp.", ex.Message);
    }

    [Fact]
    public async Task Get_IconOutsideMediaStore_IsNeverReturned()
    {
        var row = Seed(BadgeDefinitionStatus.Active);
        row.IconUrl = "https://evil.test/swap-me.png";

        var dto = await _sut.GetAsync(row.Id);

        Assert.Null(dto.IconUrl);
    }

    [Theory]
    [InlineData(BadgeDefinitionStatus.PendingApproval)]
    [InlineData(BadgeDefinitionStatus.Active)]
    [InlineData(BadgeDefinitionStatus.Retired)]
    public async Task UpdateDeleteSubmit_NonDraft_Conflict(BadgeDefinitionStatus status)
    {
        var row = Seed(status);
        Assert.Equal("Chỉ sửa được huy hiệu ở trạng thái nháp.",
            (await Assert.ThrowsAsync<ConflictException>(() => _sut.UpdateAsync(ModeratorId, row.Id, Request()))).Message);
        Assert.Equal("Chỉ xóa được huy hiệu ở trạng thái nháp.",
            (await Assert.ThrowsAsync<ConflictException>(() => _sut.DeleteAsync(ModeratorId, row.Id))).Message);
        Assert.Equal("Chỉ gửi duyệt được huy hiệu ở trạng thái nháp.",
            (await Assert.ThrowsAsync<ConflictException>(() => _sut.SubmitAsync(ModeratorId, row.Id))).Message);
    }

    [Fact]
    public async Task Update_Draft_ChangesFields_AndAllowsKeepingOwnCode()
    {
        var row = Seed(BadgeDefinitionStatus.Draft);
        var dto = await _sut.UpdateAsync(ModeratorId, row.Id, Request(threshold: 12));
        Assert.Equal(12, dto.Threshold);
        Assert.Equal(ModeratorId, row.UpdatedByUserId);
    }

    [Fact]
    public async Task Delete_Draft_SoftDeletes()
    {
        var row = Seed(BadgeDefinitionStatus.Draft);
        await _sut.DeleteAsync(ModeratorId, row.Id);
        Assert.True(row.IsDeleted);
    }

    [Fact]
    public async Task Submit_Draft_LocksAndNotifiesActiveAdminsOnly()
    {
        var row = Seed(BadgeDefinitionStatus.Draft);
        row.RejectionReason = "lý do cũ";

        var dto = await _sut.SubmitAsync(ModeratorId, row.Id);

        Assert.Equal("PendingApproval", dto.Status);
        Assert.Equal(ModeratorId, row.SubmittedByUserId);
        Assert.NotNull(row.SubmittedAt);
        Assert.Null(row.RejectionReason);
        _notifications.Verify(n => n.CreateAsync(AdminId, NotificationType.BadgeApprovalRequested, It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        _notifications.Verify(n => n.CreateAsync(2, It.IsAny<NotificationType>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task List_FiltersByStatus_AndCountsEarned()
    {
        Seed(BadgeDefinitionStatus.Active, code: "AAA");
        Seed(BadgeDefinitionStatus.Draft, code: "BBB");
        _badges.Add(new Badge { Id = 1, ChildProfileId = 1, BadgeCode = "AAA" });
        _badges.Add(new Badge { Id = 2, ChildProfileId = 2, BadgeCode = "AAA" });

        var page = await _sut.ListAsync("Active", null, 1, 20);

        var item = Assert.Single(page.Items);
        Assert.Equal(2, item.EarnedCount);
        Assert.Equal(1, page.TotalCount);
    }

    [Theory]
    [InlineData("Bogus", null, 1, 20, "Trạng thái không hợp lệ.")]
    [InlineData(null, "Bogus", 1, 20, "Loại điều kiện không hợp lệ.")]
    [InlineData(null, null, 0, 20, "Tham số phân trang không hợp lệ.")]
    [InlineData(null, null, 1, 101, "Tham số phân trang không hợp lệ.")]
    public async Task List_BadQuery_BadRequest(string? status, string? criteria, int pageIndex, int pageSize, string message)
    {
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _sut.ListAsync(status, criteria, pageIndex, pageSize));
        Assert.Equal(message, ex.Message);
    }

    [Fact]
    public async Task Get_Missing_NotFound()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetAsync(404));
    }

    [Fact]
    public async Task Approve_Pending_BecomesActive_AndNotifiesSubmitter()
    {
        var row = Seed(BadgeDefinitionStatus.PendingApproval);

        var dto = await _sut.DecideAsync(AdminId, row.Id, new BadgeDecisionRequest(true, null));

        Assert.Equal("Active", dto.Status);
        Assert.Equal(AdminId, row.ReviewedByUserId);
        Assert.NotNull(row.ReviewedAt);
        _audit.Verify(a => a.LogAsync(AdminId, "BadgeApproved", "BadgeDefinition", row.Id, It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
        _notifications.Verify(n => n.CreateAsync(ModeratorId, NotificationType.BadgeApprovalDecided, It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Reject_WithReason_ReturnsToDraftWithReason()
    {
        var row = Seed(BadgeDefinitionStatus.PendingApproval);

        var dto = await _sut.DecideAsync(AdminId, row.Id, new BadgeDecisionRequest(false, "  Tên chưa phù hợp với trẻ  "));

        Assert.Equal("Draft", dto.Status);
        Assert.Equal("Tên chưa phù hợp với trẻ", row.RejectionReason);
        _audit.Verify(a => a.LogAsync(AdminId, "BadgeRejected", "BadgeDefinition", row.Id, It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task Reject_WithoutReason_BadRequest(string? reason)
    {
        var row = Seed(BadgeDefinitionStatus.PendingApproval);
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _sut.DecideAsync(AdminId, row.Id, new BadgeDecisionRequest(false, reason)));
        Assert.Equal("Cần ghi lý do khi từ chối huy hiệu (tối đa 500 ký tự).", ex.Message);
    }

    [Theory]
    [InlineData(BadgeDefinitionStatus.Draft)]
    [InlineData(BadgeDefinitionStatus.Active)]
    [InlineData(BadgeDefinitionStatus.Retired)]
    public async Task Decide_NotPending_Conflict(BadgeDefinitionStatus status)
    {
        var row = Seed(status);
        var ex = await Assert.ThrowsAsync<ConflictException>(() => _sut.DecideAsync(AdminId, row.Id, new BadgeDecisionRequest(true, null)));
        Assert.Equal("Chỉ duyệt được huy hiệu đang chờ duyệt.", ex.Message);
    }

    [Fact]
    public async Task Approve_SameCriteriaAndThresholdAsActive_Conflict()
    {
        Seed(BadgeDefinitionStatus.Active, code: "OLD_TEN");
        var row = Seed(BadgeDefinitionStatus.PendingApproval, code: "NEW_TEN");

        var ex = await Assert.ThrowsAsync<ConflictException>(() => _sut.DecideAsync(AdminId, row.Id, new BadgeDecisionRequest(true, null)));

        Assert.Equal("Đã có huy hiệu đang hoạt động cùng loại điều kiện và ngưỡng.", ex.Message);
        Assert.Equal(BadgeDefinitionStatus.PendingApproval, row.Status);
    }

    [Fact]
    public async Task Approve_SameCriteriaAsRetired_IsAllowed()
    {
        Seed(BadgeDefinitionStatus.Retired, code: "OLD_TEN");
        var row = Seed(BadgeDefinitionStatus.PendingApproval, code: "NEW_TEN");

        var dto = await _sut.DecideAsync(AdminId, row.Id, new BadgeDecisionRequest(true, null));

        Assert.Equal("Active", dto.Status);
    }

    [Fact]
    public async Task Retire_Active_SetsRetired_KeepsEarnedBadges()
    {
        var row = Seed(BadgeDefinitionStatus.Active);
        _badges.Add(new Badge { Id = 1, ChildProfileId = 1, BadgeCode = row.Code });

        var dto = await _sut.RetireAsync(AdminId, row.Id, new BadgeRetireRequest("Thay bằng bản mới"));

        Assert.Equal("Retired", dto.Status);
        Assert.NotNull(row.RetiredAt);
        Assert.False(_badges.Single().IsDeleted);
        Assert.Equal(1, dto.EarnedCount);
    }

    [Theory]
    [InlineData(BadgeDefinitionStatus.Draft)]
    [InlineData(BadgeDefinitionStatus.PendingApproval)]
    [InlineData(BadgeDefinitionStatus.Retired)]
    public async Task Retire_NotActive_Conflict(BadgeDefinitionStatus status)
    {
        var row = Seed(status);
        var ex = await Assert.ThrowsAsync<ConflictException>(() => _sut.RetireAsync(AdminId, row.Id, new BadgeRetireRequest(null)));
        Assert.Equal("Chỉ ngừng được huy hiệu đang hoạt động.", ex.Message);
    }
}
