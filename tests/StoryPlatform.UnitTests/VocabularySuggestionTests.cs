using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.StoryReview.Interfaces;
using StoryPlatform.Application.Features.StoryReview.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.Dictionary;
using StoryPlatform.Infrastructure.Persistence;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed class VocabularySuggestionTests
{
    // ---- Nghĩa từ truyện cũ ----

    [Fact]
    public async Task Suggestions_CombineDictionaryWithApprovedStories()
    {
        var store = StoryReviewServiceTests.SeedContentReview();
        SeedWord(store, 10, "Ân cần", "Quan tâm, chăm sóc dịu dàng.", owner: 1);
        var dictionary = new FakeDictionary(new DictionaryEntry(true, ["Niềm nở và chu đáo."], "https://vi.wiktionary.org/wiki/x"));

        var result = await Service(store, dictionary).GetVocabularySuggestionsAsync(1, 1, "  ân   CẦN ");

        Assert.Equal("ân cần", dictionary.Asked);
        Assert.True(result.DictionaryAvailable);
        Assert.Equal(["Niềm nở và chu đáo."], result.Dictionary);
        Assert.Equal("https://vi.wiktionary.org/wiki/x", result.DictionaryUrl);
        var past = Assert.Single(result.Stories);
        Assert.Equal(("Quan tâm, chăm sóc dịu dàng.", "Truyện 10"), (past.Definition, past.StoryTitle));
    }

    [Fact]
    public async Task OtherPeoplesStories_AreOnlyUsedWhenPublic()
    {
        var store = StoryReviewServiceTests.SeedContentReview();
        SeedWord(store, 10, "ân cần", "Của gia đình khác.", owner: 2);
        SeedWord(store, 11, "ân cần", "Công khai.", owner: 2, published: true);
        SeedWord(store, 12, "ân cần", "Công khai nhưng bản này chưa duyệt.", owner: 2, published: true, review: VersionReviewStatus.Pending);
        SeedWord(store, 13, "ân cần", "Gói riêng của bé khác.", owner: 2, published: true, package: 5);
        SeedWord(store, 14, "ân cần", "Công khai rồi bị gỡ.", owner: 2, published: true, status: StoryStatus.Rejected);

        var result = await Service(store).GetVocabularySuggestionsAsync(1, 1, "ân cần");

        Assert.Equal(["Công khai."], result.Stories.Select(x => x.Definition));
    }

    [Fact]
    public async Task OwnStories_MustBeApprovedAndNotTheStoryBeingEdited()
    {
        var store = StoryReviewServiceTests.SeedContentReview();
        SeedWord(store, 10, "ân cần", "Còn đang duyệt.", owner: 1, status: StoryStatus.ContentReview);
        SeedWord(store, 11, "ân cần", "Bị loại.", owner: 1, status: StoryStatus.Rejected);
        SeedWord(store, 12, "ân cần", "Phiên bản cũ.", owner: 1, current: false);
        SeedWord(store, 13, "ân cần", "Đang làm ảnh.", owner: 1, status: StoryStatus.MediaProcessing);
        SeedWord(store, 14, "ân cần hơn", "Từ khác.", owner: 1);
        store.Seed(new StoryVocabulary { Id = 99, Term = "ân cần", Definition = "Chính truyện này.", StoryVersionId = 1,
            StoryVersion = new StoryVersion { Id = 1, StoryId = 1, IsCurrent = true, Story = new Story { Id = 1, AuthorUserId = 1, Status = StoryStatus.Ready } } });

        var result = await Service(store).GetVocabularySuggestionsAsync(1, 1, "ân cần");

        Assert.Equal(["Đang làm ảnh."], result.Stories.Select(x => x.Definition));
    }

    [Fact]
    public async Task SameMeaningIsListedOnce_NewestFirst_AtMostThree()
    {
        var store = StoryReviewServiceTests.SeedContentReview();
        SeedWord(store, 10, "ân cần", "Nghĩa A", owner: 1);
        SeedWord(store, 11, "ân cần", "Nghĩa B", owner: 1);
        SeedWord(store, 12, "ân cần", "Nghĩa C", owner: 1);
        SeedWord(store, 13, "ân cần", "Nghĩa D", owner: 1);
        SeedWord(store, 14, "ân cần", "nghĩa d.", owner: 1);

        var result = await Service(store).GetVocabularySuggestionsAsync(1, 1, "ân cần");

        Assert.Equal(["nghĩa d.", "Nghĩa C", "Nghĩa B"], result.Stories.Select(x => x.Definition));
    }

    [Fact]
    public async Task NoDictionary_StillReturnsStories_AndRequestIsChecked()
    {
        var store = StoryReviewServiceTests.SeedContentReview();
        SeedWord(store, 10, "ân cần", "Nghĩa A", owner: 1);
        var service = Service(store, new FakeDictionary(DictionaryEntry.Unavailable));

        var result = await service.GetVocabularySuggestionsAsync(1, 1, "ân cần");
        Assert.False(result.DictionaryAvailable);
        Assert.Single(result.Stories);

        await Assert.ThrowsAsync<BadRequestException>(() => service.GetVocabularySuggestionsAsync(1, 1, "  "));
        await Assert.ThrowsAsync<BadRequestException>(() => service.GetVocabularySuggestionsAsync(1, 1, new string('a', 151)));
        await Assert.ThrowsAnyAsync<Exception>(() => service.GetVocabularySuggestionsAsync(2, 1, "ân cần"));
    }

    [Fact]
    public void StoryQuery_TranslatesToPostgres()
    {
        using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Database=translation_only;Username=unused;Password=unused").Options);

        var sql = StoryReviewService.PastMeanings(db.Set<StoryVocabulary>(), "ân cần", 1, 1).ToQueryString();

        Assert.Contains("lower(", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("LIMIT", sql);
        // Chỉ lấy nghĩa và tên truyện, không kéo cả nội dung truyện về.
        Assert.DoesNotContain("\"Content\"", sql);
    }

    // ---- Wiktionary ----

    // Rút gọn từ trang thật "háo hức" và "tinh khôi".
    private const string Page = """
        <div><div class="mw-heading"><h2 id="Tiếng_Việt"><span id="Ti.E1"></span>Tiếng Việt</h2></div>
        <ol><li><a href="/wiki/ao">Ao</a> ước muốn được <a href="/wiki/x">toại nguyện</a>.
        <dl><dd><i><b>Háo hức</b> đi tìm cái mới</i></dd></dl></li>
        <li><span class="usage-label-sense"><span>(</span><a href="#">văn chương</a><span>)</span></span> Nghĩ đến &amp; nóng lòng   chờ đợi.<ul><li>trích dẫn</li></ul></li></ol>
        <dl><dd>háo hức chờ đợi</dd></dl>
        <ul><li>Hồ Ngọc Đức (biên tập)</li></ul>
        <div class="mw-heading"><h2 id="Tiếng_Tày">Tiếng Tày</h2></div><ol><li>nghĩa tiếng khác</li></ol></div>
        """;

    [Fact]
    public async Task Wiktionary_TakesOnlyVietnameseDefinitions_WithoutExamples()
    {
        var web = new FakeWeb(_ => Parsed("háo hức", Page));

        var entry = await web.Dictionary().LookupAsync("háo hức");

        Assert.Equal(["Ao ước muốn được toại nguyện.", "Nghĩ đến & nóng lòng chờ đợi."], entry.Definitions);
        Assert.Equal("https://vi.wiktionary.org/wiki/h%C3%A1o_h%E1%BB%A9c", entry.Url);
        Assert.Contains("page=h%C3%A1o%20h%E1%BB%A9c", web.Requests.Single());
    }

    [Fact]
    public async Task Wiktionary_RemembersAnswers_IncludingMissingWords()
    {
        var web = new FakeWeb(url => url.Contains("page=abc") ? Json("""{"error":{"code":"missingtitle"}}""") : Parsed("háo hức", Page));
        var dictionary = web.Dictionary();

        await dictionary.LookupAsync("háo hức");
        await dictionary.LookupAsync("háo hức");
        Assert.Equal(DictionaryEntry.NotFound, await dictionary.LookupAsync("abc"));
        await dictionary.LookupAsync("abc");
        Assert.Equal(2, web.Requests.Count);

        web.Clock.Now += TimeSpan.FromDays(8);
        await dictionary.LookupAsync("abc");
        Assert.Equal(3, web.Requests.Count);
    }

    [Fact]
    public async Task Wiktionary_StopsAskingWhileBlocked_ThenTriesAgain()
    {
        var blocked = true;
        var web = new FakeWeb(_ =>
        {
            if (!blocked) return Parsed("háo hức", Page);
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(90));
            return response;
        });
        var dictionary = web.Dictionary();

        Assert.False((await dictionary.LookupAsync("háo hức")).Available);
        blocked = false;
        web.Clock.Now += TimeSpan.FromSeconds(80);
        Assert.False((await dictionary.LookupAsync("ân cần")).Available);
        Assert.Single(web.Requests);

        web.Clock.Now += TimeSpan.FromSeconds(20);
        Assert.Equal(2, (await dictionary.LookupAsync("háo hức")).Definitions.Count);
    }

    [Theory]
    [InlineData("network")]
    [InlineData("timeout")]
    [InlineData("not-json")]
    [InlineData("odd-shape")]
    public async Task Wiktionary_FailuresNeverReachTheUser(string kind)
    {
        var web = new FakeWeb(_ => kind switch
        {
            "network" => throw new HttpRequestException("down"),
            "timeout" => throw new TaskCanceledException("slow"),
            "odd-shape" => Json("""{"parse":{"title":5}}"""),
            _ => Json("<html>")
        });
        Assert.Equal(DictionaryEntry.Unavailable, await web.Dictionary().LookupAsync("háo hức"));
    }

    [Fact]
    public async Task Wiktionary_NeverSendsLongPassages_AndHonoursCancellation()
    {
        var web = new FakeWeb(_ => throw new TaskCanceledException());
        Assert.Equal(DictionaryEntry.NotFound, await web.Dictionary().LookupAsync("một câu rất dài lấy từ trong truyện"));
        Assert.Empty(web.Requests);

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => web.Dictionary().LookupAsync("háo hức", cancelled.Token));
    }

    private static StoryReviewService Service(StoryReviewServiceTests.FakeUnitOfWork store, IDictionaryLookup? dictionary = null) =>
        new(store, Moq.Mock.Of<StoryPlatform.Application.Abstractions.AI.IAIStoryGenerationClient>(), new InMemoryProposalCache(), dictionary: dictionary);

    private static void SeedWord(StoryReviewServiceTests.FakeUnitOfWork store, int id, string term, string definition, int owner, bool published = false,
        StoryStatus status = StoryStatus.Ready, bool current = true, VersionReviewStatus review = VersionReviewStatus.Approved, int? package = null)
    {
        var story = new Story { Id = id, AuthorUserId = owner, IsPublished = published, Status = status };
        var version = new StoryVersion { Id = id, StoryId = id, Story = story, IsCurrent = current, Title = $"Truyện {id}" };
        version.Moderation.ReviewStatus = review;
        store.Seed(new StoryVocabulary { Id = id, Term = term, Definition = definition, StoryVersionId = id, StoryVersion = version, ParentStoryPackageId = package });
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    private static HttpResponseMessage Parsed(string title, string html) => Json(JsonSerializer.Serialize(new { parse = new { title, text = html } }));

    private sealed class FakeDictionary(DictionaryEntry entry) : IDictionaryLookup
    {
        public string? Asked { get; private set; }
        public Task<DictionaryEntry> LookupAsync(string term, CancellationToken cancellationToken = default)
        {
            Asked = term;
            return Task.FromResult(entry);
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeWeb(Func<string, HttpResponseMessage> answer) : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Requests { get; } = [];
        public ManualClock Clock { get; } = new();
        public WiktionaryDictionary Dictionary() => new(this, Clock);
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false) { BaseAddress = new Uri("https://vi.wiktionary.org/") };
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(answer(request.RequestUri.AbsoluteUri));
        }
    }
}
