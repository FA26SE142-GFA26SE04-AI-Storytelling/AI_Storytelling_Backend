using System.Text.Json;
using Moq;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Features.AIStoryInput.Models;
using StoryPlatform.Application.Features.GenerationFailures;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;
using Store = StoryPlatform.UnitTests.OutlineServiceTests.FakeUnitOfWork;

namespace StoryPlatform.UnitTests.Features.GenerationFailures;

public sealed class BlockedContentAttributorTests
{
    private const string Code = "MODERATION_HARD_BLOCK";
    private readonly Store _store = new();
    private readonly Mock<IGrayZoneEvaluator> _evaluator = new();
    private GrayZoneScan? _scan;

    private StoryGenerationJob Job(VersionEditType? baseEditType = null, string? acceptedInput = "default")
    {
        var input = new AcceptedAIStoryInputSnapshot("Tình bạn", null, "custom", ["Cáo", " ", "Thỏ"], "custom", "Khu rừng",
            "Biết chia sẻ", "level_2", "vi", 500);
        var context = new AIStoryInputContextSnapshot(1, "6-8", 2, "level_2", "vi", 700, "always_manual", [], [], [], ["violence"]);
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        _store.Seed(new StoryGenerationRequest
        {
            Id = 5, StoryId = 1, Status = GenerationInputStatus.InputAccepted,
            AcceptedInputJson = acceptedInput == "default" ? JsonSerializer.Serialize(input, web) : acceptedInput,
            ContextSnapshotJson = JsonSerializer.Serialize(context, web)
        });
        if (baseEditType is { } editType)
            _store.Seed(new StoryVersion
            {
                Id = 9, StoryId = 1, EditType = editType, Title = "Tên", OutlineOpening = "Mở", OutlineDevelopment = "Thân", OutlineEnding = "Kết"
            });
        return new StoryGenerationJob { Id = 7, StoryId = 1, GenerationRequestId = 5, BaseStoryVersionId = baseEditType is null ? null : 9 };
    }

    private void Returns(ModerationZone zone, params string[] categories) =>
        _evaluator.Setup(x => x.EvaluateAsync(It.IsAny<GrayZoneScan>(), It.IsAny<CancellationToken>()))
            .Callback<GrayZoneScan, CancellationToken>((scan, _) => _scan = scan)
            .ReturnsAsync(new GrayZoneAssessment(zone, "fp", "phase2", "v1", "test", "test", null,
                categories.Select(category => new ModerationFinding("section", "topic", category, "r")).ToArray()));

    private async Task<GenerationFailureSource> SourceAsync(StoryGenerationJob job, params string[] blocked) =>
        (await new BlockedContentAttributor(_store, _evaluator.Object, timeout: TimeSpan.FromMilliseconds(200))
            .AttributeAsync(job, Code, blocked, default)).Source;

    [Fact]
    public async Task HardBlockWithSharedCategory_IsUser()
    {
        Returns(ModerationZone.HardBlock, "other", "Violence");
        var failure = await new BlockedContentAttributor(_store, _evaluator.Object).AttributeAsync(Job(), Code, ["violence"], default);

        Assert.Equal((Code, GenerationFailureSource.User, "violence"), (failure.ErrorCode, failure.Source, failure.StoredCategories()));
    }

    [Fact]
    public async Task HardBlockWithDifferentCategory_IsUnknown()
    {
        Returns(ModerationZone.HardBlock, "pii");
        Assert.Equal(GenerationFailureSource.Unknown, await SourceAsync(Job(), "violence"));
    }

    [Fact]
    public async Task HardBlockWhenOriginalHasNoCategory_IsUser()
    {
        Returns(ModerationZone.HardBlock, "pii");
        Assert.Equal(GenerationFailureSource.User, await SourceAsync(Job()));
    }

    [Theory]
    [InlineData(ModerationZone.Safe, GenerationFailureSource.System)]
    [InlineData(ModerationZone.GrayZone, GenerationFailureSource.Unknown)]
    public async Task InputNotHardBlocked_IsNeverUser(ModerationZone zone, GenerationFailureSource expected)
    {
        Returns(zone, "violence");
        Assert.Equal(expected, await SourceAsync(Job(), "violence"));
    }

