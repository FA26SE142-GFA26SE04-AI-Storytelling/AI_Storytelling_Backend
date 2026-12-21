using Microsoft.AspNetCore.DataProtection;
using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AIStoryInput.Interfaces;
using StoryPlatform.Application.Features.AIStoryInput.Models;
using StoryPlatform.Application.Features.CreatorAuthoring;
using StoryPlatform.Application.Features.CreatorAuthoring.DTOs;
using StoryPlatform.Application.Features.CreatorAuthoring.Services;
using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.Security;
using StoryPlatform.UnitTests.Features.ListeningInteractions;
using Xunit;

namespace StoryPlatform.UnitTests;

/// <summary>Lưu bản mới của truyện tự viết: học liệu còn khớp đi theo, phần không còn khớp bị bỏ.</summary>
public sealed class ManualLearningCarryOverTests
{
    private const string Text = ListeningTestStory.Content;
    private readonly StoryReviewServiceTests.FakeUnitOfWork _uow = ListeningTestStory.SeedReviewStory();
    private readonly ImportPreviewProtector _protector = new(new EphemeralDataProtectionProvider());
    private int _operation;

    private Story Story => _uow.Items<Story>().Single();
    private StoryVersion Current => _uow.Items<StoryVersion>().Single(x => x.IsCurrent);
    private CreatorAuthoringService Service => new(_uow, new CreatorAuthoringOptions(), _protector);

    /// <summary>Truyện tuổi 6 có đủ từ vựng, câu hỏi (hai câu có câu trích) và 5 tương tác nghe.</summary>
    private async Task SeedAsync()
    {
        var story = Story;
        story.Scope = StoryScope.Creator;
        story.Source = StorySource.Manual;
        story.ChildProfileId = null;
        story.Status = StoryStatus.Draft;
        story.OutputMode = StoryOutputMode.Learning;
        story.ListeningTargetAge = 6;
        story.AuthoringRevisionToken = "r0";
        _uow.Items<UserAccount>().Single(x => x.Id == story.AuthorUserId).Role = UserRole.ContentCreator;
        Quote(_uow.Items<QuizItem>().Single(x => x.Id == 1), "Hóa ra đó là bác Gấu đến giúp Thỏ tìm đường về.");
        Quote(_uow.Items<QuizItem>().Single(x => x.Id == 2), "Thỏ con đi lạc vào rừng.");
        var word = _uow.Items<StoryVocabulary>().Single(x => x.Term == "cửa hang");
        word.SourceQuote = word.Example = "Bác Gấu dẫn Thỏ về tới cửa hang.";
        word.SourceStart = Text.IndexOf(word.SourceQuote, StringComparison.Ordinal);
        word.SourceEnd = word.SourceStart + word.SourceQuote.Length;

        var generator = new ListeningInteractionGenerator(_uow, ListeningTestStory.AiClient().Object);
        var scope = Scope(Current);
        foreach (var item in scope.Plan.Items)
            await generator.InsertAsync(scope.Version.Id, (await generator.GenerateAsync(scope, item.Type, "seed", default)).Drafts, default, targetAge: 6);
        Assert.Equal(5, Types(Current.Id).Length);
    }

    private static ListeningScope Scope(StoryVersion version) => ListeningInteractionGenerator.CreateScope(version,
        new AIStoryInputContextSnapshot(null, "6-8", 2, "level_2", "vi", 1000, "always_manual", [], [], [], []), 6);

    private static void Quote(QuizItem item, string quote)
    {
        item.SourceQuote = quote;
        item.SourceStart = Text.IndexOf(quote, StringComparison.Ordinal);
        item.SourceEnd = item.SourceStart + quote.Length;
    }

    private async Task<StoryVersion> SaveAsync(string content, string title = "Thỏ con")
    {
        await Service.SaveContentAsync(Story.AuthorUserId, Story.Id, new SaveCreatorContentRequest
        {
            OperationId = $"save-{++_operation}", RevisionToken = Story.AuthoringRevisionToken, BaseVersionId = Current.Id,
            Title = title, Content = content, SourceDeclaration = "Tự viết", RightsDeclaration = "Tôi có quyền"
        });
        return Current;
    }

    private string[] Words(int versionId) => [.. _uow.Items<StoryVocabulary>().Where(x => x.StoryVersionId == versionId).Select(x => x.Term)];
    private QuizItem[] Quiz(int versionId) => [.. _uow.Items<QuizItem>().Where(x => x.StoryVersionId == versionId)];
    private ListeningInteraction[] Rows(int versionId) => [.. _uow.Items<ListeningInteraction>().Where(x => x.StoryVersionId == versionId && !x.IsDeleted)];
    private ListeningInteractionType[] Types(int versionId) => [.. Rows(versionId).Select(x => x.Type).Distinct()];

