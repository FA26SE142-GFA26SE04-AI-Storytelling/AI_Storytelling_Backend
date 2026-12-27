using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.PlanBenefits.DTOs;
using StoryPlatform.Application.Features.PlanBenefits.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.UnitTests.Features.TokenQuota;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.PlanBenefits;

public sealed class PlanSettingsServiceTests
{
    private const int AdminId = 1;
    private readonly InMemoryUnitOfWork _uow = new();
    private readonly Mock<IAuditLogWriter> _audit = new();
    private readonly PlanSettingsService _sut;

    public PlanSettingsServiceTests()
    {
        _uow.Seed(new PlanSettings { Id = PlanSettings.SingletonId });
        _uow.Seed(new UserAccount { Id = AdminId, Role = UserRole.Administrator, Status = AccountStatus.Active, Username = "admin_demo" });
        _sut = new PlanSettingsService(_uow, new PlanSettingsProvider(_uow), _audit.Object);
    }

    private static UpdatePlanSettingsRequestDto Defaults() => new()
    {
        ReadingFundPercent = 30, CreativeFundPercent = 10, CreatorMonthlyAiCredits = 2, CreatorMonthlySubmitCredits = 5,
        PartnerMonthlyAiCredits = 6, PartnerMonthlySubmitCredits = 10, MinimumReadSeconds = 60, TrialAiCredits = 1,
        FreeMaxChildProfiles = 1, FreeWeeklyNewLibraryStories = 3, FreeCanCopyRoadmapTemplates = false,
        FreeReadAloudPerMonth = 5, FreeWritingAssistPerDay = 5, CreatorWritingAssistPerDay = 20, PartnerWritingAssistPerDay = 40
    };

    [Fact]
    public async Task Get_ReturnsDefaults()
    {
        var settings = await _sut.GetAsync();

        Assert.Equal((30, 10, 2, 5, 60, 1, 1, (int?)7), (settings.ReadingFundPercent, settings.CreativeFundPercent,
            settings.CreatorMonthlyAiCredits, settings.CreatorMonthlySubmitCredits, settings.MinimumReadSeconds,
            settings.TrialAiCredits, settings.FreeMaxChildProfiles, settings.FreeWeeklyNewLibraryStories));
        AssertValidReadLimits((3, 10, 200), settings);
        AssertPartnerCriteria((90, 10, 60, 600), settings);
        Assert.Equal(0, settings.PartnerMaxViolationRemovals);
    }

    [Fact]
    public async Task Update_ValidReadLimits_AreSavedAndReturned()
    {
        var request = ValidReadLimitsRequest(4, 7, 50);

        AssertValidReadLimits((4, 7, 50), await _sut.UpdateAsync(AdminId, request));
        AssertValidReadLimits((4, 7, 50), await _sut.GetAsync());
    }

    [Fact]
    public async Task Update_PartnerCriteria_AreSavedAuditedAndReturned()
    {
        object? after = null;
        _audit.Setup(writer => writer.LogAsync(AdminId, "PlanSettingsUpdated", nameof(PlanSettings), PlanSettings.SingletonId,
                It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()))
            .Callback<int?, string, string, int, object?, object?, CancellationToken>((_, _, _, _, _, a, _) => after = a)
            .Returns(Task.CompletedTask);

        var result = await _sut.UpdateAsync(AdminId, PartnerCriteriaRequest(30, 3, 50, 100));

        AssertPartnerCriteria((30, 3, 50, 100), result);
        AssertPartnerCriteria((30, 3, 50, 100), await _sut.GetAsync());
        _audit.Verify(writer => writer.LogAsync(AdminId, "PlanSettingsUpdated", nameof(PlanSettings), PlanSettings.SingletonId,
            It.IsAny<object?>(), It.Is<object?>(value => ((PlanSettingsDto)value!).PartnerWindowDays == 30),
            It.IsAny<CancellationToken>()), Times.Once);
        AssertPartnerCriteria((30, 3, 50, 100), (PlanSettingsDto)after!);
    }

    [Fact]
    public async Task Update_PartnerCriteriaOmitted_KeepsStoredValues()
    {
        await _sut.UpdateAsync(AdminId, PartnerCriteriaRequest(45, 5, 70, 300));

        AssertPartnerCriteria((45, 5, 70, 300), await _sut.UpdateAsync(AdminId, Defaults()));
        AssertPartnerCriteria((45, 5, 70, 300), await _sut.GetAsync());
    }

