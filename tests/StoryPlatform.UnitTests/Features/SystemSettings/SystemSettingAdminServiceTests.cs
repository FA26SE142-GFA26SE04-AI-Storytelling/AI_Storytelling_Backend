using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.SystemSettings;
using StoryPlatform.Application.Features.SystemSettings.DTOs;
using StoryPlatform.Application.Features.SystemSettings.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests.Features.SystemSettings;

public sealed class SystemSettingAdminServiceTests
{
    private const int AdminId = 1;
    private const string Claim = SystemSettingKeys.ModerationClaimTimeoutHours;
    private readonly InMemoryUnitOfWork _store = new();
    private readonly Mock<IAuditLogWriter> _audit = new();
    private readonly SystemSettingAdminService _sut;

    public SystemSettingAdminServiceTests()
    {
        _store.Seed(new UserAccount { Id = AdminId, Role = UserRole.Administrator, Status = AccountStatus.Active, Username = "admin_demo", FullName = "Admin Demo" });
        _store.Seed(new UserAccount { Id = 11, Role = UserRole.Moderator, Status = AccountStatus.Active, Username = "moderator_demo1" });
        _sut = new SystemSettingAdminService(_store, new SystemSettingSeeder(_store, new(), new()), _audit.Object);
    }

    private static UpdateSystemSettingRequestDto Change(int? value, int? version = 1, string? reason = "Theo yêu cầu vận hành") =>
        new() { Value = value, Version = version, Reason = reason };

    private Task<SystemSettingDto> Update(string key, int value, int version = 1) => _sut.UpdateAsync(AdminId, key, Change(value, version));

    [Fact]
    public async Task List_ReturnsAllSettings_WithTheLiveValueInTheDescription()
    {
        await Update(Claim, 5);

        var items = await _sut.ListAsync(null, null, null);

        // Khóa có trang riêng không lẫn vào danh sách chung.
        Assert.Equal(SystemSettingCatalog.All.Where(x => x.Key != SystemSettingKeys.TaleEnabled).Select(x => x.Key), items.Select(x => x.Key));
        var item = items[0];
        Assert.Equal((Claim, "Moderation", "Hàng đợi kiểm duyệt", "Integer", "giờ"), (item.Key, item.Group, item.GroupLabel, item.DataType, item.Unit));
        Assert.Equal((5, 2, 1, 24, 2, 2), (item.Value, item.DefaultValue, item.Min, item.Max, item.Version, item.HistoryCount));
        Assert.Contains("giữ được 5 giờ", item.Description);
        Assert.Equal("Admin Demo", item.UpdatedByName);
        Assert.Equal(("Moderator", "Kiểm duyệt viên"), (item.AffectedRoles.Single().Code, item.AffectedRoles.Single().Name));
        Assert.Null(items[1].UpdatedByName);
    }

    [Theory]
    [InlineData("Roadmap", null, null, 2)]
    [InlineData(null, "User", "lượt trả lại", 1)]
    [InlineData(null, null, "CLAIMTIMEOUT", 1)]
    [InlineData(null, null, "khiếu nại kết quả", 1)]
    [InlineData("Event", "Moderator", null, 1)]
    [InlineData("AiFix", "Moderator", null, 0)]
    [InlineData(" ", " ", " ", 22)]
    public async Task List_FiltersByGroupRoleAndText(string? group, string? role, string? search, int expected) =>
        Assert.Equal(expected, (await _sut.ListAsync(group, role, search)).Count);

