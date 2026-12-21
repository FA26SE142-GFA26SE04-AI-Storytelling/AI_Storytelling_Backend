using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Services;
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

        await composer.ComposeAsync(request with { AnswerFocus = ["HYPOTHETICAL"] });
        Assert.Contains("what-if question", sent);

        var verifier = new GeminiStorytellingClaimVerifier(client, IntentOpts(), VertexOpts(), privacy);
        var check = new ClaimVerificationRequest([new("Có lẽ Miu sẽ vui.", ["s1"])], [], request.HeardSentences);
        await verifier.VerifyAsync(check);
        Assert.Contains("fact-checking verifier", sent);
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

    [Fact]
    public void Composer_CanDispatch_RejectsRecentTurnsOverLimit_OrUnsafePii()
    {
        var handler = new StubHandler(_ => VertexJson("{}"));
        var composer = new GeminiStorytellingGroundedAnswerComposer(
            new HttpClient(handler), IntentOpts(), VertexOpts(), new DeterministicMediaOutboundPrivacyGuard());
        var facts = new[] { new GroundedFactInput("f1", "Character", "Miu", "Miu vẽ tranh.") };

        var tooManyTurns = new GroundedAnswerRequest(
            "Vì sao?", facts, null,
            [
                new GroundedConversationTurn("Q1", "A1"),
                new GroundedConversationTurn("Q2", "A2"),
                new GroundedConversationTurn("Q3", "A3")
            ]);
        Assert.False(composer.CanDispatch(tooManyTurns));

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
