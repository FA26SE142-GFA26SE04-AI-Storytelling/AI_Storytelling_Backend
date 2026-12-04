using Moq;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.CreatorAssistance;
using StoryPlatform.Application.Features.CreatorAssistance.Services;
using StoryPlatform.Application.Features.ParentAuthoring.OutlineExpansion;
using StoryPlatform.Application.Features.PlanBenefits.DTOs;
using StoryPlatform.Application.Features.PlanBenefits.Interfaces;
using StoryPlatform.Contracts.AI.CreatorAssistance;
using StoryPlatform.Contracts.AI.OutlineExpansion;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.TokenQuota;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed class OutlineExpansionServiceTests
{
    [Fact]
    public async Task Create_is_idempotent_and_rejects_changed_payload()
    {
        var h = new Harness();
        var first = await h.Service.CreateAsync(1, 1, h.Request());
        var replay = await h.Service.CreateAsync(1, 1, h.Request());
        Assert.Equal(first.ExpansionId, replay.ExpansionId);
        Assert.Single(h.Store.Items<ParentOutlineExpansion>());
        var error = await Assert.ThrowsAsync<AssistanceException>(() => h.Service.CreateAsync(1, 1,
            h.Request() with { Goal = "different" }));
        Assert.Equal("OPERATION_PAYLOAD_CONFLICT", error.Code);
    }

    [Fact]
    public async Task Draft_stores_only_validated_section_result()
    {
        var h = new Harness();
        var created = await h.Service.CreateAsync(1, 1, h.Request());
        var drafted = await h.Service.DraftAsync(1, 1, created.ExpansionId,
            new("draft-1", created.TaskRevision));
        Assert.Equal("Ready", drafted.Status);
        Assert.Equal("Thỏ tìm bóng.", drafted.Result!.Text);
        Assert.Equal(1, h.Store.Items<ParentOutlineExpansion>().Single().DraftCount);
        Assert.Equal(drafted.TaskRevision, (await h.Service.GetAsync(1, 1, created.ExpansionId)).TaskRevision);
        Assert.Equal(1, h.AiCalls);
    }

    [Fact]
    public async Task Fourth_draft_of_same_section_is_rejected()
    {
        var h = new Harness();
        for (var n = 0; n < 3; n++)
        {
            var created = await h.Service.CreateAsync(1, 1, h.Request() with { OperationId = $"create-{n}" });
            await h.Service.DraftAsync(1, 1, created.ExpansionId, new($"draft-{n}", created.TaskRevision));
        }
        var fourth = await h.Service.CreateAsync(1, 1, h.Request() with { OperationId = "create-4" });
        var error = await Assert.ThrowsAsync<AssistanceException>(() => h.Service.DraftAsync(1, 1,
            fourth.ExpansionId, new("draft-4", fourth.TaskRevision)));
        Assert.Equal("OUTLINE_SECTION_DRAFT_LIMIT", error.Code);
        Assert.Equal(3, h.AiCalls);
    }

    [Fact]
    public async Task Create_rejects_stale_revision_and_empty_section()
    {
        var h = new Harness();
        var stale = await Assert.ThrowsAsync<AssistanceException>(() => h.Service.CreateAsync(1, 1,
            h.Request() with { RevisionToken = "old" }));
        Assert.Equal("STORY_REVISION_CONFLICT", stale.Code);
        var empty = await Assert.ThrowsAsync<AssistanceException>(() => h.Service.CreateAsync(1, 1,
            h.Request() with { Outline = new(null, null, [new("events", "x", [new("event", "x", " ")])]) }));
        Assert.Equal("OUTLINE_SECTION_EMPTY", empty.Code);
        Assert.Empty(h.Store.Items<ParentOutlineExpansion>());
    }

    [Fact]
    public async Task Create_checks_daily_plan_only_for_new_outline()
    {
        var h = new Harness();
        await h.Service.CreateAsync(1, 1, h.Request());
        h.Usage = 1;
        h.BenefitLimit = 1;
        var same = await h.Service.CreateAsync(1, 1, h.Request() with { OperationId = "second" });
        Assert.NotEqual(0, same.ExpansionId);
        var changed = h.Request() with { OperationId = "third", Outline = new(null, null,
            [new("events", "Diễn biến", [new("event", "Sự kiện", "Tìm được bóng")])]) };
        var error = await Assert.ThrowsAsync<AssistanceException>(() => h.Service.CreateAsync(1, 1, changed));
        Assert.Equal("ASSISTANCE_DAILY_LIMIT", error.Code);
    }

    [Fact]
    public async Task Invalid_ai_output_is_not_stored()
    {
        var h = new Harness { AiResult = new("SectionDraft", "Thiếu ý.", [], [], [], "p", "m", "v") };
        var created = await h.Service.CreateAsync(1, 1, h.Request());
        var error = await Assert.ThrowsAsync<AssistanceException>(() => h.Service.DraftAsync(1, 1,
            created.ExpansionId, new("draft", created.TaskRevision)));
        Assert.Equal("AI_OUTPUT_INVALID", error.Code);
        var row = Assert.Single(h.Store.Items<ParentOutlineExpansion>());
        Assert.Equal("Failed", row.Status);
        Assert.Null(row.ResultJson);
    }

    [Fact]
    public async Task Another_owner_cannot_read_expansion()
    {
        var h = new Harness();
        var created = await h.Service.CreateAsync(1, 1, h.Request());
        h.Store.Seed(new UserAccount { Id = 2, Status = AccountStatus.Active });
        await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.NotFoundException>(() =>
            h.Service.GetAsync(2, 1, created.ExpansionId));
    }

    private sealed class Harness
    {
        public readonly InMemoryUnitOfWork Store = new();
        public readonly OutlineExpansionService Service;
        public int AiCalls;
        public int Usage;
        public int BenefitLimit = 10;
        public OutlineExpansionAiResult AiResult = new("SectionDraft", "Thỏ tìm bóng.", ["event"], [], [], "provider", "model", "outline-expansion-v1");
        public Harness()
        {
            Store.Seed(new UserAccount { Id = 1, Status = AccountStatus.Active });
            Store.Seed(new Story { Id = 1, AuthorUserId = 1, Scope = StoryScope.Parent,
                Source = StorySource.Manual, CreateOperationId = "story-create", ChildProfileId = 1,
                AuthoringRevisionToken = "revision", WritingPurpose = "free" });
            var child = Store.Seed(new ChildProfile { Id = 1, OwnerUserId = 1, Status = ChildProfileStatus.Active,
                AgeBand = AgeBand.Age_6_8, Language = "vi" });
            Store.Seed(new SafetyPolicy { Id = 1, ChildProfileId = 1, ConsentRecorded = true,
                ConsentRecordedAt = DateTime.UtcNow, ConsentPolicyVersion = 1, MaxStoryLength = 1000 });
            var guard = new Mock<IChildProfileAccessGuard>();
            guard.Setup(x => x.EnsureOwnerAsync(1, 1, It.IsAny<CancellationToken>())).ReturnsAsync(child);
            var ai = new Mock<IOutlineExpansionAiClient>();
            ai.Setup(x => x.GenerateAsync(It.IsAny<OutlineExpansionAiRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => { AiCalls++; return AiResult; });
            var benefits = new Mock<IPlanBenefitService>();
            benefits.Setup(x => x.GetForUserAsync(1, It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new PlanBenefitsDto { WritingAssistPerDay = BenefitLimit });
            var usage = new Mock<IPlanUsageService>();
            usage.Setup(x => x.CountWritingAssistsTodayAsync(1, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => Usage);
            Service = new(Store, ai.Object, new CreatorAssistanceOptions(), TimeProvider.System,
                guard.Object, new AssistanceCancellationRegistry(), new Mock<IAccountAiActivityService>().Object,
                benefits.Object, usage.Object);
        }

        public CreateOutlineExpansionRequest Request() => new("create", "revision", null,
            new(null, null, [new("events", "Diễn biến", [new("event", "Sự kiện", "Mất bóng")])]),
            "events", new EditorSnapshot("Thỏ", "Thỏ ở sân."), 0, null, new([], []), 1);
    }
}
