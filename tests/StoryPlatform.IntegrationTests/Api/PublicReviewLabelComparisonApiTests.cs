using System.Text.Json;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.IntegrationTests.Api;

public sealed class PublicReviewLabelComparisonApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task LabelsOnlyResubmission_ComparePrevious_ReportsLabelsAsChanged()
    {
        const int storyId = 971, versionId = 9710, returnedItemId = 9711, itemId = 9712;
        var creator = await factory.AddUserAsync(UserRole.ContentCreator, "creator_label_compare");
        var moderator = await factory.AddUserAsync(UserRole.Moderator, "mod_label_compare");
        await factory.WithDbAsync(async db =>
        {
            db.ContentCategories.AddRange(
                new ContentCategory { Id = 971, Code = "fairy_compare", DisplayName = "Cổ tích", IsActive = true },
                new ContentCategory { Id = 972, Code = "kindness_compare", DisplayName = "Lòng tốt", IsActive = true });
            db.Stories.Add(new Story
            {
                Id = storyId, AuthorUserId = creator.Id, Scope = StoryScope.Creator, Source = StorySource.Manual,
                Status = StoryStatus.Ready, Title = "Ánh đèn", AgeBand = "6-8", Language = "vi"
            });
            var version = new StoryVersion
                { Id = versionId, StoryId = storyId, VersionNo = 1, IsCurrent = true, Title = "Ánh đèn", Content = "Cảnh 1" };
            version.AuthoringMetadata.StoryId = storyId;
            db.StoryVersions.Add(version);
            await db.SaveChangesAsync();

            db.ModerationItems.Add(new ModerationItem
            {
                Id = returnedItemId, ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.ChangesRequested,
                StoryId = storyId, StoryVersionId = versionId, CreatedByUserId = creator.Id, ProposedContentCategoryIds = "[971]"
            });
            await db.SaveChangesAsync();
            db.ModerationItems.Add(new ModerationItem
            {
                Id = itemId, ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.Claimed,
                StoryId = storyId, StoryVersionId = versionId, CreatedByUserId = creator.Id, ProposedContentCategoryIds = "[971,972]",
                IsResubmission = true, PreviousItemId = returnedItemId, ClaimedByUserId = moderator.Id, ClaimedAt = DateTime.UtcNow
            });
            db.Set<ModerationReviewFinding>().Add(new ModerationReviewFinding
            {
                ModerationItemId = returnedItemId, StoryId = storyId, StoryVersionId = versionId, PartType = "metadata",
                Note = "Bổ sung nhãn", TargetSnapshotJson = "{}", CreatedByUserId = moderator.Id,
                CreatorResponse = FindingCreatorResponse.Fixed
            });
            await db.SaveChangesAsync();
        });

        using var response = await factory.ClientFor(moderator)
            .GetAsync($"/api/v1/PublicStoryReview/{itemId}/compare?against=previous");

        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var json = JsonDocument.Parse(body);
        var data = json.RootElement.GetProperty("data");
        var mark = Assert.Single(data.GetProperty("findingMarks").EnumerateArray());
        Assert.Equal("Changed", mark.GetProperty("status").GetString());
        Assert.False(mark.GetProperty("fixedButUnchanged").GetBoolean());
        Assert.Equal("Nhãn nội dung · Cổ tích, Lòng tốt", mark.GetProperty("after").GetString());
        Assert.False(data.GetProperty("isIdentical").GetBoolean());
    }
}
