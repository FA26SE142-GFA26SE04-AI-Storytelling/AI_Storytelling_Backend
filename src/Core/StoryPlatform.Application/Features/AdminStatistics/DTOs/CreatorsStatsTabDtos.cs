using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.CreatorStatistics.DTOs;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.AdminStatistics.DTOs;

public enum CreatorSortBy { ValidReads, EstimatedEarnings, Views, StoriesCreated, Favorites }
public enum SortDirection { Desc, Asc }

public class CreatorsStatsQuery : AdminStatisticsQueryDto
{
    public List<CreatorTier> Tiers { get; set; } = [];
    public List<AccountStatus> Statuses { get; set; } = [];

    /// <summary>Loại tác giả: ContentCreator (nhà sáng tạo), User (phụ huynh). Bỏ trống = tất cả.</summary>
    public List<UserRole> AuthorRoles { get; set; } = [];
    public string? Search { get; set; }
    public CreatorSortBy SortBy { get; set; } = CreatorSortBy.ValidReads;
    public SortDirection SortDir { get; set; } = SortDirection.Desc;
    public int PageIndex { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

public class CreatorsStatsTabDto : AdminStatisticsBaseDto
{
    public PagedResult<AdminCreatorStatisticsRowDto> Creators { get; set; } = new();
    public List<StatBreakdownRowDto> ByTier { get; set; } = [];
    public List<StatBreakdownRowDto> CreditsUsedBySource { get; set; } = [];

    /// <summary>Số phụ huynh có truyện chia sẻ trong bảng (không tính vào TotalCreators).</summary>
    public int ParentAuthors { get; set; }

    /// <summary>Thu nhập theo loại tác giả; luôn đủ hai dòng ContentCreator, User và cộng lại bằng estimatedEarnings.</summary>
    public List<StatBreakdownRowDto> EarningsByRole { get; set; } = [];

    /// <summary>Lượt đọc hợp lệ theo loại tác giả; cùng quy tắc với <see cref="EarningsByRole"/>.</summary>
    public List<StatBreakdownRowDto> ValidReadsByRole { get; set; } = [];
}
