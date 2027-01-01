using Microsoft.EntityFrameworkCore;
using Moq;
using StoryPlatform.Application.Features.StoryReview.Interfaces;
using System.Text.Json;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.StoryReview.DTOs;
using StoryPlatform.Application.Features.StoryReview.Services;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.ListeningInteractions;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed class StoryReviewListeningTests
{
    [Fact]
    public async Task TargetAge_RequiresOnlyItsSet_AndStillRequiresConfirmation()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        uow.Items<Story>().Single().ListeningTargetAge = 6;
        foreach (var item in uow.Items<ListeningInteraction>().Where(x => x.TargetAge != 6)) item.IsDeleted = true;
        var (service, _, _) = Build(uow);
        var dto = await service.GetListeningForReviewAsync(1, 1);
        Assert.Empty(dto.Issues);
        Assert.All(dto.Plan, p => Assert.Equal(6, p.TargetAge));
        Assert.False(dto.Reviewed);
        Assert.Null(dto.ShortfallReason);
        Assert.True(await service.CompleteListeningReviewAsync(1, 1));
    }

    [Fact]
    public async Task ShortStory_ReviewExplainsReducedPlan()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        uow.Items<Story>().Single().ListeningTargetAge = 6;
        var version = uow.Items<StoryVersion>().Single();
        version.Content = string.Join("\n\n", version.Content!.Split("\n\n").Take(3));
        var dto = await Build(uow).Service.GetListeningForReviewAsync(1, 1);
        Assert.NotNull(dto.ShortfallReason);
        Assert.Contains("3 đoạn", dto.ShortfallReason);
        Assert.Equal(2, dto.Plan.Sum(x => x.Count));
    }

    [Theory]
    [InlineData(null, 6)]
    [InlineData(7, 7)]
    public async Task Generate_UsesRequiredAgeByDefault_AndAllowsSupplementalAge(int? requested, int expected)
    {
        var uow = ListeningTestStory.SeedReviewStory();
        uow.Items<Story>().Single().ListeningTargetAge = 6;
        var result = await Artifacts(uow, ListeningTestStory.AiClient(), new InMemoryReviewCompletionStore())
            .GenerateArtifactsAsync(1, 1, ListeningOnly with { TargetAge = requested });
        Assert.Equal(5, result.ListeningCount);
        Assert.All(uow.Items<ListeningInteraction>().Where(x => !x.IsDeleted), x => Assert.Equal(expected, x.TargetAge));
    }

    [Fact]
    public async Task Generate_UnbuiltAgeIsRejected()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        uow.Items<Story>().Single().ListeningTargetAge = 6;
        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            Artifacts(uow, ListeningTestStory.AiClient(), new InMemoryReviewCompletionStore())
                .GenerateArtifactsAsync(1, 1, ListeningOnly with { TargetAge = 10 }));
        Assert.Equal("LISTENING_TARGET_AGE_INVALID", error.Message);
    }

    [Fact]
    public async Task SupplementalSet_IsVisibleAndMustBeValidBeforeConfirmation()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        uow.Items<Story>().Single().ListeningTargetAge = 6;
        foreach (var item in uow.Items<ListeningInteraction>().Where(x => x.TargetAge == 8)) item.IsDeleted = true;
        var service = Build(uow).Service;
        var dto = await service.GetListeningForReviewAsync(1, 1);
        Assert.Equal(new[] { 6, 7 }, dto.AgeSets.Select(x => x.TargetAge));
        Assert.Empty(dto.Issues);
        uow.Items<ListeningInteraction>().First(x => x.TargetAge == 7).IsDeleted = true;
        await Assert.ThrowsAsync<ConflictException>(() => service.CompleteListeningReviewAsync(1, 1));
    }

    [Fact]
    public async Task PublishedCreatorStory_BlocksSupplementalGeneration()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        var story = uow.Items<Story>().Single();
        story.Scope = StoryScope.Creator;
        story.ChildProfileId = null;
        story.ListeningTargetAge = 6;
        story.IsPublished = true;
        uow.Items<UserAccount>().Single(x => x.Id == 1).Role = UserRole.ContentCreator;
        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            Artifacts(uow, ListeningTestStory.AiClient(), new InMemoryReviewCompletionStore())
                .GenerateArtifactsAsync(1, 1, ListeningOnly with { TargetAge = 7 }));
        Assert.Equal("CREATOR_PUBLICATION_LOCKED", error.Message);
    }
    [Fact]
    public async Task Review_HidesLegacyRows_AndRequiresBuiltAgeSet()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        uow.Seed(new ListeningInteraction
        {
            Id = 900, StoryVersionId = 1, Type = ListeningInteractionType.Checkpoint, Prompt = "Cũ"
        });
        var (service, _, _) = Build(uow);

        var dto = await service.GetListeningForReviewAsync(1, 1);

        Assert.True(dto.Required);
        Assert.Empty(dto.Items);
        Assert.Empty(dto.AgeSets);
        Assert.Equal([6, 7, 8], dto.Plan.Select(x => x.TargetAge).Distinct().Order());
        Assert.Contains(dto.Issues, x => x.Code == "LISTENING_MISSING");
    }

    [Fact]
    public async Task Review_Age9RequiresListeningGenerationContext()
    {
        var uow = ListeningTestStory.SeedReviewStory(withContext: false);
        uow.Items<Story>().Single().AgeBand = "9-10";
        var (service, _, _) = Build(uow);

        var dto = await service.GetListeningForReviewAsync(1, 1);

        Assert.True(dto.Required);
        Assert.Empty(dto.Plan);
        Assert.Contains(dto.Issues, x => x.Code == "LISTENING_CONTEXT_MISSING");
    }

    [Fact]
    public async Task Review_EditCharacterLetter_RejectsAccentedBlank()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        var interaction = new ListeningInteraction
        {
            Id = 900, StoryVersionId = 1, TargetAge = 6, Type = ListeningInteractionType.CharacterLetter,
            CharacterName = "Thỏ", BlankIndex = 0, AnchorOffset = ListeningTestStory.Block("P3").EndOffset,
            Prompt = "Tên Thỏ có chữ gì?", MatchFeedback = "Con tìm thấy rồi!"
        };
        uow.Seed(interaction);
        foreach (var option in new[]
        {
            new ListeningInteractionOption { Id = 901, ListeningInteractionId = interaction.Id, SortOrder = 1, Text = "th", IsMatch = true },
            new ListeningInteractionOption { Id = 902, ListeningInteractionId = interaction.Id, SortOrder = 2, Text = "b" },
            new ListeningInteractionOption { Id = 903, ListeningInteractionId = interaction.Id, SortOrder = 3, Text = "m" }
        }) uow.Seed(option);
        var (service, _, _) = Build(uow);

        var error = await Assert.ThrowsAsync<BadRequestException>(() => service.UpdateListeningInteractionAsync(1, 1, interaction.Id,
            new UpdateListeningInteractionRequestDto { VersionId = 1, BlankIndex = 1 }));

        Assert.Contains("LETTER_BLANK_INVALID", error.Message);
        Assert.Equal(0, interaction.BlankIndex);
    }

    [Fact]
    public async Task Review_EditAge6Picture_RejectsGradedOption()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        uow.Seed(new ListeningInteraction
        {
            Id = 900, StoryVersionId = 1, TargetAge = 6, Type = ListeningInteractionType.PicturePrediction,
            AnchorOffset = ListeningTestStory.Block("P4").EndOffset, Prompt = "Thỏ sẽ về đâu?", WaitFeedback = "Cùng nghe tiếp nhé."
        });
        foreach (var option in new[]
        {
            new ListeningInteractionOption { Id = 901, ListeningInteractionId = 900, SortOrder = 1, Text = "Về hang", ImageDescription = "Thỏ về hang." },
            new ListeningInteractionOption { Id = 902, ListeningInteractionId = 900, SortOrder = 2, Text = "Về rừng", ImageDescription = "Thỏ tới rừng." }
        }) uow.Seed(option);
        var (service, _, _) = Build(uow);

        var error = await Assert.ThrowsAsync<BadRequestException>(() => service.UpdateListeningInteractionAsync(1, 1, 900,
            new UpdateListeningInteractionRequestDto { VersionId = 1, Options = [new() { Id = 901, IsMatch = true }] }));

        Assert.Contains("MATCH_RULE_INVALID", error.Message);
        Assert.False(uow.Items<ListeningInteractionOption>().Single(x => x.Id == 901).IsMatch);
    }

    [Fact]
    public async Task Review_GroupsTaggedAgeSets_AndOmitsUntaggedRows()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        uow.Seed(new ListeningInteraction { Id = 901, StoryVersionId = 1,
            Type = ListeningInteractionType.Checkpoint, AnchorOffset = ListeningTestStory.Block("P1").EndOffset });

        var dto = await Build(uow).Service.GetListeningForReviewAsync(1, 1);

        Assert.Equal(new[] { 6, 7, 8 }, dto.AgeSets.Select(x => x.TargetAge));
        Assert.DoesNotContain(dto.Items, x => x.Id == 901);
        Assert.Empty(dto.Issues);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Creator_package_confirmation_only_ignores_reports_pinned_to_a_previous_version(bool currentReport)
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        uow.Items<UserAccount>().Single().Role = UserRole.ContentCreator;
        var story = uow.Items<Story>().Single();
        CreatorGenerationTestContext.Configure(story, uow.Items<StoryGenerationRequest>().Single());
        uow.Seed(new ModerationItem { Id = 21, StoryId = story.Id,
            StoryVersionId = currentReport ? 1 : 99, ItemType = ModerationItemType.ContentReport, Status = ModerationItemStatus.Pending });
        var evaluator = new Mock<IGrayZoneEvaluator>();
        evaluator.SetupGet(x => x.IsConfigured).Returns(true);
        evaluator.Setup(x => x.EvaluateAsync(It.IsAny<GrayZoneScan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((GrayZoneScan scan, CancellationToken _) => new GrayZoneAssessment(ModerationZone.Safe,
                GrayZoneEvaluator.Fingerprint(scan), scan.Phase, "policy", "fixture", "fixture", 0, []));
        var workflow = new GrayZoneWorkflowService(uow, new Mock<IAuditLogWriter>().Object);
        var check = new GrayZoneContentCheckService(uow, evaluator.Object, workflow, new Mock<IChildProfileAccessGuard>().Object);
        var service = new StoryReviewService(uow, ListeningTestStory.AiClient().Object,
            new InMemoryProposalCache(), new InMemoryReviewCompletionStore(), moderation: check);
        var input = new ConfirmStoryPackageRequestDto { VersionId = 1, OperationId = "confirm-revised-package-01" };

        if (currentReport)
        {
            var error = await Assert.ThrowsAsync<ConflictException>(() => service.ConfirmPackageAsync(1, story.Id, input));
            Assert.Equal("MODERATION_SOURCE_LOCKED", error.Message);
            Assert.Empty(uow.Items<StoryGenerationJob>());
        }
        else
        {
            await service.ConfirmPackageAsync(1, story.Id, input);
            Assert.Equal(StoryStatus.MediaProcessing, story.Status);
            Assert.Single(uow.Items<StoryGenerationJob>(), j => j.Operation == GenerationJobOperation.GenerateMediaPackage);
            Assert.Single(uow.Items<StoryAuthoringOperation>());
        }
        Assert.Equal(ModerationItemStatus.Pending, uow.Items<ModerationItem>().Single().Status);
    }

    [Fact]
    public async Task Cached_story_proposal_cannot_mutate_a_confirmed_package()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        var (service, _, cache) = Build(uow);
        var original = uow.Items<StoryVersion>().Single().Content;
        var proposalId = await cache.CreateAsync(new AIProposalDto
        {
            RequestedByUserId = 1, StoryId = 1, StoryVersionId = 1,
            ArtifactType = "story", OperationType = "partial_edit",
            SuggestedContent = JsonSerializer.SerializeToElement(new { content = "Nội dung mới chưa được xác nhận." }),
            ExpiresAt = DateTime.UtcNow.AddHours(1)
        });
        await service.ConfirmPackageAsync(1, 1, new() { VersionId = 1, OperationId = "confirm-before-apply-01" });

        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            new ProposalService(cache, uow).ApplyProposalAsync(1, 1, proposalId));

        Assert.Equal("CONFIRMED_CONTENT_PACKAGE_IMMUTABLE", error.Message);
        Assert.Equal(original, uow.Items<StoryVersion>().Single().Content);
        Assert.Equal("pending", (await cache.GetAsync(proposalId))!.Status);
        Assert.Single(uow.Items<StoryGenerationJob>(), x => x.Operation == GenerationJobOperation.GenerateMediaPackage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_package_confirmation_is_durable_and_does_not_need_separate_listening_click(bool creator)
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        if (creator)
        {
            uow.Items<UserAccount>().Single().Role = UserRole.ContentCreator;
            CreatorGenerationTestContext.Configure(uow.Items<Story>().Single(), uow.Items<StoryGenerationRequest>().Single());
        }
        var (service, _, _) = Build(uow);
        Assert.Contains((await service.ValidateAsync(1, 1)).Checks, x => x.Name == "listening_reviewed" && !x.Passed);
        var input = new ConfirmStoryPackageRequestDto { VersionId = 1, OperationId = "confirm-whole-package-01" };
        var first = await service.ConfirmPackageAsync(1, 1, input);
        var (restarted, _, _) = Build(uow);
        var replay = await restarted.ConfirmPackageAsync(1, 1, input);
        Assert.Equal(first, replay);
        Assert.Single(uow.Items<StoryGenerationJob>(), x => x.Operation == GenerationJobOperation.GenerateMediaPackage);
        Assert.Single(uow.Items<StoryAuthoringOperation>());
        Assert.False(uow.Items<Story>().Single().IsPublished);
        Assert.Equal(creator ? StoryStatus.MediaProcessing : StoryStatus.Approved, uow.Items<Story>().Single().Status);
        await Assert.ThrowsAsync<ConflictException>(() => restarted.UpdateVocabularyAsync(1, 1,
            new UpdateVocabularyRequestDto { VersionId = 1 }));
    }

    [Theory]
    [InlineData("wrong-user")]
    [InlineData("stale-version")]
    [InlineData("invalid-listening")]
    [InlineData("policy-changed")]
    public async Task Package_confirmation_never_bypasses_permission_version_quality_or_policy(string scenario)
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        if (scenario == "invalid-listening") uow.Items<ListeningInteraction>().First().Prompt = "";
        if (scenario == "policy-changed") uow.Seed(new SafetyPolicy { Id = 1, ChildProfileId = 1, ReadabilityScoreThreshold = 99m });
        var (service, _, _) = Build(uow);
        var error = await Record.ExceptionAsync(() => service.ConfirmPackageAsync(scenario == "wrong-user" ? 99 : 1, 1,
            new() { VersionId = scenario == "stale-version" ? 99 : 1, OperationId = "confirm-blocked-package-01" }));
        if (scenario == "wrong-user") Assert.IsType<ForbiddenException>(error);
        else if (scenario == "invalid-listening") Assert.IsType<BadRequestException>(error);
        else Assert.IsType<ConflictException>(error);
        if (scenario == "policy-changed") Assert.Equal("READABILITY_POLICY_CHANGED", error!.Message);
        Assert.Empty(uow.Items<StoryGenerationJob>());
        Assert.Empty(uow.Items<StoryAuthoringOperation>());
        Assert.Equal(StoryStatus.ContentReview, uow.Items<Story>().Single().Status);
    }

    [Fact]
    public async Task PublishedLearningPreview_NotPublishedCreatorStory_IsNotFound()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        var story = uow.Items<Story>().Single();
        story.Scope = StoryScope.Creator;
        story.Status = StoryStatus.Ready;
        story.IsPublished = false;
        await Assert.ThrowsAsync<NotFoundException>(() => Build(uow).Service.GetPublishedLearningPreviewAsync(1));
    }

    [Fact]
    public async Task PublishedLearningPreview_PublishedLearningStory_ReturnsQuizAndListeningWithSceneIndex()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        var story = uow.Items<Story>().Single();
        CreatorGenerationTestContext.Configure(story, uow.Items<StoryGenerationRequest>().Single());
        story.Status = StoryStatus.Ready;
        story.IsPublished = true;
        uow.Seed(new StoryScene { Id = 1, StoryVersionId = 1, SceneIndex = 3 });
        var first = uow.Items<ListeningInteraction>().First(x => !x.IsDeleted && x.TargetAge != null);
        first.StorySceneId = 1;

        var dto = await Build(uow).Service.GetPublishedLearningPreviewAsync(1);

        Assert.NotNull(dto.Quiz);
        Assert.Equal(3, dto.Quiz!.Items.Count);
        Assert.NotNull(dto.Listening);
        Assert.Equal(3, dto.Listening!.Items.Single(x => x.Id == first.Id).SceneIndex);
    }

    private static (StoryReviewService Service, InMemoryReviewCompletionStore Store, InMemoryProposalCache Cache) Build(
        StoryReviewServiceTests.FakeUnitOfWork uow)
    {
        var store = new InMemoryReviewCompletionStore();
        var cache = new InMemoryProposalCache();
        return (new StoryReviewService(uow, ListeningTestStory.AiClient().Object, cache, store), store, cache);
    }

    private static ListeningInteraction First(StoryReviewServiceTests.FakeUnitOfWork uow, ListeningInteractionType type) =>
        uow.Items<ListeningInteraction>().Where(x => x.Type == type && !x.IsDeleted).OrderBy(x => x.Id).First();

    [Fact]
    public async Task Get_returns_plan_items_and_no_issues_for_a_generated_package()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        var (service, _, _) = Build(uow);

        var dto = await service.GetListeningForReviewAsync(1, 1);

        Assert.True(dto.Required);
        Assert.False(dto.Reviewed);
        Assert.Empty(dto.Issues);
        Assert.Equal(dto.Plan.Sum(p => p.Count), dto.Items.Count);
        Assert.Contains(dto.Plan, p => p.Type == "CharacterLetter");
        Assert.Contains(dto.Plan, p => p.Type == "WhoSaidIt" && p.Count == 1);
        Assert.Equal([6, 7, 8], dto.AgeSets.Select(x => x.TargetAge));
    }

    [Fact]
    public async Task Single_paragraph_story_does_not_require_listening()
    {
        var (service, _, _) = Build(StoryReviewServiceTests.SeedContentReview());

        var dto = await service.GetListeningForReviewAsync(1, 1);

        Assert.False(dto.Required);
        Assert.Empty(dto.Plan);
        Assert.True(await service.CompleteListeningReviewAsync(1, 1)); // không bắt buộc thì bấm cũng không lỗi
    }

    [Fact]
    public void Unknown_fields_land_in_extension_data()
    {
        var input = JsonSerializer.Deserialize<UpdateListeningInteractionRequestDto>(
            "{\"versionId\":1,\"madeUpField\":\"x\",\"options\":[{\"id\":1,\"madeUpOptionField\":1}]}",
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        Assert.True(input.ExtensionData!.ContainsKey("madeUpField"));
        Assert.True(input.Options![0].ExtensionData!.ContainsKey("madeUpOptionField"));
    }

    [Fact]
    public async Task Update_rejects_non_editable_field()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        var (service, _, _) = Build(uow);
        var target = First(uow, ListeningInteractionType.Checkpoint);

        var error = await Assert.ThrowsAsync<BadRequestException>(() => service.UpdateListeningInteractionAsync(1, 1, target.Id,
            new UpdateListeningInteractionRequestDto { VersionId = 1, ExtensionData = new() { ["anchorOffset"] = JsonSerializer.SerializeToElement(3) } }));

        Assert.Equal("FIELD_NOT_EDITABLE", error.Message);
    }

    [Fact]
    public async Task Update_with_grading_word_is_rejected_and_nothing_is_saved()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        var (service, _, _) = Build(uow);
        var target = First(uow, ListeningInteractionType.Checkpoint);
        var before = target.Prompt;

        var error = await Assert.ThrowsAsync<BadRequestException>(() => service.UpdateListeningInteractionAsync(1, 1, target.Id,
            new UpdateListeningInteractionRequestDto { VersionId = 1, Prompt = "Sai rồi, Thỏ đang làm gì?" }));

        Assert.StartsWith("LISTENING_TEXT_INVALID:", error.Message);
        Assert.Contains("GRADING_WORD", error.Message);
        Assert.Equal(before, target.Prompt);
    }

    [Fact]
    public async Task Update_saves_text_retires_media_and_clears_confirmation()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        var (service, store, _) = Build(uow);
        var target = First(uow, ListeningInteractionType.Checkpoint);
        var media = new MediaAsset { Id = 1, ListeningInteractionId = target.Id, IsCurrent = true };
        uow.Seed(media);
        Assert.True(await service.CompleteListeningReviewAsync(1, 1));

        var dto = await service.UpdateListeningInteractionAsync(1, 1, target.Id,
            new UpdateListeningInteractionRequestDto { VersionId = 1, Prompt = "  Lúc trời tối, Thỏ thấy thế nào?  " });

        Assert.Equal("Lúc trời tối, Thỏ thấy thế nào?", target.Prompt);
        Assert.False(media.IsCurrent);
        Assert.False(store.IsListeningReviewed(1, 1));
        Assert.False(dto.Reviewed);
    }

    [Fact]
    public async Task Update_saves_a_new_passage_and_a_new_correct_answer()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        var (service, store, _) = Build(uow);
        var target = First(uow, ListeningInteractionType.Checkpoint);
        var options = uow.Items<ListeningInteractionOption>().Where(o => o.ListeningInteractionId == target.Id).ToArray();
        var right = options.Single(o => o.IsMatch);
        var other = options.First(o => !o.IsMatch);
        var passage = ListeningTestStory.Block("P1").Text.Trim();
        Assert.NotEqual(passage, target.SourceQuote);
        Assert.True(await service.CompleteListeningReviewAsync(1, 1));

        await service.UpdateListeningInteractionAsync(1, 1, target.Id, new UpdateListeningInteractionRequestDto
        {
            VersionId = 1, SourceQuote = passage,
            Options = [new() { Id = right.Id, IsMatch = false }, new() { Id = other.Id, IsMatch = true }]
        });

        Assert.Equal(passage, target.SourceQuote);
        Assert.False(right.IsMatch);
        Assert.True(other.IsMatch);
        Assert.False(store.IsListeningReviewed(1, 1));
    }

    [Fact]
    public async Task Update_rejects_option_of_another_interaction_and_stale_version()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        var (service, _, _) = Build(uow);
        var target = First(uow, ListeningInteractionType.Checkpoint);
        var foreign = uow.Items<ListeningInteractionOption>().First(o => o.ListeningInteractionId != target.Id);

        var notFound = await Assert.ThrowsAsync<BadRequestException>(() => service.UpdateListeningInteractionAsync(1, 1, target.Id,
            new UpdateListeningInteractionRequestDto { VersionId = 1, Options = [new UpdateListeningOptionDto { Id = foreign.Id, Text = "Thỏ" }] }));
        var stale = await Assert.ThrowsAsync<ConflictException>(() => service.UpdateListeningInteractionAsync(1, 1, target.Id,
            new UpdateListeningInteractionRequestDto { VersionId = 99, Prompt = "Thỏ thấy thế nào?" }));

        Assert.Equal("LISTENING_OPTION_NOT_FOUND", notFound.Message);
        Assert.Equal("STALE_STORY_VERSION", stale.Message);
    }

    private static ListeningSkipRequestDto SkipAge6 => new() { VersionId = 1, TargetAge = 6 };

    [Fact]
    public async Task Skip_hides_the_activity_and_the_story_stays_approvable()
    {
        var uow = await SeedAge6PackageAsync();
        var (service, store, _) = Build(uow);
        var target = First(uow, ListeningInteractionType.Checkpoint);
        var others = Active(uow).Where(x => x.Type != target.Type).ToArray();
        Assert.True(await service.CompleteListeningReviewAsync(1, 1));

        var review = await service.SkipListeningTypeAsync(1, 1, target.Type, SkipAge6);

        Assert.Empty(review.Issues);
        Assert.DoesNotContain(review.Items, x => x.Type == nameof(ListeningInteractionType.Checkpoint));
        var skipped = Assert.Single(review.Skipped);
        Assert.Equal((6, nameof(ListeningInteractionType.Checkpoint), true), (skipped.TargetAge, skipped.Type, skipped.HasContent));
        Assert.True(target.IsDeleted);
        Assert.All(uow.Items<ListeningInteractionOption>().Where(x => x.ListeningInteractionId == target.Id), x => Assert.True(x.IsDeleted));
        Assert.All(others, x => Assert.False(x.IsDeleted));
        Assert.False(store.IsListeningReviewed(1, 1)); // bộ đã đổi: người duyệt xác nhận lại
        Assert.True(await service.CompleteListeningReviewAsync(1, 1));
        Assert.True(Check(await service.ValidateAsync(1, 1), "listening_valid").Passed);
        // Bước media và bước kiểm tra trước khi mở cho bé cũng không đòi loại đã bỏ.
        Assert.Contains((6, target.Type), await ListeningSkips.LoadAsync(uow, 1, default));
    }

    [Fact]
    public async Task Restore_brings_back_the_same_activity_without_ai()
    {
        var uow = await SeedAge6PackageAsync();
        var store = new InMemoryReviewCompletionStore();
        var ai = ListeningTestStory.AiClient();
        ai.Invocations.Clear();
        var service = new StoryReviewService(uow, ai.Object, new InMemoryProposalCache(), store);
        var target = First(uow, ListeningInteractionType.Checkpoint);
        var before = Active(uow).Select(x => x.Id).ToArray();
        var options = uow.Items<ListeningInteractionOption>().Where(x => x.ListeningInteractionId == target.Id).ToArray();
        await service.SkipListeningTypeAsync(1, 1, target.Type, SkipAge6);
        Assert.True(await service.CompleteListeningReviewAsync(1, 1));

        var review = await service.RestoreListeningTypeAsync(1, 1, target.Type, SkipAge6);

        Assert.Empty(review.Skipped);
        Assert.Empty(review.Issues);
        Assert.Equal(before, Active(uow).Select(x => x.Id).ToArray());
        Assert.NotEmpty(options);
        Assert.All(options, x => Assert.False(x.IsDeleted));
        Assert.False(store.IsListeningReviewed(1, 1));
        VerifyAiCalls(ai, 0);
        // Bỏ lại lần nữa vẫn được.
        Assert.Single((await service.SkipListeningTypeAsync(1, 1, target.Type, SkipAge6)).Skipped);
        Assert.Single(uow.Items<StoryAuthoringOperation>());
    }

    [Fact]
    public async Task Restore_does_not_bring_back_rows_replaced_before_the_skip()
    {
        var uow = await SeedAge6PackageAsync();
        var (service, _, cache) = Build(uow);
        var replaced = First(uow, ListeningInteractionType.Checkpoint);
        var proposal = await service.CreateListeningProposalAsync(1, 1, replaced.Type, targetAge: 6);
        await new ProposalService(cache, uow, service).ApplyProposalAsync(1, 1, proposal.ProposalId);
        var current = First(uow, ListeningInteractionType.Checkpoint);

        await service.SkipListeningTypeAsync(1, 1, current.Type, SkipAge6);
        await service.RestoreListeningTypeAsync(1, 1, current.Type, SkipAge6);

        Assert.True(replaced.IsDeleted);
        Assert.False(current.IsDeleted);
    }

    [Fact]
    public async Task Skip_a_type_the_ai_could_not_make_unblocks_the_story_and_restore_asks_for_it_again()
    {
        var uow = await SeedAge6PackageAsync();
        var (service, _, _) = Build(uow);
        foreach (var row in Active(uow).Where(x => x.Type == ListeningInteractionType.Checkpoint)) row.IsDeleted = true;
        await Assert.ThrowsAsync<ConflictException>(() => service.CompleteListeningReviewAsync(1, 1));

        var review = await service.SkipListeningTypeAsync(1, 1, ListeningInteractionType.Checkpoint, SkipAge6);

        Assert.False(Assert.Single(review.Skipped).HasContent);
        Assert.True(await service.CompleteListeningReviewAsync(1, 1));
        var restored = await service.RestoreListeningTypeAsync(1, 1, ListeningInteractionType.Checkpoint, SkipAge6);
        Assert.Equal("LISTENING_MISSING", Assert.Single(restored.Issues).Code);
    }

    [Fact]
    public async Task Skip_keeps_at_least_one_activity_for_the_age()
    {
        var uow = await SeedAge6PackageAsync();
        var (service, _, _) = Build(uow);
        var types = Active(uow).Select(x => x.Type).Distinct().ToArray();
        foreach (var type in types[..^1]) await service.SkipListeningTypeAsync(1, 1, type, SkipAge6);

        var error = await Assert.ThrowsAsync<ConflictException>(() => service.SkipListeningTypeAsync(1, 1, types[^1], SkipAge6));

        Assert.Equal("LISTENING_INTERACTION_REQUIRED", error.Message);
        Assert.Equal(types[^1], Assert.Single(Active(uow)).Type);
        Assert.True(await service.CompleteListeningReviewAsync(1, 1));
    }

    [Fact]
    public async Task Skipped_type_is_not_generated_or_regenerated_by_ai()
    {
        var uow = await SeedAge6PackageAsync();
        var (service, _, cache) = Build(uow);
        var type = ListeningInteractionType.Checkpoint;
        var early = await service.CreateListeningProposalAsync(1, 1, type, targetAge: 6);
        await service.SkipListeningTypeAsync(1, 1, type, SkipAge6);
        var kept = Active(uow).Select(x => x.Type).Distinct().Count();
        var ai = ListeningTestStory.AiClient();

        Assert.Equal(0, (await Artifacts(uow, ai, new InMemoryReviewCompletionStore()).GenerateArtifactsAsync(1, 1, MissingOnly)).ListeningRemaining);
        VerifyAiCalls(ai, 0);
        await Artifacts(uow, ai, new InMemoryReviewCompletionStore()).GenerateArtifactsAsync(1, 1, ListeningOnly);
        VerifyAiCalls(ai, kept);
        Assert.DoesNotContain(Active(uow), x => x.Type == type);

        var regenerate = await Assert.ThrowsAsync<ConflictException>(() => service.CreateListeningProposalAsync(1, 1, type, targetAge: 6));
        Assert.Equal("LISTENING_TYPE_SKIPPED", regenerate.Message);
        var apply = await Assert.ThrowsAsync<ConflictException>(() => new ProposalService(cache, uow, service).ApplyProposalAsync(1, 1, early.ProposalId));
        Assert.Equal("LISTENING_TYPE_SKIPPED", apply.Message);
    }

    [Theory]
    [InlineData("version", "STALE_STORY_VERSION")]
    [InlineData("locked", null)]
    [InlineData("owner", null)]
    [InlineData("type", "LISTENING_TYPE_NOT_IN_PLAN")]
    [InlineData("age", "LISTENING_TYPE_NOT_IN_PLAN")]
    [InlineData("confirmed", "CONFIRMED_CONTENT_PACKAGE_IMMUTABLE")]
    public async Task Skip_and_restore_keep_the_review_rules(string scenario, string? message)
    {
        var uow = await SeedAge6PackageAsync();
        var (service, _, _) = Build(uow);
        var type = scenario == "type" ? ListeningInteractionType.FillBlank : ListeningInteractionType.Checkpoint;
        var request = new ListeningSkipRequestDto { VersionId = scenario == "version" ? 99 : 1, TargetAge = scenario == "age" ? 10 : 6 };
        if (scenario == "locked") uow.Items<Story>().Single().Status = StoryStatus.Ready;
        if (scenario == "confirmed")
            uow.Seed(new StoryAuthoringOperation { Id = 50, StoryId = 1, StoryVersionId = 1, Kind = "package-confirm", OperationId = "p" });
        var before = Active(uow).Length;

        foreach (var call in new Func<Task>[]
                 {
                     () => service.SkipListeningTypeAsync(scenario == "owner" ? 77 : 1, 1, type, request),
                     () => service.RestoreListeningTypeAsync(scenario == "owner" ? 77 : 1, 1, type, request)
                 })
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(call);
            if (message is not null) Assert.Equal(message, error.Message);
            else if (scenario == "owner") Assert.IsType<ForbiddenException>(error);
            else Assert.IsType<ConflictException>(error);
        }
        Assert.Equal(before, Active(uow).Length);
    }

    [Fact]
    public async Task Applying_an_ai_edit_also_moves_the_skipped_activity()
    {
        var uow = await SeedAge6PackageAsync();
        var ai = ListeningTestStory.AiClient();
        ai.Setup(x => x.EvaluateContentSafetyAsync(It.IsAny<StoryPlatform.Contracts.AI.Requests.EvaluateContentSafetyRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StoryPlatform.Contracts.AI.Responses.EvaluateContentSafetyResponse { IsAllowed = true, SafetyScore = 99 });
        var cache = new InMemoryProposalCache();
        const string longer = "Ngày xửa ngày xưa, ở một khu rừng nhỏ có rất nhiều hoa, ";
        var service = new StoryReviewService(uow, ai.Object, cache, new InMemoryReviewCompletionStore(), assistance: new FakeAssistanceClient(longer));
        var target = First(uow, ListeningInteractionType.Checkpoint);
        var options = uow.Items<ListeningInteractionOption>().Where(x => x.ListeningInteractionId == target.Id).ToArray();
        await service.SkipListeningTypeAsync(1, 1, target.Type, SkipAge6);
        var before = (target.AnchorOffset, target.SourceStart, target.SourceEnd);
        var optionStarts = options.Select(x => x.SourceStart).ToArray();
        var oldLength = uow.Items<StoryVersion>().Single().Content!.Length;

        var proposal = await service.CreateProposalAsync(1, 1, new PartialEditRequestDto
            { VersionId = 1, Selection = new() { Start = 0, EndExclusive = 1 }, Instruction = "Mở đầu dài hơn" });
        await new ProposalService(cache, uow, service).ApplyProposalAsync(1, 1, proposal.ProposalId);

        var moved = uow.Items<StoryVersion>().Single().Content!.Length - oldLength;
        Assert.True(moved > 40);
        Assert.Equal((before.AnchorOffset + moved, before.SourceStart + moved, before.SourceEnd + moved),
            (target.AnchorOffset, target.SourceStart, target.SourceEnd));
        Assert.Equal(optionStarts.Select(x => x + moved), options.Select(x => x.SourceStart));
        Assert.True(target.IsDeleted);
        Assert.Empty((await service.RestoreListeningTypeAsync(1, 1, target.Type, SkipAge6)).Issues);
    }

    [Fact]
    public async Task Editing_the_story_keeps_the_skip_and_it_can_still_be_restored()
    {
        var uow = await SeedAge6PackageAsync();
        var ai = ListeningTestStory.AiClient();
        ai.Setup(x => x.EvaluateContentSafetyAsync(It.IsAny<StoryPlatform.Contracts.AI.Requests.EvaluateContentSafetyRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StoryPlatform.Contracts.AI.Responses.EvaluateContentSafetyResponse { IsAllowed = true, SafetyScore = 99 });
        var service = new StoryReviewService(uow, ai.Object, new InMemoryProposalCache(), new InMemoryReviewCompletionStore());
        var target = First(uow, ListeningInteractionType.Checkpoint);
        await service.SkipListeningTypeAsync(1, 1, target.Type, SkipAge6);
        var before = uow.Items<StoryVersion>().Single();

        await service.UpdateStoryAsync(1, 1, new UpdateStoryRequestDto
            { VersionId = before.Id, Title = before.Title + " nhỏ", Content = before.Content!, Lesson = before.Lesson! });

        var review = await service.GetListeningForReviewAsync(1, 1);
        Assert.Empty(review.Issues);
        Assert.True(Assert.Single(review.Skipped).HasContent);
        Assert.DoesNotContain(review.Items, x => x.Type == target.Type.ToString());
        var restored = await service.RestoreListeningTypeAsync(1, 1, target.Type, new() { VersionId = review.VersionId, TargetAge = 6 });
        Assert.NotEqual(before.Id, review.VersionId);
        Assert.Empty(restored.Issues);
        var item = Assert.Single(restored.Items, x => x.Type == target.Type.ToString());
        Assert.Equal(target.Prompt, item.Prompt);
        Assert.NotEmpty(item.Options);
        Assert.True(target.IsDeleted); // dòng của bản cũ giữ nguyên
    }

    [Fact]
    public async Task Skip_and_restore_work_on_a_real_database()
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var dbOptions = new DbContextOptionsBuilder<StoryPlatform.Infrastructure.Persistence.ApplicationDbContext>().UseSqlite(connection).Options;
        var version = new StoryVersion { Id = 1, StoryId = 1, VersionNo = 1, IsCurrent = true, Title = "Thỏ con",
            Content = ListeningTestStory.Content, Lesson = "Nhờ người lớn giúp khi bị lạc" };
        var scope = ListeningInteractionGenerator.CreateScope(version,
            new StoryPlatform.Application.Features.AIStoryInput.Models.AIStoryInputContextSnapshot(
                1, "6-8", 2, "level_2", "vi", 1000, "always_manual", [], [], [], []), 6);
        var type = ListeningInteractionType.Checkpoint;
        async Task InDbAsync(Func<StoryPlatform.Infrastructure.Persistence.Repositories.UnitOfWork, ListeningInteractionGenerator, Task> action)
        {
            await using var db = new CreatorManualMediaPersistenceTests.Db(dbOptions);
            var uow = new StoryPlatform.Infrastructure.Persistence.Repositories.UnitOfWork(db);
            await action(uow, new ListeningInteractionGenerator(uow, ListeningTestStory.AiClient().Object));
            await uow.SaveChangesAsync();
        }
        await using (var db = new CreatorManualMediaPersistenceTests.Db(dbOptions))
        {
            await db.Database.EnsureCreatedAsync();
            db.Add(new UserAccount { Id = 1, Username = "parent", Email = "parent@example.com", FullName = "Parent", PasswordHash = "x", Role = UserRole.User });
            db.Add(new Story { Id = 1, Title = "Thỏ con", AuthorUserId = 1 });
            db.Add(version);
            await db.SaveChangesAsync();
        }
        await InDbAsync(async (_, generator) =>
        {
            foreach (var item in scope.Plan.Items)
                await generator.InsertAsync(1, (await generator.GenerateAsync(scope, item.Type, "sqlite", default)).Drafts, default);
        });
        var total = scope.Plan.Items.Sum(x => x.Count);

        for (var round = 0; round < 2; round++) // bỏ lại sau khi khôi phục dùng chung một dòng ghi nhận
        {
            await InDbAsync((uow, generator) => ListeningSkips.SkipAsync(uow, generator, 1, 1, 1, 6, type, default));
            await InDbAsync(async (uow, generator) =>
            {
                var inspection = await generator.InspectAsync(scope, default);
                Assert.True(inspection.Valid);
                Assert.DoesNotContain(inspection.Items, x => x.Interaction.Type == type);
                Assert.Contains((6, type), await ListeningSkips.LoadAsync(uow, 1, default));
            });
            await InDbAsync((uow, _) => ListeningSkips.RestoreAsync(uow, 1, 1, 1, 6, type, default));
            await InDbAsync(async (uow, generator) =>
            {
                var inspection = await generator.InspectAsync(scope, default);
                Assert.True(inspection.Valid);
                Assert.Equal(total, inspection.Items.Count);
                Assert.All(inspection.Items.Where(x => x.Interaction.Type == type), x => Assert.NotEmpty(x.Options));
                Assert.Empty(await ListeningSkips.LoadAsync(uow, 1, default));
            });
        }
    }

    [Fact]
    public async Task Complete_rejects_an_incomplete_package()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow, ListeningInteractionType.Checkpoint);
        var (service, store, _) = Build(uow);

        var error = await Assert.ThrowsAsync<ConflictException>(() => service.CompleteListeningReviewAsync(1, 1));

        Assert.Equal("LISTENING_PACKAGE_INVALID", error.Message);
        Assert.False(store.IsListeningReviewed(1, 1));
    }

    [Fact]
    public async Task Complete_marks_a_valid_package()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        var (service, store, _) = Build(uow);

        Assert.True(await service.CompleteListeningReviewAsync(1, 1));

        Assert.True(store.IsListeningReviewed(1, 1));
        Assert.True((await service.GetListeningForReviewAsync(1, 1)).Reviewed);
    }
    [Fact]
    public async Task Regenerate_then_apply_replaces_only_that_type_and_clears_confirmation()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        var (service, store, cache) = Build(uow);
        Assert.True(await service.CompleteListeningReviewAsync(1, 1));
        var oldRolePlay = First(uow, ListeningInteractionType.RolePlay);
        var checkpointIds = uow.Items<ListeningInteraction>().Where(x => x.Type == ListeningInteractionType.Checkpoint).Select(x => x.Id).ToArray();

        var created = await service.CreateListeningProposalAsync(1, 1, ListeningInteractionType.RolePlay);
        Assert.False(oldRolePlay.IsDeleted); // chưa áp thì chưa đổi
        var applied = await new ProposalService(cache, uow, service).ApplyProposalAsync(1, 1, created.ProposalId);

        Assert.True(applied.Success);
        Assert.True(oldRolePlay.IsDeleted);
        Assert.Single(uow.Items<ListeningInteraction>(), x => x.Type == ListeningInteractionType.RolePlay && !x.IsDeleted);
        Assert.Equal(checkpointIds, uow.Items<ListeningInteraction>()
            .Where(x => x.Type == ListeningInteractionType.Checkpoint && !x.IsDeleted).Select(x => x.Id).ToArray());
        Assert.False(store.IsListeningReviewed(1, 1));
        Assert.Empty((await service.GetListeningForReviewAsync(1, 1)).Issues);
    }

    [Fact]
    public async Task Regenerate_of_a_type_outside_the_plan_conflicts()
    {
        var uow = ListeningTestStory.SeedReviewStory(); // 6-8 không có FillBlank
        var (service, _, _) = Build(uow);

        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            service.CreateListeningProposalAsync(1, 1, ListeningInteractionType.FillBlank));

        Assert.Equal("LISTENING_TYPE_NOT_IN_PLAN", error.Message);
    }

    [Fact]
    public async Task Proposal_for_an_old_version_is_rejected()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        var (service, _, cache) = Build(uow);
        var created = await service.CreateListeningProposalAsync(1, 1, ListeningInteractionType.Checkpoint);
        var v1 = uow.Items<StoryVersion>().Single();
        v1.IsCurrent = false;
        uow.Seed(new StoryVersion { Id = 2, StoryId = 1, VersionNo = 2, Title = v1.Title, Content = v1.Content, Lesson = v1.Lesson, IsCurrent = true });

        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            new ProposalService(cache, uow, service).ApplyProposalAsync(1, 1, created.ProposalId));

        Assert.Equal("STALE_PROPOSAL_VERSION", error.Message);
    }

    [Fact]
    public async Task Validation_failure_while_regenerating_returns_the_type_code()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        var ai = ListeningTestStory.AiClient();
        ai.Setup(x => x.GenerateListeningInteractionAsync(Moq.It.IsAny<StoryPlatform.Contracts.AI.Requests.GenerateListeningInteractionRequest>(), Moq.It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StoryPlatform.Contracts.AI.Responses.GenerateListeningInteractionResponse()); // rỗng → COUNT_MISMATCH mãi
        var service = new StoryReviewService(uow, ai.Object, new InMemoryProposalCache(), new InMemoryReviewCompletionStore());

        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            service.CreateListeningProposalAsync(1, 1, ListeningInteractionType.RolePlay));

        Assert.Equal("ROLE_PLAY_VALIDATION_FAILED", error.Message);
    }
    private static ValidationCheckDto Check(ValidationResultDto result, string name) => result.Checks.Single(c => c.Name == name);

    [Fact]
    public async Task Validate_requires_a_valid_package_and_reviewer_confirmation()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        var (service, _, _) = Build(uow);

        var before = await service.ValidateAsync(1, 1);
        await service.CompleteListeningReviewAsync(1, 1);
        var after = await service.ValidateAsync(1, 1);

        Assert.True(Check(before, "listening_valid").Passed);
        Assert.False(Check(before, "listening_reviewed").Passed);
        Assert.False(before.CanApprove);
        Assert.True(Check(after, "listening_reviewed").Passed);
    }

    [Fact]
    public async Task Validate_names_each_failing_type_with_its_reason()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow, ListeningInteractionType.Checkpoint);
        var (service, _, _) = Build(uow);

        var issue = Assert.Single((await service.ValidateAsync(1, 1)).Issues, x => x.StartsWith("Các tương tác khi nghe chưa đạt: "));
        var review = await service.GetListeningForReviewAsync(1, 1);

        Assert.Contains("(chưa có tương tác loại này)", issue);
        Assert.All(review.Issues.Where(x => x.Code == "LISTENING_MISSING"), x => Assert.Equal("chưa có tương tác loại này", x.Message));
        Assert.Contains(review.Issues, x => x.Code == "LISTENING_MISSING");
    }

    [Theory]
    [InlineData(ListeningInteractionType.FollowAction, "câu yêu cầu cho bé phải bắt đầu bằng \"Bé giúp\"")]
    [InlineData(ListeningInteractionType.PictureSearch, "câu hỏi hoặc yêu cầu chưa đúng mẫu của loại này")]
    public void Reason_tells_the_reviewer_what_to_change(ListeningInteractionType type, string expected) =>
        Assert.Equal(expected, ListeningInteractionRules.Reason("SCHEMA_INVALID", "question", type));

    [Fact]
    public async Task Validate_reports_missing_types_and_missing_context()
    {
        var missing = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(missing, ListeningInteractionType.Checkpoint);
        var noContext = ListeningTestStory.SeedReviewStory(withContext: false);

        var missingCheck = Check(await Build(missing).Service.ValidateAsync(1, 1), "listening_valid");
        var noContextCheck = Check(await Build(noContext).Service.ValidateAsync(1, 1), "listening_valid");

        Assert.False(missingCheck.Passed);
        Assert.Contains("LISTENING_MISSING", missingCheck.Message);
        Assert.False(noContextCheck.Passed);
        Assert.Contains("LISTENING_CONTEXT_MISSING", noContextCheck.Message);
    }

    [Fact]
    public async Task Validate_skips_listening_for_single_paragraph_and_reading_media_only()
    {
        var single = StoryReviewServiceTests.SeedContentReview();
        var mediaOnly = ListeningTestStory.SeedReviewStory();
        mediaOnly.Items<Story>().Single().OutputMode = StoryOutputMode.ReadingMediaOnly;

        foreach (var uow in new[] { single, mediaOnly })
        {
            var result = await Build(uow).Service.ValidateAsync(1, 1);
            Assert.True(Check(result, "listening_valid").Passed);
            Assert.True(Check(result, "listening_reviewed").Passed);
        }
    }

    [Fact]
    public async Task Auto_publish_waits_for_listening_confirmation()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        uow.Seed(new SafetyPolicy
        {
            Id = 1, ChildProfileId = 1, ParentalGateEnabled = false,
            RequiredApprovalMode = ApprovalMode.AutoPublishOnThreshold, SafetyScoreThreshold = 80m
        });
        var (service, _, _) = Build(uow);

        Assert.Null(await service.EvaluateAndApplyAutoPublishAsync(1));
        Assert.Equal(StoryStatus.ContentReview, uow.Items<Story>().Single().Status);

        await service.CompleteListeningReviewAsync(1, 1);
        var published = await service.EvaluateAndApplyAutoPublishAsync(1);

        Assert.NotNull(published);
        Assert.Equal(StoryStatus.Approved, uow.Items<Story>().Single().Status);
    }

    [Fact]
    public async Task Review_package_shows_listening_status()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        var (service, _, _) = Build(uow);
        Assert.Equal("pending", (await service.GetReviewPackageAsync(1, 1)).Listening.State);

        await ListeningTestStory.SeedPackageAsync(uow);
        var ready = (await service.GetReviewPackageAsync(1, 1)).Listening;

        Assert.Equal("completed", ready.State);
        Assert.Equal(uow.Items<ListeningInteraction>().Count(x => !x.IsDeleted), ready.ItemCount);
        Assert.Equal("skipped", (await Build(StoryReviewServiceTests.SeedContentReview()).Service.GetReviewPackageAsync(1, 1)).Listening.State);
    }
    private static LearningArtifactService Artifacts(StoryReviewServiceTests.FakeUnitOfWork uow, Moq.Mock<StoryPlatform.Application.Abstractions.AI.IAIStoryGenerationClient> ai, InMemoryReviewCompletionStore store)
    {
        var guard = new Moq.Mock<StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces.IChildProfileAccessGuard>();
        return new LearningArtifactService(uow, ai.Object, guard.Object, reviewCompletionStore: store);
    }

    private static GenerateArtifactsRequestDto ListeningOnly => new() { IncludeVocabulary = false, IncludeQuiz = false, IncludeListening = true };

    [Fact]
    public async Task RebuildingReturnedCreatorRevisionRetiresOnlyItsUntaggedListening()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        var story = uow.Items<Story>().Single();
        story.Scope = StoryScope.Creator;
        story.ChildProfileId = null;
        story.ListeningTargetAge = 6;
        story.ModerationOutcome = StoryModerationOutcome.RequestEditAndResubmit;
        story.ModerationTargetVersionId = 2;
        uow.Items<UserAccount>().Single(x => x.Id == story.AuthorUserId).Role = UserRole.ContentCreator;
        var request = uow.Items<StoryGenerationRequest>().Single();
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var snapshot = JsonSerializer.Deserialize<StoryPlatform.Application.Features.AIStoryInput.Models.AIStoryInputContextSnapshot>(
            request.ContextSnapshotJson, json)!;
        request.ContextSnapshotJson = JsonSerializer.Serialize(snapshot with
        {
            AudienceScope = "Creator", CreatorUserId = story.AuthorUserId, ChildProfileId = null, RequiredApprovalMode = "always_manual"
        }, json);
        var revision = uow.Items<StoryVersion>().Single();
        revision.BaseVersionId = 2;
        revision.EditType = VersionEditType.HumanEdited;
        var legacy = new ListeningInteraction { Id = 900, StoryVersionId = revision.Id, Type = ListeningInteractionType.Checkpoint };
        var option = new ListeningInteractionOption { Id = 901, ListeningInteractionId = legacy.Id };
        var original = new ListeningInteraction { Id = 902, StoryVersionId = 2, Type = legacy.Type, TargetAge = 6 };
        uow.Seed(legacy);
        uow.Seed(option);
        uow.Seed(original);

        var result = await Artifacts(uow, ListeningTestStory.AiClient(), new InMemoryReviewCompletionStore())
            .GenerateArtifactsAsync(story.AuthorUserId, story.Id, ListeningOnly with { StoryVersionId = revision.Id });

        Assert.Equal(revision.Id, result.StoryVersionId);
        Assert.True(legacy.IsDeleted);
        Assert.True(option.IsDeleted);
        Assert.False(original.IsDeleted);
        var active = uow.Items<ListeningInteraction>().Where(x => x.StoryVersionId == revision.Id && !x.IsDeleted).ToArray();
        Assert.Equal(5, active.Length);
        Assert.All(active, x => Assert.Equal(6, x.TargetAge));
    }

    [Fact]
    public async Task Generate_artifacts_rebuilds_every_plan_type_and_clears_confirmation()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        var store = new InMemoryReviewCompletionStore();
        store.MarkListeningReviewed(1, 1, 1);
        var old = uow.Items<ListeningInteraction>().ToArray();

        var result = await Artifacts(uow, ListeningTestStory.AiClient(), store).GenerateArtifactsAsync(1, 1, ListeningOnly);

        Assert.Equal(old.Length, result.ListeningCount);
        Assert.All(old, x => Assert.True(x.IsDeleted));
        Assert.Equal(old.Length, uow.Items<ListeningInteraction>().Count(x => !x.IsDeleted));
        Assert.False(store.IsListeningReviewed(1, 1));
    }

    [Fact]
    public async Task Generate_artifacts_skips_listening_without_calling_ai_for_single_paragraph_or_manual_story()
    {
        var single = StoryReviewServiceTests.SeedContentReview();
        var manual = ListeningTestStory.SeedReviewStory();
        manual.Items<Story>().Single().Source = StorySource.Manual;

        foreach (var uow in new[] { single, manual })
        {
            var ai = ListeningTestStory.AiClient();
            var result = await Artifacts(uow, ai, new InMemoryReviewCompletionStore()).GenerateArtifactsAsync(1, 1, ListeningOnly);
            Assert.Equal(0, result.ListeningCount);
            ai.Verify(x => x.GenerateListeningInteractionAsync(Moq.It.IsAny<StoryPlatform.Contracts.AI.Requests.GenerateListeningInteractionRequest>(), Moq.It.IsAny<CancellationToken>()), Moq.Times.Never);
        }
    }

    [Fact]
    public async Task ConfirmPackage_WithDirectedNarrationMode_PersistsMetadataAndRejectsConflictingReplayOrInvalidMode()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        var (service, _, _) = Build(uow);

        await Assert.ThrowsAsync<BadRequestException>(() => service.ConfirmPackageAsync(1, 1,
            new() { VersionId = 1, OperationId = "confirm-invalid-mode-01", NarrationMode = "multi" }));

        var input = new ConfirmStoryPackageRequestDto
        {
            VersionId = 1,
            OperationId = "confirm-directed-mode-01",
            NarrationMode = "directed"
        };
        var result = await service.ConfirmPackageAsync(1, 1, input);
        Assert.Equal("Approved", result.Status);
        var job = Assert.Single(uow.Items<StoryGenerationJob>(), x => x.Operation == GenerationJobOperation.GenerateMediaPackage);
        Assert.Equal(
            StoryPlatform.Application.Features.MediaGeneration.Services.NarrationModeSelection.Directed,
            StoryPlatform.Application.Features.MediaGeneration.Services.NarrationModeSelection.Read(job));

        // Same OperationId with a different NarrationMode conflicts instead of replaying silently.
        var conflict = await Assert.ThrowsAsync<ConflictException>(() => service.ConfirmPackageAsync(1, 1,
            new() { VersionId = 1, OperationId = "confirm-directed-mode-01", NarrationMode = "standard" }));
        Assert.Equal("PACKAGE_OPERATION_KEY_CONFLICT", conflict.Message);
    }

    // ---- Chỉ tạo phần còn thiếu, mỗi request một loại ----

    private static GenerateArtifactsRequestDto MissingOnly => ListeningOnly with { MissingListeningOnly = true };

    private static async Task<StoryReviewServiceTests.FakeUnitOfWork> SeedAge6PackageAsync()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        uow.Items<Story>().Single().ListeningTargetAge = 6;
        await ListeningTestStory.SeedPackageAsync(uow);
        foreach (var item in uow.Items<ListeningInteraction>().Where(x => x.TargetAge != 6)) item.IsDeleted = true;
        return uow;
    }

    private static ListeningInteraction[] Active(StoryReviewServiceTests.FakeUnitOfWork uow) =>
        uow.Items<ListeningInteraction>().Where(x => !x.IsDeleted).ToArray();

    private static void VerifyAiCalls(Moq.Mock<StoryPlatform.Application.Abstractions.AI.IAIStoryGenerationClient> ai, int times) =>
        ai.Verify(x => x.GenerateListeningInteractionAsync(
            It.IsAny<StoryPlatform.Contracts.AI.Requests.GenerateListeningInteractionRequest>(), It.IsAny<CancellationToken>()), Times.Exactly(times));

    [Fact]
    public async Task GenerateMissing_OneTypeMissing_GeneratesOnlyThatType()
    {
        var uow = await SeedAge6PackageAsync();
        var missing = Active(uow).Last();
        foreach (var row in Active(uow).Where(x => x.Type == missing.Type)) row.IsDeleted = true;
        var kept = Active(uow);
        var ai = ListeningTestStory.AiClient();

        var result = await Artifacts(uow, ai, new InMemoryReviewCompletionStore()).GenerateArtifactsAsync(1, 1, MissingOnly);

        VerifyAiCalls(ai, 1);
        Assert.All(kept, x => Assert.False(x.IsDeleted));
        Assert.All(Active(uow).Except(kept), x => Assert.Equal(missing.Type, x.Type));
        Assert.Equal(Active(uow).Length - kept.Length, result.ListeningCount);
        Assert.True(result.ListeningCount > 0);
        Assert.Equal(0, result.ListeningRemaining);
    }

    [Fact]
    public async Task GenerateMissing_AllMissing_GeneratesOneTypePerCallUntilDone()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        uow.Items<Story>().Single().ListeningTargetAge = 6;
        var ai = ListeningTestStory.AiClient();
        var service = Artifacts(uow, ai, new InMemoryReviewCompletionStore());
        var planned = (await Build(uow).Service.GetListeningForReviewAsync(1, 1)).Plan.Count;
        Assert.True(planned > 1);

        for (var call = 1; call <= planned; call++)
        {
            var result = await service.GenerateArtifactsAsync(1, 1, MissingOnly);
            Assert.Equal(planned - call, result.ListeningRemaining);
            Assert.Equal(call, Active(uow).Select(x => x.Type).Distinct().Count());
        }

        VerifyAiCalls(ai, planned);
        Assert.Empty((await Build(uow).Service.GetListeningForReviewAsync(1, 1)).Issues);
    }

    [Fact]
    public async Task GenerateMissing_NothingMissing_CallsNoAiAndKeepsReviewMark()
    {
        var uow = await SeedAge6PackageAsync();
        var store = new InMemoryReviewCompletionStore();
        store.MarkListeningReviewed(1, 1, 1);
        var before = Active(uow);
        var ai = ListeningTestStory.AiClient();

        var result = await Artifacts(uow, ai, store).GenerateArtifactsAsync(1, 1, MissingOnly);

        VerifyAiCalls(ai, 0);
        Assert.Equal(0, result.ListeningCount);
        Assert.Equal(0, result.ListeningRemaining);
        Assert.Equal(before, Active(uow));
        Assert.True(store.IsListeningReviewed(1, 1));
    }

    [Fact]
    public async Task GenerateMissing_StaleType_IsRegeneratedAndClearsReviewMark()
    {
        var uow = await SeedAge6PackageAsync();
        var store = new InMemoryReviewCompletionStore();
        store.MarkListeningReviewed(1, 1, 1);
        var stale = Active(uow).First();
        stale.AnchorOffset += 1;
        var others = Active(uow).Where(x => x.Type != stale.Type).ToArray();
        var ai = ListeningTestStory.AiClient();

        var result = await Artifacts(uow, ai, store).GenerateArtifactsAsync(1, 1, MissingOnly);

        VerifyAiCalls(ai, 1);
        Assert.True(stale.IsDeleted);
        Assert.Contains(Active(uow), x => x.Type == stale.Type);
        Assert.All(others, x => Assert.False(x.IsDeleted));
        Assert.Equal(0, result.ListeningRemaining);
        Assert.False(store.IsListeningReviewed(1, 1));
    }

    [Fact]
    public async Task GenerateMissing_TypeOutsidePlan_IsRemovedWithoutAi()
    {
        var uow = await SeedAge6PackageAsync();
        var store = new InMemoryReviewCompletionStore();
        store.MarkListeningReviewed(1, 1, 1);
        var outside = new ListeningInteraction { Id = 950, StoryVersionId = 1, Type = ListeningInteractionType.LogicPuzzle, TargetAge = 6 };
        var planned = Active(uow);
        uow.Seed(outside);
        var ai = ListeningTestStory.AiClient();

        var result = await Artifacts(uow, ai, store).GenerateArtifactsAsync(1, 1, MissingOnly);

        VerifyAiCalls(ai, 0);
        Assert.True(outside.IsDeleted);
        Assert.Equal(planned, Active(uow));
        Assert.Equal(0, result.ListeningRemaining);
        Assert.False(store.IsListeningReviewed(1, 1));
    }

    [Fact]
    public async Task GenerateMissing_FailureKeepsEarlierTypesAndNextCallResumes()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        uow.Items<Story>().Single().ListeningTargetAge = 6;
        await Artifacts(uow, ListeningTestStory.AiClient(), new InMemoryReviewCompletionStore()).GenerateArtifactsAsync(1, 1, MissingOnly);
        var first = Active(uow);
        var broken = new Mock<StoryPlatform.Application.Abstractions.AI.IAIStoryGenerationClient>();
        broken.Setup(x => x.GenerateListeningInteractionAsync(
                It.IsAny<StoryPlatform.Contracts.AI.Requests.GenerateListeningInteractionRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("AI down"));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            Artifacts(uow, broken, new InMemoryReviewCompletionStore()).GenerateArtifactsAsync(1, 1, MissingOnly));
        Assert.Equal(first, Active(uow));

        var ai = ListeningTestStory.AiClient();
        await Artifacts(uow, ai, new InMemoryReviewCompletionStore()).GenerateArtifactsAsync(1, 1, MissingOnly);
        VerifyAiCalls(ai, 1);
        Assert.All(first, x => Assert.False(x.IsDeleted));
        Assert.Equal(2, Active(uow).Select(x => x.Type).Distinct().Count());
    }

    private static Mock<StoryPlatform.Application.Abstractions.AI.IAIStoryGenerationClient> AiFailing(string code, params string[] types)
    {
        var ai = ListeningTestStory.AiClient();
        ai.Setup(x => x.GenerateListeningInteractionAsync(
                It.Is<StoryPlatform.Contracts.AI.Requests.GenerateListeningInteractionRequest>(r => types.Contains(r.InteractionType)), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new StoryPlatform.Application.Abstractions.AI.AIServiceRequestException(code == "AI_OUTPUT_INVALID" ? 502 : 503, code, "fixture"));
        return ai;
    }

    private static GenerateArtifactsRequestDto Skipping(int age, params string[] types) =>
        MissingOnly with { SkipListening = types.Select(x => new ListeningTypeRefDto { Type = x, TargetAge = age }).ToArray() };

    private static async Task<(StoryReviewServiceTests.FakeUnitOfWork Uow, string[] Planned)> SeedEmptyAge6Async()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        uow.Items<Story>().Single().ListeningTargetAge = 6;
        var planned = (await Build(uow).Service.GetListeningForReviewAsync(1, 1)).Plan.Select(x => x.Type.ToString()).ToArray();
        Assert.True(planned.Length > 2);
        return (uow, planned);
    }

    [Fact]
    public async Task GenerateMissing_WithSkipList_ReportsTheFailedTypeAndKeepsGoing()
    {
        var (uow, planned) = await SeedEmptyAge6Async();
        var service = Artifacts(uow, AiFailing("AI_OUTPUT_INVALID", planned[0]), new InMemoryReviewCompletionStore());

        var failed = await service.GenerateArtifactsAsync(1, 1, Skipping(6));
        Assert.True(failed.Success);
        Assert.Equal(0, failed.ListeningCount);
        Assert.Equal((planned[0], 6), (failed.ListeningFailed!.Type, failed.ListeningFailed.TargetAge));
        Assert.StartsWith("AI chưa tạo được tương tác “", failed.ListeningFailed.Message);
        Assert.Equal(planned.Length - 1, failed.ListeningRemaining);
        Assert.Empty(Active(uow));

        var next = await service.GenerateArtifactsAsync(1, 1, Skipping(6, planned[0]));
        Assert.Null(next.ListeningFailed);
        Assert.Equal(planned.Length - 2, next.ListeningRemaining);
        Assert.Equal([planned[1]], Active(uow).Select(x => x.Type.ToString()).Distinct());
    }

    [Fact]
    public async Task GenerateMissing_WithoutSkipList_StillThrowsConflict()
    {
        var (uow, planned) = await SeedEmptyAge6Async();
        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            Artifacts(uow, AiFailing("AI_OUTPUT_INVALID", planned[0]), new InMemoryReviewCompletionStore()).GenerateArtifactsAsync(1, 1, MissingOnly));
        Assert.EndsWith("_VALIDATION_FAILED", error.Message);
    }

    [Fact]
    public async Task GenerateMissing_AllMissingTypesSkipped_CallsNoAi()
    {
        var (uow, planned) = await SeedEmptyAge6Async();
        var ai = ListeningTestStory.AiClient();
        var result = await Artifacts(uow, ai, new InMemoryReviewCompletionStore()).GenerateArtifactsAsync(1, 1, Skipping(6, planned));
        VerifyAiCalls(ai, 0);
        Assert.Equal((0, 0), (result.ListeningCount, result.ListeningRemaining));
        Assert.Null(result.ListeningFailed);
    }

    [Fact]
    public async Task GenerateMissing_FailedStaleType_KeepsTheOldInteraction()
    {
        var uow = await SeedAge6PackageAsync();
        var stale = Active(uow).First();
        stale.AnchorOffset += 1;
        var before = Active(uow);
        var result = await Artifacts(uow, AiFailing("AI_OUTPUT_INVALID", stale.Type.ToString()), new InMemoryReviewCompletionStore())
            .GenerateArtifactsAsync(1, 1, Skipping(6));
        Assert.Equal(stale.Type.ToString(), result.ListeningFailed!.Type);
        Assert.Equal(0, result.ListeningRemaining);
        Assert.Equal(before, Active(uow));
    }

    [Fact]
    public async Task GenerateMissing_SkipMatchesTypeAndAge()
    {
        var (uow, planned) = await SeedEmptyAge6Async();
        await Artifacts(uow, ListeningTestStory.AiClient(), new InMemoryReviewCompletionStore())
            .GenerateArtifactsAsync(1, 1, Skipping(7, planned[0]));
        Assert.Equal([planned[0]], Active(uow).Select(x => x.Type.ToString()).Distinct());
    }

    [Fact]
    public async Task GenerateMissing_ProviderErrorWithSkipList_IsNotReportedAsFailedType()
    {
        var (uow, planned) = await SeedEmptyAge6Async();
        await Assert.ThrowsAsync<StoryPlatform.Application.Abstractions.AI.AIServiceRequestException>(() =>
            Artifacts(uow, AiFailing("AI_PROVIDER_ERROR", planned[0]), new InMemoryReviewCompletionStore()).GenerateArtifactsAsync(1, 1, Skipping(6)));
    }

    [Fact]
    public async Task GenerateMissing_SkippedTypeStillMissing_DoesNotRetireUntaggedRows()
    {
        var (uow, story, legacy) = SeedReturnedCreatorRevision();
        var service = Artifacts(uow, ListeningTestStory.AiClient(), new InMemoryReviewCompletionStore());
        // Loại đầu tiên luôn bị bỏ qua, nên bộ tương tác không bao giờ đủ.
        var first = (await Artifacts(uow, AiFailing("AI_OUTPUT_INVALID", Enum.GetNames<ListeningInteractionType>()), new InMemoryReviewCompletionStore())
            .GenerateArtifactsAsync(story.AuthorUserId, story.Id, Skipping(6))).ListeningFailed!.Type;
        ArtifactGenerationResultDto result;
        do { result = await service.GenerateArtifactsAsync(story.AuthorUserId, story.Id, Skipping(6, first)); } while (result.ListeningRemaining > 0);
        Assert.Equal(4, Active(uow).Count(x => x.StoryVersionId == legacy.StoryVersionId && x != legacy));
        Assert.False(legacy.IsDeleted);
    }

    [Theory]
    [InlineData("Unknown", 1)]
    [InlineData("3", 1)]
    [InlineData("", 1)]
    [InlineData("Checkpoint", 51)]
    public async Task GenerateMissing_InvalidSkipList_IsRejected(string type, int count)
    {
        var (uow, _) = await SeedEmptyAge6Async();
        var ai = ListeningTestStory.AiClient();
        await Assert.ThrowsAsync<BadRequestException>(() => Artifacts(uow, ai, new InMemoryReviewCompletionStore())
            .GenerateArtifactsAsync(1, 1, Skipping(6, Enumerable.Repeat(type, count).ToArray())));
        VerifyAiCalls(ai, 0);
    }

    [Fact]
    public async Task GenerateMissing_InvalidTargetAge_IsRejected()
    {
        var uow = await SeedAge6PackageAsync();
        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            Artifacts(uow, ListeningTestStory.AiClient(), new InMemoryReviewCompletionStore())
                .GenerateArtifactsAsync(1, 1, MissingOnly with { TargetAge = 10 }));
        Assert.Equal("LISTENING_TARGET_AGE_INVALID", error.Message);
    }

    [Fact]
    public async Task GenerateMissing_CreatorRevision_RetiresUntaggedRowsOnlyWhenComplete()
    {
        var (uow, story, legacy) = SeedReturnedCreatorRevision();
        var service = Artifacts(uow, ListeningTestStory.AiClient(), new InMemoryReviewCompletionStore());

        int? remaining;
        do
        {
            Assert.False(legacy.IsDeleted);
            remaining = (await service.GenerateArtifactsAsync(story.AuthorUserId, story.Id, MissingOnly)).ListeningRemaining;
        } while (remaining > 0);

        Assert.Equal(0, remaining);
        Assert.True(legacy.IsDeleted);
        Assert.Equal(5, Active(uow).Count(x => x.StoryVersionId == legacy.StoryVersionId));
    }

    [Fact]
    public async Task GenerateMissing_StoryWithoutListening_ReportsNothingRemaining()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        uow.Items<Story>().Single().Source = StorySource.Manual;
        var result = await Artifacts(uow, ListeningTestStory.AiClient(), new InMemoryReviewCompletionStore())
            .GenerateArtifactsAsync(1, 1, MissingOnly);
        Assert.Equal(0, result.ListeningRemaining);
    }

    [Fact]
    public async Task GenerateAll_DoesNotReportRemaining()
    {
        var uow = await SeedAge6PackageAsync();
        var result = await Artifacts(uow, ListeningTestStory.AiClient(), new InMemoryReviewCompletionStore())
            .GenerateArtifactsAsync(1, 1, ListeningOnly);
        Assert.Null(result.ListeningRemaining);
    }

    private static (StoryReviewServiceTests.FakeUnitOfWork Uow, Story Story, ListeningInteraction Legacy) SeedReturnedCreatorRevision()
    {
        var uow = ListeningTestStory.SeedReviewStory();
        var story = uow.Items<Story>().Single();
        story.Scope = StoryScope.Creator;
        story.ChildProfileId = null;
        story.ListeningTargetAge = 6;
        story.ModerationOutcome = StoryModerationOutcome.RequestEditAndResubmit;
        story.ModerationTargetVersionId = 2;
        uow.Items<UserAccount>().Single(x => x.Id == story.AuthorUserId).Role = UserRole.ContentCreator;
        var request = uow.Items<StoryGenerationRequest>().Single();
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var snapshot = JsonSerializer.Deserialize<StoryPlatform.Application.Features.AIStoryInput.Models.AIStoryInputContextSnapshot>(
            request.ContextSnapshotJson, json)!;
        request.ContextSnapshotJson = JsonSerializer.Serialize(snapshot with
        {
            AudienceScope = "Creator", CreatorUserId = story.AuthorUserId, ChildProfileId = null, RequiredApprovalMode = "always_manual"
        }, json);
        var revision = uow.Items<StoryVersion>().Single();
        revision.BaseVersionId = 2;
        revision.EditType = VersionEditType.HumanEdited;
        var legacy = new ListeningInteraction { Id = 900, StoryVersionId = revision.Id, Type = ListeningInteractionType.Checkpoint };
        uow.Seed(legacy);
        return (uow, story, legacy);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Quiz_hints_are_marked_approved_only_when_an_adult_approves(bool auto, bool approved)
    {
        var uow = ListeningTestStory.SeedReviewStory();
        await ListeningTestStory.SeedPackageAsync(uow);
        uow.Seed(new SafetyPolicy
        {
            Id = 1, ChildProfileId = 1, ParentalGateEnabled = false,
            RequiredApprovalMode = ApprovalMode.AutoPublishOnThreshold, SafetyScoreThreshold = 80m
        });
        var quiz = uow.Items<QuizItem>().OrderBy(x => x.Id).ToList();
        quiz[0].Hint = "Bé nhớ lại đoạn đầu nhé.";
        quiz[1].Hint = null;
        var (service, _, _) = Build(uow);
        await service.CompleteListeningReviewAsync(1, 1);

        if (auto) Assert.NotNull(await service.EvaluateAndApplyAutoPublishAsync(1));
        else await service.ApproveAsync(1, 1);

        Assert.Equal(StoryStatus.Approved, uow.Items<Story>().Single().Status);
        Assert.Equal(approved, uow.Items<QuizItem>().Single(x => x.Id == quiz[0].Id).HintApproved);
        Assert.False(uow.Items<QuizItem>().Single(x => x.Id == quiz[1].Id).HintApproved);
    }
}
