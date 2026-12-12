using System.Linq.Expressions;
using Moq;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildProfiles.Profiles;

/// <summary>Report 5 gap cases for ChildProfileService: missing profiles, request validation and consent guards.</summary>
public partial class ChildProfileServiceTests
{
    private const string MissingProfileMessage = "Không tìm thấy Hồ sơ trẻ với mã định danh [999].";

    public enum ProfileOp { Activate, GetById, Update, Archive, Suspend, Resume, Restore }

    private Task CallProfile(ProfileOp op, int id) => op switch
    {
        ProfileOp.Activate => _sut.ActivateChildProfileAsync(id, 2),
        ProfileOp.GetById => _sut.GetChildProfileByIdAsync(id, 2),
        ProfileOp.Update => _sut.UpdateChildProfileAsync(id, 2, new UpdateChildProfileRequestDto { Nickname = "Bé An", AgeBand = AgeBand.Age_6_8 }),
        ProfileOp.Archive => _sut.ArchiveChildProfileAsync(id, 2),
        ProfileOp.Suspend => _sut.SuspendChildProfileAsync(id, 2),
        ProfileOp.Resume => _sut.ResumeChildProfileAsync(id, 2, new ResumeChildProfileRequestDto()),
        _ => _sut.RestoreChildProfileAsync(id, 2, new ResumeChildProfileRequestDto())
    };

    [Theory]
    [InlineData(ProfileOp.Activate)]
    [InlineData(ProfileOp.GetById)]
    [InlineData(ProfileOp.Update)]
    [InlineData(ProfileOp.Archive)]
    [InlineData(ProfileOp.Suspend)]
    [InlineData(ProfileOp.Resume)]
    [InlineData(ProfileOp.Restore)]
    public async Task Gap_UnknownChildProfile_ThrowsNotFound(ProfileOp op)
    {
        _profileRepo.Setup(r => r.GetByIdAsync(999, It.IsAny<CancellationToken>())).ReturnsAsync((ChildProfile?)null);

        var error = await Assert.ThrowsAsync<NotFoundException>(() => CallProfile(op, 999));

        Assert.Equal(MissingProfileMessage, error.Message);
        _accessGuard.VerifyNoOtherCalls();
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(ProfileOp.Archive)]
    [InlineData(ProfileOp.Suspend)]
    [InlineData(ProfileOp.Resume)]
    public async Task Gap_DeletedChildProfile_ThrowsNotFound(ProfileOp op)
    {
        _profileRepo.Setup(r => r.GetByIdAsync(999, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChildProfile { Id = 999, OwnerUserId = 2, Status = ChildProfileStatus.Deleted });

        var error = await Assert.ThrowsAsync<NotFoundException>(() => CallProfile(op, 999));

        Assert.Equal(MissingProfileMessage, error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Gap_CreateChildProfile_BlankNickname_ThrowsBadRequest(string nickname)
    {
        SetupOwner();
        var request = PersonalRequest();
        request.Nickname = nickname;

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreateChildProfileAsync(2, request));

        Assert.Equal("Biệt danh của trẻ không được để trống.", error.Message);
        VerifyNothingWasSaved();
    }

    [Fact]
    public async Task Gap_CreateChildProfile_LanguageLongerThan10_ThrowsBadRequest()
    {
        SetupOwner();
        var request = PersonalRequest();
        request.Language = "vi-VN-extra";

        var error = await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreateChildProfileAsync(2, request));

        Assert.Equal("Mã ngôn ngữ tối đa 10 ký tự.", error.Message);
        VerifyNothingWasSaved();
    }

    [Theory]
    [InlineData(ProfileOp.Resume, ChildProfileStatus.Suspended, false)]
    [InlineData(ProfileOp.Restore, ChildProfileStatus.Archived, false)]
    [InlineData(ProfileOp.Resume, ChildProfileStatus.Suspended, true)]
    [InlineData(ProfileOp.Restore, ChildProfileStatus.Archived, true)]
    public async Task Gap_Reactivate_NoValidConsent_ThrowsBadRequest(ProfileOp op, ChildProfileStatus status, bool policyExists)
    {
        var profile = new ChildProfile { Id = 1, OwnerUserId = 2, Status = status };
        _profileRepo.Setup(r => r.GetByIdAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(profile);
        _safetyPolicyRepo.Setup(r => r.FirstOrDefaultAsync(It.IsAny<Expression<Func<SafetyPolicy, bool>>>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(policyExists ? new SafetyPolicy { Id = 5, ChildProfileId = 1, ConsentRecorded = false } : null);

        var error = await Assert.ThrowsAsync<BadRequestException>(() => CallProfile(op, 1));

        Assert.Equal("Hồ sơ trẻ chưa có consent hợp lệ — không thể kích hoạt lại.", error.Message);
        Assert.Equal(status, profile.Status);
    }

    [Fact]
    public async Task Gap_RestoreChildProfile_ConsentOutdatedAndNotAccepted_ThrowsBadRequest()
    {
        var profile = new ChildProfile { Id = 1, OwnerUserId = 2, Status = ChildProfileStatus.Archived };
        SetupConsent(profile, consentVersion: 0);

        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.RestoreChildProfileAsync(1, 2, new ResumeChildProfileRequestDto { AcceptCurrentConsent = false }));

        Assert.Equal("Điều khoản đồng thuận đã thay đổi — Owner cần đồng ý bản mới để tiếp tục.", error.Message);
        Assert.Equal(ChildProfileStatus.Archived, profile.Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Gap_UpdateChildProfile_BlankNickname_ThrowsBadRequest(string nickname)
    {
        var profile = new ChildProfile { Id = 1, OwnerUserId = 2, Nickname = "Bé An", Status = ChildProfileStatus.Active };
        _profileRepo.Setup(r => r.GetByIdAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(profile);

        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.UpdateChildProfileAsync(1, 2, new UpdateChildProfileRequestDto { Nickname = nickname, AgeBand = AgeBand.Age_6_8 }));

        Assert.Equal("Biệt danh của trẻ không được để trống.", error.Message);
        Assert.Equal("Bé An", profile.Nickname);
    }

    [Fact]
    public async Task Gap_UpdateChildProfile_UndefinedAgeBand_ThrowsBadRequest()
    {
        var profile = new ChildProfile { Id = 1, OwnerUserId = 2, Nickname = "Bé An", AgeBand = AgeBand.Age_6_8, Status = ChildProfileStatus.Active };
        _profileRepo.Setup(r => r.GetByIdAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(profile);

        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.UpdateChildProfileAsync(1, 2, new UpdateChildProfileRequestDto { Nickname = "Bé An", AgeBand = (AgeBand)999 }));

        Assert.Equal("Nhóm tuổi nhận thức không hợp lệ.", error.Message);
        Assert.Equal(AgeBand.Age_6_8, profile.AgeBand);
    }
}
