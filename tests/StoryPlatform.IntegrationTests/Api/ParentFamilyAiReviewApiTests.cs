using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

/// <summary>Bước duyệt bản chung của truyện AI cho nhóm bé: nhả lượt đang làm, huỷ, sửa bản chung và danh sách "Truyện của tôi".</summary>
public sealed class ParentFamilyAiReviewApiTests(ParentPackagesApiFactory factory) : IClassFixture<ParentPackagesApiFactory>
{
    private const string Content = "Tom has a red ball. He can run and play. He sees a small dog.\n\nTom gives the dog a drink. The dog is glad. Tom waves and goes home.";

    [Fact]
    public async Task Ai_slot_is_held_while_a_package_waits_and_released_once_every_package_is_confirmed()
    {
        var story = await SeedAsync();
        var packages = await story.CreatePackagesAsync();

        await story.ConfirmAsync(packages[0]);
        Assert.Equal(AiActivityMode.FullCreation, (await story.LoadAsync()).AiActivityMode);

        await story.ConfirmAsync(packages[1]);
        Assert.Equal(AiActivityMode.None, (await story.LoadAsync()).AiActivityMode);
    }

    [Fact]
    public async Task Parent_can_cancel_at_review_and_the_packages_stop_working()
    {
        var story = await SeedAsync();
        await story.CreatePackagesAsync(process: false);

        await story.PostAsync(story.Review + "/reject", new { reason = "Làm lại" }, HttpStatusCode.OK);

        var saved = await story.LoadAsync();
        Assert.Equal((StoryStatus.Rejected, AiActivityMode.None), (saved.Status, saved.AiActivityMode));
        Assert.All(await factory.WithDbAsync(db => db.Set<ParentStoryPackage>().Where(x => x.StoryId == story.Id).ToListAsync()),
            package => Assert.Equal("Stale", package.Status));
        Assert.All(await factory.WithDbAsync(db => db.StoryGenerationJobs.Where(x => x.StoryId == story.Id).ToListAsync()),
            job => Assert.Equal(GenerationJobStatus.Cancelled, job.Status));
        await story.PostAsync(story.Parent + "/packages", story.PackageRequest("after-cancel"), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Cancel_is_refused_while_a_child_still_holds_the_story_and_for_other_accounts()
    {
        var story = await SeedAsync();
        var stranger = await factory.ClientForNewUserAsync(UserRole.User);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsJsonAsync(story.Review + "/reject", new { reason = "x" })).StatusCode);
        var grants = await story.DeliverAsync();

        var refused = await story.PostAsync(story.Review + "/reject", new { reason = "x" }, HttpStatusCode.Conflict);
        Assert.Equal("FAMILY_STORY_DELIVERED", refused.GetProperty("errors")[0].GetString());
        Assert.Contains("Thu hồi", refused.GetProperty("message").GetString());
        Assert.Equal(StoryStatus.ContentReview, (await story.LoadAsync()).Status);

        foreach (var grant in grants.EnumerateArray()) await story.RevokeAsync(grant.GetProperty("confirmationId").GetInt32());
        await story.PostAsync(story.Review + "/reject", new { reason = "x" }, HttpStatusCode.OK);
    }

    [Fact]
    public async Task Parent_reads_the_credit_note_shown_before_cancelling()
    {
        var story = await SeedAsync();
        var stranger = await factory.ClientForNewUserAsync(UserRole.User);

        await story.GetAsync($"/api/v1/stories/{story.Id}/ai-budget");
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/stories/{story.Id}/ai-budget")).StatusCode);
    }

