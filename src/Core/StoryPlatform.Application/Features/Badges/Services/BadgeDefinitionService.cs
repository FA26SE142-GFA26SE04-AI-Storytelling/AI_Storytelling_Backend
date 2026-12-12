using System.Text.Json;
using System.Text.RegularExpressions;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Badges.DTOs;
using StoryPlatform.Application.Features.Badges.Interfaces;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Badges.Services;

/// <summary>Moderator soạn và gửi duyệt huy hiệu; Admin duyệt, từ chối, ngừng. Bé chỉ nhận huy hiệu Active.</summary>
public sealed class BadgeDefinitionService(
    IUnitOfWork uow, IAuditLogWriter audit, INotificationService? notifications = null, IMediaStorage? media = null)
    : IBadgeDefinitionService
{
    private const string Entity = nameof(BadgeDefinition);
    private static readonly Regex CodePattern = new("^[A-Z0-9_]{3,100}$", RegexOptions.Compiled);

    private static readonly IReadOnlyDictionary<BadgeCriteriaType, (string Name, int Max)> Criteria =
        new Dictionary<BadgeCriteriaType, (string, int)>
        {
            [BadgeCriteriaType.StoriesCompleted] = ("Số truyện khác nhau đã đọc xong", 1000),
            [BadgeCriteriaType.StreakDays] = ("Số ngày đọc liên tiếp", 365),
            [BadgeCriteriaType.QuizPerfectRun] = ("Trả lời đúng hết câu hỏi của một truyện", 1),
            [BadgeCriteriaType.WordsCollected] = ("Số từ trong Sổ tay", 10000),
            [BadgeCriteriaType.RoadmapFinished] = ("Hoàn thành lộ trình bố mẹ chọn", 1)
        };

    public IReadOnlyList<BadgeCriteriaTypeDto> CriteriaTypes() =>
        Criteria.Select(c => new BadgeCriteriaTypeDto(c.Key.ToString(), c.Value.Name, 1, c.Value.Max)).ToList();

    public async Task<PagedResult<BadgeDefinitionDto>> ListAsync(
        string? status, string? criteriaType, int pageIndex, int pageSize, CancellationToken ct = default)
    {
        if (pageIndex < 1 || pageSize is < 1 or > 100) throw new BadRequestException("Tham số phân trang không hợp lệ.");
        BadgeDefinitionStatus? statusFilter = status is null ? null
            : Enum.TryParse<BadgeDefinitionStatus>(status, true, out var s) && Enum.IsDefined(s) ? s
            : throw new BadRequestException("Trạng thái không hợp lệ.");
        BadgeCriteriaType? typeFilter = criteriaType is null ? null : ParseCriteria(criteriaType);

        // Danh mục nhỏ (vài chục dòng) nên lọc và phân trang trong bộ nhớ.
        var rows = (await uow.Repository<BadgeDefinition>().FindAsync(d => !d.IsDeleted
                    && (statusFilter == null || d.Status == statusFilter)
                    && (typeFilter == null || d.CriteriaType == typeFilter), cancellationToken: ct))
            .OrderBy(d => d.Status).ThenBy(d => d.DisplayOrder).ThenBy(d => d.Id).ToList();
        var page = rows.Skip((pageIndex - 1) * pageSize).Take(pageSize).ToList();
        var counts = await EarnedCountsAsync(page.Select(d => d.Code).ToList(), ct);
        return new PagedResult<BadgeDefinitionDto>
        {
            Items = await ToDtosAsync(page, counts, ct),
            PageIndex = pageIndex, PageSize = pageSize, TotalCount = rows.Count
        };
    }

    public async Task<BadgeDefinitionDto> GetAsync(int id, CancellationToken ct = default)
    {
        var row = await RowAsync(id, ct);
        return await ToDtoAsync(row, (await EarnedCountsAsync([row.Code], ct)).GetValueOrDefault(row.Code), ct);
    }

    public async Task<BadgeDefinitionDto> CreateAsync(int moderatorId, BadgeDefinitionWriteRequest request, CancellationToken ct = default)
    {
        var row = new BadgeDefinition { Status = BadgeDefinitionStatus.Draft, CreatedByUserId = moderatorId, CreatedAt = DateTime.UtcNow };
        await ApplyAsync(row, request, ct);
        await uow.Repository<BadgeDefinition>().AddAsync(row, ct);
        await uow.SaveChangesAsync(ct);
        await audit.LogAsync(moderatorId, "BadgeCreated", Entity, row.Id, null, Snapshot(row), ct);
        return await ToDtoAsync(row, 0, ct);
    }

    public async Task<BadgeDefinitionDto> UpdateAsync(int moderatorId, int id, BadgeDefinitionWriteRequest request, CancellationToken ct = default)
    {
        var row = await RowAsync(id, ct);
        if (row.Status != BadgeDefinitionStatus.Draft) throw new ConflictException("Chỉ sửa được huy hiệu ở trạng thái nháp.");
        var before = Snapshot(row);
        await ApplyAsync(row, request, ct);
        row.UpdatedByUserId = moderatorId;
        row.UpdatedAt = DateTime.UtcNow;
        uow.Repository<BadgeDefinition>().Update(row);
        await uow.SaveChangesAsync(ct);
        await audit.LogAsync(moderatorId, "BadgeUpdated", Entity, row.Id, before, Snapshot(row), ct);
        return await ToDtoAsync(row, 0, ct);
    }

    public async Task DeleteAsync(int moderatorId, int id, CancellationToken ct = default)
    {
        var row = await RowAsync(id, ct);
        if (row.Status != BadgeDefinitionStatus.Draft) throw new ConflictException("Chỉ xóa được huy hiệu ở trạng thái nháp.");
        row.IsDeleted = true;
        row.UpdatedByUserId = moderatorId;
        row.UpdatedAt = DateTime.UtcNow;
        uow.Repository<BadgeDefinition>().Update(row);
        await uow.SaveChangesAsync(ct);
        await audit.LogAsync(moderatorId, "BadgeDeleted", Entity, row.Id, Snapshot(row), null, ct);
    }

    public async Task<BadgeDefinitionDto> SubmitAsync(int moderatorId, int id, CancellationToken ct = default)
    {
        var row = await RowAsync(id, ct);
        if (row.Status != BadgeDefinitionStatus.Draft) throw new ConflictException("Chỉ gửi duyệt được huy hiệu ở trạng thái nháp.");
        row.Status = BadgeDefinitionStatus.PendingApproval;
        row.SubmittedByUserId = moderatorId;
        row.SubmittedAt = DateTime.UtcNow;
        row.RejectionReason = null;
        row.UpdatedAt = row.SubmittedAt;
        uow.Repository<BadgeDefinition>().Update(row);
        await uow.SaveChangesAsync(ct);
        await audit.LogAsync(moderatorId, "BadgeSubmittedForApproval", Entity, row.Id,
            new { status = BadgeDefinitionStatus.Draft.ToString() }, new { status = row.Status.ToString() }, ct);

        if (notifications is not null)
        {
            var now = DateTime.UtcNow;
            var admins = await uow.Repository<UserAccount>().FindAsync(u => u.Role == UserRole.Administrator
                && u.Status == AccountStatus.Active && !u.IsDeleted && (u.LockedUntil == null || u.LockedUntil <= now),
                cancellationToken: ct);
            var payload = JsonSerializer.Serialize(new { badgeId = row.Id, code = row.Code, name = row.Name, submittedByUserId = moderatorId });
            foreach (var admin in admins)
                await notifications.CreateAsync(admin.Id, NotificationType.BadgeApprovalRequested, payload, ct);
        }

        return await ToDtoAsync(row, 0, ct);
    }

    /// <summary>
    /// Đổi ảnh huy hiệu bằng file tải lên kho media (chỉ bản nháp). Ảnh nằm trong kho của hệ thống nên không thể bị
    /// thay sau khi Admin duyệt; DB lưu đường dẫn lưu trữ, link ký được tạo mỗi lần đọc.
    /// </summary>
    public async Task<BadgeDefinitionDto> UploadIconAsync(int moderatorId, int id, byte[] content, CancellationToken ct = default)
    {
        var storage = media ?? throw new InvalidOperationException("IMediaStorage is not registered.");
        var row = await RowAsync(id, ct);
        if (row.Status != BadgeDefinitionStatus.Draft) throw new ConflictException("Chỉ đổi ảnh được huy hiệu ở trạng thái nháp.");
        if (content.Length == 0 || content.Length > BadgeIcons.MaxBytes) throw new BadRequestException("Ảnh huy hiệu phải nhỏ hơn 10 MB.");
        var extension = BadgeIcons.ExtensionOf(content)
                        ?? throw new BadRequestException("Ảnh huy hiệu chỉ nhận JPG, PNG hoặc WebP.");

        var mime = extension switch { "png" => "image/png", "webp" => "image/webp", _ => "image/jpeg" };
        var previous = row.IconUrl;
        var path = $"{BadgeIcons.StoragePrefix}{row.Id}/{Guid.NewGuid():N}.{extension}";
        await using (var stream = new MemoryStream(content))
        {
            await storage.UploadAsync(path, stream, mime, ct);
        }

        row.IconUrl = path;
        row.UpdatedByUserId = moderatorId;
        row.UpdatedAt = DateTime.UtcNow;
        uow.Repository<BadgeDefinition>().Update(row);
        await uow.SaveChangesAsync(ct);
        await audit.LogAsync(moderatorId, "BadgeIconUploaded", Entity, row.Id,
            new { iconPath = previous }, new { iconPath = path }, ct);

        if (BadgeIcons.IsStored(previous))
        {
            try { await storage.DeleteAsync(previous!, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { /* ảnh mồ côi không chặn việc đổi ảnh */ }
        }

        return await ToDtoAsync(row, 0, ct);
    }

    private async Task ApplyAsync(BadgeDefinition row, BadgeDefinitionWriteRequest r, CancellationToken ct)
    {
        var code = (r.Code ?? string.Empty).Trim().ToUpperInvariant();
        if (!CodePattern.IsMatch(code))
            throw new BadRequestException("Mã huy hiệu chỉ gồm chữ in hoa, số và dấu gạch dưới (3–100 ký tự).");
        var name = Required(r.Name, 100, "Tên huy hiệu là bắt buộc và tối đa 100 ký tự.");
        var description = Required(r.Description, 300, "Mô tả là bắt buộc và tối đa 300 ký tự.");
        var how = Required(r.HowToEarn, 300, "Cách đạt là bắt buộc và tối đa 300 ký tự.");
        var type = ParseCriteria(r.CriteriaType);
        var max = Criteria[type].Max;
        if (max == 1 && r.Threshold != 1) throw new BadRequestException("Loại điều kiện này chỉ nhận ngưỡng 1.");
        if (r.Threshold < 1 || r.Threshold > max) throw new BadRequestException($"Ngưỡng phải từ 1 đến {max}.");
        if (r.DisplayOrder is < 0 or > 1000) throw new BadRequestException("Thứ tự hiển thị phải từ 0 đến 1000.");
        var rowId = row.Id;
        if (await uow.Repository<BadgeDefinition>().ExistsAsync(d => d.Code == code && !d.IsDeleted && d.Id != rowId, ct))
            throw new ConflictException("Mã huy hiệu đã tồn tại.");

        row.Code = code; row.Name = name; row.Description = description; row.HowToEarn = how;
        row.CriteriaType = type; row.Threshold = r.Threshold; row.DisplayOrder = r.DisplayOrder;
    }

    private static string Required(string? value, int max, string message)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0 || trimmed.Length > max) throw new BadRequestException(message);
        return trimmed;
    }

    private static BadgeCriteriaType ParseCriteria(string? value) =>
        Enum.TryParse<BadgeCriteriaType>(value, true, out var t) && Enum.IsDefined(t) && !int.TryParse(value, out _)
            ? t : throw new BadRequestException("Loại điều kiện không hợp lệ.");

    private async Task<BadgeDefinition> RowAsync(int id, CancellationToken ct) =>
        await uow.Repository<BadgeDefinition>().FirstOrDefaultAsync(d => d.Id == id && !d.IsDeleted, cancellationToken: ct)
        ?? throw new NotFoundException(Entity, id);

    private async Task<Dictionary<string, int>> EarnedCountsAsync(List<string> codes, CancellationToken ct) =>
        codes.Count == 0 ? new() : (await uow.Repository<Badge>().FindAsync(b => codes.Contains(b.BadgeCode) && !b.IsDeleted, cancellationToken: ct))
            .GroupBy(b => b.BadgeCode).ToDictionary(g => g.Key, g => g.Count());

    private static object Snapshot(BadgeDefinition d) => new
    {
        d.Code, d.Name, d.Description, d.HowToEarn, iconPath = d.IconUrl, criteriaType = d.CriteriaType.ToString(),
        d.Threshold, d.DisplayOrder, status = d.Status.ToString()
    };

    private async Task<List<BadgeDefinitionDto>> ToDtosAsync(
        IEnumerable<BadgeDefinition> rows, IReadOnlyDictionary<string, int> counts, CancellationToken ct)
    {
        var result = new List<BadgeDefinitionDto>();
        foreach (var row in rows) result.Add(await ToDtoAsync(row, counts.GetValueOrDefault(row.Code), ct));
        return result;
    }

    private async Task<BadgeDefinitionDto> ToDtoAsync(BadgeDefinition d, int earned, CancellationToken ct) => new()
    {
        Id = d.Id, Code = d.Code, Name = d.Name, Description = d.Description, HowToEarn = d.HowToEarn,
        IconUrl = await BadgeIcons.SignAsync(media, d.IconUrl, ct),
        CriteriaType = d.CriteriaType.ToString(), Threshold = d.Threshold, DisplayOrder = d.DisplayOrder,
        Status = d.Status.ToString(), EarnedCount = earned, CreatedByUserId = d.CreatedByUserId,
        SubmittedByUserId = d.SubmittedByUserId, SubmittedAt = d.SubmittedAt, ReviewedByUserId = d.ReviewedByUserId,
        ReviewedAt = d.ReviewedAt, RejectionReason = d.RejectionReason, RetiredAt = d.RetiredAt,
        CreatedAt = d.CreatedAt, UpdatedAt = d.UpdatedAt
    };

    public async Task<BadgeDefinitionDto> DecideAsync(int adminId, int id, BadgeDecisionRequest request, CancellationToken ct = default)
    {
        var row = await RowAsync(id, ct);
        if (row.Status != BadgeDefinitionStatus.PendingApproval) throw new ConflictException("Chỉ duyệt được huy hiệu đang chờ duyệt.");
        var reason = request.Reason?.Trim();
        if (!request.Approved && (string.IsNullOrEmpty(reason) || reason.Length > 500))
            throw new BadRequestException("Cần ghi lý do khi từ chối huy hiệu (tối đa 500 ký tự).");
        if (request.Approved)
        {
            var (type, threshold, rowId) = (row.CriteriaType, row.Threshold, row.Id);
            if (await uow.Repository<BadgeDefinition>().ExistsAsync(d => d.Id != rowId && !d.IsDeleted
                    && d.Status == BadgeDefinitionStatus.Active && d.CriteriaType == type && d.Threshold == threshold, ct))
                throw new ConflictException("Đã có huy hiệu đang hoạt động cùng loại điều kiện và ngưỡng.");
        }

        row.Status = request.Approved ? BadgeDefinitionStatus.Active : BadgeDefinitionStatus.Draft;
        row.RejectionReason = request.Approved ? null : reason;
        row.ReviewedByUserId = adminId;
        row.ReviewedAt = DateTime.UtcNow;
        row.UpdatedAt = row.ReviewedAt;
        uow.Repository<BadgeDefinition>().Update(row);
        await uow.SaveChangesAsync(ct);
        await audit.LogAsync(adminId, request.Approved ? "BadgeApproved" : "BadgeRejected", Entity, row.Id,
            new { status = BadgeDefinitionStatus.PendingApproval.ToString() },
            new { status = row.Status.ToString(), reason = row.RejectionReason }, ct);

        if (notifications is not null && row.SubmittedByUserId is int submitter)
        {
            var payload = JsonSerializer.Serialize(new { badgeId = row.Id, code = row.Code, name = row.Name, approved = request.Approved, reason = row.RejectionReason });
            await notifications.CreateAsync(submitter, NotificationType.BadgeApprovalDecided, payload, ct);
        }

        return await ToDtoAsync(row, 0, ct);
    }

    public async Task<BadgeDefinitionDto> RetireAsync(int adminId, int id, BadgeRetireRequest request, CancellationToken ct = default)
    {
        var row = await RowAsync(id, ct);
        if (row.Status != BadgeDefinitionStatus.Active) throw new ConflictException("Chỉ ngừng được huy hiệu đang hoạt động.");
        var reason = request.Reason?.Trim();
        if (reason is { Length: > 500 }) throw new BadRequestException("Lý do ngừng tối đa 500 ký tự.");
        row.Status = BadgeDefinitionStatus.Retired;
        row.RetiredAt = DateTime.UtcNow;
        row.UpdatedAt = row.RetiredAt;
        uow.Repository<BadgeDefinition>().Update(row);
        await uow.SaveChangesAsync(ct);
        await audit.LogAsync(adminId, "BadgeRetired", Entity, row.Id,
            new { status = BadgeDefinitionStatus.Active.ToString() }, new { status = row.Status.ToString(), reason }, ct);
        // Không đụng bảng badges: bé đã nhận thì giữ.
        return await ToDtoAsync(row, (await EarnedCountsAsync([row.Code], ct)).GetValueOrDefault(row.Code), ct);
    }
}

