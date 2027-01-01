using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Services;
using StoryPlatform.Application.Features.ChildProfiles.Safety;
using StoryPlatform.Application.Features.CreatorAuthoring.DTOs;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.AI;
using StoryPlatform.Infrastructure.Persistence;
using StoryPlatform.Infrastructure.Persistence.Repositories;
using Xunit;

namespace StoryPlatform.UnitTests;

/// <summary>Truyện tự viết giao cho một bé: AI kiểm tra an toàn phải báo rõ cho phụ huynh, chỉ mức nguy hiểm cao mới chặn.</summary>
public sealed class ParentAuthoringSafetyCheckTests
{
    private const string Sentence = "Bắp làm đổ nước.";

    private sealed class Flow
    {
        public ParentAuthoringTestStore Store { get; } = new();
        public Mock<IGrayZoneEvaluator> Evaluator { get; } = new();
        public ParentAuthoringService Service { get; }
        public CreatorContentSavedDto Saved { get; private set; } = null!;

        public Flow()
        {
            var policy = Store.Items<SafetyPolicy>().Single();
            policy.ConsentRecorded = true; policy.ConsentRecordedAt = DateTime.UtcNow; policy.ConsentPolicyVersion = ConsentPolicy.CurrentVersion;
            Evaluator.SetupGet(x => x.IsConfigured).Returns(true);
            var guard = new ChildProfileAccessGuard(Store.Uow.Object);
            var checker = new GrayZoneContentCheckService(Store.Uow.Object, Evaluator.Object,
                new GrayZoneWorkflowService(Store.Uow.Object, new Mock<IAuditLogWriter>().Object), guard);
            Service = new ParentAuthoringService(Store.Uow.Object, new(), Store.Protector, guard, new StorySegmentService(), checker);
        }