    [Fact]
    public async Task Parent_edits_an_unsuitable_shared_text_until_every_child_passes()
    {
        var tooLong = string.Join("\n\n", Enumerable.Repeat(Content, 20));
        var story = await SeedAsync(tooLong);
        Assert.Contains("STORY_TOO_LONG", (await story.WorkspaceAsync()).GetProperty("suitability").GetRawText());
        var draft = await story.GetAsync(story.Review + "/story");

        await story.PutStoryAsync(draft, Content, HttpStatusCode.OK);

        var workspace = await story.WorkspaceAsync();
        Assert.NotEqual(draft.GetProperty("versionId").GetInt32(), workspace.GetProperty("storyVersionId").GetInt32());
        Assert.Equal(Content, workspace.GetProperty("content").GetString());
        Assert.All(workspace.GetProperty("suitability").EnumerateArray(), item => Assert.Empty(item.GetProperty("issues").EnumerateArray()));
        await story.FinalizeAsync();
    }

    [Theory]
    [InlineData(ChildProfileStatus.Suspended)]
    [InlineData(ChildProfileStatus.Archived)]
    [InlineData(ChildProfileStatus.Deleted)]
    public async Task An_inactive_child_does_not_block_the_remaining_children(ChildProfileStatus status)
    {
        var story = await SeedAsync();
        await story.SetStatusAsync(status, story.Children[1]);

        var suitability = (await story.WorkspaceAsync()).GetProperty("suitability").EnumerateArray().ToArray();
        Assert.Empty(suitability[0].GetProperty("issues").EnumerateArray());
        Assert.Equal("CHILD_NOT_ACTIVE", Assert.Single(suitability[1].GetProperty("issues").EnumerateArray()).GetString());

        await story.FinalizeAsync();
        await story.PostAsync(story.Parent + "/packages", story.PackageRequest("inactive", story.Children[1]),
            status == ChildProfileStatus.Deleted ? HttpStatusCode.Forbidden : HttpStatusCode.Conflict);
        await story.PostAsync(story.Parent + "/packages", story.PackageRequest("remaining", story.Children[0]), HttpStatusCode.Accepted);
        // Chạy luôn lượt kiểm tra để không để lại việc chờ cho các test dùng chung hàng đợi.
        using var scope = factory.Services.CreateScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<ParentStoryPackageProcessor>().ProcessNextAsync(default));
    }

    [Fact]
    public async Task Finalizing_still_needs_an_active_child_and_a_text_that_suits_the_remaining_children()
    {
        var nobodyLeft = await SeedAsync();
        await nobodyLeft.SetStatusAsync(ChildProfileStatus.Suspended, nobodyLeft.Children);
        await nobodyLeft.PostAsync(nobodyLeft.Parent + "/content/finalize", await nobodyLeft.CommandAsync("nobody-left"), HttpStatusCode.Conflict);

        var tooLong = await SeedAsync(string.Join("\n\n", Enumerable.Repeat(Content, 20)));
        await tooLong.SetStatusAsync(ChildProfileStatus.Suspended, tooLong.Children[1]);
        await tooLong.PostAsync(tooLong.Parent + "/content/finalize", await tooLong.CommandAsync("too-long"), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Shared_text_is_locked_after_finalizing_until_the_parent_reopens_it()
    {
        var story = await SeedAsync();
        await story.CreatePackagesAsync();
        var draft = await story.GetAsync(story.Review + "/story");

        var locked = await story.PutStoryAsync(draft, Content + " The end.", HttpStatusCode.Conflict);
        Assert.Contains("Mở lại", locked.GetProperty("message").GetString());
        await story.PostAsync(story.Parent + "/content/reopen", await story.CommandAsync("reopen"), HttpStatusCode.OK);
        await story.PutStoryAsync(draft, Content + " The end.", HttpStatusCode.OK);

        Assert.False((await story.WorkspaceAsync()).GetProperty("isFinalized").GetBoolean());
    }

    [Fact]
    public async Task Reopening_while_packages_still_wait_cancels_their_jobs()
    {
        var story = await SeedAsync();
        await story.CreatePackagesAsync(process: false);

        await story.PostAsync(story.Parent + "/content/reopen", await story.CommandAsync("reopen"), HttpStatusCode.OK);

        Assert.All(await factory.WithDbAsync(db => db.StoryGenerationJobs.Where(x => x.StoryId == story.Id).ToListAsync()),
            job => Assert.Equal(GenerationJobStatus.Cancelled, job.Status));
    }

    [Fact]
    public async Task Other_accounts_cannot_read_or_edit_and_the_single_child_steps_stay_closed()
    {
        var story = await SeedAsync();
        var stranger = await factory.ClientForNewUserAsync(UserRole.User);
        var draft = await story.GetAsync(story.Review + "/story");
        var edit = new { versionId = draft.GetProperty("versionId").GetInt32(), title = "X", content = Content, lesson = "X" };

        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(story.Review + "/story")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PutAsJsonAsync(story.Review + "/story", edit)).StatusCode);
        await story.PostAsync(story.Review + "/approve", new { }, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task My_stories_lists_the_children_and_counts_a_delivered_story_as_done()
    {
        var story = await SeedAsync();
        var waiting = await story.CardAsync();
        Assert.Equal(story.Children, waiting.GetProperty("familyChildProfileIds").EnumerateArray().Select(x => x.GetInt32()));
        Assert.Equal(0, waiting.GetProperty("deliveredChildCount").GetInt32());
        Assert.Equal([(false, 1)], await story.SummaryAsync());

        var grants = await story.DeliverAsync();
        Assert.Equal(2, (await story.CardAsync()).GetProperty("deliveredChildCount").GetInt32());
        Assert.Equal([(true, 1)], await story.SummaryAsync());

        await story.RevokeAsync(grants[0].GetProperty("confirmationId").GetInt32());
        Assert.Equal(1, (await story.CardAsync()).GetProperty("deliveredChildCount").GetInt32());
        await story.RevokeAsync(grants[1].GetProperty("confirmationId").GetInt32());
        Assert.Equal(0, (await story.CardAsync()).GetProperty("deliveredChildCount").GetInt32());
        Assert.Equal([(false, 1)], await story.SummaryAsync());
    }

    [Fact]
    public async Task Story_endpoint_returns_family_fields_and_blocks_direct_edit_delete_while_history_is_readable()
    {
        var story = await SeedAsync();
        var stranger = await factory.ClientForNewUserAsync(UserRole.User);

        // GET /Story/{id} trả đủ familyChildProfileIds và deliveredChildCount giống danh sách.
        var detailBefore = await story.GetAsync($"/api/v1/Story/{story.Id}");
        Assert.Equal(story.Children, detailBefore.GetProperty("familyChildProfileIds").EnumerateArray().Select(x => x.GetInt32()));
        Assert.Equal(0, detailBefore.GetProperty("deliveredChildCount").GetInt32());

        // Chặn sửa/xoá trực tiếp qua StoryController để không lệch SourceFingerprint của gói.
        await story.SendStatusAsync(HttpMethod.Put, $"/api/v1/Story/{story.Id}", new { title = "Tên sửa trực tiếp" }, HttpStatusCode.NotFound);
        await story.SendStatusAsync(HttpMethod.Delete, $"/api/v1/Story/{story.Id}", null, HttpStatusCode.NotFound);

        // Lịch sử phiên bản xem và so sánh được cho chủ sở hữu, trả 404 cho người khác.
        var draft = await story.GetAsync(story.Review + "/story");
        await story.PutStoryAsync(draft, Content + " Tom smiles.", HttpStatusCode.OK);
        var history = await story.GetAsync(story.Parent + "/history");
        var versionIds = history.EnumerateArray().Select(x => x.GetProperty("id").GetInt32()).ToArray();
        Assert.Equal(2, versionIds.Length);
        await story.GetAsync(story.Parent + $"/history/compare?from={versionIds[1]}&to={versionIds[0]}");
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(story.Parent + "/history")).StatusCode);

        // Giao cho các bé: GET /Story/{id} cập nhật đúng deliveredChildCount.
        await story.DeliverAsync();
        var detailAfter = await story.GetAsync($"/api/v1/Story/{story.Id}");
        Assert.Equal(2, detailAfter.GetProperty("deliveredChildCount").GetInt32());
    }

    [Fact]
    public async Task Apply_proposal_endpoint_supports_family_ai_story_and_creates_new_version()
    {
        var story = await SeedAsync();
        var draft = await story.GetAsync(story.Review + "/story");
        var versionId = draft.GetProperty("versionId").GetInt32();
        var ownerId = (await story.LoadAsync()).AuthorUserId;
        string proposalId;
        using (var scope = factory.Services.CreateScope())
        {
            var cache = scope.ServiceProvider.GetRequiredService<StoryPlatform.Application.Features.StoryReview.Services.IProposalCache>();
            proposalId = await cache.CreateAsync(new StoryPlatform.Application.Features.StoryReview.DTOs.AIProposalDto
            {
                StoryId = story.Id,
                StoryVersionId = versionId,
                RequestedByUserId = ownerId,
                ArtifactType = "story",
                OperationType = "partial_edit",
                OriginalContent = JsonSerializer.SerializeToElement(new { start = 0, endExclusive = 20, selectedText = Content[..20] }),
                SuggestedContent = JsonSerializer.SerializeToElement(new { content = "Tom has a blue ball." }),
                Status = "pending",
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddHours(1)
            });
        }

        await story.PostAsync(story.Review + $"/proposals/{proposalId}/apply", new { }, HttpStatusCode.OK);

        var workspace = await story.WorkspaceAsync();
        Assert.NotEqual(versionId, workspace.GetProperty("storyVersionId").GetInt32());
        Assert.StartsWith("Tom has a blue ball.", workspace.GetProperty("content").GetString());
    }

    [Fact]
    public async Task Revoke_package_grant_succeeds_even_after_child_profile_is_archived_or_deleted()
    {
        var story = await SeedAsync();
        var grants = await story.DeliverAsync();
        var grantList = grants.EnumerateArray().ToArray();

        // Đưa bé thứ nhất sang Archived và bé thứ hai sang Deleted (xoá hồ sơ).
        await factory.WithDbAsync(async db =>
        {
            var c1 = await db.ChildProfiles.SingleAsync(c => c.Id == story.Children[0]);
            var c2 = await db.ChildProfiles.SingleAsync(c => c.Id == story.Children[1]);
            c1.Status = ChildProfileStatus.Archived;
            c2.Status = ChildProfileStatus.Deleted;
            await db.SaveChangesAsync();
            return true;
        });

        // Chủ sở hữu vẫn thu hồi được cả hai quyền đọc và sau đó mở lại bản truyện mà không bị deadlock.
        await story.RevokeAsync(grantList[0].GetProperty("confirmationId").GetInt32());
        await story.RevokeAsync(grantList[1].GetProperty("confirmationId").GetInt32());
        Assert.Empty((await story.WorkspaceAsync()).GetProperty("grants").EnumerateArray());
        await story.PostAsync(story.Parent + "/content/reopen", await story.CommandAsync("reopen-after-revoke"), HttpStatusCode.OK);
    }

    [Fact]
    public async Task Apply_proposal_reloads_story_inside_lock_when_revision_token_changes_concurrently()
    {
        var story = await SeedAsync();
        var draft = await story.GetAsync(story.Review + "/story");
        var versionId = draft.GetProperty("versionId").GetInt32();
        var ownerId = (await story.LoadAsync()).AuthorUserId;

        using var scope = factory.Services.CreateScope();
        var cache = scope.ServiceProvider.GetRequiredService<StoryPlatform.Application.Features.StoryReview.Services.IProposalCache>();
        var uow = scope.ServiceProvider.GetRequiredService<StoryPlatform.Application.Abstractions.Persistence.IUnitOfWork>();
        var proposalId = await cache.CreateAsync(new StoryPlatform.Application.Features.StoryReview.DTOs.AIProposalDto
        {
            StoryId = story.Id,
            StoryVersionId = versionId,
            RequestedByUserId = ownerId,
            ArtifactType = "story",
            OperationType = "partial_edit",
            OriginalContent = JsonSerializer.SerializeToElement(new { start = 0, endExclusive = 20, selectedText = Content[..20] }),
            SuggestedContent = JsonSerializer.SerializeToElement(new { content = "Tom has a green ball" }),
            Status = "pending",
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddHours(1)
        });

        // Mô phỏng một request khác xoay AuthoringRevisionToken trong DB đúng lúc AI đang chấm an toàn trước khi vào khoá ghi.
        var concurrentToken = "concurrent-token-" + Guid.NewGuid().ToString("N");
        var reviewStub = new ConcurrentSafetyReviewStub(async () =>
        {
            await factory.WithDbAsync(async db =>
            {
                var row = await db.Stories.SingleAsync(x => x.Id == story.Id);
                row.AuthoringRevisionToken = concurrentToken;
                await db.SaveChangesAsync();
                return true;
            });
            return 95m;
        });

        var proposalService = new StoryPlatform.Application.Features.StoryReview.Services.ProposalService(cache, uow, reviewStub);
        var applied = await proposalService.ApplyProposalAsync(ownerId, story.Id, proposalId);

        Assert.True(applied.Success);
        var updated = await story.LoadAsync();
        Assert.NotEqual(concurrentToken, updated.AuthoringRevisionToken);
        Assert.StartsWith("Tom has a green ball", updated.Content);
    }

    private sealed class ConcurrentSafetyReviewStub(Func<Task<decimal?>> evaluate)
        : StoryPlatform.Application.Features.StoryReview.Interfaces.IStoryReviewService
    {
        public Task<decimal?> EvaluateParentSafetyAsync(int storyId, StoryPlatform.Application.Features.StoryReview.DTOs.UpdateStoryRequestDto input, CancellationToken cancellationToken = default) => evaluate();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.ReviewPackageDto> GetReviewPackageAsync(int userId, int storyId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.StoryReviewDto> GetStoryForReviewAsync(int userId, int storyId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.StoryReviewDto> UpdateStoryAsync(int userId, int storyId, StoryPlatform.Application.Features.StoryReview.DTOs.UpdateStoryRequestDto input, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.CreateProposalResponseDto> CreateProposalAsync(int userId, int storyId, StoryPlatform.Application.Features.StoryReview.DTOs.PartialEditRequestDto input, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.VocabularyReviewDto> GetVocabularyForReviewAsync(int userId, int storyId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.VocabularySuggestionsDto> GetVocabularySuggestionsAsync(int userId, int storyId, string? term, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.VocabularyReviewDto> UpdateVocabularyAsync(int userId, int storyId, StoryPlatform.Application.Features.StoryReview.DTOs.UpdateVocabularyRequestDto input, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.CreateProposalResponseDto> CreateVocabularyProposalAsync(int userId, int storyId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.QuizReviewDto> GetQuizForReviewAsync(int userId, int storyId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.CommunityLearningPreviewDto> GetPublishedLearningPreviewAsync(int storyId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.QuizReviewDto> UpdateQuizAsync(int userId, int storyId, StoryPlatform.Application.Features.StoryReview.DTOs.UpdateQuizRequestDto input, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.CreateProposalResponseDto> CreateQuizProposalAsync(int userId, int storyId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.ListeningReviewDto> GetListeningForReviewAsync(int userId, int storyId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.ListeningReviewDto> UpdateListeningInteractionAsync(int userId, int storyId, int interactionId, StoryPlatform.Application.Features.StoryReview.DTOs.UpdateListeningInteractionRequestDto input, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.ListeningReviewDto> SkipListeningTypeAsync(int userId, int storyId, StoryPlatform.Domain.Enums.ListeningInteractionType type, StoryPlatform.Application.Features.StoryReview.DTOs.ListeningSkipRequestDto input, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.ListeningReviewDto> RestoreListeningTypeAsync(int userId, int storyId, StoryPlatform.Domain.Enums.ListeningInteractionType type, StoryPlatform.Application.Features.StoryReview.DTOs.ListeningSkipRequestDto input, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> CompleteListeningReviewAsync(int userId, int storyId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.CreateProposalResponseDto> CreateListeningProposalAsync(int userId, int storyId, ListeningInteractionType type, CancellationToken cancellationToken = default, int? targetAge = null) => throw new NotImplementedException();
        public Task ApplyListeningProposalAsync(int userId, StoryPlatform.Application.Features.StoryReview.DTOs.AIProposalDto proposal, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> CompleteStoryReviewAsync(int userId, int storyId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> CompleteVocabularyReviewAsync(int userId, int storyId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> CompleteQuizReviewAsync(int userId, int storyId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.ValidationResultDto> ValidateAsync(int userId, int storyId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.ConfirmStoryPackageResponseDto> ConfirmPackageAsync(int userId, int storyId, StoryPlatform.Application.Features.StoryReview.DTOs.ConfirmStoryPackageRequestDto input, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.ConfirmCreatorContentResponseDto> ConfirmCreatorContentAsync(int userId, int storyId, StoryPlatform.Application.Features.StoryReview.DTOs.ConfirmCreatorContentRequestDto input, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.ApproveResponseDto> ApproveAsync(int userId, int storyId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.ApproveResponseDto?> EvaluateAndApplyAutoPublishAsync(int storyId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.ApproveResponseDto?> EvaluateAndApplyAutoPublishForUserAsync(int userId, int storyId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<StoryPlatform.Application.Features.StoryReview.DTOs.RejectStoryResponseDto> RejectAsync(int userId, int storyId, StoryPlatform.Application.Features.StoryReview.DTOs.RejectStoryRequestDto input, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    private async Task<FamilyStory> SeedAsync(string content = Content)
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var admin = await factory.AddUserAsync(UserRole.Administrator);
        var children = await ParentFamilyAiStoryApiTests.SeedAudienceAsync(factory, parent.Id, admin.Id);
        var id = await factory.WithDbAsync(async db =>
        {
            var story = new Story
            {
                AuthorUserId = parent.Id, Scope = StoryScope.Parent, Source = StorySource.Ai, Status = StoryStatus.ContentReview,
                FamilyAudienceChildIdsJson = JsonSerializer.Serialize(children), Language = "en", AgeBand = "6-8", ReadingLevel = 1,
                OutputMode = StoryOutputMode.ReadingMediaOnly, Title = "Tom helps the dog", Content = content,
                AiActivityMode = AiActivityMode.FullCreation, AiActivityStartedAt = DateTime.UtcNow
            };
            db.Stories.Add(story);
            await db.SaveChangesAsync();
            db.StoryVersions.Add(new StoryVersion
            {
                StoryId = story.Id, VersionNo = 1, IsCurrent = true, Title = story.Title, Content = content, Lesson = "Share what you have",
                LessonMessage = "Tom shared his water.", SafetyScore = 100, OutlineApprovedAt = DateTime.UtcNow, OutlineApprovedByUserId = parent.Id
            });
            return story.Id;
        });
        return new(factory, factory.ClientFor(parent), id, children);
    }

    private sealed class FamilyStory(ParentPackagesApiFactory factory, HttpClient client, int id, int[] children)
    {
        public int Id => id;
        public int[] Children => children;
        public string Review => $"/api/v1/stories/{id}/review";
        public string Parent => $"/api/v1/parent/stories/{id}";
        private string _token = string.Empty;
        private int _version;

        public Task<Story> LoadAsync() => factory.WithDbAsync(db => db.Stories.AsNoTracking().SingleAsync(x => x.Id == id));
        public Task SetStatusAsync(ChildProfileStatus status, params int[] ids) => factory.WithDbAsync(async db =>
        {
            foreach (var childId in ids) (await db.ChildProfiles.SingleAsync(x => x.Id == childId)).Status = status;
            await db.SaveChangesAsync();
            return true;
        });
        public Task<JsonElement> WorkspaceAsync() => GetAsync(Parent + "/family-ai");

        public async Task<object> CommandAsync(string operationId)
        {
            var workspace = await WorkspaceAsync();
            _token = workspace.GetProperty("revisionToken").GetString()!;
            _version = workspace.GetProperty("storyVersionId").GetInt32();
            return new { operationId, revisionToken = _token, baseVersionId = _version };
        }

        public object PackageRequest(string operationId, params int[] only) => new { operationId, revisionToken = _token, baseVersionId = _version,
            recipients = (only.Length > 0 ? only : children).Select(childProfileId => new { childProfileId, components = new { } }) };

        public async Task FinalizeAsync() =>
            await PostAsync(Parent + "/content/finalize", await CommandAsync("finalize-" + Guid.NewGuid().ToString("N")), HttpStatusCode.OK);

        public async Task<int[]> CreatePackagesAsync(bool process = true)
        {
            await FinalizeAsync();
            var created = await PostAsync(Parent + "/packages", PackageRequest("packages"), HttpStatusCode.Accepted);
            for (var i = 0; process && i < children.Length; i++)
            {
                using var scope = factory.Services.CreateScope();
                Assert.True(await scope.ServiceProvider.GetRequiredService<ParentStoryPackageProcessor>().ProcessNextAsync(default));
            }
            return created.GetProperty("data").EnumerateArray().Select(x => x.GetProperty("packageId").GetInt32()).ToArray();
        }

        public async Task<object> ConfirmAsync(int packageId)
        {
            var current = await GetAsync(Parent + $"/packages/{packageId}");
            var confirmed = await PostAsync(Parent + $"/packages/{packageId}/confirm",
                new { operationId = $"confirm-{packageId}", packageToken = current.GetProperty("packageToken").GetString() }, HttpStatusCode.OK);
            return new { packageId, packageToken = confirmed.GetProperty("data").GetProperty("packageToken").GetString() };
        }

        public async Task<JsonElement> DeliverAsync()
        {
            var targets = new List<object>();
            foreach (var packageId in await CreatePackagesAsync()) targets.Add(await ConfirmAsync(packageId));
            return (await PostAsync(Parent + "/family-confirmations/batch", new { operationId = "deliver", packages = targets }, HttpStatusCode.Created))
                .GetProperty("data");
        }

        public Task RevokeAsync(int confirmationId) => PostAsync(Parent + "/package-grants/revoke",
            new { operationId = $"revoke-{confirmationId}", revisionToken = _token, baseVersionId = _version, confirmationId }, HttpStatusCode.OK);

        public async Task<JsonElement> CardAsync() =>
            Assert.Single((await GetAsync("/api/v1/Story?pageIndex=1&pageSize=10")).GetProperty("items").EnumerateArray());

        public async Task<(bool Delivered, int Count)[]> SummaryAsync() =>
            (await GetAsync("/api/v1/Story/summary")).GetProperty("groups").EnumerateArray()
                .Select(x => (x.GetProperty("delivered").GetBoolean(), x.GetProperty("count").GetInt32())).ToArray();

        public Task<JsonElement> PutStoryAsync(JsonElement draft, string content, HttpStatusCode expected) =>
            SendAsync(HttpMethod.Put, Review + "/story", new { versionId = draft.GetProperty("versionId").GetInt32(),
                title = draft.GetProperty("title").GetString(), content, lesson = draft.GetProperty("lesson").GetString() }, expected);

        public async Task<JsonElement> GetAsync(string path) => (await SendAsync(HttpMethod.Get, path, null, HttpStatusCode.OK)).GetProperty("data");
        public Task<JsonElement> PostAsync(string path, object body, HttpStatusCode expected) => SendAsync(HttpMethod.Post, path, body, expected);
        public Task<JsonElement> SendStatusAsync(HttpMethod method, string path, object? body, HttpStatusCode expected) => SendAsync(method, path, body, expected);

        private async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body, HttpStatusCode expected)
        {
            using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
            using var response = await client.SendAsync(request);
            var evidence = await response.Content.ReadAsStringAsync();
            Assert.True(expected == response.StatusCode, $"{method} {path}: expected {expected}, received {response.StatusCode}. {evidence}\n{string.Join('\n', factory.Errors)}");
            return JsonDocument.Parse(evidence).RootElement.Clone();
        }
    }
}
