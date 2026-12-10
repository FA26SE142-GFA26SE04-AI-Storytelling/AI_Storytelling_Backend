using System.Text.Json;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Services;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed class ParentManualGrantReaderTests
{
    private static ParentManualGrantReader CreateReader(ParentAuthoringTestStore s)
    {
        var guard = new ChildProfileAccessGuard(s.Uow.Object);
        return new ParentManualGrantReader(s.Uow.Object, guard, new ParentManualAuthoringPolicy(s.Uow.Object, guard));
    }

    private static (ParentAuthoringTestStore Store, Story Story, StoryVersion Version, ParentStoryOperation Grant) SeedActiveGrant()
    {
        var s = new ParentAuthoringTestStore();
        var story = new Story
        {
            Id = 50,
            AuthorUserId = 1,
            ChildProfileId = 3,
            Scope = StoryScope.Parent,
            Source = StorySource.Manual,
            CreateOperationId = "create-50",
            Status = StoryStatus.Ready,
            Title = "Truyện của bé",
            Language = "vi",
            AgeBand = "6-8"
        };
        var version = new StoryVersion
        {
            Id = 500,
            StoryId = 50,
            VersionNo = 1,
            IsCurrent = true,
            Title = "Truyện của bé",
            Content = "Ngày xưa có bạn thỏ."
        };
        var grantDto = new ParentFamilyConfirmationDto(700, 50, 500, 3, 600, DateTime.UtcNow);
        var grant = new ParentStoryOperation
        {
            Id = 700,
            StoryId = 50,
            StoryVersionId = 500,
            ChildProfileId = 3,
            ActorUserId = 1,
            Kind = "FamilyConfirmation",
            OperationId = "grant-50",
            RequestHash = "hash",
            ResultJson = JsonSerializer.Serialize(grantDto, ParentPackageContext.Json)
        };
        s.Items<Story>().Add(story);
        s.Items<StoryVersion>().Add(version);
        s.Items<ParentStoryOperation>().Add(grant);
        return (s, story, version, grant);
    }

    [Fact]
    public async Task ActiveGrant_FindsAndAuthorizes()
    {
        var (s, story, version, grant) = SeedActiveGrant();
        var reader = CreateReader(s);

        var found = await reader.FindActiveAsync(3, story.Id, version.Id, default);
        Assert.NotNull(found);
        Assert.Equal(grant.Id, found!.Id);

        var latest = await reader.FindLatestActiveForStoryAsync(3, story.Id, default);
        Assert.NotNull(latest);
        Assert.Equal(grant.Id, latest!.Id);

        var authorized = await reader.AuthorizeGrantAsync(3, grant, story, default);
        Assert.Equal(grant.Id, authorized.Id);
    }

    [Fact]
    public async Task RevokedOrWrongVersionOrPackagedGrant_ReturnsNullFromFind()
    {
        var (s, story, version, grant) = SeedActiveGrant();
        var reader = CreateReader(s);

        Assert.Null(await reader.FindActiveAsync(3, story.Id, version.Id + 1, default));
        Assert.NotNull(await reader.FindLatestActiveForStoryAsync(3, story.Id, default));

        grant.ParentStoryPackageId = 99;
        Assert.Null(await reader.FindActiveAsync(3, story.Id, version.Id, default));
        Assert.Null(await reader.FindLatestActiveForStoryAsync(3, story.Id, default));

        grant.ParentStoryPackageId = null;
        grant.RevokedAt = DateTime.UtcNow;
        Assert.Null(await reader.FindActiveAsync(3, story.Id, version.Id, default));
        Assert.Null(await reader.FindLatestActiveForStoryAsync(3, story.Id, default));
    }

    [Fact]
    public async Task LockedIssuer_ThrowsGrantIssuerInactive()
    {
        var (s, story, _, grant) = SeedActiveGrant();
        s.Items<UserAccount>().Single(u => u.Id == 1).Status = AccountStatus.Suspended;
        var reader = CreateReader(s);

        var ex = await Assert.ThrowsAsync<ForbiddenException>(() => reader.AuthorizeGrantAsync(3, grant, story, default));
        Assert.Equal("GRANT_ISSUER_INACTIVE", ex.Message);
    }

    [Fact]
    public async Task LostChildOwnership_IsRejected()
    {
        var (s, story, _, grant) = SeedActiveGrant();
        s.Items<ChildProfile>().Single(c => c.Id == 3).OwnerUserId = 2;
        var reader = CreateReader(s);

        await Assert.ThrowsAsync<ForbiddenException>(() => reader.AuthorizeGrantAsync(3, grant, story, default));
    }

    [Fact]
    public async Task ArchivedStory_IsRejected()
    {
        var (s, story, _, grant) = SeedActiveGrant();
        story.ArchivedAt = DateTime.UtcNow;
        var reader = CreateReader(s);

        await Assert.ThrowsAsync<NotFoundException>(() => reader.AuthorizeGrantAsync(3, grant, story, default));
    }
}
