using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.AdminStatistics.DTOs;
using StoryPlatform.Application.Features.AdminStatistics.Interfaces;
using StoryPlatform.Application.Features.CreatorStatistics.Interfaces;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;

namespace StoryPlatform.Application.Features.AdminStatistics.Services;

public partial class AdminStatisticsService : IAdminStatisticsService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICreatorStatisticsService _creatorStatistics;
    private readonly IPlanSettingsProvider? _planSettings;

    public AdminStatisticsService(
        IUnitOfWork unitOfWork, ICreatorStatisticsService creatorStatistics, IPlanSettingsProvider? planSettings = null)
    {
        _unitOfWork = unitOfWork;
        _creatorStatistics = creatorStatistics;
        _planSettings = planSettings;
    }

    private static StatPeriodDto ToPeriod(StatWindow window) => new() { From = window.From, To = window.LastDay };

    private static StatBreakdownRowDto Breakdown(string key, string label, decimal value, decimal total) => new()
    {
        Key = key,
        Label = label,
        Value = value,
        Share = total == 0m ? null : Math.Round(value / total, 4)
    };
}
