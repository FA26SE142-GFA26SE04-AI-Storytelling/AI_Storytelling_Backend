using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.SystemSettings.Services;

/// <summary>
/// Thêm các khóa chưa có trong DB ở phiên bản 1. Idempotent, không động tới khóa đã có. Nhóm MinorRevision và AiFix lấy giá trị
/// đang chạy từ appsettings để lần nâng cấp đầu không đổi hành vi; sau đó DB là nguồn duy nhất.
/// </summary>
public sealed class SystemSettingSeeder(IUnitOfWork unitOfWork, MinorRevisionOptions minorRevision, AiFixOptions aiFix)
{
    /// <summary>Trả về số khóa đã thêm.</summary>
    public async Task<int> SeedAsync(CancellationToken cancellationToken)
    {
        var repository = unitOfWork.Repository<SystemSetting>();
        var existing = (await repository.GetAllAsync(cancellationToken)).Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        var missing = SystemSettingCatalog.All.Where(x => !existing.Contains(x.Key))
            .Select(x => new SystemSetting { Key = x.Key, Value = InitialValue(x) }).ToList();
        if (missing.Count == 0) return 0;

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await repository.AddRangeAsync(missing, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken); // có Id để ghi lịch sử
            await unitOfWork.Repository<SystemSettingHistory>().AddRangeAsync(missing.Select(row => new SystemSettingHistory
            {
                SystemSettingId = row.Id, Version = row.Version, NewValue = row.Value, ChangedAt = row.CreatedAt
            }), cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await unitOfWork.RollbackTransactionAsync(cancellationToken);
            throw;
        }

        return missing.Count;
    }

    private int InitialValue(SystemSettingDefinition definition)
    {
        var value = definition.Key switch
        {
            SystemSettingKeys.MinorRevisionDeadlineDays => minorRevision.EffectiveDeadlineDays,
            SystemSettingKeys.MinorRevisionReminderDaysBefore => minorRevision.EffectiveReminderDaysBefore,
            SystemSettingKeys.AiFixMaxAttemptsPerFinding => aiFix.EffectiveMaxAttemptsPerFinding,
            SystemSettingKeys.AiFixMaxImageRegenerationsPerFinding => aiFix.EffectiveMaxImageRegenerationsPerFinding,
            SystemSettingKeys.AiFixExecutionBudgetSeconds => aiFix.EffectiveExecutionBudgetSeconds,
            _ => definition.Default
        };
        return Math.Clamp(value, definition.Min, definition.Max);
    }
}
