using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AccessControl.Interfaces;
using StoryPlatform.Application.Features.AccessControl.Services;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.SystemSettings.DTOs;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.SystemSettings.Services;

public sealed class SystemSettingAdminService(
    IUnitOfWork unitOfWork, SystemSettingSeeder seeder, IAuditLogWriter audit, IAccessPolicy? accessPolicy = null)
    : ISystemSettingAdminService
{
    private const int MaxReasonLength = 500;
    private const int MaxPageSize = 100;
    private const string StaleMessage = "Cấu hình vừa được người khác thay đổi. Vui lòng tải lại trang rồi sửa lại.";

    public async Task<IReadOnlyList<SystemSettingDto>> ListAsync(
        string? group, string? role, string? search, CancellationToken cancellationToken = default)
    {
        var rows = await LoadRowsAsync(cancellationToken);
        var names = await LoadNamesAsync(rows.Values.Select(x => x.UpdatedByUserId), cancellationToken);
        var term = search?.Trim();
        return SystemSettingCatalog.All
            .Where(x => !x.HasOwnPage)
            .Where(x => string.IsNullOrWhiteSpace(group) || x.Group == group.Trim())
            .Where(x => string.IsNullOrWhiteSpace(role) || x.AffectedRoles.Any(affected => affected.Code == role.Trim()))
            .Where(x => string.IsNullOrEmpty(term) || new[] { x.Key, x.Name, x.UsedFor }
                .Any(text => text.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .Select(x => ToDto(x, rows, names)).ToList();
    }

    public async Task<SystemSettingDto> UpdateAsync(
        int adminUserId, string key, UpdateSystemSettingRequestDto request, CancellationToken cancellationToken = default)
    {
        await (accessPolicy ?? AccessPolicy.Default(unitOfWork)).EnsureAsync(
            adminUserId, Permissions.Admin.SystemSettingManage,
            deniedMessage: "Chỉ quản trị viên đang hoạt động mới thực hiện được thao tác này.", cancellationToken: cancellationToken);
        var definition = Require(key);
        var reason = request.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > MaxReasonLength)
            throw new BadRequestException($"Hãy nhập lý do thay đổi, tối đa {MaxReasonLength} ký tự.");
        if (request.Value is not { } value || request.Version is not { } version)
            throw new BadRequestException("Hãy gửi đủ giá trị mới và phiên bản đang xem.");

        var rows = await LoadRowsAsync(cancellationToken);
        var current = rows[definition.Key];
        if (current.Version != version) throw new ConflictException(StaleMessage);
        if (current.Value == value) throw new BadRequestException("Giá trị mới giống giá trị đang dùng.");
        var (min, max) = AllowedRange(definition, rows);
        if (value < min || value > max)
            throw new BadRequestException($"{definition.Name}: giá trị phải từ {min} đến {max}.");

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var repository = unitOfWork.Repository<SystemSetting>();
            // GetByIdAsync trả entity được theo dõi nên EF so đúng Version cũ khi lưu; bản FindAsync thì không.
            var row = await repository.GetByIdAsync(current.Id, cancellationToken) ?? throw new NotFoundException("Cấu hình", key);
            if (row.Version != version) throw new ConflictException(StaleMessage);
            var now = DateTime.UtcNow;
            var before = new { row.Key, row.Value, row.Version };
            row.Value = value;
            row.Version = version + 1;
            row.UpdatedByUserId = adminUserId;
            row.UpdatedAt = now;
            repository.Update(row);
            await unitOfWork.Repository<SystemSettingHistory>().AddAsync(new SystemSettingHistory
            {
                SystemSettingId = row.Id, Version = row.Version, OldValue = before.Value, NewValue = value,
                Reason = reason, ChangedByUserId = adminUserId, ChangedAt = now
            }, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await audit.LogAsync(adminUserId, "SystemSettingUpdated", nameof(SystemSetting), row.Id,
                before, new { row.Key, row.Value, row.Version, reason }, cancellationToken);
            await unitOfWork.CommitTransactionAsync(cancellationToken);
            rows[definition.Key] = row;
        }
        catch
        {
            await unitOfWork.RollbackTransactionAsync(cancellationToken);
            throw;
        }

        return ToDto(definition, rows, await LoadNamesAsync([adminUserId], cancellationToken));
    }

    public async Task<PagedResult<SystemSettingHistoryDto>> GetHistoryAsync(
        string key, int pageIndex, int pageSize, CancellationToken cancellationToken = default)
    {
        var settingId = (await LoadRowsAsync(cancellationToken))[Require(key).Key].Id;
        pageIndex = Math.Max(1, pageIndex);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        var (items, total) = await unitOfWork.Repository<SystemSettingHistory>().GetPagedAsync(
            pageIndex, pageSize, x => x.SystemSettingId == settingId, query => query.OrderByDescending(x => x.Version),
            cancellationToken: cancellationToken);
        var names = await LoadNamesAsync(items.Select(x => x.ChangedByUserId), cancellationToken);
        return new PagedResult<SystemSettingHistoryDto>(items.Select(x => new SystemSettingHistoryDto
        {
            Version = x.Version, OldValue = x.OldValue, NewValue = x.NewValue, Reason = x.Reason,
            ChangedByName = NameOf(x.ChangedByUserId, names), ChangedAt = x.ChangedAt
        }).ToList(), total, pageIndex, pageSize);
    }

    private static SystemSettingDefinition Require(string key) =>
        SystemSettingCatalog.Find(key) ?? throw new NotFoundException("Cấu hình", key);

    /// <summary>Mọi khóa trong danh mục đều có dòng: seed lúc khởi động lỗi hoặc chưa chạy thì thêm tại đây.</summary>
    private async Task<Dictionary<string, SystemSetting>> LoadRowsAsync(CancellationToken cancellationToken)
    {
        var repository = unitOfWork.Repository<SystemSetting>();
        var rows = (await repository.GetAllAsync(cancellationToken)).ToDictionary(x => x.Key, StringComparer.Ordinal);
        if (SystemSettingCatalog.All.All(x => rows.ContainsKey(x.Key))) return rows;
        await seeder.SeedAsync(cancellationToken);
        return (await repository.GetAllAsync(cancellationToken)).ToDictionary(x => x.Key, StringComparer.Ordinal);
    }

    /// <summary>Số ngày nhắc trước luôn nhỏ hơn hạn sửa, dù Admin sửa khóa nào trong hai khóa.</summary>
    private static (int Min, int Max) AllowedRange(SystemSettingDefinition definition, IReadOnlyDictionary<string, SystemSetting> rows) =>
        definition.Key switch
        {
            SystemSettingKeys.MinorRevisionDeadlineDays =>
                (Math.Max(definition.Min, rows[SystemSettingKeys.MinorRevisionReminderDaysBefore].Value + 1), definition.Max),
            SystemSettingKeys.MinorRevisionReminderDaysBefore =>
                (definition.Min, Math.Min(definition.Max, rows[SystemSettingKeys.MinorRevisionDeadlineDays].Value - 1)),
            _ => (definition.Min, definition.Max)
        };

    private async Task<Dictionary<int, string?>> LoadNamesAsync(IEnumerable<int?> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.OfType<int>().Distinct().ToList();
        return ids.Count == 0
            ? []
            : (await unitOfWork.Repository<UserAccount>().FindAsync(x => ids.Contains(x.Id), cancellationToken: cancellationToken))
                .ToDictionary(x => x.Id, x => ModerationQueuePolicy.DisplayName(x));
    }

    private static string? NameOf(int? userId, IReadOnlyDictionary<int, string?> names) =>
        userId is { } id && names.TryGetValue(id, out var name) ? name : null;

    private static SystemSettingDto ToDto(SystemSettingDefinition definition, IReadOnlyDictionary<string, SystemSetting> rows,
        IReadOnlyDictionary<int, string?> names)
    {
        var row = rows[definition.Key];
        var (min, max) = AllowedRange(definition, rows);
        return new SystemSettingDto
        {
            Key = definition.Key, Group = definition.Group, GroupLabel = SystemSettingCatalog.GroupLabels[definition.Group],
            Name = definition.Name, Description = definition.DescribeWith(row.Value), UsedFor = definition.UsedFor,
            AffectedRoles = definition.AffectedRoles, Unit = definition.Unit, Value = row.Value, DefaultValue = definition.Default,
            Min = min, Max = max, Version = row.Version,
            HistoryCount = row.Version, // mỗi phiên bản, kể cả phiên bản 1, có đúng một dòng lịch sử
            UpdatedAt = row.UpdatedAt ?? row.CreatedAt, UpdatedByName = NameOf(row.UpdatedByUserId, names)
        };
    }
}