    [Fact]
    public async Task Update_RaisesTheVersion_WritesHistoryAndAudit_InOneTransaction()
    {
        await _sut.ListAsync(null, null, null); // seed trước để chỉ đếm giao dịch của lần sửa
        _store.Calls.Clear();

        var result = await _sut.UpdateAsync(AdminId, Claim, Change(3, reason: "  Hàng đợi đông  "));

        Assert.Equal((3, 2, 2), (result.Value, result.Version, result.HistoryCount));
        Assert.Equal(["begin", "commit"], _store.Calls);
        var row = _store.Items<SystemSetting>().Single(x => x.Key == Claim);
        Assert.Equal((3, 2, (int?)AdminId), (row.Value, row.Version, row.UpdatedByUserId));
        Assert.NotNull(row.UpdatedAt);
        var history = _store.Items<SystemSettingHistory>().Single(x => x.SystemSettingId == row.Id && x.Version == 2);
        Assert.Equal(((int?)2, 3, "Hàng đợi đông", (int?)AdminId), (history.OldValue, history.NewValue, history.Reason, history.ChangedByUserId));
        _audit.Verify(x => x.LogAsync(AdminId, "SystemSettingUpdated", nameof(SystemSetting), row.Id,
            It.IsNotNull<object>(), It.IsNotNull<object>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Update_WhenTheAuditFails_RollsBack()
    {
        await _sut.ListAsync(null, null, null);
        _store.Calls.Clear();
        _audit.Setup(x => x.LogAsync(It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(),
            It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException());

        await Assert.ThrowsAsync<InvalidOperationException>(() => Update(Claim, 3));

        Assert.Equal(["begin", "rollback"], _store.Calls);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(25)]
    public async Task Update_OutOfRange_NamesTheLimits(int value)
    {
        var error = await Assert.ThrowsAsync<BadRequestException>(() => Update(Claim, value));
        Assert.Equal("Thời gian giữ mục đã nhận: giá trị phải từ 1 đến 24.", error.Message);
        Assert.Equal(2, _store.Items<SystemSetting>().Single(x => x.Key == Claim).Value);
    }

    [Fact]
    public async Task Update_SameValue_IsRejected() =>
        Assert.Equal("Giá trị mới giống giá trị đang dùng.", (await Assert.ThrowsAsync<BadRequestException>(() => Update(Claim, 2))).Message);

    [Fact]
    public async Task Update_ReasonIsRequired_AndAtMost500Characters()
    {
        foreach (var reason in new[] { null, "   ", new string('a', 501) })
            await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdateAsync(AdminId, Claim, Change(3, reason: reason)));
        Assert.Equal(3, (await _sut.UpdateAsync(AdminId, Claim, Change(3, reason: new string('a', 500)))).Value);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(3, null)]
    public async Task Update_MissingValueOrVersion_IsRejected(int? value, int? version) =>
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdateAsync(AdminId, Claim, Change(value, version)));

    [Fact]
    public async Task Update_StaleVersion_Conflicts_AndKeepsTheFirstChange()
    {
        await Update(Claim, 3);
        await Assert.ThrowsAsync<ConflictException>(() => Update(Claim, 4));
        Assert.Equal(3, _store.Items<SystemSetting>().Single(x => x.Key == Claim).Value);
    }

    [Fact]
    public async Task UnknownKey_IsNotFound()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => Update("Khong_CoKhoaNay", 3));
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetHistoryAsync("Khong_CoKhoaNay", 1, 20));
    }

    [Fact]
    public async Task Update_ByModerator_IsForbidden() =>
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.UpdateAsync(11, Claim, Change(3)));

    [Fact]
    public async Task ReminderMustStayBelowTheDeadline_WhicheverIsEdited()
    {
        // Mặc định: hạn 14, nhắc trước 3.
        await Assert.ThrowsAsync<BadRequestException>(() => Update(SystemSettingKeys.MinorRevisionReminderDaysBefore, 14));
        await Assert.ThrowsAsync<BadRequestException>(() => Update(SystemSettingKeys.MinorRevisionDeadlineDays, 3));
        Assert.Equal(4, (await Update(SystemSettingKeys.MinorRevisionDeadlineDays, 4)).Value);

        var items = await _sut.ListAsync("MinorRevision", null, null);
        Assert.Equal((4, 90), (items[0].Min, items[0].Max));
        Assert.Equal((0, 3), (items[1].Min, items[1].Max));
    }

    [Fact]
    public async Task History_IsNewestFirst_AndPaged()
    {
        await Update(Claim, 3);
        await Update(Claim, 4, version: 2);

        var first = await _sut.GetHistoryAsync(Claim, 1, 2);
        var last = await _sut.GetHistoryAsync(Claim, 2, 2);

        Assert.Equal(3, first.TotalCount);
        Assert.Equal([3, 2], first.Items.Select(x => x.Version));
        Assert.Equal(((int?)3, 4, "Theo yêu cầu vận hành", "Admin Demo"),
            (first.Items[0].OldValue, first.Items[0].NewValue, first.Items[0].Reason, first.Items[0].ChangedByName));
        Assert.Equal((1, (int?)null, 2, (string?)null), (last.Items.Single().Version, last.Items.Single().OldValue, last.Items.Single().NewValue, last.Items.Single().ChangedByName));
    }
}