    [Fact]
    public async Task Update_PartnerMaxViolationRemovals_SavesAuditedBeforeAfter_AndKeepsWhenOmitted()
    {
        object? before = null, after = null;
        _audit.Setup(writer => writer.LogAsync(AdminId, "PlanSettingsUpdated", nameof(PlanSettings), PlanSettings.SingletonId,
                It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()))
            .Callback<int?, string, string, int, object?, object?, CancellationToken>((_, _, _, _, b, a, _) => (before, after) = (b, a))
            .Returns(Task.CompletedTask);
        var request = Defaults();
        request.PartnerMaxViolationRemovals = 2;

        Assert.Equal(2, (await _sut.UpdateAsync(AdminId, request)).PartnerMaxViolationRemovals);
        Assert.Equal(0, ((PlanSettingsDto)before!).PartnerMaxViolationRemovals);
        Assert.Equal(2, ((PlanSettingsDto)after!).PartnerMaxViolationRemovals);
        request.PartnerMaxViolationRemovals = null;
        Assert.Equal(2, (await _sut.UpdateAsync(AdminId, request)).PartnerMaxViolationRemovals);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(51)]
    public async Task Update_PartnerMaxViolationRemovalsOutOfRange_Throws(int value)
    {
        var request = Defaults();
        request.PartnerMaxViolationRemovals = value;

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdateAsync(AdminId, request));