/// <summary>Ảnh huy hiệu: chỉ file trong kho media của hệ thống (đường dẫn có tiền tố riêng), trả ra bằng link ký.</summary>
public static class BadgeIcons
{
    public const string StoragePrefix = "badge-icons/";
    public const int MaxBytes = 10 * 1024 * 1024;
    private static readonly TimeSpan LinkLifetime = TimeSpan.FromHours(12);

    public static bool IsStored(string? path) =>
        path != null && path.StartsWith(StoragePrefix, StringComparison.Ordinal);

    /// <summary>
    /// Link ký cho ảnh trong kho. Giá trị khác (link ngoài nhập trước khi có upload) trả null: ảnh ngoài có thể bị thay
    /// sau khi duyệt nên không bao giờ đưa tới trẻ.
    /// </summary>
    public static async Task<string?> SignAsync(IMediaStorage? media, string? path, CancellationToken ct) =>
        media is not null && IsStored(path)
            ? await media.TryGetSignedUrlAsync(path, LinkLifetime, null, ct)
            : null;

    /// <summary>Đuôi ảnh theo đầu file thật (không tin Content-Type); null nếu không phải JPG, PNG hay WebP.</summary>
    public static string? ExtensionOf(byte[] c)
    {
        if (c.Length >= 3 && c[0] == 0xFF && c[1] == 0xD8 && c[2] == 0xFF) return "jpg";
        if (c.Length >= 8 && c[0] == 0x89 && c[1] == 0x50 && c[2] == 0x4E && c[3] == 0x47) return "png";
        if (c.Length >= 12 && c[0] == 'R' && c[1] == 'I' && c[2] == 'F' && c[3] == 'F'
            && c[8] == 'W' && c[9] == 'E' && c[10] == 'B' && c[11] == 'P') return "webp";
        return null;
    }
}