    private async Task AssertListeningValidAsync(StoryVersion version)
    {
        var generator = new ListeningInteractionGenerator(_uow, ListeningTestStory.AiClient().Object);
        var inspection = await generator.InspectAsync(Scope(version), default);
        Assert.DoesNotContain(inspection.Issues, x => x.Code != "LISTENING_MISSING");
    }

    [Fact]
    public async Task Save_OnlyTitleChanged_KeepsEverythingAndLeavesTheOldVersionAlone()
    {
        await SeedAsync();
        var old = Current.Id;

        var next = await SaveAsync(Text, "Tên mới");

        Assert.Equal(5, Words(next.Id).Length);
        Assert.Equal(3, Quiz(next.Id).Length);
        Assert.Equal(5, Types(next.Id).Length);
        await AssertListeningValidAsync(next);
        Assert.Equal((5, 3, 5), (Words(old).Length, Quiz(old).Length, Types(old).Length));
        Assert.Equal(_uow.Items<ListeningInteractionOption>().Count(x => Rows(old).Any(r => r.Id == x.ListeningInteractionId)),
            _uow.Items<ListeningInteractionOption>().Count(x => Rows(next.Id).Any(r => r.Id == x.ListeningInteractionId)));
    }

    [Fact]
    public async Task Save_WordChangedWhereNothingIsQuoted_ShiftsQuotesAndKeepsEverything()
    {
        await SeedAsync();

        var next = await SaveAsync(Text.Replace("Mẹ Thỏ ôm Thỏ vào lòng.", "Mẹ Thỏ ôm chặt Thỏ vào lòng thật lâu."));

        Assert.Equal((5, 3, 5), (Words(next.Id).Length, Quiz(next.Id).Length, Types(next.Id).Length));
        await AssertListeningValidAsync(next);

        var shifted = await SaveAsync("Ngày xưa, " + next.Content);
        foreach (var item in Quiz(shifted.Id).Where(x => x.SourceQuote is not null))
            Assert.Equal(item.SourceQuote, shifted.Content![item.SourceStart!.Value..item.SourceEnd!.Value]);
        await AssertListeningValidAsync(shifted);
    }

    [Fact]
    public async Task Save_QuotedSentenceRewritten_DropsOnlyWhatDependsOnIt()
    {
        await SeedAsync();

        var next = await SaveAsync(Text.Replace("Hóa ra đó là bác Gấu đến giúp Thỏ tìm đường về.", "Thì ra bác Gấu tới đưa Thỏ về nhà."));

        Assert.Equal([2, 3], Quiz(next.Id).Select(x => x.Question).Select(q => _uow.Items<QuizItem>().First(i => i.Question == q).Id));
        Assert.Equal(5, Words(next.Id).Length);
        await AssertListeningValidAsync(next);
    }

    [Fact]
    public async Task Save_WordRemovedOrQuoteChanged_DropsTheWordOrJustItsEvidence()
    {
        await SeedAsync();

        var next = await SaveAsync(Text.Replace("bác Gấu", "bác Voi").Replace("Bác Gấu", "Bác Voi"));

        Assert.Equal(["Thỏ", "rừng", "cửa hang", "người lớn"], Words(next.Id));
        var word = _uow.Items<StoryVocabulary>().Single(x => x.StoryVersionId == next.Id && x.Term == "cửa hang");
        Assert.Equal((null, null, null, null), (word.SourceQuote, word.SourceStart, word.SourceEnd, word.Example));
        Assert.Equal("Nghĩa của từ trong truyện", word.Definition);
    }

    [Fact]
    public async Task Save_ParagraphsAdded_KeepsOnlyTypesStillInTheirZone()
    {
        await SeedAsync();

        var next = await SaveAsync("Sáng hôm ấy nắng rất đẹp.\n\nThỏ con ăn sáng cùng mẹ.\n\n" + Text);

        Assert.True(Types(next.Id).Length < 5);
        await AssertListeningValidAsync(next);
        var anchors = Rows(next.Id).Select(x => x.AnchorOffset).ToArray();
        Assert.Equal(anchors.Distinct().Count(), anchors.Length);
    }

    [Fact]
    public async Task Save_TwoTypesOnTheSameAnchor_KeepsOneSoTheStoryStillSaves()
    {
        await SeedAsync();
        var rows = Rows(Current.Id);
        rows[^1].AnchorOffset = rows[0].AnchorOffset;

        var next = await SaveAsync(Text, "Tên mới");

        var anchors = Rows(next.Id).Select(x => x.AnchorOffset).ToArray();
        Assert.Equal(anchors.Distinct().Count(), anchors.Length);
        Assert.Equal(4, Types(next.Id).Length);
    }

