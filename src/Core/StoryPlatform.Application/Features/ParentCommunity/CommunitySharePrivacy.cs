using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.ParentCommunity;

/// <summary>Quét thông tin riêng của gia đình trong đúng phiên bản sắp công khai.</summary>
public static class CommunitySharePrivacy
{
    public const string BlockedCode = "PERSONAL_INFO_BLOCKED";
    public const string AcknowledgementCode = "PERSONAL_INFO_ACKNOWLEDGEMENT_REQUIRED";
    public const string BlockedMessage = "Truyện có email hoặc số điện thoại. Hãy bỏ thông tin này trước khi chia sẻ công khai.";

    public static async Task<PersonalInfoReportDto> ScanAsync(
        IUnitOfWork uow, Story story, StoryVersion version, CancellationToken ct)
    {
        var names = (await uow.Repository<ChildProfile>().FindAsync(
                x => x.OwnerUserId == story.AuthorUserId && !x.IsDeleted, cancellationToken: ct))
            .Select(x => x.Nickname).ToList();
        if (await uow.Repository<UserAccount>().GetByIdAsync(story.AuthorUserId, ct) is { } author) names.Add(author.FullName);

        var warnings = PersonalInfoScanner.FindNames(names, new Dictionary<string, string?>
        {
            ["title"] = version.Title, ["description"] = story.Description, ["content"] = version.Content
        });
        return new PersonalInfoReportDto(version.Id,
            PersonalInfoScanner.ContainsContactInfo(version.Title, story.Description, version.Content), warnings);
    }
}
