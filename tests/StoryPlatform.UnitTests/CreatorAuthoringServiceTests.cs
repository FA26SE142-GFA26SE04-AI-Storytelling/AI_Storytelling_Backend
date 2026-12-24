using System.IO.Compression;
using System.Linq.Expressions;
using System.Text;
using Moq;
using Microsoft.AspNetCore.DataProtection;
using System.Text.Json.Nodes;
using StoryPlatform.Application.Features.CreatorAuthoring.Interfaces;
using StoryPlatform.Infrastructure.Security;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.CreatorAuthoring;
using StoryPlatform.Application.Features.CreatorAuthoring.DTOs;
using StoryPlatform.Application.Features.CreatorAuthoring.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed class CreatorAuthoringServiceTests
{
    [Theory]
    [InlineData(7, 2, "learning", "6-8", StoryOutputMode.Learning)]
    [InlineData(10, 4, "learning", "9-10", StoryOutputMode.Learning)]
    [InlineData(6, 1, "reading_media_only", "6-8", StoryOutputMode.ReadingMediaOnly)]
    public async Task CreateDraft_DerivesAgeBandAndPersistsAgeLevelAndOutputMode(
        int age, int readingLevel, string outputMode, string expectedBand, StoryOutputMode expectedMode)
    {
        var store = new Store();
        var draft = await store.Service.CreateDraftAsync(1, NewDraft(Guid.NewGuid().ToString()) with
        {
            AgeBand = string.Empty,
            Age = age,
            ReadingLevel = readingLevel,
            OutputMode = outputMode,
            ExperienceMode = "combined"
        });
        Assert.Equal(expectedBand, draft.AgeBand);
        Assert.Equal(age, draft.Age);
        Assert.Equal(readingLevel, draft.ReadingLevel);
        Assert.Equal(outputMode, draft.OutputMode);
        var entity = Assert.Single(store.Items<Story>());
        Assert.Equal(age, entity.ListeningTargetAge);
        Assert.Equal(readingLevel, entity.ReadingLevel);
        Assert.Equal(expectedMode, entity.OutputMode);
    }

    [Theory]
    [InlineData("6-8", 9, "learning", "CREATOR_AUDIENCE_INVALID")]
    [InlineData("9-10", 8, "learning", "CREATOR_AUDIENCE_INVALID")]
    [InlineData("6-8", null, "learning", "MANUAL_AGE_REQUIRED")]
    public async Task CreateDraft_RejectsInvalidAgeOrMissingAgeForLearning(
        string band, int? age, string outputMode, string code)
    {
        var store = new Store();
        var error = await Assert.ThrowsAsync<BadRequestException>(() => store.Service.CreateDraftAsync(1,
            NewDraft(Guid.NewGuid().ToString()) with { AgeBand = band, Age = age, OutputMode = outputMode }));
        Assert.Equal(code, error.Message);
        Assert.Empty(store.Items<Story>());
    }

    [Theory]
    [InlineData("6-8", 7, "listening", 7)]
    [InlineData("9-10", 10, "combined", 10)]
    [InlineData("6-8", null, "reading", null)]
    public async Task CreateDraft_PinsAgeForListeningModes(string band, int? age, string mode, int? expected)
    {
        var store = new Store();
        var draft = await store.Service.CreateDraftAsync(1, NewDraft(Guid.NewGuid().ToString()) with
        { AgeBand = band, Age = age, ExperienceMode = mode });
        Assert.Equal(expected, draft.Age);
        Assert.Equal(expected, Assert.Single(store.Items<Story>()).ListeningTargetAge);
    }

    [Fact]
    public async Task CreateDraft_ReadingMode_StillStoresTheSpecificTargetAge()
    {
        var store = new Store();
        var draft = await store.Service.CreateDraftAsync(1, NewDraft(Guid.NewGuid().ToString()) with
        { AgeBand = "6-8", Age = 7, ExperienceMode = "reading" });
        var story = Assert.Single(store.Items<Story>());
        Assert.Equal(7, story.TargetAge);
        Assert.Null(story.ListeningTargetAge);
        Assert.Equal(7, draft.Age);
    }

    [Fact]
    public async Task UpdateTargetAge_NarrowsInsideTheApprovedBand()
    {
        var store = new Store();
        var draft = await store.Service.CreateDraftAsync(1, NewDraft(Guid.NewGuid().ToString()) with
        { AgeBand = "6-8", Age = 6, ExperienceMode = "reading" });
        store.Items<Story>().Single().TargetAge = null;

        var updated = await store.Service.UpdateTargetAgeAsync(1, draft.StoryId, new UpdateCreatorTargetAgeRequest { Age = 8 });

        Assert.Equal(8, updated.Age);
        var story = Assert.Single(store.Items<Story>());
        Assert.Equal(8, story.TargetAge);
        Assert.Equal("6-8", story.AgeBand);
    }

    [Theory]
    [InlineData("6-8", 9)]
    [InlineData("9-10", 8)]
    public async Task UpdateTargetAge_RejectsAgeOutsideTheBand(string band, int age)
    {
        var store = new Store();
        var draft = await store.Service.CreateDraftAsync(1, NewDraft(Guid.NewGuid().ToString()) with
        { AgeBand = band, Age = band == "6-8" ? 6 : 10, ExperienceMode = "reading" });
        var before = store.Items<Story>().Single().TargetAge;

        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            store.Service.UpdateTargetAgeAsync(1, draft.StoryId, new UpdateCreatorTargetAgeRequest { Age = age }));

        Assert.Equal("CREATOR_AUDIENCE_INVALID", error.Message);
        Assert.Equal(before, store.Items<Story>().Single().TargetAge);
    }

    [Fact]
    public async Task UpdateTargetAge_IsLockedWhenTheStoryHasItsOwnListeningAge()
    {
        var store = new Store();
        var draft = await store.Service.CreateDraftAsync(1, NewDraft(Guid.NewGuid().ToString()) with
        { AgeBand = "6-8", Age = 7, ExperienceMode = "listening" });

        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            store.Service.UpdateTargetAgeAsync(1, draft.StoryId, new UpdateCreatorTargetAgeRequest { Age = 8 }));

        Assert.Equal("TARGET_AGE_LOCKED", error.Message);
        Assert.Equal(7, store.Items<Story>().Single().TargetAge);
    }

    [Fact]
    public async Task UpdateTargetAge_OfAnotherCreatorsStory_IsNotFound()
    {
        var store = new Store();
        var draft = await store.Service.CreateDraftAsync(1, NewDraft(Guid.NewGuid().ToString()) with
        { AgeBand = "6-8", Age = 7, ExperienceMode = "reading" });

        await Assert.ThrowsAsync<NotFoundException>(() =>
            store.Service.UpdateTargetAgeAsync(2, draft.StoryId, new UpdateCreatorTargetAgeRequest { Age = 8 }));
    }

    [Theory]
    [InlineData("6-8", 9, "listening", "CREATOR_AUDIENCE_INVALID")]
    [InlineData("9-10", 8, "combined", "CREATOR_AUDIENCE_INVALID")]
    [InlineData("6-8", null, "listening", "MANUAL_AGE_REQUIRED")]
    public async Task CreateDraft_RejectsBadAge(string band, int? age, string mode, string code)
    {
        var store = new Store();
        var error = await Assert.ThrowsAsync<BadRequestException>(() => store.Service.CreateDraftAsync(1,
            NewDraft(Guid.NewGuid().ToString()) with { AgeBand = band, Age = age, ExperienceMode = mode }));
        Assert.Equal(code, error.Message);
        Assert.Empty(store.Items<Story>());
    }

    [Theory]
    [InlineData(GenerationJobStatus.Pending)]
    [InlineData(GenerationJobStatus.Processing)]
    public async Task ManualPhase5BlocksSaveImportAndRestoreUntilJobTerminates(GenerationJobStatus status)
    {
        var store = new Store();
        var draft = await store.Service.CreateDraftAsync(1, NewDraft("create"));
        var saved = await store.Service.SaveContentAsync(1, draft.StoryId, Save(draft, "save", "Lan giúp bạn."));
        var preview = await store.Service.PreviewImportAsync(1, draft.StoryId, Preview(saved.Story, "preview"));
        store.Items<Story>().Single().Status = StoryStatus.MediaProcessing;
        store.Items<StoryGenerationJob>().Add(new() { Id = 1, StoryId = draft.StoryId,
            StoryVersionId = saved.Version.VersionId, Operation = GenerationJobOperation.GenerateMediaPackage, Status = status });
        var error = await Assert.ThrowsAsync<ConflictException>(() => store.Service.SaveContentAsync(1, draft.StoryId, Save(saved.Story, "v2", "Bản khác")));
        Assert.Equal("MEDIA_JOB_ACTIVE", error.Message);
        await Assert.ThrowsAsync<ConflictException>(() => store.Service.ConfirmImportAsync(1, draft.StoryId, Confirm(saved.Story, preview, "import")));
        await Assert.ThrowsAsync<ConflictException>(() => store.Service.RestoreVersionAsync(1, draft.StoryId,
            new() { OperationId = "restore", RevisionToken = saved.Story.RevisionToken, BaseVersionId = saved.Version.VersionId, SourceVersionId = saved.Version.VersionId }));
        Assert.Single(store.Items<StoryVersion>());
    }

    [Theory]
    [InlineData(GenerationJobStatus.Completed, StoryStatus.Ready)]
    [InlineData(GenerationJobStatus.Failed, StoryStatus.MediaProcessing)]
    public async Task EditingAfterMediaTerminatesCreatesFreshDraftAndPreservesOldVersion(GenerationJobStatus jobStatus, StoryStatus status)
    {
        var store = new Store();
        var draft = await store.Service.CreateDraftAsync(1, NewDraft("create"));
        var saved = await store.Service.SaveContentAsync(1, draft.StoryId, Save(draft, "save", "Lan giúp bạn."));
        store.Items<Story>().Single().Status = status;
        store.Items<StoryGenerationJob>().Add(new() { Id = 1, StoryId = draft.StoryId,
            StoryVersionId = saved.Version.VersionId, Operation = GenerationJobOperation.GenerateMediaPackage, Status = jobStatus });
        var edited = await store.Service.SaveContentAsync(1, draft.StoryId, Save(saved.Story, "v2", "Lan và Na cùng giúp bạn."));
        Assert.Equal("Draft", edited.Story.Status);
        Assert.NotEqual(saved.Story.RevisionToken, edited.Story.RevisionToken);
        Assert.Equal(saved.Version.VersionId, edited.Version.BaseVersionId);
        Assert.Equal("Lan giúp bạn.", store.Items<StoryVersion>().Single(x => x.Id == saved.Version.VersionId).Content);
        Assert.Equal(saved.Version.VersionId, Assert.Single(store.Items<StoryGenerationJob>()).StoryVersionId);
        Assert.Equal(jobStatus == GenerationJobStatus.Failed ? GenerationJobStatus.Cancelled : jobStatus,
            store.Items<StoryGenerationJob>().Single().Status);
    }

    [Fact]
    public async Task ManualSave_CannotWriteIntoParentStory_EvenForItsAuthor()
    {
        var store = new Store();
        store.Items<Story>().Add(new Story { Id = 1, AuthorUserId = 1, ChildProfileId = 3, Scope = StoryScope.Parent });
        await Assert.ThrowsAsync<NotFoundException>(() => store.Service.SaveContentAsync(1, 1,
            new SaveCreatorContentRequest { OperationId = "manual", Content = "Text" }));
        Assert.Empty(store.Items<StoryVersion>());
        Assert.Empty(store.Items<StoryGenerationJob>());
    }

    [Fact]
    public async Task ImportConfirm_RejectsTamperedTokenOrChangedText()
    {
        var store = new Store();
        var draft = await store.Service.CreateDraftAsync(1, NewDraft("create"));
        var preview = await store.Service.PreviewImportAsync(1, draft.StoryId, Preview(draft, "preview"));
        var changedText = await Assert.ThrowsAsync<BadRequestException>(() => store.Service.ConfirmImportAsync(1, draft.StoryId,
            Confirm(draft, preview, "changed-text") with { Content = "Changed" }));
        Assert.Equal("Nội dung khác bản xem trước; cần preview lại.", changedText.Message);
        var invalidToken = await Assert.ThrowsAsync<BadRequestException>(() => store.Service.ConfirmImportAsync(1, draft.StoryId,
            Confirm(draft, preview, "changed-token") with { PreviewToken = "invalid-token" }));
        Assert.Equal("PreviewToken không hợp lệ.", invalidToken.Message);
        Assert.Empty(store.Items<StoryVersion>());
        Assert.Equal(draft.RevisionToken, (await store.Service.GetDraftAsync(1, draft.StoryId)).RevisionToken);
    }

    [Fact]
    public async Task CurrentVersionPointerAndManualProvenance_AreKeptOnSharedRows()
    {
        var store = new Store();
        var draft = await store.Service.CreateDraftAsync(1, NewDraft("create"));
        var first = await store.Service.SaveContentAsync(1, draft.StoryId, Save(draft, "v1", "First"));
        var next = await store.Service.SaveContentAsync(1, draft.StoryId, Save(first.Story, "v2", "Second"));
        Assert.Equal(next.Version.VersionId, Assert.Single(store.Items<StoryVersion>(), x => x.IsCurrent).Id);
        Assert.Equal("First", store.Items<StoryVersion>().Single(x => x.Id == first.Version.VersionId).Content);
        Assert.Equal(StorySource.Manual, store.Items<Story>().Single().Source);
        Assert.False(store.Items<Story>().Single().IsPublished);
        Assert.Empty(store.Items<StoryGenerationJob>());
    }

    [Fact]
    public async Task CreatorWithoutChild_CreatesEmptyDraft_WithoutAIOrStoryPipeline()
    {
        var store = new Store();
        var result = await store.Service.CreateDraftAsync(1, NewDraft("draft"));
        Assert.Equal(1, result.AuthorUserId);
        Assert.Null(result.SelectedVersionId);
        var story = Assert.Single(store.Items<Story>());
        Assert.Null(story.ChildProfileId);
        Assert.Equal(StoryScope.Creator, story.Scope);
        Assert.Equal(StorySource.Manual, story.Source);
        Assert.Empty(store.Items<StoryGenerationJob>());
        Assert.Equal(UserRole.ContentCreator, store.Items<UserAccount>().Single(x => x.Id == 1).Role);
    }

    [Fact]
    public async Task DefaultOptions_AllowActiveAccountToCreateAndListDrafts()
    {
        var store = new Store(new CreatorAuthoringOptions());
        var draft = await store.Service.CreateDraftAsync(1, NewDraft("draft"));
        var list = await store.Service.GetMineAsync(1, 1, 20);
        Assert.Equal(draft.StoryId, Assert.Single(list.Items).StoryId);
    }

    [Fact]
    public async Task GetMineAsync_ReturnsIsPublishedAndCurrentVersionReviewStatus()
    {
        var store = new Store();
        var s0 = await store.Service.CreateDraftAsync(1, NewDraft("none-version"));
        var s1 = await store.Service.CreateDraftAsync(1, NewDraft("rejected"));
        var saved1 = await store.Service.SaveContentAsync(1, s1.StoryId, Save(s1, "save-rejected", "Nội dung bị từ chối."));
        store.Items<Story>().Single(x => x.Id == s1.StoryId).Status = StoryStatus.Ready;
        store.Items<StoryVersion>().Single(x => x.Id == saved1.Version.VersionId).Moderation.ReviewStatus = VersionReviewStatus.Rejected;

        var s2 = await store.Service.CreateDraftAsync(1, NewDraft("published"));
        var saved2 = await store.Service.SaveContentAsync(1, s2.StoryId, Save(s2, "save-published", "Nội dung đã công khai."));
        store.Items<Story>().Single(x => x.Id == s2.StoryId).Status = StoryStatus.Ready;
        store.Items<Story>().Single(x => x.Id == s2.StoryId).IsPublished = true;
        store.Items<StoryVersion>().Single(x => x.Id == saved2.Version.VersionId).Moderation.ReviewStatus = VersionReviewStatus.Approved;

        var page = await store.Service.GetMineAsync(1, 1, 20);
        var byId = page.Items.ToDictionary(x => x.StoryId);

        Assert.False(byId[s0.StoryId].IsPublished);
        Assert.Null(byId[s0.StoryId].ReviewStatus);

        Assert.Equal("Ready", byId[s1.StoryId].Status);
        Assert.False(byId[s1.StoryId].IsPublished);
        Assert.Equal("Rejected", byId[s1.StoryId].ReviewStatus);

        Assert.Equal("Ready", byId[s2.StoryId].Status);
        Assert.True(byId[s2.StoryId].IsPublished);
        Assert.Equal("Approved", byId[s2.StoryId].ReviewStatus);
    }

    [Theory]
    [InlineData(ModerationItemType.PublicStoryReview, ModerationItemStatus.Pending)]
    [InlineData(ModerationItemType.PublicStoryReview, ModerationItemStatus.Claimed)]
    [InlineData(ModerationItemType.PublicStoryRemoval, ModerationItemStatus.Pending)]
    [InlineData(ModerationItemType.PublicStoryRemoval, ModerationItemStatus.Claimed)]
    public async Task ListAndDetailExposeCurrentOpenPublicationItem(ModerationItemType type, ModerationItemStatus status)
    {
        var store = new Store();
        var draft = await store.Service.CreateDraftAsync(1, NewDraft("open-item"));
        store.Items<ModerationItem>().Add(new() { Id = 20, StoryId = draft.StoryId, ItemType = type, Status = status });
        store.Items<ModerationItem>().Add(new() { Id = 21, StoryId = draft.StoryId, ItemType = type, Status = ModerationItemStatus.Approved });
        store.Items<ModerationItem>().Add(new() { Id = 22, StoryId = draft.StoryId, ItemType = type, Status = status, IsDeleted = true });
        store.Items<ModerationItem>().Add(new() { Id = 23, StoryId = draft.StoryId + 99, ItemType = type, Status = status });
        var listed = Assert.Single((await store.Service.GetMineAsync(1, 1, 20)).Items);
        var detail = await store.Service.GetDraftAsync(1, draft.StoryId);
        foreach (var row in new[] { listed, detail })
        {
            Assert.Equal(20, row.OpenItemId);
            Assert.Equal(type.ToString(), row.OpenItemType);
            Assert.Equal(status.ToString(), row.OpenItemStatus);
        }
    }

    [Theory]
    [InlineData(AccountStatus.Registered)]
    [InlineData(AccountStatus.Suspended)]
    [InlineData(AccountStatus.PasswordResetPending)]
    public async Task InactiveAccount_IsDenied(AccountStatus status)
    {
        var store = new Store();
        store.Items<UserAccount>().Single(x => x.Id == 1).Status = status;
        await Assert.ThrowsAsync<ForbiddenException>(() => store.Service.CreateDraftAsync(1, NewDraft("draft")));
        Assert.Empty(store.Items<Story>());
    }

    [Fact]
    public async Task MissingAccount_IsDenied()
    {
        var store = new Store();
        store.Items<UserAccount>().RemoveAll(x => x.Id == 1);
        await Assert.ThrowsAsync<ForbiddenException>(() => store.Service.CreateDraftAsync(1, NewDraft("draft")));
        Assert.Empty(store.Items<Story>());
    }

    [Fact]
    public async Task LockedAccount_IsDenied()
    {
        var store = new Store();
        store.Items<UserAccount>().Single(x => x.Id == 1).LockedUntil = DateTime.UtcNow.AddHours(1);
        await Assert.ThrowsAsync<ForbiddenException>(() => store.Service.CreateDraftAsync(1, NewDraft("draft")));
    }

    [Fact]
    public async Task CreateRetry_ReturnsSameDraft_AndRejectsKeyWithDifferentPayload()
    {
        var store = new Store();
        var request = NewDraft("same-key");
        var original = await store.Service.CreateDraftAsync(1, request);
        var retry = await store.Service.CreateDraftAsync(1, request);
        Assert.Equal(original, retry);
        Assert.Single(store.Items<Story>());
        await Assert.ThrowsAsync<ConflictException>(() => store.Service.CreateDraftAsync(1, request with { Title = "Truyện khác" }));
    }

    [Fact]
    public async Task Save_CreatesNewImmutableVersions_PreservesOriginalTextAndOrigin()
    {
        var store = new Store();
        var draft = await store.Service.CreateDraftAsync(1, NewDraft("create"));
        var saved = await store.Service.SaveContentAsync(1, draft.StoryId, Save(draft, "v1", "  Lan\n\n  và Minh  "));
        var next = await store.Service.SaveContentAsync(1, draft.StoryId, Save(saved.Story, "v2", "Lan giúp Minh."));
        var old = await store.Service.GetVersionAsync(1, draft.StoryId, saved.Version.VersionId);
        Assert.Equal("  Lan\n\n  và Minh  ", old.Content);
        Assert.Equal("Write", next.Version.Origin);
        Assert.Equal(saved.Version.VersionId, next.Version.BaseVersionId);
        Assert.Equal(1, next.Version.VersionNo); // chưa công khai nên vẫn là V1
        Assert.NotEqual(saved.Story.RevisionToken, next.Story.RevisionToken);
        Assert.Empty(store.Items<StoryGenerationJob>());
    }

    [Fact]
    public async Task SaveRetry_StillReplaysAfterAnotherVersionWasSaved()
    {
        var store = new Store();
        var draft = await store.Service.CreateDraftAsync(1, NewDraft("create"));
        var request = Save(draft, "save", "Lan.");
        var first = await store.Service.SaveContentAsync(1, draft.StoryId, request);
        await store.Service.SaveContentAsync(1, draft.StoryId, Save(first.Story, "second", "Minh."));
        var retry = await store.Service.SaveContentAsync(1, draft.StoryId, request);
        Assert.Equal(first, retry);
        Assert.Equal(2, store.Items<StoryVersion>().Count);
        Assert.Equal(1, (await store.Service.GetDraftAsync(1, draft.StoryId)).LastVersionNo);
    }

    [Fact]
    public async Task StaleTokenOrBaseVersion_ConflictsWithoutAppendingARecord()
    {
        var store = new Store();
        var draft = await store.Service.CreateDraftAsync(1, NewDraft("create"));
        var saved = await store.Service.SaveContentAsync(1, draft.StoryId, Save(draft, "save", "Lan."));
        var staleToken = await Assert.ThrowsAsync<ConflictException>(() => store.Service.SaveContentAsync(1, draft.StoryId, Save(draft, "stale", "Wrong.")));
        Assert.Equal("Bản nháp đã thay đổi.", staleToken.Message);
        var wrongBase = await Assert.ThrowsAsync<ConflictException>(() => store.Service.SaveContentAsync(1, draft.StoryId,
            Save(saved.Story, "wrong-base", "Wrong.") with { BaseVersionId = 123 }));
        Assert.Equal("Phiên bản nguồn đã thay đổi.", wrongBase.Message);
        Assert.Single(store.Items<StoryVersion>());
    }

    [Fact]
    public async Task ConcurrentSaveCommands_WithSameRevision_AllowOnlyOneAppend()
    {
        var store = new Store();
        var draft = await store.Service.CreateDraftAsync(1, NewDraft("create"));
        async Task<Exception?> Attempt(string key)
        {
            try { await store.Service.SaveContentAsync(1, draft.StoryId, Save(draft, key, key)); return null; }
            catch (Exception ex) { return ex; }
        }
        var results = await Task.WhenAll(Attempt("save-a"), Attempt("save-b"));
        Assert.Single(results, x => x is null);
        Assert.Single(results, x => x is ConflictException);
        Assert.Single(store.Items<StoryVersion>());
        store.Uow.Verify(x => x.AcquireTransactionLockAsync(-1, It.IsAny<CancellationToken>()), Times.AtLeastOnce);
    }

    [Fact]
    public async Task AnotherCreator_CannotReadSaveRestoreOrImportIntoProduct()
    {
        var store = new Store();
        var draft = await store.Service.CreateDraftAsync(1, NewDraft("create"));
        var saved = await store.Service.SaveContentAsync(1, draft.StoryId, Save(draft, "save", "Lan."));
        await Assert.ThrowsAsync<NotFoundException>(() => store.Service.GetDraftAsync(2, draft.StoryId));
        await Assert.ThrowsAsync<NotFoundException>(() => store.Service.GetVersionsAsync(2, draft.StoryId));
        await Assert.ThrowsAsync<NotFoundException>(() => store.Service.SaveContentAsync(2, draft.StoryId, Save(saved.Story, "other", "Other.")));
        await Assert.ThrowsAsync<NotFoundException>(() => store.Service.RestoreVersionAsync(2, draft.StoryId,
            new RestoreCreatorVersionRequest { OperationId = "restore-other", RevisionToken = saved.Story.RevisionToken,
                BaseVersionId = saved.Version.VersionId, SourceVersionId = saved.Version.VersionId }));
        await Assert.ThrowsAsync<NotFoundException>(() => store.Service.PreviewImportAsync(2, draft.StoryId,
            Preview(draft, "other-preview")));
        Assert.Empty((await store.Service.GetMineAsync(2, 1, 20)).Items);
    }

    [Fact]
    public async Task PastePreview_DoesNotChangeDraft_AndConfirmImportsOnlyTheReviewedText()
    {
        var store = new Store();
        var draft = await store.Service.CreateDraftAsync(1, NewDraft("create"));
        var preview = await store.Service.PreviewImportAsync(1, draft.StoryId, Preview(draft, "preview"));
        Assert.Empty(store.Items<StoryVersion>());
        Assert.Equal(draft.RevisionToken, (await store.Service.GetDraftAsync(1, draft.StoryId)).RevisionToken);
        var request = Confirm(draft, preview, "confirm");
        var imported = await store.Service.ConfirmImportAsync(1, draft.StoryId, request);
        Assert.Equal(preview.Content, imported.Version.Content);
        Assert.Equal("Import", imported.Version.Origin);
        Assert.Equal(preview.SourceHash, imported.Version.ImportSourceHash);
        Assert.Equal(imported, await store.Service.ConfirmImportAsync(1, draft.StoryId, request));
        Assert.Single(store.Items<StoryVersion>());
        Assert.Empty(store.Items<StoryGenerationJob>());
    }

    [Theory]
    [InlineData(".txt")]
    [InlineData(".docx")]
    public async Task FilePreview_ExtractsWithoutSavingAVersion_AndCanBeRepeated(string extension)
    {
        var store = new Store();
        var draft = await store.Service.CreateDraftAsync(1, NewDraft("create"));
        byte[] bytes;
        if (extension == ".docx")
        {
            using var document = new MemoryStream();
            using (var archive = new ZipArchive(document, ZipArchiveMode.Create, true))
            {
                using var writer = new StreamWriter(archive.CreateEntry("word/document.xml").Open());
                writer.Write("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>Lan giúp Minh.</w:t></w:r></w:p></w:body></w:document>");
            }
            bytes = document.ToArray();
        }
        else bytes = Encoding.UTF8.GetBytes("Lan giúp Minh.");
        var preview = await store.Service.PreviewFileAsync(1, draft.StoryId, draft.RevisionToken, "file",
            "truyen" + extension, new MemoryStream(bytes));
        var retry = await store.Service.PreviewFileAsync(1, draft.StoryId, draft.RevisionToken, "file",
            "truyen" + extension, new MemoryStream(bytes));
        Assert.Equal(preview.Content, retry.Content);
        Assert.Equal(preview.SourceHash, retry.SourceHash);
        Assert.Equal("Lan giúp Minh.", preview.Content);
        Assert.Empty(store.Items<StoryVersion>());
    }

    [Fact]
    public async Task InvalidFileAndOversize_DoNotReplaceExistingContent()
    {
        var store = new Store(new CreatorAuthoringOptions { MaximumImportBytes = 4 });
        var draft = await store.Service.CreateDraftAsync(1, NewDraft("create"));
        var saved = await store.Service.SaveContentAsync(1, draft.StoryId, Save(draft, "save", "Lan."));
        await Assert.ThrowsAsync<BadRequestException>(() => store.Service.PreviewFileAsync(1, draft.StoryId,
            saved.Story.RevisionToken, "bad-file", "bad.pdf", new MemoryStream([1])));
        await Assert.ThrowsAsync<BadRequestException>(() => store.Service.PreviewFileAsync(1, draft.StoryId,
            saved.Story.RevisionToken, "oversize", "large.txt", new MemoryStream(Encoding.UTF8.GetBytes("12345"))));
        await Assert.ThrowsAsync<BadRequestException>(() => store.Service.PreviewFileAsync(1, draft.StoryId,
            saved.Story.RevisionToken, "encoding", "bad.txt", new MemoryStream([0xff, 0xff])));
        Assert.Single(store.Items<StoryVersion>());
    }

    [Fact]
    public async Task ExpiredPreviewOrMissingRights_IsRejectedWithoutVersion()
    {
        var store = new Store();
        var draft = await store.Service.CreateDraftAsync(1, NewDraft("create"));
        var preview = await store.Service.PreviewImportAsync(1, draft.StoryId, Preview(draft, "preview"));
        await Assert.ThrowsAsync<BadRequestException>(() => store.Service.ConfirmImportAsync(1, draft.StoryId,
            Confirm(draft, preview, "missing-rights") with { RightsDeclaration = " " }));
        var payload = JsonNode.Parse(store.Protector.Unprotect(preview.PreviewToken))!;
        payload["expiresAt"] = DateTime.UtcNow.AddSeconds(-1);
        preview = preview with { PreviewToken = store.Protector.Protect(payload.ToJsonString()) };
        await Assert.ThrowsAsync<ConflictException>(() => store.Service.ConfirmImportAsync(1, draft.StoryId, Confirm(draft, preview, "expired")));
        Assert.Empty(store.Items<StoryVersion>());
    }

    [Fact]
    public async Task PreviewFromAnotherProduct_CannotBeConfirmed()
    {
        var store = new Store();
        var first = await store.Service.CreateDraftAsync(1, NewDraft("first"));
        var second = await store.Service.CreateDraftAsync(1, NewDraft("second"));
        var preview = await store.Service.PreviewImportAsync(1, first.StoryId, Preview(first, "preview"));
        await Assert.ThrowsAsync<NotFoundException>(() => store.Service.ConfirmImportAsync(1, second.StoryId, Confirm(second, preview, "cross")));
        Assert.Empty(store.Items<StoryVersion>());
    }

    [Fact]
    public async Task Restore_CreatesAnotherVersion_AndDoesNotMutateHistory()
    {
        var store = new Store();
        var draft = await store.Service.CreateDraftAsync(1, NewDraft("create"));
        var first = await store.Service.SaveContentAsync(1, draft.StoryId, Save(draft, "first", "Lan."));
        var second = await store.Service.SaveContentAsync(1, draft.StoryId, Save(first.Story, "second", "Minh."));
        var restored = await store.Service.RestoreVersionAsync(1, draft.StoryId, new RestoreCreatorVersionRequest
        {
            OperationId = "restore", RevisionToken = second.Story.RevisionToken,
            BaseVersionId = second.Version.VersionId, SourceVersionId = first.Version.VersionId
        });
        Assert.Equal(1, restored.Version.VersionNo);
        Assert.Equal("Restore", restored.Version.Origin);
        Assert.Equal(first.Version.VersionId, restored.Version.RestoredFromVersionId);
        Assert.Equal("Lan.", restored.Version.Content);
        Assert.Equal("Minh.", (await store.Service.GetVersionAsync(1, draft.StoryId, second.Version.VersionId)).Content);
        Assert.Equal(3, store.Items<StoryVersion>().Count); // lịch sử vẫn giữ đủ
        Assert.Equal(restored.Version.VersionId, Assert.Single(await store.Service.GetVersionsAsync(1, draft.StoryId)).VersionId);
    }

    private static CreateCreatorDraftRequest NewDraft(string key) => new() { OperationId = key, Title = "Truyện" };
    private static SaveCreatorContentRequest Save(CreatorDraftDto draft, string key, string content) => new()
    {
        OperationId = key, RevisionToken = draft.RevisionToken, BaseVersionId = draft.SelectedVersionId,
        Title = "Truyện", Content = content
    };
    private static PreviewCreatorImportRequest Preview(CreatorDraftDto draft, string key) => new()
    {
        OperationId = key, RevisionToken = draft.RevisionToken, Content = "Lan và Minh."
    };
    private static ConfirmCreatorImportRequest Confirm(CreatorDraftDto draft, CreatorImportPreviewDto preview, string key) => new()
    {
        OperationId = key, RevisionToken = draft.RevisionToken, BaseVersionId = draft.SelectedVersionId,
        PreviewToken = preview.PreviewToken, Content = preview.Content, Title = "Nhập truyện", SourceDeclaration = "Tác giả", RightsDeclaration = "Tôi có quyền sử dụng"
    };

    /// <summary>In-memory repository double; no DB, migrations, AI, or quota dependency.</summary>
    private sealed class Store
    {
        private readonly Dictionary<Type, object> _data = [];
        private readonly SemaphoreSlim _transaction = new(1, 1);
        public Mock<IUnitOfWork> Uow { get; } = new();
        public CreatorAuthoringService Service { get; }
        public IImportPreviewProtector Protector { get; } = new ImportPreviewProtector(new EphemeralDataProtectionProvider());

        public Store(CreatorAuthoringOptions? options = null)
        {
            Register<UserAccount>(); Register<Story>(); Register<StoryVersion>(); Register<StoryAuthoringOperation>(); Register<AuditLog>(); Register<ModerationItem>(); Register<StoryGenerationJob>();
            Uow.Setup(x => x.BeginTransactionAsync(It.IsAny<CancellationToken>())).Returns<CancellationToken>(ct => _transaction.WaitAsync(ct));
            Uow.Setup(x => x.AcquireTransactionLockAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            Uow.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
            Uow.Setup(x => x.CommitTransactionAsync(It.IsAny<CancellationToken>())).Returns(() => { _transaction.Release(); return Task.CompletedTask; });
            Uow.Setup(x => x.RollbackTransactionAsync(It.IsAny<CancellationToken>())).Returns(() => { _transaction.Release(); return Task.CompletedTask; });
            Items<UserAccount>().AddRange([
                new UserAccount { Id = 1, Status = AccountStatus.Active, Role = UserRole.ContentCreator },
                new UserAccount { Id = 2, Status = AccountStatus.Active, Role = UserRole.ContentCreator },
                new UserAccount { Id = 9, Status = AccountStatus.Active, Role = UserRole.Administrator }
            ]);
            Service = new CreatorAuthoringService(Uow.Object, options ?? new CreatorAuthoringOptions(), Protector);
        }

        public List<T> Items<T>() where T : class
        {
            if (!_data.TryGetValue(typeof(T), out var list)) _data[typeof(T)] = list = new List<T>();
            return (List<T>)list;
        }

        private void Register<T>() where T : BaseEntity
        {
            var repo = new Mock<IGenericRepository<T>>();
            Uow.Setup(x => x.Repository<T>()).Returns(repo.Object);
            repo.Setup(x => x.GetByIdAsync(It.IsAny<object>(), It.IsAny<CancellationToken>()))
                .Returns<object, CancellationToken>((id, _) => Task.FromResult(Items<T>().FirstOrDefault(x => x.Id == (int)id)));
            repo.Setup(x => x.FirstOrDefaultAsync(It.IsAny<Expression<Func<T, bool>>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .Returns<Expression<Func<T, bool>>, string?, CancellationToken>((predicate, _, _) => Task.FromResult(Items<T>().FirstOrDefault(predicate.Compile())));
            repo.Setup(x => x.ExistsAsync(It.IsAny<Expression<Func<T, bool>>>(), It.IsAny<CancellationToken>()))
                .Returns<Expression<Func<T, bool>>, CancellationToken>((predicate, _) => Task.FromResult(Items<T>().Any(predicate.Compile())));
            repo.Setup(x => x.FindAsync(It.IsAny<Expression<Func<T, bool>>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .Returns<Expression<Func<T, bool>>, string?, CancellationToken>((predicate, _, _) => Task.FromResult<IReadOnlyList<T>>(Items<T>().Where(predicate.Compile()).ToList()));
            repo.Setup(x => x.AddAsync(It.IsAny<T>(), It.IsAny<CancellationToken>())).Returns<T, CancellationToken>((entity, _) =>
            {
                entity.Id = Items<T>().Select(x => x.Id).DefaultIfEmpty().Max() + 1;
                Items<T>().Add(entity);
                return Task.FromResult(entity);
            });
            repo.Setup(x => x.GetPagedAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Expression<Func<T, bool>>>(),
                    It.IsAny<Func<IQueryable<T>, IOrderedQueryable<T>>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .Returns<int, int, Expression<Func<T, bool>>?, Func<IQueryable<T>, IOrderedQueryable<T>>?, string?, CancellationToken>((index, size, filter, order, _, _) =>
                {
                    var rows = Items<T>().AsQueryable();
                    if (filter is not null) rows = rows.Where(filter);
                    var count = rows.Count();
                    if (order is not null) rows = order(rows);
                    return Task.FromResult<(IReadOnlyList<T>, int)>((rows.Skip((index - 1) * size).Take(size).ToList(), count));
                });
        }
    }
}
