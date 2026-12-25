using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.SystemSettings.Interfaces;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.SystemSettings.Services;

/// <summary>Đọc thẳng DB, không cache: Admin sửa xong thì mọi instance dùng giá trị mới ở lần đọc kế tiếp.</summary>
public sealed class SystemSettingsProvider(IUnitOfWork unitOfWork) : ISystemSettingsProvider
{
    public async Task<int> GetIntAsync(string key, CancellationToken cancellationToken = default)
    {
        var definition = SystemSettingCatalog.Get(key);
        var repository = unitOfWork.Repository<SystemSetting>();
        var row = repository is null
            ? null
            : await repository.FirstOrDefaultAsync(x => x.Key == key, cancellationToken: cancellationToken);
        // Kẹp lại phòng khi DB bị sửa tay ngoài khoảng.
        return row is null ? definition.Default : Math.Clamp(row.Value, definition.Min, definition.Max);
    }
}