        Assert.Equal("Số truyện bị gỡ vì vi phạm tối đa để lên đối tác phải từ 0 đến 50.", error.Message);
    }

    [Theory]
    [InlineData(29, null, null, null, "Số ngày tính tiêu chí đối tác phải từ 30 đến 365.")]
    [InlineData(366, null, null, null, "Số ngày tính tiêu chí đối tác phải từ 30 đến 365.")]
    [InlineData(null, 0, null, null, "Số truyện công khai tối thiểu để lên đối tác phải từ 1 đến 1000.")]
    [InlineData(null, 1001, null, null, "Số truyện công khai tối thiểu để lên đối tác phải từ 1 đến 1000.")]
    [InlineData(null, null, -1, null, "Tỷ lệ đọc hết tối thiểu để lên đối tác phải từ 0 đến 100%.")]
    [InlineData(null, null, 101, null, "Tỷ lệ đọc hết tối thiểu để lên đối tác phải từ 0 đến 100%.")]
    [InlineData(null, null, null, -1, "Số lượt đọc hợp lệ tối thiểu để lên đối tác phải từ 0 đến 1.000.000.")]
    [InlineData(null, null, null, 1_000_001, "Số lượt đọc hợp lệ tối thiểu để lên đối tác phải từ 0 đến 1.000.000.")]
    public async Task Update_PartnerCriterionOutOfRange_Throws(int? days, int? stories, int? percent, int? reads, string message)
    {
        var exception = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.UpdateAsync(AdminId, PartnerCriteriaRequest(days, stories, percent, reads)));

        Assert.Equal(message, exception.Message);
    }

    [Theory]
    [InlineData(30, 1, 0, 0)]
    [InlineData(365, 1000, 100, 1_000_000)]
    public async Task Update_PartnerCriterionAtBoundary_Saves(int days, int stories, int percent, int reads)
    {
        await _sut.UpdateAsync(AdminId, PartnerCriteriaRequest(days, stories, percent, reads));

        AssertPartnerCriteria((days, stories, percent, reads), await _sut.GetAsync());
    }

    [Fact]
    public async Task Update_ValidReadLimitsOmitted_KeepsStoredValues()
    {
        await _sut.UpdateAsync(AdminId, ValidReadLimitsRequest(4, 7, 50));

        AssertValidReadLimits((4, 7, 50), await _sut.UpdateAsync(AdminId, Defaults()));
        AssertValidReadLimits((4, 7, 50), await _sut.GetAsync());
    }

    [Theory]
    [InlineData(0, null, null, "Số lượt mỗi truyện của một trẻ mỗi ngày phải từ 1 đến 10.")]
    [InlineData(11, null, null, "Số lượt mỗi truyện của một trẻ mỗi ngày phải từ 1 đến 10.")]
    [InlineData(null, 0, null, "Số lượt mỗi trẻ mỗi ngày phải từ 1 đến 100.")]
    [InlineData(null, 101, null, "Số lượt mỗi trẻ mỗi ngày phải từ 1 đến 100.")]
    [InlineData(null, null, 0, "Số lượt mỗi gia đình mỗi tháng phải từ 1 đến 3000.")]
    [InlineData(null, null, 3001, "Số lượt mỗi gia đình mỗi tháng phải từ 1 đến 3000.")]
    public async Task Update_ValidReadLimitOutOfRange_Throws(int? perStory, int? perChild, int? perFamily, string message)
    {
        var request = ValidReadLimitsRequest(perStory, perChild, perFamily);

        var exception = await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdateAsync(AdminId, request));

        Assert.Equal(message, exception.Message);
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(10, 100, 3000)]
    [InlineData(10, 1, 1)]
    public async Task Update_ValidReadLimitAtBoundary_Saves(int perStory, int perChild, int perFamily)
    {
        await _sut.UpdateAsync(AdminId, ValidReadLimitsRequest(perStory, perChild, perFamily));

        AssertValidReadLimits((perStory, perChild, perFamily), await _sut.GetAsync());
    }

    private static UpdatePlanSettingsRequestDto ValidReadLimitsRequest(int? perStory, int? perChild, int? perFamily)
    {
        var request = Defaults();
        request.ValidReadsPerStoryPerChildPerDay = perStory;
        request.ValidReadsPerChildPerDay = perChild;
        request.ValidReadsPerFamilyPerMonth = perFamily;
        return request;
    }

    private static UpdatePlanSettingsRequestDto PartnerCriteriaRequest(int? days, int? stories, int? percent, int? reads)
    {
        var request = Defaults();
        request.PartnerWindowDays = days;
        request.PartnerMinPublishedStories = stories;
        request.PartnerMinCompletionPercent = percent;
        request.PartnerMinValidReads = reads;
        return request;
    }

    private static void AssertPartnerCriteria((int Days, int Stories, int Percent, int Reads) expected, PlanSettingsDto settings) =>
        Assert.Equal(expected, (settings.PartnerWindowDays, settings.PartnerMinPublishedStories,
            settings.PartnerMinCompletionPercent, settings.PartnerMinValidReads));

    private static void AssertValidReadLimits((int PerStory, int PerChild, int PerFamily) expected, PlanSettingsDto settings)
    {
        Assert.Equal(expected, (settings.ValidReadsPerStoryPerChildPerDay, settings.ValidReadsPerChildPerDay,
            settings.ValidReadsPerFamilyPerMonth));
    }

    [Fact]
    public async Task MinimumPayout_DefaultsTo200k_CanBeSetToZero_AndIsKeptWhenAnOldClientOmitsIt()
    {
        Assert.Equal(200_000, (await _sut.GetAsync()).MinimumPayoutVnd);

        var request = Defaults();
        request.MinimumPayoutVnd = 0;
        Assert.Equal(0, (await _sut.UpdateAsync(AdminId, request)).MinimumPayoutVnd);

        request.MinimumPayoutVnd = 50_000;
        await _sut.UpdateAsync(AdminId, request);
        request.MinimumPayoutVnd = null;
        await _sut.UpdateAsync(AdminId, request);

        Assert.Equal(50_000, Assert.Single(_uow.Items<PlanSettings>()).MinimumPayoutVnd);
    }

    [Fact]
    public async Task CreatorPeriodCloseDay_DefaultsTo8_IsSaved_AndIsKeptWhenAnOldClientOmitsIt()
    {
        Assert.Equal(8, (await _sut.GetAsync()).CreatorPeriodCloseDay);

        var request = Defaults();
        request.CreatorPeriodCloseDay = 1;
        Assert.Equal(1, (await _sut.UpdateAsync(AdminId, request)).CreatorPeriodCloseDay);
        request.CreatorPeriodCloseDay = null;
        await _sut.UpdateAsync(AdminId, request);

        Assert.Equal(1, Assert.Single(_uow.Items<PlanSettings>()).CreatorPeriodCloseDay);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    [InlineData(100)]
    public async Task AddOnFundPercent_DefaultsTo30_IsSaved_AndIsKeptWhenAnOldClientOmitsIt(int percent)
    {
        Assert.Equal(30, (await _sut.GetAsync()).AddOnFundPercent);
        var request = Defaults();
        request.ReadingFundPercent = 40;
        request.AddOnFundPercent = percent;

        Assert.Equal((40, percent), Rates(await _sut.UpdateAsync(AdminId, request)));
        Assert.Equal((30, percent), Rates(await _sut.UpdateAsync(AdminId, Defaults())));
        Assert.Equal(percent, Assert.Single(_uow.Items<PlanSettings>()).AddOnFundPercent);

        static (int, int) Rates(PlanSettingsDto settings) => (settings.ReadingFundPercent, settings.AddOnFundPercent);
    }

    [Fact]
    public async Task Get_NoRow_ReturnsDefaults()
    {
        var empty = new InMemoryUnitOfWork();
        var settings = await new PlanSettingsService(empty, new PlanSettingsProvider(empty), _audit.Object).GetAsync();

        Assert.Equal(30, settings.ReadingFundPercent);
        AssertPartnerCriteria((90, 10, 60, 600), settings);
    }

    [Fact]
    public async Task Update_ValidRequest_SavesAndAuditsBeforeAfter()
    {
        object? before = null, after = null;
        _audit.Setup(writer => writer.LogAsync(AdminId, "PlanSettingsUpdated", nameof(PlanSettings), PlanSettings.SingletonId,
                It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()))
            .Callback<int?, string, string, int, object?, object?, CancellationToken>((_, _, _, _, b, a, _) => (before, after) = (b, a))
            .Returns(Task.CompletedTask);
        var request = Defaults();
        request.ReadingFundPercent = 25;
        request.FreeWeeklyNewLibraryStories = null;

        var result = await _sut.UpdateAsync(AdminId, request);

        var stored = Assert.Single(_uow.Items<PlanSettings>());
        Assert.Equal((25, (int?)null, 25), (stored.ReadingFundPercent, stored.FreeWeeklyNewLibraryStories, result.ReadingFundPercent));
        Assert.NotNull(stored.UpdatedAt);
        Assert.Equal(30, ((PlanSettingsDto)before!).ReadingFundPercent);
        Assert.Equal(25, ((PlanSettingsDto)after!).ReadingFundPercent);
    }

    [Fact]
    public async Task RegenerationLimits_DefaultTo3_2_3_2_AndAreSavedAndAudited()
    {
        var defaults = await _sut.GetAsync();
        Assert.Equal((3, 2, 3, 2), (defaults.OutlineRegenerationLimit, defaults.ContentRegenerationLimit,
            defaults.ImageRegenerationLimit, defaults.AudioRegenerationLimit));

        var request = Defaults();
        (request.OutlineRegenerationLimit, request.ContentRegenerationLimit, request.ImageRegenerationLimit,
            request.AudioRegenerationLimit) = (5, 0, 20, 1);
        await _sut.UpdateAsync(AdminId, request);

        var stored = Assert.Single(_uow.Items<PlanSettings>());
        Assert.Equal((5, 0, 20, 1), (stored.OutlineRegenerationLimit, stored.ContentRegenerationLimit,
            stored.ImageRegenerationLimit, stored.AudioRegenerationLimit));
        _audit.Verify(writer => writer.LogAsync(AdminId, "PlanSettingsUpdated", nameof(PlanSettings), PlanSettings.SingletonId,
            It.Is<object?>(before => ((PlanSettingsDto)before!).OutlineRegenerationLimit == 3),
            It.Is<object?>(after => ((PlanSettingsDto)after!).OutlineRegenerationLimit == 5), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    public async Task LearningRegenerationLimit_DefaultsTo3_IsSaved_AndKeptWhenOmitted(int limit)
    {
        Assert.Equal(3, (await _sut.GetAsync()).LearningRegenerationLimit);
        var request = Defaults();
        request.LearningRegenerationLimit = limit;
        Assert.Equal(limit, (await _sut.UpdateAsync(AdminId, request)).LearningRegenerationLimit);

        // Trang quản trị cũ chưa gửi trường này.
        Assert.Null(Defaults().LearningRegenerationLimit);
        await _sut.UpdateAsync(AdminId, Defaults());

        Assert.Equal(limit, Assert.Single(_uow.Items<PlanSettings>()).LearningRegenerationLimit);
    }

    [Fact]
    public async Task Update_NoRowYet_CreatesTheSingletonRow()
    {
        var empty = new InMemoryUnitOfWork();
        empty.Seed(new UserAccount { Id = AdminId, Role = UserRole.Administrator, Status = AccountStatus.Active, Username = "admin_demo" });
        await new PlanSettingsService(empty, new PlanSettingsProvider(empty), _audit.Object).UpdateAsync(AdminId, Defaults());

        Assert.Equal(PlanSettings.SingletonId, Assert.Single(empty.Items<PlanSettings>()).Id);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(31)]
    public async Task Update_PayoutAccountChangeHoldDaysOutOfRange_Throws(int days)
    {
        var request = Defaults();
        request.PayoutAccountChangeHoldDays = days;

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdateAsync(AdminId, request));

        Assert.Equal("Số ngày tạm giữ chi trả sau khi đổi thông tin nhận tiền phải từ 0 đến 30.", error.Message);
        Assert.Equal(3, (await _sut.GetAsync()).PayoutAccountChangeHoldDays);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    public async Task Update_PayoutAccountChangeHoldDaysAtBoundary_SavesAndKeepsWhenOmitted(int days)
    {
        Assert.Equal(3, (await _sut.GetAsync()).PayoutAccountChangeHoldDays);
        var request = Defaults();
        request.PayoutAccountChangeHoldDays = days;

        Assert.Equal(days, (await _sut.UpdateAsync(AdminId, request)).PayoutAccountChangeHoldDays);
        Assert.Equal(days, (await _sut.UpdateAsync(AdminId, Defaults())).PayoutAccountChangeHoldDays);
        Assert.Equal(days, Assert.Single(_uow.Items<PlanSettings>()).PayoutAccountChangeHoldDays);
    }

    public static TheoryData<Action<UpdatePlanSettingsRequestDto>> InvalidRequests => new()
    {
        r => r.ReadingFundPercent = 101,
        r => r.MinimumPayoutVnd = -1,
        r => r.CreatorPeriodCloseDay = 0,
        r => r.CreatorPeriodCloseDay = 29,
        r => r.MinimumPayoutVnd = 1_000_000_001,
        r => r.CreativeFundPercent = -1,
        r => r.AddOnFundPercent = -1,
        r => r.AddOnFundPercent = 101,
        r => r.MinimumReadSeconds = 0,
        r => r.MinimumReadSeconds = 3601,
        r => r.FreeMaxChildProfiles = 0,
        r => r.CreatorMonthlyAiCredits = -1,
        r => r.CreatorMonthlySubmitCredits = -1,
        r => r.PartnerMonthlyAiCredits = -1,
        r => r.PartnerMonthlySubmitCredits = -1,
        r => r.TrialAiCredits = -1,
        r => r.FreeWeeklyNewLibraryStories = -1,
        r => r.FreeReadAloudPerMonth = -1,
        r => r.FreeWritingAssistPerDay = -1,
        r => r.CreatorWritingAssistPerDay = -1,
        r => r.PartnerWritingAssistPerDay = -1,
        r => r.OutlineRegenerationLimit = -1,
        r => r.ContentRegenerationLimit = 21,
        r => r.ImageRegenerationLimit = -1,
        r => r.AudioRegenerationLimit = 21,
        r => r.LearningRegenerationLimit = -1,
        r => r.LearningRegenerationLimit = 21
    };

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task Update_Rejects(Action<UpdatePlanSettingsRequestDto> change)
    {
        var request = Defaults();
        change(request);

        await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdateAsync(AdminId, request));
        Assert.Equal(30, Assert.Single(_uow.Items<PlanSettings>()).ReadingFundPercent);
    }

    [Fact]
    public async Task Update_AiMediaPrices_AreSaved_AndKeptWhenOmitted()
    {
        var request = Defaults();
        request.AiImageOutputPricePerMillionTokensVnd = 1_560_000m;
        request.AiSpeechOutputPricePerMillionTokensVnd = 234_000.5m;
        request.AiSpeechToTextPricePerMinuteVnd = 416m;
        await _sut.UpdateAsync(AdminId, request);

        var kept = await _sut.UpdateAsync(AdminId, Defaults());

        Assert.Equal((1_560_000m, 234_000.5m, 416m), (kept.AiImageOutputPricePerMillionTokensVnd,
            kept.AiSpeechOutputPricePerMillionTokensVnd, kept.AiSpeechToTextPricePerMinuteVnd));
    }

    [Theory]
    [InlineData(-1, 0, 0)]
    [InlineData(0, 10_000_001, 0)]
    [InlineData(0, 0, -1)]
    public async Task Update_AiMediaPriceOutOfRange_IsRejected(int image, int speech, int speechToText)
    {
        var request = Defaults();
        request.AiImageOutputPricePerMillionTokensVnd = image;
        request.AiSpeechOutputPricePerMillionTokensVnd = speech;
        request.AiSpeechToTextPricePerMinuteVnd = speechToText;

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.UpdateAsync(AdminId, request));
        Assert.Equal("Đơn giá ảnh, giọng đọc và nghe lại phải từ 0 đến 10.000.000 đồng.", error.Message);
    }
}