    [Fact]
    public async Task Restore_TakesLearningOfTheRestoredVersionThenTheCurrentOne()
    {
        await SeedAsync();
        var original = Current.Id;
        var edited = await SaveAsync(Text.Replace("bác Gấu", "bác Voi").Replace("Bác Gấu", "Bác Voi"));
        Assert.True(Types(edited.Id).Length < 5);
        // Bản gốc không còn câu hỏi: phần này lấy từ bản hiện tại.
        foreach (var item in Quiz(original)) _uow.Repository<QuizItem>().Delete(item);

        await Service.RestoreVersionAsync(Story.AuthorUserId, Story.Id, new RestoreCreatorVersionRequest
        {
            OperationId = "restore", RevisionToken = Story.AuthoringRevisionToken, BaseVersionId = edited.Id, SourceVersionId = original
        });

        Assert.Equal(original, Current.RestoredFromVersionId);
        Assert.Equal((5, 5), (Words(Current.Id).Length, Types(Current.Id).Length));
        Assert.Equal(Quiz(edited.Id).Length, Quiz(Current.Id).Length);
        Assert.NotEmpty(Quiz(Current.Id));
        await AssertListeningValidAsync(Current);
    }

    [Fact]
    public async Task Import_CarriesLearningToo()
    {
        await SeedAsync();
        var userId = Story.AuthorUserId;
        var preview = await Service.PreviewImportAsync(userId, Story.Id, new PreviewCreatorImportRequest
        { RevisionToken = Story.AuthoringRevisionToken, Content = Text });

        await Service.ConfirmImportAsync(userId, Story.Id, new ConfirmCreatorImportRequest
        {
            OperationId = "import", RevisionToken = Story.AuthoringRevisionToken, BaseVersionId = Current.Id, PreviewToken = preview.PreviewToken,
            Title = "Thỏ con", Content = preview.Content, SourceDeclaration = "Tự viết", RightsDeclaration = "Tôi có quyền"
        });

        Assert.Equal((5, 3, 5), (Words(Current.Id).Length, Quiz(Current.Id).Length, Types(Current.Id).Length));
    }

    [Theory]
    [InlineData("")]
    [InlineData("legacy")]
    public async Task Save_EmptyStoryOrLegacyListeningStory_CarriesNothing(string mode)
    {
        await SeedAsync();
        if (mode == "legacy") Story.OutputMode = StoryOutputMode.ReadingMediaOnly;

        var next = await SaveAsync(mode == "legacy" ? Text : "");

        Assert.Equal((0, 0, 0), (Words(next.Id).Length, Quiz(next.Id).Length, Types(next.Id).Length));
    }

    [Fact]
    public async Task Save_SameOperationTwice_CarriesOnce()
    {
        await SeedAsync();
        var request = new SaveCreatorContentRequest
        {
            OperationId = "same", RevisionToken = Story.AuthoringRevisionToken, BaseVersionId = Current.Id,
            Title = "Thỏ con", Content = Text, SourceDeclaration = "Tự viết", RightsDeclaration = "Tôi có quyền"
        };
        await Service.SaveContentAsync(Story.AuthorUserId, Story.Id, request);
        await Service.SaveContentAsync(Story.AuthorUserId, Story.Id, request);

        Assert.Equal((5, 3), (Words(Current.Id).Length, Quiz(Current.Id).Length));
    }

    [Fact]
    public async Task Save_ShortenedBelowSixParagraphs_KeepsFittingTypesButBlocksConfirming()
    {
        await SeedAsync();

        var next = await SaveAsync(string.Join("\n\n", Text.Split("\n\n").Take(5)));

        Assert.NotEmpty(Types(next.Id));
        await AssertListeningValidAsync(next);
        var ai = ListeningTestStory.AiClient().Object;
        var input = new Mock<IAIStoryInputService>();
        input.Setup(x => x.ResolveCreatorSnapshotAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AIStoryInputContextSnapshot(null, "6-8", 2, "level_2", "vi", 1000, "always_manual", [], [], [], []));
        var learning = new CreatorManualLearningService(_uow, ai, new ListeningInteractionGenerator(_uow, ai), input.Object);
        var package = await learning.GetPackageAsync(Story.AuthorUserId, Story.Id);
        Assert.Equal((false, false), (package.Listening.CanGenerate, package.Listening.Complete));
        Assert.Contains(package.BlockingIssues, x => x.Contains("ít nhất 6 đoạn"));
        await Assert.ThrowsAsync<ConflictException>(() => learning.EnsureReadyForMediaAsync(Story.AuthorUserId, Story, next));
    }
}
