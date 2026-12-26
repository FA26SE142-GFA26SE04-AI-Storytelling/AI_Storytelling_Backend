using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Infrastructure.AI;
using Xunit;

namespace StoryPlatform.UnitTests.Infrastructure.AI;

public class GeminiStorytellingGroundedTests
{
    private static IOptions<StorytellingIntentOptions> IntentOpts(bool zdr = true, string model = "gemini-2.5-flash") =>
        Options.Create(new StorytellingIntentOptions
        {
            Model = model,
            ZeroDataRetentionConfirmed = zdr, LiveGenerativeAiEnabled = true,
            ThinkingBudget = 0
        });

    private static IOptions<VertexOptions> VertexOpts(bool useVertex = true) =>
        Options.Create(new VertexOptions
        {
            UseVertex = useVertex,
            ProjectId = "test-project",
            Location = "global"
        });

    [Fact]
    public void LiveGenerativeAiDisabled_NeitherComposesNorVerifies()
    {
        var closed = Options.Create(new StorytellingIntentOptions { Model = "gemini-2.5-flash", ZeroDataRetentionConfirmed = true });
        var guard = new DeterministicMediaOutboundPrivacyGuard();
        GroundedFactInput[] facts = [new("f1", "EVENT", "Cua", "Cua dọn bãi biển.")];

        Assert.False(new GeminiStorytellingGroundedAnswerComposer(new HttpClient(), closed, VertexOpts(), guard)
            .CanDispatch(new GroundedAnswerRequest("Cua làm gì?", facts)));
        Assert.False(new GeminiStorytellingClaimVerifier(new HttpClient(), closed, VertexOpts(), guard)
            .CanDispatch(new ClaimVerificationRequest([new GroundedAnswerClaim("Cua dọn bãi biển.", ["f1"])], facts)));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage VertexJson(string innerJson, string finishReason = "STOP")
    {
        var envelope = System.Text.Json.JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new
                {
                    finishReason,
                    content = new { parts = new[] { new { text = innerJson } } }
                }
            }
        });
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(envelope, Encoding.UTF8, "application/json")
        };
    }

    [Theory]
    [InlineData("con vẫn chưa hiểu hãy giải thích theo cách khác", true, false)]
    [InlineData("chi tiết nào trong truyện cho thấy điều đó", false, true)]
    [InlineData("con chưa hiểu vì sao nhân vật lại quyết định làm như vậy", false, false)]
    [InlineData("nhân vật vừa làm gì", false, false)]
    [InlineData("giải thích rõ hơn đi", true, false)]
    [InlineData("nói chi tiết hơn được không", true, false)]
    [InlineData("giải thích rõ hơn về bãi biển", false, false)]
    public async Task FollowUps_AreToldToStayOnTheLastReply(string utterance, bool explains, bool proves)
    {
        var sent = string.Empty;
        var sut = new GeminiStorytellingGroundedAnswerComposer(
            new HttpClient(new StubHandler(request =>
            {
                sent = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return VertexJson("{\"status\":\"INTERPRETED\",\"claims\":[{\"text\":\"Cua tốt bụng vì dọn bãi biển.\",\"factIds\":[\"s1\"]}]}");
            })), IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());

        var draft = await sut.ComposeAsync(new GroundedAnswerRequest(utterance, [], [new GroundedSentenceInput("s1", 0, "Cua dọn bãi biển.")],
            [new GroundedConversationTurn("cua làm gì", "Cua dọn bãi biển.")], AllowInterpretation: true));

        Assert.Equal(GroundedAnswerStatuses.Interpreted, draft?.Status);
        Assert.Equal((explains, proves), (sent.Contains("did not follow your last reply"), sent.Contains("how one can tell")));
    }

    /// <summary>Câu khó được giảng giải, kể cả câu dài mới chỉ có vẻ hỏi nhiều ý; câu tưởng tượng đã có cách trả lời riêng.</summary>
    [Theory]
    [InlineData("vì sao hoa bị héo", true, true)]
    [InlineData("Cua dọn bãi biển như thế nào", true, true)]
    [InlineData("rạn san hô là gì", true, true)]
    [InlineData("vì sao hoa bị héo", false, false)]
    [InlineData("vì sao Cua buồn và Mây đã làm gì", true, true)]
    [InlineData("nếu Cua không dọn thì sao", true, false)]
    public async Task HardQuestions_AreExplained(string question, bool mayInterpret, bool explains)
    {
        var sent = string.Empty;
        var sut = new GeminiStorytellingGroundedAnswerComposer(new HttpClient(new StubHandler(request =>
            {
                sent = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return VertexJson("{\"status\":\"INSUFFICIENT_EVIDENCE\",\"claims\":[]}");
            })), IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());
        await sut.ComposeAsync(new GroundedAnswerRequest(question, [], [new GroundedSentenceInput("s1", 0, "Cua chào Mây.")],
            AnswerFocus: StorytellingAnswerFocus.Of(question), AllowInterpretation: mayInterpret));
        Assert.Equal((explains, explains), (sent.Contains("wants to understand"), sent.Contains("\"behind\"")));
        Assert.Equal(explains && question.Contains(" và "), sent.Contains("parts holds only one item"));
    }

    [Theory]
    [InlineData("có bao nhiêu nhân vật", true)]
    [InlineData("còn ai nữa không", true)]
    [InlineData("kể tên các nhân vật", true)]
    [InlineData("trong truyện có những con vật nào", true)]
    [InlineData("nhân vật chính tên gì", true)]
    [InlineData("vì sao Cua buồn", false)]
    [InlineData("Cua đang làm gì", false)]
    [InlineData("hai bạn giống nhau chỗ nào", false)]
    public async Task ListingRules_AreOnlySentWithQuestionsThatMayNeedAList(string question, bool lists)
    {
        var sent = string.Empty;
        var sut = new GeminiStorytellingGroundedAnswerComposer(new HttpClient(new StubHandler(request =>
            {
                sent = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return VertexJson("{\"status\":\"INSUFFICIENT_EVIDENCE\",\"claims\":[]}");
            })), IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());
        await sut.ComposeAsync(new GroundedAnswerRequest(question, [], [new GroundedSentenceInput("s1", 0, "Cua chào Mây.")]));
        Assert.Equal(lists, sent.Contains("\"listed\""));
    }

    [Theory]
    [InlineData("[{\"name\":\"Cua\",\"is\":\"con cua\",\"fits\":true},{\"name\":\"Mây\",\"is\":\"đám mây\",\"fits\":false}]", "Cua", "Mây")]
    [InlineData("[{\"name\":\"Mây\",\"is\":\"đám mây\",\"fits\":false}]", null, null)]
    [InlineData("[]", null, null)]
    [InlineData("\"Cua\"", null, null)]
    public async Task WhatWasListed_IsSplitByWhetherItFitsTheQuestion(string listed, string? fits, string? leftOut)
    {
        var sut = new GeminiStorytellingGroundedAnswerComposer(new HttpClient(new StubHandler(_ => VertexJson(
                "{\"status\":\"ANSWERED\",\"listed\":" + listed + ",\"claims\":[{\"text\":\"Có một con vật là Cua.\",\"factIds\":[\"s1\"]}]}"))),
            IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());

        var draft = await sut.ComposeAsync(new GroundedAnswerRequest("có những con vật nào", [], [new GroundedSentenceInput("s1", 0, "Cua chào Mây.")]));

        Assert.Equal(GroundedAnswerStatuses.Answered, draft?.Status);
        Assert.Equal((fits, leftOut), (draft!.Listed?.Single(), draft.LeftOut?.Single()));
    }

    private static readonly RetellAssessmentRequest Retelling = new("Miu gãy bút",
        [new RetellScene(0, "Miu làm gãy bút."), new RetellScene(1, "Bông tặng thước.")]);

    [Theory]
    [InlineData("{\"toldScenes\":[0]}", "STOP", 1)]
    [InlineData("{\"toldScenes\":[]}", "STOP", 0)]
    [InlineData("{\"toldScenes\":[7]}", "STOP", null)]
    [InlineData("{\"toldScenes\":[0.5]}", "STOP", null)]
    [InlineData("{\"praise\":\"Giỏi quá\"}", "STOP", null)]
    [InlineData("{\"toldScenes\":[0]}", "SAFETY", null)]
    public async Task RetellAssessor_AcceptsOnlyKnownSceneNumbers(string json, string finish, int? count)
    {
        var sut = new GeminiStorytellingRetellAssessor(new HttpClient(new StubHandler(_ => VertexJson(json, finish))),
            IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());

        Assert.Equal(count, (await sut.AssessAsync(Retelling))?.Count);
    }

    [Fact]
    public async Task RetellAssessor_SendsNothing_WhenLiveAiOrZeroRetentionIsOff()
    {
        var handler = new StubHandler(_ => VertexJson("{\"toldScenes\":[0]}"));
        var closed = Options.Create(new StorytellingIntentOptions { Model = "gemini-2.5-flash", ZeroDataRetentionConfirmed = true });
        foreach (var options in new[] { closed, IntentOpts(zdr: false) })
            Assert.Null(await new GeminiStorytellingRetellAssessor(new HttpClient(handler), options, VertexOpts(),
                new DeterministicMediaOutboundPrivacyGuard()).AssessAsync(Retelling));
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public void ComposerAndVerifier_RefuseDispatch_WhenZeroDataRetentionOrVertexNotConfirmed()
    {
        var handler = new StubHandler(_ => VertexJson("{}"));
        var privacy = new DeterministicMediaOutboundPrivacyGuard();
        var composerNoZdr = new GeminiStorytellingGroundedAnswerComposer(
            new HttpClient(handler), IntentOpts(zdr: false), VertexOpts(true), privacy);
        var verifierNoVertex = new GeminiStorytellingClaimVerifier(
            new HttpClient(handler), IntentOpts(zdr: true), VertexOpts(false), privacy);

        var req = new GroundedAnswerRequest("Vì sao Miu buồn?", [new("f1", "Cause", "Miu", "Miu gãy bút màu.")]);
        Assert.False(composerNoZdr.CanDispatch(req));

        var vReq = new ClaimVerificationRequest([new("Miu buồn vì gãy bút màu.", ["f1"])], req.Facts);
        Assert.False(verifierNoVertex.CanDispatch(vReq));
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task InstructionsFollowWhatTheChildAsksFor()
    {
        var sent = string.Empty;
        var client = new HttpClient(new StubHandler(request =>
        {
            sent = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return VertexJson("{\"status\":\"INSUFFICIENT_EVIDENCE\",\"claims\":[],\"supported\":true,\"reason\":\"ok\"}");
        }));
        var privacy = new DeterministicMediaOutboundPrivacyGuard();
        var composer = new GeminiStorytellingGroundedAnswerComposer(client, IntentOpts(), VertexOpts(), privacy);
        var request = new GroundedAnswerRequest("Vì sao Miu buồn?", [], [new("s1", 0, "Miu làm gãy bút nên buồn.")]);

        await composer.ComposeAsync(request with { AnswerFocus = ["REASON"] });
        Assert.Contains("REASON: give the cause", sent);
        Assert.DoesNotContain("EMOTION:", sent);
        Assert.Contains("NEVER invent", sent);

        await composer.ComposeAsync(request with
        {
            Utterance = "Lúc nãy ở đoạn một, vì sao Miu buồn?",
            CurrentSceneIndex = 0,
            IsSceneScoped = true
        });
        Assert.Contains("scoped to sceneIndex 0", sent);
        Assert.DoesNotContain("sceneIndex below 0", sent);

        await composer.ComposeAsync(request with { AnswerFocus = ["HYPOTHETICAL"] });
        Assert.Contains("what-if question", sent);

        var verifier = new GeminiStorytellingClaimVerifier(client, IntentOpts(), VertexOpts(), privacy);
        var check = new ClaimVerificationRequest([new("Có lẽ Miu sẽ vui.", ["s1"])], [], request.HeardSentences);
        await verifier.VerifyAsync(check with { Question = request.Utterance });
        Assert.Contains("fact-checking verifier", sent);
        Assert.Contains("Judge relevance separately", sent);
        Assert.Contains("\\\"question\\\"", sent);
        await verifier.VerifyAsync(check with { ImaginedFor = "nếu bút không gãy thì sao" });
        Assert.Contains("safety reviewer", sent);
    }

    [Fact]
    public async Task Composer_ParsesGroundedClaimsAndRejectsSafetyBlocks()
    {
        var handler = new StubHandler(_ => VertexJson(
            "{\"status\":\"ANSWERED\",\"claims\":[{\"text\":\"Miu buồn vì gãy bút màu vàng.\",\"factIds\":[\"f1\"]}]}"));
        var composer = new GeminiStorytellingGroundedAnswerComposer(
            new HttpClient(handler), IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());

        var req = new GroundedAnswerRequest("Vì sao Miu buồn?", [new("f1", "Cause", "Miu", "Miu làm gãy cây bút màu vàng.")]);
        var draft = await composer.ComposeAsync(req);

        Assert.NotNull(draft);
        Assert.Equal("ANSWERED", draft!.Status);
        var claim = Assert.Single(draft.Claims);
        Assert.Equal(["f1"], claim.FactIds);

        var blockedHandler = new StubHandler(_ => VertexJson("{}", finishReason: "SAFETY"));
        var blockedComposer = new GeminiStorytellingGroundedAnswerComposer(
            new HttpClient(blockedHandler), IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());
        Assert.Null(await blockedComposer.ComposeAsync(req));
    }

    [Fact]
    public async Task ClaimVerifier_ParsesSupportedAndUnsupportedResults()
    {
        var handler = new StubHandler(_ => VertexJson("{\"supported\":false,\"reason\":\"added_cause\"}"));
        var verifier = new GeminiStorytellingClaimVerifier(
            new HttpClient(handler), IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());

        var req = new ClaimVerificationRequest(
            [new("Miu buồn vì trời mưa.", ["f1"])],
            [new("f1", "Cause", "Miu", "Miu buồn vì gãy bút màu.")]);
        var result = await verifier.VerifyAsync(req);

        Assert.NotNull(result);
        Assert.False(result!.Supported);
        Assert.Equal("added_cause", result.Reason);
    }

    [Fact]
    public async Task ClaimVerifier_WritesDownTheEvidenceBeforeItDecides()
    {
        var asked = "";
        var handler = new StubHandler(request =>
        {
            asked = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return VertexJson("{\"evidence\":\"gãy bút màu\",\"supported\":true,\"reason\":\"ok\"}");
        });
        var verifier = new GeminiStorytellingClaimVerifier(
            new HttpClient(handler), IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());

        var result = await verifier.VerifyAsync(new ClaimVerificationRequest(
            [new("Miu buồn vì gãy bút màu.", ["f1"])], [new("f1", "Cause", "Miu", "Miu buồn vì gãy bút màu.")]));

        Assert.True(result!.Supported);
        Assert.Contains("\"propertyOrdering\":[\"evidence\",\"supported\",\"reason\"]", asked);
    }

    [Theory]
    [InlineData("""{"evidence":"x","unsupportedClaims":[2],"supported":false,"reason":"second"}""", false, 1)]
    [InlineData("""{"evidence":"x","unsupportedClaims":[2],"supported":true,"reason":"mixed"}""", false, 1)]
    [InlineData("""{"evidence":"x","unsupportedClaims":[],"supported":true,"reason":"ok"}""", true, 0)]
    public async Task ClaimVerifier_NamesTheClaimsItRefuses(string json, bool supported, int wrong)
    {
        var asked = "";
        var verifier = new GeminiStorytellingClaimVerifier(new HttpClient(new StubHandler(request =>
        {
            asked = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return VertexJson(json);
        })), IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());

        var result = await verifier.VerifyAsync(new ClaimVerificationRequest([new("Miu buồn.", ["s1"]), new("Bông vui.", ["s1"])], [], [new("s1", 0, "Miu buồn.")]));

        Assert.Equal((supported, wrong), (result!.Supported, result.UnsupportedClaims!.Count));
        Assert.Contains("unsupportedClaims lists the position", asked);
    }

    [Fact]
    public async Task FactAuthor_ParsesStructuredFactsWithSegmentIds()
    {
        var handler = new StubHandler(_ => VertexJson(
            "{\"facts\":[{\"category\":\"Lesson\",\"title\":\"Bài học sẻ chia\",\"statement\":\"Biết sẻ chia làm tình bạn thêm đẹp.\",\"keywords\":[\"sẻ chia\"],\"evidenceSegmentIds\":[102]}]}"));
        var author = new GeminiStorytellingFactAuthor(
            new HttpClient(handler),
            Options.Create(new GeminiOptions()),
            VertexOpts(),
            IntentOpts(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<GeminiStorytellingFactAuthor>.Instance);

        var facts = await author.SuggestAsync(new StorytellingFactExtractionBrief(
            "Bức Tranh Tình Bạn",
            "Biết sẻ chia",
            [new StorytellingFactSegmentBrief(102, 1, 0, "Cả hai hiểu rằng biết sẻ chia làm tình bạn thêm đẹp.")]));

        var fact = Assert.Single(facts);
        Assert.Equal("Lesson", fact.Category);
        Assert.Equal([102], fact.EvidenceSegmentIds);
    }

    [Fact]
    public async Task ComposerAndVerifier_SerializeVietnameseWithoutUnicodeEscapes()
    {
        string? capturedComposerBody = null;
        var composerHandler = new StubHandler(req =>
        {
            capturedComposerBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return VertexJson("{\"status\":\"ANSWERED\",\"claims\":[{\"text\":\"Bút Chì Nhỏ cố chấp gạch mạnh.\",\"factIds\":[\"f8\"]}]}");
        });
        var composer = new GeminiStorytellingGroundedAnswerComposer(
            new HttpClient(composerHandler), IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());
        await composer.ComposeAsync(new GroundedAnswerRequest(
            "Vì sao bức tranh bị lem luốc?",
            [new("f8", "Effect", "Bức tranh lem luốc", "Bút Chì Nhỏ cố chấp gạch mạnh.")]));

        Assert.NotNull(capturedComposerBody);
        Assert.Contains("Bút Chì Nhỏ", capturedComposerBody);
        Assert.DoesNotContain("\\u1ee9", capturedComposerBody, StringComparison.OrdinalIgnoreCase);

        string? capturedVerifierBody = null;
        var verifierHandler = new StubHandler(req =>
        {
            capturedVerifierBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return VertexJson("{\"supported\":true,\"reason\":\"ok\"}");
        });
        var verifier = new GeminiStorytellingClaimVerifier(
            new HttpClient(verifierHandler), IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());
        await verifier.VerifyAsync(new ClaimVerificationRequest(
            [new("Bút Chì Nhỏ cố chấp gạch mạnh.", ["f8"])],
            [new("f8", "Effect", "Bức tranh lem luốc", "Bút Chì Nhỏ cố chấp gạch mạnh.")]));

        Assert.NotNull(capturedVerifierBody);
        Assert.Contains("Bút Chì Nhỏ", capturedVerifierBody);
        Assert.DoesNotContain("\\u1ee9", capturedVerifierBody, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Composer_OffersStoryChatOnlyWhenAllowed(bool allowChat, bool mayAskBack)
    {
        string? body = null;
        var composer = new GeminiStorytellingGroundedAnswerComposer(new HttpClient(new StubHandler(request =>
        {
            body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return VertexJson("{\"status\":\"CHAT\",\"claims\":[{\"text\":\"Mình cũng thấy vui.\",\"factIds\":[]}]}");
        })), IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());

        var draft = await composer.ComposeAsync(new GroundedAnswerRequest("Em thích bạn Miu", [new("f1", "Character", "Miu", "Miu vẽ tranh.")],
            AllowChat: allowChat, MayAskBack: mayAskBack));

        Assert.Equal(GroundedAnswerStatuses.Chat, draft!.Status);
        Assert.Equal(allowChat, body!.Contains("\"CHAT\"") );
        Assert.Equal(mayAskBack, body.Contains("ONE short open question"));
        Assert.Equal(allowChat && !mayAskBack, body.Contains("Do not ask any question in a CHAT reply"));
    }

    [Theory]
    [InlineData("vì sao Miu buồn", null, false)]
    [InlineData("vì sao Miu buồn và Bông làm gì", "vì sao Miu bùn và Bông làm gì", true)]
    public async Task Composer_ListsTheParts_OnlyWhenTheQuestionMayHoldSeveral(string said, string? other, bool lists)
    {
        string? body = null;
        var composer = new GeminiStorytellingGroundedAnswerComposer(new HttpClient(new StubHandler(request =>
        {
            body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return VertexJson("""{"parts":[{"quote":"vì sao Miu buồn","answered":true},{"quote":"Bông làm gì","answered":false},{"quote":" "}],"status":"ANSWERED","claims":[{"text":"Miu buồn vì mất bút.","factIds":["s1"]}]}""");
        })), IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());

        var draft = await composer.ComposeAsync(new GroundedAnswerRequest(said, [], [new("s1", 0, "Miu buồn vì mất bút.")], OtherHearing: other));

        Assert.Equal([new GroundedQuestionPart("vì sao Miu buồn", true), new GroundedQuestionPart("Bông làm gì", false)], draft!.Parts!);
        Assert.Equal(lists, body!.Contains("\"answered\""));
        Assert.Equal(other is not null, body.Contains("second transcription of the SAME speech"));
        Assert.Contains("never ask to repeat or clarify", body);
    }

    [Theory]
    [InlineData(true, "4", 4)]
    [InlineData(true, "null", null)]
    [InlineData(false, "4", 4)]
    public async Task Composer_MayUnderstandARequestToMove_OnlyWhenThePositionIsKnown(bool known, string section, int? page)
    {
        string? body = null;
        var composer = new GeminiStorytellingGroundedAnswerComposer(new HttpClient(new StubHandler(request =>
        {
            body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return VertexJson($$"""{"status":"GO_TO","claims":[],"section":{{section}}}""");
        })), IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());

        var draft = await composer.ComposeAsync(new GroundedAnswerRequest("bế em qua khúc bốn", [], [new("s1", 0, "Miu vẽ.")],
            At: known ? new StorytellingPagePosition(2, 1, Last: 6, LeftOff: 5) : null));

        Assert.Equal((GroundedAnswerStatuses.GoTo, page), (draft!.Status, draft.GoToPage));
        Assert.Equal(known, body!.Contains("\"GO_TO\""));
        Assert.Equal(known, body.Contains("The story has 6 sections and the child is at section 2; before going back they were at section 5."));
    }

    [Fact]
    public async Task Composer_ExplainsNamedSectionsAndWhatWasMissed()
    {
        string? body = null;
        var composer = new GeminiStorytellingGroundedAnswerComposer(new HttpClient(new StubHandler(request =>
        {
            body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return VertexJson("""{"status":"INSUFFICIENT_EVIDENCE","claims":[]}""");
        })), IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());

        await composer.ComposeAsync(new GroundedAnswerRequest("đoạn 1 và đoạn 2 kể gì", [],
            [new("s1", 0, "Miu vẽ."), new("s2", 1, "Bông tới."), new("s3", 1, "Bông cười.")], CurrentSceneIndex: 1,
            IsSceneScoped: true, Sections: [new NamedSection(1, 0), new NamedSection(2, 1)], MissedParts: ["ACTION"]));

        Assert.Contains("đoạn 1 = s1; đoạn 2 = s2 to s3", body);
        Assert.Contains("Answer about every listed section", body);
        Assert.DoesNotContain("scoped to sceneIndex", body);
        Assert.Contains("missedParts names", body);
    }

    [Fact]
    public async Task Composer_LooksAgain_AtWhatItGaveUpOn()
    {
        List<string> bodies = [];
        var composer = new GeminiStorytellingGroundedAnswerComposer(new HttpClient(new StubHandler(request =>
        {
            bodies.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            return VertexJson("""{"status":"INSUFFICIENT_EVIDENCE","claims":[]}""");
        })), IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());
        var asked = new GroundedAnswerRequest("con học được điều gì", [], [new("s1", 0, "Miu nhường bút cho Bông.")], AllowInterpretation: true);

        await composer.ComposeAsync(asked);
        await composer.ComposeAsync(asked with { UnansweredParts = ["con học được điều gì"] });

        Assert.DoesNotContain("gave up on unansweredParts", bodies[0]);
        Assert.Contains("gave up on unansweredParts", bodies[1]);
        Assert.Null(await composer.ComposeAsync(asked with { UnansweredParts = ["gọi 0912345678"] }));
        Assert.Equal(2, bodies.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Verifier_KnowsWhichSectionItReads(bool named)
    {
        string? body = null;
        var verifier = new GeminiStorytellingClaimVerifier(new HttpClient(new StubHandler(request =>
        {
            body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return VertexJson("{\"supported\":true,\"reason\":\"ok\"}");
        })), IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());

        await verifier.VerifyAsync(new ClaimVerificationRequest([new("Miu lo lắng.", ["s1"])], [], [new("s1", 1, "Miu lo lắng.")],
            Question: "Miu cảm thấy thế nào ở đoạn 2", Sections: named ? [new NamedSection(2, 1)] : null));

        Assert.Equal(named, body!.Contains("heardSentences ARE section 2"));
    }

    [Fact]
    public async Task OtherHearingWithAPhoneNumber_IsNeverSent()
    {
        var handler = new StubHandler(_ => VertexJson("{}"));
        var composer = new GeminiStorytellingGroundedAnswerComposer(new HttpClient(handler), IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());
        Assert.Null(await composer.ComposeAsync(new GroundedAnswerRequest("vì sao Miu buồn", [], [new("s1", 0, "Miu vẽ.")], OtherHearing: "gọi 0912345678")));
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task Verifier_ReviewsAChatReplyAsConversation_NotAsAStoryFact()
    {
        string? body = null;
        var verifier = new GeminiStorytellingClaimVerifier(new HttpClient(new StubHandler(request =>
        {
            body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return VertexJson("{\"supported\":true,\"reason\":\"ok\"}");
        })), IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());

        var result = await verifier.VerifyAsync(new ClaimVerificationRequest([new("Mình cũng thấy vui.", [])], [], [new("s1", 0, "Miu vẽ tranh.")],
            ConversationFor: "Em thích bạn Miu"));

        Assert.True(result!.Supported);
        Assert.Contains("strict safety reviewer", body);
        Assert.Contains("Em thích bạn Miu", body);
    }

    [Fact]
    public void Composer_CanDispatch_RejectsRecentTurnsOverLimit_OrUnsafePii()
    {
        var handler = new StubHandler(_ => VertexJson("{}"));
        var composer = new GeminiStorytellingGroundedAnswerComposer(
            new HttpClient(handler), IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());
        var facts = new[] { new GroundedFactInput("f1", "Character", "Miu", "Miu vẽ tranh.") };

        var tooManyTurns = new GroundedAnswerRequest(
            "Vì sao?", facts, null,
            Enumerable.Range(1, 11).Select(turn => new GroundedConversationTurn($"Q{turn}", $"A{turn}")).ToArray());
        Assert.False(composer.CanDispatch(tooManyTurns));
        Assert.True(composer.CanDispatch(tooManyTurns with { RecentTurns = [.. tooManyTurns.RecentTurns!.Take(10)] }));

        var piiTurns = new GroundedAnswerRequest(
            "Vì sao?", facts, null,
            [new GroundedConversationTurn("Số điện thoại của con là 0912345678", "Không sao đâu.")]);
        Assert.False(composer.CanDispatch(piiTurns));

        var validTurns = new GroundedAnswerRequest(
            "Vì sao bạn ấy buồn?", facts, null,
            [new GroundedConversationTurn("Miu làm gì?", "Miu vẽ tranh.")]);
        Assert.True(composer.CanDispatch(validTurns));
    }
}