        public Flow Returns(ModerationZone zone, decimal score)
        {
            Evaluator.Setup(x => x.EvaluateAsync(It.IsAny<GrayZoneScan>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((GrayZoneScan scan, CancellationToken _) => new GrayZoneAssessment(zone, GrayZoneEvaluator.Fingerprint(scan),
                    scan.Phase, "p1", "test", "test", score, zone == ModerationZone.Safe ? [] :
                    [new ModerationFinding("paragraph", "paragraph:0", "GZ03", "Có chi tiết hơi đáng sợ") { EvidenceQuote = Sentence }]));
            return this;
        }

        public Flow Fails(Exception error)
        {
            Evaluator.Setup(x => x.EvaluateAsync(It.IsAny<GrayZoneScan>(), It.IsAny<CancellationToken>())).ThrowsAsync(error);
            return this;
        }

        public async Task<ParentCheckDto> CheckAsync(string operation = "check")
        {
            if (Saved is null)
            {
                var draft = await Service.CreateParentDraftAsync(1, new() { OperationId = "create", ChildProfileId = 3 }, default);
                Saved = await Service.SaveContentAsync(1, draft.Story.StoryId, new()
                {
                    OperationId = "save", RevisionToken = draft.Story.RevisionToken, Title = "Chiều bên con",
                    Content = Sentence + "\n\nMẹ cùng Bắp lau bàn."
                }, default);
            }
            return await Service.CheckAsync(1, Saved.Story.StoryId, new()
            { OperationId = operation, RevisionToken = Saved.Story.RevisionToken, BaseVersionId = Saved.Version.VersionId }, default);
        }

        public Task<ParentContentConfirmationDto> ConfirmAsync(ParentCheckDto check, bool acknowledge) =>
            Service.ConfirmContentAsync(1, Saved.Story.StoryId, new()
            {
                OperationId = "confirm-" + acknowledge, RevisionToken = Saved.Story.RevisionToken, BaseVersionId = Saved.Version.VersionId,
                CheckId = check.CheckId, Checklist = new(true, true, true, true), AcknowledgeAssessmentWarnings = acknowledge
            }, default);
    }

    [Fact]
    public async Task Safe_story_continues_without_extra_acknowledgement_and_says_AI_was_used()
    {
        var flow = new Flow().Returns(ModerationZone.Safe, 5);
        var check = await flow.CheckAsync();
        Assert.True(check.CanPrepare);
        Assert.Equal(ParentPackageAssessmentStatus.Passed, check.GrayZoneStatus);
        Assert.Empty(check.AssessmentWarnings);
        Assert.False(check.RequiresParentAcknowledgement);
        Assert.DoesNotContain("không dùng AI", check.Coverage);
        await flow.ConfirmAsync(check, acknowledge: false);
    }

    [Fact]
    public async Task Safety_check_of_a_manual_story_does_not_need_an_AI_story_slot()
    {
        var flow = new Flow().Returns(ModerationZone.Safe, 5);
        flow.Store.Items<Story>().AddRange(new[] { 901, 902 }.Select(id =>
            new Story { Id = id, AuthorUserId = 1, Title = "AI " + id, Source = StorySource.Ai, Status = StoryStatus.OutlineReview, AiActivityMode = AiActivityMode.FullCreation }));
        var check = await flow.CheckAsync();
        Assert.True(check.CanPrepare);
        await flow.ConfirmAsync(check, acknowledge: false);
    }

    [Fact]
    public async Task Low_danger_story_warns_with_the_sentence_and_continues_only_after_acknowledgement()
    {
        var flow = new Flow().Returns(ModerationZone.GrayZone, 55);
        var check = await flow.CheckAsync();
        Assert.True(check.CanPrepare);
        Assert.Equal(ParentPackageAssessmentStatus.Warning, check.GrayZoneStatus);
        Assert.True(check.RequiresParentAcknowledgement);
        var warning = Assert.Single(check.AssessmentWarnings);
        Assert.Equal("GRAY_ZONE_WARNING", warning.Code);
        Assert.Equal("Có chi tiết hơi đáng sợ", warning.Reason);
        Assert.Equal([Sentence], warning.Evidence);
        Assert.Empty(flow.Store.Items<ModerationItem>());

        var error = await Assert.ThrowsAsync<ConflictException>(() => flow.ConfirmAsync(check, acknowledge: false));
        Assert.Equal("CONTENT_ASSESSMENT_ACKNOWLEDGEMENT_REQUIRED", error.Message);
        Assert.True((await flow.ConfirmAsync(check, acknowledge: true)).AssessmentWarningsAcknowledged);
    }

    [Theory]
    [InlineData("GRAY_ZONE_SERVICE_FAILED", 502)]
    [InlineData("GRAY_ZONE_TIMEOUT", 504)]
    public async Task Unavailable_AI_is_reported_and_the_parent_can_continue_after_acknowledgement(string code, int status)
    {
        var flow = new Flow().Fails(new GrayZoneProviderException(code, status));
        var check = await flow.CheckAsync();
        Assert.True(check.CanPrepare);
        Assert.Equal(ParentPackageAssessmentStatus.Unavailable, check.GrayZoneStatus);
        Assert.True(check.RequiresParentAcknowledgement);
        Assert.Equal(code, Assert.Single(check.AssessmentWarnings).Code);
        Assert.Equal(GenerationJobStatus.Failed, Assert.Single(flow.Store.Items<StoryGenerationJob>()).Status);
        await Assert.ThrowsAsync<ConflictException>(() => flow.ConfirmAsync(check, acknowledge: false));
        await flow.ConfirmAsync(check, acknowledge: true);
    }

    [Fact]
    public async Task High_danger_story_stays_blocked_and_explains_what_to_fix()
    {
        var flow = new Flow().Returns(ModerationZone.HardBlock, 95);
        var check = await flow.CheckAsync();
        Assert.False(check.CanPrepare);
        Assert.Equal(["SAFETY_MODERATION_REQUIRED"], check.Errors);
        Assert.Equal(ParentPackageAssessmentStatus.Blocked, check.GrayZoneStatus);
        Assert.False(check.RequiresParentAcknowledgement);
        Assert.Equal([Sentence], Assert.Single(check.AssessmentWarnings).Evidence);
        // Tích xác nhận không vượt qua được mức nguy hiểm cao.
        var error = await Assert.ThrowsAsync<ConflictException>(() => flow.ConfirmAsync(check, acknowledge: true));
        Assert.Equal("SAFETY_MODERATION_REQUIRED", error.Message);
    }

    [Theory]
    [InlineData("pii", "Truyện có email hoặc số điện thoại")]
    [InlineData("blocked_topic", "Truyện nhắc tới chủ đề đang bị chặn với bé")]
    public async Task Built_in_rule_block_is_explained_in_plain_Vietnamese(string category, string reason)
    {
        var flow = new Flow();
        flow.Evaluator.Setup(x => x.EvaluateAsync(It.IsAny<GrayZoneScan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((GrayZoneScan scan, CancellationToken _) => new GrayZoneAssessment(ModerationZone.HardBlock, GrayZoneEvaluator.Fingerprint(scan),
                scan.Phase, "p1", "rule-based", "rules-v1", null, [new ModerationFinding("paragraph", "paragraph:0", category, "Hard rule matched") { EvidenceQuote = Sentence }]));
        var check = await flow.CheckAsync();
        Assert.False(check.CanPrepare);
        Assert.Equal(reason, Assert.Single(check.AssessmentWarnings).Reason);
    }

    [Fact]
    public async Task Program_errors_are_not_reported_as_an_unavailable_AI()
    {
        var flow = new Flow().Fails(new InvalidOperationException("Sequence contains no elements"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => flow.CheckAsync());
    }

    [Fact]
    public async Task Failed_check_can_be_run_again_for_the_same_version_under_the_database_unique_index()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("pg_advisory_xact_lock", (long _) => 0L);
        await using var db = new CreatorManualMediaPersistenceTests.Db(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var table = db.Model.FindEntityType(typeof(StoryGenerationJob))!.GetTableName();
        // Cùng điều kiện với IX_story_generation_jobs_Operation_StoryVersionId trên PostgreSQL.
#pragma warning disable EF1002 // Tên bảng lấy từ model, không phải dữ liệu người dùng.
        await db.Database.ExecuteSqlRawAsync($"CREATE UNIQUE INDEX ux_check ON \"{table}\" (\"Operation\", \"StoryVersionId\") WHERE \"StoryVersionId\" IS NOT NULL AND \"IsDeleted\" = 0");
#pragma warning restore EF1002
        db.Users.Add(new UserAccount { Id = 10, Role = UserRole.ContentCreator, Status = AccountStatus.Active });
        db.Stories.Add(new Story { Id = 1, AuthorUserId = 10, Scope = StoryScope.Creator, Source = StorySource.Manual });
        db.StoryVersions.Add(new StoryVersion { Id = 10, StoryId = 1, IsCurrent = true, Title = "Truyện", Content = "Nội dung an toàn." });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        using var uow = new UnitOfWork(db);
        var evaluator = new Mock<IGrayZoneEvaluator>();
        evaluator.SetupGet(x => x.IsConfigured).Returns(true);
        var calls = 0;
        evaluator.Setup(x => x.EvaluateAsync(It.IsAny<GrayZoneScan>(), It.IsAny<CancellationToken>()))
            .Returns((GrayZoneScan scan, CancellationToken _) => ++calls == 1
                ? Task.FromException<GrayZoneAssessment>(new GrayZoneProviderException("GRAY_ZONE_SERVICE_FAILED"))
                : Task.FromResult(new GrayZoneAssessment(ModerationZone.Safe, GrayZoneEvaluator.Fingerprint(scan), scan.Phase, "p1", "test", "test", 0, [])));
        var checks = new GrayZoneContentCheckService(uow, evaluator.Object,
            new GrayZoneWorkflowService(uow, new Mock<IAuditLogWriter>().Object), new Mock<IChildProfileAccessGuard>().Object);

        await Assert.ThrowsAsync<GrayZoneProviderException>(() => checks.CheckAsync(10, 1, 10, default));
        db.ChangeTracker.Clear();
        Assert.Equal("Safe", (await checks.CheckAsync(10, 1, 10, default)).Status);

        db.ChangeTracker.Clear();
        var jobs = await db.StoryGenerationJobs.IgnoreQueryFilters().OrderBy(x => x.Id).ToListAsync();
        Assert.Equal([(GenerationJobStatus.Failed, true), (GenerationJobStatus.Completed, false)], jobs.Select(x => (x.Status, x.IsDeleted)));
    }
}