    [Fact]
    public async Task EvaluatorThrows_IsUnknown()
    {
        _evaluator.Setup(x => x.EvaluateAsync(It.IsAny<GrayZoneScan>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("MODERATION_NOT_CONFIGURED"));
        Assert.Equal(GenerationFailureSource.Unknown, await SourceAsync(Job(), "violence"));
    }

    [Fact]
    public async Task EvaluatorIgnoresCancellation_TimesOutAsUnknown()
    {
        _evaluator.Setup(x => x.EvaluateAsync(It.IsAny<GrayZoneScan>(), It.IsAny<CancellationToken>()))
            .Returns(new TaskCompletionSource<GrayZoneAssessment>().Task);

        Assert.Equal(GenerationFailureSource.Unknown,
            await SourceAsync(Job(), "violence").WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{broken")]
    public async Task MissingOrBrokenInput_IsUnknown(string? acceptedInput)
    {
        Returns(ModerationZone.HardBlock, "violence");
        Assert.Equal(GenerationFailureSource.Unknown, await SourceAsync(Job(acceptedInput: acceptedInput), "violence"));
    }

    [Fact]
    public async Task ScansOnlyUserInput_SkippingBlankParts()
    {
        Returns(ModerationZone.Safe);
        await SourceAsync(Job(VersionEditType.AiRefined));

        Assert.Equal(["topic", "lesson", "setting", "character:0", "character:2"], _scan!.Parts.Select(part => part.Name).ToArray());
        Assert.Equal(("6-8", "vi", 2), (_scan.AgeBand, _scan.Language, _scan.ReadingLevel));
        Assert.Equal(["violence"], _scan.BlockedTerms);
    }

    [Fact]
    public async Task HumanEditedOutline_IsScannedToo()
    {
        Returns(ModerationZone.Safe);
        await SourceAsync(Job(VersionEditType.HumanEdited));

        Assert.Equal(["title", "opening", "development", "ending"], _scan!.Parts.Select(part => part.Name).TakeLast(4).ToArray());
    }

    // ---------- Bước nội dung: chỉ quy lỗi cho phần dàn ý người dùng tự sửa (mục 13.1) ----------

    private StoryGenerationJob ContentJob(VersionEditType? baseEditType)
    {
        var job = Job(baseEditType);
        job.Operation = GenerationJobOperation.GenerateContent;
        if (baseEditType is not null) _store.Items<StoryVersion>().Single().VersionNo = 3;
        return job;
    }

    private void SeedVersion(int id, int versionNo, VersionEditType editType, string title = "Tên", string opening = "Mở",
        string development = "Thân", string ending = "Kết", string? content = null) =>
        _store.Seed(new StoryVersion
        {
            Id = id, StoryId = 1, VersionNo = versionNo, EditType = editType, Title = title, OutlineOpening = opening,
            OutlineDevelopment = development, OutlineEnding = ending, Content = content
        });

    [Theory]
    [InlineData(VersionEditType.Initial)]
    [InlineData(VersionEditType.AiRegenerated)]
    [InlineData(null)]
    public async Task ContentJob_OutlineNotEditedByUser_IsUnknownWithoutScan(VersionEditType? editType)
    {
        Returns(ModerationZone.HardBlock, "violence");

        Assert.Equal(GenerationFailureSource.Unknown, await SourceAsync(ContentJob(editType), "violence"));
        Assert.Null(_scan);
    }

    [Fact]
    public async Task ContentJob_ScansOnlyPartsTheUserChanged()
    {
        Returns(ModerationZone.HardBlock, "violence");
        var job = ContentJob(VersionEditType.HumanEdited);
        // So với bản AI viết gần nhất, không phải lần sửa tay trước đó hay bản đã có nội dung.
        SeedVersion(6, 1, VersionEditType.Initial, opening: "Mở ", development: "Thân do AI viết");
        SeedVersion(7, 2, VersionEditType.HumanEdited);
        SeedVersion(8, 2, VersionEditType.AiRefined, content: "{}");

        Assert.Equal(GenerationFailureSource.User, await SourceAsync(job, "violence"));
        Assert.Equal(["development"], _scan!.Parts.Select(part => part.Name).ToArray());
    }

    [Fact]
    public async Task ContentJob_EditedOutlineWithoutAiVersion_ScansAllOutlineParts()
    {
        Returns(ModerationZone.Safe);

        Assert.Equal(GenerationFailureSource.System, await SourceAsync(ContentJob(VersionEditType.HumanEdited), "violence"));
        Assert.Equal(["title", "opening", "development", "ending"], _scan!.Parts.Select(part => part.Name).ToArray());
    }

    [Fact]
    public async Task ContentJob_EditChangedNothing_IsUnknownWithoutScan()
    {
        Returns(ModerationZone.HardBlock, "violence");
        var job = ContentJob(VersionEditType.HumanEdited);
        SeedVersion(6, 1, VersionEditType.Initial);

        Assert.Equal(GenerationFailureSource.Unknown, await SourceAsync(job, "violence"));
        Assert.Null(_scan);
    }

    // ---------- Chi phí của lần xác định nguồn lỗi (mục 13.4) ----------

    [Fact]
    public async Task Scan_RunsInUsageContextExcludedFromBudget_AndRestoresIt()
    {
        ((int, int?)? Current, bool Excluded) seen = default;
        _evaluator.Setup(x => x.EvaluateAsync(It.IsAny<GrayZoneScan>(), It.IsAny<CancellationToken>()))
            .Callback(() => seen = (AiUsageContext.Current, AiUsageContext.ExcludedFromBudget))
            .ThrowsAsync(new InvalidOperationException("x"));

        await SourceAsync(Job(), "violence");

        Assert.Equal(((1, 7), true), seen);
        Assert.Null(AiUsageContext.Current);
        Assert.False(AiUsageContext.ExcludedFromBudget);
    }
}
